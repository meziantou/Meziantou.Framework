using Meziantou.Framework.Fuzzing;

namespace Meziantou.Framework.UnicodeFuzz;

public static partial class UnicodeFuzzTargets
{
    private static readonly string[] HyphenationDictionaryWords = ["hyphenation", "Silbentrennung", "associate", "разделение", "हिन्दीभाषा", "abc", "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa"];

    /// <summary>The magic number and the version of the format, the fields of its header.</summary>
    private static byte[][] HyphenationDictionaryTokens => FuzzDictionary.Binary("\u0004\u0001", "\u0004\u0002", "\u0000\u0000", "ÿÿ", "\u0001\u0000");

    private static readonly string[] LanguageTokens = ["-", "\n", "en", "en-us", "en-gb", "en-AU", "de", "de-1996", "de-ch-1901", "de-LI-1901", "no", "nb", "sr", "sr-latn", "sr-cyrl", "mn-cyrl", "und-Deva", "hi", "cs", "-x-", "I", "\u0130", "\u0131", "\u212A"];

    private static readonly Hyphenator RegisteredHyphenator = Hyphenator.Parse("a1b");

    /// <summary>
    /// Reads a hyphenation dictionary, and hyphenates words with it: the first byte of the input is the variant (the value
    /// table) to read, and the rest is the dictionary. The reader accepts the data or throws an <see cref="InvalidDataException"/>;
    /// a dictionary that it accepts hyphenates any word without reading or writing outside of its data, and finds the same
    /// positions each time, between the limits of the patterns.
    /// </summary>
    [FuzzTarget("unicode-hyphenation-dictionary", MaxLength = 256 * 1024)]
    [FuzzSeedSource(nameof(GetHyphenationDictionarySeeds))]
    [FuzzDictionary(nameof(HyphenationDictionaryTokens))]
    internal static void HyphenationDictionaryData(ReadOnlySpan<byte> data)
    {
        if (data.IsEmpty)
            return;

        CompiledHyphenator dictionary;
        try
        {
            dictionary = CompiledHyphenator.Load(new MemoryStream(data[1..].ToArray()), data[0] % 4, hyphenatesCapitalizedWords: true);
        }
        catch (InvalidDataException)
        {
            return;
        }

        FuzzAssert.True(dictionary.PatternCount >= 0, "the number of patterns");
        var first = new int[dictionary.MaxWordLength];
        var second = new int[dictionary.MaxWordLength];
        foreach (var word in HyphenationDictionaryWords)
        {
            var count = dictionary.Hyphenate(word, first);
            FuzzAssert.Equal(count, dictionary.Hyphenate(word, second), "the number of positions of a word hyphenated again");
            FuzzAssert.True(first.AsSpan(0, count).SequenceEqual(second.AsSpan(0, count)), "the positions of a word hyphenated again");
            for (var i = 0; i < count; i++)
            {
                FuzzAssert.True(first[i] >= 2 && first[i] <= word.Length - 3, "a position is 2 characters after the start of the word and 3 before its end");
                FuzzAssert.True(i == 0 || first[i] > first[i - 1], "the positions are increasing");
            }
        }
    }

    /// <summary>
    /// The lines of the first part of the input are the languages to register, and the lines of the second one the language tags to
    /// search, separated by <see cref="PartSeparator"/>. A registered language is found by its own tag, in any ASCII case. The language of a
    /// tag is a registered one, or null; it is null only when no prefix of the tag is registered. The three lookups agree.
    /// </summary>
    [FuzzTarget("unicode-hyphenator-registry", MaxLength = 4096)]
    [FuzzSeedSource(nameof(GetHyphenatorRegistrySeeds))]
    [FuzzDictionary(nameof(LanguageTokens))]
    internal static void HyphenatorRegistryLanguages(ReadOnlySpan<byte> data)
    {
        var registeredBytes = FuzzReader.ReadUntil(ref data, PartSeparator);
        var registered = FuzzText.Decode(registeredBytes).Split('\n', StringSplitOptions.RemoveEmptyEntries).Take(32).ToArray();
        var tags = FuzzText.Decode(data).Split('\n').Take(32).ToArray();
        var registry = new HyphenatorRegistry();
        foreach (var language in registered)
        {
            registry.Register(language, RegisteredHyphenator);
        }

        var languages = registry.Languages;
        FuzzAssert.Equal(registered.Distinct(StringComparer.OrdinalIgnoreCase).Count(), languages.Count, "the number of registered languages");
        foreach (var language in registered)
        {
            FuzzAssert.True(string.Equals(language, registry.ResolveLanguage(language), StringComparison.OrdinalIgnoreCase), $"the registered language {FuzzAssert.Format(language)} is not found");
        }

        foreach (var tag in tags)
        {
            var language = registry.ResolveLanguage(tag);
            FuzzAssert.True(language is null || languages.Contains(language, StringComparer.Ordinal), $"the language of {FuzzAssert.Format(tag)} is not registered");
            FuzzAssert.Equal(language, registry.ResolveLanguage(ToggleAsciiCase(tag)), $"the language of {FuzzAssert.Format(tag)} depends on its case");
            FuzzAssert.Equal(language is not null, registry.TryGet(tag, out var hyphenator), "TryGet and ResolveLanguage differ");
            FuzzAssert.True(ReferenceEquals(hyphenator, registry.Get(tag)), "TryGet and Get differ");
            if (language is null)
            {
                for (var length = tag.Length; length > 0; length = tag.AsSpan(0, length).LastIndexOf('-'))
                {
                    FuzzAssert.False(languages.Contains(tag[..length], StringComparer.OrdinalIgnoreCase), $"a prefix of {FuzzAssert.Format(tag)} is registered");
                }
            }
        }

        static string ToggleAsciiCase(string text) => string.Create(text.Length, text, static (span, source) =>
        {
            for (var i = 0; i < span.Length; i++)
            {
                span[i] = char.IsAsciiLetter(source[i]) ? (char)(source[i] ^ 0x20) : source[i];
            }
        });
    }

    /// <summary>The seeds: the dictionaries of the library (the small ones, and nb, whose resource has 2 variants).</summary>
    private static IEnumerable<(string Name, byte[] Data)> GetHyphenationDictionarySeeds()
    {
        (string Resource, byte Variant)[] seeds = [("as", 0), ("hi", 0), ("eu", 0), ("pt", 0), ("la", 0), ("el", 0), ("tk", 0), ("nb", 1)];
        foreach (var (resource, variant) in seeds)
        {
            using var stream = typeof(UnicodeFuzzTargets).Assembly.GetManifestResourceStream(resource + ".hyph")!;
            using var output = new MemoryStream();
            output.WriteByte(variant);
            stream.CopyTo(output);
            yield return ("hyphenation-dictionary-" + resource, output.ToArray());
        }
    }

    /// <summary>The seeds: the registrations and the language tags of the unit tests.</summary>
    private static IEnumerable<(string Name, byte[] Data)> GetHyphenatorRegistrySeeds()
    {
        (string Name, string Registered, string Tags)[] seeds =
        [
            ("prefixes", "cs", "cs\nCS\ncs-CZ\ncs-Latn-CZ-x-private\ncsb\n-cs\n"),
            ("english", "en\nen-us\nen-gb\nen-AU", "en\nen-US\nen-au\nen-PR\nen-us-x-private"),
            ("dictionaries", "de-1996\nde-ch-1901\nnb\nnn\nsr-cyrl\nsr-latn\nmn-cyrl\nhi", "de\nDe-dE\nde-CH-1901\nde-LI-1901\nde-1901\nno\nnb-NO\nsr\nsr-Latn-RS\nmn\nund-Deva\nja"),
        ];
        foreach (var (name, registered, tags) in seeds)
        {
            yield return ("hyphenator-registry-" + name, [.. System.Text.Encoding.UTF8.GetBytes(registered), PartSeparator, .. System.Text.Encoding.UTF8.GetBytes(tags)]);
        }
    }
}
