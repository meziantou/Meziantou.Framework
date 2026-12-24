using Meziantou.Framework.Imaging.Internals;

namespace Meziantou.Framework.Imaging.Tests;

/// <summary>
/// Auto-crop: background detection, content box, padding and canvas extension. The state checks shared with the other
/// operations are in <see cref="ProcessingTests"/>.
/// Every expectation is a hand-written literal derived from the documented rules (border tally capped at the color
/// threshold, Rec. 709 integer difference <c>2126 |dR| + 7152 |dG| + 722 |dB| &lt;= threshold * 10000</c>, alpha difference
/// below the threshold, luma buckets <c>min(10, Y * 11 / 255)</c>, weights as exact fractions); the arithmetic is
/// spelled out next to each case. Nothing is computed by the code under test.
/// </summary>
public sealed class AutoCropTests
{
    private static readonly Rgba64 White64 = new(65535, 65535, 65535);

    // 8 x 7: a 4 x 4 frame of 'X' around near-background pixels, surrounded by background
    private static readonly string[] Framed =
    [
        "........",
        "..XXXX..",
        "..X,,X..",
        "..X,,X..",
        "..XXXX..",
        "........",
        "........",
    ];

    // 6 x 5: a 3 x 3 content box one pixel away from the top-left corner, with near-background markers in two corners
    private static readonly string[] NearCorner =
    [
        ",.....",
        ".XXX..",
        ".X,X..",
        ".XXX..",
        ".....,",
    ];

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // The CMYK formats hold inks, which these operations reject (CmykImagesOnlyMovePixelsAndRejectColorOperations)
    public static TheoryData<PixelFormat> AllFormats => [.. PixelFormats.All.Where(format => !PixelFormats.IsCmyk(format))];

    // -----------------------------------------------------------------------------------------------------------------
    // Content box
    // -----------------------------------------------------------------------------------------------------------------

    [Theory]
    [MemberData(nameof(AllFormats))]
    public void ContentBoxIsDetectedAndCroppedForEveryPixelType(PixelFormat format)
    {
        switch (format)
        {
            case PixelFormat.Rgba32: CheckContentBox<Rgba32>(); break;
            case PixelFormat.Bgra32: CheckContentBox<Bgra32>(); break;
            case PixelFormat.Rgb24: CheckContentBox<Rgb24>(); break;
            case PixelFormat.Rgba64: CheckContentBox<Rgba64>(); break;
            case PixelFormat.Gray8: CheckContentBox<Gray8>(); break;
            case PixelFormat.Gray16: CheckContentBox<Gray16>(); break;
            case PixelFormat.La16: CheckContentBox<La16>(); break;
            case PixelFormat.La32: CheckContentBox<La32>(); break;
            case PixelFormat.Rgb48: CheckContentBox<Rgb48>(); break;
            case PixelFormat.A8: CheckContentBox<A8>(); break;
            case PixelFormat.RgbaFloat: CheckContentBox<RgbaFloat>(); break;
            case PixelFormat.RgbaHalf: CheckContentBox<RgbaHalf>(); break;
            case PixelFormat.Argb32: CheckContentBox<Argb32>(); break;
            case PixelFormat.Abgr32: CheckContentBox<Abgr32>(); break;
            case PixelFormat.Bgr565: CheckContentBox<Bgr565>(); break;
            case PixelFormat.Rgba1010102: CheckContentBox<Rgba1010102>(); break;
            case PixelFormat.GrayFloat: CheckContentBox<GrayFloat>(); break;
            case PixelFormat.GrayHalf: CheckContentBox<GrayHalf>(); break;
            case PixelFormat.LaFloat: CheckContentBox<LaFloat>(); break;
            case PixelFormat.LaHalf: CheckContentBox<LaHalf>(); break;
            default: throw new ArgumentOutOfRangeException(nameof(format));
        }
    }

    private static void CheckContentBox<TPixel>()
        where TPixel : unmanaged
    {
        using var image = Draw<TPixel>(Framed);
        var analysis = image.AnalyzeAutoCrop(cancellationToken: Ct);
        Assert.True(analysis.Success);
        Assert.Equal(new Size(8, 7), analysis.CanvasSize);
        Assert.Equal(new Rectangle(2, 1, 4, 4), analysis.Bounds);
        Assert.Equal(Ink<TPixel>('.'), analysis.BackgroundColor);
        Assert.Equal(ExpectedBackground<TPixel>(), Widened(analysis));

        // Through the untyped image, the same typed analysis is returned
        var untyped = ((Image)image).AnalyzeAutoCrop(cancellationToken: Ct);
        Assert.Equal(Ink<TPixel>('.'), Assert.IsType<AutoCropAnalysis<TPixel>>(untyped).BackgroundColor);
        Assert.Equal(ExpectedBackground<TPixel>(), untyped.BackgroundColor);
        Assert.Equal(analysis.Bounds, untyped.Bounds);
        Assert.Equal(0d, analysis.WeightX);
        Assert.Equal(0d, analysis.WeightY);

        // The analysis changes nothing
        AssertRows(image.Frames[0], Framed);

        Assert.True(image.AutoCrop(cancellationToken: Ct));
        Assert.Equal(new Size(4, 4), image.Size);
        AssertRows(image.Frames[0], "XXXX", "X,,X", "X,,X", "XXXX");

        // The content now touches every edge: nothing more to crop
        var storage = image.Frames[0].Storage;
        Assert.False(image.AutoCrop(cancellationToken: Ct));
        Assert.Same(storage, image.Frames[0].Storage);
    }

    [Theory]
    [InlineData(3, 3, true)]
    [InlineData(4, 3, true)]
    [InlineData(2, 3, false)] // too narrow
    [InlineData(3, 2, false)] // too low
    [InlineData(1, 1, false)]
    public void ContentSmallerThanThreeByThreeIsNotCropped(int contentWidth, int contentHeight, bool expected)
    {
        using var image = new Image<Rgba32>(8, 8, new Rgba32(255, 255, 255));
        Fill(image.Frames[0], new Rectangle(2, 2, contentWidth, contentHeight), new Rgba32(0, 0, 0));
        var storage = image.Frames[0].Storage;

        var analysis = image.AnalyzeAutoCrop(cancellationToken: Ct);
        Assert.Equal(expected, analysis.Success);
        Assert.Equal(expected ? new Rectangle(2, 2, contentWidth, contentHeight) : new Rectangle(0, 0, 8, 8), analysis.Bounds);
        Assert.Equal(new Rgba32(255, 255, 255), analysis.BackgroundColor);
        Assert.Equal(White64, Widened(analysis));

        Assert.Equal(expected, image.AutoCrop(cancellationToken: Ct));
        if (!expected)
        {
            Assert.Equal(new Size(8, 8), image.Size);
            Assert.Same(storage, image.Frames[0].Storage);
        }
    }

    [Fact]
    public void UniformImageIsNotCropped()
    {
        using var image = new Image<Rgba32>(5, 4, new Rgba32(10, 20, 30));
        var storage = image.Frames[0].Storage;
        var analysis = image.AnalyzeAutoCrop(cancellationToken: Ct);
        Assert.False(analysis.Success);
        Assert.Equal(new Rectangle(0, 0, 5, 4), analysis.Bounds);
        Assert.Equal(new Rgba32(10, 20, 30), analysis.BackgroundColor);
        Assert.Equal(new Rgba64(10 * 257, 20 * 257, 30 * 257), Widened(analysis));
        Assert.False(image.AutoCrop(cancellationToken: Ct));
        Assert.Same(storage, image.Frames[0].Storage);
    }

    // -----------------------------------------------------------------------------------------------------------------
    // Tolerance: the limit is 35 * 10000 = 350,000 for colors (inclusive) and 35 for alpha (exclusive)
    // -----------------------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData(220, 220, 220, 255, false)] // 35 * (2126 + 7152 + 722) = 350,000
    [InlineData(219, 219, 219, 255, true)]  // 36 * 10000 = 360,000
    [InlineData(91, 255, 255, 255, false)]  // 164 * 2126 = 348,664
    [InlineData(90, 255, 255, 255, true)]   // 165 * 2126 = 350,790
    [InlineData(255, 207, 255, 255, false)] // 48 * 7152 = 343,296
    [InlineData(255, 206, 255, 255, true)]  // 49 * 7152 = 350,448
    [InlineData(255, 255, 0, 255, false)]   // 255 * 722 = 184,110: blue alone never exceeds the default threshold
    [InlineData(255, 255, 255, 221, false)] // alpha difference 34
    [InlineData(255, 255, 255, 220, true)]  // alpha difference 35 is not below 35
    [InlineData(255, 255, 255, 0, true)]    // fully transparent: read as transparent black
    public void DefaultToleranceBoundaries(byte r, byte g, byte b, byte a, bool isContent)
    {
        using var image = new Image<Rgba32>(7, 7, new Rgba32(255, 255, 255));
        Fill(image.Frames[0], new Rectangle(2, 2, 3, 3), new Rgba32(r, g, b, a));
        var analysis = image.AnalyzeAutoCrop(cancellationToken: Ct);
        Assert.Equal(isContent, analysis.Success);
        Assert.Equal(isContent ? new Rectangle(2, 2, 3, 3) : new Rectangle(0, 0, 7, 7), analysis.Bounds);
    }

    [Theory]
    [InlineData(56540, 65535, false)] // 65535 - 56540 = 8995 = 35 * 257
    [InlineData(56539, 65535, true)]
    [InlineData(65535, 56541, false)] // alpha difference 8994
    [InlineData(65535, 56540, true)]  // alpha difference 8995 is not below 35 * 257
    public void ToleranceIsScaledForSixteenBitSamples(ushort gray, ushort alpha, bool isContent)
    {
        using var image = new Image<Rgba64>(7, 7, new Rgba64(65535, 65535, 65535));
        Fill(image.Frames[0], new Rectangle(2, 2, 3, 3), new Rgba64(gray, gray, gray, alpha));
        Assert.Equal(isContent, image.AnalyzeAutoCrop(cancellationToken: Ct).Success);

        if (alpha == ushort.MaxValue)
        {
            using var grayImage = new Image<Gray16>(7, 7, new Gray16(65535));
            Fill(grayImage.Frames[0], new Rectangle(2, 2, 3, 3), new Gray16(gray));
            Assert.Equal(isContent, grayImage.AnalyzeAutoCrop(cancellationToken: Ct).Success);
        }
    }

    [Theory]
    [InlineData(253, false)] // difference 2 * 10000 = threshold * 10000
    [InlineData(252, true)]
    public void ColorThresholdSetsTheTolerance(byte gray, bool isContent)
    {
        using var image = new Image<Gray8>(7, 7, new Gray8(255));
        Fill(image.Frames[0], new Rectangle(2, 2, 3, 3), new Gray8(gray));
        Assert.Equal(isContent, image.AnalyzeAutoCrop(new AutoCropOptions { ColorThreshold = 2 }, Ct).Success);
    }

    [Fact]
    public void FullyTransparentPixelsAreBackgroundWhateverTheirHiddenColor()
    {
        // 44 border pixels with 44 hidden colors: without the transparent-black rule the border would not be uniform
        using var image = new Image<Rgba32>(12, 12);
        var frame = image.Frames[0];
        for (var y = 0; y < 12; y++)
        {
            for (var x = 0; x < 12; x++)
            {
                frame[x, y] = new Rgba32((byte)(x * 20), (byte)(y * 20), 7, 0);
            }
        }

        var content = new Rgba32(100, 150, 200);
        Fill(frame, new Rectangle(4, 5, 3, 4), content);

        var analysis = image.AnalyzeAutoCrop(cancellationToken: Ct);
        Assert.True(analysis.Success);
        Assert.Equal(new Rectangle(4, 5, 3, 4), analysis.Bounds);
        Assert.Equal(new Rgba32(0, 0, 0, 0), analysis.BackgroundColor);
        Assert.Equal(new Rgba64(0, 0, 0, 0), Widened(analysis));

        // Kept rectangle: x = 4 - 5 = -1, y = 5 - 1 = 4, 13 x 6. Column 0 is new; the hidden colors inside the canvas are copied
        Assert.True(image.AutoCrop(new AutoCropOptions { PaddingX = 5, PaddingY = 1 }, Ct));
        Assert.Equal(new Size(13, 6), image.Size);
        frame = image.Frames[0];
        for (var y = 0; y < 6; y++)
        {
            Assert.Equal(new Rgba32(0, 0, 0, 0), frame[0, y]);
        }

        Assert.Equal(new Rgba32(0, 80, 7, 0), frame[1, 0]);     // source (0, 4)
        Assert.Equal(new Rgba32(220, 180, 7, 0), frame[12, 5]); // source (11, 9)
        Assert.Equal(content, frame[5, 1]);                      // source (4, 5)
        Assert.Equal(content, frame[7, 4]);                      // source (6, 8)
        Assert.Equal(new Rgba32(60, 100, 7, 0), frame[4, 1]);   // source (3, 5)
    }

    // -----------------------------------------------------------------------------------------------------------------
    // Border detection
    // -----------------------------------------------------------------------------------------------------------------

    [Fact]
    public void BorderIsFoundBelowTheColorThreshold()
    {
        // Three border colors (200, 201, 202) with a threshold of 4; 201 and 202 are within the tolerance of 200
        using var image = Gray(GrayCanvas(10, 10, 200, (1, 0, 201), (2, 0, 202)));
        Fill(image.Frames[0], new Rectangle(3, 3, 3, 3), new Gray8(0));
        var analysis = image.AnalyzeAutoCrop(new AutoCropOptions { ColorThreshold = 4 }, Ct);
        Assert.True(analysis.Success);
        Assert.Equal(new Rectangle(3, 3, 3, 3), analysis.Bounds);
        Assert.Equal(new Gray8(200), analysis.BackgroundColor);
        Assert.Equal(new Rgba64(51400, 51400, 51400), Widened(analysis)); // 200 * 257
    }

    [Fact]
    public void BorderIsNotFoundAtTheColorThreshold()
    {
        // Four border colors with a threshold of 4. The retry (threshold 2, same rectangle since 10 / 20 = 0) tracks 200 and
        // 201 only, which is not fewer than 2 colors either. The reported background is the one of the first pass.
        using var image = Gray(GrayCanvas(10, 10, 200, (1, 0, 201), (2, 0, 202), (3, 0, 203)));
        Fill(image.Frames[0], new Rectangle(3, 3, 3, 3), new Gray8(0));
        var analysis = image.AnalyzeAutoCrop(new AutoCropOptions { ColorThreshold = 4 }, Ct);
        Assert.False(analysis.Success);
        Assert.Equal(new Rectangle(0, 0, 10, 10), analysis.Bounds);
        Assert.Equal(new Gray8(200), analysis.BackgroundColor);
        Assert.Equal(new Rgba64(51400, 51400, 51400), Widened(analysis));
        Assert.False(image.AutoCrop(new AutoCropOptions { ColorThreshold = 4 }, Ct));
        Assert.Equal(new Size(10, 10), image.Size);
    }

    [Fact]
    public void ThresholdOfOneNeedsTheBucketThreshold()
    {
        // (5, 5) differs by 1 (background); the border pixel (6, 6) differs by 2 (content)
        using var image = Gray(GrayCanvas(7, 7, 255, (5, 5, 254), (6, 6, 253)));
        Fill(image.Frames[0], new Rectangle(2, 2, 3, 3), new Gray8(0));

        // One tracked color is not fewer than 1
        Assert.False(image.AnalyzeAutoCrop(new AutoCropOptions { ColorThreshold = 1 }, Ct).Success);

        // All 24 border pixels are in the last luma bucket
        var analysis = image.AnalyzeAutoCrop(new AutoCropOptions { ColorThreshold = 1, BucketThreshold = 1 }, Ct);
        Assert.True(analysis.Success);
        Assert.Equal(new Rectangle(2, 2, 5, 5), analysis.Bounds);
    }

    [Fact]
    public void RetryUsesHalfTheThresholdOnTheInsetRectangle()
    {
        // 40 x 40 with a noisy 2-pixel frame: the top row alone has 40 colors, so the first pass (threshold 35) fails.
        // The retry works on (2, 2, 36, 36), whose border is white, with a threshold of 18.
        using var image = new Image<Rgba32>(40, 40, new Rgba32(255, 255, 255));
        var frame = image.Frames[0];
        for (var y = 0; y < 40; y++)
        {
            for (var x = 0; x < 40; x++)
            {
                if (x < 2 || x >= 38 || y < 2 || y >= 38)
                {
                    frame[x, y] = new Rgba32((byte)(x * 5), (byte)(y * 5), 77);
                }
            }
        }

        Fill(frame, new Rectangle(10, 12, 5, 4), new Rgba32(0, 0, 0));
        frame[20, 20] = new Rgba32(236, 236, 236); // difference 19: content for 18, background for 35
        frame[25, 25] = new Rgba32(237, 237, 237); // difference 18: background

        var analysis = image.AnalyzeAutoCrop(cancellationToken: Ct);
        Assert.True(analysis.Success);
        Assert.Equal(new Rectangle(10, 12, 11, 9), analysis.Bounds);
        Assert.Equal(new Rgba32(255, 255, 255), analysis.BackgroundColor);
        Assert.Equal(White64, Widened(analysis));

        Assert.True(image.AutoCrop(cancellationToken: Ct));
        Assert.Equal(new Size(11, 9), image.Size);
        Assert.Equal(new Rgba32(0, 0, 0), image.Frames[0][0, 0]);
        Assert.Equal(new Rgba32(236, 236, 236), image.Frames[0][10, 8]);
    }

    [Fact]
    public void BucketThresholdAcceptsANoisyBorder()
    {
        // 20 border pixels: 11 x 200, one each of 201, 202, 203 and 204, and 5 x 100. With a threshold of 4 the table is
        // full after 200, 201, 202 and 203 (row 0), so the color test fails; the background is 200 (11 pixels).
        // Luma buckets: 200 to 204 give 8 (2200 / 255 to 2244 / 255), 100 gives 4. Bucket 8 holds 15 / 20 = 0.75.
        int[][] pixels =
        [
            [200, 201, 202, 203, 200, 200],
            [200, 200, 200, 200, 200, 200],
            [100, 200, 200, 200, 200, 200],
            [100, 200, 200, 0, 200, 200],
            [100, 200, 200, 200, 200, 204],
            [100, 100, 200, 200, 200, 200],
        ];

        using var image = Gray(pixels);
        var accepted = image.AnalyzeAutoCrop(new AutoCropOptions { ColorThreshold = 4, BucketThreshold = 0.75 }, Ct);
        Assert.True(accepted.Success);

        // The 100s and the 0 are content; 201 to 204 are within the tolerance of 4
        Assert.Equal(new Rectangle(0, 2, 4, 4), accepted.Bounds);
        Assert.Equal(new Gray8(200), accepted.BackgroundColor);
        Assert.Equal(new Rgba64(51400, 51400, 51400), Widened(accepted));

        // 13 / 16 is above 0.75; the retry has no bucket test and tracks two colors with a threshold of 2
        var rejected = image.AnalyzeAutoCrop(new AutoCropOptions { ColorThreshold = 4, BucketThreshold = 0.8125 }, Ct);
        Assert.False(rejected.Success);
        Assert.Equal(new Rectangle(0, 0, 6, 6), rejected.Bounds);
        Assert.Equal(new Gray8(200), rejected.BackgroundColor);
        Assert.Equal(new Rgba64(51400, 51400, 51400), Widened(rejected));

        Assert.False(image.AnalyzeAutoCrop(new AutoCropOptions { ColorThreshold = 4 }, Ct).Success);
    }

    [Theory]
    [InlineData(0, 0, 0, 255, 0)]
    [InlineData(23, 23, 23, 255, 0)]      // 253 / 255
    [InlineData(24, 24, 24, 255, 1)]      // 264 / 255
    [InlineData(231, 231, 231, 255, 9)]   // 2541 / 255
    [InlineData(232, 232, 232, 255, 10)]  // 2552 / 255
    [InlineData(255, 255, 255, 255, 10)]  // 11, capped
    [InlineData(255, 0, 0, 255, 2)]       // luma (2126 * 255 + 5000) / 10000 = 54; 594 / 255
    [InlineData(0, 0, 0, 0, 10)]          // transparent: white
    [InlineData(0, 0, 0, 128, 5)]         // (255 * 127 + 127) / 255 = 127; 1397 / 255
    public void LumaBuckets(byte r, byte g, byte b, byte a, int expected)
        => Assert.Equal(expected, AutoCropAnalyzer.GetBucket(r | ((uint)g << 8) | ((uint)b << 16) | ((uint)a << 24)));

    [Theory]
    [InlineData(210, 200)]
    [InlineData(200, 210)]
    public void MostFrequentBorderColorWinsAndTheFirstEncounteredBreaksTies(int first, int second)
    {
        // 16 border pixels, 8 of each color; the top-left pixel is the first encountered
        int[][] pixels =
        [
            [first, first, first, first, first],
            [second, 0, 0, 0, second],
            [second, 0, 0, 0, second],
            [second, 0, 0, 0, first],
            [first, second, second, second, first],
        ];

        using var image = Gray(pixels);
        var analysis = image.AnalyzeAutoCrop(cancellationToken: Ct);
        Assert.True(analysis.Success);
        Assert.Equal(new Rectangle(1, 1, 3, 3), analysis.Bounds);
        Assert.Equal(new Gray8((byte)first), analysis.BackgroundColor);
        Assert.Equal(new Rgba64((ushort)(first * 257), (ushort)(first * 257), (ushort)(first * 257)), Widened(analysis));

        // One more pixel of the second color makes it the most frequent (9 against 7)
        image.Frames[0][0, 0] = new Gray8((byte)second);
        analysis = image.AnalyzeAutoCrop(cancellationToken: Ct);
        Assert.Equal(new Gray8((byte)second), analysis.BackgroundColor);
        Assert.Equal(new Rgba64((ushort)(second * 257), (ushort)(second * 257), (ushort)(second * 257)), Widened(analysis));
    }

    // -----------------------------------------------------------------------------------------------------------------
    // Frames and poster
    // -----------------------------------------------------------------------------------------------------------------

    [Fact]
    public void ContentBoxIsTheUnionOverEveryFrameAndThePoster()
    {
        // Frame 0: (1, 1, 3, 3). Frame 1: (4, 2, 3, 3). Poster: frame 1 plus the pixel (2, 6). Union: (1, 1, 6, 6)
        using var image = new Image<Rgba32>(8, 8, new Rgba32(255, 255, 255));
        var black = new Rgba32(0, 0, 0);
        Fill(image.Frames[0], new Rectangle(1, 1, 3, 3), black);
        var second = image.AppendFrame(image.Frames[0]);
        Fill(second, new Rectangle(0, 0, 8, 8), new Rgba32(255, 255, 255));
        Fill(second, new Rectangle(4, 2, 3, 3), black);
        var poster = image.SetPosterFrame(second);
        poster[2, 6] = black;
        image.Frames[0].Metadata.Duration = new FrameDuration(1, 3);
        image.Frames[1].Metadata.Duration = new FrameDuration(2, 5);
        var first = image.Frames[0];

        var analysis = image.AnalyzeAutoCrop(cancellationToken: Ct);
        Assert.True(analysis.Success);
        Assert.Equal(new Rectangle(1, 1, 6, 6), analysis.Bounds);

        Assert.True(image.AutoCrop(cancellationToken: Ct));
        Assert.Equal(new Size(6, 6), image.Size);
        Assert.Same(first, image.Frames[0]);
        Assert.Same(second, image.Frames[1]);
        Assert.Same(poster, image.PosterFrame);
        Assert.Equal(new FrameDuration(1, 3), image.Frames[0].Metadata.Duration);
        Assert.Equal(new FrameDuration(2, 5), image.Frames[1].Metadata.Duration);
        AssertRows(image.Frames[0], "###...", "###...", "###...", "......", "......", "......");
        AssertRows(image.Frames[1], "......", "...###", "...###", "...###", "......", "......");
        AssertRows(image.PosterFrame!, "......", "...###", "...###", "...###", "......", ".#....");
    }

    // -----------------------------------------------------------------------------------------------------------------
    // Padding
    // -----------------------------------------------------------------------------------------------------------------

    [Fact]
    public void PaddingInsideTheCanvasKeepsTheOriginalPixels()
    {
        using var image = Draw<Rgba32>(
            ".........",
            "..,,,,,..",
            "..,...,..",
            "..,XXX,..",
            "..,X.X,..",
            "..,XXX,..",
            "..,...,..",
            "..,,,,,..",
            ".........");

        // Content (3, 3, 3, 3); kept rectangle (2, 1, 5, 7)
        Assert.True(image.AutoCrop(new AutoCropOptions { PaddingX = 1, PaddingY = 2 }, Ct));
        AssertRows(image.Frames[0], ",,,,,", ",...,", ",XXX,", ",X.X,", ",XXX,", ",...,", ",,,,,");
    }

    [Theory]
    [MemberData(nameof(AllFormats))]
    public void ExpandFillsOutsideTheCanvasWithTheBackgroundForEveryPixelType(PixelFormat format)
    {
        switch (format)
        {
            case PixelFormat.Rgba32: CheckExpand<Rgba32>(); break;
            case PixelFormat.Bgra32: CheckExpand<Bgra32>(); break;
            case PixelFormat.Rgb24: CheckExpand<Rgb24>(); break;
            case PixelFormat.Rgba64: CheckExpand<Rgba64>(); break;
            case PixelFormat.Gray8: CheckExpand<Gray8>(); break;
            case PixelFormat.Gray16: CheckExpand<Gray16>(); break;
            case PixelFormat.La16: CheckExpand<La16>(); break;
            case PixelFormat.La32: CheckExpand<La32>(); break;
            case PixelFormat.Rgb48: CheckExpand<Rgb48>(); break;
            case PixelFormat.A8: CheckExpand<A8>(); break;
            case PixelFormat.RgbaFloat: CheckExpand<RgbaFloat>(); break;
            case PixelFormat.RgbaHalf: CheckExpand<RgbaHalf>(); break;
            case PixelFormat.Argb32: CheckExpand<Argb32>(); break;
            case PixelFormat.Abgr32: CheckExpand<Abgr32>(); break;
            case PixelFormat.Bgr565: CheckExpand<Bgr565>(); break;
            case PixelFormat.Rgba1010102: CheckExpand<Rgba1010102>(); break;
            case PixelFormat.GrayFloat: CheckExpand<GrayFloat>(); break;
            case PixelFormat.GrayHalf: CheckExpand<GrayHalf>(); break;
            case PixelFormat.LaFloat: CheckExpand<LaFloat>(); break;
            case PixelFormat.LaHalf: CheckExpand<LaHalf>(); break;
            default: throw new ArgumentOutOfRangeException(nameof(format));
        }
    }

    private static void CheckExpand<TPixel>()
        where TPixel : unmanaged
    {
        foreach (var layout in new PixelStorageLayoutOptions?[] { null, new() { RowAlignment = 16, TargetSlabBytes = 16 } })
        {
            // Content (1, 1, 3, 3); kept rectangle (-1, -1, 7, 7): row 0, column 0 and row 6 are outside the 6 x 5 canvas
            using var image = Draw<TPixel>(layout, NearCorner);
            Assert.True(image.AutoCrop(new AutoCropOptions { PaddingX = 2, PaddingY = 2 }, Ct));
            AssertRows(
                image.Frames[0],
                ".......",
                ".,.....",
                "..XXX..",
                "..X,X..",
                "..XXX..",
                "......,",
                ".......");

            // Contain: the clamped rectangle is the whole canvas
            using var contained = Draw<TPixel>(layout, NearCorner);
            var storage = contained.Frames[0].Storage;
            Assert.False(contained.AutoCrop(new AutoCropOptions { PaddingX = 2, PaddingY = 2, PaddingMode = AutoCropPaddingMode.Contain }, Ct));
            Assert.Same(storage, contained.Frames[0].Storage);
            AssertRows(contained.Frames[0], NearCorner);
        }
    }

    [Fact]
    public void ACursorHotspotFollowsItsPixelOrFailsTheAutoCrop()
    {
        // Content (2, 1, 4, 4): the hotspot on its pixel (3, 2) is translated like the pixel
        using (var cropped = Draw<Rgba32>(Framed))
        {
            cropped.Frames[0].Metadata.Hotspot = new Point(3, 2);
            Assert.True(cropped.AutoCrop(cancellationToken: Ct));
            Assert.Equal(new Point(1, 1), cropped.Frames[0].Metadata.Hotspot);
        }

        // Kept rectangle (-1, -1, 7, 7): enlarging the canvas moves every pixel, and its hotspot, by the new margin
        using (var enlarged = Draw<Rgba32>(NearCorner))
        {
            enlarged.Frames[0].Metadata.Hotspot = new Point(5, 4);
            Assert.True(enlarged.AutoCrop(new AutoCropOptions { PaddingX = 2, PaddingY = 2 }, Ct));
            Assert.Equal(new Point(6, 5), enlarged.Frames[0].Metadata.Hotspot);
        }

        // A hotspot on a removed pixel is never dropped silently, whether the canvas only shrinks...
        using (var removed = Draw<Rgba32>(Framed))
        {
            removed.Frames[0].Metadata.Hotspot = new Point(0, 0);
            var exception = Assert.Throws<UnsupportedImageFeatureException>(() => removed.AutoCrop(cancellationToken: Ct));
            Assert.Equal("Cursor hotspot outside the kept region", exception.Feature);
            Assert.Equal(new Point(0, 0), removed.Frames[0].Metadata.Hotspot);
            AssertRows(removed.Frames[0], Framed);
        }

        // ... or grows on one side while it shrinks on the others: content (1, 3, 3, 3), kept rectangle (-1, 3, 7, 3)
        string[] rows =
        [
            "......,,..",
            "..........",
            "..........",
            ".XXX......",
            ".XXX......",
            ".XXX......",
            "..........",
            "..........",
        ];

        var options = new AutoCropOptions { PaddingX = 2 };
        using (var kept = Draw<Rgba32>(rows))
        {
            kept.Frames[0].Metadata.Hotspot = new Point(5, 5); // the last kept column and row
            Assert.True(kept.AutoCrop(options, Ct));
            Assert.Equal(new Size(7, 3), kept.Size);
            Assert.Equal(new Point(6, 2), kept.Frames[0].Metadata.Hotspot);
        }

        foreach (var hotspot in (Point[])[new Point(6, 3), new Point(1, 2), new Point(1, 6)])
        {
            using var image = Draw<Rgba32>(rows);
            image.Frames[0].Metadata.Hotspot = hotspot;
            Assert.Throws<UnsupportedImageFeatureException>(() => image.AutoCrop(options, Ct));
            Assert.Equal(new Size(10, 8), image.Size);
            Assert.Equal(hotspot, image.Frames[0].Metadata.Hotspot);
        }
    }

    [Fact]
    public void ContainClampsThePaddedRectangleToTheCanvas()
    {
        using var image = Draw<Rgba32>(
            "......,,..",
            "..........",
            "..........",
            ".XXX......",
            ".XXX......",
            ".XXX......",
            "..........",
            "..........");

        // Content (1, 3, 3, 3) padded by 3: (-2, 0, 9, 9), clamped to (0, 0, 7, 8)
        Assert.True(image.AutoCrop(new AutoCropOptions { PaddingX = 3, PaddingY = 3, PaddingMode = AutoCropPaddingMode.Contain }, Ct));
        AssertRows(
            image.Frames[0],
            "......,",
            ".......",
            ".......",
            ".XXX...",
            ".XXX...",
            ".XXX...",
            ".......",
            ".......");
    }

    [Fact]
    public void HugePaddingIsALimitErrorOrAClamp()
    {
        using var image = Draw<Rgba32>(Framed);
        var storage = image.Frames[0].Storage;

        var width = Assert.Throws<ImageResourceLimitException>(() => image.AutoCrop(new AutoCropOptions { PaddingX = int.MaxValue }, Ct));
        Assert.Equal(ImageResourceLimitKind.Width, width.Kind);
        Assert.Equal(4L + (2L * int.MaxValue), width.Requested);

        var height = Assert.Throws<ImageResourceLimitException>(() => image.AutoCrop(new AutoCropOptions { PaddingY = int.MaxValue }, Ct));
        Assert.Equal(ImageResourceLimitKind.Height, height.Kind);

        Assert.False(image.AutoCrop(new AutoCropOptions { PaddingX = int.MaxValue, PaddingY = int.MaxValue, PaddingMode = AutoCropPaddingMode.Contain }, Ct));
        Assert.Same(storage, image.Frames[0].Storage);
        AssertRows(image.Frames[0], Framed);
        Assert.Equal(0, image.Owner.ActiveLeaseCount);
    }

    // -----------------------------------------------------------------------------------------------------------------
    // Weights
    // -----------------------------------------------------------------------------------------------------------------

    [Fact]
    public void WeightsAreTheMeanSignedPositionOfTheDifferenceFromTheBackground()
    {
        // 8 x 8, black (difference 1) at x = 4..6, y = 2..4 on white.
        // X: 2x + 1 - 8 = 1, 3, 5 for each of 3 rows: 27. Y: 2y + 1 - 8 = -3, -1, 1 for each of 3 columns: -9.
        // Divided by 8 * 64 pixels: 27 / 512 and -9 / 512 (exact in binary).
        using var image = new Image<Rgba32>(8, 8, new Rgba32(255, 255, 255));
        Fill(image.Frames[0], new Rectangle(4, 2, 3, 3), new Rgba32(0, 0, 0));

        var analysis = image.AnalyzeAutoCrop(new AutoCropOptions { AnalyzeWeights = true }, Ct);
        Assert.Equal(new Rectangle(4, 2, 3, 3), analysis.Bounds);
        Assert.Equal(0.052734375, analysis.WeightX);
        Assert.Equal(-0.017578125, analysis.WeightY);

        var unweighted = image.AnalyzeAutoCrop(cancellationToken: Ct);
        Assert.Equal(0d, unweighted.WeightX);
        Assert.Equal(0d, unweighted.WeightY);

        using var gray = new Image<Gray16>(8, 8, new Gray16(65535));
        Fill(gray.Frames[0], new Rectangle(4, 2, 3, 3), new Gray16(0));
        var grayAnalysis = gray.AnalyzeAutoCrop(new AutoCropOptions { AnalyzeWeights = true }, Ct);
        Assert.Equal(0.052734375, grayAnalysis.WeightX);
        Assert.Equal(-0.017578125, grayAnalysis.WeightY);

        // A second, blank frame halves the mean: 27 / 1024 and -9 / 1024
        var blank = image.AppendFrame();
        Fill(blank, new Rectangle(0, 0, 8, 8), new Rgba32(255, 255, 255));
        analysis = image.AnalyzeAutoCrop(new AutoCropOptions { AnalyzeWeights = true }, Ct);
        Assert.Equal(0.0263671875, analysis.WeightX);
        Assert.Equal(-0.0087890625, analysis.WeightY);
    }

    [Fact]
    public void WeightsOfWideRowsAreExact()
    {
        // Rows longer than the chunks the weights are summed by: content on both sides of the chunk boundaries
        CheckWideRow<Rgba32>(new Rgba32(255, 255, 255), new Rgba32(0, 0, 0), byte.MaxValue);
        CheckWideRow<Gray16>(new Gray16(65535), new Gray16(0), ushort.MaxValue);

        static void CheckWideRow<TPixel>(TPixel background, TPixel content, double max)
            where TPixel : unmanaged
        {
            const int Width = 1300;
            const int Height = 5;
            using var image = new Image<TPixel>(Width, Height, background);
            Rectangle[] blocks = [new(3, 1, 2, 1), new(500, 1, 30, 2), new(1020, 2, 10, 2), new(1290, 3, 7, 1)];
            Int128 sumX = 0;
            Int128 sumY = 0;
            foreach (var block in blocks)
            {
                Fill(image.Frames[0], block, content);
                for (var y = block.Top; y < block.Bottom; y++)
                {
                    for (var x = block.Left; x < block.Right; x++)
                    {
                        sumX += (2 * x) + 1 - Width;
                        sumY += (2 * y) + 1 - Height;
                    }
                }
            }

            // Every content pixel has the largest difference: 10000 * max * max
            var mass = (Int128)(10000 * (long)max * (long)max);
            var scale = 10000d * max * max * (Width * Height);
            var analysis = image.AnalyzeAutoCrop(new AutoCropOptions { AnalyzeWeights = true }, Ct);
            Assert.Equal((double)(mass * sumX) / (scale * Width), analysis.WeightX);
            Assert.Equal((double)(mass * sumY) / (scale * Height), analysis.WeightY);
        }
    }

    [Fact]
    public void WeightsShiftThePaddedRectangle()
    {
        using var image = new Image<Rgba32>(8, 8, new Rgba32(255, 255, 255));
        var black = new Rgba32(0, 0, 0);
        var white = new Rgba32(255, 255, 255);
        Fill(image.Frames[0], new Rectangle(4, 2, 3, 3), black);
        using var unweighted = image.Clone();

        // Shift: trunc(40 * 27 / 512) = trunc(2.109375) = 2 and trunc(60 * -9 / 512) = trunc(-1.0546875) = -1.
        // Kept rectangle: (4 - 40 + 2, 2 - 60 - 1, 3 + 80, 3 + 120) = (-34, -59, 83, 123); the content is at (38, 61).
        Assert.True(image.AutoCrop(new AutoCropOptions { PaddingX = 40, PaddingY = 60, AnalyzeWeights = true }, Ct));
        Assert.Equal(new Size(83, 123), image.Size);
        var frame = image.Frames[0];
        Assert.Equal(black, frame[38, 61]);
        Assert.Equal(black, frame[40, 63]);
        Assert.Equal(white, frame[37, 61]);
        Assert.Equal(white, frame[41, 61]);
        Assert.Equal(white, frame[38, 60]);
        Assert.Equal(white, frame[38, 64]);
        Assert.Equal(white, frame[0, 0]);
        Assert.Equal(white, frame[82, 122]);

        // Without weights: (-36, -58, 83, 123); the content is at (40, 60)
        Assert.True(unweighted.AutoCrop(new AutoCropOptions { PaddingX = 40, PaddingY = 60 }, Ct));
        Assert.Equal(new Size(83, 123), unweighted.Size);
        Assert.Equal(black, unweighted.Frames[0][40, 60]);
        Assert.Equal(black, unweighted.Frames[0][42, 62]);
        Assert.Equal(white, unweighted.Frames[0][39, 60]);
        Assert.Equal(white, unweighted.Frames[0][40, 63]);
    }

    // -----------------------------------------------------------------------------------------------------------------
    // Applying an existing analysis
    // -----------------------------------------------------------------------------------------------------------------

    [Fact]
    public void KnownAnalysisIsAppliedWithoutAnalyzingAgain()
    {
        using var source = Draw<Rgba32>(Framed);
        var analysis = source.AnalyzeAutoCrop(cancellationToken: Ct);

        using var clone = source.Clone();
        Assert.True(clone.AutoCrop(analysis, new AutoCropOptions { PaddingX = 1 }, Ct));
        AssertRows(clone.Frames[0], ".XXXX.", ".X,,X.", ".X,,X.", ".XXXX.");

        // A blank image of the same size has no content of its own: the box of the analysis is used as is
        using var blank = new Image<Rgba32>(8, 7, new Rgba32(1, 2, 3));
        Assert.True(blank.AutoCrop(analysis, cancellationToken: Ct));
        Assert.Equal(new Size(4, 4), blank.Size);
        Assert.Equal(new Rgba32(1, 2, 3), blank.Frames[0][3, 3]);

        // The source is untouched
        AssertRows(source.Frames[0], Framed);
    }

    [Fact]
    public void KnownAnalysisMustMatchTheCanvasSize()
    {
        using var source = Draw<Rgba32>(Framed);
        var analysis = source.AnalyzeAutoCrop(cancellationToken: Ct);
        using var other = new Image<Rgba32>(8, 8, new Rgba32(255, 255, 255));
        Assert.Throws<ArgumentException>("analysis", () => other.AutoCrop(analysis, cancellationToken: Ct));
        Assert.Equal(new Size(8, 8), other.Size);
    }

    [Fact]
    public void FailedAnalysisLeavesTheImageUnchanged()
    {
        using var uniform = new Image<Rgba32>(8, 7, new Rgba32(255, 255, 255));
        var analysis = uniform.AnalyzeAutoCrop(cancellationToken: Ct);
        Assert.False(analysis.Success);

        using var image = Draw<Rgba32>(Framed);
        var storage = image.Frames[0].Storage;
        Assert.False(image.AutoCrop(analysis, new AutoCropOptions { PaddingX = 5 }, Ct));
        Assert.Same(storage, image.Frames[0].Storage);
        AssertRows(image.Frames[0], Framed);
    }

    [Fact]
    public void BackgroundThatThePixelFormatCannotRepresentIsRejectedBeforeEnlarging()
    {
        // A transparent background, applied to pixels without alpha
        using var transparent = new Image<Rgba32>(8, 7);
        Fill(transparent.Frames[0], new Rectangle(2, 1, 4, 4), new Rgba32(10, 20, 30));
        var analysis = transparent.AnalyzeAutoCrop(cancellationToken: Ct);
        Assert.Equal(new Rectangle(2, 1, 4, 4), analysis.Bounds);
        Assert.Equal(new Rgba32(0, 0, 0, 0), analysis.BackgroundColor);
        Assert.Equal(new Rgba64(0, 0, 0, 0), Widened(analysis));

        using var opaque = Draw<Rgb24>(Framed);
        var storage = opaque.Frames[0].Storage;
        Assert.Throws<UnsupportedImageFeatureException>(() => opaque.AutoCrop(analysis, new AutoCropOptions { PaddingX = 3 }, Ct));
        Assert.Same(storage, opaque.Frames[0].Storage);
        AssertRows(opaque.Frames[0], Framed);

        // No fill is needed inside the canvas: (-1, 1, 10, 4) clamped to (0, 1, 8, 4)
        Assert.True(opaque.AutoCrop(analysis, new AutoCropOptions { PaddingX = 3, PaddingMode = AutoCropPaddingMode.Contain }, Ct));
        AssertRows(opaque.Frames[0], "..XXXX..", "..X,,X..", "..X,,X..", "..XXXX..");
    }

    [Fact]
    public void WeightsAboveOneOfFloatingPointPixelsShiftThePaddingAsAWeightOfOne()
    {
        // 8 x 8, black with content of 1000 at x = 4..6, y = 2..4: the weights of WeightsShiftThePaddedRectangle times 1000,
        // 27000 / 512 and -9000 / 512. The shift is that of a weight of 1 or -1, so the kept rectangle still contains the
        // content box: (4 - 2 + 2, 2 - 2 - 2, 3 + 4, 3 + 4) for a padding of 2, clamped to the canvas by Contain
        var content = new RgbaFloat(1000, 1000, 1000);
        var background = new RgbaFloat(0, 0, 0);
        using var image = new Image<RgbaFloat>(8, 8, background);
        Fill(image.Frames[0], new Rectangle(4, 2, 3, 3), content);
        var analysis = image.AnalyzeAutoCrop(new AutoCropOptions { AnalyzeWeights = true }, Ct);
        Assert.Equal(new Rectangle(4, 2, 3, 3), analysis.Bounds);
        Assert.Equal(52.734375, analysis.WeightX);
        Assert.Equal(-17.578125, analysis.WeightY);

        using var contained = image.Clone();
        Assert.True(contained.AutoCrop(analysis, new AutoCropOptions { PaddingX = 2, PaddingY = 2, PaddingMode = AutoCropPaddingMode.Contain }, Ct));
        Assert.Equal(new Size(4, 5), contained.Size);
        Assert.Equal(content, contained.Frames[0][0, 2]);
        Assert.Equal(background, contained.Frames[0][3, 2]);

        Assert.True(image.AutoCrop(analysis, new AutoCropOptions { PaddingX = 2, PaddingY = 2, PaddingMode = AutoCropPaddingMode.Expand }, Ct));
        Assert.Equal(new Size(7, 7), image.Size);
        Assert.Equal(content, image.Frames[0][0, 4]);
        Assert.Equal(content, image.Frames[0][2, 6]);
        Assert.Equal(background, image.Frames[0][3, 4]);
    }

    [Fact]
    public void FloatingPointAnalysisWorksOnTheStoredValues()
    {
        // 8 x 8, a background of 2 (twice white) with content of 1 at x = 4..6, y = 2..4: the difference of the content is
        // 1, as for black on white in WeightsAreTheMeanSignedPositionOfTheDifferenceFromTheBackground, so the weights are
        // 27 / 512 and -9 / 512; the base type gives the background clipped to white
        using var image = new Image<RgbaFloat>(8, 8, new RgbaFloat(2, 2, 2));
        Fill(image.Frames[0], new Rectangle(4, 2, 3, 3), new RgbaFloat(1, 1, 1));
        var analysis = image.AnalyzeAutoCrop(new AutoCropOptions { AnalyzeWeights = true }, Ct);
        Assert.Equal(new Rectangle(4, 2, 3, 3), analysis.Bounds);
        Assert.Equal(new RgbaFloat(2, 2, 2), analysis.BackgroundColor);
        Assert.Equal(White64, Widened(analysis));
        Assert.Equal(0.052734375, analysis.WeightX);
        Assert.Equal(-0.017578125, analysis.WeightY);

        // The tolerance is threshold / 255 on the values (2126 + 7152 + 722 = 10000 times the difference of a gray): with a
        // threshold of 10, gray 2 - 9.5 / 255 is background, 2 - 10.5 / 255 is not, and neither is a negative red
        Fill(image.Frames[0], new Rectangle(0, 0, 8, 8), new RgbaFloat(2, 2, 2));
        Fill(image.Frames[0], new Rectangle(1, 1, 3, 3), new RgbaFloat(2 - (9.5f / 255), 2 - (9.5f / 255), 2 - (9.5f / 255)));
        Fill(image.Frames[0], new Rectangle(4, 3, 3, 3), new RgbaFloat(2 - (10.5f / 255), 2 - (10.5f / 255), 2 - (10.5f / 255)));
        image.Frames[0][5, 6] = new RgbaFloat(-1, 2, 2);
        Assert.Equal(new Rectangle(4, 3, 3, 4), image.AnalyzeAutoCrop(new AutoCropOptions { ColorThreshold = 10 }, Ct).Bounds);
    }

    [Fact]
    public void FloatingPointAnalysisAgreesWithTheSixteenBitAnalysis()
    {
        // The same pixels in [0, 1] analyzed as Rgba64 and as RgbaFloat (exact fractions of 65535) and RgbaHalf (within
        // 2^-12): the same content box and nearly the same weights; the background of RgbaFloat rounds back to the same
        // 16-bit color
        using var integer = new Image<Rgba64>(16, 12, new Rgba64(60000, 61000, 62000));
        Fill(integer.Frames[0], new Rectangle(3, 2, 7, 5), new Rgba64(1000, 30000, 50000, 40000));
        Fill(integer.Frames[0], new Rectangle(5, 4, 9, 6), new Rgba64(20000, 2000, 300, 65535));
        var options = new AutoCropOptions { AnalyzeWeights = true };
        var expected = integer.AnalyzeAutoCrop(options, Ct);
        Assert.True(expected.Success);

        using var single = integer.CloneAs<RgbaFloat>();
        var analysis = single.AnalyzeAutoCrop(options, Ct);
        Assert.Equal(expected.Bounds, analysis.Bounds);
        Assert.Equal(expected.BackgroundColor, Widened(analysis));
        Assert.Equal(expected.WeightX, analysis.WeightX, tolerance: 1e-9);
        Assert.Equal(expected.WeightY, analysis.WeightY, tolerance: 1e-9);

        using var half = integer.CloneAs<RgbaHalf>();
        var halfAnalysis = half.AnalyzeAutoCrop(options, Ct);
        Assert.Equal(expected.Bounds, halfAnalysis.Bounds);
        Assert.Equal(expected.WeightX, halfAnalysis.WeightX, tolerance: 1e-3);
        Assert.Equal(expected.WeightY, halfAnalysis.WeightY, tolerance: 1e-3);
    }

    [Fact]
    public void FloatingPointAnalysisRejectsSamplesThatAreNotFinite()
    {
        foreach (var value in new[] { float.NaN, float.PositiveInfinity })
        {
            using var image = Draw<RgbaFloat>(Framed);
            image.AppendFrame()[7, 6] = new RgbaFloat(1, 1, 1, value);
            var storage = image.Frames[0].Storage;
            var exception = Assert.Throws<UnsupportedImageFeatureException>(() => image.AnalyzeAutoCrop(cancellationToken: Ct));
            Assert.Equal("Auto-crop analysis of non-finite samples", exception.Feature);
            Assert.Contains("(7, 6) of frame 1", exception.Message, StringComparison.Ordinal);
            Assert.Throws<UnsupportedImageFeatureException>(() => image.AutoCrop(cancellationToken: Ct));
            Assert.Same(storage, image.Frames[0].Storage);
        }
    }

    [Fact]
    public void FloatingPointBackgroundIsExactInItsOwnPixelTypeOnly()
    {
        // The background of 1.5 fills an enlarged canvas of the same pixel type exactly (ExpandFillsOutsideTheCanvas...);
        // its Rgba64 is clipped, so the analysis cannot enlarge an image of another pixel type
        using var source = Draw<RgbaFloat>(NearCorner);
        var analysis = source.AnalyzeAutoCrop(cancellationToken: Ct);
        Assert.Equal(Ink<RgbaFloat>('.'), analysis.BackgroundColor);
        using (var half = Draw<RgbaHalf>(NearCorner))
        {
            CheckRejected(half, analysis);
        }

        using (var rgba64 = Draw<Rgba64>(NearCorner))
        {
            CheckRejected(rgba64, analysis);
        }

        // An analysis of integer pixels fills a floating-point canvas with its 16-bit background, which converts exactly
        using var integer = Draw<Rgba64>(NearCorner);
        using var floating = Draw<RgbaFloat>(NearCorner);
        Assert.True(floating.AutoCrop(integer.AnalyzeAutoCrop(cancellationToken: Ct), new AutoCropOptions { PaddingX = 2, PaddingY = 2 }, Ct));
        Assert.Equal(new RgbaFloat(0xFFFE / 65535f, 0xFFFD / 65535f, 0xFFFC / 65535f), floating.Frames[0][0, 0]);

        static void CheckRejected(Image target, AutoCropAnalysis analysis)
        {
            var exception = Assert.Throws<UnsupportedImageFeatureException>(() => target.AutoCrop(analysis, new AutoCropOptions { PaddingX = 2, PaddingY = 2 }, Ct));
            Assert.Equal("Auto-crop background fill", exception.Feature);
            Assert.Equal(new Size(6, 5), target.Size);

            // No fill is needed inside the canvas
            Assert.True(target.AutoCrop(analysis, new AutoCropOptions { PaddingX = 0, PaddingY = 0 }, Ct));
            Assert.Equal(new Size(3, 3), target.Size);
        }
    }

    [Theory]
    [InlineData(65535, 65535, 65535, 65535, true, true, true, true, true)]
    [InlineData(514, 514, 514, 65535, true, true, true, true, true)]
    [InlineData(0, 0, 0, 0, true, false, true, false, false)]             // not opaque
    [InlineData(257, 514, 771, 65535, true, true, true, false, false)]    // not gray
    [InlineData(258, 258, 258, 65535, false, false, true, false, true)]   // not an 8-bit value
    [InlineData(257, 257, 257, 32768, false, false, true, false, false)]  // alpha is not an 8-bit value
    public void ExactlyRepresentableColors(ushort r, ushort g, ushort b, ushort a, bool rgba32, bool rgb24, bool rgba64, bool gray8, bool gray16)
    {
        var color = new Rgba64(r, g, b, a);
        Assert.Equal(rgba32, PixelConverter.IsExactlyRepresentable(color, PixelFormat.Rgba32));
        Assert.Equal(rgba32, PixelConverter.IsExactlyRepresentable(color, PixelFormat.Bgra32));
        Assert.Equal(rgb24, PixelConverter.IsExactlyRepresentable(color, PixelFormat.Rgb24));
        Assert.Equal(rgba64, PixelConverter.IsExactlyRepresentable(color, PixelFormat.Rgba64));
        Assert.Equal(gray8, PixelConverter.IsExactlyRepresentable(color, PixelFormat.Gray8));
        Assert.Equal(gray16, PixelConverter.IsExactlyRepresentable(color, PixelFormat.Gray16));
    }

    // -----------------------------------------------------------------------------------------------------------------
    // State: the analysis is read-only, the crop is transactional
    // -----------------------------------------------------------------------------------------------------------------

    [Fact]
    public void AnalysisRentsNothingAndChangesNothing()
    {
        var pool = new SlabPool();
        using var image = DrawWithPool(pool, NearCorner);
        var snapshot = Snapshot.Capture(image);
        var rentals = 0;
        pool.RentFailureInjector = _ =>
        {
            rentals++;
            return null;
        };

        var analysis = image.AnalyzeAutoCrop(new AutoCropOptions { AnalyzeWeights = true, BucketThreshold = 0.5 }, Ct);

        pool.RentFailureInjector = null;
        Assert.True(analysis.Success);
        Assert.Equal(0, rentals);
        snapshot.AssertUnchanged(image);
    }

    [Fact]
    public void AnalysisIsRejectedWhileAFrameIsLeased()
    {
        using var image = Draw<Rgba32>(Framed);
        image.Frames[0].ProcessPixelRows(image, static (_, image) => Assert.Throws<InvalidOperationException>(() => image.AnalyzeAutoCrop(cancellationToken: Ct)));
        Assert.Equal(0, image.Owner.ActiveLeaseCount);
        Assert.True(image.AnalyzeAutoCrop(cancellationToken: Ct).Success);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)] // the poster replacement
    public void AllocationFailureWhileEnlargingLeavesTheImageUnchanged(int failingRental)
    {
        var pool = new SlabPool();
        using var image = DrawWithPool(pool, NearCorner);
        var snapshot = Snapshot.Capture(image);
        var rentals = 0;
        pool.RentFailureInjector = _ => ++rentals == failingRental ? new InjectedAllocationFailureException() : null;

        Assert.Throws<InjectedAllocationFailureException>(() => image.AutoCrop(new AutoCropOptions { PaddingX = 2, PaddingY = 2 }, Ct));

        pool.RentFailureInjector = null;
        snapshot.AssertUnchanged(image);
        Assert.True(image.AutoCrop(new AutoCropOptions { PaddingX = 2, PaddingY = 2 }, Ct)); // still usable
        Assert.Equal(new Size(7, 7), image.Size);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void CancellationWhileEnlargingLeavesTheImageUnchanged(int cancelAtRental)
    {
        var pool = new SlabPool();
        using var image = DrawWithPool(pool, NearCorner);
        var snapshot = Snapshot.Capture(image);
        using var cancellation = new CancellationTokenSource();
        var rentals = 0;
        pool.RentFailureInjector = _ =>
        {
            if (++rentals == cancelAtRental)
            {
                cancellation.Cancel();
            }

            return null;
        };

        Assert.ThrowsAny<OperationCanceledException>(() => image.AutoCrop(new AutoCropOptions { PaddingX = 2, PaddingY = 2 }, cancellation.Token));

        pool.RentFailureInjector = null;
        snapshot.AssertUnchanged(image);
    }

    // -----------------------------------------------------------------------------------------------------------------
    // ImageMagick-style trim (AutoCropOptions.Fuzz)
    // -----------------------------------------------------------------------------------------------------------------

    [Theory]
    [MemberData(nameof(AllFormats))]
    public void Trim_ContentBoxIsDetectedForEveryPixelType(PixelFormat format)
    {
        switch (format)
        {
            case PixelFormat.Rgba32: CheckTrim<Rgba32>(); break;
            case PixelFormat.Bgra32: CheckTrim<Bgra32>(); break;
            case PixelFormat.Rgb24: CheckTrim<Rgb24>(); break;
            case PixelFormat.Rgba64: CheckTrim<Rgba64>(); break;
            case PixelFormat.Gray8: CheckTrim<Gray8>(); break;
            case PixelFormat.Gray16: CheckTrim<Gray16>(); break;
            case PixelFormat.La16: CheckTrim<La16>(); break;
            case PixelFormat.La32: CheckTrim<La32>(); break;
            case PixelFormat.Rgb48: CheckTrim<Rgb48>(); break;
            case PixelFormat.A8: CheckTrim<A8>(); break;
            case PixelFormat.RgbaFloat: CheckTrim<RgbaFloat>(); break;
            case PixelFormat.RgbaHalf: CheckTrim<RgbaHalf>(); break;
            case PixelFormat.Argb32: CheckTrim<Argb32>(); break;
            case PixelFormat.Abgr32: CheckTrim<Abgr32>(); break;
            case PixelFormat.Bgr565: CheckTrim<Bgr565>(); break;
            case PixelFormat.Rgba1010102: CheckTrim<Rgba1010102>(); break;
            case PixelFormat.GrayFloat: CheckTrim<GrayFloat>(); break;
            case PixelFormat.GrayHalf: CheckTrim<GrayHalf>(); break;
            case PixelFormat.LaFloat: CheckTrim<LaFloat>(); break;
            case PixelFormat.LaHalf: CheckTrim<LaHalf>(); break;
            default: throw new ArgumentOutOfRangeException(nameof(format));
        }
    }

    private static void CheckTrim<TPixel>()
        where TPixel : unmanaged
    {
        // ',' is at most 5/255 from '.' in every sample (1/31 and 1/63 for Bgr565: a root mean square of 0.028), within a
        // fuzz of 4%; 'X' is far from it
        using var image = Draw<TPixel>(Framed);
        var options = new AutoCropOptions { Fuzz = 0.04 };
        var analysis = image.AnalyzeAutoCrop(options, Ct);
        Assert.True(analysis.Success);
        Assert.Equal(new Rectangle(2, 1, 4, 4), analysis.Bounds);
        Assert.Equal(Ink<TPixel>('.'), analysis.BackgroundColor);
        Assert.Equal(ExpectedBackground<TPixel>(), Widened(analysis));

        Assert.True(image.AutoCrop(options, Ct));
        AssertRows(image.Frames[0], "XXXX", "X,,X", "X,,X", "XXXX");

        // The background is now the top-left 'X': only the ',' pixels are content
        Assert.True(image.AutoCrop(options, Ct));
        AssertRows(image.Frames[0], ",,", ",,");
    }

    [Fact]
    public void Trim_CropsANoisyBorderThatTheBorderDetectionRejects()
    {
        // The border has 11 distinct levels, from 195 to 205: too many for a color threshold of 10, before and after the
        // retry (half the threshold, no inset for 8 pixels). Every level is within 5/255 of the top-left pixel (200)
        int[] noise = [200, 195, 196, 197, 198, 199, 201, 202, 203, 204, 205];
        var rows = GrayCanvas(8, 6, 200);
        for (var x = 0; x < 8; x++)
        {
            rows[0][x] = noise[x];
            rows[5][x] = noise[(x + 3) % noise.Length];
        }

        for (var y = 1; y < 5; y++)
        {
            rows[y][0] = noise[(y + 5) % noise.Length];
            rows[y][7] = noise[(y + 8) % noise.Length];
        }

        rows[2][3] = 100;
        rows[3][5] = 100;
        using var image = Gray(rows);

        Assert.False(image.AnalyzeAutoCrop(new AutoCropOptions { ColorThreshold = 10 }, Ct).Success);

        var analysis = image.AnalyzeAutoCrop(new AutoCropOptions { Fuzz = 0.04 }, Ct);
        Assert.True(analysis.Success);
        Assert.Equal(new Gray8(200), analysis.BackgroundColor);
        Assert.Equal(new Rectangle(3, 2, 3, 2), analysis.Bounds);
    }

    [Theory]
    [InlineData(241, false)] // |d| = 14/255 <= sqrt(2) * 10/255 = 14.14/255
    [InlineData(240, true)] // 15/255
    [InlineData(255, false)]
    public void Trim_GrayPixelIsBackgroundUpToTheFuzzTimesSquareRootOfTwo(int level, bool isContent)
    {
        // For gray pixels the three color differences are equal: 3 d^2 <= 6 fuzz^2 (both pixels carry the fuzz)
        foreach (var sixteenBit in (bool[])[false, true])
        {
            using Image image = sixteenBit ? new Image<Gray16>(5, 5, new Gray16(65535)) : new Image<Gray8>(5, 5, new Gray8(255));
            if (image is Image<Gray16> gray16)
            {
                gray16.Frames[0][3, 2] = new Gray16((ushort)(level * 257));
            }
            else
            {
                ((Image<Gray8>)image).Frames[0][3, 2] = new Gray8((byte)level);
            }

            var analysis = image.AnalyzeAutoCrop(new AutoCropOptions { Fuzz = 10 / 255d }, Ct);
            Assert.True(analysis.Success);
            Assert.Equal(isContent ? new Rectangle(3, 2, 1, 1) : Rectangle.Empty, analysis.Bounds);
        }
    }

    [Theory]
    [InlineData(0.06, false)] // 30/255 = 0.118 <= 0.06 * sqrt(6) = 0.147
    [InlineData(0.04, true)] // 0.118 > 0.04 * sqrt(6) = 0.098
    public void Trim_ColorDistanceIsTheSumOfTheSquaresOfTheChannels(double fuzz, bool isContent)
    {
        using var image = new Image<Rgb24>(4, 4, new Rgb24(255, 255, 255));
        image.Frames[0][1, 2] = new Rgb24(225, 255, 255);
        var analysis = image.AnalyzeAutoCrop(new AutoCropOptions { Fuzz = fuzz }, Ct);
        Assert.Equal(isContent ? new Rectangle(1, 2, 1, 1) : Rectangle.Empty, analysis.Bounds);
    }

    [Fact]
    public void Trim_FuzzZeroKeepsEveryDifferentPixel()
    {
        using var image = new Image<Rgba64>(5, 4, new Rgba64(1000, 2000, 3000));
        image.Frames[0][4, 3] = new Rgba64(1000, 2000, 3001);
        var options = new AutoCropOptions { Fuzz = 0 };
        Assert.Equal(new Rectangle(4, 3, 1, 1), image.AnalyzeAutoCrop(options, Ct).Bounds);

        // A uniform image becomes a single transparent black pixel, as ImageMagick makes it
        image.Frames[0][4, 3] = new Rgba64(1000, 2000, 3000);
        var analysis = image.AnalyzeAutoCrop(options, Ct);
        Assert.True(analysis.Success);
        Assert.Equal(Rectangle.Empty, analysis.Bounds);
        Assert.True(image.AutoCrop(options, Ct));
        Assert.Equal(new Size(1, 1), image.Size);
        Assert.Equal(new Rgba64(0, 0, 0, 0), image.Frames[0][0, 0]);
    }

    [Fact]
    public void Trim_UniformImageWithoutAlphaBecomesASingleBlackPixel()
    {
        using var image = new Image<Rgb24>(3, 2, new Rgb24(200, 100, 50));
        Assert.True(image.AutoCrop(new AutoCropOptions { Fuzz = 0.04 }, Ct));
        Assert.Equal(new Size(1, 1), image.Size);
        Assert.Equal(new Rgb24(0, 0, 0), image.Frames[0][0, 0]);
    }

    [Fact]
    public void Trim_ColorsOfTransparentPixelsAreWeightedByAlpha()
    {
        // Background: transparent. A hidden red and a red of alpha 5 (dA = 5/255 <= 0.04, the product of alphas is 0) are
        // background; a red of alpha 20 (dA = 20/255 > 0.04) is content
        using var image = new Image<Rgba32>(6, 5, new Rgba32(0, 0, 0, 0));
        image.Frames[0][1, 1] = new Rgba32(255, 0, 0, 0);
        image.Frames[0][4, 1] = new Rgba32(255, 0, 0, 5);
        image.Frames[0][2, 3] = new Rgba32(255, 0, 0, 20);
        var analysis = image.AnalyzeAutoCrop(new AutoCropOptions { Fuzz = 0.04 }, Ct);
        Assert.Equal(new Rectangle(2, 3, 1, 1), analysis.Bounds);
        Assert.Equal(new Rgba32(0, 0, 0, 0), analysis.BackgroundColor);
    }

    [Fact]
    public void Trim_EachEdgeIsComparedWithItsCorner()
    {
        // The left and top bounds come from the top-left pixel, the right bound from the top-right one, the bottom bound
        // from the bottom-left one. A red right column is the color of the top-right corner: it is trimmed
        var white = new Rgba32(255, 255, 255);
        var red = new Rgba32(255, 0, 0);
        using var image = new Image<Rgba32>(8, 6, white);
        image.Frames[0][3, 2] = new Rgba32(0, 0, 0);
        Fill(image.Frames[0], new Rectangle(7, 0, 1, 6), red);
        var options = new AutoCropOptions { Fuzz = 0.04 };
        Assert.Equal(new Rectangle(3, 0, 4, 6), image.AnalyzeAutoCrop(options, Ct).Bounds);

        // A red bottom row is not the color of the bottom-left corner: it is kept, and starts the content on the left
        Fill(image.Frames[0], new Rectangle(7, 0, 1, 6), white);
        Fill(image.Frames[0], new Rectangle(0, 5, 8, 1), red);
        Assert.Equal(new Rectangle(0, 2, 8, 3), image.AnalyzeAutoCrop(options, Ct).Bounds);
    }

    [Fact]
    public void Trim_ABoundOfZeroIsAnEmptyTrim()
    {
        // As ImageMagick computes it: a top-left pixel of another color puts every bound at 0, and a bound of 0 means that
        // there is nothing to keep
        using var image = new Image<Rgba32>(6, 4, new Rgba32(255, 255, 255));
        image.Frames[0][0, 0] = new Rgba32(0, 0, 0);
        Assert.Equal(Rectangle.Empty, image.AnalyzeAutoCrop(new AutoCropOptions { Fuzz = 0.04 }, Ct).Bounds);

        // Whereas a bottom-right pixel of another color is the content
        image.Frames[0][0, 0] = new Rgba32(255, 255, 255);
        image.Frames[0][5, 3] = new Rgba32(0, 0, 0);
        Assert.Equal(new Rectangle(5, 3, 1, 1), image.AnalyzeAutoCrop(new AutoCropOptions { Fuzz = 0.04 }, Ct).Bounds);
    }

    [Fact]
    public void Trim_ContentOnlyInTheFirstColumnOrRowIsBackground()
    {
        // The rule of ImageMagick, as its trims of the corpus show (corner-bottom-left, corner-top-right): a content that
        // reaches no other column, or no other row, leaves nothing to keep. The last column and row are content
        var options = new AutoCropOptions { Fuzz = 0.05 };
        var white = new Rgba32(255, 255, 255);
        var black = new Rgba32(0, 0, 0);
        foreach (var (line, expected) in new[]
        {
            (new Rectangle(0, 40, 1, 20), Rectangle.Empty),
            (new Rectangle(40, 0, 20, 1), Rectangle.Empty),
            (new Rectangle(99, 40, 1, 20), new Rectangle(99, 40, 1, 20)),
            (new Rectangle(40, 99, 20, 1), new Rectangle(40, 99, 20, 1)),
            (new Rectangle(0, 40, 2, 20), new Rectangle(0, 40, 2, 20)),
        })
        {
            using var image = new Image<Rgba32>(100, 100, white);
            Fill(image.Frames[0], line, black);
            Assert.Equal(expected, image.AnalyzeAutoCrop(options, Ct).Bounds);
            Assert.True(image.AutoCrop(options, Ct));
            Assert.Equal(expected.IsEmpty ? new Size(1, 1) : expected.Size, image.Size);
        }
    }

    [Fact]
    public void Trim_ContentBoxIsTheUnionOfTheTrimOfEveryFrame()
    {
        // Frame 0: (2, 2). Frame 1: (4, 3), then also its top-left pixel: its left and top bounds are those of the first
        // white pixels, 0, and its right and bottom bounds those of (4, 3)
        using var image = new Image<Rgba32>(6, 5, new Rgba32(255, 255, 255));
        var black = new Rgba32(0, 0, 0);
        image.Frames[0][2, 2] = black;
        var second = image.AppendFrame(image.Frames[0]);
        second[2, 2] = new Rgba32(255, 255, 255);
        second[4, 3] = black;
        var options = new AutoCropOptions { Fuzz = 0.04 };
        Assert.Equal(new Rectangle(2, 2, 3, 2), image.AnalyzeAutoCrop(options, Ct).Bounds);

        second[0, 0] = black;
        Assert.Equal(new Rectangle(0, 0, 5, 4), image.AnalyzeAutoCrop(options, Ct).Bounds);
    }

    [Fact]
    public void Trim_PaddingIsKept()
    {
        using var image = new Image<Gray8>(7, 7, new Gray8(255));
        image.Frames[0][3, 2] = new Gray8(0);
        Assert.True(image.AutoCrop(new AutoCropOptions { Fuzz = 0.04, PaddingX = 1, PaddingY = 2, PaddingMode = AutoCropPaddingMode.Contain }, Ct));
        Assert.Equal(new Size(3, 5), image.Size);
        Assert.Equal(new Gray8(0), image.Frames[0][1, 2]);
    }

    // -----------------------------------------------------------------------------------------------------------------
    // Helpers
    // -----------------------------------------------------------------------------------------------------------------

    /// <summary>
    /// The pixel of an ink: '.' is the background, ',' a color within the default tolerance of the background, 'X' the
    /// content ('#' is opaque black, for images built on white). The 16-bit inks have distinct low bytes.
    /// </summary>
    private static TPixel Ink<TPixel>(char ink)
        where TPixel : unmanaged
    {
        if (ink == '#')
            return Ink<TPixel>(0, 0, 0, 0, 0, 0);

        // The floating-point inks are outside [0, 1]: a background brighter than white, a near-background 5/255 darker,
        // and content with a negative color. The analysis works on the values without clipping them.
        if (typeof(TPixel) == typeof(RgbaFloat) || typeof(TPixel) == typeof(RgbaHalf))
        {
            return ink switch
            {
                '.' => FloatInk<TPixel>(1.5f, 1.5f, 1.5f),
                ',' => FloatInk<TPixel>(1.5f - (5f / 255), 1.5f - (5f / 255), 1.5f - (5f / 255)),
                'X' => FloatInk<TPixel>(-0.25f, 20f / 255, 30f / 255),
                _ => throw new ArgumentOutOfRangeException(nameof(ink)),
            };
        }

        return ink switch
        {
            '.' => Ink<TPixel>(255, 255, 255, 0xFFFE, 0xFFFD, 0xFFFC),
            ',' => Ink<TPixel>(250, 250, 250, 0xFEFE, 0xFDFD, 0xFCFC),
            'X' => Ink<TPixel>(10, 20, 30, 0x0102, 0x0304, 0x0506),
            _ => throw new ArgumentOutOfRangeException(nameof(ink)),
        };
    }

    private static TPixel Ink<TPixel>(byte r, byte g, byte b, ushort r16, ushort g16, ushort b16)
        where TPixel : unmanaged
    {
        object pixel = typeof(TPixel) switch
        {
            var t when t == typeof(Rgba32) => new Rgba32(r, g, b),
            var t when t == typeof(Bgra32) => new Bgra32(r, g, b),
            var t when t == typeof(Rgb24) => new Rgb24(r, g, b),
            var t when t == typeof(Rgba64) => new Rgba64(r16, g16, b16),
            var t when t == typeof(Gray8) => new Gray8(r),
            var t when t == typeof(Gray16) => new Gray16(r16),
            var t when t == typeof(La16) => new La16(r),
            var t when t == typeof(La32) => new La32(r16),
            var t when t == typeof(Rgb48) => new Rgb48(r16, g16, b16),

            // An alpha mask has no color: the level of the ink is its alpha (the background is opaque black)
            var t when t == typeof(A8) => new A8(r),
            var t when t == typeof(Argb32) => new Argb32(r, g, b),
            var t when t == typeof(Abgr32) => new Abgr32(r, g, b),

            // The packed formats get the nearest components of the 8-bit and 16-bit inks
            var t when t == typeof(Bgr565) => new Bgr565((byte)Nearest(r, 255, 31), (byte)Nearest(g, 255, 63), (byte)Nearest(b, 255, 31)),
            var t when t == typeof(Rgba1010102) => new Rgba1010102((ushort)Nearest(r16, 65535, 1023), (ushort)Nearest(g16, 65535, 1023), (ushort)Nearest(b16, 65535, 1023)),
            _ when PixelFormats.IsFloatingPoint(PixelFormats.GetPixelFormat<TPixel>()) => FloatInk<TPixel>(r / 255f, g / 255f, b / 255f),
            _ => throw new NotSupportedException(),
        };

        return (TPixel)pixel;
    }

    private static int Nearest(int value, int max, int componentMax) => ((value * componentMax) + (max / 2)) / max;

    private static TPixel FloatInk<TPixel>(float r, float g, float b)
        where TPixel : unmanaged
    {
        // A gray format gets the red level of the ink
        object pixel = typeof(TPixel) switch
        {
            var t when t == typeof(RgbaFloat) => new RgbaFloat(r, g, b),
            var t when t == typeof(RgbaHalf) => new RgbaHalf((Half)r, (Half)g, (Half)b),
            var t when t == typeof(GrayFloat) => new GrayFloat(r),
            var t when t == typeof(GrayHalf) => new GrayHalf((Half)r),
            var t when t == typeof(LaFloat) => new LaFloat(r),
            var t when t == typeof(LaHalf) => new LaHalf((Half)r),
            _ => throw new NotSupportedException(),
        };
        return (TPixel)pixel;
    }

    /// <summary>The background of an analysis as the untyped API gives it: widened to 16 bits.</summary>
    private static Rgba64 Widened(AutoCropAnalysis analysis) => analysis.BackgroundColor;

    /// <summary>The '.' ink widened to 16 bits by hand (the 1.5 of the floating-point inks is clipped to white).</summary>
    private static Rgba64 ExpectedBackground<TPixel>()
        where TPixel : unmanaged
    {
        if (typeof(TPixel) == typeof(Rgba64) || typeof(TPixel) == typeof(Rgb48))
            return new Rgba64(0xFFFE, 0xFFFD, 0xFFFC);

        if (typeof(TPixel) == typeof(Gray16) || typeof(TPixel) == typeof(La32))
            return new Rgba64(0xFFFE, 0xFFFE, 0xFFFE);

        if (typeof(TPixel) == typeof(A8))
            return new Rgba64(0, 0, 0, ushort.MaxValue);

        return White64;
    }

    private static Image<TPixel> Draw<TPixel>(params string[] rows)
        where TPixel : unmanaged
        => Draw<TPixel>(layout: null, rows);

    private static Image<TPixel> Draw<TPixel>(PixelStorageLayoutOptions? layout, params string[] rows)
        where TPixel : unmanaged
    {
        var image = new Image<TPixel>(ImageConfiguration.Default, new Size(rows[0].Length, rows.Length), scope: null, layout);
        DrawFrame(image.Frames[0], rows);
        return image;
    }

    /// <summary>A two-frame Rgba32 image with a poster, charged to a scope that uses <paramref name="pool"/>.</summary>
    private static Image<Rgba32> DrawWithPool(SlabPool pool, string[] rows)
    {
        var configuration = ImageConfiguration.Default;
        var image = new Image<Rgba32>(configuration, new Size(rows[0].Length, rows.Length), new AllocationScope(configuration.Limits, pool), layoutOptions: null);
        DrawFrame(image.Frames[0], rows);
        image.AppendFrame(image.Frames[0]);
        image.SetPosterFrame(image.Frames[0]);
        return image;
    }

    private static void DrawFrame<TPixel>(ImageFrame<TPixel> frame, string[] rows)
        where TPixel : unmanaged
    {
        for (var y = 0; y < rows.Length; y++)
        {
            for (var x = 0; x < rows[y].Length; x++)
            {
                frame[x, y] = Ink<TPixel>(rows[y][x]);
            }
        }
    }

    private static void AssertRows<TPixel>(ImageFrame<TPixel> frame, params string[] rows)
        where TPixel : unmanaged
    {
        Assert.Equal(new Size(rows[0].Length, rows.Length), frame.Size);
        for (var y = 0; y < rows.Length; y++)
        {
            for (var x = 0; x < rows[y].Length; x++)
            {
                var expected = Ink<TPixel>(rows[y][x]);
                var actual = frame[x, y];
                if (!EqualityComparer<TPixel>.Default.Equals(expected, actual))
                    Assert.Fail(string.Create(CultureInfo.InvariantCulture, $"Pixel ({x},{y}): expected '{rows[y][x]}' ({expected}), got {actual}."));
            }
        }
    }

    private static void Fill<TPixel>(ImageFrame<TPixel> frame, Rectangle rectangle, TPixel pixel)
        where TPixel : unmanaged
    {
        for (var y = rectangle.Top; y < rectangle.Bottom; y++)
        {
            for (var x = rectangle.Left; x < rectangle.Right; x++)
            {
                frame[x, y] = pixel;
            }
        }
    }

    /// <summary>A gray canvas of one value with a few pixels set.</summary>
    private static int[][] GrayCanvas(int width, int height, int value, params (int X, int Y, int Value)[] pixels)
    {
        var rows = new int[height][];
        for (var y = 0; y < height; y++)
        {
            rows[y] = new int[width];
            rows[y].AsSpan().Fill(value);
        }

        foreach (var (x, y, pixel) in pixels)
        {
            rows[y][x] = pixel;
        }

        return rows;
    }

    private static Image<Gray8> Gray(int[][] rows)
    {
        var image = new Image<Gray8>(rows[0].Length, rows.Length);
        for (var y = 0; y < rows.Length; y++)
        {
            for (var x = 0; x < rows[y].Length; x++)
            {
                image.Frames[0][x, y] = new Gray8((byte)rows[y][x]);
            }
        }

        return image;
    }

    /// <summary>Everything a read-only analysis or a failed auto-crop must preserve.</summary>
    [Theory]
    [InlineData(CropEnergy.Edges)]
    [InlineData(CropEnergy.Saliency)]
    public void SuggestCrop_OfTheWholeCanvasAllocatesNothing(CropEnergy energy)
    {
        var options = new CropSuggestionOptions { Energy = energy };
        using var image = new Image<Rgba32>(64, 64, new ImageConfiguration { Limits = new ImageResourceLimits { MaxLiveAllocationBytes = 16384 } });
        Assert.Equal(new Rectangle(0, 0, 64, 64), image.SuggestCrop(1, 1, options, Ct));
        Assert.Equal(new Rectangle(0, 0, 64, 64), image.Frames[0].SuggestCrop(1, 1, options, Ct));
        Assert.Throws<ImageResourceLimitException>(() => image.SuggestCrop(2, 1, options, Ct));

        // The checks are the ones of the other crops
        Assert.Throws<OperationCanceledException>(() => image.SuggestCrop(1, 1, options, new CancellationToken(canceled: true)));
        image.Frames[0].ProcessPixelRows(_ => Assert.Throws<InvalidOperationException>(() => image.SuggestCrop(1, 1, options, Ct)));

        using var floats = new Image<RgbaFloat>(4, 4);
        floats.AppendFrame()[3, 2] = new RgbaFloat(0, float.NaN, 0, 1);
        var whole = Assert.Throws<UnsupportedImageFeatureException>(() => floats.SuggestCrop(1, 1, options, Ct));
        var other = Assert.Throws<UnsupportedImageFeatureException>(() => floats.SuggestCrop(2, 1, options, Ct));
        Assert.Equal(other.Message, whole.Message);
        Assert.Equal(new Rectangle(0, 0, 4, 4), floats.Frames[0].SuggestCrop(1, 1, options, Ct));
    }

    #region SuggestCrop_KeepTheSubject
    [Fact]
    public void SuggestCrop_KeepTheSubject()
    {
        // A wide photo: a flat sky, with a detailed subject on the right
        using var image = new Image<Rgb24>(160, 90, new Rgb24(120, 170, 230));
        for (var y = 30; y < 80; y++)
        {
            for (var x = 110; x < 150; x++)
            {
                image.Frames[0][x, y] = (x + y) % 3 == 0 ? new Rgb24(40, 30, 20) : new Rgb24(200, 180, 90);
            }
        }

        // The square crop keeps the subject instead of the middle of the sky
        var crop = image.SuggestCrop(1, 1);
        Assert.Equal(new Size(90, 90), crop.Size);
        Assert.True(crop.X <= 110 && crop.Right >= 150, $"The crop {crop} cuts the subject");

        image.Crop(crop);
        Assert.Equal(new Size(90, 90), image.Size);
    }
    #endregion

    [Theory]
    [InlineData(4000, 3000, 1, 1, 1.0, 3000, 3000)]
    [InlineData(4000, 3000, 16, 9, 1.0, 4000, 2250)]
    [InlineData(4000, 3000, 9, 16, 1.0, 1688, 3000)]
    [InlineData(4000, 3000, 4, 3, 1.0, 4000, 3000)]
    [InlineData(4000, 3000, 4, 3, 0.5, 2000, 1500)]
    [InlineData(3, 1000, 1, 1, 1.0, 3, 3)]
    [InlineData(1, 1, 16, 9, 0.01, 1, 1)]
    public void SuggestCrop_SizeIsTheLargestRectangleOfTheRatio(int width, int height, int aspectWidth, int aspectHeight, double scale, int expectedWidth, int expectedHeight)
        => Assert.Equal(new Size(expectedWidth, expectedHeight), CropSuggester.GetCropSize(new Size(width, height), aspectWidth, aspectHeight, scale));

    [Theory]
    [InlineData(CropEnergy.Edges)]
    [InlineData(CropEnergy.Saliency)]
    public void SuggestCrop_FlatImagesGetTheCenteredCrop(CropEnergy energy)
    {
        // 21 positions: the middle one; with an even number of positions, the left one of the two in the middle
        using var odd = new Image<Rgba32>(40, 20, new Rgba32(10, 200, 30, 255));
        Assert.Equal(new Rectangle(10, 0, 20, 20), odd.SuggestCrop(1, 1, new CropSuggestionOptions { Energy = energy }, Ct));
        using var even = new Image<Rgba32>(41, 20, new Rgba32(10, 200, 30, 255));
        Assert.Equal(new Rectangle(10, 0, 20, 20), even.SuggestCrop(1, 1, new CropSuggestionOptions { Energy = energy }, Ct));
        using var tall = new Image<Gray16>(10, 31);
        Assert.Equal(new Rectangle(0, 10, 10, 10), tall.SuggestCrop(1, 1, new CropSuggestionOptions { Energy = energy }, Ct));
        Assert.Equal(new Rectangle(0, 0, 10, 31), tall.SuggestCrop(10, 31, cancellationToken: Ct));
    }

    [Fact]
    public void SuggestCrop_SaliencyKeepsASmoothSubjectThatStandsOut()
    {
        // A smooth red disc on a gray background with a fine gray texture on the left: the texture has the edges, the disc
        // the saliency
        using var image = new Image<Rgb24>(120, 40);
        for (var y = 0; y < 40; y++)
        {
            for (var x = 0; x < 120; x++)
            {
                var distance = Math.Sqrt(((x - 95.5) * (x - 95.5)) + ((y - 19.5) * (y - 19.5)));
                var weight = Math.Clamp((14 - distance) / 6, 0, 1);
                var texture = x < 40 && (x + y) % 2 == 0 ? 40 : 0;
                image.Frames[0][x, y] = new Rgb24((byte)(128 + texture + (weight * 100)), (byte)(128 + texture - (weight * 100)), (byte)(128 + texture - (weight * 100)));
            }
        }

        var salient = image.SuggestCrop(1, 1, new CropSuggestionOptions { Energy = CropEnergy.Saliency }, Ct);
        Assert.True(salient.X <= 82 && salient.Right >= 110, $"The crop {salient} cuts the disc");
        var detailed = image.SuggestCrop(1, 1, new CropSuggestionOptions { Energy = CropEnergy.Edges }, Ct);
        Assert.Equal(0, detailed.X);
    }

    [Fact]
    public void SuggestCrop_ScaleZoomsOnTheContent()
    {
        using var image = new Image<Gray8>(100, 50);
        for (var y = 20; y < 30; y++)
        {
            for (var x = 60; x < 70; x++)
            {
                image.Frames[0][x, y] = new Gray8((byte)((x + y) % 2 * 255));
            }
        }

        var crop = image.SuggestCrop(2, 1, new CropSuggestionOptions { Scale = 0.3 }, Ct);
        Assert.Equal(new Size(30, 15), crop.Size);
        Assert.True(crop.X <= 59 && crop.Right >= 70 && crop.Y <= 19 && crop.Bottom >= 30, $"The crop {crop} cuts the detail");
    }

    [Fact]
    public void SuggestCrop_TransparentAreasHaveNoContent()
    {
        // A transparent image hiding strong noise, with a small opaque subject on the right
        using var image = new Image<Rgba32>(80, 20);
        using var clean = new Image<Rgba32>(80, 20);
        for (var y = 0; y < 20; y++)
        {
            for (var x = 0; x < 80; x++)
            {
                var subject = x is >= 62 and < 70 && y is >= 6 and < 14;
                var pixel = subject ? new Rgba32(90, 90, 90, 255) : new Rgba32((byte)((x * 37) + (y * 91)), (byte)(x * y), 255, 0);
                image.Frames[0][x, y] = pixel;
                clean.Frames[0][x, y] = subject ? pixel : default;
            }
        }

        // The hidden colors do not count: the crop is the one of the subject on transparent black
        var crop = image.SuggestCrop(1, 1, cancellationToken: Ct);
        Assert.True(crop.X <= 61 && crop.Right >= 70, $"The crop {crop} cuts the subject");
        Assert.Equal(clean.SuggestCrop(1, 1, cancellationToken: Ct), crop);
    }

    [Fact]
    public void SuggestCrop_AddsTheEnergiesOfEveryFrame()
    {
        // Frame 0 has a detail on the left, frame 1 a stronger one on the right
        using var image = new Image<Gray8>(60, 20);
        var second = image.AppendFrame();
        for (var y = 0; y < 20; y++)
        {
            for (var x = 0; x < 6; x++)
            {
                image.Frames[0][x + 2, y] = new Gray8((byte)((x + y) % 2 * 120));
                second[x + 50, y] = new Gray8((byte)((x + y) % 2 * 250));
            }
        }

        var all = image.SuggestCrop(1, 1, cancellationToken: Ct);
        Assert.True(all.X <= 49 && all.Right >= 56, $"The crop {all} cuts the stronger detail");
        var first = image.Frames[0].SuggestCrop(1, 1, cancellationToken: Ct);
        Assert.True(first.X <= 1 && first.Right >= 8, $"The crop {first} cuts the detail of the first frame");
        Assert.Equal(all, image.Frames[1].SuggestCrop(1, 1, cancellationToken: Ct));
    }

    [Fact]
    public void SuggestCrop_ReadsEveryPixelFormatAndClampsHighDynamicRangeSamples()
    {
        using var image = new Image<Rgba32>(60, 20, new Rgba32(20, 20, 20, 255));
        for (var y = 0; y < 20; y++)
        {
            for (var x = 44; x < 52; x++)
            {
                image.Frames[0][x, y] = new Rgba32((byte)((x + y) % 2 * 200), 40, 40, 255);
            }
        }

        var expected = image.SuggestCrop(1, 1, cancellationToken: Ct);
        Func<Image, Image>[] conversions = [i => i.CloneAs<Gray8>(), i => i.CloneAs<La32>(), i => i.CloneAs<Rgb48>(), i => i.CloneAs<Bgra32>(), i => i.CloneAs<Rgba1010102>(), i => i.CloneAs<RgbaHalf>(), i => i.CloneAs<RgbaFloat>()];
        foreach (var conversion in conversions)
        {
            using var converted = conversion(image);
            Assert.Equal(expected, converted.SuggestCrop(1, 1, cancellationToken: Ct));
        }

        using var floats = image.CloneAs<RgbaFloat>();
        floats.Frames[0][1, 1] = new RgbaFloat(50f, 50f, 50f);
        Assert.Equal(expected, floats.SuggestCrop(1, 1, cancellationToken: Ct));
        floats.Frames[0][1, 1] = new RgbaFloat(float.NaN, 0, 0);
        Assert.Throws<UnsupportedImageFeatureException>(() => floats.SuggestCrop(1, 1, cancellationToken: Ct));
    }

    [Fact]
    public void SuggestCrop_ValidatesItsArguments()
    {
        using var image = new Image<Rgb24>(10, 10);
        Assert.Throws<ArgumentNullException>("image", () => ((Image)null!).SuggestCrop(1, 1));
        Assert.Throws<ArgumentNullException>("frame", () => ((ImageFrame)null!).SuggestCrop(1, 1));
        Assert.Throws<ArgumentOutOfRangeException>("aspectWidth", () => image.SuggestCrop(0, 1));
        Assert.Throws<ArgumentOutOfRangeException>("aspectHeight", () => image.Frames[0].SuggestCrop(1, -2));
        Assert.Throws<ArgumentOutOfRangeException>("value", () => new CropSuggestionOptions { Scale = 0 });
        Assert.Throws<ArgumentOutOfRangeException>("value", () => new CropSuggestionOptions { Scale = 1.5 });
        Assert.Throws<ArgumentOutOfRangeException>("value", () => new CropSuggestionOptions { Energy = (CropEnergy)5 });
        using var source = new CancellationTokenSource();
        source.Cancel();
        Assert.Throws<OperationCanceledException>(() => image.SuggestCrop(1, 1, cancellationToken: source.Token));
        var frame = image.Frames[0];
        image.Dispose();
        Assert.Throws<ObjectDisposedException>(() => image.SuggestCrop(1, 1));
        Assert.Throws<ObjectDisposedException>(() => frame.SuggestCrop(1, 1));
    }

    [Fact]
    public void SuggestCrop_ReleasesItsTable()
    {
        using var image = new Image<Rgba32>(64, 48, new Rgba32(1, 2, 3, 255));
        var before = image.Owner.Scope.LiveBytes;
        _ = image.SuggestCrop(1, 1, new CropSuggestionOptions { Energy = CropEnergy.Saliency }, Ct);
        Assert.Equal(before, image.Owner.Scope.LiveBytes);
        using var limited = new Image<Rgba32>(64, 48, new Rgba32(1, 2, 3, 255), new ImageConfiguration { Limits = new ImageResourceLimits { MaxLiveAllocationBytes = 64 * 48 * 6 } });
        Assert.Throws<ImageResourceLimitException>(() => limited.SuggestCrop(1, 1, cancellationToken: Ct));
    }

    private sealed class Snapshot
    {
        private Size _size;
        private ImageFrame<Rgba32>[] _frames = [];
        private PixelStorage[] _storages = [];
        private Rgba32[][] _pixels = [];
        private long _liveBytes;

        public static Snapshot Capture(Image<Rgba32> image)
        {
            ImageFrame<Rgba32>[] frames = [.. (IEnumerable<ImageFrame<Rgba32>>)image.Frames, image.PosterFrame!];
            return new Snapshot
            {
                _size = image.Size,
                _frames = frames,
                _storages = [.. frames.Select(frame => frame.Storage)],
                _pixels = [.. frames.Select(CopyPixels)],
                _liveBytes = image.Owner.Scope.LiveBytes,
            };
        }

        public void AssertUnchanged(Image<Rgba32> image)
        {
            ImageFrame<Rgba32>[] frames = [.. (IEnumerable<ImageFrame<Rgba32>>)image.Frames, image.PosterFrame!];
            Assert.Equal(_size, image.Size);
            Assert.HasCount(_frames.Length, frames);
            for (var i = 0; i < frames.Length; i++)
            {
                Assert.Same(_frames[i], frames[i]);
                Assert.Same(_storages[i], frames[i].Storage);
                Assert.Equal(_pixels[i], CopyPixels(frames[i]));
            }

            Assert.Equal(_liveBytes, image.Owner.Scope.LiveBytes);
            Assert.Equal(0, image.Owner.Scope.GetDiagnostics().ReservedBytes);
            Assert.Equal(0, image.Owner.ActiveLeaseCount);
        }

        private static Rgba32[] CopyPixels(ImageFrame<Rgba32> frame)
        {
            var pixels = new Rgba32[frame.Width * frame.Height];
            frame.CopyPixelDataTo(pixels);
            return pixels;
        }
    }
}
