using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;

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
    public static void ReadColumns(bool[,] modules, Span<ulong> columns, int wordsPerColumn)
    {
        var height = modules.GetLength(0);
        var width = modules.GetLength(1);
        columns.Clear();
        Span<byte> bytes = stackalloc byte[width];
        for (var firstRow = 0; firstRow < height; firstRow += 8)
        {
            // The 8 modules of each column, one bit per row. The modules of a row are contiguous bytes, 0 for a light one.
            bytes.Clear();
            for (var row = firstRow; row < Math.Min(height, firstRow + 8); row++)
            {
                var rowModules = unsafe(MemoryMarshal.AsBytes(MemoryMarshal.CreateReadOnlySpan(ref modules[row, 0], width)));
                var bit = (byte)(1 << (row & 7));
                var column = 0;
                for (; column <= rowModules.Length - Vector128<byte>.Count; column += Vector128<byte>.Count)
                {
                    var isLight = Vector128.Equals(Vector128.Create(rowModules[column..]), Vector128<byte>.Zero);
                    (Vector128.Create(bytes[column..]) | Vector128.AndNot(Vector128.Create(bit), isLight)).CopyTo(bytes[column..]);
                }

                for (; column < rowModules.Length; column++)
                {
                    bytes[column] |= rowModules[column] is not 0 ? bit : (byte)0;
                }
            }

            for (int column = 0, index = firstRow >> 6; column < bytes.Length; column++, index += wordsPerColumn)
            {
                columns[index] |= (ulong)bytes[column] << firstRow;
            }
        }
    }
}
