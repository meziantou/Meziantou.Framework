using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;

namespace Meziantou.Framework.Toml.Helpers;

// Parses the RFC 3339 dates and times of TOML 1.1 from UTF-8 text:
//   full-date      = 4DIGIT "-" 2DIGIT "-" 2DIGIT
//   partial-time   = 2DIGIT ":" 2DIGIT [ ":" 2DIGIT [ "." 1*DIGIT ] ]   (the seconds are optional since TOML 1.1)
//   time-offset    = "Z" / ( "+" / "-" ) 2DIGIT ":" 2DIGIT
//   offset-date-time = full-date ( "T" / " " ) partial-time time-offset
//   local-date-time  = full-date ( "T" / " " ) partial-time
//   local-date       = full-date
//   local-time       = partial-time
internal static class TomlDateTimeParser
{
    // .NET stores 7 fractional digits (ticks): more precision is truncated, as TOML requires
    public const int MaxFractionalSecondDigits = 7;

    // +07:00
    public const int OffsetLength = 6;

    // Every number is checked: the separators, which a short number does not have, are compared first
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool LooksLikeDateTime(ReadOnlySpan<byte> text)
    {
        if (text.Length >= 5 && text[4] == '-' && IsDigit(text[0]) && IsDigit(text[1]) && IsDigit(text[2]) && IsDigit(text[3]))
        {
            return true;
        }

        return text.Length >= 3 && text[2] == ':' && IsDigit(text[0]) && IsDigit(text[1]);
    }

    public static bool IsFullDate(ReadOnlySpan<byte> text)
    {
        return text.Length == 10 && TryReadFullDate(text, out _);
    }

    // The text can continue after the date
    private static bool TryReadFullDate(ReadOnlySpan<byte> text, out (int Year, int Month, int Day) date)
    {
        if (text.Length >= 10 &&
            TryReadTwoDigits(text, 0, out var century) && TryReadTwoDigits(text, 2, out var yearOfCentury) && text[4] == '-' &&
            TryReadTwoDigits(text, 5, out var month) && text[7] == '-' &&
            TryReadTwoDigits(text, 8, out var day))
        {
            date = ((century * 100) + yearOfCentury, month, day);
            return true;
        }

        date = default;
        return false;
    }

    public static bool TryParse(ReadOnlySpan<byte> text, out TomlDateTime value, [NotNullWhen(false)] out string? error)
    {
        value = default;
        error = null;
        int year = 1, month = 1, day = 1;
        var position = 0;
        var hasDate = false;
        if (TryReadFullDate(text, out var fullDate))
        {
            hasDate = true;
            (year, month, day) = fullDate;
            if (month is < 1 or > 12 || day < 1 || day > DaysInMonth(year, month))
            {
                return Invalid(text, out error);
            }

            if (text.Length == 10)
            {
                if (year == 0)
                {
                    return Unsupported(text, "the year 0 is before the first year .NET represents", out error);
                }

                value = new TomlDateTime(new DateTimeOffset(new DateTime(year, month, day, 0, 0, 0, DateTimeKind.Unspecified), TimeSpan.Zero), 0, TomlDateTimeKind.LocalDate);
                return true;
            }

            if (text[10] is not ((byte)'T' or (byte)'t' or (byte)' '))
            {
                return Invalid(text, out error);
            }

            position = 11;
        }

        // hour ":" minute [ ":" second [ "." fraction ] ]
        if (!TryReadTwoDigits(text, position, out var hour) || position + 2 >= text.Length || text[position + 2] != ':' || !TryReadTwoDigits(text, position + 3, out var minute))
        {
            return Invalid(text, out error);
        }

        var second = 0;
        var precision = 0;
        long fractionTicks = 0;
        position += 5;
        if (position < text.Length && text[position] == ':')
        {
            if (!TryReadTwoDigits(text, position + 1, out second))
            {
                return Invalid(text, out error);
            }

            position += 3;
            if (position < text.Length && text[position] == '.')
            {
                position++;
                var fractionStart = position;
                while (position < text.Length && IsDigit(text[position]))
                {
                    if (position - fractionStart < MaxFractionalSecondDigits)
                    {
                        fractionTicks = (fractionTicks * 10) + (text[position] - '0');
                    }

                    position++;
                }

                var digits = position - fractionStart;
                if (digits == 0)
                {
                    return Invalid(text, out error);
                }

                precision = Math.Min(digits, MaxFractionalSecondDigits);
                for (var i = precision; i < MaxFractionalSecondDigits; i++)
                {
                    fractionTicks *= 10;
                }
            }
        }

        var kind = hasDate ? TomlDateTimeKind.LocalDateTime : TomlDateTimeKind.LocalTime;
        var offsetMinutes = 0;
        if (position < text.Length)
        {
            if (!hasDate)
            {
                return Invalid(text, out error);
            }

            var c = text[position];
            if (c is (byte)'Z' or (byte)'z' && position + 1 == text.Length)
            {
                kind = TomlDateTimeKind.OffsetDateTimeByZ;
            }
            else if (c is (byte)'+' or (byte)'-' && text.Length == position + 6 && TryReadTwoDigits(text, position + 1, out var offsetHour) && text[position + 3] == ':' && TryReadTwoDigits(text, position + 4, out var offsetMinute))
            {
                if (offsetHour > 23 || offsetMinute > 59)
                {
                    return Invalid(text, out error);
                }

                offsetMinutes = ((offsetHour * 60) + offsetMinute) * (c == '-' ? -1 : 1);
                kind = TomlDateTimeKind.OffsetDateTimeByNumber;
            }
            else
            {
                return Invalid(text, out error);
            }
        }

        if (hour > 23 || minute > 59 || second > 60)
        {
            return Invalid(text, out error);
        }

        if (second == 60)
        {
            return Unsupported(text, "a leap second cannot be represented in .NET", out error);
        }

        if (year == 0)
        {
            return Unsupported(text, "the year 0 is before the first year .NET represents", out error);
        }

        var local = new DateTime(year, month, day, hour, minute, second, DateTimeKind.Unspecified).AddTicks(fractionTicks);
        if (kind is TomlDateTimeKind.LocalDateTime or TomlDateTimeKind.LocalTime)
        {
            value = new TomlDateTime(new DateTimeOffset(local, TimeSpan.Zero), precision, kind);
            return true;
        }

        if (Math.Abs(offsetMinutes) > 14 * 60)
        {
            return Unsupported(text, "the offset is further from UTC than ±14:00, the limit of DateTimeOffset", out error);
        }

        var offset = new TimeSpan(offsetMinutes * TimeSpan.TicksPerMinute);
        if (offset > local - DateTime.MinValue || -offset > DateTime.MaxValue - local)
        {
            return Unsupported(text, "the instant is outside the range of DateTimeOffset", out error);
        }

        value = new TomlDateTime(new DateTimeOffset(local, offset), precision, kind);
        return true;
    }

    // text is a numeric offset of a valid date
    public static TimeSpan ReadOffset(ReadOnlySpan<byte> text)
    {
        var minutes = (ReadNumber(text, 1, 2) * 60) + ReadNumber(text, 4, 2);
        return new TimeSpan((text[0] == '-' ? -minutes : minutes) * TimeSpan.TicksPerMinute);
    }

    private static int DaysInMonth(int year, int month)
    {
        // The year 0 is a leap year in the proleptic Gregorian calendar RFC 3339 uses
        return DateTime.DaysInMonth(year == 0 ? 2000 : year, month);
    }

    private static bool Invalid(ReadOnlySpan<byte> text, out string error)
    {
        error = $"Unable to parse the date time/offset `{TomlErrorText.ToPrintable(text)}`";
        return false;
    }

    private static bool Unsupported(ReadOnlySpan<byte> text, string reason, out string error)
    {
        error = $"The date or time `{TomlErrorText.ToPrintable(text)}` is valid TOML but cannot be represented: {reason}";
        return false;
    }

    private static bool IsDigit(byte b) => (uint)(b - '0') <= 9;

    private static bool TryReadTwoDigits(ReadOnlySpan<byte> text, int start, out int value)
    {
        if (start + 1 < text.Length)
        {
            var tens = (uint)(text[start] - '0');
            var units = (uint)(text[start + 1] - '0');
            value = (int)((tens * 10) + units);
            return tens <= 9 && units <= 9;
        }

        value = 0;
        return false;
    }

    private static int ReadNumber(ReadOnlySpan<byte> text, int start, int count)
    {
        var result = 0;
        for (var i = start; i < start + count; i++)
        {
            result = (result * 10) + (text[i] - '0');
        }

        return result;
    }
}
