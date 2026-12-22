using System.Buffers.Binary;
using System.IO.Compression;
using System.IO.Pipelines;
using System.Text;
using Meziantou.Framework.Compression.Internals.BZip2;

namespace Meziantou.Framework.Compression.Tests;

public sealed class BZip2StreamTests
{
    private static string GetTestDataPath(string fileName) => Path.Combine(AppContext.BaseDirectory, "TestData", "BZip2", fileName);

    private static byte[] Decompress(byte[] data, int readSize = 81920)
    {
        using var stream = new BZip2Stream(new MemoryStream(data), CompressionMode.Decompress);
        using var output = new MemoryStream();
        var buffer = new byte[readSize];
        int read;
        while ((read = stream.Read(buffer)) > 0)
        {
            output.Write(buffer, 0, read);
        }

        return output.ToArray();
    }

    private static byte[] Compress(byte[] data, int blockSize = 9)
    {
        using var output = new MemoryStream();
        using (var stream = new BZip2Stream(output, new BZip2CompressionOptions { BlockSize = blockSize }, leaveOpen: true))
        {
            stream.Write(data);
        }

        return output.ToArray();
    }

    private static byte[] CreateRandomData(int length, int seed)
    {
        var data = new byte[length];
        new PseudoRandom(seed).NextBytes(data);
        return data;
    }

    // Text-like data: random words, compressible but not trivially
    private static byte[] CreateText(int length, int seed)
    {
        string[] words = ["alpha", "beta", "gamma", "delta", "epsilon", "zeta", "eta", "theta", "iota", "kappa", " ", "\n", "lambda", "mu"];
        var random = new PseudoRandom(seed);
        var data = new byte[length];
        var position = 0;
        while (position < length)
        {
            var word = words[random.Next(words.Length)];
            for (var i = 0; i < word.Length && position < length; i++)
            {
                data[position++] = (byte)word[i];
            }
        }

        return data;
    }

    [Fact]
    public void RoundTrip_NonSeekableStreams()
    {
        var data = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "TestData", "BZip2", "sample.txt"));
        using var output = new MemoryStream();
        using (var stream = new BZip2Stream(ZipTestData.CreateNonSeekableWriteStream(output), new BZip2CompressionOptions { BlockSize = 1 }))
        {
            stream.Write(data);
        }

        using var decompress = new BZip2Stream(ZipTestData.CreateForwardOnlyStream(output.ToArray(), 1), CompressionMode.Decompress);
        Assert.Equal(data, LzmaCodecTests.ReadAll(decompress, 1000));
    }

    [Theory]
    [InlineData("sample.txt.bz2")]
    [InlineData("multistream.bz2")]
    public void Decompress_Bzip2Output(string fileName)
    {
        var expected = File.ReadAllBytes(GetTestDataPath("sample.txt"));
        var actual = Decompress(File.ReadAllBytes(GetTestDataPath(fileName)));
        Assert.Equal(expected, actual);
    }

    [Fact]
    public void Decompress_Bzip2Output_MultipleBlocks()
    {
        var expected = new byte[250_000];
        for (var i = 0; i < expected.Length; i++)
        {
            expected[i] = (byte)('a' + (i % 10));
        }

        var actual = Decompress(File.ReadAllBytes(GetTestDataPath("multiblock.bz2")));
        Assert.Equal(expected, actual);
    }

    [Fact]
    public void Decompress_Bzip2Output_Empty()
    {
        Assert.Empty(Decompress(File.ReadAllBytes(GetTestDataPath("empty.bz2"))));
    }

    [Fact]
    public void Decompress_RandomizedBlock()
    {
        // Written by the encoder with the randomization of bzip2 0.9.0, and checked with bzip2 -d (bzip2 1.0.8)
        var expected = File.ReadAllBytes(GetTestDataPath("sample.txt"));
        var actual = Decompress(File.ReadAllBytes(GetTestDataPath("randomized.bz2")));
        Assert.Equal(expected, actual);
    }

    [Fact]
    public void Decompress_OneByteReads()
    {
        var expected = File.ReadAllBytes(GetTestDataPath("sample.txt"));
        var actual = Decompress(File.ReadAllBytes(GetTestDataPath("multistream.bz2")), readSize: 1);
        Assert.Equal(expected, actual);
    }

    [Fact]
    public async Task Decompress_Async()
    {
        var expected = File.ReadAllBytes(GetTestDataPath("sample.txt"));
        await using var stream = new BZip2Stream(File.OpenRead(GetTestDataPath("sample.txt.bz2")), CompressionMode.Decompress);
        using var output = new MemoryStream();
        await stream.CopyToAsync(output, TestContext.Current.CancellationToken);
        Assert.Equal(expected, output.ToArray());
    }

    [Theory]
    [InlineData("sample.txt.bz2", 1)]
    [InlineData("multistream.bz2", 1)]
    [InlineData("randomized.bz2", 3)]
    [InlineData("multistream.bz2", 5000)]
    public async Task Decompress_AsyncOnlyStream(string fileName, int maxReadLength)
    {
        var expected = File.ReadAllBytes(GetTestDataPath("sample.txt"));
        await using var stream = new BZip2Stream(CreateAsyncOnlyReadStream(File.ReadAllBytes(GetTestDataPath(fileName)), maxReadLength), CompressionMode.Decompress);
        Assert.Equal(expected, await ReadAllAsync(stream));
    }

    [Fact]
    public async Task Decompress_OpenConnection_ReturnsCompleteData()
    {
        // The end of the connection would tell that no other stream follows, but the data do not wait for it
        var data = CreateText(150_000, 1);
        await AssertReadFromOpenConnectionAsync(Compress(data, blockSize: 1), data, stream => new BZip2Stream(stream, CompressionMode.Decompress));
    }

    [Fact]
    public async Task ReadAsync_CanBeCanceledThenContinued()
    {
        var data = CreateText(150_000, 1);
        await AssertReadCanBeCanceledAsync(Compress(data, blockSize: 1), data, stream => new BZip2Stream(stream, CompressionMode.Decompress));
    }

    [Fact]
    public void Decompress_ReturnsTheDataBeforeAnError()
    {
        var first = CreateText(50_000, 1);
        var second = Compress(CreateText(50_000, 2));
        second[second.Length / 2] ^= 0x55;
        using var stream = new BZip2Stream(new MemoryStream([.. Compress(first), .. second]), CompressionMode.Decompress);
        using var output = new MemoryStream();
        Assert.Throws<InvalidDataException>(() => stream.CopyTo(output));
        Assert.Equal(first, output.ToArray());
        Assert.Throws<InvalidDataException>(() => stream.ReadByte());
    }

    [Fact]
    public void Decompress_SmallStream_DoesNotAllocateTheLargestBlock()
    {
        var data = Compress("hello"u8.ToArray());
        Decompress(data);
        var before = GC.GetAllocatedBytesForCurrentThread();
        Decompress(data, readSize: 100);
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.True(allocated < 200_000, $"{allocated} bytes are allocated");
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void Decompress_DamagedHeaderOfTheNextStream_Throws(int index)
    {
        // bzip2 ignores the rest of the file with a warning, which is lost data
        var first = CreateText(5_000, 1);
        var second = Compress(CreateText(5_000, 2));
        second[index] ^= 0x40;
        using var stream = new BZip2Stream(new MemoryStream([.. Compress(first), .. second]), CompressionMode.Decompress);
        using var output = new MemoryStream();
        Assert.Throws<InvalidDataException>(() => stream.CopyTo(output));
        Assert.Equal(first, output.ToArray());
    }

    [Theory]
    [InlineData("B", false)]
    [InlineData("BZh", false)]
    [InlineData("BZh9", false)]
    [InlineData("BZh9 is not a block", false)]
    [InlineData("X", true)]
    [InlineData("BX", true)]
    [InlineData("BZh0", true)]
    [InlineData("a longer text after the data", true)]
    public void Decompress_TrailingData_SameAsBzip2(string trailingData, bool isIgnored)
    {
        // Checked with bzip2 1.0.8, which prints a warning when it ignores the data
        byte[] data = [.. Compress("abc"u8.ToArray()), .. Encoding.ASCII.GetBytes(trailingData)];
        if (isIgnored)
        {
            Assert.Equal("abc"u8.ToArray(), Decompress(data));
        }
        else
        {
            Assert.Throws<InvalidDataException>(() => Decompress(data));
        }
    }

    [Fact]
    public void Decompress_IgnoresTrailingData()
    {
        var expected = File.ReadAllBytes(GetTestDataPath("sample.txt"));
        byte[] data = [.. File.ReadAllBytes(GetTestDataPath("sample.txt.bz2")), 0, 0, 0, 0];
        Assert.Equal(expected, Decompress(data));
    }

    [Fact]
    public void Decompress_CorruptedBlockCrc_Throws()
    {
        var data = Compress(CreateText(10_000, 1));

        // The CRC of the first block follows the header (4 bytes) and the magic number of the block (6 bytes)
        data[12] ^= 0x10;
        Assert.Throws<InvalidDataException>(() => Decompress(data));
    }

    [Fact]
    public void Decompress_CorruptedStreamCrc_Throws()
    {
        var data = Compress(CreateText(10_000, 1));

        // The last 32 bits before the padding of the last byte
        data[^2] ^= 0x01;
        Assert.Throws<InvalidDataException>(() => Decompress(data));
    }

    [Fact]
    public void Decompress_CorruptedData_Throws()
    {
        var data = Compress(CreateText(10_000, 1));
        data[data.Length / 2] ^= 0x55;
        Assert.Throws<InvalidDataException>(() => Decompress(data));
    }

    [Fact]
    public void Decompress_Truncated_Throws()
    {
        var data = Compress(CreateText(10_000, 1));
        Assert.Throws<InvalidDataException>(() => Decompress(data[..(data.Length - 6)]));
    }

    [Fact]
    public void Decompress_InvalidHeader_Throws()
    {
        Assert.Throws<InvalidDataException>(() => Decompress("BZh0"u8.ToArray()));
        Assert.Throws<InvalidDataException>(() => Decompress([]));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(5)]
    [InlineData(1000)]
    public void RoundTrip_SmallSizes(int length)
    {
        var data = CreateText(length, length);
        Assert.Equal(data, Decompress(Compress(data)));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    [InlineData(6)]
    [InlineData(7)]
    [InlineData(8)]
    [InlineData(9)]
    public void RoundTrip_EveryBlockSize(int blockSize)
    {
        // Longer than a block of the smallest sizes
        var data = CreateText(250_000, blockSize);
        var compressed = Compress(data, blockSize);
        Assert.Equal((byte)('0' + blockSize), compressed[3]);
        Assert.Equal(data, Decompress(compressed));
    }

    [Theory]
    [InlineData(99_980)]
    [InlineData(99_981)]
    [InlineData(100_000)]
    [InlineData(100_001)]
    [InlineData(199_962)]
    [InlineData(300_000)]
    public void RoundTrip_AcrossBlockBoundaries(int length)
    {
        var data = CreateRandomData(length, length);
        Assert.Equal(data, Decompress(Compress(data, blockSize: 1)));
    }

    [Theory]
    [InlineData(1, 0)]
    [InlineData(1, 1)]
    [InlineData(1, 99_980)]
    [InlineData(1, 99_981)]
    [InlineData(1, 99_982)]
    [InlineData(1, 99_983)]
    [InlineData(9, 0)]
    [InlineData(9, 1)]
    [InlineData(9, 899_980)]
    [InlineData(9, 899_981)]
    [InlineData(9, 899_982)]
    [InlineData(9, 899_983)]
    public void RoundTrip_BlockBoundary(int blockSize, int length)
    {
        // Without runs, a byte of the input is a byte of the block: a block ends after 19 bytes less than its size, whatever the
        // length of its buffer
        var data = new byte[length];
        for (var i = 0; i < data.Length; i++)
        {
            data[i] = (byte)(i % 251);
        }

        var compressed = Compress(data, blockSize);
        Assert.Equal(data, Decompress(compressed));

        // The CRC of the stream is the CRC of the block only when there is one block. The byte that ends a block is not in it.
        if (length > 0)
        {
            var maxBlockLength = (blockSize * 100_000) - 19;
            Assert.Equal(length <= maxBlockLength, GetStreamCrc(compressed) == BinaryPrimitives.ReadUInt32BigEndian(compressed.AsSpan(10)));
        }
    }

    /// <summary>Gets the CRC at the end of the stream, which follows the magic number of the end of the stream and is not aligned on a byte.</summary>
    private static uint GetStreamCrc(byte[] compressed)
    {
        var end = BinaryPrimitives.ReadUInt128BigEndian(compressed.AsSpan(compressed.Length - 16));
        for (var padding = 0; padding < 8; padding++)
        {
            if (((ulong)(end >> (padding + 32)) & 0xFFFF_FFFF_FFFF) is 0x177245385090)
                return (uint)(end >> padding);
        }

        throw new InvalidDataException("The end of the stream is not found.");
    }

    [Fact]
    public void RoundTrip_Runs()
    {
        // Runs of every length around the run-length encoding of bzip2 (4 bytes and a count, at most 255)
        using var data = new MemoryStream();
        for (var length = 1; length < 600; length++)
        {
            for (var i = 0; i < length; i++)
            {
                data.WriteByte((byte)(length % 7));
            }
        }

        data.Write(new byte[300_000]);
        var bytes = data.ToArray();
        Assert.Equal(bytes, Decompress(Compress(bytes, blockSize: 1)));
        Assert.Equal(bytes, Decompress(Compress(bytes)));
    }

    [Fact]
    public void RoundTrip_PeriodicData()
    {
        // The rotations of a periodic block are equal
        var data = new byte[50_000];
        for (var i = 0; i < data.Length; i++)
        {
            data[i] = (byte)"abcab"[i % 5];
        }

        Assert.Equal(data, Decompress(Compress(data)));
        Assert.Equal("abab"u8.ToArray(), Decompress(Compress("abab"u8.ToArray())));
    }

    [Fact]
    public void RoundTrip_SmallAlphabets()
    {
        // Many rotations share long prefixes: the order of the rotations must not depend on the end of the block
        var random = new PseudoRandom(7);
        for (var length = 1; length < 300; length++)
        {
            foreach (var alphabet in (int[])[1, 2, 3])
            {
                var data = new byte[length];
                for (var i = 0; i < length; i++)
                {
                    data[i] = (byte)('a' + random.Next(alphabet));
                }

                Assert.Equal(data, Decompress(Compress(data, blockSize: 1)));
            }
        }
    }

    [Fact]
    public void RoundTrip_RandomData()
    {
        var data = CreateRandomData(1_000_000, 42);
        Assert.Equal(data, Decompress(Compress(data)));
    }

    [Fact]
    public void RoundTrip_EveryByteValue()
    {
        var data = new byte[256 * 40];
        for (var i = 0; i < data.Length; i++)
        {
            data[i] = (byte)(i * 7);
        }

        Assert.Equal(data, Decompress(Compress(data)));
    }

    [Fact]
    public void RoundTrip_WriteByteByByte()
    {
        var data = CreateText(20_000, 3);
        using var output = new MemoryStream();
        using (var stream = new BZip2Stream(output, CompressionLevel.SmallestSize, leaveOpen: true))
        {
            foreach (var value in data)
            {
                stream.WriteByte(value);
            }
        }

        Assert.Equal(data, Decompress(output.ToArray()));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(7)]
    [InlineData(255)]
    [InlineData(4096)]
    public void Compress_Chunks_SameOutputAsOneWrite(int chunkSize)
    {
        // Text and runs that cross the chunks and the blocks: the blocks and their CRC do not depend on the writes
        using var input = new MemoryStream();
        var text = CreateText(400_000, 11);
        for (var i = 0; input.Length < 250_000; i++)
        {
            input.Write(text, i * 100, 100);
            for (var j = 0; j < (i * 37) % 600; j++)
            {
                input.WriteByte((byte)(i % 3));
            }
        }

        var data = input.ToArray();
        var expected = Compress(data, blockSize: 1);
        using var output = new MemoryStream();
        using (var stream = new BZip2Stream(output, new BZip2CompressionOptions { BlockSize = 1 }, leaveOpen: true))
        {
            for (var offset = 0; offset < data.Length; offset += chunkSize)
            {
                stream.Write(data.AsSpan(offset, Math.Min(chunkSize, data.Length - offset)));
            }
        }

        Assert.Equal(expected, output.ToArray());
        Assert.Equal(data, Decompress(expected));
    }

    [Theory]
    [InlineData(2, 1)]
    [InlineData(3, 1)]
    [InlineData(8, 1)]
    [InlineData(-1, 1)]
    [InlineData(4, 3)]
    public void Compress_Parallel_SameOutputAsOneThread(int maxDegreeOfParallelism, int passes)
    {
        byte[] data = [.. CreateText(1_200_000, 4), .. CreateRandomData(250_000, 5), .. new byte[2_000_000], .. CreateText(150_000, 6)];
        using var output = new MemoryStream();
        using (var stream = new BZip2EncoderStream(output, 1, leaveOpen: true, passes: passes, maxDegreeOfParallelism: maxDegreeOfParallelism))
        {
            for (var offset = 0; offset < data.Length; offset += 70_001)
            {
                stream.Write(data.AsSpan(offset, Math.Min(70_001, data.Length - offset)));
            }
        }

        var actual = output.ToArray();
        Assert.Equal(CompressWithPasses(data, 1, passes), actual);
        Assert.Equal(data, Decompress(actual));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(4)]
    public void Flush_WritesTheFullBlocks(int maxDegreeOfParallelism)
    {
        var data = CreateText(450_000, 4);
        using var output = new MemoryStream();
        using (var stream = new BZip2Stream(output, new BZip2CompressionOptions { BlockSize = 1, MaxDegreeOfParallelism = maxDegreeOfParallelism }, leaveOpen: true))
        {
            stream.Write(data);
            stream.Flush();

            // 4 blocks of about 100 kB of the 5 ones
            using var partial = new BZip2Stream(new MemoryStream(output.ToArray()), CompressionMode.Decompress);
            using var decompressed = new MemoryStream();
            Assert.Throws<InvalidDataException>(() => partial.CopyTo(decompressed));
            Assert.True(decompressed.Length > 390_000);
            Assert.True(data.AsSpan().StartsWith(decompressed.ToArray()));
        }

        // The flush does not change the data
        Assert.Equal(Compress(data, blockSize: 1), output.ToArray());
    }

    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    public async Task Compress_AsyncOnlyStream(int maxDegreeOfParallelism)
    {
        var data = CreateText(700_000, 4);
        using var output = new MemoryStream();
        var options = new BZip2CompressionOptions { BlockSize = 1, MaxDegreeOfParallelism = maxDegreeOfParallelism };
        await using (var stream = new BZip2Stream(CreateAsyncOnlyWriteStream(output), options, leaveOpen: true))
        {
            await stream.WriteAsync(data.AsMemory(0, 400_000), TestContext.Current.CancellationToken);
            await stream.FlushAsync(TestContext.Current.CancellationToken);
            Assert.True(output.Length > 0);
            await stream.WriteAsync(data.AsMemory(400_000), TestContext.Current.CancellationToken);
        }

        Assert.Equal(Compress(data, blockSize: 1), output.ToArray());
    }

    [Fact]
    public async Task WriteAsync_Canceled_LeavesTheStreamUsable()
    {
        var data = CreateText(20_000, 4);
        using var output = new MemoryStream();
        await using (var stream = new BZip2Stream(output, CompressionMode.Compress, leaveOpen: true))
        {
            var canceled = new CancellationToken(canceled: true);
            await Assert.ThrowsAsync<OperationCanceledException>(() => stream.WriteAsync(data, canceled).AsTask());
            await Assert.ThrowsAsync<OperationCanceledException>(() => stream.FlushAsync(canceled));
            await stream.WriteAsync(data, TestContext.Current.CancellationToken);
        }

        Assert.Equal(data, Decompress(output.ToArray()));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(4)]
    public void Write_Fails_DoesNotFinishTheStream(int maxDegreeOfParallelism)
    {
        // The output works again after the failure: the end of the stream would make a file without a part of the data valid
        using var output = new MemoryStream();
        var encoder = new BZip2EncoderStream(new FailOnceStream(output, failingWrite: 1), 1, leaveOpen: true, maxDegreeOfParallelism: maxDegreeOfParallelism);
        Assert.Throws<IOException>(() =>
        {
            encoder.Write(CreateText(2_500_000, 1));
            encoder.Flush();
        });
        Assert.Throws<IOException>(() => encoder.Write([1]));
        Assert.Throws<IOException>(() => encoder.Flush());
        var length = output.Length;
        encoder.Dispose();
        Assert.Equal(length, output.Length);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Stream_WriteFails_DoesNotFinishTheStream(bool isAsync)
    {
        using var output = new MemoryStream();
        var stream = new BZip2Stream(new FailOnceStream(output, failingWrite: 1), new BZip2CompressionOptions { BlockSize = 1 }, leaveOpen: false);
        var data = CreateText(1_000_000, 1);
        if (isAsync)
        {
            await Assert.ThrowsAsync<IOException>(() => stream.WriteAsync(data, TestContext.Current.CancellationToken).AsTask());
            await Assert.ThrowsAsync<IOException>(() => stream.WriteAsync(data, TestContext.Current.CancellationToken).AsTask());
        }
        else
        {
            Assert.Throws<IOException>(() => stream.Write(data));
            Assert.Throws<IOException>(() => stream.Write(data));
        }

        var length = output.ToArray().Length;
        if (isAsync)
        {
            await stream.DisposeAsync();
        }
        else
        {
            stream.Dispose();
        }

        Assert.HasCount(length, output.ToArray());
        Assert.False(output.CanWrite);
    }

    [Fact]
    public void RoundTrip_RandomizedBlocks()
    {
        var data = CreateText(150_000, 5);
        using var output = new MemoryStream();
        using (var stream = new BZip2EncoderStream(output, 1, leaveOpen: true, randomize: true))
        {
            stream.Write(data);
        }

        Assert.Equal(data, Decompress(output.ToArray()));
    }

    [Theory]
    [InlineData(1, 2)]
    [InlineData(1, 7)]
    [InlineData(9, 2)]
    [InlineData(9, 7)]
    public void RoundTrip_SeveralPasses(int blockSize, int passes)
    {
        // Parts of different kinds compress better in separate blocks. The runs test the CRC of the parts of a block: the length of
        // a run can be equal to the bytes next to it, such as 5 bytes 1 (the bytes 1, 1, 1, 1, 1) followed by a byte 1 or 2.
        byte[] data =
        [
            .. CreateText(60_000, 1),
            .. CreateRandomData(30_000, 2),
            .. Enumerable.Range(0, 20_000).SelectMany(i => Enumerable.Repeat((byte)(i % 7), 1 + (i % 13))),
            .. Enumerable.Repeat((byte)0, 100_000),
            .. Enumerable.Range(0, 300).SelectMany(i => Enumerable.Repeat((byte)i, i)),
        ];

        var onePass = CompressWithPasses(data, blockSize, 1);
        var severalPasses = CompressWithPasses(data, blockSize, passes);
        Assert.HasCountLessThan(onePass.Length, severalPasses);
        Assert.Equal(data, Decompress(severalPasses));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(1023)]
    [InlineData(1024)]
    [InlineData(50_000)]
    public void RoundTrip_SeveralPasses_OneRun(int length)
    {
        var data = new byte[length];
        Assert.Equal(data, Decompress(CompressWithPasses(data, 9, 7)));
    }

    [Fact]
    public void SeveralPasses_RandomizedBlocks_Throws()
    {
        Assert.Throws<ArgumentException>(() => new BZip2EncoderStream(Stream.Null, 1, leaveOpen: true, randomize: true, passes: 2));
    }

    private static byte[] CompressWithPasses(byte[] data, int blockSize, int passes)
    {
        using var output = new MemoryStream();
        using (var stream = new BZip2EncoderStream(output, blockSize, leaveOpen: true, passes: passes))
        {
            stream.Write(data);
        }

        return output.ToArray();
    }

    [Fact]
    public void RoundTrip_ConcatenatedStreams()
    {
        var first = CreateText(5_000, 1);
        var second = CreateRandomData(5_000, 2);
        byte[] data = [.. Compress(first), .. Compress(second, 1)];
        Assert.Equal([.. first, .. second], Decompress(data));
    }

    [Fact]
    public void Compress_CompressesText()
    {
        var data = CreateText(500_000, 9);
        var compressed = Compress(data);
        Assert.HasCountLessThan(data.Length / 3, compressed);
    }

    [Fact]
    public void Compress_EmptyIsTheOutputOfBzip2()
    {
        Assert.Equal(File.ReadAllBytes(GetTestDataPath("empty.bz2")), Compress([]));
    }

    [Fact]
    public void Modes()
    {
        using var decompress = new BZip2Stream(new MemoryStream(), CompressionMode.Decompress);
        Assert.True(decompress.CanRead);
        Assert.False(decompress.CanWrite);
        Assert.False(decompress.CanSeek);
        Assert.Throws<NotSupportedException>(() => decompress.Write([1]));

        using var compress = new BZip2Stream(new MemoryStream(), CompressionMode.Compress);
        Assert.False(compress.CanRead);
        Assert.True(compress.CanWrite);
        Assert.Throws<NotSupportedException>(() => compress.Read(new byte[1]));
    }

    [Fact]
    public void Dispose_LeaveOpen()
    {
        var output = new MemoryStream();
        new BZip2Stream(output, CompressionMode.Compress, leaveOpen: true).Dispose();
        Assert.True(output.CanWrite);

        new BZip2Stream(output, CompressionMode.Compress).Dispose();
        Assert.False(output.CanWrite);
    }

    [Fact]
    public void Encoder_DisposeTwice()
    {
        var data = CreateText(10_000, 1);
        using var output = new MemoryStream();
        var encoder = new BZip2EncoderStream(output, 1, leaveOpen: true);
        encoder.Write(data);
        encoder.Dispose();
        var compressed = output.ToArray();
        encoder.Dispose();
        Assert.Equal(compressed, output.ToArray());

        // The buffers must not be returned twice to the pool: two encoders would share them
        var otherData = CreateText(10_000, 2);
        using var firstOutput = new MemoryStream();
        using var secondOutput = new MemoryStream();
        using (var first = new BZip2EncoderStream(firstOutput, 1, leaveOpen: true))
        using (var second = new BZip2EncoderStream(secondOutput, 1, leaveOpen: true))
        {
            first.Write(data);
            second.Write(otherData);
        }

        Assert.Equal(data, Decompress(firstOutput.ToArray()));
        Assert.Equal(otherData, Decompress(secondOutput.ToArray()));
    }

    [Fact]
    public void Write_AfterDispose_Throws()
    {
        var encoder = new BZip2EncoderStream(Stream.Null, 1, leaveOpen: true);
        encoder.Dispose();
        Assert.Throws<ObjectDisposedException>(() => encoder.Write([1]));

        var stream = new BZip2Stream(Stream.Null, CompressionMode.Compress);
        stream.Dispose();
        Assert.Throws<ObjectDisposedException>(() => stream.Write([1]));
    }

    [Fact]
    public void Encoder_DisposeThrows_CannotBeUsedAnymore()
    {
        // The output is read-only: the encoder fails when it writes the block
        using var output = new MemoryStream(new byte[10], writable: false);
        var encoder = new BZip2EncoderStream(output, 1, leaveOpen: false);
        encoder.Write(CreateText(10_000, 1));
        Assert.Throws<NotSupportedException>(() => encoder.Dispose());
        Assert.False(output.CanRead);

        encoder.Dispose();
        Assert.Throws<ObjectDisposedException>(() => encoder.Write([1]));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(256)]
    public void SuffixArray_SameOrderAsAComparisonSort(int alphabetSize)
    {
        // Small alphabets give long repeated substrings and several levels of recursion
        var random = new PseudoRandom(alphabetSize);
        foreach (var length in Enumerable.Range(1, 150).Concat([1000, 5000]))
        {
            var text = new ushort[length + 1];
            for (var i = 0; i < length; i++)
            {
                text[i] = (ushort)(1 + random.Next(alphabetSize));
            }

            var sa = new int[length + 1];
            SuffixArray.Sort(new SuffixArray.UInt16Text(text), sa, length + 1, 257);

            // The sentinel (0) ends the text, so that no suffix is a prefix of another one
            var expected = Enumerable.Range(0, length + 1).Order(Comparer<int>.Create((a, b) => text.AsSpan(a).SequenceCompareTo(text.AsSpan(b)))).ToArray();
            Assert.Equal(expected, sa);
        }
    }

    [Fact]
    public void Options_BlockSize_OutOfRange()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new BZip2CompressionOptions { BlockSize = 0 });
        Assert.Throws<ArgumentOutOfRangeException>(() => new BZip2CompressionOptions { BlockSize = 10 });
    }

    [Fact]
    public void Options_MaxDegreeOfParallelism()
    {
        Assert.Equal(1, new BZip2CompressionOptions().MaxDegreeOfParallelism);
        Assert.Equal(-1, new BZip2CompressionOptions { MaxDegreeOfParallelism = -1 }.MaxDegreeOfParallelism);
        Assert.Throws<ArgumentOutOfRangeException>(() => new BZip2CompressionOptions { MaxDegreeOfParallelism = 0 });
        Assert.Throws<ArgumentOutOfRangeException>(() => new BZip2CompressionOptions { MaxDegreeOfParallelism = -2 });
    }

    [Fact]
    public void Documentation_Parallel()
    {
        #region BZip2Stream_Parallel
        var data = Encoding.UTF8.GetBytes(string.Concat(Enumerable.Repeat("Hello, bzip2!\n", 300_000)));
        var options = new BZip2CompressionOptions
        {
            MaxDegreeOfParallelism = -1, // One thread per processor
        };

        using var compressed = new MemoryStream();
        using (var bzip2 = new BZip2Stream(compressed, options, leaveOpen: true))
        {
            bzip2.Write(data);
        }
        #endregion

        Assert.Equal(data, Decompress(compressed.ToArray()));
    }

    [Fact]
    public void Documentation_Example()
    {
        #region BZip2Stream_RoundTrip
        var data = "Hello, bzip2! Hello, bzip2!"u8.ToArray();

        using var compressed = new MemoryStream();
        using (var bzip2 = new BZip2Stream(compressed, new BZip2CompressionOptions { BlockSize = 9 }, leaveOpen: true))
        {
            bzip2.Write(data);
        }

        compressed.Position = 0;
        using var decompress = new BZip2Stream(compressed, CompressionMode.Decompress);
        using var result = new MemoryStream();
        decompress.CopyTo(result);
        Assert.Equal(data, result.ToArray());
        #endregion
    }

    /// <summary>Creates a stream that throws on every synchronous call, and whose reads return at most <paramref name="maxReadLength"/> bytes.</summary>
    internal static Stream CreateAsyncOnlyReadStream(byte[] data, int maxReadLength) => CreateAsyncOnlyReadStream(new MemoryStream(data, writable: false), maxReadLength);

    internal static Stream CreateAsyncOnlyReadStream(Stream stream, int maxReadLength)
    {
        return new RestrictedStream(stream, new RestrictedStreamOptions { AllowReading = true, AllowAsynchronousCalls = true, MaxReadLength = maxReadLength });
    }

    internal static Stream CreateAsyncOnlyWriteStream(Stream output)
    {
        return new RestrictedStream(output, new RestrictedStreamOptions { AllowWriting = true, AllowAsynchronousCalls = true });
    }

    internal static async Task<byte[]> ReadAllAsync(Stream stream, int readSize = 4096)
    {
        using var output = new MemoryStream();
        var buffer = new byte[readSize];
        int read;
        while ((read = await stream.ReadAsync(buffer, TestContext.Current.CancellationToken)) > 0)
        {
            output.Write(buffer, 0, read);
        }

        return output.ToArray();
    }

    /// <summary>Checks that the data are read to their last byte when the connection stays open after the compressed data.</summary>
    internal static async Task AssertReadFromOpenConnectionAsync(byte[] compressed, byte[] expected, Func<Stream, Stream> createDecoder)
    {
        var pipe = new Pipe(new PipeOptions(pauseWriterThreshold: 0));
        await pipe.Writer.WriteAsync(compressed, TestContext.Current.CancellationToken);
        await using var connection = CreateAsyncOnlyReadStream(pipe.Reader.AsStream(), 0);
        await using var decoder = createDecoder(connection);
        var actual = new byte[expected.Length];
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(60));
        await decoder.ReadExactlyAsync(actual, timeout.Token);
        Assert.Equal(expected, actual);
    }

    /// <summary>Checks that a read that waits for the connection can be canceled, and that the next reads continue after it.</summary>
    internal static async Task AssertReadCanBeCanceledAsync(byte[] compressed, byte[] expected, Func<Stream, Stream> createDecoder)
    {
        var pipe = new Pipe(new PipeOptions(pauseWriterThreshold: 0));
        await using var connection = CreateAsyncOnlyReadStream(pipe.Reader.AsStream(), 0);
        await using var decoder = createDecoder(connection);
        var half = compressed.Length / 2;
        await pipe.Writer.WriteAsync(compressed.AsMemory(0, half), TestContext.Current.CancellationToken);
        using var output = new MemoryStream();
        using var cancellation = new CancellationTokenSource();
        var copy = decoder.CopyToAsync(output, cancellation.Token);
        Assert.False(copy.IsCompleted);
        await cancellation.CancelAsync();
        await Assert.ThrowsAsync<OperationCanceledException>(() => copy);

        await pipe.Writer.WriteAsync(compressed.AsMemory(half), TestContext.Current.CancellationToken);
        await pipe.Writer.CompleteAsync();
        await decoder.CopyToAsync(output, TestContext.Current.CancellationToken);
        Assert.Equal(expected, output.ToArray());
    }

    /// <summary>A stream whose write number <paramref name="failingWrite"/> (from 0) throws after it writes a part of the data.</summary>
    internal sealed class FailOnceStream(Stream output, int failingWrite) : Stream
    {
        private int _writes;

        public override bool CanRead => false;

        public override bool CanSeek => false;

        public override bool CanWrite => true;

        public override long Length => throw new NotSupportedException();

        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

        public override void Write(byte[] buffer, int offset, int count)
        {
            if (_writes++ == failingWrite)
            {
                output.Write(buffer, offset, count / 2);
                throw new IOException("The disk is full.");
            }

            output.Write(buffer, offset, count);
        }

        public override void Flush() => output.Flush();

        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                output.Dispose();
            }

            base.Dispose(disposing);
        }
    }

    /// <summary>A deterministic generator of test data (xorshift64*), the same on every platform and version of .NET.</summary>
    internal sealed class PseudoRandom(int seed)
    {
        private ulong _state = ((ulong)(uint)seed * 0x9E3779B97F4A7C15UL) | 1;

        public ulong NextUInt64()
        {
            _state ^= _state >> 12;
            _state ^= _state << 25;
            _state ^= _state >> 27;
            return _state * 0x2545F4914F6CDD1DUL;
        }

        public int Next(int maxValue) => (int)(NextUInt64() % (ulong)maxValue);

        public void NextBytes(Span<byte> buffer)
        {
            for (var i = 0; i < buffer.Length; i++)
            {
                buffer[i] = (byte)(NextUInt64() >> 56);
            }
        }
    }
}
