using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;
using Meziantou.Framework.WebPlatform.Css.Cascade;
using Meziantou.Framework.WebPlatform.Css.Layout;
using Meziantou.Framework.WebPlatform.Dom;
using Meziantou.Framework.WebPlatform.Rendering;
using Meziantou.Framework.WebPlatform.Scripting;

namespace Meziantou.Framework.WebPlatform.Infra;

/// <summary>
/// Keeps the deep recursions of the rendering (e.g. the layout of deeply nested boxes, whose recursion uses tens of kilobytes
/// of stack per level) from overflowing the stack of the thread, which kills the process: when the stack is nearly exhausted,
/// the recursion continues on a new thread with a large stack while the current thread waits. A browser lays out a deep
/// tree on its main thread (8 MB of stack), while the code of this library runs on the thread of the caller (e.g. a thread
/// pool thread, 1.5 MB on macOS, 1 MB on Windows).
/// </summary>
internal static class StackGuard
{
    // The stack of the thread that continues a recursion (as the threads of the workers)
    private const int StackSize = 16 * 1024 * 1024;

    /// <summary>
    /// The number of threads that a recursion can chain: each of them waits, with its stack nearly full, until the recursion
    /// completes, so this bounds the stack of a recursion to 512 MB. The layout of a tree nested 10,000 levels deep chains 16
    /// threads (23 in a debug build); a deeper recursion throws an <see cref="InsufficientExecutionStackException"/>.
    /// </summary>
    internal const int MaxChainedThreads = 32;

    /// <summary>The number of threads chained by the recursion that runs on the current thread (settable for the tests).</summary>
    [field: ThreadStatic]
    internal static int ChainedThreads { get; set; }

    /// <summary>Makes the current thread unable to start another one, as in a browser application (for the tests).</summary>
    [field: ThreadStatic]
    internal static bool SimulatesBrowser { get; set; }

    /// <summary>Whether the stack of the current thread has enough space for another level of a recursion.</summary>
    public static bool HasSufficientStack => RuntimeHelpers.TryEnsureSufficientExecutionStack();

    /// <summary>Whether <see cref="RunOnNewStack"/> can start another thread: a browser application cannot, and a recursion chains a limited number of threads.</summary>
    public static bool CanRunOnNewStack => !OperatingSystem.IsBrowser() && !SimulatesBrowser && ChainedThreads < MaxChainedThreads;

    /// <summary>
    /// Runs <paramref name="function"/> on a new thread with a large stack and returns its result (or rethrows its exception)
    /// once it completes. The current thread waits, so the objects are not shared concurrently; the thread-static state that
    /// the rendering reads (the current and entry global objects, the page break rules of the flow being collected) is
    /// copied to the new thread. The memory allocated by the new thread counts toward the memory limit of the running script.
    /// </summary>
    public static T RunOnNewStack<T>(Func<T> function)
    {
        // A browser application cannot start a thread: the recursion stops instead of overflowing the stack
        if (OperatingSystem.IsBrowser() || SimulatesBrowser)
            throw new InsufficientExecutionStackException();

        // The recursion is too deep (e.g. a tree nested too deep): it stops instead of using more memory
        var chainedThreads = ChainedThreads + 1;
        if (chainedThreads > MaxChainedThreads)
            throw new InsufficientExecutionStackException();

        var currentGlobalDocument = Document.CurrentGlobalDocumentOrNull;
        var entryGlobalDocument = Document.EntryGlobalDocument;
        var currentWorkerGlobal = GlobalScope.CurrentWorkerGlobal;
        var pageBreakRules = PageBreakRules.Current;
        var gamutScope = DisplayColor.CurrentGamutScope;
        var paintsUnvisitedColors = ComputedStyle.PaintsUnvisitedColors;

        var runningEngine = ScriptEngine.RunningEngine;
        var hostCancellationToken = RunningScript.HostCancellationToken;
        var limitedEngine = RunningScript.Engine;
        var allocatedBytes = limitedEngine?.CurrentThreadAllocatedBytes ?? 0;

        T result = default!;
        ExceptionDispatchInfo? exception = null;
        var thread = new Thread(() =>
        {
            ChainedThreads = chainedThreads;
            Document.CurrentGlobalDocumentOrNull = currentGlobalDocument;
            Document.EntryGlobalDocument = entryGlobalDocument;
            GlobalScope.CurrentWorkerGlobal = currentWorkerGlobal;
            PageBreakRules.Current = pageBreakRules;
            DisplayColor.CurrentGamutScope = gamutScope;
            ComputedStyle.PaintsUnvisitedColors = paintsUnvisitedColors;
            ScriptEngine.RunningEngine = runningEngine;
            RunningScript.HostCancellationToken = hostCancellationToken;
            if (limitedEngine is not null)
            {
                limitedEngine.CurrentThreadAllocatedBytes = allocatedBytes;
            }

            try
            {
                result = function();
            }
#pragma warning disable CA1031 // The exception is rethrown by the waiting thread
            catch (Exception ex)
#pragma warning restore CA1031
            {
                exception = ExceptionDispatchInfo.Capture(ex);
            }

            allocatedBytes = limitedEngine?.CurrentThreadAllocatedBytes ?? 0;
        }, StackSize)
        {
            IsBackground = true,
            Name = "Deep recursion",
        };

        thread.Start();
        thread.Join();
        if (limitedEngine is not null)
        {
            limitedEngine.CurrentThreadAllocatedBytes = allocatedBytes;
        }

        exception?.Throw();
        return result;
    }
}
