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

    // The tags of the unit tests: aliases, likely scripts, other scripts than the one of the data, extensions, and tags that are not well-formed
    private static readonly string[] LocaleTags =
    [
        "en", "EN_us", "en-UK", "en-Latn-GB", "en-GB-oxendict", "en-GB-x-private", "nb-NO", "iw-IL", "sh", "zh-TW", "zh-Hant-MY", "sr-Cyrl-ME", "pa-PK", "ur-Aran-PK", "uz-Cyrl-UZ", "pt-Latn-PT",
        "ar-EG", "ar-EG-u-nu-latn", "en-u-nu-thai", "en-u-nu", "en-US-u-hc-h23-nu-arab", "en-t-fr-u-nu-deva", "en-a-bbb-x-u-nu-thai", "ja-Latn-hepburn-heploc", "art-lojban", "xx", "und", "", "-",
        "en-", "en--US", "en-u-attr0-attr1-attr2-nu-beng", "x-private", "Latn", "root", "en-GB-u-" + string.Join('-', Enumerable.Range(0, 40).Select(i => $"attr{i}")),
    ];

    private static readonly string[] LocaleTokens = ["-", "_", "u", "x", "t", "nu", "ca", "hc", "h23", "latn", "arab", "thai", "en", "UK", "GB", "Latn", "Cyrl", "Hant", "419", "und", "iw", "nb", "gregory"];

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

    /// <summary>
    /// The input is a byte that picks the locale and the style, a byte that picks the unit, then a number of eighths, which are exact in base 2 and in base 10.
    /// The pattern of the tense and the plural form of the number, filled with the number, makes its text, and the phrases replace the text of the integers.
    /// </summary>
    [FuzzTarget("relative-time-patterns", MaxLength = 4)]
    [FuzzSeedSource(nameof(GetPatternSeeds))]
    internal static void Patterns(byte options, byte unitOption, short eighths)
    {
        // The numbers below 1000 have no group separator
        if (eighths is <= -8000 or >= 8000)
            return;

        var style = (RelativeTimeStyle)(options % 3);
        var unit = (RelativeTimeUnit)(unitOption % 8);
        var formatter = RelativeTimeFormatter.Get(FuzzReader.Pick(Locales, (byte)(options / 3)) + "-u-nu-latn", style);
        var auto = RelativeTimeFormatter.Get(formatter.Locale + "-u-nu-latn", style, RelativeTimeNumeric.Auto);
        var value = eighths / 8d;
        var number = Math.Abs(eighths) / 8m;
        var formatted = formatter.Format(value, unit);

        var category = PluralRules.Get(formatter.Locale).Select(number);
        var pattern = formatter.GetPattern(unit, eighths < 0 ? RelativeTimeTense.Past : RelativeTimeTense.Future, category);
        var parts = pattern.Split("{0}");
        FuzzAssert.True(parts.Length <= 2, $"The pattern '{pattern}' has several numbers");
        if (parts.Length == 1)
        {
            FuzzAssert.Equal(pattern, formatted, "The pattern without a number is not the text");
        }
        else
        {
            FuzzAssert.True(formatted.StartsWith(parts[0], StringComparison.Ordinal) && formatted.EndsWith(parts[1], StringComparison.Ordinal), $"'{formatted}' does not have the pattern '{pattern}'");
            var actual = formatted[parts[0].Length..^parts[1].Length];
            var expected = number.ToString(CultureInfo.InvariantCulture);
            FuzzAssert.Equal(expected.Length, actual.Length, $"'{formatted}' does not have the number {expected}");
            for (var i = 0; i < expected.Length; i++)
            {
                // The decimal separator is the one of the locale
                FuzzAssert.True(expected[i] == '.' ? !char.IsAsciiDigit(actual[i]) : actual[i] == expected[i], $"'{formatted}' does not have the number {expected}");
            }
        }

        var phrase = eighths % 8 == 0 ? formatter.GetPhrase(eighths / 8, unit) : null;
        FuzzAssert.Equal(phrase ?? formatted, auto.Format(value, unit), "The phrase is not the text of the number");
    }

    /// <summary>
    /// The input is the language tag of the locale. Every text has a locale, the root when it is not a well-formed tag, and the formatter does not depend on
    /// the spelling of the tag: its case, its separators and its private subtags change nothing, and the locale of a formatter gives the same texts.
    /// </summary>
    [FuzzTarget("relative-time-locale", MaxLength = 1024)]
    [FuzzSeedSource(nameof(GetLocaleSeeds))]
    [FuzzDictionary(nameof(LocaleTokens))]
    internal static void LocaleTag(string text)
    {
        // The formatter of the tag, then the ones of the other spellings
        var expected = Format(text);
        FuzzAssert.Equal(expected, Format(ToUpperAscii(text).Replace('-', '_')), "The case or the separator changes the result");
        FuzzAssert.Equal(expected, Format(text + "-x-private"), "A private subtag changes the result");

        var formatter = RelativeTimeFormatter.Get(text);
        FuzzAssert.Equal(expected, Format(formatter.Locale + "-u-nu-" + formatter.NumberingSystem), "The locale of the formatter changes the result");

        static string Format(string locale)
        {
            var formatter = RelativeTimeFormatter.Get(locale, RelativeTimeStyle.Long, RelativeTimeNumeric.Auto);
            return string.Join('|', formatter.Locale, formatter.NumberingSystem, formatter.Format(-1, RelativeTimeUnit.Day), formatter.Format(1234.5, RelativeTimeUnit.Hour));
        }
    }

    // The tags are ASCII: ToUpperInvariant would also change other letters
    private static string ToUpperAscii(string text) => string.Concat(text.Select(c => char.IsAsciiLetterLower(c) ? char.ToUpperInvariant(c) : c));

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

    private static IEnumerable<(string Name, byte[] Data)> GetPatternSeeds()
    {
        short[] eighths = [0, 8, -8, 16, -16, 24, -24, 12, -4, 40, -88, 168, 7999, -7999, 8000];
        for (var i = 0; i < eighths.Length; i++)
        {
            yield return ($"eighths-{i}", [(byte)(i * 7), (byte)i, .. BitConverter.GetBytes(eighths[i])]);
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetLocaleSeeds()
    {
        for (var i = 0; i < LocaleTags.Length; i++)
        {
            yield return FuzzSeed.FromText($"locale-{i}", LocaleTags[i]);
        }
    }
}
