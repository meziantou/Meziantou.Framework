using System.Globalization;
using System.Text;
using BenchmarkDotNet.Attributes;
using Meziantou.Framework.Language.Regex;

namespace Meziantou.Framework.Language.Benchmarks;

/// <summary>Parsing PCRE patterns whose lookbehinds reference groups, whose lengths the parser measures.</summary>
[MemoryDiagnoser]
public class RegexLookbehindBenchmarks
{
    private string _pattern = "";

    /// <summary>
    /// <c>Chained-N</c> is <c>(a)(\1\1)(\2\2)...(\N\N)(?&lt;=\N)</c>: each group references the previous one twice.
    /// <c>Ordinary</c> is a date pattern with a lookbehind over named references and a subroutine call.
    /// </summary>
    [Params("Chained-10", "Chained-18", "Chained-22", "Ordinary")]
    public string Pattern { get; set; } = "";

    [GlobalSetup]
    public void Setup()
    {
        _pattern = Pattern switch
        {
            "Ordinary" => @"^(?<year>\d{4})-(?<month>\d{2})-(\d{2})(?<=\k<year>-\g{month}-(?3))T(?:[01]\d|2[0-3]):[0-5]\d(?<![^\w]\d)$",
            _ => CreateChainedPattern(int.Parse(Pattern.AsSpan("Chained-".Length), CultureInfo.InvariantCulture)),
        };
    }

    [Benchmark]
    public RegexSyntaxTree Parse() => RegexSyntaxTree.ParseText(_pattern, RegexDialect.PcrePerl);

    private static string CreateChainedPattern(int groups)
    {
        var builder = new StringBuilder("(a)");
        for (var i = 2; i <= groups; i++)
        {
            builder.Append(CultureInfo.InvariantCulture, $@"(\{i - 1}\{i - 1})");
        }

        builder.Append(CultureInfo.InvariantCulture, $@"(?<=\{groups})");
        return builder.ToString();
    }
}
