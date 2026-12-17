using System.Diagnostics;
using System.Globalization;
using System.Runtime.ExceptionServices;

namespace Meziantou.Framework.WebPlatform.Tests;

/// <summary>
/// Runs the operations of the tests that check that an operation does not take a quadratic or an exponential time, and
/// checks the CPU time of the thread that runs them. On a busy CI runner, most of the wall-clock time of such a test is spent
/// waiting for a core: the test processes of the target frameworks run side by side, each of them runs as many tests as
/// there are cores, and the deep documents of other tests take seconds each. A test with an xunit Timeout even waits in the
/// queue of the test scheduler (the aggressive algorithm runs the tests on as many threads as there are cores) while its
/// timeout runs: before it starts, and after each await. A wall-clock limit thus fails tests that do no more work than they
/// do alone, while the CPU time only grows with the work.
/// </summary>
internal static class CpuTimeBudget
{
    /// <summary>
    /// The wall-clock time after which an operation that does not end (e.g. an exponential one) fails the test, instead of
    /// running until the test host kills the test run. It is far longer than the operations take on a loaded runner.
    /// </summary>
    private static readonly TimeSpan HangTimeout = TimeSpan.FromMinutes(5);

    /// <summary>
    /// Runs <paramref name="operation"/> on a new thread, whose stack has the default size of the threads of the test
    /// scheduler, and fails when its CPU time exceeds <paramref name="budget"/> or when it does not end. The time spent on
    /// the threads that continue a deep recursion (<c>StackGuard</c>) is not counted.
    /// </summary>
    public static T Run<T>(string description, TimeSpan budget, Func<T> operation)
    {
        T result = default!;
        ExceptionDispatchInfo? exception = null;
        var cpuTime = TimeSpan.Zero;
        var thread = new Thread(() =>
        {
            var stopwatch = ThreadCpuStopwatch.StartNew();
            try
            {
                result = operation();
            }
#pragma warning disable CA1031 // The exception is rethrown by the test thread
            catch (Exception ex)
#pragma warning restore CA1031
            {
                exception = ExceptionDispatchInfo.Capture(ex);
            }
            finally
            {
                cpuTime = stopwatch.Elapsed;
            }
        })
        {
            IsBackground = true,
            Name = description,
        };

        var wallClock = Stopwatch.StartNew();
        thread.Start();
        Assert.True(thread.Join(HangTimeout), $"{description} did not end within {HangTimeout.TotalMinutes:F0} minutes.");
        TestContext.Current.TestOutputHelper?.WriteLine(string.Create(CultureInfo.InvariantCulture, $"{description}: {cpuTime.TotalSeconds:F2} s of CPU time, {wallClock.Elapsed.TotalSeconds:F2} s of wall-clock time"));
        exception?.Throw();
        Assert.True(cpuTime < budget, $"{description} took {cpuTime.TotalSeconds:F2} s of CPU time, more than {budget.TotalSeconds:F0} s.");
        return result;
    }
}
