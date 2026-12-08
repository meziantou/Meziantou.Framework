using System.Text;
using BenchmarkDotNet.Attributes;
using Meziantou.Framework.WasmEngine.Components;

namespace Meziantou.Framework.WasmEngine.Benchmarks;

/// <summary>Passes a string of the host to a component: the canonical ABI lowers it into the memory of the component.</summary>
[MemoryDiagnoser]
public class ComponentStringBenchmarks
{
    private WasmRuntime? _runtime;
    private WasmStore? _store;
    private ComponentFunction? _function;
    private ComponentValue[] _arguments = [];

    [Params("utf8", "utf16", "latin1+utf16")]
    public string Encoding { get; set; } = "";

    [Params("ascii", "non-ascii")]
    public string Text { get; set; } = "";

    [Params(16, 1024, 65536)]
    public int Length { get; set; }

    [GlobalSetup]
    public void Setup()
    {
        _runtime = new WasmRuntime();

        // The realloc of the component always returns the same address: the strings of the calls overwrite each other
        var component = _runtime.CompileComponent(WasmRuntime.WatToWasm($$"""
            (component
              (core module $M
                (memory (export "memory") 4)
                (func (export "realloc") (param i32 i32 i32 i32) (result i32)
                  (i32.const 1024))
                (func (export "length") (param $pointer i32) (param $length i32) (result i32)
                  (local.get $length)))
              (core instance $m (instantiate $M))
              (func (export "length") (param "value" string) (result u32)
                (canon lift (core func $m "length") (memory (core memory $m "memory")) (realloc (core func $m "realloc")) string-encoding={{Encoding}})))
            """));

        _store = _runtime.CreateStore();
        _function = _store.InstantiateComponent(component).GetFunction("length")!;

        // The non-ASCII text contains Latin-1 characters and characters outside of Latin-1
        var pattern = Text == "ascii" ? "Hello, World! " : "Hello, wörld € ";
        var text = new StringBuilder(Length);
        while (text.Length < Length)
        {
            text.Append(pattern);
        }

        _arguments = [ComponentValue.FromString(text.ToString(0, Length))];
    }

    [GlobalCleanup]
    public void Cleanup()
    {
        _store?.Dispose();
        _runtime?.Dispose();
    }

    [Benchmark]
    public ComponentValue? Call() => _function!.Call(_arguments);
}
