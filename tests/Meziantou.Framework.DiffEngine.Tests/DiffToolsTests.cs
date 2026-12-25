using System.Diagnostics;
using Meziantou.Xunit;

namespace Meziantou.Framework.DiffEngine.Tests;

// Almost every test overrides the DiffEngine_* and PATH environment variables, which are process-wide, so no
// test of this class can run beside another test.
[TestClass(DisableParallelization = true)]
public sealed class DiffToolsTests
{
    [Fact]
    public void ReadmeExample_FindTool()
    {
        // Make the example independent of the diff tools installed on the machine
        using var temp = TemporaryDirectory.Create();
        _ = CreateExecutable(temp, GetVisualStudioCodeExecutableName());
        using var diffToolScope = new EnvironmentVariableScope("DiffEngine_VisualStudioCode", temp.FullPath);
        using var targetPositionScope = new EnvironmentVariableScope("DiffEngine_TargetOnLeft", null);

        #region DiffTools_TryFindByName
        if (DiffTools.TryFindByName(DiffTool.VisualStudioCode, out var tool))
        {
            // The arguments are "--diff received.json verified.json", escaped for the kind of file ExePath is
            var startInfo = tool.CreateStartInfo("received.json", "verified.json");
            Assert.Contains("--diff", startInfo.Arguments);

            // Start the tool with Process.Start(startInfo)
        }
        #endregion

        Assert.NotNull(tool);
    }

    [Fact]
    public void TryFindByName_UsesEnvironmentVariableFilePath()
    {
        using var temp = TemporaryDirectory.Create();
        var executable = CreateExecutable(temp, GetVisualStudioCodeExecutableName());
        using var scope = new EnvironmentVariableScope("DiffEngine_VisualStudioCode", executable);

        Assert.True(DiffTools.TryFindByName(DiffTool.VisualStudioCode, out var tool));
        Assert.NotNull(tool);
        AssertPathEqual(Path.GetFullPath(executable), tool.ExePath);
    }

    [Fact]
    public void TryFindByName_UsesEnvironmentVariableDirectoryPath()
    {
        using var temp = TemporaryDirectory.Create();
        var executable = CreateExecutable(temp, GetVisualStudioCodeExecutableName());
        using var scope = new EnvironmentVariableScope("DiffEngine_VisualStudioCode", temp.FullPath);

        Assert.True(DiffTools.TryFindByName(DiffTool.VisualStudioCode, out var tool));
        Assert.NotNull(tool);
        AssertPathEqual(Path.GetFullPath(executable), tool.ExePath);
    }

    // These two tests can override PATH and DiffEngine_VisualStudioCode, but not the hard-coded search
    // directories of the tools that precede VisualStudioCode in DiffTools.Definitions. So they assert the
    // property the API actually promises for the extension, not one specific tool: any real installation on
    // the developer's machine is a legitimate answer.
    [Fact]
    public void TryFindByName_ThrowsWhenEnvironmentVariableCannotBeResolved()
    {
        using var temp = TemporaryDirectory.Create();
        using var scope = new EnvironmentVariableScope("DiffEngine_VisualStudioCode", Path.Combine(temp.FullPath, "missing"));

        var exception = Assert.Throws<InvalidOperationException>(() => DiffTools.TryFindByName(DiffTool.VisualStudioCode, out _));
        Assert.Contains("DiffEngine_VisualStudioCode", exception.Message);
    }

    [Fact]
    public void TryFindByExtension_SkipsToolWhoseEnvironmentVariableCannotBeResolved()
    {
        using var temp = TemporaryDirectory.Create();
        _ = CreateExecutable(temp, GetVisualStudioCodeExecutableName());
        using var vscodeScope = new EnvironmentVariableScope("DiffEngine_VisualStudioCode", temp.FullPath);
        using var vimScope = new EnvironmentVariableScope("DiffEngine_Vim", Path.Combine(temp.FullPath, "missing"));

        Assert.True(DiffTools.TryFindByExtension(".bin", out var tool));
        Assert.NotNull(tool);
        Assert.Equal(DiffTool.VisualStudioCode, tool.Tool);
    }

    [Fact]
    public void TryFindByExtension_ReturnsBinaryTool()
    {
        using var temp = TemporaryDirectory.Create();
        _ = CreateExecutable(temp, GetVisualStudioCodeExecutableName());
        using var scope = new EnvironmentVariableScope("DiffEngine_VisualStudioCode", temp.FullPath);
        using var pathScope = new EnvironmentVariableScope("PATH", temp.FullPath);

        Assert.True(DiffTools.TryFindByExtension(".bin", out var tool));
        Assert.NotNull(tool);
        Assert.Contains(".bin", tool.BinaryExtensions, StringComparer.OrdinalIgnoreCase);
    }

    [Fact]
    public void TryFindByName_WildcardDirectoryPrefersTheHighestVersion()
    {
        using var temp = TemporaryDirectory.Create();
        foreach (var version in new[] { "2019", "2022", "2026" })
        {
            _ = CreateExecutable(temp, Path.Combine(version, GetVisualStudioCodeExecutableName()));
        }

        // Touch the oldest version last: ordering by last write time would pick it.
        Directory.SetLastWriteTimeUtc(temp.GetFullPath("2019"), DateTime.UtcNow.AddMinutes(5));

        using var scope = new EnvironmentVariableScope("DiffEngine_VisualStudioCode", Path.Combine(temp.FullPath, "*"));

        Assert.True(DiffTools.TryFindByName(DiffTool.VisualStudioCode, out var tool));
        Assert.NotNull(tool);
        Assert.Equal("2026", Path.GetFileName(Path.GetDirectoryName(tool.ExePath)));
    }

    [Fact]
    public void TryFindByName_WildcardDirectoryOrdersVersionsNumerically()
    {
        using var temp = TemporaryDirectory.Create();
        foreach (var version in new[] { "vim9", "vim10" })
        {
            _ = CreateExecutable(temp, Path.Combine(version, GetVisualStudioCodeExecutableName()));
        }

        using var scope = new EnvironmentVariableScope("DiffEngine_VisualStudioCode", Path.Combine(temp.FullPath, "*"));

        Assert.True(DiffTools.TryFindByName(DiffTool.VisualStudioCode, out var tool));
        Assert.NotNull(tool);
        Assert.Equal("vim10", Path.GetFileName(Path.GetDirectoryName(tool.ExePath)));
    }

    [Fact]
    public void TryFindByExtension_ReturnsTextTool()
    {
        using var temp = TemporaryDirectory.Create();
        _ = CreateExecutable(temp, GetVisualStudioCodeExecutableName());
        using var scope = new EnvironmentVariableScope("DiffEngine_VisualStudioCode", temp.FullPath);
        using var pathScope = new EnvironmentVariableScope("PATH", temp.FullPath);

        Assert.True(DiffTools.TryFindByExtension(".txt", out var tool));
        Assert.NotNull(tool);
        Assert.True(tool.SupportsText);
    }

    [Fact]
    public void TryFindByExtension_ThrowsWhenExtensionIsNull()
    {
        Assert.Throws<ArgumentNullException>(() => DiffTools.TryFindByExtension(null!, out _));
    }

    [Fact]
    public void TryFindByExtension_AcceptsAnExtensionWithoutALeadingDot()
    {
        using var temp = TemporaryDirectory.Create();
        _ = CreateExecutable(temp, GetVisualStudioCodeExecutableName());
        using var scope = new EnvironmentVariableScope("DiffEngine_VisualStudioCode", temp.FullPath);
        using var pathScope = new EnvironmentVariableScope("PATH", temp.FullPath);

        Assert.True(DiffTools.TryFindByExtension("bin", out var tool));
        Assert.NotNull(tool);
        Assert.Contains(".bin", tool.BinaryExtensions, StringComparer.OrdinalIgnoreCase);
    }

    [Fact]
    public void TryFindByExtension_AcceptsAnEmptyExtension()
    {
        using var temp = TemporaryDirectory.Create();
        _ = CreateExecutable(temp, GetVisualStudioCodeExecutableName());
        using var scope = new EnvironmentVariableScope("DiffEngine_VisualStudioCode", temp.FullPath);
        using var pathScope = new EnvironmentVariableScope("PATH", temp.FullPath);

        Assert.True(DiffTools.TryFindByExtension(Path.GetExtension("Makefile"), out var tool));
        Assert.NotNull(tool);
        Assert.True(tool.SupportsText);
    }

    [Fact]
    public void GetArguments_HonorsTargetPosition()
    {
        using var temp = TemporaryDirectory.Create();
        _ = CreateExecutable(temp, GetVisualStudioCodeExecutableName());
        using var diffToolScope = new EnvironmentVariableScope("DiffEngine_VisualStudioCode", temp.FullPath);
        using var targetPositionScope = new EnvironmentVariableScope("DiffEngine_TargetOnLeft", null);

        Assert.True(DiffTools.TryFindByName(DiffTool.VisualStudioCode, out var tool));
        Assert.NotNull(tool);
        Assert.Equal("--diff received.txt verified.txt", tool.GetArguments("received.txt", "verified.txt"));

        using var targetOnLeftScope = new EnvironmentVariableScope("DiffEngine_TargetOnLeft", "true");
        Assert.Equal("--diff verified.txt received.txt", tool.GetArguments("received.txt", "verified.txt"));
    }

    // Paths with a space, so the quoting branch of CommandLineBuilder is what the table shows.
    private const string TempFile = "/tmp/my snapshots/received.txt";
    private const string TargetFile = "/tmp/my snapshots/verified.txt";

    private const string StandardRight = "\"/tmp/my snapshots/received.txt\" \"/tmp/my snapshots/verified.txt\"";
    private const string StandardLeft = "\"/tmp/my snapshots/verified.txt\" \"/tmp/my snapshots/received.txt\"";
    private const string TortoiseImageDiffRight = "/left:\"/tmp/my snapshots/received.txt\" /right:\"/tmp/my snapshots/verified.txt\"";
    private const string TortoiseImageDiffLeft = "/left:\"/tmp/my snapshots/verified.txt\" /right:\"/tmp/my snapshots/received.txt\"";
    private const string RiderRight = "diff \"/tmp/my snapshots/received.txt\" \"/tmp/my snapshots/verified.txt\"";
    private const string RiderLeft = "diff \"/tmp/my snapshots/verified.txt\" \"/tmp/my snapshots/received.txt\"";
    private const string VimRight = "-d \"/tmp/my snapshots/received.txt\" \"/tmp/my snapshots/verified.txt\"";
    private const string VimLeft = "-d \"/tmp/my snapshots/verified.txt\" \"/tmp/my snapshots/received.txt\"";
    private const string VisualStudioCodeRight = "--diff \"/tmp/my snapshots/received.txt\" \"/tmp/my snapshots/verified.txt\"";
    private const string VisualStudioCodeLeft = "--diff \"/tmp/my snapshots/verified.txt\" \"/tmp/my snapshots/received.txt\"";
    private const string VisualStudioRight = "/diff \"/tmp/my snapshots/received.txt\" \"/tmp/my snapshots/verified.txt\" received.txt verified.txt";
    private const string VisualStudioLeft = "/diff \"/tmp/my snapshots/verified.txt\" \"/tmp/my snapshots/received.txt\" verified.txt received.txt";
    private const string WinMergeRight = "/u /wl /e \"/tmp/my snapshots/received.txt\" \"/tmp/my snapshots/verified.txt\" /dl received.txt /dr verified.txt /cfg Backup/EnableFile=0";
    private const string WinMergeLeft = "/u /wr /e \"/tmp/my snapshots/verified.txt\" \"/tmp/my snapshots/received.txt\" /dl verified.txt /dr received.txt /cfg Backup/EnableFile=0";

    [Theory]
    [InlineData(DiffTool.MsWordDiff, StandardRight, StandardLeft)]
    [InlineData(DiffTool.MsExcelDiff, StandardRight, StandardLeft)]
    [InlineData(DiffTool.BeyondCompare, StandardRight, StandardLeft)]
    [InlineData(DiffTool.P4Merge, StandardRight, StandardLeft)]
    [InlineData(DiffTool.Kaleidoscope, StandardRight, StandardLeft)]
    [InlineData(DiffTool.DeltaWalker, StandardRight, StandardLeft)]
    [InlineData(DiffTool.WinMerge, WinMergeRight, WinMergeLeft)]
    [InlineData(DiffTool.TortoiseMerge, StandardRight, StandardLeft)]
    [InlineData(DiffTool.TortoiseGitMerge, StandardRight, StandardLeft)]
    [InlineData(DiffTool.TortoiseGitIDiff, TortoiseImageDiffRight, TortoiseImageDiffLeft)]
    [InlineData(DiffTool.TortoiseIDiff, TortoiseImageDiffRight, TortoiseImageDiffLeft)]
    [InlineData(DiffTool.KDiff3, StandardRight + " --cs CreateBakFiles=0", StandardLeft + " --cs CreateBakFiles=0")]
    [InlineData(DiffTool.TkDiff, StandardRight, StandardLeft)]
    [InlineData(DiffTool.Guiffy, StandardRight, StandardLeft)]
    [InlineData(DiffTool.ExamDiff, StandardRight, StandardLeft)]
    [InlineData(DiffTool.Diffinity, StandardRight, StandardLeft)]
    [InlineData(DiffTool.Rider, RiderRight, RiderLeft)]
    [InlineData(DiffTool.Vim, VimRight, VimLeft)]
    [InlineData(DiffTool.Neovim, VimRight, VimLeft)]
    [InlineData(DiffTool.AraxisMerge, StandardRight, StandardLeft)]
    [InlineData(DiffTool.Meld, StandardRight, StandardLeft)]
    [InlineData(DiffTool.SublimeMerge, "mergetool " + StandardRight, "mergetool " + StandardLeft)]
    [InlineData(DiffTool.VisualStudioCode, VisualStudioCodeRight, VisualStudioCodeLeft)]
    [InlineData(DiffTool.VisualStudio, VisualStudioRight, VisualStudioLeft)]
    [InlineData(DiffTool.Cursor, VisualStudioCodeRight, VisualStudioCodeLeft)]
    public void GetArguments_ProducesTheExpectedCommandLine(DiffTool tool, string expectedRight, string expectedLeft)
    {
        var resolvedTool = new ResolvedTool(tool, "diff", DiffTools.GetLaunchArguments(tool), supportsText: true, []);

        using (new EnvironmentVariableScope("DiffEngine_TargetOnLeft", null))
        {
            Assert.Equal(expectedRight, resolvedTool.GetArguments(TempFile, TargetFile));
        }

        using (new EnvironmentVariableScope("DiffEngine_TargetOnLeft", "true"))
        {
            Assert.Equal(expectedLeft, resolvedTool.GetArguments(TempFile, TargetFile));
        }
    }

    [Fact]
    public void GetArguments_EscapesAQuoteInThePath()
    {
        var resolvedTool = new ResolvedTool(DiffTool.VisualStudioCode, "diff", DiffTools.GetLaunchArguments(DiffTool.VisualStudioCode), supportsText: true, []);
        using var scope = new EnvironmentVariableScope("DiffEngine_TargetOnLeft", null);

        // A quote is a legal file name character on Linux and macOS. Unescaped, everything after it would
        // reach the diff tool as extra arguments.
        var arguments = resolvedTool.GetArguments("/tmp/a\" --wait --extensionDevelopmentPath=/evil \"x.txt", "/tmp/verified.txt");

        Assert.Equal("--diff \"/tmp/a\\\" --wait --extensionDevelopmentPath=/evil \\\"x.txt\" /tmp/verified.txt", arguments);
    }

    [Fact]
    public void GetArguments_EscapesBackslashesBeforeTheClosingQuote()
    {
        var resolvedTool = new ResolvedTool(DiffTool.Meld, "diff", DiffTools.GetLaunchArguments(DiffTool.Meld), supportsText: true, []);
        using var scope = new EnvironmentVariableScope("DiffEngine_TargetOnLeft", null);

        // A trailing backslash would otherwise escape the quote that closes the argument.
        var arguments = resolvedTool.GetArguments("C:\\my dir\\", "C:\\other dir\\");

        Assert.Equal("\"C:\\my dir\\\\\" \"C:\\other dir\\\\\"", arguments);
    }

    [Fact]
    public void GetArguments_AlwaysQuotesTheValueOfAnOption()
    {
        var resolvedTool = CreateTool(DiffTool.TortoiseIDiff, "diff");
        using var scope = new EnvironmentVariableScope("DiffEngine_TargetOnLeft", null);

        // TortoiseIDiff reads an unquoted value that starts with '-' or '/' as another option
        Assert.Equal("/left:\"-a.png\" /right:\"/b\\\\\"", resolvedTool.GetArguments("-a.png", "/b\\"));
    }

    [Fact]
    public void CreateStartInfo_StartsAnExecutableWithTheArguments()
    {
        var resolvedTool = CreateTool(DiffTool.VisualStudioCode, @"C:\Program Files\Tool\tool.exe");
        using var scope = new EnvironmentVariableScope("DiffEngine_TargetOnLeft", null);

        var startInfo = resolvedTool.CreateStartInfo(@"C:\R&D\a b.txt", @"C:\R&D\c.txt");
        Assert.Equal(@"C:\Program Files\Tool\tool.exe", startInfo.FileName);
        Assert.Equal(@"--diff ""C:\R&D\a b.txt"" C:\R&D\c.txt", startInfo.Arguments);
        Assert.True(startInfo.UseShellExecute);

        startInfo = resolvedTool.CreateStartInfo("a", "b", ["--wait", "x y"]);
        Assert.Equal(@"--wait ""x y"" --diff a b", startInfo.Arguments);
    }

    [Fact]
    public void CreateStartInfo_ValidatesItsArguments()
    {
        var resolvedTool = CreateTool(DiffTool.VisualStudioCode, "diff");

        Assert.Throws<ArgumentException>(() => resolvedTool.CreateStartInfo("", "b"));
        Assert.Throws<ArgumentException>(() => resolvedTool.CreateStartInfo("a", ""));
        Assert.Throws<ArgumentNullException>(() => resolvedTool.CreateStartInfo("a", "b", null!));
    }

    [Theory, RunIf(TestOperatingSystems.Windows)]
    [InlineData(@"C:\Tools\code.cmd")]
    [InlineData(@"C:\Tools\CODE.BAT")]
    public void CreateStartInfo_StartsABatchFileWithCmd(string executablePath)
    {
        var resolvedTool = CreateTool(DiffTool.VisualStudioCode, executablePath);
        using var scope = new EnvironmentVariableScope("DiffEngine_TargetOnLeft", null);

        var startInfo = resolvedTool.CreateStartInfo(@"C:\src\R&D\a b.txt", @"C:\src\c\", ["--wait"]);

        Assert.Equal("cmd.exe", Path.GetFileName(startInfo.FileName));
        Assert.Equal("/d /e:on /v:off /s /c \"\"" + executablePath + "\" ^\"--wait^\" --diff ^\"C:\\src\\R^&D\\a b.txt^\" ^\"C:\\src\\c\\\\^\"\"", startInfo.Arguments);
        Assert.False(startInfo.UseShellExecute);
        Assert.True(startInfo.CreateNoWindow);
    }

    [Theory, RunIf(TestOperatingSystems.Windows)]
    [InlineData(DiffTool.Vim)]
    [InlineData(DiffTool.Neovim)]
    public void CreateStartInfo_ShowsTheConsoleOfATerminalTool(DiffTool tool)
    {
        var startInfo = CreateTool(tool, @"C:\Windows\vim.bat").CreateStartInfo("a", "b");

        Assert.Equal("cmd.exe", Path.GetFileName(startInfo.FileName));
        Assert.False(startInfo.CreateNoWindow);
    }

    [Theory, RunIf(TestOperatingSystems.Windows)]
    [InlineData("a\" & marker & \"b.txt")]
    [InlineData("a\nb.txt")]
    [InlineData("a\rb.txt")]
    [InlineData("a\0b.txt")]
    public void CreateStartInfo_RejectsAPathThatABatchFileCannotReceive(string path)
    {
        var resolvedTool = CreateTool(DiffTool.VisualStudioCode, @"C:\Tools\code.cmd");

        Assert.Throws<ArgumentException>(() => resolvedTool.CreateStartInfo(path, "b"));
        Assert.Throws<ArgumentException>(() => resolvedTool.CreateStartInfo("a", path));
        Assert.Throws<ArgumentException>(() => resolvedTool.CreateStartInfo("a", "b", [path]));
    }

    [Theory, RunIf(TestOperatingSystems.Windows)]
    [InlineData(@"D:\R&D\r.txt")]
    [InlineData(@"D:\src\a&marker&r.txt")]
    [InlineData(@"D:\s\%DiffEngineTests_Value%.txt")]
    [InlineData(@"D:\s\100%%.txt")]
    [InlineData(@"D:\s\a^b.txt")]
    [InlineData(@"D:\s\a^^&marker.txt")]
    [InlineData(@"D:\s\!DiffEngineTests_Value!.txt")]
    [InlineData(@"D:\Program Files (x86)\a (1).txt")]
    [InlineData(@"D:\s\a,b;c=d.txt")]
    public async Task CreateStartInfo_ABatchFileReceivesThePathsUnchanged(string path)
    {
        using var temp = TemporaryDirectory.Create();
        var marker = temp.GetFullPath("marker.txt");
        _ = temp.CreateTextFile("marker.cmd", "@echo ran>\"%~dp0marker.txt\"\r\n");

        // The path of the tool has a space, as the default folder of Visual Studio Code, and the characters of cmd.exe
        var executable = temp.CreateTextFile(@"%DiffEngineTests_Value% R&D (x86)^\bin dir\code.cmd", "@echo off\r\necho(%*>\"%~dp0output.txt\"\r\necho(%1 %2 %3>>\"%~dp0output.txt\"\r\n");

        using var valueScope = new EnvironmentVariableScope("DiffEngineTests_Value", "expanded");
        using var toolScope = new EnvironmentVariableScope("DiffEngine_VisualStudioCode", null);
        using var targetPositionScope = new EnvironmentVariableScope("DiffEngine_TargetOnLeft", null);

        var startInfo = CreateTool(DiffTool.VisualStudioCode, executable).CreateStartInfo(path, @"D:\verified files\b.txt");
        startInfo.WorkingDirectory = temp.FullPath;
        using (var process = Process.Start(startInfo)!)
        {
            await process.WaitForExitAsync(TestContext.Current.CancellationToken);
        }

        var expected = $"--diff \"{path}\" \"D:\\verified files\\b.txt\"";
        string[] expectedLines = [expected, expected];
        Assert.Equal(expectedLines, await File.ReadAllLinesAsync(Path.Combine(Path.GetDirectoryName(executable)!, "output.txt"), TestContext.Current.CancellationToken));
        Assert.False(File.Exists(marker), "A part of the path ran as a command");
    }

    [Fact, RunIf(TestOperatingSystems.Windows)]
    public void TryFindByName_WildcardInAnExtendedLengthPath()
    {
        using var temp = TemporaryDirectory.Create();
        AssertWildcardIsResolved(temp, @"\\?\" + temp.FullPath);
    }

    [Fact, RunIf(TestOperatingSystems.Windows)]
    public void TryFindByName_WildcardInAUncPath()
    {
        using var temp = TemporaryDirectory.Create();
        var path = temp.FullPath.Value;
        var uncPath = $@"\\localhost\{path[0]}$\{path[3..]}";
        global::Xunit.Assert.SkipUnless(Directory.Exists(uncPath), "The administrative shares are not available.");

        AssertWildcardIsResolved(temp, uncPath);
    }

    [Fact]
    public void TryFindByName_WildcardInARelativePath()
    {
        using var temp = TemporaryDirectory.Create();
        AssertWildcardIsResolved(temp, Path.GetRelativePath(Environment.CurrentDirectory, temp.FullPath));
    }

    private static void AssertWildcardIsResolved(TemporaryDirectory temp, string directory)
    {
        _ = CreateExecutable(temp, Path.Combine("tools", "v1", "bin", GetVisualStudioCodeExecutableName()));
        foreach (var pattern in new[] { Path.Combine(directory, "tools", "*", "bin"), Path.Combine(directory, "tools", "*", "bin", GetVisualStudioCodeExecutableName()) })
        {
            using var scope = new EnvironmentVariableScope("DiffEngine_VisualStudioCode", pattern);

            Assert.True(DiffTools.TryFindByName(DiffTool.VisualStudioCode, out var tool), pattern);
            Assert.True(File.Exists(tool.ExePath), tool.ExePath);
            Assert.EndsWith(Path.Combine("tools", "v1", "bin", GetVisualStudioCodeExecutableName()), tool.ExePath);
        }
    }

    [Fact, RunIf(TestOperatingSystems.Linux | TestOperatingSystems.MacOS)]
    public void TryFindByName_SkipsAFileThatIsNotExecutable()
    {
        using var temp = TemporaryDirectory.Create();
        var file = temp.CreateTextFile("a/vim", "");
        var link = temp.CreateDirectory("b") / "vim";
        File.CreateSymbolicLink(link, file);
        var executable = CreateExecutable(temp, "c/vim");

        using var toolScope = new EnvironmentVariableScope("DiffEngine_Vim", null);
        using var pathScope = new EnvironmentVariableScope("PATH", $"{temp.FullPath / "a"}:{temp.FullPath / "b"}:{temp.FullPath / "c"}");

        Assert.True(DiffTools.TryFindByName(DiffTool.Vim, out var tool));
        AssertPathEqual(executable, tool.ExePath);

        // The mode of the target of the link counts, and a path given explicitly follows the same rule
        File.Delete(link);
        File.CreateSymbolicLink(link, executable);
        Assert.True(DiffTools.TryFindByName(DiffTool.Vim, out tool));
        AssertPathEqual(link, tool.ExePath);

        using var fileScope = new EnvironmentVariableScope("DiffEngine_Vim", file);
        Assert.Throws<InvalidOperationException>(() => DiffTools.TryFindByName(DiffTool.Vim, out _));
    }

    [Fact, RunIf(TestOperatingSystems.Linux | TestOperatingSystems.MacOS)]
    public void TryFindByName_FollowsARelativeLinkInALinkedFolder()
    {
        using var temp = TemporaryDirectory.Create();
        _ = CreateExecutable(temp, "opt/tools/share/vim");
        File.CreateSymbolicLink(temp.CreateDirectory("opt/tools/bin") / "vim", "../share/vim");
        Directory.CreateSymbolicLink(temp.FullPath / "bin", temp.FullPath / "opt" / "tools" / "bin");

        using var toolScope = new EnvironmentVariableScope("DiffEngine_Vim", null);
        using var pathScope = new EnvironmentVariableScope("PATH", temp.FullPath / "bin");

        Assert.True(DiffTools.TryFindByName(DiffTool.Vim, out var tool));
        AssertPathEqual(temp.FullPath / "bin" / "vim", tool.ExePath);
    }

    [Theory, RunIf(TestOperatingSystems.Windows)]
    [InlineData(DiffTool.Cursor, @"LocalAppData\Programs\cursor\Cursor.exe")]
    [InlineData(DiffTool.BeyondCompare, @"LocalAppData\Programs\Beyond Compare 5\BCompare.exe")]
    [InlineData(DiffTool.DeltaWalker, @"ProgramFiles\Deltopia\DeltaWalker\DeltaWalker.exe")]
    [InlineData(DiffTool.ExamDiff, @"ProgramFiles\ExamDiff Pro 16\ExamDiff.exe")]
    [InlineData(DiffTool.ExamDiff, @"ProgramFiles\ExamDiff Pro\ExamDiff.exe")]
    [InlineData(DiffTool.KDiff3, @"ProgramFiles\KDiff3\bin\kdiff3.exe")]
    [InlineData(DiffTool.VisualStudio, @"ProgramFiles\Microsoft Visual Studio\18\Insiders\Common7\IDE\devenv.exe")]
    [InlineData(DiffTool.Meld, @"ProgramFiles\Meld\Meld.exe")]
    public void TryFindByName_SearchesTheInstallationFolders(DiffTool tool, string path)
    {
        using var machine = new IsolatedMachine();
        Assert.False(DiffTools.TryFindByName(tool, out _));

        machine.Install(path);

        Assert.True(DiffTools.TryFindByName(tool, out var resolvedTool));
        AssertPathEqual(machine.GetFullPath(path), resolvedTool.ExePath);
    }

    [Theory, RunIf(TestOperatingSystems.Windows)]
    [InlineData(DiffTool.TortoiseIDiff, @"ProgramFiles\TortoiseSVN\bin\TortoiseIDiff.exe")]
    [InlineData(DiffTool.TortoiseGitIDiff, @"ProgramFiles\TortoiseGit\bin\TortoiseGitIDiff.exe")]
    public void TryFindByExtension_ReturnsAnImageToolOnlyForAnImage(DiffTool tool, string path)
    {
        using var machine = new IsolatedMachine();
        machine.Install(path);

        Assert.False(DiffTools.TryFindByExtension(".txt", out _));
        Assert.False(DiffTools.TryFindByExtension("", out _));
        Assert.True(DiffTools.TryFindByExtension(".png", out var resolvedTool));
        Assert.Equal(tool, resolvedTool.Tool);

        // The text tool installed with it comes first in the order of the tools
        machine.Install(@"ProgramFiles\TortoiseSVN\bin\TortoiseMerge.exe");
        Assert.True(DiffTools.TryFindByExtension(".png", out resolvedTool));
        Assert.Equal(tool, resolvedTool.Tool);
        Assert.True(DiffTools.TryFindByExtension(".txt", out resolvedTool));
        Assert.Equal(DiffTool.TortoiseMerge, resolvedTool.Tool);
    }

    [Fact, RunIf(TestOperatingSystems.Windows)]
    public void TryFindByExtension_PrefersTheFirstToolThatComparesImages()
    {
        using var machine = new IsolatedMachine();
        machine.Install(@"ProgramFiles\WinMerge\WinMergeU.exe");
        machine.Install(@"ProgramFiles\Microsoft VS Code\bin\code.cmd");
        machine.Install(@"ProgramFiles\Beyond Compare 5\BCompare.exe");

        foreach (var extension in new[] { ".png", ".bin", ".svg", ".txt" })
        {
            Assert.True(DiffTools.TryFindByExtension(extension, out var resolvedTool));
            Assert.Equal(DiffTool.BeyondCompare, resolvedTool.Tool);
        }
    }

    [Fact, RunIf(TestOperatingSystems.Windows)]
    public void TryFindByExtension_DoesNotTakeTheCompareCommandOfImageMagickForAraxisMerge()
    {
        using var machine = new IsolatedMachine();
        machine.Install(@"Path\compare.exe");
        machine.Install(@"Path\rider64.exe");

        Assert.False(DiffTools.TryFindByName(DiffTool.AraxisMerge, out _));
        Assert.True(DiffTools.TryFindByExtension(".png", out var resolvedTool));
        Assert.Equal(DiffTool.Rider, resolvedTool.Tool);

        using (new EnvironmentVariableScope("DiffEngine_AraxisMerge", machine.GetFullPath("Path")))
        {
            Assert.True(DiffTools.TryFindByName(DiffTool.AraxisMerge, out _));
        }

        machine.Install(@"ProgramFiles\Araxis\Araxis Merge\Compare.exe");
        Assert.True(DiffTools.TryFindByExtension(".png", out resolvedTool));
        Assert.Equal(DiffTool.AraxisMerge, resolvedTool.Tool);
        AssertPathEqual(machine.GetFullPath(@"ProgramFiles\Araxis\Araxis Merge\Compare.exe"), resolvedTool.ExePath);
    }

    [Fact]
    public void EveryDiffToolHasLaunchArguments()
    {
        foreach (var tool in Enum.GetValues<DiffTool>())
        {
            _ = DiffTools.GetLaunchArguments(tool);
        }
    }

    private static ResolvedTool CreateTool(DiffTool tool, string executablePath) => new(tool, executablePath, DiffTools.GetLaunchArguments(tool), supportsText: true, []);

    private static string CreateExecutable(TemporaryDirectory directory, string path)
    {
        var fullPath = directory.CreateTextFile(path, "");
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(fullPath, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }

        return fullPath;
    }

    private static string GetVisualStudioCodeExecutableName()
    {
        return OperatingSystem.IsWindows() ? "code.cmd" : "code";
    }

    private static void AssertPathEqual(string expected, string actual)
    {
        var comparer = OperatingSystem.IsLinux() ? StringComparer.Ordinal : StringComparer.OrdinalIgnoreCase;
        Assert.Equal(expected, actual, comparer);
    }

    /// <summary>Hides the tools installed on a Windows machine, and installs fake ones.</summary>
    private sealed class IsolatedMachine : IDisposable
    {
        private readonly TemporaryDirectory _directory = TemporaryDirectory.Create();
        private readonly List<EnvironmentVariableScope> _scopes = [];

        public IsolatedMachine()
        {
            _scopes.Add(new EnvironmentVariableScope("ProgramFiles", GetFullPath("ProgramFiles")));
            _scopes.Add(new EnvironmentVariableScope("ProgramFiles(x86)", GetFullPath("ProgramFilesX86")));
            _scopes.Add(new EnvironmentVariableScope("LocalAppData", GetFullPath("LocalAppData")));
            _scopes.Add(new EnvironmentVariableScope("USERPROFILE", GetFullPath("UserProfile")));
            _scopes.Add(new EnvironmentVariableScope("PATH", GetFullPath("Path")));
            foreach (var tool in Enum.GetNames<DiffTool>())
            {
                _scopes.Add(new EnvironmentVariableScope("DiffEngine_" + tool, null));
            }
        }

        public string GetFullPath(string path) => _directory.GetFullPath(path);

        public void Install(string path) => _ = CreateExecutable(_directory, path);

        public void Dispose()
        {
            foreach (var scope in _scopes)
            {
                scope.Dispose();
            }

            _directory.Dispose();
        }
    }

    private sealed class EnvironmentVariableScope : IDisposable
    {
        private readonly string _name;
        private readonly string? _originalValue;

        public EnvironmentVariableScope(string name, string? value)
        {
            _name = name;
            _originalValue = Environment.GetEnvironmentVariable(name);
            Environment.SetEnvironmentVariable(name, value);
        }

        public void Dispose()
        {
            Environment.SetEnvironmentVariable(_name, _originalValue);
        }
    }
}
