using System.Runtime.CompilerServices;

namespace Meziantou.Framework.JavaScriptEngine;

/// <summary>
/// The searches of a string in another one (<c>indexOf</c>, <c>lastIndexOf</c>, <c>includes</c>, <c>replaceAll</c>,
/// <c>split</c>...). The vectorized search of .NET compares the whole searched string at each position where a part of it
/// matches: with a long periodic string, its time is the product of the two lengths. It searches the short strings, and the
/// start of the long ones; when comparing the rest of a long string at these positions costs more than reading the text,
/// the Two-Way algorithm (Crochemore and Perrin), whose time is linear, continues the search. A long search counts its work.
/// </summary>
internal static class StringSearch
{
    // The searches of .NET are called on strings, not on spans: they can be called once per match, and the comparison hooks
    // of the fuzzer copy a whole span operand (a string operand is truncated), which allocated gigabytes for a long input (#6698)

    // The number of positions searched between two checks of the limits of the script
    internal const int ChunkLength = 1 << 16;

    // The longest string for which the vectorized search is always used: comparing it is as cheap as finding where to compare it
    internal const int MaxShortValueLength = 64;

    // The length of the start of a long string that the vectorized search looks for
    private const int CandidateLength = 32;

    // The number of characters that can be compared at the positions of the start of a long string: a constant, and some
    // characters per position searched (comparing is about 10 times faster than a step of the Two-Way algorithm)
    private const long InitialCompareBudget = 1 << 14;
    private const long CompareBudgetPerPosition = 8;

    /// <summary>Gets the index of the first occurrence of <paramref name="value"/> that starts at or after <paramref name="start"/>, or -1.</summary>
    public static int IndexOf(string text, string value, int start) => start > text.Length ? -1 : IndexOf(text, start, text.Length, value);

    /// <summary>Gets the index in <paramref name="text"/> of the first occurrence of <paramref name="value"/> in the characters [start, end), or -1.</summary>
    public static int IndexOf(string text, int start, int end, string value)
    {
        if (value.Length > MaxShortValueLength)
            return IndexOfLong(text, start, end, value);

        while (true)
        {
            var maxCount = ChunkLength + value.Length - 1;
            if (end - start <= maxCount)
                return text.IndexOf(value, start, end - start, StringComparison.Ordinal);

            // Consecutive chunks overlap so that an occurrence across two chunks is found
            var index = text.IndexOf(value, start, maxCount, StringComparison.Ordinal);
            if (index >= 0)
                return index;

            start += ChunkLength;
            JsEngine.CountCurrentWork(ChunkLength);
        }
    }

    private static int IndexOfLong(string text, int start, int end, string value)
    {
        var candidate = value[..CandidateLength];
        var budget = InitialCompareBudget;
        var lastPosition = end - value.Length;
        var position = start;
        while (position <= lastPosition)
        {
            var count = Math.Min(lastPosition - position + 1, ChunkLength);
            var found = text.IndexOf(candidate, position, count + CandidateLength - 1, StringComparison.Ordinal) - position;
            if (found < 0)
            {
                position += count;
                budget += count * CompareBudgetPerPosition;
                JsEngine.CountCurrentWork(count);
                continue;
            }

            position += found;
            var common = text.AsSpan(position, value.Length).CommonPrefixLength(value);
            if (common == value.Length)
                return position;

            position++;
            budget += ((found + 1) * CompareBudgetPerPosition) - common;
            JsEngine.CountCurrentWork(found + common);
            if (budget < 0)
            {
                var index = TwoWay<Forward>(text.AsSpan(position, end - position), value);
                return index < 0 ? -1 : position + index;
            }
        }

        return -1;
    }

    /// <summary>Gets the index in <paramref name="text"/> of the last occurrence of <paramref name="value"/> in the characters [start, end), or -1.</summary>
    public static int LastIndexOf(string text, int start, int end, string value)
    {
        // The start of the value (the whole value when it is short) is searched from the last position
        var candidate = value.Length > MaxShortValueLength ? value[..CandidateLength] : value;
        var budget = InitialCompareBudget;
        var position = end - value.Length;
        while (position >= start)
        {
            // The positions (position - count, position]
            var count = Math.Min(position - start + 1, ChunkLength);
            var found = text.LastIndexOf(candidate, position + candidate.Length - 1, count + candidate.Length - 1, StringComparison.Ordinal);
            if (found < 0)
            {
                position -= count;
                budget += count * CompareBudgetPerPosition;
                JsEngine.CountCurrentWork(count);
                continue;
            }

            var skipped = position - found;
            position = found;
            if (candidate.Length == value.Length)
                return position;

            var common = text.AsSpan(position, value.Length).CommonPrefixLength(value);
            if (common == value.Length)
                return position;

            budget += ((skipped + 1) * CompareBudgetPerPosition) - common;
            JsEngine.CountCurrentWork(skipped + common);
            if (budget < 0)
            {
                // The occurrences that start before the position
                var length = position - 1 + value.Length - start;
                var index = length < value.Length ? -1 : TwoWay<Backward>(text.AsSpan(start, length), value);
                return index < 0 ? -1 : start + length - index - value.Length;
            }

            position--;
        }

        return -1;
    }

    /// <summary>The Two-Way algorithm on all the strings that can use it, for the tests: <see cref="IndexOf(string, int, int, string)"/> and <see cref="LastIndexOf"/> use it for the long periodic strings only.</summary>
    internal static int TwoWay(ReadOnlySpan<char> text, ReadOnlySpan<char> value, bool last)
    {
        if (!last)
            return TwoWay<Forward>(text, value);

        var index = TwoWay<Backward>(text, value);
        return index < 0 ? -1 : text.Length - index - value.Length;
    }

    /// <summary>Gets the index of the first occurrence of a non-empty value, in the direction (the index from the end for <see cref="Backward"/>), or -1.</summary>
    private static int TwoWay<TDirection>(ReadOnlySpan<char> text, ReadOnlySpan<char> value)
        where TDirection : struct, IDirection
    {
        var suffix = GetCriticalFactorization<TDirection>(value, out var period);
        var isPeriodic = true;
        for (var i = 0; i < suffix; i++)
        {
            if (TDirection.At(value, i) != TDirection.At(value, i + period))
            {
                isPeriodic = false;
                break;
            }
        }

        if (!isPeriodic)
        {
            // The period of the value is unknown, but it is longer than this
            period = Math.Max(suffix, value.Length - suffix) + 1;
        }

        // The length of the start of the value that is known to match at the position (after a shift by the period)
        var memory = 0;
        long work = 0;
        long position = 0;
        while (position <= text.Length - value.Length)
        {
            var offset = (int)position;
            var start = Math.Max(suffix, memory);
            var i = start;
            while (i < value.Length && TDirection.At(value, i) == TDirection.At(text, offset + i))
            {
                i++;
            }

            work += i - start + 1;
            if (i < value.Length)
            {
                position += i - suffix + 1;
                memory = 0;
            }
            else
            {
                i = suffix - 1;
                while (i >= memory && TDirection.At(value, i) == TDirection.At(text, offset + i))
                {
                    i--;
                }

                if (i < memory)
                    return offset;

                work += suffix - i;
                position += period;
                memory = isPeriodic ? value.Length - period : 0;
            }

            if (work >= ChunkLength)
            {
                JsEngine.CountCurrentWork(work);
                work = 0;
            }
        }

        return -1;
    }

    /// <summary>
    /// Splits the value at a position where its local period is its period (or a lower bound of it): the start of its longest
    /// maximal suffix, for the order of the characters or for the reverse order.
    /// </summary>
    private static int GetCriticalFactorization<TDirection>(ReadOnlySpan<char> value, out int period)
        where TDirection : struct, IDirection
    {
        var suffix = GetMaximalSuffix<TDirection>(value, reverseOrder: false, out period);
        var reverseSuffix = GetMaximalSuffix<TDirection>(value, reverseOrder: true, out var reversePeriod);
        if (reverseSuffix < suffix)
            return suffix;

        period = reversePeriod;
        return reverseSuffix;
    }

    private static int GetMaximalSuffix<TDirection>(ReadOnlySpan<char> value, bool reverseOrder, out int period)
        where TDirection : struct, IDirection
    {
        var suffix = -1;
        var candidate = 0;
        var offset = 1;
        var steps = 0;
        period = 1;
        while (candidate + offset < value.Length)
        {
            if (++steps == ChunkLength)
            {
                JsEngine.CountCurrentWork(steps);
                steps = 0;
            }

            var a = TDirection.At(value, candidate + offset);
            var b = TDirection.At(value, suffix + offset);
            if (a == b)
            {
                if (offset != period)
                {
                    offset++;
                }
                else
                {
                    candidate += period;
                    offset = 1;
                }
            }
            else if (a < b != reverseOrder)
            {
                candidate += offset;
                offset = 1;
                period = candidate - suffix;
            }
            else
            {
                suffix = candidate++;
                offset = 1;
                period = 1;
            }
        }

        return suffix + 1;
    }

    private interface IDirection
    {
        static abstract char At(ReadOnlySpan<char> value, int index);
    }

    private readonly struct Forward : IDirection
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static char At(ReadOnlySpan<char> value, int index) => value[index];
    }

    private readonly struct Backward : IDirection
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static char At(ReadOnlySpan<char> value, int index) => value[value.Length - 1 - index];
    }
}
