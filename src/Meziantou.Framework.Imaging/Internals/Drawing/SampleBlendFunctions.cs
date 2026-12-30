using System.Runtime.CompilerServices;

namespace Meziantou.Framework.Imaging.Internals;

/// <summary>
/// The blend modes on 8-bit samples over opaque pixels: the samples of <see cref="BlendFunctions"/>, rounded to the nearest
/// (halves upward) as the drawing kernels round them, without double precision.
/// </summary>
/// <remarks>
/// <para>
/// <b>Separable modes.</b> A mode has 65,536 pairs of samples: the tests compare them all with <see cref="BlendFunctions"/>.
/// </para>
/// <para>
/// <b>Modes that take a whole color.</b> With <c>s</c> the color that gives the hue, from 0 to 255, <c>m</c> its smallest
/// component, <c>R</c> its saturation (its largest component minus <c>m</c>), <c>a = s - m</c>,
/// <c>A = 30 a.r + 59 a.g + 11 a.b</c>, <c>S</c> the saturation to give, and <c>L = 30 r + 59 g + 11 b</c> of the color that
/// gives the luminosity (from 0 to 25500), each component is a fraction of whole numbers:
/// </para>
/// <list type="bullet">
/// <item><description><c>(100 a S + L R - A S) / (100 R)</c> when the color is in the range;</description></item>
/// <item><description><c>L a / A</c> when a component is below 0: the clip toward the luminosity simplifies;</description></item>
/// <item><description><c>255 - (25500 - L) (R - a) / (100 R - A)</c> when a component is above 255.</description></item>
/// </list>
/// <para>
/// A color has at most one side out of the range, since its saturation is at most 255. When the saturation is kept,
/// <c>S = R</c> simplifies too. A gray has <c>R = 0</c>: it gives <c>L / 100</c>, what the first formula gives with 1 for
/// <c>R</c>.
/// </para>
/// <para>
/// The terms are whole numbers below 2^24, exact in single precision, and only the division rounds. The denominators are at
/// most 25500: a quotient is a half exactly, which single precision holds, or at least 1/51000 away from one, more than the
/// 2^-16 between two numbers below 256. The rounded quotient is then on the same side of the half. The double-precision
/// code finds the same samples: its errors are far below 2^-20, which it adds so that the halves go upward, and 1/51000.
/// </para>
/// </remarks>
internal static class SampleBlendFunctions
{
    /// <summary>A blend mode on the pixels of two vectors of samples. The fourth sample of the results is unspecified.</summary>
    internal interface ISampleBlend
    {
        /// <summary>Gets a value indicating whether the red, green and blue components play different roles.</summary>
        static abstract bool DependsOnComponentOrder { get; }

        static abstract void Blend<TLanes, TWords, TFloats>(TWords s0, TWords s1, TWords d0, TWords d1, bool swapsComponents, out TWords b0, out TWords b1)
            where TLanes : ISampleLanes<TWords, TFloats>
            where TWords : unmanaged
            where TFloats : unmanaged;
    }

    /// <summary>A separable blend mode computed on 16-bit integers.</summary>
    internal interface IWordBlend
    {
        static abstract TWords Blend<TLanes, TWords, TFloats>(TWords s, TWords d)
            where TLanes : ISampleLanes<TWords, TFloats>
            where TWords : unmanaged
            where TFloats : unmanaged;
    }

    /// <summary>A separable blend mode computed in single precision: the integer part of the result is the blended sample.</summary>
    internal interface IComponentBlend
    {
        static abstract TFloats Blend<TLanes, TWords, TFloats>(TFloats s, TFloats d)
            where TLanes : ISampleLanes<TWords, TFloats>
            where TWords : unmanaged
            where TFloats : unmanaged;
    }

    /// <summary>The components of the colors of several pixels, one vector per component.</summary>
    private readonly struct Color<TFloats>(TFloats red, TFloats green, TFloats blue)
        where TFloats : unmanaged
    {
        public readonly TFloats Red = red;
        public readonly TFloats Green = green;
        public readonly TFloats Blue = blue;
    }

    internal readonly struct WordSampleBlend<TBlend> : ISampleBlend
        where TBlend : IWordBlend
    {
        public static bool DependsOnComponentOrder => false;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void Blend<TLanes, TWords, TFloats>(TWords s0, TWords s1, TWords d0, TWords d1, bool swapsComponents, out TWords b0, out TWords b1)
            where TLanes : ISampleLanes<TWords, TFloats>
            where TWords : unmanaged
            where TFloats : unmanaged
        {
            b0 = TBlend.Blend<TLanes, TWords, TFloats>(s0, d0);
            b1 = TBlend.Blend<TLanes, TWords, TFloats>(s1, d1);
        }
    }

    internal readonly struct ComponentSampleBlend<TBlend> : ISampleBlend
        where TBlend : IComponentBlend
    {
        public static bool DependsOnComponentOrder => false;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void Blend<TLanes, TWords, TFloats>(TWords s0, TWords s1, TWords d0, TWords d1, bool swapsComponents, out TWords b0, out TWords b1)
            where TLanes : ISampleLanes<TWords, TFloats>
            where TWords : unmanaged
            where TFloats : unmanaged
        {
            TLanes.SplitColors(s0, s1, out var sourceRed, out var sourceGreen, out var sourceBlue);
            TLanes.SplitColors(d0, d1, out var red, out var green, out var blue);
            TLanes.JoinColors(
                TBlend.Blend<TLanes, TWords, TFloats>(sourceRed, red),
                TBlend.Blend<TLanes, TWords, TFloats>(sourceGreen, green),
                TBlend.Blend<TLanes, TWords, TFloats>(sourceBlue, blue),
                out b0,
                out b1);
        }
    }

    /// <summary><c>round(product / 255)</c>, for a product up to 65,407: no quotient is half way, since 255 is odd.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static TWords DivideBy255<TLanes, TWords, TFloats>(TWords product)
        where TLanes : ISampleLanes<TWords, TFloats>
        where TWords : unmanaged
        where TFloats : unmanaged
    {
        var biased = TLanes.Add(product, TLanes.CreateWords(128));
        return TLanes.ShiftRight8(TLanes.Add(biased, TLanes.ShiftRight8(biased)));
    }

    /// <summary><c>round(2 x y / 255)</c>, when the double of the product is at most 65,407.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static TWords DoubleProduct<TLanes, TWords, TFloats>(TWords x, TWords y)
        where TLanes : ISampleLanes<TWords, TFloats>
        where TWords : unmanaged
        where TFloats : unmanaged
    {
        var product = TLanes.Multiply(x, y);
        return DivideBy255<TLanes, TWords, TFloats>(TLanes.Add(product, product));
    }

    internal readonly struct MultiplyBlend : IWordBlend
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static TWords Blend<TLanes, TWords, TFloats>(TWords s, TWords d)
            where TLanes : ISampleLanes<TWords, TFloats>
            where TWords : unmanaged
            where TFloats : unmanaged
            => DivideBy255<TLanes, TWords, TFloats>(TLanes.Multiply(s, d));
    }

    internal readonly struct ScreenBlend : IWordBlend
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static TWords Blend<TLanes, TWords, TFloats>(TWords s, TWords d)
            where TLanes : ISampleLanes<TWords, TFloats>
            where TWords : unmanaged
            where TFloats : unmanaged
            => TLanes.Subtract(TLanes.Add(s, d), DivideBy255<TLanes, TWords, TFloats>(TLanes.Multiply(s, d)));
    }

    internal readonly struct OverlayBlend : IWordBlend
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static TWords Blend<TLanes, TWords, TFloats>(TWords s, TWords d)
            where TLanes : ISampleLanes<TWords, TFloats>
            where TWords : unmanaged
            where TFloats : unmanaged
            => HardLightBlend.Blend<TLanes, TWords, TFloats>(d, s);
    }

    internal readonly struct DarkenBlend : IWordBlend
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static TWords Blend<TLanes, TWords, TFloats>(TWords s, TWords d)
            where TLanes : ISampleLanes<TWords, TFloats>
            where TWords : unmanaged
            where TFloats : unmanaged
            => TLanes.Min(s, d);
    }

    internal readonly struct LightenBlend : IWordBlend
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static TWords Blend<TLanes, TWords, TFloats>(TWords s, TWords d)
            where TLanes : ISampleLanes<TWords, TFloats>
            where TWords : unmanaged
            where TFloats : unmanaged
            => TLanes.Max(s, d);
    }

    internal readonly struct HardLightBlend : IWordBlend
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static TWords Blend<TLanes, TWords, TFloats>(TWords s, TWords d)
            where TLanes : ISampleLanes<TWords, TFloats>
            where TWords : unmanaged
            where TFloats : unmanaged
        {
            // The branch that is not selected may overflow
            var max = TLanes.CreateWords(byte.MaxValue);
            var low = DoubleProduct<TLanes, TWords, TFloats>(s, d);
            var high = TLanes.Subtract(max, DoubleProduct<TLanes, TWords, TFloats>(TLanes.Subtract(max, s), TLanes.Subtract(max, d)));
            return TLanes.Select(TLanes.LessThanOrEqual(s, TLanes.CreateWords(127)), low, high);
        }
    }

    internal readonly struct DifferenceBlend : IWordBlend
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static TWords Blend<TLanes, TWords, TFloats>(TWords s, TWords d)
            where TLanes : ISampleLanes<TWords, TFloats>
            where TWords : unmanaged
            where TFloats : unmanaged
            => TLanes.Subtract(TLanes.Max(s, d), TLanes.Min(s, d));
    }

    internal readonly struct ExclusionBlend : IWordBlend
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static TWords Blend<TLanes, TWords, TFloats>(TWords s, TWords d)
            where TLanes : ISampleLanes<TWords, TFloats>
            where TWords : unmanaged
            where TFloats : unmanaged
        {
            // 2 s d does not fit 16 bits for the light backdrops: s + d - 2 s d / M is also d - s + 2 s (M - d) / M
            var low = TLanes.Subtract(TLanes.Add(s, d), DoubleProduct<TLanes, TWords, TFloats>(s, d));
            var high = TLanes.Add(TLanes.Subtract(d, s), DoubleProduct<TLanes, TWords, TFloats>(s, TLanes.Subtract(TLanes.CreateWords(byte.MaxValue), d)));
            return TLanes.Select(TLanes.LessThanOrEqual(d, TLanes.CreateWords(127)), low, high);
        }
    }

    internal readonly struct ColorDodgeBlend : IComponentBlend
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static TFloats Blend<TLanes, TWords, TFloats>(TFloats s, TFloats d)
            where TLanes : ISampleLanes<TWords, TFloats>
            where TWords : unmanaged
            where TFloats : unmanaged
        {
            // 255 d / (255 - s), at most 255: a source of 255 is divided by 1, which leaves a backdrop of 0 as it is
            var max = TLanes.CreateFloats(byte.MaxValue);
            var quotient = TLanes.Divide(TLanes.Multiply(d, max), TLanes.Max(TLanes.Subtract(max, s), TLanes.CreateFloats(1)));
            return TLanes.Add(TLanes.Min(quotient, max), TLanes.CreateFloats(0.5f));
        }
    }

    internal readonly struct ColorBurnBlend : IComponentBlend
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static TFloats Blend<TLanes, TWords, TFloats>(TFloats s, TFloats d)
            where TLanes : ISampleLanes<TWords, TFloats>
            where TWords : unmanaged
            where TFloats : unmanaged
        {
            // 255 - 255 (255 - d) / s, at least 0: a source of 0 is divided by 1, which leaves a backdrop of 255 as it is
            var max = TLanes.CreateFloats(byte.MaxValue);
            var quotient = TLanes.Divide(TLanes.Multiply(TLanes.Subtract(max, d), max), TLanes.Max(s, TLanes.CreateFloats(1)));
            return TLanes.Subtract(TLanes.CreateFloats(255.5f), TLanes.Min(quotient, max));
        }
    }

    internal readonly struct SoftLightBlend : IComponentBlend
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static TFloats Blend<TLanes, TWords, TFloats>(TFloats s, TFloats d)
            where TLanes : ISampleLanes<TWords, TFloats>
            where TWords : unmanaged
            where TFloats : unmanaged
        {
            // d + (2 s - 255) h, h being d (255 - d) / 255^2 for the dark sources and (g(d) - d) / 255 for the others
            var max = TLanes.CreateFloats(byte.MaxValue);
            var inverse = TLanes.CreateFloats(1f / 255);
            var x = TLanes.Multiply(d, inverse);
            var polynomial = TLanes.Multiply(TLanes.Add(TLanes.Multiply(TLanes.Subtract(TLanes.Multiply(TLanes.CreateFloats(16), x), TLanes.CreateFloats(12)), x), TLanes.CreateFloats(4)), d);
            var g = TLanes.Select(TLanes.LessThan(d, TLanes.CreateFloats(64)), polynomial, TLanes.Sqrt(TLanes.Multiply(d, max)));
            var low = TLanes.Multiply(TLanes.Multiply(d, TLanes.Subtract(max, d)), TLanes.CreateFloats(1f / 65025));

            // One result of the light sources is 3e-6 below a half, which single precision rounds to the half: one millionth
            // less keeps it below, and none of the results above a half is that close
            var high = TLanes.Multiply(TLanes.Subtract(g, d), TLanes.CreateFloats(0.999999f / 255));
            var h = TLanes.Select(TLanes.LessThan(s, TLanes.CreateFloats(128)), low, high);
            return TLanes.Add(TLanes.Add(d, TLanes.Multiply(TLanes.Subtract(TLanes.Add(s, s), max), h)), TLanes.CreateFloats(0.5f));
        }
    }

    /// <summary>The hue of the source, with the saturation and the luminosity of the backdrop.</summary>
    internal readonly struct HueBlend : ISampleBlend
    {
        public static bool DependsOnComponentOrder => true;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void Blend<TLanes, TWords, TFloats>(TWords s0, TWords s1, TWords d0, TWords d1, bool swapsComponents, out TWords b0, out TWords b1)
            where TLanes : ISampleLanes<TWords, TFloats>
            where TWords : unmanaged
            where TFloats : unmanaged
        {
            ReadColor<TLanes, TWords, TFloats>(s0, s1, swapsComponents, out var s);
            ReadColor<TLanes, TWords, TFloats>(d0, d1, swapsComponents, out var d);
            BlendWithSaturation<TLanes, TWords, TFloats>(s, Saturation<TLanes, TWords, TFloats>(d), Luminosity<TLanes, TWords, TFloats>(d), swapsComponents, out b0, out b1);
        }
    }

    /// <summary>The saturation of the source, with the hue and the luminosity of the backdrop.</summary>
    internal readonly struct SaturationBlend : ISampleBlend
    {
        public static bool DependsOnComponentOrder => true;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void Blend<TLanes, TWords, TFloats>(TWords s0, TWords s1, TWords d0, TWords d1, bool swapsComponents, out TWords b0, out TWords b1)
            where TLanes : ISampleLanes<TWords, TFloats>
            where TWords : unmanaged
            where TFloats : unmanaged
        {
            ReadColor<TLanes, TWords, TFloats>(s0, s1, swapsComponents, out var s);
            ReadColor<TLanes, TWords, TFloats>(d0, d1, swapsComponents, out var d);
            BlendWithSaturation<TLanes, TWords, TFloats>(d, Saturation<TLanes, TWords, TFloats>(s), Luminosity<TLanes, TWords, TFloats>(d), swapsComponents, out b0, out b1);
        }
    }

    /// <summary>The hue and the saturation of the source, with the luminosity of the backdrop.</summary>
    internal readonly struct ColorBlend : ISampleBlend
    {
        public static bool DependsOnComponentOrder => true;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void Blend<TLanes, TWords, TFloats>(TWords s0, TWords s1, TWords d0, TWords d1, bool swapsComponents, out TWords b0, out TWords b1)
            where TLanes : ISampleLanes<TWords, TFloats>
            where TWords : unmanaged
            where TFloats : unmanaged
        {
            ReadColor<TLanes, TWords, TFloats>(s0, s1, swapsComponents, out var s);
            ReadColor<TLanes, TWords, TFloats>(d0, d1, swapsComponents, out var d);
            BlendWithLuminosity<TLanes, TWords, TFloats>(s, Luminosity<TLanes, TWords, TFloats>(d), swapsComponents, out b0, out b1);
        }
    }

    /// <summary>The luminosity of the source, with the hue and the saturation of the backdrop.</summary>
    internal readonly struct LuminosityBlend : ISampleBlend
    {
        public static bool DependsOnComponentOrder => true;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void Blend<TLanes, TWords, TFloats>(TWords s0, TWords s1, TWords d0, TWords d1, bool swapsComponents, out TWords b0, out TWords b1)
            where TLanes : ISampleLanes<TWords, TFloats>
            where TWords : unmanaged
            where TFloats : unmanaged
        {
            ReadColor<TLanes, TWords, TFloats>(s0, s1, swapsComponents, out var s);
            ReadColor<TLanes, TWords, TFloats>(d0, d1, swapsComponents, out var d);
            BlendWithLuminosity<TLanes, TWords, TFloats>(d, Luminosity<TLanes, TWords, TFloats>(s), swapsComponents, out b0, out b1);
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void ReadColor<TLanes, TWords, TFloats>(TWords low, TWords high, bool swapsComponents, out Color<TFloats> color)
        where TLanes : ISampleLanes<TWords, TFloats>
        where TWords : unmanaged
        where TFloats : unmanaged
    {
        TLanes.SplitColors(low, high, out var c0, out var c1, out var c2);
        color = swapsComponents ? new(c2, c1, c0) : new(c0, c1, c2);
    }

    /// <summary><c>30 r + 59 g + 11 b</c>.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static TFloats Luminosity<TLanes, TWords, TFloats>(in Color<TFloats> color)
        where TLanes : ISampleLanes<TWords, TFloats>
        where TWords : unmanaged
        where TFloats : unmanaged
        => TLanes.Add(TLanes.Add(TLanes.Multiply(TLanes.CreateFloats(30), color.Red), TLanes.Multiply(TLanes.CreateFloats(59), color.Green)), TLanes.Multiply(TLanes.CreateFloats(11), color.Blue));

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static TFloats Smallest<TLanes, TWords, TFloats>(in Color<TFloats> color)
        where TLanes : ISampleLanes<TWords, TFloats>
        where TWords : unmanaged
        where TFloats : unmanaged
        => TLanes.Min(color.Red, TLanes.Min(color.Green, color.Blue));

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static TFloats Largest<TLanes, TWords, TFloats>(in Color<TFloats> color)
        where TLanes : ISampleLanes<TWords, TFloats>
        where TWords : unmanaged
        where TFloats : unmanaged
        => TLanes.Max(color.Red, TLanes.Max(color.Green, color.Blue));

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static TFloats Saturation<TLanes, TWords, TFloats>(in Color<TFloats> color)
        where TLanes : ISampleLanes<TWords, TFloats>
        where TWords : unmanaged
        where TFloats : unmanaged
        => TLanes.Subtract(Largest<TLanes, TWords, TFloats>(color), Smallest<TLanes, TWords, TFloats>(color));

    /// <summary>Gives a color a saturation <c>S</c> and a luminosity <c>L</c>.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void BlendWithSaturation<TLanes, TWords, TFloats>(in Color<TFloats> color, TFloats saturation, TFloats luminosity, bool swapsComponents, out TWords b0, out TWords b1)
        where TLanes : ISampleLanes<TWords, TFloats>
        where TWords : unmanaged
        where TFloats : unmanaged
    {
        SubtractSmallest<TLanes, TWords, TFloats>(color, out var a, out var range, out var sum);
        var hundred = TLanes.CreateFloats(100);

        // Everything multiplied by R, or by 1 for a gray
        var scale = TLanes.Max(range, TLanes.CreateFloats(1));
        var shift = TLanes.Subtract(TLanes.Multiply(luminosity, scale), TLanes.Multiply(sum, saturation));
        var top = TLanes.Add(shift, TLanes.Multiply(TLanes.Multiply(hundred, range), saturation));
        Divide<TLanes, TWords, TFloats>(a, range, sum, luminosity, TLanes.Multiply(hundred, saturation), shift, TLanes.Multiply(hundred, scale), top, TLanes.Multiply(TLanes.CreateFloats(25500), scale), swapsComponents, out b0, out b1);
    }

    /// <summary>Gives a color a luminosity <c>L</c>, and keeps its saturation.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void BlendWithLuminosity<TLanes, TWords, TFloats>(in Color<TFloats> color, TFloats luminosity, bool swapsComponents, out TWords b0, out TWords b1)
        where TLanes : ISampleLanes<TWords, TFloats>
        where TWords : unmanaged
        where TFloats : unmanaged
    {
        SubtractSmallest<TLanes, TWords, TFloats>(color, out var a, out var range, out var sum);
        var hundred = TLanes.CreateFloats(100);
        var shift = TLanes.Subtract(luminosity, sum);
        var top = TLanes.Add(shift, TLanes.Multiply(hundred, range));
        Divide<TLanes, TWords, TFloats>(a, range, sum, luminosity, hundred, shift, hundred, top, TLanes.CreateFloats(25500), swapsComponents, out b0, out b1);
    }

    /// <summary>Computes <c>a</c>, <c>R</c> and <c>A</c>.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void SubtractSmallest<TLanes, TWords, TFloats>(in Color<TFloats> color, out Color<TFloats> a, out TFloats range, out TFloats sum)
        where TLanes : ISampleLanes<TWords, TFloats>
        where TWords : unmanaged
        where TFloats : unmanaged
    {
        var smallest = Smallest<TLanes, TWords, TFloats>(color);
        a = new(TLanes.Subtract(color.Red, smallest), TLanes.Subtract(color.Green, smallest), TLanes.Subtract(color.Blue, smallest));
        range = Largest<TLanes, TWords, TFloats>(a);
        sum = Luminosity<TLanes, TWords, TFloats>(a);
    }

    /// <summary>
    /// The samples <c>(a factor + shift) / denominator</c> of a color in the range, or those of its clip: the fractions of the
    /// contract, written with the same factor, shift and denominator for the three components.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void Divide<TLanes, TWords, TFloats>(in Color<TFloats> a, TFloats range, TFloats sum, TFloats luminosity, TFloats factor, TFloats shift, TFloats denominator, TFloats top, TFloats limit, bool swapsComponents, out TWords b0, out TWords b1)
        where TLanes : ISampleLanes<TWords, TFloats>
        where TWords : unmanaged
        where TFloats : unmanaged
    {
        var isBelow = TLanes.LessThan(shift, TLanes.CreateFloats(0));
        var isAbove = TLanes.LessThan(limit, top);

        // 255 - (25500 - L) (R - a) / D is (a (25500 - L) + 255 D - (25500 - L) R) / D
        var room = TLanes.Subtract(TLanes.CreateFloats(25500), luminosity);
        var aboveDenominator = TLanes.Subtract(TLanes.Multiply(TLanes.CreateFloats(100), range), sum);
        var aboveShift = TLanes.Subtract(TLanes.Multiply(TLanes.CreateFloats(255), aboveDenominator), TLanes.Multiply(room, range));
        factor = TLanes.Select(isBelow, luminosity, TLanes.Select(isAbove, room, factor));
        shift = TLanes.Select(isBelow, TLanes.CreateFloats(0), TLanes.Select(isAbove, aboveShift, shift));
        denominator = TLanes.Select(isBelow, sum, TLanes.Select(isAbove, aboveDenominator, denominator));

        var red = Round(a.Red);
        var green = Round(a.Green);
        var blue = Round(a.Blue);
        TLanes.JoinColors(swapsComponents ? blue : red, green, swapsComponents ? red : blue, out b0, out b1);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        TFloats Round(TFloats component) => TLanes.Add(TLanes.Divide(TLanes.Add(TLanes.Multiply(component, factor), shift), denominator), TLanes.CreateFloats(0.5f));
    }
}
