using System.Buffers.Binary;
using Meziantou.Framework.Fuzzing;
using Meziantou.Framework.Imaging.Internals;

namespace Meziantou.Framework.Imaging.Fuzz;

public static partial class ImagingFuzzTargets
{
    /// <summary>
    /// The numeric APIs that take any finite number, on doubles read from the input: lengths and color differences are never
    /// "not a number", a color has no difference with itself, full turns do not change a rotation or a hue, tone curves
    /// stay between their ordinates, and an inverse that is returned is the one of a matrix scaled by a power of two.
    /// </summary>
    [FuzzTarget("imaging-numeric-range")]
    [FuzzSeedSource(nameof(GetNumericRangeSeeds))]
    [FuzzDictionary(nameof(Tokens))]
    internal static void NumericRangeTarget(ReadOnlySpan<byte> data)
    {
        Span<double> v = stackalloc double[8];
        for (var i = 0; i < v.Length; i++)
        {
            if (data.Length < sizeof(double))
                return;

            v[i] = BinaryPrimitives.ReadDoubleLittleEndian(data);
            data = data[sizeof(double)..];
            if (!double.IsFinite(v[i]))
                return;
        }

        CheckLengths(v);
        CheckRotations(v[0]);
        CheckToneCurves(v);
        CheckInverse(v);
        CheckBlendModes(v);
    }

    /// <summary>
    /// A blend mode between two colors, whatever the range of their samples, gives finite numbers, and keeps the luminosity
    /// it takes from one of them.
    /// </summary>
    private static void CheckBlendModes(ReadOnlySpan<double> v)
    {
        Span<double> source = stackalloc double[3];
        Span<double> backdrop = stackalloc double[3];
        for (var i = 0; i < 3; i++)
        {
            // Samples that are twice the range at most, as a sum of two colors: the rounding stays small
            source[i] = Math.IEEERemainder(v[i], 4);
            backdrop[i] = Math.IEEERemainder(v[i + 3], 4);
        }

        Span<double> result = stackalloc double[3];
        foreach (var mode in (ReadOnlySpan<Drawing.BlendMode>)[Drawing.BlendMode.Hue, Drawing.BlendMode.Saturation, Drawing.BlendMode.Color, Drawing.BlendMode.Luminosity])
        {
            BlendFunctions.Blend(mode, source, backdrop, result);
            var kept = mode is Drawing.BlendMode.Luminosity ? source : backdrop;
            var expected = (0.3 * kept[0]) + (0.59 * kept[1]) + (0.11 * kept[2]);
            var actual = (0.3 * result[0]) + (0.59 * result[1]) + (0.11 * result[2]);
            FuzzAssert.True(double.IsFinite(result[0]) && double.IsFinite(result[1]) && double.IsFinite(result[2]), $"The mode {mode} gives a component that is not finite");
            FuzzAssert.True(Math.Abs(expected - actual) <= 1e-9, $"The mode {mode} gives the luminosity {actual:R} instead of {expected:R}");
        }
    }

    private static void CheckLengths(ReadOnlySpan<double> v)
    {
        var largest = Math.Max(Math.Abs(v[0]), Math.Abs(v[1]));
        var distance = new PointD(0, 0).DistanceTo(new PointD(v[0], v[1]));
        FuzzAssert.True(distance >= largest * (1 - 1e-12) && (distance / 1.5 <= largest || largest > 1.2e308), $"The distance {distance} to ({v[0]:R}, {v[1]:R}) is not between its coordinates and their sum");

        var lab = new CieLab(v[0], v[1], v[2]);
        var other = new CieLab(v[3], v[4], v[5]);
        FuzzAssert.Equal(0d, ColorDifference.DeltaE76(lab, lab), "The CIE 1976 difference of a color with itself");
        FuzzAssert.Equal(0d, ColorDifference.DeltaE94(lab, lab), "The CIE 1994 difference of a color with itself");
        FuzzAssert.Equal(0d, ColorDifference.DeltaE2000(lab, lab), "The CIEDE2000 difference of a color with itself");
        FuzzAssert.True(ColorDifference.DeltaE76(lab, other) >= 0, "A CIE 1976 difference is not a number");
        FuzzAssert.True(ColorDifference.DeltaE94(lab, other) >= 0, "A CIE 1994 difference is not a number");
        FuzzAssert.True(CieLch.FromLab(lab).C >= Math.Abs(v[1]) * (1 - 1e-12), "A chroma is less than a coordinate");
    }

    private static void CheckRotations(double degrees)
    {
        FuzzAssert.Equal(AffineTransform.CreateRotation(degrees % 360), AffineTransform.CreateRotation(degrees), "Full turns change a rotation");
        var color = new Oklch(0.5, 0.2, degrees).ToOklab();
        FuzzAssert.Equal(new Oklch(0.5, 0.2, degrees % 360).ToOklab(), color, "Full turns change a hue");
        FuzzAssert.True(double.IsFinite(color.A) && double.IsFinite(color.B), "A finite hue gives a color that is not finite");
    }

    private static void CheckToneCurves(ReadOnlySpan<double> v)
    {
        if (v[0] < v[1])
        {
            var levels = ToneCurve.CreateLevels(v[0], v[1], outputBlack: v[2], outputWhite: v[3]);
            FuzzAssert.Equal(v[2], levels.Evaluate(v[0]), "The output of the input black");
            CheckInRange(levels.Evaluate(v[4]), v[2], v[3]);
        }

        CheckInRange(ToneCurve.CreateFromTable(v[0], v[1]).Evaluate(v[4]), v[0], v[1]);
        if (v[0] < v[2] && v[2] < v[4])
        {
            var curve = ToneCurve.CreateFromPoints(new PointD(v[0], v[1]), new PointD(v[2], v[3]), new PointD(v[4], v[5]));
            FuzzAssert.Equal(v[1], curve.Evaluate(v[0]), "The curve at its first point");
            FuzzAssert.Equal(v[5], curve.Evaluate(v[4]), "The curve at its last point");
            CheckInRange(curve.Evaluate(v[6]), Math.Min(v[1], Math.Min(v[3], v[5])), Math.Max(v[1], Math.Max(v[3], v[5])));
        }
    }

    private static void CheckInRange(double value, double first, double second)
    {
        // The rounding of the interpolation is relative to the largest end
        var tolerance = 1e-10 * Math.Max(Math.Abs(first), Math.Abs(second));
        FuzzAssert.True(value - tolerance <= Math.Max(first, second) && value + tolerance >= Math.Min(first, second), $"The value {value:R} is not between {first:R} and {second:R}");
    }

    private static void CheckInverse(ReadOnlySpan<double> v)
    {
        // A scaling by powers of two, whose inverse is exact
        var x = Math.ScaleB(1, (int)(v[0] % 1000));
        var y = -Math.ScaleB(1, (int)(v[1] % 1000));
        FuzzAssert.True(AffineTransform.CreateScale(x, y).TryInvert(out var inverse), "An invertible scaling is not inverted");
        FuzzAssert.Equal(AffineTransform.CreateScale(1 / x, 1 / y), inverse, "The inverse of a scaling");

        var projective = new ProjectiveTransform(x, 0, 0, 0, x, 0, 0, 0, x);

        // Coordinates whose products are exact
        var point = new PointD(Math.Floor(v[2] % 1024), Math.Floor(v[3] % 1024));
        FuzzAssert.True(projective.TryTransform(point, out var result) && result == point, "A multiple of the identity moves a point");
    }

    private static IEnumerable<(string Name, byte[] Data)> GetNumericRangeSeeds()
    {
        // The values of the unit tests: large, small and ordinary ones
        yield return CreateNumericRangeSeed("ordinary", 0, 0.25, 0.5, 0.75, 1, 1, 0.3, 2);
        yield return CreateNumericRangeSeed("large", -1e308, -1e308, 0, 1e308, 1e308, 1e307, 5e307, 1e200);
        yield return CreateNumericRangeSeed("lighter-than-white", 0.47, 0.47, 0.47, 1.25, 1.25, 1.25, 0, 0);
        yield return CreateNumericRangeSeed("small", 0, 0, 1e-200, 1, 2e-200, 0.5, 1.5e-200, 1e-308);
        yield return CreateNumericRangeSeed("turns", 1e18, 1e200, 1e200, 1e-200, 50, 1e45, 0, -1e15);
        yield return CreateNumericRangeSeed("subnormal", -double.Epsilon, -1, 0, double.MaxValue, double.Epsilon, 1e-320, 0, 1);
    }

    private static (string Name, byte[] Data) CreateNumericRangeSeed(string name, params ReadOnlySpan<double> values)
    {
        var data = new byte[values.Length * sizeof(double)];
        for (var i = 0; i < values.Length; i++)
        {
            BinaryPrimitives.WriteDoubleLittleEndian(data.AsSpan(i * sizeof(double)), values[i]);
        }

        return (name, data);
    }
}
