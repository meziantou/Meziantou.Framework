using System.Buffers;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text.Unicode;
using Meziantou.Framework.Csv.Serialization.Converters;

namespace Meziantou.Framework.Csv.Internals;

/// <summary>Writes UTF-16 (<see cref="char"/>) or UTF-8 (<see cref="byte"/>) CSV data into a pooled buffer, and sends the buffer to a target.</summary>
/// <remarks>
/// Without a target, a flush keeps the buffer in a list of chunks and continues in a new buffer, twice as large: <see cref="CreateString"/> and <see cref="CreateArray"/> copy the
/// chunks once, into the result. Growing a single buffer would copy the data again at each growth.
/// </remarks>
internal sealed class CsvWriterCore<T> : IDisposable, IAsyncDisposable
    where T : unmanaged, IBinaryInteger<T>
{
    private const int MaxFormatLength = 1024 * 1024 * 1024;
    private static readonly ConcurrentDictionary<(char Separator, char? Quote, string NewLine, bool EscapeFormulas), Tables> TablesCache = new();
    private static readonly T SingleQuote = T.CreateTruncating('\'');

    private readonly CsvTarget<T>? _target;
    private readonly T _separator;
    private readonly T _quote;
    private readonly bool _canQuote;
    private readonly bool _alwaysQuote;
    private readonly bool _escapeFormulas;
    private readonly bool _quoteEscapedFormulas;
    private readonly bool _quoteOuterSpaces;
    private readonly bool _hasComment;
    private readonly bool _checkEdgesOfAllValues;
    private readonly bool _flushOnDispose;
    private readonly T _comment;
    private readonly bool _quoteInvariantNumbers;
    private readonly bool _canCopyPlain;
    private readonly T[] _newLine;
    private readonly SearchValues<T> _specialValues;
    private readonly SearchValues<T> _textSpecialValues;
    private readonly SearchValues<char>? _utf16TextSpecialValues;
    private const int MaxChunkSize = 1024 * 1024;

    private int _flushThreshold;
    private List<(T[] Buffer, int Length)>? _chunks;
    private long _chunksLength;

    private T[]? _buffer;
    private int _position;
    private int _fieldCount;
    private int _lastFieldLength;
    private T[]? _scratch;
    private bool _checkEdges; // The first and the last characters of the next value can require quotes or a prefix: see IsEscapedByEdges
    private bool _dataSent; // The buffer was sent at least once, so its start is not the start of the data
    private bool _writeFailed; // The last write to the target, or its last flush, has failed: a part of the data may have been sent

    /// <param name="options">The options.</param>
    /// <param name="target">The target of the data, or <see langword="null"/> to keep the data for <see cref="CreateString"/> or <see cref="CreateArray"/>.</param>
    /// <param name="flushOnDispose">
    /// Whether disposing the writer sends the rest of the data. The serializer flushes its writer once every record is written: when an exception or a
    /// cancellation ends the operation, disposing the writer must neither write a part of a record nor wait for the target.
    /// </param>
    public CsvWriterCore(CsvWriterOptions options, CsvTarget<T>? target, bool flushOnDispose = true)
    {
        var utf8 = typeof(T) == typeof(byte);
        CsvWriterOptions.Validate(options, utf8);

        _target = target;
        _flushOnDispose = flushOnDispose;
        _separator = T.CreateTruncating(options.Separator);
        _canQuote = options.Quote.HasValue && options.QuoteMode is not CsvQuoteMode.Never;
        _quote = T.CreateTruncating(options.Quote.GetValueOrDefault());
        _alwaysQuote = options.QuoteMode is CsvQuoteMode.Always;
        _escapeFormulas = options.EscapeFormulas;
        FormatProvider = options.FormatProvider ?? CultureInfo.InvariantCulture;
        (_newLine, _specialValues, _textSpecialValues, _utf16TextSpecialValues) = GetTables(options.Separator, options.Quote, options.NewLine, options.EscapeFormulas);

        _hasComment = options.CommentCharacter.HasValue;
        _comment = T.CreateTruncating(options.CommentCharacter.GetValueOrDefault());
        _quoteOuterSpaces = options.QuoteOuterSpaces && _canQuote;
        _checkEdgesOfAllValues = _escapeFormulas || _hasComment || _quoteOuterSpaces;

        // The first value of the data can start with a byte order mark
        _checkEdges = true;

        // The prefix of an escaped formula is an apostrophe: the value is quoted when an apostrophe requires quotes
        _quoteEscapedFormulas = _specialValues.Contains(SingleQuote);

        // The characters that require quotes are the separator, the quote, CR and LF, unless the new line has other characters: the values are then
        // checked while they are copied (see CsvSimd.TryCopyPlain). More characters require quotes when the formulas are escaped.
        _canCopyPlain = _canQuote && !_escapeFormulas && !options.NewLine.AsSpan().ContainsAnyExcept('\r', '\n');

        // Numbers and dates written with the invariant culture need quotes only when every value is quoted, or when one of their characters is special or
        // starts a comment. A comment is checked even when the values cannot be quoted: see ThrowUnquotedComment.
        _quoteInvariantNumbers = (options.CommentCharacter is { } comment && InvariantNumbers.Characters.Contains(comment, StringComparison.Ordinal)) || (_canQuote &&
            (_alwaysQuote || InvariantNumbers.Characters.Contains(options.Separator, StringComparison.Ordinal) || InvariantNumbers.Characters.Contains(options.Quote.GetValueOrDefault(), StringComparison.Ordinal) || options.NewLine.AsSpan().ContainsAny(InvariantNumbers.Characters)));
        _buffer = ArrayPool<T>.Shared.Rent(Math.Max(options.BufferSize, 64));
        _flushThreshold = GetFlushThreshold(target is null ? _buffer.Length : options.BufferSize);
    }

    private static int GetFlushThreshold(int bufferSize) => Math.Max(1, bufferSize - (bufferSize / 4));

    // The new line and the characters that require quoting, shared by the writers with the same separator, quote and new line: creating SearchValues
    // is costly compared to writing a few rows. The new line array is never modified. The UTF-8 writer also gets the characters that require quoting
    // as UTF-16, to search the text before converting it, when they are ASCII.
    private static Tables GetTables(char separator, char? quote, string newLine, bool escapeFormulas)
    {
        var key = (separator, quote, newLine, escapeFormulas);
        if (TablesCache.TryGetValue(key, out var result))
            return result;

        var (specialValues, utf16SpecialValues) = CreateSpecialValues(separator, quote, newLine, escapeFormulas: false);
        var (textSpecialValues, utf16TextSpecialValues) = escapeFormulas ? CreateSpecialValues(separator, quote, newLine, escapeFormulas) : (specialValues, utf16SpecialValues);
        var newLineValues = typeof(T) == typeof(byte) ? (T[])(object)Encoding.UTF8.GetBytes(newLine) : (T[])(object)newLine.ToCharArray();
        result = new Tables(newLineValues, specialValues, textSpecialValues, utf16TextSpecialValues);
        if (TablesCache.Count < 64)
        {
            TablesCache.TryAdd(key, result);
        }

        return result;
    }

    private static (SearchValues<T> SpecialValues, SearchValues<char>? Utf16SpecialValues) CreateSpecialValues(char separator, char? quote, string newLine, bool escapeFormulas)
    {
        var specials = new List<char> { separator, '\r', '\n' };
        if (quote is { } quoteChar)
        {
            specials.Add(quoteChar);
        }

        foreach (var c in newLine)
        {
            if (!specials.Contains(c))
            {
                specials.Add(c);
            }
        }

        if (escapeFormulas)
        {
            // A spreadsheet can split the values at another separator than the one of the data
            specials.AddRange([',', ';', '\t']);
        }

        if (typeof(T) == typeof(byte))
        {
            // A character of the new line string that is not ASCII cannot be found byte by byte: quote the values that contain any non-ASCII character
            var bytes = new List<byte>();
            var hasNonAscii = false;
            foreach (var c in specials)
            {
                if (c <= 0x7F)
                {
                    bytes.Add((byte)c);
                }
                else
                {
                    hasNonAscii = true;
                }
            }

            if (hasNonAscii)
            {
                for (var b = 0x80; b <= 0xFF; b++)
                {
                    bytes.Add((byte)b);
                }
            }

            return ((SearchValues<T>)(object)SearchValues.Create(bytes.ToArray()), hasNonAscii ? null : SearchValues.Create(specials.ToArray()));
        }

        return ((SearchValues<T>)(object)SearchValues.Create(specials.ToArray()), null);
    }

    public IFormatProvider FormatProvider { get; }

    public int FieldCount => _fieldCount;

    /// <summary>Gets a value indicating whether the row would be written as an empty line: it has no value, or only an empty value that cannot be quoted.</summary>
    public bool IsEmptyLine => _fieldCount == 0 || (_fieldCount == 1 && _lastFieldLength == 0 && !_canQuote);

    public bool ShouldFlush => _position >= _flushThreshold;

    /// <summary>Creates a string from all the data, for a writer without a target.</summary>
    public string CreateString()
    {
        if (typeof(T) != typeof(char) || _target is not null)
            throw new InvalidOperationException();

        var chunks = _chunks;
        var current = Buffer.AsSpan(0, _position);
        if (chunks is null)
            return new string(unsafe(MemoryMarshal.Cast<T, char>(current)));

        var length = checked((int)(_chunksLength + _position));
        return string.Create(length, this, (destination, writer) =>
        {
            foreach (var (buffer, chunkLength) in writer._chunks!)
            {
                var chunk = unsafe(MemoryMarshal.Cast<T, char>(buffer.AsSpan(0, chunkLength)));
                chunk.CopyTo(destination);
                destination = destination[chunkLength..];
            }

            var last = unsafe(MemoryMarshal.Cast<T, char>(writer.Buffer.AsSpan(0, writer._position)));
            last.CopyTo(destination);
        });
    }

    /// <summary>Creates an array from all the data, for a writer without a target.</summary>
    public T[] CreateArray()
    {
        if (_target is not null)
            throw new InvalidOperationException();

        var result = new T[checked((int)(_chunksLength + _position))];
        var destination = result.AsSpan();
        if (_chunks is not null)
        {
            foreach (var (buffer, chunkLength) in _chunks)
            {
                buffer.AsSpan(0, chunkLength).CopyTo(destination);
                destination = destination[chunkLength..];
            }
        }

        Buffer.AsSpan(0, _position).CopyTo(destination);
        return result;
    }

    private T[] Buffer
    {
        get
        {
            ObjectDisposedException.ThrowIf(_buffer is null, this);
            return _buffer;
        }
    }

    public void WriteField(ReadOnlySpan<T> value, bool isText)
    {
        // When every value is quoted, the value is escaped while it is copied
        if (_alwaysQuote && _canQuote)
        {
            if (!IsEscapedFormula(value, isText))
            {
                WriteQuoted(value);
                return;
            }

            BeginField();
            WriteContent(value, isText);
            _lastFieldLength = value.Length;
            return;
        }

        WriteFieldAsNeeded(value, isText);
    }

    // Not inlined: inlined into the loops of the callers (WriteFields, WriteRow), writing text was 40% slower on x64 (Zen 5), and not faster on Arm64
    [MethodImpl(MethodImplOptions.NoInlining)]
    private void WriteFieldAsNeeded(ReadOnlySpan<T> value, bool isText)
    {
        // Most values need neither quotes nor an escaped formula: the value is copied after a single capacity check. The value is checked while it
        // is copied, or searched before it is copied: reading the copy right after writing it is slower.
        var destination = BeginField(value.Length, out var start);
        _lastFieldLength = value.Length;
        if (!IsEscapedByEdges(value, isText))
        {
            if (_canCopyPlain)
            {
                if (CsvSimd.TryCopyPlain(value, destination, _separator, _quote))
                {
                    _position = start + value.Length;
                    return;
                }

                // The value has a character that requires quotes
                WriteQuotedContent(value);
                return;
            }
            else if (!_canQuote || !value.ContainsAny(isText ? _textSpecialValues : _specialValues))
            {
                value.CopyTo(destination);
                _position = start + value.Length;
                return;
            }
        }

        WriteContent(value, isText);
    }

    // The quotes are doubled while the value is copied between quotes, after a single capacity check
    private void WriteQuoted(ReadOnlySpan<T> value)
    {
        var quoteCount = value.Count(_quote);
        var destination = BeginField(checked(value.Length + quoteCount + 2), out _);
        WriteQuotedContent(value, quoteCount, destination);
    }

    // The same, when the field has begun
    private void WriteQuotedContent(ReadOnlySpan<T> value)
    {
        var quoteCount = value.Count(_quote);
        WriteQuotedContent(value, quoteCount, GetSpan(checked(value.Length + quoteCount + 2)));
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void WriteQuotedContent(ReadOnlySpan<T> value, int quoteCount, Span<T> destination)
    {
        var quote = _quote;
        destination[0] = quote;
        var written = 1;
        if (quoteCount == 0)
        {
            value.CopyTo(destination[written..]);
            written += value.Length;
        }
        else
        {
            written += CsvSimd.DoubleQuotes(value, quoteCount, destination[written..], quote);
        }

        destination[written++] = quote;
        _lastFieldLength = written - 2;
        _position += written;
    }

    /// <summary>Gets a value indicating whether <see cref="WriteTextFields"/> can write the next values.</summary>
    /// <remarks>The first value of the data has its own checks, and some options need other checks for each value: these values are written one by one.</remarks>
    public bool CanWriteTextFields => _canCopyPlain && !_alwaysQuote && !_checkEdges;

    /// <summary>Writes text values in the current row, as <see cref="WriteUtf16Field"/> does for each value, when <see cref="CanWriteTextFields"/> is true.</summary>
    /// <remarks>The state is only in locals while the values do not need quotes, so that a value does not wait for the fields stored by the previous one.</remarks>
    [MethodImpl(MethodImplOptions.NoInlining)]
    public void WriteTextFields(ReadOnlySpan<string?> values)
    {
        Debug.Assert(CanWriteTextFields);
        if (values.IsEmpty)
            return;

        var buffer = Buffer;
        var separator = _separator;
        var quote = _quote;
        var position = _position;
        var fieldCount = _fieldCount;
        foreach (var value in values)
        {
            var text = value.AsSpan();
            if (buffer.Length - position <= text.Length)
            {
                _position = position;
                _fieldCount = fieldCount;
                EnsureCapacity(text.Length + 1);
                buffer = Buffer;
            }

            var start = position;
            if (fieldCount > 0)
            {
                buffer[start++] = separator;
            }

            if (text.IsEmpty)
            {
                position = start;
                fieldCount++;
                continue;
            }

            var destination = buffer.AsSpan(start);
            var isPlain = typeof(T) == typeof(char)
                ? CsvSimd.TryCopyPlain(unsafe(MemoryMarshal.Cast<char, T>(text)), destination, separator, quote)
                : CsvSimd.TryCopyPlainAscii(text, unsafe(MemoryMarshal.Cast<T, byte>(destination)), byte.CreateTruncating(separator), byte.CreateTruncating(quote));
            if (isPlain)
            {
                position = start + text.Length;
                fieldCount++;
                continue;
            }

            _position = position;
            _fieldCount = fieldCount;
            if (typeof(T) == typeof(char))
            {
                // The value has a character that requires quotes
                WriteQuoted(unsafe(MemoryMarshal.Cast<char, T>(text)));
            }
            else
            {
                BeginField();
                WriteNotPlainAsciiContent(text);
            }

            buffer = Buffer;
            position = _position;
            fieldCount = _fieldCount;
        }

        _position = position;
        _fieldCount = fieldCount;
        _lastFieldLength = values[^1]?.Length ?? 0;
    }

    public void WriteUtf16Field(ReadOnlySpan<char> value)
    {
        if (typeof(T) == typeof(char))
        {
            WriteField(unsafe(MemoryMarshal.Cast<char, T>(value)), isText: true);
            return;
        }

        // The values that are escaped because of their first or last character, such as the formulas, go through CommitField
        var isEscaped = _checkEdges && !value.IsEmpty && IsEscapedByEdges(value);

        // When every value is quoted, a value without a quote to double is converted between the quotes. The quote is ASCII: it is the same byte in UTF-8.
        // The space of ASCII text is reserved first: 3 bytes per character only when the text is not ASCII.
        if (_alwaysQuote && _canQuote && !isEscaped)
        {
            if (!value.Contains((char)ushort.CreateTruncating(_quote)))
            {
                var quoted = unsafe(MemoryMarshal.Cast<T, byte>(BeginField(checked(value.Length + 2), out var quotedStart)));
                if (Ascii.FromUtf16(value, quoted[1..], out var length) is not OperationStatus.Done)
                {
                    quoted = unsafe(MemoryMarshal.Cast<T, byte>(GetSpan(checked((value.Length * 3) + 2))));
                    Utf8.FromUtf16(value, quoted[1..], out _, out length, replaceInvalidSequences: true);
                }

                quoted[0] = byte.CreateTruncating(_quote);
                quoted[length + 1] = byte.CreateTruncating(_quote);
                _lastFieldLength = length;
                _position = quotedStart + length + 2;
                return;
            }

            BeginField();
            WriteQuotedUtf16Content(value);
            return;
        }

        // Most values are ASCII and need neither quotes nor an escaped formula: they are checked while they are converted. The space of ASCII text is
        // reserved first: 3 bytes per character only when the text is not ASCII, so that a long ASCII value does not grow the buffer 3 times its size.
        var destination = unsafe(MemoryMarshal.Cast<T, byte>(BeginField(value.Length, out var start)));
        if (_canCopyPlain && !isEscaped && !_alwaysQuote)
        {
            if (CsvSimd.TryCopyPlainAscii(value, destination, byte.CreateTruncating(_separator), byte.CreateTruncating(_quote)))
            {
                _lastFieldLength = value.Length;
                _position = start + value.Length;
                return;
            }

            WriteNotPlainAsciiContent(value);
            return;
        }

        // When the characters that require quotes are ASCII, they are the same bytes in UTF-8: the text is searched before it is converted, as
        // WriteFieldAsNeeded searches before it copies, and the converted text is not read again.
        var isPlain = _utf16TextSpecialValues is not null && !isEscaped && !_alwaysQuote && !(_canQuote && value.ContainsAny(_utf16TextSpecialValues));

        // Most text is ASCII, which is converted faster than UTF-8 in general
        if (Ascii.FromUtf16(value, destination, out var bytesWritten) is not OperationStatus.Done)
        {
            destination = unsafe(MemoryMarshal.Cast<T, byte>(GetSpan(checked(value.Length * 3))));
            Utf8.FromUtf16(value, destination, out _, out bytesWritten, replaceInvalidSequences: true);
        }

        if (isPlain)
        {
            _lastFieldLength = bytesWritten;
            _position = start + bytesWritten;
            return;
        }

        CommitField(start, bytesWritten, isText: true);
    }

    // The field has begun, and CsvSimd.TryCopyPlainAscii has refused its value: it has a character that requires quotes, or it is not ASCII
    [MethodImpl(MethodImplOptions.NoInlining)]
    private void WriteNotPlainAsciiContent(ReadOnlySpan<char> value)
    {
        // The characters that require quotes are ASCII when the values can be copied while they are checked
        Debug.Assert(_canCopyPlain && _utf16TextSpecialValues is not null);
        if (value.ContainsAny(_utf16TextSpecialValues))
        {
            WriteQuotedUtf16Content(value);
            return;
        }

        var destination = unsafe(MemoryMarshal.Cast<T, byte>(GetSpan(checked(value.Length * 3))));
        Utf8.FromUtf16(value, destination, out _, out var bytesWritten, replaceInvalidSequences: true);
        _lastFieldLength = bytesWritten;
        _position += bytesWritten;
    }

    // Converts a value to UTF-8 between quotes. The quote is ASCII: it is the same byte in UTF-8. The space of ASCII text is reserved first: 3 bytes per
    // character only when the text is not ASCII.
    private void WriteQuotedUtf16Content(ReadOnlySpan<char> value)
    {
        var quoteCount = value.Count((char)ushort.CreateTruncating(_quote));
        if (quoteCount > 0)
        {
            var scratch = unsafe(MemoryMarshal.Cast<T, byte>(GetScratch(value.Length).AsSpan()));
            if (Ascii.FromUtf16(value, scratch, out var scratchLength) is not OperationStatus.Done)
            {
                scratch = unsafe(MemoryMarshal.Cast<T, byte>(GetScratch(checked(value.Length * 3)).AsSpan()));
                Utf8.FromUtf16(value, scratch, out _, out scratchLength, replaceInvalidSequences: true);
            }

            WriteQuotedContent(_scratch.AsSpan(0, scratchLength), quoteCount, GetSpan(checked(scratchLength + quoteCount + 2)));
            return;
        }

        var destination = unsafe(MemoryMarshal.Cast<T, byte>(GetSpan(checked(value.Length + 2))));
        if (Ascii.FromUtf16(value, destination[1..], out var length) is not OperationStatus.Done)
        {
            destination = unsafe(MemoryMarshal.Cast<T, byte>(GetSpan(checked((value.Length * 3) + 2))));
            Utf8.FromUtf16(value, destination[1..], out _, out length, replaceInvalidSequences: true);
        }

        destination[0] = byte.CreateTruncating(_quote);
        destination[length + 1] = byte.CreateTruncating(_quote);
        _lastFieldLength = length;
        _position += length + 2;
    }

    public void WriteSpanFormattable<TValue>(TValue value, ReadOnlySpan<char> format, IFormatProvider? provider)
        where TValue : ISpanFormattable
    {
        if (typeof(T) != typeof(char))
            throw new InvalidOperationException();

        var sizeHint = 64;
        var destination = unsafe(MemoryMarshal.Cast<T, char>(BeginField(sizeHint, out var start)));

        var formatProvider = provider ?? FormatProvider;
        var isInvariantNumber = InvariantNumbers.IsInvariantNumber<TValue>(format, formatProvider);

        // Decimals are written faster than by the BCL in the default format of the invariant culture, as the serializer does
        if (typeof(TValue) == typeof(decimal) && isInvariantNumber &&
            DecimalCsvConverter.TryFormatPlain((decimal)(object)value, destination, out var plainWritten, out var tooSmall) && !tooSmall)
        {
            CommitNumber(start, plainWritten, isInvariantNumber);
            return;
        }

        // Doubles and floats too (see InvariantFloatingPoint.TryFormat)
        if (typeof(TValue) == typeof(double) && format.IsEmpty && InvariantNumbers.IsInvariant(formatProvider) &&
            InvariantFloatingPoint.TryFormat((double)(object)value, destination, out var doubleWritten, out var doubleTooSmall) && !doubleTooSmall)
        {
            CommitNumber(start, doubleWritten, isInvariantNumber);
            return;
        }

        if (typeof(TValue) == typeof(float) && format.IsEmpty && InvariantNumbers.IsInvariant(formatProvider) &&
            InvariantFloatingPoint.TryFormat((float)(object)value, destination, out var singleWritten, out var singleTooSmall) && !singleTooSmall)
        {
            CommitNumber(start, singleWritten, isInvariantNumber);
            return;
        }

        // The numbers and the dates in these formats do not throw. The other values can: a format or a type can be invalid.
        if (isInvariantNumber && value.TryFormat(destination, out var numberWritten, format, formatProvider))
        {
            CommitNumber(start, numberWritten, isInvariantNumber);
            return;
        }

        int written;
        try
        {
            while (!value.TryFormat(destination, out written, format, formatProvider))
            {
                sizeHint = GrowFormatSize(Math.Max(sizeHint, destination.Length));
                destination = unsafe(MemoryMarshal.Cast<T, char>(GetSpan(sizeHint)));
            }
        }
        catch
        {
            CancelField(start);
            throw;
        }

        CommitField(start, written, CsvValueType<TValue>.IsText);
    }

    public void WriteUtf8SpanFormattable<TValue>(TValue value, ReadOnlySpan<char> format, IFormatProvider? provider)
        where TValue : IUtf8SpanFormattable
    {
        if (typeof(T) != typeof(byte))
            throw new InvalidOperationException();

        var sizeHint = 64;
        var destination = unsafe(MemoryMarshal.Cast<T, byte>(BeginField(sizeHint, out var start)));

        var formatProvider = provider ?? FormatProvider;
        var isInvariantNumber = InvariantNumbers.IsInvariantNumber<TValue>(format, formatProvider);

        // Decimals are written faster than by the BCL in the default format of the invariant culture, as the serializer does
        if (typeof(TValue) == typeof(decimal) && isInvariantNumber &&
            DecimalCsvConverter.TryFormatPlain((decimal)(object)value, destination, out var plainWritten, out var tooSmall) && !tooSmall)
        {
            CommitNumber(start, plainWritten, isInvariantNumber);
            return;
        }

        // Doubles and floats too (see InvariantFloatingPoint.TryFormat)
        if (typeof(TValue) == typeof(double) && format.IsEmpty && InvariantNumbers.IsInvariant(formatProvider) &&
            InvariantFloatingPoint.TryFormat((double)(object)value, destination, out var doubleWritten, out var doubleTooSmall) && !doubleTooSmall)
        {
            CommitNumber(start, doubleWritten, isInvariantNumber);
            return;
        }

        if (typeof(TValue) == typeof(float) && format.IsEmpty && InvariantNumbers.IsInvariant(formatProvider) &&
            InvariantFloatingPoint.TryFormat((float)(object)value, destination, out var singleWritten, out var singleTooSmall) && !singleTooSmall)
        {
            CommitNumber(start, singleWritten, isInvariantNumber);
            return;
        }

        // The numbers and the dates in these formats do not throw. The other values can: a format or a type can be invalid.
        if (isInvariantNumber && value.TryFormat(destination, out var numberWritten, format, formatProvider))
        {
            CommitNumber(start, numberWritten, isInvariantNumber);
            return;
        }

        int written;
        try
        {
            while (!value.TryFormat(destination, out written, format, formatProvider))
            {
                sizeHint = GrowFormatSize(Math.Max(sizeHint, destination.Length));
                destination = unsafe(MemoryMarshal.Cast<T, byte>(GetSpan(sizeHint)));
            }
        }
        catch
        {
            CancelField(start);
            throw;
        }

        CommitField(start, written, CsvValueType<TValue>.IsText);
    }

    internal static int GrowFormatSize(int sizeHint)
    {
        if (sizeHint >= MaxFormatLength)
            throw new CsvException("The formatted value is too long.");

        return sizeHint * 2;
    }

    // The field that starts at the position is not committed: the row is as it was before BeginField
    private void CancelField(int start)
    {
        _fieldCount--;
        _position = _fieldCount > 0 ? start - 1 : start;
    }

    /// <summary>Writes the separator when the field is not the first of the row, and returns the position where the content of the field starts.</summary>
    public int BeginField()
    {
        if (_fieldCount > 0)
        {
            EnsureCapacity(1);
            Buffer[_position++] = _separator;
        }

        _fieldCount++;
        return _position;
    }

    /// <summary>Writes the separator when the field is not the first of the row, and returns a span of at least <paramref name="sizeHint"/> elements to write its content.</summary>
    /// <remarks>This is <see cref="BeginField()"/> and <see cref="GetSpan"/> with one capacity check, for the values formatted in place.</remarks>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Span<T> BeginField(int sizeHint, out int start)
    {
        var buffer = _buffer;
        ObjectDisposedException.ThrowIf(buffer is null, this);
        if (buffer.Length - _position <= sizeHint)
        {
            EnsureCapacity(sizeHint + 1);
            buffer = _buffer!;
        }

        if (_fieldCount++ > 0)
        {
            buffer[_position++] = _separator;
        }

        start = _position;
        return buffer.AsSpan(_position);
    }

    /// <summary>Gets a span to write the content of the field that starts at the current position.</summary>
    public Span<T> GetSpan(int sizeHint)
    {
        EnsureCapacity(sizeHint);
        return Buffer.AsSpan(_position);
    }

    /// <summary>Commits a formatted value: a number or a date written with the invariant culture is not searched for characters that need quotes, unless one of its characters is special.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void CommitNumber(int start, int length, bool isInvariantNumber)
    {
        if (isInvariantNumber && !_quoteInvariantNumbers)
        {
            _lastFieldLength = length;
            _position = start + length;
            return;
        }

        CommitField(start, length, isText: false);
    }

    /// <summary>Quotes or escapes the content written in place by the caller, from <paramref name="start"/>, when needed.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void CommitField(int start, int length, bool isText)
    {
        _lastFieldLength = length;

        // Most values need neither quotes nor an escaped formula: they stay where the caller wrote them
        var needsQuote = _canQuote && (_alwaysQuote || _buffer.AsSpan(start, length).ContainsAny(isText ? _textSpecialValues : _specialValues));
        if (!needsQuote && !IsEscapedByEdges(_buffer.AsSpan(start, length), isText))
        {
            _position = start + length;
            return;
        }

        EscapeField(start, length, isText);
    }

    private void EscapeField(int start, int length, bool isText)
    {
        var content = Buffer.AsSpan(start, length);
        if (!NeedsEscaping(content, isText, out _, out _))
        {
            _position = start + length;
            return;
        }

        var scratch = GetScratch(length);
        content.CopyTo(scratch);
        _position = start;
        WriteContent(scratch.AsSpan(0, length), isText);
    }

    private T[] GetScratch(int minimumLength)
    {
        if (_scratch is null || _scratch.Length < minimumLength)
        {
            if (_scratch is not null)
            {
                ArrayPool<T>.Shared.Return(_scratch);
            }

            _scratch = ArrayPool<T>.Shared.Rent(Math.Max(minimumLength, 256));
        }

        return _scratch;
    }

    private bool NeedsEscaping(ReadOnlySpan<T> value, bool isText, out bool formula, out bool quote)
    {
        formula = IsEscapedFormula(value, isText);

        // The first character written, which is the prefix of an escaped formula, must not start a comment
        var comment = formula ? _hasComment && _fieldCount == 1 && _comment == SingleQuote : IsComment(value);
        if (comment && !_canQuote)
        {
            ThrowUnquotedComment();
        }

        // When the quote character is the apostrophe, the prefix of an escaped formula would open a quoted value: the value is quoted, and the
        // prefix is doubled as any quote. When it is the separator or a character of the new line, the prefix would end the value: the value is quoted.
        quote = _canQuote && (_alwaysQuote || comment || (formula && _quoteEscapedFormulas) || HasOuterSpaces(value) || IsByteOrderMark(value) || value.ContainsAny(isText ? _textSpecialValues : _specialValues));
        return formula || quote;
    }

    [DoesNotReturn]
    private void ThrowUnquotedComment()
    {
        // The value is the first one of the row and its content is not committed: the row is as it was before the value
        _fieldCount = 0;
        _lastFieldLength = 0;
        throw new CsvException("The first value of the row starts with the comment character, and the values cannot be quoted: the row would be read as a comment.");
    }

    // The first or the last character of the value requires quotes or a prefix. Most writers only check the first value of the data: a single flag is
    // read for each value. The field must have begun.
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private bool IsEscapedByEdges(ReadOnlySpan<T> value, bool isText) => _checkEdges && (IsEscapedFormula(value, isText) || IsComment(value) || HasOuterSpaces(value) || IsByteOrderMark(value));

    // The same, for a text value that is not converted to UTF-8 yet, before the field begins
    private bool IsEscapedByEdges(ReadOnlySpan<char> value)
    {
        var first = value[0];
        return (_escapeFormulas && IsFormulaStart(first)) ||
            (_hasComment && _fieldCount == 0 && first == (char)ushort.CreateTruncating(_comment)) ||
            (_quoteOuterSpaces && (first == ' ' || value[^1] == ' ')) ||
            (IsStartOfData() && first == '\uFEFF');
    }

    // The value would lose the spaces with a reader that removes the spaces around the values
    private bool HasOuterSpaces(ReadOnlySpan<T> value) => _quoteOuterSpaces && !value.IsEmpty && (value[0] == T.CreateTruncating(' ') || value[^1] == T.CreateTruncating(' '));

    // The first value of the data, whose start a reader would skip as a byte order mark without quotes
    private bool IsByteOrderMark(ReadOnlySpan<T> value)
    {
        if (!IsStartOfData() || value.IsEmpty)
            return false;

        if (typeof(T) == typeof(char))
            return value[0] == T.CreateTruncating('\uFEFF');

        return unsafe(MemoryMarshal.Cast<T, byte>(value)) is [0xEF, 0xBB, 0xBF, ..];
    }

    // The next value written is at the start of the data. Once some data is written, most writers have nothing to check anymore.
    private bool IsStartOfData()
    {
        if (_position == 0 && !_dataSent)
            return true;

        _checkEdges = _checkEdgesOfAllValues;
        return false;
    }

    // The first value of a row, which would be read as a comment without quotes. The field must have begun.
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private bool IsComment(ReadOnlySpan<T> value) => _hasComment && _fieldCount == 1 && !value.IsEmpty && value[0] == _comment;

    // Only the first character decides: the other text values are written as without EscapeFormulas
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private bool IsEscapedFormula(ReadOnlySpan<T> value, bool isText) => isText && _escapeFormulas && !value.IsEmpty && IsFormulaStart(value);

    private static bool IsFormulaStart(ReadOnlySpan<T> value)
    {
        if (typeof(T) == typeof(char))
            return IsFormulaStart((char)ushort.CreateTruncating(value[0]));

        // The full-width characters are the only ones that are not ASCII
        var bytes = unsafe(MemoryMarshal.Cast<T, byte>(value));
        return bytes[0] <= 0x7F
            ? IsFormulaStart((char)bytes[0])
            : bytes is [0xEF, 0xBC, 0x9D or 0x8B or 0x8D or 0xA0, ..];
    }

    // The full-width =, +, - and @ are read as their ASCII equivalent by some spreadsheets
    private static bool IsFormulaStart(char value) => value is '=' or '+' or '-' or '@' or '\t' or '\r' or '\n' or '\uFF1D' or '\uFF0B' or '\uFF0D' or '\uFF20';

    private void WriteContent(ReadOnlySpan<T> value, bool isText)
    {
        NeedsEscaping(value, isText, out var formula, out var quote);
        if (!quote)
        {
            EnsureCapacity(value.Length + (formula ? 1 : 0));
            var buffer = Buffer;
            if (formula)
            {
                buffer[_position++] = SingleQuote;
            }

            value.CopyTo(buffer.AsSpan(_position));
            _position += value.Length;
            return;
        }

        var quoteChar = _quote;
        var quoteCount = value.Count(quoteChar);
        var prefixLength = !formula ? 0 : quoteChar == SingleQuote ? 2 : 1;
        EnsureCapacity(checked(value.Length + quoteCount + 2 + prefixLength));
        var destination = Buffer.AsSpan(_position);
        var written = 0;
        destination[written++] = quoteChar;
        for (var i = 0; i < prefixLength; i++)
        {
            destination[written++] = SingleQuote;
        }

        written += CsvSimd.DoubleQuotes(value, quoteCount, destination[written..], quoteChar);
        destination[written++] = quoteChar;
        _position += written;
    }

    public void EndRow()
    {
        // Most rows end with a new line of two characters, which fits in the buffer: it is written without a call to copy it. The rest is in
        // another method, so that the method stays small enough to be inlined in the loops of the callers without taking their inlining budget.
        var buffer = _buffer;
        var newLine = _newLine;
        var position = _position;
        if (buffer is not null && newLine.Length == 2 && buffer.Length - position >= 2 && _fieldCount != 1)
        {
            buffer[position] = newLine[0];
            buffer[position + 1] = newLine[1];
            _position = position + 2;
            _fieldCount = 0;
            _lastFieldLength = 0;
            return;
        }

        EndRowSlow();
    }

    private void EndRowSlow()
    {
        // A row with a single empty value would read back as an empty line, which has no value
        if (_fieldCount == 1 && _lastFieldLength == 0 && _canQuote && !_alwaysQuote)
        {
            EnsureCapacity(2);
            Buffer[_position++] = _quote;
            Buffer[_position++] = _quote;
        }

        EnsureCapacity(_newLine.Length);
        _newLine.CopyTo(Buffer.AsSpan(_position));
        _position += _newLine.Length;
        _fieldCount = 0;
        _lastFieldLength = 0;
    }

    /// <summary>Gets the state of the row, to remove the values written later with <see cref="Restore"/>. The data must not be flushed in between.</summary>
    public (int Position, int FieldCount, int LastFieldLength) CreateCheckpoint()
    {
        ObjectDisposedException.ThrowIf(_buffer is null, this);
        return (_position, _fieldCount, _lastFieldLength);
    }

    public void Restore((int Position, int FieldCount, int LastFieldLength) checkpoint)
    {
        (_position, _fieldCount, _lastFieldLength) = checkpoint;

        // The next value can be the first one of the data again
        _checkEdges = true;
    }

    private void EnsureCapacity(int count)
    {
        var buffer = Buffer;
        if (buffer.Length - _position >= count)
            return;

        var newSize = Math.Max((long)buffer.Length * 2, (long)_position + count);
        if (newSize > Array.MaxLength)
        {
            newSize = Math.Max(Array.MaxLength, _position + count);
        }

        var newBuffer = ArrayPool<T>.Shared.Rent((int)newSize);
        buffer.AsSpan(0, _position).CopyTo(newBuffer);
        ArrayPool<T>.Shared.Return(buffer);
        _buffer = newBuffer;
    }

    public void FlushBuffer()
    {
        if (_position == 0)
            return;

        if (_target is null)
        {
            AddChunk();
            return;
        }

        _dataSent = true;
        _writeFailed = true;
        _target.Write(Buffer.AsSpan(0, _position));
        _writeFailed = false;
        _position = 0;
    }

    public async ValueTask FlushBufferAsync(CancellationToken cancellationToken)
    {
        if (_position == 0)
            return;

        if (_target is null)
        {
            AddChunk();
            return;
        }

        // Nothing is sent when the token is already canceled: the data is still in the buffer, and can be written later
        cancellationToken.ThrowIfCancellationRequested();
        _dataSent = true;
        _writeFailed = true;
        await _target.WriteAsync(Buffer.AsMemory(0, _position), cancellationToken).ConfigureAwait(false);
        _writeFailed = false;
        _position = 0;
    }

    private void AddChunk()
    {
        var buffer = Buffer;
        _dataSent = true;
        (_chunks ??= []).Add((buffer, _position));
        _chunksLength += _position;
        _buffer = ArrayPool<T>.Shared.Rent(Math.Min(buffer.Length * 2, Math.Max(MaxChunkSize, buffer.Length)));
        _flushThreshold = GetFlushThreshold(_buffer.Length);
        _position = 0;
    }

    // Without a target, the data stays in the buffer and the chunks: only a full buffer becomes a chunk
    public void Flush()
    {
        if (_target is null)
            return;

        FlushBuffer();
        _writeFailed = true;
        _target.Flush();
        _writeFailed = false;
    }

    public async Task FlushAsync(CancellationToken cancellationToken)
    {
        if (_target is null)
            return;

        await FlushBufferAsync(cancellationToken).ConfigureAwait(false);

        // Nothing has failed when the token is already canceled: the target can be flushed later
        cancellationToken.ThrowIfCancellationRequested();
        _writeFailed = true;
        await _target.FlushAsync(cancellationToken).ConfigureAwait(false);
        _writeFailed = false;
    }

    public void Dispose()
    {
        if (_buffer is null)
            return;

        try
        {
            if (ShouldFlushOnDispose)
            {
                Flush();
            }
        }
        finally
        {
            ReturnBuffers();
            _target?.Dispose();
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_buffer is null)
            return;

        try
        {
            if (ShouldFlushOnDispose)
            {
                await FlushAsync(CancellationToken.None).ConfigureAwait(false);
            }
        }
        finally
        {
            ReturnBuffers();
            if (_target is not null)
            {
                await _target.DisposeAsync().ConfigureAwait(false);
            }
        }
    }

    // After a write or a flush that has failed or was canceled, trying again could write the same data twice, or wait forever: a target that buffers
    // the data, such as BufferedStream, only sends it when it is flushed
    private bool ShouldFlushOnDispose => _flushOnDispose && !_writeFailed;

    private void ReturnBuffers()
    {
        if (_buffer is not null)
        {
            ArrayPool<T>.Shared.Return(_buffer);
            _buffer = null;
        }

        if (_scratch is not null)
        {
            ArrayPool<T>.Shared.Return(_scratch);
            _scratch = null;
        }

        if (_chunks is not null)
        {
            foreach (var (buffer, _) in _chunks)
            {
                ArrayPool<T>.Shared.Return(buffer);
            }

            _chunks = null;
            _chunksLength = 0;
        }
    }

    // The characters that require quotes in any value, and in the text values, which have more of them when the formulas are escaped
    private sealed record Tables(T[] NewLine, SearchValues<T> SpecialValues, SearchValues<T> TextSpecialValues, SearchValues<char>? Utf16TextSpecialValues);
}
