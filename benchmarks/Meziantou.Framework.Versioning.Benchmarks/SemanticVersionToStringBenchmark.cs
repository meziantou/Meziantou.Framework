using BenchmarkDotNet.Attributes;

namespace Meziantou.Framework.Versioning.Benchmarks;

[MemoryDiagnoser]
public class SemanticVersionToStringBenchmark
{
    private readonly SemanticVersion[] _versions =
    [
        SemanticVersion.Parse("1.2.3"),
        SemanticVersion.Parse("10.20.30"),
        SemanticVersion.Parse("1.0.0-alpha.1"),
        SemanticVersion.Parse("2.3.4-beta.2+build.5"),
        SemanticVersion.Parse("0.0.1-rc.1.2.3"),
    ];

    [Benchmark]
    public int ToStringAll()
    {
        var length = 0;
        foreach (var version in _versions)
        {
            length += version.ToString().Length;
        }

        return length;
    }
}
