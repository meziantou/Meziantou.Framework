using System.Globalization;
using System.Reflection;
using System.Runtime.Loader;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CodeFixes;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Testing;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Testing;

namespace Meziantou.Framework.Tests;

public abstract partial class AssertionsAnalyzerTestBase
{
    protected static readonly ReferenceAssemblies Net11 =new ReferenceAssemblies("net11.0", new PackageIdentity("Microsoft.NETCore.App.Ref", "11.0.1"), Path.Combine("ref", "net11.0"));

    protected static CSharpAnalyzerTest<TAnalyzer, DefaultVerifier> CreateAnalyzerTest<TAnalyzer>(string source, bool addAssertionsReference = true)
        where TAnalyzer : DiagnosticAnalyzer, new()
    {
        var test = new CSharpAnalyzerTest<TAnalyzer, DefaultVerifier>
        {
            TestCode = source,
            ReferenceAssemblies = Net11,
        };
        if (addAssertionsReference)
        {
            test.TestState.AdditionalReferences.Add(GetAssertionsMetadataReference());
        }

        return test;
    }

    protected static CSharpCodeFixTest<TAnalyzer, TCodeFixProvider, DefaultVerifier> CreateCodeFixTest<TAnalyzer, TCodeFixProvider>(string source, string fixedSource, bool addAssertionsReference = true)
        where TAnalyzer : DiagnosticAnalyzer, new()
        where TCodeFixProvider : CodeFixProvider, new()
    {
        var test = new CSharpCodeFixTest<TAnalyzer, TCodeFixProvider, DefaultVerifier>
        {
            TestCode = source,
            FixedCode = fixedSource,
            ReferenceAssemblies = Net11,
        };
        if (addAssertionsReference)
        {
            test.TestState.AdditionalReferences.Add(GetAssertionsMetadataReference());
        }

        return test;
    }

    protected static void SetLanguageVersion(AnalyzerTest<DefaultVerifier> test, LanguageVersion languageVersion)
    {
        test.SolutionTransforms.Add((solution, projectId) =>
        {
            var parseOptions = (CSharpParseOptions)solution.GetProject(projectId)!.ParseOptions!;
            return solution.WithProjectParseOptions(projectId, parseOptions.WithLanguageVersion(languageVersion));
        });
    }

    protected static PortableExecutableReference GetAssertionsMetadataReference()
    {
        var assertionsAssembly = Assembly.Load("Meziantou.Framework.Assertions");
        return MetadataReference.CreateFromFile(assertionsAssembly.Location);
    }

    /// <summary>
    /// Runs each call on the code before the code fix and on the fixed code, and checks that the assertion passes or fails
    /// the same way. The fixed code can read well and still compare the values in another way, for example when the
    /// assertion converts the values or binds to another overload. The calls are statements written in the namespace of
    /// the code, and must make the original assertion pass at least once and fail at least once.
    /// </summary>
    protected static async Task AssertCodeFixKeepsTheResultsAsync(string source, string fixedSource, IEnumerable<string> calls)
    {
        var callArray = calls.ToArray();
        var references = (await Net11.ResolveAsync(LanguageNames.CSharp, XunitCancellationToken)).Add(GetAssertionsMetadataReference());
        var expectedResults = RunCalls(source, callArray, references);
        var actualResults = RunCalls(fixedSource, callArray, references);

        Assert.Contains(expectedResults, result => result.EndsWith(" passes", StringComparison.Ordinal));
        Assert.Contains(expectedResults, result => result.EndsWith(" fails", StringComparison.Ordinal));
        Assert.Equal(expectedResults, actualResults);
    }

    /// <summary>Gets calls to <c>TestClass.M</c> with every pair of a few numbers, converted to the types of its two parameters.</summary>
    protected static IEnumerable<string> GetCallsWithNumbers(string firstType, string secondType)
    {
        int[] values = [-1, 0, 1, 2, 10, 11, 120];
        foreach (var first in values)
        {
            foreach (var second in values)
            {
                yield return $"TestClass.M(unchecked(({firstType})({first})), unchecked(({secondType})({second})))";
            }
        }
    }

    private static string[] RunCalls(string source, string[] calls, IEnumerable<MetadataReference> references)
    {
        var code = new StringBuilder(DiagnosticMarkupRegex().Replace(source, ""));
        code.AppendLine();
        code.AppendLine("public static class AssertionRunner");
        code.AppendLine("{");
        code.AppendLine("    public static void Run(int index)");
        code.AppendLine("    {");
        code.AppendLine("        switch (index)");
        code.AppendLine("        {");
        for (var i = 0; i < calls.Length; i++)
        {
            code.AppendLine(CultureInfo.InvariantCulture, $"            case {i}: {calls[i]}; return;");
        }

        code.AppendLine("        }");
        code.AppendLine("    }");
        code.AppendLine("}");

        var compilation = CSharpCompilation.Create(
            "AssertionRunner",
            [CSharpSyntaxTree.ParseText(code.ToString(), new CSharpParseOptions(LanguageVersion.Latest))],
            references,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));

        using var stream = new MemoryStream();
        var emitResult = compilation.Emit(stream);
        Assert.True(emitResult.Success, string.Join(Environment.NewLine, emitResult.Diagnostics));

        stream.Position = 0;
        var context = new AssemblyLoadContext(name: null, isCollectible: true);
        try
        {
            var runner = context.LoadFromStream(stream).GetTypes().Single(type => type.Name == "AssertionRunner");
            var run = runner.GetMethod("Run")!;
            var results = new string[calls.Length];
            for (var i = 0; i < calls.Length; i++)
            {
                try
                {
                    run.Invoke(obj: null, BindingFlags.DoNotWrapExceptions, binder: null, [i], culture: null);
                    results[i] = calls[i] + " passes";
                }
                catch (Meziantou.Framework.Assertions.AssertionException)
                {
                    results[i] = calls[i] + " fails";
                }
                catch (ArgumentOutOfRangeException ex) when (ex.ParamName is "low")
                {
                    // Assert.InRange rejects a lower bound greater than the upper bound, a condition that is always false
                    results[i] = calls[i] + " fails";
                }
            }

            return results;
        }
        finally
        {
            context.Unload();
        }
    }

    [GeneratedRegex(@"\{\|[A-Z0-9]+:|\|\}", RegexOptions.None, matchTimeoutMilliseconds: 1000)]
    private static partial Regex DiagnosticMarkupRegex();
}
