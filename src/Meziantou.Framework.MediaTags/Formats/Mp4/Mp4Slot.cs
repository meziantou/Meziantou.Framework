using System.Runtime.InteropServices;
using Meziantou.Framework.MediaTags.Formats.VorbisComment;
using Meziantou.Framework.MediaTags.Internals;

namespace Meziantou.Framework.MediaTags.Formats.Mp4;

/// <summary>The property or the custom field an item is read into.</summary>
/// <param name="Name">The type of the item, the canonical name of a freeform item a property represents, or the key of the custom field.</param>
/// <param name="IsCustom">Whether it is a custom field.</param>
[StructLayout(LayoutKind.Auto)]
internal readonly record struct Mp4Slot(string Name, bool IsCustom)
{
    /// <summary>Gets whether two slots are the same field. The keys of the custom fields are case-insensitive.</summary>
    public bool IsSameField(Mp4Slot other)
        => IsCustom == other.IsCustom && string.Equals(Name, other.Name, IsCustom ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);

    /// <summary>Gets the value of the field, which tells whether the caller changed it since it was read.</summary>
    public string? GetValue(MediaTagInfo tags)
    {
        if (IsCustom)
            return tags.CustomFields.TryGetValue(Name, out var customValue) ? customValue : null;

        return Name switch
        {
            ItunesAtomNames.Title => tags.Title,
            ItunesAtomNames.Artist => tags.Artist,
            ItunesAtomNames.Album => tags.Album,
            ItunesAtomNames.AlbumArtist => tags.AlbumArtist,
            ItunesAtomNames.Genre => tags.Genre,
            ItunesAtomNames.Year => RecordingDate.Format(tags, RecordingDateSource.Mp4),
            ItunesAtomNames.TrackNumber => tags.TrackNumber is null ? null : string.Create(CultureInfo.InvariantCulture, $"{tags.TrackNumber}/{tags.TrackTotal}"),
            ItunesAtomNames.DiscNumber => tags.DiscNumber is null ? null : string.Create(CultureInfo.InvariantCulture, $"{tags.DiscNumber}/{tags.DiscTotal}"),
            ItunesAtomNames.Composer => tags.Composer,
            ItunesAtomNames.Conductor => tags.Conductor,
            ItunesAtomNames.Comment => tags.Comment,
            ItunesAtomNames.Lyrics => tags.Lyrics,
            ItunesAtomNames.Copyright => tags.Copyright,
            ItunesAtomNames.Bpm => tags.Bpm?.ToString(CultureInfo.InvariantCulture),
            ItunesAtomNames.Compilation => tags.IsCompilation switch { null => null, true => "1", false => "0" },
            ItunesAtomNames.MediaKind => tags.MediaKind is { } kind ? ((int)kind).ToString(CultureInfo.InvariantCulture) : null,
            ItunesAtomNames.Description => tags.Description,
            ItunesAtomNames.LongDescription => tags.LongDescription,
            ItunesAtomNames.TvShow => tags.TvShow,
            ItunesAtomNames.TvNetwork => tags.TvNetwork,
            ItunesAtomNames.TvEpisodeId => tags.TvEpisodeId,
            ItunesAtomNames.TvSeason => tags.TvSeason?.ToString(CultureInfo.InvariantCulture),
            ItunesAtomNames.TvEpisode => tags.TvEpisode?.ToString(CultureInfo.InvariantCulture),
            _ => VorbisCommentFields.GetValue(tags, new VorbisField(Name, IsCustom: false)),
        };
    }
}
