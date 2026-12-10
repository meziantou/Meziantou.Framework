using CollectionContainsAnalyzerType = Meziantou.Framework.Analyzers.Assertions.CollectionContainsAnalyzer;
using CollectionContainsCodeFixProviderType = Meziantou.Framework.Analyzers.Assertions.CollectionContainsCodeFixProvider;

namespace Meziantou.Framework.Tests;

public sealed class CollectionContainsRuleTests : AssertionsAnalyzerTestBase
{
    [Fact]
    public async Task Analyzer_ReportDiagnostic_AndCodeFix_ForAssertTrueCollectionContains()
    {
        var source = """
            using System.Collections.Generic;
            using Meziantou.Framework.Assertions;

            namespace Sample;

            public static class TestClass
            {
                public static void M(List<int> collection, int item)
                {
                    Assert.True({|MFAS0022:collection.Contains(item)|});
                }
            }
            """;

        var fixedSource = """
            using System.Collections.Generic;
            using Meziantou.Framework.Assertions;

            namespace Sample;

            public static class TestClass
            {
                public static void M(List<int> collection, int item)
                {
                    Assert.Contains(item, collection);
                }
            }
            """;

        await CreateCodeFixTest<CollectionContainsAnalyzerType, CollectionContainsCodeFixProviderType>(source, fixedSource).RunAsync(XunitCancellationToken);
    }

    [Fact]
    public async Task Analyzer_ReportDiagnostic_AndCodeFix_ForAssertFalseCollectionContains()
    {
        var source = """
            using System.Collections.Generic;
            using Meziantou.Framework.Assertions;

            namespace Sample;

            public static class TestClass
            {
                public static void M(List<int> collection, int item)
                {
                    Assert.False({|MFAS0023:collection.Contains(item)|});
                }
            }
            """;

        var fixedSource = """
            using System.Collections.Generic;
            using Meziantou.Framework.Assertions;

            namespace Sample;

            public static class TestClass
            {
                public static void M(List<int> collection, int item)
                {
                    Assert.DoesNotContain(item, collection);
                }
            }
            """;

        await CreateCodeFixTest<CollectionContainsAnalyzerType, CollectionContainsCodeFixProviderType>(source, fixedSource).RunAsync(XunitCancellationToken);
    }

    [Fact]
    public async Task Analyzer_ReportDiagnostic_AndCodeFix_ForAssertTrueDictionaryContainsKey()
    {
        var source = """
            using System.Collections.Generic;
            using Meziantou.Framework.Assertions;

            namespace Sample;

            public static class TestClass
            {
                public static void M(Dictionary<string, int> dict, string key)
                {
                    Assert.True({|MFAS0022:dict.ContainsKey(key)|}, "should contain key");
                }
            }
            """;

        var fixedSource = """
            using System.Collections.Generic;
            using Meziantou.Framework.Assertions;

            namespace Sample;

            public static class TestClass
            {
                public static void M(Dictionary<string, int> dict, string key)
                {
                    Assert.Contains(key, dict, message: "should contain key");
                }
            }
            """;

        await CreateCodeFixTest<CollectionContainsAnalyzerType, CollectionContainsCodeFixProviderType>(source, fixedSource).RunAsync(XunitCancellationToken);
    }

    [Fact]
    public async Task Analyzer_ReportDiagnostic_AndCodeFix_ForAssertFalseDictionaryContainsKey()
    {
        var source = """
            using System.Collections.Generic;
            using Meziantou.Framework.Assertions;

            namespace Sample;

            public static class TestClass
            {
                public static void M(Dictionary<string, int> dict, string key)
                {
                    Assert.False({|MFAS0023:dict.ContainsKey(key)|}, "should not contain key");
                }
            }
            """;

        var fixedSource = """
            using System.Collections.Generic;
            using Meziantou.Framework.Assertions;

            namespace Sample;

            public static class TestClass
            {
                public static void M(Dictionary<string, int> dict, string key)
                {
                    Assert.DoesNotContain(key, dict, message: "should not contain key");
                }
            }
            """;

        await CreateCodeFixTest<CollectionContainsAnalyzerType, CollectionContainsCodeFixProviderType>(source, fixedSource).RunAsync(XunitCancellationToken);
    }

    [Theory]
    [InlineData("List<byte>", "Assert.True({|MFAS0022:collection.Contains(1)|});", "Assert.Contains((byte)1, collection);", "[1]", "[2]")]
    [InlineData("List<byte>", "Assert.False({|MFAS0023:collection.Contains(1)|});", "Assert.DoesNotContain((byte)1, collection);", "[1]", "[2]")]
    [InlineData("List<short>", "Assert.True({|MFAS0022:collection.Contains(1)|});", "Assert.Contains((short)1, collection);", "[1]", "[2]")]
    [InlineData("List<short>", "Assert.False({|MFAS0023:collection.Contains(1)|});", "Assert.DoesNotContain((short)1, collection);", "[1]", "[2]")]
    [InlineData("List<short>", "Assert.True({|MFAS0022:collection.Contains(-1)|});", "Assert.Contains((short)(-1), collection);", "[-1]", "[1]")]
    [InlineData("List<uint>", "Assert.True({|MFAS0022:collection.Contains(1)|});", "Assert.Contains((uint)1, collection);", "[1]", "[2]")]
    [InlineData("IEnumerable<byte>", "Assert.True({|MFAS0022:collection.Contains<byte>(1)|});", "Assert.Contains((byte)1, collection);", "[1]", "[2]")]
    [InlineData("IEnumerable<byte>", "Assert.False({|MFAS0023:Enumerable.Contains<byte>(collection, 1)|});", "Assert.DoesNotContain((byte)1, collection);", "[1]", "[2]")]
    [InlineData("Dictionary<byte, string>", "Assert.True({|MFAS0022:collection.ContainsKey(1)|});", "Assert.Contains((byte)1, collection);", "new() { [1] = \"a\" }", "new() { [2] = \"a\" }")]
    [InlineData("Dictionary<byte, string>", "Assert.False({|MFAS0023:collection.ContainsKey(1)|});", "Assert.DoesNotContain((byte)1, collection);", "new() { [1] = \"a\" }", "new() { [2] = \"a\" }")]
    [InlineData("List<long>", "Assert.True({|MFAS0022:collection.Contains(1)|});", "Assert.Contains(1, collection);", "[1]", "[2]")]
    [InlineData("List<(byte, byte)>", "Assert.True({|MFAS0022:collection.Contains((1, 2))|});", "Assert.Contains(((byte, byte))(1, 2), collection);", "[(1, 2)]", "[(2, 1)]")]
    [InlineData("List<(long, long)>", "Assert.True({|MFAS0022:collection.Contains((1, 2))|});", "Assert.Contains((1, 2), collection);", "[(1, 2)]", "[(2, 1)]")]
    [InlineData("List<object>", "Assert.True({|MFAS0022:collection.Contains(1)|});", "Assert.Contains(1, collection);", "[1]", "[1L]")]
    [InlineData("int[]", "Assert.True({|MFAS0022:collection.Contains(1)|});", "Assert.Contains(1, collection);", "[1]", "[2]")]
    public async Task Analyzer_ReportDiagnostic_AndCodeFix_KeepsTheConversionOfTheItem(string collectionType, string assertion, string fixedAssertion, string collectionWithItem, string collectionWithoutItem)
    {
        var source = $$"""
            using System.Collections.Generic;
            using System.Linq;
            using Meziantou.Framework.Assertions;

            namespace Sample;

            public static class TestClass
            {
                public static void M({{collectionType}} collection)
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
                public static void M({{collectionType}} collection)
                {
                    {{fixedAssertion}}
                }
            }
            """;

        await CreateCodeFixTest<CollectionContainsAnalyzerType, CollectionContainsCodeFixProviderType>(source, fixedSource).RunAsync(XunitCancellationToken);
        await AssertCodeFixKeepsTheResultsAsync(source, fixedSource, [$"TestClass.M({collectionWithItem})", $"TestClass.M({collectionWithoutItem})"]);
    }
}
