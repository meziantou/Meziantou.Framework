using System.Runtime.InteropServices;

namespace Meziantou.Framework.WasmEngine.Wasi.Internal;

/// <summary>An open file descriptor of a module.</summary>
internal abstract class WasiFd(ulong rightsBase, ulong rightsInheriting)
{
    public ulong RightsBase { get; set; } = rightsBase;

    public ulong RightsInheriting { get; set; } = rightsInheriting;

    public ushort Flags { get; set; }

    public abstract WasiFileType FileType { get; }

    public bool IsAppend => (Flags & WasiRights.FdFlagAppend) != 0;

    public void Require(ulong rights)
    {
        if ((RightsBase & rights) != rights)
            throw new WasiException(WasiErrno.NotCapable);
    }

    public virtual void Close()
    {
    }
}

/// <summary>A standard stream: the input (0), the output (1) or the error (2). The streams of the host are not closed.</summary>
internal sealed class WasiStreamFd(Stream? stream, bool isInput) : WasiFd(isInput ? WasiRights.StandardInput : WasiRights.StandardOutput, 0)
{
    public Stream? Stream { get; } = stream;

    public bool IsInput { get; } = isInput;

    public override WasiFileType FileType => WasiFileType.CharacterDevice;
}

/// <summary>A regular file of a file system.</summary>
/// <param name="fileSystem">The file system of the file.</param>
/// <param name="path">The canonical path of the file when it was opened, or null when the file system finds an open file from its stream (<see cref="WasiFileSystem.KeepsOpenDirectories"/>).</param>
/// <param name="inode">The serial number of the file when it was opened, or 0 when the file system does not give one.</param>
/// <param name="stream">The open file.</param>
/// <param name="rightsBase">The rights of the descriptor.</param>
/// <param name="rightsInheriting">The inheriting rights of the descriptor.</param>
internal sealed class WasiFileFd(WasiFileSystem fileSystem, string? path, ulong inode, Stream stream, ulong rightsBase, ulong rightsInheriting) : WasiFd(rightsBase, rightsInheriting)
{
    public WasiFileSystem FileSystem { get; } = fileSystem;

    public Stream Stream { get; } = stream;

    /// <summary>The canonical path of the file when it was opened, or null when the file system finds an open file from its stream (<see cref="WasiFileSystem.KeepsOpenDirectories"/>).</summary>
    public string? Path => path;

    public override WasiFileType FileType => WasiFileType.RegularFile;

    /// <summary>Whether each write is flushed to the disk before it returns.</summary>
    public bool IsSynchronized => (Flags & (WasiRights.FdFlagSync | WasiRights.FdFlagDsync | WasiRights.FdFlagRsync)) != 0;

    /// <summary>
    /// Creates the descriptor of a file that <paramref name="entry"/> opened, and closes the file when it fails.
    /// </summary>
    public static WasiFileFd Create(WasiFileSystem fileSystem, in WasiPathEntry entry, Stream stream, ulong rightsBase, ulong rightsInheriting)
    {
        if (fileSystem.KeepsOpenDirectories)
            return new WasiFileFd(fileSystem, path: null, inode: 0, stream, rightsBase, rightsInheriting);

        try
        {
            // The status of the resolution is the one of the file, unless the file was created since
            var inode = (entry.Stat ?? entry.Directory.GetStat(entry.Name))?.Inode ?? 0;
            return new WasiFileFd(fileSystem, entry.GetPath(), inode, stream, rightsBase, rightsInheriting);
        }
        catch
        {
            stream.Dispose();
            throw;
        }
    }

    /// <summary>
    /// Returns the status of the open file. When the file system only knows the paths, a file that the module moved or
    /// deleted has a status without times and without links.
    /// </summary>
    public WasiFileStat GetStat(WasmStore? store)
    {
        if (FileSystem.GetOpenFileStat(Stream) is { } open)
            return open;

        var size = (ulong)Stream.Length;
        using var entry = FindEntry(store);
        return entry is { Stat: { Type: WasiFileType.RegularFile } stat }
            ? stat with { Size = size }
            : new WasiFileStat(WasiFileType.RegularFile, size, DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch) { LinkCount = 0, Inode = inode };
    }

    /// <summary>Changes the times of the open file. When the file system only knows the paths, a file that the module moved or deleted has no entry to change (<see cref="WasiErrno.NoEntry"/>).</summary>
    public void SetTimes(DateTimeOffset? lastAccessTime, DateTimeOffset? lastWriteTime, WasmStore? store)
    {
        if (FileSystem.TrySetOpenFileTimes(Stream, lastAccessTime, lastWriteTime))
            return;

        using var entry = FindEntry(store) ?? throw new WasiException(WasiErrno.NoEntry);
        entry.Directory.SetTimes(entry.Name, lastAccessTime, lastWriteTime);
    }

    /// <summary>
    /// Returns the entry of the file at its path, or null when the module moved or deleted the file: the path then
    /// designates another file, or none, or goes through a symbolic link that replaced a directory.
    /// </summary>
    private WasiPathEntry? FindEntry(WasmStore? store)
    {
        if (path is null)
            return null;

        WasiPathEntry entry;
        try
        {
            entry = WasiPathResolver.OpenCanonicalPath(FileSystem, path, store);
        }
        catch (WasiException ex) when (ex.Errno is WasiErrno.NoEntry or WasiErrno.NotDirectory or WasiErrno.NotCapable)
        {
            return null;
        }

        if (entry.Stat is { } stat && (inode == 0 || stat.Inode == inode))
            return entry;

        entry.Dispose();
        return null;
    }

    /// <summary>Writes the bytes of the file to the disk.</summary>
    public void FlushToDisk() => WasiStreams.FlushToDisk(Stream);

    public override void Close() => Stream.Dispose();
}

/// <summary>A directory of a file system: a preopened directory, or a directory opened by the module.</summary>
/// <remarks>
/// When the file system keeps its directories open (<see cref="WasiFileSystem.KeepsOpenDirectories"/>), the descriptor holds
/// the directory itself: it designates the same directory after the directory is moved. Else it holds the path of the
/// directory, whose entries are checked by each operation, and fails when the path no longer designates the directory.
/// </remarks>
internal sealed class WasiDirectoryFd(WasiFileSystem fileSystem, string path, string? preopenName, ulong rightsBase, ulong rightsInheriting) : WasiFd(rightsBase, rightsInheriting)
{
    // The directory of the descriptor when the file system keeps its directories open, else the root of the file system
    private WasiOpenDirectory? _start;
    private WasiDirectorySnapshot? _snapshot;
    private bool _isClosed;

    public WasiFileSystem FileSystem { get; } = fileSystem;

    /// <summary>The canonical path of the directory when it was opened, for the file systems that do not keep their directories open.</summary>
    public string Path { get; } = path;

    /// <summary>The path of a preopened directory for the module (<c>fd_prestat_dir_name</c>), or null.</summary>
    public string? PreopenName { get; } = preopenName;

    /// <summary>The number of directories from the root of the file system to the directory, when it was opened.</summary>
    public int Depth { get; private init; } = path.Length == 0 ? 0 : path.AsSpan().Count('/') + 1;

    /// <summary>The serial number of the directory when it was opened, or 0 when it is unknown or not needed.</summary>
    public ulong Inode { get; private init; }

    public override WasiFileType FileType => WasiFileType.Directory;

    /// <summary>Opens a directory that a path of <paramref name="parent"/> designates.</summary>
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Reliability", "CA2000:Dispose objects before losing scope", Justification = "The descriptor owns the directory")]
    public static WasiDirectoryFd Open(WasiDirectoryFd parent, in WasiPathEntry entry, ulong rightsBase, ulong rightsInheriting)
    {
        var fileSystem = parent.FileSystem;
        if (!fileSystem.KeepsOpenDirectories)
            return new WasiDirectoryFd(fileSystem, entry.GetPath(), preopenName: null, rightsBase, rightsInheriting) { Inode = entry.Stat?.Inode ?? 0 };

        var depth = parent.Depth + entry.Depth;
        if (depth > WasiPathResolver.MaxDepth)
            throw new WasiException(WasiErrno.NameTooLong);

        WasiOpenDirectory? directory;
        if (entry.Name is null)
        {
            directory = entry.Directory.OpenAgain();
        }
        else
        {
            var errno = entry.Directory.TryOpenDirectory(entry.Name, out directory);
            if (errno != WasiErrno.Success)
                throw new WasiException(errno);
        }

        return new WasiDirectoryFd(fileSystem, path: "", preopenName: null, rightsBase, rightsInheriting) { _start = directory, Depth = depth };
    }

    /// <summary>Returns the directory where the resolution of the paths of the descriptor starts: the directory of the descriptor when the file system keeps its directories open, else the root of the file system. The descriptor owns it.</summary>
    public WasiOpenDirectory GetStart(WasmStore? store)
    {
        if (_isClosed)
            throw new WasiException(WasiErrno.BadFileDescriptor);

        if (_start is { } start)
            return start;

        start = FileSystem.OpenRootDirectory();
        if (Path.Length > 0 && FileSystem.KeepsOpenDirectories)
        {
            try
            {
                foreach (var segment in Path.Split('/'))
                {
                    WasiSleep.CheckInterrupt(store);
                    var errno = start.TryOpenDirectory(segment, out var child);
                    if (errno != WasiErrno.Success)
                        throw new WasiException(errno);

                    start.Dispose();
                    start = child!;
                }
            }
            catch
            {
                start.Dispose();
                throw;
            }
        }

        _start = start;
        return start;
    }

    /// <summary>
    /// Returns the entries of the directory with <c>.</c> and <c>..</c>, sorted by name. The entries are listed when
    /// <paramref name="restart"/> is true, and kept for the next calls: the positions of the entries do not change when the
    /// module adds or deletes files while it lists the directory.
    /// </summary>
    public IReadOnlyList<WasiDirectoryEntry> GetSnapshot(WasiDirectorySnapshots snapshots, bool restart, WasmStore? store)
    {
        if (!restart && _snapshot is { Entries: { } entries })
            return entries;

        snapshots.Remove(_snapshot);
        _snapshot = null;

        using var self = WasiPathResolver.ResolveSelf(this, store);
        var stat = self.GetRequiredStat();
        var list = new List<WasiDirectoryEntry>
        {
            new(".", WasiFileType.Directory, stat.Inode),
            new("..", WasiFileType.Directory, self.Directory.GetParentInode()),
        };
        list.AddRange(self.Directory.EnumerateEntries());
        CollectionsMarshal.AsSpan(list)[2..].Sort(static (left, right) => string.CompareOrdinal(left.Name, right.Name));
        _snapshot = snapshots.Add(list);
        return list;
    }

    public override void Close()
    {
        _isClosed = true;
        _start?.Dispose();
        _start = null;
        _snapshot?.Release();
        _snapshot = null;
    }
}
