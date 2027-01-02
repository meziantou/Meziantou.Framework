using System.Buffers.Binary;
using System.IO.Compression;
using Meziantou.Framework.Hashing;
using Meziantou.Framework.Imaging.Internals;
using Meziantou.Framework.Imaging.TestHarness.Adapters;
using Meziantou.Framework.Imaging.TestHarness.Streams;

namespace Meziantou.Framework.Imaging.Tests;

/// <summary>The bounded input layer: buffer growth and replay, the parser contract, limits, checksums and bounded decompression.</summary>
public sealed class InputLayerTests
{
    [Fact]
    public void BufferReplaysTheDetectionPrefixAndGrowsForContiguousRequests()
    {
        var data = Enumerable.Range(0, 1000).Select(value => (byte)value).ToArray();
        var context = new ImageCodecContext(ImageConfiguration.Default, "test", CancellationToken.None);
        using var stream = new TestInputStream(data) { Seekable = false, MaxBytesPerRead = 3 };
        using (var input = new ImageInputBuffer(stream, ownsStream: false, context, initialCapacity: 16))
        {
            input.Fill(8);
            Assert.True(input.BufferedLength >= 8);
            Assert.Equal(data[..8], input.Buffered.Span[..8].ToArray());

            // Consuming and asking for a larger contiguous block keeps the unconsumed bytes, then grows
            input.Consume(5);
            input.Fill(300);
            Assert.True(input.Capacity >= 300);
            Assert.Equal(data[5..305], input.Buffered.Span[..300].ToArray());
            Assert.Equal(5, input.Position);

            input.Consume(300);
            input.Fill(10_000);
            Assert.True(input.IsEndOfInput);
            Assert.Equal(data[305..], input.Buffered.ToArray());
            Assert.Equal(305, context.Tracker.EncodedBytes);
            Assert.True(context.Scope.GetLiveBytes(AllocationKind.DecoderState) > 0);
        }

        Assert.Equal(0, context.Scope.LiveBytes);
        Assert.False(stream.IsDisposed);
    }

    [Fact]
    public void BufferNeverReadsPastTheEncodedByteLimit()
    {
        var data = new byte[100];
        var context = new ImageCodecContext(new ImageConfiguration { Limits = new ImageResourceLimits { MaxEncodedBytes = 40 } }, "test", CancellationToken.None);
        using var stream = new TestInputStream(data);
        using var input = new ImageInputBuffer(stream, ownsStream: false, context);
        input.Fill(30);
        Assert.Equal(40, stream.BytesRead);
        Assert.True(input.IsReadLimitReached);
        Assert.False(input.IsEndOfInput);
    }

    [Fact]
    public void OwnedStreamsAreDisposed()
    {
        var context = new ImageCodecContext(ImageConfiguration.Default, "test", CancellationToken.None);
        var stream = new TestInputStream(new byte[4]);
        new ImageInputBuffer(stream, ownsStream: true, context).Dispose();
        Assert.True(stream.IsDisposed);
    }

    [Fact]
    public async Task OwnedFilesAreDisposedWhenTheInputCannotTakeThemOver()
    {
        var directory = TestFiles.CreateDirectory();
        try
        {
            var path = directory / "image.bin";
            await File.WriteAllBytesAsync(path, new byte[64], XunitCancellationToken);
            var context = new ImageCodecContext(ImageConfiguration.Default, "test", CancellationToken.None);

            // Sizing the first buffer of an owned file reads its length before any input owns the file
            using (var stream = new UnreadableLengthFileStream(path))
            {
                Assert.Throws<IOException>(() => ImageInputBuffer.CreateForDecode(stream, ownsStream: true, disposeStream: true, context));
                Assert.True(stream.IsDisposed);
            }

            using (var stream = new UnreadableLengthFileStream(path))
            {
                Assert.Throws<IOException>(() => ImageReaderCore.Open(stream, ownsStream: true, options: null, PixelFormat.Rgba32));
                Assert.True(stream.IsDisposed);
            }

            using (var stream = new UnreadableLengthFileStream(path))
            {
                await Assert.ThrowsAsync<IOException>(() => ImageReaderCore.OpenAsync(stream, ownsStream: true, options: null, PixelFormat.Rgba32, XunitCancellationToken));
                Assert.True(stream.IsDisposed);
            }

            // The length of a caller stream is never read, and the stream is left open
            using (var stream = new UnreadableLengthFileStream(path))
            {
                ImageInputBuffer.CreateForDecode(stream, ownsStream: false, disposeStream: false, context).Dispose();
                Assert.False(stream.IsDisposed);
            }
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void ParsersMayYieldButMustMakeProgress()
    {
        var context = new ImageCodecContext(ImageConfiguration.Default, "test", CancellationToken.None);
        var data = new byte[100];
        using (var parser = new YieldingParser())
        {
            Assert.Equal(100, ImageInputPump.Run(data, parser, context));
        }

        using var stream = new MemoryStream(data);
        using var input = new ImageInputBuffer(stream, ownsStream: false, new ImageCodecContext(ImageConfiguration.Default, "test", CancellationToken.None));
        using (var parser = new YieldingParser())
        {
            Assert.Equal(100, ImageInputPump.Run(input, parser, context));
        }

        Assert.Throws<InvalidOperationException>(() => ImageInputPump.Run(data, new StuckParser(), context));
        Assert.Throws<InvalidOperationException>(() => ImageInputPump.Run(data, new GreedyParser(), context));
    }

    [Fact]
    public void LimitFailuresTakePrecedenceOverTruncation()
    {
        // A request beyond the limit fails with the limit, even when the input would also be too short
        var context = new ImageCodecContext(new ImageConfiguration { Limits = new ImageResourceLimits { MaxEncodedBytes = 10 } }, "test", CancellationToken.None);
        var exception = Assert.Throws<ImageResourceLimitException>(() => ImageInputPump.Run(new byte[5], new FixedRequestParser(20), context));
        Assert.Equal(ImageResourceLimitKind.EncodedBytes, exception.Kind);
        Assert.Equal(20, exception.Requested);

        var truncated = Assert.Throws<InvalidImageContentException>(() => ImageInputPump.Run(new byte[5], new FixedRequestParser(8), new ImageCodecContext(ImageConfiguration.Default, "test", CancellationToken.None)));
        Assert.Equal(ImageFormat.Png, truncated.Format);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ARequestTheEndSatisfiesCompletesWhenTheInputEndsExactlyAtTheLimit(bool asynchronous)
    {
        var data = Enumerable.Range(0, 100).Select(value => (byte)value).ToArray();
        foreach (var limit in new long[] { 100, 101, long.MaxValue })
        {
            Assert.Equal((90, null), RunOnSpan(data, limit, () => new TailParser(prefix: 10)));

            var (result, exception, bytesRead) = await RunOnStreamAsync(data, limit, () => new TailParser(prefix: 10), asynchronous);
            Assert.Null(exception);
            Assert.Equal(90, result);
            Assert.Equal(100, bytesRead);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ARequestTheEndSatisfiesFailsWithTheLimitWhenTheInputContinuesPastIt(bool asynchronous)
    {
        // The limit falls on the first byte of the tail, inside it, and on its last byte
        var data = new byte[100];
        foreach (var limit in new long[] { 10, 60, 99 })
        {
            var (_, fromSpan) = RunOnSpan(data, limit, () => new TailParser(prefix: 10));
            Assert.NotNull(fromSpan);
            Assert.Equal(ImageResourceLimitKind.EncodedBytes, fromSpan.Kind);
            Assert.Equal(limit, fromSpan.Limit);
            Assert.Equal(limit + 1, fromSpan.Requested);

            var (_, fromStream, bytesRead) = await RunOnStreamAsync(data, limit, () => new TailParser(prefix: 10), asynchronous);
            Assert.NotNull(fromStream);
            Assert.Equal(fromSpan.Kind, fromStream.Kind);
            Assert.Equal(fromSpan.Limit, fromStream.Limit);
            Assert.Equal(fromSpan.Requested, fromStream.Requested);

            // One discarded byte tells the end of the input from a longer input: it is the only read past the limit
            Assert.Equal(limit + 1, bytesRead);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ARequestLargerThanTheLimitIsSatisfiedByTheEndOfTheInput(bool asynchronous)
    {
        var data = new byte[50];
        foreach (var limit in new long[] { 50, 60 })
        {
            Assert.Equal((50, null), RunOnSpan(data, limit, () => new EndParser(request: 1000)));

            var (result, exception, bytesRead) = await RunOnStreamAsync(data, limit, () => new EndParser(request: 1000), asynchronous);
            Assert.Null(exception);
            Assert.Equal(50, result);
            Assert.Equal(50, bytesRead);
        }

        var (_, fromSpan) = RunOnSpan(data, 49, () => new EndParser(request: 1000));
        var (_, fromStream, _) = await RunOnStreamAsync(data, 49, () => new EndParser(request: 1000), asynchronous);
        Assert.NotNull(fromSpan);
        Assert.Equal(1000, fromSpan.Requested);
        Assert.NotNull(fromStream);
        Assert.Equal(fromSpan.Requested, fromStream.Requested);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ARequestTheEndDoesNotSatisfyNeverReadsPastTheLimit(bool asynchronous)
    {
        var data = new byte[100];
        var (_, fromSpan) = RunOnSpan(data, 40, () => new ConsumingParser());
        var (_, fromStream, bytesRead) = await RunOnStreamAsync(data, 40, () => new ConsumingParser(), asynchronous);
        Assert.NotNull(fromSpan);
        Assert.Equal(41, fromSpan.Requested);
        Assert.NotNull(fromStream);
        Assert.Equal(fromSpan.Requested, fromStream.Requested);
        Assert.Equal(40, bytesRead);
    }

    [Fact]
    public async Task TheEndOfTheInputIsProbedOnce()
    {
        var context = CreateContext(40);
        using var stream = new TestInputStream(new byte[100]) { Seekable = false };
        using var input = new ImageInputBuffer(stream, ownsStream: false, context, initialCapacity: 16);
        input.Fill(40);
        Assert.True(input.IsReadLimitReached);
        Assert.False(input.ExceedsLimit);

        input.ProbeEndOfInput();
        Assert.True(input.ExceedsLimit);
        Assert.False(input.IsEndOfInput);
        Assert.Equal(40, input.BufferedLength);
        Assert.Equal(41, stream.BytesRead);

        input.ProbeEndOfInput();
        await input.ProbeEndOfInputAsync(XunitCancellationToken);
        Assert.Equal(41, stream.BytesRead);

        using var endingStream = new TestInputStream(new byte[40]) { Seekable = false };
        using var endingInput = new ImageInputBuffer(endingStream, ownsStream: false, CreateContext(40), initialCapacity: 16);
        endingInput.Fill(40);
        Assert.False(endingInput.IsEndOfInput);
        await endingInput.ProbeEndOfInputAsync(XunitCancellationToken);
        Assert.True(endingInput.IsEndOfInput);
        Assert.False(endingInput.ExceedsLimit);
        Assert.Equal(40, endingInput.BufferedLength);
    }

    [Theory]
    [InlineData(300, false, long.MaxValue, 256, 512)] // Nothing tells the length: the buffer doubles
    [InlineData(300, false, 300, 256, 300)] // The limit bounds the growth, and an input as long as the limit completes
    [InlineData(300, false, 1000, 256, 512)] // A limit the doubling stays within does not change it
    [InlineData(300, true, long.MaxValue, 256, 301)] // The known length bounds the growth, plus the byte that finds the end
    [InlineData(300, true, 300, 256, 300)]
    [InlineData(256, true, long.MaxValue, 128, 257)] // A doubling that reaches the end takes the byte that finds it
    [InlineData(256, false, 256, 128, 256)]
    [InlineData(40, true, long.MaxValue, 0, 41)] // A short input never needs the initial capacity
    public async Task WholeInputGrowthIsBoundedByTheBytesThatCanStillBeRead(int length, bool seekable, long maxEncodedBytes, int previousCapacity, int expectedCapacity)
    {
        var data = Enumerable.Range(0, length).Select(value => (byte)value).ToArray();
        foreach (var asynchronous in new[] { false, true })
        {
            var context = CreateContext(maxEncodedBytes);
            using var stream = new TestInputStream(data) { Seekable = seekable, MaxBytesPerRead = 7, ForbidSynchronousReads = asynchronous, ForbidAsynchronousReads = !asynchronous };
            using (var input = new ImageInputBuffer(stream, ownsStream: false, context, initialCapacity: 64))
            {
                using var parser = new WholeInputParser<int>(context, ImageFormat.Tiff, source => (int)source.Length);
                var result = asynchronous ? await ImageInputPump.RunAsync(input, parser, context) : ImageInputPump.Run(input, parser, context);
                Assert.Equal(length, result);
                Assert.Equal(expectedCapacity, input.Capacity);

                // The old and new buffers overlap while the bytes are copied, then only the new one stays charged
                Assert.Equal(context.Scope.GetChargedSize(expectedCapacity), context.Scope.GetLiveBytes(AllocationKind.DecoderState));
                Assert.Equal(context.Scope.GetChargedSize(previousCapacity) + context.Scope.GetChargedSize(expectedCapacity), context.Scope.GetDiagnostics().PeakLiveBytes);
            }

            Assert.Equal(0, context.Scope.LiveBytes);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task WholeInputGrowthBoundedByTheLimitStillReportsALongerInput(bool seekable)
    {
        var data = new byte[300];
        foreach (var asynchronous in new[] { false, true })
        {
            var context = CreateContext(299);
            using var stream = new TestInputStream(data) { Seekable = seekable, ForbidSynchronousReads = asynchronous, ForbidAsynchronousReads = !asynchronous };
            using var input = new ImageInputBuffer(stream, ownsStream: false, context, initialCapacity: 64);
            using var parser = new WholeInputParser<int>(context, ImageFormat.Tiff, source => (int)source.Length);
            var exception = asynchronous
                ? await Assert.ThrowsAsync<ImageResourceLimitException>(async () => await ImageInputPump.RunAsync(input, parser, context))
                : Assert.Throws<ImageResourceLimitException>(() => ImageInputPump.Run(input, parser, context));
            Assert.Equal(ImageResourceLimitKind.EncodedBytes, exception.Kind);
            Assert.Equal(299, exception.Limit);
            Assert.Equal(300, exception.Requested);
            Assert.Equal(299, input.Capacity);
            Assert.Equal(300, stream.BytesRead);
        }
    }

    [Fact]
    public void BufferGrowsAgainWhenAStreamIsLongerThanItsReportedLength()
    {
        var data = Enumerable.Range(0, 200).Select(value => (byte)value).ToArray();
        var context = CreateContext(long.MaxValue);
        using var stream = new GrowingStream(data, reportedLength: 50);
        using var input = new ImageInputBuffer(stream, ownsStream: false, context, initialCapacity: 64);
        using var parser = new WholeInputParser<int>(context, ImageFormat.Tiff, source => (int)source.Length);
        Assert.Equal(200, ImageInputPump.Run(input, parser, context));

        // The first buffer holds the reported length and the byte that finds the end; past it, the buffer doubles
        Assert.Equal(204, input.Capacity);
    }

    [Fact]
    public void DetectionNeedsTheFullPrefixWithinTheLimit()
    {
        var png = Codecs.SyntheticImages.Png(1, 1);
        var options = new ImageIdentifyOptions { Configuration = new ImageConfiguration { Limits = new ImageResourceLimits { MaxEncodedBytes = 7 } } };
        Assert.Equal(ImageResourceLimitKind.EncodedBytes, Assert.Throws<ImageResourceLimitException>(() => Image.Identify(png, options)).Kind);
        using var stream = new MemoryStream(png);
        Assert.Equal(ImageResourceLimitKind.EncodedBytes, Assert.Throws<ImageResourceLimitException>(() => Image.Identify(stream, options)).Kind);
    }

    public static TheoryData<InputVariant> Variants => [.. InputVariants.All];

    [Theory]
    [MemberData(nameof(Variants))]
    public async Task AnInputShorterThanTheDetectionPrefixIsDetectedWithinItsOwnLength(InputVariant variant)
    {
        // A complete image of 8 bytes: the 18-byte detection prefix is the whole input, whose end a stream only reports
        // once it is read past
        var image = "P1\n1 1\n0"u8.ToArray();
        var unknown = "not an image"u8.ToArray();
        foreach (var (data, expected) in new[] { (image, "Pnm 1x1"), (unknown, nameof(UnknownImageFormatException)) })
        {
            foreach (var limit in new[] { data.Length + 1, data.Length })
            {
                var outcome = await DescribeAsync(variant, data, limit);
                Assert.StartsWith("identify: " + expected, outcome);
                Assert.Equal(await DescribeAsync(InputVariant.Span, data, limit), outcome);
            }

            // A limit that cuts the input is a limit failure, never a format detected (or rejected) from a part of the input
            foreach (var limit in new[] { data.Length - 1, 2, 1 })
            {
                var outcome = await DescribeAsync(variant, data, limit);
                Assert.StartsWith(string.Create(CultureInfo.InvariantCulture, $"identify: ImageResourceLimitException(EncodedBytes, limit {limit}, requested 18)"), outcome);
                Assert.Equal(await DescribeAsync(InputVariant.Span, data, limit), outcome);
            }
        }

        static Task<string> DescribeAsync(InputVariant variant, byte[] data, long limit)
            => InputVariants.DescribeOutcomeAsync(variant, data, ImageFormat.Pnm, new ImageConfiguration { Limits = new ImageResourceLimits { MaxEncodedBytes = limit } }, XunitCancellationToken);
    }

    [Fact]
    public void BoundedInflaterValidatesCompletenessAndCharges()
    {
        var payload = Enumerable.Range(0, 20_000).Select(value => (byte)(value % 7)).ToArray();
        var compressed = Codecs.SyntheticImages.Zlib(payload);
        var tracker = new InputResourceTracker(ImageResourceLimits.Default);
        Assert.Equal(payload, BoundedInflater.TryInflateZlib(compressed, tracker));
        Assert.Equal(payload.Length, tracker.MetadataBytes);

        // The BCL reports truncation as a clean end: the Adler-32 trailer is verified
        Assert.Null(BoundedInflater.TryInflateZlib(compressed.AsSpan(0, compressed.Length - 2), new InputResourceTracker(ImageResourceLimits.Default)));
        Assert.Null(BoundedInflater.TryInflateZlib(compressed.AsSpan(0, compressed.Length / 2), new InputResourceTracker(ImageResourceLimits.Default)));
        Assert.Null(BoundedInflater.TryInflateZlib([0x78, 0x9C, 0xFF, 0xFF, 0xFF, 0xFF, 0, 0], new InputResourceTracker(ImageResourceLimits.Default)));

        var limited = new InputResourceTracker(new ImageResourceLimits { MaxMetadataBytes = 10_000 });
        var exception = Assert.Throws<ImageResourceLimitException>(() => BoundedInflater.TryInflateZlib(compressed, limited));
        Assert.Equal(ImageResourceLimitKind.MetadataBytes, exception.Kind);
        Assert.True(limited.MetadataBytes <= 10_000);
    }

    [Theory]
    [InlineData("stored", "010300fcff616263", "616263")]
    [InlineData("stored-empty", "010000ffff", "")]
    [InlineData("fixed-empty", "0300", "")]
    [InlineData("fixed-distance-1", "4b1c0549600800", null)]
    [InlineData("fixed-length-284-with-31-extra", "ab18f90000", null)]
    [InlineData("dynamic-single-distance-code", "05c0010900000080a0adf67f44ca", "616261")]
    [InlineData("dynamic-match", "0dc0010900000080a0adf57f44890b", "6162626262")]
    [InlineData("dynamic-no-distance-code", "0dc0010900000080a0adf57f4441", "61")]
    public void DeflateInflaterDecodesEachBlockType(string name, string hex, string? expectedHex)
    {
        var data = Convert.FromHexString(hex);
        var output = InflateRaw(data, out var status, out var consumed);
        Assert.Equal(InflateStatus.Done, status, name);
        Assert.Equal(data.Length, consumed, name);
        if (expectedHex is not null)
        {
            Assert.Equal(Convert.FromHexString(expectedHex), output, name);
        }

        Assert.Equal(InflateWithDeflateStream(data), output, name);
        for (var pieceSize = 1; pieceSize <= data.Length; pieceSize++)
        {
            Assert.Equal(output, InflateRawInPieces(data, pieceSize, out status), name);
            Assert.Equal(InflateStatus.Done, status, name);
        }

        for (var length = 0; length < data.Length; length++)
        {
            InflateRaw(data.AsSpan(0, length).ToArray(), out status, out _);
            Assert.Equal(InflateStatus.NeedMoreData, status, name);
        }
    }

    [Fact]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    public void DeflateInflaterCopiesOverlappingMatchesAndTheLongestLengths()
    {
        // 'a', then 258 bytes at distance 1, 'b', 5 bytes at distance 2; 'x' then 258 bytes as length symbol 284 and 31 extra bits
        Assert.Equal([(byte)'a', .. Enumerable.Repeat((byte)'a', 258), (byte)'b', (byte)'a', (byte)'b', (byte)'a', (byte)'b', (byte)'a'], InflateRaw(Convert.FromHexString("4b1c0549600800"), out _, out _));
        Assert.Equal(Enumerable.Repeat((byte)'x', 259).ToArray(), InflateRaw(Convert.FromHexString("ab18f90000"), out _, out _));

        // Every distance from 1 to 40 and every length from 3 to 258: the 16-byte copies and the patterns of the short distances
        var data = new byte[200_000];
        var random = new Random(42);
        var position = 0;
        while (position < data.Length)
        {
            var distance = Math.Min(position, 1 + random.Next(40));
            var length = Math.Min(data.Length - position, 3 + random.Next(256));
            for (var i = 0; i < length; i++)
            {
                data[position + i] = distance == 0 ? (byte)random.Next(256) : data[position + i - distance];
            }

            position += length;
            data[position - 1] = (byte)random.Next(256);
        }

        foreach (var level in (int[])[1, 6, 9])
        {
            var compressed = DeflateWithZLibStream(data, level, ZLibCompressionStrategy.Default)[2..^4];
            Assert.Equal(data, InflateRaw(compressed, out var status, out _));
            Assert.Equal(InflateStatus.Done, status);
        }
    }

    [Fact]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    public void DeflateInflaterCopiesMatchesAtTheFullWindowDistance()
    {
        // A stored block of 32768 bytes, then a fixed block: 258 then 3 bytes at distance 32768
        var block = new byte[32768];
        new Random(5).NextBytes(block);
        byte[] data = [0x00, 0x00, 0x80, 0xFF, 0x7F, .. block, .. Convert.FromHexString("1bbdff1f78ff3f00")];
        byte[] expected = [.. block, .. block.AsSpan(0, 258), .. block.AsSpan(258, 3)];
        Assert.Equal(expected, InflateRaw(data, out var status, out _));
        Assert.Equal(InflateStatus.Done, status);
        Assert.Equal(expected, InflateWithDeflateStream(data));

        // In a window that slides: the 32 KiB of history are kept
        Assert.Equal(expected, InflateRawInPieces(data, 1000, out status));
        Assert.Equal(InflateStatus.Done, status);
    }

    [Theory]
    [InlineData("1bbdff1f00")]
    [InlineData("4b1cbdff1f00")]
    [InlineData("4b4c1cbdff1f00")]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    public void DeflateInflaterDoesNotWriteAfterTheOutput(string fixedBlockHex)
    {
        // A stored block of 32768 bytes, then a fixed block of 0, 1 or 2 literals 'a' and 258 bytes at distance 32768: the
        // fast loop copies the match by 32 bytes (288 bytes), which stays in outputs of every length
        var block = new byte[32768];
        new Random(9).NextBytes(block);
        var fixedBlock = Convert.FromHexString(fixedBlockHex);
        var literals = fixedBlock.Length - 5;
        byte[] data = [0x00, 0x00, 0x80, 0xFF, 0x7F, .. block, .. fixedBlock, .. new byte[16]];
        byte[] expected = [.. block, .. Enumerable.Repeat((byte)'a', literals), .. block.AsSpan(literals, 258)];
        Assert.Equal(expected, InflateWithDeflateStream(data));

        for (var length = expected.Length; length <= expected.Length + 64; length++)
        {
            var buffer = new byte[length + 64];
            buffer.AsSpan(length).Fill(0xCD);
            var inflater = new DeflateInflater();
            inflater.Reset();
            var consumed = 0;
            var written = 0;
            var status = inflater.Decode(data, ref consumed, buffer.AsSpan(0, length), ref written, partialMatches: true);
            Assert.Equal(InflateStatus.Done, status);
            Assert.Equal(expected, buffer.AsSpan(0, written).ToArray());
            Assert.True(buffer.AsSpan(length).IndexOfAnyExcept((byte)0xCD) < 0, $"The decoder wrote after an output of {length} bytes");
        }
    }

    [Theory]
    [InlineData("stored-bad-length", "010300fdff616263")]
    [InlineData("block-type-3", "0700")]
    [InlineData("fixed-distance-too-far", "4b044200")]
    [InlineData("fixed-literal-length-286", "1b03")]
    [InlineData("fixed-distance-30", "4b043e00")]
    [InlineData("dynamic-match-without-distance-code", "0dc0010900000080a0adf57f44c120")]
    [InlineData("dynamic-missing-end-of-block", "05c0010900000080a0adfaff84")]
    [InlineData("dynamic-over-subscribed", "05c0010900000080a0adfa7f8402")]
    [InlineData("dynamic-incomplete", "05c0010900000080a0adf57f4402")]
    [InlineData("dynamic-too-many-distance-codes", "0dde01090000008020")]
    [InlineData("dynamic-repeat-first", "0d8005090000008002")]
    [InlineData("dynamic-repeat-beyond", "0dc0010900000080a0adf57f44fd07")]
    [InlineData("dynamic-precode-over-subscribed", "0dc081040000004010")]
    [InlineData("dynamic-precode-incomplete", "0dc001080000008020")]
    [InlineData("dynamic-all-zero-precode", "0d000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000")]
    public void DeflateInflaterRejectsWhatZlibRejects(string name, string hex)
    {
        var data = Convert.FromHexString(hex);
        InflateRaw(data, out var status, out _);
        Assert.Equal(InflateStatus.InvalidData, status, name);
        Assert.Throws<InvalidDataException>(() => InflateWithDeflateStream(data));
        InflateRawInPieces(data, 1, out status);
        Assert.Equal(InflateStatus.InvalidData, status, name);
    }

    [Fact]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    public void DeflateInflaterAgreesWithZLibStream()
    {
        // Random, repetitive, skewed (long codes, subtables) and image data, with every level and strategy of zlib
        var random = new Random(1234);
        var noise = new byte[70_000];
        random.NextBytes(noise);
        var skewed = new byte[100_000];
        for (var i = 0; i < skewed.Length; i++)
        {
            skewed[i] = (byte)Math.Min(255, (int)(-Math.Log(1 - random.NextDouble()) * 3));
        }

        var image = Codecs.SyntheticImages.Zlib([.. Enumerable.Range(0, 120_000).Select(value => (byte)((value * value) >> 9))]);
        byte[][] inputs = [[], [42], noise, skewed, image, [.. Enumerable.Repeat((byte)7, 100_000)], [.. "Meziantou.Framework.Imaging deflate data "u8.ToArray().SelectMany(b => new[] { b, b })]];
        var inflater = new DeflateInflater();
        foreach (var data in inputs)
        {
            foreach (var strategy in (ZLibCompressionStrategy[])[ZLibCompressionStrategy.Default, ZLibCompressionStrategy.Filtered, ZLibCompressionStrategy.HuffmanOnly, ZLibCompressionStrategy.RunLengthEncoding, ZLibCompressionStrategy.Fixed])
            {
                for (var level = 0; level <= 9; level++)
                {
                    // A stream without data writes nothing on .NET 10, which is not a zlib datastream
                    var compressed = DeflateWithZLibStream(data, level, strategy);
                    if (compressed.Length == 0)
                        continue;

                    var output = new byte[data.Length];
                    Assert.Equal(InflateStatus.Done, inflater.DecompressZlib(compressed, output, out var consumed, out var written));
                    Assert.Equal(compressed.Length, consumed);
                    Assert.Equal(data.Length, written);
                    Assert.Equal(data, output);
                    Assert.Equal(data, InflateRawInPieces(compressed[2..^4], 4096, out _));

                    // A wrong checksum, a truncated datastream, and the bytes after it
                    compressed[^1] ^= 1;
                    Assert.Equal(InflateStatus.InvalidData, inflater.DecompressZlib(compressed, output, out _, out _));
                    compressed[^1] ^= 1;
                    Assert.Equal(InflateStatus.NeedMoreData, inflater.DecompressZlib(compressed.AsSpan(0, compressed.Length - 1), output, out _, out _));
                    Assert.Equal(InflateStatus.Done, inflater.DecompressZlib([.. compressed, 1, 2, 3], output, out consumed, out _));
                    Assert.Equal(compressed.Length, consumed);
                }
            }
        }

        // Corrupted datastreams: the same result as zlib-ng, and the same bytes when both decompress them
        var reference = new byte[1 << 20];
        var actual = new byte[1 << 20];
        for (var i = 0; i < 3000; i++)
        {
            var data = inputs[2 + (i % 5)];
            var compressed = DeflateWithZLibStream(data.AsSpan(0, Math.Min(data.Length, 5000)).ToArray(), i % 10, ZLibCompressionStrategy.Default);
            for (var flips = random.Next(1, 4); flips > 0; flips--)
            {
                compressed[random.Next(2, compressed.Length)] ^= (byte)(1 << random.Next(8));
            }

            var status = inflater.DecompressZlib(compressed, actual, out _, out var written);
            var expected = InflateWithZLibStream(compressed, reference, out var expectedWritten);
            Assert.Equal(expected, status == InflateStatus.Done);
            if (expected)
            {
                Assert.Equal(reference.AsSpan(0, expectedWritten).ToArray(), actual.AsSpan(0, written).ToArray());
            }
        }
    }

    [Fact]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    public void PngZlibInflaterKeepsThePiecesOfAStepAndSlidesItsWindow()
    {
        // Image data larger than the window (it slides), pushed in pieces of 1 to 300 bytes
        var data = new byte[300_000];
        new Random(3).NextBytes(data.AsSpan(0, 1000));
        for (var i = 1000; i < data.Length; i++)
        {
            data[i] = (byte)(data[i - 997] + (i % 3));
        }

        var compressed = DeflateWithZLibStream(data, 9, ZLibCompressionStrategy.Default);
        foreach (var pieceSize in (int[])[1, 7, 300])
        {
            using var inflater = new PngZlibInflater(new byte[PngZlibInflater.MinimumBufferLength], new byte[PngZlibInflater.GetWindowLength(data.Length + 1)], data.Length + 1, rawDeflate: false);
            var output = new List<byte>(data.Length);
            var pushed = 0;
            while (true)
            {
                ReadOnlySpan<byte> inflated;
                while (!(inflated = inflater.Inflate(5000)).IsEmpty)
                {
                    output.AddRange(inflated);
                }

                if (pushed == compressed.Length)
                    break;

                Assert.Equal(0, inflater.Available);
                pushed += inflater.Push(compressed.AsSpan(pushed, Math.Min(pieceSize, compressed.Length - pushed)));
            }

            inflater.Complete();
            Assert.Equal(0, inflater.Available);
            Assert.Equal(data, output.ToArray());
        }
    }

    [Theory]
    [InlineData(0.5, ZLibCompressionStrategy.HuffmanOnly)]
    [InlineData(2, ZLibCompressionStrategy.HuffmanOnly)]
    [InlineData(2, ZLibCompressionStrategy.Default)]
    [InlineData(5, ZLibCompressionStrategy.Filtered)]
    [InlineData(12, ZLibCompressionStrategy.HuffmanOnly)]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    public void DeflateInflaterDecodesLongBlocksOfShortCodes(double spread, ZLibCompressionStrategy strategy)
    {
        // Small differences around 0, as in the filtered rows of a photo: the table with two literals per entry. Every 4th
        // byte is 0 (an opaque alpha), and runs of other bytes change the codes of some blocks
        var random = new Random(77);
        var data = new byte[150_000];
        for (var i = 0; i < data.Length; i++)
        {
            data[i] = (i & 3) == 3 ? (byte)0 : (byte)(sbyte)((random.NextDouble() - random.NextDouble()) * spread * 3);
        }

        random.NextBytes(data.AsSpan(60_000, 5000));
        var compressed = DeflateWithZLibStream(data, 6, strategy);
        var inflater = new DeflateInflater();
        foreach (var length in (int[])[data.Length, data.Length + 1, data.Length + 293, data.Length + 400, data.Length - 1, data.Length - 300, 20_001])
        {
            var buffer = new byte[length + 64];
            buffer.AsSpan(length).Fill(0xCD);
            var status = inflater.DecompressZlib(compressed, buffer.AsSpan(0, length), out var consumed, out var written);
            Assert.Equal(length < data.Length ? InflateStatus.DestinationTooSmall : InflateStatus.Done, status);
            Assert.Equal(length < data.Length ? 0 : compressed.Length, consumed);
            Assert.Equal(Math.Min(length, data.Length), written);
            Assert.True(buffer.AsSpan(0, written).SequenceEqual(data.AsSpan(0, written)), $"The bytes of an output of {length} bytes differ");
            Assert.True(buffer.AsSpan(length).IndexOfAnyExcept((byte)0xCD) < 0, $"The decoder wrote after an output of {length} bytes");
        }

        // The table stays in use between the pieces of a block
        foreach (var pieceSize in (int[])[500, 3000, 20_000])
        {
            Assert.Equal(data, InflateRawInPieces(compressed[2..^4], pieceSize, out var status));
            Assert.Equal(InflateStatus.Done, status);
        }

        // Truncated anywhere: the bytes before the end of the input are decoded
        for (var length = compressed.Length - 40; length < compressed.Length; length++)
        {
            var output = new byte[data.Length];
            Assert.Equal(InflateStatus.NeedMoreData, inflater.DecompressZlib(compressed.AsSpan(0, length), output, out _, out var written));
            Assert.True(output.AsSpan(0, written).SequenceEqual(data.AsSpan(0, written)));
        }
    }

    private static byte[] DeflateWithZLibStream(byte[] data, int level, ZLibCompressionStrategy strategy)
    {
        using var output = new MemoryStream();
        using (var zlib = new ZLibStream(output, new ZLibCompressionOptions { CompressionLevel = level, CompressionStrategy = strategy }, leaveOpen: true))
        {
            zlib.Write(data);
        }

        return output.ToArray();
    }

    private static byte[] InflateWithDeflateStream(byte[] data)
    {
        using var deflate = new DeflateStream(new MemoryStream(data), CompressionMode.Decompress);
        using var output = new MemoryStream();
        deflate.CopyTo(output);
        return output.ToArray();
    }

    /// <summary>Decompresses a zlib datastream with the decoder of the base class library.</summary>
    /// <returns>Whether the datastream is complete and valid.</returns>
    private static bool InflateWithZLibStream(byte[] data, byte[] output, out int written)
    {
        written = 0;
        try
        {
            using var zlib = new ZLibStream(new MemoryStream(data), CompressionMode.Decompress);
            int read;
            while ((read = zlib.Read(output, written, output.Length - written)) > 0)
            {
                written += read;
            }
        }
        catch (Exception exception) when (exception is InvalidDataException or IOException)
        {
            return false;
        }

        // ZLibStream reports a truncated datastream as a clean end: a complete one ends with the checksum of its bytes
        return data.Length >= 6 && BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(data.Length - 4)) == Adler32.Compute(output.AsSpan(0, written)) && IsCompleteZlibDatastream(data);
    }

    private static bool IsCompleteZlibDatastream(byte[] data)
    {
        var inflater = new DeflateInflater();
        inflater.Reset();
        var position = 2;
        var written = 0;
        return inflater.Decode(data, ref position, new byte[1 << 20], ref written, partialMatches: true) == InflateStatus.Done && position == data.Length - 4;
    }

    private static byte[] InflateRaw(byte[] data, out InflateStatus status, out int consumed)
    {
        var inflater = new DeflateInflater();
        inflater.Reset();
        var output = new byte[1 << 20];
        consumed = 0;
        var written = 0;
        status = inflater.Decode(data, ref consumed, output, ref written, partialMatches: true);
        return output.AsSpan(0, written).ToArray();
    }

    /// <summary>Decodes raw deflate data pushed in pieces into a window that slides, as the PNG decoder does.</summary>
    private static byte[] InflateRawInPieces(byte[] data, int pieceSize, out InflateStatus status)
    {
        var inflater = new DeflateInflater();
        inflater.Reset();
        var window = new byte[32768 + 1024];
        var input = new byte[pieceSize + 1024];
        var inputLength = 0;
        var pushed = 0;
        var windowPosition = 0;
        var flushed = 0;
        var result = new List<byte>();
        while (true)
        {
            var inputPosition = 0;
            status = inflater.Decode(input.AsSpan(0, inputLength), ref inputPosition, window, ref windowPosition, partialMatches: false);
            result.AddRange(window.AsSpan(flushed, windowPosition - flushed));
            flushed = windowPosition;
            if (status is InflateStatus.Done or InflateStatus.InvalidData)
                return [.. result];

            if (status == InflateStatus.DestinationTooSmall)
            {
                window.AsSpan(windowPosition - 32768, 32768).CopyTo(window);
                windowPosition = 32768;
                flushed = 32768;
            }

            input.AsSpan(inputPosition, inputLength - inputPosition).CopyTo(input);
            inputLength -= inputPosition;
            if (status == InflateStatus.NeedMoreData)
            {
                if (pushed == data.Length)
                    return [.. result];

                var count = Math.Min(pieceSize, data.Length - pushed);
                data.AsSpan(pushed, count).CopyTo(input.AsSpan(inputLength));
                inputLength += count;
                pushed += count;
            }
        }
    }

    [Theory]
    [InlineData(1)]
    [InlineData(4)]
    [InlineData(5)]
    [InlineData(100)]
    [InlineData(4096)]
    [InlineData(8192)]
    [InlineData(8193)]
    [InlineData(65_536)]
    [InlineData(1_000_000)]
    public void BoundedInflaterRejectsBytesAfterTheRawDeflateDatastream(int trailingLength)
    {
        var payload = Enumerable.Range(0, 20_000).Select(value => (byte)(value % 7)).ToArray();
        var compressed = RawDeflate(payload);
        var tracker = new InputResourceTracker(ImageResourceLimits.Default);
        Assert.Equal(payload, BoundedInflater.TryInflateRawDeflate(compressed, tracker));
        Assert.Equal(payload.Length, tracker.MetadataBytes);

        // The bytes after the final block may exceed the read-ahead of the inflater, which then leaves them unread
        var adler = new byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(adler, Adler32.Compute(payload));
        foreach (var trailing in new[] { new byte[trailingLength], Enumerable.Range(0, trailingLength).Select(value => (byte)(adler[value % 4] ^ value)).ToArray() })
        {
            Assert.Null(BoundedInflater.TryInflateRawDeflate([.. compressed, .. trailing], new InputResourceTracker(ImageResourceLimits.Default)));
            Assert.Null(BoundedInflater.TryInflateRawDeflate([.. compressed, .. adler, .. trailing], new InputResourceTracker(ImageResourceLimits.Default)));
        }

        Assert.Null(BoundedInflater.TryInflateRawDeflate([.. compressed, .. adler], new InputResourceTracker(ImageResourceLimits.Default)));
        Assert.Null(BoundedInflater.TryInflateRawDeflate(compressed.AsSpan(0, compressed.Length - 1), new InputResourceTracker(ImageResourceLimits.Default)));

        static byte[] RawDeflate(byte[] data)
        {
            var output = new MemoryStream();
            using (var deflate = new DeflateStream(output, CompressionLevel.Optimal, leaveOpen: true))
            {
                deflate.Write(data);
            }

            return output.ToArray();
        }
    }

    [Fact]
    public void ZlibStreamResumesAfterAStarvedFeed()
    {
        // Documents the BCL behavior codec authors rely on to inflate IDAT/fdAT payloads pushed chunk by chunk
        var payload = Enumerable.Range(0, 50_000).Select(value => (byte)(value * 31 % 251)).ToArray();
        var compressed = Codecs.SyntheticImages.Zlib(payload);
        var feed = new FeedStream();
        using var zlib = new ZLibStream(feed, CompressionMode.Decompress);
        var output = new MemoryStream();
        var buffer = new byte[1024];
        var offset = 0;
        while (true)
        {
            var read = zlib.Read(buffer);
            if (read > 0)
            {
                output.Write(buffer, 0, read);
                continue;
            }

            if (offset == compressed.Length)
                break;

            var count = Math.Min(97, compressed.Length - offset);
            feed.Push(compressed.AsSpan(offset, count));
            offset += count;
        }

        Assert.Equal(payload, output.ToArray());
        Assert.True(feed.StarvedReads > 1);
    }

    private static ImageCodecContext CreateContext(long maxEncodedBytes)
        => new(new ImageConfiguration { Limits = new ImageResourceLimits { MaxEncodedBytes = maxEncodedBytes } }, "test", CancellationToken.None);

    /// <summary>Runs a parser over a non-seekable stream that returns one byte per read, through a buffer that has to grow.</summary>
    private static async Task<(int Result, ImageResourceLimitException? Exception, long BytesRead)> RunOnStreamAsync(byte[] data, long maxEncodedBytes, Func<ImageParser<int>> createParser, bool asynchronous)
    {
        var context = CreateContext(maxEncodedBytes);
        using var stream = new TestInputStream(data) { Seekable = false, MaxBytesPerRead = 1, ForbidSynchronousReads = asynchronous, ForbidAsynchronousReads = !asynchronous };
        using var input = new ImageInputBuffer(stream, ownsStream: false, context, initialCapacity: 16);
        using var parser = createParser();
        try
        {
            var result = asynchronous ? await ImageInputPump.RunAsync(input, parser, context) : ImageInputPump.Run(input, parser, context);
            return (result, null, stream.BytesRead);
        }
        catch (ImageResourceLimitException exception)
        {
            return (0, exception, stream.BytesRead);
        }
    }

    private static (int Result, ImageResourceLimitException? Exception) RunOnSpan(byte[] data, long maxEncodedBytes, Func<ImageParser<int>> createParser)
    {
        using var parser = createParser();
        try
        {
            return (ImageInputPump.Run(data, parser, CreateContext(maxEncodedBytes)), null);
        }
        catch (ImageResourceLimitException exception)
        {
            return (0, exception);
        }
    }

    /// <summary>Consumes a prefix, then needs every remaining byte at once: a structure located from the end of the input.</summary>
    private sealed class TailParser(int prefix) : ImageParser<int>(ImageFormat.Png)
    {
        private int _prefixLeft = prefix;
        private int _tail;

        public override ParseStatus Parse(ReadOnlySpan<byte> buffer, bool isEndOfInput, out int consumed)
        {
            consumed = Math.Min(_prefixLeft, buffer.Length);
            _prefixLeft -= consumed;
            if (_prefixLeft > 0)
                return ParseStatus.NeedMoreData(1);

            var tail = buffer[consumed..];
            if (!isEndOfInput)
                return ParseStatus.NeedMoreDataOrEnd(tail.Length + 1);

            _tail = tail.Length;
            consumed = buffer.Length;
            return ParseStatus.Complete;
        }

        public override int GetResult() => _tail;
    }

    /// <summary>Needs the end of the input, and asks for it with a request the limit can never hold.</summary>
    private sealed class EndParser(int request) : ImageParser<int>(ImageFormat.Png)
    {
        private int _length;

        public override ParseStatus Parse(ReadOnlySpan<byte> buffer, bool isEndOfInput, out int consumed)
        {
            consumed = 0;
            if (!isEndOfInput)
                return ParseStatus.NeedMoreDataOrEnd(request);

            _length = buffer.Length;
            consumed = buffer.Length;
            return ParseStatus.Complete;
        }

        public override int GetResult() => _length;
    }

    /// <summary>Consumes everything and always needs one more byte: the end of the input is truncation.</summary>
    private sealed class ConsumingParser() : ImageParser<int>(ImageFormat.Png)
    {
        public override ParseStatus Parse(ReadOnlySpan<byte> buffer, bool isEndOfInput, out int consumed)
        {
            consumed = buffer.Length;
            return ParseStatus.NeedMoreData(1);
        }

        public override int GetResult() => 0;
    }

    private sealed class YieldingParser() : ImageParser<int>(ImageFormat.Png)
    {
        private int _total;

        public override ParseStatus Parse(ReadOnlySpan<byte> buffer, bool isEndOfInput, out int consumed)
        {
            // Bounded work per call: consume at most 7 bytes, then yield
            consumed = Math.Min(7, buffer.Length);
            _total += consumed;
            if (_total == 100)
                return ParseStatus.Complete;

            return ParseStatus.NeedMoreData(1);
        }

        public override int GetResult() => _total;
    }

    private sealed class StuckParser() : ImageParser<int>(ImageFormat.Png)
    {
        public override ParseStatus Parse(ReadOnlySpan<byte> buffer, bool isEndOfInput, out int consumed)
        {
            consumed = 0;
            return ParseStatus.NeedMoreData(1);
        }

        public override int GetResult() => 0;
    }

    private sealed class GreedyParser() : ImageParser<int>(ImageFormat.Png)
    {
        public override ParseStatus Parse(ReadOnlySpan<byte> buffer, bool isEndOfInput, out int consumed)
        {
            consumed = buffer.Length + 1;
            return ParseStatus.Complete;
        }

        public override int GetResult() => 0;
    }

    private sealed class FixedRequestParser(int required) : ImageParser<int>(ImageFormat.Png)
    {
        public override ParseStatus Parse(ReadOnlySpan<byte> buffer, bool isEndOfInput, out int consumed)
        {
            consumed = 0;
            return buffer.Length >= required ? ParseStatus.Complete : ParseStatus.NeedMoreData(required);
        }

        public override int GetResult() => required;
    }

    /// <summary>A seekable stream that reports a shorter length than it has bytes, like a file that is still being written.</summary>
    private sealed class GrowingStream(byte[] data, long reportedLength) : MemoryStream(data, writable: false)
    {
        public override long Length => reportedLength;
    }

    private sealed class UnreadableLengthFileStream(string path) : FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read)
    {
        public bool IsDisposed { get; private set; }

        public override long Length => throw new IOException("Injected length failure.");

        protected override void Dispose(bool disposing)
        {
            IsDisposed = true;
            base.Dispose(disposing);
        }
    }

    private sealed class FeedStream : Stream
    {
        private readonly Queue<byte> _bytes = new();

        public int StarvedReads { get; private set; }

        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => throw new NotSupportedException();

        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

        public void Push(ReadOnlySpan<byte> data)
        {
            foreach (var value in data)
            {
                _bytes.Enqueue(value);
            }
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            var read = 0;
            while (read < count && _bytes.Count > 0)
            {
                buffer[offset + read++] = _bytes.Dequeue();
            }

            if (read == 0)
            {
                StarvedReads++;
            }

            return read;
        }

        public override void Flush()
        {
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
