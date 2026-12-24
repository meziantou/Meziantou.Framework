using System.Buffers.Binary;

namespace Meziantou.Framework.Geo.Internals.Parquet;

/// <summary>
/// The dictionary page of a column chunk: values of the PLAIN encoding. A value is converted when a row uses it, and the
/// rows that use it share the result, except for the arrays of bytes: each feature gets its own.
/// </summary>
internal sealed class ParquetDictionary
{
    private readonly ArraySegment<byte> _data;
    private readonly ParquetColumn _column;
    private readonly ParquetBytesConverter _convertBytes;
    private readonly int _count;

    // The converted values, except the ones of a BOOLEAN column: a byte of the page has 8 of them, and their array would
    // take 64 times the page
    private readonly object?[] _values;

    // The position of the length of each value of a BYTE_ARRAY column
    private readonly int[]? _positions;

    public ParquetDictionary(ArraySegment<byte> data, ParquetColumn column, ParquetBytesConverter convertBytes, int count)
    {
        // The count comes from the file only, so it is checked against the data before the allocations
        var minimumLength = column.PhysicalType switch
        {
            ParquetColumn.Boolean => (count + 7L) / 8,
            ParquetColumn.ByteArray => count * 4L,
            _ => (long)count * column.GetWidth(),
        };

        if (minimumLength > data.Count)
            throw column.CreateTruncatedException();

        _data = data;
        _column = column;
        _convertBytes = convertBytes;
        _count = count;
        _values = column.PhysicalType is ParquetColumn.Boolean ? [] : new object?[count];
        if (column.PhysicalType is ParquetColumn.ByteArray)
        {
            _positions = new int[count];
            var position = 0;
            for (var i = 0; i < count; i++)
            {
                _positions[i] = position;
                position += 4 + column.ReadPlainLength(data, position);
            }
        }
    }

    public object GetValue(int index)
    {
        if ((uint)index >= (uint)_count)
            throw new FormatException($"An index of the dictionary of the column '{_column.FullName}' of the Parquet file is out of range.");

        if (_column.PhysicalType is ParquetColumn.Boolean)
            return ParquetColumn.FromBoolean(((_data[index >> 3] >> (index & 7)) & 1) is 1);

        if (_values[index] is { } value)
            return value;

        value = Decode(index);
        if (value is not byte[])
        {
            _values[index] = value;
        }

        return value;
    }

    private object Decode(int index)
    {
        if (_positions is not null)
        {
            var position = _positions[index];
            return _convertBytes(_data.AsSpan(position + 4, BinaryPrimitives.ReadInt32LittleEndian(_data.AsSpan(position))));
        }

        var width = _column.GetWidth();
        return _column.FromFixedWidth(_data.AsSpan(index * width, width), _convertBytes);
    }
}
