using Meziantou.Framework.Imaging.Internals;

namespace Meziantou.Framework.Imaging;

/// <summary>
/// Color difference metrics (ΔE): how different two colors look, as a distance in CIELAB or Oklab. A difference of
/// about 1 in CIELAB (about 0.02 in Oklab) is just noticeable.
/// </summary>
/// <remarks>
/// The metrics take the colors as they are: give them relative to the same white (<see cref="CieLab.FromRgb(Rgba32, RgbColorSpace?)"/>
/// gives D50). <see cref="DeltaE94"/> is not symmetric: its weights come from the reference color.
/// </remarks>
public static class ColorDifference
{
    /// <summary>Computes the CIE 1976 color difference (ΔE*ab, ΔE76): the Euclidean distance in CIELAB.</summary>
    /// <param name="reference">The first color.</param>
    /// <param name="sample">The second color.</param>
    /// <returns>The difference.</returns>
    public static double DeltaE76(CieLab reference, CieLab sample)
    {
        var deltaL = reference.L - sample.L;
        var deltaA = reference.A - sample.A;
        var deltaB = reference.B - sample.B;
        return StableMath.Length(deltaL, deltaA, deltaB);
    }

    /// <summary>
    /// Computes the CIE 1994 color difference (ΔE*94, CIE 116-1995): the differences of lightness, chroma and hue,
    /// weighted by the chroma of the reference color.
    /// </summary>
    /// <param name="reference">The reference color, whose chroma weights the differences.</param>
    /// <param name="sample">The color compared with the reference.</param>
    /// <param name="application">The weights of the kind of samples compared.</param>
    /// <returns>The difference.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="application"/> is not a defined value.</exception>
    public static double DeltaE94(CieLab reference, CieLab sample, Cie94Application application = Cie94Application.GraphicArts)
    {
        var (lightnessWeight, k1, k2) = application switch
        {
            Cie94Application.GraphicArts => (1.0, 0.045, 0.015),
            Cie94Application.Textiles => (2.0, 0.048, 0.014),
            _ => throw new ArgumentOutOfRangeException(nameof(application), application, "The application is not valid."),
        };

        var referenceChroma = Math.Sqrt((reference.A * reference.A) + (reference.B * reference.B));
        var sampleChroma = Math.Sqrt((sample.A * sample.A) + (sample.B * sample.B));
        var deltaL = reference.L - sample.L;
        var deltaA = reference.A - sample.A;
        var deltaB = reference.B - sample.B;
        var deltaC = referenceChroma - sampleChroma;

        // The square of the hue difference is what remains of the distance in the a-b plane once the chroma difference
        // is removed; rounding can make it slightly negative
        var deltaHSquared = Math.Max(0, (deltaA * deltaA) + (deltaB * deltaB) - (deltaC * deltaC));
        var chromaScale = 1 + (k1 * referenceChroma);
        var hueScale = 1 + (k2 * referenceChroma);
        var lightnessTerm = deltaL / lightnessWeight;
        var chromaTerm = deltaC / chromaScale;
        var result = Math.Sqrt((lightnessTerm * lightnessTerm) + (chromaTerm * chromaTerm) + (deltaHSquared / (hueScale * hueScale)));
        return result is > 1e-140 and <= double.MaxValue ? result : ScaledDeltaE94(reference, sample, lightnessTerm, k1, k2);
    }

    /// <summary>
    /// The equations of <see cref="DeltaE94"/> for colors whose squares overflow or underflow: the coordinates of the a-b
    /// plane are brought near 1 by a power of two, and only the terms, which the weights divide, are brought back.
    /// </summary>
    private static double ScaledDeltaE94(CieLab reference, CieLab sample, double lightnessTerm, double k1, double k2)
    {
        var largest = Math.Max(Math.Max(Math.Abs(reference.A), Math.Abs(reference.B)), Math.Max(Math.Abs(sample.A), Math.Abs(sample.B)));
        if (!double.IsFinite(largest))
            return double.NaN;

        // The coordinates are halved once more, so that the differences of the largest ones stay in range
        var exponent = largest == 0 ? 0 : Math.ILogB(largest) + 1;
        var referenceA = Math.ScaleB(reference.A, -exponent);
        var referenceB = Math.ScaleB(reference.B, -exponent);
        var sampleA = Math.ScaleB(sample.A, -exponent);
        var sampleB = Math.ScaleB(sample.B, -exponent);
        var referenceChroma = StableMath.Length(referenceA, referenceB);
        var deltaA = referenceA - sampleA;
        var deltaB = referenceB - sampleB;
        var deltaC = referenceChroma - StableMath.Length(sampleA, sampleB);
        var deltaH = Math.Sqrt(Math.Max(0, (deltaA * deltaA) + (deltaB * deltaB) - (deltaC * deltaC)));
        var chromaTerm = Math.ScaleB(deltaC / (1 + Math.ScaleB(k1 * referenceChroma, exponent)), exponent);
        var hueTerm = Math.ScaleB(deltaH / (1 + Math.ScaleB(k2 * referenceChroma, exponent)), exponent);
        return StableMath.Length(lightnessTerm, chromaTerm, hueTerm);
    }

    /// <summary>
    /// Computes the CIEDE2000 color difference (ΔE00, CIE 142-2001), as Sharma, Wu and Dalal state its equations ("The
    /// CIEDE2000 color-difference formula: implementation notes, supplementary test data, and mathematical observations",
    /// 2005).
    /// </summary>
    /// <param name="reference">The first color.</param>
    /// <param name="sample">The second color.</param>
    /// <param name="lightnessWeight">The parametric factor kL of the viewing conditions, positive and finite. Defaults to 1.</param>
    /// <param name="chromaWeight">The parametric factor kC of the viewing conditions, positive and finite. Defaults to 1.</param>
    /// <param name="hueWeight">The parametric factor kH of the viewing conditions, positive and finite. Defaults to 1.</param>
    /// <returns>The difference. It is symmetric.</returns>
    /// <exception cref="ArgumentOutOfRangeException">A parametric factor is not positive and finite: the factors are divisors.</exception>
    public static double DeltaE2000(CieLab reference, CieLab sample, double lightnessWeight = 1, double chromaWeight = 1, double hueWeight = 1)
    {
        const double Pow25To7 = 6103515625; // 25^7
        const double DegreesToRadians = Math.PI / 180;
        ValidateWeight(lightnessWeight, nameof(lightnessWeight));
        ValidateWeight(chromaWeight, nameof(chromaWeight));
        ValidateWeight(hueWeight, nameof(hueWeight));

        // Equations 2 to 7: the a axis is stretched near the neutral axis, which gives new chromas and hues
        var (referenceA, referenceB, sampleA, sampleB) = (reference.A, reference.B, sample.A, sample.B);
        if (Math.Max(Math.Max(Math.Abs(referenceA), Math.Abs(referenceB)), Math.Max(Math.Abs(sampleA), Math.Abs(sampleB))) is > 1e300 and <= double.MaxValue)
        {
            // The chroma and hue terms are ratios that no longer change with the scale of the a-b plane: a smaller one
            // keeps the sums in range
            const double Scale = 1.0 / (1L << 32);
            (referenceA, referenceB, sampleA, sampleB) = (referenceA * Scale, referenceB * Scale, sampleA * Scale, sampleB * Scale);
        }

        var chroma1 = StableMath.Length(referenceA, referenceB);
        var chroma2 = StableMath.Length(sampleA, sampleB);
        var g = 0.5 * (1 - Math.Sqrt(ChromaRatio((chroma1 + chroma2) / 2)));
        var a1 = (1 + g) * referenceA;
        var a2 = (1 + g) * sampleA;
        var c1 = StableMath.Length(a1, referenceB);
        var c2 = StableMath.Length(a2, sampleB);
        var h1 = Hue(referenceB, a1);
        var h2 = Hue(sampleB, a2);

        // Equations 8 to 11: the differences of lightness, chroma and hue
        var deltaL = sample.L - reference.L;
        var deltaC = c2 - c1;
        var chromaProduct = c1 * c2;
        var isNeutral = c1 == 0 || c2 == 0;
        double deltaHueAngle;
        if (isNeutral)
        {
            deltaHueAngle = 0;
        }
        else
        {
            deltaHueAngle = h2 - h1;
            if (deltaHueAngle > 180)
            {
                deltaHueAngle -= 360;
            }
            else if (deltaHueAngle < -180)
            {
                deltaHueAngle += 360;
            }
        }

        var chromaRoot = double.IsNormal(chromaProduct) ? Math.Sqrt(chromaProduct) : Math.Sqrt(c1) * Math.Sqrt(c2);
        var deltaH = 2 * chromaRoot * Math.Sin(deltaHueAngle * DegreesToRadians / 2);

        // Equations 12 to 22: the weighting functions, from the means
        var meanL = double.IsFinite(reference.L + sample.L) ? (reference.L + sample.L) / 2 : (reference.L / 2) + (sample.L / 2);
        var meanC = (c1 + c2) / 2;
        double meanH;
        if (isNeutral)
        {
            meanH = h1 + h2;
        }
        else if (Math.Abs(h1 - h2) <= 180)
        {
            meanH = (h1 + h2) / 2;
        }
        else if (h1 + h2 < 360)
        {
            meanH = (h1 + h2 + 360) / 2;
        }
        else
        {
            meanH = (h1 + h2 - 360) / 2;
        }

        var t = 1
            - (0.17 * Math.Cos((meanH - 30) * DegreesToRadians))
            + (0.24 * Math.Cos(2 * meanH * DegreesToRadians))
            + (0.32 * Math.Cos(((3 * meanH) + 6) * DegreesToRadians))
            - (0.20 * Math.Cos(((4 * meanH) - 63) * DegreesToRadians));
        var hueOffset = (meanH - 275) / 25;
        var deltaTheta = 30 * Math.Exp(-(hueOffset * hueOffset));
        var rotationChroma = 2 * Math.Sqrt(ChromaRatio(meanC));
        var lightnessOffset = (meanL - 50) * (meanL - 50);
        // The ratio tends to the distance from 50, whose square overflows
        var lightnessScale = 1 + (double.IsFinite(lightnessOffset) ? 0.015 * lightnessOffset / Math.Sqrt(20 + lightnessOffset) : 0.015 * Math.Abs(meanL - 50));
        var chromaScale = 1 + (0.045 * meanC);
        var hueScale = 1 + (0.015 * meanC * t);
        var rotation = -Math.Sin(2 * deltaTheta * DegreesToRadians) * rotationChroma;

        var lightnessTerm = deltaL / (lightnessWeight * lightnessScale);
        var chromaTerm = deltaC / (chromaWeight * chromaScale);
        var hueTerm = deltaH / (hueWeight * hueScale);
        return Math.Sqrt((lightnessTerm * lightnessTerm) + (chromaTerm * chromaTerm) + (hueTerm * hueTerm) + (rotation * chromaTerm * hueTerm));

        // c^7 / (c^7 + 25^7), whose limit is 1
        static double ChromaRatio(double chroma)
        {
            var chroma7 = Math.Pow(chroma, 7);
            return double.IsPositiveInfinity(chroma7) && double.IsFinite(chroma) ? 1 : chroma7 / (chroma7 + Pow25To7);
        }

        // Equation 4: the hue in degrees in [0, 360), 0 for a neutral color
        static double Hue(double b, double a)
        {
            if (a == 0 && b == 0)
                return 0;

            var hue = Math.Atan2(b, a) / DegreesToRadians;
            return hue < 0 ? hue + 360 : hue;
        }
    }

    /// <summary>Computes the Oklab color difference (ΔEOK, CSS Color 4 section 13.1.2): the Euclidean distance in Oklab.</summary>
    /// <param name="reference">The first color.</param>
    /// <param name="sample">The second color.</param>
    /// <returns>The difference; 0.02 is about a just noticeable difference.</returns>
    public static double DeltaEOK(Oklab reference, Oklab sample)
    {
        var deltaL = reference.L - sample.L;
        var deltaA = reference.A - sample.A;
        var deltaB = reference.B - sample.B;
        return StableMath.Length(deltaL, deltaA, deltaB);
    }

    private static void ValidateWeight(double value, string paramName)
    {
        if (!(value > 0 && double.IsFinite(value)))
            throw new ArgumentOutOfRangeException(paramName, value, "The parametric factor must be positive and finite.");
    }
}
