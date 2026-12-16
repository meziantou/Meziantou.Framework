#if NET11_0_OR_GREATER
using System.Buffers;
using System.IO.Compression;
using System.Text;
using Meziantou.Framework.Compression.Internals;

namespace Meziantou.Framework.Compression.Tests;

/// <summary>
/// The managed Zstandard decoder (used before .NET 11 and on the browser, and shared with Imaging, GeoParquet and
/// WebPlatform) against libzstd (<see cref="ZstandardStream"/>), on the frames that <see cref="ZstandardStream"/> writes,
/// and on the frames that <see cref="ZstandardEncoder"/> writes with a raw content dictionary (a prefix).
/// </summary>
public sealed class ZstdDecoderTests
{
    private const int GuardLength = 64;
    private const byte GuardValue = 0xA5;

    public static TheoryData<string, int> Inputs
    {
        get
        {
            var data = new TheoryData<string, int>();
            foreach (var kind in new[] { "Empty", "Small", "Random", "Text", "Image", "Runs", "Patterns" })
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

            // Even when it rejects the data, the decoder writes only into its destination
            var buffer = CreateGuardedBuffer(data.Length);
            try
            {
                decoder.Decompress(corrupted, buffer.AsSpan(GuardLength, data.Length));
            }
            catch (InvalidDataException)
            {
                // The bytes around the destination are checked below
            }

            AssertGuardsAreUnchanged(buffer);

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

    [Theory]
    [MemberData(nameof(Inputs))]
    public void Decompress_IntoPartOfABuffer_WritesOnlyTheDestination(string kind, int level)
    {
        // The sequences are copied by vectors that write after the bytes they copy while the destination has room for
        // them: the bytes around the destination keep their values, for the whole data and for 40 lengths that move the
        // last sequences of the frame across that limit
        var data = CreateData(kind);
        var decoder = new ZstdDecoder();
        List<int> lengths = [data.Length];
        for (var length = 4096 - 40; length < Math.Min(data.Length, 4096); length++)
        {
            lengths.Add(length);
        }

        foreach (var length in lengths)
        {
            var content = data[..length];
            var compressed = Compress(content, level);
            var buffer = CreateGuardedBuffer(length);
            decoder.Decompress(compressed, buffer.AsSpan(GuardLength, length));
            Assert.Equal(content, buffer[GuardLength..^GuardLength]);
            AssertGuardsAreUnchanged(buffer);
        }

        // A destination shorter than the data: the sequences stop at its end
        if (data.Length > 0)
        {
            var compressed = Compress(data, level);
            foreach (var length in new[] { data.Length - 1, data.Length / 2 })
            {
                var buffer = CreateGuardedBuffer(length);
                Assert.Throws<InvalidDataException>(() => decoder.Decompress(compressed, buffer.AsSpan(GuardLength, length)));
                AssertGuardsAreUnchanged(buffer);
            }
        }
    }

    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    [InlineData(19)]
    public void Decompress_LiteralsOfEveryLength_ReturnsTheDataOfZstandardStream(int level)
    {
        // Letters of skewed frequencies are Huffman-coded literals: in one stream below 256 literals, and in four streams
        // above, whose ends come after every number of literals that the steps of five literals leave
        var random = new BZip2StreamTests.PseudoRandom(level);
        var letters = new byte[1100];
        for (var i = 0; i < letters.Length; i++)
        {
            letters[i] = (byte)('a' + Math.Min(random.Next(26), random.Next(26)));
        }

        var decoder = new ZstdDecoder();
        for (var length = 1; length <= letters.Length; length++)
        {
            var data = letters[..length];
            var compressed = Compress(data, level);
            Assert.Equal(data, DecompressWithZstandardStream(compressed));

            var output = new byte[length];
            decoder.Decompress(compressed, output);
            Assert.Equal(data, output);
        }
    }

    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    [InlineData(19)]
    public void DecompressWithRawDictionary_ReturnsTheDataOfZstandardDecoderWithThePrefix(int level)
    {
        // The dictionary ends with a pattern of 7 bytes, which the data continue (a match that starts in the dictionary
        // and ends in the content), then the data mix copies of parts of the dictionary, new text and patterns
        var text = CreateData("Text");
        var dictionary = new byte[20_100];
        text.AsSpan(0, 20_000).CopyTo(dictionary);
        for (var i = 20_000; i < dictionary.Length; i++)
        {
            dictionary[i] = (byte)('0' + (i % 7));
        }

        var random = new BZip2StreamTests.PseudoRandom(level);
        var data = new List<byte>();
        for (var i = dictionary.Length; i < dictionary.Length + 200; i++)
        {
            data.Add((byte)('0' + (i % 7)));
        }

        var textPosition = 20_000;
        for (var i = 0; i < 300; i++)
        {
            var length = 10 + random.Next(300);
            switch (random.Next(3))
            {
                case 0:
                    data.AddRange(dictionary.AsSpan(random.Next(dictionary.Length - length), length));
                    break;

                case 1:
                    data.AddRange(text.AsSpan(textPosition, length));
                    textPosition += length;
                    break;

                default:
                    var period = 1 + random.Next(40);
                    for (var j = 0; j < length; j++)
                    {
                        data.Add(j < period ? (byte)random.Next(256) : data[^period]);
                    }

                    break;
            }
        }

        var content = data.ToArray();
        var compressed = CompressWithPrefix(content, dictionary, level);
        Assert.Equal(content, DecompressWithPrefix(compressed, dictionary, content.Length));

        var decoder = new ZstdDecoder();
        Assert.Equal(content, decoder.DecompressWithRawDictionary(compressed, dictionary, content.Length));

        // The content of the dictionary precedes the content of each frame
        Assert.Equal([.. content, .. content], decoder.DecompressWithRawDictionary([.. compressed, .. compressed], dictionary, 2 * content.Length));

        // The frames reference the dictionary
        Assert.Throws<InvalidDataException>(() => decoder.DecompressWithRawDictionary(compressed, [], content.Length));
    }

    [Fact]
    public void DecompressWithRawDictionary_UsesOneBufferForAllTheFrames()
    {
        // 10,000 frames of no content: magic number, single segment with a content size of 0, last raw block of 0 bytes
        byte[] emptyFrame = [0x28, 0xB5, 0x2F, 0xFD, 0x20, 0x00, 0x01, 0x00, 0x00];
        var source = new byte[emptyFrame.Length * 10_000];
        for (var i = 0; i < source.Length; i += emptyFrame.Length)
        {
            emptyFrame.CopyTo(source, i);
        }

        byte[] dictionary = [1, 2, 3, 4];
        var decoder = new ZstdDecoder();
        var allocated = GC.GetAllocatedBytesForCurrentThread();
        Assert.Empty(decoder.DecompressWithRawDictionary(source, dictionary, 16 * 1024 * 1024));
        allocated = GC.GetAllocatedBytesForCurrentThread() - allocated;

        Assert.True(allocated < 4 * 1024 * 1024, $"{allocated} bytes allocated");

        // A frame whose content does not fit in the first buffer makes it grow, and the next frames reuse it
        var content = new byte[1024 * 1024];
        for (var i = 0; i < content.Length; i++)
        {
            content[i] = (byte)(i % 251);
        }

        var compressed = CompressWithPrefix(content, dictionary, 1);
        Assert.Equal([.. content, .. content, .. content], decoder.DecompressWithRawDictionary([.. compressed, .. emptyFrame, .. compressed, .. compressed], dictionary, 3 * content.Length));
    }

    private static byte[] CreateGuardedBuffer(int length)
    {
        var buffer = new byte[length + (2 * GuardLength)];
        buffer.AsSpan().Fill(GuardValue);
        return buffer;
    }

    private static void AssertGuardsAreUnchanged(byte[] buffer)
    {
        var guard = new byte[GuardLength];
        guard.AsSpan().Fill(GuardValue);
        Assert.Equal(guard, buffer[..GuardLength]);
        Assert.Equal(guard, buffer[^GuardLength..]);
    }

    private static byte[] CompressWithPrefix(byte[] data, byte[] prefix, int level)
    {
        using var encoder = new ZstandardEncoder(level);
        encoder.SetPrefix(prefix);
        var destination = new byte[(int)ZstandardEncoder.GetMaxCompressedLength(data.Length)];
        Assert.Equal(OperationStatus.Done, encoder.Compress(data, destination, out var consumed, out var written, isFinalBlock: true));
        Assert.Equal(data.Length, consumed);
        return destination[..written];
    }

    private static byte[] DecompressWithPrefix(byte[] compressed, byte[] prefix, int length)
    {
        using var decoder = new ZstandardDecoder();
        decoder.SetPrefix(prefix);
        var output = new byte[length + 1];
        Assert.Equal(OperationStatus.Done, decoder.Decompress(compressed, output, out var consumed, out var written));
        Assert.Equal(compressed.Length, consumed);
        return output[..written];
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

            case "Patterns":
            {
                // Runs of random patterns of 1 to 40 bytes: matches whose offset is the period, below 16 (copied as a
                // repeated pattern), from 16 to 31 (copied by vectors that overlap the match) and above
                var data = new byte[Length];
                var position = 0;
                while (position < data.Length)
                {
                    var period = 1 + random.Next(40);
                    var length = Math.Min(data.Length - position, period + random.Next(700));
                    for (var i = 0; i < length; i++)
                    {
                        data[position + i] = i < period ? (byte)random.Next(256) : data[position + i - period];
                    }

                    position += length;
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
