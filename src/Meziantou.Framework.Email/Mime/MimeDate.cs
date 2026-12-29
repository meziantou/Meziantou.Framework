using System.Globalization;

namespace Meziantou.Framework.Email.Internals;

/// <summary>Parses and formats the dates of the headers ([RFC 5322] 3.3, with the obsolete syntax of 4.3).</summary>
internal static class MimeDate
{
    private static readonly string[] Months = ["jan", "feb", "mar", "apr", "may", "jun", "jul", "aug", "sep", "oct", "nov", "dec"];

    public static string Format(DateTimeOffset value)
    {
        var offset = value.Offset;
        var sign = offset < TimeSpan.Zero ? '-' : '+';
        offset = offset.Duration();
        return value.ToString("ddd, d MMM yyyy HH':'mm':'ss ", CultureInfo.InvariantCulture) + sign + offset.Hours.ToString("00", CultureInfo.InvariantCulture) + offset.Minutes.ToString("00", CultureInfo.InvariantCulture);
    }

    /// <summary>Parses a date such as <c>Tue, 1 Jul 2003 10:52:37 +0200</c>, leniently.</summary>
    public static DateTimeOffset? Parse(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        int? day = null;
        int? month = null;
        int? year = null;
        TimeSpan? time = null;
        TimeSpan offset = TimeSpan.Zero;

        // Words and numbers, without the comments and the punctuation
        var tokenizer = new MimeTokenizer(value);
        while (true)
        {
            tokenizer.SkipCfws();
            if (tokenizer.IsAtEnd)
            {
                break;
            }

            if (tokenizer.Current is ',')
            {
                tokenizer.Position++;
                continue;
            }

            var token = tokenizer.ReadTokenSpan(",");
            if (token.Length == 0)
            {
                tokenizer.Position++;
                continue;
            }

            if (time is null && token.Contains(':'))
            {
                time = ParseTime(token);
                continue;
            }

            if (token.Length == 5 && token[0] is '+' or '-' && TryParseNumber(token[1..], out var zone))
            {
                var hours = zone / 100;
                var minutes = zone % 100;
                if (hours <= 14 && minutes < 60)
                {
                    offset = new TimeSpan(hours, minutes, 0) * (token[0] == '-' ? -1 : 1);
                }

                continue;
            }

            if (month is null && token.Length >= 3 && char.IsLetter(token[0]) && GetMonth(token) is { } monthNumber)
            {
                month = monthNumber;
                continue;
            }

            if (TryParseNumber(token, out var number))
            {
                if (day is null && number is >= 1 and <= 31 && token.Length <= 2)
                {
                    day = number;
                }
                else if (year is null)
                {
                    // Two-digit and three-digit years ([RFC 5322] 4.3)
                    year = token.Length switch
                    {
                        <= 2 => number < 50 ? 2000 + number : 1900 + number,
                        3 => 1900 + number,
                        _ => number,
                    };
                }

                continue;
            }

            if (GetObsoleteZone(token) is { } obsolete)
            {
                offset = obsolete;
            }
        }

        if (day is null || month is null || year is null || year < 1 || year > 9999 || day > DateTime.DaysInMonth(year.Value, month.Value))
        {
            return null;
        }

        try
        {
            return new DateTimeOffset(year.Value, month.Value, day.Value, 0, 0, 0, offset) + (time ?? TimeSpan.Zero);
        }
        catch (ArgumentOutOfRangeException)
        {
            return null;
        }
    }

    /// <summary>Parses a time such as <c>10:52:37</c>, with optional seconds whose fraction is ignored.</summary>
    private static TimeSpan? ParseTime(ReadOnlySpan<char> token)
    {
        Span<Range> parts = stackalloc Range[4];
        var count = token.Split(parts, ':');
        if (count is not (2 or 3) || !TryParseNumber(token[parts[0]], out var hour) || !TryParseNumber(token[parts[1]], out var minute))
        {
            return null;
        }

        var second = 0;
        if (count == 3)
        {
            var text = token[parts[2]];
            var dot = text.IndexOf('.');
            if (!TryParseNumber(dot < 0 ? text : text[..dot], out second))
            {
                second = 0;
            }
        }

        return hour < 24 && minute < 60 && second <= 60 ? new TimeSpan(hour, minute, Math.Min(second, 59)) : null;
    }

    private static bool TryParseNumber(ReadOnlySpan<char> text, out int value) => int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out value);

    private static int? GetMonth(ReadOnlySpan<char> token)
    {
        for (var i = 0; i < Months.Length; i++)
        {
            if (token.StartsWith(Months[i], StringComparison.OrdinalIgnoreCase))
            {
                return i + 1;
            }
        }

        return null;
    }

    private static TimeSpan? GetObsoleteZone(ReadOnlySpan<char> token)
    {
        Span<char> zone = stackalloc char[3];
        var length = token.ToUpperInvariant(zone);
        if (length < 0)
        {
            // Longer than the names of the zones
            return null;
        }

        return zone[..length] switch
        {
            "UT" or "UTC" or "GMT" or "Z" => TimeSpan.Zero,
            "EST" => TimeSpan.FromHours(-5),
            "EDT" => TimeSpan.FromHours(-4),
            "CST" => TimeSpan.FromHours(-6),
            "CDT" => TimeSpan.FromHours(-5),
            "MST" => TimeSpan.FromHours(-7),
            "MDT" => TimeSpan.FromHours(-6),
            "PST" => TimeSpan.FromHours(-8),
            "PDT" => TimeSpan.FromHours(-7),
            _ => null,
        };
    }
}
