using Meziantou.Framework.Fuzzing;

namespace Meziantou.Framework.JavaScriptEngine.Fuzz;

/// <summary>
/// The prototype object of a function is created when the property is first read, which is not observable: the same
/// operations on functions give the same results when the prototype of each new function is read at once.
/// </summary>
public static partial class JavaScriptEngineFuzzTargets
{
    private const int LazyFunctionPrototypesOperationCount = 32;

    // Each pair of bytes is an operation and its operand: the function the operation applies to. The sites of the operations
    // are shared by all the functions, whose prototypes are created or not: the inline caches see both states.
    private const string LazyFunctionPrototypesScript = """
        (() => {
          const kinds = [
            () => function (a, b) { if (new.target) this.own = 1; },
            () => function () { "use strict"; if (new.target) this.own = 1; },
            () => function* () { yield 1; },
            () => async function* () { },
            () => class { },
            () => () => { },
          ];
          const ids = new Map();
          const log = [];
          const format = v => {
            if (typeof v === "function" || (typeof v === "object" && v !== null)) return ids.get(v) ?? typeof v + Reflect.ownKeys(v).map(String).join("+") + (ids.has(v.constructor) ? ids.get(v.constructor) : "");
            return String(v);
          };
          const formatDescriptor = d => d && (["writable", "enumerable", "configurable"].map(k => d[k]).join("/") + format(d.value) + typeof d.get);
          const shared = { shared: 1 };
          ids.set(shared, "shared");
          const operations = [
            f => f.prototype,
            f => f.prototype === f.prototype,
            f => f["proto" + "type"],
            (f, n) => { f.prototype = n % 2 ? shared : n; return f.prototype; },
            f => formatDescriptor(Object.getOwnPropertyDescriptor(f, "prototype")),
            f => Reflect.ownKeys(f).map(k => String(k) + formatDescriptor(Object.getOwnPropertyDescriptor(f, k))).join(),
            f => Reflect.ownKeys(f).map(String).join(),
            f => { Object.freeze(f); return Object.isFrozen(f); },
            f => { Object.seal(f); return Object.isSealed(f) + "," + Object.isFrozen(f); },
            f => Object.isExtensible(Object.preventExtensions(f)),
            (f, n) => { f["p" + n % 4] = n; return f["p" + n % 4]; },
            (f, n) => { f.added = n; return f.added + "," + f.length; },
            (f, n) => { for (let i = 0; i < 70; i++) f["q" + i] = i; return f.q69; },
            (f, n) => delete f["p" + n % 4],
            f => delete f.name,
            f => delete f.prototype,
            (f, n) => Reflect.defineProperty(f, "prototype", [{ value: shared }, { writable: false }, { enumerable: true }, {}, { get() { } }][n % 5]),
            (f, n) => { Object.defineProperty(f, "name", { value: "n" + n, enumerable: true }); return f.name; },
            f => Object.entries(f).map(([k, v]) => k + format(v)).join() + Object.keys({ ...f }).join() + Object.keys(Object.assign({}, f)).join() + JSON.stringify(Object.values(f)),
            f => { const keys = []; for (const k in f) keys.push(k); return keys.join(); },
            f => "prototype" in f && Object.hasOwn(f, "prototype"),
            f => { const o = new f(); return [o instanceof f, Object.getPrototypeOf(o) === f.prototype, o.constructor === f].join(); },
            f => ({}) instanceof f,
            f => { const o = Object.create(f); const before = format(o.prototype); o.prototype = 1; return [before, format(o.prototype), Object.hasOwn(o, "prototype")].join(); },
            f => { class C extends f { } return [Object.getPrototypeOf(C.prototype) === f.prototype, format(Object.getPrototypeOf(C).prototype)].join(); },
            (f, n) => { Object.setPrototypeOf(f, n % 2 ? shared : Function.prototype); return f.shared; },
            (f, n, g) => Reflect.set(f, "prototype", n, g),
            (f, n, g) => { f.prototype.linked = n; return g.prototype.linked; },
            (f, n, g) => Reflect.get(f, "prototype", g) === g.prototype,
            f => { const p = f().next ? Object.getPrototypeOf(f()) : undefined; return p === f.prototype; },
          ];

          const functions = [];
          for (let i = 0; i < operationBytes.length; i += 2) {
            if (functions.length < 12) {
              const f = kinds[operationBytes[i + 1] % kinds.length]();
              ids.set(f, "f" + functions.length);
              if (touch) f.prototype;
              functions.push(f);
            }

            const n = operationBytes[i + 1];
            const operation = operationBytes[i] % operations.length;
            let result;
            try {
              result = format(operations[operation](functions[n % functions.length], n, functions[(n >> 4) % functions.length]));
            } catch (e) {
              result = e.name + ": " + e.message;
            }

            log.push(operation + ":" + result);
          }

          return log.concat(functions.map(f => Reflect.ownKeys(f).map(k => String(k) + formatDescriptor(Object.getOwnPropertyDescriptor(f, k))).join())).join("\n");
        })()
        """;

    [FuzzTarget("javascript-lazy-function-prototypes", MaxLength = LazyFunctionPrototypesOperationCount * 2)]
    [FuzzSeedSource(nameof(GetLazyFunctionPrototypesSeeds))]
    internal static void LazyFunctionPrototypes(ReadOnlySpan<byte> data)
    {
        var count = data.Length & ~1;
        var script = $"const operationBytes = [{string.Join(',', data[..count].ToArray())}];\n{LazyFunctionPrototypesScript}";
        foreach (var options in (JsEngineOptions[])[new() { EnableCompilation = false }, new() { CompilationThreshold = 1 }])
        {
            var lazy = RunScript(realm => realm.Execute("const touch = false;" + script), options);
            var eager = RunScript(realm => realm.Execute("const touch = true;" + script), options);
            CheckSameOutcome(eager, lazy, "The operations give other results when the prototypes of the functions are read first");

            // The operations catch their errors: the script itself does not fail
            FuzzAssert.True(lazy.Kind is ScriptOutcomeKind.Value or ScriptOutcomeKind.Terminated, $"The script failed: {lazy.Text}");
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetLazyFunctionPrototypesSeeds()
    {
        // Each operation on each kind of function, then a read; and all the operations, on functions in both states
        const int OperationCount = 30;
        for (byte operation = 0; operation < OperationCount; operation++)
        {
            yield return ($"operation-{operation}", [operation, 0, operation, 1, operation, 2, operation, 3, operation, 4, operation, 5, operation, 0, operation, 1, 0, 0, 0, 1, 0, 2]);
        }

        for (var start = 0; start < 4; start++)
        {
            yield return ($"mixed-{start}", [.. Enumerable.Range(0, LazyFunctionPrototypesOperationCount).SelectMany(i => (byte[])[(byte)(((i * 7) + start) % OperationCount), (byte)((i * 37) + start)])]);
        }
    }
}
