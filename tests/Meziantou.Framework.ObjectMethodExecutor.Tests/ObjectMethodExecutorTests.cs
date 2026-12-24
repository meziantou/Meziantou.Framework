using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;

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
    public void Documentation_ByReference()
    {
        #region ObjectMethodExecutor_ByReference
        var methodInfo = typeof(int).GetMethod(nameof(int.TryParse), [typeof(string), typeof(int).MakeByRefType()])!;
        var executor = ObjectMethodExecutor.Create(methodInfo);

        // The value of the out parameter is copied to the array
        var parameters = new object?[] { "42", null };
        Assert.Equal(true, executor.Execute(target: null, parameters));
        Assert.Equal(42, parameters[1]);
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

        public void Add(int value, out int newValue)
        {
            Value += value + 1;
            newValue = Value;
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

    public static TheoryData<string, object?[], object?, object?[]> Arguments() => new()
    {
        { nameof(Signatures.Int32), [null], 0, [null] },
        { nameof(Signatures.Int32), [1], 1, [1] },
        { nameof(Signatures.Int32), [DayOfWeek.Monday], 1, [DayOfWeek.Monday] },
        { nameof(Signatures.Enum), [null], DayOfWeek.Sunday, [null] },
        { nameof(Signatures.Enum), [1], DayOfWeek.Monday, [1] },
        { nameof(Signatures.Struct), [null], default(Guid), [null] },
        { nameof(Signatures.NullableInt32), [null], null, [null] },
        { nameof(Signatures.NullableInt32), [2], 2, [2] },
        { nameof(Signatures.String), [null], null, [null] },
        { nameof(Signatures.In), [1], 1, [1] },
        { nameof(Signatures.In), [null], 0, [0] },
        { nameof(Signatures.Ref), [1], 1, [2] },
        { nameof(Signatures.Ref), [null], 0, [1] },
        { nameof(Signatures.RefNullable), [null], null, [null] },
        { nameof(Signatures.Out), ["1", null], true, ["1", 1] },
        { nameof(Signatures.OutVoid), [null, null], null, ["a", null] },
        { nameof(Signatures.StaticRef), [1, "a"], "a", [2, "a1"] },
    };

    [Theory]
    [MemberData(nameof(Arguments))]
    public async Task Arguments_GiveTheSameResultWithTheTwoExecutors(string methodName, object?[] arguments, object? expectedResult, object?[] expectedArguments)
    {
        var methodInfo = typeof(Signatures).GetMethod(methodName)!;
        foreach (var executor in (ObjectMethodExecutor[])[ObjectMethodExecutor.Create(methodInfo), ObjectMethodExecutor.CreateTrimAotCompatible(methodInfo)])
        {
            var parameters = arguments.ToArray();
            Assert.Equal(expectedResult, executor.Execute(new Signatures(), parameters));
            Assert.Equal(expectedArguments, parameters);

            parameters = arguments.ToArray();
            Assert.Equal(expectedResult, await executor.ExecuteAsync(new Signatures(), parameters));
            Assert.Equal(expectedArguments, parameters);
        }
    }

    [Theory]
    [InlineData(nameof(Signatures.RefTask))]
    [InlineData(nameof(Signatures.RefValueTask))]
    public async Task AsyncMethodWithByReferenceParameters(string methodName)
    {
        var methodInfo = typeof(Signatures).GetMethod(methodName)!;
        foreach (var executor in (ObjectMethodExecutor[])[ObjectMethodExecutor.Create(methodInfo), ObjectMethodExecutor.CreateTrimAotCompatible(methodInfo)])
        {
            Assert.True(executor.IsMethodAsync);
            var parameters = new object?[] { null, null };
            Assert.Equal(0, await executor.ExecuteAsync(new Signatures(), parameters));
            Assert.Equal([1, "a"], parameters);
        }
    }

    [Fact]
    public void ByReferenceParameters_AreNotCopiedWhenTheMethodThrows()
    {
        var methodInfo = typeof(Signatures).GetMethod(nameof(Signatures.RefThrow))!;
        foreach (var executor in (ObjectMethodExecutor[])[ObjectMethodExecutor.Create(methodInfo), ObjectMethodExecutor.CreateTrimAotCompatible(methodInfo)])
        {
            var parameters = new object?[] { 1 };
            Assert.Throws<InvalidOperationException>(() => executor.Execute(new Signatures(), parameters));
            Assert.Equal([1], parameters);
        }
    }

    [Fact]
    public void ByReferenceParameters_MutatingStructMethod_AppliesMutationToBoxedInstance()
    {
        object target = new MutableCounter();
        var parameters = new object?[] { null, null };
        ObjectMethodExecutor.Create(typeof(MutableCounter).GetMethod(nameof(MutableCounter.Add))!).Execute(target, parameters);

        Assert.Equal(1, ((MutableCounter)target).Value);
        Assert.Equal([null, 1], parameters);
    }

    // The rows of the table of docs/ObjectMethodExecutor/04-Parameters.md. A null result means that the executor rejects the argument.
    public static TheoryData<string, object, object?, object?> ArgumentConversions() => new()
    {
        { nameof(Signatures.Int64), 1, null, 1L },
        { nameof(Signatures.NullableInt64), 1, null, null },
        { nameof(Signatures.RefInt64), 1, null, null },
        { nameof(Signatures.Enum), 1, DayOfWeek.Monday, DayOfWeek.Monday },
        { nameof(Signatures.Int32), DayOfWeek.Monday, 1, 1 },
        { nameof(Signatures.RefEnum), 1, DayOfWeek.Monday, null },
        { nameof(Signatures.Ref), DayOfWeek.Monday, 1, null },
        { nameof(Signatures.NullableEnum), 1, null, null },
        { nameof(Signatures.NullableInt32), DayOfWeek.Monday, null, null },
        { nameof(Signatures.String), 1, null, null },
    };

    [Theory]
    [MemberData(nameof(ArgumentConversions))]
    public void ArgumentConversions_OfTheTwoExecutors(string methodName, object argument, object? expectedResult, object? expectedTrimAotCompatibleResult)
    {
        var methodInfo = typeof(Signatures).GetMethod(methodName)!;
        var executor = ObjectMethodExecutor.Create(methodInfo);
        if (expectedResult is null)
        {
            Assert.Throws<InvalidCastException>(() => executor.Execute(new Signatures(), [argument]));
        }
        else
        {
            Assert.Equal(expectedResult, executor.Execute(new Signatures(), [argument]));
        }

        var trimAotCompatibleExecutor = ObjectMethodExecutor.CreateTrimAotCompatible(methodInfo);
        if (expectedTrimAotCompatibleResult is null)
        {
            Assert.Throws<ArgumentException>(() => trimAotCompatibleExecutor.Execute(new Signatures(), [argument]));
        }
        else
        {
            Assert.Equal(expectedTrimAotCompatibleResult, trimAotCompatibleExecutor.Execute(new Signatures(), [argument]));
        }
    }

    [Fact]
    public void ArgumentConversions_TypeMissing()
    {
        var methodInfo = typeof(Signatures).GetMethod(nameof(Signatures.Optional))!;
        Assert.Throws<InvalidCastException>(() => ObjectMethodExecutor.Create(methodInfo).Execute(new Signatures(), [Type.Missing]));
        Assert.Equal(12, ObjectMethodExecutor.CreateTrimAotCompatible(methodInfo).Execute(new Signatures(), [Type.Missing]));
    }

    [Theory]
    [InlineData(nameof(Signatures.Span), "'value'")]
    [InlineData(nameof(Signatures.RefSpan), "'value'")]
    [InlineData(nameof(Signatures.Pointer), "'value'")]
    [InlineData(nameof(Signatures.FunctionPointer), "'value'")]
    [InlineData(nameof(Signatures.ReturnRef), "return type")]
    [InlineData(nameof(Signatures.ReturnSpan), "return type")]
    [InlineData(nameof(Signatures.ReturnPointer), "return type")]
    [InlineData(nameof(Signatures.Generic), "generic parameters")]
    public void Create_ThrowsWhenTheSignatureIsNotSupported(string methodName, string expectedMessage)
    {
        var exception = Assert.Throws<ArgumentException>(() => ObjectMethodExecutor.Create(typeof(Signatures).GetMethod(methodName)!));
        Assert.Equal("methodInfo", exception.ParamName);
        Assert.Contains("Signatures." + methodName, exception.Message);
        Assert.Contains(expectedMessage, exception.Message);
    }

    [Fact]
    public void Create_ThrowsForAnInstanceMethodOfARefStruct()
    {
        var exception = Assert.Throws<ArgumentException>(() => ObjectMethodExecutor.Create(typeof(RefStruct).GetMethod(nameof(RefStruct.Get))!));
        Assert.Contains("RefStruct.Get", exception.Message);
    }

    [Theory]
    [InlineData(nameof(InterfaceAwaitables.Inherited), 7)]
    [InlineData(nameof(InterfaceAwaitables.InheritedAwaiter), 8)]
    [InlineData(nameof(InterfaceAwaitables.Hidden), "9")]
    public async Task AwaitableInterface_InheritsItsMembers(string methodName, object expected)
    {
        var executor = ObjectMethodExecutor.Create(typeof(InterfaceAwaitables).GetMethod(methodName)!);
        Assert.True(executor.IsMethodAsync);
        Assert.Equal(expected, await executor.ExecuteAsync(new InterfaceAwaitables(), []));
    }

    [Fact]
    public async Task AwaitableInterface_AmbiguousGetAwaiterIsNotAsync()
    {
        // "await" does not compile for this type
        var executor = ObjectMethodExecutor.Create(typeof(InterfaceAwaitables).GetMethod(nameof(InterfaceAwaitables.Ambiguous))!);
        Assert.False(executor.IsMethodAsync);
        _ = Assert.IsType<AmbiguousAwaitable>(await executor.ExecuteAsync(new InterfaceAwaitables(), []));
    }

    [Fact]
    public async Task FSharpAsync_SeveralCopiesOfFSharpCore()
    {
        var contexts = await ExecuteInSeveralContexts();

        // The executor does not prevent the contexts from being unloaded
        for (var i = 0; i < 100 && Array.Exists(contexts, context => context.IsAlive); i++)
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
            await Task.Delay(10);
        }

        Assert.All(contexts, context => Assert.False(context.IsAlive));

        [MethodImpl(MethodImplOptions.NoInlining)]
        static async Task<WeakReference[]> ExecuteInSeveralContexts()
        {
            return [await ExecuteInNewContext(), await ExecuteInNewContext()];
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        static async Task<WeakReference> ExecuteInNewContext()
        {
            var context = new FSharpLoadContext();
            var type = context.LoadFromAssemblyPath(typeof(FSharpTests.Say).Assembly.Location).GetType(typeof(FSharpTests.Say).FullName!)!;
            Assert.NotEqual(typeof(FSharpTests.Say), type);

            var executor = ObjectMethodExecutor.Create(type.GetMethod("get_int32")!);
            Assert.True(executor.IsMethodAsync);
            Assert.Equal(42, await executor.ExecuteAsync(Activator.CreateInstance(type), []));

            foreach (var methodName in (string[])["get_dummyUnit", "get_taskUnit", "get_valueTaskUnit"])
            {
                executor = ObjectMethodExecutor.Create(type.GetMethod(methodName)!);
                Assert.True(executor.IsMethodAsync);
                Assert.Null(await executor.ExecuteAsync(Activator.CreateInstance(type), []));
            }

            context.Unload();
            return new WeakReference(context);
        }
    }

    // Loads its own copy of FSharp.Core
    private sealed class FSharpLoadContext() : AssemblyLoadContext(name: "FSharp", isCollectible: true)
    {
        protected override Assembly? Load(AssemblyName assemblyName)
        {
            return assemblyName.Name is "FSharp.Core"
                ? LoadFromAssemblyPath(Path.Combine(AppContext.BaseDirectory, "FSharp.Core.dll"))
                : null;
        }
    }

    private interface IInheritedAwaitableBase
    {
        TaskAwaiter<int> GetAwaiter();
    }

    private interface IInheritedAwaitable : IInheritedAwaitableBase;

    private sealed class InheritedAwaitable : IInheritedAwaitable
    {
        public TaskAwaiter<int> GetAwaiter() => Task.FromResult(7).GetAwaiter();
    }

    private interface IAwaiterBase : INotifyCompletion
    {
        bool IsCompleted { get; }

        int GetResult();
    }

    private interface IAwaiter : IAwaiterBase;

    private interface IAwaitableWithInheritedAwaiter
    {
        IAwaiter GetAwaiter();
    }

    private sealed class AwaitableWithInheritedAwaiter : IAwaitableWithInheritedAwaiter, IAwaiter
    {
        public bool IsCompleted => false;

        public IAwaiter GetAwaiter() => this;

        public int GetResult() => 8;

        public void OnCompleted(Action continuation) => ThreadPool.QueueUserWorkItem(_ => continuation());
    }

    private interface IHidingAwaitableBase : IInheritedAwaitableBase
    {
        new TaskAwaiter<string> GetAwaiter();
    }

    private interface IHidingAwaitable : IInheritedAwaitableBase, IHidingAwaitableBase;

    private sealed class HidingAwaitable : IHidingAwaitable
    {
        TaskAwaiter<int> IInheritedAwaitableBase.GetAwaiter() => throw new InvalidOperationException("This member is hidden");

        TaskAwaiter<string> IHidingAwaitableBase.GetAwaiter() => Task.FromResult("9").GetAwaiter();
    }

    private interface IOtherAwaitableBase
    {
        TaskAwaiter<string> GetAwaiter();
    }

    private interface IAmbiguousAwaitable : IInheritedAwaitableBase, IOtherAwaitableBase;

    private sealed class AmbiguousAwaitable : IAmbiguousAwaitable
    {
        TaskAwaiter<int> IInheritedAwaitableBase.GetAwaiter() => throw new InvalidOperationException();

        TaskAwaiter<string> IOtherAwaitableBase.GetAwaiter() => throw new InvalidOperationException();
    }

    private readonly ref struct RefStruct(int value)
    {
        public int Get() => value;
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

#pragma warning disable CA1859 // Use concrete types - the interfaces are the return types under test
    private sealed class InterfaceAwaitables
    {
        public IInheritedAwaitable Inherited() => new InheritedAwaitable();

        public IAwaitableWithInheritedAwaiter InheritedAwaiter() => new AwaitableWithInheritedAwaiter();

        public IHidingAwaitable Hidden() => new HidingAwaitable();

        public IAmbiguousAwaitable Ambiguous() => new AmbiguousAwaitable();
    }
#pragma warning restore CA1859

    private sealed class Signatures
    {
        private int _field;

        public int Int32(int value) => value;

        public long Int64(long value) => value;

        public long? NullableInt64(long? value) => value;

        public long RefInt64(ref long value) => value;

        public DayOfWeek Enum(DayOfWeek value) => value;

        public DayOfWeek? NullableEnum(DayOfWeek? value) => value;

        public DayOfWeek RefEnum(ref DayOfWeek value) => value;

        public Guid Struct(Guid value) => value;

        public int? NullableInt32(int? value) => value;

        public string? String(string? value) => value;

        public int Optional(int value = 12) => value;

        public int In(in int value) => value;

        public int Ref(ref int value) => value++;

        public int? RefNullable(ref int? value) => value;

        public bool Out(string text, out int value) => int.TryParse(text, CultureInfo.InvariantCulture, out value);

        public void OutVoid(out string text, out string? other)
        {
            text = "a";
            other = null;
        }

        public static string StaticRef(ref int value, ref string text)
        {
            var result = text;
            text += value.ToString(CultureInfo.InvariantCulture);
            value++;
            return result;
        }

        public Task<int> RefTask(ref int value, out string text)
        {
            text = "a";
            return Task.FromResult(value++);
        }

        public ValueTask<int> RefValueTask(ref int value, out string text) => new(RefTask(ref value, out text));

        public void RefThrow(ref int value)
        {
            value = 2;
            throw new InvalidOperationException();
        }

        public int Span(ReadOnlySpan<char> value) => value.Length;

        public int RefSpan(ref ReadOnlySpan<char> value) => value.Length;

        public bool Pointer(int* value) => value is null;

        public bool FunctionPointer(delegate*<int> value) => value is null;

        public ref int ReturnRef() => ref _field;

        public ReadOnlySpan<char> ReturnSpan() => "a";

        public int* ReturnPointer() => null;

        public T Generic<T>(T value) => value;
    }

    private sealed class DerivedTask() : Task<int>(() => 2);
#pragma warning restore CA1822
}
