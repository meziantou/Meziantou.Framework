using System.Buffers.Binary;
using Meziantou.Framework.MediaTags.Internals;

namespace Meziantou.Framework.MediaTags.Formats.Mp4;

/// <summary>
/// Converts the key-based metadata of <c>moov/udta/meta</c>, as ffmpeg writes with <c>-movflags use_metadata_tags</c>, to an iTunes list.
/// </summary>
/// <remarks>
/// The handler of this metadata is <c>mdta</c>, and the type of an item is the index of its key in the <c>keys</c> atom. An iTunes list
/// has another handler, which gives no meaning to these items. The reader and the writer both use the converted list, so the
/// known keys are properties, the others are custom fields, and the writer stores all of them in the iTunes form.
/// </remarks>
internal static class Mp4KeyedMetadata
{
    private const string Handler = "mdta";
    private const string KeysAtom = "keys";

    private const uint Utf8Text = 1;

    private static readonly Dictionary<string, string> TextItems = new(StringComparer.Ordinal)
    {
        ["title"] = ItunesAtomNames.Title,
        ["artist"] = ItunesAtomNames.Artist,
        ["album"] = ItunesAtomNames.Album,
        ["album_artist"] = ItunesAtomNames.AlbumArtist,
        ["genre"] = ItunesAtomNames.Genre,
        ["date"] = ItunesAtomNames.Year,
        ["composer"] = ItunesAtomNames.Composer,
        ["comment"] = ItunesAtomNames.Comment,
        ["copyright"] = ItunesAtomNames.Copyright,
        ["lyrics"] = ItunesAtomNames.Lyrics,
        ["description"] = ItunesAtomNames.Description,
        ["synopsis"] = ItunesAtomNames.LongDescription,
        ["show"] = ItunesAtomNames.TvShow,
        ["network"] = ItunesAtomNames.TvNetwork,
        ["episode_id"] = ItunesAtomNames.TvEpisodeId,
        ["encoder"] = "\u00A9too",
        ["com.apple.quicktime.title"] = ItunesAtomNames.Title,
        ["com.apple.quicktime.artist"] = ItunesAtomNames.Artist,
        ["com.apple.quicktime.album"] = ItunesAtomNames.Album,
        ["com.apple.quicktime.genre"] = ItunesAtomNames.Genre,
        ["com.apple.quicktime.creationdate"] = ItunesAtomNames.Year,
        ["com.apple.quicktime.comment"] = ItunesAtomNames.Comment,
        ["com.apple.quicktime.copyright"] = ItunesAtomNames.Copyright,
        ["com.apple.quicktime.description"] = ItunesAtomNames.Description,
    };

    /// <summary>Gets whether an atom is only meaningful in key-based metadata.</summary>
    public static bool IsKeysAtom(Mp4Atom atom) => atom.Type == KeysAtom;

    /// <summary>
    /// Gets the metadata list of a <c>meta</c> atom, converted to the iTunes form when it is based on keys.
    /// </summary>
    /// <param name="stream">The stream the atom was read from.</param>
    /// <param name="meta">The atom.</param>
    /// <returns>The list, and the stream the positions of its atoms refer to.</returns>
    public static (Mp4Atom? List, Stream Stream) GetItemList(Stream stream, Mp4Atom? meta)
    {
        var list = meta?.FindChild("ilst");

        // A file written with another handler still has its keys, so its items can be recovered.
        if (list is null || !(meta!.FindChild(KeysAtom) is not null || HasKeyedHandler(meta)))
            return (list, stream);

        var keys = ReadKeys(meta.FindChild(KeysAtom)?.Data);
        using var items = new MemoryStream();
        foreach (var item in list.Children)
        {
            stream.Position = item.Position + item.HeaderSize;
            if (!StreamHelpers.TryReadExact(stream, item.Size - item.HeaderSize, Mp4Atom.MaxMoovSize, out var content))
                throw new InvalidDataException("An item of the metadata list is too large.");

            var index = BinaryPrimitives.ReadUInt32BigEndian(Encoding.Latin1.GetBytes(item.Type));
            if (index > ushort.MaxValue)
            {
                items.Write(Mp4Writer.BuildAtom(item.Type, content));
            }
            else if (index > 0 && index <= keys.Count)
            {
                WriteItem(items, keys[(int)index - 1], content);
            }

            // The same key can name any number of items.
            if (items.Length > Mp4Atom.MaxMoovSize)
                throw new InvalidDataException("The metadata list is too large.");
        }

        var converted = new MemoryStream(Mp4Writer.BuildAtom("ilst", items.ToArray()), writable: false);
        return (Mp4Atom.ReadAtoms(converted, converted.Length, out _).FirstOrDefault(), converted);
    }

    private static bool HasKeyedHandler(Mp4Atom meta)
        => meta.FindChild("hdlr")?.Data is { Length: >= 12 } handler && Encoding.Latin1.GetString(handler, 8, 4) == Handler;

    /// <summary>Reads the names of the keys: version and flags, number of keys, then for each key its size, its namespace and its name.</summary>
    private static List<(string Namespace, string Name)> ReadKeys(ReadOnlySpan<byte> data)
    {
        var keys = new List<(string, string)>();
        if (data.Length < 8)
            return keys;

        data = data[8..];
        while (data.Length >= 8)
        {
            var size = BinaryPrimitives.ReadUInt32BigEndian(data);
            if (size < 8 || size > (uint)data.Length)
                break;

            keys.Add((Encoding.Latin1.GetString(data[4..8]), Encoding.UTF8.GetString(data[8..(int)size]).TrimEnd('\0')));
            data = data[(int)size..];
        }

        return keys;
    }

    private static void WriteItem(MemoryStream output, (string Namespace, string Name) key, byte[] content)
    {
        // The keys of this namespace are the types of the items of a list without keys.
        if (key is { Namespace: "udta", Name.Length: 4 } && key.Name.All(c => c <= 0xFF))
        {
            output.Write(Mp4Writer.BuildAtom(key.Name, content));
            return;
        }

        using var values = new MemoryStream();
        using var pictures = new MemoryStream();
        string? firstText = null;
        foreach (var value in EnumerateValues(content))
        {
            var type = BinaryPrimitives.ReadUInt32BigEndian(value);
            if (type is 12 or 13 or 14 or 27)
            {
                pictures.Write(Mp4Writer.BuildAtom("data", value));
                continue;
            }

            // A freeform item only holds text. The locale is kept.
            var text = FormatNumber(type, value.AsSpan(8));
            firstText ??= text ?? (type is 0 or Utf8Text ? Encoding.UTF8.GetString(value, 8, value.Length - 8).TrimEnd('\0') : "");
            values.Write(Mp4Writer.BuildAtom("data", text is null ? value : [0, 0, 0, (byte)Utf8Text, .. value.AsSpan(4, 4), .. Encoding.UTF8.GetBytes(text)]));
        }

        if (pictures.Length > 0)
            output.Write(Mp4Writer.BuildAtom(ItunesAtomNames.CoverArt, pictures.ToArray()));

        if (firstText is null)
            return;

        if (TextItems.TryGetValue(key.Name, out var itemType))
        {
            output.Write(Mp4Writer.BuildAtom(itemType, values.ToArray()));
        }
        else if (BuildBinaryItem(key.Name, firstText) is { } item)
        {
            output.Write(item);
        }
        else
        {
            byte[] freeform =
            [
                .. Mp4Writer.BuildAtom("mean", [0, 0, 0, 0, .. "com.apple.iTunes"u8]),
                .. Mp4Writer.BuildAtom("name", [0, 0, 0, 0, .. Encoding.UTF8.GetBytes(key.Name)]),
                .. values.ToArray(),
            ];
            output.Write(Mp4Writer.BuildAtom(ItunesAtomNames.Freeform, freeform));
        }
    }

    /// <summary>Gets the content of the <c>data</c> atoms of an item that have a type and a locale.</summary>
    private static IEnumerable<byte[]> EnumerateValues(byte[] content)
    {
        var offset = 0;
        while (content.Length - offset >= 8)
        {
            var size = BinaryPrimitives.ReadUInt32BigEndian(content.AsSpan(offset));
            if (size < 8 || size > (uint)(content.Length - offset))
                yield break;

            if (size >= 16 && content.AsSpan(offset + 4, 4).SequenceEqual("data"u8))
                yield return content.AsSpan(offset + 8, (int)size - 8).ToArray();

            offset += (int)size;
        }
    }

    /// <summary>Gets the text of a number, in one of the types of the QuickTime File Format specification, or <see langword="null"/> for another type.</summary>
    private static string? FormatNumber(uint type, ReadOnlySpan<byte> value)
    {
        IFormattable? number = (type, value.Length) switch
        {
            (21 or 65, 1) => (sbyte)value[0],
            (21 or 66, 2) => BinaryPrimitives.ReadInt16BigEndian(value),
            (21 or 67, 4) => BinaryPrimitives.ReadInt32BigEndian(value),
            (21 or 74, 8) => BinaryPrimitives.ReadInt64BigEndian(value),
            (22 or 75, 1) => value[0],
            (22 or 76, 2) => BinaryPrimitives.ReadUInt16BigEndian(value),
            (22 or 77, 4) => BinaryPrimitives.ReadUInt32BigEndian(value),
            (22 or 78, 8) => BinaryPrimitives.ReadUInt64BigEndian(value),
            (23, 4) => BinaryPrimitives.ReadSingleBigEndian(value),
            (24, 8) => BinaryPrimitives.ReadDoubleBigEndian(value),
            _ => null,
        };

        return number?.ToString(format: null, CultureInfo.InvariantCulture);
    }

    /// <summary>Builds the item of a key whose iTunes form is not a text, or returns <see langword="null"/> when there is none or the value does not fit.</summary>
    private static byte[]? BuildBinaryItem(string key, string text)
    {
        switch (key)
        {
            case "track" or "disc":
                if (!TagFieldMapping.TryParseNumberPair(text, out var number, out var total) || number is 0 or > ushort.MaxValue || total is 0 or > ushort.MaxValue)
                    return null;

                var pair = new byte[8];
                BinaryPrimitives.WriteUInt16BigEndian(pair.AsSpan(2), (ushort)number.GetValueOrDefault());
                BinaryPrimitives.WriteUInt16BigEndian(pair.AsSpan(4), (ushort)total.GetValueOrDefault());
                return Build(key is "track" ? ItunesAtomNames.TrackNumber : ItunesAtomNames.DiscNumber, type: 0, pair);

            case "compilation" when text is "0" or "1":
                return Build(ItunesAtomNames.Compilation, type: 21, [(byte)(text[0] - '0')]);

            case "season_number" or "episode_sort" when int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var value):
                var bytes = new byte[4];
                BinaryPrimitives.WriteInt32BigEndian(bytes, value);
                return Build(key is "season_number" ? ItunesAtomNames.TvSeason : ItunesAtomNames.TvEpisode, type: 21, bytes);

            default:
                return null;
        }

        static byte[] Build(string itemType, byte type, byte[] value) => Mp4Writer.BuildAtom(itemType, Mp4Writer.BuildAtom("data", [0, 0, 0, type, 0, 0, 0, 0, .. value]));
    }
}
