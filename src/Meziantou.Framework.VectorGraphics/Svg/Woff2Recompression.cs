using System.Buffers.Binary;
using System.IO.Compression;
using System.Runtime.Versioning;

namespace Meziantou.Framework.VectorGraphics;

/// <summary>
/// Compresses with Brotli the tables of a WOFF2 file whose Brotli stream is stored uncompressed, such as the fonts the
/// libraries bundle (<c>tools/Meziantou.Framework.Fonts.UncompressedWoff2</c>), so that the SVG renderer does not embed
/// them uncompressed.
/// </summary>
internal static class Woff2Recompression
{
    private const int HeaderLength = 48;

    // The tables of a font are a few megabytes at most: a larger expanded size is not worth compressing again
    private const int MaxTablesLength = 64 * 1024 * 1024;

    /// <summary>Returns the file with its tables compressed, or <see langword="null"/> when the file is not a WOFF2 file whose stream is stored uncompressed, or when compressing it does not make it smaller.</summary>
    /// <remarks>
    /// The table directory is kept as it is, so the file holds the same font. The files with a collection directory,
    /// metadata or private data are left as they are.
    /// </remarks>
    [UnsupportedOSPlatform("browser")]
    public static byte[]? TryCompress(ReadOnlySpan<byte> file)
    {
        if (file.Length < HeaderLength || BinaryPrimitives.ReadUInt32BigEndian(file) != 0x774F4632 || BinaryPrimitives.ReadUInt32BigEndian(file[4..]) == 0x74746366)
            return null;

        if (BinaryPrimitives.ReadUInt32BigEndian(file[28..]) != 0 || BinaryPrimitives.ReadUInt32BigEndian(file[40..]) != 0)
            return null;

        // Section 4.1: the entries of the table directory have a variable length; the expanded stream is the tables,
        // each of its transformed length when it is transformed, else of its original length
        var tableCount = BinaryPrimitives.ReadUInt16BigEndian(file[12..]);
        var compressedLength = BinaryPrimitives.ReadUInt32BigEndian(file[20..]);
        var cursor = HeaderLength;
        long tablesLength = 0;
        for (var i = 0; i < tableCount; i++)
        {
            if (cursor >= file.Length)
                return null;

            var flags = file[cursor++];
            var tag = flags & 0x3F;
            if (tag == 63)
            {
                cursor += 4;
            }

            if (!TryReadBase128(file, ref cursor, out var length))
                return null;

            var version = flags >> 6;
            if (tag is 10 or 11 ? version == 0 : version != 0)
            {
                if (!TryReadBase128(file, ref cursor, out length))
                    return null;
            }

            tablesLength += length;
        }

        // A stored stream is a little longer than its data; a compressed one is shorter
        if (tablesLength is 0 or > MaxTablesLength || compressedLength < tablesLength || cursor > file.Length || compressedLength > (uint)(file.Length - cursor))
            return null;

        var compressed = file.Slice(cursor, (int)compressedLength);
        var tables = new byte[tablesLength];
        if (!BrotliDecoder.TryDecompress(compressed, tables, out var written) || written != tables.Length)
            return null;

        // The quality and the window of the reference encoder of WOFF2 (woff2_compress)
        var output = new byte[BrotliEncoder.GetMaxCompressedLength(tables.Length)];
        if (!BrotliEncoder.TryCompress(tables, output, out var outputLength, quality: 11, window: 22) || outputLength >= compressed.Length)
            return null;

        // The stream starts at a 4-byte boundary (the directory is copied as it is) and the file ends at one
        var result = new byte[(cursor + outputLength + 3) & ~3];
        file[..cursor].CopyTo(result);
        output.AsSpan(0, outputLength).CopyTo(result.AsSpan(cursor));
        BinaryPrimitives.WriteUInt32BigEndian(result.AsSpan(8), (uint)result.Length);
        BinaryPrimitives.WriteUInt32BigEndian(result.AsSpan(20), (uint)outputLength);
        return result;
    }

    // Section 4.1: UIntBase128, at most 5 bytes, without leading zeros, and less than 2^32
    private static bool TryReadBase128(ReadOnlySpan<byte> data, ref int cursor, out uint value)
    {
        value = 0;
        for (var i = 0; i < 5; i++)
        {
            if (cursor >= data.Length)
                return false;

            var current = data[cursor++];
            if ((i == 0 && current == 0x80) || (value & 0xFE000000) != 0)
                return false;

            value = (value << 7) | (uint)(current & 0x7F);
            if ((current & 0x80) == 0)
                return true;
        }

        return false;
    }
}
