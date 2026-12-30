namespace Meziantou.Framework;

/// <summary>
/// The hyphenation dictionaries of 46 languages, compiled from the patterns of hyph-utf8
/// (https://github.com/hyphenation/tex-hyphen) into the embedded resources of the package.
/// </summary>
/// <remarks>
/// <para>
/// <see cref="Register"/> adds the dictionaries to a <see cref="HyphenatorRegistry"/>, which finds the <see cref="Hyphenator"/> of a
/// language. A dictionary is loaded the first time it is used, then shared by the registries and by the threads. It is read in
/// place, in the memory of the assembly.
/// </para>
/// <para>
/// The dictionaries hyphenate as Chrome does on Android, Linux and ChromeOS: at least 2 UTF-16 code units before the hyphen
/// and 3 after it, and at most 62 in the word. A word with a character that is not a letter of the patterns has no break, and a
/// break is never before a combining mark, U+200C or U+200D.
/// </para>
/// </remarks>
public static partial class HyphenationDictionaries
{
    private const string ResourcePrefix = "Meziantou.Framework.Unicode.Hyphenation.";

    /// <summary>Gets the languages of the dictionaries, in lowercase (e.g. <c>de-1996</c>, <c>en-us</c>, <c>fr</c>).</summary>
    public static IReadOnlyList<string> SupportedLanguages => Dictionaries.Languages;

    /// <summary>Registers the dictionaries of all the languages. They replace the hyphenators that are registered for the same languages.</summary>
    /// <param name="registry">The registry, or <see langword="null"/> for <see cref="HyphenatorRegistry.Default"/>.</param>
    /// <remarks>The dictionaries are not loaded: each one is loaded the first time it is used.</remarks>
    public static void Register(HyphenatorRegistry? registry = null)
    {
        registry ??= HyphenatorRegistry.Default;
        for (var i = 0; i < DictionaryNames.Length; i++)
        {
            var hyphenator = Dictionaries.Hyphenators[i];
            registry.Register(DictionaryNames[i], () => hyphenator.Value);
        }
    }

    private static CompiledHyphenator Load(string language, string resource, int variant)
    {
        var stream = typeof(HyphenationDictionaries).Assembly.GetManifestResourceStream(ResourcePrefix + resource + ".hyph") ?? throw new InvalidOperationException($"The hyphenation dictionary '{resource}' is missing");

        // https://github.com/w3c/csswg-drafts/issues/5157: Chrome does not hyphenate the capitalized words in English
        return CompiledHyphenator.Load(stream, variant, hyphenatesCapitalizedWords: !language.StartsWith("en", StringComparison.Ordinal));
    }

    /// <summary>The dictionaries, loaded on first use (in a nested class: the tables of the generated part are initialized first).</summary>
    private static class Dictionaries
    {
        public static readonly IReadOnlyList<string> Languages = Array.AsReadOnly(DictionaryNames);

        public static readonly Lazy<Hyphenator>[] Hyphenators = [.. DictionaryNames.Select((name, index) => new Lazy<Hyphenator>(() => Load(name, DictionaryResources[index], DictionaryVariants[index]), LazyThreadSafetyMode.ExecutionAndPublication))];
    }
}
