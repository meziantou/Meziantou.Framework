using System.Numerics;
using System.Runtime.InteropServices;

namespace Meziantou.Framework.Barcodes.Internal;

/// <summary>
/// Chooses the mask of a standard QR code by the penalty rules of ISO/IEC 18004 (7.8.3).
/// </summary>
/// <remarks>
/// The rows of the matrix are bit sets (bit <c>c</c> is the module of column <c>c</c>), so each rule is evaluated 64
/// modules at a time with bitwise operations, and without branches that depend on the modules. The bit sets have 64, 128
/// or 192 bits, the fewest that hold a row of the symbol:
/// <list type="bullet">
/// <item>Rule 1: each run of 5 or more modules of the same color in a row or column scores 3 + (length - 5).</item>
/// <item>Rule 2: each 2x2 block of modules of the same color scores 3.</item>
/// <item>Rule 3: each finder-like pattern (10111010000 or 00001011101) in a row or column scores 40.</item>
/// <item>Rule 4: the proportion of dark modules scores 10 per full 5% away from 50%.</item>
/// </list>
/// </remarks>
internal static class MaskEvaluator
{
    // The largest symbol (version 40) has 177 modules per side
    private const int MaxSize = 192;

    // Every mask pattern only depends on the row modulo 12 (2, 3, 4 and 6 divide 12)
    private const int MaskRowPeriod = 12;

    // The bits of the mask patterns for 192 columns, 3 words per row: mask by mask, then row modulo 12
    private static readonly ulong[] MaskPatterns = CreateMaskPatterns();

    // The bit sets of the layouts have 3 words of 64 bits per row
    private const int WordsPerRow = 3;

    // The layout of each version (index 1 to 40), created on first use
    private static readonly SymbolLayout?[] Layouts = new SymbolLayout?[41];

    /// <summary>
    /// Builds the QR code matrix using the mask pattern with the lowest penalty score among the 8 standard patterns.
    /// </summary>
    /// <remarks>
    /// The data is placed in bit sets, next to the function patterns of the version. Each candidate mask is applied to the
    /// bit sets and scored with its format information, and only the matrix of the best mask is written. When several
    /// masks have the same penalty, the lowest mask number wins.
    /// </remarks>
    public static bool[,] BuildMatrix(byte[] codewords, int version, ErrorCorrectionLevel ecLevel)
    {
        var layout = GetLayout(version);
        return layout.Size switch
        {
            <= 64 => BuildMatrix<Row64>(layout, codewords, ecLevel),
            <= 128 => BuildMatrix<Row128>(layout, codewords, ecLevel),
            _ => BuildMatrix<Row192>(layout, codewords, ecLevel),
        };
    }

    private static bool[,] BuildMatrix<TRow>(SymbolLayout layout, byte[] codewords, ErrorCorrectionLevel ecLevel)
        where TRow : unmanaged, IRow<TRow>
    {
        var size = layout.Size;
        Span<ulong> words = stackalloc ulong[size * WordsPerRow];
        layout.FunctionModules.CopyTo(words);
        var placer = new DataBitPlacer(words, layout.ReservedModules, codewords);
        MatrixBuilder.VisitDataModules(size, ref placer);

        var valid = FirstBits<TRow>(size);
        Span<TRow> modules = stackalloc TRow[size];
        Span<TRow> maskable = stackalloc TRow[size];
        Span<TRow> masked = stackalloc TRow[size];
        for (var row = 0; row < size; row++)
        {
            modules[row] = CreateRow<TRow>(words, row);
            maskable[row] = ~CreateRow<TRow>(layout.ReservedModules, row) & valid;
        }

        Span<MatrixBuilder.FormatInfoModule> formatInfoModules = stackalloc MatrixBuilder.FormatInfoModule[MatrixBuilder.FormatInfoModuleCount];
        MatrixBuilder.GetFormatInfoModules(size, formatInfoModules);

        var bestMask = 0;
        var bestPenalty = int.MaxValue;
        for (var mask = 0; mask < 8; mask++)
        {
            MaskRows(ecLevel, mask, formatInfoModules, modules, maskable, masked);
            var penalty = EvaluatePenalty<TRow>(masked);
            if (penalty < bestPenalty)
            {
                bestPenalty = penalty;
                bestMask = mask;
            }
        }

        MaskRows(ecLevel, bestMask, formatInfoModules, modules, maskable, masked);
        var matrix = new bool[size, size];
        for (var row = 0; row < size; row++)
        {
            CopyTo(masked[row], matrix, row, size);
        }

        return matrix;
    }

    // Applies the mask to the data modules, and sets the format information of the mask, which is in reserved modules
    private static void MaskRows<TRow>(ErrorCorrectionLevel ecLevel, int mask, ReadOnlySpan<MatrixBuilder.FormatInfoModule> formatInfoModules, Span<TRow> modules, ReadOnlySpan<TRow> maskable, Span<TRow> masked)
        where TRow : unmanaged, IRow<TRow>
    {
        var formatInfo = FormatInfo.GetFormatInfo(ecLevel, mask);
        foreach (var module in formatInfoModules)
        {
            var bit = SingleBit<TRow>(module.Column);
            modules[module.Row] = ((formatInfo >> module.Bit) & 1) is not 0 ? modules[module.Row] | bit : modules[module.Row] & ~bit;
        }

        Span<TRow> patterns = stackalloc TRow[MaskRowPeriod];
        var maskPatterns = MaskPatterns.AsSpan(mask * MaskRowPeriod * WordsPerRow, MaskRowPeriod * WordsPerRow);
        for (var row = 0; row < patterns.Length; row++)
        {
            patterns[row] = CreateRow<TRow>(maskPatterns, row);
        }

        for (var row = 0; row < modules.Length; row++)
        {
            masked[row] = modules[row] ^ (patterns[row % MaskRowPeriod] & maskable[row]);
        }
    }

    private static SymbolLayout GetLayout(int version)
    {
        // Two threads may create the layout of a version at the same time: they get equal layouts
        var layout = Volatile.Read(ref Layouts[version]);
        if (layout is null)
        {
            layout = SymbolLayout.Create(version);
            Volatile.Write(ref Layouts[version], layout);
        }

        return layout;
    }

    /// <summary>
    /// Evaluates the total penalty score for a QR code matrix of up to 192 modules per side.
    /// </summary>
    public static int EvaluatePenalty(bool[,] modules, int size)
    {
        ArgumentOutOfRangeException.ThrowIfGreaterThan(size, MaxSize);
        return size switch
        {
            <= 64 => EvaluatePenalty<Row64>(modules, size),
            <= 128 => EvaluatePenalty<Row128>(modules, size),
            _ => EvaluatePenalty<Row192>(modules, size),
        };
    }

    private static int EvaluatePenalty<TRow>(bool[,] modules, int size)
        where TRow : unmanaged, IRow<TRow>
    {
        Span<TRow> rows = stackalloc TRow[size];
        for (var row = 0; row < size; row++)
        {
            rows[row] = FromModules<TRow>(modules, row, size);
        }

        return EvaluatePenalty<TRow>(rows);
    }

    /// <param name="rows">The rows of the symbol, which is square: bit <c>c</c> of row <c>r</c> is the module (<c>r</c>, <c>c</c>), 1 for dark.</param>
    private static int EvaluatePenalty<TRow>(ReadOnlySpan<TRow> rows)
        where TRow : unmanaged, IRow<TRow>
    {
        var size = rows.Length;
        var valid = FirstBits<TRow>(size);

        // The columns that have a column on their right, and on their left
        var hasRight = FirstBits<TRow>(size - 1);
        var hasLeft = valid & ~FirstBits<TRow>(1);

        var penalty = 0;
        var darkCount = 0;

        // Rows of the previous iterations: equal[r] has the columns whose modules of rows r and r - 1 are equal,
        // fiveEqual[r] those whose modules of rows r - 4 to r are equal
        var equal1 = default(TRow);
        var equal2 = default(TRow);
        var equal3 = default(TRow);
        var previousFiveEqual = default(TRow);
        var previousRightEqual = default(TRow);
        for (var r = 0; r < size; r++)
        {
            var row = rows[r];
            var light = ~row & valid;
            darkCount += row.PopCount();

            // Rule 1, in the row: the columns c whose modules c - 4 to c are equal. A run of length n has n - 4 of them,
            // and the first one starts the run, so the run scores n - 2.
            var leftEqual = ~(row ^ row.ShiftUp(1)) & hasLeft;
            var fiveEqual = leftEqual & leftEqual.ShiftUp(1) & leftEqual.ShiftUp(2) & leftEqual.ShiftUp(3);
            penalty += fiveEqual.PopCount() + (2 * (fiveEqual & ~fiveEqual.ShiftUp(1)).PopCount());

            // Rule 3, in the row: the patterns that start at each column. The modules out of the symbol are neither
            // dark nor light, so a pattern never extends past the end of the row.
            var light2 = light & light.ShiftDown(1);
            var light4 = light2 & light2.ShiftDown(2);
            var dark3 = row & row.ShiftDown(1) & row.ShiftDown(2);
            var core = row & light.ShiftDown(1) & dark3.ShiftDown(2) & light.ShiftDown(5) & row.ShiftDown(6);
            penalty += 40 * ((core & light4.ShiftDown(7)).PopCount() + (light4 & core.ShiftDown(4)).PopCount());

            // Rule 2: the blocks of rows r - 1 and r, at columns c and c + 1
            var rightEqual = ~(row ^ row.ShiftDown(1)) & hasRight;
            if (r > 0)
            {
                var upEqual = ~(row ^ rows[r - 1]) & valid;
                penalty += 3 * (rightEqual & previousRightEqual & upEqual).PopCount();

                // Rule 1, in the columns
                var columnFiveEqual = upEqual & equal1 & equal2 & equal3;
                penalty += columnFiveEqual.PopCount() + (2 * (columnFiveEqual & ~previousFiveEqual).PopCount());
                previousFiveEqual = columnFiveEqual;
                equal3 = equal2;
                equal2 = equal1;
                equal1 = upEqual;
            }

            // Rule 3, in the columns: the patterns that end at row r
            if (r >= 10)
            {
                var columnLight4 = light & ~rows[r - 1] & ~rows[r - 2] & ~rows[r - 3];
                var columnCore = row & ~rows[r - 1] & rows[r - 2] & rows[r - 3] & rows[r - 4] & ~rows[r - 5] & rows[r - 6];
                var pattern1 = columnLight4 & rows[r - 4] & ~rows[r - 5] & rows[r - 6] & rows[r - 7] & rows[r - 8] & ~rows[r - 9] & rows[r - 10];
                var pattern2 = columnCore & ~rows[r - 7] & ~rows[r - 8] & ~rows[r - 9] & ~rows[r - 10] & valid;
                penalty += 40 * (pattern1.PopCount() + pattern2.PopCount());
            }

            previousRightEqual = rightEqual;
        }

        // Rule 4
        var darkPercent = (darkCount * 100) / (size * size);
        var prevMultiple = darkPercent - (darkPercent % 5);
        var nextMultiple = prevMultiple + 5;
        penalty += Math.Min(Math.Abs(prevMultiple - 50) / 5, Math.Abs(nextMultiple - 50) / 5) * 10;

        return penalty;
    }

    private static ulong[] CreateMaskPatterns()
    {
        var result = new ulong[8 * MaskRowPeriod * WordsPerRow];
        for (var mask = 0; mask < 8; mask++)
        {
            for (var row = 0; row < MaskRowPeriod; row++)
            {
                for (var col = 0; col < MaxSize; col++)
                {
                    if (MatrixBuilder.IsMasked(mask, row, col))
                    {
                        result[(((mask * MaskRowPeriod) + row) * WordsPerRow) + (col >> 6)] |= 1UL << col;
                    }
                }
            }
        }

        return result;
    }

    private static TRow CreateRow<TRow>(ReadOnlySpan<ulong> words, int row)
        where TRow : unmanaged, IRow<TRow>
    {
        var rowWords = words.Slice(row * WordsPerRow, WordsPerRow);
        return TRow.Create(rowWords[0], rowWords[1], rowWords[2]);
    }

    private static TRow SingleBit<TRow>(int index)
        where TRow : unmanaged, IRow<TRow>
    {
        var bit = 1UL << index;
        return TRow.Create(index < 64 ? bit : 0, index is >= 64 and < 128 ? bit : 0, index >= 128 ? bit : 0);
    }

    /// <summary>Gets the set of the first <paramref name="count"/> bits.</summary>
    private static TRow FirstBits<TRow>(int count)
        where TRow : unmanaged, IRow<TRow>
    {
        return TRow.Create(GetFirstBits(count), GetFirstBits(count - 64), GetFirstBits(count - 128));

        static ulong GetFirstBits(int count) => count switch
        {
            <= 0 => 0,
            >= 64 => ulong.MaxValue,
            _ => (1UL << count) - 1,
        };
    }

    private static TRow FromModules<TRow>(bool[,] modules, int row, int size)
        where TRow : unmanaged, IRow<TRow>
    {
        return TRow.Create(ReadBits(modules, row, 0, Math.Min(size, 64)), ReadBits(modules, row, 64, Math.Min(size, 128)), ReadBits(modules, row, 128, size));

        static ulong ReadBits(bool[,] modules, int row, int start, int end)
        {
            var bits = 0UL;
            for (var col = start; col < end; col++)
            {
                bits |= (modules[row, col] ? 1UL : 0UL) << col;
            }

            return bits;
        }
    }

    private static void CopyTo<TRow>(TRow value, bool[,] modules, int row, int size)
        where TRow : unmanaged, IRow<TRow>
    {
        WriteBits(modules, row, 0, Math.Min(size, 64), value.GetBits(0));
        WriteBits(modules, row, 64, Math.Min(size, 128), value.GetBits(1));
        WriteBits(modules, row, 128, size, value.GetBits(2));

        static void WriteBits(bool[,] modules, int row, int start, int end, ulong bits)
        {
            for (var col = start; col < end; col++)
            {
                modules[row, col] = ((bits >> col) & 1) is not 0;
            }
        }
    }

    /// <summary>
    /// The modules of a version that do not depend on the data, as bit sets of <see cref="WordsPerRow"/> words per row: the
    /// reserved modules, and the dark modules of the function patterns and of the version information. The modules of the
    /// format information are reserved and light.
    /// </summary>
    private sealed class SymbolLayout
    {
        private SymbolLayout(int size, ulong[] reservedModules, ulong[] functionModules)
        {
            Size = size;
            ReservedModules = reservedModules;
            FunctionModules = functionModules;
        }

        public int Size { get; }

        public ulong[] ReservedModules { get; }

        public ulong[] FunctionModules { get; }

        public static SymbolLayout Create(int version)
        {
            var builder = new MatrixBuilder(version);
            builder.PlaceFunctionPatternsAndData([]);
            var size = builder.Size;
            var reserved = new ulong[size * WordsPerRow];
            var function = new ulong[size * WordsPerRow];
            for (var row = 0; row < size; row++)
            {
                for (var col = 0; col < size; col++)
                {
                    var index = (row * WordsPerRow) + (col >> 6);
                    reserved[index] |= (builder.IsReserved[row, col] ? 1UL : 0UL) << col;
                    function[index] |= (builder.Modules[row, col] ? 1UL : 0UL) << col;
                }
            }

            return new SymbolLayout(size, reserved, function);
        }
    }

    // Places the bits of the codewords in the data modules of bit sets of WordsPerRow words per row
    private ref struct DataBitPlacer : MatrixBuilder.IDataModuleVisitor
    {
        private readonly Span<ulong> _modules;
        private readonly ReadOnlySpan<ulong> _reservedModules;
        private readonly byte[] _codewords;
        private int _bitIndex;

        public DataBitPlacer(Span<ulong> modules, ReadOnlySpan<ulong> reservedModules, byte[] codewords)
        {
            _modules = modules;
            _reservedModules = reservedModules;
            _codewords = codewords;
        }

        public readonly bool IsReserved(int row, int col) => ((_reservedModules[(row * WordsPerRow) + (col >> 6)] >> col) & 1) is not 0;

        public bool Visit(int row, int col)
        {
            if (_bitIndex >= _codewords.Length * 8)
                return false;

            var bit = (ulong)((_codewords[_bitIndex >> 3] >> (7 - (_bitIndex & 7))) & 1);
            _modules[(row * WordsPerRow) + (col >> 6)] |= bit << col;
            _bitIndex++;
            return true;
        }
    }

    /// <summary>A set of bits: the modules of a row, bit <c>c</c> for column <c>c</c>.</summary>
    private interface IRow<TRow>
        where TRow : unmanaged, IRow<TRow>
    {
        /// <summary>Creates a set from its words of 64 bits, ignoring the words past its size.</summary>
        static abstract TRow Create(ulong bits0, ulong bits1, ulong bits2);

        static abstract TRow operator &(TRow left, TRow right);

        static abstract TRow operator |(TRow left, TRow right);

        static abstract TRow operator ^(TRow left, TRow right);

        static abstract TRow operator ~(TRow value);

        /// <summary>Gets a word of 64 bits, or 0 past the size of the set.</summary>
        ulong GetBits(int index);

        int PopCount();

        /// <summary>Moves each bit to the next column (bit <c>c</c> of the result is bit <c>c - count</c>), for a count from 1 to 63.</summary>
        TRow ShiftUp(int count);

        /// <summary>Moves each bit to the previous column (bit <c>c</c> of the result is bit <c>c + count</c>), for a count from 1 to 63.</summary>
        TRow ShiftDown(int count);
    }

    private readonly struct Row64 : IRow<Row64>
    {
        private readonly ulong _bits;

        private Row64(ulong bits) => _bits = bits;

        public static Row64 Create(ulong bits0, ulong bits1, ulong bits2) => new(bits0);

        public ulong GetBits(int index) => index is 0 ? _bits : 0;

        public int PopCount() => BitOperations.PopCount(_bits);

        public Row64 ShiftUp(int count) => new(_bits << count);

        public Row64 ShiftDown(int count) => new(_bits >> count);

        public static Row64 operator &(Row64 left, Row64 right) => new(left._bits & right._bits);

        public static Row64 operator |(Row64 left, Row64 right) => new(left._bits | right._bits);

        public static Row64 operator ^(Row64 left, Row64 right) => new(left._bits ^ right._bits);

        public static Row64 operator ~(Row64 value) => new(~value._bits);
    }

    [StructLayout(LayoutKind.Auto)]
    private readonly struct Row128 : IRow<Row128>
    {
        private readonly ulong _bits0;
        private readonly ulong _bits1;

        private Row128(ulong bits0, ulong bits1)
        {
            _bits0 = bits0;
            _bits1 = bits1;
        }

        public static Row128 Create(ulong bits0, ulong bits1, ulong bits2) => new(bits0, bits1);

        public ulong GetBits(int index) => index switch
        {
            0 => _bits0,
            1 => _bits1,
            _ => 0,
        };

        public int PopCount() => BitOperations.PopCount(_bits0) + BitOperations.PopCount(_bits1);

        public Row128 ShiftUp(int count) => new(_bits0 << count, (_bits1 << count) | (_bits0 >> (64 - count)));

        public Row128 ShiftDown(int count) => new((_bits0 >> count) | (_bits1 << (64 - count)), _bits1 >> count);

        public static Row128 operator &(Row128 left, Row128 right) => new(left._bits0 & right._bits0, left._bits1 & right._bits1);

        public static Row128 operator |(Row128 left, Row128 right) => new(left._bits0 | right._bits0, left._bits1 | right._bits1);

        public static Row128 operator ^(Row128 left, Row128 right) => new(left._bits0 ^ right._bits0, left._bits1 ^ right._bits1);

        public static Row128 operator ~(Row128 value) => new(~value._bits0, ~value._bits1);
    }

    [StructLayout(LayoutKind.Auto)]
    private readonly struct Row192 : IRow<Row192>
    {
        private readonly ulong _bits0;
        private readonly ulong _bits1;
        private readonly ulong _bits2;

        private Row192(ulong bits0, ulong bits1, ulong bits2)
        {
            _bits0 = bits0;
            _bits1 = bits1;
            _bits2 = bits2;
        }

        public static Row192 Create(ulong bits0, ulong bits1, ulong bits2) => new(bits0, bits1, bits2);

        public ulong GetBits(int index) => index switch
        {
            0 => _bits0,
            1 => _bits1,
            _ => _bits2,
        };

        public int PopCount() => BitOperations.PopCount(_bits0) + BitOperations.PopCount(_bits1) + BitOperations.PopCount(_bits2);

        public Row192 ShiftUp(int count) => new(_bits0 << count, (_bits1 << count) | (_bits0 >> (64 - count)), (_bits2 << count) | (_bits1 >> (64 - count)));

        public Row192 ShiftDown(int count) => new((_bits0 >> count) | (_bits1 << (64 - count)), (_bits1 >> count) | (_bits2 << (64 - count)), _bits2 >> count);

        public static Row192 operator &(Row192 left, Row192 right) => new(left._bits0 & right._bits0, left._bits1 & right._bits1, left._bits2 & right._bits2);

        public static Row192 operator |(Row192 left, Row192 right) => new(left._bits0 | right._bits0, left._bits1 | right._bits1, left._bits2 | right._bits2);

        public static Row192 operator ^(Row192 left, Row192 right) => new(left._bits0 ^ right._bits0, left._bits1 ^ right._bits1, left._bits2 ^ right._bits2);

        public static Row192 operator ~(Row192 value) => new(~value._bits0, ~value._bits1, ~value._bits2);
    }
}
