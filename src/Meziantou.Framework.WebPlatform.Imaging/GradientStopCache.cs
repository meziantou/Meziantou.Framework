using System.Runtime.CompilerServices;
using Meziantou.Framework.WebPlatform.Rendering;
using D = Meziantou.Framework.Imaging.Drawing;
using Rgba64 = Meziantou.Framework.Imaging.Rgba64;

namespace Meziantou.Framework.WebPlatform.Imaging;

/// <summary>
/// The stops of the gradients of a display list, converted once for the drawings that share them: the shaders of the shapes painted
/// with the same gradient have the same array of stops.
/// </summary>
/// <param name="colorSpace">The color space of the pixels of the bitmap.</param>
internal sealed class GradientStopCache(RenderingColorSpace colorSpace)
{
    /// <summary>The number of stops added between two stops whose alphas differ, for the gradients interpolated without premultiplied alpha.</summary>
    private const int StraightAlphaSteps = 16;

    /// <summary>The distance on the gradient line, larger than the rounding errors, that a hard stop is moved back by (see <see cref="Convert"/>).</summary>
    private const double HardStopTieBias = 1e-9;

    private readonly Dictionary<Key, D.GradientStopList> _stops = [];

    /// <summary>Returns the stops of a gradient, in the color space of the bitmap.</summary>
    public D.GradientStopList Get(GradientShader gradient)
    {
        var key = new Key(gradient.Stops, gradient.InterpolatesPremultiplied);
        if (!_stops.TryGetValue(key, out var stops))
        {
            stops = new D.GradientStopList(Convert(gradient));
            _stops.Add(key, stops);
        }

        return stops;
    }

    private D.GradientStop[] Convert(GradientShader gradient)
    {
        var stops = gradient.Stops;
        if (stops.Length == 0)
            return [new D.GradientStop(0, default(Rgba64)), new D.GradientStop(1, default(Rgba64))];

        var result = new List<D.GradientStop>(stops.Length);
        var previousOffset = 0d;
        for (var i = 0; i < stops.Length; i++)
        {
            // The offsets are between 0 and 1, in increasing order
            var offset = double.IsNaN(stops[i].Offset) ? previousOffset : Math.Clamp(stops[i].Offset, previousOffset, 1);
            var color = stops[i].Color;
            if (!gradient.InterpolatesPremultiplied && i > 0 && result.Count > 0)
            {
                // The colors are interpolated without premultiplied alpha (the canvas and SVG gradients): the drawing API
                // interpolates premultiplied colors, so the interpolation of the straight colors is sampled by more stops
                var previous = stops[i - 1].Color;
                if (previous.A != color.A && offset > previousOffset)
                {
                    for (var step = 1; step < StraightAlphaSteps; step++)
                    {
                        var t = (float)step / StraightAlphaSteps;
                        var mixed = new DisplayColor(Lerp(previous.R, color.R, t), Lerp(previous.G, color.G, t), Lerp(previous.B, color.B, t), Lerp(previous.A, color.A, t));
                        result.Add(new D.GradientStop(previousOffset + ((offset - previousOffset) * t), ColorSpaces.ToRgba64(mixed, colorSpace)));
                    }
                }
            }

            result.Add(new D.GradientStop(offset, ColorSpaces.ToRgba64(color, colorSpace)));
            previousOffset = offset;
        }

        // The pixels whose center is exactly on a hard stop have the color that follows it, whatever the rounding of their position
        // on the gradient line (e.g. a diagonal of pixels of a gradient at 45deg): the hard stops are moved back by less than
        // what a pixel can show
        for (var i = 0; i < result.Count;)
        {
            var offset = result[i].Offset;
            var end = i + 1;
            while (end < result.Count && result[end].Offset == offset)
            {
                end++;
            }

            if (end - i > 1 && offset is > 0 and < 1)
            {
                var moved = Math.Max(offset - HardStopTieBias, i > 0 ? result[i - 1].Offset : 0);
                for (var j = i; j < end; j++)
                {
                    result[j] = new D.GradientStop(moved, result[j].Color);
                }
            }

            i = end;
        }

        return [.. result];

        static float Lerp(float from, float to, float t) => from + ((to - from) * t);
    }

    /// <summary>The stops of a shader, which never change, by reference.</summary>
    private readonly struct Key(GradientStop[] stops, bool premultiplied) : IEquatable<Key>
    {
        private readonly GradientStop[] _stops = stops;
        private readonly bool _premultiplied = premultiplied;

        public bool Equals(Key other) => ReferenceEquals(_stops, other._stops) && _premultiplied == other._premultiplied;

        public override bool Equals([NotNullWhen(true)] object? obj) => obj is Key other && Equals(other);

        public override int GetHashCode() => HashCode.Combine(RuntimeHelpers.GetHashCode(_stops), _premultiplied);
    }
}
