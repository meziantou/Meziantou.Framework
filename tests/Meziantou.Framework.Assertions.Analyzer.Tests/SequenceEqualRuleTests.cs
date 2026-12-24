using Microsoft.CodeAnalysis.CSharp;
using SequenceEqualAnalyzerType = Meziantou.Framework.Analyzers.Assertions.SequenceEqualAnalyzer;
using SequenceEqualCodeFixProviderType = Meziantou.Framework.Analyzers.Assertions.SequenceEqualCodeFixProvider;

namespace Meziantou.Framework.Tests;

public sealed class SequenceEqualRuleTests : AssertionsAnalyzerTestBase
{
    [Theory]
    [InlineData("Assert.True({|MFAS0035:actual.SequenceEqual(expected)|});", "Assert.Equal(expected, actual);")]
    [InlineData("Assert.False({|MFAS0036:actual.SequenceEqual(expected)|});", "Assert.NotEqual(expected, actual);")]
    public async Task Analyzer_ReportDiagnostic_AndCodeFix_ForSequenceEqual(string assertion, string fixedAssertion)
    {
        var source = $$"""
            using System.Collections.Generic;
            using System.Linq;
            using Meziantou.Framework.Assertions;

            namespace Sample;

            public static class TestClass
            {
                public static void M(List<int> actual, List<int> expected)
                {
                    {{assertion}}
                }
            }
            """;

        var fixedSource = $$"""
            using System.Collections.Generic;
            using System.Linq;
            using Meziantou.Framework.Assertions;

            namespace Sample;

            public static class TestClass
            {
                public static void M(List<int> actual, List<int> expected)
                {
                    {{fixedAssertion}}
                }
            }
            """;

        await CreateCodeFixTest<SequenceEqualAnalyzerType, SequenceEqualCodeFixProviderType>(source, fixedSource).RunAsync(XunitCancellationToken);
    }

    [Fact]
    public async Task Analyzer_DoesNotReportDiagnostic_ForCustomSequenceEqualAndComparerOverload()
    {
        var source = """
            using System.Collections.Generic;
            using System.Linq;
            using Meziantou.Framework.Assertions;

            namespace Sample;

            public sealed class CustomCollection
            {
                public bool SequenceEqual(CustomCollection other) => true;
            }

            public static class TestClass
            {
                public static void M(CustomCollection a, CustomCollection b, List<int> actual, List<int> expected)
                {
                    Assert.True(a.SequenceEqual(b));

                    // The comparer overload has no matching rewrite
                    Assert.True(actual.SequenceEqual(expected, EqualityComparer<int>.Default));
                }
            }
            """;

        await CreateAnalyzerTest<SequenceEqualAnalyzerType>(source).RunAsync(XunitCancellationToken);
    }

    [Fact]
    public async Task Analyzer_ReportDiagnostic_AndCodeFix_ForStaticInvocationForm()
    {
        var source = """
            using System.Collections.Generic;
            using System.Linq;
            using Meziantou.Framework.Assertions;

            namespace Sample;

            public static class TestClass
            {
                public static void M(List<int> actual, List<int> expected)
                {
                    Assert.True({|MFAS0035:Enumerable.SequenceEqual(actual, expected)|});
                }
            }
            """;

        var fixedSource = """
            using System.Collections.Generic;
            using System.Linq;
            using Meziantou.Framework.Assertions;

            namespace Sample;

            public static class TestClass
            {
                public static void M(List<int> actual, List<int> expected)
                {
                    Assert.Equal(expected, actual);
                }
            }
            """;

        await CreateCodeFixTest<SequenceEqualAnalyzerType, SequenceEqualCodeFixProviderType>(source, fixedSource).RunAsync(XunitCancellationToken);
    }

    [Theory]
    [InlineData(LanguageVersion.CSharp13)]
    [InlineData(LanguageVersion.CSharp14)]
    public async Task Analyzer_ReportDiagnostic_AndCodeFix_ForArrays(LanguageVersion languageVersion)
    {
        var source = """
            using System;
            using System.Linq;
            using Meziantou.Framework.Assertions;

            namespace Sample;

            public static class TestClass
            {
                public static void M(int[] actual, int[] expected, string[] actualNames, string[] expectedNames)
                {
                    Assert.True({|MFAS0035:actual.SequenceEqual(expected)|});
                    Assert.False({|MFAS0036:actual.SequenceEqual(expected)|}, "message");
                    Assert.True({|MFAS0035:actualNames.SequenceEqual(expectedNames)|});
                }
            }
            """;

        var fixedSource = """
            using System;
            using System.Linq;
            using Meziantou.Framework.Assertions;

            namespace Sample;

            public static class TestClass
            {
                public static void M(int[] actual, int[] expected, string[] actualNames, string[] expectedNames)
                {
                    Assert.Equal(expected, actual);
                    Assert.NotEqual(expected, actual, message: "message");
                    Assert.Equal(expectedNames, actualNames);
                }
            }
            """;

        var test = CreateCodeFixTest<SequenceEqualAnalyzerType, SequenceEqualCodeFixProviderType>(source, fixedSource);
        SetLanguageVersion(test, languageVersion);
        await test.RunAsync(XunitCancellationToken);
    }

    [Theory]
    [InlineData("int[]")]
    [InlineData("object")]
    [InlineData("List<int>")]
    [InlineData("IDisposable")]
    [InlineData("ReadOnlyMemory<int>")]
    [InlineData("KeyValuePair<string, int[]>")]
    [InlineData("(int, object)")]
    [InlineData("Tuple<int, int[]>")]
    [InlineData("(int, int[])?")]
    public async Task Analyzer_DoesNotReportDiagnostic_WhenTheItemsMayBeComparedByContent(string itemType)
    {
        var source = $$"""
            using System;
            using System.Collections.Generic;
            using System.Linq;
            using Meziantou.Framework.Assertions;

            namespace Sample;

            public static class TestClass
            {
                public static void M(List<{{itemType}}> actual, List<{{itemType}}> expected)
                {
                    Assert.True(actual.SequenceEqual(expected));
                    Assert.False(actual.SequenceEqual(expected));
                }
            }
            """;

        await CreateAnalyzerTest<SequenceEqualAnalyzerType>(source).RunAsync(XunitCancellationToken);
    }

    [Theory]
    [InlineData("int")]
    [InlineData("string")]
    [InlineData("DayOfWeek")]
    [InlineData("Version")]
    [InlineData("Customer")]
    [InlineData("(int, string)")]
    [InlineData("KeyValuePair<string, int>")]
    public async Task Analyzer_ReportDiagnostic_ForItemsThatAreNotCollections(string itemType)
    {
        var source = $$"""
            using System;
            using System.Collections.Generic;
            using System.Linq;
            using Meziantou.Framework.Assertions;

            namespace Sample;

            public class Customer { }

            public static class TestClass
            {
                public static void M(List<{{itemType}}> actual, List<{{itemType}}> expected)
                {
                    Assert.True({|MFAS0035:actual.SequenceEqual(expected)|});
                }
            }
            """;

        await CreateAnalyzerTest<SequenceEqualAnalyzerType>(source).RunAsync(XunitCancellationToken);
    }
}
