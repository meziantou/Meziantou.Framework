using Meziantou.Framework.Fuzzing;

// The reference of the trim (TrimReference, IsTrimEquivalent) is ported from ImageMagick 7.1.2-35 (ImageMagick License,
// see src/Meziantou.Framework.Imaging/THIRD-PARTY-NOTICES.md): GetImageBoundingBox of MagickCore/attribute.c, TrimImage and CropImage of MagickCore/transform.c,
// IsFuzzyEquivalencePixelInfo of MagickCore/pixel.c and MagickSafeSignificantError of MagickCore/statistic-private.h.

namespace Meziantou.Framework.Imaging.Fuzz;

public static partial class ImagingFuzzTargets
{
    /// <summary>
    /// <see cref="ImageProcessingExtensions.AutoCrop(Image, AutoCropOptions?, CancellationToken)"/> with
    /// <see cref="AutoCropOptions.Fuzz"/> (a fuzzy trim): a byte of fuzz (0 to 1 in steps of 1/255), a byte of
    /// padding (bits 0-1 horizontal, bits 2-3 vertical, bit 4 for <see cref="AutoCropPaddingMode.Contain"/>), then an image of
    /// any format of <see cref="Formats"/> (<see cref="CreateImage"/>, with frames and a poster). The content box is the union
    /// of the trims of the frames and the poster computed by a transcription of <c>GetImageBoundingBox</c> and
    /// <c>TrimImage</c> (integer samples read as <see cref="Rgba64"/>, floating-point samples as
    /// stored), an image that is all background becomes a single black pixel (transparent with alpha), and the cropped
    /// first frame holds the pixels of the padded box.
    /// </summary>
    private static void TrimTarget(ReadOnlySpan<byte> data)
    {
        var fuzz = FuzzInput.ReadByte(ref data) / 255d;
        var padding = FuzzInput.ReadByte(ref data);
        var options = new AutoCropOptions
        {
            Fuzz = fuzz,
            PaddingX = padding & 3,
            PaddingY = (padding >> 2) & 3,
            PaddingMode = (padding & 0x10) != 0 ? AutoCropPaddingMode.Contain : AutoCropPaddingMode.Expand,
            AnalyzeWeights = (padding & 0x20) != 0,
        };

        using var image = CreateImage(ref data, maxSide: 16);
        var isFloat = PixelFormats.IsFloatingPoint(image.PixelFormat);
        var samples = ReadTrimSamples(image, isFloat);
        if (samples is null)
        {
            // A floating-point sample that is not finite has no distance to the background (documented)
            try
            {
                image.AnalyzeAutoCrop(options);
            }
            catch (UnsupportedImageFeatureException)
            {
                return;
            }

            FuzzAssert.Fail("A trim of non-finite samples is not rejected");
        }

        var expected = TrimReference(samples, image.Width, image.Height, isFloat, PixelFormats.HasAlpha(image.PixelFormat), fuzz);
        var analysis = image.AnalyzeAutoCrop(options);
        FuzzAssert.True(analysis.Success, "A trim did not succeed");
        if (expected is not { } box)
        {
            FuzzAssert.Equal(Rectangle.Empty, analysis.Bounds, $"The trim of a {image.PixelFormat} image (fuzz {fuzz}) that is all background has a content box");
            FuzzAssert.True(image.AutoCrop(analysis, options), "A trim of an image that is all background did not change it");
            FuzzAssert.Equal(new Size(1, 1), image.Size, "A trim of an image that is all background is not a single pixel");
            FuzzAssert.True(TrimSnapshot(image.Frames[0]).AsSpan().IndexOfAnyExcept((byte)0) < 0, "The single pixel of an empty trim is not black (transparent with alpha)");
            return;
        }

        FuzzAssert.Equal(box, analysis.Bounds, $"The trim of a {image.PixelFormat} image (fuzz {fuzz}) has the wrong content box");
        FuzzAssert.True(isFloat || (Math.Abs(analysis.WeightX) <= 1 && Math.Abs(analysis.WeightY) <= 1), $"The weights ({analysis.WeightX}, {analysis.WeightY}) are outside [-1, 1]");

        // The padded box, clamped to the canvas when the padding mode is Contain (the weights move it inside its padding:
        // only the bounds of the result are checked then)
        var padded = Rectangle.FromLTRB(box.Left - options.PaddingX, box.Top - options.PaddingY, box.Right + options.PaddingX, box.Bottom + options.PaddingY);
        var canvas = new Rectangle(0, 0, image.Width, image.Height);
        var result = options.PaddingMode == AutoCropPaddingMode.Contain ? Rectangle.Intersect(padded, canvas) : padded;
        var original = TrimSnapshot(image.Frames[0]);
        var bytesPerPixel = PixelFormats.GetBytesPerPixel(image.PixelFormat);
        var changed = image.AutoCrop(analysis, options);
        if (options.AnalyzeWeights)
        {
            FuzzAssert.True(image.Width <= padded.Width && image.Height <= padded.Height && image.Width >= box.Width && image.Height >= box.Height, $"The trimmed canvas of the box {box} is {image.Size}");
            return;
        }

        FuzzAssert.Equal(result != canvas, changed, $"The trim to {result} of the {canvas.Size} canvas reported the wrong change");
        FuzzAssert.Equal(result.Size, image.Size, $"The trimmed canvas of the box {box} with the padding ({options.PaddingX}, {options.PaddingY}) and {options.PaddingMode} is {image.Size}");

        // Inside the canvas, the result is the crop of the padded box
        if (canvas.Contains(padded))
        {
            var cropped = TrimSnapshot(image.Frames[0]);
            for (var y = 0; y < padded.Height; y++)
            {
                var source = original.AsSpan((((padded.Y + y) * canvas.Width) + padded.X) * bytesPerPixel, padded.Width * bytesPerPixel);
                var destination = cropped.AsSpan(y * padded.Width * bytesPerPixel, padded.Width * bytesPerPixel);
                FuzzAssert.True(source.SequenceEqual(destination), $"The row {y} of the trimmed image is not the row of the padded box {padded}");
            }
        }
    }

    private static byte[] TrimSnapshot(ImageFrame frame)
    {
        var bytes = new byte[frame.Width * frame.Height * PixelFormats.GetBytesPerPixel(frame.PixelFormat)];
        frame.CopyPixelBytesTo(bytes);
        return bytes;
    }

    /// <summary>
    /// Reads the samples (R, G, B, A) of every frame and of the poster: the floating-point samples as stored, the others as
    /// 16-bit integers. Returns <see langword="null"/> when a floating-point sample is not finite.
    /// </summary>
    private static List<double[]>? ReadTrimSamples(Image image, bool isFloat)
    {
        var frames = new List<double[]>();
        if (isFloat)
        {
            using var copy = image.Clone();
            foreach (var frame in AllFrames(copy))
            {
                var bytes = TrimSnapshot(frame);
                var half = frame.PixelFormat == PixelFormat.RgbaHalf;
                var samples = new double[frame.Width * frame.Height * 4];
                for (var i = 0; i < samples.Length; i++)
                {
                    samples[i] = half ? (double)BitConverter.ToHalf(bytes, 2 * i) : BitConverter.ToSingle(bytes, 4 * i);
                    if (!double.IsFinite(samples[i]))
                        return null;
                }

                frames.Add(samples);
            }

            return frames;
        }

        using var wide = image.CloneAs<Rgba64>();
        foreach (var frame in AllFrames(wide))
        {
            var bytes = TrimSnapshot(frame);
            var samples = new double[frame.Width * frame.Height * 4];
            for (var i = 0; i < samples.Length; i++)
            {
                samples[i] = BitConverter.ToUInt16(bytes, 2 * i);
            }

            frames.Add(samples);
        }

        return frames;

        static IEnumerable<ImageFrame> AllFrames(Image image) => image.PosterFrame is null ? image.Frames : [.. image.Frames, image.PosterFrame];
    }

    /// <summary>
    /// The union of the trims of the frames, or <see langword="null"/> when every trim is empty: a transcription of
    /// <c>GetImageBoundingBox</c> (targets at the four corners, bounds of 0 when not found) and of <c>TrimImage</c> (crossed
    /// bounds cropped as they are, a crop outside the canvas keeps the frame), on the 16-bit scale.
    /// </summary>
    private static Rectangle? TrimReference(List<double[]> frames, int width, int height, bool isFloat, bool hasAlpha, double fuzz)
    {
        var scale = isFloat ? 65535.0 : 1.0;
        var quantumFuzz = fuzz * 65535.0;
        var combinedFuzz = (quantumFuzz * quantumFuzz) + (quantumFuzz * quantumFuzz);
        Rectangle? union = null;
        foreach (var samples in frames)
        {
            double[] Pixel(int x, int y) => [.. samples.AsSpan(4 * ((y * width) + x), 4).ToArray().Select(value => value * scale)];
            bool Differs(double[] pixel, double[] target) => !IsTrimEquivalent(pixel, target, combinedFuzz, hasAlpha);
            var targets = (Pixel(0, 0), Pixel(width - 1, 0), Pixel(0, height - 1), Pixel(width - 1, height - 1));
            long left = width, top = height, right = width == 1 ? 1 : 0, bottom = height == 1 ? 1 : 0;
            for (var y = 0; y < height; y++)
            {
                var (l, t, r, b) = (left, top, right, bottom);
                for (var x = 0; x < width; x++)
                {
                    var pixel = Pixel(x, y);
                    if (x < l && Differs(pixel, targets.Item1))
                        l = x;
                    if (x > r && Differs(pixel, targets.Item2))
                        r = x;
                    if (y < t && Differs(pixel, targets.Item1))
                        t = y;
                    if (y > b && Differs(pixel, targets.Item3))
                        b = y;
                    if (x < r && y > b && Differs(pixel, targets.Item4))
                        (r, b) = (x, y);
                }

                (left, top, right, bottom) = (Math.Min(left, l), Math.Min(top, t), Math.Max(right, r), Math.Max(bottom, b));
            }

            if (right == 0 || bottom == 0)
                continue;

            var crossed = left > right || top > bottom;
            var crop = crossed ? new Rectangle((int)left, (int)top, (int)right, (int)bottom) : Rectangle.FromLTRB((int)left, (int)top, (int)right + 1, (int)bottom + 1);
            crop = Rectangle.Intersect(crop, new Rectangle(0, 0, width, height));
            if (crop.IsEmpty)
            {
                crop = new Rectangle(0, 0, width, height);
            }

            union = union is { } current ? Rectangle.FromLTRB(Math.Min(current.Left, crop.Left), Math.Min(current.Top, crop.Top), Math.Max(current.Right, crop.Right), Math.Max(current.Bottom, crop.Bottom)) : crop;
        }

        return union;
    }

    /// <summary><c>IsFuzzyEquivalencePixelInfo</c>: both pixels carry the fuzz, compared with a relative tolerance of 1e-12.</summary>
    private static bool IsTrimEquivalent(double[] pixel, double[] target, double fuzz, bool hasAlpha)
    {
        const double Epsilon = 1e-12;
        var colorScale = 1.0;
        var distance = 0.0;
        if (hasAlpha)
        {
            distance = (pixel[3] - target[3]) * (pixel[3] - target[3]);
            if (distance > (fuzz > 0 ? fuzz : Epsilon) * (1 + Epsilon))
                return false;

            colorScale = (1.0 / 65535.0) * pixel[3];
            colorScale *= (1.0 / 65535.0) * target[3];
            if (colorScale <= Epsilon)
                return true;
        }

        distance *= 3.0;
        var threshold = (fuzz > 0 ? 3.0 * fuzz : Epsilon) * (1 + Epsilon);
        for (var channel = 0; channel < 3; channel++)
        {
            var difference = pixel[channel] - target[channel];
            distance += difference * difference * colorScale;
        }

        return distance <= threshold;
    }

    private static IEnumerable<FuzzSeed> GetTrimSeeds()
    {
        // The cases of the unit tests: gray levels 14/255 and 15/255 from the background at a fuzz of 10/255 (the limit is
        // sqrt(2) times the fuzz), a color 30/255 away in one channel at fuzz 15/255 and 12/255 (sqrt(6) times the fuzz),
        // translucent pixels on a transparent background, and a uniform image at fuzz 0
        yield return new FuzzSeed("gray-at-fuzz", (byte[])[10, 0, 2, 4, 4, 0, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 241, 255]);
        yield return new FuzzSeed("gray-beyond-fuzz", (byte[])[10, 0, 2, 4, 4, 0, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255, 240, 255]);
        yield return new FuzzSeed("rgb-root-mean-square", (byte[])[15, 0x10, 1, 3, 3, 0, 255, 255, 255, 255, 255, 255, 225, 255, 255]);
        yield return new FuzzSeed("rgb-beyond-fuzz", (byte[])[12, 0x05, 1, 3, 3, 0, 255, 255, 255, 255, 255, 255, 225, 255, 255]);
        yield return new FuzzSeed("rgba-transparent", (byte[])[10, 0x15, 0, 5, 4, 0, 0, 0, 0, 0, 255, 0, 0, 0, 255, 0, 0, 5, 0, 0, 0, 0, 255, 0, 0, 20]);
        yield return new FuzzSeed("rgba64-uniform", (byte[])[0, 0, 4, 3, 3, 0, 0xE8, 0x03, 0xD0, 0x07, 0xB8, 0x0B, 0xFF, 0xFF]);

        // Several frames and a poster, every format, weights and both padding modes
        yield return new FuzzSeed("frames-poster-weights", (byte[])[20, 0x2F, 0, 9, 7, 0x82, 255, 255, 255, 255, 250, 250, 250, 255, 10, 20, 30, 255]);
        yield return new FuzzSeed("float-contain", (byte[])[8, 0x15, 6, 5, 5, 0, 0, 0, 0xC0, 0x3F, 0, 0, 0xC0, 0x3F, 0, 0, 0xC0, 0x3F, 0, 0, 0x80, 0x3F, 0, 0, 0x80, 0xBE]);
        yield return new FuzzSeed("half-expand", (byte[])[8, 0x05, 7, 6, 4, 1, 0, 0x3E, 0, 0x3E, 0, 0x3E, 0, 0x3C, 0, 0xB4, 0, 0x29, 0, 0x2B, 0, 0x3C]);
        yield return new FuzzSeed("float-nan", (byte[])[8, 0, 6, 1, 1, 0, 0, 0, 0xC0, 0x7F, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0x80, 0x3F]);
        yield return new FuzzSeed("bgr565-gray16-a8", (byte[])[12, 0x3A, 8, 7, 5, 0x81, 0xFF, 0xFF, 0xDE, 0xF7, 0x00, 0x18]);
        yield return new FuzzSeed("la16-rgb48-bgra32", (byte[])[40, 0x1B, 5, 6, 6, 2, 200, 255, 190, 255, 100, 128, 200, 0]);
    }
}
