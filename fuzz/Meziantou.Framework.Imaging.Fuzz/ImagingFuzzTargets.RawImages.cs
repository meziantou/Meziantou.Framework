using Meziantou.Framework.Fuzzing;
using Meziantou.Framework.Imaging.Metadata;

namespace Meziantou.Framework.Imaging.Fuzz;

/// <summary>
/// The decoding of raw JPEG, PNG, GIF, WebP and TIFF files (imaging-jpeg, imaging-png, imaging-gif, imaging-webp and
/// imaging-tiff): the input is the file. Every entry point must only throw the exceptions the library documents for
/// invalid input, and they must agree:
/// <list type="bullet">
/// <item><description>a file that fails the header identification fails everywhere, and a load succeeds only when the
/// full scan does (except for TIFF, whose load reads the first page only), with the same size, pixel format, frame count,
/// poster frame and metadata;</description></item>
/// <item><description>the sequential reader gives the frames (pixels and durations) and the poster of the eager load,
/// through whole frames and through every refinement of a frame, and fails when the eager load fails; it refuses TIFF
/// files, which are random-access;</description></item>
/// <item><description>a frame limit of 1 gives the first frame of the load;</description></item>
/// <item><description>a region (JPEG, TIFF) gives the crop of the full decode;</description></item>
/// <item><description>a collection is refused, except for TIFF, whose collection lists the pages the full scan counts,
/// the first one decoding to the pixels of the load.</description></item>
/// </list>
/// </summary>
public static partial class ImagingFuzzTargets
{
    // Small images: a file that declares a large one fails at the limits instead of allocating
    private static readonly ImageConfiguration RawImageConfiguration = new()
    {
        Limits = new ImageResourceLimits
        {
            MaxWidth = 4096,
            MaxHeight = 4096,
            MaxFramePixels = 1 << 18,
            MaxFrames = 32,
            MaxTotalPixels = 1 << 21,
            MaxEncodedBytes = 1 << 20,
            MaxMetadataBytes = 1 << 20,
        },
    };

    // Floating-point samples outside [0, 1] (TIFF) are clipped, so that the typed loads and the readers still compare them
    private static readonly PixelConversionOptions RawImageConversion = new() { DiscardIncompatibleColorProfile = true, OutOfRangeSamples = OutOfRangeSampleHandling.Clip };

    /// <summary>The number of pages of a TIFF collection that are decoded.</summary>
    private const int RawImageMaxDecodedEntries = 8;

    // CMYK and L*a*b* samples are converted, so that the mutations reach their decoding instead of stopping at the header
    private static ImageDecodeOptions CreateRawDecodeOptions(Rectangle? region = null, int? frameLimit = null) => new()
    {
        Configuration = RawImageConfiguration,
        Conversion = RawImageConversion,
        CmykConversion = CmykConversionOptions.Default,
        CieLabConversion = CieLabConversionOptions.Default,
        Region = region,
        FrameLimit = frameLimit,
    };

    private static void RawImageTarget(ReadOnlySpan<byte> data, ImageFormat format)
    {
        var input = data.ToArray();

        // A mutation of the signature makes another format, which the other targets fuzz
        if (Image.DetectFormat(input) != format)
            return;

        var header = Catch(() => Image.Identify(input, new ImageIdentifyOptions { Configuration = RawImageConfiguration, Mode = ImageIdentifyMode.Header }));
        var full = Catch(() => Image.Identify(input, new ImageIdentifyOptions { Configuration = RawImageConfiguration, Mode = ImageIdentifyMode.FullScan }));
        Image? image = null;
        Image<Rgba64>? typed = null;
        var loaded = Catch(() => image = Image.Load(input, CreateRawDecodeOptions()));
        var typedLoaded = Catch(() => typed = Image.Load<Rgba64>(input, CreateRawDecodeOptions()));
        try
        {
            if (header.Info is null)
            {
                FuzzAssert.True(full.Info is null, "A full scan succeeds where the header identification fails: " + header.Exception?.Message);
                FuzzAssert.True(image is null && typed is null, "A load succeeds where the header identification fails: " + header.Exception?.Message);
            }
            else
            {
                FuzzAssert.Equal(format, header.Info.Format, "The identified format");
            }

            // The load of a TIFF document reads its first page, and its full identification every page
            var isTiff = format == ImageFormat.Tiff;
            if (image is not null)
            {
                FuzzAssert.True(full.Info is not null || isTiff, "A load succeeds where a full scan fails: " + full.Exception?.Message);
                FuzzAssert.Equal(header.Info!.Size, image.Size, "The size of the header identification");
                FuzzAssert.Equal(header.Info.PixelFormat, image.PixelFormat, "The pixel format of the header identification");
                if (full.Info is { } info)
                {
                    FuzzAssert.Equal(info.Size, image.Size, "The size of the full scan");
                    FuzzAssert.Equal(info.PixelFormat, image.PixelFormat, "The pixel format of the full scan");
                    FuzzAssert.Equal(info.FrameCount, (int?)image.Frames.Count, "The frame count of the full scan");
                    FuzzAssert.Equal(info.HasPosterFrame == true, image.PosterFrame is not null, "The poster frame of the full scan");
                    CheckRawImageMetadata(info, image.Metadata);
                }
            }

            // Floating-point samples that an integer format cannot store (TIFF) are rejected by the Rgba64 load, never clipped
            var rejectsFloatingPointSamples = image is not null && PixelFormats.IsFloatingPoint(image.PixelFormat)
                && typedLoaded.Exception is UnsupportedImageFeatureException { Feature: "Not-a-number samples" or "Out-of-range samples" };
            if (!rejectsFloatingPointSamples)
            {
                FuzzAssert.Equal(image is not null, typed is not null, "The untyped load and the Rgba64 load disagree: " + (loaded.Exception ?? typedLoaded.Exception)?.Message);
            }

            if (image is not null && typed is not null)
            {
                FuzzAssert.Equal(image.Frames.Count, typed.Frames.Count, "The frame count of the Rgba64 load");
                FuzzAssert.Equal(image.PosterFrame is not null, typed.PosterFrame is not null, "The poster frame of the Rgba64 load");
            }

            if (isTiff)
            {
                // TIFF files are random-access containers: the reader refuses them, whatever their content
                var reader = Catch(() => Image.OpenReader<Rgba64>(new MemoryStream(input), CreateRawReaderOptions()).Dispose());
                FuzzAssert.True(reader.Exception is UnsupportedImageFeatureException { Feature: "Sequential reading" }, "The reader of a TIFF file does not refuse it: " + reader.Exception?.Message);
            }
            else
            {
                CheckRawImageReader(input, typed, refinements: false);
                CheckRawImageReader(input, typed, refinements: true);
            }

            CheckRawImageCollection(input, format, image, full.Info, full.Exception);
            if (image is null)
                return;

            // A frame limit selects a prefix: the first frame
            using (var first = Image.Load(input, CreateRawDecodeOptions(frameLimit: 1)))
            {
                FuzzAssert.Equal(1, first.Frames.Count, "The frame count of a load limited to one frame");
                FuzzAssert.True(GetRawFrameBytes(first.Frames[0]).AsSpan().SequenceEqual(GetRawFrameBytes(image.Frames[0])), "A load limited to one frame gives other pixels than the first frame of the load");
            }

            if (format is ImageFormat.Jpeg or ImageFormat.Tiff)
            {
                CheckRawImageRegion(input, image);
            }
        }
        finally
        {
            image?.Dispose();
            typed?.Dispose();
        }
    }

    private static ImageReaderOptions CreateRawReaderOptions() => new()
    {
        Configuration = RawImageConfiguration,
        Conversion = RawImageConversion,
        CmykConversion = CmykConversionOptions.Default,
        CieLabConversion = CieLabConversionOptions.Default,
    };

    /// <summary>The identification reads the metadata of the load.</summary>
    private static void CheckRawImageMetadata(ImageInfo info, ImageMetadata actual)
    {
        // The conversion of CMYK inks and L*a*b* samples to sRGB replaces the profile of the file
        var expected = info.Metadata;
        if (info.ColorModel is not (ImageColorModel.Cmyk or ImageColorModel.Ycck or ImageColorModel.CieLab))
        {
            FuzzAssert.True(Equals(expected.IccProfile?.Data, actual.IccProfile?.Data), "The ICC profile of the full scan differs from the one of the load");
        }

        FuzzAssert.True(Equals(expected.ExifProfile?.Data, actual.ExifProfile?.Data), "The EXIF block of the full scan differs from the one of the load");
        FuzzAssert.True(Equals(expected.XmpProfile?.Data, actual.XmpProfile?.Data), "The XMP packet of the full scan differs from the one of the load");
        FuzzAssert.True(expected.TextEntries.SequenceEqual(actual.TextEntries), "The text entries of the full scan differ from those of the load");
    }

    /// <summary>
    /// The reader gives the frames and the poster of the Rgba64 load, and fails when it fails. With
    /// <paramref name="refinements"/>, each frame is read through every rendering of it, the last one being the frame.
    /// </summary>
    private static void CheckRawImageReader(byte[] input, Image<Rgba64>? expected, bool refinements)
    {
        var frames = new List<(byte[] Pixels, FrameDuration Duration)>();
        byte[]? poster = null;
        var hasPoster = false;
        var read = Catch(() =>
        {
            using var reader = Image.OpenReader<Rgba64>(new MemoryStream(input), CreateRawReaderOptions());
            hasPoster = reader.Info.HasPosterFrame == true;
            if (refinements)
            {
                // The poster frame is skipped
                using var destination = new Image<Rgba64>(reader.Info.Width, reader.Info.Height);
                while (true)
                {
                    FrameRefinement? refinement;
                    var renderings = 0;
                    do
                    {
                        refinement = reader.ReadFrameRefinementInto(destination);
                        FuzzAssert.True(refinement is null || (refinement.Downsampling >= 1 && refinement.CompletedPasses >= 0 && ++renderings <= 64), "A refinement has an invalid downsampling or number of passes, or a frame has too many");
                    }
                    while (refinement is { IsFinal: false });

                    if (refinement is null)
                    {
                        FuzzAssert.Equal(0, renderings, "The reader ended a frame without its final refinement");
                        break;
                    }

                    frames.Add((GetRawFrameBytes(destination.Frames[0]), destination.Frames[0].Metadata.Duration));
                }
            }
            else
            {
                if (hasPoster)
                {
                    using var posterImage = reader.ReadPosterFrame();
                    poster = posterImage is null ? null : GetRawFrameBytes(posterImage.Frames[0]);
                }

                while (reader.ReadFrame() is { } frame)
                {
                    using (frame)
                    {
                        frames.Add((GetRawFrameBytes(frame.Frames[0]), frame.Frames[0].Metadata.Duration));
                    }
                }
            }

            FuzzAssert.Equal(frames.Count, reader.FramesRead, "The number of frames read");
        });

        if (expected is null)
        {
            // Never a clean end on malformed data
            FuzzAssert.True(read.Exception is not null, "The reader ends cleanly where the load fails");
            return;
        }

        FuzzAssert.True(read.Exception is null, "The reader fails where the load succeeds: " + read.Exception?.Message);
        FuzzAssert.Equal(expected.Frames.Count, frames.Count, "The number of frames of the reader");
        for (var i = 0; i < frames.Count; i++)
        {
            FuzzAssert.True(GetRawFrameBytes(expected.Frames[i]).AsSpan().SequenceEqual(frames[i].Pixels), "The reader gives other pixels than the load");
            FuzzAssert.Equal(expected.Frames[i].Metadata.Duration, frames[i].Duration, "The duration of a frame of the reader");
        }

        if (!refinements && hasPoster)
        {
            FuzzAssert.True(expected.PosterFrame is not null && poster is not null && GetRawFrameBytes(expected.PosterFrame).AsSpan().SequenceEqual(poster), "The reader gives another poster frame than the load");
        }
    }

    /// <summary>A collection is refused, except for TIFF: the collection lists the pages that the full scan counts, and its first page is the load.</summary>
    private static void CheckRawImageCollection(byte[] input, ImageFormat format, Image? image, ImageInfo? info, Exception? fullException)
    {
        ImageCollection? collection = null;
        var loaded = Catch(() => collection = ImageCollection.Load(input, RawImageConfiguration));
        using (collection)
        {
            if (format != ImageFormat.Tiff)
            {
                FuzzAssert.True(loaded.Exception is UnsupportedImageFeatureException, "A collection of a single image is not refused: " + loaded.Exception?.Message);
                return;
            }

            // The collection and the full identification walk the same structure: every page
            if (loaded.Exception is not ImageResourceLimitException && fullException is not ImageResourceLimitException)
            {
                FuzzAssert.Equal(info is not null, collection is not null, "The collection and the full scan disagree: " + (loaded.Exception ?? fullException)?.Message);
            }

            if (collection is null || info is null)
                return;

            FuzzAssert.Equal(ImageFormat.Tiff, collection.Format, "The format of the collection");
            FuzzAssert.Equal(info.CollectionEntryCount, (int?)collection.Count, "The identified number of pages");
            for (var i = 0; i < Math.Min(collection.Count, RawImageMaxDecodedEntries); i++)
            {
                var entry = collection[i];
                Image? decoded = null;
                Catch(() => decoded = entry.Decode(CreateRawDecodeOptions()));
                using (decoded)
                {
                    if (i == 0)
                    {
                        FuzzAssert.Equal(image is not null, decoded is not null, "The first page of the collection and the load disagree");
                        if (image is not null)
                        {
                            FuzzAssert.Equal(image.Size, decoded!.Size, "The size of the first page");
                            FuzzAssert.Equal(image.PixelFormat, decoded.PixelFormat, "The pixel format of the first page");
                            FuzzAssert.True(GetRawFrameBytes(decoded.Frames[0]).AsSpan().SequenceEqual(GetRawFrameBytes(image.Frames[0])), "The first page of the collection gives other pixels than the load");
                        }
                    }
                    else if (decoded is not null)
                    {
                        FuzzAssert.Equal(entry.Size, decoded.Size, "The decoded size of a page");
                        FuzzAssert.Equal(entry.PixelFormat, decoded.PixelFormat, "The decoded pixel format of a page");
                    }
                }
            }
        }
    }

    /// <summary>An area of the image, chosen from the input, has the pixels of the full decode.</summary>
    private static void CheckRawImageRegion(byte[] input, Image image)
    {
        var seed = 0u;
        foreach (var value in input)
        {
            seed = (seed * 31) + value;
        }

        var region = new Rectangle((int)(seed % (uint)image.Width), (int)((seed >> 8) % (uint)image.Height), 1 + (int)((seed >> 4) % 41), 1 + (int)((seed >> 12) % 37));
        var area = Rectangle.Intersect(region, new Rectangle(0, 0, image.Width, image.Height));
        using var decoded = Image.Load(input, CreateRawDecodeOptions(region));
        FuzzAssert.Equal(area.Size, decoded.Size, "The size of the region");
        FuzzAssert.Equal(image.PixelFormat, decoded.PixelFormat, "The pixel format of the region");
        FuzzAssert.Equal(image.Frames.Count, decoded.Frames.Count, "The frame count of the region");

        var bytesPerPixel = PixelFormats.GetBytesPerPixel(image.PixelFormat);
        var full = GetRawFrameBytes(image.Frames[0]);
        var cropped = GetRawFrameBytes(decoded.Frames[0]);
        for (var row = 0; row < area.Height; row++)
        {
            var expected = full.AsSpan((((area.Y + row) * image.Width) + area.X) * bytesPerPixel, area.Width * bytesPerPixel);
            FuzzAssert.True(expected.SequenceEqual(cropped.AsSpan(row * area.Width * bytesPerPixel, area.Width * bytesPerPixel)), "A row of the region differs from the full decode");
        }
    }

    private static byte[] GetRawFrameBytes(ImageFrame frame)
    {
        var bytes = new byte[frame.Width * frame.Height * PixelFormats.GetBytesPerPixel(frame.PixelFormat)];
        frame.CopyPixelBytesTo(bytes);
        return bytes;
    }

    /// <summary>A token of bytes: the bytes that are not UTF-8 are written as is in the dictionary.</summary>
    private static string RawToken(params ReadOnlySpan<byte> bytes) => FuzzText.Decode(bytes);
}
