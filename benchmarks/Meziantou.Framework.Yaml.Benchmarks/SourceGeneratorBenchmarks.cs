using System.Globalization;
using System.Text;
using BenchmarkDotNet.Attributes;
using Meziantou.Framework.Yaml.SourceGeneration;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace Meziantou.Framework.Yaml.Benchmarks;

/// <summary>
/// Runs the YAML source generator on a project that declares many serializable types in several contexts:
/// a full generation with a new driver (on the same compilation, or on a new one), and an incremental generation after an edit of a file that
/// declares no serializable type.
/// </summary>
[MemoryDiagnoser]
public class SourceGeneratorBenchmarks
{
    private CSharpCompilation _compilation = null!;
    private CSharpCompilation _editedCompilation = null!;
    private GeneratorDriver _driver = null!;

    [Params(20)]
    public int ContextCount { get; set; }

    [Params(50)]
    public int TypesPerContext { get; set; }

    [GlobalSetup]
    public void Setup()
    {
        var parseOptions = new CSharpParseOptions(LanguageVersion.Latest);
        var syntaxTrees = new List<SyntaxTree>();
        for (var context = 0; context < ContextCount; context++)
        {
            syntaxTrees.Add(CSharpSyntaxTree.ParseText(CreateContextSource(context), parseOptions, path: $"Context{context}.cs"));
        }

        var unrelatedTree = CSharpSyntaxTree.ParseText(CreateUnrelatedSource(0), parseOptions, path: "Unrelated.cs");
        syntaxTrees.Add(unrelatedTree);

        var references = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!)
            .Split(Path.PathSeparator)
            .Where(static path => IsManagedAssembly(path))
            .Select(static path => MetadataReference.CreateFromFile(path))
            .ToArray();

        _compilation = CSharpCompilation.Create(
            "Benchmark",
            syntaxTrees,
            references,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));
        _editedCompilation = _compilation.ReplaceSyntaxTree(unrelatedTree, CSharpSyntaxTree.ParseText(CreateUnrelatedSource(1), parseOptions, path: "Unrelated.cs"));

        // Bind the compilations once, so the benchmark measures the generator rather than the first binding
        _driver = CreateDriver(parseOptions).RunGenerators(_compilation);
        _ = _driver.RunGenerators(_editedCompilation);

        // The benchmark measures nothing if the generator does not recognize the contexts
        var result = _driver.GetRunResult().Results[0];
        if (result.Exception is not null || result.GeneratedSources.Length < ContextCount)
            throw new InvalidOperationException("The generator did not generate the contexts: " + result.Exception);
    }

    [Benchmark]
    public GeneratorDriver InitialRun()
    {
        return CreateDriver((CSharpParseOptions)_compilation.SyntaxTrees[0].Options).RunGenerators(_compilation);
    }

    [Benchmark]
    public GeneratorDriver IncrementalRun()
    {
        return _driver.RunGenerators(_editedCompilation);
    }

    // A new compilation, as after an edit in an IDE: nothing cached per compilation is reused, and the compilation is bound again
    [Benchmark]
    public GeneratorDriver InitialRunNewCompilation()
    {
        return CreateDriver((CSharpParseOptions)_compilation.SyntaxTrees[0].Options).RunGenerators(_compilation.Clone());
    }

    private static CSharpGeneratorDriver CreateDriver(CSharpParseOptions parseOptions)
    {
        return CSharpGeneratorDriver.Create([new YamlSerializerContextGenerator().AsSourceGenerator()], parseOptions: parseOptions);
    }

    private string CreateContextSource(int context)
    {
        var sb = new StringBuilder();
        sb.AppendLine("using System;");
        sb.AppendLine("using System.Collections.Generic;");
        sb.AppendLine("using System.Collections.ObjectModel;");
        sb.AppendLine("using Meziantou.Framework.Yaml.Serialization;");
        sb.AppendLine(CultureInfo.InvariantCulture, $"namespace Sample.Context{context};");
        sb.AppendLine();
        sb.AppendLine("public enum Status { Active, Inactive, Pending }");
        sb.AppendLine();
        for (var type = 0; type < TypesPerContext; type++)
        {
            sb.AppendLine(CultureInfo.InvariantCulture, $"[YamlSerializable(typeof(Model{type}))]");
        }

        sb.AppendLine(CultureInfo.InvariantCulture, $"public sealed partial class Context{context} : YamlSerializerContext;");
        sb.AppendLine();
        for (var type = 0; type < TypesPerContext; type++)
        {
            sb.AppendLine(CultureInfo.InvariantCulture, $"public sealed class Model{type}");
            sb.AppendLine("{");
            sb.AppendLine("    public int Id { get; set; }");
            sb.AppendLine("    public string Name { get; set; } = \"\";");
            sb.AppendLine("    public string? Description { get; set; }");
            sb.AppendLine("    public bool Enabled { get; set; }");
            sb.AppendLine("    public double Ratio { get; set; }");
            sb.AppendLine("    public long? Count { get; set; }");
            sb.AppendLine("    public DateTimeOffset CreatedAt { get; set; }");
            sb.AppendLine("    public Status Status { get; set; }");
            sb.AppendLine("    [YamlPropertyName(\"display-name\")]");
            sb.AppendLine("    public string? DisplayName { get; set; }");
            sb.AppendLine("    [YamlIgnore]");
            sb.AppendLine("    public string? Ignored { get; set; }");
            sb.AppendLine("    public int[] Values { get; set; } = [];");
            sb.AppendLine("    public List<string> Tags { get; set; } = [];");
            sb.AppendLine("    public HashSet<int> Codes { get; set; } = [];");
            sb.AppendLine("    public IReadOnlyList<string>? Aliases { get; set; }");
            sb.AppendLine("    public Dictionary<string, int> Counters { get; set; } = [];");
            sb.AppendLine("    public IReadOnlyDictionary<string, string>? Labels { get; set; }");
            sb.AppendLine("    public SortedDictionary<string, double>? Weights { get; set; }");
            sb.AppendLine("    public Collection<string>? Notes { get; set; }");
            if (type > 0)
            {
                sb.AppendLine(CultureInfo.InvariantCulture, $"    public Model{type - 1}? Previous {{ get; set; }}");
                sb.AppendLine(CultureInfo.InvariantCulture, $"    public List<Model{type - 1}> Children {{ get; set; }} = [];");
            }

            sb.AppendLine("}");
            sb.AppendLine();
        }

        return sb.ToString();
    }

    private static string CreateUnrelatedSource(int version)
    {
        return $$"""
            namespace Sample;

            public static class Unrelated
            {
                public static int Value() => {{version.ToString(CultureInfo.InvariantCulture)}};
            }
            """;
    }

    private static bool IsManagedAssembly(string path)
    {
        try
        {
            _ = System.Reflection.AssemblyName.GetAssemblyName(path);
            return true;
        }
        catch (BadImageFormatException)
        {
            return false;
        }
    }
}
