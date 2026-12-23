using CollectionContainsPredicateAnalyzerType = Meziantou.Framework.Analyzers.Assertions.CollectionContainsPredicateAnalyzer;
using CollectionContainsPredicateCodeFixProviderType = Meziantou.Framework.Analyzers.Assertions.CollectionContainsPredicateCodeFixProvider;

namespace Meziantou.Framework.Tests;

public sealed class CollectionContainsPredicateRuleTests : AssertionsAnalyzerTestBase
{
    [Fact]
    public async Task Analyzer_ReportDiagnostic_AndCodeFix_ForContainsWithEqualityPredicate()
    {
        var source = """
            using System.Collections.Generic;
            using Meziantou.Framework.Assertions;

            namespace Sample;

            public static class TestClass
            {
                public static void M(List<int> collection)
                {
                    {|MFAS0054:Assert.Contains(collection, x => x == 1)|};
                }
            }
            """;

        var fixedSource = """
            using System.Collections.Generic;
            using Meziantou.Framework.Assertions;

            namespace Sample;

            public static class TestClass
            {
                public static void M(List<int> collection)
                {
                    Assert.Contains(1, collection);
                }
            }
            """;

        await CreateCodeFixTest<CollectionContainsPredicateAnalyzerType, CollectionContainsPredicateCodeFixProviderType>(source, fixedSource).RunAsync(XunitCancellationToken);
    }

    [Fact]
    public async Task Analyzer_ReportDiagnostic_AndCodeFix_ForDoesNotContainWithEqualityPredicate()
    {
        var source = """
            using System.Collections.Generic;
            using Meziantou.Framework.Assertions;

            namespace Sample;

            public static class TestClass
            {
                public static void M(List<string> collection, string expected)
                {
                    {|MFAS0055:Assert.DoesNotContain(collection, x => expected == x)|};
                }
            }
            """;

        var fixedSource = """
            using System.Collections.Generic;
            using Meziantou.Framework.Assertions;

            namespace Sample;

            public static class TestClass
            {
                public static void M(List<string> collection, string expected)
                {
                    Assert.DoesNotContain(expected, collection);
                }
            }
            """;

        await CreateCodeFixTest<CollectionContainsPredicateAnalyzerType, CollectionContainsPredicateCodeFixProviderType>(source, fixedSource).RunAsync(XunitCancellationToken);
    }

    [Fact]
    public async Task Analyzer_ReportDiagnostic_AndCodeFix_KeepsMessageAsNamedArgument()
    {
        var source = """
            using System.Collections.Generic;
            using Meziantou.Framework.Assertions;

            namespace Sample;

            public static class TestClass
            {
                public static void M(List<int> collection)
                {
                    {|MFAS0054:Assert.Contains(collection, x => x == 1, "message")|};
                }
            }
            """;

        var fixedSource = """
            using System.Collections.Generic;
            using Meziantou.Framework.Assertions;

            namespace Sample;

            public static class TestClass
            {
                public static void M(List<int> collection)
                {
                    Assert.Contains(1, collection, message: "message");
                }
            }
            """;

        await CreateCodeFixTest<CollectionContainsPredicateAnalyzerType, CollectionContainsPredicateCodeFixProviderType>(source, fixedSource).RunAsync(XunitCancellationToken);
    }

    [Fact]
    public async Task Analyzer_ReportDiagnostic_AndCodeFix_ForEnumValue()
    {
        var source = """
            using System.Collections.Generic;
            using Meziantou.Framework.Assertions;

            namespace Sample;

            public enum Sample1 { A, B }

            public static class TestClass
            {
                public static void M(List<Sample1> collection)
                {
                    {|MFAS0054:Assert.Contains(collection, x => x == Sample1.B)|};
                }
            }
            """;

        var fixedSource = """
            using System.Collections.Generic;
            using Meziantou.Framework.Assertions;

            namespace Sample;

            public enum Sample1 { A, B }

            public static class TestClass
            {
                public static void M(List<Sample1> collection)
                {
                    Assert.Contains(Sample1.B, collection);
                }
            }
            """;

        await CreateCodeFixTest<CollectionContainsPredicateAnalyzerType, CollectionContainsPredicateCodeFixProviderType>(source, fixedSource).RunAsync(XunitCancellationToken);
    }

    [Fact]
    public async Task Analyzer_DoesNotReportDiagnostic_ForPredicateUsingTheItem()
    {
        var source = """
            using System.Collections.Generic;
            using Meziantou.Framework.Assertions;

            namespace Sample;

            public static class TestClass
            {
                public static void M(List<int> collection)
                {
                    Assert.Contains(collection, x => x > 0);
                    Assert.Contains(collection, x => x == x + 1);
                }
            }
            """;

        await CreateAnalyzerTest<CollectionContainsPredicateAnalyzerType>(source).RunAsync(XunitCancellationToken);
    }

    [Fact]
    public async Task Analyzer_DoesNotReportDiagnostic_ForFloatingPointValue()
    {
        var source = """
            using System.Collections.Generic;
            using Meziantou.Framework.Assertions;

            namespace Sample;

            public static class TestClass
            {
                public static void M(List<double> collection)
                {
                    Assert.Contains(collection, x => x == 1d);
                }
            }
            """;

        await CreateAnalyzerTest<CollectionContainsPredicateAnalyzerType>(source).RunAsync(XunitCancellationToken);
    }

    [Fact]
    public async Task Analyzer_DoesNotReportDiagnostic_ForCustomType()
    {
        var source = """
            using System.Collections.Generic;
            using Meziantou.Framework.Assertions;

            namespace Sample;

            public sealed class Item
            {
                public int Value { get; set; }
            }

            public static class TestClass
            {
                public static void M(List<Item> collection, Item expected)
                {
                    Assert.Contains(collection, x => x == expected);
                }
            }
            """;

        await CreateAnalyzerTest<CollectionContainsPredicateAnalyzerType>(source).RunAsync(XunitCancellationToken);
    }

    [Fact]
    public async Task Analyzer_DoesNotReportDiagnostic_ForExpectedValueAssertion()
    {
        var source = """
            using System.Collections.Generic;
            using Meziantou.Framework.Assertions;

            namespace Sample;

            public static class TestClass
            {
                public static void M(List<int> collection)
                {
                    Assert.Contains(1, collection);
                    Assert.DoesNotContain(1, collection);
                }
            }
            """;

        await CreateAnalyzerTest<CollectionContainsPredicateAnalyzerType>(source).RunAsync(XunitCancellationToken);
    }

    [Theory]
    [InlineData("uint", "x => x == 1", "(uint)1")]
    [InlineData("uint", "x => 1 == x", "(uint)1")]
    [InlineData("ulong", "x => x == 1", "(ulong)1")]
    [InlineData("Sample1", "x => x == 0", "(Sample1)0")]
    [InlineData("long", "x => x == 1", "1")]
    public async Task Analyzer_ReportDiagnostic_AndCodeFix_KeepsTheConversionOfTheExpectedValue(string itemType, string predicate, string expected)
    {
        var source = $$"""
            using System.Collections.Generic;
            using Meziantou.Framework.Assertions;

            namespace Sample;

            public enum Sample1 { A, B }

            public static class TestClass
            {
                public static void AssertContains(List<{{itemType}}> collection)
                {
                    {|MFAS0054:Assert.Contains(collection, {{predicate}})|};
                }

                public static void AssertDoesNotContain(List<{{itemType}}> collection)
                {
                    {|MFAS0055:Assert.DoesNotContain(collection, {{predicate}})|};
                }
            }
            """;

        var fixedSource = $$"""
            using System.Collections.Generic;
            using Meziantou.Framework.Assertions;

            namespace Sample;

            public enum Sample1 { A, B }

            public static class TestClass
            {
                public static void AssertContains(List<{{itemType}}> collection)
                {
                    Assert.Contains({{expected}}, collection);
                }

                public static void AssertDoesNotContain(List<{{itemType}}> collection)
                {
                    Assert.DoesNotContain({{expected}}, collection);
                }
            }
            """;

        await CreateCodeFixTest<CollectionContainsPredicateAnalyzerType, CollectionContainsPredicateCodeFixProviderType>(source, fixedSource).RunAsync(XunitCancellationToken);

        string[] collections = ["[]", $"[({itemType})0]", $"[({itemType})1]", $"[({itemType})0, ({itemType})1]"];
        await AssertCodeFixKeepsTheResultsAsync(source, fixedSource, collections.SelectMany(collection => new[] { $"TestClass.AssertContains({collection})", $"TestClass.AssertDoesNotContain({collection})" }));
    }

    [Theory]
    [InlineData("ISet<string>")]
    [InlineData("IReadOnlySet<string>")]
    [InlineData("HashSet<string>")]
    [InlineData("SortedSet<string>")]
    [InlineData("ICollection<string>")]
    [InlineData("IEnumerable<string>")]
    [InlineData("Dictionary<string, int>.KeyCollection")]
    [InlineData("CustomCollection")]
    public async Task Analyzer_DoesNotReportDiagnostic_WhenTheCollectionMayHaveAComparer(string type)
    {
        var source = $$"""
            using System.Collections.Generic;
            using System.Collections.ObjectModel;
            using Meziantou.Framework.Assertions;

            namespace Sample;

            public class CustomCollection : KeyedCollection<string, string>
            {
                protected override string GetKeyForItem(string item) => item;
            }

            public static class TestClass
            {
                public static void M({{type}} collection)
                {
                    Assert.Contains(collection, x => x == "a");
                    Assert.DoesNotContain(collection, x => x == "a");
                }
            }
            """;

        await CreateAnalyzerTest<CollectionContainsPredicateAnalyzerType>(source).RunAsync(XunitCancellationToken);
    }

    [Theory]
    [InlineData("List<string>", "\"a\"")]
    [InlineData("string[]", "\"a\"")]
    [InlineData("Collection<string>", "\"a\"")]
    [InlineData("ImmutableArray<string>", "\"a\"")]
    [InlineData("HashSet<int>", "1")]
    [InlineData("ICollection<int>", "1")]
    public async Task Analyzer_ReportDiagnostic_AndCodeFix_WhenTheComparerDoesNotMatter(string type, string value)
    {
        var source = $$"""
            using System.Collections.Generic;
            using System.Collections.Immutable;
            using System.Collections.ObjectModel;
            using Meziantou.Framework.Assertions;

            namespace Sample;

            public static class TestClass
            {
                public static void M({{type}} collection)
                {
                    {|MFAS0054:Assert.Contains(collection, x => x == {{value}})|};
                }
            }
            """;

        var fixedSource = source.Replace($"{{|MFAS0054:Assert.Contains(collection, x => x == {value})|}}", $"Assert.Contains({value}, collection)", StringComparison.Ordinal);

        await CreateCodeFixTest<CollectionContainsPredicateAnalyzerType, CollectionContainsPredicateCodeFixProviderType>(source, fixedSource).RunAsync(XunitCancellationToken);
    }
}
