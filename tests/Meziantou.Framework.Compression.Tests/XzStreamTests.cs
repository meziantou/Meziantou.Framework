using System.IO.Compression;
using System.Text;

namespace Meziantou.Framework.Compression.Tests;

public sealed class XzStreamTests
{
    public static TheoryData<int, int, XzCheck> RoundTripCases
    {
        get
        {
            var data = new TheoryData<int, int, XzCheck>();
            foreach (var preset in new[] { 0, 3, 6, 9 })
            {
                foreach (var size in new[] { 0, 1, 1000, 100_000 })
                {
                    data.Add(preset, size, (XzCheck)((preset + size) % 4));
                }
            }

            return data;
        }
    }

    private static byte[] Decompress(byte[] data, int readSize = 81920)
    {
        using var stream = new XzStream(new MemoryStream(data), CompressionMode.Decompress);
        return LzmaCodecTests.ReadAll(stream, readSize);
    }

    private static byte[] Compress(byte[] data, XzCompressionOptions options, int writeSize = int.MaxValue)
    {
        using var output = new MemoryStream();
        using (var stream = new XzStream(output, options, leaveOpen: true))
        {
            for (var i = 0; i < data.Length; i += writeSize)
            {
                stream.Write(data, i, Math.Min(writeSize, data.Length - i));
            }
        }

        return output.ToArray();
    }

    [Fact]
    public void RoundTrip_NonSeekableStreams()
    {
        var data = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "TestData", "BZip2", "sample.txt"));
        using var output = new MemoryStream();
        using (var stream = new XzStream(ZipTestData.CreateNonSeekableWriteStream(output), new XzCompressionOptions { Preset = 1 }))
        {
            stream.Write(data);
        }

        using var decompress = new XzStream(ZipTestData.CreateForwardOnlyStream(output.ToArray(), 1), CompressionMode.Decompress);
        Assert.Equal(data, LzmaCodecTests.ReadAll(decompress, 1000));
    }

    [Theory]
    [InlineData("xz-check-none.xz")]
    [InlineData("xz-check-crc32.xz")]
    [InlineData("xz-check-crc64.xz")]
    [InlineData("xz-check-sha256.xz")]
    [InlineData("xz-multiblock.xz")]
    [InlineData("xz-concatenated-padding.xz")]
    public void Decompress_Files(string name)
    {
        var expected = LzmaCodecTests.ReadTestData("sample.txt");
        var data = LzmaCodecTests.ReadTestData(name);
        Assert.Equal(expected, Decompress(data));
        Assert.Equal(expected, Decompress(data, readSize: 1));
    }

    [Fact]
    public void Decompress_Empty()
    {
        Assert.Empty(Decompress(LzmaCodecTests.ReadTestData("xz-empty.xz")));
    }

    [Fact]
    public void Decompress_CorruptCheck()
    {
        var exception = Assert.Throws<InvalidDataException>(() => Decompress(LzmaCodecTests.ReadTestData("xz-corrupt-check.xz")));
        Assert.Contains("check", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Decompress_Truncated()
    {
        var data = LzmaCodecTests.ReadTestData("xz-check-crc64.xz");
        foreach (var length in new[] { 0, 5, 12, 20, 100, data.Length - 13, data.Length - 1 })
        {
            Assert.Throws<InvalidDataException>(() => Decompress(data[..length]));
        }
    }

    [Fact]
    public void Decompress_InvalidData()
    {
        var data = LzmaCodecTests.ReadTestData("xz-check-crc64.xz");

        // Not the magic bytes
        Assert.Throws<InvalidDataException>(() => Decompress([.. "not xz data"u8]));

        // Stream padding that is not a multiple of 4 bytes, and data after the stream
        Assert.Throws<InvalidDataException>(() => Decompress([.. data, 0, 0]));
        Assert.Throws<InvalidDataException>(() => Decompress([.. data, 1, 2, 3, 4]));

        // Each byte of the headers, the index and the footer is protected
        foreach (var position in new[] { 7, 8, 13, 14, data.Length - 30, data.Length - 10, data.Length - 3 })
        {
            var corrupt = data.ToArray();
            corrupt[position] ^= 0x10;
            Assert.Throws<InvalidDataException>(() => Decompress(corrupt));
        }
    }

    [Theory]
    [MemberData(nameof(RoundTripCases))]
    public void RoundTrip(int preset, int size, XzCheck check)
    {
        var data = LzmaCodecTests.CreateText(size, seed: size);
        var compressed = Compress(data, new XzCompressionOptions { Preset = preset, Check = check });
        Assert.Equal(data, Decompress(compressed));
    }

    [Fact]
    public void RoundTrip_Blocks()
    {
        var data = LzmaCodecTests.CreateText(100_000);
        var compressed = Compress(data, new XzCompressionOptions { Preset = 1, BlockSize = 30_000, Check = XzCheck.Sha256 }, writeSize: 7777);
        Assert.Equal(data, Decompress(compressed, readSize: 1));
    }

    [Theory]
    [InlineData(0, XzCheck.None, 0)]
    [InlineData(1, XzCheck.Crc32, 30_000)]
    [InlineData(4, XzCheck.Crc64, 30_000)]
    [InlineData(6, XzCheck.Sha256, 300_000)]
    public void RoundTrip_Parallel(int preset, XzCheck check, long blockSize)
    {
        var data = LzmaCodecTests.CreateText(1_000_000);
        var options = new XzCompressionOptions { Preset = preset, Check = check, BlockSize = blockSize, MaxDegreeOfParallelism = -1 };
        var compressed = Compress(data, options, writeSize: 7777);
        Assert.Equal(data, Decompress(compressed));

        options.MaxDegreeOfParallelism = 2;
        Assert.Equal(compressed, Compress(data, options));
    }

    [Fact]
    public void Parallel_Empty()
    {
        Assert.Equal(Compress([], new XzCompressionOptions()), Compress([], new XzCompressionOptions { MaxDegreeOfParallelism = 4 }));
    }

    [Fact]
    public async Task Parallel_Flush()
    {
        var data = LzmaCodecTests.CreateText(100_000);
        using var output = new MemoryStream();
        await using (var stream = new XzStream(output, new XzCompressionOptions { MaxDegreeOfParallelism = 4, BlockSize = 30_000 }, leaveOpen: true))
        {
            await stream.FlushAsync();
            await stream.WriteAsync(data.AsMemory(0, 50_000));
            await stream.FlushAsync();

            await using (var partial = new XzStream(new MemoryStream(output.ToArray()), CompressionMode.Decompress))
            {
                var buffer = new byte[50_000];
                await partial.ReadExactlyAsync(buffer);
                Assert.Equal(data.AsSpan(0, 50_000).ToArray(), buffer);
            }

            await stream.WriteAsync(data.AsMemory(50_000));
        }

        Assert.Equal(data, Decompress(output.ToArray()));
    }

    [Fact]
    public void RoundTrip_ExtremeAndDictionarySize()
    {
        var data = LzmaCodecTests.CreateText(100_000);
        var compressed = Compress(data, new XzCompressionOptions { Preset = 9, Extreme = true, DictionarySize = 1 << 16 });
        Assert.Equal(data, Decompress(compressed));
    }

    [Fact]
    public void RoundTrip_Incompressible()
    {
        var data = LzmaCodecTests.CreateRandom(200_000);
        var compressed = Compress(data, new XzCompressionOptions());
        Assert.InRange(compressed.Length, data.Length, data.Length + 100);
        Assert.Equal(data, Decompress(compressed));
    }

    [Fact]
    public void CompressionLevel_RoundTrip()
    {
        var data = LzmaCodecTests.CreateText(10_000);
        foreach (var level in Enum.GetValues<CompressionLevel>())
        {
            using var output = new MemoryStream();
            using (var stream = new XzStream(output, level, leaveOpen: true))
            {
                stream.Write(data);
            }

            Assert.Equal(data, Decompress(output.ToArray()));
        }
    }

    [Fact]
    public async Task Async_RoundTrip()
    {
        var data = LzmaCodecTests.CreateText(100_000);
        using var output = new MemoryStream();
        await using (var stream = new XzStream(output, CompressionMode.Compress, leaveOpen: true))
        {
            await stream.WriteAsync(data.AsMemory(0, 50_000));
            await stream.WriteAsync(data.AsMemory(50_000));
        }

        output.Position = 0;
        await using var decompress = new XzStream(output, CompressionMode.Decompress);
        using var result = new MemoryStream();
        await decompress.CopyToAsync(result);
        Assert.Equal(data, result.ToArray());
    }

    [Fact]
    public void Flush_MakesTheDataDecodable()
    {
        var data = LzmaCodecTests.CreateText(10_000);
        using var output = new MemoryStream();
        using var stream = new XzStream(output, CompressionMode.Compress, leaveOpen: true);
        stream.Write(data);
        stream.Flush();

        using var decompress = new XzStream(new MemoryStream(output.ToArray()), CompressionMode.Decompress);
        var buffer = new byte[data.Length];
        decompress.ReadExactly(buffer);
        Assert.Equal(data, buffer);
    }

    [Fact]
    public void Flush_InputWhoseLastPositionsAreNotSorted()
    {
        using var output = new MemoryStream();
        using (var stream = new XzStream(output, new XzCompressionOptions { Preset = 6, DictionarySize = 4096 }, leaveOpen: true))
        {
            stream.Write("abbbbbabaabbbbbb"u8);
            stream.Flush();
            stream.Write("abbbbabbababb"u8);
        }

        Assert.Equal("abbbbbabaabbbbbbabbbbabbababb"u8.ToArray(), Decompress(output.ToArray()));
    }

    [Theory]
    [InlineData(1, 1)]
    [InlineData(4, 1)]
    [InlineData(6, 1)]
    [InlineData(6, 3)]
    [InlineData(9, 1)]
    public void Flush_LowEntropyData(int preset, int maxDegreeOfParallelism)
    {
        for (var seed = 0; seed < 10; seed++)
        {
            var data = LzmaCodecTests.CreateLowEntropyData(20_000, seed);
            var options = new XzCompressionOptions { Preset = preset, DictionarySize = 1 << 20, BlockSize = seed * 2000, MaxDegreeOfParallelism = maxDegreeOfParallelism, Extreme = seed % 2 == 0 };
            using var output = new MemoryStream();
            using (var stream = new XzStream(output, options, leaveOpen: true))
            {
                LzmaCodecTests.WriteWithFlushes(stream, data, maxInterval: 500, seed, stream.Flush);
            }

            Assert.Equal(data, Decompress(output.ToArray()));
        }
    }

    [Theory]
    [InlineData(1, 0)]
    [InlineData(1, 30_001)]
    [InlineData(4, 30_001)]
    public void Filters_RoundTrip(int maxDegreeOfParallelism, long blockSize)
    {
        byte[] data = [.. LzmaCodecTests.ReadTestData("filter-input.bin"), .. LzmaCodecTests.CreateText(100_000), .. LzmaCodecTests.ReadTestData("filter-input.bin")];
        IReadOnlyList<XzFilter>[] filters = [[], [XzFilter.X86], [XzFilter.Delta(256)], [XzFilter.Arm64, XzFilter.Delta(4)], [XzFilter.Delta(2), XzFilter.RiscV, XzFilter.X86]];
        foreach (var filter in filters)
        {
            var options = new XzCompressionOptions { Preset = 1, Filters = filter, MaxDegreeOfParallelism = maxDegreeOfParallelism, BlockSize = blockSize };
            Assert.Equal(data, Decompress(Compress(data, options, writeSize: 7777)));
            Assert.Empty(Decompress(Compress([], options)));
        }
    }

    [Fact]
    public void Filters_Flush()
    {
        // The branch filters keep the last bytes until they know the rest of the instruction: the data is written as a block
        var data = LzmaCodecTests.ReadTestData("filter-input.bin");
        IReadOnlyList<XzFilter>[] filters = [[XzFilter.X86], [XzFilter.IA64], [XzFilter.Delta(4)], [XzFilter.Delta(4), XzFilter.Arm]];
        foreach (var filter in filters)
        {
            using var output = new MemoryStream();
            using (var stream = new XzStream(output, new XzCompressionOptions { Filters = filter }, leaveOpen: true))
            {
                for (var i = 0; i < data.Length; i += 333)
                {
                    var count = Math.Min(333, data.Length - i);
                    stream.Write(data, i, count);
                    stream.Flush();

                    using var partial = new XzStream(new MemoryStream(output.ToArray()), CompressionMode.Decompress);
                    var buffer = new byte[i + count];
                    partial.ReadExactly(buffer);
                    Assert.Equal(data.AsSpan(0, i + count), buffer);
                }

                stream.Flush();
            }

            Assert.Equal(data, Decompress(output.ToArray()));
        }
    }

    [Fact]
    public void Filters_ImproveTheCompression()
    {
        #region XzStream_Filters
        // 16-bit samples: a value is close to the previous one, 2 bytes before
        var samples = new byte[20_000];
        for (var i = 0; i < samples.Length; i += 2)
        {
            BitConverter.TryWriteBytes(samples.AsSpan(i), (short)(10_000 * Math.Sin(i / 1000.0)));
        }

        var options = new XzCompressionOptions { Filters = [XzFilter.Delta(2)] };
        using var compressed = new MemoryStream();
        using (var xz = new XzStream(compressed, options, leaveOpen: true))
        {
            xz.Write(samples);
        }
        #endregion

        Assert.Equal(samples, Decompress(compressed.ToArray()));
        Assert.InRange(compressed.Length, 1, Compress(samples, new XzCompressionOptions()).Length / 2);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(4)]
    public async Task Async_BaseStreamWithoutSynchronousCalls(int maxDegreeOfParallelism)
    {
        var data = LzmaCodecTests.CreateRandom(300_000);
        using var output = new MemoryStream();
        await using (var stream = new XzStream(LzmaCodecTests.CreateAsyncOnlyWriteStream(output), new XzCompressionOptions { BlockSize = 70_000, MaxDegreeOfParallelism = maxDegreeOfParallelism }))
        {
            Assert.Equal(0, output.Length);
            await stream.FlushAsync();
            Assert.Equal(12, output.Length);
            await stream.WriteAsync(data.AsMemory(0, 200_000));
            await stream.FlushAsync();
            Assert.InRange(output.Length, 200_000, data.Length);
            await stream.WriteAsync(data.AsMemory(200_000));
        }

        Assert.Equal(data, Decompress(output.ToArray()));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(4)]
    public void LargeWrite_IsCopiedToTheBaseStreamByParts(int maxDegreeOfParallelism)
    {
        var data = LzmaCodecTests.CreateRandom(10_000_000);
        using var output = new LzmaCodecTests.MaxWriteLengthStream();
        using (var stream = new XzStream(output, new XzCompressionOptions { Preset = 0, BlockSize = 500_000, MaxDegreeOfParallelism = maxDegreeOfParallelism }, leaveOpen: true))
        {
            stream.Write(data);
        }

        Assert.InRange(output.MaxWriteLength, 1, 1 << 20);
        Assert.Equal(data, Decompress(output.ToArray()));
    }

    [Theory]
    [InlineData(1, false)]
    [InlineData(1, true)]
    [InlineData(4, false)]
    [InlineData(4, true)]
    public async Task FailedWrite_DoesNotCompleteTheData(int maxDegreeOfParallelism, bool async)
    {
        // The base stream works again after the error: the data must not look complete. Up to 16 compressed blocks wait for a
        // slower one with 4 threads: there are enough blocks for the write that fails to be in the first call
        var data = LzmaCodecTests.CreateRandom(2_500_000);
        using var output = new FailingOnceStream(failingWrite: 3);
        var stream = new XzStream(output, new XzCompressionOptions { Preset = 0, BlockSize = 100_000, MaxDegreeOfParallelism = maxDegreeOfParallelism }, leaveOpen: true);
        if (async)
        {
            await Assert.ThrowsAsync<UnauthorizedAccessException>(async () => await stream.WriteAsync(data));
            await Assert.ThrowsAsync<IOException>(async () => await stream.WriteAsync(data));
            await Assert.ThrowsAsync<IOException>(() => stream.FlushAsync());
            await stream.DisposeAsync();
        }
        else
        {
            Assert.Throws<UnauthorizedAccessException>(() => stream.Write(data));
            Assert.Throws<IOException>(() => stream.Write(data));
            Assert.Throws<IOException>(() => stream.Flush());
            stream.Dispose();
        }

        Assert.Throws<InvalidDataException>(() => Decompress(output.ToArray()));
    }

    [Fact]
    public async Task CanceledWrite()
    {
        using var output = new MemoryStream();
        await using (var stream = new XzStream(output, CompressionMode.Compress, leaveOpen: true))
        {
            // A write that does not start does not change the data
            await stream.WriteAsync(new byte[10]);
            await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await stream.WriteAsync(new byte[10], new CancellationToken(canceled: true)));
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => stream.FlushAsync(new CancellationToken(canceled: true)));
        }

        Assert.Equal(new byte[10], Decompress(output.ToArray()));
    }

    /// <summary>A stream one of whose writes fails.</summary>
    private sealed class FailingOnceStream(int failingWrite) : MemoryStream
    {
        private int _writes;

        private void CountWrite()
        {
            if (++_writes == failingWrite)
                throw new UnauthorizedAccessException();
        }

        public override void Write(byte[] buffer, int offset, int count)
        {
            CountWrite();
            base.Write(buffer, offset, count);
        }

        public override void Write(ReadOnlySpan<byte> buffer)
        {
            CountWrite();
            base.Write(buffer);
        }

        public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            await Task.Yield();
            Write(buffer.Span);
        }
    }

    [Fact]
    public void StreamProperties()
    {
        using var output = new MemoryStream();
        using (var stream = new XzStream(output, CompressionMode.Compress, leaveOpen: true))
        {
            Assert.Same(output, stream.BaseStream);
            Assert.True(stream.CanWrite);
            Assert.False(stream.CanRead);
            Assert.False(stream.CanSeek);
            Assert.Throws<NotSupportedException>(() => stream.Read(new byte[1]));
            Assert.Throws<NotSupportedException>(() => stream.Length);
        }

        Assert.True(output.CanRead);
        using var decompress = new XzStream(new MemoryStream(output.ToArray()), CompressionMode.Decompress);
        Assert.True(decompress.CanRead);
        Assert.False(decompress.CanWrite);
        Assert.Throws<NotSupportedException>(() => decompress.Write(new byte[1]));
        Assert.Equal(-1, decompress.ReadByte());
    }

    [Fact]
    public void LeaveOpen()
    {
        var output = new MemoryStream();
        new XzStream(output, CompressionMode.Compress).Dispose();
        Assert.False(output.CanRead);
    }

    [Fact]
    public void Options_Validation()
    {
        var options = new XzCompressionOptions();
        Assert.Throws<ArgumentOutOfRangeException>(() => options.Preset = 10);
        Assert.Throws<ArgumentOutOfRangeException>(() => options.Preset = -1);
        Assert.Throws<ArgumentOutOfRangeException>(() => options.DictionarySize = 4095);
        Assert.Throws<ArgumentOutOfRangeException>(() => options.BlockSize = -1);
        Assert.Throws<ArgumentOutOfRangeException>(() => options.Check = (XzCheck)42);
        Assert.Throws<ArgumentOutOfRangeException>(() => options.MaxDegreeOfParallelism = 0);
        Assert.Throws<ArgumentOutOfRangeException>(() => options.MaxDegreeOfParallelism = -2);
        Assert.Throws<ArgumentNullException>(() => options.Filters = null!);
        Assert.Throws<ArgumentException>(() => options.Filters = [null!]);
        Assert.Throws<ArgumentException>(() => options.Filters = [XzFilter.X86, XzFilter.X86, XzFilter.X86, XzFilter.X86]);
        Assert.Empty(options.Filters);
        Assert.Equal(1, options.MaxDegreeOfParallelism);
        Assert.Equal(6, options.Preset);
        Assert.Equal(XzCheck.Crc64, options.Check);
        Assert.Throws<ArgumentNullException>(() => new XzStream(new MemoryStream(), (XzCompressionOptions)null!));
        Assert.Throws<ArgumentOutOfRangeException>(() => new XzStream(new MemoryStream(), (CompressionMode)42));
    }

    [Fact]
    public void Compress_ParallelExample()
    {
        #region XzStream_Parallel
        var data = Encoding.UTF8.GetBytes(string.Concat(Enumerable.Repeat("Hello, XZ!\n", 300_000)));
        var options = new XzCompressionOptions
        {
            MaxDegreeOfParallelism = -1, // One thread per processor
            BlockSize = 1024 * 1024, // Each block of 1 MiB can be compressed on its own thread
        };

        using var compressed = new MemoryStream();
        using (var xz = new XzStream(compressed, options, leaveOpen: true))
        {
            xz.Write(data);
        }
        #endregion

        Assert.Equal(data, Decompress(compressed.ToArray()));
    }

    [Fact]
    public void Compress_Example()
    {
        #region XzStream_RoundTrip
        var data = "Hello, XZ! Hello, XZ! Hello, XZ!"u8.ToArray();

        using var compressed = new MemoryStream();
        using (var xz = new XzStream(compressed, new XzCompressionOptions { Preset = 9, Check = XzCheck.Sha256 }, leaveOpen: true))
        {
            xz.Write(data);
        }

        compressed.Position = 0;
        using var decompress = new XzStream(compressed, CompressionMode.Decompress);
        using var result = new MemoryStream();
        decompress.CopyTo(result);
        Assert.Equal(data, result.ToArray());
        #endregion
    }
}
