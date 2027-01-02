using System.Buffers.Binary;
using System.Diagnostics.CodeAnalysis;
using System.IO.Compression;
using System.Runtime.ExceptionServices;
using System.Text;
using System.Text.Unicode;
using Meziantou.Framework.Compression.Internals.Deflate;
using Meziantou.Framework.Compression.Internals.IO;
using Meziantou.Framework.Compression.Internals.Lzma;
using Meziantou.Framework.Compression.Internals.Ppmd;

namespace Meziantou.Framework.Compression.Internals.Zip;

/// <summary>
/// Writes the entries of a zip archive one after the other, then its central directory. On a seekable stream, the local
/// header of an entry is written with placeholders, and rewritten once the content is written; otherwise the local header
/// has the data descriptor flag (bit 3), and a data descriptor with a signature follows the content. The content of a
/// ZipCrypto entry is always followed by a data descriptor: its encryption header depends on the CRC otherwise, which is
/// not known before the content.
/// </summary>
/// <remarks>
/// A write that fails leaves an unknown part of the data in the archive: the writer then keeps the exception, throws it
/// again at the next writes, and must not write the central directory (<see cref="HasFailed"/>).
/// </remarks>
[SuppressMessage("Design", "CA1001:Types that own disposable fields should be disposable", Justification = "The field is a memory buffer, which has nothing to release")]
internal sealed class ZipWriter
{
    public const ushort VersionMadeBySpecification = 63;
    public const int HostMsDos = 0;
    public const int HostUnix = 3;

    private const uint Zip64EndOfCentralDirectorySignature = 0x06064B50;
    private const uint Zip64LocatorSignature = 0x07064B50;
    private const uint EndOfCentralDirectorySignature = 0x06054B50;
    private const int AesSmallFileLength = 20;
    private const long KnownLargeLength = 0xF0000000;
    private const int CopyBufferLength = 81920;

    private readonly Stream _output;
    private readonly bool _seekable;
    private readonly Zip64Mode _zip64;
    private readonly long _initialLength;

    // The headers of the directories, which are written with the next data: a directory is created without any I/O
    private readonly PendingWriteStream _directories = new();
    private ExceptionDispatchInfo? _failure;

    // The position after the entries and the directories, even the ones that are not written yet
    private long _position;

    public ZipWriter(Stream output, Zip64Mode zip64)
    {
        _output = output;
        _seekable = output.CanSeek;
        _zip64 = zip64;
        _position = _seekable ? output.Position : 0;
        _initialLength = _seekable ? output.Length : 0;
    }

    /// <summary>Gets a value indicating whether a write failed: the archive cannot be completed.</summary>
    public bool HasFailed => _failure is not null;

    /// <summary>Gets the stream of the entry being written, or <see langword="null"/>.</summary>
    public EntryWriteStream? OpenStream { get; private set; }

    /// <summary>Checks the settings of an entry: the method and the encryption must be supported.</summary>
    public static void Validate(ZipEntrySettings settings)
    {
        if (settings.IsDirectory)
            return;

        switch (settings.Method)
        {
            case ZipCompressionMethod.Stored or ZipCompressionMethod.Deflate or ZipCompressionMethod.BZip2 or ZipCompressionMethod.Lzma or ZipCompressionMethod.Ppmd or ZipCompressionMethod.Xz:
                break;

            case ZipCompressionMethod.Zstandard:
#if !NET11_0_OR_GREATER
                throw new NotSupportedException("Writing a zip entry compressed with Zstandard (method 93) needs .NET 11 or later, whose System.IO.Compression has a Zstandard encoder.");
#else
                break;
#endif

            default:
                throw new NotSupportedException($"The compression method {settings.Method} cannot be written: it is read only, or not supported.");
        }

        if (settings.Level is not (CompressionLevel.Optimal or CompressionLevel.Fastest or CompressionLevel.NoCompression or CompressionLevel.SmallestSize))
            throw new ArgumentOutOfRangeException(nameof(settings), settings.Level, "The compression level is not supported.");

        if (settings.Password is not null && settings.Encryption is not (ZipEncryption.ZipCrypto or ZipEncryption.Aes128 or ZipEncryption.Aes192 or ZipEncryption.Aes256))
            throw new ArgumentException($"The encryption {settings.Encryption} cannot be written.", nameof(settings));
    }

    /// <summary>Opens the stream that writes the content of a new entry. Disposing the stream completes the entry.</summary>
    public EntryWriteStream OpenEntry(ZipEntrySettings settings)
    {
        ThrowIfFailed();
        if (OpenStream is not null)
            throw new InvalidOperationException("Another entry of the archive is being written: dispose its stream before writing another entry.");

        Validate(settings);
        var stream = new EntryWriteStream(this, CreateRecord(settings), settings);
        OpenStream = stream;
        return stream;
    }

    /// <summary>Adds a directory: its header is written with the next data (see <see cref="FlushAsync"/>).</summary>
    public ZipWriterRecord AddDirectory(ZipEntrySettings settings)
    {
        ThrowIfFailed();
        var record = CreateRecord(settings);
        var header = record.BuildLocalHeader();
        _directories.Write(header);
        _position += header.Length;
        record.TotalLength = header.Length;
        return record;
    }

    /// <summary>Writes the headers of the directories that are not written yet, and flushes the output.</summary>
    public async ValueTask FlushAsync(bool async, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ThrowIfFailed();
        try
        {
            await WritePendingAsync(async, _directories, cancellationToken).ConfigureAwait(false);
            if (async)
            {
                await _output.FlushAsync(cancellationToken).ConfigureAwait(false);
            }
            else
            {
                _output.Flush();
            }
        }
        catch (Exception ex)
        {
            Fail(ex);
            throw;
        }
    }

    /// <summary>Throws an <see cref="IOException"/> when a write failed.</summary>
    public void ThrowIfFailed()
    {
        if (_failure is not null)
            throw new IOException("The zip archive cannot be written anymore: a previous write failed.", _failure.SourceException);
    }

    /// <summary>Makes the next writes fail. The stream of the current entry releases its codecs when it is disposed.</summary>
    public void Abort() => Fail(new InvalidOperationException("The zip archive is aborted."));

    private void Fail(Exception exception) => _failure ??= ExceptionDispatchInfo.Capture(exception);

    /// <summary>Copies an entry written by another <see cref="ZipWriter"/> (the staging area of the Update mode): its local header, its content and its data descriptor.</summary>
    public async ValueTask CopyEntryAsync(bool async, Stream source, ZipWriterRecord record, CancellationToken cancellationToken)
    {
        source.Position = record.LocalHeaderOffset;
        record.LocalHeaderOffset = _position;
        await CopyBytesAsync(async, source, record.TotalLength, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Copies an entry of an existing archive without decoding it: its local header and its content, then a new data
    /// descriptor when it has one. The central directory record keeps the fields of the archive, and its extra fields but
    /// the zip64 one, which is written again with the new offset.
    /// </summary>
    public async ValueTask CopyExistingEntryAsync(bool async, Stream source, ZipEntryInfo info, ZipWriterRecord record, CancellationToken cancellationToken)
    {
        source.Position = info.LocalHeaderOffset;
        var fixedHeader = new byte[ZipEntryInfo.LocalHeaderLength];
        await ReadExactlyAsync(async, source, fixedHeader, cancellationToken).ConfigureAwait(false);
        if (BinaryPrimitives.ReadUInt32LittleEndian(fixedHeader) != ZipEntryInfo.LocalHeaderSignature)
            throw new InvalidDataException($"The local header of the zip entry '{info.FullName}' is not found.");

        var nameLength = BinaryPrimitives.ReadUInt16LittleEndian(fixedHeader.AsSpan(26));
        var variable = new byte[nameLength + BinaryPrimitives.ReadUInt16LittleEndian(fixedHeader.AsSpan(28))];
        info.ThrowIfOverlapping(info.LocalHeaderOffset + fixedHeader.Length + variable.Length);
        await ReadExactlyAsync(async, source, variable, cancellationToken).ConfigureAwait(false);
        record.LocalZip64 = HasZip64Extra(variable.AsSpan(nameLength));
        record.LocalHeaderOffset = _position;
        if (record.RewriteLocalName)
        {
            // The name of the central directory record, with its UTF-8 flag, in the local header too
            var flags = (ushort)(BinaryPrimitives.ReadUInt16LittleEndian(fixedHeader.AsSpan(6)) | ZipEntryInfo.FlagUtf8);
            BinaryPrimitives.WriteUInt16LittleEndian(fixedHeader.AsSpan(6), flags);
            BinaryPrimitives.WriteUInt16LittleEndian(fixedHeader.AsSpan(26), checked((ushort)record.Name.Length));
            variable = [.. record.Name, .. variable.AsSpan(nameLength)];
        }

        await WriteBytesAsync(async, fixedHeader, cancellationToken).ConfigureAwait(false);
        await WriteBytesAsync(async, variable, cancellationToken).ConfigureAwait(false);
        await CopyBytesAsync(async, source, info.CompressedSize, cancellationToken).ConfigureAwait(false);
        var length = fixedHeader.Length + variable.Length + info.CompressedSize;
        if (record.HasDataDescriptor)
        {
            var descriptor = record.BuildDataDescriptor();
            await WriteBytesAsync(async, descriptor, cancellationToken).ConfigureAwait(false);
            length += descriptor.Length;
        }

        record.TotalLength = length;
    }

    /// <summary>Gets a value indicating whether extra fields have a zip64 extra field.</summary>
    public static bool HasZip64Extra(ReadOnlySpan<byte> extra)
    {
        while (extra.Length >= 4)
        {
            var id = BinaryPrimitives.ReadUInt16LittleEndian(extra);
            var size = BinaryPrimitives.ReadUInt16LittleEndian(extra[2..]);
            if (id == ZipWriterRecord.Zip64ExtraId)
                return true;

            if (size > extra.Length - 4)
                return false;

            extra = extra[(4 + size)..];
        }

        return false;
    }

    /// <summary>Removes the zip64 extra field of extra fields (the writer writes its own). The bytes after a truncated field are kept.</summary>
    public static byte[] RemoveZip64Extra(ReadOnlySpan<byte> extra)
    {
        var result = new List<byte>(extra.Length);
        while (extra.Length >= 4)
        {
            var id = BinaryPrimitives.ReadUInt16LittleEndian(extra);
            var size = BinaryPrimitives.ReadUInt16LittleEndian(extra[2..]);
            if (size > extra.Length - 4)
                break;

            if (id != ZipWriterRecord.Zip64ExtraId)
            {
                result.AddRange(extra[..(4 + size)]);
            }

            extra = extra[(4 + size)..];
        }

        result.AddRange(extra);
        return [.. result];
    }

    /// <summary>Writes the central directory and the end of central directory records (and the zip64 ones when needed).</summary>
    public async ValueTask WriteCentralDirectoryAsync(bool async, IReadOnlyList<ZipWriterRecord> records, byte[] comment, CancellationToken cancellationToken)
    {
        ThrowIfFailed();
        await WritePendingAsync(async, BuildCentralDirectory(records, comment), cancellationToken).ConfigureAwait(false);
        await FlushAsync(async, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Encodes a name or a comment: ASCII, or UTF-8 when <paramref name="utf8"/> is set.</summary>
    public static byte[] Encode(string value, bool utf8) => utf8 ? Encoding.UTF8.GetBytes(value) : Encoding.ASCII.GetBytes(value);

    /// <summary>
    /// Encodes the comment of an entry whose name is written already: UTF-8 when the entry has the UTF-8 flag, otherwise the
    /// code page 437 when it can, otherwise UTF-8 with the flag added (to the central directory record only).
    /// </summary>
    public static byte[] EncodeComment(string value, ref ushort flags)
    {
        if ((flags & ZipEntryInfo.FlagUtf8) != 0)
            return Encoding.UTF8.GetBytes(value);

        if (Cp437.TryGetBytes(value) is { } bytes)
            return bytes;

        flags |= ZipEntryInfo.FlagUtf8;
        return Encoding.UTF8.GetBytes(value);
    }

    /// <summary>
    /// Encodes the comment of the archive, which has no encoding flag: the code page 437 when it can (the encoding the
    /// readers assume), otherwise UTF-8. A comment whose bytes in the code page 437 would be read as UTF-8 (see
    /// <see cref="DecodeArchiveComment"/>) is written in UTF-8 too.
    /// </summary>
    public static byte[] EncodeArchiveComment(string? value)
    {
        if (string.IsNullOrEmpty(value))
            return [];

        return Cp437.TryGetBytes(value) is { } bytes && (Ascii.IsValid(bytes) || !Utf8.IsValid(bytes)) ? bytes : Encoding.UTF8.GetBytes(value);
    }

    /// <summary>
    /// Decodes the comment of an archive: UTF-8 when its bytes are valid UTF-8 (the encoding of the tools of Linux and macOS),
    /// which a text in another encoding is very rarely, otherwise the code page 437.
    /// </summary>
    public static string DecodeArchiveComment(ReadOnlySpan<byte> comment)
    {
        return Utf8.IsValid(comment) ? Encoding.UTF8.GetString(comment) : Cp437.GetString(comment);
    }

    /// <summary>Gets the MS-DOS date and time of a time, in the local time zone, clamped to the range of MS-DOS (1980 to 2107).</summary>
    public static (ushort Date, ushort Time) ToDosTime(DateTimeOffset value)
    {
        if (value.UtcDateTime.Year < 1980)
            return (0x21, 0); // 1980-01-01 00:00:00

        if (value.UtcDateTime.Year > 2107)
            return ((127 << 9) | (12 << 5) | 31, (23 << 11) | (59 << 5) | 29); // 2107-12-31 23:59:58

        var local = value.ToLocalTime().DateTime;
        if (local.Year < 1980)
            return (0x21, 0);

        if (local.Year > 2107)
            return ((127 << 9) | (12 << 5) | 31, (23 << 11) | (59 << 5) | 29);

        var date = ((local.Year - 1980) << 9) | (local.Month << 5) | local.Day;
        var time = (local.Hour << 11) | (local.Minute << 5) | (local.Second / 2);
        return ((ushort)date, (ushort)time);
    }

    private ZipWriterRecord CreateRecord(ZipEntrySettings settings)
    {
        var comment = settings.Comment;
        var utf8 = !Ascii.IsValid(settings.FullName) || !Ascii.IsValid(comment);
        var name = Encode(settings.FullName, utf8);
        if (name.Length > ushort.MaxValue)
            throw new ArgumentException("The name of the entry is longer than 65535 bytes.", nameof(settings));

        var commentBytes = Encode(comment, utf8);
        if (commentBytes.Length > ushort.MaxValue)
            throw new ArgumentException("The comment of the entry is longer than 65535 bytes.", nameof(settings));

        var directory = settings.IsDirectory;
        var method = directory ? ZipCompressionMethod.Stored : settings.Method;
        var encryption = directory || settings.Password is null ? ZipEncryption.None : settings.Encryption;
        var isAes = encryption is ZipEncryption.Aes128 or ZipEncryption.Aes192 or ZipEncryption.Aes256;

        ushort flags = utf8 ? ZipEntryInfo.FlagUtf8 : (ushort)0;
        if (encryption is not ZipEncryption.None)
        {
            flags |= ZipEntryInfo.FlagEncrypted;
        }

        if (!directory && (!_seekable || encryption is ZipEncryption.ZipCrypto))
        {
            flags |= ZipEntryInfo.FlagDataDescriptor;
        }

        switch (method)
        {
            case ZipCompressionMethod.Lzma:
                flags |= ZipWriterRecord.FlagLzmaEndMarker;
                break;

            case ZipCompressionMethod.Deflate:
                // The deflate option bits (APPNOTE 4.4.4): maximum, fast and super fast
                flags |= settings.Level switch
                {
                    CompressionLevel.SmallestSize => 0x2,
                    CompressionLevel.Fastest => 0x4,
                    CompressionLevel.NoCompression => 0x6,
                    _ => 0,
                };
                break;
        }

        var localZip64 = !directory && (_zip64 is Zip64Mode.Always || settings.KnownLength >= KnownLargeLength);
        var (dosDate, dosTime) = ToDosTime(settings.LastWriteTime);
        var unixSeconds = settings.LastWriteTime.ToUnixTimeSeconds();
        return new ZipWriterRecord
        {
            Name = name,
            Comment = commentBytes,
            VersionMadeBy = settings.VersionMadeBy,
            VersionNeeded = GetVersionNeeded(method, directory, localZip64, encryption),
            Flags = flags,
            RawMethod = isAes ? ZipEntryInfo.AesMethod : (ushort)method,
            Method = (ushort)method,
            DosDate = dosDate,
            DosTime = dosTime,
            UnixTime = unixSeconds is >= int.MinValue and <= int.MaxValue ? (int)unixSeconds : null,
            ExternalAttributes = settings.ExternalAttributes,
            Encryption = encryption,

            // AE-2 (no CRC) for the small entries, as WinZip does; the size of an entry is not known before its local header
            // on a stream that is not seekable: AE-2 there too, the authentication code checks the content
            AesVendorVersion = isAes ? (_seekable ? (ushort)1 : (ushort)2) : (ushort)0,
            LocalZip64 = localZip64,
            AlwaysZip64 = _zip64 is Zip64Mode.Always,
            LocalHeaderOffset = _position,
        };
    }

    public static ushort GetVersionNeeded(ZipCompressionMethod method, bool directory, bool zip64, ZipEncryption encryption)
    {
        int version = directory ? 20 : method switch
        {
            ZipCompressionMethod.Stored => 10,
            ZipCompressionMethod.Deflate => 20,
            ZipCompressionMethod.BZip2 => 46,
            _ => 63,
        };

        if (encryption is ZipEncryption.ZipCrypto)
        {
            version = Math.Max(version, 20);
        }
        else if (encryption is not ZipEncryption.None)
        {
            version = Math.Max(version, 51);
        }

        if (zip64)
        {
            version = Math.Max(version, 45);
        }

        return (ushort)version;
    }

    internal static Stream? CreateCompressor(ZipEntrySettings settings, Stream output)
    {
        var level = settings.Level;
        switch (settings.Method)
        {
            case ZipCompressionMethod.Stored:
                return null;

            case ZipCompressionMethod.Deflate:
                return level is CompressionLevel.SmallestSize
                    ? new DeflateEncoderStream(output, DeflateEncoderSettings.SmallestSize, leaveOpen: true)
                    : new DeflateStream(output, level, leaveOpen: true);

            case ZipCompressionMethod.BZip2:
                return new BZip2Stream(output, new BZip2CompressionOptions { BlockSize = BZip2Stream.GetBlockSize(level), MaxDegreeOfParallelism = settings.MaxDegreeOfParallelism }, leaveOpen: true);

            case ZipCompressionMethod.Xz:
                return new XzStream(output, level, leaveOpen: true);

#if NET11_0_OR_GREATER
            case ZipCompressionMethod.Zstandard:
                // ZstandardStream is not available on the browser (WebAssembly)
                if (OperatingSystem.IsBrowser())
                    throw new PlatformNotSupportedException("The Zstandard compression is not supported on the browser.");

                return new ZstandardStream(output, level, leaveOpen: true);
#endif

            case ZipCompressionMethod.Lzma:
            {
                // The version of the LZMA SDK (9.20, as 7-Zip writes it), the length of the properties, then the properties
                var encoder = new LzmaEncoderStream(output, LzmaEncoderSettings.FromPreset(CodecStreamCore.GetPreset(level)), writeEndMarker: true, leaveOpen: true);
                output.Write([9, 20, 5, 0]);
                output.Write(encoder.Properties);
                return encoder;
            }

            case ZipCompressionMethod.Ppmd:
            {
                // The levels of 7-Zip, and its smaller model for a short content of a known length
                var sevenZipLevel = level switch
                {
                    CompressionLevel.Optimal => 5,
                    CompressionLevel.SmallestSize => 9,
                    _ => 1,
                };

                var (order, memoryInMiB, restoreMethod) = Ppmd8EncoderStream.GetDefaultParameters(sevenZipLevel, settings.KnownLength);
                Span<byte> header = stackalloc byte[2];
                BinaryPrimitives.WriteUInt16LittleEndian(header, Ppmd8EncoderStream.GetZipHeader(order, memoryInMiB, restoreMethod));
                output.Write(header);
                return new Ppmd8EncoderStream(output, order, memoryInMiB << 20, restoreMethod, leaveOpen: true);
            }

            default:
                throw new NotSupportedException($"The compression method {settings.Method} cannot be written.");
        }
    }

    private PendingWriteStream BuildCentralDirectory(IReadOnlyList<ZipWriterRecord> records, byte[] comment)
    {
        var buffer = new PendingWriteStream();
        var start = _position;
        foreach (var record in records)
        {
            record.WriteCentralRecord(buffer);
        }

        var size = buffer.TotalWritten;
        long count = records.Count;
        var end = start + size;
        if (_zip64 is Zip64Mode.Always || count >= ushort.MaxValue || start >= ZipWriterRecord.MaxClassicValue || size >= ZipWriterRecord.MaxClassicValue || NeedsZip64Locator(buffer, start))
        {
            Span<byte> record = stackalloc byte[56 + 20];
            BinaryPrimitives.WriteUInt32LittleEndian(record, Zip64EndOfCentralDirectorySignature);
            BinaryPrimitives.WriteUInt64LittleEndian(record[4..], 44);
            BinaryPrimitives.WriteUInt16LittleEndian(record[12..], VersionMadeBySpecification);
            BinaryPrimitives.WriteUInt16LittleEndian(record[14..], 45);
            BinaryPrimitives.WriteUInt32LittleEndian(record[16..], 0);
            BinaryPrimitives.WriteUInt32LittleEndian(record[20..], 0);
            BinaryPrimitives.WriteUInt64LittleEndian(record[24..], (ulong)count);
            BinaryPrimitives.WriteUInt64LittleEndian(record[32..], (ulong)count);
            BinaryPrimitives.WriteUInt64LittleEndian(record[40..], (ulong)size);
            BinaryPrimitives.WriteUInt64LittleEndian(record[48..], (ulong)start);

            var locator = record[56..];
            BinaryPrimitives.WriteUInt32LittleEndian(locator, Zip64LocatorSignature);
            BinaryPrimitives.WriteUInt32LittleEndian(locator[4..], 0);
            BinaryPrimitives.WriteUInt64LittleEndian(locator[8..], (ulong)end);
            BinaryPrimitives.WriteUInt32LittleEndian(locator[16..], 1);
            buffer.Write(record);
        }

        Span<byte> eocd = stackalloc byte[22];
        BinaryPrimitives.WriteUInt32LittleEndian(eocd, EndOfCentralDirectorySignature);
        BinaryPrimitives.WriteUInt16LittleEndian(eocd[8..], (ushort)Math.Min(count, ushort.MaxValue));
        BinaryPrimitives.WriteUInt16LittleEndian(eocd[10..], (ushort)Math.Min(count, ushort.MaxValue));
        BinaryPrimitives.WriteUInt32LittleEndian(eocd[12..], (uint)Math.Min(size, ZipWriterRecord.MaxClassicValue));
        BinaryPrimitives.WriteUInt32LittleEndian(eocd[16..], (uint)Math.Min(start, ZipWriterRecord.MaxClassicValue));
        BinaryPrimitives.WriteUInt16LittleEndian(eocd[20..], (ushort)comment.Length);
        buffer.Write(eocd);
        buffer.Write(comment);
        _position += buffer.TotalWritten;
        return buffer;
    }

    /// <summary>
    /// Gets a value indicating whether the bytes before the end of central directory record can be read as a zip64 locator
    /// (20 bytes that start with its signature): many readers look for a locator there, whatever the end record says. They
    /// are the last bytes of the central directory (a comment, an extra field), or the data before an archive without entries,
    /// which are not known here. The zip64 records of the archive are then written after them.
    /// </summary>
    private static bool NeedsZip64Locator(PendingWriteStream centralDirectory, long start)
    {
        if (centralDirectory.TotalWritten is 0)
            return start > 0;

        return BinaryPrimitives.ReadUInt32LittleEndian(centralDirectory.Pending[^20..]) == Zip64LocatorSignature;
    }

    /// <summary>Writes the headers of the directories, then bytes that are in memory (the position is already after them).</summary>
    private async ValueTask WritePendingAsync(bool async, PendingWriteStream pending, CancellationToken cancellationToken)
    {
        if (async)
        {
            await _directories.CopyPendingToAsync(_output, cancellationToken).ConfigureAwait(false);
            await pending.CopyPendingToAsync(_output, cancellationToken).ConfigureAwait(false);
        }
        else
        {
            _directories.CopyPendingTo(_output);
            pending.CopyPendingTo(_output);
        }
    }

    private async ValueTask WriteBytesAsync(bool async, ReadOnlyMemory<byte> data, CancellationToken cancellationToken)
    {
        if (async)
        {
            await _output.WriteAsync(data, cancellationToken).ConfigureAwait(false);
        }
        else
        {
            _output.Write(data.Span);
        }

        _position += data.Length;
    }

    private async ValueTask CopyBytesAsync(bool async, Stream source, long length, CancellationToken cancellationToken)
    {
        await CopyAsync(async, source, _output, length, cancellationToken).ConfigureAwait(false);
        _position += length;
    }

    /// <summary>Copies bytes of a stream, or throws an <see cref="InvalidDataException"/> when it ends first.</summary>
    public static async ValueTask CopyAsync(bool async, Stream source, Stream destination, long length, CancellationToken cancellationToken)
    {
        var buffer = new byte[(int)Math.Min(CopyBufferLength, Math.Max(length, 1))];
        while (length > 0)
        {
            var chunk = buffer.AsMemory(0, (int)Math.Min(buffer.Length, length));
            var read = async ? await source.ReadAsync(chunk, cancellationToken).ConfigureAwait(false) : source.Read(chunk.Span);
            if (read is 0)
                throw new InvalidDataException("The content of a zip entry is truncated.");

            if (async)
            {
                await destination.WriteAsync(chunk[..read], cancellationToken).ConfigureAwait(false);
            }
            else
            {
                destination.Write(chunk.Span[..read]);
            }

            length -= read;
        }
    }

    private static async ValueTask ReadExactlyAsync(bool async, Stream source, byte[] buffer, CancellationToken cancellationToken)
    {
        if (async)
        {
            await source.ReadExactlyOrThrowAsync(buffer, cancellationToken).ConfigureAwait(false);
        }
        else
        {
            source.ReadExactlyOrThrow(buffer);
        }
    }

    /// <summary>
    /// The write-only stream of the content of a new entry: the content is compressed, encrypted, and written to memory,
    /// which is copied to the archive after each write. Disposing it completes the entry. After a write that failed, or that
    /// was canceled, the next ones throw the same exception (a <see cref="StreamWriter"/> writes the rest of its buffer when
    /// it is disposed: another exception would replace the first one), and disposing the stream writes nothing.
    /// </summary>
    internal sealed class EntryWriteStream : WriteOnlyStreamBase
    {
        private const int ChunkLength = 64 * 1024;

        private readonly ZipWriter _writer;
        private readonly ZipWriterRecord _record;
        private readonly ZipEntrySettings _settings;
        private readonly System.IO.Hashing.Crc32 _crc = new();
        [SuppressMessage("Usage", "CA2213:Disposable fields should be disposed", Justification = "A memory buffer, which has nothing to release")]
        private PendingWriteStream _pending = null!;
        private long _contentStart;
        private Stream? _encryptor;
        private Stream? _compressor;
        private bool _compressorCreated;
        private long _length;
        private bool _started;
        private bool _completed;

        public EntryWriteStream(ZipWriter writer, ZipWriterRecord record, ZipEntrySettings settings)
        {
            _writer = writer;
            _record = record;
            _settings = settings;
            StartContent();
        }

        /// <summary>Gets or sets the action run once the entry is complete, with its record.</summary>
        public Action<ZipWriterRecord>? Completed { get; set; }

        public override bool CanWrite => !_completed;

        public override void Write(ReadOnlySpan<byte> buffer)
        {
            ThrowIfNotWritable();
            try
            {
                while (!buffer.IsEmpty)
                {
                    var chunk = buffer[..Math.Min(buffer.Length, ChunkLength)];
                    Append(chunk);
                    WritePending();
                    buffer = buffer[chunk.Length..];
                }
            }
            catch (Exception ex)
            {
                _writer.Fail(ex);
                throw;
            }
        }

        public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            ThrowIfNotWritable();
            try
            {
                while (!buffer.IsEmpty)
                {
                    var chunk = buffer[..Math.Min(buffer.Length, ChunkLength)];
                    Append(chunk.Span);
                    await WritePendingAsync(cancellationToken).ConfigureAwait(false);
                    buffer = buffer[chunk.Length..];
                }
            }
            catch (Exception ex)
            {
                _writer.Fail(ex);
                throw;
            }
        }

        public override void Flush()
        {
            ThrowIfNotWritable();
            _writer.FlushAsync(async: false, CancellationToken.None).AsTask().GetAwaiter().GetResult();
        }

        public override Task FlushAsync(CancellationToken cancellationToken)
        {
            ThrowIfNotWritable();
            return _writer.FlushAsync(async: true, cancellationToken).AsTask();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && !_completed)
            {
                _completed = true;
                if (_writer.HasFailed)
                {
                    Release();
                }
                else
                {
                    CompleteAsync(async: false).AsTask().GetAwaiter().GetResult();
                }
            }

            base.Dispose(disposing);
        }

        public override async ValueTask DisposeAsync()
        {
            if (!_completed)
            {
                _completed = true;
                if (_writer.HasFailed)
                {
                    Release();
                }
                else
                {
                    await CompleteAsync(async: true).ConfigureAwait(false);
                }
            }

            await base.DisposeAsync().ConfigureAwait(false);
        }

        /// <summary>
        /// Removes the entry from the archive, because its content cannot be read, or because its writes are canceled. The
        /// writer fails when the bytes that are already in the archive cannot be removed.
        /// </summary>
        /// <returns><see langword="true"/> when the entry is removed; <see langword="false"/> when the writer failed.</returns>
        public bool Abort(Exception exception)
        {
            if (!_completed)
            {
                _completed = true;
                Release();
                if (_writer._failure?.SourceException is null or OperationCanceledException)
                {
                    _writer._failure = null;
                    if (_started && !TryRemoveContent())
                    {
                        _writer.Fail(exception);
                    }
                }
            }

            return !_writer.HasFailed;
        }

        private bool TryRemoveContent()
        {
            if (!_writer._seekable)
                return false;

            try
            {
                var output = _writer._output;
                var position = _record.LocalHeaderOffset - _writer._directories.PendingLength;
                output.Position = position;
                output.SetLength(Math.Max(position, _writer._initialLength));
                return true;
            }
            catch (Exception)
            {
                // The caller has the exception that made the entry fail
                return false;
            }
        }

        private void ThrowIfNotWritable()
        {
            ObjectDisposedException.ThrowIf(_completed, this);
            _writer._failure?.Throw();
        }

        private void WritePending()
        {
            _started |= _pending.PendingLength > 0;
            _writer._directories.CopyPendingTo(_writer._output);
            _pending.CopyPendingTo(_writer._output);
        }

        private ValueTask WritePendingAsync(CancellationToken cancellationToken)
        {
            _started |= _pending.PendingLength > 0;
            return _writer.WritePendingAsync(async: true, _pending, cancellationToken);
        }

        /// <summary>Releases the codecs, without writing the end of the data.</summary>
        private void Release()
        {
            _writer.OpenStream = null;
            try
            {
                // They write the end of their data to memory
                _compressor?.Dispose();
                _encryptor?.Dispose();
            }
            catch (Exception)
            {
                // The caller has the exception that made the entry fail
            }
        }

        private async ValueTask CompleteAsync(bool async)
        {
            try
            {
                var patch = Complete();
                if (async)
                {
                    await WritePendingAsync(CancellationToken.None).ConfigureAwait(false);
                }
                else
                {
                    WritePending();
                }

                if (patch is not null)
                {
                    var output = _writer._output;
                    output.Position = _record.LocalHeaderOffset;
                    if (async)
                    {
                        await output.WriteAsync(patch).ConfigureAwait(false);
                    }
                    else
                    {
                        output.Write(patch);
                    }

                    output.Position = _writer._position;
                }
            }
            catch (Exception ex)
            {
                _writer.Fail(ex);
                throw;
            }

            Completed?.Invoke(_record);
        }

        /// <summary>Writes the local header and the encryption header to memory: nothing reaches the archive before the first byte of content.</summary>
        private void StartContent()
        {
            _pending = new PendingWriteStream();
            _pending.Write(_record.BuildLocalHeader());
            _contentStart = _pending.TotalWritten;
            _encryptor = _record.Encryption switch
            {
                ZipEncryption.ZipCrypto => new ZipCryptoEncryptStream(_pending, _settings.Password!, (byte)(_record.DosTime >> 8)),
                ZipEncryption.Aes128 or ZipEncryption.Aes192 or ZipEncryption.Aes256 => new WinZipAesEncryptStream(_pending, _settings.Password!, _record.Encryption),
                _ => null,
            };
        }

        private void Append(ReadOnlySpan<byte> data)
        {
            _crc.Append(data);
            _length += data.Length;
            (GetCompressor() ?? _encryptor ?? _pending).Write(data);
        }

        private Stream? GetCompressor()
        {
            if (!_compressorCreated)
            {
                _compressorCreated = true;
                _compressor = _settings.IsDirectory ? null : CreateCompressor(_settings, _encryptor ?? _pending);
            }

            return _compressor;
        }

        /// <summary>Flushes the codecs, adds the data descriptor, and returns the local header to write over the first one, if any.</summary>
        private byte[]? Complete()
        {
            var writer = _writer;
            writer.OpenStream = null;
            var record = _record;
            if (!_compressorCreated && record.Method is not (ushort)ZipCompressionMethod.Stored)
            {
                // An empty file is stored, as 7-Zip and ZipArchive write it: the zip decoder of 7-Zip expects no data for an
                // empty XZ entry, and the deflate encoder of .NET 10 writes nothing. Nothing is written to the archive yet:
                // the local header is written again.
                _encryptor?.Dispose();
                record.Method = (ushort)ZipCompressionMethod.Stored;
                if (!record.IsAes)
                {
                    record.RawMethod = (ushort)ZipCompressionMethod.Stored;
                }

                record.Flags &= unchecked((ushort)~0x0006);
                record.VersionNeeded = GetVersionNeeded(ZipCompressionMethod.Stored, directory: false, record.LocalZip64, record.Encryption);
                _settings.Method = ZipCompressionMethod.Stored;
                StartContent();
            }

            GetCompressor()?.Dispose();
            _encryptor?.Dispose();

            record.CompressedSize = _pending.TotalWritten - _contentStart;
            record.UncompressedSize = _length;
            record.Crc = _crc.GetCurrentHashAsUInt32();

            byte[]? patch = null;
            if (!record.HasDataDescriptor && _length + record.CompressedSize > 0)
            {
                if (record.IsAes && _length < AesSmallFileLength)
                {
                    record.AesVendorVersion = 2;
                }

                if (!record.LocalZip64 && (record.CompressedSize >= ZipWriterRecord.MaxClassicValue || record.UncompressedSize >= ZipWriterRecord.MaxClassicValue))
                {
                    // The local header has no room for the zip64 sizes: they go to a zip64 data descriptor
                    record.Flags |= ZipEntryInfo.FlagDataDescriptor;
                    record.VersionNeeded = Math.Max(record.VersionNeeded, (ushort)45);
                }

                if (_pending.TotalWritten == _pending.PendingLength)
                {
                    // Nothing reached the archive yet: the local header is updated in memory
                    _pending.Overwrite(0, record.BuildLocalHeader());
                }
                else
                {
                    patch = record.BuildLocalHeader();
                }
            }

            if (record.HasDataDescriptor)
            {
                _pending.Write(record.BuildDataDescriptor());
            }

            record.TotalLength = _pending.TotalWritten;
            writer._position += _pending.TotalWritten;
            return patch;
        }
    }
}
