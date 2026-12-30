using System.Globalization;
using System.Text;

namespace Meziantou.Framework.Tests;

public sealed class HyphenationDictionariesTests
{
    private const int MaxWordLength = 62;

    private static readonly HyphenatorRegistry Registry = CreateRegistry();

    private static HyphenatorRegistry CreateRegistry()
    {
        var registry = new HyphenatorRegistry();
        HyphenationDictionaries.Register(registry);
        return registry;
    }

    // Formats the word with '-' at its hyphenation points
    private static string Hyphenate(string language, string word)
    {
        var dictionary = Registry.Get(language) ?? throw new InvalidOperationException($"No dictionary for {language}");
        var positions = new int[word.Length];
        var count = dictionary.Hyphenate(word, positions);
        var builder = new StringBuilder(word);
        for (var i = count - 1; i >= 0; i--)
        {
            builder.Insert(positions[i], '-');
        }

        return builder.ToString();
    }

    [Fact]
    public void Hyphenate_Word()
    {
        #region HyphenationDictionaries_Register
        // Once, when the application starts. The dictionaries are loaded the first time they are used.
        HyphenationDictionaries.Register();

        // The hyphenator of a language: "en" is American English, "de-DE" is the German of the 1996 orthography
        var hyphenator = HyphenatorRegistry.Default.Get("en")!;

        Span<int> positions = stackalloc int[hyphenator.MaxWordLength];
        var count = hyphenator.Hyphenate("hyphenation", positions);
        Assert.Equal<int>([2, 6], positions[..count]); // hy-phen-ation
        #endregion
    }

    [Fact]
    public void TryGet()
    {
        #region HyphenationDictionaries_Languages
        // A registry of your own, when a library must not change the one of the application
        var registry = new HyphenatorRegistry();
        HyphenationDictionaries.Register(registry);

        Assert.True(registry.TryGet("fr-CA", out var hyphenator));
        Assert.Equal("fr", registry.ResolveLanguage("fr-CA"));
        Assert.False(registry.TryGet("ja", out _)); // no dictionary
        Assert.Contains("de-1996", HyphenationDictionaries.SupportedLanguages);
        #endregion

        Assert.Same(registry.Get("fr"), hyphenator);
    }

    [Theory]
    [InlineData("en-us", "implementation", "im-ple-men-ta-tion")]
    [InlineData("en-us", "associate", "as-so-ciate")] // an exception of the patterns
    [InlineData("en-us", "Implementation", "Im-ple-men-ta-tion")] // the capitalized words are hyphenated by Hyphenate
    [InlineData("en-us", "table", "ta-ble")]
    [InlineData("en-gb", "implementation", "im-ple-ment-a-tion")]
    [InlineData("de-1996", "Donaudampfschifffahrt", "Do-nau-dampf-schiff-fahrt")]
    [InlineData("fr", "anticonstitutionnellement", "an-ti-cons-ti-tu-tion-nel-le-ment")]
    [InlineData("ru", "автоматический", "ав-то-ма-ти-че-ский")]
    [InlineData("en-us", "tab", "tab")] // too short
    [InlineData("en-us", "imple2mentation", "imple2mentation")] // not a letter of the patterns
    public void Hyphenate_Words(string language, string word, string expected) => Assert.Equal(expected, Hyphenate(language, word));

    // The patterns of the Indic scripts allow a break on both sides of the joiners, but a line does not start with a joiner
    [Theory]
    [InlineData("ta", "\u0BAA\u0B95\u0BCD\u200C\u0BB7\u0BAE\u0BCD", new[] { 4 })]
    [InlineData("ta", "\u0BB0\u0BBF\u0B95\u0BCD\u200C\u0BB7\u0BBE", new int[0])]
    [InlineData("hi", "\u091B\u0943\u200C\u0923\u091E", new int[0])]
    public void Hyphenate_Joiners(string language, string word, int[] expected)
    {
        var positions = new int[word.Length];
        var count = Registry.Get(language)!.Hyphenate(word, positions);
        Assert.Equal(expected, positions[..count]);
    }

    /// <summary>
    /// The dictionaries find the positions that <see cref="Hyphenator"/> finds with the patterns they are generated from, in
    /// words made of the patterns and in the exceptions.
    /// </summary>
    [Theory]
    [MemberData(nameof(Languages_Data))]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Generating test inputs, and the fixed seed keeps the cases reproducible.")]
    public void Hyphenate_SamePositionsAsThePatterns(string language)
    {
        var source = language switch
        {
            "el" => "el-monoton",
            "sr-cyrl" => "sh-cyrl",
            "sr-latn" => "sh-latn",
            _ => language,
        };
        var patterns = ReadSource(source + ".pat")!;
        var exceptions = ReadSource(source + ".hyp") ?? "";
        var hyphenator = Hyphenator.Parse(patterns, exceptions, new HyphenatorOptions { LeftHyphenMin = 1, RightHyphenMin = 1 });
        var dictionary = Registry.Get(language)!;

        string[] pieces = [.. patterns.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Select(pattern => string.Concat(pattern.Where(c => !char.IsAsciiDigit(c) && c != '.'))).Where(piece => piece.Length > 0)];
        string[] words = [.. exceptions.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Select(word => word.Replace("-", "", StringComparison.Ordinal))];
        var random = new Random(42);
        var positions = new int[MaxWordLength];
        var expected = new int[MaxWordLength];
        var breakCount = 0;
        for (var i = 0; i < 5000 + words.Length; i++)
        {
            var word = i < words.Length ? words[i] : string.Concat(Enumerable.Range(0, random.Next(1, 6)).Select(_ => pieces[random.Next(pieces.Length)]));
            if (word.Length > MaxWordLength || HasMarkAfterLinker(word))
                continue;

            var actual = positions.AsSpan(0, dictionary.Hyphenate(word, positions)).ToArray();
            var expectedCount = hyphenator.Hyphenate(word, expected);
            int[] expectedPositions = [.. expected.AsSpan(0, expectedCount).ToArray().Where(position => position >= 2 && position <= word.Length - 3)];
            Assert.Equal(expectedPositions, actual, $"{language}: {word} ({string.Join(' ', word.Select(c => ((int)c).ToString("X4", CultureInfo.InvariantCulture)))})");
            breakCount += actual.Length;
        }

        Assert.True(breakCount > 100, $"{language}: only {breakCount} positions");

        // The conjuncts are grapheme clusters, which only Hyphenator reads. The patterns do not break them, except when a
        // mark follows a virama, which only the random words have.
        static bool HasMarkAfterLinker(string word)
        {
            var isAfterLinker = false;
            foreach (var c in word)
            {
                var conjunctBreak = UnicodeProperties.GetIndicConjunctBreak(c);
                if (isAfterLinker && c != '\u200D' && conjunctBreak is UnicodeIndicConjunctBreak.Extend)
                    return true;

                isAfterLinker = conjunctBreak is UnicodeIndicConjunctBreak.Linker || (isAfterLinker && c == '\u200D');
            }

            return false;
        }

        static string? ReadSource(string name)
        {
            using var stream = typeof(HyphenationDictionariesTests).Assembly.GetManifestResourceStream("patterns/hyph-" + name + ".txt");
            if (stream is null)
                return null;

            using var reader = new StreamReader(stream);
            return reader.ReadToEnd();
        }
    }

    public static TheoryData<string> Languages_Data() => [.. HyphenationDictionaries.SupportedLanguages];

    [Fact]
    public void Hyphenate_LongWord_NotHyphenated()
    {
        var dictionary = Registry.Get("en")!;
        var word = string.Concat(Enumerable.Repeat("implementation", 5));
        Assert.Equal(0, dictionary.Hyphenate(word, new int[word.Length]));
    }

    [Fact]
    public void Hyphenate_SmallBuffer_Throws()
    {
        var dictionary = Registry.Get("en")!;
        Assert.Throws<ArgumentException>(() => dictionary.Hyphenate("implementation", new int[2]));
    }

    [Theory]
    [InlineData("en", "en-us")]
    [InlineData("EN", "en-us")]
    [InlineData("en-US", "en-us")]
    [InlineData("en-us-x-private", "en-us")]
    [InlineData("en-PR", "en-us")]
    [InlineData("en-GB", "en-gb")]
    [InlineData("en-AU", "en-gb")]
    [InlineData("de", "de-1996")]
    [InlineData("De-dE", "de-1996")]
    [InlineData("de-CH", "de-1996")]
    [InlineData("de-DE-1901", "de-1996")] // the patterns of 1901 are not bundled
    [InlineData("de-AT-1901", "de-1996")]
    [InlineData("de-CH-1901", "de-ch-1901")]
    [InlineData("de-LI-1901", "de-ch-1901")]
    [InlineData("pt-BR", "pt")]
    [InlineData("fr-CA", "fr")]
    [InlineData("no", "nb")]
    [InlineData("nb-NO", "nb")]
    [InlineData("nn", "nn")]
    [InlineData("mn", "mn-cyrl")]
    [InlineData("sr", "sr-cyrl")]
    [InlineData("sr-Latn-RS", "sr-latn")]
    [InlineData("el-GR", "el")]
    [InlineData("und-Deva", "hi")]
    [InlineData("mr", "mr")]
    public void Languages(string language, string locale) => Assert.Equal(locale, Registry.ResolveLanguage(language));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("zh")]
    [InlineData("zh-Latn-pinyin")]
    [InlineData("ja")]
    [InlineData("de-1901")] // not bundled
    [InlineData("cs")] // GPL patterns, not bundled
    [InlineData("hu")] // MPL/GPL/LGPL patterns, not bundled
    [InlineData("x-unknown")]
    public void Languages_NoDictionary(string? language) => Assert.Null(Registry.Get(language));

    [Fact]
    public void AllDictionaries_Load()
    {
        string[] languages = ["af", "as", "be", "bg", "bn", "cy", "da", "de-1996", "de-ch-1901", "el", "en-gb", "en-us", "es", "et", "eu", "fr", "ga", "gl", "gu", "hi", "hr", "it", "ka", "kn", "la", "lt", "ml", "mn-cyrl", "mr", "nb", "nl", "nn", "or", "pa", "pt", "ru", "sk", "sl", "sq", "sr-cyrl", "sr-latn", "sv", "ta", "te", "tk", "uk"];
        Assert.HasCount(46, languages);
        Assert.Equal(languages, HyphenationDictionaries.SupportedLanguages);
        Assert.Equal(languages, Registry.Languages);
        foreach (var language in languages)
        {
            Assert.Equal(language, Registry.ResolveLanguage(language));
            var hyphenator = Registry.Get(language);
            Assert.NotNull(hyphenator);
            Assert.True(hyphenator.PatternCount > 0);
            Assert.Equal(0, hyphenator.ExceptionCount);
            Assert.Equal(2, hyphenator.LeftHyphenMin);
            Assert.Equal(3, hyphenator.RightHyphenMin);
            Assert.Equal(MaxWordLength, hyphenator.MaxWordLength);
            Assert.Equal(language is not ("en-us" or "en-gb"), hyphenator.HyphenatesCapitalizedWords);
        }
    }

    [Fact]
    public void Dictionaries_AreSharedByTheRegistries()
    {
        var other = CreateRegistry();
        Assert.Same(Registry.Get("en"), other.Get("en-US"));

        // nb and nn share the trie of their resource, and have their own values
        Assert.NotSame(other.Get("nb"), other.Get("nn"));
    }

    [Fact]
    public void RegisteredLanguages_CompleteTheDictionaries()
    {
        #region HyphenatorRegistry_AddLanguage
        var registry = new HyphenatorRegistry();
        HyphenationDictionaries.Register(registry);

        // A language without a dictionary in the package. The factory is called the first time the language is used:
        // use Hyphenator.Load to read the patterns from a file.
        registry.Register("cs", () => Hyphenator.Parse("1ho 1da"));

        Assert.Equal("cs", registry.ResolveLanguage("cs-CZ"));
        #endregion

        Assert.Equal(2, registry.Get("cs-CZ")!.PatternCount);

        // The registration of a language replaces its dictionary, in this registry only
        var french = Hyphenator.Parse("a1b");
        registry.Register("FR", french);
        Assert.Same(french, registry.Get("fr-CA"));
        Assert.NotSame(french, Registry.Get("fr-CA"));
    }
}
