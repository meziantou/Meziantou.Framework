using Meziantou.Framework.Imaging;
using Meziantou.Framework.Imaging.Metadata;

namespace Meziantou.Framework.Pdf.Editing;

/// <summary>
/// Converts sRGB colors to <c>DeviceCMYK</c>: the inverse of the conversion the renderer uses for <c>DeviceCMYK</c>, the
/// CMYK profile of Imaging, which has no table to convert to CMYK. The black ink comes from a black generation curve, and
/// the three other inks are found by least squares, so that the CMYK color shows the closest color the inks can print. A
/// grid of colors solved once gives the first inks of a color, then refined for the color itself.
/// </summary>
internal sealed class SrgbToCmyk
{
    private const int GridSize = 17;
    private const int GridIterations = 40;
    private const int RefineIterations = 12;
    private const float Step = 1e-3f;

    // A color whose inks move by less than this, a fiftieth of a level of an 8-bit sample, has converged: each iteration
    // removes nearly all of the error, so the next ones would not move it by a level
    private const float ConvergedStep = 0.02f / 255;

    // The colors refined in one batch: their inks and the inks moved by a step are converted together
    private const int BatchSize = 4096;

    private static readonly Lazy<SrgbToCmyk> LazyInstance = new(() => new SrgbToCmyk(), LazyThreadSafetyMode.ExecutionAndPublication);

    // The inks are compared in Display P3, which holds sRGB and most of the colors the inks print: in sRGB, the colors out
    // of its gamut would be clipped, and the least squares would not see how far they are
    private readonly IccColorTransform _toWide = IccColorTransform.Create(IccProfile.Cgats001CompatibleCmyk, IccProfile.DisplayP3);
    private readonly IccColorTransform _srgbToWide = IccColorTransform.Create(IccProfile.Srgb, IccProfile.DisplayP3);

    // The inks of the nodes: ((r * GridSize) + g) * GridSize + b, 4 inks each
    private readonly float[] _grid;

    private SrgbToCmyk()
    {
        const int Count = GridSize * GridSize * GridSize;
        var targets = new float[Count * 3];
        var inks = new float[Count * 4];
        for (var i = 0; i < Count; i++)
        {
            var red = (float)(i / (GridSize * GridSize)) / (GridSize - 1);
            var green = (float)(i / GridSize % GridSize) / (GridSize - 1);
            var blue = (float)(i % GridSize) / (GridSize - 1);
            targets[(3 * i) + 0] = red;
            targets[(3 * i) + 1] = green;
            targets[(3 * i) + 2] = blue;

            // The black is generated from the gray component of the color; the other inks start from the device formulas
            var black = GenerateBlack(1 - Math.Max(red, Math.Max(green, blue)));
            var white = 1 - black;
            inks[(4 * i) + 0] = white > 0 ? Math.Clamp((1 - red - black) / white, 0, 1) : 0;
            inks[(4 * i) + 1] = white > 0 ? Math.Clamp((1 - green - black) / white, 0, 1) : 0;
            inks[(4 * i) + 2] = white > 0 ? Math.Clamp((1 - blue - black) / white, 0, 1) : 0;
            inks[(4 * i) + 3] = black;
        }

        _grid = inks;
        _srgbToWide.Convert(targets, targets);
        Refine(targets, inks, GridIterations, convergedStep: 0);
    }

    public static SrgbToCmyk Instance => LazyInstance.Value;

    /// <summary>Converts an sRGB color, its components in [0, 1], to inks in [0, 1].</summary>
    public void Convert(double red, double green, double blue, Span<double> cmyk)
    {
        Span<float> rgb = [(float)Math.Clamp(red, 0, 1), (float)Math.Clamp(green, 0, 1), (float)Math.Clamp(blue, 0, 1)];
        Span<float> inks = stackalloc float[4];
        Convert(rgb, inks);
        for (var i = 0; i < 4; i++)
        {
            cmyk[i] = inks[i];
        }
    }

    /// <summary>Converts sRGB colors, 3 components each in [0, 1], to inks in [0, 1], 4 each.</summary>
    public void Convert(ReadOnlySpan<float> rgb, Span<float> cmyk)
    {
        var count = rgb.Length / 3;
        var targets = new float[Math.Min(count, BatchSize) * 3];
        var inks = new float[Math.Min(count, BatchSize) * 4];
        for (var start = 0; start < count; start += BatchSize)
        {
            var length = Math.Min(BatchSize, count - start);
            var batchTargets = targets.AsSpan(0, length * 3);
            var batchInks = inks.AsSpan(0, length * 4);
            rgb.Slice(start * 3, length * 3).CopyTo(batchTargets);
            for (var i = 0; i < length; i++)
            {
                Interpolate(batchTargets[(3 * i) + 0], batchTargets[(3 * i) + 1], batchTargets[(3 * i) + 2], batchInks.Slice(4 * i, 4));
            }

            _srgbToWide.Convert(batchTargets, batchTargets);
            Refine(batchTargets, batchInks, RefineIterations, ConvergedStep);
            batchInks.CopyTo(cmyk.Slice(start * 4, length * 4));
        }
    }

    /// <summary>Gets the black ink of a color from its gray component: none for the light colors, then more and more, up to the black ink alone for black.</summary>
    private static float GenerateBlack(float gray) => gray <= 0.3f ? 0 : gray * (gray - 0.3f) / 0.7f;

    /// <summary>Gets the inks of a color from the grid.</summary>
    private void Interpolate(float red, float green, float blue, Span<float> cmyk)
    {
        var r = Math.Clamp(red, 0, 1) * (GridSize - 1);
        var g = Math.Clamp(green, 0, 1) * (GridSize - 1);
        var b = Math.Clamp(blue, 0, 1) * (GridSize - 1);
        var r0 = Math.Min((int)r, GridSize - 2);
        var g0 = Math.Min((int)g, GridSize - 2);
        var b0 = Math.Min((int)b, GridSize - 2);
        var fr = r - r0;
        var fg = g - g0;
        var fb = b - b0;
        cmyk[..4].Clear();
        for (var corner = 0; corner < 8; corner++)
        {
            var dr = corner >> 2;
            var dg = (corner >> 1) & 1;
            var db = corner & 1;
            var weight = (dr == 0 ? 1 - fr : fr) * (dg == 0 ? 1 - fg : fg) * (db == 0 ? 1 - fb : fb);
            if (weight == 0)
                continue;

            var node = ((((r0 + dr) * GridSize) + g0 + dg) * GridSize) + b0 + db;
            for (var ink = 0; ink < 4; ink++)
            {
                cmyk[ink] += weight * _grid[(4 * node) + ink];
            }
        }

        for (var ink = 0; ink < 4; ink++)
        {
            cmyk[ink] = Math.Clamp(cmyk[ink], 0, 1);
        }
    }

    /// <summary>
    /// Refines the cyan, magenta and yellow inks of colors, given in Display P3, by Levenberg-Marquardt, all the colors at once: each iteration
    /// converts the inks and the inks moved by a small step for each of the three inks, to estimate the derivatives. A color
    /// whose inks move by <paramref name="convergedStep"/> or less is not refined anymore.
    /// </summary>
    private void Refine(ReadOnlySpan<float> targets, Span<float> inks, int iterations, float convergedStep)
    {
        var count = targets.Length / 3;

        // The colors that have not converged
        var active = new int[count];
        for (var i = 0; i < count; i++)
        {
            active[i] = i;
        }

        var input = new float[count * 4 * 4];
        var output = new float[count * 4 * 3];
        Span<float> steps = stackalloc float[3];
        Span<double> residual = stackalloc double[3];
        Span<double> jacobian = stackalloc double[9];
        for (var iteration = 0; iteration < iterations && count > 0; iteration++)
        {
            for (var i = 0; i < count; i++)
            {
                var source = inks.Slice(4 * active[i], 4);
                for (var variant = 0; variant < 4; variant++)
                {
                    var offset = ((4 * i) + variant) * 4;
                    source.CopyTo(input.AsSpan(offset, 4));
                    if (variant > 0)
                    {
                        var ink = input[offset + variant - 1];
                        input[offset + variant - 1] = ink > 0.5f ? ink - Step : ink + Step;
                    }
                }
            }

            _toWide.Convert(input.AsSpan(0, count * 4 * 4), output.AsSpan(0, count * 4 * 3));
            var remaining = 0;
            for (var i = 0; i < count; i++)
            {
                var index = active[i];
                var color = output.AsSpan(4 * i * 3, 3);
                for (var c = 0; c < 3; c++)
                {
                    residual[c] = color[c] - targets[(3 * index) + c];
                }

                for (var ink = 0; ink < 3; ink++)
                {
                    var moved = output.AsSpan(((4 * i) + ink + 1) * 3, 3);
                    var step = inks[(4 * index) + ink] > 0.5f ? -Step : Step;
                    for (var c = 0; c < 3; c++)
                    {
                        jacobian[(c * 3) + ink] = (moved[c] - color[c]) / step;
                    }
                }

                Solve(jacobian, residual, steps);
                var movement = 0f;
                for (var ink = 0; ink < 3; ink++)
                {
                    var before = inks[(4 * index) + ink];
                    var after = Math.Clamp(before + steps[ink], 0, 1);
                    inks[(4 * index) + ink] = after;
                    movement = Math.Max(movement, Math.Abs(after - before));
                }

                if (movement > convergedStep)
                {
                    active[remaining] = index;
                    remaining++;
                }
            }

            count = remaining;
        }
    }

    /// <summary>Solves the damped normal equations (JᵀJ + λ diag(JᵀJ)) step = -Jᵀ residual for the three inks.</summary>
    private static void Solve(ReadOnlySpan<double> jacobian, ReadOnlySpan<double> residual, Span<float> step)
    {
        Span<double> normal = stackalloc double[9];
        Span<double> gradient = stackalloc double[3];
        for (var row = 0; row < 3; row++)
        {
            for (var column = 0; column < 3; column++)
            {
                var sum = 0d;
                for (var c = 0; c < 3; c++)
                {
                    sum += jacobian[(c * 3) + row] * jacobian[(c * 3) + column];
                }

                normal[(row * 3) + column] = sum;
            }

            var value = 0d;
            for (var c = 0; c < 3; c++)
            {
                value -= jacobian[(c * 3) + row] * residual[c];
            }

            gradient[row] = value;
        }

        for (var i = 0; i < 3; i++)
        {
            normal[(i * 3) + i] = (normal[(i * 3) + i] * 1.01) + 1e-6;
        }

        // Cramer's rule
        var determinant = Determinant(normal);
        if (Math.Abs(determinant) < 1e-12 || !double.IsFinite(determinant))
        {
            step.Clear();
            return;
        }

        Span<double> replaced = stackalloc double[9];
        for (var column = 0; column < 3; column++)
        {
            normal.CopyTo(replaced);
            for (var row = 0; row < 3; row++)
            {
                replaced[(row * 3) + column] = gradient[row];
            }

            step[column] = (float)Math.Clamp(Determinant(replaced) / determinant, -0.25, 0.25);
        }
    }

    private static double Determinant(ReadOnlySpan<double> m) =>
        (m[0] * ((m[4] * m[8]) - (m[5] * m[7])))
        - (m[1] * ((m[3] * m[8]) - (m[5] * m[6])))
        + (m[2] * ((m[3] * m[7]) - (m[4] * m[6])));
}
