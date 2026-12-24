---
title: Trimming and Native AOT
description: Create the executor with CreateTrimAotCompatible to call methods in trimmed and Native AOT applications.
---

[Create](cref:Meziantou.Framework.ObjectMethodExecutor.Create) builds an executor that calls any method of any type: it reflects over the type of the method, compiles expression trees, and may construct generic types at run time, for instance to adapt an F# `Async<T>`. It is marked with `[RequiresUnreferencedCode]` and `[RequiresDynamicCode]`, so the compiler warns where you use it in a project that is trimmed or published with Native AOT.

- The trimmer cannot see the methods you call through a `MethodInfo`, nor the awaiter members the executor looks for, and may remove them.
- Native AOT cannot create, at run time, the generic instantiations that were not compiled ahead of time.

## CreateTrimAotCompatible

[CreateTrimAotCompatible](cref:Meziantou.Framework.ObjectMethodExecutor.CreateTrimAotCompatible) builds an executor that works in trimmed and Native AOT applications. It calls the method through reflection instead of compiling an expression tree, so each call is slower than with an executor built by [Create](cref:Meziantou.Framework.ObjectMethodExecutor.Create):

<!-- ref:../../tests/Meziantou.Framework.ObjectMethodExecutor.Tests/ObjectMethodExecutorTests.cs;region=ObjectMethodExecutor_TrimAotCompatible;format=md-fenced-code-block;dedent=true -->
```csharp
var methodInfo = typeof(Sample).GetMethod(nameof(Sample.AsyncMethod))!;

// Calls the method through reflection: no expression tree is compiled
var executor = ObjectMethodExecutor.CreateTrimAotCompatible(methodInfo);

Assert.True(executor.IsMethodAsync);
Assert.Equal(13, await executor.ExecuteAsync(new Sample { Offset = 10 }, [1, 2]));
```
<!-- endref -->

The exceptions that the method throws are not wrapped in a `TargetInvocationException`. [ExecuteAsync](cref:Meziantou.Framework.ObjectMethodExecutor.ExecuteAsync) awaits only `Task`, `Task<T>`, `ValueTask` and `ValueTask<T>`. A method that returns another awaitable type, such as a custom awaitable or an F# `Async<T>`, is not asynchronous for this executor: [IsMethodAsync](cref:Meziantou.Framework.ObjectMethodExecutor.IsMethodAsync) is `false`, and [ExecuteAsync](cref:Meziantou.Framework.ObjectMethodExecutor.ExecuteAsync) completes with the awaitable itself.

The two executors also accept different arguments, such as an `int` for a `long` parameter: see [Conversions of the arguments](04-Parameters.md#conversions-of-the-arguments).

The trimmer keeps the method only if your code references it, for instance through `typeof(T).GetMethod("Name")` with a constant name, or a `[DynamicallyAccessedMembers]` annotation on the type you get the method from.
