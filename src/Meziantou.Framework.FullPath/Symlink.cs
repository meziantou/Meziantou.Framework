using System.Buffers;
using System.Buffers.Binary;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Windows.Wdk.Storage.FileSystem;
using Windows.Win32;
using Windows.Win32.Storage.FileSystem;

namespace Meziantou.Framework;

internal static partial class Symlink
{
    public static bool IsSymbolicLink(string path)
    {
        if (OperatingSystem.IsWindowsVersionAtLeast(5, 1, 2600))
        {
            return WindowsSymlink.IsSymbolicLink(path);
        }
        else
        {
            return UnixSymlink.IsSymbolicLink(path);
        }
    }

    public static bool TryGetSymLinkTarget(string path, [NotNullWhen(true)] out string? target)
    {
        if (OperatingSystem.IsWindowsVersionAtLeast(5, 1, 2600))
        {
            return WindowsSymlink.TryGetSymLinkTarget(path, out target);
        }
        else
        {
            return UnixSymlink.TryGetSymLinkTarget(path, out target);
        }
    }

    private static bool ContainsParentDirectorySegment(string path)
    {
        var remaining = path.AsSpan();
        while (!remaining.IsEmpty)
        {
            var separatorIndex = remaining.IndexOfAny(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            var segment = separatorIndex < 0 ? remaining : remaining[..separatorIndex];
            if (segment is "..")
                return true;

            if (separatorIndex < 0)
                break;

            remaining = remaining[(separatorIndex + 1)..];
        }

        return false;
    }

    private static partial class UnixSymlink
    {
        internal static bool TryGetSymLinkTarget(string path, [NotNullWhen(true)] out string? target)
        {
            if (TryReadLink(path, out var linkTarget))
            {
                var root = Path.GetDirectoryName(path);
                target = root is null ? linkTarget : ResolveRelativeTarget(root, linkTarget);

                return true;
            }

            target = null;
            return false;
        }

        internal static bool IsSymbolicLink(string path)
        {
            return TryReadLink(path, out _);
        }

        /// <summary>Resolves a relative symbolic link target against the directory that contains the link.</summary>
        private static string ResolveRelativeTarget(string linkDirectory, string linkTarget)
        {
            var combined = Path.Combine(linkDirectory, linkTarget);

            // Without a ".." segment the combined path opens the same file as the link does, whatever the directory is made
            // of, so the extra work is only needed for the targets that can walk out of it
            if (!ContainsParentDirectorySegment(linkTarget))
                return combined;

            // Normalizing "dir/../name" lexically cancels "dir" even when it is a symbolic link, which makes the result name
            // a different file than the one the link opens. Canonicalizing the directory of the combined path resolves those
            // links first, and covers a link the target itself walks through before the ".." segment.
            var directory = Path.GetDirectoryName(combined);
            if (!string.IsNullOrEmpty(directory) && CanonicalPath.TryGetCanonicalPath(directory, out var canonicalDirectory))
                return Path.Combine(canonicalDirectory, Path.GetFileName(combined));

            // A dangling or unreadable component cannot be canonicalized, so the lexical result is the best answer available
            return combined;
        }

        private static bool TryReadLink(string path, [NotNullWhen(true)] out string? target)
        {
            var pathBytes = Encoding.UTF8.GetBytes(path + '\0');
            var bufferSize = 256;
            while (true)
            {
                var buffer = ArrayPool<byte>.Shared.Rent(bufferSize);
                try
                {
                    nint bytesRead;
                    unsafe
                    {
                        fixed (byte* pathPointer = pathBytes)
                        fixed (byte* bufferPointer = buffer)
                        {
                            bytesRead = Interop.ReadLink(pathPointer, bufferPointer, (nuint)buffer.Length);
                        }
                    }

                    if (bytesRead < 0)
                    {
                        target = null;
                        return false;
                    }

                    if (bytesRead >= buffer.Length)
                    {
                        bufferSize = checked(buffer.Length * 2);
                        continue;
                    }

                    target = Encoding.UTF8.GetString(buffer, 0, (int)bytesRead);
                    return true;
                }
                finally
                {
                    ArrayPool<byte>.Shared.Return(buffer);
                }
            }
        }

        private static partial class Interop
        {
#if NET11_0_OR_GREATER
            [LibraryImport("libc", EntryPoint = "readlink", SetLastError = true)]
            [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
            internal static unsafe partial nint ReadLink(byte* path, byte* buffer, nuint bufferSize);
#else
            [DllImport("libc", EntryPoint = "readlink", ExactSpelling = true, SetLastError = true)]
            [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
            [SuppressMessage("Interoperability", "SYSLIB1054:Use 'LibraryImportAttribute' instead of 'DllImportAttribute' to generate P/Invoke marshalling code at compile time", Justification = "The code generated by the LibraryImport generator of .NET 10 does not compile under the updated memory safety rules")]
            internal static unsafe extern nint ReadLink(byte* path, byte* buffer, nuint bufferSize);
#endif
        }
    }

    [SupportedOSPlatform("windows5.1.2600")]
    private static class WindowsSymlink
    {
        // CsWin32 only generates these as members of WIN32_ERROR, and that enum carries a few thousand values into the
        // assembly for the three that are needed here
        private const int ERROR_SUCCESS = 0x0;
        private const int ERROR_ACCESS_DENIED = 0x5;
        private const int ERROR_INSUFFICIENT_BUFFER = 0x7A;
        private const int ERROR_MORE_DATA = 0xEA;

        /// <summary>
        /// Byte offset of <c>PathBuffer</c> in <see cref="REPARSE_DATA_BUFFER"/>. The name offsets a symbolic link
        /// reparse point reports are relative to it. It is not the size of the structure: that also counts the first
        /// element of the variable length path buffer and the padding the element needs.
        /// </summary>
        private static readonly int ReparseDataHeaderLength = GetReparseDataHeaderLength();

        private static int GetReparseDataHeaderLength()
        {
            var buffer = default(REPARSE_DATA_BUFFER);
            return unsafe((int)Unsafe.ByteOffset(
                ref Unsafe.As<REPARSE_DATA_BUFFER, byte>(ref buffer),
                ref Unsafe.As<char, byte>(ref buffer.SymbolicLinkReparseBuffer.PathBuffer.e0)));
        }

        public static bool TryGetSymLinkTarget(string path, [NotNullWhen(true)] out string? target)
        {
            if (!TryReadLink(path, out target, out var isRelative, out _))
                return false;

            if (isRelative)
            {
                target = ResolveRelativeTarget(path, target);
            }

            return true;
        }

        internal static bool IsSymbolicLink(string path)
        {
            if (TryReadLink(path, out _, out _, out var isAccessDenied))
                return true;

            // The user can have the right to list the folder, and not the right to open the link
            return isAccessDenied && IsListedAsSymbolicLink(path);
        }

        /// <summary>Indicates whether the folder of the path lists it as a symbolic link. The file itself is not opened.</summary>
        private static bool IsListedAsSymbolicLink(string path)
        {
            // The search handles these characters as wildcards. No file has them in its name.
            if (Path.GetFileName(path.AsSpan()).IndexOfAny("*?<>\"") >= 0)
                return false;

            var findData = default(WIN32_FIND_DATAW);

            // FindExInfoBasic skips the short name, which this code does not read and which costs time to compute
            using var handle = unsafe(PInvoke.FindFirstFileEx(
                PathInternal.EnsureExtendedPrefixIfNeeded(path),
                FINDEX_INFO_LEVELS.FindExInfoBasic,
                &findData,
                FINDEX_SEARCH_OPS.FindExSearchNameMatch,
                dwAdditionalFlags: default));

            // dwReserved0 holds the reparse tag, so it must be compared for equality.
            // A bitwise test would also match other reparse points such as junctions (IO_REPARSE_TAG_MOUNT_POINT).
            return !handle.IsInvalid &&
                ((FileAttributes)findData.dwFileAttributes).HasFlag(FileAttributes.ReparsePoint) &&
                findData.dwReserved0 == PInvoke.IO_REPARSE_TAG_SYMLINK;
        }

        /// <summary>
        /// Indicates whether the path can name something else than a file, such as <c>\\.\COM1</c> or <c>\\.\pipe\name</c>. Opening it has
        /// effects: it connects to the named pipe, or it takes the serial port.
        /// </summary>
        private static bool CanBeDevice(string path)
        {
            var remaining = path.AsSpan();
            if (PathInternal.IsDevice(path))
            {
                remaining = remaining[PathInternal.DevicePrefixLength..];
                if (remaining is [_, ':', '\\', ..] || remaining.StartsWith("Volume{", StringComparison.OrdinalIgnoreCase))
                    return false;

                if (!remaining.StartsWith(@"UNC\", StringComparison.OrdinalIgnoreCase))
                    return true;

                remaining = remaining[@"UNC\".Length..];
            }
            else if (path.StartsWith(PathInternal.UncPathPrefix, StringComparison.Ordinal))
            {
                remaining = remaining[PathInternal.UncPathPrefix.Length..];
            }
            else
            {
                return false;
            }

            // The named pipes of a computer are in a share: @"\\server\pipe\name"
            var share = remaining[(remaining.IndexOf('\\') + 1)..];
            return share.StartsWith(@"pipe\", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>Resolves the target of a relative symbolic link, without using the current directory of the process.</summary>
        private static string ResolveRelativeTarget(string linkPath, string linkTarget)
        {
            // The target names the exact file, so its last dot or space must not be removed. An extended path keeps it.
            var extendedPath = PathInternal.EnsureExtendedPrefix(linkPath);
            var directory = Path.GetDirectoryName(extendedPath) ?? extendedPath;

            // A target such as @"\dir\file" is relative to the volume of the link
            var isRelativeToVolume = linkTarget is ['\\' or '/', ..];

            // Windows resolves the links of the folder before the ".." segments of the target, and these links can point to
            // another volume. The segments of the target itself are resolved lexically.
            if ((isRelativeToVolume || ContainsParentDirectorySegment(linkTarget)) &&
                OperatingSystem.IsWindowsVersionAtLeast(6, 0, 6000) &&
                CanonicalPath.WindowsCanonicalPath.TryGetCanonicalPathWithSameRoot(directory, out var canonicalDirectory))
            {
                directory = canonicalDirectory;
            }

            return Path.Join(isRelativeToVolume ? Path.GetPathRoot(directory) : directory, linkTarget);
        }

        // Adapted from dotnet/runtime's reparse point reader, licensed to the .NET Foundation under one or more
        // agreements. The .NET Foundation licenses this file to you under the MIT license.
        // Source: https://github.com/dotnet/runtime/blob/main/src/libraries/System.Private.CoreLib/src/System/IO/FileSystem.Windows.cs
        /// <summary>Reads the target that the symbolic link stores.</summary>
        /// <remarks>
        /// The link itself is opened, instead of being searched with <c>FindFirstFileEx</c>: the search handles the wildcards,
        /// and it does not find a file whose path goes through some chains of absolute and relative links.
        /// </remarks>
        private static bool TryReadLink(string path, [NotNullWhen(true)] out string? target, out bool isRelative, out bool isAccessDenied)
        {
            target = null;
            isRelative = false;
            isAccessDenied = false;

            if (CanBeDevice(path) && !IsListedAsSymbolicLink(path))
                return false;

            // https://docs.microsoft.com/en-us/windows-hardware/drivers/ifs/fsctl-get-reparse-point
            using var handle = PInvoke.CreateFile(
                PathInternal.EnsureExtendedPrefixIfNeeded(path),
                dwDesiredAccess: 0,                                                   // No file access required, this avoids file in use
                FILE_SHARE_MODE.FILE_SHARE_READ | FILE_SHARE_MODE.FILE_SHARE_WRITE |
                    FILE_SHARE_MODE.FILE_SHARE_DELETE,                                // Share all access
                lpSecurityAttributes: null,
                FILE_CREATION_DISPOSITION.OPEN_EXISTING,
                FILE_FLAGS_AND_ATTRIBUTES.FILE_FLAG_OPEN_REPARSE_POINT |              // Open the reparse point, not its target
                    FILE_FLAGS_AND_ATTRIBUTES.FILE_FLAG_BACKUP_SEMANTICS,             // Permit opening of directories
                hTemplateFile: null);

            // The path does not exist, or its access is denied
            if (handle.IsInvalid)
            {
                isAccessDenied = Marshal.GetLastWin32Error() is ERROR_ACCESS_DENIED;
                return false;
            }

            var bufferSize = ReparseDataHeaderLength + (int)PInvoke.MAX_PATH;

            while (true)
            {
                var buffer = ArrayPool<byte>.Shared.Rent(bufferSize);
                try
                {
                    // DeviceIoControl only takes the overlapped structure as a pointer, so the call needs an unsafe
                    // context. Nothing else in this method does.
                    bool succeeded;
                    uint bytesRead;
                    unsafe
                    {
                        succeeded = PInvoke.DeviceIoControl(handle, PInvoke.FSCTL_GET_REPARSE_POINT, lpInBuffer: default, buffer, out bytesRead, lpOverlapped: null);
                    }

                    var result = succeeded ? 0 : Marshal.GetLastWin32Error();

                    // The file is not a reparse point, or its file system does not support them
                    if (result is not ERROR_SUCCESS and not ERROR_INSUFFICIENT_BUFFER and not ERROR_MORE_DATA)
                        return false;

                    ReadOnlySpan<byte> validBuffer = buffer.AsSpan()[..(int)bytesRead];

                    // The tag must be compared for equality: the other reparse points, such as junctions
                    // (IO_REPARSE_TAG_MOUNT_POINT), have another structure, which can be shorter
                    if (validBuffer.Length >= sizeof(uint) && BinaryPrimitives.ReadUInt32LittleEndian(validBuffer) != PInvoke.IO_REPARSE_TAG_SYMLINK)
                        return false;

                    if (validBuffer.Length < ReparseDataHeaderLength)
                    {
                        if (result == ERROR_SUCCESS)
                        {
                            // didn't read enough for header
                            throw new InvalidDataException("FSCTL_GET_REPARSE_POINT did not return sufficient data");
                        }

                        // can't read header, guess at buffer length
                        bufferSize = checked(buffer.Length + (int)PInvoke.MAX_PATH);
                        continue;
                    }

                    // The rented array is always at least as long as the fixed part of the structure, so the header can be
                    // read in place. Only the fields before PathBuffer are touched until the payload length is validated.
                    ref var reparseData = ref unsafe(Unsafe.As<byte, REPARSE_DATA_BUFFER>(ref MemoryMarshal.GetArrayDataReference(buffer)));
                    ref var header = ref reparseData.SymbolicLinkReparseBuffer;

                    // we only care about SubstituteName.
                    // Per https://docs.microsoft.com/en-us/openspecs/windows_protocols/ms-fscc/b41f1cbf-10df-4a47-98d4-1c52a833d913 print name is only valid for displaying to the user
                    bufferSize = ReparseDataHeaderLength + header.SubstituteNameOffset + header.SubstituteNameLength;
                    // bufferSize = ReparseDataHeaderLength + Math.Max(header.SubstituteNameOffset + header.SubstituteNameLength, header.PrintNameOffset + header.PrintNameLength);

                    if (bytesRead >= bufferSize)
                    {
                        // got entire payload with valid header.
                        target = Encoding.Unicode.GetString(validBuffer.Slice(ReparseDataHeaderLength + header.SubstituteNameOffset, header.SubstituteNameLength));
                        isRelative = (header.Flags & Windows.Wdk.PInvoke.SYMLINK_FLAG_RELATIVE) != 0;
                        return true;
                    }

                    // The next iteration rents a buffer of at least bufferSize. If that does not exceed the buffer we
                    // just used, ArrayPool returns the same bucket size and the call repeats identically, so the loop
                    // would spin forever on a reparse buffer whose header declares a length it does not deliver.
                    if (bufferSize <= buffer.Length)
                    {
                        throw new InvalidDataException($"FSCTL_GET_REPARSE_POINT did not return sufficient data ({bufferSize.ToString(CultureInfo.InvariantCulture)}) when provided buffer ({buffer.Length}).");
                    }
                }
                finally
                {
                    ArrayPool<byte>.Shared.Return(buffer);
                }
            }
        }
    }
}
