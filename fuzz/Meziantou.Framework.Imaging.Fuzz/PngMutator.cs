using System.Buffers.Binary;
using System.Diagnostics.CodeAnalysis;
using System.IO.Compression;
using System.Text;

namespace Meziantou.Framework.Imaging.Fuzz;

/// <summary>
/// Mutates a PNG file (<c>imaging-png</c>) so that the mutations reach the parsers of the chunks instead of stopping at their
/// checksums: half of the time the decompressed payload of a zlib chunk (the image data, merged from its IDAT chunks, an fdAT
/// frame, iCCP, zTXt or a compressed iTXt) is mutated and compressed again, so that the unfiltering, Adam7, the palettes and the
/// metadata are reached with well-formed deflate data; otherwise bytes are mutated and the CRCs of the chunks are recomputed.
/// </summary>
[SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "The mutations of a fuzzer need no secure randomness.")]
public sealed class PngMutator : IFuzzMutator
{
    public int Mutate(Span<byte> data, int size, int maxSize, Random random)
    {
        var input = data[..size].ToArray();
        if (!input.AsSpan().StartsWith((ReadOnlySpan<byte>)[0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]))
            return size;

        if (random.Next(2) == 0 && MutatePayload(input, random) is { } payloadMutation)
            return MutationHelpers.Write(payloadMutation, data, size, maxSize);

        var count = 1 + random.Next(3);
        for (var i = 0; i < count; i++)
        {
            MutationHelpers.MutateBytes(random, input, 8, input.Length - 8, nearStart: false);
        }

        FixCrcs(input);
        input.CopyTo(data);
        return size;
    }

    /// <summary>Recomputes the CRC of every complete chunk (the lengths are trusted as they are).</summary>
    private static void FixCrcs(byte[] data)
    {
        var offset = 8;
        while (offset + 12 <= data.Length)
        {
            var length = BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(offset));
            if (length > (uint)(data.Length - offset - 12))
                return;

            var crcOffset = offset + 8 + (int)length;
            BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(crcOffset), Crc32(data.AsSpan(offset + 4, 4 + (int)length)));
            offset = crcOffset + 4;
        }
    }

    /// <summary>Decompresses the zlib payload of one chunk, mutates it, compresses it again and rebuilds the chunks with valid CRCs.</summary>
    private static byte[]? MutatePayload(byte[] input, Random random)
    {
        var chunks = new List<(string Type, byte[] Data)>();
        var offset = 8;
        while (offset + 12 <= input.Length)
        {
            var length = BinaryPrimitives.ReadUInt32BigEndian(input.AsSpan(offset));
            if (length > (uint)(input.Length - offset - 12))
                return null;

            var type = Encoding.ASCII.GetString(input, offset + 4, 4);

            // Consecutive IDAT chunks are merged, so that the image data are one zlib stream
            if (type == "IDAT" && chunks.Count > 0 && chunks[^1].Type == "IDAT")
            {
                chunks[^1] = ("IDAT", [.. chunks[^1].Data, .. input.AsSpan(offset + 8, (int)length)]);
            }
            else
            {
                chunks.Add((type, input.AsSpan(offset + 8, (int)length).ToArray()));
            }

            offset += 12 + (int)length;
        }

        var candidates = Enumerable.Range(0, chunks.Count).Where(i => GetZlibOffset(chunks[i].Type, chunks[i].Data) >= 0).ToList();
        if (candidates.Count == 0)
            return null;

        var index = candidates[random.Next(candidates.Count)];
        var (chunkType, chunkData) = chunks[index];
        var zlibOffset = GetZlibOffset(chunkType, chunkData);
        byte[] inflated;
        try
        {
            using var compressedInput = new MemoryStream(chunkData, zlibOffset, chunkData.Length - zlibOffset);
            using var zlib = new ZLibStream(compressedInput, CompressionMode.Decompress);
            using var output = new MemoryStream();
            var buffer = new byte[16384];
            int read;
            while ((read = zlib.Read(buffer)) > 0)
            {
                output.Write(buffer, 0, read);

                // A payload that inflates beyond 1 MB is left to the byte mutations
                if (output.Length > 1 << 20)
                    return null;
            }

            inflated = output.ToArray();
        }
        catch (Exception exception) when (exception is InvalidDataException or IOException)
        {
            // Malformed data (InvalidDataException) or a preset dictionary (ZLibException, an IOException)
            return null;
        }

        if (inflated.Length == 0)
            return null;

        var count = 1 + random.Next(4);
        for (var i = 0; i < count; i++)
        {
            MutationHelpers.MutateBytes(random, inflated, 0, inflated.Length, nearStart: false);
        }

        using (var compressed = new MemoryStream())
        {
            compressed.Write(chunkData, 0, zlibOffset);
            using (var zlib = new ZLibStream(compressed, CompressionLevel.Fastest, leaveOpen: true))
            {
                zlib.Write(inflated);
            }

            chunks[index] = (chunkType, compressed.ToArray());
        }

        using var result = new MemoryStream();
        result.Write(input, 0, 8);
        var header = new byte[8];
        var crc = new byte[4];
        foreach (var (type, payload) in chunks)
        {
            BinaryPrimitives.WriteUInt32BigEndian(header, (uint)payload.Length);
            Encoding.ASCII.GetBytes(type, header.AsSpan(4));
            result.Write(header);
            result.Write(payload);
            BinaryPrimitives.WriteUInt32BigEndian(crc, Crc32([.. header.AsSpan(4), .. payload]));
            result.Write(crc);
        }

        return result.ToArray();
    }

    /// <summary>Bitwise CRC-32 (ISO 3309, as PNG uses it).</summary>
    private static uint Crc32(ReadOnlySpan<byte> data)
    {
        var crc = 0xFFFFFFFFu;
        foreach (var value in data)
        {
            crc ^= value;
            for (var bit = 0; bit < 8; bit++)
            {
                crc = (crc & 1) != 0 ? 0xEDB88320u ^ (crc >> 1) : crc >> 1;
            }
        }

        return ~crc;
    }

    /// <summary>Gets the offset of the zlib stream in the payload of a chunk, or -1 when the chunk has none.</summary>
    private static int GetZlibOffset(string type, byte[] data)
    {
        switch (type)
        {
            case "IDAT":
                return 0;
            case "fdAT":
                return data.Length > 4 ? 4 : -1;
            case "iCCP":
            case "zTXt":
            {
                var separator = Array.IndexOf(data, (byte)0);
                return separator >= 0 && separator + 2 < data.Length ? separator + 2 : -1;
            }

            case "iTXt":
            {
                // keyword \0 compression-flag method language \0 translated \0 text
                var keyword = Array.IndexOf(data, (byte)0);
                if (keyword < 0 || keyword + 3 >= data.Length || data[keyword + 1] != 1)
                    return -1;

                var language = Array.IndexOf(data, (byte)0, keyword + 3);
                var translated = language < 0 ? -1 : Array.IndexOf(data, (byte)0, language + 1);
                return translated >= 0 && translated + 1 < data.Length ? translated + 1 : -1;
            }

            default:
                return -1;
        }
    }
}
