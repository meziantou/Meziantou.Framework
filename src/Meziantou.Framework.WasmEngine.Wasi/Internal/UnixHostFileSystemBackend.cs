using System.Buffers.Binary;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace Meziantou.Framework.WasmEngine.Wasi.Internal;

/// <summary>
/// The operations of <see cref="WasiHostFileSystem"/> on Linux and macOS (64-bit processes, x64 and Arm64): each
/// operation uses a descriptor of its directory (<c>openat</c> with <c>O_NOFOLLOW</c>, <c>fstatat</c>, <c>mkdirat</c>,
/// <c>unlinkat</c>, <c>renameat</c>, ...), so that the links are never followed.
/// </summary>
internal sealed partial class UnixHostFileSystemBackend : HostFileSystemBackend
{
    private const int ReadOnly = 0;
    private const int WriteOnly = 1;
    private const int ReadWrite = 2;
    private const int NoEntryErrno = 2;
    private const int ExistsErrno = 17;
    private const int NotDirectoryErrno = 20;
    private const int IsDirectoryErrno = 21;
    private const int InvalidArgumentErrno = 22;
    private const int StatxBasicStats = 0x7FF;
    private const int LinuxAtEmptyPath = 0x1000;
    private const uint LinuxRenameNoReplace = 1;
    private const uint DarwinRenameExclusive = 4;
    private const int FileTypeMask = 0xF000;
    private const int DirectoryType = 0x4000;
    private const int SymbolicLinkType = 0xA000;

    private static readonly bool IsLinux = OperatingSystem.IsLinux();
    private static readonly bool IsDarwinX64 = !IsLinux && RuntimeInformation.ProcessArchitecture == Architecture.X64;
    private static readonly bool IsDarwinArm64 = !IsLinux && RuntimeInformation.ProcessArchitecture == Architecture.Arm64;

    // The flags of open: Linux has distinct values on x64 and Arm64 for O_DIRECTORY and O_NOFOLLOW
    private static readonly int Directory = IsLinux ? (RuntimeInformation.ProcessArchitecture == Architecture.X64 ? 0x10000 : 0x4000) : 0x100000;
    private static readonly int NoFollow = IsLinux ? (RuntimeInformation.ProcessArchitecture == Architecture.X64 ? 0x20000 : 0x8000) : 0x100;
    private static readonly int CloseOnExec = IsLinux ? 0x80000 : 0x1000000;
    private static readonly int Create = IsLinux ? 0x40 : 0x200;
    private static readonly int Exclusive = IsLinux ? 0x80 : 0x800;
    private static readonly int Truncate = IsLinux ? 0x200 : 0x400;

    // O_PATH on Linux: a descriptor that names a directory, without the right to read it
    private static readonly int Search = IsLinux ? 0x200000 : ReadOnly;
    private static readonly int CurrentDirectory = IsLinux ? -100 : -2;
    private static readonly int SymbolicLinkNoFollow = IsLinux ? 0x100 : 0x20;
    private static readonly int RemoveDirectory = IsLinux ? 0x200 : 0x80;
    private static readonly long TimeOmit = IsLinux ? (1L << 30) - 2 : -2;
    private static readonly int LoopErrno = IsLinux ? 40 : 62;
    private static readonly int NotEmptyErrno = IsLinux ? 39 : 66;
    private static readonly int NotSupportedErrno = IsLinux ? 95 : 45;
    private static readonly int NoSystemCallErrno = IsLinux ? 38 : 78;

    public override bool IsRelativeToOpenDirectories => true;

    private static int Descriptor(HostDirectory directory) => ((UnixDirectory)directory).Descriptor;

    /// <summary>Returns the null-terminated UTF-8 bytes of a name, or of <c>.</c> (the directory itself) for null.</summary>
    private static byte[] Encode(string? name)
    {
        name ??= ".";
        var bytes = new byte[Encoding.UTF8.GetByteCount(name) + 1];
        Encoding.UTF8.GetBytes(name, bytes);
        return bytes;
    }

    private static WasiException Error() => Error(Marshal.GetLastPInvokeError());

    private static WasiException Error(int errno) => new(WasiErrors.FromErrno(errno));

    private static int Open(int directory, byte[] name, int flags, int mode)
    {
        unsafe
        {
            fixed (byte* namePointer = name)
            {
                // openat is variadic: Arm64 macOS passes the variadic arguments on the stack, after the 8 registers
                return IsDarwinArm64
                    ? Interop.OpenAtDarwinArm64(directory, namePointer, flags, 0, 0, 0, 0, 0, mode)
                    : Interop.OpenAt(directory, namePointer, flags, mode);
            }
        }
    }

    [SuppressMessage("Reliability", "CA2000:Dispose objects before losing scope", Justification = "The returned object owns the handle, which is disposed on failure")]
    private static UnixDirectory Wrap(int descriptor) => new(new SafeFileHandle(descriptor, ownsHandle: true));

    public override HostDirectory OpenRoot(string fullPath)
    {
        var descriptor = Open(CurrentDirectory, Encode(fullPath), Search | Directory | CloseOnExec, 0);
        if (descriptor < 0)
            throw Error();

        return Wrap(descriptor);
    }

    public override HostDirectory OpenDirectory(HostDirectory parent, string name)
    {
        var descriptor = Open(Descriptor(parent), Encode(name), Search | Directory | NoFollow | CloseOnExec, 0);
        if (descriptor < 0)
            throw ClassifyOpenDirectoryError(parent, name, Marshal.GetLastPInvokeError());

        return Wrap(descriptor);
    }

    /// <summary>Converts the error of the opening of a directory without following the links: a link is not capable, a file is not a directory.</summary>
    private static WasiException ClassifyOpenDirectoryError(HostDirectory parent, string name, int errno)
    {
        if (errno != LoopErrno && errno != NotDirectoryErrno)
            return Error(errno);

        return Stat(Descriptor(parent), name) switch
        {
            null => new WasiException(WasiErrno.NoEntry),
            { Type: WasiFileType.SymbolicLink } => new WasiException(WasiErrno.NotCapable),
            _ => new WasiException(WasiErrno.NotDirectory),
        };
    }

    public override WasiFileStat? GetStat(HostDirectory directory, string? name) => Stat(Descriptor(directory), name);

    /// <summary>Returns the status of an entry of a directory, without following a link (<c>statx</c> or <c>fstatat</c>), or of the directory itself for null.</summary>
    private static WasiFileStat? Stat(int directory, string? name)
    {
        unsafe
        {
            var nameBytes = Encode(name);
            Span<byte> buffer = stackalloc byte[256];
            int result;
            fixed (byte* namePointer = nameBytes)
            fixed (byte* bufferPointer = buffer)
            {
                result = IsLinux
                    ? Interop.Statx(directory, namePointer, SymbolicLinkNoFollow, StatxBasicStats, bufferPointer)
                    : IsDarwinX64 ? Interop.FStatAtInode64(directory, namePointer, bufferPointer, SymbolicLinkNoFollow) : Interop.FStatAt(directory, namePointer, bufferPointer, SymbolicLinkNoFollow);
            }

            if (result != 0)
            {
                var errno = Marshal.GetLastPInvokeError();
                if (errno is NoEntryErrno or NotDirectoryErrno)
                    return null;

                throw Error(errno);
            }

            return ParseStat(buffer);
        }
    }

    /// <summary>Returns the status of an open file (<c>statx</c> with <c>AT_EMPTY_PATH</c>, or <c>fstat</c>).</summary>
    private static WasiFileStat FileStat(int descriptor)
    {
        unsafe
        {
            Span<byte> buffer = stackalloc byte[256];
            int result;
            byte empty = 0;
            fixed (byte* bufferPointer = buffer)
            {
                result = IsLinux
                    ? Interop.Statx(descriptor, &empty, LinuxAtEmptyPath | SymbolicLinkNoFollow, StatxBasicStats, bufferPointer)
                    : IsDarwinX64 ? Interop.FStatInode64(descriptor, bufferPointer) : Interop.FStat(descriptor, bufferPointer);
            }

            if (result != 0)
                throw Error();

            return ParseStat(buffer);
        }
    }

    private static WasiFileStat ParseStat(ReadOnlySpan<byte> buffer)
    {
        int mode;
        ulong links, inode, device, size;
        long accessSeconds, accessNanoseconds, writeSeconds, writeNanoseconds;
        if (IsLinux)
        {
            // struct statx: stx_nlink at 16, stx_mode at 28, stx_ino at 32, stx_size at 40, stx_atime at 64, stx_mtime at
            // 112 (tv_sec: int64, tv_nsec: uint32), stx_dev_major at 136 and stx_dev_minor at 140
            links = BinaryPrimitives.ReadUInt32LittleEndian(buffer[16..]);
            mode = BinaryPrimitives.ReadUInt16LittleEndian(buffer[28..]);
            inode = BinaryPrimitives.ReadUInt64LittleEndian(buffer[32..]);
            size = BinaryPrimitives.ReadUInt64LittleEndian(buffer[40..]);
            accessSeconds = BinaryPrimitives.ReadInt64LittleEndian(buffer[64..]);
            accessNanoseconds = BinaryPrimitives.ReadUInt32LittleEndian(buffer[72..]);
            writeSeconds = BinaryPrimitives.ReadInt64LittleEndian(buffer[112..]);
            writeNanoseconds = BinaryPrimitives.ReadUInt32LittleEndian(buffer[120..]);
            device = ((ulong)BinaryPrimitives.ReadUInt32LittleEndian(buffer[136..]) << 32) | BinaryPrimitives.ReadUInt32LittleEndian(buffer[140..]);
        }
        else
        {
            // struct stat with 64-bit inodes: st_dev (int32) at 0, st_mode (uint16) at 4, st_nlink (uint16) at 6, st_ino
            // at 8, st_atimespec at 32, st_mtimespec at 48 (tv_sec and tv_nsec: int64), st_size at 96
            device = BinaryPrimitives.ReadUInt32LittleEndian(buffer);
            mode = BinaryPrimitives.ReadUInt16LittleEndian(buffer[4..]);
            links = BinaryPrimitives.ReadUInt16LittleEndian(buffer[6..]);
            inode = BinaryPrimitives.ReadUInt64LittleEndian(buffer[8..]);
            accessSeconds = BinaryPrimitives.ReadInt64LittleEndian(buffer[32..]);
            accessNanoseconds = BinaryPrimitives.ReadInt64LittleEndian(buffer[40..]);
            writeSeconds = BinaryPrimitives.ReadInt64LittleEndian(buffer[48..]);
            writeNanoseconds = BinaryPrimitives.ReadInt64LittleEndian(buffer[56..]);
            size = BinaryPrimitives.ReadUInt64LittleEndian(buffer[96..]);
        }

        var type = (mode & FileTypeMask) switch
        {
            DirectoryType => WasiFileType.Directory,
            SymbolicLinkType => WasiFileType.SymbolicLink,
            _ => WasiFileType.RegularFile,
        };

        var write = ToTime(writeSeconds, writeNanoseconds);
        return new WasiFileStat(type, type == WasiFileType.Directory ? 0 : size, ToTime(accessSeconds, accessNanoseconds), write, write)
        {
            Inode = GetInode(inode, device),
            LinkCount = links,
        };
    }

    private static DateTimeOffset ToTime(long seconds, long nanoseconds)
    {
        var ticks = DateTimeOffset.UnixEpoch.UtcTicks + (seconds * TimeSpan.TicksPerSecond) + (nanoseconds / 100);
        return ticks < DateTimeOffset.MinValue.UtcTicks || ticks > DateTimeOffset.MaxValue.UtcTicks ? DateTimeOffset.UnixEpoch : new DateTimeOffset(ticks, TimeSpan.Zero);
    }

    public override string ReadSymbolicLink(HostDirectory directory, string name)
    {
        unsafe
        {
            var nameBytes = Encode(name);
            for (var size = 1024; ; size *= 4)
            {
                var buffer = new byte[size];
                nint length;
                fixed (byte* namePointer = nameBytes)
                fixed (byte* bufferPointer = buffer)
                {
                    length = Interop.ReadLinkAt(Descriptor(directory), namePointer, bufferPointer, size);
                }

                if (length < 0)
                    throw Error();

                if (length < size)
                    return Encoding.UTF8.GetString(buffer, 0, (int)length);
            }
        }
    }

    [SuppressMessage("Reliability", "CA2000:Dispose objects before losing scope", Justification = "The returned object owns the handle, which is disposed on failure")]
    public override Stream OpenFile(HostDirectory directory, string name, FileMode mode, FileAccess access)
    {
        var read = access.HasFlag(FileAccess.Read);
        var write = access.HasFlag(FileAccess.Write);
        var flags = mode switch
        {
            FileMode.CreateNew => Create | Exclusive,
            FileMode.Create => Create | Truncate,
            FileMode.OpenOrCreate or FileMode.Append => Create,
            FileMode.Truncate => Truncate,
            _ => 0,
        };

        // A file that is only read is opened for writing too when it is created or truncated
        flags |= (write || flags != 0) ? (read || !write ? ReadWrite : WriteOnly) : ReadOnly;
        var descriptor = Open(Descriptor(directory), Encode(name), flags | NoFollow | CloseOnExec, 0x1B6); // rw-rw-rw-, less the umask
        if (descriptor < 0)
        {
            var errno = Marshal.GetLastPInvokeError();
            throw errno == LoopErrno ? new WasiException(WasiErrno.NotCapable) : Error(errno);
        }

        var handle = new SafeFileHandle(descriptor, ownsHandle: true);
        try
        {
            // A directory can be opened for reading
            if (FileStat(descriptor).Type == WasiFileType.Directory)
                throw new WasiException(WasiErrno.IsDirectory);

            var stream = new FileStream(handle, access, bufferSize: 0);
            if (mode == FileMode.Append)
            {
                stream.Seek(0, SeekOrigin.End);
            }

            return stream;
        }
        catch
        {
            handle.Dispose();
            throw;
        }
    }

    public override List<WasiDirectoryEntry> EnumerateDirectory(HostDirectory directory, string? name)
    {
        unsafe
        {
            var descriptor = Open(Descriptor(directory), Encode(name), ReadOnly | Directory | NoFollow | CloseOnExec, 0);
            if (descriptor < 0)
            {
                var errno = Marshal.GetLastPInvokeError();
                throw name is null ? Error(errno) : ClassifyOpenDirectoryError(directory, name, errno);
            }

            var stream = IsDarwinX64 ? Interop.FDOpenDirInode64(descriptor) : Interop.FDOpenDir(descriptor);
            if (stream == 0)
            {
                var errno = Marshal.GetLastPInvokeError();
                new SafeFileHandle(descriptor, ownsHandle: true).Dispose();
                throw Error(errno);
            }

            var entries = new List<WasiDirectoryEntry>();
            try
            {
                while (true)
                {
                    var entry = IsDarwinX64 ? Interop.ReadDirInode64(stream) : Interop.ReadDir(stream);
                    if (entry is null)
                    {
                        var errno = Marshal.GetLastPInvokeError();
                        if (errno != 0)
                            throw Error(errno);

                        break;
                    }

                    // struct dirent: d_name at 19 on 64-bit Linux (null-terminated); d_namlen at 18 and d_name at 21 on macOS
                    var entryName = IsLinux
                        ? Marshal.PtrToStringUTF8((nint)(entry + 19))!
                        : Encoding.UTF8.GetString(entry + 21, BinaryPrimitives.ReadUInt16LittleEndian(new ReadOnlySpan<byte>(entry + 18, 2)));
                    if (entryName is "." or "..")
                        continue;

                    // The entry is removed between the listing and its status: it is not listed
                    if (Stat(descriptor, entryName) is { } stat)
                    {
                        entries.Add(new WasiDirectoryEntry(entryName, stat.Type, stat.Inode));
                    }
                }
            }
            finally
            {
                _ = Interop.CloseDir(stream);
            }

            return entries;
        }
    }

    public override void CreateDirectory(HostDirectory directory, string name)
    {
        unsafe
        {
            var nameBytes = Encode(name);
            int result;
            fixed (byte* namePointer = nameBytes)
            {
                result = Interop.MkDirAt(Descriptor(directory), namePointer, 0x1FF); // rwxrwxrwx, less the umask
            }

            if (result != 0)
                throw Error();
        }
    }

    public override void DeleteDirectory(HostDirectory directory, string name)
    {
        unsafe
        {
            var nameBytes = Encode(name);
            int result;
            fixed (byte* namePointer = nameBytes)
            {
                result = Interop.UnlinkAt(Descriptor(directory), namePointer, RemoveDirectory);
            }

            if (result != 0)
            {
                var errno = Marshal.GetLastPInvokeError();
                throw errno == NotEmptyErrno || errno == ExistsErrno ? new WasiException(WasiErrno.NotEmpty) : Error(errno);
            }
        }
    }

    public override void DeleteFile(HostDirectory directory, string name)
    {
        unsafe
        {
            // macOS returns EPERM for a directory: the type is checked first
            var stat = Stat(Descriptor(directory), name) ?? throw new WasiException(WasiErrno.NoEntry);
            if (stat.Type == WasiFileType.Directory)
                throw new WasiException(WasiErrno.IsDirectory);

            var nameBytes = Encode(name);
            int result;
            fixed (byte* namePointer = nameBytes)
            {
                result = Interop.UnlinkAt(Descriptor(directory), namePointer, 0);
            }

            if (result != 0)
            {
                var errno = Marshal.GetLastPInvokeError();
                throw errno == IsDirectoryErrno ? new WasiException(WasiErrno.IsDirectory) : Error(errno);
            }
        }
    }

    public override void Move(HostDirectory sourceDirectory, string sourceName, HostDirectory destinationDirectory, string destinationName, bool replace)
    {
        unsafe
        {
            var sourceBytes = Encode(sourceName);
            var destinationBytes = Encode(destinationName);
            fixed (byte* sourcePointer = sourceBytes)
            fixed (byte* destinationPointer = destinationBytes)
            {
                if (!replace)
                {
                    // A rename that fails when the destination exists (renameat2, renameatx_np), when the file system supports it
                    var result = -1;
                    var errno = NotSupportedErrno;
                    try
                    {
                        result = IsLinux
                            ? Interop.RenameAt2(Descriptor(sourceDirectory), sourcePointer, Descriptor(destinationDirectory), destinationPointer, LinuxRenameNoReplace)
                            : Interop.RenameAtXNp(Descriptor(sourceDirectory), sourcePointer, Descriptor(destinationDirectory), destinationPointer, DarwinRenameExclusive);
                        if (result != 0)
                        {
                            errno = Marshal.GetLastPInvokeError();
                        }
                    }
                    catch (EntryPointNotFoundException)
                    {
                    }

                    if (result == 0)
                        return;

                    if (errno != InvalidArgumentErrno && errno != NotSupportedErrno && errno != NoSystemCallErrno)
                        throw Error(errno);

                    if (Stat(Descriptor(destinationDirectory), destinationName) is not null)
                        throw new WasiException(WasiErrno.Exists);
                }

                if (Interop.RenameAt(Descriptor(sourceDirectory), sourcePointer, Descriptor(destinationDirectory), destinationPointer) != 0)
                    throw Error();
            }
        }
    }

    public override void SetTimes(HostDirectory directory, string? name, DateTimeOffset? lastAccessTime, DateTimeOffset? lastWriteTime)
    {
        unsafe
        {
            // struct timespec[2]: the access time, then the write time (tv_sec and tv_nsec: int64)
            Span<long> times = stackalloc long[4];
            SetTime(times, lastAccessTime);
            SetTime(times[2..], lastWriteTime);
            var nameBytes = Encode(name);
            int result;
            fixed (byte* namePointer = nameBytes)
            fixed (long* timesPointer = times)
            {
                result = Interop.UTimensAt(Descriptor(directory), namePointer, timesPointer, SymbolicLinkNoFollow);
            }

            if (result != 0)
                throw Error();

            static void SetTime(Span<long> timespec, DateTimeOffset? time)
            {
                if (time is not { } value)
                {
                    timespec[0] = 0;
                    timespec[1] = TimeOmit;
                    return;
                }

                var ticks = value.UtcTicks - DateTimeOffset.UnixEpoch.UtcTicks;
                timespec[0] = Math.DivRem(ticks, TimeSpan.TicksPerSecond, out var remainder);
                if (remainder < 0)
                {
                    timespec[0]--;
                    remainder += TimeSpan.TicksPerSecond;
                }

                timespec[1] = remainder * 100;
            }
        }
    }

    public override void CreateSymbolicLink(HostDirectory directory, string name, string target, bool isDirectory)
    {
        unsafe
        {
            var nameBytes = Encode(name);
            var targetBytes = Encode(target);
            int result;
            fixed (byte* namePointer = nameBytes)
            fixed (byte* targetPointer = targetBytes)
            {
                result = Interop.SymLinkAt(targetPointer, Descriptor(directory), namePointer);
            }

            if (result != 0)
                throw Error();
        }
    }

    public override void CreateHardLink(HostDirectory directory, string name, HostDirectory existingDirectory, string existingName)
    {
        unsafe
        {
            var nameBytes = Encode(name);
            var existingBytes = Encode(existingName);
            int result;
            fixed (byte* namePointer = nameBytes)
            fixed (byte* existingPointer = existingBytes)
            {
                // Without AT_SYMLINK_FOLLOW, linkat links a symbolic link, not its target
                result = Interop.LinkAt(Descriptor(existingDirectory), existingPointer, Descriptor(directory), namePointer, 0);
            }

            if (result != 0)
                throw Error();
        }
    }

    private sealed class UnixDirectory(SafeFileHandle handle) : HostDirectory
    {
        public int Descriptor => (int)handle.DangerousGetHandle();

        public override void Dispose() => handle.Dispose();
    }

#if NET11_0_OR_GREATER
    private static partial class Interop
    {
        [LibraryImport("libc", EntryPoint = "openat", SetLastError = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
        internal static unsafe partial int OpenAt(int directory, byte* path, int flags, int mode);

        [LibraryImport("libc", EntryPoint = "openat", SetLastError = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
        internal static unsafe partial int OpenAtDarwinArm64(int directory, byte* path, int flags, nint register3, nint register4, nint register5, nint register6, nint register7, nint mode);

        [LibraryImport("libc", EntryPoint = "statx", SetLastError = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
        internal static unsafe partial int Statx(int directory, byte* path, int flags, uint mask, byte* buffer);

        [LibraryImport("libc", EntryPoint = "fstatat", SetLastError = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
        internal static unsafe partial int FStatAt(int directory, byte* path, byte* buffer, int flags);

        [LibraryImport("libc", EntryPoint = "fstatat$INODE64", SetLastError = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
        internal static unsafe partial int FStatAtInode64(int directory, byte* path, byte* buffer, int flags);

        [LibraryImport("libc", EntryPoint = "fstat", SetLastError = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
        internal static unsafe partial int FStat(int descriptor, byte* buffer);

        [LibraryImport("libc", EntryPoint = "fstat$INODE64", SetLastError = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
        internal static unsafe partial int FStatInode64(int descriptor, byte* buffer);

        [LibraryImport("libc", EntryPoint = "readlinkat", SetLastError = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
        internal static unsafe partial nint ReadLinkAt(int directory, byte* path, byte* buffer, nint size);

        [LibraryImport("libc", EntryPoint = "fdopendir", SetLastError = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
        internal static unsafe partial nint FDOpenDir(int descriptor);

        [LibraryImport("libc", EntryPoint = "fdopendir$INODE64", SetLastError = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
        internal static unsafe partial nint FDOpenDirInode64(int descriptor);

        [LibraryImport("libc", EntryPoint = "readdir", SetLastError = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
        internal static unsafe partial byte* ReadDir(nint stream);

        [LibraryImport("libc", EntryPoint = "readdir$INODE64", SetLastError = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
        internal static unsafe partial byte* ReadDirInode64(nint stream);

        [LibraryImport("libc", EntryPoint = "closedir", SetLastError = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
        internal static unsafe partial int CloseDir(nint stream);

        [LibraryImport("libc", EntryPoint = "mkdirat", SetLastError = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
        internal static unsafe partial int MkDirAt(int directory, byte* path, int mode);

        [LibraryImport("libc", EntryPoint = "unlinkat", SetLastError = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
        internal static unsafe partial int UnlinkAt(int directory, byte* path, int flags);

        [LibraryImport("libc", EntryPoint = "renameat", SetLastError = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
        internal static unsafe partial int RenameAt(int sourceDirectory, byte* source, int destinationDirectory, byte* destination);

        [LibraryImport("libc", EntryPoint = "renameat2", SetLastError = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
        internal static unsafe partial int RenameAt2(int sourceDirectory, byte* source, int destinationDirectory, byte* destination, uint flags);

        [LibraryImport("libc", EntryPoint = "renameatx_np", SetLastError = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
        internal static unsafe partial int RenameAtXNp(int sourceDirectory, byte* source, int destinationDirectory, byte* destination, uint flags);

        [LibraryImport("libc", EntryPoint = "utimensat", SetLastError = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
        internal static unsafe partial int UTimensAt(int directory, byte* path, long* times, int flags);

        [LibraryImport("libc", EntryPoint = "symlinkat", SetLastError = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
        internal static unsafe partial int SymLinkAt(byte* target, int directory, byte* path);

        [LibraryImport("libc", EntryPoint = "linkat", SetLastError = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
        internal static unsafe partial int LinkAt(int existingDirectory, byte* existingPath, int directory, byte* path, int flags);
    }
#else
    [SuppressMessage("Interoperability", "SYSLIB1054:Use 'LibraryImportAttribute' instead of 'DllImportAttribute' to generate P/Invoke marshalling code at compile time", Justification = "The code generated by the LibraryImport generator of .NET 10 does not compile under the updated memory safety rules")]
    private static class Interop
    {
        [DllImport("libc", EntryPoint = "openat", ExactSpelling = true, SetLastError = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
        internal static unsafe extern int OpenAt(int directory, byte* path, int flags, int mode);

        [DllImport("libc", EntryPoint = "openat", ExactSpelling = true, SetLastError = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
        internal static unsafe extern int OpenAtDarwinArm64(int directory, byte* path, int flags, nint register3, nint register4, nint register5, nint register6, nint register7, nint mode);

        [DllImport("libc", EntryPoint = "statx", ExactSpelling = true, SetLastError = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
        internal static unsafe extern int Statx(int directory, byte* path, int flags, uint mask, byte* buffer);

        [DllImport("libc", EntryPoint = "fstatat", ExactSpelling = true, SetLastError = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
        internal static unsafe extern int FStatAt(int directory, byte* path, byte* buffer, int flags);

        [DllImport("libc", EntryPoint = "fstatat$INODE64", ExactSpelling = true, SetLastError = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
        internal static unsafe extern int FStatAtInode64(int directory, byte* path, byte* buffer, int flags);

        [DllImport("libc", EntryPoint = "fstat", ExactSpelling = true, SetLastError = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
        internal static unsafe extern int FStat(int descriptor, byte* buffer);

        [DllImport("libc", EntryPoint = "fstat$INODE64", ExactSpelling = true, SetLastError = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
        internal static unsafe extern int FStatInode64(int descriptor, byte* buffer);

        [DllImport("libc", EntryPoint = "readlinkat", ExactSpelling = true, SetLastError = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
        internal static unsafe extern nint ReadLinkAt(int directory, byte* path, byte* buffer, nint size);

        [DllImport("libc", EntryPoint = "fdopendir", ExactSpelling = true, SetLastError = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
        internal static unsafe extern nint FDOpenDir(int descriptor);

        [DllImport("libc", EntryPoint = "fdopendir$INODE64", ExactSpelling = true, SetLastError = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
        internal static unsafe extern nint FDOpenDirInode64(int descriptor);

        [DllImport("libc", EntryPoint = "readdir", ExactSpelling = true, SetLastError = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
        internal static unsafe extern byte* ReadDir(nint stream);

        [DllImport("libc", EntryPoint = "readdir$INODE64", ExactSpelling = true, SetLastError = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
        internal static unsafe extern byte* ReadDirInode64(nint stream);

        [DllImport("libc", EntryPoint = "closedir", ExactSpelling = true, SetLastError = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
        internal static unsafe extern int CloseDir(nint stream);

        [DllImport("libc", EntryPoint = "mkdirat", ExactSpelling = true, SetLastError = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
        internal static unsafe extern int MkDirAt(int directory, byte* path, int mode);

        [DllImport("libc", EntryPoint = "unlinkat", ExactSpelling = true, SetLastError = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
        internal static unsafe extern int UnlinkAt(int directory, byte* path, int flags);

        [DllImport("libc", EntryPoint = "renameat", ExactSpelling = true, SetLastError = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
        internal static unsafe extern int RenameAt(int sourceDirectory, byte* source, int destinationDirectory, byte* destination);

        [DllImport("libc", EntryPoint = "renameat2", ExactSpelling = true, SetLastError = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
        internal static unsafe extern int RenameAt2(int sourceDirectory, byte* source, int destinationDirectory, byte* destination, uint flags);

        [DllImport("libc", EntryPoint = "renameatx_np", ExactSpelling = true, SetLastError = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
        internal static unsafe extern int RenameAtXNp(int sourceDirectory, byte* source, int destinationDirectory, byte* destination, uint flags);

        [DllImport("libc", EntryPoint = "utimensat", ExactSpelling = true, SetLastError = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
        internal static unsafe extern int UTimensAt(int directory, byte* path, long* times, int flags);

        [DllImport("libc", EntryPoint = "symlinkat", ExactSpelling = true, SetLastError = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
        internal static unsafe extern int SymLinkAt(byte* target, int directory, byte* path);

        [DllImport("libc", EntryPoint = "linkat", ExactSpelling = true, SetLastError = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
        internal static unsafe extern int LinkAt(int existingDirectory, byte* existingPath, int directory, byte* path, int flags);
    }
#endif
}
