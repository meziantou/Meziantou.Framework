using System.Buffers;
using System.Buffers.Binary;
using Meziantou.Framework.MediaTags.Internals;

namespace Meziantou.Framework.MediaTags.Formats.VorbisComment;

internal static class VorbisCommentReader
{
    /// <summary>
    /// Parses Vorbis Comments from a span of bytes.
    /// Format: vendor string length (LE uint32) + vendor string + comment count (LE uint32) + comments
    /// Each comment: length (LE uint32) + "FIELD=value" UTF-8 string
    /// </summary>
    /// <param name="data">The comments.</param>
    /// <param name="tags">The tags to fill.</param>
    /// <param name="isOpus">Whether they are the comments of an Opus file, whose gains are the R128 ones.</param>
    public static bool TryParse(ReadOnlySpan<byte> data, MediaTagInfo tags, bool isOpus = false)
    {
        if (!TryParseBlock(data, tags, isOpus))
            return false;

        SetRepeatedCommentValues(tags);
        return true;
    }

    /// <summary>Sets the values the fields of the repeated comments have, once all the comments of the file are read.</summary>
    /// <param name="tags">The tags of the file.</param>
    public static void SetRepeatedCommentValues(MediaTagInfo tags)
    {
        if (tags.RepeatedVorbisComments is { } repeatedComments)
        {
            for (var i = 0; i < repeatedComments.Count; i++)
            {
                repeatedComments[i] = repeatedComments[i] with { FieldValue = VorbisCommentFields.GetValue(tags, repeatedComments[i].Field) };
            }
        }
    }

    /// <summary>
    /// Parses one of the Vorbis Comments of a file that can have several ones. A later comment can complete a field, so the
    /// caller calls <see cref="SetRepeatedCommentValues"/> after the last one.
    /// </summary>
    /// <param name="data">The comments.</param>
    /// <param name="tags">The tags to fill.</param>
    /// <param name="isOpus">Whether they are the comments of an Opus file, whose gains are the R128 ones.</param>
    public static bool TryParseBlock(ReadOnlySpan<byte> data, MediaTagInfo tags, bool isOpus = false)
    {
        if (data.Length < 4)
            return false;

        var offset = 0;

        // Vendor string. Lengths are unsigned 32-bit values, so they are compared as such: cast to int, a large
        // one turns negative and passes the bounds check.
        var vendorLength = BinaryPrimitives.ReadUInt32LittleEndian(data[offset..]);
        offset += 4;
        if (vendorLength > (uint)(data.Length - offset))
            return false;
        offset += (int)vendorLength; // Skip vendor string

        // Comment count
        if (offset + 4 > data.Length)
            return false;
        var commentCount = BinaryPrimitives.ReadUInt32LittleEndian(data[offset..]);
        offset += 4;

        List<(string FieldName, string CanonicalName, string Value)>? fallbackComments = null;
        for (var i = 0u; i < commentCount; i++)
        {
            if (offset + 4 > data.Length)
                break;

            var commentLength = BinaryPrimitives.ReadUInt32LittleEndian(data[offset..]);
            offset += 4;

            if (commentLength > (uint)(data.Length - offset))
                break;

            var comment = data.Slice(offset, (int)commentLength);
            offset += (int)commentLength;

            // An invalid UTF-8 sequence never includes an ASCII byte, so the comment can be split before it is decoded.
            var separatorIndex = comment.IndexOf((byte)'=');
            if (separatorIndex < 0)
                continue;

            var fieldName = Encoding.UTF8.GetString(comment[..separatorIndex]);
            var canonicalName = VorbisCommentFields.GetCanonicalName(fieldName);
            var value = comment[(separatorIndex + 1)..];
            if (canonicalName is VorbisCommentFieldNames.MetadataBlockPicture)
            {
                // A picture can be large, so its value is not decoded to a string.
                TryParseMetadataBlockPicture(value, tags);
            }
            else if (VorbisCommentFields.IsFallbackName(fieldName) || (isOpus && canonicalName is VorbisCommentFieldNames.ReplayGainTrackGain or VorbisCommentFieldNames.ReplayGainAlbumGain))
            {
                fallbackComments ??= [];
                fallbackComments.Add((fieldName, canonicalName, Encoding.UTF8.GetString(value)));
            }
            else
            {
                ProcessField(fieldName, canonicalName, Encoding.UTF8.GetString(value), isOpus, tags);
            }
        }

        // The main names win, even when they come later in the file.
        foreach (var (fieldName, canonicalName, value) in fallbackComments ?? [])
        {
            ProcessField(fieldName, canonicalName, value, isOpus, tags);
        }

        return true;
    }

    private static void ProcessField(string fieldName, string name, string value, bool isOpus, MediaTagInfo tags)
    {
        // The first value of a field wins. The next ones are kept aside for the writer.
        switch (name)
        {
            case VorbisCommentFieldNames.Title when tags.Title is null:
                tags.Title = value;
                break;

            case VorbisCommentFieldNames.Artist when tags.Artist is null:
                tags.Artist = value;
                break;

            case VorbisCommentFieldNames.Album when tags.Album is null:
                tags.Album = value;
                break;

            case VorbisCommentFieldNames.AlbumArtist when tags.AlbumArtist is null:
                tags.AlbumArtist = value;
                break;

            case VorbisCommentFieldNames.Genre when tags.Genre is null:
                tags.Genre = value;
                break;

            case VorbisCommentFieldNames.Comment when tags.Comment is null:
                tags.Comment = value;
                break;

            case VorbisCommentFieldNames.Lyrics when tags.Lyrics is null:
                tags.Lyrics = value;
                break;

            case VorbisCommentFieldNames.Isrc when tags.Isrc is null:
                tags.Isrc = value;
                break;

            case VorbisCommentFieldNames.Composer when tags.Composer is null:
                tags.Composer = value;
                break;

            case VorbisCommentFieldNames.Conductor when tags.Conductor is null:
                tags.Conductor = value;
                break;

            case VorbisCommentFieldNames.Copyright when tags.Copyright is null:
                tags.Copyright = value;
                break;

            case VorbisCommentFieldNames.MusicBrainzTrackId when tags.MusicBrainzTrackId is null:
                tags.MusicBrainzTrackId = value;
                break;

            case VorbisCommentFieldNames.MusicBrainzArtistId when tags.MusicBrainzArtistId is null:
                tags.MusicBrainzArtistId = value;
                break;

            case VorbisCommentFieldNames.MusicBrainzAlbumId when tags.MusicBrainzAlbumId is null:
                tags.MusicBrainzAlbumId = value;
                break;

            case VorbisCommentFieldNames.MusicBrainzReleaseGroupId when tags.MusicBrainzReleaseGroupId is null:
                tags.MusicBrainzReleaseGroupId = value;
                break;

            // A value that does not parse is kept as a custom field. Dropping it would delete it from the file on the
            // next write, since the writer rebuilds the comment from MediaTagInfo.
            case VorbisCommentFieldNames.Date:
                if (!RecordingDate.TryParseYear(value, out _))
                    AddCustomField(fieldName, value, tags);
                else if (tags.Year is null)
                    _ = RecordingDate.TryApply(tags, value, RecordingDateSource.VorbisComment);
                else
                    AddRepeatedComment(fieldName, value, name, tags);

                break;

            case VorbisCommentFieldNames.TrackNumber:
            case VorbisCommentFieldNames.TrackTotal:
            {
                if (!TryParseNumbers(value, isTotal: name is VorbisCommentFieldNames.TrackTotal, out var number, out var total))
                {
                    AddCustomField(fieldName, value, tags);
                    break;
                }

                var isRepeated = IsRepeatedPosition(name, number, total, tags.TrackNumber, tags.TrackTotal, tags);
                tags.TrackNumber ??= number;
                tags.TrackTotal ??= total;
                if (isRepeated)
                    AddRepeatedComment(fieldName, value, name, tags);

                break;
            }

            case VorbisCommentFieldNames.DiscNumber:
            case VorbisCommentFieldNames.DiscTotal:
            {
                if (!TryParseNumbers(value, isTotal: name is VorbisCommentFieldNames.DiscTotal, out var number, out var total))
                {
                    AddCustomField(fieldName, value, tags);
                    break;
                }

                var isRepeated = IsRepeatedPosition(name, number, total, tags.DiscNumber, tags.DiscTotal, tags);
                tags.DiscNumber ??= number;
                tags.DiscTotal ??= total;
                if (isRepeated)
                    AddRepeatedComment(fieldName, value, name, tags);

                break;
            }

            case VorbisCommentFieldNames.Bpm:
                if (!int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var bpm))
                    AddCustomField(fieldName, value, tags);
                else if (tags.Bpm is null)
                    tags.Bpm = bpm;
                else
                    AddRepeatedComment(fieldName, value, name, tags);

                break;

            case VorbisCommentFieldNames.Compilation when tags.IsCompilation is null:
                if (value is "1" || string.Equals(value, "true", StringComparison.OrdinalIgnoreCase) || string.Equals(value, "yes", StringComparison.OrdinalIgnoreCase))
                    tags.IsCompilation = true;
                else if (value is "0" || string.Equals(value, "false", StringComparison.OrdinalIgnoreCase) || string.Equals(value, "no", StringComparison.OrdinalIgnoreCase))
                    tags.IsCompilation = false;
                else
                    AddCustomField(fieldName, value, tags);

                break;

            case VorbisCommentFieldNames.R128TrackGain or VorbisCommentFieldNames.R128AlbumGain when isOpus:
                ProcessOpusGain(fieldName, value, isAlbum: name is VorbisCommentFieldNames.R128AlbumGain, R128Gain.TryParse(value, out var r128Gain) ? r128Gain : null, tags);
                break;

            case VorbisCommentFieldNames.ReplayGainTrackGain or VorbisCommentFieldNames.ReplayGainAlbumGain when isOpus:
                ProcessOpusGain(fieldName, value, isAlbum: name is VorbisCommentFieldNames.ReplayGainAlbumGain, TagFieldMapping.TryParseGain(value, out var replayGain) ? replayGain : null, tags);
                break;

            case VorbisCommentFieldNames.ReplayGainTrackGain:
            case VorbisCommentFieldNames.ReplayGainAlbumGain:
                ProcessReplayGain(fieldName, name, value, TagFieldMapping.TryParseGain(value, out _), tags);
                break;

            case VorbisCommentFieldNames.ReplayGainTrackPeak:
            case VorbisCommentFieldNames.ReplayGainAlbumPeak:
                ProcessReplayGain(fieldName, name, value, TagFieldMapping.TryParsePeak(value, out _), tags);
                break;

            default:
                if (VorbisCommentFields.GetValue(tags, new VorbisField(name, IsCustom: false)) is not null)
                    AddRepeatedComment(fieldName, value, name, tags);
                else
                    AddCustomField(fieldName, value, tags);

                break;
        }
    }

    private static void ProcessReplayGain(string fieldName, string name, string value, bool isValid, MediaTagInfo tags)
    {
        if (!isValid)
            AddCustomField(fieldName, value, tags);
        else if (VorbisCommentFields.GetValue(tags, new VorbisField(name, IsCustom: false)) is null)
            _ = TagFieldMapping.TryApplySharedField(name, value, tags);
        else
            AddRepeatedComment(fieldName, value, name, tags);
    }

    private static void ProcessOpusGain(string fieldName, string value, bool isAlbum, double? gain, MediaTagInfo tags)
    {
        if (gain is null)
        {
            AddCustomField(fieldName, value, tags);
            return;
        }

        // The writer writes one comment per gain, so the other ones are not kept.
        var replayGain = tags.ReplayGain ?? default;
        tags.ReplayGain = isAlbum
            ? replayGain with { AlbumGain = replayGain.AlbumGain ?? gain }
            : replayGain with { TrackGain = replayGain.TrackGain ?? gain };
    }

    private static bool TryParseNumbers(string value, bool isTotal, out int? number, out int? total)
    {
        // Some taggers store the total in the same field as the number, as "3/12".
        if (!isTotal)
            return TagFieldMapping.TryParseNumberPair(value, out number, out total);

        number = null;
        total = int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var parsedTotal) ? parsedTotal : null;
        return total is not null;
    }

    /// <summary>
    /// Gets whether a track or disc comment must be written in addition to the ones of the properties: it has another value than them, or it
    /// repeats a comment with the same name.
    /// </summary>
    private static bool IsRepeatedPosition(string name, int? number, int? total, int? currentNumber, int? currentTotal, MediaTagInfo tags)
    {
        var hasNewValue = (number is not null && currentNumber is null) || (total is not null && currentTotal is null);
        var hasOtherValue = (number is not null && currentNumber is not null && number != currentNumber) || (total is not null && currentTotal is not null && total != currentTotal);

        // TRACKNUMBER=3/12 then TRACKTOTAL=12 repeats nothing: the writer stores the number and the total in these two comments. It stores
        // TRACKNUMBER=/12 as a total, so this comment does not count as a first TRACKNUMBER.
        var isNameRead = tags.ReadVorbisPositionNames?.Contains(name) is true;
        if (number is not null || name is VorbisCommentFieldNames.TrackTotal or VorbisCommentFieldNames.DiscTotal)
        {
            tags.ReadVorbisPositionNames ??= new HashSet<string>(StringComparer.Ordinal);
            tags.ReadVorbisPositionNames.Add(name);
        }

        return hasOtherValue || (isNameRead && !hasNewValue);
    }

    private static void AddCustomField(string fieldName, string value, MediaTagInfo tags)
    {
        if (!tags.CustomFields.TryAdd(fieldName, value))
            AddRepeatedComment(new VorbisRepeatedComment(fieldName, value, new VorbisField(fieldName, IsCustom: true), FieldValue: null), tags);
    }

    private static void AddRepeatedComment(string fieldName, string value, string canonicalName, MediaTagInfo tags)
        => AddRepeatedComment(new VorbisRepeatedComment(fieldName, value, new VorbisField(canonicalName, IsCustom: false), FieldValue: null), tags);

    private static void AddRepeatedComment(VorbisRepeatedComment comment, MediaTagInfo tags)
    {
        tags.RepeatedVorbisComments ??= [];
        tags.RepeatedVorbisComments.Add(comment);
    }

    private static void TryParseMetadataBlockPicture(ReadOnlySpan<byte> base64Value, MediaTagInfo tags)
    {
        char[]? chars = null;
        byte[]? data = null;
        try
        {
            // UTF-8 never decodes to more characters than it has bytes, and 4 characters encode at most 3 bytes.
            chars = ArrayPool<char>.Shared.Rent(base64Value.Length);
            data = ArrayPool<byte>.Shared.Rent(base64Value.Length);

            var base64 = chars.AsSpan(0, Encoding.UTF8.GetChars(base64Value, chars));
            ClearUnusedBits(base64);
            if (Convert.TryFromBase64Chars(base64, data, out var dataLength))
            {
                Flac.FlacPictureBlock.TryParse(data.AsSpan(0, dataLength), tags);
            }
        }
        finally
        {
            if (chars is not null)
            {
                ArrayPool<char>.Shared.Return(chars);
            }

            if (data is not null)
            {
                ArrayPool<byte>.Shared.Return(data);
            }
        }
    }

    /// <summary>Clears the bits of the last character before the padding that are not part of the data.</summary>
    /// <remarks>
    /// An encoder should write them as zero, but the data does not depend on them. <see cref="Convert"/> ignores them on .NET 10,
    /// and rejects the value when they are not zero on .NET 11.
    /// </remarks>
    private static void ClearUnusedBits(Span<char> base64)
    {
        const string Alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789+/";

        var paddingLength = 0;
        for (var i = base64.Length - 1; i >= 0; i--)
        {
            // The white spaces that Convert ignores
            if (base64[i] is ' ' or '\t' or '\r' or '\n')
                continue;

            if (base64[i] is '=')
            {
                paddingLength++;
                continue;
            }

            var value = Alphabet.IndexOf(base64[i], StringComparison.Ordinal);
            if (value >= 0 && (paddingLength is 1 or 2))
            {
                base64[i] = Alphabet[value & (paddingLength is 1 ? 0b111100 : 0b110000)];
            }

            return;
        }
    }
}
