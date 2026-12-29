using System.Buffers.Binary;
using System.Numerics;
using Meziantou.Framework.Imaging.Drawing;
using Meziantou.Framework.Imaging.Internals;
using Meziantou.Framework.Imaging.Metadata;

namespace Meziantou.Framework.Imaging.Tests;

/// <summary>
/// Resize. Every expected size and sample below is a literal derived
/// by hand from the contract of section 5.4 (the derivation is in the comments: pixel centers, kernel values, normalized
/// weights, premultiplied sums, rounding). Nothing is computed by the code under test; the conformance tests add an
/// independent high-precision reference (TestHarness/Resampling) over the golden corpus.
/// </summary>
public sealed class ResizeTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // -----------------------------------------------------------------------------------------------------------------
    // Output size: checked rational arithmetic, nearest rounding with ties up, at least one pixel
    // -----------------------------------------------------------------------------------------------------------------

    public static TheoryData<int, int, int, int, ResizeMode, bool, int, int> SizeCases => new()
    {
        // Contain: s = min(tw / sw, th / sh); the other side is round(side * s), ties up, at least 1
        { 400, 300, 200, 200, ResizeMode.Contain, true, 200, 150 },
        { 300, 400, 200, 200, ResizeMode.Contain, true, 150, 200 },
        { 7, 5, 3, 3, ResizeMode.Contain, true, 3, 2 },           // s = 3/7, 5 * 3/7 = 2.14 -> 2
        { 5, 7, 4, 4, ResizeMode.Contain, true, 3, 4 },           // s = 4/7, 5 * 4/7 = 2.86 -> 3
        { 4, 3, 2, 2, ResizeMode.Contain, true, 2, 2 },           // s = 1/2, 3 * 1/2 = 1.5 -> 2 (tie up)
        { 4, 3, 6, 6, ResizeMode.Contain, true, 6, 5 },           // s = 3/2, 3 * 3/2 = 4.5 -> 5 (tie up)
        { 1000, 1, 10, 10, ResizeMode.Contain, true, 10, 1 },     // 1 * 1/100 = 0.01 -> at least 1
        { 1, 1000, 10, 10, ResizeMode.Contain, true, 1, 10 },
        { 3, 1, 2, 2, ResizeMode.Contain, true, 2, 1 },           // s = 2/3, 1 * 2/3 = 0.67 -> 1
        { 1, 1, 5, 3, ResizeMode.Contain, true, 3, 3 },           // s = 3
        { 65535, 2, 3, 3, ResizeMode.Contain, true, 3, 1 },
        { 4, 3, 6, 6, ResizeMode.Contain, false, 4, 3 },          // s = min(3/2, 1) = 1: unchanged
        { 4, 3, 2, 10, ResizeMode.Contain, false, 2, 2 },         // s = 1/2 (no enlargement needed)
        { 1, 1, 5, 3, ResizeMode.Contain, false, 1, 1 },
        { 7, 5, 7, 9, ResizeMode.Contain, false, 7, 5 },          // s = min(1, 9/5) = 1

        // Stretch: exactly the target
        { 7, 5, 3, 11, ResizeMode.Stretch, true, 3, 11 },
        { 1, 1, 1, 9, ResizeMode.Stretch, true, 1, 9 },
        { 9, 1, 1, 1, ResizeMode.Stretch, true, 1, 1 },
        { 7, 5, 3, 5, ResizeMode.Stretch, false, 3, 5 },
        { 7, 5, 7, 5, ResizeMode.Stretch, false, 7, 5 },

        // Cover: exactly the target, s = max(tw / sw, th / sh)
        { 400, 300, 200, 200, ResizeMode.Cover, true, 200, 200 },
        { 1, 1, 3, 2, ResizeMode.Cover, true, 3, 2 },
        { 1000, 1, 2, 2, ResizeMode.Cover, true, 2, 2 },
        { 400, 300, 300, 300, ResizeMode.Cover, false, 300, 300 }, // s = max(3/4, 1) = 1: a pure crop
        { 400, 300, 301, 300, ResizeMode.Cover, false, 301, 300 }, // s = max(301/400, 1) = 1
        { 5, 3, 1, 1, ResizeMode.Cover, false, 1, 1 },
    };

    [Theory]
    [MemberData(nameof(SizeCases))]
    public void OutputSizeFollowsTheModeRules(int sourceWidth, int sourceHeight, int targetWidth, int targetHeight, ResizeMode mode, bool allowUpscaling, int expectedWidth, int expectedHeight)
    {
        var options = new ResizeOptions(targetWidth, targetHeight) { Mode = mode, AllowUpscaling = allowUpscaling };
        Assert.Equal(new Size(expectedWidth, expectedHeight), ResizeGeometry.Compute(new Size(sourceWidth, sourceHeight), options).OutputSize);

        if ((long)sourceWidth * sourceHeight <= 4096)
        {
            using var image = new Image<Gray8>(sourceWidth, sourceHeight, new Gray8(7));
            image.Resize(options, Ct);
            Assert.Equal(new Size(expectedWidth, expectedHeight), image.Size);
            Assert.Equal(new Gray8(7), image.Frames[0][expectedWidth - 1, expectedHeight - 1]); // a constant image stays constant
        }
    }

    [Theory]
    [InlineData(7, 5, 8, 5, ResizeMode.Stretch)]
    [InlineData(7, 5, 3, 6, ResizeMode.Stretch)]
    [InlineData(1, 1, 1, 2, ResizeMode.Stretch)]
    [InlineData(400, 300, 300, 301, ResizeMode.Cover)]   // s = max(3/4, 301/300) > 1
    [InlineData(1, 1, 2, 1, ResizeMode.Cover)]
    [InlineData(3, 5, 4, 4, ResizeMode.Cover)]           // s = max(4/3, 4/5) > 1
    public void StretchAndCoverRejectEnlargementWhenUpscalingIsDisabled(int sourceWidth, int sourceHeight, int targetWidth, int targetHeight, ResizeMode mode)
    {
        using var image = new Image<Rgba32>(sourceWidth, sourceHeight, new Rgba32(1, 2, 3, 4));
        var storage = image.Frames[0].Storage;
        var options = new ResizeOptions(targetWidth, targetHeight) { Mode = mode, AllowUpscaling = false };
        Assert.Throws<ArgumentException>("options", () => image.Resize(options, Ct));
        Assert.Equal(new Size(sourceWidth, sourceHeight), image.Size);
        Assert.Same(storage, image.Frames[0].Storage);
    }

    [Fact]
    public void ResizingToTheSameSizeLeavesTheImageUnchanged()
    {
        // No resampling at all: even the hidden color of a transparent pixel is kept
        using var image = new Image<Rgba32>(3, 2, new Rgba32(10, 20, 30, 0));
        var storage = image.Frames[0].Storage;
        foreach (var mode in new[] { ResizeMode.Contain, ResizeMode.Stretch, ResizeMode.Cover })
        {
            image.Resize(new ResizeOptions(3, 2) { Mode = mode, Filter = ResamplingFilter.Lanczos3 }, Ct);
        }

        image.Resize(new ResizeOptions(30, 2) { AllowUpscaling = false }, Ct); // Contain: s = min(10, 1, 1) = 1
        Assert.Same(storage, image.Frames[0].Storage);
        Assert.Equal(new Rgba32(10, 20, 30, 0), image.Frames[0][2, 1]);
    }

    [Fact]
    public void SizeArithmeticDoesNotOverflow()
    {
        // 2 * length * numerator exceeds 64 bits: 128-bit intermediates
        Assert.Equal(new Size(int.MaxValue, 1), ResizeGeometry.Compute(new Size(int.MaxValue - 1, 1), new ResizeOptions(int.MaxValue, int.MaxValue)).OutputSize);
        Assert.Equal(new Size(1, int.MaxValue - 1), ResizeGeometry.Compute(new Size(1, int.MaxValue), new ResizeOptions(int.MaxValue, int.MaxValue - 1)).OutputSize);
        var geometry = ResizeGeometry.Compute(new Size(int.MaxValue, int.MaxValue - 1), new ResizeOptions(int.MaxValue - 2, 3) { Mode = ResizeMode.Cover, Anchor = ResizeAnchor.BottomRight });
        Assert.Equal(new Size(int.MaxValue - 2, 3), geometry.OutputSize);
        Assert.Equal(int.MaxValue - 2, geometry.Y.GetNearestIndex(2));
        Assert.Equal(int.MaxValue - 1, geometry.X.GetNearestIndex(int.MaxValue - 3));
    }

    [Fact]
    public void ResizeRespectsCanvasLimits()
    {
        var configuration = new ImageConfiguration { Limits = new ImageResourceLimits { MaxWidth = 8, MaxHeight = 8 } };
        using var image = new Image<Rgba32>(4, 4, configuration);
        var exception = Assert.Throws<ImageResourceLimitException>(() => image.Resize(new ResizeOptions(9, 4) { Mode = ResizeMode.Stretch }, Ct));
        Assert.Equal(ImageResourceLimitKind.Width, exception.Kind);
        Assert.Equal(new Size(4, 4), image.Size);
    }

    // -----------------------------------------------------------------------------------------------------------------
    // Cover anchors: at scale 1 the window is an exact crop for every kernel (all weights are 0 or 1)
    // -----------------------------------------------------------------------------------------------------------------

    public static TheoryData<ResizeAnchor, int, int> Anchors => new()
    {
        // anchor, first kept column of a 5-wide source (overflow 2), first kept row of a 5-high source
        { ResizeAnchor.TopLeft, 0, 0 },
        { ResizeAnchor.Top, 1, 0 },
        { ResizeAnchor.TopRight, 2, 0 },
        { ResizeAnchor.Left, 0, 1 },
        { ResizeAnchor.Center, 1, 1 },
        { ResizeAnchor.Right, 2, 1 },
        { ResizeAnchor.BottomLeft, 0, 2 },
        { ResizeAnchor.Bottom, 1, 2 },
        { ResizeAnchor.BottomRight, 2, 2 },
    };

    [Theory]
    [MemberData(nameof(Anchors))]
    public void CoverCropsTheOverflowAtTheAnchor(ResizeAnchor anchor, int firstColumn, int firstRow)
    {
        foreach (var filter in InterpolatingFilters)
        {
            // 5x3 -> 3x3: s = max(3/5, 3/3) = 1, the horizontal overflow is 2 columns
            using (var wide = BuildIds(5, 3))
            {
                wide.Resize(new ResizeOptions(3, 3) { Mode = ResizeMode.Cover, Anchor = anchor, Filter = filter }, Ct);
                AssertIds(wide.Frames[0], 3, 3, (x, y) => Id(x + firstColumn, y));
            }

            // 3x5 -> 3x3: the vertical overflow is 2 rows
            using var tall = BuildIds(3, 5);
            tall.Resize(new ResizeOptions(3, 3) { Mode = ResizeMode.Cover, Anchor = anchor, Filter = filter }, Ct);
            AssertIds(tall.Frames[0], 3, 3, (x, y) => Id(x, y + firstRow));
        }
    }

    // The filters whose kernel is 1 at 0 and 0 at the other integers: at scale 1, they keep the pixels of an axis
    private static ResamplingFilter[] InterpolatingFilters =>
        [.. Enum.GetValues<ResamplingFilter>().Except([ResamplingFilter.MitchellNetravali, ResamplingFilter.Robidoux, ResamplingFilter.RobidouxSharp, ResamplingFilter.Spline])];

    public static TheoryData<ResamplingFilter, ResizeAnchor, int[]> HalfPixelCases => new()
    {
        // Source 4x1 [10, 20, 40, 80] -> Cover 3x1 (s = 1). Left: c = d; Right: c = d + 1; Center: c = d + 0.5 (overflow 1/2 pixel)
        { ResamplingFilter.NearestNeighbor, ResizeAnchor.Left, [10, 20, 40] },
        { ResamplingFilter.NearestNeighbor, ResizeAnchor.Right, [20, 40, 80] },
        { ResamplingFilter.NearestNeighbor, ResizeAnchor.Center, [20, 40, 80] },  // u = d + 1 is a pixel boundary: the higher pixel
        { ResamplingFilter.Bicubic, ResizeAnchor.Left, [10, 20, 40] },
        { ResamplingFilter.Lanczos3, ResizeAnchor.Right, [20, 40, 80] },

        // Bilinear: (v[d] + v[d + 1]) / 2
        { ResamplingFilter.Bilinear, ResizeAnchor.Center, [15, 30, 60] },

        // Catmull-Rom at distances 1.5, 0.5, 0.5, 1.5: K = -0.0625, 0.5625 -> weights (-1, 9, 9, -1) / 16, edges clamped
        // d0: (-10 + 90 + 180 - 40) / 16 = 13.75 -> 14; d1: (-10 + 180 + 360 - 80) / 16 = 28.125 -> 28; d2: (-20 + 360 + 720 - 80) / 16 = 61.25 -> 61
        { ResamplingFilter.Bicubic, ResizeAnchor.Center, [14, 28, 61] },

        // Lanczos3 at distances 2.5, 1.5, 0.5 (x2): K = 0.24/pi^2, -4/(3 pi^2), 6/pi^2 -> normalized weights (9, -50, 225, 225, -50, 9) / 368
        // d0: (90 - 500 + 2250 + 4500 - 2000 + 720) / 368 = 13.75 -> 14; d1: 9810 / 368 = 26.66 -> 27; d2: 22810 / 368 = 61.98 -> 62
        { ResamplingFilter.Lanczos3, ResizeAnchor.Center, [14, 27, 62] },
    };

    [Theory]
    [MemberData(nameof(HalfPixelCases))]
    public void CoverWithAHalfPixelOverflowSamplesBetweenPixels(ResamplingFilter filter, ResizeAnchor anchor, int[] expected)
    {
        using var image = BuildGray8([10, 20, 40, 80]);
        image.Resize(new ResizeOptions(3, 1) { Mode = ResizeMode.Cover, Anchor = anchor, Filter = filter }, Ct);
        AssertGray8(image, expected);
    }

    // -----------------------------------------------------------------------------------------------------------------
    // Kernels, pixel centers, edge clamping, support widening, rounding
    // -----------------------------------------------------------------------------------------------------------------

    [Fact]
    public void KernelValuesMatchTheirDefinitions()
    {
        // Closed forms: Lanczos3(1/2) = 6/pi^2, (3/2) = -4/(3 pi^2), (5/2) = 0.24/pi^2; Catmull-Rom(1/4) = 111/128, (3/4) = 29/128, (5/4) = -9/128, (7/4) = -3/128
        Assert.Equal(0.6079271018540267, ResamplingKernels.Lanczos3(0.5), 14);
        Assert.Equal(-0.13509491152311703, ResamplingKernels.Lanczos3(-1.5), 14);
        Assert.Equal(0.024317084074161065, ResamplingKernels.Lanczos3(2.5), 14);
        Assert.Equal(1, ResamplingKernels.Lanczos3(0));
        foreach (var x in new[] { 1.0, 2.0, -1.0, 3.0, 3.5, -7.0 })
        {
            Assert.Equal(0, ResamplingKernels.Lanczos3(x));
            Assert.Equal(0, ResamplingKernels.CatmullRom(x));
            Assert.Equal(0, ResamplingKernels.Triangle(x));
        }

        Assert.Equal(111.0 / 128, ResamplingKernels.CatmullRom(0.25));
        Assert.Equal(29.0 / 128, ResamplingKernels.CatmullRom(-0.75));
        Assert.Equal(-9.0 / 128, ResamplingKernels.CatmullRom(1.25));
        Assert.Equal(-3.0 / 128, ResamplingKernels.CatmullRom(1.75));
        Assert.Equal(0.5625, ResamplingKernels.CatmullRom(0.5));
        Assert.Equal(-0.0625, ResamplingKernels.CatmullRom(1.5));
        Assert.Equal(0.75, ResamplingKernels.Triangle(-0.25));
    }

    [Fact]
    public void AdditionalKernelValuesMatchTheirDefinitions()
    {
        // Box: 1 on (-1/2, 1/2], the boundary belongs to the higher pixel
        Assert.Equal(1, ResamplingKernels.Box(0));
        Assert.Equal(1, ResamplingKernels.Box(0.5));
        Assert.Equal(1, ResamplingKernels.Box(-0.49));
        Assert.Equal(0, ResamplingKernels.Box(-0.5));
        Assert.Equal(0, ResamplingKernels.Box(0.51));

        // Hermite (B = C = 0): 2|x|^3 - 3|x|^2 + 1 -> (1/4) = 27/32, (1/2) = 1/2, (3/4) = 5/32, 0 from 1
        Assert.Equal(27.0 / 32, ResamplingKernels.Evaluate(ResamplingFilter.Hermite, 0.25));
        Assert.Equal(0.5, ResamplingKernels.Evaluate(ResamplingFilter.Hermite, -0.5));
        Assert.Equal(5.0 / 32, ResamplingKernels.Evaluate(ResamplingFilter.Hermite, 0.75));

        // Mitchell-Netravali (B = C = 1/3): 8/9 at 0, 1/18 at 1, (1/2) = 77/144, (3/2) = -5/144, (1/4) = 901/1152, (5/4) = -27/1152
        Assert.Equal(8.0 / 9, ResamplingKernels.Evaluate(ResamplingFilter.MitchellNetravali, 0), 14);
        Assert.Equal(1.0 / 18, ResamplingKernels.Evaluate(ResamplingFilter.MitchellNetravali, 1), 14);
        Assert.Equal(1.0 / 18, ResamplingKernels.Evaluate(ResamplingFilter.MitchellNetravali, -1), 14);
        Assert.Equal(77.0 / 144, ResamplingKernels.Evaluate(ResamplingFilter.MitchellNetravali, 0.5), 14);
        Assert.Equal(-5.0 / 144, ResamplingKernels.Evaluate(ResamplingFilter.MitchellNetravali, 1.5), 14);
        Assert.Equal(901.0 / 1152, ResamplingKernels.Evaluate(ResamplingFilter.MitchellNetravali, 0.25), 14);
        Assert.Equal(-27.0 / 1152, ResamplingKernels.Evaluate(ResamplingFilter.MitchellNetravali, -1.25), 14);

        // Robidoux: B = 12 / (19 + 9 sqrt(2)) = 0.3782157550939987, C = (1 - B) / 2; 1 - B/3 at 0, B/6 at 1
        Assert.Equal(0.8739280816353338, ResamplingKernels.Evaluate(ResamplingFilter.Robidoux, 0), 14);
        Assert.Equal(0.06303595918233311, ResamplingKernels.Evaluate(ResamplingFilter.Robidoux, 1), 14);

        // Sharp Robidoux: B = 6 / (13 + 7 sqrt(2)) = 0.2620145123990142
        Assert.Equal(0.9126618292003286, ResamplingKernels.Evaluate(ResamplingFilter.RobidouxSharp, 0), 14);
        Assert.Equal(0.043669085399835696, ResamplingKernels.Evaluate(ResamplingFilter.RobidouxSharp, -1), 14);

        // Cubic B-spline (B = 1, C = 0): 2/3 at 0, 1/6 at 1, (1/2) = 23/48, (2 - |x|)^3 / 6 from 1: (3/2) = 1/48
        Assert.Equal(2.0 / 3, ResamplingKernels.Evaluate(ResamplingFilter.Spline, 0), 14);
        Assert.Equal(1.0 / 6, ResamplingKernels.Evaluate(ResamplingFilter.Spline, 1), 14);
        Assert.Equal(23.0 / 48, ResamplingKernels.Evaluate(ResamplingFilter.Spline, 0.5), 14);
        Assert.Equal(1.0 / 48, ResamplingKernels.Evaluate(ResamplingFilter.Spline, 1.5), 14);

        // The cubic with B = 0, C = 1/2 is Catmull-Rom
        foreach (var x in new[] { 0.1, 0.5, 0.9, 1.3, 1.75 })
        {
            Assert.Equal(ResamplingKernels.CatmullRom(x), ResamplingKernels.Cubic(x, 0, 0.5), 14);
        }

        // Lanczos: n sin(pi x) sin(pi x / n) / (pi x)^2 -> Lanczos2(1/2) = 4 sqrt(2) / pi^2, (3/2) = -sqrt(2) / (2.25 pi^2);
        // Lanczos5(1/2) = 5 (sqrt(5) - 1) / pi^2 (sin(pi / 10) = (sqrt(5) - 1) / 4); Lanczos8(1/2) = 32 sin(pi / 16) / pi^2
        Assert.Equal(0.5731591682507563, ResamplingKernels.Evaluate(ResamplingFilter.Lanczos2, 0.5), 14);
        Assert.Equal(-0.06368435202786181, ResamplingKernels.Evaluate(ResamplingFilter.Lanczos2, -1.5), 14);
        Assert.Equal(0.6261993527133463, ResamplingKernels.Evaluate(ResamplingFilter.Lanczos5, 0.5), 14);
        Assert.Equal(0.6325370350028462, ResamplingKernels.Evaluate(ResamplingFilter.Lanczos8, -0.5), 14);

        // Every kernel is zero at and beyond its radius; the interpolating ones are 1 at 0 and 0 at the other integers
        foreach (var filter in Enum.GetValues<ResamplingFilter>().Where(filter => filter is not ResamplingFilter.NearestNeighbor))
        {
            var radius = ResamplingKernels.GetRadius(filter);
            Assert.Equal(0, ResamplingKernels.Evaluate(filter, radius + 0.01));
            Assert.Equal(0, ResamplingKernels.Evaluate(filter, -radius));
            Assert.Equal(0, ResamplingKernels.Evaluate(filter, radius * 3));
            if (InterpolatingFilters.Contains(filter))
            {
                Assert.Equal(1, ResamplingKernels.Evaluate(filter, 0));
                for (var x = 1; x <= 9; x++)
                {
                    Assert.Equal(0, ResamplingKernels.Evaluate(filter, x));
                    Assert.Equal(0, ResamplingKernels.Evaluate(filter, -x));
                }
            }
        }
    }

    [Fact]
    public void NonInterpolatingFiltersSmoothAnAxisThatKeepsItsSize()
    {
        // 3x1 -> 3x2: the horizontal axis keeps its size; Mitchell weighs the pixels at distance 0 and 1 by 8/9 and 1/18,
        // pixel -1 clamps to pixel 0: [0, 90, 0] -> [90 / 18, 90 * 8/9, 90 / 18] = [5, 80, 5] on both rows
        using var image = BuildGray8([0, 90, 0]);
        image.Resize(new ResizeOptions(3, 2) { Mode = ResizeMode.Stretch, Filter = ResamplingFilter.MitchellNetravali }, Ct);
        for (var y = 0; y < 2; y++)
        {
            Assert.Equal([5, 80, 5], Enumerable.Range(0, 3).Select(x => (int)image.Frames[0][x, y].Value));
        }

        // An interpolating cubic keeps the pixels; a resize that keeps both sizes keeps the image whatever the filter
        using var hermite = BuildGray8([0, 90, 0]);
        hermite.Resize(new ResizeOptions(3, 2) { Mode = ResizeMode.Stretch, Filter = ResamplingFilter.Hermite }, Ct);
        Assert.Equal([0, 90, 0], Enumerable.Range(0, 3).Select(x => (int)hermite.Frames[0][x, 1].Value));

        using var unchanged = BuildGray8([0, 90, 0]);
        unchanged.Resize(new ResizeOptions(3, 1) { Mode = ResizeMode.Stretch, Filter = ResamplingFilter.Spline }, Ct);
        AssertGray8(unchanged, [0, 90, 0]);
    }

    public static TheoryData<ResamplingFilter, int[], int[]> UpsamplingCases => new()
    {
        // 2 -> 4 pixels: centers c = (2d + 1) / 4 - 1/2 = -0.25, 0.25, 0.75, 1.25; indices outside the source are clamped
        // Nearest: floor(c + 1/2) = 0, 0, 1, 1
        { ResamplingFilter.NearestNeighbor, [0, 100], [0, 0, 100, 100] },

        // Bilinear: weights (0.25, 0.75) and (0.75, 0.25): 0, 25, 75, 100
        { ResamplingFilter.Bilinear, [0, 100], [0, 25, 75, 100] },

        // Exact ties round upward: 0.25 * 2 = 0.5 -> 1, 0.75 * 2 = 1.5 -> 2
        { ResamplingFilter.Bilinear, [0, 2], [0, 1, 2, 2] },

        // Catmull-Rom, d1 (c = 0.25): weights -9, 111, 29, -3 (/128) on pixels -1, 0, 1, 2 -> 255 * (29 - 3) / 128 = 51.80 -> 52;
        // d2 = 255 * (111 - 9) / 128 = 203.20 -> 203; d0 = 255 * -9 / 128 < 0 -> 0; d3 = 255 * 137 / 128 > 255 -> 255 (clamped overshoot)
        { ResamplingFilter.Bicubic, [0, 255], [0, 52, 203, 255] },

        // Box: the pixel containing the center, like nearest; 2 -> 5: u = 0.2, 0.6, 1.0, 1.4, 1.8, the boundary u = 1 selects
        // the higher pixel
        { ResamplingFilter.Box, [0, 100], [0, 0, 100, 100, 100] },
    };

    [Theory]
    [MemberData(nameof(UpsamplingCases))]
    public void UpsamplingUsesPixelCentersAndClampedEdges(ResamplingFilter filter, int[] source, int[] expected)
    {
        using var image = BuildGray8(source);
        image.Resize(new ResizeOptions(expected.Length, 1) { Mode = ResizeMode.Stretch, Filter = filter }, Ct);
        AssertGray8(image, expected);

        // The same along the vertical axis
        using var column = new Image<Gray8>(1, source.Length);
        for (var y = 0; y < source.Length; y++)
        {
            column.Frames[0][0, y] = new Gray8((byte)source[y]);
        }

        column.Resize(new ResizeOptions(1, expected.Length) { Mode = ResizeMode.Stretch, Filter = filter }, Ct);
        for (var y = 0; y < expected.Length; y++)
        {
            Assert.Equal(expected[y], column.Frames[0][0, y].Value);
        }
    }

    public static TheoryData<ResamplingFilter, int[], int[]> DownsamplingCases => new()
    {
        // 4 -> 2 pixels: c = 0.5 and 2.5, filter scale f = 2 (support doubled), weights K((i - c) / 2) normalized
        // Nearest: floor(u) with u = 1 and 3 (boundaries pick the higher pixel)
        { ResamplingFilter.NearestNeighbor, [0, 80, 160, 240], [80, 240] },

        // Bilinear: raw K = 0.25, 0.75, 0.75, 0.25 on pixels -1..2, sum 2 -> 0.125, 0.375, 0.375, 0.125; pixel -1 clamps to 0:
        // d0 = 0.5 * 0 + 0.375 * 80 + 0.125 * 160 = 50; d1 = 0.125 * 80 + 0.375 * 160 + 0.5 * 240 = 190
        { ResamplingFilter.Bilinear, [0, 80, 160, 240], [50, 190] },

        // Catmull-Rom: raw K on pixels -3..4 = (-3, -9, 29, 111, 111, 29, -9, -3) / 128, sum 2; clamped weights of pixels 0..3:
        // 0.5, 0.43359375, 0.11328125, -0.046875 -> d0 = 34.6875 + 18.125 - 11.25 = 41.5625 -> 42; d1 = 240 - 41.5625 -> 198
        { ResamplingFilter.Bicubic, [0, 80, 160, 240], [42, 198] },

        // 3 -> 1: c = 1, f = 3, support 3; bilinear raw K((i - 1) / 3) on -1..3 = 1/3, 2/3, 1, 2/3, 1/3 (sum 3); pixel 0 gets
        // 1/9 + 2/9, pixel 1 3/9, pixel 2 3/9 -> (3 * 30 + 3 * 60 + 3 * 120) / 9 = 70
        { ResamplingFilter.Bilinear, [30, 60, 120], [70] },

        // Box, 4 -> 2: the footprints [0, 2) and [2, 4) hold the centers 0.5, 1.5 and 2.5, 3.5 -> 40, 200
        { ResamplingFilter.Box, [0, 80, 160, 240], [40, 200] },

        // Box, 3 -> 2: footprints (0, 1.5] and (1.5, 3]; the center 1.5 on the boundary belongs to the first -> 45, 120
        { ResamplingFilter.Box, [30, 60, 120], [45, 120] },

        // Box, 7 -> 6 (non-dyadic footprints of 7/6): d2 = (7/3, 7/2] holds the centers 2.5 and the boundary 3.5 -> 25;
        // d3 = (7/2, 14/3] holds 4.5 only
        { ResamplingFilter.Box, [0, 10, 20, 30, 40, 50, 60], [0, 10, 25, 40, 50, 60] },

        // Mitchell-Netravali, 4 -> 2: raw K((i - 0.5) / 2) on pixels -3..4 = (-17, -27, 295, 901, 901, 295, -27, -17) / 1152,
        // sum 2; clamped weights of pixels 0..3: (1152, 901, 295, -44) / 2304 -> d0 = (80 * 901 + 160 * 295 - 240 * 44) / 2304
        // = 47.19 -> 47; d1 = 240 - 47.19 -> 193
        { ResamplingFilter.MitchellNetravali, [0, 80, 160, 240], [47, 193] },
    };

    [Theory]
    [MemberData(nameof(DownsamplingCases))]
    public void DownsamplingWidensTheSupportAndNormalizesWeights(ResamplingFilter filter, int[] source, int[] expected)
    {
        using var image = BuildGray8(source);
        image.Resize(new ResizeOptions(expected.Length, 1) { Mode = ResizeMode.Stretch, Filter = filter }, Ct);
        AssertGray8(image, expected);
    }

    [Fact]
    public void TwoDimensionalFilteringIsSeparable()
    {
        // 2x2 -> 4x4 bilinear: each output is the product of the 1-D weights; with source [[0, 0], [0, 160]]:
        // out(x, y) = 160 * wx(x) * wy(y) with w = 0, 0.25, 0.75, 1 -> out(1, 2) = 160 * 0.25 * 0.75 = 30, out(2, 2) = 90, out(3, 1) = 40
        using var image = new Image<Gray8>(2, 2);
        image.Frames[0][1, 1] = new Gray8(160);
        image.Resize(new ResizeOptions(4, 4) { Filter = ResamplingFilter.Bilinear }, Ct);
        int[][] expected = [[0, 0, 0, 0], [0, 10, 30, 40], [0, 30, 90, 120], [0, 40, 120, 160]];
        for (var y = 0; y < 4; y++)
        {
            for (var x = 0; x < 4; x++)
            {
                Assert.Equal(expected[y][x], image.Frames[0][x, y].Value);
            }
        }
    }

    // -----------------------------------------------------------------------------------------------------------------
    // Alpha: premultiplied filtering, transparent black, no fringes
    // -----------------------------------------------------------------------------------------------------------------

    [Fact]
    public void TransparentPixelsDoNotBleedTheirHiddenColor()
    {
        // Opaque red next to transparent green, bilinear 2 -> 4 (weights 1 | 0.75, 0.25 | 0.25, 0.75 | 0, 1):
        // A = 255, 191.25 -> 191, 63.75 -> 64, 0; premultiplied green is 0, so G stays 0 (straight filtering would give 64 and 191)
        Rgba32[] expected = [new(255, 0, 0, 255), new(255, 0, 0, 191), new(255, 0, 0, 64), new(0, 0, 0, 0)];
        using (var image = new Image<Rgba32>(2, 1))
        {
            image.Frames[0][0, 0] = new Rgba32(255, 0, 0, 255);
            image.Frames[0][1, 0] = new Rgba32(0, 255, 0, 0);
            image.Resize(new ResizeOptions(4, 1) { Mode = ResizeMode.Stretch, Filter = ResamplingFilter.Bilinear }, Ct);
            Assert.Equal(expected, CopyRow(image.Frames[0], 0));
        }

        using (var image = new Image<Bgra32>(2, 1))
        {
            image.Frames[0][0, 0] = new Bgra32(255, 0, 0, 255);
            image.Frames[0][1, 0] = new Bgra32(0, 255, 0, 0);
            image.Resize(new ResizeOptions(4, 1) { Mode = ResizeMode.Stretch, Filter = ResamplingFilter.Bilinear }, Ct);
            Assert.Equal([new Bgra32(255, 0, 0, 255), new Bgra32(255, 0, 0, 191), new Bgra32(255, 0, 0, 64), new Bgra32(0, 0, 0, 0)], CopyRow(image.Frames[0], 0));
        }

        // 16-bit: A = 49151.25 -> 49151, 16383.75 -> 16384
        using (var image = new Image<Rgba64>(2, 1))
        {
            image.Frames[0][0, 0] = new Rgba64(65535, 0, 0, 65535);
            image.Frames[0][1, 0] = new Rgba64(0, 65535, 0, 0);
            image.Resize(new ResizeOptions(4, 1) { Mode = ResizeMode.Stretch, Filter = ResamplingFilter.Bilinear }, Ct);
            Assert.Equal([new Rgba64(65535, 0, 0, 65535), new Rgba64(65535, 0, 0, 49151), new Rgba64(65535, 0, 0, 16384), new Rgba64(0, 0, 0, 0)], CopyRow(image.Frames[0], 0));
        }
    }

    [Fact]
    public void ColorsAreWeightedByAlpha()
    {
        // (200, 0, 0, 100) next to (0, 100, 0, 200), bilinear 2 -> 4:
        // d1 (0.75, 0.25): A = 75 + 50 = 125, R = 0.75 * 200 * 100 / 125 = 120, G = 0.25 * 100 * 200 / 125 = 40
        // d2 (0.25, 0.75): A = 25 + 150 = 175, R = 5000 / 175 = 28.57 -> 29, G = 15000 / 175 = 85.71 -> 86
        using var image = new Image<Rgba32>(2, 1);
        image.Frames[0][0, 0] = new Rgba32(200, 0, 0, 100);
        image.Frames[0][1, 0] = new Rgba32(0, 100, 0, 200);
        image.Resize(new ResizeOptions(4, 1) { Mode = ResizeMode.Stretch, Filter = ResamplingFilter.Bilinear }, Ct);
        Assert.Equal([new Rgba32(200, 0, 0, 100), new Rgba32(120, 40, 0, 125), new Rgba32(29, 86, 0, 175), new Rgba32(0, 100, 0, 200)], CopyRow(image.Frames[0], 0));
    }

    [Fact]
    public void HiddenColorsNeverAffectTheResult()
    {
        foreach (var filter in Enum.GetValues<ResamplingFilter>())
        {
            using var a = new Image<Rgba32>(5, 4, new Rgba32(0, 0, 0, 0));
            using var b = new Image<Rgba32>(5, 4, new Rgba32(255, 128, 7, 0));
            foreach (var image in new[] { a, b })
            {
                image.Frames[0][2, 1] = new Rgba32(40, 80, 120, 255);
                image.Frames[0][3, 2] = new Rgba32(200, 10, 60, 30);
                image.Resize(new ResizeOptions(3, 7) { Mode = ResizeMode.Stretch, Filter = filter }, Ct);
            }

            var pixelsA = CopyAll(a.Frames[0]);
            Assert.Equal(pixelsA, CopyAll(b.Frames[0]));
            Assert.All(pixelsA, pixel => Assert.True(pixel.A != 0 || pixel == default, "Zero-alpha pixels are transparent black"));
        }
    }

    [Fact]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    public void OpaqueFramesAreFilteredAsTheirColorsAndKeepTheMaximumAlpha()
    {
        // Premultiplying by a constant alpha, then dividing by the filtered alpha, only adds roundings: when every pixel read
        // is opaque, each color is filtered like a gray image of that color, bit for bit, and alpha stays the maximum
        var random = new Random(5);
        var pixels8 = new Rgba32[29 * 19];
        var pixels16 = new Rgba64[29 * 19];
        for (var i = 0; i < pixels8.Length; i++)
        {
            pixels8[i] = new Rgba32((byte)random.Next(256), (byte)random.Next(256), (byte)random.Next(256), 255);
            pixels16[i] = new Rgba64((ushort)random.Next(65536), (ushort)random.Next(65536), (ushort)random.Next(65536), 65535);
        }

        foreach (var filter in new[] { ResamplingFilter.Bilinear, ResamplingFilter.Bicubic, ResamplingFilter.Lanczos3 })
        {
            foreach (var (width, height) in new[] { (11, 7), (64, 45) })
            {
                var options = new ResizeOptions(width, height) { Mode = ResizeMode.Stretch, Filter = filter, AllowUpscaling = true };
                using var rgba32 = Image.ImportPixelData<Rgba32>(pixels8, 29, 19);
                using var rgba64 = Image.ImportPixelData<Rgba64>(pixels16, 29, 19);
                rgba32.Resize(options, Ct);
                rgba64.Resize(options, Ct);
                var result8 = CopyAll(rgba32.Frames[0]);
                var result16 = CopyAll(rgba64.Frames[0]);
                Assert.All(result8, pixel => Assert.Equal(255, pixel.A));
                Assert.All(result16, pixel => Assert.Equal(65535, pixel.A));
                for (var c = 0; c < 3; c++)
                {
                    using var gray8 = Image.ImportPixelData<Gray8>([.. pixels8.Select(pixel => new Gray8(Channel(pixel.R, pixel.G, pixel.B, c)))], 29, 19);
                    using var gray16 = Image.ImportPixelData<Gray16>([.. pixels16.Select(pixel => new Gray16(Channel(pixel.R, pixel.G, pixel.B, c)))], 29, 19);
                    gray8.Resize(options, Ct);
                    gray16.Resize(options, Ct);
                    Assert.Equal(CopyAll(gray8.Frames[0]).Select(pixel => (int)pixel.Value), result8.Select(pixel => (int)Channel(pixel.R, pixel.G, pixel.B, c)));
                    Assert.Equal(CopyAll(gray16.Frames[0]).Select(pixel => (int)pixel.Value), result16.Select(pixel => (int)Channel(pixel.R, pixel.G, pixel.B, c)));
                }
            }
        }

        // One transparent pixel read: the frame is filtered premultiplied, alpha drops around it and its hidden color does
        // not bleed
        var lanczos = new ResizeOptions(11, 7) { Mode = ResizeMode.Stretch, Filter = ResamplingFilter.Lanczos3 };
        pixels8[(9 * 29) + 14] = new Rgba32(255, 0, 255, 0);
        using var red = Image.ImportPixelData<Rgba32>(pixels8, 29, 19);
        pixels8[(9 * 29) + 14] = new Rgba32(0, 255, 0, 0);
        using var green = Image.ImportPixelData<Rgba32>(pixels8, 29, 19);
        red.Resize(lanczos, Ct);
        green.Resize(lanczos, Ct);
        Assert.Equal(CopyAll(red.Frames[0]), CopyAll(green.Frames[0]));
        Assert.Contains(CopyAll(red.Frames[0]), pixel => pixel.A < 255);

        static T Channel<T>(T r, T g, T b, int c) => c switch { 0 => r, 1 => g, _ => b };
    }

    [Fact]
    public void FixedPointWeightsAddUpToOneAndGiveTheResidueToTheLargestRemainders()
    {
        // Three weights of a third: 5461.33 each rounds to 5461, the residue of 1 goes to the first of the equal remainders
        Span<short> thirds = stackalloc short[3];
        Assert.True(FixedPointWeights.Quantize([1 / 3d, 1 / 3d, 1 / 3d], thirds, new FixedPointWeights.QuantizationUnit[thirds.Length]));
        Assert.Equal([5462, 5461, 5461], thirds.ToArray());

        // Catmull-Rom at a quarter pixel: -0.0703125, 0.8671875, 0.2265625, -0.0234375 are multiples of 2^-14: exact
        Span<short> exact = stackalloc short[4];
        Assert.True(FixedPointWeights.Quantize([-0.0703125, 0.8671875, 0.2265625, -0.0234375], exact, new FixedPointWeights.QuantizationUnit[exact.Length]));
        Assert.Equal([-1152, 14208, 3712, -384], exact.ToArray());

        // 0.6 and 0.4 scale to 9830.4 and 6553.6, which round to 9830 and 6554: no residue. 0.30001 x 3 + 0.09997 round
        // to 4915 x 3 + 1638 = 16383: the residue goes to the one that lost the most (0.09997 * 2^14 = 1637.9)
        Span<short> pair = stackalloc short[2];
        Assert.True(FixedPointWeights.Quantize([0.6, 0.4], pair, new FixedPointWeights.QuantizationUnit[pair.Length]));
        Assert.Equal([9830, 6554], pair.ToArray());
        Span<short> four = stackalloc short[4];
        Assert.True(FixedPointWeights.Quantize([0.30001, 0.30001, 0.30001, 0.09997], four, new FixedPointWeights.QuantizationUnit[four.Length]));
        Assert.Equal(FixedPointWeights.One, four.ToArray().Sum(weight => weight));
    }

    [Fact]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    public void ALargeResidueOfTheFixedPointWeightsIsGivenAsOneUnitAtATime()
    {
        // Windows of equal or random weights whose rounding leaves a residue of many units: they are given to the same
        // weights as one unit at a time, the one that lost the most first (ties: the lowest index)
        var random = new Random(20261216);
        foreach (var length in new[] { 3, 20, 1000, 4000 })
        {
            for (var iteration = 0; iteration < 8; iteration++)
            {
                var weights = new double[length];
                for (var i = 0; i < length; i++)
                {
                    weights[i] = iteration switch
                    {
                        0 => 1.0 / length,
                        1 => 1.5 / length,
                        2 => 0.5 / length,
                        _ => random.NextDouble() * 2 / length,
                    };
                }

                var expected = new short[length];
                var actual = new short[length];
                Assert.True(Reference(weights, expected));
                Assert.True(FixedPointWeights.Quantize(weights, actual, new FixedPointWeights.QuantizationUnit[actual.Length]));
                Assert.Equal(expected, actual);
            }
        }

        // 32,768 weights of half a unit each round up: the residue is 16,384 units
        var half = Enumerable.Repeat(0.5 / FixedPointWeights.One, 32768).ToArray();
        var quantized = new short[half.Length];
        Assert.True(FixedPointWeights.Quantize(half, quantized, new FixedPointWeights.QuantizationUnit[quantized.Length]));
        Assert.Equal(FixedPointWeights.One, quantized.Sum(weight => weight));
        Assert.Equal(16384, quantized.Count(weight => weight == 0));

        static bool Reference(double[] weights, short[] destination)
        {
            var sum = 0L;
            for (var i = 0; i < weights.Length; i++)
            {
                var rounded = Math.Floor((weights[i] * FixedPointWeights.One) + 0.5);
                if (rounded is > short.MaxValue or < short.MinValue + 1)
                    return false;

                destination[i] = (short)rounded;
                sum += (long)rounded;
            }

            for (var residue = FixedPointWeights.One - sum; residue != 0; residue -= Math.Sign(residue))
            {
                var best = -1;
                var bestRemainder = 0d;
                for (var i = 0; i < weights.Length; i++)
                {
                    var remainder = (weights[i] * FixedPointWeights.One) - destination[i];
                    if (best < 0 || (residue > 0 ? remainder > bestRemainder : remainder < bestRemainder))
                    {
                        best = i;
                        bestRemainder = remainder;
                    }
                }

                var adjusted = destination[best] + Math.Sign(residue);
                if (adjusted is > short.MaxValue or < short.MinValue + 1)
                    return false;

                destination[best] = (short)adjusted;
            }

            return true;
        }
    }

    [Fact]
    public void EightBitResizesStayWithinOneUnitOfTheDoublePrecisionPath()
    {
        // Patterns that drive the sums of the integer path to the ends of its range: stripes of 0 and 255 whose period
        // matches the negative lobes, a lone bright pixel, a step; with every filter, downscales and upscales. The integer
        // path cannot overflow (the headroom is checked for the weights of each plan) and stays within one unit of the
        // double-precision path; opaque alpha stays at its maximum
        foreach (var filter in new[] { ResamplingFilter.Bilinear, ResamplingFilter.Bicubic, ResamplingFilter.Lanczos3 })
        {
            foreach (var pattern in new Func<int, int, byte>[] { (x, y) => (byte)((((x / 2) + (y / 2)) % 2) == 0 ? 255 : 0), (x, y) => (byte)(x == 17 && y == 9 ? 255 : 0), (x, _) => (byte)(x < 20 ? 0 : 255), (x, y) => (byte)((x + y) % 3 == 0 ? 255 : 0) })
            {
                foreach (var (width, height) in new[] { (13, 11), (12, 7), (80, 47), (23, 19) })
                {
                    var pixels = new Rgba32[40 * 21];
                    for (var i = 0; i < pixels.Length; i++)
                    {
                        var value = pattern(i % 40, i / 40);
                        pixels[i] = new Rgba32(value, (byte)(255 - value), value, 255);
                    }

                    var options = new ResizeOptions(width, height) { Mode = ResizeMode.Stretch, Filter = filter, AllowUpscaling = true };
                    using var integer = Image.ImportPixelData<Rgba32>(pixels, 40, 21);
                    using var reference = Image.ImportPixelData<Rgba32>(pixels, 40, 21);
                    integer.Resize(options, Ct);
                    Resampler.TestDisableFixedPoint = true;
                    try
                    {
                        reference.Resize(options, Ct);
                    }
                    finally
                    {
                        Resampler.TestDisableFixedPoint = false;
                    }

                    var actual = CopyAll(integer.Frames[0]);
                    var expected = CopyAll(reference.Frames[0]);
                    for (var i = 0; i < actual.Length; i++)
                    {
                        Assert.InRange(actual[i].R - expected[i].R, -1, 1);
                        Assert.InRange(actual[i].G - expected[i].G, -1, 1);
                        Assert.InRange(actual[i].B - expected[i].B, -1, 1);
                        Assert.Equal(255, actual[i].A);
                    }
                }
            }
        }
    }

    [Theory]
    [InlineData(100)]
    [InlineData(600)]
    [InlineData(4000)]
    [InlineData(30000)]
    public void LargeReductionsOfEightBitPixelsAreAtMostOneUnitFromTheDoublePath(int length)
    {
        // Half black and half white, in both orders, and a band anywhere, to one and to three pixels along each axis
        foreach (var filter in new[] { ResamplingFilter.Box, ResamplingFilter.Bilinear, ResamplingFilter.Bicubic, ResamplingFilter.Lanczos3 })
        {
            foreach (var isVertical in new[] { false, true })
            {
                foreach (var (start, end) in new[] { (0, length / 2), (length / 2, length), (length / 10, length / 3), (length - (length / 5), length) })
                {
                    foreach (var target in new[] { 1, 3 })
                    {
                        using var integer = isVertical ? new Image<Gray8>(1, length) : new Image<Gray8>(length, 1);
                        for (var i = start; i < end; i++)
                        {
                            integer.Frames[0][isVertical ? 0 : i, isVertical ? i : 0] = new Gray8(255);
                        }

                        using var reference = integer.Clone();
                        var options = new ResizeOptions(isVertical ? 1 : target, isVertical ? target : 1) { Mode = ResizeMode.Stretch, Filter = filter };
                        integer.Resize(options, Ct);
                        Resampler.TestDisableFixedPoint = true;
                        try
                        {
                            reference.Resize(options, Ct);
                        }
                        finally
                        {
                            Resampler.TestDisableFixedPoint = false;
                        }

                        var actual = CopyAll(integer.Frames[0]);
                        var expected = CopyAll(reference.Frames[0]);
                        for (var i = 0; i < actual.Length; i++)
                        {
                            Assert.InRange(actual[i].Value - expected[i].Value, -1, 1);
                        }

                        if (filter is ResamplingFilter.Box && target is 1 && end - start == length / 2)
                        {
                            Assert.InRange(actual[0].Value, 127, 128);
                        }
                    }
                }
            }
        }
    }

    [Fact]
    public void OnlyReductionsWhoseErrorStaysBelowOneUnitTakeTheIntegerPath()
    {
        // The usual thumbnails keep the integer path, a photo reduced to a few pixels does not
        Assert.True(IsInteger(new Size(4000, 3000), new Size(400, 300)));
        Assert.True(IsInteger(new Size(4000, 3000), new Size(200, 150)));
        Assert.False(IsInteger(new Size(4000, 3000), new Size(1, 1)));
        Assert.False(IsInteger(new Size(30000, 100), new Size(3, 10)));

        static bool IsInteger(Size source, Size target)
        {
            var options = new ResizeOptions(target.Width, target.Height) { Mode = ResizeMode.Stretch };
            using var plan = new ResizePlan(ResizeGeometry.Compute(source, options), options.Filter, ResizeWorkingSpace.Encoded, PixelFormat.Rgb24);
            using var image = new Image<Rgb24>(1, 1);
            plan.Prepare(image.Owner.Scope);
            return plan.XFixed is not null;
        }
    }

    [Fact]
    public void OnlyOpaqueEightBitPixelsFilteredAsStoredTakeTheIntegerPath()
    {
        // Translucent pixels, linear light and 16-bit samples keep the double-precision path, bit for bit
        var pixels = new Rgba32[19 * 13];
        for (var i = 0; i < pixels.Length; i++)
        {
            pixels[i] = new Rgba32((byte)(i * 37), (byte)(i * 11), (byte)(i * 5), (byte)(i == 100 ? 254 : 255));
        }

        foreach (var workingSpace in new[] { ResizeWorkingSpace.Encoded, ResizeWorkingSpace.LinearSrgb })
        {
            var options = new ResizeOptions(7, 29) { Mode = ResizeMode.Stretch, Filter = ResamplingFilter.Lanczos3, WorkingSpace = workingSpace };
            Assert.Equal(Resize(pixels, options, disable: true), Resize(pixels, options, disable: false));
        }

        // An opaque frame of 8-bit samples can take it, a 16-bit one cannot
        var opaque = new ResizeOptions(7, 29) { Mode = ResizeMode.Stretch, Filter = ResamplingFilter.Lanczos3 };
        using (var plan = new ResizePlan(ResizeGeometry.Compute(new Size(19, 13), opaque), ResamplingFilter.Lanczos3, ResizeWorkingSpace.Encoded, PixelFormat.Rgba32))
        using (var image = new Image<Rgba32>(4, 4))
        {
            plan.Prepare(image.Owner.Scope);
            Assert.NotNull(plan.XFixed);
        }

        using (var plan = new ResizePlan(ResizeGeometry.Compute(new Size(19, 13), opaque), ResamplingFilter.Lanczos3, ResizeWorkingSpace.Encoded, PixelFormat.Rgba64))
        using (var image = new Image<Rgba64>(4, 4))
        {
            plan.Prepare(image.Owner.Scope);
            Assert.Null(plan.XFixed);
        }

        using (var plan = new ResizePlan(ResizeGeometry.Compute(new Size(19, 13), opaque), ResamplingFilter.Lanczos3, ResizeWorkingSpace.Encoded, PixelFormat.Rgb24))
        using (var image = new Image<Rgb24>(4, 4))
        {
            plan.Prepare(image.Owner.Scope);
            Assert.NotNull(plan.XFixed);
            Assert.Equal(6, plan.FixedPrecision);
        }

        static Rgba32[] Resize(Rgba32[] source, ResizeOptions options, bool disable)
        {
            using var image = Image.ImportPixelData<Rgba32>(source, 19, 13);
            Resampler.TestDisableFixedPoint = disable;
            try
            {
                image.Resize(options, Ct);
            }
            finally
            {
                Resampler.TestDisableFixedPoint = false;
            }

            return CopyAll(image.Frames[0]);
        }
    }

    [Fact]
    public void OnlyThePixelsReadDecideWhetherAFrameIsFilteredAsOpaque()
    {
        // A 10x4 source covered to 4x4 keeps columns 3 to 6 at scale 1: bilinear reads one source column per output column,
        // Lanczos3 two more on each side
        using var image = new Image<Rgba32>(10, 4, new Rgba32(10, 20, 30, 255));
        var storage = image.Frames[0].Storage;
        using var bilinear = Plan(ResamplingFilter.Bilinear);
        using var lanczos = Plan(ResamplingFilter.Lanczos3);
        using var nearest = Plan(ResamplingFilter.NearestNeighbor);
        Assert.Equal(WorkingAlpha.Opaque, Resampler.GetWorkingAlpha<Rgba32>(storage, bilinear));
        Assert.Equal(WorkingAlpha.Opaque, Resampler.GetWorkingAlpha<Rgba32>(storage, lanczos));

        image.Frames[0][1, 2] = new Rgba32(10, 20, 30, 254);
        Assert.Equal(WorkingAlpha.Opaque, Resampler.GetWorkingAlpha<Rgba32>(storage, bilinear));
        Assert.Equal(WorkingAlpha.Premultiplied, Resampler.GetWorkingAlpha<Rgba32>(storage, lanczos));

        image.Frames[0][1, 2] = new Rgba32(10, 20, 30, 255);
        image.Frames[0][6, 3] = new Rgba32(10, 20, 30, 0);
        Assert.Equal(WorkingAlpha.Premultiplied, Resampler.GetWorkingAlpha<Rgba32>(storage, bilinear));

        // Nearest neighbor copies pixels: it never filters
        image.Frames[0][6, 3] = new Rgba32(10, 20, 30, 255);
        Assert.Equal(WorkingAlpha.Premultiplied, Resampler.GetWorkingAlpha<Rgba32>(storage, nearest));

        ResizePlan Plan(ResamplingFilter filter)
        {
            var options = new ResizeOptions(4, 4) { Mode = ResizeMode.Cover, Filter = filter };
            var plan = new ResizePlan(ResizeGeometry.Compute(new Size(10, 4), options), filter, ResizeWorkingSpace.Encoded, PixelFormat.Rgba32);
            plan.Prepare(image.Owner.Scope);
            return plan;
        }
    }

    [Fact]
    public void NearestNeighborCopiesPixelsExactlyAndClearsTransparentOnes()
    {
        using var image = new Image<Rgba64>(2, 1);
        image.Frames[0][0, 0] = new Rgba64(0x1234, 0x5678, 0x9ABC, 0x0001);
        image.Frames[0][1, 0] = new Rgba64(0xFFFF, 0x0001, 0x8000, 0);
        image.Resize(new ResizeOptions(4, 1) { Mode = ResizeMode.Stretch, Filter = ResamplingFilter.NearestNeighbor }, Ct);
        Assert.Equal([new Rgba64(0x1234, 0x5678, 0x9ABC, 0x0001), new Rgba64(0x1234, 0x5678, 0x9ABC, 0x0001), default, default], CopyRow(image.Frames[0], 0));
    }

    [Fact]
    public void NearestNeighborClearsTheHiddenColorsWhenItResizesButNotWhenItTransforms()
    {
        Check(new Rgba32(10, 20, 30, 0));
        Check(new Rgba64(10, 20, 30, 0));
        Check(new RgbaFloat(0.1f, 0.2f, float.NaN, 0));

        static void Check<TPixel>(TPixel hidden)
            where TPixel : unmanaged
        {
            using var resized = new Image<TPixel>(2, 2, hidden);
            using var transformed = resized.Clone();
            resized.Resize(new ResizeOptions(4, 4) { Filter = ResamplingFilter.NearestNeighbor, AllowUpscaling = true }, Ct);
            transformed.Transform(AffineTransform.CreateScale(2, 2), new TransformOptions { Filter = ResamplingFilter.NearestNeighbor }, Ct);
            Assert.Equal(new Size(4, 4), transformed.Size);
            Assert.Equal(default, resized.Frames[0][1, 1]);
            Assert.Equal(hidden, transformed.Frames[0][1, 1]);
        }
    }

    [Fact]
    public void NearestNeighborRepeatsSourceRowsWhenUpscalingVertically()
    {
        // Output rows that select the same source row are copied from the previous output row (zero alpha already cleared)
        using var image = new Image<Rgba32>(2, 2);
        image.Frames[0][0, 0] = new Rgba32(1, 2, 3, 4);
        image.Frames[0][1, 0] = new Rgba32(5, 6, 7, 0);
        image.Frames[0][0, 1] = new Rgba32(8, 9, 10, 255);
        image.Frames[0][1, 1] = new Rgba32(11, 12, 13, 14);
        image.Resize(new ResizeOptions(3, 5) { Mode = ResizeMode.Stretch, Filter = ResamplingFilter.NearestNeighbor }, Ct);

        // Source rows 0, 0, 1, 1, 1 and columns 0, 1, 1 (a center on a boundary selects the higher index)
        Rgba32[] first = [new(1, 2, 3, 4), default, default];
        Rgba32[] second = [new(8, 9, 10, 255), new(11, 12, 13, 14), new(11, 12, 13, 14)];
        Assert.Equal(first, CopyRow(image.Frames[0], 0));
        Assert.Equal(first, CopyRow(image.Frames[0], 1));
        Assert.Equal(second, CopyRow(image.Frames[0], 2));
        Assert.Equal(second, CopyRow(image.Frames[0], 3));
        Assert.Equal(second, CopyRow(image.Frames[0], 4));
    }

    // -----------------------------------------------------------------------------------------------------------------
    // 16-bit precision (never through Rgba32)
    // -----------------------------------------------------------------------------------------------------------------

    [Fact]
    public void SixteenBitSamplesKeepTheirLowBits()
    {
        // Bilinear 2 -> 4: 0.75 a + 0.25 b and 0.25 a + 0.75 b
        using (var gray = new Image<Gray16>(2, 1))
        {
            gray.Frames[0][0, 0] = new Gray16(1000);
            gray.Frames[0][1, 0] = new Gray16(1001);
            gray.Resize(new ResizeOptions(4, 1) { Mode = ResizeMode.Stretch, Filter = ResamplingFilter.Bilinear }, Ct);
            Assert.Equal([new Gray16(1000), new Gray16(1000), new Gray16(1001), new Gray16(1001)], CopyRow(gray.Frames[0], 0)); // 1000.25, 1000.75
        }

        using (var gray = new Image<Gray16>(2, 1))
        {
            gray.Frames[0][1, 0] = new Gray16(3);
            gray.Resize(new ResizeOptions(4, 1) { Mode = ResizeMode.Stretch, Filter = ResamplingFilter.Bilinear }, Ct);
            Assert.Equal([new Gray16(0), new Gray16(1), new Gray16(2), new Gray16(3)], CopyRow(gray.Frames[0], 0)); // 0.75 -> 1, 2.25 -> 2
        }

        using var color = new Image<Rgba64>(2, 1);
        color.Frames[0][0, 0] = new Rgba64(1, 2, 3, 65535);
        color.Frames[0][1, 0] = new Rgba64(5, 6, 7, 65534);
        color.Resize(new ResizeOptions(4, 1) { Mode = ResizeMode.Stretch, Filter = ResamplingFilter.Bilinear }, Ct);

        // d1: A = 0.75 * 65535 + 0.25 * 65534 = 65534.75 -> 65535; R = (0.75 * 65535 + 0.25 * 5 * 65534) / 65534.75 = 2.0000 -> 2 ...
        Assert.Equal([new Rgba64(1, 2, 3, 65535), new Rgba64(2, 3, 4, 65535), new Rgba64(4, 5, 6, 65534), new Rgba64(5, 6, 7, 65534)], CopyRow(color.Frames[0], 0));
    }

    // -----------------------------------------------------------------------------------------------------------------
    // Working space
    // -----------------------------------------------------------------------------------------------------------------

    [Fact]
    public void LinearWorkingSpaceAveragesLightInsteadOfCodeValues()
    {
        // 2 -> 1 bilinear: weights 0.5, 0.5. Encoded: 127.5 -> 128. Linear: Encode(0.5) = 1.055 * 0.5^(1/2.4) - 0.055 = 0.735357
        // -> 255 * 0.735357 = 187.52 -> 188, and 65535 * 0.735357 = 48191.62 -> 48192
        using (var encoded = BuildGray8([0, 255]))
        {
            encoded.Resize(new ResizeOptions(1, 1) { Mode = ResizeMode.Stretch, Filter = ResamplingFilter.Bilinear }, Ct);
            AssertGray8(encoded, [128]);
        }

        using (var linear = BuildGray8([0, 255]))
        {
            linear.Resize(new ResizeOptions(1, 1) { Mode = ResizeMode.Stretch, Filter = ResamplingFilter.Bilinear, WorkingSpace = ResizeWorkingSpace.LinearSrgb }, Ct);
            AssertGray8(linear, [188]);
        }

        using (var linear16 = new Image<Gray16>(2, 1))
        {
            linear16.Frames[0][1, 0] = new Gray16(65535);
            linear16.Resize(new ResizeOptions(1, 1) { Mode = ResizeMode.Stretch, Filter = ResamplingFilter.Bilinear, WorkingSpace = ResizeWorkingSpace.LinearSrgb }, Ct);
            Assert.Equal(48192, linear16.Frames[0][0, 0].Value);
        }

        // Alpha is linear in both spaces and a transparent pixel contributes nothing: (255, 255, 255, 255) + (0, 0, 0, 0)
        // -> A = 127.5 -> 128 and the color stays white
        foreach (var space in new[] { ResizeWorkingSpace.Encoded, ResizeWorkingSpace.LinearSrgb })
        {
            using var image = new Image<Rgba32>(2, 1);
            image.Frames[0][0, 0] = new Rgba32(255, 255, 255, 255);
            image.Resize(new ResizeOptions(1, 1) { Mode = ResizeMode.Stretch, Filter = ResamplingFilter.Bilinear, WorkingSpace = space }, Ct);
            Assert.Equal(new Rgba32(255, 255, 255, 128), image.Frames[0][0, 0]);
        }
    }

    public static TheoryData<PixelFormat> FloatingPointFormats => [PixelFormat.RgbaFloat, PixelFormat.RgbaHalf];

    [Theory]
    [MemberData(nameof(FloatingPointFormats))]
    public void FloatingPointResizeKeepsHighDynamicRangeValuesAndNegativeLobes(PixelFormat format)
    {
        if (format == PixelFormat.RgbaFloat)
        {
            CheckFloatingPointResize<RgbaFloat>();
        }
        else
        {
            CheckFloatingPointResize<RgbaHalf>();
        }
    }

    [Theory]
    [MemberData(nameof(FloatingPointFormats))]
    public void FloatingPointLinearLightResizeFollowsTheLabelOfTheSamples(PixelFormat format)
    {
        if (format == PixelFormat.RgbaFloat)
        {
            CheckFloatingPointLinearLightResize<RgbaFloat>(tolerance: 1e-6);
        }
        else
        {
            CheckFloatingPointLinearLightResize<RgbaHalf>(tolerance: 1.0 / 2048);
        }
    }

    [Fact]
    public void FloatingPointResizeAgreesWithTheSixteenBitResize()
    {
        // The same pixels resized as Rgba64 and as RgbaFloat (converted exactly, v / 65535), then brought back to 16 bits:
        // both paths filter the same values in double precision, so they only differ where the 16-bit path rounds a sum
        // within a few millionths of a unit of a tie, which the single-precision result does not resolve: one unit at most
        using var translucent = BuildGradient(23, 17, layout: null);
        using var opaque = BuildGradient(23, 17, layout: null);
        opaque.Frames[0].ProcessPixelRows(static pixels =>
        {
            for (var y = 0; y < pixels.Height; y++)
            {
                foreach (ref var pixel in pixels.GetRowSpan(y))
                {
                    pixel.A = ushort.MaxValue;
                }
            }
        });

        var largest = 0;
        foreach (var source in new[] { translucent, opaque })
        {
            foreach (var filter in new[] { ResamplingFilter.NearestNeighbor, ResamplingFilter.Bilinear, ResamplingFilter.Bicubic, ResamplingFilter.Lanczos3 })
            {
                foreach (var space in new[] { ResizeWorkingSpace.Encoded, ResizeWorkingSpace.LinearSrgb })
                {
                    foreach (var size in new[] { new Size(9, 31), new Size(40, 5) })
                    {
                        var options = new ResizeOptions(size) { Mode = ResizeMode.Stretch, Filter = filter, WorkingSpace = space };
                        using var integer = source.Clone();
                        integer.Resize(options, Ct);
                        using var floating = source.CloneAs<RgbaFloat>();
                        Assert.Equal(ColorTransferFunction.Srgb, floating.Metadata.TransferFunction);
                        floating.Resize(options, Ct);
                        using var back = floating.CloneAs<Rgba64>(new PixelConversionOptions { OutOfRangeSamples = OutOfRangeSampleHandling.Clip });
                        var expected = CopyAll(integer.Frames[0]);
                        var actual = CopyAll(back.Frames[0]);
                        for (var i = 0; i < expected.Length; i++)
                        {
                            // The 16-bit path makes an alpha below half a unit transparent black, the floating-point path
                            // keeps it (and its colors) until it is rounded to 16 bits
                            var alpha = Math.Abs(expected[i].A - actual[i].A);
                            Assert.True(alpha <= 1, $"{filter} {space}: alpha {expected[i]} vs {actual[i]}");
                            if (expected[i].A is 0)
                                continue;

                            largest = Math.Max(largest, Math.Max(alpha, Math.Max(Math.Abs(expected[i].R - actual[i].R), Math.Max(Math.Abs(expected[i].G - actual[i].G), Math.Abs(expected[i].B - actual[i].B)))));
                        }
                    }
                }
            }
        }

        Assert.True(largest <= 1, $"The largest difference is {largest} units");
    }

    [Fact]
    public void TheBudgetOfAFloatingPointResizeCountsSixteenBytesPerPixel()
    {
        // The replacement of a 7x9 RgbaFloat frame holds 7 * 9 * 16 bytes: the limit is exact at the measured peak
        var options = new ResizeOptions(7, 9) { Mode = ResizeMode.Stretch, Filter = ResamplingFilter.Bicubic };
        long after, peak;
        using (var probe = new Image<RgbaFloat>(4, 3, new RgbaFloat(0.5f, 2, -1, 0.75f)))
        {
            probe.Resize(options, Ct);
            after = probe.Owner.Scope.LiveBytes;
            peak = probe.Owner.Scope.GetDiagnostics().PeakLiveBytes;
        }

        Assert.True(after >= 7 * 9 * 16, $"The replacement storage is {after} bytes");
        using (var half = new Image<RgbaHalf>(4, 3))
        {
            half.Resize(options, Ct);
            Assert.True(after > half.Owner.Scope.LiveBytes, "A RgbaFloat frame is larger than a RgbaHalf frame");
        }

        var tight = new ImageConfiguration { Limits = new ImageResourceLimits { MaxLiveAllocationBytes = peak - 1 } };
        using (var image = new Image<RgbaFloat>(4, 3, new RgbaFloat(0.5f, 2, -1, 0.75f), tight))
        {
            var storage = image.Frames[0].Storage;
            var exception = Assert.Throws<ImageResourceLimitException>(() => image.Resize(options, Ct));
            Assert.Equal(ImageResourceLimitKind.LiveAllocationBytes, exception.Kind);
            Assert.Same(storage, image.Frames[0].Storage);
            Assert.Equal(new Size(4, 3), image.Size);
        }

        var exact = new ImageConfiguration { Limits = new ImageResourceLimits { MaxLiveAllocationBytes = peak } };
        using (var image = new Image<RgbaFloat>(4, 3, new RgbaFloat(0.5f, 2, -1, 0.75f), exact))
        {
            image.Resize(options, Ct);
            Assert.Equal(new Size(7, 9), image.Size);
            Assert.Equal(after, image.Owner.Scope.LiveBytes);
            Assert.Equal(new RgbaFloat(0.5f, 2, -1, 0.75f), image.Frames[0][3, 4]);
        }
    }

    /// <summary>
    /// The linear working space decodes the samples with the transfer function that the image declares. Black and white
    /// average to half of the light, which each function encodes to another sample: <c>65535 * Encode(0.5)</c>, computed
    /// with the <c>decimal</c> module of Python from the functions of Rec. ITU-T H.273 (BT.709: 46230.72; gamma 2.2:
    /// 47823.51; gamma 2.8: 51163.78; 100:1 logarithm: 55671.00; sRGB: 48191.62; PQ: 60721.24; HLG: 57123.15).
    /// </summary>
    [Theory]
    [InlineData(1, 46231)]
    [InlineData(4, 47824)]
    [InlineData(5, 51164)]
    [InlineData(6, 46231)] // the function of BT.709
    [InlineData(9, 55671)]
    [InlineData(13, 48192)]
    [InlineData(14, 46231)]
    [InlineData(16, 60721)]
    [InlineData(18, 57123)]
    [InlineData(2, 48192)] // unspecified: sRGB, like an image without description
    [InlineData(8, 32768)] // linear: filtered as stored (32767.5, and ties round up)
    public void LinearWorkingSpaceUsesTheTransferCharacteristicsOfTheImage(byte transfer, int expected)
    {
        var options = new ResizeOptions(1, 1) { Mode = ResizeMode.Stretch, Filter = ResamplingFilter.Bilinear, WorkingSpace = ResizeWorkingSpace.LinearSrgb };
        foreach (var primaries in new byte[] { 1, 9, 12 })
        {
            // The primaries do not change how the light of a channel adds up
            using var image = new Image<Gray16>(2, 1);
            image.Frames[0][1, 0] = new Gray16(65535);
            var cicp = new CicpColorDescription(primaries, transfer, 0, fullRange: true);
            image.Metadata.Cicp = cicp;
            image.Resize(options, Ct);
            Assert.Equal(expected, image.Frames[0][0, 0].Value);
            Assert.Equal(cicp, image.Metadata.Cicp);
        }

        // The colors of an image with alpha, and the convolution, use the same function
        using (var color = new Image<Rgba64>(2, 1))
        {
            color.Frames[0][0, 0] = new Rgba64(0, 65535, 0, 65535);
            color.Frames[0][1, 0] = new Rgba64(65535, 0, 0, 65535);
            color.Metadata.Cicp = new CicpColorDescription(9, transfer, 0, fullRange: true);
            color.Resize(options, Ct);
            Assert.Equal(new Rgba64((ushort)expected, (ushort)expected, 0, 65535), color.Frames[0][0, 0]);
        }

        using (var convolved = new Image<Gray16>(2, 1))
        {
            convolved.Frames[0][1, 0] = new Gray16(65535);
            convolved.Metadata.Cicp = new CicpColorDescription(9, transfer, 0, fullRange: true);

            // Half of the pixel and half of its left neighbor, which wraps around to the white pixel
            convolved.Convolve(new ConvolutionOptions(new ConvolutionKernel(3, 1, [0.5, 0.5, 0])) { EdgeMode = ConvolutionEdgeMode.Wrap, WorkingSpace = ConvolutionWorkingSpace.LinearSrgb }, Ct);
            Assert.Equal(expected, convolved.Frames[0][0, 0].Value);
        }
    }

    [Fact]
    public void LinearWorkingSpaceOfACicpDescriptionFollowsTheOtherColorLabels()
    {
        var options = new ResizeOptions(1, 1) { Mode = ResizeMode.Stretch, Filter = ResamplingFilter.Bilinear, WorkingSpace = ResizeWorkingSpace.LinearSrgb };
        var pq = new CicpColorDescription(9, 16, 0, fullRange: true);

        // An ICC profile describes the colors in the place of the CICP description: a recognized sRGB profile is decoded
        // as sRGB, and another profile is still rejected
        using (var image = new Image<Gray16>(2, 1))
        {
            image.Frames[0][1, 0] = new Gray16(65535);
            image.Metadata.Cicp = pq;
            image.Metadata.IccProfile = IccProfiles.Gray(IccProfiles.SrgbParametricCurve());
            image.Resize(options, Ct);
            Assert.Equal(48192, image.Frames[0][0, 0].Value);
        }

        using (var image = new Image<Rgba32>(2, 1))
        {
            image.Metadata.Cicp = pq;
            image.Metadata.IccProfile = IccProfiles.Rgb(IccProfiles.DisplayP3Colorants, IccProfiles.SrgbParametricCurve());
            Assert.Throws<UnsupportedImageFeatureException>(() => image.Resize(options, Ct));
        }

        // Samples labeled as linear light are filtered as stored, whatever the description says
        using (var image = new Image<Gray16>(2, 1))
        {
            image.Frames[0][1, 0] = new Gray16(65535);
            image.Metadata.Cicp = pq;
            image.Metadata.TransferFunction = ColorTransferFunction.Linear;
            image.Resize(options, Ct);
            Assert.Equal(32768, image.Frames[0][0, 0].Value);
        }

        // Reserved transfer characteristics have no function: nothing is changed, and the encoded working space still works
        foreach (var reserved in new byte[] { 0, 3, 19, 255 })
        {
            using var image = new Image<Gray16>(2, 1);
            image.Frames[0][1, 0] = new Gray16(65535);
            image.Metadata.Cicp = new CicpColorDescription(1, reserved, 0, fullRange: true);
            var storage = image.Frames[0].Storage;
            Assert.Throws<UnsupportedImageFeatureException>(() => image.Resize(options, Ct));
            Assert.Throws<UnsupportedImageFeatureException>(() => image.Convolve(new ConvolutionOptions(new ConvolutionKernel(3, 1, [0.5, 0, 0.5])) { WorkingSpace = ConvolutionWorkingSpace.LinearSrgb }, Ct));
            Assert.Same(storage, image.Frames[0].Storage);
            image.Resize(new ResizeOptions(1, 1) { Mode = ResizeMode.Stretch, Filter = ResamplingFilter.Bilinear }, Ct);
            Assert.Equal(32768, image.Frames[0][0, 0].Value);
        }
    }

    [Fact]
    public void LinearWorkingSpaceRequiresUntaggedOrRecognizedSrgbPixels()
    {
        var linear = new ResizeOptions(1, 1) { Mode = ResizeMode.Stretch, WorkingSpace = ResizeWorkingSpace.LinearSrgb };
        var encoded = new ResizeOptions(1, 1) { Mode = ResizeMode.Stretch };
        var displayP3 = IccProfiles.Rgb(IccProfiles.DisplayP3Colorants, IccProfiles.SrgbParametricCurve());
        foreach (var profile in new[]
        {
            displayP3,
            IccProfiles.Rgb(IccProfiles.SrgbColorants, IccProfiles.GammaCurve(2.2)),
            IccProfiles.Rgb(IccProfiles.SrgbColorants, IccProfiles.IdentityCurve()),
            IccProfiles.Gray(IccProfiles.SrgbParametricCurve()), // gray profile on color pixels
            new IccProfile(MetadataBlob.FromOwnedArray(IccProfiles.Header("RGB ", tagCount: 0))),
            new IccProfile(MetadataBlob.FromOwnedArray([1, 2, 3])),
        })
        {
            using var image = new Image<Rgba32>(2, 2, new Rgba32(10, 20, 30, 255));
            image.Metadata.IccProfile = profile;
            var storage = image.Frames[0].Storage;
            Assert.Throws<UnsupportedImageFeatureException>(() => image.Resize(linear, Ct));
            Assert.Same(storage, image.Frames[0].Storage);

            // The encoded working space never interprets the profile, which is kept
            image.Resize(encoded, Ct);
            Assert.Same(profile, image.Metadata.IccProfile);
        }

        foreach (var profile in new[]
        {
            IccProfiles.Rgb(IccProfiles.SrgbColorants, IccProfiles.SrgbParametricCurve()),
            IccProfiles.Rgb(IccProfiles.SrgbColorants, IccProfiles.SrgbSampledCurve(1024)),
            IccProfiles.Rgb(IccProfiles.SrgbColorants, IccProfiles.SrgbSampledCurve(26)),
        })
        {
            using var image = new Image<Rgba64>(2, 2, new Rgba64(10, 20, 30, 65535));
            image.Metadata.IccProfile = profile;
            image.Resize(linear, Ct);
            Assert.Equal(new Rgba64(10, 20, 30, 65535), image.Frames[0][0, 0]);
            Assert.Same(profile, image.Metadata.IccProfile);
        }

        // Gray pixels: an sGray profile is recognized, an RGB one is not
        using (var gray = new Image<Gray8>(2, 2, new Gray8(9)))
        {
            gray.Metadata.IccProfile = IccProfiles.Gray(IccProfiles.SrgbParametricCurve());
            gray.Resize(linear, Ct);
            Assert.Equal(new Gray8(9), gray.Frames[0][0, 0]);
        }

        using (var gray = new Image<Gray16>(2, 2))
        {
            gray.Metadata.IccProfile = IccProfiles.Rgb(IccProfiles.SrgbColorants, IccProfiles.SrgbParametricCurve());
            Assert.Throws<UnsupportedImageFeatureException>(() => gray.Resize(linear, Ct));
        }
    }

    // -----------------------------------------------------------------------------------------------------------------
    // Whole-image transactions
    // -----------------------------------------------------------------------------------------------------------------

    [Fact]
    public void EveryFrameAndThePosterAreResizedAndKeepTheirIdentity()
    {
        using var image = BuildIds(5, 3, frameCount: 3);
        image.SetPosterFrame(image.Frames[1]);
        image.PosterFrame![0, 0] = new Rgba64(9, 9, 9, 65535);
        image.Frames[2].Metadata.Duration = new FrameDuration(1, 7);
        image.Animation = new AnimationMetadata { TotalPlays = 4 };
        var frames = ((IEnumerable<ImageFrame<Rgba64>>)image.Frames).ToArray();
        var poster = image.PosterFrame;

        // Cover 3x3 at scale 1 is an exact crop of columns 1..3 for every frame and the poster
        image.Resize(new ResizeOptions(3, 3) { Mode = ResizeMode.Cover }, Ct);

        Assert.Equal(new Size(3, 3), image.Size);
        for (var i = 0; i < frames.Length; i++)
        {
            Assert.Same(frames[i], image.Frames[i]);
            AssertIds(frames[i], 3, 3, (x, y) => Id(x + 1, y, i));
        }

        Assert.Same(poster, image.PosterFrame);
        AssertIds(poster, 3, 3, (x, y) => Id(x + 1, y, 1));
        Assert.Equal(new FrameDuration(1, 7), frames[2].Metadata.Duration);
        Assert.Equal(4, image.Animation!.TotalPlays);

        // Filtered resize: every frame is resized like a single-frame image
        image.Resize(new ResizeOptions(5, 2) { Mode = ResizeMode.Stretch, Filter = ResamplingFilter.Lanczos3 }, Ct);
        for (var i = 0; i < frames.Length; i++)
        {
            using var single = BuildIds(5, 3, frameCount: 1, frameOffset: i);
            single.Resize(new ResizeOptions(3, 3) { Mode = ResizeMode.Cover }, Ct);
            single.Resize(new ResizeOptions(5, 2) { Mode = ResizeMode.Stretch, Filter = ResamplingFilter.Lanczos3 }, Ct);
            Assert.Equal(CopyAll(single.Frames[0]), CopyAll(frames[i]));
        }
    }

    [Fact]
    public void ResizeReleasesTheOriginalStoragesAndTheScratch()
    {
        using var image = BuildIds(5, 3, frameCount: 2);
        image.SetPosterFrame(image.Frames[0]);
        var scope = image.Owner.Scope;
        image.Resize(new ResizeOptions(40, 2) { Mode = ResizeMode.Stretch, Filter = ResamplingFilter.Lanczos3 }, Ct);
        var diagnostics = scope.GetDiagnostics();
        Assert.Equal(3, image.Owner.LiveStorageCount);
        Assert.Equal(3, diagnostics.LiveAllocations);
        Assert.Equal(0, diagnostics.ReservedBytes);
        Assert.Equal(0, scope.GetLiveBytes(AllocationKind.Temporary));
    }

    [Fact]
    public void TheBudgetCoversOriginalReplacementAndScratchStorageTogether()
    {
        var options = new ResizeOptions(7, 9) { Mode = ResizeMode.Stretch, Filter = ResamplingFilter.Bicubic };

        // Measure an unconstrained run: the peak holds the originals, the replacements and the scratch at once. The tables of
        // the integer path of 8-bit samples are optional (skipped when they do not fit): the probe runs without them
        long before, after, peak;
        using (var probe = BuildWithPool(new SlabPool(), ImageConfiguration.Default))
        {
            before = probe.Owner.Scope.LiveBytes;
            Resampler.TestDisableFixedPoint = true;
            try
            {
                probe.Resize(options, Ct);
            }
            finally
            {
                Resampler.TestDisableFixedPoint = false;
            }

            after = probe.Owner.Scope.LiveBytes;
            peak = probe.Owner.Scope.GetDiagnostics().PeakLiveBytes;
        }

        Assert.True(peak > before + after, "The scratch storage is charged in addition to the original and replacement storages");

        var tight = new ImageConfiguration { Limits = new ImageResourceLimits { MaxLiveAllocationBytes = peak - 1 } };
        using (var image = BuildWithPool(new SlabPool(), tight))
        {
            var snapshot = ResizeState.Capture(image);
            var exception = Assert.Throws<ImageResourceLimitException>(() => image.Resize(options, Ct));
            Assert.Equal(ImageResourceLimitKind.LiveAllocationBytes, exception.Kind);
            snapshot.AssertUnchanged(image);
        }

        var exact = new ImageConfiguration { Limits = new ImageResourceLimits { MaxLiveAllocationBytes = peak } };
        using (var image = BuildWithPool(new SlabPool(), exact))
        {
            image.Resize(options, Ct);
            Assert.Equal(new Size(7, 9), image.Size);
            Assert.Equal(after, image.Owner.Scope.LiveBytes);
        }
    }

    [Fact]
    public void AllocationFailureAtAnyRentalBeforeCommitLeavesTheImageUnchanged()
    {
        foreach (var filter in Enum.GetValues<ResamplingFilter>())
        {
            var options = new ResizeOptions(5, 4) { Mode = ResizeMode.Stretch, Filter = filter };
            var rentals = CountRentals(options);
            Assert.True(rentals > 3, "Replacements and scratch are rented");
            for (var failing = 1; failing <= rentals; failing++)
            {
                var pool = new SlabPool();
                using var image = BuildWithPool(pool, ImageConfiguration.Default);
                var snapshot = ResizeState.Capture(image);
                var count = 0;
                var target = failing;
                pool.RentFailureInjector = _ => ++count == target ? new InjectedAllocationFailureException() : null;
                Assert.Throws<InjectedAllocationFailureException>(() => image.Resize(options, Ct));
                pool.RentFailureInjector = null;
                snapshot.AssertUnchanged(image);

                image.Resize(options, Ct); // still usable
                Assert.Equal(new Size(5, 4), image.Size);
            }
        }
    }

    [Fact]
    public void CancellationBeforeCommitLeavesTheImageUnchanged()
    {
        var options = new ResizeOptions(4, 5) { Mode = ResizeMode.Stretch, Filter = ResamplingFilter.Lanczos3 };
        var rentals = CountRentals(options);
        for (var cancelAt = 1; cancelAt <= rentals; cancelAt++)
        {
            var pool = new SlabPool();
            using var image = BuildWithPool(pool, ImageConfiguration.Default);
            var snapshot = ResizeState.Capture(image);
            using var cancellation = new CancellationTokenSource();
            var count = 0;
            var target = cancelAt;
            pool.RentFailureInjector = _ =>
            {
                if (++count == target)
                {
                    cancellation.Cancel();
                }

                return null;
            };

            Assert.ThrowsAny<OperationCanceledException>(() => image.Resize(options, cancellation.Token));
            pool.RentFailureInjector = null;
            snapshot.AssertUnchanged(image);
        }

        using (var image = BuildWithPool(new SlabPool(), ImageConfiguration.Default))
        {
            var snapshot = ResizeState.Capture(image);
            Assert.ThrowsAny<OperationCanceledException>(() => image.Resize(options, new CancellationToken(canceled: true)));
            snapshot.AssertUnchanged(image);
        }
    }

    [Fact]
    public void ActiveLeasesDisposedImagesAndNullArgumentsAreRejected()
    {
        using (var image = BuildIds(3, 2, frameCount: 2))
        {
            image.Frames[1].ProcessPixelRows(image, static (_, image) =>
                Assert.Throws<InvalidOperationException>(() => image.Resize(new ResizeOptions(1, 1), Ct)));
            Assert.Equal(new Size(3, 2), image.Size);
            Assert.Throws<ArgumentNullException>("options", () => image.Resize(null!, Ct));
        }

        Assert.Throws<ArgumentNullException>("image", () => ((Image)null!).Resize(new ResizeOptions(1, 1), Ct));
        var disposed = BuildIds(3, 2);
        disposed.Dispose();
        Assert.Throws<ObjectDisposedException>(() => disposed.Resize(new ResizeOptions(1, 1), Ct));
    }

    [Fact]
    public void ResizeReconcilesTheMetadata()
    {
        using var image = BuildIds(5, 3);
        image.Metadata.Orientation = ExifOrientation.RightTop;
        image.Metadata.ExifProfile = new ExifProfile(MetadataBlob.FromOwnedArray(new TiffBuilder(bigEndian: true)
            .Ifd0(TiffBuilder.Short(ExifTiff.OrientationTag, 6), TiffBuilder.Short(ExifTiff.ImageWidthTag, 5), TiffBuilder.Short(ExifTiff.ImageLengthTag, 3))
            .ExifIfd(TiffBuilder.Short(ExifTiff.PixelXDimensionTag, 5), TiffBuilder.Long(ExifTiff.PixelYDimensionTag, 3))
            .Thumbnail("STALE-THUMBNAIL"u8.ToArray())
            .Build()));
        var icc = IccProfiles.Rgb(IccProfiles.SrgbColorants, IccProfiles.SrgbParametricCurve());
        image.Metadata.IccProfile = icc;
        image.Metadata.Resolution = new ImageResolution(72, 72);

        image.Resize(new ResizeOptions(70000, 2) { Mode = ResizeMode.Contain }, Ct); // s = 2/3: 3.33 -> 3 x 2

        Assert.Equal(new Size(3, 2), image.Size);
        var exif = image.Metadata.ExifProfile!.Data.Span;
        Assert.Equal(((uint?)3, (uint?)2), ExifTiff.ReadPixelDimensions(exif));
        Assert.False(ExifTiff.HasThumbnail(exif));
        Assert.Equal(ExifOrientation.RightTop, ExifTiff.ReadOrientation(exif));
        Assert.Equal(ExifOrientation.RightTop, image.Metadata.Orientation);
        Assert.Same(icc, image.Metadata.IccProfile);
        Assert.Equal(new ImageResolution(72, 72), image.Metadata.Resolution); // the physical resolution is not rescaled
    }

    [Fact]
    public void FailedResizeKeepsTheMetadata()
    {
        var pool = new SlabPool();
        using var image = BuildWithPool(pool, ImageConfiguration.Default);
        var exif = image.Metadata.ExifProfile;
        pool.RentFailureInjector = _ => new InjectedAllocationFailureException();
        Assert.Throws<InjectedAllocationFailureException>(() => image.Resize(new ResizeOptions(2, 2), Ct));
        pool.RentFailureInjector = null;
        Assert.Same(exif, image.Metadata.ExifProfile);
        Assert.True(ExifTiff.HasThumbnail(exif!.Data.Span));
    }

    // -----------------------------------------------------------------------------------------------------------------
    // Implementation strategies must agree bit for bit
    // -----------------------------------------------------------------------------------------------------------------

    public static TheoryData<int, int, int, int, ResamplingFilter> StrategyCases => new()
    {
        { 9, 40, 4, 3, ResamplingFilter.Lanczos3 },  // strong vertical downsampling (scatter by default)
        { 9, 40, 4, 39, ResamplingFilter.Bicubic },
        { 3, 4, 7, 17, ResamplingFilter.Bilinear },  // upsampling (gather by default)
        { 17, 33, 5, 1, ResamplingFilter.Bicubic },
    };

    [Theory]
    [MemberData(nameof(StrategyCases))]
    public void GatherAndScatterVerticalPassesAreBitIdentical(int width, int height, int targetWidth, int targetHeight, ResamplingFilter filter)
    {
        var results = new List<Rgba64[]>();
        foreach (var strategy in new ResizeVerticalStrategy?[] { null, ResizeVerticalStrategy.Gather, ResizeVerticalStrategy.Scatter })
        {
            foreach (var layout in new PixelStorageLayoutOptions?[] { null, new() { RowAlignment = 16, TargetSlabBytes = 64 } })
            {
                using var image = BuildGradient(width, height, layout);
                ResizePlan.TestStrategyOverride = strategy;
                try
                {
                    image.Resize(new ResizeOptions(targetWidth, targetHeight) { Mode = ResizeMode.Stretch, Filter = filter }, Ct);
                }
                finally
                {
                    ResizePlan.TestStrategyOverride = null;
                }

                results.Add(CopyAll(image.Frames[0]));
            }
        }

        Assert.All(results, result => Assert.Equal(results[0], result));
    }

    [Fact]
    public void ThePlanPicksGatherUnlessItsRingIsLarge()
    {
        using var image = new Image<Rgba32>(4, 4);
        using (var down = new ResizePlan(ResizeGeometry.Compute(new Size(4, 400), new ResizeOptions(4, 4) { Mode = ResizeMode.Stretch }), ResamplingFilter.Lanczos3, ResizeWorkingSpace.Encoded, PixelFormat.Rgba32))
        {
            down.Prepare(image.Owner.Scope);
            // Each output row reads up to 2 * 3 * 100 source rows (all 400 here once clamped): a ring of 400 narrow rows is small
            Assert.Equal(ResizeVerticalStrategy.Gather, down.Strategy);
            Assert.Equal(400, down.YWeights!.MaxCount);
            Assert.Equal(400, down.RowCount);
        }

        using (var wide = new ResizePlan(ResizeGeometry.Compute(new Size(2000, 400), new ResizeOptions(2000, 4) { Mode = ResizeMode.Stretch }), ResamplingFilter.Lanczos3, ResizeWorkingSpace.Encoded, PixelFormat.Rgba32))
        {
            wide.Prepare(image.Owner.Scope);
            // 400 rows of 2000 pixels would be 25.6 MB, while the 4 output rows overlap
            Assert.Equal(ResizeVerticalStrategy.Scatter, wide.Strategy);
            Assert.Equal(4, wide.RowCount);
        }

        // The ring of gather is not picked when only the accumulators of scatter fit the allocation limit
        var geometry = ResizeGeometry.Compute(new Size(4, 400), new ResizeOptions(4, 4) { Mode = ResizeMode.Stretch });
        long scatterBytes;
        using (var scatter = new ResizePlan(geometry, ResamplingFilter.Lanczos3, ResizeWorkingSpace.Encoded, PixelFormat.Rgba32))
        {
            ResizePlan.TestStrategyOverride = ResizeVerticalStrategy.Scatter;
            try
            {
                scatter.Prepare(image.Owner.Scope);
            }
            finally
            {
                ResizePlan.TestStrategyOverride = null;
            }

            scatterBytes = scatter.ScratchBytes;
        }

        var limited = new AllocationScope(new ImageResourceLimits { MaxLiveAllocationBytes = scatterBytes });
        using (var tight = new ResizePlan(geometry, ResamplingFilter.Lanczos3, ResizeWorkingSpace.Encoded, PixelFormat.Rgba32))
        {
            tight.Prepare(limited);
            Assert.Equal(ResizeVerticalStrategy.Scatter, tight.Strategy);
            Assert.Equal(scatterBytes, tight.ScratchBytes);
        }

        Assert.Equal(0, limited.LiveBytes);

        using var up = new ResizePlan(ResizeGeometry.Compute(new Size(4, 4), new ResizeOptions(4, 400) { Mode = ResizeMode.Stretch }), ResamplingFilter.Lanczos3, ResizeWorkingSpace.Encoded, PixelFormat.Rgba32);
        up.Prepare(image.Owner.Scope);
        Assert.Equal(ResizeVerticalStrategy.Gather, up.Strategy);
        Assert.Equal(4, up.RowCount); // the whole 4-row source
        Assert.True(up.ScratchBytes > 0);
    }

    [Fact]
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    public void TheCentersAndTheBoxContributorsOfAnAxisAreExact()
    {
        // The magnitudes are on both sides of the limits of the 64-bit computation (offsets and denominators of 53 bits, steps of 28)
        var random = new Random(1);
        var centers = 0;
        for (var i = 0; i < 20_000; i++)
        {
            var axis = i % 2 == 0
                ? ResampleAxis.FullExtent(random.Next(1, 5000), random.Next(1, 5000))
                : new ResampleAxis(int.MaxValue, int.MaxValue, random.NextInt64(1L << random.Next(1, 62)), random.NextInt64(1, 1L << random.Next(1, 33)), random.NextInt64(1, 1L << random.Next(1, 62)));
            var index = random.Next(axis.OutputLength);
            BigInteger offset = (BigInteger)axis.Offset;
            var numerator = offset + (((2 * (BigInteger)index) + 1) * axis.Step);
            var quotient = BigInteger.DivRem(numerator, axis.Denominator, out var remainder);
            if (quotient <= int.MaxValue)
            {
                // A source index: the other quotients of the random axes are not, and may not be exact as doubles
                centers++;
                Assert.Equal((double)(long)quotient + ((double)(long)remainder / axis.Denominator) - 0.5, axis.GetCenter(index));
            }

            // Pixel i contributes when low < (2 i + 1) Denominator <= high
            var width = BigInteger.Max(axis.Denominator, 2 * (BigInteger)axis.Step);
            var low = (2 * numerator) - width;
            var high = (2 * numerator) + width;
            var (first, last) = axis.GetBoxContributors(index);
            Assert.True(first <= last);
            Assert.True(low < ((2 * (BigInteger)first) + 1) * axis.Denominator);
            Assert.True(low >= ((2 * (BigInteger)first) - 1) * axis.Denominator);
            Assert.True(high >= ((2 * (BigInteger)last) + 1) * axis.Denominator);
            Assert.True(high < ((2 * (BigInteger)last) + 3) * axis.Denominator);
        }

        Assert.True(centers > 12_000, $"{centers} centers were checked");
    }

    // -----------------------------------------------------------------------------------------------------------------
    // Cursor hotspots
    // -----------------------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData(4, 8, 0, 0)] // the top-left corner stays the top-left corner, whatever the scale
    [InlineData(4, 8, 3, 6)] // floor(3 * 8 / 4)
    [InlineData(4, 2, 0, 0)]
    [InlineData(4, 2, 1, 0)] // floor(1 * 2 / 4)
    [InlineData(4, 2, 2, 1)]
    [InlineData(4, 2, 3, 1)]
    [InlineData(3, 2, 1, 0)] // floor(1 * 2 / 3)
    [InlineData(3, 2, 2, 1)] // floor(2 * 2 / 3)
    [InlineData(5, 6, 3, 3)] // floor(3 * 6 / 5)
    [InlineData(5, 6, 4, 4)] // floor(4 * 6 / 5)
    [InlineData(1, 7, 0, 0)]
    [InlineData(7, 1, 6, 0)]
    public void AResizeScalesTheHotspotLikeTheCornerOfItsPixel(int source, int output, int hotspot, int expected)
    {
        using var image = BuildIds(source, source);
        image.Frames[0].Metadata.Hotspot = new Point(hotspot, hotspot);
        image.Resize(new ResizeOptions(output, output) { Mode = ResizeMode.Stretch, AllowUpscaling = true }, Ct);
        Assert.Equal(new Point(expected, expected), image.Frames[0].Metadata.Hotspot);
    }

    [Fact]
    public void TheHotspotIsScaledIndependentlyOnEachAxisAndForEachFrame()
    {
        using var image = BuildIds(4, 2, frameCount: 2);
        image.Frames[0].Metadata.Hotspot = new Point(3, 1);
        image.Resize(new ResizeOptions(8, 2) { Mode = ResizeMode.Stretch, AllowUpscaling = true }, Ct);
        Assert.Equal(new Point(6, 1), image.Frames[0].Metadata.Hotspot);
        Assert.Null(image.Frames[1].Metadata.Hotspot);

        // Contain 8x2 -> 4x1 scales both axes by one half
        image.Frames[1].Metadata.Hotspot = new Point(7, 1);
        image.Resize(new ResizeOptions(4, 4) { Mode = ResizeMode.Contain }, Ct);
        Assert.Equal(new Size(4, 1), image.Size);
        Assert.Equal(new Point(3, 0), image.Frames[0].Metadata.Hotspot);
        Assert.Equal(new Point(3, 0), image.Frames[1].Metadata.Hotspot);

        // A resize that keeps the size keeps the hotspot
        image.Resize(new ResizeOptions(4, 1) { Mode = ResizeMode.Stretch }, Ct);
        Assert.Equal(new Point(3, 0), image.Frames[0].Metadata.Hotspot);
    }

    [Theory]
    [InlineData(ResizeAnchor.Left, 0, 0)]
    [InlineData(ResizeAnchor.Left, 2, 2)]
    [InlineData(ResizeAnchor.Left, 3, null)]
    [InlineData(ResizeAnchor.Center, 0, null)]
    [InlineData(ResizeAnchor.Center, 1, 0)]
    [InlineData(ResizeAnchor.Center, 3, 2)]
    [InlineData(ResizeAnchor.Center, 4, null)]
    [InlineData(ResizeAnchor.Right, 1, null)]
    [InlineData(ResizeAnchor.Right, 2, 0)]
    [InlineData(ResizeAnchor.Right, 4, 2)]
    public void ACoverResizeMovesTheHotspotWithTheKeptRegionOrFails(ResizeAnchor anchor, int column, int? expectedColumn)
    {
        // 5x3 -> 3x3 keeps three of the five columns, at the anchor
        using var image = BuildIds(5, 3);
        image.Frames[0].Metadata.Hotspot = new Point(column, 2);
        var options = new ResizeOptions(3, 3) { Mode = ResizeMode.Cover, Anchor = anchor };
        if (expectedColumn is { } expected)
        {
            image.Resize(options, Ct);
            Assert.Equal(new Point(expected, 2), image.Frames[0].Metadata.Hotspot);
            Assert.Equal(Id(column, 2), image.Frames[0][expected, 2]); // it still designates the same pixel
            return;
        }

        var exception = Assert.Throws<UnsupportedImageFeatureException>(() => image.Resize(options, Ct));
        Assert.Equal("Cursor hotspot outside the kept region", exception.Feature);
        Assert.Equal(new Size(5, 3), image.Size);
        Assert.Equal(new Point(column, 2), image.Frames[0].Metadata.Hotspot);
        AssertIds(image.Frames[0], 5, 3, (x, y) => Id(x, y));
    }

    [Theory]
    [InlineData(0, 0)] // half of this pixel is kept: the hotspot stays on the first column
    [InlineData(1, 0)]
    [InlineData(2, 1)]
    [InlineData(3, 2)] // half of this pixel is kept too
    public void AHotspotOnAPartlyKeptPixelStaysInsideTheFrame(int column, int expectedColumn)
    {
        // 4x1 -> 3x1 centered keeps the source interval [0.5, 3.5)
        using var image = BuildIds(4, 1);
        image.Frames[0].Metadata.Hotspot = new Point(column, 0);
        image.Resize(new ResizeOptions(3, 1) { Mode = ResizeMode.Cover, Anchor = ResizeAnchor.Center }, Ct);
        Assert.Equal(new Point(expectedColumn, 0), image.Frames[0].Metadata.Hotspot);
    }

    // -----------------------------------------------------------------------------------------------------------------
    // Padding: Pad and BoxPad resize modes, AllowDownscaling, Pad and ExtendCanvas
    // -----------------------------------------------------------------------------------------------------------------

    public static TheoryData<int, int, int, int, ResizeMode, bool, bool, int, int, int, int> PaddingSizeCases => new()
    {
        // source, target, mode, allowUpscaling, allowDownscaling -> resized size and its centered offset on the canvas
        { 4, 2, 7, 7, ResizeMode.Pad, true, true, 7, 4, 0, 1 },        // s = 7/4, 2 * 7/4 = 3.5 -> 4; (7 - 4) / 2 = 1.5 -> 1
        { 4, 2, 7, 7, ResizeMode.BoxPad, true, true, 4, 2, 1, 2 },     // s = min(7/4, 1) = 1
        { 4, 2, 7, 7, ResizeMode.Pad, false, true, 4, 2, 1, 2 },       // BoxPad is Pad without upscaling
        { 4, 2, 7, 7, ResizeMode.Pad, true, false, 7, 4, 0, 1 },       // enlarging only
        { 8, 4, 6, 6, ResizeMode.Pad, true, true, 6, 3, 0, 1 },        // s = 6/8, 4 * 6/8 = 3
        { 8, 4, 6, 6, ResizeMode.BoxPad, true, true, 6, 3, 0, 1 },     // a larger image is reduced as by Pad
        { 3, 3, 5, 2, ResizeMode.Pad, true, true, 2, 2, 1, 0 },        // s = 2/3, 3 * 2/3 = 2; (5 - 2) / 2 = 1.5 -> 1
        { 4, 2, 8, 4, ResizeMode.Pad, true, true, 8, 4, 0, 0 },        // fits exactly: no padding
        { 4, 2, 4, 2, ResizeMode.BoxPad, true, true, 4, 2, 0, 0 },
        { 1, 1, 2, 3, ResizeMode.BoxPad, true, true, 1, 1, 0, 1 },

        // Contain without downscaling ("min"): enlarges to fit, never reduces, may exceed the target
        { 8, 4, 6, 6, ResizeMode.Contain, true, false, 8, 4, 0, 0 },
        { 4, 2, 6, 6, ResizeMode.Contain, true, false, 6, 3, 0, 0 },
        { 4, 2, 6, 6, ResizeMode.Contain, false, false, 4, 2, 0, 0 },
        { 4, 2, 3, 6, ResizeMode.Contain, false, false, 4, 2, 0, 0 },
    };

    [Theory]
    [MemberData(nameof(PaddingSizeCases))]
    public void PaddingModesPlaceTheContainedImageOnTheTargetCanvas(int sourceWidth, int sourceHeight, int targetWidth, int targetHeight, ResizeMode mode, bool allowUpscaling, bool allowDownscaling, int resizedWidth, int resizedHeight, int offsetX, int offsetY)
    {
        var options = new ResizeOptions(targetWidth, targetHeight) { Mode = mode, AllowUpscaling = allowUpscaling, AllowDownscaling = allowDownscaling, BackgroundColor = new Rgba64(0, 0, 0) };
        var geometry = ResizeGeometry.Compute(new Size(sourceWidth, sourceHeight), options);
        Assert.Equal(new Size(resizedWidth, resizedHeight), geometry.OutputSize);
        var padded = mode != ResizeMode.Contain && (resizedWidth != targetWidth || resizedHeight != targetHeight);
        Assert.Equal(padded ? new ResizePadding(new Size(targetWidth, targetHeight), new Point(offsetX, offsetY)) : null, geometry.Padding);

        // A constant image stays constant inside, and the padding is the background color
        using var image = new Image<Gray8>(sourceWidth, sourceHeight, new Gray8(7));
        image.Resize(options, Ct);
        var canvas = padded ? new Size(targetWidth, targetHeight) : new Size(resizedWidth, resizedHeight);
        Assert.Equal(canvas, image.Size);
        var inside = new Rectangle(offsetX, offsetY, resizedWidth, resizedHeight);
        for (var y = 0; y < canvas.Height; y++)
        {
            for (var x = 0; x < canvas.Width; x++)
            {
                Assert.Equal(inside.Contains(new Point(x, y)) ? new Gray8(7) : new Gray8(0), image.Frames[0][x, y]);
            }
        }
    }

    [Theory]
    [InlineData(4, 2, 3, 2, ResizeMode.Stretch)]
    [InlineData(4, 2, 5, 1, ResizeMode.Stretch)]
    [InlineData(4, 4, 2, 3, ResizeMode.Cover)]          // s = max(2/4, 3/4) < 1
    [InlineData(8, 4, 6, 6, ResizeMode.Pad)]            // s = 6/8 < 1
    [InlineData(8, 4, 6, 6, ResizeMode.BoxPad)]
    [InlineData(8, 4, 9, 3, ResizeMode.Pad)]
    public void ModesThatMustReachTheTargetRejectReductionWhenDownscalingIsDisabled(int sourceWidth, int sourceHeight, int targetWidth, int targetHeight, ResizeMode mode)
    {
        using var image = new Image<Rgba32>(sourceWidth, sourceHeight, new Rgba32(1, 2, 3, 4));
        var storage = image.Frames[0].Storage;
        var options = new ResizeOptions(targetWidth, targetHeight) { Mode = mode, AllowDownscaling = false };
        Assert.Throws<ArgumentException>("options", () => image.Resize(options, Ct));
        Assert.Equal(new Size(sourceWidth, sourceHeight), image.Size);
        Assert.Same(storage, image.Frames[0].Storage);
    }

    [Fact]
    public void CoverWithoutDownscalingStillCropsAnImageThatIsEnlarged()
    {
        // 4x4 -> 2x5: s = max(2/4, 5/4) = 5/4, then 5x5 is cropped to 2x5
        using var image = new Image<Gray8>(4, 4, new Gray8(9));
        image.Resize(new ResizeOptions(2, 5) { Mode = ResizeMode.Cover, AllowDownscaling = false }, Ct);
        Assert.Equal(new Size(2, 5), image.Size);
    }

    [Theory]
    [MemberData(nameof(Anchors))]
    public void BoxPadAndExtendCanvasPlaceTheUnchangedPixelsAtTheAnchor(ResizeAnchor anchor, int ignoredColumn, int ignoredRow)
    {
        _ = ignoredColumn;
        _ = ignoredRow;
        var (anchorX, anchorY) = ResizeGeometry.GetAnchorPosition(anchor);

        // 5x3 on an 8x6 canvas: 3 columns and 3 rows of padding, split 0/3, 1/2 or 3/0
        var offsetX = 3 * anchorX / 2;
        var offsetY = 3 * anchorY / 2;
        var background = new Rgba64(1, 2, 3, 4);
        Rgba64 Expected(int x, int y) => x >= offsetX && x < offsetX + 5 && y >= offsetY && y < offsetY + 3 ? Id(x - offsetX, y - offsetY) : background;

        using (var image = BuildIds(5, 3))
        {
            // No resampling at all: the filter does not matter, and the hidden low bits are kept
            image.Resize(new ResizeOptions(8, 6) { Mode = ResizeMode.BoxPad, Anchor = anchor, BackgroundColor = background, Filter = ResamplingFilter.Lanczos3 }, Ct);
            AssertIds(image.Frames[0], 8, 6, Expected);
        }

        using (var image = BuildIds(5, 3))
        {
            image.ExtendCanvas(new Size(8, 6), anchor, background, Ct);
            AssertIds(image.Frames[0], 8, 6, Expected);
        }
    }

    [Theory]
    [MemberData(nameof(Anchors))]
    public void PadResizesLikeContainAndPlacesTheResultAtTheAnchor(ResizeAnchor anchor, int ignoredColumn, int ignoredRow)
    {
        _ = ignoredColumn;
        _ = ignoredRow;
        var (anchorX, anchorY) = ResizeGeometry.GetAnchorPosition(anchor);
        foreach (var (targetWidth, targetHeight) in new[] { (8, 5), (5, 8) })
        {
            // 3x3 -> 5x5 (s = 5/3), then 3 columns or rows of padding
            var offsetX = (targetWidth - 5) * anchorX / 2;
            var offsetY = (targetHeight - 5) * anchorY / 2;
            using var contained = BuildIds(3, 3);
            contained.Resize(new ResizeOptions(targetWidth, targetHeight), Ct);
            Assert.Equal(new Size(5, 5), contained.Size);

            // The padding never blends into the image: the edges are clamped as for any resize
            using var image = BuildIds(3, 3);
            var background = new Rgba64(65535, 0, 0);
            image.Resize(new ResizeOptions(targetWidth, targetHeight) { Mode = ResizeMode.Pad, Anchor = anchor, BackgroundColor = background }, Ct);
            AssertIds(image.Frames[0], targetWidth, targetHeight, (x, y) => x >= offsetX && x < offsetX + 5 && y >= offsetY && y < offsetY + 5 ? contained.Frames[0][x - offsetX, y - offsetY] : background);
        }
    }

    [Fact]
    public void PadAddsTheBorderOfEachSide()
    {
        using var image = BuildIds(3, 2);
        image.Pad(1, 2, 3, 0, cancellationToken: Ct);
        AssertIds(image.Frames[0], 7, 4, (x, y) => x is >= 1 and < 4 && y >= 2 ? Id(x - 1, y - 2) : default);

        image.Pad(0, 0, 0, 1, new Rgba64(5, 6, 7, 8), Ct);
        Assert.Equal(new Size(7, 5), image.Size);
        Assert.Equal(new Rgba64(5, 6, 7, 8), image.Frames[0][6, 4]);
        Assert.Equal(Id(2, 1), image.Frames[0][3, 3]);
    }

    [Fact]
    public void PaddingAnAnimationPadsEveryFrameAndThePosterAndKeepsTheirIdentity()
    {
        using var image = BuildIds(3, 3, frameCount: 3);
        image.SetPosterFrame(image.Frames[1]);
        image.Frames[2].Metadata.Duration = new FrameDuration(1, 7);
        var frames = ((IEnumerable<ImageFrame<Rgba64>>)image.Frames).ToArray();
        var poster = image.PosterFrame!;
        var background = new Rgba64(9, 8, 7, 6);

        // 3x3 -> 5x5 on a 5x8 canvas, at the bottom: offset (0, 3)
        image.Resize(new ResizeOptions(5, 8) { Mode = ResizeMode.Pad, Anchor = ResizeAnchor.Bottom, BackgroundColor = background, Filter = ResamplingFilter.Lanczos3 }, Ct);
        Assert.Equal(new Size(5, 8), image.Size);
        for (var i = 0; i < frames.Length; i++)
        {
            Assert.Same(frames[i], image.Frames[i]);
            using var single = BuildIds(3, 3, frameCount: 1, frameOffset: i);
            single.Resize(new ResizeOptions(5, 5) { Filter = ResamplingFilter.Lanczos3 }, Ct);
            AssertIds(frames[i], 5, 8, (x, y) => y >= 3 ? single.Frames[0][x, y - 3] : background);
        }

        Assert.Same(poster, image.PosterFrame);
        Assert.Equal(CopyAll(frames[1]), CopyAll(poster));
        Assert.Equal(new FrameDuration(1, 7), frames[2].Metadata.Duration);

        // The canvas operations pad every frame too
        image.ExtendCanvas(new Size(6, 9), ResizeAnchor.TopLeft, background, Ct);
        image.Pad(1, 0, 0, 0, background, Ct);
        Assert.Equal(new Size(7, 9), image.Size);
        foreach (var frame in image.Frames)
        {
            Assert.Equal(new Size(7, 9), frame.Size);
            Assert.Equal(background, frame[0, 4]);
            Assert.Equal(background, frame[6, 4]);
        }

        Assert.Equal(new Size(7, 9), poster.Size);
        Assert.Equal(CopyAll(frames[1]), CopyAll(poster));
        Assert.Equal(0, image.Owner.Scope.GetLiveBytes(AllocationKind.Temporary));
        Assert.Equal(4, image.Owner.LiveStorageCount);
    }

    [Fact]
    public void PaddingOperationsAreTransactionalOnAllocationFailureAndCancellation()
    {
        Action<Image<Rgba32>, CancellationToken>[] operations =
        [
            (image, token) => image.Resize(new ResizeOptions(7, 7) { Mode = ResizeMode.Pad, Filter = ResamplingFilter.Lanczos3 }, token),
            (image, token) => image.Resize(new ResizeOptions(7, 7) { Mode = ResizeMode.Pad, Filter = ResamplingFilter.NearestNeighbor }, token),
            (image, token) => image.Resize(new ResizeOptions(7, 7) { Mode = ResizeMode.BoxPad }, token),
            (image, token) => image.Pad(1, 2, 3, 0, cancellationToken: token),
            (image, token) => image.ExtendCanvas(new Size(9, 4), ResizeAnchor.Right, cancellationToken: token),
        ];

        foreach (var operation in operations)
        {
            var rentals = CountRentals(image => operation(image, Ct));
            Assert.True(rentals >= 3, "Replacements are rented");
            for (var failing = 1; failing <= rentals; failing++)
            {
                var pool = new SlabPool();
                using var image = BuildWithPool(pool, ImageConfiguration.Default);
                var snapshot = ResizeState.Capture(image);
                var count = 0;
                var target = failing;
                pool.RentFailureInjector = _ => ++count == target ? new InjectedAllocationFailureException() : null;
                Assert.Throws<InjectedAllocationFailureException>(() => operation(image, Ct));
                pool.RentFailureInjector = null;
                snapshot.AssertUnchanged(image);
            }

            for (var cancelAt = 1; cancelAt <= rentals; cancelAt++)
            {
                var pool = new SlabPool();
                using var image = BuildWithPool(pool, ImageConfiguration.Default);
                var snapshot = ResizeState.Capture(image);
                using var cancellation = new CancellationTokenSource();
                var count = 0;
                var target = cancelAt;
                pool.RentFailureInjector = _ =>
                {
                    if (++count == target)
                    {
                        cancellation.Cancel();
                    }

                    return null;
                };

                Assert.ThrowsAny<OperationCanceledException>(() => operation(image, cancellation.Token));
                pool.RentFailureInjector = null;
                snapshot.AssertUnchanged(image);
            }

            using (var image = BuildWithPool(new SlabPool(), ImageConfiguration.Default))
            {
                var snapshot = ResizeState.Capture(image);
                Assert.ThrowsAny<OperationCanceledException>(() => operation(image, new CancellationToken(canceled: true)));
                snapshot.AssertUnchanged(image);

                operation(image, Ct); // succeeds afterward, and releases the scratch
                Assert.Equal(0, image.Owner.Scope.GetLiveBytes(AllocationKind.Temporary));
                Assert.Equal(3, image.Owner.LiveStorageCount);
            }
        }
    }

    [Fact]
    public void PaddingMovesTheHotspotWithThePixels()
    {
        using (var image = BuildIds(5, 3))
        {
            image.Frames[0].Metadata.Hotspot = new Point(4, 2);
            image.ExtendCanvas(new Size(8, 6), ResizeAnchor.BottomRight, cancellationToken: Ct);
            Assert.Equal(new Point(7, 5), image.Frames[0].Metadata.Hotspot);
            image.Pad(1, 2, 0, 0, cancellationToken: Ct);
            Assert.Equal(new Point(8, 7), image.Frames[0].Metadata.Hotspot);
        }

        // 4x3 -> 7x5 (s = 7/4) at offset (0, 1): (3, 2) -> (floor(3 * 7/4), floor(2 * 5/3)) + (0, 1)
        using (var image = new Image<Rgba32>(4, 3))
        {
            image.Frames[0].Metadata.Hotspot = new Point(3, 2);
            image.Resize(new ResizeOptions(7, 7) { Mode = ResizeMode.Pad }, Ct);
            Assert.Equal(new Point(5, 4), image.Frames[0].Metadata.Hotspot);
        }
    }

    [Fact]
    public void PaddingAFormatWithoutAlphaRequiresAnOpaqueColor()
    {
        using var image = new Image<Rgb24>(3, 2, new Rgb24(10, 20, 30));
        var storage = image.Frames[0].Storage;
        Assert.Throws<UnsupportedImageFeatureException>(() => image.Pad(1, 1, 1, 1, cancellationToken: Ct));
        Assert.Throws<UnsupportedImageFeatureException>(() => image.Pad(1, 1, 1, 1, new Rgba64(0, 0, 0, 65534), Ct));
        Assert.Throws<UnsupportedImageFeatureException>(() => image.ExtendCanvas(new Size(4, 4), cancellationToken: Ct));
        Assert.Throws<UnsupportedImageFeatureException>(() => image.Resize(new ResizeOptions(3, 3) { Mode = ResizeMode.BoxPad }, Ct));
        Assert.Throws<UnsupportedImageFeatureException>(() => image.Resize(new ResizeOptions(9, 9) { Mode = ResizeMode.Pad, BackgroundColor = new Rgba64(1, 2, 3, 4) }, Ct));
        Assert.Same(storage, image.Frames[0].Storage);
        Assert.Equal(new Size(3, 2), image.Size);

        // Without padding, the color is not needed
        image.Pad(0, 0, 0, 0, cancellationToken: Ct);
        image.ExtendCanvas(new Size(3, 2), cancellationToken: Ct);
        image.Resize(new ResizeOptions(3, 2) { Mode = ResizeMode.Pad }, Ct);
        Assert.Same(storage, image.Frames[0].Storage);
        image.Resize(new ResizeOptions(6, 4) { Mode = ResizeMode.Pad }, Ct);
        Assert.Equal(new Size(6, 4), image.Size);

        image.Pad(1, 0, 0, 0, new Rgba64(65535, 0, 0), Ct);
        Assert.Equal(new Rgb24(255, 0, 0), image.Frames[0][0, 3]);
        Assert.Equal(new Rgb24(10, 20, 30), image.Frames[0][1, 3]);

        using var gray = new Image<Gray16>(1, 1, new Gray16(5));
        gray.ExtendCanvas(new Size(2, 1), ResizeAnchor.Right, new Rgba64(1000, 1000, 1000), Ct);
        Assert.Equal(new Gray16(1000), gray.Frames[0][0, 0]);
        Assert.Equal(new Gray16(5), gray.Frames[0][1, 0]);
    }

    [Fact]
    public void PadAndExtendCanvasValidateTheirArguments()
    {
        using var image = new Image<Rgba32>(4, 3);
        var storage = image.Frames[0].Storage;
        Assert.Throws<ArgumentOutOfRangeException>("left", () => image.Pad(-1, 0, 0, 0, cancellationToken: Ct));
        Assert.Throws<ArgumentOutOfRangeException>("top", () => image.Pad(0, -1, 0, 0, cancellationToken: Ct));
        Assert.Throws<ArgumentOutOfRangeException>("right", () => image.Pad(0, 0, -1, 0, cancellationToken: Ct));
        Assert.Throws<ArgumentOutOfRangeException>("bottom", () => image.Pad(0, 0, 0, -1, cancellationToken: Ct));
        Assert.Throws<ArgumentOutOfRangeException>("size", () => image.ExtendCanvas(new Size(3, 9), cancellationToken: Ct));
        Assert.Throws<ArgumentOutOfRangeException>("size", () => image.ExtendCanvas(new Size(9, 2), cancellationToken: Ct));
        Assert.Throws<ArgumentOutOfRangeException>("anchor", () => image.ExtendCanvas(new Size(9, 9), (ResizeAnchor)9, cancellationToken: Ct));
        Assert.Throws<ArgumentNullException>("image", () => ImageProcessingExtensions.Pad(null!, 1, 1, 1, 1, cancellationToken: Ct));
        Assert.Throws<ArgumentNullException>("image", () => ImageProcessingExtensions.ExtendCanvas(null!, new Size(9, 9), cancellationToken: Ct));

        // Nothing to add: the image is unchanged
        image.Pad(0, 0, 0, 0, cancellationToken: Ct);
        image.ExtendCanvas(new Size(4, 3), ResizeAnchor.BottomRight, cancellationToken: Ct);
        Assert.Same(storage, image.Frames[0].Storage);

        image.Frames[0].ProcessPixelRows(image, static (_, image) =>
        {
            Assert.Throws<InvalidOperationException>(() => image.Pad(1, 0, 0, 0, cancellationToken: Ct));
            Assert.Throws<InvalidOperationException>(() => image.ExtendCanvas(new Size(9, 9), cancellationToken: Ct));
        });
        Assert.Equal(new Size(4, 3), image.Size);

        var disposed = new Image<Rgba32>(4, 3);
        disposed.Dispose();
        Assert.Throws<ObjectDisposedException>(() => disposed.Pad(1, 0, 0, 0, cancellationToken: Ct));
        Assert.Throws<ObjectDisposedException>(() => disposed.ExtendCanvas(new Size(9, 9), cancellationToken: Ct));
    }

    [Fact]
    public void PaddingRespectsCanvasLimits()
    {
        var configuration = new ImageConfiguration { Limits = new ImageResourceLimits { MaxWidth = 8, MaxHeight = 8 } };
        using var image = new Image<Rgba32>(4, 4, configuration);
        Assert.Equal(ImageResourceLimitKind.Width, Assert.Throws<ImageResourceLimitException>(() => image.Pad(0, 0, 5, 0, cancellationToken: Ct)).Kind);
        Assert.Equal(ImageResourceLimitKind.Width, Assert.Throws<ImageResourceLimitException>(() => image.Pad(int.MaxValue, 0, int.MaxValue, 0, cancellationToken: Ct)).Kind);
        Assert.Equal(ImageResourceLimitKind.Height, Assert.Throws<ImageResourceLimitException>(() => image.ExtendCanvas(new Size(4, 9), cancellationToken: Ct)).Kind);
        Assert.Equal(ImageResourceLimitKind.Height, Assert.Throws<ImageResourceLimitException>(() => image.Resize(new ResizeOptions(4, 9) { Mode = ResizeMode.BoxPad }, Ct)).Kind);
        Assert.Equal(new Size(4, 4), image.Size);
        image.Pad(4, 4, 0, 0, cancellationToken: Ct);
        Assert.Equal(new Size(8, 8), image.Size);
    }

    [Fact]
    public void PaddingExamples()
    {
        #region Pad_Border
        using var image = new Image<Rgb24>(4, 3, new Rgb24(10, 20, 30));

        // A 2-pixel white border on the left and on the right, 1 pixel above and below
        image.Pad(left: 2, top: 1, right: 2, bottom: 1, backgroundColor: new Rgba64(65535, 65535, 65535));
        Assert.Equal(new Size(8, 5), image.Size);
        Assert.Equal(new Rgb24(255, 255, 255), image.Frames[0][0, 0]);
        Assert.Equal(new Rgb24(10, 20, 30), image.Frames[0][2, 1]);
        #endregion

        #region ExtendCanvas_Square
        using var banner = new Image<Rgba32>(4, 2, new Rgba32(200, 0, 0, 255));

        // A square canvas with the image at the bottom; the new area is transparent
        banner.ExtendCanvas(new Size(4, 4), ResizeAnchor.Bottom);
        Assert.Equal(new Rgba32(0, 0, 0, 0), banner.Frames[0][0, 0]);
        Assert.Equal(new Rgba32(200, 0, 0, 255), banner.Frames[0][0, 2]);
        #endregion
    }

    // -----------------------------------------------------------------------------------------------------------------
    // Helpers
    // -----------------------------------------------------------------------------------------------------------------

    /// <summary>A distinct 16-bit pixel per (x, y, frame): low bits and non-trivial alpha.</summary>
    private static Rgba64 Id(int x, int y, int frame = 0)
        => new((ushort)((x * 0x1001) + (y * 0x0110) + frame + 1), (ushort)(0x8000 + (frame * 0x0303) + (y * 7) + x), (ushort)(0xFFFF - (x * 3) - (y * 5)), (ushort)(0x4000 + (x * 11) + (y * 13) + frame));

    private static Image<Rgba64> BuildIds(int width, int height, int frameCount = 1, int frameOffset = 0)
    {
        var image = new Image<Rgba64>(width, height);
        for (var i = 0; i < frameCount; i++)
        {
            var frame = i == 0 ? image.Frames[0] : image.AppendFrame();
            for (var y = 0; y < height; y++)
            {
                for (var x = 0; x < width; x++)
                {
                    frame[x, y] = Id(x, y, i + frameOffset);
                }
            }
        }

        return image;
    }

    private static Image<Rgba64> BuildGradient(int width, int height, PixelStorageLayoutOptions? layout)
    {
        var image = new Image<Rgba64>(ImageConfiguration.Default, new Size(width, height), scope: null, layout);
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                image.Frames[0][x, y] = new Rgba64((ushort)(x * 7919), (ushort)(y * 1543), (ushort)((x * y * 97) + 3), (ushort)((x + y) % 3 == 0 ? 0 : 20000 + (x * 1000) + y));
            }
        }

        return image;
    }

    private static void CheckFloatingPointResize<TPixel>()
        where TPixel : unmanaged
    {
        // Catmull-Rom 2 -> 4 (UpsamplingCases): d = (-9 v, 26 v, 102 v, 137 v) / 128 for (0, v). With v = 4 the ringing
        // gives -0.28125 and 4.28125, with v = -4 their opposites, and the constant 1000 stays 1000: nothing is clamped
        using (var image = new Image<TPixel>(2, 1, ProcessingTests.FloatPixel<TPixel>(0, 0, 1000)))
        {
            image.Frames[0][1, 0] = ProcessingTests.FloatPixel<TPixel>(4, -4, 1000);
            image.Resize(new ResizeOptions(4, 1) { Mode = ResizeMode.Stretch, Filter = ResamplingFilter.Bicubic }, Ct);
            AssertFloatRow(image, new(-0.28125f, 0.28125f, 1000, 1), new(0.8125f, -0.8125f, 1000, 1), new(3.1875f, -3.1875f, 1000, 1), new(4.28125f, -4.28125f, 1000, 1));
        }

        // Bilinear 4 -> 2 (DownsamplingCases): weights 1/8, 3/8, 3/8, 1/8 on pixels -1 to 2 and 1 to 4, edges clamped
        using (var image = new Image<TPixel>(4, 1))
        {
            for (var x = 0; x < 4; x++)
            {
                image.Frames[0][x, 0] = ProcessingTests.FloatPixel<TPixel>(80 * x, -80 * x, 0.25f);
            }

            image.Resize(new ResizeOptions(2, 1) { Mode = ResizeMode.Stretch, Filter = ResamplingFilter.Bilinear }, Ct);
            AssertFloatRow(image, new(50, -50, 0.25f, 1), new(190, -190, 0.25f, 1));
        }

        // Alpha is a coverage: Catmull-Rom on alpha (0, 1) gives -9/128 (clamped to 0: transparent black, all bits zero),
        // 26/128, 102/128 and 137/128 (clamped to 1); the colors are unpremultiplied by the unclamped alpha, so they stay
        // those of the opaque pixel, and the hidden color of the transparent one plays no part
        using (var image = new Image<TPixel>(2, 1, ProcessingTests.FloatPixel<TPixel>(5, 5, 5, 0)))
        {
            image.Frames[0][1, 0] = ProcessingTests.FloatPixel<TPixel>(2, -3, 1000, 1);
            image.Resize(new ResizeOptions(4, 1) { Mode = ResizeMode.Stretch, Filter = ResamplingFilter.Bicubic }, Ct);
            AssertFloatRow(image, new(0, 0, 0, 0), new(2, -3, 1000, 0.203125f), new(2, -3, 1000, 0.796875f), new(2, -3, 1000, 1));
            Assert.Equal((0, 0, 0, 0), ProcessingTests.Bits(image.Frames[0][0, 0]));
        }

        // A sample that is not a number spreads to the outputs whose window reads it, and only to them
        using (var image = new Image<TPixel>(4, 1, ProcessingTests.FloatPixel<TPixel>(1, 1, 1)))
        {
            image.Frames[0][0, 0] = ProcessingTests.FloatPixel<TPixel>(float.NaN, 1, 1);
            image.Resize(new ResizeOptions(2, 1) { Mode = ResizeMode.Stretch, Filter = ResamplingFilter.Bilinear }, Ct);
            Assert.True(float.IsNaN(ProcessingTests.ToRgbaFloat(image.Frames[0][0, 0]).R));
            Assert.Equal(1f, ProcessingTests.ToRgbaFloat(image.Frames[0][0, 0]).G);
            Assert.Equal(new RgbaFloat(1, 1, 1), ProcessingTests.ToRgbaFloat(image.Frames[0][1, 0]));
        }

        // The overshoot of the largest half, 65504 * 137 / 128 = 70109.75, is beyond the range of halves: it becomes an
        // infinity, as the nearest half of any such value; a float keeps it
        using (var image = new Image<TPixel>(2, 1, ProcessingTests.FloatPixel<TPixel>(0, 0, 0)))
        {
            image.Frames[0][1, 0] = ProcessingTests.FloatPixel<TPixel>(65504, 0, 0);
            image.Resize(new ResizeOptions(4, 1) { Mode = ResizeMode.Stretch, Filter = ResamplingFilter.Bicubic }, Ct);
            var last = ProcessingTests.ToRgbaFloat(image.Frames[0][3, 0]).R;
            Assert.Equal(typeof(TPixel) == typeof(RgbaHalf) ? float.PositiveInfinity : 70109.75f, last);
        }
    }

    private static void CheckFloatingPointLinearLightResize<TPixel>(double tolerance)
        where TPixel : unmanaged
    {
        var options = new ResizeOptions(1, 1) { Mode = ResizeMode.Stretch, Filter = ResamplingFilter.Bilinear, WorkingSpace = ResizeWorkingSpace.LinearSrgb };

        // Labeled as linear light (the default of a new image): filtered as stored, whatever the values
        using (var linear = new Image<TPixel>(2, 1, ProcessingTests.FloatPixel<TPixel>(0, 0, 0)))
        {
            Assert.Equal(ColorTransferFunction.Linear, linear.Metadata.TransferFunction);
            linear.Frames[0][1, 0] = ProcessingTests.FloatPixel<TPixel>(3, -1, 0.5f);
            linear.Resize(options, Ct);
            AssertFloatRow(linear, new RgbaFloat(1.5f, -0.5f, 0.25f, 1));
        }

        // Labeled sRGB: decoded and encoded again in double precision. Black and white average to half of the light,
        // Encode(0.5) = 1.055 * 0.5^(1 / 2.4) - 0.055 = 0.7353569830524495
        using (var srgb = new Image<TPixel>(2, 1, ProcessingTests.FloatPixel<TPixel>(0, 1, 0.5f)))
        {
            srgb.Metadata.TransferFunction = ColorTransferFunction.Srgb;
            srgb.Frames[0][1, 0] = ProcessingTests.FloatPixel<TPixel>(1, 1, 0.5f);
            srgb.Resize(options, Ct);
            var pixel = ProcessingTests.ToRgbaFloat(srgb.Frames[0][0, 0]);
            Assert.Equal(0.7353569830524495, pixel.R, tolerance);
            Assert.Equal(1d, pixel.G, tolerance);
            Assert.Equal(0.5, pixel.B, tolerance);
        }

        // An encoded value outside [0, 1], the domain of the function, or that is not a number has no linear-light value:
        // rejected before anything changes, wherever it is (here, in the second frame, which is also the poster)
        foreach (var value in new[] { 1.5f, -0.001f, float.NaN, float.NegativeInfinity })
        {
            using var image = new Image<TPixel>(2, 1, ProcessingTests.FloatPixel<TPixel>(0.25f, 0.5f, 0.75f));
            image.Metadata.TransferFunction = ColorTransferFunction.Srgb;
            var poster = image.AppendFrame();
            poster[1, 0] = ProcessingTests.FloatPixel<TPixel>(0.5f, 0.5f, value, 0.5f);
            image.SetPosterFrame(poster);
            var storage = image.Frames[0].Storage;
            var exception = Assert.Throws<UnsupportedImageFeatureException>(() => image.Resize(options, Ct));
            Assert.Equal("Linear-light resizing of floating-point samples outside [0, 1]", exception.Feature);
            Assert.Contains("(1, 0) of frame 1", exception.Message, StringComparison.Ordinal);
            Assert.Equal(new Size(2, 1), image.Size);
            Assert.Same(storage, image.Frames[0].Storage);

            // The encoded working space reads the values as they are
            image.Resize(new ResizeOptions(1, 1) { Mode = ResizeMode.Stretch, Filter = ResamplingFilter.Bilinear }, Ct);
            Assert.Equal(new Size(1, 1), image.Size);
        }

        // Alpha is not decoded: an image whose colors are in [0, 1] is resized whatever its alpha
        using var translucent = new Image<TPixel>(2, 1, ProcessingTests.FloatPixel<TPixel>(1, 1, 1, 2));
        translucent.Metadata.TransferFunction = ColorTransferFunction.Srgb;
        translucent.Resize(options, Ct);
        AssertFloatRow(translucent, new RgbaFloat(1, 1, 1, 1));
    }

    private static void AssertFloatRow<TPixel>(Image<TPixel> image, params RgbaFloat[] expected)
        where TPixel : unmanaged
    {
        Assert.Equal(new Size(expected.Length, 1), image.Size);
        Assert.Equal(expected, CopyRow(image.Frames[0], 0).Select(ProcessingTests.ToRgbaFloat).ToArray());
    }

    private static Image<Gray8> BuildGray8(int[] row)
    {
        var image = new Image<Gray8>(row.Length, 1);
        for (var x = 0; x < row.Length; x++)
        {
            image.Frames[0][x, 0] = new Gray8((byte)row[x]);
        }

        return image;
    }

    private static void AssertGray8(Image<Gray8> image, int[] expected)
    {
        Assert.Equal(new Size(expected.Length, 1), image.Size);
        Assert.Equal(expected, CopyRow(image.Frames[0], 0).Select(pixel => (int)pixel.Value).ToArray());
    }

    private static void AssertIds(ImageFrame<Rgba64> frame, int width, int height, Func<int, int, Rgba64> expected)
    {
        Assert.Equal(new Size(width, height), frame.Size);
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                if (frame[x, y] != expected(x, y))
                    Assert.Fail(string.Create(CultureInfo.InvariantCulture, $"Pixel ({x},{y}): expected {expected(x, y)}, got {frame[x, y]}."));
            }
        }
    }

    private static TPixel[] CopyRow<TPixel>(ImageFrame<TPixel> frame, int y)
        where TPixel : unmanaged
        => [.. Enumerable.Range(0, frame.Width).Select(x => frame[x, y])];

    private static TPixel[] CopyAll<TPixel>(ImageFrame<TPixel> frame)
        where TPixel : unmanaged
    {
        var pixels = new TPixel[frame.Width * frame.Height];
        frame.CopyPixelDataTo(pixels);
        return pixels;
    }

    /// <summary>A two-frame 4x3 Rgba32 image with a poster and EXIF, charged to a scope that uses <paramref name="pool"/>.</summary>
    private static Image<Rgba32> BuildWithPool(SlabPool pool, ImageConfiguration configuration)
    {
        var image = new Image<Rgba32>(configuration, new Size(4, 3), new AllocationScope(configuration.Limits, pool), layoutOptions: null);
        for (var i = 0; i < 2; i++)
        {
            var frame = i == 0 ? image.Frames[0] : image.AppendFrame();
            for (var y = 0; y < 3; y++)
            {
                for (var x = 0; x < 4; x++)
                {
                    frame[x, y] = new Rgba32((byte)(x * 60), (byte)(y * 100), (byte)(i * 200), (byte)(255 - (x * 40) - i));
                }
            }
        }

        image.SetPosterFrame(image.Frames[1]);
        image.Frames[0].Metadata.Duration = new FrameDuration(1, 3);
        image.Frames[0].Metadata.Hotspot = new Point(3, 2);
        image.Metadata.ExifProfile = new ExifProfile(MetadataBlob.FromOwnedArray(new TiffBuilder(bigEndian: false)
            .Ifd0(TiffBuilder.Short(ExifTiff.ImageWidthTag, 4), TiffBuilder.Short(ExifTiff.ImageLengthTag, 3))
            .Thumbnail("THUMB"u8.ToArray())
            .Build()));
        return image;
    }

    /// <summary>Counts the pool rentals of a successful resize of <see cref="BuildWithPool"/> (replacements and scratch).</summary>
    private static int CountRentals(ResizeOptions options) => CountRentals(image => image.Resize(options, Ct));

    /// <summary>Counts the pool rentals of a successful operation on <see cref="BuildWithPool"/> (replacements and scratch).</summary>
    private static int CountRentals(Action<Image<Rgba32>> operation)
    {
        var pool = new SlabPool();
        using var image = BuildWithPool(pool, ImageConfiguration.Default);
        var count = 0;
        pool.RentFailureInjector = _ =>
        {
            count++;
            return null;
        };

        operation(image);
        return count;
    }

    /// <summary>Everything a failed resize must preserve.</summary>
    private sealed class ResizeState
    {
        private Size _size;
        private ImageFrame<Rgba32>[] _frames = [];
        private PixelStorage[] _storages = [];
        private Rgba32[][] _pixels = [];
        private ImageFrame<Rgba32>? _poster;
        private PixelStorage? _posterStorage;
        private Rgba32[] _posterPixels = [];
        private ExifProfile? _exif;
        private long _liveBytes;
        private int _liveStorages;

        public static ResizeState Capture(Image<Rgba32> image)
        {
            var frames = ((IEnumerable<ImageFrame<Rgba32>>)image.Frames).ToArray();
            return new ResizeState
            {
                _size = image.Size,
                _frames = frames,
                _storages = [.. frames.Select(frame => frame.Storage)],
                _pixels = [.. frames.Select(CopyAll)],
                _poster = image.PosterFrame,
                _posterStorage = image.PosterFrame?.Storage,
                _posterPixels = image.PosterFrame is null ? [] : CopyAll(image.PosterFrame),
                _exif = image.Metadata.ExifProfile,
                _liveBytes = image.Owner.Scope.LiveBytes,
                _liveStorages = image.Owner.LiveStorageCount,
            };
        }

        public void AssertUnchanged(Image<Rgba32> image)
        {
            Assert.Equal(_size, image.Size);
            Assert.Equal(_frames.Length, image.Frames.Count);
            for (var i = 0; i < _frames.Length; i++)
            {
                Assert.Same(_frames[i], image.Frames[i]);
                Assert.Same(_storages[i], image.Frames[i].Storage);
                Assert.Equal(_pixels[i], CopyAll(image.Frames[i]));
            }

            Assert.Same(_poster, image.PosterFrame);
            Assert.Same(_posterStorage, image.PosterFrame?.Storage);
            if (_poster is not null)
            {
                Assert.Equal(_posterPixels, CopyAll(image.PosterFrame!));
            }

            Assert.Same(_exif, image.Metadata.ExifProfile);
            Assert.Equal(_liveBytes, image.Owner.Scope.LiveBytes);
            Assert.Equal(_liveStorages, image.Owner.LiveStorageCount);
            Assert.Equal(0, image.Owner.Scope.GetDiagnostics().ReservedBytes);
            Assert.Equal(0, image.Owner.Scope.GetLiveBytes(AllocationKind.Temporary));
            Assert.Equal(0, image.Owner.ActiveLeaseCount);
        }
    }

    /// <summary>Synthetic ICC profiles (header, tag table, XYZ colorants and tone curves) built from ICC.1:2010.</summary>
    internal static class IccProfiles
    {
        public static readonly double[][] SrgbColorants = [[0.4361, 0.2225, 0.0139], [0.3851, 0.7169, 0.0971], [0.1431, 0.0606, 0.7141]];

        public static readonly double[][] DisplayP3Colorants = [[0.5151, 0.2412, -0.0011], [0.2919, 0.6922, 0.0419], [0.1572, 0.0666, 0.7841]];

        /// <summary>A parametric curve of type 3 with the IEC 61966-2-1 parameters (g, a, b, c, d) = (2.4, 1/1.055, 0.055/1.055, 1/12.92, 0.04045).</summary>
        public static byte[] SrgbParametricCurve() => Parametric(3, 2.4, 1 / 1.055, 0.055 / 1.055, 1 / 12.92, 0.04045);

        public static byte[] GammaCurve(double gamma) => Parametric(0, gamma);

        public static byte[] IdentityCurve() => [.. "curv"u8, 0, 0, 0, 0, 0, 0, 0, 0];

        /// <summary>A sampled curve of the sRGB decoding function, computed here from its definition.</summary>
        public static byte[] SrgbSampledCurve(int count)
        {
            var data = new byte[12 + (2 * count)];
            "curv"u8.CopyTo(data);
            BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(8), (uint)count);
            for (var i = 0; i < count; i++)
            {
                var v = (double)i / (count - 1);
                var linear = v <= 0.04045 ? v / 12.92 : Math.Pow((v + 0.055) / 1.055, 2.4);
                BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(12 + (2 * i)), (ushort)Math.Round(linear * 65535, MidpointRounding.AwayFromZero));
            }

            return data;
        }

        public static IccProfile Rgb(double[][] colorants, byte[] curve)
            => Build("RGB ", [("rXYZ", Xyz(colorants[0])), ("gXYZ", Xyz(colorants[1])), ("bXYZ", Xyz(colorants[2])), ("rTRC", curve), ("gTRC", curve), ("bTRC", curve)]);

        public static IccProfile Gray(byte[] curve) => Build("GRAY", [("kTRC", curve)]);

        public static byte[] Header(string colorSpace, int tagCount)
        {
            var data = new byte[132 + (12 * tagCount)];
            Encoding.ASCII.GetBytes(colorSpace).CopyTo(data, 16);
            "XYZ "u8.CopyTo(data.AsSpan(20));
            "acsp"u8.CopyTo(data.AsSpan(36));
            BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(128), (uint)tagCount);
            BinaryPrimitives.WriteUInt32BigEndian(data, (uint)data.Length);
            return data;
        }

        private static IccProfile Build(string colorSpace, (string Signature, byte[] Data)[] tags)
        {
            var header = Header(colorSpace, tags.Length);
            var body = new List<byte>(header);
            for (var i = 0; i < tags.Length; i++)
            {
                while (body.Count % 4 != 0)
                {
                    body.Add(0);
                }

                var entry = header.AsSpan(132 + (12 * i), 12);
                Encoding.ASCII.GetBytes(tags[i].Signature).CopyTo(entry);
                BinaryPrimitives.WriteUInt32BigEndian(entry[4..], (uint)body.Count);
                BinaryPrimitives.WriteUInt32BigEndian(entry[8..], (uint)tags[i].Data.Length);
                body.AddRange(tags[i].Data);
            }

            var data = body.ToArray();
            header.AsSpan(128, 4 + (12 * tags.Length)).CopyTo(data.AsSpan(128));
            BinaryPrimitives.WriteUInt32BigEndian(data, (uint)data.Length);
            return new IccProfile(MetadataBlob.FromOwnedArray(data));
        }

        private static byte[] Xyz(double[] value)
        {
            var data = new byte[20];
            "XYZ "u8.CopyTo(data);
            for (var i = 0; i < 3; i++)
            {
                BinaryPrimitives.WriteInt32BigEndian(data.AsSpan(8 + (4 * i)), (int)Math.Round(value[i] * 65536, MidpointRounding.AwayFromZero));
            }

            return data;
        }

        private static byte[] Parametric(ushort function, params double[] parameters)
        {
            var data = new byte[12 + (4 * parameters.Length)];
            "para"u8.CopyTo(data);
            BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(8), function);
            for (var i = 0; i < parameters.Length; i++)
            {
                BinaryPrimitives.WriteInt32BigEndian(data.AsSpan(12 + (4 * i)), (int)Math.Round(parameters[i] * 65536, MidpointRounding.AwayFromZero));
            }

            return data;
        }
    }

    // -----------------------------------------------------------------------------------------------------------------
    // Seam carving: the expected seams are derived by hand from the forward energy (Rubinstein et al. 2008): removing pixel
    // (y, x) costs |I(y, x-1) - I(y, x+1)|, plus |I(y-1, x) - I(y, x-1)| when the seam comes from the upper left and
    // |I(y-1, x) - I(y, x+1)| from the upper right, the edge pixels repeated beyond the edges; straight wins ties, then
    // left, then right, then the leftmost end
    // -----------------------------------------------------------------------------------------------------------------

    #region SeamCarve_KeepTheSubjects
    [Fact]
    public void SeamCarve_KeepTheSubjects()
    {
        // A flat sky with two detailed subjects, 8 pixels wide each
        using var image = new Image<Rgb24>(40, 20, new Rgb24(120, 170, 230));
        for (var y = 4; y < 16; y++)
        {
            for (var x = 0; x < 8; x++)
            {
                var level = (byte)(40 + (45 * (((7 * x) + (3 * y)) % 5)));
                var color = new Rgb24(level, (byte)(level / 2), 20);
                image.Frames[0][4 + x, y] = color;
                image.Frames[0][28 + x, y] = color;
            }
        }

        // 16 seams go through the sky: the subjects keep their size, they only get closer to each other
        image.SeamCarve(24, 20);

        Assert.Equal(new Size(24, 20), image.Size);
        var subjectPixels = 0;
        for (var y = 0; y < 20; y++)
        {
            for (var x = 0; x < 24; x++)
            {
                if (image.Frames[0][x, y] != new Rgb24(120, 170, 230))
                {
                    subjectPixels++;
                }
            }
        }

        Assert.Equal(2 * 8 * 12, subjectPixels);
    }
    #endregion

    [Fact]
    public void SeamCarvingRemovesTheSeamOfLeastForwardEnergy()
    {
        // 0   0 100      line 0: removing x = 0, 1, 2 costs |0 - 0| = 0, |0 - 100| = 100, |0 - 100| = 100
        // 100 0   0      line 1, x = 0: 100 + 0 straight (200 from the upper right); x = 2: 0 + 100 straight; x = 1: 200
        // The seams of cost 100 end in columns 0 and 2: the leftmost wins, and column 0 is removed
        using var image = CreateGray([[0, 0, 100], [100, 0, 0]]);
        image.SeamCarve(2, 2, cancellationToken: Ct);
        Assert.Equal([[0, 100], [0, 0]], ReadGray(image));

        // One row: removing x = 0, 1, 2, 3 costs |10 - 30| = 20, |10 - 200| = 190, |30 - 210| = 180, |200 - 210| = 10
        using var row = CreateGray([[10, 30, 200, 210]]);
        row.SeamCarve(3, 1, cancellationToken: Ct);
        Assert.Equal([[10, 30, 200]], ReadGray(row));

        // The same column, carved vertically: the transposed rows are the lines of horizontal seams
        using var column = CreateGray([[10], [30], [200], [210]]);
        column.SeamCarve(1, 3, cancellationToken: Ct);
        Assert.Equal([[10], [30], [200]], ReadGray(column));

        // An unchanged size leaves the image as it is
        using var same = CreateGray([[1, 2], [3, 4]]);
        same.SeamCarve(2, 2, cancellationToken: Ct);
        Assert.Equal([[1, 2], [3, 4]], ReadGray(same));
    }

    [Fact]
    public void SeamCarvingDuplicatesTheSeamsItWouldRemove()
    {
        // The seam a reduction removes is column 3 (see above), at the end of the line: a pixel blended from it and its
        // left neighbor comes before it, (200 + 210) / 2 = 205
        using var row = CreateGray([[10, 30, 200, 210]]);
        row.SeamCarve(5, 1, cancellationToken: Ct);
        Assert.Equal([[10, 30, 200, 205, 210]], ReadGray(row));

        // Elsewhere, the blend of the seam pixel and its right neighbor follows it: removing x = 0, 1, 2 costs 20, 190, 170,
        // so column 0 is duplicated with (10 + 30) / 2 = 20
        using var start = CreateGray([[10, 30, 200]]);
        start.SeamCarve(4, 1, cancellationToken: Ct);
        Assert.Equal([[10, 20, 30, 200]], ReadGray(start));

        // Enlarging beyond twice the size inserts half of the current size at a time: 2 -> 3 -> 4 -> 6 -> 8
        using var wide = CreateGray([[0, 255]]);
        wide.SeamCarve(8, 2, cancellationToken: Ct);
        Assert.Equal(new Size(8, 2), wide.Size);
        Assert.Equal(0, ReadGray(wide)[0][0]);
        Assert.Equal(255, ReadGray(wide)[0][7]);

        // The blend is premultiplied by alpha: a transparent neighbor does not darken the inserted pixel
        using var translucent = new Image<Rgba32>(2, 1);
        translucent.Frames[0][0, 0] = new Rgba32(200, 100, 50, 255);
        translucent.SeamCarve(3, 1, cancellationToken: Ct);
        Assert.Equal(new Rgba32(200, 100, 50, 128), translucent.Frames[0][1, 0]);
    }

    [Fact]
    public void SeamCarvingFollowsTheProtectedAndRemovedRegions()
    {
        // A flat image with a red object: the seams of the removed region take it away first
        using var image = new Image<Rgb24>(8, 6, new Rgb24(250, 250, 250));
        var removed = new PixelMask(8, 6);
        for (var y = 0; y < 6; y++)
        {
            image.Frames[0][5, y] = new Rgb24(255, 0, 0);
            image.Frames[0][6, y] = new Rgb24(255, 0, 0);
        }

        removed.Fill(new Rectangle(5, 0, 2, 6));
        Assert.Equal(12, removed.Count);
        image.SeamCarve(6, 6, new SeamCarvingOptions { RemovedRegion = removed }, Ct);
        Assert.All(ReadPixels(image), pixel => Assert.Equal(new Rgb24(250, 250, 250), pixel));

        // Without the region, the flat columns go first and the object stays
        using var unprotected = new Image<Rgb24>(8, 6, new Rgb24(250, 250, 250));
        unprotected.Frames[0][5, 0] = new Rgb24(255, 0, 0);
        unprotected.SeamCarve(6, 6, cancellationToken: Ct);
        Assert.Contains(new Rgb24(255, 0, 0), ReadPixels(unprotected));

        // A protected region keeps its columns even where they hold no detail: 3 gray levels, the left 3 columns protected
        using var levels = CreateGray([[1, 2, 3, 4, 5, 6]]);
        var keep = new PixelMask(6, 1);
        keep.Fill(new Rectangle(0, 0, 3, 1));
        levels.SeamCarve(3, 1, new SeamCarvingOptions { ProtectedRegion = keep }, Ct);
        Assert.Equal([[1, 2, 3]], ReadGray(levels));
    }

    [Fact]
    public void SeamCarvingRemovesTheSameSeamsFromEveryFrame()
    {
        // Frame 0 has a vertical band in columns 1 and 2, frame 1 is flat: the sum of their energies keeps the band in both
        // frames, which stay aligned (removing column 4 costs nothing, the others 240 each; a band one pixel wide would cost
        // nothing either, since its removal brings together two equal pixels)
        using var image = new Image<Rgb24>(5, 3, new Rgb24(10, 10, 10));
        var line = image.Frames[0];
        for (var y = 0; y < 3; y++)
        {
            line[1, y] = new Rgb24(250, 250, 250);
            line[2, y] = new Rgb24(250, 250, 250);
        }

        image.InsertFrame(1, image.Frames[0]).ProcessPixelRows(static pixels =>
        {
            for (var y = 0; y < pixels.Height; y++)
            {
                pixels.GetRowSpan(y).Fill(new Rgb24(20, 20, 20));
            }
        });
        image.SetPosterFrame(image.Frames[0]);
        image.Frames[1].Metadata.Hotspot = new Point(1, 2);
        image.SeamCarve(4, 3, cancellationToken: Ct);

        Assert.Equal(new Size(4, 3), image.Size);
        Assert.Equal(new Size(4, 3), image.PosterFrame!.Size);
        Assert.Equal(new Rgb24(250, 250, 250), image.Frames[0][1, 2]);
        Assert.Equal(new Rgb24(250, 250, 250), image.PosterFrame[2, 0]);
        Assert.Equal(new Point(1, 2), image.Frames[1].Metadata.Hotspot);
        Assert.All(ReadPixels(image.Frames[1]), pixel => Assert.Equal(new Rgb24(20, 20, 20), pixel));
    }

    [Fact]
    public void FailedSeamCarvingLeavesTheImageUnchanged()
    {
        using var image = CreateGray([[10, 30, 200, 210], [10, 30, 200, 210]]);
        var liveStorages = image.Owner.LiveStorageCount;

        // A hotspot on the seam (column 3) is not kept
        image.Frames[0].Metadata.Hotspot = new Point(3, 1);
        var exception = Assert.Throws<UnsupportedImageFeatureException>(() => image.SeamCarve(3, 2, cancellationToken: Ct));
        Assert.Equal("Cursor hotspot outside the kept region", exception.Feature);
        image.Frames[0].Metadata.Hotspot = null;

        Assert.Throws<OperationCanceledException>(() => image.SeamCarve(3, 2, cancellationToken: new CancellationToken(canceled: true)));
        Assert.Throws<ArgumentOutOfRangeException>(() => image.SeamCarve(0, 2, cancellationToken: Ct));
        Assert.Throws<ArgumentOutOfRangeException>(() => image.SeamCarve(3, -1, cancellationToken: Ct));
        Assert.Throws<ArgumentException>(() => image.SeamCarve(3, 2, new SeamCarvingOptions { ProtectedRegion = new PixelMask(3, 2) }, Ct));
        Assert.Throws<ArgumentException>(() => image.SeamCarve(3, 2, new SeamCarvingOptions { RemovedRegion = new PixelMask(4, 3) }, Ct));
        Assert.Equal([[10, 30, 200, 210], [10, 30, 200, 210]], ReadGray(image));
        Assert.Equal(liveStorages, image.Owner.LiveStorageCount);

        using var limited = new Image<Rgba32>(16, 16, new ImageConfiguration { Limits = new ImageResourceLimits { MaxLiveAllocationBytes = 4_096 } });
        Assert.Throws<ImageResourceLimitException>(() => limited.SeamCarve(8, 8, cancellationToken: Ct));
        Assert.Equal(new Size(16, 16), limited.Size);

        using var large = new Image<Gray8>(4, 4, new ImageConfiguration { Limits = new ImageResourceLimits { MaxWidth = 8 } });
        Assert.Throws<ImageResourceLimitException>(() => large.SeamCarve(9, 4, cancellationToken: Ct));

        using var cmyk = new Image<Cmyk32>(2, 2);
        Assert.Throws<UnsupportedImageFeatureException>(() => cmyk.SeamCarve(1, 1, cancellationToken: Ct));
    }

    [Theory]
    [InlineData(PixelFormat.Rgba64)]
    [InlineData(PixelFormat.RgbaHalf)]
    [InlineData(PixelFormat.La16)]
    [InlineData(PixelFormat.Bgr565)]
    public void SeamCarvingMovesTheStoredPixelsOfEveryFormat(PixelFormat format)
    {
        // The pixels that are only moved keep their stored bytes; the seam is column 0 in every format: removing x = 0, 1, 2,
        // 3 costs |50 - 60|, |50 - 200|, |60 - 10|, |200 - 10|, and the order stays in linear light and in 5 or 6 bits
        using var gray = CreateGray([[50, 60, 200, 10], [50, 60, 200, 10]]);
        using Image image = format switch
        {
            PixelFormat.Rgba64 => gray.CloneAs<Rgba64>(),
            PixelFormat.RgbaHalf => gray.CloneAs<RgbaHalf>(),
            PixelFormat.La16 => gray.CloneAs<La16>(),
            _ => gray.CloneAs<Bgr565>(),
        };

        var bytesPerPixel = PixelFormats.GetBytesPerPixel(format);
        var before = new byte[4 * 2 * bytesPerPixel];
        image.Frames[0].CopyPixelBytesTo(before);
        image.SeamCarve(3, 2, cancellationToken: Ct);
        var after = new byte[3 * 2 * bytesPerPixel];
        image.Frames[0].CopyPixelBytesTo(after);
        Assert.Equal(before.AsSpan(bytesPerPixel, 3 * bytesPerPixel).ToArray(), after.AsSpan(0, 3 * bytesPerPixel).ToArray());
    }

    [Theory]
    [InlineData(1007, 756)]
    [InlineData(1008, 755)]
    [InlineData(1007, 755)]
    public void SeamCarvingALargePhotoFitsInTheDefaultLimits(int width, int height)
    {
        // A sixteenth of a 12 megapixel photo, with a sixteenth of the default limit of live allocations
        using var image = new Image<Rgb24>(1008, 756, new Rgb24(20, 120, 220), new ImageConfiguration { Limits = new ImageResourceLimits { MaxLiveAllocationBytes = ImageResourceLimits.Default.MaxLiveAllocationBytes / 16 } });
        image.SeamCarve(width, height, cancellationToken: Ct);
        Assert.Equal(new Size(width, height), image.Size);
        Assert.Equal(new Rgb24(20, 120, 220), image.Frames[0][width - 1, height - 1]);
    }

    [Fact]
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    public void TheVectorKernelsOfSeamCarvingMatchTheScalarOnes()
    {
        // The seams of images of every width around the sizes of the vectors, in 8 and 16 bits, with and without masks: the
        // few levels make many ties
        var random = new Random(7021);
        for (var width = 2; width <= 70; width++)
        {
            foreach (var levels in new[] { 3, 65536 })
            {
                using var image = new Image<La32>(width, 9);
                var protectedRegion = new PixelMask(width, 9);
                var removedRegion = new PixelMask(width, 9);
                for (var y = 0; y < 9; y++)
                {
                    for (var x = 0; x < width; x++)
                    {
                        image.Frames[0][x, y] = new La32((ushort)random.Next(levels), (ushort)(65535 - random.Next(levels)));
                        protectedRegion[x, y] = random.Next(8) == 0;
                        removedRegion[x, y] = random.Next(8) == 0;
                    }
                }

                foreach (var options in new[] { new SeamCarvingOptions(), new SeamCarvingOptions { ProtectedRegion = protectedRegion, RemovedRegion = removedRegion } })
                {
                    foreach (var size in new[] { new Size(Math.Max(width / 2, 1), 6), new Size(width + (width / 3) + 1, 11) })
                    {
                        Assert.Equal(Carve(image, size, options, forceScalar: true), Carve(image, size, options, forceScalar: false));
                    }
                }
            }
        }

        static byte[] Carve(Image<La32> image, Size size, SeamCarvingOptions options, bool forceScalar)
        {
            Resampler.TestForceScalar = forceScalar;
            try
            {
                using var result = image.Clone();
                result.SeamCarve(size.Width, size.Height, options, Ct);
                var bytes = new byte[size.Width * size.Height * 4];
                result.Frames[0].CopyPixelBytesTo(bytes);
                return bytes;
            }
            finally
            {
                Resampler.TestForceScalar = false;
            }
        }
    }

    [Theory]
    [InlineData(1)]
    [InlineData(1L << 32)]
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    public void TheCostsOfTheSeamsAreTheSameIn32And64Bits(long scale)
    {
        // The 64-bit costs are used by large frames of 16-bit samples: the kernels are compared with a plain computation, and
        // with costs that need 64 bits
        var random = new Random(7021);
        for (var length = 1; length <= 70; length++)
        {
            var previous = CreateCosts(length);
            var up = CreateCosts(length);
            var left = CreateCosts(length);
            var right = CreateCosts(length);
            var expectedCosts = new long[length];
            var expectedMoves = new sbyte[length];
            for (var x = 0; x < length; x++)
            {
                (long Cost, int Order, sbyte Move)[] paths =
                [
                    (previous[x], 0, 0),
                    (x > 0 ? previous[x - 1] + left[x] : long.MaxValue, 1, -1),
                    (x + 1 < length ? previous[x + 1] + right[x] : long.MaxValue, 2, 1),
                ];
                var best = paths.Min();
                expectedCosts[x] = best.Cost + up[x];
                expectedMoves[x] = best.Move;
            }

            Check(previous, up, left, right, static value => value);
            if (scale == 1)
            {
                Check(previous, up, left, right, static value => (int)value);
            }

            void Check<TCost>(long[] previous, long[] up, long[] left, long[] right, Func<long, TCost> convert)
                where TCost : unmanaged, System.Numerics.IBinaryInteger<TCost>
            {
                var costs = new TCost[length];
                var moves = new TCost[length];
                var narrowMoves = new sbyte[length];
                SeamKernels.Relax<TCost>([.. previous.Select(convert)], [.. up.Select(convert)], [.. left.Select(convert)], [.. right.Select(convert)], costs, moves);
                SeamKernels.NarrowMoves<TCost>(moves, narrowMoves);
                Assert.Equal(expectedCosts.Select(convert), costs);
                Assert.Equal(expectedMoves, narrowMoves);

                var first = Enumerable.Range(0, length).Select(_ => (ushort)random.Next(65536)).ToArray();
                var second = Enumerable.Range(0, length).Select(_ => (ushort)random.Next(65536)).ToArray();
                var sums = up.Select(convert).ToArray();
                SeamKernels.AddDifferences<TCost>(first, second, sums);
                Assert.Equal(up.Select((value, x) => convert(value + Math.Abs(first[x] - second[x]))), sums);
            }
        }

        long[] CreateCosts(int length) => [.. Enumerable.Range(0, length).Select(_ => random.Next(6) * scale)];
    }

    [Fact]
    public void SeamCarvingKeepsTheStoredBytesOfTheMovedPixels()
    {
        // Halves that are not numbers keep their payloads when they are moved: the seam is column 3, the end of the line
        using var image = new Image<RgbaHalf>(4, 1);
        ushort[] green = [0x2400, 0x2C00, 0xFD0A, 0x7E01];
        for (var x = 0; x < 4; x++)
        {
            image.Frames[0][x, 0] = new RgbaHalf((Half)0.5f, BitConverter.UInt16BitsToHalf(green[x]), (Half)0.5f, Half.One);
        }

        var before = new byte[32];
        image.Frames[0].CopyPixelBytesTo(before);
        image.SeamCarve(3, 1, cancellationToken: Ct);
        var after = new byte[24];
        image.Frames[0].CopyPixelBytesTo(after);
        Assert.Equal(before.AsSpan(0, 24).ToArray(), after);
    }

    [Fact]
    public void PixelMasksHoldOneBitPerPixel()
    {
        var mask = new PixelMask(70, 3);
        Assert.Equal(new Size(70, 3), mask.Size);
        Assert.Equal(0, mask.Count);

        // A rectangle partly outside the mask is clipped
        mask.Fill(new Rectangle(60, 1, 20, 5));
        Assert.Equal(10 * 2, mask.Count);
        Assert.True(mask[69, 2]);
        Assert.False(mask[59, 2]);
        mask[64, 1] = false;
        mask.Fill(new Rectangle(65, 1, 1, 1), value: false);
        Assert.Equal(18, mask.Count);
        mask.Clear();
        Assert.Equal(0, mask.Count);

        Assert.Throws<ArgumentOutOfRangeException>(() => mask[70, 0]);
        Assert.Throws<ArgumentOutOfRangeException>(() => mask[0, -1]);
        Assert.Throws<ArgumentOutOfRangeException>(() => new PixelMask(0, 1));
        Assert.Throws<ArgumentOutOfRangeException>(() => new PixelMask(65536, 65536));
    }

    [Fact]
    public void PixelMasksAreReadFromTheLightPixelsOfAFrame()
    {
        // Gray levels: 128 is at least half of 255 (2 x 128 >= 255), 127 is not
        using var gray = CreateGray([[0, 127, 128, 255]]);
        var mask = PixelMask.FromFrame(gray.Frames[0]);
        Assert.Equal([false, false, true, true], Enumerable.Range(0, 4).Select(x => mask[x, 0]));

        // The luma is premultiplied by alpha: white at half coverage is set, white at a lower one is not
        using var rgba = new Image<Rgba32>(3, 1);
        rgba.Frames[0][0, 0] = new Rgba32(255, 255, 255, 128);
        rgba.Frames[0][1, 0] = new Rgba32(255, 255, 255, 127);
        rgba.Frames[0][2, 0] = new Rgba32(255, 255, 0, 255);
        var coverage = PixelMask.FromFrame(rgba.Frames[0]);
        Assert.Equal([true, false, true], Enumerable.Range(0, 3).Select(x => coverage[x, 0]));

        // An alpha mask is read by its alpha
        using var alpha = new Image<A8>(2, 1);
        alpha.Frames[0][1, 0] = new A8(200);
        var alphaMask = PixelMask.FromFrame(alpha.Frames[0]);
        Assert.False(alphaMask[0, 0]);
        Assert.True(alphaMask[1, 0]);

        using var cmyk = new Image<Cmyk32>(1, 1);
        Assert.Throws<UnsupportedImageFeatureException>(() => PixelMask.FromFrame(cmyk.Frames[0]));
    }

    #region PixelMask_RemoveBackground
    [Fact]
    public void PixelMask_RemoveBackground()
    {
        // A blue square on a white background, with a slightly darker white pixel in the background
        using var image = new Image<Rgba32>(6, 4, new Rgba32(255, 255, 255, 255));
        image.Frames[0][5, 3] = new Rgba32(250, 250, 250, 255);
        for (var y = 1; y < 3; y++)
        {
            for (var x = 2; x < 4; x++)
            {
                image.Frames[0][x, y] = new Rgba32(30, 60, 200, 255);
            }
        }

        // The magic wand: the pixels connected to the top-left corner whose samples are within 5% of its color
        var background = PixelMask.FromSimilarColors(image.Frames[0], new Point(0, 0), new ColorSelectionOptions { Tolerance = 0.05 });
        Assert.Equal((6 * 4) - 4, background.Count);

        // The selection is erased: drawn as an alpha image in a layer that removes what it covers
        using var mask = background.ToImage();
        image.Draw(canvas => canvas.Layer(1, layer => layer.DrawImage(mask.Frames[0], new PointD(0, 0)), CompositeMode.DestinationOut));

        Assert.Equal(0, image.Frames[0][0, 0].A);
        Assert.Equal(0, image.Frames[0][5, 3].A);
        Assert.Equal(new Rgba32(30, 60, 200, 255), image.Frames[0][2, 1]);
    }
    #endregion

    [Fact]
    public void PixelMasksSelectTheConnectedPixelsOfTheColorOfTheSeed()
    {
        // The 10s of the left column and of the bottom row reach the seed by their sides; the 10 at (2, 1), surrounded by
        // 90s, and the 10s on its right only by diagonals; 12 is 2 levels (514 16-bit steps) away
        using var image = CreateGray(
        [
            [10, 10, 90, 10, 10],
            [10, 90, 10, 90, 10],
            [10, 10, 90, 10, 12],
        ]);
        var frame = image.Frames[0];

        var sides = PixelMask.FromSimilarColors(frame, new Point(0, 0), cancellationToken: Ct);
        Assert.Equal(["11000", "10000", "11000"], Rows(sides));

        var diagonals = PixelMask.FromSimilarColors(frame, new Point(0, 0), new ColorSelectionOptions { Connectivity = PixelConnectivity.Eight }, Ct);
        Assert.Equal(["11011", "10101", "11010"], Rows(diagonals));

        // 2 / 255 is 514 steps: 12 matches; 1 / 255 is 257 steps: it does not
        var twoLevels = PixelMask.FromSimilarColors(frame, new Point(0, 0), new ColorSelectionOptions { Connectivity = PixelConnectivity.Eight, Tolerance = 2.0 / 255 }, Ct);
        Assert.Equal(["11011", "10101", "11011"], Rows(twoLevels));
        var oneLevel = PixelMask.FromSimilarColors(frame, new Point(0, 0), new ColorSelectionOptions { Connectivity = PixelConnectivity.Eight, Tolerance = 1.0 / 255 }, Ct);
        Assert.Equal(["11011", "10101", "11010"], Rows(oneLevel));

        // Every pixel of the color, connected or not
        var everywhere = PixelMask.FromSimilarColors(frame, new Point(0, 0), new ColorSelectionOptions { Contiguous = false }, Ct);
        Assert.Equal(["11011", "10101", "11010"], Rows(everywhere));

        // A seed of another color selects its own region
        var ring = PixelMask.FromSimilarColors(frame, new Point(1, 1), new ColorSelectionOptions { Connectivity = PixelConnectivity.Eight }, Ct);
        Assert.Equal(["00100", "01010", "00100"], Rows(ring));
        var dot = PixelMask.FromSimilarColors(frame, new Point(1, 1), cancellationToken: Ct);
        Assert.Equal(["00000", "01000", "00000"], Rows(dot));
    }

    [Fact]
    public void PixelMasksSelectTheSimilarColorsOfEveryFormat()
    {
        // Alpha is compared too: two transparent pixels of different colors differ
        using var rgba = new Image<Rgba32>(4, 1);
        rgba.Frames[0][0, 0] = new Rgba32(255, 0, 0, 0);
        rgba.Frames[0][2, 0] = new Rgba32(0, 0, 0, 10);
        rgba.Frames[0][3, 0] = new Rgba32(0, 0, 0, 0);
        Assert.Equal(["0101"], Rows(PixelMask.FromSimilarColors(rgba.Frames[0], new Point(1, 0), new ColorSelectionOptions { Contiguous = false }, Ct)));
        Assert.Equal(["0100"], Rows(PixelMask.FromSimilarColors(rgba.Frames[0], new Point(1, 0), cancellationToken: Ct)));
        Assert.Equal(["0111"], Rows(PixelMask.FromSimilarColors(rgba.Frames[0], new Point(1, 0), new ColorSelectionOptions { Tolerance = 10.0 / 255 }, Ct)));

        // 16-bit samples are compared at full precision: 1000 and 1100 are 100 steps apart
        using var gray16 = new Image<Gray16>(3, 1);
        gray16.Frames[0][0, 0] = new Gray16(1000);
        gray16.Frames[0][1, 0] = new Gray16(1100);
        gray16.Frames[0][2, 0] = new Gray16(1000);
        Assert.Equal(["100"], Rows(PixelMask.FromSimilarColors(gray16.Frames[0], new Point(0, 0), new ColorSelectionOptions { Tolerance = 99.0 / 65535 }, Ct)));
        Assert.Equal(["111"], Rows(PixelMask.FromSimilarColors(gray16.Frames[0], new Point(0, 0), new ColorSelectionOptions { Tolerance = 100.0 / 65535 }, Ct)));

        // Floating-point samples go through their 16-bit color, so they must be in [0, 1]
        using var floats = new Image<RgbaFloat>(2, 1);
        floats.Frames[0][0, 0] = new RgbaFloat(0.5f, 0.5f, 0.5f, 1);
        floats.Frames[0][1, 0] = new RgbaFloat(0.5f, 0.5f, 0.5f, 1);
        Assert.Equal(2, PixelMask.FromSimilarColors(floats.Frames[0], new Point(1, 0), cancellationToken: Ct).Count);
        floats.Frames[0][0, 0] = new RgbaFloat(2, 0.5f, 0.5f, 1);
        Assert.Throws<UnsupportedImageFeatureException>(() => PixelMask.FromSimilarColors(floats.Frames[0], new Point(1, 0), cancellationToken: Ct));

        // A selection reaches the far end of a long winding path
        using var maze = new Image<Gray8>(65, 9);
        for (var y = 0; y < 9; y += 2)
        {
            for (var x = 0; x < 65; x++)
            {
                maze.Frames[0][x, y] = new Gray8(200);
            }

            if (y + 1 < 9)
            {
                maze.Frames[0][(y / 2) % 2 == 0 ? 64 : 0, y + 1] = new Gray8(200);
            }
        }

        var path = PixelMask.FromSimilarColors(maze.Frames[0], new Point(0, 0), cancellationToken: Ct);
        Assert.Equal((5 * 65) + 4, path.Count);
        Assert.True(path[64, 8]);
    }

    [Fact]
    public void PixelMasksSelectionValidatesItsArguments()
    {
        using var image = new Image<Rgba32>(3, 2);
        Assert.Throws<ArgumentNullException>(() => PixelMask.FromSimilarColors(null!, new Point(0, 0)));
        Assert.Throws<ArgumentOutOfRangeException>(() => PixelMask.FromSimilarColors(image.Frames[0], new Point(3, 0)));
        Assert.Throws<ArgumentOutOfRangeException>(() => PixelMask.FromSimilarColors(image.Frames[0], new Point(0, -1)));
        Assert.Throws<ArgumentOutOfRangeException>(() => new ColorSelectionOptions { Tolerance = -0.01 });
        Assert.Throws<ArgumentOutOfRangeException>(() => new ColorSelectionOptions { Tolerance = 1.01 });
        Assert.Throws<ArgumentOutOfRangeException>(() => new ColorSelectionOptions { Tolerance = double.NaN });
        Assert.Throws<ArgumentOutOfRangeException>(() => new ColorSelectionOptions { Connectivity = (PixelConnectivity)2 });
        Assert.Equal(0, ColorSelectionOptions.Default.Tolerance);
        Assert.Equal(PixelConnectivity.Four, ColorSelectionOptions.Default.Connectivity);
        Assert.True(ColorSelectionOptions.Default.Contiguous);

        using var cmyk = new Image<Cmyk32>(1, 1);
        Assert.Throws<UnsupportedImageFeatureException>(() => PixelMask.FromSimilarColors(cmyk.Frames[0], new Point(0, 0)));

        using var canceled = new CancellationTokenSource();
        canceled.Cancel();
        Assert.ThrowsAny<OperationCanceledException>(() => PixelMask.FromSimilarColors(image.Frames[0], new Point(0, 0), cancellationToken: canceled.Token));

        image.Frames[0].ProcessPixelBytes(_ => Assert.Throws<InvalidOperationException>(() => PixelMask.FromSimilarColors(image.Frames[0], new Point(0, 0))));
    }

    [Fact]
    public void PixelMasksCombineWithOtherMasks()
    {
        var left = new PixelMask(5, 1);
        left.Fill(new Rectangle(0, 0, 3, 1));
        var right = new PixelMask(5, 1);
        right.Fill(new Rectangle(2, 0, 3, 1));

        var union = left.Clone();
        union.UnionWith(right);
        Assert.Equal(["11111"], Rows(union));
        var intersection = left.Clone();
        intersection.IntersectWith(right);
        Assert.Equal(["00100"], Rows(intersection));
        var difference = left.Clone();
        difference.ExceptWith(right);
        Assert.Equal(["11000"], Rows(difference));
        var symmetric = left.Clone();
        symmetric.SymmetricExceptWith(right);
        Assert.Equal(["11011"], Rows(symmetric));

        // The clones are copies: the original is unchanged
        Assert.Equal(["11100"], Rows(left));

        // An inverted mask keeps the bits after its last pixel clear: 210 pixels are not a whole number of 64-bit words
        var mask = new PixelMask(70, 3);
        mask.Fill(new Rectangle(0, 0, 10, 2));
        mask.Invert();
        Assert.Equal(210 - 20, mask.Count);
        Assert.False(mask[0, 0]);
        Assert.True(mask[69, 2]);
        mask.Invert();
        Assert.Equal(20, mask.Count);

        Assert.Throws<ArgumentNullException>(() => left.UnionWith(null!));
        Assert.Throws<ArgumentException>(() => left.IntersectWith(new PixelMask(5, 2)));
        Assert.Throws<ArgumentException>(() => left.ExceptWith(new PixelMask(4, 1)));
        Assert.Throws<ArgumentException>(() => left.SymmetricExceptWith(new PixelMask(1, 5)));
    }

    [Fact]
    public void PixelMasksBecomeAlphaImages()
    {
        var mask = new PixelMask(3, 2);
        mask[0, 0] = true;
        mask[2, 1] = true;
        using var image = mask.ToImage();
        Assert.Equal(new Size(3, 2), image.Size);
        Assert.Equal(255, image.Frames[0][0, 0].A);
        Assert.Equal(0, image.Frames[0][1, 0].A);
        Assert.Equal(0, image.Frames[0][0, 1].A);
        Assert.Equal(255, image.Frames[0][2, 1].A);

        // The image is read back as the same mask
        Assert.Equal(Rows(mask), Rows(PixelMask.FromFrame(image.Frames[0])));
    }

    private static string[] Rows(PixelMask mask)
    {
        var rows = new string[mask.Height];
        for (var y = 0; y < mask.Height; y++)
        {
            var row = new char[mask.Width];
            for (var x = 0; x < mask.Width; x++)
            {
                row[x] = mask[x, y] ? '1' : '0';
            }

            rows[y] = new string(row);
        }

        return rows;
    }

    private static Image<Gray8> CreateGray(int[][] rows)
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

    private static int[][] ReadGray(Image<Gray8> image)
    {
        var rows = new int[image.Height][];
        for (var y = 0; y < image.Height; y++)
        {
            rows[y] = new int[image.Width];
            for (var x = 0; x < image.Width; x++)
            {
                rows[y][x] = image.Frames[0][x, y].Value;
            }
        }

        return rows;
    }

    private static List<Rgb24> ReadPixels(Image<Rgb24> image) => ReadPixels(image.Frames[0]);

    private static List<Rgb24> ReadPixels(ImageFrame<Rgb24> frame)
    {
        var pixels = new List<Rgb24>();
        for (var y = 0; y < frame.Height; y++)
        {
            for (var x = 0; x < frame.Width; x++)
            {
                pixels.Add(frame[x, y]);
            }
        }

        return pixels;
    }

    [Theory]
    [InlineData(1, 70)]
    [InlineData(3, 70)]
    [InlineData(64, 5)]
    [InlineData(67, 5)]
    [InlineData(128, 3)]
    [InlineData(200, 3)]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    public void FillingAMaskSetsThePixelsOfTheRectangleOnly(int width, int height)
    {
        var random = new Random(width);
        var mask = new PixelMask(width, height);
        var expected = new bool[width * height];
        for (var i = 0; i < 300; i++)
        {
            // Rectangles that start and end anywhere, also outside the mask, and whole rows
            var x = random.Next(-5, width + 5);
            var rectangle = random.Next(4) == 0
                ? new Rectangle(-1, random.Next(-2, height), width + 2, random.Next(0, height + 2))
                : new Rectangle(x, random.Next(-2, height + 2), random.Next(0, width + 6), random.Next(0, height + 2));
            var value = random.Next(3) != 0;
            mask.Fill(rectangle, value);
            var count = 0;
            for (var py = 0; py < height; py++)
            {
                for (var px = 0; px < width; px++)
                {
                    if (rectangle.Contains(new Point(px, py)))
                    {
                        expected[(py * width) + px] = value;
                    }

                    Assert.Equal(expected[(py * width) + px], mask[px, py]);
                    count += expected[(py * width) + px] ? 1 : 0;
                }
            }

            // The bits after the last pixel stay clear
            Assert.Equal(count, mask.Count);
        }
    }
}
