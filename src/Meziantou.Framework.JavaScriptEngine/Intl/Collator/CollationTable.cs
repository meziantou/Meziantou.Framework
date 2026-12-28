using System.Runtime.InteropServices;

namespace Meziantou.Framework.JavaScriptEngine.Intl;

/// <summary>
/// A collation table: the root collation with the mappings of a tailoring (which override the root mappings), and the
/// computation of the collation elements of a string in NFD (UCA S2: prefix mappings, the longest contiguous and
/// discontiguous contractions, the implicit weights, and the numeric collation of the digits).
/// </summary>
internal sealed class CollationTable
{
    /// <summary>Replaces, in the code points, a combining mark that a discontiguous contraction consumed.</summary>
    private const int ConsumedMark = -1;

    public CollationTable(CollationMap? tailored, HashSet<int>? suppressedContractions)
    {
        Root = RootCollation.Instance;
        Tailored = tailored;
        SuppressedContractions = suppressedContractions is { Count: > 0 } ? suppressedContractions : null;
    }

    public RootCollation Root { get; }

    /// <summary>Gets the mappings of the tailoring, or null for the root collation.</summary>
    public CollationMap? Tailored { get; }

    /// <summary>Gets the code points whose root contractions are removed (<c>[suppressContractions]</c>).</summary>
    public HashSet<int>? SuppressedContractions { get; }

    /// <summary>
    /// Appends the collation elements of code points in NFD to a buffer (grown when needed) and returns the new count.
    /// The code points are modified when a discontiguous contraction consumes a combining mark.
    /// </summary>
    /// <remarks>
    /// The time is linear in the number of code points: the marks of a run are grouped by combining class, because a
    /// discontiguous contraction only considers the first mark of each class that is not consumed (the other ones are
    /// blocked), and a consumed mark is replaced with <see cref="ConsumedMark"/> instead of moving the next code points.
    /// </remarks>
    public int GetElements(Span<int> codePoints, ref ulong[] output, int outputCount, bool numeric)
    {
        var rootMap = Root.Map;
        var tailored = Tailored;
        var marks = default(MarkRun);
        var i = 0;
        while (i < codePoints.Length)
        {
            var c = codePoints[i];
            if (c == ConsumedMark)
            {
                i++;
                continue;
            }

            if (outputCount + CollationMap.CountMask + 2 > output.Length)
            {
                Array.Resize(ref output, Math.Max(output.Length * 2, outputCount + 64));
            }

            var tailoredEntry = tailored?.GetEntry(c) ?? 0;
            var rootEntry = rootMap.GetEntry(c);
            if (numeric)
            {
                // As ICU, the digits are numbers even when the tailoring maps them
                var digit = Root.GetDigitValue(c);
                if (digit >= 0)
                {
                    i = AppendNumber(codePoints, i, ref output, ref outputCount);
                    continue;
                }
            }

            if ((tailoredEntry & CollationMap.PrefixFlag) != 0 && TryMatchPrefix(tailored!, codePoints, i, out var prefixElements, out var prefixMatchEnd))
            {
                outputCount = Append(prefixElements, output, outputCount);
                i = prefixMatchEnd;
                continue;
            }

            var hasTailoredContractions = (tailoredEntry & CollationMap.ContractionFlag) != 0;
            var hasRootContractions = (rootEntry & CollationMap.ContractionFlag) != 0 && (SuppressedContractions is null || !SuppressedContractions.Contains(c));
            if (hasTailoredContractions || hasRootContractions)
            {
                if (TryMatchContraction(codePoints, i, hasTailoredContractions, hasRootContractions, ref marks, out var matchEnd, out var contraction))
                {
                    outputCount = Append(contraction, output, outputCount);
                    i = matchEnd;
                    continue;
                }
            }

            if ((tailoredEntry & CollationMap.CountMask) != 0)
            {
                outputCount = Append(tailored!.GetElements(tailoredEntry), output, outputCount);
            }
            else if ((rootEntry & CollationMap.CountMask) != 0)
            {
                outputCount = Append(rootMap.GetElements(rootEntry), output, outputCount);
            }
            else
            {
                output[outputCount++] = Root.GetImplicitCE(c);
            }

            i++;
        }

        return outputCount;
    }

    private static int Append(ReadOnlySpan<ulong> elements, ulong[] output, int outputCount)
    {
        elements.CopyTo(output.AsSpan(outputCount));
        return outputCount + elements.Length;
    }

    private static bool TryMatchPrefix(CollationMap map, ReadOnlySpan<int> codePoints, int index, out ReadOnlySpan<ulong> elements, out int matchEnd)
    {
        foreach (var mapping in map.GetPrefixMappings(codePoints[index]))
        {
            if (EndsWith(codePoints[..index], mapping.Prefix) && TryMatchNext(codePoints, index + 1, mapping.Suffix, out matchEnd))
            {
                elements = map.GetElements(mapping.Offset, mapping.Count);
                return true;
            }
        }

        elements = default;
        matchEnd = 0;
        return false;
    }

    /// <summary>Gets whether the code points that are not consumed end with a value.</summary>
    private static bool EndsWith(ReadOnlySpan<int> codePoints, ReadOnlySpan<int> value)
    {
        var position = codePoints.Length - 1;
        for (var i = value.Length - 1; i >= 0; i--, position--)
        {
            while (position >= 0 && codePoints[position] == ConsumedMark)
            {
                position--;
            }

            if (position < 0 || codePoints[position] != value[i])
                return false;
        }

        return true;
    }

    /// <summary>Gets whether the code points that are not consumed, from an index, start with a value, and the index after it.</summary>
    private static bool TryMatchNext(ReadOnlySpan<int> codePoints, int index, ReadOnlySpan<int> value, out int end)
    {
        end = index;
        foreach (var codePoint in value)
        {
            end = SkipConsumedMarks(codePoints, end);
            if (end == codePoints.Length || codePoints[end] != codePoint)
                return false;

            end++;
        }

        return true;
    }

    private static int SkipConsumedMarks(ReadOnlySpan<int> codePoints, int index)
    {
        while (index < codePoints.Length && codePoints[index] == ConsumedMark)
        {
            index++;
        }

        return index;
    }

    private bool TryGetContraction(scoped ReadOnlySpan<int> key, bool tailored, bool root, out ReadOnlySpan<ulong> elements)
    {
        if (tailored && Tailored!.TryGetContraction(key, out elements))
            return true;

        if (root && Root.Map.TryGetContraction(key, out elements))
            return true;

        elements = default;
        return false;
    }

    private bool IsContinuation(int codePoint, bool tailored, bool root) => (tailored && Tailored!.IsContinuation(codePoint)) || (root && Root.Map.IsContinuation(codePoint));

    private bool TryMatchContraction(Span<int> codePoints, int index, bool tailored, bool root, ref MarkRun marks, out int matchEnd, out ReadOnlySpan<ulong> elements)
    {
        matchEnd = index + 1;
        elements = default;

        // Quick check: the next code point, or one of the following non-starters, must continue a contraction
        var next = SkipConsumedMarks(codePoints, index + 1);
        if (next == codePoints.Length)
            return false;

        if (!IsContinuation(codePoints[next], tailored, root))
        {
            marks.MoveTo(codePoints, next);
            var continues = false;
            foreach (ref readonly var group in marks.Groups)
            {
                var position = Math.Max(group.Start, next);
                if (position < group.End && IsContinuation(codePoints[position], tailored, root))
                {
                    continues = true;
                    break;
                }
            }

            if (!continues)
                return false;
        }

        var maxLength = Math.Max(tailored ? Tailored!.MaxContractionLength : 1, root ? Root.Map.MaxContractionLength : 1);
        Span<int> key = stackalloc int[maxLength + 8];
        Span<int> ends = stackalloc int[maxLength + 1];
        var found = false;

        // S2.1: the longest contiguous match
        key[0] = codePoints[index];
        ends[1] = index + 1;
        var available = 1;
        while (available < maxLength && (next = SkipConsumedMarks(codePoints, ends[available])) < codePoints.Length)
        {
            key[available++] = codePoints[next];
            ends[available] = next + 1;
        }

        var keyLength = 1;
        for (var candidate = available; candidate >= 2; candidate--)
        {
            if (TryGetContraction(key[..candidate], tailored, root, out var contraction))
            {
                elements = contraction;
                keyLength = candidate;
                matchEnd = ends[candidate];
                found = true;
                break;
            }
        }

        // S2.1.1-S2.1.3: the unblocked non-starters that extend the match (discontiguous contractions)
        next = SkipConsumedMarks(codePoints, matchEnd);
        marks.MoveTo(codePoints, next);
        var lastSkippedCombiningClass = -1;
        foreach (ref var group in marks.Groups)
        {
            var position = Math.Max(group.Start, next);
            if (position >= group.End)
                continue;

            // Once a mark is skipped, the next ones of its combining class are blocked
            while (group.CombiningClass > lastSkippedCombiningClass && position < group.End && keyLength < key.Length)
            {
                key[keyLength] = codePoints[position];
                if (!TryGetContraction(key[..(keyLength + 1)], tailored, root, out var contraction))
                    break;

                // The code point is consumed by the contraction
                elements = contraction;
                found = true;
                keyLength++;
                codePoints[position] = ConsumedMark;
                position++;
                group.Start = position;
            }

            if (keyLength == key.Length)
                break;

            if (position < group.End)
            {
                lastSkippedCombiningClass = group.CombiningClass;
            }
        }

        return found;
    }

    // Numeric collation: a sequence of decimal digits is a number. The first CE has the primary of the digit zero plus
    // the number of significant digits; each significant digit adds a primary-only CE.
    private int AppendNumber(ReadOnlySpan<int> codePoints, int index, ref ulong[] output, ref int outputCount)
    {
        var end = index;
        var start = -1;
        while (end < codePoints.Length && Root.GetDigitValue(codePoints[end]) is var digit && digit >= 0)
        {
            if (start < 0 && digit != 0)
            {
                start = end;
            }

            end++;
        }

        if (start < 0)
        {
            start = end - 1;
        }

        var count = Math.Min(end - start, 0x9FFFE);
        if (outputCount + count + 2 > output.Length)
        {
            Array.Resize(ref output, Math.Max(output.Length * 2, outputCount + count + 64));
        }

        var zero = Root.DigitZeroPrimary;
        output[outputCount++] = CollationWeights.MakeCE(zero + (uint)count);
        for (var i = start; i < start + count; i++)
        {
            output[outputCount++] = (ulong)(zero + 1 + (uint)Root.GetDigitValue(codePoints[i])) << 32;
        }

        return end;
    }

    /// <summary>The marks of a combining class, next to each other: those that are not consumed are from <see cref="Start"/> to <see cref="End"/>.</summary>
    [StructLayout(LayoutKind.Auto)]
    private struct MarkGroup
    {
        public int Start;
        public int End;
        public int CombiningClass;
    }

    /// <summary>The run of combining marks that was read last, grouped by combining class (the marks of a string in NFD are sorted by class).</summary>
    [StructLayout(LayoutKind.Auto)]
    private struct MarkRun
    {
        private MarkGroup[]? _groups;
        private int _count;
        private int _end;

        /// <summary>Gets the groups of the run.</summary>
        public readonly Span<MarkGroup> Groups => _groups.AsSpan(0, _count);

        /// <summary>
        /// Moves to the run that contains the mark at an index: the run has no groups when there is no mark at the index. The
        /// index never decreases while the elements of a string are computed.
        /// </summary>
        public void MoveTo(ReadOnlySpan<int> codePoints, int index)
        {
            if (index < _end)
                return;

            _count = 0;
            _end = index;
            for (; _end < codePoints.Length; _end++)
            {
                var codePoint = codePoints[_end];
                var combiningClass = codePoint < 0x300 ? 0 : UnicodeProperties.GetCanonicalCombiningClass(codePoint);
                if (combiningClass == 0)
                    return;

                if (_count > 0 && _groups![_count - 1].CombiningClass == combiningClass)
                {
                    _groups[_count - 1].End = _end + 1;
                    continue;
                }

                if (_groups is null)
                {
                    _groups = new MarkGroup[4];
                }
                else if (_count == _groups.Length)
                {
                    Array.Resize(ref _groups, _count * 2);
                }

                _groups[_count++] = new MarkGroup { Start = _end, End = _end + 1, CombiningClass = combiningClass };
            }
        }
    }
}
