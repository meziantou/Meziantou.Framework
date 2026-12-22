using System.Globalization;
using System.Runtime.InteropServices;

namespace Meziantou.Framework.Json.Internals;

/// <summary>Writes the supplementary characters of a string as one code unit each, so that a regular expression matches them as one character.</summary>
/// <remarks>
/// The characters that belong to the same sets of a pattern are interchangeable for this pattern. Each such group of
/// supplementary characters gets one surrogate code unit, which the pattern matches instead of the characters: a surrogate
/// stands for no character once the pairs are replaced. A pattern only has a few groups, however many characters its sets hold.
/// </remarks>
internal sealed class IRegexpAlphabet
{
    /// <summary>Replaces the unpaired surrogates, which no set matches.</summary>
    private const char UnpairedSurrogate = (char)IRegexpTranslator.LastSurrogate;

    private const int MaxGroupCount = IRegexpTranslator.LastSurrogate - IRegexpTranslator.FirstSurrogate;

    /// <summary>The runs of supplementary characters that have the same category. Finding them reads the category of every character.</summary>
    private static readonly Lazy<CategoryRun[]> CategoryRuns = new(FindCategoryRuns);

    // The characters from _starts[i] to _starts[i + 1] are in the group _groups[i]
    private readonly int[] _starts;
    private readonly int[] _groups;
    private readonly List<int>[] _codeUnits;

    private IRegexpAlphabet(int[] starts, int[] groups, List<int>[] codeUnits)
    {
        _starts = starts;
        _groups = groups;
        _codeUnits = codeUnits;
    }

    /// <summary>Gets the code units that stand for the supplementary characters of a set, in increasing order.</summary>
    /// <param name="set">The index of the set in the list the alphabet was created from.</param>
    public List<int> GetCodeUnits(int set) => _codeUnits[set];

    /// <summary>Groups the supplementary characters by the sets they belong to.</summary>
    /// <exception cref="NotSupportedException">There are more groups than code units.</exception>
    public static IRegexpAlphabet Create(List<IRegexpCharSet> sets)
    {
        var starts = FindStarts(sets);
        var groups = new int[starts.Length];
        var memberGroups = new int[starts.Length];
        var otherGroups = new int[starts.Length];
        var groupCount = 1;
        foreach (var set in sets)
        {
            if (!HasSupplementaryCharacters(set))
                continue;

            // Each group splits in two: the characters that the set holds, and the other ones
            memberGroups.AsSpan(0, groupCount).Fill(-1);
            otherGroups.AsSpan(0, groupCount).Fill(-1);
            var newGroupCount = 0;
            var membership = new Membership(set);
            for (var i = 0; i < starts.Length; i++)
            {
                ref var group = ref (membership.Contains(starts[i]) ? memberGroups : otherGroups)[groups[i]];
                if (group < 0)
                {
                    group = newGroupCount;
                    newGroupCount++;
                }

                groups[i] = group;
            }

            groupCount = newGroupCount;
            if (groupCount > MaxGroupCount)
                throw new NotSupportedException("The I-Regexp tells too many supplementary characters apart.");
        }

        var codeUnits = new List<int>[sets.Count];
        for (var i = 0; i < codeUnits.Length; i++)
        {
            codeUnits[i] = HasSupplementaryCharacters(sets[i]) ? FindCodeUnits(sets[i], starts, groups) : [];
        }

        return new IRegexpAlphabet(starts, groups, codeUnits);
    }

    // Most sets hold none: they do not split the groups
    private static bool HasSupplementaryCharacters(IRegexpCharSet set)
    {
        return set.IsNegated || set.Categories is not 0 || (set.Ranges.Count > 0 && set.Ranges[^1].High >= IRegexpTranslator.FirstSupplementary);
    }

    private static List<int> FindCodeUnits(IRegexpCharSet set, int[] starts, int[] groups)
    {
        var units = new List<int>();
        var membership = new Membership(set);

        // The groups are numbered in the order of their first character, so the first run of a group is the one that has
        // the next number
        var nextGroup = 0;
        for (var i = 0; i < starts.Length; i++)
        {
            var contains = membership.Contains(starts[i]);
            if (groups[i] != nextGroup)
                continue;

            nextGroup++;
            if (contains)
            {
                units.Add(IRegexpTranslator.FirstSurrogate + groups[i]);
            }
        }

        return units;
    }

    /// <summary>Writes a string in this alphabet.</summary>
    /// <param name="value">The string.</param>
    /// <param name="destination">Receives the result. It must be at least as long as <paramref name="value"/>.</param>
    /// <returns>The length of the result.</returns>
    public int Encode(ReadOnlySpan<char> value, Span<char> destination)
    {
        var length = 0;
        for (var i = 0; i < value.Length; i++)
        {
            var c = value[i];
            if (char.IsSurrogate(c))
            {
                if (char.IsHighSurrogate(c) && i + 1 < value.Length && char.IsLowSurrogate(value[i + 1]))
                {
                    c = GetCodeUnit(char.ConvertToUtf32(c, value[i + 1]));
                    i++;
                }
                else
                {
                    c = UnpairedSurrogate;
                }
            }

            destination[length] = c;
            length++;
        }

        return length;
    }

    private char GetCodeUnit(int scalar)
    {
        var index = Array.BinarySearch(_starts, scalar);
        return (char)(IRegexpTranslator.FirstSurrogate + _groups[index >= 0 ? index : ~index - 1]);
    }

    /// <summary>Finds the first character of each run of supplementary characters that no set tells apart.</summary>
    private static int[] FindStarts(List<IRegexpCharSet> sets)
    {
        var starts = new List<int> { IRegexpTranslator.FirstSupplementary };
        var usesCategories = false;
        foreach (var set in sets)
        {
            usesCategories |= set.Categories is not 0;
            foreach (var range in set.Ranges)
            {
                if (range.Low > IRegexpTranslator.FirstSupplementary)
                {
                    starts.Add(range.Low);
                }

                if (range.High is >= IRegexpTranslator.FirstSupplementary and < IRegexpTranslator.MaxScalarValue)
                {
                    starts.Add(range.High + 1);
                }
            }
        }

        if (usesCategories)
        {
            foreach (var run in CategoryRuns.Value)
            {
                starts.Add(run.Start);
            }
        }

        starts.Sort();
        var count = 1;
        for (var i = 1; i < starts.Count; i++)
        {
            if (starts[i] != starts[count - 1])
            {
                starts[count] = starts[i];
                count++;
            }
        }

        return [.. CollectionsMarshal.AsSpan(starts)[..count]];
    }

    private static CategoryRun[] FindCategoryRuns()
    {
        var runs = new List<CategoryRun>();
        for (var scalar = IRegexpTranslator.FirstSupplementary; scalar <= IRegexpTranslator.MaxScalarValue; scalar++)
        {
            var category = CharUnicodeInfo.GetUnicodeCategory(scalar);
            if (runs.Count is 0 || runs[^1].Category != category)
            {
                runs.Add(new CategoryRun(scalar, category));
            }
        }

        return [.. runs];
    }

    [StructLayout(LayoutKind.Auto)]
    private readonly record struct CategoryRun(int Start, UnicodeCategory Category);

    /// <summary>Tests whether a set holds supplementary characters, which must be given in increasing order.</summary>
    [StructLayout(LayoutKind.Auto)]
    private struct Membership(IRegexpCharSet set)
    {
        private readonly CategoryRun[] _runs = set.Categories is 0 ? [] : CategoryRuns.Value;
        private int _range;
        private int _run;

        public bool Contains(int scalar)
        {
            while (_range < set.Ranges.Count && set.Ranges[_range].High < scalar)
            {
                _range++;
            }

            var contains = _range < set.Ranges.Count && set.Ranges[_range].Low <= scalar;
            if (!contains && _runs.Length > 0)
            {
                while (_run + 1 < _runs.Length && _runs[_run + 1].Start <= scalar)
                {
                    _run++;
                }

                contains = (set.Categories & (1 << (int)_runs[_run].Category)) is not 0;
            }

            return contains != set.IsNegated;
        }
    }
}
