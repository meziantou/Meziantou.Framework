namespace Meziantou.Framework.Imaging.Internals;

/// <summary>
/// The TIFF and BigTIFF codec registration. TIFF is a random-access container: <c>Image.Identify</c> and
/// <c>Image.Load</c> describe and decode its <em>first page</em>, and the whole document is reached through
/// <see cref="ImageCollection"/>, which never materializes a page it was not asked for.
/// </summary>
/// <remarks>
/// A DNG file is a TIFF file whose first image file directory has a <c>DNGVersion</c> tag: the signatures are the same,
/// so this codec reads that directory and hands DNG files to <see cref="DngDecoder"/>, whose results have the format
/// <see cref="ImageFormat.Dng"/>. <see cref="GetDetectedFormat"/> reports DNG when the prefix holds the whole first directory.
/// </remarks>
internal sealed class TiffCodec : ImageCodec
{
    private TiffCodec()
    {
    }

    public static TiffCodec Instance { get; } = new();

    public override ImageFormat Format => ImageFormat.Tiff;

    public override bool RequiresRandomAccess => true;

    /// <summary>Gets a value indicating that the decoder only reads the strips or the tiles that an area meets (<see cref="ImageDecodeRequest.Region"/>).</summary>
    public override bool SupportsRegionDecoding => true;

    /// <summary>
    /// Gets a value indicating that the decoder reads a reduced-resolution image of the first page when the file stores one
    /// (<see cref="TiffResolutionLevels"/>); without one, a target size gives the full resolution and an exact scale is rejected.
    /// </summary>
    public override bool SupportsScaledDecoding => true;

    /// <summary>Determines whether the data starts with a classic TIFF or a BigTIFF header.</summary>
    public static bool MatchesSignature(ReadOnlySpan<byte> prefix) => TiffHeader.MatchesSignature(prefix);

    public override bool IsMatch(ReadOnlySpan<byte> prefix) => MatchesSignature(prefix);

    /// <summary>Gets <see cref="ImageFormat.Dng"/> when the prefix holds a first image file directory with a <c>DNGVersion</c> tag.</summary>
    public override ImageFormat GetDetectedFormat(ReadOnlySpan<byte> prefix) => DetectFormat(prefix);

    /// <summary>Gets the format of data that <see cref="MatchesSignature"/> accepted (<see cref="GetDetectedFormat"/>).</summary>
    public static ImageFormat DetectFormat(ReadOnlySpan<byte> prefix) => DngDocument.IsDngPrefix(prefix) ? ImageFormat.Dng : ImageFormat.Tiff;

    [SuppressMessage("Reliability", "CA2000:Dispose objects before losing scope", Justification = "The first directory is disposed at the end, the others after each page.")]
    public override ImageInfo IdentifyRandomAccess(RandomAccessSource source, ImageIdentifyMode mode, ImageCodecContext context)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(context);
        var header = TiffHeader.Read(source);
        using var ifd0 = TiffDirectory.Read(source, header, header.FirstDirectoryOffset);
        if (DngDocument.IsDng(ifd0))
            return ImageDecoderSwitches.Dng ? DngDecoder.Identify(source, header, ifd0, mode, context) : throw ImageDecoderSwitches.CreateDisabledException(ImageFormat.Dng);

        if (!ImageDecoderSwitches.Tiff)
            throw ImageDecoderSwitches.CreateDisabledException(ImageFormat.Tiff);

        TiffPage? first = null;
        var count = 0;
        foreach (var directory in TiffDirectoryChain.Enumerate(source, header, context.Limits, ifd0))
        {
            // Only the first page is retained
            using var released = count == 0 ? null : directory;
            try
            {
                var page = TiffPage.Resolve(directory, count, context);
                first ??= page;
            }
            catch (UnsupportedImageFeatureException) when (first is not null)
            {
                // Only the first page is described; the collection has an entry for the page all the same
            }

            count++;
            if (mode != ImageIdentifyMode.FullScan)
                break;

            context.Tracker.ChargeScannedFrame();
        }

        var page0 = first ?? throw TiffFormat.Invalid("The TIFF document has no page.");
        return new ImageInfo(
            ImageFormat.Tiff,
            page0.Size,
            page0.DefaultPixelFormat,
            page0.ColorModel,
            page0.BitsPerSample,
            frameCount: 1,
            isAnimated: false,
            hasPosterFrame: false,
            mayHaveTransparency: page0.HasAlpha,
            animation: null,
            page0.Metadata,
            mode,
            collectionEntryCount: mode == ImageIdentifyMode.FullScan ? count : null);
    }

    public override Image DecodeRandomAccess(RandomAccessSource source, ImageDecodeRequest request, ImageCodecContext context)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(context);
        var header = TiffHeader.Read(source);
        using var directory = TiffDirectory.Read(source, header, header.FirstDirectoryOffset);
        if (DngDocument.IsDng(directory))
            return ImageDecoderSwitches.Dng ? DngDecoder.Decode(source, header, directory, request, context) : throw ImageDecoderSwitches.CreateDisabledException(ImageFormat.Dng);

        if (!ImageDecoderSwitches.Tiff)
            throw ImageDecoderSwitches.CreateDisabledException(ImageFormat.Tiff);

        var page = TiffPage.Resolve(directory, index: 0, context);
        return request.IsScaled ? TiffResolutionLevels.Decode(source, page, request, context) : TiffPageDecoder.Decode(source, page, request, context);
    }
}
