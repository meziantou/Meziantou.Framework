using System.Runtime.InteropServices;

namespace Meziantou.Framework.Barcodes.Internal.DataMatrix;

// ISO/IEC 16022:2006, Annex F, and ISO/IEC 21471:2020 for the rectangular extension: the placement of the codewords in the mapping matrix (the data regions without their
// finder patterns), in diagonal "utah" shapes of 8 modules, with special shapes in the corners. The matrices are in row
// major order.
internal readonly ref struct DataMatrixPlacement
{
    private readonly int[] _codewords;
    private readonly int _rows;
    private readonly int _columns;
    private readonly Span<bool> _bits;
    private readonly Span<bool> _placed;
    private readonly bool _isReading;

    private DataMatrixPlacement(int[] codewords, int rows, int columns, Span<bool> bits, Span<bool> placed, bool isReading)
    {
        _codewords = codewords;
        _rows = rows;
        _columns = columns;
        _bits = bits;
        _placed = placed;
        _isReading = isReading;
    }

    public static bool[,] Place(int[] codewords, int rows, int columns)
    {
        var bits = new bool[rows, columns];
        var placement = new DataMatrixPlacement(codewords, rows, columns, GetModules(bits), new bool[rows * columns], isReading: false);
        placement.Place();
        return bits;
    }

    /// <summary>Reads the codewords from the mapping matrix, given row by row, in the placement order.</summary>
    public static int[] Read(bool[] mapping, int rows, int columns, int codewordCount)
    {
        var codewords = new int[codewordCount];
        var placement = new DataMatrixPlacement(codewords, rows, columns, mapping.AsSpan(0, rows * columns), new bool[rows * columns], isReading: true);
        placement.Place();
        return codewords;
    }

    // The modules of a matrix, row after row
    private static Span<bool> GetModules(bool[,] matrix) => matrix.Length is 0 ? [] : unsafe(MemoryMarshal.CreateSpan(ref matrix[0, 0], matrix.Length));

    private void Place()
    {
        var position = 0;
        var row = 4;
        var column = 0;
        do
        {
            if (row == _rows && column == 0)
            {
                Corner1(position++);
            }

            if (row == _rows - 2 && column == 0 && _columns % 4 != 0)
            {
                Corner2(position++);
            }

            if (row == _rows - 2 && column == 0 && _columns % 8 == 4)
            {
                Corner3(position++);
            }

            if (row == _rows + 4 && column == 2 && _columns % 8 == 0)
            {
                Corner4(position++);
            }

            // Sweep upward diagonally
            do
            {
                if (row < _rows && column >= 0 && !_placed[(row * _columns) + column])
                {
                    Utah(row, column, position++);
                }

                row -= 2;
                column += 2;
            }
            while (row >= 0 && column < _columns);

            row++;
            column += 3;

            // Sweep downward diagonally
            do
            {
                if (row >= 0 && column < _columns && !_placed[(row * _columns) + column])
                {
                    Utah(row, column, position++);
                }

                row += 2;
                column -= 2;
            }
            while (row < _rows && column >= 0);

            row += 3;
            column++;
        }
        while (row < _rows || column < _columns);

        // The bottom-right corner is not covered by any codeword in some sizes: it is a fixed pattern
        if (!_isReading && !_placed[^1])
        {
            _bits[^1] = true;
            _bits[((_rows - 2) * _columns) + _columns - 2] = true;
        }
    }

    private void Module(int row, int column, int position, int bit)
    {
        if (row < 0)
        {
            row += _rows;
            column += 4 - ((_rows + 4) % 8);
        }

        if (column < 0)
        {
            column += _columns;
            row += 4 - ((_columns + 4) % 8);
        }

        // A shape can go below the last row of the 26 × 40 and 26 × 48 symbols of the rectangular extension
        if (row >= _rows)
        {
            row -= _rows;
        }

        // Bit 1 is the most significant bit of the codeword
        var index = (row * _columns) + column;
        _placed[index] = true;
        if (_isReading)
        {
            if (position < _codewords.Length && _bits[index])
            {
                _codewords[position] |= 1 << (8 - bit);
            }

            return;
        }

        _bits[index] = position < _codewords.Length && (_codewords[position] & (1 << (8 - bit))) != 0;
    }

    private void Utah(int row, int column, int position)
    {
        if (row >= 2 && column >= 2 && !_isReading && position < _codewords.Length)
        {
            // The shape is inside the matrix: none of its modules wraps around, and its bits are written in place
            var value = _codewords[position];
            var bottom = (row * _columns) + column;
            var middle = bottom - _columns;
            var top = middle - _columns;
            var bits = _bits;
            var placed = _placed;
            bits[top - 2] = (value & 0x80) != 0;
            bits[top - 1] = (value & 0x40) != 0;
            bits[middle - 2] = (value & 0x20) != 0;
            bits[middle - 1] = (value & 0x10) != 0;
            bits[middle] = (value & 0x08) != 0;
            bits[bottom - 2] = (value & 0x04) != 0;
            bits[bottom - 1] = (value & 0x02) != 0;
            bits[bottom] = (value & 0x01) != 0;
            placed[top - 2] = true;
            placed[top - 1] = true;
            placed[middle - 2] = true;
            placed[middle - 1] = true;
            placed[middle] = true;
            placed[bottom - 2] = true;
            placed[bottom - 1] = true;
            placed[bottom] = true;
            return;
        }

        Module(row - 2, column - 2, position, 1);
        Module(row - 2, column - 1, position, 2);
        Module(row - 1, column - 2, position, 3);
        Module(row - 1, column - 1, position, 4);
        Module(row - 1, column, position, 5);
        Module(row, column - 2, position, 6);
        Module(row, column - 1, position, 7);
        Module(row, column, position, 8);
    }

    private void Corner1(int position)
    {
        Module(_rows - 1, 0, position, 1);
        Module(_rows - 1, 1, position, 2);
        Module(_rows - 1, 2, position, 3);
        Module(0, _columns - 2, position, 4);
        Module(0, _columns - 1, position, 5);
        Module(1, _columns - 1, position, 6);
        Module(2, _columns - 1, position, 7);
        Module(3, _columns - 1, position, 8);
    }

    private void Corner2(int position)
    {
        Module(_rows - 3, 0, position, 1);
        Module(_rows - 2, 0, position, 2);
        Module(_rows - 1, 0, position, 3);
        Module(0, _columns - 4, position, 4);
        Module(0, _columns - 3, position, 5);
        Module(0, _columns - 2, position, 6);
        Module(0, _columns - 1, position, 7);
        Module(1, _columns - 1, position, 8);
    }

    private void Corner3(int position)
    {
        Module(_rows - 3, 0, position, 1);
        Module(_rows - 2, 0, position, 2);
        Module(_rows - 1, 0, position, 3);
        Module(0, _columns - 2, position, 4);
        Module(0, _columns - 1, position, 5);
        Module(1, _columns - 1, position, 6);
        Module(2, _columns - 1, position, 7);
        Module(3, _columns - 1, position, 8);
    }

    private void Corner4(int position)
    {
        Module(_rows - 1, 0, position, 1);
        Module(_rows - 1, _columns - 1, position, 2);
        Module(0, _columns - 3, position, 3);
        Module(0, _columns - 2, position, 4);
        Module(0, _columns - 1, position, 5);
        Module(1, _columns - 3, position, 6);
        Module(1, _columns - 2, position, 7);
        Module(1, _columns - 1, position, 8);
    }
}
