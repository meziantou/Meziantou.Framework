using System.Buffers;
using System.Diagnostics;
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

    // The most rows, keys and hash buckets a document is created with, about 6 MB: a larger document grows them
    private const int MaxEstimatedRowCount = 64 * 1024;

    private readonly ReadOnlyMemory<byte> _utf8;

    // The array that starts with the text, or null when the memory belongs to the caller: getting the span of an array is cheaper than
    // getting the one of a ReadOnlyMemory, and each key and value needs it
    private readonly byte[]? _array;
    private readonly int _length;
    private readonly bool _isPooled;
    private readonly string _sourceName;
    private readonly int _byteOrderMarkLength;
    private byte[]? _ownedBuffer;

    // The rows only contain what every value needs. The keys and the containers have their own arrays, so an element of a large
    // array takes a single row of 48 bytes.
    private Row[]? _rows;
    private int _rowCount;
    private KeyData[]? _keys;
    private int _keyCount;
    private ContainerData[]? _containers;
    private int _containerCount;

    // The hash table of the keys of the tables that have more than MaxLinearSearchKeyCount keys: the index of the first key of each
    // bucket, plus one. It is null when no table is that large.
    private int[]? _buckets;
    private int _bucketMask;
    private int _hashedKeyCount;
    private LineIndex? _lineIndex;

    private TomlDocument(ReadOnlyMemory<byte> utf8, byte[]? ownedBuffer, string? sourceName)
    {
        _utf8 = utf8;
        _length = utf8.Length;
        _array = ownedBuffer;
        _ownedBuffer = ownedBuffer;
        _isPooled = true;
        _sourceName = sourceName ?? string.Empty;
        _byteOrderMarkLength = utf8.Span.StartsWith((ReadOnlySpan<byte>)[0xEF, 0xBB, 0xBF]) ? 3 : 0;
        var estimatedRowCount = GetEstimatedRowCount(utf8.Length);
        _rows = ArrayPool<Row>.Shared.Rent(estimatedRowCount);
        _keys = ArrayPool<KeyData>.Shared.Rent(estimatedRowCount);
        _containers = ArrayPool<ContainerData>.Shared.Rent(Math.Max(16, estimatedRowCount / 4));
    }

    // A row takes 16 to 50 bytes of a usual document. The hash table is sized for twice as many keys, so that few keys share
    // a bucket and it is rarely rebuilt: growing it visits every key. The estimate is capped: a large document can be mostly a
    // long string, with few rows, and the arrays grow when needed.
    private static int GetEstimatedRowCount(int length) => Math.Clamp(length / 16, 16, MaxEstimatedRowCount);

    // A clone: its arrays are not pooled
    private TomlDocument(TomlDocument document)
    {
        _array = document._utf8.ToArray();
        _utf8 = _array;
        _length = _array.Length;
        _rows = document._rows.AsSpan(0, document._rowCount).ToArray();
        _rowCount = document._rowCount;
        _keys = document._keys.AsSpan(0, document._keyCount).ToArray();
        _keyCount = document._keyCount;
        _containers = document._containers.AsSpan(0, document._containerCount).ToArray();
        _containerCount = document._containerCount;
        _buckets = document._buckets?.AsSpan(0, document._bucketMask + 1).ToArray();
        _bucketMask = document._bucketMask;
        _hashedKeyCount = document._hashedKeyCount;
        _sourceName = document._sourceName;
        _byteOrderMarkLength = document._byteOrderMarkLength;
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

    internal ReadOnlySpan<byte> Buffer => _array is { } array ? new ReadOnlySpan<byte>(array, 0, _length) : _utf8.Span;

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
        return ParseCore(buffer.AsMemory(0, length), buffer, options, isValidUtf8: true);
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
            TomlBufferPool.Return(rentedBuffer, length);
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
            TomlBufferPool.Return(buffer, buffer.Length);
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
            TomlBufferPool.Return(buffer, buffer.Length);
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
            TomlBufferPool.Return(buffer, buffer.Length);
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
        TomlBufferPool.Return(buffer, length);
        return larger;
    }

    /// <summary>Returns the pooled memory of the document. Its elements cannot be used anymore.</summary>
    public void Dispose()
    {
        if (!_isPooled)
        {
            return;
        }

        // Each array is taken atomically: returning it twice to the pool, when several threads dispose the document, would give the
        // same array to two unrelated parts of the application
        Return(ref _rows);
        Return(ref _keys);
        Return(ref _containers);
        Return(ref _buckets);
        if (Interlocked.Exchange(ref _ownedBuffer, null) is { } owned)
        {
            TomlBufferPool.Return(owned, _utf8.Length);
        }

        static void Return<T>(ref T[]? field)
        {
            if (Interlocked.Exchange(ref field, null) is { } array)
            {
                ArrayPool<T>.Shared.Return(array);
            }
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

    // The key of a value of a table, or of a table. The elements of the arrays have no key, except the ones of the arrays of
    // tables: theirs is the token of the last key of their header.
    internal ref KeyData GetKey(in Row row) => ref _keys![row.KeyIndex];

    // The children of a table or an array
    internal ref ContainerData GetContainer(in Row row)
    {
        Debug.Assert(row.Kind != RowKind.Value);
        return ref _containers![row.ContainerIndex];
    }

    internal ReadOnlySpan<byte> GetKeySpan(in KeyData key) => Buffer.Slice(key.KeyStart, key.KeyLength);

    internal string GetKeyName(in Row row, KeyNameCache? cache = null)
    {
        ref var key = ref GetKey(row);
        var utf8 = GetKeySpan(key);
        if (cache is null || utf8.IsEmpty || !Utf8TomlStringDecoder.IsRaw(key.KeyFlags))
        {
            return Utf8TomlStringDecoder.GetString(utf8, key.KeyFlags);
        }

        return cache.GetName(Buffer, key.KeyStart, key.KeyLength);
    }

    // Null when the document has few keys
    internal KeyNameCache? CreateKeyNameCache() => _keyCount >= KeyNameCache.MinDocumentKeyCount ? new KeyNameCache() : null;

    internal ReadOnlySpan<byte> GetValueSpan(in Row row) => Buffer.Slice(row.Token.ValueStart, row.Token.ValueLength);

    internal TomlDocument Clone()
    {
        CheckNotDisposed();
        if (!_isPooled)
        {
            return this;
        }

        return new TomlDocument(this);
    }

    // Finds the child of a table by its decoded UTF-8 key
    internal int FindChild(int parent, ReadOnlySpan<byte> utf8Key)
    {
        CheckNotDisposed();
        return FindChild(parent, utf8Key, out _);
    }

    // The hash of a key of a small table is its fingerprint: it is cheaper, and only tells most of the different keys apart
    private int FindChild(int parent, ReadOnlySpan<byte> decodedKey, out int hash)
    {
        ref var container = ref GetContainer(_rows![parent]);
        if (container.ChildCount > MaxLinearSearchKeyCount)
        {
            return FindHashedChild(parent, decodedKey, out hash);
        }

        hash = TomlKeyHash.ComputeFingerprint(decodedKey);
        if ((container.KeyFingerprints & TomlKeyHash.GetFingerprintBit(hash)) == 0)
        {
            return -1;
        }

        var last = container.LastChild;

        // The last key is the most likely one: the tables of an array, or the dotted keys of a table, usually follow each other
        if (HasKey(last, decodedKey, hash))
        {
            return last;
        }

        for (var child = container.FirstChild; child != last; child = _rows![child].NextSibling)
        {
            if (HasKey(child, decodedKey, hash))
            {
                return child;
            }
        }

        return -1;
    }

    private bool HasKey(int row, ReadOnlySpan<byte> decodedKey, int hash)
    {
        ref var key = ref GetKey(_rows![row]);
        return key.KeyHash == hash && Utf8TomlStringDecoder.ValueEquals(GetKeySpan(key), key.KeyFlags, decodedKey);
    }

    private int FindHashedChild(int parent, ReadOnlySpan<byte> decodedKey, out int hash)
    {
        hash = TomlKeyHash.Compute(parent, decodedKey);
        var keys = _keys!;
        var index = _buckets![hash & _bucketMask] - 1;
        while (index >= 0)
        {
            ref var key = ref keys[index];
            if (key.KeyHash == hash && _rows![key.Row].Parent == parent && Utf8TomlStringDecoder.ValueEquals(GetKeySpan(key), key.KeyFlags, decodedKey))
            {
                return key.Row;
            }

            index = key.NextInBucket - 1;
        }

        return -1;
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
        // The columns closer to the start of the line are counted from it
        private const int MinCachedColumn = 256;

        private int _lastLine;

        // The last position whose column was computed: its offset in the high 32 bits, and its column in the low ones. The next
        // position of the same line is counted from it, so the positions of a long line are not all counted from its start. It is a
        // single field so that threads never see the offset of a position with the column of another.
        private long _lastColumn;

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

            var column = GetColumn(buffer, line, offset);
            return new TomlTextPosition(charStarts[line] + column, line, column);
        }

        private int GetColumn(ReadOnlySpan<byte> buffer, int line, int offset)
        {
            var lineStart = starts[line];
            if (offset - lineStart <= MinCachedColumn)
            {
                return Encoding.UTF8.GetCharCount(buffer[lineStart..offset]);
            }

            // The number of characters before and after an offset can only be added when it is not in the middle of a character
            var isCharacterStart = offset == buffer.Length || (buffer[offset] & 0xC0) != 0x80;
            var last = Volatile.Read(ref _lastColumn);
            var lastOffset = (int)(last >> 32);
            var lastColumn = (int)last;
            int column;
            if (lastOffset > lineStart && lastOffset <= offset)
            {
                column = lastColumn + Encoding.UTF8.GetCharCount(buffer[lastOffset..offset]);
            }
            else if (isCharacterStart && lastOffset > offset && IsOnLine(line, lastOffset) && lastOffset - offset < offset - lineStart)
            {
                column = lastColumn - Encoding.UTF8.GetCharCount(buffer[offset..lastOffset]);
            }
            else
            {
                column = Encoding.UTF8.GetCharCount(buffer[lineStart..offset]);
            }

            if (isCharacterStart)
            {
                Volatile.Write(ref _lastColumn, ((long)offset << 32) | (uint)column);
            }

            return column;
        }
    }

    // The tables of a document usually have the same keys: the last names read are kept, so most of their strings are created once.
    // A cache is used by a single thread, with a single document.
    internal sealed class KeyNameCache
    {
        // The keys of a table are different: those of a large table would only replace the entries
        public const int MaxTableKeyCount = 64;

        private const int EntryCountBits = 8;

        private const int EntryCount = 1 << EntryCountBits;

        // The strings of a smaller document take less memory than the cache
        public const int MinDocumentKeyCount = EntryCount;

        private readonly Entry[] _entries = new Entry[EntryCount];

        // The key is not empty, and has no escape sequence
        public string GetName(ReadOnlySpan<byte> buffer, int start, int length)
        {
            var utf8 = buffer.Slice(start, length);

            // The multiplication mixes the bytes in the high bits. Two names with the same index replace each other.
            var value = utf8[0] | ((uint)utf8[length / 2] << 8) | ((uint)utf8[^1] << 16) | ((uint)length << 24);
            ref var entry = ref _entries[unchecked(value * 2654435769u) >> (32 - EntryCountBits)];
            if (entry.Name is null || !buffer.Slice(entry.Start, entry.Length).SequenceEqual(utf8))
            {
                entry.Start = start;
                entry.Length = length;
                entry.Name = Encoding.UTF8.GetString(utf8);
            }

            return entry.Name;
        }

        [StructLayout(LayoutKind.Auto)]
        private struct Entry
        {
            public string? Name;
            public int Start;
            public int Length;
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
        public int Parent;
        public int NextSibling;

        // The index in _keys, or -1 for an element of an array, except an array of tables
        public int KeyIndex;
        public RowKind Kind;
        public RowFlags Flags;

        public readonly bool HasToken => Token.Type != Utf8TomlTokenType.None;

        // The index in _containers of a table or an array. The token of a container has no data, so its field is used to keep the
        // row small.
        public int ContainerIndex
        {
            readonly get => (int)Token.Data;
            set => Token.Data = value;
        }

        public void SetContainerToken(in Utf8TomlReader.TokenData token)
        {
            var containerIndex = ContainerIndex;
            token.CopyTo(ref Token);
            ContainerIndex = containerIndex;
        }
    }

    [StructLayout(LayoutKind.Auto)]
    internal struct KeyData
    {
        // The row that has the key
        public int Row;

        // The key of the row in its parent table, or -1 for the root table and for the elements of the arrays of tables
        public int KeyStart;
        public int KeyLength;
        public int KeyTokenStart;
        public int KeyTokenLength;
        public int KeyHash;
        public int NextInBucket;

        // Where the comments before the key or the header start: the end of the previous token, or -1
        public int TriviaStart;
        public Utf8TomlTokenFlags KeyFlags;

        public readonly bool HasKey => KeyStart >= 0;
    }

    [StructLayout(LayoutKind.Auto)]
    internal struct ContainerData
    {
        public int FirstChild;
        public int LastChild;
        public int ChildCount;
        public int Depth;

        // For a table: the end of the last token of its last section, and the start of the next header or the end of the document
        public int SectionLastTokenEnd;
        public int SectionEnd;

        // For a small table: a bit for the fingerprint of each key. Most of the keys that are not in the table are not searched.
        public ulong KeyFingerprints;

        // For an array or an inline table that is being parsed: the row of the one that contains it, or -1
        public int OpenParent
        {
            readonly get => SectionLastTokenEnd;
            set => SectionLastTokenEnd = value;
        }
    }
}
