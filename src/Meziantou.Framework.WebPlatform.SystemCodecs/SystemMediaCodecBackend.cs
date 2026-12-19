using Meziantou.Framework.WebPlatform.Media;
using Meziantou.Framework.WebPlatform.SystemCodecs.Apple;
using Meziantou.Framework.WebPlatform.SystemCodecs.GStreamer;
using Meziantou.Framework.WebPlatform.SystemCodecs.MediaFoundation;
using Meziantou.Framework.WebPlatform.WebCodecs;

namespace Meziantou.Framework.WebPlatform.SystemCodecs;

/// <summary>
/// Creates a <see cref="MediaCodecBackend"/> that decodes the audio and the video with the codecs of the operating system,
/// for <see cref="Dom.BrowsingContextOptions.MediaCodecs"/>: VideoToolbox and AudioToolbox on macOS, Media Foundation on
/// Windows, GStreamer on Linux. The backend decodes the chunks of WebCodecs; to play the media elements, combine it with a
/// <see cref="DecodingMediaBackend"/>.
/// </summary>
/// <remarks>
/// <para>
/// The codecs depend on the machine: <see cref="MediaCodecBackend.IsConfigSupported(VideoDecoderConfig)"/> asks the
/// operating system. The backend has no encoder. The linear PCM, µ-law and A-law codecs are decoded without the operating
/// system.
/// </para>
/// </remarks>
public static class SystemMediaCodecBackend
{
    /// <summary>Creates the backend of the operating system.</summary>
    /// <param name="options">The options, or null for the default options.</param>
    /// <returns>The backend, or null when the operating system has no supported codec library (an unsupported operating system, a Windows edition without Media Foundation, a Linux machine without GStreamer).</returns>
    /// <exception cref="ArgumentException">The pixel format of the options is neither <see cref="VideoPixelFormat.NV12"/> nor <see cref="VideoPixelFormat.BGRA"/>.</exception>
    public static MediaCodecBackend? Create(SystemMediaCodecOptions? options = null)
    {
        options ??= new SystemMediaCodecOptions();
        if (options.VideoPixelFormat is not (VideoPixelFormat.NV12 or VideoPixelFormat.BGRA))
            throw new ArgumentException("The pixel format must be NV12 or BGRA", nameof(options));

        if (OperatingSystem.IsMacOS())
            return AppleCodecBackend.TryCreate(options);

        if (OperatingSystem.IsWindows())
            return MediaFoundationCodecBackend.TryCreate(options);

        if (OperatingSystem.IsLinux())
            return GStreamerCodecBackend.TryCreate(options);

        return null;
    }
}
