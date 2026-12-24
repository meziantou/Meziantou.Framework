using static Meziantou.Framework.Geo.Internals.Parquet.ParquetMetadata;

namespace Meziantou.Framework.Geo.Internals.Parquet;

/// <summary>
/// Reads the values of a column chunk one row at a time: the dictionary page, then the data pages (versions 1 and 2) with
/// their definition levels and their values. A page is decompressed when the first of its rows is read, and its values are
/// decoded as they are read, so the memory is the compressed column chunk, its dictionary and one page, whatever the
/// number of rows the file declares.
/// </summary>
internal sealed class ParquetColumnReader
{
    // A page is at most 2 GB: the decompressed size comes from the file, so it is checked before the allocation
    private const int MaxPageLength = int.MaxValue / 2;

    private readonly byte[] _data;
    private readonly ParquetColumn _column;
    private readonly ParquetBytesConverter _convertBytes;
    private readonly int _codec;
    private readonly ParquetPageBudget _budget;

    // The position after the current page, and the number of rows after it
    private int _position;
    private int _rowsAfterPage;

    private (PageHeader Header, int Start)? _dictionaryPage;
    private ParquetDictionary? _dictionary;
    private long _dictionaryLength;

    // The current data page: its values are only decompressed for a row that is not null
    private PageHeader _page = new();
    private int _pageStart;
    private int _pageRows;
    private bool _isPageOpened;
    private ParquetRunReader? _levels;
    private ParquetRunReader? _allLevels;
    private ArraySegment<byte>? _valuesData;
    private ParquetValueReader? _values;
    private long _pageLength;

    /// <summary>Initializes a new instance of the <see cref="ParquetColumnReader"/> class.</summary>
    /// <param name="data">The column chunk.</param>
    /// <param name="column">The column.</param>
    /// <param name="codec">The compression of the pages.</param>
    /// <param name="rowCount">The number of rows of the row group.</param>
    /// <param name="budget">The limit of the decompressed bytes, shared by the columns of the row group.</param>
    /// <param name="convertBytes">The conversion of the values of a binary column, or <see langword="null"/> for the one of the type of the column.</param>
    public ParquetColumnReader(byte[] data, ParquetColumn column, int codec, int rowCount, ParquetPageBudget budget, ParquetBytesConverter? convertBytes = null)
    {
        _data = data;
        _column = column;
        _convertBytes = convertBytes ?? column.FromBytes;
        _codec = codec;
        _budget = budget;
        _rowsAfterPage = rowCount;
    }

    /// <summary>Gets the column.</summary>
    public ParquetColumn Column => _column;

    /// <summary>Reads the value of the next row, <see langword="null"/> for a missing value.</summary>
    public object? Read(CancellationToken cancellationToken)
    {
        MoveToPageWithRows(cancellationToken);
        OpenPage();
        var value = ReadValue();
        _pageRows--;
        if (_pageRows is 0)
        {
            ClosePage();
        }

        return value;
    }

    /// <summary>Moves past rows. The pages that only have these rows are not decompressed.</summary>
    public void Skip(int count, CancellationToken cancellationToken)
    {
        while (count > 0)
        {
            MoveToPageWithRows(cancellationToken);
            var length = Math.Min(count, _pageRows);
            if (length < _pageRows)
            {
                OpenPage();
                var valueCount = _levels is null ? length : _levels.CountEqual(length, _column.MaxDefinitionLevel);
                if (valueCount > 0)
                {
                    (_values ??= CreateValueReader()).Skip(valueCount);
                }
            }

            _pageRows -= length;
            count -= length;
            if (_pageRows is 0)
            {
                ClosePage();
            }
        }
    }

    private object? ReadValue()
    {
        if (_levels is not null)
        {
            var level = _levels.Read();
            if (level > _column.MaxDefinitionLevel)
                throw new FormatException($"A definition level of the column '{_column.FullName}' of the Parquet file is not valid.");

            if (level < _column.MaxDefinitionLevel)
                return null;
        }

        return (_values ??= CreateValueReader()).Read();
    }

    private void MoveToPageWithRows(CancellationToken cancellationToken)
    {
        while (_pageRows is 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            MoveToNextPage();
        }
    }

    private void MoveToNextPage()
    {
        if (_position >= _data.Length)
            throw new FormatException($"The column chunk of '{_column.FullName}' has fewer values than its row group.");

        var header = ReadPageHeader(_data.AsSpan(_position), out var headerLength);
        var start = _position + headerLength;
        if (header.CompressedPageSize < 0 || header.CompressedPageSize > _data.Length - start || header.UncompressedPageSize is < 0 or > MaxPageLength || header.NumValues < 0)
            throw CreateInvalidPageException();

        _position = start + header.CompressedPageSize;
        switch (header.Type)
        {
            case PageHeader.DictionaryPage:
                _dictionaryPage = (header, start);
                _dictionary = null;
                _budget.Remove(_dictionaryLength);
                _dictionaryLength = 0;
                break;

            case PageHeader.DataPage or PageHeader.DataPageV2:
                if (header.NumValues > _rowsAfterPage)
                    throw new FormatException($"The column chunk of '{_column.FullName}' has more values than its row group.");

                _page = header;
                _pageStart = start;
                _pageRows = header.NumValues;
                _rowsAfterPage -= header.NumValues;
                break;

            default:
                // An index page, or a page type of a later version
                break;
        }
    }

    // Releases the memory of the page after its last row, as the other columns can still need the one of their page
    private void ClosePage()
    {
        _isPageOpened = false;
        _levels = null;
        _allLevels = null;
        _valuesData = null;
        _values = null;
        _budget.Remove(_pageLength);
        _pageLength = 0;
    }

    // Finds the definition levels of the page: they are compressed with the values in the version 1, not in the version 2
    private void OpenPage()
    {
        if (_isPageOpened)
            return;

        var bitWidth = ParquetEncodings.GetBitWidth(_column.MaxDefinitionLevel);
        if (_page.Type is PageHeader.DataPageV2)
        {
            var levelsLength = (long)_page.RepetitionLevelsByteLength + _page.DefinitionLevelsByteLength;
            if (_page.RepetitionLevelsByteLength < 0 || _page.DefinitionLevelsByteLength < 0 || levelsLength > _page.CompressedPageSize || levelsLength > _page.UncompressedPageSize)
                throw CreateInvalidPageException();

            if (_column.MaxDefinitionLevel > 0)
            {
                _levels = new ParquetRunReader(new ArraySegment<byte>(_data, _pageStart + _page.RepetitionLevelsByteLength, _page.DefinitionLevelsByteLength), bitWidth);
            }
        }
        else
        {
            var page = Decompress(_codec, _pageStart, _page.CompressedPageSize, _page.UncompressedPageSize, ref _pageLength);
            var levelsLength = 0;
            if (_column.MaxDefinitionLevel > 0)
            {
                _levels = _page.DefinitionLevelEncoding is ParquetEncodings.BitPacked
                    ? ParquetRunReader.CreateBitPacked(page, bitWidth, _page.NumValues, out levelsLength)
                    : new ParquetRunReader(ParquetEncodings.ReadLengthPrefixed(page, out levelsLength), bitWidth);
            }

            _valuesData = page[levelsLength..];
        }

        _allLevels = _levels?.Clone();
        _isPageOpened = true;
    }

    private ParquetValueReader CreateValueReader()
    {
        if (_valuesData is not { } data)
        {
            // The version 2: the values are compressed, unless is_compressed is false
            var levelsLength = _page.RepetitionLevelsByteLength + _page.DefinitionLevelsByteLength;
            var length = _page.CompressedPageSize - levelsLength;
            data = _page.IsCompressed
                ? Decompress(_codec, _pageStart + levelsLength, length, _page.UncompressedPageSize - levelsLength, ref _pageLength)
                : Decompress(ParquetCompression.Uncompressed, _pageStart + levelsLength, length, length, ref _pageLength);
        }

        return ParquetValueReader.Create(data, _column, _convertBytes, _page.Encoding, _page.NumValues, GetValueCount, GetDictionary);
    }

    // The number of values of the page that are not null
    private int GetValueCount() => _allLevels is null ? _page.NumValues : _allLevels.Clone().CountEqual(_page.NumValues, _column.MaxDefinitionLevel);

    private ParquetDictionary GetDictionary()
    {
        if (_dictionary is not null)
            return _dictionary;

        if (_dictionaryPage is not { } page)
            throw new FormatException($"The column '{_column.FullName}' of the Parquet file uses a dictionary, but has no dictionary page.");

        if (page.Header.Encoding is not (ParquetEncodings.Plain or ParquetEncodings.PlainDictionary))
            throw new FormatException($"The encoding {page.Header.Encoding} of a dictionary page of the Parquet file is not valid.");

        var data = Decompress(_codec, page.Start, page.Header.CompressedPageSize, page.Header.UncompressedPageSize, ref _dictionaryLength);
        return _dictionary = new ParquetDictionary(data, _column, _convertBytes, page.Header.NumValues);
    }

    // An uncompressed page is read in place: the decoded values never reference the data
    private ArraySegment<byte> Decompress(int codec, int offset, int length, int decompressedLength, ref long budgetLength)
    {
        if (codec is ParquetCompression.Uncompressed && length == decompressedLength)
            return new ArraySegment<byte>(_data, offset, length);

        _budget.Add(decompressedLength);
        budgetLength = decompressedLength;
        return ParquetCompression.Decompress(codec, _data, offset, length, decompressedLength);
    }

    private FormatException CreateInvalidPageException() => new($"A page of the column '{_column.FullName}' of the Parquet file is not valid.");
}
