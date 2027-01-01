namespace Meziantou.Framework.MediaTags.Tests;

public sealed class FlacTests
{
    private static string GetTestFilePath(string fileName) => Path.Combine("TestFiles", fileName);

    [Fact]
    public void ReadmeExample_ReadTags()
    {
        #region MediaFile_ReadTags
        var result = MediaFile.ReadTags("TestFiles/basic.flac");
        Assert.True(result.IsSuccess, $"{result.Error}: {result.ErrorMessage}");

        var tags = result.Value;
        Assert.Equal(MediaFormat.Flac, tags.Format);
        Assert.True(tags.Duration > TimeSpan.Zero);
        Assert.Equal("Test Title", tags.Title);
        Assert.Equal("Test Artist", tags.Artist);
        #endregion
    }

    [Fact]
    public void Documentation_ReadErrors()
    {
        #region MediaFile_ReadErrors
        var result = MediaFile.ReadTags("TestFiles/cover.png");
        Assert.False(result.IsSuccess);
        Assert.Equal(MediaTagError.UnsupportedFormat, result.Error);
        Assert.NotNull(result.ErrorMessage);

        // Value throws when the operation failed
        Assert.Throws<InvalidOperationException>(() => result.Value);

        var missingFile = MediaFile.ReadTags("TestFiles/missing.mp3");
        Assert.Equal(MediaTagError.IoError, missingFile.Error);
        #endregion
    }

    [Fact]
    public void Documentation_DetectFormat()
    {
        #region MediaFile_DetectFormat
        Assert.Equal(MediaFormat.OggOpus, MediaFile.DetectFormat("TestFiles/basic.opus"));
        Assert.Null(MediaFile.DetectFormat("TestFiles/cover.png"));
        #endregion
    }

    [Fact]
    public void Documentation_ReadPictures()
    {
        #region MediaFile_ReadPictures
        var tags = MediaFile.ReadTags("TestFiles/with_art.flac").Value;

        // Prefer the front cover, and fall back to any picture
        var cover = tags.Pictures.FirstOrDefault(picture => picture.PictureType == MediaPictureType.FrontCover)
            ?? tags.Pictures.FirstOrDefault();
        Assert.NotNull(cover);
        Assert.Equal("image/png", cover.MimeType);
        Assert.NotEmpty(cover.Data); // Save it with File.WriteAllBytes("cover.png", cover.Data)
        #endregion
    }

    [Fact]
    public void Documentation_WriteToStream()
    {
        #region MediaFile_WriteToStream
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
        #endregion
    }

    [Fact]
    public void Documentation_WriteReplacesTheTags()
    {
        #region MediaFile_WriteReplacesTheTags
        using var input = File.OpenRead("TestFiles/basic.flac");
        using var output = new MemoryStream();
        var result = MediaFile.WriteTags(input, output, new MediaTagInfo { Title = "Only a title" }, MediaFormat.Flac);
        Assert.True(result.IsSuccess, result.ErrorMessage);

        output.Position = 0;
        var written = MediaFile.ReadTags(output).Value;
        Assert.Equal("Only a title", written.Title);
        Assert.Null(written.Artist); // The file had an artist: it is removed
        #endregion
    }

    [Fact]
    public void ReadTags_BasicFlac()
    {
        var result = MediaFile.ReadTags(GetTestFilePath("basic.flac"));
        Assert.True(result.IsSuccess);

        var tags = result.Value;
        Assert.Equal(MediaFormat.Flac, tags.Format);
        Assert.Equal("Test Title", tags.Title);
        Assert.Equal("Test Artist", tags.Artist);
        Assert.Equal("Test Album", tags.Album);
        Assert.Equal(2024, tags.Year);
        Assert.Equal("Rock", tags.Genre);
        Assert.Equal(3, tags.TrackNumber);
    }

    [Fact]
    public void ReadTags_UnicodeFlac()
    {
        var result = MediaFile.ReadTags(GetTestFilePath("unicode.flac"));
        Assert.True(result.IsSuccess);

        var tags = result.Value;
        Assert.Equal("日本語テスト", tags.Title);
        Assert.Equal("Тест Артист", tags.Artist);
        Assert.Equal("Tëst Àlbüm", tags.Album);
    }

    [Fact]
    public void ReadTags_EmptyFlac()
    {
        var result = MediaFile.ReadTags(GetTestFilePath("empty.flac"));
        Assert.True(result.IsSuccess);
    }

    [Fact]
    public void ReadTags_AllFieldsFlac()
    {
        var result = MediaFile.ReadTags(GetTestFilePath("all_fields.flac"));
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
    public void WriteTags_WithPicture_RoundTrip()
    {
        var tempFile = Path.GetTempFileName() + ".flac";
        try
        {
            File.Copy(GetTestFilePath("basic.flac"), tempFile, overwrite: true);

            var pictureData = File.ReadAllBytes(Path.Combine("TestFiles", "cover.png"));
            var newTags = new MediaTagInfo { Title = "Art Title" };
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

            Assert.Equal("Art Title", readResult.Value.Title);
            Assert.Single(readResult.Value.Pictures);
            Assert.Equal("image/png", readResult.Value.Pictures[0].MimeType);
            Assert.Equal(pictureData, readResult.Value.Pictures[0].Data);
        }
        finally
        {
            File.Delete(tempFile);
        }
    }

    [Fact]
    public void ReadTags_LongValuesFlac()
    {
        var result = MediaFile.ReadTags(GetTestFilePath("long_values.flac"));
        Assert.True(result.IsSuccess);
        Assert.NotNull(result.Value.Title);
        Assert.HasCountGreaterThan(100, result.Value.Title);
    }

    [Fact]
    public void WriteTags_RoundTrip()
    {
        var tempFile = Path.GetTempFileName() + ".flac";
        try
        {
            File.Copy(GetTestFilePath("basic.flac"), tempFile, overwrite: true);

            var newTags = new MediaTagInfo
            {
                Title = "New FLAC Title",
                Artist = "New FLAC Artist",
                Album = "New FLAC Album",
                Year = 2025,
                Genre = "Classical",
                TrackNumber = 1,
                TrackTotal = 10,
                DiscNumber = 1,
                DiscTotal = 2,
                Comment = "FLAC Comment",
                Lyrics = "FLAC Lyrics",
                Isrc = "USRC17607839",
            };

            var writeResult = MediaFile.WriteTags(tempFile, newTags);
            Assert.True(writeResult.IsSuccess);

            var readResult = MediaFile.ReadTags(tempFile);
            Assert.True(readResult.IsSuccess);

            var tags = readResult.Value;
            Assert.Equal("New FLAC Title", tags.Title);
            Assert.Equal("New FLAC Artist", tags.Artist);
            Assert.Equal("New FLAC Album", tags.Album);
            Assert.Equal(2025, tags.Year);
            Assert.Equal("Classical", tags.Genre);
            Assert.Equal(1, tags.TrackNumber);
            Assert.Equal(10, tags.TrackTotal);
            Assert.Equal(1, tags.DiscNumber);
            Assert.Equal(2, tags.DiscTotal);
            Assert.Equal("FLAC Comment", tags.Comment);
            Assert.Equal("FLAC Lyrics", tags.Lyrics);
            Assert.Equal("USRC17607839", tags.Isrc);
        }
        finally
        {
            File.Delete(tempFile);
        }
    }

    [Fact]
    public void WriteTags_PreservesAudioData()
    {
        var tempFile = Path.GetTempFileName() + ".flac";
        try
        {
            File.Copy(GetTestFilePath("basic.flac"), tempFile, overwrite: true);

            var tags = new MediaTagInfo { Title = "Modified" };
            MediaFile.WriteTags(tempFile, tags);

            // The file should still be a valid FLAC (starts with fLaC)
            using var stream = File.OpenRead(tempFile);
            var magic = new byte[4];
            stream.ReadExactly(magic);
            Assert.Equal((byte)'f', magic[0]);
            Assert.Equal((byte)'L', magic[1]);
            Assert.Equal((byte)'a', magic[2]);
            Assert.Equal((byte)'C', magic[3]);
        }
        finally
        {
            File.Delete(tempFile);
        }
    }

    [Fact]
    public void ReadTags_Duration_IsPopulated()
    {
        var result = MediaFile.ReadTags(GetTestFilePath("basic.flac"));
        Assert.True(result.IsSuccess);
        Assert.NotNull(result.Value.Duration);
        Assert.True(result.Value.Duration!.Value.TotalSeconds is > 0.9 and < 1.1);
    }

    [Fact]
    public void ReadTags_WithLeadingId3Tag_UsesFlacReader()
    {
        var tempFile = Path.GetTempFileName() + ".flac";
        try
        {
            using (var output = File.Create(tempFile))
            {
                output.Write("ID3"u8);
                output.Write([0x03, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00]);

                using var input = File.OpenRead(GetTestFilePath("basic.flac"));
                input.CopyTo(output);
            }

            var result = MediaFile.ReadTags(tempFile);
            Assert.True(result.IsSuccess);
            Assert.Equal(MediaFormat.Flac, result.Value.Format);
            Assert.NotNull(result.Value.Duration);
            Assert.True(result.Value.Duration!.Value.TotalSeconds is > 0.9 and < 1.1);
        }
        finally
        {
            File.Delete(tempFile);
        }
    }

    [Fact]
    public void ReadTags_WithLeadingId3TagAndFooter_UsesFlacReader()
    {
        var tempFile = Path.GetTempFileName() + ".flac";
        try
        {
            using (var output = File.Create(tempFile))
            {
                output.Write("ID3"u8);
                output.Write([0x03, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00]);

                output.Write([(byte)'3', (byte)'D', (byte)'I', 0x03, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00]);

                using var input = File.OpenRead(GetTestFilePath("basic.flac"));
                input.CopyTo(output);
            }

            var result = MediaFile.ReadTags(tempFile);
            Assert.True(result.IsSuccess);
            Assert.Equal(MediaFormat.Flac, result.Value.Format);
            Assert.NotNull(result.Value.Duration);
            Assert.True(result.Value.Duration!.Value.TotalSeconds is > 0.9 and < 1.1);
        }
        finally
        {
            File.Delete(tempFile);
        }
    }

    [Fact]
    public void ReadTags_InvalidFile_ReturnsError()
    {
        using var stream = new MemoryStream([0x00, 0x01, 0x02, 0x03]);
        var result = MediaFile.ReadTags(stream, MediaFormat.Flac);
        Assert.False(result.IsSuccess);
        Assert.Equal(MediaTagError.UnsupportedFormat, result.Error);
    }

    [Fact]
    public void WriteTags_FileWithLeadingId3Tag_KeepsTheAudioStream()
    {
        var tempFile = Path.GetTempFileName() + ".flac";
        try
        {
            var original = File.ReadAllBytes(GetTestFilePath("basic.flac"));
            File.WriteAllBytes(tempFile, [.. CreateId3v2Tag(paddingSize: 100), .. original]);

            Assert.Equal(MediaFormat.Flac, MediaFile.DetectFormat(tempFile));

            var writeResult = MediaFile.WriteTags(tempFile, new MediaTagInfo { Title = "New Title" });
            Assert.True(writeResult.IsSuccess);

            var written = File.ReadAllBytes(tempFile);

            // The ID3v2 tag is preserved and the FLAC signature still follows it
            const int TagLength = 110;
            Assert.Equal("ID3"u8.ToArray(), written.AsSpan(0, 3).ToArray());
            Assert.Equal("fLaC"u8.ToArray(), written.AsSpan(TagLength, 4).ToArray());

            // The audio frames are byte-for-byte what they were
            var originalAudio = original.AsSpan(FindAudioStart(original, streamStart: 0)).ToArray();
            var writtenAudio = written.AsSpan(FindAudioStart(written, streamStart: TagLength)).ToArray();
            Assert.Equal(originalAudio, writtenAudio);

            var readResult = MediaFile.ReadTags(tempFile);
            Assert.True(readResult.IsSuccess);
            Assert.Equal("New Title", readResult.Value.Title);
        }
        finally
        {
            File.Delete(tempFile);
        }
    }

    [Fact]
    public void WriteTags_NotAFlacFile_ReturnsError()
    {
        using var input = new MemoryStream([0x00, 0x01, 0x02, 0x03, 0x04, 0x05, 0x06, 0x07]);
        using var output = new MemoryStream();

        var result = MediaFile.WriteTags(input, output, new MediaTagInfo { Title = "Title" }, MediaFormat.Flac);

        Assert.False(result.IsSuccess);
        Assert.Equal(MediaTagError.CorruptFile, result.Error);
        Assert.Equal(0, output.Length);
    }

    private static byte[] CreateId3v2Tag(int paddingSize)
    {
        var tag = new byte[10 + paddingSize];
        tag[0] = (byte)'I';
        tag[1] = (byte)'D';
        tag[2] = (byte)'3';
        tag[3] = 4;
        tag[9] = (byte)paddingSize; // Synchsafe size, small enough to fit in the last byte
        return tag;
    }

    private static int FindAudioStart(byte[] flac, int streamStart)
    {
        // Walk the metadata blocks from just after the "fLaC" signature to the first audio frame
        var offset = streamStart + 4;
        while (true)
        {
            var isLast = (flac[offset] & 0x80) != 0;
            var blockSize = (flac[offset + 1] << 16) | (flac[offset + 2] << 8) | flac[offset + 3];
            offset += 4 + blockSize;
            if (isLast)
                return offset;
        }
    }

    [Fact]
    public void WriteTags_PictureTooLargeForAMetadataBlock_IsRefused()
    {
        // A metadata block header has 24 bits for the size. Truncating it produces a file whose block chain
        // walks into the picture bytes, and every decoder then reads metadata as audio.
        var tempFile = Path.GetTempFileName() + ".flac";
        try
        {
            File.Copy(GetTestFilePath("basic.flac"), tempFile, overwrite: true);
            var original = File.ReadAllBytes(tempFile);

            var tags = new MediaTagInfo { Title = "Title" };
            tags.Pictures.Add(new MediaPicture
            {
                PictureType = MediaPictureType.FrontCover,
                MimeType = "image/jpeg",
                Data = new byte[0x100_0000], // 16 MiB, one byte past what the header can express
            });

            var result = MediaFile.WriteTags(tempFile, tags);

            Assert.False(result.IsSuccess);
            Assert.Equal(MediaTagError.InvalidTagData, result.Error);
            Assert.Equal(original, File.ReadAllBytes(tempFile));
        }
        finally
        {
            File.Delete(tempFile);
        }
    }

    [Fact]
    public void ReadTags_WithArt_MatchesTheCoverFile()
    {
        var result = MediaFile.ReadTags(GetTestFilePath("with_art.flac"));
        Assert.True(result.IsSuccess);

        var picture = Assert.Single(result.Value.Pictures);
        Assert.Equal("image/png", picture.MimeType);
        Assert.Equal(File.ReadAllBytes(GetTestFilePath("cover.png")), picture.Data);
    }

    [Fact]
    public void WriteTags_ReplayGainAndMusicBrainzAndCustomFields_RoundTrip()
    {
        var tempFile = Path.GetTempFileName() + ".flac";
        try
        {
            File.Copy(GetTestFilePath("basic.flac"), tempFile, overwrite: true);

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
    public void WriteTags_MetadataBlockRunningPastTheEndOfTheFile_IsRefused()
    {
        var tempFile = Path.GetTempFileName() + ".flac";
        try
        {
            var bytes = File.ReadAllBytes(GetTestFilePath("basic.flac"));

            // Overstate the size of the first metadata block
            bytes[5] = 0x7F;
            bytes[6] = 0xFF;
            bytes[7] = 0xFF;
            File.WriteAllBytes(tempFile, bytes);

            var result = MediaFile.WriteTags(tempFile, new MediaTagInfo { Title = "Title" });

            Assert.False(result.IsSuccess);
            Assert.Equal(MediaTagError.CorruptFile, result.Error);
            Assert.Equal(bytes, File.ReadAllBytes(tempFile));
        }
        finally
        {
            File.Delete(tempFile);
        }
    }

    [Theory]
    [InlineData("basic.flac", MediaFormat.Flac)]
    [InlineData("basic.ogg", MediaFormat.OggVorbis)]
    [InlineData("basic.opus", MediaFormat.OggOpus)]
    public void WriteTags_CustomFieldNameWithEquals_IsRefused(string fileName, MediaFormat format)
    {
        // A Vorbis comment name ends at the first '=': "A=B" would read back as the field "A" with the value "B=C"
        var tags = new MediaTagInfo();
        tags.CustomFields["A=B"] = "C";

        using var output = new MemoryStream();
        var result = MediaFile.WriteTags(new MemoryStream(File.ReadAllBytes(GetTestFilePath(fileName)), writable: false), output, tags, format);

        Assert.False(result.IsSuccess);
        Assert.Equal(MediaTagError.InvalidTagData, result.Error);
    }

    [Theory]
    [InlineData("\u00E9")]
    [InlineData("A\nB")]
    [InlineData("A\u001F")]
    [InlineData("A~")]
    [InlineData("A\u007F")]
    public void WriteTags_CustomFieldNameWithInvalidCharacter_IsRefused(string name)
    {
        foreach (var (fileName, format) in new[] { ("basic.flac", MediaFormat.Flac), ("basic.ogg", MediaFormat.OggVorbis), ("basic.opus", MediaFormat.OggOpus) })
        {
            var tags = new MediaTagInfo();
            tags.CustomFields[name] = "value";

            using var output = new MemoryStream();
            var result = MediaFile.WriteTags(new MemoryStream(File.ReadAllBytes(GetTestFilePath(fileName)), writable: false), output, tags, format);

            Assert.False(result.IsSuccess);
            Assert.Equal(MediaTagError.InvalidTagData, result.Error);
            Assert.Equal(0, output.Length);
        }
    }

    [Fact]
    public void WriteTags_CustomFieldNameWithLimitCharacters_RoundTrips()
    {
        var tags = new MediaTagInfo();
        tags.CustomFields[" <>}"] = "\u00E9\n";

        using var output = new MemoryStream();
        Assert.True(MediaFile.WriteTags(new MemoryStream(File.ReadAllBytes(GetTestFilePath("basic.flac"))), output, tags, MediaFormat.Flac).IsSuccess);

        output.Position = 0;
        Assert.Equal("\u00E9\n", MediaFile.ReadTags(output).Value.CustomFields[" <>}"]);
    }

    [Fact]
    public void ReadTags_TruncatedMetadata_Fails()
    {
        foreach (var fileName in new[] { "basic.flac", "empty.flac" })
        {
            var file = File.ReadAllBytes(GetTestFilePath(fileName));
            var audioStart = FindAudioStart(file, 0);
            for (var length = 0; length < audioStart; length++)
            {
                var result = MediaFile.ReadTags(new MemoryStream(file[..length]), MediaFormat.Flac);
                Assert.False(result.IsSuccess);
                Assert.True(result.Error is MediaTagError.UnexpectedEndOfStream or MediaTagError.CorruptFile);
            }

            Assert.True(MediaFile.ReadTags(new MemoryStream(file[..audioStart]), MediaFormat.Flac).IsSuccess);
        }
    }

    [Fact]
    public void WriteTags_FullDate_IsKeptUnlessTheYearChanges()
    {
        byte[] comments = [0, 0, 0, 0, 1, 0, 0, 0, 15, 0, 0, 0, .. "DATE=2024-07-26"u8];
        byte[] file = [.. "fLaC"u8, 0, 0, 0, 34, .. new byte[34], 0x84, 0, 0, (byte)comments.Length, .. comments];
        var tags = MediaFile.ReadTags(new MemoryStream(file), MediaFormat.Flac).Value;
        Assert.Equal(2024, tags.Year);

        tags.Title = "Title";
        Assert.True(Write().AsSpan().IndexOf("DATE=2024-07-26"u8) >= 0);

        tags.Year = 2025;
        var changed = Write();
        Assert.True(changed.AsSpan().IndexOf("DATE=2025"u8) >= 0);
        Assert.True(changed.AsSpan().IndexOf("07-26"u8) < 0);

        byte[] Write()
        {
            using var output = new MemoryStream();
            Assert.True(MediaFile.WriteTags(new MemoryStream(file), output, tags, MediaFormat.Flac).IsSuccess);
            return output.ToArray();
        }
    }

    [Theory]
    [InlineData("with_art.flac", MediaFormat.Flac)]
    [InlineData("basic.ogg", MediaFormat.OggVorbis)]
    public void WriteTags_PictureProperties_AreKept(string fileName, MediaFormat format)
    {
        var tags = MediaFile.ReadTags(GetTestFilePath("with_art.flac")).Value;
        var file = File.ReadAllBytes(GetTestFilePath(fileName));

        // Written twice, so that the properties are also read from the format
        using var output = new MemoryStream();
        Assert.True(MediaFile.WriteTags(new MemoryStream(file), output, tags, format).IsSuccess);
        var picture = Assert.Single(MediaFile.ReadTags(new MemoryStream(output.ToArray()), format).Value.Pictures);
        Assert.Equal([8, 8, 24, 0], GetProperties(picture));

        // They describe the image, so they are not written with another one
        picture.Data = [.. picture.Data];
        Assert.Equal([0, 0, 0, 0], GetProperties(picture));

        static uint[] GetProperties(MediaPicture picture)
        {
            var block = Meziantou.Framework.MediaTags.Formats.Flac.FlacPictureBlock.Build(picture);
            var offset = block.Length - picture.Data.Length - 20;
            return [.. Enumerable.Range(0, 4).Select(i => System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(block.AsSpan(offset + (i * 4))))];
        }
    }

    [Theory]
    [InlineData("basic.flac", MediaFormat.Flac)]
    [InlineData("basic.ogg", MediaFormat.OggVorbis)]
    [InlineData("basic.opus", MediaFormat.OggOpus)]
    public void WriteTags_VendorString_IsKept(string fileName, MediaFormat format)
    {
        var file = File.ReadAllBytes(GetTestFilePath(fileName));
        Assert.True(file.AsSpan().IndexOf("Lavf"u8) >= 0);

        using var output = new MemoryStream();
        Assert.True(MediaFile.WriteTags(new MemoryStream(file), output, new MediaTagInfo { Title = "Title" }, format).IsSuccess);
        Assert.True(output.ToArray().AsSpan().IndexOf("Lavf"u8) >= 0);
        Assert.True(output.ToArray().AsSpan().IndexOf("Meziantou"u8) < 0);

        using var removed = new MemoryStream();
        Assert.True(MediaFile.RemoveTags(new MemoryStream(file), removed, format).IsSuccess);
        Assert.True(removed.ToArray().AsSpan().IndexOf("Lavf"u8) >= 0);
    }

    [Fact]
    public void ReadTags_LargeCovers_AreNotOverwrittenByTheNextReads()
    {
        var tags = new MediaTagInfo { Title = "Title" };
        tags.Pictures.Add(new MediaPicture { MimeType = "image/png", Data = CreateData(200_000, 1) });
        tags.Pictures.Add(new MediaPicture { MimeType = "image/jpeg", Data = CreateData(190_000, 2) });

        using var input = new MemoryStream(File.ReadAllBytes(GetTestFilePath("basic.flac")));
        using var output = new MemoryStream();
        Assert.True(MediaFile.WriteTags(input, output, tags, MediaFormat.Flac).IsSuccess);

        output.Position = 0;
        var read = MediaFile.ReadTags(output, MediaFormat.Flac).Value;

        // The second picture and the second read reuse the buffers of the first ones
        read.Pictures[1].Data.AsSpan().Clear();
        output.Position = 0;
        var secondRead = MediaFile.ReadTags(output, MediaFormat.Flac).Value;

        Assert.Equal("Title", read.Title);
        Assert.HasCount(2, read.Pictures);
        Assert.Equal(CreateData(200_000, 1), read.Pictures[0].Data);
        Assert.Equal(CreateData(200_000, 1), secondRead.Pictures[0].Data);
        Assert.Equal(CreateData(190_000, 2), secondRead.Pictures[1].Data);

        static byte[] CreateData(int length, int seed) => [.. Enumerable.Range(0, length).Select(i => (byte)((i * 31) + (i >> 8) + seed))];
    }

    [Fact]
    public void WriteTags_RepeatedCommentsInSeveralBlocks_AreKept()
    {
        // The last block completes the field that the second one repeats
        var file = BuildFlac(["TRACKNUMBER=1", "CUSTOM=a"], ["TRACKNUMBER=2", "CUSTOM=b"], ["TRACKTOTAL=5", "CUSTOM=c"]);
        var tags = MediaFile.ReadTags(new MemoryStream(file), MediaFormat.Flac).Value;
        Assert.Equal(1, tags.TrackNumber);
        Assert.Equal(5, tags.TrackTotal);
        Assert.Equal("a", tags.CustomFields["CUSTOM"]);

        using var output = new MemoryStream();
        Assert.True(MediaFile.WriteTags(new MemoryStream(file), output, tags, MediaFormat.Flac).IsSuccess);
        foreach (var comment in new[] { "TRACKNUMBER=1", "TRACKNUMBER=2", "TRACKTOTAL=5", "CUSTOM=a", "CUSTOM=b", "CUSTOM=c" })
        {
            Assert.True(output.ToArray().AsSpan().IndexOf(Encoding.UTF8.GetBytes(comment)) >= 0, comment);
        }
    }

    [Theory]
    [InlineData("basic.flac", MediaFormat.Flac)]
    [InlineData("basic.ogg", MediaFormat.OggVorbis)]
    [InlineData("basic.opus", MediaFormat.OggOpus)]
    public void WriteTags_RepeatedEqualPositions_AreKept(string fileName, MediaFormat format)
    {
        string[] comments = ["TRACKNUMBER=3", "TRACKTOTAL=12", "DISCNUMBER=1", "DISCTOTAL=2"];
        foreach (var source in new[] { BuildFlac([.. comments, .. comments]), BuildFlac(comments, comments) })
        {
            var tags = MediaFile.ReadTags(new MemoryStream(source), MediaFormat.Flac).Value;
            var file = File.ReadAllBytes(GetTestFilePath(fileName));
            for (var i = 0; i < 3; i++)
            {
                tags.Title = "Title " + i;
                using var output = new MemoryStream();
                Assert.True(MediaFile.WriteTags(new MemoryStream(file), output, tags, format).IsSuccess);
                file = output.ToArray();
                foreach (var comment in comments)
                {
                    Assert.Equal(2, CountOccurrences(file, comment));
                }

                output.Position = 0;
                tags = MediaFile.ReadTags(output, format).Value;
            }

            tags.TrackNumber = 4;
            using var changed = new MemoryStream();
            Assert.True(MediaFile.WriteTags(new MemoryStream(file), changed, tags, format).IsSuccess);
            Assert.Equal(0, CountOccurrences(changed.ToArray(), "TRACKNUMBER=3"));
            Assert.Equal(1, CountOccurrences(changed.ToArray(), "TRACKNUMBER=4"));
            Assert.Equal(2, CountOccurrences(changed.ToArray(), "DISCNUMBER=1"));
        }

        static int CountOccurrences(byte[] file, string text) => file.AsSpan().Count(Encoding.UTF8.GetBytes(text));
    }

    [Fact]
    public void ReadTags_ManyVorbisCommentBlocks_AllocatesInProportionToTheBlocks()
    {
        _ = Measure(10);
        var reference = Measure(1_000);
        var allocated = Measure(8_000);
        Assert.True(allocated < 16 * reference, $"{allocated} bytes allocated for 8,000 blocks, {reference} bytes for 1,000 blocks");

        static long Measure(int count)
        {
            using var stream = new MemoryStream(BuildFlac([.. Enumerable.Repeat<string[]>(["TRACKNUMBER=1", "TRACKNUMBER=2"], count)]));
            var before = GC.GetAllocatedBytesForCurrentThread();
            Assert.True(MediaFile.ReadTags(stream, MediaFormat.Flac).IsSuccess);
            return GC.GetAllocatedBytesForCurrentThread() - before;
        }
    }

    private static byte[] BuildFlac(params string[][] commentBlocks)
    {
        var file = new List<byte>([.. "fLaC"u8, 0, 0, 0, 34, .. new byte[34]]);
        for (var i = 0; i < commentBlocks.Length; i++)
        {
            var block = new List<byte>([0, 0, 0, 0, (byte)commentBlocks[i].Length, 0, 0, 0]);
            foreach (var comment in commentBlocks[i])
            {
                block.AddRange([(byte)comment.Length, 0, 0, 0, .. Encoding.UTF8.GetBytes(comment)]);
            }

            file.AddRange([(byte)(i == commentBlocks.Length - 1 ? 0x84 : 0x04), 0, (byte)(block.Count >> 8), (byte)block.Count, .. block]);
        }

        return [.. file];
    }
}
