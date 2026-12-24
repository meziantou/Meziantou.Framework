using IgnoredInspectorResultAnalyzerType = Meziantou.Framework.Analyzers.Assertions.IgnoredInspectorResultAnalyzer;

namespace Meziantou.Framework.Tests;

public sealed class IgnoredInspectorResultRuleTests : AssertionsAnalyzerTestBase
{
    [Theory]
    [InlineData("Assert.Collection(list, {|MFAS0058:x => IsValid(x)|});")]
    [InlineData("Assert.Collection(list, x => Assert.Equal(1, x), {|MFAS0058:x => IsValid(x)|});")]
    [InlineData("Assert.Collection(list, [{|MFAS0058:x => IsValid(x)|}, x => Assert.Equal(1, x)]);")]
    [InlineData("Assert.Collection(list, new Action<int>[] { {|MFAS0058:x => IsValid(x)|} });")]
    [InlineData("Assert.Collection(list, {|MFAS0058:x => set.Contains(x)|});")]
    public async Task Analyzer_ReportDiagnostic_ForPredicate(string statement)
    {
        await CreateAnalyzerTest<IgnoredInspectorResultAnalyzerType>(CreateSource(statement)).RunAsync(XunitCancellationToken);
    }

    [Theory]
    [InlineData("Assert.Collection(list, x => Assert.Equal(1, x));")]
    [InlineData("Assert.Collection(list, x => Assert.True(IsValid(x)));")]
    [InlineData("Assert.Collection(list, x => { IsValid(x); });")]
    [InlineData("Assert.Collection(list, x => _ = IsValid(x));")]
    [InlineData("Assert.Collection(list, x => result = IsValid(x));")]
    [InlineData("Assert.Collection(list, x => set.Add(x));")]
    [InlineData("Assert.Collection(list, x => GetValue(x));")]
    [InlineData("Assert.Collection(list, action);")]
    [InlineData("Assert.Collection(rows, x => Assert.Single(x));")]
    [InlineData("Custom.Collection(list, x => IsValid(x));")]
    public async Task Analyzer_DoesNotReportDiagnostic_ForOtherInspectors(string statement)
    {
        await CreateAnalyzerTest<IgnoredInspectorResultAnalyzerType>(CreateSource(statement)).RunAsync(XunitCancellationToken);
    }

    private static string CreateSource(string statement) => $$"""
        using System;
        using System.Collections.Generic;
        using Meziantou.Framework.Assertions;

        namespace Sample;

        public static class Custom
        {
            public static void Collection(List<int> list, Action<int> action) { }
        }

        public static class TestClass
        {
            public static void M(List<int> list, List<bool[]> rows, HashSet<int> set, Action<int> action, bool result)
            {
                {{statement}}
            }

            private static bool IsValid(int value) => false;
            private static int GetValue(int value) => value;
        }
        """;
}
