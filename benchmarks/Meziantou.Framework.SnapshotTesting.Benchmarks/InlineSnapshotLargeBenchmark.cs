using BenchmarkDotNet.Attributes;
using Meziantou.Framework.InlineSnapshotTesting;

namespace Meziantou.Framework.SnapshotTesting.Benchmarks;

/// <summary>
/// Measures a passing inline snapshot assertion of a large value (about 1,000 lines), with and without the scrubbers
/// a test commonly adds.
/// </summary>
[MemoryDiagnoser]
public class InlineSnapshotLargeBenchmark
{
    private object _value = null!;
    private InlineSnapshotSettings _settings = null!;
    private string _expected = null!;

    [Params("None", "MachineName", "Regex")]
    public string Scrubber { get; set; } = "None";

    [GlobalSetup]
    public void Setup()
    {
        _value = Enumerable.Range(0, 200).Select(i => new { Id = i, FirstName = "John" + i, LastName = "Doe", Email = $"john{i}@example.com", Age = 20 + (i % 50) }).ToArray();
        _settings = InlineSnapshotSettings.Default with { };
        switch (Scrubber)
        {
            case "MachineName":
                _settings.ScrubMachineName();
                _settings.ScrubUserName();
                break;

            case "Regex":
                _settings.ScrubLinesMatching("^Date: ");
                break;
        }

        _expected = _settings.SnapshotSerializer.Serialize(_value) ?? "";
        foreach (var scrubber in _settings.Scrubbers)
        {
            _expected = scrubber.Scrub(_expected);
        }
    }

    [Benchmark]
    public string? Serialize() => _settings.SnapshotSerializer.Serialize(_value);

    [Benchmark]
    public string? Normalize() => _settings.SnapshotComparer.NormalizeValue(_expected);

    [Benchmark]
    public void Validate() => InlineSnapshot.Validate(_value, _settings, _expected, filePath: "Benchmark.cs", lineNumber: 1);
}
