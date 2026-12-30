using System.Globalization;
using System.Text;
using Meziantou.Framework.Fuzzing;

namespace Meziantou.Framework.UnicodeDictionariesFuzz;

/// <summary>
/// The word lists are read in place from the embedded resources, so the input of a target is the text that is looked up:
/// the walks of the tries never read outside of the data, the two lookups of a list (<c>Matches</c>, which the engines call
/// at each position of a text, and <c>TryGetValue</c>) agree, and the breaks of the engines are inside the text.
/// </summary>
public static class UnicodeDictionariesFuzzTargets
{
    private const int MaxMatches = 20;

    // The first character of the block of each list of byte letters (gendict --transform offset-0x....), 0 for the list of UTF-16 code units
    private static readonly (IcuWordDictionaryKind Kind, int CodePointBase, IcuDictionaryBreakEngine Engine)[] Lists =
    [
        (IcuWordDictionaryKind.ChineseJapanese, 0, IcuDictionaryBreakEngine.ChineseJapanese),
        (IcuWordDictionaryKind.Thai, 0x0E00, IcuDictionaryBreakEngine.Thai),
        (IcuWordDictionaryKind.Lao, 0x0E80, IcuDictionaryBreakEngine.Lao),
        (IcuWordDictionaryKind.Khmer, 0x1780, IcuDictionaryBreakEngine.Khmer),
        (IcuWordDictionaryKind.Burmese, 0x1000, IcuDictionaryBreakEngine.Burmese),
    ];

    // Texts of the unit tests
    private static readonly (string Name, IcuWordDictionaryKind Kind, string Text)[] SeedTexts =
    [
        ("thai", IcuWordDictionaryKind.Thai, "ภาษาไทยง่ายนิดเดียว"),
        ("thai-unpaired-surrogate", IcuWordDictionaryKind.Thai, "ภาษา\uDC00ไทย"),
        ("thai-zwj", IcuWordDictionaryKind.Thai, "ภา\u200Dษา\u200Cไทย abc"),
        ("lao", IcuWordDictionaryKind.Lao, "ພາສາລາວງ່າຍ"),
        ("khmer", IcuWordDictionaryKind.Khmer, "ភាសាខ្មែរ"),
        ("burmese", IcuWordDictionaryKind.Burmese, "မြန်မာဘာသာ"),
        ("chinese-japanese", IcuWordDictionaryKind.ChineseJapanese, "東京都に住んでいます"),
        ("chinese-japanese-halfwidth", IcuWordDictionaryKind.ChineseJapanese, "ﾃﾞｰﾀを東京に送る"),
        ("chinese-japanese-supplementary", IcuWordDictionaryKind.ChineseJapanese, "\U00020B9Fる日本語"),
        ("chinese-japanese-unpaired-surrogate", IcuWordDictionaryKind.ChineseJapanese, "日本\uD800語"),
    ];

    private static readonly string[] Tokens =
    [
        "\u200C", "\u200D", "\uD800", "\uDC00", " ", "a",
        "ภาษา", "ไทย", "ง่าย", "เดียว", "ก",
        "ພາສາ", "ລາວ", "ភាសា", "ខ្មែរ", "မြန်မာ", "ဘာသာ",
        "東京", "天気", "日本語", "です", "カタカナ", "ﾃﾞｰﾀ", "\U00020B9F",
    ];

    /// <summary>
    /// The input is a byte (the list and the maximum length of the matches), then the text. At each position, the words
    /// <c>Matches</c> finds are the words of the list that start there (<c>TryGetValue</c>), in increasing length, with
    /// their value; and the engine of the list writes increasing breaks inside the text.
    /// </summary>
    [FuzzTarget("unicode-dictionaries-lookup")]
    [FuzzSeedSource(nameof(GetSeeds))]
    [FuzzDictionary(nameof(Tokens))]
    internal static void Lookup(byte options, string text)
    {
        var (kind, codePointBase, engine) = Lists[options % Lists.Length];
        var maxLength = (options / Lists.Length) % 8 is var limit and > 0 ? limit * 3 : int.MaxValue;
        var dictionary = IcuWordDictionary.Get(kind);

        Span<int> codeUnitLengths = stackalloc int[MaxMatches];
        Span<int> codePointLengths = stackalloc int[MaxMatches];
        Span<int> values = stackalloc int[MaxMatches];
        for (var start = 0; start < Math.Min(text.Length, 64); start++)
        {
            var count = dictionary.Matches(text, start, maxLength, codeUnitLengths, codePointLengths, values, out var prefix);
            FuzzAssert.True(count >= 0 && count <= MaxMatches, $"Matches returns {count} words at {start}");

            // The code points that Matches read: the words are among them
            var read = new List<int>();
            for (var index = start; index < text.Length && read.Count < prefix;)
            {
                IcuWordDictionary.DecodeAt(text, index, out var length);
                index += length;
                read.Add(index - start);
            }

            FuzzAssert.Equal(prefix, read.Count, $"Matches reads {prefix} code points at {start}, after the end of the text");
            var expected = new List<(int Length, int CodePoints, int Value)>();
            for (var i = 0; i < read.Count; i++)
            {
                var candidate = text.AsSpan(start, read[i]);
                if (dictionary.TryGetValue(candidate, out var value))
                {
                    expected.Add((read[i], i + 1, value));
                }
            }

            var actual = new List<(int Length, int CodePoints, int Value)>();
            for (var i = 0; i < count; i++)
            {
                // A list of byte letters reads a character outside of its block as U+200D, which TryGetValue does not
                var word = text.AsSpan(start, codeUnitLengths[i]);
                if (codePointBase == 0 || IsInBlock(word, codePointBase))
                {
                    actual.Add((codeUnitLengths[i], codePointLengths[i], values[i]));
                }
            }

            FuzzAssert.Equal(Format(expected.Take(MaxMatches)), Format(actual), $"Matches and TryGetValue disagree at {start}");
        }

        var breaks = new int[text.Length];
        var breakCount = engine.FindBreaks(text, breaks);
        var previous = 0;
        foreach (var position in breaks.AsSpan(0, breakCount))
        {
            FuzzAssert.True(position > previous && position < text.Length, $"The break {position} is not after the previous one, or is not inside the text");
            FuzzAssert.False(char.IsLowSurrogate(text[position]) && char.IsHighSurrogate(text[position - 1]), $"The break {position} is inside a surrogate pair");
            previous = position;
        }
    }

    /// <summary>The breaks of a long run are the same with and without a callback: the Chinese and Japanese engine reads the run by parts for the callback.</summary>
    [FuzzTarget("unicode-dictionaries-progress")]
    [FuzzSeedSource(nameof(GetSeeds))]
    [FuzzDictionary(nameof(Tokens))]
    internal static void Progress(byte options, string text)
    {
        const int MinLength = 40_000;
        var engine = Lists[options % Lists.Length].Engine;
        var run = new StringBuilder();
        foreach (var rune in text.EnumerateRunes())
        {
            if (engine.Handles(rune.Value))
            {
                run.Append(rune);
            }
        }

        if (run.Length == 0)
            return;

        text = string.Concat(Enumerable.Repeat(run.ToString(), (MinLength / run.Length) + 1));
        var expected = new int[text.Length];
        var expectedCount = engine.FindBreaks(text, expected);
        var actual = new int[text.Length];
        var actualCount = engine.FindBreaks(text, actual, static count => FuzzAssert.True(count > 0, "The progress is not positive"));
        FuzzAssert.True(expected.AsSpan(0, expectedCount).SequenceEqual(actual.AsSpan(0, actualCount)), "The callback changes the breaks");
    }

    /// <summary>
    /// The breaks of the Chinese and Japanese engine in a run of the characters it handles are the ones of the run normalized to
    /// NFKC, at the start of the characters they come from: the engine normalizes most characters without the normalization of a text.
    /// </summary>
    [FuzzTarget("unicode-dictionaries-chinese-japanese")]
    [FuzzSeedSource(nameof(GetChineseJapaneseSeeds))]
    [FuzzDictionary(nameof(Tokens))]
    [FuzzDictionary(nameof(ChineseJapaneseTokens))]
    internal static void ChineseJapanese(string input)
    {
        var engine = IcuDictionaryBreakEngine.ChineseJapanese;
        var run = new StringBuilder();
        for (var index = 0; index < input.Length;)
        {
            var codePoint = IcuWordDictionary.DecodeAt(input, index, out var length);
            if (engine.Handles(codePoint) || UnicodeProperties.GetCanonicalCombiningClass(codePoint) != 0)
            {
                run.Append(input, index, length);
            }

            index += length;
        }

        var text = run.ToString();
        if (UnicodeNormalization.IsNormalized(text, NormalizationForm.FormKC))
            return;

        var normalized = new StringBuilder();
        var map = new List<int>();
        for (var index = 0; index < text.Length;)
        {
            var start = index;
            do
            {
                IcuWordDictionary.DecodeAt(text, index, out var length);
                index += length;
            }
            while (index < text.Length && !StartsWithStarter(IcuWordDictionary.DecodeAt(text, index, out _)));

            normalized.Append(UnicodeNormalization.Normalize(text[start..index], NormalizationForm.FormKC));
            map.AddRange(Enumerable.Repeat(start, normalized.Length - map.Count));
        }

        var normalizedBreaks = new int[normalized.Length];
        var normalizedCount = engine.FindBreaks(normalized.ToString(), normalizedBreaks);
        var expected = normalizedBreaks.Take(normalizedCount).Select(position => map[position]).Where(position => position > 0).Distinct();
        var breaks = new int[text.Length];
        var count = engine.FindBreaks(text, breaks);
        FuzzAssert.Equal(string.Join(' ', expected), string.Join(' ', breaks.Take(count)), $"The breaks of {FuzzAssert.Format(text)} are not the ones of the normalized text");

        static bool StartsWithStarter(int codePoint)
        {
            var decomposition = UnicodeNormalization.Normalize(char.ConvertFromUtf32(codePoint), NormalizationForm.FormKD);
            return UnicodeProperties.GetCanonicalCombiningClass(codePoint) == 0 && UnicodeProperties.GetCanonicalCombiningClass(IcuWordDictionary.DecodeAt(decomposition, 0, out _)) == 0;
        }
    }

    private static readonly string[] ChineseJapaneseTokens = ["ｶ", "ﾊ", "ｦ", "ﾜ", "ｱ", "ｰ", "ﾞ", "ﾟ", "\u3099", "\u309A", "㌀", "㋐", "ヿ", "ゟ", "\uF900", "\u2F00", "\U0002F800", "\u0301"];

    private static IEnumerable<(string Name, byte[] Data)> GetChineseJapaneseSeeds()
    {
        string[] texts =
        [
            "ﾃﾞｰﾀを東京に送る", "ｺﾝﾋﾟｭｰﾀｰﾃﾞｰﾀﾍﾞｰｽ", "コンピューターデータベース", "ｱﾞｶﾟﾊﾟｦﾞﾜﾞ", "ﾞﾟｶ", "㌀㌁㌂\u3099", "ｶ\u3099ﾞ", "\U0002F800る日本語", "東京都に住んでいます",
            string.Concat(Enumerable.Repeat("ｶﾞ東㌀", 60)),
        ];
        return texts.Select((text, index) => FuzzSeed.FromText("chinese-japanese-run-" + index.ToString(CultureInfo.InvariantCulture), text));
    }

    private static bool IsInBlock(ReadOnlySpan<char> word, int codePointBase)
    {
        for (var index = 0; index < word.Length;)
        {
            var codePoint = IcuWordDictionary.DecodeAt(word, index, out var length);
            index += length;
            if (codePoint - codePointBase is < 0 or > 0xFD && codePoint is not (0x200C or 0x200D))
                return false;
        }

        return true;
    }

    private static string Format(IEnumerable<(int Length, int CodePoints, int Value)> words)
        => string.Join(' ', words.Select(word => string.Create(CultureInfo.InvariantCulture, $"{word.Length}/{word.CodePoints}={word.Value}")));

    private static IEnumerable<(string Name, byte[] Data)> GetSeeds()
    {
        foreach (var (name, kind, text) in SeedTexts)
        {
            var index = Array.FindIndex(Lists, list => list.Kind == kind);
            yield return FuzzSeed.FromText(name, [(byte)index], text);
            yield return FuzzSeed.FromText(name + "-max-length", [(byte)(index + Lists.Length)], text);
        }
    }
}
