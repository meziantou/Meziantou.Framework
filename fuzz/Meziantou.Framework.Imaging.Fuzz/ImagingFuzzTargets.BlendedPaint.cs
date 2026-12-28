using System.Buffers.Binary;
using System.Numerics;
using Meziantou.Framework.Fuzzing;
using Meziantou.Framework.Imaging.Drawing;
using Meziantou.Framework.Imaging.Internals;

namespace Meziantou.Framework.Imaging.Fuzz;

public static partial class ImagingFuzzTargets
{
    /// <summary>
    /// A paint mixed with the pixels by a blend mode gives the samples of the scalar reference, whatever the vectors. The
    /// input is a byte of blend mode, one of operator, one of options (bit 0: 16-bit samples, bit 1: pixels without alpha,
    /// bit 2: blue first, bit 3: a single paint, bit 4: every pixel is covered entirely, bit 5: opaque pixels), then for
    /// each pixel its four samples, the four samples of its paint and its coverage, on two bytes each.
    /// </summary>
    [FuzzTarget("imaging-blended-paint")]
    [FuzzSeedSource(nameof(GetBlendedPaintSeeds))]
    [FuzzDictionary(nameof(Tokens))]
    internal static void BlendedPaintTarget(byte blendByte, byte operatorByte, byte options, ReadOnlySpan<byte> data)
    {
        if ((options & 1) == 0)
        {
            CheckBlendedPaint<byte>(blendByte, operatorByte, options, data);
        }
        else
        {
            CheckBlendedPaint<ushort>(blendByte, operatorByte, options, data);
        }
    }

    private static void CheckBlendedPaint<TSample>(byte blendByte, byte operatorByte, byte options, ReadOnlySpan<byte> data)
        where TSample : unmanaged, IBinaryInteger<TSample>, IMinMaxValue<TSample>
    {
        const int PixelSize = 9 * sizeof(ushort);
        var length = Math.Min(data.Length / PixelSize, 200);
        if (length == 0)
            return;

        var blend = (BlendMode)(1 + (blendByte % 15));
        var mode = (CompositeMode)(operatorByte % Enum.GetValues<CompositeMode>().Length);
        var channels = (options & 2) == 0 ? 4 : 3;
        var isBlueFirst = (options & 4) != 0;
        var pixels = new TSample[length * channels];
        var colors = new ushort[length * 4];
        var coverage = new uint[length];
        for (var i = 0; i < length; i++)
        {
            var entry = data.Slice(i * PixelSize, PixelSize);
            for (var c = 0; c < channels; c++)
            {
                pixels[(i * channels) + c] = c == 3 && (options & 32) != 0 ? TSample.MaxValue : TSample.CreateTruncating(Read(entry, c));
            }

            for (var c = 0; c < 4; c++)
            {
                colors[(i * 4) + c] = ushort.CreateTruncating(TSample.CreateTruncating(Read(entry, 4 + c)));
            }

            coverage[i] = (options & 16) != 0 ? CoverageRasterizer.FullCoverage : Read(entry, 8) % (CoverageRasterizer.FullCoverage + 1);
        }

        var source = (options & 8) != 0
            ? new DrawingSource(new DrawingColor(colors[0], colors[1], colors[2], colors[3]), mode, blend)
            : new DrawingSource(colors, mode, blend);
        var expected = (TSample[])pixels.Clone();
        DrawingKernels.CompositeBlendedScalar<TSample>(expected, channels, coverage, source, isBlueFirst);
        DrawingKernels.CompositeWithFormulas<TSample>(pixels, channels, coverage, source, isBlueFirst);
        for (var i = 0; i < pixels.Length; i++)
        {
            FuzzAssert.Equal(expected[i], pixels[i], $"The sample {i} of {length} pixels blended with {blend} and {mode}");
        }

        static ushort Read(ReadOnlySpan<byte> entry, int index) => BinaryPrimitives.ReadUInt16LittleEndian(entry[(index * sizeof(ushort))..]);
    }

    private static List<(string Name, byte[] Data)> GetBlendedPaintSeeds()
    {
        // The values around the branches of the blend modes, in the low and the high bytes alike: samples of 8 and 16 bits
        ReadOnlySpan<byte> values = [0, 1, 127, 128, 254, 255, 64, 63, 200, 90];
        var data = new byte[70 * 9 * sizeof(ushort)];
        for (var i = 0; i < data.Length; i++)
        {
            data[i] = values[((i / 2 * 7) + (i / 18)) % values.Length];
        }

        var seeds = new List<(string Name, byte[] Data)>();
        for (var blend = BlendMode.Multiply; blend <= BlendMode.Luminosity; blend++)
        {
            foreach (var (name, options) in new (string Name, byte Options)[] { ("rgba", 0), ("opaque-rgba", 48), ("bgra", 4), ("rgb", 2), ("rgba16", 1), ("single", 8) })
            {
                seeds.Add(($"{blend}-{name}", [(byte)(blend - 1), (byte)CompositeMode.SourceOver, options, .. data]));
            }

            seeds.Add(($"{blend}-short", [(byte)(blend - 1), (byte)CompositeMode.SourceAtop, 0, .. data.AsSpan(0, 3 * 9 * sizeof(ushort))]));
        }

        return seeds;
    }
}
