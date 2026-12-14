using Meziantou.Framework.Fuzzing;

namespace Meziantou.Framework.JavaScriptEngine.Fuzz;

/// <summary>
/// The intrinsics of a realm are created on first use, which is not observable: a script gives the same result in a new
/// realm and in a realm whose intrinsics are all created before the script runs. The realms share the index of the
/// property table of their global objects: a script does not change the global object of the next realms.
/// </summary>
public static partial class JavaScriptEngineFuzzTargets
{
    private static string[] LazyIntrinsicsTokens =>
    [
        "Object.prototype", "Function.prototype", "Array.prototype", "String.prototype", "Number.prototype", "Error.prototype", "Symbol.prototype", "BigInt.prototype", "Boolean.prototype", "Iterator.prototype", "SharedArrayBuffer", "SuppressedError",
        "Object.freeze(", "Object.preventExtensions(", "Object.setPrototypeOf(", "Object.getOwnPropertyNames(", "delete globalThis.", "globalThis[", ".constructor", ".toString", ".__proto__", "Math", "parseInt", "parseFloat", "eval", "Reflect.getPrototypeOf(", "Reflect.set(", "null.x", "[].", "''.", "0..", "0n.",
    ];

    private static readonly (string Name, string Code)[] LazyIntrinsicsScripts =
    [
        ("lazy-object-to-string", "Object.prototype.toString = () => 'changed'; Array.prototype.toString.call({ join: 1 })"),
        ("lazy-prototypes", "Object.setPrototypeOf(Array.prototype, null); Object.freeze(Function.prototype); [1, 2].map(x => x * 2).join() + (() => {}).call.name"),
        ("lazy-setters", "for (const k of ['constructor', 'next', 'length', 'name', 'prototype', 'message']) Object.defineProperty(Object.prototype, k, { set() { throw k; }, get() { throw k; }, configurable: true }); [...'ab', 1n.toString(), 1..toFixed()].join()"),
        ("lazy-errors", "delete globalThis.Error; try { null.x; } catch (e) { [e.name, e.constructor.name, Object.getPrototypeOf(e.constructor).name, Object.getOwnPropertyNames(Object.getPrototypeOf(e))].join(); }"),
        ("lazy-globals", "var Array = 1; function Map() {} Object = null; const r = []; for (const k of Reflect.ownKeys(globalThis)) { r.push(k, typeof globalThis[k]); if (k !== 'globalThis') delete globalThis[k]; } for (let i = 0; i < 100; i++) globalThis['x' + i] = i; r.join() + x99"),
        ("lazy-global-this", "Object.setPrototypeOf(globalThis, null); Reflect.ownKeys(globalThis).length"),
    ];

    [FuzzTarget("javascript-lazy-intrinsics")]
    [FuzzSeedSource(nameof(GetLazyIntrinsicsSeeds))]
    [FuzzDictionary(nameof(Tokens))]
    [FuzzDictionary(nameof(LazyIntrinsicsTokens))]
    internal static void LazyIntrinsics(string code)
    {
        var names = GetGlobalNames();
        var lazy = RunScript(realm => realm.Execute(code, "script.js"));
        var eager = RunScript(realm =>
        {
            CreateIntrinsics(realm);
            return realm.Execute(code, "script.js");
        });

        CheckSameOutcome(eager, lazy, "The script runs differently when the intrinsics are created before it runs");
        FuzzAssert.Equal(names, GetGlobalNames(), "The script changed the global object of the next realms");
    }

    private static string GetGlobalNames()
    {
        using var engine = new JsEngine();
        var realm = engine.CreateRealm();
        using var scope = engine.Enter();
        return string.Join(',', realm.GlobalObject.GetOwnPropertyKeys().Where(key => realm.GlobalObject.ContainsProperty(key)).Select(key => key.AsString()));
    }

    // With the API of the host: the creation of the intrinsics does not count in the limits of the script
    private static void CreateIntrinsics(JsRealm realm)
    {
        using var scope = realm.Engine.Enter();
        foreach (var key in realm.GlobalObject.GetOwnPropertyKeys())
        {
            if (realm.GlobalObject.GetProperty(key).TryGetObject() is { } intrinsic)
            {
                _ = intrinsic.GetOwnPropertyKeys();
                if (intrinsic.TryGetOwnProperty("prototype", out var prototype))
                {
                    _ = prototype.Value.TryGetObject()?.GetOwnPropertyKeys();
                }
            }
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetLazyIntrinsicsSeeds()
    {
        foreach (var (name, code) in JavaScriptSeeds.Scripts.Concat(LazyIntrinsicsScripts))
        {
            yield return FuzzSeed.FromText(name, code);
        }
    }
}
