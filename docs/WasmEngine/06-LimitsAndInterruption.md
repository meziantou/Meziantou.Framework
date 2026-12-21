---
title: Limits, interruption and compilation
description: Interrupt long-running code, limit the stack, the memories and the tables, and compile the functions to .NET code.
---

The running code calls [CheckInterrupt](cref:Meziantou.Framework.WasmEngine.WasmStoreOptions.CheckInterrupt) periodically. Throw from it to stop the code, for instance when a timeout elapses:

<!-- ref:../../tests/Meziantou.Framework.WasmEngine.Tests/WasmRuntimeTests.cs;region=WasmEngine_Interruption;format=md-fenced-code-block;dedent=true -->
```csharp
using var runtime = new WasmRuntime(new WasmRuntimeOptions
{
    InterruptionCheckInterval = TimeSpan.FromMilliseconds(10),
});
var module = runtime.Compile(WasmRuntime.WatToWasm("""(module (func (export "loop") (loop $l (br $l))))"""));

// The running code calls CheckInterrupt periodically: the exception it throws stops the code
using var cancellation = new CancellationTokenSource(TimeSpan.FromMilliseconds(100));
using var store = runtime.CreateStore(new WasmStoreOptions
{
    CheckInterrupt = cancellation.Token.ThrowIfCancellationRequested,
});

var loop = store.Instantiate(module).GetFunction("loop")!;
Assert.Throws<OperationCanceledException>(() => loop.Call());
```
<!-- endref -->

The exception is thrown by the call into WebAssembly; the code cannot catch it.

A host function that waits, such as a sleep, does not run WebAssembly code: call [CheckInterrupt](cref:Meziantou.Framework.WasmEngine.WasmStore.CheckInterrupt) of its store while it waits, so that the host stops it as it stops the running code. The method calls the action of the store, and does nothing when the store has none:

<!-- ref:../../tests/Meziantou.Framework.WasmEngine.Tests/WasmRuntimeTests.cs;region=WasmEngine_InterruptionOfHostFunctions;format=md-fenced-code-block;dedent=true -->
```csharp
using var runtime = new WasmRuntime();
var module = runtime.Compile(WasmRuntime.WatToWasm("""
    (module
      (import "host" "wait" (func $wait))
      (func (export "run") (call $wait)))
    """));

using var cancellation = new CancellationTokenSource(TimeSpan.FromMilliseconds(100));
using var store = runtime.CreateStore(new WasmStoreOptions
{
    CheckInterrupt = cancellation.Token.ThrowIfCancellationRequested,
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
Assert.Throws<OperationCanceledException>(() => run.Call());
```
<!-- endref -->

The sleeps of the [WASI](12-Wasi/01-Overview.md) functions call [CheckInterrupt](cref:Meziantou.Framework.WasmEngine.WasmStore.CheckInterrupt): `poll_oneoff`, and the clocks of WASI 0.2 and 0.3.

The runtime has one timer for its stores, which runs only while a store with a `CheckInterrupt` action exists: at each interval, it asks the code of these stores to call their action. The code of the other stores never calls an action, and its checks cost a read of a field.

| Option | Default | Effect |
| --- | --- | --- |
| [InterruptionCheckInterval](cref:Meziantou.Framework.WasmEngine.WasmRuntimeOptions.InterruptionCheckInterval) | 10 ms | How often the running code calls `CheckInterrupt` |
| [MaxStackSize](cref:Meziantou.Framework.WasmEngine.WasmRuntimeOptions.MaxStackSize) | 512 KiB | A deeper recursion traps with `StackOverflow` |
| [MaxMemorySize](cref:Meziantou.Framework.WasmEngine.WasmRuntimeOptions.MaxMemorySize) | The maximum length of a .NET array | A memory cannot grow beyond it |
| [MaxTableElements](cref:Meziantou.Framework.WasmEngine.WasmStoreOptions.MaxTableElements) | 10,000,000 | A table cannot grow beyond it (`table.grow` returns -1) |
| [MaxComponentValuesSize](cref:Meziantou.Framework.WasmEngine.WasmStoreOptions.MaxComponentValuesSize) | 512 MiB | A call that copies larger values from a component traps (see [Values of the components](#values-of-the-components)) |

[MaxStackSize](cref:Meziantou.Framework.WasmEngine.WasmRuntimeOptions.MaxStackSize) also applies to a recursion that goes through host functions: a function that calls a host function, which calls the function again, traps with [StackOverflow](cref:Meziantou.Framework.WasmEngine.WasmTrapKind.StackOverflow). The .NET stack of the thread is checked too, so the trap occurs earlier on a thread with a small stack or when the host functions use a lot of stack.

## Values of the components

The values that a [component](13-Components/01-Overview.md) gives to the host, or to another component, are copied from its memory to .NET objects. The Component Model limits the length of each list and of each string to 2<sup>28</sup> - 1 bytes, but not the total: a component can describe a huge number of values with a small memory, for instance with a list of lists that all have the same address.

So [MaxComponentValuesSize](cref:Meziantou.Framework.WasmEngine.WasmStoreOptions.MaxComponentValuesSize) limits the size of the .NET objects of the values that a call copies from a component (512 MiB by default): the arguments of a function that the component imports, the result of a function that it exports, or the elements that one read of a stream or a future takes. Beyond this limit, the call traps with the message `lifted values are too large`. An approximate count is made before the objects are created:

| Value | Size |
| --- | --- |
| Element of a list, field of a record or of a tuple | 24 bytes |
| Element of a `list<u8>` | 1 byte |
| Element that a stream copies | 24 bytes, whatever its type (25 bytes for a `stream<u8>`) |
| Character of a string | 2 bytes for each byte of a UTF-8 or Latin-1 string, or for each code unit of a UTF-16 string |
| Set flag | 8 bytes |
| Each list, record, tuple, flags and string | 48 more bytes |
| Each variant, enum, option and result | 72 more bytes |

With the default limit, a call can return about 22 million numbers in a `list<u32>`. To transfer more data, write it to a stream in several parts, or set a larger limit when you trust the component. Set a smaller limit when the host runs many components that you do not trust: the limit applies to each call, not to the store.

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
