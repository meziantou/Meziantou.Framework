using System.Text;
using Meziantou.Framework.Fuzzing;
using Meziantou.Framework.WasmEngine.Wasi.Components;

namespace Meziantou.Framework.WasmEngine.Wasi.Fuzz;

/// <summary>
/// The targets of WASI 0.2 and 0.3: the operations of the descriptors of <c>wasi:filesystem</c>, called with the
/// arguments of the input on a file system of the input, return a value or fail with an error that the interfaces convert
/// to an <c>error-code</c>: they never throw another exception, never give the file system a path that is not canonical,
/// never change the files outside of the preopened directory, and read no more bytes than asked.
/// </summary>
public static class WasiComponentFuzzTargets
{
    private const int MaxOperations = 128;
    private const string Secret = "The secret of the host";
    private const long MaxHostSize = 10_000;
    private const int MaxHostEntryCount = 16;

    private static readonly string[] Tokens = ["\n", "/", "..", ".", "//", "../", "./", "\\", "\0", "dir", "file.txt", "link", "secret.txt", "new", "Dir", "File.txt", "self", "CON", "a.", "é"];

    private enum Operation
    {
        OpenAt,
        Stat,
        StatAt,
        CreateDirectoryAt,
        RemoveDirectoryAt,
        UnlinkFileAt,
        RenameAt,
        SymlinkAt,
        ReadlinkAt,
        LinkAt,
        Read,
        Write,
        SetSize,
        ReadDirectory,
        IsSameObject,
        Close,
        Count,
    }

    /// <summary>
    /// The input is a sequence of operations: a byte of the operation, a byte of the descriptor (an index in the open
    /// descriptors, the preopened directory first), a byte of flags, then the paths (or the text) each ending with a new line.
    /// </summary>
    [FuzzTarget("wasi-component-files")]
    [FuzzSeedSource(nameof(GetSeeds))]
    [FuzzDictionary(nameof(Tokens))]
    internal static void FilesTarget(ReadOnlySpan<byte> data)
    {
        var fileSystem = new CheckedFileSystem();
        fileSystem.Add("dir", linkTarget: null, isDirectory: true);
        fileSystem.Add("dir/file.txt", linkTarget: null, isDirectory: false);
        fileSystem.Add("file.txt", linkTarget: null, isDirectory: false);
        fileSystem.Add("link", "dir/file.txt", isDirectory: false);
        RunOperations(fileSystem, data);
    }

    /// <summary>
    /// The operations of <see cref="FilesTarget"/> on a directory of the disk (<see cref="WasiHostFileSystem"/>, whose
    /// operations are relative to the open directories): the files next to the directory never change, the directory stays
    /// a directory, and the files hold no more bytes and entries than the limits. As long as no entry is moved or deleted,
    /// no link gives a program of the host that follows it the files next to the directory.
    /// </summary>
    [FuzzTarget("wasi-component-host-files")]
    [FuzzSeedSource(nameof(GetSeeds))]
    [FuzzDictionary(nameof(Tokens))]
    internal static void HostFilesTarget(ReadOnlySpan<byte> data)
    {
        var parent = Directory.CreateTempSubdirectory("wasi-fuzz-");
        try
        {
            var secretPath = Path.Join(parent.FullName, "secret.txt");
            File.WriteAllText(secretPath, Secret);
            var rootPath = Path.Join(parent.FullName, "root");
            Directory.CreateDirectory(Path.Join(rootPath, "dir"));
            File.WriteAllText(Path.Join(rootPath, "dir", "file.txt"), "content");
            File.WriteAllText(Path.Join(rootPath, "file.txt"), "content");
            var fileSystem = new WasiHostFileSystem(rootPath) { MaxSize = MaxHostSize, MaxEntryCount = MaxHostEntryCount };
            try
            {
                fileSystem.CreateSymbolicLink("link", "dir/file.txt");
            }
            catch (WasiException)
            {
                // This machine does not allow creating symbolic links
            }

            var movedOrDeleted = RunOperations(fileSystem, data);
            CheckHostDirectory(rootPath, movedOrDeleted);

            var entries = string.Join(", ", parent.EnumerateFileSystemInfos().Select(entry => entry.Name).Order(StringComparer.Ordinal));
            FuzzAssert.Equal("root, secret.txt", entries, "The entries next to the preopened directory changed");
            FuzzAssert.Equal(Secret, File.ReadAllText(secretPath), "The secret file changed");
            var root = new DirectoryInfo(rootPath);
            FuzzAssert.True(root.LinkTarget is null && root.Attributes.HasFlag(FileAttributes.Directory), "The preopened directory is not a directory anymore");
        }
        finally
        {
            parent.Delete(recursive: true);
        }
    }

    private static void CheckHostDirectory(string rootPath, bool movedOrDeleted)
    {
        // The three entries of the target, with their 14 bytes, are not counted
        var count = 0;
        var size = 0L;
        var directories = new Stack<DirectoryInfo>([new DirectoryInfo(rootPath)]);
        while (directories.TryPop(out var directory))
        {
            foreach (var entry in directory.EnumerateFileSystemInfos("*", new EnumerationOptions { AttributesToSkip = FileAttributes.None }))
            {
                count++;
                if (entry.LinkTarget is not null)
                {
                    CheckLink(entry);
                }
                else if (entry is DirectoryInfo child)
                {
                    directories.Push(child);
                }
                else
                {
                    size += ((FileInfo)entry).Length;
                }
            }
        }

        FuzzAssert.True(count <= MaxHostEntryCount + 3, $"The preopened directory has {count} entries");

        // The files have at most the links of the module: each byte counts once in the limit, and once per link here
        FuzzAssert.True(size <= (MaxHostSize + 14) * (MaxHostEntryCount + 1), $"The preopened directory has {size} bytes");

        void CheckLink(FileSystemInfo entry)
        {
            if (!movedOrDeleted)
            {
                FuzzAssert.True(!IsSecret(entry.FullName) && !IsSecret(entry.FullName + "/secret.txt"), "The link " + FuzzAssert.Format(entry.Name) + " to " + FuzzAssert.Format(entry.LinkTarget) + " leaves the preopened directory");
            }
        }

        static bool IsSecret(string path)
        {
            try
            {
                return string.Equals(File.ReadAllText(path), Secret, StringComparison.Ordinal);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return false;
            }
        }
    }

    /// <summary>Runs the operations of the input, and returns whether one of them moved or deleted an entry.</summary>
    private static bool RunOperations(WasiFileSystem fileSystem, ReadOnlySpan<byte> data)
    {
        var movedOrDeleted = false;
        var descriptors = new List<WasiFileDescriptor> { new(fileSystem, "", isDirectory: true, stream: null, canRead: true, canWrite: false, canMutate: true) };
        for (var count = 0; count < MaxOperations && !data.IsEmpty; count++)
        {
            var operation = (Operation)(FuzzReader.ReadByte(ref data) % (int)Operation.Count);
            var descriptor = descriptors[FuzzReader.ReadByte(ref data) % descriptors.Count];
            var other = descriptors[FuzzReader.ReadByte(ref data) % descriptors.Count];
            var flags = FuzzReader.ReadByte(ref data);
            var path = ReadText(ref data);
            try
            {
                Run(operation, descriptor, other, flags, path, ref data, descriptors);
                movedOrDeleted |= operation is Operation.RenameAt or Operation.RemoveDirectoryAt or Operation.UnlinkFileAt;
            }
            catch (Exception ex) when (ex is not FuzzAssertionException)
            {
                FuzzAssert.True(WasiComponentFiles.IsError(ex), $"{operation} threw an exception that is not an error of WASI: {ex.GetType().Name}: {ex.Message}");
            }
        }

        FuzzAssert.Equal(descriptors.Count, descriptors[0].Limits.OpenFileCount, "The number of open descriptors");
        foreach (var descriptor in descriptors)
        {
            descriptor.Close();
        }

        FuzzAssert.Equal(0, descriptors[0].Limits.OpenFileCount, "The number of open descriptors once they are closed");
        FuzzAssert.Equal(0L, descriptors[0].Limits.ListingSize, "The size of the listings once they are closed");
        return movedOrDeleted;
    }

    private static string ReadText(ref ReadOnlySpan<byte> data) => FuzzText.Decode(FuzzReader.ReadUntil(ref data, (byte)'\n'));

    private static void Run(Operation operation, WasiFileDescriptor descriptor, WasiFileDescriptor other, byte flags, string path, ref ReadOnlySpan<byte> data, List<WasiFileDescriptor> descriptors)
    {
        var follow = (flags & 1) != 0;
        switch (operation)
        {
            case Operation.OpenAt:
                var opened = WasiComponentFiles.OpenAt(descriptor, follow, path, create: (flags & 2) != 0, mustBeDirectory: (flags & 4) != 0, exclusive: (flags & 8) != 0, truncate: (flags & 16) != 0, read: (flags & 32) != 0, write: (flags & 64) != 0, mutate: (flags & 128) != 0);
                FuzzAssert.True(opened.IsDirectory || opened.CanRead || opened.CanWrite, "A file is opened without read and write");
                descriptors.Add(opened);
                break;

            case Operation.Stat:
                WasiComponentFiles.Stat(descriptor);
                break;

            case Operation.StatAt:
                WasiComponentFiles.StatAt(descriptor, follow, path);
                break;

            case Operation.CreateDirectoryAt:
                WasiComponentFiles.CreateDirectoryAt(descriptor, path);
                break;

            case Operation.RemoveDirectoryAt:
                WasiComponentFiles.RemoveDirectoryAt(descriptor, path);
                break;

            case Operation.UnlinkFileAt:
                WasiComponentFiles.UnlinkFileAt(descriptor, path);
                break;

            case Operation.RenameAt:
            {
                // The destination is the entry of the source, even when a file system that ignores the case gives them the same name
                var destination = ReadText(ref data);
                WasiFileStat? source = path.Contains('/', StringComparison.Ordinal) || destination.Contains('/', StringComparison.Ordinal) ? null : WasiComponentFiles.StatAt(descriptor, follow: false, path);
                WasiComponentFiles.RenameAt(descriptor, path, other, destination);
                if (source is { } stat)
                {
                    FuzzAssert.Equal(stat.Inode, WasiComponentFiles.StatAt(other, follow: false, destination).Inode, "The entry of the destination of a rename");
                }

                break;
            }

            case Operation.SymlinkAt:
                WasiComponentFiles.SymlinkAt(descriptor, path, ReadText(ref data));
                break;

            case Operation.ReadlinkAt:
                WasiComponentFiles.ReadlinkAt(descriptor, path);
                break;

            case Operation.LinkAt:
                WasiComponentFiles.LinkAt(descriptor, follow, path, other, ReadText(ref data));
                break;

            case Operation.Read:
                var length = (ulong)flags * 3;
                var (bytes, _) = WasiComponentFiles.Read(descriptor, length, (ulong)path.Length);
                FuzzAssert.True((ulong)bytes.Length <= length, $"Read returned {bytes.Length} bytes for {length} asked");
                break;

            case Operation.Write:
                var written = WasiComponentFiles.Write(descriptor, Encoding.UTF8.GetBytes(path), flags);
                FuzzAssert.True(written <= (ulong)Encoding.UTF8.GetByteCount(path), "Write wrote more bytes than given");
                break;

            case Operation.SetSize:
                WasiComponentFiles.SetSize(descriptor, (ulong)flags * 100);
                break;

            case Operation.ReadDirectory:
                using (var listing = WasiComponentFiles.ListDirectory(descriptor))
                {
                    while (listing.Next() is { } entry)
                    {
                        FuzzAssert.True(entry.Name.Length > 0 && !entry.Name.Contains('/', StringComparison.Ordinal), "An entry of a directory has the name " + FuzzAssert.Format(entry.Name));
                    }
                }

                break;

            case Operation.IsSameObject:
                FuzzAssert.True(WasiComponentFiles.IsSameObject(descriptor, descriptor), "A descriptor is not the same object as itself");
                FuzzAssert.Equal(WasiComponentFiles.IsSameObject(descriptor, other), WasiComponentFiles.IsSameObject(other, descriptor), "is-same-object is not symmetric");
                break;

            case Operation.Close:
                if (descriptor != descriptors[0])
                {
                    descriptor.Close();
                    descriptors.Remove(descriptor);
                }

                break;
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetSeeds()
    {
        // The operations of the filesystem tests of WASI 0.3 (open, write, read, stat, rename, links, directories)
        yield return Seed("open-write-read",
            (Operation.OpenAt, 0, 0, 2 | 32 | 64, "new.txt"),
            (Operation.Write, 1, 0, 0, "hello"),
            (Operation.Read, 1, 0, 10, ""),
            (Operation.Stat, 1, 0, 0, ""),
            (Operation.SetSize, 1, 0, 1, ""),
            (Operation.Close, 1, 0, 0, ""));
        yield return Seed("directories",
            (Operation.CreateDirectoryAt, 0, 0, 0, "new"),
            (Operation.OpenAt, 0, 0, 4, "new"),
            (Operation.ReadDirectory, 0, 0, 0, ""),
            (Operation.RemoveDirectoryAt, 0, 0, 0, "."),
            (Operation.RemoveDirectoryAt, 0, 0, 0, "new"),
            (Operation.StatAt, 0, 0, 1, "dir/../file.txt"));
        yield return Seed("links",
            (Operation.SymlinkAt, 0, 0, 0, "dir/file.txt\nnew-link"),
            (Operation.ReadlinkAt, 0, 0, 0, "new-link"),
            (Operation.LinkAt, 0, 0, 0, "file.txt\nhard"),
            (Operation.OpenAt, 0, 0, 0, "file.txt"),
            (Operation.OpenAt, 0, 0, 0, "hard"),
            (Operation.IsSameObject, 1, 2, 0, ""),
            (Operation.RenameAt, 0, 0, 0, "hard\nrenamed"),
            (Operation.UnlinkFileAt, 0, 0, 0, "renamed"));
        yield return Seed("same-entry",
            (Operation.RenameAt, 0, 0, 0, "dir\nDir"),
            (Operation.RenameAt, 0, 0, 0, "file.txt\nFile.txt"),
            (Operation.StatAt, 0, 0, 0, "Dir/file.txt"),
            (Operation.LinkAt, 0, 0, 0, "File.txt\nhard"),
            (Operation.RenameAt, 0, 0, 0, "File.txt\nhard"),
            (Operation.CreateDirectoryAt, 0, 0, 0, "new"),
            (Operation.RenameAt, 0, 0, 0, "Dir\nnew"));
        yield return Seed("links-that-climb",
            (Operation.SymlinkAt, 0, 0, 0, ".\nself"),
            (Operation.SymlinkAt, 0, 0, 0, "self/../secret.txt\nescape"),
            (Operation.SymlinkAt, 0, 0, 0, "missing/../secret.txt\nescape"),
            (Operation.CreateDirectoryAt, 0, 0, 0, "dir/new"),
            (Operation.SymlinkAt, 0, 0, 0, "../../secret.txt\ndir/new/link"),
            (Operation.LinkAt, 0, 0, 0, "dir/new/link\nhard"),
            (Operation.SymlinkAt, 0, 0, 0, "dir/../file.txt\ninside"));
        yield return Seed("limits",
            (Operation.OpenAt, 0, 0, 2 | 32 | 64, "new.txt"),
            (Operation.SetSize, 1, 0, 99, ""),
            (Operation.SetSize, 1, 0, 101, ""),
            (Operation.OpenAt, 0, 0, 2 | 32 | 64, "second.txt"),
            (Operation.SetSize, 2, 0, 2, ""),
            (Operation.UnlinkFileAt, 0, 0, 0, "new.txt"),
            (Operation.SetSize, 2, 0, 2, ""),
            (Operation.Close, 1, 0, 0, ""),
            (Operation.SetSize, 1, 0, 2, ""));
        yield return Seed("escapes",
            (Operation.OpenAt, 0, 0, 1, "../secret.txt"),
            (Operation.StatAt, 0, 0, 1, "/secret.txt"),
            (Operation.SymlinkAt, 0, 0, 0, "../secret.txt\nescape"),
            (Operation.OpenAt, 0, 0, 1, "escape"),
            (Operation.RenameAt, 0, 0, 0, "file.txt\n../moved"),
            (Operation.RemoveDirectoryAt, 0, 0, 0, ".."));

        // A directory held open, removed or renamed, then replaced with a link to the parent of the root: the link is
        // created deeper, where its target is inside the root, then its directory is moved up (a link moved alone is
        // checked again)
        foreach (var rename in new[] { false, true })
        {
            yield return Seed(rename ? "replaced-directory-rename" : "replaced-directory-remove",
                (Operation.CreateDirectoryAt, 0, 0, 0, "w"),
                (Operation.CreateDirectoryAt, 0, 0, 0, "w/a"),
                (Operation.OpenAt, 0, 0, 4 | 128, "w/a"),
                (rename ? Operation.RenameAt : Operation.RemoveDirectoryAt, 0, 0, 0, rename ? "w/a\nmoved" : "w/a"),
                (Operation.RemoveDirectoryAt, 0, 0, 0, "w"),
                (Operation.CreateDirectoryAt, 0, 0, 0, "deep"),
                (Operation.CreateDirectoryAt, 0, 0, 0, "deep/w"),
                (Operation.SymlinkAt, 0, 0, 0, "../..\ndeep/w/a"),
                (Operation.RenameAt, 0, 0, 0, "deep/w\nw"),
                (Operation.SymlinkAt, 0, 0, 0, "../..\ndeep/link"),
                (Operation.RenameAt, 0, 0, 0, "deep/link\nlink"),
                (Operation.OpenAt, 1, 0, 1 | 32, "secret.txt"),
                (Operation.OpenAt, 1, 0, 1 | 2 | 16 | 64, "secret.txt"),
                (Operation.StatAt, 1, 0, 1, "secret.txt"),
                (Operation.Stat, 1, 0, 0, ""),
                (Operation.ReadDirectory, 1, 0, 0, ""),
                (Operation.IsSameObject, 1, 0, 0, ""));
        }
    }

    private static (string Name, byte[] Data) Seed(string name, params (Operation Operation, byte Descriptor, byte Other, byte Flags, string Text)[] operations)
    {
        var bytes = new List<byte>();
        foreach (var (operation, descriptor, other, flags, text) in operations)
        {
            bytes.AddRange([(byte)operation, descriptor, other, flags]);
            bytes.AddRange(FuzzText.Encode(text));
            bytes.Add((byte)'\n');
        }

        return (name, bytes.ToArray());
    }
}
