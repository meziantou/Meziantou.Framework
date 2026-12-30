using System.Buffers;

namespace Meziantou.Framework.Barcodes.Internal;

internal static class DataEncoder
{
    /// <summary>The number of bits of a structured append header: the mode indicator, the position, the count and the parity.</summary>
    public const int StructuredAppendBitCount = 4 + 4 + 4 + 8;

    /// <summary>Gets the data codewords of a standard QR code that holds the segments, after a structured append header when <paramref name="structuredAppend"/> is set.</summary>
    public static byte[] Encode(IReadOnlyList<QRCodeSegment> segments, int version, ErrorCorrectionLevel ecLevel, QRCodeStructuredAppend? structuredAppend)
    {
        var buffer = new BitBuffer();
        Write(buffer, segments, version, structuredAppend);
        DataEncoderHelper.AddTerminatorAndPadding(buffer, QRCodeVersion.GetDataCodewords(version, ecLevel) * 8, terminatorMaxBits: 4);
        return buffer.ToByteArray();
    }

    /// <summary>Creates the standard QR code that holds the segments, after a structured append header when <paramref name="structuredAppend"/> is set.</summary>
    public static QRCode CreateQRCode(IReadOnlyList<QRCodeSegment> segments, int version, ErrorCorrectionLevel ecLevel, QRCodeStructuredAppend? structuredAppend)
    {
        var bytes = RentBuffer(version);
        var buffer = new BitBuffer(bytes);
        Write(buffer, segments, version, structuredAppend);
        var result = CreateQRCode(buffer, version, ecLevel, structuredAppend);
        ArrayPool<byte>.Shared.Return(bytes);
        return result;
    }

    /// <summary>Creates the standard QR code that holds the segments of a text, after an ECI designator when <paramref name="eciAssignmentNumber"/> is set.</summary>
    public static QRCode CreateQRCode(string text, ReadOnlySpan<QRSegment> segments, int? eciAssignmentNumber, int version, ErrorCorrectionLevel ecLevel)
    {
        var bytes = RentBuffer(version);
        var buffer = new BitBuffer(bytes);
        if (eciAssignmentNumber is { } number)
        {
            buffer.Append((int)EncodingMode.Eci, 4);
            AppendEciDesignator(buffer, number);
        }

        foreach (var segment in segments)
        {
            DataEncoderHelper.WriteSegment(buffer, text.AsSpan(segment.Start, segment.Length), segment.Mode, QRCodeType.Standard, version);
        }

        var result = CreateQRCode(buffer, version, ecLevel, structuredAppend: null);
        ArrayPool<byte>.Shared.Return(bytes);
        return result;
    }

    private static byte[] RentBuffer(int version) => ArrayPool<byte>.Shared.Rent(QRCodeVersion.GetTotalCodewords(version) + sizeof(ulong));

    private static QRCode CreateQRCode(BitBuffer data, int version, ErrorCorrectionLevel ecLevel, QRCodeStructuredAppend? structuredAppend)
    {
        var dataLength = QRCodeVersion.GetDataCodewords(version, ecLevel);
        var totalLength = QRCodeVersion.GetTotalCodewords(version);
        DataEncoderHelper.AddTerminatorAndPadding(data, dataLength * 8, terminatorMaxBits: 4);

        var bytes = ArrayPool<byte>.Shared.Rent(dataLength + totalLength + QRSymbolLayout.CodewordPadding);
        var dataCodewords = bytes.AsSpan(0, dataLength);
        var codewords = bytes.AsSpan(dataLength, totalLength + QRSymbolLayout.CodewordPadding);
        data.CopyTo(dataCodewords);
        ErrorCorrectionEncoder.AddErrorCorrection(dataCodewords, version, ecLevel, codewords[..totalLength]);
        var modules = MaskEvaluator.BuildMatrix(codewords, version, ecLevel);
        ArrayPool<byte>.Shared.Return(bytes);
        return new QRCode(modules, version, QRCodeType.Standard, ecLevel, structuredAppend);
    }

    private static void Write(BitBuffer buffer, IReadOnlyList<QRCodeSegment> segments, int version, QRCodeStructuredAppend? structuredAppend)
    {
        if (structuredAppend is not null)
        {
            // ISO/IEC 18004, 8.3: the position and the count minus 1 on 4 bits each, then the parity of the whole data
            buffer.Append((int)EncodingMode.StructuredAppend, 4);
            buffer.Append(structuredAppend.Index, 4);
            buffer.Append(structuredAppend.Count - 1, 4);
            buffer.Append(structuredAppend.Parity, 8);
        }

        QRSymbolFormat.Write(buffer, segments, QRCodeType.Standard, version);
    }

    /// <summary>Gets the number of bits of an ECI header: the mode indicator, whose size depends on the type of symbol, and the designator of 1 to 3 bytes.</summary>
    public static int GetEciBitCount(int assignmentNumber, int modeIndicatorBits)
    {
        return modeIndicatorBits + assignmentNumber switch
        {
            < 128 => 8,
            < 16384 => 16,
            _ => 24,
        };
    }

    /// <summary>Gets the number of bits of an ECI header in a standard QR code.</summary>
    public static int GetEciBitCount(int assignmentNumber) => GetEciBitCount(assignmentNumber, modeIndicatorBits: 4);

    // ISO/IEC 18004, 7.4.3.2: 0bbbbbbb, 10bbbbbb bbbbbbbb, or 110bbbbb bbbbbbbb bbbbbbbb
    public static void AppendEciDesignator(BitBuffer buffer, int assignmentNumber)
    {
        switch (assignmentNumber)
        {
            case < 128:
                buffer.Append(assignmentNumber, 8);
                break;
            case < 16384:
                buffer.Append(0b10, 2);
                buffer.Append(assignmentNumber, 14);
                break;
            default:
                buffer.Append(0b110, 3);
                buffer.Append(assignmentNumber, 21);
                break;
        }
    }
}
