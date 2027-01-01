using System.Buffers;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.Arm;
using System.Text.Unicode;

namespace Meziantou.Framework.Csv.Internals;

/// <summary>Splits UTF-16 (<see cref="char"/>) or UTF-8 (<see cref="byte"/>) CSV data into records and columns.</summary>
/// <remarks>
/// <para>
/// The data is read into a buffer, which is scanned in batches of records: one pass finds the separators, the quotes and the line terminators of up to
/// <see cref="MaxBatchRows"/> records with SIMD, and stores where each record starts and where each of its columns ends. Reading a record then only takes
/// the next entry of the batch. The SIMD masks are kept from one record to the next, so each element is compared once, and the separators are found
/// from the masks without reading the data again.
/// </para>
/// <para>
/// The values are slices of the buffer; a quoted value that contains escaped quotes is unescaped into a scratch buffer the first time it is read. The
/// scan state is kept when a record does not fit in the buffer, so a long record is never scanned twice. The buffer is only moved or grown when every
/// record of the batch has been read.
/// </para>
/// </remarks>
internal sealed class CsvParser<T> : IDisposable, IAsyncDisposable
    where T : unmanaged, IBinaryInteger<T>
{
    private const int MaxBatchRows = 127; // With the record at index 0 (see _rows), the arrays have 128 records
    private const int MaxDetectionLength = 64 * 1024;

    // The start of a value, before its first quote, is copied at once from this length. A shorter one is copied with the rest of the value.
    private const int MinUnescapeCopyLength = 32;

    // A shorter value, such as a single quote, is unescaped faster without vectors
    private const int MinVectorizedUnescapeLength = 8;

    // CsvSimd.Unescape uses vectors up to the end of a value when 32 elements can be read and written after it, and CsvSimd.Compress writes at most
    // 64 elements
    private const int UnescapeMargin = 64;

    // The number of values that CsvSimd.StorePositions can write after the positions
    private const int StorePositionsMargin = 64;

    private static readonly ConcurrentDictionary<int, SearchValues<T>> SpecialValuesCache = new();
    private static readonly T Cr = T.CreateTruncating('\r');
    private static readonly T Lf = T.CreateTruncating('\n');
    private static readonly T Space = T.CreateTruncating(' ');
    private static readonly RowEntry[] NoRows = new RowEntry[1];

    private readonly CsvSource<T>? _source;
    private readonly bool _hasQuote;
    private readonly T _quote;
    private readonly ulong _quoteFilter; // The mask of the quotes of a block is the line feeds without quote character: see SetSeparator
    private readonly bool _hasComment;
    private readonly T _comment;
    private readonly bool _trimOuter;
    private readonly bool _trimInside;
    private readonly bool _skipEmptyLines;
    private readonly bool _validateColumnCount;
    private readonly bool _strict;
    private readonly CsvBadDataHandler? _badDataHandler;
    private readonly bool _hasHeaderRow;
    private readonly int _maxRowLength;
    private readonly int _maxColumnCount;
    private readonly IEqualityComparer<string> _columnNameComparer;
    private readonly CsvStringPool? _stringPool;
    private int _vectorSize;

    private T _separator;
    private byte _separatorByte;
    private byte _quoteByte;
    private bool _detectSeparator;
    private DetectState _detectState;
    private int _detectPosition; // Relative to _scanRowStart
    private readonly int[] _detectCounts = []; // The number of occurrences of each of SeparatorCandidates
    private SearchValues<T> _specialValues;

    // Data: the valid elements are _data[.._dataEnd]. In streaming mode, _data is _buffer.
    private T[]? _buffer;
    private ReadOnlyMemory<T> _data;

    // The array or the string behind _data, to get the span of a record without the cost of ReadOnlyMemory<T>.Span
    private T[]? _array;
    private readonly int _arrayOffset;
    private readonly string? _string;
    private readonly int _stringOffset;
    private int _dataEnd;
    private bool _endOfData;
    private long _bufferOffset; // Position in the data of _data[0]
    private bool _bomChecked;
    private bool _disposed;

    // Batch of scanned records. The first record is at index 1 of _rows, and the current record is the one at _batchIndex: at index 0, there is the last
    // record of the previous batch, whose position can be read until the next record is read. The columns of the records of the batch, then the columns
    // of the record being scanned, are stored in _columnEnds: see RowColumnEnds.
    private RowEntry[] _rows;
    private int _batchCount;
    private int _batchIndex;
    private int _acceptedCount; // _batchCount when Read returns the records of the batch without checking them, otherwise 0: see AcceptBatch
    private int[] _columnEnds;
    private int _columnTotal;

    // Current record
    private long _recordIndex = -1;
    private int _expectedColumnCount = -1;
    private CsvHeader? _header;

    // State of the scan, kept when more data is needed
    private ScanState _scanState;
    private int _scanRowStart;
    private int _scanPosition;
    private bool _scanInQuote;
    private int _scanLineTerminators;
    private bool _scanRowHasQuote;
    private int _scanFirstComplexQuoteColumn; // See RowEntry.FirstComplexQuoteColumn
    private ulong _scanOpeningQuotes; // The opening quotes of the block of ScanRecords, in the records it has not ended
    private ulong _scanQuotedTerminators; // The line terminators in the quoted values of the block of ScanRecords, in the records it has not ended
    private bool _scanBlockIsAscii; // The block of ScanRecords is UTF-8 data whose bytes are all ASCII
    private bool _scanRowIsAscii; // The blocks of the record that ScanRecords reads are UTF-8 data whose bytes are all ASCII
    private int _scanColumnStart;
    private CsvException? _limitException; // The exception of a record over a limit: see CreateLimitException
    private bool _scanSkipRow; // The bad data handler asked to skip the record being scanned, or an error of this record was thrown
    private long _nextLineNumber = 1;

    // Unescaped values of the current record
    private T[]? _scratch;
    private int _scratchUsed;
    private int _scratchVersion; // The version of the row whose values are in the scratch buffer
    private int _batchVersion;
    private RowEntry _lastRow; // The current record once the parser is disposed
    private UnescapedValue[] _unescapedValues = [];

    // The buffer, and the arrays of the scanned records, are lent to batches, which read their records from them (see AppendRows): they are not reused
    // until no batch reads them. The buffer then goes back to the pool. The arrays of the records come back to this parser (see ReturnRecords):
    // hundreds of them can be lent at the same time, more than the shared pool keeps, so that renting them would allocate new arrays.
    private BufferLease? _bufferLease;
    private RecordsLease? _recordsLease;
    private Stack<BufferLease>? _freeBufferLeases;
    private Stack<RecordsLease>? _freeRecordsLeases;
    private BufferLease? _spareBufferLease; // The lease whose array is _buffer, which no batch reads yet
    private RecordsLease? _spareRecordsLease; // The lease whose arrays are _rows and _columnEnds, which no batch reads yet
    private bool _leasesReturned; // The parser is disposed: the leases that come back return their arrays to the pool

    // Batch mode (see CreateBatch): runs of records of another parser, read from the arrays of that parser
    private readonly bool _isBatch;
    private readonly bool _sharesData; // The records of the batch are in the data of the parser that created it
    private BatchRun[] _runs = [];
    private int _runCount;
    private int _batchRowCount;
    private int _batchLength;
    private int _run; // The run of the current record, and the index in the batch of the first record of that run
    private int _runStart;
    private readonly List<Lease> _leases = []; // The buffers and the arrays the records of the batch are in
    private BufferLease? _lastBufferLease;
    private RecordsLease? _lastRecordsLease;

    public CsvParser(CsvReaderOptions options, CsvSource<T>? source, ReadOnlyMemory<T> data, bool skipByteOrderMark = true)
    {
        CsvReaderOptions.Validate(options, utf8: typeof(T) == typeof(byte));

        // Rented once the options are valid: invalid options throw before anything needs to go back to the pool
        _rows = ArrayPool<RowEntry>.Shared.Rent(MaxBatchRows + 1);
        _rows[0] = default;
        _columnEnds = ArrayPool<int>.Shared.Rent(256);

        _source = source;
        _bomChecked = !skipByteOrderMark;
        _hasQuote = options.Quote.HasValue;
        _quote = T.CreateTruncating(options.Quote.GetValueOrDefault());
        _quoteFilter = _hasQuote ? ulong.MaxValue : 0;
        _hasComment = options.CommentCharacter.HasValue;
        _comment = T.CreateTruncating(options.CommentCharacter.GetValueOrDefault());
        _trimOuter = options.Trim.HasFlag(CsvTrimOptions.Outer);
        _trimInside = options.Trim.HasFlag(CsvTrimOptions.InsideQuotes);
        _skipEmptyLines = options.SkipEmptyLines;
        _validateColumnCount = options.ValidateColumnCount;
        _badDataHandler = options.BadDataHandler;

        // The handler decides what to do with the errors of strict mode: they must be detected
        _strict = options.Strict || _badDataHandler is not null;
        _hasHeaderRow = options.HasHeaderRow;
        _maxRowLength = options.MaxRowLength;
        _maxColumnCount = options.MaxColumnCount;
        _vectorSize = CsvSimd.Resolve(options.VectorSize);
        _columnNameComparer = options.ColumnNameComparer;
        _stringPool = options.PoolStrings ? new CsvStringPool(options.MaxPooledStringLength) : null;
        FormatProvider = options.FormatProvider ?? CultureInfo.InvariantCulture;
        IsInvariantFormat = InvariantNumbers.IsInvariant(FormatProvider);

        _detectSeparator = options.Separator is null;
        if (_detectSeparator)
        {
            _detectCounts = new int[SeparatorCandidates.Length];
        }

        SetSeparator(options.Separator ?? FallbackSeparator);

        if (source is null)
        {
            _data = data;
            if (unsafe(MemoryMarshal.TryGetArray(data, out var segment)))
            {
                _array = segment.Array;
                _arrayOffset = segment.Offset;
            }
            else if (typeof(T) == typeof(char) && MemoryMarshal.TryGetString(unsafe(Unsafe.As<ReadOnlyMemory<T>, ReadOnlyMemory<char>>(ref data)), out var text, out var textStart, out _))
            {
                _string = text;
                _stringOffset = textStart;
            }

            _dataEnd = data.Length;
            _endOfData = true;
        }
        else
        {
            _buffer = ArrayPool<T>.Shared.Rent(options.BufferSize);
            _data = _buffer;
            _array = _buffer;
        }
    }

    // A batch of records with the options of another parser: see CreateBatch
    private CsvParser(CsvParser<T> owner)
    {
        // The records and their columns are read from the arrays of the owner (see MoveToRow)
        _isBatch = true;
        _rows = NoRows;
        _columnEnds = [];
        if (owner._source is null)
        {
            // The data is in memory and does not change: the records are read from it, without copying them
            _sharesData = true;
            _data = owner._data;
            _array = owner._array;
            _arrayOffset = owner._arrayOffset;
            _string = owner._string;
            _stringOffset = owner._stringOffset;
            _dataEnd = owner._dataEnd;
        }

        _endOfData = true;
        _bomChecked = true;

        _hasQuote = owner._hasQuote;
        _quote = owner._quote;
        _hasComment = owner._hasComment;
        _comment = owner._comment;
        _trimOuter = owner._trimOuter;
        _trimInside = owner._trimInside;
        _skipEmptyLines = owner._skipEmptyLines;
        _validateColumnCount = owner._validateColumnCount;
        _strict = owner._strict;
        _badDataHandler = owner._badDataHandler;
        _hasHeaderRow = owner._hasHeaderRow;
        _maxRowLength = owner._maxRowLength;
        _maxColumnCount = owner._maxColumnCount;
        _vectorSize = owner._vectorSize;
        _columnNameComparer = owner._columnNameComparer;
        _stringPool = owner._stringPool?.CreateShared(); // Each batch is read by one thread at a time: the batches share the strings of the parser
        FormatProvider = owner.FormatProvider;
        IsInvariantFormat = owner.IsInvariantFormat;
        _header = owner._header;
        SetSeparator(owner.Separator);
    }

    private enum ScanState
    {
        Start,
        Comment,
        Scanning,
    }

    private enum DetectState
    {
        RecordStart,
        Comment,
        ValueStart,
        Value,
        Quoted,
        QuoteInQuoted,
    }

    // The state at the end of a block for ScanRecords: its last element is a closing quote, is a separator or a line terminator outside the quoted
    // values (or a space after one, when the values are trimmed), is in a quoted value, or is a space after a closing quote (when the values are trimmed)
    private const ulong CarryClosingQuote = 1;
    private const ulong CarryValueStart = 2;
    private const ulong CarryQuoted = 4;
    private const ulong CarryTrailingSpaces = 8;

    private enum ParseStatus
    {
        Record,
        NeedMoreData,
        EndOfData,
    }

    // The type arguments of ScanRecords: the JIT compiles a method for each value, without the code of the trimmed quoted values in the other one
    private interface IScanMode
    {
        static abstract bool TrimQuotes { get; }
    }

    private readonly struct DefaultScanMode : IScanMode
    {
        public static bool TrimQuotes => false;
    }

    private readonly struct TrimQuotesScanMode : IScanMode
    {
        public static bool TrimQuotes => true;
    }

    private static ReadOnlySpan<char> SeparatorCandidates => [',', ';', '\t', '|'];

    // The separator when none is detected: the first candidate that is neither the quote character nor the comment character
    private char FallbackSeparator
    {
        get
        {
            foreach (var candidate in SeparatorCandidates)
            {
                var value = T.CreateTruncating(candidate);
                if (!(_hasQuote && value == _quote) && !(_hasComment && value == _comment))
                    return candidate;
            }

            throw new UnreachableException();
        }
    }

    public IFormatProvider FormatProvider { get; }

    // FormatProvider is the invariant culture: the numbers can be parsed by the faster parsers
    public bool IsInvariantFormat { get; }

    public CsvHeader? Header => _header;

    // The current record. It is read from the batch: copying it when it becomes the current one costs more than reading what is needed.
    private ref readonly RowEntry Row
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get
        {
            // The parser is disposed
            if (_batchIndex >= _rows.Length)
                return ref _lastRow;

            return ref _rows[_batchIndex];
        }
    }

    // Changes with the current record
    private int RowVersion => _batchVersion + _batchIndex;

    public int ColumnCount => Row.ColumnCount;

    public long RecordIndex => _recordIndex;

    public long LineNumber => Row.LineNumber;

    public long Position => _bufferOffset + Row.Start;

    public char Separator => ToChar(_separator);

    // The data that RowColumnEnds refers to
    public ReadOnlySpan<T> Data
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get
        {
            if (_array is not null)
                return new ReadOnlySpan<T>(_array, _arrayOffset, _dataEnd);

            if (typeof(T) == typeof(char) && _string is not null)
            {
                var text = _string.AsSpan(_stringOffset, _dataEnd);
                return unsafe(MemoryMarshal.CreateReadOnlySpan(ref Unsafe.As<char, T>(ref MemoryMarshal.GetReference(text)), text.Length));
            }

            return _data.Span[.._dataEnd];
        }
    }

    // The text of the current record, without its line terminator
    public ReadOnlySpan<T> RowSpan => Data.Slice(Row.Start, Row.Length);

    // The column count from the third bit. The lowest bit is clear when the values of the current record are its raw values: it has no quote character and
    // the values are not trimmed.
    public int RowColumnCountAndFlags => Row.ColumnCountAndFlags;

    // The current record is UTF-8 data whose bytes are all ASCII: see RowEntry.IsAscii
    public bool RowIsAscii => Row.IsAscii;

    // The strings of the values come from a pool: see CsvReaderOptions.PoolStrings
    public bool PoolsStrings => _stringPool is not null;

    // The positions in Data of the element before the current record, then of the end of each of its columns: column i is between ends[i] + 1 and ends[i + 1].
    // The element before a record is the last element of the previous line terminator: ScanPlainRecords stores the positions of all the special characters.
    public ReadOnlySpan<int> RowColumnEnds
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get
        {
            ref readonly var row = ref Row;
            return new ReadOnlySpan<int>(_columnEnds, row.ColumnStart, row.ColumnCount + 1);
        }
    }

    [MemberNotNull(nameof(_specialValues))]
    private void SetSeparator(char separator)
    {
        _separator = T.CreateTruncating(separator);
        _separatorByte = (byte)separator;

        // Without a quote character, the SIMD path looks for line feeds twice instead
        _quoteByte = _hasQuote ? byte.CreateTruncating(_quote) : (byte)'\n';

        // The SIMD path saturates UTF-16 code units to 0xFF or 0x00 (see CsvSimd): a separator or a quote that is U+0000 or from U+00FF would match
        // characters above U+00FE
        if (typeof(T) == typeof(char) && (separator is '\0' or >= (char)0xFF || (_hasQuote && ToChar(_quote) is '\0' or >= (char)0xFF)))
        {
            _vectorSize = 0;
        }

        _specialValues = GetSpecialValues(separator, _hasQuote ? ToChar(_quote) : separator);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool Read()
    {
        // Fast path: the next record of the batch, when there is no header to read and no column count to check
        if (_batchIndex < _acceptedCount)
        {
            _batchIndex++;
            _recordIndex++;
            return true;
        }

        return ReadSlow();
    }

    private bool ReadSlow()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        while (true)
        {
            var status = ParseRow();
            if (status is ParseStatus.NeedMoreData)
            {
                Fill();
                continue;
            }

            if (status is ParseStatus.EndOfData)
                return false;

            if (AcceptRecord())
                return true;
        }
    }

    public ValueTask<bool> ReadAsync(CancellationToken cancellationToken)
    {
        if (_batchIndex < _acceptedCount && !cancellationToken.IsCancellationRequested)
        {
            _batchIndex++;
            _recordIndex++;
            return new ValueTask<bool>(true);
        }

        ObjectDisposedException.ThrowIf(_disposed, this);
        if (cancellationToken.IsCancellationRequested)
            return ValueTask.FromCanceled<bool>(cancellationToken);

        while (true)
        {
            var status = ParseRow();
            if (status is ParseStatus.NeedMoreData)
                return ReadAsyncCore(cancellationToken);

            if (status is ParseStatus.EndOfData)
                return new ValueTask<bool>(false);

            if (AcceptRecord())
                return new ValueTask<bool>(true);
        }
    }

    private async ValueTask<bool> ReadAsyncCore(CancellationToken cancellationToken)
    {
        while (true)
        {
            await FillAsync(cancellationToken).ConfigureAwait(false);
            while (true)
            {
                var status = ParseRow();
                if (status is ParseStatus.NeedMoreData)
                    break;

                if (status is ParseStatus.EndOfData)
                    return false;

                if (AcceptRecord())
                    return true;
            }
        }
    }

    private bool AcceptRecord()
    {
        if (_hasHeaderRow && _header is null)
        {
            var names = new string[Row.ColumnCount];
            for (var i = 0; i < names.Length; i++)
            {
                GetField(i, out var value, out _, out _);
                names[i] = GetString(value, columnIndex: -1);
            }

            _header = new CsvHeader(names, _columnNameComparer);
            if (_validateColumnCount)
            {
                _expectedColumnCount = names.Length;
            }

            AcceptBatch();
            return false;
        }

        _recordIndex++;
        if (_validateColumnCount)
        {
            if (_expectedColumnCount < 0)
            {
                _expectedColumnCount = Row.ColumnCount;
            }
            else if (Row.ColumnCount != _expectedColumnCount)
            {
                var message = $"The record has {Row.ColumnCount.ToString(CultureInfo.InvariantCulture)} columns, but {_expectedColumnCount.ToString(CultureInfo.InvariantCulture)} were expected.";
                return ReportBadData(CsvBadDataKind.ColumnCountMismatch, message, _recordIndex, Row.LineNumber, Position, columnIndex: null);
            }
        }

        return true;
    }

    // Called when the batch or the header changes
    private void AcceptBatch() => _acceptedCount = !_validateColumnCount && (_header is not null || !_hasHeaderRow) ? _batchCount : 0;

    private ParseStatus ParseRow()
    {
        if (_batchIndex < _batchCount)
        {
            _batchIndex++;
            return ParseStatus.Record;
        }

        // The record can be over several limits: the next reads throw the first exception, whatever the data that is in the buffer
        if (_limitException is not null)
            throw _limitException;

        // Every record of the batch is read: the columns of the record being scanned move to the start of the array
        _rows[0] = Row;
        _batchIndex = 0;
        _batchCount = 0;
        _acceptedCount = 0;
        _batchVersion += MaxBatchRows + 1;
        if (_recordsLease is not null)
        {
            ScanIntoNewArrays();
        }
        else if (_scanState is ScanState.Scanning && _scanColumnStart > 0)
        {
            var count = _columnTotal - _scanColumnStart;
            Array.Copy(_columnEnds, _scanColumnStart, _columnEnds, 0, count);
            _columnTotal = count;
        }
        else if (_scanState is not ScanState.Scanning)
        {
            _columnTotal = 0;
        }

        _scanColumnStart = 0;

        var data = _data.Span[.._dataEnd];
        if (_scanState is ScanState.Start)
        {
            if (!_bomChecked)
            {
                if (_scanRowStart >= _dataEnd)
                    return _endOfData ? ParseStatus.EndOfData : ParseStatus.NeedMoreData;

                if (!TrySkipByteOrderMark(data))
                    return ParseStatus.NeedMoreData;
            }

            if (_detectSeparator)
            {
                if (_scanRowStart >= _dataEnd)
                    return _endOfData ? ParseStatus.EndOfData : ParseStatus.NeedMoreData;

                if (!TryDetectSeparator(data))
                    return _endOfData ? ParseStatus.EndOfData : ParseStatus.NeedMoreData;
            }
        }

        ScanBatch(data);
        AcceptBatch();
        if (_batchCount > 0)
        {
            _batchIndex++;
            return ParseStatus.Record;
        }

        return _endOfData ? ParseStatus.EndOfData : ParseStatus.NeedMoreData;
    }

    /// <summary>Creates an empty batch of records with the options and the header of this parser, to read its records on another thread.</summary>
    /// <remarks>
    /// The records are added by <see cref="AppendRows"/>, once accepted by this parser: the batch is not scanned again, and the records are not copied.
    /// The batch reads them from the arrays where this parser scanned them, and from the data in memory, which does not change, or from the buffer of
    /// this parser. The arrays and the buffer are then lent to the batch: this parser scans the next records into new arrays, and reads more data into a
    /// new buffer. <see cref="MoveToRow"/> makes a record of the batch the current record, with the position, the line number and the index it had in
    /// this parser, so that the values and the exceptions are the same as when reading the record from this parser.
    /// </remarks>
    public CsvParser<T> CreateBatch() => new(this);

    public int BatchRowCount => _batchRowCount;

    // The number of elements of the records of the batch
    public int BatchLength => _batchLength;

    /// <summary>Adds the current record of the parser that created the batch, and the next records it has scanned, at the end of the batch.</summary>
    /// <remarks>
    /// The next records are added when <see cref="Read"/> would return them without checking them: the header row is read and the number of columns is
    /// not validated. They are then read from the parser, as if <see cref="Read"/> returned each of them.
    /// </remarks>
    /// <returns>The number of records added, from 1 to <paramref name="maxRows"/>.</returns>
    public int AppendRows(CsvParser<T> source, int maxRows)
    {
        var start = source._batchIndex;
        Debug.Assert(start > 0);
        var count = 1;
        if (!source._validateColumnCount && (source._header is not null || !source._hasHeaderRow))
        {
            count = Math.Max(1, Math.Min(source._batchCount - start + 1, maxRows));
        }

        var rows = source._rows;
        var recordIndex = source._recordIndex;
        var bufferOffset = source._bufferOffset;
        var array = BorrowBuffer(source);
        var columnEnds = BorrowRecords(source);
        if (_runCount > 0)
        {
            // The records read one by one form one run, when the parser accepts each of them
            ref var last = ref _runs[_runCount - 1];
            if (last.Rows == rows && last.Start + last.Count == start && last.FirstRecordIndex + last.Count == recordIndex && last.Array == array && last.BufferOffset == bufferOffset)
            {
                last = last with { Count = last.Count + count };
                return Added(source, rows, start, count);
            }
        }

        if (_runCount == _runs.Length)
        {
            var runs = ArrayPool<BatchRun>.Shared.Rent(Math.Max(16, _runs.Length * 2));
            _runs.AsSpan(0, _runCount).CopyTo(runs);
            ReturnRuns();
            _runs = runs;
        }

        _runs[_runCount++] = new BatchRun(rows, columnEnds, array, start, count, recordIndex, bufferOffset);
        return Added(source, rows, start, count);
    }

    private int Added(CsvParser<T> source, RowEntry[] rows, int start, int count)
    {
        ref readonly var first = ref rows[start];
        ref readonly var last = ref rows[start + count - 1];
        _batchLength += last.Start + last.Length - first.Start;
        _batchRowCount += count;
        source._batchIndex = start + count - 1;
        source._recordIndex += count - 1;
        return count;
    }

    // The records of a batch come one after the other: a buffer is added to the list of the batch once
    private T[]? BorrowBuffer(CsvParser<T> source)
    {
        if (_sharesData)
            return null;

        var lease = source._bufferLease ??= source.CreateBufferLease();
        if (lease != _lastBufferLease)
        {
            lease.AddReference();
            _leases.Add(lease);
            _lastBufferLease = lease;
        }

        return lease.Array;
    }

    private BufferLease CreateBufferLease()
    {
        // The buffer was taken from a lease that came back (see PrepareFill)
        var spare = _spareBufferLease;
        _spareBufferLease = null;
        if (spare is not null && spare.Array == _buffer)
        {
            spare.Reset();
            return spare;
        }

        return new BufferLease(this, _buffer!);
    }

    // Called when no batch reads the buffer anymore: it is reused to read the next data, unless this parser is disposed
    private void ReturnBuffer(BufferLease lease)
    {
        if (_leasesReturned)
        {
            ArrayPool<T>.Shared.Return(lease.Array);
        }
        else
        {
            (_freeBufferLeases ??= new()).Push(lease);
        }
    }

    private RecordsLease CreateRecordsLease()
    {
        // The arrays were taken from a lease that came back (see ScanIntoNewArrays), unless the columns grew since
        var spare = _spareRecordsLease;
        _spareRecordsLease = null;
        if (spare is not null && spare.Rows == _rows && spare.ColumnEnds == _columnEnds)
        {
            spare.Reset();
            return spare;
        }

        return new RecordsLease(this, _rows, _columnEnds);
    }

    // Called when no batch reads the arrays of the records anymore: they are reused for the next records, unless this parser is disposed
    private void ReturnRecords(RecordsLease lease)
    {
        if (_leasesReturned)
        {
            ArrayPool<RowEntry>.Shared.Return(lease.Rows);
            ArrayPool<int>.Shared.Return(lease.ColumnEnds);
        }
        else
        {
            (_freeRecordsLeases ??= new()).Push(lease);
        }
    }

    private int[] BorrowRecords(CsvParser<T> source)
    {
        var lease = source._recordsLease ??= source.CreateRecordsLease();
        if (lease != _lastRecordsLease)
        {
            lease.AddReference();
            _leases.Add(lease);
            _lastRecordsLease = lease;
        }

        return lease.ColumnEnds;
    }

    /// <summary>Makes a record of the batch the current record.</summary>
    /// <remarks>The records are read in order: the run of the record is found from the run of the previous one.</remarks>
    public void MoveToRow(int index)
    {
        if (index < _runStart)
        {
            _run = 0;
            _runStart = 0;
        }

        while (index - _runStart >= _runs[_run].Count)
        {
            _runStart += _runs[_run].Count;
            _run++;
        }

        ref readonly var run = ref _runs[_run];
        var offset = index - _runStart;
        if (!_sharesData && run.Array != _array)
        {
            _array = run.Array;
            _data = run.Array;
            _dataEnd = run.Array!.Length;
        }

        // The record has the index and the position it had in the parser
        _columnEnds = run.ColumnEnds;
        _recordIndex = run.FirstRecordIndex + offset;
        _bufferOffset = run.BufferOffset;
        _rows = run.Rows;
        _batchIndex = run.Start + offset;
        _batchVersion += MaxBatchRows + 1;
    }

    /// <summary>Removes the records of the batch, and gives back the buffers and the arrays they were in.</summary>
    public void ClearBatch()
    {
        _runs.AsSpan(0, _runCount).Clear();
        _runCount = 0;
        _run = 0;
        _runStart = 0;
        _batchRowCount = 0;
        _batchLength = 0;
        ReleaseLeases();
    }

    private void ReleaseLeases()
    {
        foreach (var lease in _leases)
        {
            lease.Release();
        }

        _leases.Clear();
        _lastBufferLease = null;
        _lastRecordsLease = null;
        _columnEnds = [];
        _rows = NoRows;
        _batchIndex = 0;
        if (!_sharesData)
        {
            _array = null;
            _data = default;
            _dataEnd = 0;
        }
    }

    private void ReturnRuns()
    {
        if (_runs.Length > 0)
        {
            ArrayPool<BatchRun>.Shared.Return(_runs, clearArray: true);
            _runs = [];
        }
    }

    // Batches read the records of the arrays: the next records are scanned into new arrays, with the columns of the record being scanned
    [MethodImpl(MethodImplOptions.NoInlining)]
    private void ScanIntoNewArrays()
    {
        var lease = _recordsLease!;
        _recordsLease = null;
        int[] columnEnds;
        RowEntry[] rows;
        if (_freeRecordsLeases is { Count: > 0 } freeLeases && freeLeases.Peek().ColumnEnds.Length >= _columnEnds.Length)
        {
            var spare = freeLeases.Pop();
            columnEnds = spare.ColumnEnds;
            rows = spare.Rows;
            _spareRecordsLease = spare;
        }
        else
        {
            columnEnds = ArrayPool<int>.Shared.Rent(_columnEnds.Length);
            rows = ArrayPool<RowEntry>.Shared.Rent(MaxBatchRows + 1);
        }

        if (_scanState is ScanState.Scanning)
        {
            var count = _columnTotal - _scanColumnStart;
            Array.Copy(_columnEnds, _scanColumnStart, columnEnds, 0, count);
            _columnTotal = count;
        }
        else
        {
            _columnTotal = 0;
        }

        _columnEnds = columnEnds;
        rows[0] = _rows[0];
        _rows = rows;
        lease.Release();
    }

    private bool TrySkipByteOrderMark(ReadOnlySpan<T> data)
    {
        // The byte order mark is only skipped at the start of the data
        if (typeof(T) == typeof(byte))
        {
            ReadOnlySpan<byte> bom = [0xEF, 0xBB, 0xBF];
            var bytes = unsafe(MemoryMarshal.Cast<T, byte>(data[_scanRowStart..]));
            if (bytes.Length < bom.Length && !_endOfData && bom.StartsWith(bytes))
                return false;

            if (bytes.StartsWith(bom))
            {
                _scanRowStart += 3;
            }
        }
        else if (data[_scanRowStart] == T.CreateTruncating((char)0xFEFF))
        {
            _scanRowStart++;
        }

        _scanPosition = _scanRowStart;
        _bomChecked = true;
        return true;
    }

    /// <summary>Detects the separator from the first record that is not skipped, from the saved detection state.</summary>
    /// <remarks>
    /// The comments and the empty lines that the scan would skip are consumed here. The positions are relative to the start of the line or of the record
    /// being read: they stay valid when the buffer moves, so each element is read once, whatever the size of the reads.
    /// </remarks>
    /// <returns><see langword="false"/> when more data is needed, or when there is no record before the end of the data.</returns>
    private bool TryDetectSeparator(ReadOnlySpan<T> data)
    {
        if (!TrySkipLinesBeforeFirstRecord(data))
            return false;

        var record = data[_scanRowStart..];
        var length = Math.Min(record.Length, MaxDetectionLength);
        var ended = false;
        while (_detectPosition < length)
        {
            var value = record[_detectPosition++];
            if (_detectState is DetectState.Quoted)
            {
                if (value == _quote)
                {
                    _detectState = DetectState.QuoteInQuoted;
                }

                continue;
            }

            if (_hasQuote && value == _quote)
            {
                // As in the scan: a quote opens a value at its start only, and continues the quoted value after another quote
                if (_detectState is not DetectState.Value)
                {
                    _detectState = DetectState.Quoted;
                }

                continue;
            }

            if (value == Cr || value == Lf)
            {
                ended = true;
                break;
            }

            var candidate = SeparatorCandidates.IndexOf(ToChar(value));
            if (candidate >= 0 && !(_hasComment && value == _comment))
            {
                _detectCounts[candidate]++;
                _detectState = DetectState.ValueStart;
            }
            else if (!(_trimOuter && _detectState is DetectState.ValueStart && value == Space))
            {
                _detectState = DetectState.Value;
            }
        }

        if (!ended && !_endOfData && record.Length < MaxDetectionLength)
            return false;

        // The quote and the comment characters are never counted, so they are never selected
        var separator = FallbackSeparator;
        var best = 0;
        for (var i = 0; i < SeparatorCandidates.Length; i++)
        {
            if (_detectCounts[i] > best)
            {
                best = _detectCounts[i];
                separator = SeparatorCandidates[i];
            }
        }

        SetSeparator(separator);
        _detectSeparator = false;
        return true;
    }

    private bool TrySkipLinesBeforeFirstRecord(ReadOnlySpan<T> data)
    {
        while (_detectState is DetectState.RecordStart or DetectState.Comment)
        {
            if (_scanRowStart >= data.Length)
                return false;

            var line = data[_scanRowStart..];
            if (_detectState is DetectState.RecordStart)
            {
                if (_hasComment && line[0] == _comment)
                {
                    _detectState = DetectState.Comment;
                }
                else if (!_skipEmptyLines || (line[0] != Cr && line[0] != Lf))
                {
                    _detectState = DetectState.ValueStart;
                    return true;
                }
            }

            var lineEnd = line.IndexOfAny(Cr, Lf);
            if (lineEnd < 0)
            {
                // The text of a comment is not kept: its length does not matter, whatever the size of the buffer. The state remains Comment until
                // its line terminator, or until the end of the data.
                _scanRowStart = data.Length;
                _scanPosition = _scanRowStart;
                return false;
            }

            var next = lineEnd + 1;
            if (line[lineEnd] == Cr)
            {
                if (next < line.Length)
                {
                    next += line[next] == Lf ? 1 : 0;
                }
                else if (!_endOfData)
                {
                    _scanRowStart += lineEnd;
                    _scanPosition = _scanRowStart;
                    return false;
                }
            }

            _scanRowStart += next;
            _scanPosition = _scanRowStart;
            _nextLineNumber++;
            _detectState = DetectState.RecordStart;
        }

        return true;
    }

    /// <summary>Scans the records of the buffer, from the saved scan state, until the batch is full or more data is needed.</summary>
    /// <remarks>
    /// The records go through <see cref="ScanRecords{TMode}"/>, a loop that only reads regular records, as long as it can. The others go through
    /// <see cref="ScanAny"/>, which reads any data, from their start. They are separate methods: the JIT keeps the state of each loop in registers.
    /// </remarks>
    private void ScanBatch(ReadOnlySpan<T> data)
    {
        if (_vectorSize == 0)
        {
            ScanAny(data, returnAfterRecord: false);
            return;
        }

        while (true)
        {
            // Only ScanAny skips the record whose error was thrown
            if (_scanState is ScanState.Start && !_scanSkipRow)
            {
                if (_vectorSize == 64 && !_trimOuter)
                {
                    if (CsvSimd.IsStorePositionsSupported)
                    {
                        ScanPlainRecords(data);
                    }
                    else if (CsvSimd.IsStorePositionsArm64Supported)
                    {
                        PlainScanStop stop;
                        while ((stop = ScanPlainRecordsArm64(data)) is PlainScanStop.PositionsFull)
                        {
                            Grow(_columnEnds, _columnEnds.Length + 1);
                        }

                        // ScanRecords would stop at the same record. It is not called, so that the JIT compiler optimizes it from the data that has quotes:
                        // after only the end of plain documents, it takes the code of the quotes for cold code, and the quoted values are read up to 25% slower.
                        if (stop is PlainScanStop.Other)
                        {
                            if (!ScanAny(data, returnAfterRecord: true))
                                return;

                            continue;
                        }
                    }
                }

                // Without a quote character, the trimmed values are only read differently, not scanned differently. When the separator or the quote is a
                // space, no space can be around a quoted value: the scan of the spaces would take the separators or the quotes for the runs of spaces
                // around the values, and the default scan reads the records as ScanAny does
                if (_trimOuter && _hasQuote && _separator != Space && _quote != Space)
                {
                    ScanRecords<TrimQuotesScanMode>(data);
                }
                else
                {
                    ScanRecords<DefaultScanMode>(data);
                }
            }

            if (!ScanAny(data, returnAfterRecord: true))
                return;
        }
    }

    /// <summary>Scans the records from the start of a record while they have no quote, with the compression of AVX-512 VBMI2.</summary>
    /// <remarks>
    /// <para>
    /// The positions of the separators and of the line terminators of a block are stored at once, whatever the number of records of the block: they are
    /// the ends of the columns, and the last element of a line terminator is the element before the next record (see <see cref="RowColumnEnds"/>). A
    /// record is then only the indexes of its first and of its last positions, which come from the number of bits before its line terminator.
    /// </para>
    /// <para>
    /// It stops at the start of a record: when the batch is full, at a comment, at a quote, near the end of the data, or when the record is too long or
    /// has too many columns.
    /// <see cref="ScanRecords{TMode}"/> then continues from there.
    /// </para>
    /// </remarks>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private void ScanPlainRecords(ReadOnlySpan<T> data)
    {
        const int BlockSize = 64;
        var end = data.Length;
        ref var dataRef = ref unsafe(MemoryMarshal.GetReference(data));
        var columnEnds = _columnEnds;
        var rowStart = _scanRowStart;
        if (_batchCount == MaxBatchRows || rowStart >= end || (_hasComment && unsafe(Unsafe.Add(ref dataRef, rowStart)) == _comment))
            return;

        if (columnEnds.Length == _columnTotal)
        {
            columnEnds = Grow(columnEnds, _columnTotal + 1);
        }

        var columnTotal = _columnTotal;
        var columnStart = columnTotal; // The index of the position of the element before the record: see RowColumnEnds
        columnEnds[columnTotal++] = rowStart - 1;
        var separator = Vector512.Create(_separatorByte);
        var quote = Vector512.Create(_quoteByte);
        var quoteFilter = _quoteFilter;
        var maxColumnCount = _maxColumnCount;
        var maxRowLength = _source is not null ? _maxRowLength : int.MaxValue;
        var hasComment = _hasComment;
        var rows = _rows;
        var batchCount = _batchCount;
        var lineNumber = _nextLineNumber;
        var blockStart = rowStart;
        var rowIsAscii = typeof(T) == typeof(byte);
        ulong carriageReturnCarry = 0; // The previous block ends with a carriage return
        while (end - blockStart >= BlockSize)
        {
            // CsvSimd.StorePositions writes up to 64 positions, by 16
            if (columnEnds.Length - columnTotal < BlockSize)
            {
                columnEnds = Grow(columnEnds, columnTotal + BlockSize);
            }

            var block = CsvSimd.LoadBlock512(ref unsafe(Unsafe.Add(ref dataRef, blockStart)));
            var blockIsAscii = typeof(T) == typeof(byte) && Vector512.LessThan(block, Vector512.Create((byte)0x80)) == Vector512<byte>.AllBitsSet;
            rowIsAscii &= blockIsAscii;

            var separators = Vector512.Equals(block, separator);
            var carriageReturns = Vector512.Equals(block, Vector512.Create((byte)'\r'));
            var lineFeeds = Vector512.Equals(block, Vector512.Create((byte)'\n'));
            var specials = separators | carriageReturns | lineFeeds;
            var specialMask = specials.ExtractMostSignificantBits();
            var quotes = Vector512.Equals(block, quote).ExtractMostSignificantBits() & quoteFilter;
            if ((specialMask | quotes) == 0)
            {
                // Inside a long value
                carriageReturnCarry = 0;
                blockStart += BlockSize;
                continue;
            }

            var lineTerminators = (carriageReturns | lineFeeds).ExtractMostSignificantBits();
            var count = BitOperations.PopCount(specialMask);
            Debug.Assert(columnEnds.Length - columnTotal >= BlockSize);
            CsvSimd.StorePositions(ref unsafe(Unsafe.Add(ref MemoryMarshal.GetArrayDataReference(columnEnds), columnTotal)), specials, count, blockStart);
            if ((lineTerminators | quotes) != 0)
            {
                // The records that end before the first quote. The line feed after a carriage return ends the same line.
                var carriageReturnMask = carriageReturns.ExtractMostSignificantBits();
                var rowEnds = lineTerminators & ~(((carriageReturnMask << 1) | carriageReturnCarry) & lineFeeds.ExtractMostSignificantBits());
                carriageReturnCarry = carriageReturnMask >> (BlockSize - 1);
                rowEnds &= (quotes - 1) & ~quotes;
                var unusedStart = -1; // The first position that no record uses, when the last lines are empty and skipped
                while (rowEnds != 0)
                {
                    var bit = BitOperations.TrailingZeroCount(rowEnds);
                    rowEnds &= rowEnds - 1;
                    var index = blockStart + bit;
                    var rowEnd = index + 1;
                    var isPair = 0;
                    if (unsafe(Unsafe.Add(ref dataRef, index)) == Cr)
                    {
                        // The general path knows whether a line feed follows a carriage return at the end of the buffer
                        if (rowEnd == end)
                            goto Restart;

                        if (unsafe(Unsafe.Add(ref dataRef, rowEnd)) == Lf)
                        {
                            rowEnd++;
                            isPair = 1;
                        }
                    }

                    var length = index - rowStart;
                    if (length > maxRowLength)
                        goto Restart;

                    // The position of the line terminator is the end of the last column, and its last element is before the next record
                    var endIndex = columnTotal + BitOperations.PopCount(specialMask & ((1UL << bit) - 1));
                    var columnCount = endIndex - columnStart;
                    if (columnCount > maxColumnCount)
                        goto Restart;

                    if (length == 0 && columnCount == 1)
                    {
                        columnCount = 0;
                    }

                    if (columnCount > 0 || !_skipEmptyLines)
                    {
                        rows[++batchCount] = new RowEntry(rowStart, length, columnStart, columnCount, lineNumber, isNotPlain: false, rowIsAscii, firstComplexQuoteColumn: int.MaxValue);
                        unusedStart = -1;
                    }
                    else if (unusedStart < 0)
                    {
                        // The position before the line can be the end of the previous record
                        unusedStart = columnStart + 1;
                    }

                    lineNumber++;
                    rowStart = rowEnd;
                    columnStart = endIndex + isPair;
                    rowIsAscii = blockIsAscii;
                    if (batchCount == MaxBatchRows || rowStart >= end || (hasComment && unsafe(Unsafe.Add(ref dataRef, rowStart)) == _comment))
                        goto Restart;
                }

                if (quotes != 0)
                    goto Restart;

                // The empty lines at the end of the block do not make the array grow. When the line feed of a pair starts the next block, its position is
                // written there, at the start of the next record.
                if (unusedStart >= 0)
                {
                    var pending = Math.Max(columnTotal + count - columnStart, 0);
                    Array.Copy(columnEnds, columnStart, columnEnds, unusedStart, pending);
                    columnStart = unusedStart;
                    columnTotal = unusedStart + pending;
                    blockStart += BlockSize;
                    continue;
                }
            }
            else
            {
                carriageReturnCarry = 0;
            }

            columnTotal += count;
            if (columnTotal - columnStart > maxColumnCount)
                goto Restart;

            blockStart += BlockSize;
        }

    // The next scan writes the position of the element before the next record. It is not always the end of the last record: comments can be between them.
    Restart:
        if (batchCount > 0 && rows[batchCount].ColumnStart + rows[batchCount].ColumnCount == columnStart)
        {
            columnStart++;
        }

        _columnEnds = columnEnds;
        _columnTotal = columnStart;
        _batchCount = batchCount;
        _nextLineNumber = lineNumber;
        _scanRowStart = rowStart;
        _scanPosition = rowStart;
    }

    /// <summary>Scans the records from the start of a record while they have no quote, as <see cref="ScanPlainRecords"/> does, on Arm64.</summary>
    /// <remarks>
    /// The positions come from the masks of the block, which are computed one block ahead, instead of from the comparisons. The line feed of a CR+LF is
    /// found when the carriage return is read, so that there is no mask for each of them. The caller goes on from the record it stops at.
    /// </remarks>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private PlainScanStop ScanPlainRecordsArm64(ReadOnlySpan<T> data)
    {
        const int BlockSize = 64;
        var end = data.Length;
        ref var dataRef = ref unsafe(MemoryMarshal.GetReference(data));
        var columnEnds = _columnEnds;
        var rowStart = _scanRowStart;
        var columnTotal = _columnTotal;
        if (_batchCount == MaxBatchRows || end - rowStart < BlockSize || (_hasComment && unsafe(Unsafe.Add(ref dataRef, rowStart)) == _comment))
            return PlainScanStop.Other;

        if (columnEnds.Length == columnTotal)
            return PlainScanStop.PositionsFull;

        var stop = PlainScanStop.Other;
        var columnStart = columnTotal; // The index of the position of the element before the record: see RowColumnEnds
        columnEnds[columnTotal++] = rowStart - 1;
        var maxRowLength = _source is not null ? _maxRowLength : int.MaxValue;
        var rows = _rows;
        var batchCount = _batchCount;
        var lineNumber = _nextLineNumber;
        var blockStart = rowStart;
        var rowIsAscii = typeof(T) == typeof(byte);
        ulong pairedLineFeed = 0; // The block starts with the line feed of a carriage return that ends the previous block
        GetPlainMasks(ref dataRef, blockStart, out var nextPositions, out var nextLineTerminators, out var nextQuotes, out var nextIsAscii);
        do
        {
            // CsvSimd.StorePositions writes up to 64 positions. The caller grows the array: without a call in the loop, its locals stay in registers.
            if (columnEnds.Length - columnTotal < BlockSize)
            {
                stop = PlainScanStop.PositionsFull;
                break;
            }

            // The masks of the next block are computed now: getting a mask from vectors takes many cycles on Arm64, and a mispredicted branch would wait for them
            var positions = nextPositions;
            var rowEnds = nextLineTerminators;
            var quotes = nextQuotes;
            var blockIsAscii = nextIsAscii;
            if (end - blockStart >= 2 * BlockSize)
            {
                GetPlainMasks(ref dataRef, blockStart + BlockSize, out nextPositions, out nextLineTerminators, out nextQuotes, out nextIsAscii);
            }

            rowIsAscii &= blockIsAscii;
            if ((positions | quotes) == 0)
            {
                // Inside a long value
                blockStart += BlockSize;
                continue;
            }

            var count = CsvSimd.StorePositionsArm64(ref unsafe(Unsafe.Add(ref MemoryMarshal.GetArrayDataReference(columnEnds), columnTotal)), positions, blockStart);
            if ((rowEnds | quotes) != 0)
            {
                // The records that end before the first quote. The line feed after a carriage return ends the same line.
                rowEnds &= ~pairedLineFeed & (quotes - 1) & ~quotes;
                pairedLineFeed = 0;
                var unusedStart = -1; // The first position that no record uses, when the last lines are empty and skipped
                while (rowEnds != 0)
                {
                    var bit = BitOperations.TrailingZeroCount(rowEnds);
                    rowEnds &= rowEnds - 1;
                    var index = blockStart + bit;
                    var rowEnd = index + 1;
                    var isPair = 0;
                    if (unsafe(Unsafe.Add(ref dataRef, index)) == Cr)
                    {
                        // The general path knows whether a line feed follows a carriage return at the end of the buffer
                        if (rowEnd == end)
                            goto Restart;

                        if (unsafe(Unsafe.Add(ref dataRef, rowEnd)) == Lf)
                        {
                            rowEnd++;
                            isPair = 1;
                            rowEnds &= ~(2UL << bit);
                            pairedLineFeed = bit == BlockSize - 1 ? 1UL : 0;
                        }
                    }

                    var length = index - rowStart;
                    if (length > maxRowLength)
                        goto Restart;

                    // The position of the line terminator is the end of the last column, and its last element is before the next record
                    var endIndex = columnTotal + BitOperations.PopCount(positions & ((1UL << bit) - 1));
                    var columnCount = endIndex - columnStart;
                    if (columnCount > _maxColumnCount)
                        goto Restart;

                    if (length == 0 && columnCount == 1)
                    {
                        columnCount = 0;
                    }

                    if (columnCount > 0 || !_skipEmptyLines)
                    {
                        rows[++batchCount] = new RowEntry(rowStart, length, columnStart, columnCount, lineNumber, isNotPlain: false, rowIsAscii, firstComplexQuoteColumn: int.MaxValue);
                        unusedStart = -1;
                    }
                    else if (unusedStart < 0)
                    {
                        // The position before the line can be the end of the previous record
                        unusedStart = columnStart + 1;
                    }

                    lineNumber++;
                    rowStart = rowEnd;
                    columnStart = endIndex + isPair;
                    rowIsAscii = blockIsAscii;
                    if (batchCount == MaxBatchRows || rowStart >= end || (_hasComment && unsafe(Unsafe.Add(ref dataRef, rowStart)) == _comment))
                        goto Restart;
                }

                if (quotes != 0)
                {
                    stop = PlainScanStop.Quote;
                    goto Restart;
                }

                // The empty lines at the end of the block do not make the array grow. When the line feed of a pair starts the next block, its position is
                // written there, at the start of the next record.
                if (unusedStart >= 0)
                {
                    var pending = Math.Max(columnTotal + count - columnStart, 0);
                    for (var i = 0; i < pending; i++)
                    {
                        columnEnds[unusedStart + i] = columnEnds[columnStart + i];
                    }

                    columnStart = unusedStart;
                    columnTotal = unusedStart + pending;
                    blockStart += BlockSize;
                    continue;
                }
            }

            columnTotal += count;
            if (columnTotal - columnStart > _maxColumnCount)
                goto Restart;

            blockStart += BlockSize;
        }
        while (end - blockStart >= BlockSize);

    // The next scan writes the position of the element before the next record. It is not always the end of the last record: comments can be between them.
    Restart:
        if (batchCount > 0 && rows[batchCount].ColumnStart + rows[batchCount].ColumnCount == columnStart)
        {
            columnStart++;
        }

        _columnTotal = columnStart;
        _batchCount = batchCount;
        _nextLineNumber = lineNumber;
        _scanRowStart = rowStart;
        _scanPosition = rowStart;
        return stop;
    }

    // The masks of the block of ScanPlainRecordsArm64 at an index: the separators and the line terminators, the line terminators, and the quotes
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void GetPlainMasks(ref T dataRef, int blockStart, out ulong positions, out ulong lineTerminators, out ulong quotes, out bool isAscii)
    {
        ref var block = ref unsafe(Unsafe.Add(ref dataRef, blockStart));
        CsvSimd.GetMasks(ref block, 64, _separatorByte, _quoteByte, out var separators, out quotes, out var specials);
        quotes &= _quoteFilter;
        positions = specials & ~quotes;
        lineTerminators = positions & ~separators;
        isAscii = typeof(T) == typeof(byte) && CsvSimd.IsAscii(ref unsafe(Unsafe.As<T, byte>(ref block)), 64);
    }

    /// <summary>Scans the records from the start of a record while they are regular, with the masks of the blocks of the vector size.</summary>
    /// <remarks>
    /// <para>
    /// The quotes of a block are resolved from its masks: the elements after an odd number of quotes, counted from the start of the quoted value the
    /// block may start in, are the elements of the quoted values, with their opening quote and without their closing quote (see
    /// <see cref="CsvSimd.PrefixXor"/>). The block is regular when <see cref="ScanAny"/> would read it the same way: each quote that is not escaped
    /// opens a value, or closes it before a separator, a line terminator or the quote it escapes. Then, only the separators and the line terminators
    /// outside the quoted values, and the first escaped quote of each record, are read. The line terminators in the quoted values are only counted.
    /// </para>
    /// <para>
    /// It stops at the start of a record: when the batch is full, at a comment, or when a block of the record is not regular, does not fit in the
    /// data, or makes the record too long or with too many columns. Then, <see cref="ScanAny"/> scans the record from its start, and reports its errors.
    /// When the values are trimmed (<see cref="CsvTrimOptions.Outer"/>), spaces can also be before an opening quote, and between a closing quote and the
    /// next separator or line terminator.
    /// </para>
    /// </remarks>
    private void ScanRecords<TMode>(ReadOnlySpan<T> data)
        where TMode : struct, IScanMode
    {
        var end = data.Length;
        ref var dataRef = ref unsafe(MemoryMarshal.GetReference(data));
        var columnEnds = _columnEnds;
        var columnTotal = _columnTotal;
        var rowStart = _scanRowStart;
        if (_batchCount == MaxBatchRows || rowStart >= end || (_hasComment && unsafe(Unsafe.Add(ref dataRef, rowStart)) == _comment))
            return;

        if (columnEnds.Length == columnTotal)
        {
            columnEnds = Grow(columnEnds, columnTotal + 1);
        }

        // Each record starts with the end of a virtual column before it, so the start of a value is the end of the previous one plus one
        var columnStart = columnTotal;
        columnEnds[columnTotal++] = rowStart - 1;
        _scanRowHasQuote = false;
        _scanFirstComplexQuoteColumn = int.MaxValue;
        _scanOpeningQuotes = 0;
        _scanQuotedTerminators = 0;
        _scanLineTerminators = 0;
        _scanRowIsAscii = typeof(T) == typeof(byte);

        // Only the locals used for each separator are in the loop: the state of the records and of the blocks is in fields, or in a few bits
        ulong events = 0; // The separators and the line terminators outside the quoted values, and the escaped quotes that matter, not read yet
        ulong separators = 0;
        var blockStart = rowStart;
        var nextBlock = rowStart;
        var carry = CarryValueStart; // The state at the end of the previous block (see the constants); the first block starts a record
        ulong pendingSeparators = 0;
        ulong pendingQuotes = 0;
        ulong pendingSpecials = 0;
        var pendingBase = -1;
        var storePositions = CsvSimd.IsStorePositionsSupported && _vectorSize == 64;
        var trimQuotes = TMode.TrimQuotes;
        while (true)
        {
            if (events == 0)
            {
                // The opening quotes and the quoted line terminators left in the block are in the record
                _scanRowHasQuote |= _scanOpeningQuotes != 0;
                if (_scanQuotedTerminators != 0)
                {
                    _scanLineTerminators += BitOperations.PopCount(_scanQuotedTerminators);
                    _scanQuotedTerminators = 0;
                }

                blockStart = nextBlock;
                var vectorSize = _vectorSize;
                if (end - blockStart < vectorSize || columnTotal - columnStart > _maxColumnCount)
                    goto Restart;

                // Each element of the block adds at most two column ends: a separator adds one, a line terminator ends a record and starts the next one.
                // CsvSimd.StorePositions writes up to 64 values after the last column end.
                if (columnEnds.Length - columnTotal < (2 * vectorSize) + StorePositionsMargin)
                {
                    columnEnds = Grow(columnEnds, columnTotal + (2 * vectorSize) + StorePositionsMargin);
                }

                ulong blockSeparators;
                ulong quotes;
                ulong specials;
                if (pendingBase == blockStart)
                {
                    blockSeparators = pendingSeparators;
                    quotes = pendingQuotes;
                    specials = pendingSpecials;
                }
                else
                {
                    CsvSimd.GetMasks(ref unsafe(Unsafe.Add(ref dataRef, blockStart)), vectorSize, _separatorByte, _quoteByte, out blockSeparators, out quotes, out specials);
                }

                // A record with a byte from 0x80, or that shares a block with one, is not marked: its values are validated when they become strings
                if (typeof(T) == typeof(byte))
                {
                    _scanBlockIsAscii = CsvSimd.IsAscii(ref unsafe(Unsafe.As<T, byte>(ref Unsafe.Add(ref dataRef, blockStart))), vectorSize);
                    _scanRowIsAscii &= _scanBlockIsAscii;
                }

                nextBlock = blockStart + vectorSize;

                // The masks of the next block are computed now: when the end of this block is mispredicted, they are not on the critical path
                if (end - nextBlock >= vectorSize)
                {
                    CsvSimd.GetMasks(ref unsafe(Unsafe.Add(ref dataRef, nextBlock)), vectorSize, _separatorByte, _quoteByte, out pendingSeparators, out pendingQuotes, out pendingSpecials);
                    pendingBase = nextBlock;
                }
                else
                {
                    pendingBase = -1;
                }

                var lastBit = vectorSize - 1;
                if (((quotes & _quoteFilter) | (carry & CarryQuoted)) == 0 && !trimQuotes)
                {
                    // A closing quote at the end of the previous block is followed by a separator or a line terminator
                    if ((carry & CarryClosingQuote & ~specials) != 0)
                        goto Restart;

                    events = specials;
                    separators = blockSeparators;
                    _scanOpeningQuotes = 0;
                    carry = ((specials >> lastBit) & 1) << 1;
                }
                else if (quotes == 0 && (carry & CarryQuoted) != 0)
                {
                    // The block is in a quoted value: the state at its end is the same, and only its line terminators matter
                    var quotedTerminators = specials & ~blockSeparators;
                    if (quotedTerminators != 0)
                    {
                        _scanQuotedTerminators = RemoveLineFeedsAfterCarriageReturn(ref dataRef, blockStart, quotedTerminators);
                    }

                    _scanOpeningQuotes = 0;
                }
                else
                {
                    var quoted = CsvSimd.PrefixXor(quotes) ^ (0UL - ((carry >> 2) & 1));
                    var opening = quotes & quoted;
                    var closing = quotes & ~quoted;
                    var delimiters = specials & ~quotes & ~quoted;
                    var afterClosing = (closing << 1) | (carry & CarryClosingQuote);
                    var escaped = opening & afterClosing;
                    var valueStarts = (delimiters << 1) | ((carry >> 1) & 1);
                    var blockMask = ulong.MaxValue >> (64 - vectorSize);
                    var quotedTerminators = specials & ~blockSeparators & ~quotes & quoted;
                    if (!trimQuotes)
                    {
                        var unexpected = (afterClosing & ~specials & blockMask) // A closing quote followed by another character
                            | (opening & ~escaped & ~valueStarts); // A quote that is not at the start of a value
                        if (unexpected != 0)
                            goto Restart;

                        carry = ((closing >> lastBit) & 1) | (((delimiters >> lastBit) & 1) << 1) | (((quoted >> lastBit) & 1) << 2);
                    }
                    else
                    {
                        // The spaces before an opening quote and after a closing quote are around the quoted value (see CsvTrimOptions.Outer). Adding the
                        // start of a run of spaces to the mask of the spaces carries the bit to the first other element, and clears the bits of the run.
                        // The leading runs start at the start of the values, the trailing runs after the closing quotes. A run can continue in the next block.
                        var spaces = CsvSimd.GetSpaces(ref unsafe(Unsafe.Add(ref dataRef, blockStart)), vectorSize) & ~quoted;
                        var leadingSum = valueStarts + spaces;
                        var leading = spaces & ~leadingSum;
                        var trailingSum = (afterClosing & spaces) + ((carry & CarryTrailingSpaces) >> 3) + spaces;
                        var trailing = spaces & ~trailingSum;
                        var unexpected = (afterClosing & ~specials & ~spaces & blockMask) // A closing quote followed by another character than a space
                            | (trailingSum & ~spaces & ~delimiters & blockMask) // Spaces after a closing quote followed by another character than a separator or a line terminator
                            | (opening & ~escaped & ~(leadingSum & ~spaces)); // A quote that is not at the start of a value, after its spaces
                        if (unexpected != 0)
                            goto Restart;

                        // ScanAny reports the column of a space after a closing quote as not only quoted (see SetComplexQuote), but the quoted values of
                        // the records are not read from the scan when they are trimmed (see GetValue): the spaces are not events, which would interleave with
                        // the separators
                        carry = ((closing >> lastBit) & 1) | ((((delimiters | leading) >> lastBit) & 1) << 1) | (((quoted >> lastBit) & 1) << 2) | (((trailing >> lastBit) & 1) << 3);
                    }

                    separators = blockSeparators & ~quoted;
                    events = delimiters | escaped;
                    _scanOpeningQuotes = opening;
                    if (escaped != 0 && _scanFirstComplexQuoteColumn != int.MaxValue)
                    {
                        events = RemoveEscapedQuotesOfRecord(events, separators, opening);
                    }

                    if (quotedTerminators != 0)
                    {
                        _scanQuotedTerminators = RemoveLineFeedsAfterCarriageReturn(ref dataRef, blockStart, quotedTerminators);
                    }
                }

                continue;
            }

            // The separators before the next other event are stored at once: most blocks of most data only have separators, and the others have a
            // line terminator. The loop below then reads the other events without a mispredicted branch to tell them from the separators. A single
            // separator, as in the blocks of long values, costs less in the loop.
            if (storePositions)
            {
                var others = events & ~separators;
                var leadingSeparators = events & (others - 1) & ~others;
                if ((leadingSeparators & (leadingSeparators - 1)) != 0)
                {
                    Debug.Assert(columnEnds.Length - columnTotal >= 64);
                    CsvSimd.StorePositions(ref unsafe(Unsafe.Add(ref MemoryMarshal.GetArrayDataReference(columnEnds), columnTotal)), leadingSeparators, blockStart);
                    columnTotal += BitOperations.PopCount(leadingSeparators);
                    events ^= leadingSeparators;
                    if (events == 0)
                        continue;
                }
            }

            var bit = BitOperations.TrailingZeroCount(events);
            events &= events - 1;
            if (((separators >> bit) & 1) != 0)
            {
                // The capacity was ensured for the block: without the bounds check, a separator takes 2 instructions fewer on Arm64
                Debug.Assert(columnTotal < columnEnds.Length);
                unsafe { Unsafe.Add(ref MemoryMarshal.GetArrayDataReference(columnEnds), columnTotal++) = blockStart + bit; }
                continue;
            }

            // The other characters are line terminators, and the escaped quotes of the quoted values
            var index = blockStart + bit;
            var value = unsafe(Unsafe.Add(ref dataRef, index));
            var rowEnd = index + 1;
            if (value != Lf)
            {
                // An escaped quote: the value of the column is unescaped when it is read. The next ones of the record are in this column or after it.
                if (value != Cr)
                {
                    _scanFirstComplexQuoteColumn = Math.Min(_scanFirstComplexQuoteColumn, columnTotal - columnStart - 1);
                    events = RemoveEscapedQuotesOfRecord(events, separators, _scanOpeningQuotes);
                    continue;
                }

                // The general path knows whether a line feed follows a carriage return at the end of the buffer
                if (rowEnd == end)
                    goto Restart;

                if (unsafe(Unsafe.Add(ref dataRef, rowEnd)) == Lf)
                {
                    rowEnd++;

                    // The line feed is consumed with the carriage return: it is in this block or starts the next one
                    if (bit < _vectorSize - 1)
                    {
                        events &= ~(2UL << bit);
                    }
                    else
                    {
                        nextBlock = rowEnd;
                    }
                }
            }

            var length = index - rowStart;
            if (_source is not null && length > _maxRowLength)
                goto Restart;

            if (length > 0 || columnTotal > columnStart + 1)
            {
                columnEnds[columnTotal++] = index;
            }

            // The opening quotes up to the line terminator are in the record
            var hasQuote = _scanRowHasQuote;
            var openingQuotes = _scanOpeningQuotes;
            if (openingQuotes != 0)
            {
                var recordElements = (2UL << bit) - 1;
                hasQuote |= (openingQuotes & recordElements) != 0;
                _scanOpeningQuotes = openingQuotes & ~recordElements;
            }

            // The line terminators in the quoted values of the record
            var quotedLines = _scanLineTerminators;
            var quotedTerminatorsOfBlock = _scanQuotedTerminators;
            if (quotedTerminatorsOfBlock != 0)
            {
                var recordElements = (2UL << bit) - 1;
                quotedLines += BitOperations.PopCount(quotedTerminatorsOfBlock & recordElements);
                _scanQuotedTerminators = quotedTerminatorsOfBlock & ~recordElements;
            }

            var columnCount = columnTotal - columnStart - 1;
            if (columnCount > _maxColumnCount)
                goto Restart;

            if (!_skipEmptyLines || columnCount > 0)
            {
                _rows[++_batchCount] = new RowEntry(rowStart, length, columnStart, columnCount, _nextLineNumber, hasQuote || _trimOuter, _scanRowIsAscii, _scanFirstComplexQuoteColumn);
            }
            else
            {
                columnTotal = columnStart;
            }

            _nextLineNumber += quotedLines + 1;
            _scanLineTerminators = 0;
            rowStart = rowEnd;
            if (_batchCount == MaxBatchRows || rowStart >= end || (_hasComment && unsafe(Unsafe.Add(ref dataRef, rowStart)) == _comment))
                goto Save;

            columnStart = columnTotal;
            columnEnds[columnTotal++] = rowStart - 1;
            _scanRowHasQuote = false;
            _scanFirstComplexQuoteColumn = int.MaxValue;
            _scanRowIsAscii = _scanBlockIsAscii;
        }

    // The record is scanned again by ScanAny
    Restart:
        columnTotal = columnStart;

    Save:
        _columnEnds = columnEnds;
        _columnTotal = columnTotal;
        _scanRowStart = rowStart;
        _scanPosition = rowStart;
    }

    // Only the first escaped quote of a record matters (see RowEntry.FirstComplexQuoteColumn): once it is read, the events lose the other ones up to the
    // line terminator that ends the record. The quotes that are events are the escaped ones, and all of them are opening quotes for the masks.
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static ulong RemoveEscapedQuotesOfRecord(ulong events, ulong separators, ulong openingQuotes)
    {
        var lineTerminators = events & ~separators & ~openingQuotes;
        return events & ~(openingQuotes & (lineTerminators ^ (lineTerminators - 1)));
    }

    // Keeps one bit for each line of the quoted values: a carriage return and the line feed that follows it end one line. The element before a line
    // terminator of a quoted value is in the same record: it is an element of the value, or its opening quote.
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static ulong RemoveLineFeedsAfterCarriageReturn(ref T dataRef, int blockStart, ulong lineTerminators)
    {
        var candidates = lineTerminators & ((lineTerminators << 1) | 1);
        while (candidates != 0)
        {
            var bit = BitOperations.TrailingZeroCount(candidates);
            candidates &= candidates - 1;
            var index = blockStart + bit;
            if (unsafe(Unsafe.Add(ref dataRef, index)) == Lf && unsafe(Unsafe.Add(ref dataRef, index - 1)) == Cr)
            {
                lineTerminators &= ~(1UL << bit);
            }
        }

        return lineTerminators;
    }

    /// <summary>Scans any record, from the saved scan state, until the batch is full or more data is needed.</summary>
    /// <param name="data">The data.</param>
    /// <param name="returnAfterRecord">Whether to stop at the start of a record after a record, for <see cref="ScanRecords{TMode}"/>.</param>
    /// <returns><see langword="true"/> when it stopped at the start of a record because of <paramref name="returnAfterRecord"/>.</returns>
    /// <remarks>
    /// The outer loop starts the records and skips the comment lines; the inner loop goes through the special characters of a record. Only the state
    /// used for every special character is in locals, so that the JIT keeps it in registers: the options, the line numbers and the batch, used once
    /// per record or less, are read from the fields. The SIMD masks are kept from one record to the next.
    /// </remarks>
    private bool ScanAny(ReadOnlySpan<T> data, bool returnAfterRecord)
    {
        var end = data.Length;
        ref var dataRef = ref unsafe(MemoryMarshal.GetReference(data));

        var state = _scanState;
        var firstRowStart = _scanRowStart;
        var result = false;
        var rowStart = _scanRowStart;
        var position = _scanPosition;
        var inQuote = _scanInQuote;
        var columnStart = _scanColumnStart;
        var columnEnds = _columnEnds;
        var columnTotal = _columnTotal;

        ulong mask = 0;
        ulong separators = 0;
        ulong blockSeparators = 0; // The separators of the block, including the ones cleared while in a quoted value
        var maskBase = 0;
        var nextBlock = position;
        ulong pendingMask = 0;
        ulong pendingSeparators = 0;
        var pendingBase = -1;
        while (true)
        {
            if (state is not ScanState.Scanning)
            {
                if (state is ScanState.Start)
                {
                    if (_batchCount == MaxBatchRows || rowStart >= end)
                    {
                        position = rowStart;
                        goto Save;
                    }

                    if (returnAfterRecord && rowStart != firstRowStart)
                    {
                        position = rowStart;
                        result = true;
                        goto Save;
                    }

                    position = rowStart;
                    if (_hasComment && unsafe(Unsafe.Add(ref dataRef, rowStart)) == _comment)
                    {
                        state = ScanState.Comment;

                        // The mask may report the characters of the comment, which are skipped: the next block starts after the comment
                        mask = 0;
                        nextBlock = 0;
                    }
                    else
                    {
                        state = ScanState.Scanning;
                        inQuote = false;
                        _scanLineTerminators = 0;
                        _scanRowHasQuote = false;
                        _scanFirstComplexQuoteColumn = int.MaxValue;
                        columnStart = columnTotal;

                        // Each record starts with the end of a virtual column before it, so the start of a value is the end of the previous one plus one
                        if (columnTotal == columnEnds.Length)
                        {
                            columnEnds = Grow(columnEnds, columnTotal + 1);
                        }

                        columnEnds[columnTotal++] = rowStart - 1;
                    }
                }

                if (state is ScanState.Comment)
                {
                    // When more data is needed, the text of the comment is not kept: its length does not matter, whatever the size of the buffer
                    var lineEnd = data[position..].IndexOfAny(Cr, Lf);
                    if (lineEnd < 0)
                    {
                        if (!_endOfData)
                        {
                            rowStart = end;
                            position = end;
                            goto Save;
                        }

                        lineEnd = end;
                    }
                    else
                    {
                        lineEnd += position;
                        if (data[lineEnd] == Lf)
                        {
                            lineEnd++;
                        }
                        else if (lineEnd + 1 < end)
                        {
                            lineEnd += data[lineEnd + 1] == Lf ? 2 : 1;
                        }
                        else if (_endOfData)
                        {
                            lineEnd++;
                        }
                        else
                        {
                            rowStart = lineEnd;
                            position = lineEnd;
                            goto Save;
                        }

                        _nextLineNumber++;
                    }

                    rowStart = lineEnd;
                    state = ScanState.Start;
                    continue;
                }
            }

            // Scan the record until its line terminator
            int contentEnd;
            int rowEnd;
            while (true)
            {
                int index;
                if (mask != 0)
                {
                    var bit = BitOperations.TrailingZeroCount(mask);
                    mask &= mask - 1;
                    index = maskBase + bit;

                    // Most special characters are separators: the mask says it without reading the data, and the capacity was ensured for the block.
                    // A separator is never before the position: the position only skips quotes, line feeds and comments, and a comment clears the mask.
                    // The separator bits are cleared while in a quoted value.
                    if (((separators >> bit) & 1) != 0)
                    {
                        Debug.Assert(columnTotal < columnEnds.Length);
                        unsafe { Unsafe.Add(ref MemoryMarshal.GetArrayDataReference(columnEnds), columnTotal++) = index; }
                        continue;
                    }

                    if (index < position)
                        continue;
                }
                else
                {
                    // Checked before each block, which bounds the columns stored, and before each error is reported
                    if (columnTotal - columnStart > _maxColumnCount)
                        goto TooManyColumns;

                    var blockStart = Math.Max(position, nextBlock);
                    var vectorSize = _vectorSize;
                    if (vectorSize != 0 && end - blockStart >= vectorSize)
                    {
                        // Each element of the block adds at most two column ends: a separator adds one, a line terminator ends a record and starts the next one
                        if (columnEnds.Length - columnTotal < 2 * vectorSize)
                        {
                            columnEnds = Grow(columnEnds, columnTotal + (2 * vectorSize));
                        }

                        if (pendingBase == blockStart)
                        {
                            mask = pendingMask;
                            separators = pendingSeparators;
                        }
                        else
                        {
                            CsvSimd.GetMasks(ref unsafe(Unsafe.Add(ref dataRef, blockStart)), vectorSize, _separatorByte, _quoteByte, out separators, out _, out mask);
                        }

                        maskBase = blockStart;
                        nextBlock = blockStart + vectorSize;

                        // The masks of the next block are computed now: when the end of this block is mispredicted, they are not on the critical path
                        if (end - nextBlock >= vectorSize)
                        {
                            CsvSimd.GetMasks(ref unsafe(Unsafe.Add(ref dataRef, nextBlock)), vectorSize, _separatorByte, _quoteByte, out pendingSeparators, out _, out pendingMask);
                            pendingBase = nextBlock;
                        }
                        else
                        {
                            pendingBase = -1;
                        }

                        // Inside a quoted value, the separators are part of the value: they go through the general path, which checks the state
                        blockSeparators = separators;
                        if (inQuote)
                        {
                            separators = 0;
                        }

                        continue;
                    }

                    var relativeIndex = blockStart < end ? data[blockStart..].IndexOfAny(_specialValues) : -1;
                    if (relativeIndex < 0)
                    {
                        if (!_endOfData)
                        {
                            position = end;
                            goto Save;
                        }

                        if (inQuote)
                        {
                            SetComplexQuote(columnTotal - columnStart - 1);
                        }

                        if (inQuote && _strict)
                        {
                            if (_batchCount > 0)
                                goto RestartRow;

                            ReportScanError(CsvBadDataKind.UnterminatedQuotedValue, "A quoted value is not closed before the end of the data.", rowStart, columnTotal - columnStart - 1);
                        }

                        contentEnd = end;
                        rowEnd = end;
                        break;
                    }

                    index = blockStart + relativeIndex;
                    nextBlock = index + 1;
                    if (columnEnds.Length == columnTotal)
                    {
                        columnEnds = Grow(columnEnds, columnTotal + 1);
                    }
                }

                var value = unsafe(Unsafe.Add(ref dataRef, index));
                if (inQuote)
                {
                    if (value == _quote)
                    {
                        if (index + 1 < end)
                        {
                            var next = unsafe(Unsafe.Add(ref dataRef, index + 1));
                            if (next == _quote)
                            {
                                SetComplexQuote(columnTotal - columnStart - 1);
                                position = index + 2;
                                continue;
                            }

                            if (next != _separator && next != Cr && next != Lf)
                            {
                                SetComplexQuote(columnTotal - columnStart - 1);
                                if (_strict && !(_trimOuter && next == Space))
                                {
                                    if (_batchCount > 0)
                                        goto RestartRow;

                                    if (columnTotal - columnStart > _maxColumnCount)
                                        goto TooManyColumns;

                                    ReportScanError(CsvBadDataKind.CharactersAfterClosingQuote, "A quoted value is followed by characters that are not a separator.", rowStart, columnTotal - columnStart - 1);
                                }
                            }

                            // The separators after the closing quote take the fast path again. The bits before it are already out of the mask.
                            inQuote = false;
                            separators = blockSeparators;
                            position = index + 1;
                            continue;
                        }

                        if (_endOfData)
                        {
                            inQuote = false;
                            separators = blockSeparators;
                            position = index + 1;
                            continue;
                        }

                        position = index;
                        goto Save;
                    }

                    if (value == Lf)
                    {
                        _scanLineTerminators++;
                        position = index + 1;
                        continue;
                    }

                    if (value == Cr)
                    {
                        if (index + 1 < end)
                        {
                            position = unsafe(Unsafe.Add(ref dataRef, index + 1)) == Lf ? index + 2 : index + 1;
                            _scanLineTerminators++;
                            continue;
                        }

                        if (_endOfData)
                        {
                            _scanLineTerminators++;
                            position = index + 1;
                            continue;
                        }

                        position = index;
                        goto Save;
                    }

                    position = index + 1;
                    continue;
                }

                if (value == Lf)
                {
                    contentEnd = index;
                    rowEnd = index + 1;
                    break;
                }

                if (value == _separator)
                {
                    columnEnds[columnTotal++] = index;
                    position = index + 1;
                    continue;
                }

                if (value == Cr)
                {
                    if (index + 1 < end)
                    {
                        contentEnd = index;
                        if (unsafe(Unsafe.Add(ref dataRef, index + 1)) == Lf)
                        {
                            rowEnd = index + 2;

                            // The line feed is consumed with the carriage return: its bit is removed so that the loop does not go through it
                            var offset = index + 1 - maskBase;
                            if ((uint)offset < 64)
                            {
                                mask &= ~(1UL << offset);
                            }
                        }
                        else
                        {
                            rowEnd = index + 1;
                        }

                        break;
                    }

                    if (_endOfData)
                    {
                        contentEnd = index;
                        rowEnd = index + 1;
                        break;
                    }

                    position = index;
                    goto Save;
                }

                // A quote character: it opens a quoted value at the start of a value
                if (_hasQuote && value == _quote)
                {
                    _scanRowHasQuote = true;
                    var fieldStart = columnEnds[columnTotal - 1] + 1;
                    if (index == fieldStart || (_trimOuter && IsSpaces(data[fieldStart..index])))
                    {
                        inQuote = true;
                        separators = 0;
                    }
                    else
                    {
                        SetComplexQuote(columnTotal - columnStart - 1);
                        if (_strict)
                        {
                            if (_batchCount > 0)
                                goto RestartRow;

                            if (columnTotal - columnStart > _maxColumnCount)
                                goto TooManyColumns;

                            ReportScanError(CsvBadDataKind.QuoteInUnquotedValue, "A value that is not quoted contains a quote character.", rowStart, columnTotal - columnStart - 1);
                        }
                    }
                }

                position = index + 1;
            }

            // The record is complete: it has a line terminator unless it ends at the end of the data
            var length = contentEnd - rowStart;
            if (_source is not null && length > _maxRowLength)
            {
                if (_batchCount > 0)
                    goto RestartRow;

                throw CreateLimitException($"The record is longer than the maximum row length ({_maxRowLength.ToString(CultureInfo.InvariantCulture)}).", rowStart);
            }

            if (length > 0 || columnTotal > columnStart + 1)
            {
                if (columnEnds.Length == columnTotal)
                {
                    columnEnds = Grow(columnEnds, columnTotal + 1);
                }

                columnEnds[columnTotal++] = contentEnd;
            }

            var columnCount = columnTotal - columnStart - 1;
            if (columnCount > _maxColumnCount)
                goto TooManyColumns;

            if (_scanSkipRow)
            {
                SkipScannedRow();
                columnTotal = columnStart;
            }
            else if (!_skipEmptyLines || columnCount > 0)
            {
                _rows[++_batchCount] = new RowEntry(rowStart, length, columnStart, columnCount, _nextLineNumber, _scanRowHasQuote || _trimOuter, isAscii: false, _scanFirstComplexQuoteColumn);
            }
            else
            {
                columnTotal = columnStart;
            }

            _nextLineNumber += _scanLineTerminators + (rowEnd > contentEnd ? 1 : 0);
            rowStart = rowEnd;
            position = rowEnd;
            state = ScanState.Start;
        }

    TooManyColumns:
        if (_batchCount == 0)
        {
            throw CreateLimitException($"The record has more columns than the maximum column count ({_maxColumnCount.ToString(CultureInfo.InvariantCulture)}).", rowStart);
        }

    // An error in a record that follows records of the batch is reported when the record is read: the scan stops before it, and restarts from it
    RestartRow:
        columnTotal = columnStart;
        state = ScanState.Start;
        position = rowStart;

    Save:
        _scanState = state;
        _scanRowStart = rowStart;
        _scanPosition = position;
        _scanInQuote = inQuote;
        _scanColumnStart = columnStart;
        _columnEnds = columnEnds;
        _columnTotal = columnTotal;
        return result;
    }

    // Creating SearchValues is costly compared to reading a short file: the instances are shared by the readers with the same separator and quote
    private static SearchValues<T> GetSpecialValues(char separator, char quote)
    {
        var key = (separator << 16) | quote;
        if (SpecialValuesCache.TryGetValue(key, out var result))
            return result;

        Span<char> chars = ['\r', '\n', separator, quote];
        if (typeof(T) == typeof(char))
        {
            result = (SearchValues<T>)(object)SearchValues.Create(chars);
        }
        else
        {
            Span<byte> bytes = [(byte)chars[0], (byte)chars[1], (byte)chars[2], (byte)chars[3]];
            result = (SearchValues<T>)(object)SearchValues.Create(bytes);
        }

        if (SpecialValuesCache.Count < 64)
        {
            SpecialValuesCache.TryAdd(key, result);
        }

        return result;
    }

    // Returns the new array instead of resizing a ref parameter: passing a local by reference would keep it out of the registers in the scan loop.
    // The field is updated too: the old array goes back to the pool, and a scan that throws does not save its locals, so the field must not keep it.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private int[] Grow(int[] array, int minimumLength)
    {
        var result = ArrayPool<int>.Shared.Rent(Math.Max(array.Length * 2, minimumLength));
        array.AsSpan().CopyTo(result);
        _columnEnds = result;
        ArrayPool<int>.Shared.Return(array);
        return result;
    }

    // A quote that does not only open or close a value, in the column of the record being scanned: see RowEntry.FirstComplexQuoteColumn
    private void SetComplexQuote(int column) => _scanFirstComplexQuoteColumn = Math.Min(_scanFirstComplexQuoteColumn, column);

    private static bool IsSpaces(ReadOnlySpan<T> value) => !value.ContainsAnyExcept(Space);

    private static char ToChar(T value) => (char)ushort.CreateTruncating(value);

    private void Fill()
    {
        if (!PrepareFill())
            return;

        var read = _source!.Read(_buffer.AsSpan(_dataEnd));
        CompleteFill(read);
    }

    private async ValueTask FillAsync(CancellationToken cancellationToken)
    {
        if (!PrepareFill())
            return;

        var read = await _source!.ReadAsync(_buffer.AsMemory(_dataEnd), cancellationToken).ConfigureAwait(false);
        CompleteFill(read);
    }

    private bool PrepareFill()
    {
        if (_source is null || _endOfData)
        {
            _endOfData = true;
            return false;
        }

        // Only called when every record of the batch is read: the data before the record being scanned is not needed anymore
        var buffer = _buffer!;
        var shift = _scanRowStart;
        var pending = _dataEnd - shift;
        if (IsPendingRecordTooLong(pending))
            throw CreateLimitException($"The record is longer than the maximum row length ({_maxRowLength.ToString(CultureInfo.InvariantCulture)}).", shift);

        if (_bufferLease is { } lease)
        {
            // Batches read records from the buffer: the data that is not read yet moves to a new buffer, and the last batch returns the old one
            var size = pending == buffer.Length ? Math.Max((int)Math.Min((long)buffer.Length * 2, Array.MaxLength), buffer.Length + 1) : buffer.Length;
            T[] newBuffer;
            if (_freeBufferLeases is { Count: > 0 } freeLeases)
            {
                var spare = freeLeases.Pop();
                if (spare.Array.Length >= size)
                {
                    newBuffer = spare.Array;
                    _spareBufferLease = spare;
                }
                else
                {
                    ArrayPool<T>.Shared.Return(spare.Array);
                    newBuffer = ArrayPool<T>.Shared.Rent(size);
                }
            }
            else
            {
                newBuffer = ArrayPool<T>.Shared.Rent(size);
            }

            buffer.AsSpan(shift, pending).CopyTo(newBuffer);
            MoveRecords(shift);
            _bufferLease = null;
            lease.Release();
            _buffer = newBuffer;
            _data = newBuffer;
            _array = newBuffer;
            _bufferOffset += shift;
            _dataEnd = pending;
            _scanRowStart = 0;
            _scanPosition -= shift;
            return true;
        }

        if (shift > 0)
        {
            buffer.AsSpan(shift, pending).CopyTo(buffer);
            MoveRecords(shift);
            _bufferOffset += shift;
            _dataEnd = pending;
            _scanRowStart = 0;
            _scanPosition -= shift;
        }

        if (_dataEnd == buffer.Length)
        {
            var newSize = (int)Math.Min((long)buffer.Length * 2, Array.MaxLength);
            var newBuffer = ArrayPool<T>.Shared.Rent(Math.Max(newSize, buffer.Length + 1));
            buffer.AsSpan(0, _dataEnd).CopyTo(newBuffer);
            ArrayPool<T>.Shared.Return(buffer);
            _buffer = newBuffer;
            _data = newBuffer;
            _array = newBuffer;
        }

        return true;
    }

    // The data moves to the start of the buffer, with the columns of the record being scanned. The current record keeps its position in the data (see Position).
    private void MoveRecords(int shift)
    {
        Debug.Assert(_batchIndex == 0 && _batchCount == 0);
        _rows[0] = _rows[0].Move(-shift);
        if (_scanState is ScanState.Scanning && shift != 0)
        {
            foreach (ref var columnEnd in _columnEnds.AsSpan(0, _columnTotal))
            {
                columnEnd -= shift;
            }
        }
    }

    // A record of the maximum length is accepted: only reading more data tells whether it ends. The carriage return that waits for a line feed, and the
    // start of a byte order mark, are not part of the record.
    private bool IsPendingRecordTooLong(int pending)
    {
        if (pending <= _maxRowLength || !_bomChecked)
            return false;

        var position = _detectSeparator ? _scanRowStart + _detectPosition : _scanPosition;
        var endsWithTerminator = position == _dataEnd - 1 && !_scanInQuote && _buffer![position] == Cr;
        return !endsWithTerminator || pending - 1 > _maxRowLength;
    }

    private void CompleteFill(int read)
    {
        if (read <= 0)
        {
            _endOfData = true;
        }
        else
        {
            _dataEnd += read;
        }
    }

    public void GetField(int index, out ReadOnlySpan<T> value, out ReadOnlySpan<T> raw, out bool isQuoted) => GetField(Data, index, out value, out raw, out isQuoted);

    // The text of a value of the current record, as it is in the data
    public ReadOnlySpan<T> GetRawValue(int index)
    {
        var columnEnds = RowColumnEnds;
        if ((uint)index >= (uint)(columnEnds.Length - 1))
            ThrowColumnIndexOutOfRange(index);

        return Data[(columnEnds[index] + 1)..columnEnds[index + 1]];
    }

    // The records pass the span of the data they got once, which is cheaper than getting the span of the memory for each value
    public void GetField(ReadOnlySpan<T> data, int index, out ReadOnlySpan<T> value, out ReadOnlySpan<T> raw, out bool isQuoted)
    {
        var columnEnds = RowColumnEnds;
        if ((uint)index >= (uint)(columnEnds.Length - 1))
            ThrowColumnIndexOutOfRange(index);

        raw = data[(columnEnds[index] + 1)..columnEnds[index + 1]];
        GetValue(index, raw, out value, out isQuoted);
    }

    /// <summary>Gets the text of a column from <see cref="Data"/> and its position.</summary>
    /// <remarks>
    /// This is <c>data[start..end]</c>, with fewer instructions for each value. The bounds are checked: a record that is used after the next one is read
    /// has the positions of other columns.
    /// </remarks>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static ReadOnlySpan<T> SliceColumn(ReadOnlySpan<T> data, int start, int end)
    {
        if ((uint)start > (uint)end || (uint)end > (uint)data.Length)
            ThrowInvalidColumn(end);

        return unsafe(MemoryMarshal.CreateReadOnlySpan(ref Unsafe.Add(ref MemoryMarshal.GetReference(data), start), end - start));
    }

    [DoesNotReturn]
    private static void ThrowInvalidColumn(int end) => throw new ArgumentOutOfRangeException(nameof(end));

    // Removes the quotes and the spaces of a value, as the options say
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void GetValue(int index, ReadOnlySpan<T> raw, out ReadOnlySpan<T> value, out bool isQuoted)
    {
        if (!_trimOuter && (!_hasQuote || raw.IsEmpty || raw[0] != _quote))
        {
            value = raw;
            isQuoted = false;
            return;
        }

#if NET11_0_OR_GREATER
        // The quotes of the column only open and close its value: the value is between them, without escaped quote, and is not searched again. The
        // limit is 0 when the values are trimmed. Inlined here, it saves a call per quoted value. With .NET 10, the larger method is no longer
        // inlined as well in the loops of the callers, and reading the values of most data is slower: the check is in GetValueSlow there.
        if (index < Row.FirstComplexQuoteColumn && !_trimOuter && !_trimInside)
        {
            value = raw[1..^1];
            isQuoted = true;
            return;
        }
#endif

        // The method gets the address of its own locals: the values that do not need the call stay in registers
        GetValueSlow(index, raw, out var slowValue, out var slowIsQuoted);
        value = slowValue;
        isQuoted = slowIsQuoted;
    }

    private void GetValueSlow(int index, ReadOnlySpan<T> raw, out ReadOnlySpan<T> value, out bool isQuoted)
    {
#if !NET11_0_OR_GREATER
        // See GetValue
        if (index < Row.FirstComplexQuoteColumn && !_trimOuter && !_trimInside)
        {
            value = raw[1..^1];
            isQuoted = true;
            return;
        }
#endif

        // Without trimming, the first element is the opening quote (see GetValue)
        if (CsvSimd.IsCompressSupported && _vectorSize == 64 && !_trimOuter && !_trimInside && (uint)(raw.Length - 2) < (uint)CsvSimd.GetCompressCount<T>())
        {
            // One block has the value: it finds its quotes and removes the escaped ones, without a loop
            var contentLength = raw.Length - 1;
            var contentStart = _columnEnds[Row.ColumnStart + index + 1] - contentLength;
            if (_dataEnd - contentStart >= CsvSimd.GetCompressCount<T>())
            {
                // The block is in the data
                var quotes = CsvSimd.GetQuotes(ref unsafe(Unsafe.Add(ref MemoryMarshal.GetReference(raw), 1)), _quote) & (ulong.MaxValue >> (64 - contentLength));
                var closingQuote = 1UL << (contentLength - 1);
                if (quotes == closingQuote)
                {
                    value = raw[1..^1];
                    isQuoted = true;
                    return;
                }

                // Each quote is followed by another one, up to the closing quote. The other values are not regular.
                quotes ^= closingQuote;
                var escapingQuotes = CsvSimd.PrefixXor(quotes) & quotes;
                if ((quotes & closingQuote) == 0 && (escapingQuotes << 1) == (quotes ^ escapingQuotes))
                {
                    // The only pair of quotes is at the start or at the end of the value: without its first or its last quote, the value is in the data.
                    // With AVX-512, removing the quote costs less than the branches when they are not predicted.
                    if (AdvSimd.Arm64.IsSupported)
                    {
                        if (escapingQuotes == 1)
                        {
                            value = raw[2..^1];
                            isQuoted = true;
                            return;
                        }

                        if (escapingQuotes == closingQuote >> 2)
                        {
                            value = raw[1..^2];
                            isQuoted = true;
                            return;
                        }
                    }

                    var start = UnescapeShort(index, contentStart, contentLength - 1, escapingQuotes, out var length);
                    value = _scratch.AsSpan(start, length);
                    isQuoted = true;
                    return;
                }
            }
        }

        var span = raw;
        if (_trimOuter)
        {
            span = TrimSpaces(span);
        }

        if (_hasQuote && !span.IsEmpty && span[0] == _quote)
        {
            isQuoted = true;
            if (index < Row.FirstComplexQuoteColumn)
            {
                // The scan found that the quotes only open and close the value, around its outer spaces
                value = span[1..^1];
            }
            else
            {
                // Most quoted values only open and close: the value is between the quotes, without a call to Unescape
                var content = span[1..];
                var quoteIndex = content.IndexOf(_quote);
                if (quoteIndex < 0)
                {
                    value = content; // Not closed
                }
                else if (quoteIndex == content.Length - 1)
                {
                    value = content[..quoteIndex];
                }
                else
                {
                    var start = Unescape(index, raw.Length, content.Length, quoteIndex, out var length);
                    value = _scratch.AsSpan(start, length);
                }
            }

            if (_trimInside)
            {
                value = TrimSpaces(value);
            }
        }
        else
        {
            isQuoted = false;
            value = span;
        }
    }

    private static ReadOnlySpan<T> TrimSpaces(ReadOnlySpan<T> value)
    {
        var start = 0;
        while (start < value.Length && value[start] == Space)
        {
            start++;
        }

        var end = value.Length;
        while (end > start && value[end - 1] == Space)
        {
            end--;
        }

        return value[start..end];
    }

    // Unescapes a value in the scratch buffer, and returns its start. The content is the value after its opening quote, and
    // the quote index is the index of the first quote in the content.
    // It is not inlined: the callers read the values without quotes too, and the JIT compiler stops inlining their other calls when it inlines this one.
    // It has no span in its signature: on Windows, a span is passed and returned in memory, and reading it just after it is written is slow.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private int Unescape(int index, int rawLength, int contentLength, int quoteIndex, out int length)
    {
        var version = RowVersion;
        if (TryGetUnescapedValue(index, version, out var start, out length))
            return start;

        ref readonly var row = ref Row;
        PrepareScratch(version, row.Length);

        // Without trimming, the opening quote is the first element of the column. Otherwise, only spaces are before it.
        var data = Data;
        var contentStart = _columnEnds[row.ColumnStart + index + 1] - rawLength + 1;
        if (_trimOuter)
        {
            contentStart += data[(contentStart - 1)..].IndexOf(_quote);
        }

        // The data after the value is read too, so that the end of the value is in a full vector
        var source = data.Slice(contentStart, (int)Math.Min(contentLength + (long)UnescapeMargin, data.Length - contentStart));
        start = _scratchUsed;
        var destination = _scratch.AsSpan(start);
        var written = 0;
        if (quoteIndex >= MinUnescapeCopyLength)
        {
            source[..quoteIndex].CopyTo(destination);
            written = quoteIndex;
        }

        written += CsvSimd.Unescape(source[written..], contentLength - written, destination[written..], _quote, vectorized: _vectorSize != 0 && contentLength >= MinVectorizedUnescapeLength);
        AddUnescapedValue(index, version, start, written);
        length = written;
        return start;
    }

    // Unescapes a value that is in one block of CsvSimd.Compress, with its closing quote, and returns its start in the scratch buffer. The content is the value between its
    // quotes, and the mask has the first quote of each pair.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private int UnescapeShort(int index, int contentStart, int contentLength, ulong escapingQuotes, out int length)
    {
        var version = RowVersion;
        if (TryGetUnescapedValue(index, version, out var start, out length))
            return start;

        ref readonly var row = ref Row;
        PrepareScratch(version, row.Length);
        start = _scratchUsed;
        var count = CsvSimd.GetCompressCount<T>();
        CsvSimd.Compress(Data.Slice(contentStart, count), _scratch.AsSpan(start, count), ~escapingQuotes, contentLength);
        length = contentLength - BitOperations.PopCount(escapingQuotes);
        AddUnescapedValue(index, version, start, length);
        return start;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private bool TryGetUnescapedValue(int index, int version, out int start, out int length)
    {
        var values = _unescapedValues;
        if ((uint)index < (uint)values.Length)
        {
            ref readonly var value = ref values[index];
            start = value.Start;
            length = value.Length;
            return value.Version == version;
        }

        start = 0;
        length = 0;
        return false;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void AddUnescapedValue(int index, int version, int start, int length)
    {
        _scratchUsed = start + length;
        if (_unescapedValues.Length <= index)
        {
            Array.Resize(ref _unescapedValues, Math.Max(index + 1, Row.ColumnCount));
        }

        _unescapedValues[index] = new UnescapedValue(version, start, length);
    }

    // After the values already unescaped, the scratch buffer has room for the other values of the record, and for the margin
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    [MemberNotNull(nameof(_scratch))]
    private void PrepareScratch(int version, int rowLength)
    {
        if (_scratchVersion != version)
        {
            _scratchVersion = version;
            _scratchUsed = 0;
        }

        // Each column is unescaped once per record and the unescaped value is never longer than the raw value:
        // the scratch buffer never grows while the values of the current record are in use
        if (_scratch is null || (_scratchUsed == 0 && _scratch.Length < rowLength + (long)UnescapeMargin))
        {
            if (_scratch is not null)
            {
                ArrayPool<T>.Shared.Return(_scratch);
            }

            _scratch = ArrayPool<T>.Shared.Rent((int)Math.Clamp(rowLength + (long)UnescapeMargin, 256, Array.MaxLength));
        }
    }

    public bool TryGetColumnIndex(string columnName, out int index)
    {
        ArgumentNullException.ThrowIfNull(columnName);
        if (_header is null)
            throw new InvalidOperationException("The reader has no header row: set CsvReaderOptions.HasHeaderRow to read values by column name.");

        return _header.TryGetIndex(columnName, out index);
    }

    // The values of the records known to be ASCII (see RowEntry.IsAscii) are not validated. The string pool is in another method: its stack buffer
    // prevents the inlining of this one in the callers.
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public string GetString(ReadOnlySpan<T> value) => GetString(value, columnIndex: -1);

    // The column index lets the pool compare the value with the last string of its column first (see CsvStringPool). -1 when unknown.
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public string GetString(ReadOnlySpan<T> value, int columnIndex)
    {
        if (_stringPool is not null)
            return GetPooledString(_stringPool, value, columnIndex);

        if (typeof(T) == typeof(char))
        {
            var chars = unsafe(MemoryMarshal.Cast<T, char>(value));
            return chars.Length == 1 && chars[0] <= '\x7F' ? AsciiStrings.Get(chars[0]) : new string(chars);
        }

        var bytes = unsafe(MemoryMarshal.Cast<T, byte>(value));
        return Row.IsAscii ? Utf8Transcoder.GetAsciiString(bytes) : Utf8Transcoder.GetString(bytes);
    }

    private string GetPooledString(CsvStringPool stringPool, ReadOnlySpan<T> value, int columnIndex)
    {
        if (typeof(T) == typeof(char))
            return stringPool.GetOrAdd(unsafe(MemoryMarshal.Cast<T, char>(value)), columnIndex);

        // A UTF-8 value has at least as many bytes as characters
        var bytes = unsafe(MemoryMarshal.Cast<T, byte>(value));
        if (bytes.Length <= stringPool.MaxLength)
        {
            Span<char> buffer = unsafe(stackalloc char[CsvStringPool.MaxMaxLength]);
            Utf8.ToUtf16(bytes, buffer, out _, out var charsWritten, replaceInvalidSequences: true);
            return stringPool.GetOrAdd(buffer[..charsWritten], columnIndex);
        }

        return Row.IsAscii ? Utf8Transcoder.GetAsciiString(bytes) : Utf8Transcoder.GetString(bytes);
    }

    /// <summary>Creates an exception about the current record.</summary>
    public CsvException CreateException(string message, int? columnIndex = null, Exception? innerException = null)
    {
        return new CsvException(message, _recordIndex >= 0 ? _recordIndex : null, Row.LineNumber > 0 ? Row.LineNumber : _nextLineNumber, Position, columnIndex, GetColumnName(columnIndex), innerException);
    }

    /// <summary>Creates an exception about the record being scanned, which follows the last record read.</summary>
    // A record over a limit ends the reading
    private CsvException CreateLimitException(string message, int rowStart)
    {
        _limitException = CreateScanException(message, rowStart, _nextLineNumber, columnIndex: null);
        return _limitException;
    }

    private CsvException CreateScanException(string message, int rowStart, long lineNumber, int? columnIndex)
    {
        return new CsvException(message, ScannedRecordIndex, lineNumber, _bufferOffset + rowStart, columnIndex, GetColumnName(columnIndex));
    }

    // The index of the record being scanned, which follows the last record read, or null when it is the header row
    private long? ScannedRecordIndex => _hasHeaderRow && _header is null ? null : _recordIndex + 1;

    /// <summary>Reports malformed data in the record being scanned, which is the first record of the batch. The scan then continues as in non-strict mode.</summary>
    /// <remarks>
    /// Throws when the data must not be read; sets <see cref="_scanSkipRow"/> when the record must be skipped once scanned. After an exception, the next
    /// read scans the record again to skip it, then continues with the next record.
    /// </remarks>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private void ReportScanError(CsvBadDataKind kind, string message, int rowStart, int columnIndex)
    {
        // Once the record is skipped, its other errors do not matter
        if (_scanSkipRow)
            return;

        // The state after an exception. Otherwise, the scan overwrites it when it stops.
        RestartScan(rowStart);
        _scanSkipRow = true;
        _scanSkipRow = !ReportBadData(kind, message, ScannedRecordIndex, _nextLineNumber, _bufferOffset + rowStart, columnIndex);
    }

    // Before an exception, which does not save the locals of the scan: the next read starts from the record that has the error, without reading again the
    // comments and the empty lines before it
    private void RestartScan(int rowStart)
    {
        _scanState = ScanState.Start;
        _scanRowStart = rowStart;
        _scanPosition = rowStart;
    }

    // The record is complete and skipped: it is not added to the batch, but it counts in the record indexes, as the indexes reported for the next errors
    private void SkipScannedRow()
    {
        if (!_hasHeaderRow || _header is not null)
        {
            _recordIndex++;
        }

        _scanSkipRow = false;
    }

    /// <summary>Calls the bad data handler, or applies <see cref="CsvReaderOptions.Strict"/> when there is none.</summary>
    /// <returns><see langword="true"/> to accept the data; <see langword="false"/> to skip the record.</returns>
    private bool ReportBadData(CsvBadDataKind kind, string message, long? recordIndex, long lineNumber, long position, int? columnIndex)
    {
        var context = new CsvBadDataContext(kind, message, recordIndex, lineNumber, position, columnIndex, GetColumnName(columnIndex));
        var action = _badDataHandler is null ? CsvBadDataAction.Throw : _badDataHandler(context);
        return action switch
        {
            CsvBadDataAction.Accept => true,
            CsvBadDataAction.Skip => false,
            CsvBadDataAction.Throw => throw context.Exception,
            _ => throw new InvalidOperationException($"The bad data handler returned an invalid action ({action})."),
        };
    }

    private string? GetColumnName(int? columnIndex)
    {
        if (columnIndex is { } index && _header is not null && (uint)index < (uint)_header.ColumnCount)
            return _header.ColumnNames[index];

        return null;
    }

    [DoesNotReturn]
    private void ThrowColumnIndexOutOfRange(int index)
    {
        throw new ArgumentOutOfRangeException(nameof(index), index, $"The record has {Row.ColumnCount.ToString(CultureInfo.InvariantCulture)} columns.");
    }

    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        _batchCount = 0;
        _acceptedCount = 0;
        try
        {
            _source?.Dispose();
        }
        finally
        {
            ReturnBuffers();
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed)
            return;

        _disposed = true;
        _batchCount = 0;
        _acceptedCount = 0;
        try
        {
            if (_source is not null)
            {
                await _source.DisposeAsync().ConfigureAwait(false);
            }
        }
        finally
        {
            ReturnBuffers();
        }
    }

    private void ReturnBuffers()
    {
        // The position of the last record can be read after the parser is disposed
        _lastRow = Row;
        if (!_isBatch)
        {
            // The leases that come back from now on return their arrays to the pool
            _leasesReturned = true;
            _spareBufferLease = null;
            _spareRecordsLease = null;
            if (_freeBufferLeases is { } freeBufferLeases)
            {
                while (freeBufferLeases.TryPop(out var freeLease))
                {
                    ArrayPool<T>.Shared.Return(freeLease.Array);
                }
            }

            if (_freeRecordsLeases is { } freeRecordsLeases)
            {
                while (freeRecordsLeases.TryPop(out var freeLease))
                {
                    ArrayPool<RowEntry>.Shared.Return(freeLease.Rows);
                    ArrayPool<int>.Shared.Return(freeLease.ColumnEnds);
                }
            }
        }

        if (_buffer is not null)
        {
            if (_bufferLease is { } lease)
            {
                // The batches that read the buffer return it
                _bufferLease = null;
                lease.Release();
            }
            else
            {
                ArrayPool<T>.Shared.Return(_buffer);
            }

            _buffer = null;
            _array = null;
            _data = default;
        }

        if (_isBatch)
        {
            // The arrays of the records are those of the parser that created the batch
            ClearBatch();
            ReturnRuns();
        }
        else if (_recordsLease is { } recordsLease)
        {
            // The batches that read the arrays return them
            _recordsLease = null;
            recordsLease.Release();
        }
        else
        {
            ArrayPool<int>.Shared.Return(_columnEnds);
            ArrayPool<RowEntry>.Shared.Return(_rows);
        }

        _columnEnds = [];
        _rows = [];

        if (_scratch is not null)
        {
            ArrayPool<T>.Shared.Return(_scratch);
            _scratch = null;
        }
    }

    [StructLayout(LayoutKind.Auto)]
    private readonly struct RowEntry(int start, int length, int columnStart, int columnCount, long lineNumber, bool isNotPlain, bool isAscii, int firstComplexQuoteColumn)
    {
        // The flags are in the lowest bits of the column count
        public int ColumnCountAndFlags { get; } = (columnCount << 2) | (isAscii ? 2 : 0) | (isNotPlain ? 1 : 0);

        public int Start { get; private init; } = start;

        public int Length { get; } = length;

        public int ColumnStart { get; } = columnStart;

        public long LineNumber { get; } = lineNumber;

        public int ColumnCount => ColumnCountAndFlags >> 2;

        /// <summary>Gets a value indicating whether the record has a quote, or its values are trimmed: its values are not all its raw values.</summary>
        public bool IsNotPlain => (ColumnCountAndFlags & 1) != 0;

        /// <summary>Gets a value indicating whether the record is UTF-8 data whose bytes are all ASCII. It is false when the scan did not check it.</summary>
        public bool IsAscii => (ColumnCountAndFlags & 2) != 0;

        /// <summary>Gets the index of the first column with a quote that does not only open or close its value, or <see cref="int.MaxValue"/>.</summary>
        /// <remarks>
        /// Such a quote is an escaped quote, a quote in a value that is not quoted, a closing quote followed by another character than a separator or a
        /// line terminator, or the quote of a value that is not closed. It only changes the value of its column: a quoted value of a column before
        /// this one is the content between its first and its last character.
        /// </remarks>
        public int FirstComplexQuoteColumn { get; } = firstComplexQuoteColumn;

        /// <summary>Gets the same record when the data moves in the buffer.</summary>
        public RowEntry Move(int offset) => this with { Start = Start + offset };
    }

    private enum PlainScanStop
    {
        /// <summary>The record has a quote: <see cref="ScanRecords{TMode}"/> reads it.</summary>
        Quote,

        /// <summary>The array of the positions must grow.</summary>
        PositionsFull,

        /// <summary>The batch is full, or only <see cref="ScanAny"/> can read the record.</summary>
        Other,
    }

    /// <summary>Arrays of a parser read by batches: they go back to the parser, or to the pool, when the parser and every batch have released them.</summary>
    /// <remarks>The parser and the batches release them on the thread that reads the records: the count is not shared between threads.</remarks>
    private abstract class Lease
    {
        private int _references = 1;

        public void AddReference() => _references++;

        // A lease that came back is lent again
        public void Reset() => _references = 1;

        public void Release()
        {
            if (--_references == 0)
            {
                Return();
            }
        }

        protected abstract void Return();
    }

    private sealed class BufferLease(CsvParser<T> owner, T[] array) : Lease
    {
        public T[] Array { get; } = array;

        protected override void Return() => owner.ReturnBuffer(this);
    }

    private sealed class RecordsLease(CsvParser<T> owner, RowEntry[] rows, int[] columnEnds) : Lease
    {
        public RowEntry[] Rows { get; } = rows;

        public int[] ColumnEnds { get; } = columnEnds;

        protected override void Return() => owner.ReturnRecords(this);
    }

    /// <summary>Records of a batch, scanned one after the other by the parser that created it.</summary>
    /// <remarks>
    /// <paramref name="Rows"/> and <paramref name="ColumnEnds"/> are the arrays where the parser scanned them, and <paramref name="Array"/> its buffer,
    /// or null when the data is in memory. The records have consecutive indexes, from <paramref name="FirstRecordIndex"/>.
    /// </remarks>
    [StructLayout(LayoutKind.Auto)]
    private readonly record struct BatchRun(RowEntry[] Rows, int[] ColumnEnds, T[]? Array, int Start, int Count, long FirstRecordIndex, long BufferOffset);

    [StructLayout(LayoutKind.Auto)]
    private readonly record struct UnescapedValue(int Version, int Start, int Length);
}
