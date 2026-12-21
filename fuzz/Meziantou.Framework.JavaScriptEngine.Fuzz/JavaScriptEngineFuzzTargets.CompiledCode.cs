using Meziantou.Framework.Fuzzing;

namespace Meziantou.Framework.JavaScriptEngine.Fuzz;

/// <summary>
/// The compilation of the hot functions to .NET code (<see cref="JsEngineOptions.EnableCompilation"/>) does not change what
/// a script does: a script gives the same result interpreted, with every function compiled on its first call, and with the
/// functions compiled after a few calls or loop iterations (the interpreter enters the compiled code in the middle of a
/// function, and the compiled code leaves instructions to the interpreter). The second compiled run parses the script
/// again: its functions have the bytecode of the first run, so they run the code the first run compiled
/// (<c>JitCodeCache</c>), as the scripts that eval runs in a loop with other constants.
/// </summary>
public static partial class JavaScriptEngineFuzzTargets
{
    private static readonly (string Name, string Code)[] CompiledCodeScripts =
    [
        ("compiled-loop", "function f() { let s = 0; for (let i = 0; i < 100; i++) { s += i % 7; s ^= i << 2; s = ~s >>> 1; } return s; } f()"),
        ("compiled-mixed-types", "function f(a, b) { return [a + b, a - b, a * b, a / b, a % b, a < b, a == b, a === b, -a, typeof a, a | b, a >> b]; } [f(1, 2), f('1', 2), f(1n, 2n), f({ valueOf() { return 3; } }, null)].join(';')"),
        ("compiled-exceptions", "function g(i) { if (i % 3 === 0) throw new Error('e' + i); return i; } function f() { let r = []; for (let i = 0; i < 10; i++) { try { r.push(g(i)); r.push(null.x); } catch (e) { r.push(e.message); } finally { r.push('f'); } } return r.join(); } f()"),
        ("compiled-calls", "class P { constructor(x) { this.x = x; } add(o) { return new P(this.x + o.x); } } function sum(...a) { return a.reduce((x, y) => x + y, 0); } let p = new P(0); for (let i = 0; i < 20; i++) { p = p.add(new P(i)); p.x += sum(...[1, 2], i) + Math.max(i, 3); } p.x"),
        ("compiled-iteration", "function f() { let r = []; for (const x of [1, 2, 3]) for (const k in { a: 1 }) r.push(x + k); const [a, ...b] = 'xyz'; return r.join() + a + b; } f() + f()"),
        ("compiled-generators", "function* g(n) { for (let i = 0; i < n; i++) { try { yield i; } finally { } } } async function a() { let s = 0; for (const v of g(5)) s += await v; return s; } [...g(4)].join() + a().then(v => v)"),
        ("compiled-closures", "function f() { const fs = []; for (let i = 0; i < 5; i++) fs.push(() => i); let c = 0; const inc = () => ++c; for (const g of fs) inc(); return fs.map(g => g()).join() + c; } f()"),
        ("compiled-tail-calls", "'use strict'; function loop(n, acc) { return n === 0 ? acc : loop(n - 1, acc + n); } loop(500, 0)"),
        ("compiled-element-keys", "const C = { R: 'R', G: 'G', B: 'B', A: 'A' }; function sum(t) { let s = ''; for (const k of [C.R, C.G, C.B, C.A, 'length', '0', 'k' + s.length]) s += t[k] + ','; return s; } const t = { R: 1, G: 2, B: 3, A: 4 }; let r = sum(t) + sum([5, 6]) + sum('ab'); Object.setPrototypeOf(t, { k0: 'p' }); delete t.G; r += sum(t) + sum(Object.create(t)); r"),
        ("compiled-template-literals", "function f(i) { const log = []; const o = { toString() { log.push('t' + i); return 'o'; }, valueOf() { log.push('v'); return 1; } }; const p = { [Symbol.toPrimitive](h) { log.push(h); return i; } }; const long = 'x'.repeat(i * 9); return `a${(log.push(1), o)}b${i}c${i / 3}d${-i}${p}${long}${`n${i}`}${long}e${1e21}${-0}${null}${10n}` + `${i}`.length + log.join(); } let r = ''; for (let i = 0; i < 12; i++) r += f(i) + ';'; r"),
        ("compiled-template-errors", "function f(v) { const log = []; try { return String(`${log.push(1)}${v}${v}${log.push(2)}`.length); } catch (e) { return e.name + log.join(); } } let big = 'x'; for (let i = 0; i < 29; i++) big += big; let r = []; for (let i = 0; i < 4; i++) r.push(f(Symbol()), f(big), f(1.5), f('ab'), f({ toString() { throw new Error('t'); } })); r.join()"),
        ("compiled-template-suspend", "function* g() { const a = `x${yield 1}y${yield 2}z${3}`; return a; } async function h(i) { return `<${await i}|${await (i * 2)}>`; } const it = g(); it.next(); it.next('A'); const r = it.next('B').value; let p = Promise.resolve(''); for (let i = 0; i < 6; i++) p = p.then(s => h(i).then(t => s + t)); p.then(s => { globalThis.done = s; }); r"),
        ("compiled-register-stores", "function f(c, x) { let a = 1; const b = 'b'; let u; let n = null; let v = c ? x : 2; let w = a; try { if (!c) return z; } catch (e) { w = e.constructor.name; } let z = v; return [a, b, u, n, v, w, z].join('|'); } let r = []; for (let i = 0; i < 6; i++) r.push(f(i % 2, i)); r.join()"),
        ("compiled-eval-same-shape", "var r = []; for (var i = 0; i < 30; i++) { var re = eval('/' + String.fromCharCode(97 + (i % 26)) + '/' + (i % 2 ? 'g' : 'i')); r.push(re.source + re.flags, eval('var x = ' + i + '; for (var j = 0; j < 3; j++) x += j; x * 2'), eval('(function (y) { return y + ' + JSON.stringify('s' + i) + '; })')(i), eval('({ k' + (i % 3) + ': ' + i + ' })')['k' + (i % 3)]); } r.join()"),
        ("compiled-eval-same-shape-errors", "var r = []; for (var i = 0; i < 20; i++) { try { eval('function f() { try { null.p' + i + '; } finally { r.push(' + i + '); } } f()'); } catch (e) { r.push(e.message); } } r.join()"),
        ("compiled-optional-chaining", "function f(o) { return [o?.a, o?.a?.b, o?.a?.b?.c ?? 'd', o?.m?.(), o?.a?.['b'], o.n ?? o.p ?? 0, (o?.a)?.b, delete o?.x].join(); } var r = []; for (var o of [null, undefined, {}, { a: null }, { a: { b: 0 } }, { a: { b: { c: false } }, m() { return 'm'; }, n: null, p: 1 }, { a: { b: '' }, m: null, x: 1 }]) { try { r.push(f(o)); } catch (e) { r.push(e.message); } } r.join('|')"),
        ("compiled-default-values", "function f(a = 1, { b = 2, c: [d = 3, ...e] = [] } = {}, ...rest) { const { x = a + b, y: { z = d } = {} } = rest[0] ?? {}; let [p = 'p', q = p + 'q'] = rest.slice(1); return [a, b, d, e, x, z, p, q].join(); } var r = []; for (var i = 0; i < 3; i++) r.push(f(), f(undefined, { b: null, c: [undefined, 4, 5] }, { x: 0, y: { z: undefined } }), f(i, { c: [i] }, undefined, null, 'q'), f(null, {}, { y: {} }, undefined)); r.join('|')"),
        ("compiled-private-members", "class A { #x = 1; #y; static #s = 0; get #acc() { return this.#x + 10; } set #acc(v) { this.#x = v; } #m() { return this.#x + 1; } get #ro() { return 1; } set #wo(v) { this.#y = v; } static has(o) { return #x in o; } run(o) { const r = []; for (let i = 0; i < 3; i++) { this.#x = this.#x + i; this.#acc = this.#acc + 1; this.#y ??= i; this.#x++; this.#wo = this.#y + i; r.push(this.#x, this.#acc, this.#m(), this.#y, A.#s++); } for (const t of [() => o.#x, () => { o.#x = 1; }, () => this.#ro = 2, () => this.#wo, () => { this.#m = 1; }, () => o?.#x]) { try { r.push(t()); } catch (e) { r.push(e.constructor.name + ': ' + e.message); } } return r.join(); } } var a = new A(); var out = []; for (var i = 0; i < 3; i++) out.push(a.run([null, {}, new A()][i]), A.has(a), A.has({})); out.join('|')"),
        ("compiled-instanceof", "class S { } class C extends S { } var B = C.bind(null); var H = { [Symbol.hasInstance](v) { return v === 1; } }; function P() { } P.prototype = 1; function f(v) { const r = []; for (const t of [S, C, B, H, Object, Function, P, {}, 1]) { try { r.push(v instanceof t); } catch (e) { r.push(e.message); } } return r.join(); } var out = []; for (var v of [new C(), new S(), 1, null, {}, f]) out.push(f(v)); out.join('|')"),
        ("compiled-leaf-functions", "var r = []; var names = s => { const m = [...s.matchAll(/at (?:Object\\.)?((?:new |get )?\\w+)(?: \\[as \\w+\\])? \\([^()]*:(\\d+)\\)/g)]; return m.slice(0, m.findIndex(x => x[1] === 'caller') + 1).map(x => x[1] + ':' + x[2]).join('<'); }; function read(o) { return o.g; } function calc(o) { const d = o.a - 1; return d < 0 ? o : +o + d; } function P(o) { this.v = o.g; } function Q(o) { return o; } class K { constructor(o) { this.k = o.g; } } function deep(o) { return o.deep; } var o = { a: 5, get g() { return names(new Error('x').stack); }, valueOf() { return 7; } }; var bad = { get g() { throw new TypeError('bad ' + names(new Error('y').stack)); }, a: 1n }; var rec = { get deep() { return deep(this); } }; function caller(v) { try { read(v); } catch (e) { r.push('c:' + e.message); } try { return [read(v), calc(v), new P(v).v, new K(v).k, new Q(v) === v, new Q(1) instanceof Q].join(); } catch (e) { return e.name + ':' + e.message + ':' + names(e.stack); } finally { r.push(v === null ? 'null' : typeof v); } } for (let i = 0; i < 4; i++) { r.push(caller(o), caller(bad), caller({ a: 0 }), caller(null), caller(o)); for (const f of [() => calc(bad), () => K(o), () => new calc(o).a]) { try { r.push(String(f())); } catch (e) { r.push(e.message); } } try { deep(rec); } catch (e) { r.push(e.name); } } [r.length, ...new Set(r)].join('|')"),
        ("compiled-class-fields", "var r = []; var target; class Base { constructor() { return target ?? this; } } class F extends Base { x = 1; length = 2; 0 = 'i'; #p = 3; #q = 4; get #a() { return this.#p; } set #a(v) { this.#p = v; } set #w(v) { this.#q = v; } #m() { return this.#q; } static read(o) { o.#a++; o.#w = 9; try { o.#w; } catch (e) { r.push(e.name); } try { o.#m = 1; } catch (e) { r.push(e.name); } return o.#a + ',' + o.#m(); } } function make(t) { target = t; try { const o = new F(); r.push(JSON.stringify(Object.getOwnPropertyDescriptors(o)), F.read(o)); } catch (e) { r.push(e.name); } } for (let i = 0; i < 3; i++) { make(null); make([]); make([1, 2, 3]); make({ get x() { return 5; } }); make(new Proxy({}, { defineProperty(t, k, d) { r.push('trap ' + String(k)); return Reflect.defineProperty(t, k, d); } })); make(Object.freeze({})); make(Object.defineProperty({}, 'x', { value: 1 })); make(new String('s')); make(new Uint8Array(2)); make(() => { }); } r.join('|')"),
    ];

    // The script runs interpreted, compiled on the first call, and compiled after a few calls or iterations (the first
    // byte of the input): the outcomes must be the same
    [FuzzTarget("javascript-compiled-code")]
    [FuzzSeedSource(nameof(GetCompiledCodeSeeds))]
    [FuzzDictionary(nameof(Tokens))]
    internal static void CompiledCode(byte thresholdByte, string code)
    {
        var threshold = 2 + (thresholdByte % 30);
        var interpreted = RunScript(realm => realm.Execute(code, "script.js"), new JsEngineOptions { EnableCompilation = false });
        CheckSameOutcome(interpreted, RunScript(realm => realm.Execute(code, "script.js"), new JsEngineOptions { CompilationThreshold = 1 }), "The compiled code and the interpreter run the script differently");
        CheckSameOutcome(interpreted, RunScript(realm => realm.Execute(code, "script.js"), new JsEngineOptions { CompilationThreshold = threshold }), $"The script runs differently when its functions are compiled after {threshold} calls or iterations");
    }

    private static IEnumerable<(string Name, byte[] Data)> GetCompiledCodeSeeds()
    {
        foreach (var (name, code) in JavaScriptSeeds.Scripts.Concat(CompiledCodeScripts))
        {
            yield return FuzzSeed.FromText(name, [5], code);
        }
    }
}
