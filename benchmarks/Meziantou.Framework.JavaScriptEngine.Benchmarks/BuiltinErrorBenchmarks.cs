using BenchmarkDotNet.Attributes;

namespace Meziantou.Framework.JavaScriptEngine.Benchmarks;

/// <summary>
/// The cost of an error that a built-in function throws and that the script catches (the time is the one of an error).
/// <c>Throw</c> is the reference: an error thrown by a JavaScript function, without a .NET exception.
/// </summary>
[MemoryDiagnoser]
public class BuiltinErrorBenchmarks
{
    private const int ErrorCount = 1000;

    private JsEngine? _engine;
    private JsValue _run;

    [Params("Throw", "JsonParse", "JsonParseNested", "DecodeUri", "BigInt", "RegExp", "ToFixed", "ToISOString", "Reduce", "ArrayLength", "DefineProperty", "NotConstructor", "ForwardedCall")]
    public string Error { get; set; } = "";

    [GlobalSetup]
    public void Setup()
    {
        _engine = new JsEngine();
        var realm = _engine.CreateRealm();
        var statement = Error switch
        {
            "Throw" => "fail()",
            "JsonParse" => "JSON.parse('{')",
            "JsonParseNested" => """JSON.parse('{"a":[1,2,{"b":tru}]}')""",
            "DecodeUri" => "decodeURIComponent('%')",
            "BigInt" => "BigInt('1x')",
            "RegExp" => "new RegExp('(')",
            "ToFixed" => "(1).toFixed(101)",
            "ToISOString" => "invalidDate.toISOString()",
            "Reduce" => "[].reduce(add)",
            "ArrayLength" => "new Array(-1)",
            "DefineProperty" => "Object.defineProperty(frozen, 'x', descriptor)",
            "NotConstructor" => "new add(1)",
            "ForwardedCall" => "Number.prototype.toFixed.call(1, 101)",
            _ => throw new InvalidOperationException("Unknown error " + Error),
        };
        realm.Execute($$"""
            function fail() { throw new SyntaxError('Invalid value'); }
            const add = (a, b) => a + b;
            const invalidDate = new Date(NaN);
            const frozen = Object.freeze({});
            const descriptor = { value: 1 };
            function run() {
                let count = 0;
                for (let i = 0; i < {{ErrorCount}}; i++) {
                    try { {{statement}}; } catch { count++; }
                }

                if (count !== {{ErrorCount}}) throw new Error('No error');
            }
            """);
        using var scope = _engine.Enter();
        _run = realm.GlobalObject.GetProperty("run");
    }

    [GlobalCleanup]
    public void Cleanup() => _engine?.Dispose();

    [Benchmark(OperationsPerInvoke = ErrorCount)]
    public void CatchError() => _engine!.Call(_run, JsValue.Undefined);
}
