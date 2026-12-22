#if NET11_0_OR_GREATER
using System.Buffers;
#endif
using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using Meziantou.Framework.Compression.Internals;
using Meziantou.Framework.Compression.Internals.Zstandard;

namespace Meziantou.Framework.Compression.Tests;

/// <summary>
/// The managed Zstandard decoder (used before .NET 11 and on the browser, and shared with Imaging, GeoParquet and
/// WebPlatform) against libzstd (<c>ZstandardStream</c>), on the frames that <c>ZstandardStream</c> writes,
/// and on the frames that <c>ZstandardEncoder</c> writes with a raw content dictionary (a prefix). The stream that
/// decodes the frames block by block is tested with the managed decoder and with the decoder of the runtime.
/// </summary>
public sealed class ZstdDecoderTests
{
#if NET11_0_OR_GREATER
    private const int GuardLength = 64;
    private const byte GuardValue = 0xA5;
#endif

    // The managed decoder, then the default one: the decoder of the runtime from .NET 11
    public static TheoryData<bool> Decoders => [true, false];

    [Theory]
    [MemberData(nameof(Decoders))]
    public async Task DecoderStream_ReturnsTheContentOfTheFrames(bool managed)
    {
        // The window (1 KiB) is smaller than the blocks and than the content, and a skippable frame is between the frames
        byte[] frames =
        [
            .. CreateFrame(windowLog: 10, contentSize: null, checksum: true, (1, 1024), (2, 1000), (3, 0), (4, 1)),
            .. CreateSkippableFrame(100_000),
            .. CreateFrame(windowLog: null, contentSize: 300, checksum: false, (5, 300)),
            .. CreateFrame(windowLog: 20, contentSize: 0, checksum: true, (6, 0)),
            .. CreateSkippableFrame(0),
        ];
        byte[] expected = [.. Enumerable.Repeat((byte)1, 1024), .. Enumerable.Repeat((byte)2, 1000), 4, .. Enumerable.Repeat((byte)5, 300)];
        foreach (var bufferLength in new[] { 1, 7, 1000, 100_000 })
        {
            Assert.Equal(expected, Decompress(managed, frames, bufferLength: bufferLength));

            await using var asyncStream = CreateDecoderStream(managed, ZipTestData.CreateAsyncOnlyStream(frames, bufferLength));
            using var output = new MemoryStream();
            await asyncStream.CopyToAsync(output, bufferLength, TestContext.Current.CancellationToken);
            Assert.Equal(expected, output.ToArray());
        }
    }

    [Theory]
    [MemberData(nameof(Decoders))]
    public void DecoderStream_EmptyInputAndTrailingData_Throw(bool managed)
    {
        // The zstd tool rejects them too
        var frame = CreateFrame(windowLog: 10, contentSize: null, checksum: true, (1, 10));
        Assert.Throws<InvalidDataException>(() => Decompress(managed, []));
        Assert.Throws<InvalidDataException>(() => Decompress(managed, [.. frame, 0]));
        Assert.Throws<InvalidDataException>(() => Decompress(managed, [.. frame, .. "trailing"u8]));
        Assert.Empty(Decompress(managed, CreateSkippableFrame(3)));
    }

    [Theory]
    [MemberData(nameof(Decoders))]
    public void DecoderStream_InvalidFrames_Throw(bool managed)
    {
        var frame = CreateFrame(windowLog: 10, contentSize: 300, checksum: true, (1, 200), (2, 100));
        Assert.HasCount(300, Decompress(managed, frame));
        for (var length = 0; length < frame.Length; length++)
        {
            Assert.Throws<InvalidDataException>(() => Decompress(managed, frame[..length]));
        }

        // The checksum, the content size, a block larger than the window
        frame[^1] ^= 1;
        Assert.Throws<InvalidDataException>(() => Decompress(managed, frame));
        Assert.Throws<InvalidDataException>(() => Decompress(managed, CreateFrame(windowLog: 10, contentSize: 301, checksum: false, (1, 300))));
        Assert.Throws<InvalidDataException>(() => Decompress(managed, CreateFrame(windowLog: 10, contentSize: 299, checksum: false, (1, 300))));
        Assert.Throws<InvalidDataException>(() => Decompress(managed, CreateFrame(windowLog: 10, contentSize: null, checksum: false, (1, 1025))));
    }

    [Theory]
    [MemberData(nameof(Decoders))]
    public async Task DecoderStream_ReturnsTheContentBeforeItNeedsMoreData(bool managed)
    {
        // The input never ends: a read of the input after its last byte throws. The checksum of the first frame is not
        // received yet, then the frame is complete
        var frame = CreateFrame(windowLog: 20, contentSize: null, checksum: true, (1, 100_000), (2, 50));
        foreach (var input in new[] { frame[..^4], frame })
        {
            using var stream = CreateDecoderStream(managed, new OpenPipeStream(input));
            var content = new byte[100_050];
            stream.ReadExactly(content);
            Assert.Equal(2, content[^1]);
            Assert.Throws<IOException>(() => stream.Read(content));

            await using var asyncStream = CreateDecoderStream(managed, new OpenPipeStream(input));
            content.AsSpan().Clear();
            await asyncStream.ReadExactlyAsync(content, TestContext.Current.CancellationToken);
            Assert.Equal(2, content[^1]);
        }
    }

    [Theory]
    [MemberData(nameof(Decoders))]
    public void DecoderStream_WindowLargerThanTheLimit_Throws(bool managed)
    {
        const int Limit = 1024 * 1024;
        Assert.HasCount(10, Decompress(managed, CreateFrame(windowLog: 20, contentSize: null, checksum: false, (1, 10)), Limit));
        Assert.Throws<InvalidDataException>(() => Decompress(managed, CreateFrame(windowLog: 21, contentSize: null, checksum: false, (1, 10)), Limit));
        Assert.Throws<InvalidDataException>(() => Decompress(managed, CreateFrame(windowLog: null, contentSize: Limit + 1, checksum: false, (1, 10)), Limit));

        // The decoder does not need the whole window when the content is smaller
        Assert.HasCount(10, Decompress(managed, CreateFrame(windowLog: 27, contentSize: 10, checksum: false, (1, 10)), Limit));
    }

    [Theory]
    [MemberData(nameof(Decoders))]
    public void DecoderStream_LargeWindows(bool managed)
    {
        // zstd --long=28 to --long=31. The memory of the managed decoder grows with the content
        for (var windowLog = 28; windowLog <= 31; windowLog++)
        {
            var frame = CreateFrame(windowLog, contentSize: null, checksum: true, (1, 1000));
            if (managed)
            {
                var allocated = GC.GetAllocatedBytesForCurrentThread();
                Assert.HasCount(1000, Decompress(managed, frame));
                Assert.True(GC.GetAllocatedBytesForCurrentThread() - allocated < 2 * 1024 * 1024);
            }
            else if (windowLog < 30)
            {
                // libzstd allocates the whole window
                Assert.HasCount(1000, Decompress(managed, frame));
            }
        }
    }

    [Theory]
    [MemberData(nameof(Decoders))]
    public void DecoderStream_DoesNotKeepTheContentInMemory(bool managed)
    {
        // 256 MiB of content from 8 KB
        const int BlockCount = 2048;
        const int BlockLength = 128 * 1024;
        var frame = CreateFrame(windowLog: 20, contentSize: null, checksum: true, [.. Enumerable.Range(0, BlockCount).Select(i => ((byte)i, BlockLength))]);
        var buffer = new byte[BlockLength];
        var allocated = GC.GetAllocatedBytesForCurrentThread();
        using var stream = CreateDecoderStream(managed, new MemoryStream(frame), maxMemoryUsage: 1024 * 1024);
        long length = 0;
        int read;
        while ((read = stream.Read(buffer)) > 0)
        {
            length += read;
        }

        Assert.Equal((long)BlockCount * BlockLength, length);
        Assert.True(GC.GetAllocatedBytesForCurrentThread() - allocated < 4 * 1024 * 1024);
    }

    [Theory]
    [MemberData(nameof(Decoders))]
    public async Task DecoderStream_CanceledRead_CanBeResumed(bool managed)
    {
        var frame = CreateFrame(windowLog: 20, contentSize: null, checksum: true, (1, 100), (2, 100));
        await using var stream = CreateDecoderStream(managed, ZipTestData.CreateAsyncOnlyStream(frame, 1));
        using var canceled = new CancellationTokenSource();
        await canceled.CancelAsync();
        var buffer = new byte[200];
        await stream.ReadExactlyAsync(buffer.AsMemory(0, 100), TestContext.Current.CancellationToken);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await stream.ReadAsync(buffer.AsMemory(100), canceled.Token));
        await stream.ReadExactlyAsync(buffer.AsMemory(100), TestContext.Current.CancellationToken);
        Assert.Equal([.. Enumerable.Repeat((byte)1, 100), .. Enumerable.Repeat((byte)2, 100)], buffer);
    }

    [Fact]
    public void ZipEntry_DeclaredLengthIsNotAllocated()
    {
        // A stored entry whose method is changed to Zstandard and whose length is changed to 1.9 GB, in the local header and in
        // the central directory
        var frame = CreateFrame(windowLog: 10, contentSize: null, checksum: false, (1, 1000));
        using var zip = new MemoryStream();
        using (var archive = new ZipArchive(zip, ZipArchiveMode.Create, leaveOpen: true))
        {
            using var entry = archive.CreateEntry("a.bin", new ZipEntryOptions { CompressionMethod = ZipCompressionMethod.Stored }).Open();
            entry.Write(frame);
        }

        var data = zip.ToArray();
        var centralDirectory = data.AsSpan().IndexOf("PK\u0001\u0002"u8);
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(8), 93);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(22), 1_900_000_000);
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(centralDirectory + 10), 93);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(centralDirectory + 24), 1_900_000_000);

        var allocated = GC.GetAllocatedBytesForCurrentThread();
        using (var archive = new ZipArchive(new MemoryStream(data)))
        {
            using var content = archive.Entries[0].Open();
            Assert.Throws<InvalidDataException>(() => content.CopyTo(Stream.Null));
        }

        Assert.True(GC.GetAllocatedBytesForCurrentThread() - allocated < 8 * 1024 * 1024);
    }

    private static Stream CreateDecoderStream(bool managed, Stream input, long maxMemoryUsage = 2L * 1024 * 1024 * 1024)
    {
        return managed ? ZstandardDecoderFactory.CreateManaged(input, maxMemoryUsage, leaveOpen: false) : ZstandardDecoderFactory.Create(input, maxMemoryUsage, leaveOpen: false);
    }

    private static byte[] Decompress(bool managed, byte[] frames, long maxMemoryUsage = 2L * 1024 * 1024 * 1024, int bufferLength = 4096)
    {
        using var stream = CreateDecoderStream(managed, new MemoryStream(frames), maxMemoryUsage);
        using var output = new MemoryStream();
        stream.CopyTo(output, bufferLength);
        Assert.Equal(0, stream.Read(new byte[1]));
        return output.ToArray();
    }

    private static byte[] CreateSkippableFrame(int length)
    {
        var frame = new byte[8 + length];
        BinaryPrimitives.WriteUInt32LittleEndian(frame, 0x184D2A53);
        BinaryPrimitives.WriteInt32LittleEndian(frame.AsSpan(4), length);
        return frame;
    }

    /// <summary>Creates a frame of RLE blocks: a block repeats one byte.</summary>
    /// <param name="windowLog">The base-2 logarithm of the window, or <see langword="null"/> for a window of the size of the content.</param>
    /// <param name="contentSize">The content size of the header, or <see langword="null"/> when the header does not have one.</param>
    /// <param name="checksum">Whether the frame ends with the checksum of its content.</param>
    /// <param name="blocks">The byte and the length of each block.</param>
    private static byte[] CreateFrame(int? windowLog, long? contentSize, bool checksum, params (byte Value, int Length)[] blocks)
    {
        using var frame = new MemoryStream();
        Span<byte> buffer = stackalloc byte[8];
        frame.Write([0x28, 0xB5, 0x2F, 0xFD]);
        frame.WriteByte((byte)((contentSize is null ? 0 : 0b11 << 6) | (windowLog is null ? 1 << 5 : 0) | (checksum ? 1 << 2 : 0)));
        if (windowLog is not null)
        {
            frame.WriteByte((byte)((windowLog.Value - 10) << 3));
        }

        if (contentSize is not null)
        {
            BinaryPrimitives.WriteInt64LittleEndian(buffer, contentSize.Value);
            frame.Write(buffer);
        }

        var hash = new System.IO.Hashing.XxHash64();
        for (var i = 0; i < blocks.Length; i++)
        {
            var (value, length) = blocks[i];
            BinaryPrimitives.WriteInt32LittleEndian(buffer, (length << 3) | (1 << 1) | (i == blocks.Length - 1 ? 1 : 0));
            frame.Write(buffer[..3]);
            frame.WriteByte(value);
            if (checksum)
            {
                hash.Append(Enumerable.Repeat(value, length).ToArray());
            }
        }

        if (checksum)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(buffer, (uint)hash.GetCurrentHashAsUInt64());
            frame.Write(buffer[..4]);
        }

        return frame.ToArray();
    }

    /// <summary>A stream whose reads throw after the last byte, where a read of a pipe that stays open would wait forever.</summary>
    private sealed class OpenPipeStream(byte[] data) : MemoryStream(data, writable: false)
    {
        public override bool CanSeek => false;

        // The other overloads of MemoryStream call this one in a derived class
        public override int Read(byte[] buffer, int offset, int count) => Position < Length ? base.Read(buffer, offset, count) : throw new IOException("The data are not available yet.");
    }

#if NET11_0_OR_GREATER
    [Theory]
    [MemberData(nameof(Inputs))]
    public async Task DecoderStream_ReturnsTheDataOfZstandardStream(string kind, int level)
    {
        var data = CreateData(kind);
        var compressed = Compress(data, level);
        byte[] frames = [.. compressed, .. compressed];
        byte[] expected = [.. data, .. data];
        foreach (var managed in new[] { true, false })
        {
            foreach (var bufferLength in new[] { 1000, 1024 * 1024 })
            {
                Assert.Equal(expected, Decompress(managed, frames, bufferLength: bufferLength));
            }

            await using var asyncStream = CreateDecoderStream(managed, ZipTestData.CreateAsyncOnlyStream(frames, 777));
            using var output = new MemoryStream();
            await asyncStream.CopyToAsync(output, TestContext.Current.CancellationToken);
            Assert.Equal(expected, output.ToArray());
        }
    }

    [Theory]
    [InlineData(17)]
    [InlineData(18)]
    [InlineData(20)]
    public void DecoderStream_ContentLargerThanTheWindow(int windowLog)
    {
        // 5 MB with matches at all the distances up to the window: the window moves several times in the buffer
        var text = CreateData("Text");
        var data = new byte[5_000_000];
        var random = new BZip2StreamTests.PseudoRandom(windowLog);
        text.CopyTo(data, 0);
        for (var position = text.Length; position < data.Length;)
        {
            var distance = 1 + random.Next(1 << windowLog);
            var length = Math.Min(data.Length - position, 1 + random.Next(2000));
            for (var i = 0; i < length; i++)
            {
                data[position + i] = data[position + i - Math.Min(distance, position)];
            }

            position += length;
        }

        using var output = new MemoryStream();
        using (var zstd = new ZstandardStream(output, new ZstandardCompressionOptions { Quality = 9, WindowLog2 = windowLog, AppendChecksum = true }, leaveOpen: true))
        {
            // (the content size is not in the header: the data are written in two parts)
            zstd.Write(data.AsSpan(0, 1000));
            zstd.Flush();
            zstd.Write(data.AsSpan(1000));
        }

        foreach (var managed in new[] { true, false })
        {
            Assert.True(data.AsSpan().SequenceEqual(Decompress(managed, output.ToArray(), 1 << windowLog)));
        }
    }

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
#endif
}
