using System.Globalization;
using System.Runtime.Versioning;
using Meziantou.Framework.Diagnostics;

[assembly: AssemblyFixture(typeof(Meziantou.Framework.WebPlatform.Wpt.WptShutdownWatchdog))]

namespace Meziantou.Framework.WebPlatform.Wpt;

/// <summary>
/// Writes a memory dump of the test process when it is still running long after its last test, to find what blocks its
/// exit: xunit kills a process that does not exit soon after the end of the run, which fails the run although every test
/// passed, and leaves nothing to investigate. The dump is written to the folder of the test results (the
/// <c>TestResultsDirectory</c> environment variable, which CI sets and uploads), and only when the variable is set.
/// </summary>
/// <remarks>
/// A run exits about a second after its last test. xunit waits <c>shutdownForegroundThreadWaitSeconds</c> (see
/// <c>xunit.runner.json</c>) after the end of the run before it kills the process, which leaves the time to write the dump.
/// </remarks>
public sealed class WptShutdownWatchdog : IDisposable
{
    private const string ResultsDirectoryVariable = "TestResultsDirectory";
    private static readonly TimeSpan DumpDelay = TimeSpan.FromSeconds(10);

    public void Dispose()
    {
        var directory = Environment.GetEnvironmentVariable(ResultsDirectoryVariable);
        if (string.IsNullOrEmpty(directory))
            return;

        // The fixture is disposed after the last test: the process exits soon after, which ends this background thread
        var thread = new Thread(() => Run(directory))
        {
            IsBackground = true,
            Name = "WPT shutdown watchdog",
        };
        thread.Start();
    }

    private static void Run(string directory)
    {
        Thread.Sleep(DumpDelay);
        if (OperatingSystem.IsWindowsVersionAtLeast(8, 1) || OperatingSystem.IsLinux() || OperatingSystem.IsMacOS())
        {
            WriteDump(directory);
        }
    }

    [SupportedOSPlatform("windows8.1")]
    [SupportedOSPlatform("linux")]
    [SupportedOSPlatform("macos")]
    private static void WriteDump(string directory)
    {
        var path = Path.Combine(directory, string.Create(CultureInfo.InvariantCulture, $"Meziantou.Framework.WebPlatform.Wpt_net{Environment.Version.Major}.0_{Environment.ProcessId}_shutdown.dmp"));
        Console.Error.WriteLine($"The test process is still running {DumpDelay.TotalSeconds} seconds after its last test. Writing a memory dump to '{path}'");
        try
        {
            Directory.CreateDirectory(directory);
            MemoryDump.Write(path, MemoryDumpType.WithHeap);
            // The run may still pass if the process exits before xunit kills it: the annotation shows that the artifact has a dump
            var prefix = Environment.GetEnvironmentVariable("GITHUB_ACTIONS") is "true" ? "::warning::" : "";
            Console.Error.WriteLine($"{prefix}The test process was still running {DumpDelay.TotalSeconds} seconds after its last test. Memory dump written to '{path}'");
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"Cannot write the memory dump: {ex}");
        }
    }
}
