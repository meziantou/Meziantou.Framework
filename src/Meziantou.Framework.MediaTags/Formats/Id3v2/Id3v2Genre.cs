using Meziantou.Framework.MediaTags.Formats.Id3v1;

namespace Meziantou.Framework.MediaTags.Formats.Id3v2;

/// <summary>Reads and writes the content of a genre (TCON) frame.</summary>
/// <remarks>
/// ID3v2.4 separates the genres with a null character, and a genre is a text, the number of an ID3v1 genre, <c>RX</c> (remix) or
/// <c>CR</c> (cover). Before ID3v2.4, these references are in parentheses, and can be followed by a text that refines the
/// last one, as in <c>(51)(39)</c> or <c>(4)Eurodisco</c>. A text that starts with a parenthesis has it doubled. Taggers write
/// references without parentheses in the older tags too, so they are read in every version.
/// </remarks>
internal static class Id3v2Genre
{
    /// <summary>Gets the distinct genres of a frame.</summary>
    public static List<string> Parse(string value, byte encoding, byte majorVersion)
    {
        var genres = new List<string>();
        foreach (var part in value.Split('\0'))
        {
            // Each UTF-16 text of the frame can have its own byte order mark; the first one is already removed.
            var text = encoding == Id3v2TextEncoding.Utf16WithBom ? part.TrimStart('\uFEFF') : part;
            if (majorVersion == 4)
            {
                Add(genres, Resolve(text));
            }
            else
            {
                ParseText(text, genres);
            }
        }

        return genres;
    }

    private static void ParseText(string text, List<string> genres)
    {
        string? reference = null;
        while (text.StartsWith('(', StringComparison.Ordinal) && !text.StartsWith("((", StringComparison.Ordinal))
        {
            var closeIndex = text.IndexOf(')', StringComparison.Ordinal);
            if (closeIndex < 0 || !TryResolve(text.AsSpan(1, closeIndex - 1), out var genre))
                break;

            Add(genres, reference);
            reference = genre;

            // A number that is not an ID3v1 genre is only useful as a text.
            if (genre is null && closeIndex == text.Length - 1)
                break;

            text = text[(closeIndex + 1)..];
        }

        if (text.StartsWith("((", StringComparison.Ordinal))
            text = text[1..];

        Add(genres, text.Length > 0 ? Resolve(text) : reference);
    }

    /// <summary>Gets the content of the ID3v2.4 frame of the given genres.</summary>
    public static string Format(IEnumerable<string> genres)
        => string.Join('\0', genres.SelectMany(genre => genre.Split('\0', StringSplitOptions.RemoveEmptyEntries)));

    /// <summary>
    /// Interprets a genre read from another tag than ID3v2 as the ID3v2.4 frame that replaces it will be, as ID3v2.4 has no
    /// way to write a text that looks like a reference.
    /// </summary>
    public static void Normalize(MediaTagInfo tags)
    {
        if (string.IsNullOrEmpty(tags.Genre))
            return;

        var genres = Parse(tags.Genre, Id3v2TextEncoding.Utf8, majorVersion: 4);
        tags.Genre = genres.Count > 0 ? genres[0] : "";
        if (genres.Count > 1)
            tags.Id3v2Genres = genres;
    }

    private static string Resolve(string text) => TryResolve(text, out var genre) && genre is not null ? genre : text;

    /// <summary>Resolves a reference. The genre is <see langword="null"/> when the reference is a number that is not an ID3v1 genre.</summary>
    private static bool TryResolve(ReadOnlySpan<char> reference, out string? genre)
    {
        switch (reference)
        {
            case "RX":
                genre = "Remix";
                return true;

            case "CR":
                genre = "Cover";
                return true;
        }

        genre = null;
        if (!byte.TryParse(reference, NumberStyles.None, CultureInfo.InvariantCulture, out var index))
            return false;

        genre = Id3v1Genres.GetGenre(index);
        return true;
    }

    private static void Add(List<string> genres, string? genre)
    {
        if (!string.IsNullOrEmpty(genre) && !genres.Contains(genre, StringComparer.Ordinal))
            genres.Add(genre);
    }
}
