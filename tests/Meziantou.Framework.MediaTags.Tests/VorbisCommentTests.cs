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
        Assert.Contains("CUSTOMFIELD", tags.CustomFields);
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

    [Theory]
    [InlineData("TRACKNUMBER=3", "TRACKNUMBER=3")]
    [InlineData("TRACKTOTAL=12", "TRACKTOTAL=12")]
    [InlineData("DISCNUMBER=1", "DISCNUMBER=1")]
    [InlineData("DISCTOTAL=2", "DISCTOTAL=2")]
    [InlineData("TRACKTOTAL=12", "TOTALTRACKS=12")]
    [InlineData("TRACKNUMBER=3", "TRACKTOTAL=12", "TRACKNUMBER=3/12", "TRACKTOTAL=12", "TRACKNUMBER=3")]
    [InlineData("DISCNUMBER=1", "DISCTOTAL=2", "DISCNUMBER=1/2", "DISCTOTAL=3", "DISCTOTAL=2")]
    public void RoundTrip_RepeatedEqualPositions_AreKept(params string[] comments)
    {
        foreach (var commentsPerBlock in new[] { comments.Length, 1 })
        {
            var tags = new MediaTagInfo();
            foreach (var block in comments.Chunk(commentsPerBlock))
            {
                Assert.True(VorbisCommentReader.TryParseBlock(BuildVorbisComment("Vendor", block), tags));
            }

            VorbisCommentReader.SetRepeatedCommentValues(tags);
            for (var i = 0; i < 2; i++)
            {
                var written = VorbisCommentWriter.Build(tags);
                Assert.Equal(comments, ReadRawComments(written));
                tags = ReadComments(written);
            }
        }
    }

    [Theory]
    [InlineData("TRACKNUMBER=/12", "TRACKNUMBER=/12")]
    [InlineData("TRACKNUMBER=/12", "TRACKNUMBER=3", "TRACKNUMBER=/12")]
    [InlineData("TRACKNUMBER=3/12", "TRACKNUMBER=3/12")]
    [InlineData("DISCNUMBER=1", "DISCNUMBER=1/2", "DISCNUMBER=1/2")]
    public void RoundTrip_RepeatedPositionsWithATotal_AreAFixedPoint(params string[] comments)
    {
        var written = VorbisCommentWriter.Build(ReadComments(BuildVorbisComment("Vendor", comments)));
        Assert.Equal(ReadRawComments(written), ReadRawComments(VorbisCommentWriter.Build(ReadComments(written))));
    }

    [Fact]
    public void RoundTrip_ChangedPosition_ReplacesItsRepeatedEqualComments()
    {
        var tags = ReadComments(BuildVorbisComment("Vendor", ["TRACKNUMBER=3", "TRACKNUMBER=3", "DISCTOTAL=2", "DISCTOTAL=2"]));
        tags.TrackNumber = 4;
        tags.DiscTotal = null;

        Assert.Equal(["TRACKNUMBER=4"], ReadRawComments(VorbisCommentWriter.Build(tags)));
    }

    [Fact]
    public void TryParse_TotalAndYearAliases()
    {
        var tags = ReadComments(BuildVorbisComment("Vendor", ["TRACKNUMBER=3", "TOTALTRACKS=12", "DISCNUMBER=1", "TotalDiscs=2", "YEAR=1999"]));

        Assert.Equal(3, tags.TrackNumber);
        Assert.Equal(12, tags.TrackTotal);
        Assert.Equal(1, tags.DiscNumber);
        Assert.Equal(2, tags.DiscTotal);
        Assert.Equal(1999, tags.Year);
        Assert.Empty(tags.CustomFields);
        Assert.Equal(["DATE=1999", "TRACKNUMBER=3", "TRACKTOTAL=12", "DISCNUMBER=1", "DISCTOTAL=2"], ReadRawComments(VorbisCommentWriter.Build(tags)));
    }

    [Theory]
    [InlineData("TOTALTRACKS=12", "TOTALDISCS=2", "YEAR=1999", "TRACKTOTAL=15", "DISCTOTAL=3", "DATE=2001-02-03")]
    [InlineData("TRACKTOTAL=15", "DISCTOTAL=3", "DATE=2001-02-03", "TOTALTRACKS=12", "TOTALDISCS=2", "YEAR=1999")]
    [InlineData("TOTALTRACKS=12", "TOTALDISCS=2", "YEAR=1999", "TRACKNUMBER=1/15", "DISCNUMBER=1/3", "DATE=2001-02-03")]
    public void TryParse_TotalAndYearAliases_MainNamesWin(params string[] comments)
    {
        var tags = ReadComments(BuildVorbisComment("Vendor", comments));

        Assert.Equal(15, tags.TrackTotal);
        Assert.Equal(3, tags.DiscTotal);
        Assert.Equal(2001, tags.Year);
        Assert.Empty(tags.CustomFields);

        // The other values are kept as long as the properties do not change
        tags.Title = "Title";
        var written = ReadRawComments(VorbisCommentWriter.Build(tags));
        Assert.Equal(["15"], GetValues(written, "TRACKTOTAL"));
        Assert.Equal(["12"], GetValues(written, "TOTALTRACKS"));
        Assert.Equal(["3"], GetValues(written, "DISCTOTAL"));
        Assert.Equal(["2"], GetValues(written, "TOTALDISCS"));
        Assert.Equal(["2001-02-03"], GetValues(written, "DATE"));
        Assert.Equal(["1999"], GetValues(written, "YEAR"));
    }

    [Theory]
    [InlineData("TOTALTRACKS=12", "TOTALDISCS=2", "YEAR=1999")]
    [InlineData("TOTALTRACKS=12", "TOTALDISCS=2", "YEAR=1999", "TRACKTOTAL=13", "DISCTOTAL=3", "DATE=2001-02-03")]
    [InlineData("TOTALTRACKS=12", "TOTALDISCS=2", "YEAR=1999", "TRACKTOTAL=12", "DISCTOTAL=2", "DATE=1999")]
    public void RoundTrip_ChangedTotalsAndYear_ReplaceTheirAliases(params string[] comments)
    {
        var tags = ReadComments(BuildVorbisComment("Vendor", comments));
        tags.TrackTotal = 15;
        tags.DiscTotal = 4;
        tags.Year = 2020;
        Assert.Equal(["DATE=2020", "TRACKTOTAL=15", "DISCTOTAL=4"], ReadRawComments(VorbisCommentWriter.Build(tags)));

        tags.TrackTotal = null;
        tags.DiscTotal = null;
        tags.Year = null;
        Assert.Empty(ReadRawComments(VorbisCommentWriter.Build(tags)));
    }

    [Fact]
    public void RoundTrip_AliasThatDoesNotParse_IsWrittenBack()
    {
        string[] comments = ["TOTALTRACKS=many", "TOTALDISCS=?", "YEAR=unknown"];
        var tags = ReadComments(BuildVorbisComment("Vendor", comments));

        Assert.Null(tags.TrackTotal);
        Assert.Null(tags.DiscTotal);
        Assert.Null(tags.Year);
        Assert.Equal("many", tags.CustomFields["TOTALTRACKS"]);
        Assert.Equal(comments, ReadRawComments(VorbisCommentWriter.Build(tags)));
    }

    [Fact]
    public void RoundTrip_ReplayGainThatDoesNotParse_IsWrittenBack()
    {
        var tags = ReadComments(BuildVorbisComment("Vendor", ["REPLAYGAIN_TRACK_GAIN=loud"]));

        Assert.Equal("loud", tags.CustomFields["REPLAYGAIN_TRACK_GAIN"]);
        Assert.Equal(["REPLAYGAIN_TRACK_GAIN=loud"], ReadRawComments(VorbisCommentWriter.Build(tags)));
    }

    [Fact]
    public void Opus_R128Gains_AreReplayGains()
    {
        // RFC 7845: 1/256 dB, relative to -23 LUFS. The reference of ReplayGain is -18 LUFS.
        string[] comments = ["REPLAYGAIN_TRACK_GAIN=-1.00 dB", "r128_track_gain=-573", "R128_ALBUM_GAIN=+111", "REPLAYGAIN_TRACK_PEAK=0.500000", "R128_TRACK_GAIN=1"];
        var tags = ReadComments(BuildVorbisComment("Vendor", comments), isOpus: true);

        Assert.Equal(new ReplayGainInfo { TrackGain = 5 - (573 / 256d), AlbumGain = 5 + (111 / 256d), TrackPeak = 0.5 }, tags.ReplayGain);
        Assert.Empty(tags.CustomFields);

        tags.Title = "Title";
        Assert.Equal(["TITLE=Title", "R128_TRACK_GAIN=-573", "REPLAYGAIN_TRACK_PEAK=0.500000", "R128_ALBUM_GAIN=111"], ReadRawComments(VorbisCommentWriter.Build(tags, isOpus: true)));

        tags.ReplayGain = new ReplayGainInfo { TrackGain = -3.21 };
        var written = VorbisCommentWriter.Build(tags, isOpus: true);
        Assert.Equal(["TITLE=Title", "R128_TRACK_GAIN=-2102"], ReadRawComments(written));
        Assert.Equal(-3.21, ReadComments(written, isOpus: true).ReplayGain!.Value.TrackGain!.Value, 1 / 512d);

        tags.ReplayGain = null;
        Assert.Equal(["TITLE=Title"], ReadRawComments(VorbisCommentWriter.Build(tags, isOpus: true)));
    }

    [Theory]
    [InlineData("REPLAYGAIN_TRACK_GAIN=5.00 dB", "R128_TRACK_GAIN=0")]
    [InlineData("REPLAYGAIN_TRACK_GAIN=-123.00 dB", "R128_TRACK_GAIN=-32768")]
    [InlineData("REPLAYGAIN_TRACK_GAIN=-124.00 dB", "REPLAYGAIN_TRACK_GAIN=-124.00 dB")] // Out of the range of R128
    [InlineData("REPLAYGAIN_TRACK_GAIN=133.00 dB", "REPLAYGAIN_TRACK_GAIN=133.00 dB")]
    [InlineData("REPLAYGAIN_TRACK_GAIN=NaN dB", "REPLAYGAIN_TRACK_GAIN=NaN dB")]
    [InlineData("REPLAYGAIN_TRACK_GAIN=loud", "REPLAYGAIN_TRACK_GAIN=loud")]
    [InlineData("R128_TRACK_GAIN=32768", "R128_TRACK_GAIN=32768")] // Not a valid value, so it is a custom field
    [InlineData("R128_TRACK_GAIN=-1.5", "R128_TRACK_GAIN=-1.5")]
    [InlineData("R128_TRACK_GAIN= 1", "R128_TRACK_GAIN= 1")]
    [InlineData("R128_TRACK_GAIN=1\0", "R128_TRACK_GAIN=1\0")]
    public void Opus_RoundTrip_Gain(string comment, string expected)
    {
        var tags = ReadComments(BuildVorbisComment("Vendor", [comment]), isOpus: true);
        Assert.Equal([expected], ReadRawComments(VorbisCommentWriter.Build(tags, isOpus: true)));
    }

    [Fact]
    public void Opus_CustomFieldsNamedLikeAGain_AreOnlyWrittenWithoutTheGain()
    {
        var tags = new MediaTagInfo { CustomFields = { ["r128_track_gain"] = "1", ["REPLAYGAIN_TRACK_GAIN"] = "loud", ["R128_ALBUM_GAIN"] = "2" } };
        tags.ReplayGain = new ReplayGainInfo { TrackGain = 5 };

        Assert.Equal(["R128_TRACK_GAIN=0", "R128_ALBUM_GAIN=2"], ReadRawComments(VorbisCommentWriter.Build(tags, isOpus: true)));
    }

    [Fact]
    public void R128Gains_AreCustomFields_InTheOtherFormats()
    {
        string[] comments = ["REPLAYGAIN_TRACK_GAIN=-3.21 dB", "R128_TRACK_GAIN=-573"];
        var tags = ReadComments(BuildVorbisComment("Vendor", comments));

        Assert.Equal(-3.21, tags.ReplayGain?.TrackGain);
        Assert.Equal("-573", tags.CustomFields["R128_TRACK_GAIN"]);
        Assert.Equal(comments, ReadRawComments(VorbisCommentWriter.Build(tags)));
    }

    private static MediaTagInfo ReadComments(byte[] data, bool isOpus = false)
    {
        var tags = new MediaTagInfo();
        Assert.True(VorbisCommentReader.TryParse(data, tags, isOpus));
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
    [InlineData(1, 'B', "==")]
    [InlineData(1, 'P', "==")]
    [InlineData(1, 'P', " =\r\n= ")]
    [InlineData(2, 'B', "=")]
    [InlineData(2, 'D', "=")]
    [InlineData(2, 'D', "\t=\n")]
    public void TryParse_PictureWithNonZeroUnusedBits_IsRead(int length, char lastCharacter, string padding)
    {
        // The last character before the padding has 4 unused bits with two padding characters, and 2 with one
        var data = new byte[length];
        var base64 = Convert.ToBase64String(BuildPicture(data)).TrimEnd('=');
        Assert.EndsWith("A", base64, StringComparison.Ordinal);
        base64 = base64[..^1] + lastCharacter + padding;

        var tags = ReadComments(BuildVorbisComment("Vendor", ["METADATA_BLOCK_PICTURE=" + base64, "TITLE=Title"]));
        Assert.Equal("Title", tags.Title);
        Assert.Equal(data, Assert.Single(tags.Pictures).Data);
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
