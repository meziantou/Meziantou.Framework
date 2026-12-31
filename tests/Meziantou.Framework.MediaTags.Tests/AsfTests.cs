using System.Buffers.Binary;

namespace Meziantou.Framework.MediaTags.Tests;

public sealed class AsfTests
{
    private static string GetTestFilePath(string fileName) => Path.Combine("TestFiles", fileName);

    private static byte[] ReadTestFile(string fileName) => File.ReadAllBytes(GetTestFilePath(fileName));

    private static MediaTagInfo Read(byte[] file)
    {
        var result = MediaFile.ReadTags(new MemoryStream(file, writable: false), MediaFormat.Asf);
        Assert.True(result.IsSuccess, result.ErrorMessage);
        return result.Value;
    }

    private static byte[] Write(byte[] file, MediaTagInfo tags)
    {
        using var output = new MemoryStream();
        var result = MediaFile.WriteTags(new MemoryStream(file, writable: false), output, tags, MediaFormat.Asf);
        Assert.True(result.IsSuccess, result.ErrorMessage);
        return output.ToArray();
    }

    [Theory]
    [InlineData("basic.wma")]
    [InlineData("basic.wmv")]
    public void DetectFormat(string fileName)
    {
        Assert.Equal(MediaFormat.Asf, MediaFile.DetectFormat(GetTestFilePath(fileName)));
    }

    [Fact]
    public void ReadTags_BasicWma()
    {
        var result = MediaFile.ReadTags(GetTestFilePath("basic.wma"));
        Assert.True(result.IsSuccess);

        var tags = result.Value;
        Assert.Equal(MediaFormat.Asf, tags.Format);
        Assert.Equal("Test Title", tags.Title);
        Assert.Equal("Test Artist", tags.Artist);
        Assert.Equal("Test Album", tags.Album);
        Assert.Equal(2024, tags.Year);
        Assert.Equal(3, tags.TrackNumber);
        Assert.Equal("Rock", tags.Genre);
        Assert.NotNull(tags.Duration);
        Assert.Equal(1.0, tags.Duration.Value.TotalSeconds, 0.1);
        Assert.Null(tags.VideoWidth);
    }

    [Fact]
    public void ReadTags_AllFieldsWma()
    {
        var tags = Read(ReadTestFile("all_fields.wma"));

        Assert.Equal("All Fields Title", tags.Title);
        Assert.Equal("All Fields Artist", tags.Artist);
        Assert.Equal("All Fields Album", tags.Album);
        Assert.Equal("All Fields Album Artist", tags.AlbumArtist);
        Assert.Equal("Electronic", tags.Genre);
        Assert.Equal(2023, tags.Year);
        Assert.Equal(5, tags.TrackNumber);
        Assert.Equal(1, tags.DiscNumber);
        Assert.Equal(2, tags.DiscTotal);
        Assert.Equal("Test Composer", tags.Composer);
        Assert.Equal("Test Conductor", tags.Conductor);
        Assert.Equal("2023 Test", tags.Copyright);
        Assert.Equal("Test Comment", tags.Comment);
        Assert.Equal("USRC17607839", tags.Isrc);
        Assert.Equal(128, tags.Bpm);
        Assert.Equal("Line 1", tags.Lyrics);
        Assert.Equal(-6.5, tags.ReplayGain?.TrackGain);
        Assert.Equal("f1c4a1d2-9d4b-4e0a-8f3e-1c2b3a4d5e6f", tags.MusicBrainzTrackId);
        Assert.Equal("Custom Value", tags.CustomFields["CUSTOM_FIELD"]);
    }

    [Fact]
    public void ReadTags_UnicodeWma()
    {
        var tags = Read(ReadTestFile("unicode.wma"));

        Assert.Equal("日本語テスト", tags.Title);
        Assert.Equal("Тест Артист", tags.Artist);
        Assert.Equal("Tëst Àlbüm", tags.Album);
    }

    [Fact]
    public void ReadTags_Wmv_ReadsTheVideoSize()
    {
        var tags = Read(ReadTestFile("basic.wmv"));

        Assert.Equal("Video Title", tags.Title);
        Assert.Equal("Video Artist", tags.Artist);
        Assert.Equal(64, tags.VideoWidth);
        Assert.Equal(48, tags.VideoHeight);
    }

    [Theory]
    [InlineData("basic.wma")]
    [InlineData("empty.wma")]
    [InlineData("basic.wmv")]
    public void WriteTags_RoundTrip(string fileName)
    {
        var tags = new MediaTagInfo
        {
            Title = "New Title",
            Artist = "New Artist",
            Album = "New Album",
            AlbumArtist = "New Album Artist",
            Genre = "Jazz",
            Year = 1999,
            TrackNumber = 4,
            TrackTotal = 10,
            DiscTotal = 3,
            Comment = "New Comment",
            Lyrics = "Line 1\nLine 2",
            Isrc = "USRC17607839",
            Composer = "New Composer",
            Conductor = "New Conductor",
            Copyright = "1999 New",
            Bpm = 98,
            IsCompilation = true,
            ReplayGain = new ReplayGainInfo { TrackGain = -3.21, TrackPeak = 0.5 },
            MusicBrainzArtistId = "a1b2c3d4-e5f6-4a7b-8c9d-0e1f2a3b4c5d",
        };
        tags.CustomFields["MOOD"] = "Calm";
        tags.Pictures.Add(new MediaPicture { PictureType = MediaPictureType.FrontCover, MimeType = "image/png", Description = "Front", Data = ReadTestFile("cover.png") });

        var original = ReadTestFile(fileName);
        var written = Write(original, tags);
        var readBack = Read(written);

        Assert.Equal("New Title", readBack.Title);
        Assert.Equal("New Artist", readBack.Artist);
        Assert.Equal("New Album", readBack.Album);
        Assert.Equal("New Album Artist", readBack.AlbumArtist);
        Assert.Equal("Jazz", readBack.Genre);
        Assert.Equal(1999, readBack.Year);
        Assert.Equal(4, readBack.TrackNumber);
        Assert.Equal(10, readBack.TrackTotal);
        Assert.Null(readBack.DiscNumber);
        Assert.Equal(3, readBack.DiscTotal);
        Assert.Equal("New Comment", readBack.Comment);
        Assert.Equal("Line 1\nLine 2", readBack.Lyrics);
        Assert.Equal("USRC17607839", readBack.Isrc);
        Assert.Equal("New Composer", readBack.Composer);
        Assert.Equal("New Conductor", readBack.Conductor);
        Assert.Equal("1999 New", readBack.Copyright);
        Assert.Equal(98, readBack.Bpm);
        Assert.True(readBack.IsCompilation);
        Assert.Equal(-3.21, readBack.ReplayGain?.TrackGain);
        Assert.Equal(0.5, readBack.ReplayGain?.TrackPeak);
        Assert.Equal("a1b2c3d4-e5f6-4a7b-8c9d-0e1f2a3b4c5d", readBack.MusicBrainzArtistId);
        Assert.Equal("Calm", readBack.CustomFields["MOOD"]);

        var picture = Assert.Single(readBack.Pictures);
        Assert.Equal(MediaPictureType.FrontCover, picture.PictureType);
        Assert.Equal("image/png", picture.MimeType);
        Assert.Equal("Front", picture.Description);
        Assert.Equal(ReadTestFile("cover.png"), picture.Data);

        var originalTags = Read(original);
        Assert.Equal(originalTags.Duration, readBack.Duration);
        Assert.Equal(originalTags.VideoWidth, readBack.VideoWidth);

        // The file properties object stores the size of the file, at offset 40 of the object
        var filePropertiesOffset = written.AsSpan().IndexOf(new Guid("8CABDCA1-A947-11CF-8EE4-00C00C205365").ToByteArray());
        Assert.Equal((ulong)written.Length, BinaryPrimitives.ReadUInt64LittleEndian(written.AsSpan(filePropertiesOffset + 40)));

        // The data and index objects are copied unchanged
        var headerSize = (int)BinaryPrimitives.ReadUInt64LittleEndian(original.AsSpan(16));
        var writtenHeaderSize = (int)BinaryPrimitives.ReadUInt64LittleEndian(written.AsSpan(16));
        Assert.Equal(original.AsSpan(headerSize).ToArray(), written.AsSpan(writtenHeaderSize).ToArray());
    }

    [Fact]
    public void WriteTags_LargeValues()
    {
        // Longer than the 16-bit lengths of the content description and extended content description objects
        var tags = new MediaTagInfo { Title = new string('t', 40_000), Lyrics = new string('l', 40_000) };
        tags.Pictures.Add(new MediaPicture { PictureType = MediaPictureType.BackCover, MimeType = "image/jpeg", Data = new byte[100_000] });

        var readBack = Read(Write(ReadTestFile("basic.wma"), tags));

        Assert.Equal(tags.Title, readBack.Title);
        Assert.Equal(tags.Lyrics, readBack.Lyrics);
        Assert.HasCount(100_000, Assert.Single(readBack.Pictures).Data);
    }

    [Fact]
    public void WriteTags_NativeFields_RoundTrip()
    {
        var tags = new MediaTagInfo
        {
            Title = "Title",
            NativeFields =
            [
                new MediaNativeField { TagType = MediaTagType.Asf, Id = "WM/EncodingTime", Data = BitConverter.GetBytes(132_000_000_000_000_000L), Flags = 4 },
                new MediaNativeField { TagType = MediaTagType.Asf, Id = "WM/MediaIsLive", Data = [1, 0, 0, 0], Flags = 2 },
                new MediaNativeField { TagType = MediaTagType.Asf, Id = "WM/WMCollectionID", Data = Guid.Parse("01234567-89ab-cdef-0123-456789abcdef").ToByteArray(), Flags = 6 },
                new MediaNativeField { TagType = MediaTagType.Asf, Id = "Binary", Data = [1, 2, 3], Flags = 1 },
            ],
        };

        var written = Write(ReadTestFile("basic.wma"), tags);
        var readBack = Read(written);

        Assert.Equal("Title", readBack.Title);
        Assert.Equal(tags.NativeFields.Select(field => (field.Id, field.Flags, Convert.ToHexString(field.Data))), readBack.NativeFields!.Select(field => (field.Id, field.Flags, Convert.ToHexString(field.Data))));

        // Writing a new MediaTagInfo keeps them
        var rewritten = Read(Write(written, new MediaTagInfo { Artist = "Artist" }));
        Assert.Null(rewritten.Title);
        Assert.HasCount(4, rewritten.NativeFields!);

        // Removing the tags removes them
        using var output = new MemoryStream();
        Assert.True(MediaFile.RemoveTags(new MemoryStream(written, writable: false), output, MediaFormat.Asf).IsSuccess);
        Assert.Empty(Read(output.ToArray()).NativeFields!);
    }

    [Theory]
    [InlineData("Text", 0, 3)]
    [InlineData("WM/Picture", 1, 3)]
    [InlineData("WM/TrackNumber", 3, 4)]
    [InlineData("Number", 3, 3)]
    [InlineData("Bool", 2, 2)]
    [InlineData("Unknown", 7, 3)]
    public void WriteTags_InvalidNativeField_Fails(string name, int dataType, int length)
    {
        var tags = new MediaTagInfo { NativeFields = [new MediaNativeField { TagType = MediaTagType.Asf, Id = name, Data = new byte[length], Flags = dataType }] };

        var result = MediaFile.WriteTags(new MemoryStream(ReadTestFile("basic.wma"), writable: false), new MemoryStream(), tags, MediaFormat.Asf);

        Assert.False(result.IsSuccess);
        Assert.Equal(MediaTagError.InvalidTagData, result.Error);
    }

    [Fact]
    public void RemoveTags_RemovesEveryAttribute()
    {
        var original = ReadTestFile("all_fields.wma");
        using var output = new MemoryStream();
        Assert.True(MediaFile.RemoveTags(new MemoryStream(original, writable: false), output, MediaFormat.Asf).IsSuccess);

        var tags = Read(output.ToArray());
        Assert.Null(tags.Title);
        Assert.Null(tags.Album);
        Assert.Empty(tags.CustomFields);
        Assert.Empty(tags.NativeFields!);
        Assert.Equal(Read(original).Duration, tags.Duration);
    }

    [Fact]
    public void WriteTags_KeepsTheAttributesOfAStream()
    {
        // A metadata library object with a stream-level attribute and a file-level one
        var streamRecord = CreateMetadataRecord(language: 0, stream: 1, "WM/StreamName", "Audio");
        var fileRecord = CreateMetadataRecord(language: 0, stream: 0, "WM/AlbumTitle", "Library Album");
        var file = AddToHeaderExtension(ReadTestFile("basic.wma"), CreateObject(new Guid("44231C94-9498-49D1-A141-1D134E457054"), [2, 0, .. streamRecord, .. fileRecord]));
        Assert.Equal("Test Album", Read(file).Album);

        var written = Write(file, new MediaTagInfo { Title = "Title" });
        Assert.True(written.AsSpan().IndexOf(streamRecord) >= 0);
        Assert.True(written.AsSpan().IndexOf(fileRecord) < 0);
        Assert.Null(Read(written).Album);

        using var output = new MemoryStream();
        Assert.True(MediaFile.RemoveTags(new MemoryStream(written, writable: false), output, MediaFormat.Asf).IsSuccess);
        Assert.True(output.ToArray().AsSpan().IndexOf(streamRecord) >= 0);
    }

    [Fact]
    public void ReadTags_MalformedAttributes_CanBeWrittenBack()
    {
        // A 32-bit integer stored in 2 bytes, and an unknown data type
        var file = AddToHeaderExtension(ReadTestFile("basic.wma"), CreateObject(new Guid("44231C94-9498-49D1-A141-1D134E457054"),
            [2, 0, .. CreateMetadataRecord(0, 0, "Short", [1, 2], dataType: 3), .. CreateMetadataRecord(0, 0, "Unknown", [1, 2, 3], dataType: 99)]));

        var tags = Read(file);
        Assert.Empty(tags.NativeFields!);
        Assert.Equal("Test Title", Read(Write(file, tags)).Title);
    }

    private static byte[] CreateMetadataRecord(ushort language, ushort stream, string name, string value)
        => CreateMetadataRecord(language, stream, name, Encoding.Unicode.GetBytes(value + "\0"), dataType: 0);

    private static byte[] CreateMetadataRecord(ushort language, ushort stream, string name, byte[] valueBytes, ushort dataType)
    {
        var nameBytes = Encoding.Unicode.GetBytes(name + "\0");
        var record = new byte[12 + nameBytes.Length + valueBytes.Length];
        BinaryPrimitives.WriteUInt16LittleEndian(record, language);
        BinaryPrimitives.WriteUInt16LittleEndian(record.AsSpan(2), stream);
        BinaryPrimitives.WriteUInt16LittleEndian(record.AsSpan(4), (ushort)nameBytes.Length);
        BinaryPrimitives.WriteUInt16LittleEndian(record.AsSpan(6), dataType);
        BinaryPrimitives.WriteUInt32LittleEndian(record.AsSpan(8), (uint)valueBytes.Length);
        nameBytes.CopyTo(record, 12);
        valueBytes.CopyTo(record, 12 + nameBytes.Length);
        return record;
    }

    private static byte[] CreateObject(Guid id, byte[] data)
    {
        var result = new byte[24 + data.Length];
        id.TryWriteBytes(result);
        BinaryPrimitives.WriteUInt64LittleEndian(result.AsSpan(16), (ulong)result.Length);
        data.CopyTo(result, 24);
        return result;
    }

    /// <summary>Appends an object to the header extension object, and updates the sizes of the header extension and the header.</summary>
    private static byte[] AddToHeaderExtension(byte[] file, byte[] extensionObject)
    {
        var headerExtension = file.AsSpan().IndexOf(new Guid("5FBF03B5-A92E-11CF-8EE3-00C00C205365").ToByteArray());
        var headerExtensionSize = (int)BinaryPrimitives.ReadUInt64LittleEndian(file.AsSpan(headerExtension + 16));
        var insertAt = headerExtension + headerExtensionSize;
        var result = (byte[])[.. file.AsSpan(0, insertAt), .. extensionObject, .. file.AsSpan(insertAt)];
        BinaryPrimitives.WriteUInt64LittleEndian(result.AsSpan(16), BinaryPrimitives.ReadUInt64LittleEndian(result.AsSpan(16)) + (ulong)extensionObject.Length);
        BinaryPrimitives.WriteUInt64LittleEndian(result.AsSpan(headerExtension + 16), (ulong)(headerExtensionSize + extensionObject.Length));
        var dataSize = headerExtension + 24 + 18;
        BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(dataSize), BinaryPrimitives.ReadUInt32LittleEndian(result.AsSpan(dataSize)) + (uint)extensionObject.Length);
        return result;
    }

    [Fact]
    public void ReadTags_NotAnAsfFile_Fails()
    {
        var result = MediaFile.ReadTags(new MemoryStream(ReadTestFile("basic.mp3")), MediaFormat.Asf);

        Assert.False(result.IsSuccess);
        Assert.Equal(MediaTagError.CorruptFile, result.Error);
    }

    [Fact]
    public void WriteTags_FullDate_IsKeptUnlessTheYearChanges()
    {
        var file = ReadTestFile("basic.wma");
        var tags = Read(file);
        tags.Year = null;
        tags.CustomFields["WM/Year"] = "2024-07-26";
        file = Write(file, tags);

        tags = Read(file);
        Assert.Equal(2024, tags.Year);

        tags.Title = "New title";
        Assert.True(Write(file, tags).AsSpan().IndexOf(Encoding.Unicode.GetBytes("2024-07-26")) >= 0);

        tags.Year = 2025;
        var changed = Write(file, tags);
        Assert.True(changed.AsSpan().IndexOf(Encoding.Unicode.GetBytes("2024-07-26")) < 0);
        Assert.Equal(2025, Read(changed).Year);
    }

    [Fact]
    public void WriteTags_CustomFieldsStoredWithTheSameName_KeepsTheFirstOne()
    {
        // Not the data of a theory: an attribute cannot hold an unpaired surrogate
        (string FirstName, string SecondName, string StoredName)[] names = [("a\uD800", "a\uDBFF", "a\uFFFD"), ("a\uFFFD", "A\uD800", "a\uFFFD"), ("a", "a\0", "a")];

        // A value this long is not stored in the same object as a short one
        var longValue = new string('x', 40_000);
        (string First, string Second)[] values = [(longValue, "short"), ("short", longValue)];
        foreach (var (firstName, secondName, storedName) in names)
        {
            foreach (var (first, second) in values)
            {
                var tags = new MediaTagInfo();
                tags.CustomFields[firstName] = first;
                tags.CustomFields[secondName] = second;

                var field = Assert.Single(Read(Write(ReadTestFile("basic.wma"), tags)).CustomFields);
                Assert.Equal(storedName, field.Key);
                Assert.Equal(first, field.Value);
            }
        }
    }

    [Fact]
    public void WriteTags_CustomFieldWithoutStoredValue_DoesNotHideTheNextOne()
    {
        var tags = new MediaTagInfo();
        tags.CustomFields["a\uD800"] = "\0";
        tags.CustomFields["a\uDBFF"] = "value";
        tags.CustomFields["\0"] = "without a name";

        var field = Assert.Single(Read(Write(ReadTestFile("basic.wma"), tags)).CustomFields);
        Assert.Equal("a\uFFFD", field.Key);
        Assert.Equal("value", field.Value);
    }

    [Fact]
    public void WriteTags_ReplayGainThatDoesNotParse_IsKept()
    {
        var file = AddToHeaderExtension(ReadTestFile("basic.wma"), CreateObject(new Guid("44231C94-9498-49D1-A141-1D134E457054"), [1, 0, .. CreateMetadataRecord(0, 0, "REPLAYGAIN_ALBUM_PEAK", "unknown")]));
        var tags = Read(file);
        Assert.Equal("unknown", tags.CustomFields["REPLAYGAIN_ALBUM_PEAK"]);
        Assert.Equal("unknown", Read(Write(file, tags)).CustomFields["REPLAYGAIN_ALBUM_PEAK"]);
    }

    private static readonly Guid MetadataLibrary = new("44231C94-9498-49D1-A141-1D134E457054");

    private static string[] ReadAttributeValues(byte[] file, string name)
    {
        // The records of the metadata library object hold the size of the name, the type, the size of the value, the name and the value
        var values = new List<string>();
        var nameBytes = Encoding.Unicode.GetBytes(name + "\0");
        for (var index = file.AsSpan().IndexOf(nameBytes); index >= 0;)
        {
            if (BinaryPrimitives.ReadUInt16LittleEndian(file.AsSpan(index - 8)) == nameBytes.Length && BinaryPrimitives.ReadUInt16LittleEndian(file.AsSpan(index - 6)) == 0)
                values.Add(Encoding.Unicode.GetString(file.AsSpan(index + nameBytes.Length, BinaryPrimitives.ReadInt32LittleEndian(file.AsSpan(index - 4)))).TrimEnd('\0'));

            var next = file.AsSpan(index + 2).IndexOf(nameBytes);
            index = next < 0 ? -1 : index + 2 + next;
        }

        return [.. values];
    }

    private static byte[] AddAttributes(byte[] file, params (string Name, string Value)[] attributes)
        => AddToHeaderExtension(file, CreateObject(MetadataLibrary, [(byte)attributes.Length, (byte)(attributes.Length >> 8), .. attributes.SelectMany(attribute => CreateMetadataRecord(0, 0, attribute.Name, attribute.Value))]));

    [Fact]
    public void WriteTags_RepeatedAttributes_AreKeptUnlessTheFieldChanges()
    {
        // The first artist is in the content description object, as mutagen writes it
        var file = AddAttributes(
            Write(ReadTestFile("basic.wma"), new MediaTagInfo { Artist = "First" }),
            ("Author", "Second"), ("Author", "Third"),
            ("WM/Genre", "Rock"), ("WM/Genre", "Jazz"),
            ("WM/Composer", "C1"), ("WM/Composer", "C2"),
            ("Custom", "x"), ("custom", "y"),
            ("WM/TrackNumber", "3"), ("WM/TrackNumber", "A3"));
        var tags = Read(file);
        CheckTags(tags);

        tags.Title = "New title";
        for (var i = 0; i < 2; i++)
        {
            file = Write(file, tags);
            tags = Read(file);
            CheckTags(tags);
            Assert.Equal("New title", tags.Title);
            Assert.Equal(["Second", "Third"], ReadAttributeValues(file, "Author"));
            Assert.Equal(["Jazz"], ReadAttributeValues(file, "WM/Genre"));
            Assert.Equal(["C2"], ReadAttributeValues(file, "WM/Composer"));
            Assert.Equal(["y"], ReadAttributeValues(file, "custom"));
            Assert.Equal(["A3"], ReadAttributeValues(file, "WM/TrackNumber"));
        }

        tags.Artist = "Artist";
        tags.Genre = null;
        tags.CustomFields["Custom"] = "z";
        tags.TrackNumber = 4;
        file = Write(file, tags);
        Assert.Empty(ReadAttributeValues(file, "Author"));
        Assert.Empty(ReadAttributeValues(file, "WM/Genre"));
        Assert.Equal(["C2"], ReadAttributeValues(file, "WM/Composer"));
        Assert.Empty(ReadAttributeValues(file, "custom"));
        Assert.Empty(ReadAttributeValues(file, "WM/TrackNumber"));
        tags = Read(file);
        Assert.Equal("Artist", tags.Artist);
        Assert.Null(tags.Genre);
        Assert.Equal("z", tags.CustomFields["Custom"]);
        Assert.Equal(4, tags.TrackNumber);

        static void CheckTags(MediaTagInfo tags)
        {
            Assert.Equal("First", tags.Artist);
            Assert.Equal("Rock", tags.Genre);
            Assert.Equal("C1", tags.Composer);
            Assert.Equal("x", tags.CustomFields["Custom"]);
            Assert.Equal(3, tags.TrackNumber);
        }
    }

    [Fact]
    public void WriteTags_ManyRepeatedAttributes_AreKeptUnlessTheirFieldChanges()
    {
        const int Count = 20_000;
        var attributes = new (string Name, string Value)[Count * 2];
        for (var i = 0; i < Count; i++)
        {
            var name = "k" + i.ToString(CultureInfo.InvariantCulture);
            attributes[i] = (name, "first");
            attributes[Count + i] = (name.ToUpperInvariant(), "second");
        }

        var source = AddAttributes(ReadTestFile("basic.wma"), attributes);
        var tags = Read(source);
        tags.CustomFields["k5"] = "changed";
        var file = Write(source, tags);
        Assert.Equal(["second"], ReadAttributeValues(file, "K0"));
        Assert.Equal(["second"], ReadAttributeValues(file, "K19999"));
        Assert.Empty(ReadAttributeValues(file, "K5"));
        tags = Read(file);
        Assert.Equal(Count, tags.CustomFields.Count(field => field.Key.StartsWith("k", StringComparison.Ordinal)));
        Assert.Equal("first", tags.CustomFields["k0"]);
        Assert.Equal("changed", tags.CustomFields["k5"]);
    }

    [Fact]
    public void WriteTags_RepeatedAttributesOfAnotherNameOfTheProperty_AreKeptUnlessTheFieldChanges()
    {
        // The year and the MusicBrainz identifiers are read from several names. The dates that do not parse are a custom field.
        var file = AddAttributes(
            Write(ReadTestFile("basic.wma"), new MediaTagInfo { Year = 2024 }),
            ("Date", "2023"), ("Date", "unknown"), ("WM/Year", "2025"), ("date", "2022"),
            ("MUSICBRAINZ_ARTISTID", "A1"), ("MUSICBRAINZ_ARTISTID", "A2"), ("MusicBrainz/Artist Id", "A3"));
        var tags = Read(file);
        CheckTags(tags);

        tags.Title = "New title";
        for (var i = 0; i < 2; i++)
        {
            file = Write(file, tags);
            tags = Read(file);
            CheckTags(tags);
            Assert.Equal(["2023"], ReadAttributeValues(file, "Date"));
            Assert.Equal(["2022"], ReadAttributeValues(file, "date"));
            Assert.Equal(["2025"], ReadAttributeValues(file, "WM/Year"));
            Assert.Equal(["A2"], ReadAttributeValues(file, "MUSICBRAINZ_ARTISTID"));
            Assert.Equal(["A3"], ReadAttributeValues(file, "MusicBrainz/Artist Id"));
        }

        tags.Year = null;
        tags.MusicBrainzArtistId = "A4";
        file = Write(file, tags);
        Assert.Empty(ReadAttributeValues(file, "Date"));
        Assert.Empty(ReadAttributeValues(file, "date"));
        Assert.Empty(ReadAttributeValues(file, "WM/Year"));
        Assert.Empty(ReadAttributeValues(file, "MUSICBRAINZ_ARTISTID"));
        Assert.Empty(ReadAttributeValues(file, "MusicBrainz/Artist Id"));
        tags = Read(file);
        Assert.Null(tags.Year);
        Assert.Equal("unknown", tags.CustomFields["Date"]);
        Assert.Equal("A4", tags.MusicBrainzArtistId);

        static void CheckTags(MediaTagInfo tags)
        {
            Assert.Equal(2024, tags.Year);
            Assert.Equal("unknown", tags.CustomFields["Date"]);
            Assert.Equal("A1", tags.MusicBrainzArtistId);
        }
    }

    [Theory]
    [InlineData(null, 1, "WM/TrackNumber=A1", "WM/TrackNumber=/1", "WM/TrackNumber=/2")]
    [InlineData(null, 1, "WM/TrackNumber=/1", "WM/TrackNumber=/2")]
    [InlineData(null, 1, "TotalTracks=1", "WM/TrackNumber=/2")]
    [InlineData(null, 1, "WM/TrackNumber=/1", "TotalTracks=2")]
    [InlineData(3, 1, "TotalTracks=1", "WM/TrackNumber=3/2")]
    [InlineData(3, 1, "WM/TrackNumber=3/1", "TotalTracks=2")]
    [InlineData(3, 1, "WM/TrackNumber=3", "WM/TrackNumber=/1", "WM/TrackNumber=/2")]
    [InlineData(3, 1, "WM/TrackNumber=/1", "WM/TrackNumber=3", "WM/TrackNumber=/2")]
    public void WriteTags_SeveralTrackTotals_AreKeptUnlessTheTotalChanges(int? trackNumber, int trackTotal, params string[] attributes)
    {
        // The last attribute is the one whose total is not read
        var file = AddAttributes(Write(ReadTestFile("basic.wma"), new MediaTagInfo()), [.. attributes.Select(attribute => (attribute.Split('=')[0], attribute.Split('=')[1]))]);
        var (otherName, otherValue) = (attributes[^1].Split('=')[0], attributes[^1].Split('=')[1]);
        var tags = Read(file);
        CheckTags(tags);

        tags.Title = "New title";
        for (var i = 0; i < 3; i++)
        {
            file = Write(file, tags);
            tags = Read(file);
            CheckTags(tags);
            Assert.Equal([otherValue], ReadAttributeValues(file, otherName));
        }

        tags.TrackNumber = 5;
        tags.TrackTotal = 6;
        file = Write(file, tags);
        Assert.Empty(ReadAttributeValues(file, otherName));
        tags = Read(file);
        Assert.Equal(5, tags.TrackNumber);
        Assert.Equal(6, tags.TrackTotal);

        void CheckTags(MediaTagInfo tags)
        {
            Assert.Equal(trackNumber, tags.TrackNumber);
            Assert.Equal(trackTotal, tags.TrackTotal);
            Assert.Equal(attributes[0] is "WM/TrackNumber=A1" ? "A1" : null, tags.CustomFields.TryGetValue("WM/TrackNumber", out var customField) ? customField : null);
        }
    }

    [Theory]
    [InlineData("WM/TrackNumber=3/12", "TotalTracks=12")]
    [InlineData("TotalTracks=12", "WM/TrackNumber=3/12")]
    public void WriteTags_SameTrackTotalInBothAttributes_IsWrittenOnce(string first, string second)
    {
        var file = AddAttributes(Write(ReadTestFile("basic.wma"), new MediaTagInfo()), (first.Split('=')[0], first.Split('=')[1]), (second.Split('=')[0], second.Split('=')[1]));

        file = Write(file, Read(file));

        var tags = Read(file);
        Assert.Equal(3, tags.TrackNumber);
        Assert.Equal(12, tags.TrackTotal);
        Assert.Empty(ReadAttributeValues(file, "WM/TrackNumber"));
        Assert.Empty(ReadAttributeValues(file, "TotalTracks"));
    }

    [Theory]
    [InlineData("REPLAYGAIN_TRACK_GAIN", "-3.00 dB", "-5.00 dB", -3)]
    [InlineData("REPLAYGAIN_TRACK_PEAK", "0.500000", "0.900000", 0.5)]
    [InlineData("REPLAYGAIN_ALBUM_GAIN", "-3.00 dB", "-5.00 dB", -3)]
    [InlineData("replaygain_album_peak", "0.500000", "0.900000", 0.5)]
    public void WriteTags_RepeatedReplayGain_AreKeptUnlessTheGainChanges(string name, string first, string second, double value)
    {
        var file = AddAttributes(Write(ReadTestFile("basic.wma"), new MediaTagInfo()), (name, first), (name, second));
        var tags = Read(file);
        var expected = tags.ReplayGain;
        Assert.Equal(value, GetValue(tags));

        for (var i = 0; i < 2; i++)
        {
            file = Write(file, tags);
            tags = Read(file);
            Assert.Equal(expected, tags.ReplayGain);
            Assert.Equal([second], ReadAttributeValues(file, name));
        }

        tags.ReplayGain = new ReplayGainInfo { TrackGain = -1, TrackPeak = 1, AlbumGain = -1, AlbumPeak = 1 };
        file = Write(file, tags);
        Assert.Empty(ReadAttributeValues(file, name));
        Assert.Equal(tags.ReplayGain, Read(file).ReplayGain);

        static double? GetValue(MediaTagInfo tags) => tags.ReplayGain?.TrackGain ?? tags.ReplayGain?.TrackPeak ?? tags.ReplayGain?.AlbumGain ?? tags.ReplayGain?.AlbumPeak;
    }

    [Theory]
    [InlineData("WM/Year", 3, 10_000)]
    [InlineData("WM/Year", 4, long.MaxValue)]
    [InlineData("WM/Year", 5, 20_000)]
    [InlineData("WM/TrackNumber", 3, 3_000_000_000)]
    [InlineData("WM/Track", 3, int.MaxValue)]
    [InlineData("TotalTracks", 4, 3_000_000_000)]
    [InlineData("WM/BeatsPerMinute", 3, 3_000_000_000)]
    public void WriteTags_NumberOutOfTheRangeOfItsProperty_IsANativeField(string name, int dataType, long number)
    {
        var data = BitConverter.GetBytes(number)[..(dataType switch { 3 => 4, 4 => 8, _ => 2 })];
        var record = CreateMetadataRecord(0, 0, name, data, (ushort)dataType);
        var file = AddToHeaderExtension(Write(ReadTestFile("basic.wma"), new MediaTagInfo()), CreateObject(MetadataLibrary, [1, 0, .. record]));
        var tags = Read(file);
        CheckTags(tags);

        tags.Title = "New title";
        file = Write(file, tags);
        Assert.True(file.AsSpan().IndexOf(record) >= 0);
        tags = Read(file);
        CheckTags(tags);

        // The property is written next to it
        tags.Year = 2024;
        tags.TrackNumber = 1;
        tags.TrackTotal = 2;
        tags.Bpm = 3;
        tags = Read(Write(file, tags));
        Assert.Equal(2024, tags.Year);
        Assert.Equal(1, tags.TrackNumber);
        Assert.Equal(2, tags.TrackTotal);
        Assert.Equal(3, tags.Bpm);
        Assert.Single(tags.NativeFields!);

        void CheckTags(MediaTagInfo tags)
        {
            Assert.Null(tags.Year);
            Assert.Null(tags.TrackNumber);
            Assert.Null(tags.TrackTotal);
            Assert.Null(tags.Bpm);
            var field = Assert.Single(tags.NativeFields!);
            Assert.Equal(name, field.Id);
            Assert.Equal(dataType, field.Flags);
            Assert.Equal(data, field.Data);
        }
    }

    [Theory]
    [InlineData("A1")]
    [InlineData("2147483647")]
    public void WriteTags_UnparsableZeroBasedTrack_IsACustomField(string value)
    {
        var file = AddAttributes(Write(ReadTestFile("basic.wma"), new MediaTagInfo()), ("WM/Track", value));
        for (var i = 0; i < 2; i++)
        {
            var tags = Read(file);
            Assert.Null(tags.TrackNumber);
            Assert.Equal(value, tags.CustomFields["WM/Track"]);
            file = Write(file, tags);
        }
    }

    [Fact]
    public void ReadTags_TheFirstValueIsTheOneOfTheContentDescriptionObjects()
    {
        // The header extension object, which holds the metadata library, comes first
        var source = Write(ReadTestFile("basic.wma"), new MediaTagInfo { Artist = "First", Album = "First album" });
        var extension = source.AsSpan().IndexOf(new Guid("5FBF03B5-A92E-11CF-8EE3-00C00C205365").ToByteArray());
        var extensionSize = (int)BinaryPrimitives.ReadUInt64LittleEndian(source.AsSpan(extension + 16));
        source = [.. source.AsSpan(0, 30), .. source.AsSpan(extension, extensionSize), .. source.AsSpan(30, extension - 30), .. source.AsSpan(extension + extensionSize)];

        var tags = Read(AddAttributes(source, ("Author", "Second"), ("WM/AlbumTitle", "Second album")));

        Assert.Equal("First", tags.Artist);
        Assert.Equal("First album", tags.Album);
    }
}
