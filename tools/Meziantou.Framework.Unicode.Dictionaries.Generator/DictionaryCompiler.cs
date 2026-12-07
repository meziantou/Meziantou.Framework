using System.Globalization;
using Meziantou.Framework;

namespace UnicodeDictionariesGenerator;

/// <summary>
/// Compiles the word lists of ICU (<c>data/brkitr/dictionaries/*dict.txt</c> of the ICU data release) into the format read
/// by <see cref="IcuWordDictionary"/>. A list is read as <c>gendict</c> reads it and compiled into a trie, with the options
/// of the ICU build (<c>icu4c/source/data/BUILDRULES.py</c>).
/// </summary>
internal static class DictionaryCompiler
{
    /// <summary>Gets the <c>--transform offset</c> of gendict for a list (null for <c>--uchars</c>).</summary>
    public static int? GetCodePointBase(IcuWordDictionaryKind kind) => kind switch
    {
        IcuWordDictionaryKind.ChineseJapanese => null,
        IcuWordDictionaryKind.Thai => 0x0E00,
        IcuWordDictionaryKind.Lao => 0x0E80,
        IcuWordDictionaryKind.Khmer => 0x1780,
        IcuWordDictionaryKind.Burmese => 0x1000,
        _ => throw new ArgumentOutOfRangeException(nameof(kind)),
    };

    /// <summary>Reads a word list as gendict does (<c>icu4c/source/tools/gendict/gendict.cpp</c>): a word, then optionally white space and a value.</summary>
    public static SortedDictionary<string, int> ReadWords(string file, string text, out bool hasValues)
    {
        var words = new SortedDictionary<string, int>(StringComparer.Ordinal);
        hasValues = false;
        var lineNumber = 0;
        foreach (var rawLine in text.Split('\n'))
        {
            lineNumber++;

            // Strip the comment, the trailing CR, and the trailing spaces
            var line = rawLine.AsSpan();
            var comment = line.IndexOf('#');
            line = comment >= 0 ? line[..comment] : line.TrimEnd('\r');
            while (!line.IsEmpty && IsSpace(line[^1]))
            {
                line = line[..^1];
            }

            if (line.IsEmpty)
                continue;

            var keyLength = 0;
            while (keyLength < line.Length && !IsSpace(line[keyLength]))
            {
                keyLength++;
            }

            if (keyLength == 0)
                throw new InvalidDataException($"{file}:{lineNumber}: no word");

            var valueStart = keyLength;
            while (valueStart < line.Length && IsSpace(line[valueStart]))
            {
                valueStart++;
            }

            var value = 0;
            if (valueStart > keyLength)
            {
                value = ParseValue(file, lineNumber, line[valueStart..]);
                hasValues = true;
            }

            if (!words.TryAdd(line[..keyLength].ToString(), value))
                throw new InvalidDataException($"{file}:{lineNumber}: the word is already in the list");
        }

        return words;
    }

    /// <summary>Compiles a word list into the format of <see cref="IcuWordDictionary"/>: a DAWG for the lists of byte letters, a trie for the lists of UTF-16 code units.</summary>
    public static byte[] Compile(string file, SortedDictionary<string, int> words, int? codePointBase, bool hasValues)
    {
        if (codePointBase is not null && hasValues)
            throw new InvalidDataException($"{file}: the format of the lists of byte letters has no values");

        // The letters of each word: the UTF-16 code units, or the bytes of gendict --transform (BytesDictionaryMatcher::transform)
        var entries = new List<(string Letters, int Value)>(words.Count);
        foreach (var (word, value) in words)
        {
            if (codePointBase is not { } offset)
            {
                entries.Add((word, value));
                continue;
            }

            var letters = new StringBuilder(word.Length);
            foreach (var rune in word.EnumerateRunes())
            {
                var letter = rune.Value switch
                {
                    0x200C => 0xFE,
                    0x200D => 0xFF,
                    _ => rune.Value - offset is >= 0 and <= 0xFD and var delta ? delta : throw new InvalidDataException($"{file}: the word '{word}' has a character outside of the block of its script (U+{rune.Value:X4})"),
                };

                letters.Append((char)letter);
            }

            entries.Add((letters.ToString(), value));
        }

        entries.Sort((a, b) => string.CompareOrdinal(a.Letters, b.Letters));
        var trie = Trie.Build(entries);
        return codePointBase is { } codePointOffset ? WriteDawg(trie, codePointOffset) : WriteTrie(file, trie, hasValues);
    }

    // The trie format: the nodes in breadth-first order, a block of bits and ranks per 64 nodes, the first child of each
    // internal node, the letters, and the values of the words
    private static byte[] WriteTrie(string file, Trie trie, bool hasValues)
    {
        var nodeCount = trie.Letters.Count;
        var firstChildren = new List<int>();
        for (var node = 0; node < nodeCount; node++)
        {
            if (trie.ChildCounts[node] > 0)
            {
                firstChildren.Add(trie.FirstChild[node]);
            }
        }

        var internalNodeCount = firstChildren.Count;
        firstChildren.Add(nodeCount);

        using var output = new MemoryStream();
        using var writer = new BinaryWriter(output, Encoding.UTF8, leaveOpen: true);
        WriteHeader(writer, IcuWordDictionary.TrieFormat, hasValues, codePointBase: 0, trie.WordCount, nodeCount, internalNodeCount, leafPosition: 0);

        var internalRank = 0;
        var wordRank = 0;
        for (var blockStart = 0; blockStart < nodeCount; blockStart += 64)
        {
            ulong hasChildren = 0;
            ulong isWord = 0;
            var blockInternalRank = internalRank;
            var blockWordRank = wordRank;
            for (var node = blockStart; node < Math.Min(blockStart + 64, nodeCount); node++)
            {
                if (trie.ChildCounts[node] > 0)
                {
                    hasChildren |= 1UL << node;
                    internalRank++;
                }

                if (trie.Values[node] is not null)
                {
                    isWord |= 1UL << node;
                    wordRank++;
                }
            }

            writer.Write(hasChildren);
            writer.Write(isWord);
            writer.Write((uint)blockInternalRank);
            writer.Write((uint)blockWordRank);
        }

        for (var rank = 0; rank < firstChildren.Count; rank += 64)
        {
            writer.Write((uint)firstChildren[rank]);
        }

        for (var rank = 0; rank < firstChildren.Count; rank++)
        {
            var offset = firstChildren[rank] - firstChildren[rank & ~63];
            if (offset > ushort.MaxValue)
                throw new InvalidDataException($"{file}: the children of 64 consecutive internal nodes do not fit in the 16-bit offsets of the format");

            writer.Write((ushort)offset);
        }

        foreach (var letter in trie.Letters)
        {
            writer.Write((ushort)letter);
        }

        if (hasValues)
        {
            foreach (var value in trie.Values)
            {
                if (value is { } wordValue)
                {
                    writer.Write((byte)wordValue);
                }
            }
        }

        writer.Flush();
        return output.ToArray();
    }

    // The DAWG format: the trie is minimized (the nodes that end the same words are merged), and its nodes are written as
    // records in depth-first order, so that the first child of a node is often the record that follows it
    private static byte[] WriteDawg(Trie trie, int codePointBase)
    {
        // Minimize bottom-up: in breadth-first order the children of a node come after it
        var nodeCount = trie.Letters.Count;
        var stateOfNode = new int[nodeCount];
        var stateIds = new Dictionary<string, int>(StringComparer.Ordinal);
        var states = new List<DawgState>();
        var key = new StringBuilder();
        for (var node = nodeCount - 1; node >= 0; node--)
        {
            var isFinal = trie.Values[node] is not null;
            key.Clear().Append(isFinal ? '1' : '0');
            var edges = new (byte Letter, int State)[trie.ChildCounts[node]];
            for (var i = 0; i < edges.Length; i++)
            {
                var child = trie.FirstChild[node] + i;
                edges[i] = ((byte)trie.Letters[child], stateOfNode[child]);
                key.Append((char)edges[i].Letter).Append((char)(edges[i].State >> 16)).Append((char)(edges[i].State & 0xFFFF));
            }

            if (!stateIds.TryGetValue(key.ToString(), out var state))
            {
                state = states.Count;
                stateIds.Add(key.ToString(), state);
                states.Add(new DawgState(isFinal, edges));
            }

            stateOfNode[node] = state;
        }

        var root = stateOfNode[0];
        var inDegrees = new int[states.Count];
        foreach (var state in states)
        {
            foreach (var (_, child) in state.Edges)
            {
                inDegrees[child]++;
            }
        }

        // Depth-first order: the first child that is not written yet follows its parent
        var order = new List<int>(states.Count);
        var visited = new bool[states.Count];
        var stack = new Stack<int>();
        stack.Push(root);
        while (stack.TryPop(out var state))
        {
            if (visited[state])
                continue;

            visited[state] = true;
            order.Add(state);
            for (var i = states[state].Edges.Length - 1; i >= 0; i--)
            {
                if (!visited[states[state].Edges[i].State])
                {
                    stack.Push(states[state].Edges[i].State);
                }
            }
        }

        var indexInOrder = new int[states.Count];
        for (var i = 0; i < order.Count; i++)
        {
            indexInOrder[order[i]] = i;
        }

        // A node is in a chain when it is not final, has one child, and that child follows it and has no other parent
        bool IsChainable(int index)
        {
            var state = states[order[index]];
            return !state.IsFinal && state.Edges.Length == 1 && index + 1 < order.Count && order[index + 1] == state.Edges[0].State && inDegrees[state.Edges[0].State] == 1;
        }

        bool IsImplicit(int index)
        {
            var state = states[order[index]];
            return state.Edges.Length == 1 && index + 1 < order.Count && order[index + 1] == state.Edges[0].State;
        }

        // The records: a chain covers the nodes from Start to End (excluded)
        var records = new List<(int Start, int End)>();
        for (var index = 0; index < order.Count;)
        {
            var end = index;
            while (end < order.Count && end - index < 128 && IsChainable(end))
            {
                end++;
            }

            if (end > index)
            {
                records.Add((index, end));
                index = end;
            }
            else
            {
                records.Add((index, index + 1));
                index++;
            }
        }

        // The final node without children (the end of most words) has the offset code 0. The other offsets are the zigzag
        // codes of the distance between the records: in groups of 7 bits for the nodes with few children, in 16 or 24 bits
        // for the others, which a lookup reads without reading the offsets before it. Their sizes grow until every offset fits.
        var leaf = states.FindIndex(state => state.IsFinal && state.Edges.Length == 0);
        int GetOffsetCode(int start, int child, int[] positions) => child == leaf ? 0 : ZigZag(positions[indexInOrder[child]] - positions[start]);

        var offsetSizes = new int[order.Count][];
        var positions = new int[order.Count];
        while (true)
        {
            var position = IcuWordDictionary.HeaderSize;
            foreach (var (start, end) in records)
            {
                positions[start] = position;
                if (end - start > 1 || IsChainable(start))
                {
                    position += 1 + (end - start);
                    continue;
                }

                var count = states[order[start]].Edges.Length;
                position += 1 + (count >= IcuWordDictionary.DawgExtendedCount ? 1 : 0) + count;
                if (!IsImplicit(start))
                {
                    offsetSizes[start] ??= Enumerable.Repeat(count > IcuWordDictionary.DawgSmallCount ? 2 : 1, count).ToArray();
                    position += offsetSizes[start].Sum();
                }
            }

            var changed = false;
            foreach (var (start, end) in records)
            {
                if (end - start > 1 || IsChainable(start) || IsImplicit(start))
                    continue;

                var edges = states[order[start]].Edges;
                var isWide = edges.Length > IcuWordDictionary.DawgSmallCount;
                var width = 0;
                for (var i = 0; i < edges.Length; i++)
                {
                    var code = GetOffsetCode(start, edges[i].State, positions);
                    width = Math.Max(width, code < 0x10000 ? 2 : code < 0x1000000 ? 3 : throw new InvalidOperationException("An offset does not fit in 24 bits"));
                    var size = isWide ? width : GetVarUIntLength(code);
                    if (size > offsetSizes[start][i])
                    {
                        offsetSizes[start][i] = size;
                        changed = true;
                    }
                }

                // The offsets of a node with many children have the same size
                if (isWide && offsetSizes[start].Any(size => size != width))
                {
                    Array.Fill(offsetSizes[start], Math.Max(width, offsetSizes[start].Max()));
                    changed = true;
                }
            }

            if (!changed)
                break;
        }

        using var output = new MemoryStream();
        using var writer = new BinaryWriter(output, Encoding.UTF8, leaveOpen: true);
        var internalStateCount = states.Count(state => state.Edges.Length > 0);
        WriteHeader(writer, IcuWordDictionary.DawgFormat, hasValues: false, codePointBase, trie.WordCount, states.Count, internalStateCount, positions[indexInOrder[leaf]]);
        foreach (var (start, end) in records)
        {
            writer.Flush();
            if (output.Position != positions[start])
                throw new InvalidOperationException("The layout of the records is inconsistent");

            if (end - start > 1 || IsChainable(start))
            {
                writer.Write((byte)(IcuWordDictionary.DawgChainFlag | (end - start - 1)));
                for (var index = start; index < end; index++)
                {
                    writer.Write(states[order[index]].Edges[0].Letter);
                }

                continue;
            }

            var state = states[order[start]];
            var count = state.Edges.Length;
            if (count - IcuWordDictionary.DawgExtendedCount > byte.MaxValue)
                throw new InvalidOperationException("A node has too many children");

            var isWide = count > IcuWordDictionary.DawgSmallCount;
            var offsets = IsImplicit(start) || count == 0 ? IcuWordDictionary.DawgNextChildOffsets
                : !isWide ? IcuWordDictionary.DawgVariableOffsets
                : offsetSizes[start][0] == 2 ? IcuWordDictionary.Dawg16BitOffsets
                : IcuWordDictionary.Dawg24BitOffsets;
            var header = (state.IsFinal ? IcuWordDictionary.DawgFinalFlag : 0) | (offsets << IcuWordDictionary.DawgOffsetsShift) | (Math.Min(count, IcuWordDictionary.DawgExtendedCount) << IcuWordDictionary.DawgCountShift);
            writer.Write((byte)header);
            if (count >= IcuWordDictionary.DawgExtendedCount)
            {
                writer.Write((byte)(count - IcuWordDictionary.DawgExtendedCount));
            }

            foreach (var (letter, _) in state.Edges)
            {
                writer.Write(letter);
            }

            if (!IsImplicit(start))
            {
                for (var i = 0; i < count; i++)
                {
                    // An offset keeps the size of the layout, with groups of 7 bits that are 0 when it needs fewer
                    var code = GetOffsetCode(start, state.Edges[i].State, positions);
                    for (var group = 0; group < offsetSizes[start][i]; group++)
                    {
                        if (isWide)
                        {
                            writer.Write((byte)(code >> (8 * group)));
                        }
                        else
                        {
                            var last = group == offsetSizes[start][i] - 1;
                            writer.Write((byte)(((code >> (7 * group)) & 0x7F) | (last ? 0 : 0x80)));
                        }
                    }
                }
            }
        }

        writer.Flush();
        return output.ToArray();
    }

    private static int ZigZag(int value) => (value << 1) ^ (value >> 31);

    private static int GetVarUIntLength(int value) => value < 0x80 ? 1 : value < 0x4000 ? 2 : value < 0x200000 ? 3 : 4;

    private static void WriteHeader(BinaryWriter writer, byte format, bool hasValues, int codePointBase, int wordCount, int nodeCount, int internalNodeCount, int leafPosition)
    {
        writer.Write(IcuWordDictionary.FormatVersion);
        writer.Write(format);
        writer.Write(hasValues ? IcuWordDictionary.HasValuesFlag : (byte)0);
        writer.Write((byte)0);
        writer.Write(codePointBase);
        writer.Write(wordCount);
        writer.Write(nodeCount);
        writer.Write(internalNodeCount);
        writer.Write(leafPosition);
    }

    private sealed record DawgState(bool IsFinal, (byte Letter, int State)[] Edges);

    /// <summary>The trie of the words, in breadth-first order: the children of a node are consecutive and sorted by letter.</summary>
    private sealed class Trie
    {
        public List<int> ChildCounts { get; } = [];

        public List<int> FirstChild { get; } = [];

        public List<char> Letters { get; } = ['\0'];

        // The value of each node that ends a word, null for the other nodes
        public List<int?> Values { get; } = [];

        public int WordCount { get; private set; }

        public static Trie Build(List<(string Letters, int Value)> entries)
        {
            // A node is the words that share a prefix, a range of the sorted list
            var trie = new Trie();
            var nodes = new Queue<(int Start, int End, int Depth)>();
            nodes.Enqueue((0, entries.Count, 0));
            var next = 1;
            while (nodes.TryDequeue(out var node))
            {
                var start = node.Start;
                if (start < node.End && entries[start].Letters.Length == node.Depth)
                {
                    trie.Values.Add(entries[start].Value);
                    trie.WordCount++;
                    start++;
                }
                else
                {
                    trie.Values.Add(null);
                }

                var childCount = 0;
                while (start < node.End)
                {
                    var letter = entries[start].Letters[node.Depth];
                    var end = start + 1;
                    while (end < node.End && entries[end].Letters[node.Depth] == letter)
                    {
                        end++;
                    }

                    trie.Letters.Add(letter);
                    nodes.Enqueue((start, end, node.Depth + 1));
                    childCount++;
                    start = end;
                }

                trie.ChildCounts.Add(childCount);
                trie.FirstChild.Add(next);
                next += childCount;
            }

            return trie;
        }
    }

    // u_isspace
    private static bool IsSpace(char value) => value <= 0x9F
        ? value is ' ' or (>= '\t' and <= '\r') or (>= '\u001C' and <= '\u001F') or '\u0085'
        : char.GetUnicodeCategory(value) is UnicodeCategory.SpaceSeparator or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator;

    // uprv_strtoul(s, &end, 0): decimal, octal with a leading 0, or hexadecimal with a leading 0x
    private static int ParseValue(string file, int lineNumber, ReadOnlySpan<char> value)
    {
        var digits = value;
        var radix = 10;
        if (value is ['0', 'x' or 'X', ..])
        {
            digits = value[2..];
            radix = 16;
        }
        else if (value is ['0', _, ..])
        {
            digits = value[1..];
            radix = 8;
        }

        long result = 0;
        foreach (var c in digits)
        {
            var digit = c switch
            {
                >= '0' and <= '9' => c - '0',
                >= 'a' and <= 'f' => c - 'a' + 10,
                >= 'A' and <= 'F' => c - 'A' + 10,
                _ => int.MaxValue,
            };

            if (digit >= radix)
                throw new InvalidDataException($"{file}:{lineNumber}: invalid value '{value}'");

            result = (result * radix) + digit;
            if (result > byte.MaxValue)
                throw new InvalidDataException($"{file}:{lineNumber}: the value '{value}' does not fit in a byte");
        }

        if (digits.IsEmpty && radix != 8)
            throw new InvalidDataException($"{file}:{lineNumber}: invalid value '{value}'");

        return (int)result;
    }
}
