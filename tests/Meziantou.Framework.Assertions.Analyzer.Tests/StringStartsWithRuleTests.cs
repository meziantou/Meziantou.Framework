using StringStartsWithAnalyzerType = Meziantou.Framework.Analyzers.Assertions.StringStartsWithAnalyzer;
using StringStartsWithCodeFixProviderType = Meziantou.Framework.Analyzers.Assertions.StringStartsWithCodeFixProvider;

namespace Meziantou.Framework.Tests;

public sealed class StringStartsWithRuleTests : AssertionsAnalyzerTestBase
{
    [Fact]
    public async Task Analyzer_ReportDiagnostic_AndCodeFix_ForAssertTrueStringStartsWith()
    {
        var source = """
            using Meziantou.Framework.Assertions;

            namespace Sample;

            public static class TestClass
            {
                public static void M(string value)
                {
                    Assert.True({|MFAS0018:value.StartsWith("abc")|});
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
                    Assert.StartsWith("abc", value, System.StringComparison.CurrentCulture);
                }
            }
            """;

        await CreateCodeFixTest<StringStartsWithAnalyzerType, StringStartsWithCodeFixProviderType>(source, fixedSource).RunAsync(XunitCancellationToken);
    }

    [Fact]
    public async Task Analyzer_ReportDiagnostic_AndCodeFix_ForAssertFalseStringStartsWith()
    {
        var source = """
            using Meziantou.Framework.Assertions;

            namespace Sample;

            public static class TestClass
            {
                public static void M(string value)
                {
                    Assert.False({|MFAS0019:value.StartsWith("abc")|});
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
                    Assert.DoesNotStartWith("abc", value, System.StringComparison.CurrentCulture);
                }
            }
            """;

        await CreateCodeFixTest<StringStartsWithAnalyzerType, StringStartsWithCodeFixProviderType>(source, fixedSource).RunAsync(XunitCancellationToken);
    }

    [Fact]
    public async Task Analyzer_ReportDiagnostic_AndCodeFix_ForAssertTrueStringStartsWithIgnoreCase()
    {
        var source = """
            using System;
            using Meziantou.Framework.Assertions;

            namespace Sample;

            public static class TestClass
            {
                public static void M(string value)
                {
                    Assert.True({|MFAS0018:value.StartsWith("abc", StringComparison.OrdinalIgnoreCase)|});
                }
            }
            """;

        var fixedSource = """
            using System;
            using Meziantou.Framework.Assertions;

            namespace Sample;

            public static class TestClass
            {
                public static void M(string value)
                {
                    Assert.StartsWith("abc", value, true);
                }
            }
            """;

        await CreateCodeFixTest<StringStartsWithAnalyzerType, StringStartsWithCodeFixProviderType>(source, fixedSource).RunAsync(XunitCancellationToken);
    }

    [Fact]
    public async Task Analyzer_ReportDiagnostic_AndCodeFix_ForAssertTrueStringStartsWithIgnoreCaseBool()
    {
        var source = """
            using Meziantou.Framework.Assertions;

            namespace Sample;

            public static class TestClass
            {
                public static void M(string value)
                {
                    Assert.True({|MFAS0018:value.StartsWith("abc", ignoreCase: true, culture: null)|});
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
                    Assert.StartsWith("abc", value, System.StringComparison.CurrentCultureIgnoreCase);
                }
            }
            """;

        await CreateCodeFixTest<StringStartsWithAnalyzerType, StringStartsWithCodeFixProviderType>(source, fixedSource).RunAsync(XunitCancellationToken);
    }

    [Theory]
    [InlineData("""Assert.True({|MFAS0018:value.StartsWith("abc")|}, "message")""", """Assert.StartsWith("abc", value, StringComparison.CurrentCulture, message: "message")""")]
    [InlineData("""Assert.False({|MFAS0019:value.StartsWith("abc", true, null)|})""", """Assert.DoesNotStartWith("abc", value, StringComparison.CurrentCultureIgnoreCase)""")]
    [InlineData("""Assert.True({|MFAS0018:value.StartsWith("abc", false, null)|})""", """Assert.StartsWith("abc", value, StringComparison.CurrentCulture)""")]
    [InlineData("""Assert.True({|MFAS0018:value.StartsWith("abc", StringComparison.Ordinal)|})""", """Assert.StartsWith("abc", value)""")]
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

        await CreateCodeFixTest<StringStartsWithAnalyzerType, StringStartsWithCodeFixProviderType>(CreateSource(assertion), CreateSource(fixedAssertion)).RunAsync(XunitCancellationToken);
    }
}
