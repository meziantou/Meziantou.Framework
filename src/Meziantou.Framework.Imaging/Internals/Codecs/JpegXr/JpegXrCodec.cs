namespace Meziantou.Framework.Imaging.Internals;

/// <summary>The JPEG XR codec registration: the files of HD Photo and of Windows Media Photo are the ones of the format before its standard.</summary>
internal sealed class JpegXrCodec : ImageCodec
{
    private JpegXrCodec()
    {
    }

    public static JpegXrCodec Instance { get; } = new();

    public override ImageFormat Format => ImageFormat.JpegXr;

    public override bool RequiresRandomAccess => true;

    public override bool IsMatch(ReadOnlySpan<byte> prefix) => JpegXrFormat.MatchesSignature(prefix);

    public override ImageInfo IdentifyRandomAccess(RandomAccessSource source, ImageIdentifyMode mode, ImageCodecContext context) => JpegXrDecoder.Identify(source, mode, context);

    public override Image DecodeRandomAccess(RandomAccessSource source, ImageDecodeRequest request, ImageCodecContext context) => JpegXrDecoder.Decode(source, request, context);
}
