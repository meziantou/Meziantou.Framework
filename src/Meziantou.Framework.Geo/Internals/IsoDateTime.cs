using System.Globalization;

namespace Meziantou.Framework.Geo.Internals;

/// <summary>Reads the dates and times of the text formats, such as <c>2024-05-01T07:30:00Z</c>.</summary>
internal static class IsoDateTime
{
    /// <summary>
    /// Parses a date, with or without a time, in ISO 8601. The time is in UTC when the text does not say its offset.
    /// </summary>
    /// <remarks>
    /// The text must have a full date: <see cref="DateTimeOffset.TryParse(string, IFormatProvider, DateTimeStyles, out DateTimeOffset)"/>
    /// completes a partial one with the current day or year, so <c>10:30</c> or <c>12.5</c> would give a value that depends
    /// on the day the program runs.
    /// </remarks>
    public static bool TryParse(string? text, out DateTimeOffset value)
    {
        var trimmed = text.AsSpan().Trim();
        if (!StartsWithFullDate(trimmed))
        {
            value = default;
            return false;
        }

        return DateTimeOffset.TryParse(trimmed, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out value);
    }

    // yyyy-MM-dd, then the end of the text or a separator and the time
    private static bool StartsWithFullDate(ReadOnlySpan<char> text)
    {
        if (text.Length < 10 || text[4] is not '-' || text[7] is not '-')
            return false;

        foreach (var index in (ReadOnlySpan<int>)[0, 1, 2, 3, 5, 6, 8, 9])
        {
            if (!char.IsAsciiDigit(text[index]))
                return false;
        }

        return text.Length is 10 || (text[10] is 'T' or 't' or ' ' && text.Length > 11 && char.IsAsciiDigit(text[11]));
    }
}
