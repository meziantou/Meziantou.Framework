using System.Diagnostics;

namespace Meziantou.Framework.SnapshotTesting.Tool.Tests;

public sealed class SnapshotTestingToolTests(ITestOutputHelper testOutputHelper)
{
    [Fact]
    public async Task Approve_OverwritesVerifiedFile()
    {
        await using var temp = TemporaryDirectory.Create();
        var actualPath = await temp.CreateTextFileAsync("__snapshots__/sample.actual.txt", "new-value", XunitCancellationToken);
        var verifiedPath = await temp.CreateTextFileAsync("__snapshots__/sample.verified.txt", "old-value", XunitCancellationToken);

        var result = await RunTool(["approve", "--folder", temp.FullPath]);

        Assert.Equal(0, result.ExitCode);
        Assert.False(File.Exists(actualPath));
        Assert.Equal("new-value", await File.ReadAllTextAsync(verifiedPath));
    }

    [Theory]
    [InlineData("sample.actual.g.cs", "sample.verified.g.cs")]
    [InlineData("sample.actual.d.ts", "sample.verified.d.ts")]
    [InlineData("Parse.actual.value.actual.txt", "Parse.actual.value.verified.txt")]
    public async Task Approve_MapsTheActualFileToItsVerifiedFile(string actualFileName, string verifiedFileName)
    {
        await using var temp = TemporaryDirectory.Create();
        var actualPath = await temp.CreateTextFileAsync("__snapshots__/" + actualFileName, "new-value", XunitCancellationToken);

        var result = await RunTool(["approve", "--folder", temp.FullPath]);

        Assert.Equal(0, result.ExitCode);
        Assert.False(File.Exists(actualPath));
        Assert.Equal([verifiedFileName], [.. Directory.GetFiles(temp.GetFullPath("__snapshots__")).Select(path => Path.GetFileName(path))]);
        Assert.Equal("new-value", await File.ReadAllTextAsync(temp.GetFullPath("__snapshots__/" + verifiedFileName)));
    }

    [Fact]
    public async Task Approve_DoesNotRenameAVerifiedFileWhoseNameContainsTheActualMarker()
    {
        await using var temp = TemporaryDirectory.Create();
        var verifiedPath = await temp.CreateTextFileAsync("__snapshots__/Parse.actual.value.verified.txt", "committed", XunitCancellationToken);

        var result = await RunTool(["approve", "--folder", temp.FullPath]);

        Assert.Equal(0, result.ExitCode);
        Assert.Contains("Found 0 snapshot(s).", result.Output);
        Assert.Equal("committed", await File.ReadAllTextAsync(verifiedPath));
        Assert.Single(Directory.GetFiles(temp.GetFullPath("__snapshots__")));
    }

    [Fact]
    public async Task Approve_DeletesTheDiffFilesOfTheApprovedSnapshots()
    {
        await using var temp = TemporaryDirectory.Create();
        await temp.CreateTextFileAsync("__snapshots__/a.actual.jpg", "new-value", XunitCancellationToken);
        await temp.CreateTextFileAsync("__snapshots__/a.diff.jpg", "diff", XunitCancellationToken);
        await temp.CreateTextFileAsync("__snapshots__/a.diff.jpg.png", "diff", XunitCancellationToken);
        await temp.CreateTextFileAsync("__snapshots__/a.diff.png", "diff of another snapshot", XunitCancellationToken);
        await temp.CreateTextFileAsync("__snapshots__/ab.diff.jpg", "diff of another snapshot", XunitCancellationToken);
        await temp.CreateTextFileAsync("__snapshots__/a.diff.jpg.verified.txt", "committed", XunitCancellationToken);

        var result = await RunTool(["approve", "--folder", temp.FullPath]);

        Assert.Equal(0, result.ExitCode);
        Assert.Contains("Found 1 snapshot(s). Approved: 1.", result.Output);
        Assert.Equal(
            ["a.diff.jpg.verified.txt", "a.diff.png", "a.verified.jpg", "ab.diff.jpg"],
            [.. Directory.GetFiles(temp.GetFullPath("__snapshots__")).Select(path => Path.GetFileName(path)).Order(StringComparer.Ordinal)]);
    }

    [Fact]
    public async Task Approve_RecursesByDefault()
    {
        await using var temp = TemporaryDirectory.Create();
        var nestedActualPath = await temp.CreateTextFileAsync("nested/__snapshots__/sample.actual.txt", "nested-value", XunitCancellationToken);

        var result = await RunTool(["approve", "--folder", temp.FullPath]);

        Assert.Equal(0, result.ExitCode);
        Assert.False(File.Exists(nestedActualPath));
        Assert.Equal("nested-value", await File.ReadAllTextAsync(temp.GetFullPath("nested/__snapshots__/sample.verified.txt")));
    }

    [Fact]
    public async Task Approve_DoesNotRecurse_WhenDisabled()
    {
        await using var temp = TemporaryDirectory.Create();
        var rootActualPath = await temp.CreateTextFileAsync("__snapshots__/root.actual.txt", "root-value", XunitCancellationToken);
        var nestedActualPath = await temp.CreateTextFileAsync("nested/__snapshots__/nested.actual.txt", "nested-value", XunitCancellationToken);

        var result = await RunTool(["approve", "--folder", temp.FullPath, "--recurse", "false"]);

        Assert.Equal(0, result.ExitCode);
        Assert.False(File.Exists(rootActualPath));
        Assert.True(File.Exists(nestedActualPath));
        Assert.Equal("root-value", await File.ReadAllTextAsync(temp.GetFullPath("__snapshots__/root.verified.txt")));
    }

    [Fact]
    public async Task Approve_InteractiveMode_AllowsRejectingSnapshots()
    {
        await using var temp = TemporaryDirectory.Create();
        var firstActualPath = await temp.CreateTextFileAsync("__snapshots__/a.actual.txt", "value-a", XunitCancellationToken);
        var secondActualPath = await temp.CreateTextFileAsync("__snapshots__/b.actual.txt", "value-b", XunitCancellationToken);

        var result = await RunTool(
            ["approve", "--folder", temp.FullPath, "--interactive"],
            input: "y\nn\n");

        Assert.Equal(0, result.ExitCode);
        Assert.False(File.Exists(firstActualPath));
        Assert.True(File.Exists(secondActualPath));
        Assert.Equal("value-a", await File.ReadAllTextAsync(temp.GetFullPath("__snapshots__/a.verified.txt")));
        Assert.False(File.Exists(temp.GetFullPath("__snapshots__/b.verified.txt")));
    }

    [Fact]
    public async Task Approve_InteractiveMode_ShowsTheFolderOfEachSnapshot()
    {
        await using var temp = TemporaryDirectory.Create();
        await temp.CreateTextFileAsync("a/__snapshots__/sample.actual.txt", "value-a", XunitCancellationToken);
        await temp.CreateTextFileAsync("b/__snapshots__/sample.actual.txt", "value-b", XunitCancellationToken);

        var result = await RunTool(["approve", "--folder", temp.FullPath, "--interactive"], input: "n\ny\n");

        Assert.Equal(0, result.ExitCode);
        Assert.Contains($"Approve '{Path.Combine("a", "__snapshots__", "sample.actual.txt")}' => 'sample.verified.txt'? [y/N]", result.Output);
        Assert.Contains($"Approve '{Path.Combine("b", "__snapshots__", "sample.actual.txt")}' => 'sample.verified.txt'? [y/N]", result.Output);
        Assert.True(File.Exists(temp.GetFullPath("a/__snapshots__/sample.actual.txt")));
        Assert.Equal("value-b", await File.ReadAllTextAsync(temp.GetFullPath("b/__snapshots__/sample.verified.txt"), XunitCancellationToken));
    }

    [Fact]
    public async Task Approve_OverwritesAReadOnlyVerifiedFile()
    {
        await using var temp = TemporaryDirectory.Create();
        await temp.CreateTextFileAsync("__snapshots__/sample.actual.txt", "new-value", XunitCancellationToken);
        var verifiedPath = await temp.CreateTextFileAsync("__snapshots__/sample.verified.txt", "old-value", XunitCancellationToken);
        File.SetAttributes(verifiedPath, FileAttributes.ReadOnly);

        var result = await RunTool(["approve", "--folder", temp.FullPath]);

        Assert.Equal(0, result.ExitCode);
        Assert.Equal("new-value", await File.ReadAllTextAsync(verifiedPath, XunitCancellationToken));
    }

    [Fact]
    public async Task Approve_UpdatesTheTargetOfAVerifiedFileThatIsALink()
    {
        await using var temp = TemporaryDirectory.Create();
        await temp.CreateTextFileAsync("__snapshots__/sample.actual.txt", "new-value", XunitCancellationToken);
        var target = await temp.CreateTextFileAsync("shared/target.txt", "old-value", XunitCancellationToken);
        var verifiedPath = temp.GetFullPath("__snapshots__/sample.verified.txt");
        CreateSymbolicLink(() => File.CreateSymbolicLink(verifiedPath, target));

        var result = await RunTool(["approve", "--folder", temp.FullPath]);

        Assert.Equal(0, result.ExitCode);
        Assert.NotNull(new FileInfo(verifiedPath).LinkTarget);
        Assert.Equal("new-value", await File.ReadAllTextAsync(target, XunitCancellationToken));
    }

    [Fact]
    public async Task Approve_DoesNotFollowTheLinksToOtherFolders()
    {
        await using var outside = TemporaryDirectory.Create();
        var outsideActualPath = await outside.CreateTextFileAsync("__snapshots__/outside.actual.txt", "outside", XunitCancellationToken);
        await using var temp = TemporaryDirectory.Create();
        var actualPath = await temp.CreateTextFileAsync("nested/__snapshots__/sample.actual.txt", "value", XunitCancellationToken);
        await CreateDirectoryLink(temp.GetFullPath("link"), outside.FullPath);
        await CreateDirectoryLink(temp.GetFullPath("project/__snapshots__"), outside.GetFullPath("__snapshots__"));
        await CreateDirectoryLink(temp.GetFullPath("nested/parent"), temp.FullPath);

        var result = await RunTool(["approve", "--folder", temp.FullPath]);

        Assert.Equal(0, result.ExitCode);
        Assert.Contains("Found 1 snapshot(s).", result.Output);
        Assert.False(File.Exists(actualPath));
        Assert.True(File.Exists(outsideActualPath));
        Assert.Contains($"Warning: The folder '{temp.GetFullPath("project/__snapshots__")}' is skipped as it is a link", result.Error);

        // The links can be removed without removing what they point to
        Directory.Delete(temp.GetFullPath("link"));
        Directory.Delete(temp.GetFullPath("project/__snapshots__"));
        Directory.Delete(temp.GetFullPath("nested/parent"));

        // The folder of the option can be a link
        await CreateDirectoryLink(temp.GetFullPath("link"), outside.FullPath);
        Assert.Equal(0, (await RunTool(["approve", "--folder", temp.GetFullPath("link")])).ExitCode);
        Assert.False(File.Exists(outsideActualPath));
        Directory.Delete(temp.GetFullPath("link"));
    }

    [Fact]
    public async Task Approve_SkipsTheFoldersThatCannotBeRead()
    {
        global::Xunit.Assert.SkipWhen(OperatingSystem.IsWindows(), "Uses Unix file permissions.");
        global::Xunit.Assert.SkipWhen(Environment.IsPrivilegedProcess, "The root user can read every folder.");

        await using var temp = TemporaryDirectory.Create();
        var actualPath = await temp.CreateTextFileAsync("nested/__snapshots__/sample.actual.txt", "value", XunitCancellationToken);
        var unreadable = temp.GetFullPath("unreadable");
        Directory.CreateDirectory(unreadable);
        SetUnixFileMode(unreadable, UnixFileMode.None);
        try
        {
            var result = await RunTool(["approve", "--folder", temp.FullPath]);

            Assert.Equal(0, result.ExitCode);
            Assert.Contains($"Warning: The folder '{unreadable}' is skipped as it cannot be read", result.Error);
            Assert.False(File.Exists(actualPath));
        }
        finally
        {
            SetUnixFileMode(unreadable, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
    }

    private static void SetUnixFileMode(FullPath path, UnixFileMode mode)
    {
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(path, mode);
        }
    }

    /// <summary>Creates a junction on Windows, as a symbolic link requires a privilege, and a symbolic link on the other systems.</summary>
    private static async Task CreateDirectoryLink(FullPath path, FullPath target)
    {
        path.CreateParentDirectory();
        if (!OperatingSystem.IsWindows())
        {
            Directory.CreateSymbolicLink(path, target);
            return;
        }

        using var process = Process.Start(new ProcessStartInfo("cmd.exe") { ArgumentList = { "/c", "mklink", "/J", path, target }, UseShellExecute = false, CreateNoWindow = true })!;
        await process.WaitForExitAsync(XunitCancellationToken);
        Assert.Equal(0, process.ExitCode);
    }

    private static void CreateSymbolicLink(Action create)
    {
        try
        {
            create();
        }
        catch (IOException) when (OperatingSystem.IsWindows())
        {
            global::Xunit.Assert.Skip("Creating symbolic links requires a privilege");
        }
    }

    private async Task<(int ExitCode, string Output, string Error)> RunTool(string[] args, string? input = null)
    {
        var console = new ConsoleHelper(testOutputHelper);
        var exitCode = await Program.MainImpl(args, console.ConfigureConsole, input is null ? null : new StringReader(input));

        return (exitCode, console.Output, console.Error);
    }
}
