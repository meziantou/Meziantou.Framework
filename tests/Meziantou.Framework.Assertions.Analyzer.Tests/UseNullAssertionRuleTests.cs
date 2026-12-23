using Microsoft.CodeAnalysis.CSharp;
using UseNullAssertionAnalyzerType = Meziantou.Framework.Analyzers.Assertions.UseNullAssertionAnalyzer;
using UseNullAssertionCodeFixProviderType = Meziantou.Framework.Analyzers.Assertions.UseNullAssertionCodeFixProvider;

namespace Meziantou.Framework.Tests;

public sealed class UseNullAssertionRuleTests : AssertionsAnalyzerTestBase
{
    [Fact]
    public async Task Analyzer_ReportDiagnostic_AndCodeFix_ForAssertTrueEqualsNull()
    {
        var source = """
            using Meziantou.Framework.Assertions;

            namespace Sample;

            public static class TestClass
            {
                public static void M(string? value)
                {
                    Assert.True({|MFAS0006:value|} == null);
                }
            }
            """;

        var fixedSource = """
            using Meziantou.Framework.Assertions;

            namespace Sample;

            public static class TestClass
            {
                public static void M(string? value)
                {
                    Assert.Null(value);
                }
            }
            """;

        await CreateCodeFixTest<UseNullAssertionAnalyzerType, UseNullAssertionCodeFixProviderType>(source, fixedSource).RunAsync(XunitCancellationToken);
    }

    [Fact]
    public async Task Analyzer_ReportDiagnostic_AndCodeFix_ForAssertTrueNotEqualsNull()
    {
        var source = """
            using Meziantou.Framework.Assertions;

            namespace Sample;

            public static class TestClass
            {
                public static void M(string? value)
                {
                    Assert.True({|MFAS0007:value|} != null);
                }
            }
            """;

        var fixedSource = """
            using Meziantou.Framework.Assertions;

            namespace Sample;

            public static class TestClass
            {
                public static void M(string? value)
                {
                    Assert.NotNull(value);
                }
            }
            """;

        await CreateCodeFixTest<UseNullAssertionAnalyzerType, UseNullAssertionCodeFixProviderType>(source, fixedSource).RunAsync(XunitCancellationToken);
    }

    [Fact]
    public async Task Analyzer_ReportDiagnostic_AndCodeFix_ForAssertTrueIsNull()
    {
        var source = """
            using Meziantou.Framework.Assertions;

            namespace Sample;

            public static class TestClass
            {
                public static void M(string? value)
                {
                    Assert.True({|MFAS0006:value|} is null);
                }
            }
            """;

        var fixedSource = """
            using Meziantou.Framework.Assertions;

            namespace Sample;

            public static class TestClass
            {
                public static void M(string? value)
                {
                    Assert.Null(value);
                }
            }
            """;

        await CreateCodeFixTest<UseNullAssertionAnalyzerType, UseNullAssertionCodeFixProviderType>(source, fixedSource).RunAsync(XunitCancellationToken);
    }

    [Fact]
    public async Task Analyzer_ReportDiagnostic_AndCodeFix_ForAssertTrueIsNotNull()
    {
        var source = """
            using Meziantou.Framework.Assertions;

            namespace Sample;

            public static class TestClass
            {
                public static void M(string? value)
                {
                    Assert.True({|MFAS0007:value|} is not null);
                }
            }
            """;

        var fixedSource = """
            using Meziantou.Framework.Assertions;

            namespace Sample;

            public static class TestClass
            {
                public static void M(string? value)
                {
                    Assert.NotNull(value);
                }
            }
            """;

        await CreateCodeFixTest<UseNullAssertionAnalyzerType, UseNullAssertionCodeFixProviderType>(source, fixedSource).RunAsync(XunitCancellationToken);
    }

    [Theory]
    [InlineData("Assert.False({|MFAS0007:value|} == null);", "Assert.NotNull(value);")]
    [InlineData("Assert.False({|MFAS0006:value|} != null);", "Assert.Null(value);")]
    [InlineData("Assert.False({|MFAS0007:value|} is null);", "Assert.NotNull(value);")]
    [InlineData("Assert.False({|MFAS0006:value|} is not null);", "Assert.Null(value);")]
    public async Task Analyzer_ReportDiagnostic_AndCodeFix_ForAssertFalseNullCheck(string assertion, string fixedAssertion)
    {
        var source = $$"""
            using Meziantou.Framework.Assertions;

            namespace Sample;

            public static class TestClass
            {
                public static void M(string? value)
                {
                    {{assertion}}
                }
            }
            """;

        var fixedSource = $$"""
            using Meziantou.Framework.Assertions;

            namespace Sample;

            public static class TestClass
            {
                public static void M(string? value)
                {
                    {{fixedAssertion}}
                }
            }
            """;

        await CreateCodeFixTest<UseNullAssertionAnalyzerType, UseNullAssertionCodeFixProviderType>(source, fixedSource).RunAsync(XunitCancellationToken);
    }

    [Theory]
    [InlineData("Assert.True({|MFAS0007:value|}.HasValue);", "Assert.NotNull(value);")]
    [InlineData("Assert.False({|MFAS0006:value|}.HasValue);", "Assert.Null(value);")]
    public async Task Analyzer_ReportDiagnostic_AndCodeFix_ForNullableHasValue(string assertion, string fixedAssertion)
    {
        var source = $$"""
            using Meziantou.Framework.Assertions;

            namespace Sample;

            public static class TestClass
            {
                public static void M(int? value)
                {
                    {{assertion}}
                }
            }
            """;

        var fixedSource = $$"""
            using Meziantou.Framework.Assertions;

            namespace Sample;

            public static class TestClass
            {
                public static void M(int? value)
                {
                    {{fixedAssertion}}
                }
            }
            """;

        await CreateCodeFixTest<UseNullAssertionAnalyzerType, UseNullAssertionCodeFixProviderType>(source, fixedSource).RunAsync(XunitCancellationToken);
    }

    [Fact]
    public async Task Analyzer_DoesNotReportDiagnostic_ForHasValueOnCustomType()
    {
        var source = """
            using Meziantou.Framework.Assertions;

            namespace Sample;

            public sealed class Option
            {
                public bool HasValue => true;
            }

            public static class TestClass
            {
                public static void M(Option value)
                {
                    Assert.True(value.HasValue);
                    Assert.False(value.HasValue);
                }
            }
            """;

        await CreateAnalyzerTest<UseNullAssertionAnalyzerType>(source).RunAsync(XunitCancellationToken);
    }

    [Fact]
    public async Task Analyzer_DoesNotReportDiagnostic_ForUserDefinedEqualityOperator()
    {
        var source = """
            using Meziantou.Framework.Assertions;

            namespace Sample;

            public sealed class Fake
            {
                public static bool operator ==(Fake? left, Fake? right) => true;
                public static bool operator !=(Fake? left, Fake? right) => false;
                public override bool Equals(object? obj) => true;
                public override int GetHashCode() => 0;
            }

            public static class TestClass
            {
                public static void M(Fake? value)
                {
                    Assert.True(value == null);
                    Assert.True(value != null);
                    Assert.False(value == null);
                    Assert.False(value != null);
                }
            }
            """;

        await CreateAnalyzerTest<UseNullAssertionAnalyzerType>(source).RunAsync(XunitCancellationToken);
    }

    [Theory]
    [InlineData("""Assert.True({|MFAS0006:value|} == null, "message")""", """Assert.Null(value, message: "message")""")]
    [InlineData("""Assert.True({|MFAS0007:value|} != null, "message")""", """Assert.NotNull(value, message: "message")""")]
    [InlineData("""Assert.True(message: "message", condition: {|MFAS0006:value|} is null)""", """Assert.Null(value, message: "message")""")]
    [InlineData("""Assert.True(/* a */ {|MFAS0006:value|} is null /* b */, /* c */ "message")""", """Assert.Null(/* a */ value /* b */, /* c */ message: "message")""")]
    public async Task Analyzer_ReportDiagnostic_AndCodeFix_KeepsTheMessageAndTheComments(string assertion, string fixedAssertion)
    {
        static string CreateSource(string assertion) => $$"""
            using Meziantou.Framework.Assertions;

            namespace Sample;

            public static class TestClass
            {
                public static void M(object value)
                {
                    {{assertion}};
                }
            }
            """;

        await CreateCodeFixTest<UseNullAssertionAnalyzerType, UseNullAssertionCodeFixProviderType>(CreateSource(assertion), CreateSource(fixedAssertion)).RunAsync(XunitCancellationToken);
    }

    [Fact]
    public async Task Analyzer_DoesNotReportDiagnostic_ForPointers()
    {
        var source = """
            using Meziantou.Framework.Assertions;

            namespace Sample;

            public static class TestClass
            {
                public static unsafe void M(int* pointer, delegate*<void> function)
                {
                    Assert.True(pointer == null);
                    Assert.False(pointer != null);
                    Assert.True(pointer is null);
                    Assert.True(function == null);
                }
            }
            """;

        var test = CreateAnalyzerTest<UseNullAssertionAnalyzerType>(source);
        test.SolutionTransforms.Add((solution, projectId) =>
        {
            var compilationOptions = (CSharpCompilationOptions)solution.GetProject(projectId)!.CompilationOptions!;
            return solution.WithProjectCompilationOptions(projectId, compilationOptions.WithAllowUnsafe(true));
        });
        await test.RunAsync(XunitCancellationToken);
    }
}
