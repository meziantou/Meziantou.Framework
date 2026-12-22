using System.Buffers.Binary;
using Meziantou.Framework.Compression.Internals.Ppmd;

namespace Meziantou.Framework.Compression.Tests;

public sealed class Ppmd8Tests
{
    [Theory]
    [InlineData("text-o8.ppmd8", "text", 0)]
    [InlineData("ab-o16-restart.ppmd8", "two-letters", 0)]
    [InlineData("ab-o16-cutoff.ppmd8", "two-letters", 1)]
    public void Decode_7Zip(string fileName, string kind, int expectedRestoreMethod)
    {
        var (order, memorySize, restoreMethod, packed) = ReadFixture(fileName);
        var expected = CreateData(kind);
        Assert.Equal(expectedRestoreMethod, restoreMethod);
        Assert.Equal(expected, Decode(packed, order, memorySize, restoreMethod, expected.Length));
    }

    [Theory]
    [InlineData("text-o8.ppmd8", "text")]
    [InlineData("ab-o16-restart.ppmd8", "two-letters")]
    [InlineData("ab-o16-cutoff.ppmd8", "two-letters")]
    public void Decode_7Zip_UnknownLength_StopsAtTheEndMarker(string fileName, string kind)
    {
        var (order, memorySize, restoreMethod, packed) = ReadFixture(fileName);
        Assert.Equal(CreateData(kind), Decode(packed, order, memorySize, restoreMethod, outputLength: -1));
    }

    [Theory]
    [InlineData("ab-o16-restart.ppmd8", false)]
    [InlineData("ab-o16-cutoff.ppmd8", true)]
    public void Decode_7Zip_MemoryFull_RestoresTheModel(string fileName, bool cutOff)
    {
        var (order, memorySize, restoreMethod, packed) = ReadFixture(fileName);
        var model = new Ppmd8Model(memorySize);
        Assert.True(model.InitRangeDecoder(new PpmdStreamByteSource(new MemoryStream(packed))));
        model.Init(order, restoreMethod);
        var expected = CreateData("two-letters");
        foreach (var value in expected)
        {
            Assert.Equal(value, model.DecodeSymbol());
        }

        Assert.Equal(-1, model.DecodeSymbol());
        Assert.True(model.RestoreCount > 0);
        Assert.Equal(cutOff, model.CutOffCount > 0);
    }

    [Fact]
    public void Decode_SmallReads()
    {
        var (order, memorySize, restoreMethod, packed) = ReadFixture("text-o8.ppmd8");
        var expected = CreateData("text");
        using var decoder = new Ppmd8DecoderStream(new MemoryStream(packed), order, memorySize, restoreMethod, expected.Length, maxMemoryUsage: 1 << 30, leaveOpen: false);
        var result = new List<byte>();
        var buffer = new byte[13];
        int read;
        while ((read = decoder.Read(buffer, 0, buffer.Length)) > 0)
        {
            result.AddRange(buffer.AsSpan(0, read));
        }

        Assert.Equal(expected, result.ToArray());
    }

    [Theory]
    [InlineData("text-o8.ppmd8", "text", 1)]
    [InlineData("ab-o16-cutoff.ppmd8", "two-letters", 100)]
    [InlineData("ab-o16-restart.ppmd8", "two-letters", 0)]
    public async Task Decode_AsyncOnlyStream(string fileName, string kind, int maxReadLength)
    {
        var (order, memorySize, restoreMethod, packed) = ReadFixture(fileName);
        var expected = CreateData(kind);
        foreach (var outputLength in (long[])[-1, expected.Length])
        {
            await using var decoder = new Ppmd8DecoderStream(BZip2StreamTests.CreateAsyncOnlyReadStream(packed, maxReadLength), order, memorySize, restoreMethod, outputLength, maxMemoryUsage: 1 << 30, leaveOpen: false);
            Assert.Equal(expected, await BZip2StreamTests.ReadAllAsync(decoder));
        }
    }

    [Fact]
    public void Decode_LongerThanTheData()
    {
        var (order, memorySize, restoreMethod, packed) = ReadFixture("text-o8.ppmd8");
        Assert.Throws<InvalidDataException>(() => Decode(packed, order, memorySize, restoreMethod, outputLength: 4001));
    }

    [Fact]
    public void Decode_Truncated()
    {
        var (order, memorySize, restoreMethod, packed) = ReadFixture("ab-o16-cutoff.ppmd8");
        Assert.Throws<InvalidDataException>(() => Decode(packed.AsSpan(0, packed.Length / 2).ToArray(), order, memorySize, restoreMethod, outputLength: 50_000));
    }

    [Theory]
    [InlineData(1, 1u << 20, 0)]
    [InlineData(17, 1u << 20, 0)]
    [InlineData(8, 2047u, 0)]
    [InlineData(8, 1u << 20, 2)]
    [InlineData(8, 1u << 20, -1)]
    public void Decode_InvalidParameters(int order, uint memorySize, int restoreMethod)
    {
        Assert.Throws<InvalidDataException>(() => new Ppmd8DecoderStream(new MemoryStream(), order, memorySize, restoreMethod, 0, long.MaxValue, leaveOpen: false));
    }

    [Fact]
    public void Decode_MemoryLargerThanMaxMemoryUsage()
    {
        Assert.Throws<InvalidDataException>(() => new Ppmd8DecoderStream(new MemoryStream(), 8, 1 << 20, 0, 0, maxMemoryUsage: 1 << 19, leaveOpen: false));
    }

    [Theory]
    [InlineData(1, 0)]
    [InlineData(2, 1)]
    [InlineData(3, 0)]
    [InlineData(4, 1)]
    public void Decode_Garbage_ThrowsInvalidDataOrDecodes(int seed, int restoreMethod)
    {
        var garbage = Ppmd7Tests.CreateRandomData(3000, seed);
        try
        {
            Decode(garbage, 2 + (seed * 3), 1 << 16, restoreMethod, outputLength: -1);
        }
        catch (InvalidDataException)
        {
        }
    }

    [Theory]
    [InlineData("text-o8.ppmd8", "text")]
    [InlineData("ab-o16-restart.ppmd8", "two-letters")]
    [InlineData("ab-o16-cutoff.ppmd8", "two-letters")]
    public void Encode_SameBytesAs7Zip(string fileName, string kind)
    {
        // The model, the range encoder and the end marker behave as 7-Zip's: the packed bytes are identical
        var (order, memorySize, restoreMethod, packed) = ReadFixture(fileName);
        Assert.Equal(packed, Encode(CreateData(kind), order, memorySize, restoreMethod));
    }

    [Theory]
    [InlineData("text", 2, 1u << 20, 0)]
    [InlineData("text", 16, 1u << 16, 0)]
    [InlineData("text", 16, 1u << 16, 1)]
    [InlineData("two-letters", 6, 1u << 16, 1)]
    [InlineData("random", 4, 1u << 16, 0)]
    [InlineData("random", 8, 1u << 17, 1)]
    [InlineData("empty", 8, 1u << 20, 0)]
    public void Encode_RoundTrip(string kind, int order, uint memorySize, int restoreMethod)
    {
        var data = kind switch
        {
            "random" => Ppmd7Tests.CreateRandomData(40_000, seed: 5),
            "empty" => [],
            _ => CreateData(kind),
        };

        var packed = Encode(data, order, memorySize, restoreMethod);
        Assert.Equal(data, Decode(packed, order, memorySize, restoreMethod, data.Length));
        Assert.Equal(data, Decode(packed, order, memorySize, restoreMethod, outputLength: -1));
    }

    [Theory]
    [InlineData("random", 2)]
    [InlineData("random", 16)]
    [InlineData("two-letters", 16)]
    [InlineData("text", 8)]
    public void Encode_SmallestMemory_CutOff_RoundTrip(string kind, int order)
    {
        // The contexts that are never cut off can fill such a small memory: the model restarts
        const uint MemorySize = Ppmd8Model.MinMemorySize;
        var data = CreateData(kind);
        var packed = Encode(data, order, MemorySize, Ppmd8Model.RestoreMethodCutOff);
        Assert.Equal(data, Decode(packed, order, MemorySize, Ppmd8Model.RestoreMethodCutOff, data.Length));
    }

    [Fact]
    public void MemoryPool_SameResultAsNewMemory()
    {
        var pool = new PpmdMemoryPool();
        foreach (var (kind, order, memorySize, restoreMethod) in ((string, int, uint, int)[])[("text", 8, 1 << 20, 0), ("two-letters", 16, 1 << 16, 1), ("random", 16, 1 << 18, 0), ("two-letters", 5, 1 << 17, 1)])
        {
            var data = CreateData(kind);
            using var output = new MemoryStream();
            using (var encoder = new Ppmd8EncoderStream(output, order, memorySize, restoreMethod, leaveOpen: true, pool))
            {
                encoder.Write(data);
            }

            Assert.Equal(Encode(data, order, memorySize, restoreMethod), output.ToArray());
            using var decoder = new Ppmd8DecoderStream(new MemoryStream(output.ToArray()), order, memorySize, restoreMethod, data.Length, maxMemoryUsage: 1 << 20, leaveOpen: false, pool);
            Assert.Equal(data, LzmaCodecTests.ReadAll(decoder));
        }
    }

    [Fact]
    public void Encode_WriteFails_DoesNotFinishTheStream()
    {
        using var output = new MemoryStream();
        var encoder = new Ppmd8EncoderStream(new BZip2StreamTests.FailOnceStream(output, failingWrite: 0), 6, 1 << 16, Ppmd8Model.RestoreMethodRestart, leaveOpen: true);
        Assert.Throws<IOException>(() => encoder.Write(Ppmd7Tests.CreateRandomData(30_000, seed: 2)));
        Assert.Throws<IOException>(() => encoder.Flush());
        var length = output.Length;
        encoder.Dispose();
        Assert.Equal(length, output.Length);
    }

    [Fact]
    public void Encode_MemoryFull_RestoresTheModel()
    {
        var data = CreateData("two-letters");
        using var output = new MemoryStream();
        using (var encoder = new Ppmd8EncoderStream(output, 16, 1 << 16, Ppmd8Model.RestoreMethodCutOff, leaveOpen: true))
        {
            encoder.Write(data);
            Assert.True(encoder.Model.RestoreCount > 0);
            Assert.True(encoder.Model.CutOffCount > 0);
        }

        Assert.Equal(data, Decode(output.ToArray(), 16, 1 << 16, Ppmd8Model.RestoreMethodCutOff, outputLength: -1));
    }

    [Theory]
    [InlineData(-1, -1, 8, 16u, 0)]
    [InlineData(1, -1, 4, 1u, 0)]
    [InlineData(9, -1, 12, 256u, 1)]
    [InlineData(7, 1000, 10, 1u, 1)]
    [InlineData(5, 1_000_000, 8, 16u, 0)]
    [InlineData(5, 200_000, 8, 4u, 0)]
    public void GetDefaultParameters_As7Zip(int level, long length, int expectedOrder, uint expectedMemory, int expectedRestoreMethod)
    {
        Assert.Equal((expectedOrder, expectedMemory, expectedRestoreMethod), Ppmd8EncoderStream.GetDefaultParameters(level, length));
    }

    private static byte[] Encode(byte[] data, int order, uint memorySize, int restoreMethod)
    {
        using var output = new MemoryStream();
        using (var encoder = new Ppmd8EncoderStream(output, order, memorySize, restoreMethod, leaveOpen: true))
        {
            // Writes of several sizes
            var offset = 0;
            var size = 1;
            while (offset < data.Length)
            {
                var length = Math.Min(size, data.Length - offset);
                encoder.Write(data, offset, length);
                offset += length;
                size = (size * 3) + 1;
            }
        }

        return output.ToArray();
    }

    private static byte[] CreateData(string kind)
    {
        return kind switch
        {
            "two-letters" => Ppmd7Tests.CreateTwoLetterData(50_000, seed: 3),
            _ => Ppmd7Tests.CreateData(kind),
        };
    }

    private static (int Order, uint MemorySize, int RestoreMethod, byte[] Packed) ReadFixture(string fileName)
    {
        // The data of a zip entry (method 98): 2 bytes of parameters, then the PPMd stream
        var content = File.ReadAllBytes(Ppmd7Tests.GetTestDataPath(fileName));
        var parameters = BinaryPrimitives.ReadUInt16LittleEndian(content);
        var order = (parameters & 0xF) + 1;
        var memorySize = (uint)(((parameters >> 4) & 0xFF) + 1) << 20;
        var restoreMethod = parameters >> 12;
        return (order, memorySize, restoreMethod, content[2..]);
    }

    private static byte[] Decode(byte[] packed, int order, uint memorySize, int restoreMethod, long outputLength)
    {
        using var decoder = new Ppmd8DecoderStream(new MemoryStream(packed), order, memorySize, restoreMethod, outputLength, maxMemoryUsage: 1 << 30, leaveOpen: false);
        using var output = new MemoryStream();
        decoder.CopyTo(output);
        return output.ToArray();
    }
}
