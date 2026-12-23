using EqualsMethodAnalyzerType = Meziantou.Framework.Analyzers.Assertions.EqualsMethodAnalyzer;
using EqualsMethodCodeFixProviderType = Meziantou.Framework.Analyzers.Assertions.EqualsMethodCodeFixProvider;

namespace Meziantou.Framework.Tests;

public sealed class EqualsMethodRuleTests : AssertionsAnalyzerTestBase
{
    [Theory]
    [InlineData("Assert.True({|MFAS0033:value.Equals(other)|});", "Assert.Equal(other, value);")]
    [InlineData("Assert.False({|MFAS0034:value.Equals(other)|});", "Assert.NotEqual(other, value);")]
    [InlineData("Assert.True({|MFAS0033:object.Equals(value, other)|});", "Assert.Equal(value, other);")]
    public async Task Analyzer_ReportDiagnostic_AndCodeFix_ForEqualsMethod(string assertion, string fixedAssertion)
    {
        var source = $$"""
            using Meziantou.Framework.Assertions;

            namespace Sample;

            public static class TestClass
            {
                public static void M(int value, int other)
                {
                    {{assertion}}
                }
            }
            """;

        var fixedSource = $$"""
            using Meziantou.Framework.Assertions;

            namespace Sample;

            public static class TestClass
            {
                public static void M(int value, int other)
                {
                    {{fixedAssertion}}
                }
            }
            """;

        await CreateCodeFixTest<EqualsMethodAnalyzerType, EqualsMethodCodeFixProviderType>(source, fixedSource).RunAsync(XunitCancellationToken);
    }

    [Theory]
    [InlineData("Assert.True({|MFAS0033:string.Equals(a, b, StringComparison.OrdinalIgnoreCase)|});", "Assert.Equal(a, b, ignoreCase: true);")]
    [InlineData("Assert.True({|MFAS0033:string.Equals(a, b, StringComparison.Ordinal)|});", "Assert.Equal(a, b);")]
    [InlineData("Assert.True({|MFAS0033:a.Equals(b, StringComparison.OrdinalIgnoreCase)|});", "Assert.Equal(b, a, ignoreCase: true);")]
    public async Task Analyzer_ReportDiagnostic_AndCodeFix_ForStringEquals(string assertion, string fixedAssertion)
    {
        var source = $$"""
            using System;
            using Meziantou.Framework.Assertions;

            namespace Sample;

            public static class TestClass
            {
                public static void M(string a, string b)
                {
                    {{assertion}}
                }
            }
            """;

        var fixedSource = $$"""
            using System;
            using Meziantou.Framework.Assertions;

            namespace Sample;

            public static class TestClass
            {
                public static void M(string a, string b)
                {
                    {{fixedAssertion}}
                }
            }
            """;

        await CreateCodeFixTest<EqualsMethodAnalyzerType, EqualsMethodCodeFixProviderType>(source, fixedSource).RunAsync(XunitCancellationToken);
    }

    [Fact]
    public async Task Analyzer_DoesNotReportDiagnostic_ForSequenceTypesAndUnsupportedComparisons()
    {
        var source = """
            using System;
            using System.Collections.Generic;
            using Meziantou.Framework.Assertions;

            namespace Sample;

            public static class TestClass
            {
                public static void M(List<int> collection, List<int> other, string a, string b)
                {
                    // Assert.Equal compares sequences element by element, Equals does not
                    Assert.True(collection.Equals(other));
                    Assert.True(object.Equals(collection, other));

                    // Only Ordinal and OrdinalIgnoreCase map onto the ignoreCase parameter
                    Assert.True(string.Equals(a, b, StringComparison.InvariantCulture));
                    Assert.True(a.Equals(b, StringComparison.CurrentCulture));
                }
            }
            """;

        await CreateAnalyzerTest<EqualsMethodAnalyzerType>(source).RunAsync(XunitCancellationToken);
    }

    [Fact]
    public async Task Analyzer_DoesNotReportDiagnostic_WhenTheValueMayBeASequenceAtRuntime()
    {
        // Assert.Equal inspects its arguments at run time and compares sequences element by element, which
        // Equals never does. Rewriting these would turn a failing assertion into a passing one.
        var source = """
            using Meziantou.Framework.Assertions;

            namespace Sample;

            public interface IValue;

            public class OpenValue;

            public static class TestClass
            {
                public static void M(object a, object b, IValue c, IValue d, OpenValue e, OpenValue f)
                {
                    Assert.True(a.Equals(b));
                    Assert.True(object.Equals(a, b));
                    Assert.True(c.Equals(d));
                    Assert.True(e.Equals(f));
                }
            }
            """;

        await CreateAnalyzerTest<EqualsMethodAnalyzerType>(source).RunAsync(XunitCancellationToken);
    }

    [Fact]
    public async Task Analyzer_ReportDiagnostic_ForSealedTypeThatCannotBeASequence()
    {
        var source = """
            using Meziantou.Framework.Assertions;

            namespace Sample;

            public sealed class SealedValue;

            public static class TestClass
            {
                public static void M(SealedValue a, SealedValue b)
                {
                    Assert.True({|MFAS0033:a.Equals(b)|});
                }
            }
            """;

        var fixedSource = """
            using Meziantou.Framework.Assertions;

            namespace Sample;

            public sealed class SealedValue;

            public static class TestClass
            {
                public static void M(SealedValue a, SealedValue b)
                {
                    Assert.Equal(b, a);
                }
            }
            """;

        await CreateCodeFixTest<EqualsMethodAnalyzerType, EqualsMethodCodeFixProviderType>(source, fixedSource).RunAsync(XunitCancellationToken);
    }

    [Fact]
    public async Task Analyzer_DoesNotReportDiagnostic_ForUserDefinedStringComparison()
    {
        // The extension member binds because the user-defined StringComparison does not convert to System.StringComparison.
        // Its values have the numbers of Ordinal and OrdinalIgnoreCase, but the method compares the strings in its own way.
        var source = """
            using Meziantou.Framework.Assertions;

            namespace Sample;

            public enum StringComparison
            {
                Ordinal = 4,
                OrdinalIgnoreCase = 5,
            }

            public static class StringExtensions
            {
                extension(string value)
                {
                    public bool Equals(string other, StringComparison comparison) => value.Length == other.Length;
                }
            }

            public static class TestClass
            {
                public static void M(string a, string b)
                {
                    Assert.True(a.Equals(b, StringComparison.Ordinal));
                    Assert.True(a.Equals(b, StringComparison.OrdinalIgnoreCase));
                }
            }
            """;

        await CreateAnalyzerTest<EqualsMethodAnalyzerType>(source).RunAsync(XunitCancellationToken);
    }

    [Fact]
    public async Task Analyzer_DoesNotReportDiagnostic_ForUnrelatedEqualsOverload()
    {
        var source = """
            using Meziantou.Framework.Assertions;

            namespace Sample;

            public sealed class Money
            {
                public bool Equals(int cents) => true;
            }

            public static class TestClass
            {
                public static void M(Money money)
                {
                    Assert.True(money.Equals(5));
                }
            }
            """;

        await CreateAnalyzerTest<EqualsMethodAnalyzerType>(source).RunAsync(XunitCancellationToken);
    }

    [Fact]
    public async Task Analyzer_DoesNotReportDiagnostic_ForExplicitEquatableImplementation()
    {
        var source = """
            using System;
            using Meziantou.Framework.Assertions;

            namespace Sample;

            public sealed class Box : IEquatable<Box>
            {
                bool IEquatable<Box>.Equals(Box? other) => true;
            }

            public static class TestClass
            {
                public static void M(Box a, Box b)
                {
                    Assert.True(a.Equals(b));
                }
            }
            """;

        await CreateAnalyzerTest<EqualsMethodAnalyzerType>(source).RunAsync(XunitCancellationToken);
    }

    [Theory]
    [InlineData("long", "int", "Assert.True({|MFAS0033:value.Equals(other)|});", "Assert.Equal(other, value);")]
    [InlineData("long", "int", "Assert.False({|MFAS0034:value.Equals(other)|});", "Assert.NotEqual(other, value);")]
    [InlineData("uint", "uint", "Assert.True({|MFAS0033:value.Equals(1)|});", "Assert.Equal((uint)1, value);")]
    [InlineData("byte", "byte", "Assert.True({|MFAS0033:object.Equals(value, other)|});", "Assert.Equal(value, other);")]
    [InlineData("int?", "int", "Assert.True({|MFAS0033:object.Equals(value, other)|});", "Assert.Equal(value, other);")]
    [InlineData("int?", "int", "Assert.True({|MFAS0033:value.Equals(other)|});", "Assert.Equal(other, value);")]
    public async Task Analyzer_ReportDiagnostic_AndCodeFix_KeepsTheConversionOfTheOperands(string valueType, string otherType, string assertion, string fixedAssertion)
    {
        var source = $$"""
            using Meziantou.Framework.Assertions;

            namespace Sample;

            public static class TestClass
            {
                public static void M({{valueType}} value, {{otherType}} other)
                {
                    {{assertion}}
                }
            }
            """;

        var fixedSource = $$"""
            using Meziantou.Framework.Assertions;

            namespace Sample;

            public static class TestClass
            {
                public static void M({{valueType}} value, {{otherType}} other)
                {
                    {{fixedAssertion}}
                }
            }
            """;

        await CreateCodeFixTest<EqualsMethodAnalyzerType, EqualsMethodCodeFixProviderType>(source, fixedSource).RunAsync(XunitCancellationToken);
        await AssertCodeFixKeepsTheResultsAsync(source, fixedSource, GetCallsWithNumbers(valueType, otherType));
    }

    // object.Equals and Equals(object) find values of different types different, while Assert.Equal converts them
    [Theory]
    [InlineData("int", "long", "Assert.True(object.Equals(value, other));")]
    [InlineData("int", "long", "Assert.False(object.Equals(value, other));")]
    [InlineData("long", "int", "Assert.True(object.Equals(value, 1));")]
    [InlineData("int?", "long", "Assert.True(value.Equals(other));")]
    [InlineData("Money", "decimal", "Assert.True(value.Equals(other));")]
    public async Task Analyzer_DoesNotReportDiagnostic_ForEqualsOnValuesOfDifferentTypes(string valueType, string otherType, string assertion)
    {
        var source = $$"""
            using Meziantou.Framework.Assertions;

            namespace Sample;

            public readonly struct Money(decimal amount)
            {
                public decimal Amount { get; } = amount;

                public override bool Equals(object? obj) => obj is Money money ? money.Amount == Amount : obj is decimal value && value == Amount;

                public override int GetHashCode() => Amount.GetHashCode();
            }

            public static class TestClass
            {
                public static void M({{valueType}} value, {{otherType}} other)
                {
                    {{assertion}}
                }
            }
            """;

        await CreateAnalyzerTest<EqualsMethodAnalyzerType>(source).RunAsync(XunitCancellationToken);
    }

    [Theory]
    [InlineData("KeyValuePair<string, int[]>")]
    [InlineData("(int, int[])")]
    [InlineData("(int, object)")]
    [InlineData("ReadOnlyMemory<int>")]
    [InlineData("ReadOnlyMemory<int>?")]
    public async Task Analyzer_DoesNotReportDiagnostic_WhenTheComponentsMayBeSequences(string type)
    {
        var source = $$"""
            using System;
            using System.Collections.Generic;
            using Meziantou.Framework.Assertions;

            namespace Sample;

            public static class TestClass
            {
                public static void M({{type}} value, {{type}} other)
                {
                    Assert.True(value.Equals(other));
                    Assert.False(value.Equals(other));
                }
            }
            """;

        await CreateAnalyzerTest<EqualsMethodAnalyzerType>(source).RunAsync(XunitCancellationToken);
    }

    [Fact]
    public async Task Analyzer_ReportDiagnostic_AndCodeFix_ForMembersOfTheCurrentType()
    {
        var source = """
            using Meziantou.Framework.Assertions;

            namespace Sample;

            public sealed class Item
            {
                public void M(Item other)
                {
                    Assert.True({|MFAS0033:Equals(other)|});
                    Assert.True(base.Equals(other));
                }
            }
            """;

        var fixedSource = source.Replace("Assert.True({|MFAS0033:Equals(other)|})", "Assert.Equal(other, this)", StringComparison.Ordinal);

        await CreateCodeFixTest<EqualsMethodAnalyzerType, EqualsMethodCodeFixProviderType>(source, fixedSource).RunAsync(XunitCancellationToken);
    }
}
