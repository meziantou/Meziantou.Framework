namespace Meziantou.Framework.Imaging.Internals;

/// <summary>The pixels that the samples of a JPEG XR file are loaded as.</summary>
internal sealed class JpegXrOutput
{
    private JpegXrOutput()
    {
    }

    /// <summary>Gets the layout of the rows of <see cref="JpegXrRowReader"/>: the default pixel format, or the one of the inks.</summary>
    public required PixelFormat SourcePixelFormat { get; init; }

    public required ImageColorModel ColorModel { get; init; }

    public required int BitsPerSample { get; init; }

    public bool IsCmyk => ColorModel == ImageColorModel.Cmyk;

    /// <summary>Gets a value indicating whether the samples are fixed-point or floating-point numbers.</summary>
    public bool IsFloatingPoint => PixelFormats.IsFloatingPoint(SourcePixelFormat);

    /// <summary>Gets the pixel format of a file loaded without options; the inks of a CMYK file are converted to RGB.</summary>
    public PixelFormat DefaultPixelFormat => SourcePixelFormat switch
    {
        PixelFormat.Cmyk32 => PixelFormat.Rgb24,
        PixelFormat.Cmyk64 => PixelFormat.Rgb48,
        _ => SourcePixelFormat,
    };

    /// <summary>Resolves the pixels of a file.</summary>
    /// <exception cref="InvalidImageContentException">The pixel format of the file does not describe the samples of its codestream.</exception>
    public static JpegXrOutput Create(JpegXrPixelFormat format, JpegXrCodestreamHeader header)
    {
        var isCompatible = format.ColorModel switch
        {
            JpegXrColorModel.Gray => header.ColorFormat == JpegXrOutputColorFormat.Gray && header.BitDepth is not (JpegXrBitDepth.Rgb555 or JpegXrBitDepth.Rgb565 or JpegXrBitDepth.Rgb101010),
            JpegXrColorModel.Cmyk => header.ColorFormat is JpegXrOutputColorFormat.Cmyk or JpegXrOutputColorFormat.CmykDirect && header.BitDepth is JpegXrBitDepth.UInt8 or JpegXrBitDepth.UInt16,
            _ => header.ColorFormat == JpegXrOutputColorFormat.Rgb ? header.BitDepth is not (JpegXrBitDepth.White1 or JpegXrBitDepth.Black1) : header.ColorFormat == JpegXrOutputColorFormat.Rgbe && header.BitDepth == JpegXrBitDepth.UInt8,
        };
        if (!isCompatible)
            throw JpegXrFormat.Invalid(string.Create(CultureInfo.InvariantCulture, $"The JPEG XR file has the pixel format {format.Name}, and its codestream stores {header.ColorFormat} samples of the type {header.BitDepth}."));

        if (format.ColorModel == JpegXrColorModel.Cmyk)
        {
            var is16Bit = header.BitDepth == JpegXrBitDepth.UInt16;
            return new JpegXrOutput
            {
                SourcePixelFormat = is16Bit ? PixelFormat.Cmyk64 : PixelFormat.Cmyk32,
                ColorModel = ImageColorModel.Cmyk,
                BitsPerSample = is16Bit ? 16 : 8,
            };
        }

        var isGray = format.ColorModel == JpegXrColorModel.Gray;
        return new JpegXrOutput
        {
            SourcePixelFormat = header.ColorFormat == JpegXrOutputColorFormat.Rgbe ? DefaultPixelFormats.ForJpegXrFloatingPoint(isGray, format.HasAlpha, isHalf: false) : header.BitDepth switch
            {
                JpegXrBitDepth.Half => DefaultPixelFormats.ForJpegXrFloatingPoint(isGray, format.HasAlpha, isHalf: true),
                JpegXrBitDepth.Fixed16 or JpegXrBitDepth.Fixed32 or JpegXrBitDepth.Float => DefaultPixelFormats.ForJpegXrFloatingPoint(isGray, format.HasAlpha, isHalf: false),
                JpegXrBitDepth.UInt16 or JpegXrBitDepth.Rgb101010 => DefaultPixelFormats.ForJpegXr(isGray, format.HasAlpha, is16Bit: true),
                _ => DefaultPixelFormats.ForJpegXr(isGray, format.HasAlpha, is16Bit: false),
            },
            ColorModel = (isGray, format.HasAlpha) switch
            {
                (true, _) => ImageColorModel.Grayscale,
                (_, true) => ImageColorModel.Rgba,
                _ => ImageColorModel.Rgb,
            },
            BitsPerSample = header.BitDepth switch
            {
                JpegXrBitDepth.White1 or JpegXrBitDepth.Black1 => 1,
                JpegXrBitDepth.Rgb555 => 5,
                JpegXrBitDepth.Rgb565 => 6,
                JpegXrBitDepth.Rgb101010 => 10,
                JpegXrBitDepth.UInt16 or JpegXrBitDepth.Fixed16 or JpegXrBitDepth.Half => 16,
                JpegXrBitDepth.Fixed32 or JpegXrBitDepth.Float => 32,
                _ => 8,
            },
        };
    }
}
