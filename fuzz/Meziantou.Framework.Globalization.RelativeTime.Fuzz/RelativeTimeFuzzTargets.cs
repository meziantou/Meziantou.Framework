using System.Globalization;
using Meziantou.Framework.Fuzzing;

namespace Meziantou.Framework.Globalization.Fuzz;

/// <summary>The relative times: the numbers, the units and the locales.</summary>
public static class RelativeTimeFuzzTargets
{
    private static readonly string[] Locales = ["en", "fr", "de", "ar-EG", "he", "ru", "pl", "ja", "cy", "lv", "und"];

    private static readonly string[] Numbers = ["0", "-0", "1", "-1", "2", "-2", "3", "1.5", "-100", "21", "1e21", "-1e-7", "1234567.891", "NaN", "Infinity", "abc"];

    private static readonly string[] Tokens = ["-", ".", "e", "0", "1", "2", "Infinity", "NaN"];

    // The numbers of ticks of the unit tests: the limits of the units, and of TimeSpan
    private static readonly string[] Ticks = ["0", "-1", "-5000000", "9999999", "10000000", "-599999999", "600000000", "-35999999999", "36000000000", "71999999999", "-863999999999", "864000000000", "-6047999999999", "6048000000000", "25920000000000", "-26297459999999", "26297460000000", "-314496000000000", "315569520000000", "-3155695200000000", "9223372036854775807", "-9223372036854775808"];

    private static readonly string[] TickTokens = ["-", "0", "1", "9", "10000000", "600000000", "36000000000", "864000000000", "6048000000000", "26297460000000", "315569520000000", "9223372036854775807", "-9223372036854775808"];

    /// <summary>
    /// The input is a byte that picks the locale, the style, the numeric option and the unit, then the number. A finite number has a text, the
    /// words of the locale only replace the integers, and the others are rejected.
    /// </summary>
    [FuzzTarget("relative-time-format", MaxLength = 128)]
    [FuzzSeedSource(nameof(GetSeeds))]
    [FuzzDictionary(nameof(Tokens))]
    internal static void Format(byte options, string text)
    {
        if (!double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value))
            return;

        var style = (RelativeTimeStyle)(options % 3);
        var unit = (RelativeTimeUnit)(options / 3 % 8);
        var locale = FuzzReader.Pick(Locales, (byte)(options / 24));
        var numeric = RelativeTimeFormatter.Get(locale, style, RelativeTimeNumeric.Always);
        var auto = RelativeTimeFormatter.Get(locale, style, RelativeTimeNumeric.Auto);
        if (!double.IsFinite(value))
        {
            try
            {
                numeric.Format(value, unit);
                FuzzAssert.Fail($"{value} is accepted");
            }
            catch (ArgumentOutOfRangeException)
            {
            }

            return;
        }

        var formatted = numeric.Format(value, unit);
        FuzzAssert.True(formatted.Length > 0, "The text is empty");
        if (value != Math.Truncate(value))
            FuzzAssert.Equal(formatted, auto.Format(value, unit), "The words of the locale replace a number that is not an integer");
    }

    /// <summary>
    /// The input is a byte that picks the locale, the style and the numeric option, then a number of ticks. Every time has a text, the time between
    /// two dates has the text of their difference, and the units are counted whole: a time that loses less than a second keeps its text.
    /// </summary>
    [FuzzTarget("relative-time-format-timespan", MaxLength = 64)]
    [FuzzSeedSource(nameof(GetTimeSpanSeeds))]
    [FuzzDictionary(nameof(TickTokens))]
    internal static void FormatTimeSpan(byte options, string text)
    {
        if (!long.TryParse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var ticks))
            return;

        var style = (RelativeTimeStyle)(options % 3);
        var numeric = (RelativeTimeNumeric)(options / 3 % 2);
        var locale = FuzzReader.Pick(Locales, (byte)(options / 6));
        var formatter = RelativeTimeFormatter.Get(locale, style, numeric);
        var offset = TimeSpan.FromTicks(ticks);
        var formatted = formatter.Format(offset);
        FuzzAssert.True(formatted.Length > 0, "The text is empty");

        var relativeTo = new DateTimeOffset(2026, 12, 19, 12, 0, 0, TimeSpan.Zero);
        if (ticks >= DateTimeOffset.MinValue.UtcTicks - relativeTo.UtcTicks && ticks <= DateTimeOffset.MaxValue.UtcTicks - relativeTo.UtcTicks)
            FuzzAssert.Equal(formatted, formatter.Format(relativeTo + offset, relativeTo), "The time between two dates differs from their difference");

        var wholeSeconds = ticks / TimeSpan.TicksPerSecond * TimeSpan.TicksPerSecond;
        if (wholeSeconds != 0)
            FuzzAssert.Equal(formatted, formatter.Format(TimeSpan.FromTicks(wholeSeconds)), "A fraction of a second changes the text");
    }

    private static IEnumerable<(string Name, byte[] Data)> GetTimeSpanSeeds()
    {
        for (var i = 0; i < Ticks.Length; i++)
        {
            yield return FuzzSeed.FromText($"ticks-{i}", [(byte)(i * 11)], Ticks[i]);
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetSeeds()
    {
        for (var i = 0; i < Numbers.Length; i++)
        {
            yield return FuzzSeed.FromText($"number-{i}", [(byte)(i * 13)], Numbers[i]);
        }
    }
}
