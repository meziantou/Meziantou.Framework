using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.Arm;
using System.Runtime.Intrinsics.X86;
using Meziantou.Framework.Barcodes.Internal.MicroQR;
using Meziantou.Framework.Barcodes.Internal.RMQR;

namespace Meziantou.Framework.Barcodes.Internal;

/// <summary>
/// The modules of a version of QR, Micro QR or rMQR codes that do not depend on the data, and the places of the data modules.
/// </summary>
/// <remarks>
/// A symbol is a list of columns, and each column is a bit set of <see cref="WordsPerColumn"/> words (bit <c>r</c> is the
/// module of row <c>r</c>). The bits of the codewords follow pairs of columns (ISO/IEC 18004, 7.7.3), so up to 32 rows of a
/// pair are read or written at a time.
/// </remarks>
internal sealed class QRSymbolLayout
{
    /// <summary>The largest symbol (version 40) has 177 modules per side: 3 words, and a word that is always 0.</summary>
    public const int WordsPerColumn = 4;

    /// <summary>The number of bytes to add to the codewords, which are read 8 bytes at a time.</summary>
    public const int CodewordPadding = sizeof(ulong);

    // The bits of a 64-bit load, from any bit of its first byte, that make a whole number of pairs of modules
    private const int MaximumChunkBits = 56;

    private const ulong EvenBits = 0x5555555555555555;

    // The layout of each version (from the index 1), created on first use
    private static readonly QRSymbolLayout?[] Layouts = new QRSymbolLayout?[41];
    private static readonly QRSymbolLayout?[] MicroQRLayouts = new QRSymbolLayout?[5];
    private static readonly QRSymbolLayout?[] RMQRLayouts = new QRSymbolLayout?[33];

    private readonly DataRun[] _dataRuns;

    private QRSymbolLayout(int height, int width, ulong[] functionModules, ulong[] dataModules, DataRun[] dataRuns)
    {
        Height = height;
        Width = width;
        FunctionModules = functionModules;
        DataModules = dataModules;
        _dataRuns = dataRuns;
    }

    public int Height { get; }

    public int Width { get; }

    /// <summary>
    /// Gets the dark modules of the function patterns and of the version information. The modules of the format information
    /// are light.
    /// </summary>
    public ulong[] FunctionModules { get; }

    /// <summary>Gets the set of the modules that hold data, which are the ones that a mask flips.</summary>
    public ulong[] DataModules { get; }

    /// <summary>Gets the layout of a version of standard QR codes.</summary>
    public static QRSymbolLayout Get(int version) => Get(Layouts, version, Create);

    /// <summary>Gets the layout of a version of Micro QR codes.</summary>
    public static QRSymbolLayout GetMicroQR(int version) => Get(MicroQRLayouts, version, CreateMicroQR);

    /// <summary>Gets the layout of a version of rMQR codes.</summary>
    public static QRSymbolLayout GetRMQR(int version) => Get(RMQRLayouts, version, CreateRMQR);

    private static QRSymbolLayout Get(QRSymbolLayout?[] layouts, int version, Func<int, QRSymbolLayout> create)
    {
        // Two threads may create the layout of a version at the same time: they get equal layouts
        var layout = Volatile.Read(ref layouts[version]);
        if (layout is null)
        {
            layout = create(version);
            Volatile.Write(ref layouts[version], layout);
        }

        return layout;
    }

    private static QRSymbolLayout Create(int version)
    {
        var builder = new MatrixBuilder(version);
        builder.PlaceFunctionPatternsAndData([]);
        var collector = new DataModuleCollector(builder.IsReserved);
        MatrixBuilder.VisitDataModules(builder.Size, ref collector);
        return Create(builder.Modules, builder.IsReserved, collector.Modules);
    }

    private static QRSymbolLayout CreateMicroQR(int version)
    {
        var builder = new MicroQRMatrixBuilder(version);
        builder.PlaceFunctionPatternsAndData([], ErrorCorrectionLevel.L);
        return Create(builder.Modules, builder.IsReserved, GetDataModules(builder.IsReserved, lastColumn: builder.Size - 1));
    }

    private static QRSymbolLayout CreateRMQR(int version)
    {
        var builder = new RMQRMatrixBuilder(version);
        builder.PlaceFixedPatterns();
        var isReserved = builder.GetReservedModules();
        return Create(builder.Modules, isReserved, GetDataModules(isReserved, lastColumn: isReserved.GetLength(1) - 2));
    }

    private static QRSymbolLayout Create(bool[,] modules, bool[,] isReserved, List<(int Row, int Column)> dataModules)
    {
        var height = modules.GetLength(0);
        var width = modules.GetLength(1);
        var function = new ulong[width * WordsPerColumn];
        var data = new ulong[width * WordsPerColumn];
        for (var row = 0; row < height; row++)
        {
            for (var column = 0; column < width; column++)
            {
                var index = (column * WordsPerColumn) + (row >> 6);
                function[index] |= (modules[row, column] ? 1UL : 0UL) << row;
                data[index] |= (isReserved[row, column] ? 0UL : 1UL) << row;
            }
        }

        return new QRSymbolLayout(height, width, function, data, CreateDataRuns(dataModules));
    }

    // The data modules of the Micro QR and rMQR codes: pairs of columns from the last one, alternately up and down
    private static List<(int Row, int Column)> GetDataModules(bool[,] isReserved, int lastColumn)
    {
        var result = new List<(int Row, int Column)>();
        var height = isReserved.GetLength(0);
        var isUpward = true;
        for (var right = lastColumn; right > 0; right -= 2)
        {
            for (var i = 0; i < height; i++)
            {
                var row = isUpward ? height - 1 - i : i;
                for (var column = right; column >= right - 1; column--)
                {
                    if (!isReserved[row, column])
                    {
                        result.Add((row, column));
                    }
                }
            }

            isUpward = !isUpward;
        }

        return result;
    }

    private static DataRun[] CreateDataRuns(List<(int Row, int Column)> modules)
    {
        var runs = new List<DataRun>();
        for (var i = 0; i < modules.Count; i++)
        {
            // Two modules of the same row in adjacent columns take 2 bits: the first one goes to the module on the right
            var (row, column) = modules[i];
            var isPair = false;
            if (i + 1 < modules.Count && modules[i + 1] == (row, column - 1))
            {
                column--;
                isPair = true;
                i++;
            }

            // The rows of a run go up or down, one at a time
            if (runs.Count > 0 && runs[^1] is var last && last.Column == column && last.IsPair == isPair)
            {
                if (row == last.FirstRow - last.Count && (last.IsUpward || last.Count is 1))
                {
                    runs[^1] = new DataRun(column, last.FirstRow, last.Count + 1, isUpward: true, isPair);
                    continue;
                }

                if (row == last.FirstRow + last.Count && (!last.IsUpward || last.Count is 1))
                {
                    runs[^1] = new DataRun(column, last.FirstRow, last.Count + 1, isUpward: false, isPair);
                    continue;
                }
            }

            runs.Add(new DataRun(column, row, 1, isUpward: false, isPair));
        }

        return [.. runs];
    }

    /// <summary>
    /// Places the bits of the codewords in the data modules, which must be light. The data modules after the last bit stay light.
    /// </summary>
    /// <param name="paddedCodewords">The codewords, followed by <see cref="CodewordPadding"/> bytes of any value.</param>
    /// <param name="columns">The columns of the symbol.</param>
    public void PlaceData(ReadOnlySpan<byte> paddedCodewords, Span<ulong> columns)
    {
        var bitCount = (paddedCodewords.Length - CodewordPadding) * 8;
        var bitIndex = 0;
        foreach (var run in _dataRuns)
        {
            var left = columns.Slice(run.Column * WordsPerColumn, WordsPerColumn);
            var right = run.IsPair ? columns.Slice((run.Column + 1) * WordsPerColumn, WordsPerColumn) : left;
            var width = run.IsPair ? 2 : 1;
            var row = run.FirstRow;
            var remainingBits = run.Count * width;
            while (remainingBits > 0)
            {
                var count = Math.Min(remainingBits, MaximumChunkBits);
                if (count > bitCount - bitIndex)
                {
                    // The last chunk of an incomplete symbol: the last row of a pair may have a single bit
                    if (bitIndex >= bitCount)
                        return;

                    count = bitCount - bitIndex;
                }

                // The bits of the chunk, first bit first, then 0
                var bits = BinaryPrimitives.ReadUInt64BigEndian(paddedCodewords[(bitIndex >> 3)..]) << (bitIndex & 7);
                bits &= ulong.MaxValue << (64 - count);
                var rowCount = (count + width - 1) / width;
                bitIndex += count;
                remainingBits -= count;

                // A run that goes up has its first row in the highest bit, as the chunk has. The chunk is reversed for the
                // other ones.
                var firstRow = run.IsUpward ? row - rowCount + 1 : row;
                if (!run.IsPair)
                {
                    Set(left, firstRow, run.IsUpward ? bits >> (64 - rowCount) : ReverseBits(bits));
                }
                else if (run.IsUpward)
                {
                    bits >>= 64 - (2 * rowCount);
                    Set(right, firstRow, GatherEvenBits(bits >> 1));
                    Set(left, firstRow, GatherEvenBits(bits));
                }
                else
                {
                    bits = ReverseBits(bits);
                    Set(right, firstRow, GatherEvenBits(bits));
                    Set(left, firstRow, GatherEvenBits(bits >> 1));
                }

                row += run.IsUpward ? -rowCount : rowCount;
            }
        }

        static void Set(Span<ulong> column, int row, ulong bits)
        {
            var word = row >> 6;
            column[word] |= bits << row;

            // The bits past the word: none when the row is the first one of the word
            column[word + 1] |= bits >> 1 >> (63 - (row & 63));
        }
    }

    /// <summary>Gets the columns of the data modules that a mask flips.</summary>
    /// <param name="isMasked">Whether the mask flips the module of a row and a column, whatever its role.</param>
    public ulong[] CreateMask(Func<int, int, bool> isMasked)
    {
        var result = new ulong[DataModules.Length];
        for (var column = 0; column < Width; column++)
        {
            for (var row = 0; row < Height; row++)
            {
                result[(column * WordsPerColumn) + (row >> 6)] |= (isMasked(row, column) ? 1UL : 0UL) << row;
            }
        }

        for (var i = 0; i < result.Length; i++)
        {
            result[i] &= DataModules[i];
        }

        return result;
    }

    /// <summary>Reads the codewords from the unmasked data modules: the inverse of <see cref="PlaceData"/>.</summary>
    public void ReadData(ReadOnlySpan<ulong> columns, Span<byte> codewords)
    {
        const int MaximumRows = 32;

        // The bits that are not in a codeword yet, first bit in the highest one, then 0
        var buffer = 0UL;
        var bufferedBits = 0;
        foreach (var run in _dataRuns)
        {
            var left = columns.Slice(run.Column * WordsPerColumn, WordsPerColumn);
            var right = run.IsPair ? columns.Slice((run.Column + 1) * WordsPerColumn, WordsPerColumn) : left;
            var row = run.FirstRow;
            for (var remainingRows = run.Count; remainingRows > 0; remainingRows -= MaximumRows)
            {
                var rowCount = Math.Min(remainingRows, MaximumRows);
                var firstRow = run.IsUpward ? row - rowCount + 1 : row;
                var bits = Get(left, firstRow, rowCount);
                var count = rowCount;
                if (run.IsPair)
                {
                    // The first bit is the module on the right
                    var rightBits = Get(right, firstRow, rowCount);
                    bits = run.IsUpward ? Interleave(bits, rightBits) : Interleave(rightBits, bits);
                    count *= 2;
                }

                bits = run.IsUpward ? bits << (64 - count) : ReverseBits(bits);
                buffer |= bits >> bufferedBits;
                bufferedBits += count;
                if (bufferedBits >= 64)
                {
                    BinaryPrimitives.WriteUInt64BigEndian(codewords, buffer);
                    codewords = codewords[sizeof(ulong)..];
                    bufferedBits -= 64;

                    // The last bits of the chunk: none when the buffer was empty
                    buffer = bufferedBits is 0 ? 0 : bits << (count - bufferedBits);
                }

                row += run.IsUpward ? -rowCount : rowCount;
            }
        }

        // The last data modules, fewer than 8, are in no codeword. The last codeword of some Micro QR codes has 4 bits.
        for (var i = 0; i < codewords.Length; i++)
        {
            codewords[i] = (byte)(buffer >> 56);
            buffer <<= 8;
        }

        static ulong Get(ReadOnlySpan<ulong> column, int row, int count)
        {
            var word = row >> 6;
            return ((column[word] >> row) | (column[word + 1] << 1 << (63 - (row & 63)))) & ((1UL << count) - 1);
        }
    }

    /// <summary>Moves the bit <c>i</c> of a value to the bit <c>2 * i</c>, and the one of another value to the bit <c>2 * i + 1</c>, for the 32 first bits.</summary>
    private static ulong Interleave(ulong even, ulong odd)
    {
        if (AdvSimd.IsSupported)
        {
            // The square of a polynomial over GF(2) has the bits of the polynomial, with 0 between them
            var values = Vector64.Create((uint)even, (uint)odd).AsByte();
            var squares = AdvSimd.PolynomialMultiplyWideningLower(values, values).AsUInt64();
            return squares.GetElement(0) | (squares.GetElement(1) << 1);
        }

        return ScatterToEvenBits(even) | (ScatterToEvenBits(odd) << 1);
    }

    private static ulong ReverseBits(ulong value)
    {
        if (ArmBase.Arm64.IsSupported)
            return ArmBase.Arm64.ReverseElementBits(value);

        value = ((value >> 1) & EvenBits) | ((value & EvenBits) << 1);
        value = ((value >> 2) & 0x3333333333333333) | ((value & 0x3333333333333333) << 2);
        value = ((value >> 4) & 0x0F0F0F0F0F0F0F0F) | ((value & 0x0F0F0F0F0F0F0F0F) << 4);
        return BinaryPrimitives.ReverseEndianness(value);
    }

    /// <summary>Moves the bit <c>2 * i</c> to the bit <c>i</c>.</summary>
    private static ulong GatherEvenBits(ulong value)
    {
        if (Bmi2.X64.IsSupported)
            return Bmi2.X64.ParallelBitExtract(value, EvenBits);

        value &= EvenBits;
        value = (value | (value >> 1)) & 0x3333333333333333;
        value = (value | (value >> 2)) & 0x0F0F0F0F0F0F0F0F;
        value = (value | (value >> 4)) & 0x00FF00FF00FF00FF;
        value = (value | (value >> 8)) & 0x0000FFFF0000FFFF;
        return (uint)(value | (value >> 16));
    }

    /// <summary>Moves the bit <c>i</c> to the bit <c>2 * i</c>, for the 32 first bits.</summary>
    private static ulong ScatterToEvenBits(ulong value)
    {
        if (Bmi2.X64.IsSupported)
            return Bmi2.X64.ParallelBitDeposit(value, EvenBits);

        value = (value | (value << 16)) & 0x0000FFFF0000FFFF;
        value = (value | (value << 8)) & 0x00FF00FF00FF00FF;
        value = (value | (value << 4)) & 0x0F0F0F0F0F0F0F0F;
        value = (value | (value << 2)) & 0x3333333333333333;
        return (value | (value << 1)) & EvenBits;
    }

    /// <summary>
    /// Data modules in <see cref="Count"/> consecutive rows, from <see cref="FirstRow"/> up or down, in a column, or in a
    /// pair of columns whose left one is <see cref="Column"/>.
    /// </summary>
    [StructLayout(LayoutKind.Auto)]
    private readonly struct DataRun(int column, int firstRow, int count, bool isUpward, bool isPair)
    {
        private readonly byte _column = (byte)column;
        private readonly byte _firstRow = (byte)firstRow;
        private readonly byte _count = (byte)count;

        public int Column => _column;

        public int FirstRow => _firstRow;

        public int Count => _count;

        public bool IsUpward { get; } = isUpward;

        public bool IsPair { get; } = isPair;
    }

    private readonly struct DataModuleCollector(bool[,] isReserved) : MatrixBuilder.IDataModuleVisitor
    {
        public List<(int Row, int Column)> Modules { get; } = [];

        public bool IsReserved(int row, int col) => isReserved[row, col];

        public bool Visit(int row, int col)
        {
            Modules.Add((row, col));
            return true;
        }
    }
}
