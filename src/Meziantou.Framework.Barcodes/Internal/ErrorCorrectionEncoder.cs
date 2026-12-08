namespace Meziantou.Framework.Barcodes.Internal;

internal static class ErrorCorrectionEncoder
{
    /// <summary>
    /// Splits data into blocks, computes EC codewords, and interleaves everything.
    /// </summary>
    public static byte[] AddErrorCorrection(byte[] dataCodewords, int version, ErrorCorrectionLevel ecLevel)
    {
        var ecCodewordsPerBlock = QRCodeVersion.GetECCodewordsPerBlock(version, ecLevel);
        var (group1Blocks, group1DataCW, group2Blocks, group2DataCW) = QRCodeVersion.GetBlockInfo(version, ecLevel);

        var totalBlocks = group1Blocks + group2Blocks;
        if ((group1Blocks * group1DataCW) + (group2Blocks * group2DataCW) != dataCodewords.Length)
        {
            throw new InvalidOperationException("The data is too long to be encoded in a QR code.");
        }

        // The blocks of data are consecutive: the blocks of group 1, then the longer blocks of group 2
        var blockStarts = new int[totalBlocks];
        var ecBlocks = new byte[totalBlocks][];
        var dataIndex = 0;
        for (var i = 0; i < totalBlocks; i++)
        {
            var length = i < group1Blocks ? group1DataCW : group2DataCW;
            blockStarts[i] = dataIndex;
            ecBlocks[i] = GaloisField.ComputeRemainder(dataCodewords.AsSpan(dataIndex, length), ecCodewordsPerBlock);
            dataIndex += length;
        }

        // Interleave data codewords
        var totalCodewords = QRCodeVersion.GetTotalCodewords(version);
        var result = new byte[totalCodewords];
        var resultIndex = 0;

        var maxDataCW = Math.Max(group1DataCW, group2DataCW);
        for (var col = 0; col < maxDataCW; col++)
        {
            for (var block = 0; block < totalBlocks; block++)
            {
                if (col < (block < group1Blocks ? group1DataCW : group2DataCW))
                {
                    if (resultIndex >= result.Length)
                    {
                        throw new InvalidOperationException("The data is too long to be encoded in a QR code.");
                    }

                    result[resultIndex++] = dataCodewords[blockStarts[block] + col];
                }
            }
        }

        // Interleave EC codewords
        for (var col = 0; col < ecCodewordsPerBlock; col++)
        {
            for (var block = 0; block < totalBlocks; block++)
            {
                if (resultIndex >= result.Length)
                {
                    throw new InvalidOperationException("The data is too long to be encoded in a QR code.");
                }

                result[resultIndex++] = ecBlocks[block][col];
            }
        }

        if (resultIndex != result.Length)
        {
            throw new InvalidOperationException("The data is too long to be encoded in a QR code.");
        }

        return result;
    }
}
