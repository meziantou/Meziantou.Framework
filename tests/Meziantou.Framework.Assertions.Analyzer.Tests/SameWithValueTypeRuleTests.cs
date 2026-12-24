using SameWithValueTypeAnalyzerType = Meziantou.Framework.Analyzers.Assertions.SameWithValueTypeAnalyzer;
using SameWithValueTypeCodeFixProviderType = Meziantou.Framework.Analyzers.Assertions.SameWithValueTypeCodeFixProvider;

namespace Meziantou.Framework.Tests;

public sealed class SameWithValueTypeRuleTests : AssertionsAnalyzerTestBase
{
    [Fact]
    public async Task Analyzer_ReportDiagnostic_AndCodeFix_ForAssertSameWithValueType()
    {
        var source = """
            using Meziantou.Framework.Assertions;

            namespace Sample;

            public static class TestClass
            {
                public static void M(int expected, int actual)
                {
                    {|MFAS0010:Assert.Same(expected, actual)|};
                }
            }
            """;

        var fixedSource = """
            using Meziantou.Framework.Assertions;

            namespace Sample;

            public static class TestClass
            {
                public static void M(int expected, int actual)
                {
                    Assert.Equal(expected, actual);
                }
            }
            """;

        await CreateCodeFixTest<SameWithValueTypeAnalyzerType, SameWithValueTypeCodeFixProviderType>(source, fixedSource).RunAsync(XunitCancellationToken);
    }

    [Fact]
    public async Task Analyzer_ReportDiagnostic_AndCodeFix_ForAssertNotSameWithValueType()
    {
        var source = """
            using Meziantou.Framework.Assertions;

            namespace Sample;

            public static class TestClass
            {
                public static void M(int expected, int actual)
                {
                    {|MFAS0011:Assert.NotSame(expected, actual)|};
                }
            }
            """;

        var fixedSource = """
            using Meziantou.Framework.Assertions;

            namespace Sample;

            public static class TestClass
            {
                public static void M(int expected, int actual)
                {
                    Assert.NotEqual(expected, actual);
                }
            }
            """;

        await CreateCodeFixTest<SameWithValueTypeAnalyzerType, SameWithValueTypeCodeFixProviderType>(source, fixedSource).RunAsync(XunitCancellationToken);
    }

    [Fact]
    public async Task Analyzer_ReportDiagnostic_AndCodeFix_ForAssertSameWithValueTypeAndReferenceType()
    {
        var source = """
            using Meziantou.Framework.Assertions;

            namespace Sample;

            public static class TestClass
            {
                public static void M(object expected, int actual)
                {
                    {|MFAS0010:Assert.Same(expected, actual)|};
                }
            }
            """;

        var fixedSource = """
            using Meziantou.Framework.Assertions;

            namespace Sample;

            public static class TestClass
            {
                public static void M(object expected, int actual)
                {
                    Assert.Equal(expected, actual);
                }
            }
            """;

        await CreateCodeFixTest<SameWithValueTypeAnalyzerType, SameWithValueTypeCodeFixProviderType>(source, fixedSource).RunAsync(XunitCancellationToken);
    }

    [Fact]
    public async Task Analyzer_ReportDiagnostic_AndCodeFix_ForAssertNotSameWithReferenceTypeAndValueType()
    {
        var source = """
            using Meziantou.Framework.Assertions;

            namespace Sample;

            public static class TestClass
            {
                public static void M(int expected, object actual)
                {
                    {|MFAS0011:Assert.NotSame(expected, actual)|};
                }
            }
            """;

        var fixedSource = """
            using Meziantou.Framework.Assertions;

            namespace Sample;

            public static class TestClass
            {
                public static void M(int expected, object actual)
                {
                    Assert.NotEqual(expected, actual);
                }
            }
            """;

        await CreateCodeFixTest<SameWithValueTypeAnalyzerType, SameWithValueTypeCodeFixProviderType>(source, fixedSource).RunAsync(XunitCancellationToken);
    }

    [Fact]
    public async Task Analyzer_NoDiagnostic_WhenReferenceIdentityCanSucceed()
    {
        var source = """
            using Meziantou.Framework.Assertions;

            namespace Sample;

            public static class TestClass
            {
                public static void M<T>(object obj, string str, int? nullable, T value)
                {
                    Assert.Same(obj, str);
                    Assert.NotSame(obj, str);
                    Assert.Same(obj, nullable);
                    Assert.Same(null, nullable);
                    Assert.NotSame(nullable, obj);
                    Assert.Same(obj, value);
                }
            }
            """;

        await CreateAnalyzerTest<SameWithValueTypeAnalyzerType>(source).RunAsync(XunitCancellationToken);
    }

    [Theory]
    [InlineData("""{|MFAS0010:Assert.Same(1, 2, "message")|}""", """Assert.Equal(1, 2, message: "message")""")]
    [InlineData("""{|MFAS0011:Assert.NotSame(1, 2, "message")|}""", """Assert.NotEqual(1, 2, message: "message")""")]
    [InlineData("""{|MFAS0010:Assert.Same(1, /* a */ 2, /* b */ "message" /* c */)|}""", """Assert.Equal(1, /* a */ 2, /* b */ message: "message" /* c */)""")]
    [InlineData("""{|MFAS0010:Assert.Same(expected: 1, actual: 2, message: "message")|}""", """Assert.Equal(expected: 1, actual: 2, message: "message")""")]
    public async Task Analyzer_ReportDiagnostic_AndCodeFix_KeepsTheMessage(string assertion, string fixedAssertion)
    {
        static string CreateSource(string assertion) => $$"""
            using Meziantou.Framework.Assertions;

            namespace Sample;

            public static class TestClass
            {
                public static void M()
                {
                    {{assertion}};
                }
            }
            """;

        await CreateCodeFixTest<SameWithValueTypeAnalyzerType, SameWithValueTypeCodeFixProviderType>(CreateSource(assertion), CreateSource(fixedAssertion)).RunAsync(XunitCancellationToken);
    }
}
