using System.Globalization;

namespace Meziantou.Framework.Globalization.Cldr;

/// <summary>The plural categories of the formatted numbers, by their names in ECMA-402 and in the keys of the CLDR ("one", "few", "other").</summary>
internal static class PluralSelection
{
    /// <summary>PluralRuleSelectRange: the category of a range from the pluralRanges data of CLDR, else "other" (as ICU).</summary>
    public static string SelectRange(PluralRules rules, string start, string end)
    {
        _ = rules.TrySelectRange(ParseName(start), ParseName(end), out var result);
        return GetName(result);
    }

    /// <summary>
    /// PluralRuleSelect: the category of a formatted number (digits and '.', without the sign) with the exponent of its
    /// notation as the c operand (the other operands are the ones of the number: 1200 with c = 3 is "1.200c3").
    /// </summary>
    public static string SelectCategory(PluralRules rules, string formatted, int exponent)
    {
        var text = formatted;
        if (exponent > 0)
        {
            var dot = formatted.IndexOf('.', StringComparison.Ordinal);
            var integer = dot < 0 ? formatted : formatted[..dot];
            var fraction = dot < 0 ? "" : formatted[(dot + 1)..];
            if (integer.Length <= exponent)
            {
                integer = new string('0', exponent - integer.Length + 1) + integer;
            }

            text = integer[..^exponent] + "." + integer[^exponent..] + fraction + "c" + exponent.ToString(CultureInfo.InvariantCulture);
        }

        if (!PluralOperands.TryParse(text, out var operands))
            return "other";

        return GetName(rules.Select(operands));
    }

    /// <summary>Gets the name of a category in ECMA-402 and in the keys of CLDR.</summary>
    public static string GetName(PluralCategory category) => category switch
    {
        PluralCategory.Zero => "zero",
        PluralCategory.One => "one",
        PluralCategory.Two => "two",
        PluralCategory.Few => "few",
        PluralCategory.Many => "many",
        _ => "other",
    };

    public static PluralCategory ParseName(string name) => name switch
    {
        "zero" => PluralCategory.Zero,
        "one" => PluralCategory.One,
        "two" => PluralCategory.Two,
        "few" => PluralCategory.Few,
        "many" => PluralCategory.Many,
        _ => PluralCategory.Other,
    };
}
