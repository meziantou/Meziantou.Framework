using System.Reflection;
using System.Runtime.Loader;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace Meziantou.Framework.CodeDom.Tests;

/// <summary>Compiles the generated code.</summary>
internal static class CSharpCompiler
{
    private static readonly MetadataReference[] References =
    [
        .. ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!).Split(Path.PathSeparator).Select(path => MetadataReference.CreateFromFile(path)),
        MetadataReference.CreateFromFile(typeof(CSharpCompiler).Assembly.Location),
    ];

    public static CSharpCompilation Compile(string code, NullableContextOptions nullable = NullableContextOptions.Disable)
    {
        var tree = CSharpSyntaxTree.ParseText(code, new CSharpParseOptions(LanguageVersion.Preview));
        return CSharpCompilation.Create("generated", [tree], References, new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, allowUnsafe: true, nullableContextOptions: nullable));
    }

    /// <summary>Compiles the code and checks that there is no error and none of the specified warnings.</summary>
    public static CSharpCompilation CompileWithoutError(string code, NullableContextOptions nullable = NullableContextOptions.Disable, params string[] unexpectedWarnings)
    {
        var compilation = Compile(code, nullable);
        var diagnostics = compilation.GetDiagnostics().Where(diagnostic => diagnostic.Severity is DiagnosticSeverity.Error || unexpectedWarnings.Contains(diagnostic.Id, StringComparer.Ordinal));
        Assert.Empty(diagnostics, code);
        return compilation;
    }

    /// <summary>Compiles the code and calls a public static method without arguments.</summary>
    public static object? Run(string code, string typeName, string methodName)
    {
        using var stream = new MemoryStream();
        var result = CompileWithoutError(code).Emit(stream);
        Assert.True(result.Success);

        stream.Position = 0;
        var assembly = new AssemblyLoadContext("generated", isCollectible: true).LoadFromStream(stream);
        var method = assembly.GetType(typeName, throwOnError: true)!.GetMethod(methodName, BindingFlags.Public | BindingFlags.Static);
        Assert.NotNull(method);
        return method.Invoke(obj: null, parameters: null);
    }
}
