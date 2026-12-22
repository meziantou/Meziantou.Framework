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
        AddRow(parent: -1, RowKind.Table, RowFlags.None);

        var containers = ArrayPool<int>.Shared.Rent(16);
        var containerCount = 0;
        var path = new KeyPath();
        try
        {
            var currentTable = RootRow;
            var pendingValue = -1;
            var lastTokenEnd = _byteOrderMarkLength;
            GetKey(_rows![RootRow]).TriviaStart = lastTokenEnd;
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
                        ref var previousTable = ref GetContainer(_rows![currentTable]);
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
                            GetKey(table).TriviaStart = headerTriviaStart;
                            GetContainer(table).SectionLastTokenEnd = headerEnd;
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
                            AddContainer(ref value);
                            CheckDepth(value, maxDepth, GetKey(value).KeyTokenStart);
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

            ref var lastTable = ref GetContainer(_rows![currentTable]);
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
            ref var key = ref GetKey(_rows![row]);
            if (key.TriviaStart < 0)
            {
                key.TriviaStart = triviaStart;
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

    private void CheckDepth(in Row container, int maxDepth, int position)
    {
        if (GetContainer(container).Depth > maxDepth)
        {
            throw new TomlException(GetSourceSpan(position, position), TomlDepthHelper.GetMaxDepthExceededMessage(maxDepth));
        }
    }

    private int AddArrayElement(int array, RowKind kind, in Utf8TomlReader.TokenData token, int maxDepth)
    {
        var row = AddRow(array, kind, RowFlags.None);
        ref var element = ref _rows![row];
        if (kind == RowKind.Value)
        {
            element.Token = token;
        }
        else
        {
            element.SetContainerToken(token);
            CheckDepth(element, maxDepth, token.Start);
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
            RowKind.ArrayOfTables => GetContainer(row).LastChild,
            _ => throw CreateKeyAlreadyDefinedException(segment, ref path, existing),
        };
    }

    private int DefineTableHeader(int parent, in Utf8TomlReader.TokenData segment, in Utf8TomlReader.TokenData headerToken, ref KeyPath path, int maxDepth)
    {
        var existing = FindChild(parent, segment, out var hash);
        if (existing < 0)
        {
            var table = AddTable(parent, segment, hash, RowFlags.None, maxDepth);
            _rows![table].SetContainerToken(headerToken);
            return table;
        }

        // A header can define a table that a previous header created implicitly, but not one created by dotted keys
        ref var row = ref _rows![existing];
        if (row.Kind == RowKind.Table && row.Flags == RowFlags.Implicit)
        {
            row.Flags = RowFlags.None;
            row.SetContainerToken(headerToken);
            ref var key = ref GetKey(row);
            key.KeyTokenStart = segment.Start;
            key.KeyTokenLength = segment.Length;
            return existing;
        }

        throw CreateKeyAlreadyDefinedException(segment, ref path, existing);
    }

    private int DefineArrayOfTablesHeader(int parent, in Utf8TomlReader.TokenData segment, in Utf8TomlReader.TokenData headerToken, ref KeyPath path, int maxDepth, int triviaStart)
    {
        var array = FindChild(parent, segment, out var hash);
        if (array < 0)
        {
            array = AddRow(parent, RowKind.ArrayOfTables, RowFlags.None, segment, hash);
            ref var arrayRow = ref _rows![array];
            arrayRow.SetContainerToken(headerToken);
            GetKey(arrayRow).TriviaStart = triviaStart;
            CheckDepth(arrayRow, maxDepth, segment.Start);
        }
        else if (_rows![array].Kind != RowKind.ArrayOfTables)
        {
            throw CreateKeyAlreadyDefinedException(segment, ref path, array);
        }

        var element = AddRow(array, RowKind.Table, RowFlags.None);
        ref var elementRow = ref _rows![element];
        elementRow.SetContainerToken(headerToken);
        ref var elementKey = ref GetKey(elementRow);
        elementKey.KeyTokenStart = segment.Start;
        elementKey.KeyTokenLength = segment.Length;
        CheckDepth(elementRow, maxDepth, segment.Start);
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
            return AddRow(parent, RowKind.Value, RowFlags.None, segment, hash);
        }

        // DuplicateKeyHandling only applies to key/value pairs: table headers always follow the TOML rules
        ref var row = ref _rows![existing];
        if (allowDuplicateKeys && row.Kind is RowKind.Value or RowKind.Array or RowKind.InlineTable)
        {
            ReplaceValue(ref row, segment);
            return existing;
        }

        throw CreateKeyAlreadyDefinedException(segment, ref path, existing);
    }

    // The new value replaces the previous one in its row, so it keeps its position in the table
    private void ReplaceValue(ref Row row, in Utf8TomlReader.TokenData segment)
    {
        // The keys of a previous inline table must not be found in the new value, which is the same row
        if (row.Kind == RowKind.InlineTable)
        {
            for (var child = GetContainer(row).FirstChild; child >= 0; child = _rows![child].NextSibling)
            {
                RemoveFromBuckets(_rows![child].KeyIndex);
            }
        }

        row.Token = default;
        row.Kind = RowKind.Value;
        row.Flags = RowFlags.None;
        ref var key = ref GetKey(row);
        SetKey(ref key, segment, key.KeyHash);
    }

    private int AddTable(int parent, in Utf8TomlReader.TokenData segment, int hash, RowFlags flags, int maxDepth)
    {
        var table = AddRow(parent, RowKind.Table, flags, segment, hash);
        CheckDepth(_rows![table], maxDepth, segment.Start);
        return table;
    }

    private static readonly Utf8TomlReader.TokenData NoKeyToken = new() { ValueStart = -1 };

    private int AddRow(int parent, RowKind kind, RowFlags flags, in Utf8TomlReader.TokenData keyToken, int hash)
    {
        var keyIndex = AddKey(_rowCount);
        SetKey(ref _keys![keyIndex], keyToken, hash);
        AddToBuckets(keyIndex);
        return AddRow(parent, kind, flags, keyIndex);
    }

    private int AddRow(int parent, RowKind kind, RowFlags flags)
    {
        // A table always has a key, even without a name, for the token of its header and its comments
        var keyIndex = -1;
        if (kind == RowKind.Table)
        {
            keyIndex = AddKey(_rowCount);
            SetKey(ref _keys![keyIndex], NoKeyToken, hash: 0);
        }

        return AddRow(parent, kind, flags, keyIndex);
    }

    private int AddRow(int parent, RowKind kind, RowFlags flags, int keyIndex)
    {
        if (_rowCount == _rows!.Length)
        {
            Grow(ref _rows, _rowCount);
        }

        var index = _rowCount++;

        // Every field is set: clearing the row first would write it twice
        ref var row = ref _rows[index];
        row.Token = default;
        row.Kind = kind;
        row.Flags = flags;
        row.Parent = parent;
        row.NextSibling = -1;

        row.KeyIndex = keyIndex;
        if (kind != RowKind.Value)
        {
            AddContainer(ref row);
        }

        if (parent >= 0)
        {
            ref var parentContainer = ref GetContainer(_rows[parent]);
            if (parentContainer.LastChild >= 0)
            {
                _rows[parentContainer.LastChild].NextSibling = index;
            }
            else
            {
                parentContainer.FirstChild = index;
            }

            parentContainer.LastChild = index;
            parentContainer.ChildCount++;
        }

        return index;
    }

    private void AddContainer(ref Row row)
    {
        if (_containerCount == _containers!.Length)
        {
            Grow(ref _containers, _containerCount);
        }

        // The root table is one level
        var depth = row.Parent >= 0 ? GetContainer(_rows![row.Parent]).Depth + 1 : 1;
        row.ContainerIndex = _containerCount;
        ref var container = ref _containers[_containerCount++];
        container.FirstChild = -1;
        container.LastChild = -1;
        container.ChildCount = 0;
        container.Depth = depth;
        container.SectionLastTokenEnd = -1;
        container.SectionEnd = -1;
    }

    // The caller sets the key
    private int AddKey(int row)
    {
        if (_keyCount == _keys!.Length)
        {
            Grow(ref _keys, _keyCount);
        }

        ref var key = ref _keys[_keyCount];
        key.Row = row;
        key.NextInBucket = 0;
        return _keyCount++;
    }

    private static void SetKey(ref KeyData key, in Utf8TomlReader.TokenData token, int hash)
    {
        key.KeyStart = token.ValueStart;
        key.KeyLength = token.ValueLength;
        key.KeyFlags = token.Flags;
        key.KeyTokenStart = token.Start;
        key.KeyTokenLength = token.Length;
        key.KeyHash = hash;
        key.TriviaStart = -1;
    }

    private static void Grow<T>(ref T[] array, int count)
    {
        var larger = ArrayPool<T>.Shared.Rent(array.Length * 2);
        array.AsSpan(0, count).CopyTo(larger);
        ArrayPool<T>.Shared.Return(array);
        array = larger;
    }

    private void AddToBuckets(int keyIndex)
    {
        var bucketCount = _bucketMask + 1;
        if (_keyCount > bucketCount)
        {
            var keys = _keys!;
            var newCount = bucketCount * 2;
            var buckets = ArrayPool<int>.Shared.Rent(newCount);
            buckets.AsSpan(0, newCount).Clear();
            var mask = newCount - 1;
            for (var i = 0; i < _keyCount; i++)
            {
                ref var existing = ref keys[i];
                if (i == keyIndex || !existing.HasKey)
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

        ref var key = ref _keys![keyIndex];
        var bucket = key.KeyHash & _bucketMask;
        key.NextInBucket = _buckets![bucket];
        _buckets[bucket] = keyIndex + 1;
    }

    private void RemoveFromBuckets(int keyIndex)
    {
        var keys = _keys!;
        ref var key = ref keys[keyIndex];
        ref var link = ref _buckets![key.KeyHash & _bucketMask];
        while (link != keyIndex + 1)
        {
            link = ref keys[link - 1].NextInBucket;
        }

        link = key.NextInBucket;

        // The key is not added again when the hash table grows
        key.KeyStart = -1;
    }

    private int FindChild(int parent, in Utf8TomlReader.TokenData segment, out int hash)
    {
        var raw = Buffer.Slice(segment.ValueStart, segment.ValueLength);
        if ((segment.Flags & Utf8TomlTokenFlags.RawValue) != Utf8TomlTokenFlags.None)
        {
            return FindChild(parent, raw, out hash);
        }

        byte[]? rented = null;
        var decoded = raw.Length <= StackallocKeyThreshold ? stackalloc byte[StackallocKeyThreshold] : (rented = ArrayPool<byte>.Shared.Rent(raw.Length));
        try
        {
            var length = Utf8TomlStringDecoder.Decode(raw, decoded);
            return FindChild(parent, decoded[..length], out hash);
        }
        finally
        {
            if (rented is not null)
            {
                TomlBufferPool.Return(rented, raw.Length);
            }
        }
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
        ref var existingKey = ref GetKey(_rows![existing]);
        var message = existingKey.KeyTokenLength > 0
            ? $"The key `{keyText}` is already defined at {GetPosition(existingKey.KeyTokenStart)} and cannot be redefined."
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
