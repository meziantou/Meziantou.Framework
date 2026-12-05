using System.Collections.Concurrent;
using System.Diagnostics;
using Meziantou.Framework.Fuzzing;

namespace Meziantou.Framework.Fuzzing.Tests;

/// <summary>
/// Reports the failed <see cref="Debug.Assert(bool)"/> of the libraries, which the fuzz projects build with their assertions
/// (CheckedBuild). By default, a failed assertion terminates the process (<see cref="Environment.FailFast(string)"/>), which a
/// fuzz campaign reports as a crash but which would stop the whole test run. The listener throws a
/// <see cref="FuzzAssertionException"/> instead, and records the failure for the test that runs the code, so a library that
/// catches the exception does not hide it.
/// </summary>
internal sealed class DebugAssertListener : TraceListener
{
    // The tests run in parallel: each one gets the failures of the code it runs, including on the threads it starts
    private static readonly AsyncLocal<ConcurrentQueue<string>?> CurrentFailures = new();
    private static readonly bool Installed = Install();

    /// <summary>Records the failed assertions of the code that the caller runs from now on, in the returned queue.</summary>
    public static ConcurrentQueue<string> Capture()
    {
        // Reading the field runs its initializer, once and thread-safely
        _ = Installed;
        return CurrentFailures.Value = new ConcurrentQueue<string>();
    }

    public override void Fail(string? message) => Fail(message, detailMessage: null);

    public override void Fail(string? message, string? detailMessage)
    {
        var text = string.IsNullOrEmpty(detailMessage) ? message : message + Environment.NewLine + detailMessage;
        CurrentFailures.Value?.Enqueue(text + Environment.NewLine + new StackTrace(skipFrames: 1, fNeedFileInfo: true));
        throw new FuzzAssertionException("Debug.Assert failed: " + text);
    }

    public override void Write(string? message)
    {
    }

    public override void WriteLine(string? message)
    {
    }

    // A failed assertion goes through the trace listeners once they are initialized
    private static bool Install()
    {
        Trace.Listeners.Clear();
        Trace.Listeners.Add(new DebugAssertListener());
        return true;
    }
}
