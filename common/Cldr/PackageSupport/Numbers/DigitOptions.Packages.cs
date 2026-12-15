namespace Meziantou.Framework.Globalization.Cldr;

// The digit options of the Meziantou.Framework.Globalization.* packages, which take them from .NET values instead of the
// options object of ECMAScript
internal sealed partial class DigitOptions
{
    /// <summary>
    /// SetNumberFormatDigitOptions with the rounding priority "auto", the rounding increment 1, the rounding mode
    /// "halfExpand" and the trailing zero display "auto". A null value is an absent option.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">A value is out of its range, or a minimum is greater than its maximum.</exception>
    public static DigitOptions Create(int minimumIntegerDigits, int? minimumFractionDigits, int? maximumFractionDigits, int? minimumSignificantDigits, int? maximumSignificantDigits, int mnfdDefault, int mxfdDefault, bool compact)
    {
        Check(minimumIntegerDigits, 1, 21, "MinimumIntegerDigits");
        var result = new DigitOptions { MinimumIntegerDigits = minimumIntegerDigits };
        var hasSd = minimumSignificantDigits is not null || maximumSignificantDigits is not null;
        var hasFd = minimumFractionDigits is not null || maximumFractionDigits is not null;
        var needSd = hasSd;
        var needFd = !hasSd && (hasFd || !compact);
        if (needSd)
        {
            var minimum = minimumSignificantDigits ?? 1;
            Check(minimum, 1, 21, "MinimumSignificantDigits");
            var maximum = maximumSignificantDigits ?? 21;
            Check(maximum, minimum, 21, "MaximumSignificantDigits");
            result.MinimumSignificantDigits = minimum;
            result.MaximumSignificantDigits = maximum;
        }

        if (needFd)
        {
            if (hasFd)
            {
                if (minimumFractionDigits is { } mnfd)
                {
                    Check(mnfd, 0, 100, "MinimumFractionDigits");
                }

                if (maximumFractionDigits is { } mxfd)
                {
                    Check(mxfd, 0, 100, "MaximumFractionDigits");
                }

                var minimum = minimumFractionDigits ?? Math.Min(mnfdDefault, maximumFractionDigits!.Value);
                var maximum = maximumFractionDigits ?? Math.Max(mxfdDefault, minimum);
                Check(maximum, minimum, 100, "MaximumFractionDigits");
                result.MinimumFractionDigits = minimum;
                result.MaximumFractionDigits = maximum;
            }
            else
            {
                result.MinimumFractionDigits = mnfdDefault;
                result.MaximumFractionDigits = mxfdDefault;
            }
        }

        if (!needSd && !needFd)
        {
            result.MinimumFractionDigits = 0;
            result.MaximumFractionDigits = 0;
            result.MinimumSignificantDigits = 1;
            result.MaximumSignificantDigits = 2;
            result.RoundingType = RoundingType.MorePrecision;
            result.ComputedRoundingPriority = "morePrecision";
        }
        else
        {
            result.RoundingType = hasSd ? RoundingType.SignificantDigits : RoundingType.FractionDigits;
        }

        return result;

        static void Check(int value, int minimum, int maximum, string name)
        {
            if (value < minimum || value > maximum)
                throw new ArgumentOutOfRangeException(name, value, $"The value must be between {minimum} and {maximum}.");
        }
    }
}
