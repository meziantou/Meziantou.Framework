using Meziantou.Framework.Pdf;
using Meziantou.Framework.WebPlatform.Rendering;

namespace Meziantou.Framework.WebPlatform.PdfRendering;

/// <summary>The PDF functions of the stops of a gradient: a PDF document writes each of them once, whatever the number of shadings that use them.</summary>
/// <param name="colors">The function of the colors.</param>
/// <param name="alpha">The opacity, when every stop has the same alpha, else 1.</param>
/// <param name="alphas">The function of the alphas, as gray levels, when they are not uniform.</param>
internal sealed class GradientFunctions(PdfFunction colors, double alpha, PdfFunction? alphas)
{
    private Dictionary<(int Count, bool StartsReflected, bool Alternates), GradientFunctions>? _repeated;

    public PdfFunction Colors { get; } = colors;

    public double Alpha { get; } = alpha;

    public PdfFunction? Alphas { get; } = alphas;

    /// <summary>Creates the functions of stops from the offset 0 to the offset 1, in increasing order.</summary>
    public static GradientFunctions Create(List<GradientStop> stops)
    {
        var alpha = stops[0].Color.A;
        var colors = CreateFunction(stops, static stop => DisplayListPdfWriter.ToPdf(stop.Color));
        if (stops.TrueForAll(stop => stop.Color.A == alpha))
            return new GradientFunctions(colors, Math.Clamp(alpha, 0, 1), alphas: null);

        return new GradientFunctions(colors, alpha: 1, CreateFunction(stops, static stop => PdfColor.FromGray(Math.Clamp(stop.Color.A, 0, 1))));
    }

    /// <summary>Returns the functions that repeat these ones, which they refer to: their size does not depend on the number of stops.</summary>
    /// <param name="count">The number of periods.</param>
    /// <param name="startsReflected">Whether the first period is reflected.</param>
    /// <param name="alternates">Whether one period out of two is reflected.</param>
    public GradientFunctions Repeat(int count, bool startsReflected, bool alternates)
    {
        if (count == 1 && !startsReflected)
            return this;

        _repeated ??= [];
        if (!_repeated.TryGetValue((count, startsReflected, alternates), out var result))
        {
            var bounds = new double[count - 1];
            for (var i = 0; i < bounds.Length; i++)
            {
                bounds[i] = (i + 1d) / count;
            }

            var encode = new double[count * 2];
            for (var i = 0; i < count; i++)
            {
                var isReflected = startsReflected != (alternates && (i & 1) != 0);
                encode[(2 * i) + (isReflected ? 0 : 1)] = 1;
            }

            result = new GradientFunctions(RepeatFunction(Colors), Alpha, Alphas is null ? null : RepeatFunction(Alphas));
            _repeated.Add((count, startsReflected, alternates), result);

            PdfFunction RepeatFunction(PdfFunction function) => PdfFunction.Stitching([.. Enumerable.Repeat(function, count)], bounds, encode);
        }

        return result;
    }

    private static PdfFunction CreateFunction(List<GradientStop> stops, Func<GradientStop, PdfColor> getColor)
    {
        if (stops.Count == 1)
            return PdfFunction.Gradient((0, getColor(stops[0])), (1, getColor(stops[0])));

        var values = new (double Position, PdfColor Color)[stops.Count];
        for (var i = 0; i < stops.Count; i++)
        {
            values[i] = (stops[i].Offset, getColor(stops[i]));
        }

        return PdfFunction.Gradient(values);
    }
}
