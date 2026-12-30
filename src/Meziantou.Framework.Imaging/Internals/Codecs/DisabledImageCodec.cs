namespace Meziantou.Framework.Imaging.Internals;

/// <summary>
/// Takes the place of a codec whose decoder is disabled (<see cref="ImageDecoderSwitches"/>) in <see cref="ImageCodecRegistry.Default"/>:
/// the data are still recognized, in the same order, so that the detection does not depend on the switches and the error
/// says what to enable. It must not refer to the instance of the codec it replaces, which would keep its decoder.
/// </summary>
/// <param name="format">The format.</param>
/// <param name="matchesSignature">Determines whether the data starts with the signature of the format.</param>
/// <param name="detectFormat">Gets the format of the data, for a codec that also reads the files of another format (<see cref="ImageCodec.GetDetectedFormat"/>).</param>
internal sealed class DisabledImageCodec(ImageFormat format, Func<ReadOnlySpan<byte>, bool> matchesSignature, Func<ReadOnlySpan<byte>, ImageFormat>? detectFormat = null) : ImageCodec
{
    public override ImageFormat Format => format;

    // The error is about the decoder, not about the options that it may not support
    public override bool SupportsScaledDecoding => true;

    public override bool SupportsRegionDecoding => true;

    public override bool IsMatch(ReadOnlySpan<byte> prefix) => matchesSignature(prefix);

    public override ImageFormat GetDetectedFormat(ReadOnlySpan<byte> prefix) => detectFormat is null ? format : detectFormat(prefix);

    public override ImageParser<ImageInfo> CreateIdentifyParser(ImageIdentifyMode mode, ImageCodecContext context) => throw ImageDecoderSwitches.CreateDisabledException(format);

    public override ImageParser<Image> CreateDecodeParser(ImageDecodeRequest request, ImageCodecContext context) => throw ImageDecoderSwitches.CreateDisabledException(format);
}
