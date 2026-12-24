using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Windows.Win32;
using Windows.Win32.Storage.FileSystem;

namespace Meziantou.Framework;

internal static partial class CanonicalPath
{
    public static bool TryGetCanonicalPath(string path, [NotNullWhen(true)] out string? canonicalPath)
    {
        if (OperatingSystem.IsWindowsVersionAtLeast(6, 0, 6000))
        {
            return WindowsCanonicalPath.TryGetCanonicalPath(path, out canonicalPath);
        }

        return UnixCanonicalPath.TryGetCanonicalPath(path, out canonicalPath);
    }

    [SupportedOSPlatform("windows6.0.6000")]
    internal static class WindowsCanonicalPath
    {
        /// <summary>Gets the canonical path, as an extended path (<c>\\?\</c>): the name of a file can end with a dot or a space.</summary>
        public static bool TryGetCanonicalPath(string path, [NotNullWhen(true)] out string? canonicalPath)
        {
            return TryGetCanonicalPath(path, GETFINALPATHNAMEBYHANDLE_FLAGS.VOLUME_NAME_DOS, out canonicalPath);
        }

        /// <summary>Same as <see cref="TryGetCanonicalPath(string, out string?)"/>, but a volume path (<c>\\?\Volume{...}\</c>) stays a volume path.</summary>
        public static bool TryGetCanonicalPathWithSameRoot(string path, [NotNullWhen(true)] out string? canonicalPath)
        {
            if (path.StartsWith(@"\\?\Volume{", StringComparison.OrdinalIgnoreCase) && TryGetCanonicalPath(path, GETFINALPATHNAMEBYHANDLE_FLAGS.VOLUME_NAME_GUID, out canonicalPath))
                return true;

            return TryGetCanonicalPath(path, out canonicalPath);
        }

        private static bool TryGetCanonicalPath(string path, GETFINALPATHNAMEBYHANDLE_FLAGS volumeName, [NotNullWhen(true)] out string? canonicalPath)
        {
            using var handle = PInvoke.CreateFile(
                PathInternal.EnsureExtendedPrefixIfNeeded(path),
                dwDesiredAccess: 0,
                FILE_SHARE_MODE.FILE_SHARE_READ | FILE_SHARE_MODE.FILE_SHARE_WRITE | FILE_SHARE_MODE.FILE_SHARE_DELETE,
                lpSecurityAttributes: null,
                FILE_CREATION_DISPOSITION.OPEN_EXISTING,
                FILE_FLAGS_AND_ATTRIBUTES.FILE_FLAG_BACKUP_SEMANTICS,
                hTemplateFile: null);
            if (handle.IsInvalid)
            {
                canonicalPath = null;
                return false;
            }

            var bufferSize = (int)PInvoke.MAX_PATH;
            while (true)
            {
                var buffer = new char[bufferSize];
                var result = PInvoke.GetFinalPathNameByHandle(handle, buffer, GETFINALPATHNAMEBYHANDLE_FLAGS.FILE_NAME_NORMALIZED | volumeName);
                if (result == 0)
                {
                    canonicalPath = null;
                    return false;
                }

                if (result >= buffer.Length)
                {
                    bufferSize = checked((int)result + 1);
                    continue;
                }

                canonicalPath = new string(buffer, 0, (int)result);
                return true;
            }
        }
    }

    private static partial class UnixCanonicalPath
    {
        public static bool TryGetCanonicalPath(string path, [NotNullWhen(true)] out string? canonicalPath)
        {
            var pathBytes = Encoding.UTF8.GetBytes(path + '\0');
            IntPtr pointer;
            unsafe
            {
                fixed (byte* pathPointer = pathBytes)
                {
                    pointer = Interop.RealPath(pathPointer, IntPtr.Zero);
                }
            }

            if (pointer == IntPtr.Zero)
            {
                canonicalPath = null;
                return false;
            }

            try
            {
                canonicalPath = unsafe(Marshal.PtrToStringUTF8(pointer));
                return canonicalPath is not null;
            }
            finally
            {
                unsafe
                {
                    Interop.Free(pointer);
                }
            }
        }

        private static partial class Interop
        {
#if NET11_0_OR_GREATER
            [LibraryImport("libc", EntryPoint = "realpath", SetLastError = true)]
            [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
            internal static unsafe partial IntPtr RealPath(byte* path, IntPtr resolvedPath);

            [LibraryImport("libc", EntryPoint = "free", SetLastError = false)]
            [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
            internal static unsafe partial void Free(IntPtr pointer);
#else
            [DllImport("libc", EntryPoint = "realpath", ExactSpelling = true, SetLastError = true)]
            [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
            [SuppressMessage("Interoperability", "SYSLIB1054:Use 'LibraryImportAttribute' instead of 'DllImportAttribute' to generate P/Invoke marshalling code at compile time", Justification = "The code generated by the LibraryImport generator of .NET 10 does not compile under the updated memory safety rules")]
            internal static unsafe extern IntPtr RealPath(byte* path, IntPtr resolvedPath);

            [DllImport("libc", EntryPoint = "free", ExactSpelling = true, SetLastError = false)]
            [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
            [SuppressMessage("Interoperability", "SYSLIB1054:Use 'LibraryImportAttribute' instead of 'DllImportAttribute' to generate P/Invoke marshalling code at compile time", Justification = "The code generated by the LibraryImport generator of .NET 10 does not compile under the updated memory safety rules")]
            internal static unsafe extern void Free(IntPtr pointer);
#endif
        }
    }
}
