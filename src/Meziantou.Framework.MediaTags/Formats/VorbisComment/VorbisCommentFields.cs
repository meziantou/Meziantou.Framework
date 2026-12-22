using Meziantou.Framework.MediaTags.Internals;

namespace Meziantou.Framework.MediaTags.Formats.VorbisComment;

internal static class VorbisCommentFields
{
    /// <summary>Gets the name the writer gives a comment, as several names are read into the same property.</summary>
    public static string GetCanonicalName(string name)
    {
        var upperName = name.ToUpperInvariant();
        return upperName switch
        {
            VorbisCommentFieldNames.Description => VorbisCommentFieldNames.Comment,
            VorbisCommentFieldNames.UnsyncedLyrics => VorbisCommentFieldNames.Lyrics,
            VorbisCommentFieldNames.Year => VorbisCommentFieldNames.Date,
            VorbisCommentFieldNames.TotalTracks => VorbisCommentFieldNames.TrackTotal,
            VorbisCommentFieldNames.TotalDiscs => VorbisCommentFieldNames.DiscTotal,
            "MUSICBRAINZ TRACK ID" => VorbisCommentFieldNames.MusicBrainzTrackId,
            "MUSICBRAINZ ARTIST ID" => VorbisCommentFieldNames.MusicBrainzArtistId,
            "MUSICBRAINZ ALBUM ID" => VorbisCommentFieldNames.MusicBrainzAlbumId,
            "MUSICBRAINZ RELEASE GROUP ID" => VorbisCommentFieldNames.MusicBrainzReleaseGroupId,
            _ => upperName,
        };
    }

    /// <summary>Gets whether a comment is only read into its property when no comment with the main name sets it, wherever they are in the file.</summary>
    public static bool IsFallbackName(string name)
        => string.Equals(name, VorbisCommentFieldNames.Year, StringComparison.OrdinalIgnoreCase)
        || string.Equals(name, VorbisCommentFieldNames.TotalTracks, StringComparison.OrdinalIgnoreCase)
        || string.Equals(name, VorbisCommentFieldNames.TotalDiscs, StringComparison.OrdinalIgnoreCase);

    /// <summary>Gets the value of the field, which tells whether the caller changed it since it was read.</summary>
    public static string? GetValue(MediaTagInfo tags, VorbisField field)
    {
        if (field.IsCustom)
            return tags.CustomFields.TryGetValue(field.Name, out var customValue) ? customValue : null;

        return field.Name switch
        {
            VorbisCommentFieldNames.Title => tags.Title,
            VorbisCommentFieldNames.Artist => tags.Artist,
            VorbisCommentFieldNames.Album => tags.Album,
            VorbisCommentFieldNames.AlbumArtist => tags.AlbumArtist,
            VorbisCommentFieldNames.Genre => tags.Genre,
            VorbisCommentFieldNames.Date => RecordingDate.Format(tags, RecordingDateSource.VorbisComment),

            // One comment can hold both the number and the total, so repeating it can bring back any of them.
            VorbisCommentFieldNames.TrackNumber or VorbisCommentFieldNames.TrackTotal => string.Create(CultureInfo.InvariantCulture, $"{tags.TrackNumber}/{tags.TrackTotal}"),
            VorbisCommentFieldNames.DiscNumber or VorbisCommentFieldNames.DiscTotal => string.Create(CultureInfo.InvariantCulture, $"{tags.DiscNumber}/{tags.DiscTotal}"),
            VorbisCommentFieldNames.Comment => tags.Comment,
            VorbisCommentFieldNames.Lyrics => tags.Lyrics,
            VorbisCommentFieldNames.Isrc => tags.Isrc,
            VorbisCommentFieldNames.Composer => tags.Composer,
            VorbisCommentFieldNames.Conductor => tags.Conductor,
            VorbisCommentFieldNames.Copyright => tags.Copyright,
            VorbisCommentFieldNames.Bpm => tags.Bpm?.ToString(CultureInfo.InvariantCulture),
            VorbisCommentFieldNames.Compilation => tags.IsCompilation switch { null => null, true => "1", false => "0" },
            VorbisCommentFieldNames.ReplayGainTrackGain => tags.ReplayGain?.TrackGain?.ToString("R", CultureInfo.InvariantCulture),
            VorbisCommentFieldNames.ReplayGainTrackPeak => tags.ReplayGain?.TrackPeak?.ToString("R", CultureInfo.InvariantCulture),
            VorbisCommentFieldNames.ReplayGainAlbumGain => tags.ReplayGain?.AlbumGain?.ToString("R", CultureInfo.InvariantCulture),
            VorbisCommentFieldNames.ReplayGainAlbumPeak => tags.ReplayGain?.AlbumPeak?.ToString("R", CultureInfo.InvariantCulture),
            VorbisCommentFieldNames.MusicBrainzTrackId => tags.MusicBrainzTrackId,
            VorbisCommentFieldNames.MusicBrainzArtistId => tags.MusicBrainzArtistId,
            VorbisCommentFieldNames.MusicBrainzAlbumId => tags.MusicBrainzAlbumId,
            VorbisCommentFieldNames.MusicBrainzReleaseGroupId => tags.MusicBrainzReleaseGroupId,
            _ => null,
        };
    }
}
