using MethodShouldReturnFullPathAnalyzerType = Meziantou.Framework.Analyzers.FullPath.MethodShouldReturnFullPathAnalyzer;

namespace Meziantou.Framework.Tests;

public sealed class MethodShouldReturnFullPathRuleTests : FullPathAnalyzerTestBase
{
    [Fact]
    public async Task Analyzer_ReportDiagnostic_WhenAllReturnsAreFullPathInStringMethod()
    {
        var source = """
            using Meziantou.Framework;

            namespace Sample
            {
                public static class TestClass
                {
                    public static string {|MFFP0011:M|}(bool condition, FullPath value1, FullPath value2)
                    {
                        if (condition)
                            return value1;

                        return value2;
                    }
                }
            }
            """;

        await CreateAnalyzerTest<MethodShouldReturnFullPathAnalyzerType>(source).RunAsync(XunitCancellationToken);
    }

    [Fact]
    public async Task Analyzer_NoDiagnostic_ForPartialMethodUsedAsDelegate()
    {
        var source = """
            using System;
            using Meziantou.Framework;

            namespace Sample
            {
                public static partial class TestClass
                {
                    public static Func<string> GetDelegate() => M;

                    private static partial string M();
                }

                public static partial class TestClass
                {
                    private static partial string M() => FullPath.Empty;
                }
            }
            """;

        await CreateAnalyzerTest<MethodShouldReturnFullPathAnalyzerType>(source).RunAsync(XunitCancellationToken);
    }

    [Fact]
    public async Task Analyzer_ReportDiagnostic_ForExpressionBodiedMethodReturningFullPathEmpty()
    {
        var source = """
            using Meziantou.Framework;

            namespace Sample
            {
                public static class TestClass
                {
                    public static string {|MFFP0011:Sample|}() => FullPath.Empty;
                }
            }
            """;

        await CreateAnalyzerTest<MethodShouldReturnFullPathAnalyzerType>(source).RunAsync(XunitCancellationToken);
    }

    [Fact]
    public async Task Analyzer_ReportDiagnostic_ForLocalFunctionReturningFullPathEmpty()
    {
        var source = """
            using Meziantou.Framework;

            namespace Sample
            {
                public static class TestClass
                {
                    public static string M()
                    {
                        string {|MFFP0011:Sample|}() => FullPath.Empty;
                        return Sample();
                    }
                }
            }
            """;

        await CreateAnalyzerTest<MethodShouldReturnFullPathAnalyzerType>(source).RunAsync(XunitCancellationToken);
    }

    [Fact]
    public async Task Analyzer_DoesNotReportDiagnostic_WhenAnyReturnIsNotFullPath()
    {
        var source = """
            using Meziantou.Framework;

            namespace Sample
            {
                public static class TestClass
                {
                    public static string M(bool condition, FullPath value)
                    {
                        if (condition)
                            return value;

                        return "text";
                    }
                }
            }
            """;

        await CreateAnalyzerTest<MethodShouldReturnFullPathAnalyzerType>(source).RunAsync(XunitCancellationToken);
    }

    [Fact]
    public async Task Analyzer_DoesNotReportDiagnostic_WhenMethodDoesNotReturnString()
    {
        var source = """
            using Meziantou.Framework;

            namespace Sample
            {
                public static class TestClass
                {
                    public static FullPath M(FullPath value)
                    {
                        return value;
                    }
                }
            }
            """;

        await CreateAnalyzerTest<MethodShouldReturnFullPathAnalyzerType>(source).RunAsync(XunitCancellationToken);
    }

    [Fact]
    public async Task Analyzer_ReportDiagnostic_WhenTheMethodContainsALambdaReturningAnotherType()
    {
        var source = """
            using System.Collections.Generic;
            using System.Linq;
            using Meziantou.Framework;

            namespace Sample
            {
                public static class TestClass
                {
                    public static string {|MFFP0011:M|}(FullPath root, IEnumerable<string> names)
                    {
                        var first = names.First(n => n.Length > 0);
                        return root / first;
                    }
                }
            }
            """;

        await CreateAnalyzerTest<MethodShouldReturnFullPathAnalyzerType>(source).RunAsync(XunitCancellationToken);
    }

    [Fact]
    public async Task Analyzer_NoDiagnostic_WhenOnlyALambdaReturnsFullPathValues()
    {
        var source = """
            using System;
            using System.Collections.Generic;
            using System.Linq;
            using Meziantou.Framework;

            namespace Sample
            {
                public static class TestClass
                {
                    public static string M(FullPath root, IEnumerable<string> names)
                    {
                        var paths = names.Select(n => root / n).ToList();
                        throw new InvalidOperationException(string.Join(", ", paths));
                    }
                }
            }
            """;

        await CreateAnalyzerTest<MethodShouldReturnFullPathAnalyzerType>(source).RunAsync(XunitCancellationToken);
    }

    [Fact]
    public async Task Analyzer_DoesNotReportDiagnostic_ForConversionOperator()
    {
        var source = """
            using Meziantou.Framework;

            public sealed class Dir
            {
                public FullPath Path { get; init; }
                public static implicit operator string(Dir d) => d.Path;
            }
            """;

        await CreateAnalyzerTest<MethodShouldReturnFullPathAnalyzerType>(source).RunAsync(XunitCancellationToken);
    }

    [Fact]
    public async Task Analyzer_DoesNotReportDiagnostic_ForMethodUsedAsDelegate()
    {
        var source = """
            using System;
            using System.CodeDom.Compiler;
            using Meziantou.Framework;

            public static class Sample
            {
                static string Get() => FullPath.CurrentDirectory();
                static readonly Func<string> F = Get;

                internal static string GetForGeneratedCode() => FullPath.CurrentDirectory();

                static string {|MFFP0011:Call|}() => FullPath.CurrentDirectory();

                static void M()
                {
                    _ = Call();
                    _ = nameof(Call);
                    Func<string> generic = Generic<int>;
                    Func<string> f = Local;

                    string Local() => FullPath.CurrentDirectory();
                    string {|MFFP0011:Local2|}() => FullPath.CurrentDirectory();
                }

                static string Generic<T>() => FullPath.CurrentDirectory();
            }

            [GeneratedCode("x", "1")]
            public static class Generated
            {
                static readonly Func<string> F = Sample.GetForGeneratedCode;
                static string NotReported() => FullPath.CurrentDirectory();
            }
            """;

        await CreateAnalyzerTest<MethodShouldReturnFullPathAnalyzerType>(source).RunAsync(XunitCancellationToken);
    }
}
