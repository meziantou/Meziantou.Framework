using System.Diagnostics;
using System.Runtime.Versioning;
using Meziantou.Xunit;

namespace Meziantou.Framework.Diagnostics.Tests;

public sealed class MemoryDumpTests
{
    [Theory, RunIf(TestOperatingSystems.Windows | TestOperatingSystems.Linux | TestOperatingSystems.MacOS)]
    [InlineData(MemoryDumpType.Normal)]
    [InlineData(MemoryDumpType.WithHeap)]
    [InlineData(MemoryDumpType.Triage)]
    [InlineData(MemoryDumpType.Full)]
    public void Write(MemoryDumpType dumpType)
    {
        using var temporaryDirectory = TemporaryDirectory.Create();
        var path = temporaryDirectory / "dump.dmp";

        MemoryDump.Write(path, dumpType);

        AssertIsDump(path);
    }

    [Fact, RunIf(TestOperatingSystems.Windows | TestOperatingSystems.Linux | TestOperatingSystems.MacOS)]
    public async Task WriteAsync()
    {
        await using var temporaryDirectory = TemporaryDirectory.Create();
        var path = temporaryDirectory / "dump.dmp";

        await MemoryDump.WriteAsync(path, MemoryDumpType.Normal, TestContext.Current.CancellationToken);

        AssertIsDump(path);
    }

    [Fact, RunIf(TestOperatingSystems.Windows | TestOperatingSystems.Linux | TestOperatingSystems.MacOS)]
    public void Write_OverwritesExistingFile()
    {
        using var temporaryDirectory = TemporaryDirectory.Create();
        var path = temporaryDirectory.CreateTextFile("dump.dmp", "existing content");

        MemoryDump.Write(path, MemoryDumpType.Normal);

        AssertIsDump(path);
        Assert.Single(Directory.GetFiles(temporaryDirectory.FullPath));
    }

    [Fact, RunIf(TestOperatingSystems.Linux | TestOperatingSystems.MacOS)]
    [UnsupportedOSPlatform("windows")]
    public void Write_OnlyTheUserCanReadTheFile()
    {
        using var temporaryDirectory = TemporaryDirectory.Create();
        var newPath = temporaryDirectory / "new.dmp";
        var existingPath = temporaryDirectory.CreateTextFile("existing.dmp", "existing content");
        File.SetUnixFileMode(existingPath, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead | UnixFileMode.OtherRead);

        MemoryDump.Write(newPath, MemoryDumpType.Normal);
        MemoryDump.Write(existingPath, MemoryDumpType.Normal);

        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(newPath));
        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(existingPath));
        AssertIsDump(existingPath);
    }

    [Fact, RunIf(TestOperatingSystems.Linux | TestOperatingSystems.MacOS)]
    public void Write_ReplacesASymbolicLink()
    {
        using var temporaryDirectory = TemporaryDirectory.Create();
        var target = temporaryDirectory.CreateTextFile("target.txt", "existing content");
        var path = temporaryDirectory / "dump.dmp";
        File.CreateSymbolicLink(path, target);

        MemoryDump.Write(path, MemoryDumpType.Normal);

        Assert.Equal("existing content", File.ReadAllText(target));
        Assert.Null(new FileInfo(path).LinkTarget);
        AssertIsDump(path);
    }

    // On Windows, the dump is synchronous: it cannot be canceled once it is started.
    // The dumps are serialized: beside another test, the token would cancel the wait for its dump, before createdump is started.
    [Fact(DisableParallelization = true), RunIf(TestOperatingSystems.Linux | TestOperatingSystems.MacOS)]
    public async Task WriteAsync_CancellationKeepsExistingFile()
    {
        // createdump is started when WriteAsync returns, and it can suspend the process before the token is canceled. The dump
        // is then complete when the process resumes, so the cancellation has no effect.
        const int MaxAttempts = 20;
        var isCanceled = false;
        for (var attempt = 0; attempt < MaxAttempts && !isCanceled; attempt++)
        {
            await using var temporaryDirectory = TemporaryDirectory.Create();
            var path = temporaryDirectory.CreateTextFile("dump.dmp", "existing content");
            using var cancellationTokenSource = new CancellationTokenSource();

            var task = MemoryDump.WriteAsync(path, MemoryDumpType.Full, cancellationTokenSource.Token);
            await cancellationTokenSource.CancelAsync();

            var exception = await Record.ExceptionAsync(() => task);
            if (exception is null)
            {
                AssertIsDump(path);
            }
            else
            {
                Assert.IsAssignableTo<OperationCanceledException>(exception);
                Assert.Equal("existing content", await File.ReadAllTextAsync(path, TestContext.Current.CancellationToken));
                isCanceled = true;
            }

            Assert.Single(Directory.GetFiles(temporaryDirectory.FullPath));
        }

        Assert.True(isCanceled, $"No dump was canceled in {MaxAttempts} attempts");
    }

    [Fact, RunIf(TestOperatingSystems.Linux | TestOperatingSystems.MacOS)]
    public async Task Write_NamedPipe()
    {
        await using var temporaryDirectory = TemporaryDirectory.Create();
        var pipePath = temporaryDirectory / "dump.pipe";
        var path = temporaryDirectory / "dump.dmp";

        // The process is suspended during the dump, so another process must read the pipe
        using var reader = StartShell($"mkfifo '{pipePath}' && echo ready && cat '{pipePath}' > '{path}'");
        Assert.Equal("ready", await reader.StandardOutput.ReadLineAsync(TestContext.Current.CancellationToken));

        MemoryDump.Write(pipePath, MemoryDumpType.Normal);
        await reader.WaitForExitAsync(TestContext.Current.CancellationToken);

        Assert.Equal(0, reader.ExitCode);
        AssertIsDump(path);

        using var check = StartShell($"test -p '{pipePath}'");
        await check.WaitForExitAsync(TestContext.Current.CancellationToken);
        Assert.Equal(0, check.ExitCode);
        Assert.HasCount(2, Directory.GetFiles(temporaryDirectory.FullPath));

        static Process StartShell(string script)
        {
            var process = Process.Start(new ProcessStartInfo("/bin/sh", ["-c", script]) { UseShellExecute = false, RedirectStandardOutput = true });
            Assert.NotNull(process);
            return process;
        }
    }

    [Fact, RunIf(TestOperatingSystems.Windows | TestOperatingSystems.Linux | TestOperatingSystems.MacOS)]
    public async Task Write_FailureLeavesNoTemporaryFile()
    {
        await using var temporaryDirectory = TemporaryDirectory.Create();
        var path = temporaryDirectory / "directory";
        var existingFile = temporaryDirectory.CreateTextFile("directory/file.txt", "existing content");

        // The dump cannot replace a directory
        var exception = await Record.ExceptionAsync(() => MemoryDump.WriteAsync(path, MemoryDumpType.Normal, TestContext.Current.CancellationToken));
        Assert.True(exception is IOException or UnauthorizedAccessException, exception?.ToString());
        exception = Record.Exception(() => MemoryDump.Write(path, MemoryDumpType.Normal));
        Assert.True(exception is IOException or UnauthorizedAccessException, exception?.ToString());

        Assert.Equal("existing content", await File.ReadAllTextAsync(existingFile, TestContext.Current.CancellationToken));
        Assert.Empty(Directory.GetFiles(temporaryDirectory.FullPath));
    }

    [Fact, RunIf(TestOperatingSystems.Windows | TestOperatingSystems.Linux | TestOperatingSystems.MacOS)]
    public void Write_FileNameContainsPercent()
    {
        using var temporaryDirectory = TemporaryDirectory.Create();
        var path = temporaryDirectory / "dump-%p-%%.dmp";

        MemoryDump.Write(path, MemoryDumpType.Normal);

        AssertIsDump(path);
        Assert.Single(Directory.GetFiles(temporaryDirectory.FullPath));
    }

    [Fact]
    public void Write_InvalidDumpType()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => MemoryDump.Write("dump.dmp", (MemoryDumpType)42));
    }

    private static void AssertIsDump(string path)
    {
        var header = new byte[4];
        using (var stream = File.OpenRead(path))
        {
            stream.ReadExactly(header);
        }

        byte[] expected = true switch
        {
            _ when OperatingSystem.IsWindows() => "MDMP"u8.ToArray(),
            _ when OperatingSystem.IsLinux() => [0x7F, (byte)'E', (byte)'L', (byte)'F'],
            _ when OperatingSystem.IsMacOS() => [0xCF, 0xFA, 0xED, 0xFE], // MH_MAGIC_64
            _ => throw new PlatformNotSupportedException(),
        };

        Assert.Equal(expected, header);
    }
}
