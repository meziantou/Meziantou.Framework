using System.Buffers;
using System.Diagnostics;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Unicode;
using Meziantou.Framework.Toml.Helpers;
using Meziantou.Framework.Toml.Text;

namespace Meziantou.Framework.Toml;

/// <summary>
/// A read-only, high-performance representation of a TOML document, over its UTF-8 bytes.
/// </summary>
/// <remarks>
/// <para>
/// The document validates the whole TOML grammar, including the rules the <see cref="Utf8TomlReader"/> does not check:
/// duplicate keys, tables defined twice, and inline tables or static arrays extended by other keys. A table defined in
/// several parts of the document, such as <c>[a]</c>, <c>[b]</c> and then <c>[a.c]</c>, is one table.
/// </para>
/// <para>
/// The values are decoded when they are read, so parsing does not allocate per value. The document uses pooled memory:
/// dispose it once its elements are no longer used. Use <see cref="TomlElement.Clone"/> to keep an element after that.
/// </para>
/// </remarks>
public sealed partial class TomlDocument : IDisposable
{
    internal const int RootRow = 0;

    // The most rows and hash buckets a document is created with, about 6 MB: a larger document grows them
    private const int MaxEstimatedRowCount = 64 * 1024;

    private readonly ReadOnlyMemory<byte> _utf8;
    private readonly bool _isPooled;
    private readonly string _sourceName;
    private readonly int _byteOrderMarkLength;
    private byte[]? _ownedBuffer;
    private Row[]? _rows;
    private int _rowCount;
    private int[]? _buckets;
    private int _bucketMask;
    private LineIndex? _lineIndex;

    private TomlDocument(ReadOnlyMemory<byte> utf8, byte[]? ownedBuffer, string? sourceName)
    {
        _utf8 = utf8;
        _ownedBuffer = ownedBuffer;
        _isPooled = true;
        _sourceName = sourceName ?? string.Empty;
        _byteOrderMarkLength = utf8.Span.StartsWith((ReadOnlySpan<byte>)[0xEF, 0xBB, 0xBF]) ? 3 : 0;
        // A row takes 16 to 50 bytes of a usual document. The hash table is sized for it, so it is rarely rebuilt: growing it
        // rehashes every row. The estimate is capped: a large document can be mostly a long string, with few rows, and the
        // arrays grow when needed.
        var estimatedRowCount = Math.Clamp(utf8.Length / 16, 16, MaxEstimatedRowCount);
        _rows = ArrayPool<Row>.Shared.Rent(estimatedRowCount);
        var bucketCount = (int)BitOperations.RoundUpToPowerOf2((uint)estimatedRowCount);
        _buckets = ArrayPool<int>.Shared.Rent(bucketCount);
        _bucketMask = bucketCount - 1;
        _buckets.AsSpan(0, bucketCount).Clear();
    }

    // A clone: its arrays are not pooled
    private TomlDocument(byte[] utf8, Row[] rows, int rowCount, int[] buckets, int bucketMask, string sourceName, int byteOrderMarkLength)
    {
        _utf8 = utf8;
        _rows = rows;
        _rowCount = rowCount;
        _buckets = buckets;
        _bucketMask = bucketMask;
        _sourceName = sourceName;
        _byteOrderMarkLength = byteOrderMarkLength;
    }

    /// <summary>Gets the root table of the document.</summary>
    public TomlElement RootElement => new(this, RootRow);

    /// <summary>Gets the UTF-8 text of the document.</summary>
    public ReadOnlyMemory<byte> Utf8Text
    {
        get
        {
            CheckNotDisposed();
            return _utf8;
        }
    }

    internal string SourceName => _sourceName;

    internal int ByteOrderMarkLength => _byteOrderMarkLength;

    internal ReadOnlySpan<byte> Buffer => _utf8.Span;

    /// <summary>
    /// Parses a UTF-8 TOML document. The bytes are not copied, so they must not change while the document is used.
    /// </summary>
    /// <param name="utf8Toml">The UTF-8 bytes of the document. A UTF-8 byte order mark at the start is skipped.</param>
    /// <param name="options">The options of the parser.</param>
    /// <exception cref="TomlException">The document is not valid TOML, or is longer than <see cref="TomlDocumentOptions.MaxInputLength"/> bytes.</exception>
    public static TomlDocument Parse(ReadOnlyMemory<byte> utf8Toml, TomlDocumentOptions options = default)
    {
        options.ThrowIfInputTooLong(utf8Toml.Length, "bytes");
        return ParseCore(utf8Toml, ownedBuffer: null, options);
    }

    /// <summary>Parses a TOML document.</summary>
    /// <param name="toml">The text of the document.</param>
    /// <param name="options">The options of the parser.</param>
    /// <exception cref="TomlException">The document is not valid TOML, contains an unpaired surrogate, or is longer than <see cref="TomlDocumentOptions.MaxInputLength"/> characters.</exception>
    public static TomlDocument Parse(string toml, TomlDocumentOptions options = default)
    {
        ArgumentNullException.ThrowIfNull(toml);
        options.ThrowIfInputTooLong(toml.Length, "characters");
        var buffer = TranscodeToUtf8(toml, options.SourceName, out var length);
        return ParseCore(buffer.AsMemory(0, length), buffer, options);
    }

    /// <summary>Parses a UTF-8 TOML document read from a stream.</summary>
    /// <param name="utf8Toml">The stream to read, up to its end.</param>
    /// <param name="options">The options of the parser.</param>
    /// <exception cref="TomlException">The document is not valid TOML, or is longer than <see cref="TomlDocumentOptions.MaxInputLength"/> bytes. The stream is read no further than the limit.</exception>
    public static TomlDocument Parse(Stream utf8Toml, TomlDocumentOptions options = default)
    {
        ArgumentNullException.ThrowIfNull(utf8Toml);
        var buffer = ReadToEnd(utf8Toml, out var length, options.MaxInputLength);
        return ParseRead(buffer, length, options);
    }

    /// <summary>Parses a UTF-8 TOML document read from a stream.</summary>
    /// <param name="utf8Toml">The stream to read, up to its end.</param>
    /// <param name="options">The options of the parser.</param>
    /// <param name="cancellationToken">A token to cancel the reading.</param>
    /// <exception cref="TomlException">The document is not valid TOML, or is longer than <see cref="TomlDocumentOptions.MaxInputLength"/> bytes. The stream is read no further than the limit.</exception>
    public static async Task<TomlDocument> ParseAsync(Stream utf8Toml, TomlDocumentOptions options = default, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(utf8Toml);
        var (buffer, length) = await ReadToEndAsync(utf8Toml, cancellationToken, options.MaxInputLength).ConfigureAwait(false);
        return ParseRead(buffer, length, options);
    }

    private static TomlDocument ParseRead(byte[] rentedBuffer, int length, TomlDocumentOptions options)
    {
        try
        {
            options.ThrowIfInputTooLong(length, "bytes");
        }
        catch
        {
            ArrayPool<byte>.Shared.Return(rentedBuffer);
            throw;
        }

        return ParseCore(rentedBuffer.AsMemory(0, length), rentedBuffer, options);
    }

    internal static byte[] TranscodeToUtf8(string toml, string? sourceName, out int length)
    {
        var buffer = ArrayPool<byte>.Shared.Rent(Math.Max(1, Encoding.UTF8.GetMaxByteCount(toml.Length)));
        var status = Utf8.FromUtf16(toml, buffer, out var charsRead, out length, replaceInvalidSequences: false);
        if (status != OperationStatus.Done)
        {
            ArrayPool<byte>.Shared.Return(buffer);
            throw CreateUnpairedSurrogateException(toml, charsRead, sourceName);
        }

        return buffer;
    }

    private static TomlException CreateUnpairedSurrogateException(string toml, int index, string? sourceName)
    {
        var line = 0;
        var lineStart = 0;
        for (var i = 0; i < index; i++)
        {
            if (toml[i] == '\n')
            {
                line++;
                lineStart = i + 1;
            }
        }

        var position = new TomlTextPosition(index, line, index - lineStart);
        return new TomlException(new TomlSourceSpan(sourceName ?? string.Empty, position, position), $"The text contains an unpaired surrogate (U+{(int)toml[index]:X4}) at index {index}, which TOML cannot represent.");
    }

    // With maxLength, the stream is read no further than maxLength + 1 bytes: a length greater than maxLength means the stream is
    // longer than the limit
    internal static byte[] ReadToEnd(Stream stream, out int length, int maxLength = 0)
    {
        var buffer = ArrayPool<byte>.Shared.Rent(GetInitialStreamBufferSize(stream, maxLength));
        length = 0;
        try
        {
            while (true)
            {
                if (maxLength > 0 && length > maxLength)
                {
                    return buffer;
                }

                if (length == buffer.Length)
                {
                    buffer = Grow(buffer, length);
                }

                var count = GetReadCount(buffer, length, maxLength);

                var read = stream.Read(buffer, length, count);
                if (read == 0)
                {
                    return buffer;
                }

                length += read;
            }
        }
        catch
        {
            ArrayPool<byte>.Shared.Return(buffer);
            throw;
        }
    }

    internal static async Task<(byte[] Buffer, int Length)> ReadToEndAsync(Stream stream, CancellationToken cancellationToken, int maxLength = 0)
    {
        var buffer = ArrayPool<byte>.Shared.Rent(GetInitialStreamBufferSize(stream, maxLength));
        var length = 0;
        try
        {
            while (true)
            {
                if (maxLength > 0 && length > maxLength)
                {
                    return (buffer, length);
                }

                if (length == buffer.Length)
                {
                    buffer = Grow(buffer, length);
                }

                var count = GetReadCount(buffer, length, maxLength);

                var read = await stream.ReadAsync(buffer.AsMemory(length, count), cancellationToken).ConfigureAwait(false);
                if (read == 0)
                {
                    return (buffer, length);
                }

                length += read;
            }
        }
        catch
        {
            ArrayPool<byte>.Shared.Return(buffer);
            throw;
        }
    }

    private static int GetReadCount(byte[] buffer, int length, int maxLength)
    {
        var count = buffer.Length - length;
        return maxLength > 0 ? (int)Math.Min(count, (long)maxLength + 1 - length) : count;
    }

    private static int GetInitialStreamBufferSize(Stream stream, int maxLength)
    {
        var size = GetInitialStreamBufferSize(stream);
        return maxLength > 0 ? (int)Math.Min(size, (long)maxLength + 1) : size;
    }

    private static int GetInitialStreamBufferSize(Stream stream)
    {
        if (stream.CanSeek)
        {
            try
            {
                var remaining = stream.Length - stream.Position;
                if (remaining is >= 0 and < int.MaxValue - 1)
                {
                    // One more byte, so the end of the stream is read without growing the buffer
                    return (int)remaining + 1;
                }
            }
            catch (NotSupportedException)
            {
            }
        }

        return 16 * 1024;
    }

    private static byte[] Grow(byte[] buffer, int length)
    {
        var newLength = (int)Math.Min(Array.MaxLength, (long)buffer.Length * 2);
        if (newLength <= buffer.Length)
        {
            throw new InvalidOperationException("The TOML document is too large.");
        }

        var larger = ArrayPool<byte>.Shared.Rent(newLength);
        buffer.AsSpan(0, length).CopyTo(larger);
        ArrayPool<byte>.Shared.Return(buffer);
        return larger;
    }

    /// <summary>Returns the pooled memory of the document. Its elements cannot be used anymore.</summary>
    public void Dispose()
    {
        if (!_isPooled)
        {
            return;
        }

        var rows = _rows;
        if (rows is null)
        {
            return;
        }

        _rows = null;
        ArrayPool<Row>.Shared.Return(rows);
        if (_buckets is { } buckets)
        {
            _buckets = null;
            ArrayPool<int>.Shared.Return(buckets);
        }

        if (_ownedBuffer is { } owned)
        {
            _ownedBuffer = null;
            ArrayPool<byte>.Shared.Return(owned);
        }
    }

    /// <summary>Writes the document with a writer.</summary>
    /// <param name="writer">The writer.</param>
    public void WriteTo(Utf8TomlWriter writer)
    {
        RootElement.WriteTo(writer);
    }

    internal void CheckNotDisposed()
    {
        ObjectDisposedException.ThrowIf(_rows is null, this);
    }

    internal ref Row GetRow(int index)
    {
        CheckNotDisposed();
        Debug.Assert(index < _rowCount);
        return ref _rows![index];
    }

    internal ReadOnlySpan<byte> GetKeySpan(in Row row) => Buffer.Slice(row.KeyStart, row.KeyLength);

    internal ReadOnlySpan<byte> GetValueSpan(in Row row) => Buffer.Slice(row.Token.ValueStart, row.Token.ValueLength);

    internal TomlDocument Clone()
    {
        CheckNotDisposed();
        if (!_isPooled)
        {
            return this;
        }

        var bucketCount = _bucketMask + 1;
        return new TomlDocument(_utf8.ToArray(), _rows.AsSpan(0, _rowCount).ToArray(), _rowCount, _buckets.AsSpan(0, bucketCount).ToArray(), _bucketMask, _sourceName, _byteOrderMarkLength);
    }

    // Finds the child of a table by its decoded UTF-8 key
    internal int FindChild(int parent, ReadOnlySpan<byte> utf8Key)
    {
        CheckNotDisposed();
        var hash = ComputeKeyHash(parent, utf8Key);
        var rows = _rows!;
        var index = _buckets![hash & _bucketMask] - 1;
        while (index >= 0)
        {
            ref var row = ref rows[index];
            if (row.KeyHash == hash && row.Parent == parent && Utf8TomlStringDecoder.ValueEquals(GetKeySpan(row), row.KeyFlags, utf8Key))
            {
                return index;
            }

            index = row.NextInBucket - 1;
        }

        return -1;
    }

    private static int ComputeKeyHash(int parent, ReadOnlySpan<byte> decodedKey)
    {
        // The hash is randomized in each process, so the keys that collide cannot be computed in advance
        var hash = new HashCode();
        hash.Add(parent);
        hash.AddBytes(decodedKey);
        return hash.ToHashCode();
    }

    internal TomlSourceSpan GetSourceSpan(int startOffset, int endOffset)
    {
        // The end is the start of the last character, which can be several UTF-8 bytes
        var buffer = Buffer;
        var lastByte = endOffset;
        while (endOffset > startOffset && endOffset < buffer.Length && (buffer[endOffset] & 0xC0) == 0x80)
        {
            endOffset--;
        }

        var lines = _lineIndex ??= LineIndex.Create(Buffer, _byteOrderMarkLength);
        var start = lines.GetPosition(Buffer, startOffset);
        endOffset = Math.Max(startOffset, endOffset);
        var end = lines.GetPosition(Buffer, endOffset);

        // The end is inclusive and counts UTF-16 code units: a character outside the BMP (4 UTF-8 bytes) ends with its low surrogate
        if (lastByte > endOffset && endOffset < buffer.Length && (buffer[endOffset] & 0xF8) == 0xF0)
        {
            end = new TomlTextPosition(end.Offset + 1, end.Line, end.Column + 1);
        }

        return new TomlSourceSpan(_sourceName, start, end);
    }

    internal TomlTextPosition GetPosition(int offset)
    {
        var lines = _lineIndex ??= LineIndex.Create(Buffer, _byteOrderMarkLength);
        return lines.GetPosition(Buffer, offset);
    }

    private sealed class LineIndex(int[] starts, int[] charStarts, int byteOrderMarkLength)
    {
        private int _lastLine;

        private bool IsOnLine(int line, int offset) => (uint)line < (uint)starts.Length && starts[line] <= offset && (line + 1 == starts.Length || offset < starts[line + 1]);

        public static LineIndex Create(ReadOnlySpan<byte> buffer, int byteOrderMarkLength)
        {
            // The lines are counted first to allocate the arrays once
            var lineCount = buffer[byteOrderMarkLength..].Count((byte)'\n') + 1;
            var starts = new int[lineCount];
            var charStarts = new int[lineCount];
            starts[0] = byteOrderMarkLength;
            var position = byteOrderMarkLength;
            var chars = 0;
            for (var line = 1; line < lineCount; line++)
            {
                var index = buffer[position..].IndexOf((byte)'\n');
                chars += Encoding.UTF8.GetCharCount(buffer.Slice(position, index + 1));
                position += index + 1;
                starts[line] = position;
                charStarts[line] = chars;
            }

            return new LineIndex(starts, charStarts, byteOrderMarkLength);
        }

        public TomlTextPosition GetPosition(ReadOnlySpan<byte> buffer, int offset)
        {
            offset = Math.Clamp(offset, byteOrderMarkLength, buffer.Length);

            // The positions are usually requested in the order of the document: the line of the previous one, or the next line, is
            // checked before searching. A race between threads only makes the hint wrong, and a wrong hint is not used.
            var line = _lastLine;
            if (!IsOnLine(line, offset))
            {
                if (IsOnLine(line + 1, offset))
                {
                    line++;
                }
                else
                {
                    line = Array.BinarySearch(starts, offset);
                    if (line < 0)
                    {
                        line = ~line - 1;
                    }
                }

                _lastLine = line;
            }

            var column = Encoding.UTF8.GetCharCount(buffer[starts[line]..offset]);
            return new TomlTextPosition(charStarts[line] + column, line, column);
        }
    }

    internal enum RowKind : byte
    {
        // A scalar
        Value,
        Table,
        InlineTable,
        Array,
        ArrayOfTables,
    }

    [Flags]
    internal enum RowFlags : byte
    {
        None = 0,

        // A table created by a header path or a dotted key, that no header defined
        Implicit = 1,

        // A table that dotted keys created or extended: no header can define it
        FromDottedKeys = 2,
    }

    [StructLayout(LayoutKind.Auto)]
    internal struct Row
    {
        // The token of the value: a scalar, the [ or { of a container (its length covers the container), or the header of a table
        public Utf8TomlReader.TokenData Token;

        // The key of the element in its parent table, or -1 for an element of an array
        public int KeyStart;
        public int KeyLength;
        public int KeyTokenStart;
        public int KeyTokenLength;
        public int Parent;
        public int FirstChild;
        public int LastChild;
        public int NextSibling;
        public int ChildCount;
        public int NextInBucket;
        public int KeyHash;
        public int Depth;

        // Where the comments before the key or the header start: the end of the previous token, or -1
        public int TriviaStart;

        // For a table: the end of the last token of its last section, and the start of the next header or the end of the document
        public int SectionLastTokenEnd;
        public int SectionEnd;
        public Utf8TomlTokenFlags KeyFlags;
        public RowKind Kind;
        public RowFlags Flags;

        public readonly bool HasKey => KeyStart >= 0;

        public readonly bool HasToken => Token.Type != Utf8TomlTokenType.None;
    }
}
