using System.Runtime.CompilerServices;
using Meziantou.Framework.WebPlatform.Dom;

namespace Meziantou.Framework.WebPlatform.Scripting;

/// <summary>
/// The limits of the running script (its timeout, its memory limit, the cancellation of the host), for the work of the
/// platform that a script starts: the engine checks them by itself only between two instructions of the script. The work that the
/// host starts with a cancellation token (e.g. a screenshot) is stopped the same way (see <see cref="EnterHostOperation"/>).
/// </summary>
internal static class RunningScript
{
    /// <summary>The number of items of an array under which <see cref="EnsureCanAllocateArray"/> does nothing: the small arrays are counted by the next check.</summary>
    private const int MinCheckedArrayLength = 4096;

    private static readonly TimeSpan InterruptCheckInterval = TimeSpan.FromMilliseconds(10);

    /// <summary>
    /// Gets the action to call periodically by a long operation: it throws when the running script must stop, or when the
    /// operation of the host is canceled (see <see cref="EnterHostOperation"/>). It is null when no script is running and the
    /// operation of the host cannot be canceled.
    /// </summary>
    public static Action? InterruptCheck
    {
        get
        {
            var engine = Engine;
            var cancellationToken = HostCancellationToken;
            if (!cancellationToken.CanBeCanceled)
                return engine is null ? null : engine.CheckInterrupt;

            return () =>
            {
                cancellationToken.ThrowIfCancellationRequested();
                engine?.CheckInterrupt();
            };
        }
    }

    /// <summary>Throws when the running script must stop, or when the operation of the host is canceled (see <see cref="InterruptCheck"/>).</summary>
    public static void CheckInterrupt()
    {
        HostCancellationToken.ThrowIfCancellationRequested();
        Engine?.CheckInterrupt();
    }

    /// <summary>The cancellation token of the operation of the host that runs on the current thread (see <see cref="EnterHostOperation"/>).</summary>
    [field: ThreadStatic]
    internal static CancellationToken HostCancellationToken { get; set; }

    /// <summary>Starts an operation of the host: its work on the current thread stops when the token is canceled, until the scope is disposed.</summary>
    public static HostOperationScope EnterHostOperation(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var scope = new HostOperationScope(HostCancellationToken);
        HostCancellationToken = cancellationToken;
        return scope;
    }

    /// <summary>The scope of an operation of the host (see <see cref="EnterHostOperation"/>).</summary>
    public readonly struct HostOperationScope(CancellationToken previous) : IDisposable
    {
        public void Dispose() => HostCancellationToken = previous;
    }

    /// <summary>
    /// Runs a long computation that checks a cancellation token, on the current thread: the token is canceled when the running
    /// script must stop (its timeout, the cancellation of the host), or when the operation of the host is canceled. The memory limit
    /// of the script does not cancel the token. In the browser, whose single thread does not run the timers during the computation, the
    /// timeout does not cancel the token either: call <see cref="InterruptCheck"/> too.
    /// </summary>
    public static void RunCancelable(Action<CancellationToken> computation)
    {
        var hostCancellationToken = HostCancellationToken;
        var engine = Engine;
        using var source = engine?.CreateInterruptCancellationTokenSource(hostCancellationToken);
        if (source is null)
        {
            computation(hostCancellationToken);
            return;
        }

        try
        {
            computation(source.Token);
        }
        catch (OperationCanceledException) when (source.IsCancellationRequested)
        {
            // The engine gives the reason why the script stops. A timer is not as precise as the clock of the engine
            for (var i = 0; i < 100; i++)
            {
                hostCancellationToken.ThrowIfCancellationRequested();
                engine!.CheckInterrupt();
                Thread.Sleep(1);
            }

            throw;
        }
    }

    /// <summary>Throws when allocating <paramref name="byteCount"/> bytes would exceed the memory limit of the running script.</summary>
    public static void EnsureCanAllocate(long byteCount) => Engine?.EnsureCanAllocate(byteCount);

    /// <summary>
    /// Throws when allocating an array of <paramref name="length"/> items would exceed the memory limit of the running script. It
    /// is cheap for the small arrays, which are not checked.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void EnsureCanAllocateArray<T>(long length)
    {
        if (length >= MinCheckedArrayLength)
        {
            EnsureCanAllocate(length * Unsafe.SizeOf<T>());
        }
    }

    /// <summary>
    /// Returns whether <paramref name="byteCount"/> bytes can be allocated without exceeding the memory limit of the running
    /// script, for the operations whose specification reports the failure of the allocation to the script.
    /// </summary>
    public static bool CanAllocate(long byteCount) => Engine?.CanAllocate(byteCount) ?? true;

    /// <summary>
    /// Runs, on another thread, a long computation that does not check the limits of the running script by itself, while the
    /// current thread waits for it and calls <paramref name="checkInterrupt"/> (e.g. <see cref="InterruptCheck"/>). When it
    /// throws, the token of the computation is canceled, and the current thread waits for the end of the computation if
    /// <paramref name="waitForCancellation"/> is true (else, it goes on without its result). When there is nothing to check, or in
    /// the browser, which has a single thread, the computation runs on the current thread.
    /// </summary>
    public static T RunInterruptible<T>(Func<CancellationToken, T> computation, Action? checkInterrupt, bool waitForCancellation)
    {
        if (OperatingSystem.IsBrowser() || checkInterrupt is null)
            return computation(CancellationToken.None);

        // Not disposed when the computation goes on without this thread
        var cancellation = new CancellationTokenSource();
        var token = cancellation.Token;
        var task = Task.Factory.StartNew(() => computation(token), CancellationToken.None, TaskCreationOptions.LongRunning | TaskCreationOptions.DenyChildAttach, TaskScheduler.Default);
        try
        {
            while (Task.WaitAny([task], InterruptCheckInterval) < 0)
            {
                checkInterrupt();
            }
        }
        catch
        {
            cancellation.Cancel();
            if (waitForCancellation)
            {
                Task.WaitAny(task);
            }

            _ = task.ContinueWith(static t => _ = t.Exception, CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            throw;
        }

        cancellation.Dispose();
        return task.GetAwaiter().GetResult();
    }

    /// <summary>The engine of the running script, or null when no script is running (the operation is called by the host).</summary>
    public static ScriptEngine? Engine => (ScriptEngine.RunningEngine ?? GlobalScope.Current?.ScriptEngine) is { IsScriptRunning: true } engine ? engine : null;
}
