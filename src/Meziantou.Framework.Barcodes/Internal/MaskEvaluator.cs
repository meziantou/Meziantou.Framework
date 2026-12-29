using System.Buffers.Binary;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.Arm;

namespace Meziantou.Framework.Barcodes.Internal;

/// <summary>
/// Chooses the mask of a standard QR code by the penalty rules of ISO/IEC 18004 (7.8.3), and reads the codewords of a
/// masked symbol.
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
        PlaceData(words, layout.DataRuns, codewords);

        var valid = FirstBits<TRow>(size);
        Span<TRow> maskable = stackalloc TRow[size];
        Span<TRow> masked = stackalloc TRow[size];
        for (var row = 0; row < size; row++)
        {
            maskable[row] = ~CreateRow<TRow>(layout.ReservedModules, row) & valid;
        }

        Span<MatrixBuilder.FormatInfoModule> formatInfoModules = stackalloc MatrixBuilder.FormatInfoModule[MatrixBuilder.FormatInfoModuleCount];
        MatrixBuilder.GetFormatInfoModules(size, formatInfoModules);

        var bestMask = 0;
        var bestPenalty = int.MaxValue;
        for (var mask = 0; mask < 8; mask++)
        {
            MaskRows(ecLevel, mask, formatInfoModules, words, maskable, masked);
            var penalty = EvaluatePenalty<TRow>(masked, bestPenalty);
            if (penalty < bestPenalty)
            {
                bestPenalty = penalty;
                bestMask = mask;
            }
        }

        MaskRows(ecLevel, bestMask, formatInfoModules, words, maskable, masked);
        var matrix = new bool[size, size];
        for (var row = 0; row < size; row++)
        {
            CopyTo(masked[row], matrix, row, size);
        }

        return matrix;
    }

    // Applies the mask to the data modules, and sets the format information of the mask, which is in reserved modules
    private static void MaskRows<TRow>(ErrorCorrectionLevel ecLevel, int mask, ReadOnlySpan<MatrixBuilder.FormatInfoModule> formatInfoModules, Span<ulong> words, ReadOnlySpan<TRow> maskable, Span<TRow> masked)
        where TRow : unmanaged, IRow<TRow>
    {
        // The format information is written in the words of the modules: a bit at a time, without a row of each type
        var formatInfo = FormatInfo.GetFormatInfo(ecLevel, mask);
        foreach (var module in formatInfoModules)
        {
            ref var word = ref words[(module.Row * WordsPerRow) + (module.Column >> 6)];
            var bit = 1UL << module.Column;
            word = ((formatInfo >> module.Bit) & 1) is not 0 ? word | bit : word & ~bit;
        }

        Span<TRow> patterns = stackalloc TRow[MaskRowPeriod];
        var maskPatterns = MaskPatterns.AsSpan(mask * MaskRowPeriod * WordsPerRow, MaskRowPeriod * WordsPerRow);
        for (var row = 0; row < patterns.Length; row++)
        {
            patterns[row] = CreateRow<TRow>(maskPatterns, row);
        }

        for (var row = 0; row < masked.Length; row++)
        {
            masked[row] = CreateRow<TRow>(words, row) ^ (patterns[row % MaskRowPeriod] & maskable[row]);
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

        return EvaluatePenalty<TRow>(rows, int.MaxValue);
    }

    /// <param name="rows">The rows of the symbol, which is square: bit <c>c</c> of row <c>r</c> is the module (<c>r</c>, <c>c</c>), 1 for dark.</param>
    /// <param name="limit">
    /// A penalty from which the exact value does not matter: as every rule adds to the penalty, the evaluation stops when
    /// the rows evaluated so far reach it, and returns a penalty of at least the limit.
    /// </param>
    private static int EvaluatePenalty<TRow>(ReadOnlySpan<TRow> rows, int limit)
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
            var fiveEqualStarts = fiveEqual & ~fiveEqual.ShiftUp(1);

            // Rule 3, in the row: the patterns that start at each column. The modules out of the symbol are neither
            // dark nor light, so a pattern never extends past the end of the row.
            var light2 = light & light.ShiftDown(1);
            var light4 = light2 & light2.ShiftDown(2);
            var dark3 = row & row.ShiftDown(1) & row.ShiftDown(2);
            var core = row & light.ShiftDown(1) & dark3.ShiftDown(2) & light.ShiftDown(5) & row.ShiftDown(6);

            // A pattern followed by light modules starts with a dark module, and one preceded by light modules with a
            // light module: no column starts both, and their union has the bits of both
            var patterns = (core & light4.ShiftDown(7)) | (light4 & core.ShiftDown(4));

            // Rule 2: the blocks of rows r - 1 and r, at columns c and c + 1. No module of row 0 equals the one above it,
            // as if the row above was its complement.
            var rightEqual = ~(row ^ row.ShiftDown(1)) & hasRight;
            var upEqual = ~(row ^ (r > 0 ? rows[r - 1] : ~row)) & valid;
            var blocks = rightEqual & previousRightEqual & upEqual;

            // Rule 1, in the columns
            var columnFiveEqual = upEqual & equal1 & equal2 & equal3;
            var columnFiveEqualStarts = columnFiveEqual & ~previousFiveEqual;
            previousFiveEqual = columnFiveEqual;
            equal3 = equal2;
            equal2 = equal1;
            equal1 = upEqual;

            // The sets of the same weight in the rows and in the columns are counted together
            penalty += (3 * blocks.PopCount()) + TRow.PopCount(fiveEqual, columnFiveEqual) + (2 * TRow.PopCount(fiveEqualStarts, columnFiveEqualStarts));

            // Rule 3, in the columns: the patterns that end at row r
            if (r >= 10)
            {
                var columnLight4 = light & ~rows[r - 1] & ~rows[r - 2] & ~rows[r - 3];
                var columnCore = row & ~rows[r - 1] & rows[r - 2] & rows[r - 3] & rows[r - 4] & ~rows[r - 5] & rows[r - 6];
                var pattern1 = columnLight4 & rows[r - 4] & ~rows[r - 5] & rows[r - 6] & rows[r - 7] & rows[r - 8] & ~rows[r - 9] & rows[r - 10];
                var pattern2 = columnCore & ~rows[r - 7] & ~rows[r - 8] & ~rows[r - 9] & ~rows[r - 10] & valid;
                penalty += 40 * TRow.PopCount(patterns, pattern1 | pattern2); // Row r is light in the first pattern, dark in the second
            }
            else
            {
                penalty += 40 * patterns.PopCount();
            }

            previousRightEqual = rightEqual;
            if (penalty >= limit)
                return penalty;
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
        // The modules of a row are contiguous bytes of 0 or 1
        var bytes = unsafe(MemoryMarshal.AsBytes(MemoryMarshal.CreateSpan(ref modules[row, 0], size)));
        WriteBits(bytes[..Math.Min(size, 64)], value.GetBits(0));
        if (size > 64)
        {
            WriteBits(bytes[64..Math.Min(size, 128)], value.GetBits(1));
        }

        if (size > 128)
        {
            WriteBits(bytes[128..], value.GetBits(2));
        }

        static void WriteBits(Span<byte> destination, ulong bits)
        {
            var index = 0;
            for (; index + 8 <= destination.Length; index += 8)
            {
                // Byte i of the product has bit i of the byte at bit i; adding 0x7F sets its bit 7 when it is not 0,
                // without a carry to the next byte
                var spread = ((((bits >> index) & 0xFF) * 0x0101010101010101UL) & 0x8040201008040201UL) + 0x7F7F7F7F7F7F7F7FUL;
                BinaryPrimitives.WriteUInt64LittleEndian(destination[index..], (spread >> 7) & 0x0101010101010101UL);
            }

            for (; index < destination.Length; index++)
            {
                destination[index] = (byte)((bits >> index) & 1);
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
        private SymbolLayout(int size, ulong[] reservedModules, ulong[] functionModules, DataRun[] dataRuns)
        {
            Size = size;
            ReservedModules = reservedModules;
            FunctionModules = functionModules;
            DataRuns = dataRuns;
        }

        public int Size { get; }

        public ulong[] ReservedModules { get; }

        public ulong[] FunctionModules { get; }

        /// <summary>The data modules, in the order of the bits of the codewords.</summary>
        public DataRun[] DataRuns { get; }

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

            return new SymbolLayout(size, reserved, function, CreateDataRuns(size, reserved));
        }

        private static DataRun[] CreateDataRuns(int size, ulong[] reserved)
        {
            var collector = new DataModuleCollector(reserved);
            MatrixBuilder.VisitDataModules(size, ref collector);
            var modules = collector.Modules;

            var runs = new List<DataRun>();
            for (var i = 0; i < modules.Count; i++)
            {
                // Two modules of the same row in adjacent columns of a word take 2 bits: the first one goes to the
                // module on the right, which is the next bit of the word
                var (row, column) = modules[i];
                var width = 1;
                if (i + 1 < modules.Count && modules[i + 1].Row == row && modules[i + 1].Column == column - 1 && ((column - 1) >> 6) == (column >> 6))
                {
                    column--;
                    width = 2;
                    i++;
                }

                var index = (row * WordsPerRow) + (column >> 6);
                var shift = column & 63;
                if (runs.Count > 0)
                {
                    var last = runs[^1];
                    if (last.Width == width && last.Shift == shift)
                    {
                        var next = last.Index + (last.Count * last.Step);
                        if (last.Count is 1 && Math.Abs(index - last.Index) is WordsPerRow)
                        {
                            runs[^1] = new DataRun(last.Index, index - last.Index, 2, shift, width);
                            continue;
                        }

                        if (last.Count > 1 && index == next)
                        {
                            runs[^1] = new DataRun(last.Index, last.Step, last.Count + 1, shift, width);
                            continue;
                        }
                    }
                }

                runs.Add(new DataRun(index, WordsPerRow, 1, shift, width));
            }

            return [.. runs];
        }
    }

    /// <summary>
    /// Data modules in consecutive rows, at the same columns: <see cref="Count"/> rows from the word <see cref="Index"/>,
    /// every <see cref="Step"/> words, of <see cref="Width"/> modules from the bit <see cref="Shift"/>.
    /// </summary>
    [StructLayout(LayoutKind.Auto)]
    private readonly struct DataRun(int index, int step, int count, int shift, int width)
    {
        // A version 40 symbol has about a thousand runs: the fields are as small as their values (a word of the 531
        // words, a step of 3 words up or down, up to 177 rows, and a bit of a word)
        private readonly short _index = (short)index;
        private readonly sbyte _step = (sbyte)step;
        private readonly byte _count = (byte)count;
        private readonly byte _shift = (byte)shift;
        private readonly byte _width = (byte)width;

        public int Index => _index;

        public int Step => _step;

        public int Count => _count;

        public int Shift => _shift;

        public int Width => _width;
    }

    private struct DataModuleCollector(ulong[] reserved) : MatrixBuilder.IDataModuleVisitor
    {
        public List<(int Row, int Column)> Modules { get; } = [];

        public readonly bool IsReserved(int row, int col) => ((reserved[(row * WordsPerRow) + (col >> 6)] >> col) & 1) is not 0;

        public readonly bool Visit(int row, int col)
        {
            Modules.Add((row, col));
            return true;
        }
    }

    /// <summary>
    /// Places the bits of the codewords in the data modules, in the order of <see cref="MatrixBuilder.VisitDataModules"/>,
    /// which the runs of the layout follow. The data modules after the last bit stay light.
    /// </summary>
    private static void PlaceData(Span<ulong> words, ReadOnlySpan<DataRun> runs, ReadOnlySpan<byte> codewords)
    {
        // The codewords followed by zero bytes: the bits are read from 64-bit loads at any byte of the codewords
        Span<byte> bytes = stackalloc byte[codewords.Length + sizeof(ulong)];
        codewords.CopyTo(bytes);
        bytes[codewords.Length..].Clear();

        var bitCount = codewords.Length * 8;
        var bitIndex = 0;
        foreach (var run in runs)
        {
            if (bitIndex >= bitCount)
                return;

            // The rows that have bits: the last row of 2 modules may have a single bit, followed by a zero bit of the
            // padding, which leaves its module light
            var width = run.Width;
            var shift = run.Shift;
            var step = run.Step;
            var index = run.Index;
            var remaining = Math.Min(run.Count, (bitCount - bitIndex + width - 1) / width);
            while (remaining > 0)
            {
                // At least 57 bits of a 64-bit load follow the bit: the first ones are the bits of the next rows. The
                // first bit goes to the module on the right, which is the next bit of the word.
                var window = BinaryPrimitives.ReadUInt64BigEndian(bytes.Slice(bitIndex >> 3, sizeof(ulong))) << (bitIndex & 7);
                var rows = Math.Min(remaining, 56 / width);
                for (var i = 0; i < rows; i++)
                {
                    words[index] |= (window >> (64 - width)) << shift;
                    window <<= width;
                    index += step;
                }

                bitIndex += rows * width;
                remaining -= rows;
            }
        }
    }

    /// <summary>
    /// Reads the codewords of a symbol of a version, whose data modules are masked: the inverse of <see cref="PlaceData"/>.
    /// </summary>
    public static byte[] ReadCodewords(bool[,] modules, int version, int maskPattern)
    {
        var layout = GetLayout(version);
        var size = layout.Size;
        Span<ulong> words = stackalloc ulong[size * WordsPerRow];
        var maskPatterns = MaskPatterns.AsSpan(maskPattern * MaskRowPeriod * WordsPerRow, MaskRowPeriod * WordsPerRow);
        for (var row = 0; row < size; row++)
        {
            // The modules of a row are contiguous bytes, 0 for a light one. The mask also flips the function patterns, which
            // the runs of data modules do not read.
            var rowModules = unsafe(MemoryMarshal.AsBytes(MemoryMarshal.CreateReadOnlySpan(ref modules[row, 0], size)));
            for (int word = 0, start = 0; start < size; word++, start += 64)
            {
                words[(row * WordsPerRow) + word] = ReadBits(rowModules[start..Math.Min(size, start + 64)]) ^ maskPatterns[((row % MaskRowPeriod) * WordsPerRow) + word];
            }
        }

        var codewords = new byte[QRCodeVersion.GetTotalCodewords(version)];
        var codewordIndex = 0;
        var buffer = 0UL;
        var bufferedBits = 0;
        foreach (var run in layout.DataRuns)
        {
            var width = run.Width;
            var shift = run.Shift;
            var step = run.Step;
            var index = run.Index;
            var mask = (1UL << width) - 1;
            for (var i = run.Count; i > 0; i--)
            {
                buffer = (buffer << width) | ((words[index] >> shift) & mask);
                bufferedBits += width;
                index += step;
                if (bufferedBits >= 32 && codewords.Length - codewordIndex >= sizeof(uint))
                {
                    bufferedBits -= 32;
                    BinaryPrimitives.WriteUInt32BigEndian(codewords.AsSpan(codewordIndex), (uint)(buffer >> bufferedBits));
                    codewordIndex += sizeof(uint);
                }
            }
        }

        // The last codewords. The last data modules, fewer than 8, are in none.
        for (; codewordIndex < codewords.Length; codewordIndex++)
        {
            bufferedBits -= 8;
            codewords[codewordIndex] = (byte)(buffer >> bufferedBits);
        }

        return codewords;

        static ulong ReadBits(ReadOnlySpan<byte> modules)
        {
            var bits = 0UL;
            var i = 0;
            if (Vector128.IsHardwareAccelerated)
            {
                for (; i <= modules.Length - Vector128<byte>.Count; i += Vector128<byte>.Count)
                {
                    bits |= (ulong)(ushort)~Vector128.Equals(Vector128.Create(modules.Slice(i, Vector128<byte>.Count)), Vector128<byte>.Zero).ExtractMostSignificantBits() << i;
                }
            }

            for (; i < modules.Length; i++)
            {
                bits |= (modules[i] is not 0 ? 1UL : 0UL) << i;
            }

            return bits;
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

        /// <summary>Counts the bits of both sets.</summary>
        static abstract int PopCount(TRow first, TRow second);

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

        public static int PopCount(Row64 first, Row64 second)
        {
            // ARM64 counts the bits of a vector register: both words are counted with one move to a vector. The counts of
            // the bytes are added in 16 bits, as two sets of 128 or 192 bits can have more than 255 bits.
            if (AdvSimd.Arm64.IsSupported)
                return AdvSimd.Arm64.AddAcrossWidening(AdvSimd.PopCount(Vector128.Create(first._bits, second._bits).AsByte())).ToScalar();

            return BitOperations.PopCount(first._bits) + BitOperations.PopCount(second._bits);
        }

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

        public static int PopCount(Row128 first, Row128 second)
        {
            if (AdvSimd.Arm64.IsSupported)
            {
                var counts = AdvSimd.PopCount(Vector128.Create(first._bits0, first._bits1).AsByte()) + AdvSimd.PopCount(Vector128.Create(second._bits0, second._bits1).AsByte());
                return AdvSimd.Arm64.AddAcrossWidening(counts).ToScalar();
            }

            return first.PopCount() + second.PopCount();
        }

        public int PopCount()
        {
            // ARM64 counts the bits of a vector register: one count for both words saves moving each of them to a vector
            if (AdvSimd.Arm64.IsSupported)
                return AdvSimd.Arm64.AddAcrossWidening(AdvSimd.PopCount(Vector128.Create(_bits0, _bits1).AsByte())).ToScalar();

            return BitOperations.PopCount(_bits0) + BitOperations.PopCount(_bits1);
        }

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

        public static int PopCount(Row192 first, Row192 second)
        {
            if (AdvSimd.Arm64.IsSupported)
            {
                var counts = AdvSimd.PopCount(Vector128.Create(first._bits0, first._bits1).AsByte())
                    + AdvSimd.PopCount(Vector128.Create(first._bits2, second._bits2).AsByte())
                    + AdvSimd.PopCount(Vector128.Create(second._bits0, second._bits1).AsByte());
                return AdvSimd.Arm64.AddAcrossWidening(counts).ToScalar();
            }

            return first.PopCount() + second.PopCount();
        }

        public int PopCount()
        {
            // ARM64 counts the bits of a vector register, as for Row128
            if (AdvSimd.Arm64.IsSupported)
            {
                var counts = AdvSimd.PopCount(Vector128.Create(_bits0, _bits1).AsByte()) + AdvSimd.PopCount(Vector128.CreateScalar(_bits2).AsByte());
                return AdvSimd.Arm64.AddAcrossWidening(counts).ToScalar();
            }

            return BitOperations.PopCount(_bits0) + BitOperations.PopCount(_bits1) + BitOperations.PopCount(_bits2);
        }

        public Row192 ShiftUp(int count) => new(_bits0 << count, (_bits1 << count) | (_bits0 >> (64 - count)), (_bits2 << count) | (_bits1 >> (64 - count)));

        public Row192 ShiftDown(int count) => new((_bits0 >> count) | (_bits1 << (64 - count)), (_bits1 >> count) | (_bits2 << (64 - count)), _bits2 >> count);

        public static Row192 operator &(Row192 left, Row192 right) => new(left._bits0 & right._bits0, left._bits1 & right._bits1, left._bits2 & right._bits2);

        public static Row192 operator |(Row192 left, Row192 right) => new(left._bits0 | right._bits0, left._bits1 | right._bits1, left._bits2 | right._bits2);

        public static Row192 operator ^(Row192 left, Row192 right) => new(left._bits0 ^ right._bits0, left._bits1 ^ right._bits1, left._bits2 ^ right._bits2);

        public static Row192 operator ~(Row192 value) => new(~value._bits0, ~value._bits1, ~value._bits2);
    }
}
