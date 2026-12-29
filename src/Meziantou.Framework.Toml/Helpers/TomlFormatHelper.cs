using System;
using System.Globalization;
using Meziantou.Framework.Toml.Nodes;
using Meziantou.Framework.Toml.Text;

using Meziantou.Framework.Toml.Serialization;

namespace Meziantou.Framework.Toml.Helpers;

/// <summary>
/// Helper methods to format values into TOML-compliant strings.
/// </summary>
public static class TomlFormatHelper
{
    /// <summary>
    /// Converts a boolean to its TOML representation.
    /// </summary>
    /// <param name="b">The boolean value.</param>
    /// <returns>The TOML string.</returns>
    public static string ToString(bool b) => b ? "true" : "false";

    /// <summary>
    /// Converts a string to its TOML representation using the provided display kind.
    /// </summary>
    /// <param name="s">The string value.</param>
    /// <param name="displayKind">The display kind.</param>
    /// <returns>The TOML string.</returns>
    /// <exception cref="TomlException">The string contains an unpaired surrogate, which TOML cannot represent.</exception>
    public static string ToString(string s, TomlPropertyDisplayKind displayKind)
    {
        ArgumentNullException.ThrowIfNull(s);
        var surrogateIndex = CharHelper.IndexOfUnpairedSurrogate(s);
        if (surrogateIndex >= 0)
        {
            throw new TomlException(CharHelper.GetUnpairedSurrogateMessage(s, surrogateIndex, "string"));
        }

        switch (displayKind)
        {
            // TOML trims a newline right after the opening delimiter, so always write one to keep a leading newline
            case TomlPropertyDisplayKind.StringMulti:
                return $"\"\"\"\n{s.EscapeForToml(true)}\"\"\"";
            case TomlPropertyDisplayKind.StringLiteral:
                if (IsSafeStringLiteral(s))
                {
                    return $"'{s}'";
                }
                else
                {
                    goto default;
                }
            case TomlPropertyDisplayKind.StringLiteralMulti:
                if (IsSafeStringLiteralMulti(s))
                {
                    return $"'''\n{s}'''";
                }
                else
                {
                    goto default;
                }
            default:
                return $"\"{s.EscapeForToml()}\"";
        }
    }

    /// <summary>
    /// Converts a 32-bit integer to its TOML representation.
    /// </summary>
    /// <param name="i32">The integer value.</param>
    /// <param name="displayKind">The display kind.</param>
    /// <returns>The TOML string.</returns>
    public static string ToString(int i32, TomlPropertyDisplayKind displayKind)
    {
        return FormatInteger(i32, displayKind);
    }

    /// <summary>
    /// Converts a 64-bit integer to its TOML representation.
    /// </summary>
    /// <param name="i64">The integer value.</param>
    /// <param name="displayKind">The display kind.</param>
    /// <returns>The TOML string.</returns>
    public static string ToString(long i64, TomlPropertyDisplayKind displayKind)
    {
        return FormatInteger(i64, displayKind);
    }

    /// <summary>
    /// Converts an unsigned 32-bit integer to its TOML representation.
    /// </summary>
    /// <param name="u32">The integer value.</param>
    /// <param name="displayKind">The display kind.</param>
    /// <returns>The TOML string.</returns>
    public static string ToString(uint u32, TomlPropertyDisplayKind displayKind)
    {
        return FormatInteger(u32, displayKind);
    }

    /// <summary>
    /// Converts an unsigned 64-bit integer to its TOML representation.
    /// </summary>
    /// <param name="u64">The integer value.</param>
    /// <param name="displayKind">The display kind.</param>
    /// <returns>The TOML string.</returns>
    /// <exception cref="TomlException">The value is greater than <see cref="long.MaxValue"/>, the largest TOML integer.</exception>
    public static string ToString(ulong u64, TomlPropertyDisplayKind displayKind)
    {
        if (u64 > long.MaxValue)
        {
            throw new TomlException($"TOML integers are limited to signed 64-bit. Value {u64} cannot be written.");
        }

        return FormatInteger((long)u64, displayKind);
    }

    /// <summary>
    /// Converts an 8-bit signed integer to its TOML representation.
    /// </summary>
    /// <param name="i8">The integer value.</param>
    /// <param name="displayKind">The display kind.</param>
    /// <returns>The TOML string.</returns>
    public static string ToString(sbyte i8, TomlPropertyDisplayKind displayKind)
    {
        return FormatInteger(i8, displayKind);
    }

    /// <summary>
    /// Converts an 8-bit unsigned integer to its TOML representation.
    /// </summary>
    /// <param name="u8">The integer value.</param>
    /// <param name="displayKind">The display kind.</param>
    /// <returns>The TOML string.</returns>
    public static string ToString(byte u8, TomlPropertyDisplayKind displayKind)
    {
        return FormatInteger(u8, displayKind);
    }
    /// <summary>
    /// Converts a 16-bit signed integer to its TOML representation.
    /// </summary>
    /// <param name="i16">The integer value.</param>
    /// <param name="displayKind">The display kind.</param>
    /// <returns>The TOML string.</returns>
    public static string ToString(short i16, TomlPropertyDisplayKind displayKind)
    {
        return FormatInteger(i16, displayKind);
    }

    /// <summary>
    /// Converts a 16-bit unsigned integer to its TOML representation.
    /// </summary>
    /// <param name="u16">The integer value.</param>
    /// <param name="displayKind">The display kind.</param>
    /// <returns>The TOML string.</returns>
    public static string ToString(ushort u16, TomlPropertyDisplayKind displayKind)
    {
        return FormatInteger(u16, displayKind);
    }

    /// <summary>
    /// Converts a single-precision floating point value to its TOML representation.
    /// </summary>
    /// <param name="value">The float value.</param>
    /// <returns>The TOML string.</returns>
    public static string ToString(float value)
    {
        if (float.IsNaN(value))
        {
            return "nan";
        }
        if (float.IsPositiveInfinity(value))
        {
            return "+inf";
        }
        if (float.IsNegativeInfinity(value))
        {
            return "-inf";
        }
        // Use the shortest round-trippable format; "g9" gives 0.100000001 for 0.1f.
        return AppendDecimalPoint(value.ToString("R", CultureInfo.InvariantCulture));
    }

    /// <summary>
    /// Converts a double-precision floating point value to its TOML representation.
    /// </summary>
    /// <param name="value">The double value.</param>
    /// <returns>The TOML string.</returns>
    public static string ToString(double value)
    {
        if (double.IsNaN(value))
        {
            return "nan";
        }
        if (double.IsPositiveInfinity(value))
        {
            return "+inf";
        }
        if (double.IsNegativeInfinity(value))
        {
            return "-inf";
        }
        // Use a round-trippable format to avoid precision loss when serializing and reading back.
        Span<byte> buffer = stackalloc byte[64];
        return AppendDecimalPoint(Encoding.ASCII.GetString(buffer[..TomlTextFormatter.FormatDouble(value, buffer)]));
    }


    /// <summary>
    /// Converts a <see cref="TomlDateTime"/> to its TOML representation.
    /// </summary>
    /// <param name="tomlDateTime">The value to format.</param>
    /// <returns>The TOML string.</returns>
    public static string ToString(TomlDateTime tomlDateTime) => tomlDateTime.ToString();


    /// <summary>
    /// Converts a <see cref="DateTime"/> to its TOML representation.
    /// </summary>
    /// <param name="dateTime">The date/time value.</param>
    /// <param name="displayKind">The display kind.</param>
    /// <returns>The TOML string.</returns>
    /// <exception cref="TomlException">A local value near <see cref="DateTime.MinValue"/> or <see cref="DateTime.MaxValue"/> is out of range once converted to UTC.</exception>
    public static string ToString(DateTime dateTime, TomlPropertyDisplayKind displayKind) => ToTomlDateTime(dateTime, displayKind).ToString();

    /// <summary>
    /// Converts a <see cref="DateTimeOffset"/> to its TOML representation.
    /// </summary>
    /// <param name="dateTimeOffset">The date/time value.</param>
    /// <param name="displayKind">The display kind.</param>
    /// <returns>The TOML string.</returns>
    public static string ToString(DateTimeOffset dateTimeOffset, TomlPropertyDisplayKind displayKind) => ToTomlDateTime(dateTimeOffset, displayKind).ToString();

    /// <summary>
    /// Converts a <see cref="DateOnly"/> to its TOML representation.
    /// </summary>
    /// <param name="dateOnly">The date value.</param>
    /// <param name="displayKind">The display kind.</param>
    /// <returns>The TOML string.</returns>
    public static string ToString(DateOnly dateOnly, TomlPropertyDisplayKind displayKind) => ToTomlDateTime(dateOnly, displayKind).ToString();

    /// <summary>
    /// Converts a <see cref="TimeOnly"/> to its TOML representation.
    /// </summary>
    /// <param name="timeOnly">The time value.</param>
    /// <param name="displayKind">The display kind.</param>
    /// <returns>The TOML string.</returns>
    public static string ToString(TimeOnly timeOnly, TomlPropertyDisplayKind displayKind) => ToTomlDateTime(timeOnly, displayKind).ToString();

    // A UTC DateTime is an offset date-time with Z, a local DateTime keeps the offset of the machine, and an unspecified
    // DateTime is a local date-time. Local kinds keep the wall-clock value and never depend on the machine time zone.
    internal static TomlDateTime ToTomlDateTime(DateTime value, TomlPropertyDisplayKind displayKind = TomlPropertyDisplayKind.Default)
        => ToTomlDateTime(value, displayKind, TimeZoneInfo.Local);

    // False for a local value that the machine offset moves out of range
    internal static bool TryToTomlDateTime(DateTime value, TimeZoneInfo localTimeZone, out TomlDateTime result)
    {
        if (value.Kind is DateTimeKind.Local)
        {
            var utcTicks = value.Ticks - localTimeZone.GetUtcOffset(value).Ticks;
            if (utcTicks < DateTime.MinValue.Ticks || utcTicks > DateTime.MaxValue.Ticks)
            {
                result = default;
                return false;
            }
        }

        result = ToTomlDateTime(value, TomlPropertyDisplayKind.Default, localTimeZone);
        return true;
    }

    internal static TomlDateTime ToTomlDateTime(DateTime value, TomlPropertyDisplayKind displayKind, TimeZoneInfo localTimeZone)
    {
        var kind = displayKind == TomlPropertyDisplayKind.Default
            ? value.Kind switch
            {
                DateTimeKind.Utc => TomlDateTimeKind.OffsetDateTimeByZ,
                DateTimeKind.Local => TomlDateTimeKind.OffsetDateTimeByNumber,
                _ => TomlDateTimeKind.LocalDateTime,
            }
            : GetDateTimeDisplayKind(displayKind);

        var offset = TimeSpan.Zero;
        if (value.Kind == DateTimeKind.Local && kind is TomlDateTimeKind.OffsetDateTimeByZ or TomlDateTimeKind.OffsetDateTimeByNumber)
        {
            // Near MinValue or MaxValue, the machine offset can move the UTC instant out of range
            offset = localTimeZone.GetUtcOffset(value);
            var utcTicks = value.Ticks - offset.Ticks;
            if (utcTicks < DateTime.MinValue.Ticks || utcTicks > DateTime.MaxValue.Ticks)
            {
                throw new TomlException($"The local date-time {value.ToString("O", CultureInfo.InvariantCulture)} cannot be written as an offset date-time because its UTC offset {offset} moves it out of range.");
            }
        }

        var dateTimeOffset = new DateTimeOffset(DateTime.SpecifyKind(value, DateTimeKind.Unspecified), offset);
        return new TomlDateTime(dateTimeOffset, GetSecondPrecision(value.Ticks), kind);
    }

    // DateTimeOffset.LocalDateTime clamps a value whose local time is out of range, which changes the instant
    internal static bool TryGetLocalDateTime(DateTimeOffset value, out DateTime localDateTime)
    {
        if (!IsLocalDateTimeInRange(value, TimeZoneInfo.Local))
        {
            localDateTime = default;
            return false;
        }

        localDateTime = value.LocalDateTime;
        return true;
    }

    internal static bool IsLocalDateTimeInRange(DateTimeOffset value, TimeZoneInfo timeZone)
    {
        var utc = value.UtcDateTime;
        var localTicks = utc.Ticks + timeZone.GetUtcOffset(utc).Ticks;
        return localTicks >= DateTime.MinValue.Ticks && localTicks <= DateTime.MaxValue.Ticks;
    }

    internal static TomlDateTime ToTomlDateTime(DateTimeOffset value, TomlPropertyDisplayKind displayKind = TomlPropertyDisplayKind.Default)
    {
        var kind = displayKind == TomlPropertyDisplayKind.Default
            ? value.Offset == TimeSpan.Zero ? TomlDateTimeKind.OffsetDateTimeByZ : TomlDateTimeKind.OffsetDateTimeByNumber
            : GetDateTimeDisplayKind(displayKind);

        var dateTimeOffset = kind is TomlDateTimeKind.OffsetDateTimeByZ or TomlDateTimeKind.OffsetDateTimeByNumber
            ? value
            : new DateTimeOffset(value.DateTime, TimeSpan.Zero);
        return new TomlDateTime(dateTimeOffset, GetSecondPrecision(value.Ticks), kind);
    }

    internal static TomlDateTime ToTomlDateTime(DateOnly value, TomlPropertyDisplayKind displayKind = TomlPropertyDisplayKind.Default)
    {
        var kind = displayKind == TomlPropertyDisplayKind.Default ? TomlDateTimeKind.LocalDate : GetDateTimeDisplayKind(displayKind);
        return new TomlDateTime(new DateTimeOffset(value.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero), 0, kind);
    }

    internal static TomlDateTime ToTomlDateTime(TimeOnly value, TomlPropertyDisplayKind displayKind = TomlPropertyDisplayKind.Default)
    {
        var kind = displayKind == TomlPropertyDisplayKind.Default ? TomlDateTimeKind.LocalTime : GetDateTimeDisplayKind(displayKind);
        return new TomlDateTime(new DateTimeOffset(DateOnly.MinValue.ToDateTime(value), TimeSpan.Zero), GetSecondPrecision(value.Ticks), kind);
    }

    // The number of significant fractional-second digits, up to 7 (ticks)
    internal static int GetSecondPrecision(long ticks)
    {
        var fraction = ticks % TimeSpan.TicksPerSecond;
        if (fraction == 0)
        {
            return 0;
        }

        var precision = 7;
        while (fraction % 10 == 0)
        {
            fraction /= 10;
            precision--;
        }

        return precision;
    }

    // TOML has no negative hexadecimal, octal or binary integers, so a negative value is written in decimal
    private static string FormatInteger(long value, TomlPropertyDisplayKind displayKind)
    {
        if (value < 0)
        {
            return value.ToString(CultureInfo.InvariantCulture);
        }

        return displayKind switch
        {
            TomlPropertyDisplayKind.IntegerHexadecimal => "0x" + value.ToString("x", CultureInfo.InvariantCulture),
            TomlPropertyDisplayKind.IntegerOctal => "0o" + Convert.ToString(value, 8),
            TomlPropertyDisplayKind.IntegerBinary => "0b" + Convert.ToString(value, 2),
            _ => value.ToString(CultureInfo.InvariantCulture),
        };
    }

    private static string AppendDecimalPoint(string text)
    {
        if (text == "0") return "0.0";
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            // Do not append a decimal point if floating point type value
            // - is in exponential form, or
            // - already has a decimal point
            if (c == 'e' || c == 'E' || c == '.')
            {
                return text;
            }
        }
        return text + ".0";
    }

    private static bool IsSafeStringLiteral(string text)
    {
        foreach (var c in text)
        {
            if (char.IsControl(c) || c == '\'') return false;
        }
        return true;
    }

    private static bool IsSafeStringLiteralMulti(string text)
    {
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            // A LF is permitted. A CR cannot be escaped in a literal string, and a parser can read a raw CR LF as LF.
            if (c == '\n')
            {
                continue;
            }
            if (char.IsControl(c)) return false;

            // Sequence of 3 or more ' are not permitted
            if (c == '\'')
            {
                if (i + 1 < text.Length && text[i + 1] == '\'' &&
                    i + 2 < text.Length && text[i + 2] == '\'')
                {
                    return false;
                }
            }
        }

        return true;
    }

    private static TomlDateTimeKind GetDateTimeDisplayKind(TomlPropertyDisplayKind kind)
    {
        switch (kind)
        {
            default:
            case TomlPropertyDisplayKind.OffsetDateTimeByZ:
                return TomlDateTimeKind.OffsetDateTimeByZ;
            case TomlPropertyDisplayKind.OffsetDateTimeByNumber:
                return TomlDateTimeKind.OffsetDateTimeByNumber;
            case TomlPropertyDisplayKind.LocalDateTime:
                return TomlDateTimeKind.LocalDateTime;
            case TomlPropertyDisplayKind.LocalDate:
                return TomlDateTimeKind.LocalDate;
            case TomlPropertyDisplayKind.LocalTime:
                return TomlDateTimeKind.LocalTime;
        }
    }

}
