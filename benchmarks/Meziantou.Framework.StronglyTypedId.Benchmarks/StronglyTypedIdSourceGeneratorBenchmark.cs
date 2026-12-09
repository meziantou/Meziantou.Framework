using BenchmarkDotNet.Attributes;
using Meziantou.Framework.Annotations;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace Meziantou.Framework.StronglyTypedId.Benchmarks;

/// <summary>
/// Measures a full generation: a new generator driver runs on a project that declares many strongly-typed ids.
/// </summary>
[MemoryDiagnoser]
public class StronglyTypedIdSourceGeneratorBenchmark
{
    private static readonly string[] IdTypes = ["int", "long", "global::System.Guid", "string"];

    private Compilation _compilation = null!;

    [Params(500)]
    public int IdCount { get; set; }

    [GlobalSetup]
    public void Setup()
    {
        var sb = new StringBuilder();
        sb.AppendLine("namespace Sample;");
        for (var i = 0; i < IdCount; i++)
        {
            sb.AppendLine(CultureInfo.InvariantCulture, $"[Meziantou.Framework.Annotations.StronglyTypedId(typeof({IdTypes[i % IdTypes.Length]}))]");
            sb.AppendLine(CultureInfo.InvariantCulture, $"public partial struct Id{i} {{ }}");
        }

        // All the assemblies of the runtime, so the generator also writes the System.Text.Json and TypeConverter members
        var references = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!)
            .Split(Path.PathSeparator)
            .Where(static path => IsManagedAssembly(path))
            .Select(static path => MetadataReference.CreateFromFile(path))
            .Append(MetadataReference.CreateFromFile(typeof(StronglyTypedIdAttribute).Assembly.Location));

        _compilation = CSharpCompilation.Create("Benchmark", [CSharpSyntaxTree.ParseText(sb.ToString())], references, new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

        // Bind the compilation once, so the benchmark measures the generator rather than the first binding
        _ = Generate();
    }

    [Benchmark]
    public GeneratorDriver Generate()
    {
        GeneratorDriver driver = CSharpGeneratorDriver.Create(new StronglyTypedIdSourceGenerator());
        return driver.RunGenerators(_compilation);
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
