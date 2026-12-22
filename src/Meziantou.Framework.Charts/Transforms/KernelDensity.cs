using System.Numerics;

namespace Meziantou.Framework.Charts;

/// <summary>Gaussian kernel density estimation.</summary>
internal static class KernelDensity
{
    private static readonly double InverseSqrtTwoPi = 1 / Math.Sqrt(2 * Math.PI);

    // The kernel is under 3e-18 further than this number of bandwidths: it does not change a sum of doubles
    private const double KernelRadius = 9;

    /// <summary>Silverman's rule of thumb: 0.9 min(σ, IQR / 1.34) n^(-1/5).</summary>
    public static double SilvermanBandwidth(double[] sorted)
    {
        if (sorted.Length is 0)
            return 1;

        var mean = sorted.Average();
        var deviation = sorted.Length > 1 ? Math.Sqrt(sorted.Sum(value => (value - mean) * (value - mean)) / (sorted.Length - 1)) : 0;
        var spread = (BoxStatistics.Quantile(sorted, 0.75) - BoxStatistics.Quantile(sorted, 0.25)) / 1.34;
        var scale = Math.Min(deviation, spread) is var minimum && minimum > 0 ? minimum : Math.Max(deviation, spread);
        if (!(scale > 0))
        {
            // All the values are equal: a bandwidth of a tenth of their magnitude, or 1 around zero
            scale = mean == 0 ? 1 : Math.Abs(mean) / 10;
        }

        return 0.9 * scale * Math.Pow(sorted.Length, -0.2);
    }

    /// <summary>Estimates the density at a point.</summary>
    /// <param name="values">The values, in increasing order.</param>
    /// <param name="bandwidth">The bandwidth.</param>
    /// <param name="x">The point.</param>
    public static double Estimate(double[] values, double bandwidth, double x)
    {
        var sum = 0.0;
        var end = x + (KernelRadius * bandwidth);
        for (var i = LowerBound(values, x - (KernelRadius * bandwidth)); i < values.Length && !(values[i] > end); i++)
        {
            var u = (x - values[i]) / bandwidth;
            sum += Math.Exp(-0.5 * u * u);
        }

        return sum * InverseSqrtTwoPi / (values.Length * bandwidth);
    }

    /// <summary>The index of the first value that is not less than a bound, in sorted values.</summary>
    private static int LowerBound(double[] sorted, double bound)
    {
        var low = 0;
        var high = sorted.Length;
        while (low < high)
        {
            var middle = (low + high) >>> 1;
            if (sorted[middle] < bound)
            {
                low = middle + 1;
            }
            else
            {
                high = middle;
            }
        }

        return low;
    }

    /// <summary>Evaluates the density of sorted values at evenly spaced points between two values, both included.</summary>
    public static (double[] X, double[] Density) Evaluate(double[] values, double bandwidth, double start, double end, int samples)
    {
        samples = Math.Max(2, samples);
        var x = new double[samples];
        var density = new double[samples];
        for (var i = 0; i < samples; i++)
        {
            x[i] = start + ((end - start) * i / (samples - 1));
            density[i] = Estimate(values, bandwidth, x[i]);
        }

        return (x, density);
    }

    /// <summary>Returns the largest density of curves that alternate a value and its density, or 0 when there is none.</summary>
    public static double MaxDensity(IEnumerable<IReadOnlyList<double>> curves)
    {
        var max = 0d;
        foreach (var curve in curves)
        {
            for (var i = 1; i < curve.Count; i += 2)
            {
                if (curve[i] > max)
                {
                    max = curve[i];
                }
            }
        }

        return max;
    }

    /// <summary>
    /// Evaluates the density of points with a product of Gaussian kernels on a square grid of <paramref name="size"/> points
    /// per axis, from <paramref name="cut"/> bandwidths before the smallest value to as many after the largest. The value of
    /// the point (i, j) is at <c>grid[j * size + i]</c>, at x = x0 + i stepX and y = y0 + j stepY.
    /// </summary>
    public static (double[] Grid, double X0, double StepX, double Y0, double StepY) Evaluate2D(double[] xs, double[] ys, double bandwidthX, double bandwidthY, int size, double cut = 3)
    {
        var x0 = xs.Min() - (cut * bandwidthX);
        var y0 = ys.Min() - (cut * bandwidthY);
        var stepX = (xs.Max() + (cut * bandwidthX) - x0) / (size - 1);
        var stepY = (ys.Max() + (cut * bandwidthY) - y0) / (size - 1);
        var scale = 1 / (xs.Length * 2 * Math.PI * bandwidthX * bandwidthY);
        var grid = new double[size * size];

        // Each point adds its kernel to the cells around it
        var kernelX = new double[size];
        var kernelY = new double[size];
        for (var k = 0; k < xs.Length; k++)
        {
            var (firstX, countX) = ComputeKernel(kernelX, xs[k], x0, stepX, bandwidthX);
            var (firstY, countY) = ComputeKernel(kernelY, ys[k], y0, stepY, bandwidthY);
            for (var j = 0; j < countY; j++)
            {
                AddScaled(grid.AsSpan(((firstY + j) * size) + firstX, countX), kernelX.AsSpan(0, countX), kernelY[j]);
            }
        }

        for (var i = 0; i < grid.Length; i++)
        {
            grid[i] *= scale;
        }

        return (grid, x0, stepX, y0, stepY);

        // The kernel of a value at the positions of the grid that are near enough
        static (int First, int Count) ComputeKernel(double[] kernel, double value, double start, double step, double bandwidth)
        {
            var radius = KernelRadius * bandwidth;
            var first = 0;
            var last = kernel.Length - 1;
            if (step > 0)
            {
                // Clamped as doubles: the range of a tiny step does not fit an int
                first = (int)Math.Clamp(Math.Ceiling((value - radius - start) / step), 0, kernel.Length);
                last = (int)Math.Clamp(Math.Floor((value + radius - start) / step), -1, kernel.Length - 1);
            }

            for (var i = first; i <= last; i++)
            {
                var u = (start + (i * step) - value) / bandwidth;
                kernel[i - first] = Math.Exp(-0.5 * u * u);
            }

            return (Math.Min(first, kernel.Length - 1), Math.Max(0, last - first + 1));
        }

        // The multiplication and the addition are separate, so every machine computes the same values
        static void AddScaled(Span<double> target, ReadOnlySpan<double> values, double factor)
        {
            var i = 0;
            if (Vector.IsHardwareAccelerated)
            {
                var factors = new Vector<double>(factor);
                for (; i <= target.Length - Vector<double>.Count; i += Vector<double>.Count)
                {
                    var sum = new Vector<double>(target[i..]) + (new Vector<double>(values[i..]) * factors);
                    sum.CopyTo(target[i..]);
                }
            }

            for (; i < target.Length; i++)
            {
                target[i] += values[i] * factor;
            }
        }
    }
}
