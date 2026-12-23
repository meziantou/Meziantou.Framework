using AwaitableDelegateAnalyzerType = Meziantou.Framework.Analyzers.Assertions.AwaitableDelegateAnalyzer;
using AwaitableDelegateCodeFixProviderType = Meziantou.Framework.Analyzers.Assertions.AwaitableDelegateCodeFixProvider;

namespace Meziantou.Framework.Tests;

public sealed class AwaitableDelegateRuleTests : AssertionsAnalyzerTestBase
{
    private const string Members = """
            private static event EventHandler? Changed;

            private static int IntMethod() => 0;
            private static Task TaskMethod() => Task.CompletedTask;
            private static ValueTask ValueTaskMethod() => default;
            private static ValueTask<int> ValueTaskIntMethod() => default;
            private static ValueTask<object?> ValueTaskObjectMethod() => default;
            private static CustomAwaitable CustomAwaitableMethod() => new();
        }

        public sealed class CustomAwaitable
        {
            public TaskAwaiter GetAwaiter() => Task.CompletedTask.GetAwaiter();
        }
        """;

    [Fact]
    public async Task Analyzer_ReportDiagnostic_AndCodeFix_ForValueTaskOfTInSyncMethod()
    {
        var source = $$"""
            #nullable enable
            using System;
            using System.Runtime.CompilerServices;
            using System.Threading.Tasks;
            using Meziantou.Framework.Assertions;

            public static class TestClass
            {
                public static void M()
                {
                    Assert.DoesNotThrow({|MFAS0057:() => ValueTaskIntMethod()|});
                }

            {{Members}}
            """;

        var fixedSource = $$"""
            #nullable enable
            using System;
            using System.Runtime.CompilerServices;
            using System.Threading.Tasks;
            using Meziantou.Framework.Assertions;

            public static class TestClass
            {
                public static async Task M()
                {
                    await Assert.DoesNotThrow(async () => await ValueTaskIntMethod());
                }

            {{Members}}
            """;

        await CreateCodeFixTest<AwaitableDelegateAnalyzerType, AwaitableDelegateCodeFixProviderType>(source, fixedSource).RunAsync(XunitCancellationToken);
    }

    [Fact]
    public async Task Analyzer_ReportDiagnostic_AndCodeFix_ForConfiguredTaskAwaitableWhoseResultIsUsed()
    {
        var source = $$"""
            #nullable enable
            using System;
            using System.Runtime.CompilerServices;
            using System.Threading.Tasks;
            using Meziantou.Framework.Assertions;

            public static class TestClass
            {
                public static async Task M()
                {
                    var exception = Assert.Throws<InvalidOperationException>({|MFAS0057:() => TaskMethod().ConfigureAwait(false)|});
                    Assert.Same(exception, Assert.ThrowsAny<Exception>({|MFAS0057:() => ValueTaskObjectMethod().ConfigureAwait(false)|}));
                    await Task.Yield();
                }

            {{Members}}
            """;

        var fixedSource = $$"""
            #nullable enable
            using System;
            using System.Runtime.CompilerServices;
            using System.Threading.Tasks;
            using Meziantou.Framework.Assertions;

            public static class TestClass
            {
                public static async Task M()
                {
                    var exception = await Assert.Throws<InvalidOperationException>(async () => await TaskMethod().ConfigureAwait(false));
                    Assert.Same(exception, await Assert.ThrowsAny<Exception>(async () => await ValueTaskObjectMethod().ConfigureAwait(false)));
                    await Task.Yield();
                }

            {{Members}}
            """;

        await CreateCodeFixTest<AwaitableDelegateAnalyzerType, AwaitableDelegateCodeFixProviderType>(source, fixedSource).RunAsync(XunitCancellationToken);
    }

    [Fact]
    public async Task Analyzer_ReportDiagnostic_AndCodeFix_ForMethodGroupReturningCustomAwaitable()
    {
        var source = $$"""
            #nullable enable
            using System;
            using System.Runtime.CompilerServices;
            using System.Threading.Tasks;
            using Meziantou.Framework.Assertions;

            public static class TestClass
            {
                public static void M()
                {
                    Assert.Throws(typeof(InvalidOperationException), {|MFAS0057:CustomAwaitableMethod|});
                }

            {{Members}}
            """;

        var fixedSource = $$"""
            #nullable enable
            using System;
            using System.Runtime.CompilerServices;
            using System.Threading.Tasks;
            using Meziantou.Framework.Assertions;

            public static class TestClass
            {
                public static async Task M()
                {
                    await Assert.Throws(typeof(InvalidOperationException), async () => await CustomAwaitableMethod());
                }

            {{Members}}
            """;

        await CreateCodeFixTest<AwaitableDelegateAnalyzerType, AwaitableDelegateCodeFixProviderType>(source, fixedSource).RunAsync(XunitCancellationToken);
    }

    [Fact]
    public async Task Analyzer_ReportDiagnostic_AndCodeFix_ForEventAssertion()
    {
        var source = $$"""
            #nullable enable
            using System;
            using System.Runtime.CompilerServices;
            using System.Threading.Tasks;
            using Meziantou.Framework.Assertions;

            public static class TestClass
            {
                public static async Task M()
                {
                    Assert.DoesNotRaise(handler => Changed += handler, handler => Changed -= handler, {|MFAS0057:() => ValueTaskIntMethod()|});
                    await Task.Yield();
                }

            {{Members}}
            """;

        var fixedSource = $$"""
            #nullable enable
            using System;
            using System.Runtime.CompilerServices;
            using System.Threading.Tasks;
            using Meziantou.Framework.Assertions;

            public static class TestClass
            {
                public static async Task M()
                {
                    await Assert.DoesNotRaise(handler => Changed += handler, handler => Changed -= handler, async () => await ValueTaskIntMethod());
                    await Task.Yield();
                }

            {{Members}}
            """;

        await CreateCodeFixTest<AwaitableDelegateAnalyzerType, AwaitableDelegateCodeFixProviderType>(source, fixedSource).RunAsync(XunitCancellationToken);
    }

    [Fact]
    public async Task Analyzer_ReportDiagnostic_AndCodeFix_WrapsTheAssertionInANonAsyncLambda()
    {
        var source = $$"""
            #nullable enable
            using System;
            using System.Runtime.CompilerServices;
            using System.Threading.Tasks;
            using Meziantou.Framework.Assertions;

            public static class TestClass
            {
                public static Func<int> M()
                {
                    return () =>
                    {
                        Assert.DoesNotThrow({|MFAS0057:() => ValueTaskIntMethod()|});
                        return 0;
                    };
                }

            {{Members}}
            """;

        var fixedSource = $$"""
            #nullable enable
            using System;
            using System.Runtime.CompilerServices;
            using System.Threading.Tasks;
            using Meziantou.Framework.Assertions;

            public static class TestClass
            {
                public static Func<int> M()
                {
                    return () =>
                    {
                        Assert.DoesNotThrow(async () => await ValueTaskIntMethod());
                        return 0;
                    };
                }

            {{Members}}
            """;

        await CreateCodeFixTest<AwaitableDelegateAnalyzerType, AwaitableDelegateCodeFixProviderType>(source, fixedSource).RunAsync(XunitCancellationToken);
    }

    [Fact]
    public async Task Analyzer_ReportDiagnostic_WithoutCodeFix_ForAsyncVoidLambdaBlockBodyOrActionOnlyOverload()
    {
        var source = $$"""
            #nullable enable
            using System;
            using System.Runtime.CompilerServices;
            using System.Threading.Tasks;
            using Meziantou.Framework.Assertions;

            public static class TestClass
            {
                public static void M()
                {
                    Assert.Raises<EventArgs>(handler => GenericChanged += handler, handler => GenericChanged -= handler, {|MFAS0057:async () => await Task.Yield()|});
                    Assert.Raises<EventArgs>(handler => GenericChanged += handler, handler => GenericChanged -= handler, {|MFAS0057:() => ValueTaskMethod()|});
                    Assert.DoesNotThrowAny<Exception>({|MFAS0057:() => { return CustomAwaitableMethod(); }|});
                }

                private static event EventHandler<EventArgs>? GenericChanged;

            {{Members}}
            """;

        await CreateCodeFixTest<AwaitableDelegateAnalyzerType, AwaitableDelegateCodeFixProviderType>(source, source).RunAsync(XunitCancellationToken);
    }

    [Fact]
    public async Task Analyzer_NoDiagnostic_ForAwaitedOrSynchronousDelegates()
    {
        var source = $$"""
            #nullable enable
            using System;
            using System.Runtime.CompilerServices;
            using System.Threading.Tasks;
            using Meziantou.Framework.Assertions;

            public static class TestClass
            {
                public static async Task M(Action action, Func<object?> function)
                {
                    Assert.DoesNotThrow(() => IntMethod());
                    Assert.DoesNotThrow(() => { });
                    Assert.DoesNotThrow(action);
                    Assert.DoesNotThrow(function);
                    Assert.DoesNotThrow(() => _ = TaskMethod().ConfigureAwait(false));
                    Assert.DoesNotThrow(() => { _ = ValueTaskIntMethod().ConfigureAwait(false); });
                    Assert.Throws<InvalidOperationException>(() => { Func<ValueTask<int>> nested = () => ValueTaskIntMethod(); return nested; });
                    await Assert.DoesNotThrow(() => TaskMethod());
                    await Assert.DoesNotThrow(() => ValueTaskMethod());
                    await Assert.DoesNotThrow(async () => await ValueTaskIntMethod());
                    await Assert.Throws<InvalidOperationException>(async () => await ValueTaskIntMethod());
                    await Assert.Raise(handler => Changed += handler, handler => Changed -= handler, async () => await Task.Yield());
                    Assert.Equal(0, IntMethod());
                }

            {{Members}}
            """;

        await CreateAnalyzerTest<AwaitableDelegateAnalyzerType>(source).RunAsync(XunitCancellationToken);
    }

    [Fact]
    public async Task Analyzer_ReportDiagnostic_WithoutCodeFix_ForInspectorsWithoutAsyncOverload()
    {
        var source = """
            using System;
            using System.Collections;
            using System.Collections.Generic;
            using System.Threading.Tasks;
            using Meziantou.Framework.Assertions;

            public static class TestClass
            {
                public static void M(List<int> list, IEnumerable items)
                {
                    Assert.All(list, {|MFAS0057:async x => { await Task.Delay(10); Assert.Equal(1, x); }|});
                    Assert.All(list, {|MFAS0057:async (x, index) => { await Task.Delay(10); Assert.Equal(1, x); }|});
                    Assert.All(list, {|MFAS0057:x => CheckAsync(x)|});
                    Assert.All(items, {|MFAS0057:x => CheckAsync((int)x)|});
                    Assert.Collection(list, {|MFAS0057:async x => { await Task.Delay(10); Assert.Equal(1, x); }|});
                    Assert.Collection(list, x => Assert.Equal(1, x), {|MFAS0057:x => CheckAsync(x)|});
                    Assert.Collection(list, [{|MFAS0057:x => CheckAsync(x)|}, x => Assert.Equal(1, x)]);
                    Assert.Collection(list, new Action<int>[] { {|MFAS0057:async x => await CheckAsync(x)|} });
                }

                private static Task CheckAsync(int value) => Task.CompletedTask;
            }
            """;

        await CreateCodeFixTest<AwaitableDelegateAnalyzerType, AwaitableDelegateCodeFixProviderType>(source, source).RunAsync(XunitCancellationToken);
    }

    [Fact]
    public async Task Analyzer_ReportDiagnostic_AndCodeFix_ForAsyncSequence()
    {
        var source = """
            using System.Collections.Generic;
            using System.Threading.Tasks;
            using Meziantou.Framework.Assertions;

            public static class TestClass
            {
                public static async Task M(IAsyncEnumerable<int> sequence)
                {
                    await Assert.All(sequence, async x => { await Task.Delay(10); Assert.Equal(1, x); });
                    await Assert.All(sequence, x => CheckAsync(x));
                    await Assert.All(sequence, {|MFAS0057:x => CheckValueTaskAsync(x)|});
                    await Assert.All(sequence, {|MFAS0057:(x, index) => CheckValueTaskAsync(x)|});
                }

                private static Task CheckAsync(int value) => Task.CompletedTask;
                private static ValueTask CheckValueTaskAsync(int value) => default;
            }
            """;

        var fixedSource = """
            using System.Collections.Generic;
            using System.Threading.Tasks;
            using Meziantou.Framework.Assertions;

            public static class TestClass
            {
                public static async Task M(IAsyncEnumerable<int> sequence)
                {
                    await Assert.All(sequence, async x => { await Task.Delay(10); Assert.Equal(1, x); });
                    await Assert.All(sequence, x => CheckAsync(x));
                    await Assert.All(sequence, async x => await CheckValueTaskAsync(x));
                    await Assert.All(sequence, async (x, index) => await CheckValueTaskAsync(x));
                }

                private static Task CheckAsync(int value) => Task.CompletedTask;
                private static ValueTask CheckValueTaskAsync(int value) => default;
            }
            """;

        await CreateCodeFixTest<AwaitableDelegateAnalyzerType, AwaitableDelegateCodeFixProviderType>(source, fixedSource).RunAsync(XunitCancellationToken);
    }

    [Fact]
    public async Task CodeFix_FixesAllTheAssertionsOfAMethodAtOnce()
    {
        var source = """
            using System;
            using System.Threading.Tasks;
            using Meziantou.Framework.Assertions;

            public class TestClass
            {
                public void M()
                {
                    Assert.DoesNotThrow({|MFAS0057:() => GetValueAsync()|});
                    Assert.DoesNotThrow({|MFAS0057:() => GetValueAsync()|});
                }

                private static ValueTask<int> GetValueAsync() => default;
            }
            """;

        var fixedSource = """
            using System;
            using System.Threading.Tasks;
            using Meziantou.Framework.Assertions;

            public class TestClass
            {
                public async Task M()
                {
                    await Assert.DoesNotThrow(async () => await GetValueAsync());
                    await Assert.DoesNotThrow(async () => await GetValueAsync());
                }

                private static ValueTask<int> GetValueAsync() => default;
            }
            """;

        var test = CreateCodeFixTest<AwaitableDelegateAnalyzerType, AwaitableDelegateCodeFixProviderType>(source, fixedSource);
        test.NumberOfIncrementalIterations = 2;
        test.NumberOfFixAllIterations = 1;
        test.NumberOfFixAllInDocumentIterations = 1;
        test.NumberOfFixAllInProjectIterations = 1;
        await test.RunAsync(XunitCancellationToken);
    }

    [Fact]
    public async Task CodeFix_IsNotOffered_WhenTheSignatureCannotChange()
    {
        var source = """
            using System;
            using System.Threading.Tasks;
            using Meziantou.Framework.Assertions;

            public interface IRunner { void Run(); }
            public abstract class Base { public abstract void Run(); }

            public class Derived : Base
            {
                public override void Run() { Assert.DoesNotThrow({|MFAS0057:() => GetValueAsync()|}); }
                private static ValueTask<int> GetValueAsync() => default;
            }

            public class Runner : IRunner
            {
                public void Run() { Assert.DoesNotThrow({|MFAS0057:() => GetValueAsync()|}); }
                private static ValueTask<int> GetValueAsync() => default;
            }
            """;

        await CreateCodeFixTest<AwaitableDelegateAnalyzerType, AwaitableDelegateCodeFixProviderType>(source, source).RunAsync(XunitCancellationToken);
    }
}
