using Meziantou.Framework.MediaTags.Formats.Id3v1;
using Meziantou.Framework.MediaTags.Internals;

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
    public static List<string> Parse(string value, byte majorVersion)
    {
        var genres = new GenreCollection();
        foreach (var range in value.AsSpan().Split('\0'))
        {
            var text = value.AsSpan(range);
            if (majorVersion == 4)
            {
                genres.Add(Resolve(text));
            }
            else
            {
                ParseText(text, genres);
            }
        }

        return genres.Items;
    }

    private static void ParseText(ReadOnlySpan<char> text, GenreCollection genres)
    {
        string? reference = null;
        while (text.StartsWith('(') && !text.StartsWith("((", StringComparison.Ordinal))
        {
            var closeIndex = text.IndexOf(')');
            if (closeIndex < 0 || !TryResolve(text[1..closeIndex], out var genre))
                break;

            genres.Add(reference);
            reference = genre;

            // A number that is not an ID3v1 genre is only useful as a text.
            if (genre is null && closeIndex == text.Length - 1)
                break;

            text = text[(closeIndex + 1)..];
        }

        if (text.StartsWith("((", StringComparison.Ordinal))
            text = text[1..];

        genres.Add(text.Length > 0 ? Resolve(text) : reference);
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

        var genres = Parse(NullSeparatedValues.Format(tags, nameof(MediaTagInfo.Genre), tags.Genre), majorVersion: 4);
        tags.Genre = genres.Count > 0 ? genres[0] : "";
        if (genres.Count > 1)
            tags.Id3v2Genres ??= genres;
    }

    private static string Resolve(ReadOnlySpan<char> text) => TryResolve(text, out var genre) && genre is not null ? genre : text.ToString();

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

    /// <summary>The distinct genres, in the order of the frame, which can hold a large number of them.</summary>
    private sealed class GenreCollection
    {
        private readonly HashSet<string> _set = new(StringComparer.Ordinal);

        public List<string> Items { get; } = [];

        public void Add(string? genre)
        {
            if (!string.IsNullOrEmpty(genre) && _set.Add(genre))
                Items.Add(genre);
        }
    }
}
