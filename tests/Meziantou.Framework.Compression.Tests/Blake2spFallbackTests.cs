using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics.X86;
using System.Text.RegularExpressions;

namespace Meziantou.Framework.Compression.Tests;

/// <summary>
/// BLAKE2sp picks its path from the instruction sets of the processor: the AVX2 path, with the rotations of AVX-512 when
/// the processor has them, or the scalar code. A test process only runs the widest one, so these tests run
/// <see cref="Blake2spTests"/> again in a child process with an instruction set turned off by the runtime setting that
/// does it. A setting that changes nothing on this machine is skipped. They only run on x64: the other architectures
/// always use the scalar code.
/// </summary>
public sealed partial class Blake2spFallbackTests
{
    public static TheoryData<string> Settings => ["DOTNET_EnableAVX512", "DOTNET_EnableAVX2", "DOTNET_EnableHWIntrinsic"];

    [Theory]
    [MemberData(nameof(Settings))]
    public async Task Blake2spMatchesTheReferenceWithAnInstructionSetTurnedOff(string setting)
    {
        if (RuntimeInformation.ProcessArchitecture is not Architecture.X64)
            global::Xunit.Assert.Skip("BLAKE2sp is only vectorized on x64.");

        var changesSomething = setting switch
        {
            "DOTNET_EnableAVX512" => Avx512F.VL.IsSupported,
            _ => Avx2.IsSupported,
        };
        if (!changesSomething)
            global::Xunit.Assert.Skip($"{setting}=0 turns off nothing on this processor.");

        if (Environment.GetEnvironmentVariable(setting) is "0")
            global::Xunit.Assert.Skip($"{setting}=0 is already set for this process.");

        var assemblyPath = typeof(Blake2spTests).Assembly.Location;
        var processPath = Environment.ProcessPath ?? throw new InvalidOperationException("The path of the test process is unknown.");
        var startInfo = new ProcessStartInfo(processPath)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };

        // The tests run in the apphost of the test assembly, or in the dotnet host when they are started with 'dotnet exec'
        if (Path.GetFileNameWithoutExtension(processPath).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
        {
            startInfo.ArgumentList.Add("exec");
            startInfo.ArgumentList.Add(assemblyPath);
        }

        var resultsDirectory = Directory.CreateTempSubdirectory("meziantou-compression-blake2sp-");
        foreach (var argument in (string[])["--filter-class", typeof(Blake2spTests).FullName!, "--results-directory", resultsDirectory.FullName, "--progress", "off", "--no-ansi"])
        {
            startInfo.ArgumentList.Add(argument);
        }

        // The settings of the test run of the parent (its connection to 'dotnet test', its reports) are not the child's
        foreach (var name in startInfo.Environment.Keys.Where(name => name.StartsWith("TESTINGPLATFORM_", StringComparison.OrdinalIgnoreCase)).ToList())
        {
            startInfo.Environment.Remove(name);
        }

        startInfo.Environment[setting] = "0";

        using var process = Process.Start(startInfo) ?? throw new InvalidOperationException("The test process did not start.");
        var cancellationToken = TestContext.Current.CancellationToken;
        var outputTask = process.StandardOutput.ReadToEndAsync(cancellationToken);
        var errorTask = process.StandardError.ReadToEndAsync(cancellationToken);
        try
        {
            await process.WaitForExitAsync(cancellationToken);
        }
        catch (OperationCanceledException)
        {
            process.Kill(entireProcessTree: true);
            throw;
        }
        finally
        {
            resultsDirectory.Delete(recursive: true);
        }

        var output = await outputTask + await errorTask;

        // The run must not be an empty one that a filter or a handshake failure ended early
        var total = ReadSummaryCount(TotalRegex().Match(output));
        var failed = ReadSummaryCount(FailedRegex().Match(output));
        Assert.True(total is not null && failed is not null, $"The test run printed no summary with {setting}=0 (exit code {process.ExitCode}):{Environment.NewLine}{output}");
        Assert.True(failed is 0, $"The tests of {nameof(Blake2spTests)} failed with {setting}=0 (exit code {process.ExitCode}):{Environment.NewLine}{output}");
        Assert.True(total > 15, $"Too few tests ran with {setting}=0:{Environment.NewLine}{output}");

        // After the run, xunit calls Environment.Exit(1) when the process has not exited within 11 seconds. On a busy CI
        // machine, a child whose tests all passed can hit it although it has no foreground thread: that exit is not a failure.
        var exitedByShutdownTimer = process.ExitCode is 1 && output.Contains("Foreground threads were left running", StringComparison.Ordinal);
        Assert.True(process.ExitCode is 0 || exitedByShutdownTimer, $"The tests of {nameof(Blake2spTests)} failed with {setting}=0 (exit code {process.ExitCode}):{Environment.NewLine}{output}");
    }

    private static int? ReadSummaryCount(Match match) => match.Success ? int.Parse(match.Groups["count"].Value, CultureInfo.InvariantCulture) : null;

    [SuppressMessage("Security", "MA0009:Regular expressions should not be vulnerable to Denial of Service attacks", Justification = "The pattern only reads the output of the test process that this test starts")]
    [GeneratedRegex(@"^\s*total:\s*(?<count>[0-9]+)", RegexOptions.Multiline | RegexOptions.ExplicitCapture)]
    private static partial Regex TotalRegex();

    [SuppressMessage("Security", "MA0009:Regular expressions should not be vulnerable to Denial of Service attacks", Justification = "The pattern only reads the output of the test process that this test starts")]
    [GeneratedRegex(@"^\s*failed:\s*(?<count>[0-9]+)", RegexOptions.Multiline | RegexOptions.ExplicitCapture)]
    private static partial Regex FailedRegex();
}
