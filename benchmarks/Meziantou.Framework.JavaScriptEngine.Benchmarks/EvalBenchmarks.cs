using BenchmarkDotNet.Attributes;

namespace Meziantou.Framework.JavaScriptEngine.Benchmarks;

/// <summary>
/// Runs eval in a loop: each call compiles a new script whose bytecode is the same as the previous ones (only the
/// constants differ), as the test262 tests that eval every code unit, or a script whose bytecode differs
/// (DistinctBytecode). With <see cref="Compiled"/>, every script is compiled to .NET code on its first run
/// (<see cref="JsEngineOptions.CompilationThreshold"/> = 1).
/// </summary>
[MemoryDiagnoser]
public class EvalBenchmarks
{
    private JsEngine? _engine;
    private JsValue _run;

    [Params(false, true)]
    public bool Compiled { get; set; }

    [Params("RegExp", "Expression", "DistinctBytecode")]
    public string Code { get; set; } = "";

    [GlobalSetup]
    public void Setup()
    {
        _engine = new JsEngine(new JsEngineOptions { EnableCompilation = Compiled, CompilationThreshold = 1 });
        var realm = _engine.CreateRealm();
        realm.Execute(Code switch
        {
            "RegExp" => """
                function run() {
                  var count = 0;
                  for (var i = 0; i < 100; i++) {
                    if (eval("/" + String.fromCharCode(97 + (i % 26)) + "/").source.length === 1) count++;
                  }
                  return count;
                }
                """,
            "Expression" => """
                function run() {
                  var total = 0;
                  for (var i = 0; i < 100; i++) {
                    total += eval("var x = '" + i + "'.length; for (var j = 0; j < 3; j++) x += j; x * 2");
                  }
                  return total;
                }
                """,

            // The integers are operands of the instructions: each script has its own bytecode
            _ => """
                function run() {
                  var total = 0;
                  for (var i = 0; i < 100; i++) {
                    total += eval("var x = " + i + "; for (var j = 0; j < 3; j++) x += j; x * 2");
                  }
                  return total;
                }
                """,
        });
        using var scope = _engine.Enter();
        _run = realm.GlobalObject.GetProperty("run");
    }

    [GlobalCleanup]
    public void Cleanup()
    {
        _engine?.Dispose();
    }

    [Benchmark(OperationsPerInvoke = 100)]
    public JsValue Eval() => _engine!.Call(_run, JsValue.Undefined);
}
