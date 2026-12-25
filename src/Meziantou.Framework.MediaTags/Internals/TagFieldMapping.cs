namespace Meziantou.Framework.MediaTags.Internals;

/// <summary>
/// The ReplayGain and MusicBrainz fields shared by every key/value tag format (Vorbis Comments, ID3v2 TXXX
/// frames and MP4 freeform atoms).
/// </summary>
/// <remarks>
/// These used to be matched, parsed and formatted independently in each reader and writer, and the copies had
/// drifted apart. Every format now goes through this type so a parsing fix applies to all of them.
/// </remarks>
internal static class TagFieldMapping
{
    public const string ReplayGainTrackGain = "REPLAYGAIN_TRACK_GAIN";
    public const string ReplayGainTrackPeak = "REPLAYGAIN_TRACK_PEAK";
    public const string ReplayGainAlbumGain = "REPLAYGAIN_ALBUM_GAIN";
    public const string ReplayGainAlbumPeak = "REPLAYGAIN_ALBUM_PEAK";

    // Vorbis Comments spell the MusicBrainz identifiers differently from ID3v2 and MP4, which share the
    // iTunes spelling. Both spellings are accepted on read so a tag written by any tool is understood.
    public const string MusicBrainzTrackIdVorbis = "MUSICBRAINZ_TRACKID";
    public const string MusicBrainzArtistIdVorbis = "MUSICBRAINZ_ARTISTID";
    public const string MusicBrainzAlbumIdVorbis = "MUSICBRAINZ_ALBUMID";
    public const string MusicBrainzReleaseGroupIdVorbis = "MUSICBRAINZ_RELEASEGROUPID";

    public const string MusicBrainzTrackIdItunes = "MusicBrainz Track Id";
    public const string MusicBrainzArtistIdItunes = "MusicBrainz Artist Id";
    public const string MusicBrainzAlbumIdItunes = "MusicBrainz Album Id";
    public const string MusicBrainzReleaseGroupIdItunes = "MusicBrainz Release Group Id";

    /// <summary>
    /// Applies a field that every key/value format stores under the same name.
    /// </summary>
    /// <returns><see langword="false"/> when the name is not one of them, or the value cannot be parsed, so the caller can store it as a custom field.</returns>
    public static bool TryApplySharedField(string fieldName, string value, MediaTagInfo tags)
    {
        if (Matches(fieldName, ReplayGainTrackGain))
        {
            if (!TryParseGain(value, out var gain))
                return false;

            tags.ReplayGain = (tags.ReplayGain ?? default) with { TrackGain = gain };
            return true;
        }

        if (Matches(fieldName, ReplayGainTrackPeak))
        {
            if (!TryParsePeak(value, out var peak))
                return false;

            tags.ReplayGain = (tags.ReplayGain ?? default) with { TrackPeak = peak };
            return true;
        }

        if (Matches(fieldName, ReplayGainAlbumGain))
        {
            if (!TryParseGain(value, out var gain))
                return false;

            tags.ReplayGain = (tags.ReplayGain ?? default) with { AlbumGain = gain };
            return true;
        }

        if (Matches(fieldName, ReplayGainAlbumPeak))
        {
            if (!TryParsePeak(value, out var peak))
                return false;

            tags.ReplayGain = (tags.ReplayGain ?? default) with { AlbumPeak = peak };
            return true;
        }

        if (Matches(fieldName, MusicBrainzTrackIdVorbis) || Matches(fieldName, MusicBrainzTrackIdItunes))
        {
            tags.MusicBrainzTrackId ??= value;
            return true;
        }

        if (Matches(fieldName, MusicBrainzArtistIdVorbis) || Matches(fieldName, MusicBrainzArtistIdItunes))
        {
            tags.MusicBrainzArtistId ??= value;
            return true;
        }

        if (Matches(fieldName, MusicBrainzAlbumIdVorbis) || Matches(fieldName, MusicBrainzAlbumIdItunes))
        {
            tags.MusicBrainzAlbumId ??= value;
            return true;
        }

        if (Matches(fieldName, MusicBrainzReleaseGroupIdVorbis) || Matches(fieldName, MusicBrainzReleaseGroupIdItunes))
        {
            tags.MusicBrainzReleaseGroupId ??= value;
            return true;
        }

        return false;
    }

    /// <summary>Applies a field like <see cref="TryApplySharedField"/>, from a text that can hold several values separated by a null character.</summary>
    public static bool TryApplySharedText(string fieldName, string text, MediaTagInfo tags)
    {
        var value = NullSeparatedValues.GetFirst(text);
        if (!TryApplySharedField(fieldName, value, tags))
            return false;

        if (GetMusicBrainzProperty(fieldName) is { } name)
            _ = NullSeparatedValues.Read(tags, name, GetMusicBrainzValue(name, tags), text);

        return true;
    }

    /// <summary>Gets the texts of the MusicBrainz identifiers to write, with all their values.</summary>
    public static IEnumerable<KeyValuePair<string, string>> EnumerateMusicBrainzTexts(MediaTagInfo tags, bool useVorbisNames)
    {
        foreach (var (key, value) in EnumerateMusicBrainzFields(tags, useVorbisNames))
        {
            yield return new KeyValuePair<string, string>(key, GetMusicBrainzProperty(key) is { } name ? NullSeparatedValues.Format(tags, name, value) : value);
        }
    }

    /// <summary>Gets the name of the property that a Vorbis or iTunes name of a MusicBrainz identifier is read into, or <see langword="null"/> for another field.</summary>
    public static string? GetMusicBrainzProperty(string fieldName)
    {
        if (Matches(fieldName, MusicBrainzTrackIdVorbis) || Matches(fieldName, MusicBrainzTrackIdItunes))
            return nameof(MediaTagInfo.MusicBrainzTrackId);

        if (Matches(fieldName, MusicBrainzArtistIdVorbis) || Matches(fieldName, MusicBrainzArtistIdItunes))
            return nameof(MediaTagInfo.MusicBrainzArtistId);

        if (Matches(fieldName, MusicBrainzAlbumIdVorbis) || Matches(fieldName, MusicBrainzAlbumIdItunes))
            return nameof(MediaTagInfo.MusicBrainzAlbumId);

        if (Matches(fieldName, MusicBrainzReleaseGroupIdVorbis) || Matches(fieldName, MusicBrainzReleaseGroupIdItunes))
            return nameof(MediaTagInfo.MusicBrainzReleaseGroupId);

        return null;
    }

    private static string? GetMusicBrainzValue(string propertyName, MediaTagInfo tags) => propertyName switch
    {
        nameof(MediaTagInfo.MusicBrainzTrackId) => tags.MusicBrainzTrackId,
        nameof(MediaTagInfo.MusicBrainzArtistId) => tags.MusicBrainzArtistId,
        nameof(MediaTagInfo.MusicBrainzAlbumId) => tags.MusicBrainzAlbumId,
        _ => tags.MusicBrainzReleaseGroupId,
    };

    /// <summary>
    /// Yields the ReplayGain fields to write, using the names and formats every format shares.
    /// </summary>
    public static IEnumerable<KeyValuePair<string, string>> EnumerateReplayGainFields(MediaTagInfo tags)
    {
        if (tags.ReplayGain is not { } replayGain)
            yield break;

        if (replayGain.TrackGain is { } trackGain)
            yield return new KeyValuePair<string, string>(ReplayGainTrackGain, FormatGain(trackGain));

        if (replayGain.TrackPeak is { } trackPeak)
            yield return new KeyValuePair<string, string>(ReplayGainTrackPeak, FormatPeak(trackPeak));

        if (replayGain.AlbumGain is { } albumGain)
            yield return new KeyValuePair<string, string>(ReplayGainAlbumGain, FormatGain(albumGain));

        if (replayGain.AlbumPeak is { } albumPeak)
            yield return new KeyValuePair<string, string>(ReplayGainAlbumPeak, FormatPeak(albumPeak));
    }

    /// <summary>
    /// Yields the MusicBrainz identifiers to write, under the names the given format uses.
    /// </summary>
    public static IEnumerable<KeyValuePair<string, string>> EnumerateMusicBrainzFields(MediaTagInfo tags, bool useVorbisNames)
    {
        if (tags.MusicBrainzTrackId is { } trackId)
            yield return new KeyValuePair<string, string>(useVorbisNames ? MusicBrainzTrackIdVorbis : MusicBrainzTrackIdItunes, trackId);

        if (tags.MusicBrainzArtistId is { } artistId)
            yield return new KeyValuePair<string, string>(useVorbisNames ? MusicBrainzArtistIdVorbis : MusicBrainzArtistIdItunes, artistId);

        if (tags.MusicBrainzAlbumId is { } albumId)
            yield return new KeyValuePair<string, string>(useVorbisNames ? MusicBrainzAlbumIdVorbis : MusicBrainzAlbumIdItunes, albumId);

        if (tags.MusicBrainzReleaseGroupId is { } releaseGroupId)
            yield return new KeyValuePair<string, string>(useVorbisNames ? MusicBrainzReleaseGroupIdVorbis : MusicBrainzReleaseGroupIdItunes, releaseGroupId);
    }

    /// <summary>
    /// Parses a <c>number</c>, <c>number/total</c> or <c>/total</c> value, as used for track and disc numbers.
    /// </summary>
    /// <returns>
    /// <see langword="true"/> when the whole value is well-formed. The parts that could be parsed are returned
    /// either way, so a lenient caller can still use them.
    /// </returns>
    public static bool TryParseNumberPair(string value, out int? number, out int? total)
    {
        number = null;
        total = null;

        var span = value.AsSpan().Trim();
        var slashIndex = span.IndexOf('/');
        var numberPart = (slashIndex >= 0 ? span[..slashIndex] : span).Trim();
        var totalPart = slashIndex >= 0 ? span[(slashIndex + 1)..].Trim() : [];

        var isValid = numberPart.Length > 0 || totalPart.Length > 0;
        if (numberPart.Length > 0)
        {
            if (int.TryParse(numberPart, NumberStyles.None, CultureInfo.InvariantCulture, out var parsedNumber))
            {
                number = parsedNumber;
            }
            else
            {
                isValid = false;
            }
        }

        if (totalPart.Length > 0)
        {
            if (int.TryParse(totalPart, NumberStyles.None, CultureInfo.InvariantCulture, out var parsedTotal))
            {
                total = parsedTotal;
            }
            else
            {
                isValid = false;
            }
        }

        return isValid;
    }

    /// <summary>
    /// Formats a "number/total" value, as ID3v2 and APEv2 store track and disc numbers. Returns <see langword="null"/> when
    /// neither part is set.
    /// </summary>
    public static string? FormatNumberPair(int? number, int? total)
    {
        if (number is null && total is null)
            return null;

        if (total is null)
            return number!.Value.ToString(CultureInfo.InvariantCulture);

        // "0/total" is how the format expresses a known total with an unknown position.
        var numberPart = (number ?? 0).ToString(CultureInfo.InvariantCulture);
        return numberPart + "/" + total.Value.ToString(CultureInfo.InvariantCulture);
    }

    /// <summary>
    /// Gets the position part of a "number/total" value. "0/total" is how <see cref="FormatNumberPair"/> stores a known total
    /// with an unknown position, so reading it as position 0 would invent a value on every read-modify-write.
    /// </summary>
    public static int? GetPosition(int? number, int? total) => number is 0 && total is not null ? null : number;

    public static string FormatGain(double value) => FormatDouble(value, "F2") + " dB";

    public static string FormatPeak(double value) => FormatDouble(value, "F6");

    /// <summary>Formats a value with the usual number of decimals, or more when they are needed to read back the same value.</summary>
    private static string FormatDouble(double value, string format)
    {
        var text = value.ToString(format, CultureInfo.InvariantCulture);
        return double.Parse(text, NumberStyles.Float, CultureInfo.InvariantCulture).Equals(value) ? text : value.ToString("R", CultureInfo.InvariantCulture);
    }

    /// <summary>
    /// Parses a ReplayGain gain value such as <c>-3.21 dB</c>.
    /// </summary>
    public static bool TryParseGain(string value, out double result)
    {
        var trimmed = value.AsSpan().Trim();
        if (trimmed.EndsWith(" dB", StringComparison.OrdinalIgnoreCase))
            trimmed = trimmed[..^3].Trim();

        return TryParseDouble(trimmed, out result);
    }

    /// <summary>
    /// Parses a ReplayGain peak value.
    /// </summary>
    public static bool TryParsePeak(string value, out double result) => TryParseDouble(value.AsSpan().Trim(), out result);

    private static bool TryParseDouble(ReadOnlySpan<char> value, out double result)
    {
        if (double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out result))
            return true;

        // Some taggers write the value with the decimal separator of the machine that produced it.
        if (value.IndexOf(',') < 0)
            return false;

        return double.TryParse(value.ToString().Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out result);
    }

    private static bool Matches(string fieldName, string knownName) => string.Equals(fieldName, knownName, StringComparison.OrdinalIgnoreCase);
}
