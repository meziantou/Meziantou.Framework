using BenchmarkDotNet.Attributes;
using Meziantou.Framework.WebPlatform.Dom;

namespace Meziantou.Framework.WebPlatform.Benchmarks;

/// <summary>
/// Writes a document with many calls of <c>document.write()</c>: the long tokens (24,000 characters) are continued by each call,
/// and the tokenizer stops at the end of each of them.
/// </summary>
[MemoryDiagnoser]
public class DocumentWriteBenchmarks
{
    private const int TokenLength = 24_000;

    private string _html = "";
    private string[] _chunks = [];

    [Params("Textarea", "Text", "Cdata", "Script", "NonAscii", "AttributeWithReferences", "Comment", "Attribute", "Article")]
    public string Content { get; set; } = "";

    [GlobalSetup]
    public void Setup()
    {
        var (body, chunkLength) = Content switch
        {
            "Textarea" => ("<textarea>" + Repeat("&l") + "</textarea>", 10),
            "Text" => ("<p>" + Repeat("&notit") + "</p>", 10),
            "Cdata" => ("<svg><![CDATA[" + Repeat("] ") + "]]></svg>", 10),
            "Script" => ("<script><!--" + Repeat("- ") + "--></script>", 10),
            "NonAscii" => (string.Concat(Enumerable.Repeat("<p>日本語のテキスト éàü Привет мир 😀</p>\n", 100)), 3),
            "AttributeWithReferences" => ("<p title=\"" + Repeat("&a") + "\">x</p>", 10),
            "Comment" => ("<!--" + Repeat("- ") + "-->", 10),
            "Attribute" => ("<p title=\"" + Repeat("a") + "\">x</p>", 10),
            "Article" => (string.Concat(Enumerable.Repeat("<h2 class=\"title\">A heading</h2><p>Some text with a <a href=\"https://example.com/page?id=1&amp;b=2\">link</a> and <b>bold</b> words, enough to fill a paragraph.</p>\n", 100)), 100),
            _ => throw new InvalidOperationException(),
        };

        _html = "<!DOCTYPE html><html><head><title>Title</title></head><body>" + body + "</body></html>";
        _chunks = _html.Chunk(chunkLength).Select(chunk => new string(chunk)).ToArray();
    }

    private static string Repeat(string value) => string.Concat(Enumerable.Repeat(value, TokenLength / value.Length));

    [Benchmark]
    public Document Write()
    {
        var document = HtmlDocumentParser.ParseDocument("");
        document.Open();
        foreach (var chunk in _chunks)
        {
            document.Write(chunk);
        }

        document.Close();
        return document;
    }

    [Benchmark]
    public Document ParseAtOnce() => HtmlDocumentParser.ParseDocument(_html);
}
