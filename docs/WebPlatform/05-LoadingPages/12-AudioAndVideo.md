---
title: Audio and video
description: Load the audio and video files of the media elements, read their duration, dimensions and tracks, and play them without decoding them.
---

The `audio` and `video` elements run on a media backend, set in
[BrowsingContextOptions.MediaBackend](cref:Meziantou.Framework.WebPlatform.Dom.BrowsingContextOptions.MediaBackend).
Without one, they have no media: nothing is fetched, `canPlayType()` returns the empty string and `play()` is rejected
with a `NotSupportedError`.

[MetadataMediaBackend](cref:Meziantou.Framework.WebPlatform.Media.MetadataMediaBackend) reads the metadata of the common
media files without decoding them, so the scripts of a page that use the media elements work:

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

The backend is shared: use [MetadataMediaBackend.Instance](cref:Meziantou.Framework.WebPlatform.Media.MetadataMediaBackend.Instance)
in every browsing context.

## What works

- **Loading**: the elements fetch their resources, select a `source` element, and fire `loadstart`, `durationchange`,
  `loadedmetadata`, `loadeddata`, `canplay`, `canplaythrough` and `error`. A file in an unknown format fails with
  `MEDIA_ERR_SRC_NOT_SUPPORTED`.
- **Metadata**: `duration`, `videoWidth` and `videoHeight` (including the changes of size of VP8, VP9 and H.264 video
  over time), `audioTracks` and `videoTracks` with their labels and languages.
- **Playback**: `play()`, `pause()`, seeking, `playbackRate`, `loop`, `timeupdate` and `ended`. The playback position
  advances with the clock of the event loop
  ([BrowsingContextOptions.TimeProvider](cref:Meziantou.Framework.WebPlatform.Dom.BrowsingContextOptions.TimeProvider)), so
  a fake clock plays a long video at once.
- **Streams**: a response that arrives over time has its metadata as soon as the description of all its tracks is
  received, and is `HAVE_ENOUGH_DATA` once it is complete.
- **canPlayType()** answers as a browser that plays these containers and their usual codecs: `maybe` for a container
  without codecs, `probably` when all the codecs are known.
- **Media Source Extensions**: `MediaSource.isTypeSupported()` and `addSourceBuffer()` accept MP4, WebM, MPEG audio and
  ADTS streams, and `buffered` gives the ranges of the appended coded frames.
- **Encrypted Media Extensions**: the `encrypted` event of a fragmented MP4 stream with Common Encryption, appended to a
  `SourceBuffer`, gives its Initialization Data.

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

Nothing is decoded:

- A `video` element paints its poster frame (the `poster` attribute), before and while it plays, or nothing, also when
  it is attached to a `MediaSource`. Its box has the size of its poster, or else the size of the video.
- `drawImage()` draws nothing for a video, and `createImageBitmap()` and `new VideoFrame()` throw an
  `InvalidStateError`.
- The audio is silent: a `MediaElementAudioSourceNode` outputs silence, and the stream of `captureStream()` has no audio.
- `requestVideoFrameCallback()` never calls its callbacks: no frame is presented.
- A response that never completes (a live stream, such as an internet radio) stays `HAVE_METADATA`: it does not play.
  Nothing is decoded, so the backend cannot tell which part of an incomplete resource can be played.
- The Media Source Extensions do not support the WebM clusters of unknown size (the files that `MediaRecorder` writes).

To decode the media, write your own [MediaBackend](cref:Meziantou.Framework.WebPlatform.Media.MediaBackend): its
[MediaPlayer](cref:Meziantou.Framework.WebPlatform.Media.MediaPlayer) gives the frames to paint
([GetVideoFrame](cref:Meziantou.Framework.WebPlatform.Media.MediaPlayer.GetVideoFrame)). A player that never gives frames
returns `false` from [ProvidesVideoFrames](cref:Meziantou.Framework.WebPlatform.Media.MediaPlayer.ProvidesVideoFrames), so
the video keeps its poster frame. The codecs of WebCodecs are another backend: see
[Audio and video codecs](10-AudioAndVideoCodecs.md).
