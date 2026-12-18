using System.Runtime.InteropServices;

namespace Meziantou.Framework.JavaScriptEngine;

/// <summary>
/// A range of addresses reserved in the virtual memory of the process, whose pages are committed on demand from its start:
/// the address of the range never changes, and only the committed pages use memory. The committed pages are zeroed by the
/// operating system. The range is released by <see cref="SafeHandle.Dispose()"/> or by the finalizer.
/// </summary>
internal sealed partial class VirtualMemoryReservation : SafeHandle
{
    private readonly nuint _reservedByteLength;
    private nuint _committedByteLength;

    private VirtualMemoryReservation(nint address, nuint reservedByteLength)
        : base(invalidHandleValue: 0, ownsHandle: true)
    {
        SetHandle(address);
        _reservedByteLength = reservedByteLength;
    }

    /// <summary>Gets whether the virtual memory of the platform can be reserved.</summary>
    public static bool IsSupported => OperatingSystem.IsWindows() || OperatingSystem.IsLinux() || OperatingSystem.IsMacOS();

    public override bool IsInvalid => handle == 0;

    /// <summary>Gets the address of the first byte of the range.</summary>
    public nint Address => handle;

    /// <summary>Gets the number of committed bytes from the start of the range (a multiple of the page size).</summary>
    public nuint CommittedByteLength => _committedByteLength;

    /// <summary>Reserves a range of <paramref name="byteLength"/> bytes (rounded up to the page size), or returns null when it cannot be reserved.</summary>
    public static VirtualMemoryReservation? TryReserve(nuint byteLength)
    {
        if (!IsSupported || byteLength == 0)
            return null;

        var reserved = RoundUpToPageSize(byteLength);
        if (reserved < byteLength)
            return null;

        nint address;
        try
        {
            address = Reserve(reserved);
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            return null;
        }

        return address == 0 ? null : new VirtualMemoryReservation(address, reserved);
    }

    /// <summary>
    /// Commits the pages of the first <paramref name="byteLength"/> bytes of the range (they are zeroed the first time), and
    /// returns false when they cannot be committed. The calls must not be concurrent.
    /// </summary>
    public bool TryCommit(nuint byteLength)
    {
        if (byteLength <= _committedByteLength)
            return true;

        if (byteLength > _reservedByteLength)
            return false;

        var committed = RoundUpToPageSize(byteLength);
        var success = false;
        DangerousAddRef(ref success);
        try
        {
            if (!Commit(handle + (nint)_committedByteLength, committed - _committedByteLength))
                return false;
        }
        finally
        {
            DangerousRelease();
        }

        GC.AddMemoryPressure((long)(committed - _committedByteLength));
        _committedByteLength = committed;
        return true;
    }

    protected override bool ReleaseHandle()
    {
        var released = Release(handle, _reservedByteLength);
        if (_committedByteLength != 0)
        {
            GC.RemoveMemoryPressure((long)_committedByteLength);
        }

        return released;
    }

    private static nuint RoundUpToPageSize(nuint byteLength)
    {
        var pageSize = (nuint)Environment.SystemPageSize;
        return (byteLength + pageSize - 1) & ~(pageSize - 1);
    }

    private static nint Reserve(nuint byteLength)
    {
        if (OperatingSystem.IsWindows())
            return unsafe(WindowsInterop.VirtualAlloc(0, byteLength, WindowsConstants.MemReserve, WindowsConstants.PageNoAccess));

        // The pages are not accessible until they are committed. MAP_NORESERVE: the reserved pages do not count against the
        // commit limit of Linux (the committed pages do, once they are writable).
        var flags = OperatingSystem.IsMacOS() ? UnixConstants.MapPrivate | UnixConstants.MapAnonymousDarwin : UnixConstants.MapPrivate | UnixConstants.MapAnonymousLinux | UnixConstants.MapNoReserveLinux;
        var address = unsafe(UnixInterop.Mmap(0, byteLength, UnixConstants.ProtNone, flags, fd: -1, offset: 0));
        return address == UnixConstants.MapFailed ? 0 : address;
    }

    private static bool Commit(nint address, nuint byteLength)
    {
        if (OperatingSystem.IsWindows())
            return unsafe(WindowsInterop.VirtualAlloc(address, byteLength, WindowsConstants.MemCommit, WindowsConstants.PageReadWrite)) != 0;

        return unsafe(UnixInterop.Mprotect(address, byteLength, UnixConstants.ProtRead | UnixConstants.ProtWrite)) == 0;
    }

    private static bool Release(nint address, nuint byteLength)
    {
        if (OperatingSystem.IsWindows())
            return unsafe(WindowsInterop.VirtualFree(address, 0, WindowsConstants.MemRelease)) != 0;

        return unsafe(UnixInterop.Munmap(address, byteLength)) == 0;
    }

    private static class WindowsConstants
    {
        public const uint MemCommit = 0x1000;
        public const uint MemReserve = 0x2000;
        public const uint MemRelease = 0x8000;
        public const uint PageNoAccess = 0x01;
        public const uint PageReadWrite = 0x04;
    }

    private static class UnixConstants
    {
        public const int ProtNone = 0;
        public const int ProtRead = 1;
        public const int ProtWrite = 2;
        public const int MapPrivate = 0x02;
        public const int MapAnonymousLinux = 0x20;
        public const int MapNoReserveLinux = 0x4000;
        public const int MapAnonymousDarwin = 0x1000;
        public const nint MapFailed = -1;
    }

    // The functions change the memory of the process at any address: they are unsafe to call
#if NET11_0_OR_GREATER
    private static partial class WindowsInterop
    {
        [LibraryImport("kernel32.dll", SetLastError = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        public static unsafe partial nint VirtualAlloc(nint address, nuint size, uint allocationType, uint protect);

        [LibraryImport("kernel32.dll", SetLastError = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        public static unsafe partial int VirtualFree(nint address, nuint size, uint freeType);
    }

    private static partial class UnixInterop
    {
        [LibraryImport("libc", EntryPoint = "mmap", SetLastError = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
        public static unsafe partial nint Mmap(nint address, nuint length, int protection, int flags, int fd, nint offset);

        [LibraryImport("libc", EntryPoint = "mprotect", SetLastError = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
        public static unsafe partial int Mprotect(nint address, nuint length, int protection);

        [LibraryImport("libc", EntryPoint = "munmap", SetLastError = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
        public static unsafe partial int Munmap(nint address, nuint length);
    }
#else
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Interoperability", "SYSLIB1054:Use 'LibraryImportAttribute' instead of 'DllImportAttribute' to generate P/Invoke marshalling code at compile time", Justification = "The code generated by the LibraryImport generator of .NET 10 does not compile under the updated memory safety rules")]
    private static class WindowsInterop
    {
        [DllImport("kernel32.dll", SetLastError = true, ExactSpelling = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        public static unsafe extern nint VirtualAlloc(nint address, nuint size, uint allocationType, uint protect);

        [DllImport("kernel32.dll", SetLastError = true, ExactSpelling = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        public static unsafe extern int VirtualFree(nint address, nuint size, uint freeType);
    }

    [System.Diagnostics.CodeAnalysis.SuppressMessage("Interoperability", "SYSLIB1054:Use 'LibraryImportAttribute' instead of 'DllImportAttribute' to generate P/Invoke marshalling code at compile time", Justification = "The code generated by the LibraryImport generator of .NET 10 does not compile under the updated memory safety rules")]
    private static class UnixInterop
    {
        [DllImport("libc", EntryPoint = "mmap", SetLastError = true, ExactSpelling = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
        public static unsafe extern nint Mmap(nint address, nuint length, int protection, int flags, int fd, nint offset);

        [DllImport("libc", EntryPoint = "mprotect", SetLastError = true, ExactSpelling = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
        public static unsafe extern int Mprotect(nint address, nuint length, int protection);

        [DllImport("libc", EntryPoint = "munmap", SetLastError = true, ExactSpelling = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
        public static unsafe extern int Munmap(nint address, nuint length);
    }
#endif
}
