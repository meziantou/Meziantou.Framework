using System.Runtime.CompilerServices;
using System.Runtime.Intrinsics;
using Meziantou.Framework.Imaging.Drawing;

namespace Meziantou.Framework.Imaging.Internals;

/// <summary>
/// The blend modes of "Compositing and Blending Level 1" of the W3C, on colors from 0 to 1 that are not multiplied by
/// their opacity: what the paints of a color glyph and the brushes of the drawing API mix colors with.
/// </summary>
/// <remarks>Only additions, multiplications, divisions and square roots are used: the colors are the same on every platform.</remarks>
internal static class BlendFunctions
{
    /// <summary>Blends a source color with a backdrop color.</summary>
    /// <param name="mode">The blend mode.</param>
    /// <param name="source">The red, green and blue of the source.</param>
    /// <param name="backdrop">The red, green and blue of the backdrop.</param>
    /// <param name="result">The blended color.</param>
    public static void Blend(BlendMode mode, ReadOnlySpan<double> source, ReadOnlySpan<double> backdrop, Span<double> result)
    {
        if (mode >= BlendMode.Hue)
        {
            BlendNonSeparable(mode, source, backdrop, result);
            return;
        }

        for (var i = 0; i < 3; i++)
        {
            result[i] = Blend(mode, source[i], backdrop[i]);
        }
    }

    /// <summary>Blends a component of a source color with the one of a backdrop color: the separable blend modes.</summary>
    public static double Blend(BlendMode mode, double s, double d)
    {
        switch (mode)
        {
            case BlendMode.Normal:
                return s;

            case BlendMode.Screen:
                return s + d - (s * d);

            case BlendMode.Overlay:
                return HardLight(d, s);

            case BlendMode.Darken:
                return Math.Min(s, d);

            case BlendMode.Lighten:
                return Math.Max(s, d);

            case BlendMode.ColorDodge:
                return d <= 0 ? 0 : s >= 1 ? 1 : Math.Min(1, d / (1 - s));

            case BlendMode.ColorBurn:
                return d >= 1 ? 1 : s <= 0 ? 0 : 1 - Math.Min(1, (1 - d) / s);

            case BlendMode.HardLight:
                return HardLight(s, d);

            case BlendMode.SoftLight:
                {
                    if (s <= 0.5)
                        return d - ((1 - (2 * s)) * d * (1 - d));

                    var g = d <= 0.25 ? ((((16 * d) - 12) * d) + 4) * d : Math.Sqrt(d);
                    return d + (((2 * s) - 1) * (g - d));
                }

            case BlendMode.Difference:
                return Math.Abs(d - s);

            case BlendMode.Exclusion:
                return s + d - (2 * s * d);

            default:
                return s * d;
        }

        static double HardLight(double s, double d) => s <= 0.5 ? d * 2 * s : (2 * s) - 1 + d - (((2 * s) - 1) * d);
    }

    /// <summary>The blend modes that take a color as a whole: its hue, its saturation and its luminosity.</summary>
    private static void BlendNonSeparable(BlendMode mode, ReadOnlySpan<double> s, ReadOnlySpan<double> d, Span<double> result)
    {
        switch (mode)
        {
            case BlendMode.Hue:
                s.CopyTo(result);
                SetSaturation(result, Saturation(d));
                SetLuminosity(result, Luminosity(d));
                break;

            case BlendMode.Saturation:
                d.CopyTo(result);
                SetSaturation(result, Saturation(s));
                SetLuminosity(result, Luminosity(d));
                break;

            case BlendMode.Color:
                s.CopyTo(result);
                SetLuminosity(result, Luminosity(d));
                break;

            default:
                d.CopyTo(result);
                SetLuminosity(result, Luminosity(s));
                break;
        }

        // Colors from 0 to 1 give a color from 0 to 1: the rounding of the operations may leave it a little outside
        if (IsInRange(s) && IsInRange(d))
        {
            for (var i = 0; i < 3; i++)
            {
                result[i] = Math.Clamp(result[i], 0, 1);
            }
        }

        static bool IsInRange(ReadOnlySpan<double> color) => color[0] is >= 0 and <= 1 && color[1] is >= 0 and <= 1 && color[2] is >= 0 and <= 1;

        static double Luminosity(ReadOnlySpan<double> color) => (0.3 * color[0]) + (0.59 * color[1]) + (0.11 * color[2]);

        static double Saturation(ReadOnlySpan<double> color) => Math.Max(color[0], Math.Max(color[1], color[2])) - Math.Min(color[0], Math.Min(color[1], color[2]));

        static void SetLuminosity(Span<double> color, double luminosity)
        {
            var shift = luminosity - Luminosity(color);
            for (var i = 0; i < 3; i++)
            {
                color[i] += shift;
            }

            // The color is brought back between 0 and 1, around its luminosity.
            var l = Luminosity(color);

            // A luminosity out of this range, which only the floating-point formats have, leaves no room for the other
            // components: they are all equal to it, as they are at the ends of the range
            if (l is < 0 or > 1)
            {
                color.Fill(l);
                return;
            }

            var min = Math.Min(color[0], Math.Min(color[1], color[2]));
            var max = Math.Max(color[0], Math.Max(color[1], color[2]));
            for (var i = 0; i < 3; i++)
            {
                if (min < 0)
                {
                    color[i] = l + ((color[i] - l) * l / (l - min));
                }

                if (max > 1)
                {
                    color[i] = l + ((color[i] - l) * (1 - l) / (max - l));
                }
            }
        }

        static void SetSaturation(Span<double> color, double saturation)
        {
            var min = Math.Min(color[0], Math.Min(color[1], color[2]));
            var max = Math.Max(color[0], Math.Max(color[1], color[2]));
            for (var i = 0; i < 3; i++)
            {
                color[i] = max > min ? (color[i] - min) * saturation / (max - min) : 0;
            }
        }
    }

    /// <summary>
    /// A separable blend mode on the lanes of vectors: <see cref="BlendFunctions.Blend(BlendMode, double, double)"/> of each lane, with the
    /// same operations in the same order, every branch computed and selected.
    /// </summary>
    /// <remarks>The components are from 0 to 1: the minimum and the maximum of two of them have a single definition.</remarks>
    internal interface ISeparableBlend
    {
        /// <summary>
        /// Gets a value indicating whether <see cref="BlendSamples"/> gives the blended 8-bit samples: those of
        /// <see cref="BlendFunctions.Blend(BlendMode, double, double)"/>, rounded to the nearest, for every pair of samples.
        /// </summary>
        static virtual bool BlendsSamples => false;

        static abstract TVector Blend<TLanes, TVector>(TVector s, TVector d)
            where TLanes : IDoubleLanes<TVector>
            where TVector : unmanaged;

        /// <summary>Blends 8-bit samples (0 to 255 in 16-bit lanes) with those of an opaque backdrop.</summary>
        static virtual Vector128<ushort> BlendSamples(Vector128<ushort> s, Vector128<ushort> d) => throw new NotSupportedException();
    }

    /// <summary>
    /// A blend mode on colors stored by component: each lane of the vectors is a pixel, blended as
    /// the scalar <c>Blend</c> does for a whole color, with the same operations in the same order.
    /// </summary>
    /// <remarks>The components are from 0 to 1.</remarks>
    internal interface IColorBlend
    {
        /// <summary>Gets a value indicating whether the red, green and blue components play different roles.</summary>
        static abstract bool DependsOnComponentOrder { get; }

        /// <inheritdoc cref="ISeparableBlend.BlendsSamples"/>
        static virtual bool BlendsSamples => false;

        static abstract void Blend<TLanes, TVector>(in Color<TVector> s, in Color<TVector> d, out Color<TVector> result)
            where TLanes : IDoubleLanes<TVector>
            where TVector : unmanaged;

        /// <inheritdoc cref="ISeparableBlend.BlendSamples"/>
        static virtual Vector128<ushort> BlendSamples(Vector128<ushort> s, Vector128<ushort> d) => throw new NotSupportedException();
    }

    /// <summary>The components of the colors of several pixels, one vector per component.</summary>
    internal readonly struct Color<TVector>(TVector red, TVector green, TVector blue)
        where TVector : unmanaged
    {
        public readonly TVector Red = red;
        public readonly TVector Green = green;
        public readonly TVector Blue = blue;
    }

    /// <summary>A separable blend mode applied to each component.</summary>
    internal readonly struct SeparableColorBlend<TBlend> : IColorBlend
        where TBlend : ISeparableBlend
    {
        public static bool DependsOnComponentOrder => false;

        public static bool BlendsSamples => TBlend.BlendsSamples;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void Blend<TLanes, TVector>(in Color<TVector> s, in Color<TVector> d, out Color<TVector> result)
            where TLanes : IDoubleLanes<TVector>
            where TVector : unmanaged
            => result = new(
                TBlend.Blend<TLanes, TVector>(s.Red, d.Red),
                TBlend.Blend<TLanes, TVector>(s.Green, d.Green),
                TBlend.Blend<TLanes, TVector>(s.Blue, d.Blue));

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector128<ushort> BlendSamples(Vector128<ushort> s, Vector128<ushort> d) => TBlend.BlendSamples(s, d);
    }

    internal readonly struct HueBlend : IColorBlend
    {
        public static bool DependsOnComponentOrder => true;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void Blend<TLanes, TVector>(in Color<TVector> s, in Color<TVector> d, out Color<TVector> result)
            where TLanes : IDoubleLanes<TVector>
            where TVector : unmanaged
        {
            SetSaturation<TLanes, TVector>(s, Saturation<TLanes, TVector>(d), out var saturated);
            SetLuminosity<TLanes, TVector>(saturated, Luminosity<TLanes, TVector>(d), out result);
        }
    }

    internal readonly struct SaturationBlend : IColorBlend
    {
        public static bool DependsOnComponentOrder => true;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void Blend<TLanes, TVector>(in Color<TVector> s, in Color<TVector> d, out Color<TVector> result)
            where TLanes : IDoubleLanes<TVector>
            where TVector : unmanaged
        {
            SetSaturation<TLanes, TVector>(d, Saturation<TLanes, TVector>(s), out var saturated);
            SetLuminosity<TLanes, TVector>(saturated, Luminosity<TLanes, TVector>(d), out result);
        }
    }

    internal readonly struct ColorBlend : IColorBlend
    {
        public static bool DependsOnComponentOrder => true;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void Blend<TLanes, TVector>(in Color<TVector> s, in Color<TVector> d, out Color<TVector> result)
            where TLanes : IDoubleLanes<TVector>
            where TVector : unmanaged
            => SetLuminosity<TLanes, TVector>(s, Luminosity<TLanes, TVector>(d), out result);
    }

    internal readonly struct LuminosityBlend : IColorBlend
    {
        public static bool DependsOnComponentOrder => true;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void Blend<TLanes, TVector>(in Color<TVector> s, in Color<TVector> d, out Color<TVector> result)
            where TLanes : IDoubleLanes<TVector>
            where TVector : unmanaged
            => SetLuminosity<TLanes, TVector>(d, Luminosity<TLanes, TVector>(s), out result);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static TVector Luminosity<TLanes, TVector>(in Color<TVector> color)
        where TLanes : IDoubleLanes<TVector>
        where TVector : unmanaged
        => TLanes.Add(TLanes.Add(TLanes.Multiply(TLanes.Create(0.3), color.Red), TLanes.Multiply(TLanes.Create(0.59), color.Green)), TLanes.Multiply(TLanes.Create(0.11), color.Blue));

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static TVector Smallest<TLanes, TVector>(in Color<TVector> color)
        where TLanes : IDoubleLanes<TVector>
        where TVector : unmanaged
        => TLanes.Min(color.Red, TLanes.Min(color.Green, color.Blue));

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static TVector Largest<TLanes, TVector>(in Color<TVector> color)
        where TLanes : IDoubleLanes<TVector>
        where TVector : unmanaged
        => TLanes.Max(color.Red, TLanes.Max(color.Green, color.Blue));

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static TVector Saturation<TLanes, TVector>(in Color<TVector> color)
        where TLanes : IDoubleLanes<TVector>
        where TVector : unmanaged
        => TLanes.Subtract(Largest<TLanes, TVector>(color), Smallest<TLanes, TVector>(color));

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void SetSaturation<TLanes, TVector>(in Color<TVector> color, TVector saturation, out Color<TVector> result)
        where TLanes : IDoubleLanes<TVector>
        where TVector : unmanaged
    {
        var min = Smallest<TLanes, TVector>(color);
        var max = Largest<TLanes, TVector>(color);
        var range = TLanes.Subtract(max, min);

        // A gray is divided by zero: its components are cleared
        var isColored = TLanes.GreaterThan(max, min);
        result = new(Scale(color.Red), Scale(color.Green), Scale(color.Blue));

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        TVector Scale(TVector component) => TLanes.And(isColored, TLanes.Divide(TLanes.Multiply(TLanes.Subtract(component, min), saturation), range));
    }

    /// <summary>Gives a color a luminosity, then brings its components between 0 and 1, as the scalar code does for colors of this range.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void SetLuminosity<TLanes, TVector>(in Color<TVector> color, TVector luminosity, out Color<TVector> result)
        where TLanes : IDoubleLanes<TVector>
        where TVector : unmanaged
    {
        var zero = TLanes.Create(0);
        var one = TLanes.Create(1);
        var shift = TLanes.Subtract(luminosity, Luminosity<TLanes, TVector>(color));
        var shifted = new Color<TVector>(TLanes.Add(color.Red, shift), TLanes.Add(color.Green, shift), TLanes.Add(color.Blue, shift));

        var l = Luminosity<TLanes, TVector>(shifted);
        var min = Smallest<TLanes, TVector>(shifted);
        var max = Largest<TLanes, TVector>(shifted);
        var isBelow = TLanes.LessThan(min, zero);
        var isAbove = TLanes.GreaterThan(max, one);
        var below = TLanes.Subtract(l, min);
        var above = TLanes.Subtract(max, l);
        var room = TLanes.Subtract(one, l);

        // The rounding alone may leave the luminosity of colors from 0 to 1 a little out of this range
        var isOutside = TLanes.Or(TLanes.LessThan(l, zero), TLanes.GreaterThan(l, one));
        result = new(Correct(shifted.Red), Correct(shifted.Green), Correct(shifted.Blue));

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        TVector Correct(TVector component)
        {
            component = TLanes.Select(isBelow, TLanes.Add(l, TLanes.Divide(TLanes.Multiply(TLanes.Subtract(component, l), l), below)), component);
            component = TLanes.Select(isAbove, TLanes.Add(l, TLanes.Divide(TLanes.Multiply(TLanes.Subtract(component, l), room), above)), component);
            component = TLanes.Select(isOutside, l, component);
            return TLanes.Min(TLanes.Max(component, zero), one);
        }
    }

    /// <summary><c>round(product / 255)</c>, for a product up to 65,407: no quotient is half way, since 255 is odd.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector128<ushort> DivideBy255(Vector128<ushort> product)
    {
        var biased = product + Vector128.Create((ushort)128);
        return (biased + (biased >>> 8)) >>> 8;
    }

    internal readonly struct MultiplyBlend : ISeparableBlend
    {
        public static bool BlendsSamples => true;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static TVector Blend<TLanes, TVector>(TVector s, TVector d)
            where TLanes : IDoubleLanes<TVector>
            where TVector : unmanaged
            => TLanes.Multiply(s, d);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector128<ushort> BlendSamples(Vector128<ushort> s, Vector128<ushort> d) => DivideBy255(s * d);
    }

    internal readonly struct ScreenBlend : ISeparableBlend
    {
        public static bool BlendsSamples => true;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static TVector Blend<TLanes, TVector>(TVector s, TVector d)
            where TLanes : IDoubleLanes<TVector>
            where TVector : unmanaged
            => TLanes.Subtract(TLanes.Add(s, d), TLanes.Multiply(s, d));

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector128<ushort> BlendSamples(Vector128<ushort> s, Vector128<ushort> d) => s + d - DivideBy255(s * d);
    }

    internal readonly struct OverlayBlend : ISeparableBlend
    {
        public static bool BlendsSamples => true;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static TVector Blend<TLanes, TVector>(TVector s, TVector d)
            where TLanes : IDoubleLanes<TVector>
            where TVector : unmanaged
            => HardLightBlend.Blend<TLanes, TVector>(d, s);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector128<ushort> BlendSamples(Vector128<ushort> s, Vector128<ushort> d) => HardLightBlend.BlendSamples(d, s);
    }

    internal readonly struct DarkenBlend : ISeparableBlend
    {
        public static bool BlendsSamples => true;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static TVector Blend<TLanes, TVector>(TVector s, TVector d)
            where TLanes : IDoubleLanes<TVector>
            where TVector : unmanaged
            => TLanes.Min(s, d);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector128<ushort> BlendSamples(Vector128<ushort> s, Vector128<ushort> d) => Vector128.Min(s, d);
    }

    internal readonly struct LightenBlend : ISeparableBlend
    {
        public static bool BlendsSamples => true;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static TVector Blend<TLanes, TVector>(TVector s, TVector d)
            where TLanes : IDoubleLanes<TVector>
            where TVector : unmanaged
            => TLanes.Max(s, d);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector128<ushort> BlendSamples(Vector128<ushort> s, Vector128<ushort> d) => Vector128.Max(s, d);
    }

    internal readonly struct ColorDodgeBlend : ISeparableBlend
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static TVector Blend<TLanes, TVector>(TVector s, TVector d)
            where TLanes : IDoubleLanes<TVector>
            where TVector : unmanaged
        {
            var zero = TLanes.Create(0);
            var one = TLanes.Create(1);
            var result = TLanes.Min(one, TLanes.Divide(d, TLanes.Subtract(one, s)));
            result = TLanes.Select(TLanes.GreaterThanOrEqual(s, one), one, result);
            return TLanes.Select(TLanes.LessThanOrEqual(d, zero), zero, result);
        }
    }

    internal readonly struct ColorBurnBlend : ISeparableBlend
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static TVector Blend<TLanes, TVector>(TVector s, TVector d)
            where TLanes : IDoubleLanes<TVector>
            where TVector : unmanaged
        {
            var zero = TLanes.Create(0);
            var one = TLanes.Create(1);
            var result = TLanes.Subtract(one, TLanes.Min(one, TLanes.Divide(TLanes.Subtract(one, d), s)));
            result = TLanes.Select(TLanes.LessThanOrEqual(s, zero), zero, result);
            return TLanes.Select(TLanes.GreaterThanOrEqual(d, one), one, result);
        }
    }

    internal readonly struct HardLightBlend : ISeparableBlend
    {
        public static bool BlendsSamples => true;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static TVector Blend<TLanes, TVector>(TVector s, TVector d)
            where TLanes : IDoubleLanes<TVector>
            where TVector : unmanaged
        {
            var two = TLanes.Create(2);
            var doubled = TLanes.Multiply(two, s);
            var low = TLanes.Multiply(TLanes.Multiply(d, two), s);
            var shifted = TLanes.Subtract(doubled, TLanes.Create(1));
            var high = TLanes.Subtract(TLanes.Add(shifted, d), TLanes.Multiply(shifted, d));
            return TLanes.Select(TLanes.LessThanOrEqual(s, TLanes.Create(0.5)), low, high);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector128<ushort> BlendSamples(Vector128<ushort> s, Vector128<ushort> d)
        {
            // The branch that is not selected may overflow
            var max = Vector128.Create((ushort)byte.MaxValue);
            var low = DivideBy255((s * d) << 1);
            var high = max - DivideBy255(((max - s) * (max - d)) << 1);
            return Vector128.ConditionalSelect(Vector128.LessThanOrEqual(s, Vector128.Create((ushort)127)), low, high);
        }
    }

    internal readonly struct SoftLightBlend : ISeparableBlend
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static TVector Blend<TLanes, TVector>(TVector s, TVector d)
            where TLanes : IDoubleLanes<TVector>
            where TVector : unmanaged
        {
            var one = TLanes.Create(1);
            var doubled = TLanes.Multiply(TLanes.Create(2), s);
            var low = TLanes.Subtract(d, TLanes.Multiply(TLanes.Multiply(TLanes.Subtract(one, doubled), d), TLanes.Subtract(one, d)));
            var polynomial = TLanes.Multiply(TLanes.Add(TLanes.Multiply(TLanes.Subtract(TLanes.Multiply(TLanes.Create(16), d), TLanes.Create(12)), d), TLanes.Create(4)), d);
            var g = TLanes.Select(TLanes.LessThanOrEqual(d, TLanes.Create(0.25)), polynomial, TLanes.Sqrt(d));
            var high = TLanes.Add(d, TLanes.Multiply(TLanes.Subtract(doubled, one), TLanes.Subtract(g, d)));
            return TLanes.Select(TLanes.LessThanOrEqual(s, TLanes.Create(0.5)), low, high);
        }
    }

    internal readonly struct DifferenceBlend : ISeparableBlend
    {
        public static bool BlendsSamples => true;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static TVector Blend<TLanes, TVector>(TVector s, TVector d)
            where TLanes : IDoubleLanes<TVector>
            where TVector : unmanaged
            => TLanes.Abs(TLanes.Subtract(d, s));

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector128<ushort> BlendSamples(Vector128<ushort> s, Vector128<ushort> d) => Vector128.Max(s, d) - Vector128.Min(s, d);
    }

    internal readonly struct ExclusionBlend : ISeparableBlend
    {
        public static bool BlendsSamples => true;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static TVector Blend<TLanes, TVector>(TVector s, TVector d)
            where TLanes : IDoubleLanes<TVector>
            where TVector : unmanaged
            => TLanes.Subtract(TLanes.Add(s, d), TLanes.Multiply(TLanes.Multiply(TLanes.Create(2), s), d));

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Vector128<ushort> BlendSamples(Vector128<ushort> s, Vector128<ushort> d)
        {
            // 2 s d does not fit 16 bits for the light backdrops: s + d - 2 s d / M is also d - s + 2 s (M - d) / M
            var low = s + d - DivideBy255((s * d) << 1);
            var high = d - s + DivideBy255((s * (Vector128.Create((ushort)byte.MaxValue) - d)) << 1);
            return Vector128.ConditionalSelect(Vector128.LessThanOrEqual(d, Vector128.Create((ushort)127)), low, high);
        }
    }
}
