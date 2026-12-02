using Meziantou.Framework.Imaging.Metadata;

namespace Meziantou.Framework.Imaging;

/// <summary>A snapshot of the information that can be determined about an encoded image without decoding its pixels.</summary>
/// <remarks>
/// <para>
/// Instances are produced by <see cref="Image.Identify(Stream, ImageIdentifyOptions?)"/> and by
/// <see cref="ImageReader{TPixel}.Info"/>. Values that cannot be determined from the examined part of the file are
/// <see langword="null"/>; they are never guessed. In <see cref="ImageIdentifyMode.Header"/> mode, the frame count of a
/// GIF file, for instance, is unknown.
/// </para>
/// <para>
/// <see cref="Metadata"/> and <see cref="Animation"/> are detached copies owned by this instance: modifying them does not
/// affect any image, reader, or other <see cref="ImageInfo"/>.
/// </para>
/// </remarks>
public sealed class ImageInfo
{
    internal ImageInfo(
        ImageFormat format,
        Size size,
        PixelFormat pixelFormat,
        ImageColorModel colorModel,
        int bitsPerComponent,
        int? frameCount,
        bool? isAnimated,
        bool? hasPosterFrame,
        bool? mayHaveTransparency,
        AnimationMetadata? animation,
        ImageMetadata metadata,
        ImageIdentifyMode identifyMode,
        int? collectionEntryCount = null)
    {
        // Internal factory used by codecs: inconsistent snapshots are programming errors, reported eagerly so that unknown
        // values can never be silently replaced by guesses
        if (format == ImageFormat.Unknown || !Enum.IsDefined(format))
            throw new ArgumentOutOfRangeException(nameof(format), format, "The format must be a known image format.");

        if (size.IsEmpty)
            throw new ArgumentOutOfRangeException(nameof(size), size, "The canvas size must be positive.");

        if (!Enum.IsDefined(pixelFormat))
            throw new ArgumentOutOfRangeException(nameof(pixelFormat), pixelFormat, "The pixel format is not valid.");

        if (!Enum.IsDefined(colorModel))
            throw new ArgumentOutOfRangeException(nameof(colorModel), colorModel, "The color model is not valid.");

        // More than 16 bits are the floating-point samples of TIFF and JPEG XL, the integer samples of JPEG XL of up to 24
        // bits, the bit fields of BMP of up to 30 bits, and the FLOAT and UINT samples of OpenEXR, which only the
        // single-precision formats hold
        if (bitsPerComponent is < 1 or > 32 || (bitsPerComponent > 16 && pixelFormat is not (PixelFormat.RgbaFloat or PixelFormat.GrayFloat or PixelFormat.LaFloat)))
            throw new ArgumentOutOfRangeException(nameof(bitsPerComponent), bitsPerComponent, "The bits per component must be between 1 and 16, or between 17 and 32 for a single-precision floating-point format.");

        if (frameCount is <= 0)
            throw new ArgumentOutOfRangeException(nameof(frameCount), frameCount, "The frame count must be positive or unknown (null).");

        if (collectionEntryCount is <= 0)
            throw new ArgumentOutOfRangeException(nameof(collectionEntryCount), collectionEntryCount, "The collection entry count must be positive or unknown (null).");

        if (!Enum.IsDefined(identifyMode))
            throw new ArgumentOutOfRangeException(nameof(identifyMode), identifyMode, "The identify mode is not valid.");

        ArgumentNullException.ThrowIfNull(metadata);

        // A known animation signal contradicts "not animated"
        if (isAnimated == false && (frameCount > 1 || hasPosterFrame == true || animation is not null))
            throw new ArgumentException("An image with several frames, a poster frame or animation settings is animated.", nameof(isAnimated));

        Format = format;
        Size = size;
        PixelFormat = pixelFormat;
        ColorModel = colorModel;
        BitsPerComponent = bitsPerComponent;
        FrameCount = frameCount;
        IsAnimated = isAnimated;
        HasPosterFrame = hasPosterFrame;
        MayHaveTransparency = mayHaveTransparency;
        Animation = animation?.Clone();
        Metadata = metadata.Clone();
        IdentifyMode = identifyMode;
        CollectionEntryCount = collectionEntryCount;
    }

    /// <summary>Gets a copy of this snapshot with another canvas size: the size of the frames a scaled decode produces.</summary>
    /// <param name="size">The canvas size.</param>
    /// <returns>The copy.</returns>
    internal ImageInfo WithSize(Size size)
        => new(Format, size, PixelFormat, ColorModel, BitsPerComponent, FrameCount, IsAnimated, HasPosterFrame, MayHaveTransparency, Animation, Metadata, IdentifyMode, CollectionEntryCount) { CustomFormatInfo = CustomFormatInfo };

    /// <summary>Gets the detected encoded format: <see cref="ImageFormat.Custom"/> for a format read by a <see cref="CustomImageCodec"/>.</summary>
    public ImageFormat Format { get; }

    /// <summary>
    /// Gets the description of the detected format: the one of <see cref="ImageFormatInfo.Get(ImageFormat)"/> for a built-in
    /// format, or the <see cref="CustomImageCodec.FormatInfo"/> of the codec that read the file.
    /// </summary>
    public ImageFormatInfo FormatInfo => CustomFormatInfo ?? ImageFormatInfo.Get(Format);

    /// <summary>Gets the description of the format of a <see cref="CustomImageCodec"/>, or <see langword="null"/> for a built-in format.</summary>
    internal ImageFormatInfo? CustomFormatInfo
    {
        get;
        init
        {
            if ((value is null) != (Format != ImageFormat.Custom))
                throw new ArgumentException("A custom format, and only a custom format, has the description of its codec.", nameof(value));

            field = value;
        }
    }

    /// <summary>
    /// Gets the number of entries of a multi-entry container (the pages of a TIFF document, the representations of an
    /// icon), or <see langword="null"/> for a single-image format or when the examined part of the file does not say.
    /// </summary>
    /// <remarks>
    /// Entries are never animation frames: <see cref="FrameCount"/> describes the image this snapshot is about (the first
    /// page, or the default representation) and stays 1. Use <see cref="ImageCollection"/> to reach the other entries.
    /// </remarks>
    public int? CollectionEntryCount { get; }

    /// <summary>Gets the canvas width, in pixels.</summary>
    public int Width => Size.Width;

    /// <summary>Gets the canvas height, in pixels.</summary>
    public int Height => Size.Height;

    /// <summary>Gets the canvas size, in pixels.</summary>
    public Size Size { get; }

    /// <summary>Gets the pixel format that the untyped <c>Image.Load</c> overloads produce for this file (the default working representation).</summary>
    public PixelFormat PixelFormat { get; }

    /// <summary>Gets the color model of the encoded samples.</summary>
    public ImageColorModel ColorModel { get; }

    /// <summary>
    /// Gets the precision of the encoded samples, in bits per component (for example 1, 2, 4, 8 or 16 for PNG; 8, 10 or 12
    /// for AVIF; 8 to 16 for HEIC; 1 to 16 for JPEG 2000; 1 to 24 for the integer samples of JPEG XL and up to 32 for its
    /// floating-point samples, whose <see cref="PixelFormat"/> is a single-precision format above 16 bits (or a
    /// half-precision one for half-precision samples); 16, 24 or 32 for the floating-point samples of TIFF, whose
    /// <see cref="PixelFormat"/> is a half-precision or single-precision format; 16 (HALF) or 32 (FLOAT or UINT) for
    /// OpenEXR; 1 to 30 for the bit fields of BMP, whose <see cref="PixelFormat"/> is <see cref="PixelFormat.RgbaFloat"/>
    /// above 16 bits). The single-precision formats are <see cref="PixelFormat.RgbaFloat"/>, <see cref="PixelFormat.GrayFloat"/>
    /// and <see cref="PixelFormat.LaFloat"/>, the half-precision ones <see cref="PixelFormat.RgbaHalf"/>,
    /// <see cref="PixelFormat.GrayHalf"/> and <see cref="PixelFormat.LaHalf"/>.
    /// </summary>
    public int BitsPerComponent { get; }

    /// <summary>Gets the number of displayed animation frames (excluding a separate poster frame), or <see langword="null"/> when unknown.</summary>
    public int? FrameCount { get; }

    /// <summary>Gets a value indicating whether the file is an animation, or <see langword="null"/> when unknown.</summary>
    public bool? IsAnimated { get; }

    /// <summary>Gets a value indicating whether the file contains a separate poster frame (APNG default image that is not part of the animation), or <see langword="null"/> when unknown.</summary>
    public bool? HasPosterFrame { get; }

    /// <summary>
    /// Gets a value indicating whether the encoding is capable of producing non-opaque pixels (alpha channel, transparency
    /// chunk, or transparent palette index), or <see langword="null"/> when unknown. This is not the result of a pixel scan.
    /// </summary>
    public bool? MayHaveTransparency { get; }

    /// <summary>Gets the animation-wide information (such as the number of plays), or <see langword="null"/> if the file is not known to be animated.</summary>
    public AnimationMetadata? Animation { get; }

    /// <summary>Gets the metadata found in the examined part of the file.</summary>
    public ImageMetadata Metadata { get; }

    /// <summary>Gets the mode used to produce this snapshot.</summary>
    public ImageIdentifyMode IdentifyMode { get; }
}
