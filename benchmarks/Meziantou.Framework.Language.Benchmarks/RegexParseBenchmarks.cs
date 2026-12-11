using BenchmarkDotNet.Attributes;
using Meziantou.Framework.Language.Regex;

namespace Meziantou.Framework.Language.Benchmarks;

/// <summary>
/// Parses a handful of everyday patterns: most of their tokens are one character, such as <c>(</c>, <c>|</c>,
/// <c>*</c> or a literal, or an escape such as <c>\d</c>.
/// </summary>
[MemoryDiagnoser]
public class RegexParseBenchmarks
{
    private static readonly string[] Patterns =
    [
        @"^(?<year>\d{4})-(?<month>0[1-9]|1[0-2])-(?<day>0[1-9]|[12]\d|3[01])T(?<hour>[01]\d|2[0-3]):(?<minute>[0-5]\d):(?<second>[0-5]\d)(?:\.\d+)?(?:Z|[+-](?:[01]\d|2[0-3]):[0-5]\d)$",
        @"^[a-zA-Z0-9.!#$%&'*+/=?^_`{|}~-]+@[a-zA-Z0-9](?:[a-zA-Z0-9-]{0,61}[a-zA-Z0-9])?(?:\.[a-zA-Z0-9](?:[a-zA-Z0-9-]{0,61}[a-zA-Z0-9])?)*$",
        @"^(?<scheme>https?|ftp)://(?:(?<user>[^:@/\s]+)(?::(?<password>[^@/\s]*))?@)?(?<host>[^:/?#\s]+)(?::(?<port>\d{1,5}))?(?<path>/[^?#\s]*)?(?:\?(?<query>[^#\s]*))?(?:#(?<fragment>\S*))?$",
        "The quick brown fox jumps over the lazy dog, then runs back home before the sun goes down",
        @"^\s*(?:(?:public|private|protected|internal|static|async|virtual|override|sealed|abstract)\s+)*(?<returnType>[\w.<>\[\],?]+)\s+(?<name>\w+)\s*(?:<[^>]+>)?\s*\((?<parameters>[^)]*)\)\s*(?:where\s+\w+\s*:\s*[\w,\s<>]+)?\s*[{;]?$",
    ];

    private RegexDialect _dialect = RegexDialect.Net;

    [Params("Net", "PcrePerl", "JavaScript")]
    public string Dialect { get; set; } = "Net";

    [GlobalSetup]
    public void Setup()
    {
        _dialect = Dialect switch
        {
            "Net" => RegexDialect.Net,
            "PcrePerl" => RegexDialect.PcrePerl,
            "JavaScript" => RegexDialect.JavaScript,
            _ => throw new InvalidOperationException($"Unknown dialect '{Dialect}'"),
        };

        // The patterns are valid, so the benchmark measures the common path rather than error recovery
        foreach (var pattern in Patterns)
        {
            if (!RegexSyntaxTree.ParseText(pattern, _dialect).GetDiagnostics().IsEmpty)
                throw new InvalidOperationException($"The pattern '{pattern}' has diagnostics in {Dialect}");
        }
    }

    [Benchmark]
    public int Parse()
    {
        var length = 0;
        foreach (var pattern in Patterns)
        {
            length += RegexSyntaxTree.ParseText(pattern, _dialect).GetRoot().FullSpan.Length;
        }

        return length;
    }
}
