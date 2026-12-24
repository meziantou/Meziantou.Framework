using Microsoft.CodeAnalysis;

namespace Meziantou.Framework.SnapshotTesting.Roslyn;

internal sealed class GeneratedSourcesSnapshotSerializer : ISnapshotSerializer
{
    public static ISnapshotSerializer Instance { get; } = new GeneratedSourcesSnapshotSerializer();

    public bool TrySerialize(SnapshotType type, object? value, [NotNullWhen(true)] out SerializedSnapshot? result)
    {
        if (value is not GeneratorDriverRunResult run)
        {
            result = null;
            return false;
        }

        var files = new List<SnapshotData>();

        // Hint names are the stable order: generators run in whatever order the driver picked,
        // and that order is not a contract. Two generators can use the same hint name.
        var generatedSources = run.Results
            .SelectMany(generatorResult => generatorResult.GeneratedSources, (generatorResult, generated) =>
            (
                generated.HintName,
                GeneratorName: generatorResult.Generator.GetGeneratorType().FullName,
                generated.SyntaxTree.Options.Language,
                Text: generated.SourceText.ToString().ReplaceLineEndings("\n")
            ))
            .OrderBy(generated => generated.HintName, StringComparer.Ordinal)
            .ThenBy(generated => generated.GeneratorName, StringComparer.Ordinal)
            .ThenBy(generated => generated.Text, StringComparer.Ordinal);
        foreach (var generated in generatedSources)
        {
            // The hint name goes *inside* the file too: it names what the consumer sees with
            // EmitCompilerGeneratedFiles turned on, so a rename has to show up as a diff somewhere.
            var commentPrefix = generated.Language is LanguageNames.VisualBasic ? "' " : "// ";
            var source = commentPrefix + "HintName: " + generated.HintName + "\n" + generated.Text;
            files.Add(new SnapshotData(RoslynFormatter.GetFileExtension(generated.Language) ?? "cs", Encoding.UTF8.GetBytes(source)));
        }

        var report = new StringBuilder();
        foreach (var diagnostic in run.Diagnostics.OrderBy(static diagnostic => diagnostic, RoslynFormatter.DiagnosticComparer))
        {
            RoslynFormatter.AppendDiagnostic(report, diagnostic);
            report.Append('\n');
        }

        // A generator that throws reports no diagnostic and produces no source, so without this the
        // snapshot would be indistinguishable from a generator that decided to generate nothing.
        foreach (var generatorResult in run.Results
            .OrderBy(generatorResult => generatorResult.Generator.GetGeneratorType().FullName, StringComparer.Ordinal)
            .ThenBy(generatorResult => generatorResult.Exception?.GetType().FullName, StringComparer.Ordinal)
            .ThenBy(generatorResult => generatorResult.Exception?.Message, StringComparer.Ordinal))
        {
            if (generatorResult.Exception is not { } exception)
                continue;

            report.Append(generatorResult.Generator.GetGeneratorType().FullName)
                .Append(": ")
                .Append(exception.GetType().FullName)
                .Append(": ")
                .Append(exception.Message)
                .Append('\n');
        }

        // Nothing to report means no file at all: an empty file would be one more snapshot to approve
        // for every test of a generator that reports no diagnostic.
        if (report.Length > 0)
        {
            files.Add(new SnapshotData("txt", Encoding.UTF8.GetBytes(report.ToString())));
        }

        result = new SerializedSnapshot(files);
        return true;
    }
}
