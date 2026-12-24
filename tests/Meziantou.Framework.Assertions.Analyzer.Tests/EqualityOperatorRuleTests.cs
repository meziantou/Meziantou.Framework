using EqualityOperatorAnalyzerType = Meziantou.Framework.Analyzers.Assertions.EqualityOperatorAnalyzer;
using EqualityOperatorCodeFixProviderType = Meziantou.Framework.Analyzers.Assertions.EqualityOperatorCodeFixProvider;

namespace Meziantou.Framework.Tests;

public sealed class EqualityOperatorRuleTests : AssertionsAnalyzerTestBase
{
    [Theory]
    [InlineData("Assert.True({|MFAS0031:value == 42|});", "Assert.Equal(42, value);")]
    [InlineData("Assert.True({|MFAS0031:42 == value|});", "Assert.Equal(42, value);")]
    [InlineData("Assert.True({|MFAS0032:value != 42|});", "Assert.NotEqual(42, value);")]
    [InlineData("Assert.False({|MFAS0032:value == 42|});", "Assert.NotEqual(42, value);")]
    [InlineData("Assert.False({|MFAS0031:value != 42|});", "Assert.Equal(42, value);")]
    [InlineData("Assert.True({|MFAS0031:value == other|});", "Assert.Equal(value, other);")]
    public async Task Analyzer_ReportDiagnostic_AndCodeFix_ForIntComparison(string assertion, string fixedAssertion)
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

        await CreateCodeFixTest<EqualityOperatorAnalyzerType, EqualityOperatorCodeFixProviderType>(source, fixedSource).RunAsync(XunitCancellationToken);
    }

    [Fact]
    public async Task Analyzer_ReportDiagnostic_AndCodeFix_ForStringComparison()
    {
        var source = """
            using Meziantou.Framework.Assertions;

            namespace Sample;

            public static class TestClass
            {
                public static void M(string value)
                {
                    Assert.True({|MFAS0031:value == "expected"|});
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
                    Assert.Equal("expected", value);
                }
            }
            """;

        await CreateCodeFixTest<EqualityOperatorAnalyzerType, EqualityOperatorCodeFixProviderType>(source, fixedSource).RunAsync(XunitCancellationToken);
    }

    [Fact]
    public async Task Analyzer_ReportDiagnostic_AndCodeFix_ForEnumComparison()
    {
        var source = """
            using Meziantou.Framework.Assertions;

            namespace Sample;

            public enum Color { Red, Green }

            public static class TestClass
            {
                public static void M(Color value)
                {
                    Assert.True({|MFAS0031:value == Color.Red|});
                }
            }
            """;

        var fixedSource = """
            using Meziantou.Framework.Assertions;

            namespace Sample;

            public enum Color { Red, Green }

            public static class TestClass
            {
                public static void M(Color value)
                {
                    Assert.Equal(Color.Red, value);
                }
            }
            """;

        await CreateCodeFixTest<EqualityOperatorAnalyzerType, EqualityOperatorCodeFixProviderType>(source, fixedSource).RunAsync(XunitCancellationToken);
    }

    [Fact]
    public async Task Analyzer_ReportDiagnostic_AndCodeFix_PreservesMessage()
    {
        var source = """
            using Meziantou.Framework.Assertions;

            namespace Sample;

            public static class TestClass
            {
                public static void M(int value)
                {
                    Assert.True({|MFAS0031:value == 42|}, "custom message");
                }
            }
            """;

        var fixedSource = """
            using Meziantou.Framework.Assertions;

            namespace Sample;

            public static class TestClass
            {
                public static void M(int value)
                {
                    Assert.Equal(42, value, message: "custom message");
                }
            }
            """;

        await CreateCodeFixTest<EqualityOperatorAnalyzerType, EqualityOperatorCodeFixProviderType>(source, fixedSource).RunAsync(XunitCancellationToken);
    }

    [Fact]
    public async Task Analyzer_DoesNotReportDiagnostic_ForNullComparisonAndReferenceTypes()
    {
        var source = """
            using System.Collections.Generic;
            using Meziantou.Framework.Assertions;

            namespace Sample;

            public sealed class Sample
            {
                public static bool operator ==(Sample? a, Sample? b) => ReferenceEquals(a, b);
                public static bool operator !=(Sample? a, Sample? b) => !ReferenceEquals(a, b);
                public override bool Equals(object? obj) => true;
                public override int GetHashCode() => 0;
            }

            public static class TestClass
            {
                public static void M(string? text, Sample? sample, List<int> collection, double number)
                {
                    // Null comparisons belong to MFAS0006/MFAS0007
                    Assert.True(text == null);
                    Assert.False(text != null);

                    // User-defined operators may not agree with Assert.Equal
                    Assert.True(sample == null);

                    // Count comparisons belong to MFAS0004/MFAS0005
                    Assert.True(collection.Count == 3);

                    // double.NaN == double.NaN is false but double.NaN.Equals(double.NaN) is true
                    Assert.True(number == 1.5);
                }
            }
            """;

        await CreateAnalyzerTest<EqualityOperatorAnalyzerType>(source).RunAsync(XunitCancellationToken);
    }

    [Fact]
    public async Task Analyzer_ReportDiagnostic_AndCodeFix_ForNullableValue()
    {
        var source = """
            using Meziantou.Framework.Assertions;

            namespace Sample;

            public static class TestClass
            {
                public static void M(int? value)
                {
                    Assert.True({|MFAS0031:value == 42|});
                }
            }
            """;

        var fixedSource = """
            using Meziantou.Framework.Assertions;

            namespace Sample;

            public static class TestClass
            {
                public static void M(int? value)
                {
                    Assert.Equal(42, value);
                }
            }
            """;

        await CreateCodeFixTest<EqualityOperatorAnalyzerType, EqualityOperatorCodeFixProviderType>(source, fixedSource).RunAsync(XunitCancellationToken);
    }

    [Fact]
    public async Task Analyzer_ReportDiagnostic_AndCodeFix_ThroughTypeAlias()
    {
        var source = """
            using MyAssert = Meziantou.Framework.Assertions.Assert;

            namespace Sample;

            public static class TestClass
            {
                public static void M(int value)
                {
                    MyAssert.True({|MFAS0031:value == 42|});
                }
            }
            """;

        var fixedSource = """
            using MyAssert = Meziantou.Framework.Assertions.Assert;

            namespace Sample;

            public static class TestClass
            {
                public static void M(int value)
                {
                    MyAssert.Equal(42, value);
                }
            }
            """;

        await CreateCodeFixTest<EqualityOperatorAnalyzerType, EqualityOperatorCodeFixProviderType>(source, fixedSource).RunAsync(XunitCancellationToken);
    }

    [Fact]
    public async Task Analyzer_ReportDiagnostic_AndCodeFix_ThroughUsingStatic()
    {
        var source = """
            using static Meziantou.Framework.Assertions.Assert;

            namespace Sample;

            public static class TestClass
            {
                public static void M(int value)
                {
                    True({|MFAS0031:value == 42|});
                }
            }
            """;

        var fixedSource = """
            using static Meziantou.Framework.Assertions.Assert;

            namespace Sample;

            public static class TestClass
            {
                public static void M(int value)
                {
                    Equal(42, value);
                }
            }
            """;

        await CreateCodeFixTest<EqualityOperatorAnalyzerType, EqualityOperatorCodeFixProviderType>(source, fixedSource).RunAsync(XunitCancellationToken);
    }

    [Theory]
    [InlineData("Assert.True({|MFAS0031:(value & Options.B) == 0|});", "Assert.Equal((Options)0, value & Options.B);")]
    [InlineData("Assert.False({|MFAS0032:(value & Options.B) == 0|});", "Assert.NotEqual((Options)0, value & Options.B);")]
    [InlineData("Assert.True({|MFAS0032:0 != (value & Options.B)|});", "Assert.NotEqual((Options)0, value & Options.B);")]
    [InlineData("Assert.True({|MFAS0031:value == 0|});", "Assert.Equal((Options)0, value);")]
    public async Task Analyzer_ReportDiagnostic_AndCodeFix_ForFlagsEnumComparedToZero(string assertion, string fixedAssertion)
    {
        var source = $$"""
            using System;
            using Meziantou.Framework.Assertions;

            namespace Sample;

            [Flags]
            public enum Options { None = 0, A = 1, B = 2 }

            public static class TestClass
            {
                public static void M(Options value)
                {
                    {{assertion}}
                }
            }
            """;

        var fixedSource = $$"""
            using System;
            using Meziantou.Framework.Assertions;

            namespace Sample;

            [Flags]
            public enum Options { None = 0, A = 1, B = 2 }

            public static class TestClass
            {
                public static void M(Options value)
                {
                    {{fixedAssertion}}
                }
            }
            """;

        await CreateCodeFixTest<EqualityOperatorAnalyzerType, EqualityOperatorCodeFixProviderType>(source, fixedSource).RunAsync(XunitCancellationToken);
        await AssertCodeFixKeepsTheResultsAsync(source, fixedSource, ["TestClass.M(Options.None)", "TestClass.M(Options.A)", "TestClass.M(Options.B)", "TestClass.M(Options.A | Options.B)"]);
    }

    [Theory]
    [InlineData("uint", "uint", "Assert.True({|MFAS0031:value == 1|});", "Assert.Equal((uint)1, value);")]
    [InlineData("uint", "uint", "Assert.False({|MFAS0032:value == 1|});", "Assert.NotEqual((uint)1, value);")]
    [InlineData("ulong", "ulong", "Assert.True({|MFAS0031:value == 1|});", "Assert.Equal((ulong)1, value);")]
    [InlineData("byte", "byte", "Assert.True({|MFAS0031:value == 1|});", "Assert.Equal(1, value);")]
    [InlineData("byte", "byte", "Assert.True({|MFAS0031:value == other|});", "Assert.Equal(value, other);")]
    [InlineData("byte", "byte", "Assert.False({|MFAS0032:value == 1|});", "Assert.NotEqual(1, value);")]
    [InlineData("byte", "byte", "Assert.True({|MFAS0032:value != other|});", "Assert.NotEqual(value, other);")]
    [InlineData("short", "short", "Assert.True({|MFAS0031:value == 1|});", "Assert.Equal(1, value);")]
    [InlineData("short", "short", "Assert.True({|MFAS0031:value == other|});", "Assert.Equal(value, other);")]
    [InlineData("long", "long", "Assert.True({|MFAS0031:value == 1|});", "Assert.Equal(1, value);")]
    [InlineData("long", "short", "Assert.True({|MFAS0031:value == other|});", "Assert.Equal(value, other);")]
    [InlineData("char", "char", "Assert.True({|MFAS0031:value == 'x'|});", "Assert.Equal('x', value);")]
    [InlineData("uint", "int", "Assert.True({|MFAS0031:value == other|});", "Assert.Equal(value, (long)other);")]
    [InlineData("int?", "long", "Assert.True({|MFAS0031:value == other|});", "Assert.Equal((long?)value, other);")]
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

        await CreateCodeFixTest<EqualityOperatorAnalyzerType, EqualityOperatorCodeFixProviderType>(source, fixedSource).RunAsync(XunitCancellationToken);
        await AssertCodeFixKeepsTheResultsAsync(source, fixedSource, GetCallsWithNumbers(valueType, otherType));
    }

    [Fact]
    public async Task CodeFix_KeepsTheComments()
    {
        var source = """
            using Meziantou.Framework.Assertions;

            namespace Sample;

            public static class TestClass
            {
                public static void M(int value)
                {
                    Assert.True(/* a */ {|MFAS0031:value /* b */ == 1|} /* c */, "message");
                }
            }
            """;

        var fixedSource = source.Replace("Assert.True(/* a */ {|MFAS0031:value /* b */ == 1|} /* c */, \"message\")", "Assert.Equal(1 /* c */, /* a */ value /* b */, message: \"message\")", StringComparison.Ordinal);

        await CreateCodeFixTest<EqualityOperatorAnalyzerType, EqualityOperatorCodeFixProviderType>(source, fixedSource).RunAsync(XunitCancellationToken);
    }
}
