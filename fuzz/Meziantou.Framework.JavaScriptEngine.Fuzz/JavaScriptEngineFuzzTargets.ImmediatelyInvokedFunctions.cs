using Meziantou.Framework.Fuzzing;

namespace Meziantou.Framework.JavaScriptEngine.Fuzz;

/// <summary>
/// The functions that are immediately invoked are compiled with their enclosing code, the others on their first call: a
/// function does the same in both cases.
/// </summary>
public static partial class JavaScriptEngineFuzzTargets
{
    // The function is the last expression of a sequence, which is not compiled with its enclosing code. The texts have the
    // same length: the positions of the errors are the same
    private static readonly (string Immediate, string Lazy, string End)[] ImmediatelyInvokedFunctionSyntaxes =
    [
        ("(  function () { ", "(0,function () { ", "\n})()"),
        ("(  () => { ", "(0,() => { ", "\n})()"),
        ("(  function f() { return (  () => { ", "(0,function f() { return (0,() => { ", "\n})(); })()"),
        ("(  () => { let r = 1; return (  function (a, b = 1) { ", "(0,() => { let r = 1; return (0,function (a, b = 1) { ", "\n})(r); })()"),
        ("(  function (r) { return [...(  function* () { ", "(0,function (r) { return [...(0,function* () { ", "\n})()]; })([])"),
    ];

    [FuzzTarget("javascript-immediately-invoked-functions")]
    [FuzzSeedSource(nameof(GetImmediatelyInvokedFunctionsSeeds))]
    [FuzzDictionary(nameof(Tokens))]
    internal static void ImmediatelyInvokedFunctions(byte syntax, string code)
    {
        // The code gives a value through its variable r and its function f, as the seeds do
        var body = code + "\n;return [typeof r === 'undefined' ? '' : r, typeof f === 'function' && f.length < 2 ? f(1) : ''].join();";
        var (immediateStart, lazyStart, end) = ImmediatelyInvokedFunctionSyntaxes[syntax % ImmediatelyInvokedFunctionSyntaxes.Length];
        var lazy = RunScript(realm => realm.Execute(lazyStart + body + end, "script.js"), new JsEngineOptions { EnableCompilation = false });
        var immediate = RunScript(realm => realm.Execute(immediateStart + body + end, "script.js"), new JsEngineOptions { EnableCompilation = false });
        CheckSameOutcome(lazy, immediate, "A function gives another result when it is compiled with its enclosing code");
    }

    private static IEnumerable<(string Name, byte[] Data)> GetImmediatelyInvokedFunctionsSeeds()
    {
        var index = 0;
        foreach (var (name, code) in JavaScriptSeeds.Scripts.Concat(CompiledCodeScripts))
        {
            yield return FuzzSeed.FromText(name, [(byte)index++], code);
        }

        (string Name, string Code)[] scripts =
        [
            ("captured-variables", "var v = 1; let l = 2; (function () { v++; l++; (() => { v += l + arguments.length; })(); })(5); var r = [v, l];"),
            ("arguments", "var r = []; (function (a) { (function () { a = 2; })(); r.push(arguments[0], a); })(1); (function () { r.push(arguments.length, arguments[1]); })(1, 2);"),
            ("this-and-new-target", "var r = []; new function () { r.push(typeof this, new.target === undefined); (() => { r.push(typeof this, new.target === undefined); })(); };"),
            ("eval", "var x = 'local'; var r = (function () { return eval('x') + (function () { var x = 1; return eval('typeof f + x'); })(); })();"),
            ("tdz", "var r; try { (function () { x; })(); let x = 1; } catch (e) { r = e.name + e.message; }"),
            ("block-functions", "{ function f() { return typeof g; } } if (1) { function g() { } } var r = (function () { return typeof f + typeof g; })();"),
        ];
        foreach (var (name, code) in scripts)
        {
            for (byte syntax = 0; syntax < ImmediatelyInvokedFunctionSyntaxes.Length; syntax++)
            {
                yield return FuzzSeed.FromText(name + "-" + syntax, [syntax], code);
            }
        }
    }
}
