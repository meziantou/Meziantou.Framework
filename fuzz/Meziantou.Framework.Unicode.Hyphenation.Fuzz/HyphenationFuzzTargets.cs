using System.Globalization;
using Meziantou.Framework.Fuzzing;

namespace Meziantou.Framework.UnicodeHyphenationFuzz;

/// <summary>
/// The targets of the hyphenation dictionaries: the reader of the data of a dictionary (the <c>Data/*.hyph</c> resources),
/// and the words hyphenated with the dictionaries of the package.
/// </summary>
public static class HyphenationFuzzTargets
{
    private static readonly string[] HyphenationDictionaryWords = ["hyphenation", "Silbentrennung", "associate", "разделение", "हिन्दीभाषा", "abc", "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa"];

    /// <summary>The magic number and the version of the format, the fields of its header.</summary>
    private static byte[][] HyphenationDictionaryTokens => FuzzDictionary.Binary("\u0004\u0001", "\u0004\u0002", "\u0000\u0000", "ÿÿ", "\u0001\u0000");

    /// <summary>The language tags and the words of the tests.</summary>
    private static readonly string[] WordTokens = ["en", "en-US", "de-1996", "fr", "-", "hyphenation", "Donaudampfschifffahrt", "автоматический", "\u00AD", "\u0301", "\u200C", "\u200D", "\u0BCD", "\u094D", "\u0943"];

    /// <summary>
    /// Reads a hyphenation dictionary, and hyphenates words with it: the first byte of the input is the variant (the value
    /// table) to read, and the rest is the dictionary. The reader accepts the data or throws an <see cref="InvalidDataException"/>;
    /// a dictionary that it accepts hyphenates any word without reading or writing outside of its data, and finds the same
    /// opportunities each time, between the limits of the patterns.
    /// </summary>
    [FuzzTarget("hyphenation-dictionary", MaxLength = 256 * 1024)]
    [FuzzSeedSource(nameof(GetHyphenationDictionarySeeds))]
    [FuzzDictionary(nameof(HyphenationDictionaryTokens))]
    internal static void HyphenationDictionaryData(ReadOnlySpan<byte> data)
    {
        if (data.IsEmpty)
            return;

        HyphenationDictionary dictionary;
        try
        {
            dictionary = HyphenationDictionary.Read("xx", new MemoryStream(data[1..].ToArray()), data[0] % 4);
        }
        catch (InvalidDataException)
        {
            return;
        }

        Span<bool> first = stackalloc bool[64];
        Span<bool> second = stackalloc bool[64];
        foreach (var word in HyphenationDictionaryWords)
        {
            var hyphenated = dictionary.Hyphenate(word, first[..word.Length]);
            FuzzAssert.Equal(hyphenated, dictionary.Hyphenate(word, second[..word.Length]), "the result of a word hyphenated again");
            FuzzAssert.True(first[..word.Length].SequenceEqual(second[..word.Length]), "the opportunities of a word hyphenated again");
            for (var i = 0; i < word.Length; i++)
            {
                FuzzAssert.True(!first[i] || (hyphenated && i >= 2 && i <= word.Length - 3), "an opportunity is 2 characters after the start of the word and 3 before its end");
            }
        }
    }

    /// <summary>
    /// Hyphenates a word with the dictionary of a language of the package: the first byte selects the language, and the
    /// rest is the word. The positions are increasing, inside the word and between its limits, never before a combining mark or
    /// a joiner, and agree with the points of the other overload.
    /// </summary>
    [FuzzTarget("hyphenation-words", MaxLength = 256)]
    [FuzzSeedSource(nameof(GetWordSeeds))]
    [FuzzDictionary(nameof(WordTokens))]
    internal static void Words(byte language, string word)
    {
        var languages = HyphenationDictionary.SupportedLanguages;
        var dictionary = HyphenationDictionary.Get(languages[language % languages.Count]);
        FuzzAssert.True(dictionary is not null, "the dictionary of a supported language");

        var positions = new int[word.Length];
        var count = dictionary.Hyphenate(word, positions);
        var points = new bool[word.Length];
        var hyphenated = dictionary.Hyphenate(word, points);
        FuzzAssert.Equal(count > 0, hyphenated && points.Contains(true), "the two overloads agree");
        FuzzAssert.Equal(count, points.Count(point => point), "the number of positions");
        for (var i = 0; i < count; i++)
        {
            FuzzAssert.True(positions[i] >= 2 && positions[i] <= word.Length - 3, $"the position {positions[i]} is between the limits of the patterns");
            FuzzAssert.True(points[positions[i]], "a position is a point");
            var next = word[positions[i]];
            FuzzAssert.False(next is '\u200C' or '\u200D' || CharUnicodeInfo.GetUnicodeCategory(next) is UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark or UnicodeCategory.EnclosingMark, $"the position {positions[i]} is before a combining mark or a joiner");
            FuzzAssert.True(i == 0 || positions[i] > positions[i - 1], "the positions are increasing");
        }
    }

    /// <summary>The seeds: the dictionaries of the library (the small ones, and nb, whose resource has 2 variants).</summary>
    private static IEnumerable<(string Name, byte[] Data)> GetHyphenationDictionarySeeds()
    {
        (string Resource, byte Variant)[] seeds = [("as", 0), ("hi", 0), ("eu", 0), ("pt", 0), ("la", 0), ("el", 0), ("tk", 0), ("nb", 1)];
        foreach (var (resource, variant) in seeds)
        {
            using var stream = typeof(HyphenationDictionary).Assembly.GetManifestResourceStream("Meziantou.Framework.Unicode.Hyphenation." + resource + ".hyph")!;
            using var output = new MemoryStream();
            output.WriteByte(variant);
            stream.CopyTo(output);
            yield return ("hyphenation-dictionary-" + resource, output.ToArray());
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
        var languages = HyphenationDictionary.SupportedLanguages;
        foreach (var (language, word) in seeds)
        {
            var index = (byte)languages.ToList().IndexOf(language);
            yield return FuzzSeed.FromText(language + "-" + word, [index], word);
        }
    }
}
