using System.Buffers.Binary;
using Meziantou.Framework.Fuzzing;
using Meziantou.Framework.WebPlatform.Dom;

namespace Meziantou.Framework.WebPlatform.Fuzz;

/// <summary>
/// The target of the rotation and of the inversion of DOMMatrix (https://drafts.fxtf.org/geometry/) with extreme values. The first
/// matrix is well-conditioned (the diagonal dominates) and its columns are scaled by powers of two: its product with its inverse is
/// the identity. The second one has any components: its inverse is either finite or NaN. A rotation does not depend on the length of
/// its axis.
/// </summary>
public static partial class WebPlatformFuzzTargets
{
    // The inverses of the scales are finite, with some room for the components
    private const int DomMatrixMaxExponent = 1000;

    [FuzzTarget("webplatform-dom-matrix", MaxLength = 256)]
    [FuzzSeedSource(nameof(GetDomMatrixSeeds))]
    internal static void DomMatrix(ReadOnlySpan<byte> data)
    {
        Span<int> exponents = stackalloc int[4];
        foreach (ref var exponent in exponents)
        {
            exponent = ReadInt16(ref data) % (DomMatrixMaxExponent + 1);
        }

        var axisExponent = ReadInt16(ref data) % (DomMatrixMaxExponent + 1);
        double[] axis = [ReadComponent(ref data), ReadComponent(ref data), ReadComponent(ref data)];
        var angle = ReadInt16(ref data) / 8d;
        CheckRotation(axis, axisExponent, angle);

        var values = new double[16];
        for (var i = 0; i < values.Length; i++)
        {
            values[i] = Math.ScaleB(ReadComponent(ref data) + (i % 5 == 0 ? 8 : 0), exponents[i / 4]);
        }

        CheckInverse(values);

        for (var i = 0; i < values.Length; i++)
        {
            values[i] = BitConverter.Int64BitsToDouble((long)(ushort)ReadInt16(ref data) << 48);
        }

        var inverse = new DomMatrix(values).InvertSelf().ToFloat64Array();
        var isFinite = double.IsFinite(inverse[0]);
        foreach (var value in inverse)
        {
            FuzzAssert.True(isFinite ? double.IsFinite(value) : double.IsNaN(value), $"The inverse of [{string.Join(", ", values)}] has finite and non-finite components: [{string.Join(", ", inverse)}]");
        }
    }

    private static void CheckRotation(double[] axis, int exponent, double angle)
    {
        var expected = new DomMatrix().RotateAxisAngleSelf(axis[0], axis[1], axis[2], angle).ToFloat64Array();
        var actual = new DomMatrix().RotateAxisAngleSelf(Math.ScaleB(axis[0], exponent), Math.ScaleB(axis[1], exponent), Math.ScaleB(axis[2], exponent), angle).ToFloat64Array();
        for (var i = 0; i < expected.Length; i++)
        {
            FuzzAssert.True(Math.Abs(expected[i] - actual[i]) <= 1e-14, $"The rotation of {angle}deg around ({string.Join(", ", axis)}) depends on the length of the axis (2^{exponent})");
        }
    }

    private static void CheckInverse(double[] values)
    {
        // matrix × inverse: each product of components has the scale of a column and its inverse
        var product = new DomMatrix(values).InvertSelf().PreMultiplySelf(new DomMatrix(values).ToJson()).ToFloat64Array();
        for (var i = 0; i < product.Length; i++)
        {
            FuzzAssert.True(Math.Abs(product[i] - (i % 5 == 0 ? 1 : 0)) <= 1e-12, $"The product of [{string.Join(", ", values)}] and its inverse is not the identity: [{string.Join(", ", product)}]");
        }
    }

    /// <summary>Reads a number in [-1, 1].</summary>
    private static double ReadComponent(ref ReadOnlySpan<byte> data) => Math.Max((int)(sbyte)FuzzReader.ReadByte(ref data), -127) / 127d;

    private static short ReadInt16(ref ReadOnlySpan<byte> data) => BinaryPrimitives.ReadInt16LittleEndian([FuzzReader.ReadByte(ref data), FuzzReader.ReadByte(ref data)]);

    private static IEnumerable<(string Name, byte[] Data)> GetDomMatrixSeeds()
    {
        byte[] axis = [0, 0, 127, 0xD0, 0x02];
        byte[] components = [1, 0, 20, 0, 0, 2, 0, 100, 0, 50, 3, 0, 127, 0, 0, 4];
        yield return ("identity-scale", []);
        yield return ("large", [.. Exponents(532, 532, 0, 0, 532), .. axis, .. components]);
        yield return ("small", [.. Exponents(-565, -565, 0, 0, -565), .. axis, .. components]);
        yield return ("mixed", [.. Exponents(-664, 664, -664, 664, 0), .. axis, .. components]);
        yield return ("largest", [.. Exponents(1000, 1000, 1000, 1000, 1000), .. axis, .. components]);
        yield return ("smallest", [.. Exponents(-1000, -1000, -1000, -1000, -1000), .. axis, .. components]);

        // Any components: 1e160 scale, singular, infinite and NaN
        yield return ("any-scale", [.. new byte[10], .. axis, .. components, .. Diagonal(0x6130, 0x6130, 0x3FF0, 0x3FF0)]);
        yield return ("any-mixed", [.. new byte[10], .. axis, .. components, .. Diagonal(0x6970, 0x6970, 0x1680, 0x3FF0)]);
        yield return ("any-singular", [.. new byte[10], .. axis, .. components, .. Diagonal(0x6970, 0, 0x3FF0, 0x3FF0)]);
        yield return ("any-infinite", [.. new byte[10], .. axis, .. components, .. Diagonal(0x7FF0, 0x3FF0, 0x3FF0, 0x3FF0)]);
        yield return ("any-nan", [.. new byte[10], .. axis, .. components, .. Diagonal(0x7FF8, 0x3FF0, 0x3FF0, 0x3FF0)]);

        static byte[] Exponents(params short[] exponents) => [.. exponents.SelectMany(BitConverter.GetBytes)];

        static byte[] Diagonal(params ushort[] values) => [.. Enumerable.Range(0, 16).SelectMany(i => BitConverter.GetBytes(i % 5 == 0 ? values[i / 5] : (ushort)0))];
    }
}
