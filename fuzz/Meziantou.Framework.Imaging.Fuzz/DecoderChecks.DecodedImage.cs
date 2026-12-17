using System.Globalization;
using System.Text;
using Meziantou.Framework.Fuzzing;
using Meziantou.Framework.Imaging.Formats;

namespace Meziantou.Framework.Imaging.Fuzz;

/// <summary>
/// The decoded image, whatever metadata and geometry the input declared:
/// <list type="bullet">
/// <item><description>a color JPEG file loaded as <see cref="Rgba32"/> has the samples of its <see cref="Rgb24"/> load with an opaque alpha;</description></item>
/// <item><description>it is written again in its format (PNG, GIF, else JPEG), with its metadata when the encoder can keep them,
/// to a file that decodes to its geometry (to its pixels for PNG);</description></item>
/// <item><description>a lossless encoder, chosen by the variant among the 12 encoders that have a lossless mode and their
/// options, gives back the pixels of a corner of the first frame; the TIFF encoder writes the same file with one worker and
/// with several;</description></item>
/// <item><description>the lossy HEIC, AVIF and JPEG XL encoders write a corner of the first frame to a file of its geometry;</description></item>
/// <item><description>the processing operations (orientation, resize, rotation, flip, crop, the neighborhood and selection
/// filters, linear-light filtering, percentiles, the auto-crop, a 3D table, the color reduction, the conversion to gray) keep
/// the geometries and the pixel formats they document, and the percentiles of 8-bit and single-precision samples are those of
/// the same samples widened to 16 bits.</description></item>
/// </list>
/// A documented exception of one of these checks ends it without failing (an encoder that refuses the metadata or the pixels, a
/// size that the processing makes exceed the limits).
/// </summary>
internal static partial class DecoderChecks
{
    // A 3D table of 3 points per axis whose colors are a nonlinear function of the lattice point
    private static readonly CubeLut Lut = CreateLut();

    private static void CheckDecodedImage(byte[] input, ImageFormat detected, DecodedSummary decoded)
    {
        var variant = GetVariant(input);
        using var image = Image.Load(input, DecodeOptions);
        if (detected == ImageFormat.Jpeg)
        {
            Tolerate(() => CheckJpegRgba(input, image));
        }

        Tolerate(() => CheckReencoding(image, detected, decoded, variant));
        Tolerate(() => CheckLosslessRoundTrip(image, variant));
        switch (variant % 12)
        {
            case 6:
                Tolerate(() => CheckLossyJpegXl(image, variant));
                break;
            case 10:
                Tolerate(() => CheckLossyAvif(image, variant));
                break;
            case 11:
                Tolerate(() => CheckLossyHeic(image, variant));
                break;
        }

        Tolerate(() => CheckProcessing(image, variant));
    }

    /// <summary>A color JPEG file loaded as <see cref="Rgba32"/> has the samples of its <see cref="Rgb24"/> load with an opaque alpha.</summary>
    private static void CheckJpegRgba(byte[] input, Image image)
    {
        if (image.PixelFormat != PixelFormat.Rgb24 || image.Frames.Count != 1)
            return;

        using var rgba = Image.Load<Rgba32>(input, DecodeOptions);
        FuzzAssert.True(rgba.Size == image.Size && rgba.Frames.Count == 1, $"The Rgba32 load is {rgba.Size} with {rgba.Frames.Count} frame(s), the Rgb24 load {image.Size}");
        var rgb = GetFrameBytes(image.Frames[0]);
        var pixels = GetFrameBytes(rgba.Frames[0]);
        for (var i = 0; i < image.Width * image.Height; i++)
        {
            FuzzAssert.True(pixels[4 * i] == rgb[3 * i] && pixels[(4 * i) + 1] == rgb[(3 * i) + 1] && pixels[(4 * i) + 2] == rgb[(3 * i) + 2] && pixels[(4 * i) + 3] == 255, $"The pixel ({i % image.Width}, {i / image.Width}) of the Rgba32 load is not the Rgb24 pixel with an opaque alpha");
        }
    }

    /// <summary>Writes the image again in its format (PNG, GIF, else JPEG), with its metadata when possible, else without them.</summary>
    private static void CheckReencoding(Image image, ImageFormat format, DecodedSummary decoded, int variant)
    {
        ImageEncoder[] encoders = format switch
        {
            ImageFormat.Png => [new PngEncoder { Effort = 1, Interlaced = (variant & 16) != 0 }, new PngEncoder { MetadataHandling = MetadataHandling.Strip }],
            ImageFormat.Gif => [new GifEncoder { Interlaced = (variant & 16) != 0, OptimizeFrames = (variant & 32) != 0, Quantization = new QuantizeOptions { Dithering = (variant & 64) != 0 ? DitheringMode.FloydSteinberg : DitheringMode.None } }, new GifEncoder { MetadataHandling = MetadataHandling.Strip }],

            // Either process; the 16-bit pixels of a 12-bit file are reduced to the 8 bits the encoder writes
            _ => [new JpegEncoder { Quality = 1 + (variant % 100), Process = (variant & 16) != 0 ? JpegEncodingProcess.Progressive : JpegEncodingProcess.Baseline, AllowBitDepthReduction = true }, new JpegEncoder { MetadataHandling = MetadataHandling.Strip, AllowBitDepthReduction = true }],
        };
        byte[]? encoded = null;
        foreach (var encoder in encoders)
        {
            using var output = new MemoryStream();
            try
            {
                image.Save(output, encoder);
                encoded = output.ToArray();
                break;
            }
            catch (UnsupportedImageFeatureException)
            {
                // A documented loss (for example an animation duration that the output cannot represent exactly)
                return;
            }
            catch (ImageException) when (encoder.MetadataHandling != MetadataHandling.Strip)
            {
                // Retry without metadata
            }
        }

        if (encoded is null)
            return;

        using var reloaded = Image.Load(encoded, DecodeOptions);
        FuzzAssert.True(reloaded.Width == image.Width && reloaded.Height == image.Height && reloaded.Frames.Count == image.Frames.Count, $"The {format} file written again decodes as {reloaded.Width}x{reloaded.Height} with {reloaded.Frames.Count} frame(s), the input as {decoded}");
        if (format == ImageFormat.Png)
        {
            var again = DecodedSummary.Capture(reloaded);
            FuzzAssert.True(again.Matches(decoded), $"The PNG file written again decodes as {again}, the input as {decoded}");
        }
    }

    /// <summary>A lossless encoder, chosen by the variant, gives back the pixels of a corner of the first frame.</summary>
    private static void CheckLosslessRoundTrip(Image image, int variant)
    {
        // A corner of the first frame, so that the slowest encoders stay fast whatever the size of the input
        using var still = CloneCorner(image, 40, 40);
        var source = still.PixelFormat;
        var eightBit = source switch
        {
            PixelFormat.Rgba64 => PixelFormat.Rgba32,
            PixelFormat.Gray16 => PixelFormat.Gray8,
            _ => source,
        };
        var option = (variant >> 4) & 3;
        var alternative = (variant & 16) != 0;

        // An icon DIB whose alpha channel is entirely zero is read through its AND mask, which the encoder leaves clear (an
        // all-transparent icon is never what the file means): such a corner is written as a PNG payload. The DIB stores 8-bit
        // alpha: a 16-bit alpha of 128 or less is 0 there
        var dibPayload = alternative && !IsFullyTransparentIn8Bits(still);

        // The layouts of black and white pixels (palettes of 1, 4 and 8 bits, run-length or not, PBM, TIFF bilevel) write the
        // corner reduced to black and white
        var bilevel = option == 3 && ((variant % 12) is 1 or 3 || ((variant % 12) == 4 && (variant & 128) != 0));
        var (encoder, pixelFormat) = (variant % 12) switch
        {
            0 => ((ImageEncoder)new QoiEncoder { MetadataHandling = MetadataHandling.Strip }, eightBit),
            1 when bilevel => (new BmpEncoder { MetadataHandling = MetadataHandling.Strip, PixelLayout = ((variant >> 6) & 3) switch { 0 => BmpPixelLayout.Indexed1, 1 or 2 => BmpPixelLayout.Indexed4, _ => BmpPixelLayout.Indexed8 }, Compression = ((variant >> 6) & 1) != 0 ? BmpCompression.RunLength : BmpCompression.None }, PixelFormat.Gray8),
            1 => (new BmpEncoder { MetadataHandling = MetadataHandling.Strip, RowOrder = alternative ? BmpRowOrder.TopDown : BmpRowOrder.BottomUp }, eightBit),
            2 => (new TgaEncoder { MetadataHandling = MetadataHandling.Strip, Compression = alternative ? TgaCompression.RunLength : TgaCompression.None }, eightBit),
            3 when bilevel => (new PnmEncoder { MetadataHandling = MetadataHandling.Strip, PixelLayout = PnmPixelLayout.Bitmap }, PixelFormat.Gray8),
            3 when alternative => (new JpegEncoder { MetadataHandling = MetadataHandling.Strip, Process = JpegEncodingProcess.Lossless, LosslessPredictor = 1 + ((variant >> 6) % 7), RestartInterval = (variant & 1024) != 0 ? still.Width * (1 + (variant % 3)) : 0, OptimizeHuffmanTables = (variant & 2048) != 0 }, source is PixelFormat.Rgba64 or PixelFormat.Gray16 ? PixelFormat.Gray16 : PixelFormat.Rgb24),
            3 => (new PnmEncoder { MetadataHandling = MetadataHandling.Strip }, source),
            4 when bilevel => (new TiffEncoder { MetadataHandling = MetadataHandling.Strip, Compression = TiffCompression.PackBits, PixelLayout = TiffPixelLayout.Bilevel, BigEndian = (variant & 64) != 0, RowsPerStrip = 1 + (variant % 7) }, PixelFormat.Gray8),
            4 => (new TiffEncoder { MetadataHandling = MetadataHandling.Strip, Compression = option switch { 0 => TiffCompression.None, 1 => TiffCompression.Deflate, 2 => TiffCompression.Lzw, _ => TiffCompression.PackBits }, BigEndian = (variant & 64) != 0, BigTiff = (variant & 128) != 0, RowsPerStrip = 1 + (variant % 7) }, source),
            5 => (new WebPEncoder { MetadataHandling = MetadataHandling.Strip, Effort = option * 3 }, eightBit),
            6 => (new JpegXlEncoder { MetadataHandling = MetadataHandling.Strip }, source),
            7 => (new Jpeg2000Encoder { MetadataHandling = MetadataHandling.Strip, BlockCoder = alternative ? Jpeg2000BlockCoder.HighThroughput : Jpeg2000BlockCoder.Standard }, source),
            8 => (new PngEncoder { MetadataHandling = MetadataHandling.Strip, Interlaced = alternative, Effort = option == 3 ? 9 : (variant >> 6) % 9, PixelLayout = option == 2 ? PngPixelLayout.Narrowest : PngPixelLayout.Auto }, source),
            9 => (new IcoEncoder { MetadataHandling = MetadataHandling.Strip, Kind = (variant & 32) != 0 ? IconKind.Cursor : IconKind.Icon, PayloadFormat = dibPayload ? IconPayloadFormat.Dib : IconPayloadFormat.Png }, dibPayload ? eightBit : source),
            10 => (new AvifEncoder { MetadataHandling = MetadataHandling.Strip }, eightBit),
            _ => (new HeicEncoder { MetadataHandling = MetadataHandling.Strip }, eightBit),
        };

        using var converted = bilevel ? ToBlackAndWhite(still) : pixelFormat switch
        {
            PixelFormat.Rgba32 => (Image)still.CloneAs<Rgba32>(DecodeOptions.Conversion),
            PixelFormat.Bgra32 => still.CloneAs<Bgra32>(DecodeOptions.Conversion),
            PixelFormat.Rgb24 => still.CloneAs<Rgb24>(DecodeOptions.Conversion),
            PixelFormat.Rgba64 => still.CloneAs<Rgba64>(DecodeOptions.Conversion),
            PixelFormat.Gray8 => still.CloneAs<Gray8>(DecodeOptions.Conversion),
            _ => still.CloneAs<Gray16>(DecodeOptions.Conversion),
        };
        using var output = new MemoryStream();
        converted.Save(output, encoder);
        using var expected = converted.CloneAs<Rgba64>(DecodeOptions.Conversion);
        using var reloaded = Image.Load<Rgba64>(output.ToArray(), DecodeOptions);
        FuzzAssert.True(reloaded.Width == expected.Width && reloaded.Height == expected.Height && reloaded.Frames.Count == 1, $"The {pixelFormat} image of {expected.Width}x{expected.Height} written as {encoder.Format} decodes as {reloaded.Width}x{reloaded.Height} with {reloaded.Frames.Count} frame(s)");
        FuzzAssert.True(GetFrameBytes(expected.Frames[0]).AsSpan().SequenceEqual(GetFrameBytes(reloaded.Frames[0])), $"The {pixelFormat} image of {expected.Width}x{expected.Height} written as {encoder.Format} ({encoder.GetType().Name}, variant {variant}) does not decode to the same pixels");
        if (encoder is TiffEncoder { Compression: TiffCompression.Deflate or TiffCompression.Lzw } tiff)
        {
            CheckTiffWorkers(expected, tiff, variant);
        }
    }

    /// <summary>
    /// The corner repeated over a page large enough for several workers (65,536 pixels) is written by 2 to 8 workers as by one:
    /// the batches of strips the workers compress change neither the bytes nor the order of the strips.
    /// </summary>
    private static void CheckTiffWorkers(Image<Rgba64> corner, TiffEncoder encoder, int variant)
    {
        const int Side = 256;
        var colors = new Rgba64[corner.Width * corner.Height];
        corner.Frames[0].CopyPixelDataTo(colors);
        var pixels = new Rgba64[Side * Side];
        for (var y = 0; y < Side; y++)
        {
            for (var x = 0; x < Side; x++)
            {
                pixels[(y * Side) + x] = colors[((y % corner.Height) * corner.Width) + (x % corner.Width)];
            }
        }

        var workers = 2 + (variant % 7);
        FuzzAssert.True(Save(1).AsSpan().SequenceEqual(Save(workers)), $"The {Side}x{Side} page written as {encoder.Compression} TIFF ({encoder.RowsPerStrip} rows per strip) by {workers} workers differs from the file of one worker");

        byte[] Save(int maxDegreeOfParallelism)
        {
            using var page = Image.ImportPixelData<Rgba64>(pixels, Side, Side, configuration: new ImageConfiguration { MaxDegreeOfParallelism = maxDegreeOfParallelism });
            using var output = new MemoryStream();
            page.Save(output, encoder);
            return output.ToArray();
        }
    }

    /// <summary>The lossy HEIC encoder (transforms, quantization, sample adaptive offset) writes a corner of the first frame.</summary>
    private static void CheckLossyHeic(Image image, int variant)
    {
        // The efforts from 3 search the sample adaptive offset, from 4 hide signs
        using var still = CloneCorner(image, 40, 40);
        using var converted = still.CloneAs<Rgb24>(DecodeOptions.Conversion);
        var encoder = new HeicEncoder { MetadataHandling = MetadataHandling.Strip, Compression = HeicCompression.Lossy, Effort = (variant >> 4) % 7, Quality = 1 + ((variant >> 3) % 100) };
        CheckLossyStructure(converted, encoder, $"lossy HEIC (effort {encoder.Effort}, quality {encoder.Quality})");
    }

    /// <summary>The lossy AV1 encoder (its searches of modes, transform types and filters) writes a corner of the first frame.</summary>
    private static void CheckLossyAvif(Image image, int variant)
    {
        var option = variant / 12;

        // The superblocks of the highest effort have 128 samples: its image has more than one, when the input is wide enough
        using var still = CloneCorner(image, option % 10 is 9 ? 136 : 40, 40);
        using var converted = still.CloneAs<Rgba32>(DecodeOptions.Conversion);
        var encoder = new AvifEncoder
        {
            MetadataHandling = MetadataHandling.Strip,
            Compression = AvifCompression.Lossy,
            Quality = (option * 23) % 101,
            Effort = option % 10,
            ChromaSubsampling = (AvifChromaSubsampling)(option % 4),
        };
        CheckLossyStructure(converted, encoder, $"lossy AVIF (variant {variant})");
    }

    /// <summary>The lossy JPEG XL encoder (transform choice, quantization, zero thresholds) writes a corner of the first frame.</summary>
    private static void CheckLossyJpegXl(Image image, int variant)
    {
        // An effort that chooses the transforms by their cost (3 and above)
        using var still = CloneCorner(image, 40, 40);
        using var converted = still.CloneAs<Rgba32>(DecodeOptions.Conversion);
        var encoder = new JpegXlEncoder
        {
            MetadataHandling = MetadataHandling.Strip,
            Compression = JpegXlCompression.Lossy,
            Quality = 10 + ((variant >> 4) % 91),
            Effort = 3 + (2 * ((variant >> 6) & 3)),
            Progressive = (variant & 256) != 0,
        };
        CheckLossyStructure(converted, encoder, $"lossy JPEG XL (variant {variant})");
    }

    private static void CheckLossyStructure(Image converted, ImageEncoder encoder, string description)
    {
        using var output = new MemoryStream();
        converted.Save(output, encoder);
        using var reloaded = Image.Load(output.ToArray(), DecodeOptions);
        FuzzAssert.True(reloaded.Width == converted.Width && reloaded.Height == converted.Height && reloaded.Frames.Count == 1, $"The image of {converted.Width}x{converted.Height} written as {description} decodes as {reloaded.Width}x{reloaded.Height} with {reloaded.Frames.Count} frame(s)");
    }

    /// <summary>The processing operations, on whatever geometry and orientation the input declared.</summary>
    private static void CheckProcessing(Image source, int variant)
    {
        using var image = source.Clone();
        image.AutoOrient();
        image.Resize(new ResizeOptions(Math.Max(1, image.Width / 2), Math.Max(1, (image.Height * 2) / 3)) { Mode = ResizeMode.Stretch });
        image.Rotate(RotateMode.Rotate90);
        image.Flip(FlipMode.Horizontal);
        image.Crop(new Rectangle(0, 0, Math.Max(1, image.Width - 1), image.Height));
        CheckNeighborhoodFilters(image, variant);

        // Whatever the pixels, the detected box is a non-empty part of the canvas and a clamped auto-crop never enlarges it. The
        // weights are within [-1, 1], except for floating-point samples, which are not clipped (outside [0, 1] in OpenEXR)
        var size = image.Size;
        var analysis = image.AnalyzeAutoCrop(new AutoCropOptions { BucketThreshold = 0.9, AnalyzeWeights = true });
        var weightsAreBounded = PixelFormats.IsFloatingPoint(image.PixelFormat) || (Math.Abs(analysis.WeightX) <= 1 && Math.Abs(analysis.WeightY) <= 1);
        FuzzAssert.True(analysis.CanvasSize == size && !analysis.Bounds.IsEmpty && new Rectangle(0, 0, size.Width, size.Height).Contains(analysis.Bounds) && weightsAreBounded, $"The {size} canvas has the content box {analysis.Bounds} and the weights ({analysis.WeightX}, {analysis.WeightY})");

        var cropped = image.AutoCrop(analysis, new AutoCropOptions { PaddingX = 1, PaddingY = 2, PaddingMode = AutoCropPaddingMode.Contain });
        FuzzAssert.False((cropped && !analysis.Success) || image.Width > size.Width || image.Height > size.Height || (!cropped && image.Size != size), $"The auto-crop of the {size} canvas, contained, gives {image.Size} (success: {analysis.Success}, changed: {cropped})");

        image.Convolve(new ConvolutionOptions(new ConvolutionKernel(3, 3, [0, -1, 0, -1, 5, -1, 0, -1, 0])) { EdgeMode = ConvolutionEdgeMode.Mirror });

        // The selection filters (networks of minimums and maximums for windows of 3x3 and 5x5 pixels) and a 3D table keep the
        // size and the pixel format
        size = image.Size;
        var pixelFormat = image.PixelFormat;
        switch (variant % 3)
        {
            case 0:
                image.MedianBlur(1, ConvolutionEdgeMode.Mirror);
                break;
            case 1:
                image.MedianBlur(2, ConvolutionEdgeMode.Wrap);
                break;
            default:
                image.PercentileFilter(1, 25);
                break;
        }

        image.ApplyLut(Lut, (variant & 32) != 0 ? LutInterpolation.Trilinear : LutInterpolation.Tetrahedral);
        FuzzAssert.True(image.Size == size && image.PixelFormat == pixelFormat, $"The selection filters and the 3D table make the {size} {pixelFormat} image {image.Size} {image.PixelFormat}");

        // Color reduction (translucent colors included) with every dithering, which keeps the geometry and the pixel format.
        // Floating-point samples that the convolution moved outside [0, 1] are refused (documented)
        var modes = Enum.GetValues<DitheringMode>();
        try
        {
            image.Quantize(new QuantizeOptions { MaxColors = 2 + (variant % 255), Dithering = modes[(variant >> 3) % modes.Length] });
        }
        catch (UnsupportedImageFeatureException) when (PixelFormats.IsFloatingPoint(pixelFormat))
        {
        }

        FuzzAssert.True(image.Size == size && image.PixelFormat == pixelFormat, $"The color reduction makes the {size} {pixelFormat} image {image.Size} {image.PixelFormat}");
        image.Grayscale();

        // Last, since enlarging the canvas may legitimately exceed the limits of the configuration. A canvas that keeps its size
        // has still changed when the content box and its padding are not the canvas: one side is cropped by what the opposite
        // one is enlarged
        size = image.Size;
        var expand = new AutoCropOptions { PaddingX = 2, PaddingY = 1 };
        var box = image.AnalyzeAutoCrop(expand).Bounds;
        FuzzAssert.False(image.AutoCrop(expand) && image.Size == size && box.X == expand.PaddingX && box.Y == expand.PaddingY, $"The {size} canvas is reported as changed but the content box {box} and its padding are the canvas");
    }

    /// <summary>
    /// The edge-preserving and radial filters, the edge detectors, the unsharp mask and the transformations onto the same canvas
    /// keep the size and the pixel format of a corner of the first frame; linear-light filtering gives the size it is asked for;
    /// the percentiles of single-precision and 8-bit samples are those of the same samples widened to 16 bits.
    /// </summary>
    private static void CheckNeighborhoodFilters(Image image, int variant)
    {
        // A corner, so that the filters of large neighborhoods stay fast
        using var still = CloneCorner(image, 48, 48);
        var size = still.Size;
        var pixelFormat = still.PixelFormat;
        var mode = (ConvolutionEdgeMode)(variant % 4);
        var center = new PointD(size.Width / 3.0, size.Height / 2.0);
        var transform = new TransformOptions { CanvasMode = TransformCanvasMode.Keep, BackgroundColor = new Rgba64(0, 0, 0, ushort.MaxValue), Filter = (variant & 4) != 0 ? ResamplingFilter.Bicubic : ResamplingFilter.Bilinear };
        switch ((variant >> 2) % 8)
        {
            case 0:
                still.BilateralFilter(2, 1.5, 0.1, mode);
                break;
            case 1:
                still.GuidedFilter(2, 0.01, mode);
                break;
            case 2:
                still.RadialBlur(new RadialBlurOptions(RadialBlurKind.Zoom, center, 0.3) { EdgeMode = mode });
                break;
            case 3:
                still.RadialBlur(new RadialBlurOptions(RadialBlurKind.Spin, center, 20) { EdgeMode = mode });
                break;
            case 4:
                still.DetectCannyEdges();
                break;
            case 5:
                still.DetectEdges((variant & 64) != 0 ? EdgeDetector.Kirsch : EdgeDetector.Sobel, grayscale: (variant & 128) != 0, mode);
                break;
            case 6:
                still.Sharpen(1.2, 1.5, 0.01, mode);
                still.BoxBlur(2, mode);
                break;
            default:
                still.Rotate(17, transform);
                still.Skew(10, -5, transform);
                still.CorrectPerspective(new PointD(0.05 * size.Width, 0), new PointD(0.95 * size.Width, 0.1 * size.Height), new PointD(size.Width, size.Height), new PointD(0, 0.9 * size.Height), size, transform);
                break;
        }

        FuzzAssert.True(still.Size == size && still.PixelFormat == pixelFormat, $"The neighborhood filters make the {size} {pixelFormat} image {still.Size} {still.PixelFormat} (variant {variant})");

        // Linear-light filtering of the pixels without their color description (a profile that is not sRGB is refused), of 8-bit
        // and 16-bit samples, and the filtering of floating-point samples
        using var wide = still.CloneAs<Rgba64>(DecodeOptions.Conversion);
        var samples = new Rgba64[size.Width * size.Height];
        wide.Frames[0].CopyPixelDataTo(samples);
        using var described = Image.ImportPixelData<Rgba64>(samples, size.Width, size.Height);
        using var filtered = ((variant >> 5) % 3) switch
        {
            0 => (Image)described.CloneAs<Rgba32>(),
            1 => described.Clone(),
            _ => described.CloneAs<RgbaFloat>(),
        };
        var floatingPoint = PixelFormats.IsFloatingPoint(filtered.PixelFormat);
        filtered.Convolve(new ConvolutionOptions(new ConvolutionKernel(3, 3, [1 / 16d, 1 / 8d, 1 / 16d, 1 / 8d, 1 / 4d, 1 / 8d, 1 / 16d, 1 / 8d, 1 / 16d])) { EdgeMode = mode, WorkingSpace = floatingPoint ? ConvolutionWorkingSpace.Encoded : ConvolutionWorkingSpace.LinearSrgb });
        var resized = new Size(Math.Max(1, (size.Width * 2) / 3), Math.Max(1, size.Height / 2));
        filtered.Resize(new ResizeOptions(resized.Width, resized.Height) { Mode = ResizeMode.Stretch, WorkingSpace = floatingPoint ? ResizeWorkingSpace.Encoded : ResizeWorkingSpace.LinearSrgb });
        FuzzAssert.Equal(resized, filtered.Size, "The size of the linear-light resize");

        // The percentiles of single-precision samples converted from 16-bit ones, counted by their ranks among the distinct
        // samples of the frame, are the converted percentiles of the 16-bit samples, selected a bit at a time up to a radius of 4
        // to 10 (a conversion keeps the order of the samples)
        var radius = 3 + ((variant >> 7) % 9);
        var floatPercentile = (variant & 1) == 0 ? 50 : (variant >> 3) % 101;
        using var median16 = described.Clone();
        median16.PercentileFilter(radius, floatPercentile, mode);
        using var expectedMedian = median16.CloneAs<RgbaFloat>();
        using var medianFloat = described.CloneAs<RgbaFloat>();
        medianFloat.PercentileFilter(radius, floatPercentile, mode);
        FuzzAssert.True(GetFrameBytes(expectedMedian.Frames[0]).AsSpan().SequenceEqual(GetFrameBytes(medianFloat.Frames[0])), $"The percentile {floatPercentile} of radius {radius} ({mode}) of the {size} single-precision samples differs from the converted one of the 16-bit samples (variant {variant})");

        // The percentiles of 8-bit samples, selected a bit at a time up to a radius of 10 (15 with 256-bit vectors), are those
        // of the same samples widened to 16 bits, counted in histograms (widening keeps the order of the samples)
        var narrowRadius = 2 + ((variant >> 2) % 14);
        var percentile = (variant >> 4) % 101;
        using var narrow = described.CloneAs<Rgba32>();
        using var widened = narrow.CloneAs<Rgba64>();
        narrow.PercentileFilter(narrowRadius, percentile, mode);
        widened.PercentileFilter(narrowRadius, percentile, mode);
        using var expectedNarrow = widened.CloneAs<Rgba32>();
        FuzzAssert.True(GetFrameBytes(expectedNarrow.Frames[0]).AsSpan().SequenceEqual(GetFrameBytes(narrow.Frames[0])), $"The percentile {percentile} of radius {narrowRadius} ({mode}) of the {size} 8-bit samples differs from the one of the samples widened to 16 bits (variant {variant})");
    }

    /// <summary>The top left corner of the first frame, at most of the given size.</summary>
    private static Image CloneCorner(Image image, int width, int height)
    {
        var still = image.CloneFrame(0);
        still.Crop(new Rectangle(0, 0, Math.Min(still.Width, width), Math.Min(still.Height, height)));
        return still;
    }

    /// <summary>Reduces an image to black and white <see cref="Gray8"/> pixels: white where the sum of the colors (alpha ignored) is 384 or more.</summary>
    private static Image<Gray8> ToBlackAndWhite(Image image)
    {
        using var rgba = image.CloneAs<Rgba32>(DecodeOptions.Conversion);
        var colors = new Rgba32[rgba.Width * rgba.Height];
        rgba.Frames[0].CopyPixelDataTo(colors);
        var values = Array.ConvertAll(colors, color => new Gray8(color.R + color.G + color.B >= 384 ? byte.MaxValue : (byte)0));
        return Image.ImportPixelData<Gray8>(values, rgba.Width, rgba.Height, configuration: Configuration);
    }

    private static bool IsFullyTransparentIn8Bits(Image image)
    {
        if (!PixelFormats.HasAlpha(image.PixelFormat))
            return false;

        using var pixels = image.CloneAs<Rgba32>(DecodeOptions.Conversion);
        var values = new Rgba32[pixels.Width * pixels.Height];
        pixels.Frames[0].CopyPixelDataTo(values);
        return Array.TrueForAll(values, pixel => pixel.A == 0);
    }

    private static CubeLut CreateLut()
    {
        var text = new StringBuilder("LUT_3D_SIZE 3\n");
        for (var i = 0; i < 27; i++)
        {
            var (r, g, b) = (i % 3 / 2.0, i / 3 % 3 / 2.0, i / 9 / 2.0);
            text.Append(CultureInfo.InvariantCulture, $"{g * b:F3} {1 - r:F3} {(r + b) / 2:F3}\n");
        }

        return CubeLut.Parse(text.ToString());
    }

    /// <summary>Runs a check that a documented exception ends without failing.</summary>
    private static void Tolerate(Action check)
    {
        try
        {
            check();
        }
        catch (ImageException)
        {
        }
    }
}
