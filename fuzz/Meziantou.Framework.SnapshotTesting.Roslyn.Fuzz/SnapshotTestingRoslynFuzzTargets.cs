using Meziantou.Framework.Fuzzing;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Text;

namespace Meziantou.Framework.SnapshotTesting.Roslyn.Fuzz;

/// <summary>The snapshots of the syntax trees have the text of the source, and the ones of the diagnostics do not depend on their order.</summary>
public static class SnapshotTestingRoslynFuzzTargets
{
    private static readonly string[] Tokens =
    [
        "class ", "namespace ", "{", "}", "(", ")", ";", "/*", "*/", "// ", "/// <summary>", "#if ", "#endif", "#region", "\"", "\"\"\"", "$\"{", "@\"", "'", "\\u0041", "=>", "<", ">",
        "\r\n", "\r", "\n", "\f", "\u0085", "\u2028", "\u2029", "\uFEFF", "\0",
    ];

    private static readonly string?[] Paths = [null, "", "Sample.cs", "a/Sample.cs", "config.json"];
    private static readonly string[] Ids = ["SG0001", "SG0002", "CS1002"];
    private static readonly string[] Messages = ["", "first", "second", "First"];

    /// <summary>The input is a C# source: the text of its tree, of its root and of its tokens is the source with normalized line endings.</summary>
    [FuzzTarget("roslyn-snapshot-syntax")]
    [FuzzSeedSource(nameof(GetSyntaxSeeds))]
    [FuzzDictionary(nameof(Tokens))]
    internal static void Syntax(string source)
    {
        var tree = CSharpSyntaxTree.ParseText(source);
        var expected = ReplaceUnpairedSurrogates(source.ReplaceLineEndings("\n"));

        FuzzAssert.Equal(expected, Serialize(tree, "cs"), "The text of the tree is not the source.");
        FuzzAssert.Equal(expected, Serialize(tree.GetRoot(), "cs"), "The text of the root is not the source.");
        FuzzAssert.Equal(expected, Serialize(tree.GetText(), extension: null), "The text of the source is not the source.");

        // The diagnostics of the parser
        CheckDiagnostics([.. tree.GetDiagnostics()]);
    }

    /// <summary>The input is 6 bytes per diagnostic: the report has every diagnostic, in an order that does not depend on the one of the collection.</summary>
    [FuzzTarget("roslyn-snapshot-diagnostics", MaxLength = 6 * 32)]
    [FuzzSeedSource(nameof(GetDiagnosticSeeds))]
    internal static void Diagnostics(ReadOnlySpan<byte> data)
    {
        var diagnostics = new List<Diagnostic>();
        while (!data.IsEmpty)
        {
            var path = FuzzReader.Pick(Paths, FuzzReader.ReadByte(ref data));
            var position = new LinePosition(FuzzReader.ReadByte(ref data), FuzzReader.ReadByte(ref data));
            var id = FuzzReader.Pick(Ids, FuzzReader.ReadByte(ref data));
            var message = FuzzReader.Pick(Messages, FuzzReader.ReadByte(ref data));
            var severity = (DiagnosticSeverity)(FuzzReader.ReadByte(ref data) % 4);

            var location = path is null ? Location.None : Location.Create(path, new TextSpan(0, 1), new LinePositionSpan(position, position));
            diagnostics.Add(Diagnostic.Create(id, "Usage", message, severity, severity, isEnabledByDefault: true, warningLevel: severity is DiagnosticSeverity.Error ? 0 : 1, location: location));
        }

        CheckDiagnostics(diagnostics);
    }

    private static void CheckDiagnostics(List<Diagnostic> diagnostics)
    {
        var expected = Serialize(diagnostics, extension: null);
        FuzzAssert.Equal(string.Concat(diagnostics.Select(FormatEntry).Order(StringComparer.Ordinal)), string.Concat(SplitLikeTheDiagnostics(expected, diagnostics)), "The report does not have every diagnostic.");

        diagnostics.Reverse();
        FuzzAssert.Equal(expected, Serialize(diagnostics, extension: null), "The report depends on the order of the diagnostics.");

        // Another order than the two opposite ones
        var shuffled = diagnostics.Where((_, index) => index % 2 is 0).Concat(diagnostics.Where((_, index) => index % 2 is 1)).ToArray();
        FuzzAssert.Equal(expected, Serialize(shuffled, extension: null), "The report depends on the order of the diagnostics.");
    }

    // A message can have line breaks, so the entries are the diagnostics found at each position of the report
    private static IEnumerable<string> SplitLikeTheDiagnostics(string report, List<Diagnostic> diagnostics)
    {
        var entries = diagnostics.OrderBy(static diagnostic => diagnostic, RoslynFormatter.DiagnosticComparer).Select(FormatEntry);
        var result = new List<string>();
        var position = 0;
        foreach (var entry in entries)
        {
            FuzzAssert.True(string.CompareOrdinal(report, position, entry, 0, entry.Length) is 0, "A diagnostic is not at its position in the report.");
            result.Add(entry);
            position += entry.Length;
        }

        FuzzAssert.Equal(report.Length, position, "The report has something else than the diagnostics.");
        return result.Order(StringComparer.Ordinal);
    }

    private static string FormatEntry(Diagnostic diagnostic) => ReplaceUnpairedSurrogates(RoslynFormatter.FormatDiagnostic(diagnostic) + "\n");

    // The files are UTF-8, which cannot store them
    private static string ReplaceUnpairedSurrogates(string text) => Encoding.UTF8.GetString(Encoding.UTF8.GetBytes(text));

    private static string Serialize(object value, string? extension)
    {
        var serializer = value is IEnumerable<Diagnostic> ? DiagnosticSnapshotSerializer.Instance : SyntaxSnapshotSerializer.Instance;
        FuzzAssert.True(serializer.TrySerialize(SnapshotType.Default, value, out var result) && result.Data.Count is 1, "The value does not have one snapshot.");
        FuzzAssert.Equal(extension, result.Data[0].Extension, "The extension of the snapshot is not the one of the language.");
        return Encoding.UTF8.GetString(result.Data[0].Data);
    }

    private static IEnumerable<(string Name, byte[] Data)> GetSyntaxSeeds()
    {
        var assembly = typeof(SnapshotTestingRoslynFuzzTargets).Assembly;
        foreach (var name in assembly.GetManifestResourceNames().Where(name => name.StartsWith("Seeds/", StringComparison.Ordinal)).Order(StringComparer.Ordinal))
        {
            var source = FuzzResources.ReadText(assembly, name);
            yield return FuzzSeed.FromText(name["Seeds/".Length..].Replace('.', '-'), source[..Math.Min(source.Length, 3000)]);
        }

        yield return FuzzSeed.FromText("line-endings", "class Sample\r\n{\r    // comment\u2028\n}\r\n");
        yield return FuzzSeed.FromText("errors", "class { int } ) \"");
        yield return FuzzSeed.FromText("unpaired-surrogate", "($\"{\ud800/");
        yield return FuzzSeed.FromText("empty", "");
    }

    private static IEnumerable<(string Name, byte[] Data)> GetDiagnosticSeeds()
    {
        yield return ("none", [0, 0, 0, 0, 1, 2]);
        yield return ("messages", [0, 0, 0, 0, 2, 2, 0, 0, 0, 0, 1, 2]);
        yield return ("severities", [0, 0, 0, 0, 1, 2, 0, 0, 0, 0, 1, 3, 0, 0, 0, 0, 1, 0]);
        yield return ("positions", [2, 5, 1, 0, 1, 2, 2, 4, 9, 1, 1, 2, 4, 1, 1, 0, 0, 1]);
        yield return ("ids", [3, 5, 1, 1, 1, 2, 3, 5, 1, 0, 1, 2, 1, 5, 1, 0, 1, 2]);
        yield return ("empty", []);
    }
}
