using System.Buffers.Binary;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using Meziantou.Framework.Imaging.Tests.Conformance.Hardening;
using Meziantou.Framework.Imaging.Formats;
using Meziantou.Framework.Imaging.TestHarness.Streams;

namespace Meziantou.Framework.Imaging.FuzzTests;

/// <summary>
/// Runs one (possibly malformed) input through every public decoding entry point under a <see cref="PoolAudit"/> and checks
/// the properties of the library ("Fuzz and property testing"):
/// <list type="number">
/// <item><description>only documented exceptions escape (<see cref="ImageException"/> and its subclasses for content and
/// limits); anything else (index, argument, overflow, null reference, invalid operation...) is a bug;</description></item>
/// <item><description>no buffer leaks, double return or use after return, and every allocation scope returns to zero live bytes
/// once the results are disposed, after successes and failures alike;</description></item>
/// <item><description>identification is consistent with decoding: an unrecognized signature fails everywhere, a failed header
/// identification means no decode succeeds, a successful load implies a successful full identification reporting the same
/// canvas, pixel format, frame count and poster presence, and a failed full identification means no load succeeds;</description></item>
/// <item><description>eager and sequential decoding agree: the reader returns exactly the frames (pixels and durations) and the
/// poster of the eager load and then reports its clean end, and when the eager load fails the reader fails too (never a
/// clean end on malformed data); the only accepted difference is the live-allocation limit, since the reader does not keep
/// every frame alive. A reader that renders every refinement of a frame ends each frame with the same pixels;</description></item>
/// <item><description>transcoding is exact or refused: a JPEG file that is recompressed as a JPEG XL file is rebuilt byte for
/// byte, a refused input writes nothing, and JPEG reconstruction data that a mutation damaged never make anything else
/// than a documented exception or a file;</description></item>
/// <item><description>a collection of pages or representations (<see cref="ImageCollection"/>) describes and decodes the same
/// entries from a span and from a stream, rejects the formats that store one image, and its default entry (the first page,
/// or the largest representation) is the image of the eager load (the first image of a Netpbm concatenation);</description></item>
/// <item><description>a lossless encoder, chosen by the variant among the encoders that have a lossless mode, gives back the
/// pixels of a corner of the first frame of a decoded image.</description></item>
/// </list>
/// </summary>
internal static class FuzzOracle
{
    /// <summary>
    /// Tight limits keep each case fast and bounded (mutated dimensions or counts are rejected early instead of allocating
    /// hundreds of megabytes), while staying far above the corpus inputs.
    /// </summary>
    public static ImageConfiguration Configuration { get; } = new()
    {
        Limits = new ImageResourceLimits
        {
            MaxWidth = 4096,
            MaxHeight = 4096,
            MaxFramePixels = 1 << 20,
            MaxFrames = 64,
            MaxTotalPixels = 1 << 23,
            MaxEncodedBytes = 1 << 20,
            MaxMetadataBytes = 1 << 20,
            MaxLiveAllocationBytes = 192L << 20,
        },
    };

    // Floating-point samples outside [0, 1] (OpenEXR) are clipped, so that the typed loads and the readers still compare them
    private static readonly PixelConversionOptions Conversion = new() { DiscardIncompatibleColorProfile = true, OutOfRangeSamples = OutOfRangeSampleHandling.Clip };

    // Four-component JPEG files are only loaded with a color conversion: with it, their mutations reach the decoding of
    // the inks and the embedded CMYK profile instead of stopping at the frame header
    private static readonly CmykConversionOptions CmykConversion = CmykConversionOptions.Default;

    // L*a*b* TIFF pages are only loaded with a color conversion: with it, their mutations reach the decoding of the samples
    private static readonly CieLabConversionOptions CieLabConversion = CieLabConversionOptions.Default;

    // A 3D table of 3 points per axis whose colors are a nonlinear function of the lattice point
    private static readonly CubeLut Lut = CreateLut();

    /// <summary>
    /// Indicates that the input starts with a file type box whose size is in the 64-bit field and whose major brand starts as a
    /// generic brand (mif1, msf1, miaf): <see cref="Image.DetectFormat"/> reports <see cref="ImageFormat.Unknown"/> until the
    /// prefix holds the whole box, but the codec reads the file (<c>AvifCodec.GetDetectedFormat</c>).
    /// </summary>
    private static bool IsGenericLargeSizeFileType(ReadOnlySpan<byte> input)
        => input.Length >= 18 && input.StartsWith("\0\0\0\u0001ftyp"u8) && input[16] is (byte)'m' && input[17] is (byte)'i' or (byte)'s';

    /// <summary>Checks one input.</summary>
    /// <param name="input">The input.</param>
    /// <param name="variant">Selects the reader input (stream kind, read sizes) and the reader methods (whole frames, or every refinement of a frame); part of the case identity.</param>
    /// <returns>The first violated property, or <see langword="null"/>.</returns>
    public static FuzzFailure? Check(byte[] input, int variant) => Check(input, variant, out _);

    /// <summary>Checks one input.</summary>
    /// <param name="input">The input.</param>
    /// <param name="variant">Selects the reader input (stream kind, read sizes) and the reader methods (whole frames, or every refinement of a frame); part of the case identity.</param>
    /// <param name="outcome">"decoded" when the eager load succeeded, otherwise the exception type of the load (statistics).</param>
    /// <returns>The first violated property, or <see langword="null"/>.</returns>
    public static FuzzFailure? Check(byte[] input, int variant, out string outcome)
    {
        outcome = "?";
        using var audit = new PoolAudit();
        var detected = Image.DetectFormat(input);

        var header = Run(audit, "identify-header", () => Image.Identify(input, new ImageIdentifyOptions { Configuration = Configuration, Mode = ImageIdentifyMode.Header }));
        if (header.Failure is not null)
            return header.Failure;

        var full = Run(audit, "identify-full", () => Image.Identify(input, new ImageIdentifyOptions { Configuration = Configuration, Mode = ImageIdentifyMode.FullScan }));
        if (full.Failure is not null)
            return full.Failure;

        var eager = Run(audit, "load", () =>
        {
            using var image = Image.Load(input, new ImageDecodeOptions { Configuration = Configuration, Conversion = Conversion, CmykConversion = CmykConversion, CieLabConversion = CieLabConversion });
            return DecodedSummary.Capture(image);
        });
        if (eager.Failure is not null)
            return eager.Failure;

        outcome = eager.Exception switch
        {
            null => "decoded",
            ImageResourceLimitException limit => "limit:" + limit.Kind.ToString(),
            _ => eager.Exception.GetType().Name,
        };

        var typed = Run(audit, "load-rgba64", () =>
        {
            using var image = Image.Load<Rgba64>(input, new ImageDecodeOptions { Configuration = Configuration, Conversion = Conversion, CmykConversion = CmykConversion, CieLabConversion = CieLabConversion });
            return DecodedSummary.Capture(image);
        });
        if (typed.Failure is not null)
            return typed.Failure;

        var sequential = Run(audit, "reader", () => ReadAllAsync(input, variant).GetAwaiter().GetResult());
        if (sequential.Failure is not null)
            return sequential.Failure;

        // Identification versus decoding
        if (detected == ImageFormat.Unknown)
        {
            foreach (var (name, exception) in new[] { ("identify-header", header.Exception), ("load", eager.Exception), ("reader", sequential.Exception) })
            {
                if (exception is not UnknownImageFormatException && !(exception is InvalidImageContentException && IsGenericLargeSizeFileType(input)))
                    return FuzzFailure.Property("unknown-signature", $"DetectFormat returned Unknown but {name} {Describe(exception)}");
            }
        }

        if (header.Exception is not null)
        {
            foreach (var (name, succeeded) in new[] { ("identify-full", full.Succeeded), ("load", eager.Succeeded), ("load-rgba64", typed.Succeeded), ("reader", sequential.Succeeded) })
            {
                if (succeeded)
                    return FuzzFailure.Property("header-failure-but-" + name, $"Header identification failed ({Describe(header.Exception)}) but {name} succeeded");
            }
        }
        // The detection of a file of the HEIF family only sees the brands of its first bytes, which can name both AVIF and
        // HEIC (or be cut by the prefix): the identification, which reads the codec of the image, decides
        else if (header.Value!.Format != detected && !(IsHeifFamily(header.Value.Format) && IsHeifFamily(detected)))
        {
            return FuzzFailure.Property("identify-format", $"Identify reported {header.Value.Format}, DetectFormat {detected}");
        }

        // TIFF, ICO and CUR files are random-access containers, and the steps of an ANI file are located by a table: the
        // reader refuses them, whatever their content
        var isReadSequentially = detected is not (ImageFormat.Tiff or ImageFormat.Ico or ImageFormat.Cur or ImageFormat.Ani);
        if (!isReadSequentially && sequential.Exception is not UnsupportedImageFeatureException { Feature: "Sequential reading" })
            return FuzzFailure.Property("reader-random-access", $"The reader of a {detected} file {Describe(sequential.Exception)} instead of refusing the format");

        // The load of a TIFF document reads its first page, and its full identification every page
        var loadsFirstPageOnly = detected == ImageFormat.Tiff;
        if (full.Exception is not null && !IsLiveAllocationLimit(full.Exception) && !loadsFirstPageOnly)
        {
            foreach (var (name, succeeded) in new[] { ("load", eager.Succeeded), ("load-rgba64", typed.Succeeded) })
            {
                if (succeeded)
                    return FuzzFailure.Property("full-identify-failure-but-" + name, $"Full identification failed ({Describe(full.Exception)}) but {name} succeeded");
            }
        }

        if (eager.Succeeded)
        {
            var info = full.Value;
            if (info is null && !loadsFirstPageOnly)
                return FuzzFailure.Property("load-without-full-identify", $"Load succeeded but full identification failed: {Describe(full.Exception)}");

            var decoded = eager.Value!;
            if ((info is not null && (info.Width != decoded.Width || info.Height != decoded.Height || info.PixelFormat != decoded.PixelFormat
                || info.FrameCount != decoded.Frames.Count || (info.HasPosterFrame == true) != (decoded.Poster is not null)))
                || header.Value!.Width != decoded.Width || header.Value.Height != decoded.Height || header.Value.PixelFormat != decoded.PixelFormat)
            {
                return FuzzFailure.Property("identify-mismatch", $"Identify (header {Describe(header.Value)}, full {Describe(info)}) disagrees with the load ({decoded})");
            }
        }

        // Typed versus untyped, eager versus sequential. Floating-point samples that an integer format cannot store (TIFF
        // pages, OpenEXR files) are rejected by the Rgba64 load, never clipped
        var rejectsFloatingPointSamples = eager.Succeeded && PixelFormats.IsFloatingPoint(eager.Value!.PixelFormat)
            && typed.Exception is UnsupportedImageFeatureException { Feature: "Not-a-number samples" or "Out-of-range samples" };

        // The chunks of a QOI file whose header declares three channels can encode alpha, which its default pixel format
        // (Rgb24) does not drop
        var rejectsQoiAlpha = detected == ImageFormat.Qoi && header.Value?.PixelFormat == PixelFormat.Rgb24 && typed.Succeeded
            && eager.Exception is UnsupportedImageFeatureException { Feature: "Alpha removal" };
        if (eager.Succeeded != typed.Succeeded && !rejectsFloatingPointSamples && !rejectsQoiAlpha && !IsLiveAllocationLimit(eager.Exception) && !IsLiveAllocationLimit(typed.Exception))
            return FuzzFailure.Property("typed-untyped", $"Untyped load {Describe(eager)}, Rgba64 load {Describe(typed)}");

        if (eager.Succeeded && typed.Succeeded && eager.Value!.Frames.Count != typed.Value!.Frames.Count)
            return FuzzFailure.Property("typed-untyped-frames", $"Untyped load {eager.Value}, Rgba64 load {typed.Value}");

        if (!isReadSequentially)
        {
            // Refused above
        }
        else if (typed.Succeeded && sequential.Succeeded)
        {
            if (!typed.Value!.Matches(sequential.Value!))
                return FuzzFailure.Property("eager-sequential", $"Eager Rgba64 load {typed.Value} differs from the reader {sequential.Value}");
        }
        else if (typed.Succeeded && !IsLiveAllocationLimit(sequential.Exception))
        {
            return FuzzFailure.Property("eager-ok-reader-failed", $"Eager Rgba64 load succeeded ({typed.Value}) but the reader {Describe(sequential.Exception)}");
        }
        else if (sequential.Succeeded && !IsLiveAllocationLimit(typed.Exception))
        {
            return FuzzFailure.Property("clean-end-on-malformed-data", $"Eager Rgba64 load {Describe(typed.Exception)} but the reader ended cleanly after {sequential.Value}");
        }

        // Pages and representations: the collection reads the same entries from a span and from a stream, and its default
        // entry is the image of the eager load
        var collection = Run(audit, "collection", () => CheckCollection(input, variant, detected, eager, full));
        if (collection.Failure is not null)
            return collection.Failure;

        if (collection.Value is { Length: > 0 } collectionViolation)
            return FuzzFailure.Property(collectionViolation.Split(':')[0], collectionViolation);

        // HEIC: a decoding that is interrupted (a cancellation while the file is read, a reader that is disposed before the
        // last image) releases what it holds: the pictures that wait for their turn in the decoded picture buffer, the
        // reference pictures, the decoders of the color and of the alpha
        if (detected == ImageFormat.Heic)
        {
            var interrupted = Run(audit, "interrupted", () => CheckInterruptedDecodingAsync(input, variant, typed.Value?.Frames.Count ?? 0).GetAwaiter().GetResult());
            if (interrupted.Failure is not null)
                return interrupted.Failure;
        }

        // TIFF: a target size may read a reduced-resolution image of the first page, which is between the target and the page
        if (detected == ImageFormat.Tiff && eager.Succeeded)
        {
            var levels = Run(audit, "load-target-size", () => CheckTiffTargetSize(input, eager.Value!));
            if (levels.Failure is not null)
                return levels.Failure;

            if (levels.Value is { Length: > 0 } violation)
                return FuzzFailure.Property(violation.Split(':')[0], violation);
        }

        // OpenEXR: the default options reject multi-part files and deep data, so that the decoding of a part and the
        // flattening of deep samples are only reached with the options that ask for them
        if (detected == ImageFormat.OpenExr)
        {
            var exr = CheckOpenExrOptions(audit, input, variant, eager);
            if (exr is not null)
                return exr;
        }

        // A JPEG file that is recompressed as a JPEG XL file comes back byte for byte, whatever the mutation; reconstruction
        // data that a mutation damaged are refused or give a file, never anything else
        if (detected is ImageFormat.Jpeg or ImageFormat.JpegXl)
        {
            var transcoded = Run(audit, "transcode", () => CheckTranscoding(input, detected));
            if (transcoded.Failure is not null)
                return transcoded.Failure;

            if (transcoded.Value is { Length: > 0 } violation)
                return FuzzFailure.Property(violation.Split(':')[0], violation);
        }

        // Decoded images (whatever metadata and geometry the mutation produced) can be processed and re-encoded, and every
        // encoder output decodes again (exactly for PNG)
        if (eager.Succeeded)
        {
            var processed = Run(audit, "post-decode", () => CheckDecodedImage(input, eager.Value!, variant));
            if (processed.Failure is not null)
                return processed.Failure;

            if (processed.Value is { Length: > 0 } violation)
                return FuzzFailure.Property(violation.Split(':')[0], violation);
        }

        return null;
    }

    /// <summary>Returns an empty string, or "name: description" for a violated property; throws for exceptions.</summary>
    private static string CheckTranscoding(byte[] input, ImageFormat format)
    {
        var options = new JpegXlTranscodeOptions { Configuration = Configuration };
        using var output = new MemoryStream();
        if (format == ImageFormat.JpegXl)
        {
            var hasData = JpegXlTranscoder.HasJpegReconstructionData(input, options);
            var rebuilt = JpegXlTranscoder.TryReconstructJpeg(input, output, options);
            if (rebuilt && !hasData)
                return "transcode-without-data: a JPEG file was rebuilt from a file that has no reconstruction data";

            if (!rebuilt && output.Length != 0)
                return $"transcode-partial-output: {output.Length} bytes were written for a file that is not rebuilt";

            return string.Empty;
        }

        try
        {
            JpegXlTranscoder.RecompressJpeg(input, output, options);
        }
        catch (ImageException)
        {
            // Refused: nothing is written
            return output.Length == 0 ? string.Empty : $"transcode-partial-output: {output.Length} bytes were written for a JPEG file that is refused";
        }

        var recompressed = output.ToArray();
        output.SetLength(0);
        if (!JpegXlTranscoder.TryReconstructJpeg(recompressed, output, options))
            return "transcode-round-trip: the recompressed file has no reconstruction data";

        if (!output.GetBuffer().AsSpan(0, (int)output.Length).SequenceEqual(input))
            return $"transcode-round-trip: the JPEG file rebuilt from the recompressed file has {output.Length} bytes that are not the {input.Length} bytes of the input";

        // The recompressed file is an image like any other
        using var image = Image.Load(recompressed, new ImageDecodeOptions { Configuration = Configuration, Conversion = Conversion });
        return string.Empty;
    }

    /// <summary>Returns an empty string, or "name: description" for a violated property; throws for exceptions.</summary>
    private static string CheckDecodedImage(byte[] input, DecodedSummary decoded, int variant)
    {
        using var image = Image.Load(input, new ImageDecodeOptions { Configuration = Configuration, Conversion = Conversion, CmykConversion = CmykConversion, CieLabConversion = CieLabConversion });

        // A frame limit selects a prefix of a valid input
        using (var first = Image.Load(input, new ImageDecodeOptions { Configuration = Configuration, Conversion = Conversion, CmykConversion = CmykConversion, CieLabConversion = CieLabConversion, FrameLimit = 1 }))
        {
            if (first.Frames.Count != 1 || !FrameSummary.Capture(first.Frames[0]).Equals(decoded.Frames[0]))
                return $"frame-limit-prefix: FrameLimit = 1 returned {first.Frames.Count} frame(s) that differ from the first frame of {decoded}";
        }

        // Re-encode in the source format: metadata found in the input is kept (strict policy) when possible, else stripped
        var format = Image.DetectFormat(input);

        // An area of a JPEG file has the pixels of the full decode at the same scale: whatever the blocks and the rows that
        // the region decode skips, it succeeds when the full decode does
        if (format == ImageFormat.Jpeg && CheckJpegRegion(input, image, variant) is { Length: > 0 } region)
            return region;

        // A color JPEG file loaded as Rgba32 has the samples of its Rgb24 decode with an opaque alpha: the color conversion
        // writes RGBA pixels with a kernel of its own (the same arithmetic as the RGB one)
        if (format == ImageFormat.Jpeg && CheckJpegRgba(input, image) is { Length: > 0 } rgba)
            return rgba;

        // An area of an AVIF or HEIC image has the pixels of the full decode: whatever the decoders skip (the tiles of a grid,
        // the rows below the area, the AV1 tiles far from it) or decode again whole (an item that is not a single intra
        // picture), it succeeds when the full decode does
        if (format is ImageFormat.Avif or ImageFormat.Heic && CheckHeifRegion(input, image, variant) is { Length: > 0 } heifRegion)
            return heifRegion;

        // An interlaced PNG image decoded at a reduced size from its first Adam7 passes reads a prefix of what the full decode
        // reads: it succeeds too, with the pixels of the full decode at the top left of each block
        if (format == ImageFormat.Png && CheckPngScale(input, image, variant) is { Length: > 0 } pngScale)
            return pngScale;

        // A JPEG XL image decoded from the LF image of its frame reads a part of what the full decode reads: it succeeds
        // too, at 1/8 of the size or at full size
        if (format == ImageFormat.JpegXl)
        {
            using var reduced = Image.Load(input, new ImageDecodeOptions { Configuration = Configuration, Conversion = Conversion, CmykConversion = CmykConversion, CieLabConversion = CieLabConversion, TargetSize = new Size(1, 1) });
            var eighth = new Size((image.Width + 7) / 8, (image.Height + 7) / 8);
            if ((reduced.Size != eighth && reduced.Size != image.Size) || reduced.PixelFormat != image.PixelFormat || reduced.Frames.Count != image.Frames.Count)
                return $"jxl-target-size: a target of 1x1 gave {reduced.Size} {reduced.PixelFormat} with {reduced.Frames.Count} frame(s) for a {decoded} image";
        }

        ImageEncoder[] encoders = format switch
        {
            ImageFormat.Png => [new PngEncoder { CompressionLevel = System.IO.Compression.CompressionLevel.Fastest, Interlaced = (variant & 16) != 0 }, new PngEncoder { MetadataHandling = MetadataHandling.Strip }],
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
            catch (ImageException) when (encoder.MetadataHandling != MetadataHandling.Strip)
            {
                // Retry without metadata
            }
            catch (UnsupportedImageFeatureException)
            {
                // A documented loss (for example an animation duration that the output cannot represent exactly)
                break;
            }
        }

        if (encoded is not null)
        {
            using var reloaded = Image.Load(encoded, new ImageDecodeOptions { Configuration = Configuration, Conversion = Conversion, CmykConversion = CmykConversion, CieLabConversion = CieLabConversion });
            if (reloaded.Width != image.Width || reloaded.Height != image.Height || reloaded.Frames.Count != image.Frames.Count)
                return $"re-encode-structure: the re-encoded {format} file decodes as {reloaded.Width}x{reloaded.Height} with {reloaded.Frames.Count} frame(s), the source as {decoded}";

            if (format == ImageFormat.Png)
            {
                var again = DecodedSummary.Capture(reloaded);
                if (!again.Matches(decoded))
                    return $"re-encode-png-lossless: the re-encoded PNG decodes as {again}, the source as {decoded}";
            }
        }

        // A lossless encoder, chosen by the variant, gives back the pixels of a part of the first frame
        if (CheckLosslessRoundTrip(image, variant) is { Length: > 0 } lossless)
            return lossless;

        // The lossy HEIC encoder (transforms, quantization, sample adaptive offset) writes a part of the first frame
        if (variant % 12 is 11 && CheckLossyHeic(image, variant) is { Length: > 0 } lossy)
            return lossy;

        // The lossy AV1 encoder (its searches of modes, transform types and filters), on the variants of the lossless AVIF
        // encoder, writes a part of the first frame that decodes to its geometry
        if (variant % 12 is 10 && CheckLossyAvif(image, variant) is { Length: > 0 } lossyAvif)
            return lossyAvif;

        // The variant of the JPEG XL encoder also writes the part as a lossy file: transform choice, quantization, zero thresholds
        if (variant % 12 == 6 && CheckLossyJpegXl(image, variant) is { Length: > 0 } lossyJpegXl)
            return lossyJpegXl;

        // Processing on whatever geometry and orientation the input declared
        image.AutoOrient();
        image.Resize(new ResizeOptions(Math.Max(1, image.Width / 2), Math.Max(1, (image.Height * 2) / 3)) { Mode = ResizeMode.Stretch });
        image.Rotate(RotateMode.Rotate90);
        image.Flip(FlipMode.Horizontal);
        image.Crop(new Rectangle(0, 0, Math.Max(1, image.Width - 1), image.Height));
        if (CheckNeighborhoodFilters(image, variant) is { Length: > 0 } filters)
            return filters;

        // Whatever the pixels, the detected box is a non-empty part of the canvas and a clamped auto-crop never enlarges it.
        // The weights are within [-1, 1], except for floating-point samples, which are not clipped (outside [0, 1] in OpenEXR)
        var size = image.Size;
        var analysis = image.AnalyzeAutoCrop(new AutoCropOptions { BucketThreshold = 0.9, AnalyzeWeights = true });
        var weightsAreBounded = PixelFormats.IsFloatingPoint(image.PixelFormat) || (Math.Abs(analysis.WeightX) <= 1 && Math.Abs(analysis.WeightY) <= 1);
        if (analysis.CanvasSize != size || analysis.Bounds.IsEmpty || !new Rectangle(0, 0, size.Width, size.Height).Contains(analysis.Bounds) || !weightsAreBounded)
            return $"auto-crop-analysis: the {size} canvas has the content box {analysis.Bounds} and the weights ({analysis.WeightX}, {analysis.WeightY})";

        var cropped = image.AutoCrop(analysis, new AutoCropOptions { PaddingX = 1, PaddingY = 2, PaddingMode = AutoCropPaddingMode.Contain });
        if ((cropped && !analysis.Success) || image.Width > size.Width || image.Height > size.Height || (!cropped && image.Size != size))
            return $"auto-crop-contain: the {size} canvas became {image.Size} (success: {analysis.Success}, changed: {cropped})";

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
        if (image.Size != size || image.PixelFormat != pixelFormat)
            return $"selection-filters: the {size} {pixelFormat} image became {image.Size} {image.PixelFormat}";

        // Color reduction (translucent colors included) with every dithering, which keeps the geometry and the pixel format.
        // Floating-point samples that the convolution moved outside [0, 1] are refused (documented)
        var modes = Enum.GetValues<DitheringMode>();
        var (quantizedSize, quantizedFormat) = (image.Size, image.PixelFormat);
        try
        {
            image.Quantize(new QuantizeOptions { MaxColors = 2 + (variant % 255), Dithering = modes[(variant >> 3) % modes.Length] });
        }
        catch (UnsupportedImageFeatureException) when (PixelFormats.IsFloatingPoint(quantizedFormat))
        {
        }

        if (image.Size != quantizedSize || image.PixelFormat != quantizedFormat)
            return $"quantize: the {quantizedSize} {quantizedFormat} image became {image.Size} {image.PixelFormat}";

        image.Grayscale();

        // Last, since enlarging the canvas may legitimately exceed the limits of the configuration
        // A canvas that keeps its size has still changed when the content box and its padding are not the canvas: one side
        // is cropped by what the opposite one is enlarged
        size = image.Size;
        var expand = new AutoCropOptions { PaddingX = 2, PaddingY = 1 };
        var box = image.AnalyzeAutoCrop(expand).Bounds;
        if (image.AutoCrop(expand) && image.Size == size && box.X == expand.PaddingX && box.Y == expand.PaddingY)
            return $"auto-crop-expand: the {size} canvas is reported as changed but the content box {box} and its padding are the canvas";

        return string.Empty;
    }

    private static CubeLut CreateLut()
    {
        var text = new StringBuilder("LUT_3D_SIZE 3\n");
        for (var i = 0; i < 27; i++)
        {
            var (r, g, b) = (i % 3 / 2.0, i / 3 % 3 / 2.0, i / 9 / 2.0);
            text.Append(System.Globalization.CultureInfo.InvariantCulture, $"{g * b:F3} {1 - r:F3} {(r + b) / 2:F3}\n");
        }

        return CubeLut.Parse(text.ToString());
    }

    /// <summary>Returns an empty string, or "name: description" for a violated property; throws for exceptions.</summary>
    private static string CheckTiffTargetSize(byte[] input, DecodedSummary decoded)
    {
        // A level whose data are damaged fails like the page would; a level that is used has the pixel format of the page
        var target = new Size(Math.Max(1, decoded.Width / 3), Math.Max(1, decoded.Height / 5));
        using var image = Image.Load(input, new ImageDecodeOptions { Configuration = Configuration, Conversion = Conversion, CmykConversion = CmykConversion, CieLabConversion = CieLabConversion, TargetSize = target });
        if (image.Width < target.Width || image.Height < target.Height || image.Width > decoded.Width || image.Height > decoded.Height || image.PixelFormat != decoded.PixelFormat)
            return $"tiff-target-size: the target {target} gave a {image.Width}x{image.Height} {image.PixelFormat} image for a {decoded} page";

        return string.Empty;
    }

    /// <summary>Returns an empty string, or "name: description" for a violated property; throws for exceptions.</summary>
    private static string CheckHeifRegion(byte[] input, Image image, int variant)
    {
        // The area depends on the variant: at the top (the rows below it are not decoded), anywhere, or past the image
        var x = (variant * 7) % image.Width;
        var y = (variant & 4) is 0 ? (variant * 13) % image.Height : (variant * 3) % Math.Min(image.Height, 16);
        var region = new Rectangle(x, y, 1 + ((variant * 5) % 61), 1 + ((variant * 11) % 37));
        var area = Rectangle.Intersect(region, new Rectangle(0, 0, image.Width, image.Height));
        using var decoded = Image.Load(input, new ImageDecodeOptions { Configuration = Configuration, Conversion = Conversion, CmykConversion = CmykConversion, CieLabConversion = CieLabConversion, Region = region });
        if (decoded.Size != area.Size || decoded.PixelFormat != image.PixelFormat || decoded.Frames.Count != image.Frames.Count)
            return $"heif-region-geometry: the region {region} decodes as {decoded.Size} {decoded.PixelFormat} with {decoded.Frames.Count} frame(s), the area {area} of the {image.Size} {image.PixelFormat} image of {image.Frames.Count} frame(s) was expected";

        var bytesPerPixel = PixelFormats.GetBytesPerPixel(image.PixelFormat);
        var fullBytes = new byte[image.Width * image.Height * bytesPerPixel];
        image.Frames[0].CopyPixelBytesTo(fullBytes);
        var regionBytes = new byte[area.Width * area.Height * bytesPerPixel];
        decoded.Frames[0].CopyPixelBytesTo(regionBytes);
        for (var row = 0; row < area.Height; row++)
        {
            var expected = fullBytes.AsSpan((((area.Y + row) * image.Width) + area.X) * bytesPerPixel, area.Width * bytesPerPixel);
            if (!expected.SequenceEqual(regionBytes.AsSpan(row * area.Width * bytesPerPixel, area.Width * bytesPerPixel)))
                return $"heif-region-pixels: row {row} of the region {region} differs from the full decode";
        }

        return string.Empty;
    }

    /// <summary>Returns an empty string, or "name: description" for a violated property; throws for exceptions.</summary>
    private static string CheckPngScale(byte[] input, Image image, int variant)
    {
        var scale = 2 << ((variant >> 2) % 3);
        Image reduced;
        try
        {
            reduced = Image.Load(input, new ImageDecodeOptions { Configuration = Configuration, Conversion = Conversion, CmykConversion = CmykConversion, CieLabConversion = CieLabConversion, ScaleDenominator = scale });
        }
        catch (UnsupportedImageFeatureException exception) when (exception.Feature == "Scaled decoding")
        {
            // An image that is not interlaced, or an animation
            return string.Empty;
        }

        using (reduced)
        {
            var size = new Size((image.Width + scale - 1) / scale, (image.Height + scale - 1) / scale);
            if (image.IsAnimated || image.Frames.Count != 1 || reduced.Size != size || reduced.PixelFormat != image.PixelFormat || reduced.Frames.Count != 1)
                return $"png-scale-geometry: 1/{scale} decodes as {reduced.Size} {reduced.PixelFormat} with {reduced.Frames.Count} frame(s), {size} {image.PixelFormat} was expected for a {image.Size} image of {image.Frames.Count} frame(s)";

            var bytesPerPixel = PixelFormats.GetBytesPerPixel(image.PixelFormat);
            var fullBytes = new byte[image.Width * image.Height * bytesPerPixel];
            image.Frames[0].CopyPixelBytesTo(fullBytes);
            var reducedBytes = new byte[size.Width * size.Height * bytesPerPixel];
            reduced.Frames[0].CopyPixelBytesTo(reducedBytes);
            for (var y = 0; y < size.Height; y++)
            {
                for (var x = 0; x < size.Width; x++)
                {
                    var expected = fullBytes.AsSpan((((y * scale * image.Width) + (x * scale)) * bytesPerPixel), bytesPerPixel);
                    if (!expected.SequenceEqual(reducedBytes.AsSpan(((y * size.Width) + x) * bytesPerPixel, bytesPerPixel)))
                        return $"png-scale-pixels: the pixel ({x}, {y}) at 1/{scale} differs from the pixel ({x * scale}, {y * scale}) of the full decode";
                }
            }
        }

        return string.Empty;
    }

    /// <summary>Returns an empty string, or "name: description" for a violated property; throws for exceptions.</summary>
    private static string CheckJpegRegion(byte[] input, Image image, int variant)
    {
        // The scale and the area depend on the variant; an area may extend past the image
        var scale = 1 << ((variant >> 2) & 3);
        var x = (variant * 7) % image.Width;
        var y = (variant * 13) % image.Height;
        var region = new Rectangle(x, y, 1 + ((variant * 5) % 41), 1 + ((variant * 11) % 37));
        var options = new ImageDecodeOptions { Configuration = Configuration, Conversion = Conversion, CmykConversion = CmykConversion, CieLabConversion = CieLabConversion, ScaleDenominator = scale };
        Image full;
        try
        {
            full = scale == 1 ? image.Clone() : Image.Load(input, options);
        }
        catch (UnsupportedImageFeatureException exception) when (exception.Feature == "Scaled decoding")
        {
            // A lossless frame has no blocks to scale
            return string.Empty;
        }

        using (full)
        using (var decoded = Image.Load(input, new ImageDecodeOptions { Configuration = Configuration, Conversion = Conversion, CmykConversion = CmykConversion, CieLabConversion = CieLabConversion, ScaleDenominator = scale, Region = region }))
        {
            var area = Rectangle.FromLTRB(x / scale, y / scale, (Math.Min(region.Right, image.Width) + scale - 1) / scale, (Math.Min(region.Bottom, image.Height) + scale - 1) / scale);
            if (decoded.Size != area.Size || decoded.PixelFormat != full.PixelFormat || decoded.Frames.Count != 1)
                return $"jpeg-region-geometry: the region {region} at 1/{scale} decodes as {decoded.Size} {decoded.PixelFormat} with {decoded.Frames.Count} frame(s), the area {area} of the {full.Size} {full.PixelFormat} image was expected";

            var bytesPerPixel = PixelFormats.GetBytesPerPixel(full.PixelFormat);
            var fullBytes = new byte[full.Width * full.Height * bytesPerPixel];
            full.Frames[0].CopyPixelBytesTo(fullBytes);
            var regionBytes = new byte[area.Width * area.Height * bytesPerPixel];
            decoded.Frames[0].CopyPixelBytesTo(regionBytes);
            for (var row = 0; row < area.Height; row++)
            {
                var expected = fullBytes.AsSpan((((area.Y + row) * full.Width) + area.X) * bytesPerPixel, area.Width * bytesPerPixel);
                if (!expected.SequenceEqual(regionBytes.AsSpan(row * area.Width * bytesPerPixel, area.Width * bytesPerPixel)))
                    return $"jpeg-region-pixels: row {row} of the region {region} at 1/{scale} differs from the full decode";
            }
        }

        return string.Empty;
    }

    /// <summary>Returns an empty string, or "name: description" for a violated property; throws for exceptions.</summary>
    private static string CheckJpegRgba(byte[] input, Image image)
    {
        if (image.PixelFormat != PixelFormat.Rgb24 || image.Frames.Count != 1)
            return string.Empty;

        using var rgba = Image.Load<Rgba32>(input, new ImageDecodeOptions { Configuration = Configuration, Conversion = Conversion, CmykConversion = CmykConversion, CieLabConversion = CieLabConversion });
        if (rgba.Size != image.Size || rgba.Frames.Count != 1)
            return $"jpeg-rgba-geometry: the Rgba32 decode is {rgba.Size} with {rgba.Frames.Count} frame(s), the Rgb24 decode is {image.Size}";

        var pixelCount = image.Width * image.Height;
        var rgb = new byte[pixelCount * 3];
        image.Frames[0].CopyPixelBytesTo(rgb);
        var pixels = new byte[pixelCount * 4];
        rgba.Frames[0].CopyPixelBytesTo(pixels);
        for (var i = 0; i < pixelCount; i++)
        {
            if (pixels[4 * i] != rgb[3 * i] || pixels[(4 * i) + 1] != rgb[(3 * i) + 1] || pixels[(4 * i) + 2] != rgb[(3 * i) + 2] || pixels[(4 * i) + 3] != 255)
                return $"jpeg-rgba-pixels: pixel {i % image.Width}, {i / image.Width} of the Rgba32 decode is not the Rgb24 pixel with an opaque alpha";
        }

        return string.Empty;
    }

    /// <summary>Returns an empty string, or "name: description" for a violated property; throws for exceptions.</summary>
    private static string CheckLossyHeic(Image image, int variant)
    {
        // A corner of the first frame, at an effort and a quality of the variant: the efforts from 3 search the sample
        // adaptive offset, from 4 hide signs
        using var still = image.CloneFrame(0);
        still.Crop(new Rectangle(0, 0, Math.Min(still.Width, 40), Math.Min(still.Height, 40)));
        using var converted = still.CloneAs<Rgb24>(Conversion);
        var encoder = new HeicEncoder { MetadataHandling = MetadataHandling.Strip, Compression = HeicCompression.Lossy, Effort = (variant >> 4) % 7, Quality = 1 + ((variant >> 3) % 100) };
        using var output = new MemoryStream();
        converted.Save(output, encoder);
        using var reloaded = Image.Load<Rgb24>(output.ToArray(), new ImageDecodeOptions { Configuration = Configuration, Conversion = Conversion });
        if (reloaded.Width != converted.Width || reloaded.Height != converted.Height || reloaded.Frames.Count != 1)
            return $"lossy-heic-structure: the image of {converted.Width}x{converted.Height} written as lossy HEIC (effort {encoder.Effort}, quality {encoder.Quality}) decodes as {reloaded.Width}x{reloaded.Height} with {reloaded.Frames.Count} frame(s)";

        return string.Empty;
    }

    /// <summary>Returns an empty string, or "name: description" for a violated property; throws for exceptions.</summary>
    private static string CheckLosslessRoundTrip(Image image, int variant)
    {
        // A corner of the first frame, so that the slowest encoders stay fast whatever the size of the input
        using var still = image.CloneFrame(0);
        still.Crop(new Rectangle(0, 0, Math.Min(still.Width, 40), Math.Min(still.Height, 40)));
        var source = still.PixelFormat;
        var eightBit = source switch
        {
            PixelFormat.Rgba64 => PixelFormat.Rgba32,
            PixelFormat.Gray16 => PixelFormat.Gray8,
            _ => source,
        };
        var option = (variant >> 4) & 3;
        var alternative = (variant & 16) != 0;

        // An icon DIB whose alpha channel is entirely zero is read through its AND mask, which the encoder leaves clear
        // (IcoEntryDecoder: an all-transparent icon is never what the file means): such a corner is written as a PNG payload.
        // The DIB stores 8-bit alpha: a 16-bit alpha of 128 or less is 0 there (fuzz regression)
        var dibPayload = alternative && !IsFullyTransparentIn8Bits(still);

        // The layouts of black and white pixels (palettes of 1, 4 and 8 bits, run-length or not, PBM, TIFF bilevel) write
        // the corner reduced to black and white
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
            8 => (new PngEncoder { MetadataHandling = MetadataHandling.Strip, Interlaced = alternative, Optimization = option switch { 2 => PngOptimization.Layout, 3 => PngOptimization.MinimumSize, _ => PngOptimization.None } }, source),
            9 => (new IcoEncoder { MetadataHandling = MetadataHandling.Strip, Kind = (variant & 32) != 0 ? IconKind.Cursor : IconKind.Icon, PayloadFormat = dibPayload ? IconPayloadFormat.Dib : IconPayloadFormat.Png }, dibPayload ? eightBit : source),
            10 => (new AvifEncoder { MetadataHandling = MetadataHandling.Strip }, eightBit),
            _ => (new HeicEncoder { MetadataHandling = MetadataHandling.Strip }, eightBit),
        };

        using var converted = bilevel ? ToBlackAndWhite(still) : pixelFormat switch
        {
            PixelFormat.Rgba32 => (Image)still.CloneAs<Rgba32>(Conversion),
            PixelFormat.Bgra32 => still.CloneAs<Bgra32>(Conversion),
            PixelFormat.Rgb24 => still.CloneAs<Rgb24>(Conversion),
            PixelFormat.Rgba64 => still.CloneAs<Rgba64>(Conversion),
            PixelFormat.Gray8 => still.CloneAs<Gray8>(Conversion),
            _ => still.CloneAs<Gray16>(Conversion),
        };
        using var output = new MemoryStream();
        converted.Save(output, encoder);
        using var expected = converted.CloneAs<Rgba64>(Conversion);
        using var reloaded = Image.Load<Rgba64>(output.ToArray(), new ImageDecodeOptions { Configuration = Configuration, Conversion = Conversion });
        if (reloaded.Width != expected.Width || reloaded.Height != expected.Height || reloaded.Frames.Count != 1)
            return $"lossless-round-trip-structure: the {pixelFormat} image of {expected.Width}x{expected.Height} written as {encoder.Format} decodes as {reloaded.Width}x{reloaded.Height} with {reloaded.Frames.Count} frame(s)";

        if (FrameSummary.Capture(expected.Frames[0]).PixelHash != FrameSummary.Capture(reloaded.Frames[0]).PixelHash)
            return $"lossless-round-trip-pixels: the {pixelFormat} image of {expected.Width}x{expected.Height} written as {encoder.Format} ({encoder.GetType().Name}, variant {variant}) does not decode to the same pixels";

        if (encoder is TiffEncoder { Compression: TiffCompression.Deflate or TiffCompression.Lzw } tiff)
            return CheckTiffWorkers(expected, tiff, variant);

        return string.Empty;
    }

    /// <summary>
    /// Returns an empty string, or "name: description" for a violated property; throws for exceptions. The corner repeated
    /// over a page large enough for several workers (65,536 pixels) is written by 2 to 8 workers as by one: the batches of
    /// strips the workers compress change neither the bytes nor the order of the strips.
    /// </summary>
    private static string CheckTiffWorkers(Image<Rgba64> corner, TiffEncoder encoder, int variant)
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
        byte[] Save(int maxDegreeOfParallelism)
        {
            using var page = Image.ImportPixelData<Rgba64>(pixels, Side, Side, configuration: new ImageConfiguration { MaxDegreeOfParallelism = maxDegreeOfParallelism });
            using var output = new MemoryStream();
            page.Save(output, encoder);
            return output.ToArray();
        }

        if (!Save(1).AsSpan().SequenceEqual(Save(workers)))
            return $"tiff-workers: the {Side}x{Side} page written as {encoder.Compression} TIFF ({encoder.RowsPerStrip} rows per strip) by {workers} workers differs from the file of one worker";

        return string.Empty;
    }

    /// <summary>Returns an empty string, or "name: description" for a violated property; throws for exceptions.</summary>
    private static string CheckLossyAvif(Image image, int variant)
    {
        var option = variant / 12;
        using var still = image.CloneFrame(0);

        // The superblocks of the highest effort have 128 samples: its image has more than one, when the input is wide enough
        still.Crop(new Rectangle(0, 0, Math.Min(still.Width, option % 10 is 9 ? 136 : 40), Math.Min(still.Height, 40)));
        using var converted = still.CloneAs<Rgba32>(Conversion);
        var encoder = new AvifEncoder
        {
            MetadataHandling = MetadataHandling.Strip,
            Compression = AvifCompression.Lossy,
            Quality = (option * 23) % 101,
            Effort = option % 10,
            ChromaSubsampling = (AvifChromaSubsampling)(option % 4),
        };
        using var output = new MemoryStream();
        converted.Save(output, encoder);
        using var reloaded = Image.Load<Rgba32>(output.ToArray(), new ImageDecodeOptions { Configuration = Configuration, Conversion = Conversion });
        if (reloaded.Width != converted.Width || reloaded.Height != converted.Height || reloaded.Frames.Count != 1)
            return $"lossy-avif-structure: the image of {converted.Width}x{converted.Height} written as a lossy AVIF (variant {variant}) decodes as {reloaded.Width}x{reloaded.Height} with {reloaded.Frames.Count} frame(s)";

        return string.Empty;
    }

    /// <summary>Returns an empty string, or "name: description" for a violated property; throws for exceptions.</summary>
    private static string CheckNeighborhoodFilters(Image image, int variant)
    {
        // A corner of the first frame, so that the filters of large neighborhoods stay fast: the edge-preserving and radial
        // filters, the edge detectors, the unsharp mask and the transformations onto the same canvas keep the size and the
        // pixel format
        using var still = image.CloneFrame(0);
        still.Crop(new Rectangle(0, 0, Math.Min(still.Width, 48), Math.Min(still.Height, 48)));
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

        if (still.Size != size || still.PixelFormat != pixelFormat)
            return $"neighborhood-filters: the {size} {pixelFormat} image became {still.Size} {still.PixelFormat} (variant {variant})";

        // Linear-light filtering of the pixels without their color description (a profile that is not sRGB is refused), of
        // 8-bit and 16-bit samples, and the filtering of floating-point samples
        using var wide = still.CloneAs<Rgba64>(Conversion);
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
        if (filtered.Size != resized)
            return $"linear-light-filters: the {size} {filtered.PixelFormat} image became {filtered.Size} instead of {resized} (variant {variant})";

        // The percentiles of single-precision samples converted from 16-bit ones, counted by their ranks among the distinct
        // samples of the frame, are the converted percentiles of the 16-bit samples, selected a bit at a time up to a radius
        // of 4 to 10 (a conversion keeps the order of the samples)
        var radius = 3 + ((variant >> 7) % 9);
        var floatPercentile = (variant & 1) == 0 ? 50 : (variant >> 3) % 101;
        using var median16 = described.Clone();
        median16.PercentileFilter(radius, floatPercentile, mode);
        using var expectedMedian = median16.CloneAs<RgbaFloat>();
        using var medianFloat = described.CloneAs<RgbaFloat>();
        medianFloat.PercentileFilter(radius, floatPercentile, mode);
        var expectedBytes = new byte[size.Width * size.Height * 16];
        var actualBytes = new byte[expectedBytes.Length];
        expectedMedian.Frames[0].CopyPixelBytesTo(expectedBytes);
        medianFloat.Frames[0].CopyPixelBytesTo(actualBytes);
        if (!expectedBytes.AsSpan().SequenceEqual(actualBytes))
            return $"float-percentile: the percentile {floatPercentile} of radius {radius} ({mode}) of the {size} single-precision samples differs from the converted one of the 16-bit samples (variant {variant})";

        // The percentiles of 8-bit samples, selected a bit at a time up to a radius of 10 (15 with 256-bit vectors), are those
        // of the same samples widened to 16 bits, counted in histograms (widening keeps the order of the samples)
        var narrowRadius = 2 + ((variant >> 2) % 14);
        var percentile = (variant >> 4) % 101;
        using var narrow = described.CloneAs<Rgba32>();
        using var widened = narrow.CloneAs<Rgba64>();
        narrow.PercentileFilter(narrowRadius, percentile, mode);
        widened.PercentileFilter(narrowRadius, percentile, mode);
        using var expectedNarrow = widened.CloneAs<Rgba32>();
        var expectedNarrowBytes = new byte[size.Width * size.Height * 4];
        var actualNarrowBytes = new byte[expectedNarrowBytes.Length];
        expectedNarrow.Frames[0].CopyPixelBytesTo(expectedNarrowBytes);
        narrow.Frames[0].CopyPixelBytesTo(actualNarrowBytes);
        if (!expectedNarrowBytes.AsSpan().SequenceEqual(actualNarrowBytes))
            return $"narrow-percentile: the percentile {percentile} of radius {narrowRadius} ({mode}) of the {size} 8-bit samples differs from the one of the samples widened to 16 bits (variant {variant})";

        return string.Empty;
    }

    /// <summary>Returns an empty string, or "name: description" for a violated property; throws for exceptions.</summary>
    private static string CheckLossyJpegXl(Image image, int variant)
    {
        // The corner of CheckLosslessRoundTrip, at an effort that chooses the transforms by their cost (3 and above)
        using var still = image.CloneFrame(0);
        still.Crop(new Rectangle(0, 0, Math.Min(still.Width, 40), Math.Min(still.Height, 40)));
        using var converted = still.CloneAs<Rgba32>(Conversion);
        var encoder = new JpegXlEncoder
        {
            MetadataHandling = MetadataHandling.Strip,
            Compression = JpegXlCompression.Lossy,
            Quality = 10 + ((variant >> 4) % 91),
            Effort = 3 + (2 * ((variant >> 6) & 3)),
            Progressive = (variant & 256) != 0,
        };
        using var output = new MemoryStream();
        converted.Save(output, encoder);
        using var reloaded = Image.Load(output.ToArray(), new ImageDecodeOptions { Configuration = Configuration, Conversion = Conversion });
        if (reloaded.Width != converted.Width || reloaded.Height != converted.Height || reloaded.Frames.Count != 1)
            return $"lossy-jpegxl-structure: the image of {converted.Width}x{converted.Height} written as a lossy JPEG XL file (variant {variant}) decodes as {reloaded.Width}x{reloaded.Height} with {reloaded.Frames.Count} frame(s)";

        return string.Empty;
    }

    /// <summary>Reduces an image to black and white <see cref="Gray8"/> pixels: white where the sum of the colors (alpha ignored) is 384 or more.</summary>
    private static Image<Gray8> ToBlackAndWhite(Image image)
    {
        using var rgba = image.CloneAs<Rgba32>(Conversion);
        var colors = new Rgba32[rgba.Width * rgba.Height];
        rgba.Frames[0].CopyPixelDataTo(colors);
        var values = Array.ConvertAll(colors, color => new Gray8(color.R + color.G + color.B >= 384 ? byte.MaxValue : (byte)0));
        return Image.ImportPixelData<Gray8>(values, rgba.Width, rgba.Height, configuration: Configuration);
    }

    private static bool IsFullyTransparentIn8Bits(Image image)
    {
        if (!PixelFormats.HasAlpha(image.PixelFormat))
            return false;

        using var pixels = image.CloneAs<Rgba32>(Conversion);
        var values = new Rgba32[pixels.Width * pixels.Height];
        pixels.Frames[0].CopyPixelDataTo(values);
        return Array.TrueForAll(values, pixel => pixel.A == 0);
    }

    /// <summary>Returns an empty string, or "name: description" for a violated property; throws for exceptions.</summary>
    private static string CheckCollection(byte[] input, int variant, ImageFormat detected, Outcome<DecodedSummary> eager, Outcome<ImageInfo> full)
    {
        var fromSpan = CollectionSummary.Load(() => ImageCollection.Load(input, Configuration), variant);

        // From a stream that starts after a few unrelated bytes, read in short reads or not
        var prefix = (variant >> 5) & 3;
        var data = new byte[prefix + input.Length];
        data.AsSpan(0, prefix).Fill(0xA5);
        input.CopyTo(data, prefix);
        using var stream = new TestInputStream(data, prefix) { MaxBytesPerRead = (variant & 1) != 0 ? 1 + ((variant >> 4) % 7) : 0 };
        var fromStream = CollectionSummary.Load(() => ImageCollection.Load(stream, Configuration), variant);
        if (fromSpan.ToString() != fromStream.ToString() && fromSpan.Exception is not ImageResourceLimitException { Kind: ImageResourceLimitKind.EncodedBytes })
            return $"collection-span-stream: the collection loaded from a span is {fromSpan}, from a stream {fromStream}";

        // The collection tells the formats apart from the detection prefix: the detection of a file of the HEIF family
        // reads the brands that follow it when it has them, and reports a file type box the prefix cuts as AVIF
        var prefixFormat = Image.DetectFormat(input.AsSpan(0, Math.Min(input.Length, Image.FormatDetectionPrefixLength)));
        var isCollection = detected is ImageFormat.Tiff or ImageFormat.Ico or ImageFormat.Cur or ImageFormat.Pnm or ImageFormat.Dds;

        // A load and an identification of a Netpbm file read its first image only, and those of a DDS file its first
        // surface: the collection also reads the images that follow it, which can be malformed or missing
        var loadReadsEveryEntry = detected is not (ImageFormat.Pnm or ImageFormat.Dds);
        switch (fromSpan.Exception)
        {
            case null when !isCollection:
                return $"collection-single-image: a {detected} input is loaded as a collection {fromSpan}";

            case not null and not UnknownImageFormatException when prefixFormat == ImageFormat.Unknown && !IsGenericLargeSizeFileType(input):
                return $"collection-unknown-signature: DetectFormat returned Unknown but the collection {Describe(fromSpan.Exception)}";

            case not null and not UnsupportedImageFeatureException when prefixFormat != ImageFormat.Unknown && !isCollection:
                return $"collection-single-image: a {prefixFormat} input is rejected with {Describe(fromSpan.Exception)} instead of UnsupportedImageFeatureException";

            case not null when eager.Succeeded && isCollection && loadReadsEveryEntry && full.Succeeded:
                return $"collection-failure-but-load: the eager load succeeded ({eager.Value}) but the collection {Describe(fromSpan.Exception)}";
        }

        // The collection and the full identification walk the same structure: every entry
        if (isCollection && loadReadsEveryEntry && fromSpan.Succeeded != full.Succeeded && fromSpan.Exception is not ImageResourceLimitException && full.Exception is not ImageResourceLimitException)
            return $"collection-full-identify: the full identification {Describe(full.Exception)} but the collection {Describe(fromSpan.Exception)}";

        if (fromSpan.Exception is not null)
            return string.Empty;

        if (fromSpan.Format != detected)
            return $"collection-format: the collection reports {fromSpan.Format}, DetectFormat {detected}";

        if (full.Value?.CollectionEntryCount is { } count && count != fromSpan.Entries.Count)
            return $"collection-count: the identification reports {count} entries, the collection {fromSpan}";

        if (fromSpan.Entries.Count == 0)
            return eager.Succeeded ? $"collection-empty: the eager load succeeded ({eager.Value}) but the collection has no entry" : string.Empty;

        // The default entry: the first page, or the largest representation (then the deepest, which the description of
        // an entry does not tell apart from the other representations of that size)
        var largest = fromSpan.Entries.Max(entry => (long)entry.Width * entry.Height);
        List<int> candidates = detected is ImageFormat.Tiff or ImageFormat.Pnm or ImageFormat.Dds ? [0] : Enumerable.Range(0, fromSpan.Entries.Count).Where(index => (long)fromSpan.Entries[index].Width * fromSpan.Entries[index].Height == largest).ToList();
        if (candidates.Exists(index => index >= CollectionSummary.MaxDecodedEntries))
            return string.Empty;

        if (eager.Succeeded)
        {
            var decoded = eager.Value!;
            if (!candidates.Exists(index => fromSpan.Entries[index].Decoded is { } entry && entry.Width == decoded.Width && entry.Height == decoded.Height && entry.PixelFormat == decoded.PixelFormat && entry.Frame.PixelHash == decoded.Frames[0].PixelHash))
                return $"collection-default-entry: the eager load ({decoded}) is none of the entries {string.Join(", ", candidates)} of the collection {fromSpan}";
        }
        else if (candidates.Count == 1 && fromSpan.Entries[candidates[0]].Decoded is not null && !IsLiveAllocationLimit(eager.Exception))
        {
            return $"collection-default-entry-decoded: the eager load {Describe(eager.Exception)} but the entry {candidates[0]} of the collection decodes ({fromSpan})";
        }

        return string.Empty;
    }

    private static async Task<string> CheckInterruptedDecodingAsync(byte[] input, int variant, int frameCount)
    {
        var options = new ImageDecodeOptions { Configuration = Configuration, Conversion = Conversion, CmykConversion = CmykConversion, CieLabConversion = CieLabConversion };
        using (var cancellation = new CancellationTokenSource())
        {
            // The token is cancelled when the reading of the file reaches a position: an eighth to seven eighths of the file
            await using var stream = new TestInputStream(input)
            {
                Seekable = (variant & 1) is 0,
                MaxBytesPerRead = 1024,
                CancellationSource = cancellation,
                CancelAtPosition = Math.Max(1, (long)input.Length * (1 + ((variant >> 1) % 7)) / 8),
            };
            try
            {
                using var image = await Image.LoadAsync<Rgba64>(stream, options, cancellation.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
            }
            catch (ImageException)
            {
            }
        }

        if (frameCount >= 2)
        {
            // Some of the images of a sequence, then the reader is disposed
            await using var stream = new TestInputStream(input);
            using var reader = Image.OpenReader<Rgba64>(stream, new ImageReaderOptions { Configuration = Configuration, Conversion = Conversion, CmykConversion = CmykConversion, CieLabConversion = CieLabConversion });
            var count = 1 + ((variant >> 4) % (frameCount - 1));
            for (var i = 0; i < count; i++)
            {
                using var frame = reader.ReadFrame();
                if (frame is null)
                    break;
            }
        }

        return "";
    }

    private static bool IsHeifFamily(ImageFormat format) => format is ImageFormat.Avif or ImageFormat.Heic;

    private static bool IsLiveAllocationLimit(Exception? exception) => exception is ImageResourceLimitException { Kind: ImageResourceLimitKind.LiveAllocationBytes };

    private static string Describe(Exception? exception) => exception is null ? "succeeded" : $"threw {exception.GetType().Name}: {exception.Message}";

    private static string Describe<T>(Outcome<T> outcome)
        where T : class
        => outcome.Succeeded ? $"succeeded ({outcome.Value})" : Describe(outcome.Exception);

    private static string Describe(ImageInfo? info) => info is null ? "none" : FormattableString.Invariant($"{info.Format} {info.Width}x{info.Height} {info.PixelFormat} frames={info.FrameCount} poster={info.HasPosterFrame}");

    /// <summary>
    /// Decodes an OpenEXR file with the options that the default options lack (<see cref="CreateOpenExrConfiguration"/>), as a
    /// whole and as each part it seems to name: the identifications, the eager load and the reader agree, and a file that
    /// the default options decode decodes the same.
    /// </summary>
    private static FuzzFailure? CheckOpenExrOptions(PoolAudit audit, byte[] input, int variant, Outcome<DecodedSummary> defaultLoad)
    {
        string?[] parts = [null, .. FindOpenExrPartNames(input)];
        foreach (var part in parts)
        {
            var configuration = CreateOpenExrConfiguration(part);
            var prefix = part is null ? "exr-options-" : "exr-part-";
            var header = Run(audit, prefix + "identify-header", () => Image.Identify(input, new ImageIdentifyOptions { Configuration = configuration, Mode = ImageIdentifyMode.Header }));
            if (header.Failure is not null)
                return header.Failure;

            var full = Run(audit, prefix + "identify-full", () => Image.Identify(input, new ImageIdentifyOptions { Configuration = configuration, Mode = ImageIdentifyMode.FullScan }));
            if (full.Failure is not null)
                return full.Failure;

            var eager = Run(audit, prefix + "load", () =>
            {
                using var image = Image.Load(input, new ImageDecodeOptions { Configuration = configuration, Conversion = Conversion });
                return DecodedSummary.Capture(image);
            });
            if (eager.Failure is not null)
                return eager.Failure;

            var typed = Run(audit, prefix + "load-rgba64", () =>
            {
                using var image = Image.Load<Rgba64>(input, new ImageDecodeOptions { Configuration = configuration, Conversion = Conversion });
                return DecodedSummary.Capture(image);
            });
            if (typed.Failure is not null)
                return typed.Failure;

            var sequential = Run(audit, prefix + "reader", () => ReadAllAsync(input, variant, configuration).GetAwaiter().GetResult());
            if (sequential.Failure is not null)
                return sequential.Failure;

            var context = part is null ? "with the OpenEXR options" : $"with the OpenEXR options for the part '{part}'";
            if (header.Exception is not null)
            {
                foreach (var (name, succeeded) in new[] { ("identify-full", full.Succeeded), ("load", eager.Succeeded), ("reader", sequential.Succeeded) })
                {
                    if (succeeded)
                        return FuzzFailure.Property(prefix + "header-failure-but-" + name, $"Header identification {context} failed ({Describe(header.Exception)}) but {name} succeeded");
                }
            }

            if (eager.Succeeded)
            {
                var decoded = eager.Value!;
                if (full.Value is not { } info || info.Width != decoded.Width || info.Height != decoded.Height || info.PixelFormat != decoded.PixelFormat
                    || header.Value!.Width != decoded.Width || header.Value.Height != decoded.Height || header.Value.PixelFormat != decoded.PixelFormat)
                {
                    return FuzzFailure.Property(prefix + "identify-mismatch", $"Identify {context} (header {Describe(header.Value)}, full {Describe(full.Value)}) disagrees with the load ({decoded})");
                }

                // The options only change what the default options reject: a file that they decode decodes the same
                if (defaultLoad.Succeeded && !defaultLoad.Value!.Matches(decoded))
                    return FuzzFailure.Property(prefix + "default-mismatch", $"The load {context} ({decoded}) differs from the load with the default options ({defaultLoad.Value})");
            }

            var rejectsFloatingPointSamples = eager.Succeeded && typed.Exception is UnsupportedImageFeatureException { Feature: "Not-a-number samples" or "Out-of-range samples" };
            if (eager.Succeeded != typed.Succeeded && !rejectsFloatingPointSamples && !IsLiveAllocationLimit(eager.Exception) && !IsLiveAllocationLimit(typed.Exception))
                return FuzzFailure.Property(prefix + "typed-untyped", $"Untyped load {context} {Describe(eager)}, Rgba64 load {Describe(typed)}");

            if (typed.Succeeded && sequential.Succeeded)
            {
                if (!typed.Value!.Matches(sequential.Value!))
                    return FuzzFailure.Property(prefix + "eager-sequential", $"Eager Rgba64 load {context} {typed.Value} differs from the reader {sequential.Value}");
            }
            else if (typed.Succeeded && !IsLiveAllocationLimit(sequential.Exception))
            {
                return FuzzFailure.Property(prefix + "eager-ok-reader-failed", $"Eager Rgba64 load {context} succeeded ({typed.Value}) but the reader {Describe(sequential.Exception)}");
            }
            else if (sequential.Succeeded && !IsLiveAllocationLimit(typed.Exception))
            {
                return FuzzFailure.Property(prefix + "clean-end-on-malformed-data", $"Eager Rgba64 load {context} {Describe(typed.Exception)} but the reader ended cleanly after {sequential.Value}");
            }
        }

        return null;
    }

    /// <summary>
    /// The options that reach what the default options reject: a part, deep data (flattened), channels outside the root layer
    /// (ignored), a data window that leaves the display window (cropped). They change nothing for a file that the default
    /// options decode.
    /// </summary>
    internal static ImageConfiguration CreateOpenExrConfiguration(string? part) => new()
    {
        Limits = Configuration.Limits,
        OpenExrDecoding = new OpenExrDecodingOptions
        {
            Part = part,
            DeepData = OpenExrDeepDataMode.Flatten,
            Layer = "",
            WindowMode = OpenExrWindowMode.CropToDisplayWindow,
        },
    };

    /// <summary>The values of the first "name" attributes of the headers (at most four), found by their bytes: a mutated file has no reliable structure.</summary>
    internal static List<string> FindOpenExrPartNames(ReadOnlySpan<byte> input)
    {
        var names = new List<string>();
        var marker = "name\0string\0"u8;
        var offset = 0;
        while (names.Count < 4)
        {
            var index = input[offset..].IndexOf(marker);
            if (index < 0)
                break;

            var start = offset + index + marker.Length;
            if (start + 4 > input.Length)
                break;

            var length = BinaryPrimitives.ReadInt32LittleEndian(input[start..]);
            if (length is >= 0 and <= 256 && start + 4 + length <= input.Length)
            {
                var name = Encoding.UTF8.GetString(input.Slice(start + 4, length));
                if (!names.Contains(name, StringComparer.Ordinal))
                {
                    names.Add(name);
                }
            }

            offset = start;
        }

        return names;
    }

    private static async Task<DecodedSummary> ReadAllAsync(byte[] input, int variant, ImageConfiguration? configuration = null)
    {
        var shortReads = (variant & 1) != 0;
        var useInto = (variant & 2) != 0;
        var asynchronous = (variant & 4) != 0;
        var readPoster = (variant & 8) == 0;
        var readRefinements = (variant & 128) != 0;
        await using var stream = new TestInputStream(input)
        {
            Seekable = !shortReads,
            MaxBytesPerRead = shortReads ? 1 + (variant >> 4) % 7 : 0,
            ForbidSynchronousReads = asynchronous,
            ForbidAsynchronousReads = !asynchronous,
        };
        var options = new ImageReaderOptions { Configuration = configuration ?? Configuration, Conversion = Conversion, CmykConversion = CmykConversion, CieLabConversion = CieLabConversion };
        using var reader = await OpenReaderAsync(stream, options, asynchronous).ConfigureAwait(false);
        var info = reader.Info;
        FrameSummary? poster = null;
        if (readPoster && info.HasPosterFrame == true)
        {
            using var posterImage = asynchronous ? await reader.ReadPosterFrameAsync().ConfigureAwait(false) : reader.ReadPosterFrame();
            poster = posterImage is null ? null : FrameSummary.Capture(posterImage.Frames[0]);
        }

        var frames = new List<FrameSummary>();
        if (readRefinements)
        {
            await ReadRefinementsAsync(reader, frames, asynchronous).ConfigureAwait(false);
        }

        Image<Rgba64>? destination = null;
        try
        {
            while (true)
            {
                if (useInto && destination is not null)
                {
                    var read = asynchronous ? await reader.ReadFrameIntoAsync(destination).ConfigureAwait(false) : reader.ReadFrameInto(destination);
                    if (!read)
                        break;

                    frames.Add(FrameSummary.Capture(destination.Frames[0]));
                    continue;
                }

                var frame = asynchronous ? await reader.ReadFrameAsync().ConfigureAwait(false) : reader.ReadFrame();
                if (frame is null)
                    break;

                frames.Add(FrameSummary.Capture(frame.Frames[0]));
                if (useInto)
                {
                    destination = frame;
                }
                else
                {
                    frame.Dispose();
                }
            }
        }
        finally
        {
            destination?.Dispose();
        }

        if (reader.FramesRead != frames.Count)
            throw new UnreachableException($"FramesRead is {reader.FramesRead}, {frames.Count} frames were read");

        // When the poster is not requested, the eager load still reports it: the reader skipped it (and validated it)
        return new DecodedSummary(info.Width, info.Height, PixelFormat.Rgba64, frames, readPoster ? poster : null, comparePoster: readPoster);
    }

    /// <summary>Reads every frame through every rendering of it, coarse ones included: the last one is the frame of the eager load.</summary>
    private static async Task ReadRefinementsAsync(ImageReader<Rgba64> reader, List<FrameSummary> frames, bool asynchronous)
    {
        using var destination = new Image<Rgba64>(reader.Info.Width, reader.Info.Height);
        while (true)
        {
            FrameRefinement? refinement;
            var renderings = 0;
            do
            {
                refinement = asynchronous ? await reader.ReadFrameRefinementIntoAsync(destination).ConfigureAwait(false) : reader.ReadFrameRefinementInto(destination);
                if (refinement is not null && (refinement.Downsampling < 1 || refinement.CompletedPasses < 0 || ++renderings > 64))
                    throw new UnreachableException($"Refinement {renderings} has the downsampling {refinement.Downsampling} and {refinement.CompletedPasses} passes");
            }
            while (refinement is { IsFinal: false });

            if (refinement is null)
            {
                if (renderings != 0)
                    throw new UnreachableException("The reader ended a frame without its final refinement");

                return;
            }

            frames.Add(FrameSummary.Capture(destination.Frames[0]));
        }
    }

    private static async Task<ImageReader<Rgba64>> OpenReaderAsync(Stream stream, ImageReaderOptions options, bool asynchronous)
    {
        if (asynchronous)
            return await Image.OpenReaderAsync<Rgba64>(stream, options).ConfigureAwait(false);

        return Image.OpenReader<Rgba64>(stream, options);
    }

    private static Outcome<T> Run<T>(PoolAudit audit, string operation, Func<T> action)
        where T : class
    {
        T? value = null;
        Exception? exception = null;
        try
        {
            value = action();
        }
        catch (Exception ex)
        {
            exception = ex;
        }

        var leak = audit.Verify();
        if (leak is not null)
            return new Outcome<T>(value, exception, FuzzFailure.Property(operation + "-resources", $"{operation} {Describe(exception)}; {leak}"));

        if (exception is not null and not ImageException)
            return new Outcome<T>(value, exception, FuzzFailure.FromException(operation, exception));

        return new Outcome<T>(value, exception, Failure: null);
    }

    private sealed record Outcome<T>(T? Value, Exception? Exception, FuzzFailure? Failure)
        where T : class
    {
        public bool Succeeded => Exception is null;
    }

    /// <summary>What a collection describes and decodes, comparable as text; throws only for undocumented exceptions.</summary>
    private sealed class CollectionSummary
    {
        public const int MaxDecodedEntries = 8;

        public Exception? Exception { get; private init; }

        public ImageFormat Format { get; private init; }

        public bool Succeeded => Exception is null;

        public List<EntrySummary> Entries { get; } = [];

        public static CollectionSummary Load(Func<ImageCollection> load, int variant)
        {
            ImageCollection collection;
            try
            {
                collection = load();
            }
            catch (ImageException exception)
            {
                return new CollectionSummary { Exception = exception };
            }

            using (collection)
            {
                // The first entries are decoded in an order the variant chooses: each entry is also decoded after the others
                var count = collection.Count;
                var decodedCount = Math.Min(count, MaxDecodedEntries);
                var outcomes = new (DecodedEntry? Decoded, string? Error)[decodedCount];
                for (var i = 0; i < decodedCount; i++)
                {
                    var index = (variant & 2) != 0 ? decodedCount - 1 - i : i;
                    try
                    {
                        using var image = collection[index].Decode(new ImageDecodeOptions { Configuration = Configuration, Conversion = Conversion, CmykConversion = CmykConversion, CieLabConversion = CieLabConversion });
                        if (image.Frames.Count != 1 || image.PosterFrame is not null || image.IsAnimated)
                            throw new UnreachableException($"The entry {index} decodes as {image.Frames.Count} frame(s), animated: {image.IsAnimated}");

                        outcomes[index] = (new DecodedEntry(image.Width, image.Height, image.PixelFormat, FrameSummary.Capture(image.Frames[0])), null);
                    }
                    catch (ImageException exception)
                    {
                        outcomes[index] = (null, exception.GetType().Name);
                    }
                }

                var result = new CollectionSummary { Format = collection.Format };
                for (var i = 0; i < count; i++)
                {
                    var entry = collection[i];
                    var description = FormattableString.Invariant($"{entry.Size.Width}x{entry.Size.Height} {entry.PixelFormat} {entry.ColorModel} {entry.BitsPerComponent} {entry.MayHaveTransparency} {entry.PayloadFormat} {entry.Hotspot}");
                    var (decoded, error) = i < decodedCount ? outcomes[i] : (null, "not decoded");
                    result.Entries.Add(new EntrySummary(entry.Size.Width, entry.Size.Height, description, decoded, error));
                }

                return result;
            }
        }

        public override string ToString()
            => Exception is not null ? Exception.GetType().Name : $"{Format} [{string.Join("; ", Entries)}]";
    }

    private sealed record EntrySummary(int Width, int Height, string Description, DecodedEntry? Decoded, string? Error)
    {
        public override string ToString() => $"{Description} -> {(Decoded is { } decoded ? $"{decoded.Width}x{decoded.Height} {decoded.PixelFormat} {decoded.Frame.PixelHash}" : Error)}";
    }

    private sealed record DecodedEntry(int Width, int Height, PixelFormat PixelFormat, FrameSummary Frame);

    private sealed record FrameSummary(int Width, int Height, FrameDuration Duration, string PixelHash)
    {
        public static FrameSummary Capture(ImageFrame frame)
        {
            var bytes = new byte[frame.Width * frame.Height * PixelFormats.GetBytesPerPixel(frame.PixelFormat)];
            frame.CopyPixelBytesTo(bytes);
            return new FrameSummary(frame.Width, frame.Height, frame.Metadata.Duration, Convert.ToHexString(SHA256.HashData(bytes))[..16]);
        }
    }

    private sealed class DecodedSummary(int width, int height, PixelFormat pixelFormat, IReadOnlyList<FrameSummary> frames, FrameSummary? poster, bool comparePoster)
    {
        public int Width { get; } = width;

        public int Height { get; } = height;

        public PixelFormat PixelFormat { get; } = pixelFormat;

        public IReadOnlyList<FrameSummary> Frames { get; } = frames;

        public FrameSummary? Poster { get; } = poster;

        public bool ComparePoster { get; } = comparePoster;

        public static DecodedSummary Capture(Image image)
        {
            var frames = new List<FrameSummary>();
            foreach (var frame in image.Frames)
            {
                frames.Add(FrameSummary.Capture(frame));
            }

            return new DecodedSummary(image.Width, image.Height, image.PixelFormat, frames, image.PosterFrame is { } poster ? FrameSummary.Capture(poster) : null, comparePoster: true);
        }

        public bool Matches(DecodedSummary other)
        {
            if (Width != other.Width || Height != other.Height || PixelFormat != other.PixelFormat || !Frames.SequenceEqual(other.Frames))
                return false;

            return !ComparePoster || !other.ComparePoster || Equals(Poster, other.Poster);
        }

        public override string ToString()
            => FormattableString.Invariant($"{Width}x{Height} {PixelFormat}, {Frames.Count} frame(s) [{string.Join(", ", Frames.Select(frame => $"{frame.Duration}:{frame.PixelHash}"))}], poster {(ComparePoster ? Poster?.PixelHash ?? "none" : "not read")}");
    }
}
