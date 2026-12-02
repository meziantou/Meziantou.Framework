using BenchmarkDotNet.Attributes;
using Meziantou.Framework;
using Meziantou.Framework.SnapshotTesting;

namespace Meziantou.Framework.SnapshotTesting.Benchmarks;

/// <summary>
/// Measures an end-to-end <see cref="Snapshot.Validate(object?, SnapshotType?, SnapshotSettings?, string?, int, string?)"/>
/// call whose snapshot already matches. This is the path every passing snapshot test takes.
/// </summary>
[MemoryDiagnoser]
public class SnapshotValidateBenchmark
{
    private readonly object _value = new { FirstName = "John", LastName = "Doe", Age = 42 };
    private SnapshotSettings _settings = null!;
    private SnapshotSettings _defaultNamingSettings = null!;
    private SnapshotTestContext _testContext = null!;
    private string _sourceFilePath = null!;

    /// <summary>Number of unrelated snapshots sitting in the same <c>__snapshots__</c> folder.</summary>
    [Params(0, 100)]
    public int SiblingSnapshotCount { get; set; }

    [GlobalSetup]
    public void Setup()
    {
        var directory = Path.Combine(Path.GetTempPath(), "Meziantou.Framework.SnapshotTesting.Benchmarks", $"Validate{SiblingSnapshotCount}");
        if (Directory.Exists(directory))
        {
            Directory.Delete(directory, recursive: true);
        }

        Directory.CreateDirectory(directory);
        _sourceFilePath = Path.Combine(directory, "Source.cs");
        File.WriteAllText(_sourceFilePath, "");

        var snapshotDirectory = Path.Combine(directory, "__snapshots__");
        Directory.CreateDirectory(snapshotDirectory);
        for (var i = 0; i < SiblingSnapshotCount; i++)
        {
            File.WriteAllText(Path.Combine(snapshotDirectory, $"Sibling{i}.verified.txt"), "sibling");
        }

        var snapshotPath = FullPath.FromPath(Path.Combine(snapshotDirectory, "Benchmark.verified.txt"));
        _settings = new SnapshotSettings
        {
            AutoDetectContinuousEnvironment = false,
            SnapshotPathStrategy = _ => snapshotPath,
            SnapshotUpdateStrategy = SnapshotUpdateStrategy.OverwriteWithoutFailure,
        };

        _defaultNamingSettings = new SnapshotSettings
        {
            AutoDetectContinuousEnvironment = false,
            SnapshotUpdateStrategy = SnapshotUpdateStrategy.OverwriteWithoutFailure,
        };

        // What a test framework such as xUnit v3 exposes, so the call stack is not walked.
        _testContext = new SnapshotTestContext("ValidateWithDefaultNaming(value: 42)")
        {
            ClassName = nameof(SnapshotValidateBenchmark),
            MethodName = nameof(ValidateWithDefaultNaming),
        };

        // Create the verified snapshots so the benchmark measures the matching path.
        Validate();
        ValidateWithDefaultNaming();
        _settings.SnapshotUpdateStrategy = SnapshotUpdateStrategy.Disallow;
        _defaultNamingSettings.SnapshotUpdateStrategy = SnapshotUpdateStrategy.Disallow;
    }

    [Benchmark(Baseline = true)]
    public void Validate() => Snapshot.Validate(_value, type: null, _settings, _sourceFilePath, callerLineNumber: 1, callerMemberName: nameof(Validate));

    /// <summary>
    /// Same assertion with the default path and naming strategies and the names a test framework provides, which is
    /// what a test does unless it configures the snapshot path.
    /// </summary>
    [Benchmark]
    public void ValidateWithDefaultNaming() => SnapshotEngine.Validate(type: null, _value, _defaultNamingSettings, _sourceFilePath, lineNumber: 1, nameof(ValidateWithDefaultNaming), _testContext);
}
