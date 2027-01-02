namespace Meziantou.Framework.Imaging.Internals;

/// <summary>
/// The adaptive state of the entropy coding of a tile, for one image plane: the variable-length codes, the numbers of bits that
/// are stored without entropy coding, the scans and the coded block pattern models. It starts again with each tile.
/// </summary>
/// <remarks>Ported from <c>image/sys/image.c</c> and <c>image/decode/decode.c</c> of jxrlib (BSD 2-Clause, see THIRD-PARTY-NOTICES.md).</remarks>
internal sealed class JpegXrTileContext
{
    /// <summary>The approximate size of an instance and of its objects, in bytes, for the accounting of the allocations.</summary>
    public const int ApproximateSize = 4096;

    /// <summary>The codes of the DC and low-pass bands that do not belong to the coefficients of a block.</summary>
    public const int RunCode = 0;
    public const int ChromaPatternCode = 1;
    public const int DcPresenceCode = 2;
    public const int LumaDcLevelCode = 3;
    public const int ChromaDcLevelCode = 4;
    public const int LowPassCodes = 5;
    public const int HighPassCodes = 13;
    private const int CodeCount = 21;

    private static ReadOnlySpan<byte> SymbolCounts => [5, 4, 8, 7, 7, 12, 6, 6, 12, 6, 6, 7, 7, 12, 6, 6, 12, 6, 6, 7, 7];

    private static ReadOnlySpan<byte> HorizontalScan => [0, 1, 4, 5, 2, 8, 6, 9, 3, 12, 10, 7, 13, 11, 14, 15];

    private static ReadOnlySpan<byte> VerticalScan => [0, 4, 8, 5, 1, 12, 9, 6, 2, 13, 3, 15, 7, 10, 14, 11];

    /// <summary>Gets the index, in the 16 values of a transformed block, of each coefficient in raster order.</summary>
    public static ReadOnlySpan<byte> BlockOrder => [0, 5, 1, 6, 10, 12, 8, 14, 2, 4, 3, 7, 9, 13, 11, 15];

    public JpegXrTileContext(JpegXrInternalColorFormat colorFormat)
    {
        Codes = new JpegXrAdaptiveVlc[CodeCount];
        for (var i = 0; i < CodeCount; i++)
        {
            Codes[i] = new JpegXrAdaptiveVlc(SymbolCounts[i]);
        }

        var hasChroma = colorFormat is JpegXrInternalColorFormat.Yuv420 or JpegXrInternalColorFormat.Yuv422 or JpegXrInternalColorFormat.Yuv444;
        BlockPatternCode = new JpegXrAdaptiveVlc(hasChroma ? 9 : 5);
        GroupPatternCode = new JpegXrAdaptiveVlc(5);
        Reset();
    }

    public JpegXrAdaptiveVlc[] Codes { get; }

    public JpegXrAdaptiveVlc BlockPatternCode { get; }

    public JpegXrAdaptiveVlc GroupPatternCode { get; }

    public JpegXrBitModel DcModel { get; } = new(JpegXrBitModel.DcBand);

    public JpegXrBitModel LowPassModel { get; } = new(JpegXrBitModel.LowPassBand);

    public JpegXrBitModel HighPassModel { get; } = new(JpegXrBitModel.HighPassBand);

    public JpegXrAdaptiveScan LowPassScan { get; } = new();

    public JpegXrAdaptiveScan HorizontalHighPassScan { get; } = new();

    public JpegXrAdaptiveScan VerticalHighPassScan { get; } = new();

    public JpegXrPatternModel LumaPatternModel { get; } = new();

    public JpegXrPatternModel ChromaPatternModel { get; } = new();

    /// <summary>Gets or sets the number of low-order bits that the flexbits do not store.</summary>
    public int TrimmedBits { get; set; }

    // The low-pass coded block pattern is compared with the full and with the empty patterns
    public int FullPatternCount { get; set; }

    public int EmptyPatternCount { get; set; }

    /// <summary>Starts a tile.</summary>
    public void Reset()
    {
        foreach (var code in Codes)
        {
            code.Reset();
        }

        BlockPatternCode.Reset();
        GroupPatternCode.Reset();
        DcModel.Reset(8);
        LowPassModel.Reset(4);
        HighPassModel.Reset(0);
        LowPassScan.Reset(HorizontalScan, default);
        HorizontalHighPassScan.Reset(HorizontalScan, BlockOrder);
        VerticalHighPassScan.Reset(VerticalScan, BlockOrder);
        LumaPatternModel.Reset();
        ChromaPatternModel.Reset();
        TrimmedBits = 0;
        FullPatternCount = 1;
        EmptyPatternCount = 1;
    }

    /// <summary>Adapts the codes of the DC band, for an image that only has this band.</summary>
    public void AdaptDc()
    {
        for (var i = DcPresenceCode; i <= ChromaDcLevelCode; i++)
        {
            Codes[i].Adapt();
        }
    }

    public void AdaptLowPass()
    {
        for (var i = 0; i < HighPassCodes; i++)
        {
            Codes[i].Adapt();
        }
    }

    public void AdaptHighPass()
    {
        BlockPatternCode.Adapt();
        GroupPatternCode.Adapt();
        for (var i = HighPassCodes; i < CodeCount; i++)
        {
            Codes[i].Adapt();
        }
    }
}
