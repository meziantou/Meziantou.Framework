using System.Buffers;
using System.Collections.Frozen;

namespace Meziantou.Framework;

/// <summary>A hyphenator whose patterns are read from their text form: the words are matched by code point, and their limits count the grapheme clusters.</summary>
internal sealed class PatternHyphenator : Hyphenator
{
    private const int WordBoundary = '.';

    // A letter of a word that must not match the dot of a pattern.
    private const int NoLetter = -1;

    // The greatest length of the table of the children of the root.
    private const int MaxRootTableLength = 4096;

    // The longest word whose working buffers are on the stack: 13 bytes per UTF-16 code unit
    private const int StackallocWordLength = 64;

    // The trie of the patterns: the node 0 is the root, and the edges of a node are sorted by letter.
    private readonly int[] _edgeStarts;
    private readonly int[] _edgeLetters;
    private readonly int[] _edgeTargets;
    private readonly int[] _valueOffsets;
    private readonly byte[] _values;

    // The patterns are looked up from every letter of a word, so the root also has a table indexed by letter: the
    // element of a letter is its child, or -1. It is null when the letters of the root are too far apart.
    private readonly int[]? _rootChildren;
    private readonly int _rootMinLetter;

    private readonly FrozenDictionary<string, byte[]> _exceptions;
    private readonly FrozenDictionary<string, byte[]>.AlternateLookup<ReadOnlySpan<char>> _exceptionLookup;

    private PatternHyphenator(List<Pattern> patterns, Dictionary<string, byte[]> exceptions, HyphenatorOptions options)
        : base(options.LeftHyphenMin, options.RightHyphenMin, options.MaxWordLength, options.HyphenatesCapitalizedWords)
    {
        _exceptions = exceptions.ToFrozenDictionary(StringComparer.Ordinal);
        _exceptionLookup = _exceptions.GetAlternateLookup<ReadOnlySpan<char>>();

        // Sorted patterns give the nodes in depth-first order, and the children of a node in the order of their letters.
        // The sort is stable, so that the duplicates keep the order of the input.
        var sortedPatterns = patterns.OrderBy(pattern => pattern.Letters, Comparer<int[]>.Create((left, right) => left.AsSpan().SequenceCompareTo(right)));
        var parents = new List<int> { -1 };
        var letters = new List<int> { 0 };
        var valueOffsets = new List<int> { -1 };
        var values = new List<byte>();
        var path = new List<int> { 0 };
        int[] previous = [];
        var count = 0;
        foreach (var pattern in sortedPatterns)
        {
            var common = pattern.Letters.AsSpan().CommonPrefixLength(previous);
            if (common == pattern.Letters.Length && common == previous.Length)
            {
                // The same letters twice: the last pattern wins.
                valueOffsets[path[^1]] = values.Count;
                values.AddRange(pattern.Values);
                continue;
            }

            path.RemoveRange(common + 1, path.Count - common - 1);
            for (var i = common; i < pattern.Letters.Length; i++)
            {
                parents.Add(path[^1]);
                letters.Add(pattern.Letters[i]);
                valueOffsets.Add(-1);
                path.Add(parents.Count - 1);
            }

            valueOffsets[path[^1]] = values.Count;
            values.AddRange(pattern.Values);
            previous = pattern.Letters;
            count++;
        }

        PatternCount = count;
        var nodeCount = parents.Count;
        _edgeStarts = new int[nodeCount + 1];
        for (var node = 1; node < nodeCount; node++)
        {
            _edgeStarts[parents[node] + 1]++;
        }

        for (var node = 0; node < nodeCount; node++)
        {
            _edgeStarts[node + 1] += _edgeStarts[node];
        }

        _edgeLetters = new int[nodeCount - 1];
        _edgeTargets = new int[nodeCount - 1];
        var next = new int[nodeCount];
        for (var node = 1; node < nodeCount; node++)
        {
            var parent = parents[node];
            var edge = _edgeStarts[parent] + next[parent]++;
            _edgeLetters[edge] = letters[node];
            _edgeTargets[edge] = node;
        }

        _valueOffsets = [.. valueOffsets];
        _values = [.. values];

        var rootEdgeCount = _edgeStarts[1];
        if (rootEdgeCount > 0 && _edgeLetters[rootEdgeCount - 1] - _edgeLetters[0] < MaxRootTableLength)
        {
            _rootMinLetter = _edgeLetters[0];
            _rootChildren = new int[_edgeLetters[rootEdgeCount - 1] - _rootMinLetter + 1];
            _rootChildren.AsSpan().Fill(-1);
            for (var edge = 0; edge < rootEdgeCount; edge++)
            {
                _rootChildren[_edgeLetters[edge] - _rootMinLetter] = _edgeTargets[edge];
            }
        }
    }

    /// <inheritdoc/>
    public override int PatternCount { get; }

    /// <inheritdoc/>
    public override int ExceptionCount => _exceptions.Count;

    /// <summary>Parses the patterns and the exceptions, whose length is checked by the caller.</summary>
    public static PatternHyphenator Create(ReadOnlySpan<char> patterns, ReadOnlySpan<char> exceptions, HyphenatorOptions options)
    {
        var patternList = new List<Pattern>();
        var exceptionMap = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        ParseInput(patterns, areExceptions: false, patternList, exceptionMap, options);
        ParseInput(exceptions, areExceptions: true, patternList, exceptionMap, options);
        return new PatternHyphenator(patternList, exceptionMap, options);
    }

    /// <inheritdoc/>
    public override int Hyphenate(ReadOnlySpan<char> word, Span<int> breakPositions)
    {
        if (word.Length < 2 || word.Length > MaxWordLength)
            return 0;

        // A break leaves LeftHyphenMin grapheme clusters before it and RightHyphenMin after it, and a cluster has at least
        // one UTF-16 code unit: a shorter word has no break, and most words of a text are short.
        if (word.Length < LeftHyphenMin + RightHyphenMin)
            return 0;

        // The buffers take 13 bytes per UTF-16 code unit: a longer word than StackallocWordLength rents them, so that
        // the stack stays under 1 KB whatever MaxWordLength is.
        var hasExceptions = _exceptions.Count != 0;
        int[]? rentedNumbers = null;
        char[]? rentedLowercase = null;
        byte[]? rentedScores = null;
        try
        {
            var isShortWord = word.Length <= StackallocWordLength;
            Span<int> numbers = isShortWord ? stackalloc int[(2 * StackallocWordLength) + 3] : (rentedNumbers = ArrayPool<int>.Shared.Rent((2 * word.Length) + 3));
            var letters = numbers[..(word.Length + 2)];
            var offsets = numbers.Slice(word.Length + 2, word.Length + 1);
            Span<char> lowercase = !hasExceptions ? default : isShortWord ? stackalloc char[2 * StackallocWordLength] : (rentedLowercase = ArrayPool<char>.Shared.Rent(2 * word.Length));
            Span<byte> scoreBuffer = isShortWord ? stackalloc byte[StackallocWordLength + 1] : (rentedScores = ArrayPool<byte>.Shared.Rent(word.Length + 1));
            return Hyphenate(word, breakPositions, letters, offsets, lowercase, scoreBuffer);
        }
        finally
        {
            if (rentedNumbers is not null)
                ArrayPool<int>.Shared.Return(rentedNumbers);

            if (rentedLowercase is not null)
                ArrayPool<char>.Shared.Return(rentedLowercase);

            if (rentedScores is not null)
                ArrayPool<byte>.Shared.Return(rentedScores);
        }
    }

    private int Hyphenate(ReadOnlySpan<char> word, Span<int> breakPositions, Span<int> letters, Span<int> offsets, Span<char> lowercase, Span<byte> scoreBuffer)
    {
        // The lowercase letters of the word between two word boundaries, and the UTF-16 index of each letter. The
        // lowercase word is only needed to look up the exceptions.
        var hasExceptions = !lowercase.IsEmpty;
        var letterCount = 0;
        var lowercaseLength = 0;
        letters[0] = WordBoundary;
        for (var index = 0; index < word.Length;)
        {
            int codePoint;
            int length;
            var c = word[index];
            if (char.IsAscii(c))
            {
                // The lowercase mapping of an ASCII character is ASCII
                codePoint = char.IsAsciiLetterUpper(c) ? c | 0x20 : c;
                length = 1;
            }
            else
            {
                codePoint = UnicodeProperties.ToSimpleLowercase(Unicode.DecodeAt(word, index, out length));
            }

            offsets[letterCount] = index;
            letters[++letterCount] = codePoint == WordBoundary ? NoLetter : codePoint;
            if (hasExceptions)
            {
                lowercaseLength += Encode(codePoint, lowercase[lowercaseLength..]);
            }

            index += length;
        }

        offsets[letterCount] = word.Length;
        letters[letterCount + 1] = WordBoundary;

        // scores[i] is the value of a break before the letter i of the word; odd values allow the break.
        var scores = scoreBuffer[..(letterCount + 1)];
        scores.Clear();
        if (hasExceptions && _exceptionLookup.TryGetValue(lowercase[..lowercaseLength], out var exception))
        {
            foreach (var position in exception)
            {
                scores[position] = 1;
            }
        }
        else
        {
            ApplyPatterns(letters[..(letterCount + 2)], scores);
        }

        // A break stays outside the grapheme clusters, and the minimums count clusters. The letters are not needed
        // anymore: their buffer receives the start of each cluster.
        var clusterStarts = letters;
        var clusterCount = 0;
        for (var index = 0; index < word.Length; index += Unicode.GetGraphemeClusterLength(word[index..]))
        {
            clusterStarts[clusterCount++] = index;
        }

        var count = 0;
        var letter = 0;
        for (var cluster = LeftHyphenMin; cluster <= clusterCount - RightHyphenMin; cluster++)
        {
            var start = clusterStarts[cluster];
            while (offsets[letter] < start)
            {
                letter++;
            }

            if ((scores[letter] & 1) != 0)
            {
                if (count == breakPositions.Length)
                    throw new ArgumentException("The destination is too small", nameof(breakPositions));

                breakPositions[count++] = start;
            }
        }

        return count;
    }

    private void ApplyPatterns(ReadOnlySpan<int> letters, Span<byte> scores)
    {
        // letters[0] and letters[^1] are the word boundaries: the position p of a pattern that starts at the letter i
        // is the break before letters[i + p], which is the letter i + p - 1 of the word.
        for (var start = 0; start < letters.Length; start++)
        {
            var node = 0;
            for (var index = start; index < letters.Length; index++)
            {
                node = FindChild(node, letters[index]);
                if (node < 0)
                    break;

                var offset = _valueOffsets[node];
                if (offset < 0)
                    continue;

                var values = _values.AsSpan(offset, index - start + 2);
                for (var p = 0; p < values.Length; p++)
                {
                    var position = start + p - 1;
                    if ((uint)position < (uint)scores.Length && values[p] > scores[position])
                    {
                        scores[position] = values[p];
                    }
                }
            }
        }
    }

    private int FindChild(int node, int letter)
    {
        if (node == 0 && _rootChildren is not null)
        {
            var offset = letter - _rootMinLetter;
            return (uint)offset < (uint)_rootChildren.Length ? _rootChildren[offset] : -1;
        }

        var low = _edgeStarts[node];
        var high = _edgeStarts[node + 1] - 1;
        while (low <= high)
        {
            var middle = (int)(((uint)low + (uint)high) / 2);
            var value = _edgeLetters[middle];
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
                return _edgeTargets[middle];
            }
        }

        return -1;
    }

    private static int Encode(int codePoint, Span<char> destination)
    {
        if (codePoint > 0xFFFF)
        {
            var value = codePoint - 0x10000;
            destination[0] = (char)(0xD800 + (value >> 10));
            destination[1] = (char)(0xDC00 + (value & 0x3FF));
            return 2;
        }

        destination[0] = (char)codePoint;
        return 1;
    }

    /// <summary>Reads the tokens of an input: patterns or exceptions, by group or by default.</summary>
    private static void ParseInput(ReadOnlySpan<char> input, bool areExceptions, List<Pattern> patterns, Dictionary<string, byte[]> exceptions, HyphenatorOptions options)
    {
        var isInGroup = false;
        var defaultKind = areExceptions;
        var kind = defaultKind;
        for (var index = 0; index < input.Length;)
        {
            var c = input[index];
            if (char.IsWhiteSpace(c))
            {
                index++;
            }
            else if (c == '%')
            {
                var end = input[index..].IndexOfAny('\n', '\r');
                index = end < 0 ? input.Length : index + end;
            }
            else if (c == '\\')
            {
                // The only commands are the two groups; nothing else of TeX is interpreted.
                var name = input[(index + 1)..];
                bool isExceptionGroup;
                if (name.StartsWith("patterns", StringComparison.Ordinal))
                {
                    isExceptionGroup = false;
                    index += 1 + "patterns".Length;
                }
                else if (name.StartsWith("hyphenation", StringComparison.Ordinal))
                {
                    isExceptionGroup = true;
                    index += 1 + "hyphenation".Length;
                }
                else
                {
                    throw new FormatException("The hyphenation patterns contain a command other than \\patterns and \\hyphenation");
                }

                while (index < input.Length && char.IsWhiteSpace(input[index]))
                {
                    index++;
                }

                if (isInGroup || index >= input.Length || input[index] != '{')
                    throw new FormatException("A group of hyphenation patterns must start with '{' and cannot be nested");

                index++;
                isInGroup = true;
                kind = isExceptionGroup;
            }
            else if (c == '}')
            {
                if (!isInGroup)
                    throw new FormatException("The hyphenation patterns contain a '}' without a group");

                index++;
                isInGroup = false;
                kind = defaultKind;
            }
            else
            {
                var end = index;
                while (end < input.Length && !char.IsWhiteSpace(input[end]) && input[end] is not ('%' or '\\' or '{' or '}'))
                {
                    end++;
                }

                if (end < input.Length && input[end] == '{')
                    throw new FormatException("The hyphenation patterns contain a '{' without a command");

                var token = input[index..end];
                if (kind)
                {
                    AddException(token, exceptions, options);
                }
                else
                {
                    AddPattern(token, patterns, options);
                }

                index = end;
            }
        }

        if (isInGroup)
            throw new FormatException("A group of hyphenation patterns is not closed");
    }

    private static void AddPattern(ReadOnlySpan<char> token, List<Pattern> patterns, HyphenatorOptions options)
    {
        if (patterns.Count >= options.MaxPatternCount)
            throw new FormatException("There are more hyphenation patterns than the maximum pattern count");

        // The value before each letter, and one after the last letter.
        Span<int> letters = stackalloc int[Math.Min(token.Length, options.MaxPatternLength)];
        Span<byte> values = stackalloc byte[letters.Length + 1];
        values.Clear();
        var count = 0;
        var hasValue = false;
        for (var index = 0; index < token.Length;)
        {
            var c = token[index];
            if (char.IsAsciiDigit(c))
            {
                if (hasValue)
                    throw new FormatException($"The hyphenation pattern '{token}' has two digits in a row");

                values[count] = (byte)(c - '0');
                hasValue = true;
                index++;
                continue;
            }

            if (token[index] == '^' && index + 1 < token.Length && token[index + 1] == '^')
                throw new FormatException("The ^^ notation of TeX is not supported in hyphenation patterns");

            var codePoint = Unicode.DecodeAt(token, index, out var length);
            if (char.IsSurrogate((char)codePoint) && length == 1)
                throw new FormatException("The hyphenation patterns contain an unpaired surrogate");

            if (count == letters.Length)
                throw new FormatException($"The hyphenation pattern '{token}' is longer than the maximum pattern length");

            // A dot only stands for a word boundary at the two ends of a pattern.
            if (codePoint == WordBoundary && count != 0 && index + length != token.Length)
                throw new FormatException($"The hyphenation pattern '{token}' has a dot inside it");

            letters[count++] = codePoint == WordBoundary ? WordBoundary : UnicodeProperties.ToSimpleLowercase(codePoint);
            hasValue = false;
            index += length;
        }

        if (count == 0 || (count == 1 && letters[0] == WordBoundary))
            throw new FormatException($"The hyphenation pattern '{token}' has no letter");

        patterns.Add(new Pattern(letters[..count].ToArray(), values[..(count + 1)].ToArray()));
    }

    private static void AddException(ReadOnlySpan<char> token, Dictionary<string, byte[]> exceptions, HyphenatorOptions options)
    {
        if (exceptions.Count >= options.MaxPatternCount)
            throw new FormatException("There are more hyphenation exceptions than the maximum pattern count");

        // The positions are counted in letters: the break is before the letter at that position.
        Span<char> word = stackalloc char[options.MaxPatternLength * 2];
        Span<byte> positions = stackalloc byte[options.MaxPatternLength];
        var wordLength = 0;
        var letterCount = 0;
        var positionCount = 0;
        for (var index = 0; index < token.Length;)
        {
            if (token[index] == '-')
            {
                if (letterCount > 0 && (positionCount == 0 || positions[positionCount - 1] != letterCount))
                {
                    positions[positionCount++] = (byte)letterCount;
                }

                index++;
                continue;
            }

            var codePoint = Unicode.DecodeAt(token, index, out var length);
            if (char.IsSurrogate((char)codePoint) && length == 1)
                throw new FormatException("The hyphenation exceptions contain an unpaired surrogate");

            if (letterCount == options.MaxPatternLength)
                throw new FormatException($"The hyphenation exception '{token}' is longer than the maximum pattern length");

            wordLength += Encode(UnicodeProperties.ToSimpleLowercase(codePoint), word[wordLength..]);
            letterCount++;
            index += length;
        }

        if (letterCount == 0)
            throw new FormatException($"The hyphenation exception '{token}' has no letter");

        // A hyphen at the end of the word is not a break.
        if (positionCount > 0 && positions[positionCount - 1] == letterCount)
        {
            positionCount--;
        }

        exceptions[new string(word[..wordLength])] = positions[..positionCount].ToArray();
    }

    private readonly record struct Pattern(int[] Letters, byte[] Values);
}
