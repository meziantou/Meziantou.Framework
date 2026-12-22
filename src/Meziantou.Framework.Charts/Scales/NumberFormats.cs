using System.Globalization;

namespace Meziantou.Framework.Charts;

/// <summary>Number formats for the tick labels of the scales (<see cref="ContinuousScale.TickFormat"/>). They use the invariant culture.</summary>
public static class NumberFormats
{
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

        return rounded.ToString("#,##0.######", CultureInfo.InvariantCulture);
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
    /// the noise of the computed values.
    /// </summary>
    internal static string Label(double value)
    {
        var magnitude = Math.Abs(value);
        if (!(magnitude is >= 1e5 and < 1e15))
            return Default(value);

        return Math.Round(value, MidpointRounding.AwayFromZero).ToString("#,##0", CultureInfo.InvariantCulture);
    }

    /// <summary>Creates the format of the labels of values an application chose: as many decimals as the value that needs the most, so the labels line up.</summary>
    internal static Func<double, string> ForValues(IReadOnlyList<double> values)
    {
        var decimals = 0;
        foreach (var value in values)
        {
            if (!double.IsFinite(value) || value == 0)
                continue;

            if (Math.Abs(value) is >= 1e15 or < 1e-6)
                return Default;

            // The noise of a computed value, such as 0.1 + 0.2, needs no decimal
            var rounded = RoundSignificant(value, 12);
            var count = CountDecimals(rounded);
            decimals = Math.Max(decimals, count is > 6 ? Math.Min(count, CountDecimals(RoundSignificant(value, 6))) : count);
        }

        return Fixed(decimals);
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
