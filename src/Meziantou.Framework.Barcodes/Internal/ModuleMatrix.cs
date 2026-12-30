using System.Buffers.Binary;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.Arm;
using System.Runtime.Intrinsics.X86;

namespace Meziantou.Framework.Barcodes.Internal;

/// <summary>
/// The modules of a symbol, 8 per byte. Each column takes a whole number of bytes, first row in the lowest bit: this is the
/// order in which the symbols are built.
/// </summary>
internal sealed class ModuleMatrix
{
    private readonly byte[] _columns;
    private readonly int _bytesPerColumn;

    private ModuleMatrix(byte[] columns, int height, int width)
    {
        _columns = columns;
        _bytesPerColumn = (height + 7) >> 3;
        Height = height;
        Width = width;
    }

    public int Height { get; }

    public int Width { get; }

    /// <summary>Gets whether a module is dark.</summary>
    [SuppressMessage("Usage", "CA2201:Do not raise reserved exception types", Justification = "The exception of an array of modules")]
    [SuppressMessage("Usage", "MA0012:Do not raise reserved exception type", Justification = "The exception of an array of modules")]
    public bool this[int row, int column]
    {
        get
        {
            if ((uint)row >= (uint)Height || (uint)column >= (uint)Width)
                throw new IndexOutOfRangeException();

            return ((_columns[(column * _bytesPerColumn) + (row >> 3)] >> (row & 7)) & 1) is not 0;
        }
    }

    /// <summary>Copies columns, whose modules after the last row are light.</summary>
    /// <param name="columns">The bit sets of the columns: bit <c>r</c> is the module of row <c>r</c>.</param>
    /// <param name="wordsPerColumn">The number of words of a column.</param>
    /// <param name="height">The number of rows.</param>
    /// <param name="width">The number of columns.</param>
    public static ModuleMatrix FromColumns(ReadOnlySpan<ulong> columns, int wordsPerColumn, int height, int width)
    {
        var bytesPerColumn = (height + 7) >> 3;
        var result = new byte[bytesPerColumn * width];
        var remaining = result.AsSpan();
        for (var column = 0; column < width; column++)
        {
            // The bytes after the column are written by the next one, except at the end of the array
            var words = columns.Slice(column * wordsPerColumn, wordsPerColumn);
            for (var start = 0; start < bytesPerColumn; start += sizeof(ulong))
            {
                var word = words[start >> 3];
                if (remaining.Length >= start + sizeof(ulong))
                {
                    BinaryPrimitives.WriteUInt64LittleEndian(remaining[start..], word);
                    continue;
                }

                for (var i = start; i < bytesPerColumn; i++)
                {
                    remaining[i] = (byte)(word >> (8 * (i - start)));
                }
            }

            remaining = remaining[bytesPerColumn..];
        }

        return new ModuleMatrix(result, height, width);
    }

    public static ModuleMatrix FromArray(bool[,] modules)
    {
        var height = modules.GetLength(0);
        var width = modules.GetLength(1);
        var wordsPerColumn = (height + 63) >> 6;
        Span<ulong> columns = stackalloc ulong[width * wordsPerColumn];
        ReadColumns(modules, columns, wordsPerColumn);
        return FromColumns(columns, wordsPerColumn, height, width);
    }

    /// <summary>Gets the modules, by row then column.</summary>
    public bool[,] ToArray()
    {
        var result = new bool[Height, Width];
        Span<byte> bytes = stackalloc byte[Width];
        for (var firstRow = 0; firstRow < Height; firstRow += 8)
        {
            // The byte of each column that has the 8 rows
            for (int column = 0, index = firstRow >> 3; column < bytes.Length; column++, index += _bytesPerColumn)
            {
                bytes[column] = _columns[index];
            }

            for (var row = firstRow; row < Math.Min(Height, firstRow + 8); row++)
            {
                // The modules of a row are contiguous bytes of 0 or 1
                var modules = unsafe(MemoryMarshal.AsBytes(MemoryMarshal.CreateSpan(ref result[row, 0], Width)));
                var column = 0;
                for (; column <= modules.Length - Vector128<byte>.Count; column += Vector128<byte>.Count)
                {
                    ((Vector128.Create(bytes[column..]) >> (row & 7)) & Vector128<byte>.One).CopyTo(modules[column..]);
                }

                for (; column < modules.Length; column++)
                {
                    modules[column] = (byte)((bytes[column] >> (row & 7)) & 1);
                }
            }
        }

        return result;
    }

    /// <summary>Reads the bit sets of the columns of a matrix of up to 192 rows. The words after the last row are 0.</summary>
    /// <remarks>
    /// Blocks of 64 rows and 16 columns: a comparison gives a bit of 16 columns, so 8 of them give a byte of each column, and
    /// interleaving 8 vectors of bytes gives the words. The columns after the last one are ignored.
    /// </remarks>
    public static void ReadColumns(bool[,] modules, Span<ulong> columns, int wordsPerColumn)
    {
        var height = modules.GetLength(0);
        var width = modules.GetLength(1);
        columns.Clear();
        if (modules.Length is 0)
            return;

        // The modules are contiguous bytes, by row, 0 for a light one
        var bytes = unsafe(MemoryMarshal.AsBytes(MemoryMarshal.CreateReadOnlySpan(ref modules[0, 0], modules.Length)));
        for (var firstColumn = 0; firstColumn < width; firstColumn += Vector128<byte>.Count)
        {
            for (var firstRow = 0; firstRow < height; firstRow += 64)
            {
                var index = (firstColumn * wordsPerColumn) + (firstRow >> 6);
                var (low04, high04) = Zip(ReadRows(bytes, firstRow, firstColumn, height, width), ReadRows(bytes, firstRow + 32, firstColumn, height, width));
                var (low15, high15) = Zip(ReadRows(bytes, firstRow + 8, firstColumn, height, width), ReadRows(bytes, firstRow + 40, firstColumn, height, width));
                var (low26, high26) = Zip(ReadRows(bytes, firstRow + 16, firstColumn, height, width), ReadRows(bytes, firstRow + 48, firstColumn, height, width));
                var (low37, high37) = Zip(ReadRows(bytes, firstRow + 24, firstColumn, height, width), ReadRows(bytes, firstRow + 56, firstColumn, height, width));
                WriteWords(low04, low15, low26, low37, columns, index, wordsPerColumn);
                WriteWords(high04, high15, high26, high37, columns, index + (8 * wordsPerColumn), wordsPerColumn);
            }
        }
    }

    // Reads 8 rows of 16 columns: a byte per column, first row in the lowest bit
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector128<byte> ReadRows(ReadOnlySpan<byte> modules, int firstRow, int firstColumn, int height, int width)
    {
        var result = Vector128<byte>.Zero;
        var bit = Vector128<byte>.One;
        var endRow = Math.Min(height, firstRow + 8);
        var start = (firstRow * width) + firstColumn;
        for (var row = firstRow; row < endRow; row++)
        {
            var isLight = Vector128.Equals(ReadModules(modules, start), Vector128<byte>.Zero);
            result |= Vector128.AndNot(bit, isLight);
            bit += bit;
            start += width;
        }

        return result;
    }

    // The modules after the end of the row are those of the next one. Only the last rows have fewer than 16 modules after them.
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector128<byte> ReadModules(ReadOnlySpan<byte> modules, int start)
    {
        return start <= modules.Length - Vector128<byte>.Count ? Vector128.Create(modules.Slice(start, Vector128<byte>.Count)) : ReadLastModules(modules[start..]);
    }

    private static Vector128<byte> ReadLastModules(ReadOnlySpan<byte> modules)
    {
        Span<byte> padded = stackalloc byte[Vector128<byte>.Count];
        padded.Clear();
        modules.CopyTo(padded);
        return Vector128.Create(padded);
    }

    // Writes the words of 8 columns, whose bytes 0 to 7 are interleaved by pairs: 0 and 4, 1 and 5, 2 and 6, 3 and 7
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void WriteWords(Vector128<byte> bytes04, Vector128<byte> bytes15, Vector128<byte> bytes26, Vector128<byte> bytes37, Span<ulong> columns, int index, int wordsPerColumn)
    {
        var (low0246, high0246) = Zip(bytes04, bytes26);
        var (low1357, high1357) = Zip(bytes15, bytes37);
        var (words01, words23) = Zip(low0246, low1357);
        var (words45, words67) = Zip(high0246, high1357);
        Write(words01, columns, index, wordsPerColumn);
        Write(words23, columns, index + (2 * wordsPerColumn), wordsPerColumn);
        Write(words45, columns, index + (4 * wordsPerColumn), wordsPerColumn);
        Write(words67, columns, index + (6 * wordsPerColumn), wordsPerColumn);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        static void Write(Vector128<byte> words, Span<ulong> columns, int index, int wordsPerColumn)
        {
            if (index < columns.Length)
            {
                columns[index] = GetWord(words, 0);
            }

            if (index + wordsPerColumn < columns.Length)
            {
                columns[index + wordsPerColumn] = GetWord(words, 1);
            }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        static ulong GetWord(Vector128<byte> words, [ConstantExpected] int index)
        {
            var word = words.AsUInt64().GetElement(index);
            return BitConverter.IsLittleEndian ? word : BinaryPrimitives.ReverseEndianness(word);
        }
    }

    // Interleaves the bytes of two vectors
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static (Vector128<byte> Low, Vector128<byte> High) Zip(Vector128<byte> left, Vector128<byte> right)
    {
        if (AdvSimd.Arm64.IsSupported)
            return (AdvSimd.Arm64.ZipLow(left, right), AdvSimd.Arm64.ZipHigh(left, right));

        if (Sse2.IsSupported)
            return (Sse2.UnpackLow(left, right), Sse2.UnpackHigh(left, right));

        return (Interleave(left.GetLower(), right.GetLower()), Interleave(left.GetUpper(), right.GetUpper()));

        static Vector128<byte> Interleave(Vector64<byte> left, Vector64<byte> right)
        {
            return Vector128.Shuffle(Vector128.Create(left, right), Vector128.Create((byte)0, 8, 1, 9, 2, 10, 3, 11, 4, 12, 5, 13, 6, 14, 7, 15));
        }
    }
}
