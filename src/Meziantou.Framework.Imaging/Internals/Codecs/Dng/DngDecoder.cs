using Meziantou.Framework.Imaging.Metadata;

namespace Meziantou.Framework.Imaging.Internals;

/// <summary>
/// Identifies and decodes DNG files, which the TIFF codec recognizes by the <c>DNGVersion</c> tag of their first image
/// file directory (<see cref="TiffCodec"/>): the raw image is rendered by <see cref="DngPipeline"/> to scene-referred
/// linear light (<see cref="PixelFormat.RgbaFloat"/>, the primaries of ITU-R BT.709 and the D65 white point, labeled
/// <see cref="ColorTransferFunction.Linear"/>), the size of its default crop.
/// </summary>
/// <remarks>
/// The orientation of IFD 0 is metadata, never applied, as for TIFF. The exceptions of the TIFF reader that the raw image
/// raises are reported for the DNG format.
/// </remarks>
internal static class DngDecoder
{
    /// <summary>Identifies a DNG file.</summary>
    public static ImageInfo Identify(RandomAccessSource source, TiffHeader header, TiffDirectory ifd0, ImageIdentifyMode mode, ImageCodecContext context)
        => Translate(() =>
        {
            using var document = DngDocument.Read(source, header, ifd0, context);
            using var raw = DngRawDescriptor.Resolve(document.RawImage, context);
            _ = DngColorProfile.Read(document.Ifd0, raw.Planes).GetCameraToOutput();
            var metadata = ReadMetadata(document, context);
            if (mode == ImageIdentifyMode.FullScan)
            {
                context.Tracker.ChargeScannedFrame();
            }

            return new ImageInfo(
                ImageFormat.Dng,
                raw.DefaultCrop.Size,
                DefaultPixelFormats.ForDng(raw.Planes == 1),
                raw.Planes == 1 ? ImageColorModel.Grayscale : ImageColorModel.Rgb,
                bitsPerComponent: 32,
                frameCount: 1,
                isAnimated: false,
                hasPosterFrame: false,
                mayHaveTransparency: false,
                animation: null,
                metadata,
                mode,
                collectionEntryCount: null);
        });

    /// <summary>Decodes the raw image of a DNG file.</summary>
    public static Image Decode(RandomAccessSource source, TiffHeader header, TiffDirectory ifd0, ImageDecodeRequest request, ImageCodecContext context)
        => Translate(() =>
        {
            using var document = DngDocument.Read(source, header, ifd0, context);
            if (request.DngDirectoryIndex is { } index)
                return DecodeDirectory(source, document, index, request, context);

            request = request.ForFullResolution(ImageFormat.Dng, supportsRegion: true);
            using var raw = DngRawDescriptor.Resolve(document.RawImage, context);
            var profile = DngColorProfile.Read(document.Ifd0, raw.Planes);
            var matrix = profile.GetCameraToOutput();
            var metadata = ReadMetadata(document, context);
            var area = request.GetRegion(raw.DefaultCrop.Size, ImageFormat.Dng);
            using var sink = DecodedFrameSink.Create(context, request, ImageFormat.Dng, area.Size, DefaultPixelFormats.ForDng(raw.Planes == 1), PixelFormat.RgbaFloat, iccProfile: null);

            // The opcodes work on the pixels of the raw image: the ones of the frame are charged when it begins
            var size = raw.Page.Size;
            context.Tracker.Work.AddPixels(Math.Max(0, ((long)size.Width * size.Height) - area.Size.Area));
            Render(sink, source, raw, new DngColorTransform(matrix, profile.GetCameraWhite()), new Point(raw.DefaultCrop.X + area.X, raw.DefaultCrop.Y + area.Y), context);
            return sink.Build(metadata, animation: null);
        });

    /// <summary>Decodes an image file directory of the SubIFD tree other than the raw image (a preview) as a TIFF page.</summary>
    private static Image DecodeDirectory(RandomAccessSource source, DngDocument document, int index, ImageDecodeRequest request, ImageCodecContext context)
    {
        if (index < 0 || index >= document.Directories.Count)
            throw new InvalidOperationException("The image file directory of the DNG file does not exist.");

        var directory = document.Directories[index];
        var page = TiffPage.Resolve(directory.Directory, index, context);
        var pageRequest = request with { DngDirectoryIndex = null };
        return TiffPageDecoder.Decode(source, page, pageRequest.ForFullResolution(ImageFormat.Tiff, supportsRegion: true), context);
    }

    /// <summary>
    /// Runs the pipeline and writes the area of the sink, which starts at <paramref name="origin"/> in stage 3, transformed to
    /// the output colors, into its frame. The rows are written as they are computed. The peak of a tone mapping is the one of
    /// the whole area, so it is found by a first pass over the last stages: the stored samples are read once.
    /// </summary>
    private static void Render(DecodedFrameSink sink, RandomAccessSource source, DngRawDescriptor raw, DngColorTransform transform, Point origin, ImageCodecContext context)
    {
        var plan = sink.Plan;
        if (!plan.RequiresPeak)
        {
            using var stage3 = CreateStage3(CreateStage2());
            WriteFrame(stage3);
            return;
        }

        // What is held during both passes: stage 2 of a color filter array, whose stage 3 has more samples, or stage 3
#pragma warning disable CA2000 // A stage owns the previous one, and ToImage disposes the last one
        using var held = (raw.IsCfa ? CreateStage2() : CreateStage3(CreateStage2())).ToImage();
#pragma warning restore CA2000
        using (var stage3 = CreateHeldStage3(chargeWork: true))
        using (var buffer = context.Scope.Rent(sink.Canvas.Width * 16, AllocationKind.Temporary, clear: false))
        {
            var peak = 0d;
            ForEachRow(stage3, (_, rows, y) =>
            {
                transform.Apply(rows.GetRow(y)[(origin.X * rows.Planes)..], buffer.Span);
                peak = Math.Max(peak, PixelConverter.GetLargestFiniteColor(PixelFormat.RgbaFloat, buffer.Span));
            });
            plan.SetPeak(peak);
        }

        using (var stage3 = CreateHeldStage3(chargeWork: false))
        {
            WriteFrame(stage3);
        }

        DngRowSource CreateStage2()
        {
            var stage1 = DngPipeline.CreateStage1(source, raw, context);
            return DngPipeline.CreateStage2(stage1, raw, context);
        }

        DngRowSource CreateStage3(DngRowSource stage2) => DngPipeline.CreateStage3(stage2, raw, context);

        DngRowSource CreateHeldStage3(bool chargeWork)
        {
            var image = new DngImageSource(context, held, ownsImage: false);
            return raw.IsCfa ? DngPipeline.CreateStage3(image, raw, context, chargeWork) : image;
        }

        void WriteFrame(DngRowSource stage3)
        {
            sink.BeginFrame(FrameDuration.Zero);
            using var buffer = plan.IsIdentity ? null : context.Scope.Rent(sink.Canvas.Width * 16, AllocationKind.Temporary, clear: false);
            ForEachRow(stage3, (row, rows, y) =>
            {
                using var lease = sink.LeaseCurrentFrame();
                var samples = rows.GetRow(y)[(origin.X * rows.Planes)..];
                if (buffer is null)
                {
                    transform.Apply(samples, lease.GetRowBytes(row)[..(sink.Canvas.Width * 16)]);
                    return;
                }

                transform.Apply(samples, buffer.Span);
                if (plan.RequiresValidation)
                {
                    plan.ValidateRow(buffer.Span);
                }

                sink.WriteRow(lease, row, buffer.Span);
            });
            sink.EndImage();
        }

        // Every row of the stage is computed, even the ones outside the area
        void ForEachRow(DngRowSource stage3, Action<int, DngPlanes, int> action)
        {
            for (var y = 0; y < stage3.Height; y += DngRowSource.BandRows)
            {
                context.CancellationToken.ThrowIfCancellationRequested();
                var end = Math.Min(y + DngRowSource.BandRows, stage3.Height);
                var rows = stage3.GetRows(y, end);
                for (var row = Math.Max(y, origin.Y); row < Math.Min(end, origin.Y + sink.Canvas.Height); row++)
                {
                    action(row - origin.Y, rows, row);
                }
            }
        }
    }

    /// <summary>Reads the metadata of a DNG file: its orientation, XMP packet, EXIF data and DNG properties, and the linear label of the rendering.</summary>
    public static ImageMetadata ReadMetadata(DngDocument document, ImageCodecContext context)
    {
        var ifd0 = document.Ifd0;
        var builder = new DecodedMetadataBuilder(context.Tracker, ImageFormat.Dng);
        if (ifd0.TryGetUnsigned(TiffFormat.OrientationTag, out var orientation) && orientation is >= 1 and <= 8)
        {
            builder.Metadata.Orientation = (ExifOrientation)orientation;
        }

        if (ifd0.Find(TiffFormat.XmpTag) is { } xmpField && xmpField.Count <= (ulong)context.Limits.MaxMetadataBytes && ifd0.TryReadBytes(TiffFormat.XmpTag, context.Limits.MaxMetadataBytes) is { } xmp)
        {
            builder.TryAdoptXmp(xmp);
        }

        if (DngExifExtractor.TryExtract(document.Ifd0, context.Limits.MaxMetadataBytes) is { } exif)
        {
            builder.TryAdoptExif(exif, adoptOrientation: false);
        }

        var metadata = builder.Metadata;
        metadata.TransferFunction = ColorTransferFunction.Linear;
        metadata.DngProperties = ReadProperties(document);
        return metadata;
    }

    private static DngProperties ReadProperties(DngDocument document)
    {
        var ifd0 = document.Ifd0;
        var version = document.Version;
        var backward = document.BackwardVersion;
        return new DngProperties(
            new Version(version[0], version[1], version[2], version[3]),
            new Version(backward[0], backward[1], backward[2], backward[3]),
            DngTagReader.TryReadString(ifd0, DngFormat.UniqueCameraModelTag, "UniqueCameraModel"),
            DngTagReader.TryReadString(ifd0, DngFormat.LocalizedCameraModelTag, "LocalizedCameraModel"),
            DngTagReader.TryReadString(ifd0, DngFormat.MakeTag, "Make"),
            DngTagReader.TryReadString(ifd0, DngFormat.ModelTag, "Model"),
            DngTagReader.TryReadString(ifd0, DngFormat.CameraSerialNumberTag, "CameraSerialNumber"),
            DngTagReader.TryReadString(ifd0, DngFormat.ProfileNameTag, "ProfileName"),
            TryReadNumber(ifd0, DngFormat.BaselineExposureTag) ?? 0);
    }

    private static double? TryReadNumber(TiffDirectory directory, ushort tag)
    {
        try
        {
            return DngTagReader.TryReadNumber(directory, tag, "BaselineExposure");
        }
        catch (InvalidImageContentException)
        {
            return null;
        }
    }

    /// <summary>Reports the errors of the TIFF reader as errors of the DNG format.</summary>
    internal static T Translate<T>(Func<T> action)
    {
        try
        {
            return action();
        }
        catch (InvalidImageContentException exception) when (exception.Format == ImageFormat.Tiff)
        {
            throw DngFormat.Invalid(exception.Message, exception);
        }
        catch (UnsupportedImageFeatureException exception) when (exception.Format == ImageFormat.Tiff)
        {
            throw new UnsupportedImageFeatureException(exception.Message, ImageFormat.Dng, exception.Feature);
        }
    }
}
