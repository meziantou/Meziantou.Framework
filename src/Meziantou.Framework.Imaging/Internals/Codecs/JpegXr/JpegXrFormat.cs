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

    /// <summary>Gets the samples that a buffer holds.</summary>
    public static Span<int> AsInt32(PooledBuffer buffer) => unsafe(MemoryMarshal.Cast<byte, int>(buffer.Span));

    public static InvalidImageContentException Invalid(string message) => new(message, ImageFormat.JpegXr);

    public static UnsupportedImageFeatureException Unsupported(string message, string feature) => new(message, ImageFormat.JpegXr, feature);
}
