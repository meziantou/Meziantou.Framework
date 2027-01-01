using System.Globalization;
using System.Text;
using Meziantou.Framework.Fuzzing;
using Meziantou.Framework.WebPlatform.Unicode;

namespace Meziantou.Framework.WebPlatform.Fuzz;

/// <summary>
/// The target of the line break opportunities of CSS Text (https://drafts.csswg.org/css-text-4/#line-breaking): the input is
/// decoded to the values of the properties and a text made of the characters that the tailorings look at.
/// </summary>
public static partial class WebPlatformFuzzTargets
{
    /// <summary>
    /// The characters of the text: Latin letters, digits, spaces, punctuation, the characters that control the breaks, ideographs,
    /// kana, a Thai word, and the Hangul characters of each line breaking class (H2, H3, JL, JV, JT and ID). The quotation marks
    /// are not in it: their rules also look at the East_Asian_Width, which <c>word-break: keep-hangul</c> does not change.
    /// </summary>
    private const string LineBreakingAlphabet = "aA1 \n\t-/!(),.%$\u00A0\u00AD\u200B\u200D\u2060\u0301\u2010\u3000\u3001\u3002\u300C\u300D\u30FC\u3005\u65E5\u672C\u3042\u30A2\u3041\u0E44\u0E17\u0E22\uAC00\uD55C\uAD6D\u1112\u1161\u11AB\uA960\uD7B0\uD7CB\u3131\u314F\u3200\u3260\uFFA1\uFFC2";

    private static string[] LineBreakingTokens => [.. new[] { "\uD55C\uAD6D", "\u1112\u1161\u11AB", "\uAD6D\u65E5", "\u65E5\uAD6D", "\uD55C/\uAD6D", "\u0E44\u0E17\u0E22", "aAaA", "aaaa\u0301", "-aaaa-", "1aaaa1" }.Select(EncodeLineBreakingText)];

    /// <summary>
    /// Checks the opportunities of a text: the same ones with a breaker that is reused, none at the start of the text, more
    /// opportunities with <c>normal</c> than with <c>keep-hangul</c>, whose opportunities are the ones of <c>normal</c> when a
    /// Latin letter replaces each Hangul character.
    /// </summary>
    [FuzzTarget("webplatform-line-breaking")]
    [FuzzSeedSource(nameof(GetLineBreakingSeeds))]
    [FuzzDictionary(nameof(LineBreakingTokens))]
    public static void LineBreaking(ReadOnlySpan<byte> data)
    {
        if (data.Length < 3)
            return;

        var flags = data[2];
        var options = new LineBreakOptions
        {
            WordBreak = (WordBreakMode)(data[0] % Enum.GetValues<WordBreakMode>().Length),
            Strictness = (LineBreakStrictness)(data[1] % Enum.GetValues<LineBreakStrictness>().Length),
            OverflowWrap = (OverflowWrapMode)((flags & 3) % Enum.GetValues<OverflowWrapMode>().Length),
            Hyphens = (flags & 4) != 0 ? HyphensMode.None : HyphensMode.Manual,
            BreakSpaces = (flags & 8) != 0,
            IsChineseOrJapanese = (flags & 48) != 0,
            IsJapanese = (flags & 32) != 0,
        };

        var builder = new StringBuilder();
        foreach (var value in data[3..Math.Min(data.Length, 515)])
        {
            builder.Append(LineBreakingAlphabet[value % LineBreakingAlphabet.Length]);
        }

        var text = builder.ToString();
        var opportunities = LineBreaker.GetOpportunities(text, options);
        if (text.Length > 0)
        {
            FuzzAssert.Equal(LineBreakOpportunity.None, opportunities[0], "the opportunity at the start of the text");
        }

        var breaker = new LineBreaker();
        var again = new LineBreakOpportunity[text.Length];
        breaker.FindOpportunities(text + "\uD55C a", options with { WordBreak = WordBreakMode.Normal }, new LineBreakOpportunity[text.Length + 3]);
        breaker.FindOpportunities(text, options, again);
        FuzzAssert.True(opportunities.AsSpan().SequenceEqual(again), "the opportunities do not depend on the previous text of the breaker");

        // The emergency opportunities and line-break: anywhere follow the grapheme clusters, which keep-hangul does not change
        // The runs of letters are only skipped inside a range of options: the result is the same with a range for each character
        var ranges = new LineBreakOptionsRun[Math.Max(1, text.Length)];
        for (var i = 0; i < ranges.Length; i++)
        {
            ranges[i] = new LineBreakOptionsRun(i, options);
        }

        breaker.FindOpportunities(text, ranges, again);
        FuzzAssert.True(opportunities.AsSpan().SequenceEqual(again), "the opportunities do not depend on the ranges of the options");

        var wrapOptions = options with { OverflowWrap = OverflowWrapMode.Normal, Strictness = options.Strictness == LineBreakStrictness.Anywhere ? LineBreakStrictness.Normal : options.Strictness };
        var normal = LineBreaker.GetOpportunities(text, wrapOptions with { WordBreak = WordBreakMode.Normal });
        var keepHangul = LineBreaker.GetOpportunities(text, wrapOptions with { WordBreak = WordBreakMode.KeepHangul });
        var latin = string.Concat(text.Select(c => CharacterProperties.IsHangul(c) ? 'A' : c));
        FuzzAssert.True(keepHangul.AsSpan().SequenceEqual(LineBreaker.GetOpportunities(latin, wrapOptions with { WordBreak = WordBreakMode.Normal })), "the Hangul characters are processed as Latin letters with keep-hangul");
        for (var i = 0; i < text.Length; i++)
        {
            FuzzAssert.True(keepHangul[i] == normal[i] || keepHangul[i] == LineBreakOpportunity.None, "keep-hangul only removes opportunities");
        }
    }

    /// <summary>The seeds: the texts of the unit tests with each value of <c>word-break</c>.</summary>
    private static IEnumerable<(string Name, byte[] Data)> GetLineBreakingSeeds()
    {
        string[] texts =
        [
            "\uD55C\uAD6D\uAC00 \uD55C\uAD6D",
            "\u1112\u1161\u11AB\u1112\u1161\u11AB",
            "\uA960\uAC00\uD7B0\uD7CB\u3131\u314F\u3200\u3260\uFFA1\uFFC2",
            "\uD55C\uAD6D\u65E5\u672C\u3042\uAD6D",
            "\uD55C/\uAD6D!\uAC00(\uAC00)1%",
            "\u65E5\u672C\u3002\u300C\u30A2\u30FC\u300D\u3005",
            "a1/A\u00ADa \u0E44\u0E17\u0E22\u200B\u65E5",
            "aaaa aAaA-aaaa\u0301aaa 1aaaa1/aaaa\u00ADaaaa\u65E5aaaa(aaaa)",
        ];

        foreach (var mode in Enum.GetValues<WordBreakMode>())
        {
            for (var i = 0; i < texts.Length; i++)
            {
                byte[] data = [(byte)mode, (byte)(i % 4), (byte)(i * 9), .. EncodeLineBreakingText(texts[i]).Select(c => (byte)c)];
                yield return ("line-breaking-" + mode + "-" + i.ToString(CultureInfo.InvariantCulture), data);
            }
        }
    }

    /// <summary>Encodes a text as the input of the target: the index of each character in <see cref="LineBreakingAlphabet"/>.</summary>
    private static string EncodeLineBreakingText(string text)
        => string.Concat(text.Select(c => (char)Math.Max(0, LineBreakingAlphabet.IndexOf(c, StringComparison.Ordinal))));
}
