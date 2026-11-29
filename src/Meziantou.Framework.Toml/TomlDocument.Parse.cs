using System.Buffers;
using System.Text;
using Meziantou.Framework.Toml.Helpers;

namespace Meziantou.Framework.Toml;

public sealed partial class TomlDocument
{
    private const int StackallocKeyThreshold = 256;

    // The document returns the rented buffer to the pool when it is disposed
    internal static TomlDocument ParseOwned(byte[] rentedBuffer, int length, TomlDocumentOptions options) => ParseCore(rentedBuffer.AsMemory(0, length), rentedBuffer, options);

    private static TomlDocument ParseCore(ReadOnlyMemory<byte> utf8, byte[]? ownedBuffer, TomlDocumentOptions options)
    {
        var document = new TomlDocument(utf8, ownedBuffer, options.SourceName);
        try
        {
            document.Build(options);
            return document;
        }
        catch
        {
            document.Dispose();
            throw;
        }
    }

    private void Build(TomlDocumentOptions options)
    {
        var maxDepth = options.EffectiveMaxDepth;
        var allowDuplicateKeys = options.DuplicateKeyHandling == TomlDuplicateKeyHandling.LastWins;
        var buffer = Buffer;
        var reader = new Utf8TomlReader(buffer, new Utf8TomlReaderOptions { MaxDepth = options.MaxDepth }) { SourceName = _sourceName };

        // The root table
        AddRow(parent: -1, RowKind.Table, RowFlags.None, keyToken: default, hasKey: false);
        _rows![RootRow].Depth = 1;

        var containers = ArrayPool<int>.Shared.Rent(16);
        var containerCount = 0;
        var path = new KeyPath();
        try
        {
            var currentTable = RootRow;
            var pendingValue = -1;
            var lastTokenEnd = _byteOrderMarkLength;
            _rows[RootRow].TriviaStart = lastTokenEnd;
            while (reader.Read())
            {
                var token = reader.Token;
                switch (token.Type)
                {
                    case Utf8TomlTokenType.TableHeader:
                    case Utf8TomlTokenType.ArrayOfTablesHeader:
                    {
                        var isArrayOfTables = token.Type == Utf8TomlTokenType.ArrayOfTablesHeader;
                        var headerToken = token;
                        var headerTriviaStart = lastTokenEnd;
                        ref var previousTable = ref _rows![currentTable];
                        previousTable.SectionEnd = token.Start;
                        previousTable.SectionLastTokenEnd = lastTokenEnd;
                        path.Clear();
                        var node = RootRow;
                        while (true)
                        {
                            reader.Read();
                            var segment = reader.Token;
                            path.Add(segment);
                            if ((segment.Flags & Utf8TomlTokenFlags.LastKeySegment) == Utf8TomlTokenFlags.None)
                            {
                                node = DefineHeaderPrefix(node, segment, ref path, maxDepth);
                                continue;
                            }

                            currentTable = isArrayOfTables
                                ? DefineArrayOfTablesHeader(node, segment, headerToken, ref path, maxDepth, headerTriviaStart)
                                : DefineTableHeader(node, segment, headerToken, ref path, maxDepth);

                            // The header ends with ] or ]], which the reader reads with the next token
                            var headerEnd = SkipWhitespace(buffer, segment.Start + segment.Length) + (isArrayOfTables ? 2 : 1);
                            ref var table = ref _rows![currentTable];
                            table.TriviaStart = headerTriviaStart;
                            table.SectionLastTokenEnd = headerEnd;
                            lastTokenEnd = headerEnd;
                            break;
                        }

                        break;
                    }

                    case Utf8TomlTokenType.PropertyName:
                    {
                        var node = containerCount > 0 ? containers[containerCount - 1] : currentTable;
                        var keyTriviaStart = lastTokenEnd;
                        path.Clear();
                        while (true)
                        {
                            var segment = reader.Token;
                            path.Add(segment);
                            if ((segment.Flags & Utf8TomlTokenFlags.LastKeySegment) == Utf8TomlTokenFlags.None)
                            {
                                node = DefineKeyPrefix(node, segment, ref path, maxDepth);
                                SetKeyTriviaStart(node, ref keyTriviaStart);
                                reader.Read();
                                continue;
                            }

                            pendingValue = DefineKey(node, segment, ref path, allowDuplicateKeys);
                            SetKeyTriviaStart(pendingValue, ref keyTriviaStart);
                            break;
                        }

                        break;
                    }

                    case Utf8TomlTokenType.StartArray:
                    case Utf8TomlTokenType.StartInlineTable:
                    {
                        var kind = token.Type == Utf8TomlTokenType.StartArray ? RowKind.Array : RowKind.InlineTable;
                        int row;
                        if (pendingValue >= 0)
                        {
                            row = pendingValue;
                            pendingValue = -1;
                            ref var value = ref _rows![row];
                            value.Kind = kind;
                            value.Token = token;
                            value.Depth = _rows[value.Parent].Depth + 1;
                            CheckDepth(value.Depth, maxDepth, value.KeyTokenStart);
                        }
                        else
                        {
                            row = AddArrayElement(containers[containerCount - 1], kind, token, maxDepth);
                        }

                        if (containerCount == containers.Length)
                        {
                            var larger = ArrayPool<int>.Shared.Rent(containers.Length * 2);
                            containers.AsSpan(0, containerCount).CopyTo(larger);
                            ArrayPool<int>.Shared.Return(containers);
                            containers = larger;
                        }

                        containers[containerCount++] = row;
                        lastTokenEnd = token.Start + 1;
                        break;
                    }

                    case Utf8TomlTokenType.EndArray:
                    case Utf8TomlTokenType.EndInlineTable:
                    {
                        ref var container = ref _rows![containers[--containerCount]];
                        var end = token.Start + 1;
                        container.Token.Length = end - container.Token.Start;
                        container.Token.ValueLength = container.Token.Length;
                        lastTokenEnd = end;
                        break;
                    }

                    case Utf8TomlTokenType.Comment:
                        break;

                    default:
                        if (pendingValue >= 0)
                        {
                            _rows![pendingValue].Token = token;
                            pendingValue = -1;
                        }
                        else
                        {
                            AddArrayElement(containers[containerCount - 1], RowKind.Value, token, maxDepth);
                        }

                        lastTokenEnd = token.Start + token.Length;

                        break;
                }
            }

            ref var lastTable = ref _rows![currentTable];
            lastTable.SectionEnd = buffer.Length;
            lastTable.SectionLastTokenEnd = lastTokenEnd;
        }
        finally
        {
            ArrayPool<int>.Shared.Return(containers);
            path.Dispose();
        }
    }

    // The comments before a key belong to its first segment
    private void SetKeyTriviaStart(int row, ref int triviaStart)
    {
        if (triviaStart >= 0)
        {
            ref var keyRow = ref _rows![row];
            if (keyRow.TriviaStart < 0)
            {
                keyRow.TriviaStart = triviaStart;
            }

            triviaStart = -1;
        }
    }

    private static int SkipWhitespace(ReadOnlySpan<byte> buffer, int position)
    {
        while (position < buffer.Length && buffer[position] is (byte)' ' or (byte)'\t')
        {
            position++;
        }

        return position;
    }

    private void CheckDepth(int depth, int maxDepth, int position)
    {
        if (depth > maxDepth)
        {
            throw new TomlException(GetSourceSpan(position, position), TomlDepthHelper.GetMaxDepthExceededMessage(maxDepth));
        }
    }

    private int AddArrayElement(int array, RowKind kind, in Utf8TomlReader.TokenData token, int maxDepth)
    {
        var row = AddRow(array, kind, RowFlags.None, keyToken: default, hasKey: false);
        ref var element = ref _rows![row];
        element.Token = token;
        if (kind != RowKind.Value)
        {
            element.Depth = _rows[array].Depth + 1;
            CheckDepth(element.Depth, maxDepth, token.Start);
        }

        return row;
    }

    private int DefineHeaderPrefix(int parent, in Utf8TomlReader.TokenData segment, ref KeyPath path, int maxDepth)
    {
        var existing = FindChild(parent, segment, out var hash);
        if (existing < 0)
        {
            return AddTable(parent, segment, hash, RowFlags.Implicit, maxDepth);
        }

        ref var row = ref _rows![existing];
        return row.Kind switch
        {
            RowKind.Table => existing,
            RowKind.ArrayOfTables => row.LastChild,
            _ => throw CreateKeyAlreadyDefinedException(segment, ref path, existing),
        };
    }

    private int DefineTableHeader(int parent, in Utf8TomlReader.TokenData segment, in Utf8TomlReader.TokenData headerToken, ref KeyPath path, int maxDepth)
    {
        var existing = FindChild(parent, segment, out var hash);
        if (existing < 0)
        {
            var table = AddTable(parent, segment, hash, RowFlags.None, maxDepth);
            _rows![table].Token = headerToken;
            return table;
        }

        // A header can define a table that a previous header created implicitly, but not one created by dotted keys
        ref var row = ref _rows![existing];
        if (row.Kind == RowKind.Table && row.Flags == RowFlags.Implicit)
        {
            row.Flags = RowFlags.None;
            row.Token = headerToken;
            row.KeyTokenStart = segment.Start;
            row.KeyTokenLength = segment.Length;
            return existing;
        }

        throw CreateKeyAlreadyDefinedException(segment, ref path, existing);
    }

    private int DefineArrayOfTablesHeader(int parent, in Utf8TomlReader.TokenData segment, in Utf8TomlReader.TokenData headerToken, ref KeyPath path, int maxDepth, int triviaStart)
    {
        var array = FindChild(parent, segment, out var hash);
        if (array < 0)
        {
            array = AddRow(parent, RowKind.ArrayOfTables, RowFlags.None, segment, hasKey: true, hash);
            ref var arrayRow = ref _rows![array];
            arrayRow.Token = headerToken;
            arrayRow.TriviaStart = triviaStart;
            arrayRow.Depth = _rows[parent].Depth + 1;
            CheckDepth(arrayRow.Depth, maxDepth, segment.Start);
        }
        else if (_rows![array].Kind != RowKind.ArrayOfTables)
        {
            throw CreateKeyAlreadyDefinedException(segment, ref path, array);
        }

        var element = AddRow(array, RowKind.Table, RowFlags.None, keyToken: default, hasKey: false);
        ref var elementRow = ref _rows![element];
        elementRow.Token = headerToken;
        elementRow.KeyTokenStart = segment.Start;
        elementRow.KeyTokenLength = segment.Length;
        elementRow.Depth = _rows[array].Depth + 1;
        CheckDepth(elementRow.Depth, maxDepth, segment.Start);
        return element;
    }

    private int DefineKeyPrefix(int parent, in Utf8TomlReader.TokenData segment, ref KeyPath path, int maxDepth)
    {
        var existing = FindChild(parent, segment, out var hash);
        if (existing < 0)
        {
            return AddTable(parent, segment, hash, RowFlags.Implicit | RowFlags.FromDottedKeys, maxDepth);
        }

        // Dotted keys can only extend tables that no header defined. Once extended, a header cannot define the table.
        ref var row = ref _rows![existing];
        if (row.Kind == RowKind.Table && (row.Flags & RowFlags.Implicit) != RowFlags.None)
        {
            row.Flags |= RowFlags.FromDottedKeys;
            return existing;
        }

        throw CreateKeyAlreadyDefinedException(segment, ref path, existing);
    }

    private int DefineKey(int parent, in Utf8TomlReader.TokenData segment, ref KeyPath path, bool allowDuplicateKeys)
    {
        var existing = FindChild(parent, segment, out var hash);
        if (existing < 0)
        {
            return AddRow(parent, RowKind.Value, RowFlags.None, segment, hasKey: true, hash);
        }

        // DuplicateKeyHandling only applies to key/value pairs: table headers always follow the TOML rules
        ref var row = ref _rows![existing];
        if (allowDuplicateKeys && row.Kind is RowKind.Value or RowKind.Array or RowKind.InlineTable)
        {
            return ReplaceValue(parent, existing, segment, hash);
        }

        throw CreateKeyAlreadyDefinedException(segment, ref path, existing);
    }

    // The new value replaces the previous one, at its position. The previous row stays, detached: the keys of a previous
    // inline table must not be found in the new value.
    private int ReplaceValue(int parent, int existing, in Utf8TomlReader.TokenData segment, int hash)
    {
        var previousLast = _rows![parent].LastChild;
        var replacement = AddRow(parent, RowKind.Value, RowFlags.None, segment, hasKey: true, hash);
        var rows = _rows!;
        ref var parentRow = ref rows[parent];

        // Remove the new row from the end of the children
        rows[previousLast].NextSibling = -1;
        parentRow.LastChild = previousLast;
        parentRow.ChildCount--;

        // Put it where the previous value was
        var previous = -1;
        for (var child = parentRow.FirstChild; child != existing; child = rows[child].NextSibling)
        {
            previous = child;
        }

        if (previous < 0)
        {
            parentRow.FirstChild = replacement;
        }
        else
        {
            rows[previous].NextSibling = replacement;
        }

        rows[replacement].NextSibling = rows[existing].NextSibling;
        if (parentRow.LastChild == existing)
        {
            parentRow.LastChild = replacement;
        }

        rows[existing].Parent = -2;
        rows[existing].NextSibling = -1;
        return replacement;
    }

    private int AddTable(int parent,in Utf8TomlReader.TokenData segment, int hash, RowFlags flags, int maxDepth)
    {
        var table = AddRow(parent, RowKind.Table, flags, segment, hasKey: true, hash);
        ref var row = ref _rows![table];
        row.Depth = _rows[parent].Depth + 1;
        CheckDepth(row.Depth, maxDepth, segment.Start);
        return table;
    }

    private int AddRow(int parent, RowKind kind, RowFlags flags, in Utf8TomlReader.TokenData keyToken, bool hasKey, int hash = 0)
    {
        if (_rowCount == _rows!.Length)
        {
            var larger = ArrayPool<Row>.Shared.Rent(_rows.Length * 2);
            _rows.AsSpan(0, _rowCount).CopyTo(larger);
            ArrayPool<Row>.Shared.Return(_rows);
            _rows = larger;
        }

        var index = _rowCount++;
        // Every field is set: clearing the row first would write it twice
        ref var row = ref _rows[index];
        row.Token = default;
        row.Kind = kind;
        row.Flags = flags;
        row.Parent = parent;
        row.FirstChild = -1;
        row.LastChild = -1;
        row.NextSibling = -1;
        row.ChildCount = 0;
        row.NextInBucket = 0;
        row.TriviaStart = -1;
        row.SectionLastTokenEnd = -1;
        row.SectionEnd = -1;
        row.Depth = parent >= 0 ? _rows[parent].Depth : 0;
        if (hasKey)
        {
            row.KeyStart = keyToken.ValueStart;
            row.KeyLength = keyToken.ValueLength;
            row.KeyFlags = keyToken.Flags;
            row.KeyTokenStart = keyToken.Start;
            row.KeyTokenLength = keyToken.Length;
            row.KeyHash = hash;
            AddToBuckets(index);
        }
        else
        {
            row.KeyStart = -1;
            row.KeyLength = 0;
            row.KeyFlags = Utf8TomlTokenFlags.None;
            row.KeyTokenStart = 0;
            row.KeyTokenLength = 0;
            row.KeyHash = 0;
        }

        if (parent >= 0)
        {
            ref var parentRow = ref _rows[parent];
            if (parentRow.LastChild >= 0)
            {
                _rows[parentRow.LastChild].NextSibling = index;
            }
            else
            {
                parentRow.FirstChild = index;
            }

            parentRow.LastChild = index;
            parentRow.ChildCount++;
        }

        return index;
    }

    private void AddToBuckets(int index)
    {
        var bucketCount = _bucketMask + 1;
        if (_rowCount > bucketCount)
        {
            var newCount = bucketCount * 2;
            var buckets = ArrayPool<int>.Shared.Rent(newCount);
            buckets.AsSpan(0, newCount).Clear();
            var mask = newCount - 1;
            var rows = _rows!;
            for (var i = 0; i < _rowCount; i++)
            {
                ref var existing = ref rows[i];
                if (i == index || !existing.HasKey)
                {
                    continue;
                }

                var existingBucket = existing.KeyHash & mask;
                existing.NextInBucket = buckets[existingBucket];
                buckets[existingBucket] = i + 1;
            }

            ArrayPool<int>.Shared.Return(_buckets!);
            _buckets = buckets;
            _bucketMask = mask;
        }

        ref var row = ref _rows![index];
        var bucket = row.KeyHash & _bucketMask;
        row.NextInBucket = _buckets![bucket];
        _buckets[bucket] = index + 1;
    }

    private int FindChild(int parent, in Utf8TomlReader.TokenData segment, out int hash)
    {
        var raw = Buffer.Slice(segment.ValueStart, segment.ValueLength);
        if ((segment.Flags & Utf8TomlTokenFlags.RawValue) != Utf8TomlTokenFlags.None)
        {
            return FindChildCore(parent, raw, out hash);
        }

        byte[]? rented = null;
        var decoded = raw.Length <= StackallocKeyThreshold ? stackalloc byte[StackallocKeyThreshold] : (rented = ArrayPool<byte>.Shared.Rent(raw.Length));
        try
        {
            var length = Utf8TomlStringDecoder.Decode(raw, decoded);
            return FindChildCore(parent, decoded[..length], out hash);
        }
        finally
        {
            if (rented is not null)
            {
                ArrayPool<byte>.Shared.Return(rented);
            }
        }
    }

    private int FindChildCore(int parent, ReadOnlySpan<byte> decodedKey, out int hash)
    {
        hash = ComputeKeyHash(parent, decodedKey);
        var rows = _rows!;
        var index = _buckets![hash & _bucketMask] - 1;
        while (index >= 0)
        {
            ref var row = ref rows[index];
            if (row.KeyHash == hash && row.Parent == parent && Utf8TomlStringDecoder.ValueEquals(GetKeySpan(row), row.KeyFlags, decodedKey))
            {
                return index;
            }

            index = row.NextInBucket - 1;
        }

        return -1;
    }

    private TomlException CreateKeyAlreadyDefinedException(in Utf8TomlReader.TokenData segment, ref KeyPath path, int existing)
    {
        var buffer = Buffer;
        var name = new StringBuilder();
        for (var i = 0; i < path.Count; i++)
        {
            if (i > 0)
            {
                name.Append('.');
            }

            var (start, length) = path[i];
            name.Append(Encoding.UTF8.GetString(buffer.Slice(start, length)));
        }

        var keyText = TomlErrorText.ToPrintable(Encoding.UTF8.GetBytes(name.ToString()));
        ref var existingRow = ref _rows![existing];
        var message = existingRow.KeyTokenLength > 0
            ? $"The key `{keyText}` is already defined at {GetPosition(existingRow.KeyTokenStart)} and cannot be redefined."
            : $"The key `{keyText}` is already defined and cannot be redefined.";
        return new TomlException(GetSourceSpan(segment.Start, segment.Start + segment.Length - 1), message);
    }

    // The raw segments of the key being defined, for error messages
    private struct KeyPath : IDisposable
    {
        private int[]? _items;

        public int Count { get; private set; }

        public readonly (int Start, int Length) this[int index] => (_items![index * 2], _items[(index * 2) + 1]);

        public void Clear() => Count = 0;

        public void Add(in Utf8TomlReader.TokenData segment)
        {
            _items ??= ArrayPool<int>.Shared.Rent(16);
            if ((Count * 2) + 2 > _items.Length)
            {
                var larger = ArrayPool<int>.Shared.Rent(_items.Length * 2);
                _items.AsSpan(0, Count * 2).CopyTo(larger);
                ArrayPool<int>.Shared.Return(_items);
                _items = larger;
            }

            _items[Count * 2] = segment.Start;
            _items[(Count * 2) + 1] = segment.Length;
            Count++;
        }

        public void Dispose()
        {
            if (_items is not null)
            {
                ArrayPool<int>.Shared.Return(_items);
                _items = null;
            }
        }
    }
}
