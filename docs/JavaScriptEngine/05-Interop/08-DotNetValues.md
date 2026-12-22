---
title: Converting .NET values
description: Convert .NET values, collections and JSON to JavaScript values and back, and expose typed .NET delegates as functions.
---

The engine does not convert .NET objects by itself. The helpers of this page convert the common types: primitives, dates, collections, dictionaries and JSON. They test the type of each value instead of using reflection, so they work in trimmed and Native AOT applications. Use them inside the scope of the engine.

## From .NET to JavaScript

`realm.FromDotNet` converts a .NET value, and the values it contains, creating the objects in the realm:

<!-- ref:../../../tests/Meziantou.Framework.JavaScriptEngine.Tests/JsEngineEmbeddingTests.cs;region=JavaScriptEngine_FromDotNet;format=md-fenced-code-block;dedent=true -->
```csharp
using var engine = new JsEngine();
var realm = engine.CreateRealm();
using (engine.Enter())
{
    var order = new Dictionary<string, object?>
    {
        ["id"] = "A-12",
        ["date"] = new DateTimeOffset(2024, 5, 1, 0, 0, 0, TimeSpan.Zero),
        ["lines"] = new[]
        {
            new Dictionary<string, object?> { ["sku"] = "pen", ["quantity"] = 2, ["price"] = 1.5m },
            new Dictionary<string, object?> { ["sku"] = "ink", ["quantity"] = 1, ["price"] = 4m },
        },
        ["notes"] = null,
    };

    realm.GlobalObject.SetProperty("order", realm.FromDotNet(order));
}

Assert.Equal("A-12,2024,7,true", realm.Execute("""
    [order.id, order.date.getUTCFullYear(), order.lines.reduce((sum, line) => sum + line.quantity * line.price, 0), order.notes === null].join()
    """).AsString());
```
<!-- endref -->

| .NET | JavaScript |
| --- | --- |
| `null` | `null` |
| `bool`, `string`, `char` | a boolean, a string |
| The numeric types, including `Half`, and on .NET 11 `BFloat16`, `Decimal32`, `Decimal64` and `Decimal128` | a number: a `long`, a `decimal` or a decimal floating-point number can lose precision |
| `BigInteger` | a BigInt |
| An enum | the number of its value |
| `Guid` | a string, such as `8c1a8b0e-3c50-4f0e-8a53-7e7c0b0d4a11` |
| `DateTimeOffset`, `DateTime` | a `Date` (a `DateTime` whose kind is unspecified is UTC) |
| `JsonElement`, `JsonNode` (parsed or created by .NET code) | the value that `JSON.parse` would create from the JSON text |
| A dictionary with string keys (`IDictionary`, `IDictionary<string, T>` or `IReadOnlyDictionary<string, T>`) | an object with a property for each entry |
| An object of a class marked with `[JsExport]` | its JavaScript object, always the same one in a realm. See [Exposing .NET objects](05-ExposingDotNetObjects.md#generate-the-class-with-jsexport) |
| Another `IEnumerable` | an array |
| [JsValue](cref:Meziantou.Framework.JavaScriptEngine.JsValue), [JsObject](cref:Meziantou.Framework.JavaScriptEngine.JsObject) | unchanged |

- With Native AOT, a dictionary that implements only the generic interfaces is supported when its values are `object`, `string`, `bool`, `int`, `long`, `double`, `decimal`, `DateTime`, `DateTimeOffset`, `Guid` or [JsValue](cref:Meziantou.Framework.JavaScriptEngine.JsValue). The dictionaries of .NET (`Dictionary`, `ReadOnlyDictionary`, `ImmutableDictionary`...) implement `IDictionary` and have no such limit.
- Any other type throws a `NotSupportedException`: a class is not converted property by property. Mark it with `[JsExport]`, or expose it with [JsHostObject](cref:Meziantou.Framework.JavaScriptEngine.JsHostObject) or with functions. See [Exposing .NET objects](05-ExposingDotNetObjects.md).
- The arrays and the objects are copies: the changes that a script makes to them do not change the .NET collection. See [Collections are copied](05-ExposingDotNetObjects.md#collections-are-copied).
- A value that contains itself throws an `InvalidOperationException`. A value that appears twice is converted twice: the scripts get two objects.
- A value nested too deeply for the stack of the thread throws a [JsException](cref:Meziantou.Framework.JavaScriptEngine.JsException) with a `RangeError`, which a script can catch when a .NET function returns the value.
- The limits of the engine apply to a conversion made while a script runs, such as the result of a .NET function. The conversion that the host does before it runs a script is not limited.

## From JavaScript to .NET

`engine.ToDotNet` converts a value to the closest .NET type, and `engine.ToDotNet<T>` to a given type:

<!-- ref:../../../tests/Meziantou.Framework.JavaScriptEngine.Tests/JsEngineEmbeddingTests.cs;region=JavaScriptEngine_ToDotNet;format=md-fenced-code-block;dedent=true -->
```csharp
using var engine = new JsEngine();
var realm = engine.CreateRealm();
var value = realm.Execute("({ name: 'pen', tags: ['blue', 'cheap'], price: 1.5, stock: null, created: new Date(0) })");

// Objects are dictionaries, arrays are lists, numbers are doubles, dates are DateTimeOffset
var product = (Dictionary<string, object?>)engine.ToDotNet(value)!;
Assert.Equal("pen", product["name"]);
Assert.Equal(["blue", "cheap"], (List<object?>)product["tags"]!);
Assert.Equal(1.5, product["price"]);
Assert.Null(product["stock"]);
Assert.Equal(DateTimeOffset.UnixEpoch, product["created"]);

// A typed conversion follows the rules of JavaScript, and checks the range of the integers
Assert.Equal(12, engine.ToDotNet<int>(realm.Execute("'12'")));
Assert.Equal("12", engine.ToDotNet<string>(realm.Execute("12")));
Assert.Null(engine.ToDotNet<int?>(JsValue.Undefined));
```
<!-- endref -->

- Without a type, an object becomes a `Dictionary<string, object?>` of its own enumerable properties whose key is a string, and an array becomes a `List<object?>`. The getters run. A function or a symbol throws a `NotSupportedException`, and a value that contains itself an `InvalidOperationException`. The object of a class marked with `[JsExport]` becomes its .NET object.
- An array or an object that appears several times in the value is converted once: the result references the same `List<object?>` or the same `Dictionary<string, object?>` several times, so a change made through one reference is visible through the others. Two arrays with the same content are two lists.
- A value nested too deeply for the stack of the thread, or an array longer than a .NET list can be, is a `RangeError`.
- With a type, the conversion follows the rules of JavaScript (`ToNumber`, `ToString`, `ToBoolean`), then checks the result: an integer type rejects a fraction (a `TypeError`) and a value out of its range (a `RangeError`), as does `decimal`. The number gives a `decimal` with the digits that JavaScript shows: `0.1` is `0.1m`, and `0.1 + 0.2` is `0.30000000000000004m`. A `decimal` of up to 15 significant digits keeps its value when it is converted to a number and back. The floating-point types (`float`, `Half`, and on .NET 11 `BFloat16`, `Decimal32`, `Decimal64` and `Decimal128`) round the number to their precision and keep `NaN` and the infinities. A `Date` outside the years 1 to 9999 cannot be a `DateTimeOffset` or a `DateTime` (a `RangeError`). `undefined` and `null` convert to `null` for a reference type or a nullable type, to `false` for `bool`, and throw for the other value types. A class marked with `[JsExport]` takes the objects of its JavaScript class, and of the classes derived from it: another value is a `TypeError`.
- An enum takes the name of a member, whatever its case, or an integer in the range of its underlying type. As a cast of C#, it accepts an integer that is the value of no member, such as a combination of flags: check it with `Enum.IsDefined` when it matters. A `Guid` takes a string.
- `T[]`, `List<T>` and `Dictionary<string, T>` are supported when `T` is not a collection: `engine.ToDotNet<List<int>>(value)` takes an array or a typed array and converts each element to `int`, and a dictionary takes the own enumerable properties of an object. For nested collections, use [JsValue](cref:Meziantou.Framework.JavaScriptEngine.JsValue) or `object`.
- The conversion is an entry into JavaScript, even when no script runs: the limits of the engine apply to it, because a small script can create a value whose conversion is large. See [Limits and sandboxing](../07-LimitsAndSandboxing.md#what-the-limits-cover).

## 64-bit integers

A JavaScript number is a `double`: it only represents all the integers up to 2<sup>53</sup> - 1 (`Number.MAX_SAFE_INTEGER`). A `long` or a `ulong` is converted to a number, so a larger value loses its last digits. Convert it to a `BigInteger`, which is a BigInt in the scripts, to keep a 64-bit identifier. In the other direction, `long` and `ulong` take a BigInt in their range, or a number up to 2<sup>53</sup> - 1 (a larger one is a `RangeError`):

<!-- ref:../../../tests/Meziantou.Framework.JavaScriptEngine.Tests/JsEngineEmbeddingTests.cs;region=JavaScriptEngine_64BitIntegers;format=md-fenced-code-block;dedent=true -->
```csharp
using var engine = new JsEngine();
var realm = engine.CreateRealm();
using (engine.Enter())
{
    // A number would lose the last digits: give a BigInteger, which is a BigInt in the scripts
    realm.GlobalObject.SetProperty("getId", realm.CreateFunction("getId", () => new BigInteger(1234567890123456789L)));
    realm.GlobalObject.SetProperty("getName", realm.CreateFunction("getName", (long id) => $"User {id}"));
}

Assert.Equal("User 1234567890123456789", realm.Execute("getName(getId())").AsString());
```
<!-- endref -->

## Typed functions

`realm.CreateFunction` also takes a `Func<...>` or an `Action<...>` of up to four arguments. The arguments are converted with `ToDotNet<T>`, and the result with `FromDotNet`:

<!-- ref:../../../tests/Meziantou.Framework.JavaScriptEngine.Tests/JsEngineEmbeddingTests.cs;region=JavaScriptEngine_TypedFunctions;format=md-fenced-code-block;dedent=true -->
```csharp
using var engine = new JsEngine();
var realm = engine.CreateRealm();
var log = new List<string>();
using (engine.Enter())
{
    // The arguments are converted to the types of the delegate, and the result to a JavaScript value
    realm.GlobalObject.SetProperty("add", realm.CreateFunction("add", (int a, int b) => a + b));
    realm.GlobalObject.SetProperty("repeat", realm.CreateFunction("repeat", (string text, int? count) => string.Concat(Enumerable.Repeat(text, count ?? 2))));
    realm.GlobalObject.SetProperty("log", realm.CreateFunction("log", (string message) => log.Add(message)));
}

Assert.Equal(7, realm.Execute("add(3, '4')").AsNumber());
Assert.Equal("abab", realm.Execute("repeat('ab')").AsString());
realm.Execute("log('hello')");
Assert.Equal(["hello"], log);

// An argument that cannot be converted is a TypeError (or a RangeError) of the script
Assert.Equal("TypeError: 1.5 is not an integer", realm.Execute("try { add(1.5, 1); } catch (e) { `${e}` }").AsString());
```
<!-- endref -->

- An argument that the script does not pass is `undefined`: make it nullable (`int?`) to make it optional.
- An argument that cannot be converted throws a `TypeError` or a `RangeError` to the script, which can catch it. When the script does not catch it, the `InnerException` of the [JsException](cref:Meziantou.Framework.JavaScriptEngine.JsException) is the .NET exception that `ToDotNet` throws for a function, a symbol or a value that contains itself.
- An exception of the delegate is not a JavaScript error, as for the other .NET functions: throw a [JsException](cref:Meziantou.Framework.JavaScriptEngine.JsException) to throw an error to the script. See [Handling errors](../04-RunningCode/04-HandlingErrors.md).
- Creating a function whose delegate uses an unsupported type throws a `NotSupportedException` at once. The classes marked with `[JsExport]` are supported.
- For more arguments, create the function with a [JsNativeFunction](cref:Meziantou.Framework.JavaScriptEngine.JsNativeFunction), and convert each argument with `ToDotNet<T>`. See [Functions](04-Functions.md).

A delegate that returns a `Task` or a `Task<T>`, such as an `async` lambda, creates a function that returns a promise:

<!-- ref:../../../tests/Meziantou.Framework.JavaScriptEngine.Tests/JsEngineEmbeddingTests.cs;region=JavaScriptEngine_TypedAsyncFunctions;format=md-fenced-code-block;dedent=true -->
```csharp
using var engine = new JsEngine();
var realm = engine.CreateRealm();
using (engine.Enter())
{
    // The function returns a promise of the result of the task
    realm.GlobalObject.SetProperty("getPrice", realm.CreateFunction("getPrice", async (string product, int quantity) =>
    {
        await Task.Delay(1);
        if (product is not "pen")
            throw new JsException("Unknown product: " + product);

        return 1.5m * quantity;
    }));
}

var promise = realm.Execute("""
    (async () => {
      const price = await getPrice('pen', 2);
      try { await getPrice('sword', 1); } catch (e) { return `${price}, ${e.message}`; }
    })()
    """);
Assert.Equal("3, Unknown product: sword", (await engine.RunUntilSettledAsync(promise)).AsString());
```
<!-- endref -->

- The promise settles while the host runs the jobs of the engine, and an exception of the task rejects it. See [Async code and promises](../06-AsyncAndPromises.md#await-a-net-task-from-a-script).
- After its first `await`, the delegate can run on another thread, so it must not use the engine or its objects.
- For a `ValueTask`, return `AsTask()`.
