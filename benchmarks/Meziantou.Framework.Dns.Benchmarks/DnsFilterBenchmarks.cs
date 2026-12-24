using System.Text;
using BenchmarkDotNet.Attributes;
using Meziantou.Framework.DnsFilter;

namespace Meziantou.Framework.Dns.Benchmarks;

/// <summary>Loads a large filter list and builds the matching engine from it.</summary>
[MemoryDiagnoser]
public class DnsFilterBenchmarks
{
    private const int RuleCount = 300_000;

    private string _adBlockList = null!;
    private string _adBlockListWithBadFilter = null!;
    private string _hostsList = null!;
    private DnsFilterEngine _hostsEngine = null!;
    private string _blockedDomain = null!;

    [GlobalSetup]
    public void Setup()
    {
        var domains = CreateDomains(RuleCount);
        _adBlockList = string.Join('\n', domains.Select(domain => "||" + domain + "^"));
        _adBlockListWithBadFilter = _adBlockList + "\n||" + domains[RuleCount / 2] + "^$badfilter";
        _hostsList = string.Join('\n', domains.Select(domain => "0.0.0.0 " + domain));
        _hostsEngine = Load(_hostsList, DnsFilterListFormat.Hosts);
        _blockedDomain = domains[RuleCount / 2];
    }

    [Benchmark]
    public DnsFilterEngine LoadAdBlock() => Load(_adBlockList, DnsFilterListFormat.AdBlock);

    [Benchmark]
    public DnsFilterEngine LoadAdBlockWithBadFilter() => Load(_adBlockListWithBadFilter, DnsFilterListFormat.AdBlock);

    [Benchmark]
    public DnsFilterEngine LoadHosts() => Load(_hostsList, DnsFilterListFormat.Hosts);

    [Benchmark]
    public DnsFilterResult EvaluateNotMatched() => _hostsEngine.Evaluate("www.some-website.example.org");

    [Benchmark]
    public DnsFilterResult EvaluateBlocked() => _hostsEngine.Evaluate(_blockedDomain);

    private static DnsFilterEngine Load(string list, DnsFilterListFormat format)
    {
        var ruleSet = new DnsFilterRuleSet();
        ruleSet.AddFromList(list, format);
        return new DnsFilterEngine(ruleSet);
    }

    /// <summary>Creates distinct domains shaped like the entries of real blocklists.</summary>
    internal static string[] CreateDomains(int count)
    {
        string[] tlds = ["com", "net", "org", "io", "info", "xyz"];
        var state = 0x2545F4914F6CDD1DUL;
        var domains = new string[count];
        var builder = new StringBuilder();
        for (var i = 0; i < count; i++)
        {
            builder.Clear();
            var labels = 1 + Next(ref state, 2);
            for (var label = 0; label < labels; label++)
            {
                var length = 3 + Next(ref state, 9);
                for (var j = 0; j < length; j++)
                {
                    builder.Append((char)('a' + Next(ref state, 26)));
                }

                builder.Append('.');
            }

            builder.Append("site").Append(i.ToString(System.Globalization.CultureInfo.InvariantCulture)).Append('.').Append(tlds[i % tlds.Length]);
            domains[i] = builder.ToString();
        }

        return domains;
    }

    /// <summary>A deterministic xorshift generator, so that every run loads the same list.</summary>
    private static int Next(ref ulong state, int maxValue)
    {
        state ^= state << 13;
        state ^= state >> 7;
        state ^= state << 17;
        return (int)(state % (ulong)maxValue);
    }
}
