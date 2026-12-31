using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using Meziantou.Framework.Barcodes.Internal;
using Meziantou.Framework.Barcodes.Internal.MicroQR;
using Meziantou.Framework.Barcodes.Internal.Pdf417;
using Meziantou.Framework.Barcodes.Internal.RMQR;
using Meziantou.Framework.Fuzzing;
using Meziantou.Framework.Imaging;
using Meziantou.Framework.Imaging.Barcodes;
using Meziantou.Framework.Imaging.Drawing;
using Meziantou.Framework.VectorGraphics;

namespace Meziantou.Framework.Barcodes.Fuzz;

/// <summary>
/// The encoders must reject invalid data with an <see cref="ArgumentException"/> only, or data that does not fit with an
/// <see cref="InvalidOperationException"/>. A symbol must have the size of a valid version, its function patterns and a
/// format information that decodes (checked by an independent BCH decoder) to its version and error correction level;
/// the human-readable text of a barcode carries the check digits recomputed here; every renderer must agree with the
/// module matrix; the payload builders must escape their fields so that a parser gets them back; the canvas drawing must
/// cover the rectangle it measures, and nothing else.
/// </summary>
public static class BarcodesFuzzTargets
{
    private static readonly string[] Tokens =
    [
        "0123456789", "000", "99999999", "ABCDEFGHIJKLMNOPQRSTUVWXYZ", " $%*+-./:", "HELLO WORLD", "hello", "https://", "www.", ".com",
        "é", "ß", "€", "漢字", "日本", "ｱｲｳ", "😀", "\uFEFF", "\0", "\r\n", "\t", "\u0080", "ÿ",
        "WIFI:", "T:WPA;", "S:", "P:", ";;", "\\;", "\\:", "\\,", "\\\\", "BEGIN:VCARD", "MECARD:", "mailto:", "?subject=", "&body=", "smsto:", "tel:+",
        "otpauth://totp/", "bitcoin:", "BCD", "geo:", "+12", "12345",
    ];

    private static readonly (int Height, int Width)[] RMQRSizes =
    [
        (7, 43), (7, 59), (7, 77), (7, 99), (7, 139),
        (9, 43), (9, 59), (9, 77), (9, 99), (9, 139),
        (11, 27), (11, 43), (11, 59), (11, 77), (11, 99), (11, 139),
        (13, 27), (13, 43), (13, 59), (13, 77), (13, 99), (13, 139),
        (15, 43), (15, 59), (15, 77), (15, 99), (15, 139),
        (17, 43), (17, 59), (17, 77), (17, 99), (17, 139),
    ];

    private static readonly string[] QRSeedTexts =
    [
        "HELLO WORLD", "12345", "01234567", "https://www.meziantou.net/", "hello world", "漢字のテスト", "héllo wörld 😀", "A",
        "WIFI:T:WPA;S:MyNetwork;P:password123;;", "Mixed 0123456789 ÉÀ 漢字", new string('7', 300),
    ];

    private static readonly string[] BarcodeSeedTexts =
    [
        "ABC-123", "Hello 12345678", "5512345", "55123457", "590123412345", "4006381333931", "03600029145", "40156", "12345678", "1234-5678$:/.+",
    ];

    // The tokens of UPC-E numbers, GTINs and GS1 element strings: application identifiers, separators and the
    // characters of the general-purpose modes of GS1 DataBar Expanded
    private static readonly string[] Gs1DataBarTokens =
    [
        "0", "1", "9", "00000", "0123456", "04252614", "0950110153000", "09501101530003", "2001234567890", "1999999999999",
        "01\0", "10\0", "17\0", "21\0", "90\0", "3103\0", "3202\0", "3203\0", "3922\0", "3932\0", "11\0", "13\0", "15\0", "17\0", "8200\0",
        "\0", "ABCXYZ", "abcxyz", "*,-./", "!\"%&'()+:;<=>?_", "991231", "250101", "001750",
    ];

    // The decoder reads the text of the barcode back, from its modules and from scaled scan lines read from the right.
    // A symbol of GS1 element strings does not encode where an application identifier ends: the decoder splits the data
    // with the dictionary, so an identifier that is not in it is read as the identifiers it finds there (AI 4252 and the
    // data 61 are read as AI 425 and 261), or the data is read as is.
    private static void CheckLinearDecoding(Barcode barcode, List<Gs1Element>? gs1Elements = null)
    {
        var text = barcode.Text;
        if (gs1Elements is not null)
        {
            var data = Gs1ElementStrings.Concatenate([.. gs1Elements], separator: '\u001D', nameof(gs1Elements));
            text = Gs1ElementStrings.FormatHumanReadable(data) ?? data;
        }

        // An EAN-13 symbol whose first digit is 0 is a UPC-A symbol, a single-row GS1 DataBar Expanded Stacked symbol is GS1 DataBar Expanded
        var (expectedType, expectedText) = barcode.Type switch
        {
            BarcodeType.Ean13 when text[0] == '0' => (BarcodeType.UpcA, text[1..]),
            BarcodeType.Gs1DataBarExpandedStacked when barcode.Height == 34 => (BarcodeType.Gs1DataBarExpanded, text),
            _ => (barcode.Type, text),
        };

        if (barcode.Width > 20000)
            return;

        var result = BarcodeDecoder.Decode(barcode);
        FuzzAssert.Equal((expectedType, expectedText), (result.Type, result.Text), "The decoded barcode");

        var lines = new List<int[]>();
        for (var row = 0; row < barcode.Height; row++)
        {
            var runs = new List<int> { 30 };
            for (var column = barcode.Width - 1; column >= 0; column--)
            {
                if (barcode[row, column] != (runs.Count % 2 == 0))
                {
                    runs.Add(0);
                }

                runs[^1] += 3;
            }

            if (runs.Count % 2 == 0)
            {
                runs.Add(30);
            }
            else
            {
                runs[^1] += 30;
            }

            lines.Add([.. runs]);
        }

        FuzzAssert.True(BarcodeDecoder.DecodeScanLines(lines).Any(result => result.Text == expectedText), "The scan lines of the barcode, read from the right, do not decode to its text");
    }

    // The UPC-E numbers and GTINs of the unit tests, then element strings: application identifier and data, separated by NUL
    private static readonly string[] Gs1DataBarSeedTexts =
    [
        "0425261", "04252614", "425261", "04210000526", "0123456", "1234567", "03600000029", "0180432",
        "0950110153001", "09501101530003", "2001234567890", "1501234567890", "0658200098646", "0000001979845", "9999999999999",
        "01\098898765432106\03202\0012345\015\0991231", "01\090012345678908\03103\0001750", "01\090012345678908\03922\0795",
        "01\090012345678908\03932\00401234\021\0XY", "01\009501101530003\017\0250101\010\0ABC123", "10\012", "21\0abc-DEF/12345%xyz",
        "8200\0http://example.com/abc", "90\00123456789ABCDEFGHIJ0123456789",
    ];

    private static readonly string[] Barcode2DSeedTexts =
    [
        "Hello", "123456", "0123456789012345678901234567890123456789", "HELLO WORLD", "hello world", "Abc 123 xyz", "https://www.meziantou.net/",
        "*ABC>123*", "\r*>\r", "@ABC^_", "café", "Ελληνικά 漢字 😀", "\u0001\u007f\u0080\u00ff", new string('a', 200), new string('7', 400),
        "01095212345432131725010110ABC123", "10ABC\u001D21XY",
    ];

    // Characters that switch the encodation modes of Data Matrix: C40 and Text (uppercase, lowercase), X12 (*>\r), EDIFACT
    // (@^_), Base 256; of PDF417: the text sub-modes, numeric runs of 13 digits; of Aztec: the punctuation pairs
    private static readonly string[] Barcode2DTokens = ["*", ">", "\r", "@", "^", "_", "ABC", "abc", "a1b2", "\u001D", "\u00e9", "\u0080", "\u00ff", "0000", ". ", ", ", ": ", "\t", "\n", ";", "{", "|", "1234567890123"];

    private static readonly string[] Code39Alphabet = ["0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZ-. $/+%"];

    private static readonly double[] ModuleSizes = [1, 2, 3, 0.5, 1.5, 2.6, 4, 7.3, 0.1, 0, -1, double.NaN, double.PositiveInfinity, 1e7];

    private static readonly double[] FontSizes = [14, 8, 30, 0.5, 200, 0, -1, double.NaN, 1e6];

    private static IEnumerable<(string Name, byte[] Data)> GetQRCodeSeeds() => QRSeedTexts.SelectMany((text, index) => new[] { 0, 1, 2 }.Select(type => FuzzSeed.FromText($"qrcode-{index}-{type}", [(byte)type, (byte)index], text)));

    private static IEnumerable<(string Name, byte[] Data)> GetLinearSeeds() => Enumerable.Range(0, 8).SelectMany(type => BarcodeSeedTexts.Select((text, index) => FuzzSeed.FromText($"linear-{type}-{index}", [(byte)type, (byte)index], text)));

    private static IEnumerable<(string Name, byte[] Data)> GetBarcode2DSeeds() => Enumerable.Range(0, 3).SelectMany(type => Barcode2DSeedTexts.SelectMany((text, index) => new[] { 0, 0x0A, 0x1A, 0x5A, 0xA5 }.Select(options => FuzzSeed.FromText($"2d-{type}-{index}-{options}", [(byte)type, (byte)options, (byte)index], text))));

    private static IEnumerable<(string Name, byte[] Data)> GetDrawSeeds() => Enumerable.Range(0, 12).Select(kind => ($"draw-{kind}", (byte[])[(byte)kind, (byte)(kind % 8), (byte)(kind * 37), (byte)(kind * 11), (byte)(kind % 3), .. FuzzText.Encode(kind < 3 ? "HELLO" : "12345678")]));

    private static readonly byte[][] MaskPenaltyTokens = FuzzDictionary.Binary("\x5D", "\xBA", "\x05\xD0", "\x0B\xA0", "\x00\x00", "\xFF\xFF", "\x55", "\xAA");

    private static IEnumerable<(string Name, byte[] Data)> GetReedSolomonRemainderSeeds() => Enumerable.Range(0, 8).Select(index => ($"reed-solomon-{index}", (byte[])[(byte)(index * 9), .. Encoding.ASCII.GetBytes("HELLO WORLD 0123456789")]));

    private static readonly byte[][] ReedSolomonRemainderTokens = FuzzDictionary.Binary("\x00", "\xFF", "\x01");

    private static IEnumerable<(string Name, byte[] Data)> GetBinaryGaloisFieldErrorCorrectionSeeds() => Enumerable.Range(0, 12).Select(index => ($"binary-galois-field-{index}", (byte[])[(byte)index, (byte)(index * 13), .. Encoding.ASCII.GetBytes("HELLO WORLD 0123456789")]));

    private static readonly byte[][] BinaryGaloisFieldErrorCorrectionTokens = FuzzDictionary.Binary("\x00", "\xFF", "\x01");

    private static IEnumerable<(string Name, byte[] Data)> GetPdf417ErrorCorrectionSeeds() => Enumerable.Range(0, 9).Select(level => ($"pdf417-error-correction-{level}", (byte[])[(byte)level, .. Encoding.ASCII.GetBytes("HELLO WORLD 0123456789"), 0xFF, 0xFF, 0x03, 0xA0]));

    private static readonly byte[][] Pdf417ErrorCorrectionTokens = FuzzDictionary.Binary("\x00", "\xFF", "\x03\xA0", "\x08");

    private static IEnumerable<(string Name, byte[] Data)> GetBitBufferSeeds() => Enumerable.Range(0, 8).Select(index => ($"bit-buffer-{index}", (byte[])[(byte)(index * 5), .. Encoding.ASCII.GetBytes("HELLO WORLD 0123456789")]));

    private static readonly byte[][] BitBufferTokens = FuzzDictionary.Binary("\x00", "\xFF", "\x20", "\x08");

    // The first byte selects the size of the square matrix, from 1 to 177; the next bytes are the modules, row by row, 8 per
    // byte, repeated when the input is shorter than the matrix. The penalty must be the one of the straightforward rules,
    // and must not change when the matrix is transposed or mirrored (the rules treat rows and columns the same way, and the
    // two finder-like patterns are the reverse of each other).
    [FuzzTarget("barcodes-qrcode-mask-penalty")]
    [FuzzSeedSource(nameof(GetMaskPenaltySeeds))]
    [FuzzDictionary(nameof(MaskPenaltyTokens))]
    internal static void MaskPenaltyTarget(byte sizeByte, ReadOnlySpan<byte> data)
    {
        var size = 1 + (sizeByte % 177);
        var modules = new bool[size, size];
        var transposed = new bool[size, size];
        var mirrored = new bool[size, size];
        for (var i = 0; i < size * size && !data.IsEmpty; i++)
        {
            var bit = i % (data.Length * 8);
            var value = (data[bit / 8] & (0x80 >> (bit % 8))) is not 0;
            var (row, column) = (i / size, i % size);
            modules[row, column] = value;
            transposed[column, row] = value;
            mirrored[row, size - 1 - column] = value;
        }

        var penalty = MaskEvaluator.EvaluatePenalty(modules, size);
        FuzzAssert.Equal(GetReferenceMaskPenalty(modules, size), penalty, "The penalty of the matrix");
        FuzzAssert.Equal(penalty, MaskEvaluator.EvaluatePenalty(transposed, size), "The penalty of the transposed matrix");

        // The symbols that are evaluated at the same time do not depend on each other
        bool[][,] symbols = [modules, new bool[size, size], transposed, mirrored, modules, mirrored, new bool[size, size], transposed];
        var penalties = MaskEvaluator.EvaluatePenalties(symbols, size, maximumLanes: 1);
        FuzzAssert.Equal(penalty, penalties[0], "The penalty of the first symbol");
        foreach (var maximumLanes in (ReadOnlySpan<int>)[2, 4, 8])
        {
            FuzzAssert.True(penalties.AsSpan().SequenceEqual(MaskEvaluator.EvaluatePenalties(symbols, size, maximumLanes)), $"The penalties of {maximumLanes} symbols at a time");
        }

        FuzzAssert.Equal(penalty, MaskEvaluator.EvaluatePenalty(mirrored, size), "The penalty of the mirrored matrix");
    }

    private static IEnumerable<(string Name, byte[] Data)> GetMaskPenaltySeeds()
    {
        string[] texts = ["HELLO WORLD", "https://www.meziantou.net/", "日本語", new string('7', 300), string.Concat(Enumerable.Repeat("The quick brown fox jumps over the lazy dog. ", 40))];
        for (var index = 0; index < texts.Length; index++)
        {
            var qr = QRCode.Create(texts[index], ErrorCorrectionLevel.M);
            var bytes = new byte[1 + (((qr.Size * qr.Size) + 7) / 8)];
            bytes[0] = (byte)(qr.Size - 1);
            for (var i = 0; i < qr.Size * qr.Size; i++)
            {
                if (qr[i / qr.Size, i % qr.Size])
                {
                    bytes[1 + (i / 8)] |= (byte)(0x80 >> (i % 8));
                }
            }

            yield return ($"mask-penalty-{index}", bytes);
        }

        // Finder-like patterns (10111010000 and 00001011101) in rows of 11 and 22 modules
        yield return ("mask-penalty-finder-like", [10, 0b1011_1010, 0b0000_0000, 0b1011_1010]);
        yield return ("mask-penalty-finder-like-reversed", [21, 0b0000_1011, 0b1010_0000, 0b0101_1101]);
    }

    // ISO/IEC 18004, 7.8.3, as the specification describes it
    private static int GetReferenceMaskPenalty(bool[,] modules, int size)
    {
        var penalty = 0;
        var darkCount = 0;
        for (var i = 0; i < size; i++)
        {
            var rowRun = 1;
            var columnRun = 1;
            for (var j = 1; j <= size; j++)
            {
                if (j < size && modules[i, j] == modules[i, j - 1])
                {
                    rowRun++;
                }
                else
                {
                    penalty += rowRun >= 5 ? rowRun - 2 : 0;
                    rowRun = 1;
                }

                if (j < size && modules[j, i] == modules[j - 1, i])
                {
                    columnRun++;
                }
                else
                {
                    penalty += columnRun >= 5 ? columnRun - 2 : 0;
                    columnRun = 1;
                }
            }

            for (var j = 0; j < size; j++)
            {
                darkCount += modules[i, j] ? 1 : 0;
                if (i < size - 1 && j < size - 1 && modules[i, j] == modules[i, j + 1] && modules[i, j] == modules[i + 1, j] && modules[i, j] == modules[i + 1, j + 1])
                {
                    penalty += 3;
                }

                foreach (var pattern in (ReadOnlySpan<string>)["10111010000", "00001011101"])
                {
                    if (j + pattern.Length <= size && MatchesPattern(pattern, k => modules[i, j + k]))
                    {
                        penalty += 40;
                    }

                    if (i + pattern.Length <= size && MatchesPattern(pattern, k => modules[i + k, j]))
                    {
                        penalty += 40;
                    }
                }
            }
        }

        var darkPercent = darkCount * 100 / (size * size);
        var previousMultiple = darkPercent - (darkPercent % 5);
        return penalty + (Math.Min(Math.Abs(previousMultiple - 50), Math.Abs(previousMultiple + 5 - 50)) / 5 * 10);

        static bool MatchesPattern(string pattern, Func<int, bool> module)
        {
            for (var k = 0; k < pattern.Length; k++)
            {
                if (module(k) != (pattern[k] is '1'))
                    return false;
            }

            return true;
        }
    }

    // The first byte selects the degree of the generator (0 to 68, the most error correction codewords of a QR code block);
    // the rest is the data. The remainder must be the one of the polynomial long division.
    [FuzzTarget("barcodes-reed-solomon-remainder")]
    [FuzzSeedSource(nameof(GetReedSolomonRemainderSeeds))]
    [FuzzDictionary(nameof(ReedSolomonRemainderTokens))]
    internal static void ReedSolomonRemainderTarget(byte degreeByte, ReadOnlySpan<byte> data)
    {
        var degree = degreeByte % 69;
        var generator = GaloisField.GenerateGeneratorPolynomial(degree);
        var expected = new byte[degree];
        foreach (var value in data)
        {
            if (degree is 0)
                break;

            var factor = (byte)(value ^ expected[0]);
            Array.Copy(expected, 1, expected, 0, degree - 1);
            expected[^1] = 0;
            for (var j = 0; j < degree; j++)
            {
                expected[j] ^= GaloisField.Multiply(generator[j + 1], factor);
            }
        }

        var remainder = GaloisField.ComputeRemainder(data, degree);
        FuzzAssert.True(expected.AsSpan().SequenceEqual(remainder), "The remainder of the division by the generator");

        // Blocks of a few codewords, some of them with one more: their remainders are computed at the same time
        const int ShortBlockLength = 7;
        if (degree is 0 or > 32 || data.Length < ShortBlockLength)
            return;

        var blockCount = data.Length / ShortBlockLength;
        var longBlockCount = Math.Min(blockCount, data.Length % ShortBlockLength);
        data = data[..((blockCount * ShortBlockLength) + longBlockCount)];
        var remainders = new byte[blockCount * degree];
        GaloisField.ComputeRemainders(data, blockCount - longBlockCount, ShortBlockLength, longBlockCount, remainders, degree);
        for (var block = 0; block < blockCount; block++)
        {
            var length = ShortBlockLength + (block < blockCount - longBlockCount ? 0 : 1);
            FuzzAssert.True(GaloisField.ComputeRemainder(data[..length], degree).AsSpan().SequenceEqual(remainders.AsSpan(block * degree, degree)), $"The remainder of the block {block}");
            data = data[length..];
        }
    }

    // The first byte is the number of error correction codewords, and the second one the number of errors. Each error is 2 bytes:
    // its position and its value. The rest is the data. The vectors must correct, or reject, the same blocks as the decoder of
    // the other fields, which computes one coefficient at a time.
    [FuzzTarget("barcodes-qrcode-error-correction")]
    [FuzzSeedSource(nameof(GetQRCodeErrorCorrectionSeeds))]
    internal static void QRCodeErrorCorrectionTarget(byte errorCorrectionByte, byte errorCountByte, ReadOnlySpan<byte> bytes)
    {
        var errorCorrectionCount = 1 + (errorCorrectionByte % QRReedSolomonDecoder.MaximumErrorCorrectionCodewords);
        var errors = bytes[..(2 * Math.Min(errorCountByte % 20, bytes.Length / 2))];
        var data = bytes[errors.Length..].ToArray();
        if (data.Length is 0)
            return;

        data = data[..Math.Min(data.Length, QRReedSolomonDecoder.MaximumBlockLength - errorCorrectionCount)];
        byte[] codewords = [.. data, .. GaloisField.ComputeRemainder(data, errorCorrectionCount)];
        for (var i = 0; i < errors.Length; i += 2)
        {
            codewords[errors[i] % codewords.Length] ^= errors[i + 1];
        }

        var corrected = codewords.AsSpan(0, data.Length).ToArray();
        var difference = GaloisField.ComputeRemainder(corrected, errorCorrectionCount);
        for (var i = 0; i < difference.Length; i++)
        {
            difference[i] ^= codewords[data.Length + i];
        }

        if (!difference.AsSpan().ContainsAnyExcept((byte)0))
            return;

        var expected = Array.ConvertAll(codewords, codeword => (int)codeword);
        var expectedCount = ReedSolomonDecoder.Correct(BinaryGaloisField.QRCode256, expected, errorCorrectionCount, firstRoot: 0);
        FuzzAssert.Equal(expectedCount, QRReedSolomonDecoder.Correct(corrected, difference), "The number of corrected codewords");
        for (var i = 0; i < corrected.Length; i++)
        {
            FuzzAssert.Equal(expected[i], corrected[i], $"The codeword {i}");
        }

        if (errors.Length <= errorCorrectionCount)
        {
            FuzzAssert.True(corrected.AsSpan().SequenceEqual(data), "The data of a block that has few enough errors");
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetQRCodeErrorCorrectionSeeds()
    {
        foreach (var errorCorrectionCount in new[] { 2, 7, 10, 16, 17, 22, 30 })
        {
            foreach (var errorCount in new[] { 1, errorCorrectionCount / 2, (errorCorrectionCount / 2) + 1 })
            {
                var errors = Enumerable.Range(0, errorCount).SelectMany(i => new[] { (byte)(i * 3), (byte)(i + 1) });
                yield return ($"error-correction-{errorCorrectionCount}-{errorCount}", [(byte)(errorCorrectionCount - 1), (byte)errorCount, .. errors, .. Encoding.ASCII.GetBytes("HELLO WORLD 0123456789 HELLO WORLD 0123456789")]);
            }
        }
    }

    // The first byte selects the error correction level (0 to 8); the rest is the data, 2 bytes per codeword (0 to 928), at
    // most as many as a symbol holds with that level. The data followed by its error correction is a codeword of the
    // Reed-Solomon code: the correction finds no error.
    [FuzzTarget("barcodes-pdf417-error-correction")]
    [FuzzSeedSource(nameof(GetPdf417ErrorCorrectionSeeds))]
    [FuzzDictionary(nameof(Pdf417ErrorCorrectionTokens))]
    internal static void Pdf417ErrorCorrectionTarget(byte levelByte, ReadOnlySpan<byte> data)
    {
        var level = levelByte % 9;
        var errorCorrectionCount = Pdf417ErrorCorrection.GetCodewordCount(level);
        var codewords = new int[Math.Min(data.Length / 2, 928 - errorCorrectionCount) + errorCorrectionCount];
        var dataCount = codewords.Length - errorCorrectionCount;
        for (var i = 0; i < dataCount; i++)
        {
            codewords[i] = ((data[2 * i] << 8) | data[(2 * i) + 1]) % Pdf417ErrorCorrection.Modulus;
        }

        Pdf417ErrorCorrection.Encode(codewords.AsSpan(0, dataCount), level, codewords.AsSpan(dataCount));
        FuzzAssert.True(Array.TrueForAll(codewords, value => value is >= 0 and < Pdf417ErrorCorrection.Modulus), "An error correction codeword is not in GF(929)");
        FuzzAssert.Equal(0, Pdf417ErrorCorrection.Correct(codewords, errorCorrectionCount), "The error correction of the data is not a codeword of the code");
    }

    // The first byte selects the field (QR code, Data Matrix or one of the Aztec fields), the second one the degree of the
    // generator; the rest is the data, 2 bytes per codeword. The error correction must be the remainder of the polynomial
    // long division.
    [FuzzTarget("barcodes-binary-galois-field-error-correction")]
    [FuzzSeedSource(nameof(GetBinaryGaloisFieldErrorCorrectionSeeds))]
    [FuzzDictionary(nameof(BinaryGaloisFieldErrorCorrectionTokens))]
    internal static void BinaryGaloisFieldErrorCorrectionTarget(byte fieldByte, byte degreeByte, ReadOnlySpan<byte> data)
    {
        var field = (fieldByte % 6) switch
        {
            0 => BinaryGaloisField.QRCode256,
            1 => BinaryGaloisField.Field256,
            2 => BinaryGaloisField.Aztec16,
            3 => BinaryGaloisField.Aztec64,
            4 => BinaryGaloisField.Aztec1024,
            _ => BinaryGaloisField.Aztec4096,
        };
        var degree = 1 + (degreeByte % Math.Min(70, field.Size - 2));
        var codewords = new int[data.Length / 2];
        for (var i = 0; i < codewords.Length; i++)
        {
            codewords[i] = ((data[2 * i] << 8) | data[(2 * i) + 1]) & (field.Size - 1);
        }

        // (x - α^1)(x - α^2)...(x - α^degree), coefficients highest degree first
        var generator = new int[] { 1 };
        for (var i = 1; i <= degree; i++)
        {
            var next = new int[generator.Length + 1];
            for (var j = 0; j < generator.Length; j++)
            {
                next[j] ^= generator[j];
                next[j + 1] ^= field.Multiply(generator[j], field.Exp(i));
            }

            generator = next;
        }

        var expected = new int[degree];
        foreach (var value in codewords)
        {
            var factor = value ^ expected[0];
            Array.Copy(expected, 1, expected, 0, degree - 1);
            expected[^1] = 0;
            for (var j = 0; j < degree; j++)
            {
                expected[j] ^= field.Multiply(generator[j + 1], factor);
            }
        }

        var errorCorrection = new int[degree];
        field.ComputeErrorCorrection(codewords, errorCorrection);
        FuzzAssert.True(expected.AsSpan().SequenceEqual(errorCorrection), "The error correction is the remainder of the division by the generator");
    }

    // Groups of 5 bytes: a length of 0 to 32 bits, then a value of 32 bits whose low bits are appended. When the highest bit
    // of the length is set, the bytes that follow the group are appended too, up to 31 of them. The bytes of the buffer must
    // be the bits appended one at a time, most significant first.
    [FuzzTarget("barcodes-bit-buffer")]
    [FuzzSeedSource(nameof(GetBitBufferSeeds))]
    [FuzzDictionary(nameof(BitBufferTokens))]
    internal static void BitBufferTarget(ReadOnlySpan<byte> data)
    {
        var buffer = new BitBuffer();
        var expected = new List<bool>();
        while (data.Length >= 5)
        {
            var bitCount = (data[0] & 0x7F) % 33;
            var byteCount = (data[0] & 0x80) is 0 ? 0 : Math.Min(data[1] % 32, data.Length - 5);
            var value = BinaryPrimitives.ReadInt32LittleEndian(data[1..5]);
            var bytes = data.Slice(5, byteCount);
            data = data[(5 + byteCount)..];
            buffer.Append(value, bitCount);
            for (var bit = bitCount - 1; bit >= 0; bit--)
            {
                expected.Add(((value >> bit) & 1) is 1);
            }

            buffer.Append(bytes);
            foreach (var b in bytes)
            {
                for (var bit = 7; bit >= 0; bit--)
                {
                    expected.Add(((b >> bit) & 1) is 1);
                }
            }
        }

        var result = buffer.ToByteArray();
        FuzzAssert.Equal(expected.Count, buffer.BitCount, "The number of bits");
        FuzzAssert.Equal((expected.Count + 7) / 8, result.Length, "The number of bytes");
        for (var i = 0; i < expected.Count; i++)
        {
            FuzzAssert.Equal(expected[i], (result[i / 8] & (0x80 >> (i % 8))) is not 0, $"The bit {i}");
        }

        for (var i = expected.Count; i < result.Length * 8; i++)
        {
            FuzzAssert.True((result[i / 8] & (0x80 >> (i % 8))) is 0, $"The padding bit {i} is set");
        }
    }

    // The first byte selects the type of symbol, and the second one its version; the next bytes are the modules, 8 per byte,
    // repeated when the input is shorter than the symbol. The columns must hold the modules of the matrix, the codewords must
    // be the ones that the matrix builders read module by module, and must give the data modules back.
    [FuzzTarget("barcodes-qrcode-symbol-layout")]
    [FuzzSeedSource(nameof(GetSymbolLayoutSeeds))]
    [FuzzDictionary(nameof(MaskPenaltyTokens))]
    internal static void SymbolLayoutTarget(byte typeByte, byte versionByte, ReadOnlySpan<byte> data)
    {
        var type = (QRCodeType)(typeByte % 3);
        var version = 1 + (versionByte % (type switch { QRCodeType.Standard => 40, QRCodeType.MicroQR => 4, _ => 32 }));
        var layout = type switch
        {
            QRCodeType.Standard => QRSymbolLayout.Get(version),
            QRCodeType.MicroQR => QRSymbolLayout.GetMicroQR(version),
            _ => QRSymbolLayout.GetRMQR(version),
        };

        var modules = new bool[layout.Height, layout.Width];
        for (var i = 0; i < modules.Length && !data.IsEmpty; i++)
        {
            var bit = i % (data.Length * 8);
            modules[i / layout.Width, i % layout.Width] = (data[bit / 8] & (0x80 >> (bit % 8))) is not 0;
        }

        var matrix = ModuleMatrix.FromArray(modules);
        var copy = matrix.ToArray();
        for (var row = 0; row < layout.Height; row++)
        {
            for (var column = 0; column < layout.Width; column++)
            {
                FuzzAssert.Equal(modules[row, column], matrix[row, column], $"The module {row}, {column} of the matrix");
                FuzzAssert.Equal(modules[row, column], copy[row, column], $"The module {row}, {column} of the array");
            }
        }

        var columns = new ulong[layout.Width * QRSymbolLayout.WordsPerColumn];
        ModuleMatrix.ReadColumns(modules, columns, QRSymbolLayout.WordsPerColumn);
        if (type is QRCodeType.MicroQR && version % 2 is 1)
        {
            // The decoder expands the data codeword of 4 bits
            var actualCodewords = new byte[MicroQRVersion.GetTotalCodewords(version)];
            var builder = new MicroQRMatrixBuilder(version);
            builder.PlaceFunctionPatternsAndData([], ErrorCorrectionLevel.L);
            Array.Copy(modules, builder.Modules, modules.Length);
            builder.ApplyMask(versionByte / 4 % 4);
            MicroQREncoder.ReadCodewords(modules, version, ErrorCorrectionLevel.L, versionByte / 4 % 4, actualCodewords);
            FuzzAssert.True(builder.ReadDataBits(ErrorCorrectionLevel.L).AsSpan().SequenceEqual(actualCodewords), "The codewords of a symbol that has a codeword of 4 bits");
            return;
        }

        var codewords = new byte[type switch { QRCodeType.Standard => QRCodeVersion.GetTotalCodewords(version), QRCodeType.MicroQR => MicroQRVersion.GetTotalCodewords(version), _ => RMQRVersion.GetTotalCodewords(version) }];
        layout.ReadData(columns, codewords);
        FuzzAssert.True(ReadCodewords(type, version, modules).AsSpan().SequenceEqual(codewords), "The codewords that the matrix builder reads");

        var placed = new ulong[columns.Length];
        layout.PlaceData([.. codewords, .. new byte[QRSymbolLayout.CodewordPadding]], placed);
        var actual = new byte[codewords.Length];
        layout.ReadData(placed, actual);
        FuzzAssert.True(codewords.AsSpan().SequenceEqual(actual), "The codewords of the placed data");
        for (var i = 0; i < placed.Length; i++)
        {
            FuzzAssert.Equal(0UL, placed[i] & ~layout.DataModules[i], $"The modules that hold no data in the word {i}");
        }
    }

    // The matrix builder of rMQR codes removes the mask, which the other ones do not
    private static byte[] ReadCodewords(QRCodeType type, int version, bool[,] modules)
    {
        switch (type)
        {
            case QRCodeType.Standard:
                var builder = new MatrixBuilder(version);
                builder.PlaceFunctionPatternsAndData([]);
                Array.Copy(modules, builder.Modules, modules.Length);
                return builder.ReadDataBits(QRCodeVersion.GetTotalCodewords(version));

            case QRCodeType.MicroQR:
                var microBuilder = new MicroQRMatrixBuilder(version);
                microBuilder.PlaceFunctionPatternsAndData([], ErrorCorrectionLevel.L);
                Array.Copy(modules, microBuilder.Modules, modules.Length);
                return microBuilder.ReadDataBits(ErrorCorrectionLevel.L);

            default:
                var masked = new bool[modules.GetLength(0), modules.GetLength(1)];
                for (var row = 0; row < modules.GetLength(0); row++)
                {
                    for (var column = 0; column < modules.GetLength(1); column++)
                    {
                        masked[row, column] = modules[row, column] ^ RMQRMatrixBuilder.GetMaskBit(column, row);
                    }
                }

                return new RMQRMatrixBuilder(version).ReadDataBits(masked);
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetSymbolLayoutSeeds()
    {
        foreach (var version in (int[])[1, 2, 7, 14, 27, 40])
        {
            yield return ($"symbol-layout-qr-{version}", [0, (byte)(version - 1), .. Encoding.ASCII.GetBytes("HELLO WORLD")]);
        }

        for (var version = 1; version <= 4; version++)
        {
            yield return ($"symbol-layout-micro-qr-{version}", [1, (byte)(version - 1), 0x5A, 0xC3, 0x7E]);
        }

        for (var version = 1; version <= 32; version += 5)
        {
            yield return ($"symbol-layout-rmqr-{version}", [2, (byte)(version - 1), 0x5A, 0xC3, 0x7E]);
        }
    }

    [FuzzTarget("barcodes-qrcode")]
    [FuzzSeedSource(nameof(GetQRCodeSeeds))]
    [FuzzDictionary(nameof(Tokens))]
    internal static void QRCodeTarget(byte typeByte, byte levelByte, string text)
    {
        var type = (QRCodeType)(typeByte % 3);
        var level = (ErrorCorrectionLevel)(levelByte % 4);
        if (!TryCreateQRCode(type, text, level, out var qr))
            return;

        FuzzAssert.Equal(type, qr.Type, "The QR code type");
        CheckSize(qr);
        CheckFinderPattern(qr);
        CheckFormatInformation(qr, level);

        // The decoder reads the text back, also with a damaged module, which the error correction fixes (M1 only detects errors)
        var expectedText = Encoding.UTF8.GetString(Encoding.UTF8.GetBytes(text));
        var decoded = QRCodeDecoder.Decode(qr);
        FuzzAssert.Equal(expectedText, decoded.Text, "The decoded text");
        FuzzAssert.Equal((qr.Type, qr.Version, qr.ErrorCorrectionLevel, 0), (decoded.Type, decoded.Version, decoded.ErrorCorrectionLevel, decoded.CorrectedErrorCount), "The decoded symbol parameters");
        var damaged = QRDecodeFuzzTargets.GetModules(qr);
        var hash = 17u;
        foreach (var c in text)
        {
            hash = (hash * 31) + c;
        }

        var damagedRow = (int)(hash % (uint)qr.Height);
        var damagedColumn = (int)((hash / 7919) % (uint)qr.Width);
        damaged[damagedRow, damagedColumn] = !damaged[damagedRow, damagedColumn];
        if (QRCodeDecoder.TryDecode(damaged, out var repaired) || !(qr.Type is QRCodeType.MicroQR && qr.Version is 1))
        {
            FuzzAssert.True(repaired is not null && repaired.Text == expectedText, $"A damaged module at ({damagedRow}, {damagedColumn}) gives '{repaired?.Text}'");
        }

        // The encoding is deterministic
        TryCreateQRCode(type, text, level, out var other);
        FuzzAssert.True(other is not null && SameModules(qr, other), "Encoding the same data twice gives different symbols");

        // The segments of different modes never take more room than the whole text in one byte segment
        QRCode? byteSegment = null;
        try
        {
            QRCodeSegment[] segments = [QRCodeSegment.CreateByte(text)];
            byteSegment = type switch
            {
                QRCodeType.MicroQR => QRCode.CreateMicroQR(segments, level),
                QRCodeType.RMQR => QRCode.CreateRMQR(segments, level),
                _ => QRCode.Create(segments, level),
            };
        }
        catch (InvalidOperationException)
        {
            // The byte segment does not fit
        }

        FuzzAssert.True(byteSegment is null || qr.Width * qr.Height <= byteSegment.Width * byteSegment.Height, $"The symbol of the text ({qr.Width}x{qr.Height}) is larger than the one of a single byte segment ({byteSegment?.Width}x{byteSegment?.Height})");

        if (type is QRCodeType.RMQR)
        {
            CheckRMQRCodeWithEci(text, level, expectedText);
        }

        // The renderers agree with the module matrix
        using var image = qr.ToImage(new QRCodeRenderOptions { ModuleSize = 1, QuietZoneModules = 0 });
        CheckPixels(image, qr.Width, qr.Height, (row, column) => qr[row, column], "ToImage");
        FuzzAssert.True(qr.ToSvg().Length > 0, "ToSvg is empty");
        var console = qr.ToConsoleString(new ConsoleRenderOptions { QuietZoneModules = 0 });
        FuzzAssert.Equal((qr.Height + 1) / 2, console.Split('\n', StringSplitOptions.RemoveEmptyEntries).Length, "ToConsoleString line count");
    }

    private static IEnumerable<(string Name, byte[] Data)> GetGs1QRCodeSeeds()
    {
        string[] texts =
        [
            "0109521234543213\u001D17250101\u001D10ABC123\u001D21XYZ", "10ABCDEFGH%\u001D21%%IJKLMNOP", "10abc\u001D21d%f", "21" + new string('7', 20),
            "10A\u001D21B\u001D22C\u001D90%", string.Join('\u001D', Enumerable.Repeat("21ABCDEFGHIJKLMNOPQRST", 30)), "XX1",
        ];
        for (var index = 0; index < texts.Length; index++)
        {
            yield return FuzzSeed.FromText($"gs1-qrcode-{index}", [(byte)index, (byte)(index % 2 is 0 ? 0 : 10 * index)], texts[index]);
        }
    }

    [FuzzTarget("barcodes-gs1-qrcode")]
    [FuzzSeedSource(nameof(GetGs1QRCodeSeeds))]
    [FuzzDictionary(nameof(Tokens))]
    [FuzzDictionary(nameof(Barcode2DTokens))]
    internal static void Gs1QRCodeTarget(byte levelByte, byte versionByte, string text)
    {
        var level = (ErrorCorrectionLevel)(levelByte % 4);
        var minimumVersion = 1 + (versionByte % 40);
        QRCode qr;
        string data;
        try
        {
            Gs1Element[] elements = [.. CreateGs1Elements(text)];
            qr = QRCode.CreateGs1(elements, level, new QRCodeOptions { MinimumVersion = minimumVersion });
            data = Gs1ElementStrings.Concatenate(elements, separator: '\u001D', nameof(elements));
        }
        catch (ArgumentException)
        {
            return;
        }
        catch (InvalidOperationException)
        {
            // The data does not fit
            return;
        }

        var decoded = QRCodeDecoder.Decode(qr);
        FuzzAssert.True(decoded.IsGs1 && decoded.ApplicationIndicator is null, "GS1 data is not read as GS1");
        FuzzAssert.Equal(Gs1ElementStrings.FormatHumanReadable(data) ?? data, decoded.Text, "The human-readable text of GS1 data");
        FuzzAssert.Equal((QRCodeType.Standard, qr.Version, level, 0), (decoded.Type, decoded.Version, decoded.ErrorCorrectionLevel, decoded.CorrectedErrorCount), "The decoded symbol parameters");
        FuzzAssert.True(qr.Version >= minimumVersion, "The minimum version");
        FuzzAssert.True(decoded.Segments.All(segment => segment.Mode is not QRCodeSegmentMode.Eci), "A GS1 QR code has no ECI designator");

        // The data in one byte segment, after the FNC1 mode indicator of 4 bits, never fits in a smaller version. The number
        // of bits is negative when the character count indicator of the version cannot hold the number of bytes.
        var version = qr.Version;
        if (version > minimumVersion)
        {
            var byteBitCount = QRCodeSegment.CreateByte(data).GetBitCount(QRCodeType.Standard, version - 1);
            FuzzAssert.True(byteBitCount < 0 || 4 + byteBitCount > QRCodeVersion.GetDataCodewords(version - 1, level) * 8, $"The version {version} is larger than the one of a single byte segment");
        }
    }

    private static void CheckRMQRCodeWithEci(string text, ErrorCorrectionLevel level, string expectedText)
    {
        QRCode qr;
        try
        {
            qr = QRCode.CreateRMQR(text, level, new RMQRCodeOptions { EciAssignmentNumber = QRCodeOptions.Utf8EciAssignmentNumber });
        }
        catch (InvalidOperationException)
        {
            // The ECI designator does not fit
            return;
        }

        var decoded = QRCodeDecoder.Decode(qr);
        FuzzAssert.Equal(expectedText, decoded.Text, "The text of the rMQR code with an ECI designator");
        FuzzAssert.Equal(QRCodeOptions.Utf8EciAssignmentNumber, decoded.Segments[0].EciAssignmentNumber, "The ECI assignment number of the rMQR code");
        FuzzAssert.True(decoded.Segments.All(segment => segment.Mode is not QRCodeSegmentMode.Kanji), "The Kanji mode is used after a UTF-8 designator");
    }

    [FuzzTarget("barcodes-linear")]
    [FuzzSeedSource(nameof(GetLinearSeeds))]
    [FuzzDictionary(nameof(Tokens))]
    internal static void LinearTarget(ReadOnlySpan<byte> data)
    {
        var type = (BarcodeType)(FuzzReader.ReadByte(ref data) % 8);
        var flags = FuzzReader.ReadByte(ref data);
        var text = FuzzText.Decode(FuzzReader.ReadUntil(ref data, 0));
        var extension = (flags & 3) switch
        {
            1 => FuzzText.Decode(data),
            2 => "12",
            3 => "12345",
            _ => null,
        };

        Barcode barcode;
        try
        {
            barcode = type switch
            {
                BarcodeType.Code39 => Barcode.CreateCode39(text, includeChecksum: (flags & 4) != 0),
                BarcodeType.Code93 => Barcode.CreateCode93(text),
                BarcodeType.Code128 => Barcode.CreateCode128(text),
                BarcodeType.Ean8 => Barcode.CreateEan8(text, extension),
                BarcodeType.Ean13 => Barcode.CreateEan13(text, extension),
                BarcodeType.UpcA => Barcode.CreateUpcA(text, extension),
                BarcodeType.Codabar => Barcode.CreateCodabar(text, (char)('A' + ((flags >> 2) & 3)), (char)('a' + ((flags >> 4) & 3))),
                _ => Barcode.CreateItf(text),
            };
        }
        catch (ArgumentException)
        {
            return;
        }

        FuzzAssert.Equal(type, barcode.Type, "The barcode type");
        FuzzAssert.Equal(1, barcode.Height, "A linear barcode is one module high");
        CheckLinearDecoding(barcode);
        FuzzAssert.True(barcode[0, 0] && barcode[0, barcode.Width - 1], "A linear barcode starts and ends with a bar");
        CheckText(barcode, type, text, extension, (flags & 4) != 0, (char)('A' + ((flags >> 2) & 3)), (char)('A' + ((flags >> 4) & 3)));

        try
        {
            using var image = barcode.ToImage(new BarcodeRenderOptions { ModuleWidth = 1, ModuleHeight = 1, QuietZoneModules = 0 });
            CheckPixels(image, barcode.Width, 1, (row, column) => barcode[row, column], "ToImage");
        }
        catch (ImageResourceLimitException)
        {
            // A barcode wider than the default image width limit of Meziantou.Framework.Imaging (32768 pixels)
        }
        FuzzAssert.True(barcode.ToSvg().Length > 0, "ToSvg is empty");
    }

    // UPC-E and GS1 DataBar: the texts carry the check digits recomputed here, the sizes are the ones of the
    // specification, a stacked symbol has the modules of the single-row symbol, and the renderers agree with the matrix
    [FuzzTarget("barcodes-gs1-databar")]
    [FuzzSeedSource(nameof(GetGs1DataBarSeeds))]
    [FuzzDictionary(nameof(Gs1DataBarTokens))]
    internal static void Gs1DataBarTarget(byte typeByte, byte segmentsPerRowByte, string text)
    {
        var type = (BarcodeType)((int)BarcodeType.UpcE + (typeByte % 7));
        var segmentsPerRow = 2 * (1 + (segmentsPerRowByte % 10));
        var elements = new List<Gs1Element>();
        if (type is BarcodeType.Gs1DataBarExpanded or BarcodeType.Gs1DataBarExpandedStacked)
        {
            var fields = text.Split('\0');
            for (var i = 0; i + 1 < fields.Length; i += 2)
            {
                try
                {
                    elements.Add(new Gs1Element(fields[i], fields[i + 1]));
                }
                catch (ArgumentException)
                {
                    return;
                }
            }
        }

        Barcode barcode;
        try
        {
            barcode = type switch
            {
                BarcodeType.UpcE => Barcode.CreateUpcE(text),
                BarcodeType.Gs1DataBar => Barcode.CreateGs1DataBar(text),
                BarcodeType.Gs1DataBarStacked => Barcode.CreateGs1DataBarStacked(text),
                BarcodeType.Gs1DataBarStackedOmnidirectional => Barcode.CreateGs1DataBarStackedOmnidirectional(text),
                BarcodeType.Gs1DataBarLimited => Barcode.CreateGs1DataBarLimited(text),
                BarcodeType.Gs1DataBarExpanded => Barcode.CreateGs1DataBarExpanded([.. elements]),
                _ => Barcode.CreateGs1DataBarExpandedStacked(segmentsPerRow, [.. elements]),
            };
        }
        catch (ArgumentException)
        {
            return;
        }

        FuzzAssert.Equal(type, barcode.Type, "The barcode type");
        FuzzAssert.Equal(type is BarcodeType.Gs1DataBarStacked or BarcodeType.Gs1DataBarStackedOmnidirectional or BarcodeType.Gs1DataBarExpandedStacked, barcode.IsStacked, "IsStacked");
        CheckLinearDecoding(barcode, type is BarcodeType.Gs1DataBarExpanded or BarcodeType.Gs1DataBarExpandedStacked ? elements : null);
        switch (type)
        {
            case BarcodeType.UpcE:
                FuzzAssert.Equal(8, barcode.Text.Length, "The length of a UPC-E number");
                var upcA = ExpandUpcE(barcode.Text);
                FuzzAssert.Equal(GetCheckDigit(upcA[..^1]), upcA[^1] - '0', "The check digit of the UPC-A number of the UPC-E number");
                var expectedPrefix = text.Length switch
                {
                    6 => "0" + text,
                    7 or 8 => text,
                    _ => null,
                };
                FuzzAssert.True(expectedPrefix is null ? upcA.StartsWith(text, StringComparison.Ordinal) : barcode.Text.StartsWith(expectedPrefix, StringComparison.Ordinal), "The UPC-E number stands for the data");
                FuzzAssert.Equal((51, 1), (barcode.Width, barcode.Height), "The size of a UPC-E symbol");
                FuzzAssert.True(Barcode.CreateUpcE(upcA).Text == barcode.Text, "The UPC-A number gives the same UPC-E number");
                break;

            case BarcodeType.Gs1DataBarExpanded or BarcodeType.Gs1DataBarExpandedStacked:
                FuzzAssert.Equal(string.Concat(elements.Select(element => element.ToString())), barcode.Text, "The human-readable text");
                var singleRow = Barcode.CreateGs1DataBarExpanded([.. elements]);
                FuzzAssert.Equal(1, singleRow.Height, "GS1 DataBar Expanded is one row");
                var characters = Enumerable.Range(3, 20).FirstOrDefault(count => 4 + (17 * count) + (15 * ((count + 1) / 2)) == singleRow.Width);
                FuzzAssert.True(characters is >= 4 and <= 22, "The number of symbol characters");
                if (type is BarcodeType.Gs1DataBarExpandedStacked)
                {
                    // The last row has at least 2 segments: the data is padded with a character when it would have 1
                    var stackedCharacters = characters % segmentsPerRow == 1 ? characters + 1 : characters;
                    var rows = (stackedCharacters + segmentsPerRow - 1) / segmentsPerRow;
                    FuzzAssert.Equal((34 * rows) + (3 * (rows - 1)), barcode.Height, "The height of a GS1 DataBar Expanded Stacked symbol");
                    if (rows == 1 && stackedCharacters == characters)
                    {
                        FuzzAssert.True(SameModules(singleRow, barcode, row: 0), "A single-row GS1 DataBar Expanded Stacked symbol is GS1 DataBar Expanded");
                    }
                }

                break;

            default:
                var gtin = text.Length == 13 ? text + GetCheckDigit(text).ToString(CultureInfo.InvariantCulture) : text;
                FuzzAssert.Equal(GetCheckDigit(gtin[..^1]), gtin[^1] - '0', "The check digit of the GTIN");
                FuzzAssert.Equal("(01)" + gtin, barcode.Text, "The human-readable text");
                var expectedSize = type switch
                {
                    BarcodeType.Gs1DataBar => (96, 1),
                    BarcodeType.Gs1DataBarStacked => (50, 13),
                    BarcodeType.Gs1DataBarStackedOmnidirectional => (50, 69),
                    _ => (74, 1),
                };
                FuzzAssert.Equal(expectedSize, (barcode.Width, barcode.Height), "The size of the symbol");
                if (type is BarcodeType.Gs1DataBarStacked or BarcodeType.Gs1DataBarStackedOmnidirectional)
                {
                    // The top row is the left half of the single-row symbol and a guard, the bottom row a guard and its right half
                    var omnidirectional = Barcode.CreateGs1DataBar(text);
                    for (var column = 0; column < 48; column++)
                    {
                        FuzzAssert.Equal(omnidirectional[0, column], barcode[0, column], "The top row of a stacked symbol");
                        FuzzAssert.Equal(omnidirectional[0, 48 + column], barcode[barcode.Height - 1, 2 + column], "The bottom row of a stacked symbol");
                    }
                }

                break;
        }

        // A stacked symbol is drawn with rows as high as a module is wide
        try
        {
            using var image = barcode.ToImage(new BarcodeRenderOptions { ModuleWidth = 1, ModuleHeight = 1, QuietZoneModules = 0 });
            CheckPixels(image, barcode.Width, barcode.Height, (row, column) => barcode[row, column], "ToImage");
        }
        catch (ImageResourceLimitException)
        {
            // Wider than the default image width limit of Meziantou.Framework.Imaging
        }

        var svg = barcode.ToSvg(new BarcodeRenderOptions { ModuleWidth = 1, ModuleHeight = 1, QuietZoneModules = 0 });
        FuzzAssert.True(svg.Contains(FormattableString.Invariant($"viewBox=\"0 0 {barcode.Width} {barcode.Height}\""), StringComparison.Ordinal), "The size of the SVG");
    }

    // The 12 digits of the UPC-A number of the 8 digits of a UPC-E number (GS1 General Specifications, section 5.2.2.4.2)
    private static string ExpandUpcE(string upcE) => upcE[6] switch
    {
        '0' or '1' or '2' => upcE[..3] + upcE[6] + "0000" + upcE[3..6],
        '3' => upcE[..4] + "00000" + upcE[4..6],
        '4' => upcE[..5] + "00000" + upcE[5],
        _ => upcE[..6] + "0000" + upcE[6],
    } + upcE[7];

    private static bool SameModules(Barcode expected, Barcode actual, int row)
    {
        if (expected.Width != actual.Width)
            return false;

        for (var column = 0; column < expected.Width; column++)
        {
            if (expected[0, column] != actual[row, column])
                return false;
        }

        return true;
    }

    private static IEnumerable<(string Name, byte[] Data)> GetGs1DataBarSeeds()
    {
        for (var type = 0; type < 7; type++)
        {
            for (var index = 0; index < Gs1DataBarSeedTexts.Length; index++)
            {
                yield return FuzzSeed.FromText($"gs1-databar-{type}-{index}", [(byte)type, (byte)index], Gs1DataBarSeedTexts[index]);
            }
        }
    }

    [FuzzTarget("barcodes-payload")]
    [FuzzSeedSource(nameof(GetPayloadSeeds))]
    [FuzzDictionary(nameof(Tokens))]
    internal static void PayloadTarget(byte kind, byte options, ReadOnlySpan<byte> data)
    {
        if (kind % 8 == 7)
        {
            CheckGeolocation(data);
            return;
        }

        var fields = ReadFields(data);

        string Field(int index) => index < fields.Count ? fields[index] : "";
        string? OptionalField(int index) => index < fields.Count && (options & (1 << index)) == 0 ? fields[index] : null;

        string payload;
        try
        {
            switch (kind % 8)
            {
                case 0:
                    var ssid = Field(0);
                    var password = OptionalField(1);
                    var authentication = (WifiAuthentication)(options % 3);
                    var quote = (options & 0x40) != 0;
                    payload = QRCodePayload.Wifi(ssid, password, authentication, hidden: (options & 0x80) != 0, quoteHexadecimalText: quote);
                    CheckWifi(payload, ssid, password, authentication, quote);
                    break;

                case 1:
                    var address = Field(0);
                    var subject = OptionalField(1);
                    var body = OptionalField(2);
                    payload = QRCodePayload.Email(address, subject, body);
                    CheckEmail(payload, address, subject, body);
                    break;

                case 2:
                    var number = Field(0);
                    var message = OptionalField(1);
                    payload = QRCodePayload.Sms(number, message);
                    FuzzAssert.True(payload.StartsWith("smsto:", StringComparison.Ordinal), "An SMS payload starts with smsto:");
                    var separator = payload.IndexOf(":", "smsto:".Length, StringComparison.Ordinal);
                    FuzzAssert.Equal(RemoveSeparators(number, "-.()"), Uri.UnescapeDataString(separator < 0 ? payload["smsto:".Length..] : payload["smsto:".Length..separator]), "The SMS number");
                    FuzzAssert.Equal(message, separator < 0 ? null : payload[(separator + 1)..], "The SMS message");
                    break;

                case 3:
                    payload = QRCodePayload.MeCard(Field(0), OptionalField(1), OptionalField(2), OptionalField(3), OptionalField(4), OptionalField(5), OptionalField(6), OptionalField(7));
                    CheckMeCard(payload, Field(0), OptionalField(1), OptionalField(2), OptionalField(3), OptionalField(4), OptionalField(5), OptionalField(6), OptionalField(7));
                    break;

                case 4:
                    payload = QRCodePayload.VCard(Field(0), OptionalField(1), OptionalField(2), OptionalField(3), OptionalField(4), OptionalField(5), OptionalField(6), OptionalField(7));
                    CheckVCard(payload, Field(0), OptionalField(1), OptionalField(2), OptionalField(3), OptionalField(4), OptionalField(5), OptionalField(6), OptionalField(7));
                    break;

                case 5:
                    payload = QRCodePayload.Phone(Field(0));
                    FuzzAssert.True(payload.StartsWith("tel:", StringComparison.Ordinal), "A phone payload starts with tel:");
                    FuzzAssert.Equal(RemoveSeparators(Field(0), ""), Uri.UnescapeDataString(payload["tel:".Length..]), "The phone number");
                    break;

                default:
                    // A time of an unspecified kind is in UTC, and an event without duration has no end
                    var start = new DateTime(2025, 1, 1, 9, 0, 0, DateTimeKind.Utc);
                    var end = start.AddHours((options & 8) is 0 ? 1 : 0);
                    payload = ((options >> 4) % 3) switch
                    {
                        0 => QRCodePayload.CalendarEvent(Field(0), start, end, OptionalField(1), OptionalField(2)),
                        1 => QRCodePayload.CalendarEvent(Field(0), start.ToLocalTime(), end.ToLocalTime(), OptionalField(1), OptionalField(2)),
                        _ => QRCodePayload.CalendarEvent(Field(0), DateTime.SpecifyKind(start, DateTimeKind.Unspecified), end, OptionalField(1), OptionalField(2)),
                    };
                    CheckContentLines(payload,
                    [
                        ("BEGIN:", ["VEVENT"]),
                        ("SUMMARY:", [Field(0)]),
                        ("DTSTART:", ["20250101T090000Z"]),
                        ("DTEND:", (options & 8) is 0 ? ["20250101T100000Z"] : null),
                        ("LOCATION:", OptionalField(1) is { } location ? [location] : null),
                        ("DESCRIPTION:", OptionalField(2) is { } description ? [description] : null),
                        ("END:", ["VEVENT"]),
                    ]);
                    break;
            }
        }
        catch (ArgumentException)
        {
            return;
        }

        // A payload is encoded, or is too long
        TryCreateQRCode(QRCodeType.Standard, payload, ErrorCorrectionLevel.L, out _);
    }

    // The fields are separated by NUL
    private static List<string> ReadFields(ReadOnlySpan<byte> data)
    {
        var fields = new List<string>();
        while (!data.IsEmpty && fields.Count < 8)
        {
            fields.Add(FuzzText.Decode(FuzzReader.ReadUntil(ref data, 0)));
        }

        return fields;
    }

    // The payloads for secrets and payments: a wrong value gives wrong codes, or moves money
    [FuzzTarget("barcodes-payment-payload")]
    [FuzzSeedSource(nameof(GetPaymentPayloadSeeds))]
    [FuzzDictionary(nameof(Tokens))]
    [FuzzDictionary(nameof(PaymentPayloadTokens))]
    internal static void PaymentPayloadTarget(byte kind, byte options, byte scale, long number, ReadOnlySpan<byte> data)
    {
        var fields = ReadFields(data);
        string Field(int index) => index < fields.Count ? fields[index] : "";
        string? OptionalField(int index) => index < fields.Count && (options & (1 << index)) == 0 ? fields[index] : null;

        // The magnitude of the number is the unscaled value of the amount
        var magnitude = number < 0 ? (ulong)-(number + 1) + 1 : (ulong)number;
        var amount = new decimal((int)magnitude, (int)(magnitude >> 32), 0, isNegative: number < 0, (byte)(scale % 29));
        var payload = (kind % 3) switch
        {
            0 => CheckOneTimePassword(Field(0), Field(1), OptionalField(2), options, 5 + (scale % 5), number),
            1 => CheckBitcoin(Field(0), (options & 0x80) is 0 ? amount : null, OptionalField(1), OptionalField(2)),
            _ => CheckSepaPayment(Field(0), Field(1), amount, OptionalField(2), OptionalField(3), OptionalField(4), OptionalField(5)),
        };

        if (payload is not null)
        {
            TryCreateQRCode(QRCodeType.Standard, payload, ErrorCorrectionLevel.L, out _);
        }
    }

    private static string? CheckOneTimePassword(string secret, string accountName, string? issuer, byte options, int digits, long number)
    {
        var type = (options & 0x80) is 0 ? OneTimePasswordType.Totp : OneTimePasswordType.Hotp;
        var algorithm = (OneTimePasswordAlgorithm)((options >> 3) % 4);
        var period = (int)number;
        long? counter = (options & 0x40) is 0 ? number : null;

        var expectedSecret = string.Concat(secret.Where(c => !char.IsWhiteSpace(c))).TrimEnd('=');
        var isValid = expectedSecret.Length > 0 && expectedSecret.All(c => char.IsAsciiLetter(c) || c is >= '2' and <= '7')
            && !accountName.Contains(':', StringComparison.Ordinal)
            && issuer?.Contains(':', StringComparison.Ordinal) is not true
            && digits is >= 6 and <= 8
            && Enum.IsDefined(algorithm)
            && (type is OneTimePasswordType.Totp ? period > 0 : counter >= 0);

        string payload;
        try
        {
            payload = QRCodePayload.OneTimePassword(type, secret, accountName, issuer, algorithm, digits, period, counter);
        }
        catch (ArgumentException)
        {
            FuzzAssert.False(isValid, "A one-time password with valid values is rejected");
            return null;
        }

        FuzzAssert.True(isValid, "A one-time password with invalid values is accepted");
        var prefix = type is OneTimePasswordType.Totp ? "otpauth://totp/" : "otpauth://hotp/";
        var (label, parameters) = ParseUri(payload, prefix);

        // The only colon of the label separates the issuer from the account name
        var expectedLabel = issuer is null ? ReplaceLoneSurrogates(accountName) : ReplaceLoneSurrogates(issuer) + ":" + ReplaceLoneSurrogates(accountName);
        FuzzAssert.Equal(expectedLabel, Uri.UnescapeDataString(label), "The label");
        FuzzAssert.Equal(expectedSecret, parameters.GetValueOrDefault("secret"), "The secret");
        FuzzAssert.Equal(issuer is null ? null : ReplaceLoneSurrogates(issuer), parameters.GetValueOrDefault("issuer"), "The issuer");
        FuzzAssert.Equal(algorithm.ToString(), parameters.GetValueOrDefault("algorithm", "SHA1"), "The algorithm");
        FuzzAssert.Equal(digits.ToString(CultureInfo.InvariantCulture), parameters.GetValueOrDefault("digits", "6"), "The number of digits");
        FuzzAssert.Equal(type is OneTimePasswordType.Totp ? period.ToString(CultureInfo.InvariantCulture) : "30", parameters.GetValueOrDefault("period", "30"), "The period");
        FuzzAssert.Equal(type is OneTimePasswordType.Hotp ? counter!.Value.ToString(CultureInfo.InvariantCulture) : null, parameters.GetValueOrDefault("counter"), "The counter");
        return payload;
    }

    private static string? CheckBitcoin(string address, decimal? amount, string? label, string? message)
    {
        // A satoshi is the smallest amount
        var isValid = amount is null || (amount >= 0 && decimal.IsInteger(amount.Value * 100_000_000));
        string payload;
        try
        {
            payload = QRCodePayload.Bitcoin(address, amount, label, message);
        }
        catch (ArgumentException)
        {
            FuzzAssert.False(isValid, "A Bitcoin payment with valid values is rejected");
            return null;
        }

        FuzzAssert.True(isValid, "A Bitcoin payment with an invalid amount is accepted");
        var (path, parameters) = ParseUri(payload, "bitcoin:");
        FuzzAssert.Equal(ReplaceLoneSurrogates(address), Uri.UnescapeDataString(path), "The address");
        FuzzAssert.Equal(amount, parameters.TryGetValue("amount", out var value) ? decimal.Parse(value, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture) : null, "The amount");
        FuzzAssert.Equal(label is null ? null : ReplaceLoneSurrogates(label), parameters.GetValueOrDefault("label"), "The label");
        FuzzAssert.Equal(message is null ? null : ReplaceLoneSurrogates(message), parameters.GetValueOrDefault("message"), "The message");
        return payload;
    }

    private static string? CheckSepaPayment(string name, string iban, decimal amount, string? bic, string? reference, string? text, string? information)
    {
        string payload;
        try
        {
            payload = QRCodePayload.SepaPayment(name, iban, amount, bic, reference, text, information);
        }
        catch (ArgumentException)
        {
            return null;
        }

        FuzzAssert.True(Encoding.UTF8.GetByteCount(payload) <= 331, "The payload has more than 331 bytes");
        FuzzAssert.True(reference is null || text is null, "The payload has a reference and a text");
        var lines = payload.Split('\n');
        FuzzAssert.True(lines.Length is >= 8 and <= 12 && lines[^1].Length > 0, $"The payload has {lines.Length} lines, or ends with an empty one");
        var amountText = lines[7];
        FuzzAssert.True(amountText.StartsWith("EUR", StringComparison.Ordinal), "The amount is not in euros");
        FuzzAssert.Equal(amount, decimal.Parse(amountText["EUR".Length..], NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture), "The amount");

        string[] expected = ["BCD", "002", "1", "SCT", NormalizeIdentifier(bic), name, NormalizeIdentifier(iban), amountText, "", reference ?? "", text ?? "", information ?? ""];
        for (var i = 0; i < expected.Length; i++)
        {
            FuzzAssert.Equal(expected[i], i < lines.Length ? lines[i] : "", $"The line {i}");
        }

        return payload;

        // Only the ASCII letters have an upper case: the one of U+017F (long s) is an ASCII 'S'
        static string NormalizeIdentifier(string? value) => string.Concat((value ?? "").Where(c => !char.IsWhiteSpace(c)).Select(c => char.IsAsciiLetterLower(c) ? char.ToUpperInvariant(c) : c));
    }

    // The part of a URI between its prefix and its query, and the decoded parameters of the query
    private static (string Path, Dictionary<string, string> Parameters) ParseUri(string payload, string prefix)
    {
        FuzzAssert.True(payload.StartsWith(prefix, StringComparison.Ordinal), $"The payload does not start with {prefix}");
        FuzzAssert.False(payload.AsSpan().ContainsAny(" #\r\n"), "The URI contains a character to encode");
        var query = payload.IndexOf('?', StringComparison.Ordinal);
        var parameters = new Dictionary<string, string>(StringComparer.Ordinal);
        if (query < 0)
            return (payload[prefix.Length..], parameters);

        foreach (var parameter in payload[(query + 1)..].Split('&'))
        {
            var equal = parameter.IndexOf('=', StringComparison.Ordinal);
            FuzzAssert.True(equal > 0, $"The parameter {parameter} has no name");
            FuzzAssert.True(parameters.TryAdd(parameter[..equal], Uri.UnescapeDataString(parameter[(equal + 1)..])), $"The parameter {parameter[..equal]} is repeated");
        }

        return (payload[prefix.Length..query], parameters);
    }

    // The digits of a phone number, without the white spaces and the characters that the readers do not remove
    private static string RemoveSeparators(string number, string removedCharacters)
    {
        return string.Concat(number.EnumerateRunes().Where(rune => !Rune.IsWhiteSpace(rune) && !(rune.IsAscii && removedCharacters.Contains((char)rune.Value, StringComparison.Ordinal))));
    }

    [FuzzTarget("barcodes-2d")]
    [FuzzSeedSource(nameof(GetBarcode2DSeeds))]
    [FuzzDictionary(nameof(Tokens))]
    [FuzzDictionary(nameof(Barcode2DTokens))]
    internal static void Barcode2DTarget(byte typeByte, byte flags, byte sizeByte, ReadOnlySpan<byte> data)
    {
        var type = (Barcode2DType)(typeByte % 3);
        var binary = (flags & 0x80) != 0;
        var text = FuzzText.Decode(data);
        var bytes = data.ToArray();

        Barcode2D? Create()
        {
            try
            {
                return type switch
                {
                    Barcode2DType.DataMatrix when (flags & 0x40) != 0 => Barcode2D.CreateGs1DataMatrix([.. CreateGs1Elements(text)], CreateDataMatrixOptions(flags, sizeByte)),
                    Barcode2DType.DataMatrix => binary ? Barcode2D.CreateDataMatrix(bytes, CreateDataMatrixOptions(flags, sizeByte)) : Barcode2D.CreateDataMatrix(text, CreateDataMatrixOptions(flags, sizeByte)),
                    Barcode2DType.Pdf417 => binary ? Barcode2D.CreatePdf417(bytes, CreatePdf417Options(flags, sizeByte)) : Barcode2D.CreatePdf417(text, CreatePdf417Options(flags, sizeByte)),
                    _ => binary ? Barcode2D.CreateAztec(bytes, CreateAztecOptions(flags, sizeByte)) : Barcode2D.CreateAztec(text, CreateAztecOptions(flags, sizeByte)),
                };
            }
            catch (ArgumentException)
            {
                return null;
            }
            catch (InvalidOperationException)
            {
                // The data does not fit. The default error correction level of a PDF417 symbol is lowered to 2 before that.
                if (type is Barcode2DType.Pdf417 && CreatePdf417Options(flags, sizeByte) is { SecurityLevel: null } options)
                {
                    options.SecurityLevel = 2;
                    var fits = true;
                    try
                    {
                        _ = binary ? Barcode2D.CreatePdf417(bytes, options) : Barcode2D.CreatePdf417(text, options);
                    }
                    catch (InvalidOperationException)
                    {
                        fits = false;
                    }

                    FuzzAssert.False(fits, "The data fits in the PDF417 symbol with the error correction level 2, not with the default one");
                }

                return null;
            }
        }

        var barcode = Create();
        if (barcode is null)
            return;

        FuzzAssert.Equal(type, barcode.Type, "The barcode type");
        switch (type)
        {
            case Barcode2DType.DataMatrix:
                CheckDataMatrix(barcode, CreateDataMatrixOptions(flags, sizeByte));
                CheckDataMatrixContent(barcode, (flags & 0x40) != 0 ? CreateGs1Elements(text) : null, binary ? bytes : null, text);
                break;
            case Barcode2DType.Pdf417:
                CheckPdf417(barcode, CreatePdf417Options(flags, sizeByte));
                break;
            default:
                CheckAztec(barcode, CreateAztecOptions(flags, sizeByte));
                break;
        }

        // The decoder of the library reads the data back, the independent Data Matrix decoder of this project agrees, and
        // the error correction fixes a damaged module
        CheckBarcode2DDecoding(barcode, (flags & 0x40) != 0 && type is Barcode2DType.DataMatrix ? CreateGs1Elements(text) : null, binary ? bytes : null, text);

        // The encoding is deterministic
        var other = Create();
        FuzzAssert.True(other is not null && SameModules(barcode, other), "Encoding the same data twice gives different symbols");

        // The renderers agree with the module matrix
        using var image = barcode.ToImage(new Barcode2DRenderOptions { ModuleSize = 1, QuietZoneModules = 0 });
        CheckPixels(image, barcode.Width, barcode.Height, (row, column) => barcode[row, column], "ToImage");
        FuzzAssert.True(barcode.ToSvg().StartsWith("<svg ", StringComparison.Ordinal), "ToSvg does not start with <svg");
    }

    private static void CheckBarcode2DDecoding(Barcode2D barcode, List<Gs1Element>? gs1Elements, byte[]? bytes, string text)
    {
        var result = Barcode2DDecoder.Decode(barcode);
        FuzzAssert.Equal((barcode.Type, 0), (result.Type, result.CorrectedErrorCount), "The decoded symbol");
        if (gs1Elements is not null)
        {
            FuzzAssert.True(result.IsGs1, "GS1 data is not read as GS1");
            FuzzAssert.Equal(Gs1ElementStrings.FormatHumanReadable(Encoding.ASCII.GetString(result.Bytes.Span)) ?? Encoding.ASCII.GetString(result.Bytes.Span), result.Text, "The human-readable text of GS1 data");
        }
        else if (bytes is not null)
        {
            FuzzAssert.True(result.Bytes.Span.SequenceEqual(bytes), "The decoded bytes");
            FuzzAssert.Equal((int?)null, result.EciAssignmentNumber, "Binary data has an ECI designator");
        }
        else
        {
            FuzzAssert.Equal(ReplaceLoneSurrogates(text), result.Text, "The decoded text");
            FuzzAssert.Equal(Ascii.IsValid(text) ? null : 26, result.EciAssignmentNumber, "The ECI assignment number");
        }

        if (barcode.Type is Barcode2DType.DataMatrix)
        {
            var (message, _) = DataMatrixDecoder.Decode(barcode);
            // The FNC1 separators are GS bytes, the FNC1 that marks GS1 data is not part of the bytes
            var expected = message.Select(value => value is DataMatrixDecoder.Fnc1 ? (byte)0x1D : (byte)value).ToArray();
            if (gs1Elements is not null)
            {
                expected = expected[1..];
            }

            FuzzAssert.True(result.Bytes.Span.SequenceEqual(expected), "The library and the independent decoder of this project read different bytes");
        }

        // A damaged module in the middle of the symbol (a Data Matrix of 10x10 modules has 5 error correction codewords)
        var modules = new bool[barcode.Height, barcode.Width];
        for (var row = 0; row < barcode.Height; row++)
        {
            for (var column = 0; column < barcode.Width; column++)
            {
                modules[row, column] = barcode[row, column];
            }
        }

        var damagedRow = barcode.Height / 2;
        var damagedColumn = (barcode.Width / 2) + 1;
        modules[damagedRow, damagedColumn] = !modules[damagedRow, damagedColumn];
        FuzzAssert.True(Barcode2DDecoder.TryDecode(modules, barcode.Type, out var repaired) && repaired.Bytes.Span.SequenceEqual(result.Bytes.Span), $"A damaged module at ({damagedRow}, {damagedColumn}) is not repaired");
    }

    // The text as element strings: an application identifier of 2 digits, its data, and GS between the elements
    private static List<Gs1Element> CreateGs1Elements(string text)
    {
        var elements = new List<Gs1Element>();
        foreach (var part in text.Split('\u001D'))
        {
            if (part.Length < 3)
                continue;

            elements.Add(new Gs1Element(part[..2], part[2..]));
        }

        return elements;
    }

    // The heights and widths of the Data Matrix sizes, and invalid ones
    private static readonly int[] DataMatrixDimensions = [8, 10, 12, 14, 16, 18, 20, 22, 24, 26, 32, 36, 40, 44, 48, 52, 64, 72, 80, 88, 96, 104, 120, 132, 144, 26, 32, 36, 48, 9, 0, -1];

    private static DataMatrixOptions? CreateDataMatrixOptions(byte flags, byte sizeByte)
    {
        if ((flags & 0x0F) == 0)
            return null;

        var options = new DataMatrixOptions { Shape = (DataMatrixShape)((flags & 0x0F) % 3), AllowRectangularExtension = (flags & 0x08) != 0 };
        try
        {
            if ((flags & 0x10) != 0)
            {
                options.Height = DataMatrixDimensions[sizeByte % DataMatrixDimensions.Length];
            }

            if ((flags & 0x20) != 0)
            {
                options.Width = DataMatrixDimensions[(sizeByte / DataMatrixDimensions.Length) % DataMatrixDimensions.Length];
            }
        }
        catch (ArgumentOutOfRangeException)
        {
            // Not a height or width of a Data Matrix size: the options keep the other constraints
        }

        return options;
    }

    // The bits 0x01, 0x02, 0x04 and 0x08 of the flags set the error correction level, the columns, the row height and the largest
    // number of rows, from the size byte; some values are out of range and must be rejected
    private static Pdf417Options? CreatePdf417Options(byte flags, byte sizeByte)
    {
        if ((flags & 0x0F) == 0)
            return null;

        var options = new Pdf417Options();
        if ((flags & 0x01) != 0)
        {
            var level = (sizeByte % 10) - 1;
            SetOption(level is >= 0 and <= 8, () => options.SecurityLevel = level, nameof(Pdf417Options.SecurityLevel));
        }

        if ((flags & 0x02) != 0)
        {
            var columns = sizeByte % 32;
            SetOption(columns is >= 1 and <= 30, () => options.Columns = columns, nameof(Pdf417Options.Columns));
        }

        if ((flags & 0x04) != 0)
        {
            var rowHeight = sizeByte % 22;
            SetOption(rowHeight is >= 1 and <= 20, () => options.RowHeight = rowHeight, nameof(Pdf417Options.RowHeight));
        }

        if ((flags & 0x08) != 0)
        {
            var maximumRows = sizeByte % 92;
            SetOption(maximumRows is >= 3 and <= 90, () => options.MaximumRows = maximumRows, nameof(Pdf417Options.MaximumRows));
        }

        return options;
    }

    // An invalid value throws an ArgumentOutOfRangeException, which the caller catches
    private static void SetOption(bool valid, Action set, string name)
    {
        set();
        FuzzAssert.True(valid, $"The invalid value of {name} is accepted");
    }

    // Bits 0-1 of the flags: the shape (any, any, compact, full-range); bits 2-3: what the size byte sets (nothing, the error
    // correction percentage, the number of layers, both). The values out of range throw ArgumentOutOfRangeException, which
    // the caller handles as invalid options.
    private static AztecOptions? CreateAztecOptions(byte flags, byte sizeByte)
    {
        if ((flags & 0x0F) == 0)
            return null;

        var options = new AztecOptions
        {
            Compact = (flags & 0x03) switch
            {
                2 => true,
                3 => false,
                _ => null,
            },
        };

        switch ((flags >> 2) & 0x03)
        {
            case 1:
                SetAztecOption(options, sizeByte, sizeByte is < 5 or > 95, (options, value) => options.ErrorCorrectionPercent = value);
                break;

            case 2:
                SetAztecOption(options, sizeByte % 34, sizeByte % 34 is 0 or 33, (options, value) => options.Layers = value);
                break;

            case 3:
                options.ErrorCorrectionPercent = 5 + (sizeByte % 16 * 6);
                options.Layers = 1 + (sizeByte >> 3);
                break;
        }

        return options;
    }

    private static void SetAztecOption(AztecOptions options, int value, bool outOfRange, Action<AztecOptions, int> setter)
    {
        try
        {
            setter(options, value);
        }
        catch (ArgumentOutOfRangeException)
        {
            FuzzAssert.True(outOfRange, $"The option value {value} is valid but throws");
            throw;
        }

        FuzzAssert.False(outOfRange, $"The option value {value} is out of range but does not throw");
    }

    private static readonly (int Height, int Width, int RegionHeight, int RegionWidth)[] DataMatrixSizes =
    [
        (10, 10, 8, 8), (12, 12, 10, 10), (14, 14, 12, 12), (16, 16, 14, 14), (18, 18, 16, 16), (20, 20, 18, 18), (22, 22, 20, 20),
        (24, 24, 22, 22), (26, 26, 24, 24), (32, 32, 14, 14), (36, 36, 16, 16), (40, 40, 18, 18), (44, 44, 20, 20), (48, 48, 22, 22),
        (52, 52, 24, 24), (64, 64, 14, 14), (72, 72, 16, 16), (80, 80, 18, 18), (88, 88, 20, 20), (96, 96, 22, 22), (104, 104, 24, 24),
        (120, 120, 18, 18), (132, 132, 20, 20), (144, 144, 22, 22), (8, 18, 6, 16), (8, 32, 6, 14), (12, 26, 10, 24), (12, 36, 10, 16),
        (16, 36, 14, 16), (16, 48, 14, 22),
        (8, 48, 6, 22), (8, 64, 6, 14), (8, 80, 6, 18), (8, 96, 6, 22), (8, 120, 6, 18), (8, 144, 6, 22), (12, 64, 10, 14), (12, 88, 10, 20),
        (16, 64, 14, 14), (20, 36, 18, 16), (20, 44, 18, 20), (20, 64, 18, 14), (22, 48, 20, 22), (24, 48, 22, 22), (24, 64, 22, 14), (26, 40, 24, 18),
        (26, 48, 24, 22), (26, 64, 24, 14),
    ];

    // The rectangular extension is after the 30 sizes of ISO/IEC 16022
    private const int FirstDataMatrixExtensionSize = 30;

    // The structure of a Data Matrix symbol: its size, and the finder pattern of each data region (a solid left side and
    // bottom side, alternating modules on the top side and the right side)
    private static void CheckDataMatrix(Barcode2D barcode, DataMatrixOptions? options)
    {
        var index = Array.FindIndex(DataMatrixSizes, size => size.Height == barcode.Height && size.Width == barcode.Width);
        FuzzAssert.True(index >= 0, $"{barcode.Height} x {barcode.Width} is not a Data Matrix size");
        var (height, width, regionHeight, regionWidth) = DataMatrixSizes[index];
        if (index >= FirstDataMatrixExtensionSize)
        {
            FuzzAssert.True(options is { AllowRectangularExtension: true } or { Height: not null, Width: not null }, $"{height} x {width} is a size of the rectangular extension, which the options do not allow");
        }

        if (options?.Height is { } expectedHeight)
        {
            FuzzAssert.Equal(expectedHeight, height, "The height of the symbol");
        }

        if (options?.Width is { } expectedWidth)
        {
            FuzzAssert.Equal(expectedWidth, width, "The width of the symbol");
        }

        if (options is not null && options.Height is null && options.Width is null)
        {
            FuzzAssert.True(options.Shape switch { DataMatrixShape.Square => height == width, DataMatrixShape.Rectangle => height != width, _ => true }, $"A {height} x {width} symbol does not have the shape {options.Shape}");
        }

        for (var top = 0; top < height; top += regionHeight + 2)
        {
            for (var left = 0; left < width; left += regionWidth + 2)
            {
                var bottom = top + regionHeight + 1;
                var right = left + regionWidth + 1;
                for (var column = left; column <= right; column++)
                {
                    FuzzAssert.True(barcode[bottom, column], $"The module ({column}, {bottom}) of the bottom side of a region is light");
                    FuzzAssert.Equal((column - left) % 2 == 0, barcode[top, column], $"The module ({column}, {top}) of the top side of a region");
                }

                for (var row = top; row <= bottom; row++)
                {
                    FuzzAssert.True(barcode[row, left], $"The module ({left}, {row}) of the left side of a region is light");
                    FuzzAssert.Equal((row - top) % 2 == 1, barcode[row, right], $"The module ({right}, {row}) of the right side of a region");
                }
            }
        }
    }

    // The symbol decodes to the data: the bytes, the ASCII text, or the UTF-8 text after the ECI designator of UTF-8; the
    // element strings of GS1 data after a FNC1, with FNC1 separators between some of them
    private static void CheckDataMatrixContent(Barcode2D barcode, List<Gs1Element>? gs1Elements, byte[]? bytes, string text)
    {
        var (message, eci) = DataMatrixDecoder.Decode(barcode);
        if (gs1Elements is not null)
        {
            FuzzAssert.True(eci is null, "GS1 data has an ECI designator");
            FuzzAssert.True(message.Count > 0 && message[0] == DataMatrixDecoder.Fnc1, "GS1 data does not start with FNC1");
            FuzzAssert.True(message[^1] != DataMatrixDecoder.Fnc1, "GS1 data ends with FNC1");
            FuzzAssert.True(message.Count(value => value == DataMatrixDecoder.Fnc1) <= gs1Elements.Count, "GS1 data has more FNC1 separators than elements");
            var elementStrings = string.Concat(gs1Elements.Select(element => element.ApplicationIdentifier + element.Value));
            FuzzAssert.Equal(elementStrings, string.Concat(message.Where(value => value != DataMatrixDecoder.Fnc1).Select(value => (char)value)), "The element strings");
            return;
        }

        FuzzAssert.False(message.Contains(DataMatrixDecoder.Fnc1), "The data has a FNC1");
        var (expected, expectedEci) = bytes is not null ? (bytes, (int?)null) : Ascii.IsValid(text) ? (Encoding.ASCII.GetBytes(text), null) : (Encoding.UTF8.GetBytes(text), 26);
        FuzzAssert.Equal(expectedEci, eci, "The ECI assignment number");
        FuzzAssert.True(message.SequenceEqual(expected.Select(value => (int)value)), $"The symbol decodes to {Convert.ToHexString([.. message.Select(value => (byte)value)])} instead of {Convert.ToHexString(expected)}");
    }

    // The structure of a PDF417 symbol: its size, start and stop patterns, rows, and the clusters of the codewords
    internal static void CheckPdf417(Barcode2D barcode, Pdf417Options? options)
    {
        const string StartPattern = "11111111010101000";
        const string StopPattern = "111111101000101001";

        FuzzAssert.Equal(1, barcode.Width % 17, "The width is 17 modules per column, plus the final bar");
        var columns = ((barcode.Width - 1) / 17) - 4;
        FuzzAssert.True(columns is >= 1 and <= 30, $"{columns} data columns");
        if (options?.Columns is { } expectedColumns)
        {
            FuzzAssert.Equal(expectedColumns, columns, "The number of columns of the options");
        }

        var rowHeight = options?.RowHeight ?? 3;
        FuzzAssert.Equal(0, barcode.Height % rowHeight, "The height is a multiple of the row height");
        var rows = barcode.Height / rowHeight;
        FuzzAssert.True(rows >= 3 && rows <= (options?.MaximumRows ?? 90), $"{rows} rows");
        FuzzAssert.True(rows * columns <= 928, $"{rows} rows of {columns} columns hold more than 928 codewords");

        Span<int> widths = stackalloc int[8];
        for (var row = 0; row < barcode.Height; row++)
        {
            var symbolRow = row / rowHeight;
            for (var column = 0; column < barcode.Width; column++)
            {
                if (barcode[row, column] != barcode[symbolRow * rowHeight, column])
                    FuzzAssert.Fail($"The row {row} differs from the first row of its group at column {column}");
            }

            for (var i = 0; i < StartPattern.Length; i++)
            {
                FuzzAssert.Equal(StartPattern[i] == '1', barcode[row, i], $"The start pattern of the row {row}");
            }

            for (var i = 0; i < StopPattern.Length; i++)
            {
                FuzzAssert.Equal(StopPattern[i] == '1', barcode[row, barcode.Width - StopPattern.Length + i], $"The stop pattern of the row {row}");
            }

            // The row indicators and the data codewords: 4 bars and 4 spaces of 1 to 6 modules, in the cluster of the row
            for (var codeword = 0; codeword < columns + 2; codeword++)
            {
                var start = 17 * (codeword + 1);
                widths.Clear();
                var count = 0;
                for (var i = 0; i < 17; i++)
                {
                    if (i > 0 && barcode[row, start + i] != barcode[row, start + i - 1])
                    {
                        count++;
                        if (count >= 8)
                            break;
                    }

                    widths[count]++;
                }

                FuzzAssert.True(count == 7 && barcode[row, start] && !barcode[row, start + 16], $"The codeword {codeword} of the row {row} does not have 4 bars and 4 spaces");
                foreach (var width in widths)
                {
                    FuzzAssert.True(width is >= 1 and <= 6, $"The codeword {codeword} of the row {row} has an element of {width} modules");
                }

                var cluster = (widths[0] - widths[2] + widths[4] - widths[6] + 9) % 9;
                FuzzAssert.Equal(3 * (symbolRow % 3), cluster, $"The cluster of the codeword {codeword} of the row {row}");
            }
        }
    }

    // The structure of an Aztec symbol: its size, finder pattern and orientation marks, the reference grid of a full-range
    // symbol, and a mode message whose Reed-Solomon check words are valid and that gives the number of layers of the size
    // and a number of data codewords that leaves the requested error correction
    private static void CheckAztec(Barcode2D barcode, AztecOptions? options)
    {
        var size = barcode.Width;
        FuzzAssert.Equal(size, barcode.Height, "An Aztec symbol is square");
        var center = size / 2;

        // A full-range finder has 4 dark rings (distances 0, 2, 4, 6) and a light ring at distance 5; the ring at distance 5
        // of a compact symbol has the orientation marks
        var compact = !(IsRing(barcode, center, 6, dark: true) && IsRing(barcode, center, 5, dark: false));
        var radius = compact ? 5 : 7;
        for (var distance = 0; distance < radius; distance++)
        {
            FuzzAssert.True(IsRing(barcode, center, distance, dark: distance % 2 == 0), $"The ring {distance} of the finder pattern");
        }

        bool Module(int row, int column) => barcode[center + row, center + column];
        FuzzAssert.True(Module(-radius, -radius) && Module(-radius, -radius + 1) && Module(-radius + 1, -radius), "The top left orientation mark");
        FuzzAssert.True(Module(-radius, radius) && Module(-radius + 1, radius) && !Module(-radius, radius - 1), "The top right orientation mark");
        FuzzAssert.True(Module(radius - 1, radius) && !Module(radius, radius) && !Module(radius, radius - 1), "The bottom right orientation mark");
        FuzzAssert.True(!Module(radius, -radius) && !Module(radius - 1, -radius) && !Module(radius, -radius + 1), "The bottom left orientation mark");

        int layers;
        if (compact)
        {
            FuzzAssert.True(size is 15 or 19 or 23 or 27, $"A compact Aztec symbol of {size} modules");
            layers = (size - 11) / 4;
            FuzzAssert.True(options?.Compact is not false, "A compact symbol when full-range is requested");
        }
        else
        {
            layers = 0;
            for (var i = 1; i <= 32; i++)
            {
                var baseSize = 14 + (4 * i);
                if (baseSize + 1 + (2 * (((baseSize / 2) - 1) / 15)) == size)
                {
                    layers = i;
                }
            }

            FuzzAssert.True(layers > 0, $"A full-range Aztec symbol of {size} modules");
            FuzzAssert.True(options?.Compact is not true, "A full-range symbol when compact is requested");
            FuzzAssert.True(layers >= 4 || options?.Compact is false || options?.Layers is not null, "A full-range symbol of 1 to 3 layers holds less than the compact symbol of the same size");

            // The reference grid: every 16th row and column from the center alternates dark and light modules
            for (var offset = 0; offset <= center; offset += 16)
            {
                foreach (var line in new[] { center - offset, center + offset })
                {
                    for (var i = 0; i < size; i++)
                    {
                        var expected = (i - center) % 2 == 0;
                        FuzzAssert.True(barcode[line, i] == expected && barcode[i, line] == expected, $"The reference grid line {line - center}");
                    }
                }
            }
        }

        if (options?.Layers is { } requestedLayers)
        {
            FuzzAssert.Equal(requestedLayers, layers, "The number of layers");
        }

        // The mode message, clockwise from the top left corner of the finder, skipping the reference grid
        var modeMessage = new int[compact ? 7 : 10];
        var bitIndex = 0;
        void AddBit(bool bit)
        {
            modeMessage[bitIndex / 4] = (modeMessage[bitIndex / 4] << 1) | (bit ? 1 : 0);
            bitIndex++;
        }

        var sideLength = compact ? 7 : 10;
        var positions = new int[sideLength];
        for (var i = 0; i < sideLength; i++)
        {
            positions[i] = compact ? i - 3 : i - 5 + (i / 5);
        }

        for (var i = 0; i < sideLength; i++)
        {
            AddBit(Module(-radius, positions[i]));
        }

        for (var i = 0; i < sideLength; i++)
        {
            AddBit(Module(positions[i], radius));
        }

        for (var i = sideLength - 1; i >= 0; i--)
        {
            AddBit(Module(radius, positions[i]));
        }

        for (var i = sideLength - 1; i >= 0; i--)
        {
            AddBit(Module(positions[i], -radius));
        }

        FuzzAssert.True(HasValidGf16Syndromes(modeMessage, compact ? 5 : 6), "The check words of the mode message");
        var info = compact ? (modeMessage[0] << 4) | modeMessage[1] : (modeMessage[0] << 12) | (modeMessage[1] << 8) | (modeMessage[2] << 4) | modeMessage[3];
        var messageLayers = (compact ? info >> 6 : info >> 11) + 1;
        var dataWords = (compact ? info & 0x3F : info & 0x7FF) + 1;
        FuzzAssert.Equal(layers, messageLayers, "The number of layers in the mode message");

        var wordSize = layers switch
        {
            <= 2 => 6,
            <= 8 => 8,
            <= 22 => 10,
            _ => 12,
        };
        var totalWords = ((compact ? 88 : 112) + (16 * layers)) * layers / wordSize;
        var percent = options?.ErrorCorrectionPercent ?? 23;
        FuzzAssert.True(dataWords + ((totalWords * percent) + 99) / 100 + 3 <= totalWords, $"{dataWords} data codewords of {totalWords} leave {percent}% and 3 codewords of error correction");
    }

    private static bool IsRing(Barcode2D barcode, int center, int distance, bool dark)
    {
        for (var i = -distance; i <= distance; i++)
        {
            if (barcode[center - distance, center + i] != dark || barcode[center + distance, center + i] != dark || barcode[center + i, center - distance] != dark || barcode[center + i, center + distance] != dark)
                return false;
        }

        return true;
    }

    // The values of the codeword (highest degree first) at α^1 to α^checkWords in GF(16), x^4 + x + 1, are 0
    private static bool HasValidGf16Syndromes(int[] codeword, int checkWords)
    {
        var exp = new int[30];
        var value = 1;
        for (var i = 0; i < exp.Length; i++)
        {
            exp[i] = value;
            value <<= 1;
            if (value >= 16)
            {
                value ^= 0x13;
            }
        }

        var log = new int[16];
        for (var i = 0; i < 15; i++)
        {
            log[exp[i]] = i;
        }

        for (var root = 1; root <= checkWords; root++)
        {
            var syndrome = 0;
            foreach (var coefficient in codeword)
            {
                syndrome = (syndrome is 0 ? 0 : exp[(log[syndrome] + root) % 15]) ^ coefficient;
            }

            if (syndrome is not 0)
                return false;
        }

        return true;
    }

    private static bool SameModules(Barcode2D a, Barcode2D b)
    {
        if (a.Width != b.Width || a.Height != b.Height)
            return false;

        for (var row = 0; row < a.Height; row++)
        {
            for (var column = 0; column < a.Width; column++)
            {
                if (a[row, column] != b[row, column])
                    return false;
            }
        }

        return true;
    }

    [FuzzTarget("barcodes-draw")]
    [FuzzSeedSource(nameof(GetDrawSeeds))]
    [FuzzDictionary(nameof(Tokens))]
    internal static void DrawTarget(byte kindByte, byte sizeIndex, byte quietZoneByte, byte flags, byte fontByte, string text)
    {
        var kind = kindByte % 11;
        var quietZone = (quietZoneByte % 12) - 1;

        // The human-readable text of a barcode, in one of the bundled fonts
        var font = (fontByte % 3) switch
        {
            1 => BarcodeFonts.OcrA,
            2 => BarcodeFonts.OcrB,
            _ => null,
        };
        var fontSize = FontSizes[(fontByte / 3) % FontSizes.Length];

        var moduleSize = ModuleSizes[sizeIndex % ModuleSizes.Length];
        var snap = (flags & 1) == 0;
        var noLight = (flags & 2) != 0;
        var gradient = (flags & 4) != 0;
        var transformed = (flags & 8) != 0;
        var position = (flags >> 4) switch
        {
            0 or 1 or 2 or 3 => new PointD(2, 3),
            4 or 5 => new PointD(1.4, 2.6),
            6 => new PointD(-30, -20),
            7 => new PointD(1e9, 0),
            8 => new PointD(double.NaN, 0),
            _ => new PointD(-0.5, 0.5),
        };

        ScenePaint dark = gradient ? new LinearGradientPaint(0, 0, 64, 0, [new SceneGradientStop(0, SceneColor.Black), new SceneGradientStop(1, new SceneColor(0, 0, 255))]) : SceneColor.Black;
        ScenePaint? light = noLight ? null : (ScenePaint)SceneColor.White;

        int columns;
        int rows;
        Func<int, int, bool> isDark;
        Func<RectangleD> measure;
        Func<DrawingCanvas, RectangleD> draw;
        if (kind < 3)
        {
            if (!TryCreateQRCode((QRCodeType)kind, text, ErrorCorrectionLevel.L, out var qr))
                return;

            var options = new QRCodeRenderOptions { ModuleSize = moduleSize, QuietZoneModules = quietZone, DarkPaint = dark, LightPaint = light, SnapToPixels = snap };
            (columns, rows, isDark) = (qr.Width, qr.Height, (row, column) => qr[row, column]);
            measure = () => QRCodeImageRenderer.MeasureQRCode(qr, options);
            draw = canvas => canvas.DrawQRCode(qr, position, options);
        }
        else
        {
            Barcode barcode;
            try
            {
                barcode = (BarcodeType)(kind - 3) switch
                {
                    BarcodeType.Code39 => Barcode.CreateCode39(text),
                    BarcodeType.Code93 => Barcode.CreateCode93(text),
                    BarcodeType.Code128 => Barcode.CreateCode128(text),
                    BarcodeType.Ean8 => Barcode.CreateEan8(text),
                    BarcodeType.Ean13 => Barcode.CreateEan13(text),
                    BarcodeType.UpcA => Barcode.CreateUpcA(text),
                    BarcodeType.Codabar => Barcode.CreateCodabar(text),
                    _ => Barcode.CreateItf(text),
                };
            }
            catch (ArgumentException)
            {
                return;
            }

            var options = new BarcodeRenderOptions { ModuleWidth = moduleSize, ModuleHeight = moduleSize * 3, QuietZoneModules = quietZone, DarkPaint = dark, LightPaint = light, SnapToPixels = snap, Text = font is null ? null : new BarcodeTextOptions { Fonts = font, FontSize = fontSize } };
            (columns, rows, isDark) = (barcode.Width, 1, (row, column) => barcode[row, column]);
            measure = () => BarcodeImageRenderer.MeasureBarcode(barcode, options);
            draw = canvas => canvas.DrawBarcode(barcode, position, options);
        }

        RectangleD? measured;
        try
        {
            measured = measure();
            FuzzAssert.True(measured.Value.X == 0 && measured.Value.Y == 0, "MeasureQRCode and MeasureBarcode give a rectangle at the origin");
        }
        catch (ArgumentOutOfRangeException)
        {
            measured = null;
        }

        using var image = new Image<Rgba32>(64, 48, Colors.Red);
        RectangleD? drawn = null;
        Exception? exception = null;
        image.Draw((draw, transformed), (canvas, state) =>
        {
            try
            {
                if (state.transformed)
                {
                    var result = default(RectangleD);
                    canvas.Transform(AffineTransform.CreateScale(2, 2), canvas => result = state.draw(canvas));
                    drawn = result;
                }
                else
                {
                    drawn = state.draw(canvas);
                }
            }
            catch (Exception ex) when (ex is ArgumentException or ImageResourceLimitException)
            {
                exception = ex;
            }
        });

        if (measured is null)
        {
            FuzzAssert.True(exception is ArgumentOutOfRangeException, $"Measure rejects the options but Draw gives {FuzzAssert.Format(exception?.GetType().Name ?? "no exception")}");
            return;
        }

        if (drawn is null)
            return; // A coordinate out of the range of the canvas, or the allocation limit

        var expectedLeft = snap ? Math.Round(position.X, MidpointRounding.AwayFromZero) : position.X;
        var expectedTop = snap ? Math.Round(position.Y, MidpointRounding.AwayFromZero) : position.Y;
        FuzzAssert.Equal(new RectangleD(expectedLeft, expectedTop, measured.Value.Width, measured.Value.Height), drawn.Value, "Draw covers the measured rectangle at the position");
        if (transformed)
            return;

        // Nothing is painted outside the rectangle (a pixel the rectangle only partly covers can be blended)
        var bounds = drawn.Value;
        var pixels = new Rgba32[64 * 48];
        image.Frames[0].CopyPixelDataTo(pixels);
        for (var y = 0; y < 48; y++)
        {
            for (var x = 0; x < 64; x++)
            {
                var outside = x + 1 <= bounds.Left || x >= bounds.Right || y + 1 <= bounds.Top || y >= bounds.Bottom;
                if (outside && pixels[(y * 64) + x] != Colors.Red)
                    FuzzAssert.Fail($"Pixel ({x}, {y}) outside {bounds} is painted");
            }
        }

        // With whole sizes and solid brushes, each module is exactly its color (a text wider than the bars moves them)
        if (!snap || gradient || noLight || (kind >= 3 && font is not null))
            return;

        var moduleWidth = Math.Max(1, Math.Round(moduleSize, MidpointRounding.AwayFromZero));
        var moduleHeight = kind < 3 ? moduleWidth : Math.Max(1, Math.Round(moduleSize * 3, MidpointRounding.AwayFromZero));
        var verticalQuietZone = kind < 3 ? quietZone : 0;
        for (var row = 0; row < rows; row++)
        {
            for (var column = 0; column < columns; column++)
            {
                var x = bounds.Left + ((quietZone + column + 0.5) * moduleWidth);
                var y = bounds.Top + ((verticalQuietZone + row + 0.5) * moduleHeight);
                if (x < 0 || y < 0 || x >= 64 || y >= 48)
                    continue;

                var expected = isDark(row, column) ? Colors.Black : Colors.White;
                var actual = pixels[((int)y * 64) + (int)x];
                if (actual != expected)
                    FuzzAssert.Fail($"Module ({column}, {row}) at pixel ({(int)x}, {(int)y}) is {actual}, expected {expected}");
            }
        }
    }

    private static bool TryCreateQRCode(QRCodeType type, string text, ErrorCorrectionLevel level, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out QRCode? qr)
    {
        try
        {
            qr = type switch
            {
                QRCodeType.MicroQR => QRCode.CreateMicroQR(text, level),
                QRCodeType.RMQR => QRCode.CreateRMQR(text, level),
                _ => QRCode.Create(text, level),
            };
            return true;
        }
        catch (ArgumentException)
        {
            qr = null;
            return false;
        }
        catch (InvalidOperationException ex) when (ex.Message.Contains("too long", StringComparison.Ordinal))
        {
            qr = null;
            return false;
        }
    }

    internal static void CheckSize(QRCode qr)
    {
        switch (qr.Type)
        {
            case QRCodeType.Standard:
                FuzzAssert.True(qr.Version is >= 1 and <= 40, $"Version {qr.Version} is not a QR code version");
                FuzzAssert.Equal((17 + (4 * qr.Version), 17 + (4 * qr.Version)), (qr.Width, qr.Height), "The size of the version");
                break;
            case QRCodeType.MicroQR:
                FuzzAssert.True(qr.Version is >= 1 and <= 4, $"Version {qr.Version} is not a Micro QR version");
                FuzzAssert.Equal((9 + (2 * qr.Version), 9 + (2 * qr.Version)), (qr.Width, qr.Height), "The size of the version");
                break;
            default:
                FuzzAssert.True(Array.IndexOf(RMQRSizes, (qr.Height, qr.Width)) >= 0, $"{qr.Width}x{qr.Height} is not an rMQR size");
                break;
        }
    }

    internal static void CheckFinderPattern(QRCode qr)
    {
        for (var row = 0; row < 7; row++)
        {
            for (var column = 0; column < 7; column++)
            {
                var ring = Math.Max(Math.Abs(row - 3), Math.Abs(column - 3));
                FuzzAssert.Equal(ring != 2, qr[row, column], $"Finder pattern module ({column}, {row})");
            }
        }
    }

    // The format information is checked by decoding it here, with the BCH(15,5) code of ISO/IEC 18004 (generator 0x537)
    internal static void CheckFormatInformation(QRCode qr, ErrorCorrectionLevel requested)
    {
        if (qr.Type is QRCodeType.RMQR)
            return;

        int bits;
        if (qr.Type is QRCodeType.Standard)
        {
            // Row 8 from column 0 (skipping the timing column 6), then column 8 up from row 7 (skipping the timing row 6)
            bits = 0;
            foreach (var column in new[] { 0, 1, 2, 3, 4, 5, 7, 8 })
            {
                bits = (bits << 1) | (qr[8, column] ? 1 : 0);
            }

            foreach (var row in new[] { 7, 5, 4, 3, 2, 1, 0 })
            {
                bits = (bits << 1) | (qr[row, 8] ? 1 : 0);
            }

            var value = DecodeFormat(bits ^ 0x5412);
            FuzzAssert.True(value >= 0, $"The format information {bits:X4} is not a BCH codeword");
            var level = (value >> 3) switch { 1 => ErrorCorrectionLevel.L, 0 => ErrorCorrectionLevel.M, 3 => ErrorCorrectionLevel.Q, _ => ErrorCorrectionLevel.H };
            FuzzAssert.Equal(qr.ErrorCorrectionLevel, level, "The error correction level of the format information");
            FuzzAssert.True(qr.ErrorCorrectionLevel >= requested, "The error correction level is lower than requested");
            return;
        }

        // Micro QR: row 8 from column 1 to 8, then column 8 up from row 7 to row 1
        bits = 0;
        for (var column = 1; column <= 8; column++)
        {
            bits = (bits << 1) | (qr[8, column] ? 1 : 0);
        }

        for (var row = 7; row >= 1; row--)
        {
            bits = (bits << 1) | (qr[row, 8] ? 1 : 0);
        }

        var symbol = DecodeFormat(bits ^ 0x4445);
        FuzzAssert.True(symbol >= 0, $"The Micro QR format information {bits:X4} is not a BCH codeword");
        var (version, symbolLevel) = (symbol >> 2) switch
        {
            0 => (1, (ErrorCorrectionLevel?)null),
            1 => (2, ErrorCorrectionLevel.L),
            2 => (2, ErrorCorrectionLevel.M),
            3 => (3, ErrorCorrectionLevel.L),
            4 => (3, ErrorCorrectionLevel.M),
            5 => (4, ErrorCorrectionLevel.L),
            6 => (4, ErrorCorrectionLevel.M),
            _ => (4, ErrorCorrectionLevel.Q),
        };
        FuzzAssert.Equal(qr.Version, version, "The version of the Micro QR format information");
        if (symbolLevel is not null)
        {
            FuzzAssert.Equal(qr.ErrorCorrectionLevel, symbolLevel.Value, "The error correction level of the Micro QR format information");
        }
    }

    // Returns the 5 data bits of a BCH(15,5) codeword, or -1 when the value is not a codeword
    private static int DecodeFormat(int codeword)
    {
        var data = codeword >> 10;
        var remainder = data << 10;
        for (var bit = 14; bit >= 10; bit--)
        {
            if ((remainder & (1 << bit)) != 0)
            {
                remainder ^= 0x537 << (bit - 10);
            }
        }

        return ((data << 10) | remainder) == codeword ? data : -1;
    }

    private static void CheckText(Barcode barcode, BarcodeType type, string data, string? extension, bool code39Checksum, char codabarStart, char codabarStop)
    {
        switch (type)
        {
            case BarcodeType.Ean8 or BarcodeType.Ean13 or BarcodeType.UpcA:
                var length = type switch { BarcodeType.Ean8 => 8, BarcodeType.Ean13 => 13, _ => 12 };
                var expectedText = data.Length == length ? data : data + GetCheckDigit(data).ToString(CultureInfo.InvariantCulture);
                FuzzAssert.Equal(GetCheckDigit(expectedText[..^1]), expectedText[^1] - '0', "The check digit");
                if (!string.IsNullOrEmpty(extension))
                {
                    expectedText += " " + extension;
                }

                FuzzAssert.Equal(expectedText, barcode.Text, "The human-readable text");
                var addOnWidth = extension?.Length switch
                {
                    2 => (type is BarcodeType.UpcA ? 9 : 7) + 20,
                    5 => (type is BarcodeType.UpcA ? 9 : 7) + 47,
                    _ => 0,
                };
                FuzzAssert.Equal((type is BarcodeType.Ean8 ? 67 : 95) + addOnWidth, barcode.Width, "The width of the symbol");
                break;

            case BarcodeType.Code39:
                var checksum = code39Checksum ? Code39Alphabet[0][data.Sum(c => Code39Alphabet[0].IndexOf(c, StringComparison.Ordinal)) % 43].ToString() : "";
                FuzzAssert.Equal(data + checksum, barcode.Text, "The human-readable text");
                break;

            case BarcodeType.Codabar:
                FuzzAssert.Equal(codabarStart + data + codabarStop, barcode.Text, "The human-readable text");
                break;

            case BarcodeType.Code93:
                FuzzAssert.Equal(data, barcode.Text, "The human-readable text");
                FuzzAssert.Equal(0, (barcode.Width - 1) % 9, "Code 93 symbols are 9 modules wide, plus the termination bar");
                break;

            case BarcodeType.Code128:
                FuzzAssert.Equal(data, barcode.Text, "The human-readable text");
                FuzzAssert.Equal(0, (barcode.Width - 13) % 11, "Code 128 symbols are 11 modules wide, the stop pattern 13");
                break;

            default:
                FuzzAssert.Equal(data, barcode.Text, "The human-readable text");
                break;
        }
    }

    // GS1 check digit: weights 3 and 1 alternate from the rightmost digit
    private static int GetCheckDigit(string digits)
    {
        var sum = 0;
        for (var i = 0; i < digits.Length; i++)
        {
            var weight = i % 2 == 0 ? 3 : 1;
            sum += (digits[digits.Length - 1 - i] - '0') * weight;
        }

        return (10 - (sum % 10)) % 10;
    }

    private static void CheckWifi(string payload, string ssid, string? password, WifiAuthentication authentication, bool quoteHexadecimalText)
    {
        var fields = ParseEscapedFields(payload, "WIFI:");
        FuzzAssert.Equal(ssid, GetValue("S", quoteHexadecimalText && IsHexadecimal(ssid)), "The SSID");

        // A key made of hexadecimal digits stays without quotes
        var isKey = (authentication, password?.Length) is (WifiAuthentication.WPA, 64) or (WifiAuthentication.WEP, 10 or 26 or 58);
        FuzzAssert.Equal(password, GetValue("P", quoteHexadecimalText && password is not null && IsHexadecimal(password) && !isKey), "The password");

        string? GetValue(string name, bool isQuoted)
        {
            if (!fields.TryGetValue(name, out var components))
                return null;

            var (value, quoteCount) = FuzzAssertSingle(components);
            FuzzAssert.Equal(isQuoted ? 2 : 0, quoteCount, $"The number of quotes of the field {name}");
            return value;
        }

        static (string Value, int QuoteCount) FuzzAssertSingle(List<(string Value, int QuoteCount)> components)
        {
            FuzzAssert.Equal(1, components.Count, "The number of components of the field");
            return components[0];
        }

        static bool IsHexadecimal(string value) => value.Length > 0 && value.All(char.IsAsciiHexDigit);
    }

    private static void CheckMeCard(string payload, string lastName, string? firstName, string? phone, string? email, string? organization, string? url, string? address, string? note)
    {
        var fields = ParseEscapedFields(payload, "MECARD:");
        var count = 0;
        Check("N", firstName is null ? [lastName] : [lastName, firstName]);
        Check("TEL", phone is null ? null : [phone]);
        Check("EMAIL", email is null ? null : [email]);
        Check("ORG", organization is null ? null : [organization]);
        Check("URL", url is null ? null : [url]);
        Check("ADR", address is null ? null : [address]);
        Check("NOTE", note is null ? null : [note]);
        FuzzAssert.Equal(count, fields.Count, "The number of fields of the MeCard");

        void Check(string name, string[]? expected)
        {
            var found = fields.TryGetValue(name, out var components);
            FuzzAssert.Equal(expected is not null, found, $"Whether the field {name} exists");
            if (expected is null)
                return;

            count++;

            // A quote has no meaning in a MeCard: it is not escaped
            FuzzAssert.True(components!.Select(component => component.Value).SequenceEqual(expected.Select(value => value.Replace("\"", "", StringComparison.Ordinal)), StringComparer.Ordinal), $"The field {name}");
            FuzzAssert.Equal(expected.Sum(value => value.Count(c => c is '"')), components!.Sum(component => component.QuoteCount), $"The quotes of the field {name}");
        }
    }

    // The fields of a Wi-Fi network or of a MeCard end with ';', their components are separated by ',', and '\' escapes the
    // next character. The quotes without an escape are counted, not kept.
    private static Dictionary<string, List<(string Value, int QuoteCount)>> ParseEscapedFields(string payload, string prefix)
    {
        FuzzAssert.True(payload.StartsWith(prefix, StringComparison.Ordinal) && payload.EndsWith(";;", StringComparison.Ordinal), $"The payload is not {prefix}...;;");
        var fields = new Dictionary<string, List<(string Value, int QuoteCount)>>(StringComparer.Ordinal);
        var components = new List<(string Value, int QuoteCount)>();
        var current = new StringBuilder();
        var quoteCount = 0;
        string? key = null;
        for (var i = prefix.Length; i < payload.Length; i++)
        {
            var c = payload[i];
            if (c is '\\')
            {
                i++;
                FuzzAssert.True(i < payload.Length, "The payload ends with an escape");
                current.Append(payload[i]);
            }
            else if (c is ':')
            {
                FuzzAssert.True(key is null, $"The value of the field {key} has a colon without an escape");
                key = current.ToString();
                current.Clear();
            }
            else if (c is ';' or ',')
            {
                // The last ';' ends the payload
                if (key is null)
                {
                    FuzzAssert.True(i == payload.Length - 1 && c is ';', "The payload has a field without a name");
                    break;
                }

                components.Add((current.ToString(), quoteCount));
                current.Clear();
                quoteCount = 0;
                if (c is ';')
                {
                    FuzzAssert.True(fields.TryAdd(key, components), $"The field {key} is repeated");
                    components = [];
                    key = null;
                }
            }
            else if (c is '"')
            {
                quoteCount++;
            }
            else
            {
                current.Append(c);
            }
        }

        return fields;
    }

    private static void CheckEmail(string payload, string address, string? subject, string? body)
    {
        var (addressPart, parameters) = ParseUri(payload, "mailto:");
        FuzzAssert.Equal(ReplaceLoneSurrogates(address), Uri.UnescapeDataString(addressPart), "The address");
        FuzzAssert.Equal(subject is null ? null : ReplaceLoneSurrogates(subject), parameters.GetValueOrDefault("subject"), "The subject");

        // The lines of the body are separated by CRLF (RFC 6068, section 5)
        var expectedBody = body?.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n').Replace("\n", "\r\n", StringComparison.Ordinal);
        FuzzAssert.Equal(expectedBody is null ? null : ReplaceLoneSurrogates(expectedBody), parameters.GetValueOrDefault("body"), "The body");
    }

    private static void CheckVCard(string payload, string lastName, string? firstName, string? phone, string? email, string? organization, string? title, string? url, string? address)
    {
        CheckContentLines(payload,
        [
            ("BEGIN:", ["VCARD"]),
            ("VERSION:", ["3.0"]),
            ("N:", [lastName, firstName ?? "", "", "", ""]),
            ("FN:", [firstName is null ? lastName : firstName + " " + lastName]),
            ("TEL:", phone is null ? null : [phone]),
            ("EMAIL:", email is null ? null : [email]),
            ("ORG:", organization is null ? null : [organization]),
            ("TITLE:", title is null ? null : [title]),
            ("URL:", url is null ? null : [url]),
            ("ADR:", address is null ? null : ["", "", address, "", "", "", ""]),
            ("END:", ["VCARD"]),
        ]);
    }

    // The content lines of a vCard or an event: their components are separated by ';', and '\' escapes the next character
    private static void CheckContentLines(string payload, (string Name, string[]? Components)[] properties)
    {
        var lines = payload.Split("\r\n");
        var lineIndex = 0;
        foreach (var (name, components) in properties)
        {
            if (components is null)
                continue;

            FuzzAssert.True(lineIndex < lines.Length, $"The line {name} is missing");
            var line = lines[lineIndex++];
            FuzzAssert.True(line.StartsWith(name, StringComparison.Ordinal), $"The line {line} is not {name}");
            FuzzAssert.False(line.AsSpan().ContainsAny('\r', '\n'), $"The line {name} contains a line ending");

            var value = line[name.Length..];
            if (name == "URL:")
            {
                CheckVCardUrl(value, components[0]);
                continue;
            }

            var actual = new List<string>();
            var current = new System.Text.StringBuilder();
            for (var i = 0; i < value.Length; i++)
            {
                var c = value[i];
                if (c == '\\')
                {
                    i++;
                    FuzzAssert.True(i < value.Length, $"The line {name} ends with an escape");
                    current.Append(value[i] == 'n' ? '\n' : value[i]);
                }
                else if (c == ';')
                {
                    actual.Add(current.ToString());
                    current.Clear();
                }
                else
                {
                    current.Append(c);
                }
            }

            actual.Add(current.ToString());
            FuzzAssert.Equal(components.Length, actual.Count, $"The number of components of {name}");
            for (var i = 0; i < components.Length; i++)
            {
                var expected = components[i].Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
                FuzzAssert.Equal(expected, actual[i], $"The component {i} of {name}");
            }
        }

        FuzzAssert.Equal(lineIndex, lines.Length, "The number of lines");
    }

    private static void CheckVCardUrl(string value, string url)
    {
        FuzzAssert.False(value.Contains('\\', StringComparison.Ordinal) || value.Any(char.IsControl), "The URL contains a character that a URI does not allow");

        // The percent-encoded characters of the URL itself would be decoded too
        if (!url.Contains('%', StringComparison.Ordinal))
        {
            FuzzAssert.Equal(url, Uri.UnescapeDataString(value), "The URL");
        }

        if (!url.Contains('\\', StringComparison.Ordinal) && !url.Any(char.IsControl))
        {
            FuzzAssert.Equal(url, value, "The URL without characters to encode");
        }
    }

    private static void CheckGeolocation(ReadOnlySpan<byte> data)
    {
        if (data.Length < 2 * sizeof(double))
            return;

        var latitude = BinaryPrimitives.ReadDoubleLittleEndian(data);
        var longitude = BinaryPrimitives.ReadDoubleLittleEndian(data[sizeof(double)..]);
        var isValid = Math.Abs(latitude) <= 90 && Math.Abs(longitude) <= 180;
        string payload;
        try
        {
            payload = QRCodePayload.Geolocation(latitude, longitude);
        }
        catch (ArgumentOutOfRangeException)
        {
            FuzzAssert.False(isValid, "Valid coordinates are rejected");
            return;
        }

        FuzzAssert.True(isValid, "Invalid coordinates are accepted");
        FuzzAssert.True(payload.StartsWith("geo:", StringComparison.Ordinal), "A geolocation payload starts with geo:");
        var coordinates = payload["geo:".Length..].Split(',');
        FuzzAssert.Equal(2, coordinates.Length, "The number of coordinates");
        CheckCoordinate(coordinates[0], latitude);
        CheckCoordinate(coordinates[1], longitude);
        TryCreateQRCode(QRCodeType.Standard, payload, ErrorCorrectionLevel.L, out _);

        static void CheckCoordinate(string text, double value)
        {
            // RFC 5870: num = [ "-" ] 1*DIGIT [ "." 1*DIGIT ]
            var number = text is ['-', ..] ? text[1..] : text;
            var parts = number.Split('.');
            FuzzAssert.True(parts.Length <= 2 && parts.All(part => part.Length > 0 && part.All(char.IsAsciiDigit)), $"The coordinate {text} is not a decimal number");

            // The 17 digits of a double fit in the 28 decimal places when the value is large enough
            var parsed = double.Parse(text, CultureInfo.InvariantCulture);
            if (Math.Abs(value) >= 1e-11)
            {
                FuzzAssert.Equal(value, parsed, "The coordinate");
            }
            else
            {
                FuzzAssert.True(Math.Abs(value - parsed) <= 1e-28, $"The coordinate {text} is too far from the value");
            }
        }
    }

    // Percent-encoding goes through UTF-8, where a lone surrogate becomes U+FFFD, as it does in the byte mode of a QR code
    internal static string ReplaceLoneSurrogates(string value)
    {
        var builder = new System.Text.StringBuilder(value.Length);
        for (var i = 0; i < value.Length; i++)
        {
            if (char.IsHighSurrogate(value[i]) && i + 1 < value.Length && char.IsLowSurrogate(value[i + 1]))
            {
                builder.Append(value, i, 2);
                i++;
            }
            else
            {
                builder.Append(char.IsSurrogate(value[i]) ? '\uFFFD' : value[i]);
            }
        }

        return builder.ToString();
    }

    internal static bool SameModules(QRCode a, QRCode b)
    {
        if (a.Width != b.Width || a.Height != b.Height)
            return false;

        for (var row = 0; row < a.Height; row++)
        {
            for (var column = 0; column < a.Width; column++)
            {
                if (a[row, column] != b[row, column])
                    return false;
            }
        }

        return true;
    }

    private static void CheckPixels(Image<Rgba32> image, int width, int height, Func<int, int, bool> isDark, string renderer)
    {
        FuzzAssert.Equal((width, height), (image.Width, image.Height), $"The size of the {renderer} image");
        var pixels = new Rgba32[width * height];
        image.Frames[0].CopyPixelDataTo(pixels);
        for (var row = 0; row < height; row++)
        {
            for (var column = 0; column < width; column++)
            {
                var expected = isDark(row, column) ? Colors.Black : Colors.White;
                if (pixels[(row * width) + column] != expected)
                    FuzzAssert.Fail($"{renderer} pixel ({column}, {row}) does not match the module");
            }
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetPayloadSeeds()
    {
        string[][] fields =
        [
            ["MyNetwork", "password123"],
            ["Net;work", "pa:ss\\word,\""],
            ["test@example.com", "Hello", "Body & more"],
            ["a@b.com?bcc=c@d.com", "Hi"],
            ["+1234567890", "Hello!"],
            ["Doe", "John", "+1234567890", "john@example.com", "Contoso", "Engineer", "https://example.com", "1 Main St"],
            ["van der Berg; Jr", "Jan", "+1234567890", "a@b.com\r\nTEL:+19999999999", "A, B", "Engineer", "https://example.com/path;param=1,2", "First\rSecond"],
            ["First\rSecond", "First\r\r\nSecond\r", "First\n\rSecond", "", "", "", "https://example.com/a\\b\r\nTEL:+1"],
            ["CAFE", "0123456789"],
            ["+1 (555) 010-9999", "Hi"],
            ["*#06#", "A \"quoted\" text"],
        ];
        (double Latitude, double Longitude)[] coordinates =
        [
            (48.8566, 2.3522),
            (-33.8688, 151.2093),
            (0.0000001, 0),
            (-0.0, double.Epsilon),
            (90, -180),
            (double.NaN, 181),
            (double.PositiveInfinity, double.NegativeInfinity),
        ];

        for (var index = 0; index < coordinates.Length; index++)
        {
            var data = new byte[2 + (2 * sizeof(double))];
            data[0] = 7;
            BinaryPrimitives.WriteDoubleLittleEndian(data.AsSpan(2), coordinates[index].Latitude);
            BinaryPrimitives.WriteDoubleLittleEndian(data.AsSpan(2 + sizeof(double)), coordinates[index].Longitude);
            yield return ($"payload-geolocation-{index}", data);
        }

        for (var kind = 0; kind < 7; kind++)
        {
            foreach (var (values, index) in fields.Select((values, index) => (values, index)))
            {
                yield return ($"payload-{kind}-{index}", [(byte)kind, 0, .. FuzzText.Encode(string.Join('\0', values))]);
            }
        }

        yield return ("payload-wifi-quoted", [0, 0x40, .. "CAFE\0"u8, .. "0123456789"u8]);
        yield return ("payload-wifi-key", [0, 0x43, .. "Home\0"u8, .. Enumerable.Repeat((byte)'A', 64)]);
        yield return ("payload-event-unspecified", [6, 0x28, .. "Meeting\0Paris"u8]);
        yield return ("payload-event-local", [6, 0x10, .. "Meeting\0Paris"u8]);
    }

    private static readonly string[] PaymentPayloadTokens = ["JBSWY3DPEHPK3PXP", "====", "FR7630006000011234567890189", "DE89 3704 0044 0532 0130 00", "BNPAFRPP", "COBADEFFXXX", "RF18539007547034", "bc1q", "\n", "\0", "%3A", "SHA256"];

    private static IEnumerable<(string Name, byte[] Data)> GetPaymentPayloadSeeds()
    {
        (byte Kind, byte Options, byte Scale, long Number, string[] Fields)[] seeds =
        [
            (0, 0, 1, 30, ["JBSWY3DPEHPK3PXP", "john@example.com", "Contoso"]),
            (0, 0x08, 3, 60, ["jbsw y3dp ehpk 3pxp====", "john"]),
            (0, 0x90, 2, 0, ["JBSWY3DPEHPK3PXP", "Jean Dupont & co", "A/B?c=d#e%20"]),
            (0, 0xC0, 1, 1, ["JBSWY3DPEHPK3PXP", "no counter"]),
            (0, 0, 1, 30, ["JBSWY3DPEHPK3PXP", "a:b", "Contoso"]),
            (1, 0, 8, 1, ["bc1qar0srrr7xfkvy5l643lydnw9re59gtzzwf5mdq", "Donation", "Thanks & bye"]),
            (1, 0, 9, 1, ["bc1qar0srrr7xfkvy5l643lydnw9re59gtzzwf5mdq"]),
            (1, 0x80, 0, 0, ["bc1qar0srrr7xfkvy5l643lydnw9re59gtzzwf5mdq", "No amount"]),
            (1, 0, 0, -5, ["address"]),
            (2, 0, 2, 1234, ["Jean Dupont", "FR76 3000 6000 0112 3456 7890 189", "BNPAFRPP", "RF18539007547034"]),
            (2, 0x08, 3, 10000, ["Müller GmbH", "DE89370400440532013000", "COBADEFFXXX", "", "Rechnung 12345", "Danke"]),
            (2, 0, 3, 15, ["Jean Dupont", "FR7630006000011234567890189"]),
            (2, 0, 2, 100, ["Jean Dupont", "\u017FE3550000000054910000003", "E\u017F\u017FESESS"]),
            (2, 0, 2, 100, ["Jean Dupont", "se35 5000 0000 0549 1000 0003", "essesess"]),
            (2, 0x08, 2, 100, ["Jean\nDupont", "FR7630006000011234567890189", "", "", new string('é', 140)]),
        ];
        for (var index = 0; index < seeds.Length; index++)
        {
            var (kind, options, scale, number, fields) = seeds[index];
            var header = new byte[3 + sizeof(long)];
            (header[0], header[1], header[2]) = (kind, options, scale);
            BinaryPrimitives.WriteInt64LittleEndian(header.AsSpan(3), number);
            yield return FuzzSeed.FromText($"payment-payload-{index}", header, string.Join('\0', fields));
        }
    }
}
