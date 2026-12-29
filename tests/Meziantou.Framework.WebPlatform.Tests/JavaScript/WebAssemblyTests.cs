using Meziantou.Framework.JavaScriptEngine;
using Meziantou.Framework.WebPlatform.Dom;
using Meziantou.Framework.WebPlatform.JavaScript;
using Meziantou.Framework.WebPlatform.Scripting;
using Meziantou.Framework.WebPlatform.Tests.Scripting;
using Meziantou.Framework.WebPlatform.Wasm;
using Meziantou.Framework.WebPlatform.WebAssembly;

namespace Meziantou.Framework.WebPlatform.Tests.JavaScript;

/// <summary>The WebAssembly JavaScript interface (https://webassembly.github.io/spec/js-api/) on Meziantou.Framework.WasmEngine.</summary>
public sealed class WebAssemblyTests : IDisposable
{
    private static readonly WasmWebAssemblyRuntime Runtime = new();

    private readonly BrowsingContextScope _contexts = new();
    private readonly List<ScriptError> _errors = [];
    private readonly ScriptEngine _engine;

    public WebAssemblyTests()
        : this(options: null)
    {
    }

    private WebAssemblyTests(TestScriptEngineOptions? options)
    {
        _engine = TestScriptEngines.Create(options);
    }

    public void Dispose()
    {
        _contexts.Dispose();
        TestScriptEngines.Dispose(_engine);
    }

    // The shared memories can only be cloned by a cross-origin isolated global
    private static readonly KeyValuePair<string, string>[] CrossOriginIsolationHeaders =
    [
        new("Content-Type", "text/html"),
        new("Cross-Origin-Opener-Policy", "same-origin"),
        new("Cross-Origin-Embedder-Policy", "require-corp"),
    ];

    /// <summary>The bytes of a module in the text format, as a JavaScript array literal.</summary>
    private static string Wasm(string text) => "new Uint8Array([" + string.Join(',', WasmEngine.WasmRuntime.WatToWasm(text)) + "])";

    // Runs a script whose promise sets the title of the document
    private async Task<string> RunAsync(string script, WebPlatformFeatures? features = null, bool withRuntime = true, bool crossOriginIsolated = false, bool waitForTitle = false, WebAssemblyRuntime? runtime = null, Random? random = null, string url = "https://example.com/")
    {
        var context = _contexts.Create(new BrowsingContextOptions
        {
            ScriptEngine = _engine,
            WebAssemblyRuntime = withRuntime ? runtime ?? Runtime : null,
            Random = random,
            Features = features,
            UnhandledScriptError = (_, error) =>
            {
                lock (_errors)
                {
                    _errors.Add(error);
                }
            },
        });

        var html = $"<script>({script})().then(r => document.title = String(r), e => document.title = 'error: ' + e);</script>";
        var document = crossOriginIsolated
            ? context.Navigate(url, _ => new DocumentResource(html) { Headers = CrossOriginIsolationHeaders })
            : context.Navigate(url, _ => html);

        // The modules are compiled on the thread pool, and the workers run on their own threads
        await _contexts.EventLoop.RunUntilIdleAsync(TestContext.Current.CancellationToken);
        var stopwatch = System.Diagnostics.Stopwatch.StartNew();
        while (waitForTitle && document.Title.Length == 0 && stopwatch.Elapsed < TimeSpan.FromSeconds(30))
        {
            await Task.Delay(1, TestContext.Current.CancellationToken);
            await _contexts.EventLoop.RunUntilIdleAsync(TestContext.Current.CancellationToken);
        }

        lock (_errors)
        {
            Assert.Empty(_errors);
        }

        return document.Title;
    }

    [Fact]
    public async Task Instantiate_CallsAnExportedFunction()
    {
        var bytes = Wasm("""(module (func (export "add") (param i32 i32) (result i32) (i32.add (local.get 0) (local.get 1))))""");
        var result = await RunAsync($$"""
            async () => {
              const { module, instance } = await WebAssembly.instantiate({{bytes}});
              const add = instance.exports.add;
              return [add(2, 3), add(0x7fffffff, 1), add.name, add.length, typeof add, Object.isFrozen(instance.exports),
                Object.getPrototypeOf(instance.exports), WebAssembly.Module.exports(module).map(e => e.name + ':' + e.kind).join(),
                Object.prototype.toString.call(module), String(WebAssembly)].join('|');
            }
            """);

        Assert.Equal("5|-2147483648|0|2|function|true||add:function|[object WebAssembly.Module]|[object WebAssembly]", result);
    }

    [Fact]
    public async Task Module_IsCompiledSynchronously()
    {
        var bytes = Wasm("""(module (import "env" "f" (func)) (memory (export "m") 1) (@custom "hello" "abc"))""");
        var result = await RunAsync($$"""
            async () => {
              const module = new WebAssembly.Module({{bytes}});
              const imports = WebAssembly.Module.imports(module).map(i => i.module + '.' + i.name + ':' + i.kind).join();
              const sections = WebAssembly.Module.customSections(module, 'hello').map(b => new TextDecoder().decode(b)).join();
              return [imports, sections, WebAssembly.validate({{bytes}}), WebAssembly.validate(new Uint8Array([0, 1, 2]))].join('|');
            }
            """);

        Assert.Equal("env.f:function|abc|true|false", result);
    }

    [Fact]
    public async Task GcObject_IsAnOrdinaryObjectWithoutPropertyThatIsNotExtensible()
    {
        var bytes = Wasm("""(module (type $s (struct (field i32))) (func (export "create") (result (ref $s)) (struct.new $s (i32.const 1))))""");
        var result = await RunAsync($$"""
            async () => {
              'use strict';
              const { instance } = await WebAssembly.instantiate({{bytes}});
              const value = instance.exports.create();
              const attempt = f => { try { return f(); } catch (e) { return e.name; } };
              return [Object.getPrototypeOf(value), Object.isExtensible(value), value.x, 'x' in value, Reflect.ownKeys(value).length, attempt(() => value.x = 1), attempt(() => delete value.x),
                attempt(() => Object.defineProperty(value, 'x', {})), attempt(() => Object.setPrototypeOf(value, null) === value), attempt(() => Object.isFrozen(value))].join('|');
            }
            """);

        Assert.Equal("|false||false|0|TypeError|true|TypeError|true|true", result);
    }

    [Fact]
    public async Task Module_IsAModuleSource()
    {
        var bytes = Wasm("(module)");
        var result = await RunAsync($$"""
            async () => {
              const module = new WebAssembly.Module({{bytes}});
              const AbstractModuleSource = Object.getPrototypeOf(WebAssembly.Module);
              const getToStringTag = Object.getOwnPropertyDescriptor(AbstractModuleSource.prototype, Symbol.toStringTag).get;
              return [AbstractModuleSource.name, typeof globalThis.AbstractModuleSource, Object.getPrototypeOf(WebAssembly.Module.prototype) === AbstractModuleSource.prototype,
                module instanceof AbstractModuleSource, getToStringTag.call(module), getToStringTag.call({})].join('|');
            }
            """);

        Assert.Equal("AbstractModuleSource|undefined|true|true|WebAssembly.Module|", result);
    }

    [Fact]
    public async Task Compile_RejectsAnInvalidModule()
    {
        var result = await RunAsync("""
            async () => {
              let sync, async;
              try { new WebAssembly.Module(new Uint8Array([0, 97, 115, 109, 1, 0, 0, 0, 1])); } catch (e) { sync = e; }
              try { await WebAssembly.compile(new Uint8Array([1, 2, 3])); } catch (e) { async = e; }
              return [sync instanceof WebAssembly.CompileError, sync instanceof Error, sync.name, async instanceof WebAssembly.CompileError,
                Object.prototype.toString.call(sync), WebAssembly.CompileError.length, new WebAssembly.LinkError('x').message, WebAssembly.RuntimeError('y') instanceof WebAssembly.RuntimeError].join();
            }
            """);

        Assert.Equal("true,true,CompileError,true,[object Error],1,x,true", result);
    }

    [Fact]
    public async Task Imports_CallJavaScriptFunctions()
    {
        var bytes = Wasm("""
            (module
              (import "env" "log" (func $log (param i32 i64 f64)))
              (import "env" "pair" (func $pair (result i32 i32)))
              (func (export "run") (result i32)
                (call $log (i32.const 7) (i64.const -5) (f64.const 1.5))
                (call $pair)
                i32.add))
            """);
        var result = await RunAsync($$"""
            async () => {
              const log = [];
              const { instance } = await WebAssembly.instantiate({{bytes}}, { env: { log: (a, b, c) => log.push(a, typeof b, b, c), pair: () => [40, 2] } });
              return instance.exports.run() + ' ' + log.join();
            }
            """);

        Assert.Equal("42 7,bigint,-5,1.5", result);
    }

    [Fact]
    public async Task Instance_ThrowsLinkErrorForAMissingFunction()
    {
        var bytes = Wasm("""(module (import "env" "f" (func)))""");
        var result = await RunAsync($$"""
            async () => {
              const module = new WebAssembly.Module({{bytes}});
              const errors = [];
              try { new WebAssembly.Instance(module, { env: { f: 1 } }); } catch (e) { errors.push(e.name); }
              try { new WebAssembly.Instance(module, {}); } catch (e) { errors.push(e.name); }
              try { new WebAssembly.Instance(module); } catch (e) { errors.push(e.name); }
              return errors.join();
            }
            """);

        Assert.Equal("LinkError,TypeError,TypeError", result);
    }

    [Fact]
    public async Task JsStringBuiltins_AreProvidedByTheHost()
    {
        var bytes = Wasm("""
            (module
              (type $chars (array (mut i16)))
              (import "wasm:js-string" "length" (func $length (param externref) (result i32)))
              (import "wasm:js-string" "concat" (func $concat (param externref externref) (result (ref extern))))
              (import "wasm:js-string" "fromCharCodeArray" (func $fromCharCodeArray (param (ref null $chars) i32 i32) (result (ref extern))))
              (import "wasm:js-string" "intoCharCodeArray" (func $intoCharCodeArray (param externref (ref null $chars) i32) (result i32)))
              (import "strings" "Hello, " (global $hello (ref extern)))
              (func (export "greet") (param $name externref) (result externref)
                (call $concat (global.get $hello) (local.get $name)))
              (func (export "length") (param externref) (result i32) (call $length (local.get 0)))
              (func (export "copy") (param $s externref) (result externref)
                (local $array (ref null $chars))
                (local.set $array (array.new_default $chars (call $length (local.get $s))))
                (drop (call $intoCharCodeArray (local.get $s) (local.get $array) (i32.const 0)))
                (call $fromCharCodeArray (local.get $array) (i32.const 1) (array.len (local.get $array)))))
            """);
        var result = await RunAsync($$"""
            async () => {
              const options = { builtins: ['js-string'], importedStringConstants: 'strings' };
              const module = new WebAssembly.Module({{bytes}}, options);
              const { exports } = new WebAssembly.Instance(module, {});
              let error;
              try { exports.length(42); } catch (e) { error = e; }
              return [WebAssembly.Module.imports(module).length, exports.greet('World'), exports.length('abc'), exports.copy('☺bc'),
                error instanceof WebAssembly.RuntimeError, WebAssembly.validate({{bytes}}, options), WebAssembly.validate({{bytes}}, { builtins: [] })].join('|');
            }
            """);

        Assert.Equal("0|Hello, World|3|bc|true|true|true", result);
    }

    [Theory]
    [InlineData("(array (mut i8))", "fromCharCodeArray", "(param (ref null $chars) i32 i32) (result (ref extern))")]
    [InlineData("(array (mut i32))", "fromCharCodeArray", "(param (ref null $chars) i32 i32) (result (ref extern))")]
    [InlineData("(array i16)", "fromCharCodeArray", "(param (ref null $chars) i32 i32) (result (ref extern))")]
    [InlineData("(sub (array (mut i16)))", "fromCharCodeArray", "(param (ref null $chars) i32 i32) (result (ref extern))")]
    [InlineData("(array (mut i8))", "intoCharCodeArray", "(param externref (ref null $chars) i32) (result i32)")]
    [InlineData("(array i16)", "intoCharCodeArray", "(param externref (ref null $chars) i32) (result i32)")]
    public async Task JsStringBuiltins_RejectAnArrayThatIsNotAMutableI16Array(string arrayType, string name, string signature)
    {
        var bytes = Wasm($$"""
            (module
              (type $chars {{arrayType}})
              (import "wasm:js-string" "{{name}}" (func {{signature}})))
            """);
        var result = await RunAsync($$"""
            async () => {
              const options = { builtins: ['js-string'] };
              let error;
              try { new WebAssembly.Module({{bytes}}, options); } catch (e) { error = e.name; }
              let asyncError;
              try { await WebAssembly.compile({{bytes}}, options); } catch (e) { asyncError = e.name; }
              return [error, asyncError, WebAssembly.validate({{bytes}}, options), WebAssembly.validate({{bytes}}), new WebAssembly.Module({{bytes}}) instanceof WebAssembly.Module].join();
            }
            """);

        Assert.Equal("CompileError,CompileError,false,true,true", result);
    }

    [Fact]
    public async Task JsStringBuiltins_RejectAnArrayOfAnotherRecursionGroup()
    {
        var bytes = Wasm("""
            (module
              (rec (type $chars (array (mut i16))) (type (struct)))
              (import "wasm:js-string" "fromCharCodeArray" (func (param (ref null $chars) i32 i32) (result (ref extern)))))
            """);
        var result = await RunAsync($$"""
            async () => WebAssembly.validate({{bytes}}, { builtins: ['js-string'] })
            """);

        Assert.Equal("false", result);
    }

    [Fact]
    public async Task Memory_SharesItsBytesWithTheArrayBuffer()
    {
        var bytes = Wasm("""
            (module
              (memory (export "memory") 1 3)
              (func (export "load") (param i32) (result i32) (i32.load8_u (local.get 0)))
              (func (export "store") (param i32 i32) (i32.store8 (local.get 0) (local.get 1)))
              (func (export "grow") (param i32) (result i32) (memory.grow (local.get 0))))
            """);
        var result = await RunAsync($$"""
            async () => {
              const { instance } = await WebAssembly.instantiate({{bytes}});
              const { memory, load, store, grow } = instance.exports;
              const buffer = memory.buffer;
              new Uint8Array(buffer)[10] = 42;
              store(11, 7);
              const before = [buffer.byteLength, load(10), new Uint8Array(buffer)[11], memory.buffer === buffer].join();
              const previous = grow(1);
              const afterWasmGrow = [previous, buffer.byteLength, memory.buffer.byteLength, new Uint8Array(memory.buffer)[10]].join();
              const buffer2 = memory.buffer;
              const previous2 = memory.grow(1);
              const afterJsGrow = [previous2, buffer2.byteLength, memory.buffer.byteLength, grow(1)].join();
              let transferError;
              try { memory.buffer.transfer(); } catch (e) { transferError = e.name; }
              return [before, afterWasmGrow, afterJsGrow, transferError].join('|');
            }
            """);

        Assert.Equal("65536,42,7,true|1,0,131072,42|2,0,196608,-1|TypeError", result);
    }

    [Fact]
    public async Task Memory_ResizableBuffer_GrowsWithTheMemory()
    {
        var bytes = Wasm("""
            (module
              (memory (export "memory") 1 4)
              (func (export "load") (param i32) (result i32) (i32.load8_u (local.get 0)))
              (func (export "grow") (param i32) (result i32) (memory.grow (local.get 0))))
            """);
        var result = await RunAsync($$"""
            async () => {
              const { instance } = await WebAssembly.instantiate({{bytes}});
              const { memory, load, grow } = instance.exports;
              const fixed = memory.buffer;
              const buffer = memory.toResizableBuffer();
              const view = new Uint8Array(buffer);
              const created = [fixed.detached, buffer.resizable, buffer.maxByteLength, memory.buffer === buffer, memory.toResizableBuffer() === buffer].join();
              buffer.resize(2 * 65536);
              new Uint8Array(buffer)[65536] = 5;
              grow(1);
              const grown = [buffer.byteLength, view.length, load(65536), memory.buffer === buffer].join();
              const errors = [];
              for (const length of [3 * 65536 + 1, 65536]) {
                try { buffer.resize(length); } catch (e) { errors.push(e.name); }
              }

              const shared = new WebAssembly.Memory({ initial: 1, maximum: 2, shared: true });
              const sharedBuffer = shared.buffer;
              shared.grow(1);
              const growable = shared.toResizableBuffer();
              const sharedResult = [sharedBuffer.byteLength, shared.buffer === sharedBuffer, sharedBuffer.growable, Object.isFrozen(sharedBuffer), growable.growable, growable.byteLength].join();
              const fixedAgain = memory.toFixedLengthBuffer();
              return [created, grown, errors.join(), sharedResult, buffer.detached, fixedAgain.resizable, fixedAgain.byteLength].join('|');
            }
            """);

        Assert.Equal("true,true,262144,true,true|196608,196608,5,true|RangeError,RangeError|65536,false,false,true,true,131072|true|false|196608", result);
    }

    [Fact]
    public async Task SharedMemory_ClonesShareTheGrowth()
    {
        var result = await RunAsync("""
            async () => {
              const memory = new WebAssembly.Memory({ initial: 1, maximum: 4, shared: true });
              const buffer = memory.buffer;
              const copy = structuredClone(memory);
              const copyBuffer = copy.buffer;
              const grown = [copy.grow(1), memory.grow(1)].join();
              const copyRefreshed = [copyBuffer.byteLength, copy.buffer === copyBuffer, copy.buffer.byteLength, copy.buffer === copy.buffer, copy.toFixedLengthBuffer() === copy.buffer].join();
              const memoryBuffer = memory.buffer;
              new Uint8Array(copy.buffer)[2 * 65536] = 7;
              const memoryRefreshed = [buffer.byteLength, memoryBuffer === buffer, memoryBuffer.byteLength, new Uint8Array(memoryBuffer)[2 * 65536], copy.grow(0)].join();
              return [grown, copyRefreshed, memoryRefreshed].join('|');
            }
            """, crossOriginIsolated: true);

        Assert.Equal("1,2|65536,false,196608,true,true|65536,false,196608,7,3", result);
    }

    [Fact]
    public async Task SharedMemory_ClonedBufferKeepsItsLength()
    {
        var result = await RunAsync("""
            async () => {
              const memory = new WebAssembly.Memory({ initial: 1, maximum: 4, shared: true });
              const clone = structuredClone(memory.buffer);
              memory.grow(1);
              new Uint8Array(memory.buffer)[1] = 9;
              let growError;
              try { clone.grow(2 * 65536); } catch (e) { growError = e.name; }
              const fixed = [clone.growable, clone.byteLength, clone.maxByteLength, new Uint8Array(clone)[1], growError].join();
              const growable = structuredClone(memory.toResizableBuffer());
              const resizable = [growable.growable, growable.byteLength, growable.maxByteLength].join();
              const plain = structuredClone(new SharedArrayBuffer(8, { maxByteLength: 16 }));
              return [fixed, resizable, plain.growable, plain.maxByteLength].join('|');
            }
            """, crossOriginIsolated: true);

        Assert.Equal("false,65536,65536,9,TypeError|true,131072,262144|true|16", result);
    }

    [Fact]
    public async Task SharedMemory_ResizableBuffer_GrowsToTheRequestedLength()
    {
        var result = await RunAsync("""
            async () => {
              const memory = new WebAssembly.Memory({ initial: 1, maximum: 2, shared: true });
              const copy = structuredClone(memory);
              const buffer = memory.toResizableBuffer();
              const copyBuffer = copy.toResizableBuffer();
              buffer.grow(2 * 65536);
              copyBuffer.grow(2 * 65536);
              const errors = [];
              for (const length of [65536, 2 * 65536 + 1, 3 * 65536]) {
                try { copyBuffer.grow(length); } catch (e) { errors.push(e.name); }
              }

              return [buffer.byteLength, copyBuffer.byteLength, memory.grow(0), copy.buffer.byteLength, errors.join()].join('|');
            }
            """, crossOriginIsolated: true);

        Assert.Equal("131072|131072|2|131072|RangeError,RangeError,RangeError", result);
    }

    [Fact]
    public async Task SharedMemory_CanBeImportedByAModule()
    {
        var bytes = Wasm("""
            (module
              (import "env" "memory" (memory 1 2 shared))
              (func (export "add") (param i32 i32) (result i32) (i32.atomic.rmw.add (local.get 0) (local.get 1)))
              (func (export "cas") (param i32 i32 i32) (result i32) (i32.atomic.rmw.cmpxchg (local.get 0) (local.get 1) (local.get 2)))
              (func (export "load64") (param i32) (result i64) (i64.atomic.load (local.get 0)))
              (func (export "size") (result i32) (memory.size))
              (func (export "grow") (param i32) (result i32) (memory.grow (local.get 0))))
            """);
        var result = await RunAsync($$"""
            async () => {
              const memory = new WebAssembly.Memory({ initial: 1, maximum: 2, shared: true });
              const { instance } = await WebAssembly.instantiate({{bytes}}, { env: { memory } });
              const e = instance.exports;
              const view = new Int32Array(memory.buffer);
              Atomics.store(view, 1, 40);
              const atomics = [e.add(4, 2), Atomics.load(view, 1), e.cas(4, 42, 7), view[1]].join();
              new BigInt64Array(memory.buffer)[1] = 5n;
              const buffer = memory.buffer;
              const growth = [e.load64(8), e.grow(1), buffer.byteLength, memory.buffer.byteLength, e.size(), e.grow(1), memory.grow(0)].join();
              let linkError;
              try { await WebAssembly.instantiate({{bytes}}, { env: { memory: new WebAssembly.Memory({ initial: 1, maximum: 2 }) } }); } catch (error) { linkError = error.name; }
              return [atomics, growth, linkError, memory.buffer instanceof SharedArrayBuffer].join('|');
            }
            """, crossOriginIsolated: true);

        Assert.Equal("40,42,42,7|5,1,65536,131072,2,-1,2|LinkError|true", result);
    }

    [Fact]
    public async Task SharedMemory_ReexportAndGrowableBuffer()
    {
        var bytes = Wasm("""
            (module
              (import "env" "memory" (memory 1 4 shared))
              (export "memory" (memory 0))
              (func (export "size") (result i32) (memory.size)))
            """);
        var result = await RunAsync($$"""
            async () => {
              const memory = new WebAssembly.Memory({ initial: 1, maximum: 4, shared: true });
              const { instance } = await WebAssembly.instantiate({{bytes}}, { env: { memory } });
              const buffer = memory.toResizableBuffer();
              buffer.grow(65536);
              const sameLength = [buffer.byteLength, instance.exports.size()].join();
              buffer.grow(3 * 65536);
              const grown = [buffer.byteLength, instance.exports.size(), memory.grow(0)].join();
              let smaller;
              try { buffer.grow(2 * 65536); } catch (error) { smaller = error.name; }
              return [instance.exports.memory === memory, sameLength, grown, smaller].join('|');
            }
            """, crossOriginIsolated: true);

        Assert.Equal("true|65536,1|196608,3,3|RangeError", result);
    }

    [Fact]
    public async Task SharedMemory_CanBeDefinedByAModule()
    {
        var bytes = Wasm("""
            (module
              (memory (export "memory") 1 4 shared)
              (func (export "store") (param i32 i32) (i32.atomic.store (local.get 0) (local.get 1)))
              (func (export "grow") (param i32) (result i32) (memory.grow (local.get 0))))
            """);
        var result = await RunAsync($$"""
            async () => {
              const { instance } = await WebAssembly.instantiate({{bytes}});
              const { memory, store, grow } = instance.exports;
              store(8, 123);
              const copy = structuredClone(memory);
              const resizable = memory.toResizableBuffer();
              const before = [memory.buffer instanceof SharedArrayBuffer, Atomics.load(new Int32Array(copy.buffer), 2), resizable.growable, resizable.maxByteLength].join();
              const after = [grow(1), resizable.byteLength, copy.buffer.byteLength, memory.grow(1), instance.exports.memory === memory].join();
              resizable.grow(4 * 65536);
              return [before, after, copy.grow(0), WebAssembly.Module.exports(new WebAssembly.Module({{bytes}})).map(e => e.kind).join()].join('|');
            }
            """, crossOriginIsolated: true);

        Assert.Equal("true,123,true,262144|1,131072,131072,2,true|4|memory,function,function", result);
    }

    [Fact]
    public async Task SharedMemory_WaitAndNotifyBetweenWorkerAndWindow()
    {
        var bytes = Wasm("""
            (module
              (import "env" "memory" (memory 1 1 shared))
              (func (export "wait") (param i32 i32) (result i32) (memory.atomic.wait32 (local.get 0) (local.get 1) (i64.const -1)))
              (func (export "storeAndNotify") (param i32 i32) (result i32)
                (i32.atomic.store (local.get 0) (local.get 1))
                (memory.atomic.notify (local.get 0) (i32.const 1))))
            """);

        // The worker waits in WebAssembly until the window notifies it with Atomics.notify, then wakes the window, which
        // waits with Atomics.waitAsync, with memory.atomic.notify
        var result = await RunAsync($$"""
            async () => {
              const workerSource = `onmessage = async ({ data: { module, memory } }) => {
                const { exports } = await WebAssembly.instantiate(module, { env: { memory } });
                postMessage('ready');
                const result = exports.wait(0, 0);
                exports.storeAndNotify(4, result + 10);
              };`;
              const memory = new WebAssembly.Memory({ initial: 1, maximum: 1, shared: true });
              const module = await WebAssembly.compile({{bytes}});
              const view = new Int32Array(memory.buffer);
              const worker = new Worker(URL.createObjectURL(new Blob([workerSource], { type: 'text/javascript' })));
              const ready = new Promise(resolve => worker.onmessage = resolve);
              worker.postMessage({ module, memory });
              await ready;
              const { async, value } = Atomics.waitAsync(view, 1, 0);

              // The timers do not run while the worker is blocked: the window spins until the worker waits
              while (Atomics.notify(view, 0, 1) === 0) {
              }

              return [async, await value, Atomics.load(view, 1)].join();
            }
            """, crossOriginIsolated: true, waitForTitle: true);

        Assert.Equal("true,ok,10", result);
    }

    [Fact]
    public async Task SharedMemory_AtomicsWaitIsNotifiedByWebAssembly()
    {
        var bytes = Wasm("""
            (module
              (import "env" "memory" (memory 1 1 shared))
              (func (export "notify") (param i32) (result i32) (memory.atomic.notify (local.get 0) (i32.const 2))))
            """);

        // The worker blocks in Atomics.wait until the WebAssembly code of the window notifies it
        var result = await RunAsync($$"""
            async () => {
              const workerSource = `onmessage = ({ data: memory }) => {
                const view = new Int32Array(memory.buffer);
                Atomics.store(view, 1, 1);
                Atomics.notify(view, 1);
                const results = [Atomics.wait(view, 0, 0), Atomics.wait(view, 0, 1), Atomics.wait(view, 0, 0, 10)];
                postMessage(results.join());
              };`;
              const memory = new WebAssembly.Memory({ initial: 1, maximum: 1, shared: true });
              const { instance } = await WebAssembly.instantiate({{bytes}}, { env: { memory } });
              const view = new Int32Array(memory.buffer);
              const worker = new Worker(URL.createObjectURL(new Blob([workerSource], { type: 'text/javascript' })));
              const done = new Promise(resolve => worker.onmessage = e => resolve(e.data));
              const { value: started } = Atomics.waitAsync(view, 1, 0);
              worker.postMessage(memory);
              const startResult = await started;

              // The timers do not run while the worker is blocked: the window spins until the worker waits
              let notified;
              while ((notified = instance.exports.notify(0)) === 0) {
              }

              return [startResult, notified, await done].join('|');
            }
            """, crossOriginIsolated: true, waitForTitle: true);

        Assert.Equal("ok|1|ok,not-equal,timed-out", result);
    }

    [Fact]
    public async Task Random_ImportedMathRandomUsesGeneratorOfBrowsingContext()
    {
        // A module has no source of randomness of its own: it imports the one of JavaScript (BrowsingContextOptions.Random)
        var bytes = Wasm("""(module (import "env" "random" (func $random (result f64))) (func (export "next") (result f64) (call $random)))""");
        var script = $$"""
            async () => {
              const { instance } = await WebAssembly.instantiate({{bytes}}, { env: { random: Math.random } });
              return [instance.exports.next(), instance.exports.next()].join();
            }
            """;

        var first = await RunAsync(script, random: new Random(42));
        var second = await RunAsync(script, random: new Random(42));
        Assert.StartsWith("0.", first, StringComparison.Ordinal);
        Assert.Equal(first, second);
        Assert.NotEqual(first, await RunAsync(script, random: new Random(43)));
    }

    [Fact]
    public async Task Memory_CanBeImported()
    {
        var bytes = Wasm("""(module (import "env" "memory" (memory 1)) (func (export "load") (param i32) (result i32) (i32.load (local.get 0))))""");
        var result = await RunAsync($$"""
            async () => {
              const memory = new WebAssembly.Memory({ initial: 1, maximum: 2 });
              new DataView(memory.buffer).setInt32(4, 123456, true);
              const { instance } = await WebAssembly.instantiate({{bytes}}, { env: { memory } });
              let rangeError;
              try { memory.grow(2); } catch (e) { rangeError = e.name; }
              return [instance.exports.load(4), Object.prototype.toString.call(memory), rangeError].join();
            }
            """);

        Assert.Equal("123456,[object WebAssembly.Memory],RangeError", result);
    }

    // Loads a document whose module scripts import the WebAssembly modules of the loader, and returns its title once idle
    private async Task<string> LoadModulesAsync(string html, Dictionary<string, string> scripts, Dictionary<string, string> modules, bool withRuntime = true)
    {
        var loader = new RecordingLoader();
        foreach (var (url, source) in scripts)
        {
            loader.Resources["https://example.com/" + url] = new DocumentResource(source) { Headers = [new("Content-Type", "text/javascript")] };
        }

        foreach (var (url, text) in modules)
        {
            loader.Resources["https://example.com/" + url] = new DocumentResource(WasmEngine.WasmRuntime.WatToWasm(text)) { Headers = [new("Content-Type", "application/wasm")] };
        }

        var context = _contexts.Create(new BrowsingContextOptions
        {
            ScriptEngine = _engine,
            DocumentLoader = loader,
            WebAssemblyRuntime = withRuntime ? Runtime : null,
            UnhandledScriptError = (_, error) =>
            {
                lock (_errors)
                {
                    _errors.Add(error);
                }
            },
        });

        var document = context.Navigate("https://example.com/page.html", _ => html);
        await _contexts.EventLoop.RunUntilIdleAsync(TestContext.Current.CancellationToken);
        return document.Title;
    }

    [Fact]
    public async Task ModuleScripts_ImportWebAssemblyModules()
    {
        var result = await LoadModulesAsync(
            """
            <script type=module>
              import { run } from './main.wasm';
              import * as counter from './counter.wasm';
              import source mainSource from './main.wasm';
              window.log = [];
              const before = counter.value;
              run();
              const instance = WebAssembly.namespaceInstance(counter);
              document.title = [before, counter.value, window.log.join(), Object.keys(counter).join(), mainSource instanceof WebAssembly.Module,
                WebAssembly.Module.imports(mainSource).map(i => i.module).join(), instance instanceof WebAssembly.Instance,
                instance.exports.value instanceof WebAssembly.Global, instance === WebAssembly.namespaceInstance(counter)].join('|');
            </script>
            """,
            new() { ["log.js"] = "export function log(value) { window.log.push('log ' + value); }" },
            new()
            {
                ["counter.wasm"] = """(module (global (export "value") (mut i32) (i32.const 1)) (func (export "increment") (global.set 0 (i32.add (global.get 0) (i32.const 1)))))""",
                ["main.wasm"] = """
                    (module
                      (import "./log.js" "log" (func $log (param i32)))
                      (import "./counter.wasm" "increment" (func $increment))
                      (func (export "run") (call $increment) (call $log (i32.const 7))))
                    """,
            });

        Assert.Equal("1|2|log 7|increment,value|true|./log.js,./counter.wasm|true|true|true", result);
        Assert.Empty(_errors);
    }

    [Fact]
    public async Task ModuleScripts_WebAssemblyModuleWithAnInvalidImportThrowsALinkError()
    {
        var result = await LoadModulesAsync(
            """
            <script>window.addEventListener('error', e => document.title = e.error.name + ' ' + (e.error instanceof WebAssembly.LinkError));</script>
            <script type=module src=main.wasm></script>
            """,
            new() { ["lib.js"] = "export const f = 5;" },
            new() { ["main.wasm"] = """(module (import "./lib.js" "f" (func)))""" });

        Assert.Equal("LinkError true", result);
        lock (_errors)
        {
            _errors.Clear();
        }
    }

    [Fact(DisableParallelization = true)]
    public void ModuleScripts_TheImportsOfAWebAssemblyModuleAreDeduplicatedInLinearTime()
    {
        // The imports of many modules, then an export whose name is reserved: the module is a LinkError once its imports are listed
        const int ImportCount = 200_000;
        var imports = new System.Text.StringBuilder();
        for (var i = 0; i < ImportCount; i++)
        {
            imports.Append(System.Globalization.CultureInfo.InvariantCulture, $"(import \"./module{i}.js\" \"f\" (func))");
        }

        var result = CpuTimeBudget.Run("Loading a WebAssembly module with many imports", TimeSpan.FromSeconds(10), () => LoadModulesAsync(
            """
            <script>window.addEventListener('error', e => document.title = e.error.name);</script>
            <script type=module src=main.wasm></script>
            """,
            [],
            new() { ["main.wasm"] = "(module " + imports + " (export \"wasm:f\" (func 0)))" }).GetAwaiter().GetResult());

        Assert.Equal("LinkError", result);
        lock (_errors)
        {
            _errors.Clear();
        }
    }

    [Fact]
    public async Task ModuleScripts_WebAssemblyModuleWithAMissingImportIsASyntaxErrorBeforeAnyModuleRuns()
    {
        var result = await LoadModulesAsync(
            """
            <script>window.addEventListener('error', e => document.title = e.error.name + ' ' + (window.sideEffect === undefined) + ' ' + (window.libEvaluated === undefined));</script>
            <script type=module>
              import './side-effect.js';
              import './bad.wasm';
              window.rootEvaluated = true;
            </script>
            """,
            new()
            {
                ["side-effect.js"] = "window.sideEffect = true;",
                ["lib.js"] = "window.libEvaluated = true; export function f() {}",
            },
            new() { ["bad.wasm"] = """(module (import "./lib.js" "f" (func)) (import "./lib.js" "missing" (func)))""" });

        Assert.Equal("SyntaxError true true", result);
        lock (_errors)
        {
            _errors.Clear();
        }
    }

    [Fact]
    public async Task ModuleScripts_WebAssemblyModuleNeedsARuntime()
    {
        var result = await LoadModulesAsync(
            "<script type=module src=main.wasm onerror=\"document.title = 'error'\"></script>",
            [],
            new() { ["main.wasm"] = "(module)" },
            withRuntime: false);

        Assert.Equal("error", result);
    }

    [Fact]
    public async Task TypeReflection_DescribesTheTypesOfTheObjects()
    {
        var bytes = Wasm("""(module (func (export "f") (param f32) (result i64) (i64.const 1)))""");
        var result = await RunAsync($$"""
            async () => {
              const memory = new WebAssembly.Memory({ minimum: 1, maximum: 4 });
              memory.grow(1);
              const table = new WebAssembly.Table({ element: 'funcref', minimum: 2 });
              const global = new WebAssembly.Global({ value: 'i64', mutable: true }, 1n);
              const tag = new WebAssembly.Tag({ parameters: ['i32', 'externref'] });
              const add = new WebAssembly.Function({ parameters: ['i32', 'i32'], results: ['i32'] }, (a, b) => a + b);
              let error;
              try { new WebAssembly.Memory({ initial: 1, minimum: 1 }); } catch (e) { error = e.name; }
              table.set(0, add);
              const { instance } = await WebAssembly.instantiate({{bytes}});
              const f = instance.exports.f;
              return [JSON.stringify(memory.type()), JSON.stringify(table.type()), JSON.stringify(global.type()), JSON.stringify(tag.type()),
                JSON.stringify(add.type()), add(2, 3), add instanceof WebAssembly.Function, table.get(0) === add, error,
                Object.getPrototypeOf(WebAssembly.Function) === Function, f instanceof WebAssembly.Function, JSON.stringify(f.type())].join('|');
            }
            """);

        Assert.Equal("""{"maximum":4,"minimum":2,"shared":false}|{"element":"funcref","minimum":2}|{"mutable":true,"value":"i64"}|{"parameters":["i32","externref"]}|{"parameters":["i32","i32"],"results":["i32"]}|5|true|true|TypeError|true|true|{"parameters":["f32"],"results":["i64"]}""", result);
    }

    [Fact]
    public async Task Globals_ConvertTheirValues()
    {
        var bytes = Wasm("""
            (module
              (global (export "g") (mut i64) (i64.const 5))
              (global (export "c") f32 (f32.const 1.5))
              (func (export "get") (result i64) (global.get 0)))
            """);
        var result = await RunAsync($$"""
            async () => {
              const { instance } = await WebAssembly.instantiate({{bytes}});
              const { g, c, get } = instance.exports;
              g.value = 2n ** 64n + 3n;
              let error;
              try { c.value = 1; } catch (e) { error = e.name; }
              const own = new WebAssembly.Global({ value: 'i32', mutable: true }, 42.9);
              return [g.value, get(), c.value, c.valueOf(), error, own.value, Object.prototype.toString.call(own)].join();
            }
            """);

        Assert.Equal("3,3,1.5,1.5,TypeError,42,[object WebAssembly.Global]", result);
    }

    [Fact]
    public async Task Tables_KeepTheIdentityOfTheFunctions()
    {
        var bytes = Wasm("""
            (module
              (table (export "table") 2 funcref)
              (func $f (result i32) (i32.const 1))
              (elem (i32.const 0) $f)
              (export "f" (func $f))
              (func (export "call") (param i32) (result i32) (call_indirect (result i32) (local.get 0))))
            """);
        var result = await RunAsync($$"""
            async () => {
              const { instance } = await WebAssembly.instantiate({{bytes}});
              const { table, f, call } = instance.exports;
              const results = [table.length, table.get(0) === f, table.get(1)];
              table.set(1, f);
              results.push(call(1));
              let error;
              try { table.set(0, () => 1); } catch (e) { error = e.name; }
              results.push(error, table.grow(1), table.length);
              const externs = new WebAssembly.Table({ element: 'externref', initial: 1 });
              const object = {};
              externs.set(0, object);
              results.push(externs.get(0) === object);
              return results.join();
            }
            """);

        Assert.Equal("2,true,,1,TypeError,2,3,true", result);
    }

    [Fact]
    public async Task Traps_ThrowRuntimeErrors()
    {
        var bytes = Wasm("""
            (module
              (func (export "div") (param i32 i32) (result i32) (i32.div_s (local.get 0) (local.get 1)))
              (func $loop (export "recurse") (call $loop)))
            """);
        var result = await RunAsync($$"""
            async () => {
              const { instance } = await WebAssembly.instantiate({{bytes}});
              const errors = [];
              try { instance.exports.div(1, 0); } catch (e) { errors.push(e instanceof WebAssembly.RuntimeError); }
              try { instance.exports.recurse(); } catch (e) { errors.push(e.name); }
              errors.push(instance.exports.div(7, 2));
              return errors.join();
            }
            """);

        Assert.Equal("true,RangeError,3", result);
    }

    [Fact]
    public async Task Exceptions_CrossTheBoundary()
    {
        var bytes = Wasm("""
            (module
              (import "env" "throw" (func $throw))
              (tag $tag (export "tag") (param i32))
              (func (export "catchAll") (result i32)
                (block $handler
                  (try_table (catch_all $handler) (call $throw))
                  (return (i32.const 0)))
                (i32.const 1))
              (func (export "rethrow") (call $throw))
              (func (export "throwTag") (param i32) (throw $tag (local.get 0))))
            """);
        var result = await RunAsync($$"""
            async () => {
              const error = new Error('boom');
              const { instance } = await WebAssembly.instantiate({{bytes}}, { env: { throw: () => { throw error; } } });
              const { catchAll, rethrow, throwTag, tag } = instance.exports;
              const results = [catchAll()];
              try { rethrow(); } catch (e) { results.push(e === error); }
              try { throwTag(42); } catch (e) { results.push(e instanceof WebAssembly.Exception, e.is(tag), e.getArg(tag, 0), e instanceof Error); }
              const exception = new WebAssembly.Exception(tag, [7]);
              results.push(exception.getArg(tag, 0), exception.is(WebAssembly.JSTag), WebAssembly.JSTag === WebAssembly.JSTag);
              return results.join();
            }
            """);

        Assert.Equal("1,true,true,true,42,false,7,false,true", result);
    }

    [Fact]
    public void CreateTag_AcceptsALargeNumberOfParameters()
    {
        // A script chooses the number of parameters of a tag (new WebAssembly.Tag({ parameters })). The value types of
        // the native function type were allocated on the stack: 800 KB for 100,000 parameters, more than this thread has.
        var type = new WasmTagType([.. Enumerable.Repeat(WasmValueType.I32, 100_000)]);
        WasmTag? tag = null;
        var thread = new Thread(() =>
        {
            using var store = Runtime.CreateStore(new NoInterruptionHost());
            tag = store.CreateTag(type);
        }, maxStackSize: 256 * 1024);
        thread.Start();
        thread.Join();

        Assert.NotNull(tag);
    }

    private sealed class NoInterruptionHost : IWasmHost
    {
        public void CheckInterrupt()
        {
        }

        public void CountNativeMemory(long byteCount)
        {
        }

        public WasmSharedMemoryBytes CreateSharedMemoryBytes(ulong byteLength, ulong capacity) => throw new WasmAllocationException("The host cannot create a shared memory");
    }

    [Fact]
    public async Task ExportedFunctions_HaveTheirIndexAsName()
    {
        var bytes = Wasm("""
            (module
              (import "env" "f" (func $f))
              (func $g)
              (export "f" (func $f))
              (export "g" (func $g))
              (export "g2" (func $g)))
            """);
        var result = await RunAsync($$"""
            async () => {
              const f = () => {};
              const { instance } = await WebAssembly.instantiate({{bytes}}, { env: { f } });
              const exports = instance.exports;
              let constructError;
              try { new exports.g(); } catch (e) { constructError = e.name; }
              return [exports.f.name, exports.g.name, exports.g === exports.g2, exports.f === f, constructError].join();
            }
            """);

        Assert.Equal("0,1,true,false,TypeError", result);
    }

    [Fact]
    public async Task StructuredClone_SharesTheModule()
    {
        var bytes = Wasm("""(module (func (export "f") (result i32) (i32.const 7)))""");
        var result = await RunAsync($$"""
            async () => {
              const module = new WebAssembly.Module({{bytes}});
              const clone = structuredClone(module);
              let memoryError;
              try { structuredClone(new WebAssembly.Memory({ initial: 1 })); } catch (e) { memoryError = e.name; }
              return [clone === module, clone instanceof WebAssembly.Module, new WebAssembly.Instance(clone).exports.f(), memoryError].join();
            }
            """);

        Assert.Equal("false,true,7,DataCloneError", result);
    }

    [Fact]
    public async Task StructuredClone_GetterThatClones_DoesNotAllowTheStorageOfTheModule()
    {
        var bytes = Wasm("(module)");
        var result = await RunAsync($$"""
            async () => {
              const values = { get first() { return structuredClone(1); }, module: new WebAssembly.Module({{bytes}}) };
              const clone = structuredClone(values);
              try { history.replaceState(values, ''); return 'stored'; } catch (e) { return [e.name, clone.module instanceof WebAssembly.Module].join(); }
            }
            """);

        Assert.Equal("DataCloneError,true", result);
    }

    [Fact]
    public async Task Namespace_IsNotDefinedWithoutRuntime()
    {
        Assert.Equal("undefined", await RunAsync("async () => typeof WebAssembly", withRuntime: false));
        Assert.Equal("undefined", await RunAsync("async () => typeof WebAssembly", features: new WebPlatformFeatures { WebAssemblyEnabled = false }));
        Assert.Equal("object", await RunAsync("async () => typeof WebAssembly"));
    }

    [Theory]
    [InlineData("WebAssembly.instantiate(bytes)")]
    [InlineData("WebAssembly.instantiate(new WebAssembly.Module(bytes))")]
    public async Task Timeout_InterruptsTheStartFunctionOfAnAsynchronousInstantiation(string script)
    {
        var bytes = Wasm("""(module (func $loop (loop $l (br $l))) (start $loop))""");
        using var test = new WebAssemblyTests(new TestScriptEngineOptions { Timeout = TimeSpan.FromMilliseconds(500) });
        var context = test._contexts.Create(new BrowsingContextOptions
        {
            ScriptEngine = test._engine,
            WebAssemblyRuntime = Runtime,
            UnhandledScriptError = (_, error) =>
            {
                lock (test._errors)
                {
                    test._errors.Add(error);
                }
            },
        });

        var document = context.Navigate("https://example.com/", _ => $"<script>const bytes = {bytes}; {script}.finally(() => document.title = 'settled');</script>");
        while (true)
        {
            await test._contexts.EventLoop.RunUntilIdleAsync(TestContext.Current.CancellationToken);
            lock (test._errors)
            {
                if (test._errors.Count > 0)
                    break;
            }

            await Task.Delay(1, TestContext.Current.CancellationToken);
        }

        Assert.Equal(JsTerminationReason.Timeout, Assert.IsType<JsTerminationException>(Assert.Single(test._errors).TerminationException).Reason);
        Assert.Equal("", document.Title);
    }

    [Fact]
    public async Task Timeout_InterruptsAnInfiniteLoop()
    {
        // The timeout is wall-clock time, which the next script can exceed too on a busy machine: it is only set while the
        // endless code runs
        var bytes = Wasm("""(module (func (export "loop") (loop $l (br $l))))""");
        using var test = new WebAssemblyTests(options: null);
        var engine = (JavaScriptScriptEngine)test._engine;
        var context = test._contexts.Create(new BrowsingContextOptions
        {
            ScriptEngine = engine,
            WebAssemblyRuntime = Runtime,
            ConsoleMessage = (_, _) => engine.Engine.Options.Timeout = TimeSpan.FromMilliseconds(500),
            UnhandledScriptError = (_, error) =>
            {
                engine.Engine.Options.Timeout = TestScriptEngines.DefaultTimeout;
                test._errors.Add(error);
            },
        });

        var document = context.Navigate("https://example.com/", _ => $"<script>const instance = new WebAssembly.Instance(new WebAssembly.Module({bytes})); console.log('endless'); instance.exports.loop();</script><script>document.title = 'after';</script>");
        await test._contexts.EventLoop.RunUntilIdleAsync(TestContext.Current.CancellationToken);
        Assert.Equal(JsTerminationReason.Timeout, Assert.IsType<JsTerminationException>(Assert.Single(test._errors).TerminationException).Reason);
        Assert.Equal("after", document.Title);
    }

    /// <summary>The memories that a module does not export are native memory, which the .NET counters do not measure.</summary>
    [Theory]
    [InlineData("""(module (memory 2048))""", "new WebAssembly.Instance(module)")]
    [InlineData("""(module (memory (export "m") 2048))""", "new WebAssembly.Instance(module)")]
    [InlineData("""(module (memory 320))""", "globalThis.instances = Array.from({ length: 10 }, () => new WebAssembly.Instance(module))")]
    [InlineData("""(module (memory 320))""", "await Promise.resolve(); for (let i = 0; i < 10; i++) new WebAssembly.Instance(module)")]
    [InlineData("""(module (memory 2048))""", "await WebAssembly.instantiate(module)")]
    [InlineData("""(module (memory 1) (func (export "f") (drop (memory.grow (i32.const 2048)))))""", "new WebAssembly.Instance(module).exports.f()")]
    [InlineData("""(module (memory 1) (func (export "f") (loop $l (br_if $l (i32.ne (memory.grow (i32.const 1)) (i32.const -1))))))""", "new WebAssembly.Instance(module).exports.f()")]
    public async Task MemoryLimit_CountsTheMemoriesOfTheModules(string text, string script)
    {
        using var test = new WebAssemblyTests(new TestScriptEngineOptions { MemoryLimit = 64 * 1024 * 1024 });
        var context = test._contexts.Create(new BrowsingContextOptions
        {
            ScriptEngine = test._engine,
            WebAssemblyRuntime = Runtime,
            UnhandledScriptError = (_, error) => test._errors.Add(error),
        });

        var document = context.Navigate("https://example.com/", _ => $$"""
            <script>
              (async () => {
                const module = new WebAssembly.Module({{Wasm(text)}});
                document.title = 'before';
                {{script}};
                document.title = 'done';
              })().catch(e => document.title = 'caught ' + e);
            </script>
            <script>document.documentElement.id = 'after';</script>
            """);
        await test._contexts.EventLoop.RunUntilIdleAsync(TestContext.Current.CancellationToken);
        var error = Assert.Single(test._errors);
        Assert.Equal(JsTerminationReason.MemoryLimit, Assert.IsType<JsTerminationException>(error.TerminationException ?? error.Error).Reason);
        Assert.NotEqual("done", document.Title);
        Assert.Equal("after", document.DocumentElement!.Id);
    }

    [Fact]
    public async Task MemoryLimit_AllowsTheMemoriesBelowIt()
    {
        using var test = new WebAssemblyTests(new TestScriptEngineOptions { MemoryLimit = 64 * 1024 * 1024 });
        var bytes = Wasm("""(module (memory 160) (func (export "f") (result i32) (drop (memory.grow (i32.const 320))) (memory.grow (i32.const 0))))""");
        Assert.Equal("480", await test.RunAsync($"async () => new WebAssembly.Instance(new WebAssembly.Module({bytes})).exports.f()"));
    }

    [Fact]
    public async Task MaxTotalMemorySize_LimitsAllTheMemoriesOfThePage()
    {
        using var runtime = new WasmWebAssemblyRuntime { MaxTotalMemorySize = 10 * 65536 };
        var bytes = Wasm("""(module (memory 4) (func (export "f") (param i32) (result i32) (memory.grow (local.get 0))))""");
        Assert.Equal("4 -1 RangeError RangeError", await RunAsync($$"""
            async () => {
              const module = new WebAssembly.Module({{bytes}});
              const instance = new WebAssembly.Instance(module);
              const result = [instance.exports.f(4), instance.exports.f(4)];
              for (const action of [() => new WebAssembly.Instance(module), () => new WebAssembly.Memory({ initial: 4 })]) {
                try { action(); result.push('no error'); } catch (e) { result.push(e.name); }
              }

              return result.join(' ');
            }
            """, runtime: runtime));
        Assert.Throws<ArgumentOutOfRangeException>(() => new WasmWebAssemblyRuntime { MaxTotalMemorySize = -1 });
    }

    [Fact]
    public void Store_DisposedByAHostFunction_IsDeletedAfterTheCall()
    {
        var module = Runtime.Compile(WasmEngine.WasmRuntime.WatToWasm("""
            (module
              (import "env" "f" (func $f (result i32)))
              (func (export "run") (result i32) (i32.add (call $f) (i32.const 1))))
            """), Site);
        using var store = Runtime.CreateStore(new NoInterruptHost());
        var hostFunction = store.CreateHostFunction(new WasmFunctionType([], [WasmValueType.I32]), hostFunction: null, (_, results) =>
        {
            store.Dispose();
            results[0] = WasmValue.FromI32(41);
        });
        var run = (WasmFunction)store.Instantiate(module, [hostFunction]).Exports[0].Value;

        var results = new WasmValue[1];
        run.Invoke([], results);
        Assert.Equal(42, results[0].I32);
        Assert.Throws<ObjectDisposedException>(() => run.Invoke([], results));
        Assert.Throws<ObjectDisposedException>(() => store.CreateGlobal(new WasmGlobalType(WasmValueType.I32, mutable: false), WasmValue.FromI32(0)));
    }

    [Fact]
    public void Table_WhenItCannotGrow_KeepsItsElements()
    {
        // A table has at most 10,000,000 elements (the limit of the JavaScript API of the browsers)
        using var runtime = new WasmWebAssemblyRuntime();
        using var store = runtime.CreateStore(new NoInterruptHost());
        var table = store.CreateTable(new WasmTableType(WasmValueType.ExternRef, minimum: 0, maximum: null, is64: false), WasmValue.Null);
        var first = new WasmHostReference(new object());
        table.Grow(1, WasmValue.FromReference(first));

        var exception = Assert.Throws<WasmAllocationException>(() => table.Grow(10_000_000, WasmValue.FromReference(new WasmHostReference(new object()))));
        Assert.Equal("The table cannot grow", exception.Message);
        Assert.Same(first, table.Get(0).Reference);
        Assert.Equal(1UL, table.Size);

        table.Set(0, WasmValue.Null);
        Assert.Null(table.Get(0).Reference);
    }

    private sealed class NoInterruptHost : IWasmHost
    {
        public void CheckInterrupt()
        {
        }

        public void CountNativeMemory(long byteCount)
        {
        }

        public WasmSharedMemoryBytes CreateSharedMemoryBytes(ulong byteLength, ulong capacity) => throw new WasmAllocationException("The host cannot create a shared memory");
    }

    // The legacy exception handling instructions, which the toolchains still emit (Emscripten), are supported by the
    // engine
    private const string LegacyExceptionHandlingModule = """
        (module
          (type $s (struct (field i32)))
          (tag $e (export "e") (param i32))
          (tag $f (param i64 i64))
          (import "env" "fail" (func $fail))
          (func (export "catchValue") (result i32)
            try (result i32)
              i32.const 41
              throw $e
            catch $e
              i32.const 1
              i32.add
            end)
          (func (export "catchClauses") (result i64)
            try (result i64)
              i64.const 2
              i64.const 40
              throw $f
            catch $e
              drop
              i64.const -1
            catch $f
              i64.add
            catch_all
              i64.const -2
            end)
          (func (export "catchJavaScript") (result i32)
            try (result i32)
              call $fail
              i32.const 0
            catch $e
            catch_all
              i32.const 42
            end)
          (func (export "rethrowJavaScript")
            try
              call $fail
            catch_all
              rethrow 0
            end)
          (func (export "rethrowOuter")
            try
              i32.const 1
              throw $e
            catch $e
              drop
              try
                i32.const 2
                throw $e
              catch $e
                drop
                rethrow 1
              end
            end)
          (func (export "delegateOuter") (result i32)
            try (result i32)
              try (result i32)
                try (result i32)
                  i32.const 7
                  throw $e
                delegate 1
              catch $e
                drop
                i32.const -1
              end
            catch $e
              i32.const 100
              i32.add
            end)
          (func (export "delegateToCaller") (result i32)
            try (result i32)
              try (result i32)
                i32.const 3
                throw $e
              delegate 1
            catch $e
              drop
              i32.const -1
            end)
          (func (export "delegateFromHandler") (result i32)
            try (result i32)
              try (result i32)
                i32.const 1
                throw $e
              catch $e
                drop
                try (result i32)
                  i32.const 2
                  throw $e
                delegate 0
              end
            catch $e
              i32.const 10
              i32.mul
            end)
          (func (export "delegateFromLoop") (result i32) (local i32)
            try (result i32)
              loop
                local.get 0
                i32.const 1
                i32.add
                local.tee 0
                i32.const 3
                i32.lt_u
                br_if 0
                try
                  local.get 0
                  throw $e
                delegate 0
              end
              i32.const -1
            catch $e
            end)
          (func (export "delegateFromElse") (param i32) (result i32)
            try (result i32)
              local.get 0
              if (result i32)
                i32.const 1
              else
                try (result i32)
                  i32.const 5
                  throw $e
                delegate 0
              end
            catch $e
              i32.const 1000
              i32.add
            end)
          (func (export "branches") (param i32) (result i32)
            local.get 0
            try (param i32) (result i32)
              i32.const 1
              i32.add
              local.get 0
              i32.eqz
              br_if 0
              throw $e
            catch $e
              i32.const 100
              i32.add
              br 0
            end)
          (func (export "noHandler") (result i32)
            try (result i32)
              i32.const 9
            end)
          (func (export "otherInstructions") (param i32) (result i32)
            try (result i32)
              block $b1
                block $b0
                  local.get 0
                  br_table $b0 $b1 $b1
                end
                block $h (result i32)
                  try_table (catch $e $h)
                    i32.const 10
                    throw $e
                  end
                  unreachable
                end
                v128.const i32x4 1 2 3 4
                i32x4.extract_lane 2
                i32.add
                throw $e
              end
              block $cast (result (ref $s))
                i32.const 20
                struct.new $s
                br_on_cast $cast (ref $s) (ref $s)
                unreachable
              end
              struct.get $s 0
              throw $e
            catch $e
              i32.const 100
              i32.add
            end))
        """;

    [Fact]
    public async Task LegacyExceptionHandling_IsSupported()
    {
        var bytes = Wasm(LegacyExceptionHandlingModule);
        var result = await RunAsync($$"""
            async () => {
              const failure = new Error('failure');
              const { instance } = await WebAssembly.instantiate({{bytes}}, { env: { fail: () => { throw failure; } } });
              const x = instance.exports;
              const thrown = f => {
                try { f(); return 'none'; }
                catch (e) { return e === failure ? 'failure' : e instanceof WebAssembly.Exception && e.is(x.e) ? 'e:' + e.getArg(x.e, 0) : String(e); }
              };
              return [x.catchValue(), x.catchClauses(), x.catchJavaScript(), thrown(x.rethrowJavaScript), thrown(x.rethrowOuter),
                x.delegateOuter(), thrown(x.delegateToCaller), x.delegateFromHandler(), x.delegateFromLoop(), x.delegateFromElse(0),
                x.delegateFromElse(1), x.branches(0), x.branches(5), x.noHandler(), x.otherInstructions(0), x.otherInstructions(1),
                WebAssembly.validate({{bytes}})].join();
            }
            """);

        Assert.Equal("42,42,42,failure,e:1,107,e:3,20,3,1005,1,1,106,9,113,120,true", result);
    }

    [Fact]
    public async Task LegacyExceptionHandling_InvalidModulesAreRejected()
    {
        // The handlers and the code of a delegate target leave a value in a try or a block without result
        var invalidHandler = Wasm("(module (tag $e) (func try catch $e i32.const 1 catch_all end))");
        var invalidLastHandler = Wasm("(module (tag $e) (func try catch $e catch_all i32.const 1 end))");
        var invalidDelegateTarget = Wasm("(module (tag $e) (func block i32.const 1 try delegate 0 end))");
        var valid = Wasm("(module (tag $e) (func try catch $e catch_all end block try delegate 0 end))");
        var result = await RunAsync($$"""
            async () => [WebAssembly.validate({{invalidHandler}}), WebAssembly.validate({{invalidLastHandler}}),
              WebAssembly.validate({{invalidDelegateTarget}}), WebAssembly.validate({{valid}})].join()
            """);

        Assert.Equal("false,false,false,true", result);
    }

    [Fact]
    public async Task Documentation_WebAssembly()
    {
        #region WebPlatformWasm_RunModules
        using var runtime = new WasmWebAssemblyRuntime(); // can be shared by the browsing contexts
        using var engine = new JavaScriptScriptEngine();
        using var context = new BrowsingContext(new BrowsingContextOptions
        {
            ScriptEngine = engine,
            WebAssemblyRuntime = runtime,
        });

        var document = await context.NavigateAsync("https://example.com/", _ => """
            <output></output>
            <script>
              // (module (func (export "add") (param i32 i32) (result i32) local.get 0 local.get 1 i32.add))
              const bytes = new Uint8Array([0, 97, 115, 109, 1, 0, 0, 0, 1, 7, 1, 96, 2, 127, 127, 1, 127, 3, 2, 1, 0,
                7, 7, 1, 3, 97, 100, 100, 0, 0, 10, 9, 1, 7, 0, 32, 0, 32, 1, 106, 11]);
              WebAssembly.instantiate(bytes).then(({ instance }) => {
                document.querySelector('output').textContent = instance.exports.add(2, 3);
              });
            </script>
            """);
        await context.EventLoop.RunUntilIdleAsync();

        Assert.Equal("5", document.QuerySelector("output")!.TextContent);
        #endregion
    }

    [Fact]
    public async Task Documentation_WebAssemblyModuleCache()
    {
        #region WebPlatformWasm_ModuleCache
        // Share the runtime between the pages: it keeps the modules it compiled (16 MiB of binaries by default), so the next
        // pages of the same site that load a large module, such as the runtime of .NET, do not compile it again
        using var runtime = new WasmWebAssemblyRuntime { ModuleCacheCapacity = 64 * 1024 * 1024 };
        using var engine = new JavaScriptScriptEngine();

        foreach (var (a, b) in new[] { (2, 3), (4, 5) })
        {
            using var context = new BrowsingContext(new BrowsingContextOptions
            {
                ScriptEngine = engine,
                WebAssemblyRuntime = runtime,
            });

            var document = await context.NavigateAsync("https://example.com/", _ => $$"""
                <output></output>
                <script>
                  // (module (func (export "add") (param i32 i32) (result i32) local.get 0 local.get 1 i32.add))
                  const bytes = new Uint8Array([0, 97, 115, 109, 1, 0, 0, 0, 1, 7, 1, 96, 2, 127, 127, 1, 127, 3, 2, 1, 0,
                    7, 7, 1, 3, 97, 100, 100, 0, 0, 10, 9, 1, 7, 0, 32, 0, 32, 1, 106, 11]);
                  WebAssembly.instantiate(bytes).then(({ instance }) => {
                    document.querySelector('output').textContent = instance.exports.add({{a}}, {{b}});
                  });
                </script>
                """);
            await context.EventLoop.RunUntilIdleAsync();

            Assert.Equal((a + b).ToString(System.Globalization.CultureInfo.InvariantCulture), document.QuerySelector("output")!.TextContent);
        }
        #endregion
    }

    /// <summary>The partition of the modules that the tests compile without a page.</summary>
    private const string Site = "https://example.com";

    /// <summary>A module whose binary is large enough to be kept by the module cache (a data segment of 1,100 bytes).</summary>
    private static string LargeModule(string fields) => "(module (memory 1) (data (i32.const 0) \"" + new string('a', 1100) + "\") " + fields + ")";

    [Fact]
    public async Task ModuleCache_TheRealmsShareTheCompiledModuleButNotTheModuleObjects()
    {
        using var runtime = new WasmWebAssemblyRuntime();
        var module = Wasm(LargeModule("""(func (export "add") (param i32 i32) (result i32) local.get 0 local.get 1 i32.add)"""));
        var script = $$"""
            async () => {
              const first = new WebAssembly.Module({{module}});
              const second = await WebAssembly.compile({{module}});
              const { instance } = await WebAssembly.instantiate({{module}});
              return [first === second, first instanceof WebAssembly.Module, new WebAssembly.Instance(first).exports.add(1, 2), instance.exports.add(3, 4)].join();
            }
            """;

        Assert.Equal("false,true,3,7", await RunAsync(script, runtime: runtime));
        Assert.Equal("false,true,3,7", await RunAsync(script, runtime: runtime));
        Assert.Equal(1, runtime.ModuleCache.Count);
    }

    [Fact]
    public void ModuleCache_SameBytesGiveTheSameCompiledModule()
    {
        using var runtime = new WasmWebAssemblyRuntime();
        var bytes = WasmEngine.WasmRuntime.WatToWasm(LargeModule("""(func (export "f") (result i32) i32.const 1)"""));
        var other = WasmEngine.WasmRuntime.WatToWasm(LargeModule("""(func (export "f") (result i32) i32.const 2)"""));

        var first = (AdapterModule)runtime.Compile(bytes, Site);
        var second = (AdapterModule)runtime.Compile([.. bytes], Site);
        var third = (AdapterModule)runtime.Compile(other, Site);

        Assert.NotSame(first, second);
        Assert.Same(first.Value, second.Value);
        Assert.NotSame(first.Value, third.Value);
        Assert.Equal(2, runtime.ModuleCache.Count);
        Assert.Equal(bytes.Length + other.Length, runtime.ModuleCache.Size);

        runtime.Dispose();
        Assert.Equal(0, runtime.ModuleCache.Count);
    }

    [Fact]
    public async Task ModuleCache_OnlyThePagesOfTheSameSiteShareTheModules()
    {
        using var runtime = new WasmWebAssemblyRuntime();
        var module = Wasm(LargeModule("""(func (export "f") (result i32) i32.const 1)"""));
        var compile = $"async () => new WebAssembly.Module({module}) instanceof WebAssembly.Module";

        Assert.Equal("true", await RunAsync(compile, runtime: runtime, url: "https://a.example.com/"));
        Assert.Equal("true", await RunAsync(compile, runtime: runtime, url: "https://b.example.com:8080/page"));
        Assert.Equal(1, runtime.ModuleCache.Count);

        Assert.Equal("true", await RunAsync(compile, runtime: runtime, url: "https://example.org/"));
        Assert.Equal(2, runtime.ModuleCache.Count);

        Assert.Equal("true", await RunAsync(compile, runtime: runtime, url: "http://a.example.com/"));
        Assert.Equal(3, runtime.ModuleCache.Count);

        // The origin of a sandboxed frame is opaque: it does not share the modules of the page that embeds it
        var frame = $$"""
            async () => {
              const frame = document.createElement('iframe');
              frame.srcdoc = `<script>new WebAssembly.Module({{module}})<` + `/script>`;
              frame.sandbox = 'allow-scripts';
              document.documentElement.append(frame);
              await new Promise(resolve => frame.onload = resolve);
              return true;
            }
            """;
        Assert.Equal("true", await RunAsync(frame, runtime: runtime, url: "https://example.org/"));
        Assert.Equal(4, runtime.ModuleCache.Count);
    }

    [Fact]
    public void ModuleCache_ThePartitionsDoNotShareTheModules()
    {
        using var runtime = new WasmWebAssemblyRuntime();
        var bytes = WasmEngine.WasmRuntime.WatToWasm(LargeModule("""(func (export "f"))"""));

        var first = ((AdapterModule)runtime.Compile(bytes, Site)).Value;
        Assert.NotSame(first, ((AdapterModule)runtime.Compile(bytes, "https://example.org")).Value);
        Assert.Same(first, ((AdapterModule)runtime.Compile(bytes, Site)).Value);
        Assert.Equal(2, runtime.ModuleCache.Count);
        Assert.Equal(bytes.Length * 2, runtime.ModuleCache.Size);
    }

    [Fact]
    public void ModuleCache_MemoryCapacity_RemovesTheLeastRecentlyUsedModules()
    {
        // The compiled modules use much more memory than their binaries
        static byte[] Module(string name) => WasmEngine.WasmRuntime.WatToWasm("(module " + string.Concat(Enumerable.Repeat("(func)", 2000)) + $"(func (export \"{name}\")))");
        var a = Module("a");
        var b = Module("b");
        long memorySize;
        using (var defaults = new WasmWebAssemblyRuntime())
        {
            memorySize = ((AdapterModule)defaults.Compile(a, Site)).Value.EstimatedMemorySize;
            Assert.Equal(memorySize, defaults.ModuleCache.MemorySize);
            Assert.True(memorySize > a.Length * 4);
            Assert.Equal(WasmWebAssemblyRuntime.DefaultModuleCacheMemoryCapacity, defaults.ModuleCacheMemoryCapacity);
        }

        using var runtime = new WasmWebAssemblyRuntime { ModuleCacheMemoryCapacity = memorySize * 3 / 2, ModuleCacheCapacity = 1024 * 1024 };
        Assert.Equal(memorySize * 3 / 2, runtime.ModuleCacheMemoryCapacity);
        _ = runtime.Compile(a, Site);
        var moduleB = ((AdapterModule)runtime.Compile(b, Site)).Value;
        Assert.Equal(1, runtime.ModuleCache.Count);
        Assert.Equal(moduleB.EstimatedMemorySize, runtime.ModuleCache.MemorySize);
        Assert.Same(moduleB, ((AdapterModule)runtime.Compile(b, Site)).Value);

        using var small = new WasmWebAssemblyRuntime { ModuleCacheMemoryCapacity = memorySize / 2 };
        _ = small.Compile(a, Site);
        Assert.Equal(0, small.ModuleCache.Count);

        Assert.Throws<ArgumentOutOfRangeException>(() =>
        {
            using var negative = new WasmWebAssemblyRuntime { ModuleCacheMemoryCapacity = -1 };
        });
    }

    [Fact]
    public void ModuleCache_SmallModulesAreNotCached()
    {
        using var runtime = new WasmWebAssemblyRuntime();
        var bytes = WasmEngine.WasmRuntime.WatToWasm("""(module (func (export "f") (result i32) i32.const 1))""");

        Assert.NotSame(((AdapterModule)runtime.Compile(bytes, Site)).Value, ((AdapterModule)runtime.Compile(bytes, Site)).Value);
        Assert.Equal(0, runtime.ModuleCache.Count);
    }

    [Fact]
    public void ModuleCache_InvalidModulesAreNotCached()
    {
        using var runtime = new WasmWebAssemblyRuntime();
        var bytes = WasmEngine.WasmRuntime.WatToWasm(LargeModule("""(func (export "f"))"""))[..^1];

        Assert.Throws<WasmCompileException>(() => runtime.Compile(bytes, Site));
        Assert.Throws<WasmCompileException>(() => runtime.Compile(bytes, Site));
        Assert.Equal(0, runtime.ModuleCache.Count);
    }

    [Fact]
    public void ModuleCache_Capacity_RemovesTheLeastRecentlyUsedModules()
    {
        var a = WasmEngine.WasmRuntime.WatToWasm(LargeModule("""(func (export "a"))"""));
        var b = WasmEngine.WasmRuntime.WatToWasm(LargeModule("""(func (export "b"))"""));
        var c = WasmEngine.WasmRuntime.WatToWasm(LargeModule("""(func (export "c"))"""));
        Assert.Equal(a.Length, b.Length);
        Assert.Equal(a.Length, c.Length);
        using var runtime = new WasmWebAssemblyRuntime { ModuleCacheCapacity = a.Length * 2 };

        var moduleA = ((AdapterModule)runtime.Compile(a, Site)).Value;
        var moduleB = ((AdapterModule)runtime.Compile(b, Site)).Value;
        Assert.Same(moduleA, ((AdapterModule)runtime.Compile(a, Site)).Value); // a is now the most recently used module
        _ = runtime.Compile(c, Site); // removes b

        Assert.Equal(2, runtime.ModuleCache.Count);
        Assert.Equal(a.Length * 2, runtime.ModuleCache.Size);
        Assert.Same(moduleA, ((AdapterModule)runtime.Compile(a, Site)).Value);
        Assert.NotSame(moduleB, ((AdapterModule)runtime.Compile(b, Site)).Value);
    }

    [Fact]
    public void ModuleCache_ModulesLargerThanTheCapacityAreNotCached()
    {
        var bytes = WasmEngine.WasmRuntime.WatToWasm(LargeModule("""(func (export "f"))"""));
        using var runtime = new WasmWebAssemblyRuntime { ModuleCacheCapacity = bytes.Length - 1 };
        using var disabled = new WasmWebAssemblyRuntime { ModuleCacheCapacity = 0 };
        using var defaults = new WasmWebAssemblyRuntime();

        Assert.NotSame(((AdapterModule)runtime.Compile(bytes, Site)).Value, ((AdapterModule)runtime.Compile(bytes, Site)).Value);
        Assert.NotSame(((AdapterModule)disabled.Compile(bytes, Site)).Value, ((AdapterModule)disabled.Compile(bytes, Site)).Value);
        Assert.Equal(0, runtime.ModuleCache.Count);
        Assert.Equal(0, disabled.ModuleCache.Count);
        Assert.Equal(WasmWebAssemblyRuntime.DefaultModuleCacheCapacity, defaults.ModuleCacheCapacity);
        Assert.Throws<ArgumentOutOfRangeException>(() =>
        {
            using var negative = new WasmWebAssemblyRuntime { ModuleCacheCapacity = -1 };
        });
    }

    [Fact]
    public async Task Documentation_WebAssemblyModuleScripts()
    {
        #region WebPlatformWasm_ModuleScripts
        using var runtime = new WasmWebAssemblyRuntime();
        using var engine = new JavaScriptScriptEngine();
        using var context = new BrowsingContext(new BrowsingContextOptions
        {
            ScriptEngine = engine,
            WebAssemblyRuntime = runtime,
        });

        var document = await context.NavigateAsync("https://example.com/", _ => """
            <output></output>
            <script type="module">
              // A response whose MIME type is application/wasm (a data: URL here) is a WebAssembly module:
              // (module (func (export "add") (param i32 i32) (result i32) local.get 0 local.get 1 i32.add))
              import { add } from "data:application/wasm;base64,AGFzbQEAAAABBwFgAn9/AX8DAgEABwcBA2FkZAAACgkBBwAgACABags=";

              // A source phase import gives the compiled WebAssembly.Module, without instantiating it
              import source addModule from "data:application/wasm;base64,AGFzbQEAAAABBwFgAn9/AX8DAgEABwcBA2FkZAAACgkBBwAgACABags=";

              const { exports } = new WebAssembly.Instance(addModule);
              document.querySelector('output').textContent = add(2, 3) + ' ' + exports.add(4, 5);
            </script>
            """);
        await context.EventLoop.RunUntilIdleAsync();

        Assert.Equal("5 9", document.QuerySelector("output")!.TextContent);
        #endregion
    }

    [Fact]
    public void SharedMemoryWaiters_AsyncWaitsAreLimitedPerAgent()
    {
        using var memory = new BlockingSharedMemory();
        var waiters = new WasmSharedMemoryWaiters(memory);
        using var agent = new CancellationTokenSource();
        using var otherAgent = new CancellationTokenSource();
        var completions = 0;
        try
        {
            for (var i = 0; i < WasmSharedMemoryWaiters.MaxAsyncWaitsPerAgent; i++)
            {
                Assert.True(waiters.WaitAsync(0, 0, 4, timeout: null, _ => Interlocked.Increment(ref completions), agent.Token));
            }

            // The agent cannot add more waits, but the other agents still can
            Assert.False(waiters.WaitAsync(0, 0, 4, timeout: null, _ => { }, agent.Token));
            Assert.True(waiters.WaitAsync(0, 0, 4, timeout: null, _ => Interlocked.Increment(ref completions), otherAgent.Token));
        }
        finally
        {
            agent.Cancel();
            otherAgent.Cancel();
            memory.ReleaseAll();
        }

        // The waits of a stopped agent end, and free their places
        var stopwatch = System.Diagnostics.Stopwatch.StartNew();
        while (Volatile.Read(ref completions) < WasmSharedMemoryWaiters.MaxAsyncWaitsPerAgent + 1)
        {
            Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds(30), "The waits did not end");
            Thread.Sleep(10);
        }
    }

    /// <summary>A shared memory whose waits block until they time out or the memory is notified.</summary>
    private sealed class BlockingSharedMemory : WasmMemory, IDisposable
    {
        private readonly ManualResetEventSlim _released = new();

        public override WasmMemoryType Type { get; } = new(minimum: 1, maximum: 1, is64: false, shared: true);

        public override byte[] Data => throw new NotSupportedException();

        public override ulong Size => 1;

        public override ulong Grow(ulong delta) => throw new NotSupportedException();

        public void ReleaseAll() => _released.Set();

        public void Dispose() => _released.Dispose();

        public override uint AtomicNotify(ulong address, uint count)
        {
            _released.Set();
            return 0;
        }

        public override WasmWaitResult AtomicWait(ulong address, long expected, int size, TimeSpan? timeout, WasmWaitSignal? signal = null)
        {
            signal?.Attach(static () => true);
            return _released.Wait(timeout ?? System.Threading.Timeout.InfiniteTimeSpan) ? WasmWaitResult.Ok : WasmWaitResult.TimedOut;
        }
    }

    [Fact]
    public async Task Documentation_WebAssemblySharedMemory()
    {
        #region WebPlatformWasm_SharedMemory
        using var runtime = new WasmWebAssemblyRuntime();
        using var engine = new JavaScriptScriptEngine();
        using var context = new BrowsingContext(new BrowsingContextOptions
        {
            ScriptEngine = engine,
            WebAssemblyRuntime = runtime,
        });

        var document = await context.NavigateAsync("https://example.com/", _ => """
            <output></output>
            <script>
              // (module (import "env" "memory" (memory 1 1 shared))
              //   (func (export "add") (param i32 i32) (result i32) (i32.atomic.rmw.add (local.get 0) (local.get 1))))
              const bytes = new Uint8Array([0, 97, 115, 109, 1, 0, 0, 0, 1, 7, 1, 96, 2, 127, 127, 1, 127, 2, 16, 1, 3, 101,
                110, 118, 6, 109, 101, 109, 111, 114, 121, 2, 3, 1, 1, 3, 2, 1, 0, 7, 7, 1, 3, 97, 100, 100, 0, 0, 10, 12, 1,
                10, 0, 32, 0, 32, 1, 254, 30, 2, 0, 11]);
              const memory = new WebAssembly.Memory({ initial: 1, maximum: 1, shared: true });
              WebAssembly.instantiate(bytes, { env: { memory } }).then(({ instance }) => {
                const counter = new Int32Array(memory.buffer); // a SharedArrayBuffer: postMessage() shares it with the workers
                Atomics.store(counter, 0, 40);
                instance.exports.add(0, 2);
                document.querySelector('output').textContent = Atomics.load(counter, 0);
              });
            </script>
            """);
        await context.EventLoop.RunUntilIdleAsync();

        Assert.Equal("42", document.QuerySelector("output")!.TextContent);
        #endregion
    }
}
