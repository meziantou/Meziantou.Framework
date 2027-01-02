namespace Meziantou.Framework.Imaging.Internals;

/// <summary>The ordered set of codecs used for content-based dispatch.</summary>
/// <remarks>
/// The public API always uses <see cref="Current"/>: <see cref="Default"/> (PNG/APNG, GIF, JPEG, WebP, ANI, QOI, BMP, TIFF/BigTIFF, AVIF, JPEG XL, JPEG 2000, OpenEXR, Radiance HDR, DPX, Cineon, ICO, CUR, PNM, TGA), unless a test replaced it
/// for the current asynchronous flow with <see cref="Override"/>. Tests use this to plug test-only decoders into the real
/// public entry points (paths, streams, spans, sync and async) without any public extensibility.
/// </remarks>
internal sealed class ImageCodecRegistry
{
    private static readonly AsyncLocal<ImageCodecRegistry?> CurrentOverride = new();

    public ImageCodecRegistry(IEnumerable<ImageCodec> codecs)
    {
        ArgumentNullException.ThrowIfNull(codecs);
        Codecs = [.. codecs];
        foreach (var codec in Codecs)
        {
            ArgumentNullException.ThrowIfNull(codec, nameof(codecs));
        }
    }

    /// <summary>
    /// Gets the built-in codecs: PNG (including APNG), GIF, JPEG, WebP, ANI, QOI, BMP, TIFF (including BigTIFF), AVIF, HEIC,
    /// JPEG XL, JPEG 2000, OpenEXR, ICO, CUR, PNM and TGA. TGA has no signature and is recognized by the plausibility of its header, so it is always consulted last;
    /// ICO and CUR have a very weak one and are therefore consulted before it (<see cref="IcoFormat.MatchesSignature"/>).
    /// </summary>
    /// <remarks>
    /// Each item reads its switch in its own condition: it is what lets the trimmer remove the codec of a disabled decoder
    /// (<see cref="ImageDecoderSwitches"/>). TIFF and DNG files have the same codec, and so do the AVIF and HEIC files with a
    /// generic brand: their codecs are kept when either format is enabled, and reject the files of the other one themselves.
    /// </remarks>
    public static ImageCodecRegistry Default { get; } = new(
    [
        ImageDecoderSwitches.Png ? PngCodec.Instance : new DisabledImageCodec(ImageFormat.Png, PngCodec.MatchesSignature),
        ImageDecoderSwitches.Gif ? GifCodec.Instance : new DisabledImageCodec(ImageFormat.Gif, GifCodec.MatchesSignature),
        ImageDecoderSwitches.Jpeg ? JpegCodec.Instance : new DisabledImageCodec(ImageFormat.Jpeg, JpegCodec.MatchesSignature),
        ImageDecoderSwitches.WebP ? WebPCodec.Instance : new DisabledImageCodec(ImageFormat.WebP, WebPCodec.MatchesSignature),
        ImageDecoderSwitches.Ani ? AniCodec.Instance : new DisabledImageCodec(ImageFormat.Ani, AniFormat.MatchesSignature),
        ImageDecoderSwitches.Qoi ? QoiCodec.Instance : new DisabledImageCodec(ImageFormat.Qoi, QoiCodec.MatchesSignature),
        ImageDecoderSwitches.Bmp ? BmpCodec.Instance : new DisabledImageCodec(ImageFormat.Bmp, BmpCodec.MatchesSignature),
        ImageDecoderSwitches.Tiff || ImageDecoderSwitches.Dng ? TiffCodec.Instance : new DisabledImageCodec(ImageFormat.Tiff, TiffCodec.MatchesSignature, TiffCodec.DetectFormat),
        ImageDecoderSwitches.Avif || ImageDecoderSwitches.Heic ? AvifCodec.Instance : new DisabledImageCodec(ImageFormat.Avif, AvifCodec.MatchesSignature, AvifCodec.DetectFormat),
        ImageDecoderSwitches.Avif || ImageDecoderSwitches.Heic ? HeicCodec.Instance : new DisabledImageCodec(ImageFormat.Heic, HeicCodec.MatchesSignature),
        ImageDecoderSwitches.JpegXl ? JpegXlCodec.Instance : new DisabledImageCodec(ImageFormat.JpegXl, JpegXlCodec.MatchesSignature),
        ImageDecoderSwitches.Jpeg2000 ? Jpeg2000Codec.Instance : new DisabledImageCodec(ImageFormat.Jpeg2000, Jpeg2000Codec.MatchesSignature),
        ImageDecoderSwitches.OpenExr ? ExrCodec.Instance : new DisabledImageCodec(ImageFormat.OpenExr, static prefix => prefix.StartsWith(ExrFormat.Magic)),
        ImageDecoderSwitches.Radiance ? RadianceCodec.Instance : new DisabledImageCodec(ImageFormat.Radiance, RadianceFormat.MatchesSignature),
        ImageDecoderSwitches.Psd ? PsdCodec.Instance : new DisabledImageCodec(ImageFormat.Psd, PsdFormat.MatchesSignature),
        ImageDecoderSwitches.Dds ? DdsCodec.Instance : new DisabledImageCodec(ImageFormat.Dds, DdsFormat.MatchesSignature),
        ImageDecoderSwitches.Dpx ? DpxCodec.Instance : new DisabledImageCodec(ImageFormat.Dpx, DpxFormat.MatchesSignature),
        ImageDecoderSwitches.Cineon ? CineonCodec.Instance : new DisabledImageCodec(ImageFormat.Cineon, CineonFormat.MatchesSignature),
        ImageDecoderSwitches.Ktx2 ? Ktx2Codec.Instance : new DisabledImageCodec(ImageFormat.Ktx2, Ktx2Format.MatchesSignature),
        ImageDecoderSwitches.JpegXr ? JpegXrCodec.Instance : new DisabledImageCodec(ImageFormat.JpegXr, JpegXrFormat.MatchesSignature),
        ImageDecoderSwitches.Ico ? IcoCodec.Icon : new DisabledImageCodec(ImageFormat.Ico, static prefix => IcoFormat.MatchesSignature(prefix, IcoFormat.IconType)),
        ImageDecoderSwitches.Cur ? IcoCodec.Cursor : new DisabledImageCodec(ImageFormat.Cur, static prefix => IcoFormat.MatchesSignature(prefix, IcoFormat.CursorType)),
        ImageDecoderSwitches.Pnm ? PnmCodec.Instance : new DisabledImageCodec(ImageFormat.Pnm, PnmCodec.MatchesSignature),
        ImageDecoderSwitches.Tga ? TgaCodec.Instance : new DisabledImageCodec(ImageFormat.Tga, TgaCodec.MatchesSignature),
    ]);

    /// <summary>Gets the registry used by the public API in the current asynchronous flow.</summary>
    public static ImageCodecRegistry Current => CurrentOverride.Value ?? Default;

    /// <summary>
    /// Gets the registry used by the public API for an operation of a configuration: the custom codecs of
    /// <see cref="ImageConfiguration.Codecs"/> followed by <see cref="Current"/>, or <see cref="Current"/> alone.
    /// </summary>
    /// <param name="configuration">The configuration of the operation.</param>
    /// <returns>The registry.</returns>
    public static ImageCodecRegistry For(ImageConfiguration configuration) => For(configuration, Current);

    /// <summary>Gets the registry of an operation of a configuration whose built-in codecs are those of <paramref name="current"/>.</summary>
    /// <param name="configuration">The configuration of the operation.</param>
    /// <param name="current">The value of <see cref="Current"/> captured when the operation started.</param>
    /// <returns>The registry.</returns>
    public static ImageCodecRegistry For(ImageConfiguration configuration, ImageCodecRegistry current)
    {
        if (configuration.CodecRegistry is not { } custom)
            return current;

        if (ReferenceEquals(current, Default))
            return custom;

        // A test replaced the built-in codecs: the custom codecs come first all the same
        return new ImageCodecRegistry([.. custom.Codecs.Where(codec => codec is CustomImageCodecAdapter), .. current.Codecs]);
    }

    /// <summary>Gets the codecs, in detection order.</summary>
    public IReadOnlyList<ImageCodec> Codecs { get; }

    /// <summary>Replaces <see cref="Current"/> for the current asynchronous flow until the returned scope is disposed (tests only).</summary>
    /// <param name="registry">The registry.</param>
    /// <returns>A scope restoring the previous registry.</returns>
    public static IDisposable Override(ImageCodecRegistry registry)
    {
        ArgumentNullException.ThrowIfNull(registry);
        var previous = CurrentOverride.Value;
        CurrentOverride.Value = registry;
        return new OverrideScope(previous);
    }

    /// <summary>
    /// The shortest prefix examined: PNG, GIF, JPEG and QOI signatures are recognized from 8 bytes (BMP from 2), WebP and ANI need
    /// the 12-byte RIFF header and TGA its whole 18-byte header (<see cref="Image.FormatDetectionPrefixLength"/>).
    /// </summary>
    public const int MinimumPrefixLength = 8;

    /// <summary>Selects the codec whose signature matches the first bytes of the data.</summary>
    /// <param name="prefix">The first bytes of the data.</param>
    /// <returns>The codec, or <see langword="null"/> when the prefix is shorter than <see cref="MinimumPrefixLength"/> or not recognized (each codec checks that the prefix holds its whole signature).</returns>
    public ImageCodec? Detect(ReadOnlySpan<byte> prefix)
    {
        if (prefix.Length < MinimumPrefixLength)
            return null;

        foreach (var codec in Codecs)
        {
            if (codec.IsMatch(prefix))
                return codec;
        }

        return null;
    }

    private sealed class OverrideScope(ImageCodecRegistry? previous) : IDisposable
    {
        private bool _disposed;

        public void Dispose()
        {
            if (_disposed)
                return;

            _disposed = true;
            CurrentOverride.Value = previous;
        }
    }
}
