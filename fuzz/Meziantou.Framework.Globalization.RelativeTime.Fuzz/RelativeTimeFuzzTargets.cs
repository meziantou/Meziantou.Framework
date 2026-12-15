using System.Globalization;
using Meziantou.Framework.Fuzzing;

namespace Meziantou.Framework.Globalization.Fuzz;

/// <summary>The relative times: the numbers, the units and the locales.</summary>
public static class RelativeTimeFuzzTargets
{
    private static readonly string[] Locales = ["en", "fr", "de", "ar-EG", "he", "ru", "pl", "ja", "cy", "lv", "und"];

    private static readonly string[] Numbers = ["0", "-0", "1", "-1", "2", "-2", "3", "1.5", "-100", "21", "1e21", "-1e-7", "1234567.891", "NaN", "Infinity", "abc"];

    private static readonly string[] Tokens = ["-", ".", "e", "0", "1", "2", "Infinity", "NaN"];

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

    private static IEnumerable<(string Name, byte[] Data)> GetSeeds()
    {
        for (var i = 0; i < Numbers.Length; i++)
        {
            yield return FuzzSeed.FromText($"number-{i}", [(byte)(i * 13)], Numbers[i]);
        }
    }
}
