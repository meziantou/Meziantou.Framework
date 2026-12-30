using System.Buffers;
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
/// The columns of the symbol are bit sets (bit <c>r</c> is the module of row <c>r</c>), so each rule is evaluated 64
/// modules at a time with bitwise operations, and without branches that depend on the modules. The vectors hold the same 64
/// modules of the symbols of 2, 4 or 8 masks (<see cref="IWord{TWord}"/>), so these masks are evaluated at the same time:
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
    private const int MaxSize = 177;

    // Every mask pattern only depends on the column modulo 12 (2, 3, 4 and 6 divide 12)
    private const int MaskColumnPeriod = 12;

    private const int MaskCount = 8;

    // The evaluation cuts the columns in windows of 64 rows. The patterns that start in a row of a window are in the
    // window, so the windows are evaluated separately: a window starts 54 rows after the previous one, because a
    // finder-like pattern goes 10 rows further than its first row.
    private const int WindowStep = 54;

    private const int MaxWindowCount = 4;

    // The windows of the mask patterns: window by window, column modulo 12, then mask by mask
    private static readonly ulong[] MaskWindows = CreateMaskPatterns(MaxWindowCount, WindowStep);

    // The words of the mask patterns: word by word, column modulo 12, then mask by mask
    private static readonly ulong[] MaskWords = CreateMaskPatterns(QRSymbolLayout.WordsPerColumn, 64);

    // The modules of the format information: level by level, one of the FormatPartCount parts, then mask by mask
    private static readonly ulong[] FormatModules = CreateFormatModules();

    // The parts of the format information: the first 9 rows of the first 9 columns, the ones of the last 8 columns, and the
    // last 7 rows of the column 8
    private const int LastColumnsFormatPart = 9;
    private const int LastRowsFormatPart = 17;
    private const int FormatPartCount = 18;
    private const int LastColumnsFormatCount = 8;
    private const int LastRowsFormatCount = 7;
    private const int FormatColumn = 8;

    /// <summary>
    /// Builds the QR code matrix using the mask pattern with the lowest penalty score among the 8 standard patterns.
    /// </summary>
    /// <param name="paddedCodewords">The codewords, followed by <see cref="QRSymbolLayout.CodewordPadding"/> bytes of any value.</param>
    /// <param name="version">The version.</param>
    /// <param name="ecLevel">The error correction level.</param>
    /// <remarks>
    /// The data is placed in bit sets, next to the function patterns of the version. Each candidate mask is applied to a
    /// copy of the bit sets and scored with its format information, and only the matrix of the best mask is written. When several
    /// masks have the same penalty, the lowest mask number wins.
    /// </remarks>
    public static ModuleMatrix BuildMatrix(ReadOnlySpan<byte> paddedCodewords, int version, ErrorCorrectionLevel ecLevel)
    {
        var layout = QRSymbolLayout.Get(version);
        var size = layout.Width;
        var windowCount = GetWindowCount(size);
        var columnsLength = layout.FunctionModules.Length;
        var buffer = ArrayPool<ulong>.Shared.Rent(columnsLength + (windowCount * size * MaskCount));
        var columns = buffer.AsSpan(0, columnsLength);
        var symbols = buffer.AsSpan(columnsLength, windowCount * size * MaskCount);
        layout.FunctionModules.CopyTo(columns);
        layout.PlaceData(paddedCodewords, columns);
        ApplyMasks(layout, columns, ecLevel, symbols);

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

        ApplyMask(layout, columns, bestMask);
        PlaceFormatInfo(columns, size, ecLevel, bestMask);
        var matrix = ModuleMatrix.FromColumns(columns, QRSymbolLayout.WordsPerColumn, size, size);
        ArrayPool<ulong>.Shared.Return(buffer);
        return matrix;
    }

    private static int GetWindowCount(int size) => size <= 64 ? 1 : 1 + ((size - 64 + WindowStep - 1) / WindowStep);

    // Applies each mask to the data modules, and sets the format information of the mask, in the windows of the columns:
    // window by window, column by column, then mask by mask
    private static void ApplyMasks(QRSymbolLayout layout, ReadOnlySpan<ulong> columns, ErrorCorrectionLevel ecLevel, Span<ulong> symbols)
    {
        var size = layout.Width;
        var dataModules = layout.DataModules.AsSpan();
        for (var window = 0; window * size * MaskCount < symbols.Length; window++)
        {
            var masked = symbols.Slice(window * size * MaskCount, size * MaskCount);
            var patterns = MaskWindows.AsSpan(window * MaskColumnPeriod * MaskCount, MaskColumnPeriod * MaskCount);
            var word = (window * WindowStep) >> 6;
            var shift = (window * WindowStep) & 63;
            for (int column = 0, patternIndex = 0; column < size; column++)
            {
                var index = (column * QRSymbolLayout.WordsPerColumn) + word;
                var modules = Vector128.Create(GetWindow(columns, index, shift));
                var maskable = Vector128.Create(GetWindow(dataModules, index, shift));
                var pattern = patterns.Slice(patternIndex, MaskCount);
                var destination = masked.Slice(column * MaskCount, MaskCount);
                (modules ^ (Vector128.Create(pattern) & maskable)).CopyTo(destination);
                (modules ^ (Vector128.Create(pattern[2..]) & maskable)).CopyTo(destination[2..]);
                (modules ^ (Vector128.Create(pattern[4..]) & maskable)).CopyTo(destination[4..]);
                (modules ^ (Vector128.Create(pattern[6..]) & maskable)).CopyTo(destination[6..]);
                patternIndex = patternIndex is (MaskColumnPeriod - 1) * MaskCount ? 0 : patternIndex + MaskCount;
            }
        }

        // The modules of the format information are light until then. The first rows are in the first window.
        var format = GetFormatModules(ecLevel);
        Or(symbols[..(LastColumnsFormatPart * MaskCount)], format);
        Or(symbols.Slice((size - LastColumnsFormatCount) * MaskCount, LastColumnsFormatCount * MaskCount), format[(LastColumnsFormatPart * MaskCount)..]);
        for (var window = 0; window * size * MaskCount < symbols.Length; window++)
        {
            var firstRow = size - LastRowsFormatCount - (window * WindowStep);
            if (firstRow < 64)
            {
                var destination = symbols.Slice(((window * size) + FormatColumn) * MaskCount, MaskCount);
                for (var mask = 0; mask < MaskCount; mask++)
                {
                    destination[mask] |= format[(LastRowsFormatPart * MaskCount) + mask] << firstRow;
                }
            }
        }

        static ulong GetWindow(ReadOnlySpan<ulong> columns, int index, int shift) => (columns[index] >> shift) | (columns[index + 1] << 1 << (63 - shift));

        static void Or(Span<ulong> destination, ReadOnlySpan<ulong> source)
        {
            for (var i = 0; i < destination.Length; i += Vector128<ulong>.Count)
            {
                (Vector128.Create(destination[i..]) | Vector128.Create(source[i..])).CopyTo(destination[i..]);
            }
        }
    }

    private static ReadOnlySpan<ulong> GetFormatModules(ErrorCorrectionLevel ecLevel) => FormatModules.AsSpan((int)ecLevel * FormatPartCount * MaskCount, FormatPartCount * MaskCount);

    private static void PlaceFormatInfo(Span<ulong> columns, int size, ErrorCorrectionLevel ecLevel, int mask)
    {
        var format = GetFormatModules(ecLevel);
        for (var column = 0; column < LastColumnsFormatPart; column++)
        {
            columns[column * QRSymbolLayout.WordsPerColumn] |= format[(column * MaskCount) + mask];
        }

        for (var i = 0; i < LastColumnsFormatCount; i++)
        {
            columns[(size - LastColumnsFormatCount + i) * QRSymbolLayout.WordsPerColumn] |= format[((LastColumnsFormatPart + i) * MaskCount) + mask];
        }

        var firstRow = size - LastRowsFormatCount;
        var lastRows = format[(LastRowsFormatPart * MaskCount) + mask];
        var index = (FormatColumn * QRSymbolLayout.WordsPerColumn) + (firstRow >> 6);
        columns[index] |= lastRows << firstRow;
        columns[index + 1] |= lastRows >> 1 >> (63 - (firstRow & 63));
    }

    /// <summary>Flips the data modules that a mask selects.</summary>
    private static void ApplyMask(QRSymbolLayout layout, Span<ulong> columns, int mask)
    {
        // The pattern of a column is MaskColumnPeriod columns further too
        Span<ulong> patterns = stackalloc ulong[MaskColumnPeriod * QRSymbolLayout.WordsPerColumn];
        for (var column = 0; column < MaskColumnPeriod; column++)
        {
            for (var word = 0; word < QRSymbolLayout.WordsPerColumn; word++)
            {
                patterns[(column * QRSymbolLayout.WordsPerColumn) + word] = MaskWords[(((word * MaskColumnPeriod) + column) * MaskCount) + mask];
            }
        }

        var dataModules = layout.DataModules.AsSpan(0, columns.Length);
        for (var start = 0; start < columns.Length; start += patterns.Length)
        {
            var modules = columns.Slice(start, Math.Min(patterns.Length, columns.Length - start));
            var maskable = dataModules.Slice(start, modules.Length);
            for (var i = 0; i < modules.Length; i += Vector128<ulong>.Count)
            {
                (Vector128.Create(modules[i..]) ^ (Vector128.Create(maskable[i..]) & Vector128.Create(patterns[i..]))).CopyTo(modules[i..]);
            }
        }
    }

    // The largest number of symbols that a vector evaluates at the same time, or 1 without vectors
    private static int MaximumLanes => Word512.IsSupported ? 8 : Word256.IsSupported ? 4 : Word128.IsSupported ? 2 : 1;

    /// <summary>Evaluates the penalty of 8 symbols of the same size.</summary>
    /// <param name="symbols">The modules of the symbols, as <see cref="ApplyMasks"/> writes them.</param>
    /// <param name="size">The number of modules per side.</param>
    /// <param name="penalties">Receives the penalty of each symbol.</param>
    /// <param name="maximumLanes">The number of symbols to evaluate at the same time, when the processor supports it.</param>
    private static void EvaluatePenalties(ReadOnlySpan<ulong> symbols, int size, Span<int> penalties, int maximumLanes)
    {
        if (maximumLanes >= 8 && Word512.IsSupported)
        {
            EvaluatePenalties<Word512>(symbols, size, penalties);
        }
        else if (maximumLanes >= 4 && Word256.IsSupported)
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

    /// <summary>
    /// Evaluates the total penalty score for a QR code matrix of up to 177 modules per side.
    /// </summary>
    public static int EvaluatePenalty(bool[,] modules, int size)
    {
        var symbols = new bool[MaskCount][,];
        symbols.AsSpan().Fill(modules);
        return EvaluatePenalties(symbols, size, MaximumLanes)[0];
    }

    /// <summary>Evaluates the penalty of 8 symbols, at most <paramref name="maximumLanes"/> (1, 2, 4 or 8) at the same time.</summary>
    public static int[] EvaluatePenalties(bool[][,] symbols, int size, int maximumLanes)
    {
        ArgumentOutOfRangeException.ThrowIfNotEqual(symbols.Length, MaskCount);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(size, MaxSize);
        var windowCount = GetWindowCount(size);
        var windows = new ulong[windowCount * size * MaskCount];
        for (var symbol = 0; symbol < symbols.Length; symbol++)
        {
            for (var window = 0; window < windowCount; window++)
            {
                for (var column = 0; column < size; column++)
                {
                    for (var row = window * WindowStep; row < Math.Min(size, (window * WindowStep) + 64); row++)
                    {
                        windows[(((window * size) + column) * MaskCount) + symbol] |= (symbols[symbol][row, column] ? 1UL : 0UL) << (row - (window * WindowStep));
                    }
                }
            }
        }

        var penalties = new int[MaskCount];
        EvaluatePenalties(windows, size, penalties, maximumLanes);
        return penalties;
    }

    private static void EvaluatePenalties<TWord>(ReadOnlySpan<ulong> symbols, int size, Span<int> penalties)
        where TWord : unmanaged, IWord<TWord>
    {
        var words = unsafe(MemoryMarshal.Cast<ulong, TWord>(symbols));
        var windowLength = size * MaskCount / TWord.Count;
        for (var symbol = 0; symbol < penalties.Length; symbol += TWord.Count)
        {
            var penalty = default(TWord);
            var patternCount = default(TWord);
            var darkCount = default(TWord);
            for (var start = 0; start < words.Length; start += windowLength)
            {
                EvaluateWindow(words.Slice(start, windowLength)[(symbol / TWord.Count)..], size - (start / windowLength * WindowStep), isLast: start + windowLength == words.Length, ref penalty, ref patternCount, ref darkCount);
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

    // Evaluates the rules 1 to 3, and counts the dark modules, for the runs, the blocks and the patterns that start in the
    // rows of a window. The rules compare modules, so they mostly work on the sets of the modules that differ from the next
    // one (changes): a run of 5 modules of the same color has 4 modules in a row without a change, whatever the color.
    //
    // In the names, "down" is about the modules of a column, which are bits of the same word, and "across" is about the
    // ones of a row, which are the same bit of consecutive words. A word cannot see the next columns, so the sets of the
    // patterns across the columns hold their last module.
    private static void EvaluateWindow<TWord>(ReadOnlySpan<TWord> words, int rowCount, bool isLast, ref TWord penalty, ref TWord patternCount, ref TWord darkCount)
        where TWord : unmanaged, IWord<TWord>
    {
        // The rows of the window that no other window evaluates
        var ownedRows = isLast ? GetFirstBits(rowCount) : GetFirstBits(WindowStep);
        var owned = TWord.Create(ownedRows);
        var hasNext = TWord.Create(ownedRows & GetFirstBits(rowCount - 1));
        var hasNext3 = TWord.Create(GetFirstBits(rowCount - 3));
        var hasNext4 = TWord.Create(GetFirstBits(rowCount - 4));

        // The sets of the previous columns that the patterns use, by column modulo 8
        const int HistoryLength = 8;
        const int HistoryMask = HistoryLength - 1;
        Span<TWord> doubleChangesHistory = stackalloc TWord[HistoryLength];
        Span<TWord> coresHistory = stackalloc TWord[HistoryLength];
        Span<TWord> lightsHistory = stackalloc TWord[HistoryLength];
        coresHistory.Clear();
        lightsHistory.Clear();

        // Every module of the first column differs from the previous column, which does not exist: no run, block or
        // sequence of light modules crosses the edge
        var previousModules = ~words[0];
        var previousDownChanges = default(TWord);
        var previousAcrossChanges1 = default(TWord);
        var previousAcrossChanges2 = default(TWord);
        var previousAnyChange1 = default(TWord);
        var previousAnyChange2 = default(TWord);
        var previousAcrossRuns = default(TWord);

        // Each column adds at most 16 to the counts of a byte
        const int MaximumColumnsPerSum = 15;
        var cell = MaskCount / TWord.Count;
        var index = 0;
        for (var column = 0; index < words.Length;)
        {
            var runCounts = default(TWord);
            var runEndCounts = default(TWord);
            var blockCounts = default(TWord);
            var patternCounts = default(TWord);
            var darkCounts = default(TWord);
            for (var end = column + MaximumColumnsPerSum; column < end && index < words.Length; column++, index += cell)
            {
                var modules = words[index];

                // Rule 1, down the column: the rows whose module and the 4 next ones have the same color. A run of length n
                // has n - 4 of them, and one of them ends the run, so the run scores n - 2.
                var downChanges = modules ^ (modules >> 1);
                var downChanges1 = downChanges >> 1;
                var anyDownChange = downChanges | downChanges1;
                var anyDownChange2 = anyDownChange >> 2;
                var downRuns = TWord.AndNot(hasNext4, anyDownChange | anyDownChange2);
                var ownedDownRuns = downRuns & owned;
                var downRunEnds = TWord.AndNot(ownedDownRuns, downRuns >> 1);

                // Rule 1, across the columns
                var acrossChanges = modules ^ previousModules;
                var anyAcrossChange = acrossChanges | previousAcrossChanges1;
                var acrossRuns = TWord.AndNot(owned, anyAcrossChange | previousAnyChange2);
                var acrossRunStarts = TWord.AndNot(acrossRuns, previousAcrossRuns);

                // Rule 2: the blocks of this column and of the previous one, at each row and the next one
                var blocks = TWord.AndNot(hasNext, downChanges | previousDownChanges | acrossChanges);

                // Rule 3, down the column: 1011101, the core of the patterns, and 4 light modules after or before it
                var doubleDownChanges = downChanges & downChanges1;
                var downCores = TWord.AndNot(modules & doubleDownChanges & (doubleDownChanges >> 4), anyDownChange2);
                var downLights = TWord.AndNot(hasNext3, modules | anyDownChange | (downChanges >> 2));
                var downPatterns = owned & ((downCores & (downLights >> 7)) | (downLights & (downCores >> 4)));

                // Rule 3, across the columns
                var doubleAcrossChanges = acrossChanges & previousAcrossChanges1;
                var acrossCores = column >= 6 ? TWord.AndNot(modules & doubleAcrossChanges & doubleChangesHistory[(column - 4) & HistoryMask], previousAnyChange2) : default;
                var acrossLights = TWord.AndNot(owned, modules | anyAcrossChange | previousAcrossChanges2);
                var acrossPatterns = (acrossLights & coresHistory[(column - 4) & HistoryMask]) | (acrossCores & lightsHistory[(column - 7) & HistoryMask]);
                doubleChangesHistory[column & HistoryMask] = doubleAcrossChanges;
                coresHistory[column & HistoryMask] = acrossCores;
                lightsHistory[column & HistoryMask] = acrossLights;

                runCounts = TWord.AddCounts(runCounts, TWord.AddCounts(TWord.CountBits(ownedDownRuns), TWord.CountBits(acrossRuns)));
                runEndCounts = TWord.AddCounts(runEndCounts, TWord.AddCounts(TWord.CountBits(downRunEnds), TWord.CountBits(acrossRunStarts)));
                blockCounts = TWord.AddCounts(blockCounts, TWord.CountBits(blocks));
                patternCounts = TWord.AddCounts(patternCounts, TWord.AddCounts(TWord.CountBits(downPatterns), TWord.CountBits(acrossPatterns)));
                darkCounts = TWord.AddCounts(darkCounts, TWord.CountBits(modules & owned));

                previousModules = modules;
                previousDownChanges = downChanges;
                previousAcrossChanges2 = previousAcrossChanges1;
                previousAcrossChanges1 = acrossChanges;
                previousAnyChange2 = previousAnyChange1;
                previousAnyChange1 = anyAcrossChange;
                previousAcrossRuns = acrossRuns;
            }

            var runEndSum = TWord.Sum(runEndCounts);
            var blockSum = TWord.Sum(blockCounts);
            penalty += TWord.Sum(runCounts) + runEndSum + runEndSum + blockSum + blockSum + blockSum;
            patternCount += TWord.Sum(patternCounts);
            darkCount += TWord.Sum(darkCounts);
        }
    }

    private static ulong[] CreateMaskPatterns(int partCount, int partStep)
    {
        var result = new ulong[partCount * MaskColumnPeriod * MaskCount];
        for (var part = 0; part < partCount; part++)
        {
            for (var column = 0; column < MaskColumnPeriod; column++)
            {
                for (var mask = 0; mask < MaskCount; mask++)
                {
                    for (var row = 0; row < 64; row++)
                    {
                        if (MatrixBuilder.IsMasked(mask, (part * partStep) + row, column))
                        {
                            result[(((part * MaskColumnPeriod) + column) * MaskCount) + mask] |= 1UL << row;
                        }
                    }
                }
            }
        }

        return result;
    }

    private static ulong[] CreateFormatModules()
    {
        // The rows and the columns from the last ones are the same for all the sizes
        const int Size = MaxSize;
        var result = new ulong[4 * FormatPartCount * MaskCount];
        Span<MatrixBuilder.FormatInfoModule> modules = stackalloc MatrixBuilder.FormatInfoModule[MatrixBuilder.FormatInfoModuleCount];
        MatrixBuilder.GetFormatInfoModules(Size, modules);
        for (var level = 0; level < 4; level++)
        {
            for (var mask = 0; mask < MaskCount; mask++)
            {
                var formatInfo = (ulong)FormatInfo.GetFormatInfo((ErrorCorrectionLevel)level, mask);
                foreach (var module in modules)
                {
                    var (part, row) = module switch
                    {
                        { Row: > 8 } => (LastRowsFormatPart, module.Row - (Size - LastRowsFormatCount)),
                        { Column: > 8 } => (LastColumnsFormatPart + module.Column - (Size - LastColumnsFormatCount), module.Row),
                        _ => (module.Column, module.Row),
                    };

                    result[(((level * FormatPartCount) + part) * MaskCount) + mask] |= ((formatInfo >> module.Bit) & 1) << row;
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

    /// <summary>Reads the codewords of a symbol of a version, whose data modules are masked.</summary>
    public static byte[] ReadCodewords(bool[,] modules, int version, int maskPattern)
    {
        // The mask does not flip the function patterns, which are not read
        var layout = QRSymbolLayout.Get(version);
        Span<ulong> columns = stackalloc ulong[layout.Width * QRSymbolLayout.WordsPerColumn];
        ModuleMatrix.ReadColumns(modules, columns, QRSymbolLayout.WordsPerColumn);
        ApplyMask(layout, columns, maskPattern);
        var codewords = new byte[QRCodeVersion.GetTotalCodewords(version)];
        layout.ReadData(columns, codewords);
        return codewords;
    }

    /// <summary>64 modules of a column of <see cref="Count"/> symbols: the operations apply to each symbol.</summary>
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

        /// <summary>Gets the bits of a word that are not in another one.</summary>
        static abstract TWord AndNot(TWord word, TWord excluded);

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
        public static Word64 AndNot(Word64 word, Word64 excluded) => new(word._value & ~excluded._value);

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
        public static Word128 AndNot(Word128 word, Word128 excluded) => new(Vector128.AndNot(word._value, excluded._value));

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
        public static Word256 AndNot(Word256 word, Word256 excluded) => new(Vector256.AndNot(word._value, excluded._value));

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
    /// <summary>Eight symbols at a time.</summary>
    private readonly struct Word512 : IWord<Word512>
    {
        private readonly Vector512<ulong> _value;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private Word512(Vector512<ulong> value) => _value = value;

        public static bool IsSupported => Avx512BW.IsSupported;

        public static int Count => 8;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Word512 Create(ulong value) => new(Vector512.Create(value));

        public ulong GetElement(int index) => _value.GetElement(index);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Word512 CountBits(Word512 word)
        {
            // The number of bits of each half of a byte
            var counts = Vector512.Create(Vector128.Create((byte)0, 1, 1, 2, 1, 2, 2, 3, 1, 2, 2, 3, 2, 3, 3, 4));
            var low = word._value.AsByte() & Vector512.Create((byte)0xF);
            var high = (word._value >> 4).AsByte() & Vector512.Create((byte)0xF);
            return new((Avx512BW.Shuffle(counts, low) + Avx512BW.Shuffle(counts, high)).AsUInt64());
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Word512 AddCounts(Word512 left, Word512 right) => new((left._value.AsByte() + right._value.AsByte()).AsUInt64());

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Word512 Sum(Word512 counts) => new(Avx512BW.SumAbsoluteDifferences(counts._value.AsByte(), Vector512<byte>.Zero).AsUInt64());

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Word512 AndNot(Word512 word, Word512 excluded) => new(Vector512.AndNot(word._value, excluded._value));

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Word512 operator +(Word512 left, Word512 right) => new(left._value + right._value);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Word512 operator &(Word512 left, Word512 right) => new(left._value & right._value);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Word512 operator |(Word512 left, Word512 right) => new(left._value | right._value);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Word512 operator ^(Word512 left, Word512 right) => new(left._value ^ right._value);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Word512 operator ~(Word512 value) => new(~value._value);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Word512 operator <<(Word512 value, int count) => new(value._value << count);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Word512 operator >>(Word512 value, int count) => new(value._value >> count);
    }
}
