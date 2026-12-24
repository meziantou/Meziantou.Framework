using AwaitAssertedValueAnalyzerType = Meziantou.Framework.Analyzers.Assertions.AwaitAssertedValueAnalyzer;
using AwaitAssertedValueCodeFixProviderType = Meziantou.Framework.Analyzers.Assertions.AwaitAssertedValueCodeFixProvider;

namespace Meziantou.Framework.Tests;

public sealed class AwaitAssertedValueRuleTests : AssertionsAnalyzerTestBase
{
    [Fact]
    public async Task Analyzer_ReportDiagnostic_AndCodeFix_ForReturnedTask()
    {
        var source = CreateSource("""
            public static void M(object value)
            {
                Assert.NotNull({|MFAS0059:GetValueAsync()|});
                Assert.NotNull(/* a */ {|MFAS0059:GetValueAsync()|}, "message");
                Assert.NotEqual<object>(5, {|MFAS0059:GetValueAsync()|});
                Assert.NotSame(value, {|MFAS0059:GetValueAsync()|});
                Assert.NotSame({|MFAS0059:GetValueAsync()|}, {|MFAS0059:GetValueTaskAsync()|});
                Assert.IsNotType<string>({|MFAS0059:GetValueTaskAsync()|});
                Assert.IsNotType(typeof(string), {|MFAS0059:GetValueAsync()|});
            }
            """);

        var fixedSource = CreateSource("""
            public static async Task M(object value)
            {
                Assert.NotNull(await GetValueAsync());
                Assert.NotNull(/* a */ await GetValueAsync(), "message");
                Assert.NotEqual<object>(5, await GetValueAsync());
                Assert.NotSame(value, await GetValueAsync());
                Assert.NotSame(await GetValueAsync(), await GetValueTaskAsync());
                Assert.IsNotType<string>(await GetValueTaskAsync());
                Assert.IsNotType(typeof(string), await GetValueAsync());
            }
            """);

        await CreateCodeFixTest<AwaitAssertedValueAnalyzerType, AwaitAssertedValueCodeFixProviderType>(source, fixedSource).RunAsync(XunitCancellationToken);
    }

    [Fact]
    public async Task Analyzer_ReportDiagnostic_WithoutCodeFix_WhenAwaitGivesNoValueOrIsNotPossible()
    {
        var source = CreateSource("""
            public static async Task M()
            {
                await Task.Yield();
                Assert.NotNull({|MFAS0059:RunAsync()|});
            }

            public static int N()
            {
                Assert.NotNull({|MFAS0059:GetValueAsync()|});
                return 0;
            }
            """);

        await CreateCodeFixTest<AwaitAssertedValueAnalyzerType, AwaitAssertedValueCodeFixProviderType>(source, source).RunAsync(XunitCancellationToken);
    }

    [Theory]
    [InlineData("Assert.NotNull(await GetValueAsync());")]
    [InlineData("var task = GetValueAsync(); Assert.NotNull(task);")]
    [InlineData("Assert.NotNull(Task.CompletedTask);")]
    [InlineData("Assert.NotNull(TryGetValueAsync());")]
    [InlineData("var task = GetValueAsync(); Assert.NotSame(task, GetValueAsync());")]
    [InlineData("Assert.NotSame(GetValueAsync(), GetValueAsync());")]
    [InlineData("Assert.NotSame(RunAsync(), GetValueAsync());")]
    [InlineData("Assert.NotSame(GetCustomTask(), GetValueAsync(), \"message\");")]
    [InlineData("Assert.IsNotType<Task>(GetValueAsync());")]
    [InlineData("Assert.IsNotType(typeof(Task<int>), GetValueAsync());")]
    [InlineData("Assert.Null(GetValueAsync());")]
    [InlineData("Assert.IsType<Task<object>>(GetValueAsync());")]
    public async Task Analyzer_DoesNotReportDiagnostic_ForOtherValues(string statements)
    {
        var source = CreateSource($$"""
            public static async Task M()
            {
                await Task.Yield();
                {{statements}}
            }
            """);

        await CreateAnalyzerTest<AwaitAssertedValueAnalyzerType>(source).RunAsync(XunitCancellationToken);
    }

    private static string CreateSource(string members) => $$"""
        #nullable enable
        using System;
        using System.Threading.Tasks;
        using Meziantou.Framework.Assertions;

        namespace Sample;

        public static class TestClass
        {
            {{members.ReplaceLineEndings("\n    ")}}

            private static Task RunAsync() => Task.CompletedTask;
            private static Task<object> GetValueAsync() => Task.FromResult(new object());
            private static Task<object>? TryGetValueAsync() => null;
            private static ValueTask<object> GetValueTaskAsync() => new(new object());
            private static CustomTask GetCustomTask() => new();

            private sealed class CustomTask() : Task(() => { });
        }
        """;
}
