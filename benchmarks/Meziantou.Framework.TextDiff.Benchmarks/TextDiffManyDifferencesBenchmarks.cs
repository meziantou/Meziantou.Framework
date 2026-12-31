using System.Globalization;
using BenchmarkDotNet.Attributes;

namespace Meziantou.Framework.Benchmarks;

/// <summary>Line diffs with the default options, from identical texts to texts without a common line.</summary>
[MemoryDiagnoser]
[System.Diagnostics.CodeAnalysis.SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded benchmark inputs.")]
public class TextDiffManyDifferencesBenchmarks
{
    private string _oldText = "";
    private string _newText = "";

    [Params(Scenario.MovedBlankLines, Scenario.RepeatedLines, Scenario.CompletelyDifferent, Scenario.ManyChanges, Scenario.SourceCode, Scenario.MovedBlock, Scenario.FewChanges, Scenario.Identical, Scenario.SmallTexts)]
    public Scenario Texts { get; set; }

    [GlobalSetup]
    public void Setup()
    {
        var random = new Random(42);
        var (oldLines, newLines) = Texts switch
        {
            Scenario.MovedBlankLines => ([.. CreateBlankLines(1000), .. CreateLines(1000, 1000)], [.. CreateLines(1000, 1000), .. CreateBlankLines(1000)]),
            Scenario.RepeatedLines => (CreateRepeatedLines(random, 1000, blankLineRatio: 4), CreateRepeatedLines(random, 1000, blankLineRatio: 3)),
            Scenario.CompletelyDifferent => (CreateLines(0, 500).Select(line => "old " + line).ToArray(), CreateLines(0, 500).Select(line => "new " + line).ToArray()),
            Scenario.ManyChanges => (CreateLines(0, 1000), ChangeOneLineIn(CreateLines(0, 1000), 3)),
            Scenario.SourceCode => CreateSourceCode(random, 2000),
            Scenario.MovedBlock => (CreateLines(0, 1000), [.. CreateLines(300, 700), .. CreateLines(0, 300)]),
            Scenario.FewChanges => (CreateLines(0, 2000), ChangeOneLineIn(CreateLines(0, 2000), 100)),
            Scenario.Identical => (CreateLines(0, 2000), CreateLines(0, 2000)),
            Scenario.SmallTexts => (CreateLines(0, 12), ChangeOneLineIn(CreateLines(0, 12), 5)),
            _ => throw new InvalidOperationException($"Unknown scenario: {Texts}"),
        };

        _oldText = string.Concat(oldLines.Select(line => line + "\n"));
        _newText = string.Concat(newLines.Select(line => line + "\n"));
    }

    [Benchmark]
    public TextDiffResult Lines() => TextDiff.ComputeDiff(_oldText, _newText);

    private static string[] CreateBlankLines(int count) => Enumerable.Repeat("", count).ToArray();

    private static string[] CreateLines(int start, int count)
        => Enumerable.Range(start, count).Select(i => "The line number " + i.ToString(CultureInfo.InvariantCulture)).ToArray();

    private static string[] CreateRepeatedLines(Random random, int count, int blankLineRatio)
        => Enumerable.Range(0, count).Select(_ => random.Next(blankLineRatio) is 0 ? "" : "}").ToArray();

    private static string[] ChangeOneLineIn(string[] lines, int ratio)
        => lines.Select((line, index) => index % ratio is 0 ? "changed " + line : line).ToArray();

    // Statements between lines that are repeated many times, where one line in 5 changed
    private static (string[] OldLines, string[] NewLines) CreateSourceCode(Random random, int count)
    {
        var oldLines = Enumerable.Range(0, count).Select(_ => random.Next(5) switch
        {
            0 => "",
            1 => "{",
            2 => "}",
            _ => CreateStatement(random),
        }).ToArray();
        return (oldLines, oldLines.Select(line => random.Next(5) is 0 ? CreateStatement(random) : line).ToArray());

        static string CreateStatement(Random random) => "Call(" + random.Next(500).ToString(CultureInfo.InvariantCulture) + ");";
    }

    public enum Scenario
    {
        MovedBlankLines,
        RepeatedLines,
        CompletelyDifferent,
        ManyChanges,
        SourceCode,
        MovedBlock,
        FewChanges,
        Identical,
        SmallTexts,
    }
}
