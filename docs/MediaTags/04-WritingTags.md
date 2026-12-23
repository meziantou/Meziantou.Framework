---
title: Writing tags
description: Change the tags of a file without losing the others, write a retagged copy to a stream, remove tags, and control the ID3 tags of MP3 files.
---

## Writing replaces the tags

[MediaFile.WriteTags](cref:Meziantou.Framework.MediaTags.MediaFile.WriteTags) does not merge: the [MediaTagInfo](cref:Meziantou.Framework.MediaTags.MediaTagInfo) you write becomes the whole tag, and a field left `null` is removed from the file:

<!-- ref:../../tests/Meziantou.Framework.MediaTags.Tests/FlacTests.cs;region=MediaFile_WriteReplacesTheTags;format=md-fenced-code-block;dedent=true -->
```csharp
using var input = File.OpenRead("TestFiles/basic.flac");
using var output = new MemoryStream();
var result = MediaFile.WriteTags(input, output, new MediaTagInfo { Title = "Only a title" }, MediaFormat.Flac);
Assert.True(result.IsSuccess, result.ErrorMessage);

output.Position = 0;
var written = MediaFile.ReadTags(output).Value;
Assert.Equal("Only a title", written.Title);
Assert.Null(written.Artist); // The file had an artist: it is removed
```
<!-- endref -->

So writing a new [MediaTagInfo](cref:Meziantou.Framework.MediaTags.MediaTagInfo) to a file deletes everything it does not set:

<!-- ref:../../samples/Meziantou.Framework.MediaTags.Samples/ReadmeExamples.cs;region=MediaFile_ReplaceTags;format=md-fenced-code-block;dedent=true -->
```csharp
// This deletes the artist, album, artwork and everything else the file had.
MediaFile.WriteTags("song.mp3", new MediaTagInfo { Title = "New Title" });
```
<!-- endref -->

## Change some fields

Read the tags first, change the fields, and write the same object back:

<!-- ref:../../samples/Meziantou.Framework.MediaTags.Samples/ReadmeExamples.cs;region=MediaFile_UpdateTags;format=md-fenced-code-block;dedent=true -->
```csharp
var read = MediaFile.ReadTags("song.mp3");
if (!read.IsSuccess)
    return;

var tags = read.Value;
tags.Title = "New Title";
tags.Year = 2026;

tags.Pictures.Clear();
tags.Pictures.Add(new MediaPicture
{
    PictureType = MediaPictureType.FrontCover,
    MimeType = "image/png",
    Description = "Album cover",
    Data = File.ReadAllBytes("cover.png"),
});

var writeResult = MediaFile.WriteTags("song.mp3", tags);
if (!writeResult.IsSuccess)
{
    Console.WriteLine($"{writeResult.Error}: {writeResult.ErrorMessage}");
}
```
<!-- endref -->

- [Pictures](cref:Meziantou.Framework.MediaTags.MediaTagInfo.Pictures) and [CustomFields](cref:Meziantou.Framework.MediaTags.MediaTagInfo.CustomFields) are collections: clear them, or add and remove items.
- The properties check their values: setting [Year](cref:Meziantou.Framework.MediaTags.MediaTagInfo.Year) outside 0 to 9999, or a negative track number, disc number or [Bpm](cref:Meziantou.Framework.MediaTags.MediaTagInfo.Bpm), throws an `ArgumentOutOfRangeException`.
- [Format](cref:Meziantou.Framework.MediaTags.MediaTagInfo.Format) is ignored when writing: the format comes from the file.
- A [Duration](cref:Meziantou.Framework.MediaTags.MediaTagInfo.Duration) the library computed from the audio is not written as a tag, so it cannot override the audio on a later read. A duration read from a tag, or one you set, is written by the formats that store it.
- [VideoWidth](cref:Meziantou.Framework.MediaTags.MediaTagInfo.VideoWidth) and [VideoHeight](cref:Meziantou.Framework.MediaTags.MediaTagInfo.VideoHeight) are never written: they describe the video stream.

Some values are richer than their property. Writing back the tags that were read keeps them, as long as the property that represents them is unchanged; changing the property, or setting it to `null`, replaces all of the value:

- The full date [Year](cref:Meziantou.Framework.MediaTags.MediaTagInfo.Year) is read from, such as `2024-07-26T14:30`. A date written to another type of tag is kept when it is an ISO 8601 date, and reduced to the year otherwise.
- The repeated Vorbis comments, such as the second `ARTIST` of a FLAC or OGG file, written to these formats.
- The other genres of an ID3v2 tag, written to an ID3v2 tag.
- The other values of a text of an ID3v2 or APE tag, separated by a null character, written to either of them. The other formats store the first value.
- The other attributes of the same name of an ASF file, such as the second `Author`, written to an ASF file.
- The other values, the locale and the data type of an MP4 item, and the items that repeat it, written to an MP4 file.
- The dimensions and the color depth of a picture read from a FLAC, OGG or Opus file, written to these formats, until its [Data](cref:Meziantou.Framework.MediaTags.MediaPicture.Data) is replaced.

These values belong to the object that was read: copying its properties to a new `MediaTagInfo` does not copy them.

## Write the native fields

[NativeFields](cref:Meziantou.Framework.MediaTags.MediaTagInfo.NativeFields) decides what happens to the frames, items and attributes no other property represents:

- `null`, the value of a new [MediaTagInfo](cref:Meziantou.Framework.MediaTags.MediaTagInfo), keeps the ones of the file. So writing a new [MediaTagInfo](cref:Meziantou.Framework.MediaTags.MediaTagInfo) replaces the common fields, and keeps the publisher, the sort names or the encoder the file had.
- A list, which reading always sets, replaces them: the fields of the [TagType](cref:Meziantou.Framework.MediaTags.MediaNativeField.TagType) the format writes are written, in order, and the fields of other tag types are ignored. Remove a field from the list to remove it from the file.

A value that cannot be parsed, such as the track `A1` of an ID3v2 tag or the date `Spring` of an MP4 file, is a native field too. It is written while its property is unchanged: setting the property replaces it. A part of the value can be in a property: the track `3/B` sets [TrackNumber](cref:Meziantou.Framework.MediaTags.MediaTagInfo.TrackNumber) to 3, so it is not written when `TrackNumber` is `null`.

A native field that a property represents, such as an ID3v2 `TIT2` frame or an MP4 `©nam` item, is refused with [InvalidTagData](cref:Meziantou.Framework.MediaTags.MediaTagError.InvalidTagData): set the property instead. So are an invalid identifier and flags the format cannot store; see [Format support](05-FormatSupport.md) for the rules of each format.

## A safe replacement

[WriteTags](cref:Meziantou.Framework.MediaTags.MediaFile.WriteTags) writes the new file next to the original, and replaces the original only once the new content has been written in full and flushed to disk. If anything fails, the original file is left as it was, and the result says why. The file keeps its permissions, and a symbolic link is written through to its target.

The new file is created in the folder of the original, so the program needs the right to create files there, not only to write the file.

## Write to a stream

`WriteTags(inputStream, outputStream, tags, format)` reads the original from one stream, from its current position, and writes the retagged file to another. The input stream must support seeking:

<!-- ref:../../tests/Meziantou.Framework.MediaTags.Tests/FlacTests.cs;region=MediaFile_WriteToStream;format=md-fenced-code-block;dedent=true -->
```csharp
var tags = MediaFile.ReadTags("TestFiles/basic.flac").Value;
tags.Title = "New Title";
tags.CustomFields["MOOD"] = "Calm";
tags.ReplayGain = new ReplayGainInfo { TrackGain = -6.5, TrackPeak = 0.98 };

using var input = File.OpenRead("TestFiles/basic.flac");
using var output = new MemoryStream(); // Such as File.Create("copy.flac")
var result = MediaFile.WriteTags(input, output, tags, MediaFormat.Flac);
Assert.True(result.IsSuccess, result.ErrorMessage);

output.Position = 0;
var written = MediaFile.ReadTags(output).Value;
Assert.Equal("New Title", written.Title);
Assert.Equal("Test Artist", written.Artist); // Kept, because the tags were read first
Assert.Equal("Calm", written.CustomFields["MOOD"]);
Assert.Equal(-6.5, written.ReplayGain?.TrackGain);
```
<!-- endref -->

When the result is a failure, discard what was written to the output stream: it is not a valid file.

## Remove the tags

[MediaFile.RemoveTags](cref:Meziantou.Framework.MediaTags.MediaFile.RemoveTags) removes every tag this library can write, including the native fields:

<!-- ref:../../samples/Meziantou.Framework.MediaTags.Samples/ReadmeExamples.cs;region=MediaFile_RemoveTags;format=md-fenced-code-block;dedent=true -->
```csharp
var result = MediaFile.RemoveTags("song.mp3");
if (!result.IsSuccess)
{
    Console.WriteLine($"{result.Error}: {result.ErrorMessage}");
}
```
<!-- endref -->

`RemoveTags(inputStream, outputStream, format)` does the same between two streams.

## Write options

[MediaTagWriteOptions](cref:Meziantou.Framework.MediaTags.MediaTagWriteOptions) controls the tags of MP3 files:

<!-- ref:../../samples/Meziantou.Framework.MediaTags.Samples/ReadmeExamples.cs;region=MediaFile_WriteOptions;format=md-fenced-code-block;dedent=true -->
```csharp
var tags = MediaFile.ReadTags("song.mp3").Value;
tags.Title = "A title longer than the 30 characters of an ID3v1 field";

var options = new MediaTagWriteOptions
{
    WriteId3v1Tag = false,  // Only write the ID3v2 tag
    Id3v2PaddingSize = 0,   // The smallest possible tag
};
MediaFile.WriteTags("song.mp3", tags, options);
```
<!-- endref -->

| Option | Default | Effect |
| --- | --- | --- |
| [WriteId3v1Tag](cref:Meziantou.Framework.MediaTags.MediaTagWriteOptions.WriteId3v1Tag) | `true` | Appends an ID3v1 tag to MP3 files, for players that read nothing else. ID3v1 stores at most 30 Latin-1 characters per field, so it truncates what the ID3v2 tag holds in full. |
| [Id3v2PaddingSize](cref:Meziantou.Framework.MediaTags.MediaTagWriteOptions.Id3v2PaddingSize) | `1024` | The number of empty bytes after the ID3v2 tag, so another tagger can grow it without rewriting the file. `0` gives the smallest tag; a negative value throws. |

## When writing fails

[WriteTags](cref:Meziantou.Framework.MediaTags.MediaFile.WriteTags) returns the same errors as [ReadTags](cref:Meziantou.Framework.MediaTags.MediaFile.ReadTags); see [Errors](03-ReadingTags.md#errors). [InvalidTagData](cref:Meziantou.Framework.MediaTags.MediaTagError.InvalidTagData) means the tags cannot be stored in the format of the file, such as a track number above 65535 in an MP4 file, a Vorbis custom field whose name contains `=` or a character that is not allowed in a comment name, or a native field a property represents.
