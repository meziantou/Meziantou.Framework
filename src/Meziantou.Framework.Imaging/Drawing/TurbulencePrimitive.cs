using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using Meziantou.Framework.Imaging.Internals;

namespace Meziantou.Framework.Imaging.Drawing;

/// <summary>A primitive that fills its subregion with Perlin noise: <c>feTurbulence</c> of SVG.</summary>
/// <remarks>
/// <para>
/// The noise is the one of the reference code of "Filter Effects Module Level 1", transcribed: the same random numbers
/// from the seed, the same lattice, the same gradients, the same octaves, with a separate noise for the red, the green,
/// the blue and the alpha. A pixel takes the noise at the point of the drawing of its top left corner. The values are
/// straight colors, clamped to the range from 0 to 1, in the colors of the primitive (linear light by default).
/// </para>
/// <para>
/// With <see cref="StitchTiles"/>, the frequencies are adjusted so that the noise repeats with the size of the subregion
/// (its <see cref="FilterPrimitive.Subregion"/>, or the region of the filter), and the lattice wraps there. The noise only
/// involves additions, multiplications, divisions and square roots: it is the same on every platform. At most 32
/// octaves are computed: the others add less than 2^-32.
/// </para>
/// </remarks>
public sealed class TurbulencePrimitive : FilterPrimitive
{
    private const int LatticeSize = 0x100;
    private const int LatticeMask = 0xff;
    private const int PerlinOffset = 0x1000;
    private const int MaxOctaves = 32;
    private const long RandomModulus = 2147483647;
    private const long RandomMultiplier = 16807;
    private const long RandomQuotient = 127773;
    private const long RandomRemainder = 2836;

    // The number of values of a component of the gradients: four channels at each point of the lattice
    private const int GradientPlane = 4 * (LatticeSize + LatticeSize + 2);

    private readonly int[] _lattice = new int[LatticeSize + LatticeSize + 2];
    private readonly double[] _gradients = new double[4 * (LatticeSize + LatticeSize + 2) * 2];

    /// <summary>Initializes a new instance of the <see cref="TurbulencePrimitive"/> class.</summary>
    /// <param name="type">The noise.</param>
    /// <param name="baseFrequencyX">The frequency of the first octave along x, in cycles per unit of the drawing: <c>baseFrequency</c>.</param>
    /// <param name="baseFrequencyY">The frequency of the first octave along y.</param>
    /// <param name="octaves">The number of octaves: <c>numOctaves</c>. Must be zero or positive.</param>
    /// <param name="seed">The seed of the random numbers: <c>seed</c>, truncated to an integer.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="type"/> is not defined, a frequency is negative or not a finite number, or <paramref name="octaves"/> is negative.</exception>
    public TurbulencePrimitive(FilterTurbulenceType type, double baseFrequencyX, double baseFrequencyY, int octaves, int seed)
    {
        if (!Enum.IsDefined(type))
            throw new ArgumentOutOfRangeException(nameof(type), type, "The type is not valid.");

        if (!(baseFrequencyX >= 0 && double.IsFinite(baseFrequencyX)))
            throw new ArgumentOutOfRangeException(nameof(baseFrequencyX), baseFrequencyX, "The frequency must be a finite number, zero or positive.");

        if (!(baseFrequencyY >= 0 && double.IsFinite(baseFrequencyY)))
            throw new ArgumentOutOfRangeException(nameof(baseFrequencyY), baseFrequencyY, "The frequency must be a finite number, zero or positive.");

        ArgumentOutOfRangeException.ThrowIfNegative(octaves);
        Type = type;
        BaseFrequencyX = baseFrequencyX;
        BaseFrequencyY = baseFrequencyY;
        Octaves = octaves;
        Seed = seed;
        Initialize(seed);
    }

    /// <summary>Gets the noise.</summary>
    public FilterTurbulenceType Type { get; }

    /// <summary>Gets the frequency of the first octave along x.</summary>
    public double BaseFrequencyX { get; }

    /// <summary>Gets the frequency of the first octave along y.</summary>
    public double BaseFrequencyY { get; }

    /// <summary>Gets the number of octaves.</summary>
    public int Octaves { get; }

    /// <summary>Gets the seed of the random numbers.</summary>
    public int Seed { get; }

    /// <summary>Gets a value indicating whether the noise repeats with the size of the subregion: <c>stitchTiles="stitch"</c>.</summary>
    public bool StitchTiles { get; init; }

    internal override int InputCount => 0;

    internal override FilterInput GetInput(int index) => throw new ArgumentOutOfRangeException(nameof(index));

    internal override FilterLocality GetLocality(ReadOnlySpan<FilterLocality> inputs, bool isAfterReach) => FilterLocality.Pointwise;

    internal override void Evaluate(FilterGraphContext context, FilterSurface result, Rectangle subregion)
    {
        var frequencyX = BaseFrequencyX;
        var frequencyY = BaseFrequencyY;
        var stitch = default(Stitch);
        var isStitching = false;
        if (StitchTiles)
        {
            // The frequencies whose number of cycles across the tile is whole, the nearer in ratio
            var tile = Subregion ?? context.RegionRectangle;
            if (frequencyX != 0)
            {
                var low = Math.Floor(tile.Width * frequencyX) / tile.Width;
                var high = Math.Ceiling(tile.Width * frequencyX) / tile.Width;
                frequencyX = frequencyX / low < high / frequencyX ? low : high;
            }

            if (frequencyY != 0)
            {
                var low = Math.Floor(tile.Height * frequencyY) / tile.Height;
                var high = Math.Ceiling(tile.Height * frequencyY) / tile.Height;
                frequencyY = frequencyY / low < high / frequencyY ? low : high;
            }

            isStitching = true;
            stitch.Width = (long)((tile.Width * frequencyX) + 0.5);
            stitch.WrapX = (long)((tile.X * frequencyX) + PerlinOffset + stitch.Width);
            stitch.Height = (long)((tile.Height * frequencyY) + 0.5);
            stitch.WrapY = (long)((tile.Y * frequencyY) + PerlinOffset + stitch.Height);
        }

        var octaves = Math.Min(Octaves, MaxOctaves);
        var isFractal = Type == FilterTurbulenceType.FractalNoise;
        var processor = context.Processor;
        var pass = new Pass(this, processor, result, subregion, frequencyX, frequencyY, octaves, isFractal, isStitching, stitch);
        if (Vector256.IsHardwareAccelerated && !Resampler.TestForceScalar)
        {
            processor.ForRows(subregion, pass, static (pass, top, bottom) => pass.Primitive.EvaluateVectorRows(pass, top, bottom));
            return;
        }

        processor.ForRows(subregion, pass, static (pass, top, bottom) => pass.Primitive.EvaluateRows(pass, top, bottom));
    }

    private void EvaluateRows(in Pass pass, int top, int bottom)
    {
        var (_, processor, result, subregion, frequencyX, frequencyY, octaves, isFractal, isStitching, stitch) = pass;
        var values = result.Values;
        Span<double> color = stackalloc double[4];
        Span<double> sums = stackalloc double[4];
        for (var y = top; y < bottom; y++)
        {
            processor.CancellationToken.ThrowIfCancellationRequested();
            for (var x = subregion.Left; x < subregion.Right; x++)
            {
                var (pointX, pointY) = processor.ToDrawing(x, y);
                GetTurbulence(pointX * frequencyX, pointY * frequencyY, octaves, isFractal, isStitching, stitch, sums);
                for (var channel = 0; channel < 4; channel++)
                {
                    var sum = sums[channel];
                    var value = isFractal ? (sum + 1) / 2 : sum;

                    // Written so that a value that is not a number is zero
                    color[channel] = value > 0 ? (value < 1 ? value : 1) : 0;
                }

                var offset = result.IndexOf(x, y);
                values[offset] = (float)(color[0] * color[3]);
                values[offset + 1] = (float)(color[1] * color[3]);
                values[offset + 2] = (float)(color[2] * color[3]);
                values[offset + 3] = (float)color[3];
            }
        }
    }

    /// <summary>
    /// The pixels of <see cref="EvaluateRows"/>, the four channels of a pixel in the lanes of a vector: the same operations in
    /// the same order on each channel.
    /// </summary>
    private void EvaluateVectorRows(in Pass pass, int top, int bottom)
    {
        var (_, processor, result, subregion, frequencyX, frequencyY, octaves, isFractal, isStitching, stitch) = pass;
        var values = result.Values;
        var zero = Vector256<double>.Zero;
        var one = Vector256.Create(1.0);
        var two = Vector256.Create(2.0);
        for (var y = top; y < bottom; y++)
        {
            processor.CancellationToken.ThrowIfCancellationRequested();
            for (var x = subregion.Left; x < subregion.Right; x++)
            {
                var (pointX, pointY) = processor.ToDrawing(x, y);
                var sum = GetTurbulenceVector(pointX * frequencyX, pointY * frequencyY, octaves, isFractal, isStitching, stitch);
                var value = isFractal ? (sum + one) / two : sum;

                // Written so that a value that is not a number is zero
                var color = Vector256.ConditionalSelect(Vector256.GreaterThan(value, zero), Vector256.ConditionalSelect(Vector256.LessThan(value, one), value, one), zero);

                // The colors times the alpha, and the alpha times one: itself
                var alpha = color.GetElement(3);
                var premultiplied = color * Vector256.Create(alpha, alpha, alpha, 1.0);
                Vector256.Narrow(premultiplied, premultiplied).GetLower().CopyTo(values[result.IndexOf(x, y)..]);
            }
        }
    }

    /// <summary>What the rows of a result are computed from.</summary>
    [StructLayout(LayoutKind.Auto)]
    private readonly record struct Pass(TurbulencePrimitive Primitive, FilterProcessor Processor, FilterSurface Result, Rectangle Subregion, double FrequencyX, double FrequencyY, int Octaves, bool IsFractal, bool IsStitching, Stitch Stitch);

    /// <summary>The random numbers of the reference code: a Park and Miller generator, by the method of Schrage.</summary>
    private static long NextRandom(long seed)
    {
        var result = (RandomMultiplier * (seed % RandomQuotient)) - (RandomRemainder * (seed / RandomQuotient));
        if (result <= 0)
        {
            result += RandomModulus;
        }

        return result;
    }

    private static double SCurve(double t) => t * t * (3 - (2 * t));

    private static double Lerp(double t, double a, double b) => a + (t * (b - a));

    /// <summary>Builds the lattice and the gradients of the four channels from the seed: <c>init</c> of the reference code.</summary>
    private void Initialize(long seed)
    {
        if (seed <= 0)
        {
            seed = -(seed % (RandomModulus - 1)) + 1;
        }

        if (seed > RandomModulus - 1)
        {
            seed = RandomModulus - 1;
        }

        int i;
        for (var k = 0; k < 4; k++)
        {
            for (i = 0; i < LatticeSize; i++)
            {
                _lattice[i] = i;
                for (var j = 0; j < 2; j++)
                {
                    seed = NextRandom(seed);
                    _gradients[GradientIndex(k, i, j)] = (double)((seed % (LatticeSize + LatticeSize)) - LatticeSize) / LatticeSize;
                }

                var x = _gradients[GradientIndex(k, i, 0)];
                var y = _gradients[GradientIndex(k, i, 1)];
                var length = Math.Sqrt((x * x) + (y * y));
                _gradients[GradientIndex(k, i, 0)] = x / length;
                _gradients[GradientIndex(k, i, 1)] = y / length;
            }
        }

        for (i = LatticeSize - 1; i > 0; i--)
        {
            var k = _lattice[i];
            seed = NextRandom(seed);
            var j = (int)(seed % LatticeSize);
            _lattice[i] = _lattice[j];
            _lattice[j] = k;
        }

        for (i = 0; i < LatticeSize + 2; i++)
        {
            _lattice[LatticeSize + i] = _lattice[i];
            for (var k = 0; k < 4; k++)
            {
                for (var j = 0; j < 2; j++)
                {
                    _gradients[GradientIndex(k, LatticeSize + i, j)] = _gradients[GradientIndex(k, i, j)];
                }
            }
        }
    }

    // The gradients of the four channels at a point of the lattice are side by side, in a plane for each component: the
    // noise computes the four channels together
    private static int GradientIndex(int channel, int index, int component) => (component * GradientPlane) + (index * 4) + channel;

    /// <summary>
    /// The sums of the octaves at a point for the four channels: <see cref="GetTurbulence(int, double, double, int, bool, bool, Stitch)"/>
    /// for each channel, with the same operations in the same order, the points of the lattice being found once for all four.
    /// </summary>
    internal void GetTurbulence(double x, double y, int octaves, bool isFractal, bool isStitching, Stitch stitch, Span<double> sums)
    {
        sums = sums[..4];
        sums.Clear();
        double ratio = 1;
        for (var octave = 0; octave < octaves; octave++)
        {
            GetNoise(x, y, isStitching, stitch, out var red, out var green, out var blue, out var alpha);
            sums[0] += (isFractal ? red : Math.Abs(red)) / ratio;
            sums[1] += (isFractal ? green : Math.Abs(green)) / ratio;
            sums[2] += (isFractal ? blue : Math.Abs(blue)) / ratio;
            sums[3] += (isFractal ? alpha : Math.Abs(alpha)) / ratio;
            x *= 2;
            y *= 2;
            ratio *= 2;
            if (isStitching)
            {
                stitch.Width *= 2;
                stitch.WrapX = (2 * stitch.WrapX) - PerlinOffset;
                stitch.Height *= 2;
                stitch.WrapY = (2 * stitch.WrapY) - PerlinOffset;
            }
        }
    }

    /// <summary>
    /// The sums of the octaves at a point for the four channels in the lanes of a vector: <see cref="GetTurbulence(double, double, int, bool, bool, Stitch, Span{double})"/>
    /// with the same operations in the same order on each lane.
    /// </summary>
    internal Vector256<double> GetTurbulenceVector(double x, double y, int octaves, bool isFractal, bool isStitching, Stitch stitch)
    {
        var sums = Vector256<double>.Zero;
        double ratio = 1;
        for (var octave = 0; octave < octaves; octave++)
        {
            var noise = new LatticeCell(_lattice, x, y, isStitching, stitch).GetNoiseVector(_gradients);
            sums += (isFractal ? noise : Vector256.Abs(noise)) / Vector256.Create(ratio);
            x *= 2;
            y *= 2;
            ratio *= 2;
            if (isStitching)
            {
                stitch.Width *= 2;
                stitch.WrapX = (2 * stitch.WrapX) - PerlinOffset;
                stitch.Height *= 2;
                stitch.WrapY = (2 * stitch.WrapY) - PerlinOffset;
            }
        }

        return sums;
    }

    /// <summary>The noise of an octave at a point for the four channels: <see cref="GetNoise(int, double, double, bool, Stitch)"/> for each of them.</summary>
    private void GetNoise(double x, double y, bool isStitching, Stitch stitch, out double red, out double green, out double blue, out double alpha)
    {
        var lattice = new LatticeCell(_lattice, x, y, isStitching, stitch);
        red = lattice.GetNoise(_gradients, 0);
        green = lattice.GetNoise(_gradients, 1);
        blue = lattice.GetNoise(_gradients, 2);
        alpha = lattice.GetNoise(_gradients, 3);
    }

    /// <summary>The sum of the octaves at a point: <c>turbulence</c> of the reference code.</summary>
    internal double GetTurbulence(int channel, double x, double y, int octaves, bool isFractal, bool isStitching, Stitch stitch)
    {
        double sum = 0;
        double ratio = 1;
        for (var octave = 0; octave < octaves; octave++)
        {
            var noise = GetNoise(channel, x, y, isStitching, stitch);
            sum += (isFractal ? noise : Math.Abs(noise)) / ratio;
            x *= 2;
            y *= 2;
            ratio *= 2;
            if (isStitching)
            {
                stitch.Width *= 2;
                stitch.WrapX = (2 * stitch.WrapX) - PerlinOffset;
                stitch.Height *= 2;
                stitch.WrapY = (2 * stitch.WrapY) - PerlinOffset;
            }
        }

        return sum;
    }

    /// <summary>The noise of an octave at a point: <c>noise2</c> of the reference code.</summary>
    private double GetNoise(int channel, double x, double y, bool isStitching, Stitch stitch)
        => new LatticeCell(_lattice, x, y, isStitching, stitch).GetNoise(_gradients, channel);

    /// <summary>The cell of the lattice a point is in, and where the point is in it: the part of <c>noise2</c> of the reference code that does not depend on the channel.</summary>
    [StructLayout(LayoutKind.Auto)]
    private readonly struct LatticeCell
    {
        private readonly int _b00;
        private readonly int _b10;
        private readonly int _b01;
        private readonly int _b11;
        private readonly double _rx0;
        private readonly double _rx1;
        private readonly double _ry0;
        private readonly double _ry1;
        private readonly double _sx;
        private readonly double _sy;

        /// <remarks>
        /// The integer parts are truncated toward zero, as in C. The points of the lattice are wrapped by the stitching before
        /// they are masked: the wrapping points are above <see cref="PerlinOffset"/>, out of the range of the mask.
        /// </remarks>
        public LatticeCell(int[] lattice, double x, double y, bool isStitching, Stitch stitch)
        {
            var t = x + PerlinOffset;
            var whole = (long)t;
            var bx0 = whole;
            var bx1 = whole + 1;
            _rx0 = t - whole;
            _rx1 = _rx0 - 1;
            t = y + PerlinOffset;
            whole = (long)t;
            var by0 = whole;
            var by1 = whole + 1;
            _ry0 = t - whole;
            _ry1 = _ry0 - 1;
            if (isStitching)
            {
                if (bx0 >= stitch.WrapX)
                {
                    bx0 -= stitch.Width;
                }

                if (bx1 >= stitch.WrapX)
                {
                    bx1 -= stitch.Width;
                }

                if (by0 >= stitch.WrapY)
                {
                    by0 -= stitch.Height;
                }

                if (by1 >= stitch.WrapY)
                {
                    by1 -= stitch.Height;
                }
            }

            bx0 &= LatticeMask;
            bx1 &= LatticeMask;
            by0 &= LatticeMask;
            by1 &= LatticeMask;
            var i = lattice[bx0];
            var j = lattice[bx1];
            _b00 = lattice[i + by0];
            _b10 = lattice[j + by0];
            _b01 = lattice[i + by1];
            _b11 = lattice[j + by1];
            _sx = SCurve(_rx0);
            _sy = SCurve(_ry0);
        }

        public double GetNoise(double[] gradients, int channel)
        {
            var u = (_rx0 * gradients[GradientIndex(channel, _b00, 0)]) + (_ry0 * gradients[GradientIndex(channel, _b00, 1)]);
            var v = (_rx1 * gradients[GradientIndex(channel, _b10, 0)]) + (_ry0 * gradients[GradientIndex(channel, _b10, 1)]);
            var a = Lerp(_sx, u, v);
            u = (_rx0 * gradients[GradientIndex(channel, _b01, 0)]) + (_ry1 * gradients[GradientIndex(channel, _b01, 1)]);
            v = (_rx1 * gradients[GradientIndex(channel, _b11, 0)]) + (_ry1 * gradients[GradientIndex(channel, _b11, 1)]);
            var b = Lerp(_sx, u, v);
            return Lerp(_sy, a, b);
        }

        /// <summary><see cref="GetNoise(double[], int)"/> of the four channels, in the lanes of a vector.</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public Vector256<double> GetNoiseVector(double[] gradients)
        {
            var rx0 = Vector256.Create(_rx0);
            var rx1 = Vector256.Create(_rx1);
            var ry0 = Vector256.Create(_ry0);
            var ry1 = Vector256.Create(_ry1);
            var sx = Vector256.Create(_sx);
            var u = (rx0 * Load(gradients, _b00, 0)) + (ry0 * Load(gradients, _b00, 1));
            var v = (rx1 * Load(gradients, _b10, 0)) + (ry0 * Load(gradients, _b10, 1));
            var a = u + (sx * (v - u));
            u = (rx0 * Load(gradients, _b01, 0)) + (ry1 * Load(gradients, _b01, 1));
            v = (rx1 * Load(gradients, _b11, 0)) + (ry1 * Load(gradients, _b11, 1));
            var b = u + (sx * (v - u));
            return a + (Vector256.Create(_sy) * (b - a));

            static Vector256<double> Load(double[] gradients, int index, int component) => Vector256.Create(gradients.AsSpan(GradientIndex(0, index, component), 4));
        }
    }

    /// <summary>The lattice wrapping of the stitching: <c>StitchInfo</c> of the reference code.</summary>
    [StructLayout(LayoutKind.Auto)]
    internal struct Stitch
    {
        public long Width;
        public long Height;
        public long WrapX;
        public long WrapY;
    }
}
