using System.Runtime.ExceptionServices;
using System.Runtime.Versioning;

namespace Meziantou.Framework.WebPlatform.WebGpu;

/// <summary>
/// Runs the workgroups of a dispatch on the thread of the commands and on threads of the thread pool. The thread of the
/// commands takes part, so the workgroups run even when the thread pool has no thread available, and it checks the
/// interruption of the script while it waits for the other threads.
/// </summary>
[UnsupportedOSPlatform("browser")]
internal sealed class WorkgroupRunner<TState> : IDisposable
{
    /// <summary>The time between two checks of the interruption while the workgroups of the other threads end.</summary>
    private static readonly TimeSpan InterruptCheckInterval = TimeSpan.FromMilliseconds(10);

    private readonly Lock _lock = new();
    private readonly ManualResetEventSlim _helpersEnded = new(initialState: true);
    private readonly ShaderBudget _budget;
    private readonly long _count;
    private readonly long _chunk;
    private readonly Func<bool, TState> _createState;
    private readonly Action<TState, long> _run;
    private readonly Action<TState> _releaseState;
    private long _next;
    private int _activeHelpers;
    private bool _isClosed;
    private volatile ExceptionDispatchInfo? _failure;

    private WorkgroupRunner(long count, int threads, ShaderBudget budget, Func<bool, TState> createState, Action<TState, long> run, Action<TState> releaseState)
    {
        _count = count;
        _budget = budget;
        _createState = createState;
        _run = run;
        _releaseState = releaseState;

        // The threads take several small workgroups at once: they do not contend for the counter
        _chunk = Math.Clamp(count / (threads * 16L), 1, 256);
    }

    /// <summary>Runs <paramref name="run"/> for each index lower than <paramref name="count"/>, on at most <paramref name="threads"/> threads.</summary>
    /// <param name="count">The number of workgroups.</param>
    /// <param name="threads">The maximum number of threads, with the current one.</param>
    /// <param name="budget">The budget, whose interruption is checked by the current thread.</param>
    /// <param name="createState">Creates the state of a thread; the parameter is true for the helper threads.</param>
    /// <param name="run">Runs a workgroup.</param>
    /// <param name="releaseState">Releases the state of a thread that ran its workgroups without error.</param>
    public static void Run(long count, int threads, ShaderBudget budget, Func<bool, TState> createState, Action<TState, long> run, Action<TState> releaseState)
    {
        using var runner = new WorkgroupRunner<TState>(count, threads, budget, createState, run, releaseState);
        var helpers = (int)Math.Min(threads, count) - 1;
        for (var i = 0; i < helpers; i++)
        {
            _ = Task.Run(runner.RunHelper, CancellationToken.None);
        }

        runner.RunAndWait();
    }

    private void RunAndWait()
    {
        try
        {
            RunWorkgroups(isHelperThread: false);
        }
#pragma warning disable CA1031 // The exception is rethrown once the other threads stopped
        catch (Exception ex)
#pragma warning restore CA1031
        {
            Fail(ex);
        }

        lock (_lock)
        {
            // The helpers that did not start yet have nothing to do
            _isClosed = true;
        }

        while (!_helpersEnded.Wait(InterruptCheckInterval, CancellationToken.None))
        {
            if (_failure is not null)
                continue;

            try
            {
                _budget.CheckInterrupt();
            }
#pragma warning disable CA1031 // The exception is rethrown once the other threads stopped
            catch (Exception ex)
#pragma warning restore CA1031
            {
                Fail(ex);
            }
        }

        _failure?.Throw();
    }

    public void Dispose()
    {
        // The last helper sets the event in the lock, and the helpers that did not start do not use it
        lock (_lock)
        {
            _helpersEnded.Dispose();
        }
    }

    private void RunHelper()
    {
        lock (_lock)
        {
            if (_isClosed)
                return;

            _activeHelpers++;
            _helpersEnded.Reset();
        }

        try
        {
            RunWorkgroups(isHelperThread: true);
        }
        catch (ShaderStoppedException)
        {
        }
#pragma warning disable CA1031 // The exception is rethrown by the thread of the commands
        catch (Exception ex)
#pragma warning restore CA1031
        {
            Fail(ex);
        }

        lock (_lock)
        {
            _activeHelpers--;
            if (_activeHelpers == 0)
            {
                _helpersEnded.Set();
            }
        }
    }

    private void RunWorkgroups(bool isHelperThread)
    {
        if (Volatile.Read(ref _next) >= _count)
            return;

        var state = _createState(isHelperThread);
        while (_failure is null)
        {
            var start = Interlocked.Add(ref _next, _chunk) - _chunk;
            if (start >= _count)
                break;

            var end = Math.Min(_count, start + _chunk);
            for (var index = start; index < end; index++)
            {
                _run(state, index);
            }
        }

        _releaseState(state);
    }

    /// <summary>Records the first failure, and stops the other threads.</summary>
    private void Fail(Exception exception)
    {
        lock (_lock)
        {
            _failure ??= ExceptionDispatchInfo.Capture(exception);
        }

        _budget.Stop();
    }
}
