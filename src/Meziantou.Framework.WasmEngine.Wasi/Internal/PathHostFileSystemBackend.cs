namespace Meziantou.Framework.WasmEngine.Wasi.Internal;

/// <summary>
/// The operations of <see cref="WasiHostFileSystem"/> on the full paths of the files, for the platforms without
/// operations relative to an open directory (the browser, FreeBSD, the 32-bit processes): each directory of a path is
/// checked before the operation, but a process that replaces a directory with a link between the check and the operation
/// can make the operation follow the link.
/// </summary>
internal sealed class PathHostFileSystemBackend : HostFileSystemBackend
{
    public static PathHostFileSystemBackend Instance { get; } = new();

    public override bool IsRelativeToOpenDirectories => false;

    public override bool ReportsLinks => HostFileSystemInterop.IsIdentitySupported;

    private static string GetPath(HostDirectory directory, string? name)
    {
        var path = ((PathDirectory)directory).FullPath;
        return name is null ? path : Path.Join(path, name);
    }

    private static FileSystemInfo? GetInfo(string fullPath)
    {
        var info = new FileInfo(fullPath);
        if ((int)info.Attributes == -1)
            return null;

        return info.LinkTarget is null && info.Attributes.HasFlag(FileAttributes.Directory) ? new DirectoryInfo(fullPath) : info;
    }

    private static WasiFileType GetFileType(FileSystemInfo info)
    {
        if (info.LinkTarget is not null)
            return WasiFileType.SymbolicLink;

        return info.Attributes.HasFlag(FileAttributes.Directory) ? WasiFileType.Directory : WasiFileType.RegularFile;
    }

    /// <summary>Throws when the last entry of a path is a symbolic link, which the operations of the platform would follow.</summary>
    private static void ThrowIfSymbolicLink(string fullPath)
    {
        if (GetInfo(fullPath) is { LinkTarget: not null })
            throw new WasiException(WasiErrno.NotCapable);
    }

    // The serial number of the platform tells the hard links of a file; without it, the hash of the full path is distinct
    // for each file of a process
    private static HostFileIdentity GetIdentity(string fullPath) => HostFileSystemInterop.GetIdentity(fullPath) ?? new HostFileIdentity((ulong)(uint)StringComparer.Ordinal.GetHashCode(OperatingSystem.IsWindows() ? fullPath.ToUpperInvariant() : fullPath) + 1, 1);

    public override HostDirectory OpenRoot(string fullPath) => new PathDirectory(fullPath);

    public override HostDirectory? TryOpenDirectory(HostDirectory parent, string name, out WasiErrno errno)
    {
        var fullPath = GetPath(parent, name);
        var info = new DirectoryInfo(fullPath);
        var attributes = info.Attributes;
        errno = (int)attributes == -1
            ? WasiErrno.NoEntry
            : attributes.HasFlag(FileAttributes.ReparsePoint) && info.LinkTarget is not null
                ? WasiErrno.NotCapable
                : attributes.HasFlag(FileAttributes.Directory) ? WasiErrno.Success : WasiErrno.NotDirectory;
        return errno == WasiErrno.Success ? new PathDirectory(fullPath) : null;
    }

    public override WasiFileStat? GetStat(HostDirectory directory, string? name)
    {
        var fullPath = GetPath(directory, name);
        if (GetInfo(fullPath) is not { } info)
            return null;

        var type = GetFileType(info);
        var size = type switch
        {
            WasiFileType.RegularFile => (ulong)((FileInfo)info).Length,
            WasiFileType.SymbolicLink => (ulong)System.Text.Encoding.UTF8.GetByteCount(info.LinkTarget!),
            _ => 0UL,
        };

        var identity = GetIdentity(fullPath);
        return new WasiFileStat(type, size, new DateTimeOffset(info.LastAccessTimeUtc, TimeSpan.Zero), new DateTimeOffset(info.LastWriteTimeUtc, TimeSpan.Zero), new DateTimeOffset(info.LastWriteTimeUtc, TimeSpan.Zero))
        {
            Inode = identity.Inode,
            LinkCount = identity.LinkCount,
        };
    }

    public override string ReadSymbolicLink(HostDirectory directory, string name)
    {
        var info = GetInfo(GetPath(directory, name)) ?? throw new WasiException(WasiErrno.NoEntry);
        return info.LinkTarget ?? throw new WasiException(WasiErrno.InvalidArgument);
    }

    public override Stream OpenFile(HostDirectory directory, string name, FileMode mode, FileAccess access)
    {
        var fullPath = GetPath(directory, name);
        ThrowIfSymbolicLink(fullPath);
        if (Directory.Exists(fullPath))
            throw new WasiException(WasiErrno.IsDirectory);

        // The module can delete or rename a file while it is open, as on POSIX systems
        const FileShare Share = FileShare.ReadWrite | FileShare.Delete;
        if (!access.HasFlag(FileAccess.Write) && mode is FileMode.Create or FileMode.CreateNew or FileMode.Truncate or FileMode.Append)
        {
            // A FileStream cannot create or truncate a file that it only reads: the file is created or truncated first
            new FileStream(fullPath, mode, FileAccess.Write, Share, bufferSize: 0).Dispose();
            mode = FileMode.Open;
        }

        return new FileStream(fullPath, mode, access, Share, bufferSize: 0);
    }

    public override List<WasiDirectoryEntry> EnumerateDirectory(HostDirectory directory, string? name)
    {
        var fullPath = GetPath(directory, name);
        ThrowIfSymbolicLink(fullPath);
        var info = new DirectoryInfo(fullPath);
        if (!info.Exists)
            throw new WasiException(File.Exists(fullPath) ? WasiErrno.NotDirectory : WasiErrno.NoEntry);

        var entries = new List<WasiDirectoryEntry>();
        foreach (var entry in info.EnumerateFileSystemInfos("*", new EnumerationOptions { AttributesToSkip = FileAttributes.None, IgnoreInaccessible = false, RecurseSubdirectories = false, ReturnSpecialDirectories = false }))
        {
            entries.Add(new WasiDirectoryEntry(entry.Name, GetFileType(entry), GetIdentity(entry.FullName).Inode));
        }

        return entries;
    }

    public override bool IsEmptyDirectory(HostDirectory directory, string name)
    {
        var fullPath = GetPath(directory, name);
        ThrowIfSymbolicLink(fullPath);
        return !Directory.EnumerateFileSystemEntries(fullPath).Any();
    }

    public override void CreateDirectory(HostDirectory directory, string name)
    {
        var fullPath = GetPath(directory, name);
        if (GetInfo(fullPath) is not null)
            throw new WasiException(WasiErrno.Exists);

        Directory.CreateDirectory(fullPath);
    }

    public override void DeleteDirectory(HostDirectory directory, string name)
    {
        var fullPath = GetPath(directory, name);
        if (GetInfo(fullPath) is { LinkTarget: not null })
            throw new WasiException(WasiErrno.NotDirectory);

        Directory.Delete(fullPath, recursive: false);
    }

    public override void DeleteFile(HostDirectory directory, string name)
    {
        var fullPath = GetPath(directory, name);
        var info = GetInfo(fullPath) ?? throw new WasiException(WasiErrno.NoEntry);
        var isDirectory = info.Attributes.HasFlag(FileAttributes.Directory);
        if (info.LinkTarget is null && isDirectory)
            throw new WasiException(WasiErrno.IsDirectory);

        // A symbolic link to a directory is a directory for Windows: deleting it does not delete its target
        if (isDirectory && OperatingSystem.IsWindows())
        {
            Directory.Delete(fullPath);
        }
        else
        {
            File.Delete(fullPath);
        }
    }

    public override void Move(HostDirectory sourceDirectory, string sourceName, HostDirectory destinationDirectory, string destinationName, bool replace)
    {
        var source = GetPath(sourceDirectory, sourceName);
        var destination = GetPath(destinationDirectory, destinationName);
        var info = GetInfo(source) ?? throw new WasiException(WasiErrno.NoEntry);
        if (info.LinkTarget is not null && !OperatingSystem.IsWindows() && !OperatingSystem.IsBrowser())
        {
            // .NET moves a symbolic link to another file system (a mount point of the directory) by copying its target,
            // which can be outside of the directory: rename moves the link itself, or fails with EXDEV
            if (!replace && GetInfo(destination) is not null)
                throw new WasiException(WasiErrno.Exists);

            HostFileSystemInterop.RenameSymbolicLink(source, destination);
            return;
        }

        if (replace && info is not DirectoryInfo)
        {
            // One rename of the platform (rename, MoveFileEx with MOVEFILE_REPLACE_EXISTING): the destination is never lost
            File.Move(source, destination, overwrite: true);
            return;
        }

        if (!replace && GetInfo(destination) is not null)
            throw new WasiException(WasiErrno.Exists);

        if (info is DirectoryInfo directoryInfo)
        {
            directoryInfo.MoveTo(destination);
        }
        else if (info.Attributes.HasFlag(FileAttributes.Directory))
        {
            // A symbolic link to a directory: File.Move rejects it (it is a directory for Windows, and .NET checks its target
            // on Unix), Directory.Move moves the link, not its target
            Directory.Move(source, destination);
        }
        else
        {
            File.Move(source, destination);
        }
    }

    public override void SetTimes(HostDirectory directory, string? name, DateTimeOffset? lastAccessTime, DateTimeOffset? lastWriteTime)
    {
        var info = GetInfo(GetPath(directory, name)) ?? throw new WasiException(WasiErrno.NoEntry);
        if (lastAccessTime is { } access)
        {
            info.LastAccessTimeUtc = access.UtcDateTime;
        }

        if (lastWriteTime is { } write)
        {
            info.LastWriteTimeUtc = write.UtcDateTime;
        }
    }

    public override void CreateSymbolicLink(HostDirectory directory, string name, string target, bool isDirectory)
    {
        var fullPath = GetPath(directory, name);
        if (GetInfo(fullPath) is not null)
            throw new WasiException(WasiErrno.Exists);

        if (isDirectory && OperatingSystem.IsWindows())
        {
            Directory.CreateSymbolicLink(fullPath, target);
        }
        else
        {
            File.CreateSymbolicLink(fullPath, target);
        }
    }

    public override void CreateHardLink(HostDirectory directory, string name, HostDirectory existingDirectory, string existingName)
    {
        var fullPath = GetPath(directory, name);
        if (GetInfo(fullPath) is not null)
            throw new WasiException(WasiErrno.Exists);

        HostFileSystemInterop.CreateHardLink(fullPath, GetPath(existingDirectory, existingName));
    }

    private sealed class PathDirectory(string fullPath) : HostDirectory
    {
        public string FullPath { get; } = fullPath;

        public override void Dispose()
        {
        }
    }
}
