---
title: Audio and video
description: Load the audio and video files of the media elements, read their duration, dimensions and tracks, decode them with codecs or play them without decoding them, and combine media backends.
---

The `audio` and `video` elements run on a media backend, set in [BrowsingContextOptions.MediaBackend](cref:Meziantou.Framework.WebPlatform.Dom.BrowsingContextOptions.MediaBackend). Without one, they have no media: nothing is fetched, `canPlayType()` returns the empty string and `play()` is rejected with a `NotSupportedError`.

[MetadataMediaBackend](cref:Meziantou.Framework.WebPlatform.Media.MetadataMediaBackend) reads the metadata of the common media files without decoding them, so the scripts of a page that use the media elements work:

<!-- ref:../../../tests/Meziantou.Framework.WebPlatform.Tests/Html/MediaElementTests.cs;region=WebPlatform_MetadataMediaBackend;format=md-fenced-code-block;dedent=true -->
```csharp
using var context = new BrowsingContext(new BrowsingContextOptions
{
    // Read the duration, the dimensions and the tracks of the media resources, without decoding them
    MediaBackend = MetadataMediaBackend.Instance,
});

await context.NavigateAsync("https://example.com/", _ => "<audio></audio>");
var audio = (HtmlAudioElement)context.Document.QuerySelector("audio")!;

// A WAVE file of 2 seconds of silence: 8 kHz, 8-bit mono PCM
byte[] wave = [.. "RIFF"u8, 0, 0, 0, 0, .. "WAVEfmt "u8, 16, 0, 0, 0, 1, 0, 1, 0, 0x40, 0x1F, 0, 0, 0x40, 0x1F, 0, 0, 1, 0, 8, 0, .. "data"u8, 0x80, 0x3E, 0, 0, .. new byte[16000]];
audio.SrcObject = new Blob([wave]);
await context.EventLoop.RunUntilIdleAsync();

Assert.Equal(2, audio.Duration);
Assert.Equal(HtmlMediaElement.HaveEnoughData, audio.ReadyState);
```
<!-- endref -->

The backend is shared: use [MetadataMediaBackend.Instance](cref:Meziantou.Framework.WebPlatform.Media.MetadataMediaBackend.Instance) in every browsing context.

## Images, audio and video

The images and the media are two options, set together. The rendering backend ([BrowsingContextOptions.RenderingBackend](cref:Meziantou.Framework.WebPlatform.Dom.BrowsingContextOptions.RenderingBackend)) decodes the images (`img`, the CSS images, the `poster` of a `video`) and paints the pages. The media backend reads the `audio` and `video` resources. The element chooses the backend, not the bytes: an `img` never plays a video, and a `video` never shows an image file.

<!-- ref:../../../tests/Meziantou.Framework.WebPlatform.Imaging.Tests/ScreenshotTests.cs;region=WebPlatformImaging_ImagesAndMedia;format=md-fenced-code-block;dedent=true -->
```csharp
using var context = new BrowsingContext(new BrowsingContextOptions
{
    // Paints the pages: the images, the posters of the videos, the canvases
    RenderingBackend = new ImagingRenderingBackend(),

    // Reads the duration, the dimensions and the tracks of the audio and video resources
    MediaBackend = MetadataMediaBackend.Instance,
});

await context.NavigateAsync("https://example.com/", _ => "<video style='width: 40px; height: 20px; background: blue'></video>");
var video = (HtmlVideoElement)context.Document.QuerySelector("video")!;

// A WAVE file of 2 seconds of silence: 8 kHz, 8-bit mono PCM
byte[] wave = [.. "RIFF"u8, 0, 0, 0, 0, .. "WAVEfmt "u8, 16, 0, 0, 0, 1, 0, 1, 0, 0x40, 0x1F, 0, 0, 0x40, 0x1F, 0, 0, 1, 0, 8, 0, .. "data"u8, 0x80, 0x3E, 0, 0, .. new byte[16000]];
video.SrcObject = new Blob([wave]);
await context.EventLoop.RunUntilIdleAsync();
Assert.Equal(2, video.Duration);

// The video has no frame: its background is painted
using var screenshot = context.TakeScreenshot();
Assert.Equal(new Rgba32(0, 0, 255), screenshot.GetPixel(20, 15));
```
<!-- endref -->

## Combine media backends

[MediaBackend.Combine](cref:Meziantou.Framework.WebPlatform.Media.MediaBackend.Combine(System.ReadOnlySpan{Meziantou.Framework.WebPlatform.Media.MediaBackend})) asks several media backends in order. The first one that plays a resource creates its player, so put a backend that decodes some formats before `MetadataMediaBackend`, which plays the other ones:

<!-- ref:../../../tests/Meziantou.Framework.WebPlatform.Tests/Html/MediaElementTests.cs;region=WebPlatform_CombineMediaBackends;format=md-fenced-code-block;dedent=true -->
```csharp
using var context = new BrowsingContext(new BrowsingContextOptions
{
    // The first backend that plays a media resource creates its player: the backend of the tone files comes first,
    // and the metadata backend plays the other files
    MediaBackend = MediaBackend.Combine(new ToneMediaBackend(), MetadataMediaBackend.Instance),
});

await context.NavigateAsync("https://example.com/", _ => "<audio></audio>");
var audio = (HtmlAudioElement)context.Document.QuerySelector("audio")!;

// A tone file of 3 seconds, played by the first backend
byte[] tone = [.. "TONE"u8, 3];
audio.SrcObject = new Blob([tone]);
await context.EventLoop.RunUntilIdleAsync();
Assert.Equal(3, audio.Duration);

// A WAVE file of 2 seconds of silence, played by the metadata backend
byte[] wave = [.. "RIFF"u8, 0, 0, 0, 0, .. "WAVEfmt "u8, 16, 0, 0, 0, 1, 0, 1, 0, 0x40, 0x1F, 0, 0, 0x40, 0x1F, 0, 0, 1, 0, 8, 0, .. "data"u8, 0x80, 0x3E, 0, 0, .. new byte[16000]];
audio.SrcObject = new Blob([wave]);
await context.EventLoop.RunUntilIdleAsync();
Assert.Equal(2, audio.Duration);
```
<!-- endref -->

A backend tells whether it plays a resource with [Match](cref:Meziantou.Framework.WebPlatform.Media.MediaBackend.Match(Meziantou.Framework.WebPlatform.Media.MediaResource)):

| Answer | Meaning |
| --- | --- |
| `Supported` | The backend creates the player |
| `NotSupported` | The next backend is asked |
| `NeedMoreData` | The format is the backend's, but the bytes received so far do not describe the media yet. The next backends are not asked, and the backend is asked again when more bytes arrive |

A backend that reads the bytes from the start each time does not read them once per chunk: the first chunks are given to the backend as they arrive, then it is asked again when the size has grown by about 14%, or after a delay (250 ms for a file of less than 32 MB, more for a longer one) when the response is slow. It is always asked with the complete file.

`NeedMoreData` matters for the responses that arrive over time: `MetadataMediaBackend` reads the metadata from the first bytes, so without it a backend that needs more bytes would lose the resource to the backends after it. A backend that does not override `Match` gives the resource to the next backend when its [CreatePlayer](cref:Meziantou.Framework.WebPlatform.Media.MediaBackend.CreatePlayer(Meziantou.Framework.WebPlatform.Media.MediaResource)) returns null.

<!-- ref:../../../tests/Meziantou.Framework.WebPlatform.Tests/Html/MediaElementTests.cs;region=WebPlatform_CombineMediaBackends_Backend;format=md-fenced-code-block;dedent=true -->
```csharp
/// <summary>The backend of a format of its own: "TONE", then the duration in seconds. It needs the whole file.</summary>
private sealed class ToneMediaBackend : MediaBackend
{
    public override MediaTypeSupport CanPlayType(string mimeType, IReadOnlyList<string> codecs)
        => mimeType is "audio/x-tone" && codecs.Count == 0 ? MediaTypeSupport.Probably : MediaTypeSupport.NotSupported;

    public override MediaResourceMatch Match(MediaResource resource)
    {
        // The next backends are not asked while the format cannot be identified, or while the file is incomplete
        var content = resource.Content.Span;
        if (content.Length < 4)
            return resource.IsComplete ? MediaResourceMatch.NotSupported : MediaResourceMatch.NeedMoreData;

        if (!content.StartsWith("TONE"u8))
            return MediaResourceMatch.NotSupported;

        if (!resource.IsComplete)
            return MediaResourceMatch.NeedMoreData;

        return content.Length == 5 ? MediaResourceMatch.Supported : MediaResourceMatch.NotSupported;
    }

    public override MediaPlayer? CreatePlayer(MediaResource resource)
    {
        if (Match(resource) is not MediaResourceMatch.Supported)
            return null;

        return new TonePlayer(resource.TimeProvider, resource.Content.Span[4]);
    }

    // The player plays with the clock of the event loop
    private sealed class TonePlayer(TimeProvider timeProvider, double duration) : MediaPlayer(timeProvider)
    {
        public override double Duration => duration;
    }
}
```
<!-- endref -->

`canPlayType()` answers the most confident answer of the backends, and the `SourceBuffer` of the Media Source Extensions uses the first backend that supports its type.

## Decode the media elements

[DecodingMediaBackend](cref:Meziantou.Framework.WebPlatform.Media.DecodingMediaBackend) decodes the media elements with the decoders of a [MediaCodecBackend](cref:Meziantou.Framework.WebPlatform.Media.MediaCodecBackend), such as the codecs of the operating system (see [Operating system codecs](14-OperatingSystemCodecs.md)). Combine it with [MetadataMediaBackend](cref:Meziantou.Framework.WebPlatform.Media.MetadataMediaBackend), which plays the files whose codecs the backend does not decode:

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

The backend reads the MP4, WebM and Matroska, Ogg, MP3, ADTS, FLAC and WAVE files, and plays the first video track and the first audio track that the codecs decode:

- A `video` element paints the frame of its current position, and `drawImage()` and `createImageBitmap()` draw it. Seeking decodes from the key frame that precedes the position. `getVideoPlaybackQuality()` counts the frames decoded and the frames skipped to reach a position.
- The audio plays in a `MediaElementAudioSourceNode` and the audio tracks of `captureStream()`.
- `canPlayType()` answers `probably` only for the codecs that the backend decodes.
- A file whose chunks the codecs reject, or whose data is invalid after valid packets, fails with `MEDIA_ERR_DECODE`.
- When the codecs reject the description of a track (for example, an invalid `avcC` box), the backend does not play the file: the next backend of `MediaBackend.Combine()` gets it, and the file fails with `MEDIA_ERR_SRC_NOT_SUPPORTED` when there is none.
- A response that arrives over time is played once the description of its tracks is received: `buffered` and `readyState` follow the packets received so far, and the playback waits at their end until more data arrives.

`decodeAudioData()` also uses the codecs of [BrowsingContextOptions.MediaCodecs](cref:Meziantou.Framework.WebPlatform.Dom.BrowsingContextOptions.MediaCodecs) for the formats other than WAVE and FLAC, which the library decodes itself. The other tasks of the page run during the decoding of a long file. [BrowsingContextOptions.MaxDecodedAudioSize](cref:Meziantou.Framework.WebPlatform.Dom.BrowsingContextOptions.MaxDecodedAudioSize) limits the size of the decoded samples (see [Running untrusted pages](../06-Scripting/04-RunningUntrustedPages.md)).

## What works

- **Loading**: the elements fetch their resources, select a `source` element, and fire `loadstart`, `durationchange`, `loadedmetadata`, `loadeddata`, `canplay`, `canplaythrough` and `error`. A file in an unknown format fails with `MEDIA_ERR_SRC_NOT_SUPPORTED`.
- **Metadata**: `duration`, `videoWidth` and `videoHeight` (including the changes of size of VP8, VP9 and H.264 video over time), `audioTracks` and `videoTracks` with their labels and languages.
- **Playback**: `play()`, `pause()`, seeking, `playbackRate`, `loop`, `timeupdate` and `ended`. The playback position advances with the clock of the event loop ([BrowsingContextOptions.TimeProvider](cref:Meziantou.Framework.WebPlatform.Dom.BrowsingContextOptions.TimeProvider)), so a fake clock plays a long video at once.
- **Streams**: a response that arrives over time has its metadata as soon as the description of all its tracks is received, and is `HAVE_ENOUGH_DATA` once it is complete.
- **canPlayType()** answers as a browser that plays these containers and their usual codecs: `maybe` for a container without codecs, `probably` when all the codecs are known.
- **Media Source Extensions**: `MediaSource.isTypeSupported()` and `addSourceBuffer()` accept MP4, WebM, MPEG audio and ADTS streams, and `buffered` gives the ranges of the appended coded frames. As in Chromium, a `SourceBuffer` keeps 150 MB of media segments with a video track, 12 MB for audio (a frame counts at least 64 bytes): `appendBuffer()` throws a `QuotaExceededError` when the buffer is full, or when the data and the bytes of the incomplete segment exceed the capacity (150 MB before the first initialization segment, when the kind of the tracks is not known). A media segment gives at most as many coded frames as it has bytes, and an append that gives more than 1,048,576 coded frames fails with a decode error.
- **Encrypted Media Extensions**: the `encrypted` event of a fragmented MP4 stream with Common Encryption, appended to a `SourceBuffer`, gives its Initialization Data.

The format of a file is sniffed from its bytes: its `Content-Type` is ignored.

| Container | Types | Codecs |
| --- | --- | --- |
| MP4, QuickTime | `video/mp4`, `audio/mp4`, `audio/x-m4a`, `video/x-m4v` | `avc1`, `avc3`, `vp09`, `av01`, `mp4a`, `opus`, `flac`, `iamf` |
| WebM, Matroska | `video/webm`, `audio/webm` | `vp8`, `vp9`, `av01`, `opus`, `vorbis` |
| Ogg (and the chained Ogg files) | `audio/ogg`, `video/ogg`, `application/ogg` | `opus`, `vorbis`, `flac`, `theora` |
| WAVE | `audio/wav`, `audio/wave`, `audio/x-wav`, `audio/vnd.wave` | `1` (PCM) |
| MP3 | `audio/mpeg`, `audio/mp3` | `mp3` (`audio/mpeg` only) |
| FLAC, AAC (ADTS) | `audio/flac`, `audio/aac` | none |

## What does not work

Without a decoding backend, nothing is decoded:

- A `video` element paints its poster frame (the `poster` attribute), before and while it plays, or nothing, also when it is attached to a `MediaSource`. Its box has the size of its poster, or else the size of the video.
- `drawImage()` draws nothing for a video, and `createImageBitmap()` and `new VideoFrame()` throw an `InvalidStateError`.
- The audio is silent: a `MediaElementAudioSourceNode` outputs silence, and the audio tracks of `captureStream()` are silent.
- `requestVideoFrameCallback()` never calls its callbacks: no frame is presented.
- A response that never completes (a live stream, such as an internet radio) stays `HAVE_METADATA`: it does not play. Nothing is decoded, so the backend cannot tell which part of an incomplete resource can be played.
- The Media Source Extensions do not support the WebM clusters of unknown size (the files that `MediaRecorder` writes), and do not decode the frames, even with [DecodingMediaBackend](cref:Meziantou.Framework.WebPlatform.Media.DecodingMediaBackend).

To decode the media, use [DecodingMediaBackend](cref:Meziantou.Framework.WebPlatform.Media.DecodingMediaBackend), or write your own [MediaBackend](cref:Meziantou.Framework.WebPlatform.Media.MediaBackend): its [MediaPlayer](cref:Meziantou.Framework.WebPlatform.Media.MediaPlayer) gives the frames to paint ([GetVideoFrame](cref:Meziantou.Framework.WebPlatform.Media.MediaPlayer.GetVideoFrame)). A player that never gives frames returns `false` from [ProvidesVideoFrames](cref:Meziantou.Framework.WebPlatform.Media.MediaPlayer.ProvidesVideoFrames), so the video keeps its poster frame. A player that decodes the audio gives its format ([AudioSampleRate](cref:Meziantou.Framework.WebPlatform.Media.MediaPlayer.AudioSampleRate), [AudioChannelCount](cref:Meziantou.Framework.WebPlatform.Media.MediaPlayer.AudioChannelCount)) and its samples at a position of the media timeline ([ReadAudio](cref:Meziantou.Framework.WebPlatform.Media.MediaPlayer.ReadAudio(System.Int64,System.Span{System.Single}))): the element plays them in sync with its playback for a `MediaElementAudioSourceNode`, at the volume of the element, and for the audio tracks of `captureStream()`, whatever its volume. The audio of a resource that is not CORS-same-origin is silent for a `MediaElementAudioSourceNode`, and its captured tracks are muted. [Combine](#combine-media-backends) it with `MetadataMediaBackend` to play the other formats. The codecs of WebCodecs are another backend: see [Audio and video codecs](10-AudioAndVideoCodecs.md).
