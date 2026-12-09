using BenchmarkDotNet.Attributes;
using Meziantou.Framework.Markdown;

namespace Meziantou.Framework.HtmlToMarkdownBenchmarks;

/// <summary>Converts HTML documents, as produced by a Markdown renderer, to Markdown.</summary>
[MemoryDiagnoser]
public class HtmlToMarkdownBenchmark
{
    private string _html = "";

    [Params("Readme", "Docs")]
    public string Document { get; set; } = "";

    [GlobalSetup]
    public void Setup()
    {
        _html = Document switch
        {
            // The readme of the repository (about 80 KB of HTML): a GFM table with one row per package, many links and paragraphs
            "Readme" => MarkdownConverter.ToHtml(ReadResource("Readme.md"), MarkdownParseOptions.GitHubFlavored),

            // The pages of two sections of the documentation (about 150 KB of HTML): prose, code blocks, lists, tables and links
            "Docs" => MarkdownConverter.ToHtml(ReadDocumentation(), MarkdownParseOptions.GitHubFlavored),
            _ => throw new InvalidOperationException(),
        };
    }

    [Benchmark]
    public string Convert() => HtmlToMarkdown.Convert(_html);

    private static string ReadDocumentation()
    {
        var names = typeof(HtmlToMarkdownBenchmark).Assembly.GetManifestResourceNames()
            .Where(name => name.StartsWith("Docs/", StringComparison.Ordinal))
            .Order(StringComparer.Ordinal);
        return string.Join("\n\n", names.Select(ReadResource));
    }

    private static string ReadResource(string name)
    {
        using var stream = typeof(HtmlToMarkdownBenchmark).Assembly.GetManifestResourceStream(name)!;
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }
}
