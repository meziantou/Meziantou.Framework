using Meziantou.Framework.Fuzzing;

namespace Meziantou.Framework.Globalization.Fuzz;

/// <summary>The locales: the parsing and the canonicalization of the language tags, and the conventions of the locales.</summary>
public static class LocaleFuzzTargets
{
    private static readonly string[] Tags =
    [
        "en", "en-US", "fr-FR", "ar-SA", "zh-TW", "zh-Hant-TW", "iw_il", "EN-latn-us-U-CA-GREGORY", "en-US-u-fw-mon-hc-h23", "und", "und-Arab",
        "mo", "sh", "no", "en-GB-u-rg-uszzzz", "fr-u-sd-cazzzz", "en-US-u-rg-gbeng", "ar-SA-u-rg-gbzzzz", "en-SA-u-rg-aqzzzz", "en-US-u-rg-gb", "en-US-u-rg-gbabcde",
        "en-US-u-rg-gbeng-gbsct", "en-US-u-rg-xxzzzz", "en-US-u-rg-419zzzz", "en-u-sd-xxxx", "en-u-sd-uszzz9", "en-u-sd-gbeng", "en-US-u-ca-iso8601", "en-US-u-ca-iso8601-fw-sun",
        "en-US-u-ca-iso8601-rg-uszzzz", "sl-rozaj-biske-1994", "en-a-bbb-x-private", "de-t-en-us", "x-private", "", "e",
        "en--US", "en-US-", "i-klingon", "en-a-b", "root", "en-u-ca", "art-lojban", "zh-min-nan", "es-419", "sr-Latn-RS",
        "en-" + string.Join('-', Enumerable.Range(0, 40).Select(i => $"vari{1000 + i}")), "en-u-" + string.Join('-', Enumerable.Range(0, 40).Select(i => $"attr{i}")),
    ];

    private static readonly string[] Tokens = ["-", "_", "u", "t", "x", "ca", "hc", "fw", "nu", "rg", "sd", "Latn", "Hant", "US", "419", "und", "gregory", "iso8601", "h23", "mon", "gbeng", "gbzzzz", "uszzzz", "xxzzzz"];

    // The regular regions of the CLDR (common/validity/region.xml)
    private static readonly HashSet<string> Regions = new((
        "ac ad ae af ag ai al am ao aq ar as at au aw ax az ba bb bd be bf bg bh bi bj bl bm bn bo bq br bs bt bv bw by bz ca cc cd cf cg ch ci ck cl cm cn co " +
        "cp cq cr cu cv cw cx cy cz de dg dj dk dm do dz ea ec ee eg eh er es et fi fj fk fm fo fr ga gb gd ge gf gg gh gi gl gm gn gp gq gr gs gt gu gw gy hk " +
        "hm hn hr ht hu ic id ie il im in io iq ir is it je jm jo jp ke kg kh ki km kn kp kr kw ky kz la lb lc li lk lr ls lt lu lv ly ma mc md me mf mg mh mk " +
        "ml mm mn mo mp mq mr ms mt mu mv mw mx my mz na nc ne nf ng ni nl no np nr nu nz om pa pe pf pg ph pk pl pm pn pr ps pt pw py qa re ro rs ru rw sa sb " +
        "sc sd se sg sh si sj sk sl sm sn so sr ss st sv sx sy sz ta tc td tf tg th tj tk tl tm tn to tr tt tv tw tz ua ug um us uy uz va vc ve vg vi vn vu wf " +
        "ws xk ye yt za zm zw").Split(' '), StringComparer.Ordinal);

    /// <summary>
    /// The input is a language tag. A well-formed tag gives a locale whose name is canonical (parsing it again gives the same name), whose
    /// maximized and minimized forms are stable, whose conventions are in range and follow the keywords of the tag; another tag is rejected by Get and TryGet.
    /// </summary>
    [FuzzTarget("locale-tag", MaxLength = 1024)]
    [FuzzSeedSource(nameof(GetSeeds))]
    [FuzzDictionary(nameof(Tokens))]
    internal static void Tag(string text)
    {
        if (!Locale.TryGet(text, out var locale))
        {
            try
            {
                _ = Locale.Get(text);
                FuzzAssert.Fail("Get accepts a tag that TryGet rejects");
            }
            catch (ArgumentException)
            {
            }

            return;
        }

        FuzzAssert.Equal(locale.Name, Locale.Get(locale.Name).Name, "The name is not canonical");
        FuzzAssert.True(locale.Name.StartsWith(locale.BaseName, StringComparison.Ordinal), "The base name is not a prefix of the name");
        FuzzAssert.Equal(locale.Name, locale.ToString(), "ToString differs from the name");

        var maximized = locale.Maximize();
        FuzzAssert.Equal(maximized.Name, maximized.Maximize().Name, "Maximize is not idempotent");
        var minimized = locale.Minimize();
        FuzzAssert.Equal(minimized.Name, minimized.Minimize().Name, "Minimize is not idempotent");

        FuzzAssert.True(Enum.IsDefined(locale.FirstDayOfWeek), "The first day is not a day");
        FuzzAssert.True(locale.MinimalDaysInFirstWeek is >= 1 and <= 7, "The minimal days are out of range");
        FuzzAssert.True(locale.Weekend.Count is >= 1 and <= 7, "The weekend is empty");
        FuzzAssert.True(locale.Weekend.Distinct().Count() == locale.Weekend.Count, "A day of the weekend is repeated");
        FuzzAssert.True(Enum.IsDefined(locale.HourCycle), "The hour cycle is not defined");
        FuzzAssert.True(locale.Calendars.Count > 0, "There is no calendar");
        FuzzAssert.True(locale.NumberingSystem.Length > 0, "There is no numbering system");
        FuzzAssert.True(locale.TimeZones.SequenceEqual(locale.TimeZones.Order(StringComparer.Ordinal)), "The time zones are not sorted");
        FuzzAssert.True(locale.Region is not null || locale.TimeZones.Count == 0, "A locale without region has time zones");
        _ = locale.IsRightToLeft;
        CheckOverrides(locale);
    }

    // The "rg", "sd" and "ca" keywords of the tag
    private static void CheckOverrides(Locale locale)
    {
        var regionOverride = GetKeyword(locale.Name, "rg");
        if (regionOverride is not null)
        {
            // A known region and a suffix give the conventions of this region, whatever the suffix; another value is ignored
            var region = GetSubdivisionRegion(regionOverride);
            CheckSameConventions(locale, ReplaceKeyword(locale.Name, "rg", region is null ? null : region + "zzzz"), "The region override is not applied or not ignored");
            if (region is not null && GetKeyword(locale.Name, "ca") is null)
            {
                var regionLocale = Locale.Get("und-" + region);
                FuzzAssert.True(locale.Calendars.SequenceEqual(regionLocale.Calendars), "The calendars are not the ones of the region override");
                FuzzAssert.True(locale.Weekend.SequenceEqual(regionLocale.Weekend), "The weekend is not the one of the region override");
                FuzzAssert.True(locale.MinimalDaysInFirstWeek == regionLocale.MinimalDaysInFirstWeek, "The minimal days are not the ones of the region override");
            }
        }

        if (GetKeyword(locale.Name, "sd") is { } subdivision && GetSubdivisionRegion(subdivision) is null)
            CheckSameConventions(locale, ReplaceKeyword(locale.Name, "sd", value: null), "An invalid subdivision changes the conventions");

        if (GetKeyword(locale.Name, "ca") is "iso8601")
        {
            FuzzAssert.True(locale.MinimalDaysInFirstWeek == 4, "The minimal days of the ISO 8601 calendar are not 4");
            if (GetKeyword(locale.Name, "fw") is not ("mon" or "tue" or "wed" or "thu" or "fri" or "sat" or "sun") && (regionOverride is null || GetSubdivisionRegion(regionOverride) is null))
                FuzzAssert.True(locale.FirstDayOfWeek is DayOfWeek.Monday, "The weeks of the ISO 8601 calendar do not start on Monday");
        }
    }

    private static void CheckSameConventions(Locale expected, string name, string message)
    {
        var locale = Locale.Get(name);
        FuzzAssert.True(expected.FirstDayOfWeek == locale.FirstDayOfWeek, message);
        FuzzAssert.True(expected.MinimalDaysInFirstWeek == locale.MinimalDaysInFirstWeek, message);
        FuzzAssert.True(expected.Weekend.SequenceEqual(locale.Weekend), message);
        FuzzAssert.True(expected.HourCycle == locale.HourCycle, message);
        FuzzAssert.True(expected.Calendars.SequenceEqual(locale.Calendars), message);
    }

    // The region of the value of "rg" or "sd", or null when it is not a region with a name in CLDR followed by 1 to 4 characters
    private static string? GetSubdivisionRegion(string value)
        => value.Length is >= 3 and <= 6 && !value.Contains('-', StringComparison.Ordinal) && Regions.Contains(value[..2]) ? value[..2] : null;

    private static string? GetKeyword(string name, string key) => FindKeyword(name.Split('-'), key) is var (start, end) ? string.Join('-', name.Split('-')[(start + 1)..end]) : null;

    // Replaces the value of a keyword of a canonical name, or removes the keyword when the value is null
    private static string ReplaceKeyword(string name, string key, string? value)
    {
        var subtags = name.Split('-');
        var (start, end) = FindKeyword(subtags, key)!.Value;
        string[] keyword = value is null ? [] : [key, value];

        // The extension is removed with its last keyword
        if (value is null && subtags[start - 1] is "u" && (end == subtags.Length || subtags[end].Length == 1))
        {
            start--;
        }

        return string.Join('-', [.. subtags[..start], .. keyword, .. subtags[end..]]);
    }

    // The positions of the key of a keyword of the Unicode extension and of the end of its value
    private static (int Start, int End)? FindKeyword(string[] subtags, string key)
    {
        var singleton = Array.FindIndex(subtags, 1, subtag => subtag is "u" or "x");
        if (singleton < 0 || subtags[singleton] is "x")
            return null;

        for (var start = singleton + 1; start < subtags.Length && subtags[start].Length > 1; start++)
        {
            if (subtags[start] != key)
                continue;

            var end = start + 1;
            while (end < subtags.Length && subtags[end].Length > 2)
            {
                end++;
            }

            return (start, end);
        }

        return null;
    }

    private static IEnumerable<(string Name, byte[] Data)> GetSeeds()
    {
        for (var i = 0; i < Tags.Length; i++)
        {
            yield return FuzzSeed.FromText($"tag-{i}", Tags[i]);
        }
    }
}
