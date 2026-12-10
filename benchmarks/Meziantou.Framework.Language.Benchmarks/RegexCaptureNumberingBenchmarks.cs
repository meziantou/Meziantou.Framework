using BenchmarkDotNet.Attributes;
using Meziantou.Framework.Language.Regex;

namespace Meziantou.Framework.Language.Benchmarks;

/// <summary>
/// Parsing patterns with and without groups, in every dialect. A pattern without a <c>(</c> declares no group, so the
/// pass that numbers the groups before the real parse has nothing to find.
/// </summary>
[MemoryDiagnoser]
public class RegexCaptureNumberingBenchmarks
{
    private string _pattern = "";
    private RegexDialect _dialect = RegexDialect.Net;
    private bool _literal;

    [Params("Net-NoGroup", "Net-Groups", "Pcre-NoGroup", "Pcre-Groups", "JavaScriptLiteral-NoGroup", "JavaScriptLiteral-Groups", "PosixBasic-NoGroup", "PosixBasic-Groups")]
    public string Pattern { get; set; } = "";

    [GlobalSetup]
    public void Setup()
    {
        (_pattern, _dialect, _literal) = Pattern switch
        {
            "Net-NoGroup" => (@"^[A-Za-z0-9._%+-]+@[A-Za-z0-9.-]+\.[A-Za-z]{2,}$", RegexDialect.Net, false),
            "Net-Groups" => (@"^(?<user>[A-Za-z0-9._%+-]+)@([A-Za-z0-9.-]+)\.(?:[A-Za-z]{2,})$", RegexDialect.Net, false),
            "Pcre-NoGroup" => (@"\b\w+\s*=\s*\d{1,5}\b|\bnone\b", RegexDialect.PcrePerl, false),
            "Pcre-Groups" => (@"\b(\w+)\s*=\s*(?<value>\d{1,5})\b|\bnone\b", RegexDialect.PcrePerl, false),
            "JavaScriptLiteral-NoGroup" => (@"/^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}Z$/gu", RegexDialect.JavaScript, true),
            "JavaScriptLiteral-Groups" => (@"/^(\d{4})-(?<month>\d{2})-(\d{2})T\d{2}:\d{2}:\d{2}Z$/gu", RegexDialect.JavaScript, true),
            "PosixBasic-NoGroup" => (@"^[[:alpha:]_][[:alnum:]_]*\.txt$", RegexDialect.PosixBasic, false),
            "PosixBasic-Groups" => (@"^\([[:alpha:]_][[:alnum:]_]*\)\.\(txt\)$", RegexDialect.PosixBasic, false),
            _ => throw new InvalidOperationException($"Unknown pattern '{Pattern}'."),
        };
    }

    [Benchmark]
    public RegexSyntaxTree Parse() => _literal ? RegexSyntaxTree.ParseJavaScriptLiteral(_pattern) : RegexSyntaxTree.ParseText(_pattern, _dialect);
}
