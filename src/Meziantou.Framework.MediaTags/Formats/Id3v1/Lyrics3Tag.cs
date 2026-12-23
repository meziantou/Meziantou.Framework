using Meziantou.Framework.MediaTags.Internals;

namespace Meziantou.Framework.MediaTags.Formats.Id3v1;

/// <summary>
/// A Lyrics3 tag: the lyrics that some old applications add before the ID3v1 tag of an MP3 file.
/// </summary>
/// <remarks>
/// See https://id3.org/Lyrics3 and https://id3.org/Lyrics3v2. Both versions start with <c>LYRICSBEGIN</c>. Version 1 ends with
/// <c>LYRICSEND</c>. Version 2 ends with the size of the tag, as 6 digits, then <c>LYRICS200</c>, and is a list of fields: an
/// identifier of 3 characters, the size of the value as 5 digits, and the value.
/// </remarks>
internal static class Lyrics3Tag
{
    private const int Version2SizeLength = 6;
    private const int Version2FieldHeaderLength = 8;

    /// <summary>The most characters of lyrics in a version 1 tag.</summary>
    private const int Version1MaxLyricsLength = 5100;

    private static ReadOnlySpan<byte> StartMarker => "LYRICSBEGIN"u8;
    private static ReadOnlySpan<byte> Version1EndMarker => "LYRICSEND"u8;
    private static ReadOnlySpan<byte> Version2EndMarker => "LYRICS200"u8;

    /// <summary>Locates a tag that ends at <paramref name="end"/>, and that does not start before <paramref name="minStart"/>.</summary>
    public static bool TryLocate(Stream stream, long minStart, long end, out Lyrics3TagLocation location)
    {
        location = default;
        Span<byte> footer = stackalloc byte[Version2SizeLength + 9];
        if (end - footer.Length - StartMarker.Length < minStart)
            return false;

        stream.Position = end - footer.Length;
        if (stream.ReadAtLeast(footer, footer.Length, throwOnEndOfStream: false) < footer.Length)
            return false;

        if (footer.EndsWith(Version2EndMarker))
        {
            // The size covers the start marker and the fields
            if (!int.TryParse(footer[..Version2SizeLength], NumberStyles.None, CultureInfo.InvariantCulture, out var size) || size < StartMarker.Length)
                return false;

            var start = end - footer.Length - size;
            if (start < minStart)
                return false;

            Span<byte> marker = stackalloc byte[StartMarker.Length];
            stream.Position = start;
            if (stream.ReadAtLeast(marker, marker.Length, throwOnEndOfStream: false) < marker.Length || !marker.SequenceEqual(StartMarker))
                return false;

            location = new Lyrics3TagLocation(start, start + StartMarker.Length, size - StartMarker.Length, IsVersion1: false);
            return true;
        }

        if (footer.EndsWith(Version1EndMarker))
        {
            var contentEnd = end - Version1EndMarker.Length;
            var searchStart = Math.Max(minStart, contentEnd - Version1MaxLyricsLength - StartMarker.Length);
            var buffer = new byte[contentEnd - searchStart];
            stream.Position = searchStart;
            if (stream.ReadAtLeast(buffer, buffer.Length, throwOnEndOfStream: false) < buffer.Length)
                return false;

            var index = buffer.AsSpan().LastIndexOf(StartMarker);
            if (index < 0)
                return false;

            var contentStart = index + StartMarker.Length;
            location = new Lyrics3TagLocation(searchStart + index, searchStart + contentStart, buffer.Length - contentStart, IsVersion1: true);
            return true;
        }

        return false;
    }

    /// <summary>Reads the tag into the fields that are not set yet.</summary>
    public static void Read(Stream stream, in Lyrics3TagLocation location, MediaTagInfo tags)
    {
        var data = new byte[location.ContentLength];
        stream.Position = location.ContentStart;
        if (stream.ReadAtLeast(data, data.Length, throwOnEndOfStream: false) < data.Length)
            return;

        if (location.IsVersion1)
        {
            tags.Lyrics ??= ReadText(data);
            return;
        }

        var content = data.AsSpan();
        while (content.Length >= Version2FieldHeaderLength && int.TryParse(content[3..Version2FieldHeaderLength], NumberStyles.None, CultureInfo.InvariantCulture, out var size))
        {
            var id = content[..3];
            content = content[Version2FieldHeaderLength..];
            if (size > content.Length)
                break;

            var value = ReadText(content[..size]);
            content = content[size..];
            if (id.SequenceEqual("LYR"u8))
            {
                tags.Lyrics ??= value;
            }
            else if (id.SequenceEqual("ETT"u8))
            {
                tags.Title ??= value;
            }
            else if (id.SequenceEqual("EAR"u8))
            {
                tags.Artist ??= value;
            }
            else if (id.SequenceEqual("EAL"u8))
            {
                tags.Album ??= value;
            }
            else if (id.SequenceEqual("AUT"u8))
            {
                tags.Composer ??= value;
            }
            else if (id.SequenceEqual("INF"u8))
            {
                tags.Comment ??= value;
            }
        }
    }

    private static string? ReadText(ReadOnlySpan<byte> data)
    {
        var end = data.IndexOf((byte)0);
        var text = Latin1Encoding.GetString(end < 0 ? data : data[..end]);
        return text.Length > 0 ? text : null;
    }
}
