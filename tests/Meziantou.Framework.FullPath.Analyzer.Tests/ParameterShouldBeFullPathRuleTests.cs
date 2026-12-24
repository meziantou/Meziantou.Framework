using ParameterShouldBeFullPathAnalyzerType = Meziantou.Framework.Analyzers.FullPath.ParameterShouldBeFullPathAnalyzer;

namespace Meziantou.Framework.Tests;

public sealed class ParameterShouldBeFullPathRuleTests : FullPathAnalyzerTestBase
{
    [Fact]
    public async Task Analyzer_ReportDiagnostic_WhenEveryCallSitePassesAFullPath()
    {
        var source = """
            using Meziantou.Framework;

            namespace Sample
            {
                public static class TestClass
                {
                    public static void M(FullPath value1, FullPath value2)
                    {
                        Process(value1);
                        Process(value2);
                    }

                    private static void Process(string {|MFFP0014:path|})
                    {
                    }
                }
            }
            """;

        await CreateAnalyzerTest<ParameterShouldBeFullPathAnalyzerType>(source).RunAsync(XunitCancellationToken);
    }

    [Fact]
    public async Task Analyzer_ReportDiagnostic_ForLocalFunction()
    {
        var source = """
            using Meziantou.Framework;

            namespace Sample
            {
                public static class TestClass
                {
                    public static void M(FullPath fullPath)
                    {
                        Process(fullPath);

                        static void Process(string {|MFFP0014:path|})
                        {
                        }
                    }
                }
            }
            """;

        await CreateAnalyzerTest<ParameterShouldBeFullPathAnalyzerType>(source).RunAsync(XunitCancellationToken);
    }

    [Fact]
    public async Task Analyzer_DoesNotReportDiagnostic_WhenAnyCallSitePassesAString()
    {
        var source = """
            using Meziantou.Framework;

            namespace Sample
            {
                public static class TestClass
                {
                    public static void M(FullPath fullPath)
                    {
                        Process(fullPath);
                        Process("text");
                    }

                    private static void Process(string path)
                    {
                    }
                }
            }
            """;

        await CreateAnalyzerTest<ParameterShouldBeFullPathAnalyzerType>(source).RunAsync(XunitCancellationToken);
    }

    [Fact]
    public async Task Analyzer_ReportDiagnostic_ForInternalMethod()
    {
        var source = """
            using Meziantou.Framework;

            namespace Sample
            {
                public static class TestClass
                {
                    public static void M(FullPath fullPath)
                    {
                        Process(fullPath);
                    }

                    internal static void Process(string {|MFFP0014:path|})
                    {
                    }
                }
            }
            """;

        await CreateAnalyzerTest<ParameterShouldBeFullPathAnalyzerType>(source).RunAsync(XunitCancellationToken);
    }

    [Fact]
    public async Task Analyzer_ReportDiagnostic_ForPublicMethodOfATypeThatIsNotVisibleOutsideOfTheAssembly()
    {
        var source = """
            using Meziantou.Framework;

            namespace Sample
            {
                internal static class Helper
                {
                    public static void Process(string {|MFFP0014:path|})
                    {
                    }
                }

                public static class TestClass
                {
                    public static void M(FullPath fullPath)
                    {
                        Helper.Process(fullPath);
                    }
                }
            }
            """;

        await CreateAnalyzerTest<ParameterShouldBeFullPathAnalyzerType>(source).RunAsync(XunitCancellationToken);
    }

    [Fact]
    public async Task Analyzer_DoesNotReportDiagnostic_ForMethodVisibleOutsideOfTheAssembly()
    {
        var source = """
            using Meziantou.Framework;

            namespace Sample
            {
                public static class TestClass
                {
                    public static void M(FullPath fullPath)
                    {
                        Process(fullPath);
                    }

                    public static void Process(string path)
                    {
                    }
                }
            }
            """;

        await CreateAnalyzerTest<ParameterShouldBeFullPathAnalyzerType>(source).RunAsync(XunitCancellationToken);
    }

    [Fact]
    public async Task Analyzer_DoesNotReportDiagnostic_ForProtectedMethod()
    {
        var source = """
            using Meziantou.Framework;

            namespace Sample
            {
                public class TestClass
                {
                    public void M(FullPath fullPath)
                    {
                        Process(fullPath);
                    }

                    protected void Process(string path)
                    {
                    }
                }
            }
            """;

        await CreateAnalyzerTest<ParameterShouldBeFullPathAnalyzerType>(source).RunAsync(XunitCancellationToken);
    }

    [Fact]
    public async Task Analyzer_DoesNotReportDiagnostic_WhenMethodIsNeverCalled()
    {
        var source = """
            namespace Sample
            {
                public static class TestClass
                {
                    private static void Process(string path)
                    {
                    }
                }
            }
            """;

        await CreateAnalyzerTest<ParameterShouldBeFullPathAnalyzerType>(source).RunAsync(XunitCancellationToken);
    }

    [Fact]
    public async Task Analyzer_DoesNotReportDiagnostic_WhenMethodIsUsedAsADelegate()
    {
        var source = """
            using System;
            using Meziantou.Framework;

            namespace Sample
            {
                public static class TestClass
                {
                    public static Action<string> M(FullPath fullPath)
                    {
                        Process(fullPath);
                        return Process;
                    }

                    private static void Process(string path)
                    {
                    }
                }
            }
            """;

        await CreateAnalyzerTest<ParameterShouldBeFullPathAnalyzerType>(source).RunAsync(XunitCancellationToken);
    }

    [Fact]
    public async Task Analyzer_DoesNotReportDiagnostic_ForNullableParameter()
    {
        var source = """
            #nullable enable
            using Meziantou.Framework;

            namespace Sample
            {
                public static class TestClass
                {
                    public static void M(FullPath fullPath)
                    {
                        Process(fullPath);
                    }

                    private static void Process(string? path)
                    {
                    }
                }
            }
            """;

        await CreateAnalyzerTest<ParameterShouldBeFullPathAnalyzerType>(source).RunAsync(XunitCancellationToken);
    }

    [Fact]
    public async Task Analyzer_DoesNotReportDiagnostic_ForOptionalParameter()
    {
        var source = """
            using Meziantou.Framework;

            namespace Sample
            {
                public static class TestClass
                {
                    public static void M(FullPath fullPath)
                    {
                        Process(fullPath);
                    }

                    private static void Process(string path = "")
                    {
                    }
                }
            }
            """;

        await CreateAnalyzerTest<ParameterShouldBeFullPathAnalyzerType>(source).RunAsync(XunitCancellationToken);
    }

    [Fact]
    public async Task Analyzer_DoesNotReportDiagnostic_WhenGeneratedCodePassesAString()
    {
        var source = """
            using System.CodeDom.Compiler;
            using System.IO;
            using Meziantou.Framework;

            internal static class Helper
            {
                internal static bool Exists(string path) => File.Exists(path);
                internal static void M(FullPath p) => Exists(p);
            }

            [GeneratedCode("x", "1")]
            internal static class Generated
            {
                internal static void M(string s) => Helper.Exists(s);
                internal static void M(FullPath s) => NotReported(s);
                internal static void NotReported(string path) { }
            }
            """;

        await CreateAnalyzerTest<ParameterShouldBeFullPathAnalyzerType>(source).RunAsync(XunitCancellationToken);
    }

    [Fact]
    public async Task Analyzer_OnlyReportsPrivateMethods_WhenTheAssemblyHasInternalsVisibleTo()
    {
        var source = """
            using System.Runtime.CompilerServices;
            using Meziantou.Framework;

            [assembly: InternalsVisibleTo("My.Tests")]

            internal static class Helper
            {
                internal static void Internal(string path) { }
                private static void Private(string {|MFFP0014:path|}) { }

                internal static void M(FullPath p)
                {
                    Internal(p);
                    Private(p);
                    Local(p);
                    Nested.InPrivateType(p);

                    static void Local(string {|MFFP0014:path|}) { }
                }

                private static class Nested
                {
                    internal static void InPrivateType(string {|MFFP0014:path|}) { }
                }
            }
            """;

        await CreateAnalyzerTest<ParameterShouldBeFullPathAnalyzerType>(source).RunAsync(XunitCancellationToken);
    }
}
