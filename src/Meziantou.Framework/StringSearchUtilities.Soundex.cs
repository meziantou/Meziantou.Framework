using System.Buffers;
using System.Diagnostics;

namespace Meziantou.Framework;

public static partial class StringSearchUtilities
{
    /// <summary>Compute the soundex of a string.</summary>
    /// <param name="s"> The string.</param>
    /// <param name="dic"> Dictionary containing value of characters.</param>
    /// <param name="replace"> List of replacement to do before computing the soundex.</param>
    /// <returns> The soundex.</returns>
    /// <exception cref="ArgumentException">Dictionary does not contain character a character of the string <paramref name="s" /></exception>
    public static string Soundex(string s, IReadOnlyDictionary<char, byte> dic, IReadOnlyDictionary<string, char>? replace = null)
    {
        ArgumentNullException.ThrowIfNull(s);
        ArgumentNullException.ThrowIfNull(dic);

        // Without replacements, the code is computed while reading the first word, so the word is not copied
        if (replace is null)
            return SoundexCore(s.TrimStart().ToUpperInvariant().RemoveDiacritics(), dic, firstWordLettersOnly: true);

        return SoundexCore(SoundexStringPrep(s, replace), dic, firstWordLettersOnly: false);
    }

    /// <param name="s">The upper-case text without diacritics, or the result of <see cref="SoundexStringPrep"/>.</param>
    /// <param name="dic">The values of the characters.</param>
    /// <param name="firstWordLettersOnly">Whether to stop at the first white space and to skip the characters that are not letters, as <see cref="SoundexStringPrep"/> does.</param>
    private static string SoundexCore(ReadOnlySpan<char> s, IReadOnlyDictionary<char, byte> dic, bool firstWordLettersOnly)
    {
        // A value is appended only while the code is shorter than 4 characters, and a byte has at most 3 digits, so the
        // code is at most 6 characters long (it is longer than 4 characters when the dictionary has values of 10 or more).
        Span<char> code = stackalloc char[6];
        var length = 0;
        var oldPos = true;
        byte oldCode = 0;
        foreach (var c in s)
        {
            if (firstWordLettersOnly)
            {
                if (char.IsWhiteSpace(c))
                    break;

                if (!char.IsLetter(c))
                    continue;
            }

            if (length is 0)
            {
                code[0] = c;
                length = 1;
                if (!dic.TryGetValue(c, out oldCode))
                {
                    oldCode = 0;
                }

                continue;
            }

            if (dic.TryGetValue(c, out var value))
            {
                if (value > 0 && (value != oldCode || !oldPos))
                {
                    // Formats the value as byte.ToString() does
                    var formatted = value.TryFormat(code[length..], out var charsWritten);
                    Debug.Assert(formatted);
                    length += charsWritten;
                    oldPos = true;
                }
            }
            else
            {
                oldPos = oldPos && (c == 'H' || c == 'W');
            }

            if (value > 0)
            {
                oldCode = value;
            }

            if (length >= 4)
                break;
        }

        if (length is 0)
            return "0000";

        // Soundex must be four character long
        if (length < 4)
        {
            code[length..4].Fill('0');
            length = 4;
        }

        return code[..length].ToString();
    }

    /// <summary>Compute an improved French soundex.</summary>
    /// <param name="s"> The string. </param>
    /// <returns> The soundex. </returns>
    public static string Soundex2(string s)
    {
        ArgumentNullException.ThrowIfNull(s);

        var text = s.TrimStart().ToUpperInvariant().RemoveDiacritics();
        var firstWordLength = text.IndexOf(' ', StringComparison.Ordinal);
        if (firstWordLength < 0)
        {
            firstWordLength = text.Length;
        }

        if (firstWordLength is 0)
            return "    ";

        if (firstWordLength is 1)
            return text[0] + "   ";

        const int StackAllocThreshold = 256;
        char[]? rentedBuffer = null;
        var buffer = firstWordLength <= StackAllocThreshold
            ? stackalloc char[StackAllocThreshold]
            : (rentedBuffer = ArrayPool<char>.Shared.Rent(firstWordLength));

        try
        {
            var word = buffer[..firstWordLength];
            text.AsSpan(0, firstWordLength).CopyTo(word);
            return Soundex2Core(word);
        }
        finally
        {
            if (rentedBuffer is not null)
            {
                ArrayPool<char>.Shared.Return(rentedBuffer);
            }
        }
    }

    // Each step writes the characters to keep at the beginning of the word, so the time is linear
    private static string Soundex2Core(Span<char> word)
    {
        word = ReplaceAll(word, "GUI", "KI");
        word = ReplaceAll(word, "GUE", "KE");
        word = ReplaceAll(word, "GA", "KA");
        word = ReplaceAll(word, "GO", "KO");
        word = ReplaceAll(word, "GU", "K");
        word = ReplaceAll(word, "CA", "KA");
        word = ReplaceAll(word, "CO", "KO");
        word = ReplaceAll(word, "CU", "KU");
        word.Replace('Q', 'K');
        word = ReplaceAll(word, "CC", "K");
        word = ReplaceAll(word, "CK", "K");

        // Replace E, I, O, U by A
        word[1..].ReplaceAny(Soundex2Vowels, 'A');

        ChangePrefix(word, "MAC", "MCC");
        ChangePrefix(word, "ASA", "AZA");
        ChangePrefix(word, "KN", "NN");
        ChangePrefix(word, "PF", "FF");
        ChangePrefix(word, "SCH", "SSS");
        ChangePrefix(word, "PH", "FF");

        // Remove H except if the previous letter is a C or an S
        word = RemoveUnlessAfter(word, 'H', "CS");

        // Remove Y except if the previous letter is an A
        word = RemoveUnlessAfter(word, 'Y', "A");

        // Remove the last character if it's an A or a T or a D or an S
        if (word is [.., 'A' or 'T' or 'D' or 'S'])
        {
            word = word[..^1];
        }

        // Remove all A except if the A is the first letter, and the repeated letters. The soundex must be four character long.
        Span<char> code = [' ', ' ', ' ', ' '];
        var length = 0;
        for (var i = 0; i < word.Length && length < code.Length; i++)
        {
            var c = word[i];
            if ((c == 'A' && i > 0) || (length > 0 && code[length - 1] == c))
                continue;

            code[length] = c;
            length++;
        }

        return code.ToString();
    }

    // The new value must not be longer than the old one
    private static Span<char> ReplaceAll(Span<char> word, string oldValue, string newValue)
    {
        var index = word.IndexOf(oldValue, StringComparison.Ordinal);
        if (index < 0)
            return word;

        var length = index;
        var remaining = word[index..];
        while (true)
        {
            newValue.CopyTo(word[length..]);
            length += newValue.Length;
            remaining = remaining[oldValue.Length..];

            index = remaining.IndexOf(oldValue, StringComparison.Ordinal);
            var unchanged = index < 0 ? remaining : remaining[..index];
            unchanged.CopyTo(word[length..]);
            length += unchanged.Length;
            if (index < 0)
                return word[..length];

            remaining = remaining[index..];
        }
    }

    private static Span<char> RemoveUnlessAfter(Span<char> word, char value, string previousValues)
    {
        if (word.IsEmpty)
            return word;

        // When the first letter is removed, the next one is always kept, even if it is the same
        var length = 0;
        var index = word[0] == value ? 1 : 0;
        if (index < word.Length)
        {
            word[length] = word[index];
            length++;
            index++;
        }

        for (; index < word.Length; index++)
        {
            if (word[index] == value && !previousValues.Contains(word[length - 1], StringComparison.Ordinal))
                continue;

            word[length] = word[index];
            length++;
        }

        return word[..length];
    }

    /// <summary>Compute English soundex.</summary>
    /// <param name="s"> The string. </param>
    /// <returns> The soundex. </returns>
    public static string SoundexEnglish(string s)
    {
        return Soundex(s, SoundexEnglishValues);
    }

    /// <summary>Compute French soundex.</summary>
    /// <param name="s"> The string. </param>
    /// <returns> The soundex. </returns>
    public static string SoundexFrench(string s)
    {
        return Soundex(s, SoundexFrenchValues);
    }

    private static readonly SearchValues<char> Soundex2Vowels = SearchValues.Create("EIOU");

    // Read-only: they are only passed to Soundex, which only reads them
    private static readonly Dictionary<char, byte> SoundexEnglishValues = new()
    {
        {'B', 1},
        {'F', 1},
        {'P', 1},
        {'V', 1},
        {'C', 2},
        {'G', 2},
        {'J', 2},
        {'K', 2},
        {'Q', 2},
        {'S', 2},
        {'X', 2},
        {'Z', 2},
        {'D', 3},
        {'T', 3},
        {'L', 4},
        {'M', 5},
        {'N', 5},
        {'R', 6},
    };

    private static readonly Dictionary<char, byte> SoundexFrenchValues = new()
    {
        {'B', 1},
        {'P', 1},
        {'C', 2},
        {'K', 2},
        {'Q', 2},
        {'D', 3},
        {'T', 3},
        {'L', 4},
        {'M', 5},
        {'N', 5},
        {'R', 6},
        {'G', 7},
        {'J', 7},
        {'S', 8},
        {'X', 8},
        {'Z', 8},
        {'F', 9},
        {'V', 9},
    };

    private static void ChangePrefix(Span<char> word, string prefix, string replace)
    {
        if (word.StartsWith(prefix, StringComparison.Ordinal))
        {
            replace.CopyTo(word);
        }
    }

    private static string SoundexStringPrep(string s, IReadOnlyDictionary<string, char>? replace = null)
    {

        // takes only the first word of the string.
        var sb = new StringBuilder();
        foreach (var t in s.TrimStart().ToUpperInvariant().RemoveDiacritics())
        {
            if (char.IsWhiteSpace(t))
                break; // Exit after the first space

            if (char.IsLetter(t))
            {
                sb.Append(t);
            }
        }

        // Return empty string if string is empty
        if (sb.Length is 0)
            return "";

        // Replace characters
        if (replace is not null)
        {
            foreach (var pair in replace)
            {
                sb = sb.Replace(pair.Key, pair.Value.ToString(CultureInfo.InvariantCulture));
            }
        }

        return sb.ToString();
    }
}
