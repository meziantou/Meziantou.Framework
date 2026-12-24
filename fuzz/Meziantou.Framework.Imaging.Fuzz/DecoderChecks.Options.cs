using System.Buffers.Binary;
using System.Text;
using Meziantou.Framework.Fuzzing;

namespace Meziantou.Framework.Imaging.Fuzz;

/// <summary>
/// The decoding options, on an input that the default options decode:
/// <list type="bullet">
/// <item><description><see cref="ImageDecodeOptions.FrameLimit"/> returns the first frame of the load;</description></item>
/// <item><description><see cref="ImageDecodeOptions.Region"/> gives the pixels of the load in the area for the formats that
/// decode an area (JPEG, JPEG 2000, TIFF, AVIF and HEIC), also at a reduced scale for JPEG and JPEG 2000, and is refused by the others;</description></item>
/// <item><description><see cref="ImageDecodeOptions.ScaleDenominator"/> gives the size it documents, or is refused; an
/// interlaced PNG image has the pixels of the load at the top left of each block;</description></item>
/// <item><description><see cref="ImageDecodeOptions.TargetSize"/> gives an image between the target and the load (a TIFF
/// reduced-resolution image can be damaged where the page is not);</description></item>
/// <item><description>the lenient decoding of a JPEG file changes nothing for a file that the strict decoding accepts, and
/// its loads and its reader agree for the others;</description></item>
/// <item><description>a JPEG file recompressed as a JPEG XL file comes back byte for byte, and the reconstruction of a JPEG XL
/// file writes nothing when it fails;</description></item>
/// <item><description>the OpenEXR options that reach what the default options reject (a part, deep data, other layers, a
/// data window outside the display window) decode the same as the default options, and the reader with these options agrees
/// with the load.</description></item>
/// </list>
/// The bytes of the input choose the area, the scale and the target.
/// </summary>
internal static partial class DecoderChecks
{
    private static void CheckOptions(byte[] input, ImageFormat detected, DecodedSummary decoded)
    {
        var variant = GetVariant(input);
        using var image = Image.Load(input, DecodeOptions);

        // A frame limit selects a prefix: the remaining frames are not read
        using (var first = Image.Load(input, WithOptions(frameLimit: 1)))
        {
            FuzzAssert.True(first.Frames.Count == 1 && FrameSummary.Capture(first.Frames[0]).Equals(decoded.Frames[0]), $"FrameLimit = 1 returned {first.Frames.Count} frame(s) that differ from the first frame of {decoded}");
        }

        switch (variant % 3)
        {
            case 0:
                CheckRegion(input, detected, image, variant);
                break;
            case 1:
                CheckScale(input, detected, image, variant);
                break;
            default:
                CheckTargetSize(input, detected, image, variant);
                break;
        }
    }

    private static void CheckRegion(byte[] input, ImageFormat detected, Image image, int variant)
    {
        // An area that meets the image, and may extend past it
        var region = new Rectangle((variant * 7) % image.Width, (variant * 13) % image.Height, 1 + ((variant * 5) % 61), 1 + ((variant * 11) % 37));
        var area = Rectangle.Intersect(region, new Rectangle(0, 0, image.Width, image.Height));
        if (detected is not (ImageFormat.Jpeg or ImageFormat.Jpeg2000 or ImageFormat.Tiff or ImageFormat.Avif or ImageFormat.Heic))
        {
            var refused = Catch(() => Image.Load(input, WithOptions(region: region)));
            FuzzAssert.True(refused is UnsupportedImageFeatureException, $"A {detected} file decodes the region {region}: {Describe(refused)}");
            return;
        }

        // JPEG and JPEG 2000 files decode an area of the image at a reduced scale too
        var scale = detected is ImageFormat.Jpeg or ImageFormat.Jpeg2000 ? 1 << ((variant >> 2) & 3) : 1;
        Image full;
        if (scale == 1)
        {
            full = image.Clone();
        }
        else
        {
            try
            {
                full = Image.Load(input, WithOptions(scale: scale));
            }
            catch (UnsupportedImageFeatureException exception) when (exception.Feature == "Scaled decoding")
            {
                // A lossless frame has no blocks to scale, and a JPEG 2000 file has a smallest resolution level
                return;
            }
        }

        using (full)
        {
            // The region decode skips blocks, rows and tiles: it succeeds when the full decode does
            using var decoded = Image.Load(input, WithOptions(region: region, scale: scale));
            var scaledArea = Rectangle.FromLTRB(area.X / scale, area.Y / scale, (area.Right + scale - 1) / scale, (area.Bottom + scale - 1) / scale);
            if (detected == ImageFormat.Jpeg2000 && scale > 1)
            {
                scaledArea = GetReferenceGridArea(input, area, full.Size, scale);
            }

            FuzzAssert.True(decoded.Size == scaledArea.Size && decoded.PixelFormat == full.PixelFormat && decoded.Frames.Count == full.Frames.Count, $"The region {region} at 1/{scale} of a {detected} file decodes as {decoded.Size} {decoded.PixelFormat} with {decoded.Frames.Count} frame(s), the area {scaledArea} of the {full.Size} {full.PixelFormat} image of {full.Frames.Count} frame(s) was expected");
            CheckArea(full.Frames[0], decoded.Frames[0], scaledArea, $"the region {region} at 1/{scale} of a {detected} file");
        }
    }

    /// <summary>
    /// Gets the pixels of an area of a JPEG 2000 image that is reduced on its reference grid: an area from <c>x</c> to
    /// <c>r</c> of an image at <c>x0</c> goes from <c>ceil((x0 + x) / scale) - ceil(x0 / scale)</c> to
    /// <c>ceil((x0 + r) / scale) - ceil(x0 / scale)</c>, and has at least one pixel.
    /// </summary>
    private static Rectangle GetReferenceGridArea(byte[] input, Rectangle area, Size reduced, int scale)
    {
        // The offset of the image follows SOC, the marker, the length and the capabilities of SIZ, and the size of the grid
        var siz = input.AsSpan().IndexOf([(byte)0xFF, (byte)0x4F, (byte)0xFF, (byte)0x51]);
        var x0 = BinaryPrimitives.ReadUInt32BigEndian(input.AsSpan(siz + 16));
        var y0 = BinaryPrimitives.ReadUInt32BigEndian(input.AsSpan(siz + 20));
        var (left, right) = GetRange(x0, area.X, area.Right, reduced.Width);
        var (top, bottom) = GetRange(y0, area.Y, area.Bottom, reduced.Height);
        return Rectangle.FromLTRB(left, top, right, bottom);

        (int Start, int End) GetRange(long origin, int start, int end, int length)
        {
            var first = Divide(origin);
            var from = Math.Min((int)(Divide(origin + start) - first), length - 1);
            return (from, Math.Max(from + 1, (int)(Divide(origin + end) - first)));
        }

        long Divide(long value) => (value + scale - 1) / scale;
    }

    /// <summary>
    /// Checks the lenient decoding of a JPEG file, which reads files without Huffman tables: it has the pixels of the strict
    /// decoding when that one succeeds; otherwise the untyped load, the typed one and the reader still agree.
    /// </summary>
    private static void CheckLenientDecoding(byte[] input, Outcome<DecodedSummary> strict, Outcome<DecodedSummary> strictTyped)
    {
        var configuration = new ImageConfiguration { Limits = Configuration.Limits, DecodingStrictness = DecodingStrictness.Lenient };
        var options = new ImageDecodeOptions { Configuration = configuration, Conversion = DecodeOptions.Conversion, CmykConversion = DecodeOptions.CmykConversion };
        var eager = Run(() =>
        {
            using var image = Image.Load(input, options);
            return DecodedSummary.Capture(image);
        });
        var typed = Run(() =>
        {
            using var image = Image.Load<Rgba64>(input, options);
            return DecodedSummary.Capture(image);
        });
        FuzzAssert.True(!strict.Succeeded || (eager.Succeeded && strict.Value!.Matches(eager.Value!)), $"The strict load ({strict.Value}) differs from the lenient one ({eager.Value}, {Describe(eager.Exception)})");
        FuzzAssert.True(!strictTyped.Succeeded || (typed.Succeeded && strictTyped.Value!.Matches(typed.Value!)), $"The strict Rgba64 load ({strictTyped.Value}) differs from the lenient one ({typed.Value}, {Describe(typed.Exception)})");
        FuzzAssert.True(eager.Succeeded == typed.Succeeded || IsLiveAllocationLimit(eager.Exception) || IsLiveAllocationLimit(typed.Exception), $"The lenient load {Describe(eager.Exception)}, the lenient Rgba64 load {Describe(typed.Exception)}");
        if (typed.Succeeded)
        {
            var readerOptions = new ImageReaderOptions { Configuration = configuration, Conversion = DecodeOptions.Conversion, CmykConversion = DecodeOptions.CmykConversion };
            var sequential = Run(() => ReadAll(input, readerOptions).GetAwaiter().GetResult());
            FuzzAssert.True(sequential.Succeeded ? typed.Value!.Matches(sequential.Value!) : IsLiveAllocationLimit(sequential.Exception), $"The lenient Rgba64 load ({typed.Value}) differs from the reader ({sequential.Value}, {Describe(sequential.Exception)})");
        }
    }

    private static void CheckScale(byte[] input, ImageFormat detected, Image image, int variant)
    {
        var scale = 2 << ((variant >> 2) % 3);
        Image reduced;
        try
        {
            reduced = Image.Load(input, WithOptions(scale: scale));
        }
        catch (UnsupportedImageFeatureException)
        {
            // A format, or a file, that only decodes at full resolution
            return;
        }

        using (reduced)
        {
            var size = reduced.Size;
            FuzzAssert.True(IsScaledSize(size, image.Size, scale, detected) && reduced.PixelFormat == image.PixelFormat && reduced.Frames.Count == image.Frames.Count, $"1/{scale} of a {image.Size} {image.PixelFormat} {detected} image of {image.Frames.Count} frame(s) decodes as {size} {reduced.PixelFormat} with {reduced.Frames.Count} frame(s)");

            // An interlaced PNG image keeps the pixel at the top left of each block, from its first Adam7 passes
            if (detected == ImageFormat.Png)
            {
                var bytesPerPixel = PixelFormats.GetBytesPerPixel(image.PixelFormat);
                var full = GetFrameBytes(image.Frames[0]);
                var pixels = GetFrameBytes(reduced.Frames[0]);
                for (var y = 0; y < size.Height; y++)
                {
                    for (var x = 0; x < size.Width; x++)
                    {
                        var expected = full.AsSpan(((y * scale * image.Width) + (x * scale)) * bytesPerPixel, bytesPerPixel);
                        FuzzAssert.True(expected.SequenceEqual(pixels.AsSpan(((y * size.Width) + x) * bytesPerPixel, bytesPerPixel)), $"The pixel ({x}, {y}) at 1/{scale} differs from the pixel ({x * scale}, {y * scale}) of the full decode");
                    }
                }
            }
        }
    }

    private static void CheckTargetSize(byte[] input, ImageFormat detected, Image image, int variant)
    {
        var target = new Size(Math.Max(1, image.Width / (1 + (variant % 9))), Math.Max(1, image.Height / (1 + ((variant >> 4) % 9))));
        Image reduced;
        try
        {
            reduced = Image.Load(input, WithOptions(targetSize: target));
        }
        catch (ImageException) when (detected == ImageFormat.Tiff)
        {
            // A reduced-resolution image of a TIFF page has data of its own, which can be damaged where the page is not
            return;
        }

        using (reduced)
        {
            FuzzAssert.True(reduced.Width >= target.Width && reduced.Height >= target.Height && reduced.Width <= image.Width && reduced.Height <= image.Height && reduced.PixelFormat == image.PixelFormat, $"The target {target} gives a {reduced.Size} {reduced.PixelFormat} image for a {image.Size} {image.PixelFormat} {detected} image");

            // The other formats divide the size by a power of two
            if (detected != ImageFormat.Tiff)
            {
                var isScale = false;
                for (var scale = 1; scale <= 64 && !isScale; scale *= 2)
                {
                    isScale = IsScaledSize(reduced.Size, image.Size, scale, detected);
                }

                FuzzAssert.True(isScale, $"The target {target} gives a {reduced.Size} image, which is not the {image.Size} {detected} image divided by a power of two");
            }
        }
    }

    /// <summary>
    /// Indicates whether a size is a full size divided by a scale: <c>ceil(size / scale)</c>, or one pixel less for a JPEG
    /// 2000 image, which is reduced on its reference grid (<c>ceil(x1 / scale) - ceil(x0 / scale)</c>).
    /// </summary>
    private static bool IsScaledSize(Size size, Size full, int scale, ImageFormat format)
    {
        return Matches(size.Width, full.Width) && Matches(size.Height, full.Height);

        bool Matches(int reduced, int length)
        {
            var expected = (length + scale - 1) / scale;
            return reduced == expected || (format == ImageFormat.Jpeg2000 && reduced == expected - 1 && reduced >= 1);
        }
    }

    /// <summary>Checks that a JPEG file recompressed as a JPEG XL file comes back byte for byte, and that a failed reconstruction writes nothing.</summary>
    private static void CheckTranscoding(byte[] input, ImageFormat detected)
    {
        var options = new JpegXlTranscodeOptions { Configuration = Configuration };
        using var output = new MemoryStream();
        if (detected == ImageFormat.JpegXl)
        {
            var hasData = false;
            var rebuilt = false;
            Catch(() => hasData = JpegXlTranscoder.HasJpegReconstructionData(input, options));
            var reconstruction = Catch(() => rebuilt = JpegXlTranscoder.TryReconstructJpeg(input, output, options));
            FuzzAssert.True(!rebuilt || hasData, "A JPEG file is rebuilt from a JPEG XL file that has no reconstruction data");
            FuzzAssert.True(rebuilt || output.Length == 0, $"{output.Length} bytes are written for a JPEG XL file that is not rebuilt ({Describe(reconstruction)})");
            return;
        }

        try
        {
            JpegXlTranscoder.RecompressJpeg(input, output, options);
        }
        catch (ImageException)
        {
            FuzzAssert.Equal(0L, output.Length, "The bytes written for a JPEG file that cannot be recompressed");
            return;
        }

        var recompressed = output.ToArray();
        output.SetLength(0);
        FuzzAssert.True(JpegXlTranscoder.TryReconstructJpeg(recompressed, output, options), "The recompressed JPEG XL file has no reconstruction data");
        FuzzAssert.True(output.GetBuffer().AsSpan(0, (int)output.Length).SequenceEqual(input), $"The JPEG file rebuilt from the recompressed file has {output.Length} bytes that are not the {input.Length} bytes of the input");

        // The recompressed file is an image like any other
        using var image = Image.Load(recompressed, DecodeOptions);
    }

    /// <summary>
    /// Checks the OpenEXR options that reach what the default options reject: a part, deep data (flattened), the channels
    /// outside the root layer (ignored), a data window outside the display window (cropped). They change nothing for a file
    /// that the default options decode.
    /// </summary>
    private static void CheckOpenExrOptions(byte[] input, Outcome<DecodedSummary> defaultLoad)
    {
        foreach (var part in (string?[])[null, .. FindOpenExrPartNames(input)])
        {
            var configuration = new ImageConfiguration
            {
                Limits = Configuration.Limits,
                OpenExrDecoding = new OpenExrDecodingOptions { Part = part, DeepData = OpenExrDeepDataMode.Flatten, Layer = "", WindowMode = OpenExrWindowMode.CropToDisplayWindow },
            };
            var options = new ImageDecodeOptions { Configuration = configuration, Conversion = DecodeOptions.Conversion };
            var context = part is null ? "with the OpenEXR options" : $"with the OpenEXR options of the part '{part}'";
            var header = Run(() => Image.Identify(input, new ImageIdentifyOptions { Configuration = configuration, Mode = ImageIdentifyMode.Header }));
            var full = Run(() => Image.Identify(input, new ImageIdentifyOptions { Configuration = configuration, Mode = ImageIdentifyMode.FullScan }));
            var eager = Run(() =>
            {
                using var image = Image.Load(input, options);
                return DecodedSummary.Capture(image);
            });
            var typed = Run(() =>
            {
                using var image = Image.Load<Rgba64>(input, options);
                return DecodedSummary.Capture(image);
            });
            var readerOptions = new ImageReaderOptions { Configuration = configuration, Conversion = DecodeOptions.Conversion };
            var sequential = Run(() => ReadAll(input, readerOptions).GetAwaiter().GetResult());

            FuzzAssert.False(header.Exception is not null && (full.Succeeded || eager.Succeeded || sequential.Succeeded), $"The header identification {context} fails ({Describe(header.Exception)}) but the full identification, the load or the reader succeeds");
            if (eager.Succeeded)
            {
                var decoded = eager.Value!;
                FuzzAssert.True(full.Value is { } info && info.Width == decoded.Width && info.Height == decoded.Height && info.PixelFormat == decoded.PixelFormat && header.Value!.Width == decoded.Width && header.Value.Height == decoded.Height && header.Value.PixelFormat == decoded.PixelFormat, $"The identification {context} (header {Describe(header.Value)}, full {Describe(full.Value)}) disagrees with the load ({decoded})");
                FuzzAssert.True(!defaultLoad.Succeeded || defaultLoad.Value!.Matches(decoded), $"The load {context} ({decoded}) differs from the load with the default options ({defaultLoad.Value})");
            }

            var rejectsFloatingPointSamples = eager.Succeeded && typed.Exception is UnsupportedImageFeatureException { Feature: "Not-a-number samples" or "Out-of-range samples" };
            FuzzAssert.True(eager.Succeeded == typed.Succeeded || rejectsFloatingPointSamples || IsLiveAllocationLimit(eager.Exception) || IsLiveAllocationLimit(typed.Exception), $"The load {context} {Describe(eager.Exception)}, the Rgba64 load {Describe(typed.Exception)}");
            if (typed.Succeeded && sequential.Succeeded)
            {
                FuzzAssert.True(typed.Value!.Matches(sequential.Value!), $"The Rgba64 load {context} ({typed.Value}) differs from the reader ({sequential.Value})");
            }
            else if (typed.Succeeded || sequential.Succeeded)
            {
                FuzzAssert.True(IsLiveAllocationLimit(typed.Exception) || IsLiveAllocationLimit(sequential.Exception), $"The Rgba64 load {context} {Describe(typed.Exception)} but the reader {Describe(sequential.Exception)}");
            }
        }
    }

    /// <summary>The values of the first "name" attributes of the headers (at most four), found by their bytes: a fuzzed file has no reliable structure.</summary>
    private static List<string> FindOpenExrPartNames(ReadOnlySpan<byte> input)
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

    /// <summary>Checks that the frame of a region decode has the pixels of the full decode in the area.</summary>
    private static void CheckArea(ImageFrame full, ImageFrame region, Rectangle area, string description)
    {
        var bytesPerPixel = PixelFormats.GetBytesPerPixel(full.PixelFormat);
        var fullBytes = GetFrameBytes(full);
        var regionBytes = GetFrameBytes(region);
        for (var row = 0; row < area.Height; row++)
        {
            var expected = fullBytes.AsSpan((((area.Y + row) * full.Width) + area.X) * bytesPerPixel, area.Width * bytesPerPixel);
            FuzzAssert.True(expected.SequenceEqual(regionBytes.AsSpan(row * area.Width * bytesPerPixel, area.Width * bytesPerPixel)), $"Row {row} of {description} differs from the full decode");
        }
    }

    private static byte[] GetFrameBytes(ImageFrame frame)
    {
        var bytes = new byte[frame.Width * frame.Height * PixelFormats.GetBytesPerPixel(frame.PixelFormat)];
        frame.CopyPixelBytesTo(bytes);
        return bytes;
    }

    /// <summary>A number from the bytes of the input, which chooses the options: every byte changes it. It has 20 bits, so that its products by small numbers do not overflow.</summary>
    private static int GetVariant(byte[] input)
    {
        var hash = (uint)input.Length;
        foreach (var b in input)
        {
            hash = (hash * 31) + b;
        }

        return (int)(hash & 0xFFFFF);
    }

    private static ImageDecodeOptions WithOptions(int? frameLimit = null, Rectangle? region = null, int scale = 1, Size? targetSize = null) => new()
    {
        Configuration = Configuration,
        Conversion = DecodeOptions.Conversion,
        CmykConversion = DecodeOptions.CmykConversion,
        CieLabConversion = DecodeOptions.CieLabConversion,
        FrameLimit = frameLimit,
        Region = region,
        ScaleDenominator = scale,
        TargetSize = targetSize,
    };

    private static ImageException? Catch(Action action)
    {
        try
        {
            action();
            return null;
        }
        catch (ImageException exception)
        {
            return exception;
        }
    }

    private static ImageException? Catch(Func<IDisposable> action)
    {
        try
        {
            action().Dispose();
            return null;
        }
        catch (ImageException exception)
        {
            return exception;
        }
    }
}
