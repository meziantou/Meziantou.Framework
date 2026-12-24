using System.Diagnostics;
using Meziantou.Xunit;

namespace Meziantou.Framework.Tests;

public class TemporaryDirectoryTests
{
    [Fact]
    public void ReadmeExample_TemporaryDirectory()
    {
        #region TemporaryDirectory_Create
        using var temporaryDirectory = TemporaryDirectory.Create();
        temporaryDirectory.CreateEmptyFile("test/demo.txt");
        File.WriteAllText(temporaryDirectory.GetFullPath("foo.txt"), "bar");
        #endregion

        Assert.True(File.Exists(temporaryDirectory.GetFullPath("test/demo.txt")));
        Assert.Equal("bar", File.ReadAllText(temporaryDirectory.GetFullPath("foo.txt")));
    }

    [Fact]
    public void ReadmeExample_TemporaryFile()
    {
        #region TemporaryFile_Create
        // Generated name under the system temp folder
        using var temporaryFile = TemporaryFile.Create();
        File.WriteAllText(temporaryFile.FullPath, "content");

        // Choose the file name; a unique parent folder is created for it
        using var namedFile = TemporaryFile.Create("custom.txt");

        // Choose the full path. The file must not already exist.
        using var atPath = TemporaryFile.Create(FullPath.Combine(Path.GetTempPath(), $"custom-{Guid.NewGuid():N}.txt"));
        #endregion

        Assert.Equal("content", File.ReadAllText(temporaryFile.FullPath));
        Assert.Equal("custom.txt", namedFile.FullPath.Name);
    }

    [Fact]
    public async Task DocumentationExample()
    {
        #region TemporaryDirectory_Example
        // Basic usage with using statement
        using var tempDir = TemporaryDirectory.Create();
        var filePath = tempDir.CreateTextFile("test.txt", "Hello World");
        Assert.Equal("Hello World", File.ReadAllText(filePath));
        // Directory is automatically deleted when disposed

        // Async disposal
        await using var tempDir2 = TemporaryDirectory.Create();
        await tempDir2.CreateTextFileAsync("data.json", "{}");

        // Working with subdirectories
        using var tempDir3 = TemporaryDirectory.Create();
        tempDir3.CreateDirectory("subdir");
        var nestedFile = tempDir3.GetFullPath("subdir/file.txt");
        File.WriteAllText(nestedFile, "content");

        // Using path operators
        using var tempDir4 = TemporaryDirectory.Create();
        var path = tempDir4 / "data" / "output.txt";
        Assert.Equal(tempDir4.GetFullPath("data/output.txt"), path);
        #endregion
    }

    [Fact]
    public void DocumentationExample_GetFullPath()
    {
        #region TemporaryDirectory_GetFullPath
        using var tempDir = TemporaryDirectory.Create();
        var fullPath = tempDir.GetFullPath("data/output.txt");
        Assert.Equal(tempDir.FullPath / "data" / "output.txt", fullPath);
        #endregion
    }

    [Fact]
    public void DocumentationExample_CreateEmptyFile()
    {
        #region TemporaryDirectory_CreateEmptyFile
        using var tempDir = TemporaryDirectory.Create();
        var filePath = tempDir.CreateEmptyFile("test.txt");
        Assert.Equal(0, new FileInfo(filePath).Length);
        #endregion
    }

    [Fact]
    public void DocumentationExample_CreateTextFile()
    {
        #region TemporaryDirectory_CreateTextFile
        using var tempDir = TemporaryDirectory.Create();
        var filePath = tempDir.CreateTextFile("config.json", "{ \"setting\": \"value\" }");
        Assert.Equal("{ \"setting\": \"value\" }", File.ReadAllText(filePath));
        #endregion
    }

    [Fact]
    public async Task DocumentationExample_CreateTextFileAsync()
    {
        #region TemporaryDirectory_CreateTextFileAsync
        await using var tempDir = TemporaryDirectory.Create();
        var filePath = await tempDir.CreateTextFileAsync("data.txt", "Hello World");
        Assert.Equal("Hello World", await File.ReadAllTextAsync(filePath));
        #endregion
    }

    [Fact]
    public void DocumentationExample_CreateDirectory()
    {
        #region TemporaryDirectory_CreateDirectory
        using var tempDir = TemporaryDirectory.Create();
        var dirPath = tempDir.CreateDirectory("data/output");
        Assert.True(Directory.Exists(dirPath));
        #endregion
    }

    [Fact]
    public void DocumentationExample_SlashOperator()
    {
        #region TemporaryDirectory_SlashOperator
        using var tempDir = TemporaryDirectory.Create();
        var filePath = tempDir / "data" / "output.txt";
        Assert.Equal(tempDir.GetFullPath("data/output.txt"), filePath);
        #endregion
    }

    [Fact]
    public void DocumentationExample_TemporaryFile()
    {
        #region TemporaryFile_Example
        // Basic usage with using statement
        using var tempFile = TemporaryFile.Create();
        File.WriteAllText(tempFile, "content");

        // Provide a file name
        using var tempFile2 = TemporaryFile.Create("custom.txt");
        Assert.Equal("custom.txt", tempFile2.FullPath.Name);

        // Provide a full path. The file must not exist.
        using var tempFile3 = TemporaryFile.Create(Path.Combine(Path.GetTempPath(), $"custom-{Guid.NewGuid():N}.txt"));
        #endregion
    }

    [Fact]
    public void CreateInParallel()
    {
        const int Iterations = 400;
        var dirs = new TemporaryDirectory[Iterations];

        try
        {
            Parallel.For(0, Iterations, new ParallelOptions { MaxDegreeOfParallelism = 50 }, i =>
            {
                dirs[i] = TemporaryDirectory.Create();
                dirs[i].CreateEmptyFile("test.txt");
            });

            Assert.HasCount(Iterations, dirs.Select(dir => dir.FullPath).Distinct());

            Assert.All(dirs, dir => Assert.True(Directory.Exists(dir.FullPath)));
        }
        finally
        {
            foreach (var item in dirs)
            {
                item?.Dispose();
            }
        }
    }

    [Fact]
    public void DisposedDeletedDirectory()
    {
        FullPath path;
        using (var dir = TemporaryDirectory.Create())
        {
            path = dir.FullPath;
            File.WriteAllText(dir.GetFullPath("a.txt"), "content");
        }

        Assert.False(Directory.Exists(path));
    }

    [Fact]
    public async Task DisposeAsyncDeletedDirectory()
    {
        FullPath path;
        await using (var dir = TemporaryDirectory.Create())
        {
            path = dir.FullPath;
            await File.WriteAllTextAsync(dir.GetFullPath("a.txt"), "content".AsMemory());
        }

        Assert.False(Directory.Exists(path));
    }

    [Theory]
    [RunIf(TestOperatingSystems.Windows)]
    [InlineData("NUL", false)]
    [InlineData("NUL", true)]
    [InlineData(@"dir.\file.txt", false)]
    [InlineData(@"dir.\file.txt", true)]
    public async Task DisposeDeletesTheNamesChangedByWindows(string relativePath, bool useAsync)
    {
        var dir = TemporaryDirectory.Create();
        var extendedPath = dir.FullPath.ToWindowsExtendedPath();
        try
        {
            // Only an extended path can create these files
            var file = Path.Combine(extendedPath, relativePath);
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            await File.WriteAllTextAsync(file, "content", XunitCancellationToken);
            File.SetAttributes(file, FileAttributes.ReadOnly);

            if (useAsync)
            {
                await dir.DisposeAsync();
            }
            else
            {
                dir.Dispose();
            }

            Assert.False(Directory.Exists(extendedPath));
        }
        finally
        {
            if (Directory.Exists(extendedPath))
            {
                File.SetAttributes(Path.Combine(extendedPath, relativePath), FileAttributes.Normal);
                Directory.Delete(extendedPath, recursive: true);
            }
        }
    }

    [Fact]
    public async Task DisposeDoesNotChangeThePermissionsOfSymbolicLinkTargets()
    {
        // Setting FileSystemInfo.Attributes on Unix changes the mode of the target of a symbolic link
        if (OperatingSystem.IsWindows())
            return;

        var outside = Directory.CreateTempSubdirectory();
        try
        {
            var file = Path.Combine(outside.FullName, "read-only.txt");
            File.WriteAllText(file, "content");
            File.SetUnixFileMode(file, UnixFileMode.UserRead);
            var directory = Path.Combine(outside.FullName, "read-only");
            Directory.CreateDirectory(directory);
            File.SetUnixFileMode(directory, UnixFileMode.UserRead | UnixFileMode.UserExecute);

            FullPath path;
            using (var dir = TemporaryDirectory.Create())
            {
                path = dir.FullPath;
                File.CreateSymbolicLink(dir.GetFullPath("file-link"), file);
                Directory.CreateSymbolicLink(dir.GetFullPath("directory-link"), directory);
            }

            await using (var dir = TemporaryDirectory.Create())
            {
                dir.CreateDirectory("sub");
                File.CreateSymbolicLink(dir.GetFullPath("sub/file-link"), file);
                Directory.CreateSymbolicLink(dir.GetFullPath("sub/directory-link"), directory);
            }

            Assert.False(Directory.Exists(path));
            Assert.True(File.Exists(file));
            Assert.True(Directory.Exists(directory));
            Assert.Equal(UnixFileMode.UserRead, File.GetUnixFileMode(file));
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserExecute, File.GetUnixFileMode(directory));
        }
        finally
        {
            File.SetUnixFileMode(Path.Combine(outside.FullName, "read-only"), UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            outside.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task ImplicitConversions()
    {
        await using var dir = TemporaryDirectory.Create();
        FullPath path = dir;
        string pathStr = dir;
        DirectoryInfo di = dir;

        Assert.Equal(dir.FullPath.Value, path.Value);
        Assert.Equal(dir.FullPath.Value, pathStr);
        Assert.Equal(dir.FullPath.Value, di.FullName);
    }

    [Fact]
    public async Task SlashOperator()
    {
        await using var dir = TemporaryDirectory.Create();
        var path = dir / "subdir" / "file.txt";
        Assert.Equal(dir.GetFullPath("subdir/file.txt"), path);
    }

    [Theory]
    [InlineData("../escape.txt")]
    [InlineData("sub/../../escape.txt")]
    [InlineData("..")]
    public void GetFullPathRejectsPathsOutsideTheDirectory(string relativePath)
    {
        using var dir = TemporaryDirectory.Create();

        Assert.Throws<ArgumentException>(() => dir.GetFullPath(relativePath));
        Assert.Throws<ArgumentException>(() => dir.CreateTextFile(relativePath, "content"));
        Assert.Throws<ArgumentException>(() => dir.CreateEmptyFile(relativePath));
        Assert.Throws<ArgumentException>(() => dir.CreateDirectory(relativePath));
        Assert.Throws<ArgumentException>(() => dir / relativePath);
    }

    [Fact]
    public void GetFullPathRejectsARootedPath()
    {
        using var dir = TemporaryDirectory.Create();
        var rooted = FullPath.Combine(Path.GetTempPath(), "escape.txt");

        Assert.Throws<ArgumentException>(() => dir.GetFullPath(rooted.Value));
    }

    [Fact]
    public void GetFullPathAllowsPathsInsideTheDirectory()
    {
        using var dir = TemporaryDirectory.Create();

        Assert.Equal(dir.FullPath / "a.txt", dir.GetFullPath("a.txt"));
        Assert.Equal(dir.FullPath / "sub" / "a.txt", dir.GetFullPath("sub/a.txt"));
        Assert.Equal(dir.FullPath / "a.txt", dir.GetFullPath("sub/../a.txt"));
        Assert.Equal(dir.FullPath, dir.GetFullPath(""));
    }

    [Fact]
    public void CreateTextFileReturnsThePathAndWritesTheContent()
    {
        using var dir = TemporaryDirectory.Create();

        var path = dir.CreateTextFile("a.txt", "content");

        Assert.Equal(dir.GetFullPath("a.txt"), path);
        Assert.Equal("content", File.ReadAllText(path));
    }

    [Fact]
    public async Task CreateTextFileAsyncReturnsThePathAndWritesTheContent()
    {
        await using var dir = TemporaryDirectory.Create();

        var path = await dir.CreateTextFileAsync("a.txt", "content", XunitCancellationToken);

        Assert.Equal(dir.GetFullPath("a.txt"), path);
        Assert.Equal("content", await File.ReadAllTextAsync(path, XunitCancellationToken));
    }

    [Fact]
    public void CreateEmptyFileReturnsThePathAndCreatesAnEmptyFile()
    {
        using var dir = TemporaryDirectory.Create();

        var path = dir.CreateEmptyFile("a.txt");

        Assert.Equal(dir.GetFullPath("a.txt"), path);
        Assert.Empty(File.ReadAllText(path));
    }

    [Fact]
    public void CreateDirectoryReturnsThePathAndCreatesTheDirectory()
    {
        using var dir = TemporaryDirectory.Create();

        var path = dir.CreateDirectory("sub/nested");

        Assert.Equal(dir.GetFullPath("sub/nested"), path);
        Assert.True(Directory.Exists(path));
    }

    [Fact]
    public void CreateFileCreatesTheParentDirectories()
    {
        using var dir = TemporaryDirectory.Create();

        var path = dir.CreateTextFile("sub/nested/a.txt", "content");

        Assert.True(File.Exists(path));
        Assert.True(Directory.Exists(dir.GetFullPath("sub/nested")));
    }

    [Fact]
    [RunIf(TestOperatingSystems.Windows)]
    public void GetFullPath_CannotEscapeADirectoryOfAVolumePath()
    {
        using var parent = TemporaryDirectory.Create();
        Assert.True(parent.FullPath.TryGetCanonicalPath(out var canonicalPath));

        using var process = Process.Start(new ProcessStartInfo("mountvol", [Path.GetPathRoot(canonicalPath.Value)!, "/L"]) { RedirectStandardOutput = true, UseShellExecute = false })!;
        var volume = process.StandardOutput.ReadToEnd().Trim();
        process.WaitForExit();

        var root = FullPath.FromPath(volume + canonicalPath.Value.RawValue[3..]);
        using var dir = TemporaryDirectory.Create(root);
        dir.CreateTextFile("a/b.txt", "content");

        Assert.Equal(root, dir.FullPath.Parent);
        Assert.Equal("content", File.ReadAllText(dir.FullPath / "a/b.txt"));
        Assert.Throws<ArgumentException>(() => dir.GetFullPath("../x"));
        Assert.Throws<ArgumentException>(() => dir.GetFullPath("a/../../x"));
    }

    [Fact]
    public void CreateUnderAnExplicitRootDirectory()
    {
        using var parent = TemporaryDirectory.Create();
        var root = parent.GetFullPath("root");

        using var dir = TemporaryDirectory.Create(root);

        Assert.Equal(root, dir.FullPath.Parent);
        Assert.True(Directory.Exists(dir.FullPath));
    }

    [Fact]
    public void TemporaryFileDisposedDeletesFile()
    {
        FullPath path;
        using (var file = TemporaryFile.Create())
        {
            path = file.FullPath;
            File.WriteAllText(file.FullPath, "content");
            Assert.True(File.Exists(path));
        }

        Assert.False(File.Exists(path));
    }

    [Fact]
    public async Task TemporaryFileDisposeAsyncDeletesFile()
    {
        FullPath path;
        await using (var file = TemporaryFile.Create())
        {
            path = file.FullPath;
            await File.WriteAllTextAsync(file.FullPath, "content".AsMemory(), XunitCancellationToken);
            Assert.True(File.Exists(path));
        }

        Assert.False(File.Exists(path));
    }

    [Fact]
    public void TemporaryFileCreateWithFileName()
    {
        using var file = TemporaryFile.Create("custom.txt");
        var expectedRoot = FullPath.Combine(Path.GetTempPath(), "MezTF");
        Assert.Equal(expectedRoot, file.FullPath.Parent.Parent);
        Assert.True(File.Exists(file.FullPath));
    }

    [Fact]
    public void TemporaryFileCreateWithFileNameDeletesTheGeneratedDirectory()
    {
        FullPath path;
        using (var file = TemporaryFile.Create("custom.txt"))
        {
            path = file.FullPath;
            Assert.True(Directory.Exists(path.Parent));
        }

        Assert.False(File.Exists(path));
        Assert.False(Directory.Exists(path.Parent));
    }

    [Fact]
    public void TemporaryFileCreateWithRelativePathDeletesTheGeneratedDirectory()
    {
        FullPath path;
        using (var file = TemporaryFile.Create(Path.Combine("sub", "custom.txt")))
        {
            path = file.FullPath;
        }

        Assert.False(File.Exists(path));
        Assert.False(Directory.Exists(path.Parent));
        Assert.False(Directory.Exists(path.Parent.Parent));
    }

    [Fact]
    public void TemporaryFileCreateKeepsTheSharedRootDirectory()
    {
        FullPath path;
        using (var file = TemporaryFile.Create())
        {
            path = file.FullPath;
        }

        Assert.False(File.Exists(path));
        Assert.True(Directory.Exists(path.Parent));
    }

    [Fact]
    public void TemporaryDirectoryIsOnlyAccessibleByTheCurrentUser()
    {
        if (OperatingSystem.IsWindows())
            return; // Unix file modes only

        using var dir = TemporaryDirectory.Create();
        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute, File.GetUnixFileMode(dir.FullPath.Value));
        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute, File.GetUnixFileMode(dir.FullPath.Parent.Value));
    }

    [Fact]
    public void TemporaryFileIsOnlyAccessibleByTheCurrentUser()
    {
        if (OperatingSystem.IsWindows())
            return; // Unix file modes only

        using var file = TemporaryFile.Create();
        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(file.FullPath.Value));
    }

    [Fact]
    public void CreateTightensARootDirectoryAccessibleByOtherUsers()
    {
        if (OperatingSystem.IsWindows())
            return; // Unix file modes only

        using var parent = TemporaryDirectory.Create();
        var sharedRoot = parent.GetFullPath("shared");
        Directory.CreateDirectory(sharedRoot.Value, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute | UnixFileMode.OtherRead | UnixFileMode.OtherExecute);

        using var dir = TemporaryDirectory.Create(sharedRoot);

        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute, File.GetUnixFileMode(sharedRoot.Value));
    }

    [Fact]
    public void CreateReusesAnOwnerOnlyRootDirectory()
    {
        using var parent = TemporaryDirectory.Create();
        var root = parent.GetFullPath("root");

        using var first = TemporaryDirectory.Create(root);
        using var second = TemporaryDirectory.Create(root);

        Assert.NotEqual(first.FullPath, second.FullPath);
        Assert.Equal(root, first.FullPath.Parent);
        Assert.Equal(root, second.FullPath.Parent);
    }

    [Theory]
    [InlineData(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute)]
    [InlineData(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute | UnixFileMode.GroupRead | UnixFileMode.GroupExecute | UnixFileMode.OtherRead | UnixFileMode.OtherExecute)]
    public void CreateRejectsASymbolicLinkRootDirectory(UnixFileMode targetMode)
    {
        if (OperatingSystem.IsWindows())
            return; // Unix file modes only

        using var parent = TemporaryDirectory.Create();
        var target = parent.CreateDirectory("target");
        File.SetUnixFileMode(target.Value, targetMode);
        var root = parent.GetFullPath("root");
        Directory.CreateSymbolicLink(root, target);

        Assert.Throws<UnauthorizedAccessException>(() => TemporaryDirectory.Create(root));

        // The target of the link keeps its permissions, and nothing is created in it
        Assert.Equal(targetMode, File.GetUnixFileMode(target.Value));
        Assert.Empty(Directory.EnumerateFileSystemEntries(target));
    }

    [Fact]
    public void CreateRejectsADanglingSymbolicLinkRootDirectory()
    {
        if (OperatingSystem.IsWindows())
            return; // Unix file modes only

        using var parent = TemporaryDirectory.Create();
        var target = parent.GetFullPath("missing");
        var root = parent.GetFullPath("root");
        Directory.CreateSymbolicLink(root, target);

        Assert.Throws<UnauthorizedAccessException>(() => TemporaryDirectory.Create(root));
        Assert.False(Directory.Exists(target));
    }

    [Fact]
    public void CreateRejectsARootDirectoryThatIsAFile()
    {
        if (OperatingSystem.IsWindows())
            return; // The root directory is validated on Unix only

        using var parent = TemporaryDirectory.Create();
        var root = parent.CreateTextFile("root", "content");

        Assert.Throws<IOException>(() => TemporaryDirectory.Create(root));
        Assert.Equal("content", File.ReadAllText(root));
    }

    [Fact]
    public void CheckRootDirectory()
    {
        const UnixFileMode OwnerOnly = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
        const UnixFileMode Shared = OwnerOnly | UnixFileMode.GroupRead | UnixFileMode.GroupExecute | UnixFileMode.OtherRead | UnixFileMode.OtherExecute;

        Assert.Equal(RootDirectoryCheck.Missing, TemporaryPaths.CheckRootDirectory(status: null));
        Assert.Equal(RootDirectoryCheck.Valid, TemporaryPaths.CheckRootDirectory(new RootDirectoryStatus(RootDirectoryKind.Directory, OwnerOnly, IsOwnedByCurrentUser: true)));
        Assert.Equal(RootDirectoryCheck.AccessibleByOtherUsers, TemporaryPaths.CheckRootDirectory(new RootDirectoryStatus(RootDirectoryKind.Directory, Shared, IsOwnedByCurrentUser: true)));
        Assert.Equal(RootDirectoryCheck.AccessibleByOtherUsers, TemporaryPaths.CheckRootDirectory(new RootDirectoryStatus(RootDirectoryKind.Directory, OwnerOnly | UnixFileMode.OtherWrite | UnixFileMode.StickyBit, IsOwnedByCurrentUser: true)));

        // A directory of another user is rejected even when only its owner can access it
        Assert.Equal(RootDirectoryCheck.OwnedByAnotherUser, TemporaryPaths.CheckRootDirectory(new RootDirectoryStatus(RootDirectoryKind.Directory, OwnerOnly, IsOwnedByCurrentUser: false)));
        Assert.Equal(RootDirectoryCheck.OwnedByAnotherUser, TemporaryPaths.CheckRootDirectory(new RootDirectoryStatus(RootDirectoryKind.Directory, Shared, IsOwnedByCurrentUser: false)));

        // A symbolic link is rejected whoever owns it
        Assert.Equal(RootDirectoryCheck.SymbolicLink, TemporaryPaths.CheckRootDirectory(new RootDirectoryStatus(RootDirectoryKind.SymbolicLink, Shared, IsOwnedByCurrentUser: true)));
        Assert.Equal(RootDirectoryCheck.SymbolicLink, TemporaryPaths.CheckRootDirectory(new RootDirectoryStatus(RootDirectoryKind.SymbolicLink, Shared, IsOwnedByCurrentUser: false)));
        Assert.Equal(RootDirectoryCheck.NotADirectory, TemporaryPaths.CheckRootDirectory(new RootDirectoryStatus(RootDirectoryKind.Other, OwnerOnly, IsOwnedByCurrentUser: true)));

        // Without the owner (the C library does not give it), only changing the mode tells whether the current user owns it
        Assert.Equal(RootDirectoryCheck.Valid, TemporaryPaths.CheckRootDirectory(new RootDirectoryStatus(RootDirectoryKind.Directory, OwnerOnly, IsOwnedByCurrentUser: null)));
        Assert.Equal(RootDirectoryCheck.AccessibleByOtherUsers, TemporaryPaths.CheckRootDirectory(new RootDirectoryStatus(RootDirectoryKind.Directory, Shared, IsOwnedByCurrentUser: null)));
    }

    [Fact]
    public void GetStatusDoesNotFollowSymbolicLinks()
    {
        if (OperatingSystem.IsWindows())
            return; // Unix file modes only

        const UnixFileMode Mode = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute | UnixFileMode.GroupRead | UnixFileMode.OtherExecute;
        using var parent = TemporaryDirectory.Create();
        var directory = parent.CreateDirectory("directory");
        File.SetUnixFileMode(directory.Value, Mode);
        var file = parent.CreateTextFile("file.txt", "content");
        var link = parent.GetFullPath("link");
        Directory.CreateSymbolicLink(link, directory);
        var missing = parent.GetFullPath("missing");

        // The owner is unknown (null) when the C library has no statx and the .NET APIs are used instead
        var status = TemporaryPaths.GetStatus(directory);
        Assert.Equal(RootDirectoryKind.Directory, status?.Kind);
        Assert.Equal(Mode, status?.Mode);
        Assert.NotEqual(false, status?.IsOwnedByCurrentUser);
        if (OperatingSystem.IsMacOS())
        {
            Assert.Equal(true, status?.IsOwnedByCurrentUser);
        }
        Assert.Equal(RootDirectoryKind.SymbolicLink, TemporaryPaths.GetStatus(link)?.Kind);
        Assert.Equal(RootDirectoryKind.Other, TemporaryPaths.GetStatus(file)?.Kind);
        Assert.Null(TemporaryPaths.GetStatus(missing));

        // The .NET APIs give the same kinds and mode, but not the owner
        Assert.Equal(new RootDirectoryStatus(RootDirectoryKind.Directory, Mode, IsOwnedByCurrentUser: null), TemporaryPaths.GetManagedStatus(directory));
        Assert.Equal(RootDirectoryKind.SymbolicLink, TemporaryPaths.GetManagedStatus(link)?.Kind);
        Assert.Equal(RootDirectoryKind.Other, TemporaryPaths.GetManagedStatus(file)?.Kind);
        Assert.Null(TemporaryPaths.GetManagedStatus(missing));
    }

    [Fact]
    public void UsingADisposedTemporaryDirectoryThrows()
    {
        var dir = TemporaryDirectory.Create();
        dir.Dispose();

        Assert.Throws<ObjectDisposedException>(() => dir.GetFullPath("a.txt"));
        Assert.Throws<ObjectDisposedException>(() => dir.CreateTextFile("a.txt", "content"));
        Assert.Throws<ObjectDisposedException>(() => dir.CreateEmptyFile("a.txt"));
        Assert.Throws<ObjectDisposedException>(() => dir.CreateDirectory("sub"));
        Assert.Throws<ObjectDisposedException>(() => dir / "a.txt");
        Assert.False(Directory.Exists(dir.FullPath));
    }

    [Fact]
    public void DisposingATemporaryDirectoryTwiceKeepsARecreatedDirectory()
    {
        var dir = TemporaryDirectory.Create();
        var path = dir.FullPath;
        dir.Dispose();

        Directory.CreateDirectory(path.Value);
        try
        {
            File.WriteAllText(path / "unrelated.txt", "content");
            dir.Dispose();

            Assert.True(File.Exists(path / "unrelated.txt"));
        }
        finally
        {
            Directory.Delete(path.Value, recursive: true);
        }
    }

    [Fact]
    public void DisposingATemporaryFileTwiceKeepsARecreatedFile()
    {
        var file = TemporaryFile.Create();
        var path = file.FullPath;
        file.Dispose();

        File.WriteAllText(path.Value, "content");
        try
        {
            file.Dispose();
            Assert.True(File.Exists(path));
        }
        finally
        {
            File.Delete(path.Value);
        }
    }

    [Fact]
    public void TemporaryFileCreateWithFullPath()
    {
        var fullPath = FullPath.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N") + ".tmp");
        using var file = TemporaryFile.Create(fullPath);
        Assert.Equal(fullPath, file.FullPath);
        Assert.True(File.Exists(fullPath));
    }

    [Fact]
    public void DocumentationExample_GettingStarted()
    {
        #region TemporaryDirectory_GettingStarted
        FullPath directoryPath;
        using (var directory = TemporaryDirectory.Create())
        {
            directoryPath = directory.FullPath;

            // Create files and folders inside the directory
            var input = directory.CreateTextFile("input/data.csv", "id,name");
            var output = directory / "output" / "result.txt";
            output.CreateParentDirectory();
            File.Copy(input, output);

            Assert.Equal("id,name", File.ReadAllText(output));
        }

        // Disposing the instance deletes the directory and everything it contains
        Assert.False(Directory.Exists(directoryPath));
        #endregion
    }

    [Fact]
    public void DocumentationExample_Files()
    {
        #region TemporaryDirectory_Files
        using var directory = TemporaryDirectory.Create();

        // The parent folders are created when needed
        FullPath settings = directory.CreateTextFile("config/settings.json", "{}");
        FullPath empty = directory.CreateEmptyFile("logs/app.log");
        FullPath cache = directory.CreateDirectory("cache/images");

        Assert.Equal(directory.FullPath / "config" / "settings.json", settings);
        Assert.Equal(0, new FileInfo(empty).Length);
        Assert.True(Directory.Exists(cache));

        // GetFullPath and the / operator only compute a path: nothing is created
        FullPath report = directory.GetFullPath("reports/today.txt");
        Assert.Equal(directory / "reports" / "today.txt", report);
        Assert.False(File.Exists(report));
        #endregion
    }

    [Fact]
    public async Task DocumentationExample_FilesAsync()
    {
        #region TemporaryDirectory_FilesAsync
        await using var directory = TemporaryDirectory.Create();

        var path = await directory.CreateTextFileAsync("data/notes.txt", "Hello");

        Assert.Equal("Hello", await File.ReadAllTextAsync(path));
        #endregion
    }

    [Fact]
    public void DocumentationExample_StayInside()
    {
        #region TemporaryDirectory_StayInside
        using var directory = TemporaryDirectory.Create();

        // A path that resolves outside the directory is rejected
        Assert.Throws<ArgumentException>(() => directory.GetFullPath("../outside.txt"));
        Assert.Throws<ArgumentException>(() => directory.CreateTextFile("data/../../outside.txt", "content"));

        // So is a rooted path
        var rootedPath = Path.Combine(Path.GetTempPath(), "outside.txt");
        Assert.Throws<ArgumentException>(() => directory / rootedPath);
        #endregion
    }

    [Fact]
    public void DocumentationExample_Conversions()
    {
        #region TemporaryDirectory_Conversions
        using var directory = TemporaryDirectory.Create();
        directory.CreateEmptyFile("a.txt");
        directory.CreateEmptyFile("b.txt");

        // A TemporaryDirectory converts implicitly to string, FullPath and DirectoryInfo
        string[] files = Directory.GetFiles(directory);
        FullPath path = directory;
        DirectoryInfo info = directory;

        Assert.HasCount(2, files);
        Assert.Equal(directory.FullPath, path);
        Assert.Equal(directory.FullPath.Value, info.FullName);
        #endregion
    }

    [Fact]
    public void DocumentationExample_RootDirectory()
    {
        #region TemporaryDirectory_RootDirectory
        // Create the directory in a folder of your choice instead of the shared one
        FullPath root = FullPath.GetTempPath() / "MyApp.Tests";
        using var directory = TemporaryDirectory.Create(root);

        Assert.Equal(root, directory.FullPath.Parent);
        #endregion
    }

    [Fact]
    public void DocumentationExample_TemporaryFileLifetime()
    {
        #region TemporaryFile_Lifetime
        FullPath filePath;
        using (var file = TemporaryFile.Create("report.csv"))
        {
            filePath = file.FullPath;

            // The file exists and is empty; a unique folder holds it, so the name can be chosen freely
            Assert.Equal("report.csv", file.FullPath.Name);
            Assert.Equal(0, new FileInfo(file).Length);

            File.WriteAllText(file, "id,name");
        }

        // Disposing the instance deletes the file and the folder created for it
        Assert.False(File.Exists(filePath));
        Assert.False(Directory.Exists(filePath.Parent));
        #endregion
    }

    [Fact]
    public void DocumentationExample_TemporaryFileAtPath()
    {
        #region TemporaryFile_AtPath
        // Create the file at a path of your choice. The file must not exist yet.
        FullPath path = FullPath.GetTempPath() / $"output-{Guid.NewGuid():N}.json";
        using (var file = TemporaryFile.Create(path))
        {
            Assert.True(File.Exists(path));
            Assert.Throws<IOException>(() => TemporaryFile.Create(path));
        }

        Assert.False(File.Exists(path));
        #endregion
    }
}
