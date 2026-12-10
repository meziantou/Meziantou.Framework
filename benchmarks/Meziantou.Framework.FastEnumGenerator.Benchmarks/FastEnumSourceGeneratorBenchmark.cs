using System.Diagnostics.CodeAnalysis;
using BenchmarkDotNet.Attributes;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;

namespace Meziantou.Framework.FastEnumGenerator.Benchmarks;

/// <summary>
/// Measures an IDE-like edit: one file of a project that calls System.Enum methods in many places
/// changes, and the generator driver runs again on the new compilation.
/// </summary>
[MemoryDiagnoser]
public class FastEnumSourceGeneratorBenchmark
{
    private const int FileCount = 100;
    private const int MethodsPerFile = 20;

    private GeneratorDriver _driver = null!;
    private Compilation _compilation = null!;
    private Compilation _editedCompilation = null!;
    private bool _useEditedCompilation;

    [Params(false, true)]
    public bool Interceptors { get; set; }

    /// <summary>Decorates the enum members with attributes that give a metadata name, and with one that does not.</summary>
    [Params(false, true)]
    public bool MemberAttributes { get; set; }

    [GlobalSetup]
    public void Setup()
    {
        var parseOptions = CSharpParseOptions.Default.WithLanguageVersion(LanguageVersion.Preview);
        if (Interceptors)
        {
            parseOptions = parseOptions.WithFeatures([new KeyValuePair<string, string>("InterceptorsNamespaces", "Meziantou.Framework.Annotations.FastEnumInterceptors")]);
        }

        var trees = Enumerable.Range(0, FileCount).Select(index => CSharpSyntaxTree.ParseText(CreateFile(index, edited: false, MemberAttributes), parseOptions, path: $"File{index}.cs")).ToArray();
        var references = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!)
            .Split(Path.PathSeparator)
            .Where(static path => Path.GetFileName(path) is "System.Runtime.dll" or "System.Private.CoreLib.dll" or "System.ComponentModel.Annotations.dll" or "System.ComponentModel.Primitives.dll" or "System.Runtime.Serialization.Primitives.dll")
            .Select(static path => MetadataReference.CreateFromFile(path));
        _compilation = CSharpCompilation.Create("Benchmark", trees, references, new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        _editedCompilation = _compilation.ReplaceSyntaxTree(trees[0], CSharpSyntaxTree.ParseText(CreateFile(0, edited: true, MemberAttributes), parseOptions, path: trees[0].FilePath));

        var globalOptions = new Dictionary<string, string>(StringComparer.Ordinal);
        if (Interceptors)
        {
            globalOptions.Add("build_property.MeziantouFastEnumInterceptors", "true");
        }

        _driver = CSharpGeneratorDriver.Create([new FastEnumSourceGenerator().AsSourceGenerator()], parseOptions: parseOptions, optionsProvider: new OptionsProvider(globalOptions));
        _driver = _driver.RunGenerators(_compilation).RunGenerators(_editedCompilation).RunGenerators(_compilation);
    }

    [Benchmark]
    public GeneratorDriver EditOneFile()
    {
        _useEditedCompilation = !_useEditedCompilation;

        // A new compilation, as after an edit in the IDE, so the semantic models are not reused.
        var compilation = (_useEditedCompilation ? _editedCompilation : _compilation).Clone();
        _driver = _driver.RunGenerators(compilation);
        return _driver;
    }

    private static string CreateFile(int index, bool edited, bool memberAttributes)
    {
        var sb = new StringBuilder();
        sb.AppendLine("using System;");
        sb.AppendLine(CultureInfo.InvariantCulture, $"[assembly: Meziantou.Framework.Annotations.FastEnumAttribute(typeof(Sample.Color{index}))]");
        sb.AppendLine("namespace Sample;");
        if (memberAttributes)
        {
            sb.AppendLine(CultureInfo.InvariantCulture, $"[Flags] public enum Color{index} {{ None = 0, [System.ComponentModel.DataAnnotations.Display(Name = \"a\")] A = 1, [System.Runtime.Serialization.EnumMember(Value = \"b\")] B = 2, [System.ComponentModel.Description(\"c\")] C = 4 }}");
        }
        else
        {
            sb.AppendLine(CultureInfo.InvariantCulture, $"[Flags] public enum Color{index} {{ None = 0, A = 1, B = 2, C = 4 }}");
        }
        sb.AppendLine(CultureInfo.InvariantCulture, $"public static class Class{index}");
        sb.AppendLine("{");
        for (var i = 0; i < MethodsPerFile; i++)
        {
            sb.AppendLine(CultureInfo.InvariantCulture, $"    public static void M{i}(Color{index} c, int n, string s)");
            sb.AppendLine("    {");
            sb.AppendLine("        _ = c.ToString();");
            sb.AppendLine(CultureInfo.InvariantCulture, $"        _ = c.HasFlag(Color{index}.A);");
            sb.AppendLine("        _ = Enum.GetName(c);");
            sb.AppendLine(CultureInfo.InvariantCulture, $"        _ = Enum.TryParse<Color{index}>(s, out _);");
            sb.AppendLine("        _ = int.Parse(s);");
            sb.AppendLine("        _ = int.TryParse(s, out _);");
            sb.AppendLine("        _ = n.ToString();");
            sb.AppendLine("        _ = s.ToString();");
            sb.AppendLine("        _ = 42.ToString();");
            sb.AppendLine("        _ = Guid.Parse(s);");
            if (edited && i == 0)
            {
                sb.AppendLine("        _ = n + 1;");
            }

            sb.AppendLine("    }");
        }

        sb.AppendLine("}");
        return sb.ToString();
    }

    private sealed class OptionsProvider(Dictionary<string, string> globalOptions) : AnalyzerConfigOptionsProvider
    {
        public override AnalyzerConfigOptions GlobalOptions { get; } = new Options(globalOptions);

        public override AnalyzerConfigOptions GetOptions(SyntaxTree tree) => Options.Empty;

        public override AnalyzerConfigOptions GetOptions(AdditionalText textFile) => Options.Empty;
    }

    private sealed class Options(Dictionary<string, string> values) : AnalyzerConfigOptions
    {
        public static readonly Options Empty = new(new Dictionary<string, string>(StringComparer.Ordinal));

        public override bool TryGetValue(string key, [NotNullWhen(true)] out string? value) => values.TryGetValue(key, out value);
    }
}
