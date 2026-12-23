using Meziantou.Framework.Fuzzing;

namespace Meziantou.Framework.JavaScriptEngine.Fuzz;

/// <summary>
/// The interpreter pushes the frame of the function called through a bound function, call, apply, Reflect.apply or super(...)
/// instead of nesting a .NET call, which is not observable: the calls give the same results when the function that forwards
/// the call is behind a proxy (or called by Reflect.construct), whose calls are always .NET calls.
/// </summary>
public static partial class JavaScriptEngineFuzzTargets
{
    private const int ForwardedCallsOperationCount = 32;

    // Each group of three bytes is a call: the function, how it is called, and the arguments
    private const string ForwardedCallsScript = """
        (() => {
          const forward = f => native && typeof f === "function" ? new Proxy(f, {}) : f;
          const construct = (f, bound, ...args) => {
            try { Reflect.construct(Object, [], bound); } catch { throw new TypeError("not a constructor"); }
            return native ? Reflect.construct(bound, args, f) : new bound(...args);
          };
          const callFunction = forward(Function.prototype.call);
          const applyFunction = forward(Function.prototype.apply);
          const reflectApply = forward(Reflect.apply);
          const log = [];
          const ids = new Map([[globalThis, "global"]]);
          const format = v => typeof v === "function" ? "function " + v.name : typeof v === "object" && v !== null ? ids.get(v) ?? Object.prototype.toString.call(v) + Object.keys(v).join("+") : typeof v + String(v);
          const describe = (kind, self, args, target) => kind + "(" + format(self) + ";" + Array.prototype.map.call(args, format).join() + ";" + format(target) + ")" + (positions ? new Error().stack : new Error().stack.split("\n").length);
          const receiver = { receiver: 1 };
          ids.set(receiver, "receiver");
          class Base { constructor(...args) { this.base = describe("base", this, args, new.target); if (args[0] === 2) throw new RangeError("base"); if (args[0] === 3) return receiver; } }
          class Derived extends forward(Base) { field = 1; constructor(...args) { const f = () => super(...args); if (args[1] === 1) f(); else super(args[0], args[1]); } }
          const boundBase = Base.bind(null, 4);
          boundBase.prototype = Base.prototype;
          class Default extends forward(boundBase) { }
          class Missing extends forward(Base) { constructor(a) { if (a === 1) super(a); if (a === 3) return 1; } }
          const functions = [
            function (a, b) { return describe("sloppy", this, arguments, new.target); },
            function (a) { "use strict"; return describe("strict", this, arguments, new.target); },
            (...args) => describe("arrow", undefined, args),
            function (a) { if (a) throw new TypeError("thrown " + format(a)); return a; },
            function* (a) { yield describe("generator", this, arguments); },
            async function (a) { return a; },
            Base, Derived, Default, Missing,
            Math.max, Array, Object.prototype.toString, String.prototype.at,
            callFunction, applyFunction, reflectApply, Function.prototype.call, Function.prototype.apply, Reflect.apply,
            undefined, {}, new Proxy(function (a) { return describe("proxy", this, arguments, new.target); }, {}),
          ];
          const values = [undefined, 1, 2, 3, null, "text", receiver, [], [1, 2], [receiver, [3]], { length: 2, 0: 1 }, { get length() { log.push("length"); return 1; }, get 0() { throw new URIError("element"); } }, functions[0], functions[1], functions[3], [1, 2, 3, 4, 5, 6, 7, 8, 9, 10]];
          values.push([functions[1], values[0], values[8]], [applyFunction, values[8]]);
          const calls = [
            (f, a, b, c) => f(a, b),
            (f, a, b, c) => { f.call = callFunction; return f.call(a, b, c); },
            (f, a, b, c) => { f.apply = applyFunction; return f.apply(a, b); },
            (f, a, b, c) => reflectApply(f, a, b),
            (f, a, b, c) => forward(f.bind(a, b))(c),
            (f, a, b, c) => forward(forward(f.bind(a)).bind(b, c))(...[a, b]),
            (f, a, b, c) => new f(a, b),
            (f, a, b, c) => construct(f, f.bind(a, b), c),
            (f, a, b, c) => construct(f, f.bind().bind(a, b), c),
            (f, a, b, c) => Reflect.construct(forward(f.bind(a)), [b, c], Base),
            (f, a, b, c) => { class C extends forward(f) { } return new C(a, b); },
            (f, a, b, c) => { const bound = f.bind(a); bound.prototype = null; class C extends forward(bound) { constructor() { const r = super(b, c); this.r = r === this; } } return new C(); },
            (f, a, b, c) => { callFunction.call = callFunction; return callFunction.call(f, a, b, c); },
            (f, a, b, c) => { applyFunction.call = callFunction; return applyFunction.call(f, a, b); },
            (f, a, b, c) => { callFunction.apply = applyFunction; return callFunction.apply(f, [a, b, c]); },
            (f, a, b, c) => { "use strict"; f.apply = applyFunction; return f.apply(...[a, b]); },
            (f, a, b, c) => { try { return reflectApply(f, a, [b, c]); } finally { log.push("finally"); } },
            (f, a, b, c) => [...reflectApply(f, a, [b, c])],
          ];
          for (let i = 0; i + 2 < operationBytes.length; i += 3) {
            const n = operationBytes[i + 2];
            const call = operationBytes[i + 1] % calls.length;
            let result;
            try {
              result = calls[call](functions[operationBytes[i] % functions.length], values[n % values.length], values[(n >> 3) % values.length], values[(n >> 5) % values.length]);
              result = format(result) + (result instanceof Base ? JSON.stringify(result) : "");
            } catch (e) {
              result = e.name + ": " + e.message;
            }

            log.push(call + ":" + result);
          }

          return log.join("\n");
        })()
        """;

    [FuzzTarget("javascript-forwarded-calls", MaxLength = ForwardedCallsOperationCount * 3)]
    [FuzzSeedSource(nameof(GetForwardedCallsSeeds))]
    internal static void ForwardedCalls(ReadOnlySpan<byte> data)
    {
        var script = $"const operationBytes = [{string.Join(',', data.ToArray())}];\n{ForwardedCallsScript}";
        var interpretedOptions = new JsEngineOptions { EnableCompilation = false };
        var compiledOptions = new JsEngineOptions { CompilationThreshold = 1 };
        foreach (var options in (JsEngineOptions[])[interpretedOptions, compiledOptions])
        {
            var pushed = RunScript(realm => realm.Execute("const native = false, positions = false;" + script), options);
            var native = RunScript(realm => realm.Execute("const native = true, positions = false;" + script), options);
            CheckSameOutcome(native, pushed, "The calls give other results when their frames are pushed by the interpreter");

            // The operations catch their errors: the script itself does not fail
            FuzzAssert.True(pushed.Kind is ScriptOutcomeKind.Value or ScriptOutcomeKind.Terminated, $"The script failed: {pushed.Text}");
        }

        // The compiled code nests the calls that the interpreter pushes: the positions of the stack traces are the same
        var interpreted = RunScript(realm => realm.Execute("const native = false, positions = true;" + script), interpretedOptions);
        var compiled = RunScript(realm => realm.Execute("const native = false, positions = true;" + script), compiledOptions);
        CheckSameOutcome(interpreted, compiled, "The compiled code gives other results than the interpreter");
    }

    private static IEnumerable<(string Name, byte[] Data)> GetForwardedCallsSeeds()
    {
        // Each kind of call of each function, with a few arguments
        const int CallCount = 18;
        const int FunctionCount = 23;
        for (var call = 0; call < CallCount; call++)
        {
            yield return ($"call-{call}", [.. Enumerable.Range(0, FunctionCount).SelectMany(function => (byte[])[(byte)function, (byte)call, (byte)((function * 11) + call)])]);
        }

        for (var start = 0; start < 6; start++)
        {
            yield return ($"mixed-{start}", [.. Enumerable.Range(0, ForwardedCallsOperationCount).SelectMany(i => (byte[])[(byte)((i * 5) + start), (byte)((i * 7) + start), (byte)((i * 37) + (start * 41))])]);
        }
    }
}
