#if NET11_0_OR_GREATER
using System.IO.Compression;
using System.Text;
using Meziantou.Framework.Compression.Internals;

namespace Meziantou.Framework.Compression.Tests;

/// <summary>
/// The managed Zstandard decoder (used before .NET 11 and on the browser, and shared with Imaging, GeoParquet and
/// WebPlatform) against libzstd (<see cref="ZstandardStream"/>), on the frames that <see cref="ZstandardStream"/> writes.
/// </summary>
public sealed class ZstdDecoderTests
{
    public static TheoryData<string, int> Inputs
    {
        get
        {
            var data = new TheoryData<string, int>();
            foreach (var kind in new[] { "Empty", "Small", "Random", "Text", "Image", "Runs" })
            {
                foreach (var level in new[] { 1, 3, 19 })
                {
                    data.Add(kind, level);
                }
            }

            return data;
        }
    }

    [Theory]
    [MemberData(nameof(Inputs))]
    public void Decompress_ReturnsTheDataOfZstandardStream(string kind, int level)
    {
        var data = CreateData(kind);
        var compressed = Compress(data, level);
        Assert.Equal(data, DecompressWithZstandardStream(compressed));

        var decoder = new ZstdDecoder();
        var output = new byte[data.Length];
        decoder.Decompress(compressed, output);
        Assert.Equal(data, output);
        Assert.Equal(data, decoder.DecompressWithRawDictionary(compressed, [], data.Length));

        // Two frames, then a skippable frame
        byte[] frames = [.. compressed, .. compressed, 0x50, 0x2A, 0x4D, 0x18, 2, 0, 0, 0, 0xAB, 0xCD];
        output = new byte[2 * data.Length];
        decoder.Decompress(frames, output);
        Assert.Equal([.. data, .. data], output);
    }

    [Theory]
    [MemberData(nameof(Inputs))]
    public void Decompress_TruncatedData_ThrowsLikeZstandardStream(string kind, int level)
    {
        var data = CreateData(kind);
        var compressed = Compress(data, level);
        var decoder = new ZstdDecoder();
        var step = Math.Max(1, compressed.Length / 100);
        for (var length = 1; length < compressed.Length; length += step)
        {
            var truncated = compressed[..length];
            Assert.Null(TryDecompressWithZstandardStream(truncated));
            Assert.Throws<InvalidDataException>(() => decoder.Decompress(truncated, new byte[data.Length]));
            Assert.Throws<InvalidDataException>(() => decoder.DecompressWithRawDictionary(truncated, [], data.Length));
        }

        // The decoder is still usable after the errors
        var output = new byte[data.Length];
        decoder.Decompress(compressed, output);
        Assert.Equal(data, output);
    }

    [Theory]
    [MemberData(nameof(Inputs))]
    public void Decompress_CorruptedData_ThrowsInvalidDataExceptionOrReturnsTheDataOfZstandardStream(string kind, int level)
    {
        var data = CreateData(kind);
        var compressed = Compress(data, level);
        var decoder = new ZstdDecoder();
        var random = new BZip2StreamTests.PseudoRandom(level);
        for (var i = 0; i < 200; i++)
        {
            var corrupted = compressed.ToArray();
            var count = 1 + random.Next(3);
            for (var j = 0; j < count; j++)
            {
                var position = random.Next(corrupted.Length);
                corrupted[position] = random.Next(2) is 0 ? (byte)(corrupted[position] ^ (1 << random.Next(8))) : (byte)random.Next(256);
            }

            // Only an InvalidDataException may escape the decoder. libzstd rejects some data the decoder accepts (a window
            // larger than its limit) and accepts some data the decoder rejects (bits left after Huffman-coded literals), but
            // when both accept the data, they decode the same bytes.
            byte[]? output;
            try
            {
                output = decoder.DecompressWithRawDictionary(corrupted, [], 4 * data.Length);
            }
            catch (InvalidDataException)
            {
                output = null;
            }

            if (output is null)
                continue;

            var exact = new byte[output.Length];
            decoder.Decompress(corrupted, exact);
            Assert.Equal(output, exact);
            if (TryDecompressWithZstandardStream(corrupted) is { } expected)
            {
                Assert.Equal(expected, output);
            }
        }
    }

    private static byte[] Compress(byte[] data, int level)
    {
        using var output = new MemoryStream();
        using (var zstd = new ZstandardStream(output, new ZstandardCompressionOptions { Quality = level }, leaveOpen: true))
        {
            zstd.Write(data);
        }

        return output.ToArray();
    }

    private static byte[] DecompressWithZstandardStream(byte[] compressed)
    {
        using var zstd = new ZstandardStream(new MemoryStream(compressed), CompressionMode.Decompress);
        using var output = new MemoryStream();
        zstd.CopyTo(output);
        return output.ToArray();
    }

    private static byte[]? TryDecompressWithZstandardStream(byte[] compressed)
    {
        try
        {
            return DecompressWithZstandardStream(compressed);
        }
        catch (InvalidDataException)
        {
            return null;
        }
        catch (IOException)
        {
            // A window larger than the limit of libzstd
            return null;
        }
    }

    private static byte[] CreateData(string kind)
    {
        const int Length = 300_000;
        var random = new BZip2StreamTests.PseudoRandom(kind.Length);
        switch (kind)
        {
            case "Empty":
                return [];

            case "Small":
                return "Zstandard: a small frame, a small frame."u8.ToArray();

            case "Random":
            {
                var data = new byte[65_536];
                random.NextBytes(data);
                return data;
            }

            case "Text":
            {
                string[] words = ["frame", "block", "literals", "sequences", "offset", "match", "length", "Huffman", "FSE", "state", "window", "the", "a", "of"];
                var builder = new StringBuilder(Length + 20);
                while (builder.Length < Length)
                {
                    builder.Append(words[random.Next(words.Length)]).Append(random.Next(8) is 0 ? '\n' : ' ');
                }

                return Encoding.ASCII.GetBytes(builder.ToString(0, Length));
            }

            case "Image":
            {
                // RGBA rows of 256 pixels: gradients with a little noise
                var data = new byte[Length];
                for (var i = 0; i + 4 <= data.Length; i += 4)
                {
                    var x = (i / 4) % 256;
                    var y = i / 4 / 256;
                    data[i] = (byte)(x + random.Next(3));
                    data[i + 1] = (byte)(y + random.Next(3));
                    data[i + 2] = (byte)((x + y) / 2);
                    data[i + 3] = 255;
                }

                return data;
            }

            default:
            {
                // Runs of short patterns (period 1 to 8): matches that overlap the bytes they produce
                var data = new byte[Length];
                var position = 0;
                while (position < data.Length)
                {
                    var length = Math.Min(data.Length - position, 1 + random.Next(300));
                    var period = 1 + random.Next(8);
                    for (var i = 0; i < length; i++)
                    {
                        data[position + i] = (byte)(((i % period) * 17) + period);
                    }

                    position += length;
                }

                return data;
            }
        }
    }
}
#endif
