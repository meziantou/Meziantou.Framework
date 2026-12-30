using System.Globalization;
using Meziantou.Framework.Fuzzing;

namespace Meziantou.Framework.UnicodeHyphenationFuzz;

/// <summary>
/// The words hyphenated with the dictionaries of the package. The target of the reader of the data of a dictionary (the
/// <c>Data/*.hyph</c> resources) is in <c>Meziantou.Framework.Unicode.Fuzz</c>, with the reader.
/// </summary>
public static class HyphenationFuzzTargets
{
    private static readonly HyphenatorRegistry Registry = CreateRegistry();

    /// <summary>The language tags and the words of the tests.</summary>
    private static readonly string[] WordTokens = ["en", "en-US", "de-1996", "fr", "-", "hyphenation", "Donaudampfschifffahrt", "автоматический", "\u00AD", "\u0301", "\u200C", "\u200D", "\u0BCD", "\u094D", "\u0943"];

    /// <summary>
    /// Hyphenates a word with the dictionary of a language of the package: the first byte selects the language, and the
    /// rest is the word. The positions are increasing, inside the word and between its limits, never before a combining mark or
    /// a joiner, and are the same in a buffer of their exact number.
    /// </summary>
    [FuzzTarget("hyphenation-words", MaxLength = 256)]
    [FuzzSeedSource(nameof(GetWordSeeds))]
    [FuzzDictionary(nameof(WordTokens))]
    internal static void Words(byte language, string word)
    {
        var languages = HyphenationDictionaries.SupportedLanguages;
        var dictionary = Registry.Get(languages[language % languages.Count]);
        FuzzAssert.True(dictionary is not null, "the dictionary of a supported language");

        var positions = new int[word.Length];
        var count = dictionary.Hyphenate(word, positions);
        var exactPositions = new int[count];
        FuzzAssert.Equal(count, dictionary.Hyphenate(word, exactPositions), "the number of positions of a word hyphenated again");
        FuzzAssert.True(positions.AsSpan(0, count).SequenceEqual(exactPositions), "the positions of a word hyphenated again");
        for (var i = 0; i < count; i++)
        {
            FuzzAssert.True(positions[i] >= 2 && positions[i] <= word.Length - 3, $"the position {positions[i]} is between the limits of the patterns");
            var next = word[positions[i]];
            FuzzAssert.False(next is '\u200C' or '\u200D' || CharUnicodeInfo.GetUnicodeCategory(next) is UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark or UnicodeCategory.EnclosingMark, $"the position {positions[i]} is before a combining mark or a joiner");
            FuzzAssert.True(i == 0 || positions[i] > positions[i - 1], "the positions are increasing");
        }
    }

    /// <summary>The seeds: the words of the unit tests, with the dictionary of their language.</summary>
    private static IEnumerable<(string Name, byte[] Data)> GetWordSeeds()
    {
        (string Language, string Word)[] seeds =
        [
            ("en-us", "implementation"), ("en-us", "associate"), ("en-us", "Implementation"), ("en-gb", "implementation"),
            ("de-1996", "Donaudampfschifffahrt"), ("fr", "anticonstitutionnellement"), ("ru", "автоматический"),
            ("en-us", "imple2mentation"), ("en-us", "tab"), ("ta", "\u0BAA\u0B95\u0BCD\u200C\u0BB7\u0BAE\u0BCD"),
            ("ta", "\u0BB0\u0BBF\u0B95\u0BCD\u200C\u0BB7\u0BBE"), ("hi", "\u091B\u0943\u200C\u0923\u091E"),
        ];
        var languages = HyphenationDictionaries.SupportedLanguages;
        foreach (var (language, word) in seeds)
        {
            var index = (byte)languages.ToList().IndexOf(language);
            yield return FuzzSeed.FromText(language + "-" + word, [index], word);
        }
    }

    private static HyphenatorRegistry CreateRegistry()
    {
        var registry = new HyphenatorRegistry();
        HyphenationDictionaries.Register(registry);
        return registry;
    }
}
