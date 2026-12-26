using Meziantou.Framework.Fuzzing;

namespace Meziantou.Framework.Globalization.Fuzz;

/// <summary>The lists: the items, joined with the patterns of a locale.</summary>
public static class ListFormatterFuzzTargets
{
    // Languages whose patterns depend on the items (Spanish, Hebrew), and others
    private static readonly string[] Locales = ["en", "en-GB", "es", "he", "fr", "ja", "ar", "th", "zh-Hant", "und"];

    private static readonly string[] Lists =
    [
        "", "a", "a|b", "a|b|c", "apples|pears|plums", "hielo|hilo", "Iglesias|indio", "ocho|uno|otro", "8|11|80", "ב|ג", "a||b", "{0}|{1}|{2}",
        "א|ב|abc", "a|b|c|d|e|f|g|h",
    ];

    private static readonly string[] Tokens = ["|", "{0}", "{1}", "hi", "o", "u", "8", "11", "א"];

    // The tags of the unit tests: aliases, likely scripts, other scripts than the one of the data, extensions, and tags that are not well-formed
    private static readonly string[] LocaleTags =
    [
        "en", "EN_us", "en-UK", "en-Latn-GB", "en-GB-oxendict", "en-GB-x-private", "nb-NO", "iw-IL", "sh", "zh-TW", "zh-Hant-MY", "sr-Cyrl-ME", "pa-PK", "ur-Aran-PK", "uz-Cyrl-UZ", "pt-Latn-PT",
        "ar-EG", "ar-EG-u-nu-latn", "en-u-nu-thai", "en-u-nu", "en-US-u-hc-h23-nu-arab", "en-t-fr-u-nu-deva", "en-a-bbb-x-u-nu-thai", "ja-Latn-hepburn-heploc", "art-lojban", "xx", "und", "", "-",
        "en-", "en--US", "en-u-attr0-attr1-attr2-nu-beng", "x-private", "Latn", "root", "en-GB-u-" + string.Join('-', Enumerable.Range(0, 40).Select(i => $"attr{i}")),
    ];

    private static readonly string[] LocaleTokens = ["-", "_", "u", "x", "t", "nu", "ca", "hc", "h23", "latn", "arab", "thai", "en", "UK", "GB", "Latn", "Cyrl", "Hant", "419", "und", "iw", "nb", "gregory"];

    /// <summary>
    /// The input is a byte that picks the locale, the type and the style, then the items separated by '|'. The parts are the items, in order,
    /// with literals between them, and they make the text of the list.
    /// </summary>
    [FuzzTarget("list-format", MaxLength = 512)]
    [FuzzSeedSource(nameof(GetSeeds))]
    [FuzzDictionary(nameof(Tokens))]
    internal static void Format(byte options, string text)
    {
        var items = text.Length == 0 ? [] : text.Split('|');
        var type = (ListType)(options % 3);
        var style = (ListStyle)(options / 3 % 3);
        var formatter = ListFormatter.Get(FuzzReader.Pick(Locales, (byte)(options / 9)), type, style);
        var formatted = formatter.Format(items);
        var parts = formatter.FormatToParts(items);

        FuzzAssert.Equal(formatted, string.Concat(parts.Select(part => part.Value)), "The parts do not make the text");
        FuzzAssert.Equal(formatted, formatter.Format((IEnumerable<string>)items), "The overloads differ");
        var elements = parts.Where(part => part.Kind is ListPartKind.Element).Select(part => part.Value).ToArray();
        FuzzAssert.True(elements.SequenceEqual(items), "The elements are not the items");
        for (var i = 1; i < parts.Count; i++)
        {
            FuzzAssert.False(parts[i].Kind is ListPartKind.Literal && parts[i - 1].Kind is ListPartKind.Literal, "Two literals follow each other");
        }

        if (items.Length == 1)
            FuzzAssert.Equal(items[0], formatted, "A list of one item is not the item");
    }

    /// <summary>
    /// The input is a byte that picks the locale, the type and the style, then the items separated by '|'. The patterns, filled with the items, make the text of
    /// the list, except when the last item changes the pattern (Spanish and Hebrew).
    /// </summary>
    [FuzzTarget("list-patterns", MaxLength = 512)]
    [FuzzSeedSource(nameof(GetSeeds))]
    [FuzzDictionary(nameof(Tokens))]
    internal static void Patterns(byte options, string text)
    {
        var items = text.Split('|');
        var formatter = ListFormatter.Get(FuzzReader.Pick(Locales, (byte)(options / 9)), (ListType)(options % 3), (ListStyle)(options / 3 % 3));
        var last = items[^1];
        var changesPattern = formatter.Locale switch
        {
            "es" => last.Length > 0 && last[0] is 'i' or 'I' or 'h' or 'H' or 'o' or 'O' or '8' or '1',
            "he" => last.Length > 0 && last[0] is not (>= '\u05D0' and <= '\u05EA'),
            _ => false,
        };
        if (changesPattern)
            return;

        // The rest of the list goes in {1}, from the last item to the first one
        var patterns = formatter.Patterns;
        var expected = last;
        for (var i = items.Length - 2; i >= 0; i--)
        {
            var pattern = items.Length == 2 ? patterns.Two : i == items.Length - 2 ? patterns.End : i == 0 ? patterns.Start : patterns.Middle;
            expected = Fill(pattern, items[i], expected);
        }

        FuzzAssert.Equal(expected, formatter.Format(items), "The patterns do not make the text");
    }

    // The items can contain "{0}" and "{1}": only the ones of the pattern are replaced
    private static string Fill(string pattern, string first, string second)
    {
        var parts = pattern.Split("{0}");
        FuzzAssert.Equal(2, parts.Length, "A pattern has not one {0}: " + pattern);
        FuzzAssert.Equal(2, pattern.Split("{1}").Length, "A pattern has not one {1}: " + pattern);
        return string.Join(first, parts.Select(part => string.Join(second, part.Split("{1}"))));
    }

    /// <summary>
    /// The input is the language tag of the locale. Every text has a locale, the root when it is not a well-formed tag, and the formatter does not depend on
    /// the spelling of the tag: its case, its separators and its private subtags change nothing.
    /// </summary>
    [FuzzTarget("list-locale", MaxLength = 1024)]
    [FuzzSeedSource(nameof(GetLocaleSeeds))]
    [FuzzDictionary(nameof(LocaleTokens))]
    internal static void LocaleTag(string text)
    {
        var formatter = ListFormatter.Get(text);
        FuzzAssert.True(ReferenceEquals(formatter, ListFormatter.Get(formatter.Locale)), $"{formatter.Locale} does not give its own formatter");
        FuzzAssert.True(ReferenceEquals(formatter, ListFormatter.Get(ToUpperAscii(text).Replace('-', '_'))), "The case or the separator changes the formatter");
        FuzzAssert.True(ReferenceEquals(formatter, ListFormatter.Get(text + "-x-private")), "A private subtag changes the formatter");
    }

    // The tags are ASCII: ToUpperInvariant would also change other letters
    private static string ToUpperAscii(string text) => string.Concat(text.Select(c => char.IsAsciiLetterLower(c) ? char.ToUpperInvariant(c) : c));

    private static IEnumerable<(string Name, byte[] Data)> GetSeeds()
    {
        for (var i = 0; i < Lists.Length; i++)
        {
            yield return FuzzSeed.FromText($"list-{i}", [(byte)(i * 7)], Lists[i]);
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetLocaleSeeds()
    {
        for (var i = 0; i < LocaleTags.Length; i++)
        {
            yield return FuzzSeed.FromText($"locale-{i}", LocaleTags[i]);
        }
    }
}
