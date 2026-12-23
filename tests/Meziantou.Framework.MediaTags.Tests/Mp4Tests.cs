using System.Buffers.Binary;

namespace Meziantou.Framework.MediaTags.Tests;

public sealed class Mp4Tests
{
    private static string GetTestFilePath(string fileName) => Path.Combine("TestFiles", fileName);

    [Fact]
    public void ReadTags_BasicM4a()
    {
        var result = MediaFile.ReadTags(GetTestFilePath("basic.m4a"));
        Assert.True(result.IsSuccess);

        var tags = result.Value;
        Assert.Equal(MediaFormat.Mp4, tags.Format);
        Assert.Equal("Test Title", tags.Title);
        Assert.Equal("Test Artist", tags.Artist);
        Assert.Equal("Test Album", tags.Album);
        Assert.Equal(2024, tags.Year);
        Assert.Equal("Rock", tags.Genre);
        Assert.Equal(3, tags.TrackNumber);
        Assert.NotNull(tags.Duration);
        Assert.InRange(tags.Duration.Value.TotalSeconds, 0.9, 1.2);
    }

    [Fact]
    public void ReadTags_M4aWithFlacExtension_UsesMagicBytesAndParsesDuration()
    {
        var tempFile = Path.GetTempFileName() + ".flac";
        try
        {
            File.Copy(GetTestFilePath("basic.m4a"), tempFile, overwrite: true);

            var result = MediaFile.ReadTags(tempFile);
            Assert.True(result.IsSuccess);

            var tags = result.Value;
            Assert.Equal(MediaFormat.Mp4, tags.Format);
            Assert.NotNull(tags.Duration);
            Assert.InRange(tags.Duration.Value.TotalSeconds, 0.9, 1.2);
        }
        finally
        {
            File.Delete(tempFile);
        }
    }

    [Fact]
    public void ReadTags_UnicodeM4a()
    {
        var result = MediaFile.ReadTags(GetTestFilePath("unicode.m4a"));
        Assert.True(result.IsSuccess);

        var tags = result.Value;
        Assert.Equal("日本語テスト", tags.Title);
        Assert.Equal("Тест Артист", tags.Artist);
        Assert.Equal("Tëst Àlbüm", tags.Album);
    }

    [Fact]
    public void ReadTags_EmptyM4a()
    {
        var result = MediaFile.ReadTags(GetTestFilePath("empty.m4a"));
        Assert.True(result.IsSuccess);
    }

    [Fact]
    public void ReadTags_AllFieldsM4a()
    {
        var result = MediaFile.ReadTags(GetTestFilePath("all_fields.m4a"));
        Assert.True(result.IsSuccess);

        var tags = result.Value;
        Assert.Equal("All Fields Title", tags.Title);
        Assert.Equal("All Fields Artist", tags.Artist);
        Assert.Equal("All Fields Album", tags.Album);
        Assert.Equal("Electronic", tags.Genre);
        Assert.Equal(2023, tags.Year);
        Assert.Equal(5, tags.TrackNumber);
        Assert.Equal(12, tags.TrackTotal);
        Assert.Equal(2, tags.DiscNumber);
        Assert.Equal(3, tags.DiscTotal);
        Assert.Equal("All Fields Album Artist", tags.AlbumArtist);
        Assert.Equal("All Fields Composer", tags.Composer);
        Assert.Equal("All Fields Comment", tags.Comment);
    }

    [Fact]
    public void WriteTags_WithPicture_RoundTrip()
    {
        var tempFile = Path.GetTempFileName() + ".m4a";
        try
        {
            File.Copy(GetTestFilePath("basic.m4a"), tempFile, overwrite: true);

            var pictureData = File.ReadAllBytes(Path.Combine("TestFiles", "cover.png"));
            var newTags = new MediaTagInfo { Title = "Art Title" };
            newTags.Pictures.Add(new MediaPicture
            {
                PictureType = MediaPictureType.FrontCover,
                MimeType = "image/png",
                Data = pictureData,
            });

            var writeResult = MediaFile.WriteTags(tempFile, newTags);
            Assert.True(writeResult.IsSuccess);

            var readResult = MediaFile.ReadTags(tempFile);
            Assert.True(readResult.IsSuccess);

            Assert.Equal("Art Title", readResult.Value.Title);
            Assert.Single(readResult.Value.Pictures);
            Assert.Equal(pictureData, readResult.Value.Pictures[0].Data);
        }
        finally
        {
            File.Delete(tempFile);
        }
    }

    [Fact]
    public void WriteTags_RoundTrip()
    {
        var tempFile = Path.GetTempFileName() + ".m4a";
        try
        {
            File.Copy(GetTestFilePath("basic.m4a"), tempFile, overwrite: true);

            var newTags = new MediaTagInfo
            {
                Title = "New MP4 Title",
                Artist = "New MP4 Artist",
                Album = "New MP4 Album",
                Year = 2025,
                TrackNumber = 2,
                TrackTotal = 8,
                Lyrics = "New MP4 Lyrics",
                Isrc = "USRC17607839",
            };

            var writeResult = MediaFile.WriteTags(tempFile, newTags);
            Assert.True(writeResult.IsSuccess);

            var readResult = MediaFile.ReadTags(tempFile);
            Assert.True(readResult.IsSuccess);

            Assert.Equal("New MP4 Title", readResult.Value.Title);
            Assert.Equal("New MP4 Artist", readResult.Value.Artist);
            Assert.Equal("New MP4 Album", readResult.Value.Album);
            Assert.Equal(2025, readResult.Value.Year);
            Assert.Equal(2, readResult.Value.TrackNumber);
            Assert.Equal(8, readResult.Value.TrackTotal);
            Assert.Equal("New MP4 Lyrics", readResult.Value.Lyrics);
            Assert.Equal("USRC17607839", readResult.Value.Isrc);
        }
        finally
        {
            File.Delete(tempFile);
        }
    }

    [Fact]
    public void WriteTags_ReplayGain_RoundTrip_OnM4aWithFlacExtension()
    {
        var tempFile = Path.GetTempFileName() + ".flac";
        try
        {
            File.Copy(GetTestFilePath("basic.m4a"), tempFile, overwrite: true);

            var newTags = new MediaTagInfo
            {
                ReplayGain = new ReplayGainInfo
                {
                    TrackGain = -11.19,
                },
            };

            var writeResult = MediaFile.WriteTags(tempFile, newTags);
            Assert.True(writeResult.IsSuccess);

            var readResult = MediaFile.ReadTags(tempFile);
            Assert.True(readResult.IsSuccess);
            Assert.Equal(MediaFormat.Mp4, readResult.Value.Format);
            Assert.NotNull(readResult.Value.ReplayGain);
            Assert.Equal(-11.19, readResult.Value.ReplayGain.Value.TrackGain);
        }
        finally
        {
            File.Delete(tempFile);
        }
    }

    [Fact]
    public void ReadTags_InvalidFile_ReturnsError()
    {
        using var stream = new MemoryStream([0x00, 0x00, 0x00, 0x08, (byte)'f', (byte)'t', (byte)'y', (byte)'p']);
        var result = MediaFile.ReadTags(stream, MediaFormat.Mp4);
        // Very short ftyp, should succeed with empty tags or handle gracefully
        Assert.True(result.IsSuccess);
    }

    [Fact]
    public void ReadTags_TruncatedAtom_DoesNotReadZeroPaddedData()
    {
        var valueBytes = Encoding.UTF8.GetBytes("A");
        var dataPayload = new byte[8 + valueBytes.Length];
        BinaryPrimitives.WriteUInt32BigEndian(dataPayload, 1);
        valueBytes.CopyTo(dataPayload, 8);

        var titleAtomType = Encoding.Latin1.GetString([0xA9, (byte)'n', (byte)'a', (byte)'m']);
        var titleAtom = CreateAtom(titleAtomType, CreateAtom("data", dataPayload));
        var ilstAtom = CreateAtom("ilst", titleAtom);
        var metaPayload = new byte[4 + ilstAtom.Length];
        ilstAtom.CopyTo(metaPayload, 4);
        var mp4 = CreateAtom("moov", CreateAtom("udta", CreateAtom("meta", metaPayload)));
        BinaryPrimitives.WriteUInt32BigEndian(mp4, (uint)(mp4.Length + 4));

        using var stream = new MemoryStream(mp4);
        var result = MediaFile.ReadTags(stream, MediaFormat.Mp4);

        Assert.True(result.IsSuccess);
        Assert.Null(result.Value.Title);
    }

    [Fact]
    public void ReadTags_FreeformReplayGain_NullTerminatedText()
    {
        using var stream = new MemoryStream(CreateMp4WithFreeformTags([
            ("com.apple.iTunes\0", "REPLAYGAIN_TRACK_GAIN\0", "-6.25 dB\0", 1u),
            ("com.apple.iTunes", "REPLAYGAIN_ALBUM_PEAK", "0.987654\0", 1u),
        ]));

        var result = MediaFile.ReadTags(stream, MediaFormat.Mp4);
        Assert.True(result.IsSuccess);
        Assert.NotNull(result.Value.ReplayGain);
        Assert.Equal(-6.25, result.Value.ReplayGain.Value.TrackGain);
        Assert.Equal(0.987654, result.Value.ReplayGain.Value.AlbumPeak);
    }

    [Fact]
    public void ReadTags_FreeformReplayGain_Utf16Text()
    {
        using var stream = new MemoryStream(CreateMp4WithFreeformTags([
            ("com.apple.iTunes", "REPLAYGAIN_TRACK_GAIN", "-7.50 dB", 2u),
            ("com.apple.iTunes", "REPLAYGAIN_TRACK_PEAK", "0.998877", 2u),
        ]));

        var result = MediaFile.ReadTags(stream, MediaFormat.Mp4);
        Assert.True(result.IsSuccess);
        Assert.NotNull(result.Value.ReplayGain);
        Assert.Equal(-7.5, result.Value.ReplayGain.Value.TrackGain);
        Assert.Equal(0.998877, result.Value.ReplayGain.Value.TrackPeak);
    }

    private static byte[] CreateMp4WithFreeformTags((string Mean, string Name, string Value, uint DataType)[] freeformTags)
    {
        using var ilstPayload = new MemoryStream();
        foreach (var (mean, name, value, dataType) in freeformTags)
        {
            ilstPayload.Write(CreateFreeformAtom(mean, name, value, dataType));
        }

        var ilstAtom = CreateAtom("ilst", ilstPayload.ToArray());
        var metaPayload = new byte[4 + ilstAtom.Length];
        ilstAtom.CopyTo(metaPayload, 4); // Full box version/flags
        var metaAtom = CreateAtom("meta", metaPayload);
        var udtaAtom = CreateAtom("udta", metaAtom);
        return CreateAtom("moov", udtaAtom);
    }

    private static byte[] CreateFreeformAtom(string mean, string name, string value, uint dataType)
    {
        var meanAtom = CreateTextAtom("mean", mean);
        var nameAtom = CreateTextAtom("name", name);

        var valueBytes = dataType == 2 ? Encoding.BigEndianUnicode.GetBytes(value) : Encoding.UTF8.GetBytes(value);
        var dataPayload = new byte[8 + valueBytes.Length];
        BinaryPrimitives.WriteUInt32BigEndian(dataPayload, dataType);
        valueBytes.CopyTo(dataPayload, 8);
        var dataAtom = CreateAtom("data", dataPayload);

        var freeformPayload = new byte[meanAtom.Length + nameAtom.Length + dataAtom.Length];
        meanAtom.CopyTo(freeformPayload, 0);
        nameAtom.CopyTo(freeformPayload, meanAtom.Length);
        dataAtom.CopyTo(freeformPayload, meanAtom.Length + nameAtom.Length);
        return CreateAtom("----", freeformPayload);
    }

    private static byte[] CreateTextAtom(string atomType, string value)
    {
        var valueBytes = Encoding.UTF8.GetBytes(value);
        var payload = new byte[4 + valueBytes.Length]; // Full box version/flags + UTF-8 data
        valueBytes.CopyTo(payload, 4);
        return CreateAtom(atomType, payload);
    }

    private static byte[] CreateAtom(string atomType, byte[] payload)
    {
        var atom = new byte[8 + payload.Length];
        BinaryPrimitives.WriteUInt32BigEndian(atom, (uint)atom.Length);
        Encoding.Latin1.GetBytes(atomType, atom.AsSpan(4, 4));
        payload.CopyTo(atom, 8);
        return atom;
    }

    [Fact]
    public void ReadTags_DeeplyNestedAtoms_ReturnsErrorInsteadOfOverflowingTheStack()
    {
        // An atom size of 0 means "extends to the end of the file", so every 8 bytes adds a nesting level
        var file = new MemoryStream();
        file.Write(CreateAtom("ftyp", new byte[8]));
        for (var i = 0; i < 100_000; i++)
        {
            file.Write([0, 0, 0, 0]);
            file.Write("moov"u8);
        }

        using var stream = new MemoryStream(file.ToArray());
        var result = MediaFile.ReadTags(stream, MediaFormat.Mp4);

        Assert.False(result.IsSuccess);
        Assert.Equal(MediaTagError.CorruptFile, result.Error);
    }

    [Fact]
    public void ReadTags_NestingUpToTheSupportedDepth_IsStillParsed()
    {
        // moov > udta > meta > ilst > ©nam > data is the deepest path a real file uses
        var result = MediaFile.ReadTags(GetTestFilePath("all_fields.m4a"));

        Assert.True(result.IsSuccess);
        Assert.Equal("All Fields Title", result.Value.Title);
    }

    [Fact]
    public void WriteTags_WritesTheMetaHandlerBox()
    {
        var tempFile = Path.GetTempFileName() + ".m4a";
        try
        {
            File.Copy(GetTestFilePath("basic.m4a"), tempFile, overwrite: true);

            var writeResult = MediaFile.WriteTags(tempFile, new MediaTagInfo { Title = "Handler Title" });
            Assert.True(writeResult.IsSuccess);

            var written = File.ReadAllBytes(tempFile);
            var meta = IndexOfAtomType(written, "meta");
            Assert.True(meta >= 0, "No meta atom in the written file.");

            // meta payload: version/flags(4), then the handler box, then ilst
            var handler = meta + 8;
            Assert.Equal(33u, BinaryPrimitives.ReadUInt32BigEndian(written.AsSpan(handler, 4)));
            Assert.Equal("hdlr", Encoding.Latin1.GetString(written, handler + 4, 4));
            Assert.Equal("mdir", Encoding.Latin1.GetString(written, handler + 16, 4));
            Assert.Equal("ilst", Encoding.Latin1.GetString(written, handler + 33 + 4, 4));

            // The tags are still readable through the library itself
            var readResult = MediaFile.ReadTags(tempFile);
            Assert.True(readResult.IsSuccess);
            Assert.Equal("Handler Title", readResult.Value.Title);
        }
        finally
        {
            File.Delete(tempFile);
        }
    }

    [Fact]
    public void WriteTags_AtomRunningToTheEndOfMoov_DoesNotTakeInTheNewTags()
    {
        // A size of 0 declares an atom that runs to the end of its parent, so the udta the writer appends after
        // it must not be read as part of it. basic.m4a ends with moov, which ends with udta: the udta is cut off
        // and replaced by such an atom.
        var source = File.ReadAllBytes(GetTestFilePath("basic.m4a"));
        var moov = (int)FindTopLevelAtom(source, "moov");
        var udta = IndexOfAtomType(source, "udta") - 4;
        Assert.Equal(source.Length, moov + (int)ReadAtomSize(source, moov));

        byte[] bytes = [.. source.AsSpan(0, udta), 0, 0, 0, 0, .. "free"u8];
        BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(moov), (uint)(bytes.Length - moov));

        using var input = new MemoryStream(bytes);
        using var output = new MemoryStream();
        Assert.True(MediaFile.WriteTags(input, output, new MediaTagInfo { Title = "Title" }, MediaFormat.Mp4).IsSuccess);

        output.Position = 0;
        Assert.Equal("Title", MediaFile.ReadTags(output, MediaFormat.Mp4).Value.Title);
    }

    private static int IndexOfAtomType(byte[] data, string atomType)
    {
        var needle = Encoding.Latin1.GetBytes(atomType);
        for (var i = 4; i + 4 <= data.Length; i++)
        {
            if (data.AsSpan(i, 4).SequenceEqual(needle))
                return i;
        }

        return -1;
    }

    [Fact]
    public void WriteTags_CustomFieldsAndMusicBrainzAndConductor_RoundTrip()
    {
        // Mp4Reader fills these from freeform atoms, so a writer that does not emit them silently strips them
        // from every file that goes through the read-modify-write loop.
        var tempFile = Path.GetTempFileName() + ".m4a";
        try
        {
            File.Copy(GetTestFilePath("basic.m4a"), tempFile, overwrite: true);

            var tags = new MediaTagInfo
            {
                Title = "Title",
                Conductor = "The Conductor",
                MusicBrainzTrackId = "track-id",
                MusicBrainzArtistId = "artist-id",
                MusicBrainzAlbumId = "album-id",
                MusicBrainzReleaseGroupId = "release-group-id",
                ReplayGain = new ReplayGainInfo { TrackGain = -3.21, TrackPeak = 0.5 },
            };
            tags.CustomFields["MY FIELD"] = "my value";

            Assert.True(MediaFile.WriteTags(tempFile, tags).IsSuccess);

            var read = MediaFile.ReadTags(tempFile).Value;
            Assert.Equal("The Conductor", read.Conductor);
            Assert.Equal("track-id", read.MusicBrainzTrackId);
            Assert.Equal("artist-id", read.MusicBrainzArtistId);
            Assert.Equal("album-id", read.MusicBrainzAlbumId);
            Assert.Equal("release-group-id", read.MusicBrainzReleaseGroupId);
            Assert.Equal("my value", read.CustomFields["MY FIELD"]);
            Assert.Equal(-3.21, read.ReplayGain?.TrackGain);
            Assert.Equal(0.5, read.ReplayGain?.TrackPeak);
        }
        finally
        {
            File.Delete(tempFile);
        }
    }

    [Fact]
    public void WriteTags_TotalsWithoutNumbers_AreKept()
    {
        var tempFile = Path.GetTempFileName() + ".m4a";
        try
        {
            File.Copy(GetTestFilePath("basic.m4a"), tempFile, overwrite: true);

            Assert.True(MediaFile.WriteTags(tempFile, new MediaTagInfo { Title = "Title", TrackTotal = 12, DiscTotal = 3 }).IsSuccess);

            var tags = MediaFile.ReadTags(tempFile).Value;
            Assert.Equal(12, tags.TrackTotal);
            Assert.Equal(3, tags.DiscTotal);
        }
        finally
        {
            File.Delete(tempFile);
        }
    }

    [Theory]
    [InlineData(70000, 0)]
    [InlineData(0, 70000)]
    public void WriteTags_ValueTooLargeForAnMp4Atom_IsRefused(int bpm, int trackNumber)
    {
        // The MP4 atoms store these in 16 bits. An unchecked cast silently wraps 70000 to 4464.
        var tempFile = Path.GetTempFileName() + ".m4a";
        try
        {
            File.Copy(GetTestFilePath("basic.m4a"), tempFile, overwrite: true);
            var original = File.ReadAllBytes(tempFile);

            var tags = new MediaTagInfo { Title = "Title" };
            if (bpm > 0)
                tags.Bpm = bpm;
            else
                tags.TrackNumber = trackNumber;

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
    public void WriteTags_PreservesIlstItemsTheWriterDoesNotProduce()
    {
        // Sort names, the encoder tool and the gapless flag are the user's data and must survive a tag edit.
        var tempFile = Path.GetTempFileName() + ".m4a";
        try
        {
            File.Copy(GetTestFilePath("basic.m4a"), tempFile, overwrite: true);
            var encoderAtomBefore = Encoding.Latin1.GetString(File.ReadAllBytes(tempFile)).Contains("\u00A9too", StringComparison.Ordinal);
            Assert.True(encoderAtomBefore, "The fixture no longer carries an encoder atom; the test cannot prove anything.");

            Assert.True(MediaFile.WriteTags(tempFile, new MediaTagInfo { Title = "Title" }).IsSuccess);

            // The encoder atom must survive the tag edit
            var after = Encoding.Latin1.GetString(File.ReadAllBytes(tempFile));
            Assert.Contains("\u00A9too", after);
        }
        finally
        {
            File.Delete(tempFile);
        }
    }

    [Fact]
    public void ReadTags_WithArt_MatchesTheCoverFile()
    {
        var result = MediaFile.ReadTags(GetTestFilePath("with_art.m4a"));
        Assert.True(result.IsSuccess);

        var picture = Assert.Single(result.Value.Pictures);
        Assert.Equal("image/png", picture.MimeType);
        Assert.Equal(File.ReadAllBytes(GetTestFilePath("cover.png")), picture.Data);
    }

    [Fact]
    public void WriteTags_MoovBeforeMdat_CorrectsTheChunkOffsets()
    {
        // Sample chunk offsets are absolute file offsets. Resizing moov moves mdat, so leaving stco alone
        // makes the audio of every faststart file decode from the wrong place while the tags still read back.
        var tempFile = Path.GetTempFileName() + ".m4a";
        try
        {
            var faststart = BuildFaststartFile(File.ReadAllBytes(GetTestFilePath("basic.m4a")), out var originalMdatPayload);
            File.WriteAllBytes(tempFile, faststart);

            Assert.Equal(originalMdatPayload, ReadFirstChunkOffset(File.ReadAllBytes(tempFile)));

            Assert.True(MediaFile.WriteTags(tempFile, new MediaTagInfo { Title = "A considerably longer title than the original" }).IsSuccess);

            var written = File.ReadAllBytes(tempFile);
            var newMdatPayload = FindTopLevelAtom(written, "mdat") + 8;
            Assert.NotEqual(originalMdatPayload, newMdatPayload);
            Assert.Equal(newMdatPayload, ReadFirstChunkOffset(written));
        }
        finally
        {
            File.Delete(tempFile);
        }
    }

    /// <summary>Rewrites a file so that moov precedes mdat, as a streaming-optimised encoder produces.</summary>
    private static byte[] BuildFaststartFile(byte[] source, out long mdatPayloadPosition)
    {
        var moovPosition = FindTopLevelAtom(source, "moov");
        var mdatPosition = FindTopLevelAtom(source, "mdat");
        var moovSize = ReadAtomSize(source, moovPosition);
        var mdatSize = ReadAtomSize(source, mdatPosition);

        using var output = new MemoryStream();
        var position = 0;
        while (position + 8 <= source.Length)
        {
            var size = ReadAtomSize(source, position);
            var type = Encoding.Latin1.GetString(source.AsSpan(position + 4, 4));
            if (type is not ("moov" or "mdat"))
                output.Write(source, position, (int)size);

            position += (int)size;
        }

        output.Write(source, (int)moovPosition, (int)moovSize);
        var mdatStart = (int)output.Length;
        output.Write(source, (int)mdatPosition, (int)mdatSize);

        var result = output.ToArray();
        mdatPayloadPosition = mdatStart + 8;

        // Point the chunk offset table at the audio in its new place
        var stco = IndexOf(result, "stco"u8);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(result.AsSpan(stco + 12), (uint)mdatPayloadPosition);
        return result;
    }

    [Fact]
    public void WriteTags_FragmentedFile_CorrectsTheFragmentOffsets()
    {
        // A fragmented file stores absolute file offsets after moov: the base data offset of a track fragment and
        // the position of each fragment in the random access index. Resizing moov moves them.
        var original = BuildFragmentedFile(File.ReadAllBytes(GetTestFilePath("basic.m4a")), sidxBeforeMoov: false);
        var originalBase = ReadFragmentOffsets(original, out var originalMoofOffsets);
        Assert.Equal("FRAGMENT"u8.ToArray(), original.AsSpan((int)originalBase, 8).ToArray());

        var written = WriteMp4(original, new MediaTagInfo { Title = "A considerably longer title than the original" });

        var newMoof = FindTopLevelAtom(written, "moof");
        Assert.NotEqual(FindTopLevelAtom(original, "moof"), newMoof);

        var newBase = ReadFragmentOffsets(written, out var newMoofOffsets);
        Assert.NotEqual(originalBase, newBase);
        Assert.Equal("FRAGMENT"u8.ToArray(), written.AsSpan((int)newBase, 8).ToArray());
        Assert.HasCount(originalMoofOffsets.Length, newMoofOffsets);
        Assert.All(originalMoofOffsets, offset => Assert.Equal(FindTopLevelAtom(original, "moof"), offset));
        Assert.All(newMoofOffsets, offset => Assert.Equal(newMoof, offset));
        Assert.Equal("A considerably longer title than the original", ReadMp4(written).Title);
    }

    [Fact]
    public void WriteTags_SegmentIndexBeforeMoov_IsRefused()
    {
        // The references of a segment index are relative to its end, so an index before moov would span the resized moov.
        var original = BuildFragmentedFile(File.ReadAllBytes(GetTestFilePath("basic.m4a")), sidxBeforeMoov: true);

        using var input = new MemoryStream(original);
        using var output = new MemoryStream();
        var result = MediaFile.WriteTags(input, output, new MediaTagInfo { Title = "A considerably longer title than the original" }, MediaFormat.Mp4);

        Assert.False(result.IsSuccess);
        Assert.Equal(MediaTagError.UnsupportedFormat, result.Error);
    }

    /// <summary>
    /// Appends a movie fragment, whose track fragment header has an explicit base data offset, and a random access
    /// index in 32-bit and 64-bit form, to a faststart file.
    /// </summary>
    private static byte[] BuildFragmentedFile(byte[] source, bool sidxBeforeMoov)
    {
        var faststart = BuildFaststartFile(source, out _);
        using var output = new MemoryStream();
        if (sidxBeforeMoov)
        {
            var moovPosition = (int)FindTopLevelAtom(faststart, "moov");
            output.Write(faststart, 0, moovPosition);

            // version 0, reference_ID, timescale, earliest_presentation_time, first_offset, reserved, reference_count 0
            output.Write(CreateAtom("sidx", new byte[24]));
            output.Write(faststart, moovPosition, faststart.Length - moovPosition);
        }
        else
        {
            output.Write(faststart);
        }

        var moofPosition = output.Length;

        var mfhd = CreateAtom("mfhd", [0, 0, 0, 0, 0, 0, 0, 1]);
        var tfhdPayload = new byte[16];
        BinaryPrimitives.WriteUInt32BigEndian(tfhdPayload, 0x000001); // base-data-offset-present
        BinaryPrimitives.WriteUInt32BigEndian(tfhdPayload.AsSpan(4), 1);
        var trunPayload = new byte[12];
        BinaryPrimitives.WriteUInt32BigEndian(trunPayload, 0x000001); // data-offset-present
        var traf = CreateAtom("traf", [.. CreateAtom("tfhd", tfhdPayload), .. CreateAtom("trun", trunPayload)]);
        var moof = CreateAtom("moof", [.. mfhd, .. traf]);

        // The base data offset points at the payload of the mdat that follows moof
        var basePosition = moofPosition + moof.Length + 8;
        var tfhdInMoof = moof.AsSpan().IndexOf("tfhd"u8) + 4;
        BinaryPrimitives.WriteUInt64BigEndian(moof.AsSpan(tfhdInMoof + 8), (ulong)basePosition);
        output.Write(moof);
        output.Write(CreateAtom("mdat", "FRAGMENT"u8.ToArray()));

        // tfra version 1: time(8), moof_offset(8), traf/trun/sample numbers(1 each)
        var tfra64 = new byte[16 + 19];
        tfra64[0] = 1;
        BinaryPrimitives.WriteUInt32BigEndian(tfra64.AsSpan(4), 1);
        BinaryPrimitives.WriteUInt32BigEndian(tfra64.AsSpan(12), 1);
        BinaryPrimitives.WriteUInt64BigEndian(tfra64.AsSpan(16 + 8), (ulong)moofPosition);
        tfra64[32] = tfra64[33] = tfra64[34] = 1;

        // tfra version 0: time(4), moof_offset(4), traf number(2), trun number(1), sample number(1)
        var tfra32 = new byte[16 + 12];
        BinaryPrimitives.WriteUInt32BigEndian(tfra32.AsSpan(4), 1);
        BinaryPrimitives.WriteUInt32BigEndian(tfra32.AsSpan(8), 0b01_00_00);
        BinaryPrimitives.WriteUInt32BigEndian(tfra32.AsSpan(12), 1);
        BinaryPrimitives.WriteUInt32BigEndian(tfra32.AsSpan(16 + 4), (uint)moofPosition);
        tfra32[25] = tfra32[26] = tfra32[27] = 1;

        var mfroPayload = new byte[8];
        var mfraContent = (byte[])[.. CreateAtom("tfra", tfra64), .. CreateAtom("tfra", tfra32)];
        BinaryPrimitives.WriteUInt32BigEndian(mfroPayload.AsSpan(4), (uint)(8 + mfraContent.Length + 16));
        output.Write(CreateAtom("mfra", [.. mfraContent, .. CreateAtom("mfro", mfroPayload)]));
        return output.ToArray();
    }

    /// <summary>Reads the base data offset of the track fragment and the moof offsets of the random access index.</summary>
    private static long ReadFragmentOffsets(byte[] file, out long[] moofOffsets)
    {
        var moof = (int)FindTopLevelAtom(file, "moof");
        var tfhd = file.AsSpan(moof).IndexOf("tfhd"u8) + moof + 4;
        var baseOffset = (long)BinaryPrimitives.ReadUInt64BigEndian(file.AsSpan(tfhd + 8));

        var mfra = (int)FindTopLevelAtom(file, "mfra");
        var tfra64 = mfra + 8 + 8;
        var tfra32 = tfra64 + 16 + 19 + 8;
        moofOffsets =
        [
            (long)BinaryPrimitives.ReadUInt64BigEndian(file.AsSpan(tfra64 + 16 + 8)),
            BinaryPrimitives.ReadUInt32BigEndian(file.AsSpan(tfra32 + 16 + 4)),
        ];
        return baseOffset;
    }

    private static long ReadFirstChunkOffset(byte[] file)
    {
        var stco = IndexOf(file, "stco"u8);
        Assert.True(stco >= 0, "The file has no chunk offset table.");
        return System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(file.AsSpan(stco + 12));
    }

    private static long FindTopLevelAtom(byte[] file, string type)
    {
        var position = 0;
        while (position + 8 <= file.Length)
        {
            var size = ReadAtomSize(file, position);
            if (Encoding.Latin1.GetString(file.AsSpan(position + 4, 4)) == type)
                return position;

            position += (int)size;
        }

        return -1;
    }

    private static long ReadAtomSize(byte[] file, long position)
        => System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(file.AsSpan((int)position));

    private static int IndexOf(byte[] haystack, ReadOnlySpan<byte> needle) => haystack.AsSpan().IndexOf(needle);

    [Fact]
    public void ReadTags_GnreAtom_IsTheGenre()
    {
        // iTunes stores its built-in genres as an ID3v1 genre index plus one, not as text.
        var file = CreateMp4WithIlstItems(CreateGnreAtom(18));

        Assert.Equal("Rock", ReadMp4(file).Genre);
    }

    [Fact]
    public void ReadTags_GenreTextAndGnreAtom_TheTextWins()
    {
        var file = CreateMp4WithIlstItems(CreateGnreAtom(18), CreateAtom("©gen", CreateAtom("data", [0, 0, 0, 1, 0, 0, 0, 0, .. "Custom"u8])));

        Assert.Equal("Custom", ReadMp4(file).Genre);
    }

    [Fact]
    public void WriteTags_Genre_ReplacesTheGnreAtom()
    {
        var file = CreateMp4WithIlstItems(CreateGnreAtom(18));

        var written = WriteMp4(file, new MediaTagInfo { Genre = "Jazz" });
        Assert.Equal(-1, IndexOfAtomType(written, "gnre"));
        Assert.Equal("Jazz", ReadMp4(written).Genre);

        Assert.Null(ReadMp4(WriteMp4(file, new MediaTagInfo())).Genre);
    }

    [Fact]
    public void WriteTags_CustomFieldOutsideTheItunesNamespace_KeepsItsNamespace()
    {
        var file = CreateMp4WithFreeformTags([("org.example.tool", "Name", "value", 1)]);
        var tags = ReadMp4(file);
        Assert.Equal("value", tags.CustomFields["org.example.tool:Name"]);
        tags.CustomFields["Key:With colon"] = "other";

        var written = WriteMp4(file, tags);

        Assert.True(IndexOf(written, "org.example.tool"u8) >= 0);
        Assert.Equal(-1, IndexOf(written, "org.example.tool:Name"u8));
        var reread = ReadMp4(written);
        Assert.Equal("value", reread.CustomFields["org.example.tool:Name"]);
        Assert.Equal("other", reread.CustomFields["Key:With colon"]);
    }

    [Fact]
    public void WriteTags_SeveralPictures_RoundTripInOneCovrAtom()
    {
        var tags = new MediaTagInfo();
        tags.Pictures.Add(new MediaPicture { MimeType = "image/png", Data = [1, 2, 3] });
        tags.Pictures.Add(new MediaPicture { MimeType = "image/gif", Data = [4, 5, 6] });
        tags.Pictures.Add(new MediaPicture { MimeType = "image/bmp", Data = [7, 8, 9] });

        var written = WriteMp4(File.ReadAllBytes(GetTestFilePath("basic.m4a")), tags);

        var covr = IndexOfAtomType(written, "covr");
        Assert.True(covr >= 0);
        Assert.Equal(-1, IndexOfAtomType(written[(covr + 4)..], "covr"));

        var pictures = ReadMp4(written).Pictures;
        Assert.Equal(new string?[] { "image/png", "image/gif", "image/bmp" }, pictures.Select(picture => picture.MimeType).ToArray());
        Assert.Equal(new byte[] { 4, 5, 6 }, pictures[1].Data);
    }

    [Fact]
    public void ReadTags_FileWithALeadingId3Tag()
    {
        byte[] bytes = [(byte)'I', (byte)'D', (byte)'3', 3, 0, 0, 0, 0, 0, 0, .. File.ReadAllBytes(GetTestFilePath("basic.m4a"))];
        using var stream = new MemoryStream(bytes);

        var result = MediaFile.ReadTags(stream);

        Assert.True(result.IsSuccess);
        Assert.Equal(MediaFormat.Mp4, result.Value.Format);
        Assert.Equal("Test Title", result.Value.Title);
    }

    [Fact]
    public void ReadTags_DurationTooLongForATimeSpan_HasNoDuration()
    {
        // A version 1 mvhd atom stores a 64-bit duration, which can exceed TimeSpan.MaxValue
        var mvhdPayload = new byte[32];
        mvhdPayload[0] = 1;
        BinaryPrimitives.WriteUInt32BigEndian(mvhdPayload.AsSpan(20), 1);
        BinaryPrimitives.WriteUInt64BigEndian(mvhdPayload.AsSpan(24), ulong.MaxValue - 1);
        var file = CreateAtom("moov", CreateAtom("mvhd", mvhdPayload));

        Assert.Null(ReadMp4(file).Duration);
    }

    private static MediaTagInfo ReadMp4(byte[] file)
    {
        using var stream = new MemoryStream(file);
        var result = MediaFile.ReadTags(stream, MediaFormat.Mp4);
        Assert.True(result.IsSuccess, result.ErrorMessage);
        return result.Value;
    }

    private static byte[] WriteMp4(byte[] file, MediaTagInfo tags)
    {
        using var input = new MemoryStream(file);
        using var output = new MemoryStream();
        var result = MediaFile.WriteTags(input, output, tags, MediaFormat.Mp4);
        Assert.True(result.IsSuccess, result.ErrorMessage);
        return output.ToArray();
    }

    private static byte[] CreateGnreAtom(ushort genreId) => CreateAtom("gnre", CreateAtom("data", [0, 0, 0, 0, 0, 0, 0, 0, (byte)(genreId >> 8), (byte)genreId]));

    private static byte[] CreateMp4WithIlstItems(params byte[][] items)
    {
        var ilstAtom = CreateAtom("ilst", items.SelectMany(item => item).ToArray());
        var metaPayload = new byte[4 + ilstAtom.Length];
        ilstAtom.CopyTo(metaPayload, 4); // Full box version/flags
        return CreateAtom("moov", CreateAtom("udta", CreateAtom("meta", metaPayload)));
    }

    [Fact]
    public void ReadTags_VideoTags_Example()
    {
        #region MediaFile_ReadVideoTags
        var tags = MediaFile.ReadTags("TestFiles/tv_show.m4v").Value;
        Assert.Equal(MediaKind.TvShow, tags.MediaKind);
        Assert.Equal("Test Show", tags.TvShow);
        Assert.Equal(1, tags.TvSeason);
        Assert.Equal(2, tags.TvEpisode);
        Assert.Equal("Episode Title", tags.Title);

        // Read from the video stream, never written
        Assert.Equal(64, tags.VideoWidth);
        Assert.Equal(48, tags.VideoHeight);
        #endregion
    }

    [Fact]
    public void ReadTags_TvShowVideo()
    {
        var result = MediaFile.ReadTags(GetTestFilePath("tv_show.m4v"));
        Assert.True(result.IsSuccess);

        var tags = result.Value;
        Assert.Equal(MediaFormat.Mp4, tags.Format);
        Assert.Equal("Episode Title", tags.Title);
        Assert.Equal(MediaKind.TvShow, tags.MediaKind);
        Assert.Equal("Test Show", tags.TvShow);
        Assert.Equal("Test Network", tags.TvNetwork);
        Assert.Equal("S01E02", tags.TvEpisodeId);
        Assert.Equal(1, tags.TvSeason);
        Assert.Equal(2, tags.TvEpisode);
        Assert.Equal("Short description", tags.Description);
        Assert.Equal("Long description", tags.LongDescription);
        Assert.Equal(64, tags.VideoWidth);
        Assert.Equal(48, tags.VideoHeight);
        Assert.NotNull(tags.Duration);
        Assert.Equal(1.0, tags.Duration.Value.TotalSeconds, 0.1);

        // The HD flag and the encoder have no property
        Assert.Contains("hdvd", tags.NativeFields!.Select(field => field.Id));
        Assert.Contains("\u00A9too", tags.NativeFields!.Select(field => field.Id));
    }

    [Theory]
    [InlineData("video_only.mp4", "Video Only", 64, 48, 2.0)]
    [InlineData("basic.mov", "QuickTime Title", 32, 16, 1.0)]
    public void ReadTags_VideoFiles(string fileName, string title, int width, int height, double durationSeconds)
    {
        Assert.Equal(MediaFormat.Mp4, MediaFile.DetectFormat(GetTestFilePath(fileName)));

        var tags = ReadMp4(File.ReadAllBytes(GetTestFilePath(fileName)));

        Assert.Equal(title, tags.Title);
        Assert.Equal(width, tags.VideoWidth);
        Assert.Equal(height, tags.VideoHeight);
        Assert.NotNull(tags.Duration);
        Assert.Equal(durationSeconds, tags.Duration.Value.TotalSeconds, 0.1);
    }

    [Fact]
    public void ReadTags_AudioFile_HasNoVideoSize()
    {
        var tags = ReadMp4(File.ReadAllBytes(GetTestFilePath("basic.m4a")));

        Assert.Null(tags.VideoWidth);
        Assert.Null(tags.VideoHeight);
    }

    [Theory]
    [InlineData("basic.m4a")]
    [InlineData("tv_show.m4v")]
    [InlineData("basic.mov")]
    public void WriteTags_VideoFields_RoundTrip(string fileName)
    {
        var original = File.ReadAllBytes(GetTestFilePath(fileName));
        var tags = new MediaTagInfo
        {
            Title = "Pilot",
            MediaKind = MediaKind.Movie,
            Description = "A description",
            LongDescription = "A much longer description",
            TvShow = "Show",
            TvNetwork = "Network",
            TvEpisodeId = "S02E05",
            TvSeason = 2,
            TvEpisode = 5,
        };

        var readBack = ReadMp4(WriteMp4(original, tags));

        Assert.Equal("Pilot", readBack.Title);
        Assert.Equal(MediaKind.Movie, readBack.MediaKind);
        Assert.Equal("A description", readBack.Description);
        Assert.Equal("A much longer description", readBack.LongDescription);
        Assert.Equal("Show", readBack.TvShow);
        Assert.Equal("Network", readBack.TvNetwork);
        Assert.Equal("S02E05", readBack.TvEpisodeId);
        Assert.Equal(2, readBack.TvSeason);
        Assert.Equal(5, readBack.TvEpisode);

        var originalTags = ReadMp4(original);
        Assert.Equal(originalTags.Duration, readBack.Duration);
        Assert.Equal(originalTags.VideoWidth, readBack.VideoWidth);
    }

    [Fact]
    public void WriteTags_QuickTimeTextRecords_AreMovedToTheMetadataItems()
    {
        var original = File.ReadAllBytes(GetTestFilePath("basic.mov"));
        var tags = ReadMp4(original);
        Assert.Equal("QuickTime Title", tags.Title);

        // Kept when the tags are written back
        var written = WriteMp4(original, tags);
        Assert.Equal("QuickTime Title", ReadMp4(written).Title);

        // Removed with the field: the record does not bring it back
        tags.Title = null;
        Assert.Null(ReadMp4(WriteMp4(written, tags)).Title);
        Assert.Equal(-1, WriteMp4(original, tags).AsSpan().IndexOf("QuickTime Title"u8));
    }

    [Fact]
    public void WriteTags_QuickTimeTextRecordInSeveralLanguages_IsKept()
    {
        // Adds a French text to the ©nam record, the last record but one of udta, the last atom of moov
        var original = File.ReadAllBytes(GetTestFilePath("basic.mov"));
        var record = original.AsSpan().IndexOf((ReadOnlySpan<byte>)[0xA9, (byte)'n', (byte)'a', (byte)'m']) - 4;
        var recordSize = (int)BinaryPrimitives.ReadUInt32BigEndian(original.AsSpan(record));
        byte[] french = [0, 5, 0x15, 0xC7, .. "Titre"u8];
        var file = (byte[])[.. original.AsSpan(0, record + recordSize), .. french, .. original.AsSpan(record + recordSize)];
        foreach (var atomType in (string[])["moov", "udta"])
        {
            var atom = file.AsSpan().IndexOf(Encoding.Latin1.GetBytes(atomType)) - 4;
            BinaryPrimitives.WriteUInt32BigEndian(file.AsSpan(atom), BinaryPrimitives.ReadUInt32BigEndian(file.AsSpan(atom)) + (uint)french.Length);
        }

        BinaryPrimitives.WriteUInt32BigEndian(file.AsSpan(record), (uint)(recordSize + french.Length));

        var tags = ReadMp4(file);
        Assert.Null(tags.Title);

        var written = WriteMp4(file, new MediaTagInfo { Artist = "Artist" });
        Assert.True(written.AsSpan().IndexOf("Titre"u8) >= 0);
        Assert.True(written.AsSpan().IndexOf("QuickTime Title"u8) >= 0);
    }

    [Fact]
    public void WriteTags_NativeFields()
    {
        var original = File.ReadAllBytes(GetTestFilePath("tv_show.m4v"));
        var tags = ReadMp4(original);

        // Writing a new MediaTagInfo keeps the items of the file
        Assert.Contains("hdvd", ReadMp4(WriteMp4(original, new MediaTagInfo { Title = "Title" })).NativeFields!.Select(field => field.Id));

        // Writing the native fields replaces them
        tags.NativeFields!.Clear();
        var gapless = (byte[])[0, 0, 0, 9, .. "data"u8, 0, 0, 0, 21, 0, 0, 0, 0, 1];
        tags.NativeFields.Add(new MediaNativeField { TagType = MediaTagType.Mp4, Id = "pgap", Data = gapless });
        var readBack = ReadMp4(WriteMp4(original, tags));

        var nativeField = Assert.Single(readBack.NativeFields!);
        Assert.Equal("pgap", nativeField.Id);
        Assert.Equal(gapless, nativeField.Data);
        Assert.Equal("Test Show", readBack.TvShow);

        // Removing the tags removes them
        using var output = new MemoryStream();
        Assert.True(MediaFile.RemoveTags(new MemoryStream(original, writable: false), output, MediaFormat.Mp4).IsSuccess);
        Assert.Empty(ReadMp4(output.ToArray()).NativeFields!);
    }

    [Theory]
    [InlineData("\u00A9nam")]
    [InlineData("tvsh")]
    [InlineData("moov")]
    [InlineData("stco")]
    [InlineData("saio")]
    [InlineData("iloc")]
    [InlineData("abc")]
    [InlineData("\u0100abc")]
    public void WriteTags_InvalidNativeField_Fails(string type)
    {
        var tags = new MediaTagInfo { NativeFields = [new MediaNativeField { TagType = MediaTagType.Mp4, Id = type, Data = [0] }] };

        var result = MediaFile.WriteTags(new MemoryStream(File.ReadAllBytes(GetTestFilePath("basic.m4a")), writable: false), new MemoryStream(), tags, MediaFormat.Mp4);

        Assert.False(result.IsSuccess);
        Assert.Equal(MediaTagError.InvalidTagData, result.Error);
    }

    [Fact]
    public void WriteTags_FullDate_IsKeptUnlessTheYearChanges()
    {
        var file = CreateMp4WithIlstItems(CreateAtom("\u00A9day", CreateAtom("data", [0, 0, 0, 1, 0, 0, 0, 0, .. "2024-07-26T07:00:00Z"u8])));
        var tags = ReadMp4(file);
        Assert.Equal(2024, tags.Year);

        tags.Title = "New title";
        Assert.True(WriteMp4(file, tags).AsSpan().IndexOf("2024-07-26T07:00:00Z"u8) >= 0);

        tags.Year = 2025;
        Assert.True(WriteMp4(file, tags).AsSpan().IndexOf("2024-07-26T07:00:00Z"u8) < 0);
        Assert.Equal(2025, ReadMp4(WriteMp4(file, tags)).Year);
    }

    [Fact]
    public void WriteTags_ReplayGainThatDoesNotParse_IsKept()
    {
        var file = CreateMp4WithFreeformTags([("com.apple.iTunes", "REPLAYGAIN_TRACK_GAIN", "unknown", 1)]);
        var tags = ReadMp4(file);
        Assert.Null(tags.ReplayGain);
        Assert.Equal("unknown", tags.CustomFields["REPLAYGAIN_TRACK_GAIN"]);
        Assert.Equal("unknown", ReadMp4(WriteMp4(file, tags)).CustomFields["REPLAYGAIN_TRACK_GAIN"]);
    }

    [Theory]
    [InlineData("basic.m4a")]
    [InlineData("basic.mov")]
    [InlineData("tv_show.m4v")]
    public void ReadTags_Duration_UsesTheEditList(string fileName)
    {
        Assert.Equal(1d, MediaFile.ReadTags(GetTestFilePath(fileName)).Value.Duration!.Value.TotalSeconds, 0.0011);
    }

    [Theory]
    [InlineData(1000, 48000, 0, 500, 100, 0.5)] // Trimmed
    [InlineData(1000, 48000, 96000, 0, 48000, 1)] // Open-ended edit
    [InlineData(1000, 48000, 0, 0, 0, 3)] // Fragmented: the duration is in mehd
    [InlineData(1000, 48000, 96000, null, 0, 2)] // No edit list
    public void ReadTags_Duration_Edits(int movieScale, int mediaScale, int mediaDuration, int? editDuration, int mediaTime, double expected)
    {
        byte[] edits = editDuration is { } value ? CreateAtom("edts", CreateAtom("elst", [0, 0, 0, 0, 0, 0, 0, 1, .. Int32(value), .. Int32(mediaTime), 0, 1, 0, 0])) : [];
        var track = CreateAtom("trak", [.. edits, .. CreateAtom("mdia", [.. CreateAtom("hdlr", [0, 0, 0, 0, 0, 0, 0, 0, .. "soun"u8, 0]), .. CreateAtom("mdhd", Header(mediaScale, mediaDuration))])]);
        var file = CreateAtom("moov", [.. CreateAtom("mvhd", Header(movieScale, 0)), .. track, .. CreateAtom("mvex", CreateAtom("mehd", [0, 0, 0, 0, .. Int32(3000)]))]);

        Assert.Equal(expected, ReadMp4(file).Duration!.Value.TotalSeconds, 0.0001);

        static byte[] Header(int scale, int duration) => [.. new byte[12], .. Int32(scale), .. Int32(duration)];
        static byte[] Int32(int value) => [(byte)(value >> 24), (byte)(value >> 16), (byte)(value >> 8), (byte)value];
    }

    private static byte[] DataAtom(byte type, byte locale, byte[] value) => CreateAtom("data", [0, 0, 0, type, 0, 0, 0, locale, .. value]);

    private static byte[] FreeformAtom(string mean, string name, params byte[][] data)
        => CreateAtom("----", [.. CreateTextAtom("mean", mean), .. CreateTextAtom("name", name), .. data.SelectMany(item => item)]);

    [Fact]
    public void WriteTags_Utf16Text_IsDecodedAndKept()
    {
        var item = CreateAtom("\u00A9nam", DataAtom(2, 0, [0, 0x41, 0, 0x42]));
        var file = CreateMp4WithIlstItems(item);
        var tags = ReadMp4(file);
        Assert.Equal("AB", tags.Title);

        tags.Artist = "Artist";
        Assert.True(IndexOf(WriteMp4(file, tags), item) >= 0);
        tags.Title = "CD";
        Assert.Equal("CD", ReadMp4(WriteMp4(file, tags)).Title);
    }

    [Fact]
    public void WriteTags_SeveralValues_AreKeptUnlessTheFieldChanges()
    {
        var artist = CreateAtom("\u00A9ART", [.. DataAtom(1, 0, "Alice"u8.ToArray()), .. DataAtom(1, 7, "Bobby"u8.ToArray())]);
        var otherArtist = CreateAtom("\u00A9ART", DataAtom(1, 0, "Carol"u8.ToArray()));
        var track = CreateAtom("trkn", DataAtom(0, 5, [0, 0, 0, 3, 0, 9, 0, 0]));
        var freeform = FreeformAtom("com.apple.iTunes", "MOOD", DataAtom(1, 0, "Happy"u8.ToArray()), DataAtom(1, 0, "Sad"u8.ToArray()));
        var otherFreeform = FreeformAtom("com.apple.iTunes", "mood", DataAtom(1, 0, "Calm"u8.ToArray()));
        var file = CreateMp4WithIlstItems(artist, otherArtist, track, freeform, otherFreeform);

        var tags = ReadMp4(file);
        Assert.Equal("Alice", tags.Artist);
        Assert.Equal("Happy", tags.CustomFields["MOOD"]);
        tags.Title = "Title";
        var written = WriteMp4(file, tags);
        foreach (var item in new[] { artist, otherArtist, track, freeform, otherFreeform })
        {
            Assert.True(IndexOf(written, item) >= 0);
        }

        Assert.Equal(written, WriteMp4(written, ReadMp4(written)));

        tags.Artist = "Dave";
        tags.CustomFields.Remove("MOOD");
        written = WriteMp4(file, tags);
        Assert.Equal("Dave", ReadMp4(written).Artist);
        Assert.Empty(ReadMp4(written).CustomFields);
        Assert.True(IndexOf(written, "Bobby"u8) < 0 && IndexOf(written, "Carol"u8) < 0 && IndexOf(written, "Calm"u8) < 0);
    }

    [Fact]
    public void WriteTags_FreeformThatIsNotText_IsANativeField()
    {
        var number = FreeformAtom("com.apple.iTunes", "TESTINTEGER", DataAtom(22, 0, [0xFF, 0xFF, 0xFF, 0xFF]));
        var binary = FreeformAtom("com.apple.iTunes", "BINARY", DataAtom(0, 0, [1, 0, 2, 0xFF]));
        var file = CreateMp4WithIlstItems(number, binary);

        var tags = ReadMp4(file);
        Assert.Empty(tags.CustomFields);
        Assert.Equal(["----", "----"], tags.NativeFields!.Select(field => field.Id).ToArray());

        foreach (var written in new[] { WriteMp4(file, tags), WriteMp4(file, new MediaTagInfo { Title = "Title" }) })
        {
            Assert.True(IndexOf(written, number) >= 0);
            Assert.True(IndexOf(written, binary) >= 0);
        }
    }

    [Fact]
    public void WriteTags_NativeFreeformThatIsText_IsRefused()
    {
        var content = FreeformAtom("com.apple.iTunes", "MOOD", DataAtom(1, 0, "Happy"u8.ToArray()))[8..];
        foreach (var data in new[] { content, [0] })
        {
            var tags = new MediaTagInfo { NativeFields = [new MediaNativeField { TagType = MediaTagType.Mp4, Id = "----", Data = data }] };
            Assert.Equal(MediaTagError.InvalidTagData, MediaFile.WriteTags(new MemoryStream(File.ReadAllBytes(GetTestFilePath("basic.m4a"))), new MemoryStream(), tags, MediaFormat.Mp4).Error);
        }
    }

    [Fact]
    public void WriteTags_ItunesFreeformWithColon_KeepsItsNamespaceAndName()
    {
        var value = DataAtom(1, 0, "value"u8.ToArray());
        var itunes = FreeformAtom("com.apple.iTunes", "org.example.tool:foobar", value);
        var other = FreeformAtom("org.example.tool", "foobar", DataAtom(1, 0, "other"u8.ToArray()));
        var file = CreateMp4WithIlstItems(itunes, other);

        var tags = ReadMp4(file);
        Assert.Equal("value", tags.CustomFields["org.example.tool:foobar"]);
        var written = WriteMp4(file, tags);
        Assert.True(IndexOf(written, itunes) >= 0);
        Assert.True(IndexOf(written, other) >= 0);

        tags.CustomFields["org.example.tool:foobar"] = "changed";
        Assert.True(IndexOf(WriteMp4(file, tags), FreeformAtom("com.apple.iTunes", "org.example.tool:foobar", DataAtom(1, 0, "changed"u8.ToArray()))) >= 0);
    }

    [Theory]
    [InlineData(null, "89504E47", "image/png")]
    [InlineData("", "47494638", "image/gif")]
    [InlineData(null, "FFD8FFE0", "image/jpeg")]
    [InlineData(null, "424D0000", "image/bmp")]
    [InlineData("image/jpg", "00", "image/jpeg")]
    [InlineData(null, "00", null)]
    [InlineData("image/webp", "00", null)]
    public void WriteTags_CoverArtType(string? mimeType, string data, string? expected)
    {
        var tags = new MediaTagInfo();
        tags.Pictures.Add(new MediaPicture { MimeType = mimeType, Data = Convert.FromHexString(data) });
        using var output = new MemoryStream();
        var result = MediaFile.WriteTags(new MemoryStream(File.ReadAllBytes(GetTestFilePath("basic.m4a"))), output, tags, MediaFormat.Mp4);

        Assert.Equal(expected is not null, result.IsSuccess);
        if (expected is not null)
            Assert.Equal(expected, Assert.Single(ReadMp4(output.ToArray()).Pictures).MimeType);
        else
            Assert.Equal(MediaTagError.InvalidTagData, result.Error);
    }

    [Theory]
    [InlineData(0x15C7, "FEFF004100420043", "ABC")]
    [InlineData(0x15C7, "C3A9", "\u00E9")]
    [InlineData(0, "8E", "\u00E9")]
    [InlineData(32, "8FF0E8E2E5F220ECE8F02031323334", "\u041F\u0440\u0438\u0432\u0435\u0442 \u043C\u0438\u0440 1234")]
    [InlineData(11, "93FA967B", "\u65E5\u672C")]
    [InlineData(21, "B3DB", null)] // Hindi
    public void ReadTags_QuickTimeTextEncodings(int language, string text, string? expected)
    {
        var bytes = Convert.FromHexString(text);
        var record = CreateAtom("\u00A9nam", [0, (byte)bytes.Length, (byte)(language >> 8), (byte)language, .. bytes]);
        var file = CreateAtom("moov", CreateAtom("udta", record));

        var tags = ReadMp4(file);
        Assert.Equal(expected, tags.Title);

        // A record that cannot be decoded is kept
        var written = WriteMp4(file, tags);
        Assert.Equal(expected is null, IndexOf(written, record) >= 0);
        Assert.Equal(expected, ReadMp4(written).Title);
    }

    private static byte[] TextItem(string type, string value) => CreateAtom(type, DataAtom(1, 0, Encoding.UTF8.GetBytes(value)));

    private static byte[] MovieHeader(int seconds) => CreateAtom("mvhd", [.. new byte[12], 0, 0, 0, 1, 0, 0, 0, (byte)seconds]);

    private static MediaTagError? TryWriteMp4(byte[] file, MediaTagInfo tags)
        => MediaFile.WriteTags(new MemoryStream(file, writable: false), new MemoryStream(), tags, MediaFormat.Mp4).Error;

    [Fact]
    public void ReadAndWriteTags_UserDataEndedByAZero()
    {
        // QuickTime allows a 32-bit 0 after the last atom of udta
        byte[] title = CreateAtom("\u00A9nam", [0, 5, 0x55, 0xC4, .. "Title"u8]);
        var file = CreateAtom("moov", [.. CreateAtom("udta", [.. title, 0, 0, 0, 0]), .. MovieHeader(3)]);
        var tags = ReadMp4(file);
        Assert.Equal("Title", tags.Title);
        Assert.Equal(TimeSpan.FromSeconds(3), tags.Duration);

        tags.Artist = "Artist";
        var written = WriteMp4(file, tags);
        tags = ReadMp4(written);
        Assert.Equal("Title", tags.Title);
        Assert.Equal("Artist", tags.Artist);
        Assert.Equal(TimeSpan.FromSeconds(3), tags.Duration);

        tags.Artist = "Other artist";
        Assert.Equal("Other artist", ReadMp4(WriteMp4(written, tags)).Artist);
    }

    [Theory]
    [InlineData(new byte[] { 0, 0, 0, 1 })]
    [InlineData(new byte[] { 0, 0, 0 })]
    public void WriteTags_UserDataEndedByOtherBytes_IsRefused(byte[] end)
    {
        byte[] title = CreateAtom("\u00A9nam", [0, 5, 0x55, 0xC4, .. "Title"u8]);
        var file = CreateAtom("moov", CreateAtom("udta", [.. title, .. end]));

        Assert.Equal("Title", ReadMp4(file).Title);
        Assert.Equal(MediaTagError.CorruptFile, TryWriteMp4(file, new MediaTagInfo { Title = "New title" }));
    }

    [Fact]
    public void ReadTags_MalformedAtom_DoesNotHideTheOtherOnes()
    {
        // The track holds an atom larger than itself
        var track = CreateAtom("trak", [0, 0, 1, 0, .. "mdia"u8]);
        var tags = CreateMp4WithIlstItems(TextItem("\u00A9nam", "Title")).AsSpan(8).ToArray();
        var file = CreateAtom("moov", [.. track, .. MovieHeader(3), .. tags]);

        var readBack = ReadMp4(file);
        Assert.Equal("Title", readBack.Title);
        Assert.Equal(TimeSpan.FromSeconds(3), readBack.Duration);

        // A rewrite could lose what follows the malformed atom
        Assert.Equal(MediaTagError.CorruptFile, TryWriteMp4(file, readBack));
    }

    [Fact]
    public void ReadTags_FileWithThousandsOfAtoms()
    {
        var free = CreateAtom("free", []);
        var many = Enumerable.Range(0, 70_000).SelectMany(_ => free).ToArray();
        var movie = CreateMp4WithIlstItems(TextItem("\u00A9nam", "Title"));

        Assert.Equal("Title", ReadMp4([.. movie, .. many]).Title);
        Assert.Equal("Title", ReadMp4([.. many, .. movie]).Title);
    }

    [Fact]
    public void WriteTags_DateThatDoesNotParse_IsKeptUnlessTheYearIsSet()
    {
        var item = TextItem("\u00A9day", "Spring");
        var file = CreateMp4WithIlstItems(item);
        var tags = ReadMp4(file);
        Assert.Null(tags.Year);
        Assert.Equal("\u00A9day", Assert.Single(tags.NativeFields!).Id);

        tags.Title = "Title";
        Assert.True(IndexOf(WriteMp4(file, tags), item) >= 0);
        Assert.True(IndexOf(WriteMp4(file, new MediaTagInfo { Title = "Title" }), item) >= 0);

        tags.Year = 2025;
        foreach (var written in (byte[][])[WriteMp4(file, tags), WriteMp4(file, new MediaTagInfo { Year = 2025 })])
        {
            Assert.True(IndexOf(written, "Spring"u8) < 0);
            Assert.Equal(2025, ReadMp4(written).Year);
            Assert.Empty(ReadMp4(written).NativeFields!);
        }

        tags = ReadMp4(file);
        tags.NativeFields!.Clear();
        Assert.True(IndexOf(WriteMp4(file, tags), "Spring"u8) < 0);
    }

    [Fact]
    public void WriteTags_NativeDateWithAtomsNestedTooDeeply_IsRefused()
    {
        var data = Enumerable.Repeat<byte[]>([0, 0, 0, 0, .. "udta"u8], 100).SelectMany(atom => atom).ToArray();
        var tags = new MediaTagInfo { NativeFields = [new MediaNativeField { TagType = MediaTagType.Mp4, Id = "\u00A9day", Data = data }] };
        using var input = File.OpenRead(GetTestFilePath("basic.m4a"));
        using var output = new MemoryStream();
        Assert.Equal(MediaTagError.InvalidTagData, MediaFile.WriteTags(input, output, tags, MediaFormat.Mp4).Error);
    }

    [Fact]
    public void WriteTags_DateThatDoesNotParseNextToAValidOne_IsKeptUnlessTheYearChanges()
    {
        var file = CreateMp4WithIlstItems(TextItem("\u00A9day", "Spring"), TextItem("\u00A9day", "2024"));
        var tags = ReadMp4(file);
        Assert.Equal(2024, tags.Year);
        Assert.Empty(tags.NativeFields!);

        tags.Title = "Title";
        var written = WriteMp4(file, tags);
        Assert.True(IndexOf(written, "Spring"u8) >= 0);
        Assert.Equal(2024, ReadMp4(written).Year);

        tags.Year = 2025;
        Assert.True(IndexOf(WriteMp4(file, tags), "Spring"u8) < 0);
    }

    [Fact]
    public void WriteTags_NativeDateThatParses_IsRefused()
    {
        var tags = new MediaTagInfo { NativeFields = [new MediaNativeField { TagType = MediaTagType.Mp4, Id = "\u00A9day", Data = DataAtom(1, 0, "2024"u8.ToArray()) }] };

        Assert.Equal(MediaTagError.InvalidTagData, TryWriteMp4(CreateMp4WithIlstItems(), tags));
    }

    /// <summary>Creates the metadata ffmpeg writes with <c>-movflags use_metadata_tags</c>: the type of an item is the index of its key.</summary>
    private static byte[] CreateKeyedMp4(params (string Key, byte[] Data)[] items)
    {
        byte[] keys = [0, 0, 0, 0, 0, 0, 0, (byte)items.Length, .. items.SelectMany(item => CreateAtom("mdta", Encoding.UTF8.GetBytes(item.Key)))];
        var list = items.SelectMany((item, index) => CreateAtom("\0\0\0" + (char)(index + 1), item.Data)).ToArray();
        byte[] handler = [0, 0, 0, 0, 0, 0, 0, 0, .. "mdta"u8, .. new byte[13]];
        return CreateAtom("moov", CreateAtom("udta", CreateAtom("meta", [0, 0, 0, 0, .. CreateAtom("hdlr", handler), .. CreateAtom("keys", keys), .. CreateAtom("ilst", list)])));
    }

    [Fact]
    public void ReadAndWriteTags_KeyedMetadata()
    {
        var file = CreateKeyedMp4(
            ("title", DataAtom(1, 0, "Title"u8.ToArray())),
            ("com.apple.quicktime.artist", DataAtom(1, 0, "Artist"u8.ToArray())),
            ("track", DataAtom(1, 0, "3/12"u8.ToArray())),
            ("date", DataAtom(1, 0, "2024-05-06"u8.ToArray())),
            ("my key", DataAtom(1, 0, "My value"u8.ToArray())),
            ("com.android.capture.fps", DataAtom(23, 0, [0x41, 0xF0, 0, 0])),
            ("blob", DataAtom(0, 0, [0xFF, 0, 1])));

        var tags = ReadMp4(file);
        Check(tags);

        tags.Album = "Album";
        var written = WriteMp4(file, tags);
        Check(ReadMp4(written));
        Assert.Equal("Album", ReadMp4(written).Album);
        Assert.True(IndexOf(written, "keys"u8) < 0);
        Assert.True(IndexOf(written, "2024-05-06"u8) >= 0);

        // What a new MediaTagInfo keeps does not depend on the keys either
        written = WriteMp4(file, new MediaTagInfo { Title = "New title" });
        var native = Assert.Single(ReadMp4(written).NativeFields!);
        Assert.True(IndexOf(native.Data, "blob"u8) >= 0);

        static void Check(MediaTagInfo tags)
        {
            Assert.Equal("Title", tags.Title);
            Assert.Equal("Artist", tags.Artist);
            Assert.Equal(3, tags.TrackNumber);
            Assert.Equal(12, tags.TrackTotal);
            Assert.Equal(2024, tags.Year);
            Assert.Equal("My value", tags.CustomFields["my key"]);
            Assert.Equal("30", tags.CustomFields["com.android.capture.fps"]);
            Assert.Equal("----", Assert.Single(tags.NativeFields!).Id);
        }
    }

    [Fact]
    public void ReadTags_KeyedMetadataWithAnIndexOutOfRange_IsIgnored()
    {
        var file = CreateKeyedMp4(("title", DataAtom(1, 0, "Title"u8.ToArray())), ("artist", DataAtom(1, 0, "Artist"u8.ToArray())));
        var item = IndexOf(file, [0, 0, 0, 2, 0, 0, 0, 22]);
        file[item + 3] = 9;

        var tags = ReadMp4(file);
        Assert.Equal("Title", tags.Title);
        Assert.Null(tags.Artist);
        Assert.Empty(tags.NativeFields!);
    }

    [Theory]
    [InlineData(0, false)]
    [InlineData(0, true)]
    [InlineData(1, false)]
    [InlineData(1, true)]
    public void WriteTags_AuxiliaryInformationOffsets_AreCorrected(byte version, bool hasType)
    {
        byte[] Build(int position)
        {
            byte[] offsets = version == 0 ? [.. Int32(4), .. Int32(position)] : [.. new byte[7], 4, 0, 0, 0, 0, .. Int32(position)];
            byte[] type = hasType ? [.. "cenc"u8, 0, 0, 0, 0] : [];
            var saio = CreateAtom("saio", [version, 0, 0, (byte)(hasType ? 1 : 0), .. type, 0, 0, 0, 2, .. offsets]);
            return CreateAtom("moov", CreateAtom("trak", CreateAtom("mdia", CreateAtom("minf", CreateAtom("stbl", saio)))));
        }

        var position = Build(0).Length + 8;
        byte[] file = [.. Build(position), .. CreateAtom("mdat", "SAMPLES"u8.ToArray())];
        var written = WriteMp4(file, new MediaTagInfo { Title = "Title" });

        var entries = IndexOf(written, "saio"u8) + 4 + 4 + (hasType ? 8 : 0) + 4;
        var size = version == 0 ? 4 : 8;
        Assert.Equal(4, ReadOffset(written.AsSpan(entries, size)));
        Assert.Equal(IndexOf(written, "SAMPLES"u8), ReadOffset(written.AsSpan(entries + size, size)));
        Assert.NotEqual(position, IndexOf(written, "SAMPLES"u8));
    }

    private static byte[] Int32(int value) => [(byte)(value >> 24), (byte)(value >> 16), (byte)(value >> 8), (byte)value];

    private static long ReadOffset(ReadOnlySpan<byte> data) => data.Length == 4 ? BinaryPrimitives.ReadUInt32BigEndian(data) : BinaryPrimitives.ReadInt64BigEndian(data);

    /// <summary>Builds a file whose images are located by an <c>iloc</c> atom before <c>moov</c>, as an animated AVIF file is.</summary>
    private static byte[] CreateImageSequence(byte version, bool useBaseOffset, byte constructionMethod)
    {
        var movie = CreateAtom("moov", MovieHeader(3));
        var file = Build(0);
        return Build(IndexOf(file, "IMAGE"u8));

        byte[] Build(int position)
        {
            byte[] id = version == 2 ? [0, 0, 0, 1] : [0, 1];
            byte[] method = version == 0 ? [] : [0, constructionMethod];
            byte[] offsets = useBaseOffset ? [0, 0, 0, 0, .. Int32(position), 0, 1, 0, 0, 0, 0] : [0, 0, 0, 0, 0, 0, 0, 0, 0, 1, .. Int32(position)];
            byte[] iloc = [version, 0, 0, 0, 0x44, 0x80, .. id, .. id, .. method, 0, 0, .. offsets, 0, 0, 0, 5];
            var meta = CreateAtom("meta", [0, 0, 0, 0, .. CreateAtom("iloc", iloc)]);
            return [.. CreateAtom("ftyp", [.. "avis"u8, 0, 0, 0, 0]), .. meta, .. movie, .. CreateAtom("mdat", "IMAGE"u8.ToArray())];
        }
    }

    [Theory]
    [InlineData(0, false)]
    [InlineData(0, true)]
    [InlineData(1, false)]
    [InlineData(1, true)]
    [InlineData(2, false)]
    [InlineData(2, true)]
    public void WriteTags_ItemLocations_AreCorrected(byte version, bool useBaseOffset)
    {
        var file = CreateImageSequence(version, useBaseOffset, constructionMethod: 0);
        var written = WriteMp4(file, new MediaTagInfo { Title = "Title" });

        // The last 12 bytes: the end of the base offset or the number of extents, the offset and the length of the extent
        var end = IndexOf(written, "moov"u8) - 4;
        var extent = (int)ReadOffset(written.AsSpan(end - 8, 4));
        var baseOffset = (int)ReadOffset(written.AsSpan(end - 18, 8));
        Assert.Equal(useBaseOffset ? 0 : baseOffset + extent, extent);
        Assert.Equal(IndexOf(written, "IMAGE"u8), baseOffset + extent);
        Assert.NotEqual(IndexOf(file, "IMAGE"u8), IndexOf(written, "IMAGE"u8));
    }

    [Fact]
    public void WriteTags_ItemLocationsInTheMetadata_AreKept()
    {
        var file = CreateImageSequence(version: 1, useBaseOffset: false, constructionMethod: 1);
        var written = WriteMp4(file, new MediaTagInfo { Title = "Title" });

        var movie = IndexOf(file, "moov"u8);
        Assert.Equal(file.AsSpan(0, movie - 4).ToArray(), written.AsSpan(0, movie - 4).ToArray());
    }

    [Fact]
    public void WriteTags_TruncatedItemLocations_AreRefused()
    {
        var file = CreateImageSequence(version: 0, useBaseOffset: false, constructionMethod: 0);

        // Two extents instead of one
        file[IndexOf(file, "moov"u8) - 13] = 2;
        Assert.Equal(MediaTagError.CorruptFile, TryWriteMp4(file, new MediaTagInfo { Title = "Title" }));
    }
}
