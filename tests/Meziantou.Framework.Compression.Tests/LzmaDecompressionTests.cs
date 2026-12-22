#pragma warning disable CA2000 // The decompression streams own their base stream
#pragma warning disable CA5394 // Reproducible test data, not a secret
using System.Buffers;
using System.Buffers.Binary;
using System.IO.Compression;
using System.IO.Hashing;
using System.Runtime.InteropServices;
using Meziantou.Framework.Compression.Internals.Filters;
using Meziantou.Framework.Compression.Internals.IO;
using Meziantou.Framework.Compression.Internals.Lzma;

namespace Meziantou.Framework.Compression.Tests;

/// <summary>The reads of <see cref="XzStream"/>, <see cref="LzmaStream"/> and <see cref="LZipStream"/>, which share their implementation, and the options of the decompression.</summary>
public sealed class LzmaDecompressionTests
{
    public static TheoryData<string> Files => ["xz-check-crc64.xz", "xz-check-sha256.xz", "xz-multiblock.xz", "xz-concatenated-padding.xz", "xz-filter-x86.xz", "xz-filter-arm64.xz", "xz-filter-ia64.xz", "xz-filter-delta.xz", "lzma-known-size.lzma", "lzma-unknown-size.lzma", "lzip-single.lz", "lzip-multimember.lz"];

    private static CancellationToken CancellationToken => TestContext.Current.CancellationToken;

    private static byte[] GetExpectedData(string file) => LzmaCodecTests.ReadTestData(file.Contains("filter", StringComparison.Ordinal) ? "filter-input.bin" : "sample.txt");

    private static Stream CreateDecompressor(string file, Stream stream)
    {
        return Path.GetExtension(file) switch
        {
            ".xz" => new XzStream(stream, CompressionMode.Decompress),
            ".lzma" => new LzmaStream(stream, CompressionMode.Decompress),
            _ => new LZipStream(stream, CompressionMode.Decompress),
        };
    }

    [Theory]
    [MemberData(nameof(Files))]
    public async Task ReadAsync_DoesNotReadTheBaseStreamSynchronously(string file)
    {
        var data = LzmaCodecTests.ReadTestData(file);
        foreach (var chunkSize in new[] { 1, 100, int.MaxValue })
        {
            await using var stream = CreateDecompressor(file, new ScriptedReadStream(data) { AsyncOnly = true, ChunkSize = chunkSize });
            Assert.Equal(GetExpectedData(file), await ScriptedReadStream.ReadAllAsync<NotImplementedException>(stream, 1000, CancellationToken));
        }
    }

    [Theory]
    [MemberData(nameof(Files))]
    public async Task ReadAsync_IncompressibleChunksLargerThanTheBuffer(string file)
    {
        var data = LzmaCodecTests.CreateRandom(300_000);
        using var compressed = new MemoryStream();
        using (Stream compressor = Path.GetExtension(file) switch
        {
            ".xz" => new XzStream(compressed, CompressionMode.Compress, leaveOpen: true),
            ".lzma" => new LzmaStream(compressed, CompressionMode.Compress, leaveOpen: true),
            _ => new LZipStream(compressed, CompressionMode.Compress, leaveOpen: true),
        })
        {
            compressor.Write(data);
        }

        await using var stream = CreateDecompressor(file, new ScriptedReadStream(compressed.ToArray()) { AsyncOnly = true, ChunkSize = 5000 });
        Assert.Equal(data, await ScriptedReadStream.ReadAllAsync<NotImplementedException>(stream, 100_000, CancellationToken));
    }

    [Theory]
    [MemberData(nameof(Files))]
    public async Task Read_AllTheDataOfAConnectionThatStaysOpen(string file)
    {
        var data = LzmaCodecTests.ReadTestData(file);
        var expected = GetExpectedData(file);
        foreach (var chunkSize in new[] { 1, 100, int.MaxValue })
        {
            foreach (var readSize in new[] { 100, 100_000 })
            {
                await using var asyncStream = CreateDecompressor(file, new ScriptedReadStream(data) { StaysOpen = true, ChunkSize = chunkSize });
                Assert.Equal(expected, await ReadAsync(asyncStream, expected.Length, readSize));

                using var syncStream = CreateDecompressor(file, new ScriptedReadStream(data) { StaysOpen = true, ChunkSize = chunkSize });
                Assert.Equal(expected, Read(syncStream, expected.Length, readSize));
            }
        }

        static async Task<byte[]> ReadAsync(Stream stream, int length, int readSize)
        {
            var result = new byte[length];
            var buffer = new byte[readSize];
            for (var position = 0; position < length;)
            {
                var read = await stream.ReadAsync(buffer, CancellationToken);
                buffer.AsSpan(0, read).CopyTo(result.AsSpan(position));
                position += read;
            }

            return result;
        }

        static byte[] Read(Stream stream, int length, int readSize)
        {
            var result = new byte[length];
            var buffer = new byte[readSize];
            for (var position = 0; position < length;)
            {
                var read = stream.Read(buffer);
                buffer.AsSpan(0, read).CopyTo(result.AsSpan(position));
                position += read;
            }

            return result;
        }
    }

    [Theory]
    [MemberData(nameof(Files))]
    public async Task Read_AfterAnIOExceptionOrACancellationOfTheBaseStream_Continues(string file)
    {
        var data = LzmaCodecTests.ReadTestData(file);
        await using (var stream = CreateDecompressor(file, CreateFailingStream(() => new IOException("Try again."))))
        {
            Assert.Equal(GetExpectedData(file), await ScriptedReadStream.ReadAllAsync<IOException>(stream, 1000, CancellationToken));
        }

        await using (var stream = CreateDecompressor(file, CreateFailingStream(() => new OperationCanceledException())))
        {
            Assert.Equal(GetExpectedData(file), await ScriptedReadStream.ReadAllAsync<OperationCanceledException>(stream, 1000, CancellationToken));
        }

        using var syncStream = CreateDecompressor(file, CreateFailingStream(() => new IOException("Try again.")));
        using var output = new MemoryStream();
        while (true)
        {
            try
            {
                syncStream.CopyTo(output);
                break;
            }
            catch (IOException)
            {
            }
        }

        Assert.Equal(GetExpectedData(file), output.ToArray());

        ScriptedReadStream CreateFailingStream(Func<Exception> createException)
        {
            return new ScriptedReadStream(data)
            {
                ChunkSize = 7,
                OnRead = index =>
                {
                    if (index % 2 == 1)
                        throw createException();
                },
            };
        }
    }

    [Theory]
    [InlineData("xz-corrupt-check.xz", -1)]
    [InlineData("xz-check-crc64.xz", 300)]
    [InlineData("xz-filter-x86.xz", 300)]
    [InlineData("lzip-corrupt-crc.lz", -1)]
    [InlineData("lzip-single.lz", 300)]
    [InlineData("lzma-corrupt.lzma", -1)]
    public async Task Read_AfterInvalidData_ThrowsTheSameException(string file, int corruptPosition)
    {
        var data = LzmaCodecTests.ReadTestData(file);
        if (corruptPosition >= 0)
        {
            data[corruptPosition] ^= 0x55;
        }

        using var stream = CreateDecompressor(file, new MemoryStream(data));
        var exception = Assert.Throws<InvalidDataException>(() => stream.CopyTo(Stream.Null));
        Assert.Equal(exception.Message, Assert.Throws<InvalidDataException>(() => stream.Read(new byte[10])).Message);
        Assert.Equal(exception.Message, Assert.Throws<InvalidDataException>(() => stream.ReadByte()).Message);
        Assert.Equal(exception.Message, (await Assert.ThrowsAsync<InvalidDataException>(() => stream.ReadAsync(new byte[10], CancellationToken).AsTask())).Message);
    }

    [Theory]
    [InlineData("xz-check-crc64.xz")]
    [InlineData("xz-filter-x86.xz")]
    [InlineData("lzma-known-size.lzma")]
    [InlineData("lzip-single.lz")]
    public async Task Dispose_DuringAPendingRead_DoesNotReturnTheBufferToThePool(string file)
    {
        var baseStream = new PendingReadStream();
        var stream = CreateDecompressor(file, baseStream);
        var read = stream.ReadAsync(new byte[100], CancellationToken).AsTask();
        await Assert.ThrowsAsync<InvalidOperationException>(() => stream.ReadAsync(new byte[100], CancellationToken).AsTask());
        Assert.Throws<InvalidOperationException>(() => stream.Read(new byte[100]));
        await stream.DisposeAsync();

        Assert.True(unsafe(MemoryMarshal.TryGetArray<byte>(baseStream.Buffer, out var pending)));
        var rented = Enumerable.Range(0, 64).Select(_ => ArrayPool<byte>.Shared.Rent(pending.Array!.Length)).ToArray();
        Assert.DoesNotContain(rented, array => ReferenceEquals(array, pending.Array));
        foreach (var array in rented)
        {
            ArrayPool<byte>.Shared.Return(array);
        }

        baseStream.Complete(LzmaCodecTests.ReadTestData(file));
        await Assert.ThrowsAsync<ObjectDisposedException>(() => read);
        await Assert.ThrowsAsync<ObjectDisposedException>(() => stream.ReadAsync(new byte[100], CancellationToken).AsTask());
    }

    [Fact]
    public async Task PrefetchingReadStream_DisposeDuringAPendingRead_DoesNotReturnTheBufferToThePool()
    {
        var baseStream = new PendingReadStream();
        var stream = new PrefetchingReadStream(baseStream);
        var read = stream.FillAsync(1, CancellationToken).AsTask();
        await stream.DisposeAsync();

        Assert.True(unsafe(MemoryMarshal.TryGetArray<byte>(baseStream.Buffer, out var pending)));
        var rented = Enumerable.Range(0, 64).Select(_ => ArrayPool<byte>.Shared.Rent(pending.Array!.Length)).ToArray();
        Assert.DoesNotContain(rented, array => ReferenceEquals(array, pending.Array));
        baseStream.Complete([1, 2, 3]);
        await Assert.ThrowsAsync<ObjectDisposedException>(() => read);
    }

    [Theory]
    [MemberData(nameof(Files))]
    public void MaxMemoryUsage(string file)
    {
        var data = LzmaCodecTests.ReadTestData(file);
        var expected = GetExpectedData(file);
        Assert.Equal(expected, LzmaCodecTests.ReadAll(Create(64 * 1024 * 1024)));

        // The dictionaries are larger than the data
        using var stream = Create(100);
        Assert.Contains("maximum memory usage", Assert.Throws<InvalidDataException>(() => stream.ReadByte()).Message, StringComparison.Ordinal);

        Stream Create(long maxMemoryUsage)
        {
            return Path.GetExtension(file) switch
            {
                ".xz" => new XzStream(new MemoryStream(data), new XzDecompressionOptions { MaxMemoryUsage = maxMemoryUsage }),
                ".lzma" => new LzmaStream(new MemoryStream(data), new LzmaDecompressionOptions { MaxMemoryUsage = maxMemoryUsage }),
                _ => new LZipStream(new MemoryStream(data), new LZipDecompressionOptions { MaxMemoryUsage = maxMemoryUsage }),
            };
        }
    }

    [Fact]
    public void Options_Validation()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new XzDecompressionOptions().MaxMemoryUsage = -1);
        Assert.Throws<ArgumentOutOfRangeException>(() => new LzmaDecompressionOptions().MaxMemoryUsage = -1);
        Assert.Throws<ArgumentOutOfRangeException>(() => new LZipDecompressionOptions().MaxMemoryUsage = -1);
        Assert.Throws<ArgumentOutOfRangeException>(() => new XzDecompressionOptions().MaxDegreeOfParallelism = 0);
        Assert.Throws<ArgumentOutOfRangeException>(() => new XzDecompressionOptions().MaxDegreeOfParallelism = -2);
        Assert.Throws<ArgumentNullException>(() => new XzStream(new MemoryStream(), (XzDecompressionOptions)null!));
        Assert.Throws<ArgumentNullException>(() => new LzmaStream(new MemoryStream(), (LzmaDecompressionOptions)null!));
        Assert.Throws<ArgumentNullException>(() => new LZipStream(new MemoryStream(), (LZipDecompressionOptions)null!));
        Assert.Throws<ArgumentNullException>(() => new XzStream(null!, new XzDecompressionOptions { EnableSeeking = true }));
        Assert.Throws<ArgumentException>(() => new XzStream(new ScriptedReadStream([]), new XzDecompressionOptions { EnableSeeking = true }));
        Assert.Equal(1, new XzDecompressionOptions().MaxDegreeOfParallelism);
        Assert.Equal(2L * 1024 * 1024 * 1024, new XzDecompressionOptions().MaxMemoryUsage);

        var output = new MemoryStream();
        new XzStream(output, new XzDecompressionOptions(), leaveOpen: true).Dispose();
        Assert.True(output.CanRead);
        new XzStream(output, new XzDecompressionOptions()).Dispose();
        Assert.False(output.CanRead);
    }

    [Theory]
    [InlineData(1 << 20, 1 << 20)]
    [InlineData((1 << 20) + 1, 1 << 20)]
    [InlineData((1 << 20) + (1 << 18), 1 << 20)]
    [InlineData(3 << 20, 3 << 20)]
    [InlineData((3 << 20) + (1 << 19), 3 << 20)]
    [InlineData(100_000, 100_000)]
    [InlineData(int.MaxValue, 3 << 20)]
    public void Window_IncludingTheOneItReplaces_IsNotLargerThanMaxMemoryUsage(int maxMemoryUsage, int dictionarySize)
    {
        using var decoder = new LzmaDecoder((uint)dictionarySize, maxOutputLength: -1, maxMemoryUsage);
        Assert.InRange(decoder.Window.Length, 1, maxMemoryUsage);
        var data = LzmaCodecTests.CreateRandom(dictionarySize);
        var position = 0;
        while (position < data.Length)
        {
            var count = Math.Min(decoder.WindowCapacity - decoder.WindowPosition, data.Length - position);
            decoder.AppendUncompressed(data.AsSpan(position, count));
            position += count;
            var previous = decoder.Window;
            decoder.MakeRoom();
            if (!ReferenceEquals(previous, decoder.Window))
            {
                Assert.InRange((long)previous.Length + decoder.Window.Length, 1, maxMemoryUsage);
                Assert.Equal(data.AsSpan(0, position).ToArray(), decoder.Window.AsSpan(0, position).ToArray());
            }
        }

        Assert.Equal(dictionarySize, decoder.WindowCapacity);
    }

    [Theory]
    [InlineData(uint.MaxValue)]
    [InlineData(1536u << 20)]
    public void Window_OfALargeDictionary_StartsSmallWithTheDefaultLimit(uint dictionarySize)
    {
        using var decoder = new LzmaDecoder(dictionarySize, maxOutputLength: -1, new XzDecompressionOptions().MaxMemoryUsage);
        Assert.Equal(1 << 16, decoder.WindowCapacity);
    }

    [Fact]
    public void OverlappingMatches_OfAllPeriods()
    {
        // The data is longer than the dictionary: the sources of the matches wrap around the end of the window
        var settings = LzmaEncoderSettings.FromPreset(1);
        settings.DictionarySize = 1 << 12;
        for (var period = 1; period <= 300; period++)
        {
            var pattern = LzmaCodecTests.CreateRandom(period, seed: period);
            var data = new byte[20_000 + period];
            for (var i = 0; i < data.Length; i++)
            {
                data[i] = pattern[i % period];
            }

            using var output = new MemoryStream();
            using (var encoder = new Lzma2EncoderStream(output, settings, leaveOpen: true))
            {
                encoder.Write(data);
            }

            output.Position = 0;
            using var decoder = new Lzma2DecoderStream(output, dictionaryProperty: 0, leaveOpen: true);
            Assert.Equal(data, LzmaCodecTests.ReadAll(decoder, readSize: 777));
        }
    }

    [Fact]
    public async Task RawDecoders_ReadAsync_DoesNotReadTheBaseStreamSynchronously()
    {
        var archive = LzmaCodecTests.ReadTestData("7z-bcj2.7z");
        byte[] properties = [0x5D, 0x00, 0x10, 0x00, 0x00];
        foreach (var chunkSize in new[] { 1, 3, 1000 })
        {
            var main = new LzmaDecoderStream(CreateStream(32, 2004), properties, 2396, leaveOpen: false);
            var call = new LzmaDecoderStream(CreateStream(2047, 15), properties, 12, leaveOpen: false);
            var jump = new LzmaDecoderStream(CreateStream(2062, 25), properties, 24, leaveOpen: false);
            await using var decoder = new Bcj2DecoderStream(main, call, jump, CreateStream(2036, 11), 2432, leaveOpen: false);
            Assert.Equal(LzmaCodecTests.ReadTestData("filter-input.bin"), await ScriptedReadStream.ReadAllAsync<IOException>(decoder, readSize: 50, CancellationToken));

            ScriptedReadStream CreateStream(int start, int length)
            {
                return new ScriptedReadStream(archive.AsSpan(start, length).ToArray())
                {
                    AsyncOnly = true,
                    ChunkSize = chunkSize,
                    OnRead = index =>
                    {
                        if (index % 3 == 1)
                            throw new IOException("Try again.");
                    },
                };
            }
        }

        await using var lzma2 = new Lzma2DecoderStream(new ScriptedReadStream(LzmaCodecTests.ReadTestData("7z-lzma2.7z").AsSpan(32, 1389).ToArray()) { AsyncOnly = true, ChunkSize = 10 }, 0x02, leaveOpen: false);
        Assert.Equal(LzmaCodecTests.ReadTestData("sample.txt"), await ScriptedReadStream.ReadAllAsync<IOException>(lzma2, readSize: 1000, CancellationToken));
    }

    [Theory]
    [InlineData("lzma-known-size.lzma")]
    [InlineData("lzma-unknown-size.lzma")]
    public async Task Lzma_TrailingData(string file)
    {
        var data = LzmaCodecTests.ReadTestData(file);
        var expected = LzmaCodecTests.ReadTestData("sample.txt");
        var options = new LzmaDecompressionOptions { ThrowOnTrailingData = true };
        Assert.Equal(expected, LzmaCodecTests.ReadAll(new LzmaStream(new MemoryStream([.. data, 1]), CompressionMode.Decompress)));
        Assert.Equal(expected, LzmaCodecTests.ReadAll(new LzmaStream(new MemoryStream(data), options)));

        var buffer = new byte[expected.Length];
        using var stream = new LzmaStream(new MemoryStream([.. data, 0]), options);
        stream.ReadExactly(buffer);
        Assert.Equal(expected, buffer);
        Assert.Throws<InvalidDataException>(() => stream.ReadByte());

        await using var asyncStream = new LzmaStream(new ScriptedReadStream([.. data, .. data]) { AsyncOnly = true, ChunkSize = 1 }, options);
        await asyncStream.ReadExactlyAsync(buffer, CancellationToken);
        await Assert.ThrowsAsync<InvalidDataException>(() => asyncStream.ReadAsync(buffer, CancellationToken).AsTask());
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1000)]
    public void Lzma_TrailingData_KnownSizeAndEndMarker(int length)
    {
        // The header declares the size of the data, and the data also have an end marker
        var data = LzmaCodecTests.CreateText(length);
        using var output = new MemoryStream();
        using (var stream = new LzmaStream(output, CompressionMode.Compress, leaveOpen: true))
        {
            stream.Write(data);
        }

        var compressed = output.ToArray();
        BinaryPrimitives.WriteInt64LittleEndian(compressed.AsSpan(5), length);
        var options = new LzmaDecompressionOptions { ThrowOnTrailingData = true };
        Assert.Equal(data, LzmaCodecTests.ReadAll(new LzmaStream(new MemoryStream(compressed), options)));
        Assert.Throws<InvalidDataException>(() => LzmaCodecTests.ReadAll(new LzmaStream(new MemoryStream([.. compressed, 0]), options)));

        // The data are longer than the declared size
        if (length > 0)
        {
            BinaryPrimitives.WriteInt64LittleEndian(compressed.AsSpan(5), length - 1);
            Assert.Equal(data[..^1], LzmaCodecTests.ReadAll(new LzmaStream(new MemoryStream(compressed), CompressionMode.Decompress)));
            Assert.Throws<InvalidDataException>(() => LzmaCodecTests.ReadAll(new LzmaStream(new MemoryStream(compressed), options)));
        }
    }

    [Fact]
    public void Xz_UnknownCheck()
    {
        // The type 2 is not assigned, and its size is the one of CRC32
        var data = LzmaCodecTests.ReadTestData("xz-check-crc32.xz");
        data[7] = 2;
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(8), Crc32.HashToUInt32(data.AsSpan(6, 2)));
        data[^3] = 2;
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(data.Length - 12), Crc32.HashToUInt32(data.AsSpan(data.Length - 8, 6)));

        var expected = LzmaCodecTests.ReadTestData("sample.txt");
        foreach (var enableSeeking in new[] { false, true })
        {
            Assert.Equal(expected, LzmaCodecTests.ReadAll(new XzStream(new MemoryStream(data), new XzDecompressionOptions { EnableSeeking = enableSeeking })));
            using var stream = new XzStream(new MemoryStream(data), new XzDecompressionOptions { EnableSeeking = enableSeeking, ThrowOnUnsupportedCheck = true });
            Assert.Throws<NotSupportedException>(() => stream.ReadByte());
        }

        var options = new XzDecompressionOptions { ThrowOnUnsupportedCheck = true };
        Assert.Equal(expected, LzmaCodecTests.ReadAll(new XzStream(new MemoryStream(LzmaCodecTests.ReadTestData("xz-check-none.xz")), options)));
    }

    /// <summary>Creates an XZ stream without check, whose blocks contain uncompressed LZMA2 chunks of the lengths.</summary>
    private static byte[] CreateXz(IEnumerable<int> lengths, Func<int, (ulong UnpaddedSize, ulong UncompressedSize), (ulong UnpaddedSize, ulong UncompressedSize)>? editRecord = null)
    {
        using var output = new MemoryStream();
        byte[] flags = [0, 0];
        output.Write([0xFD, .. "7zXZ"u8, 0, .. flags, .. Crc32.Hash(flags)]);
        byte[] blockHeader = [2, 0, 0x21, 1, 0, 0, 0, 0];
        blockHeader = [.. blockHeader, .. Crc32.Hash(blockHeader)];
        var records = new List<(ulong UnpaddedSize, ulong UncompressedSize)>();
        foreach (var length in lengths)
        {
            var start = output.Length;
            output.Write(blockHeader);
            if (length > 0)
            {
                output.Write([1, (byte)((length - 1) >> 8), (byte)(length - 1), .. new byte[length]]);
            }

            output.WriteByte(0);
            var record = ((ulong)(output.Length - start), (ulong)length);
            records.Add(editRecord?.Invoke(records.Count, record) ?? record);
            Pad(output);
        }

        using var index = new MemoryStream();
        index.WriteByte(0);
        WriteNumber((ulong)records.Count);
        foreach (var (unpaddedSize, uncompressedSize) in records)
        {
            WriteNumber(unpaddedSize);
            WriteNumber(uncompressedSize);
        }

        Pad(index);
        index.Write(Crc32.Hash(index.ToArray()));
        output.Write(index.ToArray());
        var footer = new byte[6];
        BinaryPrimitives.WriteUInt32LittleEndian(footer, (uint)(index.Length / 4) - 1);
        output.Write([.. Crc32.Hash(footer), .. footer, .. "YZ"u8]);
        return output.ToArray();

        void WriteNumber(ulong value)
        {
            var buffer = new byte[10];
            index.Write(buffer, 0, XzFormat.WriteVarInt(buffer, value));
        }

        static void Pad(MemoryStream stream)
        {
            while (stream.Length % 4 != 0)
            {
                stream.WriteByte(0);
            }
        }
    }

    [Fact]
    public void Xz_IndexMustDescribeTheBlocks()
    {
        int[] lengths = [10, 0, 20, 30, 0];
        Assert.Equal(new byte[60], Decompress(CreateXz(lengths)));
        Assert.Throws<InvalidDataException>(() => Decompress(CreateXz(lengths, (index, record) => index == 2 ? (record.UnpaddedSize, record.UncompressedSize + 1) : record)));
        Assert.Throws<InvalidDataException>(() => Decompress(CreateXz(lengths, (index, record) => index == 2 ? (record.UnpaddedSize + 1, record.UncompressedSize) : record)));

        // The sums are correct, and the records are not in the order of the blocks
        Assert.Throws<InvalidDataException>(() => Decompress(CreateXz(lengths, (index, record) => index switch
        {
            2 => (record.UnpaddedSize + 10, record.UncompressedSize + 10),
            3 => (record.UnpaddedSize - 10, record.UncompressedSize - 10),
            _ => record,
        })));

        static byte[] Decompress(byte[] data) => LzmaCodecTests.ReadAll(new XzStream(new MemoryStream(data), CompressionMode.Decompress));
    }

    [Fact]
    public async Task Xz_EmptyBlocks_CanBeCanceled()
    {
        var data = CreateXz(Enumerable.Repeat(0, 50_000));
        await using (var stream = new XzStream(new MemoryStream(data), CompressionMode.Decompress))
        {
            Assert.Equal(0, await stream.ReadAsync(new byte[1], CancellationToken));
        }

        using var cancellation = new CancellationTokenSource();
        var baseStream = new SynchronousCompletionStream(data)
        {
            OnRead = index =>
            {
                if (index == 2)
                {
                    cancellation.Cancel();
                }
            },
        };
        await using var canceled = new XzStream(baseStream, CompressionMode.Decompress);
        await Assert.ThrowsAsync<OperationCanceledException>(() => canceled.ReadAsync(new byte[1], cancellation.Token).AsTask());
        Assert.InRange(baseStream.Position, 1, data.Length / 2);
    }

    private static byte[] CompressXz(byte[] data, int blockSize, int maxDegreeOfParallelism, XzCheck check = XzCheck.Crc64)
    {
        using var output = new MemoryStream();
        using (var stream = new XzStream(output, new XzCompressionOptions { Preset = 1, DictionarySize = 1 << 16, BlockSize = blockSize, MaxDegreeOfParallelism = maxDegreeOfParallelism, Check = check }, leaveOpen: true))
        {
            stream.Write(data);
        }

        return output.ToArray();
    }

    [Theory]
    [InlineData(2, long.MaxValue)]
    [InlineData(-1, long.MaxValue)]
    [InlineData(100, long.MaxValue)]
    [InlineData(4, 400_000)] // 1 block at a time
    [InlineData(4, 150_000)] // The blocks are not decompressed by the thread pool
    public async Task Xz_Parallel(int maxDegreeOfParallelism, long maxMemoryUsage)
    {
        var data = LzmaCodecTests.CreateText(1_500_000);
        var options = new XzDecompressionOptions { MaxDegreeOfParallelism = maxDegreeOfParallelism, MaxMemoryUsage = maxMemoryUsage };

        // Blocks with their sizes, a stream without them, and an empty stream
        byte[] compressed = [.. CompressXz(data, 100_000, 2, XzCheck.Sha256), 0, 0, 0, 0, .. CompressXz(data[..250_000], 100_000, 1), .. CompressXz([], 100_000, 2), .. CompressXz(data[..350_000], 100_000, 2)];
        byte[] expected = [.. data, .. data[..250_000], .. data[..350_000]];
        Assert.Equal(expected, LzmaCodecTests.ReadAll(new XzStream(new MemoryStream(compressed), options), readSize: 70_000));

        await using var stream = new XzStream(new ScriptedReadStream(compressed) { AsyncOnly = true, ChunkSize = 40_000 }, options);
        Assert.Equal(expected, await ScriptedReadStream.ReadAllAsync<IOException>(stream, 70_000, CancellationToken));
    }

    [Theory]
    [MemberData(nameof(Files))]
    public void Xz_Parallel_Files(string file)
    {
        if (!file.EndsWith(".xz", StringComparison.Ordinal))
            return;

        using var stream = new XzStream(new MemoryStream(LzmaCodecTests.ReadTestData(file)), new XzDecompressionOptions { MaxDegreeOfParallelism = 3 });
        Assert.Equal(GetExpectedData(file), LzmaCodecTests.ReadAll(stream));
    }

    [Fact]
    public void Xz_Parallel_InvalidData_ReturnsTheDataBeforeTheFailure()
    {
        var data = LzmaCodecTests.CreateText(600_000);
        var compressed = CompressXz(data, 100_000, 2);
        for (var i = 0; i < 40; i++)
        {
            // Truncated data, then a corrupt byte
            var position = (int)((long)compressed.Length * i / 40);
            Check(compressed[..position]);
            var corrupt = compressed.ToArray();
            corrupt[position] ^= 0x20;
            Check(corrupt);
        }

        void Check(byte[] invalid)
        {
            var expected = Decompress(invalid, 1);
            var actual = Decompress(invalid, 4);
            Assert.Equal(expected.Error?.GetType(), actual.Error?.GetType());
            Assert.Equal(expected.Data.Length / 100_000, actual.Data.Length / 100_000);
            Assert.True(data.AsSpan().StartsWith(actual.Data) || expected.Data.AsSpan().SequenceEqual(actual.Data));
        }

        static (byte[] Data, Exception? Error) Decompress(byte[] compressed, int maxDegreeOfParallelism)
        {
            using var output = new MemoryStream();
            using var stream = new XzStream(new MemoryStream(compressed), new XzDecompressionOptions { MaxDegreeOfParallelism = maxDegreeOfParallelism });
            try
            {
                stream.CopyTo(output, 1000);
                return (output.ToArray(), null);
            }
            catch (Exception ex) when (ex is InvalidDataException or NotSupportedException)
            {
                Assert.Equal(ex.Message, Assert.ThrowsAny<Exception>(() => stream.ReadByte()).Message);
                return (output.ToArray(), ex);
            }
        }
    }

    [Fact]
    public async Task Xz_Parallel_ConnectionThatStaysOpen_AndDispose()
    {
        var data = LzmaCodecTests.CreateText(600_000);
        var compressed = CompressXz(data, 100_000, 2);
        var options = new XzDecompressionOptions { MaxDegreeOfParallelism = 16 };
        await using (var stream = new XzStream(new ScriptedReadStream(compressed) { StaysOpen = true }, options))
        {
            var result = new byte[data.Length];
            await stream.ReadExactlyAsync(result, CancellationToken);
            Assert.Equal(data, result);
        }

        // The other blocks are still in memory
        using var partial = new XzStream(new MemoryStream(compressed), options);
        Assert.Equal(data[0], partial.ReadByte());
        partial.Dispose();
        Assert.Throws<ObjectDisposedException>(() => partial.ReadByte());
    }

    [Fact]
    public async Task Xz_Seek()
    {
        var data = LzmaCodecTests.CreateText(300_000);

        // Streams with other checks, block sizes and stream padding, after 10 bytes that are not XZ data
        byte[] compressed =
        [
            .. new byte[10],
            .. CompressXz(data[..100_000], 7000, 1, XzCheck.Sha256),
            .. new byte[2000],
            .. CompressXz([], 7000, 1),
            .. CompressXz(data[100_000..250_000], 40_000, 2, XzCheck.None),
            .. CompressXz(data[250_000..], 0, 1),
            0, 0, 0, 0,
        ];

        using var stream = new XzStream(CreateBaseStream(asyncOnly: false), new XzDecompressionOptions { EnableSeeking = true });
        Assert.True(stream.CanSeek);
        Assert.Equal(data.Length, stream.Length);
        Assert.Equal(0, stream.Position);
        await using var asyncStream = new XzStream(CreateBaseStream(asyncOnly: true), new XzDecompressionOptions { EnableSeeking = true });

        var random = new Random(42);
        for (var i = 0; i < 200; i++)
        {
            var position = random.Next(data.Length + 1);
            var length = random.Next(1, 20_000);
            var expected = data.AsSpan(position, Math.Min(length, data.Length - position)).ToArray();
            var buffer = new byte[length];
            Assert.Equal(position, stream.Seek(position, SeekOrigin.Begin));
            Assert.Equal(expected.Length, stream.ReadAtLeast(buffer, length, throwOnEndOfStream: false));
            Assert.Equal(expected, buffer[..expected.Length]);
            Assert.Equal(position + expected.Length, stream.Position);

            asyncStream.Position = position;
            Assert.Equal(expected.Length, await asyncStream.ReadAtLeastAsync(buffer, length, throwOnEndOfStream: false, CancellationToken));
            Assert.Equal(expected, buffer[..expected.Length]);
        }

        stream.Position = 0;
        Assert.Equal(data, LzmaCodecTests.ReadAll(stream));
        Assert.Equal(data.Length - 5, stream.Seek(-5, SeekOrigin.End));
        Assert.Equal(data.Length - 2, stream.Seek(3, SeekOrigin.Current));
        Assert.Equal(data[^2], stream.ReadByte());
        Assert.Equal(data[^1], stream.ReadByte());
        Assert.Equal(-1, stream.ReadByte());
        stream.Position = data.Length + 10;
        Assert.Equal(-1, stream.ReadByte());
        Assert.Throws<IOException>(() => stream.Seek(-1, SeekOrigin.Begin));
        Assert.Throws<ArgumentOutOfRangeException>(() => stream.Position = -1);

        ScriptedReadStream CreateBaseStream(bool asyncOnly) => new(compressed) { Seekable = true, AsyncOnly = asyncOnly, ChunkSize = 5000, Position = 10 };
    }

    [Theory]
    [MemberData(nameof(Files))]
    public void Xz_Seek_Files(string file)
    {
        if (!file.EndsWith(".xz", StringComparison.Ordinal))
            return;

        using var stream = new XzStream(new MemoryStream(LzmaCodecTests.ReadTestData(file)), new XzDecompressionOptions { EnableSeeking = true });
        var expected = GetExpectedData(file);
        Assert.Equal(expected, LzmaCodecTests.ReadAll(stream));
        stream.Position = expected.Length / 2;
        Assert.Equal(expected[(expected.Length / 2)..], LzmaCodecTests.ReadAll(stream));
    }

    [Fact]
    public void Xz_Seek_CorruptBlock_DoesNotPreventToReadTheOthers()
    {
        var data = LzmaCodecTests.CreateText(50_000);
        var compressed = CompressXz(data, 10_000, 1);

        // The check of the first block is before the header of the second one
        var secondBlock = compressed.AsSpan(20).IndexOf(compressed.AsSpan(12, 8)) + 20;
        compressed[secondBlock - 1] ^= 1;
        using var stream = new XzStream(new MemoryStream(compressed), new XzDecompressionOptions { EnableSeeking = true });
        var buffer = new byte[10_000];
        for (var i = 0; i < 2; i++)
        {
            stream.Position = 0;
            stream.ReadExactly(buffer);
            Assert.Throws<InvalidDataException>(() => stream.ReadByte());

            stream.Position = 20_000;
            stream.ReadExactly(buffer);
            Assert.Equal(data[20_000..30_000], buffer);
        }
    }

    [Fact]
    public void Xz_Seek_InvalidIndex()
    {
        int[] lengths = [10, 0, 20, 30, 0];
        Assert.Equal(new byte[60], Decompress(CreateXz(lengths)));
        Assert.Throws<InvalidDataException>(() => Decompress([]));
        Assert.Throws<InvalidDataException>(() => Decompress(new byte[8]));
        Assert.Throws<InvalidDataException>(() => Decompress([.. new byte[8], .. CreateXz(lengths)]));
        Assert.Throws<InvalidDataException>(() => Decompress([.. CreateXz(lengths), 0]));
        Assert.Throws<InvalidDataException>(() => Decompress([.. CreateXz(lengths), 1, 2, 3, 4]));
        Assert.Throws<InvalidDataException>(() => Decompress(CreateXz(lengths)[4..]));
        Assert.Throws<InvalidDataException>(() => Decompress(CreateXz(lengths, (_, record) => (record.UnpaddedSize, record.UncompressedSize + 1))));
        Assert.Throws<InvalidDataException>(() => Decompress(CreateXz(lengths, (_, record) => (record.UnpaddedSize, Math.Max(record.UncompressedSize, 1) - 1))));
        Assert.Throws<InvalidDataException>(() => Decompress(CreateXz(lengths, (_, record) => (record.UnpaddedSize + 4, record.UncompressedSize))));
        Assert.Throws<InvalidDataException>(() => Decompress(CreateXz(lengths, (_, record) => (record.UnpaddedSize, long.MaxValue))));
        Assert.Throws<InvalidDataException>(() => Decompress(CreateXz(Enumerable.Repeat(1, 1000)), maxMemoryUsage: 5000));

        static byte[] Decompress(byte[] data, long maxMemoryUsage = 1 << 20)
        {
            using var stream = new XzStream(new MemoryStream(data), new XzDecompressionOptions { EnableSeeking = true, MaxMemoryUsage = maxMemoryUsage });
            return LzmaCodecTests.ReadAll(stream);
        }
    }

    [Fact]
    public void Xz_Seek_Example()
    {
        #region XzStream_Seek
        var data = new byte[5_000_000];
        Random.Shared.NextBytes(data);

        using var compressed = new MemoryStream();
        using (var xz = new XzStream(compressed, new XzCompressionOptions { Preset = 1, BlockSize = 1024 * 1024 }, leaveOpen: true))
        {
            xz.Write(data);
        }

        compressed.Position = 0;
        using var decompress = new XzStream(compressed, new XzDecompressionOptions { EnableSeeking = true });
        Assert.Equal(data.Length, decompress.Length);

        // Only the block of 1 MiB that contains the position is decompressed
        decompress.Position = 4_000_000;
        Assert.Equal(data[4_000_000], decompress.ReadByte());
        #endregion
    }

    /// <summary>A stream whose asynchronous reads complete synchronously.</summary>
    private sealed class SynchronousCompletionStream(byte[] data) : MemoryStream(data)
    {
        private int _count;

        public Action<int>? OnRead { get; set; }

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            OnRead?.Invoke(_count++);
            return new ValueTask<int>(Read(buffer.Span));
        }
    }

    /// <summary>A stream whose asynchronous read completes when the test decides.</summary>
    private sealed class PendingReadStream : MemoryStream
    {
        private readonly TaskCompletionSource<int> _completion = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Memory<byte> Buffer { get; private set; }

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            Buffer = buffer;
            return new ValueTask<int>(_completion.Task);
        }

        public void Complete(byte[] data)
        {
            data.CopyTo(Buffer);
            _completion.SetResult(data.Length);
        }
    }
}
