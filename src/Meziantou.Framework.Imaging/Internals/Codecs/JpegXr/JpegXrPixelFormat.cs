namespace Meziantou.Framework.Imaging.Internals;

/// <summary>The meaning of a PIXEL_FORMAT GUID (ITU-T T.832 clause A.7.18, table A.6).</summary>
/// <param name="Name">The name of the format in the specification.</param>
/// <param name="ColorModel">The color model.</param>
/// <param name="HasAlpha">Whether the file has an alpha channel, interleaved or not.</param>
/// <param name="IsPremultiplied">Whether the colors are multiplied by the alpha.</param>
internal sealed record JpegXrPixelFormat(string Name, JpegXrColorModel ColorModel, bool HasAlpha, bool IsPremultiplied)
{
    private static readonly Guid Rgb32 = new("d98c6b95-3efe-47d6-bb25-eb1748ab0cf1");
    private static readonly Guid Rgba32 = new("f5c7ad2d-6a8d-43dd-a7a8-a29935261ae9");
    private static readonly Guid PremultipliedRgba32 = new("3cc4a650-a527-4d37-a916-3142c7ebedba");
    private static readonly Guid RgbFloat96 = new("e3fed78f-e8db-4acf-84c1-e97f6136b327");

    /// <summary>Gets the bytes that most of the GUIDs start with, as they are stored: <c>6fddc324-4e03-4bfe-b185-3d77768dc9</c>.</summary>
    private static ReadOnlySpan<byte> CommonPrefix => [0x24, 0xC3, 0xDD, 0x6F, 0x03, 0x4E, 0xFE, 0x4B, 0xB1, 0x85, 0x3D, 0x77, 0x76, 0x8D, 0xC9];

    /// <summary>Gets the format of a GUID.</summary>
    /// <param name="value">The 16 bytes of the tag.</param>
    /// <exception cref="UnsupportedImageFeatureException">The format is not one that the decoder gives.</exception>
    public static JpegXrPixelFormat Get(ReadOnlySpan<byte> value)
    {
        if (value.StartsWith(CommonPrefix) && GetCommon(value[15]) is { } format)
            return format;

        var guid = new Guid(value);
        if (guid == Rgb32)
            return Rgb("32bppRGB");

        if (guid == Rgba32)
            return Rgb("32bppRGBA", hasAlpha: true);

        if (guid == PremultipliedRgba32)
            return Rgb("32bppPRGBA", hasAlpha: true, isPremultiplied: true);

        if (guid == RgbFloat96)
            return Rgb("96bppRGBFloat");

        var reason = GetUnsupportedName(value) is { } name ? $"The pixel format {name} of the JPEG XR file is not supported." : string.Create(CultureInfo.InvariantCulture, $"The pixel format {guid} of the JPEG XR file is unknown.");
        throw JpegXrFormat.Unsupported(reason, string.Create(CultureInfo.InvariantCulture, $"JPEG XR pixel format: {guid}"));
    }

    /// <summary>Gets the GUID of a format to write, as it is stored.</summary>
    /// <param name="id">The last byte, after the ones that most of the GUIDs start with.</param>
    public static byte[] GetBytes(byte id) => [.. CommonPrefix, id];

    private static JpegXrPixelFormat Rgb(string name, bool hasAlpha = false, bool isPremultiplied = false) => new(name, JpegXrColorModel.Rgb, hasAlpha, isPremultiplied);

    private static JpegXrPixelFormat Gray(string name) => new(name, JpegXrColorModel.Gray, HasAlpha: false, IsPremultiplied: false);

    private static JpegXrPixelFormat Cmyk(string name) => new(name, JpegXrColorModel.Cmyk, HasAlpha: false, IsPremultiplied: false);

    private static JpegXrPixelFormat? GetCommon(byte id) => id switch
    {
        0x05 => Gray("BlackWhite"),
        0x08 => Gray("8bppGray"),
        0x09 => Rgb("16bppBGR555"),
        0x0A => Rgb("16bppBGR565"),
        0x0B => Gray("16bppGray"),
        0x0C => Rgb("24bppBGR"),
        0x0D => Rgb("24bppRGB"),
        0x0E => Rgb("32bppBGR"),
        0x0F => Rgb("32bppBGRA", hasAlpha: true),
        0x10 => Rgb("32bppPBGRA", hasAlpha: true, isPremultiplied: true),
        0x11 => Gray("32bppGrayFloat"),
        0x12 => Rgb("48bppRGBFixedPoint"),
        0x13 => Gray("16bppGrayFixedPoint"),
        0x14 => Rgb("32bppBGR101010"),
        0x15 => Rgb("48bppRGB"),
        0x16 => Rgb("64bppRGBA", hasAlpha: true),
        0x17 => Rgb("64bppPRGBA", hasAlpha: true, isPremultiplied: true),
        0x18 => Rgb("96bppRGBFixedPoint"),
        0x19 => Rgb("128bppRGBAFloat", hasAlpha: true),
        0x1A => Rgb("128bppPRGBAFloat", hasAlpha: true, isPremultiplied: true),
        0x1B => Rgb("128bppRGBFloat"),
        0x1C => Cmyk("32bppCMYK"),
        0x1D => Rgb("64bppRGBAFixedPoint", hasAlpha: true),
        0x1E => Rgb("128bppRGBAFixedPoint", hasAlpha: true),
        0x1F => Cmyk("64bppCMYK"),
        0x3A => Rgb("64bppRGBAHalf", hasAlpha: true),
        0x3B => Rgb("48bppRGBHalf"),
        0x3D => Rgb("32bppRGBE"),
        0x3E => Gray("16bppGrayHalf"),
        0x3F => Gray("32bppGrayFixedPoint"),
        0x40 => Rgb("64bppRGBFixedPoint"),
        0x41 => Rgb("128bppRGBFixedPoint"),
        0x42 => Rgb("64bppRGBHalf"),
        0x54 => Cmyk("32bppCMYKDIRECT"),
        0x55 => Cmyk("64bppCMYKDIRECT"),
        _ => null,
    };

    private static string? GetUnsupportedName(ReadOnlySpan<byte> value) => !value.StartsWith(CommonPrefix) ? null : value[15] switch
    {
        0x2C or 0x2D or 0x43 or 0x56 => "with CMYK colors and an alpha channel",
        >= 0x20 and <= 0x2B => "with arbitrary channels",
        >= 0x2E and <= 0x39 => "with arbitrary channels and an alpha channel",
        >= 0x44 and <= 0x53 => "with YCC colors",
        _ => null,
    };
}
