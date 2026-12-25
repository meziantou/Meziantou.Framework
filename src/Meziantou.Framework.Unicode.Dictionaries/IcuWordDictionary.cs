using System.Buffers.Binary;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Meziantou.Framework;

/// <summary>
/// A word list of ICU (<c>icu4c/source/data/brkitr/dictionaries/*dict.txt</c>), embedded in this package: the words of
/// Chinese and Japanese, Thai, Lao, Khmer or Burmese, which <see cref="IcuDictionaryBreakEngine"/> uses to find the words
/// of a text.
/// </summary>
/// <remarks>
/// <para>
/// A list is read in place, in the memory where the assembly is loaded: it is not decompressed or copied, so it takes no
/// memory of its own, and <see cref="Get"/> returns it almost immediately. An instance is immutable and can be used by
/// several threads at the same time.
/// </para>
/// <para>
/// The lists are the ones of the release of ICU given by <see cref="IcuVersion"/>. They are distributed under the
/// Unicode License v3, and the lists of Chinese and Japanese, Lao and Burmese have additional notices: see the
/// THIRD-PARTY-NOTICES.md file of the package.
/// </para>
/// </remarks>
public sealed partial class IcuWordDictionary
{
    /// <summary>The version of the format of the data.</summary>
    internal const byte FormatVersion = 2;

    /// <summary>The format of the lists of byte letters: a minimized trie (a DAWG) of variable-size node records.</summary>
    internal const byte DawgFormat = 1;

    /// <summary>The format of the lists of UTF-16 code units: a trie in breadth-first order, with fixed-size arrays and rank directories.</summary>
    internal const byte TrieFormat = 2;

    /// <summary>The words have a value (the cost of the words of the Chinese and Japanese list).</summary>
    internal const byte HasValuesFlag = 1;

    /// <summary>The size of the header of the data.</summary>
    internal const int HeaderSize = 24;

    /// <summary>The size of the block of the trie format that describes 64 nodes.</summary>
    internal const int TrieBlockSize = 24;

    /// <summary>The flag of the header of a branch record of the DAWG format whose node ends a word.</summary>
    internal const int DawgFinalFlag = 1;

    /// <summary>The position of the encoding of the child offsets in the header of a branch record of the DAWG format.</summary>
    internal const int DawgOffsetsShift = 1;

    /// <summary>The encoding of the child offsets of a branch record of the DAWG format whose only child is the record that follows it: no offsets.</summary>
    internal const int DawgNextChildOffsets = 0;

    /// <summary>The encoding of the child offsets of a branch record of the DAWG format in groups of 7 bits.</summary>
    internal const int DawgVariableOffsets = 1;

    /// <summary>The encoding of the child offsets of a branch record of the DAWG format in 16 bits.</summary>
    internal const int Dawg16BitOffsets = 2;

    /// <summary>The encoding of the child offsets of a branch record of the DAWG format in 24 bits.</summary>
    internal const int Dawg24BitOffsets = 3;

    /// <summary>The position of the letter count in the header of a branch record of the DAWG format.</summary>
    internal const int DawgCountShift = 3;

    /// <summary>The letter count of the header of a branch record of the DAWG format that is followed by a byte with the rest of the count.</summary>
    internal const int DawgExtendedCount = 15;

    /// <summary>The largest letter count of a branch record of the DAWG format whose letters are searched one by one, and whose offsets may be in groups of 7 bits.</summary>
    internal const int DawgSmallCount = 8;

    /// <summary>The flag of the header of a node record of the DAWG format that starts a chain.</summary>
    internal const int DawgChainFlag = 0x80;

    /// <summary>The offset of the field of the header of the DAWG format that gives the position of the final node without children.</summary>
    internal const int DawgLeafPositionOffset = 20;

    private const string ResourcePrefix = "Meziantou.Framework.Unicode.Dictionaries.";

    private static readonly Lazy<IcuWordDictionary>[] Dictionaries = CreateDictionaries();

    // The lists of the scripts of the class Complex_Context, in the order of their blocks: their words are sorted
    private static readonly Lazy<LineBreakDictionary> LineBreakWords = new(() => LineBreakDictionary.CreateFromSortedWords(
        new[] { IcuWordDictionaryKind.Thai, IcuWordDictionaryKind.Lao, IcuWordDictionaryKind.Burmese, IcuWordDictionaryKind.Khmer }.SelectMany(kind => Get(kind).EnumerateWordsInBuffer())), LazyThreadSafetyMode.ExecutionAndPublication);

    // Keeps alive the memory _data points into: the resource stream, or a pinned copy of the data
    [SuppressMessage("CodeQuality", "IDE0052:Remove unread private members", Justification = "Keeps alive the memory _data points into")]
    private readonly object _owner;
    private readonly byte* _data;
    private readonly int _length;

    private readonly bool _isDawg;
    private readonly bool _hasValues;
    private readonly int _codePointBase;

    // The sections of the trie format
    private readonly int _nodeCount;
    private readonly int _internalNodeCount;
    private readonly int _firstChildBasesOffset;
    private readonly int _firstChildOffsetsOffset;
    private readonly int _lettersOffset;
    private readonly int _valuesOffset;

    /// <summary>
    /// Reads a word list from its content, in place: <paramref name="data"/> must stay valid, and its content unchanged, for
    /// as long as <paramref name="owner"/> is reachable.
    /// </summary>
    /// <remarks>
    /// <para>The header, little endian, is:</para>
    /// <code>
    /// version:u8 format:u8 flags:u8 reserved:u8 codePointBase:i32 wordCount:i32 nodeCount:i32 internalNodeCount:i32 leafPosition:i32
    /// </code>
    /// <para><c>leafPosition</c> is the position of the record of the final node without children of the DAWG format, 0 for the trie format.</para>
    /// <para>
    /// As in the byte tries of ICU (<c>BytesDictionaryMatcher</c>, <c>gendict --bytes --transform offset-0x....</c>), the
    /// letters of a list of the DAWG format are the offsets of the characters from <c>codePointBase</c> (0 to 0xFD), U+200C
    /// is 0xFE and U+200D is 0xFF. The lists of the trie format (<c>gendict --uchars</c>) have the UTF-16 code units of the
    /// words. Then, for <see cref="DawgFormat"/>, the node records, the first one being the root:
    /// </para>
    /// <code>
    /// branch: header:u8 [extraCount:u8] letter:u8[count] childOffset[count]
    ///   header: final (bit 0), offset encoding (bits 1-2), count (bits 3-6, 15 when extraCount follows: count = 15 + extraCount)
    ///   The letters are sorted. A child offset is the zigzag code of the position of the record of the child minus the
    ///   position of this record, or 0 for the final node without children. It is written in groups of 7 bits, low group
    ///   first, with the high bit set on every group but the last (encoding 1, for at most 8 letters), or in 16 bits (2)
    ///   or 24 bits (3). With the encoding 0, the record has one child, the record that follows it, and no offsets.
    /// chain: header:u8 letter:u8[(header &amp; 0x7F) + 1]
    ///   header: 0x80 | (count - 1). The nodes of the letters are not final, have one child, and the child of the last
    ///   letter is the record that follows the chain. Only the first node of a chain is the child of another record.
    /// </code>
    /// <para>For <see cref="TrieFormat"/>, the nodes in breadth-first order (the root is 0, the children of a node are consecutive and sorted by letter):</para>
    /// <code>
    /// block[(nodeCount + 63) / 64]: hasChildren:u64 isWord:u64 internalRank:u32 wordRank:u32   (a bit per node, and the number of set bits in the blocks before)
    /// firstChildBase:u32[(internalNodeCount + 64) / 64]                                        (the first child of the internal nodes 0, 64, 128, ...)
    /// firstChildOffset:u16[internalNodeCount + 1]                                              (the first child of each internal node, then nodeCount, minus its base)
    /// letter:u16[nodeCount]                                                                    (the letter of the edge to each node, 0 for the root)
    /// value:u8[wordCount]                                                                      (with HasValues: the value of each word, in the order of the nodes)
    /// </code>
    /// <para>The children of the internal node (a node with children) of rank <c>k</c> are the nodes from <c>firstChild(k)</c> to <c>firstChild(k + 1)</c>, excluded.</para>
    /// </remarks>
    private IcuWordDictionary(IcuWordDictionaryKind kind, object owner, byte* data, int length)
    {
        _owner = owner;
        _data = data;
        _length = length;

        var bytes = Data;
        if (bytes.Length < HeaderSize || bytes[0] != FormatVersion)
            throw new InvalidDataException("The word list has an unsupported format");

        Kind = kind;
        var format = bytes[1];
        _hasValues = (bytes[2] & HasValuesFlag) != 0;
        _codePointBase = BinaryPrimitives.ReadInt32LittleEndian(bytes[4..]);
        WordCount = BinaryPrimitives.ReadInt32LittleEndian(bytes[8..]);
        var nodeCount = BinaryPrimitives.ReadInt32LittleEndian(bytes[12..]);
        var internalNodeCount = BinaryPrimitives.ReadInt32LittleEndian(bytes[16..]);
        if (WordCount <= 0 || nodeCount <= 0 || internalNodeCount <= 0 || internalNodeCount > nodeCount || nodeCount > bytes.Length)
            throw new InvalidDataException("The word list is invalid");

        switch (format)
        {
            case DawgFormat:
                // The records are checked by the generator, which reads every word back; a lookup never reads outside of the data
                _isDawg = true;
                var leafPosition = BinaryPrimitives.ReadInt32LittleEndian(bytes[DawgLeafPositionOffset..]);
                if (_hasValues || bytes.Length <= HeaderSize || leafPosition < HeaderSize || leafPosition >= bytes.Length || bytes[leafPosition] != DawgFinalFlag)
                    throw new InvalidDataException("The word list is invalid");

                break;

            case TrieFormat:
                _nodeCount = nodeCount;
                _internalNodeCount = internalNodeCount;
                _firstChildBasesOffset = HeaderSize + ((nodeCount + 63) / 64 * TrieBlockSize);
                _firstChildOffsetsOffset = _firstChildBasesOffset + ((internalNodeCount + 64) / 64 * sizeof(uint));
                _lettersOffset = _firstChildOffsetsOffset + ((internalNodeCount + 1) * sizeof(ushort));
                _valuesOffset = _lettersOffset + (nodeCount * sizeof(ushort));
                if ((long)_valuesOffset + (_hasValues ? WordCount : 0) != bytes.Length || GetTrie().GetFirstChild(internalNodeCount) != nodeCount)
                    throw new InvalidDataException("The word list is invalid");

                break;

            default:
                throw new InvalidDataException("The word list has an unsupported format");
        }
    }

    /// <summary>Gets the version of ICU whose word lists are embedded in this package.</summary>
    public static string IcuVersion => EmbeddedIcuVersion;

    /// <summary>Gets the word list.</summary>
    public IcuWordDictionaryKind Kind { get; }

    /// <summary>Gets the number of words.</summary>
    public int WordCount { get; }

    private ReadOnlySpan<byte> Data => unsafe(new ReadOnlySpan<byte>(_data, _length));

    /// <summary>Gets a word list, loading it on first use.</summary>
    /// <param name="kind">The word list.</param>
    /// <returns>The word list. The same instance is returned for each call.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="kind"/> is not a value of <see cref="IcuWordDictionaryKind"/>.</exception>
    public static IcuWordDictionary Get(IcuWordDictionaryKind kind)
    {
        if ((uint)kind >= (uint)Dictionaries.Length)
            throw new ArgumentOutOfRangeException(nameof(kind), kind, message: null);

        return Dictionaries[(int)kind].Value;
    }

    /// <summary>
    /// Gets a <see cref="LineBreakDictionary"/> with the words of the lists of Thai, Lao, Khmer and Burmese, the scripts whose
    /// characters have the line breaking class Complex_Context (SA).
    /// </summary>
    /// <returns>The dictionary. It is created by the first call, in a few tens of milliseconds, and the same instance is returned for each call.</returns>
    /// <remarks>
    /// <see cref="LineBreakDictionary"/> segments a text with its own rule (the fewest characters outside of the words of the
    /// list, then the fewest words), which is not the heuristic of the break engines of ICU (<see cref="IcuDictionaryBreakEngine"/>):
    /// the breaks are close to the ones of ICU, but not always the same.
    /// </remarks>
    public static LineBreakDictionary CreateLineBreakDictionary()
    {
        return LineBreakWords.Value;
    }

    /// <summary>Determines whether a word is in the list.</summary>
    /// <param name="word">The word. The comparison is ordinal.</param>
    /// <returns><see langword="true"/> when the word is in the list.</returns>
    public bool Contains(ReadOnlySpan<char> word) => TryGetValue(word, out _);

    /// <summary>Gets whether a word is in the list, and its value.</summary>
    /// <param name="word">The word. The comparison is ordinal.</param>
    /// <param name="value">The value of the word: its cost for the list of Chinese and Japanese (the lower, the more frequent), 0 for the other lists.</param>
    /// <returns><see langword="true"/> when the word is in the list.</returns>
    public bool TryGetValue(ReadOnlySpan<char> word, out int value)
    {
        value = 0;
        if (word.IsEmpty)
            return false;

        return _isDawg ? DawgContains(word) : TrieTryGetValue(word, out value);
    }

    /// <summary>
    /// Finds the words of the list that start the text at <paramref name="start"/>, as <c>DictionaryMatcher::matches</c> of
    /// ICU: the text is read by code point, from <paramref name="start"/> until no word continues what was read, or until
    /// <paramref name="maxLength"/> UTF-16 code units were read. The lengths and the values of the words found are written
    /// in increasing length order (at most the length of the smallest destination), and their number is returned.
    /// </summary>
    /// <param name="text">The text.</param>
    /// <param name="start">The index of the first code unit of the words.</param>
    /// <param name="maxLength">The maximum number of UTF-16 code units to read.</param>
    /// <param name="codeUnitLengths">Receives the length of each word, in UTF-16 code units.</param>
    /// <param name="codePointLengths">Receives the length of each word, in code points.</param>
    /// <param name="values">Receives the value of each word (0 for a list without values).</param>
    /// <param name="prefix">The number of code points that were read: the longest prefix of a word, and the code point that does not continue it.</param>
    internal int Matches(ReadOnlySpan<char> text, int start, int maxLength, Span<int> codeUnitLengths, Span<int> codePointLengths, Span<int> values, out int prefix)
    {
        var limit = Math.Min(codeUnitLengths.Length, Math.Min(codePointLengths.Length, values.Length));
        return _isDawg
            ? DawgMatches(text, start, maxLength, codeUnitLengths[..limit], codePointLengths[..limit], values[..limit], out prefix)
            : TrieMatches(text, start, maxLength, codeUnitLengths[..limit], codePointLengths[..limit], values[..limit], out prefix);
    }

    /// <summary>Enumerates the words of the list, in the ordinal order of their letters.</summary>
    internal IEnumerable<string> EnumerateWords() => EnumerateWordsInBuffer().Select(word => word.ToString());

    /// <summary>Enumerates the words of the list, in the ordinal order of their letters, in a buffer: the memory of a word is valid until the next one.</summary>
    internal IEnumerable<ReadOnlyMemory<char>> EnumerateWordsInBuffer() => _isDawg ? EnumerateDawgWords() : EnumerateTrieWords();

    /// <summary>Decodes the code point at an index: an unpaired surrogate is returned as is, as UText does.</summary>
    internal static int DecodeAt(ReadOnlySpan<char> text, int index, out int length)
    {
        var value = text[index];
        if (char.IsHighSurrogate(value) && index + 1 < text.Length && char.IsLowSurrogate(text[index + 1]))
        {
            length = 2;
            return char.ConvertToUtf32(value, text[index + 1]);
        }

        length = 1;
        return value;
    }

    /// <summary>Reads a word list from a copy of its content (see the format in the constructor).</summary>
    internal static IcuWordDictionary Load(IcuWordDictionaryKind kind, ReadOnlySpan<byte> data)
    {
        var copy = GC.AllocateArray<byte>(data.Length, pinned: true);
        data.CopyTo(copy);
        return FromPinnedArray(kind, copy);
    }

    /// <summary>Gets the name of the embedded resource of a word list (the name of the source file of ICU).</summary>
    internal static string GetFileName(IcuWordDictionaryKind kind) => kind switch
    {
        IcuWordDictionaryKind.ChineseJapanese => "cjdict",
        IcuWordDictionaryKind.Thai => "thaidict",
        IcuWordDictionaryKind.Lao => "laodict",
        IcuWordDictionaryKind.Khmer => "khmerdict",
        IcuWordDictionaryKind.Burmese => "burmesedict",
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, message: null),
    };

    private static Lazy<IcuWordDictionary>[] CreateDictionaries()
    {
        var result = new Lazy<IcuWordDictionary>[(int)IcuWordDictionaryKind.Burmese + 1];
        for (var i = 0; i < result.Length; i++)
        {
            var kind = (IcuWordDictionaryKind)i;
            result[i] = new Lazy<IcuWordDictionary>(() => LoadResource(kind), LazyThreadSafetyMode.ExecutionAndPublication);
        }

        return result;
    }

    // The resource is mapped with the assembly, so the stream gives the address of its bytes and the list is read there,
    // for as long as the assembly is loaded: the stream is kept only to tie its lifetime to the instance. A stream that
    // does not give an address is copied once, to memory the GC does not move.
    private static IcuWordDictionary LoadResource(IcuWordDictionaryKind kind)
    {
        var name = ResourcePrefix + GetFileName(kind) + ".dict";
        var stream = typeof(IcuWordDictionary).Assembly.GetManifestResourceStream(name) ?? throw new InvalidOperationException($"The word list '{name}' is missing");
        if (stream is UnmanagedMemoryStream unmanaged)
        {
            unsafe
            {
                return new IcuWordDictionary(kind, unmanaged, unmanaged.PositionPointer, checked((int)(unmanaged.Length - unmanaged.Position)));
            }
        }

        using (stream)
        {
            var copy = GC.AllocateArray<byte>(checked((int)stream.Length), pinned: true);
            stream.ReadExactly(copy);
            return FromPinnedArray(kind, copy);
        }
    }

    // The array is allocated on the pinned object heap and kept alive by the instance, so its address stays valid for as
    // long as the instance reads it
    private static IcuWordDictionary FromPinnedArray(IcuWordDictionaryKind kind, byte[] data)
        => unsafe(new IcuWordDictionary(kind, data, (byte*)Unsafe.AsPointer(ref MemoryMarshal.GetArrayDataReference(data)), data.Length));

    // BytesDictionaryMatcher::transform: a character outside of the block is U_SENTINEL, which BytesTrie::next reads as
    // the byte 0xFF, the letter of U+200D
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private int ToByteLetter(int codePoint) => codePoint switch
    {
        0x200C => 0xFE,
        0x200D => 0xFF,
        _ => codePoint - _codePointBase is >= 0 and <= 0xFD and var delta ? delta : 0xFF,
    };

    private char ToCharacter(int letter)
    {
        if (!_isDawg)
            return (char)letter;

        return letter switch
        {
            0xFE => (char)0x200C,
            0xFF => (char)0x200D,
            _ => (char)(_codePointBase + letter),
        };
    }

    private bool DawgContains(ReadOnlySpan<char> word)
    {
        var data = Data;
        var state = DawgState.Root(data);
        var index = 0;
        while (index < word.Length)
        {
            var codePoint = DecodeAt(word, index, out var length);
            index += length;

            // A character outside of the block of the script is in no word
            var letter = codePoint - _codePointBase;
            if ((uint)letter > 0xFD)
            {
                letter = codePoint switch
                {
                    0x200C => 0xFE,
                    0x200D => 0xFF,
                    _ => -1,
                };

                if (letter < 0)
                    return false;
            }

            if (!state.Next(data, letter))
                return false;
        }

        return state.IsFinal(data);
    }

    private bool TrieTryGetValue(ReadOnlySpan<char> word, out int value)
    {
        var trie = GetTrie();
        var node = 0;
        var index = 0;
        while (index < word.Length)
        {
            var codePoint = DecodeAt(word, index, out var length);
            index += length;
            node = trie.Next(node, codePoint);
            if (node < 0)
            {
                value = 0;
                return false;
            }
        }

        if (!trie.IsWord(node))
        {
            value = 0;
            return false;
        }

        value = trie.GetValue(node);
        return true;
    }

    private int DawgMatches(ReadOnlySpan<char> text, int start, int maxLength, Span<int> codeUnitLengths, Span<int> codePointLengths, Span<int> values, out int prefix)
    {
        var data = Data;
        var state = DawgState.Root(data);
        var count = 0;
        var codePoints = 0;
        var index = start;
        while (index < text.Length)
        {
            var codePoint = DecodeAt(text, index, out var length);
            index += length;
            codePoints++;

            // BytesDictionaryMatcher::transform: a character outside of the block is U_SENTINEL, which BytesTrie::next
            // reads as the byte 0xFF, the letter of U+200D
            if (!state.Next(data, ToByteLetter(codePoint)))
                break;

            if (state.IsFinal(data))
            {
                if (count < codeUnitLengths.Length)
                {
                    codeUnitLengths[count] = index - start;
                    codePointLengths[count] = codePoints;
                    values[count] = 0;
                    count++;
                }

                // No longer word continues it (USTRINGTRIE_FINAL_VALUE)
                if (!state.HasChildren(data))
                    break;
            }

            if (index - start >= maxLength)
                break;
        }

        prefix = codePoints;
        return count;
    }

    private int TrieMatches(ReadOnlySpan<char> text, int start, int maxLength, Span<int> codeUnitLengths, Span<int> codePointLengths, Span<int> values, out int prefix)
    {
        var trie = GetTrie();
        var node = 0;
        var count = 0;
        var codePoints = 0;
        var index = start;
        while (index < text.Length)
        {
            var codePoint = DecodeAt(text, index, out var length);
            index += length;
            codePoints++;
            node = trie.Next(node, codePoint);
            if (node < 0)
                break;

            if (trie.IsWord(node))
            {
                if (count < codeUnitLengths.Length)
                {
                    codeUnitLengths[count] = index - start;
                    codePointLengths[count] = codePoints;
                    values[count] = trie.GetValue(node);
                    count++;
                }

                // No longer word continues it (USTRINGTRIE_FINAL_VALUE)
                if (!trie.HasChildren(node))
                    break;
            }

            if (index - start >= maxLength)
                break;
        }

        prefix = codePoints;
        return count;
    }

    private IEnumerable<ReadOnlyMemory<char>> EnumerateDawgWords()
    {
        var word = new char[16];
        var stack = new Stack<(DawgState State, int Depth, int Letter)>();
        stack.Push((DawgState.Root(Data), 0, -1));
        while (stack.TryPop(out var item))
        {
            var length = item.Depth;
            if (item.Letter >= 0)
            {
                SetLetter(ref word, length, ToCharacter(item.Letter));
                length++;
                if (item.State.IsFinal(Data))
                    yield return word.AsMemory(0, length);
            }

            for (var index = item.State.GetChildCount(Data) - 1; index >= 0; index--)
            {
                var child = item.State;
                var letter = child.MoveToChild(Data, index);
                stack.Push((child, length, letter));
            }
        }
    }

    private IEnumerable<ReadOnlyMemory<char>> EnumerateTrieWords()
    {
        var word = new char[16];
        var stack = new Stack<(int Node, int Depth)>();
        stack.Push((0, 0));
        while (stack.TryPop(out var item))
        {
            var length = item.Depth;
            if (item.Node != 0)
            {
                SetLetter(ref word, length, ToCharacter(GetTrie().GetLetter(item.Node)));
                length++;
                if (GetTrie().IsWord(item.Node))
                    yield return word.AsMemory(0, length);
            }

            if (GetTrie().TryGetChildren(item.Node, out var first, out var end))
            {
                for (var child = end - 1; child >= first; child--)
                {
                    stack.Push((child, length));
                }
            }
        }
    }

    private static void SetLetter(ref char[] word, int index, char letter)
    {
        if (index == word.Length)
        {
            Array.Resize(ref word, word.Length * 2);
        }

        word[index] = letter;
    }

    // The constructor checked that the sections fill the data
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private TrieView GetTrie() => unsafe(new TrieView(
        new ReadOnlySpan<ulong>(_data + HeaderSize, (_nodeCount + 63) / 64 * TrieBlockSize / sizeof(ulong)),
        new ReadOnlySpan<uint>(_data + _firstChildBasesOffset, (_internalNodeCount + 64) / 64),
        new ReadOnlySpan<ushort>(_data + _firstChildOffsetsOffset, _internalNodeCount + 1),
        new ReadOnlySpan<ushort>(_data + _lettersOffset, _nodeCount),
        new ReadOnlySpan<byte>(_data + _valuesOffset, _hasValues ? WordCount : 0)));

    /// <summary>The sections of a list of the trie format, read as arrays of their types.</summary>
    private readonly ref struct TrieView
    {
        // hasChildren, isWord, then internalRank | (wordRank << 32), for each block of 64 nodes
        private readonly ReadOnlySpan<ulong> _blocks;
        private readonly ReadOnlySpan<uint> _firstChildBases;
        private readonly ReadOnlySpan<ushort> _firstChildOffsets;
        private readonly ReadOnlySpan<ushort> _letters;
        private readonly ReadOnlySpan<byte> _values;

        public TrieView(ReadOnlySpan<ulong> blocks, ReadOnlySpan<uint> firstChildBases, ReadOnlySpan<ushort> firstChildOffsets, ReadOnlySpan<ushort> letters, ReadOnlySpan<byte> values)
        {
            _blocks = blocks;
            _firstChildBases = firstChildBases;
            _firstChildOffsets = firstChildOffsets;
            _letters = letters;
            _values = values;
        }

        /// <summary>Gets the value of a node that ends a word: the value of the words before it are in the order of the nodes.</summary>
        public int GetValue(int node)
        {
            if (_values.IsEmpty)
                return 0;

            var isWord = ToLittleEndian(_blocks[((node >> 6) * 3) + 1]);
            var wordRank = (int)(ToLittleEndian(_blocks[((node >> 6) * 3) + 2]) >> 32) + BitOperations.PopCount(isWord & ((1UL << node) - 1));
            return _values[wordRank];
        }

        public int GetLetter(int node) => ToLittleEndian(_letters[node]);

        /// <summary>Gets the node after a code point, or -1 when no word continues with it.</summary>
        public int Next(int node, int codePoint) => codePoint <= 0xFFFF ? FindChild(node, codePoint) : NextSupplementary(node, codePoint);

        public bool TryGetChildren(int node, out int first, out int end)
        {
            var hasChildren = ToLittleEndian(_blocks[(node >> 6) * 3]);
            var bit = 1UL << node;
            if ((hasChildren & bit) == 0)
            {
                first = 0;
                end = 0;
                return false;
            }

            var rank = (int)(uint)ToLittleEndian(_blocks[((node >> 6) * 3) + 2]) + BitOperations.PopCount(hasChildren & (bit - 1));
            first = GetFirstChild(rank);
            end = GetFirstChild(rank + 1);
            return true;
        }

        public bool HasChildren(int node) => (ToLittleEndian(_blocks[(node >> 6) * 3]) & (1UL << node)) != 0;

        public bool IsWord(int node) => (ToLittleEndian(_blocks[((node >> 6) * 3) + 1]) & (1UL << node)) != 0;

        public int GetFirstChild(int internalRank) => (int)ToLittleEndian(_firstChildBases[internalRank >> 6]) + ToLittleEndian(_firstChildOffsets[internalRank]);

        private static ulong ToLittleEndian(ulong value) => BitConverter.IsLittleEndian ? value : BinaryPrimitives.ReverseEndianness(value);

        private static uint ToLittleEndian(uint value) => BitConverter.IsLittleEndian ? value : BinaryPrimitives.ReverseEndianness(value);

        private static ushort ToLittleEndian(ushort value) => BitConverter.IsLittleEndian ? value : BinaryPrimitives.ReverseEndianness(value);

        // UCharsTrie::nextForCodePoint: the two code units of a supplementary code point
        [MethodImpl(MethodImplOptions.NoInlining)]
        private int NextSupplementary(int node, int codePoint)
        {
            node = FindChild(node, ((codePoint - 0x10000) >> 10) + 0xD800);
            return node < 0 ? -1 : FindChild(node, ((codePoint - 0x10000) & 0x3FF) + 0xDC00);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private int FindChild(int node, int letter)
        {
            if (!TryGetChildren(node, out var low, out var end))
                return -1;

            var high = end - 1;
            while (low <= high)
            {
                var middle = (low + high) >>> 1;
                var value = ToLittleEndian(_letters[middle]);
                if (value == letter)
                    return middle;

                if (value < letter)
                {
                    low = middle + 1;
                }
                else
                {
                    high = middle - 1;
                }
            }

            return -1;
        }
    }

    /// <summary>A node of a list of the DAWG format: a branch record, or a letter of a chain.</summary>
    [StructLayout(LayoutKind.Auto)]
    private struct DawgState
    {
        // The position of the record, or of the letter of the chain
        private int _position;

        // The end of the letters of the chain when _position is in a chain, else a value not greater than _position
        private int _chainEnd;

        public static DawgState Root(ReadOnlySpan<byte> data)
        {
            var state = default(DawgState);
            state.Enter(data, HeaderSize);
            return state;
        }

        public readonly bool IsFinal(ReadOnlySpan<byte> data) => _position >= _chainEnd && (data[_position] & (DawgChainFlag | DawgFinalFlag)) == DawgFinalFlag;

        public readonly bool HasChildren(ReadOnlySpan<byte> data) => _position < _chainEnd || (data[_position] >> DawgCountShift) != 0;

        public readonly int GetChildCount(ReadOnlySpan<byte> data)
        {
            if (_position < _chainEnd)
                return 1;

            var count = data[_position] >> DawgCountShift;
            return count == DawgExtendedCount ? count + data[_position + 1] : count;
        }

        /// <summary>Moves to the child of a letter, and returns <see langword="false"/> when the node has no such child.</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public bool Next(ReadOnlySpan<byte> data, int letter)
        {
            if (_position < _chainEnd)
            {
                if (data[_position] != letter)
                    return false;

                _position++;
                if (_position == _chainEnd)
                {
                    Enter(data, _position);
                }

                return true;
            }

            var header = data[_position];
            var count = header >> DawgCountShift;
            var letters = _position + 1;
            if (count == DawgExtendedCount)
            {
                count += data[letters];
                letters++;
            }

            // The letters are sorted, and most nodes have few children
            var candidates = data.Slice(letters, count);
            int index;
            if (count <= DawgSmallCount)
            {
                index = 0;
                while (true)
                {
                    if ((uint)index >= (uint)candidates.Length || candidates[index] > letter)
                        return false;

                    if (candidates[index] == letter)
                        break;

                    index++;
                }
            }
            else
            {
                index = candidates.BinarySearch((byte)letter);
                if (index < 0)
                    return false;
            }

            Enter(data, GetChild(data, header, letters + count, index));
            return true;
        }

        /// <summary>Moves to a child, and returns its letter.</summary>
        public int MoveToChild(ReadOnlySpan<byte> data, int index)
        {
            if (_position < _chainEnd)
            {
                int letter = data[_position];
                _position++;
                if (_position == _chainEnd)
                {
                    Enter(data, _position);
                }

                return letter;
            }

            var header = data[_position];
            var count = header >> DawgCountShift;
            var letters = _position + 1;
            if (count == DawgExtendedCount)
            {
                count += data[letters];
                letters++;
            }

            int result = data[letters + index];
            Enter(data, GetChild(data, header, letters + count, index));
            return result;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private readonly int GetChild(ReadOnlySpan<byte> data, int header, int offsets, int index)
        {
            int code;
            switch ((header >> DawgOffsetsShift) & 3)
            {
                case DawgNextChildOffsets:
                    return offsets;

                case DawgVariableOffsets:
                    // Skip the offsets of the children before it
                    for (var i = 0; i < index; i++)
                    {
                        while (data[offsets] >= 0x80)
                        {
                            offsets++;
                        }

                        offsets++;
                    }

                    code = data[offsets];
                    if (code >= 0x80)
                    {
                        code &= 0x7F;
                        for (var shift = 7; ; shift += 7)
                        {
                            var value = data[++offsets];
                            code |= (value & 0x7F) << shift;
                            if (value < 0x80)
                                break;
                        }
                    }

                    break;

                case Dawg16BitOffsets:
                    code = BinaryPrimitives.ReadUInt16LittleEndian(data[(offsets + (index * 2))..]);
                    break;

                default:
                    offsets += index * 3;
                    code = data[offsets] | (data[offsets + 1] << 8) | (data[offsets + 2] << 16);
                    break;
            }

            // The zigzag code of the offset from the record, 0 for the final node without children
            return code == 0 ? BinaryPrimitives.ReadInt32LittleEndian(data[DawgLeafPositionOffset..]) : _position + ((code >>> 1) ^ -(code & 1));
        }

        private void Enter(ReadOnlySpan<byte> data, int position)
        {
            int header = data[position];
            if ((header & DawgChainFlag) != 0)
            {
                _position = position + 1;
                _chainEnd = position + 2 + (header & ~DawgChainFlag);
            }
            else
            {
                _position = position;
                _chainEnd = 0;
            }
        }
    }
}
