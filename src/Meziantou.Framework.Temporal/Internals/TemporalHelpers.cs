using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Unicode;
using Meziantou.Framework.Temporal.Core;
using static Meziantou.Framework.Temporal.Core.TemporalOperations;

namespace Meziantou.Framework.Temporal;

/// <summary>Converts the values of the public API to the records of the shared operations (common/Temporal).</summary>
internal static class TemporalHelpers
{
    private static readonly TemporalDifferenceOptions DefaultDifferenceOptions = new();

    public static Core.TemporalUnit ToCore(TemporalUnit value, [CallerArgumentExpression(nameof(value))] string? paramName = null)
    {
        if ((uint)value > (uint)TemporalUnit.Nanosecond)
            throw new ArgumentOutOfRangeException(paramName, value, "The unit is not valid");

        return (Core.TemporalUnit)value;
    }

    public static Core.TemporalRoundingMode ToCore(TemporalRoundingMode value, [CallerArgumentExpression(nameof(value))] string? paramName = null)
    {
        if ((uint)value > (uint)TemporalRoundingMode.HalfEven)
            throw new ArgumentOutOfRangeException(paramName, value, "The rounding mode is not valid");

        return (Core.TemporalRoundingMode)value;
    }

    public static Core.TemporalOverflow ToCore(TemporalOverflow value, [CallerArgumentExpression(nameof(value))] string? paramName = null)
    {
        if ((uint)value > (uint)TemporalOverflow.Reject)
            throw new ArgumentOutOfRangeException(paramName, value, "The overflow behavior is not valid");

        return (Core.TemporalOverflow)value;
    }

    public static Core.TemporalDisambiguation ToCore(TemporalDisambiguation value, [CallerArgumentExpression(nameof(value))] string? paramName = null)
    {
        if ((uint)value > (uint)TemporalDisambiguation.Reject)
            throw new ArgumentOutOfRangeException(paramName, value, "The disambiguation is not valid");

        return (Core.TemporalDisambiguation)value;
    }

    public static Core.TemporalOffsetOption ToCore(TemporalOffsetOption value, [CallerArgumentExpression(nameof(value))] string? paramName = null)
    {
        if ((uint)value > (uint)TemporalOffsetOption.Reject)
            throw new ArgumentOutOfRangeException(paramName, value, "The offset option is not valid");

        return (Core.TemporalOffsetOption)value;
    }

    public static ShowCalendarOption ToCore(CalendarNameDisplay value, [CallerArgumentExpression(nameof(value))] string? paramName = null)
    {
        if ((uint)value > (uint)CalendarNameDisplay.Critical)
            throw new ArgumentOutOfRangeException(paramName, value, "The calendar display is not valid");

        return (ShowCalendarOption)value;
    }

    public static ShowTimeZoneOption ToCore(TimeZoneNameDisplay value, [CallerArgumentExpression(nameof(value))] string? paramName = null)
    {
        if ((uint)value > (uint)TimeZoneNameDisplay.Critical)
            throw new ArgumentOutOfRangeException(paramName, value, "The time zone display is not valid");

        return (ShowTimeZoneOption)value;
    }

    public static bool ToShowOffset(OffsetDisplay value, [CallerArgumentExpression(nameof(value))] string? paramName = null)
    {
        return value switch
        {
            OffsetDisplay.Auto => true,
            OffsetDisplay.Never => false,
            _ => throw new ArgumentOutOfRangeException(paramName, value, "The offset display is not valid"),
        };
    }

    /// <summary>GetRoundingIncrementOption: an integer from 1 to 10^9.</summary>
    public static int ValidateRoundingIncrement(int increment, [CallerArgumentExpression(nameof(increment))] string? paramName = null)
    {
        if (increment is < 1 or > 1_000_000_000)
            throw new ArgumentOutOfRangeException(paramName, increment, "The rounding increment must be between 1 and 1,000,000,000");

        return increment;
    }

    /// <summary>GetDifferenceSettings(operation, options, unitGroup, disallowedUnits, fallbackSmallestUnit, smallestLargestDefaultUnit)</summary>
    public static DifferenceSettings GetDifferenceSettings(DifferenceOperation operation, TemporalDifferenceOptions? options, TemporalUnitGroup unitGroup, bool disallowWeekAndDay, Core.TemporalUnit fallbackSmallestUnit, Core.TemporalUnit smallestLargestDefaultUnit)
    {
        options ??= DefaultDifferenceOptions;
        var largestUnit = options.LargestUnit is { } largest ? ToCore(largest, nameof(options) + "." + nameof(options.LargestUnit)) : Core.TemporalUnit.Unset;
        var roundingIncrement = ValidateRoundingIncrement(options.RoundingIncrement, nameof(options) + "." + nameof(options.RoundingIncrement));
        var roundingMode = ToCore(options.RoundingMode, nameof(options) + "." + nameof(options.RoundingMode));
        var smallestUnit = options.SmallestUnit is { } smallest ? ToCore(smallest, nameof(options) + "." + nameof(options.SmallestUnit)) : Core.TemporalUnit.Unset;
        return TemporalOperations.GetDifferenceSettings(operation, largestUnit, roundingIncrement, roundingMode, smallestUnit, unitGroup, disallowWeekAndDay, fallbackSmallestUnit, smallestLargestDefaultUnit);
    }

    /// <summary>
    /// Reads the precision of the seconds of a ToString method (GetTemporalFractionalSecondDigitsOption, GetRoundingModeOption,
    /// GetTemporalUnitValuedOption(smallestUnit), then ToSecondsStringPrecisionRecord).
    /// </summary>
    public static SecondsStringPrecision GetSecondsPrecision(TemporalFormatOptions? options, bool allowMinute, out Core.TemporalRoundingMode roundingMode)
    {
        if (options is null)
        {
            roundingMode = Core.TemporalRoundingMode.Trunc;
            return ToSecondsStringPrecisionRecord(Core.TemporalUnit.Unset, PrecisionAuto);
        }

        var digits = PrecisionAuto;
        if (options.FractionalSecondDigits is { } fractionalSecondDigits)
        {
            if (fractionalSecondDigits is < 0 or > 9)
                throw new ArgumentOutOfRangeException(nameof(options), fractionalSecondDigits, "FractionalSecondDigits must be between 0 and 9");

            digits = fractionalSecondDigits;
        }

        roundingMode = ToCore(options.RoundingMode, nameof(options) + "." + nameof(options.RoundingMode));
        var smallestUnit = Core.TemporalUnit.Unset;
        if (options.SmallestUnit is { } smallest)
        {
            smallestUnit = ToCore(smallest, nameof(options) + "." + nameof(options.SmallestUnit));
            if (smallestUnit is < Core.TemporalUnit.Minute || (smallestUnit == Core.TemporalUnit.Minute && !allowMinute))
                throw new ArgumentOutOfRangeException(nameof(options), smallest, "The smallest unit '" + GetUnitName(smallestUnit) + "' is not allowed here");
        }

        return ToSecondsStringPrecisionRecord(smallestUnit, digits);
    }

    public static ShowCalendarOption GetShowCalendar(TemporalFormatOptions? options) => options is null ? ShowCalendarOption.Auto : ToCore(options.CalendarName, nameof(options) + "." + nameof(options.CalendarName));

    /// <summary>Validates the format string of <see cref="IFormattable.ToString(string?, IFormatProvider?)"/>: the types have a single format.</summary>
    public static void ValidateFormat(ReadOnlySpan<char> format)
    {
        if (!format.IsEmpty)
            throw new FormatException("The Temporal types support no format string: the format is the RFC 9557 string of the type");
    }

    public static bool TryCopy(string value, Span<char> destination, out int charsWritten)
    {
        if (value.TryCopyTo(destination))
        {
            charsWritten = value.Length;
            return true;
        }

        charsWritten = 0;
        return false;
    }

    public static bool TryCopyUtf8(string value, Span<byte> destination, out int bytesWritten)
    {
        // The strings are ASCII, except the identifiers of the custom time zones
        if (Utf8.FromUtf16(value, destination, out _, out bytesWritten) == System.Buffers.OperationStatus.Done)
            return true;

        // FromUtf16 returns the length of the part that fits
        bytesWritten = 0;
        return false;
    }

    public static string? ToUtf16(ReadOnlySpan<byte> utf8Text)
    {
        try
        {
            return Encoding.UTF8.GetString(utf8Text);
        }
        catch (DecoderFallbackException)
        {
            return null;
        }
    }

    /// <summary>Runs a parse function and converts the errors of the shared operations (ArgumentException) to <see langword="false"/>.</summary>
    public static bool TryParse<T>(string? s, Func<string, T> parse, [MaybeNullWhen(false)] out T result)
    {
        if (s is not null)
        {
            try
            {
                result = parse(s);
                return true;
            }
            catch (ArgumentException)
            {
            }
            catch (OverflowException)
            {
            }
        }

        result = default;
        return false;
    }

    /// <summary>Runs a parse function and converts the errors of the shared operations (ArgumentException) to a <see cref="FormatException"/>.</summary>
    public static T Parse<T>(string s, Func<string, T> parse, string typeName)
    {
        try
        {
            return parse(s);
        }
        catch (ArgumentException ex)
        {
            throw new FormatException("The string '" + s + "' is not a valid " + typeName + ": " + ex.Message, ex);
        }
        catch (OverflowException ex)
        {
            throw new FormatException("The string '" + s + "' is not a valid " + typeName + ": " + ex.Message, ex);
        }
    }

    /// <summary>Gets the identifier of a calendar: <see langword="null"/> is the ISO 8601 calendar.</summary>
    public static string CalendarId(TemporalCalendar? calendar) => calendar?.Id ?? IsoCalendar;

    /// <summary>Gets the value stored in a type: <see langword="null"/> for the ISO 8601 calendar, so that <see langword="default"/> uses it.</summary>
    public static TemporalCalendar? Normalize(TemporalCalendar? calendar) => calendar is null || ReferenceEquals(calendar.Id, IsoCalendar) || calendar.Id == IsoCalendar ? null : calendar;

    /// <summary>Gets the stored calendar of a calendar identifier of the shared operations.</summary>
    public static TemporalCalendar? FromCalendarId(string calendar) => calendar == IsoCalendar ? null : TemporalCalendar.FromCanonicalId(calendar);

    /// <summary>Gets the calendar of a calendar annotation of a string (the ISO 8601 calendar when there is none).</summary>
    public static TemporalCalendar GetParsedCalendar(string? calendar) => calendar is null ? TemporalCalendar.Iso8601 : TemporalCalendar.FromId(calendar);
}
