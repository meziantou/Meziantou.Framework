using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;

namespace Meziantou.Framework;

/// <summary>Creates the directories and files backing <c>TemporaryDirectory</c> and <c>TemporaryFile</c> so that other users cannot read them.</summary>
internal static partial class TemporaryPaths
{
    private const UnixFileMode OwnerOnlyDirectoryMode = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
    private const UnixFileMode OwnerOnlyFileMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;

    // The other users can go through the directories created above the root, as with the usual umask, but not write to them
    private const UnixFileMode ParentDirectoryMode = OwnerOnlyDirectoryMode | UnixFileMode.GroupRead | UnixFileMode.GroupExecute | UnixFileMode.OtherRead | UnixFileMode.OtherExecute;

    // The limit of Linux
    private const int MaxSymbolicLinks = 40;

    // The values of these constants are the same on Linux and on macOS
    private const int FileTypeMask = 0xF000;
    private const int DirectoryFileType = 0x4000;
    private const int SymbolicLinkFileType = 0xA000;
    private const int PermissionMask = 0xFFF;

    private const int LinuxAtFdCwd = -100;
    private const int LinuxAtSymlinkNoFollow = 0x100;
    private const uint StatxType = 0x1;
    private const uint StatxMode = 0x2;
    private const uint StatxUid = 0x8;
    private const uint StatxGid = 0x10;
    private const uint StatxFields = StatxType | StatxMode | StatxUid | StatxGid;

    /// <summary>Creates the root directory, or validates it when it already exists.</summary>
    /// <exception cref="UnauthorizedAccessException">
    /// The root directory is a symbolic link, belongs to another user, or is accessible to other users and its permissions cannot be restricted.
    /// Or another user can replace the root directory, because a directory above it belongs to this user or is writable by other users.
    /// </exception>
    /// <exception cref="IOException">The root directory, or a path above it, exists and is not a directory.</exception>
    public static void EnsureRootDirectory(FullPath rootDirectory)
    {
        if (OperatingSystem.IsWindows())
        {
            // The Windows temporary folder is already per-user.
            Directory.CreateDirectory(rootDirectory);
            return;
        }

        if (OperatingSystem.IsBrowser() || OperatingSystem.IsWasi())
        {
            // The file system of the sandbox has no other user.
            Directory.CreateDirectory(rootDirectory.Value, OwnerOnlyDirectoryMode);
            return;
        }

        // The default roots have well-known names in a temporary folder that every user can write to, so another user can
        // create them first, as a directory or as a symbolic link. The status of the root is read without following a
        // symbolic link, and the root is used only when it is a directory of the current user. The directories above the root
        // are checked first, so that no other user can replace the root once it is checked.
        EnsureParentDirectories(rootDirectory);
        var status = GetStatus(rootDirectory);
        if (status is null)
        {
            // mkdir fails when the path exists, even as a symbolic link, so the root is never created elsewhere. When
            // another user creates the root first, CreateDirectory does nothing, and the checks below reject that root.
            Directory.CreateDirectory(rootDirectory.Value, OwnerOnlyDirectoryMode);
            status = GetStatus(rootDirectory);
        }

        var check = CheckRootDirectory(status);
        if (check is RootDirectoryCheck.AccessibleByOtherUsers)
        {
            // The root is a directory of the current user, which other users cannot rename or replace because the directories
            // above it are checked, so chmod changes this directory and not the target of a symbolic link. An older version of
            // the library, or another tool, may have created it with the default permissions.
            try
            {
                File.SetUnixFileMode(rootDirectory.Value, OwnerOnlyDirectoryMode);
            }
            catch (UnauthorizedAccessException ex)
            {
                // Only the owner of a directory can change its mode. This is only reached when the owner is unknown.
                throw CreateException(rootDirectory, RootDirectoryCheck.OwnedByAnotherUser, ex);
            }

            check = CheckRootDirectory(GetStatus(rootDirectory));
        }

        if (check is not RootDirectoryCheck.Valid)
            throw CreateException(rootDirectory, check, innerException: null);
    }

    /// <summary>Checks the directories above the root directory, from the top, and creates the missing ones.</summary>
    /// <remarks>
    /// The user who can write to a directory can rename its entries, and put other ones at their place. Each directory must belong to the
    /// current user or to root, and must not be writable by other users, unless it has the sticky bit: only the owner of an entry can then
    /// rename it. A checked directory cannot be replaced, so the entry that is read next in it is the one that is used later.
    /// </remarks>
    [UnsupportedOSPlatform("windows")]
    private static void EnsureParentDirectories(FullPath rootDirectory)
    {
        var parent = rootDirectory.Parent;
        if (parent.IsEmpty)
            return;

        if (OperatingSystem.IsAndroid() || OperatingSystem.IsIOS() || OperatingSystem.IsTvOS())
        {
            // The system isolates the folders of each application, and the folders above them belong to its own users
            Directory.CreateDirectory(parent.Value);
            return;
        }

        var segments = new Stack<string>();
        PushSegments(parent.Value);

        // The segments above these ones in the stack come from the target of a symbolic link
        var pathSegmentCount = segments.Count;
        var linkCount = 0;

        var fileSystemRoot = FullPath.FromPath("/");
        var current = fileSystemRoot;
        CheckParent(current, GetStatus(current));
        while (segments.TryPop(out var segment))
        {
            var isInLinkTarget = segments.Count >= pathSegmentCount;
            if (!isInLinkTarget)
            {
                pathSegmentCount = segments.Count;
            }

            // The current directory has no symbolic link, so ".." is the directory above it in the path too
            var path = current / segment;
            var status = GetStatus(path);
            if (status is null && !isInLinkTarget)
            {
                // With a permissive umask, the default mode would make the directory writable by other users
                Directory.CreateDirectory(path.Value, ParentDirectoryMode);
                status = GetStatus(path);
            }

            CheckParent(path, status);
            if (status is not { Kind: RootDirectoryKind.SymbolicLink })
            {
                current = path;
                continue;
            }

            // On macOS, /tmp and /var are symbolic links. The directory that contains the link is checked, and the target is checked next.
            linkCount++;
            if (linkCount > MaxSymbolicLinks || new FileInfo(path.Value).LinkTarget is not { Length: > 0 } target)
                throw new IOException($"The temporary root directory '{rootDirectory}' cannot be used: the symbolic link '{path}' cannot be resolved.");

            if (Path.IsPathRooted(target))
            {
                current = fileSystemRoot;
            }

            PushSegments(target);
        }

        void PushSegments(string path)
        {
            var values = path.Split('/', StringSplitOptions.RemoveEmptyEntries);
            for (var i = values.Length - 1; i >= 0; i--)
            {
                segments.Push(values[i]);
            }
        }

        void CheckParent(FullPath path, RootDirectoryStatus? status)
        {
            var check = CheckParentDirectory(status, groupId => UnixUserDatabase.IsPrivateGroup(groupId, GetCurrentUserId()) && !HasAccessControlList(path));
            if (check is not RootDirectoryCheck.Valid)
                throw CreateParentException(rootDirectory, path, check);
        }
    }

    /// <summary>Returns the path of an entry of a directory, from a path relative to this directory.</summary>
    /// <param name="directory">The directory.</param>
    /// <param name="relativePath">The relative path.</param>
    /// <param name="allowDirectory">Whether the path can be the directory itself.</param>
    /// <param name="parameterName">The name of the parameter that gives the relative path to the caller.</param>
    /// <exception cref="ArgumentException">The path is rooted, or resolves to a path outside the directory.</exception>
    public static FullPath GetPathInDirectory(FullPath directory, string relativePath, bool allowDirectory, string parameterName)
    {
        var path = FullPath.Combine(directory, relativePath);

        // Path.Combine returns relativePath as-is when it is rooted, and GetFullPath resolves any "..",
        // so both ways out of the directory are caught here.
        if (path.IsChildOf(directory) || (allowDirectory && path == directory))
            return path;

        var reason = path == directory ? "is the temporary directory itself" : $"is outside the temporary directory '{directory}'";
        throw new ArgumentException($"The path '{relativePath}' resolves to '{path}', which {reason}.", parameterName);
    }

    /// <summary>Returns the path to give to the APIs that delete a file or a directory.</summary>
    /// <remarks>
    /// On Windows, this is an extended path (<c>\\?\</c>), and so are the paths of the entries enumerated from it. Windows would change some
    /// ordinary paths before opening them: a directory named <c>NUL</c> would be the null device, and <c>dir.</c> would be <c>dir</c>.
    /// </remarks>
    public static string GetPathToDelete(FullPath path) => OperatingSystem.IsWindows() ? path.ToWindowsExtendedPath() : path.Value;

    /// <summary>Creates a directory that only the current user can access.</summary>
    public static void CreateDirectory(FullPath path)
    {
        if (OperatingSystem.IsWindows())
        {
            Directory.CreateDirectory(path);
            return;
        }

        Directory.CreateDirectory(path.Value, OwnerOnlyDirectoryMode);
    }

    /// <summary>Creates a new file that only the current user can access, along with its parent directories.</summary>
    /// <exception cref="IOException">The file already exists.</exception>
    public static void CreateFile(FullPath path)
    {
        if (OperatingSystem.IsWindows())
        {
            // Unlike FullPath.Parent, this method supports a parent whose name is a reserved device name
            path.CreateParentDirectory();
        }
        else if (!path.Parent.IsEmpty)
        {
            CreateDirectory(path.Parent);
        }

        var options = new FileStreamOptions
        {
            Mode = FileMode.CreateNew,
            Access = FileAccess.Write,
        };

        if (!OperatingSystem.IsWindows())
        {
            options.UnixCreateMode = OwnerOnlyFileMode;
        }

        using var stream = new FileStream(path, options);
    }

    /// <summary>Tells whether a root directory can hold the temporary directories and files of the current user.</summary>
    /// <param name="status">The status of the root directory, or <see langword="null"/> when it does not exist.</param>
    internal static RootDirectoryCheck CheckRootDirectory(RootDirectoryStatus? status)
    {
        return status switch
        {
            null => RootDirectoryCheck.Missing,
            { Kind: RootDirectoryKind.SymbolicLink } => RootDirectoryCheck.SymbolicLink,
            { Kind: not RootDirectoryKind.Directory } => RootDirectoryCheck.NotADirectory,
            { Owner: not (RootDirectoryOwner.CurrentUser or RootDirectoryOwner.Unknown) } => RootDirectoryCheck.OwnedByAnotherUser,
            { Mode: var mode } when (mode & ~OwnerOnlyDirectoryMode) != UnixFileMode.None => RootDirectoryCheck.AccessibleByOtherUsers,
            _ => RootDirectoryCheck.Valid,
        };
    }

    /// <summary>Tells whether an entry above a root directory protects this root directory from the other users.</summary>
    /// <param name="status">The status of the entry, or <see langword="null"/> when it does not exist.</param>
    /// <param name="isPrivateGroup">Tells whether the permissions of the group of the entry are the ones of the current user only.</param>
    /// <returns><see cref="RootDirectoryCheck.Valid"/> for a symbolic link that no other user owns: its target must be checked too.</returns>
    internal static RootDirectoryCheck CheckParentDirectory(RootDirectoryStatus? status, Func<uint, bool> isPrivateGroup)
    {
        return status switch
        {
            null => RootDirectoryCheck.Missing,
            { Owner: RootDirectoryOwner.AnotherUser } => RootDirectoryCheck.OwnedByAnotherUser,

            // The permissions of a symbolic link are not used: only the owner of the link and of its directory can replace it
            { Kind: RootDirectoryKind.SymbolicLink } => RootDirectoryCheck.Valid,
            { Kind: not RootDirectoryKind.Directory } => RootDirectoryCheck.NotADirectory,
            { Mode: var mode } when mode.HasFlag(UnixFileMode.StickyBit) => RootDirectoryCheck.Valid,
            { Mode: var mode } when mode.HasFlag(UnixFileMode.OtherWrite) => RootDirectoryCheck.WritableByOtherUsers,

            // Many Linux distributions give each user a private group, and make the new directories writable by the group (umask 002)
            { Mode: var mode, GroupId: var groupId } when mode.HasFlag(UnixFileMode.GroupWrite) && (groupId is null || !isPrivateGroup(groupId.Value)) => RootDirectoryCheck.WritableByOtherUsers,
            _ => RootDirectoryCheck.Valid,
        };
    }

    /// <summary>Reads the status of a path, without following a symbolic link.</summary>
    /// <returns>The status, or <see langword="null"/> when the path does not exist or cannot be read.</returns>
    [UnsupportedOSPlatform("windows")]
    internal static RootDirectoryStatus? GetStatus(FullPath path)
    {
        try
        {
            if (OperatingSystem.IsLinux() || OperatingSystem.IsAndroid())
                return GetLinuxStatus(path);

            if (OperatingSystem.IsMacOS() || OperatingSystem.IsIOS() || OperatingSystem.IsTvOS() || OperatingSystem.IsMacCatalyst())
                return GetDarwinStatus(path);
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            // The C library does not provide the function (an older version)
        }

        return GetManagedStatus(path);
    }

    /// <summary>Reads the status of a path with the .NET APIs, which do not give the owner of a file.</summary>
    [UnsupportedOSPlatform("windows")]
    internal static RootDirectoryStatus? GetManagedStatus(FullPath path)
    {
        try
        {
            // GetAttributes reads the symbolic link itself: ReparsePoint is set for a link, and Directory when its target is a directory
            var attributes = File.GetAttributes(path);
            if (attributes.HasFlag(FileAttributes.ReparsePoint))
                return new RootDirectoryStatus(RootDirectoryKind.SymbolicLink, Mode: default, RootDirectoryOwner.Unknown);

            if (!attributes.HasFlag(FileAttributes.Directory))
                return new RootDirectoryStatus(RootDirectoryKind.Other, Mode: default, RootDirectoryOwner.Unknown);

            return new RootDirectoryStatus(RootDirectoryKind.Directory, File.GetUnixFileMode(path.Value), RootDirectoryOwner.Unknown);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    [UnsupportedOSPlatform("windows")]
    private static RootDirectoryStatus? GetLinuxStatus(FullPath path)
    {
        // statx has the same layout on every architecture (lstat does not): stx_mask (uint32) at 0, stx_uid (uint32) at 20,
        // stx_gid (uint32) at 24 and stx_mode (uint16) at 28. The fields use the byte order of the machine.
        var pathBytes = ToNullTerminatedUtf8(path.Value);
        Span<byte> buffer = stackalloc byte[256];
        int result;
        unsafe
        {
            fixed (byte* pathPointer = pathBytes)
            fixed (byte* bufferPointer = buffer)
            {
                result = UnixInterop.Statx(LinuxAtFdCwd, pathPointer, LinuxAtSymlinkNoFollow, StatxFields, bufferPointer);
            }
        }

        // The path does not exist, or statx failed for another reason (a filter of the system calls can reject it): .NET
        // then tells whether the path exists
        if (result != 0)
            return GetManagedStatus(path);

        // The file system did not give the owner, the group or the mode
        var mask = BitConverter.ToUInt32(buffer);
        if ((mask & StatxFields) != StatxFields)
            return GetManagedStatus(path);

        var owner = BitConverter.ToUInt32(buffer[20..]);
        var group = BitConverter.ToUInt32(buffer[24..]);
        var mode = BitConverter.ToUInt16(buffer[28..]);
        return CreateStatus(mode, owner, group);
    }

    [UnsupportedOSPlatform("windows")]
    private static RootDirectoryStatus? GetDarwinStatus(FullPath path)
    {
        // struct stat with 64-bit inodes: st_mode (uint16) at 4, st_uid (uint32) at 16 and st_gid (uint32) at 20; 144 bytes
        var pathBytes = ToNullTerminatedUtf8(path.Value);
        Span<byte> buffer = stackalloc byte[256];
        int result;
        unsafe
        {
            fixed (byte* pathPointer = pathBytes)
            fixed (byte* bufferPointer = buffer)
            {
                // The x64 C library keeps lstat for the 32-bit inodes: the 64-bit version is lstat$INODE64
                result = RuntimeInformation.ProcessArchitecture == Architecture.X64 ? UnixInterop.DarwinLStatInode64(pathPointer, bufferPointer) : UnixInterop.DarwinLStat(pathPointer, bufferPointer);
            }
        }

        // The path does not exist, or lstat failed for another reason: .NET then tells whether the path exists
        if (result != 0)
            return GetManagedStatus(path);

        var mode = BitConverter.ToUInt16(buffer[4..]);
        var owner = BitConverter.ToUInt32(buffer[16..]);
        var group = BitConverter.ToUInt32(buffer[20..]);
        return CreateStatus(mode, owner, group);
    }

    /// <summary>Tells whether an access control list gives permissions to other users than the owner and the group of a path.</summary>
    /// <remarks>
    /// The mode of a file with such a list shows, as the permissions of the group, the highest permissions that the list gives to the group and
    /// to the users and groups it names. The access control lists of macOS are not read: they do not change the mode.
    /// </remarks>
    [UnsupportedOSPlatform("windows")]
    internal static bool HasAccessControlList(FullPath path)
    {
        if (!OperatingSystem.IsLinux())
            return false;

        var pathBytes = ToNullTerminatedUtf8(path.Value);
        try
        {
            unsafe
            {
                fixed (byte* pathPointer = pathBytes)
                fixed (byte* namePointer = "system.posix_acl_access\0"u8)
                {
                    // Without a buffer, the function returns the size of the attribute. It fails when the file has no list, or when the
                    // file system does not support them. A list that only has the entries of the mode is not stored as an attribute.
                    return UnixInterop.LGetXAttr(pathPointer, namePointer, value: null, size: 0) > 0;
                }
            }
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            // The list cannot be read, so it may exist
            return true;
        }
    }

    /// <summary>Returns the identifier of the user running the process, to give each user a root directory of their own.</summary>
    [UnsupportedOSPlatform("windows")]
    internal static uint GetCurrentUserId() => UnixInterop.GetEffectiveUserId();

    [UnsupportedOSPlatform("windows")]
    private static RootDirectoryStatus CreateStatus(int mode, uint ownerId, uint groupId)
    {
        var kind = (mode & FileTypeMask) switch
        {
            DirectoryFileType => RootDirectoryKind.Directory,
            SymbolicLinkFileType => RootDirectoryKind.SymbolicLink,
            _ => RootDirectoryKind.Other,
        };

        return new RootDirectoryStatus(kind, (UnixFileMode)(mode & PermissionMask), GetOwner(ownerId), groupId);
    }

    [UnsupportedOSPlatform("windows")]
    private static RootDirectoryOwner GetOwner(uint ownerId)
    {
        if (ownerId == GetCurrentUserId())
            return RootDirectoryOwner.CurrentUser;

        if (ownerId is 0)
            return RootDirectoryOwner.Administrator;

        // In a sandbox (Bubblewrap, Flatpak) or a rootless container, the root user of the host can have no identifier: "/" and "/tmp"
        // can then belong to the overflow user
        return UnixUserDatabase.IsMappedUser(ownerId) ? RootDirectoryOwner.AnotherUser : RootDirectoryOwner.Unmapped;
    }

    private static byte[] ToNullTerminatedUtf8(string path)
    {
        var bytes = new byte[Encoding.UTF8.GetByteCount(path) + 1];
        Encoding.UTF8.GetBytes(path, bytes);
        return bytes;
    }

    private static Exception CreateException(FullPath rootDirectory, RootDirectoryCheck check, Exception? innerException)
    {
        return check switch
        {
            RootDirectoryCheck.SymbolicLink => new UnauthorizedAccessException($"The temporary root directory '{rootDirectory}' is a symbolic link. Another user may have created it to redirect the temporary files: delete it, or use an explicit root directory.", innerException),
            RootDirectoryCheck.NotADirectory => new IOException($"The temporary root directory '{rootDirectory}' exists and is not a directory.", innerException),
            RootDirectoryCheck.OwnedByAnotherUser => new UnauthorizedAccessException($"The temporary root directory '{rootDirectory}' is owned by another user. Use an explicit root directory.", innerException),
            RootDirectoryCheck.AccessibleByOtherUsers => new UnauthorizedAccessException($"The temporary root directory '{rootDirectory}' is accessible to other users and its permissions cannot be restricted. Use an explicit root directory.", innerException),
            _ => new IOException($"The temporary root directory '{rootDirectory}' cannot be created.", innerException),
        };
    }

    private static Exception CreateParentException(FullPath rootDirectory, FullPath path, RootDirectoryCheck check)
    {
        return check switch
        {
            RootDirectoryCheck.NotADirectory => new IOException($"The temporary root directory '{rootDirectory}' cannot be used: '{path}' is not a directory."),
            RootDirectoryCheck.OwnedByAnotherUser => new UnauthorizedAccessException($"The temporary root directory '{rootDirectory}' cannot be used: '{path}' is owned by another user, who can replace the temporary files. Use a root directory whose parents belong to the current user or to root."),
            RootDirectoryCheck.WritableByOtherUsers => new UnauthorizedAccessException($"The temporary root directory '{rootDirectory}' cannot be used: '{path}' is writable by other users and does not have the sticky bit, so they can replace the temporary files. Restrict its permissions, or use another root directory."),
            _ => new DirectoryNotFoundException($"The temporary root directory '{rootDirectory}' cannot be used: '{path}' does not exist."),
        };
    }

#if NET11_0_OR_GREATER
    private static partial class UnixInterop
    {
        [LibraryImport("libc", EntryPoint = "statx")]
        [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
        internal static unsafe partial int Statx(int directory, byte* path, int flags, uint mask, byte* buffer);

        [LibraryImport("libc", EntryPoint = "lgetxattr")]
        [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
        internal static unsafe partial nint LGetXAttr(byte* path, byte* name, byte* value, nuint size);

        [LibraryImport("libc", EntryPoint = "lstat")]
        [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
        internal static unsafe partial int DarwinLStat(byte* path, byte* buffer);

        [LibraryImport("libc", EntryPoint = "lstat$INODE64")]
        [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
        internal static unsafe partial int DarwinLStatInode64(byte* path, byte* buffer);

        [LibraryImport("libc", EntryPoint = "geteuid")]
        [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
        internal static safe partial uint GetEffectiveUserId();
    }
#else
    [SuppressMessage("Interoperability", "SYSLIB1054:Use 'LibraryImportAttribute' instead of 'DllImportAttribute' to generate P/Invoke marshalling code at compile time", Justification = "The code generated by the LibraryImport generator of .NET 10 does not compile under the updated memory safety rules")]
    private static class UnixInterop
    {
        [DllImport("libc", EntryPoint = "statx", ExactSpelling = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
        internal static unsafe extern int Statx(int directory, byte* path, int flags, uint mask, byte* buffer);

        [DllImport("libc", EntryPoint = "lgetxattr", ExactSpelling = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
        internal static unsafe extern nint LGetXAttr(byte* path, byte* name, byte* value, nuint size);

        [DllImport("libc", EntryPoint = "lstat", ExactSpelling = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
        internal static unsafe extern int DarwinLStat(byte* path, byte* buffer);

        [DllImport("libc", EntryPoint = "lstat$INODE64", ExactSpelling = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
        internal static unsafe extern int DarwinLStatInode64(byte* path, byte* buffer);

        [DllImport("libc", EntryPoint = "geteuid", ExactSpelling = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
        internal static safe extern uint GetEffectiveUserId();
    }
#endif
}
