using System.Runtime.InteropServices;
using Meziantou.Framework.Imaging.Metadata;

namespace Meziantou.Framework.Imaging.Internals;

/// <summary>Describes and decodes a JPEG XR file (ITU-T T.832 | ISO/IEC 29199-2).</summary>
/// <remarks>
/// The rows are decoded from top to bottom and given to the frame sink. Floating-point rows that the frame does not hold as they
/// are go to a staging image first, as a tone mapping needs the peak of the whole image.
/// </remarks>
internal static class JpegXrDecoder
{
    /// <summary>Describes a file for <c>Image.Identify</c>.</summary>
    public static ImageInfo Identify(RandomAccessSource source, ImageIdentifyMode mode, ImageCodecContext context)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(context);
        var document = ReadDocument(source, context);
        if (mode == ImageIdentifyMode.FullScan)
        {
            context.Tracker.ChargeScannedFrame();
        }

        var output = document.Output;
        return new ImageInfo(
            ImageFormat.JpegXr,
            document.Size,
            output.DefaultPixelFormat,
            output.ColorModel,
            output.BitsPerSample,
            frameCount: 1,
            isAnimated: false,
            hasPosterFrame: false,
            mayHaveTransparency: document.PixelFormat.HasAlpha,
            animation: null,
            document.Metadata,
            mode);
    }

    /// <summary>Decodes a file into a still image.</summary>
    public static Image Decode(RandomAccessSource source, ImageDecodeRequest request, ImageCodecContext context)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(context);
        var document = ReadDocument(source, context);
        var output = document.Output;
        var profile = document.Metadata.IccProfile;
        var sourcePixelFormat = output.SourcePixelFormat;
        IccPipeline? inkConversion = null;
        if (output.IsCmyk)
        {
            var requestsCmyk = request.PixelFormat is { } requested && PixelFormats.IsCmyk(requested);
            if (request.CmykConversion is { } conversion && !requestsCmyk)
            {
                // The rows are converted to the destination profile, which labels the image
                var transform = conversion.CreateTransform(profile) ?? throw JpegXrFormat.Unsupported("The CMYK JPEG XR file has no CMYK color profile and CmykConversionOptions.AssumedSourceProfile is null.", "JPEG XR CMYK without color profile");
                inkConversion = transform.Pipeline;
                inkConversion.EnsureWithinBudget(document.Size.Area);
                profile = conversion.DestinationProfile;
                sourcePixelFormat = output.DefaultPixelFormat;
            }
            else if (!requestsCmyk && (request.PixelFormat is null || request.Conversion.CmykConversion is null))
            {
                throw JpegXrFormat.Unsupported("The JPEG XR file stores CMYK samples, which are only loaded as CMYK pixels (Cmyk32, Cmyk64) or with a color conversion: load the file as Cmyk32 or Cmyk64, or set the CmykConversion property of the decode options.", "JPEG XR CMYK without color conversion");
            }
        }

        using var sink = DecodedFrameSink.Create(context, request, ImageFormat.JpegXr, document.Size, output.DefaultPixelFormat, sourcePixelFormat, profile);
        using var data = document.ReadImage(source);
        var header = JpegXrCodestreamHeader.Read(data.RawBuffer, data.Length, context.Scope, out var tableCharge);
        using var releasesTable = tableCharge;
        using var alphaData = document.AlphaHeader is null ? null : document.ReadAlpha(source);
        AllocationCharge? alphaTableCharge = null;
        var alphaHeader = alphaData is null ? null : JpegXrCodestreamHeader.Read(alphaData.RawBuffer, alphaData.Length, context.Scope, out alphaTableCharge);
        using var releasesAlphaTable = alphaTableCharge;
        sink.ChargeNextFrame();
        using var decoder = new JpegXrCodestreamDecoder(header, data, context);
        using var alphaDecoder = alphaHeader is null ? null : new JpegXrCodestreamDecoder(alphaHeader, alphaData!, context);
        using var reader = new JpegXrRowReader(document, header, decoder, alphaHeader, alphaDecoder, context.Scope);
        if (output.IsFloatingPoint && !sink.Plan.IsIdentity)
        {
            using var staging = CreateStaging(sourcePixelFormat, document.Size, context);
            var frame = staging.FrameCore(0);
            using (var rows = frame.GetStorage().AcquireLease())
            {
                for (var y = 0; y < document.Size.Height; y++)
                {
                    reader.ReadRow(y, rows.GetRowBytes(y));
                }
            }

            // The conversion reads the samples itself: the staging image cannot be leased here
            Image.PrepareConversion(sink.Plan, [frame]);
            sink.BeginFrame(FrameDuration.Zero);
            using var stagingRows = frame.GetStorage().AcquireLease();
            using var destination = sink.LeaseCurrentFrame();
            for (var y = 0; y < document.Size.Height; y++)
            {
                sink.WriteRow(destination, y, stagingRows.GetRowBytes(y));
            }
        }
        else
        {
            sink.BeginFrame(FrameDuration.Zero, isFullyWritten: true);
            WriteRows(sink, document, reader, inkConversion, context);
        }

        sink.EndImage();
        return sink.Build(document.Metadata, animation: null);
    }

    private static void WriteRows(DecodedFrameSink sink, JpegXrDocument document, JpegXrRowReader reader, IccPipeline? inkConversion, ImageCodecContext context)
    {
        var width = document.Size.Width;
        var is16Bit = document.Output.SourcePixelFormat == PixelFormat.Cmyk64;
        using var inks = context.Scope.Rent(inkConversion is null ? 0 : checked(width * (is16Bit ? 8 : 4)), AllocationKind.DecoderState, clear: false);
        using var scratch = context.Scope.Rent(sink.Plan.IsIdentity ? 0 : checked(width * PixelFormats.GetBytesPerPixel(sink.SourcePixelFormat)), AllocationKind.DecoderState, clear: false);
        using var destination = sink.LeaseCurrentFrame();
        var pipeline = inkConversion?.BindLookupTables(context.Scope);
        try
        {
            for (var y = 0; y < document.Size.Height; y++)
            {
                var direct = sink.GetDirectRow(destination, y);
                var row = direct.IsEmpty ? scratch.Span : direct;
                if (pipeline is null)
                {
                    reader.ReadRow(y, row);
                }
                else
                {
                    reader.ReadRow(y, inks.Span);
                    if (is16Bit)
                    {
                        ColorConversionKernels.Convert<ushort, IccUInt16Sample>(pipeline, unsafe(MemoryMarshal.Cast<byte, ushort>(inks.Span)), unsafe(MemoryMarshal.Cast<byte, ushort>(row)), 4, 3);
                    }
                    else
                    {
                        ColorConversionKernels.Convert<byte, IccByteSample>(pipeline, inks.Span, row, 4, 3);
                    }
                }

                if (direct.IsEmpty)
                {
                    sink.WriteRow(destination, y, row);
                }
            }
        }
        finally
        {
            pipeline?.ReleaseLookupTables();
        }
    }

    private static Image CreateStaging(PixelFormat format, Size size, ImageCodecContext context) => format switch
    {
        PixelFormat.GrayHalf => new Image<GrayHalf>(context.Configuration, size, context.Scope, layoutOptions: null),
        PixelFormat.GrayFloat => new Image<GrayFloat>(context.Configuration, size, context.Scope, layoutOptions: null),
        PixelFormat.RgbaHalf => new Image<RgbaHalf>(context.Configuration, size, context.Scope, layoutOptions: null),
        _ => new Image<RgbaFloat>(context.Configuration, size, context.Scope, layoutOptions: null),
    };

    private static JpegXrDocument ReadDocument(RandomAccessSource source, ImageCodecContext context)
    {
        try
        {
            return JpegXrDocument.Read(source, context);
        }
        catch (InvalidImageContentException exception) when (exception.Format == ImageFormat.Tiff)
        {
            throw new InvalidImageContentException("The directory of the JPEG XR file is not valid. " + exception.Message, ImageFormat.JpegXr, exception);
        }
    }
}
