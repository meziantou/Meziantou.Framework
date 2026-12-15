using Meziantou.Framework.JavaScriptEngine.Intl.Data;

namespace Meziantou.Framework.Globalization.Cldr;

// The data of Intl.supportedValuesOf and Intl.Locale that only the engine has (the collation data, the units of ECMA-402)
internal static partial class LocaleInfo
{
    private static string[]? s_collations;
    private static string[]? s_currencies;

    /// <summary>The simple units sanctioned by ECMA-402 (IsSanctionedSingleUnitIdentifier), sorted.</summary>
    public static string[] SanctionedUnits => UnitIdentifiers.SanctionedUnits;

    /// <summary>Gets the collation types of all the locales, without "standard" and "search", sorted.</summary>
    public static string[] Collations => Volatile.Read(ref s_collations) ?? CldrData.InitializeOnce(ref s_collations, ComputeCollations());

    /// <summary>Gets the ISO 4217 currency codes that have a display name (in English, the most complete locale), sorted: the ones Intl.DisplayNames supports.</summary>
    public static string[] Currencies => Volatile.Read(ref s_currencies) ?? CldrData.InitializeOnce(ref s_currencies, ComputeCurrencies());

    /// <summary>Gets the BCP 47 identifier of a CLDR collation type ("phonebook" -> "phonebk", "traditional" -> "trad").</summary>
    public static string ToBcp47Collation(string type) => LocaleCanonicalizer.GetBcp47Type("co", type);

    // A type of the BCP 47 data of collation, not deprecated (the private types of CLDR such as "digits-after" are not)
    private static bool IsBcp47Collation(string type)
    {
        return CldrData.Default.Supplemental.GetSection("bcp47") is { } bcp47
            && bcp47.TryGetNode("u/co/" + type, out var node)
            && node.IsTable
            && !(node.GetTable().TryGetString("_deprecated", out var deprecated) && deprecated is "true");
    }

    private static string[] ComputeCollations()
    {
        var collation = CldrData.Default.Collation;
        var result = new SortedSet<string>(StringComparer.Ordinal) { "emoji", "eor" };
        foreach (var locale in collation.TailoredLocales)
        {
            if (collation.GetOwnTailorings(locale) is not { } table)
                continue;

            for (var i = 0; i < table.Count; i++)
            {
                var key = ToBcp47Collation(table.GetKey(i));
                if (key is not ("_default" or "standard" or "search") && IsBcp47Collation(key))
                {
                    result.Add(key);
                }
            }
        }

        return [.. result];
    }

    private static string[] ComputeCurrencies()
    {
        var result = new SortedSet<string>(StringComparer.Ordinal);
        var locale = CldrData.Default.GetLocale("en");
        if (locale?.GetOwnTable(CldrCategory.Currencies) is { } table)
        {
            for (var i = 0; i < table.Count; i++)
            {
                var key = table.GetKey(i);
                if (key.Length == 3 && char.IsAsciiLetterUpper(key[0]) && char.IsAsciiLetterUpper(key[1]) && char.IsAsciiLetterUpper(key[2]))
                {
                    result.Add(key);
                }
            }
        }

        return [.. result];
    }

    /// <summary>CollationsOfLocale: the collation types of the locale, without "standard" and "search", sorted.</summary>
    public static List<string> GetCollations(LanguageTag tag)
    {
        var result = new SortedSet<string>(StringComparer.Ordinal) { "emoji", "eor" };
        var id = GetLanguageId(tag);
        if (!id.IsUnknownLanguage && CldrData.Default.Locales.FindLocale(id) is { IsRoot: false })
        {
            foreach (var cldrType in CldrData.Default.Collation.GetCollationTypes(id))
            {
                var type = ToBcp47Collation(cldrType);
                if (type is not ("standard" or "search") && IsBcp47Collation(type))
                {
                    result.Add(type);
                }
            }
        }

        return [.. result];
    }
}
