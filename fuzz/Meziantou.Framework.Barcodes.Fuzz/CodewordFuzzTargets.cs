using System.Text;
using Meziantou.Framework.Barcodes.Internal;
using Meziantou.Framework.Barcodes.Internal.Aztec;
using Meziantou.Framework.Barcodes.Internal.DataMatrix;
using Meziantou.Framework.Barcodes.Internal.Pdf417;
using Meziantou.Framework.Barcodes.Internal.RMQR;
using Meziantou.Framework.Fuzzing;

namespace Meziantou.Framework.Barcodes.Fuzz;

/// <summary>
/// The decoders read symbols whose error correction is valid but whose data codewords are arbitrary: random modules almost
/// never pass the error correction, and the encoders of the library only write some of the modes, shifts and designators.
/// The decoders must fail with <see cref="FormatException"/> only, and give the same result for a rotated or mirrored symbol.
/// </summary>
public static class CodewordFuzzTargets
{
    private const int Pdf417ByteLatch = 901;
    private const int Pdf417NumericLatch = 902;
    private const int Pdf417ByteLatchMultipleOf6 = 924;
    private const int Pdf417FirstFunctionCodeword = 900;
    private const int Pdf417MaxDataCodewords = 900;

    private static readonly string[] SeedTexts =
    [
        "Hello", "HELLO WORLD 12345", "hello world; a, b: c", "*ABC>123*\r", "@ABC^_@DEF", "0123456789012345678901234567890123", "café", "Ελληνικά 漢字",
        "01095212345432131725010110ABC123\u001D21XYZ", "\u0001\u007f\t",
    ];

    // The mode indicators of QR codes, the function codewords of Data Matrix, and the ones of PDF417 on two bytes
    private static readonly byte[][] CodewordTokens =
    [
        .. FuzzDictionary.Binary("\x10", "\x20", "\x30", "\x40", "\x50", "\x70", "\x80", "\x90", "\x71\xA4", "\xD1"),
        .. FuzzDictionary.Binary("\xE5", "\xE6", "\xE7", "\xE8", "\xE9", "\xEA", "\xEB", "\xEC", "\xED", "\xEE", "\xEF", "\xF0", "\xF1", "\xF1\x1B", "\xFE", "\x81"),
        .. Enumerable.Range(Pdf417FirstFunctionCodeword, 29).Select(GetPdf417Bytes),
    ];

    private static IEnumerable<(string Name, byte[] Data)> GetSeeds()
    {
        for (var index = 0; index < SeedTexts.Length; index++)
        {
            var text = SeedTexts[index];
            var bytes = Encoding.UTF8.GetBytes(text);
            foreach (var eci in (int?[])[null, 26])
            {
                var name = $"{index}-{(eci is null ? "none" : "eci")}";
                QRCodeSegment[] segments = eci is null ? [QRCodeSegment.CreateByte(bytes)] : [QRCodeSegment.CreateEci(eci.Value), QRCodeSegment.CreateByte(bytes)];
                yield return ($"codewords-qrcode-{name}", [0, 5, (byte)index, .. DataEncoder.Encode(segments, version: 6, (ErrorCorrectionLevel)(index % 4), structuredAppend: null)]);

                // The first size that holds the data
                var message = bytes.Select(value => (int)value).ToArray();
                for (var size = 0; size < DataMatrixSymbolSize.All.Count; size++)
                {
                    if (DataMatrixHighLevelEncoder.Encode(message, gs1: false, eci, DataMatrixSymbolSize.All[size].DataCodewords) is { } dataMatrix)
                    {
                        yield return ($"codewords-datamatrix-{name}", [1, (byte)size, (byte)index, .. dataMatrix.Select(value => (byte)value)]);
                        break;
                    }
                }

                var pdf417 = new List<int>();
                Pdf417HighLevelEncoder.Encode(bytes, eci, pdf417);
                yield return ($"codewords-pdf417-{name}", [2, (byte)(index * 3), (byte)index, .. pdf417.SelectMany(GetPdf417Bytes)]);

                var bits = AztecHighLevelEncoder.Encode(bytes, eci);
                yield return ($"codewords-aztec-{name}", [3, (byte)(8 + index), (byte)((8 - (bits.Count % 8)) % 8), .. PackBits(bits)]);

                var buffer = new BitBuffer();
                QRSymbolFormat.Write(buffer, segments, QRCodeType.RMQR, version: 32);
                yield return ($"codewords-rmqr-{name}", [4, 31, (byte)index, .. buffer.ToByteArray()]);
            }

            // A designator in the middle of the Byte and Numeric compactions
            yield return ($"codewords-pdf417-byte-eci-{index}", [5, (byte)index, (byte)(index * 7), .. bytes.SelectMany(value => GetPdf417Bytes(value * 3))]);
        }

        // The FNC1 mode indicators: GS1 element strings, whose separators are % in the alphanumeric mode, and industry data
        QRCodeSegment[] gs1 = [QRCodeSegment.Fnc1First, QRCodeSegment.CreateAlphanumeric("10AB%%C%21D"), QRCodeSegment.CreateByte("e\u001D17260101")];
        yield return ("codewords-qrcode-gs1", [0, 5, 0, .. DataEncoder.Encode(gs1, version: 6, ErrorCorrectionLevel.L, structuredAppend: null)]);
        foreach (var (kind, size, type, version, indicator, indicatorBits) in new (byte, byte, QRCodeType, int, int, int)[] { (0, 5, QRCodeType.Standard, 6, 9, 4), (4, 31, QRCodeType.RMQR, 32, 6, 3) })
        {
            var industry = new BitBuffer();
            industry.Append(indicator, indicatorBits);
            industry.Append('A' + 100, 8);
            QRSymbolFormat.Write(industry, gs1.AsSpan(1).ToArray(), type, version);
            yield return ($"codewords-{type}-fnc1-second", [kind, size, 0, .. industry.ToByteArray()]);
        }

        // The Hanzi mode, that the encoder does not write: the subset 1, and "你好" on 13 bits per character
        var hanzi = new BitBuffer();
        hanzi.Append(13, 4);
        hanzi.Append(1, 4);
        hanzi.Append(2, 8);
        hanzi.Append(((0xC4 - 0xA6) * 0x60) + 0xE3 - 0xA1, 13);
        hanzi.Append(((0xBA - 0xA6) * 0x60) + 0xC3 - 0xA1, 13);
        yield return ("codewords-qrcode-hanzi", [0, 5, 0, .. hanzi.ToByteArray()]);

        // "abcdef", an ECI designator, then "ghijkl" after a latch to the Byte compaction
        int[] byteGroup = [201, 387, 632, 146, 802];
        yield return ("codewords-pdf417-eci-in-bytes", [2, 2, 2, .. ((int[])[Pdf417ByteLatchMultipleOf6, .. byteGroup, 927, 26, .. byteGroup]).SelectMany(GetPdf417Bytes)]);
        yield return ("codewords-pdf417-eci-in-digits", [2, 2, 2, .. ((int[])[Pdf417NumericLatch, 1, 624, 434, 632, 282, 200, 927, 26, 1, 624, 434, 632, 282, 200]).SelectMany(GetPdf417Bytes)]);

        // A Macro PDF417 control block at the end of the data: the place of the symbol and the file identifier, then all the fields
        yield return ("codewords-pdf417-macro", [2, 2, 2, .. ((int[])[1, 89, 928, 111, 101, 17, 53]).SelectMany(GetPdf417Bytes)]);
        yield return ("codewords-pdf417-macro-fields", [2, 2, 2, .. ((int[])[Pdf417ByteLatch, 195, 169, 927, 26, 928, 111, 100, 1, 923, 0, 1, 923, 1, 111, 101, 923, 2, 11, 923, 3, 63, 923, 4, 125, 923, 5, 12, 200, 923, 6, 1, 400, 922]).SelectMany(GetPdf417Bytes)]);
    }

    [FuzzTarget("barcodes-decode-codewords")]
    [FuzzSeedSource(nameof(GetSeeds))]
    [FuzzDictionary(nameof(CodewordTokens))]
    internal static void DecodeCodewordsTarget(byte kind, byte size, byte options, ReadOnlySpan<byte> data)
    {
        switch (kind % 6)
        {
            case 0:
                CheckQRCode(CreateQRCode(1 + (size % 40), (ErrorCorrectionLevel)(options % 4), (options >> 2) % 8, data));
                break;

            case 1:
                CheckBarcode2D(CreateDataMatrix(DataMatrixSymbolSize.All[size % DataMatrixSymbolSize.All.Count], data), Barcode2DType.DataMatrix, options);
                break;

            case 2:
                if (CreatePdf417(ReadPdf417Codewords(data), size, options) is { } pdf417)
                {
                    CheckBarcode2D(pdf417, Barcode2DType.Pdf417, options);
                }

                break;

            case 3:
                CheckBarcode2D(CreateAztec(compact: (size & 0x80) is not 0, size & 0x7F, droppedBitCount: options % 8, data), Barcode2DType.Aztec, options >> 3);
                break;

            case 4:
                CheckQRCode(CreateRMQRCode(1 + (size % 32), (options & 1) is 0 ? ErrorCorrectionLevel.M : ErrorCorrectionLevel.H, data));
                break;

            default:
                CheckEciInPdf417Compaction(ReadPdf417Codewords(data), size, options);
                break;
        }
    }

    private static void CheckQRCode(bool[,] modules)
    {
        QRDecodeFuzzTargets.CheckDecoding(modules);
        var decoded = QRCodeDecoder.TryDecode(modules, out var result);
        FuzzAssert.Equal(0, result?.CorrectedErrorCount ?? 0, "The number of corrected errors of an intact symbol");

        // The matrix of a QR code is upright, but the symbol can be mirrored when it is square
        var size = modules.GetLength(0);
        if (size != modules.GetLength(1))
            return;

        var transposed = new bool[size, size];
        for (var row = 0; row < size; row++)
        {
            for (var column = 0; column < size; column++)
            {
                transposed[row, column] = modules[column, row];
            }
        }

        // The error correction can accept a nearly empty symbol that is not in its orientation, after it changes codewords
        var mirroredDecoded = QRCodeDecoder.TryDecode(transposed, out var mirrored);
        FuzzAssert.True(!decoded || mirroredDecoded, "The mirrored symbol is not decoded");
        if (mirrored is { CorrectedErrorCount: 0 })
        {
            FuzzAssert.True(decoded, "The mirrored symbol is decoded, but not the symbol");
            FuzzAssert.Equal((result!.Text, result.Version, result.IsGs1, result.ApplicationIndicator), (mirrored.Text, mirrored.Version, mirrored.IsGs1, mirrored.ApplicationIndicator), "The result of the mirrored symbol");
        }
    }

    private static void CheckBarcode2D(bool[,] modules, Barcode2DType type, int options)
    {
        QRDecodeFuzzTargets.CheckDecoding(modules, type);

        var decoded = Barcode2DDecoder.TryDecode(modules, type, out var result);
        var rotatedDecoded = Barcode2DDecoder.TryDecode(MatrixTransforms.Apply(modules, 1 + (options % 3)), type, out var rotated);
        FuzzAssert.Equal(decoded, rotatedDecoded, "Whether the rotated symbol is decoded");
        if (decoded)
        {
            FuzzAssert.Equal((result!.Text, result.EciAssignmentNumber, result.IsGs1), (rotated!.Text, rotated.EciAssignmentNumber, rotated.IsGs1), "The result of the rotated symbol");
            FuzzAssert.True(result.Bytes.Span.SequenceEqual(rotated.Bytes.Span), "The bytes of the rotated symbol");
            FuzzAssert.Equal(0, result.CorrectedErrorCount, "The number of corrected errors of an intact symbol");
        }
    }

    // An ECI designator declares a character set: it changes neither the compaction mode nor the bytes around it
    private static void CheckEciInPdf417Compaction(List<int> values, byte size, byte options)
    {
        var latch = (size % 3) switch
        {
            0 => Pdf417ByteLatch,
            1 => Pdf417ByteLatchMultipleOf6,
            _ => Pdf417NumericLatch,
        };

        List<int> codewords = [latch, .. values.Select(value => value % Pdf417FirstFunctionCodeword)];

        // A designator ends a group of 15 codewords of the Numeric compaction
        var position = options % codewords.Count;
        if (latch is Pdf417NumericLatch)
        {
            position -= position % 15;
        }

        List<int> withDesignator = [.. codewords[..(1 + position)], 927, 26, .. codewords[(1 + position)..]];
        if (CreatePdf417(codewords, size, options) is not { } modules || CreatePdf417(withDesignator, size, options) is not { } modulesWithDesignator)
            return;

        var decoded = Barcode2DDecoder.TryDecode(modules, Barcode2DType.Pdf417, out var result);
        FuzzAssert.Equal(decoded, Barcode2DDecoder.TryDecode(modulesWithDesignator, Barcode2DType.Pdf417, out var other), "Whether the symbol with a designator is decoded");
        if (decoded)
        {
            FuzzAssert.True(result!.Bytes.Span.SequenceEqual(other!.Bytes.Span), "An ECI designator changes the bytes");
            FuzzAssert.Equal(26, other.EciAssignmentNumber, "The ECI assignment number");
        }
    }

    private static bool[,] CreateQRCode(int version, ErrorCorrectionLevel level, int maskPattern, ReadOnlySpan<byte> data)
    {
        var builder = new MatrixBuilder(version);
        builder.PlaceFunctionPatternsAndData(ErrorCorrectionEncoder.AddErrorCorrection(Resize(data, QRCodeVersion.GetDataCodewords(version, level)), version, level));
        builder.ApplyMask(maskPattern);
        builder.PlaceFormatInfo(level, maskPattern);
        return builder.Modules;
    }

    private static bool[,] CreateRMQRCode(int version, ErrorCorrectionLevel level, ReadOnlySpan<byte> data)
    {
        var builder = new RMQRMatrixBuilder(version);
        builder.Build(RMQREncoder.AddErrorCorrection(Resize(data, RMQRVersion.GetDataCodewords(version, level)), version, level), level);
        return builder.Modules;
    }

    private static bool[,] CreateDataMatrix(DataMatrixSymbolSize size, ReadOnlySpan<byte> data)
    {
        const int Pad = 129;
        var codewords = new List<int>(size.DataCodewords);
        for (var i = 0; i < size.DataCodewords; i++)
        {
            codewords.Add(i < data.Length ? data[i] : Pad);
        }

        return DataMatrixEncoder.BuildMatrix(size, DataMatrixEncoder.AddErrorCorrection(size, codewords));
    }

    private static bool[,]? CreatePdf417(List<int> codewords, byte size, byte options)
    {
        try
        {
            // The first codeword is the length of the data
            return Pdf417Encoder.EncodeCodewords([0, .. codewords], new Pdf417Options { Columns = 1 + (size % 30), SecurityLevel = options % 4, RowHeight = 1 });
        }
        catch (InvalidOperationException)
        {
            // The codewords do not fit
            return null;
        }
    }

    private static bool[,] CreateAztec(bool compact, int layersValue, int droppedBitCount, ReadOnlySpan<byte> data)
    {
        var layers = 1 + (layersValue % (compact ? 4 : 32));
        var wordSize = AztecEncoder.GetWordSize(layers);
        var bits = new AztecBitList();
        foreach (var value in data)
        {
            bits.Append(value, 8);
        }

        if (data.Length > 0)
        {
            var shorter = new AztecBitList();
            for (var i = 0; i < bits.Count - droppedBitCount; i++)
            {
                shorter.Append(bits[i] ? 1 : 0, 1);
            }

            bits = shorter;
        }

        // A symbol has one data codeword or more, up to 64 in a compact symbol, and 3 error correction codewords or more
        var words = AztecEncoder.StuffBits(bits, wordSize);
        if (words.Length is 0)
        {
            words = [1];
        }

        var maximumWordCount = Math.Min((AztecEncoder.GetTotalBits(compact, layers) / wordSize) - 3, compact ? 64 : 2048);
        return AztecEncoder.CreateMatrix(compact, layers, words[..Math.Min(words.Length, maximumWordCount)], wordSize);
    }

    private static List<int> ReadPdf417Codewords(ReadOnlySpan<byte> data)
    {
        var codewords = new List<int>();
        while (!data.IsEmpty && codewords.Count < Pdf417MaxDataCodewords)
        {
            codewords.Add(((FuzzReader.ReadByte(ref data) << 8) | FuzzReader.ReadByte(ref data)) % 929);
        }

        return codewords;
    }

    private static byte[] GetPdf417Bytes(int codeword) => [(byte)(codeword >> 8), (byte)codeword];

    private static byte[] PackBits(AztecBitList bits)
    {
        var result = new byte[(bits.Count + 7) / 8];
        for (var i = 0; i < bits.Count; i++)
        {
            result[i / 8] |= (byte)(bits[i] ? 0x80 >> (i % 8) : 0);
        }

        return result;
    }

    // The bytes past the end are 0: the terminator of a QR code
    private static byte[] Resize(ReadOnlySpan<byte> data, int length)
    {
        var result = new byte[length];
        data[..Math.Min(data.Length, length)].CopyTo(result);
        return result;
    }
}
