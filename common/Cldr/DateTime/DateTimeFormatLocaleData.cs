using System.Collections.Concurrent;

namespace Meziantou.Framework.Globalization.Cldr;

/// <summary>The hour cycles of a locale ([[LocaleData]].[[hourCycle]], [[hourCycle12]] and [[hourCycle24]]).</summary>
internal static class DateTimeFormatLocaleData
{
    private static readonly ConcurrentDictionary<string, (string Default, string HourCycle12, string HourCycle24)> HourCycles = new(StringComparer.Ordinal);

    /// <summary>Gets the hour cycles of a locale from the time data of its region (preferred, then the first allowed 12-hour and 24-hour cycles).</summary>
    public static (string Default, string HourCycle12, string HourCycle24) GetHourCycles(string locale)
    {
        return HourCycles.GetOrAdd(locale, static locale =>
        {
            var supplemental = CldrSource.Supplemental;
            var tag = LanguageTag.Parse(locale) ?? LanguageTag.Parse("und")!;
            var region = LocaleInfo.GetRegionPreference(tag, region => supplemental.GetTimeData(region) is not null);
            var timeData = supplemental.GetTimeData(tag.Language + "-" + region) ?? supplemental.GetTimeData(tag.Language + "_" + region) ?? supplemental.GetTimeData(region) ?? supplemental.GetTimeData("001");
            var preferred = ToHourCycle(timeData?.Preferred) ?? "h23";
            string? hourCycle12 = null;
            string? hourCycle24 = null;
            if (timeData is not null)
            {
                foreach (var allowed in timeData.Allowed)
                {
                    var hourCycle = ToHourCycle(allowed);
                    if (hourCycle is "h11" or "h12")
                    {
                        hourCycle12 ??= hourCycle;
                    }
                    else if (hourCycle is "h23" or "h24")
                    {
                        hourCycle24 ??= hourCycle;
                    }
                }
            }

            if (preferred is "h11" or "h12")
            {
                hourCycle12 = preferred;
            }
            else
            {
                hourCycle24 = preferred;
            }

            return (preferred, hourCycle12 ?? "h12", hourCycle24 ?? "h23");
        });
    }

    /// <summary>Gets the preferred hour cycle of a locale.</summary>
    public static string GetDefaultHourCycle(string locale) => GetHourCycles(locale).Default;

    private static string? ToHourCycle(string? symbol) => string.IsNullOrEmpty(symbol) ? null : DateTimePattern.GetHourCycle(symbol[0]);
}
