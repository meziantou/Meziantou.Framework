using System.Globalization;

namespace Meziantou.Framework.Globalization.Cldr;

/// <summary>A part of a formatted relative time: the parts of the number have the unit.</summary>
internal readonly record struct RelativeTimePart(string Type, string Value, string? Unit);

/// <summary>The internal slots of an Intl.RelativeTimeFormat object that the formatting reads (ECMA-402).</summary>
internal sealed class RelativeTimeFormatRecord
{
    public required CldrLocale DataLocale { get; init; }

    /// <summary>[[Style]]: "long", "short" or "narrow".</summary>
    public required string Style { get; init; }

    /// <summary>[[Numeric]]: "always" or "auto".</summary>
    public required string Numeric { get; init; }

    /// <summary>[[NumberFormat]]</summary>
    public required NumberFormatRecord NumberFormat { get; init; }
}

/// <summary>The formatting of the relative times (ECMA-402 PartitionRelativeTimePattern).</summary>
internal static class RelativeTimeFormatting
{
    /// <summary>SingularRelativeTimeUnit(unit): the singular unit, or null when the unit is not valid.</summary>
    public static string? SingularRelativeTimeUnit(string unit)
    {
        return unit switch
        {
            "second" or "seconds" => "second",
            "minute" or "minutes" => "minute",
            "hour" or "hours" => "hour",
            "day" or "days" => "day",
            "week" or "weeks" => "week",
            "month" or "months" => "month",
            "quarter" or "quarters" => "quarter",
            "year" or "years" => "year",
            _ => null,
        };
    }

    /// <summary>PartitionRelativeTimePattern(relativeTimeFormat, value, unit) for a finite value and a singular unit.</summary>
    public static List<RelativeTimePart> PartitionRelativeTimePattern(RelativeTimeFormatRecord relativeTimeFormat, double value, string singular)
    {
        var locale = relativeTimeFormat.DataLocale;
        var field = GetField(singular, relativeTimeFormat.Style);
        if (relativeTimeFormat.Numeric is "auto" && GetWords(locale, field, value) is { } words)
            return [new RelativeTimePart("literal", words, Unit: null)];

        string tense;
        if (value < 0 || (value == 0 && double.IsNegative(value)))
        {
            tense = "past";
            value = -value;
        }
        else
        {
            tense = "future";
        }

        var numberFormat = relativeTimeFormat.NumberFormat;
        var x = IntlDecimal.FromDouble(value);
        var formatted = NumberFormatter.PartitionNumberPattern(numberFormat, x).ToList();
        var category = PluralSelection.SelectCategory(numberFormat.PluralRules, numberFormat.Digits.FormatNumericToString(x).FormattedString, 0);
        return MakePartsList(GetPattern(locale, field, tense, category), singular, formatted);
    }

    /// <summary>Gets the field of the CLDR of a singular unit and a style ("long", "short" or "narrow").</summary>
    public static string GetField(string singular, string style) => style is "long" ? singular : singular + "-" + style;

    /// <summary>Gets the words of a number of units ("yesterday", "tomorrow"), or null when the locale has none.</summary>
    public static string? GetWords(CldrLocale locale, string field, double value)
    {
        // The CLDR has the words of some integers only: the keys of the other numbers do not exist
        return GetIntegerKey(value) is { } key ? locale.GetString(CldrCategory.Fields, field + "/relative-type-" + key) : null;
    }

    /// <summary>Gets the pattern of a tense ("past" or "future") and a plural category, or the one of "other" when the locale has none for the category.</summary>
    public static string GetPattern(CldrLocale locale, string field, string tense, string category)
    {
        var prefix = field + "/relativeTime-type-" + tense + "/relativeTimePattern-count-";
        return locale.GetString(CldrCategory.Fields, prefix + category) ?? locale.GetString(CldrCategory.Fields, prefix + "other") ?? "{0}";
    }

    // Number::toString of the integers, which are the only keys of the relative words (-0 is "0")
    private static string? GetIntegerKey(double value)
    {
        if (value != Math.Truncate(value) || Math.Abs(value) > 1000)
            return null;

        return ((int)value).ToString(CultureInfo.InvariantCulture);
    }

    /// <summary>MakePartsList(pattern, unit, parts)</summary>
    private static List<RelativeTimePart> MakePartsList(string pattern, string unit, List<NumberPart> parts)
    {
        var result = new List<RelativeTimePart>();
        var index = pattern.IndexOf("{0}", StringComparison.Ordinal);
        if (index < 0)
        {
            result.Add(new RelativeTimePart("literal", pattern, Unit: null));
            return result;
        }

        if (index > 0)
        {
            result.Add(new RelativeTimePart("literal", pattern[..index], Unit: null));
        }

        foreach (var part in parts)
        {
            result.Add(new RelativeTimePart(part.Type, part.Value, unit));
        }

        if (index + 3 < pattern.Length)
        {
            result.Add(new RelativeTimePart("literal", pattern[(index + 3)..], Unit: null));
        }

        return result;
    }
}
