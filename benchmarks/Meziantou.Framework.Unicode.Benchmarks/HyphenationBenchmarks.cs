using BenchmarkDotNet.Attributes;

namespace Meziantou.Framework.UnicodeBenchmarks;

/// <summary>The hyphenation of the words of a text with the patterns of hyph-utf8 and with the compiled dictionary, and the parsing of the patterns.</summary>
[MemoryDiagnoser]
public class HyphenationBenchmarks
{
    private string _patterns = "";
    private Hyphenator _hyphenator = null!;
    private Hyphenator _dictionary = null!;
    private string[] _words = [];
    private int[] _breaks = [];

    [Params("English", "French")]
    public string Text { get; set; } = "English";

    [GlobalSetup]
    public void Setup()
    {
        _patterns = File.ReadAllText(Path.Combine(Path.GetDirectoryName(typeof(HyphenationBenchmarks).Assembly.Location)!, "hyphenation", Text is "English" ? "hyph-en-us.tex" : "hyph-fr.tex"));
        _hyphenator = Hyphenator.Parse(_patterns);

        var registry = new HyphenatorRegistry();
        HyphenationDictionaries.Register(registry);
        _dictionary = registry.Get(Text is "English" ? "en-us" : "fr")!;

        var text = BenchmarkTexts.Get(Text);
        var words = new List<string>();
        var enumerator = Unicode.EnumerateWordBoundaries(text);
        while (enumerator.MoveNext())
        {
            if (enumerator.CurrentKind is UnicodeWordKind.Letter)
            {
                words.Add(text[enumerator.Current]);
            }
        }

        _words = [.. words];
        _breaks = new int[words.Max(word => word.Length)];
    }

    [Benchmark]
    public int Hyphenate() => Hyphenate(_hyphenator);

    [Benchmark]
    public int Hyphenate_Dictionary() => Hyphenate(_dictionary);

    private int Hyphenate(Hyphenator hyphenator)
    {
        var count = 0;
        foreach (var word in _words)
        {
            count += hyphenator.Hyphenate(word, _breaks);
        }

        return count;
    }

    [Benchmark]
    public int Parse() => Hyphenator.Parse(_patterns).PatternCount;
}
