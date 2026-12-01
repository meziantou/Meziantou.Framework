using System.Buffers.Binary;
using Meziantou.Framework.MediaTags.Internals;

namespace Meziantou.Framework.MediaTags.Formats.VorbisComment;

internal static class VorbisCommentWriter
{
    private const string VendorString = "Meziantou.Framework.MediaTags";

    /// <summary>
    /// Checks that the tags can be stored as Vorbis Comments.
    /// </summary>
    /// <remarks>
    /// A comment is "NAME=value", and the name ends at the first '='. A custom field name holding one would read
    /// back as another field, with the rest of the name in its value. The specification restricts the other characters of a
    /// name to ASCII 0x20 through 0x7D.
    /// </remarks>
    public static bool TryValidate(MediaTagInfo tags, [NotNullWhen(false)] out string? errorMessage)
    {
        foreach (var key in tags.CustomFields.Keys)
        {
            if (key.AsSpan().ContainsAnyExceptInRange(' ', '}') || key.Contains('=', StringComparison.Ordinal))
            {
                errorMessage = $"The custom field name '{key}' is not a valid Vorbis comment name: a name has ASCII characters from 0x20 to 0x7D, except '='.";
                return false;
            }
        }

        errorMessage = null;
        return true;
    }

    /// <summary>
    /// Gets the vendor string of the comments of the file, or <see langword="null"/> when there is none. It identifies the encoder of
    /// the audio, which a write does not change.
    /// </summary>
    public static byte[]? ReadVendor(ReadOnlySpan<byte> data)
    {
        if (data.Length < 4)
            return null;

        var length = BinaryPrimitives.ReadUInt32LittleEndian(data);
        return length <= (uint)(data.Length - 4) ? data.Slice(4, (int)length).ToArray() : null;
    }

    public static byte[] Build(MediaTagInfo tags, bool includePictures = true, byte[]? vendor = null)
    {
        var comments = new List<string>();

        AddField(comments, VorbisCommentFieldNames.Title, tags.Title);
        AddField(comments, VorbisCommentFieldNames.Artist, tags.Artist);
        AddField(comments, VorbisCommentFieldNames.Album, tags.Album);
        AddField(comments, VorbisCommentFieldNames.AlbumArtist, tags.AlbumArtist);
        AddField(comments, VorbisCommentFieldNames.Genre, tags.Genre);

        AddField(comments, VorbisCommentFieldNames.Date, RecordingDate.Format(tags, RecordingDateSource.VorbisComment));

        if (tags.TrackNumber is not null)
            AddField(comments, VorbisCommentFieldNames.TrackNumber, tags.TrackNumber.Value.ToString(CultureInfo.InvariantCulture));
        if (tags.TrackTotal is not null)
            AddField(comments, VorbisCommentFieldNames.TrackTotal, tags.TrackTotal.Value.ToString(CultureInfo.InvariantCulture));
        if (tags.DiscNumber is not null)
            AddField(comments, VorbisCommentFieldNames.DiscNumber, tags.DiscNumber.Value.ToString(CultureInfo.InvariantCulture));
        if (tags.DiscTotal is not null)
            AddField(comments, VorbisCommentFieldNames.DiscTotal, tags.DiscTotal.Value.ToString(CultureInfo.InvariantCulture));

        AddField(comments, VorbisCommentFieldNames.Comment, tags.Comment);
        AddField(comments, VorbisCommentFieldNames.Lyrics, tags.Lyrics);
        AddField(comments, VorbisCommentFieldNames.Isrc, tags.Isrc);
        AddField(comments, VorbisCommentFieldNames.Composer, tags.Composer);
        AddField(comments, VorbisCommentFieldNames.Conductor, tags.Conductor);
        AddField(comments, VorbisCommentFieldNames.Copyright, tags.Copyright);

        if (tags.Bpm is not null)
            AddField(comments, VorbisCommentFieldNames.Bpm, tags.Bpm.Value.ToString(CultureInfo.InvariantCulture));
        if (tags.IsCompilation is not null)
            AddField(comments, VorbisCommentFieldNames.Compilation, tags.IsCompilation.Value ? "1" : "0");

        // ReplayGain and MusicBrainz use the names and formats shared with the other key/value formats.
        foreach (var (key, value) in TagFieldMapping.EnumerateReplayGainFields(tags))
        {
            AddField(comments, key, value);
        }

        foreach (var (key, value) in TagFieldMapping.EnumerateMusicBrainzFields(tags, useVorbisNames: true))
        {
            AddField(comments, key, value);
        }

        // Custom fields
        foreach (var (key, value) in tags.CustomFields)
        {
            AddField(comments, key, value);
        }

        // The reader keeps the first value of a field, so the repeated ones must come after it. A field the caller changed or
        // removed replaces all of its values.
        foreach (var comment in tags.RepeatedVorbisComments ?? [])
        {
            if (comment.FieldValue is not null && comment.FieldValue == VorbisCommentFields.GetValue(tags, comment.Field))
                AddField(comments, comment.Name, comment.Value);
        }

        // Pictures as METADATA_BLOCK_PICTURE (for OGG; FLAC uses native PICTURE blocks)
        if (includePictures)
        {
            foreach (var picture in tags.Pictures)
            {
                var pictureBlock = Flac.FlacPictureBlock.Build(picture);
                AddField(comments, VorbisCommentFieldNames.MetadataBlockPicture, Convert.ToBase64String(pictureBlock));
            }
        }

        return Serialize(comments, vendor ?? Encoding.UTF8.GetBytes(VendorString));
    }

    private static byte[] Serialize(List<string> comments, byte[] vendorBytes)
    {
        // Calculate total size
        var size = 4 + vendorBytes.Length + 4;
        foreach (var comment in comments)
        {
            size += 4 + Encoding.UTF8.GetByteCount(comment);
        }

        var result = new byte[size];
        var offset = 0;

        // Vendor string
        BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(offset), (uint)vendorBytes.Length);
        offset += 4;
        vendorBytes.CopyTo(result, offset);
        offset += vendorBytes.Length;

        // Comment count
        BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(offset), (uint)comments.Count);
        offset += 4;

        // Comments
        foreach (var comment in comments)
        {
            var bytes = Encoding.UTF8.GetBytes(comment);
            BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(offset), (uint)bytes.Length);
            offset += 4;
            bytes.CopyTo(result, offset);
            offset += bytes.Length;
        }

        return result;
    }

    private static void AddField(List<string> comments, string fieldName, string? value)
    {
        if (value is not null)
            comments.Add(fieldName + "=" + value);
    }
}
