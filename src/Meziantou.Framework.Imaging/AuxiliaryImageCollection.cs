using System.Collections;
using Meziantou.Framework.Imaging.Internals;
using Meziantou.Framework.Imaging.Metadata;

namespace Meziantou.Framework.Imaging;

/// <summary>
/// The images that a file stores next to its primary image without presenting them: the thumbnails, depth maps, gain maps
/// and mattes of HEIC and AVIF files, the images that follow the primary image of a JPEG Multi-Picture Format file (the
/// gain map of an Ultra HDR photo), the preview image and the lower resolution levels (mipmaps, ripmaps) of an OpenEXR
/// file, and the previews, transparency masks, depth maps and semantic masks of a DNG file. <see cref="Image.Load(string, ImageDecodeOptions?)"/> never reads them.
/// </summary>
/// <remarks>
/// <para>
/// Loading reads the whole input into memory (up to <see cref="ImageResourceLimits.MaxEncodedBytes"/>) and its structure
/// only. The bytes kept, and the buffers that read a stream, count toward <see cref="ImageResourceLimits.MaxLiveAllocationBytes"/>:
/// each image is decoded on demand by <see cref="AuxiliaryImage.Decode(ImageDecodeOptions?)"/>, with its own limits.
/// The collection holds no resource that needs to be disposed, and its images can be decoded from several threads at once.
/// </para>
/// <para>
/// The images are listed in the order of the file. A file of another format, or a file without such images, gives an empty
/// collection. The description of an image is optional data: an image whose description cannot be read (an index of a
/// JPEG file that points outside the file, a HEIF item without size) is not listed, and gain map parameters that cannot
/// be read leave <see cref="AuxiliaryImage.GainMapMetadata"/> <see langword="null"/> (<see cref="DecodeHdr"/> then throws
/// the error).
/// </para>
/// </remarks>
public sealed class AuxiliaryImageCollection : IReadOnlyList<AuxiliaryImage>
{
    /// <summary>The length of the first buffer of a stream whose length is not known.</summary>
    private const int InitialReadLength = 4096;

    private readonly byte[] _data;

    // The scope the retained bytes are charged to: a decode has its own
    private readonly AllocationScope _scope;
    private readonly List<AuxiliaryImage> _images;

    private AuxiliaryImageCollection(byte[] data, AllocationScope scope, ImageFormat format, ImageConfiguration configuration, CancellationToken cancellationToken)
    {
        _data = data;
        _scope = scope;
        Format = format;
        Configuration = configuration;
        ImageDecoderSwitches.ThrowIfDisabled(format);
        _images = format switch
        {
            ImageFormat.Heic when ImageDecoderSwitches.Heic => HeifAuxiliaryScanner.Scan(this, data, HeicBinding.Instance, cancellationToken),
            ImageFormat.Avif when ImageDecoderSwitches.Avif => HeifAuxiliaryScanner.Scan(this, data, AvifBinding.Instance, cancellationToken),
            ImageFormat.Jpeg when ImageDecoderSwitches.Jpeg => JpegAuxiliaryScanner.Scan(this, data),
            ImageFormat.OpenExr when ImageDecoderSwitches.OpenExr => ExrAuxiliaryScanner.Scan(this, data, scope, configuration, cancellationToken),
            ImageFormat.Dng when ImageDecoderSwitches.Dng => DngAuxiliaryScanner.Scan(this, data, configuration, cancellationToken),
            _ => [],
        };
    }

    /// <summary>Gets the format of the file.</summary>
    public ImageFormat Format { get; }

    /// <summary>Gets the configuration the collection was loaded with, which decodes its images unless other options are given.</summary>
    public ImageConfiguration Configuration { get; }

    /// <summary>Gets the number of images.</summary>
    public int Count => _images.Count;

    /// <summary>
    /// Gets the gain map that <see cref="DecodeHdr"/> applies: the first gain map whose parameters are known, or else the
    /// first gain map, or <see langword="null"/> when the file has none.
    /// </summary>
    public AuxiliaryImage? GainMapImage => _images.Find(image => image.Kind is AuxiliaryImageKind.GainMap && image.GainMapMetadata is not null) ?? _images.Find(image => image.Kind is AuxiliaryImageKind.GainMap);

    /// <summary>Gets an image.</summary>
    /// <param name="index">The index of the image.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="index"/> is out of range.</exception>
    public AuxiliaryImage this[int index] => _images[index];

    /// <summary>Lists the images of a file.</summary>
    /// <param name="path">The path of the file.</param>
    /// <param name="configuration">The configuration, or <see langword="null"/> for <see cref="ImageConfiguration.Default"/>.</param>
    /// <returns>The images.</returns>
    /// <exception cref="ArgumentException"><paramref name="path"/> is <see langword="null"/> or empty.</exception>
    /// <exception cref="UnknownImageFormatException">The format of the file is not recognized.</exception>
    /// <exception cref="InvalidImageContentException">The structure of a HEIC or AVIF file, or the header of an OpenEXR file, is malformed.</exception>
    /// <exception cref="ImageResourceLimitException">The file is larger than <see cref="ImageResourceLimits.MaxEncodedBytes"/>.</exception>
    /// <exception cref="IOException">The file cannot be read.</exception>
    public static AuxiliaryImageCollection Load(string path, ImageConfiguration? configuration = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        configuration ??= ImageConfiguration.Default;
        using var stream = ImageIO.OpenFile(path, asynchronous: false);
        var context = CreateContext(configuration);
        return Create(ReadAll(stream, context), context);
    }

    /// <summary>Lists the images of a stream, read from its current position to its end.</summary>
    /// <param name="stream">The stream; it is not closed.</param>
    /// <param name="configuration">The configuration, or <see langword="null"/> for <see cref="ImageConfiguration.Default"/>.</param>
    /// <returns>The images.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="stream"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="stream"/> is not readable.</exception>
    /// <exception cref="UnknownImageFormatException">The format of the data is not recognized.</exception>
    /// <exception cref="InvalidImageContentException">The structure of a HEIC or AVIF file, or the header of an OpenEXR file, is malformed.</exception>
    /// <exception cref="ImageResourceLimitException">The stream has more than <see cref="ImageResourceLimits.MaxEncodedBytes"/> bytes.</exception>
    public static AuxiliaryImageCollection Load(Stream stream, ImageConfiguration? configuration = null)
    {
        ArgumentNullException.ThrowIfNull(stream);
        if (!stream.CanRead)
            throw new ArgumentException("The stream is not readable.", nameof(stream));

        configuration ??= ImageConfiguration.Default;
        var context = CreateContext(configuration);
        return Create(ReadAll(stream, context), context);
    }

    /// <summary>Lists the images of encoded data, which is copied.</summary>
    /// <param name="data">The encoded data.</param>
    /// <param name="configuration">The configuration, or <see langword="null"/> for <see cref="ImageConfiguration.Default"/>.</param>
    /// <returns>The images.</returns>
    /// <exception cref="UnknownImageFormatException">The format of the data is not recognized.</exception>
    /// <exception cref="InvalidImageContentException">The structure of a HEIC or AVIF file, or the header of an OpenEXR file, is malformed.</exception>
    /// <exception cref="ImageResourceLimitException">The data is larger than <see cref="ImageResourceLimits.MaxEncodedBytes"/>.</exception>
    public static AuxiliaryImageCollection Load(ReadOnlySpan<byte> data, ImageConfiguration? configuration = null)
    {
        configuration ??= ImageConfiguration.Default;
        if (data.Length > configuration.Limits.MaxEncodedBytes)
            throw new ImageResourceLimitException(ImageResourceLimitKind.EncodedBytes, configuration.Limits.MaxEncodedBytes, data.Length);

        var context = CreateContext(configuration);
        return Create(CopyInput(data, context.Scope), context);
    }

    /// <summary>
    /// Decodes the primary image and its gain map (<see cref="GainMapImage"/>), and applies the gain map for a display of a
    /// given headroom (<see cref="Metadata.GainMapMetadata.Apply(Image, Image, double, CancellationToken)"/>).
    /// </summary>
    /// <param name="hdrHeadroom">
    /// The headroom of the display, in stops: the log2 of the ratio of its peak light to the white of standard dynamic range.
    /// 0 gives the base image in linear light; the <see cref="Metadata.GainMapMetadata.AlternateHdrHeadroom"/> of the gain
    /// map, or more, gives the full alternate rendition.
    /// </param>
    /// <param name="options">The decoding options of both images, or <see langword="null"/> for the configuration the collection was loaded with.</param>
    /// <param name="cancellationToken">The token checked while the gain map is applied.</param>
    /// <returns>
    /// A new image, owned by the caller, of linear light where 1 is the white of standard dynamic range, in the primaries
    /// of the base image (or of the alternate rendition when the gain map applies in its color space). The primary image
    /// decodes exactly as with <see cref="Image.Load(ReadOnlySpan{byte}, ImageDecodeOptions?)"/>.
    /// </returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="hdrHeadroom"/> is negative or not finite.</exception>
    /// <exception cref="InvalidOperationException">The file has no gain map.</exception>
    /// <exception cref="InvalidImageContentException">An image or the parameters of the gain map are malformed.</exception>
    /// <exception cref="UnsupportedImageFeatureException">
    /// The parameters of the gain map are not known (a gain map of Apple without ISO 21496-1 metadata, a newer version of
    /// the metadata), the gain map applies in the color space of the alternate rendition and the file has neither a CICP
    /// description nor an ICC profile of known primaries for it, or an image uses a feature that is not supported.
    /// </exception>
    /// <exception cref="ImageResourceLimitException">An image exceeds a resource limit.</exception>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> is canceled.</exception>
    public Image<RgbaFloat> DecodeHdr(double hdrHeadroom, ImageDecodeOptions? options = null, CancellationToken cancellationToken = default)
    {
        if (!double.IsFinite(hdrHeadroom) || hdrHeadroom < 0)
            throw new ArgumentOutOfRangeException(nameof(hdrHeadroom), hdrHeadroom, "The headroom must be a finite number of at least 0.");

        var gainMap = GainMapImage ?? throw new InvalidOperationException("The file has no gain map.");
        if (gainMap.GainMapMetadata is not { } metadata)
        {
            if (gainMap.MetadataError is { } error)
                throw new InvalidImageContentException(error.Message, Format, error);

            throw new UnsupportedImageFeatureException("The parameters of the gain map of the file are not known.", Format, "Gain map without known parameters");
        }

        options = GetOptions(options);
        using var baseImage = ImageIO.Load(_data, options, pixelFormat: null, cancellationToken);
        using var map = DecodeEntry(gainMap, options, pixelFormat: null, cancellationToken);
        return GainMapRenderer.Render(baseImage, map, metadata, metadata.GetWeight(hdrHeadroom), metadata.UseBaseColorSpace ? null : GetAlternatePrimaries(gainMap), cancellationToken);
    }

    /// <summary>Returns an enumerator over the images.</summary>
    /// <returns>The enumerator.</returns>
    public IEnumerator<AuxiliaryImage> GetEnumerator() => _images.GetEnumerator();

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

    internal Image DecodeEntry(AuxiliaryImage image, ImageDecodeOptions? options, PixelFormat? pixelFormat, CancellationToken cancellationToken)
    {
        options = GetOptions(options);
        if (image.JpegRange is var (offset, length))
            return ImageIO.Load(_data.AsSpan(offset, length), options, pixelFormat, cancellationToken);

        if (image.OpenExrPreview is { } preview)
            return ExrAuxiliaryScanner.DecodePreview(image, preview, options, pixelFormat);

        // A HEIF item is decoded as the primary item would be, by the decoder of the file
        var context = new ImageCodecContext(options.Configuration, "Image", cancellationToken);
        var codec = ImageInputPump.Detect(ImageCodecRegistry.Current, _data, context);
        var request = ImageDecodeRequest.Create(options, pixelFormat) with { HeifItemId = image.HeifItemId, OpenExrLevel = image.Level is { } level ? (level.X, level.Y) : null, DngDirectoryIndex = image.DngDirectoryIndex };
        using var parser = codec.CreateDecodeParser(request, context);
        return ImageInputPump.Run(_data, parser, context);
    }

    // The color space of the alternate rendition: the CICP description or the ICC profile of the tone map item of a HEIF
    // file, or the ICC profile of the gain map image of a JPEG file
    private byte? GetAlternatePrimaries(AuxiliaryImage gainMap)
    {
        if (gainMap.AlternatePrimaries is { } primaries)
            return primaries;

        byte[] profile;
        if (gainMap.JpegRange is var (imageOffset, imageLength))
        {
            profile = JpegAuxiliaryScanner.ReadIccProfile(_data.AsSpan(imageOffset, imageLength));
        }
        else if (gainMap.AlternateIccProfileRange is var (offset, length))
        {
            profile = _data.AsSpan(offset, length).ToArray();
        }
        else
        {
            return null;
        }

        return MetadataValidation.TryValidateIccProfile(profile, out _) ? GainMapRenderer.TryGetPrimaries(new IccProfile(MetadataBlob.FromOwnedArray(profile))) : null;
    }

    private static ImageCodecContext CreateContext(ImageConfiguration configuration) => new(configuration, "AuxiliaryImages", CancellationToken.None);

    private static AuxiliaryImageCollection Create(byte[] data, ImageCodecContext context)
    {
        var codec = ImageInputPump.Detect(ImageCodecRegistry.Current, data, context);
        return new AuxiliaryImageCollection(data, context.Scope, codec.GetDetectedFormat(data), context.Configuration, CancellationToken.None);
    }

    /// <summary>
    /// Copies the input into an array of its length, charged to the scope before it is allocated. The collection keeps the
    /// array and the charge until it is collected: it is not disposable, so it can keep no rented buffer.
    /// </summary>
    [SuppressMessage("Reliability", "CA2000:Dispose objects before losing scope", Justification = "The collection keeps the charge of its data, with the scope, until it is collected.")]
    private static byte[] CopyInput(ReadOnlySpan<byte> data, AllocationScope scope)
    {
        _ = scope.Charge(data.Length, AllocationKind.DecoderState);
        return data.ToArray();
    }

    [SuppressMessage("Reliability", "CA2000:Dispose objects before losing scope", Justification = "The collection keeps the charge of its data, with the scope, until it is collected.")]
    private static byte[] ReadAll(Stream stream, ImageCodecContext context)
    {
        var scope = context.Scope;
        var limit = context.Limits.MaxEncodedBytes;
        var first = ReadOnlySpan<byte>.Empty;
        using var charge = TryGetRemainingLength(stream) is { } length ? ReserveInput(length, context) : null;
        if (charge is not null)
        {
            // The stream says how long it is: its bytes are read where they are kept
            var data = new byte[charge.Bytes];
            var read = stream.ReadAtLeast(data, data.Length, throwOnEndOfStream: false);
            first = data.AsSpan(0, read);
            if (read == data.Length)
            {
                Span<byte> probe = stackalloc byte[1];
                if (stream.Read(probe) is 0)
                {
                    charge.Dispose();
                    _ = scope.Charge(data.Length, AllocationKind.DecoderState);
                    return data;
                }

                return ReadUnknownLength(stream, first, probe, scope, limit);
            }
        }

        return ReadUnknownLength(stream, first, [], scope, limit);
    }

    /// <summary>Reads a stream whose length is not known into a rented buffer that grows, then copies its bytes into the array that is kept.</summary>
    private static byte[] ReadUnknownLength(Stream stream, ReadOnlySpan<byte> first, ReadOnlySpan<byte> second, AllocationScope scope, long limit)
    {
        var length = first.Length + second.Length;
        if (length > limit)
            throw new ImageResourceLimitException(ImageResourceLimitKind.EncodedBytes, limit, length);

        var buffer = scope.Rent(Math.Max(InitialReadLength, length), AllocationKind.Temporary, clear: false);
        try
        {
            first.CopyTo(buffer.Span);
            second.CopyTo(buffer.Span[first.Length..]);
            while (true)
            {
                if (length == buffer.Length)
                {
                    if (length >= CheckedSizes.MaxBufferLength)
                        throw CheckedSizes.CreateOverflowException(scope.Limits);

                    var larger = scope.Rent((int)Math.Min(2L * length, CheckedSizes.MaxBufferLength), AllocationKind.Temporary, clear: false);
                    buffer.Span.CopyTo(larger.Span);
                    buffer.Dispose();
                    buffer = larger;
                }

                var read = stream.Read(buffer.Span[length..]);
                if (read is 0)
                    return CopyInput(buffer.Span[..length], scope);

                length += read;
                if (length > limit)
                    throw new ImageResourceLimitException(ImageResourceLimitKind.EncodedBytes, limit, length);
            }
        }
        finally
        {
            buffer.Dispose();
        }
    }

    private static AllocationCharge ReserveInput(long length, ImageCodecContext context)
    {
        if (length > context.Limits.MaxEncodedBytes)
            throw new ImageResourceLimitException(ImageResourceLimitKind.EncodedBytes, context.Limits.MaxEncodedBytes, length);

        if (length > CheckedSizes.MaxBufferLength)
            throw CheckedSizes.CreateOverflowException(context.Limits);

        return context.Scope.Charge(length, AllocationKind.DecoderState);
    }

    private static long? TryGetRemainingLength(Stream stream)
    {
        if (!stream.CanSeek)
            return null;

        var length = stream.Length - stream.Position;
        return length > 0 ? length : null;
    }

    private ImageDecodeOptions GetOptions(ImageDecodeOptions? options)
    {
        return options ?? (Configuration == ImageConfiguration.Default
            ? ImageDecodeOptions.Default
            : new ImageDecodeOptions { Configuration = Configuration });
    }
}
