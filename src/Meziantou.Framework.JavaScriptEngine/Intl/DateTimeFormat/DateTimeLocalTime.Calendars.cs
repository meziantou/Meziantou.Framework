using System.Collections.Concurrent;
using System.Globalization;
using Meziantou.Framework.JavaScriptEngine;

namespace Meziantou.Framework.Globalization.Cldr;

// The calendars other than the Gregorian calendar come from the calendars of Temporal
internal static partial class DateTimeLocalTimeCalculator
{
    private static readonly ConcurrentDictionary<string, Dictionary<string, int>> EraIndexes = new(StringComparer.Ordinal);
    private static (long StartDays, int Index)[]? s_japaneseEras;

    private static partial bool TrySetCalendarDate(ref DateTimeLocalTime result, string calendar, long isoYear, int isoMonth, int isoDay, long epochDays)
    {
        if (!TemporalCalendars.TryGet(calendar, out var temporalCalendar))
            return false;

        var date = temporalCalendar.IsoToDate(new IsoDate(isoYear, isoMonth, isoDay));
        result.ExtendedYear = date.Year;
        result.Day = date.Day;
        result.IsLeapYear = date.InLeapYear;
        _ = TemporalParser.TryParseMonthCode(date.MonthCode, out var monthNumber, out var isLeapMonth);
        result.Month = monthNumber;
        result.NumericMonth = calendar is "hebrew" ? date.Month : monthNumber;
        result.Era = -1;
        result.Year = date.EraYear ?? date.Year;
        switch (calendar)
        {
            case "chinese" or "dangi":
                result.IsLeapMonth = isLeapMonth;
                result.RelatedYear = date.Year;
                result.CyclicYear = (int)CalendarMath.FloorModulo(date.Year - 4, 60) + 1;
                result.Year = result.CyclicYear.Value;
                break;

            case "hebrew":
                // The CLDR months: 6 is Adar I (M05L), 7 is Adar (Adar II in a leap year), 8 (Nisan) to 13 (Elul)
                result.Month = isLeapMonth ? 6 : monthNumber >= 6 ? monthNumber + 1 : monthNumber;
                result.Era = GetEraIndex(calendar, date.Era);
                break;

            case "japanese":
                SetJapaneseEra(ref result, date, epochDays);
                break;

            default:
                result.Era = GetEraIndex(calendar, date.Era);
                break;
        }

        return true;
    }

    // The eras of the Japanese calendar before Meiji 6 are the eras of CLDR (as ICU), from their first day. The dates
    // before the first era of CLDR (Meiji since CLDR 49, Taika before) use the Gregorian eras (inheritEras).
    private static void SetJapaneseEra(ref DateTimeLocalTime result, CalendarDate date, long epochDays)
    {
        if (date.Era is "ce" or "bce")
        {
            var eras = GetJapaneseEras();
            for (var i = eras.Length - 1; i >= 0; i--)
            {
                if (epochDays >= eras[i].StartDays)
                {
                    result.Era = eras[i].Index;
                    result.Year = date.Year - CalendarMath.YearFromDays(eras[i].StartDays) + 1;
                    return;
                }
            }

            result.Era = GetEraIndex("gregory", date.Era);
            result.IsGregorianEra = true;
            return;
        }

        result.Era = GetEraIndex("japanese", date.Era);
    }

    private static (long StartDays, int Index)[] GetJapaneseEras()
    {
        if (Volatile.Read(ref s_japaneseEras) is { } cached)
            return cached;

        var result = new List<(long, int)>();
        if (CldrSource.Supplemental.GetSection("calendarData") is { } section && section.TryGetNode("japanese/eras", out var node) && node.IsTable)
        {
            var table = node.GetTable();
            for (var i = 0; i < table.Count; i++)
            {
                if (!table.GetValue(i).IsTable || !table.GetValue(i).GetTable().TryGetString("_start", out var start))
                    continue;

                if (!int.TryParse(table.GetKey(i), NumberStyles.None, CultureInfo.InvariantCulture, out var index))
                    continue;

                // "645-6-19", "-660-2-11"
                var negative = start.StartsWith('-', StringComparison.Ordinal);
                var parts = (negative ? start[1..] : start).Split('-');
                if (parts.Length != 3)
                    continue;

                var year = long.Parse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture) * (negative ? -1 : 1);
                var month = int.Parse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture);
                var day = int.Parse(parts[2], NumberStyles.None, CultureInfo.InvariantCulture);
                result.Add((CalendarMath.DaysFromCivil(year, month, day), index));
            }
        }

        result.Sort((a, b) => a.Item1.CompareTo(b.Item1));
        return CldrLazy.InitializeOnce(ref s_japaneseEras, [.. result]);
    }

    /// <summary>Gets the index of an era in the CLDR data of a calendar from its code (supplemental calendarData eras: _code, _aliases).</summary>
    public static int GetEraIndex(string calendar, string? eraCode)
    {
        if (eraCode is null)
            return -1;

        var map = EraIndexes.GetOrAdd(calendar, static calendar => LoadEraIndexes(calendar));
        return map.TryGetValue(eraCode, out var index) ? index : -1;
    }

    private static Dictionary<string, int> LoadEraIndexes(string calendar)
    {
        var cldrCalendar = calendar switch
        {
            "gregory" => "gregorian",
            "ethioaa" => "ethiopic-amete-alem",
            _ => calendar,
        };

        var result = new Dictionary<string, int>(StringComparer.Ordinal);
        if (CldrSource.Supplemental.GetSection("calendarData") is { } section && section.TryGetNode(cldrCalendar + "/eras", out var node) && node.IsTable)
        {
            var table = node.GetTable();
            for (var i = 0; i < table.Count; i++)
            {
                if (!table.GetValue(i).IsTable || !int.TryParse(table.GetKey(i), NumberStyles.None, CultureInfo.InvariantCulture, out var index))
                    continue;

                var era = table.GetValue(i).GetTable();
                if (era.TryGetString("_code", out var code))
                {
                    result.TryAdd(code, index);
                }

                if (era.TryGetString("_aliases", out var aliases))
                {
                    foreach (var alias in aliases.Split(' ', StringSplitOptions.RemoveEmptyEntries))
                    {
                        result.TryAdd(alias, index);
                    }
                }
            }
        }

        return result;
    }
}
