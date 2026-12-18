# Meziantou.Framework.WebPlatform.SystemCodecs

Decodes the audio and the video of [Meziantou.Framework.WebPlatform](../Meziantou.Framework.WebPlatform/readme.md) with the
codecs of the operating system: VideoToolbox and AudioToolbox on macOS, Media Foundation on Windows, GStreamer on Linux.
The package has no native code: it calls the libraries that the operating system provides, and the codecs available
depend on the machine.

`SystemMediaCodecBackend.Create()` returns the codecs of the operating system, or `null` when it has no codec library.
They decode the chunks of WebCodecs, the media elements (through `DecodingMediaBackend`) and `decodeAudioData()`:

<!-- ref:../../tests/Meziantou.Framework.WebPlatform.SystemCodecs.Tests/SystemMediaCodecBackendTests.cs;region=SystemMediaCodecBackend_BrowsingContextOptions;format=md-fenced-code-block;dedent=true -->
```csharp
// The codecs of the operating system, or null on an operating system without codec library
var codecs = SystemMediaCodecBackend.Create();
var options = new Dom.BrowsingContextOptions
{
    // WebCodecs, MediaRecorder, MediaCapabilities and decodeAudioData()
    MediaCodecs = codecs,

    // The media elements: the resources whose codecs the operating system decodes are decoded, the other ones are only read
    MediaBackend = codecs is null
        ? MetadataMediaBackend.Instance
        : MediaBackend.Combine(new DecodingMediaBackend(codecs), MetadataMediaBackend.Instance),
};
```
<!-- endref -->

See the [documentation](https://framework.meziantou.net/webplatform/) for the codecs of each operating system.
