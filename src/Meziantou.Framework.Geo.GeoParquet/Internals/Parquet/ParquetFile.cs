using System.Buffers.Binary;
using static Meziantou.Framework.Geo.Internals.Parquet.ParquetMetadata;

namespace Meziantou.Framework.Geo.Internals.Parquet;

/// <summary>
/// Reads Parquet files (https://parquet.apache.org/docs/file-format/): the metadata of the footer, then the column chunks
/// of a row group on demand. Only the columns that are not repeated (not in a list or a map) can be read.
/// </summary>
internal sealed class ParquetFile
{
    private const int FooterLength = 8;

    // The metadata of a file with thousands of row groups and columns is a few megabytes
    private const int MaxMetadataLength = 256 * 1024 * 1024;

    // The decompressed pages that the columns of a row group hold at the same time. Real pages are about 1 MB, and columns
    // of nearly constant values are compressed much more than 64 times, so a small file still has 1 GB.
    private const long MinPageBudget = 1024 * 1024 * 1024;
    private const int MaxPageBudgetRatio = 64;

    private static ReadOnlySpan<byte> Magic => "PAR1"u8;

    private readonly Stream _stream;
    private readonly long _origin;
    private readonly long _dataLength;
    private readonly FileMetadata _metadata;

    private ParquetFile(Stream stream, long origin, long dataLength, FileMetadata metadata, ParquetColumn[] columns)
    {
        _stream = stream;
        _origin = origin;
        _dataLength = dataLength;
        _metadata = metadata;
        Columns = columns;
    }

    /// <summary>Gets the leaf columns of the schema, in the order of the column chunks.</summary>
    public ParquetColumn[] Columns { get; }

    public IReadOnlyDictionary<string, string> KeyValueMetadata => _metadata.KeyValues;

    public int RowGroupCount => _metadata.RowGroups.Length;

    public static async ValueTask<ParquetFile> OpenAsync(Stream stream, CancellationToken cancellationToken)
    {
        if (!stream.CanSeek)
            throw new NotSupportedException("The stream of a Parquet file must be seekable: its metadata is at its end.");

        var origin = stream.Position;
        var length = stream.Length - origin;
        if (length < Magic.Length + FooterLength)
            throw new FormatException("The data is not a Parquet file: it is too short.");

        var footer = new byte[FooterLength];
        stream.Seek(-FooterLength, SeekOrigin.End);
        await ReadExactlyAsync(stream, footer, cancellationToken).ConfigureAwait(false);
        if (footer.AsSpan(4).SequenceEqual("PARE"u8))
            throw new NotSupportedException("The Parquet file is encrypted, which is not supported.");

        if (!footer.AsSpan(4).SequenceEqual(Magic))
            throw new FormatException("The data is not a Parquet file: it does not end with 'PAR1'.");

        var header = new byte[Magic.Length];
        stream.Seek(origin, SeekOrigin.Begin);
        await ReadExactlyAsync(stream, header, cancellationToken).ConfigureAwait(false);
        if (!header.AsSpan().SequenceEqual(Magic))
            throw new FormatException("The data is not a Parquet file: it does not start with 'PAR1'.");

        var metadataLength = BinaryPrimitives.ReadInt32LittleEndian(footer);
        if (metadataLength <= 0 || metadataLength > MaxMetadataLength || metadataLength > length - Magic.Length - FooterLength)
            throw new FormatException("The length of the metadata of the Parquet file is not valid.");

        var data = new byte[metadataLength];
        stream.Seek(origin + length - FooterLength - metadataLength, SeekOrigin.Begin);
        await ReadExactlyAsync(stream, data, cancellationToken).ConfigureAwait(false);
        var metadata = ReadFileMetadata(data);
        var columns = GetLeafColumns(metadata.Schema);
        foreach (var rowGroup in metadata.RowGroups)
        {
            if (rowGroup.Columns.Length != columns.Length)
                throw new FormatException("A row group of the Parquet file does not have a column chunk for each column.");

            if (rowGroup.NumRows < 0 || rowGroup.NumRows > int.MaxValue)
                throw new FormatException("A row group of the Parquet file has an invalid number of rows.");
        }

        var dataLength = length - FooterLength - metadataLength;
        CheckOverlaps(metadata.RowGroups, dataLength);
        return new ParquetFile(stream, origin, dataLength, metadata, columns);
    }

    public int GetRowCount(int rowGroup) => (int)_metadata.RowGroups[rowGroup].NumRows;

    /// <summary>Creates the limit of the decompressed pages that the columns of a row group hold at the same time, in proportion to the size of the file.</summary>
    public ParquetPageBudget CreatePageBudget() => new(Math.Max(MinPageBudget, Math.Min(_dataLength, long.MaxValue / MaxPageBudgetRatio) * MaxPageBudgetRatio));

    /// <summary>
    /// Gets the minimum and the maximum of a column of floating-point numbers in a row group, from its statistics. The ones
    /// of a FLOAT column contain the numbers that were rounded to the nearest <see cref="float"/> to write the column.
    /// </summary>
    public (double? Min, double? Max) GetStatistics(int rowGroup, int column)
    {
        if (_metadata.RowGroups[rowGroup].Columns[column].Metadata?.Statistics is not { } statistics)
            return (null, null);

        var min = statistics.MinValue ?? statistics.Min;
        var max = statistics.MaxValue ?? statistics.Max;
        return Columns[column].PhysicalType switch
        {
            ParquetColumn.Double => (ToDouble(min), ToDouble(max)),
            ParquetColumn.Float => (ToSingle(min) is { } value ? float.BitDecrement(value) : null, ToSingle(max) is { } value2 ? float.BitIncrement(value2) : null),
            _ => (null, null),
        };

        static double? ToDouble(byte[]? value) => value is { Length: 8 } && BinaryPrimitives.ReadDoubleLittleEndian(value) is var result && !double.IsNaN(result) ? result : null;
        static float? ToSingle(byte[]? value) => value is { Length: 4 } && BinaryPrimitives.ReadSingleLittleEndian(value) is var result && !float.IsNaN(result) ? result : null;
    }

    /// <summary>Reads the bytes of a column in a row group, and returns the reader of its values.</summary>
    /// <param name="rowGroup">The index of the row group.</param>
    /// <param name="column">The index of the column.</param>
    /// <param name="budget">The limit of the decompressed bytes, shared by the columns of the row group.</param>
    /// <param name="convertBytes">The conversion of the values of a binary column, or <see langword="null"/> for the one of the type of the column.</param>
    /// <param name="cancellationToken">The token to cancel the reading.</param>
    public async ValueTask<ParquetColumnReader> OpenColumnAsync(int rowGroup, int column, ParquetPageBudget budget, ParquetBytesConverter? convertBytes, CancellationToken cancellationToken)
    {
        var leaf = Columns[column];
        if (leaf.MaxRepetitionLevel > 0)
            throw new NotSupportedException($"The column '{leaf.FullName}' of the Parquet file is repeated, which is not supported.");

        var rowCount = GetRowCount(rowGroup);
        var chunk = _metadata.RowGroups[rowGroup].Columns[column];
        if (chunk.IsEncrypted)
            throw new NotSupportedException($"The column '{leaf.FullName}' of the Parquet file is encrypted, which is not supported.");

        if (chunk.IsExternal)
            throw new NotSupportedException("A column chunk of the Parquet file is in another file, which is not supported.");

        if (chunk.Metadata is not { } metadata)
            throw new FormatException($"The column chunk of '{leaf.FullName}' has no metadata.");

        if (metadata.Type != leaf.PhysicalType)
            throw new FormatException($"The column chunk of '{leaf.FullName}' does not have the type of its column.");

        if (metadata.NumValues != rowCount)
            throw new FormatException($"The column chunk of '{leaf.FullName}' does not have as many values as its row group has rows.");

        if (GetRange(metadata, _dataLength) is not { } range)
            throw new FormatException($"The column chunk of '{leaf.FullName}' is outside of the data of the Parquet file.");

        var length = range.End - range.Start;
        if (length > Array.MaxLength)
            throw new NotSupportedException($"The column chunk of '{leaf.FullName}' has {length} bytes: the column chunks larger than {Array.MaxLength} bytes are not supported.");

        var data = new byte[length];
        _stream.Seek(_origin + range.Start, SeekOrigin.Begin);
        await ReadExactlyAsync(_stream, data, cancellationToken).ConfigureAwait(false);
        return new ParquetColumnReader(data, leaf, metadata.Codec, rowCount, budget, convertBytes);
    }

    // The bytes of a column chunk, or null when they are outside of the data
    private static (long Start, long End)? GetRange(ColumnMetadata metadata, long dataLength)
    {
        // The dictionary page, when there is one, is before the data pages: some writers set its offset to 0 when there is none
        var start = metadata.DictionaryPageOffset is { } dictionaryOffset && dictionaryOffset > 0 && dictionaryOffset < metadata.DataPageOffset ? dictionaryOffset : metadata.DataPageOffset;
        if (start < Magic.Length || metadata.TotalCompressedSize <= 0 || metadata.TotalCompressedSize > dataLength - start)
            return null;

        return (start, start + metadata.TotalCompressedSize);
    }

    // A small file whose column chunks are all the same bytes would be decompressed as many times as the footer has chunks.
    // The chunks outside of the data are reported when their column is read.
    private static void CheckOverlaps(RowGroup[] rowGroups, long dataLength)
    {
        var ranges = new List<(long Start, long End)>();
        foreach (var rowGroup in rowGroups)
        {
            // A row group without rows is not read
            if (rowGroup.NumRows is 0)
                continue;

            foreach (var chunk in rowGroup.Columns)
            {
                if (!chunk.IsExternal && chunk.Metadata is { } metadata && GetRange(metadata, dataLength) is { } range)
                {
                    ranges.Add(range);
                }
            }
        }

        ranges.Sort();
        for (var i = 1; i < ranges.Count; i++)
        {
            if (ranges[i].Start < ranges[i - 1].End)
                throw new FormatException("Two column chunks of the Parquet file overlap.");
        }
    }

    // Walks the schema, flattened depth-first, to find the leaves: an optional field adds a definition level, and a
    // repeated field a definition level and a repetition level
    private static ParquetColumn[] GetLeafColumns(SchemaElement[] schema)
    {
        if (schema.Length is 0)
            throw new FormatException("The Parquet file has no schema.");

        var columns = new List<ParquetColumn>();
        var index = 1;
        for (var i = 0; i < schema[0].NumChildren; i++)
        {
            Visit(schema, ref index, [], 0, 0, columns, depth: 0);
        }

        return [.. columns];

        static void Visit(SchemaElement[] schema, ref int index, string[] parent, int definitionLevel, int repetitionLevel, List<ParquetColumn> columns, int depth)
        {
            if (index >= schema.Length || depth > 64)
                throw new FormatException("The schema of the Parquet file is not valid.");

            var element = schema[index++];
            string[] path = [.. parent, element.Name];
            if (element.RepetitionType is not SchemaElement.RepetitionRequired)
            {
                definitionLevel++;
            }

            if (element.RepetitionType is SchemaElement.RepetitionRepeated)
            {
                repetitionLevel++;
            }

            if (element.NumChildren <= 0)
            {
                columns.Add(new ParquetColumn(path, element, definitionLevel, repetitionLevel));
                return;
            }

            for (var i = 0; i < element.NumChildren; i++)
            {
                Visit(schema, ref index, path, definitionLevel, repetitionLevel, columns, depth + 1);
            }
        }
    }

    private static async ValueTask ReadExactlyAsync(Stream stream, Memory<byte> buffer, CancellationToken cancellationToken)
    {
        if (await stream.ReadAtLeastAsync(buffer, buffer.Length, throwOnEndOfStream: false, cancellationToken).ConfigureAwait(false) < buffer.Length)
            throw new FormatException("The Parquet file is truncated.");
    }
}
