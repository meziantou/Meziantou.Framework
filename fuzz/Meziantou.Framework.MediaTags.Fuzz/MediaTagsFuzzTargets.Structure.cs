using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using Meziantou.Framework.Fuzzing;

namespace Meziantou.Framework.MediaTags.Fuzz;

/// <summary>
/// Reads and rewrites files built from the structures that only some taggers and encoders write: the ASF attributes that have several
/// values, the MP4 metadata based on keys, and the MP4 atoms that store absolute file offsets.
/// </summary>
public static partial class MediaTagsFuzzTargets
{
    private static readonly string[] AsfTextNames = ["Author", "WM/Genre", "WM/Composer", "WM/AlbumTitle", "MOOD", "mood", "Rating", "Title", "WM/TrackNumber", "WM/PartOfSet", "WM/Year", "Date", "TotalTracks", "REPLAYGAIN_TRACK_GAIN", "WM/Track"];

    /// <summary>The attributes whose values are stored as text, so changing another field keeps all of them.</summary>
    private static readonly string[] AsfKeptNames = ["Author", "WM/Genre", "WM/Composer", "WM/AlbumTitle", "MOOD", "Rating"];

    private static readonly string[] AsfAttributesTokens = ["2024", "2024-07-26", "3/12", "/12", "A1", "\0", "Rock", "Jazz", "-3.21 dB"];

    private static readonly string[] Mp4KeysTokens = ["title", "artist", "album", "album_artist", "genre", "date", "track", "disc", "compilation", "season_number", "episode_sort", "com.apple.quicktime.title", "com.apple.quicktime.creationdate", "x-key", "3/12", "2024-07-26"];

    /// <summary>
    /// A list of attributes: a byte whose low 2 bits select the object that stores it (content description, extended content
    /// description, metadata library), and whose other bits select its name, then its value (<see cref="ReadValueText"/>). When
    /// the highest bit and the 2 lowest ones are set, the value is a 32-bit integer in the metadata library.
    /// </summary>
    [FuzzTarget("mediatags-asf-attributes")]
    [FuzzSeedSource(nameof(GetAsfAttributesSeeds))]
    [FuzzDictionary(nameof(AsfAttributesTokens))]
    internal static void AsfAttributes(ReadOnlySpan<byte> data)
    {
        var budget = MaxLongValueBudget;
        string? author = null;
        var extended = new List<(string Name, string Value)>();
        var library = new List<(string Name, string Value)>();
        var numbers = new List<(string Name, uint Value)>();
        while (!data.IsEmpty)
        {
            var selector = FuzzReader.ReadByte(ref data);
            var name = AsfTextNames[(selector >> 2) % AsfTextNames.Length];
            if ((selector & 0b1000_0011) is 0b1000_0011)
            {
                byte[] number = [FuzzReader.ReadByte(ref data), FuzzReader.ReadByte(ref data), FuzzReader.ReadByte(ref data), FuzzReader.ReadByte(ref data)];
                numbers.Add((name, BinaryPrimitives.ReadUInt32LittleEndian(number)));
                continue;
            }

            var value = ReadValueText(ref data, ref budget);
            if (Encoding.Unicode.GetByteCount(value) > ushort.MaxValue - 2)
            {
                library.Add((name, value));
            }
            else if ((selector & 3) is 0 && author is null)
            {
                author = value;
            }
            else
            {
                ((selector & 3) is 1 ? extended : library).Add((name, value));
            }
        }

        // The metadata library is in the header extension object, which comes first
        var file = BuildAsf(author, extended, library, numbers);
        var tags = Read(file);
        var values = ReadAsfValues(file, out _);
        foreach (var name in AsfKeptNames)
        {
            var value = name switch
            {
                "Author" => tags.Artist,
                "WM/Genre" => tags.Genre,
                "WM/Composer" => tags.Composer,
                "WM/AlbumTitle" => tags.Album,
                _ => tags.CustomFields.FirstOrDefault(field => string.Equals(field.Key, name, StringComparison.OrdinalIgnoreCase)).Value,
            };
            FuzzAssert.Equal(GetValues(values, name).FirstOrDefault(), value, $"{name} is not the first value");
        }

        tags.Title = "Changed";
        var written = Write(file, tags);
        var writtenValues = ReadAsfValues(written, out var writtenNumbers);
        foreach (var name in AsfKeptNames)
        {
            FuzzAssert.Equal(Format(GetValues(values, name)), Format(GetValues(writtenValues, name)), $"Changing the title changes the values of {name}");
        }

        // The year is read from both names and written to the first one, with the most detailed date, so only the number of values is the same
        FuzzAssert.Equal(CountDates(values, numbers), CountDates(writtenValues, writtenNumbers), "Changing the title removes a date");
        FuzzAssert.Equal(GetValues(values, "REPLAYGAIN_TRACK_GAIN").Count, GetValues(writtenValues, "REPLAYGAIN_TRACK_GAIN").Count, "Changing the title removes a gain");

        var readBack = Read(written);
        FuzzAssert.Equal(Describe(tags), Describe(readBack), "Changing the title changes the other tags");

        // The track number and the track total are read from the same text and written to two attributes, as integers
        var (tracks, totals) = GetTracks(values);
        var (writtenTracks, writtenTotals) = GetTracks(writtenValues);
        FuzzAssert.True(tracks.All(track => track == readBack.TrackNumber || writtenTracks.Contains(track)), "Changing the title removes a track number");
        FuzzAssert.True(totals.All(total => total == readBack.TrackTotal || writtenTotals.Contains(total)), "Changing the title removes a track total");

        // The year is written as text, and the 0-based track as the track number, which wins when the file has both
        var writtenNumbersSet = writtenNumbers.ToHashSet();
        foreach (var number in numbers)
        {
            var isKept = writtenNumbersSet.Contains(number)
                || (number.Name is "WM/Year" && number.Value == readBack.Year)
                || (number.Name is "WM/Track" && number.Value < int.MaxValue);
            FuzzAssert.True(isKept, $"Changing the title removes the number {number.Value} of {number.Name}");
        }

        // The order of the attributes of different names can change: a value too long for the extended content description is in the
        // metadata library, which is read after it
        var rewritten = Write(written, readBack);
        FuzzAssert.Equal(written.Length, rewritten.Length, "Writing the tags read from the written file changes its size");
        FuzzAssert.Equal(FormatByName(writtenValues), FormatByName(ReadAsfValues(rewritten, out var rewrittenNumbers)), "Writing the tags read from the written file changes its values");

        FuzzAssert.Equal(string.Join('\n', writtenNumbers.Order()), string.Join('\n', rewrittenNumbers.Order()), "Writing the tags read from the written file changes its numbers");

        // A changed field replaces all of its values
        readBack.Artist += "x";
        readBack.Genre = null;
        writtenValues = ReadAsfValues(Write(written, readBack), out _);
        FuzzAssert.Equal(Format([readBack.Artist]), Format(GetValues(writtenValues, "Author")), "The changed artist does not replace the others");
        FuzzAssert.Equal("", Format(GetValues(writtenValues, "WM/Genre")), "Removing the genre leaves some of its values");

        static MediaTagInfo Read(byte[] file)
        {
            var result = MediaFile.ReadTags(new MemoryStream(file, writable: false), MediaFormat.Asf);
            FuzzAssert.True(result.IsSuccess, $"The file does not read: {result.Error} {result.ErrorMessage}");
            return result.Value;
        }

        static byte[] Write(byte[] file, MediaTagInfo tags)
        {
            var output = new MemoryStream();
            var result = MediaFile.WriteTags(new MemoryStream(file, writable: false), output, tags, MediaFormat.Asf);
            FuzzAssert.True(result.IsSuccess, $"The write fails: {result.Error} {result.ErrorMessage}");
            return output.ToArray();
        }

        static List<string> GetValues(List<(string Name, string Value)> values, string name)
            => [.. values.Where(value => string.Equals(value.Name, name, StringComparison.OrdinalIgnoreCase)).Select(value => value.Value)];

        static int CountDates(List<(string Name, string Value)> values, List<(string Name, uint Value)> numbers)
            => GetValues(values, "WM/Year").Count + GetValues(values, "Date").Count + numbers.Count(number => number.Name is "WM/Year");

        static (HashSet<int> Numbers, HashSet<int> Totals) GetTracks(List<(string Name, string Value)> values)
        {
            var numbers = new HashSet<int>();
            var totals = new HashSet<int>();
            foreach (var value in GetValues(values, "WM/TrackNumber"))
            {
                var parts = value.Split('/', 2);
                AddNumber(numbers, parts[0].Trim());
                if (parts.Length > 1)
                    AddNumber(totals, parts[1].Trim());
            }

            foreach (var value in GetValues(values, "TotalTracks"))
            {
                AddNumber(totals, value);
            }

            return (numbers, totals);
        }

        static void AddNumber(HashSet<int> numbers, string text)
        {
            if (int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var number))
                numbers.Add(number);
        }

        static string Format(IEnumerable<string> values) => string.Join('\n', values.Select(FuzzAssert.Format));

        static string FormatByName(List<(string Name, string Value)> values)
            => string.Join('\n', values.OrderBy(value => value.Name, StringComparer.OrdinalIgnoreCase).Select(value => value.Name + ": " + FuzzAssert.Format(value.Value)));
    }

    private static byte[] AsfObject(string id, byte[] data) => [.. new Guid(id).ToByteArray(), .. BitConverter.GetBytes(24L + data.Length), .. data];

    private static byte[] BuildAsf(string? author, List<(string Name, string Value)> extended, List<(string Name, string Value)> library, List<(string Name, uint Value)> numbers)
    {
        var authorBytes = String(author ?? "");
        byte[] description = [0, 0, .. UInt16(authorBytes.Length), 0, 0, 0, 0, 0, 0, .. authorBytes];
        var extendedDescription = new List<byte>(UInt16(extended.Count));
        foreach (var (name, value) in extended)
        {
            extendedDescription.AddRange([.. UInt16(String(name).Length), .. String(name), 0, 0, .. UInt16(String(value).Length), .. String(value)]);
        }

        var metadataLibrary = new List<byte>(UInt16(library.Count + numbers.Count));
        foreach (var (name, value) in library)
        {
            metadataLibrary.AddRange([0, 0, 0, 0, .. UInt16(String(name).Length), 0, 0, .. BitConverter.GetBytes(String(value).Length), .. String(name), .. String(value)]);
        }

        foreach (var (name, value) in numbers)
        {
            metadataLibrary.AddRange([0, 0, 0, 0, .. UInt16(String(name).Length), 3, 0, 4, 0, 0, 0, .. String(name), .. BitConverter.GetBytes(value)]);
        }

        var libraryObject = AsfObject("44231C94-9498-49D1-A141-1D134E457054", [.. metadataLibrary]);
        byte[] children =
        [
            .. AsfObject("5FBF03B5-A92E-11CF-8EE3-00C00C205365", [.. new Guid("ABD3D211-A9BA-11CF-8EE6-00C00C205365").ToByteArray(), 6, 0, .. BitConverter.GetBytes(libraryObject.Length), .. libraryObject]),
            .. AsfObject("D2D0A440-E307-11D2-97F0-00A0C95EA850", [.. extendedDescription]),
            .. AsfObject("75B22633-668E-11CF-A6D9-00AA0062CE6C", description),
        ];
        return AsfObject("75B22630-668E-11CF-A6D9-00AA0062CE6C", [3, 0, 0, 0, 1, 2, .. children]);

        static byte[] String(string value) => Encoding.Unicode.GetBytes(value + "\0");

        static byte[] UInt16(int value) => BitConverter.GetBytes(checked((ushort)value));
    }

    /// <summary>Reads the texts that are not empty: the author, the extended content description, then the metadata library. The 32-bit integers are read apart.</summary>
    private static List<(string Name, string Value)> ReadAsfValues(byte[] file, out List<(string Name, uint Value)> numbers)
    {
        var integers = new List<(string Name, uint Value)>();
        numbers = integers;
        var descriptions = new List<(string Name, string Value)>();
        var extended = new List<(string Name, string Value)>();
        var library = new List<(string Name, string Value)>();
        ReadObjects(file.AsSpan(30));
        return [.. ((List<(string Name, string Value)>)[.. descriptions, .. extended, .. library]).Where(value => value.Value.Length > 0)];

        void ReadObjects(ReadOnlySpan<byte> objects)
        {
            while (!objects.IsEmpty)
            {
                var id = new Guid(objects[..16]).ToString().ToUpperInvariant();
                var size = (int)BinaryPrimitives.ReadInt64LittleEndian(objects[16..]);
                var data = objects[24..size];
                objects = objects[size..];
                switch (id)
                {
                    case "5FBF03B5-A92E-11CF-8EE3-00C00C205365":
                        ReadObjects(data[22..]);
                        break;

                    case "75B22633-668E-11CF-A6D9-00AA0062CE6C":
                        descriptions.Add(("Author", String(data.Slice(10 + UInt16(data), UInt16(data[2..])))));
                        break;

                    case "D2D0A440-E307-11D2-97F0-00A0C95EA850":
                        var offset = 2;
                        for (var count = UInt16(data); count > 0; count--)
                        {
                            var name = String(data.Slice(offset + 2, UInt16(data[offset..])));
                            offset += 2 + UInt16(data[offset..]);
                            var length = UInt16(data[(offset + 2)..]);
                            if (UInt16(data[offset..]) is 0)
                                extended.Add((name, String(data.Slice(offset + 4, length))));
                            else if (UInt16(data[offset..]) is 3)
                                integers.Add((name, BinaryPrimitives.ReadUInt32LittleEndian(data[(offset + 4)..])));

                            offset += 4 + length;
                        }

                        break;

                    case "44231C94-9498-49D1-A141-1D134E457054":
                        offset = 2;
                        for (var count = UInt16(data); count > 0; count--)
                        {
                            var nameLength = UInt16(data[(offset + 4)..]);
                            var length = BinaryPrimitives.ReadInt32LittleEndian(data[(offset + 8)..]);
                            if (UInt16(data[(offset + 6)..]) is 0)
                                library.Add((String(data.Slice(offset + 12, nameLength)), String(data.Slice(offset + 12 + nameLength, length))));
                            else if (UInt16(data[(offset + 6)..]) is 3)
                                integers.Add((String(data.Slice(offset + 12, nameLength)), BinaryPrimitives.ReadUInt32LittleEndian(data[(offset + 12 + nameLength)..])));

                            offset += 12 + nameLength + length;
                        }

                        break;
                }
            }
        }

        static string String(ReadOnlySpan<byte> data) => Encoding.Unicode.GetString(data).TrimEnd('\0');

        static int UInt16(ReadOnlySpan<byte> data) => BinaryPrimitives.ReadUInt16LittleEndian(data);
    }

    private static IEnumerable<(string Name, byte[] Data)> GetAsfAttributesSeeds()
    {
        (int Location, string Name, string Value)[][] seeds =
        [
            [],
            [(0, "Author", "First"), (2, "Author", "Second"), (2, "Author", "Third")],
            [(2, "WM/Genre", "Rock"), (1, "WM/Genre", "Jazz"), (2, "WM/Composer", "C1"), (2, "WM/Composer", "C2")],
            [(1, "MOOD", "Happy"), (2, "mood", "Sad"), (1, "Rating", "5"), (2, "Rating", "4")],
            [(1, "WM/TrackNumber", "A1"), (2, "WM/TrackNumber", "3/12"), (2, "WM/TrackNumber", "4"), (2, "WM/PartOfSet", "1/2"), (2, "WM/PartOfSet", "x")],
            [(1, "WM/TrackNumber", "A1"), (1, "WM/TrackNumber", "/1"), (2, "WM/TrackNumber", "/2")],
            [(1, "TotalTracks", "10"), (2, "WM/TrackNumber", "3/12"), (2, "TotalTracks", "11")],
            [(1, "WM/Year", "2024-07-26"), (2, "WM/Year", "2025"), (2, "Date", "2023"), (1, "Date", "unknown")],
            [(1, "REPLAYGAIN_TRACK_GAIN", "-3.00 dB"), (2, "REPLAYGAIN_TRACK_GAIN", "-5.00 dB"), (2, "WM/Track", "A1")],
            [(1, "WM/Genre", ""), (2, "WM/Genre", "Rock\0Pop"), (2, "Title", "Title"), (1, "Title", "Other")],
        ];
        for (var i = 0; i < seeds.Length; i++)
        {
            yield return (i.ToString(CultureInfo.InvariantCulture), [.. seeds[i].SelectMany(item => (byte[])[(byte)((Array.IndexOf(AsfTextNames, item.Name) << 2) | item.Location), (byte)item.Value.Length, .. Encoding.ASCII.GetBytes(item.Value)])]);
        }

        // The index of the name is 32 or more, so that the highest bit is set
        (string Name, uint Value)[] numbers = [("WM/Year", 2024), ("WM/Year", 99_999), ("WM/TrackNumber", 3_000_000_000), ("TotalTracks", 12), ("TotalTracks", uint.MaxValue), ("WM/Track", 4), ("WM/Track", int.MaxValue)];
        yield return ("numbers", [.. numbers.SelectMany(item => (byte[])[(byte)((GetHighIndex(item.Name) << 2) | 3), .. BitConverter.GetBytes(item.Value)])]);

        static int GetHighIndex(string name)
        {
            var index = Array.IndexOf(AsfTextNames, name);
            while (index < 32)
            {
                index += AsfTextNames.Length;
            }

            return index;
        }
    }

    /// <summary>
    /// The items of an MP4 metadata list whose types are the indexes of their keys, as ffmpeg writes with <c>-movflags use_metadata_tags</c>.
    /// An item is its key and its value (<see cref="ReadValueText"/>), with the data type of the value between them.
    /// </summary>
    [FuzzTarget("mediatags-mp4-keys")]
    [FuzzSeedSource(nameof(GetMp4KeysSeeds))]
    [FuzzDictionary(nameof(Mp4KeysTokens))]
    internal static void Mp4Keys(ReadOnlySpan<byte> data)
    {
        var budget = MaxLongValueBudget;
        var keys = new List<byte>();
        var items = new List<byte>();
        var customFields = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        var count = 0;
        while (!data.IsEmpty)
        {
            var key = ReadValueText(ref data, ref budget);
            var dataType = FuzzReader.ReadByte(ref data);
            var value = ReadValueBytes(ref data, ref budget);
            count++;
            keys.AddRange(Atom("mdta", Encoding.UTF8.GetBytes(key)));
            items.AddRange(Atom("\0\0" + (char)(count >> 8) + (char)(count & 0xFF), Atom("data", [0, 0, 0, dataType, 0, 0, 0, 0, .. value])));

            // The keys no property represents are custom fields. Only printable ASCII text is certain to be read.
            var isCustomField = key.StartsWith("x-", StringComparison.Ordinal) && key.All(c => c is '-' or (>= 'a' and <= 'z')) && dataType is 1 && value.Length > 0 && value.All(b => b is >= 0x20 and <= 0x7E);
            customFields.TryAdd(key, isCustomField ? Encoding.ASCII.GetString(value) : null);
        }

        byte[] handler = [0, 0, 0, 0, 0, 0, 0, 0, .. "mdta"u8, .. new byte[13]];
        var file = Atom("moov", Atom("udta", Atom("meta",
        [
            0, 0, 0, 0,
            .. Atom("hdlr", handler),
            .. Atom("keys", [0, 0, 0, 0, 0, 0, (byte)(count >> 8), (byte)count, .. keys]),
            .. Atom("ilst", [.. items]),
        ])));

        var tags = Read(file);
        foreach (var (key, value) in customFields)
        {
            if (value is not null)
                FuzzAssert.Equal(value, tags.CustomFields.TryGetValue(key, out var customField) ? customField : null, $"The key {key} is not a custom field");
        }

        tags.Title = "Changed";
        var written = Write(file, tags);
        var readBack = Read(written);
        FuzzAssert.Equal(Describe(tags), Describe(readBack), "Changing the title changes the other tags");
        FuzzAssert.True(written.AsSpan().SequenceEqual(Write(written, readBack)), "Writing the tags read from the written file changes it");

        static MediaTagInfo Read(byte[] file)
        {
            var result = MediaFile.ReadTags(new MemoryStream(file, writable: false), MediaFormat.Mp4);
            FuzzAssert.True(result.IsSuccess, $"The file does not read: {result.Error} {result.ErrorMessage}");
            FuzzAssert.False(result.Value.NativeFields!.Any(field => field.Id.StartsWith("\0\0", StringComparison.Ordinal)), "A native field has the index of a key as its name");
            return result.Value;
        }

        static byte[] Write(byte[] file, MediaTagInfo tags)
        {
            var output = new MemoryStream();
            var result = MediaFile.WriteTags(new MemoryStream(file, writable: false), output, tags, MediaFormat.Mp4);
            FuzzAssert.True(result.IsSuccess, $"The write fails: {result.Error} {result.ErrorMessage}");
            return output.ToArray();
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetMp4KeysSeeds()
    {
        (string Key, byte Type, string Value)[][] seeds =
        [
            [],
            [("title", 1, "Title"), ("artist", 1, "Artist"), ("album_artist", 1, "Album artist"), ("x-key", 1, "Value"), ("x-key", 1, "Other")],
            [("com.apple.quicktime.title", 1, "Title"), ("com.apple.quicktime.creationdate", 1, "2024-07-26T10:20:30+0200"), ("com.android.capture.fps", 23, "Ap\0\0")],
            [("track", 1, "3/12"), ("disc", 1, "1"), ("track", 1, "A1"), ("compilation", 1, "1"), ("compilation", 1, "yes"), ("season_number", 1, "2"), ("episode_sort", 21, "\u0003")],
            [("date", 1, "Spring"), ("date", 1, "2024-07-26"), ("genre", 2, "\0R"), ("x-blob", 0, "\u0001\0\u0002")],
            [("artwork", 13, "JPEG"), ("com.apple.quicktime.location.ISO6709", 1, "+48.8+002.3/"), ("ISRC", 1, "USRC17607839"), ("", 1, "empty")],
        ];
        for (var i = 0; i < seeds.Length; i++)
        {
            yield return (i.ToString(CultureInfo.InvariantCulture), [.. seeds[i].SelectMany(item => (byte[])[(byte)item.Key.Length, .. Encoding.ASCII.GetBytes(item.Key), item.Type, (byte)item.Value.Length, .. Encoding.ASCII.GetBytes(item.Value)])]);
        }
    }

    /// <summary>
    /// <c>layout, items</c>: the image locations (<c>iloc</c>) and the auxiliary information offsets (<c>saio</c>) of an animated image.
    /// <c>layout</c> gives the versions and the sizes of the fields. An item is its construction method, its base offset and the offset of its extent.
    /// </summary>
    [FuzzTarget("mediatags-mp4-offsets")]
    [FuzzSeedSource(nameof(GetMp4OffsetsSeeds))]
    internal static void Mp4Offsets(byte layout, ReadOnlySpan<byte> data)
    {
        var version = (byte)((layout & 3) % 3);
        var offsetSize = (layout & 4) is 0 ? 4 : 8;
        var baseOffsetSize = ((layout >> 3) & 3) switch { 0 => 0, 1 => 4, _ => 8 };
        var auxiliaryVersion = (byte)((layout >> 5) & 1);
        var hasAuxiliaryType = (layout & 0x40) is not 0;
        var items = new List<(byte Method, int BaseOffset, int Offset)>();
        while (!data.IsEmpty)
        {
            items.Add((version is 0 ? (byte)0 : (byte)(FuzzReader.ReadByte(ref data) % 3), baseOffsetSize is 0 ? 0 : ReadUInt16(ref data), ReadUInt16(ref data)));
        }

        // At most 65535 items
        if (items.Count > 1000)
            return;

        byte[] type = Atom("ftyp", [.. "avis"u8, 0, 0, 0, 0]);
        var metadata = BuildMetadata(items);
        var movie = Atom("moov", Atom("trak", Atom("mdia", Atom("minf", Atom("stbl", BuildAuxiliaryOffsets([.. items.Select(item => item.Offset)]))))));
        var movedFrom = type.Length + metadata.Length + movie.Length;
        byte[] file = [.. type, .. metadata, .. movie, .. Atom("mdat", new byte[300])];

        var output = new MemoryStream();
        var result = MediaFile.WriteTags(new MemoryStream(file, writable: false), output, new MediaTagInfo { Title = "Title", Comment = "Comment" }, MediaFormat.Mp4);
        FuzzAssert.True(result.IsSuccess, $"The write fails: {result.Error} {result.ErrorMessage}");
        var written = output.ToArray();
        var delta = written.Length - file.Length;

        var expected = BuildMetadata([.. items.Select(item => item switch
        {
            { Method: not 0 } => item,
            _ when item.BaseOffset >= movedFrom => item with { BaseOffset = item.BaseOffset + delta },
            _ when item.BaseOffset + item.Offset >= movedFrom => item with { Offset = item.Offset + delta },
            _ => item,
        })]);
        FuzzAssert.Equal(Convert.ToHexString(expected), Convert.ToHexString(written.AsSpan(type.Length, metadata.Length)), "The image locations are not the ones of the moved data");

        var expectedAuxiliaryOffsets = BuildAuxiliaryOffsets([.. items.Select(item => item.Offset >= movedFrom ? item.Offset + delta : item.Offset)]);
        FuzzAssert.True(written.AsSpan().IndexOf(expectedAuxiliaryOffsets) >= 0, "The auxiliary information offsets are not the ones of the moved data");

        static int ReadUInt16(ref ReadOnlySpan<byte> data) => FuzzReader.ReadByte(ref data) | (FuzzReader.ReadByte(ref data) << 8);

        static byte[] Number(int value, int size)
        {
            var bytes = new byte[size];
            for (var i = 1; i <= Math.Min(size, 4); i++)
            {
                bytes[^i] = (byte)(value >> ((i - 1) * 8));
            }

            return bytes;
        }

        byte[] BuildMetadata(List<(byte Method, int BaseOffset, int Offset)> items)
        {
            var idSize = version is 2 ? 4 : 2;
            var content = new List<byte>([version, 0, 0, 0, (byte)((offsetSize << 4) | 4), (byte)(baseOffsetSize << 4), .. Number(items.Count, idSize)]);
            for (var i = 0; i < items.Count; i++)
            {
                byte[] method = version is 0 ? [] : [0, items[i].Method];
                content.AddRange([.. Number(i, idSize), .. method, 0, 0, .. Number(items[i].BaseOffset, baseOffsetSize), 0, 1, .. Number(items[i].Offset, offsetSize), 0, 0, 0, 1]);
            }

            return Atom("meta", [0, 0, 0, 0, .. Atom("iloc", [.. content])]);
        }

        byte[] BuildAuxiliaryOffsets(List<int> offsets)
        {
            byte[] auxiliaryType = hasAuxiliaryType ? [.. "cenc"u8, 0, 0, 0, 0] : [];
            return Atom("saio", [auxiliaryVersion, 0, 0, hasAuxiliaryType ? (byte)1 : (byte)0, .. auxiliaryType, .. Number(offsets.Count, 4), .. offsets.SelectMany(offset => Number(offset, auxiliaryVersion is 0 ? 4 : 8))]);
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetMp4OffsetsSeeds()
    {
        for (byte layout = 0; layout < 128; layout += 5)
        {
            // Offsets before, at and after the end of the movie, for a file whose movie ends within the first 512 bytes
            yield return (layout.ToString(CultureInfo.InvariantCulture), [layout, 0, 0, 1, 4, 0, 0, 50, 0, 0, 1, 0, 2, 1, 0, 0, 0, 2, 0, 0, 0, 200, 0, 200, 0, 0, 0, 3]);
        }
    }

    /// <summary>Files with structures that the test files do not have.</summary>
    private static IEnumerable<(string Name, byte[] Data)> GetStructureSeeds()
    {
        var titleRecord = Atom("\u00A9nam", [0, 5, 0x55, 0xC4, .. "Title"u8]);
        var titleItem = Atom("\u00A9nam", Atom("data", [0, 0, 0, 1, 0, 0, 0, 0, .. "Title"u8]));
        var metadata = Atom("udta", Atom("meta", [0, 0, 0, 0, .. Atom("ilst", titleItem)]));
        byte[] type = Atom("ftyp", "M4A \0\0\0\0"u8.ToArray());
        yield return ("mp4-terminator", [.. type, .. Atom("moov", Atom("udta", [.. titleRecord, 0, 0, 0, 0]))]);
        yield return ("mp4-malformed-track", [.. type, .. Atom("moov", [.. Atom("trak", [0, 0, 1, 0, .. "mdia"u8]), .. metadata])]);
        yield return ("mp4-unparsable-date", [.. type, .. Atom("moov", Atom("udta", Atom("meta", [0, 0, 0, 0, .. Atom("ilst", Atom("\u00A9day", Atom("data", [0, 0, 0, 1, 0, 0, 0, 0, .. "Spring"u8])))])))]);
        yield return ("avif", [.. Atom("ftyp", "avif\0\0\0\0"u8.ToArray()), .. Atom("meta", [0, 0, 0, 0, .. Atom("iloc", [0, 0, 0, 0, 0x44, 0, 0, 1, 0, 1, 0, 0, 0, 1, 0, 0, 0, 80, 0, 0, 0, 1])])]);

        yield return ("id3v2-values", BuildId3v2(4, ("TPE1", [3, .. "First\0Second"u8]), ("TXXX", [3, .. "MOOD\0Happy\0Sad"u8]), ("TRCK", [3, .. "A1/12"u8]), ("TBPM", [3, .. "fast"u8]), ("TDRC", [3, .. "Spring"u8])));
        byte[] chapter = [.. "ch1\0"u8, .. new byte[16], .. "TIT2"u8, 0, 0, 0, 8, 0, 0, 0, .. "Chapter"u8];
        yield return ("id3v2-chapter-3", BuildId3v2(3, ("CHAP", chapter), ("CTOC", [.. "toc\0"u8, 3, 1, .. "ch1\0"u8])));
        yield return ("id3v2-chapter-4", BuildId3v2(4, ("CHAP", chapter), ("CTOC", [.. "toc\0"u8, 3, 1, .. "ch1\0"u8])));

        // The size of the first frame is a plain integer
        var plainSizes = BuildId3v2(3, ("TIT2", [3, .. Enumerable.Repeat((byte)'x', 200)]), ("TPE1", [3, .. "Artist"u8]));
        plainSizes[3] = 4;
        yield return ("id3v2-plain-sizes", plainSizes);

        byte[] lyrics = [.. "LYRICSBEGININD0000200EAL00005AlbumETT00005Title"u8];
        yield return ("lyrics3", [0xFF, 0xFB, 0x90, 0, .. new byte[413], .. lyrics, .. Encoding.ASCII.GetBytes(lyrics.Length.ToString("D6", CultureInfo.InvariantCulture)), .. "LYRICS200"u8, .. "TAG"u8, .. new byte[125]]);
        yield return ("adts", [0xFF, 0xF1, 0x50, 0x80, 0x02, 0x1F, 0xFC, .. new byte[20]]);
        yield return ("utf-16", [0xFF, 0xFE, .. Encoding.Unicode.GetBytes("Exact Audio Copy")]);
        yield return ("aiff-annotations", [.. "FORM\0\0\0\u0020AIFFANNO\0\0\0\u0005First\0ANNO\0\0\0\u0006Second"u8]);
        yield return ("wav-associated-data", [.. "RIFF\u0032\0\0\0WAVELIST\u0012\0\0\0adtllabl\u0006\0\0\0\u0001\0\0\0A\0LIST\u0010\0\0\0INFOINAM\u0004\0\0\0A\0B\0"u8]);
        var annotations = Enumerable.Repeat<byte[]>([.. "ANNO\0\0\0\u0005First\0"u8], 3).SelectMany(annotation => annotation);
        yield return ("aiff-equal-annotations", [.. "FORM\0\0\0\u002EAIFF"u8, .. annotations]);
        yield return ("aiff-equal-annotations-id3", [.. "FORM\0\0\0\u0054AIFF"u8, .. annotations, .. "ID3 \0\0\0\u001E"u8, .. BuildId3v2(4, ("COMM", [3, .. "eng\0First"u8]))[..^4]]);

        // An incomplete chunk, or only padding, after the last chunk
        byte[] aiff = [.. "FORM\0\0\0\u0012AIFFNAME\0\0\0\u0005Title\0"u8];
        byte[] wav = [.. "RIFF\u001E\0\0\0WAVELIST\u0012\0\0\0INFOINAM\u0006\0\0\0Title\0"u8];
        yield return ("aiff-incomplete-chunk", [.. aiff, .. "SSND\0\0\0"u8]);
        yield return ("aiff-padding", [.. aiff, 0, 0, 0]);
        yield return ("wav-incomplete-chunk", [.. wav, .. "data\u0004\0\0"u8]);
        yield return ("wav-padding", [.. wav, 0, 0, 0]);
    }
}
