using BenchmarkDotNet.Attributes;

namespace Meziantou.Framework.SyntaxHighlighting.Benchmarks;

/// <summary>
/// Highlights JSON files with LF, CRLF and mixed line endings: CRLF input is normalized before tokenizing and restored in the HTML.
/// </summary>
[MemoryDiagnoser]
public class LineEndingBenchmarks
{
    private string _text = null!;

    /// <summary>json is a 46 KB file; large-json is a 140 KB file.</summary>
    [Params("json", "large-json")]
    public string Input { get; set; } = null!;

    [Params("LF", "CRLF", "Mixed")]
    public string LineEndings { get; set; } = null!;

    [GlobalSetup]
    public void Setup()
    {
        var text = Samples.Get(Input).Replace("\r\n", "\n", StringComparison.Ordinal);
        _text = LineEndings switch
        {
            "CRLF" => text.Replace("\n", "\r\n", StringComparison.Ordinal),
            "Mixed" => ToMixedLineEndings(text),
            _ => text,
        };

        // Compile the grammar outside of the measurement.
        SyntaxHighlighter.Highlight(_text, "json");
    }

    [Benchmark]
    public string Highlight() => SyntaxHighlighter.Highlight(_text, "json");

    // CRLF on every other line.
    private static string ToMixedLineEndings(string text)
    {
        var result = new StringBuilder(text.Length + (text.Length / 32));
        var isCrLf = false;
        foreach (var c in text)
        {
            if (c is '\n')
            {
                if (isCrLf)
                {
                    result.Append('\r');
                }

                isCrLf = !isCrLf;
            }

            result.Append(c);
        }

        return result.ToString();
    }
}
