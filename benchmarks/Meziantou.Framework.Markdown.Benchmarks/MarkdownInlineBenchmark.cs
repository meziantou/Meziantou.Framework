using BenchmarkDotNet.Attributes;

namespace Meziantou.Framework.Markdown.Benchmarks;

/// <summary>Converts documents that repeat a construct: each one measures a part of the parser.</summary>
[MemoryDiagnoser]
public class MarkdownInlineBenchmark
{
    private string _text = "";

    [Params("NestedEmphasis", "ClosedDelimiters", "EntitiesAndTags", "NonAsciiPunctuation", "SymbolsNextToEmphasis", "NonAsciiText", "UnmatchedDelimiters", "UnmatchedDelimitersAndBrackets", "LinksAfterImageBrackets", "LongDefinition", "LinkLabels", "NonAsciiLinkDestinations", "TabsAndLazyContinuations", "Blocks")]
    public string Document { get; set; } = "";

    [GlobalSetup]
    public void Setup() => _text = CreateText(Document);

    [Benchmark]
    public string ToHtml() => MarkdownConverter.ToHtml(_text);

    private static string CreateText(string document) => document switch
    {
        "NestedEmphasis" => Repeat("***a** b* **c *d* e** *f**g**h* foo*bar* 5*6*78\n\n", 200),
        "ClosedDelimiters" => Repeat(Repeat("_a ", 20) + Repeat("b* b_ ", 20) + "c\n\n", 100),
        "EntitiesAndTags" => Repeat("\\*a\\* &amp; &copy; &#35; &#0; &MadeUpEntity; <b class=\"x\">html</b> `` a`b ``\n\n", 200),
        "NonAsciiPunctuation" => Repeat("**「強調」**です *a*。\n\n", 200),
        "SymbolsNextToEmphasis" => Repeat("*$*alpha. *£*bravo.\n\n", 200),
        "NonAsciiText" => Repeat("Le café où l'été 日本語 **naïve** Straße.\n\n", 200),
        "UnmatchedDelimiters" => Repeat("*a _b ", 1_000),
        "UnmatchedDelimitersAndBrackets" => Repeat("*a _b [c ", 1_000),
        "LinksAfterImageBrackets" => Repeat("![", 2_000) + Repeat("[a](b)", 2_000),
        "LongDefinition" => "[a]: /" + new string('x', 400) + "\n\n" + Repeat("[a]\n", 200),
        "LinkLabels" => string.Concat(Enumerable.Range(0, 1_000).Select(i => $"[Ünï Çödé É{i}]: /u{i}\n")) + "\n" + string.Concat(Enumerable.Range(0, 1_000).Select(i => $"[ünï çödé é{i}]\n")),
        "NonAsciiLinkDestinations" => Repeat("[a](https://example.com/é/日本)\n\n", 200),
        "TabsAndLazyContinuations" => Repeat("-\ta\n\n\t\tb\n\n> c\nd\n\n", 100),
        "Blocks" => Repeat("# Title\n\nSome *text* with a [link](https://example.com/a) and `code`.\n\n- one\n- two\n- three\n\n```cs\nvar a = 1 < 2;\n```\n\n> quote\n\n", 100),
        _ => throw new InvalidOperationException($"Unknown document '{document}'."),
    };

    private static string Repeat(string text, int count) => string.Concat(Enumerable.Repeat(text, count));
}
