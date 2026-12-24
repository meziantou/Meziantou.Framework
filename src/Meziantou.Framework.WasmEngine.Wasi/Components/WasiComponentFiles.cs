using Meziantou.Framework.WasmEngine.Wasi.Internal;

namespace Meziantou.Framework.WasmEngine.Wasi.Components;

/// <summary>The limits of the files of a component, and what counts towards them: the descriptors that the component opened, and the directories that it lists.</summary>
internal sealed class WasiComponentFileLimits(int maxOpenFiles, int maxTransferSize)
{
    private int _openFiles;
    private long _listingSize;

    /// <summary>The largest number of bytes that a call reads or writes (see <see cref="WasiOptions.MaxTransferSize"/>).</summary>
    public int MaxTransferSize { get; } = maxTransferSize;

    /// <summary>The number of descriptors that the component opened and did not close.</summary>
    public int OpenFileCount => _openFiles;

    /// <summary>The approximate number of bytes of the lists of entries that the component reads.</summary>
    public long ListingSize => _listingSize;

    /// <summary>Counts a descriptor, or fails with <see cref="WasiErrno.TooManyOpenFiles"/>.</summary>
    public void AddOpenFile()
    {
        if (_openFiles >= maxOpenFiles)
            throw new WasiException(WasiErrno.TooManyOpenFiles);

        _openFiles++;
    }

    public void RemoveOpenFile() => _openFiles--;

    /// <summary>Counts the entries of a directory. A single list can be larger than the limit: the component needs it to read a large directory.</summary>
    public void AddListing(long size)
    {
        if (_listingSize > 0 && _listingSize + size > WasiDirectorySnapshots.MaxSize)
            throw new WasiException(WasiErrno.NoMemory);

        _listingSize += size;
    }

    public void RemoveListing(long size) => _listingSize -= size;
}

/// <summary>The entries of a directory, read once: the component can add and delete files while it reads them.</summary>
internal sealed class WasiDirectoryListing : IDisposable
{
    private readonly WasiComponentFileLimits _limits;
    private readonly long _size;
    private IReadOnlyList<WasiDirectoryEntry> _entries;
    private int _index;

    public WasiDirectoryListing(WasiComponentFileLimits limits, IReadOnlyList<WasiDirectoryEntry> entries)
    {
        _size = WasiDirectorySnapshots.GetSize(entries);
        limits.AddListing(_size);
        _limits = limits;
        _entries = entries;
    }

    public WasiDirectoryEntry? Next() => _index < _entries.Count ? _entries[_index++] : null;

    public void Dispose()
    {
        if (_entries.Count > 0)
        {
            _limits.RemoveListing(_size);
            _entries = [];
        }
    }
}

/// <summary>A descriptor of WASI 0.2 and 0.3 (<c>wasi:filesystem/types.descriptor</c>): a file or a directory of a file system.</summary>
internal sealed class WasiFileDescriptor
{
    private readonly WasiFd _entry;
    private readonly WasiComponentFileLimits _limits;
    private readonly CancellationToken _storeDisposed;
    private readonly CancellationTokenRegistration _storeDisposedRegistration;

    /// <summary>Creates the descriptor of a directory of a file system, given by its canonical path, with the default limits.</summary>
    public WasiFileDescriptor(WasiFileSystem fileSystem, string path, bool isDirectory, Stream? stream, bool canRead, bool canWrite, bool canMutate)
        : this(CreateEntry(fileSystem, path, isDirectory, stream), canRead, canWrite, canMutate, new WasiComponentFileLimits(WasiOptions.DefaultMaxOpenFiles, WasiOptions.DefaultMaxTransferSize), store: null, storeDisposed: CancellationToken.None)
    {
        _limits.AddOpenFile();
    }

    private WasiFileDescriptor(WasiFd entry, bool canRead, bool canWrite, bool canMutate, WasiComponentFileLimits limits, WasmStore? store, CancellationToken storeDisposed)
    {
        _entry = entry;
        CanRead = canRead;
        CanWrite = canWrite;
        CanMutate = canMutate;
        _limits = limits;
        Store = store;

        // The components often keep their descriptors until their end: the store closes those that they did not drop
        _storeDisposed = storeDisposed;
        _storeDisposedRegistration = storeDisposed.Register(static descriptor => ((WasiFileDescriptor)descriptor!).Close(), this);
    }

    private static WasiDirectoryFd CreateEntry(WasiFileSystem fileSystem, string path, bool isDirectory, Stream? stream)
    {
        if (!isDirectory || stream is not null)
            throw new ArgumentException("The descriptor of a file is opened from the descriptor of a directory", nameof(isDirectory));

        return new WasiDirectoryFd(fileSystem, path, preopenName: null, WasiRights.Directory, WasiRights.DirectoryInheriting);
    }

    /// <summary>Creates the descriptor of the root of a file system, which counts as an open file.</summary>
    public static WasiFileDescriptor CreatePreopened(WasiFileSystem fileSystem, WasiComponentFileLimits limits, WasmStore? store, CancellationToken storeDisposed = default)
    {
        limits.AddOpenFile();
        var directory = new WasiDirectoryFd(fileSystem, "", preopenName: null, WasiRights.Directory, WasiRights.DirectoryInheriting);
        return new WasiFileDescriptor(directory, canRead: true, canWrite: false, canMutate: !fileSystem.IsReadOnly, limits, store, storeDisposed);
    }

    /// <summary>Creates the descriptor of an entry that was opened from the descriptor, and counted by <see cref="WasiComponentFileLimits.AddOpenFile"/>.</summary>
    public WasiFileDescriptor CreateOpened(WasiFd entry, bool canRead, bool canWrite, bool canMutate) => new(entry, canRead, canWrite, canMutate, _limits, Store, _storeDisposed);

    public WasiFileSystem FileSystem => _entry is WasiDirectoryFd directory ? directory.FileSystem : ((WasiFileFd)_entry).FileSystem;

    public bool IsDirectory => _entry is WasiDirectoryFd;

    public Stream? Stream => (_entry as WasiFileFd)?.Stream;

    /// <summary>The canonical path of the file or of the directory when it was opened, or null when the file system keeps its directories open (<see cref="WasiFileSystem.KeepsOpenDirectories"/>).</summary>
    public string? Path => FileSystem.KeepsOpenDirectories ? null : _entry is WasiDirectoryFd directory ? directory.Path : ((WasiFileFd)_entry).Path;

    public bool CanRead { get; }

    public bool CanWrite { get; }

    public bool CanMutate { get; }

    /// <summary>The flags of the synchronized writes of the descriptor (<see cref="WasiRights.FdFlagSync"/>, ...).</summary>
    public ushort SyncFlags => _entry.Flags;

    /// <summary>Whether each write is flushed to the disk before it returns.</summary>
    public bool IsSynchronized => _entry is WasiFileFd { IsSynchronized: true };

    public WasiComponentFileLimits Limits => _limits;

    /// <summary>The store of the component, whose interruption the long operations check, or null.</summary>
    public WasmStore? Store { get; }

    public bool IsClosed { get; private set; }

    public WasiDirectoryFd AsDirectory() => _entry as WasiDirectoryFd ?? throw new WasiException(WasiErrno.NotDirectory);

    public WasiFileFd AsFile() => _entry as WasiFileFd ?? throw new WasiException(WasiErrno.IsDirectory);

    public Stream GetStream() => AsFile().Stream;

    public void Close()
    {
        if (IsClosed)
            return;

        IsClosed = true;
        _storeDisposedRegistration.Dispose();
        _entry.Close();
        _limits.RemoveOpenFile();
    }
}

/// <summary>The operations of the file systems of WASI 0.2 and 0.3: they throw a <see cref="WasiException"/> for the errors.</summary>
internal static class WasiComponentFiles
{
    /// <summary>The name of the case of <c>error-code</c> of an error.</summary>
    public static string GetErrorCode(WasiErrno errno) => errno switch
    {
        WasiErrno.AccessDenied => "access",
        WasiErrno.Again => "would-block",
        WasiErrno.Already => "already",
        WasiErrno.BadFileDescriptor => "bad-descriptor",
        WasiErrno.Busy => "busy",
        WasiErrno.Deadlock => "deadlock",
        WasiErrno.DiskQuota => "quota",
        WasiErrno.Exists => "exist",
        WasiErrno.FileTooLarge => "file-too-large",
        WasiErrno.IllegalByteSequence => "illegal-byte-sequence",
        WasiErrno.InProgress => "in-progress",
        WasiErrno.Interrupted => "interrupted",
        WasiErrno.InvalidArgument => "invalid",
        WasiErrno.IsDirectory => "is-directory",
        WasiErrno.Loop => "loop",
        WasiErrno.TooManyLinks => "too-many-links",
        WasiErrno.MessageTooLarge => "message-size",
        WasiErrno.NameTooLong => "name-too-long",
        WasiErrno.NoDevice => "no-device",
        WasiErrno.NoEntry => "no-entry",
        WasiErrno.NoLock => "no-lock",
        // error-code has no case for the limit of the open files
        WasiErrno.NoMemory or WasiErrno.TooManyOpenFiles or WasiErrno.TooManyOpenFilesInSystem => "insufficient-memory",
        WasiErrno.NoSpace => "insufficient-space",
        WasiErrno.NotDirectory => "not-directory",
        WasiErrno.NotEmpty => "not-empty",
        WasiErrno.NotRecoverable => "not-recoverable",
        WasiErrno.NotSupported or WasiErrno.NotImplemented => "unsupported",
        WasiErrno.NotTerminal => "no-tty",
        WasiErrno.NoDeviceOrAddress => "no-such-device",
        WasiErrno.Overflow => "overflow",
        WasiErrno.NotPermitted or WasiErrno.NotCapable => "not-permitted",
        WasiErrno.BrokenPipe => "pipe",
        WasiErrno.ReadOnlyFileSystem => "read-only",
        WasiErrno.InvalidSeek => "invalid-seek",
        WasiErrno.TextFileBusy => "text-file-busy",
        WasiErrno.CrossDevice => "cross-device",
        _ => "io",
    };

    public static WasiErrno GetErrno(Exception exception) => WasiErrors.TryGetErrno(exception, out var errno) ? errno : WasiErrno.IOError;

    public static bool IsError(Exception exception) => WasiErrors.TryGetErrno(exception, out _);

    private static WasiPathEntry Resolve(WasiFileDescriptor directory, string path, bool follow)
    {
        if (path.Contains('\0', StringComparison.Ordinal))
            throw new WasiException(WasiErrno.IllegalByteSequence);

        return WasiPathResolver.Resolve(directory.AsDirectory(), path, follow, directory.Store);
    }

    /// <summary>Returns the flags of the synchronized writes of <c>descriptor-flags</c>.</summary>
    public static ushort GetSyncFlags(IEnumerable<string> flags)
    {
        ushort result = 0;
        foreach (var flag in flags)
        {
            result |= flag switch
            {
                "file-integrity-sync" => WasiRights.FdFlagSync,
                "data-integrity-sync" => WasiRights.FdFlagDsync,
                "requested-write-sync" => WasiRights.FdFlagRsync,
                _ => 0,
            };
        }

        return result;
    }

    /// <summary>Returns the <c>descriptor-flags</c> of a descriptor.</summary>
    public static List<string> GetFlags(WasiFileDescriptor descriptor)
    {
        var flags = new List<string>();
        AddIf(descriptor.CanRead, "read");
        AddIf(descriptor.CanWrite, "write");
        AddIf((descriptor.SyncFlags & WasiRights.FdFlagSync) != 0, "file-integrity-sync");
        AddIf((descriptor.SyncFlags & WasiRights.FdFlagDsync) != 0, "data-integrity-sync");
        AddIf((descriptor.SyncFlags & WasiRights.FdFlagRsync) != 0, "requested-write-sync");
        AddIf(descriptor.CanMutate, "mutate-directory");
        return flags;

        void AddIf(bool condition, string flag)
        {
            if (condition)
            {
                flags.Add(flag);
            }
        }
    }

    private static void RequireMutate(WasiFileDescriptor directory)
    {
        if (!directory.CanMutate)
            throw new WasiException(WasiErrno.NotPermitted);

        if (directory.FileSystem.IsReadOnly)
            throw new WasiException(WasiErrno.ReadOnlyFileSystem);
    }

    public static WasiFileDescriptor OpenAt(WasiFileDescriptor directory, bool follow, string path, bool create, bool mustBeDirectory, bool exclusive, bool truncate, bool read, bool write, bool mutate, ushort syncFlags = 0)
    {
        // A descriptor opened without read and write is readable, and creating a file implies writing it (as wasmtime does)
        if (!read && !write)
        {
            read = true;
        }

        using var resolved = Resolve(directory, path, follow);
        var fileSystem = directory.FileSystem;
        var stat = resolved.Stat;
        if ((create || truncate || write) && !directory.CanMutate && !directory.CanWrite)
            throw new WasiException(WasiErrno.NotPermitted);

        if (stat is { Type: WasiFileType.Directory })
        {
            if (create && exclusive)
                throw new WasiException(WasiErrno.Exists);

            if (truncate || write)
                throw new WasiException(WasiErrno.IsDirectory);

            directory.Limits.AddOpenFile();
            try
            {
                var opened = WasiDirectoryFd.Open(directory.AsDirectory(), resolved, WasiRights.Directory, WasiRights.DirectoryInheriting);
                return directory.CreateOpened(opened, canRead: true, canWrite: false, canMutate: mutate && directory.CanMutate);
            }
            catch
            {
                directory.Limits.RemoveOpenFile();
                throw;
            }
        }

        if (stat is { Type: WasiFileType.SymbolicLink })
            throw new WasiException(create && exclusive ? WasiErrno.Exists : WasiErrno.Loop);

        if (stat is not null)
        {
            if (create && exclusive)
                throw new WasiException(WasiErrno.Exists);

            if (mustBeDirectory || resolved.TrailingSlash)
                throw new WasiException(WasiErrno.NotDirectory);
        }
        else
        {
            if (!create)
                throw new WasiException(WasiErrno.NoEntry);

            if (mustBeDirectory || resolved.TrailingSlash)
                throw new WasiException(mustBeDirectory ? WasiErrno.InvalidArgument : WasiErrno.IsDirectory);

            RequireMutate(directory);
            write = true;
        }

        if (fileSystem.IsReadOnly && (stat is null || write || truncate))
            throw new WasiException(WasiErrno.ReadOnlyFileSystem);

        var access = (read || !write, write || truncate) switch
        {
            (true, true) => FileAccess.ReadWrite,
            (false, true) => FileAccess.Write,
            _ => FileAccess.Read,
        };

        var mode = stat is null ? FileMode.CreateNew : truncate ? FileMode.Truncate : FileMode.Open;
        if (resolved.Name is null)
            throw new WasiException(WasiErrno.NoEntry);

        // The limit is checked before the file is created or truncated
        directory.Limits.AddOpenFile();
        try
        {
            var stream = resolved.Directory.OpenFile(resolved.Name, mode, access);
            var opened = WasiFileFd.Create(fileSystem, resolved, stream, WasiRights.RegularFile, rightsInheriting: 0);
            opened.Flags = syncFlags;
            return directory.CreateOpened(opened, canRead: read, canWrite: write || truncate, canMutate: false);
        }
        catch
        {
            directory.Limits.RemoveOpenFile();
            throw;
        }
    }

    public static WasiFileStat Stat(WasiFileDescriptor descriptor)
    {
        if (!descriptor.IsDirectory)
            return descriptor.AsFile().GetStat(descriptor.Store);

        using var self = WasiPathResolver.ResolveSelf(descriptor.AsDirectory(), descriptor.Store);
        return self.GetRequiredStat();
    }

    public static WasiFileStat StatAt(WasiFileDescriptor directory, bool follow, string path)
    {
        using var entry = Resolve(directory, path, follow);
        var stat = entry.GetRequiredStat();
        if (entry.TrailingSlash && stat.Type != WasiFileType.Directory)
            throw new WasiException(WasiErrno.NotDirectory);

        return stat;
    }

    /// <summary>The value of a metadata hash: the device and the serial number of the file.</summary>
    public static (ulong Lower, ulong Upper) MetadataHash(WasiFileSystem fileSystem, WasiFileStat stat) => (stat.Inode, fileSystem.Device);

    public static IReadOnlyList<WasiDirectoryEntry> ReadDirectory(WasiFileDescriptor descriptor)
    {
        var directory = descriptor.AsDirectory();
        if (!descriptor.CanRead)
            throw new WasiException(WasiErrno.BadFileDescriptor);

        using var self = WasiPathResolver.ResolveSelf(directory, descriptor.Store);
        _ = self.GetRequiredStat();
        return [.. self.Directory.EnumerateEntries().OrderBy(entry => entry.Name, StringComparer.Ordinal)];
    }

    /// <summary>Reads the entries of a directory, whose list counts towards the limits of the component until it is disposed.</summary>
    public static WasiDirectoryListing ListDirectory(WasiFileDescriptor descriptor) => new(descriptor.Limits, ReadDirectory(descriptor));

    public static void CreateDirectoryAt(WasiFileDescriptor directory, string path)
    {
        using var entry = Resolve(directory, path, follow: false);
        if (entry.Stat is not null || entry.Name is null)
            throw new WasiException(WasiErrno.Exists);

        RequireMutate(directory);
        entry.Directory.CreateDirectory(entry.Name);
    }

    public static void RemoveDirectoryAt(WasiFileDescriptor directory, string path)
    {
        // A path whose last segment is "." is the directory itself: rmdir fails with EINVAL
        var trimmed = path.TrimEnd('/');
        if (trimmed is "." || trimmed.EndsWith("/.", StringComparison.Ordinal))
            throw new WasiException(WasiErrno.InvalidArgument);

        using var entry = Resolve(directory, path, follow: false);
        WasiPathOperations.RemoveDirectory(entry, () => RequireMutate(directory));
    }

    public static void UnlinkFileAt(WasiFileDescriptor directory, string path)
    {
        using var entry = Resolve(directory, path, follow: false);
        if (entry.GetRequiredStat().Type == WasiFileType.Directory || entry.Name is null)
            throw new WasiException(WasiErrno.IsDirectory);

        if (entry.TrailingSlash)
            throw new WasiException(WasiErrno.NotDirectory);

        RequireMutate(directory);
        entry.Directory.DeleteFile(entry.Name);
    }

    public static void RenameAt(WasiFileDescriptor directory, string oldPath, WasiFileDescriptor newDirectory, string newPath)
    {
        using var source = Resolve(directory, oldPath, follow: false);
        using var destination = Resolve(newDirectory, newPath, follow: false);
        if (newDirectory.FileSystem != directory.FileSystem)
            throw new WasiException(WasiErrno.CrossDevice);

        if (!WasiPathOperations.CheckRename(directory.FileSystem, source, destination))
            return;

        RequireMutate(directory);
        RequireMutate(newDirectory);
        WasiPathOperations.Rename(directory.FileSystem, source, destination, directory.Store);
    }

    public static void SymlinkAt(WasiFileDescriptor directory, string target, string path)
    {
        using var entry = Resolve(directory, path, follow: false);
        if (entry.Stat is not null || entry.Name is null)
            throw new WasiException(WasiErrno.Exists);

        if (entry.TrailingSlash)
            throw new WasiException(WasiErrno.NoEntry);

        WasiPathOperations.CheckLinkTarget(target);
        RequireMutate(directory);
        entry.Directory.CreateSymbolicLink(entry.Name, target, directory.Store);
    }

    public static string ReadlinkAt(WasiFileDescriptor directory, string path)
    {
        using var entry = Resolve(directory, path, follow: false);
        if (entry.GetRequiredStat().Type != WasiFileType.SymbolicLink || entry.Name is null)
            throw new WasiException(WasiErrno.InvalidArgument);

        return entry.Directory.ReadSymbolicLink(entry.Name);
    }

    public static void LinkAt(WasiFileDescriptor directory, bool follow, string oldPath, WasiFileDescriptor newDirectory, string newPath)
    {
        using var source = Resolve(directory, oldPath, follow);
        using var destination = Resolve(newDirectory, newPath, follow: false);
        if (source.GetRequiredStat().Type == WasiFileType.Directory || source.Name is null)
            throw new WasiException(WasiErrno.NotPermitted);

        if (source.TrailingSlash)
            throw new WasiException(WasiErrno.NotDirectory);

        if (destination.Stat is not null || destination.Name is null)
            throw new WasiException(WasiErrno.Exists);

        if (destination.TrailingSlash)
            throw new WasiException(WasiErrno.NoEntry);

        if (newDirectory.FileSystem != directory.FileSystem)
            throw new WasiException(WasiErrno.CrossDevice);

        RequireMutate(newDirectory);
        destination.Directory.CreateHardLink(destination.Name, source.Directory, source.Name, directory.Store);
    }

    public static void SetTimes(WasiFileDescriptor descriptor, DateTimeOffset? accessTime, DateTimeOffset? writeTime)
    {
        // As wasmtime: a file must be writable, and a directory mutable
        if (descriptor.IsDirectory ? !descriptor.CanMutate : !descriptor.CanWrite)
            throw new WasiException(WasiErrno.NotPermitted);

        if (descriptor.FileSystem.IsReadOnly)
            throw new WasiException(WasiErrno.ReadOnlyFileSystem);

        if (!descriptor.IsDirectory)
        {
            descriptor.AsFile().SetTimes(accessTime, writeTime, descriptor.Store);
            return;
        }

        using var self = WasiPathResolver.ResolveSelf(descriptor.AsDirectory(), descriptor.Store);
        _ = self.GetRequiredStat();
        self.Directory.SetTimes(self.Name, accessTime, writeTime);
    }

    public static void SetTimesAt(WasiFileDescriptor directory, bool follow, string path, DateTimeOffset? accessTime, DateTimeOffset? writeTime)
    {
        using var entry = Resolve(directory, path, follow);
        if (entry.GetRequiredStat().Type != WasiFileType.Directory && entry.TrailingSlash)
            throw new WasiException(WasiErrno.NotDirectory);

        RequireMutate(directory);
        entry.Directory.SetTimes(entry.Name, accessTime, writeTime);
    }

    /// <summary>The largest number of bytes that a call returns, as they are copied to an array.</summary>
    private const int MaxReadSize = 1024 * 1024;

    public static (byte[] Bytes, bool EndOfFile) Read(WasiFileDescriptor descriptor, ulong length, ulong offset)
    {
        var stream = descriptor.GetStream();
        if (!descriptor.CanRead || !stream.CanRead)
            throw new WasiException(WasiErrno.BadFileDescriptor);

        if (offset > long.MaxValue)
            throw new WasiException(WasiErrno.InvalidArgument);

        var size = stream.Length;
        if ((long)offset >= size)
            return ([], true);

        var count = (int)Math.Min(Math.Min(length, (ulong)(size - (long)offset)), (ulong)Math.Min(MaxReadSize, descriptor.Limits.MaxTransferSize));
        var buffer = new byte[count];
        stream.Position = (long)offset;
        var read = 0;
        while (read < count)
        {
            var chunk = stream.Read(buffer.AsSpan(read));
            if (chunk == 0)
                break;

            read += chunk;
        }

        return (read == count ? buffer : buffer[..read], (long)offset + read >= stream.Length);
    }

    public static ulong Write(WasiFileDescriptor descriptor, byte[] bytes, ulong offset)
    {
        var stream = descriptor.GetStream();
        if (!descriptor.CanWrite || !stream.CanWrite)
            throw new WasiException(WasiErrno.BadFileDescriptor);

        if (offset > long.MaxValue)
            throw new WasiException(WasiErrno.InvalidArgument);

        var count = Math.Min(bytes.Length, descriptor.Limits.MaxTransferSize);
        stream.Position = (long)offset;
        stream.Write(bytes, 0, count);
        if (descriptor.IsSynchronized)
        {
            WasiStreams.FlushToDisk(stream);
        }

        return (ulong)count;
    }

    public static void SetSize(WasiFileDescriptor descriptor, ulong size)
    {
        var stream = descriptor.GetStream();
        if (!descriptor.CanWrite || !stream.CanWrite)
            throw new WasiException(WasiErrno.BadFileDescriptor);

        if (size > long.MaxValue)
            throw new WasiException(WasiErrno.FileTooLarge);

        stream.SetLength((long)size);
    }

    public static void Sync(WasiFileDescriptor descriptor)
    {
        if (descriptor.Stream is { } stream)
        {
            WasiStreams.FlushToDisk(stream);
        }
    }

    public static bool IsSameObject(WasiFileDescriptor left, WasiFileDescriptor right)
    {
        if (left == right)
            return true;

        if (left.FileSystem != right.FileSystem || left.IsDirectory != right.IsDirectory)
            return false;

        // The hard links of a file are the same object: the serial numbers of their entries are the same. The file systems
        // that do not give serial numbers only have the paths
        try
        {
            var leftInode = Stat(left).Inode;
            var rightInode = Stat(right).Inode;
            return leftInode == rightInode && (leftInode != 0 || (left.Path is { } path && path == right.Path));
        }
        catch (WasiSleep.InterruptedException ex)
        {
            ex.Interruption.Throw();
            throw;
        }
        catch (WasiException)
        {
            // A directory that was removed is no other directory
            return false;
        }
    }
}

/// <summary>A stream of the host that reads or writes a file from an offset, without using the position of the file of the descriptor.</summary>
/// <param name="file">The file.</param>
/// <param name="offset">The position of the first byte.</param>
/// <param name="append">Whether the bytes are written at the end of the file.</param>
/// <param name="synchronized">Whether each write is flushed to the disk before it returns.</param>
internal sealed class WasiFileRangeStream(Stream file, long offset, bool append, bool synchronized = false) : Stream
{
    private long _position = offset;

    public override bool CanRead => file.CanRead;

    public override bool CanSeek => false;

    public override bool CanWrite => file.CanWrite;

    public override long Length => throw new NotSupportedException();

    public override long Position
    {
        get => _position;
        set => throw new NotSupportedException();
    }

    public override void Flush() => file.Flush();

    public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

    public override int Read(Span<byte> buffer)
    {
        file.Position = _position;
        var read = file.Read(buffer);
        _position += read;
        return read;
    }

    public override void Write(byte[] buffer, int offset, int count) => Write(buffer.AsSpan(offset, count));

    public override void Write(ReadOnlySpan<byte> buffer)
    {
        if (append)
        {
            _position = file.Length;
        }

        file.Position = _position;
        file.Write(buffer);
        _position += buffer.Length;
        if (synchronized)
        {
            WasiStreams.FlushToDisk(file);
        }
    }

    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

    public override void SetLength(long value) => throw new NotSupportedException();
}
