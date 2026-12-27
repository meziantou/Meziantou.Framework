using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Meziantou.Framework.Fuzzing;

namespace Meziantou.Framework.FrameworkFuzz;

/// <summary>The methods that read a text agree with reference implementations, and with the properties their documentation gives.</summary>
public static class StringFuzzTargets
{
    // Separates the two words of an input
    private const byte WordSeparator = 0x1F;

    private static readonly int[] MaxDistances = [0, 1, 2, 3, 8, 31, 63, 64, 65, 127, 200, int.MaxValue];

    private static readonly string[] Words =
    [
        "", "a", "test", "Test", "chien", "chienne", "Cat", "Kart", "kitten", "sitting", "élan", "elan", "😀abc", "😀axc",
        "\uD83D", "a\uDE00b", "日本語", "\u0100\u0161",
    ];

    private static readonly string[] Soundex2Examples =
    [
        "", " ", "  A", "asamian", "knight", "mickael", "phonetic", "schmit", "bourgeois", "Guillaume", "Gueule", "Gagarine", "Quack", "Accent",
        "macdonald", "Hhhhh", "chshh", "ayyay", "Yyyy", "ATDS", "aaaaaaaa", "ccccck", "CCK", "SCHACH", "PFennig", "Écho", "e\u0301\u0301", "MACMAC",
        "ascii text", "caca\u00A0gogo", "\uD83D\uDE00abc", "abc\uD83D", "abc\uFFFEé",
    ];

    private static readonly string[] MetaphoneExamples =
    [
        "Thumb", "Thompson", "Michael", "Smith", "Smyth", "Knuth", "Gnome", "Wrack", "Xavier", "Aeon", "Schmidt", "Church", "Judge", "Lamb", "Queue", "phone", "Which", "éà",
    ];

    private static readonly string[] DiacriticsExamples =
    [
        "été", "aé", "e\u0301a\u0300", "Ångström", "ﬁn", "각", "\u1112\u1161\u11AB", "\u0301", "a\u0301\u0327", "é\uD83D", "\uDE00é", "é\uFFFEé", "\U0001D167", "a\U0001E8D0b", "ở", "\u0BC6\u0BBE", "\u0344",
        "a" + string.Concat(Enumerable.Repeat("\u0301\u0327", 60)) + "b", "e" + string.Concat(Enumerable.Repeat("\u0344\u0323\u0F73\u09BE", 40)),
    ];

    private static readonly string[] Tokens =
    [
        "GUI", "GUE", "GA", "GO", "GU", "CA", "CO", "CU", "Q", "CC", "CK", "MAC", "ASA", "KN", "PF", "SCH", "PH", "H", "Y", "TH", "TCH", "SH", "GH", "DGE", "MB", "WR", "X",
        "é", "\u0301", "\u0327", "\uFFFE", "\uD83D", "\uDE00", "\U0001D167", "각", " ",
    ];

    private static readonly string[] MarkTokens =
    [
        "\u0301", "\u0327", "\u0323", "\u0334", "\u0345", "\u0344", "\u0F73", "\u0F75", "\u0F81", "\u05B0", "\u064B", "\u3099", "\u20DD", "\u09C7", "\u09BE", "\u1161", "\u0378", "\U0001D165", "\U0001E8D0", "\U0001E944", "\u1EBF",
    ];

    private static readonly string[] LineTokens = ["\r", "\n", "\r\n", "\u0085", "\u2028", "\u2029", "\v", "\f", "a"];

    private static readonly Regex[] Regexes =
    [
        CreateRegex("[0-9]+"), CreateRegex("[0-9]+", RegexOptions.RightToLeft), CreateRegex(""), CreateRegex("", RegexOptions.RightToLeft), CreateRegex(@"\b"),
        CreateRegex("(?<name>a|b)(c)?"), CreateRegex("(?<=a)b*", RegexOptions.RightToLeft), CreateRegex("^", RegexOptions.Multiline), CreateRegex(@"\Ga"), CreateRegex("(?<=(a))|$"),
    ];

    private static readonly string[] RegexTokens = ["a", "b", "c", "ac", "12", "\n", " ", "é"];

    /// <summary>The input is the index of the maximum distance, then two words with a separator between them.</summary>
    [FuzzTarget("framework-levenshtein", MaxLength = 1024)]
    [FuzzSeedSource(nameof(GetLevenshteinSeeds))]
    [FuzzDictionary(nameof(Words))]
    internal static void Levenshtein(ReadOnlySpan<byte> data)
    {
        var maxDistance = FuzzReader.Pick(MaxDistances, FuzzReader.ReadByte(ref data));
        var word1 = FuzzText.Decode(FuzzReader.ReadUntil(ref data, WordSeparator));
        var word2 = FuzzText.Decode(data);

        var expected = ReferenceLevenshtein(word1, word2);
        AssertDistance(expected, StringSearchUtilities.Levenshtein(word1, word2), maxDistance: null);
        AssertDistance(expected, StringSearchUtilities.Levenshtein(word2, word1), maxDistance: null);

        // Around the exact distance, then the one of the input
        foreach (var max in new[] { Math.Max(0, expected - 1), expected, maxDistance })
        {
            var expectedWithLimit = expected > max ? max + 1 : expected;
            AssertDistance(expectedWithLimit, StringSearchUtilities.Levenshtein(word1, word2, max), max);
            AssertDistance(expectedWithLimit, StringSearchUtilities.Levenshtein(word2, word1, max), max);
        }

        void AssertDistance(int expectedDistance, int actual, int? maxDistance)
        {
            FuzzAssert.True(expectedDistance == actual, $"The distance between {FuzzAssert.Format(word1)} and {FuzzAssert.Format(word2)} with a maximum of {maxDistance} is {actual}, expected {expectedDistance}");
        }
    }

    [FuzzTarget("framework-soundex2")]
    [FuzzSeedSource(nameof(GetSoundex2Seeds))]
    [FuzzDictionary(nameof(Tokens))]
    internal static void Soundex2(string text)
    {
        var actual = StringSearchUtilities.Soundex2(text);
        FuzzAssert.Equal(ReferenceSoundex2(text), actual, "Soundex2 disagrees with the reference implementation");
        FuzzAssert.Equal(4, actual.Length, "The code has an invalid length");
    }

    [FuzzTarget("framework-metaphone")]
    [FuzzSeedSource(nameof(GetMetaphoneSeeds))]
    [FuzzDictionary(nameof(Tokens))]
    internal static void Metaphone(string text)
    {
        var actual = StringSearchUtilities.Metaphone(text);
        FuzzAssert.Equal(actual, StringSearchUtilities.Metaphone(text.ToUpperInvariant()), "The code depends on the case");

        // X gives 2 characters
        FuzzAssert.True(actual.Length <= text.Length * 2, $"The code {FuzzAssert.Format(actual)} is longer than expected");
    }

    [FuzzTarget("framework-remove-diacritics")]
    [FuzzSeedSource(nameof(GetDiacriticsSeeds))]
    [FuzzDictionary(nameof(Tokens))]
    internal static void RemoveDiacritics(string text)
    {
        var actual = text.RemoveDiacritics();

        // In invariant globalization mode, string.Normalize does not decompose the characters, and the library uses its own table
        if ("\u00E9".Normalize(NormalizationForm.FormD).Length is 2)
        {
            FuzzAssert.Equal(ReferenceRemoveDiacritics(text), actual, "RemoveDiacritics disagrees with the reference implementation");
        }

        // Two unpaired surrogates are kept, and can become a pair when the marks between them are removed. This pair can be a mark.
        if (!IsWellFormed(text))
            return;

        foreach (var rune in actual.EnumerateRunes())
        {
            FuzzAssert.True(Rune.GetUnicodeCategory(rune) is not UnicodeCategory.NonSpacingMark, $"{FuzzAssert.Format(actual)} has a non-spacing mark");
        }
    }

    /// <summary>The input is a number of repetitions, then the text to repeat between two characters that compose with a mark.</summary>
    [FuzzTarget("framework-linear-normalization")]
    [FuzzSeedSource(nameof(GetDiacriticsSeeds))]
    [FuzzDictionary(nameof(MarkTokens))]
    internal static void Normalize(byte count, string text)
    {
        // The noncharacters and the unpaired surrogates throw, as with string.Normalize
        if (!IsWellFormed(text) || text.Contains('\uFFFE', StringComparison.Ordinal))
            return;

        // The reference takes quadratic time
        const int MaximumLength = 4096;
        text = "e" + string.Concat(Enumerable.Repeat(text, Math.Min(count, MaximumLength / Math.Max(text.Length, 1)))) + "\u00E9" + text;
        foreach (var form in new[] { NormalizationForm.FormC, NormalizationForm.FormD, NormalizationForm.FormKC, NormalizationForm.FormKD })
        {
            FuzzAssert.Equal(FuzzText.Escape(text.Normalize(form)), FuzzText.Escape(LinearNormalization.Normalize(text, form)), $"{form} is not the one of the runtime");
        }
    }

    private static bool IsWellFormed(string text)
    {
        for (var i = 0; i < text.Length; i++)
        {
            if (!char.IsSurrogate(text[i]))
                continue;

            if (i + 1 == text.Length || !char.IsSurrogatePair(text[i], text[i + 1]))
                return false;

            i++;
        }

        return true;
    }

    /// <summary>The input is the mode, then the text.</summary>
    [FuzzTarget("framework-split-lines")]
    [FuzzSeedSource(nameof(GetSplitLinesSeeds))]
    [FuzzDictionary(nameof(LineTokens))]
    internal static void SplitLines(byte options, string text)
    {
        var mode = (LineBreakMode)(options % 3);
        var separators = mode switch
        {
            LineBreakMode.Standard => "\r\n",
            LineBreakMode.Unicode => "\r\n\u0085\u2028\u2029",
            _ => "\r\n\u0085\u2028\u2029\v\f",
        };

        var position = 0;
        foreach (var (line, separator) in text.SplitLines(mode))
        {
            FuzzAssert.True(line.IndexOfAny(separators) < 0, $"The line {FuzzAssert.Format(line.ToString())} has a line break");
            FuzzAssert.True(text.AsSpan(position).StartsWith(line, StringComparison.Ordinal), $"The line {FuzzAssert.Format(line.ToString())} is not in the text at the position {position}");
            position += line.Length;

            FuzzAssert.True(text.AsSpan(position).StartsWith(separator, StringComparison.Ordinal), $"The separator {FuzzAssert.Format(separator.ToString())} is not in the text at the position {position}");
            FuzzAssert.True(separator is "\r\n" || (separator.Length is 1 && separators.Contains(separator[0], StringComparison.Ordinal)) || (separator.IsEmpty && position == text.Length), $"The separator {FuzzAssert.Format(separator.ToString())} is not valid");
            position += separator.Length;
            FuzzAssert.False(separator is "\r" && position < text.Length && text[position] == '\n', $"A line break is split at the position {position}");
        }

        FuzzAssert.Equal(text.Length, position, "The lines and the separators are not the whole text");
    }

    /// <summary>The input is the index of the regex, the maximum number of replacements, the start position, then the text.</summary>
    [FuzzTarget("framework-regex-replace-async", MaxLength = 1024)]
    [FuzzSeedSource(nameof(GetRegexSeeds))]
    [FuzzDictionary(nameof(RegexTokens))]
    internal static void RegexReplaceAsync(byte regexIndex, byte count, byte start, string text)
    {
        var regex = FuzzReader.Pick(Regexes, regexIndex);
        var maxCount = count - 1;
        var startAt = start % (text.Length + 1);

        // The replacement function runs in the order of the matches, so its result depends on the number of calls
        var expectedCalls = 0;
        var expected = regex.Replace(text, match => Evaluate(match, ref expectedCalls), maxCount, startAt);

        var actualCalls = 0;
        var actual = regex.ReplaceAsync(text, match => Task.FromResult(Evaluate(match, ref actualCalls)), maxCount, startAt).GetAwaiter().GetResult();
        FuzzAssert.True(expected == actual, $"ReplaceAsync({regex}, count {maxCount}, startat {startAt}, {FuzzAssert.Format(text)}) returns {FuzzAssert.Format(actual)}, expected {FuzzAssert.Format(expected)}");
        FuzzAssert.Equal(expectedCalls, actualCalls, "The number of replacements is not the same");

        expectedCalls = 0;
        actualCalls = 0;
        expected = regex.Replace(text, match => Evaluate(match, ref expectedCalls));
        actual = regex.ReplaceAsync(text, match => Task.FromResult(Evaluate(match, ref actualCalls))).GetAwaiter().GetResult();
        FuzzAssert.True(expected == actual, $"ReplaceAsync({regex}, {FuzzAssert.Format(text)}) returns {FuzzAssert.Format(actual)}, expected {FuzzAssert.Format(expected)}");

        static string Evaluate(Match match, ref int calls)
        {
            calls++;
            return string.Create(CultureInfo.InvariantCulture, $"<{calls}:{match.Index}:{match.Value}:{match.Groups[1].Value}>");
        }
    }

    private static Regex CreateRegex(string pattern, RegexOptions options = RegexOptions.None) => new(pattern, options | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(10));

    private static int ReferenceLevenshtein(string word1, string word2)
    {
        var row = new int[word2.Length + 1];
        for (var i = 0; i < row.Length; i++)
        {
            row[i] = i;
        }

        for (var i = 1; i <= word1.Length; i++)
        {
            var diagonal = row[0];
            row[0] = i;
            for (var j = 1; j <= word2.Length; j++)
            {
                var value = Math.Min(Math.Min(row[j], row[j - 1]) + 1, diagonal + (word1[i - 1] == word2[j - 1] ? 0 : 1));
                diagonal = row[j];
                row[j] = value;
            }
        }

        return row[^1];
    }

    /// <summary>Normalizes the text by parts: string.Normalize rejects the unpaired surrogates and U+FFFE.</summary>
    private static string ReferenceRemoveDiacritics(string text)
    {
        var result = new StringBuilder();
        var part = new StringBuilder();
        for (var i = 0; i < text.Length; i++)
        {
            if (char.IsHighSurrogate(text[i]) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1]))
            {
                part.Append(text, i, 2);
                i++;
            }
            else if (char.IsSurrogate(text[i]) || text[i] == '\uFFFE')
            {
                AppendPart();
                result.Append(text[i]);
            }
            else
            {
                part.Append(text[i]);
            }
        }

        AppendPart();
        return result.ToString();

        void AppendPart()
        {
            var withoutMarks = new StringBuilder();
            foreach (var rune in part.ToString().Normalize(NormalizationForm.FormD).EnumerateRunes())
            {
                if (Rune.GetUnicodeCategory(rune) is not UnicodeCategory.NonSpacingMark)
                {
                    withoutMarks.Append(rune);
                }
            }

            result.Append(withoutMarks.ToString().Normalize(NormalizationForm.FormC));
            part.Clear();
        }
    }

    /// <summary>The original implementation, which edits a string builder and is quadratic.</summary>
    private static string ReferenceSoundex2(string s)
    {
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

        static void ChangePrefix(StringBuilder sb, string prefix, string replace)
        {
            if (sb.Length < prefix.Length)
                return;

            for (var i = 0; i < prefix.Length; i++)
            {
                if (sb[i] != prefix[i])
                    return;
            }

            sb.Remove(0, prefix.Length);
            sb.Insert(0, replace);
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetLevenshteinSeeds()
    {
        for (var i = 0; i < Words.Length; i++)
        {
            yield return CreateSeed($"words-{i}", (byte)i, Words[i], Words[(i + 1) % Words.Length]);
        }

        // The words longer than 64 characters use several blocks
        foreach (var length in new[] { 63, 64, 65, 127, 128, 129, 200 })
        {
            for (byte maxDistance = 0; maxDistance < MaxDistances.Length; maxDistance += 3)
            {
                yield return CreateSeed($"different-{length}-{maxDistance}", maxDistance, new string('a', length) + "x", "y" + new string('b', length));
                yield return CreateSeed($"similar-{length}-{maxDistance}", maxDistance, CreateWord(length), CreateWord(length + 3).Replace("bc", "é", StringComparison.Ordinal));
            }
        }

        static (string Name, byte[] Data) CreateSeed(FormattableString name, byte maxDistance, string word1, string word2)
        {
            return (name.ToString(CultureInfo.InvariantCulture), [maxDistance, .. FuzzText.Encode(word1), WordSeparator, .. FuzzText.Encode(word2)]);
        }

        static string CreateWord(int length)
        {
            var word = new StringBuilder();
            for (var i = 0; i < length; i++)
            {
                word.Append((char)('a' + (i * i % 26)));
            }

            return word.ToString();
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetSoundex2Seeds() => GetSeeds(Soundex2Examples);
    private static IEnumerable<(string Name, byte[] Data)> GetMetaphoneSeeds() => GetSeeds(MetaphoneExamples);
    private static IEnumerable<(string Name, byte[] Data)> GetDiacriticsSeeds() => GetSeeds(DiacriticsExamples);

    private static IEnumerable<(string Name, byte[] Data)> GetSeeds(string[] examples)
    {
        for (var i = 0; i < examples.Length; i++)
        {
            yield return FuzzSeed.FromText(string.Create(CultureInfo.InvariantCulture, $"example-{i}"), examples[i]);
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetSplitLinesSeeds()
    {
        string[] examples = ["", "a", "a\nb", "a\r\nb\r\n", "\r\r\n\n", "a\u2028b\u2029c\u0085d", "a\vb\fc", "\r"];
        for (byte mode = 0; mode < 3; mode++)
        {
            for (var i = 0; i < examples.Length; i++)
            {
                yield return FuzzSeed.FromText(string.Create(CultureInfo.InvariantCulture, $"mode-{mode}-example-{i}"), [mode], examples[i]);
            }
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetRegexSeeds()
    {
        for (byte i = 0; i < Regexes.Length; i++)
        {
            yield return FuzzSeed.FromText(string.Create(CultureInfo.InvariantCulture, $"all-{i}"), [i, 0, 0], "a1b22 ac\nabc333");
            yield return FuzzSeed.FromText(string.Create(CultureInfo.InvariantCulture, $"two-from-the-middle-{i}"), [i, 3, 7], "a1b22 ac\nabc333");
        }
    }
}
