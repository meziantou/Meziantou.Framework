---
title: Format support
description: Which fields each audio and video format stores, its native fields, and what each format does when tags are written.
---

## Fields by format

| Field | MP3 | OGG / Opus | FLAC | MP4 | WAV / AIFF | APE / WavPack / Musepack | ASF |
| --- | --- | --- | --- | --- | --- | --- | --- |
| [Title](cref:Meziantou.Framework.MediaTags.MediaTagInfo.Title), [Artist](cref:Meziantou.Framework.MediaTags.MediaTagInfo.Artist), [Album](cref:Meziantou.Framework.MediaTags.MediaTagInfo.Album), [AlbumArtist](cref:Meziantou.Framework.MediaTags.MediaTagInfo.AlbumArtist), [Genre](cref:Meziantou.Framework.MediaTags.MediaTagInfo.Genre), [Year](cref:Meziantou.Framework.MediaTags.MediaTagInfo.Year) | yes | yes | yes | yes | yes | yes | yes |
| [TrackNumber](cref:Meziantou.Framework.MediaTags.MediaTagInfo.TrackNumber), [TrackTotal](cref:Meziantou.Framework.MediaTags.MediaTagInfo.TrackTotal), [DiscNumber](cref:Meziantou.Framework.MediaTags.MediaTagInfo.DiscNumber), [DiscTotal](cref:Meziantou.Framework.MediaTags.MediaTagInfo.DiscTotal) | yes | yes | yes | yes <sup>1</sup> | yes | yes | yes |
| [Comment](cref:Meziantou.Framework.MediaTags.MediaTagInfo.Comment), [Lyrics](cref:Meziantou.Framework.MediaTags.MediaTagInfo.Lyrics), [Composer](cref:Meziantou.Framework.MediaTags.MediaTagInfo.Composer), [Conductor](cref:Meziantou.Framework.MediaTags.MediaTagInfo.Conductor), [Copyright](cref:Meziantou.Framework.MediaTags.MediaTagInfo.Copyright), [Isrc](cref:Meziantou.Framework.MediaTags.MediaTagInfo.Isrc) | yes | yes | yes | yes | yes | yes | yes |
| [Bpm](cref:Meziantou.Framework.MediaTags.MediaTagInfo.Bpm), [IsCompilation](cref:Meziantou.Framework.MediaTags.MediaTagInfo.IsCompilation) | yes | yes | yes | yes <sup>1</sup> | yes | yes | yes |
| [Duration](cref:Meziantou.Framework.MediaTags.MediaTagInfo.Duration) | read and written <sup>2</sup> | read only | read only | read only | read and written <sup>2</sup> | read only | read only |
| [Pictures](cref:Meziantou.Framework.MediaTags.MediaTagInfo.Pictures) | yes | yes | yes | front cover only | yes | one per type | yes |
| [ReplayGain](cref:Meziantou.Framework.MediaTags.MediaTagInfo.ReplayGain) | yes | yes | yes | yes | yes | yes | yes |
| `MusicBrainz*` | yes | yes | yes | yes | yes | yes | yes |
| [MediaKind](cref:Meziantou.Framework.MediaTags.MediaTagInfo.MediaKind), [Description](cref:Meziantou.Framework.MediaTags.MediaTagInfo.Description), [LongDescription](cref:Meziantou.Framework.MediaTags.MediaTagInfo.LongDescription), `Tv*` | no | no | no | yes | no | no | no |
| [VideoWidth](cref:Meziantou.Framework.MediaTags.MediaTagInfo.VideoWidth), [VideoHeight](cref:Meziantou.Framework.MediaTags.MediaTagInfo.VideoHeight) | no | no | no | read only | no | no | read only |
| [CustomFields](cref:Meziantou.Framework.MediaTags.MediaTagInfo.CustomFields) | yes | yes | yes | yes | yes <sup>3</sup> | yes | yes |
| [NativeFields](cref:Meziantou.Framework.MediaTags.MediaTagInfo.NativeFields) | ID3v2 frames | none | none | items | ID3v2 frames | binary items | other attributes |

<sup>1</sup> MP4 stores these values in 16 bits. A value above 65535 is refused with [MediaTagError.InvalidTagData](cref:Meziantou.Framework.MediaTags.MediaTagError.InvalidTagData)
rather than wrapped.

<sup>2</sup> Stored in a `TLEN` frame. A duration computed from the audio is not written; see
[Change some fields](04-WritingTags.md#change-some-fields). A `TLEN` of 0 means the duration is unknown, so the duration is computed from the audio instead.

<sup>3</sup> Stored in the embedded ID3v2 tag, not as native chunks.

ReplayGain values are stored with at least 2 decimals for a gain and 6 for a peak, and more when they are needed to read back the same value. A value that cannot be parsed is a custom field. The gains of an Opus file are [stored in another way](#ogg-vorbis-ogg-opus-and-flac).

## MP3

- Tags are written as an ID3v2 tag, and an ID3v1 tag at the end of the file unless [`WriteId3v1Tag`](04-WritingTags.md#write-options) is `false`. ID3v1 truncates each field to 30 Latin-1 characters.
- The ID3v2 frames this library does not read, such as the publisher, the sort names, ratings, `PRIV` or the `COMM` frames of iTunes, are [native fields](03-ReadingTags.md#native-fields). The frames of an ID3v2.3 tag are converted to ID3v2.4, including the ones inside the chapters (`CHAP`) and the table of contents (`CTOC`). An ID3v2.2 tag only has the values that cannot be parsed. [RemoveTags](cref:Meziantou.Framework.MediaTags.MediaFile.RemoveTags) removes them too.
- [MusicBrainzTrackId](cref:Meziantou.Framework.MediaTags.MediaTagInfo.MusicBrainzTrackId) is the `UFID` frame of the owner `http://musicbrainz.org`, as MusicBrainz taggers write it, or else a `TXXX` frame named `MusicBrainz Track Id`. It is written as a `UFID` frame, which replaces both. An identifier this frame cannot store, because it is not ASCII or has more than 64 characters, is written as the `TXXX` frame. The `UFID` frames of other owners are native fields.
- A text frame can hold several values, separated by a null character. The first one is read, and the others are kept when the tags are written, unless the field is changed.
- A `TRCK`, `TPOS`, `TDRC`, `TBPM` or `TCMP` frame whose value cannot be parsed is a native field, which is written until the property is changed. A total that can be read is, as in `A1/12`.
- A native frame has a four-character identifier of upper-case letters and digits. A frame a property represents (`TIT2`, `TXXX`, `APIC`, `COMM` and `USLT` without a description, `UFID` of MusicBrainz…) and the tag alter preservation flag (0x4000) are refused.
- An APEv2 tag at the end of the file, as foobar2000 writes, is read: its values fill the fields the ID3v2 tag does not set, before the ID3v1 tag does. Writing replaces it with the ID3v2 tag: its values are in [MediaTagInfo](cref:Meziantou.Framework.MediaTags.MediaTagInfo), but its binary items are not kept.
- A Lyrics3 tag before the ID3v1 tag, version 1 or 2, is read: its lyrics, title, artist, album, author (as the composer) and information (as the comment) fill the fields the ID3v2 and APEv2 tags do not set, before the ID3v1 tag does. Writing removes it, so the other fields of the tag are not kept.
- The frame sizes of an ID3v2.4 tag are also read when they are plain integers, as old versions of iTunes write them.
- The compressed frames of a tag are inflated up to 10 MB each, and 32 MB or 4 times the size of the tag in total. The frames above these limits cannot be decoded; see [Limitations](06-Limitations.md).
- A file with only an ID3v1 tag is read. "TAG" in the last 128 bytes of the file is not an ID3v1 tag when the ID3v2 tag covers it, as when a text frame holds it and less than 128 bytes of audio follow the ID3v2 tag.
- The genre frame (`TCON`) can refer to the ID3v1 genres by number, and to a remix (`RX`) or a cover (`CR`): the name is read. A reference is `17`, or `(17)` before ID3v2.4, where `((` is a literal parenthesis. Genres are written as ID3v2.4 text, which has no escape: a genre `17` reads back as `Rock`, and `(17)` as it is. The frame can also hold several genres, separated by a null character in ID3v2.4 or as in `(51)(39)`. The first one is read, and the others are kept when the tags are written, unless the genre is changed.
- The comment (`COMM`) and the lyrics (`USLT`) keep the language they were read with; new ones are in English. The frames without a description in other languages are native fields. They are not written when the property is `null`.
- The duration comes from the frame count of the Xing, Info or VBRI header, without the encoder delay and padding LAME and FFmpeg store. Without a frame count, the headers of all the frames are read. It is `null` when the audio is not made of MPEG frames.
- The date and time of an ID3v2.2 or ID3v2.3 tag (`TDAT` and `TIME`) are kept in the `TDRC` frame that is written.

## OGG Vorbis, OGG Opus and FLAC

- Tags are Vorbis comments. A comment name has ASCII characters from 0x20 to 0x7D, except `=`: writing a custom field with another name fails with [InvalidTagData](cref:Meziantou.Framework.MediaTags.MediaTagError.InvalidTagData). A file can have such a name, which is read: remove the custom field to write the tags.
- A comment can be repeated, as `ARTIST` often is. The first value is read, and the others are kept when the tags are written, unless the field is changed; see [Change some fields](04-WritingTags.md#change-some-fields).
- `TOTALTRACKS`, `TOTALDISCS` and `YEAR`, which some applications use, fill the track total, the disc total and the year when `TRACKTOTAL`, `DISCTOTAL` and `DATE` do not. They are written back as `TRACKTOTAL`, `DISCTOTAL` and `DATE`. When a file has both names with different values, both are kept until the property is changed.
- The vendor string, which identifies the encoder, is kept, even by [RemoveTags](cref:Meziantou.Framework.MediaTags.MediaFile.RemoveTags).
- `COMPILATION` is `1`, `true` or `yes`, or `0`, `false` or `no`. Another value is a custom field.
- The gains of an Opus file are the `R128_TRACK_GAIN` and `R128_ALBUM_GAIN` comments that [RFC 7845](https://www.rfc-editor.org/rfc/rfc7845#section-5.2.1) defines. Their reference is -23 LUFS, so [ReplayGain](cref:Meziantou.Framework.MediaTags.MediaTagInfo.ReplayGain) has 5 dB more. `REPLAYGAIN_TRACK_GAIN` and `REPLAYGAIN_ALBUM_GAIN` are read when these comments are missing, and writing replaces them, so a player that only reads the ReplayGain names finds no gain. A gain is rounded to 1/256 dB. One below -123 dB or above 132.99 dB does not fit, and keeps its ReplayGain name, as the peaks do.
- A custom field named like a gain that is set is not written to an Opus file. In OGG Vorbis and FLAC files, the `R128_` comments are custom fields.
- The duration of an OGG or Opus file is the one of all its chained streams, without the position its first sample starts at. It is `null` when it cannot be determined for one of them.
- A FLAC file that ends before the end of its metadata blocks is an error, not a file without tags.
- A comment whose value cannot be parsed, such as `TRACKNUMBER=A1`, is read into [CustomFields](cref:Meziantou.Framework.MediaTags.MediaTagInfo.CustomFields), so writing the tags back keeps it.
- Every comment is a property or a custom field, so these formats have no native fields.
- Multiplexed and chained OGG streams, such as a video stream next to the audio or several concatenated streams, are refused rather than rewritten.

## MP4, M4A, M4V and MOV

- Tags are iTunes-style metadata items, in audio and video files alike. The items this library does not read, such as the encoder or the gapless playback flag, are [native fields](03-ReadingTags.md#native-fields): they are kept when the tags are written, and [RemoveTags](cref:Meziantou.Framework.MediaTags.MediaFile.RemoveTags) removes them.
- A native item has a type of four Latin-1 characters and no flags. The type of an item a property represents (`©nam`, `trkn`, `covr`, `----`, `tvsh`…) or of a box of the movie structure (`moov`, `meta`, `stco`…) is refused.
- Text is UTF-8 or UTF-16. A freeform item (`----`) that is not text, such as a number, is a native field. A native freeform item that is text is refused: set a custom field instead.
- Pictures are JPEG, PNG, GIF or BMP images, and lose their type and description. The type is inferred from the image when the [MimeType](cref:Meziantou.Framework.MediaTags.MediaPicture.MimeType) is missing, and another type is refused with [InvalidTagData](cref:Meziantou.Framework.MediaTags.MediaTagError.InvalidTagData).
- The duration of an audio track takes its edit list into account.
- Writing the tags resizes the `moov` atom, which moves the atoms after it. The absolute file offsets that point at them are updated: the chunk offsets of the tracks (`stco`, `co64`), the offsets of the auxiliary information of their samples (`saio`), the locations of the images of an animated image (`iloc`), and in fragmented files, the base data offsets of the track fragments (`tfhd`) and the fragment positions of the random access index (`tfra`). A file with a segment index (`sidx`) before `moov` is refused with [MediaTagError.UnsupportedFormat](cref:Meziantou.Framework.MediaTags.MediaTagError.UnsupportedFormat) when its `moov` atom changes size.
- The video items are [MediaKind](cref:Meziantou.Framework.MediaTags.MediaTagInfo.MediaKind) (`stik`), [Description](cref:Meziantou.Framework.MediaTags.MediaTagInfo.Description) (`desc`), [LongDescription](cref:Meziantou.Framework.MediaTags.MediaTagInfo.LongDescription) (`ldes`), [TvShow](cref:Meziantou.Framework.MediaTags.MediaTagInfo.TvShow) (`tvsh`), [TvNetwork](cref:Meziantou.Framework.MediaTags.MediaTagInfo.TvNetwork) (`tvnn`), [TvEpisodeId](cref:Meziantou.Framework.MediaTags.MediaTagInfo.TvEpisodeId) (`tven`), [TvSeason](cref:Meziantou.Framework.MediaTags.MediaTagInfo.TvSeason) (`tvsn`) and [TvEpisode](cref:Meziantou.Framework.MediaTags.MediaTagInfo.TvEpisode) (`tves`). The video size is read from the header of the first video track.
- A date (`©day`) that does not start with a year is a native field, which is written until [Year](cref:Meziantou.Framework.MediaTags.MediaTagInfo.Year) is set.
- The metadata list based on keys that ffmpeg writes with `-movflags use_metadata_tags` is read: the common keys, such as `title`, `album_artist` or `com.apple.quicktime.title`, are properties, and the others are custom fields. A value that is not text or a number is a native `----` item. Writing stores them as iTunes-style items, without the keys.
- A file with the structure of an MP4 file and an image brand, such as AVIF or HEIC, is only recognized when it has a movie, as an animated image does.
- QuickTime files store the title, the artist, the album, the year, the comment, the genre, the composer, the copyright and the description as text records of the `udta` atom (`©nam`, `©ART`…). They are read when the metadata items do not set the field, and writing moves them to the metadata items. A record that holds the text in several languages, or in an encoding that is not supported, is kept as it is, and is not read.

## WAV and AIFF

- Tags are written as an embedded ID3v2 chunk, whose native fields are the ones of [MP3](#mp3).
- The texts of the `INFO` chunks are in the code page of the `CSET` chunk, or Latin-1 without one. Writing a file that uses an unsupported code page, or that has a tag chunk or text too large to be read (10 MB, or 256 MB for an ID3v2 tag), fails with [UnsupportedFormat](cref:Meziantou.Framework.MediaTags.MediaTagError.UnsupportedFormat). Removing the tags does not.
- The duration of an AIFF file is computed from its `COMM` chunk.
- Writing removes the existing `LIST`/`INFO` chunks of a WAV file and the `NAME`, `AUTH`, `ANNO`, `(c)` and `ISRC` chunks of an AIFF file: other programs would otherwise read them instead of the tag just written.
- The text of these chunks ends at its first null character.
- An AIFF file can have several annotations (`ANNO`). The first one is read as the comment when the ID3v2 tag has none. The others are kept when the tags are written, unless the [Comment](cref:Meziantou.Framework.MediaTags.MediaTagInfo.Comment) is empty.
- The other lists of a WAV file, such as the cue labels, are copied unchanged. A file whose `INFO` list has a text that cannot be read is refused with [CorruptFile](cref:Meziantou.Framework.MediaTags.MediaTagError.CorruptFile), as the text would be lost. Removing the tags does not fail.
- A WAV or AIFF file that ends with an incomplete chunk is read, but writing or removing its tags fails with [CorruptFile](cref:Meziantou.Framework.MediaTags.MediaTagError.CorruptFile), as the bytes of this chunk would be lost. Zeros after the last chunk are padding: they are not written back.

## Monkey's Audio, WavPack and Musepack

- Tags are an APEv2 tag at the end of the file. An APEv1 tag is read too, and written as APEv2. An ID3v1 tag that older taggers added is read for the fields the APE tag does not set; writing removes it, and the APE tags that taggers stacked, so their values are only in the new APE tag.
- Item keys are case-insensitive: `Title`, `Artist`, `Album`, `Album Artist`, `Year`, `Track` and `Disc` (as "number/total"), `Genre`, `Comment`, `Lyrics`, `Composer`, `Conductor`, `Copyright`, `ISRC`, `BPM`, `Compilation`, and the ReplayGain and MusicBrainz names of Vorbis comments. Text is UTF-8.
- An item can hold several values, separated by a null character. The first one is read, and the others are kept when the tags are written, unless the field is changed.
- A picture is a binary item named after its type, such as `Cover Art (Front)`, so there is one per type: writing two of the same type fails with [InvalidTagData](cref:Meziantou.Framework.MediaTags.MediaTagError.InvalidTagData). Its file name is the [Description](cref:Meziantou.Framework.MediaTags.MediaPicture.Description). The format stores no MIME type: it is read from the first bytes of the image (PNG, GIF, BMP, WebP), and is `image/jpeg` for another image.
- A custom field name, and the key of a native item, has 2 to 255 printable ASCII characters, and cannot be `ID3`, `TAG`, `OggS` or `MP+`; another one is refused. A custom field named like a field that is set is not written.
- The native fields are the binary items and the external links (flags 2 and 4, optionally with the read-only flag 1). A binary item named after a picture type is a picture. Items of the reserved type (flags 6) are not read, and writing removes them.
- The duration is read from the stream header. Musepack files of stream versions 7 and 8 are supported.

## ASF (WMA and WMV)

- The title, the artist, the copyright and the comment are stored in the content description object, as Windows Media Player expects. A value too long for it is stored as an attribute of the same name (`Title`, `Author`…).
- The other fields are attributes: `WM/AlbumTitle`, `WM/AlbumArtist`, `WM/Genre`, `WM/Year`, `WM/TrackNumber` (a 32-bit integer) and `TotalTracks`, `WM/PartOfSet` (the disc, as "number/total"), `WM/Composer`, `WM/Conductor`, `WM/Lyrics`, `WM/ISRC`, `WM/BeatsPerMinute`, `WM/IsCompilation`, `WM/Picture`, the ReplayGain names and `MusicBrainz/Track Id`… The 0-based `WM/Track` of older files, and the `date` attribute ffmpeg writes, are read too.
- Every text attribute that no property represents is a custom field, as is the rating of the content description, which is written back as a `Rating` attribute. A custom field named like a field that is set is not written. Names are UTF-16 text: when two custom field names are stored as the same text, because they differ only in unpaired surrogates (stored as U+FFFD) or in null characters at the end, the first field that has a value is written.
- A file can have several attributes of the same name, as an album with several artists does. The first value is read: the one of the content description object, then of the extended content description object, then of the metadata objects. The others are kept when the tags are written, unless the field is changed. The names read into the same property, such as `WM/Year` and `date`, count as the same name. The track total is read from `TotalTracks` or from a `WM/TrackNumber` text such as `3/12` or `/12`, whichever is first. An attribute with another total is kept like the other values.
- Every other attribute (byte arrays, numbers, booleans, GUIDs) is a [native field](03-ReadingTags.md#native-fields), and so is a number its property cannot hold, such as a `WM/Year` of 99999. It is kept when the property is set. The data type of a native field must not be text, and its data must have the size of its type. Native fields and pictures are written in the metadata library object, which every recent reader reads; the other attributes in the extended content description object, or in the metadata library object when they are larger than 64 KB.
- Attributes that describe a single stream or a single language are kept as they are, and are not read.
- The size of the file stored in the file properties object is updated. The data packets and the indexes are copied unchanged.

## ID3v2 tags in front of other formats

Some taggers add an ID3v2 tag at the start of a FLAC, OGG, MP4, WAV, AIFF, Monkey's Audio, WavPack or Musepack file. It is skipped when reading, and copied unchanged when writing.
