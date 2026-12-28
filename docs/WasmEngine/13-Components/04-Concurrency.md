---
title: Asynchronous functions and streams
description: Give asynchronous .NET functions to the components, exchange streams and futures, and run their threads.
---

The component model has asynchronous functions (`async func`), streams (`stream<T>`) and futures (`future<T>`), on which WASI 0.3 is built. The engine runs them with a store-wide event loop: a call of a component returns when its task completes, while the other tasks and threads of the store, and the continuations of the host, run.

## Asynchronous host functions

[ComponentFunction.FromAsyncCallback](cref:Meziantou.Framework.WasmEngine.Components.ComponentFunction.FromAsyncCallback) creates a function whose steps are an asynchronous .NET callback. The component waits for its result, either by blocking its task (a call with the synchronous ABI) or by waiting for its subtask (a call with the asynchronous ABI):

<!-- ref:../../../tests/Meziantou.Framework.WasmEngine.Tests/WasmComponentTests.cs;region=Component_AsyncHostFunctions;format=md-fenced-code-block;dedent=true -->
```csharp
using var runtime = new WasmRuntime();

// A component that calls the asynchronous function double of the host: the call blocks the asynchronous task of
// the component until the function completes, while the store runs the other tasks and the continuations of the host
var component = runtime.CompileComponent(WasmRuntime.WatToWasm("""
    (component
      (import "double" (func $double async (param "value" u32) (result u32)))
      (core func $double-core (canon lower (func $double)))
      (core module $M
        (import "host" "double" (func $double (param i32) (result i32)))
        (func (export "run") (result i32)
          (call $double (i32.const 21))))
      (core instance $m (instantiate $M (with "host" (instance (export "double" (func $double-core))))))
      (func (export "run") async (result u32) (canon lift (core func $m "run"))))
    """));

var imports = new ComponentImports()
    .Define("double", ComponentFunction.FromAsyncCallback(async (context, arguments) =>
    {
        await Task.Delay(TimeSpan.FromMilliseconds(10), context.CancellationToken);
        return ComponentValue.FromU32(arguments[0].AsU32() * 2);
    }));

using var store = runtime.CreateStore();
var instance = store.InstantiateComponent(component, imports);
var result = instance.GetFunction("run")!.Call();

Assert.Equal(42u, result?.AsU32());
```
<!-- endref -->

- The continuations of the callback run on the thread that called the component, between the steps of the components.
- [CancellationToken](cref:Meziantou.Framework.WasmEngine.Components.ComponentCallContext.CancellationToken) is cancelled when the component cancels the call.
- [RunInBackground](cref:Meziantou.Framework.WasmEngine.Components.ComponentCallContext.RunInBackground) runs an operation that continues after the function returns, such as a copy between a stream of the component and a .NET stream: the store waits for it when the components wait. Catch the errors that the components handle: an exception that the operation throws ends the call that runs, as an exception of a function of the host. An operation that is cancelled only ends.
- [StoreDisposedToken](cref:Meziantou.Framework.WasmEngine.Components.ComponentCallContext.StoreDisposedToken) is cancelled when the store is disposed. The continuations of the operations of `RunInBackground` do not run after that: cancel with it the operations that wait, such as the write of a socket whose peer does not read, and release with it the resources that outlive the call.

A component whose tasks all wait for something that will never happen traps (`deadlock detected`).

## Streams and futures

The host reads the streams and the futures that a component gives it, and writes the ones it gives to a component:

- [AsStreamReader](cref:Meziantou.Framework.WasmEngine.Components.ComponentValue.AsStreamReader) returns a [ComponentStreamReader](cref:Meziantou.Framework.WasmEngine.Components.ComponentStreamReader): `ReadAsync` returns the values that the component writes, and the bytes of a `stream<u8>`.
- [ComponentStreamWriter.Create](cref:Meziantou.Framework.WasmEngine.Components.ComponentStreamWriter.Create) creates a stream: the host writes to the writer, and gives the readable end to the component.
- [AsFutureReader](cref:Meziantou.Framework.WasmEngine.Components.ComponentValue.AsFutureReader) and [ComponentFutureWriter.Create](cref:Meziantou.Framework.WasmEngine.Components.ComponentFutureWriter.Create) do the same for the futures.

The elements of a stream or of a future cannot contain a `borrow`, which is only valid during a call: such a component is not valid. Send an `own` instead.

Use the readers and the writers in the functions of the host, or in the operations of `RunInBackground`: their continuations run on the thread of the store. Dispose the readers and the stream writers to drop their ends. [ReaderDroppedToken](cref:Meziantou.Framework.WasmEngine.Components.ComponentStreamWriter.ReaderDroppedToken) is cancelled when the component drops the readable end of a stream: an operation that produces the values (such as the reception of a socket) stops then.

A reader or a writer does one operation at a time: wait for the end of a `ReadAsync` or of a `WriteAsync` before the next one. Otherwise, the second operation throws an `InvalidOperationException`, and the first one continues.

Outside of a call, [WasmComponentInstance.Run](cref:Meziantou.Framework.WasmEngine.Components.WasmComponentInstance.Run) runs an asynchronous operation of the host on the current thread, as the thread of the store: the store runs the components while the operation waits for them, such as the tasks that write the body of a response after a call returned. The operation can call the functions of the components and use their streams.

The bytes of a `stream<u8>` are copied from memory to memory: use [ReadAsync](cref:Meziantou.Framework.WasmEngine.Components.ComponentStreamReader.ReadAsync) with a `Memory<byte>` and [WriteAsync](cref:Meziantou.Framework.WasmEngine.Components.ComponentStreamWriter.WriteAsync) with a `ReadOnlyMemory<byte>`, and use the same buffer for all the copies. The overloads that take or return [ComponentValue](cref:Meziantou.Framework.WasmEngine.Components.ComponentValue) objects create an object of 24 bytes for each byte.

### Produce the values when the component reads them

[WaitForReaderAsync](cref:Meziantou.Framework.WasmEngine.Components.ComponentStreamWriter.WaitForReaderAsync) waits until the component reads the stream. The host then reads its file or its socket only when the component needs the bytes:

<!-- ref:../../../tests/Meziantou.Framework.WasmEngine.Tests/WasmComponentTests.cs;region=Component_StreamWaitForReader;format=md-fenced-code-block;dedent=true -->
```csharp
using var runtime = new WasmRuntime();

// A component that receives a stream, and reads 4 bytes when the host calls the function read
var component = runtime.CompileComponent(WasmRuntime.WatToWasm("""
    (component
      (type $bytes (stream u8))
      (core module $Memory (memory (export "memory") 1))
      (core instance $memory (instantiate $Memory))
      (core func $read (canon stream.read $bytes (memory (core memory $memory "memory"))))
      (core module $M
        (import "" "memory" (memory 1))
        (import "" "read" (func $read (param i32 i32 i32) (result i32)))
        (global $stream (mut i32) (i32.const 0))
        (func (export "open") (param i32) (global.set $stream (local.get 0)))
        (func (export "read") (result i32)
          (drop (call $read (global.get $stream) (i32.const 0) (i32.const 4)))
          (i32.load (i32.const 0))))
      (core instance $m (instantiate $M (with "" (instance
        (export "memory" (memory $memory "memory"))
        (export "read" (func $read))))))
      (func (export "open") (param "bytes" $bytes) (canon lift (core func $m "open")))
      (func (export "read") async (result u32) (canon lift (core func $m "read"))))
    """));

using var store = runtime.CreateStore();
var instance = store.InstantiateComponent(component);
using var file = new MemoryStream([1, 0, 0, 0, 2, 0, 0, 0]);
var result = instance.Run(async () =>
{
    using var writer = ComponentStreamWriter.Create(ComponentValueType.U8, out var readable);
    instance.GetFunction("open")!.Call(readable);

    // The file is read when the component reads the stream, not before
    var copy = CopyAsync(writer);
    Assert.Equal(0, file.Position);

    var value = instance.GetFunction("read")!.Call()!.Value.AsU32();
    Assert.Equal(4, file.Position);
    writer.Dispose();
    await copy;
    return value;
});

async Task CopyAsync(ComponentStreamWriter writer)
{
    var buffer = new byte[4];
    while (await writer.WaitForReaderAsync())
    {
        var count = await file.ReadAsync(buffer);
        if (count == 0)
            break;

        await writer.WriteAsync(buffer.AsMemory(0, count));
    }
}

Assert.Equal(1u, result);
```
<!-- endref -->

- It returns `true` when a read waits for values, and `false` when no read will come: the component dropped the readable end, or the writer is disposed. It also returns `false` when its cancellation token is cancelled.
- It does not change the read, which waits until the host writes values or disposes the writer.
- A read of zero elements, which a component uses to know when the stream is ready, counts as a read. The next write completes it, then waits for the read that receives the values.
- A read that already received some values is over, even when it asked for more: the method waits for the next one.
- The component can cancel its read while the host gets the values: the write then waits for the next read.

## Threads

Only one thread of the components of a store runs at a time: the engine passes the control from one to the other as the component model specifies. The code runs on the thread of the caller when possible, and on a dedicated thread of the operating system when it can be suspended before it returns:

| Code | Runs on |
| --- | --- |
| A synchronous function | The thread of the caller |
| An asynchronous function or a thread of an instance that cannot block | The thread of the caller |
| An asynchronous function with a callback, in an instance that can block | A dedicated thread while its code runs, and none while it waits with its callback |
| Another asynchronous function, in an instance that can block | A dedicated thread until it ends |
| A thread (`thread.new-indirect`) of an instance that can block | A dedicated thread from the first time it is resumed until it ends |

An instance can block when it uses a function that suspends the code: `waitable-set.wait`, the synchronous versions of the operations of the streams and of the futures, a synchronous call of an asynchronous function, or `thread.yield`, `thread.suspend` and the other functions that switch between the threads.

[MaxComponentThreads](cref:Meziantou.Framework.WasmEngine.WasmStoreOptions.MaxComponentThreads) limits the number of dedicated threads of a store. They end when the store is disposed: dispose it, since a component that is suspended in the middle of its code keeps the store alive.

The dedicated threads are not available on the browser (WebAssembly): there, the functions that need one throw a `PlatformNotSupportedException`.
