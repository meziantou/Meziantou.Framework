using System.ComponentModel;
using System.Diagnostics;

namespace Meziantou.Framework.Globbing.Tests;

public sealed class GitIgnoreMatcherTests
{
    // The expected results were checked with git 2.56 (git ls-files --others --exclude-standard), and
    // MatchesGitLsFilesAndCheckIgnore compares them with the installed git
    private static readonly string[] TreeFiles =
    [
        ".gitignore",
        "a.txt",
        "a.log",
        "keep.log",
        "notes.bak",
        "secret.txt",
        ".DS_Store",
        ".hidden/file.txt",
        "build/out.dll",
        "build/.gitignore",
        "docs/tmpfile.txt",
        "docs/sub/c.log",
        "tmpdir/x.txt",
        "logs/a.txt",
        "src/.gitignore",
        "src/logs",
        "src/local.txt",
        "src/important.log",
        "src/x.tmp",
        "src/secret.txt",
        "src/generated/g.cs",
        "src/App/.gitignore",
        "src/App/local.txt",
        "src/App/y.tmp",
        "src/App/bin/a.dll",
        "src/App/generated/g.cs",
        "src/App/Program.cs",
    ];

    private static readonly string[] ExpectedFiles =
    [
        ".gitignore",
        ".hidden/file.txt",
        "a.txt",
        "docs/sub/c.log",
        "docs/tmpfile.txt",
        "keep.log",
        "src/.gitignore",
        "src/App/.gitignore",
        "src/App/Program.cs",
        "src/App/local.txt",
        "src/App/y.tmp",
        "src/important.log",
        "src/logs",
    ];

    [Fact]
    public void DocumentationExample_EnumerateFiles()
    {
        #region GitIgnoreMatcher_EnumerateFiles
        using var rootDirectory = TemporaryDirectory.Create();
        rootDirectory.CreateTextFile(".gitignore", "*.log\n");
        rootDirectory.CreateTextFile("src/.gitignore", "bin/\n!important.log\n");
        rootDirectory.CreateEmptyFile("src/Program.cs");
        rootDirectory.CreateEmptyFile("src/bin/App.dll");
        rootDirectory.CreateEmptyFile("src/trace.log");
        rootDirectory.CreateEmptyFile("src/important.log");

        var matcher = new GitIgnoreMatcher(rootDirectory.FullPath);

        // The .gitignore file of a directory applies to its content, and takes precedence over the parent ones
        Assert.True(matcher.IsIgnored("src/trace.log"));
        Assert.False(matcher.IsIgnored("src/important.log"));

        // Enumerate the files that are not ignored. The enumeration does not go into src/bin.
        var files = matcher.EnumerateFiles()
            .Select(path => Path.GetRelativePath(rootDirectory.FullPath, path).Replace('\\', '/'))
            .Order(StringComparer.Ordinal)
            .ToList();

        Assert.Equal([".gitignore", "src/.gitignore", "src/Program.cs", "src/important.log"], files);
        #endregion
    }

    [Fact]
    public void EnumerateFiles_FollowsGitPrecedence()
    {
        using var rootDirectory = TemporaryDirectory.Create();
        var globalExcludesFile = CreateTree(rootDirectory);
        var matcher = new GitIgnoreMatcher(rootDirectory.FullPath, new GitIgnoreMatcherOptions { GlobalExcludesFile = globalExcludesFile });

        Assert.Equal(ExpectedFiles, GetRelativeFiles(matcher, rootDirectory.FullPath));
    }

    [Fact]
    public void IsIgnored_FollowsGitPrecedence()
    {
        using var rootDirectory = TemporaryDirectory.Create();
        var globalExcludesFile = CreateTree(rootDirectory);
        var matcher = new GitIgnoreMatcher(rootDirectory.FullPath, new GitIgnoreMatcherOptions { GlobalExcludesFile = globalExcludesFile });

        foreach (var file in TreeFiles)
        {
            Assert.Equal(!ExpectedFiles.Contains(file), matcher.IsIgnored(file), file);
        }

        Assert.True(matcher.IsIgnored("build"));
        Assert.True(matcher.IsIgnored("build/"));
        Assert.True(matcher.IsIgnored("src/App/bin", PathItemType.Directory));
        Assert.False(matcher.IsIgnored("src/App", PathItemType.Directory));
        Assert.False(matcher.IsIgnored("src/logs", PathItemType.File));
        Assert.True(matcher.IsIgnored("src/logs", PathItemType.Directory));
        Assert.False(matcher.IsIgnored("", PathItemType.Directory));
    }

    [Fact]
    public void DocumentationExample_GetDirectory()
    {
        #region GitIgnoreDirectory_Usage
        using var rootDirectory = TemporaryDirectory.Create();
        rootDirectory.CreateTextFile(".gitignore", "*.log\nbin/\n");
        rootDirectory.CreateTextFile("src/.gitignore", "!important.log\n");

        var root = new GitIgnoreMatcher(rootDirectory.FullPath).GetDirectory("");
        Assert.True(root.IsIgnored("bin", PathItemType.Directory));
        Assert.False(root.IsIgnored("src", PathItemType.Directory));
        Assert.True(root.IsIgnored("important.log", PathItemType.File));

        // The rules of a subdirectory are the ones of its parent, and the ones of its .gitignore file
        var src = root.GetSubdirectory("src");
        Assert.True(src.IsIgnored("trace.log", PathItemType.File));
        Assert.False(src.IsIgnored("important.log", PathItemType.File));
        #endregion
    }

    [Fact]
    public void GetDirectory_WalkFollowsGitPrecedence()
    {
        using var rootDirectory = TemporaryDirectory.Create();
        var globalExcludesFile = CreateTree(rootDirectory);
        var matcher = new GitIgnoreMatcher(rootDirectory.FullPath, new GitIgnoreMatcherOptions { GlobalExcludesFile = globalExcludesFile });

        var files = new List<string>();
        Walk(matcher.GetDirectory([]), rootDirectory.FullPath, "");
        Assert.Equal(ExpectedFiles, files.Order(StringComparer.Ordinal));

        // The directories above are considered as not ignored, and a trailing separator is ignored
        Assert.False(matcher.GetDirectory("build").IsIgnored("out.dll", PathItemType.File));
        Assert.True(matcher.GetDirectory("src/App/").IsIgnored("bin", PathItemType.Directory));
        Assert.True(matcher.GetDirectory(Path.Combine("src", "App")).IsIgnored("bin", PathItemType.Directory));

        void Walk(GitIgnoreDirectory directory, string path, string relativePath)
        {
            foreach (var file in Directory.GetFiles(path).Select(file => Path.GetFileName(file)))
            {
                if (!directory.IsIgnored(file, PathItemType.File))
                {
                    files.Add(relativePath + file);
                }
            }

            foreach (var name in Directory.GetDirectories(path).Select(subdirectory => Path.GetFileName(subdirectory)))
            {
                if (name is not ".git" && !directory.IsIgnored(name, PathItemType.Directory))
                {
                    Walk(directory.GetSubdirectory(name), Path.Combine(path, name), relativePath + name + "/");
                }
            }
        }
    }

    [Fact]
    public void Options_DisableTheRepositoryExcludeFile()
    {
        using var rootDirectory = TemporaryDirectory.Create();
        CreateTree(rootDirectory);
        var matcher = new GitIgnoreMatcher(rootDirectory.FullPath, new GitIgnoreMatcherOptions { UseRepositoryExcludeFile = false });

        Assert.False(matcher.IsIgnored("secret.txt", PathItemType.File));
        Assert.False(matcher.IsIgnored("notes.bak", PathItemType.File)); // no global excludes file
        Assert.True(matcher.IsIgnored("a.log", PathItemType.File));
    }

    [Fact]
    public void RepositoryExcludeFileOfAWorktree()
    {
        using var rootDirectory = TemporaryDirectory.Create();
        rootDirectory.CreateTextFile("repo/.git/info/exclude", "excluded.txt\n");
        rootDirectory.CreateTextFile("repo/.git/worktrees/wt/commondir", "../..\n");
        rootDirectory.CreateTextFile("wt/.git", "gitdir: ../repo/.git/worktrees/wt\n");

        var matcher = new GitIgnoreMatcher(rootDirectory.GetFullPath("wt"));

        Assert.True(matcher.IsIgnored("excluded.txt", PathItemType.File));
        Assert.False(matcher.IsIgnored("other.txt", PathItemType.File));
    }

    [Fact]
    public void EnumerateFiles_DoesNotReadTheGitIgnoreFilesOfIgnoredDirectories()
    {
        using var rootDirectory = TemporaryDirectory.Create();
        rootDirectory.CreateTextFile(".gitignore", "build/\n");
        rootDirectory.CreateTextFile("build/.gitignore", "!*\n");
        rootDirectory.CreateEmptyFile("build/out.dll");
        rootDirectory.CreateEmptyFile(".git/HEAD");

        var matcher = new GitIgnoreMatcher(rootDirectory.FullPath);

        Assert.Equal([".gitignore"], GetRelativeFiles(matcher, rootDirectory.FullPath));
        Assert.True(matcher.IsIgnored("build/out.dll", PathItemType.File));
    }

    [Fact]
    public void MatchesGitLsFilesAndCheckIgnore()
    {
        using var rootDirectory = TemporaryDirectory.Create();
        var configFile = rootDirectory.CreateEmptyFile("gitconfig");
        try
        {
            RunGit(rootDirectory.FullPath, configFile, excludesFile: "", "init", "--quiet");
        }
        catch (Win32Exception)
        {
            global::Xunit.Assert.Skip("git is not installed");
        }

        // The helper files are moved to the .git directory, which neither git nor the matcher enumerates
        var gitConfigFile = Path.Combine(rootDirectory.FullPath, ".git", "test-gitconfig");
        File.Move(configFile, gitConfigFile);
        var globalExcludesFile = CreateTree(rootDirectory);

        var gitFiles = RunGit(rootDirectory.FullPath, gitConfigFile, globalExcludesFile, "ls-files", "--others", "--exclude-standard", "-z")
            .Split('\0', StringSplitOptions.RemoveEmptyEntries)
            .Order(StringComparer.Ordinal)
            .ToArray();

        var matcher = new GitIgnoreMatcher(rootDirectory.FullPath, new GitIgnoreMatcherOptions { GlobalExcludesFile = globalExcludesFile, IgnoreCase = false });
        Assert.Equal(gitFiles, GetRelativeFiles(matcher, rootDirectory.FullPath));
        Assert.Equal(ExpectedFiles, gitFiles);

        // check-ignore also reports the ignored directories, and the paths below them
        var paths = TreeFiles
            .SelectMany(file => Enumerable.Range(1, file.Count(c => c == '/') + 1).Select(count => string.Join('/', file.Split('/').Take(count))))
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)
            .ToArray();
        var gitIgnored = RunGit(rootDirectory.FullPath, gitConfigFile, globalExcludesFile, ["check-ignore", "--stdin", "-z"], string.Join('\0', paths) + '\0')
            .Split('\0', StringSplitOptions.RemoveEmptyEntries)
            .ToHashSet(StringComparer.Ordinal);

        foreach (var path in paths)
        {
            Assert.Equal(gitIgnored.Contains(path), matcher.IsIgnored(path), path);
        }
    }

    // Returns the path of the global excludes file, which is in the .git directory so that it is not enumerated
    private static string CreateTree(TemporaryDirectory rootDirectory)
    {
        foreach (var file in TreeFiles)
        {
            rootDirectory.CreateEmptyFile(file);
        }

        rootDirectory.CreateTextFile(".gitignore", "*.log\n/build/\n!keep.log\ntmp*\n!/docs/**\nlogs/\n");
        rootDirectory.CreateTextFile("build/.gitignore", "!out.dll\n");
        rootDirectory.CreateTextFile("src/.gitignore", "generated/\n!important.log\n*.tmp\n/local.txt\n");
        rootDirectory.CreateTextFile("src/App/.gitignore", "!*.tmp\nbin/\n");
        rootDirectory.CreateTextFile(".git/info/exclude", "secret.txt\n");
        return rootDirectory.CreateTextFile(".git/test-global-ignore", ".DS_Store\n*.bak\n");
    }

    private static string[] GetRelativeFiles(GitIgnoreMatcher matcher, string rootDirectory)
    {
        return matcher.EnumerateFiles()
            .Select(path => Path.GetRelativePath(rootDirectory, path).Replace('\\', '/'))
            .Order(StringComparer.Ordinal)
            .ToArray();
    }

    private static string RunGit(string workingDirectory, string configFile, string excludesFile, params string[] arguments)
    {
        return RunGit(workingDirectory, configFile, excludesFile, arguments, standardInput: null);
    }

    private static string RunGit(string workingDirectory, string configFile, string excludesFile, string[] arguments, string? standardInput, bool ignoreCase = false)
    {
        var startInfo = new ProcessStartInfo("git")
        {
            WorkingDirectory = workingDirectory,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };

        // Ignore the configuration of the machine, which may set its own excludes file
        startInfo.Environment["GIT_CONFIG_NOSYSTEM"] = "1";
        startInfo.Environment["GIT_CONFIG_GLOBAL"] = configFile;
        if (excludesFile.Length > 0)
        {
            startInfo.ArgumentList.Add("-c");
            startInfo.ArgumentList.Add("core.excludesFile=" + excludesFile);
        }

        startInfo.ArgumentList.Add("-c");
        startInfo.ArgumentList.Add(ignoreCase ? "core.ignoreCase=true" : "core.ignoreCase=false");
        foreach (var argument in arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        using var process = Process.Start(startInfo)!;
        if (standardInput is not null)
        {
            process.StandardInput.Write(standardInput);
        }

        process.StandardInput.Close();
        var error = process.StandardError.ReadToEndAsync();
        var output = process.StandardOutput.ReadToEnd();
        process.WaitForExit();

        // check-ignore exits with 1 when no path is ignored
        Assert.True(process.ExitCode is 0 or 1, error.Result);
        return output;
    }

    [Fact]
    public void MatchesGitWhenTheRepositoryIgnoresTheCase()
    {
        using var rootDirectory = TemporaryDirectory.Create();
        var configFile = rootDirectory.CreateEmptyFile("gitconfig");
        InitRepository(rootDirectory, configFile);
        RunGit(rootDirectory.FullPath, configFile, excludesFile: "", ["config", "core.ignorecase", "true"], standardInput: null, ignoreCase: true);

        rootDirectory.CreateTextFile(".gitignore", "bin/\n*.log\n[a-c]y\n!Keep.log\n/docs/*.MD\n");
        rootDirectory.CreateTextFile("src/.gitignore", "/local.txt\nTe[Ss]t\n");
        string[] paths = ["BIN/a.txt", "Bin/a.txt", "trace.LOG", "KEEP.LOG", "Ay", "DOCS/readme.md", "docs/a/readme.md", "SRC/LOCAL.txt", "src/local.TXT", "local.txt", "src/TEST", "a.txt"];

        var gitIgnored = RunGit(rootDirectory.FullPath, configFile, excludesFile: "", ["check-ignore", "--stdin", "-z", "--no-index"], string.Join('\0', paths) + '\0', ignoreCase: true)
            .Split('\0', StringSplitOptions.RemoveEmptyEntries);
        Assert.Contains("BIN/a.txt", gitIgnored);

        var matcher = new GitIgnoreMatcher(rootDirectory.FullPath);
        foreach (var path in paths)
        {
            // On a file system that compares the case, 'SRC' is not the directory that holds the second file
            if (OperatingSystem.IsWindows() || !path.StartsWith("SRC", StringComparison.Ordinal))
            {
                Assert.Equal(gitIgnored.Contains(path, StringComparer.Ordinal), matcher.IsIgnored(path, PathItemType.File), path);
            }
        }

        Assert.False(new GitIgnoreMatcher(rootDirectory.FullPath, new GitIgnoreMatcherOptions { IgnoreCase = false }).IsIgnored("trace.LOG"));
    }

    [Fact]
    public void PathWithNullCharacter()
    {
        using var rootDirectory = TemporaryDirectory.Create();
        rootDirectory.CreateTextFile(".gitignore", "*.log\n");
        rootDirectory.CreateTextFile("src/.gitignore", "*.txt\n");

        var matcher = new GitIgnoreMatcher(rootDirectory.FullPath);
        Assert.True(matcher.IsIgnored("src\0/a.log"));
        Assert.False(matcher.IsIgnored("src\0/a.txt"));
        Assert.False(matcher.IsIgnored("src\0"));
        Assert.True(matcher.GetDirectory("src/a\0").IsIgnored("a.txt", PathItemType.File));
        Assert.False(matcher.GetDirectory([]).GetSubdirectory("src\0").IsIgnored("a.txt", PathItemType.File));
    }

    [Fact]
    public void IgnoreCaseOption()
    {
        #region GitIgnoreMatcherOptions_IgnoreCase
        using var rootDirectory = TemporaryDirectory.Create();
        rootDirectory.CreateTextFile(".gitignore", "bin/\n");

        // Without a repository, the case matters unless the option is set
        Assert.False(new GitIgnoreMatcher(rootDirectory.FullPath).IsIgnored("BIN/App.dll"));

        var options = new GitIgnoreMatcherOptions { IgnoreCase = true };
        Assert.True(new GitIgnoreMatcher(rootDirectory.FullPath, options).IsIgnored("BIN/App.dll"));
        #endregion
    }

    [Theory]
    [InlineData("[core]\n\tignorecase = true\n", true)]
    [InlineData("[core]\r\n\tignorecase = true\r\n", true)]
    [InlineData("[core]\n\tignorecase = false\n", false)]
    [InlineData("[core]\n\tignorecase\n", true)]
    [InlineData("[core]\n\tignorecase =\n", false)]
    [InlineData("[core]\n\tignorecase = 1\n", true)]
    [InlineData("[core]\n\tignorecase = 0\n", false)]
    [InlineData("[core]\n\tIgnoreCase = \"yes\" ; comment\n", true)]
    [InlineData("[CORE] ignorecase = on # comment", true)]
    [InlineData("[core]\n\tignorecase # comment = false\n", true)]
    [InlineData("[core]\n\tignorecase = true\n[core]\n\tignorecase = false\n", false)]
    [InlineData("[core \"x\"]\n\tignorecase = true\n", false)]
    [InlineData("[other]\n\tignorecase = true\n", false)]
    [InlineData("[core]\n\t# ignorecase = true\n", false)]
    [InlineData("[core]\n\teditor = a \\\nignorecase = true\n", false)]
    [InlineData("[core]\n\tignorecase = tr\\\nue\n", true)]
    [InlineData("[core]\r\n\tignorecase = \\\r\nt\\\r\nrue\r\n", true)]
    [InlineData("[core]\n\tignorecase = \"tr\\\nue\"\n", true)]
    [InlineData("[core]\n\tignorecase = t\"ru\"e\n", true)]
    [InlineData("[core]\n\tignorecase = true\\\n # comment\n", true)]
    [InlineData("[core]\n\tignorecase = true\n\tignorecase = fal\\\nse\n", false)]
    [InlineData("[core]\n\tignorecase = true\n\teditor = a\\\nb\n", true)]
    [InlineData("[core]\n\teditor = \"a#\\\n\" \\\nignorecase = true\n", false)]
    [InlineData("[core]\n\teditor = a \\\r\nignorecase = true\r\n", false)]
    [InlineData("[core]\n\teditor = a \\\\\nignorecase = true\n", true)]
    [InlineData("[core]\n\t# C:\\src\\\n\tignorecase = true\n", true)]
    [InlineData("[core]\n\teditor = a ; C:\\src\\\n\tignorecase = true\n", true)]
    [InlineData("[core]\n\teditor = \"a;b\"\n\tignorecase = true\n", true)]
    [InlineData("[core\nignorecase = true", false)]
    [InlineData("ignorecase = true", false)]
    [InlineData("", false)]
    public void ReadsCoreIgnoreCase(string config, bool expected)
    {
        using var rootDirectory = TemporaryDirectory.Create();
        rootDirectory.CreateTextFile(".git/config", config);
        rootDirectory.CreateTextFile(".gitignore", "*.log\n");

        Assert.Equal(expected, new GitIgnoreMatcher(rootDirectory.FullPath).IsIgnored("a.LOG"));
        Assert.True(new GitIgnoreMatcher(rootDirectory.FullPath).IsIgnored("a.log"));
    }

    [Fact]
    public void GitIgnoreFileOpenedByAnotherProgram()
    {
        using var rootDirectory = TemporaryDirectory.Create();
        var path = rootDirectory.CreateTextFile(".gitignore", "secret.txt\n");

        using var other = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite);
        Assert.True(new GitIgnoreMatcher(rootDirectory.FullPath).IsIgnored("secret.txt"));
    }

    [Fact]
    public void GitIgnoreFileThatCannotBeRead()
    {
        // The other systems do not lock the files, and the tests can run as root there
        global::Xunit.Assert.SkipUnless(OperatingSystem.IsWindows(), "The test locks a file");

        using var rootDirectory = TemporaryDirectory.Create();
        var path = rootDirectory.CreateTextFile("src/.gitignore", "secret.txt\n");
        var excludePath = rootDirectory.CreateTextFile(".git/info/exclude", "*.log\n");
        var matcher = new GitIgnoreMatcher(rootDirectory.FullPath);
        using (new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            Assert.Throws<IOException>(() => matcher.IsIgnored("src/secret.txt"));
            Assert.Throws<IOException>(() => matcher.GetDirectory("src"));
            Assert.Throws<IOException>(() => matcher.EnumerateFiles().ToList());
        }

        // The error is not remembered
        Assert.True(matcher.IsIgnored("src/secret.txt"));

        using (new FileStream(excludePath, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            Assert.Throws<IOException>(() => new GitIgnoreMatcher(rootDirectory.FullPath));
        }
    }

    [Theory]
    [InlineData(new byte[] { 0xEF, 0xBB, 0xBF })]
    [InlineData(new byte[] { 0xFE, 0xFF, (byte)'\n' })]
    [InlineData(new byte[] { 0xFF, 0xFE, (byte)'\n' })]
    public void ReadsCoreIgnoreCaseAsUtf8(byte[] prefix)
    {
        using var rootDirectory = TemporaryDirectory.Create();
        rootDirectory.CreateTextFile(".gitignore", "a.txt\n");
        var path = rootDirectory.CreateEmptyFile(".git/config");
        File.WriteAllBytes(path, [.. prefix, .. "[core]\n\tignorecase = true\n"u8]);
        Assert.True(new GitIgnoreMatcher(rootDirectory.FullPath).IsIgnored("A.TXT"));
    }

    [Fact]
    public void GitIgnoreFileOfAnIgnoredDirectoryIsNotRead()
    {
        global::Xunit.Assert.SkipUnless(OperatingSystem.IsWindows(), "The test locks a file");

        using var rootDirectory = TemporaryDirectory.Create();
        rootDirectory.CreateTextFile(".gitignore", "build/\n");
        var path = rootDirectory.CreateTextFile("build/.gitignore", "*.txt\n");
        rootDirectory.CreateEmptyFile("build/out.dll");
        rootDirectory.CreateEmptyFile("build/bin/out.dll");

        var matcher = new GitIgnoreMatcher(rootDirectory.FullPath);
        using (new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            Assert.True(matcher.IsIgnored("build/out.dll"));
            Assert.True(matcher.IsIgnored("build/bin"));
            Assert.True(matcher.IsIgnored("build/bin/out.dll"));
            Assert.True(matcher.IsIgnored("build/out.dll", PathItemType.File));
        }
    }

    [Fact]
    public void NestedRepositoriesAndLinks()
    {
        using var rootDirectory = TemporaryDirectory.Create();
        var configFile = rootDirectory.CreateEmptyFile("gitconfig");
        InitRepository(rootDirectory, configFile);
        rootDirectory.CreateTextFile(".gitignore", "link/\ngitconfig\n");
        rootDirectory.CreateEmptyFile("target/a.txt");
        rootDirectory.CreateEmptyFile("notrepository/file.txt");
        rootDirectory.CreateEmptyFile("nested/file.txt");
        RunGit(Path.Combine(rootDirectory.FullPath, "nested"), configFile, excludesFile: "", "init", "--quiet");
        rootDirectory.CreateEmptyFile("submodule/file.txt");
        rootDirectory.CreateTextFile("submodule/.git", "gitdir: ../nested/.git\n");
        Directory.CreateDirectory(Path.Combine(rootDirectory.FullPath, "notrepository", ".git"));
        var hasLink = TryCreateSymbolicLink(Path.Combine(rootDirectory.FullPath, "link"), "target");

        var gitFiles = RunGit(rootDirectory.FullPath, configFile, excludesFile: "", "ls-files", "--others", "--exclude-standard", "-z")
            .Split('\0', StringSplitOptions.RemoveEmptyEntries)
            .Where(path => path[^1] is not '/')
            .Order(StringComparer.Ordinal)
            .ToArray();

        var matcher = new GitIgnoreMatcher(rootDirectory.FullPath);
        string[] expected = hasLink ? [".gitignore", "link", "notrepository/file.txt", "target/a.txt"] : [".gitignore", "notrepository/file.txt", "target/a.txt"];
        Assert.Equal(expected, gitFiles);
        Assert.Equal(expected, GetRelativeFiles(matcher, rootDirectory.FullPath));

        // A link is a file for git, so 'link/' does not match it
        if (hasLink)
        {
            Assert.False(matcher.IsIgnored("link"));
        }

        Assert.True(matcher.IsIgnored("link", PathItemType.Directory));
        Assert.True(matcher.IsIgnored("link/"));
    }

    [Fact]
    public void LinksAreNotFollowedToReadTheRules()
    {
        using var rootDirectory = TemporaryDirectory.Create();
        rootDirectory.CreateTextFile("outside/.gitignore", "*.txt\n");
        rootDirectory.CreateTextFile("outside/sub/.gitignore", "*.md\n");
        rootDirectory.CreateEmptyFile("root/a/b.txt");
        if (!TryCreateSymbolicLink(Path.Combine(rootDirectory.FullPath, "root", "link"), Path.Combine(rootDirectory.FullPath, "outside")))
        {
            global::Xunit.Assert.Skip("The symbolic links cannot be created");
        }

        File.CreateSymbolicLink(Path.Combine(rootDirectory.FullPath, "root", "a", ".gitignore"), Path.Combine(rootDirectory.FullPath, "outside", ".gitignore"));

        var matcher = new GitIgnoreMatcher(Path.Combine(rootDirectory.FullPath, "root"));
        Assert.False(matcher.IsIgnored("a/b.txt"));
        Assert.False(matcher.IsIgnored("link/b.txt"));
        Assert.False(matcher.IsIgnored("link/sub/b.md"));
        Assert.False(matcher.GetDirectory("link/sub").IsIgnored("b.md", PathItemType.File));
        Assert.False(matcher.GetDirectory("").GetSubdirectory("link").GetSubdirectory("sub").IsIgnored("b.md", PathItemType.File));
    }

    [Fact]
    public void PathsOutsideTheRootDirectoryAreRejected()
    {
        using var rootDirectory = TemporaryDirectory.Create();
        rootDirectory.CreateTextFile(".gitignore", "*.txt\n");
        rootDirectory.CreateTextFile("root/.gitignore", "*.log\nbin/\n");
        rootDirectory.CreateTextFile("root/src/.gitignore", "*.tmp\n");
        var matcher = new GitIgnoreMatcher(Path.Combine(rootDirectory.FullPath, "root"));

        foreach (var path in (string[])["../x.txt", "..", "a/../../x.txt", "/a.log", Path.Combine(matcher.RootDirectory, "a.log")])
        {
            Assert.Throws<ArgumentException>(() => matcher.IsIgnored(path));
            Assert.Throws<ArgumentException>(() => matcher.IsIgnored(path, PathItemType.File));
            Assert.Throws<ArgumentException>(() => matcher.GetDirectory(path));
            Assert.Throws<ArgumentException>(() => matcher.GetDirectory("src").GetSubdirectory(path));
        }

        Assert.Throws<ArgumentException>(() => matcher.GetDirectory("src").GetSubdirectory(".."));

        // The other paths are normalized as git does
        Assert.True(matcher.IsIgnored("./a.log"));
        Assert.True(matcher.IsIgnored("src/../a.log"));
        Assert.True(matcher.IsIgnored("x/../src//./a.tmp"));
        Assert.True(matcher.IsIgnored("a/./bin/x"));
        Assert.False(matcher.IsIgnored("bin/../a.cs"));
        Assert.False(matcher.IsIgnored("."));
        Assert.False(matcher.IsIgnored("src/.."));
        Assert.True(matcher.GetDirectory("./src/").IsIgnored("a.tmp", PathItemType.File));
        Assert.True(matcher.GetDirectory("").GetSubdirectory("x/../src").IsIgnored("a.tmp", PathItemType.File));
        Assert.True(matcher.GetDirectory("").GetSubdirectory("src/App").IsIgnored("a.tmp", PathItemType.File));
        if (OperatingSystem.IsWindows())
        {
            Assert.True(matcher.IsIgnored(@"src\..\src\a.tmp"));
            Assert.Throws<ArgumentException>(() => matcher.IsIgnored(@"src\..\..\a.tmp"));
            Assert.False(matcher.IsIgnored(".. /x.txt"));
            Assert.False(matcher.IsIgnored("a|b/x.txt"));
        }
    }

    // git writes such a file for a worktree. This one uses the administrative share of the computer, which stands for the
    // share of another computer.
    [Theory]
    [InlineData("gitdir: {0}\n")]
    [InlineData(null)]
    public void GitDirectoryOnANetworkShareIsNotRead(string? gitFileFormat)
    {
        global::Xunit.Assert.SkipUnless(OperatingSystem.IsWindows(), "Only Windows opens the network shares from a path");

        using var rootDirectory = TemporaryDirectory.Create();
        rootDirectory.CreateTextFile("repository/info/exclude", "*.log\n");
        rootDirectory.CreateTextFile("repository/config", "[core]\nignorecase = true\n");
        rootDirectory.CreateTextFile("root/.gitignore", "*.txt\n");
        var path = Path.Combine(rootDirectory.FullPath, "repository");
        var networkPath = $@"\\localhost\{path[0]}$\{path[3..]}";
        if (gitFileFormat is not null)
        {
            rootDirectory.CreateTextFile("root/.git", string.Format(CultureInfo.InvariantCulture, gitFileFormat, networkPath));
        }
        else
        {
            rootDirectory.CreateTextFile("root/.git/commondir", networkPath);
        }

        var matcher = new GitIgnoreMatcher(Path.Combine(rootDirectory.FullPath, "root"));
        Assert.False(matcher.IsIgnored("a.log"));
        Assert.False(matcher.IsIgnored("a.TXT"));

        // The same directory with its local path is read
        if (gitFileFormat is not null)
        {
            rootDirectory.CreateTextFile("root/.git", string.Format(CultureInfo.InvariantCulture, gitFileFormat, path));
            matcher = new GitIgnoreMatcher(Path.Combine(rootDirectory.FullPath, "root"));
            Assert.True(matcher.IsIgnored("a.log"));
            Assert.True(matcher.IsIgnored("a.TXT"));
        }
    }

    [Fact]
    public void TheNumberOfRememberedDirectoriesIsLimited()
    {
        using var rootDirectory = TemporaryDirectory.Create();
        rootDirectory.CreateTextFile("src/.gitignore", "*.log\n");
        var matcher = new GitIgnoreMatcher(rootDirectory.FullPath);
        for (var i = 0; i < GitIgnoreMatcher.MaxInheritedRulesCount * 2; i++)
        {
            Assert.True(matcher.IsIgnored($"src/{i}/a.log", PathItemType.File));
        }

        Assert.True(matcher.CachedDirectoryCount <= GitIgnoreMatcher.MaxInheritedRulesCount + 1);
    }

    private static void InitRepository(TemporaryDirectory rootDirectory, string configFile)
    {
        try
        {
            RunGit(rootDirectory.FullPath, configFile, excludesFile: "", "init", "--quiet");
        }
        catch (Win32Exception)
        {
            global::Xunit.Assert.Skip("git is not installed");
        }
    }

    private static bool TryCreateSymbolicLink(string path, string target)
    {
        try
        {
            Directory.CreateSymbolicLink(path, target);
            return true;
        }
        catch (Exception ex) when (OperatingSystem.IsWindows() && ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}
