using System.Globalization;
using System.Text;
using Meziantou.Framework.Fuzzing;

namespace Meziantou.Framework.MediaTags.Fuzz;

/// <summary>
/// Reads MP4 metadata items that hold more than <see cref="MediaTagInfo"/> can (several values, locales, data types, repeated
/// items), and checks that changing another field keeps them as stored.
/// </summary>
public static partial class MediaTagsFuzzTargets
{
    /// <summary>
    /// A list of items: a byte that selects the type, then for a freeform item its namespace and its name (<see cref="ReadValueText"/>),
    /// the number of values (low 2 bits), and for each value its data type, its locale and its content.
    /// </summary>
    [FuzzTarget("mediatags-mp4-items")]
    [FuzzSeedSource(nameof(GetMp4ItemsSeeds))]
    [FuzzDictionary(nameof(Mp4ItemTypes))]
    [FuzzDictionary(nameof(Mp4ItemsTokens))]
    internal static void Mp4Items(ReadOnlySpan<byte> data)
    {
        var budget = MaxLongValueBudget;
        var items = new List<byte>();
        var keptItems = new List<byte[]>();
        while (!data.IsEmpty)
        {
            var type = Mp4ItemTypes[FuzzReader.ReadByte(ref data) % Mp4ItemTypes.Length];
            var content = new List<byte>();
            var isKept = type is not "©nam";
            if (type is "----")
            {
                var mean = ReadValueText(ref data, ref budget);
                var name = ReadValueText(ref data, ref budget);
                content.AddRange(Atom("mean", [0, 0, 0, 0, .. Encoding.UTF8.GetBytes(mean)]));
                content.AddRange(Atom("name", [0, 0, 0, 0, .. Encoding.UTF8.GetBytes(name)]));

                // A name or a number that reads back the same can be stored in another way
                isKept = mean is "com.apple.iTunes" && name.Length > 0 && !name.Contains('\0', StringComparison.Ordinal) && !ReservedMp4Names.Contains(name, StringComparer.OrdinalIgnoreCase);
            }

            var count = FuzzReader.ReadByte(ref data) & 3;
            for (var i = 0; i < count; i++)
            {
                var dataType = FuzzReader.ReadByte(ref data);
                var locale = FuzzReader.ReadByte(ref data);
                var value = ReadValueBytes(ref data, ref budget);
                content.AddRange(Atom("data", [0, 0, 0, dataType, 0, 0, 0, locale, .. value]));

                // The first value is the one the field is read from. Only printable ASCII text is certain to be read.
                if (i is 0)
                {
                    isKept &= dataType is 1 && value.Length > 0 && value.All(b => b is >= 0x20 and <= 0x7E) && type is not ("©day" or "trkn" or "disk" or "tmpo" or "cpil" or "stik" or "tvsn");
                }
            }

            var item = Atom(type, [.. content]);
            items.AddRange(item);
            if (isKept && count > 0)
                keptItems.Add(item);
        }

        var file = Atom("moov", Atom("udta", Atom("meta", [0, 0, 0, 0, .. Atom("ilst", [.. items])])));
        var read = MediaFile.ReadTags(new MemoryStream(file, writable: false), MediaFormat.Mp4);
        FuzzAssert.True(read.IsSuccess, $"The file does not read: {read.Error} {read.ErrorMessage}");

        read.Value.Title = "Changed";
        var written = Rewrite(file, read.Value);
        foreach (var item in keptItems)
        {
            FuzzAssert.True(written.AsSpan().IndexOf(item) >= 0, $"Changing the title does not keep the item {Convert.ToHexString(item)}");
        }

        var readBack = MediaFile.ReadTags(new MemoryStream(written, writable: false), MediaFormat.Mp4).Value;
        FuzzAssert.Equal(Describe(read.Value), Describe(readBack), "Changing the title changes the other tags");
        FuzzAssert.True(written.AsSpan().SequenceEqual(Rewrite(written, readBack)), "Writing the tags read from the written file changes it");

        static byte[] Rewrite(byte[] input, MediaTagInfo tags)
        {
            var output = new MemoryStream();
            var result = MediaFile.WriteTags(new MemoryStream(input, writable: false), output, tags, MediaFormat.Mp4);
            FuzzAssert.True(result.IsSuccess, $"The write fails: {result.Error} {result.ErrorMessage}");
            return output.ToArray();
        }
    }

    private static byte[] Atom(string type, byte[] content)
    {
        var size = content.Length + 8;
        return [(byte)(size >> 24), (byte)(size >> 16), (byte)(size >> 8), (byte)size, .. Encoding.Latin1.GetBytes(type), .. content];
    }

    private static IEnumerable<(string Name, byte[] Data)> GetMp4ItemsSeeds()
    {
        byte[][] seeds =
        [
            [],
            Item("©ART", (1, 0, "Alice"), (1, 7, "Bobby")),
            [.. Item("©ART", (1, 0, "Alice")), .. Item("©ART", (1, 0, "Carol"))],
            Item("©ART", (2, 0, "\0A\0B")),
            Item("©ART", (1, 0, ""), (1, 0, "x")),
            [.. Item("trkn", (0, 0, "\0\0\0\0\0\u0009\0\0")), .. Item("trkn", (0, 5, "\0\0\0\u0003\0\u0008\0\0"))],
            [.. Item("©day", (1, 0, "2024")), .. Item("©day", (1, 0, "2024-07-26"))],
            Freeform("com.apple.iTunes", "MOOD", (1, 0, "Happy"), (1, 0, "Sad")),
            [.. Freeform("com.apple.iTunes", "MOOD", (1, 0, "Happy")), .. Freeform("com.apple.iTunes", "mood", (1, 0, "Sad"))],
            [.. Freeform("com.apple.iTunes", "org.example:a", (1, 0, "x")), .. Freeform("org.example", "a", (1, 0, "y"))],
            Freeform("com.apple.iTunes", "INTEGER", (22, 0, "\u007F\u007F\u007F\u007F")),
            [.. Freeform("com.apple.iTunes", "ISRC", (1, 0, "a")), .. Freeform("com.apple.iTunes", "isrc", (1, 0, "b"))],
            [.. Freeform("com.apple.iTunes", "REPLAYGAIN_TRACK_GAIN", (1, 0, "unknown")), .. Freeform("com.apple.iTunes", "REPLAYGAIN_TRACK_GAIN", (1, 0, "-1.00 dB"))],
            Item("©too", (1, 0, "Tool")),
        ];
        for (var i = 0; i < seeds.Length; i++)
        {
            yield return (i.ToString(CultureInfo.InvariantCulture), seeds[i]);
        }

        static byte[] Item(string type, params (byte Type, byte Locale, string Value)[] values) => [(byte)Array.IndexOf(Mp4ItemTypes, type), .. Values(values)];

        static byte[] Freeform(string mean, string name, params (byte Type, byte Locale, string Value)[] values)
            => [(byte)Array.IndexOf(Mp4ItemTypes, "----"), .. Text(mean), .. Text(name), .. Values(values)];

        static byte[] Values((byte Type, byte Locale, string Value)[] values) => [(byte)values.Length, .. values.SelectMany(value => (byte[])[value.Type, value.Locale, .. Text(value.Value)])];

        static byte[] Text(string value) => [(byte)value.Length, .. Encoding.ASCII.GetBytes(value)];
    }
}
