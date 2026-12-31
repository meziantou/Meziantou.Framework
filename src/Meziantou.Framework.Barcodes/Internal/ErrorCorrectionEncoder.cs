namespace Meziantou.Framework.Barcodes.Internal;

internal static class ErrorCorrectionEncoder
{
    // The largest number of blocks of a symbol, and of error correction codewords of a block
    private const int MaximumBlockCount = 81;
    private const int MaximumErrorCorrectionCodewords = 30;

    /// <summary>
    /// Splits data into blocks, computes EC codewords, and interleaves everything.
    /// </summary>
    public static byte[] AddErrorCorrection(byte[] dataCodewords, int version, ErrorCorrectionLevel ecLevel)
    {
        var result = new byte[QRCodeVersion.GetTotalCodewords(version)];
        AddErrorCorrection(dataCodewords, version, ecLevel, result);
        return result;
    }

    /// <summary>
    /// Splits data into blocks, computes EC codewords, and interleaves everything in <paramref name="result"/>, which has the
    /// total number of codewords of the version.
    /// </summary>
    public static void AddErrorCorrection(ReadOnlySpan<byte> dataCodewords, int version, ErrorCorrectionLevel ecLevel, Span<byte> result)
    {
        var (group1Blocks, group1DataCW, group2Blocks, group2DataCW) = QRCodeVersion.GetBlockInfo(version, ecLevel);
        AddErrorCorrection(dataCodewords, group1Blocks, group1DataCW, group2Blocks, group2DataCW, QRCodeVersion.GetECCodewordsPerBlock(version, ecLevel), result);
    }

    /// <summary>Splits data into blocks, computes EC codewords, and interleaves everything in <paramref name="result"/>.</summary>
    public static void AddErrorCorrection(ReadOnlySpan<byte> dataCodewords, int group1Blocks, int group1DataCW, int group2Blocks, int group2DataCW, int ecCodewordsPerBlock, Span<byte> result)
    {
        // The blocks of data are consecutive: the blocks of group 1, then the longer blocks of group 2
        var group1Length = group1Blocks * group1DataCW;
        var dataLength = group1Length + (group2Blocks * group2DataCW);
        var totalBlocks = group1Blocks + group2Blocks;
        if (dataLength != dataCodewords.Length || (group2Blocks > 0 && group2DataCW != group1DataCW + 1) || dataLength + (totalBlocks * ecCodewordsPerBlock) != result.Length)
        {
            throw new InvalidOperationException("The data is too long to be encoded in a QR code.");
        }

        if (totalBlocks is 1)
        {
            dataCodewords.CopyTo(result);
            GaloisField.ComputeRemainder(dataCodewords, result[dataLength..]);
            return;
        }

        Span<byte> ecCodewords = stackalloc byte[MaximumBlockCount * MaximumErrorCorrectionCodewords];
        GaloisField.ComputeRemainders(dataCodewords, group1Blocks, group1DataCW, group2Blocks, ecCodewords, ecCodewordsPerBlock);

        // The first codeword of each block, then the second one of each block, and so on. Only the blocks of group 2 have a
        // last codeword. The error correction codewords follow, interleaved the same way.
        for (var block = 0; block < totalBlocks; block++)
        {
            var isGroup1 = block < group1Blocks;
            var start = isGroup1 ? block * group1DataCW : group1Length + ((block - group1Blocks) * group2DataCW);
            Interleave(dataCodewords.Slice(start, group1DataCW), result[block..], totalBlocks);
            if (!isGroup1)
            {
                result[(group1DataCW * totalBlocks) + block - group1Blocks] = dataCodewords[start + group1DataCW];
            }

            Interleave(ecCodewords.Slice(block * ecCodewordsPerBlock, ecCodewordsPerBlock), result[(dataLength + block)..], totalBlocks);
        }

        static void Interleave(ReadOnlySpan<byte> block, Span<byte> destination, int step)
        {
            var index = 0;
            foreach (var codeword in block)
            {
                destination[index] = codeword;
                index += step;
            }
        }
    }
}
