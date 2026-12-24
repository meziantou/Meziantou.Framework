---
title: Parameters
description: Pass the arguments of the method, and keep default values with the executor.
---

## Pass the arguments

[Execute](cref:Meziantou.Framework.ObjectMethodExecutor.Execute) and [ExecuteAsync](cref:Meziantou.Framework.ObjectMethodExecutor.ExecuteAsync) take the arguments as an `object?[]`, with exactly one entry per parameter of the method, in order. A wrong number of arguments throws an `ArgumentException`. For a method without parameters, `null` and an empty array are both accepted.

The executor does not apply the default values of optional parameters: pass a value for each parameter.

## null and value types

`null` gives the default value of a parameter of a value type, as `MethodInfo.Invoke` does: `0` for an `int`, for instance. It stays `null` for a nullable value type, such as `int?`, and for a reference type.

## By-reference parameters

The methods can have `in`, `ref` and `out` parameters. When the method returns, the new values are in the array of the arguments. The array does not change when the method throws an exception.

<!-- ref:../../tests/Meziantou.Framework.ObjectMethodExecutor.Tests/ObjectMethodExecutorTests.cs;region=ObjectMethodExecutor_ByReference;format=md-fenced-code-block;dedent=true -->
```csharp
var methodInfo = typeof(int).GetMethod(nameof(int.TryParse), [typeof(string), typeof(int).MakeByRefType()])!;
var executor = ObjectMethodExecutor.Create(methodInfo);

// The value of the out parameter is copied to the array
var parameters = new object?[] { "42", null };
Assert.Equal(true, executor.Execute(target: null, parameters));
Assert.Equal(42, parameters[1]);
```
<!-- endref -->

For an asynchronous method, the values are the ones the parameters have when the method returns its awaitable, not when the awaitable completes.

## Conversions of the arguments

Except for `null`, an executor built by [Create](cref:Meziantou.Framework.ObjectMethodExecutor.Create) does not convert the arguments: each value must have the type of the parameter, or a type that derives from it or implements it. The only exception is an enumeration and its underlying type, which replace each other unless the parameter is nullable. An executor built by [CreateTrimAotCompatible](cref:Meziantou.Framework.ObjectMethodExecutor.CreateTrimAotCompatible) follows the rules of `MethodInfo.Invoke`: it widens the numeric values, but only for the parameters that are neither nullable nor by-reference.

| Argument | `Create` | `CreateTrimAotCompatible` |
| --- | --- | --- |
| An `int` for a `long` parameter, or another widening numeric conversion | `InvalidCastException` | The value is widened |
| An `int` for a `long?` or a `ref long` parameter | `InvalidCastException` | `ArgumentException` |
| An `int` for a `DayOfWeek` parameter, or the reverse | The value is accepted | The value is accepted |
| An `int` for a `ref DayOfWeek` parameter, or the reverse | The value is accepted | `ArgumentException` |
| An `int` for a `DayOfWeek?` parameter, or the reverse | `InvalidCastException` | `ArgumentException` |
| `Type.Missing` for an optional parameter | `InvalidCastException` | The default value of the parameter |
| A value of any other type | `InvalidCastException` | `ArgumentException` |

Pass values of the exact types to get the same behavior with the two executors.

## Methods that are not supported

[Create](cref:Meziantou.Framework.ObjectMethodExecutor.Create) throws an `ArgumentException` that names the method, and the parameter if any, when it cannot call the method:

- a parameter is a pointer, or a `ref struct` such as `Span<T>`;
- the method returns a reference (`ref int`), a pointer or a `ref struct`;
- the method is an instance method of a `ref struct`;
- the method, or its type, has generic parameters without a value: call `MakeGenericMethod` first.

[CreateTrimAotCompatible](cref:Meziantou.Framework.ObjectMethodExecutor.CreateTrimAotCompatible) does not check the method. It can call the methods with pointers and the ones that return a reference, in which case the result is the value the reference points to. The other methods throw when you call them.

## Keep default values

`Create(methodInfo, parameterDefaultValues)` stores one default value per parameter with the executor, and `GetDefaultValueForParameter(index)` returns it. Use them to build the arguments when the caller has no value for some parameters, for instance a parameter that a framework did not bind:

<!-- ref:../../tests/Meziantou.Framework.ObjectMethodExecutor.Tests/ObjectMethodExecutorTests.cs;region=ObjectMethodExecutor_DefaultValues;format=md-fenced-code-block;dedent=true -->
```csharp
var methodInfo = typeof(Sample).GetMethod(nameof(Sample.AsyncMethod))!;
var executor = ObjectMethodExecutor.Create(methodInfo, parameterDefaultValues: [0, 100]);

// The caller has a value for the first parameter only
var parameters = new object?[] { 5, executor.GetDefaultValueForParameter(1) };
Assert.Equal(105, await executor.ExecuteAsync(new Sample(), parameters));
```
<!-- endref -->

The executor never reads these values: they are only stored for the caller. [Create](cref:Meziantou.Framework.ObjectMethodExecutor.Create) throws an `ArgumentException` when the array does not have one entry per parameter, and [GetDefaultValueForParameter](cref:Meziantou.Framework.ObjectMethodExecutor.GetDefaultValueForParameter) throws an `InvalidOperationException` when the executor was created without default values.
