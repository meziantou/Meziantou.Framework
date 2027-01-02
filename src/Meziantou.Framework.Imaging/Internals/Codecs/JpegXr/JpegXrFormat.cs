using System.Runtime.InteropServices;

namespace Meziantou.Framework.Imaging.Internals;

/// <summary>The constants of the JPEG XR container and codestream, and the exceptions of the decoder.</summary>
internal static class JpegXrFormat
{
    /// <summary>The length of the signature, of the version and of the offset of the image file directory.</summary>
    public const int HeaderLength = 8;

    public const int MacroblockSize = 16;

    /// <summary>The largest number of columns, and of rows, of tiles.</summary>
    public const int MaxTileCount = 4096;

    public const ushort TagXmp = 0x02BC;
    public const ushort TagExif = 0x8769;
    public const ushort TagIccProfile = 0x8773;
    public const ushort TagGps = 0x8825;
    public const ushort TagPixelFormat = 0xBC01;
    public const ushort TagSpatialTransform = 0xBC02;
    public const ushort TagImageWidth = 0xBC80;
    public const ushort TagImageHeight = 0xBC81;
    public const ushort TagWidthResolution = 0xBC82;
    public const ushort TagHeightResolution = 0xBC83;
    public const ushort TagImageOffset = 0xBCC0;
    public const ushort TagImageByteCount = 0xBCC1;
    public const ushort TagAlphaOffset = 0xBCC2;
    public const ushort TagAlphaByteCount = 0xBCC3;

    /// <summary>Gets the first bytes of a codestream: <c>WMPHOTO</c>, and a zero.</summary>
    public static ReadOnlySpan<byte> CodestreamSignature => "WMPHOTO\0"u8;

    /// <summary>
    /// Determines whether the data starts with the header of a JPEG XR file: <c>II</c>, 0xBC, and the version, which is 1, or 0
    /// for the files of the preliminary versions.
    /// </summary>
    public static bool MatchesSignature(ReadOnlySpan<byte> prefix) => prefix.Length >= 4 && prefix[0] == (byte)'I' && prefix[1] == (byte)'I' && prefix[2] == 0xBC && prefix[3] <= 1;

    /// <summary>
    /// Determines whether a tag describes the image and its origin, so that the first directory of EXIF data and the one of a
    /// JPEG XR file hold it alike: the ones of T.832 table A.4, the other ones of EXIF, and the ones of the applications. The
    /// tags that locate data or that give the layout, the orientation and the resolution of a TIFF image do not.
    /// </summary>
    public static bool IsDescriptiveTag(ushort tag) => tag switch
    {
        // 286 and 287 are the position on the page, 301 the transfer function, 306 the date, 315 the artist, 316 the computer
        // and 319 the primary chromaticities
        TiffFormat.DocumentNameTag or TiffFormat.ImageDescriptionTag or DngFormat.MakeTag or DngFormat.ModelTag or TiffFormat.PageNameTag or 286 or 287 or TiffFormat.PageNumberTag => true,
        301 or TiffFormat.SoftwareTag or 306 or 315 or 316 or TiffFormat.WhitePointTag or 319 => true,
        < 0x4000 => false,

        // COLOR_SPACE, the pointer to the interoperability directory, the tags of JPEG XR and the padding
        TagExif or TagIccProfile or TagGps or 0xA001 or 0xA005 or (>= 0xBC00 and <= 0xBCFF) or 0xEA1C => false,
        _ => !IsReservedTag(tag),
    };

    /// <summary>Determines whether T.832 reserves a tag: applications only use the other ones (clause A.7).</summary>
    public static bool IsReservedTag(ushort tag) => tag is (>= 0x1000 and <= 0x3FFF) or (>= 0x5000 and <= 0x7FFF);

    /// <summary>Gets the samples that a buffer holds.</summary>
    public static Span<int> AsInt32(PooledBuffer buffer) => unsafe(MemoryMarshal.Cast<byte, int>(buffer.Span));

    public static InvalidImageContentException Invalid(string message) => new(message, ImageFormat.JpegXr);

    public static UnsupportedImageFeatureException Unsupported(string message, string feature) => new(message, ImageFormat.JpegXr, feature);
}
