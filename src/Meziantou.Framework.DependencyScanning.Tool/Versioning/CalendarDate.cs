namespace Meziantou.Framework.DependencyScanning.Tool;

/// <summary>
/// Detects the tags that are a date, such as <c>20261128</c>. They look like a version with a single number, which is
/// greater than any real one, but they are usually snapshots.
/// </summary>
internal static class CalendarDate
{
    /// <summary>Whether <paramref name="candidate"/> is a date and <paramref name="current"/> is not written in the same way.</summary>
    /// <param name="current">The first number of the current version.</param>
    /// <param name="candidate">The first number of the candidate version.</param>
    public static bool IsChangeToDate(int current, int candidate)
    {
        var candidateFormat = GetFormat(candidate);
        return candidateFormat is not null && candidateFormat != GetFormat(current);
    }

    private static string? GetFormat(int value)
    {
        foreach (var format in (ReadOnlySpan<string>)["yyyyMMdd", "yyyyMM"])
        {
            if (DateOnly.TryParseExact(value.ToString(CultureInfo.InvariantCulture), format, CultureInfo.InvariantCulture, DateTimeStyles.None, out var date) && date.Year is >= 1900 and < 2100)
                return format;
        }

        return null;
    }
}
