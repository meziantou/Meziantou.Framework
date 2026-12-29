using Meziantou.Framework.Fuzzing;
using Meziantou.Framework.Imaging.Internals;

namespace Meziantou.Framework.Imaging.Fuzz;

public static partial class ImagingFuzzTargets
{
    private static readonly ResamplingFilter[] ResizeFilters =
    [
        ResamplingFilter.Bilinear, ResamplingFilter.Bicubic, ResamplingFilter.Lanczos3, ResamplingFilter.Box, ResamplingFilter.Hermite,
    ];

    /// <summary>
    /// <see cref="ImageProcessingExtensions.Resize(Image, ResizeOptions, CancellationToken)"/> of opaque 8-bit images, whose
    /// kernels (gray, 3-sample and 4-sample pixels, each with vector loops of several widths and their tails) must agree: a
    /// byte of filter, a byte of source width and one of height (1 to 96), a byte of output width and one of height (1 to
    /// 96), then the samples of three gray planes, repeated when the input is shorter. Each plane is resized as a
    /// <see cref="Gray8"/> image and as one channel of an <see cref="Rgb24"/> and an opaque <see cref="Rgba32"/> image: the
    /// channels filter independently, so every sample must match its gray resize, and the alpha must stay opaque.
    /// </summary>
    [FuzzTarget("imaging-resize")]
    [FuzzSeedSource(nameof(GetResizeSeeds))]
    [FuzzDictionary(nameof(Tokens))]
    internal static void ResizeTarget(byte filterByte, byte widthByte, byte heightByte, byte outputWidthByte, byte outputHeightByte, ReadOnlySpan<byte> data)
    {
        var filter = ResizeFilters[filterByte % ResizeFilters.Length];
        var width = 1 + (widthByte % 96);
        var height = 1 + (heightByte % 96);
        var outputWidth = 1 + (outputWidthByte % 96);
        var outputHeight = 1 + (outputHeightByte % 96);
        var count = width * height;
        var planes = new byte[3][];
        for (var c = 0; c < 3; c++)
        {
            planes[c] = new byte[count];
            for (var i = 0; i < count && !data.IsEmpty; i++)
            {
                planes[c][i] = data[((c * count) + i) % data.Length];
            }
        }

        var rgb = new byte[count * 3];
        var rgba = new byte[count * 4];
        for (var i = 0; i < count; i++)
        {
            for (var c = 0; c < 3; c++)
            {
                rgb[(i * 3) + c] = planes[c][i];
                rgba[(i * 4) + c] = planes[c][i];
            }

            rgba[(i * 4) + 3] = byte.MaxValue;
        }

        var options = new ResizeOptions(outputWidth, outputHeight) { Mode = ResizeMode.Stretch, Filter = filter };
        var outputCount = outputWidth * outputHeight;
        var resizedRgb = Resize<Rgb24>(rgb, width, height, options, outputCount * 3);
        var resizedRgba = Resize<Rgba32>(rgba, width, height, options, outputCount * 4);
        for (var c = 0; c < 3; c++)
        {
            var gray = Resize<Gray8>(planes[c], width, height, options, outputCount);
            for (var i = 0; i < outputCount; i++)
            {
                FuzzAssert.Equal(gray[i], resizedRgb[(i * 3) + c], $"Rgb24 channel {c} of output pixel {i} differs from its gray resize");
                FuzzAssert.Equal(gray[i], resizedRgba[(i * 4) + c], $"Rgba32 channel {c} of output pixel {i} differs from its gray resize");
            }
        }

        for (var i = 0; i < outputCount; i++)
        {
            FuzzAssert.Equal(byte.MaxValue, resizedRgba[(i * 4) + 3], $"The alpha of output pixel {i} is not opaque");
        }

        static byte[] Resize<TPixel>(byte[] pixels, int width, int height, ResizeOptions options, int outputLength)
            where TPixel : unmanaged
        {
            using var image = Image.ImportPixelBytes<TPixel>(pixels, width, height);
            image.Resize(options);
            FuzzAssert.Equal(options.Size.Width, image.Width, "Output width");
            FuzzAssert.Equal(options.Size.Height, image.Height, "Output height");
            var result = new byte[outputLength];
            image.Frames[0].CopyPixelBytesTo(result);
            return result;
        }
    }

    /// <summary>
    /// <see cref="ImageProcessingExtensions.Resize(Image, ResizeOptions, CancellationToken)"/> of translucent 8-bit images: the
    /// vector loops, and the single-precision path of the weights whose sums are exact (<see cref="DyadicResampler"/>), must
    /// give the samples of the scalar loops in double precision. A byte of filter, a byte of source width and one of height (1
    /// to 64), a byte for each output size (a ratio below 128: a double, a half, a quadruple or a quarter, otherwise 1 to 96),
    /// then the samples of the pixels, repeated when the input is shorter.
    /// </summary>
    [FuzzTarget("imaging-resize-translucent")]
    [FuzzSeedSource(nameof(GetResizeTranslucentSeeds))]
    [FuzzDictionary(nameof(Tokens))]
    internal static void ResizeTranslucentTarget(byte filterByte, byte widthByte, byte heightByte, byte outputWidthByte, byte outputHeightByte, ReadOnlySpan<byte> data)
    {
        var filter = ResizeFilters[filterByte % ResizeFilters.Length];
        var width = 1 + (widthByte % 64);
        var height = 1 + (heightByte % 64);
        var options = new ResizeOptions(GetOutputLength(width, outputWidthByte), GetOutputLength(height, outputHeightByte)) { Mode = ResizeMode.Stretch, Filter = filter };
        var pixels = new byte[width * height * 4];
        for (var i = 0; i < pixels.Length && !data.IsEmpty; i++)
        {
            pixels[i] = data[i % data.Length];
        }

        var expected = Resize(forceScalar: true);
        var actual = Resize(forceScalar: false);
        for (var i = 0; i < expected.Length; i++)
        {
            FuzzAssert.Equal(expected[i], actual[i], $"Sample {i % 4} of output pixel {i / 4} differs from the scalar resize");
        }

        static int GetOutputLength(int length, byte value) => value >= 128 ? 1 + (value % 96) : (value % 4) switch
        {
            0 => length * 2,
            1 => Math.Max(length / 2, 1),
            2 => length * 4,
            _ => Math.Max(length / 4, 1),
        };

        byte[] Resize(bool forceScalar)
        {
            using var image = Image.ImportPixelBytes<Rgba32>(pixels, width, height);
            Resampler.TestForceScalar = forceScalar;
            try
            {
                image.Resize(options);
            }
            finally
            {
                Resampler.TestForceScalar = false;
            }

            var result = new byte[options.Size.Width * options.Size.Height * 4];
            image.Frames[0].CopyPixelBytesTo(result);
            return result;
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetResizeTranslucentSeeds()
    {
        yield return ("bilinear-2x", [0, 36, 21, 0, 0, 10, 200, 30, 128, 255, 0, 7, 64, 90, 91, 92, 0]);
        yield return ("box-half", [3, 31, 63, 1, 1, 1, 2, 3, 77, 254, 255, 253, 77, 128, 127, 0, 77]);
        yield return ("bilinear-double-and-half", [0, 17, 33, 0, 1, 255, 255, 255, 1, 0, 0, 0, 2, 9, 8, 7, 0]);
        yield return ("box-quarter", [3, 63, 47, 3, 3, 9, 90, 200, 255, 200, 90, 9, 0]);
        yield return ("bilinear-4x", [0, 8, 5, 2, 2, 20, 40, 60, 80, 100, 120, 140, 160]);
        yield return ("bicubic-any-size", [1, 40, 30, 200, 150, 5, 250, 128, 33, 66, 99, 132, 165]);
        yield return ("single-pixel", [0, 0, 0, 0, 0, 200, 100, 50, 3]);
    }

    private static IEnumerable<(string Name, byte[] Data)> GetResizeSeeds()
    {
        // The sizes of the unit tests of the kernels: a 2x downscale (8 bicubic taps), strong downscales (long windows: 8-, 4-
        // and 2-tap blocks), upscales, single pixels, and widths around the 32-, 16- and 8-sample loops of the vertical pass
        yield return ("bicubic-2x", [1, 63, 31, 31, 15, 0, 255, 17, 128, 64, 200, 3, 99]);
        yield return ("lanczos-strong-downscale", [2, 95, 40, 2, 3, 255, 0, 255, 0, 30, 220]);
        yield return ("bilinear-upscale", [0, 4, 3, 95, 70, 10, 250, 40, 90]);
        yield return ("single-pixel", [1, 0, 0, 0, 0, 77]);
        yield return ("box-37-to-11", [3, 36, 36, 10, 10, 1, 2, 3, 4, 5, 6, 7, 8, 9, 250, 251, 252]);
        yield return ("hermite-wide", [4, 95, 1, 32, 1, 0, 255]);
        yield return ("bicubic-1000-to-9-like", [1, 95, 5, 8, 4, 255, 255, 0, 0, 128]);
    }
}
