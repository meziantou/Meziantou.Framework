using System.Globalization;
using System.Text;
using Meziantou.Framework.Fuzzing;

namespace Meziantou.Framework.FrameworkFuzz;

/// <summary>
/// The Soundex of <see cref="StringSearchUtilities"/> agrees with a reference implementation (the original string-concatenation
/// algorithm), with and without replacements, and its code is made of a letter followed by digits.
/// </summary>
public static class FrameworkFuzzTargets
{
    private static readonly Dictionary<char, byte> EnglishValues = new()
    {
        ['B'] = 1, ['F'] = 1, ['P'] = 1, ['V'] = 1,
        ['C'] = 2, ['G'] = 2, ['J'] = 2, ['K'] = 2, ['Q'] = 2, ['S'] = 2, ['X'] = 2, ['Z'] = 2,
        ['D'] = 3, ['T'] = 3,
        ['L'] = 4,
        ['M'] = 5, ['N'] = 5,
        ['R'] = 6,
    };

    private static readonly Dictionary<char, byte> FrenchValues = new()
    {
        ['B'] = 1, ['P'] = 1,
        ['C'] = 2, ['K'] = 2, ['Q'] = 2,
        ['D'] = 3, ['T'] = 3,
        ['L'] = 4,
        ['M'] = 5, ['N'] = 5,
        ['R'] = 6,
        ['G'] = 7, ['J'] = 7,
        ['S'] = 8, ['X'] = 8, ['Z'] = 8,
        ['F'] = 9, ['V'] = 9,
    };

    // Values of several digits make codes longer than 4 characters, and a value of 0 is ignored
    private static readonly Dictionary<char, byte> SeveralDigitValues = new()
    {
        ['A'] = 10, ['B'] = 200, ['C'] = 5, ['D'] = 1, ['E'] = 0, ['F'] = 255, ['G'] = 100, ['1'] = 42,
    };

    private static readonly Dictionary<char, byte>[] Values = [EnglishValues, FrenchValues, SeveralDigitValues];

    // Replacement characters that are not letters, so the code can contain them
    private static readonly Dictionary<string, char> Replacements = new(StringComparer.Ordinal)
    {
        ["PH"] = 'F', ["SCH"] = 'S', ["C"] = 'K', ["EAU"] = '1', ["Z"] = ' ',
    };

    private const byte UseReplacements = 4;

    private static readonly byte[] SeedOptions = [0, 1, 2, UseReplacements, UseReplacements | 2];

    private static readonly string[] Examples =
    [
        "", "   ", "123", "!?-", " 12 Robert", "A", "1R2o3b4e5r6t", "Robert", "Rupert", "Rubin", "Ashcraft", "Tymczak", "Pfister", "Honeyman",
        "Lukasiewicz", "Lishsajwjous", "Engebrethson", " Lind, Van", "O'Brien", "McDonnell", "Swhgler", "Zitzmeinn", "Éa", "Çé", "Gérard",
        "François", "Michel", "Dacosta-Fernandes", "Bvdm", "Philippe", "Cacol", "ABCB", "ACB", "ACCB", "XDEF", "XDG", "XDCF", "DF", "Rousseau",
        "ﬁ", "ß", (char)0x130 + "stanbul", "a" + (char)0x301 + "b", "Z" + (char)0xA0 + "Robert", "Robert" + (char)0x2028 + "Smith", char.ConvertFromUtf32(0x1D400) + "BC",
        "B" + (char)0xD835, "B" + (char)0xDC00 + "C",
    ];

    private static readonly string[] Tokens =
    [
        "A", "B", "C", "D", "E", "F", "G", "H", "W", "L", "M", "N", "R", "S", "T", "Y", "1", " ", "\t", ((char)0xA0).ToString(), "-", "'", "PH", "SCH", "EAU", "é", "Ç", ((char)0x301).ToString(), "ß", "ﬁ", ((char)0x130).ToString(),
    ];

    public static IReadOnlyList<FuzzTarget> All { get; } =
    [
        new("framework-soundex", Soundex) { Seeds = GetSoundexSeeds, Dictionary = Tokens },
    ];

    /// <summary>
    /// The input is an option byte, then a text. The low bits of the option pick the values of the letters (English, French, values
    /// of several digits), and <see cref="UseReplacements"/> applies replacements before computing the code.
    /// </summary>
    private static void Soundex(ReadOnlySpan<byte> data)
    {
        var options = FuzzInput.ReadByte(ref data);
        var text = FuzzInput.ReadText(data);
        var values = FuzzInput.Pick(Values, (byte)(options & 3));
        var replace = (options & UseReplacements) != 0 ? Replacements : null;

        string expected;
        try
        {
            expected = ReferenceSoundex(text, values, replace);
        }
        catch (ArgumentException)
        {
            // The normalization rejects invalid UTF-16 (unpaired surrogates)
            try
            {
                _ = StringSearchUtilities.Soundex(text, values, replace);
            }
            catch (ArgumentException)
            {
                return;
            }

            FuzzAssert.Fail($"Soundex accepts a text that the reference implementation rejects: {FuzzAssert.Format(text)}");
            return;
        }

        var actual = StringSearchUtilities.Soundex(text, values, replace);
        FuzzAssert.True(expected == actual, $"Soundex({FuzzAssert.Format(text)}, options {options}) returns {FuzzAssert.Format(actual)}, expected {FuzzAssert.Format(expected)}");

        if (replace is null)
        {
            // Without replacements, the first word is read in place: an empty list of replacements copies it first
            var copied = StringSearchUtilities.Soundex(text, values, new Dictionary<string, char>(StringComparer.Ordinal));
            FuzzAssert.True(actual == copied, $"Soundex({FuzzAssert.Format(text)}) returns {FuzzAssert.Format(actual)} without replacements and {FuzzAssert.Format(copied)} with no replacements");

            if (ReferenceEquals(values, EnglishValues))
            {
                FuzzAssert.Equal(actual, StringSearchUtilities.SoundexEnglish(text), "SoundexEnglish disagrees with Soundex");
            }
            else if (ReferenceEquals(values, FrenchValues))
            {
                FuzzAssert.Equal(actual, StringSearchUtilities.SoundexFrench(text), "SoundexFrench disagrees with Soundex");
            }
        }

        // A value has at most 3 digits, and is only appended while the code is shorter than 4 characters
        var maxLength = ReferenceEquals(values, SeveralDigitValues) ? 6 : 4;
        FuzzAssert.True(actual.Length >= 4 && actual.Length <= maxLength, $"The code {FuzzAssert.Format(actual)} has an invalid length");
        if (actual != "0000")
        {
            FuzzAssert.True(replace is not null || char.IsLetter(actual[0]), $"The code {FuzzAssert.Format(actual)} does not start with a letter");
            FuzzAssert.True(actual.AsSpan(1).IndexOfAnyExceptInRange('0', '9') < 0, $"The code {FuzzAssert.Format(actual)} contains a character that is not a digit after the first one");
        }
    }

    /// <summary>The original implementation, which builds the code by concatenating strings.</summary>
    private static string ReferenceSoundex(string s, Dictionary<char, byte> dic, IReadOnlyDictionary<string, char>? replace)
    {
        s = ReferenceSoundexStringPrep(s, replace);
        if (s.Length is 0)
            return "0000";

        var sb = s[0].ToString(CultureInfo.InvariantCulture);

        var oldPos = true;
        if (!dic.TryGetValue(s[0], out var oldCode))
        {
            oldCode = 0;
        }

        var i = 1;
        while (sb.Length < 4 && i < s.Length)
        {
            if (dic.TryGetValue(s[i], out var value))
            {
                if (value > 0)
                {
                    if (value != oldCode)
                    {
                        sb += value;
                        oldPos = true;
                    }
                    else if (!oldPos)
                    {
                        sb += value;
                        oldPos = true;
                    }
                }
            }
            else
            {
                oldPos = oldPos && (s[i] == 'H' || s[i] == 'W');
            }

            if (value > 0)
            {
                oldCode = value;
            }

            i++;
        }

        while (sb.Length < 4)
        {
            sb += '0';
        }

        return sb;
    }

    private static string ReferenceSoundexStringPrep(string s, IReadOnlyDictionary<string, char>? replace)
    {
        var sb = new StringBuilder();
        foreach (var t in s.TrimStart().ToUpperInvariant().RemoveDiacritics())
        {
            if (char.IsWhiteSpace(t))
                break;

            if (char.IsLetter(t))
            {
                sb.Append(t);
            }
        }

        if (sb.Length is 0)
            return "";

        if (replace is not null)
        {
            foreach (var pair in replace)
            {
                sb = sb.Replace(pair.Key, pair.Value.ToString(CultureInfo.InvariantCulture));
            }
        }

        return sb.ToString();
    }

    private static IEnumerable<FuzzSeed> GetSoundexSeeds()
    {
        for (var index = 0; index < Examples.Length; index++)
        {
            foreach (var options in SeedOptions)
            {
                yield return FuzzSeed.FromText(string.Create(CultureInfo.InvariantCulture, $"example-{index}-options-{options}"), [options], Examples[index]);
            }
        }
    }
}
