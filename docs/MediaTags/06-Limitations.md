---
title: Limitations
description: What the library does not do, so you can plan around it.
---

- **Supported formats only.** Formats other than those of the [Introduction](01-Introduction.md#supported-formats), such as Matroska (MKV, WebM), AVI, DSF or TTA files, are not supported.
- **Stream properties.** Besides the [Duration](cref:Meziantou.Framework.MediaTags.MediaTagInfo.Duration), only the size of a video is read from the streams: there is no codec, bit rate, sample rate or channel count.
- **Some fields are kept but not read.** The metadata of iPhone videos (QuickTime `mdta` keys such as `com.apple.quicktime.location.ISO6709`, in `moov/meta`) and the ASF attributes of a single stream or language are kept when writing, but are neither [native fields](03-ReadingTags.md#native-fields) nor properties.
- **ID3v2.2 frames are dropped.** The frames of an ID3v2.2 tag that no property represents, except the values that cannot be parsed, have no general ID3v2.4 identifier: they are not native fields, and writing removes them.
- **Some ID3v2 frames cannot be decoded.** A frame that is encrypted, or compressed with data that zlib cannot inflate (corrupt, or that needs a preset dictionary), sets no property, and the other frames are still read. Such a frame is a [native field](03-ReadingTags.md#native-fields) with its data as stored and its flags. It is not, and writing removes it, when a property represents its identifier, when it is a `COMM` or `USLT` frame, when it has the tag alter preservation flag (0x4000), or when it is an encrypted frame of an ID3v2.3 tag.
- **APE and Lyrics3 tags of MP3 files are converted.** The APEv2 and Lyrics3 tags of an MP3 file are read, but writing replaces them with the ID3v2 tag, without the binary items of the APE tag and the Lyrics3 fields that no property represents, such as the timestamps of the lyrics.
- **Writing replaces.** There is no merge: read the tags before writing them; see [Writing replaces the tags](04-WritingTags.md#writing-replaces-the-tags).
- **No OGG multiplexing.** Multiplexed and chained OGG streams are refused when writing.
- **Seekable streams.** The stream methods need a stream that supports seeking.
- **Synchronous.** The methods are synchronous; run them on a background thread in a UI application.
