using Meziantou.Framework.MediaTags.Formats.Ogg;

namespace Meziantou.Framework.MediaTags.Tests;

public sealed class OggOpusTests
{
    private static string GetTestFilePath(string fileName) => Path.Combine("TestFiles", fileName);

    [Fact]
    public void ReadTags_BasicOpus()
    {
        var result = MediaFile.ReadTags(GetTestFilePath("basic.opus"));
        Assert.True(result.IsSuccess);

        var tags = result.Value;
        Assert.Equal(MediaFormat.OggOpus, tags.Format);
        Assert.Equal("Test Title", tags.Title);
        Assert.Equal("Test Artist", tags.Artist);
        Assert.Equal("Test Album", tags.Album);
        Assert.Equal(2024, tags.Year);
        Assert.NotNull(tags.Duration);
        Assert.InRange(tags.Duration.Value.TotalSeconds, 0.95, 1.1);
    }

    [Fact]
    public void WriteTags_RoundTrip()
    {
        var tempFile = Path.GetTempFileName() + ".opus";
        try
        {
            File.Copy(GetTestFilePath("basic.opus"), tempFile, overwrite: true);

            var newTags = new MediaTagInfo
            {
                Title = "New Opus Title",
                Artist = "New Opus Artist",
                Lyrics = "New Opus Lyrics",
                Isrc = "USRC17607839",
            };

            var writeResult = MediaFile.WriteTags(tempFile, newTags);
            Assert.True(writeResult.IsSuccess);

            var readResult = MediaFile.ReadTags(tempFile);
            Assert.True(readResult.IsSuccess);

            Assert.Equal("New Opus Title", readResult.Value.Title);
            Assert.Equal("New Opus Artist", readResult.Value.Artist);
            Assert.Equal("New Opus Lyrics", readResult.Value.Lyrics);
            Assert.Equal("USRC17607839", readResult.Value.Isrc);
        }
        finally
        {
            File.Delete(tempFile);
        }
    }

    [Fact]
    public void WriteTags_LargeCommentPacket_RoundTrip()
    {
        var tempFile = Path.GetTempFileName() + ".opus";
        try
        {
            File.Copy(GetTestFilePath("basic.opus"), tempFile, overwrite: true);

            var largeLyrics = new string('a', 80000);
            var newTags = new MediaTagInfo
            {
                Title = "Large Opus Title",
                Lyrics = largeLyrics,
            };

            var writeResult = MediaFile.WriteTags(tempFile, newTags);
            Assert.True(writeResult.IsSuccess);

            var readResult = MediaFile.ReadTags(tempFile);
            Assert.True(readResult.IsSuccess);

            Assert.Equal("Large Opus Title", readResult.Value.Title);
            Assert.Equal(largeLyrics, readResult.Value.Lyrics);
            Assert.True(ContainsContinuedPage(tempFile));
        }
        finally
        {
            File.Delete(tempFile);
        }
    }

    private static bool ContainsContinuedPage(string filePath)
    {
        using var stream = File.OpenRead(filePath);
        while (true)
        {
            var page = OggPage.Read(stream);
            if (page is null)
                return false;

            if ((page.HeaderType & OggPage.HeaderTypeContinued) != 0)
                return true;
        }
    }

    [Fact]
    public void ReadTags_AllFieldsOpus()
    {
        var result = MediaFile.ReadTags(GetTestFilePath("all_fields.opus"));
        Assert.True(result.IsSuccess);

        var tags = result.Value;
        Assert.Equal("All Fields Title", tags.Title);
        Assert.Equal("All Fields Artist", tags.Artist);
        Assert.Equal("All Fields Album", tags.Album);
        Assert.Equal("All Fields Album Artist", tags.AlbumArtist);
        Assert.Equal("Electronic", tags.Genre);
        Assert.Equal(2023, tags.Year);
        Assert.Equal(5, tags.TrackNumber);
        Assert.Equal(12, tags.TrackTotal);
        Assert.Equal(2, tags.DiscNumber);
        Assert.Equal(3, tags.DiscTotal);
        Assert.Equal("All Fields Composer", tags.Composer);
        Assert.Equal("All Fields Comment", tags.Comment);
    }

    [Fact]
    public void ReadTags_UnicodeOpus()
    {
        var result = MediaFile.ReadTags(GetTestFilePath("unicode.opus"));
        Assert.True(result.IsSuccess);
        Assert.Equal("Ünïcödé Títlé", result.Value.Title);
        Assert.Equal("Àrtïst 日本語", result.Value.Artist);
    }

    [Fact]
    public void ReadTags_EmptyOpus()
    {
        var result = MediaFile.ReadTags(GetTestFilePath("empty.opus"));
        Assert.True(result.IsSuccess);
        Assert.Null(result.Value.Title);
        Assert.Null(result.Value.Artist);
    }

    [Fact]
    public void WriteTags_CommentPacketHasNoFramingBit()
    {
        // An OpusTags packet ends at its last comment; a Vorbis framing bit here would be read as tag data.
        var tempFile = Path.GetTempFileName() + ".opus";
        try
        {
            File.Copy(GetTestFilePath("basic.opus"), tempFile, overwrite: true);

            Assert.True(MediaFile.WriteTags(tempFile, new MediaTagInfo { Title = "Opus Title" }).IsSuccess);

            var packet = OggPageInspector.FindPacket(File.ReadAllBytes(tempFile), "OpusTags"u8);
            Assert.NotNull(packet);
            Assert.NotEqual(0x01, packet[^1]);
            Assert.Equal("Opus Title", MediaFile.ReadTags(tempFile).Value.Title);
        }
        finally
        {
            File.Delete(tempFile);
        }
    }

    [Fact]
    public void WriteTags_ReplayGain_IsStoredAsR128Gains()
    {
        var file = File.ReadAllBytes(GetTestFilePath("basic.opus"));
        using var output = new MemoryStream();
        var gain = new ReplayGainInfo { TrackGain = -6.5, TrackPeak = 0.98, AlbumGain = -7.25, AlbumPeak = 1 };
        Assert.True(MediaFile.WriteTags(new MemoryStream(file), output, new MediaTagInfo { ReplayGain = gain }, MediaFormat.OggOpus).IsSuccess);

        var packet = Encoding.UTF8.GetString(OggPageInspector.FindPacket(output.ToArray(), "OpusTags"u8)!);
        Assert.Contains("R128_TRACK_GAIN=-2944", packet);
        Assert.Contains("R128_ALBUM_GAIN=-3136", packet);
        Assert.DoesNotContain("REPLAYGAIN_TRACK_GAIN", packet);
        Assert.DoesNotContain("REPLAYGAIN_ALBUM_GAIN", packet);
        output.Position = 0;
        Assert.Equal(gain, MediaFile.ReadTags(output, MediaFormat.OggOpus).Value.ReplayGain);
    }

    [Fact]
    public void WriteTags_EveryOutputPageHasTheChecksumItDeclares()
    {
        var tempFile = Path.GetTempFileName() + ".opus";
        try
        {
            File.Copy(GetTestFilePath("basic.opus"), tempFile, overwrite: true);

            Assert.True(MediaFile.WriteTags(tempFile, new MediaTagInfo { Title = "Checksummed" }).IsSuccess);

            var pages = OggPageInspector.ReadPages(File.ReadAllBytes(tempFile));
            Assert.NotEmpty(pages);
            foreach (var page in pages)
            {
                Assert.Equal(page.StoredChecksum, Meziantou.Framework.MediaTags.Internals.OggCrc32.Compute(page.BytesWithZeroedChecksum));
            }
        }
        finally
        {
            File.Delete(tempFile);
        }
    }

    [Fact]
    public void WriteTags_PageWithAWrongChecksum_IsRefused()
    {
        // Every written page gets a fresh checksum, so a corrupt audio page would come out looking valid and a
        // player that skips it today would decode it.
        var bytes = File.ReadAllBytes(GetTestFilePath("basic.opus"));
        bytes[^1] ^= 0xFF;

        using var input = new MemoryStream(bytes);
        using var output = new MemoryStream();
        var result = MediaFile.WriteTags(input, output, new MediaTagInfo { Title = "Title" }, MediaFormat.OggOpus);

        Assert.False(result.IsSuccess);
        Assert.Equal(MediaTagError.CorruptFile, result.Error);

        input.Position = 0;
        Assert.True(MediaFile.ReadTags(input, MediaFormat.OggOpus).IsSuccess);
    }

    [Fact]
    public void ReadTags_NotAnOggFile_ReturnsSuccessWithNoTags()
    {
        using var stream = new MemoryStream([0x01, 0x02, 0x03, 0x04, 0x05, 0x06, 0x07, 0x08]);

        var result = MediaFile.ReadTags(stream, MediaFormat.OggOpus);

        Assert.True(result.IsSuccess);
        Assert.Null(result.Value.Title);
    }

    private static byte[] BuildPage(uint serial, uint sequence, long granule, byte headerType, byte[] segmentTable, byte[] data)
        => new Meziantou.Framework.MediaTags.Formats.Ogg.OggPage { SerialNumber = serial, PageSequenceNumber = sequence, GranulePosition = granule, HeaderType = headerType, SegmentTable = segmentTable, Data = data }.Serialize();

    /// <summary>Copies the pages of a file, with another serial number and with the audio pages moved by a number of samples.</summary>
    private static byte[] CopyPages(byte[] file, uint serial, long granuleOffset)
        => [.. OggPageInspector.ReadPages(file).SelectMany(page => BuildPage(serial, page.SequenceNumber, page.GranulePosition > 0 ? page.GranulePosition + granuleOffset : page.GranulePosition, page.HeaderType, page.SegmentTable, page.Data))];

    private static double? ReadSeconds(byte[] file, MediaFormat format) => MediaFile.ReadTags(new MemoryStream(file), format).Value.Duration?.TotalSeconds;

    [Theory]
    [InlineData("basic.opus", MediaFormat.OggOpus)]
    [InlineData("basic.ogg", MediaFormat.OggVorbis)]
    public void ReadTags_Duration(string fileName, MediaFormat format)
    {
        var file = File.ReadAllBytes(GetTestFilePath(fileName));
        Assert.Equal(1d, ReadSeconds(file, format)!.Value, 0.01);
        var duration = ReadSeconds(file, format)!.Value;

        // The position of the first sample is not a part of the duration. It is only known to within the samples removed from
        // the end of the stream when the first audio page is also the last one.
        Assert.Equal(duration, ReadSeconds(CopyPages(file, 1, 480_000), format)!.Value, 0.02);

        // A chain of streams, the last of which starts at another position
        byte[] chain = [.. CopyPages(file, 1, 0), .. CopyPages(file, 2, 0), .. CopyPages(file, 3, 48_000)];
        Assert.Equal(duration * 3, ReadSeconds(chain, format)!.Value, 0.02);

        // The duration of a part of the chain is unknown
        Assert.Null(ReadSeconds([.. chain, .. "junk"u8], format));
        Assert.Null(ReadSeconds([.. chain, .. BuildPage(4, 0, 0, 2, [4], "Skel"u8.ToArray())], format));
    }

    [Fact]
    public void ReadTags_MultiplexedStreams_CountsTheDurationOnce()
    {
        var opus = OggPageInspector.ReadPages(File.ReadAllBytes(GetTestFilePath("basic.opus")));
        byte[] Copy(int index, uint serial) => BuildPage(serial, opus[index].SequenceNumber, opus[index].GranulePosition, opus[index].HeaderType, opus[index].SegmentTable, opus[index].Data);
        byte[] file = [.. Enumerable.Range(0, opus.Count).SelectMany(index => (byte[])[.. Copy(index, 1), .. Copy(index, 2)])];

        Assert.Equal(1d, ReadSeconds(file, MediaFormat.OggOpus)!.Value, 0.01);
    }

    [Fact]
    public void WriteTags_ManyShortPackets()
    {
        var pages = OggPageInspector.ReadPages(File.ReadAllBytes(GetTestFilePath("basic.opus")));
        var file = new List<byte>();
        file.AddRange(BuildPage(1, 0, 0, 2, pages[0].SegmentTable, pages[0].Data));
        file.AddRange(BuildPage(1, 1, 0, 0, pages[1].SegmentTable, pages[1].Data));
        var count = 0;
        for (uint sequence = 2; count < 70_000; sequence++)
        {
            var packets = Math.Min(255, 70_000 - count);
            count += packets;
            file.AddRange(BuildPage(1, sequence, count * 960L, (byte)(count == 70_000 ? 4 : 0), [.. Enumerable.Repeat((byte)3, packets)], [.. Enumerable.Range(0, packets).SelectMany(_ => (byte[])[0xF8, 0xFF, 0xFE])]));
        }

        using var output = new MemoryStream();
        var result = MediaFile.WriteTags(new MemoryStream([.. file]), output, new MediaTagInfo { Title = "Title" }, MediaFormat.OggOpus);
        Assert.True(result.IsSuccess, result.ErrorMessage);
        Assert.Equal(ReadSeconds([.. file], MediaFormat.OggOpus), ReadSeconds(output.ToArray(), MediaFormat.OggOpus));
        Assert.InRange(ReadSeconds([.. file], MediaFormat.OggOpus)!.Value, 1399.9, 1400);
    }

    [Fact]
    public void WriteTags_AudioPacketsSharingTheCommentPages_ArePreserved()
    {
        // The pages from the comment packet to the next packet that starts a page are rebuilt from their packets,
        // so the audio packets in this window must come out unchanged, as must the pages after it.
        var opus = File.ReadAllBytes(GetTestFilePath("basic.opus"));
        var head = OggPageInspector.ReadPages(opus)[0];
        var tags = OggPageInspector.FindPacket(opus, "OpusTags"u8)!;
        byte[] packetA = [0xF8, 0xFF, 0xFE];
        var packetB = Enumerable.Range(0, 265).Select(i => (byte)i).ToArray();
        var packetC = Enumerable.Range(0, 20).Select(i => (byte)(i + 100)).ToArray();
        var packetD = Enumerable.Range(0, 30).Select(i => (byte)(i + 200)).ToArray();
        byte[] tagsLacing = [.. Enumerable.Repeat((byte)255, tags.Length / 255), (byte)(tags.Length % 255)];

        byte[] file =
        [
            .. BuildPage(1, 0, 0, 2, head.SegmentTable, head.Data),
            .. BuildPage(1, 1, 960, 0, [.. tagsLacing, 3, 255], [.. tags, .. packetA, .. packetB.AsSpan(0, 255)]),
            .. BuildPage(1, 2, 2880, 1, [10, 20], [.. packetB.AsSpan(255), .. packetC]),
            .. BuildPage(1, 3, 3840, 4, [30], packetD),
        ];

        using var output = new MemoryStream();
        var result = MediaFile.WriteTags(new MemoryStream(file), output, new MediaTagInfo { Title = "Title" }, MediaFormat.OggOpus);
        Assert.True(result.IsSuccess, result.ErrorMessage);

        var written = output.ToArray();
        var packets = OggPageInspector.ReadPackets(written);
        Assert.HasCount(6, packets);
        Assert.Equal(head.Data, packets[0]);
        Assert.True(packets[1].AsSpan().StartsWith("OpusTags"u8));
        Assert.Equal(packetA, packets[2]);
        Assert.Equal(packetB, packets[3]);
        Assert.Equal(packetC, packets[4]);
        Assert.Equal(packetD, packets[5]);
        Assert.Equal("Title", MediaFile.ReadTags(new MemoryStream(written), MediaFormat.OggOpus).Value.Title);

        var lastPage = OggPageInspector.ReadPages(written)[^1];
        Assert.Equal(packetD, lastPage.Data);
        Assert.Equal(3840, lastPage.GranulePosition);
    }

    [Theory]
    [InlineData(0x01, true)]
    [InlineData(0xFF, true)]
    [InlineData(0x00, false)]
    [InlineData(0x02, false)]
    public void WriteTags_DataAfterTheComments(byte firstByte, bool isKept)
    {
        var opus = File.ReadAllBytes(GetTestFilePath("basic.opus"));
        var head = OggPageInspector.ReadPages(opus)[0];
        byte[] data = [firstByte, .. Enumerable.Range(0, 30).Select(i => (byte)i)];
        byte[] tags = [.. "OpusTags"u8, 1, 0, 0, 0, (byte)'v', 1, 0, 0, 0, 7, 0, 0, 0, .. "TITLE=A"u8, .. data];
        byte[] file = [.. BuildPage(1, 0, 0, 2, head.SegmentTable, head.Data), .. BuildPage(1, 1, 0, 0, [(byte)tags.Length], tags), .. BuildPage(1, 2, 960, 4, [3], [0xF8, 0xFF, 0xFE])];

        for (var i = 0; i < 2; i++)
        {
            var read = MediaFile.ReadTags(new MemoryStream(file), MediaFormat.OggOpus).Value;
            read.Title = "New title " + i;
            using var output = new MemoryStream();
            Assert.True(MediaFile.WriteTags(new MemoryStream(file), output, read, MediaFormat.OggOpus).IsSuccess);
            file = output.ToArray();
            Assert.Equal(isKept, OggPageInspector.FindPacket(file, "OpusTags"u8)!.AsSpan().EndsWith(data));
            Assert.Equal("New title " + i, MediaFile.ReadTags(new MemoryStream(file), MediaFormat.OggOpus).Value.Title);
        }
    }
}
