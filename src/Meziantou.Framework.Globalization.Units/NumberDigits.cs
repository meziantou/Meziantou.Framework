namespace Meziantou.Framework.Globalization;

/// <summary>
/// The digits of the formatted numbers, as the digit options of <c>Intl.NumberFormat</c>. The numbers are rounded half away from zero.
/// When the significant digits are set, they take precedence over the fraction digits.
/// </summary>
public sealed record NumberDigits
{
    /// <summary>Gets the minimum number of integer digits, from 1 to 21: the number is padded with zeros. The default is 1.</summary>
    public int MinimumIntegerDigits { get; init; } = 1;

    /// <summary>Gets the minimum number of fraction digits, from 0 to 100: the number is padded with zeros. The default depends on the formatter.</summary>
    public int? MinimumFractionDigits { get; init; }

    /// <summary>Gets the maximum number of fraction digits, from 0 to 100: the number is rounded. The default depends on the formatter.</summary>
    public int? MaximumFractionDigits { get; init; }

    /// <summary>Gets the minimum number of significant digits, from 1 to 21.</summary>
    public int? MinimumSignificantDigits { get; init; }

    /// <summary>Gets the maximum number of significant digits, from 1 to 21: the number is rounded.</summary>
    public int? MaximumSignificantDigits { get; init; }

    internal Cldr.DigitOptions ToDigitOptions(int mnfdDefault, int mxfdDefault, bool compact)
    {
        return Cldr.DigitOptions.Create(MinimumIntegerDigits, MinimumFractionDigits, MaximumFractionDigits, MinimumSignificantDigits, MaximumSignificantDigits, mnfdDefault, mxfdDefault, compact);
    }
}
