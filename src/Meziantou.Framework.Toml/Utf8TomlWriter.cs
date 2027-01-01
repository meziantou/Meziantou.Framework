using System.Buffers;
using System.Text;
using System.Text.Unicode;
using Meziantou.Framework.Toml.Helpers;

namespace Meziantou.Framework.Toml;

/// <summary>
/// A high-performance, forward-only writer of UTF-8 TOML documents.
/// </summary>
/// <remarks>
/// <para>
/// The writer writes what it is asked, in that order: a key/value pair after a <see cref="WritePropertyName(string)"/>, and a
/// table header with <see cref="WriteTableHeader(ReadOnlySpan{string})"/>. TOML requires the keys of a table to be written
/// before its sub-tables, and like <c>Utf8JsonWriter</c>, the writer does not check that a key is written once.
/// </para>
/// <para>
/// A call that throws because of its key or its value, such as a string with an unpaired surrogate, writes nothing: the writer
/// can continue with another key or value.
/// </para>
/// <para>
/// The output only uses TOML 1.0 syntax, so TOML 1.0 and TOML 1.1 readers accept it, unless
/// <see cref="Utf8TomlWriterOptions.AllowHexEscapes"/> is set.
/// </para>
/// <para>
/// When the destination is a <see cref="Stream"/>, the writer keeps what it writes in memory until it is flushed or disposed.
/// <see cref="FlushAsync"/> and <see cref="DisposeAsync"/> only use the asynchronous methods of the stream. To limit the
/// memory a large document uses, flush the writer regularly.
/// </para>
/// </remarks>
public sealed class Utf8TomlWriter : IDisposable, IAsyncDisposable
{
    private const int FlushThreshold = 64 * 1024;

    private readonly TomlOutputBuffer _output = new();
    private readonly Utf8TomlWriterOptions _options;
    private readonly int _maxDepth;
    private IBufferWriter<byte>? _bufferWriter;
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Usage", "CA2213:Disposable fields should be disposed", Justification = "The stream belongs to the caller")]
    private Stream? _stream;
    private long _bytesCommitted;
    private bool _disposed;

    // The arrays and inline tables being written, and whether each one has an item
    private ContainerKind[] _containers = new ContainerKind[8];
    private bool[] _hasItems = new bool[8];
    private int _depth;
    private bool _pendingKey;
    private bool _lineHasContent;
    private bool _hasWritten;

    /// <summary>Initializes a new writer that writes to an <see cref="IBufferWriter{T}"/>.</summary>
    /// <param name="bufferWriter">The destination of the UTF-8 text.</param>
    /// <param name="options">The options of the writer.</param>
    public Utf8TomlWriter(IBufferWriter<byte> bufferWriter, Utf8TomlWriterOptions options = default)
    {
        ArgumentNullException.ThrowIfNull(bufferWriter);
        _bufferWriter = bufferWriter;
        _options = options;
        _maxDepth = options.EffectiveMaxDepth;
    }

    /// <summary>Initializes a new writer that writes to a stream.</summary>
    /// <param name="utf8Stream">The destination of the UTF-8 text.</param>
    /// <param name="options">The options of the writer.</param>
    public Utf8TomlWriter(Stream utf8Stream, Utf8TomlWriterOptions options = default)
    {
        ArgumentNullException.ThrowIfNull(utf8Stream);
        if (!utf8Stream.CanWrite)
        {
            throw new ArgumentException("The stream is not writable.", nameof(utf8Stream));
        }

        _stream = utf8Stream;
        _options = options;
        _maxDepth = options.EffectiveMaxDepth;
    }

    /// <summary>Gets the options of the writer.</summary>
    public Utf8TomlWriterOptions Options => _options;

    /// <summary>Gets the number of bytes written and not flushed yet.</summary>
    public int BytesPending => _output.Length;

    /// <summary>Gets the number of bytes flushed to the destination.</summary>
    public long BytesCommitted => _bytesCommitted;

    /// <summary>Gets the number of arrays and inline tables being written.</summary>
    public int CurrentDepth => _depth;

    private ReadOnlySpan<byte> NewLine => _options.NewLineBytes;

    // Whether the writer can write a key/value pair or a header of the document
    internal bool IsAtTableBody => _depth == 0 && !_pendingKey;

    /// <summary>Writes the pending bytes to the destination. The line of the last key/value pair or header is ended first.</summary>
    public void Flush()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        EndLineIfComplete();
        FlushCore();
        _stream?.Flush();
    }

    /// <summary>Writes the pending bytes to the destination. The line of the last key/value pair or header is ended first.</summary>
    /// <param name="cancellationToken">A token to cancel the operation.</param>
    public async Task FlushAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        EndLineIfComplete();
        if (_stream is not null)
        {
            if (_output.Length > 0)
            {
                await _stream.WriteAsync(_output.WrittenMemory, cancellationToken).ConfigureAwait(false);
                _bytesCommitted += _output.Length;
                _output.Clear();
            }

            await _stream.FlushAsync(cancellationToken).ConfigureAwait(false);
            return;
        }

        FlushCore();
    }

    /// <summary>Discards the state and the pending bytes, to write a new document to the same destination.</summary>
    public void Reset()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        _output.Clear();
        _bytesCommitted = 0;
        _depth = 0;
        _pendingKey = false;
        _lineHasContent = false;
        _hasWritten = false;
    }

    /// <summary>Discards the state and the pending bytes, to write a new document to another destination.</summary>
    /// <param name="bufferWriter">The new destination.</param>
    public void Reset(IBufferWriter<byte> bufferWriter)
    {
        ArgumentNullException.ThrowIfNull(bufferWriter);
        Reset();
        _bufferWriter = bufferWriter;
        _stream = null;
    }

    /// <summary>Discards the state and the pending bytes, to write a new document to another destination.</summary>
    /// <param name="utf8Stream">The new destination.</param>
    public void Reset(Stream utf8Stream)
    {
        ArgumentNullException.ThrowIfNull(utf8Stream);
        Reset();
        _stream = utf8Stream;
        _bufferWriter = null;
    }

    /// <summary>Flushes the pending bytes and releases the buffer of the writer.</summary>
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        // The writer is disposed even when the destination fails
        try
        {
            EndLineIfComplete();
            FlushCore();
        }
        finally
        {
            _disposed = true;
            _output.Dispose();
        }
    }

    /// <summary>Flushes the pending bytes and releases the buffer of the writer.</summary>
    public async ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return;
        }

        try
        {
            await FlushAsync().ConfigureAwait(false);
        }
        finally
        {
            _disposed = true;
            _output.Dispose();
        }
    }

    private void FlushCore()
    {
        if (_output.Length == 0)
        {
            return;
        }

        var written = _output.WrittenSpan;
        if (_stream is not null)
        {
            _stream.Write(written);
        }
        else
        {
            var destination = _bufferWriter!.GetSpan(written.Length);
            written.CopyTo(destination);
            _bufferWriter.Advance(written.Length);
        }

        _bytesCommitted += written.Length;
        _output.Clear();
    }

    private void FlushIfNeeded()
    {
        // Writing to a stream here would be synchronous I/O, which the stream may not support: only Flush, FlushAsync, Dispose
        // and DisposeAsync write to it
        if (_stream is null && _output.Length >= FlushThreshold)
        {
            FlushCore();
        }
    }

    private void EndLineIfComplete()
    {
        if (_depth == 0 && !_pendingKey && _lineHasContent)
        {
            _output.Write(NewLine);
            _lineHasContent = false;
        }
    }

    /// <summary>Writes a table header, such as <c>[a.b]</c>.</summary>
    /// <param name="keys">The segments of the key of the table.</param>
    public void WriteTableHeader(params ReadOnlySpan<string> keys) => WriteHeader(keys, isArrayOfTables: false);

    /// <summary>Writes a table header with a single key, such as <c>[a]</c>.</summary>
    /// <param name="utf8Key">The UTF-8 key of the table.</param>
    public void WriteTableHeader(ReadOnlySpan<byte> utf8Key) => WriteHeader(utf8Key, isArrayOfTables: false);

    /// <summary>Writes the header of an element of an array of tables, such as <c>[[a.b]]</c>.</summary>
    /// <param name="keys">The segments of the key of the array.</param>
    public void WriteArrayOfTablesHeader(params ReadOnlySpan<string> keys) => WriteHeader(keys, isArrayOfTables: true);

    /// <summary>Writes the header of an element of an array of tables with a single key, such as <c>[[a]]</c>.</summary>
    /// <param name="utf8Key">The UTF-8 key of the array.</param>
    public void WriteArrayOfTablesHeader(ReadOnlySpan<byte> utf8Key) => WriteHeader(utf8Key, isArrayOfTables: true);

    private void BeginHeader()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (!_options.SkipValidation)
        {
            if (_depth > 0 || _pendingKey)
            {
                throw new InvalidOperationException("A table header cannot be written inside a value or after a key.");
            }
        }

        EndLineIfComplete();
    }

    private void WriteHeader(ReadOnlySpan<string> keys, bool isArrayOfTables)
    {
        if (keys.IsEmpty)
        {
            throw new ArgumentException("A table header needs at least one key.", nameof(keys));
        }

        var checkpoint = CreateCheckpoint();
        try
        {
            BeginHeader();
            _output.Write(isArrayOfTables ? "[["u8 : "["u8);
            WriteDottedKey(keys);
        }
        catch
        {
            Restore(checkpoint);
            throw;
        }

        EndHeader(isArrayOfTables);
    }

    private void WriteHeader(ReadOnlySpan<byte> utf8Key, bool isArrayOfTables)
    {
        var checkpoint = CreateCheckpoint();
        try
        {
            BeginHeader();
            _output.Write(isArrayOfTables ? "[["u8 : "["u8);
            TomlTextFormatter.WriteKey(_output, ValidateUtf8(utf8Key, "key"), _options.AllowHexEscapes);
        }
        catch
        {
            Restore(checkpoint);
            throw;
        }

        EndHeader(isArrayOfTables);
    }

    // Writes a header from the raw keys of a document, which are already valid TOML keys
    internal void WriteHeaderRaw(ReadOnlySpan<byte> buffer, ReadOnlySpan<(int Start, int Length)> rawKeys, bool isArrayOfTables)
    {
        BeginHeader();
        _output.Write(isArrayOfTables ? "[["u8 : "["u8);
        for (var i = 0; i < rawKeys.Length; i++)
        {
            if (i > 0)
            {
                _output.Write((byte)'.');
            }

            WriteRawKey(buffer.Slice(rawKeys[i].Start, rawKeys[i].Length));
        }

        EndHeader(isArrayOfTables);
    }

    private void EndHeader(bool isArrayOfTables)
    {
        _output.Write(isArrayOfTables ? "]]"u8 : "]"u8);
        _lineHasContent = true;
        _hasWritten = true;
        FlushIfNeeded();
    }

    /// <summary>Writes a key. The value that follows completes the key/value pair.</summary>
    /// <param name="name">The key.</param>
    public void WritePropertyName(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        WritePropertyName(name.AsSpan());
    }

    /// <summary>Writes a key. The value that follows completes the key/value pair.</summary>
    /// <param name="name">The key.</param>
    public void WritePropertyName(ReadOnlySpan<char> name)
    {
        var checkpoint = CreateCheckpoint();
        try
        {
            BeginKey();
            TomlTextFormatter.WriteKey(_output, name, _options.AllowHexEscapes);
        }
        catch
        {
            Restore(checkpoint);
            throw;
        }

        EndKey();
    }

    /// <summary>Writes a UTF-8 key. The value that follows completes the key/value pair.</summary>
    /// <param name="utf8Name">The UTF-8 key.</param>
    public void WritePropertyName(ReadOnlySpan<byte> utf8Name)
    {
        var checkpoint = CreateCheckpoint();
        try
        {
            BeginKey();
            TomlTextFormatter.WriteKey(_output, ValidateUtf8(utf8Name, "key"), _options.AllowHexEscapes);
        }
        catch
        {
            Restore(checkpoint);
            throw;
        }

        EndKey();
    }

    /// <summary>Writes a dotted key, such as <c>a.b.c</c>. The value that follows completes the key/value pair.</summary>
    /// <param name="segments">The segments of the key.</param>
    public void WriteDottedPropertyName(params ReadOnlySpan<string> segments)
    {
        if (segments.IsEmpty)
        {
            throw new ArgumentException("A key needs at least one segment.", nameof(segments));
        }

        var checkpoint = CreateCheckpoint();
        try
        {
            BeginKey();
            WriteDottedKey(segments);
        }
        catch
        {
            Restore(checkpoint);
            throw;
        }

        EndKey();
    }

    private void WriteDottedKey(ReadOnlySpan<string> segments, [System.Runtime.CompilerServices.CallerArgumentExpression(nameof(segments))] string? paramName = null)
    {
        for (var i = 0; i < segments.Length; i++)
        {
            ArgumentNullException.ThrowIfNull(segments[i], paramName);
            if (i > 0)
            {
                _output.Write((byte)'.');
            }

            TomlTextFormatter.WriteKey(_output, segments[i], _options.AllowHexEscapes);
        }
    }

    // Writes a raw key of a document, which is already a valid TOML key
    internal void WritePropertyNameRaw(ReadOnlySpan<byte> rawKey)
    {
        BeginKey();
        WriteRawKey(rawKey);
        EndKey();
    }

    // A raw key of a document is copied, except a basic string with escape sequences, which can be TOML 1.1 (\e and \xHH)
    private void WriteRawKey(ReadOnlySpan<byte> rawKey)
    {
        if (rawKey.Length < 2 || rawKey[0] != '"' || !rawKey.Contains((byte)'\\'))
        {
            _output.Write(rawKey);
            return;
        }

        var content = rawKey[1..^1];
        var rented = ArrayPool<byte>.Shared.Rent(content.Length);
        try
        {
            var length = Utf8TomlStringDecoder.Decode(content, rented);
            TomlTextFormatter.WriteKey(_output, rented.AsSpan(0, length), _options.AllowHexEscapes);
        }
        finally
        {
            TomlBufferPool.Return(rented, content.Length);
        }
    }

    // The output and the state before a key or a value is written, to restore them when it is not valid. Nothing is flushed
    // before the key or the value is complete, so the output still contains what is removed.
    private Checkpoint CreateCheckpoint() => new(_output.Length, _depth > 0 && _hasItems[_depth - 1], _pendingKey, _lineHasContent);

    private void Restore(Checkpoint checkpoint)
    {
        // The output of a disposed writer is empty
        if (_disposed)
        {
            return;
        }

        _output.Truncate(checkpoint.OutputLength);
        _pendingKey = checkpoint.PendingKey;
        _lineHasContent = checkpoint.LineHasContent;
        if (_depth > 0)
        {
            _hasItems[_depth - 1] = checkpoint.HasItems;
        }
    }

    private void BeginKey()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_pendingKey && !_options.SkipValidation)
        {
            throw new InvalidOperationException("A value must be written after a key before another key.");
        }

        if (_depth == 0)
        {
            EndLineIfComplete();
            return;
        }

        var index = _depth - 1;
        if (_containers[index] != ContainerKind.InlineTable && !_options.SkipValidation)
        {
            throw new InvalidOperationException("A key cannot be written in an array.");
        }

        if (_hasItems[index])
        {
            _output.Write(", "u8);
        }

        _hasItems[index] = true;
    }

    private void EndKey()
    {
        _output.Write(" = "u8);
        _pendingKey = true;
        _hasWritten = true;
    }

    private bool IsInArray => _depth > 0 && _containers[_depth - 1] == ContainerKind.Array;

    private void EnsureCanWriteValue()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (!_pendingKey && !IsInArray && !_options.SkipValidation)
        {
            throw new InvalidOperationException("A key must be written before a value in a table.");
        }
    }

    private void BeginValue()
    {
        EnsureCanWriteValue();
        if (IsInArray)
        {
            if (_hasItems[_depth - 1])
            {
                _output.Write(", "u8);
            }

            _hasItems[_depth - 1] = true;
            return;
        }

        _pendingKey = false;
    }

    private void EndValue()
    {
        if (_depth == 0)
        {
            _lineHasContent = true;
        }

        _hasWritten = true;
        FlushIfNeeded();
    }

    /// <summary>Writes a string value.</summary>
    /// <param name="value">The value.</param>
    /// <param name="style">How to write the string. A literal style the value cannot use, such as a literal string with a quote, falls back to a basic string.</param>
    public void WriteStringValue(string value, TomlStringStyle style = TomlStringStyle.Basic)
    {
        ArgumentNullException.ThrowIfNull(value);
        WriteStringValue(value.AsSpan(), style);
    }

    /// <summary>Writes a string value.</summary>
    /// <param name="value">The value.</param>
    /// <param name="style">How to write the string. A literal style the value cannot use, such as a literal string with a quote, falls back to a basic string.</param>
    public void WriteStringValue(ReadOnlySpan<char> value, TomlStringStyle style = TomlStringStyle.Basic)
    {
        var checkpoint = CreateCheckpoint();
        try
        {
            BeginValue();
            TomlTextFormatter.WriteString(_output, value, style, NewLine, _options.AllowHexEscapes);
        }
        catch
        {
            Restore(checkpoint);
            throw;
        }

        EndValue();
    }

    /// <summary>Writes a UTF-8 string value.</summary>
    /// <param name="utf8Value">The UTF-8 value.</param>
    /// <param name="style">How to write the string. A literal style the value cannot use, such as a literal string with a quote, falls back to a basic string.</param>
    public void WriteStringValue(ReadOnlySpan<byte> utf8Value, TomlStringStyle style = TomlStringStyle.Basic)
    {
        var checkpoint = CreateCheckpoint();
        try
        {
            BeginValue();
            TomlTextFormatter.WriteString(_output, ValidateUtf8(utf8Value, "string"), style, NewLine, _options.AllowHexEscapes);
        }
        catch
        {
            Restore(checkpoint);
            throw;
        }

        EndValue();
    }

    /// <summary>Writes an integer value.</summary>
    /// <param name="value">The value.</param>
    /// <param name="format">The base of the integer. A negative value is written in decimal.</param>
    public void WriteIntegerValue(long value, TomlIntegerFormat format = TomlIntegerFormat.Decimal)
    {
        BeginValue();
        TomlTextFormatter.WriteInteger(_output, value, format);
        EndValue();
    }

    /// <summary>Writes a float value, with the shortest text that reads back as the same value.</summary>
    /// <param name="value">The value.</param>
    public void WriteFloatValue(double value)
    {
        BeginValue();
        TomlTextFormatter.WriteDouble(_output, value);
        EndValue();
    }

    /// <summary>Writes a float value, with the shortest text that reads back as the same <see cref="float"/>.</summary>
    /// <param name="value">The value.</param>
    public void WriteFloatValue(float value)
    {
        BeginValue();
        TomlTextFormatter.WriteSingle(_output, value);
        EndValue();
    }

    /// <summary>Writes a <see cref="decimal"/> as a float value, with all its digits.</summary>
    /// <param name="value">The value.</param>
    public void WriteFloatValue(decimal value)
    {
        BeginValue();
        TomlTextFormatter.WriteDecimal(_output, value);
        EndValue();
    }

    /// <summary>Writes a boolean value.</summary>
    /// <param name="value">The value.</param>
    public void WriteBooleanValue(bool value)
    {
        BeginValue();
        TomlTextFormatter.WriteBoolean(_output, value);
        EndValue();
    }

    /// <summary>Writes a date or a time value.</summary>
    /// <param name="value">The value.</param>
    public void WriteDateTimeValue(TomlDateTime value)
    {
        BeginValue();
        TomlTextFormatter.WriteDateTime(_output, value);
        EndValue();
    }

    /// <summary>Writes an offset date-time value.</summary>
    /// <param name="value">The value.</param>
    public void WriteDateTimeValue(DateTimeOffset value) => WriteDateTimeValue(TomlFormatHelper.ToTomlDateTime(value));

    /// <summary>Writes a local date value.</summary>
    /// <param name="value">The value.</param>
    public void WriteDateTimeValue(DateOnly value) => WriteDateTimeValue(TomlFormatHelper.ToTomlDateTime(value));

    /// <summary>Writes a local time value.</summary>
    /// <param name="value">The value.</param>
    public void WriteDateTimeValue(TimeOnly value) => WriteDateTimeValue(TomlFormatHelper.ToTomlDateTime(value));

    /// <summary>Writes the start of an array value.</summary>
    public void WriteStartArray() => WriteStartContainer(ContainerKind.Array, (byte)'[');

    /// <summary>Writes the end of an array value.</summary>
    public void WriteEndArray() => WriteEndContainer(ContainerKind.Array, (byte)']');

    /// <summary>Writes the start of an inline table value.</summary>
    public void WriteStartInlineTable() => WriteStartContainer(ContainerKind.InlineTable, (byte)'{');

    /// <summary>Writes the end of an inline table value.</summary>
    public void WriteEndInlineTable() => WriteEndContainer(ContainerKind.InlineTable, (byte)'}');

    private void WriteStartContainer(ContainerKind kind, byte delimiter)
    {
        EnsureCanWriteValue();
        if (!_options.SkipValidation)
        {
            CheckDepth(_depth + 1);
        }

        BeginValue();
        if (_depth == _containers.Length)
        {
            Array.Resize(ref _containers, _depth * 2);
            Array.Resize(ref _hasItems, _depth * 2);
        }

        _containers[_depth] = kind;
        _hasItems[_depth] = false;
        _depth++;
        _output.Write(delimiter);
        _hasWritten = true;
    }

    // The root table is one level
    private void CheckDepth(int containerCount)
    {
        if (containerCount >= _maxDepth)
        {
            throw new TomlException(TomlDepthHelper.GetMaxDepthExceededMessage(_maxDepth));
        }
    }

    private void WriteEndContainer(ContainerKind kind, byte delimiter)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (!_options.SkipValidation)
        {
            if (_depth == 0 || _containers[_depth - 1] != kind)
            {
                throw new InvalidOperationException(kind == ContainerKind.Array ? "There is no array to end." : "There is no inline table to end.");
            }

            if (_pendingKey)
            {
                throw new InvalidOperationException("A value must be written after a key.");
            }
        }

        if (_depth > 0)
        {
            _depth--;
        }

        _output.Write(delimiter);
        EndValue();
    }

    /// <summary>
    /// Writes a comment, as <c>#</c> followed by <paramref name="text"/>. After a key/value pair or a header, the comment is
    /// on the same line; otherwise it is on its own line.
    /// </summary>
    /// <param name="text">The text of the comment, which cannot contain new lines or other control characters but tab.</param>
    /// <exception cref="InvalidOperationException">The comment is written in an array, an inline table or after a key: TOML 1.0 does not allow it.</exception>
    public void WriteComment(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        WriteComment(text.AsSpan());
    }

    /// <inheritdoc cref="WriteComment(string)"/>
    public void WriteComment(ReadOnlySpan<char> text)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_depth > 0 || _pendingKey)
        {
            throw new InvalidOperationException("A comment cannot be written inside a value or after a key.");
        }

        if (!TomlTextFormatter.IsValidCommentText(text))
        {
            throw new ArgumentException("A comment cannot contain control characters other than tab, or unpaired surrogates.", nameof(text));
        }

        _output.Write(_lineHasContent ? " #"u8 : "#"u8);
        TomlTextFormatter.WriteUtf8(_output, text, "comment");
        _output.Write(NewLine);
        _lineHasContent = false;
        _hasWritten = true;
        FlushIfNeeded();
    }

    /// <summary>Writes an empty line, to separate the parts of the document.</summary>
    public void WriteBlankLine()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_depth > 0 || _pendingKey)
        {
            throw new InvalidOperationException("A blank line cannot be written inside a value or after a key.");
        }

        EndLineIfComplete();
        if (_hasWritten)
        {
            _output.Write(NewLine);
        }
    }

    /// <summary>Writes a value given as TOML text, such as <c>[1, 2]</c> or <c>0xff</c>.</summary>
    /// <param name="utf8Value">The UTF-8 TOML text of a single value.</param>
    /// <param name="skipInputValidation"><see langword="true"/> to write the text without checking that it is a single valid value.</param>
    /// <exception cref="TomlException">The text is not a single valid TOML value, or its arrays and inline tables exceed <see cref="Utf8TomlWriterOptions.MaxDepth"/> with the ones that contain it.</exception>
    public void WriteRawValue(ReadOnlySpan<byte> utf8Value, bool skipInputValidation = false)
    {
        if (!skipInputValidation)
        {
            ValidateRawValue(utf8Value);
        }

        WriteRawValueCore(utf8Value);
    }

    /// <summary>Writes a value given as TOML text, such as <c>[1, 2]</c> or <c>0xff</c>.</summary>
    /// <param name="value">The TOML text of a single value.</param>
    /// <param name="skipInputValidation"><see langword="true"/> to write the text without checking that it is a single valid value.</param>
    /// <exception cref="TomlException">The text is not a single valid TOML value, or its arrays and inline tables exceed <see cref="Utf8TomlWriterOptions.MaxDepth"/> with the ones that contain it. The text contains an unpaired surrogate, even when <paramref name="skipInputValidation"/> is <see langword="true"/>: UTF-8 cannot represent it.</exception>
    public void WriteRawValue(string value, bool skipInputValidation = false)
    {
        ArgumentNullException.ThrowIfNull(value);
        var buffer = ArrayPool<byte>.Shared.Rent(Encoding.UTF8.GetByteCount(value));
        var written = 0;
        try
        {
            if (Utf8.FromUtf16(value, buffer, out var read, out written, replaceInvalidSequences: false) != OperationStatus.Done)
            {
                throw TomlTextFormatter.CreateUnpairedSurrogateException(value, read, "value");
            }

            WriteRawValue(buffer.AsSpan(0, written), skipInputValidation);
        }
        finally
        {
            TomlBufferPool.Return(buffer, written);
        }
    }

    internal void WriteRawValueCore(ReadOnlySpan<byte> utf8Value)
    {
        BeginValue();
        _output.Write(utf8Value);
        EndValue();
    }

    private void ValidateRawValue(ReadOnlySpan<byte> utf8Value)
    {
        var buffer = ArrayPool<byte>.Shared.Rent(utf8Value.Length + 2);
        try
        {
            buffer[0] = (byte)'a';
            buffer[1] = (byte)'=';
            utf8Value.CopyTo(buffer.AsSpan(2));

            // The maximum depth applies to the whole document, so it is checked here with the containers that are being written
            var reader = new Utf8TomlReader(buffer.AsSpan(0, utf8Value.Length + 2), new Utf8TomlReaderOptions { MaxDepth = int.MaxValue });
            reader.Read();
            if (!reader.Read() || reader.TokenStartIndex != 2)
            {
                throw new TomlException("The text is not a TOML value.");
            }

            if (reader.TokenType is Utf8TomlTokenType.StartArray or Utf8TomlTokenType.StartInlineTable)
            {
                do
                {
                    if (!_options.SkipValidation)
                    {
                        CheckDepth(_depth + reader.CurrentDepth);
                    }

                    reader.Read();
                }
                while (reader.CurrentDepth > 0);
            }

            if (reader.BytesConsumed != utf8Value.Length + 2 || reader.Read())
            {
                throw new TomlException("The text contains more than a single TOML value.");
            }
        }
        finally
        {
            TomlBufferPool.Return(buffer, utf8Value.Length + 2);
        }
    }

    private static ReadOnlySpan<byte> ValidateUtf8(ReadOnlySpan<byte> utf8, string kind, [System.Runtime.CompilerServices.CallerArgumentExpression(nameof(utf8))] string? paramName = null)
    {
        if (!System.Text.Unicode.Utf8.IsValid(utf8))
        {
            throw new ArgumentException($"The {kind} is not valid UTF-8.", paramName);
        }

        return utf8;
    }

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Auto)]
    private readonly record struct Checkpoint(int OutputLength, bool HasItems, bool PendingKey, bool LineHasContent);

    private enum ContainerKind : byte
    {
        Array,
        InlineTable,
    }
}
