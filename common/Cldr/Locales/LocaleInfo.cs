namespace Meziantou.Framework.Globalization.Cldr;

/// <summary>The data of the locales used by Intl.Locale (maximize, getCalendars, getHourCycles, getWeekInfo...) and Intl.supportedValuesOf.</summary>
internal static partial class LocaleInfo
{
    /// <summary>The calendars of AvailableCalendars (the ones of Intl.Era-monthcode), sorted.</summary>
    public static readonly string[] AvailableCalendars =
    [
        "buddhist", "chinese", "coptic", "dangi", "ethioaa", "ethiopic", "gregory", "hebrew", "indian", "islamic-civil",
        "islamic-tbla", "islamic-umalqura", "iso8601", "japanese", "persian", "roc",
    ];

    private static string[]? s_numberingSystems;
    private static Dictionary<string, List<string>>? s_regionTimeZones;

    /// <summary>Gets the numbering systems with simple digit mappings (the numeric numbering systems of CLDR), sorted.</summary>
    public static string[] NumberingSystems => Volatile.Read(ref s_numberingSystems) ?? CldrLazy.InitializeOnce(ref s_numberingSystems, [.. CldrSource.Supplemental.GetNumericNumberingSystems()]);

    /// <summary>Gets the BCP 47 identifier of a CLDR calendar ("gregorian" -> "gregory").</summary>
    public static string ToBcp47Calendar(string calendar) => calendar switch
    {
        "gregorian" => "gregory",
        "ethiopic-amete-alem" => "ethioaa",
        _ => calendar,
    };

    public static bool IsAvailableCalendar(string calendar) => Array.BinarySearch(AvailableCalendars, calendar, StringComparer.Ordinal) >= 0;

    public static bool IsAvailableNumberingSystem(string numberingSystem) => Array.BinarySearch(NumberingSystems, numberingSystem, StringComparer.Ordinal) >= 0;

    /// <summary>Intl.Locale.prototype.maximize: adds the likely subtags (the extensions are kept).</summary>
    public static void Maximize(LanguageTag tag)
    {
        if (CldrSource.Supplemental.LikelySubtags.TryAddLikelySubtags(new LanguageId(tag.Language, tag.Script, tag.Region), out var maximized))
        {
            tag.Language = maximized.Language;
            tag.Script = maximized.Script;
            tag.Region = maximized.Region;
        }
    }

    /// <summary>Intl.Locale.prototype.minimize: removes the likely subtags, favoring the region (the extensions are kept).</summary>
    public static void Minimize(LanguageTag tag)
    {
        var minimized = CldrSource.Supplemental.LikelySubtags.RemoveLikelySubtags(new LanguageId(tag.Language, tag.Script, tag.Region), favorRegion: true);
        tag.Language = minimized.Language;
        tag.Script = minimized.Script;
        tag.Region = minimized.Region;
    }

    /// <summary>Gets the language id of a locale (its extensions are ignored).</summary>
    public static LanguageId GetLanguageId(LanguageTag tag) => new(tag.Language, tag.Script, tag.Region, string.Join('-', tag.Variants));

    /// <summary>
    /// The region to use for the regional preferences of a locale (RegionPreference): the region of the "rg" override, else
    /// the region subtag, else the region of the "sd" subdivision, else the likely region, else "001". The data may not have
    /// this region: the preferences are then the ones of the world (001).
    /// </summary>
    public static string GetRegionPreference(LanguageTag tag)
    {
        if (GetSubdivisionRegion(tag, "rg") is { } regionOverride)
            return regionOverride;

        if (tag.Region.Length > 0)
            return tag.Region;

        if (GetSubdivisionRegion(tag, "sd") is { } subdivisionRegion)
            return subdivisionRegion;

        var likely = CldrSource.Supplemental.LikelySubtags;
        if (likely.TryAddLikelySubtags(new LanguageId(tag.Language, tag.Script, ""), out var maximized) && maximized.HasRegion)
            return maximized.Region;

        return "001";
    }

    // The region of a "rg" or "sd" keyword ("gbzzzz" or "gbeng" -> "GB"), or null when the value is not a region followed by a
    // suffix of 1 to 4 characters, or when the region is not a regular one. The subdivision itself is not checked: "uszzz9" is "US"
    private static string? GetSubdivisionRegion(LanguageTag tag, string key)
    {
        if (tag.GetKeyword(key) is not { Length: >= 3 and <= 6 } value || value.Contains('-', StringComparison.Ordinal))
            return null;

        var region = value[..2].ToUpperInvariant();
        return CldrSource.Supplemental.IsRegularRegion(region) ? region : null;
    }

    /// <summary>CalendarsOfLocale: the preferred calendars of the region of the locale.</summary>
    public static List<string> GetCalendars(LanguageTag tag)
    {
        var supplemental = CldrSource.Supplemental;
        var result = new List<string>();
        foreach (var calendar in supplemental.GetCalendarPreferences(GetRegionPreference(tag)))
        {
            var name = ToBcp47Calendar(calendar);
            if (IsAvailableCalendar(name) && !result.Contains(name))
            {
                result.Add(name);
            }
        }

        if (result.Count == 0)
        {
            result.Add("gregory");
        }

        return result;
    }

    /// <summary>HourCyclesOfLocale: the preferred hour cycle of the locale.</summary>
    public static List<string> GetHourCycles(LanguageTag tag)
    {
        var supplemental = CldrSource.Supplemental;
        var region = GetRegionPreference(tag);
        var timeData = supplemental.GetTimeData(tag.Language + "-" + region) ?? supplemental.GetTimeData(region) ?? supplemental.GetTimeData("001");
        // The preferred hour cycle only, as ICU (the allowed ones are for the skeletons of the formats)
        var result = new List<string>();
        if (timeData is not null)
        {
            Add(timeData.Preferred);
        }

        if (result.Count == 0)
        {
            result.Add("h23");
        }

        return result;

        void Add(string symbol)
        {
            var hourCycle = symbol.Length == 0 ? null : symbol[0] switch
            {
                'h' => "h12",
                'H' => "h23",
                'K' => "h11",
                'k' => "h24",
                _ => null,
            };

            if (hourCycle is not null && !result.Contains(hourCycle))
            {
                result.Add(hourCycle);
            }
        }
    }

    /// <summary>NumberingSystemsOfLocale: the default numbering system of the locale.</summary>
    public static string GetDefaultNumberingSystem(LanguageTag tag)
    {
        var locale = CldrSource.Locales.FindLocale(GetLanguageId(tag));
        var numberingSystem = locale.GetDefaultNumberingSystem();
        return IsAvailableNumberingSystem(numberingSystem) ? numberingSystem : "latn";
    }

    /// <summary>TimeZonesOfLocale: the primary time zone identifiers of a region, sorted.</summary>
    public static List<string> GetTimeZones(string region)
    {
        var map = Volatile.Read(ref s_regionTimeZones) ?? CldrLazy.InitializeOnce(ref s_regionTimeZones, ComputeRegionTimeZones());
        if (!map.TryGetValue(region, out var zones))
            return [];

        return [.. zones];
    }

    // bcp47/u/tz: the identifiers are "<region><city>" (e.g. "frpar"), or have a "_region"; "_alias" lists the IANA names
    private static Dictionary<string, List<string>> ComputeRegionTimeZones()
    {
        var result = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        var database = TimeZoneDatabase.Default;
        if (CldrSource.Supplemental.GetSection("bcp47") is not { } bcp47 || !bcp47.TryGetNode("u/tz", out var node) || !node.IsTable)
            return result;

        var table = node.GetTable();
        for (var i = 0; i < table.Count; i++)
        {
            var key = table.GetKey(i);
            if (key.StartsWith('_', StringComparison.Ordinal) || !table.GetValue(i).IsTable)
                continue;

            var info = table.GetValue(i).GetTable();
            if (info.TryGetString("_deprecated", out var deprecated) && deprecated is "true")
                continue;

            if (!info.TryGetString("_alias", out var aliases))
                continue;

            string region;
            if (info.TryGetString("_region", out var explicitRegion))
            {
                region = explicitRegion;
            }
            else if (key.Length == 5)
            {
                region = key[..2].ToUpperInvariant();
            }
            else
            {
                continue;
            }

            var alias = aliases.Split(' ')[0];
            if (!database.TryGetTimeZone(alias, out var zone))
                continue;

            if (!result.TryGetValue(region, out var zones))
            {
                zones = [];
                result.Add(region, zones);
            }

            if (!zones.Contains(zone.PrimaryIdentifier))
            {
                zones.Add(zone.PrimaryIdentifier);
            }
        }

        foreach (var zones in result.Values)
        {
            zones.Sort(StringComparer.Ordinal);
        }

        return result;
    }

    /// <summary>TextDirectionOfLocale: "rtl" or "ltr" from the script of the locale (or of its likely subtags), or null when unknown.</summary>
    public static string? GetTextDirection(LanguageTag tag)
    {
        var script = tag.Script;
        if (script.Length == 0)
        {
            var likely = CldrSource.Supplemental.LikelySubtags;
            if (likely.TryAddLikelySubtags(new LanguageId(tag.Language, "", tag.Region), out var maximized))
            {
                script = maximized.Script;
            }
        }

        if (script.Length == 0)
            return null;

        return CldrSource.Supplemental.GetString("scriptMetadata", script) switch
        {
            "YES" => "rtl",
            "NO" => "ltr",
            _ => null,
        };
    }

    /// <summary>WeekInfoOfLocale: the first day (1 = Monday to 7 = Sunday), the minimal number of days of the first week of a year, and the weekend days.</summary>
    public static (int FirstDay, int MinimalDays, List<int> Weekend) GetWeekInfo(LanguageTag tag, string? firstDayOfWeek)
    {
        var data = CldrSource.Supplemental.GetWeekData(GetRegionPreference(tag));
        var firstDay = data.FirstDay;
        var isIso8601 = tag.GetKeyword("ca") is "iso8601";

        // UTS 35 "First Day Overrides": fw, then rg, then the ISO 8601 calendar, whose weeks start on Monday, then the region of the locale
        if (firstDayOfWeek is not null && WeekdayToNumber(firstDayOfWeek) is { } day)
        {
            firstDay = day;
        }
        else if (isIso8601 && GetSubdivisionRegion(tag, "rg") is null)
        {
            firstDay = 1;
        }

        var weekend = new List<int>();
        for (var d = data.WeekendStart; ; d = (d % 7) + 1)
        {
            weekend.Add(d);
            if (d == data.WeekendEnd || weekend.Count == 7)
                break;
        }

        weekend.Sort();
        return (firstDay, isIso8601 ? 4 : data.MinimalDays, weekend);
    }

    /// <summary>WeekdayToUValue(fw): "0" to "7" become "sun" to "sat" (0 and 7 are Sunday); other values are unchanged.</summary>
    public static string WeekdayToUValue(string value) => value switch
    {
        "0" or "7" => "sun",
        "1" => "mon",
        "2" => "tue",
        "3" => "wed",
        "4" => "thu",
        "5" => "fri",
        "6" => "sat",
        _ => value,
    };

    /// <summary>WeekdayUValueToNumber(fw)</summary>
    public static int? WeekdayToNumber(string value) => value switch
    {
        "mon" => 1,
        "tue" => 2,
        "wed" => 3,
        "thu" => 4,
        "fri" => 5,
        "sat" => 6,
        "sun" => 7,
        _ => null,
    };
}
