using System.Buffers;
using System.Buffers.Binary;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.Arm;
using System.Runtime.Intrinsics.X86;

namespace Meziantou.Framework.Barcodes.Internal;

/// <summary>
/// Chooses the mask of a standard QR code by the penalty rules of ISO/IEC 18004 (7.8.3), and reads the codewords of a
/// masked symbol.
/// </summary>
/// <remarks>
/// The rows of the matrix are bit sets (bit <c>c</c> is the module of column <c>c</c>), so each rule is evaluated 64
/// modules at a time with bitwise operations, and without branches that depend on the modules. The vectors hold the same 64
/// modules of the symbols of 2 or 4 masks (<see cref="IWord{TWord}"/>), so these masks are evaluated at the same time:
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

    private const int MaskCount = 8;

    // The bits of the mask patterns for 192 columns: row modulo 12, then the 3 words of the row, then mask by mask
    private static readonly ulong[] MaskPatterns = CreateMaskPatterns();

    // The bit sets of the layouts have 3 words of 64 bits per row
    private const int WordsPerRow = 3;

    // The layout of each version (index 1 to 40), created on first use
    private static readonly SymbolLayout?[] Layouts = new SymbolLayout?[41];

    /// <summary>
    /// Builds the QR code matrix using the mask pattern with the lowest penalty score among the 8 standard patterns.
    /// </summary>
    /// <remarks>
    /// The data is placed in bit sets, next to the function patterns of the version. Each candidate mask is applied to a
    /// copy of the bit sets and scored with its format information, and only the matrix of the best mask is written. When several
    /// masks have the same penalty, the lowest mask number wins.
    /// </remarks>
    public static bool[,] BuildMatrix(byte[] codewords, int version, ErrorCorrectionLevel ecLevel)
    {
        var layout = GetLayout(version);
        var size = layout.Size;
        Span<ulong> words = stackalloc ulong[size * WordsPerRow];
        layout.FunctionModules.CopyTo(words);
        PlaceData(words, layout.DataRuns, codewords);

        var length = GetSymbolsLength(size);
        var buffer = ArrayPool<ulong>.Shared.Rent(length);
        var symbols = buffer.AsSpan(0, length);
        symbols.Clear();
        ApplyMasks(layout, words, ecLevel, symbols);

        Span<int> penalties = stackalloc int[MaskCount];
        EvaluatePenalties(symbols, size, penalties, MaximumLanes);
        var bestMask = 0;
        for (var mask = 1; mask < penalties.Length; mask++)
        {
            if (penalties[mask] < penalties[bestMask])
            {
                bestMask = mask;
            }
        }

        var matrix = new bool[size, size];
        for (var row = 0; row < size; row++)
        {
            // The modules of a row are contiguous bytes of 0 or 1
            var modules = unsafe(MemoryMarshal.AsBytes(MemoryMarshal.CreateSpan(ref matrix[row, 0], size)));
            for (var word = 0; word * 64 < size; word++)
            {
                WriteBits(modules[(word * 64)..Math.Min(size, (word + 1) * 64)], symbols[GetSymbolsIndex(size, row, word) + bestMask]);
            }
        }

        ArrayPool<ulong>.Shared.Return(buffer);
        return matrix;
    }

    // The symbols of the 8 masks: row by row, the words of the row, then mask by mask. Light modules surround them: the
    // evaluation reads the 10 rows above each row, and the words on the left and on the right of each word.
    private const int RowsAbove = 10;

    private static int GetStride(int size) => ((size + 63) >> 6) + 1;

    private static int GetSymbolsLength(int size) => (((size + RowsAbove) * GetStride(size)) + 1) * MaskCount;

    private static int GetSymbolsIndex(int size, int row, int word) => (((row + RowsAbove) * GetStride(size)) + word + 1) * MaskCount;

    // Applies each mask to the data modules, and sets the format information of the mask, which is in reserved modules
    private static void ApplyMasks(SymbolLayout layout, ReadOnlySpan<ulong> words, ErrorCorrectionLevel ecLevel, Span<ulong> symbols)
    {
        for (var row = 0; row < layout.Size; row++)
        {
            for (var word = 0; word * 64 < layout.Size; word++)
            {
                var index = (row * WordsPerRow) + word;
                var modules = words[index];
                var maskable = ~layout.ReservedModules[index] & GetFirstBits(layout.Size - (word * 64));
                var patterns = MaskPatterns.AsSpan((((row % MaskRowPeriod) * WordsPerRow) + word) * MaskCount, MaskCount);
                var masked = symbols.Slice(GetSymbolsIndex(layout.Size, row, word), MaskCount);
                for (var mask = 0; mask < masked.Length; mask += Vector128<ulong>.Count)
                {
                    (Vector128.Create(modules) ^ (Vector128.Create(patterns[mask..]) & Vector128.Create(maskable))).CopyTo(masked[mask..]);
                }
            }
        }

        // The modules of the format information are light until then
        Span<MatrixBuilder.FormatInfoModule> formatInfoModules = stackalloc MatrixBuilder.FormatInfoModule[MatrixBuilder.FormatInfoModuleCount];
        MatrixBuilder.GetFormatInfoModules(layout.Size, formatInfoModules);
        Span<ulong> formatInfos = stackalloc ulong[MaskCount];
        for (var mask = 0; mask < formatInfos.Length; mask++)
        {
            formatInfos[mask] = (ulong)FormatInfo.GetFormatInfo(ecLevel, mask);
        }

        foreach (var module in formatInfoModules)
        {
            var masked = symbols.Slice(GetSymbolsIndex(layout.Size, module.Row, module.Column >> 6), MaskCount);
            for (var mask = 0; mask < masked.Length; mask++)
            {
                masked[mask] |= ((formatInfos[mask] >> module.Bit) & 1) << module.Column;
            }
        }
    }

    // The largest number of symbols that a vector evaluates at the same time, or 1 without vectors
    private static int MaximumLanes => Word256.IsSupported ? 4 : Word128.IsSupported ? 2 : 1;

    /// <summary>Evaluates the penalty of 8 symbols of the same size.</summary>
    /// <param name="symbols">The modules of the symbols, at the indexes that <see cref="GetSymbolsIndex"/> gives.</param>
    /// <param name="size">The number of modules per side.</param>
    /// <param name="penalties">Receives the penalty of each symbol.</param>
    /// <param name="maximumLanes">The number of symbols to evaluate at the same time, when the processor supports it.</param>
    private static void EvaluatePenalties(ReadOnlySpan<ulong> symbols, int size, Span<int> penalties, int maximumLanes)
    {
        if (maximumLanes >= 4 && Word256.IsSupported)
        {
            EvaluatePenalties<Word256>(symbols, size, penalties);
        }
        else if (maximumLanes >= 2 && Word128.IsSupported)
        {
            EvaluatePenalties<Word128>(symbols, size, penalties);
        }
        else
        {
            EvaluatePenalties<Word64>(symbols, size, penalties);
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
        var symbols = new bool[MaskCount][,];
        symbols.AsSpan().Fill(modules);
        return EvaluatePenalties(symbols, size, MaximumLanes)[0];
    }

    /// <summary>Evaluates the penalty of 8 symbols, at most <paramref name="maximumLanes"/> (1, 2 or 4) at the same time.</summary>
    public static int[] EvaluatePenalties(bool[][,] symbols, int size, int maximumLanes)
    {
        ArgumentOutOfRangeException.ThrowIfNotEqual(symbols.Length, MaskCount);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(size, MaxSize);
        var words = new ulong[GetSymbolsLength(size)];
        for (var symbol = 0; symbol < symbols.Length; symbol++)
        {
            for (var row = 0; row < size; row++)
            {
                for (var column = 0; column < size; column++)
                {
                    words[GetSymbolsIndex(size, row, column >> 6) + symbol] |= (symbols[symbol][row, column] ? 1UL : 0UL) << column;
                }
            }
        }

        var penalties = new int[MaskCount];
        EvaluatePenalties(words, size, penalties, maximumLanes);
        return penalties;
    }

    private static void EvaluatePenalties<TWord>(ReadOnlySpan<ulong> symbols, int size, Span<int> penalties)
        where TWord : unmanaged, IWord<TWord>
    {
        var words = unsafe(MemoryMarshal.Cast<ulong, TWord>(symbols));
        for (var symbol = 0; symbol < penalties.Length; symbol += TWord.Count)
        {
            var penalty = default(TWord);
            var patternCount = default(TWord);
            var darkCount = default(TWord);
            for (var word = 0; word * 64 < size; word++)
            {
                EvaluateColumns(words[(symbol / TWord.Count)..], size, word, ref penalty, ref patternCount, ref darkCount);
            }

            for (var i = 0; i < TWord.Count; i++)
            {
                // Rule 4
                var darkPercent = ((int)darkCount.GetElement(i) * 100) / (size * size);
                var prevMultiple = darkPercent - (darkPercent % 5);
                var nextMultiple = prevMultiple + 5;
                penalties[symbol + i] = (int)penalty.GetElement(i) + (40 * (int)patternCount.GetElement(i)) + (Math.Min(Math.Abs(prevMultiple - 50) / 5, Math.Abs(nextMultiple - 50) / 5) * 10);
            }
        }
    }

    // Evaluates the rules 1 to 3, and counts the dark modules, for the runs, the blocks and the patterns that start in the 64
    // columns of a word. In the names, next3 has the modules 3 columns after each module, and above3 the ones 3 rows above.
    // The modules out of the symbol are light: the sets of light modules need a mask, not the ones that have a dark module
    // at both ends.
    private static void EvaluateColumns<TWord>(ReadOnlySpan<TWord> words, int size, int word, ref TWord penalty, ref TWord patternCount, ref TWord darkCount)
        where TWord : unmanaged, IWord<TWord>
    {
        var cell = MaskCount / TWord.Count;
        var stride = GetStride(size) * cell;
        var firstColumn = word * 64;
        var valid = TWord.Create(GetFirstBits(size - firstColumn));
        var hasNext = TWord.Create(GetFirstBits(size - firstColumn - 1));
        var hasNext10 = TWord.Create(GetFirstBits(size - firstColumn - 10));
        var hasNext4 = TWord.Create(GetFirstBits(size - firstColumn - 4));
        var isColumn0 = TWord.Create(word is 0 ? 1UL : 0);

        // Local copies: the JIT keeps them in registers
        var (penaltySum, patternSum, darkSum) = (penalty, patternCount, darkCount);
        var aboveNext1 = default(TWord);
        var index = GetSymbolsIndex(size, 0, word) / TWord.Count;
        for (var row = 0; row < size; row++, index += stride)
        {
            var left = words[index - cell];
            var modules = words[index];
            var right = words[index + cell];

            var previous1 = (modules << 1) | (left >> 63);
            var next1 = (modules >> 1) | (right << 63);
            var next2 = (modules >> 2) | (right << 62);
            var next3 = (modules >> 3) | (right << 61);
            var next4 = (modules >> 4) | (right << 60);
            var next5 = (modules >> 5) | (right << 59);
            var next6 = (modules >> 6) | (right << 58);
            var next7 = (modules >> 7) | (right << 57);
            var next8 = (modules >> 8) | (right << 56);
            var next9 = (modules >> 9) | (right << 55);
            var next10 = (modules >> 10) | (right << 54);

            // Rule 1, in the row: the columns whose module and the 4 next ones have the same color. A run of length n has n - 4
            // of them, and the first one starts the run, so the run scores n - 2.
            var darkRuns = modules & next1 & next2 & next3 & next4;
            var lightRuns = hasNext4 & ~(modules | next1 | next2 | next3 | next4);
            var runCounts = TWord.CountBits(darkRuns | lightRuns);
            var startCounts = TWord.CountBits((darkRuns & ~previous1) | (lightRuns & (previous1 | isColumn0)));

            // Rule 3, in the row: the patterns 10111010000 and 00001011101 that start at each column
            var patterns = hasNext10 & next4 & next6 & ~(next1 | next5 | next9)
                & ((modules & next2 & next3 & ~(next7 | next8 | next10)) | (next7 & next8 & next10 & ~(modules | next2 | next3)));

            // Rule 2: the blocks of this row and of the row above, at each column and the next one
            var above1 = words[index - stride];
            var isRow1 = row >= 1 ? hasNext : default;
            var blocks = (modules & next1 & above1 & aboveNext1) | (isRow1 & ~(modules | next1 | above1 | aboveNext1));
            aboveNext1 = next1;

            // Rule 1, in the columns
            var above2 = words[index - (2 * stride)];
            var above3 = words[index - (3 * stride)];
            var above4 = words[index - (4 * stride)];
            var above5 = words[index - (5 * stride)];
            var hasRow4 = row >= 4 ? valid : default;
            var isRow4 = row is 4 ? valid : default;
            darkRuns = modules & above1 & above2 & above3 & above4;
            lightRuns = hasRow4 & ~(modules | above1 | above2 | above3 | above4);
            runCounts = TWord.AddCounts(runCounts, TWord.CountBits(darkRuns | lightRuns));
            startCounts = TWord.AddCounts(startCounts, TWord.CountBits((darkRuns & ~above5) | (lightRuns & (above5 | isRow4))));

            // Rule 3, in the columns: the patterns that end at this row
            var above6 = words[index - (6 * stride)];
            var above7 = words[index - (7 * stride)];
            var above8 = words[index - (8 * stride)];
            var above9 = words[index - (9 * stride)];
            var above10 = words[index - (10 * stride)];
            var hasRow10 = row >= 10 ? valid : default;
            var columnPatterns = hasRow10 & above4 & above6 & ~(above1 | above5 | above9)
                & ((modules & above2 & above3 & ~(above7 | above8 | above10)) | (above7 & above8 & above10 & ~(modules | above2 | above3)));

            // A block scores 3; a run scores 1 per set of 5 modules, and 2 for its first set
            var blockCounts = TWord.CountBits(blocks);
            var twice = TWord.AddCounts(blockCounts, startCounts);
            penaltySum += TWord.Sum(TWord.AddCounts(TWord.AddCounts(blockCounts, runCounts), TWord.AddCounts(twice, twice)));
            patternSum += TWord.Sum(TWord.AddCounts(TWord.CountBits(patterns), TWord.CountBits(columnPatterns)));
            darkSum += TWord.Sum(TWord.CountBits(modules));
        }

        (penalty, patternCount, darkCount) = (penaltySum, patternSum, darkSum);
    }

    private static ulong[] CreateMaskPatterns()
    {
        var result = new ulong[MaskCount * MaskRowPeriod * WordsPerRow];
        for (var mask = 0; mask < MaskCount; mask++)
        {
            for (var row = 0; row < MaskRowPeriod; row++)
            {
                for (var col = 0; col < MaxSize; col++)
                {
                    if (MatrixBuilder.IsMasked(mask, row, col))
                    {
                        result[(((row * WordsPerRow) + (col >> 6)) * MaskCount) + mask] |= 1UL << col;
                    }
                }
            }
        }

        return result;
    }

    /// <summary>Gets the set of the first <paramref name="count"/> bits.</summary>
    private static ulong GetFirstBits(int count) => count switch
    {
        <= 0 => 0,
        >= 64 => ulong.MaxValue,
        _ => (1UL << count) - 1,
    };

    private static void WriteBits(Span<byte> destination, ulong bits)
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
        for (var row = 0; row < size; row++)
        {
            // The modules of a row are contiguous bytes, 0 for a light one. The mask also flips the function patterns, which
            // the runs of data modules do not read.
            var rowModules = unsafe(MemoryMarshal.AsBytes(MemoryMarshal.CreateReadOnlySpan(ref modules[row, 0], size)));
            for (int word = 0, start = 0; start < size; word++, start += 64)
            {
                words[(row * WordsPerRow) + word] = ReadBits(rowModules[start..Math.Min(size, start + 64)]) ^ MaskPatterns[((((row % MaskRowPeriod) * WordsPerRow) + word) * MaskCount) + maskPattern];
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

    /// <summary>64 modules of a row of <see cref="Count"/> symbols: the operations apply to each symbol.</summary>
    private interface IWord<TWord>
        where TWord : unmanaged, IWord<TWord>
    {
        /// <summary>Gets the number of symbols.</summary>
        static abstract int Count { get; }

        /// <summary>Creates a word that has the same modules for all the symbols.</summary>
        static abstract TWord Create(ulong value);

        ulong GetElement(int index);

        /// <summary>
        /// Counts the bits. The vectors keep a count per byte, from 0 to 8: <see cref="AddCounts"/> adds them, and
        /// <see cref="Sum"/> gives the total of each symbol, as long as the counts of a byte are less than 256.
        /// </summary>
        static abstract TWord CountBits(TWord word);

        static abstract TWord AddCounts(TWord left, TWord right);

        static abstract TWord Sum(TWord counts);

        static abstract TWord operator +(TWord left, TWord right);

        static abstract TWord operator &(TWord left, TWord right);

        static abstract TWord operator |(TWord left, TWord right);

        static abstract TWord operator ^(TWord left, TWord right);

        static abstract TWord operator ~(TWord value);

        static abstract TWord operator <<(TWord value, int count);

        static abstract TWord operator >>(TWord value, int count);
    }

    /// <summary>A symbol at a time, on the processors without vectors.</summary>
    private readonly struct Word64 : IWord<Word64>
    {
        private readonly ulong _value;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private Word64(ulong value) => _value = value;

        public static int Count => 1;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Word64 Create(ulong value) => new(value);

        public ulong GetElement(int index) => _value;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Word64 CountBits(Word64 word) => new((ulong)BitOperations.PopCount(word._value));

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Word64 AddCounts(Word64 left, Word64 right) => new(left._value + right._value);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Word64 Sum(Word64 counts) => counts;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Word64 operator +(Word64 left, Word64 right) => new(left._value + right._value);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Word64 operator &(Word64 left, Word64 right) => new(left._value & right._value);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Word64 operator |(Word64 left, Word64 right) => new(left._value | right._value);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Word64 operator ^(Word64 left, Word64 right) => new(left._value ^ right._value);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Word64 operator ~(Word64 value) => new(~value._value);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Word64 operator <<(Word64 value, int count) => new(value._value << count);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Word64 operator >>(Word64 value, int count) => new(value._value >> count);
    }

    /// <summary>Two symbols at a time.</summary>
    private readonly struct Word128 : IWord<Word128>
    {
        private readonly Vector128<ulong> _value;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private Word128(Vector128<ulong> value) => _value = value;

        public static bool IsSupported => AdvSimd.Arm64.IsSupported || Ssse3.IsSupported;

        public static int Count => 2;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Word128 Create(ulong value) => new(Vector128.Create(value));

        public ulong GetElement(int index) => _value.GetElement(index);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Word128 CountBits(Word128 word)
        {
            if (AdvSimd.IsSupported)
                return new(AdvSimd.PopCount(word._value.AsByte()).AsUInt64());

            // The number of bits of each half of a byte
            var counts = Vector128.Create((byte)0, 1, 1, 2, 1, 2, 2, 3, 1, 2, 2, 3, 2, 3, 3, 4);
            var low = word._value.AsByte() & Vector128.Create((byte)0xF);
            var high = (word._value >> 4).AsByte() & Vector128.Create((byte)0xF);
            return new((Ssse3.Shuffle(counts, low) + Ssse3.Shuffle(counts, high)).AsUInt64());
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Word128 AddCounts(Word128 left, Word128 right) => new((left._value.AsByte() + right._value.AsByte()).AsUInt64());

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Word128 Sum(Word128 counts)
        {
            if (AdvSimd.IsSupported)
                return new(AdvSimd.AddPairwiseWidening(AdvSimd.AddPairwiseWidening(AdvSimd.AddPairwiseWidening(counts._value.AsByte()))));

            return new(Sse2.SumAbsoluteDifferences(counts._value.AsByte(), Vector128<byte>.Zero).AsUInt64());
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Word128 operator +(Word128 left, Word128 right) => new(left._value + right._value);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Word128 operator &(Word128 left, Word128 right) => new(left._value & right._value);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Word128 operator |(Word128 left, Word128 right) => new(left._value | right._value);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Word128 operator ^(Word128 left, Word128 right) => new(left._value ^ right._value);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Word128 operator ~(Word128 value) => new(~value._value);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Word128 operator <<(Word128 value, int count) => new(value._value << count);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Word128 operator >>(Word128 value, int count) => new(value._value >> count);
    }

    /// <summary>Four symbols at a time.</summary>
    private readonly struct Word256 : IWord<Word256>
    {
        private readonly Vector256<ulong> _value;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private Word256(Vector256<ulong> value) => _value = value;

        public static bool IsSupported => Avx2.IsSupported;

        public static int Count => 4;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Word256 Create(ulong value) => new(Vector256.Create(value));

        public ulong GetElement(int index) => _value.GetElement(index);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Word256 CountBits(Word256 word)
        {
            // The number of bits of each half of a byte
            var counts = Vector256.Create(Vector128.Create((byte)0, 1, 1, 2, 1, 2, 2, 3, 1, 2, 2, 3, 2, 3, 3, 4));
            var low = word._value.AsByte() & Vector256.Create((byte)0xF);
            var high = (word._value >> 4).AsByte() & Vector256.Create((byte)0xF);
            return new((Avx2.Shuffle(counts, low) + Avx2.Shuffle(counts, high)).AsUInt64());
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Word256 AddCounts(Word256 left, Word256 right) => new((left._value.AsByte() + right._value.AsByte()).AsUInt64());

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Word256 Sum(Word256 counts) => new(Avx2.SumAbsoluteDifferences(counts._value.AsByte(), Vector256<byte>.Zero).AsUInt64());

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Word256 operator +(Word256 left, Word256 right) => new(left._value + right._value);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Word256 operator &(Word256 left, Word256 right) => new(left._value & right._value);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Word256 operator |(Word256 left, Word256 right) => new(left._value | right._value);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Word256 operator ^(Word256 left, Word256 right) => new(left._value ^ right._value);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Word256 operator ~(Word256 value) => new(~value._value);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Word256 operator <<(Word256 value, int count) => new(value._value << count);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Word256 operator >>(Word256 value, int count) => new(value._value >> count);
    }
}
