using System.Text;

namespace Meziantou.Framework.WasmEngine.Wasi.Internal;

internal sealed partial class WasiImplementation
{
    private WasiDirectoryFd GetDirectory(int fd) => GetFd(fd) as WasiDirectoryFd ?? throw new WasiException(WasiErrno.NotDirectory);

    /// <summary>Reads a path of the module: UTF-8, without null characters.</summary>
    internal static string ReadPath(WasiMemory memory, uint address, uint length)
    {
        if (length > MaxPathLength)
            throw new WasiException(WasiErrno.NameTooLong);

        var bytes = memory.Slice(address, length);
        if (bytes.Contains((byte)0))
            throw new WasiException(WasiErrno.InvalidArgument);

        try
        {
            return StrictUtf8.GetString(bytes);
        }
        catch (DecoderFallbackException)
        {
            throw new WasiException(WasiErrno.IllegalByteSequence);
        }
    }

    private WasiPathEntry Resolve(WasiMemory memory, WasiDirectoryFd directory, uint pathAddress, uint pathLength, bool followFinalLink) => WasiPathResolver.Resolve(directory, ReadPath(memory, pathAddress, pathLength), followFinalLink, CurrentStore);

    public WasiErrno PathCreateDirectory(Span<byte> bytes, int fd, uint pathAddress, uint pathLength)
    {
        var memory = new WasiMemory(bytes);
        var directory = GetDirectory(fd);
        directory.Require(WasiRights.PathCreateDirectory);
        using var entry = Resolve(memory, directory, pathAddress, pathLength, followFinalLink: false);
        if (entry.Stat is not null || entry.Name is null)
            return WasiErrno.Exists;

        ThrowIfReadOnly(directory.FileSystem);
        entry.Directory.CreateDirectory(entry.Name);
        return WasiErrno.Success;
    }

    public WasiErrno PathFilestatGet(Span<byte> bytes, int fd, uint flags, uint pathAddress, uint pathLength, uint statAddress)
    {
        var memory = new WasiMemory(bytes);
        _ = memory.Slice(statAddress, FilestatSize);
        var directory = GetDirectory(fd);
        directory.Require(WasiRights.PathFilestatGet);
        using var entry = Resolve(memory, directory, pathAddress, pathLength, (flags & WasiRights.LookupSymlinkFollow) != 0);
        var stat = entry.GetRequiredStat();
        if (entry.TrailingSlash && stat.Type != WasiFileType.Directory)
            return WasiErrno.NotDirectory;

        WriteFilestat(memory, statAddress, directory.FileSystem.Device, stat);
        return WasiErrno.Success;
    }

    public WasiErrno PathFilestatSetTimes(Span<byte> bytes, int fd, uint flags, uint pathAddress, uint pathLength, ulong accessTime, ulong writeTime, ushort timeFlags)
    {
        var memory = new WasiMemory(bytes);
        var directory = GetDirectory(fd);
        directory.Require(WasiRights.PathFilestatSetTimes);
        var (access, write) = GetTimes(accessTime, writeTime, timeFlags);
        using var entry = Resolve(memory, directory, pathAddress, pathLength, (flags & WasiRights.LookupSymlinkFollow) != 0);
        if (entry.GetRequiredStat().Type != WasiFileType.Directory && entry.TrailingSlash)
            return WasiErrno.NotDirectory;

        ThrowIfReadOnly(directory.FileSystem);
        entry.Directory.SetTimes(entry.Name, access, write);
        return WasiErrno.Success;
    }

    public WasiErrno PathLink(Span<byte> bytes, int oldFd, uint oldFlags, uint oldPathAddress, uint oldPathLength, int newFd, uint newPathAddress, uint newPathLength)
    {
        var memory = new WasiMemory(bytes);
        var oldDirectory = GetDirectory(oldFd);
        var newDirectory = GetDirectory(newFd);
        oldDirectory.Require(WasiRights.PathLinkSource);
        newDirectory.Require(WasiRights.PathLinkTarget);
        using var source = Resolve(memory, oldDirectory, oldPathAddress, oldPathLength, (oldFlags & WasiRights.LookupSymlinkFollow) != 0);
        using var destination = Resolve(memory, newDirectory, newPathAddress, newPathLength, followFinalLink: false);
        var fileSystem = oldDirectory.FileSystem;
        if (source.GetRequiredStat().Type == WasiFileType.Directory || source.Name is null)
            return WasiErrno.NotPermitted;

        if (source.TrailingSlash)
            return WasiErrno.NotDirectory;

        if (destination.Stat is not null || destination.Name is null)
            return WasiErrno.Exists;

        // A trailing slash designates a directory, which a hard link cannot be
        if (destination.TrailingSlash)
            return WasiErrno.NoEntry;

        if (newDirectory.FileSystem != fileSystem)
            return WasiErrno.CrossDevice;

        ThrowIfReadOnly(fileSystem);
        destination.Directory.CreateHardLink(destination.Name, source.Directory, source.Name, CurrentStore);
        return WasiErrno.Success;
    }

    public WasiErrno PathOpen(Span<byte> bytes, int fd, uint lookupFlags, uint pathAddress, uint pathLength, ushort openFlags, ulong rightsBase, ulong rightsInheriting, ushort fdFlags, uint openedAddress)
    {
        var memory = new WasiMemory(bytes);
        _ = memory.Slice(openedAddress, 4);
        var directory = GetDirectory(fd);
        directory.Require(WasiRights.PathOpen);
        if ((openFlags & ~(WasiRights.OpenCreate | WasiRights.OpenDirectory | WasiRights.OpenExclusive | WasiRights.OpenTruncate)) != 0 || (fdFlags & ~WasiRights.FdFlagsAll) != 0)
            return WasiErrno.InvalidArgument;

        var create = (openFlags & WasiRights.OpenCreate) != 0;
        var exclusive = (openFlags & WasiRights.OpenExclusive) != 0;
        var truncate = (openFlags & WasiRights.OpenTruncate) != 0;
        var mustBeDirectory = (openFlags & WasiRights.OpenDirectory) != 0;
        if (create)
        {
            directory.Require(WasiRights.PathCreateFile);
        }

        if (truncate)
        {
            directory.Require(WasiRights.PathFilestatSetSize);
        }

        using var resolved = Resolve(memory, directory, pathAddress, pathLength, (lookupFlags & WasiRights.LookupSymlinkFollow) != 0);
        var fileSystem = directory.FileSystem;
        var stat = resolved.Stat;

        // The rights of the new descriptor are the rights that the directory gives to the files opened from it
        rightsBase &= directory.RightsInheriting;
        rightsInheriting &= directory.RightsInheriting;
        var append = (fdFlags & WasiRights.FdFlagAppend) != 0;
        var write = (rightsBase & (WasiRights.FdWrite | WasiRights.FdAllocate | WasiRights.FdFilestatSetSize)) != 0 || append || truncate;

        WasiFd entry;
        if (stat is { Type: WasiFileType.Directory })
        {
            if (create && exclusive)
                return WasiErrno.Exists;

            if (truncate || (rightsBase & WasiRights.FdWrite) != 0 || append)
                return WasiErrno.IsDirectory;

            ThrowIfTooManyFiles();
            entry = WasiDirectoryFd.Open(directory, resolved, rightsBase & WasiRights.Directory, rightsInheriting);
        }
        else if (stat is { Type: WasiFileType.SymbolicLink })
        {
            // The last link is not followed (no LOOKUP_SYMLINK_FOLLOW): a link cannot be opened
            return create && exclusive ? WasiErrno.Exists : WasiErrno.Loop;
        }
        else
        {
            if (stat is not null)
            {
                if (create && exclusive)
                    return WasiErrno.Exists;

                if (mustBeDirectory || resolved.TrailingSlash)
                    return WasiErrno.NotDirectory;
            }
            else
            {
                if (!create)
                    return WasiErrno.NoEntry;

                if (mustBeDirectory)
                    return WasiErrno.InvalidArgument;

                if (resolved.TrailingSlash)
                    return WasiErrno.IsDirectory;
            }

            if (fileSystem.IsReadOnly)
            {
                if (stat is null || write)
                    return WasiErrno.ReadOnlyFileSystem;

                rightsBase &= ~(WasiRights.FdWrite | WasiRights.FdAllocate | WasiRights.FdFilestatSetSize | WasiRights.FdFilestatSetTimes | WasiRights.FdDatasync | WasiRights.FdSync);
            }

            var read = (rightsBase & (WasiRights.FdRead | WasiRights.FdReaddir)) != 0 || !write;
            var access = (read, write) switch
            {
                (true, true) => FileAccess.ReadWrite,
                (false, true) => FileAccess.Write,
                _ => FileAccess.Read,
            };
            var mode = (create, truncate) switch
            {
                (true, _) when stat is null => FileMode.CreateNew,
                (_, true) => FileMode.Truncate,
                _ => FileMode.Open,
            };

            if (resolved.Name is null)
                return WasiErrno.NoEntry;

            // The limit is checked before the file is created or truncated
            ThrowIfTooManyFiles();
            var stream = resolved.Directory.OpenFile(resolved.Name, mode, access);
            entry = WasiFileFd.Create(fileSystem, resolved, stream, rightsBase & WasiRights.RegularFile, rightsInheriting);
        }

        entry.Flags = fdFlags;
        memory.WriteUInt32(openedAddress, (uint)AddFd(entry));
        return WasiErrno.Success;
    }

    public WasiErrno PathReadlink(Span<byte> bytes, int fd, uint pathAddress, uint pathLength, uint bufferAddress, uint bufferLength, uint usedAddress)
    {
        var memory = new WasiMemory(bytes);
        var buffer = memory.Slice(bufferAddress, bufferLength);
        _ = memory.Slice(usedAddress, 4);
        var directory = GetDirectory(fd);
        directory.Require(WasiRights.PathReadlink);
        using var entry = Resolve(memory, directory, pathAddress, pathLength, followFinalLink: false);
        if (entry.GetRequiredStat().Type != WasiFileType.SymbolicLink || entry.Name is null)
            return WasiErrno.InvalidArgument;

        var target = Encoding.UTF8.GetBytes(entry.Directory.ReadSymbolicLink(entry.Name));
        var used = CopyTruncated(target, buffer);
        memory.WriteUInt32(usedAddress, (uint)used);
        return WasiErrno.Success;
    }

    public WasiErrno PathRemoveDirectory(Span<byte> bytes, int fd, uint pathAddress, uint pathLength)
    {
        var memory = new WasiMemory(bytes);
        var directory = GetDirectory(fd);
        directory.Require(WasiRights.PathRemoveDirectory);
        using var entry = Resolve(memory, directory, pathAddress, pathLength, followFinalLink: false);
        WasiPathOperations.RemoveDirectory(entry, () => ThrowIfReadOnly(directory.FileSystem));
        return WasiErrno.Success;
    }

    public WasiErrno PathRename(Span<byte> bytes, int fd, uint oldPathAddress, uint oldPathLength, int newFd, uint newPathAddress, uint newPathLength)
    {
        var memory = new WasiMemory(bytes);
        var oldDirectory = GetDirectory(fd);
        var newDirectory = GetDirectory(newFd);
        oldDirectory.Require(WasiRights.PathRenameSource);
        newDirectory.Require(WasiRights.PathRenameTarget);
        using var source = Resolve(memory, oldDirectory, oldPathAddress, oldPathLength, followFinalLink: false);
        using var destination = Resolve(memory, newDirectory, newPathAddress, newPathLength, followFinalLink: false);
        var fileSystem = oldDirectory.FileSystem;
        if (newDirectory.FileSystem != fileSystem)
            return WasiErrno.CrossDevice;

        if (!WasiPathOperations.CheckRename(fileSystem, source, destination))
            return WasiErrno.Success;

        ThrowIfReadOnly(fileSystem);
        WasiPathOperations.Rename(fileSystem, source, destination, CurrentStore);
        return WasiErrno.Success;
    }

    public WasiErrno PathSymlink(Span<byte> bytes, uint targetAddress, uint targetLength, int fd, uint pathAddress, uint pathLength)
    {
        var memory = new WasiMemory(bytes);
        var target = ReadPath(memory, targetAddress, targetLength);
        var directory = GetDirectory(fd);
        directory.Require(WasiRights.PathSymlink);
        using var entry = Resolve(memory, directory, pathAddress, pathLength, followFinalLink: false);
        if (entry.Stat is not null || entry.Name is null)
            return WasiErrno.Exists;

        if (entry.TrailingSlash)
            return WasiErrno.NoEntry;

        WasiPathOperations.CheckLinkTarget(target);
        ThrowIfReadOnly(directory.FileSystem);
        entry.Directory.CreateSymbolicLink(entry.Name, target, CurrentStore);
        return WasiErrno.Success;
    }

    public WasiErrno PathUnlinkFile(Span<byte> bytes, int fd, uint pathAddress, uint pathLength)
    {
        var memory = new WasiMemory(bytes);
        var directory = GetDirectory(fd);
        directory.Require(WasiRights.PathUnlinkFile);
        using var entry = Resolve(memory, directory, pathAddress, pathLength, followFinalLink: false);
        if (entry.GetRequiredStat().Type == WasiFileType.Directory || entry.Name is null)
            return WasiErrno.IsDirectory;

        if (entry.TrailingSlash)
            return WasiErrno.NotDirectory;

        ThrowIfReadOnly(directory.FileSystem);
        entry.Directory.DeleteFile(entry.Name);
        return WasiErrno.Success;
    }
}
