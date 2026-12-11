#pragma warning disable MA0048 // File name must match type name
using System.Runtime.InteropServices;

namespace Meziantou.Framework.AotTests;

// The executor calls the members of Task<T>, ValueTask<T> and their awaiters through reflection. Native AOT only
// supports these calls when the code of each instantiation is generated, which the JIT-based tests cannot check.
public sealed class ObjectMethodExecutorAotTests
{
    [Fact]
    public async Task TaskOfValueType()
    {
        var executor = Create(nameof(Methods.TaskInt32));
        Assert.True(executor.IsMethodAsync);
        Assert.Equal(1, await executor.ExecuteAsync(new Methods(), []));
    }

    [Fact]
    public async Task TaskOfCustomValueType()
    {
        var executor = Create(nameof(Methods.TaskPoint));
        Assert.Equal(new Point(1, 2), await executor.ExecuteAsync(new Methods(), []));
    }

    [Fact]
    public async Task TaskOfReferenceType()
    {
        var executor = Create(nameof(Methods.TaskString));
        Assert.Equal("a", await executor.ExecuteAsync(new Methods(), []));
    }

    [Fact]
    public async Task ValueTaskOfValueType()
    {
        var executor = Create(nameof(Methods.ValueTaskInt32));
        Assert.True(executor.IsMethodAsync);
        Assert.Equal(1, await executor.ExecuteAsync(new Methods(), []));
    }

    [Fact]
    public async Task ValueTaskOfCustomValueType()
    {
        var executor = Create(nameof(Methods.ValueTaskPoint));
        Assert.Equal(new Point(1, 2), await executor.ExecuteAsync(new Methods(), []));
    }

    [Fact]
    public async Task ValueTaskOfReferenceType()
    {
        var executor = Create(nameof(Methods.ValueTaskString));
        Assert.Equal("a", await executor.ExecuteAsync(new Methods(), []));
    }

    [Fact]
    public async Task TypeDerivedFromTaskOfT()
    {
        var executor = Create(nameof(Methods.DerivedTaskInt32));
        Assert.Equal(2, await executor.ExecuteAsync(new Methods(), []));
    }

    [Fact]
    public async Task TaskAndValueTaskWithoutResult()
    {
        Assert.Null(await Create(nameof(Methods.TaskWithoutResult)).ExecuteAsync(new Methods(), []));
        Assert.Null(await Create(nameof(Methods.ValueTaskWithoutResult)).ExecuteAsync(new Methods(), []));
    }

    [Fact]
    public async Task SynchronousMethodWithParameters()
    {
        var executor = Create(nameof(Methods.Add));
        Assert.False(executor.IsMethodAsync);
        Assert.Equal(3, executor.Execute(new Methods(), [1, 2]));
        Assert.Equal(3, await executor.ExecuteAsync(new Methods(), [1, 2]));
    }

    [Fact]
    public async Task FaultedTasksThrowTheOriginalException()
    {
        foreach (var methodName in (string[])[nameof(Methods.FaultedTaskInt32), nameof(Methods.FaultedTaskString), nameof(Methods.FaultedValueTaskInt32), nameof(Methods.FaultedValueTaskString)])
        {
            var executor = Create(methodName);
            var exception = await Assert.ThrowsAsync<InvalidOperationException>(async () => await executor.ExecuteAsync(new Methods(), []));
            Assert.Equal("faulted", exception.Message);
        }
    }

    private static ObjectMethodExecutor Create(string methodName) => ObjectMethodExecutor.CreateTrimAotCompatible(typeof(Methods).GetMethod(methodName)!);

    [StructLayout(LayoutKind.Auto)]
    public readonly record struct Point(int X, int Y);

#pragma warning disable CA1822 // Mark members as static
    public sealed class Methods
    {
        public int Add(int a, int b) => a + b;

        // Each awaitable completes after a yield, so the executor registers a continuation through the awaiter
        public async Task<int> TaskInt32()
        {
            await Task.Yield();
            return 1;
        }

        public async Task<Point> TaskPoint()
        {
            await Task.Yield();
            return new Point(1, 2);
        }

        public async Task<string> TaskString()
        {
            await Task.Yield();
            return "a";
        }

        public async ValueTask<int> ValueTaskInt32()
        {
            await Task.Yield();
            return 1;
        }

        public async ValueTask<Point> ValueTaskPoint()
        {
            await Task.Yield();
            return new Point(1, 2);
        }

        public async ValueTask<string> ValueTaskString()
        {
            await Task.Yield();
            return "a";
        }

        public DerivedTask DerivedTaskInt32()
        {
            var task = new DerivedTask();
            task.Start();
            return task;
        }

        public async Task TaskWithoutResult() => await Task.Yield();

        public async ValueTask ValueTaskWithoutResult() => await Task.Yield();

        public async Task<int> FaultedTaskInt32()
        {
            await Task.Yield();
            throw new InvalidOperationException("faulted");
        }

        public Task<string> FaultedTaskString() => Task.FromException<string>(new InvalidOperationException("faulted"));

        public async ValueTask<int> FaultedValueTaskInt32()
        {
            await Task.Yield();
            throw new InvalidOperationException("faulted");
        }

        public ValueTask<string> FaultedValueTaskString() => ValueTask.FromException<string>(new InvalidOperationException("faulted"));
    }
#pragma warning restore CA1822

    public sealed class DerivedTask() : Task<int>(() => 2);
}
