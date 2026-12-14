using BenchmarkDotNet.Attributes;

namespace Meziantou.Framework.Uri.Benchmarks;

[MemoryDiagnoser]
public class PublicSuffixListBenchmark
{
    // A lower-case domain, a mixed-case domain, and a domain that matches a private rule
    [Params("www.example.co.uk", "WWW.Example.COM", "a.b.c.blogspot.com")]
    public string Domain { get; set; } = null!;

    [Benchmark]
    public string? GetRegistrableDomain() => PublicSuffixList.GetRegistrableDomain(Domain);

    [Benchmark]
    public string? GetPublicSuffix() => PublicSuffixList.GetPublicSuffix(Domain);

    [Benchmark]
    public bool IsPublicSuffix() => PublicSuffixList.IsPublicSuffix(Domain);

    [Benchmark]
    public bool TryGetDomainInfo() => PublicSuffixList.TryGetDomainInfo(Domain, out _);
}
