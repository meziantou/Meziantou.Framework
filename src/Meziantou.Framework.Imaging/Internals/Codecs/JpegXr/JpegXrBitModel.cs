namespace Meziantou.Framework.Imaging.Internals;

/// <summary>The number of low-order bits of the coefficients of a band that are not entropy coded (ITU-T T.832 clause 8.14), for the luma and for the chroma.</summary>
internal sealed class JpegXrBitModel(int band)
{
    public const int DcBand = 0;
    public const int LowPassBand = 1;
    public const int HighPassBand = 2;

    private const int ModelWeight = 70;

    private int _lumaState;
    private int _chromaState;

    private static ReadOnlySpan<byte> LumaWeights => [240, 12, 1];

    private static ReadOnlySpan<byte> Weights420 => [120, 37, 2];

    private static ReadOnlySpan<byte> Weights422 => [120, 18, 1];

    /// <summary>Gets the weights of the other components, by band and by number of components.</summary>
    private static ReadOnlySpan<byte> ComponentWeights =>
    [
        0, 240, 120, 80, 60, 48, 40, 34, 30, 27, 24, 22, 20, 18, 17, 16,
        0, 12, 6, 4, 3, 2, 2, 2, 2, 1, 1, 1, 1, 1, 1, 1,
        0, 16, 8, 5, 4, 3, 3, 2, 2, 2, 2, 1, 1, 1, 1, 1,
    ];

    public int LumaBits { get; private set; }

    public int ChromaBits { get; private set; }

    public void Reset(int bits)
    {
        LumaBits = bits;
        ChromaBits = bits;
        _lumaState = 0;
        _chromaState = 0;
    }

    /// <summary>Updates the numbers of bits after a macroblock, from its number of significant coefficients.</summary>
    public void Update(JpegXrInternalColorFormat colorFormat, int componentCount, int lumaCount, int chromaCount)
    {
        (_lumaState, LumaBits) = Update(_lumaState, LumaBits, lumaCount * LumaWeights[band]);
        if (colorFormat == JpegXrInternalColorFormat.Gray)
            return;

        var mean = colorFormat switch
        {
            JpegXrInternalColorFormat.Yuv420 => chromaCount * Weights420[band],
            JpegXrInternalColorFormat.Yuv422 => chromaCount * Weights422[band],
            _ => (chromaCount * ComponentWeights[(band * 16) + componentCount - 1]) >> (band == HighPassBand ? 4 : 0),
        };
        (_chromaState, ChromaBits) = Update(_chromaState, ChromaBits, mean);
    }

    private static (int State, int Bits) Update(int state, int bits, int mean)
    {
        var delta = (mean - ModelWeight) >> 2;
        if (delta <= -8)
        {
            state += Math.Max(delta + 4, -16);
            if (state < -8)
                return bits == 0 ? (-8, 0) : (0, bits - 1);
        }
        else if (delta >= 8)
        {
            state += Math.Min(delta - 4, 15);
            if (state > 8)
                return bits >= 15 ? (8, 15) : (0, bits + 1);
        }

        return (state, bits);
    }
}
