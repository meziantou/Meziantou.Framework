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
        var field = relativeTimeFormat.Style is "long" ? singular : singular + "-" + relativeTimeFormat.Style;
        if (relativeTimeFormat.Numeric is "auto" && GetIntegerKey(value) is { } valueString)
        {
            // The CLDR has the words of some integers only ("yesterday", "tomorrow"): the keys of the other numbers do not exist
            if (locale.GetString(CldrCategory.Fields, field + "/relative-type-" + valueString) is { } relative)
                return [new RelativeTimePart("literal", relative, Unit: null)];
        }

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
        var prefix = field + "/relativeTime-type-" + tense + "/relativeTimePattern-count-";
        var pattern = locale.GetString(CldrCategory.Fields, prefix + category) ?? locale.GetString(CldrCategory.Fields, prefix + "other") ?? "{0}";
        return MakePartsList(pattern, singular, formatted);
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
