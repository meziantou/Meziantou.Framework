using System.Buffers.Binary;
using System.Runtime.InteropServices;

namespace Meziantou.Framework.Barcodes.Internal.Pdf417;

// ISO/IEC 15438:2015
internal static class Pdf417Encoder
{
    private const int MinRows = 3;
    private const int MaxRows = 90;
    private const int MaxColumns = 30;
    private const int MaxCodewords = 928;
    private const int PadCodeword = 900;

    /// <summary>Encodes the data and returns the module matrix, each row of the symbol repeated <see cref="Pdf417Options.RowHeight"/> times.</summary>
    /// <param name="data">The bytes to encode.</param>
    /// <param name="eci">The ECI assignment number to declare at the start of the data, or <see langword="null"/>.</param>
    /// <param name="options">The options, or <see langword="null"/> for the defaults.</param>
    public static bool[,] Encode(ReadOnlySpan<byte> data, int? eci, Pdf417Options? options)
    {
        // The first codeword is the symbol length descriptor
        var codewords = new List<int>(data.Length + 8) { 0 };
        Pdf417HighLevelEncoder.Encode(data, eci, codewords);

        return EncodeCodewords(codewords, options);
    }

    /// <summary>Returns the module matrix of data codewords, padded and followed by their error correction.</summary>
    /// <param name="codewords">The symbol length descriptor, whose value is set, followed by the data codewords.</param>
    /// <param name="options">The options, or <see langword="null"/> for the defaults.</param>
    internal static bool[,] EncodeCodewords(List<int> codewords, Pdf417Options? options) => EncodeCodewords(codewords, [], GetLayout(codewords.Count, options));

    /// <summary>Returns the module matrix of data codewords and of a control block, separated by the padding.</summary>
    /// <param name="codewords">The symbol length descriptor, whose value is set, followed by the data codewords.</param>
    /// <param name="controlBlock">The codewords of the Macro PDF417 control block, which end the data, or an empty span.</param>
    /// <param name="layout">The size of the symbol, large enough for the codewords.</param>
    internal static bool[,] EncodeCodewords(List<int> codewords, ReadOnlySpan<int> controlBlock, Pdf417Layout layout)
    {
        var (rows, columns, level, rowHeight) = layout;
        var dataCount = (rows * columns) - Pdf417ErrorCorrection.GetCodewordCount(level);
        while (codewords.Count < dataCount - controlBlock.Length)
        {
            codewords.Add(PadCodeword);
        }

        codewords.AddRange(controlBlock);
        codewords[0] = dataCount;
        var all = new int[rows * columns];
        codewords.CopyTo(all);
        Pdf417ErrorCorrection.Encode(all.AsSpan(0, dataCount), level, all.AsSpan(dataCount));

        return BuildMatrix(all, rows, columns, level, rowHeight);
    }

    /// <summary>Gets the size of the symbol that holds a number of data codewords, the symbol length descriptor included.</summary>
    /// <exception cref="InvalidOperationException">The codewords do not fit in a symbol that follows the options.</exception>
    internal static Pdf417Layout GetLayout(int dataCount, Pdf417Options? options)
    {
        // The recommended level, lowered (down to 2) when the data does not fit otherwise
        var maxRows = options?.MaximumRows ?? MaxRows;
        for (var level = options?.SecurityLevel ?? GetRecommendedLevel(dataCount); level >= (options?.SecurityLevel ?? 2); level--)
        {
            if (TryGetDimensions(dataCount + Pdf417ErrorCorrection.GetCodewordCount(level), options?.Columns, maxRows, out var rows, out var columns))
                return new Pdf417Layout(rows, columns, level, options?.RowHeight ?? 3);
        }

        var size = options?.Columns is { } requestedColumns ? $"{requestedColumns} columns and at most {maxRows} rows" : $"at most {maxRows} rows";
        var errorCorrection = options?.SecurityLevel is { } securityLevel ? $" with the error correction level {securityLevel}" : "";
        throw new InvalidOperationException($"The data does not fit in a PDF417 symbol of {size}{errorCorrection}.");
    }

    /// <summary>
    /// Gets the largest number of data codewords, the symbol length descriptor included, that <see cref="GetLayout"/> accepts
    /// with the recommended error correction level or the one of the options, or a number less than 1 when there is none.
    /// </summary>
    internal static int GetMaximumDataCount(Pdf417Options? options)
    {
        var maxRows = options?.MaximumRows ?? MaxRows;
        var capacity = 0;
        for (var columns = options?.Columns ?? 1; columns <= (options?.Columns ?? MaxColumns); columns++)
        {
            capacity = Math.Max(capacity, columns * Math.Min(maxRows, MaxCodewords / columns));
        }

        if (options?.SecurityLevel is { } level)
            return capacity - Pdf417ErrorCorrection.GetCodewordCount(level);

        var count = capacity;
        while (count > 0 && count + Pdf417ErrorCorrection.GetCodewordCount(GetRecommendedLevel(count)) > capacity)
        {
            count--;
        }

        return count;
    }

    // The minimum levels that ISO/IEC 15438 recommends (Annex E)
    private static int GetRecommendedLevel(int dataCount)
    {
        return dataCount switch
        {
            <= 40 => 2,
            <= 160 => 3,
            <= 320 => 4,
            _ => 5,
        };
    }

    private static bool TryGetDimensions(int count, int? requestedColumns, int maxRows, out int rows, out int columns)
    {
        if (requestedColumns is { } value)
        {
            columns = value;
            return TryGetRows(count, columns, maxRows, out rows);
        }

        // The number of columns that zint chooses (about 3 rows of codewords per column), or the closest one that fits
        var preferred = Math.Clamp((int)(0.5 + Math.Sqrt((count - 1) / 3.0)), 1, MaxColumns);
        for (var distance = 0; distance < MaxColumns; distance++)
        {
            foreach (var candidate in (ReadOnlySpan<int>)[preferred + distance, preferred - distance])
            {
                if (candidate is >= 1 and <= MaxColumns && TryGetRows(count, candidate, maxRows, out rows))
                {
                    columns = candidate;
                    return true;
                }
            }
        }

        (rows, columns) = (0, 0);
        return false;
    }

    private static bool TryGetRows(int count, int columns, int maxRows, out int rows)
    {
        rows = Math.Max(MinRows, (count + columns - 1) / columns);
        return rows <= maxRows && rows * columns <= MaxCodewords;
    }

    private static bool[,] BuildMatrix(int[] codewords, int rows, int columns, int level, int rowHeight)
    {
        var width = (Pdf417Patterns.CodewordWidth * (columns + 4)) + 1;
        var matrix = new bool[rows * rowHeight, width];
        for (var row = 0; row < rows; row++)
        {
            var top = row * rowHeight;
            var cluster = row % 3;
            var (left, right) = GetRowIndicators(row, rows, columns, level);

            // The modules of a row are contiguous
            var modules = unsafe(MemoryMarshal.CreateSpan(ref matrix[top, 0], width));
            var x = 0;
            Draw(modules, ref x, Pdf417Patterns.StartPattern, Pdf417Patterns.CodewordWidth);
            Draw(modules, ref x, Pdf417Patterns.GetPattern(cluster, left), Pdf417Patterns.CodewordWidth);
            for (var column = 0; column < columns; column++)
            {
                Draw(modules, ref x, Pdf417Patterns.GetPattern(cluster, codewords[(row * columns) + column]), Pdf417Patterns.CodewordWidth);
            }

            Draw(modules, ref x, Pdf417Patterns.GetPattern(cluster, right), Pdf417Patterns.CodewordWidth);
            Draw(modules, ref x, Pdf417Patterns.StopPattern, Pdf417Patterns.StopWidth);

            for (var repeat = 1; repeat < rowHeight; repeat++)
            {
                modules.CopyTo(unsafe(MemoryMarshal.CreateSpan(ref matrix[top + repeat, 0], width)));
            }
        }

        return matrix;
    }

    // The left and right row indicators (ISO/IEC 15438, 5.6): the number of rows, the number of columns and the error
    // correction level, spread on the three clusters
    private static (int Left, int Right) GetRowIndicators(int row, int rows, int columns, int level)
    {
        var rowGroup = 30 * (row / 3);
        var rowsValue = (rows - 1) / 3;
        var levelValue = (level * 3) + ((rows - 1) % 3);
        var columnsValue = columns - 1;
        return (row % 3) switch
        {
            0 => (rowGroup + rowsValue, rowGroup + columnsValue),
            1 => (rowGroup + levelValue, rowGroup + rowsValue),
            _ => (rowGroup + columnsValue, rowGroup + levelValue),
        };
    }

    private static void Draw(Span<bool> modules, ref int x, int pattern, int width)
    {
        // The modules are bytes of 0 or 1, written 8 at a time; the first module is the most significant bit
        var destination = unsafe(MemoryMarshal.AsBytes(modules.Slice(x, width)));
        var remaining = width;
        var index = 0;
        for (; remaining >= 8; remaining -= 8, index += 8)
        {
            // Byte i of the product has bit 7 - i of the byte at the position of that bit; adding 0x7F sets its bit 7
            // when it is not 0, without a carry to the next byte
            var spread = (((ulong)((pattern >> (remaining - 8)) & 0xFF) * 0x0101010101010101UL) & 0x0102040810204080UL) + 0x7F7F7F7F7F7F7F7FUL;
            BinaryPrimitives.WriteUInt64LittleEndian(destination[index..], (spread >> 7) & 0x0101010101010101UL);
        }

        for (; remaining > 0; remaining--, index++)
        {
            destination[index] = (byte)((pattern >> (remaining - 1)) & 1);
        }

        x += width;
    }
}
