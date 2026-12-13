using System.Buffers.Binary;
using static Meziantou.Framework.Geo.Internals.Parquet.ParquetMetadata;

namespace Meziantou.Framework.Geo.Internals.Parquet;

/// <summary>
/// Decodes the pages of a column chunk: the dictionary page, then the data pages (versions 1 and 2) with their definition
/// levels and their values, in the PLAIN, dictionary, RLE, delta and BYTE_STREAM_SPLIT encodings.
/// </summary>
internal static class ParquetColumnChunkReader
{
    // A page is at most 2 GB: the decompressed size comes from the file, so it is checked before the allocation
    private const int MaxPageLength = int.MaxValue / 2;

    public static object?[] Read(byte[] data, ParquetColumn column, int codec, int rowCount)
    {
        var values = new object?[rowCount];
        object?[]? dictionary = null;
        var row = 0;
        var position = 0;
        while (row < rowCount)
        {
            if (position >= data.Length)
                throw new FormatException($"The column chunk of '{string.Join('.', column.Path)}' has fewer values than its row group.");

            var header = ReadPageHeader(data.AsSpan(position), out var headerLength);
            position += headerLength;
            if (header.CompressedPageSize < 0 || header.CompressedPageSize > data.Length - position || header.UncompressedPageSize is < 0 or > MaxPageLength || header.NumValues < 0)
                throw new FormatException($"A page of the column '{string.Join('.', column.Path)}' of the Parquet file is not valid.");

            var pageStart = position;
            position += header.CompressedPageSize;
            switch (header.Type)
            {
                case PageHeader.DictionaryPage:
                    var dictionaryData = Decompress(codec, data, pageStart, header.CompressedPageSize, header.UncompressedPageSize);
                    if (header.Encoding is not (ParquetEncodings.Plain or ParquetEncodings.PlainDictionary))
                        throw new FormatException($"The encoding {header.Encoding} of a dictionary page of the Parquet file is not valid.");

                    dictionary = DecodePlainDictionary(dictionaryData, column, header.NumValues);
                    break;

                case PageHeader.DataPage:
                    if (header.NumValues > rowCount - row)
                        throw new FormatException($"The column chunk of '{string.Join('.', column.Path)}' has more values than its row group.");

                    var page = Decompress(codec, data, pageStart, header.CompressedPageSize, header.UncompressedPageSize);
                    var levelsLength = 0;
                    int[]? levels = null;
                    if (column.MaxDefinitionLevel > 0)
                    {
                        var bitWidth = ParquetEncodings.GetBitWidth(column.MaxDefinitionLevel);
                        if (header.DefinitionLevelEncoding is ParquetEncodings.BitPacked)
                        {
                            levels = ParquetEncodings.DecodeBitPacked(page, bitWidth, header.NumValues, out levelsLength);
                        }
                        else
                        {
                            var encoded = ParquetEncodings.ReadLengthPrefixed(page, out levelsLength);
                            levels = ParquetEncodings.DecodeRleBitPacked(encoded, bitWidth, header.NumValues);
                        }
                    }

                    ReadValues(page.AsSpan(levelsLength), column, header, levels, dictionary, values, row);
                    row += header.NumValues;
                    break;

                case PageHeader.DataPageV2:
                    if (header.NumValues > rowCount - row)
                        throw new FormatException($"The column chunk of '{string.Join('.', column.Path)}' has more values than its row group.");

                    // The levels are not compressed; the values are, unless is_compressed is false
                    var levelsSize = (long)header.RepetitionLevelsByteLength + header.DefinitionLevelsByteLength;
                    if (header.RepetitionLevelsByteLength < 0 || header.DefinitionLevelsByteLength < 0 || levelsSize > header.CompressedPageSize || levelsSize > header.UncompressedPageSize)
                        throw new FormatException($"A page of the column '{string.Join('.', column.Path)}' of the Parquet file is not valid.");

                    int[]? levelsV2 = null;
                    if (column.MaxDefinitionLevel > 0)
                    {
                        var definitionLevels = data.AsSpan(pageStart + header.RepetitionLevelsByteLength, header.DefinitionLevelsByteLength);
                        levelsV2 = ParquetEncodings.DecodeRleBitPacked(definitionLevels, ParquetEncodings.GetBitWidth(column.MaxDefinitionLevel), header.NumValues);
                    }

                    var valuesStart = pageStart + (int)levelsSize;
                    var valuesLength = header.CompressedPageSize - (int)levelsSize;
                    var valuesData = header.IsCompressed
                        ? Decompress(codec, data, valuesStart, valuesLength, header.UncompressedPageSize - (int)levelsSize)
                        : Decompress(ParquetCompression.Uncompressed, data, valuesStart, valuesLength, valuesLength);
                    ReadValues(valuesData, column, header, levelsV2, dictionary, values, row);
                    row += header.NumValues;
                    break;

                default:
                    // An index page, or a page type of a later version
                    break;
            }
        }

        return values;
    }

    // An uncompressed page is read in place: the decoded values never reference the data
    private static ArraySegment<byte> Decompress(int codec, byte[] data, int offset, int length, int decompressedLength)
    {
        if (codec is ParquetCompression.Uncompressed && length == decompressedLength)
            return new ArraySegment<byte>(data, offset, length);

        return ParquetCompression.Decompress(codec, data, offset, length, decompressedLength);
    }

    // Decodes the values of a page, and puts them in the rows whose definition level is the maximum one: the others are null
    private static void ReadValues(ReadOnlySpan<byte> data, ParquetColumn column, PageHeader header, int[]? levels, object?[]? dictionary, object?[] values, int row)
    {
        var count = header.NumValues;
        var nonNull = count;
        if (levels is not null)
        {
            nonNull = 0;
            foreach (var level in levels)
            {
                if (level == column.MaxDefinitionLevel)
                {
                    nonNull++;
                }
                else if (level > column.MaxDefinitionLevel)
                {
                    throw new FormatException($"A definition level of the column '{string.Join('.', column.Path)}' of the Parquet file is not valid.");
                }
            }
        }

        // The values are decoded one after the other from the first row of the page
        var result = values.AsSpan(row, nonNull);
        switch (header.Encoding)
        {
            case ParquetEncodings.Plain:
                DecodePlain(data, column, result);
                break;

            case ParquetEncodings.PlainDictionary or ParquetEncodings.RleDictionary:
                DecodeDictionary(data, column, dictionary, result);
                break;

            case ParquetEncodings.Rle when column.PhysicalType is ParquetColumn.Boolean:
                DecodeRleBooleans(data, result);
                break;

            case ParquetEncodings.DeltaBinaryPacked:
                DecodeDeltaBinaryPacked(data, column, result);
                break;

            case ParquetEncodings.DeltaLengthByteArray when column.PhysicalType is ParquetColumn.ByteArray:
                DecodeDeltaLengthByteArray(data, column, result);
                break;

            case ParquetEncodings.DeltaByteArray when column.PhysicalType is ParquetColumn.ByteArray or ParquetColumn.FixedLenByteArray:
                DecodeDeltaByteArray(data, column, result);
                break;

            case ParquetEncodings.ByteStreamSplit:
                DecodeByteStreamSplit(data, column, result);
                break;

            default:
                throw new NotSupportedException($"The encoding {header.Encoding} of the column '{string.Join('.', column.Path)}' of the Parquet file is not supported.");
        }

        if (levels is null)
            return;

        // Then they are moved to their rows, from the last one so that no value is overwritten before it is moved. Once every
        // remaining row has a value, the values are already in their rows.
        var next = nonNull - 1;
        for (var i = count - 1; i > next; i--)
        {
            values[row + i] = levels[i] == column.MaxDefinitionLevel ? values[row + next--] : null;
        }
    }

    // The count of a dictionary page comes from the file only, so it is checked against the data before the allocation
    private static object?[] DecodePlainDictionary(ReadOnlySpan<byte> data, ParquetColumn column, int count)
    {
        CheckPlainLength(data, column, count);
        var result = new object?[count];
        DecodePlain(data, column, result);
        return result;
    }

    private static void CheckPlainLength(ReadOnlySpan<byte> data, ParquetColumn column, int count)
    {
        var minimumLength = column.PhysicalType switch
        {
            ParquetColumn.Boolean => (count + 7L) / 8,
            ParquetColumn.ByteArray => count * 4L,
            _ => (long)count * GetWidth(column),
        };

        if (minimumLength > data.Length)
            throw Truncated(column);
    }

    private static void DecodePlain(ReadOnlySpan<byte> data, ParquetColumn column, Span<object?> result)
    {
        CheckPlainLength(data, column, result.Length);
        var position = 0;
        switch (column.PhysicalType)
        {
            case ParquetColumn.Boolean:
                for (var i = 0; i < result.Length; i++)
                {
                    result[i] = ParquetColumn.FromBoolean(((data[i >> 3] >> (i & 7)) & 1) is 1);
                }

                break;

            case ParquetColumn.ByteArray:
                for (var i = 0; i < result.Length; i++)
                {
                    if (position + 4 > data.Length)
                        throw Truncated(column);

                    var length = BinaryPrimitives.ReadInt32LittleEndian(data[position..]);
                    position += 4;
                    if (length < 0 || length > data.Length - position)
                        throw Truncated(column);

                    result[i] = column.FromBytes(data.Slice(position, length));
                    position += length;
                }

                break;

            default:
                var width = GetWidth(column);
                for (var i = 0; i < result.Length; i++)
                {
                    result[i] = FromFixedWidth(column, data.Slice(i * width, width));
                }

                break;
        }
    }

    private static void DecodeDictionary(ReadOnlySpan<byte> data, ParquetColumn column, object?[]? dictionary, Span<object?> result)
    {
        if (dictionary is null)
            throw new FormatException($"The column '{string.Join('.', column.Path)}' of the Parquet file uses a dictionary, but has no dictionary page.");

        if (result.IsEmpty)
            return;

        if (data.IsEmpty)
            throw Truncated(column);

        var indexes = ParquetEncodings.DecodeRleBitPacked(data[1..], data[0], result.Length);
        for (var i = 0; i < result.Length; i++)
        {
            var index = indexes[i];
            if ((uint)index >= (uint)dictionary.Length)
                throw new FormatException($"An index of the dictionary of the column '{string.Join('.', column.Path)}' of the Parquet file is out of range.");

            // The arrays of bytes are copied: each feature gets its own
            result[i] = dictionary[index] is byte[] bytes ? bytes.Clone() : dictionary[index];
        }
    }

    private static void DecodeRleBooleans(ReadOnlySpan<byte> data, Span<object?> result)
    {
        var encoded = ParquetEncodings.ReadLengthPrefixed(data, out _);
        var bits = ParquetEncodings.DecodeRleBitPacked(encoded, bitWidth: 1, result.Length);
        for (var i = 0; i < result.Length; i++)
        {
            result[i] = ParquetColumn.FromBoolean(bits[i] is not 0);
        }
    }

    private static void DecodeDeltaBinaryPacked(ReadOnlySpan<byte> data, ParquetColumn column, Span<object?> result)
    {
        var integers = ParquetEncodings.DecodeDeltaBinaryPacked(data, result.Length, out _);
        if (integers.Length != result.Length)
            throw Truncated(column);

        switch (column.PhysicalType)
        {
            case ParquetColumn.Int32:
                for (var i = 0; i < result.Length; i++)
                {
                    result[i] = column.FromInt32(unchecked((int)integers[i]));
                }

                break;

            case ParquetColumn.Int64:
                for (var i = 0; i < result.Length; i++)
                {
                    result[i] = column.FromInt64(integers[i]);
                }

                break;

            default:
                throw new FormatException($"The column '{string.Join('.', column.Path)}' of the Parquet file has the DELTA_BINARY_PACKED encoding, which only integers can have.");
        }
    }

    // The lengths with the delta encoding, then the bytes of the values one after the other
    private static void DecodeDeltaLengthByteArray(ReadOnlySpan<byte> data, ParquetColumn column, Span<object?> result)
    {
        var lengths = ParquetEncodings.DecodeDeltaBinaryPacked(data, result.Length, out var position);
        if (lengths.Length != result.Length)
            throw Truncated(column);

        for (var i = 0; i < result.Length; i++)
        {
            if (lengths[i] < 0 || lengths[i] > data.Length - position)
                throw Truncated(column);

            result[i] = column.FromBytes(data.Slice(position, (int)lengths[i]));
            position += (int)lengths[i];
        }
    }

    // Each value is a prefix of the previous value followed by a suffix: the prefix lengths with the delta encoding, then the suffixes
    private static void DecodeDeltaByteArray(ReadOnlySpan<byte> data, ParquetColumn column, Span<object?> result)
    {
        var prefixLengths = ParquetEncodings.DecodeDeltaBinaryPacked(data, result.Length, out var position);
        var suffixLengths = ParquetEncodings.DecodeDeltaBinaryPacked(data[position..], result.Length, out var suffixLengthsLength);
        if (prefixLengths.Length != result.Length || suffixLengths.Length != result.Length)
            throw Truncated(column);

        position += suffixLengthsLength;
        var previous = Array.Empty<byte>();
        for (var i = 0; i < result.Length; i++)
        {
            var prefix = prefixLengths[i];
            var suffix = suffixLengths[i];
            if (prefix < 0 || prefix > previous.Length || suffix < 0 || suffix > data.Length - position)
                throw Truncated(column);

            var value = new byte[prefix + suffix];
            previous.AsSpan(0, (int)prefix).CopyTo(value);
            data.Slice(position, (int)suffix).CopyTo(value.AsSpan((int)prefix));
            position += (int)suffix;
            result[i] = column.PhysicalType is ParquetColumn.FixedLenByteArray ? FromFixedWidth(column, value) : column.FromBytes(value);
            previous = value;
        }
    }

    // The k-th byte of every value is in the k-th stream
    private static void DecodeByteStreamSplit(ReadOnlySpan<byte> data, ParquetColumn column, Span<object?> result)
    {
        if (column.PhysicalType is ParquetColumn.Boolean or ParquetColumn.ByteArray or ParquetColumn.Int96)
            throw new FormatException($"The column '{string.Join('.', column.Path)}' of the Parquet file has the BYTE_STREAM_SPLIT encoding, which its type cannot have.");

        var width = GetWidth(column);
        if ((long)result.Length * width > data.Length)
            throw Truncated(column);

        var value = new byte[width];
        for (var i = 0; i < result.Length; i++)
        {
            for (var k = 0; k < width; k++)
            {
                value[k] = data[(k * result.Length) + i];
            }

            result[i] = FromFixedWidth(column, value);
        }
    }

    private static int GetWidth(ParquetColumn column) => column.PhysicalType switch
    {
        ParquetColumn.Int32 or ParquetColumn.Float => 4,
        ParquetColumn.Int64 or ParquetColumn.Double => 8,
        ParquetColumn.Int96 => 12,
        ParquetColumn.FixedLenByteArray => column.TypeLength,
        _ => throw new FormatException($"The physical type {column.PhysicalType} of the column '{string.Join('.', column.Path)}' of the Parquet file is not valid."),
    };

    private static object FromFixedWidth(ParquetColumn column, ReadOnlySpan<byte> value) => column.PhysicalType switch
    {
        ParquetColumn.Int32 => column.FromInt32(BinaryPrimitives.ReadInt32LittleEndian(value)),
        ParquetColumn.Int64 => column.FromInt64(BinaryPrimitives.ReadInt64LittleEndian(value)),
        ParquetColumn.Float => ParquetColumn.FromFloat(BinaryPrimitives.ReadSingleLittleEndian(value)),
        ParquetColumn.Double => ParquetColumn.FromDouble(BinaryPrimitives.ReadDoubleLittleEndian(value)),
        ParquetColumn.Int96 => ParquetColumn.FromInt96(value),
        _ => column.FromBytes(value),
    };

    private static FormatException Truncated(ParquetColumn column) => new($"A page of the column '{string.Join('.', column.Path)}' of the Parquet file is truncated.");
}
