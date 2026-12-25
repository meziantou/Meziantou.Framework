---
title: Limits, interruption and compilation
description: Interrupt long-running code, limit the stack, the memories, the tables and the objects, and compile the functions to .NET code.
---

The running code calls [CheckInterrupt](cref:Meziantou.Framework.WasmEngine.WasmStoreOptions.CheckInterrupt) periodically. Throw from it to stop the code, for instance when a timeout elapses:

<!-- ref:../../tests/Meziantou.Framework.WasmEngine.Tests/WasmRuntimeTests.cs;region=WasmEngine_Interruption;format=md-fenced-code-block;dedent=true -->
```csharp
using var runtime = new WasmRuntime(new WasmRuntimeOptions
{
    InterruptionCheckInterval = TimeSpan.FromMilliseconds(10),
});
var module = runtime.Compile(WasmRuntime.WatToWasm("""(module (func (export "loop") (loop $l (br $l))))"""));

// The running code calls CheckInterrupt periodically: the exception it throws stops the code. The action compares the
// time, so the timeout does not need a thread of the thread pool
var timeout = TimeSpan.FromMilliseconds(100);
var start = Stopwatch.GetTimestamp();
using var store = runtime.CreateStore(new WasmStoreOptions
{
    CheckInterrupt = () =>
    {
        if (Stopwatch.GetElapsedTime(start) > timeout)
            throw new TimeoutException("The WebAssembly code runs for too long");
    },
});

var loop = store.Instantiate(module).GetFunction("loop")!;
Assert.Throws<TimeoutException>(() => loop.Call());
```
<!-- endref -->

The exception is thrown by the call into WebAssembly; the code cannot catch it.

For a timeout, compare the time in the action, as in the example. A `CancellationTokenSource` created with a delay is canceled by a thread of the thread pool: the cancellation is late when the code to interrupt uses all these threads.

The code calls the action when it starts a function that makes calls or has loops, at the end of each iteration of a loop, after the instructions that write a range of a memory, a table or an array (`memory.fill`, `memory.copy`, `array.new`...), after `memory.grow` and `table.grow`, and while it waits in `memory.atomic.wait32` or `memory.atomic.wait64`. One instruction is never interrupted: filling a memory of 2 GiB takes a part of a second.

A host function that waits, such as a sleep, does not run WebAssembly code: call [CheckInterrupt](cref:Meziantou.Framework.WasmEngine.WasmStore.CheckInterrupt) of its store while it waits, so that the host stops it as it stops the running code. The method calls the action of the store, and does nothing when the store has none:

<!-- ref:../../tests/Meziantou.Framework.WasmEngine.Tests/WasmRuntimeTests.cs;region=WasmEngine_InterruptionOfHostFunctions;format=md-fenced-code-block;dedent=true -->
```csharp
using var runtime = new WasmRuntime();
var module = runtime.Compile(WasmRuntime.WatToWasm("""
    (module
      (import "host" "wait" (func $wait))
      (func (export "run") (call $wait)))
    """));

var timeout = TimeSpan.FromMilliseconds(100);
var start = Stopwatch.GetTimestamp();
using var store = runtime.CreateStore(new WasmStoreOptions
{
    CheckInterrupt = () =>
    {
        if (Stopwatch.GetElapsedTime(start) > timeout)
            throw new TimeoutException("The WebAssembly code runs for too long");
    },
});

// A host function that waits calls CheckInterrupt while it waits: the exception of the action stops the code
var wait = store.CreateFunction(new WasmFunctionType([], []), (caller, arguments, results) =>
{
    while (true)
    {
        caller.Store.CheckInterrupt();
        Thread.Sleep(10);
    }
});
var run = store.Instantiate(module, [wait]).GetFunction("run")!;
Assert.Throws<TimeoutException>(() => run.Call());
```
<!-- endref -->

The waits of the [WASI](12-Wasi/01-Overview.md) functions call [CheckInterrupt](cref:Meziantou.Framework.WasmEngine.WasmStore.CheckInterrupt): `poll_oneoff`, the clocks of WASI 0.2 and 0.3, and the reads of the standard input.

One background thread, shared by the runtimes of the process, measures the intervals: it does not depend on the thread pool, and it runs only while a store with a `CheckInterrupt` action exists. At each interval, it asks the code of these stores to call their action. The code of the other stores never calls an action, and its checks cost a read of a field. On the browser, which has no threads, the code of the stores that have an action reads the clock itself.

| Option | Default | Effect |
| --- | --- | --- |
| [InterruptionCheckInterval](cref:Meziantou.Framework.WasmEngine.WasmRuntimeOptions.InterruptionCheckInterval) | 10 ms | How often the running code calls `CheckInterrupt` |
| [MaxStackSize](cref:Meziantou.Framework.WasmEngine.WasmRuntimeOptions.MaxStackSize) | 512 KiB | A deeper recursion traps with `StackOverflow` |
| [MaxMemorySize](cref:Meziantou.Framework.WasmEngine.WasmRuntimeOptions.MaxMemorySize) | The maximum length of a .NET array | A memory cannot grow beyond it |
| [MaxTableElements](cref:Meziantou.Framework.WasmEngine.WasmStoreOptions.MaxTableElements) | 10,000,000 | A table cannot grow beyond it (`table.grow` returns -1) |
| [MaxTotalMemorySize](cref:Meziantou.Framework.WasmEngine.WasmStoreOptions.MaxTotalMemorySize) | 16 GiB | The size of all the memories of a store |
| [MaxTotalTableElements](cref:Meziantou.Framework.WasmEngine.WasmStoreOptions.MaxTotalTableElements) | 50,000,000 | The number of elements of all the tables of a store |
| [MaxInstances](cref:Meziantou.Framework.WasmEngine.WasmStoreOptions.MaxInstances) | 100,000 | The number of instances of a store |
| [MaxGcObjectsSize](cref:Meziantou.Framework.WasmEngine.WasmStoreOptions.MaxGcObjectsSize) | 4 GiB | The size of the structs, arrays, exceptions and `i31` references of a store |
| [AllowBlockingWaits](cref:Meziantou.Framework.WasmEngine.WasmStoreOptions.AllowBlockingWaits) | `true` | Whether `memory.atomic.wait32` and `memory.atomic.wait64` can block the thread. Otherwise, they trap |
| [MaxComponentValuesSize](cref:Meziantou.Framework.WasmEngine.WasmStoreOptions.MaxComponentValuesSize) | 512 MiB | A call that copies larger values from a component traps (see [Values of the components](#values-of-the-components)) |
| [MaxComponentInstances](cref:Meziantou.Framework.WasmEngine.WasmStoreOptions.MaxComponentInstances) | 10,000 | A component that creates more component instances traps (see [Resources of the components](#resources-of-the-components)) |
| [MaxComponentHandles](cref:Meziantou.Framework.WasmEngine.WasmStoreOptions.MaxComponentHandles) | 1,000,000 | The components of a store that have more handles at the same time trap |
| [MaxComponentThreads](cref:Meziantou.Framework.WasmEngine.WasmStoreOptions.MaxComponentThreads) | 1,024 | The components of a store that use more threads of the operating system at the same time trap |
| [MaxComponentErrorContextsSize](cref:Meziantou.Framework.WasmEngine.WasmStoreOptions.MaxComponentErrorContextsSize) | 64 MiB | The components of a store whose error contexts have larger messages trap |

[MaxStackSize](cref:Meziantou.Framework.WasmEngine.WasmRuntimeOptions.MaxStackSize) also applies to a recursion that goes through host functions: a function that calls a host function, which calls the function again, traps with [StackOverflow](cref:Meziantou.Framework.WasmEngine.WasmTrapKind.StackOverflow). The .NET stack of the thread is checked too, so the trap occurs earlier on a thread with a small stack or when the host functions use a lot of stack.

## Memory of a store

[MaxMemorySize](cref:Meziantou.Framework.WasmEngine.WasmRuntimeOptions.MaxMemorySize) and [MaxTableElements](cref:Meziantou.Framework.WasmEngine.WasmStoreOptions.MaxTableElements) limit each memory and each table, but a module can have many of them. Set the limits of the store when you do not trust the modules:

- When the memories exceed [MaxTotalMemorySize](cref:Meziantou.Framework.WasmEngine.WasmStoreOptions.MaxTotalMemorySize), or the tables exceed [MaxTotalTableElements](cref:Meziantou.Framework.WasmEngine.WasmStoreOptions.MaxTotalTableElements), `memory.grow` and `table.grow` return -1, and the instantiation throws a [WasmAllocationException](cref:Meziantou.Framework.WasmEngine.WasmAllocationException). The host can use more memory than the limit while a memory grows, because its bytes are copied to a larger block, which has up to 64 MiB of spare bytes.
- When the store has more than [MaxInstances](cref:Meziantou.Framework.WasmEngine.WasmStoreOptions.MaxInstances) instances, the instantiation throws a [WasmAllocationException](cref:Meziantou.Framework.WasmEngine.WasmAllocationException).
- When the objects that the code creates and still uses exceed [MaxGcObjectsSize](cref:Meziantou.Framework.WasmEngine.WasmStoreOptions.MaxGcObjectsSize), the instruction that creates an object traps.

The instances, the memories, the tables and the objects count until the .NET garbage collector collects them. When a limit is reached, the store runs the garbage collector, and fails only if the objects are still used. A limit close to what the code really uses makes these collections frequent, and they also collect the objects of the host.

`MaxGcObjectsSize` is approximate. The garbage collector does not tell which objects it frees, so the store estimates the size of the objects from a random sample of the allocations:

- The error of the estimate is usually less than 10%, and the objects can exceed the limit by an eighth between two checks.
- The sizes are the ones of the .NET objects: a struct with two `i32` fields uses 88 bytes, and an array 64 bytes and its elements.
- An array larger than the limit is never allocated. An array that .NET cannot allocate traps too.

The exceptions created by the host, the code of the modules and the stack of the calls are not in these limits.

## Modules that are not trusted

A small binary can describe a large module: the memory of a compiled module can be tens of times the size of its binary. When the modules come from users, set the maximum size of a module, and give a `CancellationToken` to [Compile](cref:Meziantou.Framework.WasmEngine.WasmRuntime.Compile), [Validate](cref:Meziantou.Framework.WasmEngine.WasmRuntime.Validate) or [CompileComponent](cref:Meziantou.Framework.WasmEngine.WasmRuntime.CompileComponent) to limit the time of the compilation:

<!-- ref:../../tests/Meziantou.Framework.WasmEngine.Tests/WasmRuntimeTests.cs;region=WasmEngine_CompilationLimits;format=md-fenced-code-block;dedent=true -->
```csharp
using var runtime = new WasmRuntime(new WasmRuntimeOptions
{
    MaxModuleSize = 10 * 1024 * 1024,
    MaxModuleFunctions = 50_000,
    MaxModuleMemories = 1,
});

// The token cancels a compilation that takes too long
using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(30));
var module = runtime.Compile(WasmRuntime.WatToWasm("(module (memory 1))"), cancellation.Token);
Assert.True(module.EstimatedMemorySize < 10_000);

// A module that exceeds a limit is not valid
var twoMemories = WasmRuntime.WatToWasm("(module (memory 1) (memory 1))");
Assert.False(runtime.Validate(twoMemories));
Assert.Throws<WasmCompileException>(() => runtime.Compile(twoMemories, cancellation.Token));
```
<!-- endref -->

A module that exceeds a limit is not valid: [Compile](cref:Meziantou.Framework.WasmEngine.WasmRuntime.Compile) throws a [WasmCompileException](cref:Meziantou.Framework.WasmEngine.WasmCompileException), and [Validate](cref:Meziantou.Framework.WasmEngine.WasmRuntime.Validate) returns `false`. The defaults are the [limits of the JavaScript API](https://webassembly.github.io/spec/js-api/#limits) of WebAssembly:

| Option | Default | Effect |
| --- | --- | --- |
| [MaxModuleSize](cref:Meziantou.Framework.WasmEngine.WasmRuntimeOptions.MaxModuleSize) | 1 GiB | The size of the binary of a module or of a component |
| [MaxModuleTypes](cref:Meziantou.Framework.WasmEngine.WasmRuntimeOptions.MaxModuleTypes) | 1,000,000 | The number of types of a module |
| [MaxModuleFunctions](cref:Meziantou.Framework.WasmEngine.WasmRuntimeOptions.MaxModuleFunctions) | 1,000,000 | The number of functions of a module, including the imported ones |
| [MaxModuleTables](cref:Meziantou.Framework.WasmEngine.WasmRuntimeOptions.MaxModuleTables) | 100,000 | The number of tables of a module, including the imported ones |
| [MaxModuleMemories](cref:Meziantou.Framework.WasmEngine.WasmRuntimeOptions.MaxModuleMemories) | 100 | The number of memories of a module, including the imported ones |

The limits apply to each core module of a component. The other limits are not options:

- A function type has at most 1,000 parameters and 1,000 results, a struct type has at most 10,000 fields, and a type has at most 63 supertypes.
- A module has at most 1,000,000 imports, exports, globals or tags, and 100,000 data segments. An element segment has at most 10,000,000 elements.
- The code of a function has at most 7,654,321 bytes, 50,000 locals, and about 1,000,000 values on its operand stack.

[EstimatedMemorySize](cref:Meziantou.Framework.WasmEngine.WasmModule.EstimatedMemorySize) gives an estimate of the memory that a compiled module keeps. Use it, instead of the size of the binary, to limit the size of a cache of modules.

## Text format

[WatToWasm](cref:Meziantou.Framework.WasmEngine.WasmRuntime.WatToWasm) limits the nesting of the text. Beyond these limits, it throws a `FormatException` with the message `nesting too deep`:

| Nesting | Limit |
| --- | --- |
| Parenthesized lists, including the module and the function | 10,000 |
| Instructions of a function: the blocks (`block`, `loop`, `if`, `try`, `try_table`), folded or not, and the folded operands | 10,000 |
| Components, component types and value types, in a component | 100, as in the binary format |

The first two limits do not depend on the stack of the thread, so a text is valid on all the threads or on none.

The conversion time is proportional to the length of the text. Pass a `CancellationToken` to stop the conversion of a large text that you do not trust, and limit the length of the text to bound the memory.

## Values of the components

The values that a [component](13-Components/01-Overview.md) gives to the host, or to another component, are copied from its memory to .NET objects. The Component Model limits the length of each list and of each string to 2<sup>28</sup> - 1 bytes, but not the total: a component can describe a huge number of values with a small memory, for instance with a list of lists that all have the same address.

So [MaxComponentValuesSize](cref:Meziantou.Framework.WasmEngine.WasmStoreOptions.MaxComponentValuesSize) limits the size of the .NET objects of the values that a call copies from a component (512 MiB by default): the arguments of a function that the component imports, the result of a function that it exports, or the elements that one read of a stream or a future takes. Beyond this limit, the call traps with the message `lifted values are too large`. An approximate count is made before the objects are created:

| Value | Size |
| --- | --- |
| Element of a list, field of a record or of a tuple | 24 bytes |
| Element of a `list<u8>` | 1 byte |
| Element that a stream copies | 24 bytes, or nothing for the integers and for a stream without element type, which are copied from memory to memory |
| Character of a string | 2 bytes for each byte of a UTF-8 or Latin-1 string, or for each code unit of a UTF-16 string |
| Set flag | 8 bytes |
| Each list, record, tuple, flags and string | 48 more bytes |
| Each variant, enum, option and result | 72 more bytes |

With the default limit, a call can return about 22 million numbers in a `list<u32>`. To transfer more data, write it to a stream in several parts, or set a larger limit when you trust the component. Set a smaller limit when the host runs many components that you do not trust: the limit applies to each call, not to the store.

The copy of the values calls [CheckInterrupt](cref:Meziantou.Framework.WasmEngine.WasmStoreOptions.CheckInterrupt) every few thousand values: a timeout also stops the calls that copy large lists of records or variants.

## Resources of the components

A small [component](13-Components/01-Overview.md) can ask for a lot of memory or threads. The store limits what its components use, and the function that exceeds a limit traps:

- [MaxComponentInstances](cref:Meziantou.Framework.WasmEngine.WasmStoreOptions.MaxComponentInstances) is the number of component instances that one call to [InstantiateComponent](cref:Meziantou.Framework.WasmEngine.WasmStore.InstantiateComponent) creates. A component of a few hundred bytes can describe billions of instances, when each nested component instantiates the previous one twice. The instantiations can also be nested at most 200 times.
- [MaxComponentHandles](cref:Meziantou.Framework.WasmEngine.WasmStoreOptions.MaxComponentHandles) is the number of handles that the components of the store have at the same time: the resources, the streams, the futures, the waitable sets, the error contexts, the asynchronous calls and the threads.
- [MaxComponentThreads](cref:Meziantou.Framework.WasmEngine.WasmStoreOptions.MaxComponentThreads) is the number of threads of the operating system that the components of the store use at the same time (see [Threads](13-Components/04-Concurrency.md#threads)).
- [MaxComponentErrorContextsSize](cref:Meziantou.Framework.WasmEngine.WasmStoreOptions.MaxComponentErrorContextsSize) is the size of the messages of the error contexts that the components of the store have at the same time.

The instantiation of a component, and the loops that run its asynchronous tasks, call [CheckInterrupt](cref:Meziantou.Framework.WasmEngine.WasmStoreOptions.CheckInterrupt) too: a timeout stops a component whose tasks yield forever.

## Compilation to .NET code

The functions are interpreted. When the platform supports dynamic code, a function is compiled to .NET code once it is called [CompilationThreshold](cref:Meziantou.Framework.WasmEngine.WasmRuntimeOptions.CompilationThreshold) times (100 by default): the JIT of .NET compiles it to native code, so the functions that run often are much faster. Set 0 to compile the functions on their first call, or a negative value to always interpret them.

A call that runs a long loop does not wait for the next call: once the loops of the function ran 100 times `CompilationThreshold` iterations, the running call continues in .NET code from the start of its loop (on-stack replacement). The functions that run once, such as the main function of a program, are compiled too.

<!-- ref:../../tests/Meziantou.Framework.WasmEngine.Tests/WasmRuntimeTests.cs;region=WasmEngine_Compilation;format=md-fenced-code-block;dedent=true -->
```csharp
// A function is interpreted, and compiled to .NET code once it is called CompilationThreshold times (when the
// platform supports dynamic code)
using var runtime = new WasmRuntime(new WasmRuntimeOptions { CompilationThreshold = 10 });
var module = runtime.Compile(WasmRuntime.WatToWasm("""
    (module
      (func $fib (export "fib") (param i32) (result i32)
        (if (result i32) (i32.lt_u (local.get 0) (i32.const 2))
          (then (local.get 0))
          (else
            (i32.add
              (call $fib (i32.sub (local.get 0) (i32.const 1)))
              (call $fib (i32.sub (local.get 0) (i32.const 2))))))))
    """));
using var store = runtime.CreateStore();
var fib = store.Instantiate(module).GetFunction("fib")!;
Assert.Equal(6765, fib.Call(WasmValue.FromI32(20))[0].I32);
```
<!-- endref -->

- In a Native AOT application, the functions are always interpreted.
- The interpreter runs the frequent sequences of instructions as one operation, such as the two `local.get` of an addition, or the comparison and the `br_if` that end a loop. It prepares them when it runs a function for the first time: an interpreted function uses about 40 more bytes per instruction.
- A function that has a very large number of locals or of instructions is interpreted: the frame of its compiled code could exceed the stack of .NET.
- The compiled functions behave as the interpreted ones: the same results, traps and interruptions. A deep recursion traps with `StackOverflow` too, at another depth: the compiled functions use the stack of .NET.
- The calls between compiled functions are the fastest when the callee has at most 12 parameters (a `v128` parameter counts for two): the arguments and the first result are passed directly, without the stack of the interpreter. This applies to the direct calls, to the calls of the functions imported from another instance, and to the indirect calls (`call_indirect`, `call_ref`). The other calls, and the calls of host functions, go through the stack of the interpreter.
- A function that calls itself with a tail call (`return_call`) is compiled to a loop. The other tail calls (`return_call`, `return_call_indirect`, `return_call_ref`) return to the machine, which calls the function: they do not use the stack of .NET, but they cost more than a call.
- In a module that has `throw` or `throw_ref` instructions, a WebAssembly exception does not throw an exception of .NET: the compiled functions return it to their callers. An exception of .NET, which is much slower, is thrown when the exception reaches the host or a compiled function of a module without these instructions, and by the host functions that throw a [WasmThrowException](cref:Meziantou.Framework.WasmEngine.WasmThrowException).
- The small functions of a module that make no calls and have no loops (up to 32 instructions) are inlined into their compiled callers of the same module: their calls cost nothing.
