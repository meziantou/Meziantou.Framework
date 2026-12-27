namespace Meziantou.Framework;

/// <summary>Normalizes strings as <see cref="string.Normalize(NormalizationForm)"/> does, in linear time.</summary>
/// <remarks>
/// The runtime puts the combining marks that follow a character in the canonical order with an insertion sort, which takes
/// quadratic time for a long run of marks. The runs longer than the ones of any language are put in this order first: the text
/// stays canonically equivalent, so its normalization forms are the same, and the runtime has nothing left to move. The order of
/// the marks is the one of the runtime itself, asked with pairs of marks, so the result does not depend on the version of Unicode.
/// </remarks>
internal static class LinearNormalization
{
    // The Stream-Safe Text Format allows 30 marks: no text of a language has more
    private const int MinimumRunLength = 64;

    /// <summary>Normalizes a string.</summary>
    /// <param name="text">The text.</param>
    /// <param name="normalizationForm">The normalization form.</param>
    /// <exception cref="ArgumentException">The text is not valid Unicode.</exception>
    public static string Normalize(string text, NormalizationForm normalizationForm) => OrderLongMarkRuns(text).Normalize(normalizationForm);

    /// <summary>Puts the marks of the long runs in the canonical order. The result is canonically equivalent to the text.</summary>
    /// <param name="text">The text.</param>
    /// <returns>The text itself when it has no long run.</returns>
    /// <exception cref="ArgumentException">A long run is not valid Unicode.</exception>
    public static string OrderLongMarkRuns(string text)
    {
        StringBuilder? result = null;
        MarkOrder? order = null;
        var copied = 0;

        // A long run has a mark at one of the positions looked at
        var index = MinimumRunLength - 1;
        while (index < text.Length)
        {
            if (!CanBeMark(text, index))
            {
                index += MinimumRunLength;
                continue;
            }

            var start = index;
            while (start > copied && CanBeMark(text, start - 1))
            {
                start--;
            }

            var end = index + 1;
            while (end < text.Length && CanBeMark(text, end))
            {
                end++;
            }

            if (end - start >= MinimumRunLength)
            {
                result ??= new StringBuilder(text.Length);
                result.Append(text, copied, start - copied);
                order ??= new MarkOrder();
                order.Append(text.AsSpan(start, end - start), result);
                copied = end;
            }

            index = end + MinimumRunLength;
        }

        return result is null ? text : result.Append(text, copied, text.Length - copied).ToString();
    }

    private static bool CanBeMark(string text, int index)
    {
        var c = text[index];
        if (c < '\u0300')
            return false;

        int codePoint = c;
        if (char.IsSurrogate(c))
        {
            var start = char.IsLowSurrogate(c) ? index - 1 : index;
            if (start < 0 || start + 1 >= text.Length || !char.IsSurrogatePair(text[start], text[start + 1]))
                return false;

            codePoint = char.ConvertToUtf32(text[start], text[start + 1]);
        }

        // The normalizer can know characters that are not assigned in the version of Unicode of CharUnicodeInfo
        return CharUnicodeInfo.GetUnicodeCategory(codePoint) is UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark or UnicodeCategory.EnclosingMark or UnicodeCategory.OtherNotAssigned;
    }

    /// <summary>The canonical order of the marks, computed for the ones that are used.</summary>
    private sealed class MarkOrder
    {
        // U+0334 COMBINING TILDE OVERLAY and U+0345 COMBINING GREEK YPOGEGRAMMENI, of the first class and of the last one
        private const string FirstMark = "\u0334";
        private const string LastMark = "\u0345";

        private readonly Dictionary<Rune, string> _decompositions = [];

        // The class of each mark, or null for a character that the marks are not moved across
        private readonly Dictionary<Rune, MarkClass?> _classes = [];
        private readonly List<MarkClass> _orderedClasses = [];

        public void Append(ReadOnlySpan<char> run, StringBuilder result)
        {
            // A few marks decompose into several ones
            var marks = new List<Rune>(run.Length);
            foreach (var rune in run.EnumerateRunes())
            {
                if (!_decompositions.TryGetValue(rune, out var decomposition))
                {
                    decomposition = rune.ToString().Normalize(NormalizationForm.FormD);
                    _decompositions.Add(rune, decomposition);
                }

                foreach (var mark in decomposition.EnumerateRunes())
                {
                    marks.Add(mark);
                    if (!_classes.ContainsKey(mark))
                    {
                        _classes.Add(mark, GetClass(mark));
                    }
                }
            }

            var keys = new List<(int Rank, int Index)>();
            for (var i = 0; i < marks.Count; i++)
            {
                if (_classes[marks[i]] is { } markClass)
                {
                    keys.Add((markClass.Rank, i));
                }
                else
                {
                    AppendOrdered();
                    AppendRune(marks[i]);
                }
            }

            AppendOrdered();

            // The marks of the same class keep their order
            void AppendOrdered()
            {
                keys.Sort();
                foreach (var (_, index) in keys)
                {
                    AppendRune(marks[index]);
                }

                keys.Clear();
            }

            void AppendRune(Rune rune)
            {
                Span<char> buffer = stackalloc char[2];
                result.Append(buffer[..rune.EncodeToUtf16(buffer)]);
            }
        }

        // There are about 50 classes, so they are compared one by one
        private MarkClass? GetClass(Rune mark)
        {
            // A mark is moved after the ones of a lower class, and before the ones of a higher class
            var text = mark.ToString();
            if (IsOrdered(text + FirstMark) && IsOrdered(LastMark + text))
                return null;

            var index = 0;
            while (index < _orderedClasses.Count && !IsOrdered(text + _orderedClasses[index].Mark))
            {
                index++;
            }

            if (index < _orderedClasses.Count && IsOrdered(_orderedClasses[index].Mark + text))
                return _orderedClasses[index];

            var result = new MarkClass(text);
            _orderedClasses.Insert(index, result);
            for (var i = index; i < _orderedClasses.Count; i++)
            {
                _orderedClasses[i].Rank = i;
            }

            return result;
        }

        private static bool IsOrdered(string marks) => marks.IsNormalized(NormalizationForm.FormD);
    }

    /// <summary>The marks of a canonical combining class, that one of them represents.</summary>
    private sealed class MarkClass(string mark)
    {
        public string Mark { get; } = mark;

        public int Rank { get; set; }
    }
}
