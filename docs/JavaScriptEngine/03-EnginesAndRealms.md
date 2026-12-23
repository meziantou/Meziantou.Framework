---
title: Engines and realms
description: What an engine and a realm are, when to create several, and how to use them from .NET and from several threads.
---

## Engines and realms

The API has two levels:

- A [JsEngine](cref:Meziantou.Framework.JavaScriptEngine.JsEngine) is an *agent* of the specification: it runs code on one thread at a time, owns the job queue of the promises and applies the limits of its [JsEngineOptions](cref:Meziantou.Framework.JavaScriptEngine.JsEngineOptions). It is disposable.
- A [JsRealm](cref:Meziantou.Framework.JavaScriptEngine.JsRealm) is a global environment created by `engine.CreateRealm()`: a global object (`realm.GlobalObject`) and its own copy of the built-ins. The scripts of a realm share their global variables.

Create a realm for each independent context, such as each document or each user script, and an engine for each thread that runs code. The realms of an engine are isolated from each other, but can exchange objects:

<!-- ref:../../tests/Meziantou.Framework.JavaScriptEngine.Tests/JsEngineTests.cs;region=JavaScriptEngine_Realms;format=md-fenced-code-block;dedent=true -->
```csharp
using var engine = new JsEngine();
var first = engine.CreateRealm();
var second = engine.CreateRealm();

// Each realm has its own global object and its own built-ins
first.Execute("globalThis.owner = 'first'; Array.prototype.last = function () { return this.at(-1); };");
Assert.Equal("undefined", second.Execute("typeof owner").AsString());
Assert.Equal("undefined", second.Execute("typeof [].last").AsString());

// The objects of a realm can be given to the other realms of the same engine
using (engine.Enter())
{
    second.GlobalObject.SetProperty("firstGlobal", first.GlobalObject);
}

Assert.Equal("first", second.Execute("firstGlobal.owner").AsString());
Assert.False(second.Execute("firstGlobal.Array === Array").AsBoolean());
```
<!-- endref -->

- A change to the built-ins of a realm, such as a new method on `Array.prototype`, is not visible from the other realms.
- An object given to another realm keeps its own built-ins: `firstGlobal.Array` is not the `Array` of the second realm, so `instanceof Array` is false for its arrays (`Array.isArray` is true).
- `engine.Realms` lists the realms created by [CreateRealm](cref:Meziantou.Framework.JavaScriptEngine.JsEngine.CreateRealm).

The scripts can also create realms themselves with `ShadowRealm`.

## The scope of an engine

The methods of the objects ([GetProperty](cref:Meziantou.Framework.JavaScriptEngine.JsObject.GetProperty), [SetProperty](cref:Meziantou.Framework.JavaScriptEngine.JsObject.SetProperty), [DefineProperty](cref:Meziantou.Framework.JavaScriptEngine.JsObject.DefineProperty)...) and the factories of the realm ([CreateObject](cref:Meziantou.Framework.JavaScriptEngine.JsRealm.CreateObject), [CreateFunction](cref:Meziantou.Framework.JavaScriptEngine.JsRealm.CreateFunction)...) are used inside a scope of the engine, opened by `engine.Enter()` and closed by disposing it. [JsRealm.Execute](cref:Meziantou.Framework.JavaScriptEngine.JsRealm.Execute), [JsEngine.Call](cref:Meziantou.Framework.JavaScriptEngine.JsEngine.Call) and [JsEngine.Construct](cref:Meziantou.Framework.JavaScriptEngine.JsEngine.Construct) enter the engine themselves:

<!-- ref:../../tests/Meziantou.Framework.JavaScriptEngine.Tests/JsEngineTests.cs;region=JavaScriptEngine_EnterScope;format=md-fenced-code-block;dedent=true -->
```csharp
using var engine = new JsEngine();
var realm = engine.CreateRealm();

// Execute, Call and Construct enter the engine themselves
var point = realm.Execute("({ x: 1, y: 2 })").AsObject();

// The members of the objects are used inside a scope of the engine
using (engine.Enter())
{
    point.SetProperty("z", 3);
    Assert.Equal(2, point.GetProperty("y").AsNumber());
    realm.GlobalObject.SetProperty("point", point);
}

Assert.Equal("1,2,3", realm.Execute("Object.values(point).join()").AsString());
```
<!-- endref -->

A .NET function called by a script already runs inside the scope: it does not need to enter the engine again.

Without a scope, the members of the objects throw an `InvalidOperationException`, even when they would not run code of the script: reading a data property needs a scope as reading a getter does. The scopes can be nested, and a callback can enter the engine again.

## The current realm

`engine.CurrentRealm` is the realm of the running code. A function created by `realm.CreateFunction` runs in its own realm: the objects that the built-ins create while it runs belong to that realm. [RunInRealm](cref:Meziantou.Framework.JavaScriptEngine.JsEngine.RunInRealm) runs a delegate with another realm as the current realm.

## Random numbers

`Math.random()` draws its values from [Random](cref:Meziantou.Framework.JavaScriptEngine.JsEngineOptions.Random), `Random.Shared` by default. Give the engine a seeded generator to get the same values on every run, for instance in tests:

<!-- ref:../../tests/Meziantou.Framework.JavaScriptEngine.Tests/Builtins/MathBuiltinsTests.cs;region=JavaScriptEngine_SeededRandom;format=md-fenced-code-block;dedent=true -->
```csharp
// Two engines with generators of the same seed return the same values
using var engine = new JsEngine(new JsEngineOptions { Random = new Random(42) });
var first = engine.CreateRealm().Execute("[Math.random(), Math.random()].join()").AsString();

using var otherEngine = new JsEngine(new JsEngineOptions { Random = new Random(42) });
var second = otherEngine.CreateRealm().Execute("[Math.random(), Math.random()].join()").AsString();

Assert.Equal(first, second);
```
<!-- endref -->

- The realms of an engine share its generator, unless a realm has its own: [JsRealm.Random](cref:Meziantou.Framework.JavaScriptEngine.JsRealm.Random) overrides it for the `Math.random` of that realm, whatever the realm that calls it. The realm of a `ShadowRealm` gets the generator of the realm that creates it.
- The engine calls a generator under a lock on the instance (`Random.Shared` is thread-safe already), so the engines of several threads can share one generator. Its values are then drawn in the order the threads call it.
- The generator is set for the whole life of the engine: setting it on `engine.Options` throws an `InvalidOperationException`.

## Threads

An engine is used by one thread at a time, and its objects belong to it. To run scripts in parallel, create one engine per thread. A script compiled once with [JsPreparedScript](cref:Meziantou.Framework.JavaScriptEngine.JsPreparedScript) can run in all of them: see [Reuse a compiled script](04-RunningCode/02-Scripts.md#reuse-a-compiled-script).

The thread that enters an engine owns it until it disposes its outermost scope. Another thread that enters the engine in the meantime, or calls [Execute](cref:Meziantou.Framework.JavaScriptEngine.JsRealm.Execute), [Call](cref:Meziantou.Framework.JavaScriptEngine.JsEngine.Call)..., gets an `InvalidOperationException`: the engine detects the mistake instead of corrupting its state. An engine can move to another thread between two entries, for instance after an `await`.

Dispose a scope on the thread that entered it. The code after an `await` can run on another thread, so do not `await` inside a scope of [Enter](cref:Meziantou.Framework.JavaScriptEngine.JsEngine.Enter) or [EnterExecutionScope](cref:Meziantou.Framework.JavaScriptEngine.JsEngine.EnterExecutionScope): close the scope before the `await`, and enter the engine again after it. An `await` whose continuation runs on the same thread, as on the UI thread of an application, is allowed.

- Disposing the scope on another thread throws an `InvalidOperationException`, and releases the engine: the thread that entered the scope can no longer use the objects of the engine without entering it again.
- When the first thread runs code in the engine at that moment, the engine cannot be given to another thread: every later use of the engine throws an `InvalidOperationException`. Create a new engine.
- To bound asynchronous work, give the limits to [RunUntilSettledAsync](cref:Meziantou.Framework.JavaScriptEngine.JsEngine.RunUntilSettledAsync) instead of opening an execution scope around the `await`: see [Limit asynchronous work](07-LimitsAndSandboxing.md#limit-asynchronous-work).

The objects of an engine cannot be given to another engine, even on the same thread:

- [Call](cref:Meziantou.Framework.JavaScriptEngine.JsEngine.Call), [Construct](cref:Meziantou.Framework.JavaScriptEngine.JsEngine.Construct), [RunInRealm](cref:Meziantou.Framework.JavaScriptEngine.JsEngine.RunInRealm), [CreateArray](cref:Meziantou.Framework.JavaScriptEngine.JsRealm.CreateArray), [CreateObject](cref:Meziantou.Framework.JavaScriptEngine.JsRealm.CreateObject) and the members of the objects throw an `InvalidOperationException` for a function, a realm or an object of another engine. A .NET function that returns an object of another engine to a script throws it too. The engine finds the owner of an object from its properties and its prototype chain: an object whose prototype is `null` and that has no named property is not detected.
- When a .NET function called by a script runs code in another engine and that code throws, the script gets an error of its own realm, with the same name and the same message: the error of the other engine would give it access to the global object of that engine. A .NET caller gets the original [JsException](cref:Meziantou.Framework.JavaScriptEngine.JsException) as the `InnerException`.
- The primitive values (numbers, strings, booleans, BigInts) can be given to any engine, and so can the symbols. A symbol of the registry (`Symbol.for`) belongs to the registry of one engine: the same key gives another symbol in another engine.
- The realms of one engine share their objects freely.

<!-- ref:../../tests/Meziantou.Framework.JavaScriptEngine.Tests/JsEngineEmbeddingTests.cs;region=JavaScriptEngine_TwoEngines;format=md-fenced-code-block;dedent=true -->
```csharp
using var engine = new JsEngine();
using var otherEngine = new JsEngine();
var realm = engine.CreateRealm();
var otherRealm = otherEngine.CreateRealm();
using (engine.Enter())
{
    realm.GlobalObject.SetProperty("runInOther", realm.CreateFunction("runInOther", (string code) => { otherRealm.Execute(code); }));
}

// The script gets an error of its own realm, with the name and the message of the error of the other engine
Assert.Equal("TypeError: Not a user|true", realm.Execute("""
    try { runInOther('throw new TypeError("Not a user")'); } catch (e) { `${e}|${e instanceof TypeError}` }
    """).AsString());
```
<!-- endref -->

Engines share memory through `SharedArrayBuffer`: see [Binary data](05-Interop/06-BinaryData.md).

## Lifetime

[JsEngine](cref:Meziantou.Framework.JavaScriptEngine.JsEngine) is disposable: dispose it when you no longer need it. Disposing the engine also drops its pending `Atomics.waitAsync` calls, whose promises are then never settled: the shared memory they wait on would otherwise keep the engine alive. The realms and the JavaScript objects are .NET objects, collected by the garbage collector once nothing references them.

A disposed engine runs no more code: `Execute`, `Call`, `RunJobs`, `ToDotNet` and the other methods that enter JavaScript throw an `ObjectDisposedException`, the posted work no longer runs, and the tasks of [ToTask](cref:Meziantou.Framework.JavaScriptEngine.JsEngine.ToTask) are canceled. You can still read the values that you got from it, such as the properties of an object in a scope of `engine.Enter()`. When a .NET function called by a script disposes the engine, the script goes on until it returns: use the cancellation token of the options to stop it. See [Limits and sandboxing](07-LimitsAndSandboxing.md).

`engine.Realms` keeps the realms alive as long as the engine lives. An application that creates a realm for each document or each user script on a long-lived engine calls [RemoveRealm](cref:Meziantou.Framework.JavaScriptEngine.JsEngine.RemoveRealm) when it no longer needs a realm, so that the memory of the realm is released once nothing references it. The functions and the objects of a removed realm still work: a function that another realm kept still runs in the removed realm. Removing a realm also clears the inline caches that the engine keeps for the prepared scripts and for the megamorphic property accesses, because their entries can reference the objects of the realm: the code of the other realms fills them again on its next runs.

The object that `WeakRef.prototype.deref` returned stays alive until the end of the current script or call from .NET, or, when it enqueued promise jobs, until [RunJobs](cref:Meziantou.Framework.JavaScriptEngine.JsEngine.RunJobs) has run them. An execution scope ([EnterExecutionScope](cref:Meziantou.Framework.JavaScriptEngine.JsEngine.EnterExecutionScope)) counts as one call: an application that keeps a scope open for a long time releases these objects by calling [RunJobs](cref:Meziantou.Framework.JavaScriptEngine.JsEngine.RunJobs).
