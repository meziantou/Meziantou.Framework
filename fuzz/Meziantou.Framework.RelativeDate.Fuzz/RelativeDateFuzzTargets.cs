using System.Globalization;
using Meziantou.Framework.Fuzzing;

namespace Meziantou.Framework.RelativeDateFuzz;

/// <summary>The local and the UTC readings of a date give the same <see cref="RelativeDate"/>, whatever the time zone.</summary>
public static class RelativeDateFuzzTargets
{
    private static readonly string[] TimeZoneIds =
    [
        "Europe/Paris", "America/New_York", "Pacific/Apia", "Australia/Lord_Howe", "America/Juneau", "Europe/Dublin",
        "Africa/Casablanca", "Asia/Tokyo", "Pacific/Kiritimati",
    ];

    private static readonly string[] Dates =
    [
        "2010-09-26T00:30:00", "2011-12-30T12:00:00", "2018-03-25T02:00:00", "2018-03-25T02:59:59", "2018-06-15T10:00:00",
        "2024-10-06T02:15:00", "2024-11-03T01:30:00", "1969-04-27T02:30:00", "0001-01-01T00:00:00", "9999-12-31T23:59:59",
    ];

    private static readonly string[] LocalTokens = ["T", "-", ":", "00", "30"];

    /// <summary>
    /// The input is a byte that picks the time zone, then a date in the sortable format. The date, read as a local time,
    /// gives the instant the time zone gives, or the offset before the gap when a transition skips it.
    /// </summary>
    [FuzzTarget("relative-date-local")]
    [FuzzSeedSource(nameof(GetSeeds))]
    [FuzzDictionary(nameof(Dates))]
    [FuzzDictionary(nameof(LocalTokens))]
    internal static void LocalTarget(byte idIndex, string text)
    {
        var id = FuzzReader.Pick(TimeZoneIds, idIndex);
#pragma warning disable MFGS0001 // Only Windows needs ICU to find an IANA ID, and the target ignores the time zones it does not find
        if (!TimeZoneInfo.TryFindSystemTimeZoneById(id, out var timeZone))
#pragma warning restore MFGS0001
            return;

        if (!DateTime.TryParseExact(text, "s", CultureInfo.InvariantCulture, DateTimeStyles.None, out var time))
            return;

        var local = DateTime.SpecifyKind(time, DateTimeKind.Local);
        var actual = RelativeDate.Get(local, new ZonedTimeProvider(timeZone));
        FuzzAssert.False(string.IsNullOrEmpty(actual.ToString(format: null, CultureInfo.InvariantCulture)), "The text is empty");

        // A local DateTime keeps its occurrence in the system time zone, unless the conversion saturates
        var utc = DateTime.SpecifyKind(time, DateTimeKind.Utc);
        var systemLocal = utc.ToLocalTime();
        if (systemLocal.ToUniversalTime() == utc)
            FuzzAssert.Equal(RelativeDate.Get(utc), RelativeDate.Get(systemLocal), $"The system local time of {time:s} is another instant");

        if (timeZone.Equals(TimeZoneInfo.Local))
            return;

        var valid = time;
        while (timeZone.IsInvalidTime(valid))
        {
            valid = valid.AddMinutes(-1);
        }

        var expected = TimeZoneInfo.ConvertTimeToUtc(valid, timeZone) + (time - valid);
        FuzzAssert.Equal(RelativeDate.Get(expected), actual, $"{time:s} in {id} is not {expected:s}Z");
    }

    private static IEnumerable<(string Name, byte[] Data)> GetSeeds()
    {
        for (var zone = 0; zone < TimeZoneIds.Length; zone++)
        {
            foreach (var date in Dates)
            {
                yield return FuzzSeed.FromText(string.Create(CultureInfo.InvariantCulture, $"zone-{zone}-{date.Replace(':', '-')}"), [(byte)zone], date);
            }
        }
    }

    private sealed class ZonedTimeProvider(TimeZoneInfo timeZone) : TimeProvider
    {
        public override TimeZoneInfo LocalTimeZone => timeZone;
    }
}
