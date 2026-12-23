using System.Buffers.Binary;
using Meziantou.Framework.MediaTags.Formats.VorbisComment;
using Meziantou.Framework.MediaTags.Internals;

namespace Meziantou.Framework.MediaTags.Formats.Mp4;

internal sealed class Mp4Reader : IMediaTagReader
{
    public MediaTagResult<MediaTagInfo> ReadTags(Stream stream)
    {
        try
        {
            stream.Position = 0;
            var tags = new MediaTagInfo { NativeFields = [] };

            // Reading is best effort: whatever atoms were parsed before a malformed one still carry usable
            // tags, and unlike the writer nothing is destroyed by using them.
            var atoms = Mp4Atom.ReadMovie(stream, stream.Length);
            tags.Duration = TryReadDuration(atoms);
            ReadVideoSize(atoms, tags);

            // Navigate to moov.udta.meta.ilst
            var (ilst, itemStream) = Mp4KeyedMetadata.GetItemList(stream, Mp4Atom.FindPath(atoms, "moov", "udta", "meta"));
            foreach (var item in ilst?.Children ?? [])
            {
                if (ItunesAtomNames.IsRegenerated(item.Type))
                {
                    ReadRegeneratedItem(itemStream, item, tags);
                }
                else if (Mp4Writer.IsValidNativeItemType(item.Type) && TryReadNativeField(itemStream, item) is { } nativeField)
                {
                    tags.NativeFields.Add(nativeField);
                }
            }

            // iTunes stores its built-in genres as an index in gnre rather than as text in ©gen. The text
            // wins when both are present, whatever their order.
            if (tags.Genre is null && ilst?.FindChild(ItunesAtomNames.GenreId)?.FindChild("data")?.Data is { Length: >= 10 } genreData)
            {
                var genreIndex = BinaryPrimitives.ReadUInt16BigEndian(genreData.AsSpan(8));
                if (genreIndex is > 0 and <= 256)
                    tags.Genre = Id3v1.Id3v1Genres.GetGenre((byte)(genreIndex - 1));
            }

            foreach (var retainedItem in tags.Mp4RetainedItems ?? [])
            {
                retainedItem.Value = retainedItem.Slot.GetValue(tags);
            }

            // QuickTime files store some of the fields as text records of udta. The metadata list takes precedence.
            if (Mp4Atom.FindPath(atoms, "moov", "udta") is { } userData)
                QuickTimeUserData.Apply(userData, tags);

            RetainUnparsedDates(tags);

            return MediaTagResult<MediaTagInfo>.Success(tags);
        }
        catch (Exception ex) when (MediaTagErrors.TryMap(ex, out var error))
        {
            return MediaTagResult<MediaTagInfo>.Failure(error, ex.Message);
        }
    }

    /// <summary>Reads an item the writer regenerates, and keeps what the regenerated item would lose.</summary>
    private static void ReadRegeneratedItem(Stream stream, Mp4Atom item, MediaTagInfo tags)
    {
        if (item.Type is ItunesAtomNames.CoverArt or ItunesAtomNames.GenreId)
        {
            ProcessIlstItem(item, tags);
            return;
        }

        var slot = new Mp4Slot(item.Type, IsCustom: false);
        if (item.Type == ItunesAtomNames.Freeform)
        {
            if (TryReadNativeField(stream, item) is { } nativeField && Mp4Freeform.IsNative(nativeField.Data))
            {
                tags.NativeFields!.Add(nativeField);
                return;
            }

            if (!TryGetFreeformSlot(item, out slot, out var mean, out var name))
                return;

            if (slot.IsCustom && !tags.CustomFields.ContainsKey(slot.Name) && Mp4Writer.SplitCustomFieldName(slot.Name) != (mean, name))
            {
                tags.Mp4FreeformNames ??= new(StringComparer.OrdinalIgnoreCase);
                tags.Mp4FreeformNames[slot.Name] = (mean, name);
            }
        }

        // The first value of a field wins. The next items are kept aside for the writer.
        if (!string.IsNullOrEmpty(slot.GetValue(tags)))
        {
            if (BuildItem(item) is { } otherItem)
                GetRetainedItem(slot, tags).OtherItems.Add(otherItem);

            return;
        }

        // A date that does not start with a year is kept as a native field.
        if (item.Type == ItunesAtomNames.Year && TryReadNativeField(stream, item) is { } dateField && IsUnparsedDate(dateField.Data))
        {
            tags.NativeFields!.Add(dateField);
            return;
        }

        // A total read from another item is not in this one.
        var isCompletedByAnotherItem = (item.Type == ItunesAtomNames.TrackNumber && tags.TrackTotal is not null) || (item.Type == ItunesAtomNames.DiscNumber && tags.DiscTotal is not null);

        if (item.Type == ItunesAtomNames.Freeform)
            ApplyFreeformValue(slot, ReadFreeformDataValue(item.FindChild("data")!.Data!), tags);
        else
            ProcessIlstItem(item, tags);

        if (!string.IsNullOrEmpty(slot.GetValue(tags)) && !isCompletedByAnotherItem && !IsRegeneratedExactly(item) && BuildItem(item) is { } exactItem)
            GetRetainedItem(slot, tags).Item = exactItem;
    }

    /// <summary>Gets whether the content of a date item is a text that <see cref="MediaTagInfo.Year"/> does not represent.</summary>
    internal static bool IsUnparsedDate(byte[] itemContent)
    {
        using var stream = new MemoryStream(Mp4Writer.BuildAtom("ilst", Mp4Writer.BuildAtom(ItunesAtomNames.Year, itemContent)), writable: false);
        List<Mp4Atom> atoms;
        bool complete;
        try
        {
            atoms = Mp4Atom.ReadAtoms(stream, stream.Length, out complete);
        }
        catch (InvalidDataException)
        {
            // The content of a native field is not limited by the caller: its atoms can be nested too deeply.
            return false;
        }

        var item = Mp4Atom.FindPath(atoms, "ilst", ItunesAtomNames.Year);
        return complete && item?.FindChild("data")?.Data is { } data && ReadTextValue(data) is { } text && !RecordingDate.TryParseYear(text, out _);
    }

    /// <summary>Keeps the dates that cannot be parsed next to the one <see cref="MediaTagInfo.Year"/> is read from. They are only native fields when it is not set.</summary>
    private static void RetainUnparsedDates(MediaTagInfo tags)
    {
        if (tags.Year is null)
            return;

        foreach (var field in tags.NativeFields!.Where(field => field.Id == ItunesAtomNames.Year).ToList())
        {
            var retainedItem = GetRetainedItem(new Mp4Slot(ItunesAtomNames.Year, IsCustom: false), tags);
            retainedItem.OtherItems.Add(Mp4Writer.BuildAtom(field.Id, field.Data));
            retainedItem.Value = retainedItem.Slot.GetValue(tags);
            tags.NativeFields!.Remove(field);
        }
    }

    private static Mp4RetainedItem GetRetainedItem(Mp4Slot slot, MediaTagInfo tags)
    {
        tags.Mp4RetainedItems ??= [];
        var result = tags.Mp4RetainedItems.Find(item => item.Slot.IsSameField(slot));
        if (result is null)
        {
            result = new Mp4RetainedItem { Slot = slot };
            tags.Mp4RetainedItems.Add(result);
        }

        return result;
    }

    /// <summary>Gets whether the writer regenerates the same item from its value: it has a single value, without a locale, and a text is UTF-8.</summary>
    private static bool IsRegeneratedExactly(Mp4Atom item)
    {
        if (item.Children.Count(child => child.Type == "data") != 1 || item.FindChild("data")?.Data is not { Length: >= 8 } data)
            return false;

        if (BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(4)) != 0)
            return false;

        var isNumber = item.Type is ItunesAtomNames.TrackNumber or ItunesAtomNames.DiscNumber or ItunesAtomNames.Bpm or ItunesAtomNames.Compilation
            or ItunesAtomNames.MediaKind or ItunesAtomNames.TvSeason or ItunesAtomNames.TvEpisode;
        return isNumber || BinaryPrimitives.ReadUInt32BigEndian(data) == 1;
    }

    /// <summary>Gets the bytes of an item, or <see langword="null"/> when it holds something else than values and their name.</summary>
    private static byte[]? BuildItem(Mp4Atom item)
    {
        using var content = new MemoryStream();
        foreach (var child in item.Children)
        {
            var dataSize = child.Size - child.HeaderSize;
            if (child.Type is not ("data" or "mean" or "name") || (child.Data is null && dataSize > 0))
                return null;

            content.Write(Mp4Writer.BuildAtom(child.Type, child.Data ?? []));
        }

        return Mp4Writer.BuildAtom(item.Type, content.ToArray());
    }

    /// <summary>Reads an item the writer does not regenerate, which it keeps as is.</summary>
    private static MediaNativeField? TryReadNativeField(Stream stream, Mp4Atom item)
    {
        stream.Position = item.Position + item.HeaderSize;
        if (!StreamHelpers.TryReadExact(stream, item.Size - item.HeaderSize, Mp4Atom.MaxMoovSize, out var data))
            return null;

        return new MediaNativeField { TagType = MediaTagType.Mp4, Id = item.Type, Data = data };
    }

    /// <summary>Reads the size of the first video track from its track header, whose width and height are 16.16 fixed-point values.</summary>
    private static void ReadVideoSize(List<Mp4Atom> atoms, MediaTagInfo tags)
    {
        var moovAtom = Mp4Atom.FindPath(atoms, "moov");
        if (moovAtom is null)
            return;

        foreach (var trackAtom in moovAtom.Children)
        {
            if (trackAtom.Type != "trak" || !HasHandler(trackAtom.FindChild("mdia")?.FindChild("hdlr")?.Data, "vide"u8))
                continue;

            var trackHeader = trackAtom.FindChild("tkhd")?.Data;
            if (trackHeader is not { Length: > 0 })
                continue;

            var sizeOffset = trackHeader[0] == 1 ? 88 : 76;
            if (trackHeader.Length < sizeOffset + 8)
                continue;

            var width = BinaryPrimitives.ReadUInt32BigEndian(trackHeader.AsSpan(sizeOffset)) >> 16;
            var height = BinaryPrimitives.ReadUInt32BigEndian(trackHeader.AsSpan(sizeOffset + 4)) >> 16;
            if (width > 0 && height > 0)
            {
                tags.VideoWidth = (int)width;
                tags.VideoHeight = (int)height;
                return;
            }
        }
    }

    private static bool HasHandler(byte[]? handlerData, ReadOnlySpan<byte> handlerType)
        => handlerData is { Length: >= 12 } && handlerData.AsSpan(8, 4).SequenceEqual(handlerType);

    private static TimeSpan? TryReadDuration(List<Mp4Atom> atoms)
    {
        var moovAtom = Mp4Atom.FindPath(atoms, "moov");
        if (moovAtom is null)
            return null;

        foreach (var atom in moovAtom.Children)
        {
            if (atom.Type != "trak")
                continue;

            var trackDuration = TryReadAudioTrackDuration(atom, moovAtom);
            if (trackDuration is not null)
                return trackDuration;
        }

        return ReadTime(moovAtom.FindChild("mvhd")?.Data) is { TimeScale: > 0 } movie ? ReadMovieDuration(moovAtom, movie.TimeScale, movie.Duration) : null;
    }

    private static TimeSpan? TryReadAudioTrackDuration(Mp4Atom trackAtom, Mp4Atom moovAtom)
    {
        var mediaAtom = trackAtom.FindChild("mdia");
        if (mediaAtom is null || !HasHandler(mediaAtom.FindChild("hdlr")?.Data, "soun"u8))
            return null;

        var movie = ReadTime(moovAtom.FindChild("mvhd")?.Data);
        if (ReadTime(mediaAtom.FindChild("mdhd")?.Data) is not { TimeScale: > 0 } media)
            return null;

        // The edit list maps the media, which can include encoder priming, to the presentation.
        if (movie is { TimeScale: > 0 } && TryReadEditList(trackAtom, out var editDuration, out var mediaTime))
        {
            if (editDuration > 0)
                return DurationHelpers.FromSeconds(editDuration / movie.Value.TimeScale);

            // An edit without a duration runs to the end of the media, whose duration is not known in a fragmented file.
            if (media.Duration > mediaTime)
                return DurationHelpers.FromSeconds((media.Duration - mediaTime) / (double)media.TimeScale);
        }

        return media.Duration > 0 ? DurationHelpers.FromSeconds(media.Duration / (double)media.TimeScale) : null;
    }

    /// <summary>Gets the duration of the movie, which a fragmented file stores in its fragments header.</summary>
    private static TimeSpan? ReadMovieDuration(Mp4Atom moovAtom, uint timeScale, ulong duration)
    {
        if (duration == 0 && FindFullBox(moovAtom.FindChild("mvex")?.Data, "mehd"u8) is { Length: >= 8 } header)
        {
            duration = header[0] switch
            {
                0 => BinaryPrimitives.ReadUInt32BigEndian(header[4..]),
                1 when header.Length >= 12 => BinaryPrimitives.ReadUInt64BigEndian(header[4..]),
                _ => 0,
            };
        }

        return duration > 0 ? DurationHelpers.FromSeconds(duration / (double)timeScale) : null;
    }

    /// <summary>Reads the edit list of a track: its duration in the time scale of the movie, and where its first edit starts in the media.</summary>
    /// <returns><see langword="false"/> when the track has no edit that presents its media.</returns>
    private static bool TryReadEditList(Mp4Atom trackAtom, out double duration, out ulong mediaTime)
    {
        duration = 0;
        mediaTime = 0;
        var list = FindFullBox(trackAtom.FindChild("edts")?.Data, "elst"u8);
        if (list.Length < 8 || list[0] > 1)
            return false;

        var entrySize = list[0] == 1 ? 20 : 12;
        var count = BinaryPrimitives.ReadUInt32BigEndian(list[4..]);
        if (count > (uint)((list.Length - 8) / entrySize))
            return false;

        var hasMedia = false;
        var isOpenEnded = false;
        for (var i = 0; i < (int)count; i++)
        {
            var entry = list.Slice(8 + (i * entrySize), entrySize);
            var segmentDuration = entrySize == 20 ? BinaryPrimitives.ReadUInt64BigEndian(entry) : BinaryPrimitives.ReadUInt32BigEndian(entry);
            var start = entrySize == 20 ? BinaryPrimitives.ReadInt64BigEndian(entry[8..]) : BinaryPrimitives.ReadInt32BigEndian(entry[4..]);
            duration += segmentDuration;

            // -1 is an empty edit, which delays the media.
            if (start < 0)
                continue;

            if (!hasMedia)
                mediaTime = (ulong)start;

            hasMedia = true;
            isOpenEnded |= segmentDuration == 0;
        }

        if (isOpenEnded)
            duration = 0;

        return hasMedia;
    }

    /// <summary>Finds a box in the content of another one.</summary>
    private static ReadOnlySpan<byte> FindFullBox(ReadOnlySpan<byte> data, ReadOnlySpan<byte> type)
    {
        while (data.Length >= 8)
        {
            var size = BinaryPrimitives.ReadUInt32BigEndian(data);
            if (size < 8 || size > (uint)data.Length)
                break;

            if (data[4..8].SequenceEqual(type))
                return data[8..(int)size];

            data = data[(int)size..];
        }

        return default;
    }

    /// <summary>Reads the time scale and the duration of a movie or media header. The duration is 0 when it is unknown.</summary>
    private static (uint TimeScale, ulong Duration)? ReadTime(ReadOnlySpan<byte> data)
    {
        if (data.Length >= 20 && data[0] == 0)
        {
            var duration = BinaryPrimitives.ReadUInt32BigEndian(data[16..]);
            return (BinaryPrimitives.ReadUInt32BigEndian(data[12..]), duration == uint.MaxValue ? 0 : duration);
        }

        if (data.Length >= 32 && data[0] == 1)
        {
            var duration = BinaryPrimitives.ReadUInt64BigEndian(data[24..]);
            return (BinaryPrimitives.ReadUInt32BigEndian(data[20..]), duration == ulong.MaxValue ? 0 : duration);
        }

        return null;
    }

    private static void ProcessIlstItem(Mp4Atom item, MediaTagInfo tags)
    {
        // covr holds one data atom per image
        if (item.Type == ItunesAtomNames.CoverArt)
        {
            foreach (var child in item.Children)
            {
                if (child.Type == "data" && child.Data is { Length: >= 8 } pictureData)
                    AddCoverArt(pictureData, tags);
            }

            return;
        }

        // Each ilst child has a "data" sub-atom
        var dataAtom = item.FindChild("data");
        if (dataAtom?.Data is null || dataAtom.Data.Length < 8)
            return;

        // data atom: type indicator (4 bytes) + locale (4 bytes) + value
        var valueData = dataAtom.Data.AsSpan(8);

        switch (item.Type)
        {
            case ItunesAtomNames.Title:
                tags.Title ??= ReadTextValue(dataAtom.Data);
                break;
            case ItunesAtomNames.Artist:
                tags.Artist ??= ReadTextValue(dataAtom.Data);
                break;
            case ItunesAtomNames.Album:
                tags.Album ??= ReadTextValue(dataAtom.Data);
                break;
            case ItunesAtomNames.AlbumArtist:
                tags.AlbumArtist ??= ReadTextValue(dataAtom.Data);
                break;
            case ItunesAtomNames.Genre:
                tags.Genre ??= ReadTextValue(dataAtom.Data);
                break;
            case ItunesAtomNames.Year:
                _ = RecordingDate.TryApply(tags, ReadTextValue(dataAtom.Data) ?? "", RecordingDateSource.Mp4);
                break;
            case ItunesAtomNames.TrackNumber:
                // trkn: 8 bytes: 2 padding + 2 track number + 2 track total + 2 padding
                if (tags.TrackNumber is null && valueData.Length >= 6)
                {
                    var trackNum = BinaryPrimitives.ReadUInt16BigEndian(valueData[2..]);
                    var trackTotal = BinaryPrimitives.ReadUInt16BigEndian(valueData[4..]);
                    if (trackNum > 0) tags.TrackNumber = trackNum;
                    if (trackTotal > 0) tags.TrackTotal = trackTotal;
                }
                break;
            case ItunesAtomNames.DiscNumber:
                // disk: similar to trkn
                if (tags.DiscNumber is null && valueData.Length >= 6)
                {
                    var discNum = BinaryPrimitives.ReadUInt16BigEndian(valueData[2..]);
                    var discTotal = BinaryPrimitives.ReadUInt16BigEndian(valueData[4..]);
                    if (discNum > 0) tags.DiscNumber = discNum;
                    if (discTotal > 0) tags.DiscTotal = discTotal;
                }
                break;
            case ItunesAtomNames.Composer:
                tags.Composer ??= ReadTextValue(dataAtom.Data);
                break;
            case ItunesAtomNames.Conductor:
                tags.Conductor ??= ReadTextValue(dataAtom.Data);
                break;
            case ItunesAtomNames.Comment:
                tags.Comment ??= ReadTextValue(dataAtom.Data);
                break;
            case ItunesAtomNames.Lyrics:
                tags.Lyrics ??= ReadTextValue(dataAtom.Data);
                break;
            case ItunesAtomNames.Copyright:
                tags.Copyright ??= ReadTextValue(dataAtom.Data);
                break;
            case ItunesAtomNames.Bpm:
                // tmpo: 2 bytes big-endian uint16
                if (tags.Bpm is null && valueData.Length >= 2)
                    tags.Bpm = BinaryPrimitives.ReadUInt16BigEndian(valueData);
                break;
            case ItunesAtomNames.Compilation:
                // cpil: 1 byte boolean
                if (tags.IsCompilation is null && valueData.Length >= 1)
                    tags.IsCompilation = valueData[0] != 0;
                break;
            case ItunesAtomNames.MediaKind:
                if (tags.MediaKind is null && TryReadInteger(valueData, out var mediaKind) && mediaKind <= byte.MaxValue)
                    tags.MediaKind = (MediaKind)mediaKind;
                break;
            case ItunesAtomNames.Description:
                tags.Description ??= ReadTextValue(dataAtom.Data);
                break;
            case ItunesAtomNames.LongDescription:
                tags.LongDescription ??= ReadTextValue(dataAtom.Data);
                break;
            case ItunesAtomNames.TvShow:
                tags.TvShow ??= ReadTextValue(dataAtom.Data);
                break;
            case ItunesAtomNames.TvNetwork:
                tags.TvNetwork ??= ReadTextValue(dataAtom.Data);
                break;
            case ItunesAtomNames.TvEpisodeId:
                tags.TvEpisodeId ??= ReadTextValue(dataAtom.Data);
                break;
            case ItunesAtomNames.TvSeason:
                if (tags.TvSeason is null && TryReadInteger(valueData, out var season) && season <= int.MaxValue)
                    tags.TvSeason = (int)season;
                break;
            case ItunesAtomNames.TvEpisode:
                if (tags.TvEpisode is null && TryReadInteger(valueData, out var episode) && episode <= int.MaxValue)
                    tags.TvEpisode = (int)episode;
                break;
        }
    }

    private static void AddCoverArt(byte[] dataAtomData, MediaTagInfo tags)
    {
        // data atom: type indicator (4 bytes) + locale (4 bytes) + image
        var typeIndicator = BinaryPrimitives.ReadUInt32BigEndian(dataAtomData);
        tags.Pictures.Add(new MediaPicture
        {
            PictureType = MediaPictureType.FrontCover,
            MimeType = GetCoverArtMimeType(typeIndicator, dataAtomData.AsSpan(8)),
            Data = dataAtomData.AsSpan(8).ToArray(),
        });
    }

    internal static string GetCoverArtMimeType(uint typeIndicator, ReadOnlySpan<byte> image) => typeIndicator switch
    {
        12 => "image/gif",
        14 => "image/png",
        27 => "image/bmp",
        13 => "image/jpeg",

        // Only the types the writer knows, so that the tags can be written back.
        _ => ImageMimeType.Detect(image) is var type and not "image/webp" ? type : "image/jpeg",
    };

    /// <summary>Gets the field a freeform item is read into, and its namespace and name.</summary>
    private static bool TryGetFreeformSlot(Mp4Atom item, out Mp4Slot slot, out string mean, out string name)
    {
        slot = default;
        mean = "";
        name = "";
        var dataAtom = item.FindChild("data");
        if (item.FindChild("mean")?.Data is not { } meanData || item.FindChild("name")?.Data is not { } nameData || dataAtom?.Data is null)
            return false;

        // mean and name atoms have 4-byte version/flags prefix
        mean = ReadFreeformText(meanData);
        name = ReadFreeformText(nameData);
        var value = ReadFreeformDataValue(dataAtom.Data);
        if (string.IsNullOrEmpty(name) || string.IsNullOrEmpty(value))
            return false;

        if (!string.Equals(mean, "com.apple.iTunes", StringComparison.OrdinalIgnoreCase))
        {
            slot = new Mp4Slot(mean + ":" + name, IsCustom: true);
            return true;
        }

        var canonicalName = VorbisCommentFields.GetCanonicalName(name);
        var isProperty = canonicalName is VorbisCommentFieldNames.Isrc || TagFieldMapping.TryApplySharedField(name, value, new MediaTagInfo());
        slot = isProperty ? new Mp4Slot(canonicalName, IsCustom: false) : new Mp4Slot(name, IsCustom: true);
        return true;
    }

    private static void ApplyFreeformValue(Mp4Slot slot, string value, MediaTagInfo tags)
    {
        if (slot.IsCustom)
            tags.CustomFields.TryAdd(slot.Name, value);
        else if (slot.Name is VorbisCommentFieldNames.Isrc)
            tags.Isrc = value;
        else
            _ = TagFieldMapping.TryApplySharedField(slot.Name, value, tags);
    }

    /// <summary>Reads a big-endian unsigned integer of 1, 2, 4 or 8 bytes, the sizes iTunes uses for integer items.</summary>
    private static bool TryReadInteger(ReadOnlySpan<byte> data, out ulong value)
    {
        value = data.Length switch
        {
            1 => data[0],
            2 => BinaryPrimitives.ReadUInt16BigEndian(data),
            4 => BinaryPrimitives.ReadUInt32BigEndian(data),
            8 => BinaryPrimitives.ReadUInt64BigEndian(data),
            _ => ulong.MaxValue,
        };

        return data.Length is 1 or 2 or 4 or 8;
    }

    /// <summary>Reads the text of a data atom. An empty text is the same as a missing one, as the writer does not write it.</summary>
    private static string? ReadTextValue(byte[] atomData) => ReadFreeformDataValue(atomData) is { Length: > 0 } text ? text : null;

    private static string ReadFreeformText(byte[] atomData)
    {
        if (atomData.Length <= 4)
            return "";

        return TrimTrailingNullCharacters(Encoding.UTF8.GetString(atomData.AsSpan(4)));
    }

    private static string ReadFreeformDataValue(byte[] atomData)
    {
        if (atomData.Length < 8)
            return "";

        var typeIndicator = BinaryPrimitives.ReadUInt32BigEndian(atomData);
        var valueData = atomData.AsSpan(8);
        var text = typeIndicator switch
        {
            2 => Encoding.BigEndianUnicode.GetString(valueData),
            _ => Encoding.UTF8.GetString(valueData),
        };

        if (typeIndicator == 2)
            text = text.TrimStart('\uFEFF');

        return TrimTrailingNullCharacters(text);
    }

    private static string TrimTrailingNullCharacters(string value) => value.TrimEnd('\0');
}
