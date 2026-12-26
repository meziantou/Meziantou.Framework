using System.Collections.Concurrent;
using System.Globalization;
using Meziantou.Framework.Globalization.Cldr;

namespace Meziantou.Framework.Globalization;

/// <summary>
/// Formats a list of items as text in a locale ("a, b, and c", "a, b ou c"), with the data of the Unicode CLDR.
/// The instances are immutable and thread-safe.
/// </summary>
/// <example>
/// <code xmlns:ref="urn:meziantou:file-referencer" ref:source="../../tests/Meziantou.Framework.Globalization.Lists.Tests/ListFormatterTests.cs" ref:region="ListFormatter_Usage" ref:dedent="true">
/// var formatter = ListFormatter.Get("en");
/// Assert.Equal("apples, pears, and plums", formatter.Format("apples", "pears", "plums"));
///
/// var french = ListFormatter.Get("fr", ListType.Disjunction);
/// Assert.Equal("pommes, poires ou prunes", french.Format("pommes", "poires", "prunes"));
/// </code>
/// </example>
public sealed class ListFormatter
{
    private static readonly ConcurrentDictionary<(string Locale, ListType Type, ListStyle Style), ListFormatter> Cache = new();

    private readonly Cldr.ListPatterns _patterns;

    private ListFormatter(CldrLocale locale, ListType type, ListStyle style)
    {
        Locale = locale.Name;
        Type = type;
        Style = style;
        _patterns = new Cldr.ListPatterns(locale, GetTypeName(type), GetStyleName(style));
    }

    /// <summary>Gets the version of the Unicode CLDR the data comes from.</summary>
    public static string CldrVersion => CldrPackageData.CldrVersion;

    /// <summary>
    /// Gets the name of the locale whose data is used, in the CLDR (<c>fr</c>, <c>en-001</c>, <c>zh-Hant</c>). It is <c>und</c> (the root) when
    /// no locale matches.
    /// </summary>
    public string Locale { get; }

    /// <summary>Gets the kind of the lists.</summary>
    public ListType Type { get; }

    /// <summary>Gets the length of the separators.</summary>
    public ListStyle Style { get; }

    /// <summary>Gets the patterns that join the items, to give them to code that formats the lists itself.</summary>
    /// <remarks>
    /// In Spanish and Hebrew, <see cref="Format(IEnumerable{string})"/> changes <see cref="ListPatterns.Two"/> and <see cref="ListPatterns.End"/> before some
    /// items: "y" becomes "e" before a word that starts with an "i" sound. The patterns are the ones of the other items.
    /// </remarks>
    /// <example>
    /// <code xmlns:ref="urn:meziantou:file-referencer" ref:source="../../tests/Meziantou.Framework.Globalization.Lists.Tests/ListFormatterTests.cs" ref:region="ListFormatter_Patterns" ref:dedent="true">
    /// var patterns = ListFormatter.Get("en").Patterns;
    /// Assert.Equal("{0} and {1}", patterns.Two);
    /// Assert.Equal("{0}, {1}", patterns.Start);
    /// Assert.Equal("{0}, {1}", patterns.Middle);
    /// Assert.Equal("{0}, and {1}", patterns.End);
    /// </code>
    /// </example>
    public ListPatterns Patterns => new(_patterns.Two, _patterns.Start, _patterns.Middle, _patterns.End);

    /// <summary>Gets the formatter of a locale.</summary>
    /// <param name="locale">
    /// A BCP 47 language tag, such as <c>fr</c>, <c>en-AU</c> or <c>zh-TW</c>. The case is ignored, and <c>_</c> is accepted as a separator.
    /// The data comes from the locale or its nearest parent in the CLDR (<c>en-AU</c> uses <c>en-001</c>, <c>zh-TW</c> uses <c>zh-Hant</c>).
    /// </param>
    /// <param name="type">The kind of the lists.</param>
    /// <param name="style">The length of the separators.</param>
    /// <returns>The formatter. When no locale matches, it uses the data of the root, which separates the items with commas.</returns>
    public static ListFormatter Get(string locale, ListType type = ListType.Conjunction, ListStyle style = ListStyle.Long)
    {
        ArgumentNullException.ThrowIfNull(locale);
        ValidateOptions(type, style);

        var data = CldrPackageData.FindLocale(locale);
        var key = (data.Name, type, style);
        return Cache.TryGetValue(key, out var formatter) ? formatter : Cache.GetOrAdd(key, static (key, data) => new ListFormatter(data, key.Type, key.Style), data);
    }

    /// <summary>Gets the formatter of a culture.</summary>
    /// <param name="culture">The culture. The invariant culture has no language: the formatter uses the data of the root.</param>
    /// <param name="type">The kind of the lists.</param>
    /// <param name="style">The length of the separators.</param>
    /// <returns>The formatter.</returns>
    public static ListFormatter Get(CultureInfo culture, ListType type = ListType.Conjunction, ListStyle style = ListStyle.Long)
    {
        ArgumentNullException.ThrowIfNull(culture);

        return Get(culture.Name, type, style);
    }

    /// <summary>Formats a list.</summary>
    /// <param name="items">The items, in the order to display them.</param>
    /// <returns>The text of the list; an empty string when there is no item.</returns>
    public string Format(params ReadOnlySpan<string> items) => Format(ToList(items));

    /// <summary>Formats a list.</summary>
    /// <param name="items">The items, in the order to display them.</param>
    /// <returns>The text of the list; an empty string when there is no item.</returns>
    public string Format(IEnumerable<string> items) => Format(ToList(items));

    /// <summary>Formats a list into its parts: the items and the separators, so that they can be styled separately.</summary>
    /// <param name="items">The items, in the order to display them.</param>
    /// <returns>The parts of the list; their values make the text of <see cref="Format(IEnumerable{string})"/>.</returns>
    public IReadOnlyList<ListPart> FormatToParts(params ReadOnlySpan<string> items) => FormatToParts(ToList(items));

    /// <summary>Formats a list into its parts: the items and the separators, so that they can be styled separately.</summary>
    /// <param name="items">The items, in the order to display them.</param>
    /// <returns>The parts of the list; their values make the text of <see cref="Format(IEnumerable{string})"/>.</returns>
    public IReadOnlyList<ListPart> FormatToParts(IEnumerable<string> items) => FormatToParts(ToList(items));

    private string Format(List<string> items)
    {
        switch (items.Count)
        {
            case 0:
                return "";
            case 1:
                return items[0];
        }

        var builder = new StringBuilder();
        foreach (var part in ListFormatting.CreatePartsFromList(_patterns, items))
        {
            builder.Append(part.Value);
        }

        return builder.ToString();
    }

    private ListPart[] FormatToParts(List<string> items)
    {
        var parts = ListFormatting.CreatePartsFromList(_patterns, items);
        var result = new ListPart[parts.Count];
        for (var i = 0; i < parts.Count; i++)
        {
            result[i] = new ListPart(parts[i].Type is "element" ? ListPartKind.Element : ListPartKind.Literal, parts[i].Value);
        }

        return result;
    }

    private static List<string> ToList(ReadOnlySpan<string> items)
    {
        var result = new List<string>(items.Length);
        foreach (var item in items)
        {
            result.Add(item ?? throw new ArgumentException("An item of the list is null.", nameof(items)));
        }

        return result;
    }

    private static List<string> ToList(IEnumerable<string> items)
    {
        ArgumentNullException.ThrowIfNull(items);

        var result = new List<string>();
        foreach (var item in items)
        {
            result.Add(item ?? throw new ArgumentException("An item of the list is null.", nameof(items)));
        }

        return result;
    }

    private static void ValidateOptions(ListType type, ListStyle style)
    {
        if (type is not (ListType.Conjunction or ListType.Disjunction or ListType.Unit))
            throw new ArgumentOutOfRangeException(nameof(type), type, "The type of list is not valid.");

        if (style is not (ListStyle.Long or ListStyle.Short or ListStyle.Narrow))
            throw new ArgumentOutOfRangeException(nameof(style), style, "The style of list is not valid.");
    }

    private static string GetTypeName(ListType type) => type switch
    {
        ListType.Disjunction => "disjunction",
        ListType.Unit => "unit",
        _ => "conjunction",
    };

    private static string GetStyleName(ListStyle style) => style switch
    {
        ListStyle.Short => "short",
        ListStyle.Narrow => "narrow",
        _ => "long",
    };
}
