namespace Meziantou.Framework.Toml.Benchmarks;

internal static class BenchmarkModels
{
    internal sealed class BenchmarkConfig
    {
        public string? Title { get; set; }

        public long Version { get; set; }

        public bool Enabled { get; set; }

        public DateTimeOffset Created { get; set; }

        public BenchmarkServer? Server { get; set; }

        public List<BenchmarkPackage>? Packages { get; set; }
    }

    internal sealed class BenchmarkServer
    {
        public string? Host { get; set; }

        public int Port { get; set; }

        public double Timeout { get; set; }

        public List<string>? Tags { get; set; }

        public Dictionary<string, object>? Limits { get; set; }
    }

    internal sealed class BenchmarkPackage
    {
        public string? Name { get; set; }

        public string? Version { get; set; }

        public long Downloads { get; set; }

        public double Rating { get; set; }

        public bool Stable { get; set; }

        public DateOnly Released { get; set; }

        public List<string>? Authors { get; set; }

        public string? Description { get; set; }

        public Dictionary<string, string>? Dependencies { get; set; }

        public BenchmarkMetadata? Metadata { get; set; }
    }

    internal sealed class BenchmarkMetadata
    {
        public string? Category { get; set; }

        public int Score { get; set; }
    }

    internal sealed class BenchmarkServerList
    {
        public string? Title { get; set; }

        public bool Enabled { get; set; }

        public double Ratio { get; set; }

        public List<string>? Tags { get; set; }

        public List<BenchmarkServerListItem>? Servers { get; set; }
    }

    internal sealed class BenchmarkServerListItem
    {
        public string? Host { get; set; }

        public int Port { get; set; }

        public string? Description { get; set; }
    }

    // The same keys, read through the constructors (the other keys are skipped)
    internal sealed record BenchmarkRecordConfig(string? Title, long Version, bool Enabled, DateTimeOffset Created, List<BenchmarkPackageRecord>? Packages);

    internal sealed record BenchmarkPackageRecord(string? Name, string? Version, long Downloads, double Rating, bool Stable, DateOnly Released, List<string>? Authors, string? Description, Dictionary<string, string>? Dependencies);
}
