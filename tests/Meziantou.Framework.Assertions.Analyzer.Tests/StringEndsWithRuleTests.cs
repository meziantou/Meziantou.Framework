using StringEndsWithAnalyzerType = Meziantou.Framework.Analyzers.Assertions.StringEndsWithAnalyzer;
using StringEndsWithCodeFixProviderType = Meziantou.Framework.Analyzers.Assertions.StringEndsWithCodeFixProvider;

namespace Meziantou.Framework.Tests;

public sealed class StringEndsWithRuleTests : AssertionsAnalyzerTestBase
{
    [Fact]
    public async Task Analyzer_ReportDiagnostic_AndCodeFix_ForAssertTrueStringEndsWith()
    {
        var source = """
            using Meziantou.Framework.Assertions;

            namespace Sample;

            public static class TestClass
            {
                public static void M(string value)
                {
                    Assert.True({|MFAS0020:value.EndsWith("abc")|});
                }
            }
            """;

        var fixedSource = """
            using Meziantou.Framework.Assertions;

            namespace Sample;

            public static class TestClass
            {
                public static void M(string value)
                {
                    Assert.EndsWith("abc", value, System.StringComparison.CurrentCulture);
                }
            }
            """;

        await CreateCodeFixTest<StringEndsWithAnalyzerType, StringEndsWithCodeFixProviderType>(source, fixedSource).RunAsync(XunitCancellationToken);
    }

    [Fact]
    public async Task Analyzer_ReportDiagnostic_AndCodeFix_ForAssertFalseStringEndsWith()
    {
        var source = """
            using Meziantou.Framework.Assertions;

            namespace Sample;

            public static class TestClass
            {
                public static void M(string value)
                {
                    Assert.False({|MFAS0021:value.EndsWith("abc")|});
                }
            }
            """;

        var fixedSource = """
            using Meziantou.Framework.Assertions;

            namespace Sample;

            public static class TestClass
            {
                public static void M(string value)
                {
                    Assert.DoesNotEndWith("abc", value, System.StringComparison.CurrentCulture);
                }
            }
            """;

        await CreateCodeFixTest<StringEndsWithAnalyzerType, StringEndsWithCodeFixProviderType>(source, fixedSource).RunAsync(XunitCancellationToken);
    }

    [Theory]
    [InlineData("""Assert.True({|MFAS0020:value.EndsWith("abc")|}, "message")""", """Assert.EndsWith("abc", value, StringComparison.CurrentCulture, message: "message")""")]
    [InlineData("""Assert.False({|MFAS0021:value.EndsWith("abc", true, null)|})""", """Assert.DoesNotEndWith("abc", value, StringComparison.CurrentCultureIgnoreCase)""")]
    [InlineData("""Assert.True({|MFAS0020:value.EndsWith("abc", StringComparison.Ordinal)|})""", """Assert.EndsWith("abc", value)""")]
    public async Task Analyzer_ReportDiagnostic_AndCodeFix_KeepsTheComparison(string assertion, string fixedAssertion)
    {
        static string CreateSource(string assertion) => $$"""
            using System;
            using Meziantou.Framework.Assertions;

            namespace Sample;

            public static class TestClass
            {
                public static void M(string value)
                {
                    {{assertion}};
                }
            }
            """;

        await CreateCodeFixTest<StringEndsWithAnalyzerType, StringEndsWithCodeFixProviderType>(CreateSource(assertion), CreateSource(fixedAssertion)).RunAsync(XunitCancellationToken);
    }
}
