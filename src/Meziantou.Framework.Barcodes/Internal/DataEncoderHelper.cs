using System.Buffers;

namespace Meziantou.Framework.Barcodes.Internal;

/// <summary>
/// Shared data encoding methods used by all QR code types.
/// </summary>
internal static class DataEncoderHelper
{
    /// <summary>Writes a segment of text: its mode and character count indicators, then its characters.</summary>
    public static void WriteSegment(BitBuffer buffer, ReadOnlySpan<char> text, EncodingMode mode, QRCodeType type, int version)
    {
        var count = mode is EncodingMode.Byte ? Encoding.UTF8.GetByteCount(text) : text.Length;
        WriteSegmentHeader(buffer, mode, count, type, version);
        if (mode is not EncodingMode.Byte)
        {
            EncodeText(buffer, text, mode);
            return;
        }

        byte[]? rented = null;
        var bytes = count <= 256 ? stackalloc byte[256] : (rented = ArrayPool<byte>.Shared.Rent(count));
        buffer.Append(bytes[..Encoding.UTF8.GetBytes(text, bytes)]);
        if (rented is not null)
        {
            ArrayPool<byte>.Shared.Return(rented);
        }
    }

    public static void WriteSegmentHeader(BitBuffer buffer, EncodingMode mode, int characterCount, QRCodeType type, int version)
    {
        buffer.Append(QRSymbolFormat.GetModeIndicatorValue(type, version, mode), QRSymbolFormat.GetModeIndicatorBits(type, version));
        buffer.Append(characterCount, QRSymbolFormat.GetCharacterCountBits(type, version, mode));
    }

    /// <summary>Writes the characters of a segment of text, in a mode that is not the byte mode.</summary>
    public static void EncodeText(BitBuffer buffer, ReadOnlySpan<char> text, EncodingMode mode)
    {
        switch (mode)
        {
            case EncodingMode.Numeric:
                EncodeNumeric(buffer, text);
                break;
            case EncodingMode.Alphanumeric:
                EncodeAlphanumeric(buffer, text);
                break;
            case EncodingMode.Kanji:
                EncodeKanji(buffer, text);
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(mode));
        }
    }

    private static void EncodeNumeric(BitBuffer buffer, ReadOnlySpan<char> text)
    {
        for (; text.Length >= 9; text = text[9..])
        {
            buffer.Append((GetNumber(text[..3]) << 20) | (GetNumber(text[3..6]) << 10) | GetNumber(text[6..9]), 30);
        }

        for (; text.Length >= 3; text = text[3..])
        {
            buffer.Append(GetNumber(text[..3]), 10);
        }

        if (text.Length is 2)
        {
            buffer.Append(((text[0] - '0') * 10) + (text[1] - '0'), 7);
        }
        else if (text.Length is 1)
        {
            buffer.Append(text[0] - '0', 4);
        }

        static int GetNumber(ReadOnlySpan<char> digits) => (digits[0] * 100) + (digits[1] * 10) + digits[2] - ('0' * 111);
    }

    private static void EncodeAlphanumeric(BitBuffer buffer, ReadOnlySpan<char> text)
    {
        for (; text.Length >= 2; text = text[2..])
        {
            buffer.Append((DataAnalyzer.GetAlphanumericValue(text[0]) * 45) + DataAnalyzer.GetAlphanumericValue(text[1]), 11);
        }

        if (text.Length is 1)
        {
            buffer.Append(DataAnalyzer.GetAlphanumericValue(text[0]), 6);
        }
    }

    private static void EncodeKanji(BitBuffer buffer, ReadOnlySpan<char> text)
    {
        for (; !text.IsEmpty; text = text[1..])
        {
            var value = DataAnalyzer.GetKanjiValue(text[0]);
            if (value < 0)
                break;

            buffer.Append(value, 13);
        }

        if (text.IsEmpty)
            return;

        // The segments read from a symbol can have other characters, which are in Shift JIS too
        var bytes = DataAnalyzer.GetShiftJisBytes(text);
        for (var i = 0; i < bytes.Length; i += 2)
        {
            buffer.Append(DataAnalyzer.GetKanjiValue(bytes[i], bytes[i + 1]), 13);
        }
    }

    public static void AddTerminatorAndPadding(BitBuffer buffer, int totalDataBits, int terminatorMaxBits)
    {
        if (buffer.BitCount > totalDataBits)
        {
            throw new InvalidOperationException("The data is too long to be encoded in a QR code.");
        }

        var terminatorLength = Math.Min(terminatorMaxBits, totalDataBits - buffer.BitCount);
        if (terminatorLength > 0)
        {
            buffer.Append(0, terminatorLength);
        }

        // Pad to byte boundary
        var padBits = (8 - (buffer.BitCount % 8)) % 8;
        if (padBits > 0)
        {
            buffer.Append(0, padBits);
        }

        // Add pad bytes to fill capacity
        while (totalDataBits - buffer.BitCount >= 32)
        {
            buffer.Append(unchecked((int)0xEC11EC11), 32);
        }

        var padIndex = 0;
        while (buffer.BitCount < totalDataBits)
        {
            buffer.Append(padIndex % 2 == 0 ? 0xEC : 0x11, 8);
            padIndex++;
        }
    }
}
