using System.Buffers;

namespace Meziantou.Framework.WebPlatform.Infra;

/// <summary>
/// Searches a string in another one in linear time, exactly or ASCII case-insensitively (the other characters are compared
/// exactly). The search of .NET compares the searched string at each position where its first and last characters match: with a
/// long periodic string, its time is the product of the two lengths. It only searches the short strings and the start of the
/// long ones, and the Knuth-Morris-Pratt algorithm continues the search of a long string.
/// </summary>
internal static class SubstringSearch
{
    /// <summary>The length of the strings that can be compared at each position of the text.</summary>
    internal const int MaxShortValueLength = 32;

    /// <summary>Whether the text contains the value.</summary>
    public static bool Contains(ReadOnlySpan<char> text, ReadOnlySpan<char> value, bool ignoreAsciiCase)
    {
        if (value.Length > text.Length)
            return false;

        if (value.Length <= MaxShortValueLength)
            return IndexOfShort(text, value, ignoreAsciiCase) >= 0;

        var start = IndexOfShort(text[..^(value.Length - MaxShortValueLength)], value[..MaxShortValueLength], ignoreAsciiCase);
        return start >= 0 && ContainsLong(text[start..], value, ignoreAsciiCase);
    }

    private static int IndexOfShort(ReadOnlySpan<char> text, ReadOnlySpan<char> value, bool ignoreAsciiCase)
    {
        if (!ignoreAsciiCase)
            return text.IndexOf(value);

        if (value.IsEmpty)
            return 0;

        var lower = InfraAscii.ToAsciiLower(value[0]);
        var upper = InfraAscii.ToAsciiUpper(value[0]);
        var position = 0;
        while (text.Length - position >= value.Length)
        {
            var found = text[position..^(value.Length - 1)].IndexOfAny(lower, upper);
            if (found < 0)
                return -1;

            position += found;
            if (InfraAscii.EqualsIgnoreAsciiCase(text.Slice(position + 1, value.Length - 1), value[1..]))
                return position;

            position++;
        }

        return -1;
    }

    private static bool ContainsLong(ReadOnlySpan<char> text, ReadOnlySpan<char> value, bool ignoreAsciiCase)
    {
        // borders[i]: the length of the longest proper prefix of value[..(i + 1)] that is also its suffix
        var borders = ArrayPool<int>.Shared.Rent(value.Length);
        try
        {
            borders[0] = 0;
            var matched = 0;
            for (var i = 1; i < value.Length; i++)
            {
                var c = Fold(value[i], ignoreAsciiCase);
                while (matched > 0 && Fold(value[matched], ignoreAsciiCase) != c)
                {
                    matched = borders[matched - 1];
                }

                if (Fold(value[matched], ignoreAsciiCase) == c)
                {
                    matched++;
                }

                borders[i] = matched;
            }

            matched = 0;
            foreach (var character in text)
            {
                var c = Fold(character, ignoreAsciiCase);
                while (matched > 0 && Fold(value[matched], ignoreAsciiCase) != c)
                {
                    matched = borders[matched - 1];
                }

                if (Fold(value[matched], ignoreAsciiCase) == c)
                {
                    matched++;
                    if (matched == value.Length)
                        return true;
                }
            }

            return false;
        }
        finally
        {
            ArrayPool<int>.Shared.Return(borders);
        }
    }

    private static char Fold(char c, bool ignoreAsciiCase) => ignoreAsciiCase ? InfraAscii.ToAsciiLower(c) : c;
}
