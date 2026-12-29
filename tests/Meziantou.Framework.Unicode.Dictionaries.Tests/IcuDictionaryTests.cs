using System.Diagnostics;
using System.Globalization;
using System.Text;

namespace Meziantou.Framework.Tests;

public sealed class IcuDictionaryTests
{
    [Fact]
    public void ReadmeExample_FindBreaks()
    {
        #region IcuDictionaryBreakEngine_FindBreaks
        var text = "ภาษาไทยง่ายนิดเดียว"; // "Thai is very easy", written without spaces
        var engine = IcuDictionaryBreakEngine.Thai;

        Span<int> breaks = stackalloc int[text.Length];
        var count = engine.FindBreaks(text, breaks);

        // The words start at 4, 7, 11 and 14: ภาษา|ไทย|ง่าย|นิด|เดียว
        Assert.Equal([4, 7, 11, 14], breaks[..count].ToArray());
        #endregion
    }

    [Fact]
    public void ReadmeExample_Segment()
    {
        #region IcuDictionaryBreakEngine_Segment
        static List<string> SplitWords(string text)
        {
            var words = new List<string>();
            var breaks = new int[text.Length];
            var start = 0;
            while (start < text.Length)
            {
                // A run of the characters of an engine, or of the characters no engine handles
                var engine = IcuDictionaryBreakEngine.GetEngine(char.ConvertToUtf32(text, start));
                var end = start;
                while (end < text.Length && IcuDictionaryBreakEngine.GetEngine(char.ConvertToUtf32(text, end)) == engine)
                {
                    end += char.IsSurrogatePair(text, end) ? 2 : 1;
                }

                var wordStart = start;
                if (engine is not null)
                {
                    var count = engine.FindBreaks(text.AsSpan(start, end - start), breaks);
                    foreach (var position in breaks.AsSpan(0, count))
                    {
                        words.Add(text[wordStart..(start + position)]);
                        wordStart = start + position;
                    }
                }

                words.Add(text[wordStart..end]);
                start = end;
            }

            return words;
        }

        Assert.Equal(["今日", "は", "良い", "天気", "です", "ね"], SplitWords("今日は良い天気ですね"));
        Assert.Equal(["ພາສາ", "ລາວ", "ງ່າຍ"], SplitWords("ພາສາລາວງ່າຍ"));
        #endregion
    }

    [Fact]
    public void ReadmeExample_WordDictionary()
    {
        #region IcuWordDictionary_Contains
        var thai = IcuWordDictionary.Get(IcuWordDictionaryKind.Thai);
        Assert.True(thai.Contains("ภาษา"));
        Assert.False(thai.Contains("ภาษาไทยง่าย"));

        // The words of the Chinese and Japanese list have a cost: the lower, the more frequent
        var chineseJapanese = IcuWordDictionary.Get(IcuWordDictionaryKind.ChineseJapanese);
        Assert.True(chineseJapanese.TryGetValue("天気", out var cost));
        Assert.True(cost > 0);
        #endregion
    }

    [Fact]
    public void Documentation_LineBreaks()
    {
        #region IcuWordDictionary_LineBreaks
        // The words of Thai, Lao, Khmer and Burmese, for the line breaking algorithm
        var dictionary = IcuWordDictionary.CreateLineBreakDictionary();

        var text = "\u0E20\u0E32\u0E29\u0E32\u0E44\u0E17\u0E22\u0E07\u0E48\u0E32\u0E22\u0E19\u0E34\u0E14\u0E40\u0E14\u0E35\u0E22\u0E27"; // "Thai is very easy", written without spaces
        var breaks = new List<int>();
        foreach (UnicodeLineBreak lineBreak in Unicode.EnumerateLineBreaks(text, dictionary))
        {
            breaks.Add(lineBreak.Index);
        }

        Assert.Equal([4, 7, 11, 14, 19], breaks); // before each word, and at the end of the text
        #endregion
    }

    [Theory]
    [InlineData("東京都に住んでいます", new[] { "東京", "都", "に", "住", "んで", "い", "ます" })]
    [InlineData("ภาษาไทยง่ายนิดเดียว", new[] { "ภาษา", "ไทย", "ง่าย", "นิด", "เดียว" })]
    [InlineData("ພາສາລາວງ່າຍ", new[] { "ພາສາ", "ລາວ", "ງ່າຍ" })]
    [InlineData("ភាសាខ្មែរ", new[] { "ភាសាខ្មែរ" })]
    [InlineData("မြန်မာဘာသာ", new[] { "မြန်မာဘာသာ" })]
    public void FindBreaks_MatchesIcu(string text, string[] expected)
    {
        // The words of Intl.Segmenter in node 24 (ICU 78.2)
        var engine = IcuDictionaryBreakEngine.GetEngine(char.ConvertToUtf32(text, 0));
        Assert.NotNull(engine);

        var breaks = new int[text.Length];
        var count = engine.FindBreaks(text, breaks);
        var words = new List<string>();
        var start = 0;
        foreach (var position in breaks.AsSpan(0, count))
        {
            words.Add(text[start..position]);
            start = position;
        }

        words.Add(text[start..]);
        Assert.Equal(expected, words);
    }

    [Fact]
    public void FindBreaks_ShortText()
    {
        Span<int> breaks = stackalloc int[4];
        Assert.Equal(0, IcuDictionaryBreakEngine.Thai.FindBreaks("", breaks));
        Assert.Equal(0, IcuDictionaryBreakEngine.Thai.FindBreaks("ก", breaks));
        Assert.Equal(0, IcuDictionaryBreakEngine.ChineseJapanese.FindBreaks("", breaks));
        Assert.Equal(0, IcuDictionaryBreakEngine.ChineseJapanese.FindBreaks("日", breaks));
    }

    [Fact]
    public void FindBreaks_BufferTooSmall()
    {
        var text = "ภาษาไทยง่ายนิดเดียว";
        var breaks = new int[2];
        Assert.Throws<ArgumentException>(() => IcuDictionaryBreakEngine.Thai.FindBreaks(text, breaks));
    }

    [Fact]
    public void FindBreaks_ChineseJapanese_Normalization()
    {
        // Halfwidth katakana are normalized to NFKC before the words are looked up: the breaks are in the original text
        var text = "ﾃﾞｰﾀを東京に送る";
        var breaks = new int[text.Length];
        var count = IcuDictionaryBreakEngine.ChineseJapanese.FindBreaks(text, breaks);
        Assert.True(count > 0);
        Assert.Equal(4, breaks[0]);
        foreach (var position in breaks.AsSpan(0, count))
        {
            Assert.True(position > 0 && position < text.Length);
        }
    }

    [Fact]
    public void ChineseJapanese_NormalizationBoundaries()
    {
        // The compatibility decomposition of a character that has a boundary before it starts with a starter
        for (var codePoint = 0; codePoint <= 0x10FFFF; codePoint++)
        {
            Assert.Equal(HasNfkcBoundaryBefore(codePoint), IcuCjkBreakEngine.HasNfkcBoundaryBefore(codePoint), $"U+{codePoint:X4}");
        }
    }

    [Fact]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Generating test inputs, and the fixed seed keeps the cases reproducible.")]
    public void FindBreaks_ChineseJapanese_SameBreaksAsTheNormalizedText()
    {
        // The halfwidth katakana and the sound marks, the other characters that the normalization changes, then the usual ones
        var engine = IcuDictionaryBreakEngine.ChineseJapanese;
        string[] handled = [.. Enumerable.Range(0, 0x32000).Where(engine.Handles).Select(char.ConvertFromUtf32)];
        string[][] characters =
        [
            [.. Enumerable.Range(0xFF66, 0xFF9F - 0xFF66 + 1).Select(char.ConvertFromUtf32)],
            ["\uFF9E", "\uFF9F", "\u3099", "\u309A"],
            [.. handled.Where(character => !UnicodeNormalization.IsNormalized(character, NormalizationForm.FormKC))],
            [.. Enumerable.Range(0x3041, 0x30FF - 0x3041).Where(engine.Handles).Select(char.ConvertFromUtf32)],
            handled,
        ];
        var random = new Random(42);
        var breakCount = 0;
        for (var i = 0; i < 20_000; i++)
        {
            var length = random.Next(1, i % 100 == 0 ? 400 : 12);
            var text = string.Concat(Enumerable.Range(0, length).Select(_ => characters[random.Next(characters.Length)] is var list ? list[random.Next(list.Length)] : ""));
            var breaks = new int[text.Length];
            var count = engine.FindBreaks(text, breaks);
            Assert.Equal(FindBreaksOfNormalizedText(text), breaks[..count], string.Join(' ', text.Select(c => ((int)c).ToString("X4", CultureInfo.InvariantCulture))));
            breakCount += count;
        }

        Assert.True(breakCount > 20_000);
    }

    // The breaks of the text normalized to NFKC, at the start of the characters they come from. As in ICU, the breaks of a text
    // that is normalized are the ones of its characters.
    private static int[] FindBreaksOfNormalizedText(string text)
    {
        var isNormalized = UnicodeNormalization.IsNormalized(text, NormalizationForm.FormKC);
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
            while (index < text.Length && !isNormalized && !HasNfkcBoundaryBefore(IcuWordDictionary.DecodeAt(text, index, out _)));

            normalized.Append(UnicodeNormalization.Normalize(text[start..index], NormalizationForm.FormKC));
            map.AddRange(Enumerable.Repeat(start, normalized.Length - map.Count));
        }

        var breaks = new int[normalized.Length];
        var count = IcuDictionaryBreakEngine.ChineseJapanese.FindBreaks(normalized.ToString(), breaks);
        return [.. breaks[..count].Select(position => map[position]).Where(position => position > 0).Distinct()];
    }

    private static bool HasNfkcBoundaryBefore(int codePoint)
    {
        var text = codePoint > 0xFFFF ? char.ConvertFromUtf32(codePoint) : ((char)codePoint).ToString();
        var decomposition = UnicodeNormalization.Normalize(text, NormalizationForm.FormKD);
        return UnicodeProperties.GetCanonicalCombiningClass(codePoint) == 0 && UnicodeProperties.GetCanonicalCombiningClass(IcuWordDictionary.DecodeAt(decomposition, 0, out _)) == 0;
    }

    [Theory]
    [InlineData("コンピューターデータベース")]
    [InlineData("ｺﾝﾋﾟｭｰﾀｰﾃﾞｰﾀﾍﾞｰｽを東京に送る")]
    [InlineData("㌀㌁㌂\u3099")]
    [InlineData("𠮟る日本語")]
    public void FindBreaks_ChineseJapanese_DoesNotAllocate(string text)
    {
        var engine = IcuDictionaryBreakEngine.ChineseJapanese;
        string[] texts = [text, string.Concat(Enumerable.Repeat(text, 40))];
        var breaks = new int[texts[1].Length];
        foreach (var value in texts)
        {
            // The search methods of the runtime box values until the JIT optimizes them, so the first calls allocate. An
            // allocation of the engine would be in every call.
            var allocated = long.MaxValue;
            var stopwatch = Stopwatch.StartNew();
            while (allocated != 0 && stopwatch.Elapsed < TimeSpan.FromSeconds(30))
            {
                for (var i = 0; i < 50; i++)
                {
                    var before = GC.GetAllocatedBytesForCurrentThread();
                    engine.FindBreaks(value, breaks);
                    allocated = Math.Min(allocated, GC.GetAllocatedBytesForCurrentThread() - before);
                }

                Thread.Sleep(20);
            }

            Assert.Equal(0, allocated);
        }
    }

    [Fact]
    public void FindBreaks_ChineseJapanese_SupplementaryCharacters()
    {
        // U+20B9F (𠮟) is a supplementary Han character: the breaks are code unit indexes
        var text = "𠮟る日本語";
        var breaks = new int[text.Length];
        var count = IcuDictionaryBreakEngine.ChineseJapanese.FindBreaks(text, breaks);
        foreach (var position in breaks.AsSpan(0, count))
        {
            Assert.False(char.IsLowSurrogate(text[position]));
        }
    }

    [Fact]
    public void FindBreaks_UnpairedSurrogate()
    {
        var text = "日本" + (char)0xD800 + "語";
        var breaks = new int[text.Length];
        IcuDictionaryBreakEngine.ChineseJapanese.FindBreaks(text, breaks);
        IcuDictionaryBreakEngine.Thai.FindBreaks("ภาษา" + (char)0xDC00 + "ไทย", breaks);
    }

    [Theory]
    [InlineData('a', null)]
    [InlineData(' ', null)]
    [InlineData('ก', IcuWordDictionaryKind.Thai)]
    [InlineData('ກ', IcuWordDictionaryKind.Lao)]
    [InlineData('ក', IcuWordDictionaryKind.Khmer)]
    [InlineData('က', IcuWordDictionaryKind.Burmese)]
    [InlineData('東', IcuWordDictionaryKind.ChineseJapanese)]
    [InlineData('あ', IcuWordDictionaryKind.ChineseJapanese)]
    [InlineData('ア', IcuWordDictionaryKind.ChineseJapanese)]
    [InlineData('ー', IcuWordDictionaryKind.ChineseJapanese)]
    [InlineData('한', null)]
    [InlineData('๑', null)] // A Thai digit is not Complex_Context
    public void GetEngine(char value, IcuWordDictionaryKind? expected)
    {
        var engine = IcuDictionaryBreakEngine.GetEngine(value);
        Assert.Equal(expected, engine?.DictionaryKind);
        if (engine is not null)
        {
            Assert.True(engine.Handles(value));
        }
    }

    [Fact]
    public void FindBreaks_Thai_ConsecutiveCallsAreIndependent()
    {
        var engine = IcuDictionaryBreakEngine.Thai;
        const string FirstText = "ภาษาไทยง่ายนิดเดียว";
        const string SecondText = "ไทยภาษาไทยง่าย";
        var breaks = new int[FirstText.Length];
        for (var i = 0; i < 3; i++)
        {
            var count = engine.FindBreaks(FirstText, breaks);
            Assert.Equal([4, 7, 11, 14], breaks[..count]);

            count = engine.FindBreaks(SecondText, breaks);
            Assert.Equal([3, 7, 10], breaks[..count]);
        }
    }

    [Theory]
    [InlineData("東京都に住んでいます")]
    [InlineData("ﾃﾞｰﾀを東京に送る")]
    [InlineData("\U00020B9Fる日本語")]
    [InlineData("\u3300漢")]
    [InlineData("漢\uFF9E")]
    [InlineData("ภาษาไทยง่ายนิดเดียว")]
    [InlineData("ก")]
    [InlineData("ພາສາລາວງ່າຍ")]
    [InlineData("ភាសាខ្មែរ")]
    [InlineData("မြန်မာဘာသာ")]
    public void FindBreaks_ReportsTheProgress(string text)
    {
        var engine = IcuDictionaryBreakEngine.GetEngine(char.ConvertToUtf32(text, 0))!;
        text = string.Concat(Enumerable.Repeat(text, 70_000 / text.Length));
        var expected = new int[text.Length];
        var expectedCount = engine.FindBreaks(text, expected);

        long progress = 0;
        var breaks = new int[text.Length];
        var count = engine.FindBreaks(text, breaks, value => progress += value);
        Assert.Equal(expected[..expectedCount], breaks[..count]);
        Assert.True(progress >= text.Length / 8, $"Progress: {progress}");

        // The exceptions of the callback stop the segmentation
        var calls = 0;
        Assert.Throws<OperationCanceledException>(() => engine.FindBreaks(text, breaks, _ =>
        {
            calls++;
            throw new OperationCanceledException();
        }));
        Assert.Equal(1, calls);

        count = engine.FindBreaks(text, breaks);
        Assert.Equal(expected[..expectedCount], breaks[..count]);
    }

    [Theory]
    [InlineData(127)]
    [InlineData(128)]
    [InlineData(129)]
    [InlineData(1000)]
    public void FindBreaks_ChineseJapanese_LongRun(int length)
    {
        // Each text is segmented twice: the buffers of the second call can have the content of the first one
        var engine = IcuDictionaryBreakEngine.ChineseJapanese;
        var text = string.Concat(Enumerable.Repeat("東京都に住んでいます", (length / 10) + 1))[..length];
        var shortText = text[..20];
        var breaks = new int[length];
        var shortBreaks = breaks[..engine.FindBreaks(shortText, breaks)];
        Assert.Contains(10, shortBreaks);

        // The breaks of the first sentence are repeated in the others, except in the last one, which can be truncated
        var lastSentence = (length - 1) / 10 * 10;
        int[] sentenceBreaks = [.. shortBreaks.Where(position => position <= 10)];
        var expected = Enumerable.Range(0, lastSentence / 10).SelectMany(i => sentenceBreaks.Select(position => (i * 10) + position)).ToArray();
        for (var i = 0; i < 2; i++)
        {
            var count = engine.FindBreaks(text, breaks);
            Assert.Equal(expected, breaks[..count].Where(position => position <= lastSentence));
            Assert.Throws<ArgumentException>(() => engine.FindBreaks(text, new int[count - 1]));
        }
    }

    [Fact]
    public void GetEngine_InvalidCodePoint()
    {
        Assert.Null(IcuDictionaryBreakEngine.GetEngine(-1));
        Assert.Null(IcuDictionaryBreakEngine.GetEngine(0x110000));
        Assert.False(IcuDictionaryBreakEngine.Thai.Handles(-1));
        Assert.False(IcuDictionaryBreakEngine.ChineseJapanese.Handles(-1));
        Assert.False(IcuDictionaryBreakEngine.ChineseJapanese.Handles(0x110000));
    }

    [Fact]
    public void Engines_HandleDisjointCharacters()
    {
        IcuDictionaryBreakEngine[] engines = [IcuDictionaryBreakEngine.ChineseJapanese, IcuDictionaryBreakEngine.Thai, IcuDictionaryBreakEngine.Lao, IcuDictionaryBreakEngine.Khmer, IcuDictionaryBreakEngine.Burmese];
        for (var codePoint = 0; codePoint <= 0x10FFFF; codePoint++)
        {
            var engine = IcuDictionaryBreakEngine.GetEngine(codePoint);
            foreach (var candidate in engines)
            {
                Assert.Equal(candidate == engine, candidate.Handles(codePoint));
            }
        }
    }

    [Theory]
    [InlineData(IcuWordDictionaryKind.ChineseJapanese)]
    [InlineData(IcuWordDictionaryKind.Thai)]
    [InlineData(IcuWordDictionaryKind.Lao)]
    [InlineData(IcuWordDictionaryKind.Khmer)]
    [InlineData(IcuWordDictionaryKind.Burmese)]
    public void WordDictionary_Load(IcuWordDictionaryKind kind)
    {
        var dictionary = IcuWordDictionary.Get(kind);
        Assert.Same(dictionary, IcuWordDictionary.Get(kind));
        Assert.Equal(kind, dictionary.Kind);
        Assert.True(dictionary.WordCount > 10_000);

        var count = 0;
        string? previous = null;
        foreach (var word in dictionary.EnumerateWords())
        {
            Assert.True(previous is null || string.CompareOrdinal(previous, word) < 0);
            if (count % 97 == 0)
            {
                Assert.True(dictionary.Contains(word));
                Assert.False(dictionary.Contains(word + "a"));
            }

            previous = word;
            count++;
        }

        Assert.Equal(dictionary.WordCount, count);
    }

    [Fact]
    public void WordDictionary_Get_InvalidKind()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => IcuWordDictionary.Get((IcuWordDictionaryKind)5));
    }

    [Fact]
    public void WordDictionary_Contains()
    {
        var thai = IcuWordDictionary.Get(IcuWordDictionaryKind.Thai);
        Assert.False(thai.Contains(""));
        Assert.False(thai.Contains("abc"));
        Assert.False(thai.Contains("ษษษ"));
        Assert.True(thai.TryGetValue("ภาษา", out var value));
        Assert.Equal(0, value);
        Assert.False(thai.Contains("ภาษ" + (char)0xD800));
    }

    [Fact]
    public void WordDictionary_IcuVersion()
    {
        Assert.Matches(@"^[0-9]+\.[0-9]+(\.[0-9]+)?$", IcuWordDictionary.IcuVersion);
    }

    [Fact]
    public void CreateLineBreakDictionary()
    {
        var dictionary = IcuWordDictionary.CreateLineBreakDictionary();
        var expected = 0;
        foreach (var kind in (IcuWordDictionaryKind[])[IcuWordDictionaryKind.Thai, IcuWordDictionaryKind.Lao, IcuWordDictionaryKind.Khmer, IcuWordDictionaryKind.Burmese])
        {
            expected += IcuWordDictionary.Get(kind).WordCount;
        }

        Assert.Equal(expected, dictionary.WordCount);
        Assert.Same(dictionary, IcuWordDictionary.CreateLineBreakDictionary());
        Assert.True(dictionary.Contains("ภาษา"));
        Assert.True(dictionary.Contains("ພາສາ"));

        var text = "ภาษาไทยง่ายนิดเดียว";
        Span<int> breaks = stackalloc int[text.Length];
        var count = dictionary.FindBreaks(text, breaks);
        Assert.Equal([4, 7, 11, 14], breaks[..count].ToArray());
    }

    [Fact]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Generating test inputs, and the fixed seed keeps the cases reproducible.")]
    public void CreateLineBreakDictionary_SameAsTheParsedWords()
    {
        // The dictionary is built from the lists, without the text of the words
        var dictionary = IcuWordDictionary.CreateLineBreakDictionary();
        string[] words = [.. new[] { IcuWordDictionaryKind.Thai, IcuWordDictionaryKind.Lao, IcuWordDictionaryKind.Khmer, IcuWordDictionaryKind.Burmese }.SelectMany(kind => IcuWordDictionary.Get(kind).EnumerateWords())];
        var parsed = LineBreakDictionary.Parse(string.Join('\n', words), new LineBreakDictionaryOptions { MaxInputLength = long.MaxValue, MaxWordCount = int.MaxValue, MaxWordLength = 255 });
        Assert.Equal(parsed.WordCount, dictionary.WordCount);
        Assert.All(words, word => dictionary.Contains(word));

        var random = new Random(42);
        for (var i = 0; i < 20_000; i++)
        {
            var text = string.Concat(Enumerable.Range(0, random.Next(1, 8)).Select(_ => words[random.Next(words.Length)] is var word && random.Next(4) == 0 ? word[..random.Next(1, word.Length + 1)] : word));
            var expected = new int[text.Length];
            var actual = new int[text.Length];
            Assert.Equal(parsed.FindBreaks(text, expected), dictionary.FindBreaks(text, actual));
            Assert.Equal(expected, actual);
            Assert.Equal(parsed.Contains(text), dictionary.Contains(text));
        }
    }

    [Fact]
    public void WordDictionary_ThreadSafe()
    {
        var results = new IcuWordDictionary[8];
        Parallel.For(0, results.Length, i => results[i] = IcuWordDictionary.Get(IcuWordDictionaryKind.Lao));
        foreach (var result in results)
        {
            Assert.Same(results[0], result);
        }
    }

    [Theory]
    [InlineData(IcuWordDictionaryKind.ChineseJapanese)]
    [InlineData(IcuWordDictionaryKind.Thai)]
    [InlineData(IcuWordDictionaryKind.Khmer)]
    public void WordDictionary_LoadCopy(IcuWordDictionaryKind kind)
    {
        // A copy of the resource, as when the resource stream gives no address, has the words of the list read in place
        var resource = typeof(IcuWordDictionary).Assembly.GetManifestResourceStream("Meziantou.Framework.Unicode.Dictionaries." + IcuWordDictionary.GetFileName(kind) + ".dict");
        Assert.IsAssignableTo<UnmanagedMemoryStream>(resource);
        using var stream = new MemoryStream();
        resource.CopyTo(stream);

        var copy = IcuWordDictionary.Load(kind, stream.ToArray());
        var dictionary = IcuWordDictionary.Get(kind);
        Assert.Equal(dictionary.WordCount, copy.WordCount);
        Assert.Equal(dictionary.EnumerateWords(), copy.EnumerateWords());
    }

    [Theory]
    [InlineData(IcuWordDictionaryKind.ChineseJapanese)]
    [InlineData(IcuWordDictionaryKind.Thai)]
    public void WordDictionary_Load_InvalidData(IcuWordDictionaryKind kind)
    {
        var resource = typeof(IcuWordDictionary).Assembly.GetManifestResourceStream("Meziantou.Framework.Unicode.Dictionaries." + IcuWordDictionary.GetFileName(kind) + ".dict");
        using var stream = new MemoryStream();
        resource!.CopyTo(stream);
        var data = stream.ToArray();

        Assert.Throws<InvalidDataException>(() => IcuWordDictionary.Load(kind, []));
        Assert.Throws<InvalidDataException>(() => IcuWordDictionary.Load(kind, data.AsSpan(0, IcuWordDictionary.HeaderSize)));
        Assert.Throws<InvalidDataException>(() => IcuWordDictionary.Load(kind, [(byte)(IcuWordDictionary.FormatVersion + 1), .. data.AsSpan(1)]));
        Assert.Throws<InvalidDataException>(() => IcuWordDictionary.Load(kind, [data[0], 3, .. data.AsSpan(2)]));
        if (kind is IcuWordDictionaryKind.ChineseJapanese)
        {
            // The sections of the trie do not fill the data
            Assert.Throws<InvalidDataException>(() => IcuWordDictionary.Load(kind, data.AsSpan(0, data.Length - 1)));
        }
        else
        {
            // The final node without children is not where the header says
            var invalid = data.ToArray();
            invalid[IcuWordDictionary.DawgLeafPositionOffset]++;
            Assert.Throws<InvalidDataException>(() => IcuWordDictionary.Load(kind, invalid));
        }
    }

    [Theory]
    [InlineData(IcuWordDictionaryKind.ChineseJapanese, "東京都に住んでいます。中华人民共和国𠮟る日本" + "\uD800語")]
    [InlineData(IcuWordDictionaryKind.Thai, "ภาษาไทยง่ายนิดเดียว ก\u200Dรุงเทพ" + "\uDC00ไทย")]
    [InlineData(IcuWordDictionaryKind.Lao, "ພາສາລາວງ່າຍ")]
    [InlineData(IcuWordDictionaryKind.Khmer, "ភាសាខ្មែរ")]
    [InlineData(IcuWordDictionaryKind.Burmese, "မြန်မာဘာသာ")]
    public void WordDictionary_Matches(IcuWordDictionaryKind kind, string text)
    {
        // The words that start at each position are the prefixes that the list contains, with their value
        var dictionary = IcuWordDictionary.Get(kind);
        var codeUnitLengths = new int[20];
        var codePointLengths = new int[20];
        var values = new int[20];
        var found = 0;
        for (var start = 0; start < text.Length; start++)
        {
            var count = dictionary.Matches(text, start, int.MaxValue, codeUnitLengths, codePointLengths, values, out var prefix);
            var expected = new List<(int Length, int Value)>();
            var index = start;
            for (var codePoints = 0; codePoints < prefix; codePoints++)
            {
                IcuWordDictionary.DecodeAt(text, index, out var length);
                index += length;
                if (dictionary.TryGetValue(text.AsSpan(start, index - start), out var value))
                {
                    expected.Add((index - start, value));
                }
            }

            Assert.Equal(expected, Enumerable.Range(0, count).Select(i => (codeUnitLengths[i], values[i])));
            found += count;
        }

        Assert.True(found > 0);
    }
}
