using System.Globalization;
using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Security.Cryptography;

namespace Meziantou.Framework.Barcodes.Internal.Pdf417;

/// <summary>
/// Splits data into the symbols of a Macro PDF417 sequence (ISO/IEC 15438, Annex H). Each symbol ends with a control block:
/// its index, the file identifier, the number of symbols, the description of the file in the first one, and a terminator in
/// the last one.
/// </summary>
internal static class Pdf417MacroEncoder
{
    private const int ControlBlock = 928;
    private const int OptionalField = 923;
    private const int Terminator = 922;
    private const int SegmentCountField = 1;

    private const int NumberBase = 900;
    private const int MaximumSegmentCount = 99_999;

    // The marker, the index on 2 codewords, the number of symbols on 4 codewords, and the terminator
    private const int FixedControlBlockLength = 1 + 2 + 4 + 1;

    // 44 digits are 15 codewords: no compaction mode holds more data per codeword
    private const int MaximumBytesPerCodeword = 3;

    // A longer prefix can need fewer codewords, when its last characters are enough for a denser compaction mode
    private const int LookAhead = 16;

    /// <param name="data">The bytes to encode.</param>
    /// <param name="eci">The ECI assignment number to declare at the start of each symbol, or <see langword="null"/>.</param>
    /// <param name="isText">Whether the bytes are UTF-8 text, whose characters are not split between symbols.</param>
    /// <param name="options">The options of the symbols, or <see langword="null"/>.</param>
    /// <param name="macroOptions">The options of the sequence, or <see langword="null"/>.</param>
    public static List<bool[,]> Encode(ReadOnlySpan<byte> data, int? eci, bool isText, Pdf417Options? options, MacroPdf417Options? macroOptions)
    {
        var fileId = GetFileId(data, macroOptions?.FileId);
        var description = GetDescription(macroOptions);
        var commonLength = 1 + FixedControlBlockLength + fileId.Length;
        var capacity = Pdf417Encoder.GetMaximumDataCount(options) - commonLength;

        var segments = new List<List<int>>();
        var position = 0;
        while (position < data.Length)
        {
            var available = segments.Count is 0 ? capacity - description.Count : capacity;
            var length = GetSegmentLength(data[position..], eci, isText, available);
            if (length is 0)
                throw new InvalidOperationException("The control block of a Macro PDF417 symbol leaves no space for the data in a symbol of this size.");

            if (segments.Count == MaximumSegmentCount)
                throw new InvalidOperationException($"The data does not fit in {MaximumSegmentCount} PDF417 symbols of this size.");

            var codewords = new List<int> { 0 };
            Pdf417HighLevelEncoder.Encode(data.Slice(position, length), eci, codewords);
            segments.Add(codewords);
            position += length;
        }

        // All the symbols have the same size
        var largest = segments.Max(segment => segment.Count) + commonLength - 1;
        largest = Math.Max(largest, segments[0].Count + commonLength - 1 + description.Count);
        var layout = Pdf417Encoder.GetLayout(largest, options);

        var result = new List<bool[,]>(segments.Count);
        for (var index = 0; index < segments.Count; index++)
        {
            var controlBlock = new List<int> { ControlBlock };
            AppendNumber(controlBlock, index);
            controlBlock.AddRange(fileId);
            controlBlock.Add(OptionalField);
            controlBlock.Add(SegmentCountField);
            AppendNumber(controlBlock, segments.Count);
            if (index is 0)
            {
                controlBlock.AddRange(description);
            }

            if (index == segments.Count - 1)
            {
                controlBlock.Add(Terminator);
            }

            result.Add(Pdf417Encoder.EncodeCodewords(segments[index], CollectionsMarshal.AsSpan(controlBlock), layout));
        }

        return result;
    }

    // The index and the number of symbols are 5 digits after a leading 1, in base 900
    private static void AppendNumber(List<int> codewords, int value)
    {
        var number = 100_000 + value;
        codewords.Add(number / NumberBase);
        codewords.Add(number % NumberBase);
    }

    private static int[] GetFileId(ReadOnlySpan<byte> data, string? fileId)
    {
        int[] result;
        if (fileId is null)
        {
            Span<byte> hash = stackalloc byte[SHA256.HashSizeInBytes];
            SHA256.HashData(data, hash);
            var value = BinaryPrimitives.ReadUInt64BigEndian(hash);
            result = new int[4];
            for (var i = 0; i < result.Length; i++)
            {
                result[i] = (int)(value % NumberBase);
                value /= NumberBase;
            }

            return result;
        }

        result = new int[fileId.Length / 3];
        for (var i = 0; i < result.Length; i++)
        {
            result[i] = int.Parse(fileId.AsSpan(3 * i, 3), NumberStyles.None, CultureInfo.InvariantCulture);
        }

        return result;
    }

    private static List<int> GetDescription(MacroPdf417Options? options)
    {
        var result = new List<int>();
        AppendText(result, 0, options?.FileName);
        if (options?.Timestamp is { } timestamp)
        {
            result.Add(OptionalField);
            result.Add(2);
            Pdf417HighLevelEncoder.EncodeNumeric(Encoding.ASCII.GetBytes(timestamp.ToUnixTimeSeconds().ToString("D11", CultureInfo.InvariantCulture)), result);
        }

        AppendText(result, 3, options?.Sender);
        AppendText(result, 4, options?.Addressee);
        return result;
    }

    private static void AppendText(List<int> codewords, int field, string? value)
    {
        if (value is null)
            return;

        codewords.Add(OptionalField);
        codewords.Add(field);
        Pdf417HighLevelEncoder.EncodeText(Encoding.ASCII.GetBytes(value), codewords);
    }

    // The length of a prefix that fits in the codewords, as long as possible, or 0
    private static int GetSegmentLength(ReadOnlySpan<byte> data, int? eci, bool isText, int available)
    {
        if (available <= 0)
            return 0;

        var maximum = Math.Min(data.Length, available * MaximumBytesPerCodeword);
        var ends = new List<int>(maximum);
        for (var end = 1; end <= maximum; end++)
        {
            // A UTF-8 character ends before a byte that is not a continuation byte
            if (!isText || end == data.Length || (data[end] & 0xC0) is not 0x80)
            {
                ends.Add(end);
            }
        }

        var codewords = new List<int>();
        var (low, high) = (-1, ends.Count);
        while (high - low > 1)
        {
            var middle = low + ((high - low) / 2);
            if (Fits(data[..ends[middle]], eci, available, codewords))
            {
                low = middle;
            }
            else
            {
                high = middle;
            }
        }

        for (var i = low + 1; i < ends.Count && i <= low + LookAhead; i++)
        {
            if (Fits(data[..ends[i]], eci, available, codewords))
            {
                low = i;
            }
        }

        return low < 0 ? 0 : ends[low];
    }

    private static bool Fits(ReadOnlySpan<byte> data, int? eci, int available, List<int> codewords)
    {
        codewords.Clear();
        Pdf417HighLevelEncoder.Encode(data, eci, codewords);
        return codewords.Count <= available;
    }
}
