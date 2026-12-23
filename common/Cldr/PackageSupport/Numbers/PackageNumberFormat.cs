using System.Numerics;

namespace Meziantou.Framework.Globalization.Cldr;

/// <summary>The number formatting of the Meziantou.Framework.Globalization.* packages, over the formatting of ECMA-402.</summary>
internal static class PackageNumberFormat
{
    private static readonly BoundedCache<string, NumberLocale> LocaleCache = new(CldrPackageData.CacheCapacity);

    /// <summary>
    /// Gets the locale of the data of a language tag, with fallback, and its numbering system (the "nu" keyword of the Unicode
    /// extension when the data has its digits, else the default system of the locale). Nothing is allocated for a tag already used.
    /// </summary>
    public static NumberLocale GetLocale(string languageTag)
    {
        if (languageTag.Length > CldrPackageData.MaximumCachedTagLength)
            return GetLocaleCore(languageTag);

        return LocaleCache.TryGetValue(languageTag, out var locale) ? locale : LocaleCache.GetOrAdd(languageTag, GetLocaleCore(languageTag));
    }

    /// <summary>Creates the record of a locale.</summary>
    public static NumberFormatRecord CreateRecord(NumberLocale locale) => new(static () => CldrPackageData.Supplemental)
    {
        Locale = locale.Name,
        DataLocale = locale.DataLocale,
        NumberingSystem = locale.NumberingSystem,
    };

    private static NumberLocale GetLocaleCore(string languageTag)
    {
        var locale = CldrPackageData.FindLocale(languageTag);
        var supplemental = CldrPackageData.Supplemental;
        var numberingSystem = CldrPackageData.GetUnicodeKeyword(languageTag, "nu");
        if (numberingSystem is null || (numberingSystem is not "latn" && supplemental.GetNumberingSystemDigits(numberingSystem) is null))
        {
            numberingSystem = locale.GetDefaultNumberingSystem();
            if (numberingSystem is not "latn" && supplemental.GetNumberingSystemDigits(numberingSystem) is null)
            {
                numberingSystem = "latn";
            }
        }

        return new NumberLocale(locale, numberingSystem);
    }

    /// <summary>Gets the exact value of a decimal.</summary>
    public static IntlDecimal ToIntlDecimal(decimal value)
    {
        Span<int> bits = stackalloc int[4];
        decimal.GetBits(value, bits);
        var coefficient = ((BigInteger)(uint)bits[2] << 64) | ((BigInteger)(uint)bits[1] << 32) | (uint)bits[0];
        var scale = (bits[3] >> 16) & 0xFF;
        return new IntlDecimal(isNegative: bits[3] < 0, coefficient, -scale);
    }

    /// <summary>Formats a number with a record.</summary>
    public static string Format(NumberFormatRecord record, IntlDecimal value) => NumberFormatter.Format(record, value);

    /// <summary>Formats a range of numbers with a record (PartitionNumberRangePattern).</summary>
    public static string FormatRange(NumberFormatRecord record, IntlDecimal start, IntlDecimal end)
    {
        var builder = new StringBuilder();
        foreach (var (part, _) in NumberFormatter.PartitionNumberRangePattern(record, start, end))
        {
            builder.Append(part.Value);
        }

        return builder.ToString();
    }
}
