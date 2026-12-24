---
title: WASI 0.2 and 0.3
description: Run the components of WASI 0.2 and WASI 0.3, the programs compiled for wasm32-wasip2 and wasm32-wasip3.
---

WASI 0.2 (Preview 2) and WASI 0.3 (Preview 3) are interfaces of the [component model](../13-Components/01-Overview.md): `wasi:cli`, `wasi:io`, `wasi:clocks`, `wasi:random`, `wasi:filesystem`... The toolchains that target `wasm32-wasip2` and `wasm32-wasip3` (Rust, the WASI SDK, `cargo component`, `componentize-py`, `jco`) produce components that import them. [WasiComponentContext](cref:Meziantou.Framework.WasmEngine.Wasi.WasiComponentContext) defines them, with the same [WasiOptions](cref:Meziantou.Framework.WasmEngine.Wasi.WasiOptions) as WASI Preview 1:

<!-- ref:../../../tests/Meziantou.Framework.WasmEngine.Wasi.Tests/WasiComponentContextTests.cs;region=WasiComponent_GettingStarted;format=md-fenced-code-block;dedent=true -->
```csharp
using var runtime = new WasmRuntime();

// A component that exports wasi:cli/run, compiled from its binary (File.ReadAllBytes("app.wasm")) or its text
var component = runtime.CompileComponent(WasmRuntime.WatToWasm(text));

using var output = new MemoryStream();
var wasi = new WasiComponentContext(new WasiOptions
{
    Arguments = ["app.wasm"],
    StandardOutput = output,
});

using var store = runtime.CreateStore();
var instance = store.InstantiateComponent(component, wasi.DefineImports());
var exitCode = WasiComponentContext.Run(instance);

Assert.Equal(0, exitCode);
Assert.Equal("Hello, WASI!\n", Encoding.UTF8.GetString(output.ToArray()));
```
<!-- endref -->

- [DefineImports](cref:Meziantou.Framework.WasmEngine.Wasi.WasiComponentContext.DefineImports) defines the interfaces of WASI 0.2.12 and WASI 0.3.2. A component that imports an older version of the same minor version, such as `wasi:cli/stdout@0.2.0`, uses them too.
- [Run](cref:Meziantou.Framework.WasmEngine.Wasi.WasiComponentContext.Run) calls the function `run` of the export `wasi:cli/run` (WASI 0.3 when the component exports both versions), and returns the exit code: 0 when `run` returns `ok`, 1 when it returns `error`, or the code given to `wasi:cli/exit`.
- The preopened directories, the standard streams, the clocks and the random numbers are the ones of the options: see [Getting started](02-GettingStarted.md) and [File system](03-FileSystem.md). The file systems, their sandbox and the limits of the options are the same for the three versions of WASI. The limits apply to the context: the components that share it share them.

## What is supported

| Interface | WASI 0.2 | WASI 0.3 |
| --- | --- | --- |
| `wasi:cli` | `environment`, `exit`, `stdin`, `stdout`, `stderr`, `terminal-*` (no terminal) | the same, the standard streams being `stream<u8>` |
| `wasi:io` | `error`, `poll`, `streams` | (replaced by the streams and the futures of the component model) |
| `wasi:clocks` | `monotonic-clock`, `wall-clock` | `monotonic-clock` (with the asynchronous `wait-until` and `wait-for`), `system-clock`, `types` |
| `wasi:random` | `random`, `insecure`, `insecure-seed` | the same |
| `wasi:filesystem` | `types`, `preopens` | the same, the functions being asynchronous and the contents streams |
| `wasi:sockets` | (not supported) | `types`, `ip-name-lookup`: see [Network](05-Network.md) |
| `wasi:http` | (not supported) | `types`, `client`, and the calls of `handler`: see [HTTP](06-Http.md) |

In WASI 0.3, the host copies the streams of the standard input, the standard output and the files from and to the .NET streams in the background, while the component runs.

A component can ask for 64 MiB of random bytes in one call (`get-random-bytes`): a larger request traps.

The waits of the clocks are interrupted as the running code: a component of WASI 0.2 that blocks on a pollable of `monotonic-clock` (`block` or `poll`), and a component of WASI 0.3 that waits with `wait-until` or `wait-for`, call the [CheckInterrupt](cref:Meziantou.Framework.WasmEngine.WasmStoreOptions.CheckInterrupt) action of their store at least every 50 milliseconds (see [Limits, interruption and compilation](../06-LimitsAndInterruption.md)).

A component that waits for the standard input is interrupted too, with the three versions of WASI. When the stream of the host can block, such as the console or a pipe, it is read in the background: a pollable of the input is ready once bytes or the end of the input are available, and a read of WASI 0.2 that does not block returns no byte until then. The bytes that a component asked for and did not read are for the next component that has the same stream.

A component of WASI 0.2 writes at most the number of bytes that `check-write` returns (1 MiB) with one call of `write-zeroes`: a larger call traps.

The host reads the streams that it gives to a component of WASI 0.3 (files, standard input, sockets, HTTP bodies) when the component reads them, by blocks of 64 KiB at most. A stream that the component opens and does not read is not read by the host. The blocks are smaller when the component reads many streams at the same time, so that they use a limited memory.

The errors of the streams of WASI 0.2 (`wasi:io/error`) give the component the code of the error and the type of the .NET exception, such as `insufficient-space (IOException)`, from `to-debug-string`: never the message of the exception, which can contain the paths of the files of the host.

## What is not supported

- `wasi:sockets` and `wasi:http` of WASI 0.2: a component that imports them cannot be instantiated (a [WasmLinkException](cref:Meziantou.Framework.WasmEngine.WasmLinkException) for the missing imports).
- WASI 0.3 on the browser (WebAssembly): its asynchronous functions need threads of the operating system. WASI 0.2 is synchronous and works there.

The [conformance](07-Conformance.md) page shows the pass rate of the tests of `wasm32-wasip3`.
