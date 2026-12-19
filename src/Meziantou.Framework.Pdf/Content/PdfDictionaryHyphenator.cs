namespace Meziantou.Framework.Pdf;

/// <summary>
/// Hyphenates the words with a hyphenation dictionary of <c>Meziantou.Framework.Unicode.Hyphenation</c>: the patterns of 46
/// languages, compiled from hyph-utf8.
/// </summary>
/// <remarks>
/// <para>
/// The words that start with an uppercase letter are not hyphenated in the languages whose dictionary says so
/// (<see cref="HyphenationDictionary.HyphenatesCapitalizedWords"/>, such as English), to keep the proper nouns whole. The
/// words longer than <see cref="HyphenationDictionary.MaxWordLength"/> UTF-16 code units are not hyphenated.
/// </para>
/// <para>An instance can be used by several threads at the same time.</para>
/// </remarks>
public sealed class PdfDictionaryHyphenator : IPdfHyphenator
{
    /// <summary>Initializes a new instance of the <see cref="PdfDictionaryHyphenator"/> class.</summary>
    /// <param name="dictionary">The dictionary of the language.</param>
    public PdfDictionaryHyphenator(HyphenationDictionary dictionary)
    {
        ArgumentNullException.ThrowIfNull(dictionary);
        Dictionary = dictionary;
    }

    /// <summary>Gets the dictionary of the language.</summary>
    public HyphenationDictionary Dictionary { get; }

    /// <summary>Creates the hyphenator of a language, from its bundled dictionary.</summary>
    /// <param name="language">A BCP 47 language tag, such as <c>en-US</c> or <c>de</c> (see <see cref="HyphenationDictionary.Get(string?)"/>).</param>
    /// <returns>The hyphenator, or <see langword="null"/> when the language is empty or has no dictionary.</returns>
    public static PdfDictionaryHyphenator? FromLanguage(string? language) => HyphenationDictionary.Get(language) is { } dictionary ? new PdfDictionaryHyphenator(dictionary) : null;

    /// <inheritdoc/>
    public int Hyphenate(ReadOnlySpan<char> word, Span<int> breakPositions)
    {
        if (word.IsEmpty || word.Length > HyphenationDictionary.MaxWordLength)
            return 0;

        if (!Dictionary.HyphenatesCapitalizedWords && char.IsUpper(word[0]))
            return 0;

        return Dictionary.Hyphenate(word, breakPositions);
    }
}
