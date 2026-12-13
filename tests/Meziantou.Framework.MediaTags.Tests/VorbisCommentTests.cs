using System.Buffers.Binary;
using Meziantou.Framework.MediaTags.Formats.VorbisComment;

namespace Meziantou.Framework.MediaTags.Tests;

public sealed class VorbisCommentTests
{
    [Fact]
    public void TryParse_BasicComments()
    {
        var data = BuildVorbisComment("TestVendor", [
            "TITLE=Test Title",
            "ARTIST=Test Artist",
            "ALBUM=Test Album",
            "DATE=2024",
            "TRACKNUMBER=3",
            "GENRE=Rock",
        ]);

        var tags = new MediaTagInfo();
        var result = VorbisCommentReader.TryParse(data, tags);
        Assert.True(result);

        Assert.Equal("Test Title", tags.Title);
        Assert.Equal("Test Artist", tags.Artist);
        Assert.Equal("Test Album", tags.Album);
        Assert.Equal(2024, tags.Year);
        Assert.Equal(3, tags.TrackNumber);
        Assert.Equal("Rock", tags.Genre);
    }

    [Fact]
    public void TryParse_CaseInsensitiveFieldNames()
    {
        var data = BuildVorbisComment("Vendor", [
            "title=Lower Case Title",
            "ARTIST=Upper Case Artist",
            "Album=Mixed Case Album",
        ]);

        var tags = new MediaTagInfo();
        VorbisCommentReader.TryParse(data, tags);

        Assert.Equal("Lower Case Title", tags.Title);
        Assert.Equal("Upper Case Artist", tags.Artist);
        Assert.Equal("Mixed Case Album", tags.Album);
    }

    [Fact]
    public void TryParse_CustomFields()
    {
        var data = BuildVorbisComment("Vendor", [
            "TITLE=Title",
            "CUSTOMFIELD=CustomValue",
        ]);

        var tags = new MediaTagInfo();
        VorbisCommentReader.TryParse(data, tags);

        Assert.Equal("Title", tags.Title);
        Assert.True(tags.CustomFields.ContainsKey("CUSTOMFIELD"));
        Assert.Equal("CustomValue", tags.CustomFields["CUSTOMFIELD"]);
    }

    [Fact]
    public void TryParse_LyricsFieldVariants()
    {
        var lyricsData = BuildVorbisComment("Vendor", ["LYRICS=Lyrics from LYRICS"]);
        var lyricsTags = new MediaTagInfo();
        VorbisCommentReader.TryParse(lyricsData, lyricsTags);
        Assert.Equal("Lyrics from LYRICS", lyricsTags.Lyrics);

        var unsyncedLyricsData = BuildVorbisComment("Vendor", ["UNSYNCEDLYRICS=Lyrics from UNSYNCEDLYRICS"]);
        var unsyncedLyricsTags = new MediaTagInfo();
        VorbisCommentReader.TryParse(unsyncedLyricsData, unsyncedLyricsTags);
        Assert.Equal("Lyrics from UNSYNCEDLYRICS", unsyncedLyricsTags.Lyrics);
    }

    [Fact]
    public void TryParse_IsrcField()
    {
        var data = BuildVorbisComment("Vendor", ["ISRC=USRC17607839"]);
        var tags = new MediaTagInfo();
        VorbisCommentReader.TryParse(data, tags);

        Assert.Equal("USRC17607839", tags.Isrc);
    }

    [Fact]
    public void TryParse_EmptyData_ReturnsFalse()
    {
        var tags = new MediaTagInfo();
        Assert.False(VorbisCommentReader.TryParse([], tags));
    }

    [Fact]
    public void TryParse_TruncatedData_ReturnsFalse()
    {
        var tags = new MediaTagInfo();
        Assert.False(VorbisCommentReader.TryParse([0x01, 0x02], tags));
    }

    [Fact]
    public void RoundTrip_WriteThenRead()
    {
        var originalTags = new MediaTagInfo
        {
            Title = "Round Trip Title",
            Artist = "Round Trip Artist",
            Album = "Round Trip Album",
            Year = 2025,
            TrackNumber = 5,
            TrackTotal = 10,
            Genre = "Pop",
            Comment = "A comment",
            Lyrics = "Some lyrics",
            Isrc = "USRC17607839",
        };

        var data = VorbisCommentWriter.Build(originalTags);
        var readTags = new MediaTagInfo();
        var result = VorbisCommentReader.TryParse(data, readTags);
        Assert.True(result);

        Assert.Equal("Round Trip Title", readTags.Title);
        Assert.Equal("Round Trip Artist", readTags.Artist);
        Assert.Equal("Round Trip Album", readTags.Album);
        Assert.Equal(2025, readTags.Year);
        Assert.Equal(5, readTags.TrackNumber);
        Assert.Equal(10, readTags.TrackTotal);
        Assert.Equal("Pop", readTags.Genre);
        Assert.Equal("A comment", readTags.Comment);
        Assert.Equal("Some lyrics", readTags.Lyrics);
        Assert.Equal("USRC17607839", readTags.Isrc);
    }

    [Fact]
    public void TryParse_UnicodeValues()
    {
        var data = BuildVorbisComment("Vendor", [
            "TITLE=日本語テスト",
            "ARTIST=Тест",
        ]);

        var tags = new MediaTagInfo();
        VorbisCommentReader.TryParse(data, tags);

        Assert.Equal("日本語テスト", tags.Title);
        Assert.Equal("Тест", tags.Artist);
    }

    private static byte[] BuildVorbisComment(string vendor, string[] comments)
    {
        var vendorBytes = Encoding.UTF8.GetBytes(vendor);
        var size = 4 + vendorBytes.Length + 4;
        foreach (var comment in comments)
        {
            size += 4 + Encoding.UTF8.GetByteCount(comment);
        }

        var result = new byte[size];
        var offset = 0;

        BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(offset), (uint)vendorBytes.Length);
        offset += 4;
        vendorBytes.CopyTo(result, offset);
        offset += vendorBytes.Length;

        BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(offset), (uint)comments.Length);
        offset += 4;

        foreach (var comment in comments)
        {
            var bytes = Encoding.UTF8.GetBytes(comment);
            BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(offset), (uint)bytes.Length);
            offset += 4;
            bytes.CopyTo(result, offset);
            offset += bytes.Length;
        }

        return result;
    }

    [Fact]
    public void TryParse_NumbersWithTotals()
    {
        var data = BuildVorbisComment("Vendor", ["TRACKNUMBER=3/12", "DISCNUMBER=1/2"]);

        var tags = new MediaTagInfo();
        Assert.True(VorbisCommentReader.TryParse(data, tags));

        Assert.Equal(3, tags.TrackNumber);
        Assert.Equal(12, tags.TrackTotal);
        Assert.Equal(1, tags.DiscNumber);
        Assert.Equal(2, tags.DiscTotal);
        Assert.Empty(tags.CustomFields);
    }

    [Fact]
    public void TryParse_ValuesThatDoNotParse_AreKeptAsCustomFields()
    {
        var data = BuildVorbisComment("Vendor", ["TRACKNUMBER=A1", "DATE=unknown", "BPM=120.5", "DISCTOTAL=?"]);

        var tags = new MediaTagInfo();
        Assert.True(VorbisCommentReader.TryParse(data, tags));

        Assert.Null(tags.TrackNumber);
        Assert.Null(tags.Year);
        Assert.Null(tags.Bpm);
        Assert.Null(tags.DiscTotal);
        Assert.Equal("A1", tags.CustomFields["TRACKNUMBER"]);
        Assert.Equal("unknown", tags.CustomFields["DATE"]);
        Assert.Equal("120.5", tags.CustomFields["BPM"]);
        Assert.Equal("?", tags.CustomFields["DISCTOTAL"]);
    }

    [Fact]
    public void RoundTrip_ValueThatDoesNotParse_IsWrittenBack()
    {
        // The writer rebuilds the comment from MediaTagInfo, so a value the reader drops is deleted from the file.
        var tags = new MediaTagInfo();
        VorbisCommentReader.TryParse(BuildVorbisComment("Vendor", ["TRACKNUMBER=A1"]), tags);

        var reread = new MediaTagInfo();
        VorbisCommentReader.TryParse(VorbisCommentWriter.Build(tags), reread);

        Assert.Equal("A1", reread.CustomFields["TRACKNUMBER"]);
    }

    [Fact]
    public void TryParse_VendorLengthAboveInt32MaxValue_ReturnsFalse()
    {
        var data = BuildVorbisComment("Vendor", ["TITLE=Title"]);
        BinaryPrimitives.WriteUInt32LittleEndian(data, 0xFFFF_FFF0);

        Assert.False(VorbisCommentReader.TryParse(data, new MediaTagInfo()));
    }

    [Fact]
    public void TryParse_PictureWithALengthAboveInt32MaxValue_IsSkipped()
    {
        var picture = new byte[40];
        BinaryPrimitives.WriteUInt32BigEndian(picture.AsSpan(4), 0xFFFF_FFF0); // MIME type length
        var data = BuildVorbisComment("Vendor", ["METADATA_BLOCK_PICTURE=" + Convert.ToBase64String(picture), "TITLE=Title"]);

        var tags = new MediaTagInfo();
        Assert.True(VorbisCommentReader.TryParse(data, tags));

        Assert.Equal("Title", tags.Title);
        Assert.Empty(tags.Pictures);
    }

    [Fact]
    public void RoundTrip_RepeatedComments_AreKept()
    {
        string[] comments =
        [
            "ARTIST=Alice", "ARTIST=Bob", "MOOD=Happy", "mood=Sad", "DESCRIPTION=First", "COMMENT=Second",
            "DATE=2024-07-26", "DATE=2020", "TRACKNUMBER=3", "TRACKNUMBER=4/10", "REPLAYGAIN_TRACK_GAIN=-1.00 dB", "REPLAYGAIN_TRACK_GAIN=-2.00 dB",
            "BPM=1", "BPM=2", "COMPILATION=1", "COMPILATION=0", "MUSICBRAINZ_ARTISTID=a", "MusicBrainz Artist Id=b", "ARTIST=Carol", "DATE=?", "DATE=??",
        ];
        var tags = ReadComments(BuildVorbisComment("Vendor", comments));
        Assert.Equal("Alice", tags.Artist);
        Assert.Equal("Happy", tags.CustomFields["MOOD"]);
        Assert.Equal(-1d, tags.ReplayGain?.TrackGain);

        tags.Title = "Title";
        var written = ReadRawComments(VorbisCommentWriter.Build(tags));
        Assert.Equal(["Alice", "Bob", "Carol"], GetValues(written, "ARTIST"));
        Assert.Equal(["Happy", "Sad"], GetValues(written, "MOOD"));
        Assert.Equal(["First", "Second"], GetValues(written, "COMMENT"));
        Assert.Equal(["2024-07-26", "?", "2020", "??"], GetValues(written, "DATE"));
        Assert.Equal(["3", "4/10"], GetValues(written, "TRACKNUMBER"));
        Assert.Equal(["-1.00 dB", "-2.00 dB"], GetValues(written, "REPLAYGAIN_TRACK_GAIN"));
        Assert.Equal(["1", "2"], GetValues(written, "BPM"));
        Assert.Equal(["1", "0"], GetValues(written, "COMPILATION"));
        Assert.Contains("MusicBrainz Artist Id=b", written);

        // The comments written are a fixed point
        Assert.Equal(written, ReadRawComments(VorbisCommentWriter.Build(ReadComments(VorbisCommentWriter.Build(tags)))));
    }

    [Fact]
    public void RoundTrip_ChangedField_ReplacesItsRepeatedComments()
    {
        var tags = ReadComments(BuildVorbisComment("Vendor", ["ARTIST=Alice", "ARTIST=Bob", "MOOD=Happy", "MOOD=Sad", "GENRE=Rock", "GENRE=Pop", "TRACKNUMBER=1", "TRACKNUMBER=2/3"]));
        tags.Artist = "Carol";
        tags.CustomFields.Remove("MOOD");
        tags.Genre = null;
        tags.TrackTotal = null;

        Assert.Equal(["ARTIST=Carol", "TRACKNUMBER=1"], ReadRawComments(VorbisCommentWriter.Build(tags)));
    }

    [Fact]
    public void RoundTrip_RepeatedTotalEqualToTheOneOfTheNumber_IsNotRepeated()
    {
        var tags = ReadComments(BuildVorbisComment("Vendor", ["TRACKNUMBER=3/12", "TRACKTOTAL=12"]));

        Assert.Equal(["TRACKNUMBER=3", "TRACKTOTAL=12"], ReadRawComments(VorbisCommentWriter.Build(tags)));
    }

    [Fact]
    public void RoundTrip_ReplayGainThatDoesNotParse_IsWrittenBack()
    {
        var tags = ReadComments(BuildVorbisComment("Vendor", ["REPLAYGAIN_TRACK_GAIN=loud"]));

        Assert.Equal("loud", tags.CustomFields["REPLAYGAIN_TRACK_GAIN"]);
        Assert.Equal(["REPLAYGAIN_TRACK_GAIN=loud"], ReadRawComments(VorbisCommentWriter.Build(tags)));
    }

    private static MediaTagInfo ReadComments(byte[] data)
    {
        var tags = new MediaTagInfo();
        Assert.True(VorbisCommentReader.TryParse(data, tags));
        return tags;
    }

    private static string[] GetValues(List<string> comments, string name)
        => [.. comments.Where(comment => comment.StartsWith(name + "=", StringComparison.OrdinalIgnoreCase)).Select(comment => comment[(name.Length + 1)..])];

    private static List<string> ReadRawComments(ReadOnlySpan<byte> data)
    {
        data = data[(4 + BinaryPrimitives.ReadInt32LittleEndian(data))..];
        var count = BinaryPrimitives.ReadInt32LittleEndian(data);
        data = data[4..];
        var comments = new List<string>();
        for (var i = 0; i < count; i++)
        {
            var length = BinaryPrimitives.ReadInt32LittleEndian(data);
            comments.Add(Encoding.UTF8.GetString(data.Slice(4, length)));
            data = data[(4 + length)..];
        }

        return comments;
    }

    [Theory]
    [InlineData("1", true)]
    [InlineData("true", true)]
    [InlineData("Yes", true)]
    [InlineData("0", false)]
    [InlineData("FALSE", false)]
    [InlineData("no", false)]
    public void TryParse_Compilation(string value, bool expected)
    {
        var tags = ReadComments(BuildVorbisComment("Vendor", ["COMPILATION=" + value]));
        Assert.Equal(expected, tags.IsCompilation);
        Assert.Empty(tags.CustomFields);
    }

    [Fact]
    public void RoundTrip_UnknownCompilation_IsWrittenBack()
    {
        var tags = ReadComments(BuildVorbisComment("Vendor", ["COMPILATION=unknown"]));
        Assert.Null(tags.IsCompilation);
        Assert.Equal(["COMPILATION=unknown"], ReadRawComments(VorbisCommentWriter.Build(tags)));
    }

    [Fact]
    public void RoundTrip_ReplayGain_KeepsItsPrecision()
    {
        var tags = ReadComments(BuildVorbisComment("Vendor", ["REPLAYGAIN_TRACK_GAIN=-1.234567 dB", "REPLAYGAIN_TRACK_PEAK=0.123456789", "REPLAYGAIN_ALBUM_GAIN=-6.5 dB"]));
        Assert.Equal(["REPLAYGAIN_TRACK_GAIN=-1.234567 dB", "REPLAYGAIN_TRACK_PEAK=0.123456789", "REPLAYGAIN_ALBUM_GAIN=-6.50 dB"], ReadRawComments(VorbisCommentWriter.Build(tags)));
    }

    [Fact]
    public void TryParse_PictureWithWhitespace_IsRead()
    {
        var base64 = Convert.ToBase64String(BuildPicture([1, 2, 3, 4, 5]));
        var tags = ReadComments(BuildVorbisComment("Vendor", ["metadata_block_picture= " + base64[..10] + "\r\n\t" + base64[10..] + "\n", "TITLE=Title"]));

        Assert.Equal("Title", tags.Title);
        var picture = Assert.Single(tags.Pictures);
        Assert.Equal([1, 2, 3, 4, 5], picture.Data);
        Assert.Equal("image/png", picture.MimeType);
    }

    [Theory]
    [InlineData("")]
    [InlineData("=")]
    [InlineData("\u00E9")]
    [InlineData("*")]
    [InlineData("AAAAA")]
    public void TryParse_PictureWithInvalidBase64_IsIgnored(string suffix)
    {
        // The length of the block is a multiple of 3, so its base64 value has no padding and any suffix makes it invalid.
        var base64 = suffix.Length == 0 ? "" : Convert.ToBase64String(BuildPicture([1, 2, 3])) + suffix;
        var tags = ReadComments(BuildVorbisComment("Vendor", ["ARTIST=Artist", "METADATA_BLOCK_PICTURE=" + base64, "TITLE=Title"]));

        Assert.Equal("Artist", tags.Artist);
        Assert.Equal("Title", tags.Title);
        Assert.Empty(tags.Pictures);
        Assert.Empty(tags.CustomFields);
    }

    [Theory]
    [InlineData(1, "==")]
    [InlineData(2, "=")]
    public void TryParse_PictureWithNonZeroUnusedBits_IsReadWhenConvertAcceptsIt(int length, string padding)
    {
        // The last character before the padding has unused bits. Convert ignores them on .NET 10, and rejects the value
        // when they are not zero on .NET 11. Base64.DecodeFromUtf8 rejects it on both.
        var data = new byte[length];
        var base64 = Convert.ToBase64String(BuildPicture(data));
        Assert.EndsWith("A" + padding, base64, StringComparison.Ordinal);
        base64 = base64[..^(padding.Length + 1)] + "B" + padding;

        var tags = ReadComments(BuildVorbisComment("Vendor", ["METADATA_BLOCK_PICTURE=" + base64, "TITLE=Title"]));
        Assert.Equal("Title", tags.Title);
        if (Environment.Version.Major >= 11)
        {
            Assert.Empty(tags.Pictures);
        }
        else
        {
            Assert.Equal(data, Assert.Single(tags.Pictures).Data);
        }
    }

    [Fact]
    public void TryParse_PictureWithInvalidUtf8_IsIgnored()
    {
        var data = BuildVorbisComment("Vendor", ["METADATA_BLOCK_PICTURE=" + Convert.ToBase64String(BuildPicture([1, 2, 3, 4])), "TITLE=Title"]);
        data[data.AsSpan().IndexOf("PICTURE="u8) + 20] = 0xFF;

        var tags = ReadComments(data);
        Assert.Equal("Title", tags.Title);
        Assert.Empty(tags.Pictures);
    }

    [Fact]
    public void TryParse_InvalidUtf8AroundTheSeparator_IsReplaced()
    {
        // 0xE2 0x82 is the start of a 3-byte sequence, which the separator does not complete
        var data = BuildVorbisComment("Vendor", ["mood__=__a=b", "TITLE=Title"]);
        var index = data.AsSpan().IndexOf("__=__"u8);
        data[index] = 0xE2;
        data[index + 1] = 0x82;
        data[index + 3] = 0x82;
        data[index + 4] = 0xFF;

        var tags = ReadComments(data);
        Assert.Equal("Title", tags.Title);
        Assert.Equal("\uFFFD\uFFFDa=b", tags.CustomFields["mood\uFFFD"]);
    }

    private static byte[] BuildPicture(byte[] data)
        => Formats.Flac.FlacPictureBlock.Build(new MediaPicture { MimeType = "image/png", Description = "d", Data = data });
}
