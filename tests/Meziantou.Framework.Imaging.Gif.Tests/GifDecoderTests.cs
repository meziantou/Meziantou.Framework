using System.Security.Cryptography;
using Meziantou.Framework.Imaging.Internals;
using Meziantou.Framework.Imaging.Metadata;
using Meziantou.Framework.Imaging.TestHarness.Adapters;
using Meziantou.Framework.Imaging.TestHarness.Streams;
using Meziantou.Framework.Imaging.Tests.Codecs;

namespace Meziantou.Framework.Imaging.Tests;

/// <summary>
/// GIF decoding on synthetic inputs assembled by
/// <see cref="GifTestBuilder"/> with an independent test LZW encoder: hand-computed displayed frames for transparency, every
/// disposal (including the undefined values), partial and clipped rectangles and palette changes; LZW clear/end codes, code
/// growth, deferred clears and malformed streams; loop and timing conventions; compositor independence from caller edits;
/// faults, frame-limit prefixes, budgets, bounded sequential memory and cancellation. The corpus conformance tests compare the
/// same decoder with the externally cross-checked fixtures.
/// </summary>
public sealed class GifDecoderTests
{
    private static readonly Rgba32 R = new(255, 0, 0, 255);
    private static readonly Rgba32 G = new(0, 255, 0, 255);
    private static readonly Rgba32 B = new(0, 0, 255, 255);
    private static readonly Rgba32 W = new(255, 255, 255, 255);
    private static readonly Rgba32 K = new(0, 0, 0, 255);
    private static readonly Rgba32 Y = new(255, 255, 0, 255);
    private static readonly Rgba32 M = new(255, 0, 255, 255);
    private static readonly Rgba32 C = new(0, 255, 255, 255);
    private static readonly Rgba32 O = new(255, 128, 0, 255);
    private static readonly Rgba32 T = new(0, 0, 0, 0);

    /// <summary>Global palette: index 7 is the transparent index of the compositing animation (its color is never shown).</summary>
    private static readonly Rgba32[] Palette = [R, G, B, W, K, Y, M, new(1, 2, 3, 255)];

    /// <summary>The displayed frames of <see cref="CreateCompositingAnimation"/>, written by hand from the image instructions.</summary>
    private static readonly Rgba32[][] CompositingFrames =
    [
        [R, G, B, W, K, Y, M, R, G, B, W, K],
        [R, G, R, W, K, W, M, R, G, B, W, K], // transparent pixels keep G and M; then disposal 2 clears the 2x2 rectangle
        [R, T, T, W, K, T, C, O, G, B, O, C], // local palette, clipped at the right edge; then disposal 3 restores the rectangle
        [R, T, T, W, K, T, T, R, W, B, W, K], // no Graphic Control Extension: zero duration, no disposal
        [R, T, T, W, K, T, T, R, W, B, W, R], // full-canvas transparent image; the undefined disposal 4 restores the previous canvas
        [R, T, T, M, K, T, T, R, W, B, W, K], // the last disposal (2) has no visible effect
    ];

    private static readonly FrameDuration[] CompositingDurations = [new(1, 10), FrameDuration.Zero, new(7, 100), FrameDuration.Zero, new(1, 50), new(65535, 100)];

    private static readonly ImageConfiguration LenientConfiguration = new() { DecodingStrictness = DecodingStrictness.Lenient };

    public static TheoryData<InputVariant> Variants => [.. InputVariants.All];

    public static TheoryData<InputVariant> ReaderVariants => [.. InputVariants.ReaderVariants];

    [Theory]
    [MemberData(nameof(Variants))]
    public async Task EagerLoadsCompositeTransparencyDisposalAndPalettes(InputVariant variant)
    {
        using var image = await InputVariants.LoadAsync<Rgba32>(variant, CreateCompositingAnimation(), ImageFormat.Gif, options: null, XunitCancellationToken);
        Assert.Equal(CompositingFrames.Length, image.Frames.Count);
        Assert.Null(image.PosterFrame);
        Assert.NotNull(image.Animation);
        Assert.Null(image.Animation.TotalPlays);
        for (var i = 0; i < CompositingFrames.Length; i++)
        {
            Assert.Equal(CompositingFrames[i], GetPixels(image.Frames[i]));
            Assert.Equal(CompositingDurations[i], image.Frames[i].Metadata.Duration);
        }

        using var untyped = Image.Load(CreateCompositingAnimation());
        Assert.Equal(PixelFormat.Rgba32, untyped.PixelFormat);
        Assert.Equal(ImageFormat.Gif, untyped.Metadata.SourceFormat);
        using var wide = Image.Load<Rgba64>(CreateCompositingAnimation());
        var pixels = new Rgba64[12];
        wide.Frames[2].CopyPixelDataTo(pixels);
        Assert.Equal(CompositingFrames[2].Select(p => new Rgba64((ushort)(p.R * 257), (ushort)(p.G * 257), (ushort)(p.B * 257), (ushort)(p.A * 257))), pixels);
    }

    [Theory]
    [MemberData(nameof(ReaderVariants))]
    public async Task ReadersProduceTheSameFramesAsEagerLoads(InputVariant variant)
    {
        await InputVariants.ReadAsync<Rgba32, int>(variant, CreateCompositingAnimation(), ImageFormat.Gif, options: null, async (reader, asynchronous) =>
        {
            Assert.Null(reader.Info.FrameCount); // never guessed from a GIF header
            Assert.True(reader.Info.IsAnimated); // a loop extension precedes the first image
            Assert.Null(reader.Info.Animation?.TotalPlays);
            Assert.Null(asynchronous ? await reader.ReadPosterFrameAsync(XunitCancellationToken) : reader.ReadPosterFrame());
            for (var i = 0; i < CompositingFrames.Length; i++)
            {
                using var frame = asynchronous ? await reader.ReadFrameAsync(XunitCancellationToken) : reader.ReadFrame();
                Assert.NotNull(frame);
                Assert.Single(frame.Frames);
                Assert.Null(frame.Animation);
                Assert.Equal(CompositingFrames[i], GetPixels(frame.Frames[0]));
                Assert.Equal(CompositingDurations[i], frame.Frames[0].Metadata.Duration);
            }

            Assert.Null(asynchronous ? await reader.ReadFrameAsync(XunitCancellationToken) : reader.ReadFrame());
            return 0;
        }, XunitCancellationToken);
    }

    [Fact]
    public void CallerEditsOfReturnedFramesNeverReachTheCompositor()
    {
        using (var reader = Image.OpenReader<Rgba32>(new MemoryStream(CreateCompositingAnimation())))
        {
            for (var i = 0; i < CompositingFrames.Length; i++)
            {
                using var frame = reader.ReadFrame();
                Assert.NotNull(frame);
                Assert.Equal(CompositingFrames[i], GetPixels(frame.Frames[0]));
                Fill(frame.Frames[0], new Rgba32(1, 2, 3, 4));
            }
        }

        using (var reader = Image.OpenReader<Rgba32>(new MemoryStream(CreateCompositingAnimation())))
        {
            using var destination = new Image<Rgba32>(4, 3);
            var storage = destination.Frames[0];
            for (var i = 0; i < CompositingFrames.Length; i++)
            {
                Fill(destination.Frames[0], new Rgba32(200, 100, 50, 25));
                destination.Frames[0].Metadata.Duration = new FrameDuration(123, 1);
                Assert.True(reader.ReadFrameInto(destination));
                Assert.Same(storage, destination.Frames[0]);
                Assert.Equal(CompositingFrames[i], GetPixels(destination.Frames[0]));
                Assert.Equal(CompositingDurations[i], destination.Frames[0].Metadata.Duration);
            }

            Fill(destination.Frames[0], W);
            Assert.False(reader.ReadFrameInto(destination));
            Assert.All(GetPixels(destination.Frames[0]), pixel => Assert.Equal(W, pixel));
        }

        // Eager frames are independent copies too
        using var image = Image.Load<Rgba32>(CreateCompositingAnimation());
        Fill(image.Frames[0], W);
        Assert.Equal(CompositingFrames[1], GetPixels(image.Frames[1]));
    }

    [Theory]
    [InlineData(0, false, false, (int)AnimationDisposal.None)]
    [InlineData(1, false, false, (int)AnimationDisposal.None)]
    [InlineData(2, false, false, (int)AnimationDisposal.ClearToTransparent)]
    [InlineData(2, true, false, (int)AnimationDisposal.ClearToTransparent)]
    [InlineData(3, false, false, (int)AnimationDisposal.RestorePrevious)]
    [InlineData(3, true, false, (int)AnimationDisposal.ClearToTransparent)] // the initial canvas is transparent black
    [InlineData(4, false, false, (int)AnimationDisposal.RestorePrevious)]   // undefined: Chromium, Firefox and ImageIO restore
    [InlineData(5, false, false, (int)AnimationDisposal.None)]
    [InlineData(6, false, false, (int)AnimationDisposal.None)]
    [InlineData(7, false, false, (int)AnimationDisposal.None)]
    [InlineData(2, false, true, (int)AnimationDisposal.None)]               // nothing is displayed after the last frame
    [InlineData(3, false, true, (int)AnimationDisposal.None)]
    public void DisposalMethodsMapToCompositorDisposals(int method, bool isFirstFrame, bool isLastFrame, int expected)
    {
        Assert.Equal((AnimationDisposal)expected, GifDecoder.GetDisposal(method, isFirstFrame, isLastFrame));
        Assert.Equal(method is 4 ? 3 : method is > 4 ? 0 : method, GifGraphicControl.GetEffectiveDisposalMethod(method));
    }

    [Fact]
    public void BackgroundColorIndexIsNeverPainted()
    {
        // The background index (2, blue) and the palette color of the transparent index are never shown: the initial canvas
        // and "restore to background" are transparent black, with or without a transparent index
        var data = new GifTestBuilder(3, 1, Palette, backgroundIndex: 2)
            .GraphicControl(disposal: 2, delay: 1).Image(1, 0, 1, 1, [0], minimumCodeSize: 3)
            .GraphicControl(disposal: 3, delay: 1).Image(0, 0, 1, 1, [1], minimumCodeSize: 3)
            .GraphicControl(disposal: 0, delay: 1, transparentIndex: 7).Image(0, 0, 3, 1, [7, 3, 7], minimumCodeSize: 3)
            .ToArray();
        using var image = Image.Load<Rgba32>(data);
        Assert.Equal([T, R, T], GetPixels(image.Frames[0]));
        Assert.Equal([G, T, T], GetPixels(image.Frames[1]));
        Assert.Equal([T, W, T], GetPixels(image.Frames[2]));
        Assert.Equal(1, image.Animation!.TotalPlays); // several images without loop extension: played once
    }

    [Fact]
    public void RectanglesAreClippedToTheLogicalScreen()
    {
        var data = new GifTestBuilder(2, 2, Palette)
            .Image(0, 0, 3, 3, [0, 1, 2, 3, 4, 5, 6, 0, 1], minimumCodeSize: 3)          // larger than the screen
            .GraphicControl(disposal: 2, delay: 0).Image(1, 1, 2, 2, [2, 2, 2, 2], minimumCodeSize: 3) // partly outside
            .GraphicControl(disposal: 3, delay: 0).Image(9, 9, 1, 1, [1], minimumCodeSize: 3)       // entirely outside
            .Image(0, 0, 1, 1, [6], minimumCodeSize: 3)
            .ToArray();
        using var image = Image.Load<Rgba32>(data);
        Assert.Equal(4, image.Frames.Count);
        Assert.Equal([R, G, W, K], GetPixels(image.Frames[0]));
        Assert.Equal([R, G, W, B], GetPixels(image.Frames[1]));
        Assert.Equal([R, G, W, T], GetPixels(image.Frames[2])); // displayed frame of an image outside the screen: the canvas
        Assert.Equal([M, G, W, T], GetPixels(image.Frames[3]));
    }

    [Fact]
    public void InterlacedRowsArePlacedByPass()
    {
        for (var height = 1; height <= 20; height++)
        {
            int pass = 0, passRow = 0;
            var rows = Enumerable.Range(0, height).Select(_ => GifDecoder.GetInterlacedRow(height, ref pass, ref passRow)).ToArray();
            Assert.Equal(GifTestBuilder.InterlacedRowOrder(height), rows);
            Assert.Equal(Enumerable.Range(0, height), rows.Order());
        }

        // Each row has its own color: any misplaced row is visible
        foreach (var height in new[] { 1, 2, 3, 4, 5, 8, 9, 17 })
        {
            var indices = Enumerable.Range(0, height * 3).Select(i => (byte)(i / 3 % 7)).ToArray();
            var data = new GifTestBuilder(3, height, Palette).Image(0, 0, 3, height, indices, minimumCodeSize: 3, interlaced: true).ToArray();
            using var image = Image.Load<Rgba32>(data);
            Assert.Equal(indices.Select(i => Palette[i]), GetPixels(image.Frames[0]));
        }
    }

    public static TheoryData<int, int, string> LzwCases()
    {
        var data = new TheoryData<int, int, string>();
        foreach (var minimumCodeSize in new[] { 1, 2, 3, 4, 7, 8 })
        {
            foreach (var mode in new[] { "default", "no-initial-clear", "double-clear", "deferred-clear", "clear-every-5", "clear-every-254", "no-end-code", "codes-after-end", "byte-sub-blocks", "runs" })
            {
                data.Add(minimumCodeSize, minimumCodeSize == 1 ? 2 : 1 << Math.Min(minimumCodeSize, 8), mode);
            }
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(LzwCases))]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    public void LzwStreamsDecodeToTheEncodedIndices(int minimumCodeSize, int colors, string mode)
    {
        // 160x120 random indices fill the 4096-entry table several times at every minimum code size
        const int Width = 160;
        const int Height = 120;
        var random = new Random(minimumCodeSize * 31 + mode.Length);
        var indices = new byte[Width * Height];
        for (var i = 0; i < indices.Length; i++)
        {
            indices[i] = mode == "runs" && i % 997 < 500 ? (byte)(i / 997 % colors) : (byte)random.Next(colors);
        }

        var options = mode switch
        {
            "no-initial-clear" => new GifLzwTestOptions { LeadingClearCodes = 0 },
            "double-clear" => new GifLzwTestOptions { LeadingClearCodes = 2, ClearInterval = 100 },
            "deferred-clear" => new GifLzwTestOptions { ClearWhenFull = false },
            "clear-every-5" => new GifLzwTestOptions { ClearInterval = 5 },
            "clear-every-254" => new GifLzwTestOptions { ClearInterval = 254 },
            "no-end-code" => new GifLzwTestOptions { EndCode = false },
            "codes-after-end" => new GifLzwTestOptions { CodesAfterEnd = [0, 1, 0, 1] },
            _ => new GifLzwTestOptions(),
        };

        var palette = Enumerable.Range(0, colors).Select(i => new Rgba32((byte)i, (byte)(255 - i), (byte)(i * 7), 255)).ToArray();
        var data = new GifTestBuilder(Width, Height, palette).Image(0, 0, Width, Height, indices, minimumCodeSize, lzw: options, subBlockSize: mode == "byte-sub-blocks" ? 1 : 255).ToArray();
        using var image = Image.Load<Rgba32>(data);
        Assert.Equal(indices.Select(i => palette[i]), GetPixels(image.Frames[0]));
    }

    [Theory]
    [InlineData(1, 1)]
    [InlineData(3, 1)]
    [InlineData(4096, 1)]
    [InlineData(3, 9)]
    [InlineData(4096, 13)]
    [InlineData(1, 64)]
    [InlineData(4096, 100_000)]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    public void LzwDecoderResumesStringsAcrossOutputBuffersAndInputPieces(int outputChunk, int pieceLength)
    {
        // Long KwKwK strings (constant runs) cross output buffers; the input arrives in pieces (one byte at a time, or pieces
        // long enough to be read 8 bytes at a time)
        var random = new Random(outputChunk);
        var indices = Enumerable.Range(0, 20000).Select(i => i < 9000 ? (byte)0 : (byte)random.Next(4)).ToArray();
        var encoded = GifLzwTestEncoder.Encode(indices, 2, new GifLzwTestOptions { ClearWhenFull = false });
        using var decoder = new GifLzwDecoder(new AllocationScope(new ImageResourceLimits()));
        decoder.Reset(2);
        var output = new byte[indices.Length];
        var written = 0;
        for (var i = 0; i < encoded.Length; i += pieceLength)
        {
            var length = Math.Min(pieceLength, encoded.Length - i);
            ReadOnlySpan<byte> piece = encoded.AsSpan(i, length);
            while (written < output.Length)
            {
                var count = decoder.Decode(ref piece, output.AsSpan(written, Math.Min(outputChunk, output.Length - written)));
                written += count;
                if (count == 0)
                    break;
            }

            if (written == output.Length)
            {
                // The rest of the stream (from the first unconsumed byte) holds only the end code
                ReadOnlySpan<byte> rest = encoded.AsSpan(i + length - piece.Length);
                decoder.ReadTrailer(ref rest);
                break;
            }
        }

        Assert.Equal(indices, output);
        Assert.True(decoder.IsEnded);
    }

    [Theory]
    [InlineData(1, 384, 255)]
    [InlineData(1, 100, 7)]
    [InlineData(2, 384, 100_000)]
    [InlineData(15, 384, 255)]
    [InlineData(17, 1000, 100_000)]
    [InlineData(37, 100_000, 100_000)]
    [InlineData(200, 5, 3)]
    public void LzwDecoderExpandsRepeatedStringsAcrossRows(int period, int rowLength, int pieceLength)
    {
        // Runs and periodic indices are strings that extend the previous one (KwKwK): short, longer than a vector, and longer
        // than a row, whose end is kept for the next one. The bytes after each row are never written
        const int Length = 60_000;
        var indices = Enumerable.Range(0, Length).Select(i => (byte)(i % period)).ToArray();
        var encoded = GifLzwTestEncoder.Encode(indices, 8, new GifLzwTestOptions());
        using var decoder = new GifLzwDecoder(new AllocationScope(new ImageResourceLimits()));
        decoder.Reset(8);
        var actual = new List<byte>();
        var row = new byte[rowLength + 16];
        var fill = 0;
        foreach (var chunk in encoded.Chunk(pieceLength))
        {
            ReadOnlySpan<byte> piece = chunk;
            while (true)
            {
                row.AsSpan(rowLength).Fill(0xCD);
                fill += decoder.Decode(ref piece, row.AsSpan(fill, rowLength - fill));
                Assert.Equal(-1, row.AsSpan(rowLength).IndexOfAnyExcept((byte)0xCD));
                if (fill < rowLength)
                    break;

                actual.AddRange(row.AsSpan(0, rowLength));
                fill = 0;
            }

            Assert.True(piece.IsEmpty);
        }

        actual.AddRange(row.AsSpan(0, fill));
        Assert.Equal(indices, actual);
        Assert.True(decoder.IsEnded);
    }

    public static TheoryData<string, int, int, (int Code, int Size)[]> MalformedLzwStreams => new()
    {
        // Minimum code size 2: clear 4, end 5, first table code 6, 3-bit codes
        { "code above the next table code", 2, 1, [(4, 3), (0, 3), (7, 3), (5, 3)] },
        { "table code right after a clear code", 2, 1, [(4, 3), (6, 3), (5, 3)] },
        { "end code before the last pixel", 2, 2, [(4, 3), (0, 3), (1, 3), (5, 3)] },
        { "end of data before the last pixel", 10, 1, [(4, 3), (0, 3), (1, 3)] },
        { "index outside the color table", 2, 1, [(4, 3), (0, 3), (3, 3), (5, 3)] },
    };

    [Theory]
    [MemberData(nameof(MalformedLzwStreams))]
    public void MalformedLzwStreamsAreInvalidAndFaultReaders(string description, int width, int height, (int Code, int Size)[] codes)
    {
        var palette = new[] { R, G };
        var data = new GifTestBuilder(width, height, palette).Loop(0).Image(0, 0, width, height, new byte[width * height], minimumCodeSize: 2).ImageCodes(0, 0, width, height, 2, codes).ToArray();
        var exception = Assert.Throws<InvalidImageContentException>(() => Image.Load(data));
        Assert.Equal(ImageFormat.Gif, exception.Format);

        // Full scans validate the container only: the datastream is never decoded
        Assert.Equal(2, Image.Identify(data, new ImageIdentifyOptions { Mode = ImageIdentifyMode.FullScan }).FrameCount);

        // Readers return the valid first frame, then fault: never a clean end
        using var reader = Image.OpenReader<Rgba32>(new MemoryStream(data));
        using (var first = reader.ReadFrame())
        {
            Assert.NotNull(first);
        }

        Assert.Throws<InvalidImageContentException>(() => reader.ReadFrame());
        Assert.Throws<InvalidOperationException>(() => reader.ReadFrame());
        Assert.Equal(0, reader.Core.Scope.GetLiveBytes(AllocationKind.CompositorState));
        Assert.NotEmpty(description);
    }

    [Theory]
    [InlineData(DecodingStrictness.Strict, false)]
    [InlineData(DecodingStrictness.Strict, true)]
    [InlineData(DecodingStrictness.Lenient, false)]
    [InlineData(DecodingStrictness.Lenient, true)]
    public void LiteralCodesThatAreNotAByteAreInvalid(DecodingStrictness strictness, bool afterClearCode)
    {
        // Minimum code size 9: clear 512, end 513, 10-bit codes, and literals that no color table of 256 entries has. The low
        // byte of 300 is an entry of the table: the decoders do not agree on such a file, and the index is never truncated
        var palette = Enumerable.Range(0, 256).Select(i => new Rgba32((byte)i, (byte)(255 - i), 7)).ToArray();
        var options = new ImageDecodeOptions { Configuration = new ImageConfiguration { DecodingStrictness = strictness } };
        using (var valid = Image.Load<Rgba32>(Create(44), options))
        {
            Assert.Equal(palette[44], valid.Frames[0][1, 0]);
        }

        foreach (var code in new[] { 256, 300, 511 })
        {
            Assert.Throws<InvalidImageContentException>(() => Image.Load(Create(code), options));
        }

        byte[] Create(int code) => new GifTestBuilder(2, 1, palette)
            .ImageCodes(0, 0, 2, 1, 9, afterClearCode ? [(512, 10), (1, 10), (512, 10), (code, 10), (513, 10)] : [(512, 10), (1, 10), (code, 10), (513, 10)])
            .ToArray();
    }

    [Fact]
    public void EndCodesPaddingAndTrailingDataAreTolerated()
    {
        var palette = new[] { R, G };

        // No end code: the zero bits padding the last byte form a data code, which is padding when nothing follows
        var missingEnd = new GifTestBuilder(2, 1, palette).ImageCodes(0, 0, 2, 1, 2, (4, 3), (0, 3), (1, 3)).ToArray();
        using (var image = Image.Load<Rgba32>(missingEnd))
        {
            Assert.Equal([R, G], GetPixels(image.Frames[0]));
        }

        // Data after the end code (same byte and later sub-blocks) is ignored; clear codes may precede the end code
        var trailing = new GifTestBuilder(2, 1, palette).ImageCodes(0, 0, 2, 1, 2, (4, 3), (0, 3), (1, 3), (4, 3), (4, 3), (5, 3), (7, 3), (7, 3), (2, 3)).ToArray();
        using (var image = Image.Load<Rgba32>(trailing))
        {
            Assert.Equal([R, G], GetPixels(image.Frames[0]));
        }

        // After the last pixel, nothing more is decoded, as browsers do: more indices than pixels, a string longer than the
        // pixels that remain (cut), and a stream that is reset and goes on (as reset-no-gce.gif of the Web Platform Tests)
        foreach (var (codes, expected) in new[]
        {
            (((int, int)[])[(4, 3), (0, 3), (1, 3), (2, 3), (5, 3)], (Rgba32[])[R, G]),
            ([(4, 3), (0, 3), (6, 3), (5, 3)], [R, R]),
            ([(4, 3), (0, 3), (1, 3), (0, 3), (0, 3), (0, 3), (1, 3)], [R, G]),
            ([(4, 3), (1, 3), (0, 3), (4, 3), (1, 3), (1, 3), (1, 3), (1, 3), (1, 3)], [G, R]),
        })
        {
            var data = new GifTestBuilder(2, 1, palette).ImageCodes(0, 0, 2, 1, 2, codes).ToArray();
            using var image = Image.Load<Rgba32>(data);
            Assert.Equal(expected, GetPixels(image.Frames[0]));
        }

        // An empty image rectangle: only a clear and an end code
        var empty = new GifTestBuilder(2, 1, palette).Image(0, 0, 2, 1, [1, 0], 2).Image(1, 0, 0, 0, [], 2).ToArray();
        using (var image = Image.Load<Rgba32>(empty))
        {
            Assert.Equal([G, R], GetPixels(image.Frames[1]));
        }

        // The transparent index needs no color table entry
        var transparent = new GifTestBuilder(2, 1, palette).GraphicControl(0, 0, transparentIndex: 3).ImageCodes(0, 0, 2, 1, 2, (4, 3), (3, 3), (1, 3), (5, 3)).ToArray();
        using (var image = Image.Load<Rgba32>(transparent))
        {
            Assert.Equal([T, G], GetPixels(image.Frames[0]));
        }

        // An image without any color table is invalid
        var noTable = new GifTestBuilder(2, 1).Image(0, 0, 2, 1, [0, 1], 2).ToArray();
        Assert.Throws<InvalidImageContentException>(() => Image.Load(noTable));
    }

    [Fact]
    public void LoopExtensionsNormalizeToTotalPlays()
    {
        static byte[] Animation(Action<GifTestBuilder> before, Action<GifTestBuilder>? between = null, int images = 2)
        {
            var builder = new GifTestBuilder(1, 1, Palette);
            before(builder);
            for (var i = 0; i < images; i++)
            {
                builder.GraphicControl(1, 3).Image(0, 0, 1, 1, [(byte)i], 3);
                if (i == 0)
                {
                    between?.Invoke(builder);
                }
            }

            return builder.ToArray();
        }

        // NETSCAPE2.0 stores repetitions: 0 = infinite, L = L + 1 plays; no extension = 1 play (Apple ImageIO reports the same)
        Assert.Null(Load(Animation(b => b.Loop(0))).TotalPlays);
        Assert.Equal(2, Load(Animation(b => b.Loop(1))).TotalPlays);
        Assert.Equal(65536, Load(Animation(b => b.Loop(65535))).TotalPlays);
        Assert.Equal(1, Load(Animation(_ => { })).TotalPlays);
        Assert.Equal(5, Load(Animation(b => b.Loop(4, "ANIMEXTS1.0"))).TotalPlays);

        // A single image with a loop extension is a one-frame animation; without one it is a still image
        Assert.Equal(4, Load(Animation(b => b.Loop(3), images: 1)).TotalPlays);
        using (var still = Image.Load(Animation(_ => { }, images: 1)))
        {
            Assert.Null(still.Animation);
            Assert.False(still.IsAnimated);
        }

        // The last loop extension wins (FFmpeg, ImageIO), also after the first image; readers only know the header
        var late = Animation(b => b.Loop(2), b => b.Loop(6));
        Assert.Equal(7, Load(late).TotalPlays);
        Assert.Equal(3, Image.Identify(late).Animation?.TotalPlays);
        Assert.Equal(7, Image.Identify(late, new ImageIdentifyOptions { Mode = ImageIdentifyMode.FullScan }).Animation?.TotalPlays);
        var onlyLate = Animation(_ => { }, b => b.Loop(6));
        using (var reader = Image.OpenReader<Rgba32>(new MemoryStream(onlyLate)))
        {
            Assert.Null(reader.Info.IsAnimated);
            Assert.Null(reader.Info.Animation);
        }

        Assert.Equal(7, Load(onlyLate).TotalPlays);

        // Other NETSCAPE2.0 sub-blocks (buffering, id 2) are not loop counts
        using (var buffering = Image.Load(Animation(b => b.Application("NETSCAPE2.0", [2, 0, 1, 0, 0]), images: 1)))
        {
            Assert.Null(buffering.Animation);
        }

        static AnimationMetadata Load(byte[] data)
        {
            using var image = Image.Load(data);
            return image.Animation ?? throw new InvalidOperationException("Not animated.");
        }
    }

    [Fact]
    public void DurationsAreExactHundredths()
    {
        var data = new GifTestBuilder(1, 1, Palette)
            .GraphicControl(1, 0).Image(0, 0, 1, 1, [0], 3)
            .GraphicControl(1, 1).Image(0, 0, 1, 1, [1], 3)
            .GraphicControl(1, 7).Image(0, 0, 1, 1, [2], 3)
            .GraphicControl(1, 65535).Image(0, 0, 1, 1, [3], 3)
            .Image(0, 0, 1, 1, [4], 3)
            .ToArray();
        using var image = Image.Load(data);
        Assert.Equal([FrameDuration.Zero, new(1, 100), new(7, 100), new(65535, 100), FrameDuration.Zero], image.Frames.Select(f => f.Metadata.Duration));
        Assert.Equal(TimeSpan.FromMilliseconds(70), image.Frames[2].Metadata.Duration.ToTimeSpan()); // no minimum-delay heuristic
    }

    [Theory]
    [InlineData(0)]
    [InlineData(10)]
    public void TheUserInputFlagOfAFrameIsKept(int delay)
    {
        // GIF89a section 23: bit 1 of the packed field; the delay is the one of a frame that does not wait for the user
        var data = new SyntheticImages.GifBuilder().Header(2, 2)
            .Raw([0x21, 0xF9, 4, 0b0000_0110, (byte)delay, 0, 0, 0]).Image(0, 0, 2, 2)
            .Raw([0x21, 0xF9, 4, 0b0000_0100, (byte)delay, 0, 0, 0]).Image(0, 0, 2, 2)
            .Raw([0x21, 0xF9, 4, 0b0000_1010, 5, 0, 0, 0]).Image(0, 0, 2, 2)
            .Image(0, 0, 2, 2)
            .Trailer().ToArray();
        bool[] expected = [true, false, true, false];
        FrameDuration[] durations = [new(delay, 100), new(delay, 100), new(5, 100), FrameDuration.Zero];
        Assert.Equal(4, Image.Identify(data, new ImageIdentifyOptions { Mode = ImageIdentifyMode.FullScan }).FrameCount);

        using var image = Image.Load(data);
        Assert.Equal(expected, GetFlags(image));
        Assert.Equal(durations, image.Frames.Select(frame => frame.Metadata.Duration));
        using (var clone = image.Clone())
        using (var converted = image.CloneAs<Rgb24>())
        {
            Assert.Equal(expected, GetFlags(clone));
            Assert.Equal(expected, GetFlags(converted));
        }

        using (var reader = Image.OpenReader<Rgba32>(new MemoryStream(data)))
        {
            foreach (var value in expected)
            {
                using var frame = reader.ReadFrame();
                Assert.Equal(value, frame?.Frames[0].Metadata.WaitsForUserInput);
            }
        }

        using (var reader = Image.OpenReader<Rgba32>(new MemoryStream(data)))
        using (var destination = new Image<Rgba32>(2, 2))
        {
            foreach (var value in expected)
            {
                Assert.True(reader.ReadFrameInto(destination));
                Assert.Equal(value, destination.Frames[0].Metadata.WaitsForUserInput);
            }
        }

        static IEnumerable<bool> GetFlags(Image image) => image.Frames.Select(frame => frame.Metadata.WaitsForUserInput);
    }

    [Fact]
    public void ExtensionsAreSkippedOrRejectedAndCommentsBecomeMetadata()
    {
        var data = new GifTestBuilder(2, 1, Palette)
            .Comment("before")
            .Extension(0x99, [1, 2, 3], [4])
            .Application("MGK8BIM0000", [(byte)'<', (byte)'x', (byte)'/', (byte)'>'])
            .Image(0, 0, 2, 1, [0, 1], 3)
            .Comment("between")
            .Extension(0x42)
            .Image(0, 0, 1, 1, [2], 3)
            .Comment("after")
            .ToArray();
        using (var image = Image.Load<Rgba32>(data))
        {
            Assert.Equal(["before", "between", "after"], image.Metadata.TextEntries.Select(entry => entry.Value));
            Assert.All(image.Metadata.TextEntries, entry => Assert.Equal(ImageTextEntry.CommentKeyword, entry.Keyword));
            Assert.Equal([B, G], GetPixels(image.Frames[1]));
        }

        // Readers carry the header metadata (comments before the first image)
        using (var reader = Image.OpenReader<Rgba32>(new MemoryStream(data)))
        {
            using var frame = reader.ReadFrame();
            Assert.Equal(["before"], frame!.Metadata.TextEntries.Select(entry => entry.Value));
        }

        // A plain-text extension needs text rendering: unsupported, also after the first image (readers fault there)
        var plainText = new GifTestBuilder(2, 1, Palette).Image(0, 0, 2, 1, [0, 1], 3).Extension(0x01, new byte[12], [(byte)'h', (byte)'i']).Image(0, 0, 2, 1, [1, 0], 3).ToArray();
        var exception = Assert.Throws<UnsupportedImageFeatureException>(() => Image.Load(plainText));
        Assert.Equal("GIF plain text extension", exception.Feature);
        using (var reader = Image.OpenReader<Rgba32>(new MemoryStream(plainText)))
        {
            using (var first = reader.ReadFrame())
            {
                Assert.NotNull(first);
            }

            Assert.Throws<UnsupportedImageFeatureException>(() => reader.ReadFrame());
            Assert.Throws<InvalidOperationException>(() => reader.ReadFrame());
        }
    }

    [Fact]
    public void XmpAndIccApplicationExtensionsBecomeMetadata()
    {
        // ImageMagick 7.1.1-32 wrote the ICC profile (ICCRGBG1012) and exiftool 12.80 the XMP packet (XMP DataXMP) of this
        // 4x2 file: "magick -size 4x2 xc:red -fill blue -draw 'point 1,0' -profile srgb.icc -set comment hi im.gif", then
        // "exiftool '-xmp<=x.xmp' im.gif". "magick im.gif icc:-" and "exiftool -b -icc_profile" give the 588 bytes of the
        // profile, "exiftool -b -xmp" the 279 bytes of the packet; their SHA-256 digests are below.
        var data = Convert.FromBase64String(ExifToolXmpAndImageMagickIccGif);
        using (var image = Image.Load<Rgba32>(data))
        {
            Assert.Equal("a6be9309504ef42abd257c25751693d297c15b5918d835ae9df1f400cb09e790", Convert.ToHexStringLower(SHA256.HashData(image.Metadata.IccProfile!.Data.Span)));
            Assert.Equal("18ad0cfc71905f2b5ced1da6d98b45ff84db7e049923152fddb26426eef05a64", Convert.ToHexStringLower(SHA256.HashData(image.Metadata.XmpProfile!.Data.Span)));
            Assert.Equal(["hi"], image.Metadata.TextEntries.Select(entry => entry.Value));
            Assert.Equal([R, B, R, R, R, R, R, R], GetPixels(image.Frames[0]));
        }

        // Both precede the first image: the header walk and the readers see them
        var info = Image.Identify(data);
        Assert.Equal(588, info.Metadata.IccProfile!.Data.Length);
        Assert.Equal(279, info.Metadata.XmpProfile!.Data.Length);
        using (var reader = Image.OpenReader<Rgba32>(new MemoryStream(data)))
        {
            using var frame = reader.ReadFrame();
            Assert.NotNull(frame);
            Assert.NotNull(reader.Info.Metadata.XmpProfile);
        }

        // An ICC profile after the first image labels the image too; the first extension of each kind wins
        using var source = Image.Load(data);
        var profile = source.Metadata.IccProfile!.Data.ToArray();
        var packet = Encoding.UTF8.GetBytes("<?xpacket begin=\"\uFEFF\" id=\"W5M0MpCehiHzreSzNTczkc9d\"?><x:xmpmeta xmlns:x=\"adobe:ns:meta/\"/><?xpacket end=\"w\"?>");
        var late = new GifTestBuilder(2, 1, Palette)
            .Image(0, 0, 2, 1, [0, 1], 3)
            .Application("XMP DataXMP", RawSubBlocks([.. packet, .. XmpMagicTrailer()]))
            .Application("XMP DataXMP", RawSubBlocks([.. Encoding.UTF8.GetBytes("<x/>"), .. XmpMagicTrailer()]))
            .Application("ICCRGBG1012", profile.Chunk(255).ToArray())
            .ToArray();
        using (var image = Image.Load(late))
        {
            Assert.Equal(profile, image.Metadata.IccProfile!.Data.ToArray());
            Assert.Equal(packet, image.Metadata.XmpProfile!.Data.ToArray());
        }

        // A packet of several kilobytes grows the buffer the sub-blocks are joined in
        var large = Encoding.UTF8.GetBytes($"<x:xmpmeta xmlns:x=\"adobe:ns:meta/\" a=\"{new string('y', 5000)}\"/>");
        var withLarge = new GifTestBuilder(2, 1, Palette).Application("XMP DataXMP", RawSubBlocks([.. large, .. XmpMagicTrailer()])).Image(0, 0, 2, 1, [0, 1], 3).ToArray();
        using (var image = Image.Load(withLarge))
        {
            Assert.Equal(large, image.Metadata.XmpProfile!.Data.ToArray());
        }

        // An XMP extension without the magic trailer is malformed
        var noTrailer = new GifTestBuilder(2, 1, Palette).Application("XMP DataXMP", RawSubBlocks(packet)).Image(0, 0, 2, 1, [0, 1], 3).ToArray();
        Assert.Throws<InvalidImageContentException>(() => Image.Load(noTrailer));
    }

    /// <summary>The 257 bytes that end the packet of an XMP application extension: 0x01, then 0xFF down to 0x00.</summary>
    private static byte[] XmpMagicTrailer() => [0x01, .. Enumerable.Range(0, 256).Select(i => (byte)(255 - i))];

    /// <summary>Cuts bytes stored as they are into the sub-blocks a reader walks them as (each first byte is a length).</summary>
    private static byte[][] RawSubBlocks(byte[] raw)
    {
        var blocks = new List<byte[]>();
        var position = 0;
        while (position < raw.Length)
        {
            var length = Math.Min(raw[position], raw.Length - position - 1);
            blocks.Add(raw.AsSpan(position + 1, length).ToArray());
            position += 1 + length;
        }

        return [.. blocks];
    }

    private const string ExifToolXmpAndImageMagickIccGif =
        "R0lGODlhBAACAPAAAP8AAAAA/yH5BAAAAAAAIf4CaGkAIf8LSUNDUkdCRzEwMTL/AAACTGxjbXMEQAAAbW50clJHQiBYWVogB+oACwAOAAIAOwAPYWNz" +
        "cEFQUEwAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAPbWAAEAAAAA0y1sY21zAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA" +
        "AAAAAAALZGVzYwAAAQgAAAA2Y3BydAAAAUAAAABMd3RwdAAAAYwAAAAUY2hhZAAAAaAAAAAsclhZWgAAAcwAAAAUYlhZWgAAAeAAAAAUZ1hZWgAAAfQA" +
        "AAAUclRSQwAAAggAAAAgZ1RSQwAAAggAAAAgYlRSQwAAAggAAAAgY2hy/20AAAIoAAAAJG1sdWMAAAAAAAAAAQAAAAxlblVTAAAAGgAAABwAcwBSAEcA" +
        "QgAgAGIAdQBpAGwAdAAtAGkAbgAAbWx1YwAAAAAAAAABAAAADGVuVVMAAAAwAAAAHABOAG8AIABjAG8AcAB5AHIAaQBnAGgAdAAsACAAdQBzAGUAIABm" +
        "AHIAZQBlAGwAeVhZWiAAAAAAAAD21gABAAAAANMtc2YzMgAAAAAAAQxCAAAF3v//8yUAAAeTAAD9kP//+6H///2iAAAD3AAAwG5YWVogAAAAAAAAb6AA" +
        "ADj1AAADkFhZWiAAAAAAAAAknwAAD4QAALbDWFlaIAAAAAAAAE5ilwAAt4cAABjZcGFyYQAAAAAAAwAAAAJmZgAA8qcAAA1ZAAAT0AAACltjaHJtAAAA" +
        "AAADAAAAAKPXAABUewAATM0AAJmaAAAmZgAAD1wAIf8LWE1QIERhdGFYTVA8P3hwYWNrZXQgYmVnaW49Iu+7vyIgaWQ9Ilc1TTBNcENlaGlIenJlU3pO" +
        "VGN6a2M5ZCI/Pjx4OnhtcG1ldGEgeG1sbnM6eD0iYWRvYmU6bnM6bWV0YS8iPjxyZGY6UkRGIHhtbG5zOnJkZj0iaHR0cDovL3d3dy53My5vcmcvMTk5" +
        "OS8wMi8yMi1yZGYtc3ludGF4LW5zIyI+PHJkZjpEZXNjcmlwdGlvbiB4bWxuczpkYz0iaHR0cDovL3B1cmwub3JnL2RjL2VsZW1lbnRzLzEuMS8iIGRj" +
        "OmZvcm1hdD0iaW1hZ2UvZ2lmIi8+PC9yZGY6UkRGPjwveDp4bXBtZXRhPjw/eHBhY2tldCBlbmQ9InciPz4B//79/Pv6+fj39vX08/Lx8O/u7ezr6uno" +
        "5+bl5OPi4eDf3t3c29rZ2NfW1dTT0tHQz87NzMvKycjHxsXEw8LBwL++vby7urm4t7a1tLOysbCvrq2sq6qpqKempaSjoqGgn56dnJuamZiXlpWUk5KR" +
        "kI+OjYyLiomIh4aFhIOCgYB/fn18e3p5eHd2dXRzcnFwb25tbGtqaWhnZmVkY2JhYF9eXVxbWllYV1ZVVFNSUVBPTk1MS0pJSEdGRURDQkFAPz49PDs6" +
        "OTg3NjU0MzIxMC8uLSwrKikoJyYlJCMiISAfHh0cGxoZGBcWFRQTEhEQDw4NDAsKCQgHBgUEAwIBAAAsAAAAAAQAAgAAAgNEgFkAOw==";

    [Fact]
    public void TruncationIsNeverACleanEnd()
    {
        var data = CreateCompositingAnimation();
        foreach (var length in new[] { data.Length - 1, data.Length - 3, data.Length / 2, 40 })
        {
            var truncated = data[..length];
            Assert.Throws<InvalidImageContentException>(() => Image.Load(truncated));
            Assert.Throws<InvalidImageContentException>(() => ReadAll(truncated));
        }

        static void ReadAll(byte[] data)
        {
            using var reader = Image.OpenReader<Rgba32>(new MemoryStream(data));
            while (reader.ReadFrame() is { } frame)
            {
                frame.Dispose();
            }

            Assert.Fail("The truncated input ended cleanly.");
        }
    }

    public static TheoryData<string> LenientEndings => ["no trailer", "graphic control without image", "zeros before the trailer", "zeros without trailer"];

    [Theory]
    [MemberData(nameof(LenientEndings))]
    public async Task LenientDecodingAcceptsTheEndsOfFileTheReferenceDecodersAccept(string ending)
    {
        // FFmpeg, ImageMagick, Pillow and Apple ImageIO decode these files as if they ended with the trailer
        var withoutTrailer = CreateCompositingAnimation()[..^1];
        byte[] data = ending switch
        {
            "no trailer" => withoutTrailer,
            "graphic control without image" => [.. withoutTrailer, 0x21, 0xF9, 4, 0, 30, 0, 0, 0],
            "zeros before the trailer" => [.. withoutTrailer, 0, 0, 0, 0x3B],
            _ => [.. withoutTrailer, 0],
        };

        Assert.Throws<InvalidImageContentException>(() => Image.Load(data));
        Assert.Throws<InvalidImageContentException>(() => Image.Identify(data, new ImageIdentifyOptions { Mode = ImageIdentifyMode.FullScan }));

        var info = Image.Identify(data, new ImageIdentifyOptions { Mode = ImageIdentifyMode.FullScan, Configuration = LenientConfiguration });
        Assert.Equal(CompositingFrames.Length, info.FrameCount);
        Assert.True(info.IsAnimated);
        foreach (var variant in InputVariants.All)
        {
            using var image = await InputVariants.LoadAsync<Rgba32>(variant, data, ImageFormat.Gif, new ImageDecodeOptions { Configuration = LenientConfiguration }, XunitCancellationToken);
            Assert.Equal(CompositingFrames.Length, image.Frames.Count);
            for (var i = 0; i < CompositingFrames.Length; i++)
            {
                Assert.Equal(CompositingFrames[i], GetPixels(image.Frames[i]));
                Assert.Equal(CompositingDurations[i], image.Frames[i].Metadata.Duration);
            }
        }

        foreach (var variant in InputVariants.ReaderVariants)
        {
            await InputVariants.ReadAsync<Rgba32, int>(variant, data, ImageFormat.Gif, new ImageReaderOptions { Configuration = LenientConfiguration }, async (reader, asynchronous) =>
            {
                for (var i = 0; i < CompositingFrames.Length; i++)
                {
                    using var frame = asynchronous ? await reader.ReadFrameAsync(XunitCancellationToken) : reader.ReadFrame();
                    Assert.NotNull(frame);
                    Assert.Equal(CompositingFrames[i], GetPixels(frame.Frames[0]));
                    Assert.Equal(CompositingDurations[i], frame.Frames[0].Metadata.Duration);
                }

                Assert.Null(asynchronous ? await reader.ReadFrameAsync(XunitCancellationToken) : reader.ReadFrame());
                return 0;
            }, XunitCancellationToken);
        }
    }

    [Fact]
    public async Task LenientDecodingKeepsTheLimitsOfAFileWithoutTrailer()
    {
        var data = CreateCompositingAnimation()[..^1];

        // The end of the input is found without reading past it: a limit equal to the length is enough for every input
        foreach (var variant in InputVariants.All)
        {
            using (await InputVariants.LoadAsync(variant, data, ImageFormat.Gif, Options(new ImageResourceLimits { MaxEncodedBytes = data.Length }), XunitCancellationToken))
            {
            }

            var bytes = await Assert.ThrowsAsync<ImageResourceLimitException>(() => InputVariants.LoadAsync(variant, data, ImageFormat.Gif, Options(new ImageResourceLimits { MaxEncodedBytes = data.Length - 1 }), XunitCancellationToken));
            Assert.Equal(ImageResourceLimitKind.EncodedBytes, bytes.Kind);
        }

        using (Image.Load(data, Options(new ImageResourceLimits { MaxFrames = CompositingFrames.Length })))
        {
        }

        var frames = Assert.Throws<ImageResourceLimitException>(() => Image.Load(data, Options(new ImageResourceLimits { MaxFrames = CompositingFrames.Length - 1 })));
        Assert.Equal(ImageResourceLimitKind.Frames, frames.Kind);
        var scanned = Assert.Throws<ImageResourceLimitException>(() => Image.Identify(data, new ImageIdentifyOptions { Mode = ImageIdentifyMode.FullScan, Configuration = Configuration(new ImageResourceLimits { MaxFrames = CompositingFrames.Length - 1 }) }));
        Assert.Equal(ImageResourceLimitKind.Frames, scanned.Kind);

        static ImageConfiguration Configuration(ImageResourceLimits limits) => new() { DecodingStrictness = DecodingStrictness.Lenient, Limits = limits };

        static ImageDecodeOptions Options(ImageResourceLimits limits) => new() { Configuration = Configuration(limits) };
    }

    [Fact]
    public void LenientDecodingStillRejectsTruncatedImagesAndStrayBytesBetweenImages()
    {
        var full = CreateCompositingAnimation();
        var options = new ImageDecodeOptions { Configuration = LenientConfiguration };

        // The data ends inside the last image (its block terminator or its LZW data is missing)
        foreach (var length in new[] { full.Length - 2, full.Length - 4, full.Length / 2 })
        {
            Assert.Throws<InvalidImageContentException>(() => Image.Load(full.AsSpan(0, length), options));
        }

        // Apple ImageIO and FFmpeg stop at a stray byte between two images while ImageMagick and Pillow skip it: rejected
        var between = CreateCompositingBuilder(images: 1).Raw([0]).GraphicControl(0, 5).Image(0, 0, 1, 1, [2], 3).ToArray();
        var exception = Assert.Throws<InvalidImageContentException>(() => Image.Load(between, options));
        Assert.Equal("The GIF block introducer 0x00 is not valid.", exception.Message);
        Assert.Throws<InvalidImageContentException>(() => Image.Identify(between, new ImageIdentifyOptions { Mode = ImageIdentifyMode.FullScan, Configuration = LenientConfiguration }));

        // Only 0x00 bytes are skipped, and a file without image is still invalid
        Assert.Throws<InvalidImageContentException>(() => Image.Load([.. full[..^1], 0x42, 0x3B], options));
        Assert.Throws<InvalidImageContentException>(() => Image.Load(new GifTestBuilder(2, 1, Palette).ToArray(trailer: false), options));
    }

    [Fact]
    public async Task LenientDecodingSkipsPlainTextExtensions()
    {
        // The Graphic Control Extension before a plain-text extension applies to the next image (its delay, transparent
        // index and disposal), as in FFmpeg, ImageMagick, Pillow and Apple ImageIO; the text is never rendered
        var data = new GifTestBuilder(2, 1, Palette)
            .Loop(0)
            .GraphicControl(0, 10)
            .Image(0, 0, 2, 1, [0, 1], 3)
            .GraphicControl(2, 50, transparentIndex: 7)
            .Extension(0x01, [0, 0, 0, 0, 2, 0, 1, 0, 1, 1, 1, 0], [(byte)'h', (byte)'i'])
            .Image(0, 0, 2, 1, [7, 2], 3)
            .GraphicControl(0, 10)
            .Image(1, 0, 1, 1, [3], 3)
            .ToArray();
        Rgba32[][] expected = [[R, G], [R, B], [T, W]];
        FrameDuration[] durations = [new(1, 10), new(1, 2), new(1, 10)];

        Assert.Equal("GIF plain text extension", Assert.Throws<UnsupportedImageFeatureException>(() => Image.Load(data)).Feature);

        Assert.Equal(3, Image.Identify(data, new ImageIdentifyOptions { Mode = ImageIdentifyMode.FullScan, Configuration = LenientConfiguration }).FrameCount);
        using (var image = Image.Load<Rgba32>(data, new ImageDecodeOptions { Configuration = LenientConfiguration }))
        {
            Assert.Equal(expected.Length, image.Frames.Count);
            for (var i = 0; i < expected.Length; i++)
            {
                Assert.Equal(expected[i], GetPixels(image.Frames[i]));
                Assert.Equal(durations[i], image.Frames[i].Metadata.Duration);
            }
        }

        await using (var reader = Image.OpenReader<Rgba32>(new MemoryStream(data), new ImageReaderOptions { Configuration = LenientConfiguration }))
        {
            for (var i = 0; i < expected.Length; i++)
            {
                using var frame = await reader.ReadFrameAsync(XunitCancellationToken);
                Assert.NotNull(frame);
                Assert.Equal(expected[i], GetPixels(frame.Frames[0]));
                Assert.Equal(durations[i], frame.Frames[0].Metadata.Duration);
            }

            Assert.Null(await reader.ReadFrameAsync(XunitCancellationToken));
        }

        // A plain-text extension is not a frame: the frame limit counts the images only
        using (Image.Load(data, new ImageDecodeOptions { Configuration = new ImageConfiguration { DecodingStrictness = DecodingStrictness.Lenient, Limits = new ImageResourceLimits { MaxFrames = 3 } } }))
        {
        }

        var limit = Assert.Throws<ImageResourceLimitException>(() => Image.Load(data, new ImageDecodeOptions { Configuration = new ImageConfiguration { DecodingStrictness = DecodingStrictness.Lenient, Limits = new ImageResourceLimits { MaxFrames = 2 } } }));
        Assert.Equal(ImageResourceLimitKind.Frames, limit.Kind);
    }

    [Fact]
    public void ATruncatedImageIsShownAsFarAsItWasDecodedThenReported()
    {
        // An image of 4 rows whose data is one code per pixel in sub-blocks of 2 bytes: a prefix of the file stops anywhere
        // in it. A rendering of the frame shows the rows decoded so far, the others still transparent, then the next read
        // reports the truncation.
        var palette = new[] { R, G, new Rgba32(0, 0, 255), new Rgba32(255, 255, 0) };
        var indices = new byte[16];
        for (var i = 0; i < indices.Length; i++)
        {
            indices[i] = (byte)(i % 4);
        }

        var data = new GifTestBuilder(4, 4, palette).Image(0, 0, 4, 4, indices, minimumCodeSize: 2, lzw: new GifLzwTestOptions { ClearInterval = 1 }, subBlockSize: 2).ToArray();
        using var complete = Image.Load<Rgba32>(data);
        var expected = GetPixels(complete.Frames[0]);
        var partials = 0;
        // From the first byte of the image data: the header, the image descriptor and the minimum code size are complete
        var start = new GifTestBuilder(4, 4, palette).ToArray(trailer: false).Length + 11;
        for (var length = start; length < data.Length - 1; length++)
        {
            using var reader = Image.OpenReader<Rgba32>(new MemoryStream(data[..length]));
            using var destination = new Image<Rgba32>(4, 4);
            FrameRefinement? refinement;
            try
            {
                refinement = reader.ReadFrameRefinementInto(destination);
            }
            catch (InvalidImageContentException)
            {
                continue;
            }

            Assert.NotNull(refinement);
            Assert.False(refinement.IsFinal);
            var pixels = GetPixels(destination.Frames[0]);
            for (var i = 0; i < pixels.Length; i++)
            {
                Assert.True(pixels[i] == expected[i] || pixels[i] == default, $"length {length}, pixel {i}");
            }

            if (pixels.Any(pixel => pixel != default))
            {
                partials++;
            }

            Assert.Throws<InvalidImageContentException>(() => reader.ReadFrameRefinementInto(destination));
            Assert.Throws<InvalidOperationException>(() => reader.ReadFrameRefinementInto(destination));
        }

        Assert.True(partials > 3, $"{partials}");

        // Without a rendering asked for, the truncation is reported at once
        using var plain = Image.OpenReader<Rgba32>(new MemoryStream(data[..(data.Length - 6)]));
        Assert.Throws<InvalidImageContentException>(() => plain.ReadFrame());
    }

    [Fact]
    public void FrameLimitsSelectAPrefixWithoutExaminingTheRest()
    {
        // The input stops in the middle of the third image: a two-frame prefix never reads it
        var full = CreateCompositingAnimation();
        var builder = CreateCompositingBuilder(images: 2);
        var twoImages = builder.ToArray(trailer: false).Length;
        var prefix = full[..(twoImages + 12)];
        using (var image = Image.Load<Rgba32>(prefix, new ImageDecodeOptions { FrameLimit = 2 }))
        {
            Assert.Equal(2, image.Frames.Count);
            Assert.Equal(CompositingFrames[1], GetPixels(image.Frames[1]));
        }

        Assert.Throws<InvalidImageContentException>(() => Image.Load(prefix, new ImageDecodeOptions { FrameLimit = 3 }));
        using (var reader = Image.OpenReader<Rgba32>(new MemoryStream(prefix), new ImageReaderOptions { FrameLimit = 2 }))
        {
            using (var first = reader.ReadFrame())
            using (var second = reader.ReadFrame())
            {
                Assert.Equal(CompositingFrames[1], GetPixels(second!.Frames[0]));
            }

            Assert.Null(reader.ReadFrame());
        }

        // The last frame of a prefix keeps no restore-previous state (its disposal has no visible effect)
        using (var image = Image.Load<Rgba32>(full, new ImageDecodeOptions { FrameLimit = 3 }))
        {
            Assert.Equal(CompositingFrames[2], GetPixels(image.Frames[2]));
        }
    }

    [Fact]
    public void LimitsChargeFullCanvasFramesBeforeDecoding()
    {
        var data = CreateCompositingAnimation();
        var frames = Assert.Throws<ImageResourceLimitException>(() => Image.Load(data, Limits(new ImageResourceLimits { MaxFrames = 5 })));
        Assert.Equal(ImageResourceLimitKind.Frames, frames.Kind);

        // 6 frames x 12 canvas pixels, whatever the encoded rectangles, and the 2 pixels of the third image that are outside
        // the canvas, which are decoded too
        using (Image.Load(data, Limits(new ImageResourceLimits { MaxTotalPixels = 74 })))
        {
        }

        var pixels = Assert.Throws<ImageResourceLimitException>(() => Image.Load(data, Limits(new ImageResourceLimits { MaxTotalPixels = 73 })));
        Assert.Equal(ImageResourceLimitKind.TotalPixels, pixels.Kind);
        Assert.Equal(ImageResourceLimitKind.Width, Assert.Throws<ImageResourceLimitException>(() => Image.Load(data, Limits(new ImageResourceLimits { MaxWidth = 3 }))).Kind);

        static ImageDecodeOptions Limits(ImageResourceLimits limits) => new() { Configuration = new ImageConfiguration { Limits = limits } };
    }

    [Fact]
    public void ThePixelsOfAnImageOutsideTheCanvasCountTowardTheTotalPixels()
    {
        // A canvas of 1 pixel and an image of 10x10 at its origin: 1 pixel of the frame, and 99 decoded and dropped
        var data = new GifTestBuilder(1, 1, Palette).Image(0, 0, 10, 10, new byte[100], 3).ToArray();
        using (var image = Image.Load(data, Limits(100)))
        {
            Assert.Equal(new Size(1, 1), image.Size);
        }

        Assert.Equal(ImageResourceLimitKind.TotalPixels, Assert.Throws<ImageResourceLimitException>(() => Image.Load(data, Limits(99))).Kind);

        // An image entirely outside the canvas has all its pixels decoded and dropped
        data = new GifTestBuilder(1, 1, Palette).Image(5, 5, 10, 10, new byte[100], 3).ToArray();
        using (Image.Load(data, Limits(101)))
        {
        }

        Assert.Equal(ImageResourceLimitKind.TotalPixels, Assert.Throws<ImageResourceLimitException>(() => Image.Load(data, Limits(100))).Kind);

        static ImageDecodeOptions Limits(long maxTotalPixels) => new() { Configuration = new ImageConfiguration { Limits = new ImageResourceLimits { MaxTotalPixels = maxTotalPixels } } };
    }

    [Fact]
    public void DecoderStateIsBudgetedAndReleased()
    {
        var data = CreateLargeAnimation(frameCount: 12);
        using (var image = Image.Load<Rgba32>(data))
        {
            Assert.Equal(12, image.Frames.Count);
            var scope = image.Owner.Scope;
            Assert.Equal(0, scope.GetLiveBytes(AllocationKind.CompositorState));
            Assert.Equal(0, scope.GetLiveBytes(AllocationKind.RestorePreviousState));
            Assert.Equal(0, scope.GetLiveBytes(AllocationKind.DecoderState));
            var peak = scope.GetDiagnostics().PeakLiveBytes;
            using (Image.Load<Rgba32>(data, Options(peak)))
            {
            }

            var exception = Assert.Throws<ImageResourceLimitException>(() => Image.Load<Rgba32>(data, Options(peak - 1)));
            Assert.Equal(ImageResourceLimitKind.LiveAllocationBytes, exception.Kind);
        }

        static ImageDecodeOptions Options(long limit) => new() { Configuration = new ImageConfiguration { Limits = new ImageResourceLimits { MaxLiveAllocationBytes = limit } } };
    }

    [Fact]
    public void SequentialMemoryStaysBoundedWhenFramesAreDisposed()
    {
        // 60 frames: the reader's live allocations never exceed the first frame's level (one canvas, at most one
        // restore-previous rectangle, the LZW table, rows, the input buffer and the caller's single live frame)
        var data = CreateLargeAnimation(frameCount: 60);
        using var reader = Image.OpenReader<Rgba32>(new MemoryStream(data));
        var scope = reader.Core.Scope;
        long? firstLevel = null;
        long peakAfterFirst = 0;
        var count = 0;
        while (true)
        {
            using var frame = reader.ReadFrame();
            if (frame is null)
                break;

            count++;
            if (firstLevel is null)
            {
                firstLevel = scope.LiveBytes;
            }
            else
            {
                peakAfterFirst = Math.Max(peakAfterFirst, scope.LiveBytes);
            }

            Assert.True(scope.GetLiveBytes(AllocationKind.RestorePreviousState) <= scope.GetChargedSize(48L * 32 * 4));
        }

        Assert.Equal(60, count);
        Assert.InRange(peakAfterFirst, 0, firstLevel!.Value + scope.GetChargedSize(48L * 32 * 4));
        Assert.Equal(0, scope.GetLiveBytes(AllocationKind.CompositorState)); // released at the clean end
    }

    [Fact]
    public async Task CancellationFaultsWithoutPartialResults()
    {
        var data = CreateLargeAnimation(frameCount: 12);
        var position = data.Length - 300;
        using (var source = new CancellationTokenSource())
        {
            await using var stream = new TestInputStream(data) { CancellationSource = source, CancelAtPosition = position, MaxBytesPerRead = 64 };
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Image.LoadAsync<Rgba32>(stream, cancellationToken: source.Token));
        }

        using (var source = new CancellationTokenSource())
        {
            var stream = new TestInputStream(data) { CancellationSource = source, CancelAtPosition = position, MaxBytesPerRead = 64 };
            await using var reader = await Image.OpenReaderAsync<Rgba32>(stream, cancellationToken: XunitCancellationToken);
            var read = 0;
            await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
            {
                while (true)
                {
                    using var frame = await reader.ReadFrameAsync(source.Token);
                    Assert.NotNull(frame);
                    read++;
                }
            });

            Assert.InRange(read, 1, 11);
            await Assert.ThrowsAsync<InvalidOperationException>(async () => await reader.ReadFrameAsync(XunitCancellationToken));
            Assert.Equal(0, reader.Core.Scope.GetLiveBytes(AllocationKind.CompositorState));
        }
    }

    [Fact]
    public void TypedLoadsApplyTheAlphaPolicy()
    {
        // Opaque frames convert to formats without alpha exactly; transparent pixels are never dropped silently
        var opaque = new GifTestBuilder(2, 1, Palette).Image(0, 0, 2, 1, [3, 4], 3).ToArray();
        using (var gray = Image.Load<Gray8>(opaque))
        {
            Assert.Equal([(byte)255, (byte)0], GetPixels(gray.Frames[0]).Select(p => p.Value));
        }

        var transparent = CreateCompositingAnimation();
        Assert.Throws<UnsupportedImageFeatureException>(() => Image.Load<Rgb24>(transparent));
        using var flattened = Image.Load<Rgb24>(transparent, new ImageDecodeOptions { Conversion = new PixelConversionOptions { BackgroundColor = new Rgba32(10, 20, 30, 255) } });
        Assert.Equal(new Rgb24(10, 20, 30), flattened.Frames[2][1, 0]);
        Assert.Equal(new Rgb24(0, 255, 255), flattened.Frames[2][2, 1]);
    }

    /// <summary>
    /// A 4x3 animation (loop 0): full image; 2x2 transparent-index image with disposal 2; 3x2 local-palette image clipped at
    /// the right edge with disposal 3; a 1x1 image without Graphic Control Extension; a full transparent image with the
    /// undefined disposal 4; a last 1x1 image with disposal 2.
    /// </summary>
    private static byte[] CreateCompositingAnimation() => CreateCompositingBuilder(images: 6).ToArray();

    private static GifTestBuilder CreateCompositingBuilder(int images)
    {
        var builder = new GifTestBuilder(4, 3, Palette, backgroundIndex: 2).Loop(0);
        var steps = new Action<GifTestBuilder>[]
        {
            b => b.GraphicControl(1, 10).Image(0, 0, 4, 3, [0, 1, 2, 3, 4, 5, 6, 0, 1, 2, 3, 4], 3),
            b => b.GraphicControl(2, 0, transparentIndex: 7).Image(1, 0, 2, 2, [7, 0, 3, 7], 3),
            b => b.GraphicControl(3, 7).Image(2, 1, 3, 2, [0, 1, 0, 1, 0, 1], 2, localPalette: [C, O]),
            b => b.Image(0, 2, 1, 1, [3], 3),
            b => b.GraphicControl(4, 2, transparentIndex: 7).Image(0, 0, 4, 3, [7, 7, 7, 7, 7, 7, 7, 7, 7, 7, 7, 0], 3),
            b => b.GraphicControl(2, 65535).Image(3, 0, 1, 1, [6], 3),
        };

        foreach (var step in steps.Take(images))
        {
            step(builder);
        }

        return builder;
    }

    /// <summary>A 48x32 animation of random partial images with every disposal and transparency (8-bit LZW, 4 sub-block sizes).</summary>
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    private static byte[] CreateLargeAnimation(int frameCount)
    {
        var random = new Random(16);
        var palette = Enumerable.Range(0, 256).Select(i => new Rgba32((byte)i, (byte)(i * 3), (byte)(i * 7), 255)).ToArray();
        var builder = new GifTestBuilder(48, 32, palette).Loop(0);
        builder.Image(0, 0, 48, 32, Enumerable.Range(0, 48 * 32).Select(_ => (byte)random.Next(256)).ToArray());
        for (var i = 1; i < frameCount; i++)
        {
            var x = random.Next(40);
            var y = random.Next(24);
            var width = random.Next(1, 48 - x + 4);
            var height = random.Next(1, 32 - y + 4);
            var indices = Enumerable.Range(0, width * height).Select(_ => (byte)random.Next(256)).ToArray();
            builder.GraphicControl(i % 4, (ushort)i, transparentIndex: i % 2 == 0 ? 17 : null).Image(x, y, width, height, indices, interlaced: i % 3 == 0, subBlockSize: 1 + (i % 4 * 80));
        }

        return builder.ToArray();
    }

    private static TPixel[] GetPixels<TPixel>(ImageFrame<TPixel> frame)
        where TPixel : unmanaged
    {
        var pixels = new TPixel[frame.Width * frame.Height];
        frame.CopyPixelDataTo(pixels);
        return pixels;
    }

    private static void Fill(ImageFrame<Rgba32> frame, Rgba32 value)
    {
        frame.ProcessPixelRows(value, static (accessor, color) =>
        {
            for (var y = 0; y < accessor.Height; y++)
            {
                accessor.GetRowSpan(y).Fill(color);
            }
        });
    }
}
