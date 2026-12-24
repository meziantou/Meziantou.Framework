using System.Numerics;
using System.Runtime.InteropServices;

namespace Meziantou.Framework.Barcodes.Internal.Pdf417;

/// <summary>
/// Reads a PDF417 symbol (ISO/IEC 15438): the codewords of each row, placed by the row indicators, the Reed-Solomon error
/// correction over GF(929), the Text, Byte and Numeric compaction modes of the data, and the Macro PDF417 control block.
/// </summary>
/// <remarks>
/// Each row of the matrix is read on its own: a symbol row drawn on several matrix rows gets a vote per matrix row, and a
/// codeword that no row could read is an error for the error correction.
/// </remarks>
internal static class Pdf417Decoder
{
    private const int TextLatch = 900;
    private const int ByteLatch = 901;
    private const int NumericLatch = 902;
    private const int ByteShift = 913;
    private const int ReaderInitialisation = 921;
    private const int ByteLatchMultipleOf6 = 924;
    private const int MacroTerminator = 922;
    private const int MacroOptionalField = 923;
    private const int EciGeneralPurpose = 925;
    private const int EciUserDefined = 926;
    private const int EciCharacterSet = 927;
    private const int MacroControlBlock = 928;

    private static ReadOnlySpan<byte> MixedCharacters => "0123456789&\r\t,:#-.$/+%*=^"u8;

    private static ReadOnlySpan<byte> PunctuationCharacters => ";<>@[\\]_`~!\r\t,:\n-.$/\"|*()?{}'"u8;

    private enum TextSubMode
    {
        Alpha,
        Lower,
        Mixed,
        Punctuation,
    }

    /// <summary>Decodes the modules of a symbol, each row of the matrix running from the start pattern to the stop pattern.</summary>
    /// <returns>The reason of the failure, or <see langword="null"/>.</returns>
    public static string? TryDecode(bool[,] modules, DecodedDataBuilder data, out int correctedErrorCount)
    {
        correctedErrorCount = 0;
        var height = modules.GetLength(0);
        var width = modules.GetLength(1);
        if (!IsSymbolWidth(width))
            return $"A matrix {width} modules wide is not the width of a PDF417 symbol.";

        var columns = ((width - 1) / Pdf417Patterns.CodewordWidth) - 4;
        var rows = new List<int[]>();
        for (var row = 0; row < height; row++)
        {
            var values = new int[width];
            for (var column = 0; column < width; column++)
            {
                values[column] = modules[row, column] ? 1 : 0;
            }

            // A row read from the right, in a mirrored or upside-down symbol, ends with the start pattern
            if (ReadPattern(values, 0, Pdf417Patterns.CodewordWidth) != Pdf417Patterns.StartPattern)
            {
                Array.Reverse(values);
            }

            rows.Add(values);
        }

        return TryDecodeRows(rows, columns, data, out correctedErrorCount);
    }

    /// <summary>Gets whether a row of this many modules can be a row of a symbol: 1 to 30 data columns.</summary>
    public static bool IsSymbolWidth(int width) => (width - 1) % Pdf417Patterns.CodewordWidth is 0 && ((width - 1) / Pdf417Patterns.CodewordWidth) - 4 is >= 1 and <= 30;

    /// <summary>Decodes the rows of modules of a symbol, 1 for dark, each from the start pattern to the stop pattern.</summary>
    public static string? TryDecodeRows(IReadOnlyList<int[]> rows, int columns, DecodedDataBuilder data, out int correctedErrorCount)
    {
        correctedErrorCount = 0;

        // The votes of the rows: the value of each codeword, and the row count, column count and level of the indicators
        // (values below 30). A vote for a codeword is a key of its row, its column and its value, sorted after the rows.
        var votes = new Votes(columns);
        Span<int> rowCountVotes = stackalloc int[30];
        Span<int> levelVotes = stackalloc int[30];
        Span<int> columnCountVotes = stackalloc int[30];
        rowCountVotes.Clear();
        levelVotes.Clear();
        columnCountVotes.Clear();
        var values = new (int Cluster, int Value)[columns + 2];
        foreach (var row in rows)
        {
            ReadRow(row, columns, values, ref votes, rowCountVotes, levelVotes, columnCountVotes);
        }

        var rowsValue = GetMostVoted(rowCountVotes);
        var levelValue = GetMostVoted(levelVotes);
        if (rowsValue < 0 || levelValue < 0)
            return "The row indicators of the PDF417 symbol cannot be read.";

        var rowCount = (rowsValue * 3) + (levelValue % 3) + 1;
        var level = levelValue / 3;
        var columnCountValue = GetMostVoted(columnCountVotes);
        if (columnCountValue >= 0 && columnCountValue + 1 != columns)
            return "The row indicators of the PDF417 symbol do not match its width.";

        if (rowCount is < 3 or > 90 || level > 8 || rowCount * columns > 928)
            return "The row indicators of the PDF417 symbol are not valid.";

        var codewords = new int[rowCount * columns];
        votes.GetMostVoted(codewords);

        var errorCorrectionCount = Pdf417ErrorCorrection.GetCodewordCount(level);
        if (errorCorrectionCount >= codewords.Length)
            return "The PDF417 symbol has more error correction codewords than codewords.";

        correctedErrorCount = Pdf417ErrorCorrection.Correct(codewords, errorCorrectionCount);
        if (correctedErrorCount < 0)
            return "The PDF417 symbol has more errors than the error correction can fix.";

        // The symbol length descriptor counts itself, the data and the pad codewords
        var dataCount = codewords[0];
        if (dataCount < 1 || dataCount > codewords.Length - errorCorrectionCount)
            return "The symbol length descriptor of the PDF417 symbol is not valid.";

        return DecodeData(codewords.AsSpan(1, dataCount - 1), data);
    }

    private static void ReadRow(int[] row, int columns, (int Cluster, int Value)[] values, ref Votes votes, Span<int> rowCountVotes, Span<int> levelVotes, Span<int> columnCountVotes)
    {
        var width = Pdf417Patterns.CodewordWidth;
        if (ReadPattern(row, 0, width) != Pdf417Patterns.StartPattern)
            return;

        // The left and right row indicators give the row number and, depending on the cluster, the row count, the column
        // count or the error correction level (ISO/IEC 15438, 5.6)
        Span<int> clusterCounts = stackalloc int[3];
        clusterCounts.Clear();
        for (var i = 0; i < values.Length; i++)
        {
            values[i] = Pdf417Patterns.TryGetCodeword(ReadPattern(row, width * (i + 1), width), out var cluster, out var value) ? (cluster, value) : (-1, -1);
            if (cluster >= 0)
            {
                clusterCounts[cluster]++;
            }
        }

        var best = Math.Max(clusterCounts[0], Math.Max(clusterCounts[1], clusterCounts[2]));
        if (best is 0)
            return;

        var rowCluster = clusterCounts.IndexOf(best);
        var (leftCluster, left) = values[0];
        var (rightCluster, right) = values[^1];
        var rowGroup = leftCluster == rowCluster ? left / 30 : rightCluster == rowCluster ? right / 30 : -1;
        if (rowGroup < 0)
            return;

        var rowNumber = (rowGroup * 3) + rowCluster;
        if (leftCluster == rowCluster)
        {
            (rowCluster switch { 0 => rowCountVotes, 1 => levelVotes, _ => columnCountVotes })[left % 30]++;
        }

        if (rightCluster == rowCluster)
        {
            (rowCluster switch { 0 => columnCountVotes, 1 => rowCountVotes, _ => levelVotes })[right % 30]++;
        }

        for (var column = 0; column < columns; column++)
        {
            var (cluster, value) = values[column + 1];
            if (cluster == rowCluster)
            {
                votes.Add(rowNumber, column, value);
            }
        }
    }

    private static int ReadPattern(int[] row, int start, int count)
    {
        if (start + count > row.Length)
            return -1;

        var value = 0;
        for (var i = 0; i < count; i++)
        {
            value = (value << 1) | row[start + i];
        }

        return value;
    }

    // The value with the most votes, the smallest one of a tie, or -1 without votes
    private static int GetMostVoted(ReadOnlySpan<int> votes)
    {
        var best = -1;
        var bestCount = 0;
        for (var value = 0; value < votes.Length; value++)
        {
            if (votes[value] > bestCount)
            {
                best = value;
                bestCount = votes[value];
            }
        }

        return best;
    }

    // The votes for the codewords: a key of the row, the column and the value of each vote
    [StructLayout(LayoutKind.Auto)]
    private struct Votes(int columns)
    {
        private const int ValueBits = 10;

        private long[] _keys = [];
        private int _count;

        public void Add(int row, int column, int value)
        {
            if (_count == _keys.Length)
            {
                Array.Resize(ref _keys, Math.Max(64, 2 * _keys.Length));
            }

            _keys[_count++] = ((((long)row * columns) + column) << ValueBits) | (long)value;
        }

        /// <summary>
        /// Writes the most voted value of each codeword of the symbol, the smallest one of a tie, or 0 without votes: the
        /// sorted keys of a codeword come in the order of their values.
        /// </summary>
        public readonly void GetMostVoted(Span<int> codewords)
        {
            codewords.Clear();
            var keys = _keys.AsSpan(0, _count);
            keys.Sort();
            var i = 0;
            while (i < keys.Length)
            {
                var cell = keys[i] >> ValueBits;
                var (bestValue, bestCount) = (0, 0);
                while (i < keys.Length && keys[i] >> ValueBits == cell)
                {
                    var key = keys[i];
                    var count = 0;
                    while (i < keys.Length && keys[i] == key)
                    {
                        count++;
                        i++;
                    }

                    if (count > bestCount)
                    {
                        (bestValue, bestCount) = ((int)(key & ((1 << ValueBits) - 1)), count);
                    }
                }

                if (cell < codewords.Length)
                {
                    codewords[(int)cell] = bestValue;
                }
            }
        }
    }

    private static string? DecodeData(ReadOnlySpan<int> codewords, DecodedDataBuilder data)
    {
        // A symbol starts in the Alpha sub-mode of the Text compaction
        var subMode = TextSubMode.Alpha;
        var i = 0;
        while (i < codewords.Length)
        {
            var codeword = codewords[i];
            string? error;
            switch (codeword)
            {
                case < TextLatch:
                    subMode = DecodeText(codewords, ref i, subMode, data);
                    break;

                case TextLatch:
                    i++;
                    subMode = TextSubMode.Alpha;
                    break;

                case ByteLatch or ByteLatchMultipleOf6:
                    i++;
                    error = DecodeBytes(codewords, ref i, codeword is ByteLatchMultipleOf6, data);
                    if (error is not null)
                        return error;

                    subMode = TextSubMode.Alpha;
                    break;

                case NumericLatch:
                    i++;
                    error = DecodeNumeric(codewords, ref i, data);
                    if (error is not null)
                        return error;

                    subMode = TextSubMode.Alpha;
                    break;

                case ByteShift:
                    if (i + 1 >= codewords.Length || codewords[i + 1] >= 256)
                        return "A byte shift of the PDF417 symbol is not followed by a byte.";

                    data.AppendByte(codewords[i + 1]);
                    i += 2;
                    break;

                case EciCharacterSet or EciGeneralPurpose or EciUserDefined:
                    // The Text compaction goes on in the same sub-mode after the designator
                    error = ReadEci(codewords, ref i, data);
                    if (error is not null)
                        return error;

                    break;

                case ReaderInitialisation:
                    i++;
                    break;

                case MacroControlBlock:
                    error = ReadMacroControlBlock(codewords, ref i, data);
                    if (error is not null)
                        return error;

                    subMode = TextSubMode.Alpha;
                    break;

                default:
                    return $"The codeword {codeword} of the PDF417 symbol is not supported.";
            }
        }

        return null;
    }

    // The control block (ISO/IEC 15438, Annex H): the segment index on 2 codewords, the file identifier, the optional fields,
    // and a terminator in the last symbol
    private static string? ReadMacroControlBlock(ReadOnlySpan<int> codewords, ref int i, DecodedDataBuilder data)
    {
        const string Error = "The Macro PDF417 control block of the symbol is not valid.";
        if (data.MacroPdf417 is not null || i + 2 >= codewords.Length || codewords[i + 1] >= TextLatch || codewords[i + 2] >= TextLatch)
            return Error;

        var index = ((codewords[i + 1] * 900) + codewords[i + 2]).ToString(CultureInfo.InvariantCulture);
        if (index.Length < 2 || index[0] is not '1')
            return Error;

        i += 3;
        var fileId = new StringBuilder();
        for (; i < codewords.Length && codewords[i] < TextLatch; i++)
        {
            fileId.Append(codewords[i].ToString("D3", CultureInfo.InvariantCulture));
        }

        var info = new MacroPdf417Info(int.Parse(index.AsSpan(1), NumberStyles.None, CultureInfo.InvariantCulture), fileId.ToString());
        while (i < codewords.Length && codewords[i] is MacroOptionalField)
        {
            if (i + 1 >= codewords.Length)
                return Error;

            var designator = codewords[i + 1];
            i += 2;
            var field = codewords[i..];
            var length = field.IndexOfAny(MacroOptionalField, MacroTerminator, MacroControlBlock);
            if (length >= 0)
            {
                field = field[..length];
            }

            i += field.Length;
            ReadMacroField(designator, field, info);
        }

        if (i < codewords.Length && codewords[i] is MacroTerminator)
        {
            info.IsLastSegment = true;
            i++;
        }

        data.MacroPdf417 = info;
        return null;
    }

    // The fields describe the file: the data can be read without the ones that are unknown or not valid
    private static void ReadMacroField(int designator, ReadOnlySpan<int> field, MacroPdf417Info info)
    {
        switch (designator)
        {
            case 0:
                info.FileName = ReadMacroText(field);
                break;

            case 1:
                info.SegmentCount = (int?)ReadMacroNumber(field, minimum: 1, maximum: 99_999);
                break;

            case 2:
                info.Timestamp = ReadMacroNumber(field, minimum: 0, DateTimeOffset.MaxValue.ToUnixTimeSeconds()) is { } seconds ? DateTimeOffset.FromUnixTimeSeconds(seconds) : null;
                break;

            case 3:
                info.Sender = ReadMacroText(field);
                break;

            case 4:
                info.Addressee = ReadMacroText(field);
                break;

            case 5:
                info.FileSize = ReadMacroNumber(field, minimum: 0, long.MaxValue);
                break;

            case 6:
                info.Checksum = (int?)ReadMacroNumber(field, minimum: 0, ushort.MaxValue);
                break;
        }
    }

    private static string? ReadMacroText(ReadOnlySpan<int> field)
    {
        var data = new DecodedDataBuilder();
        return DecodeData(field, data) is null ? data.GetText(isGs1: false) : null;
    }

    // The numbers are in the Numeric compaction without its latch, which some encoders write
    private static long? ReadMacroNumber(ReadOnlySpan<int> field, long minimum, long maximum)
    {
        var data = new DecodedDataBuilder();
        var i = field is [NumericLatch, ..] ? 1 : 0;
        if (DecodeNumeric(field, ref i, data) is not null ||
            !long.TryParse(data.GetText(isGs1: false), NumberStyles.None, CultureInfo.InvariantCulture, out var value) ||
            value < minimum || value > maximum)
        {
            return null;
        }

        return value;
    }

    // An ECI designator changes the character set, not the compaction mode: each mode reads the ones in its data
    private static bool IsEci(int codeword) => codeword is EciCharacterSet or EciGeneralPurpose or EciUserDefined;

    private static int GetEciLength(int codeword) => codeword is EciUserDefined ? 3 : 2;

    private static string? ReadEci(ReadOnlySpan<int> codewords, ref int i, DecodedDataBuilder data)
    {
        var codeword = codewords[i];
        var end = i + GetEciLength(codeword);
        if (end > codewords.Length)
            return "The ECI designator of the PDF417 symbol is not complete.";

        data.SetEci(codeword switch
        {
            EciCharacterSet => codewords[i + 1],
            EciGeneralPurpose => 810900 + codewords[i + 1],
            _ => ((codewords[i + 1] + 1) * 900) + codewords[i + 2],
        });
        i = end;
        return null;
    }

    private static TextSubMode DecodeText(ReadOnlySpan<int> codewords, ref int i, TextSubMode subMode, DecodedDataBuilder data)
    {
        // The sub-mode of the next character only, after a shift
        TextSubMode? shift = null;
        while (i < codewords.Length)
        {
            var codeword = codewords[i];
            if (codeword == ByteShift)
            {
                // The Text compaction resumes in the same sub-mode after the byte; a shift before it was padding
                shift = null;
                if (i + 1 >= codewords.Length || codewords[i + 1] >= 256)
                    return subMode;

                data.AppendByte(codewords[i + 1]);
                i += 2;
                continue;
            }

            if (codeword >= TextLatch)
                return subMode;

            i++;
            foreach (var value in (ReadOnlySpan<int>)[codeword / 30, codeword % 30])
            {
                var mode = shift ?? subMode;
                shift = null;
                switch (mode)
                {
                    case TextSubMode.Alpha:
                        switch (value)
                        {
                            case < 26:
                                data.AppendByte('A' + value);
                                break;
                            case 26:
                                data.AppendByte(' ');
                                break;
                            case 27:
                                subMode = TextSubMode.Lower;
                                break;
                            case 28:
                                subMode = TextSubMode.Mixed;
                                break;
                            default:
                                shift = TextSubMode.Punctuation;
                                break;
                        }

                        break;

                    case TextSubMode.Lower:
                        switch (value)
                        {
                            case < 26:
                                data.AppendByte('a' + value);
                                break;
                            case 26:
                                data.AppendByte(' ');
                                break;
                            case 27:
                                shift = TextSubMode.Alpha;
                                break;
                            case 28:
                                subMode = TextSubMode.Mixed;
                                break;
                            default:
                                shift = TextSubMode.Punctuation;
                                break;
                        }

                        break;

                    case TextSubMode.Mixed:
                        switch (value)
                        {
                            case < 25:
                                data.AppendByte(MixedCharacters[value]);
                                break;
                            case 25:
                                subMode = TextSubMode.Punctuation;
                                break;
                            case 26:
                                data.AppendByte(' ');
                                break;
                            case 27:
                                subMode = TextSubMode.Lower;
                                break;
                            case 28:
                                subMode = TextSubMode.Alpha;
                                break;
                            default:
                                shift = TextSubMode.Punctuation;
                                break;
                        }

                        break;

                    default:
                        if (value < 29)
                        {
                            data.AppendByte(PunctuationCharacters[value]);
                        }
                        else if (subMode is TextSubMode.Punctuation)
                        {
                            // Latch to Alpha; after a shift, 29 is padding
                            subMode = TextSubMode.Alpha;
                        }

                        break;
                }
            }
        }

        return subMode;
    }

    private static string? DecodeBytes(ReadOnlySpan<int> codewords, ref int i, bool isMultipleOf6, DecodedDataBuilder data)
    {
        // The codewords of the bytes, up to the end of the Byte compaction: the ECI designators between them do not end it
        var count = 0;
        for (var position = i; position < codewords.Length;)
        {
            if (codewords[position] < TextLatch)
            {
                count++;
                position++;
            }
            else if (IsEci(codewords[position]))
            {
                position += GetEciLength(codewords[position]);
            }
            else
            {
                break;
            }
        }

        // Groups of 5 codewords hold 6 bytes in base 900. After 901, the last bytes are one codeword each: a last group of
        // 5 codewords is 5 bytes, since 6 bytes would have been a group after 924.
        var groupedCount = 5 * (isMultipleOf6 ? count / 5 : Math.Max(0, (count - 1) / 5));
        var read = 0;
        var value = 0UL;
        Span<byte> bytes = stackalloc byte[6];
        while (i < codewords.Length)
        {
            var codeword = codewords[i];
            if (IsEci(codeword))
            {
                var error = ReadEci(codewords, ref i, data);
                if (error is not null)
                    return error;

                continue;
            }

            if (codeword >= TextLatch)
                break;

            i++;
            read++;
            if (read > groupedCount)
            {
                data.AppendByte(codeword & 0xFF);
                continue;
            }

            value = (value * 900) + (ulong)codeword;
            if (read % 5 is not 0)
                continue;

            for (var k = 5; k >= 0; k--)
            {
                bytes[k] = (byte)value;
                value >>= 8;
            }

            foreach (var b in bytes)
            {
                data.AppendByte(b);
            }

            value = 0;
        }

        return null;
    }

    private static string? DecodeNumeric(ReadOnlySpan<int> codewords, ref int i, DecodedDataBuilder data)
    {
        // Groups of up to 15 codewords are a number in base 900, whose decimal digits follow a leading 1. An ECI designator
        // ends a group, not the Numeric compaction.
        while (i < codewords.Length && (codewords[i] < TextLatch || IsEci(codewords[i])))
        {
            if (IsEci(codewords[i]))
            {
                var error = ReadEci(codewords, ref i, data);
                if (error is not null)
                    return error;

                continue;
            }

            var value = BigInteger.Zero;
            var count = 0;
            while (count < 15 && i < codewords.Length && codewords[i] < TextLatch)
            {
                value = (value * 900) + codewords[i++];
                count++;
            }

            var digits = value.ToString(CultureInfo.InvariantCulture);
            if (digits.Length < 2 || digits[0] != '1')
                return "A numeric group of the PDF417 symbol is not valid.";

            data.AppendText(digits[1..]);
        }

        return null;
    }
}
