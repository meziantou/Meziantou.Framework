using AwaitAssertionAnalyzerType = Meziantou.Framework.Analyzers.Assertions.AwaitAssertionAnalyzer;
using AwaitAssertionCodeFixProviderType = Meziantou.Framework.Analyzers.Assertions.AwaitAssertionCodeFixProvider;

namespace Meziantou.Framework.Tests;

public sealed class AwaitAssertionRuleTests : AssertionsAnalyzerTestBase
{
    [Fact]
    public async Task Analyzer_ReportDiagnostic_AndCodeFix_ForDiscardedTaskInSyncMethod()
    {
        var source = """
            using System;
            using System.Threading.Tasks;
            using Meziantou.Framework.Assertions;

            namespace Sample;

            public static class TestClass
            {
                public static void M(Func<Task> action)
                {
                    {|MFAS0048:Assert.ThrowsAsync<InvalidOperationException>(action)|};
                }
            }
            """;

        var fixedSource = """
            using System;
            using System.Threading.Tasks;
            using Meziantou.Framework.Assertions;

            namespace Sample;

            public static class TestClass
            {
                public static async Task M(Func<Task> action)
                {
                    await Assert.ThrowsAsync<InvalidOperationException>(action);
                }
            }
            """;

        await CreateCodeFixTest<AwaitAssertionAnalyzerType, AwaitAssertionCodeFixProviderType>(source, fixedSource).RunAsync(XunitCancellationToken);
    }

    [Fact]
    public async Task Analyzer_ReportDiagnostic_AndCodeFix_ForDiscardedTaskInAsyncMethod()
    {
        var source = """
            using System.Collections.Generic;
            using System.Threading.Tasks;
            using Meziantou.Framework.Assertions;

            namespace Sample;

            public static class TestClass
            {
                public static async Task M(IAsyncEnumerable<int> actual)
                {
                    {|MFAS0048:Assert.Empty(actual)|};
                    await Task.Yield();
                }
            }
            """;

        var fixedSource = """
            using System.Collections.Generic;
            using System.Threading.Tasks;
            using Meziantou.Framework.Assertions;

            namespace Sample;

            public static class TestClass
            {
                public static async Task M(IAsyncEnumerable<int> actual)
                {
                    await Assert.Empty(actual);
                    await Task.Yield();
                }
            }
            """;

        await CreateCodeFixTest<AwaitAssertionAnalyzerType, AwaitAssertionCodeFixProviderType>(source, fixedSource).RunAsync(XunitCancellationToken);
    }

    [Fact]
    public async Task Analyzer_ReportDiagnostic_AndCodeFix_ForDiscardedConfigureAwait()
    {
        var source = """
            using System;
            using System.Threading.Tasks;
            using Meziantou.Framework.Assertions;

            namespace Sample;

            public static class TestClass
            {
                public static void M(Func<Task> action)
                {
                    {|MFAS0048:Assert.ThrowsAsync<InvalidOperationException>(action).ConfigureAwait(false)|};
                }
            }
            """;

        var fixedSource = """
            using System;
            using System.Threading.Tasks;
            using Meziantou.Framework.Assertions;

            namespace Sample;

            public static class TestClass
            {
                public static async Task M(Func<Task> action)
                {
                    await Assert.ThrowsAsync<InvalidOperationException>(action).ConfigureAwait(false);
                }
            }
            """;

        await CreateCodeFixTest<AwaitAssertionAnalyzerType, AwaitAssertionCodeFixProviderType>(source, fixedSource).RunAsync(XunitCancellationToken);
    }

    [Fact]
    public async Task Analyzer_ReportDiagnostic_AndCodeFix_ForDiscardedConfigureAwaitWithOptions()
    {
        var source = """
            using System.Collections.Generic;
            using System.Threading.Tasks;
            using Meziantou.Framework.Assertions;

            namespace Sample;

            public static class TestClass
            {
                public static async Task M(IAsyncEnumerable<int> actual)
                {
                    {|MFAS0048:Assert.Empty(actual).ConfigureAwait(ConfigureAwaitOptions.None)|};
                    await Task.Yield();
                }
            }
            """;

        var fixedSource = """
            using System.Collections.Generic;
            using System.Threading.Tasks;
            using Meziantou.Framework.Assertions;

            namespace Sample;

            public static class TestClass
            {
                public static async Task M(IAsyncEnumerable<int> actual)
                {
                    await Assert.Empty(actual).ConfigureAwait(ConfigureAwaitOptions.None);
                    await Task.Yield();
                }
            }
            """;

        await CreateCodeFixTest<AwaitAssertionAnalyzerType, AwaitAssertionCodeFixProviderType>(source, fixedSource).RunAsync(XunitCancellationToken);
    }

    [Fact]
    public async Task Analyzer_ReportDiagnostic_AndCodeFix_ForExpressionBodiedMethod()
    {
        var source = """
            using System.Collections.Generic;
            using System.Threading.Tasks;
            using Meziantou.Framework.Assertions;

            namespace Sample;

            public static class TestClass
            {
                public static void M(IAsyncEnumerable<int> actual) => {|MFAS0048:Assert.Empty(actual)|};
            }
            """;

        var fixedSource = """
            using System.Collections.Generic;
            using System.Threading.Tasks;
            using Meziantou.Framework.Assertions;

            namespace Sample;

            public static class TestClass
            {
                public static async Task M(IAsyncEnumerable<int> actual) => await Assert.Empty(actual);
            }
            """;

        await CreateCodeFixTest<AwaitAssertionAnalyzerType, AwaitAssertionCodeFixProviderType>(source, fixedSource).RunAsync(XunitCancellationToken);
    }

    [Fact]
    public async Task Analyzer_ReportDiagnostic_AndCodeFix_InsideAsyncLambda()
    {
        var source = """
            using System;
            using System.Collections.Generic;
            using System.Threading.Tasks;
            using Meziantou.Framework.Assertions;

            namespace Sample;

            public static class TestClass
            {
                public static void M(IAsyncEnumerable<int> actual)
                {
                    Func<Task> f = async () => {|MFAS0048:Assert.Empty(actual)|};
                    _ = f;
                }
            }
            """;

        var fixedSource = """
            using System;
            using System.Collections.Generic;
            using System.Threading.Tasks;
            using Meziantou.Framework.Assertions;

            namespace Sample;

            public static class TestClass
            {
                public static void M(IAsyncEnumerable<int> actual)
                {
                    Func<Task> f = async () => await Assert.Empty(actual);
                    _ = f;
                }
            }
            """;

        await CreateCodeFixTest<AwaitAssertionAnalyzerType, AwaitAssertionCodeFixProviderType>(source, fixedSource).RunAsync(XunitCancellationToken);
    }

    [Fact]
    public async Task Analyzer_ReportsDiagnostic_ButOffersNoFix_InsideNonAsyncLambda()
    {
        // Adding async to the lambda would change the delegate type it is bound to, so no fix is offered
        var source = """
            using System;
            using System.Collections.Generic;
            using Meziantou.Framework.Assertions;

            namespace Sample;

            public static class TestClass
            {
                public static void M(IAsyncEnumerable<int> actual)
                {
                    Action a = () => {|MFAS0048:Assert.Empty(actual)|};
                    a();
                }
            }
            """;

        await CreateCodeFixTest<AwaitAssertionAnalyzerType, AwaitAssertionCodeFixProviderType>(source, source).RunAsync(XunitCancellationToken);
    }

    [Fact]
    public async Task Analyzer_ReportsDiagnostic_ButOffersNoFix_InsideNonAsyncLocalFunction()
    {
        var source = """
            using System.Collections.Generic;
            using Meziantou.Framework.Assertions;

            namespace Sample;

            public static class TestClass
            {
                public static void M(IAsyncEnumerable<int> actual)
                {
                    Local();

                    void Local() => {|MFAS0048:Assert.Empty(actual)|};
                }
            }
            """;

        await CreateCodeFixTest<AwaitAssertionAnalyzerType, AwaitAssertionCodeFixProviderType>(source, source).RunAsync(XunitCancellationToken);
    }

    [Fact]
    public async Task Analyzer_ReportsDiagnostic_ForDiscardedValueTaskExceptionAssertions()
    {
        var source = """
            using System;
            using System.Threading.Tasks;
            using Meziantou.Framework.Assertions;

            namespace Sample;

            public static class TestClass
            {
                public static void M(Func<ValueTask> action, Func<ValueTask<object?>> function)
                {
                    {|MFAS0048:Assert.Throws<InvalidOperationException>(() => SaveAsync())|};
                    {|MFAS0048:Assert.Throws(typeof(InvalidOperationException), action)|};
                    {|MFAS0048:Assert.ThrowsAny<InvalidOperationException>(function)|};
                    {|MFAS0048:Assert.ThrowsAny(typeof(InvalidOperationException), SaveAsync)|};
                    {|MFAS0048:Assert.DoesNotThrow(() => SaveAsync())|};
                    {|MFAS0048:Assert.DoesNotThrow<InvalidOperationException>(action)|};
                    {|MFAS0048:Assert.DoesNotThrow(typeof(InvalidOperationException), SaveAsync)|};
                    {|MFAS0048:Assert.DoesNotThrowAny<InvalidOperationException>(action)|};
                    {|MFAS0048:Assert.DoesNotThrowAny(typeof(InvalidOperationException), action)|};
                }

                private static ValueTask SaveAsync() => default;
            }
            """;

        await CreateAnalyzerTest<AwaitAssertionAnalyzerType>(source).RunAsync(XunitCancellationToken);
    }

    [Fact]
    public async Task Analyzer_DoesNotReportDiagnostic_WhenTheAssertionReturnsAValueThatIsATask()
    {
        // Assert.Single<T> returns T, so these return a Task without the assertion being asynchronous
        var source = """
            using System.Collections.Generic;
            using System.Threading.Tasks;
            using Meziantou.Framework.Assertions;

            namespace Sample;

            public static class TestClass
            {
                public static void M(Dictionary<string, Task> tasksByName)
                {
                    Task[] items = [];
                    Assert.Single(items);
                    Assert.Single(items, item => item is not null);
                    Assert.Contains("a", tasksByName);
                }
            }
            """;

        await CreateAnalyzerTest<AwaitAssertionAnalyzerType>(source).RunAsync(XunitCancellationToken);
    }

    [Fact]
    public async Task Analyzer_ReportsDiagnostic_OnlyForAnExpressionStatement()
    {
        // Discarding the task or assigning it observes the result, so the assertion is not lost
        var source = """
            using System.Collections.Generic;
            using System.Threading.Tasks;
            using Meziantou.Framework.Assertions;

            namespace Sample;

            public static class TestClass
            {
                public static Task M(IAsyncEnumerable<int> actual)
                {
                    _ = Assert.Empty(actual);
                    var task = Assert.Empty(actual);

                    {|MFAS0048:Assert.Empty(actual)|};

                    return task;
                }
            }
            """;

        await CreateAnalyzerTest<AwaitAssertionAnalyzerType>(source).RunAsync(XunitCancellationToken);
    }

    [Fact]
    public async Task Analyzer_DoesNotReportDiagnostic_WhenTaskIsConsumed()
    {
        var source = """
            using System;
            using System.Collections.Generic;
            using System.Threading.Tasks;
            using Meziantou.Framework.Assertions;

            namespace Sample;

            public static class TestClass
            {
                public static async Task Awaited(IAsyncEnumerable<int> actual)
                {
                    await Assert.Empty(actual);
                }

                public static Task Returned(IAsyncEnumerable<int> actual)
                {
                    return Assert.Empty(actual);
                }

                public static async Task ConfigureAwaitConsumed(IAsyncEnumerable<int> actual, Func<Task> action)
                {
                    await Assert.Empty(actual).ConfigureAwait(false);
                    await Assert.ThrowsAsync<InvalidOperationException>(action).ConfigureAwait(ConfigureAwaitOptions.None);
                    _ = Assert.Empty(actual).ConfigureAwait(false);
                    var awaitable = Assert.Empty(actual).ConfigureAwait(false);
                    await awaitable;
                }

                public static void Synchronous(List<int> actual, int value)
                {
                    // These overloads do not return a task
                    Assert.Empty(actual);
                    Assert.Equal(42, value);
                }

                public static void TaskPassedAsAnArgument(Task<int> a, Task<int> b)
                {
                    // The rule looks at what the assertion returns, not at the code passed to it
                    Assert.Equal(a, b);
                    Assert.Equal(42, a);
                }
            }
            """;

        await CreateAnalyzerTest<AwaitAssertionAnalyzerType>(source).RunAsync(XunitCancellationToken);
    }

    [Fact]
    public async Task CodeFix_FixesAllTheAssertionsOfAMethodAtOnce()
    {
        var source = """
            using System;
            using System.Threading.Tasks;
            using Meziantou.Framework.Assertions;

            namespace Sample;

            public class TestClass
            {
                public void M()
                {
                    {|MFAS0048:Assert.ThrowsAsync<Exception>(RunAsync)|};
                    {|MFAS0048:Assert.ThrowsAsync<Exception>(RunAsync)|};
                }

                // comment
                void N()
                {
                    {|MFAS0048:Assert.ThrowsAsync<Exception>(RunAsync)|};
                    {|MFAS0048:Assert.ThrowsAsync<Exception>(RunAsync).ConfigureAwait(false)|};
                }

                private static Task RunAsync() => Task.CompletedTask;
            }
            """;

        var fixedSource = """
            using System;
            using System.Threading.Tasks;
            using Meziantou.Framework.Assertions;

            namespace Sample;

            public class TestClass
            {
                public async Task M()
                {
                    await Assert.ThrowsAsync<Exception>(RunAsync);
                    await Assert.ThrowsAsync<Exception>(RunAsync);
                }

                // comment
                async Task N()
                {
                    await Assert.ThrowsAsync<Exception>(RunAsync);
                    await Assert.ThrowsAsync<Exception>(RunAsync).ConfigureAwait(false);
                }

                private static Task RunAsync() => Task.CompletedTask;
            }
            """;

        var test = CreateCodeFixTest<AwaitAssertionAnalyzerType, AwaitAssertionCodeFixProviderType>(source, fixedSource);
        test.NumberOfIncrementalIterations = 4;
        test.NumberOfFixAllIterations = 1;
        test.NumberOfFixAllInDocumentIterations = 1;
        test.NumberOfFixAllInProjectIterations = 1;
        await test.RunAsync(XunitCancellationToken);
    }

    [Theory]
    [InlineData("class Sut : Base { public override void Run() { ASSERTION; } }")]
    [InlineData("class Sut : IRunner { public void Run() { ASSERTION; } }")]
    [InlineData("class Sut : IRunner { void IRunner.Run() { ASSERTION; } }")]
    [InlineData("class Sut { public virtual void Run() { ASSERTION; } } class Derived : Sut { public override void Run() { } }")]
    [InlineData("partial class Sut { partial void Run(); partial void Run() { ASSERTION; } }")]
    [InlineData("class Sut { public void Run(ref int value) { ASSERTION; } }")]
    [InlineData("class Sut { public void Run(ReadOnlySpan<int> value) { ASSERTION; } }")]
    public async Task CodeFix_IsNotOffered_WhenTheSignatureCannotChange(string type)
    {
        var source = $$"""
            using System;
            using System.Threading.Tasks;
            using Meziantou.Framework.Assertions;

            namespace Sample;

            public interface IRunner { void Run(); }
            public abstract class Base { public abstract void Run(); }

            {{type.Replace("ASSERTION", "{|MFAS0048:Assert.ThrowsAsync<Exception>(() => Task.CompletedTask)|}", StringComparison.Ordinal)}}
            """;

        await CreateCodeFixTest<AwaitAssertionAnalyzerType, AwaitAssertionCodeFixProviderType>(source, source).RunAsync(XunitCancellationToken);
    }
}
