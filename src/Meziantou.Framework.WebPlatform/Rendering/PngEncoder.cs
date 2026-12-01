using System.Buffers.Binary;
using System.IO.Compression;
using System.IO.Hashing;

namespace Meziantou.Framework.WebPlatform.Rendering;

/// <summary>
/// Encodes pixels as a PNG image (https://w3c.github.io/png/): the serialization of the bitmaps as <c>image/png</c>
/// (<c>toDataURL()</c>, <c>toBlob()</c>, <c>convertToBlob()</c>), which works without a rendering backend. The image is a
/// truecolor image with alpha, 8 or 16 bits per channel (or a truecolor image without alpha for the opaque bitmaps), whose rows are
/// filtered with the Paeth or the Sub filter and compressed with zlib. The pixels of a Display P3 bitmap are tagged with a
/// <c>cICP</c> chunk (https://w3c.github.io/png/#cICP-chunk), the pixels without tag are sRGB.
/// </summary>
internal static class PngEncoder
{
    private static ReadOnlySpan<byte> Signature => [0x89, (byte)'P', (byte)'N', (byte)'G', 0x0D, 0x0A, 0x1A, 0x0A];

    /// <summary>Encodes pixels (4 bytes per pixel in the order R, G, B, A, not premultiplied, row by row).</summary>
    /// <param name="width">The width in pixels (at least 1).</param>
    /// <param name="height">The height in pixels (at least 1).</param>
    /// <param name="rgba">The pixels.</param>
    /// <param name="hasAlpha">Whether the alpha channel is kept (an opaque bitmap is encoded without it).</param>
    /// <param name="bitDepth">8, or 16 for samples stored in big-endian order.</param>
    /// <param name="colorSpace">The color space of the pixels.</param>
    public static byte[] Encode(int width, int height, ReadOnlySpan<byte> rgba, bool hasAlpha = true, int bitDepth = 8, RenderingColorSpace colorSpace = RenderingColorSpace.Srgb)
    {
        // The primaries of SMPTE EG 432-1 (P3 with the D65 white point), the transfer function of sRGB (IEC 61966-2-1), RGB
        // samples, full range (Rec. ITU-T H.273)
        return Encode(width, height, rgba, hasAlpha, bitDepth, colorSpace == RenderingColorSpace.DisplayP3 ? [12, 13, 0, 1] : [], []);
    }

    /// <summary>
    /// Encodes the pixels of a high dynamic range image: PQ samples of 16 bits stored in big-endian order (R, G, B, A, not
    /// premultiplied, row by row), tagged with a <c>cICP</c> chunk, and with the light levels of the image in a <c>cLLI</c>
    /// chunk (https://w3c.github.io/png/#cLLI-chunk).
    /// </summary>
    public static byte[] EncodePq(int width, int height, ReadOnlySpan<byte> rgba, byte colorPrimaries, double maxContentLightLevel, double maxFrameAverageLightLevel)
    {
        // The light levels are in units of 0.0001 cd/m²
        Span<byte> lightLevels = stackalloc byte[8];
        BinaryPrimitives.WriteUInt32BigEndian(lightLevels, (uint)Math.Round(maxContentLightLevel * 10000, MidpointRounding.AwayFromZero));
        BinaryPrimitives.WriteUInt32BigEndian(lightLevels[4..], (uint)Math.Round(maxFrameAverageLightLevel * 10000, MidpointRounding.AwayFromZero));
        return Encode(width, height, rgba, hasAlpha: true, bitDepth: 16, [colorPrimaries, 16, 0, 1], lightLevels);
    }

    private static byte[] Encode(int width, int height, ReadOnlySpan<byte> rgba, bool hasAlpha, int bitDepth, ReadOnlySpan<byte> cicp, ReadOnlySpan<byte> lightLevels)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(width, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(height, 1);
        if (bitDepth is not (8 or 16))
            throw new ArgumentOutOfRangeException(nameof(bitDepth));

        var bytesPerSample = bitDepth / 8;
        var channels = hasAlpha ? 4 : 3;
        var bytesPerPixel = channels * bytesPerSample;
        var stride = width * bytesPerPixel;

        using var output = new MemoryStream();
        output.Write(Signature);

        // IHDR: width, height, bit depth 8, color type 6 (truecolor with alpha) or 2 (truecolor), deflate, adaptive filtering, no interlace
        Span<byte> header = stackalloc byte[13];
        BinaryPrimitives.WriteUInt32BigEndian(header, (uint)width);
        BinaryPrimitives.WriteUInt32BigEndian(header[4..], (uint)height);
        header[8] = (byte)bitDepth;
        header[9] = hasAlpha ? (byte)6 : (byte)2;
        header[10] = 0;
        header[11] = 0;
        header[12] = 0;
        WriteChunk(output, "IHDR"u8, header);

        // cICP and cLLI (before IDAT)
        if (!cicp.IsEmpty)
        {
            WriteChunk(output, "cICP"u8, cicp);
        }

        if (!lightLevels.IsEmpty)
        {
            WriteChunk(output, "cLLI"u8, lightLevels);
        }

        // IDAT: each row is preceded by its filter type (https://w3c.github.io/png/#9Filters)
        using (var compressed = new MemoryStream())
        {
            using (var zlib = new ZLibStream(compressed, CompressionLevel.Fastest, leaveOpen: true))
            {
                var previous = new byte[stride];
                var current = new byte[stride];
                var filtered = new byte[stride + 1];
                for (var y = 0; y < height; y++)
                {
                    var row = rgba.Slice(y * width * 4 * bytesPerSample, width * 4 * bytesPerSample);
                    if (hasAlpha)
                    {
                        row.CopyTo(current);
                    }
                    else
                    {
                        for (var x = 0; x < width; x++)
                        {
                            row.Slice(x * 4 * bytesPerSample, 3 * bytesPerSample).CopyTo(current.AsSpan(x * 3 * bytesPerSample));
                        }
                    }

                    // The Paeth filter (4), or the Sub filter (1) for the first row
                    filtered[0] = y == 0 ? (byte)1 : (byte)4;
                    for (var i = 0; i < stride; i++)
                    {
                        var left = i >= bytesPerPixel ? current[i - bytesPerPixel] : 0;
                        if (y == 0)
                        {
                            filtered[i + 1] = (byte)(current[i] - left);
                        }
                        else
                        {
                            var up = previous[i];
                            var upperLeft = i >= bytesPerPixel ? previous[i - bytesPerPixel] : 0;
                            filtered[i + 1] = (byte)(current[i] - Paeth(left, up, upperLeft));
                        }
                    }

                    zlib.Write(filtered);
                    (previous, current) = (current, previous);
                }
            }

            WriteChunk(output, "IDAT"u8, compressed.GetBuffer().AsSpan(0, (int)compressed.Length));
        }

        WriteChunk(output, "IEND"u8, []);
        return output.ToArray();
    }

    /// <summary>The Paeth predictor (https://w3c.github.io/png/#9Filter-type-4-Paeth).</summary>
    private static int Paeth(int a, int b, int c)
    {
        var p = a + b - c;
        var pa = Math.Abs(p - a);
        var pb = Math.Abs(p - b);
        var pc = Math.Abs(p - c);
        if (pa <= pb && pa <= pc)
            return a;

        return pb <= pc ? b : c;
    }

    private static void WriteChunk(Stream output, ReadOnlySpan<byte> type, ReadOnlySpan<byte> data)
    {
        Span<byte> buffer = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(buffer, (uint)data.Length);
        output.Write(buffer);
        output.Write(type);
        output.Write(data);
        var crc = new Crc32();
        crc.Append(type);
        crc.Append(data);
        BinaryPrimitives.WriteUInt32BigEndian(buffer, crc.GetCurrentHashAsUInt32());
        output.Write(buffer);
    }
}
