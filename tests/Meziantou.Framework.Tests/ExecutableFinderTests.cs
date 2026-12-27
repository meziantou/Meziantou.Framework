using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using Meziantou.Xunit;

namespace Meziantou.Framework.Tests;

public class ExecutableFinderTests
{
    private const string DefaultPathExt = ".COM;.EXE;.BAT;.CMD";

    [Fact, RunIf(TestOperatingSystems.Windows)]
    public void GetFullExecutablePathTests_Windows()
    {
        var result = ExecutableFinder.GetFullExecutablePath("calc");
        Assert.Equal(@"C:\Windows\System32\calc.exe", result, ignoreCase: true);
    }

    [Fact, RunIf(TestOperatingSystems.Windows)]
    public void GetFullExecutablePathTests_Windows_CurrentFolder()
    {
        var fileNameWithoutExtension = $"meziantou.{Guid.NewGuid():N}";
        var path = Path.GetFullPath(fileNameWithoutExtension + ".exe");
        File.WriteAllBytes(path, []);
        var result = ExecutableFinder.GetFullExecutablePath(fileNameWithoutExtension, Path.GetDirectoryName(path));
        Assert.Equal(path, result, ignoreCase: true);
    }

    [Fact, RunIf(TestOperatingSystems.Windows)]
    public void GetFullExecutablePathTests_Windows_PrefersPathExtOverExtensionlessFile()
    {
        var dir = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var fileName = $"meziantou_{Guid.NewGuid():N}";
            File.WriteAllBytes(Path.Combine(dir, fileName), []);
            var cmdPath = Path.Combine(dir, fileName + ".cmd");
            File.WriteAllBytes(cmdPath, []);

            var result = ExecutableFinder.GetFullExecutablePath(fileName, dir);

            Assert.Equal(cmdPath, result, ignoreCase: true);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact, RunIf(TestOperatingSystems.Windows)]
    public void GetFullExecutablePathTests_Windows_QuotedPathEntry()
    {
        var root = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        var dir = Path.Combine(root, "a;b");
        Directory.CreateDirectory(dir);
        try
        {
            var fileName = $"meziantou_{Guid.NewGuid():N}";
            var filePath = Path.Combine(dir, fileName + ".cmd");
            File.WriteAllBytes(filePath, []);

            var result = ExecutableFinder.GetFullExecutablePath(fileName, workingDirectory: null, pathVariable: $";;\"{dir}\";", DefaultPathExt);

            Assert.Equal(filePath, result, ignoreCase: true);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Theory]
    [InlineData(null, new string[0])]
    [InlineData("", new string[0])]
    [InlineData(@"C:\Tools;C:\Bin", new[] { @"C:\Tools", @"C:\Bin" })]
    [InlineData(@";C:\Tools;;C:\Bin;", new[] { @"C:\Tools", @"C:\Bin" })]
    [InlineData(@"""C:\Program Files\Foo"";C:\Bin", new[] { @"C:\Program Files\Foo", @"C:\Bin" })]
    [InlineData(@"""C:\Tools;Bin"";C:\Other", new[] { @"C:\Tools;Bin", @"C:\Other" })]
    [InlineData(@"C:\""Program Files""\Foo", new[] { @"C:\Program Files\Foo" })]
    [InlineData(@""""";C:\Tools", new[] { @"C:\Tools" })]
    public void SplitPathVariable_Windows(string? pathVariable, string[] expected)
    {
        Assert.Equal(expected, ExecutableFinder.SplitPathVariable(pathVariable, isWindows: true));
    }

    [Theory]
    [InlineData(null, new string[0])]
    [InlineData("/usr/bin:/bin", new[] { "/usr/bin", "/bin" })]
    [InlineData("/usr/bin::/bin", new[] { "/usr/bin", "", "/bin" })]
    [InlineData("\"/usr/bin\"", new[] { "\"/usr/bin\"" })]
    public void SplitPathVariable_Unix(string? pathVariable, string[] expected)
    {
        Assert.Equal(expected, ExecutableFinder.SplitPathVariable(pathVariable, isWindows: false));
    }

    [Fact, RunIf(TestOperatingSystems.Windows)]
    public void GetFullExecutablePathTests_Windows_ExtensionlessFileOnly_ReturnsNull()
    {
        var dir = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var fileName = $"meziantou_{Guid.NewGuid():N}";
            File.WriteAllBytes(Path.Combine(dir, fileName), []);

            var result = ExecutableFinder.GetFullExecutablePath(fileName, dir);

            Assert.Null(result);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact, RunIf(TestOperatingSystems.Windows)]
    public void GetFullExecutablePathTests_Windows_NameWithExtension_ReturnsExactFile()
    {
        var dir = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var fileName = $"meziantou_{Guid.NewGuid():N}";
            File.WriteAllBytes(Path.Combine(dir, fileName), []);
            var cmdPath = Path.Combine(dir, fileName + ".cmd");
            File.WriteAllBytes(cmdPath, []);

            var result = ExecutableFinder.GetFullExecutablePath(fileName + ".cmd", dir);

            Assert.Equal(cmdPath, result, ignoreCase: true);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact, RunIf(TestOperatingSystems.Windows)]
    public void GetFullExecutablePathTests_Windows_Npm()
    {
        var npmPath = ExecutableFinder.GetFullExecutablePath("npm");
        global::Xunit.Assert.SkipWhen(npmPath is null, "npm is not installed.");

        Assert.True(Path.HasExtension(npmPath), $"'{npmPath}' must have an extension");
    }

    // Validates the assumption ExecutableFinder relies on: Windows cannot start an extensionless file, such as the 'npm' shell
    // script that the Node.js installer ships for Git Bash.
    [Fact, RunIf(TestOperatingSystems.Windows)]
    public void ProcessStart_Windows_ExtensionlessFile_Fails()
    {
        var dir = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var filePath = Path.Combine(dir, $"meziantou_{Guid.NewGuid():N}");
            File.WriteAllText(filePath, "#!/bin/sh\necho hello\n");

            var psi = new ProcessStartInfo(filePath)
            {
                UseShellExecute = false,
                RedirectStandardOutput = true,
                CreateNoWindow = true,
            };

            var exception = Assert.Throws<Win32Exception>(() => Process.Start(psi)?.Dispose());

            // ERROR_BAD_EXE_FORMAT: "The specified executable is not a valid application for this OS platform"
            Assert.Equal(193, exception.NativeErrorCode);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Theory, RunIf(TestOperatingSystems.Windows)]
    [InlineData(".cmd")]
    [InlineData(".bat")]
    public async Task ProcessStart_Windows_ResolvedFileWithExtension_Succeeds(string extension)
    {
        var dir = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var fileName = $"meziantou_{Guid.NewGuid():N}";
            File.WriteAllText(Path.Combine(dir, fileName), "#!/bin/sh\necho hello\n");
            File.WriteAllText(Path.Combine(dir, fileName + extension), "@echo hello\r\n");

            var resolvedPath = ExecutableFinder.GetFullExecutablePath(fileName, dir);
            Assert.NotNull(resolvedPath);

            var psi = new ProcessStartInfo(resolvedPath)
            {
                UseShellExecute = false,
                RedirectStandardOutput = true,
                CreateNoWindow = true,
            };

            using var process = Process.Start(psi);
            Assert.NotNull(process);
            var output = await process.StandardOutput.ReadToEndAsync(TestContext.Current.CancellationToken);
            await process.WaitForExitAsync(TestContext.Current.CancellationToken);

            Assert.Equal(0, process.ExitCode);
            Assert.Equal("hello", output.Trim());
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    // cmd.exe is the reference implementation: each file echoes its own location, so the output of 'cmd /c <name>' tells which
    // file cmd.exe runs. In the layout, directories are separated by '|' and files by ','. The first directory is the working
    // directory, which cmd.exe searches before PATH, and the next ones are the PATH entries.
    [Theory, RunIf(TestOperatingSystems.Windows)]
    [InlineData("tool", "|tool,tool.cmd", DefaultPathExt)]
    [InlineData("tool", "|tool", DefaultPathExt)]
    [InlineData("tool", "|tool|tool.cmd", DefaultPathExt)]
    [InlineData("tool", "|tool.bat,tool.cmd", DefaultPathExt)]
    [InlineData("tool", "|tool.bat,tool.cmd", ".CMD;.BAT")]
    [InlineData("tool", "|tool.cmd|tool.bat", DefaultPathExt)]
    [InlineData("tool", "tool.cmd|tool.bat", DefaultPathExt)]
    [InlineData("tool", "tool|tool.cmd", DefaultPathExt)]
    [InlineData("tool", "|tool,tool.cmd", null)]
    [InlineData("TOOL", "|tool.cmd", DefaultPathExt)]
    [InlineData("tool.cmd", "|tool,tool.cmd", DefaultPathExt)]
    [InlineData("tool.cmd", "|tool.cmd.bat,tool.cmd", DefaultPathExt)]
    [InlineData("tool.v2", "|tool.v2.cmd", DefaultPathExt)]
    public async Task GetFullExecutablePathTests_Windows_MatchesCmd(string executableName, string layout, string? pathExt)
    {
        var root = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        try
        {
            var directories = layout.Split('|');
            for (var i = 0; i < directories.Length; i++)
            {
                var directory = Path.Combine(root, i.ToString(CultureInfo.InvariantCulture));
                Directory.CreateDirectory(directory);
                foreach (var fileName in directories[i].Split(',', StringSplitOptions.RemoveEmptyEntries))
                {
                    File.WriteAllText(Path.Combine(directory, fileName), $"@echo {i}\\{fileName}\r\n");
                }
            }

            var workingDirectory = Path.Combine(root, "0");
            var path = string.Join(';', Enumerable.Range(1, directories.Length - 1).Select(i => Path.Combine(root, i.ToString(CultureInfo.InvariantCulture))));

            var psi = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "cmd.exe"))
            {
                ArgumentList = { "/d", "/c", executableName },
                WorkingDirectory = workingDirectory,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
            };
            psi.Environment["PATH"] = path;
            psi.Environment.Remove("NoDefaultCurrentDirectoryInExePath");
            if (pathExt is null)
            {
                psi.Environment.Remove("PATHEXT");
            }
            else
            {
                psi.Environment["PATHEXT"] = pathExt;
            }

            using var process = Process.Start(psi);
            Assert.NotNull(process);
            var outputTask = process.StandardOutput.ReadToEndAsync(TestContext.Current.CancellationToken);
            var errorTask = process.StandardError.ReadToEndAsync(TestContext.Current.CancellationToken);
            await process.WaitForExitAsync(TestContext.Current.CancellationToken);
            var output = (await outputTask).Trim();
            var error = (await errorTask).Trim();

            // Every file echoes its location, so no output means cmd.exe did not recognize the command. It then exits with 9009,
            // or with 1 when an extensionless file with this name exists.
            var cmdResult = output.Length > 0 ? output : null;
            Assert.True(cmdResult is null ? process.ExitCode is not 0 : process.ExitCode is 0, $"cmd.exe exited with code {process.ExitCode}: {output} {error}");

            var result = ExecutableFinder.GetFullExecutablePath(executableName, workingDirectory, path, pathExt);
            var finderResult = result is null ? null : Path.GetRelativePath(root, result);

            Assert.Equal(cmdResult, finderResult, ignoreCase: true);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void ExecutableFinder_GetFullExecutablePath_Example()
    {
        #region ExecutableFinder_GetFullExecutablePath
        string? gitPath = ExecutableFinder.GetFullExecutablePath("git");
        if (gitPath is not null)
        {
            Assert.True(File.Exists(gitPath));
        }
        #endregion
    }

    [Fact(DisableParallelization = true)]
    public void GetFullExecutablePathFromAbsoluteDirectories_IgnoresTheEntriesThatDependOnTheCurrentDirectory()
    {
        var root = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        var currentDirectory = Path.Combine(root, "current");
        var binDirectory = Path.Combine(root, "bin");
        var previousDirectory = Environment.CurrentDirectory;
        try
        {
            foreach (var directory in new[] { currentDirectory, Path.Combine(currentDirectory, "sub"), binDirectory })
            {
                Directory.CreateDirectory(directory);
                var filePath = Path.Combine(directory, "tool.exe");
                File.WriteAllBytes(filePath, []);
                if (!OperatingSystem.IsWindows())
                {
                    File.SetUnixFileMode(filePath, UnixFileMode.UserRead | UnixFileMode.UserExecute);
                }
            }

            Environment.CurrentDirectory = currentDirectory;
            var separator = Path.PathSeparator;
            var relativeEntries = $"{separator}.{separator}sub{separator}{separator}";
            Assert.Equal(Path.Combine(binDirectory, "tool.exe"), ExecutableFinder.GetFullExecutablePathFromAbsoluteDirectories("tool.exe", relativeEntries + binDirectory, DefaultPathExt));
            Assert.Null(ExecutableFinder.GetFullExecutablePathFromAbsoluteDirectories("tool.exe", relativeEntries, DefaultPathExt));
            Assert.Null(ExecutableFinder.GetFullExecutablePathFromAbsoluteDirectories("tool.exe", pathVariable: null, DefaultPathExt));
        }
        finally
        {
            Environment.CurrentDirectory = previousDirectory;
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact, RunIf(TestOperatingSystems.Linux | TestOperatingSystems.MacOS)]
    public void GetFullExecutablePathTests_Linux()
    {
        var result = ExecutableFinder.GetFullExecutablePath("ls");
        Assert.True(result is "/bin/ls" or "/usr/bin/ls");
    }

    [Fact, RunIf(TestOperatingSystems.Linux | TestOperatingSystems.MacOS)]
    public void GetFullExecutablePathTests_Unix_WithoutExecuteBit_ReturnsNull()
    {
        var dir = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var fileName = $"meziantou.{Guid.NewGuid():N}";
            var filePath = Path.Combine(dir, fileName);
            File.WriteAllBytes(filePath, []);
            File.SetUnixFileMode(filePath, UnixFileMode.UserRead | UnixFileMode.UserWrite);

            var result = ExecutableFinder.GetFullExecutablePath(fileName, dir);

            Assert.Null(result);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact, RunIf(TestOperatingSystems.Linux | TestOperatingSystems.MacOS)]
    public void GetFullExecutablePathTests_Unix_WithExecuteBit_ReturnsPath()
    {
        var dir = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var fileName = $"meziantou.{Guid.NewGuid():N}";
            var filePath = Path.Combine(dir, fileName);
            File.WriteAllBytes(filePath, []);
            File.SetUnixFileMode(filePath, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);

            var result = ExecutableFinder.GetFullExecutablePath(fileName, dir);

            Assert.Equal(filePath, result);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }
}
