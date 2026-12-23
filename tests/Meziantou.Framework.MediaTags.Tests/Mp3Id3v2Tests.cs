#pragma warning disable CA5394 // The random inputs of the tests are not security sensitive
using System.Buffers.Binary;
using System.IO.Compression;
using Meziantou.Framework.MediaTags.Formats.Id3v2;
using Meziantou.Framework.MediaTags.Internals;

namespace Meziantou.Framework.MediaTags.Tests;

public sealed class Mp3Id3v2Tests
{
    private static string GetTestFilePath(string fileName) => Path.Combine("TestFiles", fileName);

    [Fact]
    public void ReadTags_BasicMp3()
    {
        var result = MediaFile.ReadTags(GetTestFilePath("basic.mp3"));
        Assert.True(result.IsSuccess);

        var tags = result.Value;
        Assert.Equal(MediaFormat.Mp3, tags.Format);
        Assert.Equal("Test Title", tags.Title);
        Assert.Equal("Test Artist", tags.Artist);
        Assert.Equal("Test Album", tags.Album);
        Assert.Equal(2024, tags.Year);
        Assert.Equal("Rock", tags.Genre);
        Assert.Equal(3, tags.TrackNumber);
    }

    [Fact]
    public void ReadTags_UnicodeMp3()
    {
        var result = MediaFile.ReadTags(GetTestFilePath("unicode.mp3"));
        Assert.True(result.IsSuccess);

        var tags = result.Value;
        Assert.Contains("日本語テスト", tags.Title);
    }

    [Fact]
    public void ReadTags_EmptyMp3()
    {
        var result = MediaFile.ReadTags(GetTestFilePath("empty.mp3"));
        Assert.True(result.IsSuccess);
    }

    [Fact]
    public void ReadTags_AllFieldsMp3()
    {
        var result = MediaFile.ReadTags(GetTestFilePath("all_fields.mp3"));
        Assert.True(result.IsSuccess);

        var tags = result.Value;
        Assert.Equal("All Fields Title", tags.Title);
        Assert.Equal("All Fields Artist", tags.Artist);
        Assert.Equal("All Fields Album", tags.Album);
        Assert.Equal("Electronic", tags.Genre);
        Assert.Equal(2023, tags.Year);
        Assert.Equal(5, tags.TrackNumber);
        Assert.Equal(12, tags.TrackTotal);
        Assert.Equal("All Fields Album Artist", tags.AlbumArtist);
        Assert.Equal(2, tags.DiscNumber);
        Assert.Equal(3, tags.DiscTotal);
        Assert.Equal("All Fields Composer", tags.Composer);
        Assert.Equal("All Fields Comment", tags.Comment);
    }

    [Fact]
    public void ReadTags_WithArt()
    {
        var result = MediaFile.ReadTags(GetTestFilePath("with_art.mp3"));
        Assert.True(result.IsSuccess);

        var tags = result.Value;
        Assert.Equal("Art Title", tags.Title);
        Assert.NotEmpty(tags.Pictures);
        Assert.NotEmpty(tags.Pictures[0].Data);
    }

    [Fact]
    public void ReadTags_LongValues()
    {
        var result = MediaFile.ReadTags(GetTestFilePath("long_values.mp3"));
        Assert.True(result.IsSuccess);

        var tags = result.Value;
        Assert.NotNull(tags.Title);
        Assert.HasCountGreaterThan(100, tags.Title); // Should be very long
    }

    [Fact]
    public void WriteTags_RoundTrip()
    {
        var tempFile = Path.GetTempFileName() + ".mp3";
        try
        {
            File.Copy(GetTestFilePath("basic.mp3"), tempFile, overwrite: true);

            var newTags = new MediaTagInfo
            {
                Title = "New Title",
                Artist = "New Artist",
                Album = "New Album",
                Year = 2025,
                Genre = "Jazz",
                TrackNumber = 7,
                TrackTotal = 15,
                Comment = "New Comment",
                Lyrics = "New Lyrics",
                Isrc = "USRC17607839",
            };

            var writeResult = MediaFile.WriteTags(tempFile, newTags);
            Assert.True(writeResult.IsSuccess);

            var readResult = MediaFile.ReadTags(tempFile);
            Assert.True(readResult.IsSuccess);

            var tags = readResult.Value;
            Assert.Equal("New Title", tags.Title);
            Assert.Equal("New Artist", tags.Artist);
            Assert.Equal("New Album", tags.Album);
            Assert.Equal(2025, tags.Year);
            Assert.Equal("Jazz", tags.Genre);
            Assert.Equal(7, tags.TrackNumber);
            Assert.Equal(15, tags.TrackTotal);
            Assert.Equal("New Comment", tags.Comment);
            Assert.Equal("New Lyrics", tags.Lyrics);
            Assert.Equal("USRC17607839", tags.Isrc);
        }
        finally
        {
            File.Delete(tempFile);
        }
    }

    [Fact]
    public void WriteTags_Unicode_RoundTrip()
    {
        var tempFile = Path.GetTempFileName() + ".mp3";
        try
        {
            File.Copy(GetTestFilePath("basic.mp3"), tempFile, overwrite: true);

            var newTags = new MediaTagInfo
            {
                Title = "日本語テスト",
                Artist = "Тест Артист",
                Album = "Tëst Àlbüm",
            };

            var writeResult = MediaFile.WriteTags(tempFile, newTags);
            Assert.True(writeResult.IsSuccess);

            var readResult = MediaFile.ReadTags(tempFile);
            Assert.True(readResult.IsSuccess);

            Assert.Equal("日本語テスト", readResult.Value.Title);
            Assert.Equal("Тест Артист", readResult.Value.Artist);
            Assert.Equal("Tëst Àlbüm", readResult.Value.Album);
        }
        finally
        {
            File.Delete(tempFile);
        }
    }

    [Fact]
    public void WriteTags_WithPicture_RoundTrip()
    {
        var tempFile = Path.GetTempFileName() + ".mp3";
        try
        {
            File.Copy(GetTestFilePath("basic.mp3"), tempFile, overwrite: true);

            var pictureData = File.ReadAllBytes(Path.Combine("TestFiles", "cover.png"));
            var newTags = new MediaTagInfo
            {
                Title = "With Picture",
            };
            newTags.Pictures.Add(new MediaPicture
            {
                PictureType = MediaPictureType.FrontCover,
                MimeType = "image/png",
                Description = "Cover",
                Data = pictureData,
            });

            var writeResult = MediaFile.WriteTags(tempFile, newTags);
            Assert.True(writeResult.IsSuccess);

            var readResult = MediaFile.ReadTags(tempFile);
            Assert.True(readResult.IsSuccess);

            Assert.Equal("With Picture", readResult.Value.Title);
            Assert.Single(readResult.Value.Pictures);
            Assert.Equal(MediaPictureType.FrontCover, readResult.Value.Pictures[0].PictureType);
            Assert.Equal("image/png", readResult.Value.Pictures[0].MimeType);
            Assert.Equal(pictureData, readResult.Value.Pictures[0].Data);
        }
        finally
        {
            File.Delete(tempFile);
        }
    }

    [Fact]
    public void ReadTags_FromStream()
    {
        using var stream = File.OpenRead(GetTestFilePath("basic.mp3"));
        var result = MediaFile.ReadTags(stream, MediaFormat.Mp3);
        Assert.True(result.IsSuccess);
        Assert.Equal("Test Title", result.Value.Title);
    }

    [Fact]
    public void ReadTags_CorruptData_ReturnsResult()
    {
        using var stream = new MemoryStream([0xFF, 0xFB, 0x00, 0x00]); // MP3 frame sync but truncated
        var result = MediaFile.ReadTags(stream, MediaFormat.Mp3);
        // Should succeed with empty tags (no valid ID3 found)
        Assert.True(result.IsSuccess);
    }

    [Fact]
    public void ReadTags_Mp3Frames_ComputesDuration()
    {
        const int FrameCount = 100;
        using var stream = new MemoryStream(CreateSyntheticMp3(FrameCount, includeId3v2Tag: true));

        var result = MediaFile.ReadTags(stream, MediaFormat.Mp3);
        Assert.True(result.IsSuccess);
        Assert.NotNull(result.Value.Duration);

        var expectedSeconds = FrameCount * (1152d / 44_100);
        Assert.InRange(result.Value.Duration.Value.TotalSeconds, expectedSeconds - 0.01, expectedSeconds + 0.01);
    }

    [Fact]
    public void ReadTags_Id3v2Tlen_ComputesDuration()
    {
        using var stream = new MemoryStream(CreateId3v24WithTextFrame("TLEN", "123456"));

        var result = MediaFile.ReadTags(stream, MediaFormat.Mp3);
        Assert.True(result.IsSuccess);
        Assert.NotNull(result.Value.Duration);
        Assert.Equal(TimeSpan.FromMilliseconds(123456), result.Value.Duration.Value);
    }

    [Fact]
    public void ReadTags_Id3v2TlenZero_IsUnknown()
    {
        // The writer does not write a zero duration, so reading one would change the duration on a read-modify-write
        var bytes = CreateId3v24WithTextFrame("TLEN", "0");

        var tags = ReadMp3(bytes);
        Assert.Null(tags.Duration);
        Assert.Null(ReadMp3(WriteMp3(bytes, tags)).Duration);
    }

    [Fact]
    public void ReadTags_Id3v1MagicInsideTheId3v2Tag_IsNotAnId3v1Tag()
    {
        // "TAG" starts 128 bytes before the end of the file, but inside the text of the ID3v2 tag
        var artist = "TAG" + new string('x', 120);
        byte[] audio = [1, 2, 3, 4, 5];
        byte[] bytes = [.. CreateId3v24WithTextFrame("TPE1", artist), .. audio];
        Assert.Equal("TAG"u8.ToArray(), bytes[^128..^125]);

        var tags = ReadMp3(bytes);
        Assert.Equal(artist, tags.Artist);
        Assert.Null(tags.Title);

        var written = WriteMp3(bytes, tags);
        Assert.Equal(artist, ReadMp3(written).Artist);

        using var input = new MemoryStream(bytes);
        using var output = new MemoryStream();
        Assert.True(MediaFile.RemoveTags(input, output, MediaFormat.Mp3).IsSuccess);
        Assert.Equal(audio, output.ToArray());
    }

    private static byte[] CreateSyntheticMp3(int frameCount, bool includeId3v2Tag)
    {
        const int Mpeg1Layer3FrameLength = 417;
        var id3v2HeaderLength = includeId3v2Tag ? 10 : 0;
        var data = new byte[id3v2HeaderLength + (frameCount * Mpeg1Layer3FrameLength)];

        if (includeId3v2Tag)
        {
            data[0] = (byte)'I';
            data[1] = (byte)'D';
            data[2] = (byte)'3';
            data[3] = 4; // ID3v2.4
            data[4] = 0; // Revision
            data[5] = 0; // Flags
            // Tag size is 0, so bytes 6..9 are already 0.
        }

        var offset = id3v2HeaderLength;
        for (var i = 0; i < frameCount; i++)
        {
            data[offset + 0] = 0xFF;
            data[offset + 1] = 0xFB;
            data[offset + 2] = 0x90;
            data[offset + 3] = 0x00;
            offset += Mpeg1Layer3FrameLength;
        }

        return data;
    }

    private static byte[] CreateId3v24WithTextFrame(string frameId, string value)
    {
        var textBytes = System.Text.Encoding.ASCII.GetBytes(value);
        var frameDataLength = 1 + textBytes.Length;
        var frameLength = 10 + frameDataLength;
        var tagLength = 10 + frameLength;
        var result = new byte[tagLength];

        // Tag header
        result[0] = (byte)'I';
        result[1] = (byte)'D';
        result[2] = (byte)'3';
        result[3] = 4; // Version 2.4
        result[4] = 0;
        result[5] = 0;
        WriteSynchsafeInteger(result.AsSpan(6, 4), frameLength);

        // Frame header
        result[10] = (byte)frameId[0];
        result[11] = (byte)frameId[1];
        result[12] = (byte)frameId[2];
        result[13] = (byte)frameId[3];
        WriteSynchsafeInteger(result.AsSpan(14, 4), frameDataLength);
        result[18] = 0; // Frame flags
        result[19] = 0;

        // Frame payload
        result[20] = 0; // ISO-8859-1 encoding
        textBytes.CopyTo(result.AsSpan(21));

        return result;
    }

    private static void WriteSynchsafeInteger(Span<byte> destination, int value)
    {
        destination[0] = (byte)((value >> 21) & 0x7F);
        destination[1] = (byte)((value >> 14) & 0x7F);
        destination[2] = (byte)((value >> 7) & 0x7F);
        destination[3] = (byte)(value & 0x7F);
    }

    [Fact]
    public void ReadTags_TagSizeBeyondEndOfStream_DoesNotAllocateTheDeclaredSize()
    {
        // An ID3v2 header and nothing else, declaring the largest tag a synchsafe integer can express (256 MB)
        var header = new byte[10];
        header[0] = (byte)'I';
        header[1] = (byte)'D';
        header[2] = (byte)'3';
        header[3] = 4;
        WriteSynchsafeInteger(header.AsSpan(6, 4), 0x0FFF_FFFF);

        using var stream = new MemoryStream(header);

        // Read once so the measured read is not paying for JIT and first-use initialization
        MediaFile.ReadTags(stream, MediaFormat.Mp3);

        // Thread-scoped, because GC.GetTotalAllocatedBytes also counts what the other threads of the process allocate
        var before = GC.GetAllocatedBytesForCurrentThread();
        var result = MediaFile.ReadTags(stream, MediaFormat.Mp3);
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.True(result.IsSuccess);
        Assert.Null(result.Value.Title);
        Assert.True(allocated < 1024 * 1024, $"Reading a {stream.Length} byte file allocated {allocated} bytes.");
    }

    [Fact]
    public void ReadTags_TagSizeMatchingTheStream_IsStillParsed()
    {
        var mp3 = CreateId3v24WithTextFrame("TIT2", "Bounded Title");

        using var stream = new MemoryStream(mp3);
        var result = MediaFile.ReadTags(stream, MediaFormat.Mp3);

        Assert.True(result.IsSuccess);
        Assert.Equal("Bounded Title", result.Value.Title);
    }

    [Fact]
    public void ReadTags_Utf16TextWithoutABom_KeepsTheFirstCharacter()
    {
        // The spec requires a BOM for encoding 0x01, but taggers do omit it. Skipping two bytes regardless
        // eats the first character of every title, artist and album in such a file.
        byte[] utf16LittleEndian = [0x48, 0x00, 0x65, 0x00, 0x6C, 0x00, 0x6C, 0x00, 0x6F, 0x00];
        var frame = new byte[1 + utf16LittleEndian.Length];
        frame[0] = 0x01;
        utf16LittleEndian.CopyTo(frame, 1);

        using var stream = new MemoryStream(BuildId3v24Tag(("TIT2", frame)));
        var result = MediaFile.ReadTags(stream, MediaFormat.Mp3);

        Assert.True(result.IsSuccess);
        Assert.Equal("Hello", result.Value.Title);
    }

    [Fact]
    public void ReadTags_Utf16TextWithABom_IsUnchanged()
    {
        byte[] withBom = [0xFF, 0xFE, 0x48, 0x00, 0x69, 0x00];
        var frame = new byte[1 + withBom.Length];
        frame[0] = 0x01;
        withBom.CopyTo(frame, 1);

        using var stream = new MemoryStream(BuildId3v24Tag(("TIT2", frame)));
        var result = MediaFile.ReadTags(stream, MediaFormat.Mp3);

        Assert.True(result.IsSuccess);
        Assert.Equal("Hi", result.Value.Title);
    }

    [Fact]
    public void ReadTags_Id3v22PictureFrame_ReadsThePicture()
    {
        // A v2.2 PIC frame stores a fixed 3-character image format, not the null-terminated MIME type of APIC.
        byte[] pictureData = [1, 2, 3, 4, 5, 6, 7, 8];
        var frame = new List<byte> { 0x00 };
        frame.AddRange("PNG"u8.ToArray());
        frame.Add((byte)MediaPictureType.FrontCover);
        frame.AddRange("desc"u8.ToArray());
        frame.Add(0x00);
        frame.AddRange(pictureData);

        using var stream = new MemoryStream(BuildId3v22Tag(("PIC", frame.ToArray())));
        var result = MediaFile.ReadTags(stream, MediaFormat.Mp3);

        Assert.True(result.IsSuccess);
        var picture = Assert.Single(result.Value.Pictures);
        Assert.Equal("image/png", picture.MimeType);
        Assert.Equal("desc", picture.Description);
        Assert.Equal(MediaPictureType.FrontCover, picture.PictureType);
        Assert.Equal(pictureData, picture.Data);
    }

    [Fact]
    public void WriteTags_TotalsWithoutNumbers_AreKept()
    {
        // The number and the total share one frame; writing the frame only when the number is set loses a
        // total that was supplied on its own.
        var tempFile = Path.GetTempFileName() + ".mp3";
        try
        {
            File.Copy(GetTestFilePath("basic.mp3"), tempFile, overwrite: true);

            Assert.True(MediaFile.WriteTags(tempFile, new MediaTagInfo { Title = "Title", TrackTotal = 12, DiscTotal = 3 }).IsSuccess);

            var tags = MediaFile.ReadTags(tempFile).Value;
            Assert.Null(tags.TrackNumber);
            Assert.Equal(12, tags.TrackTotal);
            Assert.Null(tags.DiscNumber);
            Assert.Equal(3, tags.DiscTotal);
        }
        finally
        {
            File.Delete(tempFile);
        }
    }

    [Fact]
    public void ReadTags_UnknownPositionThenPositionWithoutTotal_KeepsThePositionUnknown()
    {
        // The first frame gives the total and an unknown position, so the second one is read for the position. A 0
        // there is still an unknown position for the total of the first frame: the writer writes it as "0/12",
        // which reads back as no position.
        var bytes = BuildId3v24Tag(
            ("TRCK", TextBody("0/12")),
            ("TRCK", TextBody("0")),
            ("TPOS", TextBody("0/3")),
            ("TPOS", TextBody("0")));

        var tags = ReadMp3(bytes);
        Assert.Null(tags.TrackNumber);
        Assert.Equal(12, tags.TrackTotal);
        Assert.Null(tags.DiscNumber);
        Assert.Equal(3, tags.DiscTotal);

        var readBack = ReadMp3(WriteMp3(bytes, tags));
        Assert.Null(readBack.TrackNumber);
        Assert.Equal(12, readBack.TrackTotal);
        Assert.Null(readBack.DiscNumber);
        Assert.Equal(3, readBack.DiscTotal);
    }

    [Fact]
    public void RemoveTags_StackedId3v2Tags_RemovesThemAll()
    {
        // Some taggers prepend a new tag without removing the old one. Only the first is read, so removing it
        // alone would bring back the tags of the second.
        var source = File.ReadAllBytes(GetTestFilePath("basic.mp3"));
        Assert.Equal("Test Title", MediaFile.ReadTags(new MemoryStream(source), MediaFormat.Mp3).Value.Title);
        byte[] bytes = [.. "ID3"u8, 4, 0, 0, 0, 0, 0, 0, .. source];

        using var input = new MemoryStream(bytes);
        using var output = new MemoryStream();
        Assert.True(MediaFile.RemoveTags(input, output, MediaFormat.Mp3).IsSuccess);

        var written = output.ToArray();
        Assert.False(written.AsSpan().StartsWith("ID3"u8));
        Assert.Null(MediaFile.ReadTags(new MemoryStream(written), MediaFormat.Mp3).Value.Title);
    }

    [Fact]
    public void WriteTags_Duration_IsStoredInTheTag()
    {
        // Id3v2Reader parses TLEN, so not writing it drops an explicit duration on a read-modify-write.
        var tempFile = Path.GetTempFileName() + ".mp3";
        try
        {
            File.Copy(GetTestFilePath("basic.mp3"), tempFile, overwrite: true);

            var duration = TimeSpan.FromMilliseconds(123456);
            Assert.True(MediaFile.WriteTags(tempFile, new MediaTagInfo { Title = "Title", Duration = duration }).IsSuccess);

            Assert.Equal(duration, MediaFile.ReadTags(tempFile).Value.Duration);
        }
        finally
        {
            File.Delete(tempFile);
        }
    }

    [Fact]
    public void WriteTags_ReplayGainAndMusicBrainzAndCustomFields_RoundTrip()
    {
        var tempFile = Path.GetTempFileName() + ".mp3";
        try
        {
            File.Copy(GetTestFilePath("basic.mp3"), tempFile, overwrite: true);

            var tags = new MediaTagInfo
            {
                Title = "Title",
                ReplayGain = new ReplayGainInfo { TrackGain = -3.21, TrackPeak = 0.5, AlbumGain = -2.5, AlbumPeak = 0.75 },
                MusicBrainzTrackId = "track-id",
                MusicBrainzArtistId = "artist-id",
                MusicBrainzAlbumId = "album-id",
                MusicBrainzReleaseGroupId = "release-group-id",
            };
            tags.CustomFields["MY FIELD"] = "my value";

            Assert.True(MediaFile.WriteTags(tempFile, tags).IsSuccess);

            var read = MediaFile.ReadTags(tempFile).Value;
            Assert.Equal(-3.21, read.ReplayGain?.TrackGain);
            Assert.Equal(0.5, read.ReplayGain?.TrackPeak);
            Assert.Equal(-2.5, read.ReplayGain?.AlbumGain);
            Assert.Equal(0.75, read.ReplayGain?.AlbumPeak);
            Assert.Equal("track-id", read.MusicBrainzTrackId);
            Assert.Equal("artist-id", read.MusicBrainzArtistId);
            Assert.Equal("album-id", read.MusicBrainzAlbumId);
            Assert.Equal("release-group-id", read.MusicBrainzReleaseGroupId);
            Assert.Equal("my value", read.CustomFields["MY FIELD"]);
        }
        finally
        {
            File.Delete(tempFile);
        }
    }

    [Fact]
    public void ReadTags_ReplayGainWithACommaDecimalSeparator_IsParsed()
    {
        // Taggers running under a European locale write the value with a comma.
        var description = "REPLAYGAIN_TRACK_GAIN"u8.ToArray();
        var value = "-3,21 dB"u8.ToArray();
        var frame = new byte[1 + description.Length + 1 + value.Length];
        frame[0] = 0x03; // UTF-8
        description.CopyTo(frame, 1);
        frame[1 + description.Length] = 0;
        value.CopyTo(frame, 1 + description.Length + 1);

        using var stream = new MemoryStream(BuildId3v24Tag(("TXXX", frame)));
        var result = MediaFile.ReadTags(stream, MediaFormat.Mp3);

        Assert.True(result.IsSuccess);
        Assert.Equal(-3.21, result.Value.ReplayGain?.TrackGain);
    }

    [Fact]
    public void ReadTags_WithArt_MatchesTheCoverFile()
    {
        var result = MediaFile.ReadTags(GetTestFilePath("with_art.mp3"));
        Assert.True(result.IsSuccess);

        var picture = Assert.Single(result.Value.Pictures);
        Assert.Equal("image/png", picture.MimeType);
        Assert.Equal(File.ReadAllBytes(GetTestFilePath("cover.png")), picture.Data);
    }

    private static byte[] BuildId3v24Tag(params (string FrameId, byte[] Body)[] frames)
    {
        var frameBytes = new List<byte>();
        foreach (var (frameId, body) in frames)
        {
            frameBytes.AddRange(Encoding.ASCII.GetBytes(frameId));
            frameBytes.AddRange(EncodeSynchsafe(body.Length));
            frameBytes.AddRange([0, 0]);
            frameBytes.AddRange(body);
        }

        var tag = new List<byte> { (byte)'I', (byte)'D', (byte)'3', 4, 0, 0 };
        tag.AddRange(EncodeSynchsafe(frameBytes.Count));
        tag.AddRange(frameBytes);
        tag.AddRange([0xFF, 0xFB, 0x90, 0x00]); // A frame header so the file looks like MP3 audio
        return tag.ToArray();
    }

    private static byte[] BuildId3v22Tag(params (string FrameId, byte[] Body)[] frames)
    {
        var frameBytes = new List<byte>();
        foreach (var (frameId, body) in frames)
        {
            frameBytes.AddRange(Encoding.ASCII.GetBytes(frameId));
            frameBytes.AddRange([(byte)((body.Length >> 16) & 0xFF), (byte)((body.Length >> 8) & 0xFF), (byte)(body.Length & 0xFF)]);
            frameBytes.AddRange(body);
        }

        var tag = new List<byte> { (byte)'I', (byte)'D', (byte)'3', 2, 0, 0 };
        tag.AddRange(EncodeSynchsafe(frameBytes.Count));
        tag.AddRange(frameBytes);
        tag.AddRange([0xFF, 0xFB, 0x90, 0x00]);
        return tag.ToArray();
    }

    private static byte[] EncodeSynchsafe(int value)
        => [(byte)((value >> 21) & 0x7F), (byte)((value >> 14) & 0x7F), (byte)((value >> 7) & 0x7F), (byte)(value & 0x7F)];

    [Fact]
    public void ReadTags_ItunesCommentFramesBeforeTheComment_AreNotTheComment()
    {
        var bytes = BuildId3Tag(4, 0,
            ("COMM", 0, CommentBody("iTunNORM", " 00000A2B 00000B3C")),
            ("COMM", 0, CommentBody("", "The comment")));

        Assert.Equal("The comment", ReadMp3(bytes).Comment);
    }

    [Fact]
    public void ReadTags_OnlyItunesCommentFrames_HasNoComment()
    {
        var bytes = BuildId3Tag(4, 0,
            ("COMM", 0, CommentBody("iTunNORM", " 00000A2B 00000B3C")),
            ("COMM", 0, CommentBody("iTunSMPB", " 00000000 00000210")));

        Assert.Null(ReadMp3(bytes).Comment);
    }

    [Fact]
    public void ReadTags_V24FrameWithADataLengthIndicator_IsDecoded()
    {
        var text = TextBody("Title");
        var bytes = BuildId3Tag(4, 0, ("TIT2", 0x0001, [.. EncodeSynchsafe(text.Length), .. text]));

        Assert.Equal("Title", ReadMp3(bytes).Title);
    }

    [Fact]
    public void ReadTags_V24CompressedFrame_IsDecompressed()
    {
        var text = TextBody("Compressed title");
        var bytes = BuildId3Tag(4, 0, ("TIT2", 0x0009, [.. EncodeSynchsafe(text.Length), .. Compress(text)]));

        Assert.Equal("Compressed title", ReadMp3(bytes).Title);
    }

    [Fact]
    public void ReadTags_V23CompressedAndGroupedFrame_IsDecompressed()
    {
        var text = TextBody("Compressed title");
        byte[] decompressedSize = [(byte)(text.Length >> 24), (byte)(text.Length >> 16), (byte)(text.Length >> 8), (byte)text.Length];
        var bytes = BuildId3Tag(3, 0, ("TIT2", 0x00A0, [.. decompressedSize, 1, .. Compress(text)]));

        Assert.Equal("Compressed title", ReadMp3(bytes).Title);
    }

    [Fact]
    public void ReadTags_CompressedFrameWithAPresetDictionary_IsIgnored()
    {
        // A zlib header with the FDICT flag and a dictionary identifier: zlib cannot inflate it without the dictionary
        byte[] compressed = [0x78, 0xBB, 0, 0, 0, 1, .. TextBody("Compressed title")];
        byte[] storedData = [.. EncodeSynchsafe(16), .. compressed];
        var bytes = BuildId3Tag(4, 0,
            ("TIT2", 0x0009, storedData),
            ("PRIV", 0x0009, storedData),
            ("TPUB", 0x4009, storedData),
            ("COMM", 0x0009, storedData),
            ("TPE1", 0, TextBody("Artist")));

        var tags = ReadMp3(bytes);
        Assert.Null(tags.Title);
        Assert.Equal("Artist", tags.Artist);

        // A frame that no property represents is kept as stored, unless it is a comment or has the tag alter preservation flag
        Assert.Null(tags.Comment);
        var field = Assert.Single(tags.NativeFields!);
        Assert.Equal("PRIV", field.Id);
        Assert.Equal(0x0009, field.Flags);
        Assert.Equal(storedData, field.Data);
    }

    [Fact]
    public void ReadTags_EncryptedFrame_IsIgnored()
    {
        var bytes = BuildId3Tag(4, 0,
            ("TIT2", 0x0004, [0x80, .. "not decryptable"u8]),
            ("TPE1", 0, TextBody("Artist")));

        var tags = ReadMp3(bytes);
        Assert.Null(tags.Title);
        Assert.Equal("Artist", tags.Artist);
    }

    [Fact]
    public void ReadTags_V24UnsynchronisedTag_ReadsTheFramesAfterAnFFByte()
    {
        // In ID3v2.4 the frame size counts the unsynchronised bytes. Undoing the unsynchronisation over the
        // whole tag first shortens the frame and misplaces every frame after it.
        var bytes = BuildId3Tag(4, 0x80,
            ("TIT2", 0x0002, [0, 0xFF, 0x00, (byte)'A']), // Latin-1 "ÿA", unsynchronised
            ("TPE1", 0x0002, TextBody("Artist")));

        var tags = ReadMp3(bytes);
        Assert.Equal("ÿA", tags.Title);
        Assert.Equal("Artist", tags.Artist);
    }

    [Fact]
    public void WriteTags_KeepsTheFramesItDoesNotRead()
    {
        var bytes = BuildId3Tag(4, 0,
            ("TIT2", 0, TextBody("Title")),
            ("TPUB", 0, TextBody("Label")),
            ("PRIV", 0, [.. "owner"u8, 0, 1, 2, 3]),
            ("COMM", 0, CommentBody("iTunNORM", " 00000A2B")),
            ("COMM", 0, CommentBody("", "The comment")));

        var tags = ReadMp3(bytes);
        tags.Title = "New title";
        var written = WriteMp3(bytes, tags);

        var frames = ReadFrameIds(written);
        Assert.Contains("TPUB", frames);
        Assert.Contains("PRIV", frames);
        Assert.Equal(2, frames.Count(id => id == "COMM"));

        var reread = ReadMp3(written);
        Assert.Equal("New title", reread.Title);
        Assert.Equal("The comment", reread.Comment);
        Assert.True(written.AsSpan().IndexOf("iTunNORM"u8) >= 0);
    }

    [Fact]
    public void WriteTags_V23Tag_ConvertsTheFramesItKeeps()
    {
        var bytes = BuildId3Tag(3, 0,
            ("TYER", 0, TextBody("2020")),
            ("TORY", 0, TextBody("1999")),
            ("TPUB", 0, TextBody("Label")),
            ("TENC", 0x8000, TextBody("Encoder"))); // Tag alter preservation: discard when the tag changes

        var written = WriteMp3(bytes, ReadMp3(bytes));

        var frames = ReadFrameIds(written);
        Assert.Contains("TDRC", frames);
        Assert.Contains("TDOR", frames);
        Assert.Contains("TPUB", frames);
        Assert.DoesNotContain("TYER", frames);
        Assert.DoesNotContain("TORY", frames);
        Assert.DoesNotContain("TENC", frames);
        Assert.Equal(2020, ReadMp3(written).Year);
    }

    [Fact]
    public void ReadTags_ExposesTheFramesItDoesNotRead_AsNativeFields()
    {
        var bytes = BuildId3Tag(3, 0,
            ("TIT2", 0, TextBody("Title")),
            ("TORY", 0, TextBody("1999")),
            ("PRIV", 0x2000, [.. "owner"u8, 0, 1, 2, 3]), // ID3v2.3 read-only flag
            ("COMM", 0, CommentBody("iTunNORM", " 00000A2B")),
            ("TENC", 0x8000, TextBody("Encoder"))); // Tag alter preservation: not kept

        var tags = ReadMp3(bytes);

        Assert.Equal("Title", tags.Title);
        Assert.Equal(["TDOR", "PRIV", "COMM"], tags.NativeFields!.Select(field => field.Id));
        Assert.All(tags.NativeFields!, field => Assert.Equal(MediaTagType.Id3v2, field.TagType));
        Assert.Equal(TextBody("1999"), tags.NativeFields![0].Data);
        Assert.Equal([.. "owner"u8, 0, 1, 2, 3], tags.NativeFields[1].Data);
        Assert.Equal(0x1000, tags.NativeFields[1].Flags); // The ID3v2.4 read-only flag
    }

    [Fact]
    public void WriteTags_NativeFields_ReplaceTheFramesOfTheFile()
    {
        var bytes = BuildId3Tag(4, 0,
            ("TIT2", 0, TextBody("Title")),
            ("TPUB", 0, TextBody("Label")),
            ("PRIV", 0, [.. "owner"u8, 0, 1, 2, 3]));

        var tags = ReadMp3(bytes);
        tags.NativeFields!.RemoveAt(tags.NativeFields.ToList().FindIndex(field => field.Id == "PRIV"));
        tags.NativeFields.Add(new MediaNativeField { TagType = MediaTagType.Id3v2, Id = "UFID", Data = [.. "http://example.com"u8, 0, .. "id"u8] });
        var written = WriteMp3(bytes, tags);

        var frames = ReadFrameIds(written);
        Assert.Contains("TPUB", frames);
        Assert.Contains("UFID", frames);
        Assert.DoesNotContain("PRIV", frames);
        Assert.Equal(["TPUB", "UFID"], ReadMp3(written).NativeFields!.Select(field => field.Id));
    }

    [Theory]
    [InlineData(3)]
    [InlineData(4)]
    public void ReadTags_MusicBrainzUniqueFileIdentifier_IsTheRecordingId(byte version)
    {
        var bytes = BuildId3Tag(version, 0,
            ("TXXX", 0, [3, .. "MusicBrainz Track Id"u8, 0, .. "text-id"u8]),
            ("UFID", 0, UniqueFileIdentifierBody("http://example.com", "other")),
            ("UFID", 0, UniqueFileIdentifierBody("http://musicbrainz.org", "file-id")));

        // The UFID frame wins over the TXXX frame
        var tags = ReadMp3(bytes);
        Assert.Equal("file-id", tags.MusicBrainzTrackId);
        Assert.Empty(tags.CustomFields);
        Assert.Equal(UniqueFileIdentifierBody("http://example.com", "other"), Assert.Single(tags.NativeFields!).Data);

        tags.Title = "Title";
        Assert.Equal(["file-id"], ReadRecordingIds(WriteMp3(bytes, tags)));
    }

    [Fact]
    public void ReadTags_V22MusicBrainzUniqueFileIdentifier_IsTheRecordingId()
    {
        var bytes = BuildId3v22Tag(("UFI", UniqueFileIdentifierBody("http://musicbrainz.org", "file-id\0")));

        Assert.Equal("file-id", ReadMp3(bytes).MusicBrainzTrackId);
    }

    [Theory]
    [InlineData("new-id")]
    [InlineData("\u00E9")] // Not ASCII, so it is stored in a TXXX frame
    [InlineData("0123456789012345678901234567890123456789012345678901234567890123456789")] // Longer than the 64 bytes of a UFID frame
    [InlineData("")]
    [InlineData(null)]
    public void WriteTags_ChangedMusicBrainzTrackId_ReplacesTheUniqueFileIdentifier(string? id)
    {
        var bytes = BuildId3Tag(4, 0,
            ("UFID", 0, UniqueFileIdentifierBody("http://musicbrainz.org", "old-id")),
            ("TXXX", 0, [3, .. "MusicBrainz Track Id"u8, 0, .. "old-id"u8]),
            ("UFID", 0, UniqueFileIdentifierBody("http://example.com", "other")));

        var tags = ReadMp3(bytes);
        tags.MusicBrainzTrackId = id;
        var written = WriteMp3(bytes, tags);
        Assert.Equal(id is null ? [] : [id], ReadRecordingIds(written));
        Assert.Equal(id, ReadMp3(written).MusicBrainzTrackId);
        Assert.Contains("http://example.com\0other", ReadFrameBodies(written, "UFID").Select(Encoding.UTF8.GetString));

        // Tags that were not read from the file replace the identifier too
        written = WriteMp3(bytes, new MediaTagInfo { MusicBrainzTrackId = id });
        Assert.Equal(id is null ? [] : [id], ReadRecordingIds(written));
        Assert.Contains("http://example.com\0other", ReadFrameBodies(written, "UFID").Select(Encoding.UTF8.GetString));
    }

    [Fact]
    public void WriteTags_MusicBrainzUniqueFileIdentifierThatIsNotText_IsKeptUntilTheIdIsSet()
    {
        byte[] body = [.. "http://musicbrainz.org"u8, 0, 1, 2, 3];
        var bytes = BuildId3Tag(4, 0, ("UFID", 0, body));

        var tags = ReadMp3(bytes);
        Assert.Null(tags.MusicBrainzTrackId);
        Assert.Equal(body, Assert.Single(tags.NativeFields!).Data);
        Assert.Equal([body], ReadFrameBodies(WriteMp3(bytes, tags), "UFID"));

        tags.MusicBrainzTrackId = "new-id";
        Assert.Equal([UniqueFileIdentifierBody("http://musicbrainz.org", "new-id")], ReadFrameBodies(WriteMp3(bytes, tags), "UFID"));
    }

    [Fact]
    public void WriteTags_NativeMusicBrainzUniqueFileIdentifier_IsRefused()
    {
        var tags = new MediaTagInfo { NativeFields = [new MediaNativeField { TagType = MediaTagType.Id3v2, Id = "UFID", Data = UniqueFileIdentifierBody("http://musicbrainz.org", "id") }] };

        using var output = new MemoryStream();
        var result = MediaFile.WriteTags(new MemoryStream(File.ReadAllBytes(GetTestFilePath("basic.mp3")), writable: false), output, tags, MediaFormat.Mp3);

        Assert.False(result.IsSuccess);
        Assert.Equal(MediaTagError.InvalidTagData, result.Error);
    }

    [Theory]
    [InlineData(0x0040)] // Group identifier
    [InlineData(0x0001)] // Data length indicator
    [InlineData(0x0002)] // Unsynchronisation
    [InlineData(0x0009)] // Compression and data length indicator
    [InlineData(0x0041)]
    public void WriteTags_NativeMusicBrainzUniqueFileIdentifierWithFormatFlags_IsDecoded(int flags)
    {
        // The identifier is text, so it is the property
        var tags = new MediaTagInfo { NativeFields = [CreateField("old-id")] };
        foreach (var id in (string?[])[null, "new-id"])
        {
            tags.MusicBrainzTrackId = id;
            var result = MediaFile.WriteTags(new MemoryStream([]), new MemoryStream(), tags, MediaFormat.Mp3);
            Assert.False(result.IsSuccess);
            Assert.Equal(MediaTagError.InvalidTagData, result.Error);
        }

        // An identifier that is not text is a native field, which the property replaces
        tags = new MediaTagInfo { NativeFields = [CreateField("\u0001")] };
        Assert.Single(ReadFrameBodies(WriteMp3([], tags), "UFID"));
        tags.MusicBrainzTrackId = "new-id";
        Assert.Equal([UniqueFileIdentifierBody("http://musicbrainz.org", "new-id")], ReadFrameBodies(WriteMp3([], tags), "UFID"));

        MediaNativeField CreateField(string id)
        {
            var body = UniqueFileIdentifierBody("http://musicbrainz.org", id);
            byte[] prefix = [.. (flags & 0x0040) is 0 ? (byte[])[] : [1], .. (flags & 0x0001) is 0 ? (byte[])[] : [0, 0, 0, (byte)body.Length]];
            if ((flags & 0x0008) is not 0)
            {
                using var stream = new MemoryStream();
                using (var zlib = new System.IO.Compression.ZLibStream(stream, System.IO.Compression.CompressionMode.Compress))
                {
                    zlib.Write(body);
                }

                body = stream.ToArray();
            }

            return new MediaNativeField { TagType = MediaTagType.Id3v2, Id = "UFID", Flags = flags, Data = [.. prefix, .. body] };
        }
    }

    private static byte[] UniqueFileIdentifierBody(string owner, string id) => [.. Encoding.ASCII.GetBytes(owner), 0, .. Encoding.ASCII.GetBytes(id)];

    private static List<byte[]> ReadFrameBodies(byte[] tag, string frameId)
    {
        using var stream = new MemoryStream(tag);
        Assert.True(Id3v2Reader.TryReadFrames(stream, out _, out var frames));
        return [.. frames.Where(frame => frame.Id == frameId).Select(frame => frame.Payload!.Value.ToArray())];
    }

    /// <summary>Reads the MusicBrainz recording ID of every frame that can hold it.</summary>
    private static List<string> ReadRecordingIds(byte[] tag) =>
    [
        .. ReadFrameBodies(tag, "UFID").Select(Encoding.UTF8.GetString).Where(body => body.StartsWith("http://musicbrainz.org\0", StringComparison.Ordinal)).Select(body => body[(body.IndexOf('\0', StringComparison.Ordinal) + 1)..]),
        .. ReadFrameBodies(tag, "TXXX").Select(body => Encoding.UTF8.GetString(body, 1, body.Length - 1)).Where(body => body.StartsWith("MusicBrainz Track Id\0", StringComparison.Ordinal)).Select(body => body[(body.IndexOf('\0', StringComparison.Ordinal) + 1)..]),
    ];

    [Theory]
    [InlineData("TIT2", 0)]
    [InlineData("TXXX", 0)]
    [InlineData("tpub", 0)]
    [InlineData("TPB", 0)]
    [InlineData("TPUB", 0x4000)]
    [InlineData("TPUB", 0x10000)]
    [InlineData("COMM", 0)]
    public void WriteTags_InvalidNativeField_IsRefused(string frameId, int flags)
    {
        var tags = new MediaTagInfo { NativeFields = [new MediaNativeField { TagType = MediaTagType.Id3v2, Id = frameId, Data = CommentBody("", "text"), Flags = flags }] };

        using var output = new MemoryStream();
        var result = MediaFile.WriteTags(new MemoryStream(File.ReadAllBytes(GetTestFilePath("basic.mp3")), writable: false), output, tags, MediaFormat.Mp3);

        Assert.False(result.IsSuccess);
        Assert.Equal(MediaTagError.InvalidTagData, result.Error);
    }

    [Fact]
    public void RemoveTags_AlsoRemovesTheFramesItDoesNotRead()
    {
        var bytes = BuildId3Tag(4, 0, ("TPUB", 0, TextBody("Label")));
        using var input = new MemoryStream(bytes);
        using var output = new MemoryStream();

        Assert.True(MediaFile.RemoveTags(input, output, MediaFormat.Mp3).IsSuccess);

        Assert.False(output.ToArray().AsSpan().StartsWith("ID3"u8));
    }

    [Fact]
    public void WriteTags_DurationComputedFromTheAudio_IsNotStoredInTheTag()
    {
        // The duration of an MP3 without TLEN is estimated from the audio. Stored as TLEN, the estimate would
        // take precedence over the audio on every later read.
        var bytes = CreateSyntheticMp3(100, includeId3v2Tag: true);
        var tags = ReadMp3(bytes);
        Assert.NotNull(tags.Duration);

        var written = WriteMp3(bytes, tags);

        Assert.DoesNotContain("TLEN", ReadFrameIds(written));
        Assert.Equal(tags.Duration, ReadMp3(written).Duration);
    }

    [Fact]
    public void ReadTags_StackedId3v2Tags_ComputesTheDurationFromTheAudioAfterThem()
    {
        // The second tag holds bytes that look like a 32 kbps frame header. A write removes both tags, so the audio
        // starts after them when reading too.
        var audio = CreateSyntheticMp3(100, includeId3v2Tag: false);
        var expected = ReadMp3(audio).Duration;
        Assert.NotNull(expected);
        var secondTag = BuildId3Tag(4, 0, ("PRIV", 0, [0, 0xFF, 0xFB, 0x10, 0x00]))[..^4];
        byte[] bytes = [.. "ID3"u8, 4, 0, 0, 0, 0, 0, 0, .. secondTag, .. audio];

        var tags = ReadMp3(bytes);
        Assert.Equal(expected, tags.Duration);
        Assert.Equal(expected, ReadMp3(WriteMp3(bytes, tags)).Duration);
    }

    [Fact]
    public void RemoveTags_StackedId3v1Tags_RemovesThemAll()
    {
        // Some taggers append a new ID3v1 tag without removing the old one. Only the last is read, so removing it
        // alone would bring back the tags of the previous one, and shorten the audio by the size of a tag.
        var audio = CreateSyntheticMp3(100, includeId3v2Tag: false);
        var expected = ReadMp3(audio).Duration;
        Assert.NotNull(expected);
        byte[] bytes = [.. audio, .. Formats.Id3v1.Id3v1Writer.BuildTag(new MediaTagInfo { Title = "Old" }), .. Formats.Id3v1.Id3v1Writer.BuildTag(new MediaTagInfo { Title = "New" })];

        var tags = ReadMp3(bytes);
        Assert.Equal("New", tags.Title);
        Assert.Equal(expected, tags.Duration);

        using var input = new MemoryStream(bytes);
        using var output = new MemoryStream();
        Assert.True(MediaFile.RemoveTags(input, output, MediaFormat.Mp3).IsSuccess);

        var written = output.ToArray();
        Assert.Equal(audio, written);
        Assert.Null(ReadMp3(written).Title);
        Assert.Equal(expected, ReadMp3(written).Duration);
    }

    private static MediaTagInfo ReadMp3(byte[] bytes)
    {
        using var stream = new MemoryStream(bytes);
        var result = MediaFile.ReadTags(stream, MediaFormat.Mp3);
        Assert.True(result.IsSuccess, result.ErrorMessage);
        return result.Value;
    }

    private static byte[] WriteMp3(byte[] bytes, MediaTagInfo tags)
    {
        using var input = new MemoryStream(bytes);
        using var output = new MemoryStream();
        var result = MediaFile.WriteTags(input, output, tags, MediaFormat.Mp3);
        Assert.True(result.IsSuccess, result.ErrorMessage);
        return output.ToArray();
    }

    internal static List<string> ReadFrameIds(byte[] tag)
    {
        using var stream = new MemoryStream(tag);
        Assert.True(Id3v2Reader.TryReadFrames(stream, out _, out var frames));
        return frames.ConvertAll(frame => frame.Id);
    }

    /// <summary>Builds an ID3v2.3 or ID3v2.4 tag whose frames carry the given flags, followed by an MP3 frame header.</summary>
    internal static byte[] BuildId3Tag(byte version, byte tagFlags, params (string FrameId, ushort Flags, byte[] Body)[] frames)
    {
        var frameBytes = new List<byte>();
        foreach (var (frameId, flags, body) in frames)
        {
            frameBytes.AddRange(Encoding.ASCII.GetBytes(frameId));
            frameBytes.AddRange(version == 4
                ? EncodeSynchsafe(body.Length)
                : [(byte)(body.Length >> 24), (byte)(body.Length >> 16), (byte)(body.Length >> 8), (byte)body.Length]);
            frameBytes.AddRange([(byte)(flags >> 8), (byte)flags]);
            frameBytes.AddRange(body);
        }

        var tag = new List<byte> { (byte)'I', (byte)'D', (byte)'3', version, 0, tagFlags };
        tag.AddRange(EncodeSynchsafe(frameBytes.Count));
        tag.AddRange(frameBytes);
        tag.AddRange([0xFF, 0xFB, 0x90, 0x00]); // A frame header so the file looks like MP3 audio
        return tag.ToArray();
    }

    internal static byte[] TextBody(string value) => [3, .. Encoding.UTF8.GetBytes(value)];

    private static byte[] CommentBody(string description, string text)
        => [3, (byte)'e', (byte)'n', (byte)'g', .. Encoding.UTF8.GetBytes(description), 0, .. Encoding.UTF8.GetBytes(text)];

    private static byte[] Compress(byte[] data)
    {
        using var output = new MemoryStream();
        using (var zlib = new ZLibStream(output, CompressionLevel.Optimal, leaveOpen: true))
        {
            zlib.Write(data);
        }

        return output.ToArray();
    }

    [Theory]
    [InlineData("(12)")]
    [InlineData("(12)Rock")]
    [InlineData("((12)")]
    [InlineData("(")]
    public void WriteTags_GenreStartingWithParenthesis_RoundTrips(string genre)
    {
        // "(12)" is a reference to an ID3v1 genre in ID3v2.3, but a text in ID3v2.4, which has no escape
        using var output = new MemoryStream();
        var result = MediaFile.WriteTags(new MemoryStream(File.ReadAllBytes(GetTestFilePath("basic.mp3")), writable: false), output, new MediaTagInfo { Genre = genre }, MediaFormat.Mp3);
        Assert.True(result.IsSuccess);

        output.Position = 0;
        Assert.Equal(genre, MediaFile.ReadTags(output, MediaFormat.Mp3).Value.Genre);
    }

    [Fact]
    public void ReadTags_GenreWithEscapedParenthesis()
    {
        byte[] frame = [Id3v2TextEncoding.Latin1, .. "((12)"u8];
        using var stream = new MemoryStream(BuildId3Tag(3, 0, ("TCON", 0, frame)));

        Assert.Equal("(12)", MediaFile.ReadTags(stream, MediaFormat.Mp3).Value.Genre);
    }

    [Theory]
    [InlineData("image/\0png", "Description")]
    [InlineData("image/png", "Desc\0ription")]
    public void WriteTags_PictureWithNullInMimeTypeOrDescription_IsRefused(string mimeType, string description)
    {
        // Both end at a null character, so one inside them would shift the rest of the frame into the picture data
        var tags = new MediaTagInfo();
        tags.Pictures.Add(new MediaPicture { PictureType = MediaPictureType.FrontCover, MimeType = mimeType, Description = description, Data = [1, 2, 3] });

        using var output = new MemoryStream();
        var result = MediaFile.WriteTags(new MemoryStream(File.ReadAllBytes(GetTestFilePath("basic.mp3")), writable: false), output, tags, MediaFormat.Mp3);

        Assert.False(result.IsSuccess);
        Assert.Equal(MediaTagError.InvalidTagData, result.Error);
    }

    [Theory]
    [InlineData(4, "17", "Rock", "Rock")]
    [InlineData(4, "17\0Rock", "Rock", "Rock")]
    [InlineData(4, "17\0Pop", "Rock", "Rock\0Pop")]
    [InlineData(4, "Pop\017\0RX\0CR", "Pop", "Pop\0Rock\0Remix\0Cover")]
    [InlineData(4, "(17)", "(17)", "(17)")]
    [InlineData(4, "(17)\0((Experimental)", "(17)", "(17)\0((Experimental)")]
    [InlineData(4, "200", "200", "200")]
    [InlineData(4, "2024", "2024", "2024")]
    [InlineData(4, "17 Rock", "17 Rock", "17 Rock")]
    [InlineData(3, "17", "Rock", "Rock")]
    [InlineData(3, "(31)(39)", "Trance", "Trance\0Noise")]
    [InlineData(3, "(17)(RX)", "Rock", "Rock\0Remix")]
    [InlineData(3, "(4)Eurodisco", "Eurodisco", "Eurodisco")]
    [InlineData(3, "(4)((I think...)", "(I think...)", "(I think...)")]
    [InlineData(3, "(200)", "(200)", "(200)")]
    [InlineData(3, "(17)(200)", "Rock", "Rock\0(200)")]
    public void ReadAndWriteTags_GenreReferences(byte version, string content, string expectedGenre, string expectedContent)
    {
        var tags = ReadMp3(BuildId3Tag(version, 0, ("TCON", 0, TextBody(content))));
        Assert.Equal(expectedGenre, tags.Genre);

        tags.Title = "Title";
        var written = WriteMp3(BuildId3Tag(4, 0), tags);
        Assert.Equal(expectedContent, ReadTextFrame(written, "TCON"));
        Assert.Equal(expectedGenre, ReadMp3(written).Genre);
    }

    [Fact]
    public void ReadTags_Utf16Genres_EachWithAByteOrderMark()
    {
        byte[] body = [1, 0xFF, 0xFE, .. Encoding.Unicode.GetBytes("17\0"), 0xFF, 0xFE, .. Encoding.Unicode.GetBytes("Pop")];
        var tags = ReadMp3(BuildId3Tag(4, 0, ("TCON", 0, body)));

        Assert.Equal("Rock", tags.Genre);
        Assert.Equal("Rock\0Pop", ReadTextFrame(WriteMp3(BuildId3Tag(4, 0), tags), "TCON"));
    }

    [Fact]
    public void WriteTags_ChangedGenre_ReplacesAllTheGenres()
    {
        var tags = ReadMp3(BuildId3Tag(4, 0, ("TCON", 0, TextBody("17\0Pop"))));
        tags.Genre = "Jazz";

        Assert.Equal("Jazz", ReadTextFrame(WriteMp3(BuildId3Tag(4, 0), tags), "TCON"));
    }

    [Theory]
    [InlineData("17", "Rock")]
    [InlineData("RX", "Remix")]
    [InlineData("CR", "Cover")]
    [InlineData("(Experimental)", "(Experimental)")]
    public void WriteTags_Genre_IsWrittenAsPlainText(string genre, string expected)
    {
        // ID3v2.4 has no escape: a text that looks like a reference is one
        var written = WriteMp3(BuildId3Tag(4, 0), new MediaTagInfo { Genre = genre });
        Assert.Equal(genre, ReadTextFrame(written, "TCON"));
        Assert.Equal(expected, ReadMp3(written).Genre);
    }

    [Theory]
    [InlineData("2024-07-26T14:30")]
    [InlineData("2024-07")]
    [InlineData("2024-07-26 and more")]
    [InlineData("2024\u00002025")]
    public void WriteTags_FullDate_IsKeptUnlessTheYearChanges(string date)
    {
        var tags = ReadMp3(BuildId3Tag(4, 0, ("TDRC", 0, TextBody(date))));
        Assert.Equal(2024, tags.Year);

        tags.Title = "Title";
        Assert.Equal(date, ReadTextFrame(WriteMp3(BuildId3Tag(4, 0), tags), "TDRC"));

        tags.Year = 2020;
        Assert.Equal("2020", ReadTextFrame(WriteMp3(BuildId3Tag(4, 0), tags), "TDRC"));

        tags.Year = null;
        Assert.DoesNotContain("TDRC", ReadFrameIds(WriteMp3(BuildId3Tag(4, 0), tags)));
    }

    [Theory]
    [InlineData("2607", "1430", "2024-07-26T14:30")]
    [InlineData("2607", null, "2024-07-26")]
    [InlineData("2607", "2560", "2024-07-26")]
    [InlineData("0000", "1430", "2024")]
    [InlineData(null, "1430", "2024")]
    public void WriteTags_V23DateFrames_AreMergedIntoTheDate(string? day, string? time, string expected)
    {
        var frames = new List<(string, ushort, byte[])>();
        if (time is not null)
            frames.Add(("TIME", 0, TextBody(time)));

        if (day is not null)
            frames.Add(("TDAT", 0, TextBody(day)));

        frames.Add(("TYER", 0, TextBody("2024")));
        var tags = ReadMp3(BuildId3Tag(3, 0, [.. frames]));

        Assert.Equal(2024, tags.Year);
        Assert.Equal(expected, ReadTextFrame(WriteMp3(BuildId3Tag(4, 0), tags), "TDRC"));
    }

    [Fact]
    public void WriteTags_V22DateFrames_AreMergedIntoTheDate()
    {
        var tags = ReadMp3(BuildId3v22Tag(("TYE", TextBody("2024")), ("TDA", TextBody("2607")), ("TIM", TextBody("1430"))));

        Assert.Equal("2024-07-26T14:30", ReadTextFrame(WriteMp3(BuildId3Tag(4, 0), tags), "TDRC"));
    }

    [Theory]
    [InlineData("2024-07-26T07:00:00Z", "2024-07-26T07:00:00")]
    [InlineData("2024/07/26", "2024")]
    public void WriteTags_DateOfAnotherTagType_IsKeptWhenItIsATimestamp(string date, string expected)
    {
        var tags = new MediaTagInfo();
        Assert.True(Meziantou.Framework.MediaTags.Internals.RecordingDate.TryApply(tags, date, Meziantou.Framework.MediaTags.Internals.RecordingDateSource.Mp4));

        Assert.Equal(expected, ReadTextFrame(WriteMp3(BuildId3Tag(4, 0), tags), "TDRC"));
    }

    private static string ReadTextFrame(byte[] tag, string frameId)
    {
        using var stream = new MemoryStream(tag);
        Assert.True(Id3v2Reader.TryReadFrames(stream, out _, out var frames));
        return Encoding.UTF8.GetString(frames.Single(frame => frame.Id == frameId).Payload!.Value.Span[1..]);
    }

    [Theory]
    [InlineData("COMM")]
    [InlineData("USLT")]
    public void WriteTags_Languages_AreKept(string frameId)
    {
        var file = BuildId3Tag(4, 0, (frameId, 0, DescribedBody("fra", "Bonjour")), (frameId, 0, DescribedBody("eng", "Hello")), (frameId, 0, DescribedBody("deu", "Hallo")), (frameId, 0, DescribedBody("deu", "Duplicate")));
        var tags = ReadMp3(file);
        Assert.Equal("Bonjour", frameId is "COMM" ? tags.Comment : tags.Lyrics);

        tags.Title = "Title";
        Assert.Equal(["fra Bonjour", "eng Hello", "deu Hallo"], ReadDescribed(WriteMp3(file, tags), frameId));

        // Changing the text does not change its language, and removing it removes its translations
        SetText("Salut");
        Assert.Equal(["fra Salut", "eng Hello", "deu Hallo"], ReadDescribed(WriteMp3(file, tags), frameId));
        SetText(null);
        Assert.Empty(ReadDescribed(WriteMp3(file, tags), frameId));

        // New tags keep the translations of the file, except the one they replace
        Assert.Equal(["eng New", "deu Hallo"], ReadDescribed(WriteMp3(file, new MediaTagInfo { Comment = "New", Lyrics = "New" }), frameId));

        void SetText(string? text)
        {
            if (frameId is "COMM")
                tags.Comment = text;
            else
                tags.Lyrics = text;
        }
    }

    private static byte[] DescribedBody(string language, string text) => [3, .. Encoding.ASCII.GetBytes(language), 0, .. Encoding.UTF8.GetBytes(text)];

    private static List<string> ReadDescribed(byte[] tag, string frameId)
    {
        using var stream = new MemoryStream(tag);
        Assert.True(Id3v2Reader.TryReadFrames(stream, out _, out var frames));
        return [.. frames.Where(frame => frame.Id == frameId).Select(frame => Encoding.UTF8.GetString(frame.Payload!.Value.Span.Slice(1, 3)) + " " + Encoding.UTF8.GetString(frame.Payload.Value.Span[5..]))];
    }

    [Fact]
    public void ReadTags_XingHeaderWithEncoderDelays_ReportsTheGaplessDuration()
    {
        Assert.Equal(1d, MediaFile.ReadTags(GetTestFilePath("basic.mp3")).Value.Duration!.Value.TotalSeconds, 0.00001);
    }

    [Fact]
    public void ReadTags_XingHeaderWithoutKnownEncoder_IgnoresTheDelays()
    {
        var file = File.ReadAllBytes(GetTestFilePath("basic.mp3"));
        var xing = file.AsSpan().IndexOf("Xing"u8);
        file.AsSpan(xing + 120, 4).Fill((byte)'?');

        Assert.Equal(40 * 1152 / 44100d, ReadMp3(file).Duration!.Value.TotalSeconds, 0.00001);
    }

    [Fact]
    public void ReadTags_VbrWithoutXingHeader_CountsTheFrames()
    {
        var file = File.ReadAllBytes(GetTestFilePath("basic.mp3"));
        "Junk"u8.CopyTo(file.AsSpan(file.AsSpan().IndexOf("Xing"u8)));

        // The frame of the Xing header is now an audio frame
        Assert.Equal(41 * 1152 / 44100d, ReadMp3(file).Duration!.Value.TotalSeconds, 0.00001);
    }

    [Fact]
    public void ReadTags_XingHeaderWithoutFrameCount_CountsTheFrames()
    {
        var file = File.ReadAllBytes(GetTestFilePath("basic.mp3"));
        file.AsSpan(file.AsSpan().IndexOf("Xing"u8) + 4, 4).Clear();

        Assert.Equal(40 * 1152 / 44100d, ReadMp3(file).Duration!.Value.TotalSeconds, 0.00001);
    }

    [Fact]
    public void ReadTags_FrameFollowedByOtherData_HasNoDuration()
    {
        byte[] file = [.. CreateSyntheticMp3(2, includeId3v2Tag: false), .. new byte[70_000]];

        Assert.Null(ReadMp3(file).Duration);
    }

    [Fact]
    public void WriteTags_ReplayGainThatDoesNotParse_IsKept()
    {
        var file = BuildId3Tag(4, 0, ("TXXX", 0, [3, .. "REPLAYGAIN_TRACK_GAIN"u8, 0, .. "unknown"u8]));
        var tags = ReadMp3(file);
        Assert.Null(tags.ReplayGain);
        Assert.Equal("unknown", tags.CustomFields["REPLAYGAIN_TRACK_GAIN"]);
        Assert.Equal("unknown", ReadMp3(WriteMp3(file, tags)).CustomFields["REPLAYGAIN_TRACK_GAIN"]);
    }

    [Fact]
    public void ReadTags_JunkBeforeTheFirstFrame_CountsTheFrames()
    {
        // Sync bytes that start no header, then other bytes
        var junk = new byte[3000];
        for (var i = 0; i < junk.Length; i += 3)
            junk[i] = 0xFF;

        byte[] file = [.. junk, .. CreateSyntheticMp3(10, includeId3v2Tag: false)];

        Assert.Equal(10 * 1152 / 44100d, ReadMp3(file).Duration!.Value.TotalSeconds, 0.00001);
        AssertFrameScan(file, 0, file.Length, junk.Length, expectedCount: 10);
    }

    [Theory]
    [InlineData(Mp3TagReader.MaxResyncBytes - 1, true)]
    [InlineData(Mp3TagReader.MaxResyncBytes, false)]
    public void ReadTags_JunkBeforeTheFirstFrame_IsSkippedUpToTheResyncLimit(int junkLength, bool found)
    {
        byte[] file = [.. new byte[junkLength], .. CreateSyntheticMp3(10, includeId3v2Tag: false)];

        if (found)
        {
            Assert.Equal(10 * 1152 / 44100d, ReadMp3(file).Duration!.Value.TotalSeconds, 0.00001);
        }
        else
        {
            Assert.Null(ReadMp3(file).Duration);
        }

        foreach (var windowSize in new[] { 4, 1000, 64 * 1024 })
        {
            using var stream = new MemoryStream(file);
            Assert.Equal(found, Mp3TagReader.TryFindFirstFrame(stream, 0, file.Length, new byte[windowSize], out var frameOffset, out _));
            if (found)
            {
                Assert.Equal(junkLength, frameOffset);
            }
        }
    }

    [Theory]
    [InlineData(Mp3TagReader.MaxResyncBytes - 1, true)]
    [InlineData(Mp3TagReader.MaxResyncBytes, false)]
    public void ReadTags_JunkBetweenFrames_IsSkippedUpToTheResyncLimit(int junkLength, bool counted)
    {
        byte[] file = [.. CreateSyntheticMp3(5, includeId3v2Tag: false), .. new byte[junkLength], .. CreateSyntheticMp3(5, includeId3v2Tag: false)];

        if (counted)
        {
            Assert.Equal(10 * 1152 / 44100d, ReadMp3(file).Duration!.Value.TotalSeconds, 0.00001);
        }
        else
        {
            Assert.Null(ReadMp3(file).Duration);
        }

        foreach (var windowSize in new[] { 4, 1000, 64 * 1024 })
        {
            using var stream = new MemoryStream(file);
            Assert.True(Mp3TagReader.TryFindFirstFrame(stream, 0, file.Length, new byte[windowSize], out var frameOffset, out var frame));
            Assert.Equal(counted, Mp3TagReader.TryCountFrames(stream, frameOffset, file.Length, frame, new byte[windowSize], out var count));
            if (counted)
            {
                Assert.Equal(10, count);
            }
        }
    }

    [Fact]
    public void ReadTags_FrameHeaderAcrossTheEdgeOfTheWindow_IsRead()
    {
        // Frames of 417 bytes, after 3 bytes of junk: every window size from 4 bytes puts a header across the edge of the window
        byte[] file = [0, 0xFF, 0, .. CreateSyntheticMp3(10, includeId3v2Tag: false)];
        for (var windowSize = 4; windowSize <= 900; windowSize++)
        {
            AssertFrameScan(file, 0, file.Length, expectedFrameOffset: 3, expectedCount: 10, windowSize);
        }
    }

    [Fact]
    public void FrameScan_MatchesTheScanThatReadsEachPosition()
    {
        var random = new Random(1234);
        var windowSizes = new[] { 4, 5, 13, 417, 4096, 64 * 1024 };
        for (var fileIndex = 0; fileIndex < 3; fileIndex++)
        {
            var file = CreateMixedMp3(random, longJunk: fileIndex == 2);
            for (var i = 0; i < 150; i++)
            {
                var start = random.Next(file.Length);
                var audioEnd = random.Next(start, file.Length + 1);
                var window = new byte[windowSizes[random.Next(windowSizes.Length)]];
                var maxBytesPerRead = random.Next(1, 8);
                var context = $"file {fileIndex}, start {start}, audio end {audioEnd}, window {window.Length}";

                using var expectedStream = new MemoryStream(file);
                var expectedFound = ReferenceTryFindFirstFrame(expectedStream, start, audioEnd, out var expectedOffset, out var expectedFrame);

                // A first frame of another stream when none is found, so the count also runs from positions that hold no frame
                var firstFrame = expectedFound ? expectedFrame : ParseFrameHeader(0xFF, 0xF3, 0x90, 0x00);
                var countOffset = expectedFound ? expectedOffset : start;
                var expectedCounted = ReferenceTryCountFrames(expectedStream, countOffset, audioEnd, firstFrame, out var expectedCount);

                foreach (var stream in new Stream[] { new MemoryStream(file), CreateShortReadStream(file, maxBytesPerRead) })
                {
                    using (stream)
                    {
                        var found = Mp3TagReader.TryFindFirstFrame(stream, start, audioEnd, window, out var frameOffset, out var frame);
                        Assert.Equal((context, expectedFound, expectedOffset, expectedFrame), (context, found, frameOffset, frame));

                        var counted = Mp3TagReader.TryCountFrames(stream, countOffset, audioEnd, firstFrame, window, out var count);
                        Assert.Equal((context, expectedCounted, expectedCount), (context, counted, count));
                    }
                }
            }
        }
    }

    private static void AssertFrameScan(byte[] file, long audioStart, long audioEnd, long expectedFrameOffset, long expectedCount, int windowSize = 64 * 1024)
    {
        foreach (var stream in new Stream[] { new MemoryStream(file), CreateShortReadStream(file, 3) })
        {
            using (stream)
            {
                var window = new byte[windowSize];
                Assert.True(Mp3TagReader.TryFindFirstFrame(stream, audioStart, audioEnd, window, out var frameOffset, out var frame));
                Assert.Equal(expectedFrameOffset, frameOffset);
                Assert.True(Mp3TagReader.TryCountFrames(stream, frameOffset, audioEnd, frame, window, out var count));
                Assert.Equal(expectedCount, count);
            }
        }
    }

    private static Mp3TagReader.Mp3FrameHeader ParseFrameHeader(params byte[] header)
    {
        Assert.True(Mp3TagReader.TryParseFrameHeader(header, out var frame));
        return frame;
    }

    /// <summary>Builds runs of MPEG-1 and MPEG-2 frames of any bit rate and padding, with junk that holds sync bytes between them.</summary>
    private static byte[] CreateMixedMp3(Random random, bool longJunk)
    {
        var data = new List<byte>();
        while (data.Count < 200_000)
        {
            switch (random.Next(5))
            {
                case 0:
                    var junk = new byte[random.Next(1, 600)];
                    random.NextBytes(junk);
                    for (var i = 0; i < junk.Length; i += random.Next(1, 20))
                        junk[i] = 0xFF;

                    data.AddRange(junk);
                    break;

                case 1:
                    data.AddRange(new byte[random.Next(1, 2000)]);
                    break;

                default:
                    // MPEG-1 or MPEG-2 Layer III, or MPEG-1 Layer II
                    var second = random.Next(3) switch { 0 => (byte)0xFB, 1 => (byte)0xF3, _ => (byte)0xFD };
                    for (var frameIndex = random.Next(1, 40); frameIndex > 0; frameIndex--)
                    {
                        var header = new byte[] { 0xFF, second, (byte)((random.Next(1, 15) << 4) | (random.Next(3) << 2) | (random.Next(2) << 1)), (byte)random.Next(256) };
                        Assert.True(Mp3TagReader.TryParseFrameHeader(header, out var frame));
                        var body = new byte[frame.FrameLength - 4];
                        random.NextBytes(body);
                        data.AddRange(header);
                        data.AddRange(body);
                    }

                    break;
            }

            if (longJunk && data.Count is > 50_000 and < 60_000)
            {
                data.AddRange(new byte[Mp3TagReader.MaxResyncBytes + random.Next(-3, 4)]);
            }
        }

        return [.. data];
    }

    /// <summary>The frame count of <see cref="Mp3TagReader"/> before it read through a window: one read of the stream per position.</summary>
    private static bool ReferenceTryCountFrames(Stream stream, long frameOffset, long audioEnd, in Mp3TagReader.Mp3FrameHeader firstFrame, out long count)
    {
        count = 0;
        Span<byte> headerBuffer = stackalloc byte[4];
        var offset = frameOffset;
        var resyncBytes = 0;
        while (offset + 4 <= audioEnd)
        {
            stream.Position = offset;
            if (stream.ReadAtLeast(headerBuffer, 4, throwOnEndOfStream: false) < 4)
                return false;

            // The bit rate and the padding change from a frame to another, but not the format of the audio.
            if (Mp3TagReader.TryParseFrameHeader(headerBuffer, out var frame)
                && frame.SampleRate == firstFrame.SampleRate && frame.SamplesPerFrame == firstFrame.SamplesPerFrame && frame.IsMpeg1 == firstFrame.IsMpeg1
                && offset + frame.FrameLength <= audioEnd)
            {
                count++;
                offset += frame.FrameLength;
                resyncBytes = 0;
                continue;
            }

            offset++;
            if (++resyncBytes >= Mp3TagReader.MaxResyncBytes)
                return false;
        }

        return true;
    }

    /// <summary>The search of the first frame of <see cref="Mp3TagReader"/> before it read through a window: one read of the stream per position.</summary>
    private static bool ReferenceTryFindFirstFrame(Stream stream, long audioStart, long audioEnd, out long frameOffset, out Mp3TagReader.Mp3FrameHeader frame)
    {
        frameOffset = 0;
        frame = default;

        var currentOffset = audioStart;
        var resyncBytes = 0;
        Span<byte> headerBuffer = stackalloc byte[4];

        while (currentOffset + 4 <= audioEnd && resyncBytes < Mp3TagReader.MaxResyncBytes)
        {
            stream.Position = currentOffset;
            if (stream.ReadAtLeast(headerBuffer, 4, throwOnEndOfStream: false) < 4)
                return false;

            if (Mp3TagReader.TryParseFrameHeader(headerBuffer, out var parsed) && currentOffset + parsed.FrameLength <= audioEnd)
            {
                frameOffset = currentOffset;
                frame = parsed;
                return true;
            }

            currentOffset++;
            resyncBytes++;
        }

        return false;
    }

    /// <summary>A seekable stream that returns at most a few bytes per read.</summary>
    private static RestrictedStream CreateShortReadStream(byte[] buffer, int maxBytesPerRead)
    {
        return new RestrictedStream(new MemoryStream(buffer, writable: false), new RestrictedStreamOptions
        {
            AllowReading = true,
            AllowSeeking = true,
            AllowSynchronousCalls = true,
            AllowAsynchronousCalls = true,
            MaxReadLength = maxBytesPerRead,
        });
    }

    /// <summary>Replaces the synchsafe size of a frame of an ID3v2.4 tag with a plain one, as old versions of iTunes write it.</summary>
    private static byte[] UsePlainFrameSizes(byte[] file)
    {
        file = [.. file];
        var end = 10 + SynchsafeInteger.Decode(file.AsSpan(6, 4));
        for (var offset = 10; offset < end;)
        {
            var size = SynchsafeInteger.Decode(file.AsSpan(offset + 4, 4));
            BinaryPrimitives.WriteInt32BigEndian(file.AsSpan(offset + 4), size);
            offset += 10 + size;
        }

        return file;
    }

    private static byte[] CreatePictureBody(int size)
    {
        var image = new byte[size];
        new Random(42).NextBytes(image);
        return [0, .. "image/jpeg\0"u8, 3, 0, .. image];
    }

    [Theory]
    [InlineData(3004, false)]
    [InlineData(3004, true)]
    [InlineData(200, false)]
    [InlineData(200, true)]
    [InlineData(40_000, false)]
    public void ReadAndWriteTags_PlainFrameSizesInAnId3v24Tag(int imageSize, bool pictureIsLast)
    {
        var picture = ("APIC", (ushort)0, CreatePictureBody(imageSize));
        (string, ushort, byte[])[] texts = [("TPE1", 0, TextBody("Artist")), ("TALB", 0, TextBody("Album")), ("TPUB", 0, TextBody("Publisher"))];
        var file = UsePlainFrameSizes(BuildId3Tag(4, 0, [("TIT2", 0, TextBody("Title")), .. pictureIsLast ? texts : [], picture, .. pictureIsLast ? [] : texts]));

        var tags = ReadMp3(file);
        for (var i = 0; i < 2; i++)
        {
            Assert.Equal("Artist", tags.Artist);
            Assert.Equal("Album", tags.Album);
            Assert.Equal(CreatePictureBody(imageSize)[14..], Assert.Single(tags.Pictures).Data);
            Assert.Equal("TPUB", Assert.Single(tags.NativeFields!).Id);
            tags.Title = "NEW";
            tags = ReadMp3(WriteMp3(file, tags));
            Assert.Equal("NEW", tags.Title);
        }
    }

    [Fact]
    public void ReadTags_SynchsafeFrameSizesFollowedByGarbage()
    {
        // The plain sizes lead to fewer frames, and neither form leads to the end of the tag
        var file = BuildId3Tag(4, 0, ("TIT2", 0, TextBody("Title")), ("TPE1", 0, TextBody(new string('a', 300))), ("TALB", 0, TextBody("Album")), ("\u0001\u0002\u0003\u0004", 0, [1, 2, 3]));
        var tags = ReadMp3(file);
        Assert.Equal(new string('a', 300), tags.Artist);
        Assert.Equal("Album", tags.Album);
    }

    [Theory]
    [InlineData(3)]
    [InlineData(4)]
    public void ReadTags_CompressedFrames_AreBoundedTogether(byte version)
    {
        // Each frame is below the limit of a frame, but not all of them together
        const int FrameSize = 9 * 1024 * 1024;
        var compressed = Compress(new byte[FrameSize]);
        byte[] sizeBytes = version is 4 ? EncodeSynchsafe(FrameSize) : [(byte)(FrameSize >> 24), (byte)(FrameSize >> 16), (FrameSize >> 8) & 0xFF, FrameSize & 0xFF];
        byte[] body = [.. sizeBytes, .. compressed];
        var flags = version is 4 ? (ushort)0x0009 : (ushort)0x0080;
        var title = TextBody("Compressed title");
        byte[] titleBody = [0, 0, 0, (byte)title.Length, .. Compress(title)];
        var file = BuildId3Tag(version, 0, [("TIT2", flags, titleBody), .. Enumerable.Range(0, 60).Select(i => ("XB" + (char)('A' + (i / 26)) + (char)('A' + (i % 26)), flags, body))]);

        var tags = ReadMp3(file);
        Assert.Equal("Compressed title", tags.Title);
        Assert.HasCount(60, tags.NativeFields!);
        Assert.InRange(tags.NativeFields!.Sum(field => (long)field.Data.Length), FrameSize, 40 * 1024 * 1024);

        // The frames that are not decoded are kept as stored
        var written = WriteMp3(file, tags);
        var last = ReadMp3(written).NativeFields![^1];
        Assert.Equal(0x0009, last.Flags);
        Assert.Equal([.. EncodeSynchsafe(FrameSize), .. compressed], last.Data);
    }

    private static byte[] BuildV23Frame(string id, ushort flags, byte[] body)
    {
        var frame = new byte[10 + body.Length];
        Encoding.ASCII.GetBytes(id, frame);
        BinaryPrimitives.WriteInt32BigEndian(frame.AsSpan(4), body.Length);
        BinaryPrimitives.WriteUInt16BigEndian(frame.AsSpan(8), flags);
        body.CopyTo(frame, 10);
        return frame;
    }

    private static byte[] BuildV24Frame(string id, ushort flags, byte[] body)
    {
        var frame = BuildV23Frame(id, flags, body);
        EncodeSynchsafe(body.Length).CopyTo(frame, 4);
        return frame;
    }

    [Fact]
    public void WriteTags_V23Chapters_AreConverted()
    {
        byte[] chapterHeader = [.. "ch0\0"u8, 0, 0, 0, 0, 0, 0, 0x10, 0, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF];
        byte[] contentsHeader = [.. "toc\0"u8, 3, 2, .. "ch0\0ch1\0"u8];
        var picture = CreatePictureBody(3004);
        Assert.HasCount(3018, picture);
        var compressed = Compress(TextBody("Text"));
        byte[] chapter =
        [
            .. chapterHeader,
            .. BuildV23Frame("TIT2", 0, TextBody(new string('t', 200))),
            .. BuildV23Frame("APIC", 0x4000, picture),
            .. BuildV23Frame("TYER", 0, TextBody("2024")),
            .. BuildV23Frame("TSIZ", 0, TextBody("1")),
            .. BuildV23Frame("TIT3", 0x00A0, [0, 0, 0, 5, 7, .. compressed]),
            .. BuildV23Frame("TPUB", 0x8000, TextBody("Discarded when the tag is altered")),
        ];
        byte[] contents = [.. contentsHeader, .. BuildV23Frame("TIT2", 0, TextBody(new string('c', 200))), 0, 0, 0];
        byte[] malformed = [.. chapterHeader, .. BuildV23Frame("TIT2", 0, TextBody(new string('t', 200))), 1, 2];

        var file = BuildId3Tag(3, 0, ("CHAP", 0, chapter), ("CTOC", 0, contents), ("CHAP", 0, malformed), ("CHAP", 0, [.. "no end"u8]));
        var tags = ReadMp3(file);
        byte[][] expected =
        [
            [
                .. chapterHeader,
                .. BuildV24Frame("TIT2", 0, TextBody(new string('t', 200))),
                .. BuildV24Frame("APIC", 0x2000, picture),
                .. BuildV24Frame("TDRC", 0, TextBody("2024")),
                .. BuildV24Frame("TIT3", 0x0049, [7, 0, 0, 0, 5, .. compressed]),
            ],
            [.. contentsHeader, .. BuildV24Frame("TIT2", 0, TextBody(new string('c', 200)))],
            malformed,
            [.. "no end"u8],
        ];
        Assert.True(expected[0].AsSpan().IndexOf((ReadOnlySpan<byte>)[.. "APIC"u8, 0, 0, 0x17, 0x4A]) > 0);
        Assert.Equal(expected.Select(Convert.ToHexString), tags.NativeFields!.Select(field => Convert.ToHexString(field.Data)));

        // The frames are the same when the tags do not hold them, and are not converted again
        var written = WriteMp3(file, new MediaTagInfo { Title = "Title" });
        Assert.Equal(expected.Select(Convert.ToHexString), ReadMp3(written).NativeFields!.Select(field => Convert.ToHexString(field.Data)));
    }

    [Fact]
    public void ReadAndWriteTags_V22LinkedPicture_IsNotAJpeg()
    {
        var file = BuildId3v22Tag(("PIC", [0, .. "-->"u8, 3, 0, .. "http://a.b/img.jpg"u8]));
        var picture = Assert.Single(ReadMp3(file).Pictures);
        Assert.Equal("-->", picture.MimeType);
        Assert.Equal("http://a.b/img.jpg"u8.ToArray(), picture.Data);

        var written = Assert.Single(ReadMp3(WriteMp3(file, ReadMp3(file))).Pictures);
        Assert.Equal("-->", written.MimeType);
        Assert.Equal(picture.Data, written.Data);
    }

    public static TheoryData<string, Func<MediaTagInfo, string?>, Action<MediaTagInfo, string>> TextProperties() => new()
    {
        { "TIT2", tags => tags.Title, (tags, value) => tags.Title = value },
        { "TPE1", tags => tags.Artist, (tags, value) => tags.Artist = value },
        { "TALB", tags => tags.Album, (tags, value) => tags.Album = value },
        { "TPE2", tags => tags.AlbumArtist, (tags, value) => tags.AlbumArtist = value },
        { "TCOM", tags => tags.Composer, (tags, value) => tags.Composer = value },
        { "TPE3", tags => tags.Conductor, (tags, value) => tags.Conductor = value },
        { "TCOP", tags => tags.Copyright, (tags, value) => tags.Copyright = value },
        { "TSRC", tags => tags.Isrc, (tags, value) => tags.Isrc = value },
    };

    [Theory]
    [MemberData(nameof(TextProperties))]
    public void ReadAndWriteTags_SeveralValues(string frameId, Func<MediaTagInfo, string?> get, Action<MediaTagInfo, string> set)
    {
        byte[] utf16LittleEndian = [1, 0xFF, 0xFE, .. Encoding.Unicode.GetBytes("First\0"), 0xFF, 0xFE, .. Encoding.Unicode.GetBytes("S\u00E9cond\0"), 0xFF, 0xFE, .. Encoding.Unicode.GetBytes("Third\0")];
        byte[] mixedUtf16 = [1, 0xFE, 0xFF, .. Encoding.BigEndianUnicode.GetBytes("First\0S\u00E9cond\0"), 0xFF, 0xFE, .. Encoding.Unicode.GetBytes("Third")];
        byte[] utf16WithoutMark = [1, .. Encoding.Unicode.GetBytes("First\0S\u00E9cond\0Third")];
        byte[] utf16BigEndian = [2, .. Encoding.BigEndianUnicode.GetBytes("First\0S\u00E9cond\0Third\0\0")];
        byte[] latin1 = [0, .. Encoding.Latin1.GetBytes("First\0S\u00E9cond\0Third")];
        foreach (var body in new[] { utf16LittleEndian, mixedUtf16, utf16WithoutMark, utf16BigEndian, latin1, TextBody("First\0S\u00E9cond\0Third") })
        {
            var file = BuildId3Tag(4, 0, (frameId, 0, body), ("TBPM", 0, TextBody("120")));
            var tags = ReadMp3(file);
            Assert.Equal("First", get(tags));

            tags.Bpm = 121;
            var written = WriteMp3(file, tags);
            Assert.Equal("First\0S\u00E9cond\0Third", ReadTextFrame(written, frameId));
            Assert.Equal("First", get(ReadMp3(written)));

            set(tags, "Changed");
            Assert.Equal("Changed", ReadTextFrame(WriteMp3(file, tags), frameId));
        }
    }

    [Fact]
    public void ReadAndWriteTags_SeveralValues_OtherFrames()
    {
        var file = BuildId3Tag(4, 0,
            ("COMM", 0, CommentBody("", "Comment\0Other comment")),
            ("USLT", 0, CommentBody("", "\0Lyrics\0Other lyrics")),
            ("TXXX", 0, TextBody("MusicBrainz Artist Id\0id1\0id2")),
            ("TXXX", 0, TextBody("MusicBrainz Track Id\0track1\0track2")),
            ("TXXX", 0, TextBody("Mood\0Happy\0Sad")),
            ("TXXX", 0, TextBody("title\0custom\0field")),
            ("TRCK", 0, TextBody("3/12\0ignored")));
        var tags = ReadMp3(file);
        Assert.Equal("Comment", tags.Comment);
        Assert.Equal("Lyrics", tags.Lyrics);
        Assert.Equal("id1", tags.MusicBrainzArtistId);
        Assert.Equal("track1", tags.MusicBrainzTrackId);
        Assert.Equal("Happy", tags.CustomFields["Mood"]);
        Assert.Equal(3, tags.TrackNumber);
        Assert.Equal(12, tags.TrackTotal);

        tags.Title = "New";
        var written = WriteMp3(file, tags);
        Assert.Equal("New", ReadTextFrame(written, "TIT2"));
        Assert.Equal("eng\0Comment\0Other comment", ReadTextFrame(written, "COMM"));
        Assert.Equal("eng\0\0Lyrics\0Other lyrics", ReadTextFrame(written, "USLT"));
        Assert.Equal(
            ["Mood\0Happy\0Sad", "MusicBrainz Artist Id\0id1\0id2", "MusicBrainz Track Id\0track1\0track2", "title\0custom\0field"],
            ReadFrameBodies(written, "TXXX").Select(body => Encoding.UTF8.GetString(body, 1, body.Length - 1)).Order(StringComparer.Ordinal));

        tags.CustomFields["Mood"] = "Calm";
        tags.MusicBrainzArtistId = "id3";
        tags.Comment = "Changed";
        written = WriteMp3(file, tags);
        Assert.Equal("eng\0Changed", ReadTextFrame(written, "COMM"));
        Assert.Contains("Mood\0Calm", ReadFrameBodies(written, "TXXX").Select(body => Encoding.UTF8.GetString(body, 1, body.Length - 1)));
        Assert.Contains("MusicBrainz Artist Id\0id3", ReadFrameBodies(written, "TXXX").Select(body => Encoding.UTF8.GetString(body, 1, body.Length - 1)));
    }

    [Theory]
    [InlineData("basic.flac")]
    [InlineData("basic.m4a")]
    [InlineData("basic.wma")]
    [InlineData("basic.opus")]
    public void WriteTags_SeveralValuesToAFormatWithoutThem_WritesTheFirstOne(string fileName)
    {
        var tags = ReadMp3(BuildId3Tag(4, 0,
            ("TIT2", 0, TextBody("Title1\0Title2")), ("TPE1", 0, TextBody("First\0Second")), ("TCOM", 0, TextBody("A\0B")), ("TCON", 0, TextBody("Rock\0Pop")),
            ("COMM", 0, CommentBody("", "C1\0C2")), ("TXXX", 0, TextBody("Mood\0Happy\0Sad")), ("TXXX", 0, TextBody("MusicBrainz Artist Id\0id1\0id2"))));

        var file = File.ReadAllBytes(GetTestFilePath(fileName));
        var format = MediaFile.DetectFormat(new MemoryStream(file))!.Value;
        using var output = new MemoryStream();
        var result = MediaFile.WriteTags(new MemoryStream(file), output, tags, format);
        Assert.True(result.IsSuccess, result.ErrorMessage);
        output.Position = 0;
        var readBack = MediaFile.ReadTags(output).Value;
        Assert.Equal("Title1", readBack.Title);
        Assert.Equal("First", readBack.Artist);
        Assert.Equal("A", readBack.Composer);
        Assert.Equal("Rock", readBack.Genre);
        Assert.Equal("C1", readBack.Comment);
        Assert.Equal("Happy", readBack.CustomFields["Mood"]);
        Assert.Equal("id1", readBack.MusicBrainzArtistId);
    }

    [Theory]
    [InlineData("TRCK", "A1", 4)]
    [InlineData("TRCK", "A1/12", 4)]
    [InlineData("TRCK", "3/B", 4)]
    [InlineData("TPOS", "B/C", 4)]
    [InlineData("TBPM", "128.5", 4)]
    [InlineData("TDRC", "May 2004", 4)]
    [InlineData("TCMP", "yes", 4)]
    [InlineData("TRCK", "A1", 3)]
    [InlineData("TBPM", "128.5", 3)]
    [InlineData("TYER", "May 2004", 3)]
    [InlineData("TCMP", "2", 3)]
    public void ReadAndWriteTags_ValueThatCannotBeParsed(string frameId, string text, byte version)
    {
        var file = BuildId3Tag(version, 0, ("TIT2", 0, TextBody("Title")), (frameId, 0, TextBody(text)));
        var writtenId = frameId is "TYER" ? "TDRC" : frameId;
        for (var i = 0; i < 2; i++)
        {
            var tags = ReadMp3(file);
            Assert.True(tags is { DiscNumber: null, Bpm: null, Year: null, IsCompilation: null });
            Assert.Equal(text is "A1/12" ? 12 : null, tags.TrackTotal);
            Assert.Equal(text is "3/B" ? 3 : null, tags.TrackNumber);
            Assert.Equal(writtenId, Assert.Single(tags.NativeFields!).Id);

            tags.Title = "NEW" + i;
            file = WriteMp3(file, tags);
            Assert.Equal(text, ReadTextFrame(file, writtenId));
        }

        // A new value replaces the old one, whether the tags hold it or not
        foreach (var tags in new[] { ReadMp3(file), new MediaTagInfo() })
        {
            tags.TrackNumber = 7;
            tags.TrackTotal = null;
            tags.DiscNumber = 7;
            tags.Bpm = 7;
            tags.Year = 7;
            tags.IsCompilation = true;
            var written = WriteMp3(file, tags);
            Assert.Equal(writtenId switch { "TDRC" => "0007", "TCMP" => "1", _ => "7" }, ReadTextFrame(written, writtenId));
            Assert.Empty(ReadMp3(written).NativeFields!);
        }
    }

    [Theory]
    [InlineData(4, 0x3000)]
    [InlineData(3, 0x6000)]
    public void WriteTags_ValueThatCannotBeParsed_KeepsTheStatusFlags(byte version, ushort flags)
    {
        var file = BuildId3Tag(version, 0, ("TRCK", flags, TextBody("A1")));
        for (var i = 0; i < 2; i++)
        {
            Assert.Equal(0x3000, (int)Assert.Single(ReadMp3(file).NativeFields!).Flags);
            file = WriteMp3(file, ReadMp3(file));
        }
    }

    [Fact]
    public void ReadAndWriteTags_V22ValueThatCannotBeParsed()
    {
        var file = BuildId3v22Tag(("TRK", TextBody("A1")), ("TBP", TextBody("128.5")), ("TYE", TextBody("Unknown")), ("ZZZ", TextBody("Unknown frame")));
        var written = WriteMp3(file, ReadMp3(file));
        Assert.Equal("A1", ReadTextFrame(written, "TRCK"));
        Assert.Equal("128.5", ReadTextFrame(written, "TBPM"));
        Assert.Equal("Unknown", ReadTextFrame(written, "TDRC"));
        Assert.HasCount(3, ReadMp3(written).NativeFields!);
    }

    [Fact]
    public void ReadTags_ValueThatCannotBeParsed_IsReplacedByTheOneOfTheId3v1Tag()
    {
        var id3v1 = new byte[128];
        "TAG"u8.CopyTo(id3v1);
        id3v1[126] = 5;
        id3v1[127] = 0xFF;
        byte[] file = [.. BuildId3Tag(4, 0, ("TRCK", 0, TextBody("A1")))[..^4], .. CreateSyntheticMp3(3, includeId3v2Tag: false), .. id3v1];

        var tags = ReadMp3(file);
        Assert.Equal(5, tags.TrackNumber);
        Assert.Empty(tags.NativeFields!);
        Assert.Equal("5", ReadTextFrame(WriteMp3(file, tags), "TRCK"));
    }

    [Theory]
    [InlineData("TRCK", "3", false)]
    [InlineData("TRCK", "A1", true)]
    [InlineData("TCMP", "1", false)]
    [InlineData("TCMP", "maybe", true)]
    [InlineData("TDRC", "2024", false)]
    [InlineData("TIT2", "Title", false)]
    [InlineData("TBPM", "", false)]
    public void WriteTags_NativeFieldOfAProperty(string frameId, string text, bool isAccepted)
    {
        var tags = new MediaTagInfo { NativeFields = [new MediaNativeField { TagType = MediaTagType.Id3v2, Id = frameId, Data = TextBody(text) }] };
        using var output = new MemoryStream();
        var result = MediaFile.WriteTags(new MemoryStream(BuildId3Tag(4, 0)), output, tags, MediaFormat.Mp3);
        Assert.Equal(isAccepted ? null : MediaTagError.InvalidTagData, result.IsSuccess ? null : result.Error);
        if (isAccepted)
            Assert.Equal(text, ReadTextFrame(output.ToArray(), frameId));
    }
}
