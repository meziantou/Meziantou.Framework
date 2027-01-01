using System.Collections.ObjectModel;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using Meziantou.Framework.Globalization.Cldr;

namespace Meziantou.Framework.Globalization;

/// <summary>
/// A locale identified by a BCP 47 language tag, and its conventions from the Unicode CLDR: the first day of the week,
/// the weekend, the hour cycle, the calendars, the numbering system, the time zones and the direction of the text, as
/// <c>Intl.Locale</c> gives them. The instances are immutable and thread-safe.
/// </summary>
/// <example>
/// <code xmlns:ref="urn:meziantou:file-referencer" ref:source="../../tests/Meziantou.Framework.Globalization.Locales.Tests/LocaleTests.cs" ref:region="Locale_Usage" ref:dedent="true">
/// var us = Locale.Get("en-US");
/// Assert.Equal(DayOfWeek.Sunday, us.FirstDayOfWeek);
/// Assert.Equal(HourCycle.H12, us.HourCycle);
///
/// var france = Locale.Get("fr-FR");
/// Assert.Equal(DayOfWeek.Monday, france.FirstDayOfWeek);
/// Assert.Equal(4, france.MinimalDaysInFirstWeek); // ISO 8601 weeks
/// Assert.Equal(HourCycle.H23, france.HourCycle);
/// Assert.Equal([DayOfWeek.Saturday, DayOfWeek.Sunday], france.Weekend);
/// </code>
/// </example>
public sealed class Locale
{
    private readonly LanguageTag _tag;
    private int _firstDay;
    private int _minimalDays;
    private ReadOnlyCollection<DayOfWeek>? _weekend;
    private ReadOnlyCollection<string>? _calendars;
    private ReadOnlyCollection<string>? _timeZones;

    private Locale(LanguageTag tag)
    {
        _tag = tag;
        Name = tag.ToString();
        BaseName = tag.BaseName;
    }

    /// <summary>Gets the version of the Unicode CLDR the data comes from.</summary>
    public static string CldrVersion => CldrPackageData.CldrVersion;

    /// <summary>Gets the language tag in its canonical form (<c>zh-Hant-TW</c>, <c>he</c> for <c>iw</c>, <c>en-u-ca-gregory</c>), with its extensions.</summary>
    public string Name { get; }

    /// <summary>Gets the language tag without its extensions (<c>en-US</c> for <c>en-US-u-hc-h23</c>).</summary>
    public string BaseName { get; }

    /// <summary>Gets the language subtag (<c>en</c>, <c>zh</c>), or <c>und</c> when the language is unknown.</summary>
    public string Language => _tag.Language;

    /// <summary>Gets the script subtag (<c>Hant</c>), or <see langword="null"/> when the tag has none.</summary>
    public string? Script => _tag.Script.Length > 0 ? _tag.Script : null;

    /// <summary>Gets the region subtag (<c>US</c>, <c>419</c>), or <see langword="null"/> when the tag has none.</summary>
    public string? Region => _tag.Region.Length > 0 ? _tag.Region : null;

    /// <summary>Gets the first day of the week: the <c>fw</c> keyword of the tag (<c>en-US-u-fw-mon</c>), or the convention of the region of its <c>rg</c> keyword (<c>en-US-u-rg-gbzzzz</c>), or Monday for the ISO 8601 calendar (<c>en-US-u-ca-iso8601</c>), or the convention of the region of the locale.</summary>
    public DayOfWeek FirstDayOfWeek
    {
        get
        {
            EnsureWeekInfo();
            return ToDayOfWeek(_firstDay);
        }
    }

    /// <summary>Gets the minimal number of days of the first week of a year (1 when the first week is the one that contains January 1, 4 for the ISO 8601 weeks, and for the locales with the ISO 8601 calendar: <c>en-US-u-ca-iso8601</c>).</summary>
    public int MinimalDaysInFirstWeek
    {
        get
        {
            EnsureWeekInfo();
            return _minimalDays;
        }
    }

    /// <summary>Gets the days of the weekend, from Monday to Sunday (Saturday and Sunday in most regions, Friday and Saturday in Saudi Arabia).</summary>
    public IReadOnlyList<DayOfWeek> Weekend
    {
        get
        {
            EnsureWeekInfo();
            return _weekend!;
        }
    }

    /// <summary>Gets the hour cycle: the <c>hc</c> keyword of the tag (<c>en-US-u-hc-h23</c>), or the preferred one of the locale when the tag has no supported <c>hc</c> keyword.</summary>
    public HourCycle HourCycle => ParseHourCycle(_tag.GetKeyword("hc")) ?? ParseHourCycle(LocaleInfo.GetHourCycles(_tag)[0]) ?? HourCycle.H23;

    /// <summary>
    /// Gets the calendars of the locale, the preferred one first (<c>gregory</c>, <c>islamic-umalqura</c>...): the <c>ca</c> keyword of the tag,
    /// or the preferences of its region when the tag has no <c>ca</c> keyword or the keyword has no value.
    /// </summary>
    public IReadOnlyList<string> Calendars => _calendars ??= Array.AsReadOnly(_tag.GetKeyword("ca") is { Length: > 0 } calendar ? [calendar] : LocaleInfo.GetCalendars(_tag).ToArray());

    /// <summary>
    /// Gets the numbering system of the digits (<c>latn</c>, <c>arab</c>, <c>deva</c>...): the <c>nu</c> keyword of the tag, or the default
    /// one of the locale when the tag has no <c>nu</c> keyword or the keyword has no value.
    /// </summary>
    public string NumberingSystem => _tag.GetKeyword("nu") is { Length: > 0 } numberingSystem ? numberingSystem : LocaleInfo.GetDefaultNumberingSystem(_tag);

    /// <summary>
    /// Gets the time zones of the region of the locale, as IANA identifiers sorted by name (<c>Europe/Paris</c>), or an empty list when
    /// the tag has no region.
    /// </summary>
    public IReadOnlyList<string> TimeZones => _timeZones ??= _tag.Region.Length == 0 ? ReadOnlyCollection<string>.Empty : Array.AsReadOnly(LocaleInfo.GetTimeZones(_tag.Region).ToArray());

    /// <summary>Gets whether the script of the locale is written from right to left (Arabic, Hebrew...). The script comes from the likely subtags when the tag has none.</summary>
    public bool IsRightToLeft => LocaleInfo.GetTextDirection(_tag) is "rtl";

    /// <summary>Gets a locale.</summary>
    /// <param name="name">A BCP 47 language tag, such as <c>fr</c>, <c>en-AU</c> or <c>zh-Hant-TW-u-ca-roc</c>. The case is ignored, and <c>_</c> is accepted as a separator.</param>
    /// <returns>The locale, whose <see cref="Name"/> is the canonical form of the tag.</returns>
    /// <exception cref="ArgumentException"><paramref name="name"/> is not a well-formed language tag.</exception>
    public static Locale Get(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        if (!TryGet(name, out var locale))
            throw new ArgumentException($"'{name}' is not a well-formed BCP 47 language tag", nameof(name));

        return locale;
    }

    /// <summary>Gets the locale of a culture.</summary>
    /// <param name="culture">The culture. The invariant culture has no language: its locale is <c>und</c>.</param>
    /// <returns>The locale.</returns>
    /// <exception cref="ArgumentException">The name of the culture is not a well-formed language tag (a custom culture).</exception>
    public static Locale Get(CultureInfo culture)
    {
        ArgumentNullException.ThrowIfNull(culture);

        return Get(culture.Name.Length == 0 ? "und" : culture.Name);
    }

    /// <summary>Gets a locale, if the language tag is well-formed.</summary>
    /// <param name="name">A BCP 47 language tag. The case is ignored, and <c>_</c> is accepted as a separator.</param>
    /// <param name="locale">The locale, or <see langword="null"/> when <paramref name="name"/> is not a well-formed language tag.</param>
    /// <returns><see langword="true"/> when the tag is well-formed.</returns>
    public static bool TryGet([NotNullWhen(true)] string? name, [NotNullWhen(true)] out Locale? locale)
    {
        locale = null;
        if (name is null || LanguageTag.Parse(name.Replace('_', '-')) is not { } tag)
            return false;

        tag.Canonicalize();
        locale = new Locale(tag);
        return true;
    }

    /// <summary>Adds the likely script and region (<c>zh-TW</c> becomes <c>zh-Hant-TW</c>, <c>en</c> becomes <c>en-Latn-US</c>). The extensions are kept.</summary>
    /// <returns>The maximized locale.</returns>
    public Locale Maximize()
    {
        var tag = _tag.Clone();
        LocaleInfo.Maximize(tag);
        return new Locale(tag);
    }

    /// <summary>Removes the subtags that the likely subtags would add back (<c>zh-Hant-TW</c> becomes <c>zh-TW</c>, <c>en-Latn-US</c> becomes <c>en</c>). The extensions are kept.</summary>
    /// <returns>The minimized locale.</returns>
    public Locale Minimize()
    {
        var tag = _tag.Clone();
        LocaleInfo.Minimize(tag);
        return new Locale(tag);
    }

    /// <summary>Returns <see cref="Name"/>.</summary>
    /// <returns>The canonical language tag.</returns>
    public override string ToString() => Name;

    private void EnsureWeekInfo()
    {
        if (Volatile.Read(ref _weekend) is not null)
            return;

        var (firstDay, minimalDays, weekend) = LocaleInfo.GetWeekInfo(_tag, _tag.GetKeyword("fw"));
        _firstDay = firstDay;
        _minimalDays = minimalDays;
        Volatile.Write(ref _weekend, Array.AsReadOnly(weekend.Select(ToDayOfWeek).ToArray()));
    }

    // 1 (Monday) to 7 (Sunday)
    private static DayOfWeek ToDayOfWeek(int day) => (DayOfWeek)(day % 7);

    private static HourCycle? ParseHourCycle(string? value) => value switch
    {
        "h11" => HourCycle.H11,
        "h12" => HourCycle.H12,
        "h23" => HourCycle.H23,
        "h24" => HourCycle.H24,
        _ => null,
    };
}
