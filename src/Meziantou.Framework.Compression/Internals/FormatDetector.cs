using System.Buffers.Binary;
using System.IO.Compression;
using Meziantou.Framework.Compression.Internals.GZip;
using Meziantou.Framework.Compression.Internals.IO;
using Meziantou.Framework.Compression.Internals.SevenZip;
using Meziantou.Framework.Compression.Internals.Zpaq;
using Meziantou.Framework.Compression.Internals.Zstandard;

namespace Meziantou.Framework.Compression.Internals;

/// <summary>Detects the format of an archive from its first bytes, and decompresses the compressed tar archives.</summary>
internal static class FormatDetector
{
    // Enough for the signatures and for a tar header behind a compression header
    public const int PeekLength = 1024;

    private const int TarBlockSize = 512;

    // The magic number and the length of the content
    private const int ZstandardSkippableFrameHeaderLength = 8;

    // The zeros that are read to find out whether data that start with zeros are a tar archive without entries, whose
    // length is a multiple of the blocking factor (10 KiB by default, 1 MiB for the largest usual one). Other formats start
    // with zeros, such as the ISO 9660 images (32 KiB)
    private const int MaxEmptyTarCheckLength = 1024 * 1024;

    /// <summary>
    /// Detects the format of the outer layer of the data of a seekable stream, from its current position, and restores the
    /// position. In addition to the first bytes, this method uses the end of the data: the first bytes of a self-extracting
    /// archive, and of the last volume of a split zip archive, are not a signature.
    /// </summary>
    public static async ValueTask<(ArchiveFormat Format, CompressionFormat Compression)> DetectOuterAsync(Stream stream, bool async, CancellationToken cancellationToken)
    {
        var position = stream.Position;
        try
        {
            var buffer = new byte[PeekLength];
            var read = await stream.ReadUpToAsync(buffer, buffer.Length, async, cancellationToken).ConfigureAwait(false);
            var header = buffer.AsMemory(0, read);
            var (format, compression) = DetectOuter(header.Span);
            if (format is ArchiveFormat.Tar && IsEmptyTarHeader(header.Span))
            {
                stream.Position = position;
                if (!await HasOnlyZerosAsync(stream, async, cancellationToken).ConfigureAwait(false))
                {
                    format = ArchiveFormat.Unknown;
                }
            }

            // The .lzma format has no signature: the end of central directory record of a zip archive is more reliable
            if (format is ArchiveFormat.Unknown && compression is CompressionFormat.None or CompressionFormat.Lzma)
            {
                stream.Position = position;
                var archive = IsExecutable(header.Span) ? await DetectSelfExtractingAsync(stream, async, cancellationToken).ConfigureAwait(false)
                    : await EndsWithZipArchiveAsync(stream, async, cancellationToken).ConfigureAwait(false) ? ArchiveFormat.Zip
                    : ArchiveFormat.Unknown;
                if (archive is not ArchiveFormat.Unknown)
                    return (archive, CompressionFormat.None);
            }

            return (format, compression);
        }
        finally
        {
            stream.Position = position;
        }
    }

    /// <summary>Detects the format of the outer layer from its first bytes: an archive, a compressed stream, or nothing known.</summary>
    public static (ArchiveFormat Format, CompressionFormat Compression) DetectOuter(ReadOnlySpan<byte> header)
    {
        // (an empty archive starts with its end of central directory record, the zip64 one when it was written with zip64)
        if (header.StartsWith("PK\u0003\u0004"u8) || header.StartsWith("PK\u0005\u0006"u8) || header.StartsWith("PK\u0006\u0006"u8) || header.StartsWith("PK\u0007\u0008"u8))
            return (ArchiveFormat.Zip, CompressionFormat.None);

        if (header.StartsWith((ReadOnlySpan<byte>)[0x37, 0x7A, 0xBC, 0xAF, 0x27, 0x1C]))
            return (ArchiveFormat.SevenZip, CompressionFormat.None);

        if (header.StartsWith("Rar!\u001A\u0007\u0000"u8) || header.StartsWith("Rar!\u001A\u0007\u0001\u0000"u8))
            return (ArchiveFormat.Rar, CompressionFormat.None);

        if (IsZpaqHeader(header))
            return (ArchiveFormat.Zpaq, CompressionFormat.None);

        if (header.StartsWith((ReadOnlySpan<byte>)[0x1F, 0x8B]))
            return (ArchiveFormat.Unknown, CompressionFormat.GZip);

        if (header.StartsWith((ReadOnlySpan<byte>)[0xFD, 0x37, 0x7A, 0x58, 0x5A, 0x00]))
            return (ArchiveFormat.Unknown, CompressionFormat.Xz);

        if (header.StartsWith((ReadOnlySpan<byte>)[0x28, 0xB5, 0x2F, 0xFD]))
            return (ArchiveFormat.Unknown, CompressionFormat.Zstandard);

        if (header.StartsWith((ReadOnlySpan<byte>)[0x1F, 0x9D]))
            return (ArchiveFormat.Unknown, CompressionFormat.UnixCompress);

        // The name of the first entry of a tar archive can start with the next signatures. Compressed data can contain the
        // magic of ustar, so only the checksum tells them from a tar header
        if (HasTarHeaderChecksum(header))
            return (ArchiveFormat.Tar, CompressionFormat.None);

        if (header.Length >= 4 && header.StartsWith("BZh"u8) && header[3] is >= (byte)'1' and <= (byte)'9')
            return (ArchiveFormat.Unknown, CompressionFormat.BZip2);

        if (header.StartsWith("LZIP"u8))
            return (ArchiveFormat.Unknown, CompressionFormat.LZip);

        if (IsZstandardSkippableFrame(header))
            return (ArchiveFormat.Unknown, CompressionFormat.Zstandard);

        if (IsTarHeader(header) || IsEmptyTarHeader(header))
            return (ArchiveFormat.Tar, CompressionFormat.None);

        if (IsLzmaAloneHeader(header))
            return (ArchiveFormat.Unknown, CompressionFormat.Lzma);

        return (ArchiveFormat.Unknown, CompressionFormat.None);
    }

    /// <summary>Gets whether the data start with a block of ZPAQ, with or without a locator tag: its level, then the type of its programs.</summary>
    private static bool IsZpaqHeader(ReadOnlySpan<byte> header)
    {
        if (header.StartsWith(ZpaqBlockReader.LocatorTag))
        {
            header = header[ZpaqBlockReader.LocatorTag.Length..];
        }

        return header.Length >= 5 && header.StartsWith(ZpaqBlockReader.BlockSignature) && header[3] is (1 or 2) && header[4] is 1;
    }

    /// <summary>Gets whether a block is a tar header: the ustar magic, or a valid checksum (V7 archives).</summary>
    public static bool IsTarHeader(ReadOnlySpan<byte> header)
    {
        if (header.Length < TarBlockSize)
            return false;

        return header[257..].StartsWith("ustar"u8) || HasTarHeaderChecksum(header);
    }

    private static bool HasTarHeaderChecksum(ReadOnlySpan<byte> header)
    {
        if (header.Length < TarBlockSize)
            return false;

        // The checksum is the sum of the bytes of the header, with the checksum field counted as spaces, written in octal
        var block = header[..TarBlockSize];
        var field = block.Slice(148, 8);
        long expected = 0;
        var digits = 0;
        foreach (var b in field)
        {
            if (b is >= (byte)'0' and <= (byte)'7')
            {
                expected = (expected * 8) + (b - '0');
                digits++;
            }
            else if (b is (byte)' ' or 0)
            {
                if (digits > 0)
                    break;
            }
            else
            {
                return false;
            }
        }

        if (digits is 0)
            return false;

        long sum = 0;
        for (var i = 0; i < TarBlockSize; i++)
        {
            sum += i is >= 148 and < 156 ? ' ' : block[i];
        }

        // An all-zero block (the end of an archive) has the sum of the spaces only
        return sum == expected && block[0] is not 0;
    }

    /// <summary>
    /// Gets whether the data start with a skippable frame of Zstandard. LZ4 has the same ones: the first frame that is not
    /// skippable tells the format, when it starts in the header.
    /// </summary>
    private static bool IsZstandardSkippableFrame(ReadOnlySpan<byte> header)
    {
        if (header.Length < sizeof(uint) || !ZstdDecoder.IsSkippableFrameMagic(BinaryPrimitives.ReadUInt32LittleEndian(header)))
            return false;

        while (header.Length >= sizeof(uint))
        {
            var magic = BinaryPrimitives.ReadUInt32LittleEndian(header);
            if (!ZstdDecoder.IsSkippableFrameMagic(magic))
                return magic is ZstdDecoder.FrameMagic;

            if (header.Length < ZstandardSkippableFrameHeaderLength)
                break;

            var length = BinaryPrimitives.ReadUInt32LittleEndian(header[sizeof(uint)..]);
            header = header[ZstandardSkippableFrameHeaderLength..];
            if (length > (uint)header.Length)
                break;

            header = header[(int)length..];
        }

        return true;
    }

    /// <summary>Gets whether the data start with the end of a tar archive, a block of zeros: the archive has no entry.</summary>
    public static bool IsEmptyTarHeader(ReadOnlySpan<byte> header) => header.Length >= TarBlockSize && !header[..TarBlockSize].ContainsAnyExcept((byte)0);

    /// <summary>Gets whether the rest of a stream, or its first <see cref="MaxEmptyTarCheckLength"/> bytes, are zeros.</summary>
    private static async ValueTask<bool> HasOnlyZerosAsync(Stream stream, bool async, CancellationToken cancellationToken)
    {
        var buffer = new byte[16 * 1024];
        for (var length = 0; length < MaxEmptyTarCheckLength;)
        {
            var read = async ? await stream.ReadAsync(buffer, cancellationToken).ConfigureAwait(false) : stream.Read(buffer);
            if (read is 0)
                break;

            if (buffer.AsSpan(0, read).ContainsAnyExcept((byte)0))
                return false;

            length += read;
        }

        return true;
    }

    /// <summary>The heuristic of xz for the headerless LZMA alone format: properties, a dictionary of 2^n or 2^n + 2^(n-1) bytes, a plausible size.</summary>
    private static bool IsLzmaAloneHeader(ReadOnlySpan<byte> header)
    {
        if (header.Length < 13 || header[0] >= 9 * 5 * 5)
            return false;

        var dictionarySize = BinaryPrimitives.ReadUInt32LittleEndian(header[1..]);
        if (dictionarySize != uint.MaxValue)
        {
            var d = dictionarySize - 1;
            d |= d >> 2;
            d |= d >> 3;
            d |= d >> 4;
            d |= d >> 8;
            d |= d >> 16;
            d++;
            if (d != dictionarySize)
                return false;
        }

        var size = BinaryPrimitives.ReadUInt64LittleEndian(header[5..]);
        return size == ulong.MaxValue || size < (1UL << 38);
    }

    public static Stream CreateDecompressionStream(CompressionFormat format, Stream stream, bool leaveOpen, long maxMemoryUsage)
    {
        return format switch
        {
            CompressionFormat.GZip => new GZipDecoderStream(stream, leaveOpen),
            CompressionFormat.BZip2 => new BZip2Stream(stream, CompressionMode.Decompress, leaveOpen),
            CompressionFormat.Xz => new XzStream(stream, leaveOpen, maxMemoryUsage),
            CompressionFormat.Lzma => new LzmaStream(stream, leaveOpen, maxMemoryUsage),
            CompressionFormat.LZip => new LZipStream(stream, leaveOpen, maxMemoryUsage),
            CompressionFormat.UnixCompress => new UnixCompressStream(stream, leaveOpen),
            CompressionFormat.Zstandard => ZstandardDecoderFactory.Create(stream, maxMemoryUsage, leaveOpen),
            _ => throw new ArgumentOutOfRangeException(nameof(format)),
        };
    }

    /// <summary>
    /// Gets whether the compressed data of a seekable stream, from its current position, contain a tar archive, and restores
    /// the position. Only the start of the data is decompressed.
    /// </summary>
    public static async ValueTask<bool> IsCompressedTarAsync(CompressionFormat compression, Stream seekableStream, long maxMemoryUsage, bool async, CancellationToken cancellationToken)
    {
        var position = seekableStream.Position;
        try
        {
            // The decoders do nothing asynchronous when they are disposed
            using var decompressed = CreateDecompressionStream(compression, seekableStream, leaveOpen: true, maxMemoryUsage);
            var block = new byte[TarBlockSize];
            var read = await decompressed.ReadUpToAsync(block, block.Length, async, cancellationToken).ConfigureAwait(false);
            return IsTarHeader(block.AsSpan(0, read)) || (IsEmptyTarHeader(block.AsSpan(0, read)) && await HasOnlyZerosAsync(decompressed, async, cancellationToken).ConfigureAwait(false));
        }
        catch (Exception ex) when (ex is InvalidDataException or NotSupportedException or EndOfStreamException)
        {
            return false;
        }
        finally
        {
            seekableStream.Position = position;
        }
    }

    /// <summary>Decompresses a tar archive to a stream, which is then at its start.</summary>
    /// <exception cref="InvalidDataException">The data are corrupted, they are not a tar archive, or the archive is longer than <paramref name="maxLength"/>.</exception>
    public static async ValueTask DecompressTarAsync(Stream decompressed, CompressionFormat compression, Stream destination, long maxLength, bool async, CancellationToken cancellationToken)
    {
        var buffer = new byte[81920];
        var read = await decompressed.ReadUpToAsync(buffer, TarBlockSize, async, cancellationToken).ConfigureAwait(false);
        var isEmpty = IsEmptyTarHeader(buffer.AsSpan(0, read));
        if (!isEmpty && !IsTarHeader(buffer.AsSpan(0, read)))
            throw CreateNotATarException(compression);

        long length = 0;
        while (read > 0)
        {
            length += read;
            if (length > maxLength)
                throw new InvalidDataException(string.Create(CultureInfo.InvariantCulture, $"The decompressed archive is larger than the maximum size of a temporary file ({maxLength} bytes)."));

            if (async)
            {
                await destination.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
                read = await decompressed.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
            }
            else
            {
                destination.Write(buffer, 0, read);
                read = decompressed.Read(buffer, 0, buffer.Length);
            }
        }

        destination.Position = 0;
        if (isEmpty)
        {
            if (!await HasOnlyZerosAsync(destination, async, cancellationToken).ConfigureAwait(false))
                throw CreateNotATarException(compression);

            destination.Position = 0;
        }
    }

    public static InvalidDataException CreateNotATarException(CompressionFormat compression)
    {
        return new($"The data are a {compression} stream that does not contain a tar archive. Decompress it with a stream, such as XzStream or BZip2Stream.");
    }

    /// <summary>Gets whether data are the start of an executable that can precede an archive: a Windows, a Linux or a macOS one.</summary>
    private static bool IsExecutable(ReadOnlySpan<byte> header)
    {
        return header.StartsWith("MZ"u8)
            || header.StartsWith("\u007FELF"u8)
            || header.StartsWith((ReadOnlySpan<byte>)[0xCF, 0xFA, 0xED, 0xFE])
            || header.StartsWith((ReadOnlySpan<byte>)[0xCA, 0xFE, 0xBA, 0xBE]);
    }

    /// <summary>
    /// Searches a seekable stream for an archive behind an executable stub (self-extracting archives): the RAR signature in
    /// the first MiB, the end of central directory of zip, or the start of a 7z archive. An archive can contain other
    /// archives, so the first one is returned.
    /// </summary>
    private static async ValueTask<ArchiveFormat> DetectSelfExtractingAsync(Stream stream, bool async, CancellationToken cancellationToken)
    {
        var position = stream.Position;
        try
        {
            var buffer = new byte[(int)Math.Min(1024 * 1024, stream.Length - position)];
            var read = await stream.ReadUpToAsync(buffer, buffer.Length, async, cancellationToken).ConfigureAwait(false);
            var rarOffset = buffer.AsSpan(0, read).IndexOf("Rar!\u001A\u0007"u8);
            stream.Position = position;
            if (rarOffset < 0 && await EndsWithZipArchiveAsync(stream, async, cancellationToken).ConfigureAwait(false))
                return ArchiveFormat.Zip;

            var sevenZipPosition = await SevenZipSignatureScanner.FindAsync(stream, position, async, cancellationToken).ConfigureAwait(false);
            if (sevenZipPosition >= 0 && (rarOffset < 0 || sevenZipPosition < position + rarOffset))
                return ArchiveFormat.SevenZip;

            return rarOffset >= 0 ? ArchiveFormat.Rar : ArchiveFormat.Unknown;
        }
        finally
        {
            stream.Position = position;
        }
    }

    /// <summary>Gets whether the data of a seekable stream, from its current position, end with the end of central directory record of zip.</summary>
    private static async ValueTask<bool> EndsWithZipArchiveAsync(Stream stream, bool async, CancellationToken cancellationToken)
    {
        var length = stream.Length - stream.Position;
        if (length < 22)
            return false;

        var tail = new byte[(int)Math.Min(65535 + 22, length)];
        stream.Position = stream.Length - tail.Length;
        await stream.ReadExactlyOrThrowAsync(tail, async, cancellationToken).ConfigureAwait(false);
        return HasEndOfCentralDirectory(tail);
    }

    /// <summary>Gets whether the end of a file is the end of central directory record of zip: its comment ends the file.</summary>
    private static bool HasEndOfCentralDirectory(ReadOnlySpan<byte> tail)
    {
        for (var i = tail.Length - 22; i >= 0; i--)
        {
            if (tail[i..].StartsWith("PK\u0005\u0006"u8) && BinaryPrimitives.ReadUInt16LittleEndian(tail[(i + 20)..]) == tail.Length - i - 22)
                return true;
        }

        return false;
    }
}
