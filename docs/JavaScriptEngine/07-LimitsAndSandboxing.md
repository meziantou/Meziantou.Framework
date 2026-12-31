---
title: Limits and sandboxing
description: Bound the time, the work, the memory and the recursion of the scripts, cancel them, forbid eval, and decide what untrusted code can reach.
---

## Limit the execution of the scripts

[JsEngineOptions](cref:Meziantou.Framework.JavaScriptEngine.JsEngineOptions) sets the limits of each entry into JavaScript: a script run by [Execute](cref:Meziantou.Framework.JavaScriptEngine.JsRealm.Execute), a [Call](cref:Meziantou.Framework.JavaScriptEngine.JsEngine.Call) or a [Construct](cref:Meziantou.Framework.JavaScriptEngine.JsEngine.Construct) from .NET, a job run by [RunJobs](cref:Meziantou.Framework.JavaScriptEngine.JsEngine.RunJobs). A script that exceeds a limit is stopped with a [JsTerminationException](cref:Meziantou.Framework.JavaScriptEngine.JsTerminationException):

<!-- ref:../../tests/Meziantou.Framework.JavaScriptEngine.Tests/JsEngineTests.cs;region=JavaScriptEngine_Limits;format=md-fenced-code-block;dedent=true -->
```csharp
using var engine = new JsEngine(new JsEngineOptions
{
    Timeout = TimeSpan.FromSeconds(2),
    MaxStatements = 1_000_000,
    MemoryLimit = 64 * 1024 * 1024,
    RecursionLimit = 500,
    RegExpTimeout = TimeSpan.FromMilliseconds(100),
});
var realm = engine.CreateRealm();

// A limit stops the script: the script cannot catch the termination, and its finally blocks do not run
var exception = Assert.Throws<JsTerminationException>(() => realm.Execute("try { for (;;) {} } finally { globalThis.cleanedUp = true; }"));
Assert.Equal(JsTerminationReason.StatementLimit, exception.Reason);
Assert.Equal("undefined", realm.Execute("typeof cleanedUp").AsString());

// Each entry into JavaScript gets the full limits again
Assert.Equal(4, realm.Execute("2 + 2").AsNumber());

// A too deep recursion is a RangeError, which the scripts can catch
Assert.Equal("RangeError", realm.Execute("function f() { return 1 + f(); } try { f(); } catch (e) { e.name }").AsString());
```
<!-- endref -->

| Option | Limits | When exceeded |
| --- | --- | --- |
| `Timeout` | The duration of an entry. | [JsTerminationException](cref:Meziantou.Framework.JavaScriptEngine.JsTerminationException), [Reason](cref:Meziantou.Framework.JavaScriptEngine.JsTerminationException.Reason) is `Timeout` |
| [MaxStatements](cref:Meziantou.Framework.JavaScriptEngine.JsEngineOptions.MaxStatements) | The work of an entry: the engine counts the iterations of the loops and the calls. | [JsTerminationException](cref:Meziantou.Framework.JavaScriptEngine.JsTerminationException), [Reason](cref:Meziantou.Framework.JavaScriptEngine.JsTerminationException.Reason) is [StatementLimit](cref:Meziantou.Framework.JavaScriptEngine.JsTerminationReason.StatementLimit) |
| `MemoryLimit` | The bytes allocated by the thread during an entry (`GC.GetAllocatedBytesForCurrentThread`). | [JsTerminationException](cref:Meziantou.Framework.JavaScriptEngine.JsTerminationException), [Reason](cref:Meziantou.Framework.JavaScriptEngine.JsTerminationException.Reason) is `MemoryLimit` |
| [RegExpTimeout](cref:Meziantou.Framework.JavaScriptEngine.JsEngineOptions.RegExpTimeout) | The duration of one regular expression match. | [JsTerminationException](cref:Meziantou.Framework.JavaScriptEngine.JsTerminationException), [Reason](cref:Meziantou.Framework.JavaScriptEngine.JsTerminationException.Reason) is `Timeout` |
| [RecursionLimit](cref:Meziantou.Framework.JavaScriptEngine.JsEngineOptions.RecursionLimit) | The depth of the calls, 10,000 by default. Reading, writing or testing a property through a prototype whose internal methods are exotic (an array, a proxy...) counts as a call; the ordinary prototypes do not. | A `RangeError`, which the script can catch |
| [MaxBigIntBitLength](cref:Meziantou.Framework.JavaScriptEngine.JsEngineOptions.MaxBigIntBitLength) | The size of a BigInt value, 2^30 bits (the limit of V8) by default and at most. | A `RangeError`, which the script can catch |

- The limits are off by default, except [RecursionLimit](cref:Meziantou.Framework.JavaScriptEngine.JsEngineOptions.RecursionLimit) and [MaxBigIntBitLength](cref:Meziantou.Framework.JavaScriptEngine.JsEngineOptions.MaxBigIntBitLength).
- A [JsTerminationException](cref:Meziantou.Framework.JavaScriptEngine.JsTerminationException) cannot be caught by JavaScript code: neither the `catch` nor the `finally` blocks of the script run. The realm can still run code afterwards, but the state that the stopped script left may be incomplete: discard the realm when the script is not trusted. The generators, async functions and modules that it stopped are completed: the promises of the async functions and of the modules are rejected with an error such as `Error: The execution was terminated: The script exceeded its time limit`.
- `MemoryLimit` counts what the thread allocates, not the memory that the script keeps: a script that allocates and drops many objects reaches it too, and so does the allocation of your .NET functions. A .NET function that allocates a large buffer whose size the script chooses calls [EnsureCanAllocate](cref:Meziantou.Framework.JavaScriptEngine.JsEngine.EnsureCanAllocate) first: it stops the script before the allocation when the limit does not allow it. To report an error that the script can handle instead, call [CanAllocate](cref:Meziantou.Framework.JavaScriptEngine.JsEngine.CanAllocate). The engine checks it before it creates a large string or array, and before the storage of a large object, `Map` or `Set` grows, and the regular expressions check it before they grow their backtracking stack. A substring of at least 256 characters (`slice`, `substring`, `trim`...) shares the characters of the original string when it holds at least half of them, so a tokenizer that removes the start of a long string at each step does not copy the rest each time. An operation that needs the whole substring as a .NET string, such as `toUpperCase` or reading the value from .NET, copies it then.
- The regular expressions use a backtracking matcher: some patterns, such as `/^(a+)+$/`, take an exponential time on some strings. The matcher checks the limits and the cancellation while it backtracks and while it scans the string for the position where a match can start, so `Timeout`, [RegExpTimeout](cref:Meziantou.Framework.JavaScriptEngine.JsEngineOptions.RegExpTimeout) and the [CancellationToken](cref:Meziantou.Framework.JavaScriptEngine.JsEngineOptions.CancellationToken) stop a long match, even one that never backtracks. The compilation of the pattern checks `Timeout`, `MemoryLimit` and the cancellation, not `RegExpTimeout`.
- A BigInt has at most [MaxBigIntBitLength](cref:Meziantou.Framework.JavaScriptEngine.JsEngineOptions.MaxBigIntBitLength) bits, 2^30 by default as in V8: a larger result is a `RangeError`, thrown before the result is computed (`**`, `*`, `<<`, `+`, `-`, `BigInt.asUintN`, and the conversion of a string, such as `BigInt("123...")`). The powers of `0n`, `1n` and `-1n` are exact whatever the exponent. A large value takes seconds to compute: `6n ** 30n ** 5n` has 63 million bits, within the default limit. Set a lower limit, such as the 2^20 bits of SpiderMonkey, to bound the work of every BigInt operation to a few milliseconds instead of relying on `Timeout` to stop it. The BigInt literals of the source code are not limited: the size of the source bounds them.
- The operations on large BigInt values check the limits too. The multiplications, the divisions, the remainders, the exponentiations and the conversions from and to strings are split into parts of about 100 ms, and the limits are checked between the parts. The smaller multiplications and exponentiations count their work too, so an expression that repeats them stops as well. The other operations take a time proportional to the size of the values. A large multiplication or division allocates temporary values, which count toward `MemoryLimit`. On .NET 11, splitting an operation makes it up to 50% slower, so when no `Timeout`, `MemoryLimit` or cancellation token applies, the engine computes it at once with `BigInteger`. On .NET 10, only the parsing is faster at once: there, the split multiplications, powers and decimal conversions to strings are as fast as `BigInteger` or faster.
- A call with a list of arguments (`f.apply(thisArg, list)`, `Reflect.apply`, `Reflect.construct`) takes at most 500,000 arguments, the limit of SpiderMonkey: a longer list, such as `Math.max.apply(null, { length: 1e7 })`, is a `RangeError`, thrown before its elements are read. The same limit applies to the captures that a custom `exec` method returns to `replace` with a replacer function. V8 and JavaScriptCore throw a `RangeError` for fewer arguments.
- The calls of JavaScript functions by JavaScript code do not use the .NET stack, including the ones through `call`, `apply`, `Reflect.apply` and a bound function: [RecursionLimit](cref:Meziantou.Framework.JavaScriptEngine.JsEngineOptions.RecursionLimit) bounds their depth. The other calls are nested .NET calls: the callback of a built-in (`array.map(f)`, `sort`, `replace`, `JSON.stringify`), a getter, a setter, `toString`, a generator, an async function, a proxy, a .NET function that calls the script, and `super()` once the constructor is compiled. A recursion through them throws the same `RangeError` before the stack of the thread overflows, often long before [RecursionLimit](cref:Meziantou.Framework.JavaScriptEngine.JsEngineOptions.RecursionLimit).
- A nested call takes 1 to 3 KB of stack: a recursion through `array.map` or a getter reaches about 1,000 levels on a thread with a stack of 1.5 MB, and about 300 with 500 KB. To run scripts that need more, such as a recursive visitor of a deep tree, run the engine on a thread created with a larger stack (`new Thread(start, maxStackSize)`).
- The nesting of the source code (blocks, expressions, patterns, the classes of an `extends` clause...) has its own limit, 1,500 levels, or fewer on a small stack. Code nested deeper is a `SyntaxError`, or a `RangeError` for the script that compiles it with `eval` or `new Function`.
- The length of a chain of imports or re-exports does not use the stack either. The module that a deferred namespace (`import defer`) evaluates when it is read runs in a nested call, which counts in the `RecursionLimit`.

### When the limits are checked

The running script counts its loop iterations, its calls and the work of its built-ins, and checks the limits every 1,024 iterations or calls and every 65,536 units of work. This is not often enough when each call is slow: 1,024 calls of a function that takes 10 ms last 10 seconds. The engine therefore checks the limits at other moments too:

- When `Timeout` elapses or when the execution is canceled, a timer and the cancellation token request a check, and the script stops at its next loop iteration or call. The timer is created by the first entry that has a `Timeout`, and the next entries share it. [Dispose](cref:Meziantou.Framework.JavaScriptEngine.JsEngine.Dispose) releases it. On the browser (WebAssembly), the script runs on the only thread, where no timer can fire: only the counters check the limits.
- When a built-in or one of your .NET functions returns, `MemoryLimit` is checked. The built-ins check it before their large allocations, so a script exceeds the limit by a few small allocations, or by the allocations of one of your functions.

`MaxStatements` does not depend on the time: a script stops at the same statement each time it runs. `Timeout` measures the elapsed time of the machine, not the time of the [TimeProvider](cref:Meziantou.Framework.JavaScriptEngine.JsEngineOptions.TimeProvider).

The operations whose duration depends on the size of a value count their work, so they check the limits while they run: searching, filling, reversing, sorting or encoding a typed array; comparing a long string, changing its case, escaping it or converting it to a number; reading a very long identifier, literal or comment of a source; segmenting a text with `Intl.Segmenter`; reading a long locale or a long `Temporal` string; listing or copying the properties of a large object (`Object.keys`, `{ ...o }`, `for...in`); walking a long chain of prototypes; looking up a name through nested scopes (`eval` in functions created by `eval`, `with`, deeply nested blocks); initializing the private members of a class that has many of them; copying the message of an error that crosses the boundary of a `ShadowRealm`; formatting a long list with `Intl.ListFormat`; the arithmetic of the large BigInt values... A few operations cannot stop in the middle: a single copy, fill or hash of memory, and the normalization of millions of consecutive combining marks. Set `MemoryLimit` too: it bounds the size of the values that these operations read.

A string has at most 536,870,888 characters (2^29 - 24, as in V8): a longer one is a `RangeError`.

### What the limits cover

An entry includes everything the engine does for it, not only the JavaScript code:

- The parsing and the compilation of the source of [Execute](cref:Meziantou.Framework.JavaScriptEngine.JsRealm.Execute), [Evaluate](cref:Meziantou.Framework.JavaScriptEngine.JsRealm.Evaluate), [ParseModule](cref:Meziantou.Framework.JavaScriptEngine.JsRealm.ParseModule), [CreateJsonModule](cref:Meziantou.Framework.JavaScriptEngine.JsRealm.CreateJsonModule), `eval` and `new Function`: the parser and the compiler check the limits periodically, so a huge source is stopped by `Timeout`, `MemoryLimit` or the cancellation like a long loop. [JsPreparedScript.Parse](cref:Meziantou.Framework.JavaScriptEngine.JsPreparedScript.Parse) runs outside any entry: parse it in an execution scope (below) to bound it. Bound the length of the source yourself when you do not want to parse a huge one at all.
- The conversions to .NET values with [ToDotNet](cref:Meziantou.Framework.JavaScriptEngine.JsEngine.ToDotNet), and the arguments of the typed functions: each element counts, so a sparse array or a huge object is stopped by `Timeout` or `MemoryLimit`.
- The built-ins called by .NET: `engine.Call(repeat, "abcd", 1 << 26)` is stopped by `MemoryLimit` as `'abcd'.repeat(1 << 26)` is in a script.
- The long operations of the built-ins (sorting a large array or an array of long strings, searching in a long string, normalizing or splitting it, joining, searching, reversing or splicing a large array, skipping its holes, parsing a long JSON text, compiling the pattern of `new RegExp`, reading the list of arguments of `apply`...), which check the limits while they run.
- `Atomics.wait`: a blocking wait is bounded by the time left to the entry, and stops when the execution is canceled. Set [CanBlock](cref:Meziantou.Framework.JavaScriptEngine.JsEngineOptions.CanBlock) to `false` to forbid the blocking waits: `Atomics.wait` then throws a `TypeError`, as on the main thread of a browser. When the engine itself runs on the browser (WebAssembly), it never blocks, whatever the value.

The straight-line code between two loops or calls is not counted by `MaxStatements`: it is bounded by the length of the source, whose parsing is checked.

### Nested calls

A .NET function called by a script, which calls JavaScript again (`engine.Call`), is part of the same entry: the limits are not restarted. When the nested call is terminated, the termination stays until the outermost entry returns: a .NET function that catches the [JsTerminationException](cref:Meziantou.Framework.JavaScriptEngine.JsTerminationException) cannot let the script continue, the engine throws it again when the function returns, and at the next call into JavaScript.

### Jobs

[RunJobs](cref:Meziantou.Framework.JavaScriptEngine.JsEngine.RunJobs) runs each job in its own entry: the limits apply to each job, not to the whole drain. Promise jobs that keep enqueuing jobs (`function f() { Promise.resolve().then(f); }`) keep [RunJobs](cref:Meziantou.Framework.JavaScriptEngine.JsEngine.RunJobs) running forever. Run the jobs in an execution scope to bound the drain as a whole. Once the execution is canceled, [RunJobs](cref:Meziantou.Framework.JavaScriptEngine.JsEngine.RunJobs) throws before it runs the next job, which stays in the queue.

[RunJobsUntil](cref:Meziantou.Framework.JavaScriptEngine.JsEngine.RunJobsUntil) keeps the jobs separate entries, and calls a function before each of them: when it returns true, the next jobs stay in the queue, and the method returns false. An event loop uses it to stop between two jobs, and to run the remaining ones later.

## Limit a request

[EnterExecutionScope](cref:Meziantou.Framework.JavaScriptEngine.JsEngine.EnterExecutionScope) makes the calls made until the scope is disposed one entry into JavaScript. The [JsExecutionLimits](cref:Meziantou.Framework.JavaScriptEngine.JsExecutionLimits) of the scope apply to them as a whole, in addition to the limits of the options, which apply to the scope as a whole too. It gives a request its own cancellation token and budget without changing the options of a shared engine, and bounds a script together with the jobs it enqueues:

<!-- ref:../../tests/Meziantou.Framework.JavaScriptEngine.Tests/JsEngineTests.cs;region=JavaScriptEngine_ExecutionScope;format=md-fenced-code-block;dedent=true -->
```csharp
// One engine serves several requests: its options apply to every entry
using var engine = new JsEngine(new JsEngineOptions { MaxStatements = 1_000_000 });
var realm = engine.CreateRealm();

// A request gets its own token and budget, shared by the script and by the jobs it enqueues
using var requestAborted = new CancellationTokenSource();
var exception = Assert.Throws<JsTerminationException>(() =>
{
    using var scope = engine.EnterExecutionScope(new JsExecutionLimits
    {
        CancellationToken = requestAborted.Token,
        Timeout = TimeSpan.FromSeconds(5),
        MaxStatements = 10_000,
    });

    realm.Execute("function tick() { Promise.resolve().then(tick); } tick();");
    engine.RunJobs(); // the jobs keep enqueuing jobs: the limits of the scope stop the drain
});
Assert.Equal(JsTerminationReason.StatementLimit, exception.Reason);

// The next request starts with a new budget
Assert.Equal(2, realm.Execute("1 + 1").AsNumber());
```
<!-- endref -->

- A scope whose token is already canceled does not start: [EnterExecutionScope](cref:Meziantou.Framework.JavaScriptEngine.JsEngine.EnterExecutionScope) throws a [JsTerminationException](cref:Meziantou.Framework.JavaScriptEngine.JsTerminationException).
- The token of the scope can be canceled from any thread. The engine and the .NET functions that call `engine.CheckInterrupt()` check it with the limits.
- The scopes nest: an inner scope adds its limits until it is disposed. Dispose them in the reverse order, on the thread that entered them.
- [StatementCount](cref:Meziantou.Framework.JavaScriptEngine.JsExecutionScope.StatementCount) and [AllocatedBytes](cref:Meziantou.Framework.JavaScriptEngine.JsExecutionScope.AllocatedBytes) tell what the scope used, counted as its limits count it, also after it ends. A scope that a limit stopped cannot run other code: to give several scripts a common budget, and let the others run when one is stopped, run each in its own scope and subtract what it used.
- A scope also makes the engine the engine of the thread, as [Enter](cref:Meziantou.Framework.JavaScriptEngine.JsEngine.Enter) does.
- A scope belongs to one thread: do not `await` in it (see [Threads](03-EnginesAndRealms.md#threads)).

### Limit asynchronous work

[RunUntilSettledAsync](cref:Meziantou.Framework.JavaScriptEngine.JsEngine.RunUntilSettledAsync) runs the jobs on several threads, and waits between them. Give it a [JsExecutionLimits](cref:Meziantou.Framework.JavaScriptEngine.JsExecutionLimits) to bound the whole operation:

<!-- ref:../../tests/Meziantou.Framework.JavaScriptEngine.Tests/JsEngineEmbeddingTests.cs;region=JavaScriptEngine_AsyncLimits;format=md-fenced-code-block;dedent=true -->
```csharp
using var engine = new JsEngine();
var realm = engine.CreateRealm();
using (engine.Enter())
{
    realm.GlobalObject.SetProperty("delay", realm.CreateFunction("delay", 1, (_, arguments) =>
        realm.CreatePromise(Task.Delay(TimeSpan.FromMilliseconds(engine.ToNumber(arguments[0]))))));
}

// The jobs keep enqueuing jobs, each one after a .NET task: the limits apply to all of them, on any thread
var promise = realm.Execute("(async () => { for (;;) await delay(1); })()");
var limits = new JsExecutionLimits { MaxStatements = 20, Timeout = TimeSpan.FromMinutes(1) };
var exception = await Assert.ThrowsAsync<JsTerminationException>(() => engine.RunUntilSettledAsync(promise, limits));
Assert.Equal(JsTerminationReason.StatementLimit, exception.Reason);

// The timeout includes the waits
promise = realm.Execute("new Promise(() => {})");
limits = new JsExecutionLimits { Timeout = TimeSpan.FromMilliseconds(50) };
exception = await Assert.ThrowsAsync<JsTerminationException>(() => engine.RunUntilSettledAsync(promise, limits));
Assert.Equal(JsTerminationReason.Timeout, exception.Reason);
```
<!-- endref -->

- `Timeout` includes the waits for the .NET tasks and for the timers.
- `MemoryLimit` and [MaxStatements](cref:Meziantou.Framework.JavaScriptEngine.JsExecutionLimits.MaxStatements) count the jobs that the operation runs, on every thread. They do not count the code that you run yourself between the jobs.
- The limits of the options still apply to each job.
- The exception is a [JsTerminationException](cref:Meziantou.Framework.JavaScriptEngine.JsTerminationException), also when the token of the limits is canceled. The overload that takes a `CancellationToken` throws an `OperationCanceledException`.
- The promise stays pending when the operation stops during a wait: another call can wait for it.

## Change the limits of an engine

The engine copies its options when it is created: an instance of [JsEngineOptions](cref:Meziantou.Framework.JavaScriptEngine.JsEngineOptions) can configure several engines, and changing it afterwards does not change them. `engine.Options` is the copy of the engine:

- The limits ([Timeout](cref:Meziantou.Framework.JavaScriptEngine.JsEngineOptions.Timeout), [MaxStatements](cref:Meziantou.Framework.JavaScriptEngine.JsEngineOptions.MaxStatements), [MemoryLimit](cref:Meziantou.Framework.JavaScriptEngine.JsEngineOptions.MemoryLimit), [RecursionLimit](cref:Meziantou.Framework.JavaScriptEngine.JsEngineOptions.RecursionLimit), [RegExpTimeout](cref:Meziantou.Framework.JavaScriptEngine.JsEngineOptions.RegExpTimeout), [MaxBigIntBitLength](cref:Meziantou.Framework.JavaScriptEngine.JsEngineOptions.MaxBigIntBitLength) and [CancellationToken](cref:Meziantou.Framework.JavaScriptEngine.JsEngineOptions.CancellationToken)) can be changed on `engine.Options`, between two entries or from a .NET function: the change applies from the next check of the limits. When an entry starts without a `Timeout` and a .NET function sets one while the entry runs, the time is counted from that check, not from the start of the entry.
- [CanBlock](cref:Meziantou.Framework.JavaScriptEngine.JsEngineOptions.CanBlock) can be changed on `engine.Options` too: it applies to the next `Atomics.wait`.
- The [Debugger](cref:Meziantou.Framework.JavaScriptEngine.JsEngineOptions.Debugger) can be changed on `engine.Options` too: the code compiled afterwards uses the new debugger (see [Debugging](04-RunningCode/05-Debugging.md)).
- The other options ([Host](cref:Meziantou.Framework.JavaScriptEngine.JsEngineOptions.Host), [ModuleLoader](cref:Meziantou.Framework.JavaScriptEngine.JsEngineOptions.ModuleLoader), [TimeProvider](cref:Meziantou.Framework.JavaScriptEngine.JsEngineOptions.TimeProvider), [Random](cref:Meziantou.Framework.JavaScriptEngine.JsEngineOptions.Random), [TimeZone](cref:Meziantou.Framework.JavaScriptEngine.JsEngineOptions.TimeZone), [DefaultLocale](cref:Meziantou.Framework.JavaScriptEngine.JsEngineOptions.DefaultLocale)...) configure the engine for its whole life: setting them on `engine.Options` throws an `InvalidOperationException`.

## Cancel a script

The [CancellationToken](cref:Meziantou.Framework.JavaScriptEngine.JsEngineOptions.CancellationToken) of the options stops the running script when it is canceled, from any thread, for instance when the user cancels the operation or the request ends. A .NET function that works for a long time calls `engine.CheckInterrupt()` to check the limits and the cancellation while it runs:

<!-- ref:../../tests/Meziantou.Framework.JavaScriptEngine.Tests/JsEngineTests.cs;region=JavaScriptEngine_Cancellation;format=md-fenced-code-block;dedent=true -->
```csharp
using var cancellation = new CancellationTokenSource();
using var engine = new JsEngine(new JsEngineOptions { CancellationToken = cancellation.Token });
var realm = engine.CreateRealm();
using (engine.Enter())
{
    realm.GlobalObject.SetProperty("processItem", realm.CreateFunction("processItem", 1, (_, arguments) =>
    {
        if (engine.ToNumber(arguments[0]) >= 3)
        {
            cancellation.Cancel(); // e.g. the user clicked Cancel, from another thread
        }

        // A .NET function that works for a long time checks the limits and the cancellation itself
        engine.CheckInterrupt();
        return JsValue.Undefined;
    }));
}

var exception = Assert.Throws<JsTerminationException>(() => realm.Execute("for (let i = 0; ; i++) processItem(i);"));
Assert.Equal(JsTerminationReason.Canceled, exception.Reason);
```
<!-- endref -->

The engine checks the token periodically while JavaScript code runs. Once it is canceled, the engine stops every script at its next check and does not start new entries: set a new token in `engine.Options` before the next work, or create a new engine. To cancel one request of an engine that serves several of them, give the request its own token with an execution scope ([Limit a request](#limit-a-request)).

## Forbid eval

`eval`, `new Function(...)`, the constructors of the generator and async functions and `ShadowRealm.prototype.evaluate` compile code given as a string. Set [AllowStringCompilation](cref:Meziantou.Framework.JavaScriptEngine.JsEngineOptions.AllowStringCompilation) to false to forbid them all: they throw an `EvalError`.

To decide case by case, throw from [JsHost.EnsureCanCompileStrings](cref:Meziantou.Framework.JavaScriptEngine.JsHost.EnsureCanCompileStrings) instead:

<!-- ref:../../samples/Meziantou.Framework.JavaScriptEngine.Samples/NoStringCompilationHost.cs;region=JavaScriptEngine_NoStringCompilationHost;format=md-fenced-code-block;dedent=true -->
```csharp
/// <summary>Forbids <c>eval</c>, <c>new Function(...)</c> and the other ways to run code given as a string.</summary>
public sealed class NoStringCompilationHost : JsHost
{
    public override void EnsureCanCompileStrings(JsEngine engine, JsRealm realm, IReadOnlyList<string> parameterStrings, string bodyString, string codeString, JsCompilationType compilationType, IReadOnlyList<JsValue> parameterArgs, JsValue bodyArg)
    {
        throw realm.CreateException(JsErrorType.EvalError, "Code generation from strings is disabled");
    }
}
```
<!-- endref -->

<!-- ref:../../tests/Meziantou.Framework.JavaScriptEngine.Tests/JsEngineTests.cs;region=JavaScriptEngine_NoStringCompilation;format=md-fenced-code-block;dedent=true -->
```csharp
using var engine = new JsEngine(new JsEngineOptions { Host = new NoStringCompilationHost() });
var realm = engine.CreateRealm();

Assert.Equal("EvalError,EvalError", realm.Execute("""
    const errors = [];
    try { eval('1 + 1'); } catch (e) { errors.push(e.name); }
    try { new Function('return 1'); } catch (e) { errors.push(e.name); }
    errors.join()
    """).AsString());
```
<!-- endref -->

The method receives the code and how it is compiled ([JsCompilationType](cref:Meziantou.Framework.JavaScriptEngine.JsCompilationType)): it can also allow some of them, as a content security policy does.

## Run untrusted code

A realm has only the built-ins of ECMAScript. A script has no access to the files, the network, the environment variables, the processes or the .NET types: it reaches your application only through the objects and functions you add. The defaults of [JsEngineOptions](cref:Meziantou.Framework.JavaScriptEngine.JsEngineOptions) set no limit except the recursion: a script that never ends, or a catastrophic regular expression, runs until you stop it. For code you do not trust, set every limit:

<!-- ref:../../tests/Meziantou.Framework.JavaScriptEngine.Tests/JsEngineEmbeddingTests.cs;region=JavaScriptEngine_UntrustedCode;format=md-fenced-code-block;dedent=true -->
```csharp
// The limits of the options apply to each entry (a script, a call, a job): the token stops the whole work
using var cancellation = new CancellationTokenSource();
using var engine = new JsEngine(new JsEngineOptions
{
    Timeout = TimeSpan.FromSeconds(5),
    MaxStatements = 10_000_000,
    MemoryLimit = 64 * 1024 * 1024,
    RegExpTimeout = TimeSpan.FromMilliseconds(100),
    RecursionLimit = 1_000,
    MaxBigIntBitLength = 1 << 20,
    CancellationToken = cancellation.Token,
    AllowStringCompilation = false,
    CanBlock = false,
});
var realm = engine.CreateRealm();

// A catastrophic regular expression is stopped by RegExpTimeout
var exception = Assert.Throws<JsTerminationException>(() => realm.Execute("/^(a+)+$/.test('a'.repeat(40) + '!')"));
Assert.Equal(JsTerminationReason.Timeout, exception.Reason);

// Each job is short, but the chain of jobs never ends: only the budget of the whole work (the script and its jobs)
// stops it. The budget starts with the work, so the creation of the engine does not count.
cancellation.CancelAfter(TimeSpan.FromSeconds(1));
exception = Assert.Throws<JsTerminationException>(() =>
{
    realm.Execute("(function spin() { Promise.resolve().then(spin); })()");
    engine.RunJobs();
});
Assert.Equal(JsTerminationReason.Canceled, exception.Reason);
```
<!-- endref -->

The limits are cooperative, not an isolation of the process:

- The engine checks them while JavaScript code runs and while the built-ins work. Your .NET functions are not interrupted: call `engine.CheckInterrupt()` in the long ones, and bound the work they do for a script.
- They apply to each entry into JavaScript. [RunJobs](cref:Meziantou.Framework.JavaScriptEngine.JsEngine.RunJobs) runs each job as an entry, so a script that keeps enqueuing short jobs never exceeds them: bound the whole work with the cancellation token or with the limits of [RunUntilSettledAsync](cref:Meziantou.Framework.JavaScriptEngine.JsEngine.RunUntilSettledAsync), and bound the number of times your event loop runs the jobs.
- The memory limit counts the allocations of the thread; it does not protect the process from a script that keeps a lot of memory alive in the realm between two entries. Discard the realm, or the engine, once the work is done.
- A stack overflow or an out-of-memory condition of the process cannot be caught: to contain a script completely, run it in another process.

To run code you do not trust:

- Set [Timeout](cref:Meziantou.Framework.JavaScriptEngine.JsEngineOptions.Timeout), [MaxStatements](cref:Meziantou.Framework.JavaScriptEngine.JsEngineOptions.MaxStatements), [MemoryLimit](cref:Meziantou.Framework.JavaScriptEngine.JsEngineOptions.MemoryLimit) and [RegExpTimeout](cref:Meziantou.Framework.JavaScriptEngine.JsEngineOptions.RegExpTimeout), and a [CancellationToken](cref:Meziantou.Framework.JavaScriptEngine.JsEngineOptions.CancellationToken) tied to the request.
- Lower [MaxBigIntBitLength](cref:Meziantou.Framework.JavaScriptEngine.JsEngineOptions.MaxBigIntBitLength) (2^20 bits, the limit of SpiderMonkey, is enough for most scripts), so that one BigInt operation cannot run for seconds.
- Set [AllowStringCompilation](cref:Meziantou.Framework.JavaScriptEngine.JsEngineOptions.AllowStringCompilation) to false, unless the scripts need `eval`.
- Set [CanBlock](cref:Meziantou.Framework.JavaScriptEngine.JsEngineOptions.CanBlock) to false, so that `Atomics.wait` cannot hold a thread of your application until `Timeout`.
- Bound the length of the source before you run it. The parser checks the limits, but your application already holds the whole text.
- Read the strings that a script returns with `engine.ToDotNet<string>(value)`, not with [AsString](cref:Meziantou.Framework.JavaScriptEngine.JsValue.AsString). A concatenation shares the characters of its operands until they are read: a script can build a string of 500 million characters within a small `MemoryLimit`. [ToDotNet](cref:Meziantou.Framework.JavaScriptEngine.JsEngine.ToDotNet) checks the limits before it copies the characters, while [AsString](cref:Meziantou.Framework.JavaScriptEngine.JsValue.AsString) runs outside any entry and allocates them all. To bound the script and the conversion together, run both in an execution scope.
- In a [module loader](cref:Meziantou.Framework.JavaScriptEngine.JsModuleLoader), treat the specifiers as untrusted input: accept only the modules you expect, and bound their number and their size. Without a loader, every import fails.
- Set [EnableCompilation](cref:Meziantou.Framework.JavaScriptEngine.JsEngineOptions.EnableCompilation) to false if you do not want the engine to generate .NET code from the scripts. The scripts are then only interpreted, which is slower.
- Expose the smallest API you can, and validate every argument of your .NET functions as you would validate the input of a web API.
- Do not disclose the messages of your exceptions. The .NET exceptions that stop a script go to your code, and the scripts only see a generic error in the promises that these exceptions reject: keep [ExposeExceptionDetails](cref:Meziantou.Framework.JavaScriptEngine.JsEngineOptions.ExposeExceptionDetails) to `false`, its default. The messages that you give to the scripts yourself are not filtered: the ones of [CreateException](cref:Meziantou.Framework.JavaScriptEngine.JsRealm.CreateException), of [JsException](cref:Meziantou.Framework.JavaScriptEngine.JsException), and of the exceptions of a task converted to a promise (see [Async code and promises](06-AsyncAndPromises.md)).
- Give each user or tenant its own realm, or its own engine, so that a script cannot see or change what another one left in the global object or the built-ins.
- Removing a global property, such as `eval`, does not remove the feature: the scripts can reach the constructors through the prototypes (`(function () {}).constructor`). Use the host methods instead, as above.
- Catch [JsTerminationException](cref:Meziantou.Framework.JavaScriptEngine.JsTerminationException) and [JsException](cref:Meziantou.Framework.JavaScriptEngine.JsException) around the calls into JavaScript, and let the other exceptions, which come from your .NET code, go to your error handling.
