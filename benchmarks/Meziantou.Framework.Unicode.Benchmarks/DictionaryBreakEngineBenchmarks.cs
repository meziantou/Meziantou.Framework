using BenchmarkDotNet.Attributes;

namespace Meziantou.Framework.UnicodeBenchmarks;

/// <summary>The dictionary break engines of ICU on short runs, so the cost of a call is visible: each phrase of a Thai text, and short Japanese and Chinese sentences.</summary>
[MemoryDiagnoser]
public class DictionaryBreakEngineBenchmarks
{
    private static readonly string[] CjkSentences =
    [
        "東京都に住んでいます",
        "今日は天気がいいですね",
        "日本語の文章を単語に分割する",
        "カタカナの単語とひらがな",
        "コンピューターで仕事をしています",
        "明日の会議は午後三時からです",
        "私は毎朝コーヒーを飲みます",
        "中华人民共和国",
        "我们在北京大学学习中文",
        "今天天气很好",
        "他是一个很有名的科学家",
        "这本书的内容非常有意思",
        "請問火車站在哪裡",
        "我喜歡吃水果和蔬菜",
    ];

    // The run is not normalized: the engine normalizes it to NFKC first
    private static readonly string[] HalfwidthSentences =
    [
        "ｺﾝﾋﾟｭｰﾀｰﾃﾞ仕事ｦｼﾃｲﾏｽ",
        "ｶﾀｶﾅﾉ単語",
        "ﾃﾞｰﾀﾍﾞｰｽｻｰﾊﾞｰ",
        "東京ﾄﾞｰﾑに行きました",
        "ﾌﾟﾛｸﾞﾗﾐﾝｸﾞ言語の勉強",
    ];

    private string[] _thaiPhrases = [];
    private int[] _breaks = [];

    [GlobalSetup]
    public void Setup()
    {
        _thaiPhrases = BenchmarkTexts.Thai.Split([' ', '\n'], StringSplitOptions.RemoveEmptyEntries);
        _breaks = new int[BenchmarkTexts.Thai.Length];
    }

    [Benchmark]
    public int Thai() => FindBreaks(IcuDictionaryBreakEngine.Thai, _thaiPhrases);

    [Benchmark]
    public int ChineseJapanese() => FindBreaks(IcuDictionaryBreakEngine.ChineseJapanese, CjkSentences);

    [Benchmark]
    public int ChineseJapaneseHalfwidth() => FindBreaks(IcuDictionaryBreakEngine.ChineseJapanese, HalfwidthSentences);

    private int FindBreaks(IcuDictionaryBreakEngine engine, string[] texts)
    {
        var count = 0;
        foreach (var text in texts)
        {
            count += engine.FindBreaks(text, _breaks);
        }

        return count;
    }
}
