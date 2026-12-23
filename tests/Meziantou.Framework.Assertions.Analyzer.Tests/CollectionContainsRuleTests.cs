using Microsoft.CodeAnalysis.CSharp;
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

    [Theory]
    [InlineData("""Assert.True({|MFAS0022:list.Contains("a", StringComparer.OrdinalIgnoreCase)|})""", """Assert.Contains("a", list, StringComparer.OrdinalIgnoreCase)""")]
    [InlineData("""Assert.False({|MFAS0023:list.Contains("a", StringComparer.OrdinalIgnoreCase)|})""", """Assert.DoesNotContain("a", list, StringComparer.OrdinalIgnoreCase)""")]
    [InlineData("""Assert.True({|MFAS0022:Enumerable.Contains(list, "a", StringComparer.OrdinalIgnoreCase)|}, "message")""", """Assert.Contains("a", list, StringComparer.OrdinalIgnoreCase, message: "message")""")]
    [InlineData("""Assert.True({|MFAS0022:array.Contains("a", StringComparer.OrdinalIgnoreCase)|})""", """Assert.Contains("a", array, StringComparer.OrdinalIgnoreCase)""")]
    public async Task Analyzer_ReportDiagnostic_AndCodeFix_KeepsTheComparer(string assertion, string fixedAssertion)
    {
        static string CreateSource(string assertion) => $$"""
            using System;
            using System.Collections.Generic;
            using System.Linq;
            using Meziantou.Framework.Assertions;

            namespace Sample;

            public static class TestClass
            {
                public static void M(List<string> list, string[] array)
                {
                    {{assertion}};
                }
            }
            """;

        await CreateCodeFixTest<CollectionContainsAnalyzerType, CollectionContainsCodeFixProviderType>(CreateSource(assertion), CreateSource(fixedAssertion)).RunAsync(XunitCancellationToken);
    }

    [Fact]
    public async Task Analyzer_DoesNotReportDiagnostic_ForNullComparer()
    {
        // Without a comparer, the assertion uses the one of the set
        var source = """
            using System;
            using System.Collections.Generic;
            using System.Linq;
            using Meziantou.Framework.Assertions;

            namespace Sample;

            public static class TestClass
            {
                public static void M(HashSet<string> collection)
                {
                    Assert.True(collection.Contains("a", null));
                }
            }
            """;

        await CreateAnalyzerTest<CollectionContainsAnalyzerType>(source).RunAsync(XunitCancellationToken);
    }

    [Theory]
    [InlineData(LanguageVersion.CSharp13)]
    [InlineData(LanguageVersion.CSharp14)]
    public async Task Analyzer_ReportDiagnostic_AndCodeFix_ForArray(LanguageVersion languageVersion)
    {
        var source = """
            using System;
            using System.Linq;
            using Meziantou.Framework.Assertions;

            namespace Sample;

            public static class TestClass
            {
                public static void M(int[] values, string[] names, object[] items, long[] numbers, int number)
                {
                    Assert.True({|MFAS0022:values.Contains(1)|});
                    Assert.False({|MFAS0023:values.Contains(1)|}, "message");
                    Assert.True({|MFAS0022:names.Contains("a")|});
                    Assert.True({|MFAS0022:items.Contains("a")|});
                    Assert.True({|MFAS0022:numbers.Contains(number)|});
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
                public static void M(int[] values, string[] names, object[] items, long[] numbers, int number)
                {
                    Assert.Contains(1, values);
                    Assert.DoesNotContain(1, values, message: "message");
                    Assert.Contains("a", names);
                    Assert.Contains("a", items);
                    Assert.Contains(number, numbers);
                }
            }
            """;

        var test = CreateCodeFixTest<CollectionContainsAnalyzerType, CollectionContainsCodeFixProviderType>(source, fixedSource);
        SetLanguageVersion(test, languageVersion);
        await test.RunAsync(XunitCancellationToken);
    }

    [Fact]
    public async Task Analyzer_DoesNotReportDiagnostic_ForSpan()
    {
        var source = """
            using System;
            using Meziantou.Framework.Assertions;

            namespace Sample;

            public static class TestClass
            {
                public static void M(ReadOnlySpan<int> values)
                {
                    Assert.True(values.Contains(1));
                }
            }
            """;

        await CreateAnalyzerTest<CollectionContainsAnalyzerType>(source).RunAsync(XunitCancellationToken);
    }

    [Fact]
    public async Task Analyzer_ReportDiagnostic_AndCodeFix_ForInterfaces()
    {
        var source = """
            using System.Collections.Generic;
            using Meziantou.Framework.Assertions;

            namespace Sample;

            public static class TestClass
            {
                public static void M(ICollection<int> collection, IList<int> list, ISet<int> set, IDictionary<string, int> dictionary, IReadOnlyDictionary<string, int> readOnlyDictionary)
                {
                    Assert.True({|MFAS0022:collection.Contains(1)|});
                    Assert.True({|MFAS0022:list.Contains(1)|});
                    Assert.False({|MFAS0023:set.Contains(1)|});
                    Assert.True({|MFAS0022:dictionary.ContainsKey("a")|});
                    Assert.False({|MFAS0023:readOnlyDictionary.ContainsKey("a")|});
                }
            }
            """;

        var fixedSource = """
            using System.Collections.Generic;
            using Meziantou.Framework.Assertions;

            namespace Sample;

            public static class TestClass
            {
                public static void M(ICollection<int> collection, IList<int> list, ISet<int> set, IDictionary<string, int> dictionary, IReadOnlyDictionary<string, int> readOnlyDictionary)
                {
                    Assert.Contains(1, collection);
                    Assert.Contains(1, list);
                    Assert.DoesNotContain(1, set);
                    Assert.Contains("a", dictionary);
                    Assert.DoesNotContain("a", readOnlyDictionary);
                }
            }
            """;

        await CreateCodeFixTest<CollectionContainsAnalyzerType, CollectionContainsCodeFixProviderType>(source, fixedSource).RunAsync(XunitCancellationToken);
    }

    [Fact]
    public async Task CodeFix_LooksForTheItem_WhenTheValueIsACollection()
    {
        var source = """
            using System.Collections.Generic;
            using Meziantou.Framework.Assertions;

            namespace Sample;

            public static class TestClass
            {
                public static void M(List<object> list, object[] value)
                {
                    Assert.True({|MFAS0022:list.Contains(value)|});
                }
            }
            """;

        var fixedSource = source.Replace("Assert.True({|MFAS0022:list.Contains(value)|})", "Assert.Contains((object)value, list)", StringComparison.Ordinal);

        await CreateCodeFixTest<CollectionContainsAnalyzerType, CollectionContainsCodeFixProviderType>(source, fixedSource).RunAsync(XunitCancellationToken);
        await AssertCodeFixKeepsTheResultsAsync(source, fixedSource,
        [
            "{ object[] value = [1]; TestClass.M([value], value); }",
            "TestClass.M([1, 2], [1, 2])",
            "TestClass.M([1], [2])",
        ]);
    }

    [Fact]
    public async Task Analyzer_ReportDiagnostic_AndCodeFix_ForMembersOfTheCurrentType()
    {
        var source = """
            using System.Collections.Generic;
            using System.Linq;
            using Meziantou.Framework.Assertions;

            namespace Sample;

            public class Items : List<int>
            {
                public void M()
                {
                    Assert.True({|MFAS0022:Contains(1)|});
                    Assert.False({|MFAS0023:this.Contains(1)|});
                    Assert.True(base.Contains(1));
                }
            }

            public class Map : Dictionary<string, int>
            {
                public void M()
                {
                    Assert.True({|MFAS0022:ContainsKey("a")|});
                    Assert.True(base.ContainsKey("a"));
                }
            }
            """;

        var fixedSource = """
            using System.Collections.Generic;
            using System.Linq;
            using Meziantou.Framework.Assertions;

            namespace Sample;

            public class Items : List<int>
            {
                public void M()
                {
                    Assert.Contains(1, this);
                    Assert.DoesNotContain(1, this);
                    Assert.True(base.Contains(1));
                }
            }

            public class Map : Dictionary<string, int>
            {
                public void M()
                {
                    Assert.Contains("a", this);
                    Assert.True(base.ContainsKey("a"));
                }
            }
            """;

        await CreateCodeFixTest<CollectionContainsAnalyzerType, CollectionContainsCodeFixProviderType>(source, fixedSource).RunAsync(XunitCancellationToken);
    }
}
