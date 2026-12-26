using System.Globalization;

namespace Meziantou.Framework.Charts;

/// <summary>Number formats for the tick labels of the scales (<see cref="ContinuousScale.TickFormat"/>). They use the invariant culture.</summary>
public static class NumberFormats
{
    // 2^53: a double has every integer up to it
    private const double MaxExactInteger = 9007199254740992;

    private static readonly string[] SiPrefixes = ["", "k", "M", "G", "T", "P", "E"];
    private static readonly string[] SmallSiPrefixes = ["", "m", "\u00B5", "n", "p"];

    /// <summary>Formats a number with at most 6 significant digits and thousands separators, such as <c>1,234.5</c>.</summary>
    /// <param name="value">The number.</param>
    /// <returns>The text.</returns>
    public static string Default(double value)
    {
        if (!double.IsFinite(value))
            return value.ToString(CultureInfo.InvariantCulture);

        var rounded = RoundSignificant(value, 6);
        if (rounded == 0)
            return "0";

        var magnitude = Math.Abs(rounded);
        if (magnitude is >= 1e15 or < 1e-6)
            return rounded.ToString("0.#####E+0", CultureInfo.InvariantCulture);

        // Under 0.1, the 6 significant digits can be after the last decimal
        return magnitude is >= 0.1 and < 1e6 ? FormatMillionths(rounded) : rounded.ToString("#,##0.######", CultureInfo.InvariantCulture);
    }

    // Writes a number that has 6 decimals and 6 digits before them at most as the "#,##0.######" format, whose
    // interpretation is slow: the tooltips of the marks have many numbers
    private static string FormatMillionths(double value)
    {
        Span<char> buffer = stackalloc char[16];
        var position = buffer.Length;
        var (whole, fraction) = Math.DivRem((long)Math.Round(Math.Abs(value) * 1_000_000, MidpointRounding.ToEven), 1_000_000);
        if (fraction != 0)
        {
            var isTrailing = true;
            for (var i = 0; i < 6; i++)
            {
                (fraction, var digit) = Math.DivRem(fraction, 10);
                isTrailing &= digit is 0;
                if (!isTrailing)
                {
                    buffer[--position] = (char)('0' + digit);
                }
            }

            buffer[--position] = '.';
        }

        var digits = 0;
        do
        {
            if (digits is 3)
            {
                buffer[--position] = ',';
            }

            (whole, var digit) = Math.DivRem(whole, 10);
            buffer[--position] = (char)('0' + digit);
            digits++;
        }
        while (whole != 0);

        if (value < 0)
        {
            buffer[--position] = '-';
        }

        return new string(buffer[position..]);
    }

    /// <summary>
    /// Formats a number with an SI prefix: <c>k</c>, <c>M</c>, <c>G</c>, <c>T</c>, <c>P</c> or <c>E</c> from 1,000, such as
    /// <c>1.5k</c> or <c>20M</c>, and <c>m</c>, <c>µ</c>, <c>n</c> or <c>p</c> under 0.01, such as <c>1.2m</c>. The numbers
    /// between them have no prefix, such as <c>0.5</c>.
    /// </summary>
    /// <param name="value">The number.</param>
    /// <returns>The text.</returns>
    public static string Si(double value)
    {
        if (!double.IsFinite(value))
            return value.ToString(CultureInfo.InvariantCulture);

        var magnitude = Math.Abs(value);
        if (magnitude is > 0 and < 0.01)
            return FormatSmallSi(value);

        var group = 0;
        while (magnitude >= 1000 && group < SiPrefixes.Length - 1)
        {
            magnitude /= 1000;
            group++;
        }

        // 999,950 is 1M, not 1,000k
        var rounded = RoundSignificant(magnitude, 4);
        if (rounded >= 1000 && group < SiPrefixes.Length - 1)
        {
            rounded /= 1000;
            group++;
        }

        var number = rounded.ToString("0.###", CultureInfo.InvariantCulture);
        var text = number + SiPrefixes[group];
        return value < 0 && number is not "0" ? "-" + text : text;
    }

    private static string FormatSmallSi(double value)
    {
        // Under the smallest prefix, a number is written with an exponent
        var magnitude = Math.Abs(value);
        if (magnitude < 1e-12)
            return Default(value);

        var group = 0;
        while (magnitude < 1 && group < SmallSiPrefixes.Length - 1)
        {
            magnitude *= 1000;
            group++;
        }

        // 0.00099999 is 1m, not 1,000µ
        var rounded = RoundSignificant(magnitude, 4);
        if (rounded >= 1000)
        {
            rounded /= 1000;
            group--;
        }

        return (value < 0 ? "-" : string.Empty) + rounded.ToString("0.###", CultureInfo.InvariantCulture) + SmallSiPrefixes[group];
    }

    /// <summary>
    /// Formats a value for the labels and the tooltips the marks generate. Nothing tells the reader that such a value is
    /// rounded, so the digits of its integer part are all exact; the decimals are rounded to 6 significant digits, to remove
    /// the noise of the computed values. The numbers over 2^53, whose last digits a double does not have, have an exponent.
    /// </summary>
    internal static string Label(double value)
    {
        var magnitude = Math.Abs(value);
        if (!(magnitude is >= 1e5 and <= MaxExactInteger))
            return Default(value);

        // A long, because the format of a double only has 15 digits
        return ((long)Math.Round(value, MidpointRounding.AwayFromZero)).ToString("#,##0", CultureInfo.InvariantCulture);
    }

    /// <summary>
    /// Creates the format of the labels of values an application chose, which shows the digits of these values, so that two
    /// values never have the same label.
    /// </summary>
    /// <param name="values">The values.</param>
    /// <param name="aligned">Whether all the labels have as many decimals as the value that needs the most, so they line up, instead of the decimals of their own value.</param>
    internal static Func<double, string> ForValues(IReadOnlyList<double> values, bool aligned)
    {
        var numbers = values.Where(value => double.IsFinite(value) && value != 0).ToArray();

        // The computed values, such as 1 / 3, are rounded to 6 digits, or to those that tell them apart
        var digits = 6;
        var count = CountDistinct(15);
        while (digits < 15 && CountDistinct(digits) < count)
        {
            digits++;
        }

        if (!aligned || Array.Exists(numbers, value => Math.Abs(value) is >= 1e15 or < 1e-6))
            return value => FormatDigits(RemoveNoise(value, digits));

        return Fixed(numbers.Select(value => CountDecimals(RemoveNoise(value, digits))).DefaultIfEmpty().Max());

        int CountDistinct(int digits) => numbers.Select(value => RemoveNoise(value, digits)).Distinct().Count();
    }

    /// <summary>Returns a value as it was written when it has at most 15 digits, else without the noise of a computation, such as 0.1 + 0.2, or rounded to a number of digits when it needs all of them, such as 1 / 3.</summary>
    private static double RemoveNoise(double value, int digits)
    {
        if (!double.IsFinite(value) || (Math.Abs(value) <= MaxExactInteger && double.IsInteger(value)) || Round(value, 15) == value)
            return value;

        var rounded = Round(value, 12);
        return rounded == Round(value, 11) ? rounded : Round(value, digits);

        // The text is the exact decimal rounding of the value, whatever its magnitude
        static double Round(double value, int digits) => double.Parse(value.ToString("E" + (digits - 1).ToString(CultureInfo.InvariantCulture), CultureInfo.InvariantCulture), CultureInfo.InvariantCulture);
    }

    /// <summary>Formats a number with all its digits, up to 15.</summary>
    private static string FormatDigits(double value)
    {
        if (!double.IsFinite(value))
            return value.ToString(CultureInfo.InvariantCulture);

        return Math.Abs(value) switch
        {
            0 => "0",
            < 1e-6 => value.ToString("0.##############E+0", CultureInfo.InvariantCulture),
            < 1e15 => value.ToString("#,##0.####################", CultureInfo.InvariantCulture),

            // A round number, such as 1E+15, is easier to read with an exponent
            <= MaxExactInteger when RoundSignificant(value, 6) != value => Label(value),
            _ => value.ToString("0.##############E+0", CultureInfo.InvariantCulture),
        };
    }

    private static int CountDecimals(double value)
    {
        // The value may have more decimals than its rounding keeps: none of them is needed then
        for (var decimals = 0; decimals < 15; decimals++)
        {
            if (DecimalRounding.Round(value, decimals) == value)
                return decimals;
        }

        return 15;
    }

    /// <summary>Creates a format with a fixed number of decimals and thousands separators.</summary>
    /// <param name="decimals">The number of decimals.</param>
    /// <returns>The format.</returns>
    public static Func<double, string> Fixed(int decimals)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(decimals);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(decimals, 15);
        var format = decimals is 0 ? "#,##0" : "#,##0." + new string('0', decimals);
        return value => Normalize(DecimalRounding.Round(value, decimals)).ToString(format, CultureInfo.InvariantCulture);
    }

    /// <summary>Creates a format that shows a ratio as a percentage: 0.25 is <c>25%</c>.</summary>
    /// <param name="decimals">The number of decimals of the percentage.</param>
    /// <returns>The format.</returns>
    public static Func<double, string> Percent(int decimals = 0)
    {
        var format = Fixed(decimals);
        return value => format(value * 100) + "%";
    }

    /// <summary>Formats a tick with as many decimals as the step between the ticks needs, so the labels line up.</summary>
    internal static string ForStep(double value, double step)
    {
        if (!(step > 0) || !double.IsFinite(step))
            return Default(value);

        var decimals = (int)Math.Max(0, Math.Ceiling(-Math.Log10(step) - 1e-9));
        if (decimals > 15 || Math.Abs(value) >= 1e15)
            return Default(value);

        var format = decimals is 0 ? "#,##0" : "#,##0." + new string('0', decimals);
        return Normalize(DecimalRounding.Round(value, decimals)).ToString(format, CultureInfo.InvariantCulture);
    }

    internal static double RoundSignificant(double value, int digits)
    {
        if (value == 0 || !double.IsFinite(value))
            return value;

        var scale = (int)Math.Floor(Math.Log10(Math.Abs(value))) + 1;
        var decimals = digits - scale;
        if (decimals is >= 0 and <= 15)
            return DecimalRounding.Round(value, decimals);

        var factor = Math.Pow(10, scale - digits);
        return Math.Round(value / factor, MidpointRounding.AwayFromZero) * factor;
    }

    private static double Normalize(double value) => value == 0 ? 0 : value;
}
