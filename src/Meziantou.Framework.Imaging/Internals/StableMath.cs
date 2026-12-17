namespace Meziantou.Framework.Imaging.Internals;

/// <summary>
/// Formulas whose intermediate values overflow or underflow for values whose result is in the range of a
/// <see cref="double"/>. Each one evaluates the direct formula first, so ordinary values get the result of that formula to
/// the last bit, and falls back to a scaled one otherwise.
/// </summary>
internal static class StableMath
{
    // Below, a square may have lost its precision: the square root of the sum would show it
    private const double SmallestSum = 1e-280;

    /// <summary>Computes the length of a vector.</summary>
    public static double Length(double x, double y)
    {
        var sum = (x * x) + (y * y);
        return sum is >= SmallestSum and <= double.MaxValue ? Math.Sqrt(sum) : ScaledLength(x, y, 0);
    }

    /// <summary>Computes the length of a vector.</summary>
    public static double Length(double x, double y, double z)
    {
        var sum = (x * x) + (y * y) + (z * z);
        return sum is >= SmallestSum and <= double.MaxValue ? Math.Sqrt(sum) : ScaledLength(x, y, z);
    }

    /// <summary>Interpolates linearly between two values.</summary>
    /// <param name="from">The value at 0.</param>
    /// <param name="to">The value at 1.</param>
    /// <param name="amount">The position, from 0 to 1.</param>
    public static double Lerp(double from, double to, double amount)
    {
        var difference = to - from;
        var result = double.IsFinite(difference) ? from + (amount * difference) : ((1 - amount) * from) + (amount * to);

        // The rounding of the difference can take the result past the ends, up to infinity near double.MaxValue
        return from <= to ? Math.Clamp(result, from, to) : Math.Clamp(result, to, from);
    }

    /// <summary>Gets the position of a value in a range, as a fraction of it: 0 at its start, 1 at its end.</summary>
    /// <param name="value">The value.</param>
    /// <param name="start">The start of the range, finite.</param>
    /// <param name="end">The end of the range, finite and greater than <paramref name="start"/>.</param>
    public static double GetFraction(double value, double start, double end)
    {
        var range = end - start;
        return double.IsFinite(range) ? (value - start) / range : ((value / 2) - (start / 2)) / ((end / 2) - (start / 2));
    }

    /// <summary>
    /// Converts an angle in degrees to half turns, the unit of <see cref="DeterministicAngle"/>. The full turns are removed
    /// first: the remainder is exact, whereas a large angle divided by 180 loses the fraction of a turn it holds.
    /// </summary>
    public static double ToHalfTurns(double degrees) => degrees % 360 / 180;

    private static double ScaledLength(double x, double y, double z)
    {
        // The largest component is not a number when one of them is not
        var largest = Math.Max(Math.Max(Math.Abs(x), Math.Abs(y)), Math.Abs(z));
        if (largest == 0 || !double.IsFinite(largest))
            return largest;

        var exponent = Math.ILogB(largest);
        x = Math.ScaleB(x, -exponent);
        y = Math.ScaleB(y, -exponent);
        z = Math.ScaleB(z, -exponent);
        return Math.ScaleB(Math.Sqrt((x * x) + (y * y) + (z * z)), exponent);
    }
}
