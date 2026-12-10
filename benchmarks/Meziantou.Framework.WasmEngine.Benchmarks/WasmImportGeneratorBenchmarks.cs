using System.Globalization;
using System.Text;
using BenchmarkDotNet.Attributes;
using Meziantou.Framework.WasmEngine.SourceGeneration;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace Meziantou.Framework.WasmEngine.Benchmarks;

/// <summary>
/// Runs the <c>[WasmImport]</c> generator on a project with many host types, as the IDE does: <see cref="EditUnrelatedFile"/>
/// measures an edit to a file that declares no import, and <see cref="InitialRun"/> the first run of a new driver.
/// </summary>
[MemoryDiagnoser]
public class WasmImportGeneratorBenchmarks
{
    private const int TypeCount = 200;
    private const int ImportsPerType = 10;

    private CSharpParseOptions _parseOptions = null!;
    private GeneratorDriver _driver = null!;
    private Compilation _compilation = null!;
    private Compilation _editedCompilation = null!;
    private bool _useEditedCompilation;

    [GlobalSetup]
    public void Setup()
    {
        _parseOptions = new CSharpParseOptions(LanguageVersion.Latest);
        var trees = new List<SyntaxTree>();
        for (var i = 0; i < TypeCount; i++)
        {
            trees.Add(CSharpSyntaxTree.ParseText(CreateHostFile(i), _parseOptions, path: "Host" + i.ToString(CultureInfo.InvariantCulture) + ".cs"));
        }

        var other = CSharpSyntaxTree.ParseText(CreateOtherFile(edited: false), _parseOptions, path: "Other.cs");
        trees.Add(other);

        var references = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!)
            .Split(Path.PathSeparator)
            .Where(static path => Path.GetFileName(path) is "System.Runtime.dll" or "System.Private.CoreLib.dll")
            .Append(typeof(WasmImportAttribute).Assembly.Location)
            .Select(static path => MetadataReference.CreateFromFile(path));
        _compilation = CSharpCompilation.Create("Benchmark", trees, references, new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));
        _editedCompilation = _compilation.ReplaceSyntaxTree(other, CSharpSyntaxTree.ParseText(CreateOtherFile(edited: true), _parseOptions, path: other.FilePath));

        _driver = CreateDriver().RunGenerators(_compilation).RunGenerators(_editedCompilation).RunGenerators(_compilation);
    }

    [Benchmark]
    public GeneratorDriver EditUnrelatedFile()
    {
        _useEditedCompilation = !_useEditedCompilation;

        // A new compilation, as after an edit in the IDE, so the semantic models are not reused
        var compilation = (_useEditedCompilation ? _editedCompilation : _compilation).Clone();
        _driver = _driver.RunGenerators(compilation);
        return _driver;
    }

    [Benchmark]
    public GeneratorDriver InitialRun() => CreateDriver().RunGenerators(_compilation.Clone());

    private CSharpGeneratorDriver CreateDriver() => CSharpGeneratorDriver.Create([new WasmImportGenerator().AsSourceGenerator()], parseOptions: _parseOptions);

    private static string CreateHostFile(int index)
    {
        var sb = new StringBuilder();
        sb.AppendLine("using Meziantou.Framework.WasmEngine;");
        sb.AppendLine("namespace Sample;");
        sb.AppendLine(CultureInfo.InvariantCulture, $"public sealed partial class Host{index}");
        sb.AppendLine("{");
        for (var i = 0; i < ImportsPerType; i++)
        {
            sb.AppendLine(CultureInfo.InvariantCulture, $"    [WasmImport(\"env{index}\", \"f{i}\")]");
            sb.AppendLine(CultureInfo.InvariantCulture, $"    public static int F{i}(int a, long b, double c) => a;");
        }

        sb.AppendLine("}");
        return sb.ToString();
    }

    private static string CreateOtherFile(bool edited) => edited
        ? "namespace Sample; public static class Other { public static int M(int value) => value + 1; }"
        : "namespace Sample; public static class Other { public static int M(int value) => value; }";
}
