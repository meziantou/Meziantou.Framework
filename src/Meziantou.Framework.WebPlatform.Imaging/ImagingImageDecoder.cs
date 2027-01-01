using System.Buffers.Binary;
using System.Diagnostics.CodeAnalysis;
using System.IO.Hashing;
using System.Runtime.InteropServices;
using Meziantou.Framework.Imaging;
using Meziantou.Framework.Imaging.Internals;
using Meziantou.Framework.WebPlatform.Infra;
using Meziantou.Framework.WebPlatform.Rendering;
using CicpColorDescription = Meziantou.Framework.Imaging.Metadata.CicpColorDescription;
using ColorTransferFunction = Meziantou.Framework.Imaging.Metadata.ColorTransferFunction;
using ContentLightLevel = Meziantou.Framework.Imaging.Metadata.ContentLightLevel;
using IccProfile = Meziantou.Framework.Imaging.Metadata.IccProfile;
using IccProfileColorSpace = Meziantou.Framework.Imaging.Metadata.IccProfileColorSpace;
using IccRenderingIntent = Meziantou.Framework.Imaging.Metadata.IccRenderingIntent;
using MasteringDisplayColorVolume = Meziantou.Framework.Imaging.Metadata.MasteringDisplayColorVolume;

namespace Meziantou.Framework.WebPlatform.Imaging;

/// <summary>
/// Decodes the raster images with the codecs of Meziantou.Framework.Imaging
/// (https://html.spec.whatwg.org/multipage/images.html#img-decoding-process): PNG (including the animated PNG), JPEG, GIF,
/// WebP, AVIF, JPEG XL, BMP and ICO/CUR. The format is sniffed; the other formats the codecs read (QOI, TGA, TIFF, Netpbm,
/// ANI) are not decoded, as in the browsers. The colors are converted to sRGB (with the embedded color profile, or the CICP
/// color description of an image without profile), and the EXIF orientation given by the core library is applied. The colors
/// of a still image whose profile has a gamut wider than sRGB, or of a CMYK image, are converted to Display P3 with 16 bits
/// per component instead: they are converted to the color space of the bitmap they are drawn on (a Display P3 canvas keeps
/// them, an sRGB bitmap clips them).
/// </summary>
/// <remarks>
/// <para>
/// Only the header of the image is read when the decoder is created (and the structure of an animation: the number of frames
/// and their durations, without decoding a pixel). The frames are decoded on demand by a forward-only reader of the codecs,
/// which composites them: the reader is kept between the calls while the frames are requested in order, and reopened when an
/// earlier frame is requested, so the memory of an animation is the one of its compositor, whatever its number of frames.
/// </para>
/// <para>
/// An incomplete or corrupted image is decoded up to the last row the codec wrote before it failed (the other rows are
/// transparent, as in the browsers), when the codec writes the rows as it decodes them: PNG, baseline JPEG and BMP. An image
/// of which no row can be decoded cannot be decoded. An incomplete JPEG XL image is what its complete sections show: its
/// colors at a low resolution, or the passes that were received.
/// </para>
/// <para>
/// The codecs decode in their lenient mode (<see cref="DecodingStrictness.Lenient"/>): they accept the deviations from the
/// specifications that the browsers accept. What the browsers accept and the codecs still reject is rewritten before the
/// image is given to the codec (<see cref="NormalizePng"/>, <see cref="Repair"/>).
/// </para>
/// </remarks>
internal sealed class ImagingImageDecoder : RenderingImageDecoder
{
    /// <summary>The number of pixels of the largest image that is decoded: the one of the largest surface of the backend.</summary>
    internal const int MaxPixelCount = 268_435_456;

    /// <summary>The number of pixels whose colors are converted at once.</summary>
    private const int ColorBlockSize = 1024;

    /// <summary>
    /// The limits of the codecs: an image of at most <see cref="MaxPixelCount"/> pixels (a larger one is not decoded, whatever
    /// the size of its file), and 16 bytes per pixel for the buffers of a decoder (the canvas of the compositor, the frame, the
    /// coefficients of a progressive JPEG image). The number of frames and the pixels decoded over the life of a reader are not
    /// limited: an animation is decoded frame by frame as it is played, with the memory of one frame. The decoding is lenient,
    /// as in the browsers.
    /// </summary>
    /// <remarks>They are also the limits of the images that the backend creates from pixels, which it only reads and draws.</remarks>
    internal static ImageConfiguration Configuration { get; } = CreateConfiguration(16L * MaxPixelCount);

    /// <summary>Creates a configuration with the limits of <see cref="Configuration"/>, but the one of the memory.</summary>
    /// <param name="maxLiveAllocationBytes">The most bytes of the pixels of an image and of the buffers of the operations on it.</param>
    /// <param name="maxDegreeOfParallelism">The most threads of an operation on the image.</param>
    internal static ImageConfiguration CreateConfiguration(long maxLiveAllocationBytes, int maxDegreeOfParallelism = 1) => new()
    {
        MaxDegreeOfParallelism = maxDegreeOfParallelism,
        DecodingStrictness = DecodingStrictness.Lenient,
        Limits = new ImageResourceLimits
        {
            MaxWidth = MaxPixelCount,
            MaxHeight = MaxPixelCount,
            MaxFramePixels = MaxPixelCount,
            MaxFrames = int.MaxValue,
            MaxTotalPixels = long.MaxValue,
            MaxEncodedBytes = long.MaxValue,
            MaxLiveAllocationBytes = maxLiveAllocationBytes,
        },
    };

    /// <summary>
    /// The limits of the reading of the structure of an animation, whose cost does not depend on its pixels: more frames than
    /// an animation plays, and the memory that describes them. A few bytes may declare any number of frames.
    /// </summary>
    private static ImageConfiguration StructureConfiguration { get; } = new()
    {
        DecodingStrictness = DecodingStrictness.Lenient,
        Limits = new ImageResourceLimits
        {
            MaxWidth = MaxPixelCount,
            MaxHeight = MaxPixelCount,
            MaxFramePixels = MaxPixelCount,
            MaxFrames = 1_000_000,
            MaxEncodedBytes = long.MaxValue,
            MaxLiveAllocationBytes = 256L * 1024 * 1024,
        },
    };

    // The pixels are decoded as RGBA: the color profile of a grayscale image, which cannot label them, is applied by the decoder.
    // The floating-point samples outside of [0, 1] are clipped
    private static readonly PixelConversionOptions Conversion = new() { DiscardIncompatibleColorProfile = true, OutOfRangeSamples = OutOfRangeSampleHandling.Clip };
    private static readonly ImageIdentifyOptions IdentifyOptions = new() { Configuration = Configuration };
    // The colors of a CMYK JPEG or JPEG XL image are converted to sRGB with its CMYK profile (or a profile of the printing inks when it has
    // none), as in the browsers: no pixel format holds inks. As in the browsers (Chromium), they are the ones of the perceptual intent,
    // whatever the intent of the profile, and the black point is not compensated
    private static readonly CmykConversionOptions CmykConversion = new() { Transform = new IccColorTransformOptions { BlackPointCompensation = false, Intent = IccRenderingIntent.Perceptual } };
    private static readonly ImageDecodeOptions DecodeOptions = new() { Configuration = Configuration, Conversion = Conversion, CmykConversion = CmykConversion };
    private static readonly ImageReaderOptions ReaderOptions = new() { Configuration = Configuration, Conversion = Conversion, CmykConversion = CmykConversion };

    // The CMYK images decoded to Display P3: the gamut of the printing inks is wider than the one of sRGB (cyan)
    private static readonly ImageDecodeOptions DisplayP3CmykDecodeOptions = new() { Configuration = Configuration, Conversion = Conversion, CmykConversion = new CmykConversionOptions { DestinationProfile = IccProfile.DisplayP3, Transform = CmykConversion.Transform } };

    // The gain maps are applied with all the headroom of their high dynamic range rendition
    private static readonly ImageDecodeOptions GainMapDecodeOptions = new() { Configuration = Configuration };

    // The conversion that tells whether a profile has colors outside of the gamut of sRGB
    private static readonly IccColorTransformOptions UnboundedConversion = new() { ClipFloatingPointSamples = false };

    // The conversion of the colors of a Display P3 CICP color description to sRGB, without clipping
    private static readonly Lazy<IccColorTransform> DisplayP3ToSrgb = new(() => IccColorTransform.Create(IccProfile.DisplayP3, IccProfile.Srgb, UnboundedConversion));

    // The high dynamic range samples (PQ, HLG) of a CICP color description are tone mapped to sRGB, as the browsers display
    // them on a screen of standard dynamic range
    private static readonly IccColorTransformOptions CicpConversion = new() { ToneMapping = HdrToneMappingOptions.Default };

    private readonly ImageFormat _format;
    private readonly int _width;
    private readonly int _height;
    private readonly int _frameCount;
    private readonly int _repetitionCount;

    // The durations of the frames of an animation in milliseconds, or null for a still image
    private readonly double[]? _durations;
    private readonly bool _isGrayscale;
    private readonly bool _isCmyk;
    private readonly bool _hasWideSamples;

    // The encoded image: the bytes of the resource, or a copy without what the codec rejects (see NormalizePng and Repair)
    private ReadOnlyMemory<byte> _data;
    private bool _repaired;
    private bool _disposed;

    // The embedded color profile and its conversion to sRGB (created the first time the colors are converted), and its
    // conversion to sRGB without clipping when its gamut is wider than the one of sRGB
    private IccProfile? _colorProfile;
    private IccColorTransform? _colorTransform;
    private IccColorTransform? _extendedTransform;

    // The CICP color description of an image without color profile whose colors are not sRGB (e.g. a JPEG XL or AVIF image
    // in Display P3, or with PQ samples), or null, and the light levels that give the peak of its high dynamic range samples
    private readonly CicpColorDescription? _cicp;
    private readonly ContentLightLevel? _contentLightLevel;
    private readonly MasteringDisplayColorVolume? _masteringDisplay;

    // Whether the image has a gain map that gives its high dynamic range rendition (searched the first time a frame is decoded)
    private bool? _hasGainMap;

    // The reader of the frames and the index of the next frame it reads: it holds the last composited frame of an animation
    private ImageReader<Rgba32>? _reader;
    private int _nextFrame;

    private ImagingImageDecoder(ReadOnlyMemory<byte> data, bool repaired, ImageInfo info, int frameCount, double[]? durations, int repetitionCount)
    {
        _data = data;
        _repaired = repaired;
        _format = info.Format;
        _width = info.Width;
        _height = info.Height;
        _frameCount = frameCount;
        _durations = durations;
        _repetitionCount = repetitionCount;
        _isGrayscale = info.ColorModel is ImageColorModel.Grayscale or ImageColorModel.GrayscaleAlpha;
        _isCmyk = info.ColorModel is ImageColorModel.Cmyk or ImageColorModel.Ycck;
        _hasWideSamples = info.BitsPerComponent > 8;
        _colorProfile = info.Metadata.IccProfile ?? GetImpliedColorProfile(info, data.Span, _isGrayscale);

        // The high dynamic range colors of a profile are described by its cicp tag (e.g. the WebP images of the canvases)
        if (_colorProfile is { ColorSpace: IccProfileColorSpace.Rgb, Cicp: { } profileCicp } && !_isGrayscale && !_isCmyk && HdrImages.IsSupported(profileCicp))
        {
            _cicp = profileCicp;
            _colorProfile = null;
        }
        else
        {
            _cicp = _colorProfile is null && info.Metadata.Cicp is { } cicp && !IsSrgb(cicp) ? cicp : null;
        }

        _contentLightLevel = info.Metadata.ContentLightLevel;
        _masteringDisplay = info.Metadata.MasteringDisplay;
    }

    /// <inheritdoc/>
    public override int Width => _width;

    /// <inheritdoc/>
    public override int Height => _height;

    /// <inheritdoc/>
    public override long DecodedByteCount => base.DecodedByteCount * (_format == ImageFormat.Png && _hasWideSamples && _frameCount == 1 ? 2 : 1);

    /// <inheritdoc/>
    public override int FrameCount => _frameCount;

    /// <inheritdoc/>
    public override int RepetitionCount => _repetitionCount;

    /// <inheritdoc/>
    public override double GetFrameDuration(int index) => _durations is { } durations && (uint)index < (uint)durations.Length ? durations[index] : 0;

    /// <summary>Returns the MIME type of a format, for the telemetry.</summary>
    private static string GetMimeType(ImageFormat format) => format switch
    {
        ImageFormat.Png => "image/png",
        ImageFormat.Jpeg => "image/jpeg",
        ImageFormat.Gif => "image/gif",
        ImageFormat.WebP => "image/webp",
        ImageFormat.Avif => "image/avif",
        ImageFormat.JpegXl => "image/jxl",
        ImageFormat.Bmp => "image/bmp",
        ImageFormat.Ico or ImageFormat.Cur => "image/x-icon",
        _ => "application/octet-stream",
    };

    /// <summary>Opens an image, or returns null when it is not an image the codecs can decode, or when it is too large.</summary>
    /// <param name="data">The encoded image.</param>
    /// <param name="maxPixelCount">The number of pixels of the largest image that is decoded, at most <see cref="MaxPixelCount"/>.</param>
    public static ImagingImageDecoder? Create(ReadOnlyMemory<byte> data, int maxPixelCount = MaxPixelCount)
    {
        // The format is sniffed (the SVG images, which are rendered by the painting of their document, are not decoded)
        if (data.IsEmpty)
            return null;

        try
        {
            // Only the formats of the web are decoded
            var format = Image.DetectFormat(data.Span);
            if (format is not (ImageFormat.Png or ImageFormat.Jpeg or ImageFormat.Gif or ImageFormat.WebP or ImageFormat.Avif or ImageFormat.JpegXl or ImageFormat.Bmp or ImageFormat.Ico or ImageFormat.Cur))
                return null;

            var bytes = data;
            double[]? durations = null;
            int? repetitionCount = null;
            switch (format)
            {
                case ImageFormat.Png:
                    bytes = NormalizePng(bytes, out var animation);
                    if (animation is not null)
                    {
                        // The codec composites the frames of the animation
                        durations = new double[animation.Frames.Count];
                        for (var i = 0; i < durations.Length; i++)
                        {
                            durations[i] = animation.Frames[i].Duration;
                        }

                        repetitionCount = animation.RepetitionCount;
                    }

                    break;

                case ImageFormat.Gif:
                    durations = ReadGifFrameDurations(bytes.Span);
                    break;

                case ImageFormat.WebP:
                    durations = ReadWebPFrameDurations(bytes.Span);
                    break;
            }

            ImageInfo info;
            var repaired = false;
            try
            {
                info = Image.Identify(bytes.Span, IdentifyOptions);
            }
            catch (InvalidImageContentException) when (format == ImageFormat.Png && RepairPngAncillaryChunks(bytes.Span) is { } repairedBytes)
            {
                bytes = repairedBytes;
                repaired = true;
                info = Image.Identify(bytes.Span, IdentifyOptions);
            }

            if (info.Width < 1 || info.Height < 1 || (long)info.Width * info.Height > maxPixelCount)
                return null;

            // The readers of the codec read a stream: the bytes are the ones of an array
            if (!unsafe(MemoryMarshal.TryGetArray(bytes, out _)))
            {
                bytes = bytes.ToArray();
            }

            if ((format == ImageFormat.Avif && info.FrameCount > 1) || (format == ImageFormat.JpegXl && info.IsAnimated is true))
            {
                // An AVIF image sequence or a JPEG XL animation (whose frames the header does not count): the durations of its
                // frames are read from its structure (the container of an AVIF image gives them per sample, the header of each
                // JPEG XL frame has its own); its loop count is the number of plays of the codec
                durations = ReadFrameDurations(bytes.Span, format);
                var plays = info.Animation?.TotalPlays ?? 0;
                repetitionCount = durations.Length <= 1 ? 0 : plays == 0 ? -1 : plays - 1;
            }

            // A GIF or WebP image of one frame is a still image. The loop count is read by the library, as the browsers
            // interpret it (the one of the codec is a number of plays).
            var frameCount = Math.Max(1, durations?.Length ?? 0);
            if (repetitionCount is null)
            {
                durations = frameCount > 1 ? durations : null;
                repetitionCount = frameCount > 1 ? ImageMetadata.GetAnimationRepetitionCount(data.Span) ?? 0 : 0;
            }

            return new ImagingImageDecoder(bytes, repaired, info, frameCount, durations, repetitionCount.Value);
        }
        catch (Exception ex) when (IsDecodingError(ex))
        {
            // An unreadable header, an unsupported feature (e.g. a CMYK JPEG image), or an image larger than the limits
            return null;
        }
    }

    /// <inheritdoc/>
    public override RenderingImage? DecodeFrame(int index, ExifOrientation orientation, bool convertToSrgb)
    {
        IsLastFrameIncomplete = false;
        var format = GetMimeType(_format);
        var measure = WebPlatformTelemetry.StartImageDecode(format, _width, _height);
        ImagingRenderingImage? image = null;
        Exception? exception = null;
        try
        {
            image = DecodeFrameCore(index, orientation, convertToSrgb);
        }
        catch (Exception ex)
        {
            exception = ex;
            throw;
        }
        finally
        {
            WebPlatformTelemetry.StopImageDecode(measure, format, decoded: image is not null, exception);
        }

        // The colors of a still image outside of the gamut of sRGB are decoded again, without clipping, when a bitmap of a
        // wider gamut or of half floats draws the image
        if (image is not null && convertToSrgb && _frameCount == 1 && (_extendedTransform is not null || _isCmyk || IsDisplayP3(_cicp)))
        {
            var (data, width, height, isCmyk) = (_data, _width, _height, _isCmyk);
            var transform = _isCmyk ? null : _extendedTransform ?? DisplayP3ToSrgb.Value;
            image.SetWideGamutSource(() => DecodeWideGamutImage(data, width, height, isCmyk, transform, orientation), Dom.ImageDataPixelFormat.RgbaFloat16, isCmyk ? RenderingColorSpace.DisplayP3 : RenderingColorSpace.Srgb);
        }

        // The high dynamic range colors are decoded again, without compressing them, when a bitmap of half floats draws the image
        if (image is not null && convertToSrgb && _frameCount == 1)
        {
            var (data, width, height, cicp) = (_data, _width, _height, _cicp);
            if (HasGainMap())
            {
                image.SetHdrSource(() => DecodeHdrImage(data, width, height, cicp: null, orientation));
            }
            else if (HdrImages.IsSupported(cicp))
            {
                image.SetHdrSource(() => DecodeHdrImage(data, width, height, cicp, orientation));
            }
        }

        return image;
    }

    /// <summary>Returns whether the image has a gain map that turns its standard dynamic range colors into high dynamic range ones.</summary>
    private bool HasGainMap()
    {
        return _hasGainMap ??= Find();

        bool Find()
        {
            // The images of the Multi-Picture Format index of a JPEG image, or the derived items of an AVIF image: most images
            // have none, so that their data is not copied
            if (!(_format switch
            {
                ImageFormat.Jpeg => _data.Span.IndexOf("MPF\0"u8) >= 0,
                ImageFormat.Avif => _data.Span.IndexOf("tmap"u8) >= 0,
                _ => false,
            }))
            {
                return false;
            }

            try
            {
                return AuxiliaryImageCollection.Load(_data.Span, Configuration).GainMapImage?.GainMapMetadata is { } metadata && metadata.AlternateHdrHeadroom > metadata.BaseHdrHeadroom;
            }
            catch (Exception ex) when (IsDecodingError(ex))
            {
                return false;
            }
        }
    }

    /// <summary>
    /// Decodes the high dynamic range rendition of a still image (PQ or HLG samples, or the gain map of a JPEG or AVIF image)
    /// to sRGB half floats where 1 is the white of the standard dynamic range, or returns null when it cannot be decoded
    /// at once (it is incomplete, corrupted or needs too much memory): its colors are then the ones of the standard dynamic
    /// range.
    /// </summary>
    /// <param name="data">The encoded image.</param>
    /// <param name="width">The width of the encoded image.</param>
    /// <param name="height">The height of the encoded image.</param>
    /// <param name="cicp">The color description of the PQ or HLG samples, or null for an image with a gain map.</param>
    /// <param name="orientation">The EXIF orientation that is applied.</param>
    private static ImagingRenderingImage? DecodeHdrImage(ReadOnlyMemory<byte> data, int width, int height, CicpColorDescription? cicp, ExifOrientation orientation)
    {
        Image? image = null;
        try
        {
            RgbaHalf[]? halves;
            if (cicp is null)
            {
                var images = AuxiliaryImageCollection.Load(data.Span, Configuration);
                using var decoded = images.DecodeHdr(images.GainMapImage?.GainMapMetadata?.AlternateHdrHeadroom ?? 0, GainMapDecodeOptions);
                halves = decoded.Width == width && decoded.Height == height ? HdrImages.ConvertToExtendedSrgb(decoded) : null;
            }
            else
            {
                using var decoded = Image.Load<Rgba64>(data.Span, DecodeOptions);
                var pixels = new Rgba64[checked(decoded.Width * decoded.Height)];
                decoded.Frames[0].CopyPixelDataTo(pixels, 0);
                halves = decoded.Width == width && decoded.Height == height ? HdrImages.ConvertToExtendedSrgb(pixels, cicp) : null;
            }

            if (halves is null)
                return null;

            image = Image.ImportPixelBytes<RgbaHalf>(unsafe(MemoryMarshal.AsBytes(halves.AsSpan())), width, height, width * 8, Configuration);
            image.Metadata.Orientation = (Meziantou.Framework.Imaging.Metadata.ExifOrientation)orientation;
            image.AutoOrient();
            var result = new ImagingRenderingImage(image, RenderingColorSpace.Srgb);
            image = null;
            return result;
        }
        catch (Exception ex) when (IsDecodingError(ex))
        {
            return null;
        }
        finally
        {
            image?.Dispose();
        }
    }

    private ImagingRenderingImage? DecodeFrameCore(int index, ExifOrientation orientation, bool convertToSrgb)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentOutOfRangeException.ThrowIfNegative(index);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(index, FrameCount);

        try
        {
            var transform = convertToSrgb ? GetColorTransform() : null;

            if (_format == ImageFormat.Png && _hasWideSamples && _frameCount == 1 && transform is null && (!convertToSrgb || _cicp is null))
            {
                var image = DecodeWidePng();
                if (image is null)
                    return null;

                try
                {
                    image.Metadata.Orientation = (Meziantou.Framework.Imaging.Metadata.ExifOrientation)orientation;
                    image.AutoOrient();
                    var result = new ImagingRenderingImage(image, RenderingColorSpace.Srgb);
                    image = null;
                    return result;
                }
                finally
                {
                    image?.Dispose();
                }
            }

            byte[]? pixels = null;
            if (_format is ImageFormat.Ico or ImageFormat.Cur)
            {
                pixels = DecodeRepresentation();
            }
            else if (transform is not null && _hasWideSamples && _frameCount == 1)
            {
                // The colors of the samples of 16 bits are converted before they are reduced to 8 bits
                pixels = DecodeWideImage(transform);
                transform = pixels is null ? transform : null;
            }

            var cicp = convertToSrgb ? _cicp : null;
            if (pixels is null && cicp is not null && _hasWideSamples && _frameCount == 1)
            {
                pixels = DecodeWideCicpImage(cicp);
                cicp = pixels is null ? cicp : null;
            }

            pixels ??= DecodeSequentialFrame(index);
            if (pixels is null)
                return null;

            if (transform is not null)
            {
                ConvertColors(pixels, transform);
            }
            else if (cicp is not null)
            {
                ConvertCicpColors(pixels, cicp);
            }

            return ApplyOrientation(pixels, _width, _height, orientation);
        }
        catch (Exception ex) when (IsDecodingError(ex))
        {
            // The data is corrupted, uses a feature the codec does not support, or needs too much memory
            CloseReader();
            return null;
        }
    }

    private Image<Rgba64>? DecodeWidePng()
    {
        while (true)
        {
            Image<Rgba64>? image = new(_width, _height, Configuration);
            try
            {
                try
                {
                    using var reader = OpenReader<Rgba64>();
                    if (!reader.ReadFrameInto(image))
                    {
                        return null;
                    }
                }
                catch (InvalidImageContentException)
                {
                    if (!_repaired)
                    {
                        _repaired = true;
                        if (Repair(_format, _data.Span) is { } repaired)
                        {
                            _data = repaired;
                            continue;
                        }
                    }

                    // Keep the rows and interlace passes written before the failure, without reducing their precision.
                    var pixels = new byte[checked(_width * _height * 8)];
                    image.Frames[0].CopyPixelBytesTo(pixels);
                    if (!HasDecodedPixels(pixels))
                    {
                        return null;
                    }

                    IsLastFrameIncomplete = true;
                }

                var result = image;
                image = null;
                return result;
            }
            finally
            {
                image?.Dispose();
            }
        }
    }

    /// <summary>
    /// Whether an exception is a failure of the decoding of an image (and not a programming error of the caller): the errors
    /// of the codecs, and the errors a codec may raise on corrupted data it did not expect.
    /// </summary>
    private static bool IsDecodingError(Exception exception)
        => exception is ImageException or IOException or InvalidOperationException or ArgumentException or NotSupportedException or ArithmeticException or IndexOutOfRangeException or OutOfMemoryException;

    /// <summary>
    /// Decodes the image of an icon or of a cursor: its largest representation, then the one with the most bits per pixel
    /// (the representations are not the frames of an animation, and the sequential readers do not read them).
    /// </summary>
    private byte[]? DecodeRepresentation()
    {
        using var image = Image.Load<Rgba32>(_data.Span, DecodeOptions);
        return image.Width == _width && image.Height == _height ? CopyPixels(image) : null;
    }

    /// <summary>
    /// Decodes a still image whose samples have 16 bits, with its colors converted to sRGB before the samples are reduced to
    /// 8 bits (the dark colors of a wide gamut would lose their precision otherwise), or returns null when the image is not
    /// complete or needs too much memory: it is then decoded with samples of 8 bits (see <see cref="DecodeSequentialFrame"/>).
    /// </summary>
    private byte[]? DecodeWideImage(IccColorTransform transform)
    {
        try
        {
            using var image = Image.Load<Rgba64>(_data.Span, DecodeOptions);
            if (image.Width != _width || image.Height != _height)
                return null;

            var pixels = new byte[checked(_width * _height * 4)];
            image.Frames[0].ProcessPixelRows((pixels, transform), static (accessor, state) =>
            {
                var (pixels, transform) = state;
                var sourceChannels = transform.SourceChannelCount;
                Span<ushort> source = stackalloc ushort[ColorBlockSize * 3];
                Span<ushort> converted = stackalloc ushort[ColorBlockSize * 3];
                for (var y = 0; y < accessor.Height; y++)
                {
                    var row = accessor.GetRowSpan(y);
                    var destination = pixels.AsSpan(y * accessor.Width * 4, accessor.Width * 4);
                    while (!row.IsEmpty)
                    {
                        // The samples of the transform have no alpha (the gray of a grayscale image is its red component)
                        var block = row[..Math.Min(ColorBlockSize, row.Length)];
                        for (var i = 0; i < block.Length; i++)
                        {
                            source[i * sourceChannels] = block[i].R;
                            if (sourceChannels == 3)
                            {
                                source[(i * 3) + 1] = block[i].G;
                                source[(i * 3) + 2] = block[i].B;
                            }
                        }

                        transform.Convert(source[..(block.Length * sourceChannels)], converted[..(block.Length * 3)]);
                        for (var i = 0; i < block.Length; i++)
                        {
                            destination[i * 4] = ToByte(converted[i * 3]);
                            destination[(i * 4) + 1] = ToByte(converted[(i * 3) + 1]);
                            destination[(i * 4) + 2] = ToByte(converted[(i * 3) + 2]);
                            destination[(i * 4) + 3] = ToByte(block[i].A);
                        }

                        row = row[block.Length..];
                        destination = destination[(block.Length * 4)..];
                    }
                }
            });

            return pixels;
        }
        catch (Exception ex) when (ex is ImageException or OutOfMemoryException)
        {
            return null;
        }
    }

    /// <summary>
    /// Decodes the colors of a still image outside of the gamut of sRGB (its profile is wider, its CICP color description is
    /// Display P3 as in the PNG images of the Display P3 canvases, or it is a CMYK image), or returns null when it cannot be
    /// decoded at once (it is incomplete, corrupted or needs too much memory): its colors are then the ones clipped to sRGB.
    /// The colors of an RGB image are converted to sRGB half floats without clipping (in any gamut), the colors of a CMYK
    /// image, whose profile has lookup tables, to Display P3 with 16 bits per component.
    /// </summary>
    private static ImagingRenderingImage? DecodeWideGamutImage(ReadOnlyMemory<byte> data, int width, int height, bool isCmyk, IccColorTransform? transform, ExifOrientation orientation)
    {
        Image? image = null;
        try
        {
            var decoded = Image.Load<Rgba64>(data.Span, isCmyk ? DisplayP3CmykDecodeOptions : DecodeOptions);
            image = decoded;
            if (decoded.Width != width || decoded.Height != height)
                return null;

            var colorSpace = RenderingColorSpace.DisplayP3;
            if (transform is not null)
            {
                var pixels = new Rgba64[width * height];
                decoded.Frames[0].CopyPixelDataTo(pixels, 0);
                var samples = new float[pixels.Length * 3];
                for (var i = 0; i < pixels.Length; i++)
                {
                    samples[i * 3] = pixels[i].R / 65535f;
                    samples[(i * 3) + 1] = pixels[i].G / 65535f;
                    samples[(i * 3) + 2] = pixels[i].B / 65535f;
                }

                transform.Convert(samples, samples);

                var halves = new RgbaHalf[pixels.Length];
                for (var i = 0; i < pixels.Length; i++)
                {
                    halves[i] = new RgbaHalf((Half)samples[i * 3], (Half)samples[(i * 3) + 1], (Half)samples[(i * 3) + 2], (Half)(pixels[i].A / 65535f));
                }

                decoded.Dispose();
                image = Image.ImportPixelBytes<RgbaHalf>(unsafe(MemoryMarshal.AsBytes(halves.AsSpan())), width, height, width * 8, Configuration);
                colorSpace = RenderingColorSpace.Srgb;
            }

            image.Metadata.Orientation = (Meziantou.Framework.Imaging.Metadata.ExifOrientation)orientation;
            image.AutoOrient();
            var result = new ImagingRenderingImage(image, colorSpace);
            image = null;
            return result;
        }
        catch (Exception ex) when (ex is ImageException or OutOfMemoryException)
        {
            return null;
        }
        finally
        {
            image?.Dispose();
        }
    }

    /// <summary>
    /// Decodes a still image without color profile whose samples have more than 8 bits, with its colors converted from its
    /// CICP color description to sRGB before the samples are reduced to 8 bits (the dark colors of PQ or HLG samples would
    /// lose their precision otherwise), or returns null when no row can be decoded, the image needs too much memory, or its
    /// description cannot be converted: it is then decoded with samples of 8 bits. The rows of an incomplete image that
    /// are not decoded are transparent.
    /// </summary>
    private byte[]? DecodeWideCicpImage(CicpColorDescription cicp)
    {
        try
        {
            using var image = new Image<Rgba64>(_width, _height, Configuration);
            try
            {
                using var reader = OpenReader<Rgba64>();
                if (!reader.ReadFrameInto(image))
                    return null;
            }
            catch (InvalidImageContentException)
            {
                // An incomplete image whose rows the reader wrote as it decoded them. An image that the codec reads once it is
                // repaired, or of which no row is decoded, is decoded with samples of 8 bits (which repairs it).
                if (!_repaired && Repair(_format, _data.Span) is not null)
                    return null;

                var samples = new byte[checked(_width * _height * 8)];
                image.Frames[0].CopyPixelBytesTo(samples);
                if (!samples.AsSpan().ContainsAnyExcept((byte)0))
                    return null;
            }

            ConvertCicpColors(image, cicp);
            var pixels = new byte[checked(_width * _height * 4)];
            image.Frames[0].ProcessPixelRows(pixels, static (accessor, pixels) =>
            {
                for (var y = 0; y < accessor.Height; y++)
                {
                    var row = accessor.GetRowSpan(y);
                    var destination = pixels.AsSpan(y * accessor.Width * 4, accessor.Width * 4);
                    for (var x = 0; x < row.Length; x++)
                    {
                        destination[x * 4] = ToByte(row[x].R);
                        destination[(x * 4) + 1] = ToByte(row[x].G);
                        destination[(x * 4) + 2] = ToByte(row[x].B);
                        destination[(x * 4) + 3] = ToByte(row[x].A);
                    }
                }
            });

            return pixels;
        }
        catch (Exception ex) when (ex is ImageException or OutOfMemoryException)
        {
            return null;
        }
    }

    /// <summary>The nearest sample of 8 bits of a sample of 16 bits.</summary>
    private static byte ToByte(ushort sample) => (byte)(((sample * 255u) + 32767u) / 65535u);

    /// <summary>
    /// Returns whether a CICP color description is the one of Display P3: the primaries of SMPTE EG 432-1 (P3 with the D65
    /// white point) and the transfer function of sRGB.
    /// </summary>
    private static bool IsDisplayP3([NotNullWhen(true)] CicpColorDescription? cicp) => cicp is { ColorPrimaries: 12, TransferCharacteristics: 13 };

    /// <summary>
    /// Returns whether a CICP color description is the one of sRGB: the primaries of BT.709 and the transfer function of
    /// sRGB, or unspecified values (whose colors are sRGB, as the ones of an image without description).
    /// </summary>
    private static bool IsSrgb(CicpColorDescription cicp)
        => cicp.ColorPrimaries is 1 or 2 && cicp.TransferCharacteristics is 13 or 2;

    /// <summary>
    /// Converts the colors of an image decoded without its metadata from a CICP color description to sRGB: the high dynamic
    /// range samples are tone mapped from the peak given by the light levels of the image.
    /// </summary>
    private void ConvertCicpColors(Image image, CicpColorDescription cicp)
    {
        image.Metadata.Cicp = cicp;
        image.Metadata.ContentLightLevel = _contentLightLevel;
        image.Metadata.MasteringDisplay = _masteringDisplay;
        image.ConvertColorProfile(IccProfile.Srgb, CicpConversion);
    }

    /// <summary>
    /// Converts the colors of pixels of 8 bits from a CICP color description to sRGB. A description the codecs cannot
    /// convert (reserved code points) leaves the colors as they are encoded.
    /// </summary>
    private void ConvertCicpColors(byte[] pixels, CicpColorDescription cicp)
    {
        try
        {
            using var image = new Image<Rgba32>(_width, _height, Configuration);
            image.Frames[0].ProcessPixelBytes(pixels, static (accessor, pixels) =>
            {
                for (var y = 0; y < accessor.Height; y++)
                {
                    var row = accessor.GetRowSpan(y);
                    pixels.AsSpan(y * row.Length, row.Length).CopyTo(row);
                }
            });

            ConvertCicpColors(image, cicp);
            image.Frames[0].CopyPixelBytesTo(pixels, _width * 4);
        }
        catch (ImageException)
        {
            // Reserved primaries or transfer characteristics: the colors stay as they are encoded
        }
    }

    /// <summary>
    /// Decodes a frame with the reader: the frames before it that the reader did not read yet are decoded too (each frame of
    /// an animation is composited over the previous ones), from the first one when the reader is after the frame.
    /// </summary>
    private byte[]? DecodeSequentialFrame(int index)
    {
        // The frame is decoded in the array that is returned: a large image is not copied. It is transparent before it is decoded: the
        // rows of an incomplete image that are not decoded stay transparent
        var pixels = new byte[checked(_width * _height * 4)];
        while (true)
        {
            using var frame = WrapPixels(pixels);
            try
            {
                return ReadFrame(index, frame) ? pixels : null;
            }
            catch (InvalidImageContentException)
            {
                // What the browsers ignore and the codec rejects is repaired the first time the codec rejects the image
                CloseReader();
                if (!_repaired)
                {
                    _repaired = true;
                    if (Repair(_format, _data.Span) is { } repaired)
                    {
                        _data = repaired;
                        pixels.AsSpan().Clear();
                        continue;
                    }
                }

                // The frames of an animation that follow a frame that cannot be decoded cannot be decoded
                if (index != 0)
                    return null;

                if (_format == ImageFormat.JpegXl)
                    return DecodeIncompleteJpegXl(pixels);

                // The codec writes a GIF frame once it is complete
                if (_format == ImageFormat.Gif)
                    return null;

                // An incomplete (or corrupted) image is decoded up to its last decoded row: the reader writes the rows in the
                // frame as it decodes them
                IsLastFrameIncomplete = true;
                return HasDecodedPixels(pixels) ? pixels : null;
            }
        }
    }

    /// <summary>
    /// Decodes what was received of an incomplete JPEG XL image: the last of the renderings the codec gives before the end of
    /// the data, or returns null when it gives none.
    /// </summary>
    /// <param name="pixels">The array the image is decoded in.</param>
    private byte[]? DecodeIncompleteJpegXl(byte[] pixels)
    {
        pixels.AsSpan().Clear();
        using var frame = WrapPixels(pixels);
        using var reader = OpenReader();
        var isRendered = false;
        try
        {
            while (reader.ReadFrameRefinementInto(frame) is { IsFinal: false })
            {
                isRendered = true;
            }
        }
        catch (InvalidImageContentException)
        {
            // The end of the data, as the first time
        }

        IsLastFrameIncomplete = isRendered;
        return isRendered ? pixels : null;
    }

    /// <summary>Reads the frames up to a frame into an image (which then has the pixels of the frame), or returns false when the image has fewer frames.</summary>
    private bool ReadFrame(int index, Image<Rgba32> frame)
    {
        if (_reader is null || _nextFrame > index)
        {
            CloseReader();
            _reader = OpenReader();
        }

        var reader = _reader;
        while (_nextFrame <= index)
        {
            if (!reader.ReadFrameInto(frame))
            {
                // The image has fewer frames than its structure says
                CloseReader();
                return false;
            }

            _nextFrame++;
        }

        // The reader of a still image, or of an animation whose last frame is decoded, is not needed anymore (the next frame
        // requested is an earlier one)
        if (_nextFrame >= _frameCount)
        {
            CloseReader();
        }

        return true;
    }

    /// <summary>
    /// Returns an image without the errors the browsers ignore and the codec rejects, or null when it has none: the ancillary
    /// chunks of a PNG image whose checksum is wrong, and the missing end of image marker of a JPEG image (which libjpeg adds:
    /// the codec decodes the last rows of an image only when it reads the marker that follows them).
    /// </summary>
    private static byte[]? Repair(ImageFormat format, ReadOnlySpan<byte> data)
    {
        return format switch
        {
            ImageFormat.Png => RepairPngAncillaryChunks(data),
            ImageFormat.Jpeg when !data.EndsWith<byte>([0xFF, 0xD9]) => [.. data, 0xFF, 0xD9],
            _ => null,
        };
    }

    /// <summary>
    /// Returns whether the reader wrote pixels of the first frame of the image before it failed, given the pixels of a frame
    /// that was transparent before it was decoded.
    /// </summary>
    private bool HasDecodedPixels(byte[] pixels)
    {
        if (pixels.AsSpan().ContainsAnyExcept((byte)0))
            return true;

        // Either no row was decoded, or the decoded rows are transparent black: the image is decoded again in a frame of
        // another color to tell (in the same array: its pixels are transparent black again in the end)
        pixels.AsSpan().Fill(255);
        using (var frame = WrapPixels(pixels))
        {
            try
            {
                using var reader = OpenReader();
                if (reader.ReadFrameInto(frame))
                    return false;
            }
            catch (InvalidImageContentException)
            {
                // The same error as the first time
            }
        }

        var isDecoded = pixels.AsSpan().ContainsAnyExcept((byte)255);
        pixels.AsSpan().Clear();
        return isDecoded;
    }

    /// <summary>Returns an image whose pixels are the ones of an array (RGBA, not premultiplied), which is not copied.</summary>
    private Image<Rgba32> WrapPixels(byte[] pixels) => Image.WrapMemory<Rgba32>(pixels, _width, _height, configuration: Configuration);

    private ImageReader<Rgba32> OpenReader() => OpenReader<Rgba32>();

    private ImageReader<TPixel> OpenReader<TPixel>()
        where TPixel : unmanaged
    {
        // The data is the one of an array (see Create); the reader disposes of the stream
        _ = unsafe(MemoryMarshal.TryGetArray(_data, out var segment));
        var stream = new MemoryStream(segment.Array ?? [], segment.Offset, segment.Count, writable: false);
        return Image.OpenReader<TPixel>(stream, ReaderOptions);
    }

    private void CloseReader()
    {
        var reader = _reader;
        _reader = null;
        _nextFrame = 0;
        reader?.Dispose();
    }

    /// <summary>Returns the pixels of the frame of a still image, in the format of <see cref="ImagingRenderingImage"/> (RGBA, not premultiplied).</summary>
    private static byte[] CopyPixels(Image<Rgba32> image)
    {
        var pixels = new byte[checked(image.Width * image.Height * 4)];
        image.Frames[0].CopyPixelBytesTo(pixels, image.Width * 4);
        return pixels;
    }

    /// <summary>
    /// Returns the color profile of an image without embedded profile whose colors are described otherwise than by a CICP
    /// color description: the linear samples of a JPEG XL image, and the <c>gAMA</c> and <c>cHRM</c> chunks of a PNG image.
    /// Returns null when its colors are sRGB.
    /// </summary>
    private static IccProfile? GetImpliedColorProfile(ImageInfo info, ReadOnlySpan<byte> data, bool isGrayscale)
    {
        if (info.Metadata.Cicp is not null)
            return null;

        return info.Format switch
        {
            ImageFormat.JpegXl when info.Metadata.TransferFunction == ColorTransferFunction.Linear => isGrayscale ? BuiltInIccProfiles.LinearGray : BuiltInIccProfiles.LinearSrgb,
            ImageFormat.Png => GetPngChunksColorProfile(data, isGrayscale),
            _ => null,
        };
    }

    /// <summary>
    /// Returns the color profile that the <c>gAMA</c> and <c>cHRM</c> chunks of a PNG image describe, or null when its colors
    /// are sRGB. As in the browsers (Chromium), the <c>sRGB</c> chunk takes precedence over them, the chromaticities are
    /// ignored without a gamma, and a gamma without chromaticities is ignored when it is close to the one of sRGB. The chunks
    /// are before the palette and the image data, and the first one of each type is used.
    /// </summary>
    private static IccProfile? GetPngChunksColorProfile(ReadOnlySpan<byte> data, bool isGrayscale)
    {
        const double ChunkScale = 100_000;
        const double SrgbGamma = 1 / 2.2;
        const double GammaTolerance = 0.05;
        const int ChromaticityCount = 8;

        double? gamma = null;
        Span<double> chromaticities = stackalloc double[ChromaticityCount];
        var hasChromaticities = false;
        var offset = ImageMetadata.PngSignature.Length;
        while (data.Length - offset >= 12)
        {
            var length = BinaryPrimitives.ReadUInt32BigEndian(data[offset..]);
            if (length > (uint)(data.Length - offset - 12))
                break;

            var type = data.Slice(offset + 4, 4);
            var content = data.Slice(offset + 8, (int)length);
            if (type.SequenceEqual("PLTE"u8) || type.SequenceEqual("IDAT"u8))
                break;

            if (type.SequenceEqual("sRGB"u8))
                return null;

            if (type.SequenceEqual("gAMA"u8) && content.Length == 4)
            {
                gamma ??= BinaryPrimitives.ReadUInt32BigEndian(content) / ChunkScale;
            }
            else if (type.SequenceEqual("cHRM"u8) && content.Length == ChromaticityCount * 4 && !hasChromaticities)
            {
                hasChromaticities = true;
                for (var i = 0; i < ChromaticityCount; i++)
                {
                    chromaticities[i] = BinaryPrimitives.ReadUInt32BigEndian(content[(i * 4)..]) / ChunkScale;
                }
            }

            offset += 12 + (int)length;
        }

        if (gamma is not > 0)
            return null;

        const string Description = "PNG gAMA and cHRM";
        var exponent = 1 / gamma.Value;
        if (hasChromaticities && BuiltInIccProfiles.TryCreate(isGrayscale, chromaticities[2..], chromaticities[0], chromaticities[1], BuiltInIccCurve.Power, exponent, renderingIntent: 0, Description) is { } profile)
            return profile;

        if (Math.Abs((gamma.Value / SrgbGamma) - 1) < GammaTolerance)
            return null;

        return BuiltInIccProfiles.TryCreate(isGrayscale, [0.64, 0.33, 0.30, 0.60, 0.15, 0.06], 0.3127, 0.3290, BuiltInIccCurve.Power, exponent, renderingIntent: 0, Description);
    }

    /// <summary>
    /// Returns the conversion of the colors of the image from its color profile to sRGB, or null when its colors are
    /// sRGB: the pixels without profile are sRGB and, as in the browsers, a profile that is invalid, or that is not the one of
    /// the color model of the image (an RGB profile for a grayscale image, a CMYK profile), is ignored.
    /// </summary>
    private IccColorTransform? GetColorTransform()
    {
        if (_colorProfile is { } profile)
        {
            _colorProfile = null;
            if (profile.ColorSpace == (_isGrayscale ? IccProfileColorSpace.Gray : IccProfileColorSpace.Rgb))
            {
                try
                {
                    // Most of the images that have a profile have the one of sRGB: their pixels are not converted
                    var transform = IccColorTransform.Create(profile, IccProfile.Srgb);
                    _colorTransform = ChangesColors(transform) ? transform : null;
                    if (_colorTransform is not null && !_isGrayscale)
                    {
                        _extendedTransform = GetExtendedTransform(profile);
                    }
                }
                catch (ImageException)
                {
                    _colorTransform = null;
                }
            }
        }

        return _colorTransform;
    }

    /// <summary>
    /// Returns the conversion of an RGB profile to sRGB without clipping when the profile has colors outside of the gamut of
    /// sRGB (its primaries and secondaries, converted to sRGB, have a component outside of [0, 1] by more than half a level
    /// of 8 bits), or null. The profiles whose conversion goes through a lookup table, which cannot be converted without
    /// clipping, are clipped to sRGB.
    /// </summary>
    private static IccColorTransform? GetExtendedTransform(IccProfile profile)
    {
        const float Tolerance = 0.5f / 255;
        try
        {
            var transform = IccColorTransform.Create(profile, IccProfile.Srgb, UnboundedConversion);
            Span<float> colors = [1, 0, 0, 0, 1, 0, 0, 0, 1, 1, 1, 0, 0, 1, 1, 1, 0, 1];
            transform.Convert(colors, colors);
            foreach (var value in colors)
            {
                if (value is < -Tolerance or > 1 + Tolerance)
                    return transform;
            }

            return null;
        }
        catch (ImageException)
        {
            return null;
        }
    }

    /// <summary>
    /// Returns whether a conversion to sRGB changes colors (by more than the rounding of a sample of 8 bits): the conversion
    /// of the profile of sRGB does not. The conversion is probed with the grays and, for an RGB profile, with the values of
    /// each primary and a lattice of colors.
    /// </summary>
    private static bool ChangesColors(IccColorTransform transform)
    {
        const int LatticeSize = 6;
        const int RgbProbeCount = (4 * 256) + (LatticeSize * LatticeSize * LatticeSize);
        Span<byte> source = stackalloc byte[RgbProbeCount * 3];
        Span<byte> converted = stackalloc byte[RgbProbeCount * 3];
        source.Clear();
        if (transform.SourceChannelCount == 1)
        {
            source = source[..256];
            for (var value = 0; value < 256; value++)
            {
                source[value] = (byte)value;
            }
        }
        else
        {
            var probes = source;
            for (var value = 0; value < 256; value++)
            {
                // A gray, a red, a green and a blue
                probes[..3].Fill((byte)value);
                probes[3] = (byte)value;
                probes[7] = (byte)value;
                probes[11] = (byte)value;
                probes = probes[12..];
            }

            const int LatticeStep = 255 / (LatticeSize - 1);
            for (var i = 0; i < LatticeSize * LatticeSize * LatticeSize; i++)
            {
                probes[0] = (byte)(i % LatticeSize * LatticeStep);
                probes[1] = (byte)(i / LatticeSize % LatticeSize * LatticeStep);
                probes[2] = (byte)(i / (LatticeSize * LatticeSize) * LatticeStep);
                probes = probes[3..];
            }
        }

        var count = source.Length / transform.SourceChannelCount;
        converted = converted[..(count * 3)];
        transform.Convert(source, converted);
        for (var i = 0; i < converted.Length; i++)
        {
            // The gray of a grayscale profile is the 3 components of its color
            var expected = transform.SourceChannelCount == 1 ? source[i / 3] : source[i];
            if (Math.Abs(converted[i] - expected) > 1)
                return true;
        }

        return false;
    }

    /// <summary>Converts the colors of pixels (RGBA, 8 bits) to sRGB.</summary>
    private static void ConvertColors(byte[] pixels, IccColorTransform transform)
    {
        // The samples of the transform have no alpha: the colors are converted by blocks (the gray of a grayscale image is
        // its red component)
        var sourceChannels = transform.SourceChannelCount;
        Span<byte> source = stackalloc byte[ColorBlockSize * 3];
        Span<byte> converted = stackalloc byte[ColorBlockSize * 3];
        for (var offset = 0; offset < pixels.Length; offset += ColorBlockSize * 4)
        {
            var block = pixels.AsSpan(offset, Math.Min(ColorBlockSize * 4, pixels.Length - offset));
            var count = block.Length / 4;
            for (var i = 0; i < count; i++)
            {
                block.Slice(i * 4, sourceChannels).CopyTo(source[(i * sourceChannels)..]);
            }

            transform.Convert(source[..(count * sourceChannels)], converted[..(count * 3)]);
            for (var i = 0; i < count; i++)
            {
                converted.Slice(i * 3, 3).CopyTo(block[(i * 4)..]);
            }
        }
    }

    /// <summary>
    /// Returns the image of the pixels drawn in an EXIF orientation (https://drafts.csswg.org/css-images-3/#valdef-image-orientation-from-image):
    /// the orientation maps the pixel (x, y) of the encoded image of size w x h to a pixel of the oriented image.
    /// </summary>
    private static ImagingRenderingImage ApplyOrientation(byte[] pixels, int width, int height, ExifOrientation orientation)
    {
        // The index of the oriented pixel is start + x * stepX + y * stepY
        var count = width * height;
        int start;
        int stepX;
        int stepY;
        switch (orientation)
        {
            case ExifOrientation.TopRight: // (w - 1 - x, y)
                (start, stepX, stepY) = (width - 1, -1, width);
                break;

            case ExifOrientation.BottomRight: // (w - 1 - x, h - 1 - y)
                (start, stepX, stepY) = (count - 1, -1, -width);
                break;

            case ExifOrientation.BottomLeft: // (x, h - 1 - y)
                (start, stepX, stepY) = (count - width, 1, -width);
                break;

            case ExifOrientation.LeftTop: // (y, x)
                (start, stepX, stepY) = (0, height, 1);
                break;

            case ExifOrientation.RightTop: // (h - 1 - y, x)
                (start, stepX, stepY) = (height - 1, height, -1);
                break;

            case ExifOrientation.RightBottom: // (h - 1 - y, w - 1 - x)
                (start, stepX, stepY) = (count - 1, -height, -1);
                break;

            case ExifOrientation.LeftBottom: // (y, w - 1 - x)
                (start, stepX, stepY) = (count - height, -height, 1);
                break;

            default:
                return new ImagingRenderingImage(width, height, pixels);
        }

        var oriented = new byte[count * 4];
        var source = unsafe(MemoryMarshal.Cast<byte, uint>(pixels.AsSpan(0, count * 4)));
        var destination = unsafe(MemoryMarshal.Cast<byte, uint>(oriented.AsSpan()));
        for (var y = 0; y < height; y++)
        {
            var row = source.Slice(y * width, width);
            var index = start + (y * stepY);
            for (var x = 0; x < row.Length; x++)
            {
                destination[index] = row[x];
                index += stepX;
            }
        }

        return orientation.SwapsAxes() ? new ImagingRenderingImage(height, width, oriented) : new ImagingRenderingImage(width, height, oriented);
    }

    /// <summary>The durations of the first frames of an AVIF or JPEG XL animation in milliseconds, read from its structure: no frame is decoded.</summary>
    private static double[] ReadFrameDurations(ReadOnlySpan<byte> bytes, ImageFormat format)
    {
        const int MaxFrameCount = 10_000;
        return [.. ImageIO.ReadFrameDurations(bytes, format, StructureConfiguration).Take(MaxFrameCount).Select(duration => duration.TotalMilliseconds)];
    }

    /// <summary>
    /// Returns the durations in milliseconds of the frames of a GIF image whose data is complete
    /// (https://www.w3.org/Graphics/GIF/spec-gif89a.txt): the header of a GIF image does not have its number of frames, so its
    /// blocks are walked (the image data is skipped, not decoded). The delay of a frame is the one of the graphic control
    /// extension that precedes it (none: 0). The frames of an incomplete image that are cut are not counted: the codec cannot
    /// decode a part of a frame.
    /// </summary>
    private static double[] ReadGifFrameDurations(ReadOnlySpan<byte> bytes)
    {
        var durations = new List<double>();
        if (bytes.Length < 13)
            return [];

        // The header, the logical screen descriptor and the global color table
        var offset = 13;
        if ((bytes[10] & 0x80) != 0)
        {
            offset += 3 << ((bytes[10] & 0x07) + 1);
        }

        var delay = 0;
        while (offset < bytes.Length)
        {
            var block = bytes[offset];
            if (block == 0x21 && bytes.Length - offset >= 2)
            {
                // An extension: the delay of the graphic control extension is in hundredths of a second
                var data = bytes[(offset + 2)..];
                if (bytes[offset + 1] == 0xF9 && data.Length >= 5 && data[0] == 4)
                {
                    delay = BinaryPrimitives.ReadUInt16LittleEndian(data[2..]);
                }

                if (!TrySkipSubBlocks(bytes, offset + 2, out offset))
                    break;
            }
            else if (block == 0x2C && bytes.Length - offset >= 10)
            {
                // An image descriptor, its local color table, the code size and the data
                var packed = bytes[offset + 9];
                offset += 10;
                if ((packed & 0x80) != 0)
                {
                    offset += 3 << ((packed & 0x07) + 1);
                }

                if (offset >= bytes.Length || !TrySkipSubBlocks(bytes, offset + 1, out offset))
                    break;

                durations.Add(delay * 10.0);
                delay = 0;
            }
            else
            {
                // The trailer (0x3B), or corrupted data
                break;
            }
        }

        return [.. durations];

        // Skips data sub-blocks up to their terminator (an empty sub-block), or returns false when the data ends before it
        static bool TrySkipSubBlocks(ReadOnlySpan<byte> bytes, int offset, out int end)
        {
            end = offset;
            while (end < bytes.Length)
            {
                var size = bytes[end];
                if (size >= bytes.Length - end)
                    return false;

                end += size + 1;
                if (size == 0)
                    return true;
            }

            return false;
        }
    }

    /// <summary>
    /// Returns the durations in milliseconds of the frames of an animated WebP image
    /// (https://developers.google.com/speed/webp/docs/riff_container#animation): the durations of its <c>ANMF</c> chunks (the
    /// chunks are walked, the frames are not decoded), or none for a still image. The frame of an incomplete image that is cut
    /// is not counted.
    /// </summary>
    private static double[] ReadWebPFrameDurations(ReadOnlySpan<byte> bytes)
    {
        // The RIFF header (12 bytes), then the chunks: a type, a size (little-endian), a payload padded to an even size. An
        // animated image starts with a VP8X chunk whose animation flag is set.
        if (bytes.Length < 30 || !bytes.Slice(12, 4).SequenceEqual("VP8X"u8) || (bytes[20] & 0x02) == 0)
            return [];

        var durations = new List<double>();
        var offset = 12;
        while (bytes.Length - offset >= 8)
        {
            var length = BinaryPrimitives.ReadUInt32LittleEndian(bytes[(offset + 4)..]);
            if (length > (uint)(bytes.Length - offset - 8))
                break;

            // The duration of a frame is the 24-bit integer that follows its position and its size
            if (bytes.Slice(offset, 4).SequenceEqual("ANMF"u8) && length >= 16)
            {
                var frame = bytes.Slice(offset + 8, 16);
                durations.Add(frame[12] | (frame[13] << 8) | (frame[14] << 16));
            }

            var next = (long)offset + 8 + length + (length & 1);
            if (next >= bytes.Length)
                break;

            offset = (int)next;
        }

        return [.. durations];
    }

    /// <summary>
    /// Returns the PNG image the codec decodes for a PNG image, and its animation when it is an animated PNG image
    /// (https://w3c.github.io/png/#apng-frame-based-animation): the image itself, or a copy without what the browsers accept
    /// and the codec rejects or decodes differently. Only the headers of the chunks are read.
    /// </summary>
    /// <remarks>
    /// <list type="bullet">
    /// <item>The chunks whose type is not made of 4 ASCII letters are removed: the browsers ignore them (https://w3c.github.io/png/#13Error-checking).</item>
    /// <item>
    /// The animation chunks of an invalid animation are removed: as in the browsers, the image is displayed as its default image
    /// (<see cref="ApngImage.TryParse"/> tells whether the animation is valid).
    /// </item>
    /// <item>An animation control chunk that follows the first frame control chunk is moved before it: the browsers accept this order.</item>
    /// <item>
    /// The bits of the transparent color (<c>tRNS</c>) of a grayscale or RGB image above the bit depth of the image are cleared:
    /// the decoders ignore them (https://w3c.github.io/png/#11tRNS).
    /// </item>
    /// </list>
    /// </remarks>
    private static ReadOnlyMemory<byte> NormalizePng(ReadOnlyMemory<byte> image, out ApngImage? animation)
    {
        animation = null;
        var data = image.Span;

        // The bytes of the image that are replaced (removed, when the replacement is empty)
        List<(int Offset, int Length, byte[] Replacement)>? edits = null;
        List<(int Offset, int Length)>? animationChunks = null;
        var animationControl = -1;
        var firstFrameControl = -1;
        var bitDepth = 0;
        var colorType = 0;
        var seenImageData = false;
        var offset = ImageMetadata.PngSignature.Length;
        while (data.Length - offset >= 12)
        {
            var length = BinaryPrimitives.ReadUInt32BigEndian(data[offset..]);
            if (length > (uint)(data.Length - offset - 12))
                break;

            var chunkLength = 12 + (int)length;
            var type = data.Slice(offset + 4, 4);
            var content = data.Slice(offset + 8, (int)length);
            if (!char.IsAsciiLetter((char)type[0]) || !char.IsAsciiLetter((char)type[1]) || !char.IsAsciiLetter((char)type[2]) || !char.IsAsciiLetter((char)type[3]))
            {
                (edits ??= []).Add((offset, chunkLength, []));
            }
            else if (type.SequenceEqual("IHDR"u8) && content.Length == 13)
            {
                bitDepth = content[8];
                colorType = content[9];
            }
            else if (type.SequenceEqual("IDAT"u8))
            {
                seenImageData = true;
            }
            else if (type.SequenceEqual("tRNS"u8) && !seenImageData && MaskPngTransparentColor(content, bitDepth, colorType) is { } transparentColor)
            {
                (edits ??= []).Add((offset, chunkLength, CreatePngChunk(type, transparentColor)));
            }
            else if (type.SequenceEqual("acTL"u8))
            {
                (animationChunks ??= []).Add((offset, chunkLength));
                animationControl = animationControl < 0 ? offset : animationControl;
            }
            else if (type.SequenceEqual("fcTL"u8))
            {
                (animationChunks ??= []).Add((offset, chunkLength));
                firstFrameControl = firstFrameControl < 0 ? offset : firstFrameControl;
            }
            else if (type.SequenceEqual("fdAT"u8))
            {
                (animationChunks ??= []).Add((offset, chunkLength));
            }

            offset += chunkLength;
            if (type.SequenceEqual("IEND"u8))
                break;
        }

        if (animationChunks is not null)
        {
            animation = ApngImage.TryParse(image);
            if (animation is null)
            {
                foreach (var (chunkOffset, chunkLength) in animationChunks)
                {
                    (edits ??= []).Add((chunkOffset, chunkLength, []));
                }
            }
            else if (firstFrameControl >= 0 && firstFrameControl < animationControl)
            {
                // The animation control chunk of a valid animation has 8 bytes of data
                const int AnimationControlLength = 12 + 8;
                edits ??= [];
                edits.Add((firstFrameControl, 0, data.Slice(animationControl, AnimationControlLength).ToArray()));
                edits.Add((animationControl, AnimationControlLength, []));
            }
        }

        return edits is null ? image : ReplaceBytes(data, edits);
    }

    /// <summary>Returns data with some of its bytes replaced (removed, when their replacement is empty).</summary>
    private static byte[] ReplaceBytes(ReadOnlySpan<byte> data, List<(int Offset, int Length, byte[] Replacement)> edits)
    {
        edits.Sort(static (a, b) => a.Offset != b.Offset ? a.Offset.CompareTo(b.Offset) : a.Length.CompareTo(b.Length));
        var result = new List<byte>(data.Length);
        var start = 0;
        foreach (var (offset, length, replacement) in edits)
        {
            result.AddRange(data[start..offset]);
            result.AddRange(replacement);
            start = offset + length;
        }

        result.AddRange(data[start..]);
        return result.ToArray();
    }

    /// <summary>
    /// Returns the data of the <c>tRNS</c> chunk of a grayscale or RGB image of less than 16 bits per sample without the bits
    /// of its samples (of 16 bits each) that are above the bit depth of the image, or null when it has none.
    /// </summary>
    private static byte[]? MaskPngTransparentColor(ReadOnlySpan<byte> content, int bitDepth, int colorType)
    {
        const int Grayscale = 0;
        const int Rgb = 2;
        if (bitDepth is < 1 or >= 16 || colorType is not (Grayscale or Rgb) || content.Length != (colorType == Grayscale ? 2 : 6))
            return null;

        var mask = (ushort)((1 << bitDepth) - 1);
        byte[]? result = null;
        for (var i = 0; i < content.Length; i += 2)
        {
            var sample = BinaryPrimitives.ReadUInt16BigEndian(content[i..]);
            if ((sample & ~mask) != 0)
            {
                result ??= content.ToArray();
                BinaryPrimitives.WriteUInt16BigEndian(result.AsSpan(i), (ushort)(sample & mask));
            }
        }

        return result;
    }

    /// <summary>Creates a chunk of a PNG image (https://w3c.github.io/png/#5Chunk-layout): its length, its type, its data and its checksum.</summary>
    private static byte[] CreatePngChunk(ReadOnlySpan<byte> type, ReadOnlySpan<byte> content)
    {
        var chunk = new byte[12 + content.Length];
        BinaryPrimitives.WriteUInt32BigEndian(chunk, (uint)content.Length);
        type.CopyTo(chunk.AsSpan(4));
        content.CopyTo(chunk.AsSpan(8));
        BinaryPrimitives.WriteUInt32BigEndian(chunk.AsSpan(8 + content.Length), Crc32.HashToUInt32(chunk.AsSpan(4, 4 + content.Length)));
        return chunk;
    }

    /// <summary>
    /// Returns a PNG image without the ancillary chunks whose checksum is wrong, or null when it has none: as libpng in the
    /// browsers, such a chunk is ignored, except the embedded ICC profile (<c>iCCP</c>), which is used (its checksum is
    /// corrected). The codec rejects an image that has such a chunk. A critical chunk whose checksum is wrong is an error for
    /// both: the image is decoded up to it.
    /// </summary>
    private static byte[]? RepairPngAncillaryChunks(ReadOnlySpan<byte> data)
    {
        List<(int Offset, int Length, byte[] Replacement)>? edits = null;
        var offset = ImageMetadata.PngSignature.Length;
        while (data.Length - offset >= 12)
        {
            var length = BinaryPrimitives.ReadUInt32BigEndian(data[offset..]);
            if (length > (uint)(data.Length - offset - 12))
                break;

            // A chunk is ancillary when the first letter of its type is a lowercase letter (https://w3c.github.io/png/#5Chunk-naming-conventions)
            var chunkLength = 12 + (int)length;
            var type = data.Slice(offset + 4, 4);
            var content = data.Slice(offset + 8, (int)length);
            if (char.IsAsciiLetterLower((char)type[0]) && Crc32.HashToUInt32(data.Slice(offset + 4, 4 + content.Length)) != BinaryPrimitives.ReadUInt32BigEndian(data[(offset + 8 + content.Length)..]))
            {
                (edits ??= []).Add((offset, chunkLength, type.SequenceEqual("iCCP"u8) ? CreatePngChunk(type, content) : []));
            }

            offset += chunkLength;
        }

        return edits is null ? null : ReplaceBytes(data, edits);
    }

    /// <inheritdoc/>
    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _disposed = true;
            CloseReader();
            _data = default;
            _colorProfile = null;
            _colorTransform = null;
        }
    }
}
