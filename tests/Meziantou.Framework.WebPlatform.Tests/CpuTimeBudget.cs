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
/// <remarks>
/// The CPU time still depends on the machine: the virtual machines of the macOS runners take about 8 times the CPU time of a
/// desktop computer for the same work. The budgets are the times of a desktop computer, and are multiplied by the slowdown of
/// the machine, which a reference work measures on the thread of the operation. The tests that use a budget also disable the
/// parallelization: the garbage collections that the documents of the other tests cause run on the thread that allocates, and
/// can take most of its CPU time.
/// </remarks>
internal static class CpuTimeBudget
{
    /// <summary>
    /// The wall-clock time after which an operation that does not end (e.g. an exponential one) fails the test, instead of
    /// running until the test host kills the test run. It is far longer than the operations take on a loaded runner.
    /// </summary>
    private static readonly TimeSpan HangTimeout = TimeSpan.FromMinutes(5);

    /// <summary>The number of iterations of the reference work.</summary>
    private const int ReferenceWorkIterations = 1_000_000;

    /// <summary>
    /// The CPU time of <see cref="RunReferenceWork(int)"/> with <see cref="ReferenceWorkIterations"/> iterations on the desktop
    /// computer that measured the budgets (Release).
    /// </summary>
    private static readonly TimeSpan ReferenceWorkTime = TimeSpan.FromMilliseconds(250);

    /// <summary>
    /// Runs <paramref name="operation"/> on a new thread, whose stack has the default size of the threads of the test
    /// scheduler, and fails when its CPU time exceeds <paramref name="budget"/>, multiplied by the slowdown of the machine, or
    /// when it does not end. The time spent on the threads that continue a deep recursion (<c>StackGuard</c>) is not counted.
    /// </summary>
    public static T Run<T>(string description, TimeSpan budget, Func<T> operation)
    {
        T result = default!;
        ExceptionDispatchInfo? exception = null;
        var cpuTime = TimeSpan.Zero;
        var slowdown = 1.0;
        var thread = new Thread(() =>
        {
            var slowdownBefore = MeasureSlowdown();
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

            slowdown = Math.Max(slowdownBefore, MeasureSlowdown());
        })
        {
            IsBackground = true,
            Name = description,
        };

        var wallClock = Stopwatch.StartNew();
        thread.Start();
        Assert.True(thread.Join(HangTimeout), $"{description} did not end within {HangTimeout.TotalMinutes:F0} minutes.");
        TestContext.Current.TestOutputHelper?.WriteLine(string.Create(CultureInfo.InvariantCulture, $"{description}: {cpuTime.TotalSeconds:F2} s of CPU time, {wallClock.Elapsed.TotalSeconds:F2} s of wall-clock time, slowdown of the machine {slowdown:F1}"));
        exception?.Throw();
        var scaledBudget = budget * slowdown;
        Assert.True(cpuTime < scaledBudget, string.Create(CultureInfo.InvariantCulture, $"{description} took {cpuTime.TotalSeconds:F2} s of CPU time, more than {scaledBudget.TotalSeconds:F2} s ({budget.TotalSeconds:F2} s on the reference computer, slowdown of the machine {slowdown:F1})."));
        return result;
    }

    /// <summary>
    /// Returns how many times longer than on the reference computer the current thread takes for the same work, at least 1. The
    /// work takes about 0.25 s on the reference computer: the CPU time of a thread is counted in steps of 15.6 ms on Windows.
    /// </summary>
    private static double MeasureSlowdown()
    {
        // A small run compiles the code
        _ = RunReferenceWork(1_000);
        var stopwatch = ThreadCpuStopwatch.StartNew();
        _ = RunReferenceWork(ReferenceWorkIterations);
        return Math.Max(1, stopwatch.Elapsed.TotalSeconds / ReferenceWorkTime.TotalSeconds);
    }

    /// <summary>A work like the one of the documents: allocations, hash lookups, string building and a sort.</summary>
    private static int RunReferenceWork(int iterations)
    {
        var groups = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        for (var i = 0; i < iterations; i++)
        {
            var key = (i % 2_000).ToString(CultureInfo.InvariantCulture);
            if (!groups.TryGetValue(key, out var group))
            {
                group = [];
                groups.Add(key, group);
            }

            group.Add(string.Concat(key, "-", (i * 7919L % 100_003).ToString(CultureInfo.InvariantCulture)));
        }

        var count = 0;
        foreach (var group in groups.Values)
        {
            group.Sort(StringComparer.Ordinal);
            count += group[0].Length;
        }

        return count;
    }
}
