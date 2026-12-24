using System.Buffers.Binary;

namespace Meziantou.Framework.Geo.Internals.Parquet;

/// <summary>
/// Reads the values of a data page, without the nulls, one at a time: a value is only decoded when its feature is returned,
/// so the memory does not depend on the number of rows that share the bytes of a value.
/// </summary>
internal abstract class ParquetValueReader
{
    /// <summary>Creates the reader of the values of a page.</summary>
    /// <param name="data">The values, decompressed.</param>
    /// <param name="column">The column.</param>
    /// <param name="convertBytes">The conversion of the values of the binary columns.</param>
    /// <param name="encoding">The encoding of the page.</param>
    /// <param name="maxCount">The number of values of the page, nulls included.</param>
    /// <param name="getCount">Gets the number of values without the nulls, which only some encodings need.</param>
    /// <param name="getDictionary">Gets the dictionary of the column chunk.</param>
    public static ParquetValueReader Create(ArraySegment<byte> data, ParquetColumn column, ParquetBytesConverter convertBytes, int encoding, int maxCount, Func<int> getCount, Func<ParquetDictionary> getDictionary)
    {
        switch (encoding)
        {
            case ParquetEncodings.Plain:
                return column.PhysicalType switch
                {
                    ParquetColumn.Boolean => new PlainBooleanReader(data, column),
                    ParquetColumn.ByteArray => new PlainByteArrayReader(data, column, convertBytes),
                    _ => new PlainFixedWidthReader(data, column, convertBytes),
                };

            case ParquetEncodings.PlainDictionary or ParquetEncodings.RleDictionary:
                if (data.Count is 0)
                    throw column.CreateTruncatedException();

                return new DictionaryReader(new ParquetRunReader(data[1..], data[0]), getDictionary());

            case ParquetEncodings.Rle when column.PhysicalType is ParquetColumn.Boolean:
                return new RleBooleanReader(new ParquetRunReader(ParquetEncodings.ReadLengthPrefixed(data, out _), bitWidth: 1));

            case ParquetEncodings.DeltaBinaryPacked:
                if (column.PhysicalType is not (ParquetColumn.Int32 or ParquetColumn.Int64))
                    throw new FormatException($"The column '{column.FullName}' of the Parquet file has the DELTA_BINARY_PACKED encoding, which only integers can have.");

                return new DeltaIntegerReader(new ParquetDeltaReader(data, maxCount), column);

            case ParquetEncodings.DeltaLengthByteArray when column.PhysicalType is ParquetColumn.ByteArray:
                var lengths = new ParquetDeltaReader(data, maxCount);
                return new DeltaLengthByteArrayReader(lengths, data[lengths.GetEncodedLength()..], column, convertBytes);

            case ParquetEncodings.DeltaByteArray when column.PhysicalType is ParquetColumn.ByteArray or ParquetColumn.FixedLenByteArray:
                var prefixLengths = new ParquetDeltaReader(data, maxCount);
                data = data[prefixLengths.GetEncodedLength()..];
                var suffixLengths = new ParquetDeltaReader(data, maxCount);
                return new DeltaByteArrayReader(prefixLengths, suffixLengths, data[suffixLengths.GetEncodedLength()..], column, convertBytes);

            case ParquetEncodings.ByteStreamSplit:
                if (column.PhysicalType is ParquetColumn.Boolean or ParquetColumn.ByteArray or ParquetColumn.Int96)
                    throw new FormatException($"The column '{column.FullName}' of the Parquet file has the BYTE_STREAM_SPLIT encoding, which its type cannot have.");

                return new ByteStreamSplitReader(data, column, convertBytes, getCount());

            default:
                throw new NotSupportedException($"The encoding {encoding} of the column '{column.FullName}' of the Parquet file is not supported.");
        }
    }

    public abstract object Read();

    /// <summary>Moves past values, without converting them.</summary>
    public abstract void Skip(int count);

    private sealed class PlainBooleanReader(ArraySegment<byte> data, ParquetColumn column) : ParquetValueReader
    {
        private int _index;

        public override object Read()
        {
            var index = _index++;
            if (index >> 3 >= data.Count)
                throw column.CreateTruncatedException();

            return ParquetColumn.FromBoolean(((data[index >> 3] >> (index & 7)) & 1) is 1);
        }

        public override void Skip(int count) => _index += count;
    }

    private sealed class PlainByteArrayReader(ArraySegment<byte> data, ParquetColumn column, ParquetBytesConverter convertBytes) : ParquetValueReader
    {
        private int _position;

        public override object Read()
        {
            var length = column.ReadPlainLength(data, _position);
            var value = convertBytes(data.AsSpan(_position + 4, length));
            _position += 4 + length;
            return value;
        }

        public override void Skip(int count)
        {
            for (var i = 0; i < count; i++)
            {
                _position += 4 + column.ReadPlainLength(data, _position);
            }
        }
    }

    private sealed class PlainFixedWidthReader(ArraySegment<byte> data, ParquetColumn column, ParquetBytesConverter convertBytes) : ParquetValueReader
    {
        private readonly int _width = column.GetWidth();
        private long _position;

        public override object Read()
        {
            if (_position + _width > data.Count)
                throw column.CreateTruncatedException();

            var value = column.FromFixedWidth(data.AsSpan((int)_position, _width), convertBytes);
            _position += _width;
            return value;
        }

        public override void Skip(int count) => _position += (long)count * _width;
    }

    private sealed class DictionaryReader(ParquetRunReader indexes, ParquetDictionary dictionary) : ParquetValueReader
    {
        public override object Read() => dictionary.GetValue(indexes.Read());

        public override void Skip(int count) => indexes.Skip(count);
    }

    private sealed class RleBooleanReader(ParquetRunReader bits) : ParquetValueReader
    {
        public override object Read() => ParquetColumn.FromBoolean(bits.Read() is not 0);

        public override void Skip(int count) => bits.Skip(count);
    }

    private sealed class DeltaIntegerReader(ParquetDeltaReader integers, ParquetColumn column) : ParquetValueReader
    {
        public override object Read() => column.PhysicalType is ParquetColumn.Int32
            ? column.FromInt32(unchecked((int)integers.Read()))
            : column.FromInt64(integers.Read());

        public override void Skip(int count)
        {
            for (var i = 0; i < count; i++)
            {
                integers.Read();
            }
        }
    }

    // The lengths with the delta encoding, then the bytes of the values one after the other
    private sealed class DeltaLengthByteArrayReader(ParquetDeltaReader lengths, ArraySegment<byte> data, ParquetColumn column, ParquetBytesConverter convertBytes) : ParquetValueReader
    {
        private int _position;

        public override object Read() => convertBytes(ReadBytes());

        public override void Skip(int count)
        {
            for (var i = 0; i < count; i++)
            {
                ReadBytes();
            }
        }

        private ReadOnlySpan<byte> ReadBytes()
        {
            var length = lengths.Read();
            if (length < 0 || length > data.Count - _position)
                throw column.CreateTruncatedException();

            var result = data.AsSpan(_position, (int)length);
            _position += (int)length;
            return result;
        }
    }

    // Each value is a prefix of the previous value followed by a suffix: the prefix lengths with the delta encoding, the
    // suffix lengths too, then the suffixes. The buffer holds the previous value, whose prefix is already in its place.
    private sealed class DeltaByteArrayReader(ParquetDeltaReader prefixLengths, ParquetDeltaReader suffixLengths, ArraySegment<byte> data, ParquetColumn column, ParquetBytesConverter convertBytes) : ParquetValueReader
    {
        private byte[] _buffer = [];
        private int _length;
        private int _position;

        public override object Read() => convertBytes(ReadBytes());

        public override void Skip(int count)
        {
            for (var i = 0; i < count; i++)
            {
                ReadBytes();
            }
        }

        private ReadOnlySpan<byte> ReadBytes()
        {
            var prefix = prefixLengths.Read();
            var suffix = suffixLengths.Read();
            if (prefix < 0 || prefix > _length || suffix < 0 || suffix > data.Count - _position)
                throw column.CreateTruncatedException();

            // At most the length of the suffixes read so far
            _length = (int)(prefix + suffix);
            if (_length > _buffer.Length)
            {
                Array.Resize(ref _buffer, (int)Math.Min(Math.Max(_length, _buffer.Length * 2L), data.Count));
            }

            data.AsSpan(_position, (int)suffix).CopyTo(_buffer.AsSpan((int)prefix));
            _position += (int)suffix;
            return _buffer.AsSpan(0, _length);
        }
    }

    // The k-th byte of every value is in the k-th stream
    private sealed class ByteStreamSplitReader : ParquetValueReader
    {
        private readonly ArraySegment<byte> _data;
        private readonly ParquetColumn _column;
        private readonly ParquetBytesConverter _convertBytes;
        private readonly int _count;
        private readonly byte[] _value;
        private int _index;

        public ByteStreamSplitReader(ArraySegment<byte> data, ParquetColumn column, ParquetBytesConverter convertBytes, int count)
        {
            var width = column.GetWidth();
            if ((long)count * width > data.Count)
                throw column.CreateTruncatedException();

            _data = data;
            _column = column;
            _convertBytes = convertBytes;
            _count = count;
            _value = new byte[width];
        }

        public override object Read()
        {
            ReadOnlySpan<byte> data = _data;
            for (var k = 0; k < _value.Length; k++)
            {
                _value[k] = data[(k * _count) + _index];
            }

            _index++;
            return _column.FromFixedWidth(_value, _convertBytes);
        }

        public override void Skip(int count) => _index += count;
    }
}
