using Meziantou.Framework.Fuzzing;
using Meziantou.Framework.Imaging.Internals;

namespace Meziantou.Framework.Imaging.Fuzz;

public static partial class ImagingFuzzTargets
{
    /// <summary>
    /// <see cref="ProjectiveTransform.EstimateHomography(ReadOnlySpan{PointD}, ReadOnlySpan{PointD})"/> and
    /// <see cref="ProjectiveTransform.EstimateHomographyRobust(ReadOnlySpan{PointD}, ReadOnlySpan{PointD}, HomographyRansacOptions?)"/>
    /// on correspondences read from the input: a byte of mode, then pairs of points of signed bytes. In the first mode, the
    /// destination points are the images of the source points by a homography read from the input, and the estimate of four
    /// or more such pairs maps them back within a tolerance. Otherwise the points are arbitrary: both estimates throw an
    /// <see cref="ArgumentException"/> or return a finite, invertible homography, and the robust one reports inliers that are
    /// within its threshold and the same result on a second run.
    /// </summary>
    [FuzzTarget("imaging-homography")]
    [FuzzSeedSource(nameof(GetHomographySeeds))]
    [FuzzDictionary(nameof(Tokens))]
    internal static void HomographyTarget(byte mode, ReadOnlySpan<byte> data)
    {
        var source = new List<PointD>();
        var destination = new List<PointD>();
        if ((mode & 1) == 0)
        {
            ProjectiveTransform truth;
            try
            {
                truth = ProjectiveTransform.CreateFromQuadrilateral(new RectangleD(0, 0, 100, 100), ReadPoint(ref data, 1), ReadPoint(ref data, 1) + new PointD(100, 0), ReadPoint(ref data, 1) + new PointD(100, 100), ReadPoint(ref data, 1) + new PointD(0, 100));
            }
            catch (ArgumentException)
            {
                return;
            }

            while (data.Length >= 2 && source.Count < 64)
            {
                var point = ReadPoint(ref data, 0.5) + new PointD(50, 50);
                if (truth.TryTransform(point, out var image))
                {
                    source.Add(point);
                    destination.Add(image);
                }
            }
        }
        else
        {
            while (data.Length >= 4 && source.Count < 64)
            {
                source.Add(ReadPoint(ref data, 1));
                destination.Add(ReadPoint(ref data, 1));
            }
        }

        ProjectiveTransform estimate;
        try
        {
            estimate = ProjectiveTransform.EstimateHomography([.. source], [.. destination]);
        }
        catch (ArgumentException)
        {
            estimate = default;
            FuzzAssert.True(source.Count < 4 || (mode & 1) != 0 || HasCollinearTriple(source), "The exact correspondences of a homography were rejected");
        }

        CheckTransform(estimate);
        if ((mode & 1) == 0 && source.Count >= 4 && !estimate.IsIdentity)
        {
            for (var i = 0; i < source.Count; i++)
            {
                FuzzAssert.True(estimate.TryTransform(source[i], out var image) && image.DistanceTo(destination[i]) <= 1e-3 * (1 + Math.Abs(destination[i].X) + Math.Abs(destination[i].Y)), $"The estimate does not map the point {i} onto its destination");
            }
        }

        var options = new HomographyRansacOptions { Iterations = 1 + (mode >> 1), Seed = mode, Threshold = 1 + (mode % 5) };
        HomographyEstimate robust;
        try
        {
            robust = ProjectiveTransform.EstimateHomographyRobust([.. source], [.. destination], options);
        }
        catch (ArgumentException)
        {
            return;
        }

        CheckTransform(robust.Transform);
        FuzzAssert.Equal(source.Count, robust.Inliers.Count, "There is not one inlier flag per correspondence");
        FuzzAssert.Equal(robust.Inliers.Count(inlier => inlier), robust.InlierCount, "The inlier count does not match the flags");
        for (var i = 0; i < source.Count; i++)
        {
            if (robust.Inliers[i])
            {
                FuzzAssert.True(robust.Transform.TryTransform(source[i], out var image) && image.DistanceTo(destination[i]) <= options.Threshold, $"The inlier {i} is beyond the threshold");
            }
        }

        var again = ProjectiveTransform.EstimateHomographyRobust([.. source], [.. destination], options);
        FuzzAssert.Equal(robust.Transform, again.Transform, "Two robust estimates of the same points differ");
    }

    /// <summary>
    /// <see cref="ImageProcessingExtensions.EstimateSkew(ImageFrame, SkewEstimationOptions?, CancellationToken)"/> on the
    /// first frame of an image (<see cref="CreateImage"/>) preceded by bytes of largest angle and precision: the frame is
    /// unchanged, the angle is within the largest one, and a second run gives the same angle.
    /// </summary>
    [FuzzTarget("imaging-skew")]
    [FuzzSeedSource(nameof(GetSkewSeeds))]
    [FuzzDictionary(nameof(Tokens))]
    internal static void SkewTarget(byte optionsIndex, byte optionsIndex2, ReadOnlySpan<byte> data)
    {
        var options = new SkewEstimationOptions
        {
            MaxAngle = FuzzReader.Pick([15, 45, 0.5, 5, 30], optionsIndex),
            Precision = FuzzReader.Pick([0.05, 0.5, 0.01, 0.2], optionsIndex2),
        };
        using var image = CreateImage(ref data, maxSide: 40);
        var before = Snapshot(image);
        double angle;
        try
        {
            angle = image.Frames[0].EstimateSkew(options);
        }
        catch (UnsupportedImageFeatureException)
        {
            return;
        }

        FuzzAssert.Equal(before, Snapshot(image), "Skew estimation changed the image");
        FuzzAssert.True(double.IsFinite(angle) && Math.Abs(angle) <= options.MaxAngle, $"The angle {angle} is beyond {options.MaxAngle}");
        FuzzAssert.Equal(angle, image.Frames[0].EstimateSkew(options), "Two skew estimates of the same frame differ");
    }

    /// <summary>
    /// <see cref="ImageProcessingExtensions.Transform(Image, AffineTransform, TransformOptions?, CancellationToken)"/> of an
    /// image of 8-bit samples: the vectorized filters, and the one of the pixels whose kernel is inside the source, give the pixels of
    /// the scalar filter, bit for bit. The input is a byte of width (1 to 40), one of height (1 to 40), a byte of options
    /// (bits 0 and 1: the filter, bit 2: the canvas, bit 3: an opaque image, bits 4 and 5: a rotation, a skew, a translation
    /// or any matrix, bits 6 and 7: the pixel type), the coefficients as bytes, then the pixels, repeated. The CMYK images
    /// have no filter: see <see cref="CheckCmykWarp"/>.
    /// </summary>
    [FuzzTarget("imaging-warp")]
    [FuzzSeedSource(nameof(GetWarpSeeds))]
    [FuzzDictionary(nameof(Tokens))]
    internal static void WarpTarget(byte widthByte, byte heightByte, byte optionsByte, ReadOnlySpan<byte> data)
    {
        var width = 1 + (widthByte % 40);
        var height = 1 + (heightByte % 40);
        var options = new TransformOptions
        {
            Filter = FuzzReader.Pick([ResamplingFilter.Bilinear, ResamplingFilter.Bicubic, ResamplingFilter.Lanczos3, ResamplingFilter.Bilinear], (byte)(optionsByte & 3)),
            CanvasMode = (optionsByte & 4) == 0 ? TransformCanvasMode.Keep : TransformCanvasMode.Expand,

            // The formats without alpha need an opaque background
            BackgroundColor = optionsByte < 0x40 ? default : new Rgba64(40000, 40000, 40000, ushort.MaxValue),
        };
        var first = ReadPoint(ref data, 1);
        var second = ReadPoint(ref data, 1 / 16.0);
        AffineTransform transform;
        switch ((optionsByte >> 4) & 3)
        {
            case 0:
                transform = AffineTransform.CreateRotation(first.X + second.X).Then(AffineTransform.CreateTranslation(first.Y / 8, second.Y));
                break;
            case 1:
                transform = new AffineTransform(1, second.X / 8, first.X / 64, 1, first.Y / 8, second.Y);
                break;
            case 2:
                transform = AffineTransform.CreateTranslation(first.X + second.X, first.Y / 4 + second.Y);
                break;
            default:
                transform = new AffineTransform(first.X / 32, first.Y / 32, second.X, second.Y, width / 2.0, height / 2.0);
                break;
        }

        var pixels = new Rgba32[width * height];
        for (var i = 0; i < pixels.Length && !data.IsEmpty; i++)
        {
            byte Next(ReadOnlySpan<byte> values, int channel) => (byte)(values[((i * 4) + channel) % values.Length] + (i / values.Length));
            pixels[i] = new Rgba32(Next(data, 0), Next(data, 1), Next(data, 2), (optionsByte & 8) != 0 ? byte.MaxValue : Next(data, 3));
        }

        if (optionsByte >> 6 == 3)
        {
            CheckCmykWarp(Array.ConvertAll(pixels, pixel => new Cmyk32(pixel.R, pixel.G, pixel.B, pixel.A)), new Size(width, height), transform, options);
            CheckCmykRotation(Array.ConvertAll(pixels, pixel => new Cmyk32(pixel.R, pixel.G, pixel.B, pixel.A)), new Size(width, height), first.X + second.X, (int)first.Y);
            return;
        }

        using Image expected = (optionsByte >> 6) switch
        {
            1 => Image.ImportPixelData<Rgb24>(Array.ConvertAll(pixels, pixel => new Rgb24(pixel.R, pixel.G, pixel.B)), width, height),
            2 => Image.ImportPixelData<Gray8>(Array.ConvertAll(pixels, pixel => new Gray8(pixel.G)), width, height),
            _ => Image.ImportPixelData<Rgba32>(pixels, width, height),
        };
        using var actual = expected.Clone();
        Exception? failure = null;
        Resampler.TestForceScalar = true;
        try
        {
            expected.Transform(transform, options);
        }
        catch (Exception ex) when (ex is ArgumentException or ImageResourceLimitException)
        {
            failure = ex;
        }
        finally
        {
            Resampler.TestForceScalar = false;
        }

        try
        {
            actual.Transform(transform, options);
            FuzzAssert.True(failure is null, $"Only the scalar filter fails: {failure?.Message}");
        }
        catch (Exception ex) when (ex is ArgumentException or ImageResourceLimitException)
        {
            FuzzAssert.Equal(failure?.Message, ex.Message, "The scalar filter does not fail in the same way");
        }

        FuzzAssert.Equal(Snapshot(expected), Snapshot(actual), $"The pixels of {transform} with {options.Filter} are not those of the scalar filter");
    }

    /// <summary>
    /// Transforms a CMYK image: a signed permutation of the axes whose image of the source is the canvas moves every pixel
    /// to the place the transformation gives, and any other transformation is rejected and leaves the image unchanged.
    /// </summary>
    private static void CheckCmykWarp(Cmyk32[] pixels, Size size, AffineTransform transform, TransformOptions options)
    {
        using var image = Image.ImportPixelData<Cmyk32>(pixels, size.Width, size.Height);
        var before = Snapshot(image);
        var bounds = transform.TransformBounds(new RectangleD(0, 0, size.Width, size.Height));
        var movesPixels = Math.Abs(transform.M11) + Math.Abs(transform.M12) == 1 && transform.M11 * transform.M12 == 0
            && Math.Abs(transform.M21) + Math.Abs(transform.M22) == 1 && transform.M21 * transform.M22 == 0
            && transform.M11 * transform.M21 == 0 && transform.M12 * transform.M22 == 0
            && (options.CanvasMode == TransformCanvasMode.Expand || bounds == new RectangleD(0, 0, size.Width, size.Height));
        try
        {
            image.Transform(transform, options);
        }
        catch (Exception ex) when (ex is ArgumentException or ImageResourceLimitException or UnsupportedImageFeatureException)
        {
            FuzzAssert.True(!movesPixels, $"The exact transformation {transform} of a CMYK image was rejected: {ex.Message}");
            FuzzAssert.Equal(before, Snapshot(image), $"The rejected transformation {transform} changed the CMYK image");
            return;
        }

        FuzzAssert.True(movesPixels, $"The transformation {transform} of a CMYK image was not rejected");
        FuzzAssert.Equal(new Size((int)bounds.Width, (int)bounds.Height), image.Size, $"The canvas of {transform} is not the bounds of the image");
        for (var y = 0; y < size.Height; y++)
        {
            for (var x = 0; x < size.Width; x++)
            {
                var target = transform.Transform(new PointD(x + 0.5, y + 0.5));
                FuzzAssert.Equal(pixels[(y * size.Width) + x], image.Frames[0][(int)Math.Floor(target.X - bounds.X), (int)Math.Floor(target.Y - bounds.Y)], $"{transform} does not move the inks of ({x}, {y}) to their place");
            }
        }
    }

    /// <summary>
    /// Rotates a CMYK image by an angle: a multiple of 90 degrees gives the pixels of
    /// <see cref="ImageProcessingExtensions.Rotate(Image, RotateMode, CancellationToken)"/>, and any other angle is rejected
    /// and leaves the image unchanged.
    /// </summary>
    private static void CheckCmykRotation(Cmyk32[] pixels, Size size, double degrees, int quarterTurns)
    {
        ReadOnlySpan<double> angles = [degrees, quarterTurns * 90.0];
        foreach (var angle in angles)
        {
            using var expected = Image.ImportPixelData<Cmyk32>(pixels, size.Width, size.Height);
            using var actual = expected.Clone();
            var isQuarterTurn = angle % 90 == 0;
            if (isQuarterTurn)
            {
                expected.Rotate(FuzzReader.Pick([RotateMode.None, RotateMode.Rotate90, RotateMode.Rotate180, RotateMode.Rotate270], (byte)((int)(angle / 90) & 3)));
            }

            try
            {
                actual.Rotate(angle);
                FuzzAssert.True(isQuarterTurn, $"The rotation of a CMYK image by {angle} degrees was not rejected");
            }
            catch (UnsupportedImageFeatureException ex)
            {
                FuzzAssert.True(!isQuarterTurn, $"The rotation of a CMYK image by {angle} degrees was rejected: {ex.Message}");
            }

            FuzzAssert.Equal(Snapshot(expected), Snapshot(actual), $"The pixels of a CMYK image rotated by {angle} degrees are not the expected ones");
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetWarpSeeds()
    {
        // Rotations, a skew (whole rows of pixel centers), translations by whole and partial pixels, and a reduction
        byte[] pixels = [10, 20, 30, 255, 200, 100, 0, 128, 5, 250, 90, 0, 77, 66, 55, 1, 255, 255, 255];
        yield return ("rotate-bilinear", [30, 25, 0, 3, 0, 0, 0, .. pixels]);
        yield return ("rotate-bicubic", [30, 25, 5, 30, 4, 1, 1, .. pixels]);
        yield return ("rotate-opaque", [39, 39, 0x0D, 200, 0, 5, 0, .. pixels]);
        yield return ("rotate-rgb", [30, 25, 0x45, 30, 4, 1, 1, .. pixels]);
        yield return ("rotate-rgb-bilinear", [30, 25, 0x40, 3, 0, 0, 0, .. pixels]);
        yield return ("rotate-gray", [30, 25, 0x85, 30, 4, 1, 1, .. pixels]);
        yield return ("rotate-gray-bilinear", [30, 25, 0x80, 3, 0, 0, 0, .. pixels]);
        yield return ("skew-gray", [30, 25, 0x91, 20, 0, 0, 0, .. pixels]);
        yield return ("skew", [30, 25, 0x11, 20, 0, 0, 0, .. pixels]);
        yield return ("translate-whole", [20, 20, 0x21, 1, 4, 0, 0, .. pixels]);
        yield return ("translate-partial", [20, 20, 0x20, 1, 1, 3, 0, .. pixels]);
        yield return ("reduce", [30, 30, 0x35, 16, 0, 0, 8, .. pixels]);
        yield return ("cmyk-quarter-turn", [4, 2, 0xC4, 90, 1, 0, 0, .. pixels]);
        yield return ("cmyk-three-quarter-turn", [4, 2, 0xC4, 0xA6, 2, 0, 0, .. pixels]);
        yield return ("cmyk-full-turn", [4, 2, 0xC0, 0, 4, 0, 0, .. pixels]);
        yield return ("cmyk-quarter-turn-cut", [4, 2, 0xC0, 90, 3, 0, 0, .. pixels]);
        yield return ("cmyk-rotate", [4, 2, 0xC5, 30, 0xFF, 0, 0, .. pixels]);
        yield return ("cmyk-skew", [4, 2, 0xD4, 10, 0, 0, 0, .. pixels]);
        yield return ("cmyk-skew-nothing", [4, 2, 0xD4, 0, 0, 0, 0, .. pixels]);
        yield return ("cmyk-translate", [4, 2, 0xE0, 1, 0, 0, 0, .. pixels]);
        yield return ("cmyk-mirror", [4, 2, 0xF4, 0xE0, 0, 0, 16, .. pixels]);
        yield return ("one-pixel", [0, 0, 0x05, 45, 0, 0, 0, 1, 2, 3, 4]);
    }

    private static PointD ReadPoint(ref ReadOnlySpan<byte> data, double scale)
        => new((sbyte)FuzzReader.ReadByte(ref data) * scale, (sbyte)FuzzReader.ReadByte(ref data) * scale);

    private static void CheckTransform(ProjectiveTransform transform)
    {
        FuzzAssert.True(double.IsFinite(transform.Determinant) && transform.Determinant != 0, $"The homography {transform} is singular");
        FuzzAssert.True(transform.TryInvert(out _), $"The homography {transform} cannot be inverted");
    }

    private static bool HasCollinearTriple(List<PointD> points)
    {
        for (var i = 0; i < points.Count; i++)
        {
            for (var j = i + 1; j < points.Count; j++)
            {
                for (var k = j + 1; k < points.Count; k++)
                {
                    var cross = ((points[j].X - points[i].X) * (points[k].Y - points[i].Y)) - ((points[j].Y - points[i].Y) * (points[k].X - points[i].X));
                    if (Math.Abs(cross) < 1e-6)
                        return true;
                }
            }
        }

        return false;
    }

    private static IEnumerable<(string Name, byte[] Data)> GetHomographySeeds()
    {
        // The cases of the unit tests: exact correspondences, a page and its corners, outliers, collinear points, the identity
        yield return ("exact", [0, 5, 3, 0xF8, 2, 6, 7, 0xFD, 0xFC, 10, 20, 0xF0, 30, 40, 0x90, 0x70, 0x10, 0, 0, 0x20, 0x30]);
        yield return ("page", [1, 31, 18, 0, 0, 0x7F, 42, 0x7F, 0, 0x7F, 0x7F, 0x7F, 0x7F, 12, 0x7F, 0, 0x7F]);
        yield return ("outliers", [3, 0, 0, 5, 7, 10, 0, 15, 7, 10, 10, 15, 17, 0, 10, 5, 17, 5, 5, 10, 12, 40, 50, 0x90, 2, 8, 8, 0xA0, 0x60]);
        yield return ("collinear", [1, 0, 0, 0, 0, 1, 1, 1, 0, 2, 2, 1, 1, 3, 3, 0, 1]);
        yield return ("identity", [0, 0, 0, 0, 0, 0, 0, 0, 0, 1, 1, 2, 3, 0xFF, 0xFE, 10, 0x80]);
        yield return ("many-samples", [0xFE, 4, 1, 3, 2, 6, 5, 9, 8, 12, 11, 15, 14, 18, 17, 21, 20, 24, 23]);
    }

    private static IEnumerable<(string Name, byte[] Data)> GetSkewSeeds()
    {
        // The cases of the unit tests: lines of text, light text on dark paper, a blank frame, a transparent frame
        yield return ("text-lines", [0, 0, 2, 39, 39, 0, 250, 250, 250, 250, 30, 30, 30, 250, 250, 250]);
        yield return ("light-on-dark", [3, 2, 0, 39, 29, 0, 20, 30, 40, 255, 240, 240, 240, 255]);
        yield return ("blank", [0, 0, 1, 20, 20, 0, 250, 250, 250]);
        yield return ("transparent", [1, 1, 0, 19, 19, 0, 0, 0, 0, 0]);
        yield return ("fine", [2, 2, 2, 31, 31, 0, 0, 255, 255, 0, 255, 0]);
    }
}
