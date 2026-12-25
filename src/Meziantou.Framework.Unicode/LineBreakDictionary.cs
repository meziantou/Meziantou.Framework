using System.Buffers;
using System.Numerics;
using System.Runtime.InteropServices;
using LineBreak = Meziantou.Framework.UnicodeLineBreakClass;

namespace Meziantou.Framework;

/// <summary>Finds the positions where a line can break in text that is written without spaces between words, from a list of the words of a language.</summary>
/// <remarks>
/// <para>
/// Thai, Lao, Khmer, Myanmar and the other scripts whose characters have the line breaking class Complex_Context (SA)
/// do not separate words with spaces. The Unicode Line Breaking Algorithm (Unicode Standard Annex #14) leaves such
/// text to a dictionary-based or another language-specific analysis, and without one it only breaks at spaces. This
/// class segments a text into the words of a list that the caller provides: no word list is included in this package.
/// The International Components for Unicode (ICU) publish word lists for Thai, Lao, Khmer and Burmese under the
/// Unicode License, with additional notices for some of them in the license file of ICU.
/// </para>
/// <para>The accepted input is plain text:</para>
/// <list type="bullet">
/// <item><description>One word per line. The white space around a word is ignored, as are the blank lines.</description></item>
/// <item><description>What follows the first tab of a line is ignored: a list can have other columns, such as a frequency.</description></item>
/// <item><description><c>#</c> starts a comment that ends with the line.</description></item>
/// <item><description>A word is kept as written: it is not normalized and its case is not changed. Pass the text in the normalization form of the word list.</description></item>
/// </list>
/// <para>
/// A text is segmented as a whole, as specified here. <see cref="Unicode.EnumerateLineBreaks(ReadOnlySpan{char}, LineBreakDictionary, UnicodeLineBreakStrictness, UnicodeWordBreakBehavior)"/>
/// applies the same rule to each run of Complex_Context characters of a text.
/// </para>
/// <list type="bullet">
/// <item><description>A boundary is the start of the text, the end of the text, or a grapheme cluster boundary that is not before a combining mark, that is a character that rule LB9 of the annex attaches to the character before it. A line never breaks inside a grapheme cluster, nor before a mark.</description></item>
/// <item><description>A segmentation is a set of occurrences of words of the dictionary in the text that do not overlap, each of them between two boundaries. The characters that are in none of them are uncovered.</description></item>
/// <item><description>The chosen segmentation has the fewest uncovered UTF-16 code units, then the fewest words. When several remain, at the first position where two of them differ the one that has the longer word at that position is preferred, a word being preferred to an uncovered character.</description></item>
/// <item><description>A line can break before each word of the chosen segmentation, except at the start of the text. Uncovered characters give no break: they stay with what precedes them, and a text that has no word has no break.</description></item>
/// <item><description>A text longer than 1,024 UTF-16 code units is segmented piece by piece, in a time that is proportional to its length: the rule is applied to the longest part of its first 1,024 code units that ends at a boundary; the words and the uncovered characters that start in the first 512 code units are kept, and the rule is applied in the same way to the text that follows them. When there is no such part, because a grapheme cluster and its marks are longer than 1,024 code units, they are uncovered.</description></item>
/// </list>
/// <para>An instance is immutable and can be used by several threads at the same time.</para>
/// </remarks>
/// <seealso href="https://www.unicode.org/reports/tr14/" />
public sealed class LineBreakDictionary
{
    /// <summary>The greatest length, in UTF-16 code units, of the text that is segmented at once.</summary>
    internal const int PieceLength = 1024;

    private const int StackallocPieceLength = 128;

    // The words and the uncovered characters of a piece that start before this position are final when the text continues after the piece.
    private const int KeptLength = PieceLength / 2;

    private const ushort NotBoundary = ushort.MaxValue;

    // A node of the first levels of the trie has a table indexed by letter when it has at least this number of
    // children, and the table is not larger than this ratio times the number of children.
    private const int DenseDepth = 3;
    private const int MinDenseChildCount = 4;
    private const int MaxDenseTableRatio = 16;

    // The trie of the words, by UTF-16 code unit. The node 0 is the root, and the nodes are numbered level by level:
    // the children of a node are the consecutive nodes from _firstChildren[node] to _firstChildren[node + 1],
    // excluded, sorted by letter.
    private readonly int[] _firstChildren;
    private readonly char[] _letters;
    private readonly ulong[] _isWord;

    // The walks of the trie start at every boundary, so the nodes of the first levels, which have the most children,
    // also have a table indexed by letter: the element of a letter is its child, or -1.
    private readonly DenseChildren[] _denseChildren;
    private readonly int[] _denseNodes;

    private LineBreakDictionary(IEnumerable<ReadOnlyMemory<char>> sortedWords)
    {
        // The nodes are numbered level by level, and the nodes of a level are in the order of the sorted words: a first
        // read of the words counts the nodes of each level, so that a second one writes them in arrays of the final length.
        // levelNodes[depth] is the number of nodes of the level, then the number of the next node to write.
        var levelNodes = new List<int> { 1 };
        var previous = new List<char>();
        foreach (var word in sortedWords)
        {
            var letters = word.Span;
            for (var depth = GetCommonPrefixLength(previous, letters) + 1; depth <= letters.Length; depth++)
            {
                if (depth == levelNodes.Count)
                {
                    levelNodes.Add(0);
                }

                levelNodes[depth]++;
            }

            SetPrevious(previous, letters);
        }

        // The level after the last one is empty: its first node is the end of the nodes.
        levelNodes.Add(0);
        var nodeCount = 0;
        for (var depth = 0; depth < levelNodes.Count; depth++)
        {
            var count = levelNodes[depth];
            levelNodes[depth] = nodeCount;
            nodeCount += count;
        }

        _firstChildren = new int[nodeCount + 1];
        _letters = new char[nodeCount];
        _isWord = new ulong[(nodeCount + 63) / 64];
        _firstChildren[0] = levelNodes[1];
        _firstChildren[nodeCount] = nodeCount;
        previous.Clear();
        foreach (var word in sortedWords)
        {
            var letters = word.Span;
            var node = levelNodes[letters.Length] - 1;
            for (var depth = GetCommonPrefixLength(previous, letters) + 1; depth <= letters.Length; depth++)
            {
                // The children of the nodes before this one in its level are written: its children are the next ones.
                node = levelNodes[depth]++;
                _letters[node] = letters[depth - 1];
                _firstChildren[node] = levelNodes[depth + 1];
            }

            // The nodes of a word that is twice in the list are written: the last one of its level is its own.
            ref var isWord = ref _isWord[node >> 6];
            var bit = 1UL << (node & 63);
            if ((isWord & bit) == 0)
            {
                isWord |= bit;
                WordCount++;
            }

            SetPrevious(previous, letters);
        }

        (_denseChildren, _denseNodes) = CreateDenseChildren(_firstChildren, _letters);

        static int GetCommonPrefixLength(List<char> previous, ReadOnlySpan<char> word)
        {
            var previousWord = CollectionsMarshal.AsSpan(previous);
            var length = previousWord.CommonPrefixLength(word);
            if (length < previousWord.Length && (length == word.Length || word[length] < previousWord[length]))
                throw new InvalidOperationException("The words are not sorted");

            return length;
        }

        static void SetPrevious(List<char> previous, ReadOnlySpan<char> word)
        {
            previous.Clear();
            previous.AddRange(word);
        }
    }

    /// <summary>Creates a dictionary from words that are valid and sorted, without a copy of the words.</summary>
    /// <param name="words">
    /// The words, in ordinal order: none is empty, and they have no unpaired surrogate. They are enumerated twice, and the
    /// memory of a word is only read before the next one: the enumeration can use the same buffer for every word.
    /// </param>
    /// <returns>The dictionary, whose words are the ones <see cref="Parse(ReadOnlySpan{char}, LineBreakDictionaryOptions?)"/> would give.</returns>
    /// <exception cref="InvalidOperationException">The words are not sorted.</exception>
    /// <remarks><c>Meziantou.Framework.Unicode.Dictionaries</c> calls this method: an application can have a later version of this package, so its signature must not change.</remarks>
    internal static LineBreakDictionary CreateFromSortedWords(IEnumerable<ReadOnlyMemory<char>> words) => new(words);

    /// <summary>Gets the number of distinct words.</summary>
    public int WordCount { get; }

    /// <summary>Loads a word list from a UTF-8 file.</summary>
    /// <param name="path">The path of the file.</param>
    /// <param name="options">The options, or <see langword="null"/> for <see cref="LineBreakDictionaryOptions.Default"/>.</param>
    /// <returns>The dictionary.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="path"/> is <see langword="null"/>.</exception>
    /// <exception cref="FormatException">The content is not valid UTF-8, or exceeds a limit of <paramref name="options"/>.</exception>
    /// <exception cref="IOException">The file cannot be read.</exception>
    public static LineBreakDictionary Load(string path, LineBreakDictionaryOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(path);
        using var stream = File.OpenRead(path);
        return Load(stream, options);
    }

    /// <summary>Loads a word list from a UTF-8 stream.</summary>
    /// <param name="stream">The stream. It is read to its end and left open.</param>
    /// <param name="options">The options, or <see langword="null"/> for <see cref="LineBreakDictionaryOptions.Default"/>.</param>
    /// <returns>The dictionary.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="stream"/> is <see langword="null"/>.</exception>
    /// <exception cref="FormatException">The content is not valid UTF-8, or exceeds a limit of <paramref name="options"/>.</exception>
    public static LineBreakDictionary Load(Stream stream, LineBreakDictionaryOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(stream);
        options ??= LineBreakDictionaryOptions.Default;
        return Parse(ReadToEnd(stream, options.MaxInputLength), options);
    }

    /// <summary>Loads a word list from a UTF-8 file.</summary>
    /// <param name="path">The path of the file.</param>
    /// <param name="options">The options, or <see langword="null"/> for <see cref="LineBreakDictionaryOptions.Default"/>.</param>
    /// <param name="cancellationToken">The token to monitor for cancellation requests.</param>
    /// <returns>The dictionary.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="path"/> is <see langword="null"/>.</exception>
    /// <exception cref="FormatException">The content is not valid UTF-8, or exceeds a limit of <paramref name="options"/>.</exception>
    /// <exception cref="IOException">The file cannot be read.</exception>
    /// <exception cref="OperationCanceledException">The operation was canceled.</exception>
    public static async Task<LineBreakDictionary> LoadAsync(string path, LineBreakDictionaryOptions? options = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(path);
        var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, bufferSize: 4096, FileOptions.Asynchronous | FileOptions.SequentialScan);
        await using (stream.ConfigureAwait(false))
        {
            return await LoadAsync(stream, options, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>Loads a word list from a UTF-8 stream.</summary>
    /// <param name="stream">The stream. It is read to its end and left open.</param>
    /// <param name="options">The options, or <see langword="null"/> for <see cref="LineBreakDictionaryOptions.Default"/>.</param>
    /// <param name="cancellationToken">The token to monitor for cancellation requests.</param>
    /// <returns>The dictionary.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="stream"/> is <see langword="null"/>.</exception>
    /// <exception cref="FormatException">The content is not valid UTF-8, or exceeds a limit of <paramref name="options"/>.</exception>
    /// <exception cref="OperationCanceledException">The operation was canceled.</exception>
    public static async Task<LineBreakDictionary> LoadAsync(Stream stream, LineBreakDictionaryOptions? options = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(stream);
        options ??= LineBreakDictionaryOptions.Default;
        var bytes = await ReadToEndAsync(stream, options.MaxInputLength, cancellationToken).ConfigureAwait(false);
        return Parse(bytes, options);
    }

    /// <summary>Creates a dictionary from the text of a word list.</summary>
    /// <param name="words">The word list: one word per line.</param>
    /// <param name="options">The options, or <see langword="null"/> for <see cref="LineBreakDictionaryOptions.Default"/>.</param>
    /// <returns>The dictionary.</returns>
    /// <exception cref="FormatException">The content has an unpaired surrogate, or exceeds a limit of <paramref name="options"/>.</exception>
    public static LineBreakDictionary Parse(ReadOnlySpan<char> words, LineBreakDictionaryOptions? options = null)
    {
        options ??= LineBreakDictionaryOptions.Default;
        if (words.Length > options.MaxInputLength)
            throw new FormatException("The word list exceeds the maximum input length");

        // A byte order mark is not part of the text.
        if (!words.IsEmpty && words[0] == (char)0xFEFF)
        {
            words = words[1..];
        }

        var list = new List<string>();
        while (!words.IsEmpty)
        {
            var lineLength = words.IndexOfAny('\n', '\r');
            var line = lineLength < 0 ? words : words[..lineLength];
            words = lineLength < 0 ? default : words[(lineLength + 1)..];

            var end = line.IndexOfAny('\t', '#');
            if (end >= 0)
            {
                line = line[..end];
            }

            line = line.Trim();
            if (line.IsEmpty)
                continue;

            if (line.Length > options.MaxWordLength)
                throw new FormatException("A word of the word list is longer than the maximum word length");

            if (list.Count >= options.MaxWordCount)
                throw new FormatException("There are more words in the word list than the maximum word count");

            for (var index = 0; index < line.Length; index++)
            {
                if (!char.IsSurrogate(line[index]))
                    continue;

                if (!char.IsHighSurrogate(line[index]) || index + 1 == line.Length || !char.IsLowSurrogate(line[index + 1]))
                    throw new FormatException("The word list contains an unpaired surrogate");

                index++;
            }

            list.Add(line.ToString());
        }

        list.Sort(StringComparer.Ordinal);
        return new LineBreakDictionary(list.Select(word => word.AsMemory()));
    }

    /// <summary>Creates a dictionary from the UTF-8 text of a word list.</summary>
    /// <param name="utf8Words">The word list, in UTF-8: one word per line.</param>
    /// <param name="options">The options, or <see langword="null"/> for <see cref="LineBreakDictionaryOptions.Default"/>.</param>
    /// <returns>The dictionary.</returns>
    /// <exception cref="FormatException">The content is not valid UTF-8, or exceeds a limit of <paramref name="options"/>.</exception>
    public static LineBreakDictionary Parse(ReadOnlySpan<byte> utf8Words, LineBreakDictionaryOptions? options = null)
    {
        options ??= LineBreakDictionaryOptions.Default;
        if (utf8Words.Length > options.MaxInputLength)
            throw new FormatException("The word list exceeds the maximum input length");

        string words;
        try
        {
            words = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true).GetString(utf8Words);
        }
        catch (ArgumentException exception)
        {
            throw new FormatException("The word list is not valid UTF-8", exception);
        }

        return Parse(words, options);
    }

    /// <summary>Determines whether a word is in the dictionary.</summary>
    /// <param name="word">The word. The comparison is ordinal.</param>
    /// <returns><see langword="true"/> when the word is in the dictionary.</returns>
    public bool Contains(ReadOnlySpan<char> word)
    {
        var node = 0;
        foreach (var letter in word)
        {
            node = FindChild(node, letter);
            if (node < 0)
                return false;
        }

        return IsWord(node);
    }

    /// <summary>Finds the positions where a line can break in a text that is written without spaces between words.</summary>
    /// <param name="text">The text: a run of characters of the script of the dictionary, without the spaces or the punctuation around it. It is segmented as a whole, whatever the line breaking classes of its characters.</param>
    /// <param name="breakPositions">The buffer that receives the positions, in increasing order. A position is the index of the UTF-16 code unit of <paramref name="text"/> before which a line can break: the first one of a word of the dictionary. As many elements as the length of the text are always enough.</param>
    /// <returns>The number of positions written; 0 when the text has no word of the dictionary after its start.</returns>
    /// <remarks>
    /// The remarks of <see cref="LineBreakDictionary"/> specify the segmentation. A break is never at the start or at the end
    /// of the text, inside a grapheme cluster, or before a combining mark. The method does not allocate, whatever the length of the text:
    /// the working buffers of a text longer than 128 UTF-16 code units are rented from <see cref="System.Buffers.ArrayPool{T}.Shared"/>.
    /// </remarks>
    /// <exception cref="ArgumentException"><paramref name="breakPositions"/> is too small.</exception>
    public int FindBreaks(ReadOnlySpan<char> text, Span<int> breakPositions)
    {
        if (WordCount == 0)
            return 0;

        Span<ulong> wordStarts = stackalloc ulong[PieceLength / 64];
        Span<ulong> boundaries = stackalloc ulong[PieceLength / 64];
        var boundaryLength = 0;
        var count = 0;
        for (var start = 0; start < text.Length;)
        {
            var length = SegmentPiece(text[start..], wordStarts, boundaries, ref boundaryLength);
            for (var i = 0; i < wordStarts.Length; i++)
            {
                var bits = wordStarts[i];
                while (bits != 0)
                {
                    var position = start + (i * 64) + BitOperations.TrailingZeroCount(bits);
                    bits &= bits - 1;

                    // The word at the start of the text gives no break.
                    if (position == 0)
                        continue;

                    if (count == breakPositions.Length)
                        throw new ArgumentException("The destination is too small", nameof(breakPositions));

                    breakPositions[count++] = position;
                }
            }

            start += length;
        }

        return count;
    }

    /// <summary>Segments the start of a text, and finds the words of the part of it whose segmentation is final.</summary>
    /// <param name="text">The text, from the end of the previous piece to the end of the run.</param>
    /// <param name="wordStarts">A set of <see cref="PieceLength"/> bits. On return, the bit of an index is set when a word of the segmentation starts at that index of <paramref name="text"/>.</param>
    /// <param name="boundaries">A set of <see cref="PieceLength"/> bits: the bit of an index before <paramref name="boundaryLength"/> is set when the index is a boundary. On return, the boundaries of the text that follows the part that is segmented, which the previous piece already found.</param>
    /// <param name="boundaryLength">The length of the start of <paramref name="text"/> whose boundaries are in <paramref name="boundaries"/>, which ends at a boundary; 0 when none is known. On return, the same for the text that follows the part that is segmented.</param>
    /// <returns>The length of the part of <paramref name="text"/> that is segmented: the next piece starts after it. It is not 0 unless <paramref name="text"/> is empty.</returns>
    internal int SegmentPiece(ReadOnlySpan<char> text, Span<ulong> wordStarts, Span<ulong> boundaries, ref int boundaryLength)
    {
        // The choices and the costs take 6 bytes per code unit: a piece longer than StackallocPieceLength rents them,
        // so that the stack stays under 1 KB.
        var limit = Math.Min(text.Length, PieceLength);
        if (limit <= StackallocPieceLength)
            return SegmentPiece(text, wordStarts, boundaries, ref boundaryLength, stackalloc ushort[StackallocPieceLength + 1], stackalloc int[StackallocPieceLength + 1]);

        var rentedChoices = ArrayPool<ushort>.Shared.Rent(limit + 1);
        var rentedCosts = ArrayPool<int>.Shared.Rent(limit + 1);
        try
        {
            return SegmentPiece(text, wordStarts, boundaries, ref boundaryLength, rentedChoices, rentedCosts);
        }
        finally
        {
            ArrayPool<ushort>.Shared.Return(rentedChoices);
            ArrayPool<int>.Shared.Return(rentedCosts);
        }
    }

    private int SegmentPiece(ReadOnlySpan<char> text, Span<ulong> wordStarts, Span<ulong> boundaries, ref int boundaryLength, Span<ushort> choiceBuffer, Span<int> costBuffer)
    {
        wordStarts.Clear();

        // The choice at a boundary is the length of the word that starts there, or 0 when the cluster that starts
        // there is uncovered. The cost of a boundary is the cost of the best segmentation of the text from that
        // boundary to the end of the piece: its number of uncovered code units, then its number of words.
        var limit = Math.Min(text.Length, PieceLength);
        var choices = choiceBuffer[..(limit + 1)];
        var costs = costBuffer[..(limit + 1)];
        choices.Fill(NotBoundary);

        // The pieces overlap: the clusters at the start of this one were read by the previous one.
        var end = boundaryLength;
        for (var i = 0; i < end; i += 64)
        {
            var bits = boundaries[i >> 6];
            while (bits != 0)
            {
                choices[i + BitOperations.TrailingZeroCount(bits)] = 0;
                bits &= bits - 1;
            }
        }

        while (end < limit)
        {
            var length = GetClusterLength(text[end..]);
            if (end + length > limit)
            {
                // A cluster that does not fit in a piece cannot be in a word.
                if (end == 0)
                    return length;

                break;
            }

            choices[end] = 0;
            end += length;
        }

        choices[end] = 0;
        costs[end] = 0;
        var next = end;
        for (var start = end - 1; start >= 0; start--)
        {
            if (choices[start] == NotBoundary)
                continue;

            var best = costs[next] + ((next - start) << 16);
            var choice = 0;
            var node = 0;
            for (var index = start; index < end; index++)
            {
                node = FindChild(node, text[index]);
                if (node < 0)
                    break;

                if (!IsWord(node) || choices[index + 1] == NotBoundary)
                    continue;

                // A word is preferred to an uncovered cluster that costs the same, and a longer word to a shorter one.
                var cost = costs[index + 1] + 1;
                if (cost <= best)
                {
                    best = cost;
                    choice = index + 1 - start;
                }
            }

            costs[start] = best;
            choices[start] = (ushort)choice;
            next = start;
        }

        // The end of a piece that is not the end of the text is arbitrary: what is close to it is segmented again
        // with the text that follows.
        var isLastPiece = end == text.Length;
        var position = 0;
        while (position < end && (isLastPiece || position < KeptLength))
        {
            int wordLength = choices[position];
            if (wordLength != 0)
            {
                wordStarts[position >> 6] |= 1UL << (position & 63);
                position += wordLength;
            }
            else
            {
                do
                {
                    position++;
                }
                while (choices[position] == NotBoundary);
            }
        }

        boundaries.Clear();
        boundaryLength = isLastPiece ? 0 : end - position;
        for (var i = 0; i < boundaryLength; i++)
        {
            if (choices[position + i] != NotBoundary)
            {
                boundaries[i >> 6] |= 1UL << (i & 63);
            }
        }

        return position;
    }

    /// <summary>Gets the length of the first grapheme cluster of a text, with the clusters that follow it and start with a combining mark.</summary>
    private static int GetClusterLength(ReadOnlySpan<char> text)
    {
        var length = Unicode.GetGraphemeClusterLength(text);
        while (length < text.Length && IsCombiningMark(Unicode.DecodeAt(text, length, out _)))
        {
            length += Unicode.GetGraphemeClusterLength(text[length..]);
        }

        return length;
    }

    /// <summary>Determines whether rule LB9 attaches a character to the character before it.</summary>
    private static bool IsCombiningMark(int codePoint)
    {
        // See UnicodeTables.GetLineBreak for the layout of the tuple: the bit 15 is General_Category Mn or Mc (LB1).
        var tuple = UnicodeProperties.GetLineBreakTuple(codePoint);
        return (LineBreak)(tuple & 0xFF) switch
        {
            LineBreak.CombiningMark or LineBreak.ZWJ => true,
            LineBreak.ComplexContext => (tuple & 0x8000) != 0,
            _ => false,
        };
    }

    private bool IsWord(int node) => (_isWord[node >> 6] & (1UL << (node & 63))) != 0;

    private static (DenseChildren[] Tables, int[] Nodes) CreateDenseChildren(int[] firstChildren, char[] letters)
    {
        // The nodes are numbered level by level: the children of the nodes before n are the nodes before firstChildren[n].
        var denseCount = 1;
        for (var depth = 1; depth < DenseDepth; depth++)
        {
            denseCount = firstChildren[denseCount];
        }

        var tables = new DenseChildren[denseCount];
        var nodeCount = 0;
        for (var node = 0; node < tables.Length; node++)
        {
            var first = firstChildren[node];
            var count = firstChildren[node + 1] - first;
            if (count < MinDenseChildCount)
                continue;

            var length = letters[first + count - 1] - letters[first] + 1;
            if (length > count * MaxDenseTableRatio)
                continue;

            tables[node] = new DenseChildren(nodeCount, letters[first], length);
            nodeCount += length;
        }

        var nodes = new int[nodeCount];
        nodes.AsSpan().Fill(-1);
        for (var node = 0; node < tables.Length; node++)
        {
            var table = tables[node];
            if (table.Length == 0)
                continue;

            for (var child = firstChildren[node]; child < firstChildren[node + 1]; child++)
            {
                nodes[table.Offset + letters[child] - table.Min] = child;
            }
        }

        return (tables, nodes);
    }

    private int FindChild(int node, char letter)
    {
        if ((uint)node < (uint)_denseChildren.Length)
        {
            var table = _denseChildren[node];
            if (table.Length != 0)
            {
                var offset = letter - table.Min;
                return (uint)offset < (uint)table.Length ? _denseNodes[table.Offset + offset] : -1;
            }
        }

        var low = _firstChildren[node];
        var high = _firstChildren[node + 1] - 1;
        while (low <= high)
        {
            var middle = (int)(((uint)low + (uint)high) / 2);
            var value = _letters[middle];
            if (letter < value)
            {
                high = middle - 1;
            }
            else if (letter > value)
            {
                low = middle + 1;
            }
            else
            {
                return middle;
            }
        }

        return -1;
    }

    private static byte[] ReadToEnd(Stream stream, long maxLength)
    {
        using var buffer = new MemoryStream();
        var chunk = new byte[16 * 1024];
        int read;
        while ((read = stream.Read(chunk)) > 0)
        {
            if (buffer.Length + read > maxLength)
                throw new FormatException("The word list exceeds the maximum input length");

            buffer.Write(chunk, 0, read);
        }

        return buffer.ToArray();
    }

    private static async Task<byte[]> ReadToEndAsync(Stream stream, long maxLength, CancellationToken cancellationToken)
    {
        using var buffer = new MemoryStream();
        var chunk = new byte[16 * 1024];
        int read;
        while ((read = await stream.ReadAsync(chunk, cancellationToken).ConfigureAwait(false)) > 0)
        {
            if (buffer.Length + read > maxLength)
                throw new FormatException("The word list exceeds the maximum input length");

            buffer.Write(chunk, 0, read);
        }

        return buffer.ToArray();
    }

    private readonly record struct DenseChildren(int Offset, char Min, int Length);
}
