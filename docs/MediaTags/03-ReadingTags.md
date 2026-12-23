---
title: Reading tags
description: Read the fields, pictures, custom and native fields of an audio or video file or stream, detect its format, and handle files that cannot be read.
---

[MediaFile.ReadTags](cref:Meziantou.Framework.MediaTags.MediaFile.ReadTags) reads the tags of a file, or of a stream, into a [MediaTagInfo](cref:Meziantou.Framework.MediaTags.MediaTagInfo):

<!-- ref:../../tests/Meziantou.Framework.MediaTags.Tests/FlacTests.cs;region=MediaFile_ReadTags;format=md-fenced-code-block;dedent=true -->
```csharp
var result = MediaFile.ReadTags("TestFiles/basic.flac");
Assert.True(result.IsSuccess, $"{result.Error}: {result.ErrorMessage}");

var tags = result.Value;
Assert.Equal(MediaFormat.Flac, tags.Format);
Assert.True(tags.Duration > TimeSpan.Zero);
Assert.Equal("Test Title", tags.Title);
Assert.Equal("Test Artist", tags.Artist);
```
<!-- endref -->

## The fields

A field is `null` when the file does not have it.

| Property | Content |
| --- | --- |
| [Title](cref:Meziantou.Framework.MediaTags.MediaTagInfo.Title), `Artist`, [Album](cref:Meziantou.Framework.MediaTags.MediaTagInfo.Album), [AlbumArtist](cref:Meziantou.Framework.MediaTags.MediaTagInfo.AlbumArtist), [Genre](cref:Meziantou.Framework.MediaTags.MediaTagInfo.Genre) | Text. When the file stores several values, the first one. |
| [Year](cref:Meziantou.Framework.MediaTags.MediaTagInfo.Year) | The year of release, between 0 and 9999. When the file stores a full date, its year. |
| [TrackNumber](cref:Meziantou.Framework.MediaTags.MediaTagInfo.TrackNumber), [TrackTotal](cref:Meziantou.Framework.MediaTags.MediaTagInfo.TrackTotal), [DiscNumber](cref:Meziantou.Framework.MediaTags.MediaTagInfo.DiscNumber), [DiscTotal](cref:Meziantou.Framework.MediaTags.MediaTagInfo.DiscTotal) | The position of the track on its disc, and of the disc in its set. |
| [Comment](cref:Meziantou.Framework.MediaTags.MediaTagInfo.Comment), [Lyrics](cref:Meziantou.Framework.MediaTags.MediaTagInfo.Lyrics), [Composer](cref:Meziantou.Framework.MediaTags.MediaTagInfo.Composer), [Conductor](cref:Meziantou.Framework.MediaTags.MediaTagInfo.Conductor), [Copyright](cref:Meziantou.Framework.MediaTags.MediaTagInfo.Copyright) | Text. |
| [Isrc](cref:Meziantou.Framework.MediaTags.MediaTagInfo.Isrc) | The International Standard Recording Code of the track. |
| [Bpm](cref:Meziantou.Framework.MediaTags.MediaTagInfo.Bpm), [IsCompilation](cref:Meziantou.Framework.MediaTags.MediaTagInfo.IsCompilation) | The tempo, and whether the album is a compilation. |
| [Duration](cref:Meziantou.Framework.MediaTags.MediaTagInfo.Duration) | The duration of the audio, read from the audio stream or from a tag. |
| [Pictures](cref:Meziantou.Framework.MediaTags.MediaTagInfo.Pictures) | The embedded pictures, such as the album art. |
| [ReplayGain](cref:Meziantou.Framework.MediaTags.MediaTagInfo.ReplayGain) | The track and album gains, in dB relative to the -18 LUFS reference of ReplayGain, and peaks. |
| [MusicBrainzTrackId](cref:Meziantou.Framework.MediaTags.MediaTagInfo.MusicBrainzTrackId), [MusicBrainzArtistId](cref:Meziantou.Framework.MediaTags.MediaTagInfo.MusicBrainzArtistId), [MusicBrainzAlbumId](cref:Meziantou.Framework.MediaTags.MediaTagInfo.MusicBrainzAlbumId), [MusicBrainzReleaseGroupId](cref:Meziantou.Framework.MediaTags.MediaTagInfo.MusicBrainzReleaseGroupId) | MusicBrainz identifiers. The track is the recording. |
| [MediaKind](cref:Meziantou.Framework.MediaTags.MediaTagInfo.MediaKind), [Description](cref:Meziantou.Framework.MediaTags.MediaTagInfo.Description), [LongDescription](cref:Meziantou.Framework.MediaTags.MediaTagInfo.LongDescription) | The kind of media (music, movie, TV show…) and its descriptions. |
| [TvShow](cref:Meziantou.Framework.MediaTags.MediaTagInfo.TvShow), [TvNetwork](cref:Meziantou.Framework.MediaTags.MediaTagInfo.TvNetwork), [TvEpisodeId](cref:Meziantou.Framework.MediaTags.MediaTagInfo.TvEpisodeId), [TvSeason](cref:Meziantou.Framework.MediaTags.MediaTagInfo.TvSeason), [TvEpisode](cref:Meziantou.Framework.MediaTags.MediaTagInfo.TvEpisode) | The TV show an episode belongs to. |
| [VideoWidth](cref:Meziantou.Framework.MediaTags.MediaTagInfo.VideoWidth), [VideoHeight](cref:Meziantou.Framework.MediaTags.MediaTagInfo.VideoHeight) | The size of the video, read from the video stream. |
| [CustomFields](cref:Meziantou.Framework.MediaTags.MediaTagInfo.CustomFields) | The other text fields, by name. |
| [NativeFields](cref:Meziantou.Framework.MediaTags.MediaTagInfo.NativeFields) | The frames, items and attributes of the format that no other property represents. |
| [Format](cref:Meziantou.Framework.MediaTags.MediaTagInfo.Format) | The format of the file the tags were read from. |

Not every format stores every field; see [Format support](05-FormatSupport.md).

## Pictures

Each [MediaPicture](cref:Meziantou.Framework.MediaTags.MediaPicture) has its [Data](cref:Meziantou.Framework.MediaTags.MediaPicture.Data), its [MimeType](cref:Meziantou.Framework.MediaTags.MediaPicture.MimeType), an optional [Description](cref:Meziantou.Framework.MediaTags.MediaPicture.Description), and a [PictureType](cref:Meziantou.Framework.MediaTags.MediaPicture.PictureType) that tells what it shows: [FrontCover](cref:Meziantou.Framework.MediaTags.MediaPictureType.FrontCover), [BackCover](cref:Meziantou.Framework.MediaTags.MediaPictureType.BackCover), `Artist`… Files do not always set the type, so fall back to any picture when there is no front cover:

<!-- ref:../../tests/Meziantou.Framework.MediaTags.Tests/FlacTests.cs;region=MediaFile_ReadPictures;format=md-fenced-code-block;dedent=true -->
```csharp
var tags = MediaFile.ReadTags("TestFiles/with_art.flac").Value;

// Prefer the front cover, and fall back to any picture
var cover = tags.Pictures.FirstOrDefault(picture => picture.PictureType == MediaPictureType.FrontCover)
    ?? tags.Pictures.FirstOrDefault();
Assert.NotNull(cover);
Assert.Equal("image/png", cover.MimeType);
Assert.NotEmpty(cover.Data); // Save it with File.WriteAllBytes("cover.png", cover.Data)
```
<!-- endref -->

## Custom fields

[CustomFields](cref:Meziantou.Framework.MediaTags.MediaTagInfo.CustomFields) holds the text fields that have no property, such as a `MOOD` Vorbis comment, keyed by name with a case-insensitive comparison. It also holds a Vorbis comment, an APE item or an ASF text attribute whose value cannot be parsed, such as `TRACKNUMBER=A1`, so that writing the tags back keeps it. In an ID3v2 tag or an MP4 file, such a value is a [native field](#native-fields).

A text can hold several values, such as a `TXXX` frame or an APE item whose values are separated by a null character. The first one is read, for a custom field as for a property. The others are kept when the tags are written; see [Change some fields](04-WritingTags.md#change-some-fields).

## Video files

MP4, M4V and QuickTime MOV files, and WMV files, are read like audio files. The MP4 items of a movie or a TV show have their own properties, and the size of the video comes from the video stream:

<!-- ref:../../tests/Meziantou.Framework.MediaTags.Tests/Mp4Tests.cs;region=MediaFile_ReadVideoTags;format=md-fenced-code-block;dedent=true -->
```csharp
var tags = MediaFile.ReadTags("TestFiles/tv_show.m4v").Value;
Assert.Equal(MediaKind.TvShow, tags.MediaKind);
Assert.Equal("Test Show", tags.TvShow);
Assert.Equal(1, tags.TvSeason);
Assert.Equal(2, tags.TvEpisode);
Assert.Equal("Episode Title", tags.Title);

// Read from the video stream, never written
Assert.Equal(64, tags.VideoWidth);
Assert.Equal(48, tags.VideoHeight);
```
<!-- endref -->

[Duration](cref:Meziantou.Framework.MediaTags.MediaTagInfo.Duration), [VideoWidth](cref:Meziantou.Framework.MediaTags.MediaTagInfo.VideoWidth) and [VideoHeight](cref:Meziantou.Framework.MediaTags.MediaTagInfo.VideoHeight) describe the streams, not the tags: a write never changes them.

## Native fields

[NativeFields](cref:Meziantou.Framework.MediaTags.MediaTagInfo.NativeFields) holds what the other properties do not: the ID3v2 frames such as `PRIV`, ratings (`POPM`) or the publisher (`TPUB`), the MP4 items such as the encoder (`©too`), the binary APEv2 items, and the ASF attributes that are not text. It also holds the values that cannot be parsed into their property: the track number, the disc number, the date, the BPM and the compilation flag of an ID3v2 tag, such as a `TRCK` frame of `A1/12`, and the date (`©day`) of an MP4 file. Each [MediaNativeField](cref:Meziantou.Framework.MediaTags.MediaNativeField) has the [TagType](cref:Meziantou.Framework.MediaTags.MediaNativeField.TagType) it belongs to, its [Id](cref:Meziantou.Framework.MediaTags.MediaNativeField.Id), its [Data](cref:Meziantou.Framework.MediaTags.MediaNativeField.Data) as stored, and its [Flags](cref:Meziantou.Framework.MediaTags.MediaNativeField.Flags):

| [MediaTagType](cref:Meziantou.Framework.MediaTags.MediaTagType) | Id | Data | Flags |
| --- | --- | --- | --- |
| [Id3v2](cref:Meziantou.Framework.MediaTags.MediaTagType.Id3v2) | The ID3v2.4 frame identifier; ID3v2.3 frames are converted | The content of the frame | The ID3v2.4 frame flags |
| [Mp4](cref:Meziantou.Framework.MediaTags.MediaTagType.Mp4) | The type of the item | The content of the item: its `data` atoms, headers included | 0 |
| [Ape](cref:Meziantou.Framework.MediaTags.MediaTagType.Ape) | The key of the item | The value | Binary (2) or external link (4), and read-only (1) |
| [Asf](cref:Meziantou.Framework.MediaTags.MediaTagType.Asf) | The name of the attribute | The value; a boolean is a 32-bit 0 or 1 | The data type: byte array (1), boolean (2), 32-bit (3), 64-bit (4) or 16-bit (5) integer, GUID (6) |

Reading always sets the list, empty for a format that has none, such as FLAC, whose Vorbis comments are all [CustomFields](cref:Meziantou.Framework.MediaTags.MediaTagInfo.CustomFields). The list can be changed and written back:

<!-- ref:../../tests/Meziantou.Framework.MediaTags.Tests/ApeTests.cs;region=MediaFile_NativeFields;format=md-fenced-code-block;dedent=true -->
```csharp
var tags = MediaFile.ReadTags("TestFiles/basic.ape").Value;

// The items of the APE tag that no property represents
var privateData = tags.NativeFields!.Single(field => field.Id == "Private Data");
Assert.Equal(MediaTagType.Ape, privateData.TagType);

// Replace it with an external link
tags.NativeFields!.Remove(privateData);
tags.NativeFields.Add(new MediaNativeField { TagType = MediaTagType.Ape, Id = "Homepage", Data = "https://example.com"u8.ToArray(), Flags = 4 });

using var input = File.OpenRead("TestFiles/basic.ape");
using var output = new MemoryStream();
var result = MediaFile.WriteTags(input, output, tags, MediaFormat.MonkeysAudio);
Assert.True(result.IsSuccess, result.ErrorMessage);

output.Position = 0;
var written = MediaFile.ReadTags(output).Value;
Assert.Equal("Homepage", Assert.Single(written.NativeFields!).Id);
```
<!-- endref -->

See [Write the native fields](04-WritingTags.md#write-the-native-fields) for what writing does with them.

## Errors

[ReadTags](cref:Meziantou.Framework.MediaTags.MediaFile.ReadTags) returns the problems of the file in the result instead of throwing them:

<!-- ref:../../tests/Meziantou.Framework.MediaTags.Tests/FlacTests.cs;region=MediaFile_ReadErrors;format=md-fenced-code-block;dedent=true -->
```csharp
var result = MediaFile.ReadTags("TestFiles/cover.png");
Assert.False(result.IsSuccess);
Assert.Equal(MediaTagError.UnsupportedFormat, result.Error);
Assert.NotNull(result.ErrorMessage);

// Value throws when the operation failed
Assert.Throws<InvalidOperationException>(() => result.Value);

var missingFile = MediaFile.ReadTags("TestFiles/missing.mp3");
Assert.Equal(MediaTagError.IoError, missingFile.Error);
```
<!-- endref -->

| [MediaTagError](cref:Meziantou.Framework.MediaTags.MediaTagError) | Meaning |
| --- | --- |
| [UnsupportedFormat](cref:Meziantou.Framework.MediaTags.MediaTagError.UnsupportedFormat) | The format could not be detected, or is not one this library writes. |
| [CorruptFile](cref:Meziantou.Framework.MediaTags.MediaTagError.CorruptFile) | The structure of the file could not be parsed. |
| [UnexpectedEndOfStream](cref:Meziantou.Framework.MediaTags.MediaTagError.UnexpectedEndOfStream) | The stream ended before the data it declared. |
| [InvalidTagData](cref:Meziantou.Framework.MediaTags.MediaTagError.InvalidTagData) | The tags cannot be represented in the format of the file. |
| [EncodingError](cref:Meziantou.Framework.MediaTags.MediaTagError.EncodingError) | Text in the tag could not be decoded. |
| [IoError](cref:Meziantou.Framework.MediaTags.MediaTagError.IoError) | The file could not be read or written, or the stream cannot seek. |

[Value](cref:Meziantou.Framework.MediaTags.MediaTagResult{T}.Value) throws an `InvalidOperationException` when the operation failed. The methods still throw for invalid arguments, such as a `null` path, and let unexpected exceptions through rather than reporting a defect of the library as a corrupt file.

## Read a music library

Because problems are results, a loop over a folder needs no `try` block. [UnsupportedFormat](cref:Meziantou.Framework.MediaTags.MediaTagError.UnsupportedFormat) tells which files are not audio files:

<!-- ref:../../samples/Meziantou.Framework.MediaTags.Samples/ReadmeExamples.cs;region=MediaFile_ScanLibrary;format=md-fenced-code-block;dedent=true -->
```csharp
foreach (var path in Directory.EnumerateFiles("Music", "*", SearchOption.AllDirectories))
{
    var result = MediaFile.ReadTags(path);
    if (result.Error is MediaTagError.UnsupportedFormat)
        continue; // Not an audio file, such as a playlist or a cover image

    if (!result.IsSuccess)
    {
        Console.WriteLine($"{path}: {result.Error}: {result.ErrorMessage}");
        continue;
    }

    var tags = result.Value;
    Console.WriteLine($"{tags.Artist} - {tags.Album} - {tags.TrackNumber}. {tags.Title} ({tags.Duration})");
}
```
<!-- endref -->

## Detect the format

[MediaFile.DetectFormat](cref:Meziantou.Framework.MediaTags.MediaFile.DetectFormat) reads the first bytes of a file to recognize its format, and falls back to its extension when it does not know the content. It returns `null` for a file that is not a supported audio or video file:

<!-- ref:../../tests/Meziantou.Framework.MediaTags.Tests/FlacTests.cs;region=MediaFile_DetectFormat;format=md-fenced-code-block;dedent=true -->
```csharp
Assert.Equal(MediaFormat.OggOpus, MediaFile.DetectFormat("TestFiles/basic.opus"));
Assert.Null(MediaFile.DetectFormat("TestFiles/cover.png"));
```
<!-- endref -->

The extension is not used when the content is known not to be supported: an OGG file with a FLAC, Speex or Theora stream, an AAC file without a container (ADTS), a Matroska or AVI file, or an AVIF or HEIC image without a movie. So `DetectFormat` returns `null` for a Speex file named `voice.ogg`, and reading or writing its tags fails with [UnsupportedFormat](cref:Meziantou.Framework.MediaTags.MediaTagError.UnsupportedFormat). An MP3 file with other bytes before its first frame needs the `.mp3` extension to be recognized.

[ReadTags](cref:Meziantou.Framework.MediaTags.MediaFile.ReadTags) detects the format itself: call [DetectFormat](cref:Meziantou.Framework.MediaTags.MediaFile.DetectFormat) only when you need the format without the tags.

## Read from a stream

`ReadTags(Stream, MediaFormat?)` reads the tags of a stream from its current position, so it can read a file embedded in a larger stream. The stream must support seeking; otherwise the result is an [IoError](cref:Meziantou.Framework.MediaTags.MediaTagError.IoError). Pass the format when you know it, or `null` to detect it from the content. `DetectFormat(Stream)` restores the position of the stream.
