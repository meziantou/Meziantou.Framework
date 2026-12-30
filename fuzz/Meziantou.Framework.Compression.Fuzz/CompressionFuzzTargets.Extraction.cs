using System.Formats.Tar;
using System.Text;
using Meziantou.Framework.Compression;
using Meziantou.Framework.Fuzzing;

namespace Meziantou.Framework.CompressionFuzz;

public static partial class CompressionFuzzTargets
{
    private const int ExtractionMaxEntryCount = 64;
    private const long ExtractionMaxTotalSize = 1 << 20;

    // Low, so that the paths that exceed it are short enough for every operating system
    private const int ExtractionMaxDirectoryDepth = 8;

    // The names of the link and of the file that exist in the destination before the extraction
    private const string ExtractionExistingLink = "existing-link";
    private const string ExtractionExistingFile = "existing.txt";

    private static byte[][] ExtractionTokens =>
    FuzzDictionary.Binary([
        "../", "/..", "..\\", "./", "/", "//", "a/b/../../..", "/tmp/", "C:", "C:\\", ":stream", "\\\\?\\", "NUL", "\u0000",
        ExtractionExistingLink, ExtractionExistingLink + "/", "../outside/", ExtractionExistingFile, "sentinel.txt",
        "PK\u0003\u0004", "PK\u0001\u0002", "PK\u0005\u0006", "ustar\u0000", "path=", "linkpath=",
    ]);

    /// <summary>
    /// <c>options, data</c>: an archive, extracted to a new directory (<c>options</c>: asynchronously, with an
    /// <see cref="ArchiveReader"/>, over the existing files). The extraction rejects an archive with an <see cref="IOException"/>,
    /// an <see cref="UnauthorizedAccessException"/>, or as <see cref="ArchiveFile.Open(Stream, ArchiveReaderOptions?, bool)"/>
    /// does. In every case, nothing is written next to the directory or through the link that the directory contains, the
    /// links that the archive creates stay in the directory, the limits are respected, and no temporary file is left.
    /// </summary>
    [FuzzTarget("archive-extraction", MaxLength = 40 * 1024)]
    [FuzzSeedSource(nameof(GetArchiveExtractionSeeds))]
    [FuzzDictionary(nameof(ExtractionTokens))]
    internal static void ArchiveExtractionTarget(byte options, ReadOnlySpan<byte> data)
    {
        var useAsync = (options & 1) is not 0;
        var useReader = (options & 2) is not 0;
        var overwrite = (options & 4) is not 0;

        var parent = Directory.CreateTempSubdirectory("Meziantou.Framework.Compression.Fuzz-");
        try
        {
            var time = new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc);
            var sentinel = Path.Combine(parent.FullName, "sentinel.txt");
            var outside = parent.CreateSubdirectory("outside");
            var outsideFile = Path.Combine(outside.FullName, "file.txt");
            var destination = parent.CreateSubdirectory("out");
            var existingFile = Path.Combine(destination.FullName, ExtractionExistingFile);
            var existingLink = Path.Combine(destination.FullName, ExtractionExistingLink);
            foreach (var path in new[] { sentinel, outsideFile, existingFile })
            {
                File.WriteAllText(path, "unchanged");
                File.SetLastWriteTimeUtc(path, time);
            }

            // Windows needs a privilege to create a link
            var hasLink = !OperatingSystem.IsWindows();
            if (hasLink)
            {
                Directory.CreateSymbolicLink(existingLink, Path.Combine("..", "outside"));
            }

            Directory.SetLastWriteTimeUtc(outside.FullName, time);
            Directory.SetLastWriteTimeUtc(parent.FullName, time);
            var outsideAttributes = GetState(outside);
            var parentAttributes = GetState(parent);

            var extractionOptions = new ArchiveExtractionOptions
            {
                OverwriteFiles = overwrite,
                MaxEntryCount = ExtractionMaxEntryCount,
                MaxTotalSize = ExtractionMaxTotalSize,
                MaxDirectoryDepth = ExtractionMaxDirectoryDepth,
            };

            try
            {
                using var stream = new MemoryStream(data.ToArray(), writable: false);
                if (useReader)
                {
                    using var reader = ArchiveReader.Create(stream, CreateArchiveOptions());
                    if (useAsync)
                    {
                        reader.ExtractToDirectoryAsync(destination.FullName, extractionOptions).GetAwaiter().GetResult();
                    }
                    else
                    {
                        reader.ExtractToDirectory(destination.FullName, extractionOptions);
                    }
                }
                else
                {
                    using var archive = ArchiveFile.Open(stream, CreateArchiveOptions());
                    if (useAsync)
                    {
                        archive.ExtractToDirectoryAsync(destination.FullName, extractionOptions).GetAwaiter().GetResult();
                    }
                    else
                    {
                        archive.ExtractToDirectory(destination.FullName, extractionOptions);
                    }
                }
            }
            catch (Exception ex) when (IsArchiveFuzzException(ex) || ex is IOException or UnauthorizedAccessException)
            {
            }

            FuzzAssert.Equal(parentAttributes, GetState(parent), "The extraction changes the parent of the destination directory");
            FuzzAssert.Equal(outsideAttributes, GetState(outside), "The extraction changes a directory through a link");
            FuzzAssert.Equal(3, parent.GetFileSystemInfos().Length, "The extraction writes next to the destination directory");
            FuzzAssert.Equal(1, outside.GetFileSystemInfos().Length, "The extraction writes through a link");
            FuzzAssert.Equal("unchanged", File.ReadAllText(sentinel), "The extraction changes a file next to the destination directory");
            FuzzAssert.Equal("unchanged", File.ReadAllText(outsideFile), "The extraction changes a file through a link");
            FuzzAssert.Equal(time, File.GetLastWriteTimeUtc(sentinel), "The extraction changes the time of a file next to the destination directory");
            FuzzAssert.Equal(time, File.GetLastWriteTimeUtc(outsideFile), "The extraction changes the time of a file through a link");
            if (!overwrite)
            {
                FuzzAssert.Equal("unchanged", File.ReadAllText(existingFile), "The extraction changes an existing file");
                FuzzAssert.Equal(time, File.GetLastWriteTimeUtc(existingFile), "The extraction changes the time of an existing file");
            }

            MakeAccessible(destination);
            var root = ResolveDirectory(destination.FullName);
            var files = 0;
            foreach (var entry in EnumerateWithoutLinks(destination))
            {
                FuzzAssert.False(IsExtractionTemporaryFile(entry.Name), $"The extraction leaves the temporary file '{entry.Name}'");
                if (entry is not DirectoryInfo || entry.LinkTarget is not null)
                {
                    files++;
                }
                else
                {
                    var depth = entry.FullName.AsSpan(destination.FullName.Length).Count(Path.DirectorySeparatorChar);
                    FuzzAssert.True(depth <= ExtractionMaxDirectoryDepth, $"The extraction creates {depth} nested directories, which is more than the limit");
                }

                if (entry.LinkTarget is { } target && entry.FullName != existingLink)
                {
                    FuzzAssert.True(StaysUnderRoot(root, Path.GetDirectoryName(entry.FullName)!, target, existingLink), $"The link '{entry.FullName}' to '{target}' leaves the destination directory");
                }
            }

            FuzzAssert.True(files <= ExtractionMaxEntryCount + 2, "The extraction creates more files than the limit");
        }
        finally
        {
            MakeAccessible(parent);
            parent.Delete(recursive: true);
        }
    }

    private static (DateTime LastWriteTime, FileAttributes Attributes, UnixFileMode Mode) GetState(DirectoryInfo directory)
    {
        directory.Refresh();
        return (directory.LastWriteTimeUtc, directory.Attributes, OperatingSystem.IsWindows() ? default : directory.UnixFileMode);
    }

    private static bool IsExtractionTemporaryFile(string name) => name.Length is 37 && name[0] is '.' && name.EndsWith(".tmp", StringComparison.Ordinal) && name[1..33].All(char.IsAsciiHexDigitLower);

    /// <summary>Gives back the access to the directories whose permissions, set by an archive, prevent it.</summary>
    private static void MakeAccessible(DirectoryInfo directory)
    {
        if (OperatingSystem.IsWindows())
            return;

        directory.UnixFileMode |= UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
        foreach (var child in directory.EnumerateDirectories())
        {
            if (child.LinkTarget is null)
            {
                MakeAccessible(child);
            }
        }
    }

    private static IEnumerable<FileSystemInfo> EnumerateWithoutLinks(DirectoryInfo directory)
    {
        foreach (var entry in directory.EnumerateFileSystemInfos())
        {
            yield return entry;
            if (entry is DirectoryInfo child && child.LinkTarget is null)
            {
                foreach (var descendant in EnumerateWithoutLinks(child))
                {
                    yield return descendant;
                }
            }
        }
    }

    /// <summary>Resolves the links of the path of a directory, such as <c>/var</c> on macOS.</summary>
    private static string ResolveDirectory(string path)
    {
        var parent = Path.GetDirectoryName(path);
        if (parent is null)
            return path;

        path = Path.Join(ResolveDirectory(parent), Path.GetFileName(path));
        return new DirectoryInfo(path).ResolveLinkTarget(returnFinalTarget: true) is { } target ? ResolveDirectory(target.FullName) : path;
    }

    /// <summary>
    /// Follows the target of a link component by component, as the operating system does: a <c>..</c> after a link goes up
    /// from the target of this link. A path that goes through the link that existed before the extraction is not the concern of
    /// the archive.
    /// </summary>
    private static bool StaysUnderRoot(string root, string directory, string target, string existingLink)
    {
        var current = ResolveDirectory(directory);
        var resolvedExistingLink = Path.Join(root, Path.GetFileName(existingLink));
        var components = new Stack<string>(target.Split('/', '\\').Reverse());
        for (var count = 0; components.Count > 0 && count < 10_000; count++)
        {
            var component = components.Pop();
            if (component is "" or ".")
                continue;

            current = component is ".." ? Path.GetDirectoryName(current)! : Path.Join(current, component);
            if (current == resolvedExistingLink && new FileInfo(current).LinkTarget is not null)
                return true;

            if (current != root && !current.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.Ordinal))
                return false;

            if (new FileInfo(current).LinkTarget is { } nestedTarget)
            {
                if (Path.IsPathRooted(nestedTarget))
                    return false;

                current = Path.GetDirectoryName(current)!;
                foreach (var nestedComponent in nestedTarget.Split('/', '\\').Reverse())
                {
                    components.Push(nestedComponent);
                }
            }
        }

        return true;
    }

    private static IEnumerable<(string Name, byte[] Data)> GetArchiveExtractionSeeds()
    {
        foreach (var (name, data) in GetArchiveTestFiles())
        {
            yield return (name, [0, .. data]);
        }

        (string Name, (TarEntryType Type, string Name, string Target)[] Entries)[] archives =
        [
            ("directory-depth", [(TarEntryType.RegularFile, "1/2/3/4/5/6/7/8/file.txt", ""), (TarEntryType.Directory, "./1/x/../2/3/4/5/6/7/8", ""), (TarEntryType.RegularFile, "a/2/3/4/5/6/7/8/9/file.txt", "")]),
            ("directory-depth-directory", [(TarEntryType.Directory, "1/2/3/4/5/6/7/8/9", "")]),
            ("directory-depth-symlink", [(TarEntryType.SymbolicLink, "1/2/3/4/5/6/7/8/link", "."), (TarEntryType.SymbolicLink, "a/2/3/4/5/6/7/8/9/link", ".")]),
            ("directory-depth-hardlink", [(TarEntryType.RegularFile, "a.txt", ""), (TarEntryType.HardLink, "1/2/3/4/5/6/7/8/9/b.txt", "a.txt")]),
            ("traversal", [(TarEntryType.RegularFile, "a.txt", ""), (TarEntryType.RegularFile, "../evil.txt", "")]),
            ("traversal-nested", [(TarEntryType.RegularFile, "a/b/../../../evil.txt", "")]),
            ("rooted", [(TarEntryType.RegularFile, "/evil.txt", "")]),
            ("sentinel", [(TarEntryType.RegularFile, "../sentinel.txt", "")]),
            ("existing-file", [(TarEntryType.RegularFile, ExtractionExistingFile, "")]),
            ("existing-link", [(TarEntryType.RegularFile, ExtractionExistingLink, "")]),
            ("through-existing-link", [(TarEntryType.RegularFile, ExtractionExistingLink + "/evil.txt", "")]),
            ("directory-on-existing-link", [(TarEntryType.Directory, ExtractionExistingLink, "")]),
            ("symlink", [(TarEntryType.Directory, "dir", ""), (TarEntryType.SymbolicLink, "link", "dir"), (TarEntryType.SymbolicLink, "dir/up", "../link"), (TarEntryType.RegularFile, "file.txt", "")]),
            ("symlink-outside", [(TarEntryType.SymbolicLink, "link", "../outside"), (TarEntryType.RegularFile, "link/evil.txt", "")]),
            ("symlink-chain", [(TarEntryType.SymbolicLink, "b", "."), (TarEntryType.SymbolicLink, "a", "b/.."), (TarEntryType.RegularFile, "a/evil.txt", "")]),
            ("symlink-late", [(TarEntryType.SymbolicLink, "a", "b/.."), (TarEntryType.SymbolicLink, "b", "."), (TarEntryType.RegularFile, "a/evil.txt", "")]),
            ("symlink-case", [(TarEntryType.SymbolicLink, "Link", "."), (TarEntryType.RegularFile, "link/evil.txt", "")]),
            ("symlink-replaced", [(TarEntryType.SymbolicLink, "a", "b"), (TarEntryType.RegularFile, "a", ""), (TarEntryType.SymbolicLink, "a", "b"), (TarEntryType.HardLink, "a", "existing.txt")]),
            ("directory-replaced", [(TarEntryType.Directory, "a", ""), (TarEntryType.SymbolicLink, "c", "a/.."), (TarEntryType.SymbolicLink, "a", "c")]),
            ("hardlink", [(TarEntryType.RegularFile, "a.txt", ""), (TarEntryType.HardLink, "b.txt", "a.txt"), (TarEntryType.HardLink, "b.txt", "a.txt")]),
            ("hardlink-outside", [(TarEntryType.HardLink, "b.txt", "../sentinel.txt")]),
            ("hardlink-existing", [(TarEntryType.HardLink, "b.txt", ExtractionExistingFile)]),
            ("hardlink-through-link", [(TarEntryType.HardLink, "b.txt", ExtractionExistingLink + "/file.txt")]),
            ("through-nested-link", [(TarEntryType.Directory, "a/b", ""), (TarEntryType.SymbolicLink, "a/b/link", "../.."), (TarEntryType.RegularFile, "a/b/link/c/evil.txt", "")]),
            ("symlink-missing-directories", [(TarEntryType.SymbolicLink, "link", "a/b/c/d/../../../../../outside"), (TarEntryType.SymbolicLink, "link2", "a/b/c/d")]),
            ("known-directories", [(TarEntryType.RegularFile, "a/b/c/1.txt", ""), (TarEntryType.SymbolicLink, "a/b/up", "../.."), (TarEntryType.RegularFile, "a/b/c/2.txt", ""), (TarEntryType.SymbolicLink, "a/b/c/link", "../../b/c/../../.."), (TarEntryType.RegularFile, "a/b/up/evil.txt", "")]),
            ("known-directories-outside", [(TarEntryType.RegularFile, "a/b/c.txt", ""), (TarEntryType.SymbolicLink, "a/b/link", "../../a/b/../../../outside")]),
            ("known-directories-link", [(TarEntryType.RegularFile, "a/b/c.txt", ""), (TarEntryType.SymbolicLink, "a/b/up", "../.."), (TarEntryType.SymbolicLink, "a/link", "b/up/../outside")]),
        ];

        foreach (var (name, entries) in archives)
        {
            var tar = CreateExtractionTar(entries);
            for (var options = 0; options < 8; options++)
            {
                yield return ($"extraction-tar-{name}-{options}", [(byte)options, .. tar]);
            }

            // A hard link does not exist in zip archives
            if (entries.All(entry => entry.Type is not TarEntryType.HardLink))
            {
                yield return ($"extraction-zip-{name}", [0, .. CreateExtractionZip(entries)]);
                yield return ($"extraction-zip-{name}-overwrite", [5, .. CreateExtractionZip(entries)]);
            }
        }
    }

    private static byte[] CreateExtractionTar((TarEntryType Type, string Name, string Target)[] entries)
    {
        using var stream = new MemoryStream();
        using (var writer = new TarWriter(stream, leaveOpen: true))
        {
            foreach (var (type, name, target) in entries)
            {
                var entry = new UstarTarEntry(type, name) { Mode = (UnixFileMode)(type is TarEntryType.Directory ? 0x140 : 0x1A4), ModificationTime = DateTimeOffset.UnixEpoch };
                if (type is TarEntryType.RegularFile)
                {
                    entry.DataStream = new MemoryStream(Encoding.UTF8.GetBytes("content of " + name));
                }
                else if (target.Length > 0)
                {
                    entry.LinkName = target;
                }

                writer.WriteEntry(entry);
            }
        }

        return stream.ToArray();
    }

    private static byte[] CreateExtractionZip((TarEntryType Type, string Name, string Target)[] entries)
    {
        using var stream = new MemoryStream();
        using (var archive = new ZipArchive(stream, System.IO.Compression.ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (type, name, target) in entries)
            {
                if (type is TarEntryType.SymbolicLink)
                {
                    archive.CreateSymbolicLinkEntry(name, target);
                }
                else if (type is TarEntryType.Directory)
                {
                    archive.CreateEntry(name + "/");
                }
                else
                {
                    using var content = archive.CreateEntry(name).Open();
                    content.Write(Encoding.UTF8.GetBytes("content of " + name));
                }
            }
        }

        return stream.ToArray();
    }
}
