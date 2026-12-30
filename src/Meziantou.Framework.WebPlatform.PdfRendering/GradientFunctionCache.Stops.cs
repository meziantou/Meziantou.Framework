using Meziantou.Framework.WebPlatform.Rendering;

namespace Meziantou.Framework.WebPlatform.PdfRendering;

internal sealed partial class GradientFunctionCache
{
    /// <summary>The most times an interval between two stops of a gradient is split in two halves to interpolate its colors premultiplied.</summary>
    private const int MaxPremultipliedSubdivisions = 8;

    /// <summary>
    /// Returns the stops of a gradient from the offset 0 to the offset 1, in increasing order. PDF interpolates the colors and
    /// the alphas separately, CSS interpolates them premultiplied (https://drafts.csswg.org/css-images-4/#coloring-gradient-line):
    /// the colors of the transparent stops are the colors next to them (a transparent stop has no color), and stops are added
    /// between two stops with different colors and alphas (<see cref="AddPremultipliedStops"/>).
    /// </summary>
    private static List<GradientStop> ConvertStops(GradientShader gradient)
    {
        var source = gradient.Stops;
        var stops = new List<GradientStop>(source.Length + 2);
        var previous = 0d;
        foreach (var stop in source)
        {
            var offset = double.IsFinite(stop.Offset) ? Math.Clamp(stop.Offset, 0, 1) : 0;

            // The offsets increase: the stitching functions need increasing bounds
            offset = Math.Max(offset, previous);
            stops.Add(stop with { Offset = offset });
            previous = offset;
        }

        if (stops.Count == 0)
            return stops;

        if (stops[0].Offset > 0)
        {
            stops.Insert(0, stops[0] with { Offset = 0 });
        }

        if (stops[^1].Offset < 1)
        {
            stops.Add(stops[^1] with { Offset = 1 });
        }

        if (gradient.InterpolatesPremultiplied)
        {
            var result = new List<GradientStop>(stops.Count);
            for (var i = 0; i < stops.Count; i++)
            {
                var stop = stops[i];
                if (stop.Color.A > 0)
                {
                    result.Add(stop);
                    continue;
                }

                var before = i > 0 && stops[i - 1].Color.A > 0 ? stops[i - 1].Color : (DisplayColor?)null;
                var after = i + 1 < stops.Count && stops[i + 1].Color.A > 0 ? stops[i + 1].Color : (DisplayColor?)null;
                if (before is { } left && after is { } right && left with { A = 0 } != right with { A = 0 })
                {
                    // Two stops at the same offset: the color on each side
                    result.Add(new GradientStop(stop.Offset, left with { A = 0 }));
                    result.Add(new GradientStop(stop.Offset, right with { A = 0 }));
                }
                else
                {
                    var color = before ?? after ?? stop.Color;
                    result.Add(new GradientStop(stop.Offset, color with { A = 0 }));
                }
            }

            stops = new List<GradientStop>(result.Count);
            foreach (var stop in result)
            {
                if (stops.Count > 0)
                {
                    AddPremultipliedStops(stops, stops[^1], stop, MaxPremultipliedSubdivisions);
                }

                stops.Add(stop);
            }
        }

        // Equal bounds of the stitching function: a hard stop, moved by a negligible distance
        for (var i = 1; i < stops.Count - 1; i++)
        {
            if (stops[i].Offset <= stops[i - 1].Offset)
            {
                stops[i] = stops[i] with { Offset = Math.Min(1, stops[i - 1].Offset + 1e-9) };
            }
        }

        return stops;
    }

    /// <summary>
    /// Adds the stops between two stops of a gradient whose colors are interpolated premultiplied, so that the interpolation of
    /// the colors alone is close to them: the interval is split in two halves until the difference in its middle, once
    /// composited (multiplied by the alpha), is less than half a level of an 8-bit component.
    /// </summary>
    private static void AddPremultipliedStops(List<GradientStop> stops, GradientStop start, GradientStop end, int subdivisions)
    {
        var (first, last) = (start.Color, end.Color);
        if (subdivisions == 0 || first.A == last.A || !(end.Offset > start.Offset))
            return;

        var alpha = (first.A + last.A) / 2;
        var red = Mix(first.R, last.R);
        var green = Mix(first.G, last.G);
        var blue = Mix(first.B, last.B);
        var difference = Math.Max(Math.Max(GetDifference(first.R, last.R, red), GetDifference(first.G, last.G, green)), GetDifference(first.B, last.B, blue));
        if (!(difference * alpha > 0.5f / 255))
            return;

        var middle = new GradientStop((start.Offset + end.Offset) / 2, new DisplayColor(red, green, blue, alpha));
        AddPremultipliedStops(stops, start, middle, subdivisions - 1);
        stops.Add(middle);
        AddPremultipliedStops(stops, middle, end, subdivisions - 1);

        float Mix(float from, float to) => ((from * first.A) + (to * last.A)) / (first.A + last.A);

        static float GetDifference(float from, float to, float middle) => Math.Abs(((from + to) / 2) - middle);
    }
}
