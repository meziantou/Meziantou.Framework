#pragma warning disable CS0618 // Type or member is obsolete
using System.Diagnostics;
using System.Runtime.Versioning;
using Meziantou.Xunit;

namespace Meziantou.Framework.Tests;

public class IOUtilitiesTests
{
    [Theory]
    [InlineData("sample.txt", "sample.txt")]
    [InlineData("sample/.txt", "sample_x47_.txt")]
    [InlineData("COM1", "_COM1_")]
    // A device name is reserved with any extension
    [InlineData("con.txt", "_con.txt_")]
    [InlineData("NUL.log.bak", "_NUL.log.bak_")]
    [InlineData("console.txt", "console.txt")]
    // Windows strips trailing periods and spaces
    [InlineData("report.", "report_x46_")]
    [InlineData("report ", "report_x32_")]
    [InlineData("report.. ", "report_x46__x46__x32_")]
    [InlineData("...", "_..._")]
    public void ToValidFileName(string fileName, string expectedResult)
    {
        var result = IOUtilities.ToValidFileName(fileName);
        Assert.Equal(expectedResult, result);
    }

    [Theory]
    [InlineData("a\0b", "a_x0_b")]
    [InlineData("a/b/c", "a_x47_b_x47_c")]
    [InlineData("/.", "_x47__x46_")]
    public void ToValidFileName_InvalidCharacters(string fileName, string expectedResult)
    {
        Assert.Equal(expectedResult, IOUtilities.ToValidFileName(fileName));
    }

    [Fact]
    public void ToValidFileName_ValidName_ReturnsSameInstance()
    {
        var fileName = new string(['s', 'a', 'm', 'p', 'l', 'e']);

        Assert.Same(fileName, IOUtilities.ToValidFileName(fileName));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void CopyDirectory_DirectorySymbolicLinkToAncestor_CopiesTheLink(bool useDirectoryInfo)
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            var source = root.CreateSubdirectory("source");
            File.WriteAllText(Path.Combine(source.FullName, "file.txt"), "content");
            Directory.CreateSymbolicLink(Path.Combine(source.FullName, "loop"), source.FullName);
            var destination = Path.Combine(root.FullName, "destination");

            if (useDirectoryInfo)
            {
                IOUtilities.CopyDirectory(source, new DirectoryInfo(destination));
            }
            else
            {
                IOUtilities.CopyDirectory(source.FullName, destination);
            }

            Assert.Equal("content", File.ReadAllText(Path.Combine(destination, "file.txt")));
            Assert.Equal(source.FullName, new DirectoryInfo(Path.Combine(destination, "loop")).LinkTarget);
        }
        finally
        {
            IOUtilities.Delete(root);
        }
    }

    [Fact]
    public void Delete_ReadOnlyDirectory_DeletesTheTree()
    {
        if (OperatingSystem.IsWindows())
            return;

        var root = CreateTreeWithReadOnlyDirectory();

        IOUtilities.Delete(root);

        Assert.False(Directory.Exists(root.FullName));
    }

    [Fact]
    public async Task DeleteAsync_ReadOnlyDirectory_DeletesTheTree()
    {
        if (OperatingSystem.IsWindows())
            return;

        var root = CreateTreeWithReadOnlyDirectory();

        await IOUtilities.DeleteAsync(root, XunitCancellationToken);

        Assert.False(Directory.Exists(root.FullName));
    }

    // Deleting an entry requires write permission on its parent directory on Unix, e.g. the Go module cache
    [UnsupportedOSPlatform("windows")]
    private static DirectoryInfo CreateTreeWithReadOnlyDirectory()
    {
        var root = Directory.CreateTempSubdirectory();
        var readOnly = root.CreateSubdirectory("ro");
        var nested = readOnly.CreateSubdirectory("nested");
        File.WriteAllText(Path.Combine(readOnly.FullName, "f.txt"), "content");
        File.WriteAllText(Path.Combine(nested.FullName, "g.txt"), "content");
        File.SetUnixFileMode(nested.FullName, UnixFileMode.UserRead | UnixFileMode.UserExecute);
        File.SetUnixFileMode(readOnly.FullName, UnixFileMode.UserRead | UnixFileMode.UserExecute);
        return root;
    }

    [Fact]
    public void DeleteIgnoresADirectoryRemovedAfterTheExistsCheck()
    {
        var directoryInfo = CreateDirectoryRemovedAfterTheExistsCheck();

        IOUtilities.Delete(directoryInfo);
    }

    [Fact]
    public async Task DeleteAsyncIgnoresADirectoryRemovedAfterTheExistsCheck()
    {
        var directoryInfo = CreateDirectoryRemovedAfterTheExistsCheck();

        await IOUtilities.DeleteAsync(directoryInfo, XunitCancellationToken);
    }

    [Fact]
    public void DeleteDoesNotFollowADirectorySymbolicLink()
    {
        var (link, target, targetFile) = CreateDirectorySymbolicLink();

        IOUtilities.Delete(new DirectoryInfo(link));

        Assert.False(Directory.Exists(link));
        Assert.True(Directory.Exists(target));
        Assert.True(File.Exists(targetFile));
        Directory.Delete(target, recursive: true);
    }

    [Fact]
    public async Task DeleteAsyncDoesNotFollowADirectorySymbolicLink()
    {
        var (link, target, targetFile) = CreateDirectorySymbolicLink();

        await IOUtilities.DeleteAsync(new DirectoryInfo(link), XunitCancellationToken);

        Assert.False(Directory.Exists(link));
        Assert.True(Directory.Exists(target));
        Assert.True(File.Exists(targetFile));
        Directory.Delete(target, recursive: true);
    }

    private static (string Link, string Target, string TargetFile) CreateDirectorySymbolicLink()
    {
        var root = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        var target = Path.Combine(root, "target");
        Directory.CreateDirectory(target);

        var targetFile = Path.Combine(target, "content.txt");
        File.WriteAllText(targetFile, "content");

        var link = Path.Combine(root, "link");
        Directory.CreateSymbolicLink(link, target);

        return (link, target, targetFile);
    }

    [Fact]
    public void DeleteDoesNotChangeThePermissionsOfSymbolicLinkTargets()
    {
        if (OperatingSystem.IsWindows())
            return;

        var (root, outside, file, directory) = CreateTreeWithLinksToReadOnlyTargets();
        try
        {
            IOUtilities.Delete(root);

            Assert.False(Directory.Exists(root.FullName));
            AssertReadOnlyTargetsAreUnchanged(file, directory);
        }
        finally
        {
            DeleteReadOnlyTargets(outside, directory);
        }
    }

    [Fact]
    public async Task DeleteAsyncDoesNotChangeThePermissionsOfSymbolicLinkTargets()
    {
        if (OperatingSystem.IsWindows())
            return;

        var (root, outside, file, directory) = CreateTreeWithLinksToReadOnlyTargets();
        try
        {
            await IOUtilities.DeleteAsync(root, XunitCancellationToken);

            Assert.False(Directory.Exists(root.FullName));
            AssertReadOnlyTargetsAreUnchanged(file, directory);
        }
        finally
        {
            DeleteReadOnlyTargets(outside, directory);
        }
    }

    [Fact]
    public async Task DeleteASymbolicLinkDoesNotChangeThePermissionsOfItsTarget()
    {
        if (OperatingSystem.IsWindows())
            return;

        var (root, outside, file, directory) = CreateTreeWithLinksToReadOnlyTargets();
        try
        {
            IOUtilities.Delete(new FileInfo(Path.Combine(root.FullName, "file-link")));
            IOUtilities.Delete(Path.Combine(root.FullName, "directory-link"));
            await IOUtilities.DeleteAsync(new FileInfo(Path.Combine(root.FullName, "nested", "file-link")), XunitCancellationToken);
            await IOUtilities.DeleteAsync(Path.Combine(root.FullName, "nested", "directory-link"), XunitCancellationToken);

            Assert.Equal([Path.Combine(root.FullName, "nested")], Directory.GetFileSystemEntries(root.FullName, "*", SearchOption.AllDirectories));
            AssertReadOnlyTargetsAreUnchanged(file, directory);
        }
        finally
        {
            root.Delete(recursive: true);
            DeleteReadOnlyTargets(outside, directory);
        }
    }

    // Setting FileSystemInfo.Attributes on Unix changes the mode of the target of a symbolic link, not of the link
    [UnsupportedOSPlatform("windows")]
    private static (DirectoryInfo Root, DirectoryInfo Outside, string File, string Directory) CreateTreeWithLinksToReadOnlyTargets()
    {
        var outside = Directory.CreateTempSubdirectory();
        var file = Path.Combine(outside.FullName, "read-only.txt");
        File.WriteAllText(file, "content");
        File.SetUnixFileMode(file, UnixFileMode.UserRead);
        var directory = Path.Combine(outside.FullName, "read-only");
        Directory.CreateDirectory(directory);
        File.SetUnixFileMode(directory, UnixFileMode.UserRead | UnixFileMode.UserExecute);

        var root = Directory.CreateTempSubdirectory();
        var nested = root.CreateSubdirectory("nested");
        foreach (var parent in new[] { root.FullName, nested.FullName })
        {
            File.CreateSymbolicLink(Path.Combine(parent, "file-link"), file);
            Directory.CreateSymbolicLink(Path.Combine(parent, "directory-link"), directory);
        }

        return (root, outside, file, directory);
    }

    [UnsupportedOSPlatform("windows")]
    private static void AssertReadOnlyTargetsAreUnchanged(string file, string directory)
    {
        Assert.True(File.Exists(file));
        Assert.True(Directory.Exists(directory));
        Assert.Equal(UnixFileMode.UserRead, File.GetUnixFileMode(file));
        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserExecute, File.GetUnixFileMode(directory));
    }

    [UnsupportedOSPlatform("windows")]
    private static void DeleteReadOnlyTargets(DirectoryInfo outside, string directory)
    {
        File.SetUnixFileMode(directory, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        outside.Delete(recursive: true);
    }

    // FileSystemInfo.Exists is cached, so this reproduces the window between the Exists check
    // and the enumeration of the directory content, without depending on timing.
    private static DirectoryInfo CreateDirectoryRemovedAfterTheExistsCheck()
    {
        var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);

        var directoryInfo = new DirectoryInfo(path);
        Assert.True(directoryInfo.Exists);
        Directory.Delete(path);

        return directoryInfo;
    }

    [Fact]
    public void DeleteThrowsWhenTheFailureNeverClears()
    {
        // Producing this on Windows needs mandatory locking; on Unix an unwritable parent directory does it
        if (OperatingSystem.IsWindows())
            return;

        var root = Directory.CreateTempSubdirectory();
        var locked = root.CreateSubdirectory("locked");
        var probe = Path.Combine(locked.FullName, "probe.txt");
        var target = Path.Combine(locked.FullName, "target.txt");
        File.WriteAllText(probe, "probe");
        File.WriteAllText(target, "target");

        try
        {
            File.SetUnixFileMode(locked.FullName, UnixFileMode.UserRead | UnixFileMode.UserExecute);

            // Skip when the permission is not enforced for the current user, e.g. root
            try
            {
                File.Delete(probe);
                return;
            }
            catch (UnauthorizedAccessException)
            {
            }

            Assert.Throws<UnauthorizedAccessException>(() => IOUtilities.Delete(target));
        }
        finally
        {
            File.SetUnixFileMode(locked.FullName, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            root.Delete(recursive: true);
        }
    }

    [Fact]
    public void Documentation_ToValidFileName()
    {
        #region IOUtilities_ToValidFileName
        // Invalid characters are replaced by their code: '/' is 47
        Assert.Equal("Q1_x47_Q2 report.txt", IOUtilities.ToValidFileName("Q1/Q2 report.txt"));

        // Windows reserved device names are wrapped, even with an extension
        Assert.Equal("_con.txt_", IOUtilities.ToValidFileName("con.txt"));

        // Trailing periods and spaces, which Windows removes, are replaced too
        Assert.Equal("draft_x46_", IOUtilities.ToValidFileName("draft."));
        #endregion
    }

    [Fact]
    public void Documentation_CopyAndDelete()
    {
        #region IOUtilities_CopyAndDelete
        var source = Directory.CreateTempSubdirectory();
        var destination = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        var file = Path.Combine(source.FullName, "sub", "data.txt");

        // Create the folder of a file
        IOUtilities.PathCreateDirectory(file);
        File.WriteAllText(file, "content");
        File.SetAttributes(file, FileAttributes.ReadOnly);

        // Copy a folder and its subfolders
        IOUtilities.CopyDirectory(source.FullName, destination);
        Assert.True(File.Exists(Path.Combine(destination, "sub", "data.txt")));

        // Delete a folder recursively, read-only files included
        IOUtilities.Delete(source);
        IOUtilities.Delete(destination);
        Assert.False(Directory.Exists(source.FullName));
        Assert.False(Directory.Exists(destination));
        #endregion
    }

    [Theory]
    [InlineData("con./../../evil", "_con._x47_.._x47_.._x47_evil_")]
    [InlineData("nul.txt/..", "_nul.txt_x47_.._")]
    [InlineData("COM1.\0", "_COM1._x0__")]
    public void ToValidFileName_ReservedNameWithInvalidCharacters(string fileName, string expectedResult)
    {
        var result = IOUtilities.ToValidFileName(fileName);

        Assert.Equal(expectedResult, result);
        Assert.Equal(-1, result.AsSpan().IndexOfAny(Path.GetInvalidFileNameChars()));
    }

    [Theory]
    [InlineData("")]
    [InlineData("sub")]
    [InlineData("sub/deeper")]
    [InlineData("new/folder")]
    public void CopyDirectory_ToItselfOrToASubfolder_ThrowsBeforeCreatingAnything(string relativePath)
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            root.CreateSubdirectory("sub").CreateSubdirectory("deeper");
            File.WriteAllText(Path.Combine(root.FullName, "file.txt"), "content");
            var before = GetEntries(root);

            Assert.Throws<IOException>(() => IOUtilities.CopyDirectory(root.FullName, Path.Combine(root.FullName, relativePath)));
            Assert.Throws<IOException>(() => IOUtilities.CopyDirectory(root.FullName + Path.DirectorySeparatorChar, Path.Combine(root.FullName, "sub", "..", relativePath)));

            Assert.Equal(before, GetEntries(root));
        }
        finally
        {
            IOUtilities.Delete(root);
        }
    }

    [Fact]
    public void CopyDirectory_ToASubfolderThroughALink_Throws()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            var source = root.CreateSubdirectory("source");
            source.CreateSubdirectory("sub");
            var link = Path.Combine(root.FullName, "link");
            Directory.CreateSymbolicLink(link, source.FullName);
            var before = GetEntries(source);

            Assert.Throws<IOException>(() => IOUtilities.CopyDirectory(source.FullName, Path.Combine(link, "sub", "new")));
            Assert.Throws<IOException>(() => IOUtilities.CopyDirectory(link, Path.Combine(source.FullName, "new")));

            Assert.Equal(before, GetEntries(source));
        }
        finally
        {
            IOUtilities.Delete(root);
        }
    }

    [Fact]
    public void CopyDirectory_ToASubfolderWithAnotherCase()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            var source = root.CreateSubdirectory("source");
            File.WriteAllText(Path.Combine(source.FullName, "file.txt"), "content");
            var destination = Path.Combine(root.FullName, "SOURCE", "copy");

            if (Directory.Exists(Path.Combine(root.FullName, "SOURCE")))
            {
                Assert.Throws<IOException>(() => IOUtilities.CopyDirectory(source.FullName, destination));
                Assert.Equal(["file.txt"], GetEntries(source));
            }
            else
            {
                IOUtilities.CopyDirectory(source.FullName, destination);
                Assert.Equal("content", File.ReadAllText(Path.Combine(destination, "file.txt")));
            }
        }
        finally
        {
            IOUtilities.Delete(root);
        }
    }

    [Fact]
    public void CopyDirectory_ToASiblingWhoseNameStartsWithTheNameOfTheSource()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            var source = root.CreateSubdirectory("a");
            source.CreateSubdirectory("nested");
            File.WriteAllText(Path.Combine(source.FullName, "nested", "file.txt"), "content");

            IOUtilities.CopyDirectory(source.FullName, Path.Combine(root.FullName, "ab"));

            Assert.Equal("content", File.ReadAllText(Path.Combine(root.FullName, "ab", "nested", "file.txt")));
        }
        finally
        {
            IOUtilities.Delete(root);
        }
    }

    [Fact]
    public void CopyDirectory_FileLinks_AreCopiedAsLinks()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            var outside = Path.Combine(root.FullName, "outside.txt");
            File.WriteAllText(outside, "outside");
            var source = root.CreateSubdirectory("source");
            File.CreateSymbolicLink(Path.Combine(source.FullName, "a-broken"), "missing.txt");
            File.CreateSymbolicLink(Path.Combine(source.FullName, "link"), outside);
            Directory.CreateSymbolicLink(Path.Combine(source.FullName, "z-broken-directory"), "missing");
            File.WriteAllText(Path.Combine(source.FullName, "file.txt"), "content");
            var destination = Path.Combine(root.FullName, "destination");

            IOUtilities.CopyDirectory(source.FullName, destination);

            Assert.Equal("missing.txt", new FileInfo(Path.Combine(destination, "a-broken")).LinkTarget);
            Assert.Equal(outside, new FileInfo(Path.Combine(destination, "link")).LinkTarget);
            Assert.Equal("missing", new DirectoryInfo(Path.Combine(destination, "z-broken-directory")).LinkTarget);
            Assert.Null(new FileInfo(Path.Combine(destination, "file.txt")).LinkTarget);
            Assert.Equal("content", File.ReadAllText(Path.Combine(destination, "file.txt")));
        }
        finally
        {
            IOUtilities.Delete(root);
        }
    }

    [Fact]
    public async Task CopyDirectory_Junction_IsCopiedAsALink()
    {
        if (!OperatingSystem.IsWindows())
            return;

        var root = Directory.CreateTempSubdirectory();
        try
        {
            var target = root.CreateSubdirectory("target");
            File.WriteAllText(Path.Combine(target.FullName, "file.txt"), "content");
            var source = root.CreateSubdirectory("source");
            var junction = Path.Combine(source.FullName, "junction");
            using (var process = Process.Start(new ProcessStartInfo("cmd.exe", ["/c", "mklink", "/J", junction, target.FullName]) { CreateNoWindow = true })!)
            {
                await process.WaitForExitAsync(XunitCancellationToken);
                Assert.Equal(0, process.ExitCode);
            }

            var destination = Path.Combine(root.FullName, "destination");
            IOUtilities.CopyDirectory(source.FullName, destination);

            Assert.Equal(target.FullName, new DirectoryInfo(Path.Combine(destination, "junction")).LinkTarget);
            Assert.Equal("content", File.ReadAllText(Path.Combine(destination, "junction", "file.txt")));
        }
        finally
        {
            IOUtilities.Delete(root);
        }
    }

    [Fact]
    public void CopyDirectory_PreservesTheModesOfTheNewDirectories()
    {
        if (OperatingSystem.IsWindows())
            return;

        const UnixFileMode PrivateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
        const UnixFileMode ReadOnlyMode = UnixFileMode.UserRead | UnixFileMode.UserExecute | UnixFileMode.GroupRead | UnixFileMode.GroupExecute | UnixFileMode.OtherRead | UnixFileMode.OtherExecute;

        var root = Directory.CreateTempSubdirectory();
        try
        {
            var source = root.CreateSubdirectory("source");
            var readOnly = source.CreateSubdirectory("readonly");
            var nested = readOnly.CreateSubdirectory("nested");
            File.WriteAllText(Path.Combine(nested.FullName, "file.txt"), "content");
            File.SetUnixFileMode(nested.FullName, ReadOnlyMode);
            File.SetUnixFileMode(readOnly.FullName, ReadOnlyMode);
            File.SetUnixFileMode(source.FullName, PrivateMode);
            var destination = Path.Combine(root.FullName, "destination");

            IOUtilities.CopyDirectory(source.FullName, destination);

            Assert.Equal("content", File.ReadAllText(Path.Combine(destination, "readonly", "nested", "file.txt")));
            Assert.Equal(PrivateMode, File.GetUnixFileMode(destination));
            foreach (var path in new[] { "readonly", "readonly/nested" })
            {
                // The umask can remove other permissions
                var mode = File.GetUnixFileMode(Path.Combine(destination, path));
                Assert.Equal(UnixFileMode.None, mode & ~ReadOnlyMode);
                Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserExecute, mode & PrivateMode);
            }
        }
        finally
        {
            IOUtilities.Delete(root);
        }
    }

    [Fact]
    public void CopyDirectory_KeepsTheModeOfAnExistingDirectory()
    {
        if (OperatingSystem.IsWindows())
            return;

        const UnixFileMode Mode = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute | UnixFileMode.GroupRead;
        var root = Directory.CreateTempSubdirectory();
        try
        {
            var source = root.CreateSubdirectory("source");
            var destination = root.CreateSubdirectory("destination");
            File.SetUnixFileMode(destination.FullName, Mode);

            IOUtilities.CopyDirectory(source.FullName, destination.FullName);

            Assert.Equal(Mode, File.GetUnixFileMode(destination.FullName));
        }
        finally
        {
            IOUtilities.Delete(root);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Delete_ReadOnlyHardLink_DoesNotChangeTheModeOfTheFile(bool useAsync)
    {
        if (OperatingSystem.IsWindows())
            return;

        const UnixFileMode Mode = UnixFileMode.UserRead | UnixFileMode.GroupRead;
        var root = Directory.CreateTempSubdirectory();
        try
        {
            var file = Path.Combine(root.FullName, "file.txt");
            var folder = root.CreateSubdirectory("folder");
            File.WriteAllText(file, "content");
            using (var process = Process.Start("ln", [file, Path.Combine(folder.FullName, "hardlink.txt")]))
            {
                await process.WaitForExitAsync(XunitCancellationToken);
                Assert.Equal(0, process.ExitCode);
            }

            File.SetUnixFileMode(file, Mode);

            if (useAsync)
            {
                await IOUtilities.DeleteAsync(folder, XunitCancellationToken);
            }
            else
            {
                IOUtilities.Delete(folder);
            }

            Assert.False(Directory.Exists(folder.FullName));
            Assert.Equal(Mode, File.GetUnixFileMode(file));
        }
        finally
        {
            IOUtilities.Delete(root);
        }
    }

    // Windows opens the NUL device instead of a file named NUL, and removes the dots and the spaces at the end of the names
    [Theory]
    [RunIf(TestOperatingSystems.Windows)]
    [InlineData("NUL", false)]
    [InlineData("NUL", true)]
    [InlineData(@"dir.\file.txt", false)]
    [InlineData(@"dir.\file.txt", true)]
    [InlineData(@"dir.\sub.\NUL", false)]
    [InlineData(@"dir.\sub.\NUL", true)]
    public async Task Delete_NamesChangedByWindows_DeletesTheTree(string relativePath, bool useAsync)
    {
        var root = Directory.CreateTempSubdirectory();
        var extendedRoot = @"\\?\" + root.FullName;
        try
        {
            var folder = Path.Combine(extendedRoot, "folder");
            var file = Path.Combine(folder, relativePath);
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.WriteAllText(file, "content");
            File.SetAttributes(file, FileAttributes.ReadOnly);

            await Delete(new DirectoryInfo(Path.Combine(root.FullName, "folder")), useAsync);

            Assert.False(Directory.Exists(folder));
        }
        finally
        {
            DeleteExtendedDirectory(extendedRoot);
        }
    }

    [Theory]
    [RunIf(TestOperatingSystems.Windows)]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Delete_FolderEndingWithADot_KeepsTheFolderWithoutTheDot(bool useAsync)
    {
        var root = Directory.CreateTempSubdirectory();
        var extendedRoot = @"\\?\" + root.FullName;
        try
        {
            foreach (var name in new[] { "dir", "dir." })
            {
                Directory.CreateDirectory(Path.Combine(extendedRoot, name));
                File.WriteAllText(Path.Combine(extendedRoot, name, "file.txt"), "content");
            }

            // The enumeration returns the exact name of the folder
            var directory = root.GetDirectories().Single(directory => directory.Name is "dir.");
            await Delete(directory, useAsync);

            Assert.False(directory.Exists);
            Assert.False(Directory.Exists(Path.Combine(extendedRoot, "dir.")));
            Assert.Equal("content", File.ReadAllText(Path.Combine(extendedRoot, "dir", "file.txt")));
        }
        finally
        {
            DeleteExtendedDirectory(extendedRoot);
        }
    }

    [Theory]
    [RunIf(TestOperatingSystems.Windows)]
    [InlineData("a.", "a", false)]
    [InlineData("a.", "a", true)]
    [InlineData("a ", "a", false)]
    [InlineData("a ", "a", true)]
    [InlineData(@"dir.\a", @"dir\a", false)]
    [InlineData(@"dir.\a", @"dir\a", true)]
    [InlineData(@"dir\...", @"dir\a", false)]
    [InlineData(@"dir\...", @"dir\a", true)]
    [InlineData("dir/./sub/../a.", @"dir\a", false)]
    [InlineData("dir/./sub/../a.", @"dir\a", true)]
    public async Task Delete_PathChangedByWindows_DeletesOnlyTheExactPath(string relativePath, string otherRelativePath, bool useAsync)
    {
        var root = Directory.CreateTempSubdirectory();
        var extendedRoot = @"\\?\" + root.FullName;
        try
        {
            var otherFile = Path.Combine(extendedRoot, otherRelativePath);
            Directory.CreateDirectory(Path.GetDirectoryName(otherFile)!);
            File.WriteAllText(otherFile, "content");

            // The exact path does not exist, so nothing is deleted
            var path = Path.Combine(root.FullName, relativePath);
            await Delete(path, useAsync);
            Assert.True(File.Exists(otherFile));

            // Only an extended path resolved against a base path keeps the exact names
            var file = Path.GetFullPath(relativePath, extendedRoot);
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.WriteAllText(file, "content");

            await Delete(path, useAsync);
            Assert.False(File.Exists(file));
            Assert.True(File.Exists(otherFile));
        }
        finally
        {
            DeleteExtendedDirectory(extendedRoot);
        }
    }

    [Theory]
    [RunIf(TestOperatingSystems.Windows)]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Delete_PathsRelativeToTheCurrentDirectoryOrToItsRoot(bool useAsync)
    {
        var name = Guid.NewGuid().ToString("N") + ".";
        var currentDirectory = Environment.CurrentDirectory;
        var file = @"\\?\" + Path.Combine(currentDirectory, name);
        var root = Path.GetPathRoot(currentDirectory)!;
        foreach (var path in new[] { name, root.TrimEnd('\\') + name, @"\" + Path.GetRelativePath(root, currentDirectory) + @"\" + name })
        {
            File.WriteAllText(file, "content");
            try
            {
                await Delete(path, useAsync);
                Assert.False(File.Exists(file));
            }
            finally
            {
                File.Delete(file);
            }
        }
    }

    [Theory]
    [RunIf(TestOperatingSystems.Windows)]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Delete_LinksWithNamesChangedByWindows_AreNotFollowed(bool useAsync)
    {
        var root = Directory.CreateTempSubdirectory();
        var extendedRoot = @"\\?\" + root.FullName;
        try
        {
            var target = root.CreateSubdirectory("target");
            var targetFile = Path.Combine(target.FullName, "file.txt");
            File.WriteAllText(targetFile, "content");
            var folder = root.CreateSubdirectory("folder");
            var subfolder = Path.Combine(extendedRoot, "folder", "dir.");
            Directory.CreateDirectory(subfolder);
            File.CreateSymbolicLink(Path.Combine(subfolder, "NUL"), targetFile);
            Directory.CreateSymbolicLink(Path.Combine(subfolder, "link."), target.FullName);

            var junction = Path.Combine(root.FullName, "junction");
            using (var process = Process.Start(new ProcessStartInfo("cmd.exe", ["/c", "mklink", "/J", junction, target.FullName]) { CreateNoWindow = true })!)
            {
                await process.WaitForExitAsync(XunitCancellationToken);
                Assert.Equal(0, process.ExitCode);
            }

            Directory.Move(Path.Combine(extendedRoot, "junction"), Path.Combine(subfolder, "junction."));

            await Delete(folder, useAsync);

            Assert.False(Directory.Exists(folder.FullName));
            Assert.Equal("content", File.ReadAllText(targetFile));
        }
        finally
        {
            DeleteExtendedDirectory(extendedRoot);
        }
    }

    private static async Task Delete(FileSystemInfo fileSystemInfo, bool useAsync)
    {
        if (useAsync)
        {
            await IOUtilities.DeleteAsync(fileSystemInfo, XunitCancellationToken);
        }
        else
        {
            IOUtilities.Delete(fileSystemInfo);
        }
    }

    private static async Task Delete(string path, bool useAsync)
    {
        if (useAsync)
        {
            await IOUtilities.DeleteAsync(path, XunitCancellationToken);
        }
        else
        {
            IOUtilities.Delete(path);
        }
    }

    // Does not use the tested code, so that a failing test does not leave files behind
    private static void DeleteExtendedDirectory(string extendedPath)
    {
        foreach (var file in new DirectoryInfo(extendedPath).EnumerateFiles("*", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint }))
        {
            file.Attributes = FileAttributes.Normal;
        }

        Directory.Delete(extendedPath, recursive: true);
    }

    private static string[] GetEntries(DirectoryInfo directory)
    {
        return directory.EnumerateFileSystemInfos("*", SearchOption.AllDirectories)
            .Select(entry => Path.GetRelativePath(directory.FullName, entry.FullName))
            .Order(StringComparer.Ordinal)
            .ToArray();
    }
}
