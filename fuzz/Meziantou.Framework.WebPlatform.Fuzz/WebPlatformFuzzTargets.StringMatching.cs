using System.Text;
using Meziantou.Framework.Fuzzing;
using Meziantou.Framework.WebPlatform.Css.Selectors;
using Meziantou.Framework.WebPlatform.Infra;

namespace Meziantou.Framework.WebPlatform.Fuzz;

/// <summary>
/// The targets of the comparisons of strings of the selectors, whose results are compared with the ones of simple
/// implementations: the substrings of <c>[attr*=value i]</c>, and the language ranges of <c>:lang()</c>.
/// </summary>
public static partial class WebPlatformFuzzTargets
{
    private const int MaxSubstringSearchLength = 2048;

    private static string[] SubstringSearchTokens => ["a", "A", "ab", "aB", "@", "`", "[", "{", "\u212A", "\u017F", "\0", "\n"];

    private static string[] LanguageRangeTokens => ["-", "--", "*", "*-", "-x-", "en", "EN", "-US", "-Latn", "-419", "abcdefgh", "abcdefghi", "\n"];

    /// <summary>The lines of the input are the parts of the text and of the value: a repeated string, then a string after it.</summary>
    [FuzzTarget("webplatform-substring-search", MaxLength = 256)]
    [FuzzSeedSource(nameof(GetSubstringSearchSeeds))]
    [FuzzDictionary(nameof(SubstringSearchTokens))]
    internal static void SubstringSearches(byte textCount, byte valueCount, string input)
    {
        var parts = input.Split('\n', 4);
        var text = Build(parts[0], textCount, parts.Length > 1 ? parts[1] : "");
        var value = Build(parts.Length > 2 ? parts[2] : "", valueCount, parts.Length > 3 ? parts[3] : "");
        FuzzAssert.Equal(text.Contains(value, StringComparison.Ordinal), SubstringSearch.Contains(text, value, ignoreAsciiCase: false), $"The search of {FuzzAssert.Format(value)} in {FuzzAssert.Format(text)}");
        FuzzAssert.Equal(Fold(text).Contains(Fold(value), StringComparison.Ordinal), SubstringSearch.Contains(text, value, ignoreAsciiCase: true), $"The case-insensitive search of {FuzzAssert.Format(value)} in {FuzzAssert.Format(text)}");

        // A part of the text is found
        var start = Math.Min(valueCount, text.Length);
        FuzzAssert.True(SubstringSearch.Contains(text, text.AsSpan(start, (text.Length - start + 1) / 2), ignoreAsciiCase: false), $"A part of {FuzzAssert.Format(text)} is not found");
        FuzzAssert.True(SubstringSearch.Contains(text, text.ToUpperInvariant().Length == text.Length ? Fold(text[start..]) : text[start..], ignoreAsciiCase: true), $"The end of {FuzzAssert.Format(text)} is not found");

        static string Build(string repeated, int count, string end)
        {
            var builder = new StringBuilder();
            for (var i = 0; i < count && builder.Length < MaxSubstringSearchLength; i++)
            {
                builder.Append(repeated);
            }

            return builder.Append(end).ToString();
        }

        static string Fold(string value) => string.Create(value.Length, value, static (span, value) =>
        {
            for (var i = 0; i < span.Length; i++)
            {
                span[i] = value[i] is >= 'A' and <= 'Z' ? (char)(value[i] + 0x20) : value[i];
            }
        });
    }

    /// <summary>The first line of the input is the range, the second one is the language.</summary>
    [FuzzTarget("webplatform-language-range", MaxLength = 256)]
    [FuzzSeedSource(nameof(GetLanguageRangeSeeds))]
    [FuzzDictionary(nameof(LanguageRangeTokens))]
    internal static void LanguageRanges(string input)
    {
        var parts = input.Split('\n', 2);
        var range = parts[0];
        var language = parts.Length > 1 ? parts[1] : "";
        FuzzAssert.Equal(Matches(language, range), HtmlElementStates.MatchesLanguageRange(language, range), $"The language {FuzzAssert.Format(language)} and the range {FuzzAssert.Format(range)}");

        // https://www.rfc-editor.org/rfc/rfc4647#section-3.3.2: the subtags of the range are read before their comparison
        static bool Matches(string language, string range)
        {
            if (range.Length == 0 || language.Length == 0)
                return range.Length == language.Length;

            var ranges = range.Split('-');
            var subtags = language.Split('-');
            if (subtags.Any(subtag => subtag.Length > 8) || (ranges[0] != "*" && !InfraAscii.EqualsIgnoreAsciiCase(ranges[0], subtags[0])))
                return false;

            var position = 1;
            foreach (var expected in ranges.Skip(1).Where(subtag => subtag != "*"))
            {
                while (position < subtags.Length && !InfraAscii.EqualsIgnoreAsciiCase(expected, subtags[position]))
                {
                    if (subtags[position].Length == 1)
                        return false;

                    position++;
                }

                if (position++ >= subtags.Length)
                    return false;
            }

            return true;
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetSubstringSearchSeeds()
    {
        (string Name, byte TextCount, byte ValueCount, string Input)[] inputs =
        [
            ("short", 1, 1, "Some text\n here\nTEXT\n"),
            ("empty-value", 1, 0, "abc\n\n\n"),
            ("periodic", 200, 100, "a\n\nA\nb"),
            ("periodic-found", 200, 100, "a\nb\nA\nB"),
            ("periodic-start", 200, 50, "ab\nc\nb\na"),
            ("long-value-at-the-end", 60, 20, "abc\nabcd\nABC\nABCD"),
            ("after-the-prefix", 40, 11, "abca\nabd\nabca\nabd"),
            ("not-ascii", 40, 20, "k\u212As\u017F\n@`\nK\u212AS\u017F\n"),
        ];
        return inputs.Select(input => FuzzSeed.FromText("substring-search-" + input.Name, [input.TextCount, input.ValueCount], input.Input));
    }

    private static IEnumerable<(string Name, byte[] Data)> GetLanguageRangeSeeds()
    {
        string[] inputs =
        [
            "en\nEN-us", "en-US\nen-Latn-US", "en-US\nen-x-US", "*-US\nen-US", "en-*-US\nen-US", "de-Latn-DE\nde-Latn-1996-DE-x", "en-\nen", "en--US\nen--US", "en-US\nen--US",
            "en-US\nen-ninechars-US", "*\n", "\n", "\nen", "*\nen", "en-*\nen",
        ];
        return inputs.Select((input, index) => FuzzSeed.FromText("language-range-" + index.ToString(System.Globalization.CultureInfo.InvariantCulture), input));
    }
}
