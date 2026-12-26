using System.Globalization;
using Meziantou.Framework.Fuzzing;

namespace Meziantou.Framework.Globalization.Fuzz;

/// <summary>The measures, the compact numbers and the durations: the units, the digits and the numbers.</summary>
public static class UnitsFuzzTargets
{
    // Languages with other digits, other group sizes, magnitudes of ten thousand, and many plural forms
    private static readonly string[] Locales = ["en", "fr", "de-CH", "ar-EG", "ar-EG-u-nu-latn", "hi", "en-IN", "ja", "ru", "pl", "cy", "und"];

    private static readonly string[] Inputs =
    [
        "meter|0", "meter|1", "meter|-1.5", "byte|1234567.891", "percent|0.5", "day|21", "kilometer-per-hour|42.5", "liter-per-kilometer|1e-7",
        "parsec|1", "meter-per-second-per-second|1", "|1", "meter|", "meter|abc", "meter|1e300", "meter|-0", "meter|79228162514264337593543950335",
        "meter|0.0000000000000000000000000001", "kilogram|9223372036854775807",
    ];

    private static readonly string[] Tokens = ["|", "-per-", "meter", "byte", "-", ".", "e", "0", "999999999"];

    // The tags of the unit tests: aliases, likely scripts, other scripts than the one of the data, extensions, and tags that are not well-formed
    private static readonly string[] LocaleTags =
    [
        "en", "EN_us", "en-UK", "en-Latn-GB", "en-GB-oxendict", "en-GB-x-private", "nb-NO", "iw-IL", "sh", "zh-TW", "zh-Hant-MY", "sr-Cyrl-ME", "pa-PK", "ur-Aran-PK", "uz-Cyrl-UZ", "pt-Latn-PT",
        "ar-EG", "ar-EG-u-nu-latn", "en-u-nu-thai", "en-u-nu", "en-US-u-hc-h23-nu-arab", "en-t-fr-u-nu-deva", "en-a-bbb-x-u-nu-thai", "ja-Latn-hepburn-heploc", "art-lojban", "xx", "und", "", "-",
        "en-", "en--US", "en-u-attr0-attr1-attr2-nu-beng", "x-private", "Latn", "root", "en-GB-u-" + string.Join('-', Enumerable.Range(0, 40).Select(i => $"attr{i}")),
    ];

    private static readonly string[] LocaleTokens = ["-", "_", "u", "x", "t", "nu", "ca", "hc", "h23", "latn", "arab", "thai", "en", "UK", "GB", "Latn", "Cyrl", "Hant", "419", "und", "iw", "nb", "gregory"];

    /// <summary>
    /// The input is a byte that picks the locale and the display, a byte per digit option, then the unit and the number separated by '|'.
    /// The unit is supported or rejected, the digits are valid or rejected, and the overloads of a number agree.
    /// </summary>
    [FuzzTarget("unit-format", MaxLength = 256)]
    [FuzzSeedSource(nameof(GetSeeds))]
    [FuzzDictionary(nameof(Tokens))]
    internal static void Unit(ReadOnlySpan<byte> data)
    {
        var options = FuzzReader.ReadByte(ref data);
        var digits = ReadDigits(ref data);
        var text = FuzzText.Decode(data);
        var separator = text.IndexOf('|', StringComparison.Ordinal);
        if (separator < 0)
            return;

        var unit = text[..separator];
        var locale = FuzzReader.Pick(Locales, (byte)(options / 3));
        UnitFormatter formatter;
        try
        {
            formatter = UnitFormatter.Get(locale, unit, (UnitDisplay)(options % 3), digits);
        }
        catch (ArgumentOutOfRangeException) when (digits is not null)
        {
            return;
        }
        catch (ArgumentException)
        {
            FuzzAssert.False(IsSupported(unit), $"The unit '{unit}' is rejected");
            return;
        }

        FuzzAssert.True(IsSupported(unit), $"The unit '{unit}' is accepted");
        FuzzAssert.Equal(unit.ToLowerInvariant(), formatter.Unit, "The unit differs");
        CheckNumbers(text[(separator + 1)..], formatter.Format, formatter.Format, formatter.Format);

        if (decimal.TryParse(text[(separator + 1)..], NumberStyles.Float, CultureInfo.InvariantCulture, out var value))
        {
            var range = formatter.FormatRange(value, value);
            FuzzAssert.True(range.Length > 0, "The range is empty");
        }
    }

    /// <summary>
    /// The input is a byte that picks the locale and the display, then the unit and the number separated by '|'. The pattern of the plural form of the number,
    /// filled with the number alone, makes the text of the measure.
    /// </summary>
    [FuzzTarget("unit-pattern", MaxLength = 128)]
    [FuzzSeedSource(nameof(GetPatternSeeds))]
    [FuzzDictionary(nameof(Tokens))]
    internal static void Pattern(byte options, string text)
    {
        var separator = text.IndexOf('|', StringComparison.Ordinal);
        if (separator < 0 || !IsSupported(text[..separator]) || !decimal.TryParse(text[(separator + 1)..], NumberStyles.Float, CultureInfo.InvariantCulture, out var value))
            return;

        // The compact notation writes the numbers below 1000 as they are
        value = Math.Round(value, 3, MidpointRounding.AwayFromZero);
        if (Math.Abs(value) >= 1000)
            return;

        // The place of the sign of a percentage depends on the locale
        var formatter = UnitFormatter.Get(FuzzReader.Pick(Locales, (byte)(options / 3)), text[..separator], (UnitDisplay)(options % 3));
        if (value < 0 && formatter is { Unit: "percent", Display: not UnitDisplay.Long })
            return;

        var numbers = CompactNumberFormatter.Get(formatter.Locale + "-u-nu-" + formatter.NumberingSystem, digits: new NumberDigits { MaximumFractionDigits = 3 });

        // The plural form is the one of the displayed number, which has no trailing zeros
        var category = PluralRules.Get(formatter.Locale).Select(PluralOperands.Parse(Math.Abs(value).ToString("0.###", CultureInfo.InvariantCulture)));
        var pattern = formatter.GetPattern(category);
        FuzzAssert.True(pattern.Split("{0}").Length <= 2, $"The pattern '{pattern}' has several numbers");
        FuzzAssert.Equal(pattern.Replace("{0}", numbers.Format(value), StringComparison.Ordinal), formatter.Format(value), $"The pattern '{pattern}' does not make the text");
    }

    /// <summary>The input is a byte that picks the locale and the display, a byte per digit option, then the number.</summary>
    [FuzzTarget("compact-number-format", MaxLength = 128)]
    [FuzzSeedSource(nameof(GetNumberSeeds))]
    [FuzzDictionary(nameof(Tokens))]
    internal static void CompactNumber(ReadOnlySpan<byte> data)
    {
        var options = FuzzReader.ReadByte(ref data);
        var digits = ReadDigits(ref data);
        CompactNumberFormatter formatter;
        try
        {
            formatter = CompactNumberFormatter.Get(FuzzReader.Pick(Locales, (byte)(options / 2)), (CompactDisplay)(options % 2), digits);
        }
        catch (ArgumentOutOfRangeException) when (digits is not null)
        {
            return;
        }

        CheckNumbers(FuzzText.Decode(data), formatter.Format, formatter.Format, formatter.Format);
    }

    /// <summary>
    /// The input is a byte that picks the locale, the style and the fraction digits, then the ticks of a duration. A duration and its opposite
    /// have the same units, and only a zero duration is empty, except in the digital style.
    /// </summary>
    [FuzzTarget("duration-format", MaxLength = 9)]
    [FuzzSeedSource(nameof(GetDurationSeeds))]
    internal static void Duration(ReadOnlySpan<byte> data)
    {
        var options = FuzzReader.ReadByte(ref data);
        Span<byte> ticksBytes = stackalloc byte[8];
        data[..Math.Min(8, data.Length)].CopyTo(ticksBytes);
        var duration = TimeSpan.FromTicks(BitConverter.ToInt64(ticksBytes));
        var style = (DurationStyle)(options % 4);
        int? fractionalDigits = options / 4 % 11 is var d && d < 10 ? d : null;
        var formatter = DurationFormatter.Get(FuzzReader.Pick(Locales, (byte)(options / 44)), style, fractionalDigits);
        var text = formatter.Format(duration);
        FuzzAssert.Equal(duration == TimeSpan.Zero && style is not DurationStyle.Digital, text.Length == 0, $"The text of {duration} is '{text}'");

        // A duration and its opposite can have the same text: the minus sign goes in the number of the first unit, and some languages write
        // one unit without a number (Arabic writes one day as a word), as Intl.DurationFormat does
        if (duration != TimeSpan.MinValue && duration != TimeSpan.Zero)
            FuzzAssert.True(formatter.Format(-duration).Length > 0, "The opposite duration is empty");
    }

    private static void CheckNumbers(string text, Func<long, string> formatLong, Func<double, string> formatDouble, Func<decimal, string> formatDecimal)
    {
        if (double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var number))
        {
            var formatted = formatDouble(number);
            FuzzAssert.True(formatted.Length > 0, "The text is empty");

            // The shortest representation of the double, which has at most 17 significant digits: a decimal holds it when it has at most 28 fraction
            // digits. "R" is not always the shortest representation that round-trips: 2^-25 is "2.980232238769531E-08", another double
            var shortest = number.ToString("R", CultureInfo.InvariantCulture);
            if (Math.Abs(number) is < 1e15 and >= 1e-10 && double.Parse(shortest, CultureInfo.InvariantCulture) == number &&
                decimal.TryParse(shortest, NumberStyles.Float, CultureInfo.InvariantCulture, out var exact))
                FuzzAssert.Equal(formatted, formatDecimal(exact), $"The double and the decimal {exact} differ");

            // -0 is "-0", but the integer 0 is "0"
            if (number == Math.Truncate(number) && Math.Abs(number) < 1e15 && !(number == 0 && double.IsNegative(number)))
                FuzzAssert.Equal(formatted, formatLong((long)number), $"The double and the integer {number} differ");
        }

        if (decimal.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value))
            FuzzAssert.True(formatDecimal(value).Length > 0, "The text is empty");
    }

    // A byte of flags, then a byte per option that it sets: no flags is the default digits
    private static NumberDigits? ReadDigits(ref ReadOnlySpan<byte> data)
    {
        var flags = FuzzReader.ReadByte(ref data);
        if (flags == 0)
            return null;

        int? Read(ref ReadOnlySpan<byte> data, int flag) => (flags & flag) != 0 ? FuzzReader.ReadByte(ref data) % 32 : null;

        var integerDigits = Read(ref data, 1);
        return new NumberDigits
        {
            MinimumIntegerDigits = integerDigits ?? 1,
            MinimumFractionDigits = Read(ref data, 2),
            MaximumFractionDigits = Read(ref data, 4),
            MinimumSignificantDigits = Read(ref data, 8),
            MaximumSignificantDigits = Read(ref data, 16),
        };
    }

    private static bool IsSupported(string unit)
    {
        var parts = unit.ToLowerInvariant().Split("-per-");
        return parts.Length is 1 or 2 && parts.All(UnitFormatter.SupportedUnits.Contains);
    }

    /// <summary>
    /// The input is the language tag of the locale. Every text has a locale, the root when it is not a well-formed tag, and the formatters do not depend on
    /// the spelling of the tag: its case, its separators and its private subtags change nothing, and the locale of a formatter gives the same texts.
    /// </summary>
    [FuzzTarget("units-locale", MaxLength = 1024)]
    [FuzzSeedSource(nameof(GetLocaleSeeds))]
    [FuzzDictionary(nameof(LocaleTokens))]
    internal static void LocaleTag(string text)
    {
        // The formatter of the tag, then the ones of the other spellings
        var expected = Format(text);
        FuzzAssert.Equal(expected, Format(ToUpperAscii(text).Replace('-', '_')), "The case or the separator changes the result");
        FuzzAssert.Equal(expected, Format(text + "-x-private"), "A private subtag changes the result");

        var formatter = UnitFormatter.Get(text, "meter");
        FuzzAssert.Equal(expected, Format(formatter.Locale + "-u-nu-" + formatter.NumberingSystem), "The locale of the formatter changes the result");

        static string Format(string locale)
        {
            var unit = UnitFormatter.Get(locale, "kilometer-per-hour", UnitDisplay.Long);
            var compactNumber = CompactNumberFormatter.Get(locale, CompactDisplay.Long);
            var duration = DurationFormatter.Get(locale, DurationStyle.Long);
            FuzzAssert.Equal(unit.Locale, compactNumber.Locale, "The units and the compact numbers have not the same locale");
            FuzzAssert.Equal(unit.Locale, duration.Locale, "The units and the durations have not the same locale");
            return string.Join('|', unit.Locale, unit.NumberingSystem, unit.Format(1234567.5), unit.FormatRange(1, 2), compactNumber.Format(15300), duration.Format(new TimeSpan(1, 2, 3, 4)));
        }
    }

    // The tags are ASCII: ToUpperInvariant would also change other letters
    private static string ToUpperAscii(string text) => string.Concat(text.Select(c => char.IsAsciiLetterLower(c) ? char.ToUpperInvariant(c) : c));

    private static IEnumerable<(string Name, byte[] Data)> GetSeeds()
    {
        for (var i = 0; i < Inputs.Length; i++)
        {
            yield return FuzzSeed.FromText($"unit-{i}", [(byte)(i * 5), 0], Inputs[i]);
        }

        yield return FuzzSeed.FromText("unit-digits", [0, 0b11110, 1, 3, 2, 5], "meter|1.23456");
        yield return FuzzSeed.FromText("unit-invalid-digits", [0, 0b110, 5, 2], "meter|1");
    }

    private static IEnumerable<(string Name, byte[] Data)> GetPatternSeeds()
    {
        for (var i = 0; i < Inputs.Length; i++)
        {
            yield return FuzzSeed.FromText($"unit-{i}", [(byte)(i * 5)], Inputs[i]);
        }

        // Arabic writes 1 and 2 without a number, and the other forms of each language
        foreach (var number in (string[])["1", "2", "3", "11", "21", "100", "1.5", "-1", "-0.5"])
        {
            yield return FuzzSeed.FromText($"day-{number}", [10], "day|" + number);
            yield return FuzzSeed.FromText($"percent-{number}", [24], "percent|" + number);
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetNumberSeeds()
    {
        string[] numbers = ["0", "1", "999", "1000", "1234", "15300", "1000000", "-4321", "1e16", "1.2e9", "0.001", "abc"];
        for (var i = 0; i < numbers.Length; i++)
        {
            yield return FuzzSeed.FromText($"number-{i}", [(byte)(i * 3), 0], numbers[i]);
        }

        yield return FuzzSeed.FromText("number-digits", [0, 0b100, 2], "1234");
    }

    private static IEnumerable<(string Name, byte[] Data)> GetDurationSeeds()
    {
        long[] ticks = [0, 1, -1, TimeSpan.TicksPerSecond, -90 * TimeSpan.TicksPerMinute, 15_000, 27_369_000_789_0000, long.MaxValue, long.MinValue];
        for (var i = 0; i < ticks.Length; i++)
        {
            yield return ($"duration-{i}", [(byte)(i * 17), .. BitConverter.GetBytes(ticks[i])]);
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
