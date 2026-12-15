using Meziantou.Framework.JavaScriptEngine;
using Meziantou.Framework.JavaScriptEngine.Intl;

namespace Meziantou.Framework.Globalization.Cldr;

// The reading of the options of ECMAScript, which only the engine needs (DigitOptions is shared with the
// Meziantou.Framework.Globalization.* packages)
internal sealed partial class DigitOptions
{
    private static readonly int[] RoundingIncrements = [1, 2, 5, 10, 20, 25, 50, 100, 200, 250, 500, 1000, 2000, 2500, 5000];

    /// <summary>SetNumberFormatDigitOptions(intlObj, options, mnfdDefault, mxfdDefault, notation)</summary>
    public void Set(JsObject options, int mnfdDefault, int mxfdDefault, string notation)
    {
        var mnid = IntlOperations.GetNumberOption(options, "minimumIntegerDigits", 1, 21, 1)!.Value;
        var mnfd = options.Get("minimumFractionDigits");
        var mxfd = options.Get("maximumFractionDigits");
        var mnsd = options.Get("minimumSignificantDigits");
        var mxsd = options.Get("maximumSignificantDigits");
        MinimumIntegerDigits = mnid;
        var roundingIncrement = IntlOperations.GetNumberOption(options, "roundingIncrement", 1, 5000, 1)!.Value;
        if (Array.IndexOf(RoundingIncrements, roundingIncrement) < 0)
            ThrowHelper.ThrowRangeError("roundingIncrement value is out of range.");

        var roundingMode = IntlOperations.GetStringOption(options, "roundingMode", ["ceil", "floor", "expand", "trunc", "halfCeil", "halfFloor", "halfExpand", "halfTrunc", "halfEven"], "halfExpand")!;
        var roundingPriority = IntlOperations.GetStringOption(options, "roundingPriority", ["auto", "morePrecision", "lessPrecision"], "auto")!;
        var trailingZeroDisplay = IntlOperations.GetStringOption(options, "trailingZeroDisplay", ["auto", "stripIfInteger"], "auto")!;
        if (roundingIncrement != 1)
        {
            mxfdDefault = mnfdDefault;
        }

        RoundingIncrement = roundingIncrement;
        RoundingMode = roundingMode;
        TrailingZeroDisplay = trailingZeroDisplay;
        var hasSd = !mnsd.IsUndefined || !mxsd.IsUndefined;
        var hasFd = !mnfd.IsUndefined || !mxfd.IsUndefined;
        var needSd = true;
        var needFd = true;
        if (roundingPriority is "auto")
        {
            needSd = hasSd;
            if (needSd || (!hasFd && notation is "compact"))
            {
                needFd = false;
            }
        }

        if (needSd)
        {
            if (hasSd)
            {
                MinimumSignificantDigits = IntlOperations.DefaultNumberOption(mnsd, 1, 21, 1, "minimumSignificantDigits")!.Value;
                MaximumSignificantDigits = IntlOperations.DefaultNumberOption(mxsd, MinimumSignificantDigits, 21, 21, "maximumSignificantDigits")!.Value;
            }
            else
            {
                MinimumSignificantDigits = 1;
                MaximumSignificantDigits = 21;
            }
        }

        if (needFd)
        {
            if (hasFd)
            {
                var minimum = IntlOperations.DefaultNumberOption(mnfd, 0, 100, null, "minimumFractionDigits");
                var maximum = IntlOperations.DefaultNumberOption(mxfd, 0, 100, null, "maximumFractionDigits");
                if (minimum is null)
                {
                    minimum = Math.Min(mnfdDefault, maximum!.Value);
                }
                else if (maximum is null)
                {
                    maximum = Math.Max(mxfdDefault, minimum.Value);
                }
                else if (minimum > maximum)
                {
                    ThrowHelper.ThrowRangeError("maximumFractionDigits value is out of range.");
                }

                MinimumFractionDigits = minimum.Value;
                MaximumFractionDigits = maximum!.Value;
            }
            else
            {
                MinimumFractionDigits = mnfdDefault;
                MaximumFractionDigits = mxfdDefault;
            }
        }

        if (!needSd && !needFd)
        {
            MinimumFractionDigits = 0;
            MaximumFractionDigits = 0;
            MinimumSignificantDigits = 1;
            MaximumSignificantDigits = 2;
            RoundingType = RoundingType.MorePrecision;
            ComputedRoundingPriority = "morePrecision";
        }
        else if (roundingPriority is "morePrecision")
        {
            RoundingType = RoundingType.MorePrecision;
            ComputedRoundingPriority = "morePrecision";
        }
        else if (roundingPriority is "lessPrecision")
        {
            RoundingType = RoundingType.LessPrecision;
            ComputedRoundingPriority = "lessPrecision";
        }
        else if (hasSd)
        {
            RoundingType = RoundingType.SignificantDigits;
            ComputedRoundingPriority = "auto";
        }
        else
        {
            RoundingType = RoundingType.FractionDigits;
            ComputedRoundingPriority = "auto";
        }

        if (roundingIncrement != 1)
        {
            if (RoundingType is not RoundingType.FractionDigits)
                ThrowHelper.ThrowTypeError("roundingIncrement is only supported with fraction digits rounding");

            if (MaximumFractionDigits != MinimumFractionDigits)
                ThrowHelper.ThrowRangeError("maximumFractionDigits must be equal to minimumFractionDigits with a roundingIncrement");
        }
    }
}
