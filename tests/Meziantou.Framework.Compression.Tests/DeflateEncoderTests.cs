using System.IO.Compression;
using System.Text;
using Meziantou.Framework.Compression.Internals.Deflate;
using Meziantou.Framework.Compression.Internals.Deflate64;

namespace Meziantou.Framework.Compression.Tests;

public sealed class DeflateEncoderTests
{
    private const int SegmentLength = 1 << 18;

    private static byte[] Encode(ReadOnlySpan<byte> data, DeflateEncoderSettings settings, int writeSize = int.MaxValue, bool deflate64 = false)
    {
        using var output = new MemoryStream();
        using (var encoder = new DeflateEncoderStream(output, settings, leaveOpen: true, deflate64))
        {
            while (!data.IsEmpty)
            {
                var length = Math.Min(writeSize, data.Length);
                encoder.Write(data[..length]);
                data = data[length..];
            }
        }

        return output.ToArray();
    }

    private static byte[] ReadToEnd(Stream stream)
    {
        using var output = new MemoryStream();
        stream.CopyTo(output);
        return output.ToArray();
    }

    /// <summary>Encodes the data, and decodes them with <see cref="DeflateStream"/> and with the decoder of the library, which must read all the encoded data.</summary>
    private static byte[] AssertRoundTrip(byte[] data, DeflateEncoderSettings settings, int writeSize = int.MaxValue, bool deflate64 = false)
    {
        var encoded = Encode(data, settings, writeSize, deflate64);
        if (!deflate64)
        {
            using var decoder = new DeflateStream(new MemoryStream(encoded), CompressionMode.Decompress);
            Assert.True(data.AsSpan().SequenceEqual(ReadToEnd(decoder)));
        }

        using (var decoder = new Deflate64DecoderStream(new MemoryStream(encoded), deflate64, leaveOpen: false))
        {
            Assert.True(data.AsSpan().SequenceEqual(ReadToEnd(decoder)));
            Assert.True(decoder.IsCompleted);
            Assert.True(decoder.GetUnconsumedInput().IsEmpty);
        }

        return encoded;
    }

    private static byte[] CreateText(int length)
    {
        var builder = new StringBuilder();
        var random = new BZip2StreamTests.PseudoRandom(12);
        string[] words = ["deflate", "window", "huffman", "literal", "length", "distance", "block", "stored", "fixed", "dynamic"];
        while (builder.Length < length)
        {
            builder.Append(words[random.Next(words.Length)]);
            builder.Append(random.Next(10) is 0 ? (char)('0' + random.Next(10)) : ' ');
        }

        return Encoding.ASCII.GetBytes(builder.ToString(0, length));
    }

    /// <summary>Creates data as the filtered rows of a noisy photograph: small differences around zero.</summary>
    private static byte[] CreateNoise(int length)
    {
        var data = new byte[length];
        var random = new BZip2StreamTests.PseudoRandom(7);
        for (var i = 0; i < data.Length; i++)
        {
            data[i] = (byte)(random.Next(12) + random.Next(12) + random.Next(12) - 17);
        }

        return data;
    }

    private static byte[] CreateRandomData(int length)
    {
        var data = new byte[length];
        new BZip2StreamTests.PseudoRandom(length).NextBytes(data);
        return data;
    }

    [Theory]
    [InlineData(5)]
    [InlineData(7)]
    [InlineData(9)]
    public void RoundTrip_Lengths(int level)
    {
        var settings = DeflateEncoderSettings.FromSevenZipLevel(level);
        var text = CreateText(400);
        var random = CreateRandomData(400);
        for (var length = 0; length <= 400; length = length < 20 ? length + 1 : length + 37)
        {
            AssertRoundTrip(text[..length], settings);
            AssertRoundTrip(random[..length], settings);
            AssertRoundTrip(new byte[length], settings);
        }
    }

    [Theory]
    [InlineData(5)]
    [InlineData(7)]
    [InlineData(9)]
    public void RoundTrip_SegmentBoundaries(int level)
    {
        // The end of the data around the end of a segment, of the bytes buffered after it, and of the window
        var settings = DeflateEncoderSettings.FromSevenZipLevel(level);
        foreach (var length in new[] { 32767, 32768, 32769, 65536, SegmentLength - 1, SegmentLength, SegmentLength + 1, SegmentLength + 258, SegmentLength + 259, (2 * SegmentLength) + 3 })
        {
            AssertRoundTrip(CreateText(length), settings);
            AssertRoundTrip(new byte[length], settings);
        }
    }

    [Theory]
    [InlineData(5)]
    [InlineData(7)]
    [InlineData(9)]
    public void RoundTrip_MixedContent(int level)
    {
        // The buffer moves several times, with data that is stored, compressed and repeated
        using var data = new MemoryStream();
        for (var i = 0; i < 6; i++)
        {
            data.Write(CreateText(150_000 + i));
            data.Write(CreateRandomData(70_000 + i));
            data.Write(new byte[40_000 + i]);
            data.Write(CreateRandomData(20_000));
            data.Write(CreateRandomData(20_000));
        }

        AssertRoundTrip(data.ToArray(), DeflateEncoderSettings.FromSevenZipLevel(level));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(5)]
    [InlineData(7)]
    [InlineData(9)]
    public void Deflate64_RoundTrip(int level)
    {
        var settings = DeflateEncoderSettings.FromSevenZipLevel(level);
        for (var length = 0; length <= 600; length = length < 20 ? length + 1 : length + 37)
        {
            AssertRoundTrip(CreateText(length), settings, deflate64: true);
            AssertRoundTrip(new byte[length], settings, deflate64: true);
        }

        foreach (var length in new[] { 65535, 65536, 65537, SegmentLength - 1, SegmentLength, SegmentLength + 1, SegmentLength + 259 })
        {
            AssertRoundTrip(CreateText(length), settings, deflate64: true);
            AssertRoundTrip(new byte[length], settings, deflate64: true);
        }

        // The buffer moves several times
        using var data = new MemoryStream();
        for (var i = 0; i < 8; i++)
        {
            data.Write(CreateText(150_000 + i));
            data.Write(CreateRandomData(60_000 + i));
            data.Write(new byte[40_000 + i]);
            data.Write(CreateRandomData(45_000));
            data.Write(CreateRandomData(45_000));
        }

        AssertRoundTrip(data.ToArray(), settings, deflate64: true);
        Assert.Equal(Encode(data.ToArray(), settings, deflate64: true), Encode(data.ToArray(), settings, writeSize: 5000, deflate64: true));
    }

    [Theory]
    [InlineData(32768, true)]
    [InlineData(49152, true)]
    [InlineData(65535, true)]
    [InlineData(65536, false)]
    [InlineData(65537, false)]
    public void Deflate64_LongestDistance(int distance, bool found)
    {
        var block = CreateRandomData(distance);

        // At the start of the data, then after the buffer has moved
        foreach (var prefixLength in new[] { 0, 1_300_000 })
        {
            byte[] prefix = new byte[prefixLength];
            var encoded = AssertRoundTrip([.. prefix, .. block, .. block.AsSpan(0, 20_000)], DeflateEncoderSettings.FromSevenZipLevel(9), deflate64: true);
            Assert.Equal(found, encoded.Length < distance + 13_000);
        }
    }

    [Theory]
    [InlineData(1)]
    [InlineData(4096)]
    [InlineData(300_000)]
    public void SameOutputWhateverTheWriteSize(int writeSize)
    {
        var data = CreateText(900_000);
        var settings = DeflateEncoderSettings.FromSevenZipLevel(5);
        Assert.Equal(Encode(data, settings), Encode(data, settings, writeSize));
    }

    [Theory]
    [InlineData(32767, true)]
    [InlineData(32768, false)]
    [InlineData(32769, false)]
    [InlineData(65536, false)]
    public void LongestDistance(int distance, bool found)
    {
        // Random data repeated once: only the copy can be compressed, when it is within the window
        var block = CreateRandomData(distance);
        var encoded = AssertRoundTrip([.. block, .. block.AsSpan(0, 20_000)], DeflateEncoderSettings.FromSevenZipLevel(9));
        Assert.Equal(found, encoded.Length < distance + 10_000);
    }

    [Fact]
    public void Empty_IsFixedBlock()
    {
        Assert.Equal([0x03, 0x00], Encode([], DeflateEncoderSettings.FromSevenZipLevel(5)));
    }

    [Fact]
    public void RandomData_IsStored()
    {
        var data = CreateRandomData(200_000);
        var encoded = AssertRoundTrip(data, DeflateEncoderSettings.FromSevenZipLevel(5));

        // 4 stored blocks of at most 65,535 bytes, with a header of 5 bytes
        Assert.HasCount(data.Length + 20, encoded);
        Assert.Equal(0x00, encoded[0]);
    }

    [Fact]
    public void ShortText_IsFixedBlock()
    {
        var encoded = AssertRoundTrip([.. "hello hello hello"u8], DeflateEncoderSettings.FromSevenZipLevel(5));

        // The last block (1), with the fixed codes (01)
        Assert.Equal(0b011, encoded[0] & 0b111);
        Assert.HasCountLessThan(12, encoded);
    }

    [Theory]
    [InlineData(5)]
    [InlineData(7)]
    [InlineData(9)]
    public void SmallerThanDeflateStream(int level)
    {
        // Text, and fixed-size records with counters
        var records = new byte[300_000];
        var random = new BZip2StreamTests.PseudoRandom(5);
        for (var i = 0; i + 12 <= records.Length; i += 12)
        {
            BitConverter.TryWriteBytes(records.AsSpan(i), 0x1000 + (i * 3));
            records[i + 5] = (byte)random.Next(20);
            records[i + 8] = (byte)random.Next(256);
        }

        foreach (var data in new[] { CreateText(400_000), records })
        {
            using var reference = new MemoryStream();
            using (var deflate = new DeflateStream(reference, CompressionLevel.SmallestSize, leaveOpen: true))
            {
                deflate.Write(data);
            }

            Assert.True(AssertRoundTrip(data, DeflateEncoderSettings.FromSevenZipLevel(level)).Length < reference.Length);
        }
    }

    [Theory]
    [InlineData(3, 1)]
    [InlineData(258, 1)]
    [InlineData(258, 0)]
    [InlineData(3, 1000)]
    public void RoundTrip_Settings(int niceLength, int depth)
    {
        var settings = new DeflateEncoderSettings { NiceLength = niceLength, Depth = depth, SplitPasses = 0, SplitUnitLength = 1 << 16, BlockPasses = 1 };
        AssertRoundTrip([.. CreateText(100_000), .. CreateRandomData(1000), .. new byte[100_000]], settings);
    }

    [Fact]
    public void SmallestSize_RoundTrip()
    {
        foreach (var length in new[] { 0, 1, 2, 3, 4, 5, 30, 400, 32768, 65536, SegmentLength - 1, SegmentLength, SegmentLength + 1, SegmentLength + 259, (3 * SegmentLength) + 3 })
        {
            foreach (var data in new[] { CreateText(length), CreateRandomData(length), new byte[length] })
            {
                var encoded = AssertRoundTrip(data, DeflateEncoderSettings.SmallestSize);
                Assert.Equal(encoded, Encode(data, DeflateEncoderSettings.SmallestSize, writeSize: 5003));
            }
        }
    }

    [Fact]
    public void TryLiterals_RoundTrip()
    {
        var settings = DeflateEncoderSettings.SmallestSize with { TryLiterals = true };
        foreach (var length in new[] { 0, 1, 2, 3, 4, 5, 30, 400, 32768, SegmentLength - 1, SegmentLength, SegmentLength + 1, SegmentLength + 259, (2 * SegmentLength) + 3 })
        {
            foreach (var data in new[] { CreateText(length), CreateRandomData(length), CreateNoise(length), new byte[length] })
            {
                var encoded = AssertRoundTrip(data, settings);
                Assert.Equal(encoded, Encode(data, settings, writeSize: 5003));
            }
        }
    }

    [Theory]
    [InlineData(10_000)]
    [InlineData(SegmentLength + 50_000)]
    public void TryLiterals_SmallerForNoise(int length)
    {
        // The short matches of noise cost more than its literals
        var data = CreateNoise(length);
        var reference = Encode(data, DeflateEncoderSettings.SmallestSize).Length;
        Assert.InRange(AssertRoundTrip(data, DeflateEncoderSettings.SmallestSize with { TryLiterals = true }).Length, 1, reference - (reference / 200));
    }

    [Fact]
    public void TryLiterals_KeepsTheMatchesThatSaveMuch()
    {
        byte[][] inputs = [CreateText(300_000), new byte[300_000], [.. CreateNoise(20_000), .. CreateNoise(20_000), .. CreateNoise(20_000)]];
        foreach (var data in inputs)
        {
            Assert.Equal(Encode(data, DeflateEncoderSettings.SmallestSize), Encode(data, DeflateEncoderSettings.SmallestSize with { TryLiterals = true }));
        }
    }

    [Theory]
    [InlineData(1)]
    [InlineData(1000)]
    [InlineData(SegmentLength)]
    [InlineData(long.MaxValue)]
    public void MaxMemory_IsBounded(long length)
    {
        Assert.InRange(OptimalDeflateEncoder.GetMaxMemory(length), 1, 17 * 1024 * 1024);
        Assert.True(OptimalDeflateEncoder.GetMaxMemory(length) >= OptimalDeflateEncoder.GetMaxMemory(length - 1));
    }

    [Fact]
    public void SmallestSize_ContinuesTheBlocks()
    {
        var separateBlocks = DeflateEncoderSettings.SmallestSize with { ContinueBlocks = false };

        // The 7 other segments do not describe their codes again
        var zeros = new byte[8 * SegmentLength];
        Assert.InRange(AssertRoundTrip(zeros, DeflateEncoderSettings.SmallestSize).Length, 0, Encode(zeros, separateBlocks).Length - (7 * 8));

        // The open block is followed by data that cannot use its codes, compressed then stored, and by data that can
        foreach (var next in new[] { CreateText(SegmentLength), CreateRandomData(SegmentLength), CreateText(100), CreateRandomData(100), [1], [0] })
        {
            byte[][] inputs =
            [
                [.. zeros.AsSpan(0, 2 * SegmentLength), .. next],
                [.. zeros.AsSpan(0, 2 * SegmentLength), .. next, .. zeros.AsSpan(0, 2 * SegmentLength)],
                [.. CreateText(SegmentLength), .. next, .. CreateText(SegmentLength)],
            ];
            foreach (var input in inputs)
            {
                Assert.InRange(AssertRoundTrip(input, DeflateEncoderSettings.SmallestSize).Length, 0, Encode(input, separateBlocks).Length + 4);
            }
        }
    }

    [Theory]
    [InlineData(15)]
    [InlineData(7)]
    public void HuffmanLengths_Limited(int maxLength)
    {
        // The optimal code of the numbers of Fibonacci has a length per symbol
        var frequencies = new int[19];
        frequencies[0] = frequencies[1] = 1;
        for (var i = 2; i < frequencies.Length; i++)
        {
            frequencies[i] = frequencies[i - 1] + frequencies[i - 2];
        }

        var lengths = new byte[frequencies.Length];
        DeflateHuffman.ComputeLengths(frequencies, lengths, maxLength);

        // A complete code, where the most frequent symbols have the shortest codes
        Assert.Equal(1 << maxLength, lengths.Sum(length => 1 << (maxLength - length)));
        Assert.Equal(maxLength, lengths.Max());
        Assert.True(lengths.Min() > 0);
        for (var i = 1; i < lengths.Length; i++)
        {
            Assert.True(lengths[i] <= lengths[i - 1]);
        }
    }

    [Fact]
    public void HuffmanLengths_FewSymbols()
    {
        var lengths = new byte[4];
        DeflateHuffman.ComputeLengths([0, 0, 0, 0], lengths, 15);
        Assert.Equal([0, 0, 0, 0], lengths);

        // A single symbol has a code of 1 bit
        DeflateHuffman.ComputeLengths([0, 5, 0, 0], lengths, 15);
        Assert.Equal([0, 1, 0, 0], lengths);

        DeflateHuffman.ComputeLengths([0, 5, 0, 1], lengths, 15);
        Assert.Equal([0, 1, 0, 1], lengths);

        DeflateHuffman.ComputeLengths([1, 5, 0, 1], lengths, 15);
        Assert.Equal([2, 1, 0, 2], lengths);
    }

    [Fact]
    public void Dispose_LeaveOpen()
    {
        using var output = new MemoryStream();
        var encoder = new DeflateEncoderStream(output, DeflateEncoderSettings.FromSevenZipLevel(5), leaveOpen: true);
        encoder.Write("abc"u8);
        encoder.Dispose();
        encoder.Dispose();
        Assert.True(output.CanWrite);
        Assert.Throws<ObjectDisposedException>(() => encoder.WriteByte(1));

        new DeflateEncoderStream(output, DeflateEncoderSettings.FromSevenZipLevel(5), leaveOpen: false).Dispose();
        Assert.False(output.CanWrite);
    }
}
