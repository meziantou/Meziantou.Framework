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

    private static IEnumerable<(string Name, byte[] Data)> GetSeeds()
    {
        for (var i = 0; i < Lists.Length; i++)
        {
            yield return FuzzSeed.FromText($"list-{i}", [(byte)(i * 7)], Lists[i]);
        }
    }
}
