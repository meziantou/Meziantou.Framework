using System.Buffers;

namespace Meziantou.Framework;

/// <summary>
/// The dictionary break engine of ICU for Chinese and Japanese (<c>CjkBreakEngine</c> of <c>icu4c/source/common/dictbe.cpp</c>,
/// without the phrase breaking): the segmentation of the run whose words have the smallest total cost.
/// </summary>
/// <remarks>
/// The run is normalized to NFKC. The cost of a word is its value in the word list; a character that does not start a
/// word of one character is a word of the highest cost (255); and the first character of a run of katakana starts a
/// word that is the whole run, with a cost that depends on its length.
/// </remarks>
internal sealed class IcuCjkBreakEngine : IcuDictionaryBreakEngine
{
    private const int MaxWordSize = 20;
    private const int MaxKatakanaLength = 8;
    private const int MaxKatakanaGroupLength = 20;
    private const uint MaxSnlp = 255;

    // The length of the buffers that are on the stack: the longer ones come from the pool
    private const int StackBufferLength = 128;

    private IcuCjkBreakEngine()
        : base(IcuWordDictionaryKind.ChineseJapanese)
    {
    }

    public static IcuCjkBreakEngine Instance { get; } = new();

    // The cost of a run of katakana by length, based on the length frequencies of all the katakana phrases in the dictionary
    private static ReadOnlySpan<uint> KatakanaCosts => [8192, 984, 408, 240, 204, 252, 300, 372, 480];

    // The NFKC form of the halfwidth katakana, from U+FF66 to U+FF9D
    private static ReadOnlySpan<char> FullwidthKatakana => "ヲァィゥェォャュョッーアイウエオカキクケコサシスセソタチツテトナニヌネノハヒフヘホマミムメモヤユヨラリルレロワン";

    // [[:Han:][:Hiragana:][:Katakana:]ーｰﾞﾟ]
    public override bool Handles(int codePoint)
    {
        if ((uint)codePoint > 0x10FFFF)
            return false;

        return codePoint is 0x30FC or 0xFF70 or 0xFF9E or 0xFF9F || UnicodeScripts.GetScript(codePoint) is UnicodeScript.Han or UnicodeScript.Hiragana or UnicodeScript.Katakana;
    }

    [SuppressMessage("Interoperability", "CA1416:Validate platform compatibility", Justification = "FormKC and FormKD are unsupported by string.Normalize on the browser; UnicodeNormalization implements every form itself")]
    private protected override int FindBreaksCore(ReadOnlySpan<char> text, Span<int> breakPositions, ref ProgressReporter progress)
    {
        if (IsNormalized(text, ref progress))
            return FindBreaks(text.Length, text, inputMap: default, breakPositions, ref progress);

        var run = new NormalizedRun(stackalloc char[StackBufferLength], stackalloc int[StackBufferLength + 1]);
        try
        {
            for (var index = 0; index < text.Length;)
            {
                // Once per normalization chunk
                var chunkStart = index;
                if (TryReadHalfwidthKatakana(text, ref index, out var katakana))
                {
                    run.Append(katakana, chunkStart);
                    progress.Report(index - chunkStart);
                    continue;
                }

                IcuWordDictionary.DecodeAt(text, index, out var length);
                index += length;
                while (index < text.Length && !HasNfkcBoundaryBefore(IcuWordDictionary.DecodeAt(text, index, out length)))
                {
                    index += length;
                    progress.Report(length);
                }

                progress.Report(length);
                run.AppendChunk(text[chunkStart..index], chunkStart);
            }

            return FindBreaks(text.Length, run.Text, run.Complete(text.Length), breakPositions, ref progress);
        }
        finally
        {
            run.Dispose();
        }
    }

    /// <summary>Determines whether a run is normalized to NFKC.</summary>
    /// <remarks>A run is normalized when its parts are, if there is a normalization boundary between them: a long run is read by parts when there is a callback to call between them.</remarks>
    [SuppressMessage("Interoperability", "CA1416:Validate platform compatibility", Justification = "FormKC and FormKD are unsupported by string.Normalize on the browser; UnicodeNormalization implements every form itself")]
    private static bool IsNormalized(ReadOnlySpan<char> text, ref ProgressReporter progress)
    {
        const int PartLength = 1 << 15;
        while (progress.HasCallback && text.Length > PartLength)
        {
            // Not between the surrogates of a pair either
            var end = PartLength;
            while (end < text.Length && (char.IsLowSurrogate(text[end]) || !HasNfkcBoundaryBefore(IcuWordDictionary.DecodeAt(text, end, out _))))
            {
                end++;
                progress.Report(1);
            }

            if (!UnicodeNormalization.IsNormalized(text[..end], NormalizationForm.FormKC))
                return false;

            progress.Report(PartLength);
            text = text[end..];
        }

        return UnicodeNormalization.IsNormalized(text, NormalizationForm.FormKC);
    }

    /// <summary>Finds the breaks of the normalized text.</summary>
    /// <param name="textLength">The length of the text of the run.</param>
    /// <param name="inString">The text of the run, normalized to NFKC.</param>
    /// <param name="inputMap">The index in the text of the run of each index of <paramref name="inString"/> and of its end, or an empty span when it is the same index.</param>
    /// <param name="breakPositions">The buffer that receives the positions.</param>
    /// <param name="progress">The progress of the segmentation.</param>
    private int FindBreaks(int textLength, ReadOnlySpan<char> inString, ReadOnlySpan<int> inputMap, Span<int> breakPositions, ref ProgressReporter progress)
    {
        var codePointCount = CountCodePoints(inString, ref progress);
        var bufferLength = codePointCount + 1;
        var hasSupplementaryCharacters = codePointCount != inString.Length;
        if (bufferLength <= StackBufferLength)
        {
            Span<int> codePointMap = stackalloc int[hasSupplementaryCharacters ? StackBufferLength : 0];
            Span<uint> bestSnlp = stackalloc uint[StackBufferLength];
            Span<int> prev = stackalloc int[StackBufferLength];
            Span<int> boundaries = stackalloc int[StackBufferLength];
            if (hasSupplementaryCharacters)
            {
                CreateCodePointMap(inString, inputMap, codePointMap[..bufferLength], ref progress);
            }

            return FindBestSegmentation(textLength, inString, hasSupplementaryCharacters ? codePointMap[..bufferLength] : inputMap, bestSnlp[..bufferLength], prev[..bufferLength], boundaries[..bufferLength], breakPositions, ref progress);
        }

        var rentedCodePointMap = hasSupplementaryCharacters ? ArrayPool<int>.Shared.Rent(bufferLength) : null;
        var rentedBestSnlp = ArrayPool<uint>.Shared.Rent(bufferLength);
        var rentedPrev = ArrayPool<int>.Shared.Rent(bufferLength);
        var rentedBoundaries = ArrayPool<int>.Shared.Rent(bufferLength);
        try
        {
            if (rentedCodePointMap is not null)
            {
                CreateCodePointMap(inString, inputMap, rentedCodePointMap.AsSpan(0, bufferLength), ref progress);
                inputMap = rentedCodePointMap.AsSpan(0, bufferLength);
            }

            return FindBestSegmentation(textLength, inString, inputMap, rentedBestSnlp.AsSpan(0, bufferLength), rentedPrev.AsSpan(0, bufferLength), rentedBoundaries.AsSpan(0, bufferLength), breakPositions, ref progress);
        }
        finally
        {
            if (rentedCodePointMap is not null)
                ArrayPool<int>.Shared.Return(rentedCodePointMap);

            ArrayPool<uint>.Shared.Return(rentedBestSnlp);
            ArrayPool<int>.Shared.Return(rentedPrev);
            ArrayPool<int>.Shared.Return(rentedBoundaries);
        }
    }

    /// <summary>
    /// Maps the code points of a normalized text that has supplementary characters: the dictionary produces boundary positions
    /// in terms of code point indexes, not in terms of code unit indexes.
    /// </summary>
    /// <param name="inString">The normalized text.</param>
    /// <param name="inputMap">The index in the text of the run of each index of <paramref name="inString"/> and of its end, or an empty span when it is the same index.</param>
    /// <param name="codePointMap">The buffer that receives the index in the text of the run of each code point of <paramref name="inString"/> and of its end.</param>
    /// <param name="progress">The progress of the segmentation.</param>
    private static void CreateCodePointMap(ReadOnlySpan<char> inString, ReadOnlySpan<int> inputMap, Span<int> codePointMap, ref ProgressReporter progress)
    {
        var codeUnitIndex = 0;
        for (var codePointIndex = 0; codePointIndex < codePointMap.Length; codePointIndex++)
        {
            codePointMap[codePointIndex] = inputMap.IsEmpty ? codeUnitIndex : inputMap[codeUnitIndex];
            codeUnitIndex = MoveIndex32(inString, codeUnitIndex, 1);
            progress.ReportIteration(codePointIndex);
        }
    }

    /// <summary>Finds the breaks of the normalized text, and converts them to positions in the text of the run.</summary>
    /// <remarks>The length of the three buffers is the number of code points of the normalized text, plus one. Their content is not read before it is written.</remarks>
    private int FindBestSegmentation(int textLength, ReadOnlySpan<char> inString, ReadOnlySpan<int> inputMap, Span<uint> bestSnlp, Span<int> prev, Span<int> boundaries, Span<int> breakPositions, ref ProgressReporter progress)
    {
        var codePointCount = bestSnlp.Length - 1;

        // bestSnlp[i] is the snlp of the best segmentation of the first i code points in the range to be matched
        bestSnlp[0] = 0;
        bestSnlp[1..].Fill(uint.MaxValue);

        // prev[i] is the index of the last code point in the previous word in the best segmentation of the first i code points
        prev.Fill(-1);

        var dictionary = IcuWordDictionary.Get(DictionaryKind);
        Span<int> codeUnitLengths = stackalloc int[MaxWordSize + 1];
        Span<int> lengths = stackalloc int[MaxWordSize + 1];
        Span<int> values = stackalloc int[MaxWordSize + 1];

        // Dynamic programming to find the best segmentation: i is the code point index, ix the corresponding code unit index
        var ix = 0;
        var isPreviousKatakana = false;
        for (var i = 0; i < codePointCount; i++, ix = MoveIndex32(inString, ix, 1))
        {
            progress.ReportIteration(i);
            if (bestSnlp[i] == uint.MaxValue)
                continue;

            // The lengths are in code points
            var count = dictionary.Matches(inString, ix, MaxWordSize, codeUnitLengths[..MaxWordSize], lengths[..MaxWordSize], values[..MaxWordSize], out _);

            // If there are no single character matches found in the dictionary starting with this character, treat
            // character as a 1-character word with the highest value possible, i.e. the least likely to occur. Exclude
            // Korean characters from this treatment, as they should be left together by default.
            var codePoint = IcuWordDictionary.DecodeAt(inString, ix, out _);
            if ((count == 0 || lengths[0] != 1) && !IsHangulSyllable(codePoint))
            {
                values[count] = (int)MaxSnlp;
                lengths[count] = 1;
                count++;
            }

            for (var j = 0; j < count; j++)
            {
                var newSnlp = bestSnlp[i] + (uint)values[j];
                var end = lengths[j] + i;
                if (newSnlp < bestSnlp[end])
                {
                    bestSnlp[end] = newSnlp;
                    prev[end] = i;
                }
            }

            // In Japanese, a katakana word in single character is pretty rare. So we apply the following heuristic to
            // katakana: any continuous run of katakana characters is considered a candidate word with a default cost
            // specified in the katakana cost table according to its length.
            var isKatakana = IsKatakana(codePoint);
            var katakanaRunLength = 1;
            if (!isPreviousKatakana && isKatakana)
            {
                // Find the end of the continuous run of katakana characters
                var j = MoveIndex32(inString, ix, 1);
                while (j < inString.Length && katakanaRunLength < MaxKatakanaGroupLength && IsKatakana(IcuWordDictionary.DecodeAt(inString, j, out _)))
                {
                    j = MoveIndex32(inString, j, 1);
                    katakanaRunLength++;
                }

                if (katakanaRunLength < MaxKatakanaGroupLength)
                {
                    var newSnlp = bestSnlp[i] + GetKatakanaCost(katakanaRunLength);
                    if (newSnlp < bestSnlp[i + katakanaRunLength])
                    {
                        bestSnlp[i + katakanaRunLength] = newSnlp;
                        prev[i + katakanaRunLength] = i;
                    }
                }
            }

            isPreviousKatakana = isKatakana;
        }

        // The boundaries of the best segmentation, from the end (t_boundary), with the start of the range. They strictly
        // decrease from codePointCount to 0, so there are at most codePointCount + 1 boundaries.
        var boundaryCount = 0;
        if (bestSnlp[codePointCount] == uint.MaxValue)
        {
            // No segmentation found, set boundary to end of range
            boundaries[boundaryCount++] = codePointCount;
        }
        else
        {
            for (var i = codePointCount; i > 0; i = prev[i])
            {
                progress.ReportIteration(boundaryCount);
                boundaries[boundaryCount++] = i;
            }
        }

        boundaries[boundaryCount++] = 0;

        // Convert the positions (indices in the normalized input) back to indices in the text, in increasing order, without
        // the start and the end of the range
        var previousTextPosition = -1;
        var breakCount = 0;
        for (var i = boundaryCount - 1; i >= 0; i--)
        {
            progress.ReportIteration(i);
            var codePointPosition = boundaries[i];
            var textPosition = inputMap.IsEmpty ? codePointPosition : inputMap[codePointPosition];

            // Normalization expanded the input text, the dictionary found a boundary within the expansion, giving two
            // boundaries with the same index in the original text: the second is ignored
            if (textPosition > previousTextPosition && textPosition != 0 && textPosition != textLength)
            {
                AddBreak(breakPositions, ref breakCount, textPosition);
            }

            previousTextPosition = textPosition;
        }

        return breakCount;
    }

    private static uint GetKatakanaCost(int wordLength) => wordLength > MaxKatakanaLength ? 8192 : KatakanaCosts[wordLength];

    private static bool IsKatakana(int value) => value is (>= 0x30A1 and <= 0x30FE and not 0x30FB) or (>= 0xFF66 and <= 0xFF9F);

    private static bool IsHangulSyllable(int value) => value is >= 0xAC00 and <= 0xD7A3;

    /// <summary>Determines whether the normalization to NFKC of a text is the one of its two parts, around a code point (<c>Normalizer2::hasBoundaryBefore</c>, for the characters of the engine).</summary>
    /// <remarks>
    /// The compatibility decomposition of the character starts with a starter: the character is a starter, and is not one of the
    /// five starters whose decomposition is made of combining marks (the halfwidth voiced sound marks, and three Tibetan vowel signs).
    /// </remarks>
    internal static bool HasNfkcBoundaryBefore(int codePoint)
        => codePoint is not (0xFF9E or 0xFF9F or 0x0F73 or 0x0F75 or 0x0F81) && UnicodeProperties.GetCanonicalCombiningClass(codePoint) == 0;

    /// <summary>Reads a halfwidth katakana, with its voiced sound mark, whose NFKC form is one character: most of the characters of a run that is not normalized.</summary>
    /// <returns><see langword="false"/> for any other normalization chunk; <paramref name="index"/> does not change.</returns>
    private static bool TryReadHalfwidthKatakana(ReadOnlySpan<char> text, ref int index, out char katakana)
    {
        var offset = text[index] - 0xFF66;
        if ((uint)offset >= (uint)FullwidthKatakana.Length)
        {
            katakana = default;
            return false;
        }

        katakana = FullwidthKatakana[offset];
        var end = index + 1;
        if (end < text.Length)
        {
            if (text[end] is '\uFF9E' or '\uFF9F')
            {
                if (!UnicodeNormalization.TryComposeCanonical(katakana, text[end] == '\uFF9E' ? 0x3099 : 0x309A, out var composite))
                    return false;

                katakana = (char)composite;
                end++;
            }

            if (end < text.Length && !HasNfkcBoundaryBefore(IcuWordDictionary.DecodeAt(text, end, out _)))
                return false;
        }

        index = end;
        return true;
    }

    private static int CountCodePoints(ReadOnlySpan<char> value, ref ProgressReporter progress)
    {
        var count = 0;
        for (var index = 0; index < value.Length; index = MoveIndex32(value, index, 1))
        {
            progress.ReportIteration(count);
            count++;
        }

        return count;
    }

    /// <summary>The text of a run normalized to NFKC, and the index of its characters in the text of the run. The buffers of a long text come from the pool.</summary>
    private ref struct NormalizedRun
    {
        private Span<char> _text;

        // One more element than the text: the last one is the end of the run
        private Span<int> _map;
        private char[]? _rentedText;
        private int[]? _rentedMap;
        private int _length;

        public NormalizedRun(Span<char> text, Span<int> map)
        {
            _text = text;
            _map = map;
        }

        public readonly ReadOnlySpan<char> Text => _text[.._length];

        /// <summary>Appends a normalized chunk of one character.</summary>
        public void Append(char value, int chunkStart)
        {
            if (_length == _text.Length)
            {
                Grow(1);
            }

            _text[_length] = value;
            _map[_length] = chunkStart;
            _length++;
        }

        /// <summary>Appends a normalization chunk: every character of the normalized chunk has the index of the start of the chunk.</summary>
        [SuppressMessage("Interoperability", "CA1416:Validate platform compatibility", Justification = "FormKC and FormKD are unsupported by string.Normalize on the browser; UnicodeNormalization implements every form itself")]
        public void AppendChunk(ReadOnlySpan<char> chunk, int chunkStart)
        {
            int charsWritten;
            while (!UnicodeNormalization.TryNormalize(chunk, _text[_length..], out charsWritten, NormalizationForm.FormKC))
            {
                Grow(chunk.Length);
            }

            _map.Slice(_length, charsWritten).Fill(chunkStart);
            _length += charsWritten;
        }

        /// <summary>Ends the map, and returns it.</summary>
        public readonly ReadOnlySpan<int> Complete(int textLength)
        {
            _map[_length] = textLength;
            return _map[..(_length + 1)];
        }

        public readonly void Dispose()
        {
            if (_rentedText is not null)
                ArrayPool<char>.Shared.Return(_rentedText);

            if (_rentedMap is not null)
                ArrayPool<int>.Shared.Return(_rentedMap);
        }

        private void Grow(int additional)
        {
            var capacity = checked(Math.Max(_text.Length * 2, _length + additional));
            var text = ArrayPool<char>.Shared.Rent(capacity);
            var map = ArrayPool<int>.Shared.Rent(text.Length + 1);
            _text[.._length].CopyTo(text);
            _map[.._length].CopyTo(map);
            Dispose();
            _text = _rentedText = text;
            _map = _rentedMap = map;
        }
    }
}
