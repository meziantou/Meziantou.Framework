using IsTypeAnalyzerType = Meziantou.Framework.Analyzers.Assertions.IsTypeAnalyzer;
using IsTypeCodeFixProviderType = Meziantou.Framework.Analyzers.Assertions.IsTypeCodeFixProvider;

namespace Meziantou.Framework.Tests;

public sealed class IsTypeRuleTests : AssertionsAnalyzerTestBase
{
    [Fact]
    public async Task Analyzer_ReportDiagnostic_ForIsTypeWithStaticType()
    {
        var source = """
            using Meziantou.Framework.Assertions;

            namespace Sample;

            public static class SampleType
            {
            }

            public static class TestClass
            {
                public static void M(object actual)
                {
                    {|MFAS0003:Assert.IsType(typeof(SampleType), actual)|};
                }
            }
            """;

        await CreateAnalyzerTest<IsTypeAnalyzerType>(source).RunAsync(XunitCancellationToken);
    }

    [Fact]
    public async Task Analyzer_ReportDiagnostic_ForIsTypeWithAbstractType()
    {
        var source = """
            using Meziantou.Framework.Assertions;

            namespace Sample;

            public abstract class SampleType
            {
            }

            public static class TestClass
            {
                public static void M(object actual)
                {
                    {|MFAS0003:Assert.IsType<SampleType>(actual)|};
                }
            }
            """;

        await CreateAnalyzerTest<IsTypeAnalyzerType>(source).RunAsync(XunitCancellationToken);
    }

    [Fact]
    public async Task Analyzer_DoesNotReportDiagnostic_ForConcreteType()
    {
        var source = """
            using Meziantou.Framework.Assertions;

            namespace Sample;

            public class SampleType
            {
            }

            public static class TestClass
            {
                public static void M(object actual)
                {
                    _ = Assert.IsType<SampleType>(actual);
                    _ = Assert.IsType(typeof(SampleType), actual);
                }
            }
            """;

        await CreateAnalyzerTest<IsTypeAnalyzerType>(source).RunAsync(XunitCancellationToken);
    }

    [Theory]
    [InlineData("{|MFAS0003:Assert.IsNotType<IDisposable>(actual)|}", "Assert.IsNotAssignableTo<IDisposable>(actual)")]
    [InlineData("{|MFAS0003:Assert.IsNotType<AbstractType>(actual, /* reason */ \"message\")|}", "Assert.IsNotAssignableTo<AbstractType>(actual, /* reason */ \"message\")")]
    [InlineData("{|MFAS0003:Assert.IsNotType(typeof(IDisposable), actual)|}", "Assert.IsNotAssignableTo(typeof(IDisposable), actual)")]
    [InlineData("{|MFAS0003:Assert.IsType<IDisposable>(actual)|}", "Assert.IsAssignableTo<IDisposable>(actual)")]
    public async Task Analyzer_ReportDiagnostic_AndCodeFix_ForTypesWithoutInstances(string assertion, string fixedAssertion)
    {
        static string CreateSource(string assertion) => $$"""
            using System;
            using Meziantou.Framework.Assertions;

            namespace Sample;

            public abstract class AbstractType
            {
            }

            public static class TestClass
            {
                public static void M(object actual)
                {
                    {{assertion}};
                }
            }
            """;

        await CreateCodeFixTest<IsTypeAnalyzerType, IsTypeCodeFixProviderType>(CreateSource(assertion), CreateSource(fixedAssertion)).RunAsync(XunitCancellationToken);
    }

    [Fact]
    public async Task Analyzer_ReportDiagnostic_WithoutCodeFix_ForStaticType()
    {
        var source = """
            using System;
            using Meziantou.Framework.Assertions;

            namespace Sample;

            public static class TestClass
            {
                public static void M(object actual)
                {
                    {|MFAS0003:Assert.IsNotType(typeof(TestClass), actual)|};
                    Assert.IsNotType<string>(actual);
                }
            }
            """;

        await CreateCodeFixTest<IsTypeAnalyzerType, IsTypeCodeFixProviderType>(source, source).RunAsync(XunitCancellationToken);
    }
}
