using System.Globalization;
using Meziantou.Framework.Fuzzing;

namespace Meziantou.Framework.Globalization.Fuzz;

/// <summary>The plural rules: the numbers, read from their text, and the names of the locales.</summary>
public static class PluralRulesFuzzTargets
{
    // Languages that use each of the operands, the moduli and the "c" exponent
    private static readonly string[] Locales =
    [
        "en", "fr", "ar", "pl", "ru", "lt", "lv", "ceb", "da", "is", "kw", "sl", "si", "pt-PT", "gv", "br", "ja",
    ];

    private static readonly string[] Numbers =
    [
        "0", "1", "-1", "2", "5", "11", "21", "100", "1.0", "1.50", "0.01", "-0.0", "1000000", "1c6", "1.2c6", "1.2345e3", "1c0", "999999999999999999",
        "1000000000000000000", "12345678901234567890123", "1.0000000000000000000000001", "79228162514264337593543950335", "9223372036854775807",
        "-9223372036854775808", "", "-", "1.", ".1", "1c", "1c12345", "1,000", "abc",
    ];

    private static readonly string[] NumberTokens = ["-", ".", "c", "e", "0", "00", "000000", "999999999999999999"];

    private static readonly string[] LocaleNames =
    [
        "en", "EN-us", "pt-BR", "pt-PT", "pt_pt", "pt-PT-u-nu-latn", "zh-Hant-TW", "kok-Latn-IN", "xx-YY", "und", "", "-", "en-", "-en",
        "iw", "ji-001", "sh", "no-nyn", "pt-Latn-PT", "pt_latn_pt_x", "en-x-a-b-c-d-e-f",
    ];

    private static readonly string[] LocaleTokens = ["-", "_", "en", "pt", "PT", "kok", "Latn", "und", "iw", "ji", "nyn"];

    /// <summary>
    /// The input is a byte that picks the locale and the type of the rules, then the text of a number. The spellings of a number have the same operands,
    /// whichever the method that creates them, and every number has a category of the language.
    /// </summary>
    [FuzzTarget("plural-number", MaxLength = 256)]
    [FuzzSeedSource(nameof(GetNumberSeeds))]
    [FuzzDictionary(nameof(NumberTokens))]
    internal static void Number(byte rulesIndex, string text)
    {
        if (!PluralOperands.TryParse(text, out var operands))
        {
            FuzzAssert.Equal(default, operands, "The operands of an invalid number are not the default ones");
            return;
        }

        FuzzAssert.Equal(operands, PluralOperands.Parse(text), "Parse and TryParse differ");

        var digits = text is ['-', .. var unsigned] ? unsigned : text;
        FuzzAssert.Equal(operands, PluralOperands.Parse("-" + digits), "The sign changes the operands");
        FuzzAssert.Equal(operands, PluralOperands.Parse("0" + digits), "A leading zero changes the operands");
        FuzzAssert.Equal(operands, PluralOperands.Parse(digits.Replace('e', 'c')), "The letter of the exponent changes the operands");
        if (!digits.AsSpan().ContainsAny('c', 'e'))
        {
            FuzzAssert.Equal(operands, PluralOperands.Parse(digits + "c0"), "A null exponent changes the operands");

            if (long.TryParse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var integer))
                FuzzAssert.Equal(operands, PluralOperands.Create(integer), "The operands of the integer differ");

            // A decimal rounds the digits it cannot hold
            if (decimal.TryParse(text, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var number) &&
                number.ToString(CultureInfo.InvariantCulture).TrimStart('-').TrimStart('0') == digits.TrimStart('0'))
            {
                FuzzAssert.Equal(operands, PluralOperands.Create(number), "The operands of the decimal number differ");
            }
        }

        var type = (rulesIndex & 0x80) == 0 ? PluralRuleType.Cardinal : PluralRuleType.Ordinal;
        var rules = PluralRules.Get(FuzzReader.Pick(Locales, (byte)(rulesIndex & 0x7F)), type);
        var category = rules.Select(operands);
        FuzzAssert.True(rules.Categories.Contains(category), $"{rules.Locale} has no category {category}");
        FuzzAssert.True(rules.Categories.Contains(rules.SelectRange(category, category)), $"The category of a range is not one of {rules.Locale}");
    }

    /// <summary>
    /// The rules of a locale are the ones of its longest prefix that has rules, whatever the case and the separators. The rules of another
    /// name are the ones of an alias ("iw" is "he"), or of the locale without its script: the first subtags are enough to find them.
    /// </summary>
    [FuzzTarget("plural-locale", MaxLength = 1024)]
    [FuzzSeedSource(nameof(GetLocaleSeeds))]
    [FuzzDictionary(nameof(LocaleTokens))]
    internal static void Locale(byte type, string locale)
    {
        var ruleType = (type & 1) == 0 ? PluralRuleType.Cardinal : PluralRuleType.Ordinal;
        var rules = PluralRules.Get(locale, ruleType);
        FuzzAssert.Equal(ruleType, rules.Type, "The type of the rules differs");
        FuzzAssert.True(ReferenceEquals(rules, PluralRules.Get(rules.Locale, ruleType)), $"{rules.Locale} does not give its own rules");
        FuzzAssert.True(ReferenceEquals(rules, PluralRules.Get(locale.Replace('-', '_'), ruleType)), $"The separator changes the rules of '{locale}'");
        FuzzAssert.True(ReferenceEquals(rules, PluralRules.Get(locale + "-x-private", ruleType)), $"A suffix changes the rules of '{locale}'");
        FuzzAssert.Equal(PluralCategory.Other, rules.Categories[^1], "The last category is not 'other'");

        var name = locale.Replace('_', '-') + "-";
        if (rules.Locale is not "und" && !name.StartsWith(rules.Locale + "-", StringComparison.OrdinalIgnoreCase))
        {
            var firstSubtags = string.Join('-', name.Split('-').Take(3));
            FuzzAssert.True(ReferenceEquals(rules, PluralRules.Get(firstSubtags, ruleType)), $"'{locale}' has the rules of {rules.Locale}");
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetNumberSeeds()
    {
        for (var i = 0; i < Numbers.Length; i++)
        {
            yield return FuzzSeed.FromText($"number-{i}", [(byte)(i % Locales.Length)], Numbers[i]);
            yield return FuzzSeed.FromText($"ordinal-{i}", [(byte)(0x80 | (i % Locales.Length))], Numbers[i]);
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetLocaleSeeds()
    {
        for (var i = 0; i < LocaleNames.Length; i++)
        {
            yield return FuzzSeed.FromText($"locale-{i}", [(byte)(i % 2)], LocaleNames[i]);
        }
    }
}
