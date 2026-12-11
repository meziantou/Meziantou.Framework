using System.Runtime.CompilerServices;

namespace Meziantou.Framework.Tests;

public sealed class ObjectMethodExecutorTests
{
    [Fact]
    public async Task ReadmeExample_Execute()
    {
        #region ObjectMethodExecutor_Execute
        var methodInfo = typeof(Sample).GetMethod(nameof(Sample.AsyncMethod))!;
        var executor = ObjectMethodExecutor.Create(methodInfo);

        var instance = new Sample { Offset = 10 };
        var parameters = new object?[] { 1, 2 };
        if (executor.IsMethodAsync)
        {
            // You can call ExecuteAsync even if the underlying method is not async.
            // It returns an awaitable that completes with the return value of the method.
            var result = await executor.ExecuteAsync(instance, parameters);
            Assert.Equal(13, result);
        }
        else
        {
            var result = executor.Execute(instance, parameters);
            Assert.Equal(13, result);
        }
        #endregion
    }

    #region ObjectMethodExecutor_Sample
    public sealed class Sample
    {
        public int Offset { get; init; }

        public async Task<int> AsyncMethod(int a, int b)
        {
            await Task.Yield();
            return Offset + a + b;
        }
    }
    #endregion

    [Fact]
    public async Task Documentation_Example()
    {
        #region ObjectMethodExecutor_Example
        // Synchronous method
        var replaceMethod = typeof(string).GetMethod(nameof(string.Replace), [typeof(string), typeof(string)])!;
        var replaceExecutor = ObjectMethodExecutor.Create(replaceMethod);
        Assert.Equal("Hello Universe", await InvokeAsync(replaceExecutor, "Hello World", ["World", "Universe"]));

        // Asynchronous method
        var readToEndMethod = typeof(StringReader).GetMethod(nameof(StringReader.ReadToEndAsync), Type.EmptyTypes)!;
        var readToEndExecutor = ObjectMethodExecutor.Create(readToEndMethod);
        using var reader = new StringReader("Hello");
        Assert.Equal("Hello", await InvokeAsync(readToEndExecutor, reader, []));

        static async Task<object?> InvokeAsync(ObjectMethodExecutor executor, object instance, object?[] parameters)
        {
            if (executor.IsMethodAsync)
            {
                return await executor.ExecuteAsync(instance, parameters);
            }
            else
            {
                return executor.Execute(instance, parameters);
            }
        }
        #endregion
    }

    [Fact]
    public async Task Documentation_KnownReturnType()
    {
        #region ObjectMethodExecutor_KnownReturnType
        var executor = ObjectMethodExecutor.Create(typeof(Sample).GetMethod(nameof(Sample.AsyncMethod))!);

        // Execute returns the Task<int> returned by the method
        var task = (Task<int>)executor.Execute(new Sample { Offset = 10 }, [1, 2])!;
        Assert.Equal(13, await task);
        #endregion
    }

    [Fact]
    public async Task Documentation_DefaultValues()
    {
        #region ObjectMethodExecutor_DefaultValues
        var methodInfo = typeof(Sample).GetMethod(nameof(Sample.AsyncMethod))!;
        var executor = ObjectMethodExecutor.Create(methodInfo, parameterDefaultValues: [0, 100]);

        // The caller has a value for the first parameter only
        var parameters = new object?[] { 5, executor.GetDefaultValueForParameter(1) };
        Assert.Equal(105, await executor.ExecuteAsync(new Sample(), parameters));
        #endregion
    }

    [Fact]
    public void StaticSyncVoidTest()
    {
        var validator = new Validator();
        var executor = ObjectMethodExecutor.Create(typeof(Test).GetMethod("StaticSyncVoid")!);
        var result = executor.Execute(target: null, [validator]);

        Assert.Null(result);
        Assert.True(validator.HasBeenInvoked);
    }

    [Fact]
    public void SyncVoidTest()
    {
        var validator = new Validator();
        var executor = ObjectMethodExecutor.Create(typeof(Test).GetMethod("SyncVoid")!);
        var result = executor.Execute(new Test(), [validator]);

        Assert.Null(result);
        Assert.True(validator.HasBeenInvoked);
    }

    [Fact]
    public void MutatingStructMethod_AppliesMutationToBoxedInstance()
    {
        var executor = ObjectMethodExecutor.Create(typeof(MutableCounter).GetMethod(nameof(MutableCounter.Increment))!);
        object target = new MutableCounter();

        executor.Execute(target, []);

        Assert.Equal(1, ((MutableCounter)target).Value);
    }

    [Fact]
    public async Task MutatingStructMethod_AppliesMutationToBoxedInstance_Async()
    {
        var executor = ObjectMethodExecutor.Create(typeof(MutableCounter).GetMethod(nameof(MutableCounter.IncrementAsync))!);
        object target = new MutableCounter();

        await executor.ExecuteAsync(target, []);

        Assert.Equal(1, ((MutableCounter)target).Value);
    }

    [Fact]
    public void MutatingStructMethod_MatchesMethodInfoInvoke()
    {
        var methodInfo = typeof(MutableCounter).GetMethod(nameof(MutableCounter.Increment))!;
        object viaInvoke = new MutableCounter();
        methodInfo.Invoke(viaInvoke, parameters: null);

        object viaExecutor = new MutableCounter();
        ObjectMethodExecutor.Create(methodInfo).Execute(viaExecutor, []);

        Assert.Equal(((MutableCounter)viaInvoke).Value, ((MutableCounter)viaExecutor).Value);
    }

    private struct MutableCounter
    {
        public int Value;

        public void Increment() => Value++;

        public Task IncrementAsync()
        {
            Value++;
            return Task.CompletedTask;
        }
    }

    [Fact]
    public void SyncInt32Test()
    {
        var executor = ObjectMethodExecutor.Create(typeof(Test).GetMethod("SyncInt32")!);
        var result = executor.Execute(new Test(), []);
        Assert.Equal(1, result);
    }

    [Fact]
    public void SyncInt32WithParamTest()
    {
        var executor = ObjectMethodExecutor.Create(typeof(Test).GetMethod("SyncInt32WithParam")!);
        var result = executor.Execute(new Test(), [12]);
        Assert.Equal(12, result);
    }

    [Fact]
    public void GetDefaultValueForParameter_ReturnsSuppliedValues()
    {
        var executor = ObjectMethodExecutor.Create(typeof(Test).GetMethod("SyncInt32WithParam")!, [42]);

        Assert.Equal(42, executor.GetDefaultValueForParameter(0));
    }

    [Fact]
    public void GetDefaultValueForParameter_ThrowsWhenNoDefaultsSupplied()
    {
        var executor = ObjectMethodExecutor.Create(typeof(Test).GetMethod("SyncInt32WithParam")!);

        Assert.Throws<InvalidOperationException>(() => executor.GetDefaultValueForParameter(0));
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(1)]
    public void GetDefaultValueForParameter_ThrowsWhenIndexOutOfRange(int index)
    {
        var executor = ObjectMethodExecutor.Create(typeof(Test).GetMethod("SyncInt32WithParam")!, [42]);

        Assert.Throws<ArgumentOutOfRangeException>(() => executor.GetDefaultValueForParameter(index));
    }

    [Fact]
    public void Create_ThrowsWhenDefaultValueCountDoesNotMatchParameterCount()
    {
        var methodInfo = typeof(Test).GetMethod("SyncInt32WithParam")!;

        Assert.Throws<ArgumentException>(() => ObjectMethodExecutor.Create(methodInfo, [1, 2]));
    }

    [Fact]
    public async Task StaticAsyncTaskTests()
    {
        var validator = new Validator();
        var executor = ObjectMethodExecutor.Create(typeof(Test).GetMethod("StaticAsyncTask")!);
        var result = await executor.ExecuteAsync(null, [validator]);

        Assert.Null(result);
        Assert.True(validator.HasBeenInvoked);
    }

    [Fact]
    public async Task AsyncTaskTests()
    {
        var validator = new Validator();
        var executor = ObjectMethodExecutor.Create(typeof(Test).GetMethod("AsyncTask")!);
        var result = await executor.ExecuteAsync(new Test(), [validator]);

        Assert.Null(result);
        Assert.True(validator.HasBeenInvoked);
    }

    [Fact]
    public void AsyncVoid_IsNotReportedAsAsync()
    {
        var executor = ObjectMethodExecutor.Create(typeof(Test).GetMethod("AsyncVoid")!);

        Assert.False(executor.IsMethodAsync);
    }

    [Fact]
    public void AsyncVoid_ExecuteAsyncThrows()
    {
        var executor = ObjectMethodExecutor.Create(typeof(Test).GetMethod("AsyncVoid")!);

        var exception = Assert.Throws<InvalidOperationException>(() => _ = executor.ExecuteAsync(new Test(), [new Validator()]));
        Assert.Contains("async void", exception.Message);
    }

    [Fact]
    public void AsyncVoid_ExecuteStartsTheMethod()
    {
        var validator = new Validator();
        var executor = ObjectMethodExecutor.Create(typeof(Test).GetMethod("AsyncVoid")!);

        var result = executor.Execute(new Test(), [validator]);

        Assert.Null(result);
        Assert.True(validator.HasBeenInvoked);
    }

    [Fact]
    public async Task PlainVoid_IsStillExecutableAsync()
    {
        var validator = new Validator();
        var executor = ObjectMethodExecutor.Create(typeof(Test).GetMethod("SyncVoid")!);

        await executor.ExecuteAsync(new Test(), [validator]);

        Assert.True(validator.HasBeenInvoked);
    }

    [Fact]
    public async Task AsyncTaskInt32Tests()
    {
        var executor = ObjectMethodExecutor.Create(typeof(Test).GetMethod("AsyncTaskInt32")!);
        var result = await executor.ExecuteAsync(new Test(), []);
        Assert.Equal(1, result);
    }

    [Fact]
    public async Task ValueTaskInt32Tests()
    {
        var executor = ObjectMethodExecutor.Create(typeof(Test).GetMethod("ValueTaskInt32")!);
        var result = await executor.ExecuteAsync(new Test(), []);
        Assert.Equal(1, result);
    }

    [Fact]
    public void Execute_ThrowsWhenTooFewParameters()
    {
        var executor = ObjectMethodExecutor.Create(typeof(Test).GetMethod("SyncInt32WithParam")!);

        var exception = Assert.Throws<ArgumentException>(() => executor.Execute(new Test(), []));
        Assert.Contains("SyncInt32WithParam", exception.Message);
    }

    [Fact]
    public void Execute_ThrowsWhenTooManyParameters()
    {
        var executor = ObjectMethodExecutor.Create(typeof(Test).GetMethod("SyncInt32WithParam")!);

        Assert.Throws<ArgumentException>(() => executor.Execute(new Test(), [1, 2]));
    }

    [Fact]
    public void Execute_ThrowsWhenParametersIsNullAndMethodTakesParameters()
    {
        var executor = ObjectMethodExecutor.Create(typeof(Test).GetMethod("SyncInt32WithParam")!);

        Assert.Throws<ArgumentException>(() => executor.Execute(new Test(), parameters: null));
    }

    [Fact]
    public void Execute_AllowsNullParametersForParameterlessMethod()
    {
        var executor = ObjectMethodExecutor.Create(typeof(Test).GetMethod("SyncInt32")!);

        Assert.Equal(1, executor.Execute(new Test(), parameters: null));
    }

    [Fact]
    public void ExecuteAsync_ThrowsWhenParameterCountIsWrong()
    {
        var executor = ObjectMethodExecutor.Create(typeof(Test).GetMethod("AsyncTaskInt32WithParam")!);

        Assert.Throws<ArgumentException>(() => _ = executor.ExecuteAsync(new Test(), []));
    }

    [Fact]
    public async Task ExecuteAsync_AllowsNullParametersForParameterlessMethod()
    {
        var executor = ObjectMethodExecutor.Create(typeof(Test).GetMethod("AsyncTaskInt32")!);

        Assert.Equal(1, await executor.ExecuteAsync(new Test(), parameters: null));
    }

    [Fact]
    public async Task AsyncTaskInt32WithParamTests()
    {
        var executor = ObjectMethodExecutor.Create(typeof(Test).GetMethod("AsyncTaskInt32WithParam")!);
        var result = await executor.ExecuteAsync(new Test(), [12]);
        Assert.Equal(12, result);
    }

    [Fact]
    public async Task AsyncCustomAwaiter()
    {
        var executor = ObjectMethodExecutor.Create(typeof(Test).GetMethod("AsyncCustomAwaiter")!);
        var result = await executor.ExecuteAsync(new Test(), []);
        Assert.Null(result);
    }

    [Fact]
    public async Task AwaiterImplementingOnlyINotifyCompletion()
    {
        var executor = ObjectMethodExecutor.Create(typeof(Test).GetMethod("NotifyOnlyAwaitable")!);

        Assert.True(executor.IsMethodAsync);
        Assert.Equal(42, await executor.ExecuteAsync(new Test(), []));
    }

    private sealed class NotifyOnlyAwaitable
    {
        public NotifyOnlyAwaiter GetAwaiter() => new();

        internal sealed class NotifyOnlyAwaiter : INotifyCompletion
        {
            public bool IsCompleted => false;

            public int GetResult() => 42;

            public void OnCompleted(Action continuation) => ThreadPool.QueueUserWorkItem(_ => continuation());
        }
    }

    [Fact]
    public async Task AsyncValueTaskTests()
    {
        var validator = new Validator();
        var executor = ObjectMethodExecutor.Create(typeof(Test).GetMethod("AsyncValueTask")!);
        var result = await executor.ExecuteAsync(new Test(), [validator]);

        Assert.Null(result);
        Assert.True(validator.HasBeenInvoked);
    }

    [Fact]
    public async Task SyncVoidCalledAsyncTest()
    {
        var validator = new Validator();
        var executor = ObjectMethodExecutor.Create(typeof(Test).GetMethod("SyncVoid")!);
        var result = await executor.ExecuteAsync(new Test(), [validator]);

        Assert.Null(result);
        Assert.True(validator.HasBeenInvoked);
    }

    [Fact]
    public async Task FSharpAsync()
    {
        var executor = ObjectMethodExecutor.Create(typeof(FSharpTests.Say).GetMethod("get_int32")!);
        var result = await executor.ExecuteAsync(new FSharpTests.Say(), []);
        Assert.Equal(42, result);
    }

    [Fact]
    public async Task FSharpAsync_Unit()
    {
        var executor = ObjectMethodExecutor.Create(typeof(FSharpTests.Say).GetMethod("get_dummyUnit")!);
        var result = await executor.ExecuteAsync(new FSharpTests.Say(), []);
        Assert.Null(result);
    }

    [Theory]
    [InlineData("get_taskUnit")]
    [InlineData("get_valueTaskUnit")]
    public async Task FSharpTaskOfUnit_IsAwaitedAsATaskWithoutResult(string methodName)
    {
        var executor = ObjectMethodExecutor.Create(typeof(FSharpTests.Say).GetMethod(methodName)!);
        Assert.True(executor.IsMethodAsync);
        var result = await executor.ExecuteAsync(new FSharpTests.Say(), []);
        Assert.Null(result);
    }

    [Fact]
    public async Task FSharpTaskOfUnit_PropagatesTheException()
    {
        var executor = ObjectMethodExecutor.Create(typeof(FSharpTests.Say).GetMethod("get_failingTaskUnit")!);
        var exception = await Assert.ThrowsAsync<InvalidOperationException>(async () => await executor.ExecuteAsync(new FSharpTests.Say(), []));
        Assert.Equal("failed", exception.Message);
    }

    [Fact]
    public async Task Documentation_TrimAotCompatible()
    {
        #region ObjectMethodExecutor_TrimAotCompatible
        var methodInfo = typeof(Sample).GetMethod(nameof(Sample.AsyncMethod))!;

        // Calls the method through reflection: no expression tree is compiled
        var executor = ObjectMethodExecutor.CreateTrimAotCompatible(methodInfo);

        Assert.True(executor.IsMethodAsync);
        Assert.Equal(13, await executor.ExecuteAsync(new Sample { Offset = 10 }, [1, 2]));
        #endregion
    }

    [Theory]
    [InlineData(nameof(Test.AsyncTaskInt32), 1)]
    [InlineData(nameof(Test.ValueTaskInt32), 1)]
    [InlineData(nameof(Test.AsyncTaskString), "a")]
    [InlineData(nameof(Test.ValueTaskString), "a")]
    [InlineData(nameof(Test.DerivedTaskInt32), 2)]
    public async Task TrimAotCompatible_AwaitsTheResultOfTasks(string methodName, object expected)
    {
        var executor = ObjectMethodExecutor.CreateTrimAotCompatible(typeof(Test).GetMethod(methodName)!);
        Assert.True(executor.IsMethodAsync);
        Assert.Equal(expected, await executor.ExecuteAsync(new Test(), []));
    }

    [Theory]
    [InlineData(nameof(Test.AsyncTask))]
    [InlineData(nameof(Test.AsyncValueTask))]
    public async Task TrimAotCompatible_AwaitsTasksWithoutResult(string methodName)
    {
        var executor = ObjectMethodExecutor.CreateTrimAotCompatible(typeof(Test).GetMethod(methodName)!);
        var validator = new Validator();
        Assert.True(executor.IsMethodAsync);
        Assert.Null(await executor.ExecuteAsync(new Test(), [validator]));
        Assert.True(validator.HasBeenInvoked);
    }

    [Fact]
    public async Task TrimAotCompatible_StaticAsyncTask()
    {
        var executor = ObjectMethodExecutor.CreateTrimAotCompatible(typeof(Test).GetMethod(nameof(Test.StaticAsyncTask))!);
        var validator = new Validator();
        Assert.Null(await executor.ExecuteAsync(target: null, [validator]));
        Assert.True(validator.HasBeenInvoked);
    }

    [Fact]
    public async Task TrimAotCompatible_SyncMethod()
    {
        var executor = ObjectMethodExecutor.CreateTrimAotCompatible(typeof(Test).GetMethod(nameof(Test.SyncInt32WithParam))!);
        Assert.False(executor.IsMethodAsync);
        Assert.Equal(5, executor.Execute(new Test(), [5]));
        Assert.Equal(5, await executor.ExecuteAsync(new Test(), [5]));
    }

    [Fact]
    public async Task TrimAotCompatible_CustomAwaitableIsNotAsync()
    {
        var executor = ObjectMethodExecutor.CreateTrimAotCompatible(typeof(Test).GetMethod(nameof(Test.NotifyOnlyAwaitable))!);
        Assert.False(executor.IsMethodAsync);
        _ = Assert.IsType<NotifyOnlyAwaitable>(await executor.ExecuteAsync(new Test(), []));
    }

    [Fact]
    public async Task TrimAotCompatible_DoesNotWrapExceptions()
    {
        var syncExecutor = ObjectMethodExecutor.CreateTrimAotCompatible(typeof(Test).GetMethod(nameof(Test.Throw))!);
        Assert.Throws<InvalidOperationException>(() => syncExecutor.Execute(new Test(), []));

        var asyncExecutor = ObjectMethodExecutor.CreateTrimAotCompatible(typeof(Test).GetMethod(nameof(Test.ThrowAsync))!);
        await Assert.ThrowsAsync<InvalidOperationException>(async () => await asyncExecutor.ExecuteAsync(new Test(), []));
    }

    [Theory]
    [InlineData(nameof(Test.FaultedTask))]
    [InlineData(nameof(Test.FaultedTaskInt32))]
    [InlineData(nameof(Test.FaultedTaskString))]
    [InlineData(nameof(Test.FaultedValueTask))]
    [InlineData(nameof(Test.FaultedValueTaskInt32))]
    [InlineData(nameof(Test.FaultedValueTaskString))]
    [InlineData(nameof(Test.FaultedAfterYieldTaskInt32))]
    [InlineData(nameof(Test.FaultedAfterYieldValueTaskInt32))]
    public async Task TrimAotCompatible_AwaitingAFaultedTaskThrowsTheOriginalException(string methodName)
    {
        var executor = ObjectMethodExecutor.CreateTrimAotCompatible(typeof(Test).GetMethod(methodName)!);
        Assert.True(executor.IsMethodAsync);
        var exception = await Assert.ThrowsAsync<InvalidOperationException>(async () => await executor.ExecuteAsync(new Test(), []));
        Assert.Equal("faulted", exception.Message);
    }

    [Fact]
    public void TrimAotCompatible_MutatingStructMethod_AppliesMutationToBoxedInstance()
    {
        object boxed = new MutableCounter();
        var executor = ObjectMethodExecutor.CreateTrimAotCompatible(typeof(MutableCounter).GetMethod(nameof(MutableCounter.Increment))!);
        executor.Execute(boxed, []);
        Assert.Equal(1, ((MutableCounter)boxed).Value);
    }

    [Fact]
    public void TrimAotCompatible_AsyncVoid_ExecuteAsyncThrows()
    {
        var executor = ObjectMethodExecutor.CreateTrimAotCompatible(typeof(Test).GetMethod(nameof(Test.AsyncVoid))!);
        Assert.False(executor.IsMethodAsync);
        var exception = Assert.Throws<InvalidOperationException>(() => _ = executor.ExecuteAsync(new Test(), [new Validator()]));
        Assert.Contains("async void", exception.Message);
    }

    [Fact]
    public void TrimAotCompatible_ThrowsWhenParameterCountIsWrong()
    {
        var executor = ObjectMethodExecutor.CreateTrimAotCompatible(typeof(Test).GetMethod(nameof(Test.SyncInt32WithParam))!);
        Assert.Throws<ArgumentException>(() => executor.Execute(new Test(), []));
    }

    private sealed class Validator
    {
        public bool HasBeenInvoked { get; private set; }

        public void Invoked() => HasBeenInvoked = true;
    }

#pragma warning disable CA1822 // Mark members as static
    private sealed class Test
    {
        public static void StaticSyncVoid(Validator validator)
        {
            validator.Invoked();
        }

        public void SyncVoid(Validator validator)
        {
            validator.Invoked();
        }

        public int SyncInt32() => 1;

        public int SyncInt32WithParam(int i) => i;

        public static async Task StaticAsyncTask(Validator validator)
        {
            await Task.Delay(1);
            validator.Invoked();
        }

        public async Task AsyncTask(Validator validator)
        {
            await Task.Delay(1);
            validator.Invoked();
        }

        public Task<int> AsyncTaskInt32() => Task.FromResult(1);

        public async Task<int> AsyncTaskInt32WithParam(int i)
        {
            await Task.Delay(1);
            return i;
        }

        public ValueTask<int> ValueTaskInt32() => ValueTask.FromResult(1);

        public async Task<string> AsyncTaskString()
        {
            await Task.Yield();
            return "a";
        }

        public ValueTask<string> ValueTaskString() => new(AsyncTaskString());

        public DerivedTask DerivedTaskInt32()
        {
            var task = new DerivedTask();
            task.Start();
            return task;
        }

        public int Throw() => throw new InvalidOperationException();

        public Task<int> ThrowAsync() => throw new InvalidOperationException();

        public Task FaultedTask() => Task.FromException(new InvalidOperationException("faulted"));

        public Task<int> FaultedTaskInt32() => Task.FromException<int>(new InvalidOperationException("faulted"));

        public Task<string> FaultedTaskString() => Task.FromException<string>(new InvalidOperationException("faulted"));

        public ValueTask FaultedValueTask() => ValueTask.FromException(new InvalidOperationException("faulted"));

        public ValueTask<int> FaultedValueTaskInt32() => ValueTask.FromException<int>(new InvalidOperationException("faulted"));

        public ValueTask<string> FaultedValueTaskString() => ValueTask.FromException<string>(new InvalidOperationException("faulted"));

        public async Task<int> FaultedAfterYieldTaskInt32()
        {
            await Task.Yield();
            throw new InvalidOperationException("faulted");
        }

        public async ValueTask<int> FaultedAfterYieldValueTaskInt32()
        {
            await Task.Yield();
            throw new InvalidOperationException("faulted");
        }

        public NotifyOnlyAwaitable NotifyOnlyAwaitable() => new();

        public async ValueTask AsyncValueTask(Validator validator)
        {
            await Task.Delay(1);
            validator.Invoked();
        }

        public YieldAwaitable AsyncCustomAwaiter() => Task.Yield();

#pragma warning disable MA0155 // Do not use async void methods - this is the shape under test
        public async void AsyncVoid(Validator validator)
        {
            validator.Invoked();
            await Task.Delay(1);
        }
#pragma warning restore MA0155
    }

    private sealed class DerivedTask() : Task<int>(() => 2);
#pragma warning restore CA1822
}
