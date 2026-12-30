using System.Buffers;

namespace Meziantou.Framework.Barcodes.Internal.RMQR;

internal static class RMQREncoder
{
    // The data modules that the mask flips in each version (from the index 1), created on first use
    private static readonly ulong[]?[] Masks = new ulong[]?[33];

    public static QRCode Encode(string data, ErrorCorrectionLevel ecLevel, RMQRSizeConstraints constraints, int? eciAssignmentNumber)
    {
        // As in a standard QR code: with an ECI designator, the encoding of the bytes is explicit, and Kanji mode is not used
        var allowKanji = eciAssignmentNumber is null;
        var singleMode = DataAnalyzer.DetermineMode(data, allowKanji);
        var allowSegments = eciAssignmentNumber is not null || DataAnalyzer.CanSegmentWithoutEci(data, singleMode);
        var headerBitCount = eciAssignmentNumber is { } number ? DataEncoder.GetEciBitCount(number, RMQRVersion.GetModeIndicatorBits()) : 0;
        QRSegment[]? bestSegments = null;
        var bestVersion = -1;
        var bestArea = int.MaxValue;

        // The segments only depend on the sizes of the character count indicators, which many versions share. They are
        // not computed for the versions whose capacity is less than the bits of any segmentation.
        var choices = new List<(int CountBits, QRSegment[]? Segments, int BitCount)>();
        var minimumBitCount = -1;
        for (var version = 1; version <= 32; version++)
        {
            var area = RMQRVersion.GetHeight(version) * RMQRVersion.GetWidth(version);
            if (area >= bestArea || !constraints.Allows(RMQRVersion.GetHeight(version), RMQRVersion.GetWidth(version)) || QRSegmentOptimizer.IsLongerThan(data, singleMode, (RMQRVersion.GetDataCodewords(version, ecLevel) * 8) - headerBitCount, ref minimumBitCount))
                continue;

            var countBits = RMQRVersion.GetCharacterCountBits(version, EncodingMode.Numeric)
                | (RMQRVersion.GetCharacterCountBits(version, EncodingMode.Alphanumeric) << 8)
                | (RMQRVersion.GetCharacterCountBits(version, EncodingMode.Byte) << 16)
                | (RMQRVersion.GetCharacterCountBits(version, EncodingMode.Kanji) << 24);
            var choice = choices.Find(item => item.CountBits == countBits);
            if (choice.CountBits != countBits)
            {
                choice = (countBits, QRSegmentOptimizer.ChooseSegments(data, singleMode, QRCodeType.RMQR, version, allowSegments, allowKanji, out var count), count);
                choices.Add(choice);
            }

            var (_, segments, bitCount) = choice;
            if (segments is not null && bitCount >= 0 && headerBitCount + bitCount <= RMQRVersion.GetDataCodewords(version, ecLevel) * 8)
            {
                bestSegments = segments;
                bestVersion = version;
                bestArea = area;
            }
        }

        if (bestSegments is null)
            throw CreateDataTooLongException(constraints);

        var bytes = RentBuffer(bestVersion);
        var buffer = new BitBuffer(bytes);
        if (eciAssignmentNumber is { } assignmentNumber)
        {
            buffer.Append(RMQRVersion.GetModeIndicatorValue(EncodingMode.Eci), RMQRVersion.GetModeIndicatorBits());
            DataEncoder.AppendEciDesignator(buffer, assignmentNumber);
        }

        foreach (var segment in bestSegments)
        {
            DataEncoderHelper.WriteSegment(buffer, data.AsSpan(segment.Start, segment.Length), segment.Mode, QRCodeType.RMQR, bestVersion);
        }

        var result = Build(buffer, bestVersion, ecLevel);
        ArrayPool<byte>.Shared.Return(bytes);
        return result;
    }

    public static QRCode Encode(IReadOnlyList<QRCodeSegment> segments, ErrorCorrectionLevel ecLevel, RMQRSizeConstraints constraints)
    {
        var bestVersion = -1;
        var bestArea = int.MaxValue;
        for (var version = 1; version <= 32; version++)
        {
            var area = RMQRVersion.GetHeight(version) * RMQRVersion.GetWidth(version);
            if (area >= bestArea || !constraints.Allows(RMQRVersion.GetHeight(version), RMQRVersion.GetWidth(version)))
                continue;

            var bitCount = QRSymbolFormat.GetBitCount(segments, QRCodeType.RMQR, version);
            if (bitCount >= 0 && bitCount <= RMQRVersion.GetDataCodewords(version, ecLevel) * 8)
            {
                bestVersion = version;
                bestArea = area;
            }
        }

        if (bestVersion < 0)
            throw CreateDataTooLongException(constraints);

        return Build(segments, bestVersion, ecLevel);
    }

    private static InvalidOperationException CreateDataTooLongException(RMQRSizeConstraints constraints)
    {
        return new InvalidOperationException(constraints.IsEmpty ? "The data is too long to be encoded in an rMQR code." : $"The data is too long to be encoded in an rMQR code of the allowed sizes ({constraints}).");
    }

    private static QRCode Build(IReadOnlyList<QRCodeSegment> segments, int version, ErrorCorrectionLevel ecLevel)
    {
        var bytes = RentBuffer(version);
        var buffer = new BitBuffer(bytes);
        QRSymbolFormat.Write(buffer, segments, QRCodeType.RMQR, version);
        var result = Build(buffer, version, ecLevel);
        ArrayPool<byte>.Shared.Return(bytes);
        return result;
    }

    private static byte[] RentBuffer(int version) => ArrayPool<byte>.Shared.Rent(RMQRVersion.GetTotalCodewords(version) + sizeof(ulong));

    private static QRCode Build(BitBuffer data, int version, ErrorCorrectionLevel ecLevel)
    {
        var dataLength = RMQRVersion.GetDataCodewords(version, ecLevel);
        var totalLength = RMQRVersion.GetTotalCodewords(version);
        DataEncoderHelper.AddTerminatorAndPadding(data, dataLength * 8, RMQRVersion.GetTerminatorBits());
        Span<byte> dataCodewords = stackalloc byte[dataLength];
        data.CopyTo(dataCodewords);
        Span<byte> codewords = stackalloc byte[totalLength + QRSymbolLayout.CodewordPadding];
        AddErrorCorrection(dataCodewords, version, ecLevel, codewords[..totalLength]);

        var layout = QRSymbolLayout.GetRMQR(version);
        Span<ulong> columns = stackalloc ulong[layout.FunctionModules.Length];
        layout.FunctionModules.CopyTo(columns);
        layout.PlaceData(codewords, columns);
        ApplyMask(columns, version);
        RMQRFormatInfo.Place(columns, layout.Height, layout.Width, ecLevel, version);
        return new QRCode(ModuleMatrix.FromColumns(columns, QRSymbolLayout.WordsPerColumn, layout.Height, layout.Width), version, QRCodeType.RMQR, ecLevel);
    }

    /// <summary>Flips the data modules that the mask selects: rMQR codes have a single mask.</summary>
    public static void ApplyMask(Span<ulong> columns, int version)
    {
        // Two threads may create the mask of a version at the same time: they get equal masks
        var mask = Volatile.Read(ref Masks[version]);
        if (mask is null)
        {
            mask = QRSymbolLayout.GetRMQR(version).CreateMask((row, column) => RMQRMatrixBuilder.GetMaskBit(column, row));
            Volatile.Write(ref Masks[version], mask);
        }

        for (var i = 0; i < columns.Length; i++)
        {
            columns[i] ^= mask[i];
        }
    }

    internal static byte[] AddErrorCorrection(byte[] dataCodewords, int version, ErrorCorrectionLevel ecLevel)
    {
        var result = new byte[RMQRVersion.GetTotalCodewords(version)];
        AddErrorCorrection(dataCodewords, version, ecLevel, result);
        return result;
    }

    private static void AddErrorCorrection(ReadOnlySpan<byte> dataCodewords, int version, ErrorCorrectionLevel ecLevel, Span<byte> result)
    {
        var (group1Blocks, group1DataCodewords, group2Blocks, group2DataCodewords, ecCodewordsPerBlock) = RMQRVersion.GetErrorCorrectionBlocks(version, ecLevel);
        ErrorCorrectionEncoder.AddErrorCorrection(dataCodewords, group1Blocks, group1DataCodewords, group2Blocks, group2DataCodewords, ecCodewordsPerBlock, result);
    }
}
