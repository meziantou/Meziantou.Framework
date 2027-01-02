using System.Buffers.Binary;
using Meziantou.Framework.Imaging.Metadata;

namespace Meziantou.Framework.Imaging.Internals;

/// <summary>
/// The container of a JPEG XR file (ITU-T T.832 annex A): an image file directory with the layout of the TIFF one, which
/// locates the codestream, the codestream of a separate alpha channel, and the metadata.
/// </summary>
internal sealed class JpegXrDocument
{
    private readonly long _imageOffset;
    private readonly long _imageLength;
    private readonly long _alphaOffset;
    private readonly long _alphaLength;

    private JpegXrDocument(JpegXrPixelFormat pixelFormat, (long Offset, long Length) image, (long Offset, long Length) alpha, JpegXrCodestreamHeader header, JpegXrCodestreamHeader? alphaHeader)
    {
        PixelFormat = pixelFormat;
        (_imageOffset, _imageLength) = image;
        (_alphaOffset, _alphaLength) = alpha;
        Header = header;
        AlphaHeader = alphaHeader;
        Output = JpegXrOutput.Create(pixelFormat, header);
        Size = new Size((int)header.Width, (int)header.Height);
    }

    public Size Size { get; }

    public JpegXrPixelFormat PixelFormat { get; }

    /// <summary>Gets the header of the codestream, without its index table.</summary>
    public JpegXrCodestreamHeader Header { get; }

    /// <summary>Gets the header of the codestream of the separate alpha channel, or <see langword="null"/> without one.</summary>
    public JpegXrCodestreamHeader? AlphaHeader { get; }

    public JpegXrOutput Output { get; }

    public ImageMetadata Metadata { get; private set; } = null!;

    /// <summary>Reads the directory, the headers of the codestreams and the metadata.</summary>
    public static JpegXrDocument Read(RandomAccessSource source, ImageCodecContext context)
    {
        Span<byte> prefix = stackalloc byte[JpegXrFormat.HeaderLength];
        source.EnsureRange(0, prefix.Length);
        source.Read(0, prefix);
        if (!JpegXrFormat.MatchesSignature(prefix))
            throw JpegXrFormat.Invalid("The file does not start with the JPEG XR signature.");

        var tiffHeader = new TiffHeader(IsBigEndian: false, IsBigTiff: false, BinaryPrimitives.ReadUInt32LittleEndian(prefix[4..]));
        using var directory = TiffDirectory.Read(source, tiffHeader, tiffHeader.FirstDirectoryOffset);
        var pixelFormat = ReadPixelFormat(directory);
        var image = ReadRange(source, directory, JpegXrFormat.TagImageOffset, JpegXrFormat.TagImageByteCount) ?? throw JpegXrFormat.Invalid("The JPEG XR file has no image offset.");
        var header = ReadHeader(source, image);
        context.Limits.EnsureCanvasWithinLimits(header.Width, header.Height);
        JpegXrCodestreamHeader? alphaHeader = null;
        var alpha = pixelFormat.HasAlpha ? ReadRange(source, directory, JpegXrFormat.TagAlphaOffset, JpegXrFormat.TagAlphaByteCount) : null;
        if (alpha is { } alphaRange)
        {
            alphaHeader = ReadHeader(source, alphaRange);
            if (alphaHeader.Width != header.Width || alphaHeader.Height != header.Height)
                throw JpegXrFormat.Invalid("The alpha channel of the JPEG XR file does not have the size of its image.");

            if (alphaHeader.ColorFormat != JpegXrOutputColorFormat.Gray || alphaHeader.BitDepth != header.BitDepth)
                throw JpegXrFormat.Invalid("The alpha channel of the JPEG XR file does not have the type of the samples of its image.");
        }
        else if (pixelFormat.HasAlpha && header.AlphaPlane is null)
        {
            throw JpegXrFormat.Invalid(string.Create(CultureInfo.InvariantCulture, $"The JPEG XR file has the pixel format {pixelFormat.Name} and no alpha channel."));
        }

        var document = new JpegXrDocument(pixelFormat, image, alpha ?? default, header, alphaHeader);
        document.ReadMetadata(directory, context);
        return document;
    }

    /// <summary>Reads the codestream of the image.</summary>
    public PooledBuffer ReadImage(RandomAccessSource source) => source.ReadToBuffer(_imageOffset, _imageLength);

    /// <summary>Reads the codestream of the separate alpha channel.</summary>
    public PooledBuffer ReadAlpha(RandomAccessSource source) => source.ReadToBuffer(_alphaOffset, _alphaLength);

    private static JpegXrPixelFormat ReadPixelFormat(TiffDirectory directory)
    {
        if (directory.Find(JpegXrFormat.TagPixelFormat) is not { } field)
            throw JpegXrFormat.Invalid("The JPEG XR file has no pixel format.");

        if (field.Type is not (TiffFieldType.Byte or TiffFieldType.Undefined) || field.Count != 16)
            throw JpegXrFormat.Invalid("The pixel format of the JPEG XR file is not a GUID.");

        using var value = directory.ReadValues(field);
        return JpegXrPixelFormat.Get(value.Span);
    }

    private static (long Offset, long Length)? ReadRange(RandomAccessSource source, TiffDirectory directory, ushort offsetTag, ushort lengthTag)
    {
        if (!directory.TryGetUnsigned(offsetTag, out var offset))
            return null;

        if (!directory.TryGetUnsigned(lengthTag, out var length))
            throw JpegXrFormat.Invalid("The JPEG XR file does not give the length of a codestream.");

        // jxrlib writes the position of the end of the alpha channel, which is in the file, for its length
        if (lengthTag == JpegXrFormat.TagAlphaByteCount && length > offset && length <= (ulong)source.Length && length > (ulong)source.Length - offset)
        {
            length -= offset;
        }

        // 0 stands for the end of the file (clause A.7.28)
        if (lengthTag == JpegXrFormat.TagImageByteCount && length == 0 && offset < (ulong)source.Length)
        {
            length = (ulong)source.Length - offset;
        }

        source.EnsureRange((long)offset, (long)length);
        return ((long)offset, (long)length);
    }

    private static JpegXrCodestreamHeader ReadHeader(RandomAccessSource source, (long Offset, long Length) range)
    {
        var length = (int)Math.Min(range.Length, JpegXrCodestreamHeader.MaxLengthWithoutIndexTable);

        // The bytes are charged when the whole codestream is read
        using var data = source.ReadToBuffer(range.Offset, length, charge: false);
        return JpegXrCodestreamHeader.Read(data.RawBuffer, length, scope: null, out _);
    }

    private void ReadMetadata(TiffDirectory directory, ImageCodecContext context)
    {
        var builder = new DecodedMetadataBuilder(context.Tracker, ImageFormat.JpegXr);
        if (ReadSingle(directory, JpegXrFormat.TagWidthResolution) is { } x && ReadSingle(directory, JpegXrFormat.TagHeightResolution) is { } y)
        {
            builder.TrySetResolution(new ImageResolution(x, y));
        }

        // The transformation of the codestream is ignored in a file, whose tag defaults to none (clause A.7.19)
        var transform = directory.TryGetUnsigned(JpegXrFormat.TagSpatialTransform, out var value) && value <= 7 ? (int)value : 0;
        builder.Metadata.Orientation = GetOrientation(transform);
        if (ReadPayload(directory, JpegXrFormat.TagIccProfile, context.Limits.MaxMetadataBytes, builder) is { } icc)
        {
            builder.Charge(icc.Length);
            builder.TryAdoptIccProfile(icc, PixelFormat.ColorModel switch
            {
                JpegXrColorModel.Gray => IccProfileColorSpace.Gray,
                JpegXrColorModel.Cmyk => IccProfileColorSpace.Cmyk,
                _ => IccProfileColorSpace.Rgb,
            });
        }

        if (ReadPayload(directory, JpegXrFormat.TagXmp, context.Limits.MaxMetadataBytes, builder) is { } xmp)
        {
            builder.TryAdoptXmp(xmp);
        }

        var exif = DngExifExtractor.TryExtractJpegXr(directory, context.Limits.MaxMetadataBytes, out var excessiveLength);
        if (excessiveLength > 0)
        {
            builder.Charge(excessiveLength);
        }

        if (exif is not null)
        {
            builder.TryAdoptExif(exif, adoptOrientation: false);
        }

        // Fixed-point and floating-point samples hold linear light (annex C.3), unless a profile says how they are encoded
        if (Output.IsFloatingPoint && builder.Metadata.IccProfile is null)
        {
            builder.Metadata.TransferFunction = ColorTransferFunction.Linear;
        }

        Metadata = builder.Metadata;
    }

    /// <exception cref="ImageResourceLimitException">The payload alone is larger than the metadata limit.</exception>
    private static byte[]? ReadPayload(TiffDirectory directory, ushort tag, long limit, DecodedMetadataBuilder builder)
    {
        if (directory.Find(tag) is { } field && TiffDirectory.GetValueLength(field) is var length && length > limit)
        {
            builder.Charge(length);
        }

        return directory.TryReadBytes(tag, limit);
    }

    private static float? ReadSingle(TiffDirectory directory, ushort tag)
    {
        if (directory.Find(tag) is not { Type: TiffFieldType.Float, Count: 1 } field)
            return null;

        using var buffer = directory.ReadValues(field);
        var value = BinaryPrimitives.ReadSingleLittleEndian(buffer.Span);

        // 0 stands for a resolution that is not known
        return float.IsFinite(value) && value > 0 ? value : null;
    }

    /// <summary>Gets the EXIF orientation of a spatial transformation: flips (bits 0 and 1), then a rotation by 90 degrees clockwise (bit 2).</summary>
    public static ExifOrientation GetOrientation(int transform) => (ExifOrientation)(transform switch
    {
        1 => 4,
        2 => 2,
        3 => 3,
        4 => 6,
        5 => 7,
        6 => 5,
        7 => 8,
        _ => 1,
    });
}
