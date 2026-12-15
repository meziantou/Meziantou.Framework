using Meziantou.Framework.Fuzzing;
using Meziantou.Framework.Imaging.Internals;

namespace Meziantou.Framework.Imaging.Fuzz;

public static partial class ImagingFuzzTargets
{
    /// <summary>
    /// The reconstruction of an AV1 transform block from its dequantized coefficients, whose transform uses narrower lanes when
    /// their sum is small enough. The input is a byte of transform size, a byte of transform type (bits 0 to 3) and of bit depth
    /// (8, 10 or 12 from the bits 4 and 5), a byte of predicted sample, then for each coefficient a row, a column and 2 bytes of
    /// value. The result is the one of the scalar transform added to the predicted samples.
    /// </summary>
    [FuzzTarget("imaging-av1-transform")]
    [FuzzSeedSource(nameof(GetAv1TransformSeeds))]
    [FuzzDictionary(nameof(Tokens))]
    internal static void Av1TransformTarget(byte sizeByte, byte typeByte, byte sampleByte, ReadOnlySpan<byte> data)
    {
        var txSz = sizeByte % Av1Constants.TxSizesAll;
        var txType = typeByte & 15;
        var bitDepth = 8 + (2 * Math.Min((typeByte >> 4) & 3, 2));
        var w = 1 << Av1Tables.TxWidthLog2[txSz];
        var h = 1 << Av1Tables.TxHeightLog2[txSz];

        // The bitstream has no ADST above 16 points, and no other type than the DCT with 64 points
        var rowKind = Av1InverseTransform.GetRowKind(txType);
        var columnKind = Av1InverseTransform.GetColumnKind(txType);
        if ((rowKind is Av1InverseTransform.Kind.Adst && w > 16) || (rowKind is Av1InverseTransform.Kind.Identity && w > 32)
            || (columnKind is Av1InverseTransform.Kind.Adst && h > 16) || (columnKind is Av1InverseTransform.Kind.Identity && h > 32))
        {
            return;
        }

        var maxSample = (1 << bitDepth) - 1;
        var sample = (ushort)(sampleByte * maxSample / 255);
        var tw = Math.Min(32, w);
        var th = Math.Min(32, h);
        var dequant = new int[tw * th];
        var rows = 1;
        var columns = 1;
        while (data.Length >= 4)
        {
            var row = FuzzReader.ReadByte(ref data) % th;
            var column = FuzzReader.ReadByte(ref data) % tw;
            var low = FuzzReader.ReadByte(ref data);
            dequant[(row * tw) + column] = ((sbyte)FuzzReader.ReadByte(ref data) << 8) | low;
            rows = Math.Max(rows, row + 1);
            columns = Math.Max(columns, column + 1);
        }

        var magnitudes = 0;
        foreach (var coefficient in dequant)
        {
            magnitudes += Math.Abs(coefficient);
        }

        var residual = new int[w * h];
        Av1InverseTransform.TransformScalar(dequant, residual, txSz, txType, lossless: false, bitDepth);
        var flipUD = txType is Av1Constants.FlipadstDct or Av1Constants.FlipadstAdst or Av1Constants.VFlipadst or Av1Constants.FlipadstFlipadst;
        var flipLR = txType is Av1Constants.DctFlipadst or Av1Constants.AdstFlipadst or Av1Constants.HFlipadst or Av1Constants.FlipadstFlipadst;

        // A border of one sample around the block, which is not written
        var stride = w + 2;
        var expected = new ushort[(h + 2) * stride];
        Array.Fill(expected, sample);
        var actual = expected.ToArray();
        for (var i = 0; i < h; i++)
        {
            for (var j = 0; j < w; j++)
            {
                expected[((1 + (flipUD ? h - 1 - i : i)) * stride) + 1 + (flipLR ? w - 1 - j : j)] = (ushort)Math.Clamp(sample + residual[(i * w) + j], 0, maxSample);
            }
        }

        var scratch = new int[1024 + 4096];
        Av1Reconstruction.ReconstructDequantized(actual, stride, 1, 1, dequant, eob: dequant.Length, scratch, txSz, txType, lossless: false, bitDepth, rows, columns, magnitudes);
        FuzzAssert.True(expected.AsSpan().SequenceEqual(actual), $"The transform of size {txSz} and type {txType} at {bitDepth} bits is not the one of the scalar code (sum of magnitudes {magnitudes})");
    }

    private static IEnumerable<(string Name, byte[] Data)> GetAv1TransformSeeds()
    {
        // The largest sum of magnitudes that the narrow lanes accept, 30000, in one coefficient and in two, coefficients above
        // it, the identity types that multiply their input, a 2:1 block, 64 points and a flipped block
        yield return ("dct8-largest", [1, 0, 128, 0, 0, 0x30, 0x75]);
        yield return ("dct32-two", [3, 0, 100, 3, 2, 0x98, 0x3A, 1, 1, 0x68, 0xC5]);
        yield return ("adst16-above", [2, 3, 60, 0, 0, 0x00, 0x7F, 9, 12, 0x00, 0x80]);
        yield return ("identity32", [3, 9, 10, 31, 31, 0x53, 0x07, 0, 5, 0x10, 0x00]);
        yield return ("horizontal-dct16-10bit", [2, 0x1B, 200, 4, 0, 0x88, 0x13, 5, 7, 0x00, 0xF0]);
        yield return ("dct-2x1-12bit", [10, 0x20, 255, 0, 1, 0x10, 0x27, 12, 20, 0xF0, 0xD8]);
        yield return ("dct64", [4, 0, 128, 0, 3, 0x10, 0x27, 31, 31, 0x10, 0x00]);
        yield return ("flip-up-down", [1, 4, 90, 1, 0, 0x20, 0x03, 6, 6, 0x9C, 0xFF]);
        yield return ("flip-both-4x4", [0, 6, 90, 1, 0, 0x20, 0x03, 2, 3, 0x9C, 0xFF]);
    }
}
