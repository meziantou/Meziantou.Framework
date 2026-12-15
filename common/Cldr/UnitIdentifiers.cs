namespace Meziantou.Framework.Globalization.Cldr;

/// <summary>The unit identifiers of ECMA-402 (https://tc39.es/ecma402/#table-sanctioned-single-unit-identifiers).</summary>
internal static class UnitIdentifiers
{
    /// <summary>The sanctioned single unit identifiers, sorted by ordinal.</summary>
    public static readonly string[] SanctionedUnits =
    [
        "acre", "bit", "byte", "celsius", "centimeter", "day", "degree", "fahrenheit", "fluid-ounce", "foot", "gallon",
        "gigabit", "gigabyte", "gram", "hectare", "hour", "inch", "kilobit", "kilobyte", "kilogram", "kilometer", "liter",
        "megabit", "megabyte", "meter", "microsecond", "mile", "mile-scandinavian", "milliliter", "millimeter",
        "millisecond", "minute", "month", "nanosecond", "ounce", "percent", "petabyte", "pound", "second", "stone",
        "terabit", "terabyte", "week", "yard", "year",
    ];

    /// <summary>IsWellFormedUnitIdentifier(unitIdentifier): a sanctioned unit, or two of them joined by "-per-".</summary>
    public static bool IsWellFormedUnitIdentifier(string unit)
    {
        if (IsSanctionedSingleUnitIdentifier(unit))
            return true;

        var per = unit.IndexOf("-per-", StringComparison.Ordinal);
        if (per < 0 || unit.IndexOf("-per-", per + 1, StringComparison.Ordinal) >= 0)
            return false;

        return IsSanctionedSingleUnitIdentifier(unit[..per]) && IsSanctionedSingleUnitIdentifier(unit[(per + 5)..]);
    }

    private static bool IsSanctionedSingleUnitIdentifier(string unit) => Array.BinarySearch(SanctionedUnits, unit, StringComparer.Ordinal) >= 0;
}
