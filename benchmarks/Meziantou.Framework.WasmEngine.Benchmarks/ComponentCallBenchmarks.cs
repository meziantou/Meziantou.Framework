using BenchmarkDotNet.Attributes;
using Meziantou.Framework.WasmEngine.Components;

namespace Meziantou.Framework.WasmEngine.Benchmarks;

/// <summary>Calls the functions of a component from .NET: the canonical ABI lowers the arguments and lifts the results.</summary>
[MemoryDiagnoser]
public class ComponentCallBenchmarks
{
    private const int ListLength = 1000;

    private WasmRuntime? _runtime;
    private WasmStore? _store;
    private ComponentFunction? _lowerListU32;
    private ComponentFunction? _liftListU32;
    private ComponentFunction? _echoString;
    private ComponentFunction? _addU32;
    private ComponentValue[] _list = [];
    private ComponentValue[] _string = [];
    private ComponentValue[] _integers = [];

    [GlobalSetup]
    public void Setup()
    {
        _runtime = new WasmRuntime();

        // The realloc of the component always returns the same address: the lists of the calls overwrite each other
        var component = _runtime.CompileComponent(WasmRuntime.WatToWasm($$"""
            (component
              (core module $M
                (memory (export "memory") 1)
                (func (export "realloc") (param i32 i32 i32 i32) (result i32)
                  (i32.const 1024))
                (func (export "lower") (param $pointer i32) (param $length i32) (result i32)
                  (local.get $length))
                (func (export "lift") (result i32)
                  (i32.store (i32.const 0) (i32.const 1024))
                  (i32.store (i32.const 4) (i32.const {{ListLength}}))
                  (i32.const 0))
                (func (export "echo") (param $pointer i32) (param $length i32) (result i32)
                  (i32.store (i32.const 0) (local.get $pointer))
                  (i32.store (i32.const 4) (local.get $length))
                  (i32.const 0))
                (func (export "add") (param i32 i32) (result i32)
                  (i32.add (local.get 0) (local.get 1))))
              (core instance $m (instantiate $M))
              (func (export "lower") (param "value" (list u32)) (result u32)
                (canon lift (core func $m "lower") (memory (core memory $m "memory")) (realloc (core func $m "realloc"))))
              (func (export "lift") (result (list u32))
                (canon lift (core func $m "lift") (memory (core memory $m "memory"))))
              (func (export "echo") (param "value" string) (result string)
                (canon lift (core func $m "echo") (memory (core memory $m "memory")) (realloc (core func $m "realloc"))))
              (func (export "add") (param "left" u32) (param "right" u32) (result u32)
                (canon lift (core func $m "add"))))
            """));

        _store = _runtime.CreateStore();
        var instance = _store.InstantiateComponent(component);
        _lowerListU32 = instance.GetFunction("lower")!;
        _liftListU32 = instance.GetFunction("lift")!;
        _echoString = instance.GetFunction("echo")!;
        _addU32 = instance.GetFunction("add")!;
        _string = [ComponentValue.FromString("Hello, World!")];
        _integers = [ComponentValue.FromU32(1), ComponentValue.FromU32(2)];
        _list = [ComponentValue.FromList(Enumerable.Range(0, ListLength).Select(value => ComponentValue.FromU32((uint)value)))];
    }

    [GlobalCleanup]
    public void Cleanup()
    {
        _store?.Dispose();
        _runtime?.Dispose();
    }

    [Benchmark]
    public ComponentValue? LowerListU32() => _lowerListU32!.Call(_list);

    [Benchmark]
    public ComponentValue? LiftListU32() => _liftListU32!.Call();

    [Benchmark]
    public ComponentValue? EchoString() => _echoString!.Call(_string);

    [Benchmark]
    public ComponentValue? AddU32() => _addU32!.Call(_integers);
}
