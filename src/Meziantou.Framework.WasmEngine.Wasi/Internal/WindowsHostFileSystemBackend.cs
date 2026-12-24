using System.Buffers.Binary;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace Meziantou.Framework.WasmEngine.Wasi.Internal;

/// <summary>
/// The operations of <see cref="WasiHostFileSystem"/> on Windows: each operation opens its entry relative to the handle
/// of its directory (<c>NtCreateFile</c> with <c>FILE_OPEN_REPARSE_POINT</c>), then renames, links or deletes it through
/// its handle, so that the symbolic links and the junctions are never followed.
/// </summary>
internal sealed partial class WindowsHostFileSystemBackend : HostFileSystemBackend
{
    private const uint ListDirectory = 0x1;
    private const uint WriteData = 0x2;
    private const uint Traverse = 0x20;
    private const uint ReadAttributes = 0x80;
    private const uint WriteAttributes = 0x100;
    private const uint DeleteAccess = 0x10000;
    private const uint Synchronize = 0x100000;
    private const uint GenericWrite = 0x40000000;
    private const uint GenericRead = 0x80000000;
    private const uint ShareAll = 0x7; // READ | WRITE | DELETE

    private const uint FileOpen = 1;
    private const uint FileCreate = 2;
    private const uint FileOpenIf = 3;
    private const uint FileOverwrite = 4;
    private const uint FileOverwriteIf = 5;

    private const uint DirectoryFile = 0x1;
    private const uint SynchronousIo = 0x20; // FILE_SYNCHRONOUS_IO_NONALERT
    private const uint NonDirectoryFile = 0x40;
    private const uint OpenReparsePoint = 0x200000;

    private const uint CaseInsensitive = 0x40; // OBJ_CASE_INSENSITIVE
    private const uint AttributeDirectory = 0x10;
    private const uint AttributeNormal = 0x80;
    private const uint AttributeReparsePoint = 0x400;
    private const uint NameSurrogate = 0x20000000; // the reparse tags of the links: symbolic links, junctions, ...
    private const uint SymbolicLinkTag = 0xA000000C;
    private const uint MountPointTag = 0xA0000003;
    private const uint RelativeSymbolicLink = 1;

    private const int BasicInformation = 4;
    private const int RenameInformation = 10;
    private const int LinkInformation = 11;
    private const int DispositionInformation = 13;
    private const int AttributeTagInformation = 35;
    private const int DispositionInformationEx = 64;
    private const int RenameInformationEx = 65;
    private const int IdBothDirectoryInfo = 10;
    private const int IdBothDirectoryRestartInfo = 11;
    private const uint DispositionDelete = 0x1;
    private const uint DispositionPosixSemantics = 0x2;
    private const uint DispositionIgnoreReadOnly = 0x10;
    private const uint RenameReplaceIfExists = 0x1;
    private const uint RenamePosixSemantics = 0x2;
    private const uint RenameIgnoreReadOnly = 0x40;

    private const uint GetReparsePoint = 0x000900A8; // FSCTL_GET_REPARSE_POINT
    private const uint SetReparsePoint = 0x000900A4; // FSCTL_SET_REPARSE_POINT
    private const int MaximumReparseDataSize = 16 * 1024;
    private const int NoMoreFilesError = 18;

    private const int StatusInvalidInfoClass = unchecked((int)0xC0000003);
    private const int StatusInvalidParameter = unchecked((int)0xC000000D);
    private const int StatusObjectNameInvalid = unchecked((int)0xC0000033);
    private const int StatusObjectNameNotFound = unchecked((int)0xC0000034);
    private const int StatusObjectPathNotFound = unchecked((int)0xC000003A);
    private const int StatusDeletePending = unchecked((int)0xC0000056);
    private const int StatusFileIsADirectory = unchecked((int)0xC00000BA);
    private const int StatusNotSupported = unchecked((int)0xC00000BB);
    private const int StatusNotADirectory = unchecked((int)0xC0000103);
    private const int StatusNotAReparsePoint = unchecked((int)0xC0000275);

    public override bool IsRelativeToOpenDirectories => true;

    private static SafeFileHandle Handle(HostDirectory directory) => ((WindowsDirectory)directory).Handle;

    private static WasiException Error(int status)
    {
        uint error;
        unsafe
        {
            error = Interop.RtlNtStatusToDosError(status);
        }

        return new(status switch
        {
            StatusFileIsADirectory => WasiErrno.IsDirectory,
            StatusDeletePending => WasiErrno.NoEntry,
            StatusNotAReparsePoint or StatusObjectNameInvalid => WasiErrno.InvalidArgument,
            _ => WasiErrors.FromWin32Error((int)error),
        });
    }

    private static WasiException LastError() => new(WasiErrors.FromWin32Error(Marshal.GetLastPInvokeError()));

    private static bool IsMissing(int status) => status is StatusObjectNameNotFound or StatusObjectPathNotFound or StatusDeletePending;

    private static bool IsLink(uint reparseTag) => (reparseTag & NameSurrogate) != 0;

    /// <summary>Opens an entry relative to a directory (or the directory itself for null), or returns null with the status of the error.</summary>
    private static SafeFileHandle? TryOpen(HostDirectory directory, string? name, uint access, uint disposition, uint options, out int status, uint attributes = 0)
    {
        unsafe
        {
            var root = Handle(directory);
            name ??= "";
            fixed (char* namePointer = name)
            {
                var objectName = new UnicodeString { Length = (ushort)(name.Length * 2), MaximumLength = (ushort)(name.Length * 2), Buffer = namePointer };
                var objectAttributes = new ObjectAttributes { Length = sizeof(ObjectAttributes), RootDirectory = root.DangerousGetHandle(), ObjectName = &objectName, Attributes = CaseInsensitive };
                IoStatusBlock ioStatus;
                nint handle;
                status = Interop.NtCreateFile(&handle, access, &objectAttributes, &ioStatus, null, attributes, ShareAll, disposition, options, null, 0);
                GC.KeepAlive(root);
                return status >= 0 ? new SafeFileHandle(handle, ownsHandle: true) : null;
            }
        }
    }

    private static SafeFileHandle Open(HostDirectory directory, string? name, uint access, uint disposition, uint options, uint attributes = 0)
    {
        return TryOpen(directory, name, access, disposition, options, out var status, attributes) ?? throw Error(status);
    }

    /// <summary>Returns the attributes of an open file, and its reparse tag (0 when it is not a reparse point).</summary>
    private static uint GetReparseTag(SafeFileHandle handle, out uint attributes)
    {
        unsafe
        {
            // FILE_ATTRIBUTE_TAG_INFORMATION: FileAttributes, ReparseTag
            var information = stackalloc uint[2];
            IoStatusBlock ioStatus;
            var status = Interop.NtQueryInformationFile(handle, &ioStatus, information, 8, AttributeTagInformation);
            if (status < 0)
                throw Error(status);

            attributes = information[0];
            return (attributes & AttributeReparsePoint) != 0 ? information[1] : 0;
        }
    }

    /// <summary>Returns the information of an open file (<c>BY_HANDLE_FILE_INFORMATION</c>).</summary>
    private static FileInformation Query(SafeFileHandle handle)
    {
        unsafe
        {
            // BY_HANDLE_FILE_INFORMATION: dwFileAttributes at 0, ftLastAccessTime at 12, ftLastWriteTime at 20, the volume serial
            // number at 28, the size at 32 (high) and 36 (low), the number of links at 40, the file index at 44 (high) and 48 (low)
            Span<byte> information = stackalloc byte[52];
            fixed (byte* pointer = information)
            {
                if (Interop.GetFileInformationByHandle(handle, pointer) == 0)
                    throw LastError();
            }

            return new FileInformation(
                Attributes: BinaryPrimitives.ReadUInt32LittleEndian(information),
                LastAccessTime: BinaryPrimitives.ReadInt64LittleEndian(information[12..]),
                LastWriteTime: BinaryPrimitives.ReadInt64LittleEndian(information[20..]),
                Volume: BinaryPrimitives.ReadUInt32LittleEndian(information[28..]),
                Size: ((ulong)BinaryPrimitives.ReadUInt32LittleEndian(information[32..]) << 32) | BinaryPrimitives.ReadUInt32LittleEndian(information[36..]),
                LinkCount: BinaryPrimitives.ReadUInt32LittleEndian(information[40..]),
                Index: ((ulong)BinaryPrimitives.ReadUInt32LittleEndian(information[44..]) << 32) | BinaryPrimitives.ReadUInt32LittleEndian(information[48..]));
        }
    }

    private static DateTimeOffset ToTime(long fileTime) => fileTime is >= 0 and <= 0x24C85A5ED1C03FFF ? new DateTimeOffset(DateTime.FromFileTimeUtc(fileTime)) : DateTimeOffset.UnixEpoch;

    [SuppressMessage("Reliability", "CA2000:Dispose objects before losing scope", Justification = "The returned object owns the handle, which is disposed on failure")]
    public override HostDirectory OpenRoot(string fullPath)
    {
        // The path of the root is given by the host: its links are followed
        SafeFileHandle handle;
        unsafe
        {
            handle = Interop.CreateFile(fullPath, Traverse | ListDirectory | ReadAttributes | Synchronize, ShareAll, 0, 3 /* OPEN_EXISTING */, 0x02000000 /* FILE_FLAG_BACKUP_SEMANTICS */, 0);
        }

        if (handle.IsInvalid)
        {
            var error = Marshal.GetLastPInvokeError();
            handle.Dispose();
            throw new WasiException(WasiErrors.FromWin32Error(error));
        }

        return new WindowsDirectory(handle);
    }

    [SuppressMessage("Reliability", "CA2000:Dispose objects before losing scope", Justification = "The returned object owns the handle, which is disposed on failure")]
    public override HostDirectory? TryOpenDirectory(HostDirectory parent, string name, out WasiErrno errno)
    {
        var handle = TryOpen(parent, name, Traverse | ReadAttributes | Synchronize, FileOpen, DirectoryFile | SynchronousIo | OpenReparsePoint, out var status);
        if (handle is null)
        {
            // A symbolic link to a file is not a directory: it is a link, which is not followed
            errno = IsMissing(status)
                ? WasiErrno.NoEntry
                : status != StatusNotADirectory
                    ? throw Error(status)
                    : GetStat(parent, name) is { Type: WasiFileType.SymbolicLink } ? WasiErrno.NotCapable : WasiErrno.NotDirectory;
            return null;
        }

        // A symbolic link to a directory, or a junction, is a directory that the handle opened as a link
        if (IsLink(GetReparseTag(handle, out _)))
        {
            handle.Dispose();
            errno = WasiErrno.NotCapable;
            return null;
        }

        errno = WasiErrno.Success;
        return new WindowsDirectory(handle);
    }

    public override WasiFileStat? GetStat(HostDirectory directory, string? name) => GetEntryStat(directory, name);

    private static WasiFileStat? GetEntryStat(HostDirectory directory, string? name)
    {
        using var handle = TryOpen(directory, name, ReadAttributes | Synchronize, FileOpen, SynchronousIo | OpenReparsePoint, out var status);
        if (handle is null)
        {
            if (IsMissing(status) || status == StatusNotADirectory)
                return null;

            throw Error(status);
        }

        var information = Query(handle);
        var tag = GetReparseTag(handle, out _);
        var type = IsLink(tag) ? WasiFileType.SymbolicLink : (information.Attributes & AttributeDirectory) != 0 ? WasiFileType.Directory : WasiFileType.RegularFile;
        var size = type switch
        {
            WasiFileType.RegularFile => information.Size,
            WasiFileType.SymbolicLink => TryReadLink(handle) is { } target ? (ulong)Encoding.UTF8.GetByteCount(target) : 0,
            _ => 0UL,
        };

        return new WasiFileStat(type, size, ToTime(information.LastAccessTime), ToTime(information.LastWriteTime), ToTime(information.LastWriteTime))
        {
            Inode = GetInode(information.Index, information.Volume),
            LinkCount = information.LinkCount,
        };
    }

    public override string ReadSymbolicLink(HostDirectory directory, string name)
    {
        using var handle = Open(directory, name, ReadAttributes | Synchronize, FileOpen, SynchronousIo | OpenReparsePoint);
        if (!IsLink(GetReparseTag(handle, out _)))
            throw new WasiException(WasiErrno.InvalidArgument);

        return TryReadLink(handle) ?? throw new WasiException(WasiErrno.NotSupported);
    }

    /// <summary>Returns the target of a symbolic link or of a junction, as <see cref="FileSystemInfo.LinkTarget"/> does, or null for the other reparse points.</summary>
    private static string? TryReadLink(SafeFileHandle handle)
    {
        unsafe
        {
            var buffer = new byte[MaximumReparseDataSize];
            fixed (byte* pointer = buffer)
            {
                if (!Interop.DeviceIoControl(handle, GetReparsePoint, null, 0, pointer, buffer.Length, out _, 0))
                    return null;
            }

            // REPARSE_DATA_BUFFER: ReparseTag, ReparseDataLength, Reserved, then SubstituteNameOffset, SubstituteNameLength,
            // PrintNameOffset, PrintNameLength (uint16), Flags (uint32, symbolic links only) and the names (UTF-16)
            var data = buffer.AsSpan();
            var tag = BinaryPrimitives.ReadUInt32LittleEndian(data);
            if (tag is not (SymbolicLinkTag or MountPointTag))
                return null;

            var pathBuffer = tag == SymbolicLinkTag ? 20 : 16;
            var substitute = ReadName(data, pathBuffer, BinaryPrimitives.ReadUInt16LittleEndian(data[8..]), BinaryPrimitives.ReadUInt16LittleEndian(data[10..]));
            var print = ReadName(data, pathBuffer, BinaryPrimitives.ReadUInt16LittleEndian(data[12..]), BinaryPrimitives.ReadUInt16LittleEndian(data[14..]));
            if (tag == SymbolicLinkTag && (BinaryPrimitives.ReadUInt32LittleEndian(data[16..]) & RelativeSymbolicLink) != 0)
                return substitute;

            var target = print.Length > 0 ? print : substitute;
            if (target.StartsWith(@"\??\", StringComparison.Ordinal))
            {
                target = target[4..];
                if (target.StartsWith(@"UNC\", StringComparison.OrdinalIgnoreCase))
                {
                    target = @"\\" + target[4..];
                }
            }

            return target;

            static string ReadName(ReadOnlySpan<byte> data, int pathBuffer, int offset, int length)
            {
                return pathBuffer + offset + length <= data.Length ? Encoding.Unicode.GetString(data.Slice(pathBuffer + offset, length)) : "";
            }
        }
    }

    /// <summary>Called between the check of the existing entry and its opening by <see cref="OpenFile"/>: the tests replace the entry there, as another process could.</summary>
    internal Action<string>? BetweenOpenings { get; init; }

    [SuppressMessage("Reliability", "CA2000:Dispose objects before losing scope", Justification = "The returned object owns the handle, which is disposed on failure")]
    public override Stream OpenFile(HostDirectory directory, string name, FileMode mode, FileAccess access)
    {
        // The existing entry is checked first: a link is not followed, and a reparse point that is not a link (a file of
        // OneDrive, a deduplicated file) is opened through its file system filter, then checked to be the same file
        var followReparsePoint = false;
        ulong index = 0;
        uint volume = 0;
        using (var existing = TryOpen(directory, name, ReadAttributes | Synchronize, FileOpen, SynchronousIo | OpenReparsePoint, out var status))
        {
            if (existing is null)
            {
                if (!IsMissing(status))
                    throw Error(status);
            }
            else
            {
                var tag = GetReparseTag(existing, out var attributes);
                if (IsLink(tag))
                    throw new WasiException(WasiErrno.NotCapable);

                if ((attributes & AttributeDirectory) != 0)
                    throw new WasiException(WasiErrno.IsDirectory);

                followReparsePoint = tag != 0;
                var information = Query(existing);
                index = information.Index;
                volume = information.Volume;
            }
        }

        BetweenOpenings?.Invoke(name);
        var read = access.HasFlag(FileAccess.Read);
        var write = access.HasFlag(FileAccess.Write);
        var disposition = mode switch
        {
            FileMode.CreateNew => FileCreate,
            FileMode.Create => FileOverwriteIf,
            FileMode.OpenOrCreate or FileMode.Append => FileOpenIf,
            FileMode.Truncate => FileOverwrite,
            _ => FileOpen,
        };

        // A file that is only read is opened for writing too when it is truncated
        var truncate = disposition is FileOverwrite or FileOverwriteIf;
        var desiredAccess = Synchronize | ReadAttributes | (read ? GenericRead : 0) | (write || truncate ? GenericWrite : 0);
        SafeFileHandle? handle = null;
        if (followReparsePoint)
        {
            if (disposition == FileCreate)
                throw new WasiException(WasiErrno.Exists);

            // The opening that follows the reparse point opens an existing file, without truncating it: another process can
            // replace the entry with a link between the two openings, whose target must not be created or truncated. The
            // file is truncated once it is checked to be the file that the first opening checked
            handle = TryOpen(directory, name, desiredAccess, FileOpen, NonDirectoryFile | SynchronousIo, out var status);
            if (handle is null && (!IsMissing(status) || disposition is FileOpen or FileOverwrite))
                throw Error(status);
        }

        try
        {
            if (handle is not null)
            {
                var information = Query(handle);
                if (information.Index != index || information.Volume != volume)
                    throw new WasiException(WasiErrno.NotCapable);

                if (truncate)
                {
                    RandomAccess.SetLength(handle, 0);
                }
            }
            else
            {
                // The entry is not a reparse point, or was deleted between the two openings: it is opened or created
                // without following a link, and another process that puts a link in its place makes the opening fail
                handle = Open(directory, name, desiredAccess, disposition, NonDirectoryFile | SynchronousIo | OpenReparsePoint, AttributeNormal);
                if (IsLink(GetReparseTag(handle, out _)))
                    throw new WasiException(WasiErrno.NotCapable);
            }

            var stream = new FileStream(handle, access, bufferSize: 0);
            if (mode == FileMode.Append)
            {
                stream.Seek(0, SeekOrigin.End);
            }

            return stream;
        }
        catch
        {
            handle?.Dispose();
            throw;
        }
    }

    public override List<WasiDirectoryEntry> EnumerateDirectory(HostDirectory directory, string? name) => EnumerateDirectory(directory, name, onlyFirst: false);

    public override bool IsEmptyDirectory(HostDirectory directory, string name) => EnumerateDirectory(directory, name, onlyFirst: true).Count == 0;

    private static List<WasiDirectoryEntry> EnumerateDirectory(HostDirectory directory, string? name, bool onlyFirst)
    {
        unsafe
        {
            var handle = TryOpen(directory, name, ListDirectory | ReadAttributes | Synchronize, FileOpen, DirectoryFile | SynchronousIo | OpenReparsePoint, out var status);
            if (handle is null)
            {
                if (status != StatusNotADirectory || name is null)
                    throw Error(status);

                throw new WasiException(GetEntryStat(directory, name) is { Type: WasiFileType.SymbolicLink } ? WasiErrno.NotCapable : WasiErrno.NotDirectory);
            }

            using (handle)
            {
                if (IsLink(GetReparseTag(handle, out _)))
                    throw new WasiException(WasiErrno.NotCapable);

                var volume = Query(handle).Volume;
                var entries = new List<WasiDirectoryEntry>();
                var buffer = new byte[64 * 1024];
                var informationClass = IdBothDirectoryRestartInfo;
                while (true)
                {
                    fixed (byte* pointer = buffer)
                    {
                        if (!Interop.GetFileInformationByHandleEx(handle, informationClass, pointer, buffer.Length))
                        {
                            var error = Marshal.GetLastPInvokeError();
                            if (error == NoMoreFilesError)
                                break;

                            throw new WasiException(WasiErrors.FromWin32Error(error));
                        }
                    }

                    informationClass = IdBothDirectoryInfo;

                    // FILE_ID_BOTH_DIR_INFO: NextEntryOffset at 0, FileAttributes at 56, FileNameLength at 60, EaSize (the reparse
                    // tag of a reparse point) at 64, FileId at 96, FileName at 104
                    var offset = 0;
                    while (true)
                    {
                        var entry = buffer.AsSpan(offset);
                        var next = BinaryPrimitives.ReadInt32LittleEndian(entry);
                        var attributes = BinaryPrimitives.ReadUInt32LittleEndian(entry[56..]);
                        var nameLength = BinaryPrimitives.ReadInt32LittleEndian(entry[60..]);
                        var tag = (attributes & AttributeReparsePoint) != 0 ? BinaryPrimitives.ReadUInt32LittleEndian(entry[64..]) : 0;
                        var fileId = BinaryPrimitives.ReadUInt64LittleEndian(entry[96..]);
                        var entryName = Encoding.Unicode.GetString(entry.Slice(104, nameLength));
                        if (entryName is not ("." or ".."))
                        {
                            var type = IsLink(tag) ? WasiFileType.SymbolicLink : (attributes & AttributeDirectory) != 0 ? WasiFileType.Directory : WasiFileType.RegularFile;
                            entries.Add(new WasiDirectoryEntry(entryName, type, GetInode(fileId, volume)));
                            if (onlyFirst)
                                return entries;
                        }

                        if (next == 0)
                            break;

                        offset += next;
                    }
                }

                return entries;
            }
        }
    }

    public override void CreateDirectory(HostDirectory directory, string name)
    {
        Open(directory, name, ListDirectory | Synchronize, FileCreate, DirectoryFile | SynchronousIo | OpenReparsePoint, AttributeNormal).Dispose();
    }

    public override void DeleteDirectory(HostDirectory directory, string name)
    {
        var handle = TryOpen(directory, name, DeleteAccess | ReadAttributes | Synchronize, FileOpen, DirectoryFile | SynchronousIo | OpenReparsePoint, out var status);
        if (handle is null)
            throw status == StatusNotADirectory ? new WasiException(WasiErrno.NotDirectory) : Error(status);

        using (handle)
        {
            if (IsLink(GetReparseTag(handle, out _)))
                throw new WasiException(WasiErrno.NotDirectory);

            SetDeleted(handle);
        }
    }

    public override void DeleteFile(HostDirectory directory, string name)
    {
        // A symbolic link to a directory is a directory for Windows: it is deleted as a file, without its target
        using var handle = Open(directory, name, DeleteAccess | ReadAttributes | Synchronize, FileOpen, SynchronousIo | OpenReparsePoint);
        var tag = GetReparseTag(handle, out var attributes);
        if (!IsLink(tag) && (attributes & AttributeDirectory) != 0)
            throw new WasiException(WasiErrno.IsDirectory);

        SetDeleted(handle);
    }

    /// <summary>Deletes an open file: its name is removed at once (POSIX semantics) where the file system supports it.</summary>
    private static void SetDeleted(SafeFileHandle handle)
    {
        unsafe
        {
            IoStatusBlock ioStatus;
            var flags = DispositionDelete | DispositionPosixSemantics | DispositionIgnoreReadOnly;
            var status = Interop.NtSetInformationFile(handle, &ioStatus, &flags, sizeof(uint), DispositionInformationEx);
            if (status is StatusInvalidInfoClass or StatusInvalidParameter or StatusNotSupported)
            {
                byte delete = 1;
                status = Interop.NtSetInformationFile(handle, &ioStatus, &delete, sizeof(byte), DispositionInformation);
            }

            if (status < 0)
                throw Error(status);
        }
    }

    public override void Move(HostDirectory sourceDirectory, string sourceName, HostDirectory destinationDirectory, string destinationName, bool replace)
    {
        using var handle = Open(sourceDirectory, sourceName, DeleteAccess | ReadAttributes | Synchronize, FileOpen, SynchronousIo | OpenReparsePoint);
        var flags = replace ? RenameReplaceIfExists | RenamePosixSemantics | RenameIgnoreReadOnly : 0;
        SetName(handle, RenameInformationEx, RenameInformation, flags, destinationDirectory, destinationName);
    }

    /// <summary>Renames or links an open file (<c>FILE_RENAME_INFORMATION</c>, <c>FILE_LINK_INFORMATION</c>) to a name relative to a directory.</summary>
    private static void SetName(SafeFileHandle handle, int extendedInformationClass, int informationClass, uint flags, HostDirectory directory, string name)
    {
        unsafe
        {
            // Flags (or ReplaceIfExists), padded to the size of a pointer; RootDirectory; FileNameLength; FileName
            // The names have at most 255 characters (WasiHostFileSystem.ValidateName). The length is at least the size of
            // the structure, padded after its first character: a shorter length fails with STATUS_INFO_LENGTH_MISMATCH
            var headerSize = (nint.Size * 2) + sizeof(uint);
            var size = Math.Max(headerSize + (name.Length * 2), (headerSize + sizeof(char) + nint.Size - 1) & -nint.Size);
            var buffer = stackalloc byte[size];
            new Span<byte>(buffer, size).Clear();
            *(nint*)(buffer + nint.Size) = Handle(directory).DangerousGetHandle();
            *(uint*)(buffer + (nint.Size * 2)) = (uint)(name.Length * 2);
            name.AsSpan().CopyTo(new Span<char>(buffer + headerSize, name.Length));

            IoStatusBlock ioStatus;
            var status = StatusInvalidInfoClass;
            if (extendedInformationClass != 0)
            {
                *(uint*)buffer = flags;
                status = Interop.NtSetInformationFile(handle, &ioStatus, buffer, (uint)size, extendedInformationClass);
            }

            if (status is StatusInvalidInfoClass or StatusInvalidParameter or StatusNotSupported)
            {
                *(uint*)buffer = (flags & RenameReplaceIfExists) != 0 ? 1u : 0u;
                status = Interop.NtSetInformationFile(handle, &ioStatus, buffer, (uint)size, informationClass);
            }

            GC.KeepAlive(directory);
            if (status < 0)
                throw Error(status);
        }
    }

    public override void SetTimes(HostDirectory directory, string? name, DateTimeOffset? lastAccessTime, DateTimeOffset? lastWriteTime)
    {
        unsafe
        {
            using var handle = Open(directory, name, WriteAttributes | Synchronize, FileOpen, SynchronousIo | OpenReparsePoint);

            // FILE_BASIC_INFORMATION: CreationTime, LastAccessTime, LastWriteTime, ChangeTime, FileAttributes; 0 keeps a value
            var information = stackalloc long[5];
            new Span<long>(information, 5).Clear();
            information[1] = lastAccessTime?.ToFileTime() ?? 0;
            information[2] = lastWriteTime?.ToFileTime() ?? 0;
            IoStatusBlock ioStatus;
            var status = Interop.NtSetInformationFile(handle, &ioStatus, information, 5 * sizeof(long), BasicInformation);
            if (status < 0)
                throw Error(status);
        }
    }

    public override void CreateSymbolicLink(HostDirectory directory, string name, string target, bool isDirectory)
    {
        unsafe
        {
            using var handle = Open(directory, name, WriteData | WriteAttributes | DeleteAccess | Synchronize, FileCreate, (isDirectory ? DirectoryFile : NonDirectoryFile) | SynchronousIo | OpenReparsePoint, AttributeNormal);

            // REPARSE_DATA_BUFFER of a relative symbolic link: the substitute name and the print name are the target
            var targetLength = target.Length * 2;
            var buffer = new byte[20 + (targetLength * 2)];
            BinaryPrimitives.WriteUInt32LittleEndian(buffer, SymbolicLinkTag);
            BinaryPrimitives.WriteUInt16LittleEndian(buffer.AsSpan(4), (ushort)(buffer.Length - 8));
            BinaryPrimitives.WriteUInt16LittleEndian(buffer.AsSpan(10), (ushort)targetLength);
            BinaryPrimitives.WriteUInt16LittleEndian(buffer.AsSpan(12), (ushort)targetLength);
            BinaryPrimitives.WriteUInt16LittleEndian(buffer.AsSpan(14), (ushort)targetLength);
            BinaryPrimitives.WriteUInt32LittleEndian(buffer.AsSpan(16), RelativeSymbolicLink);
            Encoding.Unicode.GetBytes(target, buffer.AsSpan(20));
            Encoding.Unicode.GetBytes(target, buffer.AsSpan(20 + targetLength));
            bool succeeded;
            fixed (byte* pointer = buffer)
            {
                succeeded = buffer.Length <= MaximumReparseDataSize && Interop.DeviceIoControl(handle, SetReparsePoint, pointer, buffer.Length, null, 0, out _, 0);
            }

            if (!succeeded)
            {
                // The link cannot be created (the privilege, or the developer mode, is missing): the empty file is deleted
                var error = buffer.Length <= MaximumReparseDataSize ? Marshal.GetLastPInvokeError() : 206 /* FILENAME_EXCED_RANGE */;
                SetDeleted(handle);
                throw new WasiException(WasiErrors.FromWin32Error(error));
            }
        }
    }

    public override void CreateHardLink(HostDirectory directory, string name, HostDirectory existingDirectory, string existingName)
    {
        // The handle opens the existing entry itself: a hard link of a symbolic link is a link to the symbolic link
        using var handle = Open(existingDirectory, existingName, WriteAttributes | Synchronize, FileOpen, SynchronousIo | OpenReparsePoint);
        SetName(handle, extendedInformationClass: 0, LinkInformation, flags: 0, directory, name);
    }

    [StructLayout(LayoutKind.Auto)]
    private readonly record struct FileInformation(uint Attributes, long LastAccessTime, long LastWriteTime, uint Volume, ulong Size, uint LinkCount, ulong Index);

    private sealed class WindowsDirectory(SafeFileHandle handle) : HostDirectory
    {
        public SafeFileHandle Handle { get; } = handle;

        public override void Dispose() => Handle.Dispose();
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct UnicodeString
    {
        public ushort Length;
        public ushort MaximumLength;
        public char* Buffer;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ObjectAttributes
    {
        public int Length;
        public nint RootDirectory;
        public UnicodeString* ObjectName;
        public uint Attributes;
        public void* SecurityDescriptor;
        public void* SecurityQualityOfService;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct IoStatusBlock
    {
        public nint Status;
        public nint Information;
    }

#if NET11_0_OR_GREATER
    private static partial class Interop
    {
        [LibraryImport("ntdll.dll", EntryPoint = "NtCreateFile")]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        internal static unsafe partial int NtCreateFile(nint* handle, uint desiredAccess, ObjectAttributes* objectAttributes, IoStatusBlock* ioStatus, long* allocationSize, uint fileAttributes, uint shareAccess, uint createDisposition, uint createOptions, void* extendedAttributes, uint extendedAttributesLength);

        [LibraryImport("ntdll.dll", EntryPoint = "NtQueryInformationFile")]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        internal static unsafe partial int NtQueryInformationFile(SafeFileHandle handle, IoStatusBlock* ioStatus, void* information, uint length, int informationClass);

        [LibraryImport("ntdll.dll", EntryPoint = "NtSetInformationFile")]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        internal static unsafe partial int NtSetInformationFile(SafeFileHandle handle, IoStatusBlock* ioStatus, void* information, uint length, int informationClass);

        [LibraryImport("ntdll.dll", EntryPoint = "RtlNtStatusToDosError")]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        internal static unsafe partial uint RtlNtStatusToDosError(int status);

        [LibraryImport("kernel32.dll", EntryPoint = "CreateFileW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        internal static unsafe partial SafeFileHandle CreateFile(string fileName, uint desiredAccess, uint shareMode, nint securityAttributes, uint creationDisposition, uint flagsAndAttributes, nint templateFile);

        [LibraryImport("kernel32.dll", EntryPoint = "GetFileInformationByHandle", SetLastError = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        internal static unsafe partial int GetFileInformationByHandle(SafeFileHandle file, byte* information);

        [LibraryImport("kernel32.dll", EntryPoint = "GetFileInformationByHandleEx", SetLastError = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static unsafe partial bool GetFileInformationByHandleEx(SafeFileHandle file, int informationClass, byte* information, int size);

        [LibraryImport("kernel32.dll", EntryPoint = "DeviceIoControl", SetLastError = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static unsafe partial bool DeviceIoControl(SafeFileHandle device, uint controlCode, byte* inBuffer, int inBufferSize, byte* outBuffer, int outBufferSize, out int bytesReturned, nint overlapped);
    }
#else
    [SuppressMessage("Interoperability", "SYSLIB1054:Use 'LibraryImportAttribute' instead of 'DllImportAttribute' to generate P/Invoke marshalling code at compile time", Justification = "The code generated by the LibraryImport generator of .NET 10 does not compile under the updated memory safety rules")]
    private static class Interop
    {
        [DllImport("ntdll.dll", EntryPoint = "NtCreateFile", ExactSpelling = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        internal static unsafe extern int NtCreateFile(nint* handle, uint desiredAccess, ObjectAttributes* objectAttributes, IoStatusBlock* ioStatus, long* allocationSize, uint fileAttributes, uint shareAccess, uint createDisposition, uint createOptions, void* extendedAttributes, uint extendedAttributesLength);

        [DllImport("ntdll.dll", EntryPoint = "NtQueryInformationFile", ExactSpelling = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        internal static unsafe extern int NtQueryInformationFile(SafeFileHandle handle, IoStatusBlock* ioStatus, void* information, uint length, int informationClass);

        [DllImport("ntdll.dll", EntryPoint = "NtSetInformationFile", ExactSpelling = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        internal static unsafe extern int NtSetInformationFile(SafeFileHandle handle, IoStatusBlock* ioStatus, void* information, uint length, int informationClass);

        [DllImport("ntdll.dll", EntryPoint = "RtlNtStatusToDosError", ExactSpelling = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        internal static unsafe extern uint RtlNtStatusToDosError(int status);

        [DllImport("kernel32.dll", EntryPoint = "CreateFileW", ExactSpelling = true, SetLastError = true, CharSet = CharSet.Unicode)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        internal static unsafe extern SafeFileHandle CreateFile(string fileName, uint desiredAccess, uint shareMode, nint securityAttributes, uint creationDisposition, uint flagsAndAttributes, nint templateFile);

        [DllImport("kernel32.dll", EntryPoint = "GetFileInformationByHandle", ExactSpelling = true, SetLastError = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        internal static unsafe extern int GetFileInformationByHandle(SafeFileHandle file, byte* information);

        [DllImport("kernel32.dll", EntryPoint = "GetFileInformationByHandleEx", ExactSpelling = true, SetLastError = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static unsafe extern bool GetFileInformationByHandleEx(SafeFileHandle file, int informationClass, byte* information, int size);

        [DllImport("kernel32.dll", EntryPoint = "DeviceIoControl", ExactSpelling = true, SetLastError = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static unsafe extern bool DeviceIoControl(SafeFileHandle device, uint controlCode, byte* inBuffer, int inBufferSize, byte* outBuffer, int outBufferSize, out int bytesReturned, nint overlapped);
    }
#endif
}
