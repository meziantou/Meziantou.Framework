using Meziantou.Framework.WasmEngine.Wasi.Internal;

namespace Meziantou.Framework.WasmEngine.Wasi;

/// <summary>A file system whose files are the files of a directory of the disk, which the module cannot leave.</summary>
/// <remarks>
/// <para>
/// WASI resolves the paths of the module before calling the file system: it follows the symbolic links itself, and
/// rejects the paths and the links that leave the directory, the absolute paths and the absolute links. This file system
/// also rejects the names that are not portable on Windows (<c>\</c>, <c>:</c>, <c>*</c>, <c>?</c>, <c>"</c>,
/// <c>&lt;</c>, <c>&gt;</c>, <c>|</c>, the control characters, the reserved names such as <c>CON</c> or <c>NUL</c>, and the
/// names that end with a dot or a space) on Windows.
/// </para>
/// <para>
/// The operating system never follows a symbolic link. Each operation starts from an open directory, opens each directory
/// of the path without following the links, and acts on the last name relative to the last directory it opened: a path
/// whose entries before the last one are not all directories (a link, a junction) fails with
/// <see cref="WasiErrno.NotCapable"/>, as does opening or listing a link. On Windows, Linux and macOS (64-bit processes), a process of the host that replaces
/// a directory with a link during an operation cannot make the operation follow the link either. On the other platforms
/// (the browser, FreeBSD, the 32-bit processes), the operations use the full paths of the files: each directory of a path
/// is checked before the operation, so do not give the module a directory that untrusted processes can change.
/// </para>
/// <para>
/// The module cannot create a link whose target is absolute, or climbs above the directory, nor move a link, or create a
/// hard link to it, in another directory where its target would climb above the directory
/// (<see cref="WasiErrno.NotPermitted"/>). The target is followed from the location of the link, through the other links:
/// each entry before a <c>..</c> must be a directory. This holds when the link is created or moved: the module can later
/// move the directory of the link, or replace a directory of its target with a link, and the programs of the host that
/// follow the link could then leave the directory. Set <see cref="AllowSymbolicLinkCreation"/> to
/// <see langword="false"/> when the programs of the host follow the links of the directory.
/// </para>
/// <para>
/// A context keeps the directory open. On Linux and macOS (64-bit processes), the descriptors of the directories hold the
/// directories themselves, and follow them when they are moved. On the other platforms, they hold paths that are checked
/// at each use: Windows does not let a program rename a directory that has an open directory inside it.
/// </para>
/// <para>
/// The size of the files that the module writes has no limit by default: set <see cref="MaxSize"/> and
/// <see cref="MaxEntryCount"/> for a module that you do not trust.
/// </para>
/// <para>
/// The hard links are supported on Windows (NTFS, ReFS), Linux, macOS and FreeBSD: a hard link never follows a symbolic
/// link, so that the module cannot link a file outside of the directory. The serial numbers of the files (which tell the
/// hard links of a file) and their numbers of links come from the platform on Windows, Linux and macOS.
/// </para>
/// </remarks>
public sealed class WasiHostFileSystem : WasiFileSystem
{
    private readonly string _root;
    private readonly bool _isReadOnly;
    private readonly HostFileSystemBackend _backend;
    private readonly Lock _quotaLock = new();
    private HostQuota? _quota;

    /// <summary>Initializes a new instance of the <see cref="WasiHostFileSystem"/> class.</summary>
    /// <param name="rootDirectory">The directory of the files. It must exist.</param>
    /// <param name="isReadOnly">Whether the module can only read the files.</param>
    /// <exception cref="DirectoryNotFoundException">The directory does not exist.</exception>
    public WasiHostFileSystem(string rootDirectory, bool isReadOnly = false)
        : this(rootDirectory, isReadOnly, HostFileSystemBackend.Default)
    {
    }

    internal WasiHostFileSystem(string rootDirectory, bool isReadOnly, HostFileSystemBackend backend)
    {
        ArgumentException.ThrowIfNullOrEmpty(rootDirectory);
        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(rootDirectory));
        if (!Directory.Exists(root))
            throw new DirectoryNotFoundException("The directory '" + rootDirectory + "' does not exist");

        _root = root;
        _isReadOnly = isReadOnly;
        _backend = backend;
    }

    /// <summary>Gets the full path of the directory of the files.</summary>
    public string RootDirectory => _root;

    /// <inheritdoc/>
    public override bool IsReadOnly => _isReadOnly;

    /// <summary>
    /// Gets a value indicating whether the module can create symbolic links. When <see langword="false"/>, creating a link
    /// fails with <see cref="WasiErrno.NotSupported"/>; WASI still follows the links that the directory holds. The default
    /// value is <see langword="true"/>.
    /// </summary>
    /// <remarks>
    /// WASI never lets the module leave the directory through a link, but the programs of the host follow the links
    /// themselves. The module cannot create a link that leaves the directory, but it can later move the directory of a link,
    /// or replace a directory of its target, so that the target of the link is outside of the directory. Disable the creation of the links when the
    /// programs of the host read the directory and follow its links.
    /// </remarks>
    public bool AllowSymbolicLinkCreation { get; init; } = true;

    /// <summary>
    /// Gets the maximum number of bytes that the module can add to the directory: a write, a truncation or a new symbolic
    /// link beyond fails with <see cref="WasiErrno.NoSpace"/>. The default is <see cref="long.MaxValue"/>: no limit. Set it
    /// (and <see cref="MaxEntryCount"/>) for a module that you do not trust, or give it a directory of a volume that has a
    /// quota: else the module can fill the disk.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The limit applies to the sizes of the files that grow through this object, whatever the module: the files that the
    /// directory already holds do not count, and the bytes of the files that the module deletes or truncates are given
    /// back. The bytes of a deleted file are given back once it is closed, and those of a file with several hard links once
    /// the last one is deleted. A sparse file counts for its whole size.
    /// </para>
    /// <para>The space that the file system of the machine uses for the directories and the names is not counted: limit it with <see cref="MaxEntryCount"/>.</para>
    /// </remarks>
    /// <exception cref="ArgumentOutOfRangeException">The value is negative.</exception>
    public long MaxSize
    {
        get;
        init
        {
            ArgumentOutOfRangeException.ThrowIfNegative(value);
            field = value;
        }
    } = long.MaxValue;

    /// <summary>
    /// Gets the maximum number of entries that the module can add to the directory (the files, the directories, the symbolic
    /// links and the hard links): a new entry beyond fails with <see cref="WasiErrno.NoSpace"/>. The default is
    /// <see cref="int.MaxValue"/>: no limit. Set it with <see cref="MaxSize"/> for a module that you do not trust.
    /// </summary>
    /// <remarks>The entries that the directory already holds do not count, and an entry that the module deletes is given back.</remarks>
    /// <exception cref="ArgumentOutOfRangeException">The value is negative.</exception>
    public int MaxEntryCount
    {
        get;
        init
        {
            ArgumentOutOfRangeException.ThrowIfNegative(value);
            field = value;
        }
    } = int.MaxValue;

    /// <summary>The bytes and the entries that the module added, or null when they have no limit.</summary>
    private HostQuota? Quota
    {
        get
        {
            if (MaxSize == long.MaxValue && MaxEntryCount == int.MaxValue)
                return null;

            lock (_quotaLock)
            {
                return _quota ??= new HostQuota(MaxSize, MaxEntryCount);
            }
        }
    }

    internal override bool KeepsOpenDirectories => _backend.KeepsOpenDirectories;

    internal override WasiOpenDirectory OpenRootDirectory() => new OpenDirectory(this, _backend.OpenRoot(_root), parent: null, name: "");

    internal override WasiFileStat? GetOpenFileStat(Stream stream) => _backend.GetStat(GetFileStream(stream));

    internal override bool TrySetOpenFileTimes(Stream stream, DateTimeOffset? lastAccessTime, DateTimeOffset? lastWriteTime) => _backend.TrySetTimes(GetFileStream(stream), lastAccessTime, lastWriteTime);

    private static FileStream GetFileStream(Stream stream) => (FileStream)(stream is QuotaFileStream quota ? quota.InnerStream : stream);

    private void ThrowIfReadOnly()
    {
        if (_isReadOnly)
            throw new WasiException(WasiErrno.ReadOnlyFileSystem);
    }

    /// <summary>
    /// Opens the directory of the last entry of a canonical path, after checking its names: the root, then each directory
    /// of the path without following the links. The name is null for the root.
    /// </summary>
    /// <exception cref="WasiException">An entry before the last one does not exist (<see cref="WasiErrno.NoEntry"/>), is not a directory (<see cref="WasiErrno.NotDirectory"/>), or is a link (<see cref="WasiErrno.NotCapable"/>).</exception>
    private Entry Open(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        if (path.Length == 0)
            return new Entry(_backend.OpenRoot(_root), Name: null);

        var segments = path.Split('/');
        foreach (var segment in segments)
        {
            ValidateName(segment);
        }

        var directory = _backend.OpenRoot(_root);
        try
        {
            for (var i = 0; i < segments.Length - 1; i++)
            {
                var child = _backend.OpenDirectory(directory, segments[i]);
                directory.Dispose();
                directory = child;
            }
        }
        catch
        {
            directory.Dispose();
            throw;
        }

        return new Entry(directory, segments[^1]);
    }

    /// <summary>Opens the directory of the last entry of a path as <see cref="Open"/>, or returns null when an entry before the last one does not exist or is not a directory.</summary>
    private Entry? TryOpen(string path)
    {
        try
        {
            return Open(path);
        }
        catch (WasiException ex) when (ex.Errno is WasiErrno.NoEntry or WasiErrno.NotDirectory)
        {
            return null;
        }
    }

    private static void ValidateName(string name)
    {
        if (name.Length is 0 or > 255 || name is "." or "..")
            throw new WasiException(name.Length > 255 ? WasiErrno.NameTooLong : WasiErrno.InvalidArgument);

        if (name.Contains('\0', StringComparison.Ordinal))
            throw new WasiException(WasiErrno.InvalidArgument);

        if (!OperatingSystem.IsWindows())
            return;

        foreach (var c in name)
        {
            if (c < 32 || c is '\\' or ':' or '*' or '?' or '"' or '<' or '>' or '|')
                throw new WasiException(WasiErrno.InvalidArgument);
        }

        // Windows removes the trailing dots and spaces, and gives the reserved names (with any extension) to devices
        if (name[^1] is '.' or ' ')
            throw new WasiException(WasiErrno.InvalidArgument);

        var stem = name.AsSpan();
        var dot = stem.IndexOf('.');
        if (dot >= 0)
        {
            stem = stem[..dot];
        }

        stem = stem.TrimEnd(' ');
        if (stem.Equals("CON", StringComparison.OrdinalIgnoreCase) || stem.Equals("PRN", StringComparison.OrdinalIgnoreCase) || stem.Equals("AUX", StringComparison.OrdinalIgnoreCase) || stem.Equals("NUL", StringComparison.OrdinalIgnoreCase) ||
            stem.Equals("CONIN$", StringComparison.OrdinalIgnoreCase) || stem.Equals("CONOUT$", StringComparison.OrdinalIgnoreCase) ||
            (stem.Length == 4 && (stem.StartsWith("COM", StringComparison.OrdinalIgnoreCase) || stem.StartsWith("LPT", StringComparison.OrdinalIgnoreCase)) && (char.IsAsciiDigit(stem[3]) || stem[3] is '\u00B9' or '\u00B2' or '\u00B3')))
        {
            throw new WasiException(WasiErrno.InvalidArgument);
        }
    }

    private static char[] HostSeparators { get; } = OperatingSystem.IsWindows() ? ['\\', '/'] : ['/'];

    /// <summary>
    /// Throws when a link of a directory climbs above the root: its target, followed from the directory by a program of the
    /// host, leaves the root, or can leave it once the module creates an entry that does not exist.
    /// </summary>
    /// <param name="directory">The directory of the link.</param>
    /// <param name="path">The canonical path of the directory of the link when the directories do not stay open, else null.</param>
    /// <param name="hostTarget">The relative target of the link, with the separators of the platform.</param>
    /// <param name="store">The store whose interruption is checked.</param>
    private void ThrowIfLinkLeavesRoot(HostDirectory directory, string? path, string hostTarget, WasmStore? store)
    {
        var segments = hostTarget.Split(HostSeparators, StringSplitOptions.RemoveEmptyEntries);
        var last = Array.LastIndexOf(segments, "..");
        if (last < 0)
            return;

        // The '..' are counted first: some programs, and Windows, remove 'a/..' from a path without looking at 'a'
        var depth = 0;
        var climbed = 0;
        foreach (var segment in segments.AsSpan(0, last + 1))
        {
            if (segment == ".")
                continue;

            depth += segment == ".." ? -1 : 1;
            climbed = Math.Max(climbed, -depth);
        }

        try
        {
            using var start = path is null ? new OpenDirectory(this, directory, parent: null, name: "", ownsHandle: false) : new OpenDirectory(this, _backend.OpenRoot(_root), parent: null, name: "");
            if (climbed > 0)
            {
                var parents = new string[climbed];
                Array.Fill(parents, "..");
                WasiPathResolver.FollowParents(start, path, parents, store);
            }

            // A segment before a '..' can be a link, whose parent is not the directory of the link, or not exist: a link can
            // be created there later. The segments are followed as the platform does
            WasiPathResolver.FollowParents(start, path, segments.AsSpan(0, last + 1), store);
        }
        catch (WasiException ex) when (ex.Errno is WasiErrno.NotCapable or WasiErrno.NoEntry or WasiErrno.NotDirectory or WasiErrno.Loop or WasiErrno.NameTooLong or WasiErrno.InvalidArgument)
        {
            throw new WasiException(WasiErrno.NotPermitted);
        }
    }

    /// <summary>Checks a link that is moved or linked to another directory, where its relative target designates another file (<see cref="ThrowIfLinkLeavesRoot"/>).</summary>
    private void ThrowIfMovedLinkLeavesRoot(HostDirectory sourceDirectory, string sourceName, HostDirectory directory, string? path, WasmStore? store)
    {
        if (_backend.GetStat(sourceDirectory, name: null) is { Inode: not 0 and var source } && _backend.GetStat(directory, name: null) is { } destination && destination.Inode == source)
            return;

        var target = _backend.ReadSymbolicLink(sourceDirectory, sourceName);
        if (!Path.IsPathRooted(target))
        {
            ThrowIfLinkLeavesRoot(directory, path, target, store);
        }
    }

    /// <summary>Returns whether the target of a link to create is a directory, without following the links: Windows has distinct links for the files and the directories.</summary>
    /// <param name="directoryPath">The canonical path of the directory of the link.</param>
    /// <param name="target">The target of the link.</param>
    private bool IsDirectoryTarget(string directoryPath, string target)
    {
        var segments = new List<string>(directoryPath.Split('/', StringSplitOptions.RemoveEmptyEntries));
        foreach (var segment in target.Split('/'))
        {
            if (segment is "" or ".")
                continue;

            if (segment == "..")
            {
                if (segments.Count == 0)
                    return false;

                segments.RemoveAt(segments.Count - 1);
            }
            else
            {
                segments.Add(segment);
            }
        }

        try
        {
            return GetStat(string.Join('/', segments)) is { Type: WasiFileType.Directory };
        }
        catch (WasiException)
        {
            return false;
        }
    }

    /// <summary>The path of the directory of an entry, for the backends that cannot open the parent of a directory; else null.</summary>
    private string? GetDirectoryPath(string path) => _backend.KeepsOpenDirectories ? null : WasiPaths.GetParent(path);

    /// <inheritdoc/>
    public override WasiFileStat? GetStat(string path)
    {
        if (TryOpen(path) is not { } entry)
            return null;

        using (entry)
        {
            return _backend.GetStat(entry.Directory, entry.Name);
        }
    }

    /// <inheritdoc/>
    public override string ReadSymbolicLink(string path)
    {
        using var entry = Open(path);
        if (entry.Name is null)
            throw new WasiException(WasiErrno.InvalidArgument);

        return ReadSymbolicLink(entry.Directory, entry.Name);
    }

    private string ReadSymbolicLink(HostDirectory directory, string name)
    {
        var target = _backend.ReadSymbolicLink(directory, name);

        // An absolute target (C:\, \\server\share, /) starts with '/': WASI does not follow it
        var rooted = Path.IsPathRooted(target);
        if (OperatingSystem.IsWindows())
        {
            target = target.Replace('\\', '/');
        }

        return rooted && target is not ['/', ..] ? "/" + target : target;
    }

    /// <inheritdoc/>
    public override Stream OpenFile(string path, FileMode mode, FileAccess access)
    {
        using var entry = Open(path);
        return OpenFile(entry.Directory, entry.Name, mode, access);
    }

    private Stream OpenFile(HostDirectory directory, string? name, FileMode mode, FileAccess access)
    {
        if (_isReadOnly && (access.HasFlag(FileAccess.Write) || mode is FileMode.Create or FileMode.CreateNew or FileMode.Truncate or FileMode.Append || (mode is FileMode.OpenOrCreate && (name is null || _backend.GetStat(directory, name) is null))))
            throw new WasiException(WasiErrno.ReadOnlyFileSystem);

        if (name is null)
            throw new WasiException(WasiErrno.IsDirectory);

        return Quota is { } quota ? quota.OpenFile(_backend, directory, name, mode, access) : _backend.OpenFile(directory, name, mode, access);
    }

    /// <inheritdoc/>
    public override IEnumerable<WasiDirectoryEntry> EnumerateDirectory(string path)
    {
        using var entry = Open(path);
        return _backend.EnumerateDirectory(entry.Directory, entry.Name);
    }

    /// <inheritdoc/>
    public override void CreateDirectory(string path)
    {
        ThrowIfReadOnly();
        using var entry = Open(path);
        if (entry.Name is null)
            throw new WasiException(WasiErrno.Exists);

        CreateDirectory(entry.Directory, entry.Name);
    }

    private void CreateDirectory(HostDirectory directory, string name)
    {
        ThrowIfReadOnly();
        AddEntry(0, (Backend: _backend, directory, name), static state => state.Backend.CreateDirectory(state.directory, state.name));
    }

    /// <summary>Creates an entry, which counts in the quota with <paramref name="bytes"/> bytes when the creation succeeds.</summary>
    private void AddEntry<TState>(long bytes, TState state, Action<TState> create)
    {
        if (Quota is not { } quota)
        {
            create(state);
            return;
        }

        quota.AddEntry(bytes);
        try
        {
            create(state);
        }
        catch
        {
            quota.RemoveEntry(bytes);
            throw;
        }
    }

    /// <inheritdoc/>
    public override void DeleteDirectory(string path)
    {
        ThrowIfReadOnly();
        using var entry = Open(path);
        if (entry.Name is null)
            throw new WasiException(WasiErrno.Busy);

        DeleteDirectory(entry.Directory, entry.Name);
    }

    private void DeleteDirectory(HostDirectory directory, string name)
    {
        ThrowIfReadOnly();
        _backend.DeleteDirectory(directory, name);
        Quota?.RemoveEntry(0);
    }

    /// <inheritdoc/>
    public override void DeleteFile(string path)
    {
        ThrowIfReadOnly();
        using var entry = Open(path);
        if (entry.Name is null)
            throw new WasiException(WasiErrno.IsDirectory);

        DeleteFile(entry.Directory, entry.Name);
    }

    private void DeleteFile(HostDirectory directory, string name)
    {
        ThrowIfReadOnly();
        if (Quota is not { } quota)
        {
            _backend.DeleteFile(directory, name);
            return;
        }

        var stat = _backend.GetStat(directory, name);
        _backend.DeleteFile(directory, name);
        quota.RemoveDeletedFile(stat, _backend.ReportsLinks);
    }

    /// <inheritdoc/>
    public override void Move(string sourcePath, string destinationPath) => Move(sourcePath, destinationPath, replace: false);

    /// <inheritdoc/>
    public override void Replace(string sourcePath, string destinationPath) => Move(sourcePath, destinationPath, replace: true);

    private void Move(string sourcePath, string destinationPath, bool replace)
    {
        ThrowIfReadOnly();
        using var source = Open(sourcePath);
        using var destination = Open(destinationPath);
        if (source.Name is null)
            throw new WasiException(WasiErrno.Busy);

        if (destination.Name is null)
            throw new WasiException(replace ? WasiErrno.IsDirectory : WasiErrno.Exists);

        Move(source.Directory, source.Name, destination.Directory, GetDirectoryPath(destinationPath), destination.Name, replace, store: null);
    }

    private void Move(HostDirectory sourceDirectory, string sourceName, HostDirectory destinationDirectory, string? destinationDirectoryPath, string destinationName, bool replace, WasmStore? store)
    {
        ThrowIfReadOnly();
        var stat = _backend.GetStat(sourceDirectory, sourceName) ?? throw new WasiException(WasiErrno.NoEntry);
        WasiFileStat? replaced = null;
        if (replace)
        {
            replaced = _backend.GetStat(destinationDirectory, destinationName);
            if (replaced is { } existing && (existing.Type == WasiFileType.Directory) != (stat.Type == WasiFileType.Directory))
                throw new WasiException(existing.Type == WasiFileType.Directory ? WasiErrno.IsDirectory : WasiErrno.NotDirectory);
        }

        // A relative link means another file in another directory: its target must not climb above the root from there
        if (stat.Type == WasiFileType.SymbolicLink)
        {
            ThrowIfMovedLinkLeavesRoot(sourceDirectory, sourceName, destinationDirectory, destinationDirectoryPath, store);
        }

        if (stat.Type == WasiFileType.Directory && replaced is { } directory && !IsSameFile(directory, stat))
        {
            _backend.ReplaceDirectory(sourceDirectory, sourceName, destinationDirectory, destinationName);
        }
        else
        {
            _backend.Move(sourceDirectory, sourceName, destinationDirectory, destinationName, replace);
        }

        if (replaced is not null && !IsSameFile(replaced.Value, stat) && Quota is { } quota)
        {
            quota.RemoveDeletedFile(replaced, _backend.ReportsLinks);
        }

        static bool IsSameFile(WasiFileStat left, WasiFileStat right) => left.Inode != 0 && left.Inode == right.Inode;
    }

    /// <inheritdoc/>
    public override void SetTimes(string path, DateTimeOffset? lastAccessTime, DateTimeOffset? lastWriteTime)
    {
        ThrowIfReadOnly();
        using var entry = Open(path);
        _backend.SetTimes(entry.Directory, entry.Name, lastAccessTime, lastWriteTime);
    }

    /// <inheritdoc/>
    public override void CreateSymbolicLink(string path, string target)
    {
        ArgumentNullException.ThrowIfNull(target);
        ThrowIfReadOnly();
        if (!AllowSymbolicLinkCreation)
            throw new WasiException(WasiErrno.NotSupported);

        using var entry = Open(path);
        if (entry.Name is null)
            throw new WasiException(WasiErrno.Exists);

        CreateSymbolicLink(entry.Directory, GetDirectoryPath(path), entry.Name, target, store: null);
    }

    private void CreateSymbolicLink(HostDirectory directory, string? directoryPath, string name, string target, WasmStore? store)
    {
        ThrowIfReadOnly();
        if (!AllowSymbolicLinkCreation)
            throw new WasiException(WasiErrno.NotSupported);

        if (_backend.GetStat(directory, name) is not null)
            throw new WasiException(WasiErrno.Exists);

        var hostTarget = OperatingSystem.IsWindows() ? target.Replace('/', '\\') : target;

        // The links are relative: an absolute target (a drive, a share, a path from the root) designates a file outside
        // of the directory for the programs of the host that follow the link. Nor can the '..' of the target climb above
        // the root, from the directory of the link
        if (Path.IsPathRooted(hostTarget) || (OperatingSystem.IsWindows() && hostTarget.Contains(':', StringComparison.Ordinal)))
            throw new WasiException(WasiErrno.NotPermitted);

        ThrowIfLinkLeavesRoot(directory, directoryPath, hostTarget, store);
        var isDirectory = OperatingSystem.IsWindows() && directoryPath is not null && IsDirectoryTarget(directoryPath, target);
        AddEntry(
            System.Text.Encoding.UTF8.GetByteCount(target),
            (Backend: _backend, directory, name, hostTarget, isDirectory),
            static state => state.Backend.CreateSymbolicLink(state.directory, state.name, state.hostTarget, state.isDirectory));
    }

    /// <inheritdoc/>
    public override void CreateHardLink(string path, string existingPath)
    {
        ThrowIfReadOnly();
        using var entry = Open(path);
        using var existing = Open(existingPath);
        if (existing.Name is null)
            throw new WasiException(WasiErrno.NotPermitted);

        if (entry.Name is null)
            throw new WasiException(WasiErrno.Exists);

        CreateHardLink(entry.Directory, GetDirectoryPath(path), entry.Name, existing.Directory, existing.Name, store: null);
    }

    private void CreateHardLink(HostDirectory directory, string? directoryPath, string name, HostDirectory existingDirectory, string existingName, WasmStore? store)
    {
        ThrowIfReadOnly();
        var stat = _backend.GetStat(existingDirectory, existingName) ?? throw new WasiException(WasiErrno.NoEntry);
        if (stat.Type == WasiFileType.Directory)
            throw new WasiException(WasiErrno.NotPermitted);

        if (_backend.GetStat(directory, name) is not null)
            throw new WasiException(WasiErrno.Exists);

        // A hard link to a symbolic link is the same link in another directory
        if (stat.Type == WasiFileType.SymbolicLink)
        {
            ThrowIfMovedLinkLeavesRoot(existingDirectory, existingName, directory, directoryPath, store);
        }

        AddEntry(
            0,
            (Backend: _backend, directory, name, existingDirectory, existingName),
            static state => state.Backend.CreateHardLink(state.directory, state.name, state.existingDirectory, state.existingName));
    }

    /// <summary>An open directory and the name of an entry of it, or null for the directory itself.</summary>
    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Auto)]
    private readonly record struct Entry(HostDirectory Directory, string? Name) : IDisposable
    {
        public void Dispose() => Directory.Dispose();
    }

    /// <summary>A directory that was opened from the root, directory by directory, without following a link.</summary>
    /// <param name="fileSystem">The file system.</param>
    /// <param name="handle">The directory.</param>
    /// <param name="parent">The parent of the directory when the backend cannot open it from the directory (its path is then needed), else null.</param>
    /// <param name="name">The name of the directory in its parent.</param>
    /// <param name="ownsHandle">Whether the object disposes the directory.</param>
    private sealed class OpenDirectory(WasiHostFileSystem fileSystem, HostDirectory handle, OpenDirectory? parent, string name, bool ownsHandle = true) : WasiOpenDirectory
    {
        private HostFileSystemBackend Backend => fileSystem._backend;

        private HostDirectory Handle => handle;

        /// <summary>The canonical path of the directory, or null when the backend can open its parent.</summary>
        private string? GetPath()
        {
            if (Backend.KeepsOpenDirectories)
                return null;

            var names = new List<string>();
            var current = this;
            while (current.Parent is { } next)
            {
                names.Add(current.Name);
                current = next;
            }

            names.Reverse();
            return string.Join('/', names);
        }

        private OpenDirectory? Parent => parent;

        private string Name => name;

        public override WasiFileStat? GetStat(string? name)
        {
            if (name is not null)
            {
                ValidateName(name);
            }

            return Backend.GetStat(handle, name);
        }

        public override WasiErrno TryOpenDirectory(string name, out WasiOpenDirectory? directory)
        {
            ValidateName(name);
            var child = Backend.TryOpenDirectory(handle, name, out var errno);
            directory = child is null ? null : new OpenDirectory(fileSystem, child, Backend.KeepsOpenDirectories ? null : this, name);
            return errno;
        }

        public override WasiOpenDirectory OpenAgain() => new OpenDirectory(fileSystem, Backend.OpenAgain(handle), parent, name);

        public override WasiOpenDirectory? OpenParent()
        {
            var parentHandle = Backend.OpenParent(handle);
            return parentHandle is null ? null : new OpenDirectory(fileSystem, parentHandle, parent: null, name: "");
        }

        public override ulong GetParentInode()
        {
            // The parent of this object can be closed
            if (GetPath() is { } path)
            {
                using var entry = fileSystem.Open(path);
                return Backend.GetStat(entry.Directory, name: null)?.Inode ?? 0;
            }

            using var parentHandle = Backend.OpenParent(handle);
            return Backend.GetStat(parentHandle ?? handle, name: null)?.Inode ?? 0;
        }

        public override string ReadSymbolicLink(string name)
        {
            ValidateName(name);
            return fileSystem.ReadSymbolicLink(handle, name);
        }

        public override Stream OpenFile(string name, FileMode mode, FileAccess access)
        {
            ValidateName(name);
            return fileSystem.OpenFile(handle, name, mode, access);
        }

        public override IEnumerable<WasiDirectoryEntry> EnumerateEntries() => Backend.EnumerateDirectory(handle, name: null);

        public override bool IsEmptyDirectory(string name)
        {
            ValidateName(name);
            return Backend.IsEmptyDirectory(handle, name);
        }

        public override void CreateDirectory(string name)
        {
            ValidateName(name);
            fileSystem.CreateDirectory(handle, name);
        }

        public override void DeleteDirectory(string name)
        {
            ValidateName(name);
            fileSystem.DeleteDirectory(handle, name);
        }

        public override void DeleteFile(string name)
        {
            ValidateName(name);
            fileSystem.DeleteFile(handle, name);
        }

        public override void Move(string name, WasiOpenDirectory destination, string destinationName, bool replace, WasmStore? store)
        {
            ValidateName(name);
            ValidateName(destinationName);
            var destinationDirectory = (OpenDirectory)destination;
            fileSystem.Move(handle, name, destinationDirectory.Handle, destinationDirectory.GetPath(), destinationName, replace, store);
        }

        public override void SetTimes(string? name, DateTimeOffset? lastAccessTime, DateTimeOffset? lastWriteTime)
        {
            if (name is not null)
            {
                ValidateName(name);
            }

            fileSystem.ThrowIfReadOnly();
            Backend.SetTimes(handle, name, lastAccessTime, lastWriteTime);
        }

        public override void CreateSymbolicLink(string name, string target, WasmStore? store)
        {
            ValidateName(name);
            fileSystem.CreateSymbolicLink(handle, GetPath(), name, target, store);
        }

        public override void CreateHardLink(string name, WasiOpenDirectory existingDirectory, string existingName, WasmStore? store)
        {
            ValidateName(name);
            ValidateName(existingName);
            fileSystem.CreateHardLink(handle, GetPath(), name, ((OpenDirectory)existingDirectory).Handle, existingName, store);
        }

        public override void Dispose()
        {
            if (ownsHandle)
            {
                handle.Dispose();
            }

            base.Dispose();
        }
    }
}
