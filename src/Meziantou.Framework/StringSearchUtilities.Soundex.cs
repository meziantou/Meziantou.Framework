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

        var sb = new StringBuilder();
        foreach (var t in s.TrimStart().ToUpperInvariant().RemoveDiacritics())
        {
            if (t != ' ')
            {
                sb.Append(t);
            }
            else
            {
                break;
            }
        }

        if (sb.Length is 0)
        {
            return "    ";
        }

        if (sb.Length is 1)
        {
            sb.Append("   ");
            return sb.ToString();
        }

        sb = sb.Replace("GUI", "KI");
        sb = sb.Replace("GUE", "KE");
        sb = sb.Replace("GA", "KA");
        sb = sb.Replace("GO", "KO");
        sb = sb.Replace("GU", "K");
        sb = sb.Replace("CA", "KA");
        sb = sb.Replace("CO", "KO");
        sb = sb.Replace("CU", "KU");
        sb = sb.Replace("Q", "K");
        sb = sb.Replace("CC", "K");
        sb = sb.Replace("CK", "K");

        // Replace E, I, O, U by A
        for (var i = 1; i < sb.Length; i++)
        {
            switch (sb[i])
            {
                case 'E':
                case 'I':
                case 'O':
                case 'U':
                    sb[i] = 'A';
                    break;
            }
        }

        ChangePrefix(sb, "MAC", "MCC");
        ChangePrefix(sb, "ASA", "AZA");
        ChangePrefix(sb, "KN", "NN");
        ChangePrefix(sb, "PF", "FF");
        ChangePrefix(sb, "SCH", "SSS");
        ChangePrefix(sb, "PH", "FF");

        // Remove H except if the previous letter is a C or an S
        var cs = false;
        for (var i = 0; i < sb.Length; i++)
        {
            if (sb[i] == 'H' && !cs)
            {
                sb = sb.Remove(i, 1);
                i = i is 0 ? 0 : i - 1;
            }

            if (sb.Length > i)
            {
                cs = "CS".Contains(sb[i], StringComparison.Ordinal);
            }
        }

        // Remove Y except if the previous letter is an A
        var a = false;
        for (var i = 0; i < sb.Length; i++)
        {
            if (sb[i] == 'Y' && !a)
            {
                sb = sb.Remove(i, 1);
                i = i is 0 ? 0 : i - 1;
            }

            if (sb.Length > i)
            {
                a = sb[i] == 'A';
            }
        }

        // Remove the last character if it's an A or a T or a D or an S
        if (sb.Length > 0 && "ATDS".Contains(sb[^1], StringComparison.Ordinal))
        {
            sb = sb.Remove(sb.Length - 1, 1);
        }

        // Remove all A except if the A is the first letter
        for (var i = 1; i < sb.Length; i++)
        {
            if (sb[i] == 'A')
            {
                sb = sb.Remove(i, 1);
                i--;
            }
        }

        // Remove substring composed of repeated letters
        for (var i = 0; i < sb.Length - 1; i++)
        {
            if (sb[i] == sb[i + 1])
            {
                sb = sb.Remove(i, 1);
                i--;
            }
        }

        // The soundex must be four character long.
        while (sb.Length < 4)
        {
            sb.Append(' ');
        }

        return sb.ToString(0, 4);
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

    private static void ChangePrefix(StringBuilder sb, string prefix, string replace)
    {
        if (sb.StartsWith(prefix))
        {
            sb.Replace(prefix, replace, 0, prefix.Length);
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
