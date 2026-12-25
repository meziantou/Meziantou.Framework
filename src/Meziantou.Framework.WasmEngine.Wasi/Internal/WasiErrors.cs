namespace Meziantou.Framework.WasmEngine.Wasi.Internal;

/// <summary>Converts the exceptions of the operations to the error codes of WASI.</summary>
internal static class WasiErrors
{
    public static bool TryGetErrno(Exception exception, out WasiErrno errno)
    {
        errno = exception switch
        {
            WasiException wasi => wasi.Errno,
            FileNotFoundException or DirectoryNotFoundException => WasiErrno.NoEntry,
            PathTooLongException => WasiErrno.NameTooLong,
            UnauthorizedAccessException => WasiErrno.AccessDenied,
            NotSupportedException => WasiErrno.NotSupported,
            OutOfMemoryException => WasiErrno.NoMemory,
            IOException io => FromHResult(io.HResult),
            ArgumentException and not ArgumentNullException => WasiErrno.InvalidArgument,
            _ => WasiErrno.Success,
        };

        return errno != WasiErrno.Success;
    }

    private static WasiErrno FromHResult(int hresult)
    {
        if (OperatingSystem.IsWindows())
        {
            // The HRESULT of a Win32 error is 0x8007xxxx
            return (hresult & 0xFFFF0000) == 0x80070000 ? FromWin32Error(hresult & 0xFFFF) : WasiErrno.IOError;
        }

        // On the other platforms, the HRESULT is the errno of the platform
        return FromErrno(hresult);
    }

    /// <summary>Converts an errno of the platform (Linux or BSD numbers).</summary>
    public static WasiErrno FromErrno(int errno) => OperatingSystem.IsLinux() || OperatingSystem.IsAndroid() || OperatingSystem.IsBrowser() || OperatingSystem.IsWasi() ? FromLinuxErrno(errno) : FromBsdErrno(errno);

    /// <summary>Converts a Win32 error code.</summary>
    public static WasiErrno FromWin32Error(int error) => error switch
    {
        1 or 50 => WasiErrno.NotSupported, // INVALID_FUNCTION, NOT_SUPPORTED (a file system without hard links, such as FAT)
        2 or 3 or 15 or 53 or 67 or 161 => WasiErrno.NoEntry, // FILE_NOT_FOUND, PATH_NOT_FOUND, INVALID_DRIVE, BAD_NETPATH, BAD_NET_NAME, BAD_PATHNAME
        4 => WasiErrno.TooManyOpenFiles, // TOO_MANY_OPEN_FILES
        5 => WasiErrno.AccessDenied,
        6 => WasiErrno.BadFileDescriptor, // INVALID_HANDLE
        8 or 14 or 1455 => WasiErrno.NoMemory, // NOT_ENOUGH_MEMORY, OUTOFMEMORY, COMMITMENT_LIMIT
        17 => WasiErrno.CrossDevice, // NOT_SAME_DEVICE
        19 => WasiErrno.ReadOnlyFileSystem, // WRITE_PROTECT
        32 or 33 or 170 => WasiErrno.Busy, // SHARING_VIOLATION, LOCK_VIOLATION, BUSY
        39 or 112 => WasiErrno.NoSpace, // HANDLE_DISK_FULL, DISK_FULL
        80 or 183 => WasiErrno.Exists, // FILE_EXISTS, ALREADY_EXISTS
        87 or 123 => WasiErrno.InvalidArgument, // INVALID_PARAMETER, INVALID_NAME
        109 or 232 => WasiErrno.BrokenPipe, // BROKEN_PIPE, NO_DATA
        145 => WasiErrno.NotEmpty, // DIR_NOT_EMPTY
        206 => WasiErrno.NameTooLong, // FILENAME_EXCED_RANGE
        223 => WasiErrno.FileTooLarge, // FILE_TOO_LARGE
        267 => WasiErrno.NotDirectory, // DIRECTORY
        303 => WasiErrno.NoEntry, // DELETE_PENDING (a deleted file that is still open)
        4390 => WasiErrno.InvalidArgument, // NOT_A_REPARSE_POINT
        1314 => WasiErrno.NotPermitted, // PRIVILEGE_NOT_HELD (symbolic links)
        1142 => WasiErrno.TooManyLinks, // TOO_MANY_LINKS
        1295 or 1816 => WasiErrno.DiskQuota, // DISK_QUOTA_EXCEEDED, NOT_ENOUGH_QUOTA
        1450 => WasiErrno.TooManyOpenFilesInSystem, // NO_SYSTEM_RESOURCES
        1921 => WasiErrno.Loop, // CANT_RESOLVE_FILENAME
        _ => WasiErrno.IOError,
    };

    // The numbers up to 34 are the same on Linux and on the BSD systems (macOS, FreeBSD), but EAGAIN and EDEADLK
    private static WasiErrno FromCommonErrno(int errno) => errno switch
    {
        1 => WasiErrno.NotPermitted,
        2 => WasiErrno.NoEntry,
        4 => WasiErrno.Interrupted,
        5 => WasiErrno.IOError,
        6 => WasiErrno.NoDeviceOrAddress,
        9 => WasiErrno.BadFileDescriptor,
        12 => WasiErrno.NoMemory,
        13 => WasiErrno.AccessDenied,
        14 => WasiErrno.Fault,
        16 => WasiErrno.Busy,
        17 => WasiErrno.Exists,
        18 => WasiErrno.CrossDevice,
        19 => WasiErrno.NoDevice,
        20 => WasiErrno.NotDirectory,
        21 => WasiErrno.IsDirectory,
        22 => WasiErrno.InvalidArgument,
        23 => WasiErrno.TooManyOpenFilesInSystem,
        24 => WasiErrno.TooManyOpenFiles,
        25 => WasiErrno.NotTerminal,
        26 => WasiErrno.TextFileBusy,
        27 => WasiErrno.FileTooLarge,
        28 => WasiErrno.NoSpace,
        29 => WasiErrno.InvalidSeek,
        30 => WasiErrno.ReadOnlyFileSystem,
        31 => WasiErrno.TooManyLinks,
        32 => WasiErrno.BrokenPipe,
        _ => WasiErrno.IOError,
    };

    internal static WasiErrno FromLinuxErrno(int errno) => errno switch
    {
        11 => WasiErrno.Again,
        35 => WasiErrno.Deadlock,
        36 => WasiErrno.NameTooLong,
        37 => WasiErrno.NoLock,
        38 => WasiErrno.NotImplemented,
        39 => WasiErrno.NotEmpty,
        40 => WasiErrno.Loop,
        75 => WasiErrno.Overflow,
        84 => WasiErrno.IllegalByteSequence,
        95 => WasiErrno.NotSupported,
        110 => WasiErrno.TimedOut,
        116 => WasiErrno.Stale,
        122 => WasiErrno.DiskQuota,
        _ => FromCommonErrno(errno),
    };

    internal static WasiErrno FromBsdErrno(int errno) => errno switch
    {
        11 => WasiErrno.Deadlock,
        35 => WasiErrno.Again,
        45 or 102 => WasiErrno.NotSupported, // ENOTSUP, EOPNOTSUPP
        60 => WasiErrno.TimedOut,
        62 => WasiErrno.Loop,
        63 => WasiErrno.NameTooLong,
        66 => WasiErrno.NotEmpty,
        69 => WasiErrno.DiskQuota,
        70 => WasiErrno.Stale,
        77 => WasiErrno.NoLock,
        78 => WasiErrno.NotImplemented,
        84 => WasiErrno.Overflow,
        92 => WasiErrno.IllegalByteSequence,
        _ => FromCommonErrno(errno),
    };
}
