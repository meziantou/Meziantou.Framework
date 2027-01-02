using Meziantou.Framework.Imaging.Internals;

namespace Meziantou.Framework.Imaging.Formats;

/// <summary>
/// Encodes a still image as a JPEG XR file (ITU-T T.832 | ISO/IEC 29199-2; <c>.jxr</c>, <c>.wdp</c> and <c>.hdp</c>),
/// losslessly or not.
/// </summary>
/// <remarks>
/// <para>
/// Gray pixels (<see cref="Gray8"/>, <see cref="Gray16"/>, <see cref="GrayHalf"/>, <see cref="GrayFloat"/>), RGB pixels
/// (<see cref="Rgb24"/>, <see cref="Rgb48"/>), RGBA pixels (<see cref="Rgba32"/>, <see cref="Bgra32"/>, <see cref="Rgba64"/>,
/// <see cref="RgbaHalf"/>, <see cref="RgbaFloat"/>) and CMYK pixels (<see cref="Cmyk32"/>, <see cref="Cmyk64"/>) are stored
/// with the depth they have. The format has no gray pixels with alpha: they are written as RGBA. The opacity is stored in a
/// codestream of its own and is never quantized: it is exact, except that the one of single-precision pixels is rounded.
/// </para>
/// <para>
/// Floating-point samples hold linear light. Single-precision samples cannot be stored without loss: a lossless encoder
/// rejects them with an <see cref="UnsupportedImageFeatureException"/>, and a lossy one rounds them to 13 bits of mantissa
/// before the compression. A lossy encoder rejects the samples that are infinite or not numbers.
/// </para>
/// <para>
/// The ICC profile, the EXIF profile, the XMP packet, the resolution and the orientation are stored. The thumbnail of the
/// EXIF profile is left out. The other metadata follows <see cref="ImageEncoder.MetadataHandling"/>.
/// </para>
/// </remarks>
public sealed class JpegXrEncoder : ImageEncoder
{
    /// <inheritdoc />
    public override ImageFormat Format => ImageFormat.JpegXr;

    internal override ImageEncoderCodec Codec => JpegXrEncoderCodec.Instance;

    /// <summary>Gets the kind of compression. Defaults to <see cref="JpegXrCompression.Lossless"/>.</summary>
    /// <exception cref="ArgumentOutOfRangeException">The value is not a defined <see cref="JpegXrCompression"/>.</exception>
    public JpegXrCompression Compression
    {
        get;
        init
        {
            if (!Enum.IsDefined(value))
                throw new ArgumentOutOfRangeException(nameof(value), value, "The compression is not valid.");

            field = value;
        }
    }

    /// <summary>Gets the quality of a lossy image, from 1 (the smallest output) to 100 (the best quality). Defaults to 90. A lossless image ignores it.</summary>
    /// <remarks>The scale is the one of <see cref="JpegEncoder.Quality"/>: a photograph looks about the same at the same quality.</remarks>
    /// <exception cref="ArgumentOutOfRangeException">The value is not between 1 and 100.</exception>
    public int Quality
    {
        get;
        init
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(value, 1);
            ArgumentOutOfRangeException.ThrowIfGreaterThan(value, 100);
            field = value;
        }
    } = 90;

    /// <summary>Gets the chroma subsampling of a lossy RGB image. Defaults to <see cref="JpegXrChromaSubsampling.Ratio444"/>. Lossless, gray and CMYK images ignore it.</summary>
    /// <exception cref="ArgumentOutOfRangeException">The value is not a defined <see cref="JpegXrChromaSubsampling"/>.</exception>
    public JpegXrChromaSubsampling ChromaSubsampling
    {
        get;
        init
        {
            if (!Enum.IsDefined(value))
                throw new ArgumentOutOfRangeException(nameof(value), value, "The chroma subsampling is not valid.");

            field = value;
        }
    }

    /// <summary>Gets the levels of the transform whose blocks overlap. Defaults to <see cref="JpegXrOverlap.Auto"/>.</summary>
    /// <remarks>An image of at most 16 pixels wide with subsampled chroma cannot have two levels: <see cref="JpegXrOverlap.TwoLevels"/> is then written as <see cref="JpegXrOverlap.OneLevel"/>.</remarks>
    /// <exception cref="ArgumentOutOfRangeException">The value is not a defined <see cref="JpegXrOverlap"/>.</exception>
    public JpegXrOverlap Overlap
    {
        get;
        init
        {
            if (!Enum.IsDefined(value))
                throw new ArgumentOutOfRangeException(nameof(value), value, "The overlap is not valid.");

            field = value;
        }
    }

    /// <summary>Gets the width of the tiles in pixels, a multiple of 16, or 0 (the default) for a single column of tiles.</summary>
    /// <remarks>An image has at most 4,096 columns of tiles: the save of an image that needs more throws an <see cref="ArgumentException"/>.</remarks>
    /// <exception cref="ArgumentOutOfRangeException">The value is negative, is more than 1,048,560, or is not a multiple of 16.</exception>
    public int TileWidth
    {
        get;
        init
        {
            ValidateTileSize(value);
            field = value;
        }
    }

    /// <summary>Gets the height of the tiles in pixels, a multiple of 16, or 0 (the default) for a single row of tiles.</summary>
    /// <remarks>An image has at most 4,096 rows of tiles: the save of an image that needs more throws an <see cref="ArgumentException"/>.</remarks>
    /// <exception cref="ArgumentOutOfRangeException">The value is negative, is more than 1,048,560, or is not a multiple of 16.</exception>
    public int TileHeight
    {
        get;
        init
        {
            ValidateTileSize(value);
            field = value;
        }
    }

    /// <summary>Gets a value indicating whether floating-point samples are stored without reduction to integer pixels: always.</summary>
    internal override bool StoresFloatingPointSamples => true;

    /// <summary>Gets a value indicating whether CMYK pixels are stored as they are: always.</summary>
    internal override bool StoresCmykPixels => true;

    /// <summary>16-bit RGB pixels and floating-point gray pixels are stored as they are, not widened to RGBA.</summary>
    internal override bool StoresPixelFormat(PixelFormat format) => format is PixelFormat.Rgb48 or PixelFormat.GrayFloat or PixelFormat.GrayHalf || base.StoresPixelFormat(format);

    private static void ValidateTileSize(int value, [System.Runtime.CompilerServices.CallerArgumentExpression(nameof(value))] string? name = null)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(value, name);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(value, ushort.MaxValue * JpegXrFormat.MacroblockSize, name);
        if (value % JpegXrFormat.MacroblockSize != 0)
            throw new ArgumentOutOfRangeException(name, value, "The size of the tiles is not a multiple of 16.");
    }
}
