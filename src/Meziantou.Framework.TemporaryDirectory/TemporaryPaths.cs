using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;

namespace Meziantou.Framework;

/// <summary>Creates the directories and files backing <c>TemporaryDirectory</c> and <c>TemporaryFile</c> so that other users cannot read them.</summary>
internal static partial class TemporaryPaths
{
    private const UnixFileMode OwnerOnlyDirectoryMode = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
    private const UnixFileMode OwnerOnlyFileMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;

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

    /// <summary>Creates the root directory, or validates it when it already exists.</summary>
    /// <exception cref="UnauthorizedAccessException">The root directory is a symbolic link, belongs to another user, or is accessible to other users and its permissions cannot be restricted.</exception>
    /// <exception cref="IOException">The root directory exists and is not a directory.</exception>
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
        // symbolic link, and the root is used only when it is a directory of the current user.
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
            // The root is a directory of the current user, which other users cannot rename or replace in a temporary folder
            // that has the sticky bit, so chmod changes this directory and not the target of a symbolic link. An older
            // version of the library, or another tool, may have created it with the default permissions.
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
        var parent = path.Parent;
        if (!parent.IsEmpty)
        {
            CreateDirectory(parent);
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
            { IsOwnedByCurrentUser: false } => RootDirectoryCheck.OwnedByAnotherUser,
            { Mode: var mode } when (mode & ~OwnerOnlyDirectoryMode) != UnixFileMode.None => RootDirectoryCheck.AccessibleByOtherUsers,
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
                return new RootDirectoryStatus(RootDirectoryKind.SymbolicLink, Mode: default, IsOwnedByCurrentUser: null);

            if (!attributes.HasFlag(FileAttributes.Directory))
                return new RootDirectoryStatus(RootDirectoryKind.Other, Mode: default, IsOwnedByCurrentUser: null);

            return new RootDirectoryStatus(RootDirectoryKind.Directory, File.GetUnixFileMode(path.Value), IsOwnedByCurrentUser: null);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    [UnsupportedOSPlatform("windows")]
    private static RootDirectoryStatus? GetLinuxStatus(FullPath path)
    {
        // statx has the same layout on every architecture (lstat does not): stx_mask (uint32) at 0, stx_uid (uint32) at 20
        // and stx_mode (uint16) at 28. The fields use the byte order of the machine.
        var pathBytes = ToNullTerminatedUtf8(path.Value);
        Span<byte> buffer = stackalloc byte[256];
        int result;
        unsafe
        {
            fixed (byte* pathPointer = pathBytes)
            fixed (byte* bufferPointer = buffer)
            {
                result = UnixInterop.Statx(LinuxAtFdCwd, pathPointer, LinuxAtSymlinkNoFollow, StatxType | StatxMode | StatxUid, bufferPointer);
            }
        }

        // The path does not exist, or statx failed for another reason (a filter of the system calls can reject it): .NET
        // then tells whether the path exists
        if (result != 0)
            return GetManagedStatus(path);

        // The file system did not give the owner or the mode
        var mask = BitConverter.ToUInt32(buffer);
        if ((mask & (StatxType | StatxMode | StatxUid)) != (StatxType | StatxMode | StatxUid))
            return GetManagedStatus(path);

        var owner = BitConverter.ToUInt32(buffer[20..]);
        var mode = BitConverter.ToUInt16(buffer[28..]);
        return CreateStatus(mode, owner);
    }

    [UnsupportedOSPlatform("windows")]
    private static RootDirectoryStatus? GetDarwinStatus(FullPath path)
    {
        // struct stat with 64-bit inodes: st_mode (uint16) at 4 and st_uid (uint32) at 16; 144 bytes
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
        return CreateStatus(mode, owner);
    }

    /// <summary>Returns the identifier of the user running the process, to give each user a root directory of their own.</summary>
    [UnsupportedOSPlatform("windows")]
    internal static uint GetCurrentUserId() => UnixInterop.GetEffectiveUserId();

    private static RootDirectoryStatus CreateStatus(int mode, uint owner)
    {
        var kind = (mode & FileTypeMask) switch
        {
            DirectoryFileType => RootDirectoryKind.Directory,
            SymbolicLinkFileType => RootDirectoryKind.SymbolicLink,
            _ => RootDirectoryKind.Other,
        };

        return new RootDirectoryStatus(kind, (UnixFileMode)(mode & PermissionMask), owner == UnixInterop.GetEffectiveUserId());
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

#if NET11_0_OR_GREATER
    private static partial class UnixInterop
    {
        [LibraryImport("libc", EntryPoint = "statx")]
        [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
        internal static unsafe partial int Statx(int directory, byte* path, int flags, uint mask, byte* buffer);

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
