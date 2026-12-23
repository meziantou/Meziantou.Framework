using Meziantou.Framework.MediaTags.Formats.Id3v1;

namespace Meziantou.Framework.MediaTags.Tests;

public sealed class Mp3Id3v1Tests
{
    private static string GetTestFilePath(string fileName) => Path.Combine("TestFiles", fileName);

    [Fact]
    public void ReadTags_Id3v1Only()
    {
        var result = MediaFile.ReadTags(GetTestFilePath("id3v1_only.mp3"));
        Assert.True(result.IsSuccess);

        var tags = result.Value;
        Assert.Equal("ID3v1 Title", tags.Title);
        Assert.Equal("ID3v1 Artist", tags.Artist);
        Assert.Equal("ID3v1 Album", tags.Album);
        Assert.Equal(2024, tags.Year);
        Assert.Equal("Pop", tags.Genre);
        Assert.Equal(7, tags.TrackNumber);
    }

    [Fact]
    public void ParseTag_HandCrafted_BasicFields()
    {
        // Build a 128-byte ID3v1 tag by hand
        var tag = new byte[128];
        tag[0] = (byte)'T';
        tag[1] = (byte)'A';
        tag[2] = (byte)'G';

        // Title (30 bytes at offset 3)
        System.Text.Encoding.ASCII.GetBytes("Hello World").CopyTo(tag.AsSpan(3));
        // Artist (30 bytes at offset 33)
        System.Text.Encoding.ASCII.GetBytes("Artist Name").CopyTo(tag.AsSpan(33));
        // Album (30 bytes at offset 63)
        System.Text.Encoding.ASCII.GetBytes("Album Name").CopyTo(tag.AsSpan(63));
        // Year (4 bytes at offset 93)
        System.Text.Encoding.ASCII.GetBytes("2025").CopyTo(tag.AsSpan(93));
        // Comment (28 bytes at offset 97) + zero byte + track
        System.Text.Encoding.ASCII.GetBytes("A comment").CopyTo(tag.AsSpan(97));
        tag[125] = 0;
        tag[126] = 5; // Track 5
        // Genre
        tag[127] = 17; // Rock

        var tags = new MediaTagInfo();
        var success = Id3v1Reader.TryParseTag(tag, tags);
        Assert.True(success);
        Assert.Equal("Hello World", tags.Title);
        Assert.Equal("Artist Name", tags.Artist);
        Assert.Equal("Album Name", tags.Album);
        Assert.Equal(2025, tags.Year);
        Assert.Equal("A comment", tags.Comment);
        Assert.Equal(5, tags.TrackNumber);
        Assert.Equal("Rock", tags.Genre);
    }

    [Fact]
    public void BuildTag_CommentEndingWithZeroAndNonZeroBytes_DoesNotReadBackAsATrackNumber()
    {
        // Bytes 28 and 29 of a 30-byte comment are where ID3v1.1 stores a zero byte and the track number
        var tag = Id3v1Writer.BuildTag(new MediaTagInfo { Comment = new string('a', 28) + "\0\u0003" });

        var tags = new MediaTagInfo();
        Assert.True(Id3v1Reader.TryParseTag(tag, tags));
        Assert.Null(tags.TrackNumber);
        Assert.Equal(new string('a', 28), tags.Comment);
    }

    [Fact]
    public void ParseTag_NoTagMagic_ReturnsFalse()
    {
        var data = new byte[128];
        data[0] = (byte)'X';
        data[1] = (byte)'Y';
        data[2] = (byte)'Z';

        var tags = new MediaTagInfo();
        Assert.False(Id3v1Reader.TryParseTag(data, tags));
    }

    [Fact]
    public void ParseTag_TooShort_ReturnsFalse()
    {
        var tags = new MediaTagInfo();
        Assert.False(Id3v1Reader.TryParseTag(new byte[10], tags));
    }

    [Fact]
    public void ReadTags_Text_EndsAtTheFirstNullCharacter()
    {
        var tag = new byte[128];
        "TAG"u8.CopyTo(tag);
        "Title  \0junkjunk"u8.CopyTo(tag.AsSpan(3));
        "\0junk"u8.CopyTo(tag.AsSpan(33));
        "Comment\0junk"u8.CopyTo(tag.AsSpan(97));
        tag[126] = 7;

        var tags = MediaFile.ReadTags(new MemoryStream([0xFF, 0xFB, 0x90, 0x00, .. new byte[413], .. tag]), MediaFormat.Mp3).Value;
        Assert.Equal("Title", tags.Title);
        Assert.Null(tags.Artist);
        Assert.Equal("Comment", tags.Comment);
        Assert.Equal(7, tags.TrackNumber);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ReadAndWriteTags_ApeTagBeforeALyrics3Tag(bool isVersion2)
    {
        byte[] audio = [0xFF, 0xFB, 0x90, 0x00, .. new byte[413]];
        var version2 = Encoding.ASCII.GetBytes("LYRICSBEGINLYR00011[00:01]LineETT00005TitleEAL00005Album");
        byte[] lyrics3 = isVersion2
            ? [.. version2, .. Encoding.ASCII.GetBytes(version2.Length.ToString("D6", CultureInfo.InvariantCulture)), .. "LYRICS200"u8]
            : [.. "LYRICSBEGIN[00:01]LineLYRICSEND"u8];
        var id3v1 = new byte[128];
        "TAGId3v1 title"u8.CopyTo(id3v1);
        id3v1[127] = 0xFF;

        byte[] item = [1, 0, 0, 0, 0, 0, 0, 0, .. "Title\0X"u8];
        byte[] ape = [.. item, .. "APETAGEX"u8, 0xD0, 7, 0, 0, (byte)(item.Length + 32), 0, 0, 0, 1, 0, 0, 0, .. new byte[12]];

        byte[] file = [.. audio, .. ape, .. lyrics3, .. id3v1];
        var tags = MediaFile.ReadTags(new MemoryStream(file), MediaFormat.Mp3).Value;
        Assert.Equal("X", tags.Title);
        Assert.Equal("[00:01]Line", tags.Lyrics);
        Assert.Equal(isVersion2 ? "Album" : null, tags.Album);

        using var output = new MemoryStream();
        tags.Artist = "Artist";
        Assert.True(MediaFile.WriteTags(new MemoryStream(file), output, tags, MediaFormat.Mp3).IsSuccess);
        Assert.True(output.ToArray().AsSpan().IndexOf("LYRICSBEGIN"u8) < 0);
        output.Position = 0;
        Assert.Equal("[00:01]Line", MediaFile.ReadTags(output, MediaFormat.Mp3).Value.Lyrics);

        using var removed = new MemoryStream();
        Assert.True(MediaFile.RemoveTags(new MemoryStream(file), removed, MediaFormat.Mp3).IsSuccess);
        Assert.Equal(audio, removed.ToArray());

        // Without the ID3v1 title and the APE tag, the title is the one of the Lyrics3 tag
        var lyrics3Tags = MediaFile.ReadTags(new MemoryStream([.. audio, .. lyrics3, .. id3v1]), MediaFormat.Mp3).Value;
        Assert.Equal(isVersion2 ? "Title" : "Id3v1 title", lyrics3Tags.Title);
    }
}
