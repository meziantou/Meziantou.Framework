using System.Buffers;
using Meziantou.Framework.Barcodes.Internal.MicroQR;

namespace Meziantou.Framework.Barcodes.Internal;

/// <summary>
/// Reads the segments of the data codewords of standard QR, Micro QR and rMQR codes (ISO/IEC 18004, 7.4 and
/// ISO/IEC 23941, 7.4): the inverse of <see cref="QRCodeSegment.Write"/>.
/// </summary>
internal static class QRBitstreamReader
{
    private const string AlphanumericCharacters = "0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZ $%*+-./:";

    /// <summary>Reads the segments, or returns an error message.</summary>
    public static string? TryRead(ReadOnlySpan<byte> dataCodewords, int dataBitCount, QRCodeType type, int version, List<QRCodeSegment> segments, out QRCodeStructuredAppend? structuredAppend, out bool isGs1, out string? applicationIndicator)
    {
        structuredAppend = null;
        isGs1 = false;
        applicationIndicator = null;
        var reader = new BitReader(dataCodewords, dataBitCount);
        var modeIndicatorBits = QRSymbolFormat.GetModeIndicatorBits(type, version);
        var terminatorBits = type switch
        {
            QRCodeType.Standard => 4,
            QRCodeType.MicroQR => MicroQRVersion.GetTerminatorBits(version),
            _ => 3,
        };

        while (reader.Remaining > 0)
        {
            // The terminator is a run of zeros, shortened when the data fills the symbol (ISO/IEC 18004, 7.4.9). In Micro QR
            // codes, it reads as an empty numeric segment.
            if (reader.Peek(Math.Min(terminatorBits, reader.Remaining)) is 0)
                break;

            var indicator = reader.Read(modeIndicatorBits);
            if (indicator < 0)
                break;

            var mode = GetMode(type, version, indicator);
            switch (mode)
            {
                case EncodingMode.StructuredAppend:
                    if (segments.Count > 0 || structuredAppend is not null || isGs1 || applicationIndicator is not null)
                        return "The structured append header is not at the start of the data.";

                    var index = reader.Read(4);
                    var count = reader.Read(4);
                    var parity = reader.Read(8);
                    if (parity < 0)
                        return "The data ends in the structured append header.";

                    if (index > count)
                        return "The structured append header has a symbol position greater than the number of symbols.";

                    structuredAppend = new QRCodeStructuredAppend(index, count + 1, (byte)parity);
                    break;

                // After the structured append header and the ECI designators, before the data (ISO/IEC 18004, 7.4.8)
                case EncodingMode.Fnc1First or EncodingMode.Fnc1Second:
                    if (isGs1 || applicationIndicator is not null || segments.Exists(segment => segment.EncodingMode is not EncodingMode.Eci))
                        return "The FNC1 mode indicator is not at the start of the data.";

                    if (mode is EncodingMode.Fnc1First)
                    {
                        isGs1 = true;
                        break;
                    }

                    applicationIndicator = GetApplicationIndicator(reader.Read(8));
                    if (applicationIndicator is null)
                        return "The application indicator that follows the FNC1 mode indicator is not valid.";

                    break;

                case EncodingMode.Eci:
                    var assignmentNumber = ReadEciDesignator(ref reader);
                    if (assignmentNumber < 0)
                        return "The ECI designator is not valid.";

                    segments.Add(QRCodeSegment.FromDecoded(EncodingMode.Eci, text: null, bytes: null, assignmentNumber));
                    break;

                case EncodingMode.Hanzi:
                    // GB/T 18284: a subset indicator, 1 for GB 2312, then as many bits for the count as the Kanji mode
                    var subset = reader.Read(4);
                    var hanziCount = reader.Read(QRSymbolFormat.GetCharacterCountBits(type, version, EncodingMode.Kanji));
                    if (hanziCount < 0)
                        return "The data ends in the header of a Hanzi segment.";

                    if (subset is not 1)
                        return $"The subset {subset} of the Hanzi mode is not supported.";

                    var hanziError = ReadHanziSegment(ref reader, hanziCount, segments);
                    if (hanziError is not null)
                        return hanziError;

                    break;

                case EncodingMode.Numeric or EncodingMode.Alphanumeric or EncodingMode.Byte or EncodingMode.Kanji:
                    var characterCount = reader.Read(QRSymbolFormat.GetCharacterCountBits(type, version, mode.Value));
                    if (characterCount < 0)
                        return "The data ends in a character count indicator.";

                    var error = ReadSegment(ref reader, mode.Value, characterCount, segments);
                    if (error is not null)
                        return error;

                    break;

                default:
                    return $"The mode indicator {indicator} is not supported.";
            }
        }

        return null;
    }

    private static EncodingMode? GetMode(QRCodeType type, int version, int indicator)
    {
        return type switch
        {
            QRCodeType.Standard => indicator switch
            {
                1 => EncodingMode.Numeric,
                2 => EncodingMode.Alphanumeric,
                3 => EncodingMode.StructuredAppend,
                4 => EncodingMode.Byte,
                5 => EncodingMode.Fnc1First,
                7 => EncodingMode.Eci,
                8 => EncodingMode.Kanji,
                9 => EncodingMode.Fnc1Second,
                13 => EncodingMode.Hanzi,
                _ => null,
            },
            QRCodeType.MicroQR => indicator switch
            {
                0 => EncodingMode.Numeric,
                1 when version >= 2 => EncodingMode.Alphanumeric,
                2 when version >= 3 => EncodingMode.Byte,
                3 when version >= 3 => EncodingMode.Kanji,
                _ => null,
            },
            _ => indicator switch
            {
                1 => EncodingMode.Numeric,
                2 => EncodingMode.Alphanumeric,
                3 => EncodingMode.Byte,
                4 => EncodingMode.Kanji,
                5 => EncodingMode.Fnc1First,
                6 => EncodingMode.Fnc1Second,
                7 => EncodingMode.Eci,
                _ => null,
            },
        };
    }

    // ISO/IEC 18004, 7.4.8.3: two digits, or a letter as its ASCII code plus 100
    private static string? GetApplicationIndicator(int value) => value switch
    {
        >= 0 and < 100 => value.ToString("00", CultureInfo.InvariantCulture),
        >= 'A' + 100 and <= 'Z' + 100 or >= 'a' + 100 and <= 'z' + 100 => ((char)(value - 100)).ToString(),
        _ => null,
    };

    // ISO/IEC 18004, 7.4.2.2: 0bbbbbbb, 10bbbbbb bbbbbbbb, or 110bbbbb bbbbbbbb bbbbbbbb
    private static int ReadEciDesignator(ref BitReader reader)
    {
        var first = reader.Read(8);
        if (first < 0)
            return -1;

        if ((first & 0x80) is 0)
            return first;

        if ((first & 0xC0) is 0x80)
        {
            var second = reader.Read(8);
            return second < 0 ? -1 : ((first & 0x3F) << 8) | second;
        }

        if ((first & 0xE0) is 0xC0)
        {
            var rest = reader.Read(16);
            if (rest < 0)
                return -1;

            var value = ((first & 0x1F) << 16) | rest;
            return value <= 999999 ? value : -1;
        }

        return -1;
    }

    private static string? ReadSegment(ref BitReader reader, EncodingMode mode, int characterCount, List<QRCodeSegment> segments)
    {
        switch (mode)
        {
            case EncodingMode.Byte:
            {
                if (characterCount * 8 > reader.Remaining)
                    return "The data ends in a byte segment.";

                var bytes = new byte[characterCount];
                reader.Read(bytes);
                segments.Add(QRCodeSegment.FromDecoded(EncodingMode.Byte, text: null, bytes, eciAssignmentNumber: 0));
                return null;
            }

            // The values are read without checking the end of the data
            case EncodingMode.Kanji when characterCount * 13 > reader.Remaining:
                return "The data ends in a Kanji segment.";

            default:
            {
                char[]? rented = null;
                var characters = characterCount <= 256 ? stackalloc char[256] : (rented = ArrayPool<char>.Shared.Rent(characterCount));
                characters = characters[..characterCount];
                var error = mode switch
                {
                    EncodingMode.Numeric => ReadNumeric(ref reader, characters),
                    EncodingMode.Alphanumeric => ReadAlphanumeric(ref reader, characters),
                    _ => ReadKanji(ref reader, characters),
                };

                if (error is null)
                {
                    segments.Add(QRCodeSegment.FromDecoded(mode, new string(characters), bytes: null, eciAssignmentNumber: 0));
                }

                if (rented is not null)
                {
                    ArrayPool<char>.Shared.Return(rented);
                }

                return error;
            }
        }
    }

    private static string? ReadNumeric(ref BitReader reader, scoped Span<char> digits)
    {
        const string OutOfRangeError = "A numeric segment has a group of digits out of range.";
        for (; digits.Length >= 9 && reader.Remaining >= 30; digits = digits[9..])
        {
            var groups = reader.Read(30);
            var (first, second, third) = (groups >> 20, (groups >> 10) & 0x3FF, groups & 0x3FF);
            if (first >= 1000 || second >= 1000 || third >= 1000)
                return OutOfRangeError;

            WriteDigits(first, digits);
            WriteDigits(second, digits[3..]);
            WriteDigits(third, digits[6..]);
        }

        while (!digits.IsEmpty)
        {
            var groupLength = Math.Min(3, digits.Length);
            var value = reader.Read(groupLength switch { 3 => 10, 2 => 7, _ => 4 });
            if (value < 0)
                return "The data ends in a numeric segment.";

            if (value >= groupLength switch { 3 => 1000, 2 => 100, _ => 10 })
                return OutOfRangeError;

            for (var i = groupLength - 1; i >= 0; i--)
            {
                digits[i] = (char)('0' + (value % 10));
                value /= 10;
            }

            digits = digits[groupLength..];
        }

        return null;

        static void WriteDigits(int value, Span<char> digits)
        {
            // value / 10, for a value below 1000
            var tens = (value * 205) >> 11;
            var hundreds = (tens * 205) >> 11;
            digits[2] = (char)('0' + value - (tens * 10));
            digits[1] = (char)('0' + tens - (hundreds * 10));
            digits[0] = (char)('0' + hundreds);
        }
    }

    private static string? ReadAlphanumeric(ref BitReader reader, scoped Span<char> characters)
    {
        for (; characters.Length >= 2; characters = characters[2..])
        {
            var value = reader.Read(11);
            if (value < 0)
                return "The data ends in an alphanumeric segment.";

            if (value >= 45 * 45)
                return "An alphanumeric segment has a pair of characters out of range.";

            var (first, second) = Math.DivRem((uint)value, 45);
            characters[1] = AlphanumericCharacters[(int)second];
            characters[0] = AlphanumericCharacters[(int)first];
        }

        if (!characters.IsEmpty)
        {
            var value = reader.Read(6);
            if (value < 0)
                return "The data ends in an alphanumeric segment.";

            if (value >= 45)
                return "An alphanumeric segment has a character out of range.";

            characters[0] = AlphanumericCharacters[value];
        }

        return null;
    }

    private static string? ReadKanji(ref BitReader reader, scoped Span<char> characters)
    {
        for (var i = 0; i < characters.Length; i++)
        {
            characters[i] = DataAnalyzer.GetKanjiCharacter(reader.Read(13));
            if (characters[i] is '\0')
                return "A Kanji segment has a character that is not in the Shift JIS character set.";
        }

        return null;
    }

    // GB/T 18284: the 13-bit value is the GB 2312 code minus 0xA1A1 or 0xA6A1, in base 0x60
    private static string? ReadHanziSegment(ref BitReader reader, int characterCount, List<QRCodeSegment> segments)
    {
        if (characterCount * 13 > reader.Remaining)
            return "The data ends in a Hanzi segment.";

        var gb2312 = new byte[characterCount * 2];
        for (var i = 0; i < characterCount; i++)
        {
            var value = reader.Read(13);
            var code = ((value / 0x60) << 8) | (value % 0x60);
            code += code < 0x0A00 ? 0xA1A1 : 0xA6A1;
            gb2312[2 * i] = (byte)(code >> 8);
            gb2312[(2 * i) + 1] = (byte)code;
        }

        var text = DataAnalyzer.GetGb2312String(gb2312);
        if (text is null)
            return "A Hanzi segment has a character that is not in the GB 2312 character set.";

        segments.Add(QRCodeSegment.FromDecoded(EncodingMode.Hanzi, text, bytes: null, eciAssignmentNumber: 0));
        return null;
    }
}
