using System.Globalization;
using System.Text;
using Meziantou.Framework.Fuzzing;

namespace Meziantou.Framework.UnicodeFuzz;

public static partial class UnicodeFuzzTargets
{
    private static readonly UnicodeLineBreakStrictness[] Strictnesses = [UnicodeLineBreakStrictness.Strict, UnicodeLineBreakStrictness.Normal, UnicodeLineBreakStrictness.Anywhere];
    private static readonly UnicodeWordBreakBehavior[] WordBreaks = [UnicodeWordBreakBehavior.Normal, UnicodeWordBreakBehavior.BreakAll, UnicodeWordBreakBehavior.KeepAll];

    // The sentence boundaries of each case of SentenceBreakTest.txt, by the text of the case
    private static readonly Lazy<Dictionary<string, string>> SentenceBreakTestCases = new(() => GetBreakTestCases("SentenceBreakTest.txt.gz"));

    /// <summary>The segments are the same with and without a callback, which cuts the reading of a long segment: the input is around the cut.</summary>
    [FuzzTarget("unicode-segmentation-progress")]
    [FuzzSeedSource(nameof(GetSegmentationSeeds))]
    [FuzzDictionary(nameof(TextTokens))]
    [FuzzDictionary(nameof(SegmentationTokens))]
    internal static void SegmentationProgress(string text)
    {
        const int ProgressInterval = 1 << 16;
        text = "a" + new string('\u0301', ProgressInterval - 1 - Math.Min(text.Length / 2, 1000)) + text;
        Action<int> progress = static count => FuzzAssert.True(count > 0, "The progress is not positive");

        var clusters = Unicode.EnumerateGraphemeClusters(text);
        foreach (var cluster in Unicode.EnumerateGraphemeClusters(text, progress))
        {
            FuzzAssert.True(clusters.MoveNext(), "The callback adds a grapheme cluster");
            FuzzAssert.Equal(clusters.Current, cluster, "The callback changes the grapheme clusters");
        }

        FuzzAssert.False(clusters.MoveNext(), "The callback removes a grapheme cluster");

        var sentences = Unicode.EnumerateSentenceBoundaries(text);
        foreach (var sentence in Unicode.EnumerateSentenceBoundaries(text, progress))
        {
            FuzzAssert.True(sentences.MoveNext(), "The callback adds a sentence");
            FuzzAssert.Equal(sentences.Current, sentence, "The callback changes the sentences");
        }

        FuzzAssert.False(sentences.MoveNext(), "The callback removes a sentence");
    }

    /// <summary>
    /// Grapheme clusters, word segments, sentences and script runs are contiguous, non-empty and cover the text; a script
    /// run never ends inside a grapheme cluster, and the sentences of a case of SentenceBreakTest.txt are those of the case. The line breaks are increasing, the last one is the end of the text and is
    /// mandatory, the mandatory breaks do not depend on the tailoring, and <see cref="UnicodeLineBreakStrictness.Anywhere"/>
    /// breaks at every grapheme cluster boundary. Nothing splits a surrogate pair. The shortcuts for the ASCII and Latin
    /// characters give the word segments, their kinds and the script runs of the rules applied to each character, and the
    /// sentences that skip the code points that cannot end them are those of the rules applied to each code point. Both
    /// brackets of a pair have the same script, and a run without a letter takes its script from the text around it.
    /// </summary>
    [FuzzTarget("unicode-segmentation")]
    [FuzzSeedSource(nameof(GetSegmentationSeeds))]
    [FuzzDictionary(nameof(TextTokens))]
    [FuzzDictionary(nameof(SegmentationTokens))]
    internal static void Segmentation(string text)
    {
        var graphemeBoundaries = GetGraphemeBoundaries(text);
        CheckIndicConjuncts(text, graphemeBoundaries);

        var expectedStart = 0;
        var words = Unicode.EnumerateWordBoundaries(text);
        while (words.MoveNext())
        {
            var word = words.Current;
            (_, expectedStart) = CheckSegment(text, word, expectedStart, "word segment");

            var (offset, length) = word.GetOffsetAndLength(text.Length);
            FuzzAssert.Equal(Unicode.GetWordSegmentLength(text.AsSpan(offset)), length, $"The word segment at {offset} differs from the one of the rules applied to each character");
            FuzzAssert.Equal(Unicode.GetWordKind(text.AsSpan(offset, length)), words.CurrentKind, $"The kind of the word segment at {offset} differs from the kind of its last character");
        }

        FuzzAssert.Equal(text.Length, expectedStart, "The word segments do not cover the text");

        expectedStart = 0;
        var sentenceBoundaries = new List<int> { 0 };
        foreach (var sentence in Unicode.EnumerateSentenceBoundaries(text))
        {
            var (start, end) = CheckSegment(text, sentence, expectedStart, "sentence");
            FuzzAssert.Equal(Unicode.GetSentenceLengthByRules(text.AsSpan(start)), end - start, $"The sentence at {start} differs from the one of the rules applied to each character");
            expectedStart = end;
            sentenceBoundaries.Add(expectedStart);
        }

        FuzzAssert.Equal(text.Length, expectedStart, "The sentences do not cover the text");
        if (SentenceBreakTestCases.Value.TryGetValue(text, out var expectedSentenceBoundaries))
        {
            FuzzAssert.Equal(expectedSentenceBoundaries, FormatPositions(sentenceBoundaries), "The sentence boundaries are not those of SentenceBreakTest.txt");
        }

        expectedStart = 0;
        var runs = new List<UnicodeScriptRun>();
        foreach (var run in Unicode.EnumerateScriptRuns(text))
        {
            var (_, end) = CheckSegment(text, new Range(run.Index, run.Index + run.Length), expectedStart, $"script run ({run.Script})");
            FuzzAssert.True(graphemeBoundaries[end], $"The script run {run.Index}..{end} ({run.Script}) ends inside a grapheme cluster");
            expectedStart = end;
            runs.Add(run);
        }

        FuzzAssert.Equal(text.Length, expectedStart, "The script runs do not cover the text");
        CheckBracketPairs(text, graphemeBoundaries, runs);
        CheckUndecidedRuns(text, runs);

        var index = 0;
        foreach (var run in new UnicodeScriptRunEnumerator(text, skipSimpleCharacters: false))
        {
            FuzzAssert.True(index < runs.Count && runs[index] == run, $"The script run {run.Index}..{run.Index + run.Length} ({run.Script}) of the clusters differs from the one read with the shortcut for the Latin characters");
            index++;
        }

        FuzzAssert.Equal(index, runs.Count, "The shortcut for the Latin characters gives more script runs than the clusters");

        string? expectedMandatory = null;
        foreach (var strictness in Strictnesses)
        {
            foreach (var wordBreak in WordBreaks)
            {
                var breaks = GetLineBreaks(text, dictionary: null, strictness, wordBreak);
                var mandatory = FormatPositions(breaks.Where(item => item.IsMandatory).Select(item => item.Index));
                expectedMandatory ??= mandatory;
                FuzzAssert.Equal(expectedMandatory, mandatory, $"The mandatory breaks with {strictness} and {wordBreak} differ from those with the default rules");

                if (strictness is UnicodeLineBreakStrictness.Anywhere)
                {
                    var expected = FormatPositions(Enumerable.Range(1, text.Length).Where(index => graphemeBoundaries[index]));
                    FuzzAssert.Equal(expected, FormatPositions(breaks.Select(item => item.Index)), $"The breaks with Anywhere and {wordBreak} are not the grapheme cluster boundaries");
                }
            }
        }
    }

    /// <summary>
    /// Checks that a closing bracket has the script of its opening bracket when it is used with this script, for the pairs
    /// that have no other bracket inside. The brackets that do not start a grapheme cluster, and the closing brackets that
    /// have a mark, which can have its own scripts, are not checked.
    /// </summary>
    private static void CheckBracketPairs(string text, bool[] graphemeBoundaries, List<UnicodeScriptRun> runs)
    {
        var run = 0;
        var expectedClosing = -1;
        var opening = 0;
        var openingScript = UnicodeScript.Common;
        for (var index = 0; index < text.Length;)
        {
            var codePoint = CodePointAt(text, index, out var length);
            var type = graphemeBoundaries[index] ? UnicodeProperties.GetBidiPairedBracketType(codePoint) : UnicodeBidiPairedBracketType.None;
            if (type is not UnicodeBidiPairedBracketType.None)
            {
                while (index >= runs[run].Index + runs[run].Length)
                {
                    run++;
                }

                var script = runs[run].Script;
                if (type is UnicodeBidiPairedBracketType.Close
                    && codePoint == expectedClosing
                    && graphemeBoundaries[index + length]
                    && (UnicodeScripts.HasScriptExtension(codePoint, UnicodeScript.Common) || UnicodeScripts.HasScriptExtension(codePoint, openingScript)))
                {
                    FuzzAssert.Equal(openingScript, script, $"The closing bracket at {index} does not have the script of its opening bracket at {opening}");
                }

                expectedClosing = type is UnicodeBidiPairedBracketType.Open && UnicodeProperties.TryGetBidiPairedBracket(codePoint, out var closing) ? closing : -1;
                opening = index;
                openingScript = script;
            }

            index += length;
        }
    }

    /// <summary>
    /// Checks the script of the runs of one character that is shared between several scripts: the last of them that is the
    /// script of a run before it, or else the first one that is after it, or else Han, or else the lowest one. The closing
    /// brackets, which have the script of their opening bracket, are not checked.
    /// </summary>
    private static void CheckUndecidedRuns(string text, List<UnicodeScriptRun> runs)
    {
        var extensions = new UnicodeScript[UnicodeScripts.MaxScriptExtensionCount];
        for (var i = 0; i < runs.Count; i++)
        {
            var run = runs[i];
            var codePoint = CodePointAt(text, run.Index, out var length);
            if (length != run.Length
                || UnicodeScripts.GetScript(codePoint) is not (UnicodeScript.Common or UnicodeScript.Inherited)
                || UnicodeScripts.HasScriptExtension(codePoint, UnicodeScripts.GetScript(codePoint))
                || UnicodeProperties.GetBidiPairedBracketType(codePoint) is UnicodeBidiPairedBracketType.Close)
            {
                continue;
            }

            var scripts = extensions.AsSpan(0, UnicodeScripts.GetScriptExtensions(codePoint, extensions));
            var expected = scripts.Contains(UnicodeScript.Han) ? UnicodeScript.Han : scripts[0];
            var isFound = false;
            for (var j = i - 1; j >= 0 && !isFound; j--)
            {
                if (scripts.Contains(runs[j].Script))
                {
                    expected = runs[j].Script;
                    isFound = true;
                }
            }

            for (var index = run.Index + run.Length; index < text.Length && !isFound; index += length)
            {
                var script = UnicodeScripts.GetScript(CodePointAt(text, index, out length));
                if (scripts.Contains(script))
                {
                    expected = script;
                    isFound = true;
                }
            }

            FuzzAssert.Equal(expected, run.Script, $"The run of one shared character at {run.Index} does not have the script of the text around it");
        }
    }

    /// <summary>
    /// Checks the grapheme cluster boundaries before an InCB=Consonant against rule GB9c of UAX #29, as revised in Unicode
    /// 18.0: <c>\p{InCB=Linker} \p{InCB=Extend}* × \p{InCB=Consonant}</c>. The consonant is neither a mark nor an emoji, so the
    /// other rules separate it from what precedes it, except a Prepend character (GB9b).
    /// </summary>
    private static void CheckIndicConjuncts(string text, bool[] graphemeBoundaries)
    {
        var codePoints = new List<(int Index, int CodePoint)>();
        for (var index = 0; index < text.Length;)
        {
            codePoints.Add((index, CodePointAt(text, index, out var length)));
            index += length;
        }

        for (var i = 1; i < codePoints.Count; i++)
        {
            var (index, codePoint) = codePoints[i];
            if (UnicodeProperties.GetIndicConjunctBreak(codePoint) is not UnicodeIndicConjunctBreak.Consonant
                || UnicodeProperties.GetGraphemeClusterBreak(codePoint) is not UnicodeGraphemeClusterBreak.Other
                || UnicodeEmoji.IsExtendedPictographic(codePoint)
                || UnicodeProperties.GetGraphemeClusterBreak(codePoints[i - 1].CodePoint) is UnicodeGraphemeClusterBreak.Prepend)
            {
                continue;
            }

            var j = i - 1;
            while (j >= 0 && UnicodeProperties.GetIndicConjunctBreak(codePoints[j].CodePoint) is UnicodeIndicConjunctBreak.Extend)
            {
                j--;
            }

            var joined = j >= 0 && UnicodeProperties.GetIndicConjunctBreak(codePoints[j].CodePoint) is UnicodeIndicConjunctBreak.Linker;
            FuzzAssert.Equal(!joined, graphemeBoundaries[index], $"The grapheme cluster boundary before the consonant at {index} does not follow rule GB9c");
        }
    }

    /// <summary>
    /// Enumerates the line breaks and checks that they are increasing, after the start, never inside a surrogate pair, that
    /// the last one is the end of the text and is mandatory, and that the shortcuts for the words give the breaks of the
    /// rules applied to each unit.
    /// </summary>
    private static List<UnicodeLineBreak> GetLineBreaks(string text, LineBreakDictionary? dictionary, UnicodeLineBreakStrictness strictness, UnicodeWordBreakBehavior wordBreak)
    {
        var result = new List<UnicodeLineBreak>();
        var previous = 0;
        foreach (var lineBreak in Unicode.EnumerateLineBreaks(text, dictionary, strictness, wordBreak))
        {
            FuzzAssert.True(lineBreak.Index > previous && lineBreak.Index <= text.Length, $"The line break at {lineBreak.Index} is not after the previous one ({previous}) or is after the end of the text ({text.Length}), with {strictness} and {wordBreak}");
            FuzzAssert.False(SplitsSurrogatePair(text, lineBreak.Index), $"The line break at {lineBreak.Index} is inside a surrogate pair, with {strictness} and {wordBreak}");
            previous = lineBreak.Index;
            result.Add(lineBreak);
            FuzzAssert.True(result.Count <= text.Length, "There are more line breaks than characters");
        }

        if (text.Length == 0)
        {
            FuzzAssert.True(result.Count == 0, "An empty text has a line break");
        }
        else
        {
            FuzzAssert.True(result.Count > 0 && result[^1].Index == text.Length && result[^1].IsMandatory, $"The last line break is not a mandatory break at the end of the text, with {strictness} and {wordBreak}");
        }

        var count = 0;
        var rules = new UnicodeLineBreakEnumerator(text, strictness, wordBreak, dictionary, useShortcuts: false);
        while (rules.MoveNext())
        {
            FuzzAssert.True(count < result.Count && result[count] == rules.Current, $"The line break {rules.Current.Index} (mandatory: {rules.Current.IsMandatory}) of the rules differs from the one of the shortcuts ({(count < result.Count ? $"{result[count].Index}, mandatory: {result[count].IsMandatory}" : "none")}), with {strictness} and {wordBreak}");
            count++;
        }

        FuzzAssert.Equal(result.Count, count, $"The shortcuts give more line breaks than the rules, with {strictness} and {wordBreak}");

        return result;
    }

    private static IEnumerable<(string Name, byte[] Data)> GetSegmentationSeeds()
    {
        foreach (var file in (string[])["GraphemeBreakTest.txt.gz", "WordBreakTest.txt.gz", "SentenceBreakTest.txt.gz", "LineBreakTest.txt.gz"])
        {
            foreach (var (index, line) in Sample(ReadConformanceLines(file), 120))
            {
                yield return FuzzSeed.FromText($"{file.Split('.')[0]}-{index}", ParseCodePoints(line));
            }
        }

        foreach (var (name, text) in HandWrittenTexts)
        {
            yield return FuzzSeed.FromText(name, text);
        }
    }

    /// <summary>Reads the cases of a break test file (<c>÷ 0041 × 0308 ÷</c>): the text of each case and its boundaries, in UTF-16 code units, including 0 and the end of the text.</summary>
    private static Dictionary<string, string> GetBreakTestCases(string resourceName)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        var builder = new StringBuilder();
        foreach (var line in ReadConformanceLines(resourceName))
        {
            builder.Clear();
            var boundaries = new List<int>();
            foreach (var token in line.Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries))
            {
                if (token == "\u00F7")
                {
                    boundaries.Add(builder.Length);
                }
                else if (int.TryParse(token, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var codePoint))
                {
                    AppendCodePoint(builder, codePoint);
                }
            }

            result[builder.ToString()] = FormatPositions(boundaries);
        }

        return result;
    }

    private static readonly (string Name, string Text)[] HandWrittenTexts =
    [
        ("empty", ""),
        ("ascii", "Hello, world! It's 3.14 o'clock (really) - isn't it?\r\nSecond line\n"),
        ("emoji-zwj", "\U0001F468\u200D\U0001F469\u200D\U0001F467\u200D\U0001F466 \U0001F44D\U0001F3FB \U0001F1EB\U0001F1F7\U0001F1E9\U0001F1EA 1\uFE0F\u20E3"),
        ("combining", "e\u0301\u0301\u0323 a\u0308 \u1E0A\u0323 A\u030A \u212B"),
        ("hangul", "\u1100\u1161\u11A8 \uAC00\uAC01 \u1100\u1100\u1161"),
        ("indic", "\u0915\u094D\u0937 \u0915\u093F \u0928\u092E\u0938\u094D\u0924\u0947"),
        ("indic-linker-without-consonant", "\u0600\u094D\u0915 a\u094D\u0915 \u094D\u094D\u0915 \u0915\u0300\u0937 \u0915\u0300\u094D\u0300\u0937\u094D\u0924"),
        ("thai", "\u0E20\u0E32\u0E29\u0E32\u0E44\u0E17\u0E22 \u0E2A\u0E27\u0E31\u0E2A\u0E14\u0E35\u0E04\u0E23\u0E31\u0E1A"),
        ("cjk", "\u65E5\u672C\u8A9E\u3002\u3041\u30FC\u300C\u5F15\u7528\u300D\u3001\u30AB\u30BF\u30AB\u30CA"),
        ("cjk-brackets", "\u6F22\u3008\u3042\u3009\u5B57 \u300C\u6F22\u3042\u300D\u3044"),
        ("cjk-brackets-nested", "\u6F22\u300E\u3042\u300C\u30A2\u300D\u3044\u300F\u5B57\u300C\u5B57\u300D\u3001"),
        ("cjk-brackets-latin", "a\u300C\u6F22\u3042\u300Db \u300Cb\u300D\u3042"),
        ("undecided-before", "\u6F22\u3042a\u3001b\u300Cc\u300D\u30A2"),
        ("undecided-after", "\u300Cab\u300D\u306F a\u060Cb\u0628"),
        ("undecided-alone", "\u300Cab\u300D"),
        ("brackets-with-marks", "a(\u0BBEb) a(\u3042)\u3099"),
        ("mixed-scripts", "Latin \u0395\u03BB\u03BB\u03B7\u03BD\u03B9\u03BA\u03AC \u0420\u0443\u0441\u0441\u043A\u0438\u0439 \u05E2\u05D1\u05E8\u05D9\u05EA (\u0627\u0644\u0639\u0631\u0628\u064A\u0629) [x]"),
        ("lone-surrogates", "a\uD800b\uDC00c\uDBFF\U000103FF"),
        ("controls", "\u0000\u0001\u000B\u000C\u0085\u2028\u2029\r\r\n\n\u00AD\u200B\u2060\uFEFF\uFFFC"),
        ("numbers", "$1,234.56 -7% 1/2 \u0661\u0662\u0663 \u06F1.\u06F2 12:30"),
        ("latin-prose", "\"Hello,\" she said (it's 3.14, 1,024 or 12.5%: $9.99) e-mail 2024-05-17 www.example.com/help?id=7.\nL\u2019\u00E9t\u00E9 \u00AB\u00A0Quelle journ\u00E9e\u00A0!\u00A0\u00BB s\u2019est-ce \u0153uf na\u0308ive \u05D0-a a-\u05D0"),
        ("tags", "\U0001F3F4\U000E0067\U000E0062\U000E0065\U000E006E\U000E0067\U000E007F"),
    ];
}
