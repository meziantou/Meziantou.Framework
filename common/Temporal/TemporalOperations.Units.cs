namespace Meziantou.Framework.Temporal.Core;

internal static partial class TemporalOperations
{
    public const int PrecisionAuto = -1;

    public const int PrecisionMinute = -2;

    private static readonly string[] SingularUnitNames = ["year", "month", "week", "day", "hour", "minute", "second", "millisecond", "microsecond", "nanosecond"];

    /// <summary>ValidateTemporalRoundingIncrement(increment, dividend, inclusive)</summary>
    public static void ValidateTemporalRoundingIncrement(long increment, long dividend, bool inclusive)
    {
        var maximum = inclusive ? dividend : dividend - 1;
        if (increment > maximum)
            ThrowHelper.ThrowRangeError("The rounding increment " + increment.ToString(System.Globalization.CultureInfo.InvariantCulture) + " is out of range");

        if (dividend % increment != 0)
            ThrowHelper.ThrowRangeError("The rounding increment " + increment.ToString(System.Globalization.CultureInfo.InvariantCulture) + " does not divide " + dividend.ToString(System.Globalization.CultureInfo.InvariantCulture));
    }

    /// <summary>ToSecondsStringPrecisionRecord(smallestUnit, fractionalDigitCount)</summary>
    public static SecondsStringPrecision ToSecondsStringPrecisionRecord(TemporalUnit smallestUnit, int fractionalDigitCount)
    {
        switch (smallestUnit)
        {
            case TemporalUnit.Minute:
                return new SecondsStringPrecision(PrecisionMinute, TemporalUnit.Minute, 1);
            case TemporalUnit.Second:
                return new SecondsStringPrecision(0, TemporalUnit.Second, 1);
            case TemporalUnit.Millisecond:
                return new SecondsStringPrecision(3, TemporalUnit.Millisecond, 1);
            case TemporalUnit.Microsecond:
                return new SecondsStringPrecision(6, TemporalUnit.Microsecond, 1);
            case TemporalUnit.Nanosecond:
                return new SecondsStringPrecision(9, TemporalUnit.Nanosecond, 1);
        }

        if (fractionalDigitCount == PrecisionAuto)
            return new SecondsStringPrecision(PrecisionAuto, TemporalUnit.Nanosecond, 1);

        if (fractionalDigitCount == 0)
            return new SecondsStringPrecision(0, TemporalUnit.Second, 1);

        if (fractionalDigitCount <= 3)
            return new SecondsStringPrecision(fractionalDigitCount, TemporalUnit.Millisecond, Pow10(3 - fractionalDigitCount));

        if (fractionalDigitCount <= 6)
            return new SecondsStringPrecision(fractionalDigitCount, TemporalUnit.Microsecond, Pow10(6 - fractionalDigitCount));

        return new SecondsStringPrecision(fractionalDigitCount, TemporalUnit.Nanosecond, Pow10(9 - fractionalDigitCount));

        static int Pow10(int exponent)
        {
            var result = 1;
            for (var i = 0; i < exponent; i++)
            {
                result *= 10;
            }

            return result;
        }
    }

    /// <summary>ValidateTemporalUnitValue(value, unitGroup, extraValues)</summary>
    public static void ValidateTemporalUnitValue(TemporalUnit value, TemporalUnitGroup unitGroup, TemporalUnit extraValue1 = TemporalUnit.Unset, TemporalUnit extraValue2 = TemporalUnit.Unset)
    {
        if (value == TemporalUnit.Unset)
            return;

        if (value == extraValue1 || value == extraValue2)
            return;

        if (value == TemporalUnit.Auto)
        {
            ThrowHelper.ThrowRangeError("The unit 'auto' is not allowed here");
            return;
        }

        var isDate = IsDateUnit(value);
        if (isDate && unitGroup is TemporalUnitGroup.Date or TemporalUnitGroup.DateTime)
            return;

        if (!isDate && unitGroup is TemporalUnitGroup.Time or TemporalUnitGroup.DateTime)
            return;

        ThrowHelper.ThrowRangeError("The unit '" + GetUnitName(value) + "' is not allowed here");
    }

    public static string GetUnitName(TemporalUnit unit) => unit is TemporalUnit.Auto ? "auto" : SingularUnitNames[(int)unit];

    /// <summary>TemporalUnitCategory(unit) is date.</summary>
    public static bool IsDateUnit(TemporalUnit unit) => unit <= TemporalUnit.Day;

    /// <summary>IsCalendarUnit(unit)</summary>
    public static bool IsCalendarUnit(TemporalUnit unit) => unit <= TemporalUnit.Week;

    /// <summary>LargerOfTwoTemporalUnits(u1, u2)</summary>
    public static TemporalUnit LargerOfTwoTemporalUnits(TemporalUnit u1, TemporalUnit u2) => u1 <= u2 ? u1 : u2;

    /// <summary>MaximumTemporalDurationRoundingIncrement(unit): 0 for unset.</summary>
    public static int MaximumTemporalDurationRoundingIncrement(TemporalUnit unit)
    {
        return unit switch
        {
            TemporalUnit.Hour => 24,
            TemporalUnit.Minute or TemporalUnit.Second => 60,
            TemporalUnit.Millisecond or TemporalUnit.Microsecond or TemporalUnit.Nanosecond => 1000,
            _ => 0,
        };
    }

    /// <summary>GetDifferenceSettings(operation, options, unitGroup, disallowedUnits, fallbackSmallestUnit, smallestLargestDefaultUnit): the steps after reading the options.</summary>
    public static DifferenceSettings GetDifferenceSettings(DifferenceOperation operation, TemporalUnit largestUnit, int roundingIncrement, TemporalRoundingMode roundingMode, TemporalUnit smallestUnit, TemporalUnitGroup unitGroup, bool disallowWeekAndDay, TemporalUnit fallbackSmallestUnit, TemporalUnit smallestLargestDefaultUnit)
    {
        ValidateTemporalUnitValue(largestUnit, unitGroup, TemporalUnit.Auto);
        if (largestUnit == TemporalUnit.Unset)
        {
            largestUnit = TemporalUnit.Auto;
        }

        if (disallowWeekAndDay && largestUnit is TemporalUnit.Week or TemporalUnit.Day)
            ThrowHelper.ThrowRangeError("The unit '" + GetUnitName(largestUnit) + "' is not allowed here");

        ValidateTemporalUnitValue(smallestUnit, unitGroup);
        if (smallestUnit == TemporalUnit.Unset)
        {
            smallestUnit = fallbackSmallestUnit;
        }

        if (disallowWeekAndDay && smallestUnit is TemporalUnit.Week or TemporalUnit.Day)
            ThrowHelper.ThrowRangeError("The unit '" + GetUnitName(smallestUnit) + "' is not allowed here");

        var defaultLargestUnit = LargerOfTwoTemporalUnits(smallestLargestDefaultUnit, smallestUnit);
        if (largestUnit == TemporalUnit.Auto)
        {
            largestUnit = defaultLargestUnit;
        }

        if (LargerOfTwoTemporalUnits(largestUnit, smallestUnit) != largestUnit)
            ThrowHelper.ThrowRangeError("The largest unit '" + GetUnitName(largestUnit) + "' is smaller than the smallest unit '" + GetUnitName(smallestUnit) + "'");

        var maximum = MaximumTemporalDurationRoundingIncrement(smallestUnit);
        if (maximum != 0)
        {
            ValidateTemporalRoundingIncrement(roundingIncrement, maximum, inclusive: false);
        }

        if (operation == DifferenceOperation.Since)
        {
            roundingMode = TemporalMath.NegateRoundingMode(roundingMode);
        }

        return new DifferenceSettings(smallestUnit, largestUnit, roundingMode, roundingIncrement);
    }
}
