using System.Text;
using BenchmarkDotNet.Attributes;
using Meziantou.Framework.InlineSnapshotTesting;

namespace Meziantou.Framework.SnapshotTesting.Benchmarks;

/// <summary>
/// Measures an inline snapshot assertion that fails and rewrites the source file with
/// <see cref="InlineSnapshotTesting.SnapshotUpdateStrategy.OverwriteWithoutFailure"/>, in a test file of a realistic size. Each call swaps
/// the snapshot between two values, so every call edits the file.
/// </summary>
[MemoryDiagnoser]
public class InlineSnapshotUpdateBenchmark
{
    private const string ValueA = "FirstName: John\nLastName: Doe";
    private const string ValueB = "FirstName: Jane\nLastName: Smith";

    private InlineSnapshotSettings _settings = null!;
    private string _sourceFilePath = null!;
    private int _lineNumber;
    private bool _isA;

    /// <summary>Number of test methods in the source file.</summary>
    [Params(10, 300)]
    public int MethodCount { get; set; }

    [GlobalSetup]
    public void Setup()
    {
        var directory = Path.Combine(Path.GetTempPath(), "Meziantou.Framework.SnapshotTesting.Benchmarks", $"InlineUpdate{MethodCount}");
        Directory.CreateDirectory(directory);
        _sourceFilePath = Path.Combine(directory, "Tests.cs");

        var sb = new StringBuilder();
        sb.Append("using Meziantou.Framework.InlineSnapshotTesting;\n\nnamespace Sample;\n\npublic sealed class Tests\n{\n");
        for (var i = 0; i < MethodCount; i++)
        {
            sb.Append("    [Fact]\n");
            sb.Append("    public void Test").Append(i).Append("()\n    {\n");
            sb.Append("        var data = new { FirstName = \"John\", LastName = \"Doe\", Index = ").Append(i).Append(" };\n");
            sb.Append("        InlineSnapshot.Validate(data, \"\"\"\n            FirstName: John\n            LastName: Doe\n            Index: ").Append(i).Append("\n            \"\"\");\n");
            sb.Append("    }\n\n");
        }

        // The call to update, in the method named like the benchmark method so the caller member is found
        sb.Append("    public void Update()\n    {\n");
        _lineNumber = sb.ToString().Count(c => c == '\n') + 2;
        sb.Append("        var data = new { FirstName = \"John\", LastName = \"Doe\" };\n");
        sb.Append("        InlineSnapshot.Validate(data, settings, \"\"\"\n            FirstName: John\n            LastName: Doe\n            \"\"\");\n");
        sb.Append("    }\n}\n");
        File.WriteAllText(_sourceFilePath, sb.ToString());
        _isA = true;

        _settings = InlineSnapshotSettings.Default with
        {
            AutoDetectContinuousEnvironment = false,
            SnapshotUpdateStrategy = InlineSnapshotTesting.SnapshotUpdateStrategy.OverwriteWithoutFailure,
            ValidateSourceFilePathUsingPdbInfoWhenAvailable = false,
            SnapshotSerializer = new StringSerializer(),
        };
    }

    [Benchmark]
    public void Update()
    {
        var (subject, expected) = _isA ? (ValueB, ValueA) : (ValueA, ValueB);
        _isA = !_isA;
        InlineSnapshot.Validate(subject, _settings, expected, _sourceFilePath, _lineNumber);
    }

    private sealed class StringSerializer : InlineSnapshotTesting.Serialization.SnapshotSerializer
    {
        public override string? Serialize(object? value) => (string?)value;
    }
}
