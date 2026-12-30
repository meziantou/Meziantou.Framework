using System.Buffers;
using System.Text;
using Meziantou.Framework.Compression.Internals.IO;

namespace Meziantou.Framework.Compression.Internals;

/// <summary>
/// Extracts entries under a directory, rejecting the entries whose path or link target leaves it. The permissions and the
/// times of the directories are set by <see cref="Complete"/>, once their content is written.
/// </summary>
/// <remarks>
/// The entries are extracted in order by a single thread, except by an archive that extracts the content of its files from
/// several threads. This archive calls <see cref="Extract(ArchiveEntry)"/> for the directories, then
/// <see cref="ExtractFile(ArchiveEntry, Func{Stream}, CancellationToken)"/>, the only method that can be called from several
/// threads at the same time, for the files, then <see cref="Extract(ArchiveEntry)"/> for the links. No link is created
/// while files are written, as a file could then be written through a link created after its path is checked.
/// </remarks>
internal sealed class ArchiveExtractor
{
    // The paths are compared ordinally on every platform, even where the file system ignores the case: they all start
    // with the root as it is written, so an ordinal comparison never rejects a valid path, while an ignore-case comparison
    // would accept a sibling directory of the root on a case-sensitive volume ("../OUT/evil" from "/tmp/out").
    private const StringComparison PathComparison = StringComparison.Ordinal;

    private const int BufferSize = 81920;

    // Windows follows at most 63 links in a path
    private const int MaxLinkDepth = 63;

    // The maximum of Windows. Linux and macOS have a lower one.
    private const int MaxPathLength = 32767;

    private const UnixFileMode OwnerPermissions = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;

    private readonly string _root;
    private readonly string _rootPrefix;
    private readonly bool _overwrite;
    private readonly int _maxEntryCount;
    private readonly long _maxTotalSize;
    private readonly int _maxDirectoryDepth;
    private readonly Func<ArchiveEntry, string?>? _entryPathSelector;
    private readonly Lock _entryPathSelectorLock = new();
    private readonly List<(string Path, DateTimeOffset? LastWriteTime, UnixFileMode? Permissions)> _directories = [];

    // The links created as links to files, on Windows
    private readonly List<(string Path, string Target)> _fileLinks = [];

    // The paths of the extracted files, by the path that corresponds to their name in the archive (the same one, unless the
    // paths come from the selector), or null when the archive has no hard link
    private readonly Dictionary<string, string>? _extractedFiles;

    private readonly ExtractedDirectories _realDirectories;

    private int _entryCount;
    private long _totalSize;

    public ArchiveExtractor(string destinationDirectoryName, ArchiveExtractionOptions options, ArchiveFormat format)
    {
        _root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(destinationDirectoryName));

        // The root of a drive or of the file system keeps its separator
        _rootPrefix = Path.EndsInDirectorySeparator(_root) ? _root : _root + Path.DirectorySeparatorChar;
        _overwrite = options.OverwriteFiles;
        _maxEntryCount = options.MaxEntryCount;
        _maxTotalSize = options.MaxTotalSize;
        _maxDirectoryDepth = options.MaxDirectoryDepth;
        _entryPathSelector = options.EntryPathSelector;
        _extractedFiles = format is ArchiveFormat.Tar or ArchiveFormat.Rar ? new(StringComparer.Ordinal) : null;
        _realDirectories = new(_rootPrefix.Length);
        Directory.CreateDirectory(_root);
    }

    public void Extract(ArchiveEntry entry)
    {
        var path = GetDestinationPath(entry);
        if (path is null)
            return;

        if (entry.IsDirectory)
        {
            CreateDirectory(entry, path);
            return;
        }

        if (entry.LinkTarget is { } target)
        {
            CreateSymbolicLink(path, target);
            return;
        }

        if (entry.HardLinkTarget is { } hardLinkTarget)
        {
            if (!TryCreateHardLink(entry, path, hardLinkTarget, out var source))
            {
                ExtractFile(entry, () => OpenCopySource(source, useAsync: false), path, _overwrite, this, CancellationToken.None);
            }
        }
        else
        {
            ExtractFile(entry, entry.Open, path, _overwrite, this, CancellationToken.None);
        }

        AddExtractedFile(entry, path);
    }

    public async Task ExtractAsync(ArchiveEntry entry, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var path = GetDestinationPath(entry);
        if (path is null)
            return;

        if (entry.IsDirectory)
        {
            CreateDirectory(entry, path);
            return;
        }

        if (await entry.GetLinkTargetAsync(cancellationToken).ConfigureAwait(false) is { } target)
        {
            CreateSymbolicLink(path, target);
            return;
        }

        if (entry.HardLinkTarget is { } hardLinkTarget)
        {
            if (!TryCreateHardLink(entry, path, hardLinkTarget, out var source))
            {
                await ExtractFileAsync(entry, _ => Task.FromResult<Stream>(OpenCopySource(source, useAsync: true)), path, _overwrite, this, cancellationToken).ConfigureAwait(false);
            }
        }
        else
        {
            await ExtractFileAsync(entry, entry.OpenAsync, path, _overwrite, this, cancellationToken).ConfigureAwait(false);
        }

        AddExtractedFile(entry, path);
    }

    /// <summary>
    /// Extracts an entry that is a file (neither a directory nor a link) from a stream of its content. This method can be
    /// called from several threads at the same time, when no other method of the instance runs.
    /// </summary>
    public void ExtractFile(ArchiveEntry entry, Func<Stream> open, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var path = GetDestinationPath(entry);
        if (path is null)
            return;

        ExtractFile(entry, open, path, _overwrite, this, cancellationToken);
    }

    /// <summary>Sets the metadata that depend on the other entries, once every entry is extracted.</summary>
    public void Complete()
    {
        // Creating a link changes the time of its directory
        ReplaceLinksToDirectories();

        // Deepest first: the permissions of a directory can prevent the access to the ones it contains. The sort is stable, so
        // the last entry of a directory wins.
        foreach (var (path, lastWriteTime, permissions) in _directories.OrderByDescending(directory => directory.Path.AsSpan().Count(Path.DirectorySeparatorChar)))
        {
            // The metadata of a link would be set on its target
            if (!ExtractedFile.TryGetAttributes(path, out var attributes) || ExtractedFile.IsLink(path, attributes))
                continue;

            if (lastWriteTime is { } time)
            {
                ExtractedFile.TrySetLastWriteTime(value => Directory.SetLastWriteTimeUtc(path, value), time);
            }

            if (permissions is { } mode)
            {
                TrySetPermissions(path, mode);
            }
        }

        _directories.Clear();
    }

    /// <summary>Extracts the content of an entry to a path that the caller chose. The content is written to the target of an existing link.</summary>
    public static void ExtractFile(ArchiveEntry entry, string path, bool overwrite)
    {
        ExtractFile(entry, entry.Open, ResolveLink(path, overwrite), overwrite, extractor: null, CancellationToken.None);
    }

    /// <summary>Extracts the content of an entry to a path that the caller chose. The content is written to the target of an existing link.</summary>
    public static Task ExtractFileAsync(ArchiveEntry entry, string path, bool overwrite, CancellationToken cancellationToken)
    {
        return ExtractFileAsync(entry, entry.OpenAsync, ResolveLink(path, overwrite), overwrite, extractor: null, cancellationToken);
    }

    /// <summary>Replaces the characters that Windows does not allow in the name of a file. A <c>:</c> would write to an alternate data stream of another file.</summary>
    internal static string ReplaceInvalidWindowsCharacters(string path)
    {
        return string.Create(path.Length, path, static (span, path) =>
        {
            for (var i = 0; i < span.Length; i++)
            {
                span[i] = path[i] is < ' ' or ':' or '*' or '?' or '"' or '<' or '>' or '|' ? '_' : path[i];
            }
        });
    }

    private static void ExtractFile(ArchiveEntry entry, Func<Stream> open, string path, bool overwrite, ArchiveExtractor? extractor, CancellationToken cancellationToken)
    {
        using var file = new ExtractedFile(entry, path, overwrite, allowDevice: extractor is null);
        using (var source = open())
        {
            var buffer = ArrayPool<byte>.Shared.Rent(BufferSize);
            try
            {
                var count = source.ReadAtLeast(buffer, buffer.Length, throwOnEndOfStream: false);
                var isCompleted = count < buffer.Length;
                extractor?.AddBytes(count);
                extractor?.CreateParentDirectory(path);
                var destination = file.Create(isCompleted, useAsync: false);
                destination.Write(buffer, 0, count);
                while (!isCompleted)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    count = source.Read(buffer, 0, buffer.Length);
                    extractor?.AddBytes(count);
                    destination.Write(buffer, 0, count);
                    isCompleted = count is 0;
                }
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(buffer);
            }
        }

        file.Commit();
    }

    private static async Task ExtractFileAsync(ArchiveEntry entry, Func<CancellationToken, Task<Stream>> open, string path, bool overwrite, ArchiveExtractor? extractor, CancellationToken cancellationToken)
    {
        using var file = new ExtractedFile(entry, path, overwrite, allowDevice: extractor is null);
        var source = await open(cancellationToken).ConfigureAwait(false);
        await using (source.ConfigureAwait(false))
        {
            var buffer = ArrayPool<byte>.Shared.Rent(BufferSize);
            try
            {
                var count = await source.ReadAtLeastAsync(buffer, buffer.Length, throwOnEndOfStream: false, cancellationToken).ConfigureAwait(false);
                var isCompleted = count < buffer.Length;
                extractor?.AddBytes(count);
                extractor?.CreateParentDirectory(path);
                var destination = file.Create(isCompleted, useAsync: true);
                await destination.WriteAsync(buffer.AsMemory(0, count), cancellationToken).ConfigureAwait(false);
                while (!isCompleted)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    count = await source.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
                    extractor?.AddBytes(count);
                    await destination.WriteAsync(buffer.AsMemory(0, count), cancellationToken).ConfigureAwait(false);
                    isCompleted = count is 0;
                }
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(buffer);
            }
        }

        file.Commit();
    }

    /// <summary>Counts bytes before they are written. The instance can be used from several threads.</summary>
    private void AddBytes(int count)
    {
        if (Interlocked.Add(ref _totalSize, count) > _maxTotalSize)
            throw new InvalidDataException($"The content of the archive is larger than the maximum size, {_maxTotalSize} bytes.");
    }

    /// <summary>Gets the full path of an entry under the root, or <see langword="null"/> for an entry to skip or the entry of the root itself.</summary>
    private string? GetDestinationPath(ArchiveEntry entry)
    {
        var name = GetEntryName(entry);
        if (name is null)
            return null;

        if (Interlocked.Increment(ref _entryCount) > _maxEntryCount)
            throw new InvalidDataException($"The archive has more entries than the maximum, {_maxEntryCount}.");

        if (name.Contains('\0', StringComparison.Ordinal))
            throw new IOException($"The name of the entry '{name}' contains a null character.");

        var relative = name.Replace('/', Path.DirectorySeparatorChar).TrimEnd(Path.DirectorySeparatorChar);
        if (relative.Length is 0)
            return null;

        if (Path.IsPathRooted(relative))
            throw new IOException($"The entry '{name}' has a rooted path, which would be extracted outside of the destination directory.");

        var path = GetFullPath(relative);

        // The root itself, such as the "./" entry of a tar archive created from a directory
        if (string.Equals(Path.TrimEndingDirectorySeparator(path), _root, PathComparison))
            return null;

        if (!IsUnderRoot(path))
            throw new IOException($"The entry '{name}' would be extracted outside of the destination directory.");

        EnsurePathLength(path);
        EnsureDirectoryDepth(path, entry.IsDirectory);
        EnsureNoLinkInPath(path, name);
        return path;
    }

    private string? GetEntryName(ArchiveEntry entry)
    {
        if (_entryPathSelector is null)
            return entry.FullName;

        // The function of the caller does not have to support several threads
        lock (_entryPathSelectorLock)
        {
            return _entryPathSelector(entry);
        }
    }

    private string GetFullPath(string relativePath)
    {
        if (OperatingSystem.IsWindows())
        {
            relativePath = ReplaceInvalidWindowsCharacters(relativePath);
        }

        return Path.GetFullPath(Path.Join(_root, relativePath));
    }

    /// <summary>
    /// Ensures that the directories between the root and a path are not links. The paths are checked as text, so an
    /// archive could otherwise write through a link it created before: a link <c>b</c> to <c>.</c>, a link <c>a</c> to
    /// <c>b/..</c> (inside of the directory as text), then a file <c>a/evil</c> is written next to the directory.
    /// </summary>
    /// <remarks>
    /// The path is checked from the root, up to the first name that does not exist: nothing exists under it. An archive
    /// can declare a name of hundreds of thousands of directories, so the path must not be copied for each one of them. The
    /// directories that are already known are not checked again: the system reads the whole path each time, and many entries
    /// can have the same long path.
    /// </remarks>
    private void EnsureNoLinkInPath(string path, string entryName)
    {
        var position = _realDirectories.GetKnownLength(path);
        while (true)
        {
            var length = path.AsSpan(position).IndexOf(Path.DirectorySeparatorChar);
            if (length < 0)
            {
                _realDirectories.AddParents(path);
                return;
            }

            position += length;
            var directory = path[..position];
            if (new FileInfo(directory).LinkTarget is not null)
                throw new IOException($"The entry '{entryName}' would be extracted through the link '{directory}'.");

            if (!ExtractedFile.TryGetAttributes(directory, out _))
                return;

            position++;
        }
    }

    /// <summary>Rejects a path that no operating system supports, before anything enumerates its directories.</summary>
    private static void EnsurePathLength(string path)
    {
        if (path.Length > MaxPathLength)
            throw new PathTooLongException($"The path of an entry has {path.Length} characters, which is more than the maximum, {MaxPathLength}.");
    }

    /// <summary>Rejects an entry that needs too many nested directories, before any of them is created.</summary>
    private void EnsureDirectoryDepth(string path, bool isDirectory)
    {
        var depth = Path.TrimEndingDirectorySeparator(path.AsSpan(_rootPrefix.Length)).Count(Path.DirectorySeparatorChar);
        if (isDirectory)
        {
            depth++;
        }

        // The name of the entry is not in the message, as it can have thousands of characters
        if (depth > _maxDirectoryDepth)
            throw new InvalidDataException($"The path of an entry has {depth} nested directories, which is more than the maximum, {_maxDirectoryDepth}.");
    }

    private bool IsUnderRoot(string path) => path.Length > _rootPrefix.Length && path.StartsWith(_rootPrefix, PathComparison);

    private bool IsRootOrUnderRoot(string path)
    {
        return IsUnderRoot(path) || string.Equals(Path.TrimEndingDirectorySeparator(path), _root, PathComparison);
    }

    private void CreateParentDirectory(string path)
    {
        var directory = Path.GetDirectoryName(path)!;
        if (directory.Length > _root.Length)
        {
            Directory.CreateDirectory(directory);

            // GetDestinationPath checked the ones that existed, and no link is created in the meantime
            _realDirectories.AddParents(path);
        }
    }

    private void CreateDirectory(ArchiveEntry entry, string path)
    {
        CreateParentDirectory(path);
        if (ExtractedFile.TryGetAttributes(path, out var attributes) && ExtractedFile.IsLink(path, attributes))
        {
            // The metadata of the entry are not for the target of an existing link to a directory
            Directory.CreateDirectory(path);
            return;
        }

        var permissions = OperatingSystem.IsWindows() ? null : ExtractedFile.GetPermissions(entry);
        if (!OperatingSystem.IsWindows() && permissions is { } mode)
        {
            // Never more accessible than at the end, but the entries of the directory can be created
            Directory.CreateDirectory(path, mode | OwnerPermissions);
            var currentMode = File.GetUnixFileMode(path);
            if (!currentMode.HasFlag(OwnerPermissions))
            {
                TrySetPermissions(path, currentMode | OwnerPermissions);
            }
        }
        else
        {
            Directory.CreateDirectory(path);
        }

        if (entry.LastWriteTime is not null || permissions is not null)
        {
            _directories.Add((path, entry.LastWriteTime, permissions));
        }
    }

    private void CreateSymbolicLink(string path, string target)
    {
        if (target.Length is 0 || target.Contains('\0', StringComparison.Ordinal))
            throw new IOException($"The symbolic link '{path}' points to an invalid path, '{target}'.");

        var normalizedTarget = target.Replace('/', Path.DirectorySeparatorChar).Replace('\\', Path.DirectorySeparatorChar);
        if (Path.IsPathRooted(normalizedTarget))
            throw new IOException($"The symbolic link '{path}' points to an absolute path, '{target}'.");

        if (OperatingSystem.IsWindows())
        {
            // As the names of the entries it can point to
            normalizedTarget = ReplaceInvalidWindowsCharacters(normalizedTarget);
        }

        CreateParentDirectory(path);
        EnsureLinkTargetIsUnderRoot(path, normalizedTarget, target);

        var isDirectory = IsLinkToDirectory(path, normalizedTarget);
        if (ExtractedFile.TryGetAttributes(path, out var attributes))
        {
            if (!_overwrite)
                throw new IOException($"The file '{path}' already exists.");

            // EnsureLinkTargetIsUnderRoot relies on it
            if (attributes.HasFlag(FileAttributes.Directory) && !ExtractedFile.IsLink(path, attributes))
                throw new IOException($"The symbolic link '{path}' cannot be extracted, because a directory has the same path.");

            // Ensures that a link can be created (Windows requires a privilege) before deleting the existing file
            var temporaryPath = ExtractedFile.GetTemporaryPath(path);
            CreateSymbolicLink(temporaryPath, normalizedTarget, isDirectory);
            ExtractedFile.DeleteFileOrLink(temporaryPath);
            ExtractedFile.DeleteFileOrLink(path);
        }

        CreateSymbolicLink(path, normalizedTarget, isDirectory);
        if (OperatingSystem.IsWindows() && !isDirectory)
        {
            _fileLinks.Add((path, normalizedTarget));
        }
    }

    private static void CreateSymbolicLink(string path, string target, bool isDirectory)
    {
        if (isDirectory)
        {
            Directory.CreateSymbolicLink(path, target);
        }
        else
        {
            File.CreateSymbolicLink(path, target);
        }
    }

    /// <summary>Windows has links to files and links to directories. The other systems do not make a difference.</summary>
    private static bool IsLinkToDirectory(string path, string target) => OperatingSystem.IsWindows() && Directory.Exists(Path.Join(Path.GetDirectoryName(path), target));

    /// <summary>
    /// Replaces the links to files whose target is a directory that was extracted after them. Their targets do not change, so
    /// the checks done when they were created stay valid.
    /// </summary>
    private void ReplaceLinksToDirectories()
    {
        // A link that points to another link to a directory is known as such once the other one is replaced
        for (var depth = 0; depth < MaxLinkDepth && _fileLinks.Count > 0; depth++)
        {
            var count = _fileLinks.RemoveAll(link =>
            {
                if (!IsLinkToDirectory(link.Path, link.Target))
                    return false;

                // A later entry may have replaced the link
                if (string.Equals(new FileInfo(link.Path).LinkTarget, link.Target, StringComparison.Ordinal))
                {
                    ExtractedFile.DeleteFileOrLink(link.Path);
                    Directory.CreateSymbolicLink(link.Path, link.Target);
                }

                return true;
            });

            if (count is 0)
                break;
        }

        _fileLinks.Clear();
    }

    /// <summary>
    /// Ensures that the target of a symbolic link stays under the root once it is resolved on the file system. A
    /// <c>..</c> goes up from the directory reached before it, which is the parent as text only when that directory is a
    /// real directory: after a link (<c>b</c> to <c>.</c>, then <c>c</c> to <c>b/..</c>), it is the parent of the target
    /// of the link. After a path that does not exist yet, or a file, a later entry could create a link there. So a
    /// <c>..</c> is accepted only while every component before it is an existing directory that is not a link. The
    /// directories are never replaced by links during the extraction, so the check stays valid for the later entries.
    /// The names after a link stay under the root, as every link the archive creates points under the root.
    /// </summary>
    private void EnsureLinkTargetIsUnderRoot(string path, string normalizedTarget, string target)
    {
        // The parent directory exists. The text is changed in place, as a target can have thousands of components.
        var current = new StringBuilder(Path.GetDirectoryName(path));
        if (current.Length > 0 && current[^1] == Path.DirectorySeparatorChar)
        {
            current.Length--;
        }

        var directory = _realDirectories.GetParent(path);
        var isRealDirectory = true;
        foreach (var component in normalizedTarget.Split(Path.DirectorySeparatorChar))
        {
            if (component is "" or ".")
                continue;

            if (component is "..")
            {
                if (!isRealDirectory)
                    throw new IOException($"The symbolic link '{path}' goes up from a link or a path that does not exist, in '{target}'.");

                if (directory.Parent is not { } parent)
                    throw new IOException($"The symbolic link '{path}' points outside of the destination directory, to '{target}'.");

                current.Length -= directory.Name.Length + 1;
                directory = parent;
                continue;
            }

            // The system can change a name (Windows removes the dots and the spaces at its end). The name is normalized under
            // the root and not under the current directory, so that a long target is not copied for each of its names.
            var normalized = Path.GetFullPath(Path.Join(_root, component));
            if (!IsRootOrUnderRoot(normalized))
                throw new IOException($"The symbolic link '{path}' points outside of the destination directory, to '{target}'.");

            if (isRealDirectory && IsUnderRoot(normalized))
            {
                var name = normalized[_rootPrefix.Length..];
                current.Append(Path.DirectorySeparatorChar).Append(name);
                if (_realDirectories.GetChild(directory, name) is { } child)
                {
                    directory = child;
                    continue;
                }

                var childPath = current.ToString();
                isRealDirectory = Directory.Exists(childPath) && new DirectoryInfo(childPath).LinkTarget is null;
                if (isRealDirectory)
                {
                    directory = _realDirectories.AddChild(directory, name);
                }
            }
        }
    }

    private void AddExtractedFile(ArchiveEntry entry, string path)
    {
        if (_extractedFiles is null)
            return;

        if (_entryPathSelector is null)
        {
            _extractedFiles[path] = path;
        }
        else if (!entry.FullName.Contains('\0', StringComparison.Ordinal))
        {
            // This path is only a key: the selector can extract an entry whose name is not valid
            _extractedFiles[GetFullPath(entry.FullName.Replace('/', Path.DirectorySeparatorChar))] = path;
        }
    }

    /// <summary>
    /// Creates a hard link to a file extracted before. Returns <see langword="false"/> when the content of
    /// <paramref name="source"/> must be copied instead: the entry is a copy, the file system does not support the links, or
    /// the file was not created by this extraction (a change of the link would change a file that the caller had before).
    /// </summary>
    private bool TryCreateHardLink(ArchiveEntry entry, string path, string target, out string source)
    {
        source = GetHardLinkSource(entry, target, out var isExtracted);
        EnsurePathLength(source);
        EnsureNoLinkInPath(source, entry.FullName);
        if (new FileInfo(source).LinkTarget is not null)
            throw new IOException($"The hard link '{entry.FullName}' points to the link '{target}'.");

        if (!File.Exists(source))
            throw new IOException($"The hard link '{entry.FullName}' points to '{target}', which is not extracted before it.");

        var exists = ExtractedFile.TryGetAttributes(path, out var attributes);
        if (exists)
        {
            if (!_overwrite)
                throw new IOException($"The file '{path}' already exists.");

            if (attributes.HasFlag(FileAttributes.Directory) && !ExtractedFile.IsLink(path, attributes))
                throw new IOException($"The hard link '{path}' cannot be extracted, because a directory has the same path.");
        }

        if (!isExtracted || entry.IsHardLinkTargetCopied)
            return false;

        // The permissions and the time of the link are the ones of its target: they are the same file
        CreateParentDirectory(path);
        if (!exists)
            return HardLink.TryCreate(path, source);

        var temporaryPath = ExtractedFile.GetTemporaryPath(path);
        if (!HardLink.TryCreate(temporaryPath, source))
            return false;

        try
        {
            if (OperatingSystem.IsWindows() && ExtractedFile.IsLink(path, attributes))
            {
                // Windows does not replace a link to a directory
                ExtractedFile.DeleteFileOrLink(path);
            }

            File.Move(temporaryPath, path, overwrite: true);
        }
        finally
        {
            // On Unix, a rename does nothing when the two paths are already links to the same file
            ExtractedFile.TryDelete(temporaryPath);
        }

        return true;
    }

    private string GetHardLinkSource(ArchiveEntry entry, string target, out bool isExtracted)
    {
        // A name of the archive, as the ones of the entries
        var relative = target.Replace('/', Path.DirectorySeparatorChar).TrimEnd(Path.DirectorySeparatorChar);
        if (relative.Length is 0 || relative.Contains('\0', StringComparison.Ordinal) || Path.IsPathRooted(relative))
            throw new IOException($"The hard link '{entry.FullName}' points to an invalid path, '{target}'.");

        var source = GetFullPath(relative);
        isExtracted = _extractedFiles is not null && _extractedFiles.TryGetValue(source, out _);
        if (_entryPathSelector is not null)
        {
            if (!isExtracted)
                throw new IOException($"The hard link '{entry.FullName}' points to '{target}', which is not extracted before it.");

            return _extractedFiles![source];
        }

        if (!IsUnderRoot(source))
            throw new IOException($"The hard link '{entry.FullName}' points outside of the destination directory, to '{target}'.");

        return source;
    }

    private static FileStream OpenCopySource(string path, bool useAsync) => new(path, FileMode.Open, FileAccess.Read, FileShare.Read, bufferSize: 0, useAsync);

    /// <summary>Gets the target of an existing link that <see cref="ArchiveEntry.ExtractToFile"/> replaces the content of.</summary>
    private static string ResolveLink(string path, bool overwrite)
    {
        if (!overwrite)
            return path;

        // The link is not followed to a device such as a terminal: the device is opened through the link
        var file = new FileInfo(path);
        return file.LinkTarget is null || ExtractedFile.IsDevicePath(path) ? path : file.ResolveLinkTarget(returnFinalTarget: true)!.FullName;
    }

    private static void TrySetPermissions(string path, UnixFileMode permissions)
    {
        if (OperatingSystem.IsWindows())
            return;

        try
        {
            File.SetUnixFileMode(path, permissions);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // A file system that does not support the permissions, or a directory of another user
        }
    }
}
