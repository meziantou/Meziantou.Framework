using Meziantou.Framework.Fuzzing;
using Meziantou.Framework.Imaging.Formats;

namespace Meziantou.Framework.Imaging.Fuzz;

/// <summary>
/// The PSD, DNG and Cineon encoders, and the color reduction of the PNG encoder. The input is a byte of settings, then a small image (<see cref="CreateImage"/>). An
/// encoder must reject what its format cannot store with an <see cref="UnsupportedImageFeatureException"/> (several frames,
/// transparency for DNG and Cineon, the samples DNG cannot store, a depth reduction Cineon is not allowed), write any other
/// image deterministically, and the decoders must read back the image: the same pixels for PSD (the colors of the pixels
/// that are not fully opaque are blended over white, so only their transparency is compared), the same stored samples for
/// DNG (<see cref="DngRawImage"/>), the same code values for Cineon. The palette of a PNG file has at most
/// <see cref="QuantizeOptions.MaxColors"/> colors, and an image that has no more keeps its pixels.
/// </summary>
public static partial class ImagingFuzzTargets
{
    [FuzzTarget("imaging-psd-encoder")]
    [FuzzSeedSource(nameof(GetPsdEncoderSeeds))]
    [FuzzDictionary(nameof(Tokens))]
    internal static void PsdEncoderTarget(byte settings, ReadOnlySpan<byte> data)
    {
        using var image = CreateImage(ref data, maxSide: 12);
        var encoder = new PsdEncoder
        {
            Compression = (settings & 1) == 0 ? PsdCompression.RunLength : PsdCompression.None,
            LargeDocument = (settings & 2) != 0,
            MetadataHandling = MetadataHandling.Strip,
        };

        byte[]? encoded = null;
        var saved = Catch(() => encoded = Save(image, encoder));
        if (image.Frames.Count > 1 || image.PosterFrame is not null)
        {
            FuzzAssert.True(saved.Exception is UnsupportedImageFeatureException, "An animated image is saved as a PSD file");
            return;
        }

        FuzzAssert.True(encoded is not null, "The PSD encoder rejects an image: " + saved.Exception?.Message);
        FuzzAssert.True(encoded.AsSpan().SequenceEqual(Save(image, encoder)), "The PSD encoder is not deterministic");
        using var decoded = Image.Load(encoded);
        FuzzAssert.Equal(image.Size, decoded.Size, "The size of the PSD file");
        using var widened = Widen(image);
        if (PixelFormats.IsFloatingPoint(image.PixelFormat))
        {
            using var expected = widened.CloneAs<RgbaFloat>();
            using var actual = decoded.CloneAs<RgbaFloat>();
            for (var i = 0; i < image.Width * image.Height; i++)
            {
                var e = expected.Frames[0][i % image.Width, i / image.Width];
                var a = actual.Frames[0][i % image.Width, i / image.Width];
                FuzzAssert.True(SameFloat(e.A, a.A), "The PSD file stores another transparency");
                if (e.A == 1f)
                {
                    FuzzAssert.True(SameFloat(e.R, a.R) && SameFloat(e.G, a.G) && SameFloat(e.B, a.B), "The PSD file stores other colors");
                }
            }

            return;
        }

        using (var expected = widened.CloneAs<Rgba64>())
        using (var actual = decoded.CloneAs<Rgba64>())
        {
            for (var i = 0; i < image.Width * image.Height; i++)
            {
                var e = expected.Frames[0][i % image.Width, i / image.Width];
                var a = actual.Frames[0][i % image.Width, i / image.Width];
                FuzzAssert.Equal(e.A, a.A, "The transparency of the PSD file");
                if (e.A == ushort.MaxValue)
                {
                    FuzzAssert.Equal(e, a, "The colors of the PSD file");
                }
            }
        }
    }

    [FuzzTarget("imaging-png-color-reduction")]
    [FuzzSeedSource(nameof(GetPngColorReductionSeeds))]
    [FuzzDictionary(nameof(Tokens))]
    internal static void PngColorReductionTarget(byte maxColorsByte, byte settings, ReadOnlySpan<byte> data)
    {
        using var image = CreateImage(ref data, maxSide: 24);
        var maxColors = 2 + (maxColorsByte % 255);
        var encoder = new PngEncoder
        {
            PixelLayout = PngPixelLayout.Indexed,
            AllowColorReduction = true,
            Quantization = new QuantizeOptions { MaxColors = maxColors, Dithering = GifDitheringModes[settings & 3] },
            Effort = (settings >> 2) % 10,
            Interlaced = (settings & 0x80) != 0,
            MetadataHandling = MetadataHandling.Strip,
        };

        byte[]? encoded = null;
        var saved = Catch(() => encoded = Save(image, encoder));
        if (encoded is null)
        {
            // Floating-point samples outside [0, 1], or without conversion
            FuzzAssert.True(saved.Exception is UnsupportedImageFeatureException && PixelFormats.IsFloatingPoint(image.PixelFormat), "The PNG encoder rejects an image: " + saved.Exception);
            return;
        }

        FuzzAssert.True(encoded.AsSpan().SequenceEqual(Save(image, encoder)), "The PNG encoder is not deterministic");
        var palette = encoded.AsSpan().IndexOf("PLTE"u8);
        FuzzAssert.True(palette > 0 && System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(encoded.AsSpan(palette - 4)) <= maxColors * 3, $"The palette has more than {maxColors} colors");
        using var decoded = Image.Load<Rgba32>(encoded);
        FuzzAssert.True(decoded.Size == image.Size && decoded.Frames.Count == image.Frames.Count, "The PNG file has another geometry");
        if (PixelFormats.IsFloatingPoint(image.PixelFormat) || PixelFormats.GetBitsPerComponent(image.PixelFormat) == 16)
            return;

        using var expected = image.CloneAs<Rgba32>();
        var colors = new HashSet<Rgba32>();
        var pixels = new Rgba32[image.Width * image.Height];
        for (var i = expected.PosterFrame is null ? 0 : -1; i < expected.Frames.Count; i++)
        {
            (i < 0 ? expected.PosterFrame! : expected.Frames[i]).CopyPixelDataTo(pixels);
            colors.UnionWith(pixels);
        }

        for (var i = 0; i < expected.Frames.Count && colors.Count <= maxColors; i++)
        {
            FuzzAssert.True(GetRgbaBytes(expected.Frames[i]).AsSpan().SequenceEqual(GetRgbaBytes(decoded.Frames[i])), "The pixels of an image whose colors fit the palette change");
        }
    }

    /// <summary>
    /// The PNG files of rendered pages, whose layout, filters and level follow the pixels: the pixels are stored exactly, and the
    /// file is deterministic. A page is made of a pattern of pixels repeated with offsets, so that it has blank and repeated
    /// rows, and enough rows for the sample that chooses the layout. Its first half can be gray: the colors of the other one count.
    /// The narrowest layout stores the same pixels.
    /// </summary>
    [FuzzTarget("imaging-png-screen-content")]
    [FuzzSeedSource(nameof(GetPngScreenContentSeeds))]
    internal static void PngScreenContentTarget(byte widthByte, ushort heightWord, byte settings, ReadOnlySpan<byte> data)
    {
        var width = 1 + (widthByte % 96);
        var height = 1 + (heightWord % 900);
        var opaque = (settings & 1) != 0;
        var gray = (settings & 2) != 0;
        var continuous = (settings & 4) != 0;
        var blankRows = (settings >> 3) & 7;
        var grayTop = (settings & 0x40) != 0;
        var pixels = new byte[width * height * 4];
        pixels.AsSpan().Fill(byte.MaxValue);
        for (var y = 0; y < height && data.Length >= 4; y++)
        {
            if (y % 8 < blankRows)
                continue;

            for (var x = 0; x < width; x++)
            {
                var pixel = pixels.AsSpan(((y * width) + x) * 4, 4);
                var source = data.Slice((x + (y * 3)) % (data.Length / 4) * 4, 4);
                for (var i = 0; i < 4; i++)
                {
                    pixel[i] = (byte)(source[(gray || (grayTop && y < height / 2)) && i < 3 ? 0 : i] + (continuous ? (x * 2) + y : 0));
                }

                if (opaque)
                {
                    pixel[3] = byte.MaxValue;
                }
            }
        }

        using var image = Image.ImportPixelBytes<Rgba32>(pixels, width, height);
        var encoder = new PngEncoder { ScreenContent = true, Interlaced = (settings & 0x80) != 0 };
        var encoded = Save(image, encoder);
        FuzzAssert.True(encoded.AsSpan().SequenceEqual(Save(image, encoder)), "The PNG encoder is not deterministic");
        CheckPixels(encoded, pixels, image.Size);
        CheckPixels(Save(image, new PngEncoder { PixelLayout = PngPixelLayout.Narrowest, Effort = 1, Interlaced = encoder.Interlaced }), pixels, image.Size);

        static void CheckPixels(byte[] encoded, byte[] pixels, Size size)
        {
            using var decoded = Image.Load<Rgba32>(encoded);
            FuzzAssert.Equal(size, decoded.Size, "The size of the PNG file");
            FuzzAssert.True(GetRgbaBytes(decoded.Frames[0]).AsSpan().SequenceEqual(pixels), "The PNG file stores other pixels");
        }
    }

    /// <summary>
    /// The PNG files of photographs, whose filters and zlib strategy follow a sample of the pixels, and that the effort 9 searches
    /// in another way than drawings: the pixels are stored exactly, the file is deterministic, and the effort 9 is not larger
    /// than the default one. An image is made of slopes, noise and a pattern of bytes, so that it is large enough to be sampled, and its
    /// first half can be gray.
    /// </summary>
    [FuzzTarget("imaging-png-photograph")]
    [FuzzSeedSource(nameof(GetPngPhotographSeeds))]
    internal static void PngPhotographTarget(byte widthByte, byte heightByte, byte format, byte effortByte, byte noise, byte noisyPart, ReadOnlySpan<byte> data)
    {
        var width = 1 + (widthByte * 2);
        var height = 1 + heightByte;
        var pixelFormat = (format % 5) switch
        {
            0 => PixelFormat.Rgb24,
            1 => PixelFormat.Rgba32,
            2 => PixelFormat.Gray8,
            3 => PixelFormat.Rgb48,
            _ => PixelFormat.La16,
        };
        var bytesPerPixel = PixelFormats.GetBytesPerPixel(pixelFormat);
        var rowLength = width * bytesPerPixel;
        var pixels = new byte[rowLength * height];
        var state = 2463534242u;
        for (var i = 0; i < pixels.Length; i++)
        {
            state ^= state << 13;
            state ^= state >> 17;
            state ^= state << 5;
            var (x, y) = (i % rowLength, i / rowLength);
            var isNoisy = (x ^ (y * 3)) % 256 <= noisyPart;
            pixels[i] = (byte)((x / 7) + (y / 3) + (data.IsEmpty ? 0 : data[(i / 5) % data.Length]) + (isNoisy ? (int)(state % (noise + 1u)) : 0));
        }

        if ((format & 0x20) != 0 && !PixelFormats.IsGrayscale(pixelFormat))
        {
            // The first half is gray
            var sampleLength = PixelFormats.GetBitsPerComponent(pixelFormat) / 8;
            for (var i = 0; i < rowLength * (height / 2); i += bytesPerPixel)
            {
                var gray = pixels.AsSpan(i, sampleLength);
                gray.CopyTo(pixels.AsSpan(i + sampleLength));
                gray.CopyTo(pixels.AsSpan(i + (2 * sampleLength)));
            }
        }

        using var image = pixelFormat switch
        {
            PixelFormat.Rgb24 => (Image)Image.ImportPixelBytes<Rgb24>(pixels, width, height),
            PixelFormat.Rgba32 => Image.ImportPixelBytes<Rgba32>(pixels, width, height),
            PixelFormat.Gray8 => Image.ImportPixelBytes<Gray8>(pixels, width, height),
            PixelFormat.Rgb48 => Image.ImportPixelBytes<Rgb48>(pixels, width, height),
            _ => Image.ImportPixelBytes<La16>(pixels, width, height),
        };
        var effort = effortByte % 10;
        var encoder = new PngEncoder { Effort = effort, Interlaced = (format & 0x80) != 0, PixelLayout = (format & 0x40) != 0 ? PngPixelLayout.Narrowest : PngPixelLayout.Auto };
        var encoded = Save(image, encoder);
        FuzzAssert.True(encoded.AsSpan().SequenceEqual(Save(image, encoder)), "The PNG encoder is not deterministic");
        if (effort == 9)
        {
            FuzzAssert.True(encoded.Length <= Save(image, new PngEncoder { Interlaced = encoder.Interlaced }).Length, "The effort 9 writes a larger file than the default effort");
        }

        using var decoded = Image.Load(encoded);
        FuzzAssert.Equal(image.Size, decoded.Size, "The size of the PNG file");
        using var expected = image.CloneAs<Rgba64>();
        using var actual = decoded.CloneAs<Rgba64>();
        var expectedPixels = new Rgba64[width * height];
        var actualPixels = new Rgba64[width * height];
        expected.Frames[0].CopyPixelDataTo(expectedPixels);
        actual.Frames[0].CopyPixelDataTo(actualPixels);
        FuzzAssert.True(actualPixels.AsSpan().SequenceEqual(expectedPixels), "The PNG file stores other pixels");
    }

    private static IEnumerable<(string Name, byte[] Data)> GetPngPhotographSeeds()
    {
        // Width, height, pixel format and options, effort, noise, noisy part of the image, then a pattern
        yield return ("rgb-noisy", [100, 120, 0, 5, 40, 255]);
        yield return ("rgb-noisy-smallest", [70, 90, 0, 9, 40, 255]);
        yield return ("rgb-smooth-smallest", [70, 90, 0, 9, 3, 255]);
        yield return ("rgb-partly-noisy", [100, 120, 0, 5, 90, 80]);
        yield return ("rgba-noisy-fast", [100, 90, 1, 1, 60, 255]);
        yield return ("rgba-smallest", [50, 60, 1, 9, 60, 255]);
        yield return ("gray-noisy", [200, 200, 2, 5, 30, 255]);
        yield return ("rgb48-interlaced", [60, 90, 0x83, 5, 30, 255]);
        yield return ("gray-alpha-narrowest", [150, 130, 0x44, 7, 30, 255]);
        yield return ("pattern", [90, 120, 0, 5, 0, 0, 1, 90, 200, 13, 54, 250, 8]);
        yield return ("rgba-gray-then-color", [70, 90, 0x6A, 1, 60, 255]);
        yield return ("rgb48-gray-then-color", [70, 90, 0x2B, 9, 60, 255]);
        yield return ("one-pixel", [0, 0, 0, 9, 0, 0]);
    }

    private static IEnumerable<(string Name, byte[] Data)> GetPngScreenContentSeeds()
    {
        // Width, height (two bytes), settings, then the pattern of pixels
        yield return ("blank", [40, 30, 0, 1]);
        yield return ("gray-text", [90, 200, 1, 0x23, 0, 0, 0, 0, 90, 0, 0, 0, 255, 0, 0, 0, 200, 0, 0, 0, 255, 0, 0, 0]);
        yield return ("two-levels", [17, 50, 0, 0x23, 0, 0, 0, 0, 255, 0, 0, 0, 0, 0, 0, 0]);
        yield return ("palette", [90, 200, 1, 0x21, 0, 0, 200, 0, 90, 20, 7, 0, 255, 255, 255, 0, 200, 0, 30, 0]);
        yield return ("gradient", [90, 90, 2, 5, 10, 20, 30, 0, 12, 22, 32, 0]);
        yield return ("many-colors", [95, 131, 3, 0x25, 0, 0, 0, 0, 250, 10, 40, 0, 20, 200, 90, 0, 130, 60, 220, 0]);
        yield return ("transparent", [60, 120, 1, 0x24, 0, 0, 0, 0, 0, 0, 0, 90, 10, 20, 30, 255]);
        yield return ("interlaced", [33, 40, 0, 0x85, 1, 2, 3, 0, 9, 90, 200, 0]);
        yield return ("gray-then-color", [95, 131, 0, 0x44, 0, 9, 40, 0, 250, 10, 40, 30, 20, 200, 90, 90, 130, 60, 220, 120]);
        yield return ("one-pixel", [0, 0, 0, 0, 1, 2, 3, 4]);
    }

    [FuzzTarget("imaging-dng-encoder")]
    [FuzzSeedSource(nameof(GetDngEncoderSeeds))]
    [FuzzDictionary(nameof(Tokens))]
    internal static void DngEncoderTarget(byte settings, ReadOnlySpan<byte> data)
    {
        using var image = CreateImage(ref data, maxSide: 12);
        var encoder = new DngEncoder
        {
            Compression = (settings & 3) switch
            {
                0 => null,
                1 => DngCompression.None,
                2 => DngCompression.LosslessJpeg,
                _ => DngCompression.Deflate,
            },
            TileSize = ((settings >> 2) & 3) switch
            {
                0 => null,
                1 => 16,
                _ => 32,
            },
            MetadataHandling = MetadataHandling.Strip,
        };

        byte[]? encoded = null;
        var saved = Catch(() => encoded = Save(image, encoder));
        if (encoded is null)
        {
            // Several frames, transparency, samples that are not linear values, a compression of other samples
            FuzzAssert.True(saved.Exception is UnsupportedImageFeatureException, "The DNG encoder fails: " + saved.Exception?.Message);
            return;
        }

        FuzzAssert.True(image.Frames.Count == 1 && image.PosterFrame is null, "An animated image is saved as a DNG file");
        FuzzAssert.True(encoded.AsSpan().SequenceEqual(Save(image, encoder)), "The DNG encoder is not deterministic");
        using var decoded = Image.Load(encoded);
        FuzzAssert.Equal(image.Size, decoded.Size, "The size of the DNG file");

        // The stored samples are those of the image: gray, or red, green and blue, at the depth of the pixel format
        using var raw = DngRawImage.Load(encoded);
        using var widened = Widen(image);
        var isGray = PixelFormats.IsGrayscale(widened.PixelFormat);
        var samples = isGray ? 1 : 3;
        FuzzAssert.Equal(samples, raw.SamplesPerPixel, "The samples of a pixel of the DNG file");
        using var floats = widened.CloneAs<RgbaFloat>();
        var isFloat = PixelFormats.IsFloatingPoint(image.PixelFormat);
        var max = isFloat ? 1f : Is16Bit(widened.PixelFormat) ? 65535f : 255f;
        var row = new float[image.Width * samples];
        for (var y = 0; y < image.Height; y++)
        {
            raw.CopyStoredRow(y, row);
            for (var x = 0; x < image.Width; x++)
            {
                var pixel = floats.Frames[0][x, y];
                float[] expected = isGray ? [pixel.R] : [pixel.R, pixel.G, pixel.B];
                for (var c = 0; c < samples; c++)
                {
                    var value = isFloat ? expected[c] : MathF.Round(expected[c] * max, MidpointRounding.AwayFromZero);
                    FuzzAssert.True(value == row[(x * samples) + c], "The DNG file stores other samples");
                }
            }
        }
    }

    [FuzzTarget("imaging-cineon-encoder")]
    [FuzzSeedSource(nameof(GetCineonEncoderSeeds))]
    [FuzzDictionary(nameof(Tokens))]
    internal static void CineonEncoderTarget(byte settings, ReadOnlySpan<byte> data)
    {
        using var image = CreateImage(ref data, maxSide: 12);
        var encoder = new CineonEncoder
        {
            BitDepth = (settings & 3) switch
            {
                0 => null,
                1 => 8,
                2 => 10,
                _ => 16,
            },
            AllowBitDepthReduction = (settings & 4) != 0,
            MetadataHandling = MetadataHandling.Strip,
        };

        byte[]? encoded = null;
        var saved = Catch(() => encoded = Save(image, encoder));
        if (encoded is null)
        {
            // Several frames, transparency, a depth reduction that is not allowed, floating-point pixels without conversion
            FuzzAssert.True(saved.Exception is UnsupportedImageFeatureException, "The Cineon encoder fails: " + saved.Exception?.Message);
            return;
        }

        FuzzAssert.True(image.Frames.Count == 1 && image.PosterFrame is null && !PixelFormats.IsFloatingPoint(image.PixelFormat), "The Cineon encoder writes an image it cannot store");
        FuzzAssert.True(encoded.AsSpan().SequenceEqual(Save(image, encoder)), "The Cineon encoder is not deterministic");
        using var decoded = Image.Load(encoded);
        FuzzAssert.Equal(image.Size, decoded.Size, "The size of the Cineon file");

        // The code values hold the samples when they have at least their bits
        using var widened = Widen(image);
        var sourceBits = Is16Bit(widened.PixelFormat) ? 16 : 8;
        var bits = encoder.BitDepth ?? (sourceBits == 8 ? 10 : 16);
        if (bits < sourceBits)
            return;

        var isGray = PixelFormats.IsGrayscale(widened.PixelFormat);
        using var expected = sourceBits == 8 ? (Image)widened.CloneAs<Rgba32>() : widened.CloneAs<Rgba64>();
        using var actual = sourceBits == 8 ? (Image)decoded.CloneAs<Rgba32>() : decoded.CloneAs<Rgba64>();
        var e = GetBytes8Or16(expected);
        var a = GetBytes8Or16(actual);
        var stride = sourceBits == 8 ? 4 : 8;
        var componentBytes = sourceBits / 8;
        for (var i = 0; i < image.Width * image.Height; i++)
        {
            // A gray image is compared on its gray level
            var length = (isGray ? 1 : 3) * componentBytes;
            FuzzAssert.True(e.AsSpan(i * stride, length).SequenceEqual(a.AsSpan(i * stride, length)), "The Cineon file stores other samples");
        }
    }

    /// <summary>
    /// Gets a copy of an image in the format the encoders receive it: 5/6/5-bit pixels are widened to 8 bits, and an alpha
    /// mask is black gray with alpha (they store gray with alpha).
    /// </summary>
    private static Image Widen(Image image) => image.PixelFormat switch
    {
        PixelFormat.Bgr565 => image.CloneAs<Rgb24>(),
        PixelFormat.A8 => image.CloneAs<La16>(),
        _ => image.CloneAs(image.PixelFormat, options: null),
    };

    private static bool Is16Bit(PixelFormat format) => format is PixelFormat.Gray16 or PixelFormat.La32 or PixelFormat.Rgb48 or PixelFormat.Rgba64;

    private static bool SameFloat(float expected, float actual) => expected.Equals(actual) || (float.IsNaN(expected) && float.IsNaN(actual));

    private static byte[] GetBytes8Or16(Image image)
    {
        var bytes = new byte[image.Width * image.Height * PixelFormats.GetBytesPerPixel(image.PixelFormat)];
        image.Frames[0].CopyPixelBytesTo(bytes);
        return bytes;
    }

    private static IEnumerable<(string Name, byte[] Data)> GetPngColorReductionSeeds()
    {
        // More colors than the palette and fewer, 8-bit and 16-bit, with alpha, animated, interlaced, and the effort that compresses the candidates
        yield return ("gradient-16-colors", [14, 0x14, 1, 23, 15, 0, 10, 40, 90, 20, 60, 130, 30, 80, 170, 45, 100, 210, 60, 120, 250]);
        yield return ("gradient-effort-9", [14, 0x24, 1, 23, 15, 0, 10, 40, 90, 20, 60, 130, 30, 80, 170, 45, 100, 210, 60, 120, 250]);
        yield return ("two-colors-dithered", [0, 0x15, 0, 16, 16, 0, 10, 20, 30, 255, 40, 50, 60, 0, 70, 80, 90, 255, 100, 110, 120, 10]);
        yield return ("colors-that-fit", [254, 0x94, 0, 5, 5, 0, 10, 20, 30, 255, 40, 50, 60, 0]);
        yield return ("sixteen-bits", [7, 0x14, 3, 16, 16, 0, 1, 2, 3, 90, 80, 70, 200, 10, 30, 7, 9, 250, 128, 64, 32]);
        yield return ("animation", [4, 0x14, 0, 12, 10, 2, 5, 15, 25, 255, 35, 45, 55, 255, 65, 75, 85, 0]);
    }

    private static IEnumerable<(string Name, byte[] Data)> GetPsdEncoderSeeds()
    {
        // Settings, format, width, height, frames, then the pixels: RGBA with transparency, gray, 16-bit RGB, floats, a PSB file
        yield return ("rgba-rle", [0, 0, 5, 3, 0, 10, 20, 30, 128, 200, 100, 50, 255, 0, 0, 0, 0]);
        yield return ("gray-raw", [1, 2, 7, 2, 0, 0, 64, 128, 255]);
        yield return ("rgb48-psb", [2, 11, 3, 3, 0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12]);
        yield return ("float", [0, 6, 2, 2, 0, 0, 0, 0x80, 0x3F, 0, 0, 0, 0x3F]);
        yield return ("la16", [0, 5, 4, 4, 0, 90, 100, 30, 255]);
        yield return ("animated", [0, 0, 2, 2, 2, 1, 2, 3, 4]);
    }

    private static IEnumerable<(string Name, byte[] Data)> GetDngEncoderSeeds()
    {
        // Settings (compression, tiles), format, width, height, frames, then the pixels
        yield return ("rgb-ljpeg", [0, 1, 9, 5, 0, 10, 20, 30, 40, 50, 60]);
        yield return ("rgb-tiles", [5, 1, 12, 12, 0, 1, 2, 3, 4, 5, 6, 7]);
        yield return ("gray16", [1, 3, 4, 3, 0, 0x34, 0x12, 0xFF, 0xFF, 0, 0]);
        yield return ("float-deflate", [3, 6, 2, 2, 0, 0, 0, 0x80, 0x3F, 0, 0, 0x80, 0x3F]);
        yield return ("float-negative", [0, 6, 1, 1, 0, 0, 0, 0x80, 0xBF]);
        yield return ("transparent", [0, 0, 2, 2, 0, 10, 20, 30, 40]);
    }

    private static IEnumerable<(string Name, byte[] Data)> GetCineonEncoderSeeds()
    {
        // Settings (depth, reduction), format, width, height, frames, then the pixels
        yield return ("rgb10", [0, 1, 7, 3, 0, 0, 64, 128, 192, 255]);
        yield return ("gray10", [2, 2, 5, 1, 0, 1, 2, 3, 4, 5]);
        yield return ("rgb16", [3, 11, 3, 2, 0, 0x34, 0x12, 0xFF, 0xFF]);
        yield return ("reduced", [6, 4, 2, 2, 0, 0x34, 0x12, 0xFF, 0x7F, 0, 0, 0xFF, 0xFF]);
        yield return ("eight-bits", [1, 0, 3, 3, 0, 255]);
    }
}
