using System.Collections.Concurrent;
using System.Numerics;

namespace Meziantou.Framework.Globalization.Cldr;

/// <summary>A Duration Unit Options Record.</summary>
internal readonly record struct DurationUnitOptions(string Style, string Display);

/// <summary>A part of a formatted duration.</summary>
internal readonly record struct DurationPart(string Type, string Value, string? Unit);

/// <summary>
/// The options of a NumberFormat that the abstract operations of DurationFormat create: a numeric unit (<paramref name="Unit"/>
/// is null: no grouping) or a unit of NumberFormat, with the fraction digits of the units after it when
/// <paramref name="Fractional"/> is true (the fractionalDigits of the duration format, else 0 to 9, rounded toward zero).
/// </summary>
internal readonly record struct DurationNumberFormatOptions(string? Unit, string UnitDisplay, bool TwoDigits, bool HideSign, bool Fractional);

/// <summary>
/// The internal slots of an Intl.DurationFormat object that the formatting reads (ECMA-402): the engine's
/// Intl.DurationFormat objects and the formatter of Meziantou.Framework.Globalization.Units hold one. The number formats
/// that the formatting uses are created on first use and kept.
/// </summary>
internal abstract class DurationFormatRecord
{
    private readonly ConcurrentDictionary<DurationNumberFormatOptions, NumberFormatRecord> _numberFormats = new();
    private ListPatterns? _listPatterns;

    public string Locale { get; set; } = "";

    public string NumberingSystem { get; set; } = "latn";

    /// <summary>[[Style]]: "long", "short", "narrow" or "digital".</summary>
    public string Style { get; set; } = "short";

    /// <summary>[[YearsOptions]] to [[NanosecondsOptions]], in the order of <see cref="DurationFormatting.Units"/>.</summary>
    public DurationUnitOptions[] UnitOptions { get; } = new DurationUnitOptions[10];

    public string HourMinuteSeparator { get; set; } = ":";

    public string MinuteSecondSeparator { get; set; } = ":";

    /// <summary>[[FractionalDigits]], or null when undefined.</summary>
    public int? FractionalDigits { get; set; }

    /// <summary>Gets the NumberFormat of the abstract operations of DurationFormat with the given options.</summary>
    public NumberFormatRecord GetNumberFormat(DurationNumberFormatOptions options) => _numberFormats.GetOrAdd(options, CreateNumberFormat);

    /// <summary>Gets the list patterns of the unit lists (ListFormatParts): the "unit" type, in the style of the format ("short" for "digital").</summary>
    public ListPatterns GetListPatterns() => Volatile.Read(ref _listPatterns) ?? CldrLazy.InitializeOnce(ref _listPatterns, CreateListPatterns(Style is "digital" ? "short" : Style));

    protected abstract NumberFormatRecord CreateNumberFormat(DurationNumberFormatOptions options);

    protected abstract ListPatterns CreateListPatterns(string style);
}

/// <summary>The formatting of the durations (ECMA-402 PartitionDurationFormatPattern).</summary>
internal static class DurationFormatting
{
    public const int Hours = 4;
    public const int Minutes = 5;
    public const int Seconds = 6;
    public const int Milliseconds = 7;

    /// <summary>The Unit column of the table of the units.</summary>
    public static readonly string[] Units = ["years", "months", "weeks", "days", "hours", "minutes", "seconds", "milliseconds", "microseconds", "nanoseconds"];

    /// <summary>The NumberFormat Unit column of the table of the units.</summary>
    public static readonly string[] NumberFormatUnits = ["year", "month", "week", "day", "hour", "minute", "second", "millisecond", "microsecond", "nanosecond"];

    /// <summary>DurationSign(duration)</summary>
    public static int DurationSign(double[] duration)
    {
        foreach (var v in duration)
        {
            if (v < 0)
                return -1;

            if (v > 0)
                return 1;
        }

        return 0;
    }

    /// <summary>
    /// The value of a unit plus ComputeFractionalDigits(durationFormat, duration): the values of the units with the
    /// "fractional" style after it, as a fraction of the unit (exact).
    /// </summary>
    private static IntlDecimal AddFractionalDigits(DurationFormatRecord durationFormat, double[] duration, double value)
    {
        var total = new BigInteger(value) * 1_000_000_000;
        var exponent = 3;
        for (var i = Milliseconds; i < Units.Length; i++)
        {
            if (durationFormat.UnitOptions[i].Style is "fractional")
            {
                total += new BigInteger(duration[i]) * IntlDecimal.PowerOfTen(9 - exponent);
                exponent += 3;
            }
        }

        return new IntlDecimal(total.Sign < 0, BigInteger.Abs(total), -9);
    }

    /// <summary>NextUnitFractional(durationFormat, unit)</summary>
    private static bool NextUnitFractional(DurationFormatRecord durationFormat, int unit)
    {
        return unit is >= Seconds and <= 8 && durationFormat.UnitOptions[unit + 1].Style is "fractional";
    }

    private static IntlDecimal ToDecimal(double value, bool negativeZero)
    {
        if (value == 0)
            return negativeZero ? new IntlDecimal(isNegative: true, BigInteger.Zero, 0) : IntlDecimal.Zero;

        return IntlDecimal.FromDouble(value);
    }

    /// <summary>FormatNumericHours, FormatNumericMinutes and FormatNumericSeconds (without the separator)</summary>
    private static void FormatNumericUnit(List<DurationPart> result, DurationFormatRecord durationFormat, int unit, IntlDecimal value, bool signDisplayed)
    {
        var style = durationFormat.UnitOptions[unit].Style;
        var twoDigits = style is "2-digit";
        var isSeconds = unit == Seconds;
        var nf = durationFormat.GetNumberFormat(new DurationNumberFormatOptions(Unit: null, UnitDisplay: "", TwoDigits: twoDigits, HideSign: !signDisplayed, Fractional: isSeconds));
        var numberFormatUnit = NumberFormatUnits[unit];
        foreach (var part in NumberFormatter.PartitionNumberPattern(nf, value).ToList())
        {
            result.Add(new DurationPart(part.Type, part.Value, numberFormatUnit));
        }
    }

    /// <summary>FormatNumericUnits(durationFormat, duration, firstNumericUnit, signDisplayed)</summary>
    private static List<DurationPart> FormatNumericUnits(DurationFormatRecord durationFormat, double[] duration, int firstNumericUnit, bool signDisplayed)
    {
        var numericPartsList = new List<DurationPart>();
        var hoursValue = duration[Hours];
        var hoursDisplay = durationFormat.UnitOptions[Hours].Display;
        var minutesValue = duration[Minutes];
        var minutesDisplay = durationFormat.UnitOptions[Minutes].Display;
        var secondsValue = duration[Milliseconds] != 0 || duration[8] != 0 || duration[9] != 0
            ? AddFractionalDigits(durationFormat, duration, duration[Seconds])
            : ToDecimal(duration[Seconds], negativeZero: false);
        var secondsDisplay = durationFormat.UnitOptions[Seconds].Display;

        var hoursFormatted = firstNumericUnit == Hours && (hoursValue != 0 || hoursDisplay is "always");
        var secondsFormatted = !secondsValue.IsZero || secondsDisplay is "always";
        var minutesFormatted = false;
        if (firstNumericUnit is Hours or Minutes)
        {
            if (hoursFormatted && secondsFormatted)
            {
                minutesFormatted = true;
            }
            else if (minutesValue != 0 || minutesDisplay is "always")
            {
                minutesFormatted = true;
            }
        }

        if (hoursFormatted)
        {
            var value = ToDecimal(hoursValue, signDisplayed && hoursValue == 0 && DurationSign(duration) == -1);
            FormatNumericUnit(numericPartsList, durationFormat, Hours, value, signDisplayed);
            signDisplayed = false;
        }

        if (minutesFormatted)
        {
            var value = ToDecimal(minutesValue, signDisplayed && minutesValue == 0 && DurationSign(duration) == -1);
            if (hoursFormatted)
            {
                numericPartsList.Add(new DurationPart("literal", durationFormat.HourMinuteSeparator, Unit: null));
            }

            FormatNumericUnit(numericPartsList, durationFormat, Minutes, value, signDisplayed);
            signDisplayed = false;
        }

        if (secondsFormatted)
        {
            if (minutesFormatted)
            {
                numericPartsList.Add(new DurationPart("literal", durationFormat.MinuteSecondSeparator, Unit: null));
            }

            FormatNumericUnit(numericPartsList, durationFormat, Seconds, secondsValue, signDisplayed);
        }

        return numericPartsList;
    }

    /// <summary>PartitionDurationFormatPattern(durationFormat, duration)</summary>
    public static List<DurationPart> PartitionDurationFormatPattern(DurationFormatRecord durationFormat, double[] duration)
    {
        var result = new List<List<DurationPart>>();
        var signDisplayed = true;
        for (var i = 0; i < Units.Length; i++)
        {
            var (style, display) = durationFormat.UnitOptions[i];
            if (style is "numeric" or "2-digit")
            {
                var numericPartsList = FormatNumericUnits(durationFormat, duration, i, signDisplayed);
                if (numericPartsList.Count > 0)
                {
                    result.Add(numericPartsList);
                }

                break;
            }

            var nextUnitFractional = NextUnitFractional(durationFormat, i);
            var value = nextUnitFractional ? AddFractionalDigits(durationFormat, duration, duration[i]) : ToDecimal(duration[i], negativeZero: false);
            if (display is "always" || !value.IsZero)
            {
                var hideSign = !signDisplayed;
                if (signDisplayed)
                {
                    signDisplayed = false;
                    if (value.IsZero && DurationSign(duration) == -1)
                    {
                        value = new IntlDecimal(isNegative: true, BigInteger.Zero, 0);
                    }
                }

                var numberFormatUnit = NumberFormatUnits[i];
                var nf = durationFormat.GetNumberFormat(new DurationNumberFormatOptions(numberFormatUnit, style, TwoDigits: false, HideSign: hideSign, Fractional: nextUnitFractional));
                var list = new List<DurationPart>();
                foreach (var part in NumberFormatter.PartitionNumberPattern(nf, value).ToList())
                {
                    list.Add(new DurationPart(part.Type, part.Value, numberFormatUnit));
                }

                result.Add(list);
            }

            if (nextUnitFractional)
                break;
        }

        return ListFormatParts(durationFormat, result);
    }

    /// <summary>ListFormatParts(durationFormat, partitionedPartsList)</summary>
    private static List<DurationPart> ListFormatParts(DurationFormatRecord durationFormat, List<List<DurationPart>> partitionedPartsList)
    {
        var listPatterns = durationFormat.GetListPatterns();
        var strings = new string[partitionedPartsList.Count];
        var builder = new StringBuilder();
        for (var i = 0; i < strings.Length; i++)
        {
            builder.Clear();
            foreach (var part in partitionedPartsList[i])
            {
                builder.Append(part.Value);
            }

            strings[i] = builder.ToString();
        }

        var formattedPartsList = ListFormatting.CreatePartsFromList(listPatterns, strings);
        var partitionedPartsIndex = 0;
        var flattenedPartsList = new List<DurationPart>();
        foreach (var listPart in formattedPartsList)
        {
            if (listPart.Type is "element")
            {
                flattenedPartsList.AddRange(partitionedPartsList[partitionedPartsIndex]);
                partitionedPartsIndex++;
            }
            else
            {
                flattenedPartsList.Add(new DurationPart("literal", listPart.Value, Unit: null));
            }
        }

        return flattenedPartsList;
    }
}
