namespace Meziantou.Framework.Pdf;

/// <summary>Hyphenates the words with the hyphenation patterns of a language: a <see cref="Meziantou.Framework.Hyphenator"/>.</summary>
/// <remarks>
/// <para>
/// <see cref="FromLanguage(string?)"/> uses the dictionaries of 46 languages of <c>Meziantou.Framework.Unicode.Hyphenation</c>. The hyph-utf8 project
/// of the TeX community publishes patterns for other languages, each under its own license.
/// </para>
/// <para>
/// The words that start with an uppercase letter are not hyphenated when the hyphenator says so
/// (<see cref="Hyphenator.HyphenatesCapitalizedWords"/>, such as the English dictionaries), to keep the proper nouns whole.
/// </para>
/// <para>An instance can be used by several threads at the same time.</para>
/// </remarks>
public sealed class PdfPatternHyphenator : IPdfHyphenator
{
    /// <summary>Initializes a new instance of the <see cref="PdfPatternHyphenator"/> class.</summary>
    /// <param name="hyphenator">The patterns of the language.</param>
    public PdfPatternHyphenator(Hyphenator hyphenator)
    {
        ArgumentNullException.ThrowIfNull(hyphenator);
        Hyphenator = hyphenator;
    }

    /// <summary>Gets the patterns of the language.</summary>
    public Hyphenator Hyphenator { get; }

    /// <summary>Creates the hyphenator of a language: the one that the application registered in <see cref="HyphenatorRegistry.Default"/>, or the bundled dictionary.</summary>
    /// <param name="language">A BCP 47 language tag, such as <c>en-US</c> or <c>de</c> (see <see cref="HyphenatorRegistry"/>).</param>
    /// <returns>The hyphenator, or <see langword="null"/> when the language is empty or has no hyphenator.</returns>
    public static PdfPatternHyphenator? FromLanguage(string? language)
        => (HyphenatorRegistry.Default.Get(language) ?? BundledDictionaries.Registry.Get(language)) is { } hyphenator ? new PdfPatternHyphenator(hyphenator) : null;

    /// <inheritdoc/>
    public int Hyphenate(ReadOnlySpan<char> word, Span<int> breakPositions)
    {
        if (word.IsEmpty || (!Hyphenator.HyphenatesCapitalizedWords && char.IsUpper(word[0])))
            return 0;

        return Hyphenator.Hyphenate(word, breakPositions);
    }

    /// <summary>The bundled dictionaries, in a registry of the library: the one of the application is not modified.</summary>
    private static class BundledDictionaries
    {
        public static readonly HyphenatorRegistry Registry = CreateRegistry();

        private static HyphenatorRegistry CreateRegistry()
        {
            var registry = new HyphenatorRegistry();
            HyphenationDictionaries.Register(registry);
            return registry;
        }
    }
}
