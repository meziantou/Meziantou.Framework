using Meziantou.Framework.MediaTags.Formats.Ogg;

namespace Meziantou.Framework.MediaTags.Tests;

public sealed class OggVorbisTests
{
    private static string GetTestFilePath(string fileName) => Path.Combine("TestFiles", fileName);

    [Fact]
    public void ReadTags_BasicOgg()
    {
        var result = MediaFile.ReadTags(GetTestFilePath("basic.ogg"));
        Assert.True(result.IsSuccess);

        var tags = result.Value;
        Assert.Equal(MediaFormat.OggVorbis, tags.Format);
        Assert.Equal("Test Title", tags.Title);
        Assert.Equal("Test Artist", tags.Artist);
        Assert.Equal("Test Album", tags.Album);
        Assert.Equal(2024, tags.Year);
        Assert.Equal("Rock", tags.Genre);
        Assert.Equal(3, tags.TrackNumber);
    }

    [Fact]
    public void ReadTags_UnicodeOgg()
    {
        var result = MediaFile.ReadTags(GetTestFilePath("unicode.ogg"));
        Assert.True(result.IsSuccess);

        var tags = result.Value;
        Assert.Equal("日本語テスト", tags.Title);
        Assert.Equal("Тест Артист", tags.Artist);
        Assert.Equal("Tëst Àlbüm", tags.Album);
    }

    [Fact]
    public void ReadTags_EmptyOgg()
    {
        var result = MediaFile.ReadTags(GetTestFilePath("empty.ogg"));
        Assert.True(result.IsSuccess);
    }

    [Fact]
    public void ReadTags_AllFieldsOgg()
    {
        var result = MediaFile.ReadTags(GetTestFilePath("all_fields.ogg"));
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
        Assert.Equal("2023 Test", tags.Copyright);
    }

    [Fact]
    public void WriteTags_RoundTrip()
    {
        var tempFile = Path.GetTempFileName() + ".ogg";
        try
        {
            File.Copy(GetTestFilePath("basic.ogg"), tempFile, overwrite: true);

            var newTags = new MediaTagInfo
            {
                Title = "New OGG Title",
                Artist = "New OGG Artist",
                Year = 2025,
                TrackNumber = 4,
                Lyrics = "New OGG Lyrics",
                Isrc = "USRC17607839",
            };

            var writeResult = MediaFile.WriteTags(tempFile, newTags);
            Assert.True(writeResult.IsSuccess);

            var readResult = MediaFile.ReadTags(tempFile);
            Assert.True(readResult.IsSuccess);

            Assert.Equal("New OGG Title", readResult.Value.Title);
            Assert.Equal("New OGG Artist", readResult.Value.Artist);
            Assert.Equal(2025, readResult.Value.Year);
            Assert.Equal(4, readResult.Value.TrackNumber);
            Assert.Equal("New OGG Lyrics", readResult.Value.Lyrics);
            Assert.Equal("USRC17607839", readResult.Value.Isrc);
        }
        finally
        {
            File.Delete(tempFile);
        }
    }

    [Fact]
    public void WriteTags_Idempotent()
    {
        var tempFile = Path.GetTempFileName() + ".ogg";
        try
        {
            File.Copy(GetTestFilePath("basic.ogg"), tempFile, overwrite: true);

            var tags = new MediaTagInfo { Title = "Idempotent" };

            // Write once
            Assert.True(MediaFile.WriteTags(tempFile, tags).IsSuccess);
            var firstRead = MediaFile.ReadTags(tempFile);

            // Write again
            Assert.True(MediaFile.WriteTags(tempFile, tags).IsSuccess);
            var secondRead = MediaFile.ReadTags(tempFile);

            // Comparing the two reads alone would pass if the writer dropped the title entirely
            Assert.Equal("Idempotent", firstRead.Value.Title);
            Assert.Equal("Idempotent", secondRead.Value.Title);
        }
        finally
        {
            File.Delete(tempFile);
        }
    }

    [Fact]
    public void WriteTags_LargeCommentPacket_RoundTrip()
    {
        var tempFile = Path.GetTempFileName() + ".ogg";
        try
        {
            File.Copy(GetTestFilePath("basic.ogg"), tempFile, overwrite: true);

            var largeLyrics = new string('a', 80000);
            var tags = new MediaTagInfo
            {
                Title = "Large OGG Title",
                Lyrics = largeLyrics,
            };

            var writeResult = MediaFile.WriteTags(tempFile, tags);
            Assert.True(writeResult.IsSuccess);

            var readResult = MediaFile.ReadTags(tempFile);
            Assert.True(readResult.IsSuccess);

            Assert.Equal("Large OGG Title", readResult.Value.Title);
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
    public void WriteTags_CommentPacketEndsWithTheFramingBit()
    {
        // libvorbis rejects the whole comment header when the framing bit is missing, so a file written
        // without it is refused by every libvorbis-based player even though this library reads it back.
        var tempFile = Path.GetTempFileName() + ".ogg";
        try
        {
            File.Copy(GetTestFilePath("basic.ogg"), tempFile, overwrite: true);

            Assert.True(MediaFile.WriteTags(tempFile, new MediaTagInfo { Title = "Framed" }).IsSuccess);

            byte[] vorbisCommentPrefix = [0x03, (byte)'v', (byte)'o', (byte)'r', (byte)'b', (byte)'i', (byte)'s'];
            var packet = OggPageInspector.FindPacket(File.ReadAllBytes(tempFile), vorbisCommentPrefix);
            Assert.NotNull(packet);
            Assert.Equal(0x01, packet[^1]);
        }
        finally
        {
            File.Delete(tempFile);
        }
    }

    [Fact]
    public void WriteTags_EveryOutputPageHasTheChecksumItDeclares()
    {
        var tempFile = Path.GetTempFileName() + ".ogg";
        try
        {
            File.Copy(GetTestFilePath("basic.ogg"), tempFile, overwrite: true);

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
    public void WriteTags_PageSequenceNumbersStayContiguous()
    {
        var tempFile = Path.GetTempFileName() + ".ogg";
        try
        {
            File.Copy(GetTestFilePath("basic.ogg"), tempFile, overwrite: true);

            Assert.True(MediaFile.WriteTags(tempFile, new MediaTagInfo { Title = "Sequenced" }).IsSuccess);

            var pages = OggPageInspector.ReadPages(File.ReadAllBytes(tempFile));
            for (var i = 0; i < pages.Count; i++)
            {
                Assert.Equal((uint)i, pages[i].SequenceNumber);
            }
        }
        finally
        {
            File.Delete(tempFile);
        }
    }

    [Fact]
    public void WriteTags_MultiplexedStream_IsRefused()
    {
        // Rewriting one stream of a multiplexed file would renumber the pages of the other one and leave a
        // sequence hole in a stream this library was never asked to touch.
        var tempFile = Path.GetTempFileName() + ".ogg";
        try
        {
            var vorbis = File.ReadAllBytes(GetTestFilePath("basic.ogg"));
            var opus = File.ReadAllBytes(GetTestFilePath("basic.opus"));
            File.WriteAllBytes(tempFile, [.. vorbis, .. opus]);

            var result = MediaFile.WriteTags(tempFile, new MediaTagInfo { Title = "Title" });

            Assert.False(result.IsSuccess);
            Assert.Equal(MediaTagError.UnsupportedFormat, result.Error);
        }
        finally
        {
            File.Delete(tempFile);
        }
    }

    [Fact]
    public void ReadTags_NotAnOggFile_ReturnsSuccessWithNoTags()
    {
        using var stream = new MemoryStream([0x01, 0x02, 0x03, 0x04, 0x05, 0x06, 0x07, 0x08]);

        var result = MediaFile.ReadTags(stream, MediaFormat.OggVorbis);

        Assert.True(result.IsSuccess);
        Assert.Null(result.Value.Title);
    }

    [Fact]
    public void ReadTags_TruncatedPage_DoesNotAllocateTheDeclaredSize()
    {
        // A page whose segment table declares far more data than the file holds must not be believed.
        var page = new byte[27 + 255];
        "OggS"u8.CopyTo(page);
        page[5] = 0x02; // begin of stream
        page[26] = 255; // 255 segments...
        for (var i = 0; i < 255; i++)
        {
            page[27 + i] = 255; // ...each declaring 255 bytes that are not there
        }

        using var stream = new MemoryStream(page);
        MediaFile.ReadTags(stream, MediaFormat.OggVorbis);
        stream.Position = 0;

        var before = GC.GetAllocatedBytesForCurrentThread();
        var result = MediaFile.ReadTags(stream, MediaFormat.OggVorbis);
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.True(result.IsSuccess);
        Assert.True(allocated < 1024 * 1024, $"Reading a {stream.Length} byte file allocated {allocated} bytes.");
    }

    [Fact]
    public void WriteTags_DamagedPage_IsRefused()
    {
        // The writer rebuilds the file from the pages it read. Stopping at a damaged page and reporting success
        // would cut off all the audio after it.
        var bytes = File.ReadAllBytes(GetTestFilePath("basic.ogg"));
        var pages = OggPageInspector.ReadPages(bytes);
        var lastPageOffset = bytes.Length - pages[^1].BytesWithZeroedChecksum.Length;
        bytes[lastPageOffset] = (byte)'X';

        using var input = new MemoryStream(bytes);
        using var output = new MemoryStream();
        var result = MediaFile.WriteTags(input, output, new MediaTagInfo { Title = "Title" }, MediaFormat.OggVorbis);

        Assert.False(result.IsSuccess);
        Assert.Equal(MediaTagError.CorruptFile, result.Error);
    }

    [Fact]
    public void WriteTags_PageWithAWrongChecksum_IsRefused()
    {
        // Every written page gets a fresh checksum, so a corrupt audio page would come out looking valid and a
        // player that skips it today would decode it.
        var bytes = File.ReadAllBytes(GetTestFilePath("basic.ogg"));
        bytes[^1] ^= 0xFF;

        using var input = new MemoryStream(bytes);
        using var output = new MemoryStream();
        var result = MediaFile.WriteTags(input, output, new MediaTagInfo { Title = "Title" }, MediaFormat.OggVorbis);

        Assert.False(result.IsSuccess);
        Assert.Equal(MediaTagError.CorruptFile, result.Error);

        input.Position = 0;
        Assert.True(MediaFile.ReadTags(input, MediaFormat.OggVorbis).IsSuccess);
    }

    [Fact]
    public void WriteTags_CommentPacketSpanningHundredsOfPages_IsReadBack()
    {
        // A page holds at most 65,025 bytes, so this picture spreads the comment packet over about 90 pages.
        var picture = new byte[4 * 1024 * 1024];
        System.Security.Cryptography.RandomNumberGenerator.Fill(picture);
        var tags = new MediaTagInfo { Title = "Title" };
        tags.Pictures.Add(new MediaPicture { MimeType = "image/png", Data = picture });

        using var input = new MemoryStream(File.ReadAllBytes(GetTestFilePath("basic.ogg")));
        using var output = new MemoryStream();
        Assert.True(MediaFile.WriteTags(input, output, tags, MediaFormat.OggVorbis).IsSuccess);
        Assert.HasCountGreaterThan(64, OggPageInspector.ReadPages(output.ToArray()));

        output.Position = 0;
        var read = MediaFile.ReadTags(output, MediaFormat.OggVorbis);
        Assert.True(read.IsSuccess);
        Assert.Equal("Title", read.Value.Title);
        Assert.Equal(picture, Assert.Single(read.Value.Pictures).Data);
    }

    [Fact]
    public void WriteTags_PageEndingTheCommentPacketHasAGranulePosition()
    {
        // The comment packet shares its page with the setup packet in the original file, and gets a page of its
        // own when rewritten. A granule position of -1 would declare that no packet ends on that page.
        using var input = new MemoryStream(File.ReadAllBytes(GetTestFilePath("basic.ogg")));
        using var output = new MemoryStream();
        Assert.True(MediaFile.WriteTags(input, output, new MediaTagInfo { Title = "Title" }, MediaFormat.OggVorbis).IsSuccess);

        var pages = OggPageInspector.ReadPages(output.ToArray());
        Assert.Equal(0, pages[1].GranulePosition);
        Assert.Equal(0, pages[2].GranulePosition);
    }

    [Fact]
    public void ReadAndWriteTags_FileWithALeadingId3Tag()
    {
        byte[] id3Tag = [(byte)'I', (byte)'D', (byte)'3', 3, 0, 0, 0, 0, 0, 0];
        byte[] bytes = [.. id3Tag, .. File.ReadAllBytes(GetTestFilePath("basic.ogg"))];

        using var input = new MemoryStream(bytes);
        Assert.Equal(MediaFormat.OggVorbis, MediaFile.DetectFormat(input));
        Assert.Equal("Test Title", MediaFile.ReadTags(input).Value.Title);

        // The stream overloads read from the current position
        input.Position = 0;
        using var output = new MemoryStream();
        Assert.True(MediaFile.WriteTags(input, output, new MediaTagInfo { Title = "New Title" }, MediaFormat.OggVorbis).IsSuccess);

        var written = output.ToArray();
        Assert.Equal(id3Tag, written[..id3Tag.Length]);
        output.Position = 0;
        Assert.Equal("New Title", MediaFile.ReadTags(output).Value.Title);
    }

    [Theory]
    [InlineData("basic.ogg", MediaFormat.OggVorbis)]
    [InlineData("basic.opus", MediaFormat.OggOpus)]
    public void ReadTags_LastPageWithoutGranulePosition_UsesAnEarlierPage(string fileName, MediaFormat format)
    {
        var bytes = File.ReadAllBytes(GetTestFilePath(fileName));
        var expected = MediaFile.ReadTags(new MemoryStream(bytes), format).Value.Duration;
        Assert.NotNull(expected);

        var pages = OggPageInspector.ReadPages(bytes);
        using var stream = new MemoryStream();
        stream.Write(bytes);
        new OggPage
        {
            GranulePosition = -1,
            SerialNumber = pages[^1].SerialNumber,
            PageSequenceNumber = pages[^1].SequenceNumber + 1,
            SegmentTable = [255],
            Data = new byte[255],
        }.Write(stream);

        stream.Position = 0;
        Assert.Equal(expected, MediaFile.ReadTags(stream, format).Value.Duration);
    }

    [Fact]
    public void ReadTags_CapturePatternAfterTheLastPage_IsNotAPage()
    {
        var bytes = File.ReadAllBytes(GetTestFilePath("basic.ogg"));
        var expected = MediaFile.ReadTags(new MemoryStream(bytes), MediaFormat.OggVorbis).Value.Duration;
        Assert.NotNull(expected);

        using var stream = new MemoryStream([.. bytes, .. "OggSOggS"u8, .. new byte[40], .. "OggS"u8]);
        Assert.Equal(expected, MediaFile.ReadTags(stream, MediaFormat.OggVorbis).Value.Duration);
    }

    [Theory]
    [InlineData("basic.ogg", MediaFormat.OggVorbis)]
    [InlineData("basic.opus", MediaFormat.OggOpus)]
    public void ReadTags_LargeCovers_AreNotOverwrittenByTheNextReads(string fileName, MediaFormat format)
    {
        var tags = new MediaTagInfo { Title = "Title" };
        tags.Pictures.Add(new MediaPicture { MimeType = "image/png", Data = CreateData(200_000, 1) });
        tags.Pictures.Add(new MediaPicture { MimeType = "image/jpeg", Data = CreateData(70_000, 2) });
        var otherTags = new MediaTagInfo { Title = "Other" };
        otherTags.Pictures.Add(new MediaPicture { MimeType = "image/png", Data = CreateData(200_000, 3) });

        using var file = Write(tags);
        using var otherFile = Write(otherTags);
        Assert.True(OggPageInspector.ReadPages(file.ToArray()).Count(page => page.GranulePosition == -1) >= 2);

        var read = MediaFile.ReadTags(file, format).Value;
        Assert.Equal("Other", MediaFile.ReadTags(otherFile, format).Value.Title);

        Assert.Equal("Title", read.Title);
        Assert.HasCount(2, read.Pictures);
        Assert.Equal(CreateData(200_000, 1), read.Pictures[0].Data);
        Assert.Equal(CreateData(70_000, 2), read.Pictures[1].Data);

        static byte[] CreateData(int length, int seed) => [.. Enumerable.Range(0, length).Select(i => (byte)((i * 31) + (i >> 8) + seed))];

        MemoryStream Write(MediaTagInfo tagsToWrite)
        {
            using var input = new MemoryStream(File.ReadAllBytes(GetTestFilePath(fileName)));
            var output = new MemoryStream();
            Assert.True(MediaFile.WriteTags(input, output, tagsToWrite, format).IsSuccess);
            output.Position = 0;
            return output;
        }
    }

    [Fact]
    public void WriteTags_LargeFile_DoesNotKeepTheAudioInMemory()
    {
        // The audio is generated while it is read, and discarded while it is written
        var pages = OggPageInspector.ReadPages(File.ReadAllBytes(GetTestFilePath("basic.ogg")));
        var headerPageCount = pages.FindIndex(page => page.GranulePosition > 0);
        byte[] header = [.. pages.Take(headerPageCount).SelectMany(page => CreatePage(page.SequenceNumber, page.GranulePosition, page.HeaderType, page.SegmentTable, page.Data).Serialize())];
        const int PageCount = 2000;
        using var input = new GeneratedPagesStream(header, PageCount, index => CreatePage((uint)(headerPageCount + index), index + 1, (byte)(index is PageCount - 1 ? OggPage.HeaderTypeEndOfStream : 0), [.. Enumerable.Repeat((byte)254, 255)], new byte[254 * 255]).Serialize());
        Assert.True(input.Length > 100_000_000);

        using var output = new ReadAheadStream(input);
        var result = MediaFile.WriteTags(input, output, new MediaTagInfo { Title = "Title" }, MediaFormat.OggVorbis);
        Assert.True(result.IsSuccess, result.ErrorMessage);
        Assert.True(output.Length > 100_000_000);
        Assert.True(output.MaxReadAhead < 1_000_000, $"The write reads {output.MaxReadAhead} bytes before it writes them.");

        OggPage CreatePage(uint sequence, long granule, byte headerType, byte[] segmentTable, byte[] data)
            => new() { SerialNumber = pages[0].SerialNumber, PageSequenceNumber = sequence, GranulePosition = granule, HeaderType = headerType, SegmentTable = segmentTable, Data = data };
    }

    /// <summary>A stream made of a header and of pages of the same length, which are created when they are read.</summary>
    private sealed class GeneratedPagesStream(byte[] header, int pageCount, Func<int, byte[]> createPage) : Stream
    {
        private readonly int _pageLength = createPage(0).Length;
        private int _currentIndex = -1;
        private byte[] _current = [];

        public override bool CanRead => true;
        public override bool CanSeek => true;
        public override bool CanWrite => false;
        public override long Length => header.Length + ((long)pageCount * _pageLength);
        public override long Position { get; set; }

        public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

        public override int Read(Span<byte> buffer)
        {
            ReadOnlySpan<byte> source = [];
            if (Position < header.Length)
            {
                source = header.AsSpan((int)Position);
            }
            else if (Position < Length)
            {
                var (index, offset) = Math.DivRem(Position - header.Length, _pageLength);
                if (index != _currentIndex)
                {
                    _currentIndex = (int)index;
                    _current = createPage(_currentIndex);
                }

                source = _current.AsSpan((int)offset);
            }

            var count = Math.Min(buffer.Length, source.Length);
            source[..count].CopyTo(buffer);
            Position += count;
            return count;
        }

        public override long Seek(long offset, SeekOrigin origin) => Position = origin switch
        {
            SeekOrigin.Begin => offset,
            SeekOrigin.Current => Position + offset,
            _ => Length + offset,
        };

        public override void Flush()
        {
        }

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    /// <summary>A write-only stream that discards its data, and measures how many bytes of the input are read before they are written.</summary>
    private sealed class ReadAheadStream(Stream input) : Stream
    {
        private long _length;

        public long MaxReadAhead { get; private set; }

        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => _length;

        public override long Position
        {
            get => _length;
            set => throw new NotSupportedException();
        }

        public override void Write(byte[] buffer, int offset, int count) => Write(buffer.AsSpan(offset, count));

        public override void Write(ReadOnlySpan<byte> buffer)
        {
            MaxReadAhead = Math.Max(MaxReadAhead, input.Position - _length);
            _length += buffer.Length;
        }

        public override void Flush()
        {
        }

        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();
    }
}
