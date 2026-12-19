using Meziantou.Framework.WebPlatform.WebCodecs;

namespace Meziantou.Framework.WebPlatform.SystemCodecs;

/// <summary>The options of <see cref="SystemMediaCodecBackend.Create"/>.</summary>
public sealed class SystemMediaCodecOptions
{
    /// <summary>
    /// Gets a value indicating whether the decoders avoid the hardware of the machine when the operating system offers a
    /// software decoder for the codec. The software decoders give the same pixels on every machine of an operating system,
    /// which the tests and the screenshots need; the hardware decoders are faster. The default is false.
    /// </summary>
    public bool PreferSoftwareDecoding { get; init; }

    /// <summary>
    /// Gets the format of the pixels of the decoded video frames: <see cref="VideoPixelFormat.NV12"/> (the default, the
    /// format of the decoders: the conversion to RGB happens when the frame is drawn) or <see cref="VideoPixelFormat.BGRA"/>
    /// (converted by the operating system, in the sRGB color space).
    /// </summary>
    public VideoPixelFormat VideoPixelFormat { get; init; } = VideoPixelFormat.NV12;
}
