---
title: Operating system codecs
description: Decode the audio and the video of the pages (WebCodecs, the media elements, decodeAudioData) with the codecs of macOS, Windows and Linux.
---

The library has no audio or video codec of its own. `Meziantou.Framework.WebPlatform.SystemCodecs` provides the codecs of the operating system: VideoToolbox and AudioToolbox on macOS, Media Foundation on Windows, GStreamer on Linux. The package has no native code: it calls the libraries that the operating system provides, so the codecs available depend on the machine.

```shell
dotnet add package Meziantou.Framework.WebPlatform.SystemCodecs
```

[SystemMediaCodecBackend.Create](cref:Meziantou.Framework.WebPlatform.SystemCodecs.SystemMediaCodecBackend.Create) returns a [MediaCodecBackend](cref:Meziantou.Framework.WebPlatform.Media.MediaCodecBackend), or `null` when the operating system has no codec library. Set it in two options:

<!-- ref:../../../tests/Meziantou.Framework.WebPlatform.SystemCodecs.Tests/SystemMediaCodecBackendTests.cs;region=SystemMediaCodecBackend_BrowsingContextOptions;format=md-fenced-code-block;dedent=true -->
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

- [BrowsingContextOptions.MediaCodecs](cref:Meziantou.Framework.WebPlatform.Dom.BrowsingContextOptions.MediaCodecs): the decoders of WebCodecs (`AudioDecoder`, `VideoDecoder`), the answers of `MediaCapabilities.decodingInfo()`, and `decodeAudioData()` for the formats other than WAV and FLAC (see [Audio and video codecs](10-AudioAndVideoCodecs.md)).
- [BrowsingContextOptions.MediaBackend](cref:Meziantou.Framework.WebPlatform.Dom.BrowsingContextOptions.MediaBackend): a [DecodingMediaBackend](cref:Meziantou.Framework.WebPlatform.Media.DecodingMediaBackend) plays the media elements with the codecs, and [MetadataMediaBackend](cref:Meziantou.Framework.WebPlatform.Media.MetadataMediaBackend) plays the files whose codecs the machine does not have (see [Decode the media elements](12-AudioAndVideo.md#decode-the-media-elements)).

The package only decodes: the encoders of WebCodecs and `MediaRecorder` are not supported.

## Codecs

`IsConfigSupported()` asks the operating system once per codec, so `VideoDecoder.isConfigSupported()` and `canPlayType()` answer what the machine decodes.

| Codec | macOS | Windows | Linux |
| --- | --- | --- | --- |
| H.264 (`avc1`, `avc3`) | Yes | Yes | `gst-libav` |
| HEVC (`hvc1`, `hev1`) | Yes | HEVC Video Extensions | `gst-libav` |
| VP8 (`vp8`) | No | Yes | `gst-plugins-good` |
| VP9 (`vp09`) | Apple silicon | VP9 Video Extensions | `gst-plugins-good` |
| AV1 (`av01`) | Hardware decoder only (Apple M3 and later) | AV1 Video Extension | `gst-plugins-bad` (dav1d) or `gst-libav` |
| AAC (`mp4a.40.2`, `mp4a.40.5`, `mp4a.40.29`, `mp4a.67`) | Yes | Yes | `gst-libav` |
| MP3 (`mp3`) | Yes | Yes | `gst-plugins-good` |
| FLAC (`flac`) | Yes, decoded by the package | Yes, decoded by the package | Yes, decoded by the package |
| Opus (`opus`) | Yes | Yes | `gst-plugins-base` |
| Vorbis (`vorbis`) | Yes | No | `gst-plugins-base` |
| PCM (`pcm-u8`, `pcm-s16`, `pcm-s24`, `pcm-s32`, `pcm-f32`, `ulaw`, `alaw`) | Yes, converted by the package | Yes, converted by the package | Yes, converted by the package |

The video codecs decode the 8-bit 4:2:0 streams: the H.264 profiles Baseline, Main, Extended and High, the HEVC profiles Main and Main Still Picture, VP9 profile 0 and AV1 profile Main (macOS also decodes HEVC Main 10 and VP9 profile 2).

- **Windows**: the extensions are free apps of the Microsoft Store. Windows N editions and Windows Server without the Media Foundation feature have no codec: `Create()` returns `null`.
- **Linux**: install GStreamer and its plugins, for instance on Debian and Ubuntu:

  ```shell
  sudo apt install libgstreamer1.0-0 libgstreamer-plugins-base1.0-0 gstreamer1.0-plugins-base gstreamer1.0-plugins-good gstreamer1.0-plugins-bad gstreamer1.0-libav
  ```

  `Create()` returns `null` when the GStreamer libraries are not installed.

## Options

[SystemMediaCodecOptions](cref:Meziantou.Framework.WebPlatform.SystemCodecs.SystemMediaCodecOptions) changes how the frames are decoded:

| Option | Default | Meaning |
| --- | --- | --- |
| [PreferSoftwareDecoding](cref:Meziantou.Framework.WebPlatform.SystemCodecs.SystemMediaCodecOptions.PreferSoftwareDecoding) | `false` | On macOS, use the software decoders when VideoToolbox has both, so that the frames are the same on every machine, as `hardwareAcceleration: "prefer-software"` does for one decoder. Media Foundation always uses its software decoders, and GStreamer the decoders that `decodebin` chooses |
| [VideoPixelFormat](cref:Meziantou.Framework.WebPlatform.SystemCodecs.SystemMediaCodecOptions.VideoPixelFormat) | `NV12` | The format of the decoded frames: `NV12`, as browsers give them, or `BGRA`, converted by the operating system |

## Limitations

- The colors of a frame depend on the decoder: two operating systems may give pixels that differ by a few levels. The frames have the color space of the stream, or BT.601 for the videos smaller than 720 lines and BT.709 above when the stream does not tell.
- Out of macOS, the video codecs decode the 8-bit streams only: the 10-bit and 12-bit profiles and the 4:2:2 and 4:4:4 formats are not supported.
- A decoder configured with `hardwareAcceleration: "prefer-hardware"` is not supported on Windows and Linux.
- On macOS, when the hardware decoder of H.264 or HEVC fails on a frame (a virtual machine can give a hardware decoder that fails on valid streams), the decoder switches to the software decoder of VideoToolbox: it decodes the frames from the last key frame again (up to 32 MiB of compressed frames), and outputs the ones the hardware decoder did not give. A decoder configured with `hardwareAcceleration: "prefer-hardware"` reports the error instead. VP9 and AV1 have no software decoder: the decoder creates a new hardware decoder and decodes the frames from the last key frame again, and reports the error when the new decoder fails on them too.
- On a macOS virtual machine, the host may not answer the hardware decoder in time (status `-19092`, after about 2 seconds). The decoder then creates a new one, with the software decoder for H.264 and HEVC, and reports the error after 4 timeouts for the same frame.
- The Media Source Extensions do not decode: a `video` element attached to a `MediaSource` paints its poster frame.
- The codecs run synchronously, in the tasks of the event loop: a long video takes as long to decode as the operating system needs.
