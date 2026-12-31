using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text;
using Meziantou.Framework.JavaScriptEngine.Ast;
using Meziantou.Framework.JavaScriptEngine.Compiler;
using Meziantou.Framework.JavaScriptEngine.Interpreter;
using Meziantou.Framework.JavaScriptEngine.Parsing;
using Meziantou.Framework.JavaScriptEngine.Text;
using IlOpCode = System.Reflection.Emit.OpCode;
using IlOpCodes = System.Reflection.Emit.OpCodes;
using IlOperandType = System.Reflection.Emit.OperandType;

namespace Meziantou.Framework.JavaScriptEngine.Tests.Interpreter;

public sealed class InterpreterTests
{
    // The code runs interpreted, then with every function compiled on its first call: the results must be the same
    private static string Run(string code)
    {
        var interpreted = RunCore(code, new JsEngineOptions { EnableCompilation = false });
        var compiled = RunCore(code, new JsEngineOptions { CompilationThreshold = 1 });
        Assert.Equal(interpreted, compiled);
        return interpreted;
    }

    private static string RunCore(string code, JsEngineOptions options)
    {
        using var engine = new JsEngine(options);
        var realm = engine.CreateRealm();
        var result = realm.Execute(code);
        engine.RunJobs();
        using var scope = engine.Enter();
        return result.IsString ? result.AsString() : result.ToString();
    }

    // The private elements of a small class are searched linearly, the ones of a large class are in a hash table
    [Theory]
    [InlineData(1)]
    [InlineData(4)]
    [InlineData(15)]
    [InlineData(16)]
    [InlineData(17)]
    [InlineData(33)]
    [InlineData(200)]
    public void PrivateElements_ManyElements(int count)
    {
        var code = $$"""
            const repeat = f => Array.from({ length: {{count}} }, (_, i) => f(i)).join('');
            const C = eval('class Base { constructor(o) { return o; } } (class C extends Base {' +
              repeat(i => `#f${i} = ${i}; #m${i}() { return 'm${i}'; } static #s${i} = ${-i}; static #t${i}() { return 't${i}'; }`) +
              repeat(i => `get #a${i}() { return this.#f${i} + 1000; }`) + repeat(i => `set #a${i}(v) { this.#f${i} = v; }`) +
              '#missing; static has(o) { return [#missing in o' + repeat(i => `, #f${i} in o, #m${i} in o, #a${i} in o`) + '].join(); }' +
              'static run(o) { const r = [];' + repeat(i => `o.#a${i} = o.#f${i} * 2; o.#f${i}++; r.push(o.#f${i}, o.#a${i}, o.#m${i}(), this.#s${i}, this.#t${i}());`) + 'return r.join(); }' +
              'static readOnly(o) { o.#m0 = 1; } })');
            const errors = f => { try { return f(); } catch (e) { return e.constructor.name + ': ' + e.message; } };
            const o = {};
            new C(o);
            const expected = repeat(i => `${i * 2 + 1},${i * 2 + 1001},m${i},${-i},t${i},`).slice(0, -1);
            [C.run(o) === expected, C.has(o) === 'true' + ',true'.repeat({{count}} * 3), C.has({}) === 'false' + ',false'.repeat({{count}} * 3),
              errors(() => C.run({})), errors(() => C.readOnly(o)), errors(() => new C(o))].join('|');
            """;
        Assert.Equal("true|true|true|TypeError: Cannot read private member #f0 from an object whose class did not declare it|TypeError: Private method #m0 is not writable|TypeError: Cannot initialize private methods of class twice on the same object", Run(code));
    }

    [Theory]
    [InlineData("var r = []; for (var v of [null, undefined]) { try { v.x; } catch (e) { r.push(e instanceof TypeError, e.message); } } r.join()", "true,Cannot read properties of null (reading 'x'),true,Cannot read properties of undefined (reading 'x')")]
    [InlineData("var o = { a: null }; try { o.a.m(); } catch (e) { e.message }", "Cannot read properties of null (reading 'm')")]
    [InlineData("var o = { }; try { o.f(1); } catch (e) { e.constructor.name + ': ' + e.message }", "TypeError: o.f is not a function")]
    [InlineData("var log = []; try { try { undefined.x; } finally { log.push('finally'); } } catch (e) { log.push(e.constructor.name); } log.join()", "finally,TypeError")]
    [InlineData("function f() { let x = 1; null.x; } function g() { try { f(); } catch (e) { return e.message; } } g()", "Cannot read properties of null (reading 'x')")]
    [InlineData("function f() { null.x; } try { f(); } catch (e) { e.stack.split('\\n').slice(0, 2).map(s => s.trim().split(' ')[0] + ' ' + s.trim().split(' ')[1]).join('|') }", "TypeError: Cannot|at f")]
    [InlineData("var n = 0; for (var i = 0; i < 100; i++) { try { (i % 2 ? null : undefined)(); } catch { n++; } try { null[i]; } catch { n++; } } n", "200")]
    [InlineData("function* g() { try { yield null.x; } catch (e) { yield e.constructor.name; } } [...g()].join()", "TypeError")]
    public void Evaluate_RuntimeErrors(string code, string expected)
    {
        Assert.Equal(expected, Run(code));
    }

    [Theory]
    [InlineData("function* g() { var r = []; r.push(yield 1); r.push(yield 2); return r; } var out = []; for (var v of g()) out.push(v); out.join() + ';' + [...g()].join()", "1,2;1,2")]
    [InlineData("function* g() { yield 1; } var it = g(); var a = it.next(); var b = it.next(); [a.value, a.done, b.done, a !== b, Object.keys(a).join()].join()", "1,false,true,true,value,done")]
    [InlineData("var log = []; function* g() { try { yield 1; yield 2; } finally { log.push('finally'); } } for (var v of g()) { log.push(v); break; } log.join()", "1,finally")]
    [InlineData("function* g() { yield 1; throw new RangeError('x'); } var r = []; try { for (var v of g()) r.push(v); } catch (e) { r.push(e.constructor.name); } r.join()", "1,RangeError")]
    [InlineData("var inner = { [Symbol.iterator]() { return this; }, i: 0, next() { var self = this; return { get done() { return self.i > 2; }, get value() { return 'v' + self.i++; } }; } }; function* g() { yield 0; yield* inner; yield 9; } [...g()].join()", "0,v0,v1,v2,9")]
    [InlineData("function* g() { yield 1; yield 2; } var it = g(); it.next = function () { return { done: this.n++ > 0, value: 'o' }; }; it.n = 0; [...it].join()", "o")]
    [InlineData("var proto = Object.getPrototypeOf(function* () { }).prototype; var saved = proto.next; proto.next = function () { var r = saved.call(this); if (!r.done) r.value *= 10; return r; }; function* g() { yield 1; yield 2; } var r = [...g()].join(); proto.next = saved; r", "10,20")]
    [InlineData("function* g() { yield 1; yield 2; yield 3; } var [a, , c] = g(); a + c", "4")]
    [InlineData("function* g() { var x = yield 1; yield x; } var it = g(); it.next(); it.next(5).value + ',' + [...g()].join()", "5,1,")]
    [InlineData("function* g() { yield* [1, 2]; return 3; } var it = g(); [it.next().value, it.next().value, JSON.stringify(it.next()), [...g()].join()].join(';')", "1;2;{\"value\":3,\"done\":true};1,2")]
    [InlineData("function* g() { for (var i = 0; i < 3; i++) yield i; } var it = g(); var first = it.next().value; var rest = [...it]; first + ';' + rest.join() + ';' + JSON.stringify(it.next())", "0;1,2;{\"done\":true}")]
    [InlineData("function* g() { yield 1; } var it = g(); var r; try { for (var v of it) { for (var w of it) { } } } catch (e) { r = e.constructor.name; } r ?? 'none'", "none")]
    [InlineData("function* g() { yield 1; yield 2; } var it = g(); var r = []; for (var v of it) { try { it.next(); } catch (e) { r.push(e.constructor.name); } r.push(v); } r.join()", "1")]
    public void Evaluate_GeneratorIteration(string code, string expected)
    {
        Assert.Equal(expected, Run(code));
    }

    // return() resumes a yield that is in the middle of an expression, whose operands are on the stack
    [Theory]
    [InlineData("function f(...a) { return a.join(); } function* g() { try { f(yield 1); } finally { r.push(f(1, 2, 3, 4)); } } var r = []; var i = g(); i.next(); JSON.stringify(i.return(5)) + ';' + r.join()", "{\"value\":5,\"done\":true};1,2,3,4")]
    [InlineData("function* g() { let n = 0; while (n < 100) { n++; try { [1, 2, yield n]; } finally { continue; } } } var i = g(); var r = i.next(); while (!r.done) r = i.return(5); JSON.stringify(r)", "{\"done\":true}")]
    [InlineData("var r = []; function f(...a) { r.push(a.join()); } function* g() { try { f(1, yield 2); } finally { f(3, 4, 5); } } for (const y of g()) break; r.join('|')", "3,4,5")]
    [InlineData("var r = []; function* inner() { try { yield 1; } finally { r.push('i'); } } function* g() { try { [1, 2, 3, yield* inner()]; } finally { r.push([4, 5, 6, 7].join()); } } var i = g(); i.next(); r.push(JSON.stringify(i.return(8))); r.join('|')", "i|4,5,6,7|{\"value\":8,\"done\":true}")]
    [InlineData("var r = []; var inner = { [Symbol.iterator]() { return this; }, next() { return { value: 1, done: false }; } }; function* g() { try { [1, 2, 3, yield* inner]; } finally { r.push([4, 5, 6, 7].join()); } } var i = g(); i.next(); r.push(JSON.stringify(i.return(8))); r.join('|')", "4,5,6,7|{\"value\":8,\"done\":true}")]
    [InlineData("var r = []; function* g() { try { for (const x of [1, 2]) { [x, x, x, yield x]; } } finally { r.push([4, 5, 6, 7].join()); } } var i = g(); i.next(); r.push(JSON.stringify(i.return(8))); r.join('|')", "4,5,6,7|{\"value\":8,\"done\":true}")]
    [InlineData("var r = []; function* g() { try { try { [1, 2, `${yield 1}`]; } finally { r.push([1, 2, 3, 4].join()); } } finally { r.push([5, 6, 7, 8, 9].join()); } } var i = g(); i.next(); r.push(JSON.stringify(i.return(8))); r.join('|')", "1,2,3,4|5,6,7,8,9|{\"value\":8,\"done\":true}")]
    [InlineData("var r = []; function* g() { a: { try { [1, 2, yield 1]; } finally { break a; } } r.push('after'); return [yield 2, 3].join(); } var i = g(); i.next(); r.push(JSON.stringify(i.return(8)), JSON.stringify(i.next(9))); r.join('|')", "after|{\"value\":2,\"done\":false}|{\"value\":\"9,3\",\"done\":true}")]
    [InlineData("var r = []; function* g() { { using a = { [Symbol.dispose]() { r.push([1, 2, 3, 4].join()); } }; [1, 2, 3, yield 1]; } } var i = g(); i.next(); r.push(JSON.stringify(i.return(8))); r.join('|')", "1,2,3,4|{\"value\":8,\"done\":true}")]
    [InlineData("var r = []; function* g() { try { [1, 2, yield 1]; } finally { r.push([yield 2, 4, 5, 6].join()); } } var i = g(); i.next(); r.push(JSON.stringify(i.return(8)), JSON.stringify(i.next(3))); r.join('|')", "3,4,5,6|{\"value\":2,\"done\":false}|{\"value\":8,\"done\":true}")]
    [InlineData("var r = []; function* g() { try { for (using a of [{ [Symbol.dispose]() { r.push([1, 2, 3].join()); } }]) { [1, 2, 3, yield 1]; } } finally { r.push([4, 5, 6, 7].join()); } } var i = g(); i.next(); r.push(JSON.stringify(i.return(8))); r.join('|')", "1,2,3|4,5,6,7|{\"value\":8,\"done\":true}")]
    public void Evaluate_GeneratorReturnInAnExpression_RunsTheFinallyBlocks(string code, string expected)
    {
        Assert.Equal(expected, Run(code));
    }

    [Theory]
    [InlineData("var r = []; async function* g() { try { [1, 2, yield 1]; } finally { r.push([3, await 4, 5, 6].join()); } } var i = g(); i.next(); i.return(8).then(v => r.push(JSON.stringify(v))); globalThis.r = r;", "3,4,5,6|{\"value\":8,\"done\":true}")]
    [InlineData("var r = []; async function* inner() { try { yield 1; } finally { r.push('i'); } } async function* g() { try { [1, 2, yield* inner()]; } finally { r.push([3, await 4, 5, 6].join()); } } var i = g(); i.next(); i.return(8).then(v => r.push(JSON.stringify(v))); globalThis.r = r;", "i|3,4,5,6|{\"value\":8,\"done\":true}")]
    public void Evaluate_AsyncGeneratorReturnInAnExpression_RunsTheFinallyBlocks(string code, string expected)
    {
        foreach (var options in new[] { new JsEngineOptions { EnableCompilation = false }, new JsEngineOptions { CompilationThreshold = 1 } })
        {
            using var engine = new JsEngine(options);
            var realm = engine.CreateRealm();
            realm.Execute(code);
            engine.RunJobs();
            Assert.Equal(expected, realm.Execute("r.join('|')").AsString());
        }
    }

    [Theory]
    [InlineData("function f() { return [...arguments].join(); } var a = [1, 2, 3]; f(...a) + ';' + f(0, ...a, 4, ...'xy')", "1,2,3;0,1,2,3,4,x,y")]
    [InlineData("function f() { return arguments.length + ':' + [...arguments].join(); } f(...[1, , 3])", "3:1,,3")]
    [InlineData("Array.prototype[1] = 'p'; function f(a, b, c) { return a + b + c; } var r = f(...[1, , 3]); delete Array.prototype[1]; r", "1p3")]
    [InlineData("var a = [1, 2]; Object.defineProperty(Array.prototype, 2, { get() { a.push(9); return 'g'; }, configurable: true }); a.length = 3; function f() { return [...arguments].join(); } var r = f(...a); delete Array.prototype[2]; r", "1,2,g,9")]
    [InlineData("var it = { [Symbol.iterator]() { var i = 0; return { next() { return { value: i++, done: i > 3 }; } }; } }; function f() { return [...arguments].join(); } f(...it)", "0,1,2")]
    [InlineData("var a = [1, 2]; a[Symbol.iterator] = function* () { yield 'own'; }; function f() { return [...arguments].join(); } f(...a)", "own")]
    [InlineData("var saved = Array.prototype[Symbol.iterator]; Array.prototype[Symbol.iterator] = function* () { yield 'proto'; }; function f() { return [...arguments].join(); } var r = f(...[1, 2]); Array.prototype[Symbol.iterator] = saved; r", "proto")]
    [InlineData("var proto = Object.getPrototypeOf([][Symbol.iterator]()); var saved = proto.next; proto.next = function () { return { done: true }; }; function f() { return arguments.length; } var r = f(...[1, 2]); proto.next = saved; r", "0")]
    [InlineData("var it = { [Symbol.iterator]() { return { next() { throw new RangeError('x'); } }; } }; function f() { } try { f(...it); } catch (e) { e.constructor.name }", "RangeError")]
    [InlineData("function f() { } try { f(...1); } catch (e) { e.constructor.name }", "TypeError")]
    [InlineData("class A { constructor(...a) { this.v = a.join(); } } class B extends A { } class C extends A { constructor(...a) { super(...a, 3); } } new B(1, 2).v + ';' + new C(1, 2).v + ';' + new A(...[4, 5]).v", "1,2;1,2,3;4,5")]
    [InlineData("var a = ['1 + 2']; eval(...a)", "3")]
    [InlineData("var o = { m() { return this === o && arguments.length; } }; o.m(...[1, 2]) + ',' + Math.max(...[1, 5, 3]) + ',' + String.fromCharCode(...[104, 105])", "2,5,hi")]
    [InlineData("function f() { return arguments.length; } f(...new Array(3000))", "3000")]
    [InlineData("function f() { return [...arguments].join('|'); } function g() { return Object.is(arguments[1], -0) + ':' + arguments.length; } var n = [1.5, NaN, -0, 2]; var o = [{}, 'x', null, undefined, true]; var m = [1, 'a', {}]; var big = Array.from({ length: 3000 }, (_, i) => i); var holes = [1, , 3]; Array.prototype[1] = 'p'; var r = [f(...n), f(...o), f(...m), g(0, ...big), f(...n, ...m, 7), g(...[], ...[1, -0]), f(...holes)].join(';'); delete Array.prototype[1]; r", "1.5|NaN|0|2;[object Object]|x|||true;1|a|[object Object];false:3001;1.5|NaN|0|2|1|a|[object Object]|7;true:2;1|p|3")]
    public void Evaluate_SpreadArguments(string code, string expected)
    {
        Assert.Equal(expected, Run(code));
    }

    [Theory]
    [InlineData("function f() { var s = 0; for (var i = 0; i < arguments.length; i++) s += arguments[i]; return s; } f(1, 2, 3) + f()", "6")]
    [InlineData("function f(a) { a = 5; return arguments[0]; } f(1)", "5")]
    [InlineData("function f(a) { 'use strict'; a = 5; return arguments[0]; } f(1)", "1")]
    [InlineData("function f(a) { var a = 7; return arguments[0]; } f(1)", "7")]
    [InlineData("function f(a) { (() => { a = 9; })(); return arguments[0]; } f(1)", "9")]
    [InlineData("function f(a) { eval('a = 3'); return arguments[0]; } f(1)", "3")]
    [InlineData("function f(a) { return [arguments[1], arguments[-0], arguments[1.5], arguments['0'], arguments.length].join(); } f(1, 2)", "2,1,,1,2")]
    [InlineData("Object.prototype[3] = 'p'; function f() { return arguments[3] + arguments[0]; } var r = f(1); delete Object.prototype[3]; r", "p1")]
    [InlineData("function f() { return arguments['callee'] === f; } f()", "true")]
    [InlineData("function f() { 'use strict'; try { return arguments['callee']; } catch (e) { return e.constructor.name; } } f()", "TypeError")]
    [InlineData("function f() { return typeof arguments[Symbol.iterator] + Object.prototype.toString.call(arguments); } f()", "function[object Arguments]")]
    [InlineData("function f() { return arguments[0](); } f(function () { return this.length; }, 1)", "2")]
    [InlineData("function f() { arguments[0] = 4; return arguments[0]; } f(1)", "4")]
    [InlineData("function f() { arguments.length = 4; return arguments.length; } f(1)", "4")]
    [InlineData("function f() { return (() => arguments[0])(); } f(8)", "8")]
    [InlineData("function f() { var g = () => arguments; return arguments[0] + g()[0]; } f(4)", "8")]
    [InlineData("function f(a) { delete arguments[0]; return arguments[0] + ',' + a; } f(1)", "undefined,1")]
    [InlineData("function f() { return arguments.length + [...arguments].join(); } f(1, 2)", "21,2")]
    [InlineData("function* g() { yield arguments.length; yield arguments[1]; } [...g(5, 6)].join()", "2,6")]
    [InlineData("function f() { return arguments[arguments.length - 1]; } f(1, 2, 3)", "3")]
    [InlineData("function f() { var o = { arguments: [7] }; with (o) { return arguments[0]; } } f(1)", "7")]
    [InlineData("function d(a) { return Reflect.ownKeys(a).map(k => { const x = Object.getOwnPropertyDescriptor(a, k); return String(k) + ':' + ('value' in x ? (typeof x.value === 'function' ? 'fn' : x.value) + (x.writable ? 'w' : '') : 'acc') + (x.enumerable ? 'e' : '') + (x.configurable ? 'c' : ''); }).join(' '); } function u() { return arguments; } function s() { 'use strict'; return arguments; } function m(a, b) { return arguments; } [u(1, 'x'), s(1, 'x'), m(1, 'x', 3), u()].map(a => { const t = d(a); a.extra = 1; a[5] = 2; delete a.length; return t + ' | ' + d(a); }).join(' ; ')", "0:1wec 1:xwec length:2wc callee:fnwc Symbol(Symbol.iterator):fnwc | 0:1wec 1:xwec 5:2wec callee:fnwc extra:1wec Symbol(Symbol.iterator):fnwc ; 0:1wec 1:xwec length:2wc callee:acc Symbol(Symbol.iterator):fnwc | 0:1wec 1:xwec 5:2wec callee:acc extra:1wec Symbol(Symbol.iterator):fnwc ; 0:1wec 1:xwec 2:3wec length:3wc callee:fnwc Symbol(Symbol.iterator):fnwc | 0:1wec 1:xwec 2:3wec 5:2wec callee:fnwc extra:1wec Symbol(Symbol.iterator):fnwc ; length:0wc callee:fnwc Symbol(Symbol.iterator):fnwc | 5:2wec callee:fnwc extra:1wec Symbol(Symbol.iterator):fnwc")]
    [InlineData("function u() { return arguments; } function m(a, b) { return arguments; } function f() { return [].slice.call(arguments).join(); } var p = { length: 4, 0: 'a', 2: 'c' }; Object.defineProperty(p, 1, { get() { p[3] = 'late'; return 'b'; } }); var arr = [1, , 3]; Array.prototype[1] = 'proto'; var r = [f.apply(null, p), f.apply(null, arr), f.apply(null, u(5, 6)), f.apply(null, m(7, 8)), Math.max.apply(null, { length: 2, 0: 1, 1: 9 })].join(';'); delete Array.prototype[1]; r", "a,b,c,late;1,proto,3;5,6;7,8;9")]
    public void Evaluate_ArgumentsAccess(string code, string expected)
    {
        Assert.Equal(expected, Run(code));
    }

    [Theory]
    [InlineData("var fs = []; for (let i = 0; i < 6; i++) { if (i % 2 === 0) fs.push(() => i); } fs.map(f => f()).join()", "0,2,4")]
    [InlineData("var fs = []; for (let i = 0; i < 6; i++) { if (i === 1) continue; if (i === 3) { fs.push(() => i); continue; } if (i === 5) break; fs.push(() => i++); } fs.map(f => f()).join() + ';' + fs.map(f => f()).join()", "0,2,3,4;1,3,3,5")]
    [InlineData("var fs = []; for (let i = 0, f = () => i; i < 3; i++) { fs.push(f, () => i); } fs.map(f => f()).join()", "0,0,0,1,0,2")]
    [InlineData("var fs = []; for (let i = 0; i < 4; fs.push(() => i), i++) { } fs.map(f => f()).join()", "1,2,3,4")]
    [InlineData("var fs = []; for (let i = 0; i < 4; i++) { { let j = i * 10; if (i > 1) fs.push(() => i + j); } } fs.map(f => f()).join()", "22,33")]
    [InlineData("var fs = []; for (let i = 0; i < 4; i++) { if (i === 2) eval('fs.push(() => i)'); } fs.map(f => f()).join()", "2")]
    [InlineData("var fs = []; for (let i = 0; i < 4; i++) { if (i === 2) fs.push(function* () { yield i; }); } fs[0]().next().value", "2")]
    [InlineData("var fs = []; for (let i = 0; i < 4; i++) { if (i === 1) fs.push(class { static v = i; m() { return i; } }); } fs[0].v + ',' + new fs[0]().m()", "1,1")]
    [InlineData("function* g() { for (let i = 0; i < 3; i++) { yield () => i; } } [...g()].map(f => f()).join()", "0,1,2")]
    [InlineData("var fs = []; for (let i = 0; i < 4; i++) { try { if (i === 2) throw 0; } catch { fs.push(() => i); } finally { if (i === 3) fs.push(() => i); } } fs.map(f => f()).join()", "2,3")]
    [InlineData("var fs = []; var o = { i: 'o' }; for (let k = 0; k < 3; k++) { with (o) { if (k === 1) fs.push(() => i + k); } } fs.map(f => f()).join()", "o1")]
    public void Evaluate_PerIterationEnvironments(string code, string expected)
    {
        Assert.Equal(expected, Run(code));
    }

    [Theory]
    [InlineData("function f(a, b) { } Object.getOwnPropertyNames(f).join()", "length,name,arguments,caller,prototype")]
    [InlineData("function f(a, b) { 'use strict'; } Object.getOwnPropertyNames(f).join()", "length,name,prototype")]
    [InlineData("var a = (x) => x; var o = { m() { } }; Object.getOwnPropertyNames(a).join() + ';' + Object.getOwnPropertyNames(o.m).join()", "length,name;length,name")]
    [InlineData("function* g() { } Object.getOwnPropertyNames(g).join() + ';' + (Object.getPrototypeOf(g.prototype) === Object.getPrototypeOf(function* () { }).prototype) + ',' + Object.hasOwn(g.prototype, 'constructor')", "length,name,prototype;true,false")]
    [InlineData("function f(a, b) { } var d = Object.getOwnPropertyDescriptor(f, 'prototype'); var l = Object.getOwnPropertyDescriptor(f, 'length'); [d.writable, d.enumerable, d.configurable, l.value, l.writable, l.configurable, f.prototype.constructor === f, Object.getOwnPropertyDescriptor(f.prototype, 'constructor').enumerable].join()", "true,false,false,2,false,true,true,false")]
    [InlineData("var fs = []; for (var i = 0; i < 3; i++) fs.push(function () { }); [fs[0] !== fs[1], fs[0].prototype !== fs[1].prototype, fs[1].prototype.constructor === fs[1], new fs[2]() instanceof fs[2]].join()", "true,true,true,true")]
    [InlineData("function mk() { return function f() { }; } var a = mk(), b = mk(); a.x = 1; a.prototype = 5; delete b.name; [a.x, a.prototype, b.x, typeof b.prototype, b.name, Object.getOwnPropertyNames(b).join()].join()", "1,5,,object,,length,arguments,caller,prototype")]
    [InlineData("var f = function named() { return named; }; [f() === f, f.name].join()", "true,named")]
    [InlineData("function mk(n) { return function () { 'use strict'; return n + (this === undefined ? 'u' : this.t) + (new.target === undefined ? '' : 'N'); }; } var fs = [mk(1), mk(2)]; var o = { t: 'o' }; var r = []; for (var i = 0; i < 6; i++) { var f = fs[i % 2]; r.push(i % 3 === 0 ? f.call(o) : i % 3 === 1 ? f() : typeof new f()); } r.join()", "1o,2u,object,2o,1u,object")]
    public void Evaluate_FunctionObjects(string code, string expected)
    {
        Assert.Equal(expected, Run(code));
    }

    // The prototype object of a function is created when the property is first read: no script can tell
    [Theory]
    [InlineData("var r = []; for (var f of [function () { }, function () { 'use strict'; }, function* () { }, async function* () { }]) { var before = Reflect.ownKeys(f).join(); f.prototype; r.push(before, before === Reflect.ownKeys(f).join()); } r.join('|')", "length,name,arguments,caller,prototype|true|length,name,prototype|true|length,name,prototype|true|length,name,prototype|true")]
    [InlineData("function f() { } var p = f.prototype; [p === f.prototype, p === f['proto' + 'type'], p === Object.getOwnPropertyDescriptor(f, 'prototype').value, p === Reflect.get(f, 'prototype'), p.constructor === f, Object.getPrototypeOf(p) === Object.prototype, Reflect.ownKeys(p).join()].join()", "true,true,true,true,true,true,constructor")]
    [InlineData("function f() { } var d = Object.getOwnPropertyDescriptor(f, 'prototype'); [typeof d.value, d.value === f.prototype, d.value.constructor === f, d.writable, d.enumerable, d.configurable].join()", "object,true,true,true,false,false")]
    [InlineData("var d = Object.getOwnPropertyDescriptors(function () { }); typeof d.prototype.value + Object.keys(d).join()", "objectlength,name,arguments,caller,prototype")]
    [InlineData("function f() { } Object.freeze(f); var p = f.prototype; f.prototype = 1; [Object.isFrozen(f), typeof p, p === f.prototype, p.constructor === f].join()", "true,object,true,true")]
    [InlineData("function f() { } Object.seal(f); f.prototype = 1; [Object.isSealed(f), Object.isFrozen(f), f.prototype].join()", "true,false,1")]
    [InlineData("function f() { } Object.preventExtensions(f); [Object.isFrozen(f), f.prototype.constructor === f].join()", "false,true")]
    [InlineData("function f() { } f.a = 1; f.b = 2; [JSON.stringify(Object.assign({}, f)), JSON.stringify({ ...f }), Object.values(f).join(), Object.entries(f).join('|'), Object.keys(f).join(), f.prototype.constructor === f, Reflect.ownKeys(f).join()].join(';')", "{\"a\":1,\"b\":2};{\"a\":1,\"b\":2};1,2;a,1|b,2;a,b;true;length,name,arguments,caller,prototype,a,b")]
    [InlineData("function f() { this.x = 1; } var o = new f(); [o instanceof f, Object.getPrototypeOf(o) === f.prototype, o.constructor === f, ({}) instanceof f].join()", "true,true,true,false")]
    [InlineData("function f() { } [Reflect.construct(Object, [], f) instanceof f, Reflect.construct(function () { }, [], f).constructor === f, new (f.bind(null))() instanceof f].join()", "true,true,true")]
    [InlineData("function f() { } var p = { x: 1 }; f.prototype = p; [f.prototype === p, new f().x, Reflect.ownKeys(f).join(), JSON.stringify(Object.getOwnPropertyDescriptor(f, 'prototype'))].join()", "true,1,length,name,arguments,caller,prototype,{\"value\":{\"x\":1},\"writable\":true,\"enumerable\":false,\"configurable\":false}")]
    [InlineData("function f() { } var p = {}; [Reflect.defineProperty(f, 'prototype', { value: p, writable: false }), f.prototype === p, Reflect.set(f, 'prototype', 1), f.prototype === p].join()", "true,true,false,true")]
    [InlineData("function f() { } [Reflect.defineProperty(f, 'prototype', { writable: false }), f.prototype.constructor === f, Reflect.defineProperty(f, 'prototype', { enumerable: true }), Reflect.defineProperty(f, 'prototype', { get() { } }), delete f.prototype].join()", "true,true,false,false,false")]
    [InlineData("function f() { } delete f.name; [f.prototype.constructor === f, Reflect.ownKeys(f).join()].join()", "true,length,arguments,caller,prototype")]
    [InlineData("function f() { } f.a = 1; delete f.a; f.b = 2; [f.prototype.constructor === f, Reflect.ownKeys(f).join()].join()", "true,length,name,arguments,caller,prototype,b")]
    [InlineData("function f() { } for (var i = 0; i < 100; i++) f['k' + i] = i; [f.prototype.constructor === f, f.k99, Reflect.ownKeys(f).length].join()", "true,99,105")]
    [InlineData("function read(f) { return f.prototype; } var r = []; for (var i = 0; i < 40; i++) { var f = function () { }; if (i % 3 === 0) f.prototype; if (i % 5 === 0) f.a = 1; var p = read(f); r.push(p !== undefined && p === read(f) && p.constructor === f); } r.every(x => x)", "true")]
    [InlineData("function write(f, v) { f.prototype = v; } function read(f) { return f.prototype; } var r = []; for (var i = 0; i < 40; i++) { var f = function () { }; if (i % 3 === 0) f.prototype; write(f, i); r.push(read(f) === i); } r.every(x => x)", "true")]
    [InlineData("function read(f, k) { return f[k]; } var r = []; for (var i = 0; i < 40; i++) { var f = function () { }; var p = read(f, 'prototype'); r.push(p.constructor === f && p === read(f, 'prototype') && read(f, 'length') === 0); } r.every(x => x)", "true")]
    [InlineData("function len(f) { return f.length + f.name + typeof f.call; } function f(a) { } var r = [len(f), len(f)]; f.prototype; r.push(len(f), len(f)); r.join()", "1ffunction,1ffunction,1ffunction,1ffunction")]
    [InlineData("function read(o) { return o.prototype; } function f() { } var o = Object.create(f); var r = [len(o), len(o)]; function len(o) { return o.length; } r.push(read(o) === read(o), read(o) === f.prototype, len(o)); f.prototype = 5; r.push(read(o)); o.prototype = 6; r.push(read(o), f.prototype, Object.hasOwn(o, 'prototype')); r.join()", "0,0,true,true,0,5,6,5,true")]
    [InlineData("function read(f) { return f.prototype; } var r = []; for (var i = 0; i < 300; i++) { var f = function () { }; for (var j = 0; j < i % 8; j++) f['p' + j] = j; r.push(read(f).constructor === f); } r.every(x => x)", "true")]
    [InlineData("function Base() { } class C extends Base { } [Object.getPrototypeOf(C.prototype) === Base.prototype, new C() instanceof Base, Object.getPrototypeOf(C) === Base].join()", "true,true,true")]
    [InlineData("function f() { } var k = []; for (var key in f) { k.push(key); } f.a = 1; for (var key in f) { k.push(key); f.prototype; } [k.join(), 'prototype' in f, Object.hasOwn(f, 'prototype'), f.propertyIsEnumerable('prototype')].join()", "a,true,true,false")]
    [InlineData("function* g() { } var i = g(); [Object.getPrototypeOf(i) === g.prototype, Reflect.ownKeys(g.prototype).length, i instanceof g].join()", "true,0,true")]
    [InlineData("async function* g() { } var i = g(); [Object.getPrototypeOf(i) === g.prototype, Object.getPrototypeOf(g.prototype) === Object.getPrototypeOf((async function* () { }).prototype)].join()", "true,true")]
    public void Evaluate_LazyFunctionPrototype(string code, string expected)
    {
        Assert.Equal(expected, Run(code));
    }

    [Theory]
    [InlineData("var o = { a: 1, b: 2, c: 3, d: 4, e: 5, f: 6, g: 7, h: 8, i: 9, j: 10 }; o.k = 11; [Object.keys(o).join(''), Object.values(o).join()].join()", "abcdefghijk,1,2,3,4,5,6,7,8,9,10,11")]
    [InlineData("var o = { __proto__: null, a: 1, b: 2, c: 3, d: 4, e: 5, f: 6, g: 7, h: 8, i: 9, j: 10 }; [Object.getPrototypeOf(o), Object.keys(o).join('')].join()", ",abcdefghij")]
    [InlineData("var o = { a: 1, a: 2, b: 1, b: 2, c: 1, c: 2, d: 1, d: 2, e: 1, e: 2 }; o.f = 3; JSON.stringify(o)", "{\"a\":2,\"b\":2,\"c\":2,\"d\":2,\"e\":2,\"f\":3}")]
    [InlineData("var x = 'x'; var o = { a: 1, 1: 'i', [x + 1]: 2, get b() { return this.a; }, c: 3, ...{ d: 4, e: 5 }, f() { return 6; }, g: 7, h: 8, i: 9, j: 10, k: 11 }; [Reflect.ownKeys(o).join(), o.b, o.f(), o.x1, o[1], o.k].join()", "1,a,x1,b,c,d,e,f,g,h,i,j,k,1,6,2,i,11")]
    [InlineData("var __proto__ = 5; var o = { __proto__, a: 1, b: 2, c: 3, d: 4, e: 5, f: 6, g: 7, h: 8, i: 9 }; [Object.hasOwn(o, '__proto__'), Object.keys(o).length].join()", "true,10")]
    [InlineData("var c = ''; for (var i = 0; i < 100; i++) c += 'p' + i + ': ' + i + ','; var o = eval('({' + c + '})'); [Object.keys(o).length, o.p0, o.p63, o.p64, o.p99].join()", "100,0,63,64,99")]
    public void Evaluate_LargeObjectLiteral(string code, string expected)
    {
        Assert.Equal(expected, Run(code));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void LargeObjectLiteral_AllocatesItsSlotsOnce(bool compile)
    {
        const int PropertyCount = 24;
        const int ObjectCount = 1000;
        using var engine = new JsEngine(compile ? new JsEngineOptions { CompilationThreshold = 1 } : new JsEngineOptions { EnableCompilation = false });
        var realm = engine.CreateRealm();
        using var scope = engine.Enter();
        var members = string.Join(", ", Enumerable.Range(0, PropertyCount).Select(i => $"p{i}: {i}"));
        realm.Evaluate($"globalThis.create = () => {{ for (let i = 0; i < {ObjectCount}; i++) ({{ {members} }}); }}; create()");
        var allocated = GC.GetAllocatedBytesForCurrentThread();
        realm.Evaluate("create()");
        allocated = (GC.GetAllocatedBytesForCurrentThread() - allocated) / ObjectCount;

        // The slots that double from 8 would take 8 + 16 + 32 values of 16 bytes
        Assert.True(allocated < (PropertyCount * 16) + 200, $"{allocated} bytes per object");
    }

    [Fact]
    public void LazyFunctionPrototype_IsCreatedOnFirstRead()
    {
        using var engine = new JsEngine();
        var realm = engine.CreateRealm();
        using var scope = engine.Enter();
        var function = realm.Evaluate("globalThis.f = function () { }; f.a = 1; Reflect.ownKeys(f); Object.assign({}, f); f.length; f(); f").AsObject();
        Assert.True(((Shape)function.Map!).LazySlot >= 0);

        var prototype = realm.Evaluate("f.prototype").AsObject();
        Assert.Equal(-1, ((Shape)function.Map!).LazySlot);
        Assert.Same(prototype, function.GetProperty("prototype").AsObject());

        // The functions that get the same properties in the same order have the same shape once their prototypes are created
        var other = realm.Evaluate("globalThis.g = function () { }; g.prototype; g.a = 1; g").AsObject();
        Assert.Same(function.Map, other.Map);

        // The prototype is not created when it is replaced
        Assert.Equal(-1, ((Shape)realm.Evaluate("globalThis.h = function () { }; h.prototype = null; h").AsObject().Map!).LazySlot);
    }

    [Fact]
    public void ShapeTransitions_DoNotKeepTheUnusedShapes()
    {
        using var engine = new JsEngine();
        var realm = engine.CreateRealm();
        using var scope = engine.Enter();
        realm.Execute("function create(...names) { const o = {}; for (const name of names) o[name] = name; return o; }");
        var kept = realm.Evaluate("globalThis.kept = create('kept1', 'kept2')").AsObject();
        var shapes = CreateShapes(realm);
        for (var i = 0; i < 20 && CountAlive(shapes) > 300; i++)
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
        }

        // The first transitions of the engine are strong
        Assert.True(CountAlive(shapes) <= 300, $"{CountAlive(shapes)} shapes are alive");

        // The shapes in use are still shared, and the collected ones are created again
        Assert.Same(kept.Map, realm.Evaluate("create('kept1', 'kept2')").AsObject().Map);
        Assert.Same(realm.Evaluate("globalThis.a = create('id4999', 'x')").AsObject().Map, realm.Evaluate("create('id4999', 'x')").AsObject().Map);
        Assert.Equal("id4999,x,kept1,kept2", realm.Evaluate("Object.keys(a).concat(Object.keys(kept)).join()").AsString());

        [MethodImpl(MethodImplOptions.NoInlining)]
        static List<WeakReference<Shape>> CreateShapes(JsRealm realm)
        {
            var result = new List<WeakReference<Shape>>();
            for (var i = 0; i < 5000; i++)
            {
                var name = i.ToString(System.Globalization.CultureInfo.InvariantCulture);
                result.Add(new((Shape)realm.Evaluate($"create('id{name}', 'value')").AsObject().Map!));
            }

            return result;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        static int CountAlive(List<WeakReference<Shape>> shapes) => shapes.Count(static shape => shape.TryGetTarget(out _));
    }

    [Fact]
    public void LazyFunctionPrototype_HostReads()
    {
        using var engine = new JsEngine();
        var realm = engine.CreateRealm();
        using var scope = engine.Enter();
        var function = realm.Evaluate("(function () { })").AsObject();
        Assert.True(function.TryGetOwnProperty("prototype", out var prototype));
        Assert.Same(prototype.Value.AsObject(), function.GetProperty("prototype").AsObject());
        Assert.Same(function, prototype.Value.AsObject().GetProperty("constructor").AsObject());
    }

    [Theory]
    [InlineData("1 + 2", "3")]
    [InlineData("'a' + 1", "a1")]
    [InlineData("var x = 1; x += 2; x", "3")]
    [InlineData("let x = 2; x ** 10", "1024")]
    [InlineData("function f(a, b) { return a * b; } f(6, 7)", "42")]
    [InlineData("var f = function fact(n) { return n <= 1 ? 1 : n * fact(n - 1); }; f(10)", "3628800")]
    [InlineData("var s = 0; for (var i = 0; i < 10; i++) { s += i; } s", "45")]
    [InlineData("var s = 0; for (let i = 0; i < 10; i++) { if (i === 5) continue; if (i === 8) break; s += i; } s", "23")]
    [InlineData("var fs = []; for (let i = 0; i < 3; i++) fs.push(() => i); fs.map(f => f()).join()", "0,1,2")]
    [InlineData("var o = { a: 1, get b() { return this.a + 1; } }; o.b", "2")]
    [InlineData("var r; try { throw new Error('x'); } catch (e) { r = e.message; } finally { r += '!'; } r", "x!")]
    [InlineData("function f() { try { return 1; } finally { g = 2; } } var g; f() + g", "3")]
    [InlineData("var log = []; a: for (var i = 0; i < 6; i++) { b: for (var j = 0; j < 2; j++) { try { try { if (i === 0) break b; if (i === 1) continue a; if (i === 2) break b; if (i === 3) continue b; if (i === 4) continue a; if (i === 5) break a; } finally { log.push('f' + i + j); } } finally { log.push('g' + i + j); } log.push('end'); } log.push('b' + i); } log.join()", "f00,g00,b0,f10,g10,f20,g20,b2,f30,g30,f31,g31,b3,f40,g40,f50,g50")]
    [InlineData("var log = []; function f(n) { a: { b: { using r = { [Symbol.dispose]() { log.push('d' + n); } }; if (n === 0) break a; if (n === 1) break b; if (n === 2) break a; if (n === 3) return 'r'; log.push('n'); } log.push('b'); } return 'e'; } for (var i = 0; i < 5; i++) log.push(f(i)); log.join()", "d0,e,d1,b,e,d2,e,d3,r,n,d4,b,e")]
    [InlineData("class A { #x = 1; static s = 5; get x() { return this.#x; } } new A().x + A.s", "6")]
    [InlineData("class A { constructor(v) { this.v = v; } } class B extends A { constructor() { super(3); } m() { return this.v; } } new B().m()", "3")]
    [InlineData("class R { constructor(o) { return o; } } class F extends R { #x = 1; } try { new F(Object.preventExtensions({})); 'added' } catch (e) { e.constructor.name }", "TypeError")]
    [InlineData("class R { constructor(o) { return o; } } class M extends R { #m() { } } try { new M(Object.freeze({})); 'added' } catch (e) { e.constructor.name }", "TypeError")]
    [InlineData("class R { constructor(o) { return o; } } class F extends R { #x = 1; static inc(o) { return ++o.#x; } } var o = new F({}); Object.freeze(o); F.inc(o)", "2")]
    [InlineData("var [a, , b = 3, ...c] = [1, 2, undefined, 4, 5]; a + b + c.length", "6")]
    [InlineData("var { a, b: { c }, ...rest } = { a: 1, b: { c: 2 }, d: 3, e: 4 }; a + c + Object.keys(rest).join()", "3d,e")]
    [InlineData("function* g() { yield 1; yield 2; return 3; } [...g()].join()", "1,2")]
    [InlineData("var a = []; for (var k in { x: 1, y: 2 }) a.push(k); a.join()", "x,y")]
    [InlineData("var a = []; for (const v of [1, 2, 3]) a.push(v * 2); a.join()", "2,4,6")]
    [InlineData("eval('var z = 4; z * 2')", "8")]
    [InlineData("typeof undeclared", "undefined")]
    [InlineData("`a${1 + 1}b`", "a2b")]
    [InlineData("var o = { a: { b: null } }; String(o?.a?.b?.c)", "undefined")]
    [InlineData("var x = null; x ?? 'default'", "default")]
    [InlineData("[1, 2, 3].reduce((a, b) => a + b, 0)", "6")]
    [InlineData("(function () { return arguments.length; })(1, 2, 3)", "3")]
    [InlineData("switch (3) { case 1: 'one'; break; case 3: 'three'; break; default: 'other'; }", "three")]
    [InlineData("label: for (var i = 0; i < 3; i++) { for (var j = 0; j < 3; j++) { if (j === 1) continue label; if (i === 2) break label; } } i", "2")]
    [InlineData("new Function('a', 'b', 'return a + b')(1, 2)", "3")]
    [InlineData("var r = 0; Promise.resolve(5).then(v => { globalThis.r = v; }); r", "0")]
    [InlineData("var x = []; for (var k = 0; k <= 32; k++) x[Math.pow(2, k) - 2] = k; x.length + ',' + x[4294967294] + ',' + x[2147483646]", "4294967295,32,31")]
    [InlineData("var n = 0; function f() { n++; } var r = []; for (var code of ['f() = 1', 'f() += 1', 'f()++', '--f()', 'for (f() in [1]) {}', 'for (f() of [1]) {}']) { try { eval(code); } catch (e) { r.push(e.constructor.name); } } r.length + ',' + r[0] + ',' + n", "6,ReferenceError,6")]
    [InlineData("class C extends Object { constructor() { super(); try { return 0; } catch (e) { return; } } } var r; try { new C(); } catch (e) { r = e.constructor.name; } r", "TypeError")]
    [InlineData("class C extends Object { constructor() { try { return; } catch (e) { super(); } } } var r; try { new C(); } catch (e) { r = e.constructor.name; } r", "ReferenceError")]
    [InlineData("class C extends class { } { constructor() { try { throw null; } catch (e) { return; } finally { super(); } } } typeof new C()", "object")]
    [InlineData("class C extends class { } { constructor() { var f = () => super(); try { return; } finally { f(); } } } typeof new C()", "object")]
    [InlineData("var iter = { [Symbol.iterator]() { return this; }, next() { return { done: false }; }, return() { this.f(); return { done: true }; } }; class C extends class { } { constructor() { iter.f = () => super(); for (var k of iter) { return; } } } typeof new C()", "object")]
    [InlineData("var r; (function () { eval('let f = 123; { function f() { } } r = f;'); })(); r", "123")]
    [InlineData("var r; (function () { eval('{ function f() { } } r = typeof f;'); })(); r", "function")]
    [InlineData("function f() { var r = typeof arguments; var arguments; return r + typeof arguments; } f()", "objectobject")]
    [InlineData("function f() { { function arguments() { } } return String(arguments); } f()", "[object Arguments]")]
    [InlineData("var obj = { x: 1 }; with (obj) { var x = delete obj.x; } [obj.x, x].join()", "true,")]
    [InlineData("var f = (p = eval('var y = 1'), q = () => y) => y + q(); [f(), typeof y].join()", "2,undefined")]
    [InlineData("function f(p = eval('var y = 1')) { return y; } [f(), typeof y].join()", "1,undefined")]
    [InlineData("var f = (p = eval('var y = 1'), y) => { }; var r; try { f(); } catch (e) { r = e.constructor.name; } [r, typeof y].join()", "SyntaxError,undefined")]
    [InlineData("var o = { undefined: 40 }; var n = 0; [o?.[undefined], (void 0)?.[n++], n].join()", "40,,0")]
    [InlineData("var key = { toString() { throw new Error('key'); } }; var r = []; for (var base of [null, undefined]) { try { base[key]; } catch (e) { r.push(e.constructor.name); } try { base[key] = 1; } catch (e) { r.push(e.constructor.name); } } r.join()", "TypeError,TypeError,TypeError,TypeError")]
    [InlineData("var proto = { p: 1 }; var proto2 = { p: -1 }; var obj = { __proto__: proto, m() { return ++super[key]; }, n() { super[key] += 5; return obj.p; }, g() { return super[key]; } }; var key = { toString() { Object.setPrototypeOf(obj, proto2); return 'p'; } }; var r = [obj.m()]; Object.setPrototypeOf(obj, proto); delete obj.p; r.push(obj.n()); Object.setPrototypeOf(obj, proto); r.push(obj.g()); r.join()", "2,6,1")]
    [InlineData("var obj = { m() { super.x = 8; Object.freeze(obj); super.y = 9; super['z'] = 10; return Object.keys(obj).join(); } }; obj.m()", "m,x")]
    [InlineData("var r; class C extends class { } { m() { super[(() => { throw new RangeError(); })()] = (() => { throw new Error(); })(); } } try { new C().m(); } catch (e) { r = e.constructor.name; } r", "RangeError")]
    [InlineData("var str = 'abc'; var r; try { str.slice(0, 1).foo(''); } catch (e) { r = e.message; } r", "str.slice(...).foo is not a function")]
    [InlineData("var o = { f() { return []; } }; var r; try { (o.f(')')[0])(); } catch (e) { r = e.message; } r", "o.f(...)[0] is not a function")]
    [InlineData("var o = { a: {} }; var r; try { new o.a(1); } catch (e) { r = e.message; } r", "o.a is not a constructor")]
    [InlineData("var r; try { (1 + 2).foo(); } catch (e) { r = e.message; } r", "(1 + 2).foo is not a function")]
    [InlineData("var fn, g, h; (fn) = function () { }; g = function () { }; (h) ??= () => { }; JSON.stringify([fn.name, g.name, h.name])", "[\"\",\"g\",\"\"]")]
    [InlineData("var log = []; var source = { get p() { log.push('get'); } }; var env = new Proxy({}, { has(t, key) { log.push('has ' + String(key)); return false; } }); var target; with (env) { var { p: target = 0 } = source; } log.join()", "has source,has target,get")]
    public void Evaluate(string code, string expected)
    {
        Assert.Equal(expected, Run(code));
    }

    // The inline caches of the property accesses: each script fills the cache of an access, then changes the objects
    [Theory]
    [InlineData("function get(o) { return o.x; } var p = { x: 1 }; var o = Object.create(p); var r = [get(o), get(o)]; o.x = 2; r.push(get(o)); delete o.x; r.push(get(o)); p.x = 3; r.push(get(o)); r.join()", "1,1,2,1,3")]
    // A property that neither the receiver nor its prototypes have: the cache is invalidated when one of them gets it
    [InlineData("function get(o) { return o.x; } var p = {}; var o = Object.create(p); o.y = 1; var r = [get(o), get(o)]; p.x = 'p'; r.push(get(o)); delete p.x; r.push(get(o)); Object.prototype.x = 'O'; r.push(get(o)); delete Object.prototype.x; r.push(get(o)); Object.setPrototypeOf(o, { x: 'q' }); r.push(get(o)); var d = {}; for (var i = 0; i < 100; i++) d['k' + i] = i; r.push(get(d), get(d)); d.x = 'd'; r.push(get(d)); var b = Object.create(p); r.push(get(b)); Object.defineProperty(p, 'x', { get() { return 'g'; }, configurable: true }); r.push(get(b)); o.x = 'own'; r.push(get(o)); r.join()", ",,p,,O,,q,,,d,,g,own")]
    [InlineData("function get(o) { return o.x; } var objs = []; for (var i = 0; i < 30; i++) { var o = {}; o['k' + i] = i; objs.push(o); } var a = objs.map(get).filter(v => v === undefined).length; Object.prototype.x = 1; var b = objs.map(get).filter(v => v === 1).length; delete Object.prototype.x; objs[3].x = 'own'; [a, b, objs.map(get).filter(v => v === undefined).length, get(objs[3])].join()", "30,30,29,own")]
    [InlineData("function get(o) { return o.x; } var p = { x: 1 }; var q = { x: 2 }; var o = Object.create(p); var r = [get(o), get(o)]; Object.setPrototypeOf(o, q); r.push(get(o)); Object.setPrototypeOf(q, p); delete q.x; r.push(get(o)); r.join()", "1,1,2,1")]
    [InlineData("function get(o) { return o.x; } var p = { x: 1 }; var m = {}; Object.setPrototypeOf(m, p); var o = Object.create(m); var r = [get(o), get(o)]; m.x = 5; r.push(get(o)); Object.defineProperty(m, 'x', { get() { return 6; } }); r.push(get(o)); r.join()", "1,1,5,6")]
    [InlineData("function get(o) { return o.x; } var o = { get x() { return 1; } }; var r = [get(o), get(o)]; Object.defineProperty(o, 'x', { get() { return 2; } }); r.push(get(o)); Object.defineProperty(o, 'x', { value: 3 }); r.push(get(o)); r.join()", "1,1,2,3")]
    [InlineData("function get(o) { return o.x; } var a = { x: 1, y: 2 }; var b = { x: 3, y: 4 }; var c = { y: 5, x: 6 }; [get(a), get(b), get(c), get(a), get({}), get([])].join()", "1,3,6,1,,")]
    [InlineData("function set(o, v) { 'use strict'; o.x = v; } var o = { x: 1 }; set(o, 2); set(o, 3); Object.freeze(o); var r; try { set(o, 4); } catch (e) { r = e.constructor.name; } [o.x, r].join()", "3,TypeError")]
    // The setters: the cache of a Set calls the setter of an accessor of the receiver or of a prototype, and is invalidated as the cache of a Get
    [InlineData("function set(o, v) { o.x = v; } var log = []; var o = { set x(v) { log.push('a' + v); } }; set(o, 1); set(o, 2); Object.defineProperty(o, 'x', { set(v) { log.push('b' + v); } }); set(o, 3); set(o, 4); Object.defineProperty(o, 'x', { value: 0, writable: true }); set(o, 5); var r = [o.x]; Object.defineProperty(o, 'x', { set(v) { log.push('c' + v); } }); set(o, 6); delete o.x; set(o, 7); set(o, 8); [log.join(), r, o.x, Object.getOwnPropertyDescriptor(o, 'x').writable].join()", "a1,a2,b3,b4,c6,5,8,true")]
    [InlineData("function set(o, v) { o.x = v; } var log = []; class P { set x(v) { log.push('P' + v); } } var o = new P(); set(o, 1); set(o, 2); Object.defineProperty(P.prototype, 'x', { set(v) { log.push('Q' + v); } }); set(o, 3); set(o, 4); delete P.prototype.x; set(o, 5); set(o, 6); [log.join(), Object.hasOwn(o, 'x'), o.x].join()", "P1,P2,Q3,Q4,true,6")]
    [InlineData("function set(o, v) { o.x = v; } var log = []; var p = { set x(v) { log.push('p' + v); } }; var q = { set x(v) { log.push('q' + v); } }; var o = Object.create(p); set(o, 1); set(o, 2); Object.setPrototypeOf(o, q); set(o, 3); set(o, 4); Object.setPrototypeOf(o, {}); set(o, 5); var m = Object.create(p); var c = Object.create(m); set(c, 6); set(c, 7); Object.defineProperty(m, 'x', { value: 0, writable: true }); set(c, 8); var b = Object.create(p); set(b, 9); [log.join(), o.x, c.x, m.x, Object.hasOwn(b, 'x')].join()", "p1,p2,q3,q4,p6,p7,p9,5,8,0,false")]
    [InlineData("function set(o, v) { o.x = v; } var log = []; var o = { get x() { return 'g'; }, set x(v) { log.push(v); } }; set(o, 1); set(o, 2); Object.defineProperty(o, 'x', { set: undefined }); set(o, 3); set(o, 4); var c = Object.create(o); set(c, 5); set(c, 6); var g = { get x() { return 'h'; } }; set(g, 7); set(g, 8); [log.join(), o.x, Object.hasOwn(c, 'x'), g.x].join()", "1,2,g,false,h")]
    [InlineData("function set(o, v) { 'use strict'; o.x = v; } var log = []; var p = { set x(v) { log.push(v); } }; var o = Object.create(p); set(o, 1); set(o, 2); Object.defineProperty(p, 'x', { set: undefined }); var r = []; for (var i = 0; i < 2; i++) { try { set(o, 3); } catch (e) { r.push(e.constructor.name); } } var g = { get x() { return 1; } }; for (var i = 0; i < 3; i++) { try { set(g, 4); } catch (e) { r.push(e.constructor.name); } } Object.defineProperty(p, 'x', { set(v) { log.push('n' + v); } }); set(o, 5); [log.join(), r.join(), Object.hasOwn(o, 'x')].join(';')", "1,2,n5;TypeError,TypeError,TypeError,TypeError,TypeError;false")]
    [InlineData("function set(o, v) { 'use strict'; o.x = v; } var log = []; class P { set x(v) { log.push(v); } } var a = new P(); var b = Object.freeze(new P()); var c = Object.freeze({ set x(v) { log.push('c' + v); } }); for (var i = 0; i < 3; i++) { set(a, i); set(b, 'b' + i); set(c, i); } Object.freeze(a); set(a, 'f'); var w = Object.freeze({ set x(v) { 'use strict'; this.y = v; } }); var r; try { set(w, 1); set(w, 2); } catch (e) { r = e.constructor.name; } [log.join(), Object.isFrozen(a), r, w.y].join(';')", "0,b0,c0,1,b1,c1,2,b2,c2,f;true;TypeError;")]
    [InlineData("function set(o, v) { o.x = v; } var p = {}; Object.defineProperty(p, 'x', { set: function (v) { this.y = v; this.n = arguments.length; this.self = this; } }); var a = Object.create(p); var b = Object.create(p); b.z = 1; set(a, 1); set(a, 2); set(b, 3); set(b, 4); var own = { set x(v) { this.y = v; this.self = this; } }; var d = Object.create(own); set(own, 5); set(d, 6); set(own, 7); [a.y, b.y, a.n, a.self === a, b.self === b, Object.hasOwn(p, 'y'), own.y, d.y, own.self === own, d.self === d].join()", "2,4,1,true,true,false,7,6,true,true")]
    [InlineData("function set(o, v) { o.x = v; } var log = []; var o = {}; for (var i = 0; i < 100; i++) o['k' + i] = i; delete o.k5; Object.defineProperty(o, 'x', { set(v) { log.push(v); }, configurable: true }); set(o, 1); set(o, 2); Object.defineProperty(o, 'x', { set(v) { log.push('n' + v); } }); set(o, 3); delete o.x; set(o, 4); var c = Object.create(o); var e = Object.create(o); e.e = 1; Object.defineProperty(o, 'w', { set(v) { log.push('w' + v); }, configurable: true }); function setW(t, v) { t.w = v; } setW(c, 5); setW(e, 6); setW(c, 7); delete o.w; setW(c, 8); [log.join(), o.x, c.w].join()", "1,2,n3,w5,w6,w7,4,8")]
    [InlineData("function set(o, v) { o.x = v; } var log = []; var p = { set x(v) { log.push(this.k); } }; var objs = []; for (var i = 0; i < 30; i++) { var o = Object.create(p); o['k' + i] = i; o.k = i; objs.push(o); } objs.forEach(o => set(o, 0)); objs.forEach(o => set(o, 0)); Object.defineProperty(p, 'x', { set(v) { log.push('n'); } }); set(objs[0], 0); set(objs[29], 0); delete p.x; set(objs[1], 'own'); [log.length, log[0], log[59], log[60], log[61], objs[1].x, Object.hasOwn(objs[2], 'x')].join()", "62,0,29,n,n,own,false")]
    [InlineData("function setp(o, v) { o.__proto__ = v; } var a = {}; var p1 = { n: 1 }; var p2 = { n: 2 }; setp(a, p1); setp(a, p2); var r = [a.n]; setp(a, p1); r.push(a.n); var b = Object.create(null); setp(b, p1); r.push(Object.getPrototypeOf(b) === p1, Object.hasOwn(b, '__proto__')); var log = []; Object.defineProperty(Array.prototype, 'x', { set(v) { log.push(this.length); }, configurable: true }); function set(o, v) { o.x = v; } set([1, 2], 0); set([1], 0); delete Array.prototype.x; set([], 0); r.concat(log).join()", "2,1,false,true,2,1")]
    [InlineData("function set(o) { o.x = 1; } var p = {}; var a = Object.create(p); var b = Object.create(p); set(a); var log = []; Object.defineProperty(p, 'x', { set(v) { log.push(v); } }); set(b); [a.x, Object.hasOwn(b, 'x'), log.join()].join()", "1,false,1")]
    [InlineData("function set(o) { 'use strict'; o.x = 1; } var p = {}; set(Object.create(p)); Object.defineProperty(p, 'x', { value: 0, writable: false }); var r; try { set(Object.create(p)); } catch (e) { r = e.constructor.name; } r", "TypeError")]
    [InlineData("function set(o) { 'use strict'; o.y = 1; } var a = { x: 0 }; var b = { x: 0 }; set(a); Object.preventExtensions(b); var r; try { set(b); } catch (e) { r = e.constructor.name; } [a.y, b.y, r].join()", "1,,TypeError")]
    [InlineData("function make(v) { return { a: v, b: v + 1 }; } var x = make(1); var y = make(2); Object.keys(y).join() + ',' + y.a + ',' + y.b + ',' + x.b", "a,b,2,3,2")]
    [InlineData("function len(a) { return a.length; } var r = [len([1, 2]), len([1, 2, 3]), len({ length: 7 }), len('abcd'), len([])]; r.join()", "2,3,7,4,0")]
    [InlineData("function get(o) { return o.x; } var o = {}; for (var i = 0; i < 100; i++) o['k' + i] = i; o.x = 'big'; var r = [get(o), get(o)]; delete o.k5; o.x = 'changed'; r.push(get(o)); r.join()", "big,big,changed")]
    [InlineData("function get(o) { return o.toString === Object.prototype.toString; } var r = [get({}), get({})]; Object.prototype.toString = function () { }; r.push(get({}), get(Object.create(null))); r.join()", "true,true,true,false")]
    [InlineData("var x = 1; function f() { return x; } var r = [f(), f()]; x = 2; r.push(f()); r.join()", "1,1,2")]
    [InlineData("function get(o) { return o.x; } var s = 0; for (var i = 0; i < 60; i++) { var o = {}; o['p' + (i % 30)] = 0; o.x = i; s += get(o); } var p = { x: 100 }; s + get(Object.create(p)) + get({ x: 1000 })", "2870")]
    [InlineData("function f() { return target; } globalThis.target = 'a'; var r = [f(), f()]; for (var i = 0; i < 40; i++) globalThis['g' + i] = i; for (var i = 0; i < 40; i++) delete globalThis['g' + i]; for (var i = 0; i < 40; i++) globalThis['h' + i] = i; globalThis.target = 'b'; r.push(f()); r.join()", "a,a,b")]
    [InlineData("function up(s) { return s.toUpperCase(); } var r = [up('a'), up('b')]; String.prototype.toUpperCase = function () { return 'X'; }; r.push(up('c')); delete String.prototype.toUpperCase; r.push(typeof 'd'.toUpperCase); r.join()", "A,B,X,undefined")]
    [InlineData("function len(s) { return s.length; } function fix(n) { return n.toFixed; } [len('ab'), len('abc'), len([1]), typeof fix(1), typeof fix(true), typeof fix(2)].join()", "2,3,1,function,undefined,function")]
    // Polymorphic sites (up to 4 receivers) and megamorphic sites (the cache of the engine): the entries are validated like a single entry
    [InlineData("function get(o) { return o.x; } var p = { x: 'p' }; var a = Object.create(p); a.a = 1; var b = Object.create(p); b.b = 1; var c = { x: 'c' }; var r = [get(a), get(b), get(c), get(a), get(b), get(c)]; p.x = 'q'; r.push(get(a), get(b), get(c)); Object.defineProperty(p, 'x', { get() { return 'g' + this.a; } }); r.push(get(a), get(b)); delete p.x; r.push(get(a)); r.join()", "p,p,c,p,p,c,q,q,c,g1,gundefined,")]
    [InlineData("class A { get v() { return 'A' + this.n; } } class B { get v() { return 'B' + this.n; } } function get(o) { return o.v; } var a = new A(); a.n = 1; var b = new B(); b.n = 2; var r = [get(a), get(b), get(a), get(b)]; Object.setPrototypeOf(b, A.prototype); r.push(get(b)); r.join()", "A1,B2,A1,B2,A2")]
    [InlineData("class C { m() { return 'a'; } } var P = C.prototype; function call(o) { return o.m(); } var o = new C(); var r = ''; for (var i = 0; i < 400; i++) { if (i < 60 || i % 70 === 0) P['x' + i] = i; if (i === 50) P.m = () => 'b'; if (i === 150) delete P.m; if (i === 150) P.m = () => 'c'; if (i === 300) o.m = () => 'd'; r += call(o); } r.replace(/(.)\\1*/g, m => m[0] + m.length)", "a50b100c150d100")]
    [InlineData("var P = { x: 1 }; var a = Object.create(P), b = Object.create(P); b.b = 1; function get(o) { return o.x; } function set(o, v) { o.y = v; } var s = 0; var log = 0; for (var i = 0; i < 300; i++) { if (i < 80) P['z' + i] = i; if (i === 100) P.x = 2; if (i === 200) Object.defineProperty(P, 'y', { set(v) { log++; }, configurable: true }); s += get(i & 1 ? a : b); set(Object.create(P), i); } [s, log].join()", "500,100")]
    [InlineData("function get(o) { return o.x; } function make(i) { var o = Object.create(i % 3 ? p : q); o['k' + i] = i; if (i % 3 === 0) o.x = i; return o; } var p = { x: 'p' }; var q = {}; var objs = []; for (var i = 0; i < 30; i++) objs.push(make(i)); var r = [objs.map(get).join(''), objs.map(get).join('')]; p.x = 'P'; q.x = 'Q'; r.push(objs.map(get).join('')); Object.setPrototypeOf(objs[1], q); Object.defineProperty(p, 'x', { get() { return this.k2 === undefined ? '-' : '+'; } }); r.push(objs.map(get).join('')); r.join()", "0pp3pp6pp9pp12pp15pp18pp21pp24pp27pp,0pp3pp6pp9pp12pp15pp18pp21pp24pp27pp,0PP3PP6PP9PP12PP15PP18PP21PP24PP27PP,0Q+3--6--9--12--15--18--21--24--27--")]
    [InlineData("function set(o, v) { o.x = v; } function make(i) { var o = Object.create(p); o['k' + i] = i; return o; } var p = {}; var objs = []; for (var i = 0; i < 30; i++) objs.push(make(i)); objs.forEach(o => set(o, 1)); objs.forEach(o => set(o, 2)); var fresh = []; for (var i = 0; i < 30; i++) fresh.push(make(i)); fresh.slice(0, 10).forEach(o => set(o, 3)); var log = []; Object.defineProperty(p, 'x', { set(v) { log.push(v); }, configurable: true }); fresh.forEach(o => set(o, 4)); [objs.every(o => o.x === 2), fresh.filter(o => Object.hasOwn(o, 'x')).length, log.length].join()", "true,10,20")]
    [InlineData("function set(o, v) { 'use strict'; o.x = v; } var objs = []; for (var i = 0; i < 30; i++) { var o = {}; o['k' + i] = i; o.x = 0; objs.push(o); } objs.forEach(o => set(o, 1)); Object.freeze(objs[3]); var r; try { objs.forEach(o => set(o, 2)); } catch (e) { r = e.constructor.name; } [r, objs[3].x, objs[2].x, objs[4].x].join()", "TypeError,1,2,1")]
    [InlineData("function len(a) { return a.length; } var items = ['ab', [1, 2, 3], new Uint8Array(4), { length: 5 }, function (a, b) { }, 'xyz']; for (var i = 0; i < 20; i++) { var o = { length: i }; o['k' + i] = 0; items.push(o); } var s = 0; for (var j = 0; j < 3; j++) for (var x of items) s += len(x); s", "627")]
    // The typed arrays have ordinary named properties, except the canonical numeric strings, which never reach the prototypes
    [InlineData("function len(a) { return a.length; } function get(a) { return a.x; } var s = 0; var r = []; for (var i = 0; i < 30; i++) { var t = i % 2 ? new Float32Array(i) : new Uint8Array(i); t.x = i; s += len(t) + get(t); } r.push(s); Object.defineProperty(Float32Array.prototype, 'length', { value: -1, configurable: true }); r.push(len(new Float32Array(3)), len(new Uint8Array(3)), len([1, 2]), get({ x: 'o' }), get(new Int8Array(1))); r.join()", "870,-1,3,2,o,")]
    [InlineData("Object.prototype['-0'] = 'p'; Object.prototype['1.5'] = 'p'; Object.prototype.Infinity = 'p'; Object.prototype.y = 'py'; function a(o) { return o['-0']; } function b(o) { return o['1.5']; } function c(o) { return o.Infinity; } function d(o) { return o.y; } var r = []; for (var i = 0; i < 3; i++) { var t = new Int16Array(2); r.push(a(t), b(t), c(t), d(t), a({}), c([])); } r.join()", ",,,py,p,p,,,,py,p,p,,,,py,p,p")]
    [InlineData("function set(o) { o['1.5'] = 1; o.Infinity = 1; o.z = 2; } var r = []; for (var i = 0; i < 3; i++) { var t = new Uint8Array(1); set(t); r.push(Object.keys(t).join('/'), t['1.5'], t.Infinity, t.z); } r.join()", "0/z,,,2,0/z,,,2,0/z,,,2")]
    [InlineData("function make(k) { return { [k]: 1, b: 2, c: 3 }; } var r = []; for (var i = 0; i < 20; i++) { var o = make('p' + (i % 10)); r.push(Object.keys(o).join('') + o.b + o.c); } r.slice(8, 12).join()", "p8bc23,p9bc23,p0bc23,p1bc23")]
    [InlineData("var g = 0; function set(v) { g = v; } for (var i = 0; i < 5; i++) set(i); Object.defineProperty(globalThis, 'g', { writable: false }); set(10); g", "4")]
    [InlineData("var g = 0; function set(v) { 'use strict'; g = v; } for (var i = 0; i < 5; i++) set(i); Object.defineProperty(globalThis, 'g', { writable: false }); var r; try { set(10); } catch (e) { r = e.constructor.name; } r + g", "TypeError4")]
    [InlineData("globalThis.g = 0; var log = []; function set(v) { g = v; } for (var i = 0; i < 5; i++) set(i); Object.defineProperty(globalThis, 'g', { set(v) { log.push(v); }, configurable: true }); set(10); log.join()", "10")]
    [InlineData("globalThis.h = 0; function set(v) { 'use strict'; h = v; } for (var i = 0; i < 5; i++) set(i); delete globalThis.h; var r; try { set(10); } catch (e) { r = e.constructor.name; } r + typeof h", "ReferenceErrorundefined")]
    [InlineData("globalThis.h = 0; function set(v) { h = v; } for (var i = 0; i < 5; i++) set(i); delete globalThis.h; set(10); h", "10")]
    [InlineData("let l = 0; const c = 1; function set(v) { l = v; } function setC(v) { c = v; } for (var i = 0; i < 5; i++) set(i); var r; try { setC(2); } catch (e) { r = e.constructor.name; } try { setC(3); } catch (e) { r += e.constructor.name; } r + l + c", "TypeErrorTypeError41")]
    [InlineData("function set(v) { t = v; } var r; try { set(1); } catch (e) { r = e.constructor.name; } let t = 0; set(2); set(3); r + t", "ReferenceError3")]
    [InlineData("var s = 0; for (var i = 0; i < 10; i++) { s += i; } Object.freeze(globalThis); for (var j = 0; j < 2; j++) { s = 100; i = 100; } s + ',' + i", "45,10")]
    [InlineData("function call(o) { return o.m(); } var objs = []; for (let i = 0; i < 12; i++) { var o = {}; o['k' + i] = i; o.m = function () { return this['k' + i]; }; objs.push(o); } class C { m() { return 'c'; } } objs.push(new C()); var s = ''; for (var j = 0; j < 2; j++) for (var o of objs) s += call(o); C.prototype.m = function () { return 'C'; }; s + call(new C())", "01234567891011c01234567891011cC")]
    [InlineData("var log = []; var k = 'p' + 1; var base = {}; Object.defineProperty(base, 'ro', { value: 1, writable: false }); Object.defineProperty(base, 'acc', { set(v) { log.push('set:' + v); }, configurable: true }); base.w = 'proto'; var o = Object.create(base); o[k] = 1; o['r' + 'o'] = 2; o['a' + 'cc'] = 3; o['w'] = 'own'; var px = new Proxy({}, { set(t, key, v, r) { log.push('trap:' + String(key)); return Reflect.set(t, key, v, r); } }); var viaProxy = Object.create(px); viaProxy['q'] = 4; var nul = Object.create(null); nul['z'] = 5; var sealed = Object.preventExtensions({}); sealed['n'] = 6; var strictFail; try { (function () { 'use strict'; var s = Object.preventExtensions({}); s['n' + 1] = 7; })(); } catch (e) { strictFail = e.constructor.name; } var reflect = [Reflect.set({}, 'x', 1), Reflect.set(Object.preventExtensions({}), 'x', 1), Reflect.set(Object.create(base), 'ro', 1)]; var many = {}; for (var i = 0; i < 100; i++) many['m' + i] = i; for (var i = 0; i < 100; i += 2) delete many['m' + i]; many['m' + 0] = 'again'; [Object.keys(o).join('/'), o.ro, o.w, base.w, Object.keys(viaProxy).join('/'), Object.keys(px).join('/'), nul.z, 'n' in sealed, strictFail, reflect.join('/'), Object.keys(many).length, Object.keys(many)[50], log.join('/')].join(';')", "p1/w;1;own;proto;q;;5;false;TypeError;true/false/false;51;m0;set:3/trap:q")]
    [InlineData("var v = 0; let l = 0; globalThis.p = 0; function run(x) { for (var i = 0; i < 50; i++) { v += i; l += x; p = p + 1; } } run(1); run(2); var a = [v, l, p]; v = 'v'; l = { s: 1 }; p = null; run('!'); a.concat([typeof v, v.length, typeof l, l, p]).join()", "2450,150,100,string,91,string,[object Object]!!!!!!!!!!!!!!!!!!!!!!!!!!!!!!!!!!!!!!!!!!!!!!!!!!,50")]
    [InlineData("function step(o, x) { o.a = o.b + x; o.b = o.a; return o.a; } var o = { a: 0, b: 1 }; var r = []; for (var i = 0; i < 40; i++) step(o, i); r.push(o.a, o.b); step(o, 's'); r.push(o.a); o.b = {}; step(o, 1); r.push(typeof o.a, o.a); r.join()", "781,781,781s,string,[object Object]1")]
    [InlineData("var o = {}; var s = 0; for (var i = 0; i < 3000; i++) { o['k' + i] = i; if (i >= 50) { delete o['k' + (i - 50)]; } s += o['k' + (i >> 1)] ?? -1; } var keys = Object.keys(o); var t = {}; for (var j = 0; j < 40; j++) t['q' + j] = j; for (var j = 0; j < 40; j += 3) delete t['q' + j]; t.q0 = 'again'; t[5] = 'five'; [s, keys.length, keys[0], keys[49], o.k2999, 'k2949' in o, 'k2950' in o, Object.keys(t).join(), t.q1, t.q3].join(';')", "-500;50;k2950;k2999;2999;false;true;5,q1,q2,q4,q5,q7,q8,q10,q11,q13,q14,q16,q17,q19,q20,q22,q23,q25,q26,q28,q29,q31,q32,q34,q35,q37,q38,q0;1;")]
    [InlineData("var C = { R: 'R', G: 'G', B: 'B', A: 'A' }; function get(o, k) { return o[k]; } var r = []; var texel = { R: 1, G: 2, B: 3, A: 4 }; for (var i = 0; i < 2; i++) for (var k of [C.R, C.G, C.B, C.A]) r.push(get(texel, k)); var other = { A: 'a', R: 'r' }; r.push(get(other, C.R), get(other, C.G)); var proto = { G: 'pg' }; var child = Object.create(proto); r.push(get(child, C.G)); proto.G = 'pg2'; r.push(get(child, C.G)); Object.setPrototypeOf(child, { G: 'np' }); r.push(get(child, C.G)); r.push(get({ get R() { return 'getter'; } }, C.R)); r.push(get([1, 2, 3], 'length'), get('str', 'length'), get([7, 8], '1'), get({ 1: 'one' }, '1')); texel.R = 'changed'; r.push(get(texel, C.R)); delete texel.G; r.push(get(texel, C.G), get(texel, C.B)); for (var j = 0; j < 30; j++) r.push(get({ ['k' + j]: j }, 'k' + j)); r.push(get(texel, C.A)); r.join()", "1,2,3,4,1,2,3,4,r,,pg,pg2,np,getter,3,3,8,one,changed,,3,0,1,2,3,4,5,6,7,8,9,10,11,12,13,14,15,16,17,18,19,20,21,22,23,24,25,26,27,28,29,4")]
    public void Evaluate_InlineCaches(string code, string expected)
    {
        Assert.Equal(expected, Run(code));
    }

    // The compiled code of the functions with a loop without calls keeps the registers and the stack in a buffer: the frame
    // gets them back before the interpreter reads it (an exception handled in the function, an instruction of the
    // interpreter, a yield, a call that pushes a frame)
    [Theory]
    [InlineData("function f(o) { var a = 1, b = 'x'; for (var j = 0; j < 2; j++) b += j; try { a = 2; b = 'y'; return o.p; } catch (e) { return a + b + e.message; } } var o = { get p() { throw new Error('g'); } }; var r = []; for (var i = 0; i < 3; i++) r.push(f(o)); r.join()", "2yg,2yg,2yg")]
    [InlineData("function g(items, o) { var s = ''; for (var x of items) { try { s += x; o.p; } catch (e) { s += '!'; } } return s; } var o = { get p() { throw 0; } }; g(['a', 'b', 'c'], o) + g(['d'], o)", "a!b!c!d!")]
    [InlineData("function h(it) { var n = 0; try { for (var x of it) n += x; } catch (e) { return n + ':' + e; } } var it = { [Symbol.iterator]() { var i = 0; return { next() { if (++i > 3) throw 'stop'; return { value: i, done: false }; } }; } }; h(it) + ',' + h(it)", "6:stop,6:stop")]
    [InlineData("function k(n) { let a = n; for (let j = 0; j < 2; j++) a += 0; try { let b = a + 1; var f = () => b; a = f() * 10; throw 'e'; } catch (e) { return a + e; } } k(1) + k(2)", "20e30e")]
    [InlineData("function* gen() { var a = 0; for (var j = 0; j < 2; j++) a += 0; for (var i = 0; i < 3; i++) { a += i; yield a; } } [...gen(), ...gen()].join()", "0,1,3,0,1,3")]
    [InlineData("function d(list) { var r = ''; for (const { k, [k]: v } of list) r += k + v; return r; } function d2(x) { for (var j = 0; j < 2; j++) x = x; try { const { a } = x; return a; } catch (e) { return e.constructor.name; } } [d([{ k: 'a', a: 1 }, { k: 'b', b: 2 }]), d([]), d2({ a: 1 }), d2(null), d2(undefined)].join()", "a1b2,,1,TypeError,TypeError")]
    [InlineData("function c(a, b, ...r) { return a + b + r.length; } function call(x) { for (var j = 0; j < 2; j++) x = x; return c(...x) + Math.max(...x) + Math.max(1, x[1], 3) + new Array(x[0], x[1]).length; } [call([1, 2, 3, 4]), call([5, 6])].join()", "14,25")]
    [InlineData("var f = new Function(Array.from({ length: 300 }, (_, i) => 'var v' + i + ' = ' + i + ';').join('') + 'var s = 0; for (var j = 0; j < 3; j++) { try { s += v299 + v0; if (j === 1) throw j; } catch (e) { s += 1000; } } return s;'); f() + f()", "3794")]
    [InlineData("class Base { constructor(...a) { this.base = a; } } class Child extends Base { constructor(...b) { for (var j = 0; j < 2; j++) b = b; super(1, 2, 3); this.child = b; } } var c = new Child(4, 5); c.child.join() + '|' + c.base.join()", "4,5|1,2,3")]
    [InlineData("function f(o) { var a = 0, b = 0, s = ''; try { for (var i = 0; i < 10; i++) { a += i; b = (a * 3) | 0; s = s + i; if (i === 6) b = b ^ o; } } catch (e) { return [a, b, s, i, e].join(); } } var o = { valueOf() { throw 'v'; } }; f(o) + ';' + f(o)", "21,63,0123456,6,v;21,63,0123456,6,v")]
    [InlineData("function h(o) { var n = 0; for (var x of [1, 2, 3]) { try { n += x; n = n - (x === 2 ? o : 0); } catch (e) { n += 100 * e; } } return n; } var o = { valueOf() { throw 1; } }; h(o) + ',' + h(o)", "106,106")]
    [InlineData("function m(o) { var c = 0, d = 1; try { for (;;) { c += 3; d = d << 1; if (c > 9 && c < o) break; } } catch (e) { return c + ':' + d + ':' + e; } } var o = { valueOf() { throw 'x'; } }; m(o) + ',' + m(o)", "12:16:x,12:16:x")]
    [InlineData("var log = []; function r(it, o) { var s = 0; for (var x of it) { s += x * 2; s = s - (x === 2 ? o : 0); } return s; } var it = { [Symbol.iterator]() { var i = 0; return { next() { return { value: ++i, done: i > 3 }; }, return() { log.push('ret' + i); return {}; } }; } }; var o = { valueOf() { throw 'v'; } }; var e1; try { r(it, o); } catch (e) { e1 = e; } e1 + log.join() + r(it, 0)", "vret212")]
    [InlineData("function u(o) { var a = 0; for (var i = 0; i < 4; i++) { a = a * 2 + 1; if (i === 2) { try { a = a + o; } catch (e) { a = a * 100 + e; } } } return a; } var o = { valueOf() { throw 7; } }; u(o) + ',' + u(1)", "1415,17")]
    [InlineData("function t(o) { var a = 1, b = 2; try { for (var i = 0; i < 5; i++) { var c = a + b; a = b; b = c; } return `${a}-${b}-${o}`; } catch (e) { return a + ',' + b + ',' + e; } } var o = { toString() { throw 'ts'; } }; t(o) + ';' + t('ok')", "13,21,ts;13-21-ok")]
    public void Evaluate_CompiledCodeBuffer(string code, string expected)
    {
        Assert.Equal(expected, Run(code));
    }

    // The compiled code writes a constant or a register stored to a register by the next instruction directly to the
    // register (the TDZ initialization, let x = 0); a jump to the store stores the value of the stack
    [Theory]
    [InlineData("function f(x) { let a = 1; let b = 'two'; const c = null; let d = true, e = false; let u; let h = a; let k = x; let z = undefined; return [a, b, c, d, e, typeof u, h, k, z === undefined].join('|'); } var r = []; for (var i = 0; i < 3; i++) r.push(f(i)); r.join()", "1|two||true|false|undefined|1|0|true,1|two||true|false|undefined|1|1|true,1|two||true|false|undefined|1|2|true")]
    [InlineData("function sel(c) { let v = c ? 1 : 2; let w = c ? 'y' : null; return v + ':' + w; } [sel(true), sel(false), sel(1), sel(0)].join()", "1:y,2:null,1:y,2:null")]
    [InlineData("function t(n) { try { if (n) return z; } catch (e) { return e.constructor.name; } let z = n; return z; } [t(0), t(1), t(0)].join()", "0,ReferenceError,0")]
    [InlineData("function loop() { var s = ''; for (let i = 0; i < 3; i++) { let x = i; const y = 'c'; s += x + y; } return s; } loop() + loop()", "0c1c2c0c1c2c")]
    public void Evaluate_CompiledCodeStores(string code, string expected)
    {
        Assert.Equal(expected, Run(code));
    }

    // The iteration of the arrays without an iterator object: the observable changes disable it
    [Theory]
    [InlineData("var a = [1, 2]; var r = []; for (var x of a) r.push(x); Array.prototype[Symbol.iterator] = function* () { yield 9; }; for (var x of a) r.push(x); r.join()", "1,2,9")]
    [InlineData("var a = [1, 2, 3]; var proto = Object.getPrototypeOf([][Symbol.iterator]()); var next = proto.next; var r = []; proto.next = function () { var v = next.call(this); if (!v.done) v.value *= 10; return v; }; for (var x of a) r.push(x); r.join()", "10,20,30")]
    [InlineData("var log = []; Object.prototype.return = function () { log.push('return'); return {}; }; var [x] = [1, 2]; delete Object.prototype.return; var [y] = [3, 4]; log.join() + x + y", "return13")]
    [InlineData("var log = ''; Object.defineProperty(Array.prototype, 1, { get() { Object.getPrototypeOf([][Symbol.iterator]()).return = function () { log += 'return,'; return {}; }; return 0; }, configurable: true }); var [x, , y] = [5, , 7, 8]; delete Array.prototype[1]; log + x + ',' + y", "return,5,7")]
    [InlineData("var a = [1, 2]; a[Symbol.iterator] = function* () { yield 'own'; }; [...a].join()", "own")]
    [InlineData("function* g() { yield* [1, 2]; } [...g()].join()", "1,2")]
    [InlineData("var it = Iterator.from([1, 2, 3]); it.next(); [...it].join()", "2,3")]
    [InlineData("var a = [1, 2]; var r = []; for (var x of a) { r.push(x); if (x === 1) a.push(3); } r.join()", "1,2,3")]
    public void Evaluate_ArrayIteration(string code, string expected)
    {
        Assert.Equal(expected, Run(code));
    }

    // The dense elements are stored by kind (numbers, references, mixed): the transitions keep the values and the holes
    [Theory]
    [InlineData("var a = [1, 2.5, NaN]; a.push('s'); a.push(undefined); a.join() + a.length", "1,2.5,NaN,s,5")]
    [InlineData("var a = ['a', null, undefined]; a.push(3); a[1] + ',' + a[2] + ',' + a[3] + ',' + a.length", "null,undefined,3,4")]
    [InlineData("var a = [1, , 3]; a.push('x'); (1 in a) + ',' + a.length + ',' + a[2] + a[3]", "false,4,3x")]
    [InlineData("var a = ['a', , 'c']; a[0] = 1; (1 in a) + ',' + a[0] + ',' + a[2]", "false,1,c")]
    [InlineData("var a = [1, 2, 3]; a[1] = 'x'; delete a[0]; (0 in a) + ',' + a.join()", "false,,x,3")]
    [InlineData("var a = [1, 2, 3, 4]; a.splice(1, 0, 9, 8); a.reverse().join()", "4,3,2,8,9,1")]
    [InlineData("var a = ['a', 'b', 'c']; a.splice(0, 1, 'x', 'y'); a.reverse().join()", "c,b,y,x")]
    [InlineData("var a = [1, 2, 3]; a.length = 1; a.push(5); a.join() + (2 in a)", "1,5false")]
    [InlineData("var f = new Float64Array(new BigUint64Array([0x7FF8DEADBEEF0001n]).buffer); var a = [1, 2]; a[1] = f[0]; (1 in a) + ',' + a[1] + ',' + a.length", "true,NaN,2")]
    [InlineData("var a = []; a[3] = 1.5; a[1] = 2; (0 in a) + ',' + a[3] + a[1] + ',' + Object.keys(a).join()", "false,1.52,1,3")]
    // The large storages come from the array pools and go back to them when they grow: a reused storage has no stale value
    [InlineData("var a = []; for (var i = 0; i < 40000; i++) a.push({ v: i }); var b = ['x']; for (var i = 1; i < 30000; i += 2) b[i] = 'y'; [a.length, a[39999].v, 0 in b, 2 in b, 29998 in b, b[29999], b.filter(x => x === 'y').length, b.length].join()", "40000,39999,true,false,false,y,15000,30000")]
    [InlineData("var a = []; for (var i = 0; i < 40000; i++) a.push(i * 1.5); var m = [0.5]; for (var i = 2; i < 30000; i += 2) m[i] = i; [a[39999], 1 in m, 29999 in m, m[29998], m.reduce((s, x) => s + x, 0), m.length].join()", "59998.5,false,false,29998,224985000.5,29999")]
    [InlineData("var a = []; for (var i = 0; i < 20000; i++) a.push(i); a.push('s'); for (var i = 0; i < 20000; i++) a.push(null); [a.length, a[19999], a[20000], a[40000], a.indexOf('s'), 40001 in a].join()", "40001,19999,s,,20000,false")]
    [InlineData("var r = new Array(50000); for (var i = 0; i < 30000; i++) r[i] = i; [r.length, 29999 in r, 30000 in r, r[49999], Object.keys(r).length].join()", "50000,true,false,,30000")]
    [InlineData("var src = Array.from({ length: 30000 }, (_, i) => i); var m = src.map(x => x % 2 ? 'o' + x : x); [m.length, m[29999], m[29998], m.filter(x => typeof x === 'string').length].join()", "30000,o29999,29998,15000")]
    [InlineData("var all = []; for (var k = 0; k < 4; k++) { var a = []; for (var i = 0; i < 25000; i++) a.push(k % 2 ? { k } : k); delete a[100]; all.push(a); } all.map(a => [a.length, 100 in a, typeof a[24999], typeof a[5]].join('/')).join()", "25000/false/number/number,25000/false/object/object,25000/false/number/number,25000/false/object/object")]
    public void Evaluate_ElementKinds(string code, string expected)
    {
        Assert.Equal(expected, Run(code));
    }

    // for-in: the keys of the shape, the prototypes without enumerable keys, the names hidden by the visited objects
    [Theory]
    [InlineData("var o = { a: 1, b: 2, c: 3 }; var r = []; for (var k in o) { r.push(k); if (k === 'a') delete o.b; } r.join()", "a,c")]
    [InlineData("var o = { a: 1, b: 2 }; var r = []; for (var k in o) { r.push(k); if (k === 'a') { o.z = 1; Object.defineProperty(o, 'b', { enumerable: false }); } } r.join()", "a")]
    [InlineData("var p = { x: 1, y: 2 }; var o = Object.create(p); o.a = 1; Object.defineProperty(o, 'x', { value: 0, enumerable: false }); var r = []; for (var k in o) r.push(k); r.join()", "a,y")]
    [InlineData("var q = { deep: 1 }; var p = Object.create(q); Object.defineProperty(p, 'deep', { value: 0, enumerable: false }); var o = Object.create(p); o.own = 1; var r = []; for (var k in o) r.push(k); r.join()", "own")]
    [InlineData("var o = { 2: 'c', 0: 'a', b: 1, [Symbol.iterator]: 0 }; var r = []; for (var k in o) r.push(k); r.join()", "0,2,b")]
    [InlineData("Object.prototype.extra = 1; var r = []; for (var k in { a: 1 }) r.push(k); delete Object.prototype.extra; for (var k in { b: 1 }) r.push(k); r.join()", "a,extra,b")]
    [InlineData("var o = {}; for (var i = 0; i < 100; i++) o['k' + i] = i; delete o.k1; var n = 0; for (var k in o) n++; n", "99")]
    public void Evaluate_ForIn(string code, string expected)
    {
        Assert.Equal(expected, Run(code));
    }

    // The caller and arguments own properties of the sloppy functions: read from the running calls, as in the browsers
    [Theory]
    [InlineData("function g() { return g.caller; } function f() { return g(); } f() === f", "true")]
    [InlineData("var called = false; function f(flag) { if (flag !== true) { g(); } else { called = true; } } function g() { var caller = arguments.callee.caller; caller(true); } f(); called", "true")]
    [InlineData("function g() { return g.caller; } String(g())", "null")]
    [InlineData("function g() { return g.caller; } [String((function () { 'use strict'; return g(); })()), String((() => g())()), String({ m() { return g(); } }.m()), String(gen().next().value)].join(); function* gen() { yield g(); }", "null,null,null,null")]
    [InlineData("function g() { return g.caller; } function f() { return [1].map(g)[0]; } f() === f", "true")]
    [InlineData("function g(n) { if (n) return g(n - 1); return g.caller === g; } g(1)", "true")]
    [InlineData("function g() { return g.caller; } function f() { return g(); } var r = []; for (var i = 0; i < 3; i++) r.push(f() === f, String(g())); r.join()", "true,null,true,null,true,null")]
    [InlineData("function g() { return g.caller; } function f() { return g(); } var d = Object.getOwnPropertyDescriptor(g, 'caller'); [typeof d.get, d.set, d.enumerable, d.configurable, d.get === Object.getOwnPropertyDescriptor(f, 'caller').get, String(d.get.call(g)), f() === f].join()", "function,,false,false,true,null,true")]
    [InlineData("function f() { return Reflect.getOwnPropertyDescriptor(f, 'caller'); } function g() { return f(); } [Reflect.defineProperty(f, 'caller', { writable: false, configurable: false }), Reflect.defineProperty(f, 'caller', { value: null }), 'get' in g()].join()", "false,false,true")]
    [InlineData("function g() { } [String(g.caller), String(g.arguments), Object.hasOwn(g, 'caller'), Object.hasOwn(g, 'arguments')].join()", "null,null,true,true")]
    [InlineData("function g(a, b) { return g.arguments; } var a = g(1, 2); [a.length, a[0], a[1], a.callee === g, Object.prototype.toString.call(a), a === g(1, 2)].join()", "2,1,2,true,[object Arguments],false")]
    [InlineData("function g() { } function set() { 'use strict'; g.caller = 1; } var r; try { set(); } catch (e) { r = e.constructor.name; } g.caller = 2; [r, String(g.caller), delete g.caller].join()", "TypeError,null,false")]
    [InlineData("function g() { return g.caller; } Object.freeze(g); function f() { return g(); } [Object.isFrozen(g), f() === f].join()", "true,true")]
    [InlineData("[function () { 'use strict'; }, class { }, { m() { } }.m, async function () { }, function* () { }, () => { }].map(f => Object.hasOwn(f, 'caller') || Object.hasOwn(f, 'arguments')).join()", "false,false,false,false,false,false")]
    [InlineData("function g() { return g.caller; } var get = Object.getOwnPropertyDescriptor(g, 'caller').get; [String(Object.create(g).caller), String(get.call(function () { 'use strict'; })), String(get.call({}))].join()", "null,null,null")]
    public void Evaluate_FunctionCallerAndArguments(string code, string expected)
    {
        Assert.Equal(expected, Run(code));
    }

    // The calls in tail position of strict code reuse the frame of the caller: 10,000 calls run with a recursion limit of 1,000
    [Theory]
    [InlineData("'use strict'; function f(n) { if (n === 0) return 'done'; return f(n - 1); } f(10000)", "done")]
    [InlineData("'use strict'; var f = n => n === 0 ? 'done' : f(n - 1); f(10000)", "done")]
    [InlineData("'use strict'; function f(n) { return n === 0 || f(n - 1); } f(10000)", "true")]
    [InlineData("'use strict'; function f(n) { return n !== 0 && f(n - 1); } f(10000)", "false")]
    [InlineData("'use strict'; function f(n) { return n === 0 ? 'done' : (n--, (f(n))); } f(10000)", "done")]
    [InlineData("'use strict'; function f(n) { return n === 0 ? 'done' : undefined ?? f(n - 1); } f(10000)", "done")]
    [InlineData("'use strict'; function f(...a) { return a[0] === 0 ? 'done' : f(...[a[0] - 1]); } f(10000)", "done")]
    [InlineData("'use strict'; function f(s, n) { return n === 0 ? 'done' : f`${n - 1}`; } f(null, 10000)", "done")]
    [InlineData("'use strict'; var o = { f(n) { return n === 0 ? 'done' : this.f(n - 1); } }; o.f(10000)", "done")]
    [InlineData("'use strict'; class C { f(n) { return n === 0 ? 'done' : this.f(n - 1); } } new C().f(10000)", "done")]
    [InlineData("'use strict'; function even(n) { return n === 0 ? true : odd(n - 1); } function odd(n) { return n === 0 ? false : even(n - 1); } even(10001)", "false")]
    [InlineData("'use strict'; function f(n) { if (n === 0) return 'done'; try { } finally { return f(n - 1); } } f(10000)", "done")]
    [InlineData("'use strict'; function f(n) { if (n === 0) return 'done'; try { throw null; } catch { return f(n - 1); } } f(10000)", "done")]
    [InlineData("'use strict'; function f(n) { if (n === 0) return 'done'; for (var k in { a: 1 }) return f(n - 1); } f(10000)", "done")]
    [InlineData("'use strict'; function f(n) { return n === 0 ? 'done' : f(n - 1); } [10000].map(f)[0]", "done")]
    [InlineData("var eval = function (n) { 'use strict'; return n === 0 ? 'done' : eval(n - 1); }; eval(10000)", "done")]
    [InlineData("'use strict'; function f(n) { return n === 0 ? 'done' : eval(n - 1); } globalThis.eval = f; f(10000)", "done")]
    public void Evaluate_TailCalls(string code, string expected)
    {
        Assert.Equal(expected, RunWithRecursionLimit(code));
    }

    // The calls that are not in tail position keep the frame of the caller
    [Theory]
    [InlineData("function f(n) { if (n === 0) return 'done'; return f(n - 1); } f(10000)")]
    [InlineData("'use strict'; function f(n) { if (n === 0) return 'done'; try { return f(n - 1); } catch (e) { throw e; } } f(10000)")]
    [InlineData("'use strict'; function f(n) { if (n === 0) return 'done'; try { return f(n - 1); } finally { } } f(10000)")]
    [InlineData("'use strict'; function f(n) { if (n === 0) return 'done'; try { throw null; } catch { return f(n - 1); } finally { } } f(10000)")]
    [InlineData("'use strict'; function f(n) { if (n === 0) return 'done'; for (var x of [1]) return f(n - 1); } f(10000)")]
    [InlineData("'use strict'; function f(n) { if (n === 0) return 'done'; { using r = null; return f(n - 1); } } f(10000)")]
    [InlineData("'use strict'; function f(n) { return n === 0 ? 'done' : f?.(n - 1); } f(10000)")]
    [InlineData("'use strict'; function f(n) { var r = n === 0 ? 'done' : f(n - 1); return r; } f(10000)")]
    [InlineData("'use strict'; function F(n) { if (n === 0) return {}; return new F(n - 1); } new F(10000)")]
    public void Evaluate_CallsThatAreNotTailCalls(string code)
    {
        var exception = Assert.Throws<JsException>(() => RunWithRecursionLimit(code));
        Assert.StartsWith("RangeError", exception.Message, StringComparison.Ordinal);
    }

    // A tail call has the semantics of a call followed by a return
    [Theory]
    [InlineData("'use strict'; function g() { throw new Error('g'); } function f() { try { return g(); } catch (e) { return 'caught ' + e.message; } } f()", "caught g")]
    [InlineData("'use strict'; var log = []; function g() { log.push('g'); } function f() { try { return g(); } finally { log.push('finally'); } } f(); log.join()", "g,finally")]
    [InlineData("'use strict'; var log = []; var it = { [Symbol.iterator]() { return this; }, next() { return { done: false }; }, return() { log.push('return'); return {}; } }; function g() { log.push('g'); } function f() { for (var x of it) return g(); } f(); log.join()", "g,return")]
    [InlineData("'use strict'; function make() { return { a: 1 }; } function C() { return make(); } new C().a", "1")]
    [InlineData("'use strict'; function id(v) { return v; } function C() { this.a = 2; return id(5); } new C().a", "2")]
    [InlineData("'use strict'; class B { constructor() { this.b = 3; } } function id(v) { return v; } class C extends B { constructor() { super(); return id(undefined); } } new C().b", "3")]
    [InlineData("'use strict'; function f() { return Math.max(1, 2); } f()", "2")]
    [InlineData("'use strict'; function f() { return eval('1 + 1'); } f()", "2")]
    [InlineData("'use strict'; function* g() { yield 1; } function f() { return g(); } f().next().value", "1")]
    [InlineData("'use strict'; function g() { return this; } var o = { g }; function f() { return o.g(); } f() === o", "true")]
    [InlineData("'use strict'; function g() { return typeof this; } function f() { return g(); } f()", "undefined")]
    [InlineData("'use strict'; function f(n) { return n === 0 ? new Error('x').stack.split('\\n').length : f(n - 1); } f(10) < 5", "true")]
    public void Evaluate_TailCallSemantics(string code, string expected)
    {
        Assert.Equal(expected, RunWithRecursionLimit(code));
    }

    private static string RunWithRecursionLimit(string code)
    {
        var interpreted = RunCore(code, new JsEngineOptions { RecursionLimit = 1_000, EnableCompilation = false });
        var compiled = RunCore(code, new JsEngineOptions { RecursionLimit = 1_000, CompilationThreshold = 1 });
        Assert.Equal(interpreted, compiled);
        return interpreted;
    }

    // An assignment to an undeclared identifier in strict code: the reference is resolved before the value is evaluated
    [Theory]
    [InlineData("'use strict'; var r; try { undeclared = (this.undeclared = 5); } catch (e) { r = e.constructor.name; } [r, undeclared].join()", "ReferenceError,5")]
    [InlineData("function f() { 'use strict'; x1 = (globalThis.x1 = 1); } var r; try { f(); } catch (e) { r = e.constructor.name; } [r, x1].join()", "ReferenceError,1")]
    [InlineData("function f() { 'use strict'; eval(''); x2 = (globalThis.x2 = 1); } var r; try { f(); } catch (e) { r = e.constructor.name; } [r, x2].join()", "ReferenceError,1")]
    [InlineData("'use strict'; var r; try { nope = 1; } catch (e) { r = e.constructor.name; } [r, typeof nope].join()", "ReferenceError,undefined")]
    [InlineData("'use strict'; globalThis.y = 0; function f(v) { y = (() => v)(); } f(1); f(2); y", "2")]
    [InlineData("'use strict'; globalThis.z = 0; function f() { z = (() => 1)(); } f(); f(); delete globalThis.z; var r; try { f(); } catch (e) { r = e.constructor.name; } [r, typeof z].join()", "ReferenceError,undefined")]
    [InlineData("'use strict'; function f() { z2 = (() => 1)(); } var r; try { f(); } catch (e) { r = e.constructor.name; } globalThis.z2 = 0; f(); [r, z2].join()", "ReferenceError,1")]
    [InlineData("'use strict'; var it = { [Symbol.iterator]() { return { next() { globalThis.w = 1; return { value: 2, done: false }; }, return() { return {}; } }; } }; var r; try { [w] = it; } catch (e) { r = e.constructor.name; } [r, w].join()", "ReferenceError,1")]
    [InlineData("u = (this.u = 5, 6); u", "6")]
    public void Evaluate_StrictAssignmentToUndeclaredGlobal(string code, string expected)
    {
        Assert.Equal(expected, Run(code));
    }

    // The compiled code of the functions (Run compares the results with the interpreter): the instructions it runs, the
    // ones it leaves to the interpreter, and the entries from the interpreter (calls, returns, handlers, loops, resumptions)
    [Theory]
    [InlineData("function f() { let s = 0; for (let i = 0; i < 1000; i++) { s += i % 7; } return s; } f()", "2997")]
    [InlineData("function f(a, b) { return [a << b, a >> b, a >>> b, a & b, a | b, a ^ b, ~a, +a].join(); } function g(a, b) { try { return [a << b, a & b, ~a].join(); } catch (e) { return e.constructor.name; } } [f(-5, 33), f(2 ** 32 + 3, 1), f(NaN, Infinity), f('12', '2'), f(1.9, -1.9), f({ valueOf() { return 6; } }, true), g(3n, 1n), g(3n, 1)].join(';')", "-10,-3,2147483645,33,-5,-38,4,-5;6,1,1,1,3,2,-4,4294967299;0,0,0,0,0,0,-1,NaN;48,3,3,0,14,14,-13,12;-2147483648,0,0,1,-1,-2,-2,1.9;12,3,3,0,7,7,-7,6;6,1,-4;TypeError")]
    [InlineData("function f(x) { return [x | 0, x >>> 0, x << 1].join(' '); } [2 ** 31, -(2 ** 31) - 1, -2147483648.5, 2 ** 32 + 5.7, -(2 ** 32) - 5.7, 2 ** 53 + 2, -(2 ** 53) - 2, 2 ** 62 + 2 ** 40 + 7 * 2 ** 10, 2 ** 63 - 1024, -(2 ** 63), 2 ** 63, -(2 ** 63) - 2048, 2 ** 64 + 2 ** 33, 2 ** 84 + 2 ** 32, 2 ** 85, 1e300, -1e20, 4294967295.9, -4294967296.5].map(f).join(';')", "-2147483648 2147483648 0;2147483647 2147483647 -2;-2147483648 2147483648 0;5 5 10;-5 4294967291 -10;2 2 4;-2 4294967294 -4;7168 7168 14336;-1024 4294966272 -2048;0 0 0;0 0 0;-2048 4294965248 -4096;0 0 0;0 0 0;0 0 0;0 0 0;-1661992960 2632974336 970981376;-1 4294967295 -2;0 0 0")]
    [InlineData("function f() { var s = ''; for (var i = 0; i < 5; i++) s += i; return s + (1 - 2) * 3 / 4; } f()", "01234-0.75")]
    [InlineData("function f(a, b) { return [a + b, a - b, a * b, a / b, a % b, a == b, a != b, a === b, a !== b, a < b, a > b, a <= b, a >= b, -a, !a, typeof a].join(); } f(7, 2) + ';' + f('7', 2) + ';' + f(1n, 2n)", "9,5,14,3.5,1,false,true,false,true,false,true,false,true,-7,false,number;72,5,14,3.5,1,false,true,false,true,false,true,false,true,-7,false,string;3,-1,2,0,1,false,true,false,true,true,false,true,false,-1,false,bigint")]
    [InlineData("function f() { var log = []; var o = { valueOf() { log.push('v'); return 3; } }; var r = [o + 1, o - 1, o * 2, o < 4, +o, -o, o++]; return r.join() + ';' + log.length; } f()", "4,2,6,true,3,-3,3;7")]
    [InlineData("function f(x) { let a = x; a++; a--; ++a; --a; return a; } [f(1), f('1'), f(1n), f(undefined)].join()", "1,1,1,NaN")]
    [InlineData("function f() { var o = { a: 1, b: 2 }; for (var i = 0; i < 10; i++) { o.a = o.b + i; o['c' + (i % 2)] = i; } return [o.a, o.c0, o.c1, Object.keys(o).join()].join(); } f()", "11,8,9,a,b,c0,c1")]
    [InlineData("function f() { var a = [1, 2, 3]; a[5] = 6; var r = []; for (var i = 0; i < a.length; i++) r.push(a[i] ?? 'h'); return r.join() + [, 1, , 2].length; } f()", "1,2,3,h,h,64")]
    [InlineData("function f() { var r = []; for (var x of [1, 2, 3]) { if (x === 2) continue; r.push(x); } for (var k in { a: 1, b: 2 }) r.push(k); var [p, ...q] = 'xyz'; var { m, ...n } = { m: 1, o: 2 }; return r.join() + p + q.join('') + m + JSON.stringify(n); } f()", "1,3,a,bxyz1{\"o\":2}")]
    [InlineData("function f() { var r = []; outer: for (var i = 0; i < 3; i++) { for (var j = 0; j < 3; j++) { if (j === 1) continue outer; if (i === 2) break outer; r.push(i + '' + j); } } switch (r.length) { case 2: r.push('two'); break; default: r.push('other'); } return r.join(); } f()", "00,10,two")]
    [InlineData("function f() { var n = 0; for (var i = 0; i < 20; i++) { try { if (i % 3 === 0) throw new Error('e' + i); n += 1; } catch (e) { n += 100; } finally { n += 1000; } } return n; } f()", "20713")]
    [InlineData("function g(i) { if (i % 2) throw new RangeError('r' + i); return i; } function f() { var r = []; for (var i = 0; i < 6; i++) { try { r.push(g(i)); } catch (e) { r.push(e.message); } } return r.join(); } f()", "0,r1,2,r3,4,r5")]
    [InlineData("function f() { var r = []; for (var v of [null, undefined, {}]) { try { r.push(v.x); } catch (e) { r.push(e.constructor.name); } try { v.m(); } catch (e) { r.push(e.message); } } return r.join('|'); } f()", "TypeError|Cannot read properties of null (reading 'm')|TypeError|Cannot read properties of undefined (reading 'm')||v.m is not a function")]
    [InlineData("function f() { try { x; let x = 1; } catch (e) { return e.constructor.name + ':' + e.message; } } f()", "ReferenceError:Cannot access 'x' before initialization")]
    [InlineData("function f() { const c = 1; try { c = 2; } catch (e) { return e.constructor.name; } } f()", "TypeError")]
    [InlineData("var r; try { c = 2; } catch (e) { r = e.constructor.name; } const c = 1; r", "ReferenceError")]
    [InlineData("var r = []; try { (() => { g = 2; })(); } catch (e) { r.push(e.constructor.name); } const g = 1; try { g = 2; } catch (e) { r.push(e.constructor.name); } r.join()", "ReferenceError,TypeError")]
    [InlineData("function f() { var fs = []; for (let i = 0; i < 3; i++) fs.push(() => i); var c = 0; var inc = () => ++c; inc(); inc(); return fs.map(g => g()).join() + c; } f()", "0,1,22")]
    [InlineData("function add(a, b, c) { return a + b + c; } function f() { var v = [1, 2, 3]; var s = 0; for (var i = 0; i < 10; i++) s += add(...v) + Math.max(...v) + add(i, 1, 2); return s; } f()", "165")]
    [InlineData("class P { constructor(x) { this.x = x; } get double() { return this.x * 2; } add(o) { return new P(this.x + o.x); } } function f() { var p = new P(1); for (var i = 0; i < 5; i++) p = p.add(new P(i)); return [p.x, p.double, new Date(0).getTime(), new Array(3).length, new (class extends P {})(4).double].join(); } f()", "11,22,0,3,8")]
    [InlineData("function F(a, b) { this.s = a + b; } function f() { var args = [1, 2]; return new F(...args).s + new F(3, 4).s; } f()", "10")]
    [InlineData("function f() { return arguments.length + ':' + arguments[1] + ':' + [].slice.call(arguments).join(); } function g(a) { arguments[0] = 9; return a; } f(1, 2, 3) + ';' + g(1)", "3:2:1,2,3;9")]
    [InlineData("function f(a = 1, { b } = { b: 2 }, ...rest) { return a + b + rest.length; } f() + f(5, { b: 5 }, 1, 2)", "15")]
    [InlineData("function f(o) { return [o?.a?.b, o?.m?.(), o ?? 'd', typeof o?.a, 'a' in (o ?? {}), o instanceof Object, delete o?.a].join(); } f(null) + ';' + f({ a: { b: 1 }, m() { return 2; } })", ",,d,undefined,false,false,true;1,2,[object Object],object,true,true,true")]
    [InlineData("function f() { var o = { x: 1 }; with (o) { x = 2; var y = x; } return eval('y + o.x'); } f()", "4")]
    [InlineData("var g = 0; function f() { for (var i = 0; i < 10; i++) { g += i; } return g; } f() + f()", "135")]
    [InlineData("function* gen(n) { for (let i = 0; i < n; i++) { try { yield i; } finally { } } return 'done'; } function f() { var r = []; for (var v of gen(4)) r.push(v); var it = gen(2); r.push(it.next().value, it.return(7).value, it.next().done); return r.join(); } f()", "0,1,2,3,0,7,true")]
    [InlineData("function* gen() { var x = 0; while (true) { var v = yield x; if (v === undefined) return x; x += v; } } function f() { var it = gen(); it.next(); it.next(2); it.next(3); return it.next().value; } f()", "5")]
    [InlineData("async function f() { var s = 0; for (var i = 0; i < 5; i++) { s += await i; try { await Promise.reject(new Error('x' + i)); } catch (e) { s += e.message.length; } } return s; } var out; f().then(v => out = v); out", "undefined")]
    [InlineData("var out; async function f() { var s = 0; for (var i = 0; i < 5; i++) { s += await i; try { await Promise.reject(new Error('x' + i)); } catch (e) { s += e.message.length; } } out = s; } f(); 'started'", "started")]
    [InlineData("'use strict'; function loop(n, acc) { return n === 0 ? acc : loop(n - 1, acc + n); } loop(5000, 0)", "12502500")]
    [InlineData("function f() { var s = 0; var o = { get v() { return s; }, set v(x) { s = x * 2; } }; for (var i = 0; i < 5; i++) o.v = o.v + 1; return s; } f()", "62")]
    [InlineData("function f() { var r = []; var i = 0; do { r.push(i); i += 3; } while (i < 10); while (i > 0) { i -= 4; } return r.join() + ':' + i; } f()", "0,3,6,9:0")]
    [InlineData("function f(x) { var t = `a${x}b${x + 1}`; return t + /a+/.test('caab'); } f(1)", "a1b2true")]
    [InlineData("function f() { try { null.x; } catch (e) { return e.stack.split('\\n')[1].trim().split(' ')[1]; } } f()", "f")]
    [InlineData("function f(o) { 'use strict'; o.x = 1; return o.x; } var r = []; for (var v of [{}, Object.freeze({})]) { try { r.push(f(v)); } catch (e) { r.push(e.constructor.name); } } r.join()", "1,TypeError")]
    [InlineData("function f(o) { return [o?.a, o?.a?.b, o?.a?.b?.c ?? 'd', o?.m?.(), o?.a?.['b'], o.n ?? o.p ?? 0, (o?.a)?.b, delete o?.x].join(); } var r = []; for (var o of [null, undefined, {}, { a: null }, { a: { b: 0 } }, { a: { b: { c: false } }, m() { return 'm'; }, n: null, p: 1 }, { a: { b: '' }, m: null, x: 1 }]) { try { r.push(f(o)); } catch (e) { r.push(e.message); } } r.join('|')", "Cannot read properties of null (reading 'n')|Cannot read properties of undefined (reading 'n')|,,d,,,0,,true|,,d,,,0,,true|[object Object],0,d,,0,0,0,true|[object Object],[object Object],false,m,[object Object],1,[object Object],true|[object Object],,d,,,0,,true")]
    [InlineData("function f(a = 1, { b = 2, c: [d = 3, ...e] = [] } = {}, ...rest) { const { x = a + b, y: { z = d } = {} } = rest[0] ?? {}; let [p = 'p', q = p + 'q'] = rest.slice(1); return [a, b, d, e, x, z, p, q].join(); } var r = []; for (var i = 0; i < 3; i++) r.push(f(), f(undefined, { b: null, c: [undefined, 4, 5] }, { x: 0, y: { z: undefined } }), f(i, { c: [i] }, undefined, null, 'q'), f(null, {}, { y: {} }, undefined)); r.join('|')", "1,2,3,,3,3,p,pq|1,,3,4,5,0,3,p,pq|0,2,0,,2,0,,q|,2,3,,2,3,p,pq|1,2,3,,3,3,p,pq|1,,3,4,5,0,3,p,pq|1,2,1,,3,1,,q|,2,3,,2,3,p,pq|1,2,3,,3,3,p,pq|1,,3,4,5,0,3,p,pq|2,2,2,,4,2,,q|,2,3,,2,3,p,pq")]
    [InlineData("class A { #x = 1; #y; static #s = 0; get #acc() { return this.#x + 10; } set #acc(v) { this.#x = v; } #m() { return this.#x + 1; } get #ro() { return 1; } set #wo(v) { this.#y = v; } static has(o) { return #x in o; } run(o) { const r = []; for (let i = 0; i < 3; i++) { this.#x = this.#x + i; this.#acc = this.#acc + 1; this.#y ??= i; this.#x++; this.#wo = this.#y + i; r.push(this.#x, this.#acc, this.#m(), this.#y, A.#s++); } for (const t of [() => o.#x, () => { o.#x = 1; }, () => this.#ro = 2, () => this.#wo, () => { this.#m = 1; }, () => o?.#x]) { try { r.push(t()); } catch (e) { r.push(e.constructor.name + ': ' + e.message); } } return r.join(); } } var a = new A(); var out = []; for (var i = 0; i < 3; i++) out.push(a.run([null, {}, new A()][i]), A.has(a), A.has({})); out.join('|')", "13,23,14,0,0,26,36,27,1,1,40,50,41,3,2,TypeError: Cannot read private member #x from an object whose class did not declare it,TypeError: Cannot write private member #x to an object whose class did not declare it,TypeError: '#ro' was defined without a setter,TypeError: '#wo' was defined without a getter,TypeError: Private method #m is not writable,|true|false|52,62,53,3,3,65,75,66,4,4,79,89,80,6,5,TypeError: Cannot read private member #x from an object whose class did not declare it,TypeError: Cannot write private member #x to an object whose class did not declare it,TypeError: '#ro' was defined without a setter,TypeError: '#wo' was defined without a getter,TypeError: Private method #m is not writable,TypeError: Cannot read private member #x from an object whose class did not declare it|true|false|91,101,92,6,6,104,114,105,7,7,118,128,119,9,8,1,,TypeError: '#ro' was defined without a setter,TypeError: '#wo' was defined without a getter,TypeError: Private method #m is not writable,1|true|false")]
    [InlineData("class S { } class C extends S { } var B = C.bind(null); var H = { [Symbol.hasInstance](v) { return v === 1; } }; function P() { } P.prototype = 1; function f(v) { const r = []; for (const t of [S, C, B, H, Object, Function, P, {}, 1]) { try { r.push(v instanceof t); } catch (e) { r.push(e.message); } } return r.join(); } var out = []; for (var v of [new C(), new S(), 1, null, {}, f]) out.push(f(v)); out.join('|')", "true,true,true,false,true,false,Function has non-object prototype in instanceof check,Right-hand side of 'instanceof' is not callable,Right-hand side of 'instanceof' is not an object|true,false,false,false,true,false,Function has non-object prototype in instanceof check,Right-hand side of 'instanceof' is not callable,Right-hand side of 'instanceof' is not an object|false,false,false,true,false,false,false,Right-hand side of 'instanceof' is not callable,Right-hand side of 'instanceof' is not an object|false,false,false,false,false,false,false,Right-hand side of 'instanceof' is not callable,Right-hand side of 'instanceof' is not an object|false,false,false,false,true,false,Function has non-object prototype in instanceof check,Right-hand side of 'instanceof' is not callable,Right-hand side of 'instanceof' is not an object|false,false,false,false,true,true,Function has non-object prototype in instanceof check,Right-hand side of 'instanceof' is not callable,Right-hand side of 'instanceof' is not an object")]
    [InlineData("function f(v) { return [v | 0, v >>> 0, v << 1, ~v].join(':'); } var r = []; for (var i = 0; i < 2; i++) r = [NaN, Infinity, -Infinity, -0, 0.9, -1.5, 2 ** 31, -(2 ** 31) - 1, 2 ** 32 + 5, 2 ** 53 + 2, -(2 ** 53) - 2, 2 ** 63, -(2 ** 63), 2 ** 63 - 1024, -(2 ** 63) + 1024, 2 ** 64 + 4096, 1e300, -1e300].map(f); r.join()", "0:0:0:-1,0:0:0:-1,0:0:0:-1,0:0:0:-1,0:0:0:-1,-1:4294967295:-2:0,-2147483648:2147483648:0:2147483647,2147483647:2147483647:-2:-2147483648,5:5:10:-6,2:2:4:-3,-2:4294967294:-4:1,0:0:0:-1,0:0:0:-1,-1024:4294966272:-2048:1023,1024:1024:2048:-1025,4096:4096:8192:-4097,0:0:0:-1,0:0:0:-1")]
    [InlineData("function get(o, k) { return o[k]; } function set(o, k, v) { 'use strict'; try { o[k] = v; return String(o[k]); } catch (e) { return e.constructor.name; } } var keys = [0, -0, 1, 2, 3, 0.5, -1, 4294967295, 4294967296, NaN, Infinity]; var out = []; for (var T of [Array, Int8Array, Uint8Array, Uint8ClampedArray, Int16Array, Uint16Array, Int32Array, Uint32Array, Float32Array, Float64Array, BigInt64Array]) { var a = T === Array ? [1, , 'x'] : T === BigInt64Array ? new T([1n, -2n, 3n]) : new T([1.5, -2, 300]); out.push(keys.map(k => get(a, k)).join()); out.push(keys.map(k => set(a, k, T === BigInt64Array ? 7n : -70000.7)).join()); out.push(set(a, 0, '12'), set(a, 0, T === BigInt64Array ? 1 : 1n), a.length, Object.keys(a).join()); } var b = new ArrayBuffer(8, { maxByteLength: 16 }); var full = new Uint8Array(b), part = new Uint8Array(b, 4, 4); for (var n of [8, 6, 16, 0]) { b.resize(n); out.push(set(full, 5, 9), get(full, 5), set(part, 1, 8), get(part, 1), get(full, 12)); } var d = new Uint8Array([1, 2]); out.push(get(d, 1)); d.buffer.transfer(); out.push(get(d, 1), set(d, 1, 5)); var s = new Uint8Array(new SharedArrayBuffer(4), 1, 2); out.push(set(s, 1, 6), get(s, 2)); var f = Object.freeze([1, 2]); out.push(set(f, 1, 5), set(f, 2, 5), f.join()); out.join('|')", "1,1,,x,,,,,,,|-70000.7,-70000.7,-70000.7,-70000.7,-70000.7,-70000.7,-70000.7,-70000.7,-70000.7,-70000.7,-70000.7|12|1|4|0,1,2,3,0.5,-1,4294967295,4294967296,NaN,Infinity|1,1,-2,44,,,,,,,|-112,-112,-112,-112,undefined,undefined,undefined,undefined,undefined,undefined,undefined|12|TypeError|3|0,1,2|1,1,254,44,,,,,,,|144,144,144,144,undefined,undefined,undefined,undefined,undefined,undefined,undefined|12|TypeError|3|0,1,2|2,2,0,255,,,,,,,|0,0,0,0,undefined,undefined,undefined,undefined,undefined,undefined,undefined|12|TypeError|3|0,1,2|1,1,-2,300,,,,,,,|-4464,-4464,-4464,-4464,undefined,undefined,undefined,undefined,undefined,undefined,undefined|12|TypeError|3|0,1,2|1,1,65534,300,,,,,,,|61072,61072,61072,61072,undefined,undefined,undefined,undefined,undefined,undefined,undefined|12|TypeError|3|0,1,2|1,1,-2,300,,,,,,,|-70000,-70000,-70000,-70000,undefined,undefined,undefined,undefined,undefined,undefined,undefined|12|TypeError|3|0,1,2|1,1,4294967294,300,,,,,,,|4294897296,4294897296,4294897296,4294897296,undefined,undefined,undefined,undefined,undefined,undefined,undefined|12|TypeError|3|0,1,2|1.5,1.5,-2,300,,,,,,,|-70000.703125,-70000.703125,-70000.703125,-70000.703125,undefined,undefined,undefined,undefined,undefined,undefined,undefined|12|TypeError|3|0,1,2|1.5,1.5,-2,300,,,,,,,|-70000.7,-70000.7,-70000.7,-70000.7,undefined,undefined,undefined,undefined,undefined,undefined,undefined|12|TypeError|3|0,1,2|1,1,-2,3,,,,,,,|7,7,7,7,undefined,undefined,undefined,undefined,undefined,undefined,undefined|12|TypeError|3|0,1,2|9|9|8|8||9|9|undefined|||9|9|8|8|0|undefined||undefined|||2||undefined|6||TypeError|TypeError|1,2")]
    [InlineData("function get(o, k) { return o[k]; } function set(o, k, v) { 'use strict'; try { o[k] = v; return o[k]; } catch (e) { return e.constructor.name; } } var a = new Uint8Array(new Uint8Array([1, 2]).buffer.transferToImmutable()); [get(a, 1), set(a, 1, 5), get(a, 1), get(a, 2)].join()", "2,TypeError,2,")]
    [InlineData("var d = a => a.length + ':' + Object.keys(a).map(k => k + '=' + a[k]).join(); var r = []; r.push(d(Array(5).fill(1)), d(Array(5).fill('x', 1, -1)), d([1, , 3].fill(NaN, 1)), d([1, 'a', , 4].fill(null)), d([1, 2, 3].fill('b', 1, 2)), d(['a', 'b'].fill(7)), d([].fill(1)), d(Array(100).fill(0).fill(1, 98)).slice(-9)); var s = [1, 2, 3, 4]; s.shift(); s.length = 6; r.push(d(s.fill(5, 2)), d(s.concat(1))); var f = Object.freeze([1, 2]); try { f.fill(0); } catch (e) { r.push(e.name, d(f)); } var p = Object.preventExtensions([1, , 3]); try { p.fill(0); } catch (e) { r.push(e.name, d(p)); } var acc = [1, 2, 3]; Object.defineProperty(acc, 1, { set(v) { r.push('set' + v); }, get() { return 'g'; }, enumerable: true }); r.push(d(acc.fill(9))); class A extends Array { } r.push(d(new A(3).fill(2)), new A(3).fill(2) instanceof A); var h = Array(3); Object.setPrototypeOf(h, Object.create(Array.prototype, { 1: { set(v) { r.push('proto' + v); } } })); r.push(d(h.fill(4))); r.join('|')", "5:0=1,1=1,2=1,3=1,4=1|5:1=x,2=x,3=x|3:0=1,1=NaN,2=NaN|4:0=null,1=null,2=null,3=null|3:0=1,1=b,2=3|2:0=7,1=7|0:|98=1,99=1|6:0=2,1=3,2=5,3=5,4=5,5=5|7:0=2,1=3,2=5,3=5,4=5,5=5,6=1|TypeError|2:0=1,1=2|TypeError|3:0=0,2=3|set9|3:0=9,1=g,2=9|3:0=2,1=2,2=2|true|proto4|3:0=4,2=4")]
    [InlineData("var r = []; var target; class Base { constructor() { return target ?? this; } } class F extends Base { x = 1; length = 2; 0 = 'i'; #p = 3; #q = 4; get #a() { return this.#p; } set #a(v) { this.#p = v; } set #w(v) { this.#q = v; } #m() { return this.#q; } static read(o) { o.#a++; o.#w = 9; try { o.#w; } catch (e) { r.push(e.name); } try { o.#m = 1; } catch (e) { r.push(e.name); } return o.#a + ',' + o.#m(); } } function make(t) { target = t; try { const o = new F(); r.push(JSON.stringify(Object.getOwnPropertyDescriptors(o)), F.read(o)); } catch (e) { r.push(e.name); } } for (let i = 0; i < 3; i++) { make(null); make([]); make([1, 2, 3]); make({ get x() { return 5; } }); make(new Proxy({}, { defineProperty(t, k, d) { r.push('trap ' + String(k)); return Reflect.defineProperty(t, k, d); } })); make(Object.freeze({})); make(Object.defineProperty({}, 'x', { value: 1 })); make(new String('s')); make(new Uint8Array(2)); make(() => { }); } r.join('|')", "TypeError|TypeError|{\"0\":{\"value\":\"i\",\"writable\":true,\"enumerable\":true,\"configurable\":true},\"x\":{\"value\":1,\"writable\":true,\"enumerable\":true,\"configurable\":true},\"length\":{\"value\":2,\"writable\":true,\"enumerable\":true,\"configurable\":true}}|4,9|TypeError|TypeError|TypeError|TypeError|{\"0\":{\"value\":\"i\",\"writable\":true,\"enumerable\":true,\"configurable\":true},\"x\":{\"value\":1,\"writable\":true,\"enumerable\":true,\"configurable\":true},\"length\":{\"value\":2,\"writable\":true,\"enumerable\":true,\"configurable\":true}}|4,9|trap x|trap length|trap 0|TypeError|TypeError|{\"0\":{\"value\":\"i\",\"writable\":true,\"enumerable\":true,\"configurable\":true},\"x\":{\"value\":1,\"writable\":true,\"enumerable\":true,\"configurable\":true},\"length\":{\"value\":2,\"writable\":true,\"enumerable\":true,\"configurable\":true}}|4,9|TypeError|TypeError|TypeError|TypeError|TypeError|{\"0\":{\"value\":0,\"writable\":true,\"enumerable\":true,\"configurable\":true},\"1\":{\"value\":0,\"writable\":true,\"enumerable\":true,\"configurable\":true},\"x\":{\"value\":1,\"writable\":true,\"enumerable\":true,\"configurable\":true},\"length\":{\"value\":2,\"writable\":true,\"enumerable\":true,\"configurable\":true}}|4,9|TypeError|TypeError|{\"0\":{\"value\":\"i\",\"writable\":true,\"enumerable\":true,\"configurable\":true},\"length\":{\"value\":2,\"writable\":true,\"enumerable\":true,\"configurable\":true},\"name\":{\"value\":\"\",\"writable\":false,\"enumerable\":false,\"configurable\":true},\"x\":{\"value\":1,\"writable\":true,\"enumerable\":true,\"configurable\":true}}|4,9|TypeError|TypeError|{\"0\":{\"value\":\"i\",\"writable\":true,\"enumerable\":true,\"configurable\":true},\"x\":{\"value\":1,\"writable\":true,\"enumerable\":true,\"configurable\":true},\"length\":{\"value\":2,\"writable\":true,\"enumerable\":true,\"configurable\":true}}|4,9|TypeError|TypeError|TypeError|TypeError|{\"0\":{\"value\":\"i\",\"writable\":true,\"enumerable\":true,\"configurable\":true},\"x\":{\"value\":1,\"writable\":true,\"enumerable\":true,\"configurable\":true},\"length\":{\"value\":2,\"writable\":true,\"enumerable\":true,\"configurable\":true}}|4,9|trap x|trap length|trap 0|TypeError|TypeError|{\"0\":{\"value\":\"i\",\"writable\":true,\"enumerable\":true,\"configurable\":true},\"x\":{\"value\":1,\"writable\":true,\"enumerable\":true,\"configurable\":true},\"length\":{\"value\":2,\"writable\":true,\"enumerable\":true,\"configurable\":true}}|4,9|TypeError|TypeError|TypeError|TypeError|TypeError|{\"0\":{\"value\":0,\"writable\":true,\"enumerable\":true,\"configurable\":true},\"1\":{\"value\":0,\"writable\":true,\"enumerable\":true,\"configurable\":true},\"x\":{\"value\":1,\"writable\":true,\"enumerable\":true,\"configurable\":true},\"length\":{\"value\":2,\"writable\":true,\"enumerable\":true,\"configurable\":true}}|4,9|TypeError|TypeError|{\"0\":{\"value\":\"i\",\"writable\":true,\"enumerable\":true,\"configurable\":true},\"length\":{\"value\":2,\"writable\":true,\"enumerable\":true,\"configurable\":true},\"name\":{\"value\":\"\",\"writable\":false,\"enumerable\":false,\"configurable\":true},\"x\":{\"value\":1,\"writable\":true,\"enumerable\":true,\"configurable\":true}}|4,9|TypeError|TypeError|{\"0\":{\"value\":\"i\",\"writable\":true,\"enumerable\":true,\"configurable\":true},\"x\":{\"value\":1,\"writable\":true,\"enumerable\":true,\"configurable\":true},\"length\":{\"value\":2,\"writable\":true,\"enumerable\":true,\"configurable\":true}}|4,9|TypeError|TypeError|TypeError|TypeError|{\"0\":{\"value\":\"i\",\"writable\":true,\"enumerable\":true,\"configurable\":true},\"x\":{\"value\":1,\"writable\":true,\"enumerable\":true,\"configurable\":true},\"length\":{\"value\":2,\"writable\":true,\"enumerable\":true,\"configurable\":true}}|4,9|trap x|trap length|trap 0|TypeError|TypeError|{\"0\":{\"value\":\"i\",\"writable\":true,\"enumerable\":true,\"configurable\":true},\"x\":{\"value\":1,\"writable\":true,\"enumerable\":true,\"configurable\":true},\"length\":{\"value\":2,\"writable\":true,\"enumerable\":true,\"configurable\":true}}|4,9|TypeError|TypeError|TypeError|TypeError|TypeError|{\"0\":{\"value\":0,\"writable\":true,\"enumerable\":true,\"configurable\":true},\"1\":{\"value\":0,\"writable\":true,\"enumerable\":true,\"configurable\":true},\"x\":{\"value\":1,\"writable\":true,\"enumerable\":true,\"configurable\":true},\"length\":{\"value\":2,\"writable\":true,\"enumerable\":true,\"configurable\":true}}|4,9|TypeError|TypeError|{\"0\":{\"value\":\"i\",\"writable\":true,\"enumerable\":true,\"configurable\":true},\"length\":{\"value\":2,\"writable\":true,\"enumerable\":true,\"configurable\":true},\"name\":{\"value\":\"\",\"writable\":false,\"enumerable\":false,\"configurable\":true},\"x\":{\"value\":1,\"writable\":true,\"enumerable\":true,\"configurable\":true}}|4,9")]
    [InlineData("var r = []; var names = s => { const m = [...s.matchAll(/at (?:Object\\.)?((?:new |get )?\\w+)(?: \\[as \\w+\\])? \\([^()]*:(\\d+)\\)/g)]; return m.slice(0, m.findIndex(x => x[1] === 'caller') + 1).map(x => x[1] + ':' + x[2]).join('<'); }; function read(o) { return o.g; } function calc(o) { const d = o.a - 1; return d < 0 ? o : +o + d; } function P(o) { this.v = o.g; } function Q(o) { return o; } class K { constructor(o) { this.k = o.g; } } function deep(o) { return o.deep; } var o = { a: 5, get g() { return names(new Error('x').stack); }, valueOf() { return 7; } }; var bad = { get g() { throw new TypeError('bad ' + names(new Error('y').stack)); }, a: 1n }; var rec = { get deep() { return deep(this); } }; function caller(v) { try { read(v); } catch (e) { r.push('c:' + e.message); } try { return [read(v), calc(v), new P(v).v, new K(v).k, new Q(v) === v, new Q(1) instanceof Q].join(); } catch (e) { return e.name + ':' + e.message + ':' + names(e.stack); } finally { r.push(v === null ? 'null' : typeof v); } } for (let i = 0; i < 4; i++) { r.push(caller(o), caller(bad), caller({ a: 0 }), caller(null), caller(o)); for (const f of [() => calc(bad), () => K(o), () => new calc(o).a]) { try { r.push(String(f())); } catch (e) { r.push(e.message); } } try { deep(rec); } catch (e) { r.push(e.name); } } [r.length, ...new Set(r)].join('|')", "64|object|c:bad get g:627<read:259<caller:735|c:Cannot read properties of null (reading 'g')|null|get g:517<read:259<caller:800,11,get g:517<P:358<caller:822,get g:517<K:429<caller:834,true,true|TypeError:bad get g:627<read:259<caller:800:get g:598<read:259<caller:800|,[object Object],,,true,true|TypeError:Cannot read properties of null (reading 'g'):read:259<caller:800|Cannot mix BigInt and other types, use explicit conversions|Class constructor K cannot be invoked without 'new'|undefined|RangeError")]
    [InlineData("var r = []; function fact(o) { return o.n; } var chain = n => ({ get n() { return n === 0 ? 1 : n * fact(chain(n - 1)); } }); function add(a, b, c) { 'use strict'; return [this === undefined, a, b, c, arguments.length].join('/'); } function self() { return typeof this; } function opt(a, b) { return b; } function block(o, t) { { let x = o.v; const g = () => x; if (t) return g; o.w.z; } return 1; } var makers = [1, 2, 3].map(k => v => v + k); var counter = (() => { let n = 0; return { inc: d => { n += d; return n; }, get: () => n }; })(); var swap = { valueOf() { return makers[0]({ valueOf() { return makers[1](10); } }); } }; for (let i = 0; i < 6; i++) { r.push(fact(chain(i))); r.push(add(), add(i), add(i, 'b'), add(1, 2, 3, 4, 5, 6, 7), add()); r.push(self(), self.call(1), self.call('s'), self.call(null)); r.push(opt(1, 2), opt(1), opt(), opt(1, 2, 3)); r.push(makers.map(m => m(i)).join(), makers[0](swap)); try { r.push(block({ v: i, w: null })); } catch (e) { r.push(e.name); } r.push(block({ v: i }, true)(), block({ v: -i, w: 1 }), counter.inc(i), counter.get()); r.push([3, 1, 2].sort((a, b) => b - a).join(), [1, 2, 3].reduce((a, b) => a + b, i)); } r.join()", "1,true////0,true/0///1,true/0/b//2,true/1/2/3/7,true////0,object,object,object,object,2,,,2,1,2,3,14,TypeError,0,1,0,0,3,2,1,6,1,true////0,true/1///1,true/1/b//2,true/1/2/3/7,true////0,object,object,object,object,2,,,2,2,3,4,14,TypeError,1,1,1,1,3,2,1,7,2,true////0,true/2///1,true/2/b//2,true/1/2/3/7,true////0,object,object,object,object,2,,,2,3,4,5,14,TypeError,2,1,3,3,3,2,1,8,6,true////0,true/3///1,true/3/b//2,true/1/2/3/7,true////0,object,object,object,object,2,,,2,4,5,6,14,TypeError,3,1,6,6,3,2,1,9,24,true////0,true/4///1,true/4/b//2,true/1/2/3/7,true////0,object,object,object,object,2,,,2,5,6,7,14,TypeError,4,1,10,10,3,2,1,10,120,true////0,true/5///1,true/5/b//2,true/1/2/3/7,true////0,object,object,object,object,2,,,2,6,7,8,14,TypeError,5,1,15,15,3,2,1,11")]
    [InlineData("var r = []; var s = Symbol('s'); function T(f) { 'use strict'; try { return f(); } catch (e) { return e.name; } } var log = []; function make(k) { const o = [{}, { a: 1, b: 2 }, { a: 1, get g() { return this.a; }, set g(v) { log.push(v); }, [s]: 3 }, function F(x) { }, { a: 1, 0: 'z', b: 2 }, class { static x = 1; static #p = 2; static p() { return ++this.#p; } }, [1, , 'q'], Object.fromEntries(Array.from({ length: 70 }, (_, i) => ['k' + i, i])), Object.create({ a: 5, get b() { return 6; } }), new Date(0), Object.defineProperties({}, { a: { value: 1, writable: true }, b: { value: 2, configurable: true, enumerable: true } })][k]; return o; } function d(o) { return Reflect.ownKeys(o).slice(0, 6).map(k => { const p = Object.getOwnPropertyDescriptor(o, k); return String(k) + (p.writable ? 'w' : '') + (p.enumerable ? 'e' : '') + (p.configurable ? 'c' : '') + (p.get ? 'g' : '') + (p.set ? 's' : ''); }).join(); } function w(o, v) { 'use strict'; o.a = v; return o.a; } function sloppy(o, v) { o.a = v; return o.a; } function add(o) { 'use strict'; o.fresh = 1; return o.fresh; } function del(o) { 'use strict'; return delete o.a; } function rd(o) { return [o.a, o.b, o.g, o.fresh, o[s]].join(); } for (let i = 0; i < 3; i++) for (let k = 0; k < 11; k++) for (const op of ['preventExtensions', 'seal', 'freeze']) { const o = make(k), twin = make(k); T(() => w(twin, 0)); Object[op](o); r.push(op[0] + k + d(o), [Object.isExtensible(o), Object.isSealed(o), Object.isFrozen(o)].map(Number).join(''), rd(o), T(() => w(o, 7)), sloppy(o, 8), T(() => add(o)), T(() => del(o)), rd(o), T(() => w(twin, 9)), T(() => add(twin)), T(() => { o.g = 4; return 'set'; }), T(() => Object.defineProperty(o, 'a', { value: 12 }).a), T(() => Object.defineProperty(o, 'a', { enumerable: false }).a), T(() => { const c = Object.create(o); return w(c, 3) + ':' + Object.hasOwn(c, 'a'); }), T(() => { Object.freeze(o); return Object.isFrozen(o); }), Object.keys(o).length, T(() => Object.assign({}, o).a), { ...o }.a, JSON.stringify(o)?.length); if (k === 5) r.push(o.p(), new o() instanceof o); if (k === 3) r.push(o.prototype.constructor === o, T(() => { o.prototype = 1; return 'p'; })); } const proto = { m() { return 1; }, v: 1 }; const kid = Object.create(proto); for (let i = 0; i < 6; i++) { r.push(kid.m() + kid.v); if (i === 2) Object.freeze(proto); T(() => { kid.v = i; }); T(() => { proto.v = 50; }); } const eq = Object.freeze(Object.freeze({ q: 1 })); r.push(eq.q, log.length); var h = 0; for (const c of r.join()) h = (h * 31 + c.charCodeAt(0)) | 0; r.length + ':' + h + ':' + r.slice(0, 380).join('|')", "1925:1438716879:p0|011|,,,,|TypeError||TypeError|true|,,,,|9|1|set|TypeError|TypeError|3:true|true|0|||2|s0|011|,,,,|TypeError||TypeError|true|,,,,|9|1|set|TypeError|TypeError|3:true|true|0|||2|f0|011|,,,,|TypeError||TypeError|true|,,,,|9|1|set|TypeError|TypeError|3:true|true|0|||2|p1awec,bwec|000|1,2,,,|7|8|TypeError|true|,2,,,|9|1|set|TypeError|TypeError|3:true|true|1|||7|s1awe,bwe|010|1,2,,,|7|8|TypeError|TypeError|8,2,,,|9|1|set|12|TypeError|3:true|true|2|12|12|14|f1ae,be|011|1,2,,,|TypeError|1|TypeError|TypeError|1,2,,,|9|1|set|TypeError|TypeError|TypeError|true|2|1|1|13|p2awec,gecgs,Symbol(s)wec|000|1,,1,,3|7|8|TypeError|true|,,,,3|9|1|set|TypeError|TypeError|3:true|true|1|||2|s2awe,gegs,Symbol(s)we|010|1,,1,,3|7|8|TypeError|TypeError|8,,8,,3|9|1|set|12|TypeError|3:true|true|2|12|12|15|f2ae,gegs,Symbol(s)e|011|1,,1,,3|TypeError|1|TypeError|TypeError|1,,1,,3|9|1|set|TypeError|TypeError|TypeError|true|2|1|1|13|p3lengthc,namec,argumentsg,callerg,prototypew|000|,,,,|TypeError||TypeError|true|,,,,|9|1|set|TypeError|TypeError|3:true|true|0||||true|p|s3length,name,argumentsg,callerg,prototypew|010|,,,,|TypeError||TypeError|true|,,,,|9|1|set|TypeError|TypeError|3:true|true|0||||true|p|f3length,name,argumentsg,callerg,prototype|011|,,,,|TypeError||TypeError|true|,,,,|9|1|set|TypeError|TypeError|3:true|true|0||||true|p|p40wec,awec,bwec|000|1,2,,,|7|8|TypeError|true|,2,,,|9|1|set|TypeError|TypeError|3:true|true|2|||15|s40we,awe,bwe|010|1,2,,,|7|8|TypeError|TypeError|8,2,,,|9|1|set|12|TypeError|3:true|true|3|12|12|22|f40e,ae,be|011|1,2,,,|TypeError|1|TypeError|TypeError|1,2,,,|9|1|set|TypeError|TypeError|TypeError|true|3|1|1|21|p5lengthc,namec,prototype,pwc,xwec|000|,,,,|TypeError||TypeError|true|,,,,|9|1|set|TypeError|TypeError|3:true|true|1||||3|true|s5length,name,prototype,pw,xwe|010|,,,,|TypeError||TypeError|true|,,,,|9|1|set|TypeError|TypeError|3:true|true|1||||3|true|f5length,name,prototype,p,xe|011|,,,,|TypeError||TypeError|true|,,,,|9|1|set|TypeError|TypeError|3:true|true|1||||3|true|p60wec,2wec,lengthw|000|,,,,|TypeError||TypeError|true|,,,,|9|1|set|TypeError|TypeError|3:true|true|2|||12|s60we,2we,lengthw|010|,,,,|TypeError||TypeError|true")]
    [InlineData("var r = []; function T(f) { try { return f(); } catch (e) { return e.constructor.name; } } class A { constructor(a, b = 2, ...c) { this.a = a; this.b = b; this.n = new.target.name; this.c = c.length + ':' + arguments.length; } m(x) { return 'A' + x + this.a; } get g() { return 'g' + this.a; } static s() { return 'S' + this.name; } } class B extends A { constructor(a, b) { super(a, b); this.d = 1; } m(x) { return super.m(x) + super.g; } static s() { return super.s() + 'B'; } } class C extends B { } class D extends A { constructor(...x) { const f = () => super(...x, 1, 2, 3, 4); f(); } } class E extends A { constructor(a) { super(a, 1, 2, 3); } } class F extends A { constructor(a) { if (a === 1) super(); if (a === 2) { super(1); super(2); } if (a === 3) return {}; if (a === 4) return 1; if (a === 5) return this; } } class G extends A { #p = 1; q = super.m('q'); #z() { return this.#p; } get p() { return this.#z(); } } class N extends null { } class P extends (function () { return { own: 1 }; }) { f = 1; } class X extends Array { constructor(n) { super(n); } } class Y extends Error { constructor(m) { super(m); this.name = 'Y'; } } function rest(a, ...b) { return b.length + ':' + b.join('-') + Array.isArray(b); } function args(a) { a = 9; return arguments[0] + ',' + arguments.length + ',' + typeof arguments.callee; } function sargs(a) { 'use strict'; a = 9; const x = arguments; return x[0] + ',' + x.length + ',' + T(() => x.callee); } function leak() { return arguments; } function nt() { return new.target === undefined ? 'call' : new.target; } function tag(s, ...v) { return s.raw.join('|') + s.length + v.join() + Object.isFrozen(s); } function same() { return (s => s)`a${1}b`; } function re(s) { return /b+/g.exec(s)?.index; } function rx() { return /x/y; } var obj = { __proto__: { hi() { return 'base' + this.k; } }, k: 7, hi() { return super.hi() + '!'; }, miss() { return super.nope; } }; for (let i = 0; i < 5; i++) { for (const K of [A, B, C, D, E, G]) { const o = new K(i, 5, 6); r.push(K.name + JSON.stringify(o), o.m(i), o.g, K.s(), o.constructor === K, T(() => K(1))); } for (let k = 0; k < 6; k++) r.push(T(() => JSON.stringify(new F(k)))); r.push(new G(3).p, T(() => new N()), JSON.stringify(new P()), new X(i).length, new X(3) instanceof X, String(new Y('m' + i)), rest(), rest(1), rest(1, 2, 3), args(1, 2), args(), sargs(1, 2), leak(1, i).length, leak(5)[0], nt(), T(() => typeof new nt()), tag`a${i}\\n${2}`, same() === same(), re('abb' + i), rx() === rx(), obj.hi(), obj.miss(), Reflect.construct(B, [1, 2], C) instanceof C, Reflect.construct(A, [1], Array).n); } const big = [0n, 1n, -1n, 5n, 2n ** 62n, 2n ** 63n - 1n, -(2n ** 63n), 2n ** 63n, 2n ** 64n, -(2n ** 65n) + 3n, 3037000500n, -3037000500n]; function ops(a, b) { return [a + b, a - b, a * b, a & b, a | b, a ^ b, T(() => a / b), T(() => a % b), a < b, a === b, -a, ~a].join(); } for (const a of big) for (const b of big) r.push(ops(a, b)); r.push(T(() => 1n + 1), 1n + 'a', T(() => 1n & 1), [1n] + 1n, { valueOf() { return 2n; } } * 3n); for (const n of [0, 1, 7, 8, 9, 63, 64, 65]) { const o = Object.fromEntries(Array.from({ length: n }, (_, i) => ['k' + i, i])); r.push(Object.keys(o).join('') + Object.values(o).join('') + Object.entries(o).join('')); } var h = 0; for (const c of r.join('|')) h = (h * 31 + c.charCodeAt(0)) | 0; r.length + ':' + h + ':' + r.slice(0, 60).join('|')", "487:312908489:A{\"a\":0,\"b\":5,\"n\":\"A\",\"c\":\"1:3\"}|A00|g0|SA|true|TypeError|B{\"a\":0,\"b\":5,\"n\":\"B\",\"c\":\"0:2\",\"d\":1}|A00g0|g0|SBB|true|TypeError|C{\"a\":0,\"b\":5,\"n\":\"C\",\"c\":\"0:2\",\"d\":1}|A00g0|g0|SCB|true|TypeError|D{\"a\":0,\"b\":5,\"n\":\"D\",\"c\":\"5:7\"}|A00|g0|SD|true|TypeError|E{\"a\":0,\"b\":1,\"n\":\"E\",\"c\":\"2:4\"}|A00|g0|SE|true|TypeError|G{\"a\":0,\"b\":5,\"n\":\"G\",\"c\":\"1:3\",\"q\":\"Aq0\"}|A00|g0|SG|true|TypeError|ReferenceError|{\"b\":2,\"n\":\"F\",\"c\":\"0:0\"}|ReferenceError|{}|TypeError|ReferenceError|1|TypeError|{\"own\":1,\"f\":1}|0|true|Y: m0|0:true|0:true|2:2-3true|9,2,function|undefined,0,function|1,2,TypeError|2|5|call|function|a|\\n|30,2true|true")]
    [InlineData("var r = []; const it = ''[Symbol.iterator]().__proto__; const next = it.next; for (let i = 0; i < 3; i++) { r.push([...'aé😀\\ud83d!'].length, JSON.stringify(Object.entries('ab'[Symbol.iterator]().next())), Object.keys(''[Symbol.iterator]().next()).join()); const x = 'xyz'[Symbol.iterator](); for (const c of x) { r.push(c); break; } r.push([...x].join('-'), x.next().done, x.next().value); const [a, , b = 'd', ...rest] = 'pq'; r.push(a + b + rest.length); for (const v of [1, {}, new Map().keys(), []]) { try { next.call(v); } catch (e) { r.push(e.name); } } r.push(Array.from('h😀').length, new Set('hello').size, Math.max(...'123')); if (i === 1) it.next = function () { const n = next.call(this); return n.done ? n : { value: n.value + '*', done: false }; }; } it.next = next; var o = 'q'[Symbol.iterator]().next(); o.extra = 1; o.value = 2; r.push(JSON.stringify(o), JSON.stringify('q'[Symbol.iterator]().next()), new Function('async', 'of', 'let get = async + of; return get + arguments.length')(1, 2), eval('var yield_ = 1; var let_ = { async: 1, get get() { return 2; }, static: 3 }; let_.get + let_.static')); r.join('|')", "5|[[\"value\",\"a\"],[\"done\",false]]|value,done|x|y-z|true||pd0|TypeError|TypeError|TypeError|TypeError|2|4|3|5|[[\"value\",\"a\"],[\"done\",false]]|value,done|x|y-z|true||pd0|TypeError|TypeError|TypeError|TypeError|2|4|3|5|[[\"value\",\"a*\"],[\"done\",false]]|value,done|x*|y*-z*|true||p*d0|TypeError|TypeError|TypeError|TypeError|2|4|NaN|{\"value\":2,\"done\":false,\"extra\":1}|{\"value\":\"q\",\"done\":false}|5|5")]
    [InlineData("var r = []; function T(f) { try { return f(); } catch (e) { return e.constructor.name; } } function iter(n, log, bad) { let i = 0; return { [Symbol.iterator]() { return this; }, next() { if (bad === 'next') throw new RangeError('n'); return { done: i >= n, value: i++ }; }, return() { log.push('ret' + i); if (bad === 'ret') throw new EvalError('r'); return bad === 'obj' ? 1 : {}; } }; } function d(it) { const [a, , b = 'x', ...c] = it; return [a, b, c.length].join(); } function d2(it) { let a, b; [a, b] = it; [a, b] = [b, a]; return a + '/' + b; } function inn(k, o) { return k in o; } function del(o, k) { 'use strict'; const x = delete o.a; return x && delete o[k]; } function sdel(o, k) { return [delete o.a, delete o[k]].join(); } function lit(i, s) { return { __proto__: { p: 1 }, i, ...s, ['c' + i]: i, m() { return this.i; }, get g() { return this.i + 1; }, set g(v) { this.i = v; }, [Symbol.toStringTag]: 'L', async *ag() { } }; } function fi(o) { let s = ''; for (const k in o) { if (k === 'skip') continue; if (k === 'stop') break; s += k + ';'; delete o.later; } return s; } function nested(o) { let n = 0; for (const a in o) for (const b in o) n++; return n; } function to(n) { return typeof nope + typeof Math + (typeof nope === n); } function sp(...x) { return [0, ...x, ...'ab', ...new Set(x)].join(); } function pp(o, k) { const a = o[k]++; const b = o[k]--; const c = o.v++; return [a, b, c, o[k] += 2, o.v ??= 4].join(); } for (let i = 0; i < 4; i++) { const log = []; r.push(d([1, 2, undefined, 4, 5]), d(iter(1, log)), d(iter(9, log).constructor === 1 ? 0 : 'abcd'), d2(iter(5, log)), d2(iter(1, log)), T(() => d2(iter(5, log, 'ret'))), T(() => d2(iter(5, log, 'next'))), T(() => d2(iter(5, log, 'obj'))), T(() => d2(1)), T(() => d(null)), log.join('')); r.push(inn('a', { a: 1 }), inn(1, [1]), inn(1, [1, 2]), inn(Symbol.iterator, []), T(() => inn('a', 1)), T(() => inn({ toString() { throw new RangeError(); } }, {})), inn('x', new Proxy({}, { has() { return true; } }))); r.push(del({ a: 1, b: 2 }, 'b'), T(() => del(Object.freeze({ a: 1 }), 'b')), sdel(Object.freeze({ a: 1 }), 'b'), T(() => del(null, 'a')), T(() => sdel({}, { toString() { throw new URIError(); } }))); const l = lit(i, i % 2 ? { z: 1, get q() { return 5; } } : null); l.g = 8; r.push(JSON.stringify(l), l.m(), l.g, String(l), l.p, l.m.name, Object.getOwnPropertyDescriptor(l, 'g').get.name); r.push(fi({ a: 1, skip: 2, b: 3, later: 1, stop: 4, c: 5 }), fi(Object.create({ x: 1, a: 2 }, { a: { value: 1 }, y: { value: 1, enumerable: true } })), fi([1, 2]), fi('hi'), fi(null), fi(5), nested({ a: 1, b: 2, c: 3 }), to('undefined'), sp(1, 2), T(() => sp(...[1], ...iter(2, log, 'next'))), pp({ k: 1, v: null }, 'k'), pp([1n, 2], 1)); } var h = 0; for (const c of r.join('|')) h = (h * 31 + c.charCodeAt(0)) | 0; r.length + ':' + h + ':' + r.slice(0, 48).join('|')", "168:716997354:1,x,2|0,x,0|a,c,1|1/0|undefined/0|EvalError|RangeError|TypeError|TypeError|TypeError|ret2ret2ret2|true|false|true|true|TypeError|RangeError|true|true|TypeError|false,true|TypeError|URIError|{\"i\":8,\"c0\":0,\"g\":9}|8|9|[object L]|1|m|get g|a;b;|y;x;|0;1;|0;1;|||9|undefinedobjecttrue|0,1,2,a,b,1,2|RangeError|1,2,0,3,1|2,3,NaN,4,NaN|1,x,2|0,x,0|a,c,1|1/0|undefined/0|EvalError")]
    [InlineData("var r = []; function T(f) { try { return f(); } catch (e) { return e.constructor.name + ':' + e.message.length; } } function leaf(x) { return x + 1; } function mid(x) { let s = 0; for (let i = 0; i < 3; i++) s += leaf(x + i); return s; } function outer(x) { return mid(x) + mid(x + 1); } function thrower(x) { if (x > 5) throw new RangeError('big' + x); return mid(x); } function through(x) { return thrower(x) * 2; } function caught(x) { try { return through(x); } catch (e) { return e.message; } finally { r.push('f' + x); } } function nul(o) { mid(1); return o.p.q; } function nulCaller(o) { return nul(o) + 1; } function rec(n) { return n === 0 ? 0 : 1 + rec(n - 1); } function even(n) { return n === 0 ? true : odd(n - 1); } function odd(n) { return n === 0 ? false : even(n - 1); } function inf(n) { return 1 + inf(n + 1); } class A { constructor(x) { this.x = mid(x); this.t = new.target.name; } get v() { return outer(this.x); } add(y) { return this.x + mid(y) + this.v; } static make(x) { return new this(x); } } class B extends A { constructor(x) { super(mid(x)); this.y = super.add(x); } add(y) { return super.add(y) - 1; } } function Ret(x) { this.a = mid(x); if (x & 1) return { other: x }; } function sloppy() { mid(1); return typeof this + (this === globalThis); } function strict() { 'use strict'; mid(1); return typeof this; } function args() { mid(1); arguments[0] = 9; return arguments.length + ':' + arguments[0]; } function clos(x) { let y = mid(x); return () => y++ + leaf(y); } function cb(x) { return [1, 2, 3].map(v => mid(v) + x).join(); } function callCb(x) { return cb(x) + '|' + cb(x + 1); } function* gen(x) { yield mid(x); yield outer(x); } function useGen(x) { let s = 0; for (const v of gen(x)) s += v; return s; } function spread(...a) { return mid(a.length) + Math.max(...a); } function callSpread(x) { return spread(x, ...[1, 2, x]); } for (let i = 0; i < 9; i++) { r.push(outer(i), caught(i), T(() => through(i)), T(() => nulCaller({ p: i < 4 ? { q: i } : null })), rec(i * 40), even(i * 31), i === 4 ? T(() => inf(0)).split(':')[0] : 0); const b = B.make(i); r.push(b.x, b.t, b.y, b.add(i), b.v, JSON.stringify(new Ret(i)), sloppy.call(i), strict.call(i), sloppy(), strict(), args(1, 2), args()); const c = clos(i); r.push(c(), c(), callCb(i), useGen(i), callSpread(i), T(() => A(1)), T(() => new leaf(1).z)); } var h = 0; for (const c of r.join('|')) h = (h * 31 + c.charCodeAt(0)) | 0; r.length + ':' + h + ':' + r.slice(60, 100).join('|')", "243:-87255434:true|0|42|B|321|320|267|{\"a\":12}|objectfalse|number|objecttrue|undefined|2:9|0:9|26|28|11,14,17|12,15,18|39|20|TypeError:51||f3|33|30|30|4|120|false|0|51|B|387|386|321|{\"other\":3}|objectfalse|number|objecttrue|undefined|2:9")]
    [InlineData("var r = []; const s1 = Symbol('a'), s2 = Symbol('a'); function get(o, k) { return o[k]; } class P { get [s2]() { return this.v; } } P.prototype[s1] = 'proto'; const o = { [s1]: 1, a: 2 }, p = new P(); p.v = 7; for (let i = 0; i < 12; i++) { r.push(get(o, s1), get(o, s2), get(p, s1), get(p, s2), get(o, 'a')); if (i === 4) o[s1] = 5; if (i === 5) P.prototype[s1] = 'changed'; if (i === 6) Object.prototype[s2] = 'late'; if (i === 7) delete o[s1]; if (i === 8) p[s1] = 'own'; if (i === 9) Object.defineProperty(o, s1, { get() { return 'getter' + this.a; }, configurable: true }); if (i === 10) Object.setPrototypeOf(p, null); } delete Object.prototype[s2]; function iter(x) { return typeof x[Symbol.iterator]; } for (const x of [[], 'a', new Map(), 1, {}, new Uint8Array(1), new Proxy([], {})]) for (let i = 0; i < 3; i++) r.push(iter(x)); let e; try { get(null, s1); } catch (x) { e = x.constructor.name; } r.push(e); r.join()", "1,,proto,7,2,1,,proto,7,2,1,,proto,7,2,1,,proto,7,2,1,,proto,7,2,5,,proto,7,2,5,,changed,7,2,5,late,changed,7,2,,late,changed,7,2,,late,own,7,2,getter2,late,own,7,2,getter2,late,own,,2,function,function,function,function,function,function,function,function,function,undefined,undefined,undefined,undefined,undefined,undefined,function,function,function,function,function,function,TypeError")]
    [InlineData("var r = []; class V { constructor(x) { this.x = x; this.y = 'y'; this.z = 1.5; } get g() { return this.x; } set g(v) { this.x = v; } } function big(p, q, mode) { let a = 1, b = 2.5, c = '3', d = null, e = 5n, f = true, s = 0; for (let i = 0; i < 4; i++) { a = p.x + q.x; b = p.x - q.x; s += a * b; p.x += q.z * i; q.x -= p.z * 2; p.z = q.z / 3; s += p.x * q.x - p.z; c = c + i; c = p.y + q.y + c; d = p.x > q.x ? p : q; d.y = c; p.w = d; s += (p.w === p ? 1 : 2) * d.z; e = e * 3n + 1n; f = f + 1; p.x = -p.x; q.z = p.z + q.z; s = s - f * a; a = a - 1; b = b * a / 7; p.g = q.g + 1; q.g = p.g * p.z; if (mode === 1 && i === 2) s += p.missing.deep; if (mode === 2 && i === 1) p = undefined; if (mode === 3 && i === 1) q = null; if (mode === 4) p.x = 'str'; if (mode === 5) { s = s - {}; b = [] + b; c = c.length * '2'; } } return [s, a, b, c, e, f, p.x, q.x, p.z, d.y].join(); } function safe(mode) { const p = new V(3), q = new V(4); try { return big(p, q, mode); } catch (e) { return e.constructor.name + e.message + p.x + q.z; } } for (let i = 0; i < 6; i++) for (let m = 0; m < 6; m++) r.push(safe(m)); r.push(big({ x: 1, z: 2, y: 'a' }, Object.freeze({ x: 1, z: 2, y: 'b', g: 7 }), 0)); const o = {}; Object.defineProperty(o, 'x', { get() { return 5; }, set(v) { r.push('set' + v); } }); o.z = 1; o.y = 1; r.push(big(o, new V(1), 0)); try { r.push(big(1n, new V(1), 0)); } catch (e) { r.push(e.constructor.name); } r.push(-0 * 1 === 0, Object.is((function (a, b) { return a * b; })(-0, 1), -0), (function (a, b) { return a / b; })(1, 0)); r.join('|')", "-53.75445816186557,-0.37037037037037024,-0.0019596315892612183,yy30yyy301yyy30yyy3012yyy30yyy301yyy30yyy30123,445,5,-0.4814814814814814,-0.5706447187928668,1.1851851851851851,yy30yyy301yyy30yyy3012yyy30yyy301yyy30yyy30123|TypeErrorCannot read properties of undefined (reading 'deep')0.333333333333333373.5555555555555554|TypeErrorCannot read properties of undefined (reading 'x')12.6666666666666665|TypeErrorCannot read properties of null (reading 'x')12.6666666666666665|NaN,NaN,NaN,yy30yy30yy30yyy301yy30yyy3012yy30yy30yyy301yy30yyy30123,445,5,str,-0.5706447187928668,1.1851851851851851,yy30yy30yy30yyy301yy30yyy3012yy30yy30yyy301yy30yyy30123|NaN,-0.37037037037037024,-0.0019596315892612183,24,445,5,-0.4814814814814814,-0.5706447187928668,1.1851851851851851,yy30y9y14y21|-53.75445816186557,-0.37037037037037024,-0.0019596315892612183,yy30yyy301yyy30yyy3012yyy30yyy301yyy30yyy30123,445,5,-0.4814814814814814,-0.5706447187928668,1.1851851851851851,yy30yyy301yyy30yyy3012yyy30yyy301yyy30yyy30123|TypeErrorCannot read properties of undefined (reading 'deep')0.333333333333333373.5555555555555554|TypeErrorCannot read properties of undefined (reading 'x')12.6666666666666665|TypeErrorCannot read properties of null (reading 'x')12.6666666666666665|NaN,NaN,NaN,yy30yy30yy30yyy301yy30yyy3012yy30yy30yyy301yy30yyy30123,445,5,str,-0.5706447187928668,1.1851851851851851,yy30yy30yy30yyy301yy30yyy3012yy30yy30yyy301yy30yyy30123|NaN,-0.37037037037037024,-0.0019596315892612183,24,445,5,-0.4814814814814814,-0.5706447187928668,1.1851851851851851,yy30y9y14y21|-53.75445816186557,-0.37037037037037024,-0.0019596315892612183,yy30yyy301yyy30yyy3012yyy30yyy301yyy30yyy30123,445,5,-0.4814814814814814,-0.5706447187928668,1.1851851851851851,yy30yyy301yyy30yyy3012yyy30yyy301yyy30yyy30123|TypeErrorCannot read properties of undefined (reading 'deep')0.333333333333333373.5555555555555554|TypeErrorCannot read properties of undefined (reading 'x')12.6666666666666665|TypeErrorCannot read properties of null (reading 'x')12.6666666666666665|NaN,NaN,NaN,yy30yy30yy30yyy301yy30yyy3012yy30yy30yyy301yy30yyy30123,445,5,str,-0.5706447187928668,1.1851851851851851,yy30yy30yy30yyy301yy30yyy3012yy30yy30yyy301yy30yyy30123|NaN,-0.37037037037037024,-0.0019596315892612183,24,445,5,-0.4814814814814814,-0.5706447187928668,1.1851851851851851,yy30y9y14y21|-53.75445816186557,-0.37037037037037024,-0.0019596315892612183,yy30yyy301yyy30yyy3012yyy30yyy301yyy30yyy30123,445,5,-0.4814814814814814,-0.5706447187928668,1.1851851851851851,yy30yyy301yyy30yyy3012yyy30yyy301yyy30yyy30123|TypeErrorCannot read properties of undefined (reading 'deep')0.333333333333333373.5555555555555554|TypeErrorCannot read properties of undefined (reading 'x')12.6666666666666665|TypeErrorCannot read properties of null (reading 'x')12.6666666666666665|NaN,NaN,NaN,yy30yy30yy30yyy301yy30yyy3012yy30yy30yyy301yy30yyy30123,445,5,str,-0.5706447187928668,1.1851851851851851,yy30yy30yy30yyy301yy30yyy3012yy30yy30yyy301yy30yyy30123|NaN,-0.37037037037037024,-0.0019596315892612183,24,445,5,-0.4814814814814814,-0.5706447187928668,1.1851851851851851,yy30y9y14y21|-53.75445816186557,-0.37037037037037024,-0.0019596315892612183,yy30yyy301yyy30yyy3012yyy30yyy301yyy30yyy30123,445,5,-0.4814814814814814,-0.5706447187928668,1.1851851851851851,yy30yyy301yyy30yyy3012yyy30yyy301yyy30yyy30123|TypeErrorCannot read properties of undefined (reading 'deep')0.333333333333333373.5555555555555554|TypeErrorCannot read properties of undefined (reading 'x')12.6666666666666665|TypeErrorCannot read properties of null (reading 'x')12.6666666666666665|NaN,NaN,NaN,yy30yy30yy30yyy301yy30yyy3012yy30yy30yyy301yy30yyy30123,445,5,str,-0.5706447187928668,1.1851851851851851,yy30yy30yy30yyy301yy30yyy3012yy30yy30yyy301yy30yyy30123|NaN,-0.37037037037037024,-0.0019596315892612183,24,445,5,-0.4814814814814814,-0.5706447187928668,1.1851851851851851,yy30y9y14y21|-53.75445816186557,-0.37037037037037024,-0.0019596315892612183,yy30yyy301yyy30yyy3012yyy30yyy301yyy30yyy30123,445,5,-0.4814814814814814,-0.5706447187928668,1.1851851851851851,yy30yyy301yyy30yyy3012yyy30yyy301yyy30yyy30123|TypeErrorCannot read properties of undefined (reading 'deep')0.333333333333333373.5555555555555554|TypeErrorCannot read properties of undefined (reading 'x')12.6666666666666665|TypeErrorCannot read properties of null (reading 'x')12.6666666666666665|NaN,NaN,NaN,yy30yy30yy30yyy301yy30yyy3012yy30yy30yyy301yy30yyy30123,445,5,str,-0.5706447187928668,1.1851851851851851,yy30yy30yy30yyy301yy30yyy3012yy30yy30yyy301yy30yyy30123|NaN,-0.37037037037037024,-0.0019596315892612183,24,445,5,-0.4814814814814814,-0.5706447187928668,1.1851851851851851,yy30y9y14y21|28.666666666666668,-3,1.7142857142857142,ababab3012bababab30123,445,5,-3,1,0.6666666666666666,ababab3012bababab30123|set5|set-5|set7|set-5|set10.333333333333332|set-5|set15.666666666666666|set-5|1.356652949245536,3.703703703703704,2.802273172643543,1y30y1y301y1y30y1y3012y1y30y1y301y1y30y1y30123,445,5,5,-1.2729766803840876,1.1851851851851851,1y30y1y301y1y30y1y3012y1y30y1y301y1y30y1y30123|NaN,NaN,NaN,undefinedundefinedundefinedundefinedy30undefinedy301undefinedundefinedy30undefinedy3012undefinedundefinedundefinedy30undefinedy301undefinedundefinedy30undefinedy30123,445,5,,NaN,,undefinedundefinedundefinedundefinedy30undefinedy301undefinedundefinedy30undefinedy3012undefinedundefinedundefinedy30undefinedy301undefinedundefinedy30undefinedy30123|true|true|Infinity")]
    public void Jit_Evaluate(string code, string expected)
    {
        Assert.Equal(expected, Run(code));
    }

    [Fact]
    public void Jit_HotFunctionIsCompiled()
    {
        using var engine = new JsEngine(new JsEngineOptions { CompilationThreshold = 100 });
        var realm = engine.CreateRealm();
        realm.Execute("function add(a, b) { return a + b; } function cold() { return 1; } var s = 0; for (var i = 0; i < 200; i++) s = add(s, i); cold();");
        Assert.Equal(19900, realm.Execute("s").AsNumber());
        Assert.NotNull(GetTemplate(realm, "add").JitCode);
        Assert.Null(GetTemplate(realm, "cold").JitCode);
    }

    [Fact]
    public void Jit_LoopOfASingleCallIsCompiled()
    {
        // On-stack replacement: the interpreter enters the compiled code at the start of the loop
        using var engine = new JsEngine(new JsEngineOptions { CompilationThreshold = 100 });
        var realm = engine.CreateRealm();
        Assert.Equal(49995000, realm.Execute("function f() { let s = 0; for (let i = 0; i < 10000; i++) s += i; return s; } f()").AsNumber());
        Assert.NotNull(GetTemplate(realm, "f").JitCode);
    }

    [Fact]
    public void Jit_Disabled()
    {
        using var engine = new JsEngine(new JsEngineOptions { EnableCompilation = false, CompilationThreshold = 1 });
        var realm = engine.CreateRealm();
        Assert.Equal(49995000, realm.Execute("function f() { let s = 0; for (let i = 0; i < 10000; i++) s += i; return s; } f()").AsNumber());
        Assert.Null(GetTemplate(realm, "f").JitCode);
    }

    [Fact]
    public void Jit_CompilationThresholdIsValidated()
    {
        Assert.Throws<ArgumentOutOfRangeException>("value", () => new JsEngineOptions { CompilationThreshold = 0 });
        using var engine = new JsEngine(new JsEngineOptions { CompilationThreshold = 5 });
        Assert.Equal(5, engine.Options.CompilationThreshold);
        Assert.Throws<InvalidOperationException>(() => engine.Options.CompilationThreshold = 10);
    }

    [Fact]
    public void Jit_FunctionBelowTheThresholdIsInterpreted()
    {
        using var engine = new JsEngine(new JsEngineOptions { CompilationThreshold = 50 });
        var realm = engine.CreateRealm();
        realm.Execute("function f(x) { return x + 1; } for (var i = 0; i < 40; i++) f(i);");
        Assert.Null(GetTemplate(realm, "f").JitCode);
        realm.Execute("for (var i = 0; i < 20; i++) f(i);");
        Assert.NotNull(GetTemplate(realm, "f").JitCode);
    }

    [Fact]
    public void Jit_LimitsAreCheckedInLoops()
    {
        using var engine = new JsEngine(new JsEngineOptions { CompilationThreshold = 1, MaxStatements = 100_000 });
        var realm = engine.CreateRealm();
        var exception = Assert.Throws<JsTerminationException>(() => realm.Execute("function f() { for (;;) { } } f()"));
        Assert.Equal(JsTerminationReason.StatementLimit, exception.Reason);
        exception = Assert.Throws<JsTerminationException>(() => realm.Execute("function g() { var i = 0; while (i >= 0) i++; } g()"));
        Assert.Equal(JsTerminationReason.StatementLimit, exception.Reason);
    }

    [Fact]
    public void Jit_CodeCompiledForADebuggerIsInterpreted()
    {
        var lines = new List<int>();
        using var engine = new JsEngine(new JsEngineOptions
        {
            CompilationThreshold = 1,
            Debugger = new JsBreakpointDebugger(pause =>
            {
                lines.Add(pause.Location.Line);
                return JsStepAction.Continue;
            }),
        });
        var realm = engine.CreateRealm();
        Assert.Equal(3, realm.Execute("function f() {\n  let s = 0;\n  for (let i = 0; i < 3; i++) {\n    debugger;\n    s++;\n  }\n  return s;\n}\nf()").AsNumber());
        Assert.Equal([4, 4, 4], lines);
        Assert.Null(GetTemplate(realm, "f").JitCode);
    }

    [Fact]
    public void JitCodeCache_FunctionsWithTheSameBytecodeShareTheirCode()
    {
        // The functions differ only by their constants, keys, regular expressions and nested functions: they run the same
        // compiled code, which reads them from the frame
        using var engine = new JsEngine(new JsEngineOptions { CompilationThreshold = 1 });
        var realm1 = engine.CreateRealm();
        var realm2 = engine.CreateRealm();
        Assert.Equal("1x,a,g,1", realm1.Execute("function f(o) { var r = /a/g; return [o.a + 'x', r.source, r.flags, (function () { return 1; })()].join(); } f({ a: 1 })").AsString());
        Assert.Equal("2y,bc,i,two", realm2.Execute("function f(o) { var r = /bc/i; return [o.b + 'y', r.source, r.flags, (function () { return 'two'; })()].join(); } f({ b: 2 })").AsString());
        Assert.Equal("3x,a,g,1", realm1.Execute("f({ a: 3 })").AsString());
        Assert.Equal("4y,bc,i,two", realm2.Execute("f({ b: 4 })").AsString());

        var template1 = GetTemplate(realm1, "f");
        var template2 = GetTemplate(realm2, "f");
        Assert.NotSame(template1, template2);
        Assert.Equal(new JitCodeKey(template1), new JitCodeKey(template2));

        var cache = new JitCodeCache(capacity: 4);
        var code1 = cache.GetOrCompile(template1, out _);
        Assert.NotNull(code1);
        Assert.Same(code1, cache.GetOrCompile(template2, out _));
        Assert.Equal(1, cache.Count);
    }

    [Fact]
    public void JitCodeCache_KeyIncludesEveryInputOfTheCompiler()
    {
        ExceptionHandler[] handlers = [new ExceptionHandler(Start: 0, End: 2, Target: 3, StackDepth: 0, EnvironmentRegister: -1)];
        var key = new JitCodeKey([(int)OpCode.PushInt, 1, (int)OpCode.Return], registerCount: 2, maxStack: 3, handlers, "f");
        Assert.Equal(key, new JitCodeKey([(int)OpCode.PushInt, 1, (int)OpCode.Return], registerCount: 2, maxStack: 3, [.. handlers], "f"));
        Assert.Equal(key.GetHashCode(), new JitCodeKey([(int)OpCode.PushInt, 1, (int)OpCode.Return], registerCount: 2, maxStack: 3, [.. handlers], "f").GetHashCode());

        Assert.NotEqual(key, new JitCodeKey([(int)OpCode.PushInt, 2, (int)OpCode.Return], registerCount: 2, maxStack: 3, handlers, "f"));
        Assert.NotEqual(key, new JitCodeKey([(int)OpCode.PushInt, 1, (int)OpCode.Return, (int)OpCode.Return], registerCount: 2, maxStack: 3, handlers, "f"));
        Assert.NotEqual(key, new JitCodeKey([(int)OpCode.PushInt, 1, (int)OpCode.Return], registerCount: 3, maxStack: 3, handlers, "f"));
        Assert.NotEqual(key, new JitCodeKey([(int)OpCode.PushInt, 1, (int)OpCode.Return], registerCount: 2, maxStack: 4, handlers, "f"));
        Assert.NotEqual(key, new JitCodeKey([(int)OpCode.PushInt, 1, (int)OpCode.Return], registerCount: 2, maxStack: 3, [], "f"));
        Assert.NotEqual(key, new JitCodeKey([(int)OpCode.PushInt, 1, (int)OpCode.Return], registerCount: 2, maxStack: 3, [handlers[0] with { StackDepth = 1 }], "f"));
        Assert.NotEqual(key, new JitCodeKey([(int)OpCode.PushInt, 1, (int)OpCode.Return], registerCount: 2, maxStack: 3, [handlers[0] with { Target = 2 }], "f"));
        Assert.NotEqual(key, new JitCodeKey([(int)OpCode.PushInt, 1, (int)OpCode.Return], registerCount: 2, maxStack: 3, handlers, "g"));
        Assert.NotEqual(key, new JitCodeKey([(int)OpCode.PushInt, 1, (int)OpCode.Return], registerCount: 2, maxStack: 3, handlers, "f", keepsValuesInFrame: true));
    }

    [Fact]
    public void Jit_LoopsWithCalls_MatchNodeJs()
    {
        // Loops that stay in their compiled code, and loops that often leave it (their code is replaced while they run)
        const string Code = """
            var r = [];
            class P { constructor(x) { this.x = x; } add(o) { return new P(this.x + o.x); } get g() { return this.x; } }
            function big(a) { try { if (a % 7 === 3) throw new RangeError('b' + a); return a + 1; } catch (e) { if (a % 14 === 3) throw e; return e.message.length; } }
            function builtins(n) { let s = 0, t = ''; const a = []; for (let i = 0; i < n; i++) { a.push(i); s += Math.max(i, 5) + a.length; t = String.fromCharCode(97 + i % 26) + t.slice(0, 5); } return [s, t, a.length].join('/'); }
            function exits(n) { let s = 0, last = 'none', p = new P(1); for (let i = 0; i < n; i++) { try { const b = big(i); s += b; p = p.add(new P(b)); } catch (e) { last = e.message; s -= i; continue; } finally { s += 0.5; } s += p.g; } return [s, last, p.x].join('/'); }
            function spread(n) { let s = 0; const add = (...v) => v.reduce((x, y) => x + y, 0); for (let i = 0; i < n; i++) { const [x, ...y] = [i, i + 1, i + 2]; s += add(...y, x); } return s; }
            function closures(n) { const f = []; for (let i = 0; i < n; i++) { let j = i * 2; f.push(() => i + j++); f[i](); } return f.map(g => g()).join(); }
            function recursive(d, n) { let s = d; for (let i = 0; i < n; i++) { if (d > 0) s += recursive(d - 1, n); } return s; }
            function* gen(n) { for (let i = 0; i < n; i++) { const x = yield big(i * 2); if (x) i += x; } }
            function mixed(n) { let s = 0; for (let i = 0; i < n; i++) { for (let j = 0; j < 3; j++) { s += i * j; } s = (s % 7 === 3 ? 1 : big(s % 7)) + (s | 0); } return s; }
            function fails(o, n) { let i = 0, s = 'a'; for (; i < n; i++) { s = 'v' + i; o = o.next(o); } return s; }
            function catches(n) { let s = 'x'; for (let i = 0; i < n; i++) { let k = i; try { s = fails({ next(o) { return k++ > 3 ? null : o; } }, 9); } catch (e) { s += e.constructor.name + k; } } return s; }
            function drain(n) { const o = []; const g = gen(n); try { for (let v = g.next(); !v.done; v = g.next(o.length % 3)) o.push(v.value); } catch (e) { o.push(e.message); } return o; }
            for (const n of [3, 40]) r.push(builtins(n), exits(n), spread(n), closures(Math.min(n, 8)), recursive(3, 3), drain(n).join(), mixed(n), catches(n));
            r.join(' ')
            """;
        const string Expected = "21/cba/3 20.5/none/7 18 1,4,7 18 1,5 17 xTypeError5TypeError5TypeError5 1615/nmlkji/40 10081/b31/701 2460 1,4,7,10,13,16,19,22 18 1,5,3,13,17,23,3,29,35,37,41,47,49,3,59,61,65,71,73,77 2473 xTypeError5TypeError5TypeError5TypeError5TypeError5TypeError6TypeError7TypeError8TypeError9TypeError10TypeError11TypeError12TypeError13TypeError14TypeError15TypeError16TypeError17TypeError18TypeError19TypeError20TypeError21TypeError22TypeError23TypeError24TypeError25TypeError26TypeError27TypeError28TypeError29TypeError30TypeError31TypeError32TypeError33TypeError34TypeError35TypeError36TypeError37TypeError38TypeError39TypeError40";
        Assert.Equal(Expected, Run(Code));
        foreach (var threshold in (int[])[2, 5, 20])
        {
            Assert.Equal(Expected, RunCore(Code, new JsEngineOptions { CompilationThreshold = threshold }));
        }
    }

    [Theory]
    [InlineData("leaves", "x => { try { return x + 1; } catch { return 0; } }", true)]
    [InlineData("stays", "x => x + 1", false)]
    public void Jit_LoopWithCalls_IsReplacedWhenItOftenLeavesItsCode(string name, string callee, bool isReplaced)
    {
        // The compiled code does not call a function with a handler: the interpreter does
        using var engine = new JsEngine(new JsEngineOptions { CompilationThreshold = 1 });
        var realm = engine.CreateRealm();
        realm.Execute($"var callee = {callee}; for (let i = 0; i < 5; i++) callee(i); function {name}(n) {{ let s = 0; for (let i = 0; i < n; i++) s = callee(s); return s; }}");
        Assert.Equal(1, realm.Execute($"{name}(1)").AsNumber());
        var code = GetTemplate(realm, name).JitCode;
        Assert.NotNull(code);

        Assert.Equal(1000, realm.Execute($"{name}(1000)").AsNumber());
        var newCode = GetTemplate(realm, name).JitCode;
        Assert.NotNull(newCode);
        Assert.Equal(isReplaced, !ReferenceEquals(code, newCode));

        // Once
        Assert.Equal(1000, realm.Execute($"{name}(1000)").AsNumber());
        Assert.Same(newCode, GetTemplate(realm, name).JitCode);
    }

    [Fact]
    public void JitCodeCache_FunctionsWithDifferentNamesDoNotShareTheirCode()
    {
        using var engine = new JsEngine(new JsEngineOptions { CompilationThreshold = 1 });
        var realm = engine.CreateRealm();
        Assert.Equal(3, realm.Execute("function f(a) { return a + 1; } function g(a) { return a + 1; } f(1) + g(0)").AsNumber());

        var cache = new JitCodeCache(capacity: 4);
        Assert.NotSame(cache.GetOrCompile(GetTemplate(realm, "f"), out _), cache.GetOrCompile(GetTemplate(realm, "g"), out _));
        Assert.Equal(2, cache.Count);
    }

    [Fact]
    public void JitCodeCache_EvictsTheLeastRecentlyUsedCode()
    {
        using var engine = new JsEngine(new JsEngineOptions { CompilationThreshold = 1 });
        var realm1 = engine.CreateRealm();
        var realm2 = engine.CreateRealm();
        const string Code = "function a(x) { return x + 1; } function b(x) { return x * 2; } function c(x) { return x - 3; } a(1) + b(2) + c(3)";
        Assert.Equal(6, realm1.Execute(Code).AsNumber());
        Assert.Equal(6, realm2.Execute(Code).AsNumber());

        var cache = new JitCodeCache(capacity: 2);
        var a = cache.GetOrCompile(GetTemplate(realm1, "a"), out _);
        var b = cache.GetOrCompile(GetTemplate(realm1, "b"), out _);
        Assert.Same(a, cache.GetOrCompile(GetTemplate(realm2, "a"), out _));

        // b is the least recently used entry: c evicts it
        var c = cache.GetOrCompile(GetTemplate(realm1, "c"), out _);
        Assert.Equal(2, cache.Count);
        Assert.Same(a, cache.GetOrCompile(GetTemplate(realm2, "a"), out _));
        Assert.Same(c, cache.GetOrCompile(GetTemplate(realm2, "c"), out _));

        var b2 = cache.GetOrCompile(GetTemplate(realm2, "b"), out _);
        Assert.NotNull(b2);
        Assert.NotSame(b, b2);
        Assert.Equal(2, cache.Count);

        // a was evicted by b
        Assert.NotSame(a, cache.GetOrCompile(GetTemplate(realm1, "a"), out _));
    }

    [Fact]
    public void JitCodeCache_CapacityIsValidated()
    {
        Assert.Throws<ArgumentOutOfRangeException>("capacity", () => new JitCodeCache(capacity: 0));
    }

    [Fact]
    public void JitCompiler_BytecodeCompiledForADebuggerIsNotCompiled()
    {
        Assert.NotNull(JitCompiler.Compile(new JitCodeKey([(int)OpCode.PushUndefined, (int)OpCode.Return], registerCount: 1, maxStack: 1, [], "f"), out _));
        Assert.Null(JitCompiler.Compile(new JitCodeKey([(int)OpCode.DebugStatement, (int)OpCode.PushUndefined, (int)OpCode.Return], registerCount: 1, maxStack: 1, [], "f"), out _));
    }

    [Fact]
    public void JitCodeCache_EvalOfSameShapedCode()
    {
        // Each eval compiles a new script with the same bytecode and other constants: the compiled code of the previous
        // scripts runs it with its own constants
        var expected = string.Join(',', Enumerable.Range(0, 60).Select(i => $"{(char)('a' + (i % 26))}:{(i * 2) + 3}:{(i % 2 == 0 ? "even" : "odd")}"));
        Assert.Equal(expected, Run("""
            var r = [];
            for (var i = 0; i < 60; i++) {
              var source = eval("/" + String.fromCharCode(97 + (i % 26)) + "/g").source;
              var value = eval("var x = " + i + "; for (var j = 0; j < 3; j++) x += j; x + " + i);
              var parity = eval("(function () { return " + (i % 2 === 0 ? "'even'" : "'odd'") + "; })()");
              r.push(source + ":" + value + ":" + parity);
            }
            r.join()
            """));
    }

    [Fact]
    public void JitCodeCache_EachEvalRunsCompiledCode()
    {
        // The functions differ only by a string constant: the engine gives them the code of JitCodeCache.Shared. The cache
        // is shared with the tests that run in parallel, which can evict the entry between two evals: most functions share
        // their code, not necessarily all of them.
        using var engine = new JsEngine(new JsEngineOptions { CompilationThreshold = 1 });
        var realm = engine.CreateRealm();
        var expected = string.Join(',', Enumerable.Range(0, 50).Select(i => $"{i}:{i}"));
        Assert.Equal(expected, realm.Execute("var fs = []; var r = []; for (var i = 0; i < 50; i++) { fs.push(eval('(function f(y) { return y + \":' + i + '\"; })')); r.push(fs[i](i)); } r.join()").AsString());

        var templates = new List<FunctionTemplate>();
        for (var i = 0; i < 50; i++)
        {
            var function = realm.Execute($"fs[{i}]");
            using var scope = engine.Enter();
            templates.Add(((JsClosure)function.Cell!).Template);
        }

        Assert.HasCount(50, templates.Distinct());
        Assert.All(templates, template => Assert.NotNull(template.JitCode));
        Assert.HasCountLessThan(templates.Count / 2, templates.Select(template => template.JitCode).Distinct(), "The functions with the same bytecode do not share their compiled code");
    }

    [Fact]
    public async Task JitCodeCache_ConcurrentEngines()
    {
        // The engines of several threads compile the same bytecode with other constants at the same time
        var tasks = Enumerable.Range(0, 8).Select(thread => Task.Run(() =>
        {
            using var engine = new JsEngine(new JsEngineOptions { CompilationThreshold = 1 });
            var realm = engine.CreateRealm();
            var result = realm.Execute($$"""
                var total = 0;
                for (var i = 0; i < 200; i++) {
                  total += eval("var x = " + i + "; function f(y) { return y * {{thread + 1}}; } f(x)");
                }
                total
                """);
            return result.AsNumber();
        })).ToArray();

        var results = await Task.WhenAll(tasks);
        for (var thread = 0; thread < results.Length; thread++)
        {
            Assert.Equal(199 * 200 / 2 * (thread + 1), results[thread]);
        }
    }

    [Fact]
    public void JitCodeCache_CodeCompiledForADebuggerIsNotShared()
    {
        // The engine without a debugger compiles the function; the same source text compiled for a debugger has other
        // bytecode (the statements are instrumented), which stays interpreted
        const string Code = "function f(n) {\n  let s = 0;\n  for (let i = 0; i < n; i++) {\n    s += i;\n  }\n  return s;\n}\nf(4)";
        using var engine = new JsEngine(new JsEngineOptions { CompilationThreshold = 1 });
        var realm = engine.CreateRealm();
        Assert.Equal(6, realm.Execute(Code).AsNumber());
        Assert.NotNull(GetTemplate(realm, "f").JitCode);

        var lines = new List<int>();
        var debugger = new JsBreakpointDebugger(pause =>
        {
            lines.Add(pause.Location.Line);
            return JsStepAction.Continue;
        });
        debugger.AddBreakpoint(url: null, line: 4);
        using var debuggedEngine = new JsEngine(new JsEngineOptions { CompilationThreshold = 1, Debugger = debugger });
        var debuggedRealm = debuggedEngine.CreateRealm();
        Assert.Equal(6, debuggedRealm.Execute(Code).AsNumber());
        Assert.Equal([4, 4, 4, 4], lines);
        Assert.Null(GetTemplate(debuggedRealm, "f").JitCode);
    }

    private static FunctionTemplate GetTemplate(JsRealm realm, string name)
    {
        using var scope = realm.Engine.Enter();
        return ((JsClosure)realm.GlobalObject.GetProperty(name).Cell!).Template;
    }

    [Fact]
    public void InlineCaches_GlobalLexicalDeclarationShadowsAGlobalProperty()
    {
        using var engine = new JsEngine();
        var realm = engine.CreateRealm();
        realm.Execute("x = 1; function f() { return x; } f(); f();");
        realm.Execute("let x = 2;");
        Assert.Equal(2, realm.Execute("f()").AsNumber());
    }

    [Fact]
    public void InlineCaches_TransitionsAreNotSharedByEngines()
    {
        // The objects of an engine get the shapes of their engine (the shapes are not thread-safe), even when the cached
        // transition of the compiled code starts from a static empty shape
        var script = JsPreparedScript.Parse("function make() { var o = {}; o.a = 1; return { b: 2 }; } make(); var o1 = {}; o1.a = 1; [o1, make()]");
        using var engine1 = new JsEngine();
        using var engine2 = new JsEngine();
        var result1 = engine1.CreateRealm().Execute(script);
        var result2 = engine2.CreateRealm().Execute(script);
        using (engine1.Enter())
        {
            using (engine2.Enter())
            {
                var array1 = result1.AsObject();
                var array2 = result2.AsObject();
                for (var i = 0u; i < 2; i++)
                {
                    var map1 = array1.Get(new PropertyKey(i)).AsObject().Map;
                    var map2 = array2.Get(new PropertyKey(i)).AsObject().Map;
                    Assert.NotSame(map1, map2);
                }
            }
        }
    }

    [Fact]
    public void InlineCaches_PreparedScriptSharedByEngines()
    {
        // The caches are in the compiled code: an entry of one engine must not apply to the objects of another one
        var script = JsPreparedScript.Parse("function get(o) { return o.x; } var a = { x: 1 }; var b = Object.create({ x: 2 }); get(a) + get(a) + get(b) + get(b)");
        using var engine1 = new JsEngine();
        using var engine2 = new JsEngine();
        var realm1 = engine1.CreateRealm();
        var realm2 = engine2.CreateRealm();
        Assert.Equal(6, realm1.Execute(script).AsNumber());
        Assert.Equal(6, realm2.Execute(script).AsNumber());
        Assert.Equal(6, realm1.Execute(script).AsNumber());
    }

    [Fact]
    public void InlineCaches_MegamorphicSiteSharedByEngines()
    {
        // A megamorphic site uses the cache of the engine that runs it
        var script = JsPreparedScript.Parse("function get(o) { return o.x; } var s = 0; for (var i = 0; i < 40; i++) { var o = Object.create(proto); o['k' + (i % 20)] = i; s += get(o); } s");
        using var engine1 = new JsEngine();
        using var engine2 = new JsEngine();
        var realm1 = engine1.CreateRealm();
        var realm2 = engine2.CreateRealm();
        realm1.Execute("var proto = { x: 1 };");
        realm2.Execute("var proto = { x: 2 };");
        Assert.Equal(40, realm1.Execute(script).AsNumber());
        Assert.Equal(80, realm2.Execute(script).AsNumber());
        realm1.Execute("proto.x = 3;");
        Assert.Equal(120, realm1.Execute(script).AsNumber());
        Assert.Equal(80, realm2.Execute(script).AsNumber());
    }

    [Fact]
    public void InlineCaches_PreparedScriptDoesNotKeepEngineAlive()
    {
        var script = JsPreparedScript.Parse("""
            function get(o) { return o.x + o.y; }
            class Point { constructor(x) { this.x = x; } get y() { return 1; } }
            var s = 0;
            for (var i = 0; i < 20; i++) { s += get(new Point(i)) + get({ x: i, y: 2 }); }
            s
            """);
        var engine = RunAndForget(script);
        for (var i = 0; i < 10 && engine.IsAlive; i++)
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
        }

        Assert.False(engine.IsAlive);
        GC.KeepAlive(script);

        [MethodImpl(MethodImplOptions.NoInlining)]
        static WeakReference RunAndForget(JsPreparedScript script)
        {
            using var engine = new JsEngine();
            Assert.Equal(440, engine.CreateRealm().Execute(script).AsNumber());
            return new WeakReference(engine);
        }
    }

    [Fact]
    public void InlineCaches_PreparedScriptCachesBelongToEachEngine()
    {
        var script = JsPreparedScript.Parse("function get(o) { return o.x; } var s = 0; for (var i = 0; i < 10; i++) { s += get({ x: i }); } s");
        using var engine1 = new JsEngine();
        using var engine2 = new JsEngine();
        var realm1 = engine1.CreateRealm();
        var realm2 = engine2.CreateRealm();
        Assert.Equal(45, realm1.Execute(script).AsNumber());
        Assert.Equal(45, realm2.Execute(script).AsNumber());

        // The template keeps no entry: each engine has its own caches
        Assert.All(script.Template.Caches, entry => Assert.Null(entry));
        Assert.NotSame(engine1.GetInlineCaches(script.Template), engine2.GetInlineCaches(script.Template));
        Assert.Contains(engine1.GetInlineCaches(script.Template), entry => entry is not null);
    }

    [Theory]
    [InlineData("o.m")]
    [InlineData("(i & 1 ? o : o2).m")]
    [InlineData("o.missing")]
    [InlineData("o.accessor")]
    [InlineData("o.accessor = i")]
    [InlineData("o['m']")]
    [InlineData("'abc'.ownMethod")]
    [InlineData("dictionary.m")]
    public void InlineCaches_AChangeOfAPrototypeDoesNotDisableTheSite(string access)
    {
        var script = JsPreparedScript.Parse($$"""
            var o = globalThis.o ??= (() => {
              class C { get accessor() { return 1; } set accessor(value) { } }
              C.prototype.m = 1;
              String.prototype.ownMethod = 1;
              globalThis.o2 = Object.assign(new C(), { other: 1 });
              globalThis.dictionary = Object.assign(Object.create(C.prototype), { a: 1 });
              delete dictionary.a;
              var changes = 0;
              globalThis.change = () => { C.prototype['x' + changes] = 1; String.prototype['x' + changes++] = 1; };
              return new C();
            })();
            for (var i = 0; i < 1000; i++) {
              if (i % period === 0) change();
              {{access}};
            }
            """);
        foreach (var options in (JsEngineOptions[])[new() { EnableCompilation = false }, new() { CompilationThreshold = 1 }])
        {
            using var engine = new JsEngine(options);
            var realm = engine.CreateRealm();

            // The prototype gets 100 properties, while the site always sees the same objects
            for (var i = 0; i < 10; i++)
            {
                Execute(period: 100);
            }

            Assert.Equal(0, CountSuspendedSites());

            // The prototype changes before each access: the site does not fill its cache each time
            Execute(period: 1);
            Assert.True(CountSuspendedSites() > 0);

            // The cache is used again once the prototype is stable
            Execute(period: 10000);
            Assert.Equal(0, CountSuspendedSites());

            void Execute(int period)
            {
                realm.Execute($"var period = {period}");
                realm.Execute(script);
            }

            int CountSuspendedSites() => engine.GetInlineCaches(script.Template).Count(entry => entry is { Kind: PropertyCacheKind.Megamorphic });
        }
    }

    [Fact]
    public void InlineCaches_ASiteThatKeepsSeeingNewReceiversIsMegamorphic()
    {
        var script = JsPreparedScript.Parse("for (var i = 0; i < 200; i++) { objects[i % objects.length].x; }");
        using var engine = new JsEngine();
        var realm = engine.CreateRealm();
        realm.Execute("var prototype = { x: 1 }; var objects = Array.from({ length: 20 }, (_, i) => { var o = Object.create(prototype); o['p' + i] = 1; return o; });");
        realm.Execute(script);
        realm.Execute("objects.length = 1;");
        realm.Execute(script);
        Assert.Contains(engine.GetInlineCaches(script.Template), entry => entry is { Kind: PropertyCacheKind.Megamorphic, IsSuspended: false });
    }

    [Fact]
    public void InlineCaches_InvalidationIsScopedToTheEngine()
    {
        using var engine1 = new JsEngine();
        using var engine2 = new JsEngine();
        var realm1 = engine1.CreateRealm();
        var realm2 = engine2.CreateRealm();
        realm1.Execute("var proto = { x: 1 }; function get(o) { return o.x; } var o = Object.create(proto); get(o) + get(o)");
        realm2.Execute("var proto = { x: 1 }; function get(o) { return o.x; } var o = Object.create(proto); get(o) + get(o)");
        var epoch1 = engine1.InlineCacheEpoch;
        var epoch2 = engine2.InlineCacheEpoch;

        realm2.Execute("delete proto.x; proto.x = 5;");
        Assert.Equal(epoch1, engine1.InlineCacheEpoch);
        Assert.NotEqual(epoch2, engine2.InlineCacheEpoch);
        Assert.Equal(1, realm1.Execute("get(o)").AsNumber());
        Assert.Equal(5, realm2.Execute("get(o)").AsNumber());

        realm1.Execute("Object.setPrototypeOf(proto, { y: 3 }); proto.x = 2;");
        Assert.Equal(2, realm1.Execute("get(o)").AsNumber());
        Assert.Equal(3, realm1.Execute("o.y").AsNumber());
    }

    [Fact]
    public void InlineCaches_ChangeWithoutCurrentEngineInvalidatesOnEnter()
    {
        using var engine = new JsEngine();
        var realm = engine.CreateRealm();
        realm.Execute("var proto = { x: 1 }; function get(o) { return o.x; } var o = Object.create(proto); get(o) + get(o)");
        JsObject proto;
        using (engine.Enter())
        {
            proto = realm.GlobalObject.Get(new PropertyKey("proto")).AsObject();
        }

        // A change made while no engine is current is seen when the engine is entered again
        proto.Delete(new PropertyKey("x"));
        Assert.Equal("undefined", realm.Execute("typeof get(o)").AsString());
    }

    // The nested functions are compiled on their first call, in the scopes that enclose them
    [Theory]
    [InlineData("function outer(a) { let b = 2; const c = 3; var d = 4; function inner() { return a + b + c + d; } return inner(); } outer(1)", "10")]
    [InlineData("function f() { let x = 1; function g() { x++; } g(); g(); return x; } f()", "3")]
    [InlineData("function a() { var x = 1; return function b() { var y = 2; return function c() { return x + y; }; }; } a()()()", "3")]
    [InlineData("function F() { const g = () => this.v + arguments.length + (new.target === F); this.v = 1; this.r = g(); } new F(1, 2).r", "4")]
    [InlineData("function f() { return () => () => this.x; } f.call({ x: 7 })()()", "7")]
    [InlineData("class A { m() { return 1; } } class B extends A { m() { return (() => super.m() + 1)(); } } new B().m()", "2")]
    [InlineData("class A { constructor() { this.a = 1; } } class B extends A { constructor() { const f = () => super(); f(); } } new B().a", "1")]
    [InlineData("class A { x = () => this.y; y = 5; } new A().x()", "5")]
    [InlineData("class C { #x = 1; static has(o) { return #x in o; } get() { return this.#x; } } [C.has(new C()), new C().get()].join()", "true,1")]
    [InlineData("var f = function g() { g = 1; return typeof g; }; f()", "function")]
    [InlineData("var f = function g() { 'use strict'; try { g = 1; } catch (e) { return e.constructor.name; } }; f()", "TypeError")]
    [InlineData("function f() { function g() { return x; } try { g(); } catch (e) { return e.constructor.name; } let x; } f()", "ReferenceError")]
    [InlineData("function f() { const x = 1; return () => { try { x = 2; } catch (e) { return e.constructor.name; } }; } f()()", "TypeError")]
    [InlineData("function f() { var x = 5; return function () { return eval('x'); }(); } f()", "5")]
    [InlineData("function f() { eval('var y = 2'); return function () { return y; }(); } f()", "2")]
    [InlineData("function g() { return (() => eval('arguments[0]'))(); } g(1)", "1")]
    [InlineData("function g() { return (() => () => eval('arguments.length + arguments[1]'))()(); } g(1, 2)", "4")]
    [InlineData("function g(a) { return (() => eval('arguments[0] = 5; a'))(); } g(1)", "5")]
    [InlineData("function g(a) { 'use strict'; return (() => eval('arguments[0] = 5; a'))(); } g(1)", "1")]
    [InlineData("var o = { m() { return (() => eval('arguments[0]'))(); } }; o.m('method')", "method")]
    [InlineData("class C { m() { return (() => eval('arguments[0]'))(); } } new C().m('class')", "class")]
    [InlineData("function g(a, b = () => eval('arguments[0]')) { return b(); } g(7)", "7")]
    [InlineData("function g(a, b = (() => eval('arguments.length'))()) { return b; } g(7)", "1")]
    [InlineData("function g() { var r = []; for (let i = 0; i < 2; i++) r.push((() => eval('arguments[i]'))()); return r.join(); } g('x', 'y')", "x,y")]
    [InlineData("class C { x = () => eval('arguments'); } try { new C().x(); } catch (e) { e.constructor.name }", "SyntaxError")]
    [InlineData("var r = (() => eval('typeof arguments'))(); r", "undefined")]
    [InlineData("function f() { var o = { x: 1 }; with (o) { return (() => x)(); } } f()", "1")]
    [InlineData("function f(a, g = () => a) { var a = 2; return g(); } f(1)", "1")]
    [InlineData("function f(a) { var g = () => arguments[0]; a = 3; return g(); } f(1)", "3")]
    [InlineData("function f(a) { 'use strict'; var g = () => arguments[0]; a = 3; return g(); } f(1)", "1")]
    [InlineData("var o = { get x() { return () => this.y; }, y: 4, m(a = 1) { return a; } }; o.x() + o.m()", "5")]
    [InlineData("var r; async function f() { r = await (async () => 1)(); } f(); var s = (async () => 2)(); typeof s.then", "function")]
    [InlineData("var r; async function f() { r = (() => 1)(); await 0; } f(); r", "1")]
    [InlineData("function* g(a) { yield a; yield* (function* () { yield a + 1; })(); } [...g(1)].join()", "1,2")]
    [InlineData("for (var f = () => 'arrow' in {}); f()", "arrow")]
    [InlineData("function f() { <!-- an HTML-like comment\n return 1; } f()", "1")]
    [InlineData("var yield = 1; function f() { return yield; } function* gen() { yield 2; } f() + gen().next().value", "3")]
    [InlineData("function* yield() { yield 1; } yield().next().value", "1")]
    [InlineData("function f() { 'use strict'; return function () { return this; }(); } String(f())", "undefined")]
    [InlineData("function f(x) { return { [x]: function () { }, x: () => { } }; } var o = f('k'); o.k.name + o.x.name", "kx")]
    [InlineData("function f() { return function g ( a ) { /* c */ }; } f().toString()", "function g ( a ) { /* c */ }")]
    [InlineData("var o = { async *m() { } }; o.m.toString()", "async *m() { }")]
    [InlineData("function f() { return class { static m() { return 1; } }; } f().m.toString() + f().m()", "m() { return 1; }1")]
    // The scopes of the lazily compiled functions: the names they declare hide the bindings of the enclosing code
    [InlineData("function f() { let i = 10; var g = () => { let i = 1; return i; }; return g() + i; } f()", "11")]
    [InlineData("function f() { var x = 'outer'; return function () { var r = typeof x; { let x = 1; } return r; }(); } f()", "string")]
    [InlineData("function f(a) { return function (b = a) { var a = 2; return b; }(); } f(1)", "1")]
    [InlineData("function f() { var e = 'outer'; return function () { try { throw 1; } catch (e) { } return e; }(); } f()", "outer")]
    [InlineData("function f() { let x = [1]; return function () { try { for (let x of x) { } } catch (e) { return e.constructor.name; } }(); } f()", "ReferenceError")]
    [InlineData("function f() { var C = 1; return class C { m() { return typeof C; } }; } new (f())().m()", "function")]
    [InlineData("function f() { var v = 'outer'; return class { static { var v = 1; } static m() { return v; } }; } f().m()", "outer")]
    [InlineData("function f() { let k = 'outer'; return function () { switch (1) { case 1: let k = 'inner'; return k; } }() + k; } f()", "innerouter")]
    [InlineData("function f() { var g = 'outer'; return function () { return (function g() { return typeof g; })() + typeof g; }(); } f()", "functionstring")]
    [InlineData("function f() { var h = 'outer'; return function () { { function h() { } } return typeof h; }(); } f()", "function")]
    [InlineData("function f(a) { return () => function () { return arguments.length; }; } f(1)()(1, 2, 3)", "3")]
    [InlineData("function f() { return () => arguments.length; } f(1, 2)()", "2")]
    // The bindings of the enclosing scopes are looked up by name (indexed when there are many of them), the last declared one wins
    [InlineData("function f(p0, p1) { var a = 1, b = 2, c = 3, d = 4, e = 5, g = 6, h = 7, i = 8, j = 9, k = 10; return () => [a, k, p1, this.v].join(); } f.call({ v: 't' }, 0, 'p')()", "1,10,p,t")]
    [InlineData("function f(a, a) { return function () { return a; }; } f(1, 2)()", "2")]
    [InlineData("function f(a, b, c, d, e, g, h, i, j, a) { return () => a; } f(1, 2, 3, 4, 5, 6, 7, 8, 9, 10)()", "10")]
    [InlineData("function f() { var a = 1, b = 2, c = 3, d = 4, e = 5, g = 6, h = 7, i = 8, j = 9; return function () { var x = 10; return () => a + j + x + typeof b; }; } f()()()", "20number")]
    public void Evaluate_LazyCompilation(string code, string expected)
    {
        Assert.Equal(expected, Run(code));
    }

    // Decorators (https://github.com/tc39/proposal-decorators) and decorator metadata
    [Theory]
    [InlineData("var log = []; function d(n) { log.push('eval ' + n); return (v, c) => { log.push(c.kind + ' ' + n); }; } function k(n) { log.push('key ' + n); return n; } @d('c') class C { @d('m') [k('m')]() {} @d('f') [k('f')] = 1; @d('sf') static [k('sf')] = 2; @d('sm') static [k('sm')]() {} @d('a') accessor [k('a')] = 3; } log.join()", "eval c,eval m,key m,eval f,key f,eval sf,key sf,eval sm,key sm,eval a,key a,method sm,method m,accessor a,field sf,field f,class c")]
    [InlineData("var r = []; function d(v, c) { r.push([c.kind, String(c.name), c.static, c.private, Object.keys(c).join(' '), Object.keys(c.access || {}).join(' ')].join(':')); } @d class C { @d m() {} @d static #p() {} @d get g() { return 1; } @d set s(v) {} @d f; @d accessor a; } r.join('|')", "method:#p:true:true:kind access static private name addInitializer metadata:get has|method:m:false:false:kind access static private name addInitializer metadata:get has|getter:g:false:false:kind access static private name addInitializer metadata:get has|setter:s:false:false:kind access static private name addInitializer metadata:set has|accessor:a:false:false:kind access static private name addInitializer metadata:get set has|field:f:false:false:kind access static private name addInitializer metadata:get set has|class:C:::kind name addInitializer metadata:")]
    [InlineData("function twice(v, c) { return function () { return v.call(this) * 2; }; } function plus(v, c) { return function () { return v.call(this) + 1; }; } class C { @twice @plus m() { return 1; } @twice static s() { return 5; } } [new C().m(), C.s(), C.prototype.m.name].join()", "4,10,")]
    [InlineData("var log = []; function f(t) { return () => function (x) { log.push(t + ' got ' + x); return x + t; }; } class C { @f('A') @f('B') x = 'x'; @f('S') static s = 's'; } [new C().x, C.s, log.join()].join('|')", "xAB|sS|S got s,A got x,B got xA")]
    [InlineData("var log = []; function t(v, c) { return { get() { log.push('get'); return v.get.call(this); }, set(x) { log.push('set ' + x); v.set.call(this, x); }, init(x) { log.push('init ' + x); return x + 1; } }; } class C { @t accessor a = 1; } var c = new C(); var r = c.a; c.a = 5; [r, c.a, log.join()].join('|')", "2|5|init 1,get,set 5,get")]
    [InlineData("var log = []; function d(n) { return (v, c) => { c.addInitializer(function () { log.push(n + ' ' + typeof this); }); }; } @d('class') class C { static { log.push('block'); } @d('sf') static sf = (log.push('sf value'), 1); @d('sm') static sm() {} @d('m') m() {} @d('f') f = (log.push('f value'), 2); constructor() { log.push('ctor'); } } log.push('new'); new C(); log.join()", "sm function,block,sf value,sf function,class function,new,m object,f value,f object,ctor")]
    [InlineData("var Original; function replace(v, c) { Original = v; return class extends v { static tag = 'replaced'; }; } @replace class C { static self = this; static fn() { return C; } } [C.tag, C === Original, C.self === C, C.fn() === C, Object.hasOwn(C, 'self'), Object.getPrototypeOf(C) === Original].join()", "replaced,false,true,true,true,true")]
    [InlineData("function meta(k, v) { return (_, c) => { c.metadata[k] = v; }; } @meta('a', 'x') class C { @meta('b', 'y') m() {} } class D extends C { @meta('b', 'z') m() {} } var d = Object.getOwnPropertyDescriptor(C, Symbol.metadata); [C[Symbol.metadata].a, C[Symbol.metadata].b, D[Symbol.metadata].a, D[Symbol.metadata].b, Object.getPrototypeOf(C[Symbol.metadata]), d.writable, d.enumerable, d.configurable, (class { })[Symbol.metadata]].join()", "x,y,x,z,,true,false,true,")]
    [InlineData("var log = []; var o = { dec(v, c) { log.push(this === o); }, make() { return function (v, c) { 'use strict'; log.push(this === undefined); }; } }; @o.dec @(o.dec) @o.make() @((0, o.dec)) class C {} log.join()", "false,true,true,true")]
    [InlineData("var r = []; function t(f) { try { f(); r.push('ok'); } catch (e) { r.push(e.constructor.name); } } t(() => { class C { @(() => 1) m() {} } }); t(() => { class C { @(() => ({})) f; } }); t(() => { class C { @(() => 1) accessor a; } }); t(() => { class C { @(() => ({ get: 1 })) accessor a; } }); t(() => { @(() => null) class C {} }); t(() => { class C { @(1) m() {} } }); t(() => { var add; class C { @((v, c) => { add = c.addInitializer; }) m() {} } add(() => {}); }); t(() => { class C { @((v, c) => { c.addInitializer(1); }) m() {} } }); t(() => { class C { @(() => () => {}) accessor a; } }); r.join()", "TypeError,TypeError,TypeError,TypeError,TypeError,TypeError,TypeError,TypeError,ok")]
    [InlineData("var a = {}; function d(v, c) { a[c.name] = c.access; } class C { @d #m() { return 1; } @d #f = 2; @d accessor #x = 3; @d g = 4; } var c = new C(); a['#f'].set(c, 5); a['#x'].set(c, 6); a.g.set(c, 7); [typeof a['#m'].get(c), a['#f'].get(c), a['#x'].get(c), a.g.get(c), a['#m'].has(c), a['#m'].has({}), a.g.has({ g: 1 })].join()", "function,5,6,7,true,false,true")]
    [InlineData("var a; function d(v, c) { a = c.access; } class C { @d m() {} } var r = []; for (var f of [() => a.get(1), () => a.has(null), () => a.get({})]) { try { r.push(String(f())); } catch (e) { r.push(e.constructor.name); } } r.join()", "TypeError,TypeError,undefined")]
    [InlineData("function wrap(v, c) { return function (...args) { return 'w(' + v.apply(this, args) + ')'; }; } class C { #v = 1; @wrap #m() { return 'm'; } @wrap get #x() { return this.#v; } set #x(v) { this.#v = v; } @wrap static #s() { return 's'; } @wrap static get #t() { return 't'; } run() { this.#x = 2; return [this.#m(), this.#x, C.#s(), C.#t].join(); } } new C().run()", "w(m),w(2),w(s),w(t)")]
    [InlineData("function wrap(v, c) { return function (...args) { return v.apply(this, args); }; } class C { #v = 1; @wrap get x() { return this.#v; } set x(v) { this.#v = v; } } var c = new C(); c.x = 3; var d = Object.getOwnPropertyDescriptor(C.prototype, 'x'); [c.x, typeof d.get, typeof d.set, d.enumerable].join()", "3,function,function,false")]
    [InlineData("function d() {} class C { a() {} @d b() {} accessor c; @d static e() {} static g() {} @d h() {} } Object.getOwnPropertyNames(C.prototype).join() + '|' + Object.getOwnPropertyNames(C).join()", "constructor,a,b,c,h|length,name,prototype,e,g")]
    [InlineData("var names = []; function d(v, c) { names.push(c.name); } var X = @d class {}; var o = { Y: @d class {} }; (@d class {}); @d class Z {} names.join()", "X,Y,,Z")]
    [InlineData("function d() {} var C = @d class X { @d m() {} }; C.toString()", "@d class X { @d m() {} }")]
    [InlineData("var log = []; function d(t) { return (v, c) => { c.addInitializer(function () { log.push(t + ' ' + Object.hasOwn(this, 'f') + ' ' + this.check()); }); }; } class B { constructor() { log.push('base'); } } class C extends B { f = 1; #p() {} check() { return #p in this; } @d('m') m() {} } new C(); log.join()", "base,m false true")]
    [InlineData("var proto; @((v, c) => { proto = Object.getPrototypeOf(c.metadata); }) class C extends null {} String(proto)", "null")]
    [InlineData("var g; function* gen() { function d(v, c) { g = c.name; } class C { @d [yield 1]() {} } return C; } var it = gen(); it.next(); var C = it.next('k').value; [g, typeof C.prototype.k].join()", "k,function")]
    [InlineData("var w = { dec(v, c) { this.seen = true; } }; with (w) { (@dec class {}); } w.seen", "true")]
    [InlineData("var inner; try { @((v) => { inner = v; }) class T { static m() { return T; } } } catch (e) { } typeof inner.m()", "function")]
    [InlineData("var r = []; class C { @((v, c) => { try { C; } catch (e) { r.push(e.constructor.name); } c.addInitializer(function () { r.push(C === this); }); }) static m() {} } r.join()", "ReferenceError,true")]
    [InlineData("var d = Object.getOwnPropertyDescriptor(Symbol, 'metadata'); [typeof Symbol.metadata, Symbol.metadata.description, d.writable, d.configurable].join()", "symbol,Symbol.metadata,false,false")]
    [InlineData("var r = []; function d(v, c) { r.push(c.kind + ':' + c.name); } function* g() { yield @d class {}; var x = yield @d @((v) => v) class A { @d m() {} }; r.push(typeof x); yield, @d class {}; yield\n@d class B {} } var i = g(); r.push(typeof i.next().value, i.next().value.name, i.next(1).value, i.next().value, i.next().done); r.join()", "class:,method:m,class:A,number,class:,class:B,function,A,,,true")]
    public void Evaluate_Decorators(string code, string expected)
    {
        Assert.Equal(expected, Run(code));
    }

    // Auto-accessors: a getter and a setter on the prototype (or the class) for a private storage
    [Theory]
    [InlineData("class C { accessor x = 1; static accessor s = 2; accessor #p = 3; get p() { return this.#p; } set p(v) { this.#p = v; } } var c = new C(); c.x = 5; c.p = 6; [c.x, C.s, c.p, Object.hasOwn(c, 'x'), Object.keys(c).length].join()", "5,2,6,false,0")]
    [InlineData("class C { accessor x; } var d = Object.getOwnPropertyDescriptor(C.prototype, 'x'); [d.get.name, d.set.name, d.get.length, d.set.length, d.enumerable, d.configurable].join()", "get x,set x,0,1,false,true")]
    [InlineData("var k = 'dyn'; var s = Symbol('sym'); class C { accessor [k] = () => 1; accessor [s]; accessor #h = function () {}; h() { return this.#h.name; } } var c = new C(); [c.dyn.name, Object.getOwnPropertyDescriptor(C.prototype, s).get.name, c.h()].join()", "dyn,get [sym],#h")]
    [InlineData("class C { static accessor x = 1; } class D extends C { } var r; try { D.x; } catch (e) { r = e.constructor.name; } [C.x, r].join()", "1,TypeError")]
    [InlineData("class C { accessor\n x = 1; accessor = 2; } var c = new C(); [c.x, c.accessor].join()", "1,2")]
    public void Evaluate_AutoAccessors(string code, string expected)
    {
        Assert.Equal(expected, Run(code));
    }

    [Theory]
    [InlineData("class C { @d constructor() {} }")]
    [InlineData("class C { @d static {} }")]
    [InlineData("@d var x;")]
    [InlineData("@d function f() {}")]
    [InlineData("@d class {}")]
    [InlineData("if (1) @d class C {}")]
    [InlineData("class C { @d; }")]
    [InlineData("class C { @d[0] m() {} }")]
    [InlineData("class C { @this.x m() {} }")]
    [InlineData("class C { @x.#y m() {} }")]
    [InlineData("class C { @yield m() {} }")]
    [InlineData("async function f() { @await class C {} }")]
    [InlineData("class C { accessor m() {} }")]
    [InlineData("class C { accessor static x; }")]
    [InlineData("class C { accessor #x; accessor #x; }")]
    [InlineData("class C { accessor #x; get #x() {} }")]
    [InlineData("class C { static accessor prototype; }")]
    [InlineData("function* g() { yield @d; }")]
    [InlineData("function* g() { yield @d function () {}; }")]
    [InlineData("class C { accessor constructor; }")]
    public void Decorators_SyntaxErrors(string code)
    {
        var exception = Assert.Throws<JsException>(() => Run(code));
        Assert.StartsWith("SyntaxError:", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Module_DecoratedClassExports()
    {
        var result = RunModule(new()
        {
            ["main"] = "import { A, B } from 'a'; import D from 'b'; import E from 'c'; globalThis.result = [A.n, B.n, D.n, E.n].join();",
            ["a"] = "function d(v, c) { v.n = c.name; } @d export class A {} export @d class B {}",
            ["b"] = "function d(v, c) { v.n = c.name; } export default @d class {}",
            ["c"] = "function d(v, c) { v.n = c.name; } @d export default class E {}",
        });

        Assert.Equal("A,B,default,E", result);
    }

    [Fact]
    public void Module_DecoratorsBeforeAndAfterExportAreASyntaxError()
    {
        var exception = Assert.Throws<JsException>(() => RunModule(new() { ["main"] = "function d() {} @d export @d class C {}" }));
        Assert.StartsWith("SyntaxError:", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void LazyCompilation_OnlyTheFreeNamesOfTheNestedFunctionsAreCaptured()
    {
        // The bindings of outer that a nested function declares again stay in registers, and outer has no arguments object
        var source = new JavaScriptEngine.Text.SourceText("function outer(a, b) { let i = 0; var g = function (c) { let i = 1; for (let b = 0; b < 1; b++) { } return [arguments, i, a, b]; }; return g; }");
        var program = JavaScriptEngine.Parsing.JsParser.ParseScript(source, JavaScriptEngine.Parsing.ParserOptions.Script);
        var outer = ((JavaScriptEngine.Ast.FunctionDeclaration)program.Body[0]).Function;
        var analysis = JavaScriptEngine.Compiler.ScopeAnalyzer.Analyze(program, JavaScriptEngine.Compiler.ProgramKind.Script, isStrict: false, isDebuggable: false, eagerFunction: outer);
        var info = analysis.Functions[outer];
        Assert.True(info.Scope.Find("a")!.IsCaptured);
        Assert.True(info.Scope.Find("b")!.IsCaptured);
        Assert.False(info.LexicalScope!.Find("i")!.IsCaptured);
        Assert.False(info.ArgumentsVariable!.IsReferenced);
    }

    [Fact]
    public void LazyCompilation_FunctionsAreCompiledOnTheirFirstCall()
    {
        var script = JsPreparedScript.Parse("function called() { return 1; } function notCalled() { return 2; } called()");
        var templates = script.Template.Objects.OfType<JavaScriptEngine.Compiler.FunctionTemplate>().ToDictionary(t => t.Name, StringComparer.Ordinal);
        Assert.False(templates["called"].IsCompiled);
        Assert.False(templates["notCalled"].IsCompiled);

        using var engine = new JsEngine();
        Assert.Equal(1, engine.CreateRealm().Execute(script).AsNumber());
        Assert.True(templates["called"].IsCompiled);
        Assert.False(templates["notCalled"].IsCompiled);
    }

    [Theory]
    [InlineData("(function f() { })()", true)]
    [InlineData("(function f() { }())", true)]
    [InlineData("!function f() { }()", true)]
    [InlineData("var x = function f() { }()", true)]
    [InlineData("new function f() { }", true)]
    [InlineData("(function f() { }).call(this)", true)]
    [InlineData("g((function f() { }))", true)]
    [InlineData("(async function* f() { })()", true)]
    [InlineData("var f = (() => { })", true)]
    [InlineData("(async () => { })()", true)]
    [InlineData("g(function f() { })", false)]
    [InlineData("var x = function f() { }", false)]
    [InlineData("var f = () => { }", false)]
    [InlineData("(0, function f() { })()", false)]
    [InlineData("function f() { } f()", false)]
    public void LazyCompilation_ImmediatelyInvokedFunctionsAreCompiledWithTheirEnclosingCode(string code, bool isCompiled)
    {
        var script = JsPreparedScript.Parse(code);
        var template = Assert.Single(script.Template.Objects.OfType<JavaScriptEngine.Compiler.FunctionTemplate>());
        Assert.Equal(isCompiled, template.IsCompiled);
    }

    [Theory]
    [InlineData("(function () {", "})();")]
    [InlineData("(() => {", "})();")]
    [InlineData("!function () {", "}();")]
    public void LazyCompilation_NestedImmediatelyInvokedFunctions(string start, string end)
    {
        // The body was parsed and analyzed again for each enclosing function (about 200 KB of memory each time)
        var body = string.Concat(Enumerable.Range(0, 1_000).Select(i => "if (n < 0) { n += " + i + "; }\n")) + "n++;";
        long Execute(int depth)
        {
            using var engine = new JsEngine();
            var realm = engine.CreateRealm();
            var allocatedBefore = GC.GetAllocatedBytesForCurrentThread();
            var result = realm.Execute("var n = 0;" + string.Concat(Enumerable.Repeat(start, depth)) + body + string.Concat(Enumerable.Repeat(end, depth)) + "n");
            var allocated = GC.GetAllocatedBytesForCurrentThread() - allocatedBefore;
            Assert.Equal(1, result.AsNumber());
            return allocated;
        }

        _ = Execute(1);
        var single = Execute(1);
        Assert.InRange(Execute(10), 0, single * 2);

        // The nesting of the functions compiled together is limited: the others start a new compilation
        Assert.InRange(Execute(40), 0, single * 6);
    }

    [Theory]
    [InlineData("var r = []; (function outer(a) { var v = 1; let l = 2; (function () { v++; l++; (() => { r.push(this === globalThis, a, v, l, arguments.length, typeof outer); })(); })(5, 6); r.push(v, l); })('a'); r.join()", "true,a,2,3,2,function,2,3")]
    [InlineData("var fs = []; for (let i = 0; i < 3; i++) { (function () { fs.push(() => i); })(); } fs.map(f => f()).join()", "0,1,2")]
    [InlineData("var fs = []; for (var i = 0; i < 3; i++) { (function (i) { fs.push(function () { return i++; }); })(i); } fs.map(f => f() + f()).join()", "1,3,5")]
    [InlineData("(function () { return typeof hoisted + (function () { return hoisted(); })(); function hoisted() { return 'h'; } })()", "functionh")]
    [InlineData("(function f(n) { return n === 0 ? 'end' : f(n - 1); })(5)", "end")]
    [InlineData("(function f() { f = 1; return typeof f; })()", "function")]
    [InlineData("(function () { try { (function () { x; })(); let x = 1; } catch (e) { return e.name; } })()", "ReferenceError")]
    [InlineData("(function (a) { (function () { a = 2; })(); return arguments[0] + a; })(1)", "4")]
    [InlineData("(function (a) { 'use strict'; (() => { a = 2; })(); return arguments[0] + a; })(1)", "3")]
    [InlineData("(function (a, b = (() => a + 1)()) { var a; return a + b; })(1)", "3")]
    [InlineData("class A { x = 1; m() { return (() => super.toString === Object.prototype.toString && this.x)(); } } new A().m()", "1")]
    [InlineData("var o = new function () { this.a = new.target !== undefined; (() => { this.b = new.target !== undefined; })(); }; o.a + ',' + o.b", "true,true")]
    [InlineData("[...(function* () { yield 1; yield* (function* () { yield 2; })(); })()].join()", "1,2")]
    [InlineData("var x = 'global'; (function () { var x = 'local'; return (function () { return eval('x'); })() + (0, eval)('x'); })()", "localglobal")]
    [InlineData("(function () { with ({ w: 1 }) { return (function () { return w; })(); } })()", "1")]
    [InlineData("(function  named ( a ) { return a; }).toString()", "function  named ( a ) { return a; }")]
    [InlineData("var f = (function () { }); var g = (() => { }); f.name + g.name", "fg")]
    public void ImmediatelyInvokedFunctions(string code, string expected)
    {
        Assert.Equal(expected, Run(code));
    }

    [Fact]
    public void LazyCompilation_EarlyErrorsOfFunctionsThatAreNotCalled()
    {
        Assert.False(JsPreparedScript.TryParse("function f() { let a; let a; }", "script.js", 0, 0, out _, out var error));
        Assert.Equal(1, error.Line);
        Assert.False(JsPreparedScript.TryParse("function f() { return () => { super.x; }; }", "script.js", 0, 0, out _, out _));
        Assert.False(JsPreparedScript.TryParse("class C { m() { return this.#x; } }", "script.js", 0, 0, out _, out _));
        Assert.False(JsPreparedScript.TryParse("function f() { 'use strict'; with (a) { } }", "script.js", 0, 0, out _, out _));
    }

    [Fact]
    public void LazyCompilation_LocationsOfTheErrors()
    {
        using var engine = new JsEngine();
        var realm = engine.CreateRealm();
        var exception = Assert.Throws<JsException>(() => realm.Execute(JsPreparedScript.Parse("function f() {\n  return () => {\n    null.x;\n  };\n}\nf()()", "lazy.js")));
        Assert.Equal(new JsSourceLocation("lazy.js", 3, 5), exception.Location);
    }

    [Fact]
    public void LazyCompilation_PreparedScriptSharedByThreads()
    {
        // The functions are compiled once, by the first thread that calls them
        var script = JsPreparedScript.Parse("""
            function make(n) { let total = 0; return { add: v => { total += v * n; return total; }, get: function () { return total; } }; }
            class Counter { #count = 0; increment() { return ++this.#count; } }
            var counter = make(2); counter.add(1); counter.add(2);
            var c = new Counter(); c.increment();
            counter.get() + c.increment()
            """);
        var results = new double[16];
        Parallel.For(0, results.Length, i =>
        {
            using var engine = new JsEngine();
            results[i] = engine.CreateRealm().Execute(script).AsNumber();
        });

        foreach (var result in results)
        {
            Assert.Equal(8, result);
        }
    }

    [Fact]
    public void AsyncFunction()
    {
        using var engine = new JsEngine();
        var realm = engine.CreateRealm();
        realm.Execute("var log = []; async function f() { log.push(1); var v = await 2; log.push(v); return 3; } f().then(v => log.push(v)); log.push(0);");
        engine.RunJobs();
        using var scope = engine.Enter();
        Assert.Equal("1,0,2,3", realm.Execute("log.join()").AsString());
    }

    [Fact]
    public void Realms_ErrorsOfClassConstructors()
    {
        using var engine = new JsEngine();
        var realm = engine.CreateRealm();
        var other = engine.CreateRealm();
        using (engine.Enter())
        {
            realm.GlobalObject.CreateDataProperty(new PropertyKey("other"), new JsValue(other.GlobalObject));
        }

        // Calling a class constructor: the TypeError of the realm of the class
        Assert.Equal("true", realm.Execute("var C = other.eval('(class {})'); var r; try { C(); } catch (e) { r = e.constructor === other.TypeError; } r").ToString());

        // The result of a derived constructor: the errors of the realm of the caller
        Assert.Equal("true", realm.Execute("var C = other.eval('0, class extends Object { constructor() { return null; } }'); var r; try { new C(); } catch (e) { r = e.constructor === TypeError; } r").ToString());
        Assert.Equal("true", realm.Execute("var C = other.eval('0, class extends Object { constructor() { } }'); var r; try { new C(); } catch (e) { r = e.constructor === ReferenceError; } r").ToString());
        Assert.Equal("true", realm.Execute("var C = other.eval('0, class extends Object { constructor() { return null; } }'); var r; try { Reflect.construct(C, []); } catch (e) { r = e.constructor === TypeError; } r").ToString());
    }

    [Fact]
    public void Scripts_LexicalDeclarationOverVarOfEval()
    {
        // The vars created by eval code are configurable: a later script can declare a lexical binding of the same name
        using var engine = new JsEngine();
        var realm = engine.CreateRealm();
        realm.Execute("eval('var x = 1; if (true) { function f() { } }')");
        Assert.Equal("2,3", realm.Execute("let x = 2; let f = 3; x + ',' + f").AsString());
        realm.Execute("var y;");
        var exception = Assert.Throws<JsException>(() => realm.Execute("let y;"));
        Assert.StartsWith("SyntaxError:", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void AsyncGenerator_YieldStarAwaitsTheReturnValue()
    {
        // AsyncGeneratorUnwrapYieldResumption: the value of a return resumption is awaited before the inner return method is looked up
        using var engine = new JsEngine();
        var realm = engine.CreateRealm();
        realm.Execute("""
            var log = [];
            var inner = { [Symbol.asyncIterator]() { return this; }, next() { return { done: false }; }, get return() { log.push('get return'); } };
            async function* f() { yield* inner; }
            var it = f();
            it.next();
            it.return({ get then() { log.push('get then'); } });
            var rejected = { [Symbol.asyncIterator]() { return this; }, next() { return { done: false }; }, throw(e) { log.push('throw ' + e); return { done: true, value: 'caught' }; } };
            async function* g() { return yield* rejected; }
            var it2 = g();
            it2.next();
            it2.return(Promise.reject('error')).then(r => log.push(r.value));
            """);
        engine.RunJobs();
        using var scope = engine.Enter();
        Assert.Equal("get then,get return,get then,throw error,caught", realm.Execute("log.join()").AsString());
    }

    [Fact]
    public void ThrowFromScript()
    {
        using var engine = new JsEngine();
        var realm = engine.CreateRealm();
        var exception = Assert.Throws<JsException>(() => realm.Execute("throw new TypeError('boom')"));
        Assert.Equal("TypeError: boom", exception.Message);
    }

    private sealed class InMemoryModuleLoader(Dictionary<string, string> files) : JsModuleLoader
    {
        private readonly Dictionary<string, JsModule> _modules = new(StringComparer.Ordinal);

        /// <summary>The specifiers of the modules created by the loader, in order.</summary>
        public List<string> Loaded { get; } = [];

        protected internal override void LoadImportedModule(JsModuleLoadRequest request)
        {
            var key = request.Type is null ? request.Specifier : request.Specifier + "|" + request.Type;
            if (!_modules.TryGetValue(key, out var module))
            {
                if (request.Specifier == "module-source")
                {
                    // A module whose source is a host object, as a WebAssembly module
                    var abstractModuleSourcePrototype = request.Realm.AbstractModuleSource.GetProperty("prototype").AsObject();
                    module = request.Realm.CreateSyntheticModule([], _ => { }, request.Specifier);
                    module.ModuleSource = new JsHostObject(request.Realm.CreateObject(abstractModuleSourcePrototype)) { ModuleSourceClassName = "Test.ModuleSource" };
                    _modules[request.Specifier] = module;
                    request.Complete(module);
                    return;
                }

                if (request.Specifier == "module-source-with-reexports")
                {
                    // A parsed module whose source is a host object: its dependencies are not loaded by a source phase import
                    var abstractModuleSourcePrototype = request.Realm.AbstractModuleSource.GetProperty("prototype").AsObject();
                    module = request.Realm.ParseModule("export * from 'missing'; export defer { x } from 'missing';", request.Specifier);
                    module.ModuleSource = new JsHostObject(request.Realm.CreateObject(abstractModuleSourcePrototype)) { ModuleSourceClassName = "Test.ModuleSource" };
                    _modules[request.Specifier] = module;
                    request.Complete(module);
                    return;
                }

                if (request.Specifier == "host-defined")
                {
                    // A host-defined cyclic module, as a WebAssembly module: it imports f from host-dep, which imports it
                    var counter = 0;
                    module = request.Realm.CreateHostDefinedModule(["host-dep"], ["value", "counter", "uninitialized", "dep"], m =>
                    {
                        m.SetExport("value", 42);
                        m.SetExport("dep", m.GetImport("host-dep", "f").GetValue());
                        m.SetExportGetter("counter", () => ++counter);
                    }, request.Specifier);
                    _modules[request.Specifier] = module;
                    request.Complete(module);
                    return;
                }

                if (request.Specifier == "host-tdz")
                {
                    // A host-defined module evaluated before the module it imports from (a cycle): the binding is not initialized
                    module = request.Realm.CreateHostDefinedModule(["tdz-dep"], ["initialized", "missing"], m =>
                    {
                        var binding = m.GetImport("tdz-dep", "x");
                        string error;
                        try
                        {
                            m.GetImport("tdz-dep", "missing");
                            error = "none";
                        }
                        catch (JsException ex)
                        {
                            error = ex.Message;
                        }

                        m.SetExport("initialized", $"{binding.TryGetValue(out _)},{binding.BindingName},{binding.Module == m.GetRequestedModule("tdz-dep")},{error}");
                    }, request.Specifier);
                    _modules[request.Specifier] = module;
                    request.Complete(module);
                    return;
                }

                if (request.Specifier == "host-imports")
                {
                    // A host-defined module that declares the names it imports from host-imports-dep: they are validated when it is linked
                    module = request.Realm.CreateHostDefinedModule(["host-imports-dep"], ["value"], m => m.SetExport("value", m.GetImport("host-imports-dep", "x").GetValue()), request.Specifier, importedNames: [new("host-imports-dep", "x"), new("host-imports-dep", "y")]);
                    _modules[request.Specifier] = module;
                    request.Complete(module);
                    return;
                }

                if (!files.TryGetValue(request.Specifier, out var code))
                {
                    request.Fail("Cannot find the module '" + request.Specifier + "'");
                    return;
                }

                Loaded.Add(request.Specifier);
                module = request.Type switch
                {
                    "json" => request.Realm.CreateJsonModule(code, request.Specifier),
                    "text" => request.Realm.CreateTextModule(code, request.Specifier),
                    "bytes" => request.Realm.CreateBytesModule(Encoding.UTF8.GetBytes(code), request.Specifier),
                    _ => request.Realm.ParseModule(code, request.Specifier),
                };
                _modules[key] = module;
            }

            request.Complete(module);
        }

        public void Register(string specifier, JsModule module) => _modules[specifier] = module;
    }

    private static string RunModule(Dictionary<string, string> files, string main = "main", List<string>? loaded = null)
    {
        var loader = new InMemoryModuleLoader(files);
        try
        {
            return RunModule(loader, files, main);
        }
        finally
        {
            loaded?.AddRange(loader.Loaded);
        }
    }

    private static string RunModule(InMemoryModuleLoader loader, Dictionary<string, string> files, string main)
    {
        using var engine = new JsEngine(new JsEngineOptions { ModuleLoader = loader });
        var realm = engine.CreateRealm();
        var module = realm.ParseModule(files[main], main);
        loader.Register(main, module);
        var loading = module.LoadRequestedModules();
        engine.RunJobs();
        AssertFulfilled(loading);
        module.Link();
        var evaluation = module.Evaluate();
        engine.RunJobs();
        AssertFulfilled(evaluation);
        using var scope = engine.Enter();
        var result = realm.GlobalObject.Get(new PropertyKey("result"));
        return result.IsString ? result.AsString() : result.ToString();
    }

    private static void AssertFulfilled(JsValue promise)
    {
        var jsPromise = (JsPromise)promise.Cell!;
        if (jsPromise.State == PromiseState.Rejected)
            throw new JsException(jsPromise.Result);

        Assert.Equal(PromiseState.Fulfilled, jsPromise.State);
    }

    [Fact]
    public void Module_ExportDefer_LoadsAndEvaluatesOnlyTheImportedReexportsAfterTheBarrel()
    {
        var loaded = new List<string>();
        var result = RunModule(
            new()
            {
                ["main"] = "import { e, a, d } from 'barrel'; log.push('main'); globalThis.result = log.join() + ':' + a + e + d;",
                ["barrel"] = "export defer { a } from 'a'; export { b } from 'b'; export defer { c } from 'c'; export { d } from 'd'; export defer { e } from 'e'; log.push('barrel');",
                ["a"] = "(globalThis.log ??= []).push('a'); export const a = 'A';",
                ["b"] = "(globalThis.log ??= []).push('b'); export const b = 'B';",
                ["c"] = "(globalThis.log ??= []).push('c'); export const c = 'C';",
                ["d"] = "(globalThis.log ??= []).push('d'); export const d = 'D';",
                ["e"] = "(globalThis.log ??= []).push('e'); export const e = 'E';",
            },
            loaded: loaded);

        Assert.Equal("b,d,barrel,a,e,main:AED", result);
        Assert.DoesNotContain("c", loaded);
    }

    [Fact]
    public void Module_ExportDefer_NamespaceImportLoadsEveryReexportAndEvaluatesThemOnAccess()
    {
        var loaded = new List<string>();
        var result = RunModule(
            new()
            {
                ["main"] = "import * as math from 'math'; log.push('main'); const add = math.add; log.push(typeof add, 'sub' in math); globalThis.result = log.join();",
                ["math"] = "export defer { add } from 'add'; export defer { sub } from 'sub'; export { mul } from 'mul'; log.push('math');",
                ["add"] = "log.push('add'); export function add(a, b) { return a + b; }",
                ["sub"] = "log.push('sub'); export function sub(a, b) { return a - b; }",
                ["mul"] = "globalThis.log = ['mul']; export function mul(a, b) { return a * b; }",
            },
            loaded: loaded);

        Assert.Equal("mul,math,main,add,function,true", result);
        Assert.Contains("sub", loaded);
    }

    [Fact]
    public void Module_ExportDefer_ImportDeferEvaluatesTheBarrelThenTheReexportOnAccess()
    {
        var result = RunModule(new()
        {
            ["main"] = "globalThis.log = []; import defer * as math from 'math'; log.push('main'); math.add; globalThis.result = log.join();",
            ["math"] = "export defer { add } from 'add'; export defer { sub } from 'sub'; log.push('math');",
            ["add"] = "log.push('add'); export const add = 1;",
            ["sub"] = "log.push('sub'); export const sub = 2;",
        });

        Assert.Equal("main,math,add", result);
    }

    [Fact]
    public void Module_ExportDefer_FilteredNamespaceImportLoadsOnlyItsNames()
    {
        var loaded = new List<string>();
        var result = RunModule(
            new()
            {
                ["main"] = "import { add, mul } as math from 'math'; globalThis.result = [Object.keys(math).join('|'), math.add(1, 2), typeof math.sub, 'add' in math, 'sub' in math].join();",
                ["math"] = "export defer { add } from 'add'; export defer { sub } from 'sub'; export { mul } from 'mul';",
                ["add"] = "export function add(a, b) { return a + b; }",
                ["sub"] = "export function sub(a, b) { return a - b; }",
                ["mul"] = "export function mul(a, b) { return a * b; }",
            },
            loaded: loaded);

        Assert.Equal("add|mul,3,undefined,true,false", result);
        Assert.DoesNotContain("sub", loaded);
    }

    [Fact]
    public void Module_ExportDefer_NamespaceReexportsAreDeferredNamespaces()
    {
        var result = RunModule(new()
        {
            ["main"] = """
                import { all, some, eager } from 'barrel';
                log.push('main', all[Symbol.toStringTag], eager[Symbol.toStringTag]);
                log.push(all.value, Object.keys(some).join('|'));
                globalThis.result = log.join();
                """,
            ["barrel"] = "export defer * as all from 'dep'; export defer { value } as some from 'dep'; export { other } as eager from 'eager'; log.push('barrel');",
            ["dep"] = "log.push('dep'); export const value = 42; export const other = 0;",
            ["eager"] = "globalThis.log = ['eager']; export const other = 0;",
        });

        Assert.Equal("eager,barrel,main,Deferred Module,Module,dep,42,value", result);
    }

    [Fact]
    public void Module_ExportDefer_StarExportsForwardTheDeferredBindings()
    {
        var loaded = new List<string>();
        var result = RunModule(
            new()
            {
                ["main"] = "import { add } from 'proxy'; log.push('main'); globalThis.result = log.join() + ':' + add;",
                ["proxy"] = "export * from 'math'; log.push('proxy');",
                ["math"] = "export defer { add } from 'add'; export defer { sub } from 'sub'; export { mul } from 'mul'; log.push('math');",
                ["add"] = "log.push('add'); export const add = 1;",
                ["sub"] = "log.push('sub'); export const sub = 2;",
                ["mul"] = "globalThis.log = ['mul']; export const mul = 3;",
            },
            loaded: loaded);

        Assert.Equal("mul,math,proxy,add,main:1", result);
        Assert.DoesNotContain("sub", loaded);
    }

    [Fact]
    public void Module_ExportDefer_DynamicImportWithExports()
    {
        var loaded = new List<string>();
        var result = RunModule(
            new()
            {
                ["main"] = """
                    const math = await import('math', { exports: ['add'] });
                    const error = await import('math', { exports: 'add' }).catch(e => e.constructor.name);
                    const missing = await import('math', { exports: ['missing'] }).catch(e => e.constructor.name);
                    globalThis.result = [Object.keys(math).join('|'), math.add, error, missing].join();
                    """,
                ["math"] = "export defer { add } from 'add'; export defer { sub } from 'sub';",
                ["add"] = "export const add = 1;",
                ["sub"] = "export const sub = 2;",
            },
            loaded: loaded);

        Assert.Equal("add,1,TypeError,ReferenceError", result);
        Assert.DoesNotContain("sub", loaded);
    }

    [Fact]
    public void Module_ExportDefer_MissingReexportedBindingIsASyntaxError()
    {
        var exception = Assert.Throws<JsException>(() => RunModule(new()
        {
            ["main"] = "import { missing } from 'barrel';",
            ["barrel"] = "export defer { missing } from 'dep';",
            ["dep"] = "export const x = 1;",
        }));

        Assert.StartsWith("SyntaxError:", exception.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("export defer * from 'dep';")]
    [InlineData("export defer { x };")]
    [InlineData("export defer default 1;")]
    [InlineData("export defer const x = 1;")]
    [InlineData("export defer function f() {}")]
    [InlineData("export d\\u0065fer { x } from 'dep';")]
    [InlineData("export defer { x as y } as ns from 'dep';")]
    [InlineData("export { x, x } as ns from 'dep';")]
    [InlineData("export defer { x } from 'dep'; export { x } from 'dep';")]
    [InlineData("import { x as y } as ns from 'dep';")]
    [InlineData("import { x, x } as ns from 'dep';")]
    [InlineData("import defer { x } from 'dep';")]
    [InlineData("import { 'a-b' } from 'dep';")]
    public void Module_ExportDefer_SyntaxErrors(string code)
    {
        var exception = Assert.Throws<JsException>(() => RunModule(new() { ["main"] = code, ["dep"] = "export const x = 1;" }));
        Assert.StartsWith("SyntaxError:", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Module_ExportDefer_ReexportedModuleSourceDoesNotValidateTheExportsOfTheModule()
    {
        var result = RunModule(new()
        {
            ["main"] = "import { s } from 'reexport'; globalThis.result = Object.prototype.toString.call(s);",
            ["reexport"] = "import source s from 'module-source-with-reexports'; export { s };",
        });

        Assert.Equal("[object Test.ModuleSource]", result);
    }

    [Fact]
    public void Module_ExportDefer_FilteredNamespaceNamesAreNotBindings()
    {
        var result = RunModule(new()
        {
            ["main"] = "import { if, 'a-b' } as ns from 'dep'; globalThis.result = Object.keys(ns).join('|');",
            ["dep"] = "const a = 1, b = 2; export { a as if, b as 'a-b' };",
        });

        Assert.Equal("a-b|if", result);
    }

    [Fact]
    public void Module_ImportDefer_EvaluatesOnFirstAccess()
    {
        var result = RunModule(new()
        {
            ["main"] = "import defer * as ns from 'dep'; globalThis.log = ['main']; const tag = ns[Symbol.toStringTag]; const value = ns.value; import.defer('dep').then(d => { globalThis.result = log.join('|') + ',' + tag + ',' + value + ',' + (d === ns) + ',' + ('then' in ns); });",
            ["dep"] = "globalThis.log.push('dep'); export const value = 42; export function then() { }",
        });

        Assert.Equal("main|dep,Deferred Module,42,true,false", result);
    }

    [Fact]
    public void Module_ImportSource_TheSourceOfAJavaScriptModuleIsNotAvailable()
    {
        var result = RunModule(new()
        {
            ["main"] = "import.source('dep').then(() => { globalThis.result = 'loaded'; }, e => { globalThis.result = e.name + ',' + globalThis.evaluated; });",
            ["dep"] = "globalThis.evaluated = true;",
        });

        Assert.Equal("SyntaxError,undefined", result);
    }

    [Fact]
    public void Module_ImportSource_ReturnsTheModuleSourceOfTheHost()
    {
        var result = RunModule(new()
        {
            ["main"] = """
                import source a from 'module-source';
                import { x } from 'reexport';
                import * as ns from 'reexport';
                const b = await import.source('module-source');
                const abstractModuleSourcePrototype = Object.getPrototypeOf(Object.getPrototypeOf(a));
                const getToStringTag = Object.getOwnPropertyDescriptor(abstractModuleSourcePrototype, Symbol.toStringTag).get;
                globalThis.result = [a === b, a === x, a === ns.x, abstractModuleSourcePrototype.constructor.name, getToStringTag.call(a), getToStringTag.call({}), Object.prototype.toString.call(a)].join(',');
                """,
            ["reexport"] = "import source x from 'module-source'; export { x };",
        });

        Assert.Equal("true,true,true,AbstractModuleSource,Test.ModuleSource,,[object Test.ModuleSource]", result);
    }

    [Fact]
    public void Module_HostDefinedModule_ExportsAreSetWhenItIsEvaluatedAfterItsDependencies()
    {
        var result = RunModule(new()
        {
            ["main"] = """
                import { value, counter, dep } from 'host-defined';
                import * as ns from 'host-defined';
                let error;
                try { ns.uninitialized; } catch (e) { error = e.name; }
                globalThis.result = [value, counter, counter, dep(), error, Reflect.ownKeys(ns).filter(k => typeof k === 'string').join('|')].join(',');
                """,
            ["host-dep"] = "import { value } from 'host-defined'; export function f() { return value; }",
        });

        Assert.Equal("42,1,2,42,ReferenceError,counter|dep|uninitialized|value", result);
    }

    [Fact]
    public void Module_HostDefinedModule_ImportsOfACycleAreNotInitialized()
    {
        var result = RunModule(new()
        {
            ["main"] = "import 'tdz-dep';",
            ["tdz-dep"] = "import { initialized } from 'host-tdz'; export const x = 1; globalThis.result = initialized;",
        });

        Assert.Equal("False,x,True,SyntaxError: The requested module 'tdz-dep' does not provide an export named 'missing'", result);
    }

    [Fact]
    public void Module_HostDefinedModule_ImportedNamesAreResolvedWhenItIsLinked()
    {
        var result = RunModule(new()
        {
            ["main"] = "import { value } from 'host-imports'; globalThis.result = value;",
            ["host-imports-dep"] = "export const x = 'x'; export { x as y };",
        });

        Assert.Equal("x", result);
    }

    [Fact]
    public void Module_HostDefinedModule_MissingImportedNameIsALinkSyntaxError()
    {
        var files = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["main"] = "import 'side-effect'; import 'host-imports';",
            ["side-effect"] = "globalThis.sideEffect = true;",
            ["host-imports-dep"] = "export const x = 1;",
        };

        var loader = new InMemoryModuleLoader(files);
        using var engine = new JsEngine(new JsEngineOptions { ModuleLoader = loader });
        var realm = engine.CreateRealm();
        var module = realm.ParseModule(files["main"], "main");
        loader.Register("main", module);
        var loading = module.LoadRequestedModules();
        engine.RunJobs();
        AssertFulfilled(loading);

        var exception = Assert.Throws<JsException>(() => module.Link());
        Assert.Equal("SyntaxError: The requested module 'host-imports-dep' does not provide an export named 'y'", exception.Message);
        Assert.Equal(JsModuleStatus.Unlinked, module.Status);
        Assert.Equal("undefined", realm.Execute("typeof sideEffect").AsString());
    }

    [Fact]
    public void Module_HostDefinedModule_ImportedNameOfAModuleThatIsNotRequestedIsInvalid()
    {
        using var engine = new JsEngine();
        var realm = engine.CreateRealm();
        Assert.Throws<ArgumentException>("importedNames", () => realm.CreateHostDefinedModule(["a"], [], _ => { }, importedNames: [new("b", "x")]));
    }

    [Fact]
    public void Module_ImportsAreLiveBindings()
    {
        var result = RunModule(new()
        {
            ["main"] = "import { count, increment } from 'counter'; import def, * as ns from 'counter'; increment(); globalThis.result = count + ',' + ns.count + ',' + def() + ',' + Object.keys(ns).join('|');",
            ["counter"] = "export let count = 0; export function increment() { count++; } export default function () { return 'd'; }",
        });

        Assert.Equal("1,1,d,count|default|increment", result);
    }

    [Fact]
    public void Module_ReexportedNamespaceIsUnambiguous()
    {
        var result = RunModule(new()
        {
            ["main"] = "export * from 'a'; export * from 'b'; import { foo } from 'main'; globalThis.result = typeof foo;",
            ["a"] = "import * as foo from 'empty'; export { foo };",
            ["b"] = "import * as foo from 'empty'; export { foo };",
            ["empty"] = "",
        });

        Assert.Equal("object", result);
    }

    [Fact]
    public void Module_TopLevelAwaitAndDynamicImport()
    {
        var result = RunModule(new()
        {
            ["main"] = "import { value } from 'tla'; const json = await import('data', { with: { type: 'json' } }); globalThis.result = value + json.default.x;",
            ["tla"] = "export const value = await Promise.resolve(40);",
            ["data"] = """{ "x": 2 }""",
        });

        Assert.Equal("42", result);
    }

    [Fact]
    public void Module_TextAndBytes()
    {
        var result = RunModule(new()
        {
            ["main"] = """
                import text from 'data' with { type: 'text' };
                import bytes from 'data' with { type: 'bytes' };
                import * as namespace from 'data' with { type: 'text' };
                const dynamic = await import('data', { with: { type: 'bytes' } });
                globalThis.result = [text, typeof bytes, bytes.constructor.name, bytes.join(' '), bytes.buffer.immutable, Object.keys(namespace).join(), dynamic.default === bytes].join();
                """,
            ["data"] = "é!",
        });

        Assert.Equal("é!,object,Uint8Array,195 169 33,true,default,true", result);
    }

    [Fact]
    public void Module_CycleCanCallHoistedFunctions()
    {
        var result = RunModule(new()
        {
            ["main"] = "import { a } from 'a'; globalThis.result = a();",
            ["a"] = "import { b } from 'b'; export function a() { return 'a' + b(); }",
            ["b"] = "import { a } from 'a'; export function b() { return 'b'; } export const fromA = typeof a;",
        });

        Assert.Equal("ab", result);
    }

    [Fact]
    public void Module_MissingExportIsASyntaxError()
    {
        var exception = Assert.Throws<JsException>(() => RunModule(new()
        {
            ["main"] = "import { missing } from 'a';",
            ["a"] = "export const x = 1;",
        }));

        Assert.StartsWith("SyntaxError:", exception.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("(", ")")]
    [InlineData("[", "]")]
    [InlineData("{", "}")]
    [InlineData("!", "")]
    [InlineData("a = ", "")]
    [InlineData("x => ", "")]
    [InlineData("function f() { return ", "}")]
    [InlineData("[", "] = [0]")]
    [InlineData("if (a) ", "")]
    public void DeepestAcceptedNesting_RunsOnASmallStack(string open, string close)
    {
        // The deepest code that the parser accepts: the scope analysis, the code generator and the interpreter must handle
        // it on the stack of a secondary thread (1 MB on Windows), without a stack overflow
        string Code(int depth) => string.Concat(Enumerable.Repeat(open, depth)) + "0" + string.Concat(Enumerable.Repeat(close, depth));
        bool IsAccepted(int depth)
        {
            try
            {
                JavaScriptEngine.Parsing.JsParser.ParseScript(new JavaScriptEngine.Text.SourceText(Code(depth)), JavaScriptEngine.Parsing.ParserOptions.Script);
                return true;
            }
            catch (JsSyntaxErrorException)
            {
                return false;
            }
        }

        var low = 1;
        var high = 100_000;
        while (low < high)
        {
            var middle = (low + high + 1) / 2;
            if (IsAccepted(middle))
            {
                low = middle;
            }
            else
            {
                high = middle - 1;
            }
        }

        Assert.True(low < 100_000);
        Exception? error = null;
        var thread = new Thread(() =>
        {
            try
            {
                using var engine = new JsEngine();
                engine.CreateRealm().Execute("var a = 1; " + Code(low));
            }
            catch (JsException ex)
            {
                error = ex;
            }
        }, maxStackSize: 1024 * 1024);
        thread.Start();
        thread.Join();
        Assert.True(error is null or JsException);
    }

    [Theory]
    [InlineData("o", ".f()", "[object Object]")]
    [InlineData("o", ".o", "[object Object]")]
    [InlineData("o", "['o']", "[object Object]")]
    [InlineData("o.g", "()", "function g() { return g; }")]
    [InlineData("o", "?.f()", "[object Object]")]
    [InlineData("0", " + 1", "5000")]
    [InlineData("0", " || 0", "0")]
    public void LongChain_RunsOnASmallStack(string start, string link, string expected)
    {
        // A chain nests on its left operand, as deep as it is long (a line of @babel/standalone chains 650 calls): the
        // compiler handles the chains in a loop, on the stack of a secondary thread (1 MB on Windows)
        const int Length = 5_000;
        string? result = null;
        Exception? error = null;
        var thread = new Thread(() =>
        {
            try
            {
                using var engine = new JsEngine();
                var code = "var o = { f() { return this; }, g: function g() { return g; } }; o.o = o; String(" + start + string.Concat(Enumerable.Repeat(link, Length)) + ")";
                result = engine.CreateRealm().Execute(code).AsString();
            }
            catch (JsException ex)
            {
                error = ex;
            }
        }, maxStackSize: 1024 * 1024);
        thread.Start();
        thread.Join();
        Assert.Null(error);
        Assert.Equal(expected, result);
    }

    // A parenthesized expression or a unary operator is one nesting level (the limit counted two levels for each one),
    // and an else if chain is not nested: the nesting limit accepts the code generated by the tools. The stack of the
    // thread is large enough for the Debug builds, whose frames are larger
    [Theory]
    [InlineData("(", ")", "1")]
    [InlineData("!", "", "true")]
    [InlineData("- ", "", "1")]
    [InlineData("[", "]", "1")]
    [InlineData("new ", "", "function () { return Box; }")]
    public void GeneratedNesting(string open, string close, string expected)
    {
        const int Depth = 1400;
        var code = "var Box = function () { return Box; }; String(" + string.Concat(Enumerable.Repeat(open, Depth)) + (open == "new " ? "Box" : "1") + string.Concat(Enumerable.Repeat(close, Depth)) + ")";
        var (result, error) = RunOnThread(code, maxStackSize: 64 * 1024 * 1024);
        Assert.Null(error);
        Assert.Equal(expected, result);
    }

    // On a small stack, a deep nesting runs or is a syntax error, depending on the size of the frames of the platform,
    // but it never overflows the stack
    [Theory]
    [InlineData("(", ")")]
    [InlineData("new ", "")]
    [InlineData("{", "}")]
    public void DeepNesting_SmallStack(string open, string close)
    {
        const int Depth = 1400;
        var code = open == "new "
            ? "var Box = function () { return Box; }; " + string.Concat(Enumerable.Repeat(open, Depth)) + "Box; 1"
            : string.Concat(Enumerable.Repeat(open, Depth)) + "1" + string.Concat(Enumerable.Repeat(close, Depth));
        var (result, error) = RunOnThread(code, maxStackSize: 256 * 1024);
        if (error is null)
        {
            Assert.Equal("1", result);
        }
        else
        {
            Assert.Contains("nested too deeply", Assert.IsType<JsException>(error).Message);
        }
    }

    [Theory]
    [InlineData(1400, 64 * 1024 * 1024)]
    [InlineData(1400, 256 * 1024)]
    [InlineData(100_000, 256 * 1024)]
    public void DeepNesting_ClassHeritage(int depth, int maxStackSize)
    {
        var code = "typeof (" + string.Concat(Enumerable.Repeat("class extends ", depth)) + "null" + string.Concat(Enumerable.Repeat("{}", depth)) + ")";
        var (result, error) = RunOnThread(code, maxStackSize);
        if (error is null)
        {
            Assert.Equal("function", result);
        }
        else
        {
            Assert.True(maxStackSize < 1024 * 1024, "The code must run on a large stack");
            Assert.Contains("nested too deeply", Assert.IsType<JsException>(error).Message);
        }
    }

    [Fact]
    public void ElseIfChain_RunsOnASmallStack()
    {
        const int Length = 20_000;
        var builder = new StringBuilder("function f(x) { var r; ");
        for (var i = 0; i < Length; i++)
        {
            builder.Append(i == 0 ? "" : "else ").Append("if (x === ").Append(i).Append(") r = ").Append(i * 2).Append("; ");
        }

        builder.Append("else r = -1; return r; } [f(0), f(1), f(19999), f(-5)].join()");
        Assert.Equal(("0,2,39998,-1", null), RunOnThread(builder.ToString(), maxStackSize: 256 * 1024));

        // The completion value of a chain is the one of the branch that runs
        Assert.Equal(("b", null), RunOnThread("var x = 2; if (x === 1) 'a'; else if (x === 2) 'b'; else 'c'", maxStackSize: 256 * 1024));
        Assert.Equal(("undefined", null), RunOnThread("var x = 3; String(eval(\"if (x === 1) 'a'; else if (x === 2) 'b';\"))", maxStackSize: 256 * 1024));
    }

    // A break, a continue or a return closes the iterators of the loops it leaves once the body completed: no handler of the
    // body catches the errors of return() (ForIn/OfBodyEvaluation), neither does the one that closes the iterator
    [Theory]
    [InlineData("try { for (var x of it('throw')) { try { break; } catch (e) { log.push('inner:' + e); } } } catch (e) { log.push('outer:' + e); }", "ret,outer:R")]
    [InlineData("try { for (var x of it('get')) { try { break; } catch (e) { log.push('inner:' + e); } } } catch (e) { log.push('outer:' + e); }", "outer:G")]
    [InlineData("try { for (var x of it('obj')) { try { break; } catch (e) { log.push('inner:' + e.name); } } } catch (e) { log.push('outer:' + e.name); }", "ret,outer:TypeError")]
    [InlineData("try { l: for (var i = 0; i < 2; i++) { for (var x of it('throw')) { try { continue l; } catch (e) { log.push('inner:' + e); } } } } catch (e) { log.push('outer:' + e + i); }", "ret,outer:R0")]
    [InlineData("function f() { for (var x of it('throw')) { try { return 1; } catch (e) { log.push('inner:' + e); } } return 2; } try { log.push(f()); } catch (e) { log.push('outer:' + e); }", "ret,outer:R")]
    [InlineData("function f() { try { for (var x of it('throw')) { try { try { return 1; } catch (e) { log.push('1:' + e); } } catch (e) { log.push('2:' + e); } finally { log.push('f'); } } } catch (e) { log.push('3:' + e); return 3; } } log.push(f())", "f,ret,3:R,3")]
    [InlineData("function f() { try { for (var x of it('throw')) { try { for (var y of it('throw')) { try { return 1; } catch (e) { log.push('1:' + e); } } } catch (e) { log.push('2:' + e); break; } } } catch (e) { log.push('3:' + e); } return 4; } log.push(f())", "ret,2:R,ret,3:R,4")]
    [InlineData("function f() { try { for (var x of it('throw')) { try { for (var y of it('')) { try { return 1; } catch (e) { log.push('1:' + e); } } } catch (e) { log.push('2:' + e); } } } catch (e) { log.push('3:' + e); return 5; } } log.push(f())", "ret,ret,3:R,5")]
    [InlineData("try { for (var x of it('throw')) { try { if (x < 3) throw 'B' + x; if (x === 3) continue; break; } catch (e) { log.push('inner:' + e); } } } catch (e) { log.push('outer:' + e); }", "inner:B0,inner:B1,inner:B2,ret,outer:R")]
    [InlineData("try { for (var x of it('throw')) { try { try { break; } finally { log.push('f'); } } catch (e) { log.push('inner:' + e); } } } catch (e) { log.push('outer:' + e); }", "f,ret,outer:R")]
    [InlineData("function f() { for (var x of it('throw')) { try { try { return 1; } catch (e) { log.push('1:' + e); } finally { log.push('f1'); } } catch (e) { log.push('2:' + e); } finally { log.push('f2'); } } } try { f(); } catch (e) { log.push('3:' + e); }", "f1,f2,ret,3:R")]
    [InlineData("try { l: { for (var x of it('throw')) { try { break l; } catch (e) { log.push('inner:' + e); } } } } catch (e) { log.push('outer:' + e); }", "ret,outer:R")]
    [InlineData("try { l: switch (1) { case 1: for (var x of it('throw')) { try { switch (x) { case 0: break l; } } catch (e) { log.push('inner:' + e); } } } } catch (e) { log.push('outer:' + e); }", "ret,outer:R")]
    [InlineData("try { for (let x of it('throw')) { let y = x; try { let z = () => x + y; log.push(z()); break; } catch (e) { log.push('inner:' + e); } } } catch (e) { let w = 5; log.push('outer:' + e + (() => w)()); }", "0,ret,outer:R5")]
    [InlineData("try { for (var x of it('throw')) { with ({ q: 1 }) { try { break; } catch (e) { log.push('inner:' + e); } } } } catch (e) { log.push('outer:' + e + typeof q); }", "ret,outer:Rundefined")]
    [InlineData("try { for (var x of it('throw')) { try { try { throw 1; } catch { break; } } catch (e) { log.push('inner:' + e); } } } catch (e) { log.push('outer:' + e); }", "ret,outer:R")]
    [InlineData("class B extends Object { constructor() { super(); const f = () => this; for (var x of it('throw')) { try { return; } catch (e) { log.push('inner:' + e); } } } } try { new B(); } catch (e) { log.push('outer:' + e); }", "ret,outer:R")]
    [InlineData("function f() { var n = 0; for (var i = 0; i < 50; i++) { try { for (var x of it('throw')) { try { if (x === 2) break; n++; } catch (e) { return 'inner'; } } } catch (e) { n += 100; } } return n; } log = [f()]", "5100")]
    [InlineData("function* g() { for (var x of it('throw')) { try { yield x; } catch (e) { log.push('inner:' + e); } } } var i = g(); i.next(); try { i.return(5); } catch (e) { log.push('outer:' + e); } log.push(i.next().done)", "ret,outer:R,true")]
    [InlineData("function* g() { for (var x of it('')) { try { yield x; } catch (e) { log.push('inner:' + e); } } } var i = g(); i.next(); log.push(i.return(5).value); log.push(i.next().done)", "ret,5,true")]
    [InlineData("function* g() { for (var x of it('throw')) { try { yield x; } catch (e) { log.push('inner:' + e); } } } var i = g(); i.next(); log.push(i.throw('T').value); try { i.return(5); } catch (e) { log.push('outer:' + e); }", "inner:T,1,ret,outer:R")]
    [InlineData("function* g() { try { for (var x of it('throw')) { try { yield x; } catch (e) { log.push('inner:' + e); } } } catch (e) { log.push('mid:' + e); yield 'm'; } } var i = g(); i.next(); log.push(i.return(5).value, i.next().done)", "ret,mid:R,m,true")]
    [InlineData("function* g() { for (var x of it('throw')) { try { yield* [1, 2]; } catch (e) { log.push('inner:' + e); } } } var i = g(); i.next(); try { i.return(5); } catch (e) { log.push('outer:' + e); }", "ret,outer:R")]
    [InlineData("function* g() { for (var x of it('')) { try { yield* it('throw'); } catch (e) { log.push('inner:' + e); return 9; } } } var i = g(); i.next(); log.push(i.return(5).value)", "ret,inner:R,ret,9")]
    [InlineData("function* g() { var a; try { [a = yield] = it('throw'); } catch (e) { log.push('mid:' + e); } } var i = g(); i.next()", "ret,mid:R")]
    [InlineData("var o = { [Symbol.iterator]() { return { next() { return { done: false, value: undefined }; }, return() { log.push('ret'); throw 'R'; } }; } }; function* g() { for (var q of it('throw')) { try { var a; [a = yield 1] = o; } catch (e) { log.push('inner:' + e); break; } } } var i = g(); i.next(); try { i.return(5); } catch (e) { log.push('outer:' + e); }", "ret,inner:R,ret,outer:R")]
    [InlineData("try { for (var x of it('')) { try { var [a] = it('throw'); } catch (e) { log.push('inner:' + e); break; } } } catch (e) { log.push('outer:' + e); }", "ret,inner:R,ret")]
    [InlineData("function* g() { for (var [a = yield] of [it2()]) { } } function it2() { return { [Symbol.iterator]() { return { next() { return { done: false }; }, return() { throw 'R'; } }; } }; } var i = g(); i.next(); try { i.return(1); } catch (e) { log.push('outer:' + e); }", "outer:R")]
    [InlineData("(async () => { try { for await (var x of ait('throw')) { try { break; } catch (e) { log.push('inner:' + e); } } } catch (e) { log.push('outer:' + e); } })()", "ret,outer:R")]
    [InlineData("var o = { [Symbol.asyncIterator]() { return { next() { return { value: 1, done: false }; }, return() { return Promise.reject('R'); } }; } }; (async () => { try { for await (var x of o) { try { break; } catch (e) { log.push('inner:' + e); } } } catch (e) { log.push('outer:' + e); } })()", "outer:R")]
    [InlineData("(async () => { try { for await (var x of ait('obj')) { try { return 1; } catch (e) { log.push('inner:' + e.name); } } } catch (e) { log.push('outer:' + e.name); } })()", "ret,outer:TypeError")]
    [InlineData("(async () => { for await (var x of ait('throw')) { try { return 1; } catch (e) { log.push('inner:' + e); } } })().then(v => log.push('v:' + v), e => log.push('e:' + e))", "ret,e:R")]
    [InlineData("(async () => { for (var x of it('throw')) { try { await 1; return await 2; } catch (e) { log.push('inner:' + e); } } })().then(v => log.push('v:' + v), e => log.push('e:' + e))", "ret,e:R")]
    [InlineData("async function* g() { for await (var x of ait('throw')) { try { yield x; } catch (e) { log.push('inner:' + e); } } } var i = g(); i.next().then(() => i.return(5)).then(v => log.push('v:' + v.value), e => log.push('e:' + e))", "ret,e:R")]
    [InlineData("async function* g() { for await (var x of ait('')) { try { yield x; } catch (e) { log.push('inner:' + e); break; } } } var i = g(); i.next().then(() => i.return(Promise.reject('P'))).then(v => log.push('v:' + v.value), e => log.push('e:' + e))", "inner:P,ret,v:undefined")]
    [InlineData("try { for (using r of [{ [Symbol.dispose]() { log.push('d'); throw 'D'; } }]) { try { break; } catch (e) { log.push('inner:' + e); } } } catch (e) { log.push('outer:' + e); }", "d,outer:D")]
    [InlineData("try { for (var x of it('throw')) { try { using r = { [Symbol.dispose]() { log.push('d'); } }; break; } catch (e) { log.push('inner:' + e); } } } catch (e) { log.push('outer:' + e); }", "d,ret,outer:R")]
    [InlineData("try { for (var x of it('throw')) { try { using r = { [Symbol.dispose]() { log.push('d'); throw 'D'; } }; break; } catch (e) { log.push('inner:' + e); if (x === 1) break; } } } catch (e) { log.push('outer:' + e); }", "d,inner:D,d,inner:D,ret,outer:R")]
    [InlineData("(async () => { try { for (var x of it('throw')) { try { await using r = { [Symbol.asyncDispose]() { log.push('d'); } }; return 1; } catch (e) { log.push('inner:' + e); } } } catch (e) { log.push('outer:' + e); } })()", "d,ret,outer:R")]
    public void IteratorClosedByAJump_ErrorsAreThrownOutsideOfTheLoop(string code, string expected)
    {
        const string Helpers = """
            function make(m, symbol) {
              return {
                i: 0,
                [symbol]() { return this; },
                next() { return { value: this.i, done: this.i++ > 5 }; },
                get return() {
                  if (m === 'get') throw 'G';
                  return () => { log.push('ret'); if (m === 'throw') throw 'R'; return m === 'obj' ? 1 : {}; };
                },
              };
            }
            function it(m) { return make(m, Symbol.iterator); }
            function ait(m) { return make(m, Symbol.asyncIterator); }
            var log = [];

            """;
        foreach (var options in (JsEngineOptions[])[new() { EnableCompilation = false }, new() { CompilationThreshold = 1 }, new() { CompilationThreshold = 10 }])
        {
            using var engine = new JsEngine(options);
            var realm = engine.CreateRealm();
            realm.Execute(Helpers + code);
            engine.RunJobs();
            Assert.Equal(expected, realm.Evaluate("log.join()").AsString());
        }
    }

    // The table of the handlers grows with the number of jumps, not with the number of jumps times the nested try blocks
    [Fact]
    public void IteratorClosedByAJump_ManyJumpsInNestedTryBlocks()
    {
        const int Depth = 100;
        const int Jumps = 300;
        var builder = new StringBuilder("var calls = 0; function f(n) { for (var x of { [Symbol.iterator]() { return { next() { return { done: false, value: 1 }; }, return() { calls++; throw 'R'; } }; } }) { ");
        builder.Insert(builder.Length, "try { ", Depth);
        for (var i = 0; i < Jumps; i++)
        {
            builder.Append("if (n === ").Append(i).Append(") ").Append(i % 2 == 0 ? "break; " : "return 1; ");
        }

        builder.Insert(builder.Length, "} catch { return 'caught'; } ", Depth);
        builder.Append("} }");
        var source = new SourceText(builder.ToString(), "script.js");
        var function = ((FunctionDeclaration)JsParser.ParseScript(source, ParserOptions.Script).Body[1]).Function;

        // The return statements of the catch blocks leave the loop too
        Assert.HasCount(1 + Depth + Jumps + Depth, CodeGenerator.CompileDynamicFunction(function, source).Handlers);

        builder.Append(" var r = []; for (var n = 0; n < " + Jumps + "; n++) { try { r.push(f(n)); } catch (e) { r.push(e); } } calls + ':' + [...new Set(r)].join()");
        Assert.Equal("300:R", Run(builder.ToString()));
    }

    // IsIdentifierRef of a parenthesized expression is false: it does not name an anonymous function
    [Theory]
    [InlineData("var a; [(a) = function () {}] = []; a.name", "")]
    [InlineData("var a; ({ x: (a) = () => {} } = {}); a.name", "")]
    [InlineData("var a; ({ x: ((a)) = class {} } = {}); a.name", "")]
    [InlineData("var a; [[(a) = class {}]] = [[]]; a.name", "")]
    [InlineData("var a; [{ x: [(a) = () => {}] }] = [{ x: [] }]; a.name", "")]
    [InlineData("var a; for ([(a) = () => {}] of [[]]); a.name", "")]
    [InlineData("var a; for ({ x: (a) = () => {} } of [[]]); a.name", "")]
    [InlineData("var a; for ((a) of [() => {}]); a.name", "")]
    [InlineData("var a; [/* c */ (a) = () => {}] = []; Object.hasOwn(a, 'name') + a.name", "true")]
    [InlineData("var a; [(a) = class { static name = 'n'; }] = []; a.name", "n")]
    [InlineData("with ({ q: 1 }) { [(q) = () => {}] = []; q.name }", "")]
    [InlineData("var a; (a) = () => {}; a.name", "")]
    [InlineData("var a; (a) ??= () => {}; a.name", "")]
    [InlineData("var a; (a) ||= class {}; a.name", "")]
    [InlineData("var a = 1; (a) &&= function () {}; a.name", "")]
    [InlineData("var a; a ??= () => {}; a.name", "a")]
    [InlineData("var a; [/* c */ a = () => {}] = []; a.name", "a")]
    [InlineData("var a; [a = (() => {})] = []; a.name", "a")]
    [InlineData("var a, b; ({ a = class {}, x: b = function () {} } = {}); a.name + b.name", "ab")]
    [InlineData("var a, b; [a = () => {}, ...[(b) = () => {}]] = []; a.name + '|' + b.name", "a|")]
    [InlineData("with ({ q: 1 }) { [q = () => {}] = []; q.name }", "q")]
    [InlineData("(({ a = () => {}, b: c = () => {} }, [d = () => {}], e = class {}) => a.name + c.name + d.name + e.name)({}, [])", "acde")]
    public void AnonymousFunctionName_ParenthesizedTarget(string code, string expected)
    {
        Assert.Equal(expected, Run(code));
    }

    // Code nested too deeply for the stack is a RangeError for the script that compiles it, like in V8
    [Theory]
    [InlineData("function f() { return eval('f()'); } f()")]
    [InlineData("function f() { return (0, eval)('f()'); } f()")]
    [InlineData("function f() { return new Function('return f()')(); } f()")]
    [InlineData("function f() { return eval('(() => { with ({}) { return [f()]; } })()'); } f()")]
    [InlineData("eval('('.repeat(100000) + '1' + ')'.repeat(100000))")]
    [InlineData("new Function('return ' + '('.repeat(100000) + '1' + ')'.repeat(100000))")]
    [InlineData("eval('class A extends '.repeat(100000) + 'null' + '{}'.repeat(100000))")]
    [InlineData("new Function('class A extends '.repeat(100000) + 'null' + '{}'.repeat(100000))")]
    public void RecursiveCompilation_RangeError(string code)
    {
        var script = "var r; try { " + code + "; r = 'no error'; } catch (e) { r = (e instanceof RangeError) + ':' + e.name + ': ' + e.message; } r";
        Assert.Equal(("true:RangeError: Maximum call stack size exceeded", null), RunOnThread(script, maxStackSize: 1024 * 1024));
    }

    [Theory]
    [InlineData("eval('(')")]
    [InlineData("new Function('(')")]
    [InlineData("new ShadowRealm().evaluate('(')")]
    public void InvalidDynamicCode_SyntaxError(string code)
    {
        Assert.Equal("SyntaxError", Run("var r; try { " + code + "; } catch (e) { r = e.constructor.name; } r"));
    }

    private static (string? Result, Exception? Error) RunOnThread(string code, int maxStackSize)
    {
        string? result = null;
        Exception? error = null;
        var thread = new Thread(() =>
        {
            try
            {
                using var engine = new JsEngine();
                result = engine.ToString(engine.CreateRealm().Execute(code));
            }
            catch (Exception ex)
            {
                error = ex;
            }
        }, maxStackSize);
        thread.Start();
        thread.Join();
        return (result, error);
    }

    // The interpreter pushes the frame of the function called through a bound function, call, apply or Reflect.apply
    [Theory]
    [InlineData("f.call('t', 1, 2)", "t;1,2")]
    [InlineData("f.call()", "undefined;")]
    [InlineData("f.apply('t', [1, 2])", "t;1,2")]
    [InlineData("f.apply('t')", "t;")]
    [InlineData("f.apply('t', null)", "t;")]
    [InlineData("f.apply('t', { length: 2, 1: 3 })", "t;,3")]
    [InlineData("f.apply('t', [1, 2, 3, 4, 5, 6, 7, 8, 9, 10])", "t;1,2,3,4,5,6,7,8,9,10")]
    [InlineData("Reflect.apply(f, 't', [1, 2])", "t;1,2")]
    [InlineData("f.bind('t')(1)", "t;1")]
    [InlineData("f.bind('t', 1).bind('u', 2)(3)", "t;1,2,3")]
    [InlineData("f.bind('t', 1).call('u', 2)", "t;1,2")]
    [InlineData("f.call.call(f, 't', 1)", "t;1")]
    [InlineData("f.call.call(f.call, f, 't', 1)", "t;1")]
    [InlineData("f.call.apply(f, ['t', 1])", "t;1")]
    [InlineData("f.apply.apply(f, ['t', [1, 2]])", "t;1,2")]
    [InlineData("f.apply.call(f, 't', [1, 2])", "t;1,2")]
    [InlineData("Reflect.apply(f.apply, f, ['t', [1, 2]])", "t;1,2")]
    [InlineData("f.call.bind(f)('t', 1)", "t;1")]
    [InlineData("f.call(...['t', 1, 2])", "t;1,2")]
    [InlineData("f.bind('t')(...[1, 2])", "t;1,2")]
    [InlineData("sloppy.call(null)", "true")]
    [InlineData("sloppy.bind(1)()", "false")]
    [InlineData("((a, b) => a + b).call(null, 1, 2)", "3")]
    [InlineData("Math.max.apply(null, [1, 3, 2])", "3")]
    [InlineData("Math.max.bind(null, 5).call(null, 4)", "5")]
    [InlineData("(function* () { yield 1; }).call(null).next().value", "1")]
    [InlineData("fail.call(null)", "Error: fail")]
    [InlineData("f.apply(null, 1)", "TypeError: CreateListFromArrayLike called on non-object")]
    [InlineData("f.apply(null, { get length() { throw new RangeError('length'); } })", "RangeError: length")]
    [InlineData("f.call.call(1)", "TypeError: Function.prototype.call was called on a value that is not a function")]
    [InlineData("f.apply.call({})", "TypeError: Function.prototype.apply was called on a value that is not a function")]
    [InlineData("Reflect.apply(1)", "TypeError: Reflect.apply target is not a function")]
    [InlineData("const a = [f.apply]; a.push(a); f.apply.apply(f.apply, a)", "RangeError: Maximum call stack size exceeded")]
    public void ForwardedCalls(string code, string expected)
    {
        var body = code.StartsWith("const a", StringComparison.Ordinal) ? code.Replace("f.apply.apply(f.apply, a)", "return f.apply.apply(f.apply, a)", StringComparison.Ordinal) : "return " + code;
        Assert.Equal(expected, Run($$"""
            function f() { "use strict"; return this + ";" + Array.from(arguments).join(); }
            function sloppy() { return this === globalThis; }
            function fail() { throw new Error("fail"); }
            function run() { try { {{body}}; } catch (e) { return String(e); } }
            for (let i = 0; i < 5; i++) run();
            run();
            """));
    }

    [Theory]
    [InlineData("new Bound(3)", "Base;1,2,3")]
    [InlineData("new (Bound.bind(null, 4))(3)", "Base;1,2,4,3")]
    [InlineData("Reflect.construct(Bound, [3], Other)", "Other;1,2,3")]
    [InlineData("new Derived(1)", "Derived;1")]
    [InlineData("new Many()", "Many;1,2,3,4,5")]
    [InlineData("new Spread(1, 2)", "Spread;1,2")]
    [InlineData("new Default(1, 2)", "Default;1,2")]
    [InlineData("new OfBound(3)", "OfBound;1,2,3")]
    [InlineData("new Arrow(3)", "Arrow;3")]
    [InlineData("new OfArray(3).length", "3")]
    [InlineData("new Primitive()", "TypeError: Derived constructors may only return object or undefined")]
    [InlineData("new Twice()", "ReferenceError: Super constructor may only be called once")]
    [InlineData("new Missing()", "ReferenceError: Must call super constructor in derived class before accessing 'this' or returning from derived constructor")]
    [InlineData("new Caught()", "Caught;caught fail")]
    [InlineData("new OfNull()", "TypeError: Super constructor  of anonymous class is not a constructor")]
    public void ForwardedConstructs(string code, string expected)
    {
        Assert.Equal(expected, Run($$"""
            class Base { constructor(...args) { if (args[0] === "fail") throw new Error("fail"); this.text = new.target.name + ";" + args.join(); } toString() { return this.text; } }
            class Other extends Base { }
            const Bound = Base.bind(null, 1).bind(null, 2);
            class Derived extends Base { constructor(a) { super(a); } }
            class Many extends Base { constructor() { super(1, 2, 3, 4, 5); } }
            class Spread extends Base { constructor(...args) { super(...args); } }
            class Default extends Base { }
            const boundParent = Base.bind(null, 1, 2);
            boundParent.prototype = Base.prototype;
            class OfBound extends boundParent { constructor(a) { super(a); } }
            class Arrow extends Base { constructor(a) { (() => super(a))(); } }
            class OfArray extends Array { constructor(a) { super(a); } }
            class Primitive extends Base { constructor() { super(); return 1; } }
            class Twice extends Base { constructor() { super(); super(); } }
            class Missing extends Base { constructor() { } }
            class Caught extends Base { constructor() { try { super("fail"); } catch (e) { super("caught " + e.message); } } }
            class OfNull extends null { constructor() { super(); } }
            function run() { try { return String({{code}}); } catch (e) { return String(e); } }
            for (let i = 0; i < 5; i++) run();
            run();
            """));
    }

    // A strict function called through another one stays on the stack during its tail call, and the caller is located at the
    // call: the traces do not depend on the compilation
    [Theory]
    [InlineData("return tail.call(null, 1) + ''", 3, 13)]
    [InlineData("return tail.apply(null, []) + ''", 3, 13)]
    [InlineData("return tail.call(...[null, 1]) + ''", 3, 13)]
    [InlineData("return Reflect.apply(tail, null, []) + ''", 3, 16)]
    [InlineData("return bound(1, 2) + ''", 3, 8)]
    [InlineData("return new Bound(1, 2) + ''", 3, 12)]
    [InlineData("return new Derived(1, 2) + ''", 3, 12)]
    public void ForwardedCalls_StackTrace(string code, int line, int column)
    {
        var stack = Run($$"""
            function trace() { return new Error().stack; } function tail() { "use strict"; return trace(); } class Base { constructor() { this.trace = trace(); } toString() { return this.trace; } }
            function run() {
            {{code}};
            }
            class Derived extends Base { constructor(a, b) { super(a, b); } }
            const bound = tail.bind(null), Bound = Base.bind(null);
            for (let i = 0; i < 5; i++) run();
            run();
            """);
        Assert.Contains($"at run (<anonymous>:{line}:{column})", stack);
        Assert.Contains(code.Contains("new", StringComparison.Ordinal) ? "Base" : "at tail (", stack);
    }

    // The built-in functions return their frequent errors to the interpreter, and throw them to the other callers (a proxy): the
    // message, the stack and the handler that catches the error are the same, and the function runs once
    [Theory]
    [InlineData("f(text('{a'))", "JSON.parse", "SyntaxError: Expected property name or '}' in JSON at position 1 (line 1 column 2)")]
    [InlineData("f(...[text('[1,'), v => v])", "JSON.parse", "SyntaxError: Unexpected end of JSON input")]
    [InlineData("f.call(null, text('tru'))", "JSON.parse", "SyntaxError: Unexpected end of JSON input")]
    [InlineData("Reflect.apply(f, null, [text('\"\\\\q\"')])", "JSON.parse", "SyntaxError: Bad escaped character in JSON at position 2 (line 1 column 3)")]
    [InlineData("f(text('{}'))", "JSON.rawJSON", "SyntaxError: Unexpected token '{' in JSON at position 0 (line 1 column 1)")]
    [InlineData("f(text('a%'))", "decodeURIComponent", "URIError: URI malformed")]
    [InlineData("f(text('\\uD800'))", "encodeURI", "URIError: URI malformed")]
    [InlineData("f(text('1x'))", "BigInt", "SyntaxError: Cannot convert 1x to a BigInt")]
    [InlineData("new f(text('('))", "RegExp", "SyntaxError: Invalid regular expression: /(/: Unterminated group")]
    [InlineData("new f(...[text('a'), 'gg'])", "RegExp", "SyntaxError: Invalid regular expression flags 'gg'")]
    [InlineData("new f(text(''), -1), new Array(-1)", "Array", "RangeError: Invalid array length")]
    [InlineData("f.apply(text('a'), [-1])", "String.prototype.repeat", "RangeError: Invalid count value: -1")]
    [InlineData("f(Object.freeze({}), text('x'), {})", "Object.defineProperty", "TypeError: Cannot redefine property: x")]
    [InlineData("new f(text('1'))", "JSON.parse", "TypeError: f is not a constructor")]
    public void BuiltinErrors_SameErrorWhenReturnedAndThrown(string code, string function, string expected)
    {
        var result = Run($$"""
            let conversions = 0;
            const text = value => ({ toString() { conversions++; return value; } });
            const identity = value => value;
            const describe = e => e.name + ": " + e.message + "\n" + e.stack.split("\n").slice(-4).join("\n");
            function handled(f) { let before = "local"; try { identity([before, identity(1), {{code}}]); } catch (e) { return before + describe(e); } }
            function nested(f) { return {{code}}; }
            function caller(f) { let before = 1; before += nested(f); return before; }
            function finallyBlock(f) { let log = ""; try { try { caller(f); } finally { log += "finally"; } } catch (e) { return log + describe(e); } }
            function* generator(f) { try { yield {{code}}; } catch (e) { yield describe(e); } }
            class Field { constructor(f) { this.value = {{code}}; } }
            function construct(f) { try { return new Field(f); } catch (e) { return describe(e); } }
            const run = f => { conversions = 0; const results = []; for (let i = 0; i < 4; i++) { results.push(handled(f), finallyBlock(f), [...generator(f)].join(), construct(f)); } return results.join("\n") + conversions; };
            const native = {{function}};
            const [returned, thrown] = [native, new Proxy(native, {})].map(f => run(f));
            returned === thrown ? native && handled(native).slice("local".length).split("\n")[0] : returned + "\n---\n" + thrown;
            """);
        Assert.Equal(expected, result);
    }

    [Theory]
    [InlineData("JSON.parse('{a')", "SyntaxError: Expected property name or '}' in JSON at position 1 (line 1 column 2)")]
    [InlineData("JSON.parse.call(null, '{a')", "SyntaxError: Expected property name or '}' in JSON at position 1 (line 1 column 2)")]
    [InlineData("new Array(-1)", "RangeError: Invalid array length")]
    [InlineData("new JSON.parse('1')", "TypeError: JSON.parse is not a constructor")]
    [InlineData("new (class extends Array { constructor() { super(-1); } })()", "RangeError: Invalid array length")]
    public void BuiltinErrors_Uncaught(string code, string expected)
    {
        foreach (var options in (JsEngineOptions[])[new() { EnableCompilation = false }, new() { CompilationThreshold = 1 }])
        {
            using var engine = new JsEngine(options);
            var realm = engine.CreateRealm();
            for (var i = 0; i < 3; i++)
            {
                var exception = Assert.Throws<JsException>(() => realm.Execute($$"""
                    function f() {
                      return [{{code}}];
                    }
                    f();
                    """, "script.js"));
                Assert.Equal(expected, exception.Message);
                Assert.Equal(2, exception.Location?.Line);
                Assert.Contains("at f (script.js:2:", exception.ToString());
            }

            // A host that calls the function gets the exception too, and the engine is still usable
            Assert.Throws<JsException>(() => engine.Call(realm.Execute("f"), JsValue.Undefined));
            Assert.Equal(3, realm.Execute("JSON.parse('3')").AsNumber());
        }
    }

    // On .NET 10, a garbage collection can end the process when the method that is throwing has many calls
    // (https://github.com/dotnet/runtime/issues/138328): the dispatch loop calls a method that throws
    [Fact]
    public void Execute_DoesNotContainThrowInstruction()
    {
        var method = typeof(JsInterpreter).GetMethod("Execute", BindingFlags.Static | BindingFlags.NonPublic)!;
        var opCodes = GetOpCodes(method);

        Assert.Contains(IlOpCodes.Switch, opCodes);
        Assert.DoesNotContain(IlOpCodes.Throw, opCodes);
        Assert.DoesNotContain(IlOpCodes.Rethrow, opCodes);
    }

    private static List<IlOpCode> GetOpCodes(MethodInfo method)
    {
        var opCodesByValue = typeof(IlOpCodes).GetFields(BindingFlags.Static | BindingFlags.Public)
            .Select(field => (IlOpCode)field.GetValue(null)!)
            .ToDictionary(opCode => opCode.Value);

        var il = method.GetMethodBody()!.GetILAsByteArray()!;
        var result = new List<IlOpCode>();
        var position = 0;
        while (position < il.Length)
        {
            int value = il[position++];
            if (value == 0xFE)
            {
                value = (value << 8) | il[position++];
            }

            var opCode = opCodesByValue[unchecked((short)value)];
            result.Add(opCode);
            position += opCode.OperandType switch
            {
                IlOperandType.InlineNone => 0,
                IlOperandType.ShortInlineBrTarget or IlOperandType.ShortInlineI or IlOperandType.ShortInlineVar => 1,
                IlOperandType.InlineVar => 2,
                IlOperandType.InlineI8 or IlOperandType.InlineR => 8,
                IlOperandType.InlineSwitch => 4 + (4 * BitConverter.ToInt32(il, position)),
                _ => 4,
            };
        }

        return result;
    }
}
