using System.Collections.Concurrent;
using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.Globalization;
using System.Numerics;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text;
using Meziantou.Framework.JavaScriptEngine.Compiler;
using Meziantou.Framework.JavaScriptEngine.Parsing;
using Meziantou.Framework.JavaScriptEngine.Samples;
using Meziantou.Framework.JavaScriptEngine.Text;

namespace Meziantou.Framework.JavaScriptEngine.Tests;

public sealed class JsEngineTests
{
    [Fact]
    public void CreateAndDispose()
    {
        using var engine = new JsEngine();
        Assert.NotNull(engine);
    }

    // The intrinsics are created on first use: the changes a script made before must not be observable
    [Theory]
    [InlineData("Object.prototype.toString = () => 'changed'; Array.prototype.toString.call({ join: 1 })", "[object Object]")]
    [InlineData("Object.prototype.toString = () => 'changed'; Array.prototype.join = 1; String([])", "[object Array]")]
    [InlineData("Object.setPrototypeOf(Array.prototype, null); [1, 2].map(x => x * 2).join()", "2,4")]
    [InlineData("Object.freeze(Array.prototype); [1, 2].map(x => x * 2).join()", "2,4")]
    [InlineData("Object.freeze(Function.prototype); (function () {}).call.name", "call")]
    [InlineData("Object.preventExtensions(Object.prototype); ({}).hasOwnProperty.name + Object.keys({ a: 1 })", "hasOwnPropertya")]
    [InlineData("for (const k of ['constructor', 'next', 'name', 'length', 'prototype']) Object.defineProperty(Object.prototype, k, { set() { throw k; }, get() { throw k; } }); new Map().size + [1].constructor.name", "0Array")]
    [InlineData("Object.prototype.name = 'changed'; try { null.x; } catch (e) { e.name; }", "TypeError")]
    [InlineData("Object.getOwnPropertyNames(Error.prototype).join()", "constructor,name,message,toString,stack")]
    [InlineData("delete Array.prototype.map; typeof [].map", "undefined")]
    [InlineData("Array.prototype[1] = 'a'; [0, , 2].join()", "0,a,2")]
    [InlineData("Array.prototype[Symbol.iterator] = function* () { yield 'changed'; }; [...[1]].join()", "changed")]
    [InlineData("Array = null; [1].constructor.name", "Array")]
    [InlineData("var Object = 1; ({}).constructor.name", "Object")]
    [InlineData("delete globalThis.Error; try { null.x; } catch (e) { Object.getPrototypeOf(e.constructor).name; }", "Error")]
    [InlineData("parseInt === Number.parseInt && parseFloat === Number.parseFloat", "true")]
    [InlineData("Object.getPrototypeOf(Int8Array.prototype).toString === Array.prototype.toString", "true")]
    public void LazyIntrinsics_CreationIsNotObservable(string code, string expected)
    {
        using var engine = new JsEngine();
        Assert.Equal(expected, engine.CreateRealm().Execute(code).ToString());

        // The intrinsics are created before the script runs
        var realm = engine.CreateRealm();
        realm.Execute("for (const name of Object.getOwnPropertyNames(globalThis)) globalThis[name]; [].x; ''.x; ({}).x; (() => {}).x;");
        Assert.Equal(expected, realm.Execute(code).ToString());
    }

    // The arrays of RegExp.prototype.exec get their named properties at once: they must be the properties CreateDataProperty creates
    [Theory]
    [InlineData("Reflect.ownKeys(/(a)(b)?/.exec('xa')).join()", "0,1,2,length,index,input,groups")]
    [InlineData("Reflect.ownKeys(/(a)/d.exec('a')).join()", "0,1,length,index,input,groups,indices")]
    [InlineData("const m = /(a)/d.exec('xa'); [m.index, m.input, m.groups, m.indices.join('|'), Object.getPrototypeOf(m) === Array.prototype, Array.isArray(m)].join()", "1,xa,,1,2|1,2,true,true")]
    [InlineData("const m = /a/.exec('a'); ['index', 'input', 'groups'].map(k => JSON.stringify(Object.getOwnPropertyDescriptor(m, k))).join('|')", """{"value":0,"writable":true,"enumerable":true,"configurable":true}|{"value":"a","writable":true,"enumerable":true,"configurable":true}|{"writable":true,"enumerable":true,"configurable":true}""")]
    [InlineData("const m = /a/.exec('ba'); m.index = 5; delete m.input; m.extra = 1; Object.defineProperty(m, 'groups', { value: 2, enumerable: false }); const n = /a/.exec('ba'); [m.index, 'input' in m, m.extra, m.groups, Object.keys(m).join('|'), n.index, n.input, 'extra' in n, Object.keys(n).join('|')].join()", "5,false,1,2,0|index|extra,1,ba,false,0|index|input|groups")]
    [InlineData("const m = /(?<y>\\d+)-(?<m>\\d+)/.exec('2024-05'); const g = m.groups; [Object.getPrototypeOf(g), Reflect.ownKeys(g).join(), g.y, g.m, JSON.stringify(Object.getOwnPropertyDescriptor(g, 'y'))].join('|')", """|y,m|2024|05|{"value":"2024","writable":true,"enumerable":true,"configurable":true}""")]
    [InlineData("const re = /(?<y>\\d+)-(?<m>\\d+)/; const a = re.exec('1-2').groups; a.z = 3; delete a.y; const b = re.exec('3-4').groups; [Reflect.ownKeys(a).join(), Reflect.ownKeys(b).join(), b.y, b.m].join('|')", "m,z|y,m|3|4")]
    [InlineData("const re = /(?:(?<a>x)|(?<b>y)(?<a>z))/; [re.exec('x'), re.exec('yz')].map(m => Reflect.ownKeys(m.groups).map(k => k + '=' + m.groups[k]).join()).join('|')", "a=x,b=undefined|a=z,b=y")]
    [InlineData("const re = /(?:(?<a>x)|(?<a>y))(?<b>z)?/d; const m = re.exec('y'); [Reflect.ownKeys(m.groups).join(), m.groups.a, m.groups.b, Reflect.ownKeys(m.indices.groups).join(), m.indices.groups.a.join('-'), m.indices.groups.b].join('|')", "a,b|y||a,b|0-1|")]
    [InlineData("const re = /(?<a>x)/; re.exec('x'); re.compile('(?<b>y)(?<c>z)'); const g = re.exec('yz').groups; Reflect.ownKeys(g).map(k => k + '=' + g[k]).join()", "b=y,c=z")]
    [InlineData("const names = Array.from({ length: 70 }, (_, i) => 'g' + i); const re = new RegExp(names.map(n => '(?<' + n + '>.)').join('')); const g = re.exec('x'.repeat(70)).groups; [Reflect.ownKeys(g).join() === names.join(), g.g0, g.g69].join()", "true,x,x")]
    [InlineData("'2024-05'.replace(/(?<y>\\d+)-(?<m>\\d+)/, (...args) => { const g = args.at(-1); return Reflect.ownKeys(g).join() + ':' + g.m + '/' + g.y; })", "y,m:05/2024")]
    [InlineData("'xz'.replace(/(?:(?<a>x)|(?<a>y))(?<b>z)/, '$<b>$<a>')", "zx")]
    [InlineData("[...'a1b2'.matchAll(/(?<l>[a-z])(?<d>\\d)/g)].map(m => m.index + m.groups.l + m.groups.d + m.input).join()", "0a1a1b2,2b2a1b2")]
    [InlineData("const s = 'ab'.repeat(40) + 'c'.repeat(40); const m = /c+/.exec(s); m.input === s && m.index === 80", "true")]
    [InlineData("const m = /1/.exec(1); [m.input, typeof m.input].join()", "1,string")]
    public void RegExpExec_MatchResult(string code, string expected)
    {
        using var engine = new JsEngine();
        Assert.Equal(expected, engine.CreateRealm().Execute(code).ToString());
    }

    // The programs of the patterns are shared by the engines, the shapes of the groups objects are not
    [Fact]
    public void RegExpExec_GroupsInSeveralEngines()
    {
        const string Code = "const re = /(?<y>\\d+)-(?<m>\\d+)/; const g = re.exec('1-2').groups; g.z = 0; Reflect.ownKeys(re.exec('3-4').groups).join() + '|' + Reflect.ownKeys(g).join()";
        using var engine1 = new JsEngine();
        using var engine2 = new JsEngine();
        Assert.Equal("y,m|y,m,z", engine1.CreateRealm().Execute(Code).ToString());
        Assert.Equal("y,m|y,m,z", engine2.CreateRealm().Execute(Code).ToString());
        Assert.Equal("y,m|y,m,z", engine1.CreateRealm().Execute(Code).ToString());
    }

    [Fact]
    public void GlobalObject_ChangesDoNotAffectTheOtherRealms()
    {
        using var engine = new JsEngine();
        var realm = engine.CreateRealm();
        var other = engine.CreateRealm();
        const string Names = "Object.getOwnPropertyNames(globalThis).join()";
        var names = other.Execute(Names).AsString();
        Assert.Equal(names, realm.Execute(Names).AsString());

        // Deletions, then more properties than the copy of the template has room for, then a removal of half of them
        realm.Execute("for (const name of Object.getOwnPropertyNames(globalThis)) if (/^[A-Z]/.test(name)) delete globalThis[name]; for (let i = 0; i < 300; i++) globalThis['added' + i] = i; for (let i = 0; i < 300; i += 2) delete globalThis['added' + i]");
        Assert.Equal("undefined,undefined,299,function", realm.Execute("[typeof Map, typeof added0, added299, typeof parseInt].join()").AsString());

        Assert.Equal(names, other.Execute(Names).AsString());
        Assert.Equal("function,undefined,0", other.Execute("[typeof Map, typeof added299, new Map().size].join()").AsString());
        Assert.Equal(names, engine.CreateRealm().Execute(Names).AsString());
        Assert.Equal("true", other.Execute("Object.getOwnPropertyNames(globalThis).every(name => Object.hasOwn(globalThis, name))").ToString());
    }

    [Fact]
    public void GlobalObject_RemoveTheBuiltIns()
    {
        using var engine = new JsEngine();
        var realm = engine.CreateRealm();
        realm.Execute("for (const name of Reflect.ownKeys(this)) delete this[name]");
        using (engine.Enter())
        {
            Assert.Equal(["Infinity", "NaN", "undefined"], realm.GlobalObject.GetOwnPropertyKeys().Select(key => key.AsString()));
            realm.GlobalObject.ReserveProperties(200);
            Assert.True(realm.GlobalObject.SetProperty("a", 1));
        }

        Assert.Equal(1, realm.Execute("a").AsNumber());
        Assert.Equal("function", engine.CreateRealm().Execute("typeof Object").AsString());
    }

    [Fact]
    public void ObjectOperations()
    {
        using var engine = new JsEngine();
        var realm = engine.CreateRealm();
        using var scope = engine.Enter();
        var obj = realm.CreateObject();
        Assert.True(obj.SetProperty("a", 1));
        Assert.True(obj.DefineProperty("b", JsPropertyDescriptor.Data(2, writable: false)));
        Assert.False(obj.SetProperty("b", 3));
        Assert.Equal(2, obj.GetProperty("b").AsNumber());
        Assert.True(obj.TryGetOwnProperty("b", out var descriptor));
        Assert.True(descriptor.IsDataDescriptor);
        Assert.False(descriptor.Writable);
        Assert.True(obj.ContainsProperty("toString"));
        Assert.Equal(["a", "b"], obj.GetOwnPropertyKeys().Select(key => key.AsString()));
        Assert.True(obj.DeleteProperty("a"));
        Assert.Same(realm.ObjectPrototype, obj.GetPrototype());
        Assert.True(obj.SetPrototype(null));
        Assert.Null(obj.GetPrototype());

        realm.GlobalObject.SetProperty("obj", obj);
        Assert.Equal("undefined,2", realm.Execute("String(obj.a) + ',' + obj.b").AsString());
    }

    [Fact]
    public void GetOwnPropertyKeys_SnapshotInTheOrderOfTheSpecification()
    {
        using var engine = new JsEngine();
        var realm = engine.CreateRealm();
        using var scope = engine.Enter();

        // Elements in the dense storage (0, 1, 10) and in the property table (5, 3)
        var array = realm.Execute("const a = [0, 1]; a[10] = 10; Object.defineProperty(a, 5, { value: 5, enumerable: true }); a[3] = 3; a.x = 'x'; a[Symbol.iterator] = null; a").AsObject();
        var keys = array.GetOwnPropertyKeys();
        Assert.Equal(["0", "1", "3", "5", "10", "length", "x"], keys.Where(key => key.IsString).Select(key => key.AsString()));
        Assert.True(keys[^1].IsSymbol);
        Assert.True(array.SetProperty("y", 1));
        Assert.Equal(8, keys.Count);

        var host = new CallableHostObject(realm.ObjectPrototype);
        Assert.True(host.SetProperty("b", 1));
        Assert.True(host.SetProperty("0", 2));
        Assert.True(host.SetProperty("a", 3));
        Assert.Equal(["0", "b", "a"], host.GetOwnPropertyKeys().Select(key => key.AsString()));
        Assert.Equal(["0", "b", "a"], host.OrdinaryOwnPropertyKeys().Select(key => key.AsString()));
        realm.GlobalObject.SetProperty("host", host);
        Assert.Equal("0,b,a", realm.Execute("Object.keys(host).join()").AsString());
    }

    [Fact]
    public void LazyProperties()
    {
        using var engine = new JsEngine();
        var realm = engine.CreateRealm();
        using var scope = engine.Enter();
        var created = 0;
        realm.GlobalObject.DefineLazyDataProperty("lazy", () => { created++; return 42; }, writable: true, enumerable: false, configurable: true);
        realm.GlobalObject.DefineLazyAccessorProperty("lazyGetter", () => { created++; return realm.CreateFunction("get lazyGetter", 0, (_, _) => "value"); }, setterFactory: null, enumerable: false, configurable: true);
        Assert.Equal(0, created);
        Assert.Equal("42,value", realm.Execute("lazy + ',' + lazyGetter").AsString());
        Assert.Equal(2, created);
    }

    // The safe integers are formatted with integer arithmetic, the other numbers with the general algorithm (expected values from V8)
    [Theory]
    [InlineData("(255).toString(16)", "ff")]
    [InlineData("(-255).toString(2)", "-11111111")]
    [InlineData("(1).toString(36)", "1")]
    [InlineData("(35).toString(36)", "z")]
    [InlineData("(36).toString(36)", "10")]
    [InlineData("(4294967296).toString(2)", "100000000000000000000000000000000")]
    [InlineData("(2 ** 53 - 1).toString(36)", "2gosa7pa2gv")]
    [InlineData("(-(2 ** 53 - 1)).toString(16)", "-1fffffffffffff")]
    [InlineData("(2 ** 53).toString(16)", "20000000000000")]
    [InlineData("(2 ** 53 + 2).toString(7)", "5350140446150306056")]
    [InlineData("(123.5).toString(16)", "7b.8")]
    [InlineData("(-0).toString(16)", "0")]
    public void NumberToStringWithRadix(string script, string expected)
    {
        using var engine = new JsEngine();
        var realm = engine.CreateRealm();
        Assert.Equal(expected, realm.Execute(script).AsString());
    }

    // The elements are read once the separator is converted: the ones the conversion removed are empty (expected values from V8)
    [Theory]
    [InlineData("new Uint8Array([1, 2, 255]).join('-')", "1-2-255")]
    [InlineData("new Float64Array([1.5, -0, NaN, Infinity, 1e21, 0.1]).join()", "1.5,0,NaN,Infinity,1e+21,0.1")]
    [InlineData("new Int16Array([-32768, 7]).join('')", "-327687")]
    [InlineData("new BigInt64Array([1n, -2n]).join('|')", "1|-2")]
    [InlineData("new Float32Array([0.1]).join()", "0.10000000149011612")]
    [InlineData("var rab = new ArrayBuffer(4, { maxByteLength: 8 }); var a = new Uint8Array(rab); a.set([1, 2, 3, 4]); a.join({ toString() { rab.resize(2); return ','; } })", "1,2,,")]
    [InlineData("var b = new ArrayBuffer(3); var a = new Uint8Array(b); a.set([1, 2, 3]); a.join({ toString() { b.transfer(); return ';'; } })", ";;")]
    [InlineData("new Uint8Array(0).join()", "")]
    public void TypedArrayJoin(string script, string expected)
    {
        using var engine = new JsEngine();
        var realm = engine.CreateRealm();
        Assert.Equal(expected, realm.Execute(script).AsString());
    }

    // The concatenations of long strings are ropes: appended, prepended and nested parts are flattened in order, and an
    // element read flattens a rope in a buffer that the next concatenation extends (only its new characters are copied)
    [Fact]
    public void RopeFlattening()
    {
        using var engine = new JsEngine();
        var realm = engine.CreateRealm();
        var part = string.Concat(Enumerable.Repeat("abcdefghij", 7));

        var appended = new StringBuilder();
        var prepended = "";
        for (var i = 0; i < 200; i++)
        {
            appended.Append(part).Append(i.ToString(CultureInfo.InvariantCulture));
            prepended = i.ToString(CultureInfo.InvariantCulture) + part + prepended;
        }

        Assert.Equal(appended.ToString(), realm.Execute("var s = ''; for (var i = 0; i < 200; i++) s += 'abcdefghij'.repeat(7) + i; s").AsString());
        Assert.Equal(prepended, realm.Execute("var s = ''; for (var i = 0; i < 200; i++) s = i + 'abcdefghij'.repeat(7) + s; s").AsString());

        static string Nested(int depth) => depth == 0 ? new string('x', 70) + "0" : Nested(depth - 1) + "-" + Nested(depth - 1) + depth.ToString(CultureInfo.InvariantCulture);
        Assert.Equal(Nested(8), realm.Execute("function f(d) { return d === 0 ? 'x'.repeat(70) + d : f(d - 1) + '-' + f(d - 1) + d; } f(8)").AsString());

        var read = new string('a', 100);
        var lastCharacters = new StringBuilder();
        for (var i = 0; i < 50; i++)
        {
            read = read + new string('b', 70) + new string('c', 70) + i.ToString(CultureInfo.InvariantCulture);
            lastCharacters.Append(read[^1]);
        }

        Assert.Equal(read + lastCharacters, realm.Execute("var s = 'a'.repeat(100); var r = []; for (var i = 0; i < 50; i++) { s = (s + 'b'.repeat(70)) + ('c'.repeat(70) + i); r.push(s[s.length - 1]); } s + r.join('')").AsString());

        var u = new string('x', 100) + new string('y', 100) + new string('z', 100);
        Assert.Equal(new string('w', 100) + u + u + new string('v', 100), realm.Execute("var s = 'x'.repeat(100); var t = s + 'y'.repeat(100); t[0]; var u = t + 'z'.repeat(100); u[1]; ('w'.repeat(100) + u) + (u + 'v'.repeat(100))").AsString());
    }

    // An array argument is iterated before its values are converted: a conversion that changes the array does not change the
    // values, and an array whose iteration is observable is iterated (expected values from V8)
    [Theory]
    [InlineData("new Uint8Array([1, 2.7, -1, '3', 256]).join()", "1,2,255,3,0")]
    [InlineData("String(new Float32Array([]).length)", "0")]
    [InlineData("var a = [1, { valueOf() { a[2] = 9; a.push(4); return 2; } }, 3]; new Int8Array(a).join() + '|' + a.join()", "1,2,3|1,[object Object],9,4")]
    [InlineData("var a = [1, , 3]; Array.prototype[1] = 7; var r = new Uint8Array(a).join(); delete Array.prototype[1]; r", "1,7,3")]
    [InlineData("var a = [1, 2, 3]; a[Symbol.iterator] = function* () { yield 5; }; new Uint8Array(a).join()", "5")]
    [InlineData("var i = Array.prototype[Symbol.iterator]; Array.prototype[Symbol.iterator] = function* () { yield 6; yield 7; }; var r = new Uint8Array([1]).join(); Array.prototype[Symbol.iterator] = i; r", "6,7")]
    [InlineData("new BigInt64Array([1n, -2n]).join()", "1,-2")]
    [InlineData("try { new BigInt64Array([1]); 'no error' } catch (e) { e.constructor.name }", "TypeError")]
    public void TypedArrayConstructorFromArray(string script, string expected)
    {
        using var engine = new JsEngine();
        var realm = engine.CreateRealm();
        Assert.Equal(expected, realm.Execute(script).AsString());
    }

    // A global replace or match with the intrinsic exec leaves the state of the steps of the specification (expected values from V8)
    [Theory]
    [InlineData("var r = /(a)(b)?/g; var s = 'xaxabx'.replace(r, '[$1$2]'); [s, r.lastIndex, RegExp.lastMatch, RegExp.$1, RegExp.$2, RegExp.leftContext, RegExp.rightContext].join('|')", "x[a]x[ab]x|0|ab|a|b|xax|x")]
    [InlineData("var r = /x*/g; r.lastIndex = 3; ['abc'.replace(r, '-'), r.lastIndex].join('|')", "-a-b-c-|0")]
    [InlineData("var e = String.fromCodePoint(0x1F600); String((e + 'a' + e).replace(/(?:)/gu, '-') === '-' + e + '-a-' + e + '-')", "true")]
    [InlineData("var e = String.fromCodePoint(0x1F600); String((e + 'a' + e).replace(/(?:)/g, '-').length)", "11")]
    [InlineData("var r = /a/gy; ['aab a'.replace(r, 'X'), r.lastIndex].join('|')", "XXb a|0")]
    [InlineData("var r = Object.freeze(/a/g); try { 'a'.replace(r, 'b'); 'no' } catch (e) { e.constructor.name }", "TypeError")]
    [InlineData("var r = /b/g; var calls = []; 'abcb'.replace(r, (m, p) => { calls.push(p + ':' + r.lastIndex); return m.toUpperCase(); }) + '|' + calls.join()", "aBcB|1:0,3:0")]
    [InlineData("var r = /(?<l>[a-z])\\d/g; 'a1b2c'.replace(r, '$<l>') + '|' + RegExp.lastMatch", "abc|b2")]
    [InlineData("'abc'.replace(/b/, 'x'); 'abc'.replace(/z/g, '-') + '|' + RegExp.lastMatch", "abc|b")]
    [InlineData("var r = /(a)(b)?/g; var m = 'xaxabx'.match(r); [m.join(), r.lastIndex, RegExp.lastMatch, RegExp.$1, RegExp.$2, RegExp.rightContext].join('|')", "a,ab|0|ab|a|b|x")]
    [InlineData("var r = /x*/g; r.lastIndex = 2; ['abc'.match(r).length, r.lastIndex].join('|')", "4|0")]
    [InlineData("var e = String.fromCodePoint(0x1F600); String((e + 'a').match(/(?:)/gu).length) + String((e + 'a').match(/(?:)/g).length)", "34")]
    [InlineData("'abc'.match(/b/); String('abc'.match(/z/g)) + '|' + RegExp.lastMatch", "null|b")]
    [InlineData("var r = /a/gy; ['aab a'.match(r).join(), r.lastIndex].join('|')", "a,a|0")]
    public void GlobalReplaceAndMatch(string script, string expected)
    {
        using var engine = new JsEngine();
        var realm = engine.CreateRealm();
        Assert.Equal(expected, realm.Execute(script).AsString());
    }

    // Object.assign and CopyDataProperties (spread, rest) read the keys once, then each property when it is copied: a
    // setter of the target or a getter of the source may change the properties that are not copied yet (expected values from V8)
    [Theory]
    [InlineData("var s = Symbol('s'); var o = { b: 1, [s]: 2, a: 3 }; Object.defineProperty(o, 'h', { value: 4, enumerable: false }); var r = Object.assign({}, o); var p = { ...o }; [Reflect.ownKeys(r).map(String).join(), Reflect.ownKeys(p).map(String).join(), r[s], p[s], 'h' in r, 'h' in p].join('|')", "b,a,Symbol(s)|b,a,Symbol(s)|2|2|false|false")]
    [InlineData("var src = { a: 1, b: 2, c: 3 }; var log = []; var t = { set a(v) { log.push('a' + v); delete src.b; } }; Object.assign(t, src); log.join() + '|' + Object.keys(t).join() + '|' + t.c", "a1|a,c|3")]
    [InlineData("var src = { a: 1, b: 2, c: 3, d: 4 }; var t = { set a(v) { src.b = 20; Object.defineProperty(src, 'c', { enumerable: false }); src.e = 5; } }; Object.assign(t, src); [t.b, 'c' in t, t.d, 'e' in t].join()", "20,false,4,false")]
    [InlineData("var src = { a: 1, b: 2, c: 3, d: 4 }; var t = { set a(v) { for (var i = 0; i < 100; i++) src['x' + i] = i; delete src.b; src.c = 'c'; } }; Object.assign(t, src); [t.b, t.c, t.d, 'x0' in t].join()", ",c,4,false")]
    [InlineData("var src = { a: 1, b: 2 }; var t = { set a(v) { Object.defineProperty(src, 'b', { get() { return 'g'; }, enumerable: true }); } }; Object.assign(t, src); t.b", "g")]
    [InlineData("var src = { get a() { delete this.b; this.c = 30; return 1; }, b: 2, c: 3 }; JSON.stringify({ ...src })", """{"a":1,"c":30}""")]
    [InlineData("var { a, ...r } = { a: 1, get x() { delete this.y; this.z = 3; return 2; }, y: 1 }; JSON.stringify(r)", """{"x":2}""")]
    [InlineData("var src = { v: 5, get a() { return this.v; } };[Object.assign({}, src).a, { ...src }.a].join()", "5,5")]
    [InlineData("var log = []; var p = new Proxy({}, { set(t, k, v, r) { log.push('set:' + String(k)); return Reflect.set(t, k, v, r); }, defineProperty(t, k, d) { log.push('def:' + String(k)); return Reflect.defineProperty(t, k, d); }, getOwnPropertyDescriptor(t, k) { log.push('gopd:' + String(k)); return Reflect.getOwnPropertyDescriptor(t, k); } }); Object.assign(p, { a: 1, [Symbol.iterator]: 2, b: 3 }); log.join()", "set:a,gopd:a,def:a,set:b,gopd:b,def:b,set:Symbol(Symbol.iterator),gopd:Symbol(Symbol.iterator),def:Symbol(Symbol.iterator)")]
    [InlineData("var log = []; var p = new Proxy({ a: 1, b: 2, c: 3 }, { ownKeys(t) { log.push('ownKeys'); return Reflect.ownKeys(t); }, getOwnPropertyDescriptor(t, k) { log.push('gopd:' + k); return Reflect.getOwnPropertyDescriptor(t, k); }, get(t, k, r) { log.push('get:' + k); return Reflect.get(t, k, r); } }); var { a, ...rest } = p; log.join() + '|' + JSON.stringify(rest)", """get:a,ownKeys,gopd:b,get:b,gopd:c,get:c|{"b":2,"c":3}""")]
    [InlineData("var src = { a: 1, b: 2, c: 3 }; var r = []; Object.assign(new Proxy({}, { set(t, k, v) { r.push(k + v); if (k === 'a') Object.defineProperty(src, 'b', { enumerable: false }); if (k === 'c') src.a = 9; return true; } }), src); r.join()", "a1,c3")]
    [InlineData("var t = {}; try { Object.assign(t, { a: 1, get b() { throw new Error('b'); }, c: 3 }); } catch (e) { e.message + '|' + Object.keys(t).join(); }", "b|a")]
    [InlineData("try { ({ ...{ a: 1, get b() { throw new Error('b'); }, c: 3 } }); } catch (e) { e.message; }", "b")]
    [InlineData("var r = []; for (var t of [Object.freeze({ a: 0 }), Object.preventExtensions({}), Object.defineProperty({}, 'a', { value: 0 })]) { try { Object.assign(t, { a: 1 }); r.push('ok'); } catch (e) { r.push(e.constructor.name); } } r.join()", "TypeError,TypeError,TypeError")]
    [InlineData("var f = Object.freeze({ a: 1, b: 2 }); var c = { ...f }; JSON.stringify(c) + Object.isFrozen(c) + JSON.stringify(Object.assign({}, f))", """{"a":1,"b":2}false{"a":1,"b":2}""")]
    [InlineData("""var src = JSON.parse('{"__proto__": 1, "a": 2}'); var r = Object.assign({}, src); var s = { ...src }; [Object.hasOwn(r, '__proto__'), Object.getPrototypeOf(r) === Object.prototype, Object.hasOwn(s, '__proto__'), s.__proto__, Object.keys(s).join()].join()""", "false,true,true,1,__proto__,a")]
    [InlineData("""var src = JSON.parse('{"__proto__": {"x": 1}, "a": 2}'); var r = Object.assign({}, src); [Object.hasOwn(r, '__proto__'), r.x, Object.keys(r).join()].join()""", "false,1,a")]
    [InlineData("var s = Symbol(); var { a, [s]: b, ...r } = { a: 1, [s]: 2, c: 3, [Symbol.for('d')]: 4 }; Reflect.ownKeys(r).map(String).join()", "c,Symbol(d)")]
    [InlineData("var o = { a: 1, b: 2 }; Object.assign(o, o); JSON.stringify(o) + JSON.stringify({ ...o, ...o })", """{"a":1,"b":2}{"a":1,"b":2}""")]
    [InlineData("var f = function () {}; f.x = 1; JSON.stringify({ ...f }) + JSON.stringify(Object.assign({}, Math, f, class { static y = 2; }))", """{"x":1}{"x":1,"y":2}""")]
    [InlineData("var o = { a: 1 }; o[0] = 'z'; JSON.stringify({ ...o }) + JSON.stringify(Object.assign({}, 'ab', [1], null, undefined, 5))", """{"0":"z","a":1}{"0":1,"1":"b"}""")]
    public void CopyEnumerableOwnProperties_ObservableOrder(string script, string expected)
    {
        using var engine = new JsEngine();
        Assert.Equal(expected, engine.CreateRealm().Execute(script).ToString());
    }

    // [[Set]] looks up the receiver again after the factory of a lazy property of the prototype ran
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void LazyPropertyFactoryDefinesThePropertyOnTheReceiver(bool fromScript)
    {
        using var engine = new JsEngine();
        var realm = engine.CreateRealm();
        using var scope = engine.Enter();
        var prototype = realm.CreateObject();
        var child = realm.CreateObject(prototype);
        prototype.DefineLazyDataProperty("x", () =>
        {
            child.DefineProperty("x", JsPropertyDescriptor.Data(1, writable: false));
            return 0;
        }, writable: true, enumerable: true, configurable: true);

        if (fromScript)
        {
            realm.GlobalObject.SetProperty("child", child);
            Assert.Equal("false,1,x", realm.Execute("[Reflect.set(child, 'x', 2), child.x, Object.keys(child)].join()").AsString());
        }
        else
        {
            Assert.False(child.SetProperty("x", 2));
            Assert.Equal(1, child.GetProperty("x").AsNumber());
            Assert.Single(child.GetOwnPropertyKeys());
        }
    }

    // The built-in methods and accessors, and some built-ins, are created on first use: it is not observable
    [Theory]
    [InlineData("var names = Object.getOwnPropertyNames(globalThis); var order = ['Map', 'Set', 'WeakMap', 'WeakSet', 'WeakRef', 'FinalizationRegistry', 'Promise', 'RegExp', 'ArrayBuffer', 'Date', 'SuppressedError', 'DisposableStack', 'AsyncDisposableStack'].map(n => names.indexOf(n)); order.every((index, i) => index > 0 && (i === 0 || index > order[i - 1]))", "true")]
    [InlineData("delete globalThis.RegExp; 'abc'.match(/b/)[0] + 'a-b'.split(/-/).length", "b2")]
    [InlineData("delete globalThis.Map; typeof Map + '|' + Object.prototype.toString.call(new Set().entries())", "undefined|[object Set Iterator]")]
    [InlineData("delete globalThis.Set; new Map([[1, 2]]).size + Object.getPrototypeOf(new Map().keys())[Symbol.toStringTag]", "1Map Iterator")]
    [InlineData("new Date(0).toLocaleDateString('en', { timeZone: 'UTC' }) + '|' + Object.getOwnPropertyNames(Date.prototype).includes('toLocaleTimeString')", "1/1/1970|true")]
    [InlineData("typeof new WeakRef({}).deref() + '|' + typeof new FinalizationRegistry(() => {}).register", "object|function")]
    [InlineData("var r = new ShadowRealm(); [Object.prototype.toString.call(r), r.evaluate('var x = 1; x + 1'), r.evaluate('typeof x'), typeof x].join()", "[object ShadowRealm],2,number,undefined")]
    [InlineData("var e; try { using a = { [Symbol.dispose]() { throw 1; } }; throw 2; } catch (error) { e = error; } [Error.isError(e), e.error, e.suppressed, Object.hasOwn(e, 'message')].join()", "true,1,2,false")]
    [InlineData("typeof new DisposableStack().use + '|' + typeof AsyncDisposableStack.prototype.disposeAsync + '|' + new SuppressedError(1, 2).suppressed", "function|function|2")]
    [InlineData("var d = Object.getOwnPropertyDescriptor(Array.prototype, 'map'); [typeof d.value, d.value.name, d.value.length, d.writable, d.enumerable, d.configurable, d.value === [].map].join()", "function,map,1,true,false,true,true")]
    [InlineData("var d = Object.getOwnPropertyDescriptor(Map.prototype, 'size'); [typeof d.get, d.get.name, d.get.length, d.set, d.get === Object.getOwnPropertyDescriptor(Map.prototype, 'size').get].join()", "function,get size,0,,true")]
    [InlineData("Object.freeze(String.prototype); 'abc'.at(-1) + Object.isFrozen(String.prototype) + Object.getOwnPropertyDescriptor(String.prototype, 'at').writable", "ctruefalse")]
    [InlineData("delete globalThis.Promise; var p = (async () => 1)(); [Object.getPrototypeOf(p).constructor.name, typeof p.then, Object.getPrototypeOf(p) === Object.getPrototypeOf((async () => {})())].join()", "Promise,function,true")]
    [InlineData("var g = function* () { yield 1; }; var proto = Object.getPrototypeOf(g); [proto[Symbol.toStringTag], proto.constructor.name, [...g()].join(), Object.getOwnPropertyNames(Object.getPrototypeOf(g.prototype)).join()].join('|')", "GeneratorFunction|GeneratorFunction|1|constructor,next,return,throw")]
    [InlineData("var asyncIteratorPrototype = Object.getPrototypeOf(Object.getPrototypeOf(async function* () { }.prototype)); Reflect.ownKeys(asyncIteratorPrototype).map(String).join() + '|' + Object.getPrototypeOf(async function () { }).constructor.name", "Symbol(Symbol.asyncIterator),Symbol(Symbol.asyncDispose)|AsyncFunction")]
    [InlineData("Object.getPrototypeOf([1].values().map(x => x))[Symbol.toStringTag] + '|' + Object.getOwnPropertyNames(Object.getPrototypeOf(Iterator.from({ next() { } }))).join()", "Iterator Helper|next,return")]
    public void LazyBuiltins(string code, string expected)
    {
        using var engine = new JsEngine();
        var realm = engine.CreateRealm();
        var result = realm.Execute(code);
        using var scope = engine.Enter();
        Assert.Equal(expected, JsOperations.ToString(result));
    }

    [Fact]
    public void ShadowRealmsAreNotAddedToTheRealmsOfTheEngine()
    {
        using var engine = new JsEngine();
        var realm = engine.CreateRealm();
        var result = realm.Execute("var r = new ShadowRealm(); var add = r.evaluate('(a, b) => a + b'); add(1, 2)");
        using var scope = engine.Enter();
        Assert.Equal("3", JsOperations.ToString(result));
        Assert.Single(engine.Realms);
    }

    [Fact]
    public void RemoveRealm_TheCodeOfTheRemovedRealmStillRuns()
    {
        using var engine = new JsEngine();
        var realm1 = engine.CreateRealm();
        var realm2 = engine.CreateRealm();
        using (engine.Enter())
        {
            realm1.GlobalObject.SetProperty("add", realm2.Execute("(a, b) => a + b"));
        }

        Assert.True(engine.RemoveRealm(realm2));
        Assert.False(engine.RemoveRealm(realm2));
        Assert.Equal([realm1], engine.Realms);

        var result = realm1.Execute("add(1, 2)");
        using (engine.Enter())
        {
            Assert.Equal("3", JsOperations.ToString(result));
        }

        using var otherEngine = new JsEngine();
        Assert.Throws<ArgumentException>(() => otherEngine.RemoveRealm(realm1));
    }

    [Fact]
    public void RemoveRealm_TheInlineCachesOfTheEngineDoNotKeepTheRealmAlive()
    {
        // The caches of the prepared scripts and the megamorphic cache belong to the engine: their entries reference the
        // objects of the realms that ran the code (global bindings, prototypes)
        var script = JsPreparedScript.Parse("""
            let n = 0;
            function get(o) { return o.x + o.toString.length; }
            for (var i = 0; i < 20; i++) { n += get({ x: i }) + get({ y: 1, x: i }) + get({ z: 1, x: i }) + get({ w: 1, x: i }) + get({ v: 1, x: i }); }
            n
            """);
        using var engine = new JsEngine();
        var realm = engine.CreateRealm();
        var removedRealm = RunInRemovedRealm(engine, script);
        for (var i = 0; i < 10 && removedRealm.IsAlive; i++)
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
        }

        Assert.False(removedRealm.IsAlive);
        Assert.Equal(950, realm.Execute(script).AsNumber());

        [MethodImpl(MethodImplOptions.NoInlining)]
        static WeakReference RunInRemovedRealm(JsEngine engine, JsPreparedScript script)
        {
            var realm = engine.CreateRealm();
            Assert.Equal(950, realm.Execute(script).AsNumber());
            Assert.True(engine.RemoveRealm(realm));
            return new WeakReference(realm);
        }
    }

    [Fact]
    public void TemplateObjectsOfASharedScriptDoNotKeepTheRealmAlive()
    {
        // The prepared script outlives the realms that ran it (as in a cache of the scripts shared by the engines): the
        // template object of its tagged template, created once per realm, references the realm
        // (https://github.com/meziantou/Meziantou.Framework/issues/6566)
        var script = JsPreparedScript.Parse("""
            function tag(strings) { return strings; }
            function get() { return tag`a${1}b`; }
            get() === get() ? get().raw.join() : 'different'
            """);
        var removedRealm = RunInDisposedEngine(script);
        for (var i = 0; i < 10 && removedRealm.IsAlive; i++)
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
        }

        Assert.False(removedRealm.IsAlive);

        // Each realm has its own template object
        using var engine = new JsEngine();
        var realm1 = engine.CreateRealm();
        var realm2 = engine.CreateRealm();
        Assert.Equal("a,b", JsOperations.ToString(realm1.Execute(script)));
        Assert.Equal("a,b", JsOperations.ToString(realm2.Execute(script)));
        using var scope = engine.Enter();
        realm2.GlobalObject.SetProperty("other", realm1.Execute("get()"));
        Assert.True(realm2.Execute("other !== get() && Object.isFrozen(other) && Object.isFrozen(get())").AsBoolean());

        [MethodImpl(MethodImplOptions.NoInlining)]
        static WeakReference RunInDisposedEngine(JsPreparedScript script)
        {
            using var engine = new JsEngine();
            var realm = engine.CreateRealm();
            Assert.Equal("a,b", JsOperations.ToString(realm.Execute(script)));
            return new WeakReference(realm);
        }
    }

    [Fact]
    public void BuiltinMethodTablesAreSharedByTheRealms()
    {
        // The realms share the static tables of the built-in methods, and the sizes they learn: each realm still gets its own
        // function objects, and the properties of a realm do not depend on what the scripts of another realm added
        using var engine = new JsEngine();
        var realm1 = engine.CreateRealm();
        const string Names = "[Object.getOwnPropertyNames(Array.prototype).join(), Object.getOwnPropertyNames(Math).join(), Object.getOwnPropertyNames(String.prototype).length].join('|')";
        var names1 = realm1.Execute(Names);
        realm1.Execute("for (var i = 0; i < 100; i++) Array.prototype['extra' + i] = i;");
        var realm2 = engine.CreateRealm();
        var names2 = realm2.Execute(Names);
        using var scope = engine.Enter();
        realm2.GlobalObject.SetProperty("otherMap", realm1.Execute("Array.prototype.map"));
        Assert.Equal(JsOperations.ToString(names1), JsOperations.ToString(names2));
        Assert.Equal("false,2,4,true", JsOperations.ToString(realm2.Execute("[otherMap === Array.prototype.map, [1].map(x => x * 2)[0], otherMap.call([2], x => x * 2)[0], 'extra0' in Array.prototype === false].join()")));
    }

    [Fact]
    public void MakePrototypeImmutable()
    {
        using var engine = new JsEngine();
        var realm = engine.CreateRealm();
        using var scope = engine.Enter();
        var prototype = realm.CreateObject();
        var obj = realm.CreateObject();
        Assert.True(obj.SetPrototype(prototype));
        obj.MakePrototypeImmutable();
        Assert.True(obj.SetPrototype(prototype));
        Assert.False(obj.SetPrototype(null));
        Assert.Same(prototype, obj.GetPrototype());
        realm.GlobalObject.SetProperty("obj", obj);
        Assert.Equal("TypeError,false,true", realm.Execute("""
            var results = [];
            try { Object.setPrototypeOf(obj, {}); } catch (e) { results.push(e.name); }
            results.push(Reflect.setPrototypeOf(obj, null), Reflect.setPrototypeOf(obj, Object.getPrototypeOf(obj)));
            results.join()
            """).AsString());
    }

    [Fact]
    public void SetGlobalThis()
    {
        using var engine = new JsEngine();
        var realm = engine.CreateRealm();
        using var scope = engine.Enter();
        var thisValue = realm.CreateObject();
        realm.SetGlobalThis(thisValue);
        realm.GlobalObject.SetProperty("thisValue", thisValue);
        Assert.Same(thisValue, realm.GlobalThis.TryGetObject());

        // The global object keeps the global bindings: only the this value of the global code changes
        Assert.Equal("true,true,true,true,true,true,false,1,undefined", realm.Execute("""
            var declared = 1;
            function sloppy() { return this; }
            function strict() { 'use strict'; return this; }
            [
              this === thisValue, globalThis === thisValue, sloppy() === thisValue, (0, eval)('this') === thisValue,
              Function('return this')() === thisValue, (() => this)() === thisValue, strict() === thisValue,
              declared, typeof thisValue.declared,
            ].join()
            """).AsString());

        Assert.True(realm.GlobalObject.TryGetOwnProperty("globalThis", out var descriptor));
        Assert.Same(thisValue, descriptor.Value.TryGetObject());
        Assert.True(descriptor.Writable);
        Assert.False(descriptor.Enumerable);
        Assert.True(descriptor.Configurable);
    }

    [Theory]
    [InlineData("0", true, 0u)]
    [InlineData("4294967294", true, 4294967294u)]
    [InlineData("4294967295", false, 0u)]
    [InlineData("01", false, 0u)]
    [InlineData("-0", false, 0u)]
    [InlineData("a", false, 0u)]
    public void PropertyKey_TryGetArrayIndex(string name, bool isIndex, uint expectedIndex)
    {
        var key = new JsPropertyKey(name);
        Assert.Equal(isIndex, key.TryGetArrayIndex(out var index));
        Assert.Equal(expectedIndex, index);
    }

    [Fact]
    public void ReserveProperties()
    {
        using var engine = new JsEngine();
        var realm = engine.CreateRealm();
        using var scope = engine.Enter();
        var obj = realm.CreateObject();
        obj.SetProperty("a", 1);
        obj.ReserveProperties(100);
        for (var i = 0; i < 100; i++)
        {
            obj.SetProperty("p" + i.ToString(System.Globalization.CultureInfo.InvariantCulture), i);
        }

        realm.GlobalObject.SetProperty("obj", obj);
        Assert.Equal("101,1,99", realm.Execute("[Object.keys(obj).length, obj.a, obj.p99].join()").AsString());
    }

    [Fact]
    public void FunctionsCallsAndConstructors()
    {
        using var engine = new JsEngine();
        var realm = engine.CreateRealm();
        using var scope = engine.Enter();
        realm.GlobalObject.SetProperty("add", realm.CreateFunction("add", 2, (_, arguments) => arguments[0].AsNumber() + arguments[1].AsNumber()));
        realm.GlobalObject.SetProperty("Point", realm.CreateConstructor("Point", 0, (_, _, newTarget) => newTarget is null ? "called" : "constructed"));
        Assert.Equal("3,2,add,called", realm.Execute("add(1, 2) + ',' + add.length + ',' + add.name + ',' + Point()").AsString());

        var function = realm.Execute("(function (a) { return this.x + a; })");
        var thisValue = realm.CreateObject();
        thisValue.SetProperty("x", 40);
        Assert.Equal(42, engine.Call(function, thisValue, 2).AsNumber());

        var classes = realm.Execute("class A { constructor() { this.target = new.target.name; } } class B extends A {} [A, B]").AsObject();
        var instance = engine.Construct(classes.GetProperty("0"), [], classes.GetProperty("1")).AsObject();
        Assert.Equal("B", instance.GetProperty("target").AsString());

        var exception = Assert.Throws<JsException>(() => engine.Call(JsValue.Undefined, JsValue.Undefined));
        Assert.StartsWith("TypeError", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Conversions()
    {
        using var engine = new JsEngine();
        var realm = engine.CreateRealm();
        var value = realm.Execute("({ valueOf() { return 42; }, toString() { return 'text'; } })");
        Assert.Equal(42, engine.ToNumber(value));
        Assert.Equal("text", engine.ToString(value));
        Assert.True(JsEngine.ToBoolean(value));
        Assert.Equal(12, engine.ToBigInt(realm.Execute("12n")));
        Assert.True(engine.IsArray(realm.Execute("new Proxy([], {})")));
        Assert.True(JsEngine.SameValue(double.NaN, double.NaN));
        Assert.Equal("1", engine.ToPropertyKey(1).AsString());
    }

    [Theory]
    [InlineData("for (const k of [1]) { null.x; let y = 1; }", 24)]
    [InlineData("for (const k of [1]) { for (const j of [2]) { null.x; let y = 1; } }", 47)]
    [InlineData("for (const k of [1]) [ok] = 2;", 22)]
    [InlineData("const [x = null.y, z = 1] = [];", 12)]
    [InlineData("for (const k of [1]) { try { null.x; } catch (e) { throw e; } }", 52)]
    public void ExceptionsRethrownByTheClosingOfAnIteratorKeepTheirLocation(string code, int column)
    {
        // The for-of loops and the destructurings close their iterator and rethrow the exception: it is located where it was
        // thrown, not at the end of the loop body. A throw of the script is located at the throw.
        foreach (var enableCompilation in new[] { false, true })
        {
            using var engine = new JsEngine(new JsEngineOptions { EnableCompilation = enableCompilation });
            var realm = engine.CreateRealm();
            var exception = Assert.Throws<JsException>(() => realm.Execute(code, "script.js"));
            Assert.Equal(new JsSourceLocation("script.js", 1, column), exception.Location);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ErrorStack_Text(bool enableCompilation)
    {
        using var engine = new JsEngine(new JsEngineOptions { EnableCompilation = enableCompilation });
        var realm = engine.CreateRealm();

        // The stack has the 10 innermost frames
        Assert.Equal("Error: deep" + string.Concat(Enumerable.Repeat("\n    at f (deep.js:2:17)", 9).Prepend("\n    at f (deep.js:1:41)")),
            realm.Execute("function f(n) { if (n === 0) return new Error('deep');\n         return f(n - 1); }\nf(20).stack", "deep.js").AsString());

        // The first line has the name and the message at the creation of the error
        Assert.Equal("TypeError: before\n    at a.js:1:15", realm.Execute("const e = new TypeError('before'); e.message = 'after'; e.name = 'Other'; e.stack", "a.js").AsString());

        // The stack is assigned before it is read: the accessor still returns the captured stack
        Assert.Equal("custom|Error: x\n    at b.js:1:16", realm.Execute("const e2 = new Error('x'); e2.stack = 'custom'; e2.stack + '|' + Object.getOwnPropertyDescriptor(Error.prototype, 'stack').get.call(e2)", "b.js").AsString());

        // The functions that created the errors run again, from other positions, before the stacks are read
        Assert.Equal("""
            Error: 1
                at create (c.js:1:34)
                at first (c.js:2:27)
                at c.js:4:17
            Error: 2
                at create (c.js:1:34)
                at c.js:3:23
                at c.js:4:26
            Error: 1
                at create (c.js:1:34)
                at first (c.js:2:27)
                at c.js:4:17
            """,
            realm.Execute("function create(id) { return new Error(id); }\nfunction first() { return create(1); }\nconst second = [() => create(2)][0];\nconst errors = [first(), second()];\nfor (let i = 0; i < 100; i++) { first(); second(); }\n[errors[0].stack, errors[1].stack, errors[0].stack].join('\\n')", "c.js").AsString(),
            ignoreLineEndingDifferences: true);

        // An error thrown by the engine in a method
        Assert.Equal("TypeError: Cannot read properties of null (reading 'x')\n    at m (<anonymous>:1:24)\n    at <anonymous>:1:50",
            realm.Execute("class C { m() { return null.x; } } try { new C().m(); } catch (e) { e.stack }").AsString());
    }

    [Fact]
    public void ErrorStack_HostApis()
    {
        using var engine = new JsEngine();
        var realm = engine.CreateRealm();
        using var scope = engine.Enter();
        var hostObject = new JsHostObject(realm.Execute("Error.prototype").AsObject());
        string? captured = null;
        JsObject? assigned = null;
        realm.GlobalObject.SetProperty("host", realm.CreateFunction("host", 0, (_, _) =>
        {
            captured = engine.CaptureStackTrace();
            hostObject.InitializeErrorData("SyntaxError: bad");
            assigned = realm.CreateError(JsErrorType.RangeError, "assigned");
            Assert.True(assigned.TrySetErrorStack("custom"));
            return realm.CreateError(JsErrorType.RangeError, "created");
        }));
        var created = realm.Execute("function f() {\n  return host();\n}\nf();", "host.js").AsObject();

        const string Frames = "    at f (host.js:2:10)\n    at host.js:4:1";
        Assert.Equal(Frames, captured);
        Assert.Equal("SyntaxError: bad\n" + Frames, hostObject.GetErrorStack());
        Assert.Equal("custom", assigned?.GetErrorStack());
        Assert.Equal("RangeError: created\n" + Frames, created.GetErrorStack());
        Assert.Equal("", engine.CaptureStackTrace());
    }

    [Fact]
    public void ExceptionsHaveTheirLocation()
    {
        using var engine = new JsEngine();
        var realm = engine.CreateRealm();
        var exception = Assert.Throws<JsException>(() => realm.Execute("var a = 1;\n  throw new Error('boom');", "script.js"));
        Assert.Equal(new JsSourceLocation("script.js", 2, 3), exception.Location);

        exception = Assert.Throws<JsException>(() => realm.Execute("var a = 1;\nnull.x;", "script.js"));
        Assert.Equal("script.js", exception.Location?.Url);
        Assert.Equal(2, exception.Location?.Line);

        exception = Assert.Throws<JsException>(() => realm.Execute("function f() {\n  return  undefined.x;\n}\nf();", "script.js"));
        Assert.Equal(new JsSourceLocation("script.js", 2, 11), exception.Location);
        Assert.Equal("TypeError: Cannot read properties of undefined (reading 'x')", exception.Message);

        exception = Assert.Throws<JsException>(() => realm.Execute("var o = {};\n  o.m();", "script.js"));
        Assert.Equal(new JsSourceLocation("script.js", 2, 5), exception.Location);
        Assert.Equal("TypeError: o.m is not a function", exception.Message);

        using var scope = engine.Enter();
        var error = realm.CreateError(JsErrorType.RangeError, "out of range");
        Assert.True(error.HasInternalSlot(JsInternalSlot.ErrorData));
        Assert.Equal("RangeError: out of range", error.GetErrorStack());
        Assert.True(error.TrySetErrorStack("custom"));
        realm.GlobalObject.SetProperty("error", error);
        Assert.Equal("custom", realm.Execute("error.stack").AsString());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TemplateLiterals_ToStringOrderAndSideEffects(bool enableCompilation)
    {
        // Each substitution is evaluated then converted (ToString, with its calls of valueOf and toString) before the next
        // one is evaluated; the numbers are written as Number::toString
        using var engine = new JsEngine(new JsEngineOptions { EnableCompilation = enableCompilation, CompilationThreshold = 1 });
        var realm = engine.CreateRealm();
        var result = realm.Execute("""
            function run() {
              const log = [];
              const a = { toString() { log.push('a.toString'); return 'A'; }, valueOf() { log.push('a.valueOf'); return 1; } };
              const b = { [Symbol.toPrimitive](hint) { log.push('b.' + hint); return 'B'; } };
              const c = { toString: undefined, valueOf() { log.push('c.valueOf'); return 2; } };
              const text = `x${(log.push('1'), a)}y${(log.push('2'), b)}z${(log.push('3'), c)}w${(log.push('4'), 1.5)}|${-0}|${NaN}|${-Infinity}|${1e21}|${12345678901234567890}|${0.000001}|${1e-7}|${-123}|${true}|${null}|${undefined}|${10n}|${[1, [2]]}`;
              return text + ' ' + log.join();
            }
            const results = [];
            for (let i = 0; i < 3; i++) results.push(run());
            results.join('\n');
            """).AsString();

        const string Expected = "xAyBz2w1.5|0|NaN|-Infinity|1e+21|12345678901234567000|0.000001|1e-7|-123|true|null|undefined|10|1,2 1,a.toString,2,b.string,3,c.valueOf,4";
        Assert.Equal(string.Join('\n', Expected, Expected, Expected), result);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TemplateLiterals_SymbolThrowsBeforeTheNextSubstitution(bool enableCompilation)
    {
        using var engine = new JsEngine(new JsEngineOptions { EnableCompilation = enableCompilation, CompilationThreshold = 1 });
        var realm = engine.CreateRealm();
        var result = realm.Execute("""
            function run() {
              const log = [];
              try {
                return `${(log.push(1), 'a')}${(log.push(2), Symbol('s'))}${(log.push(3), 'c')}`;
              } catch (e) {
                return e.constructor.name + ' ' + log.join();
              }
            }
            [run(), run(), run()].join();
            """).AsString();

        Assert.Equal("TypeError 1,2,TypeError 1,2,TypeError 1,2", result);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TemplateLiterals_InvalidStringLength(bool enableCompilation)
    {
        // The strings are ropes: they are not flattened, so the strings of the maximum length cost no memory. As with +, the
        // RangeError is thrown as soon as the string is too long, before the next substitution is evaluated.
        using var engine = new JsEngine(new JsEngineOptions { EnableCompilation = enableCompilation, CompilationThreshold = 1 });
        var realm = engine.CreateRealm();
        var result = realm.Execute("""
            const max = 0x1FFFFFE8;
            function make(n) { let r = ''; let p = 'x'; while (n) { if (n & 1) r += p; n = Math.floor(n / 2); if (n) p += p; } return r; }
            const almost = make(max - 1), full = make(max), half = make(2 ** 28);
            function run() {
              const log = [];
              const test = f => { try { return String(f()); } catch (e) { return e.constructor.name + ':' + e.message; } };
              return [
                test(() => `${almost}${1}`.length),
                test(() => `${almost}${10}`.length),
                test(() => `${almost}${-0.5}`.length),
                test(() => `${almost}x`.length),
                test(() => `${almost}xy${log.push('literal')}`.length),
                test(() => `${full}`.length),
                test(() => `x${full}`.length),
                test(() => `${half}${half}${log.push('substitution')}`.length),
                test(() => `${1.5}${2.5}${half}${half}`.length),
                test(() => (almost + 'xy').length),
                log.join(),
              ].join();
            }
            [run(), run()].join(' ');
            """).AsString();

        const string Expected = "536870888,RangeError:Invalid string length,RangeError:Invalid string length,536870888,RangeError:Invalid string length,536870888,RangeError:Invalid string length,RangeError:Invalid string length,RangeError:Invalid string length,RangeError:Invalid string length,";
        Assert.Equal(Expected + " " + Expected, result);
    }

    [Fact]
    public void HostObjectWithErrorData()
    {
        using var engine = new JsEngine();
        var realm = engine.CreateRealm();
        using var scope = engine.Enter();
        var hostObject = new JsHostObject(realm.Execute("Error.prototype").AsObject());
        Assert.False(hostObject.HasErrorData);
        Assert.False(hostObject.HasInternalSlot(JsInternalSlot.ErrorData));
        Assert.False(hostObject.TrySetErrorStack("ignored"));

        hostObject.InitializeErrorData("SyntaxError: bad");
        Assert.True(hostObject.HasErrorData);
        Assert.True(hostObject.HasInternalSlot(JsInternalSlot.ErrorData));
        Assert.Equal("SyntaxError: bad", hostObject.GetErrorStack());

        realm.GlobalObject.SetProperty("hostError", hostObject);
        Assert.Equal("true,false,SyntaxError: bad", realm.Execute("[Error.isError(hostError), Object.hasOwn(hostError, 'stack'), hostError.stack].join()").AsString());
        Assert.True(hostObject.TrySetErrorStack("custom"));
        Assert.Equal("custom", realm.Execute("Object.getOwnPropertyDescriptor(Error.prototype, 'stack').get.call(hostError)").AsString());
    }

    [Fact]
    public void PreparedScriptRunsInSeveralEngines()
    {
        var script = JsPreparedScript.Parse("var counter = (globalThis.counter ?? 0) + 1; counter", "prepared.js", lineOffset: 9, columnOffset: 4);
        for (var i = 0; i < 2; i++)
        {
            using var engine = new JsEngine();
            var realm = engine.CreateRealm();
            Assert.Equal(1, realm.Execute(script).AsNumber());
            Assert.Equal(2, realm.Execute(script).AsNumber());
        }

        var thrower = JsPreparedScript.Parse("throw new Error('x')", "inline.html", lineOffset: 9, columnOffset: 4);
        using var other = new JsEngine();
        var exception = Assert.Throws<JsException>(() => other.CreateRealm().Execute(thrower));
        Assert.Equal(new JsSourceLocation("inline.html", 10, 5), exception.Location);

        Assert.False(JsPreparedScript.TryParse("var = 1", "invalid.js", 0, 0, out _, out var error));
        Assert.Equal("invalid.js", error.Url);
    }

    [Theory]
    [InlineData("return 1; // comment", true)]
    [InlineData("--> comment", true)]
    [InlineData("return function () { return {}; }", true)]
    [InlineData("return `}` + /}/.source + '}'", true)]
    [InlineData("}, z: x = 1, y: function () {", false)]
    [InlineData("} }.f, x = 1, { f: function f() {", false)]
    [InlineData("} }.f; }), (function () { return { f: function f() {", false)]
    [InlineData("}.name, y: function () {", false)]
    [InlineData("{", false)]
    [InlineData("/*", false)]
    [InlineData("`", false)]
    public void PreparedScriptWithUnboundFunctionName_TheBodyCannotCloseTheFunction(string body, bool isValid)
    {
        const string Prefix = "(function () { return { f: ";
        var function = "function f() {\n" + body + "\n}";
        var code = Prefix + function + " }.f; })";
        Assert.Equal(isValid, JsPreparedScript.TryParse(code, "handler.js", 0, 0, Prefix.Length, Prefix.Length + function.Length, out var script, out var error));
        Assert.Equal(isValid, script is not null);
        Assert.Equal(isValid, error is null);
    }

    [Fact]
    public void PreparedModuleCreatesModulesInSeveralEngines()
    {
        var prepared = JsPreparedModule.Parse("export let count = 0; export function increment() { count++; } export const tag = (s => s)`x`;", "counter.js", lineOffset: 9, columnOffset: 4);
        Assert.Equal("counter.js", prepared.Url);
        object? firstTag = null;
        for (var i = 0; i < 2; i++)
        {
            using var engine = new JsEngine();
            var realm = engine.CreateRealm();
            var first = Evaluate(engine, realm.CreateModule(prepared));
            var second = Evaluate(engine, realm.CreateModule(prepared, hostDefined: "second"));
            using (engine.Enter())
            {
                // Each module record has its own bindings
                first.GetProperty("increment").AsObject().Call(JsValue.Undefined, []);
                Assert.Equal(1, first.GetProperty("count").AsNumber());
                Assert.Equal(0, second.GetProperty("count").AsNumber());

                // The template objects belong to the realm
                var tag = first.GetProperty("tag").AsObject();
                Assert.Same(tag, second.GetProperty("tag").AsObject());
                Assert.NotSame(firstTag, tag);
                firstTag = tag;
            }
        }

        var thrower = JsPreparedModule.Parse("export const a = 1;\nthrow new Error('x');", "inline.html", lineOffset: 9, columnOffset: 4);
        using var other = new JsEngine();
        var module = other.CreateRealm().CreateModule(thrower);
        module.LoadRequestedModules();
        module.Link();
        module.Evaluate();
        Assert.Equal(new JsSourceLocation("inline.html", 11, 1), module.EvaluationErrorLocation);

        Assert.Throws<JsSyntaxErrorException>(() => JsPreparedModule.Parse("export const = 1;", "invalid.js"));
        Assert.False(JsPreparedModule.TryParse("import x from;", "invalid.js", 0, 0, out _, out var error));
        Assert.Equal("invalid.js", error.Url);
        Assert.True(JsPreparedModule.TryParse("export {};", "valid.js", 0, 0, out var valid, out _));
        Assert.Equal("valid.js", valid.Url);

        static JsObject Evaluate(JsEngine engine, JsSourceTextModule module)
        {
            module.LoadRequestedModules();
            module.Link();
            module.Evaluate();
            engine.RunJobs();
            Assert.False(module.HasEvaluationError);
            using (engine.Enter())
            {
                return module.GetNamespace().AsObject();
            }
        }
    }

    [Fact]
    public void PreparedScriptWithUnboundFunctionName()
    {
        const string Prefix = "var onload = 'global'; ({ onload: ";
        const string Code = Prefix + "function onload() { return typeof onload; } }).onload";
        var script = JsPreparedScript.Parse(Code, "handler.js", 0, 0, unboundNameFunctionStart: Prefix.Length);
        using var engine = new JsEngine();
        var realm = engine.CreateRealm();
        using var scope = engine.Enter();
        realm.GlobalObject.SetProperty("f", realm.Execute(script));
        Assert.Equal("string", realm.Execute("f()").AsString());
        Assert.Equal("onload", realm.Execute("f.name").AsString());
        Assert.Equal("function onload() { return typeof onload; }", realm.Execute("f.toString()").AsString());

        var bound = JsPreparedScript.Parse(Code, "handler.js", 0, 0, unboundNameFunctionStart: -1);
        realm.GlobalObject.SetProperty("g", realm.Execute(bound));
        Assert.Equal("function", realm.Execute("g()").AsString());

        Assert.True(JsPreparedScript.TryParse(Code, "handler.js", 0, 0, Prefix.Length, out var parsed, out _));
        Assert.Equal("handler.js", parsed.Url);
        Assert.False(JsPreparedScript.TryParse("var = 1", "invalid.js", 0, 0, Prefix.Length, out _, out var error));
        Assert.Equal("invalid.js", error.Url);
    }

    [Fact]
    public void Jobs()
    {
        using var engine = new JsEngine();
        var realm = engine.CreateRealm();
        var log = new List<string>();
        engine.EnqueueJob(() => log.Add("job"));
        using (engine.EnterNestedJobQueue())
        {
            engine.EnqueueJob(() => log.Add("nested"));
            engine.RunJobs();
        }

        Assert.Equal(["nested"], log);
        engine.RunJobs();
        Assert.Equal(["nested", "job"], log);

        var promise = realm.Execute("Promise.reject(1)").AsObject();
        Assert.True(promise.TryGetPromiseState(out var state, out var result, out var isHandled));
        Assert.Equal(JsPromiseState.Rejected, state);
        Assert.Equal(1, result.AsNumber());
        Assert.False(isHandled);
    }

    [Fact]
    public void RunInRealm()
    {
        using var engine = new JsEngine();
        var first = engine.CreateRealm();
        var second = engine.CreateRealm();
        var array = engine.RunInRealm(second, () => second.Execute("[]").AsObject());
        Assert.Same(first, engine.RunInRealm(first, () => engine.CurrentRealm));
        first.Execute("1");
        using var scope = engine.Enter();
        Assert.NotSame(first.GlobalObject.GetProperty("Array").AsObject().GetProperty("prototype").AsObject(), array.GetPrototype());

        // A function runs in its own realm, or in the realm of its caller
        JsRealm? calledRealm = null;
        second.GlobalObject.SetProperty("ownRealm", second.CreateFunction("ownRealm", 0, (_, _) => { calledRealm = engine.CurrentRealm; return default; }));
        second.GlobalObject.SetProperty("callerRealm", second.CreateFunction("callerRealm", 0, (_, _) => { calledRealm = engine.CurrentRealm; return default; }, runInCallerRealm: true));
        first.GlobalObject.SetProperty("other", second.GlobalObject);
        first.Execute("other.ownRealm()");
        Assert.Same(second, calledRealm);
        first.Execute("other.callerRealm()");
        Assert.Same(first, calledRealm);
    }

    // call, apply and Reflect.apply are the callers of the function they call: it runs in their realm, not in the one of the script
    [Theory]
    [InlineData("callerRealm()", false)]
    [InlineData("callerRealm.call()", true)]
    [InlineData("callerRealm.apply()", true)]
    [InlineData("callerRealm.apply(null, [1])", true)]
    [InlineData("other.Reflect.apply(callerRealm, null, [])", true)]
    [InlineData("other.Function.prototype.call.bind(callerRealm)()", true)]
    [InlineData("callerRealm.bind(null)()", false)]
    [InlineData("callerRealm.bind(null).call()", true)]
    [InlineData("Function.prototype.call.call(callerRealm)", false)]
    [InlineData("callerRealm.call.call(callerRealm)", true)]
    [InlineData("Reflect.apply(callerRealm.call, callerRealm, [])", true)]
    [InlineData("callerRealm.call.call(Function.prototype.call, callerRealm)", false)]
    public void CreateFunction_RunInCallerRealm_ForwardedCalls(string code, bool isOtherRealm)
    {
        using var engine = new JsEngine();
        var first = engine.CreateRealm();
        var second = engine.CreateRealm();
        JsRealm? calledRealm = null;
        using var scope = engine.Enter();
        first.GlobalObject.SetProperty("other", second.GlobalObject);
        first.GlobalObject.SetProperty("callerRealm", second.CreateFunction("callerRealm", 0, (_, _) => { calledRealm = engine.CurrentRealm; return default; }, runInCallerRealm: true));

        // A tail call too, and the current realm of the script does not change after the call
        foreach (var script in new[] { $"{code}; [] instanceof Array", $"(function() {{ 'use strict'; return {code}; }})(); [] instanceof Array" })
        {
            calledRealm = null;
            Assert.True(first.Execute(script).AsBoolean());
            Assert.Same(isOtherRealm ? second : first, calledRealm);
        }
    }

    [Fact]
    public void HostObjectsOverrideTheInternalMethods()
    {
        using var engine = new JsEngine();
        var realm = engine.CreateRealm();
        using var scope = engine.Enter();
        var target = new object();
        var host = new UppercaseHostObject(realm.ObjectPrototype, target);
        Assert.Same(target, host.Target);
        realm.GlobalObject.SetProperty("host", host);
        Assert.Equal("NAME,real,true,false", realm.Execute("host.real = 'real'; host.name + ',' + host.real + ',' + ('name' in host) + ',' + Object.keys(host).includes('name')").AsString());

        host.IsHtmlDdaObject = true;
        Assert.Equal("undefined,true", realm.Execute("typeof host + ',' + (host == null)").AsString());
    }

    [Fact]
    public void HostObjectsCanRejectPrivateElements()
    {
        using var engine = new JsEngine();
        var realm = engine.CreateRealm();
        using var scope = engine.Enter();
        var host = new JsHostObject(realm.ObjectPrototype);
        realm.GlobalObject.SetProperty("host", host);
        realm.Execute("""
            class Base { constructor(o) { return o; } }
            class Field extends Base { #x = 1; static has(o) { return #x in o; } }
            class Method extends Base { #m() {} static has(o) { return #m in o; } }
            """);
        Assert.Equal("true,true", realm.Execute("new Field(host); new Method(host); Field.has(host) + ',' + Method.has(host)").AsString());

        var rejecting = new JsHostObject(realm.ObjectPrototype) { RejectsPrivateElements = true };
        Assert.True(rejecting.RejectsPrivateElements);
        realm.GlobalObject.SetProperty("rejecting", rejecting);
        Assert.Equal("TypeError,TypeError,false,false", realm.Execute("""
            const errors = [];
            try { new Field(rejecting); } catch (e) { errors.push(e.constructor.name); }
            try { new Method(rejecting); } catch (e) { errors.push(e.constructor.name); }
            errors.join(',') + ',' + Field.has(rejecting) + ',' + Method.has(rejecting)
            """).AsString());
    }

    [Fact]
    public void SuspendedAsyncFunctionsDoNotKeepTheValuesTheyDropped()
    {
        using var engine = new JsEngine();
        var realm = engine.CreateRealm();
        using (engine.Enter())
        {
            realm.Execute("""
                var cleaned = false;
                var registry = new FinalizationRegistry(() => { cleaned = true; });
                var resume;
                (async () => {
                    { let target = {}; registry.register(target, 0); target = null; }
                    await new Promise(resolve => resume = resolve);
                })();
                """);
        }

        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        using (engine.Enter())
        {
            engine.RunJobs();
            Assert.True(realm.Execute("cleaned").AsBoolean());
        }
    }

    [Fact]
    public void HostObjectsCanBeExoticForArrayIndicesOnly()
    {
        using var engine = new JsEngine();
        var realm = engine.CreateRealm();
        using var scope = engine.Enter();
        var prototype = realm.Execute("({ get length() { return 2; }, describe() { return 'list'; } })").AsObject();
        var list = new IndexedListHostObject(prototype, ["a", "b", "c"]);
        Assert.True(list.HasOrdinaryNonIndexProperties);
        realm.GlobalObject.SetProperty("list", list);
        realm.Execute("""
            function read(o) { let s = ''; for (let i = 0; i < o.length; i++) s += o[i]; return s; }
            function readMany(o) { let s; for (let i = 0; i < 100; i++) s = read(o); return s; }
            """);

        Assert.Equal("ab,c,undefined,list,true,false", realm.Execute("readMany(list) + ',' + list[2] + ',' + list[3] + ',' + list.describe() + ',' + (1 in list) + ',' + (3 in list)").AsString());
        Assert.Equal("abc", realm.Execute("Object.setPrototypeOf(list, { get length() { return 3; } }); readMany(list)").AsString());
        Assert.Equal("a", realm.Execute("Object.defineProperty(list, 'length', { get() { return 1; } }); readMany(list)").AsString());
        Assert.Equal("5,false,false", realm.Execute("list.extra = 5; list.extra + ',' + Reflect.defineProperty(list, 0, { value: 'z' }) + ',' + (delete list.extra && 'extra' in list)").AsString());
        Assert.Equal(0, list.NonIndexCalls);
    }

    [Fact]
    public void HostObjectsCanReturnTheValuesOfTheirElements()
    {
        using var engine = new JsEngine();
        var realm = engine.CreateRealm();
        using var scope = engine.Enter();
        var prototype = realm.Execute("({ length: 4, 2: 'hidden', 3: 'inherited' })").AsObject();
        var list = new IndexedListHostObject(prototype, ["a", "b", "c"]) { ReadsIndexedValues = true };
        realm.GlobalObject.SetProperty("list", list);

        Assert.Equal("a,c,inherited,undefined", realm.Execute("[list[0], list['2'], list[3], String(list[4294967295])].join()").AsString());
        Assert.Equal(2, list.IndexedValueReads);

        // The [[HasProperty]] and the [[Get]] of each element are one call, and the inherited elements are still found
        Assert.Equal("1,3,-1", realm.Execute("['b', 'inherited', 'z'].map(value => Array.prototype.indexOf.call(list, value)).join()").AsString());
        Assert.Equal(2 + 2 + 3 + 3, list.IndexedValueReads);
        Assert.Equal("abcinherited", realm.Execute("Array.prototype.join.call(list, '')").AsString());
        Assert.Equal("a", realm.Execute("Reflect.get(list, 0, {})").AsString());
        Assert.Equal("a", realm.Execute("Object.create(list)[0]").AsString());
        Assert.Equal(0, list.NonIndexCalls);
    }

    [Fact]
    public void HostObjectsCanBeCallable()
    {
        using var engine = new JsEngine();
        var realm = engine.CreateRealm();
        using var scope = engine.Enter();
        var host = new CallableHostObject(realm.ObjectPrototype);
        realm.GlobalObject.SetProperty("host", host);
        Assert.Equal("object", realm.Execute("typeof host").AsString());
        Assert.Throws<JsException>(() => realm.Execute("host()"));

        host.HasCallInternalMethod = true;
        Assert.True(host.IsCallable);
        Assert.False(host.IsConstructor);
        Assert.Equal("function,called 2,called 1,true", realm.Execute("typeof host + ',' + host(1, 2) + ',' + Reflect.apply(host, null, ['x']) + ',' + (Function.prototype.toString.call(host) === 'function () { [native code] }')").AsString());
        Assert.Throws<JsException>(() => realm.Execute("new host()"));

        host.IsHtmlDdaObject = true;
        Assert.Equal("undefined,false,true,called 0", realm.Execute("typeof host + ',' + Boolean(host) + ',' + (host == undefined) + ',' + host()").AsString());
    }

    [Fact]
    public void BuffersShareTheirMemory()
    {
        using var engine = new JsEngine();
        var realm = engine.CreateRealm();
        using var scope = engine.Enter();
        var external = new byte[] { 1, 2, 3, 4 };
        var buffer = realm.CreateArrayBuffer(external.AsMemory(), "key");
        var view = realm.CreateBufferView(JsBufferKind.Uint8Array, buffer, 1, 2);
        realm.GlobalObject.SetProperty("view", view);
        realm.Execute("view[0] = 42");
        Assert.Equal(42, external[1]);

        Assert.True(JsBinaryData.TryGetBufferSource(view, out var kind, out var isShared, out var bytes));
        Assert.Equal(JsBufferKind.Uint8Array, kind);
        Assert.False(isShared);
        Assert.Equal([42, 3], bytes.ToArray());

        Assert.Throws<JsException>(() => realm.Execute("view.buffer.transfer()"));
        JsBinaryData.DetachArrayBuffer(buffer, "key");
        Assert.Equal(0, realm.Execute("view.length").AsNumber());

        var shared = realm.Execute("new SharedArrayBuffer(8)");
        var block = JsBinaryData.GetSharedDataBlock(shared);
        Assert.NotNull(block);
        using var otherEngine = new JsEngine();
        var otherRealm = otherEngine.CreateRealm();
        using (otherEngine.Enter())
        {
            otherRealm.GlobalObject.SetProperty("shared", otherRealm.CreateSharedArrayBuffer(block));
        }

        otherRealm.Execute("new Uint8Array(shared)[0] = 7");
        Assert.Equal(7, block.GetSpan()[0]);

        Assert.True(realm.CreateDate(0).TryGetDateValue(out var timeValue));
        Assert.Equal(0, timeValue);
        Assert.Equal([5, 6], JsBinaryData.TryGetBufferSource(realm.CreateArrayBuffer([5, 6]), out _, out _, out var copy) ? copy.ToArray() : []);
    }

    [Fact]
    public void HostResizedBuffers_CallTheHostToResize()
    {
        using var engine = new JsEngine();
        var realm = engine.CreateRealm();
        using var scope = engine.Enter();
        var data = new byte[] { 1, 2 };
        var resizes = new List<int>();
        var buffer = realm.CreateResizableArrayBuffer(data.AsMemory(), 8, "key", (target, newByteLength) =>
        {
            resizes.Add(newByteLength);
            if (newByteLength % 2 != 0)
                throw realm.CreateException(JsErrorType.RangeError, "odd");

            var newData = new byte[newByteLength];
            data.CopyTo(newData, 0);
            data = newData;
            JsBinaryData.SetArrayBufferMemory(target, data.AsMemory());
        });
        realm.GlobalObject.SetProperty("buffer", buffer);
        Assert.Equal("true,8,2", realm.Execute("[buffer.resizable, buffer.maxByteLength, new Uint8Array(buffer).length].join()").AsString());

        realm.Execute("const view = new Uint8Array(buffer); buffer.resize(4); view[3] = 9;");
        Assert.Equal([1, 2, 0, 9], data);
        Assert.Equal("RangeError,RangeError,TypeError", realm.Execute("[5, 10].map(n => { try { buffer.resize(n); } catch (e) { return e.name; } }).concat((() => { try { buffer.transfer(); } catch (e) { return e.name; } })()).join()").AsString());
        Assert.Equal([4, 5], resizes);

        var growable = realm.Execute("new SharedArrayBuffer(4, { maxByteLength: 16 })");
        var block = JsBinaryData.GetSharedDataBlock(growable)!;
        var grows = new List<int>();
        realm.GlobalObject.SetProperty("fixed", realm.CreateSharedArrayBuffer(block, 4));
        realm.GlobalObject.SetProperty("growable", realm.CreateGrowableSharedArrayBuffer(block, (_, newByteLength) =>
        {
            grows.Add(newByteLength);
            Assert.True(block.TryGrow(newByteLength));
        }));
        Assert.Equal("false,true,8,4,16", realm.Execute("growable.grow(8); [fixed.growable, growable.growable, growable.byteLength, fixed.byteLength, growable.maxByteLength].join()").AsString());
        Assert.Equal([8], grows);
        Assert.Throws<JsException>(() => realm.Execute("fixed.grow(8)"));
    }

    [Fact]
    public void BufferViewsCreatedByTheHostAreAlignedAndInBounds()
    {
        using var engine = new JsEngine();
        var realm = engine.CreateRealm();
        using var scope = engine.Enter();
        var shared = realm.Execute("new SharedArrayBuffer(32)").AsObject();

        // The atomic operations access the elements as aligned integers
        Assert.Throws<ArgumentException>("byteOffset", () => realm.CreateBufferView(JsBufferKind.BigInt64Array, shared, 12, 1));
        Assert.Throws<ArgumentException>("byteOffset", () => realm.CreateBufferView(JsBufferKind.Int32Array, shared, 2, 1));
        Assert.Throws<ArgumentOutOfRangeException>("byteOffset", () => realm.CreateBufferView(JsBufferKind.Uint8Array, shared, -1, 1));
        Assert.Throws<ArgumentOutOfRangeException>("length", () => realm.CreateBufferView(JsBufferKind.BigInt64Array, shared, 24, 2));
        Assert.Throws<ArgumentOutOfRangeException>("length", () => realm.CreateBufferView(JsBufferKind.DataView, shared, 30, 3));

        // A DataView has no alignment
        _ = realm.CreateBufferView(JsBufferKind.DataView, shared, 3, 29);

        realm.GlobalObject.SetProperty("view", realm.CreateBufferView(JsBufferKind.BigInt64Array, shared, 8, 3));
        Assert.Equal("0,5", realm.Execute("String(Atomics.add(view, 2, 5n)) + ',' + String(Atomics.load(view, 2))").AsString());
    }

    [Fact]
    public void HostHooks()
    {
        var host = new RecordingHost();
        using var engine = new JsEngine(new JsEngineOptions { Host = host });
        var realm = engine.CreateRealm();
        realm.Execute("var p = Promise.reject(1); p.catch(() => {}); eval('1 + 1'); new Function('a', 'return a');");
        engine.RunJobs();
        Assert.Equal([JsPromiseRejectionOperation.Reject, JsPromiseRejectionOperation.Handle], host.Rejections);
        Assert.Equal(["IndirectEval|1 + 1", "Function|return a"], host.Compilations.Select(c => c.Replace("DirectEval", "IndirectEval", StringComparison.Ordinal)));
        Assert.Equal(1, host.Callbacks);
    }

    [Fact]
    public void HostHooks_AwaitContinuationRunsInTheRealmOfTheAsyncFunction()
    {
        // The awaited promise is rejected by another realm: the promise of the async function is rejected in its own realm
        var host = new RecordingHost();
        using var engine = new JsEngine(new JsEngineOptions { Host = host });
        var otherRealm = engine.CreateRealm();
        var functionRealm = engine.CreateRealm();
        using (engine.Enter())
        {
            functionRealm.GlobalObject.SetProperty("p", otherRealm.Execute("var reject; new Promise((_, r) => reject = r)"));
        }

        functionRealm.Execute("(async () => { await p; })();");
        otherRealm.Execute("reject(1);");
        engine.RunJobs();
        Assert.Equal(JsPromiseRejectionOperation.Reject, host.Rejections[^1]);
        Assert.Same(functionRealm, host.RejectionRealms[^1]);
    }

    [Fact]
    public void HostCodeForEval_IsUsedByEvalAndTheFunctionConstructor()
    {
        using var engine = new JsEngine(new JsEngineOptions { Host = new TrustedCodeHost() });
        var realm = engine.CreateRealm();

        // The code of a trusted object is its code, not the result of its toString method
        Assert.Equal("15,4,0", realm.Execute("""
            let calls = 0;
            const trusted = code => ({ trustedCode: code, toString() { calls++; return 'forged'; } });
            const f = new Function(trusted('a'), trusted('b'), trusted('return a * b'));
            [f(3, 5), eval(trusted('2 + 2')), calls].join()
            """).AsString());
    }

    [Fact]
    public void ActiveScriptOrModule()
    {
        using var engine = new JsEngine();
        var realm = engine.CreateRealm();
        using var scope = engine.Enter();
        string? url = null;
        JsSourceLocation? location = null;
        realm.GlobalObject.SetProperty("probe", realm.CreateFunction("probe", 0, (_, _) =>
        {
            url = engine.GetActiveScriptOrModule()?.Url;
            location = engine.GetCurrentLocation();
            return default;
        }));
        realm.Execute("\n  probe();", "active.js");
        Assert.Equal("active.js", url);
        Assert.Equal(new JsSourceLocation("active.js", 2, 3), location);

        // The location of a call in the concise body of an arrow function is the location of the call
        realm.Execute("[0].forEach(_ =>\n    probe());", "arrow.js");
        Assert.Equal(new JsSourceLocation("arrow.js", 2, 5), location);

        // The location of a method call is the location of the name of the method
        realm.Execute("var o = { m: probe };\no.\n  m();", "method.js");
        Assert.Equal(new JsSourceLocation("method.js", 3, 3), location);
        Assert.Null(engine.GetActiveScriptOrModule());

        // The script of a dynamic function is the script that created it, not the script that calls it
        realm.Execute("var dynamic = new Function('probe()'); var dynamicGenerator = new (function* () {}).constructor('probe()');", "creator.js");
        realm.Execute("dynamic();", "caller.js");
        Assert.Equal("creator.js", url);
        realm.Execute("dynamicGenerator().next();", "caller.js");
        Assert.Equal("creator.js", url);

        // A dynamic function created by the host has no script: the script of its caller is the active one
        realm.GlobalObject.SetProperty("hostDynamic", engine.Construct(realm.Execute("Function"), ["probe()"]));
        realm.Execute("hostDynamic();", "caller.js");
        Assert.Equal("caller.js", url);
    }

    [Fact]
    public void ExecutionContextDepth()
    {
        using var engine = new JsEngine();
        var realm = engine.CreateRealm();
        using var scope = engine.Enter();
        var depths = new List<int>();
        realm.GlobalObject.SetProperty("probe", realm.CreateFunction("probe", 0, (_, _) =>
        {
            depths.Add(engine.ExecutionContextDepth);
            return default;
        }));
        Assert.Equal(0, engine.ExecutionContextDepth);

        // A .NET function does not push an execution context: the depth is the one of its caller
        realm.Execute("probe(); (function f() { probe(); })(); probe.call(null);", "depth.js");
        Assert.Equal(depths[0] + 1, depths[1]);
        Assert.Equal(depths[0], depths[2]);

        // The script contexts pushed by the host count
        using (engine.EnterActiveScriptOrModule(scriptOrModule: null))
        {
            Assert.Equal(1, engine.ExecutionContextDepth);
        }

        Assert.Equal(0, engine.ExecutionContextDepth);
    }

    [Fact]
    public void ExecutionLimits()
    {
        using (var engine = new JsEngine(new JsEngineOptions { MaxStatements = 100 }))
        {
            var realm = engine.CreateRealm();
            Assert.Equal(10, realm.Execute("var i = 0; while (i < 10) i++; i").AsNumber());
            var exception = Assert.Throws<JsTerminationException>(() => realm.Execute("for (;;) {}"));
            Assert.Equal(JsTerminationReason.StatementLimit, exception.Reason);

            // A recursion without loops counts its calls; the limit applies to each entry
            exception = Assert.Throws<JsTerminationException>(() => realm.Execute("function f(n) { return n < 2 ? n : f(n - 1) + f(n - 2); } f(30)"));
            Assert.Equal(JsTerminationReason.StatementLimit, exception.Reason);
            Assert.Equal(3, realm.Execute("1 + 2").AsNumber());

            // An endless recursion of tail calls never exceeds the recursion limit: it is a loop
            exception = Assert.Throws<JsTerminationException>(() => realm.Execute("'use strict'; function g() { return g(); } g()"));
            Assert.Equal(JsTerminationReason.StatementLimit, exception.Reason);
        }

        using (var engine = new JsEngine(new JsEngineOptions { RegExpTimeout = TimeSpan.FromMilliseconds(50) }))
        {
            var realm = engine.CreateRealm();
            Assert.True(realm.Execute("/^(a+)+$/.test('aaaa')").AsBoolean());
            var exception = Assert.Throws<JsTerminationException>(() => realm.Execute("/^(a+)+$/.test('a'.repeat(40) + 'b')"));
            Assert.Equal(JsTerminationReason.Timeout, exception.Reason);
        }

        using (var engine = new JsEngine(new JsEngineOptions { MemoryLimit = 1024 * 1024 }))
        {
            var exception = Assert.Throws<JsTerminationException>(() => engine.CreateRealm().Execute("var a = []; for (;;) a.push({});"));
            Assert.Equal(JsTerminationReason.MemoryLimit, exception.Reason);
        }

        using var cancellation = new CancellationTokenSource();
        using (var engine = new JsEngine(new JsEngineOptions { CancellationToken = cancellation.Token }))
        {
            var realm = engine.CreateRealm();
            using var scope = engine.Enter();
            engine.CheckInterrupt();
            realm.GlobalObject.SetProperty("check", realm.CreateFunction("check", 0, (_, _) =>
            {
                cancellation.Cancel();
                engine.CheckInterrupt();
                return default;
            }));
            var exception = Assert.Throws<JsTerminationException>(() => realm.Execute("check()"));
            Assert.Equal(JsTerminationReason.Canceled, exception.Reason);
        }
    }

    // A built-in function has no interrupt point: it checks the memory limit before a large allocation, and while its
    // result grows. Without these checks, each script allocates gigabytes.
    [Theory]
    [InlineData("'abc'.padStart(466943029)")]
    [InlineData("'abc'.padEnd(466943029, 'xy')")]
    [InlineData("'abc'.repeat(150000000)")]
    [InlineData("try { 'a'.repeat(5e8) } catch { }")]
    [InlineData("let s = 'a'; for (let i = 0; i < 28; i++) s += s; s.at(-1)")]
    [InlineData("'a'.repeat(1 << 16).replaceAll('a', 'b'.repeat(400))")]
    [InlineData("'a'.repeat(1 << 16).replace(/a/g, '$&'.repeat(200))")]
    [InlineData("Array(5e6).join('x'.repeat(100))")]
    [InlineData("Array(1e8).join('x')")]
    [InlineData("new Uint8Array(1e8).join('x'.repeat(100))")]
    [InlineData("JSON.stringify(Array(1e8))")]
    [InlineData("JSON.stringify('\\u0001'.repeat(1 << 22))")]
    [InlineData("String.raw({ raw: Array(1e7).fill('x'.repeat(100)) })")]
    [InlineData("escape('\\u0100'.repeat(1 << 22))")]
    [InlineData("encodeURIComponent('\\u0800'.repeat(1 << 22))")]
    [InlineData("'x'.link('\"'.repeat(1 << 22))")]
    [InlineData("'\\uFDFA'.repeat(1 << 20).normalize('NFKD')")]
    [InlineData("RegExp.escape('\\u2028'.repeat(1 << 21))")]
    [InlineData("new RegExp('\\u2028'.repeat(1 << 20)).source")]
    [InlineData("RegExp.prototype.toString.call({ source: 'a'.repeat(1 << 22), flags: 'a'.repeat(1 << 21) })")]
    [InlineData("const re = /a/; re.exec = () => ({ length: 1 << 23, 0: 'a', index: 0 }); 'a'.replace(re, 'b')")]
    [InlineData("const re = /a/g; re.exec = () => ({ length: 1, 0: 'a', index: 0 }); 'a'.replace(re, 'b')")]
    [InlineData("class C extends RegExp { exec() { return { length: 1 << 23 }; } } 'ab'.split(new C('a'))")]
    [InlineData("Array.from({ length: 1e8 })")]
    [InlineData("Array(1e8).fill(0)")]
    [InlineData("new ArrayBuffer(2e9)")]
    [InlineData("new Float64Array(2.5e8)")]
    [InlineData("Object.keys('a'.repeat(1 << 22))")]
    [InlineData("'x'.replace('x', '$$'.repeat(1 << 21))")]
    [InlineData("'x'.replace(/(?<n>x)/, '$<'.repeat(1 << 21))")]
    [InlineData("1n << 200000000n")]
    [InlineData("3n ** 200000000n")]
    [InlineData("let a = 1n << 100000000n; a * (a - 1n)")]
    [InlineData("(1n << 50000000n).toString()")]
    [InlineData("(1n << 100000000n).toString(16)")]
    [InlineData("new Intl.ListFormat('en').formatToParts(new Array(2e5).fill('a'))")]
    public void ExecutionLimits_MemoryLimitStopsBuiltins(string code)
    {
        using var engine = new JsEngine(new JsEngineOptions { MemoryLimit = 16 * 1024 * 1024 });
        var exception = Assert.Throws<JsTerminationException>(() => engine.CreateRealm().Execute(code));
        Assert.Equal(JsTerminationReason.MemoryLimit, exception.Reason);
    }

    // The parts of the list are not created when they do not fit in the limit
    [Theory]
    [InlineData("format")]
    [InlineData("formatToParts")]
    public void ExecutionLimits_ListFormatChecksTheMemoryLimitBeforeItCreatesTheParts(string method)
    {
        const long Limit = 32 * 1024 * 1024;
        using var engine = new JsEngine(new JsEngineOptions { MemoryLimit = Limit });
        var realm = engine.CreateRealm();
        realm.Execute("var list = new Array(3e5).fill('a'); var listFormat = new Intl.ListFormat('en'); listFormat.formatToParts(['a', 'b', 'c'])");
        var start = GC.GetAllocatedBytesForCurrentThread();
        var exception = Assert.Throws<JsTerminationException>(() => realm.Execute($"listFormat.{method}(list)"));
        Assert.Equal(JsTerminationReason.MemoryLimit, exception.Reason);
        Assert.InRange(GC.GetAllocatedBytesForCurrentThread() - start, 0, Limit);
    }

    [Fact]
    public void ExecutionLimits_ListFormatCountsItsWork()
    {
        using var engine = new JsEngine();
        var realm = engine.CreateRealm();
        realm.Execute("var list = new Array(1e5).fill('a'); var listFormat = new Intl.ListFormat('en')");
        var start = engine.WorkCounter;
        Assert.Equal(199_999, realm.Execute("listFormat.formatToParts(list).length").AsNumber());
        Assert.True(engine.WorkCounter - start > 1_000_000);
    }

    // No code runs between the copies of an error that goes through nested wrapped functions: each copy checks the limits
    [Fact]
    public void ExecutionLimits_ErrorThroughManyShadowRealmBoundaries()
    {
        const string Code = "var f = new ShadowRealm().evaluate('f => f'); var m = 'a'.repeat(1e6); var g = () => { throw new Error(m) }; for (var i = 0; i < 200; i++) g = f(g);";
        const string Call = "try { g() } catch (e) { e.message }";
        using (var engine = new JsEngine())
        {
            var realm = engine.CreateRealm();
            realm.Execute(Code);
            var start = engine.WorkCounter;
            Assert.Equal("An exception crossed the boundary of a ShadowRealm: " + new string('a', 1_000_000), realm.Execute(Call).AsString());
            Assert.True(engine.WorkCounter - start > 200_000_000);
        }

        const long Limit = 64 * 1024 * 1024;
        using (var engine = new JsEngine(new JsEngineOptions { MemoryLimit = Limit }))
        {
            var realm = engine.CreateRealm();
            realm.Execute(Code);
            var start = GC.GetAllocatedBytesForCurrentThread();
            var exception = Assert.Throws<JsTerminationException>(() => realm.Execute(Call));
            Assert.Equal(JsTerminationReason.MemoryLimit, exception.Reason);
            Assert.InRange(GC.GetAllocatedBytesForCurrentThread() - start, 0, Limit + (4 * 1024 * 1024));
        }
    }

    // The parsers check the limits while they run, not only once their result is allocated
    [Theory]
    [InlineData("JSON.parse('['.repeat(1 << 22))")]
    [InlineData("JSON.parse('[' + '0,'.repeat(1 << 22) + '0]')")]
    [InlineData("JSON.parse('[' + '[],'.repeat(1 << 21) + '0]')")]
    [InlineData("JSON.parse('['.repeat(1 << 21) + '0' + ']'.repeat(1 << 21), (key, value) => value)")]
    [InlineData("JSON.parse('\"' + '\\\\n'.repeat(1 << 22) + '\"')")]
    [InlineData("new RegExp('(?:)|'.repeat(1 << 21))")]
    [InlineData("new RegExp('\\\\p{RGI_Emoji}'.repeat(1 << 14), 'v')")]
    [InlineData("new RegExp('[\\\\W\\\\D]'.repeat(1 << 16), 'iv')")]
    [InlineData("eval('/' + '[\\\\W\\\\D]'.repeat(1 << 16) + '/iv')")]
    public void ExecutionLimits_LimitsStopTheParsers(string code)
    {
        // The strings take up to 26 MB
        using (var engine = new JsEngine(new JsEngineOptions { MemoryLimit = 48 * 1024 * 1024 }))
        {
            var realm = engine.CreateRealm();
            var allocatedBytes = GC.GetAllocatedBytesForCurrentThread();
            var exception = Assert.Throws<JsTerminationException>(() => realm.Execute(code));
            Assert.Equal(JsTerminationReason.MemoryLimit, exception.Reason);
            Assert.InRange(GC.GetAllocatedBytesForCurrentThread() - allocatedBytes, 0, 80L * 1024 * 1024);
        }

        using (var engine = new JsEngine(new JsEngineOptions { Timeout = TimeSpan.FromMilliseconds(5) }))
        {
            var realm = engine.CreateRealm();
            var stopwatch = System.Diagnostics.Stopwatch.StartNew();
            var exception = Assert.Throws<JsTerminationException>(() => realm.Execute(code));
            Assert.Equal(JsTerminationReason.Timeout, exception.Reason);
            Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds(20), $"Elapsed: {stopwatch.Elapsed}");
        }
    }

    // A token of a pattern has no maximum length: each of its characters counts, so the parser checks the limits in the middle
    // of a token. The limits are checked every 4,096 units of work. The scan of the groups counts the 3,000 characters of the
    // pattern once: only the work of the token itself reaches the next check.
    [Theory]
    [InlineData("(?<", "a", ">x)", "")]
    [InlineData("(?<a>x)\\k<", "a", ">", "")]
    [InlineData("a{", "9", "}", "")]
    [InlineData("a{", "0", "}", "")]
    [InlineData("a{1,", "9", "}", "")]
    [InlineData("a{", "9", "", "")]
    [InlineData("\\", "9", "", "")]
    [InlineData("\\u{", "0", "61}", "u")]
    [InlineData("[\\u{", "0", "61}]", "v")]
    [InlineData("\\p{", "a", "}", "u")]
    [InlineData("\\p{Script=", "a", "}", "v")]
    public void ExecutionLimits_CancellationStopsTheRegExpParserInALongToken(string prefix, string repeated, string suffix, string flags)
    {
        AssertCancellationStopsTheRegExpParser(prefix + string.Concat(Enumerable.Repeat(repeated, 3000)) + suffix, flags);
    }

    // The error is at the first character, but the groups of the whole pattern are counted first
    [Fact]
    public void ExecutionLimits_CancellationStopsTheScanOfTheRegExpGroups()
    {
        AssertCancellationStopsTheRegExpParser(")" + new string('a', 5000), "");
    }

    private static void AssertCancellationStopsTheRegExpParser(string pattern, string flagsText)
    {
        Assert.True(RegExpFlagsExtensions.TryParse(flagsText, out var flags));

        using var cancellation = new CancellationTokenSource();
        using var engine = new JsEngine(new JsEngineOptions { CancellationToken = cancellation.Token });
        var realm = engine.CreateRealm();
        bool? isValid = null;
        using (engine.Enter())
        {
            // The token is canceled in a .NET function, so that no code of the script runs before the parser
            realm.GlobalObject.SetProperty("parse", realm.CreateFunction("parse", 0, (thisValue, arguments) =>
            {
                cancellation.Cancel();
                isValid = RegExpParser.TryParse(pattern, flags, out _, out _);
                return JsValue.Undefined;
            }));
        }

        var exception = Assert.Throws<JsTerminationException>(() => realm.Execute("parse()"));
        Assert.Equal(JsTerminationReason.Canceled, exception.Reason);
        Assert.Null(isValid);
    }

    [Theory]
    [InlineData("/a{99999999999999999999}/.test('a'.repeat(100))", false)]
    [InlineData("/^a{0,99999999999999999999}$/.test('a'.repeat(100))", true)]
    [InlineData("/^a{2147483647}$/.test('aa')", false)]
    [InlineData("/^a{00000000000000000000000002}$/.test('aa')", true)]
    [InlineData("/^a{00000000000000000000000002,3}$/.test('aaa')", true)]
    [InlineData("/^(a)\\99999999999999999999$/.test('a' + '9'.repeat(20))", true)]
    [InlineData("/^\\u{0000000000000000000000061}$/u.test('a')", true)]
    public void RegExp_NumbersWithManyDigits(string code, bool expected)
    {
        using var engine = new JsEngine();
        Assert.Equal(expected, engine.CreateRealm().Execute(code).AsBoolean());
    }

    [Fact]
    public void ExecutionLimits_BuiltinsWithinTheLimits()
    {
        using var engine = new JsEngine(new JsEngineOptions { MemoryLimit = 64 * 1024 * 1024 });
        var realm = engine.CreateRealm();
        Assert.Equal(1 << 22, realm.Execute("'a'.repeat(1 << 22).normalize('NFKD').length").AsNumber());
        Assert.Equal((1 << 20) + 2, realm.Execute("('a'.repeat(1 << 20) + '\\u00E9').normalize('NFD').length").AsNumber());
        Assert.Equal(1 << 22, realm.Execute("'ab'.repeat(1 << 20).padEnd(1 << 22, 'xy').length").AsNumber());
        Assert.Equal((1 << 20) * 2, realm.Execute("'a'.repeat(1 << 20).replaceAll('a', 'bc').length").AsNumber());
        Assert.Equal(((1 << 20) * 2) + 1, realm.Execute("'a'.repeat(1 << 20).replaceAll('', '-').length").AsNumber());
        Assert.Equal("-a-b-c-,.a.b.,a,b,", realm.Execute("['abc'.replaceAll('', '-'), 'ab'.replaceAll('', () => '.'), 'a,b,'.split(',')].join()").AsString());
        Assert.Equal(((1 << 18) * 5) - 2, realm.Execute("Array(1 << 18).fill('abc').join(', ').length").AsNumber());
        Assert.Equal(1 << 20, realm.Execute("let s = 'a'; for (let i = 0; i < 20; i++) s += s; s.length").AsNumber());
        Assert.Equal(1_000_000, realm.Execute("BigInt('7'.repeat(1_000_000)).toString().length").AsNumber());
        Assert.Equal(3_000_000, realm.Execute("((1n << 3_000_000n) - 1n).toString(2).length").AsNumber());
        Assert.Equal(3_169_926, realm.Execute("let n = 3n ** 1_000_000n; (n * (n + 1n)).toString(2).length").AsNumber());
    }

    // The large BigInt operations are split into parts, and the limits are checked between the parts: a single operation
    // could otherwise run for hours (3n ** 600000000n has 950 million bits).
    [Theory]
    [InlineData("3n ** 600000000n")]
    [InlineData("let a = (1n << 500000000n) - 1n; a * (a - 2n)")]
    [InlineData("let b = (1n << 500000000n) - 1n; b * b")]
    [InlineData("BigInt('1'.repeat(30000000))")]
    [InlineData("((1n << 300000000n) - 1n).toString()")]
    [InlineData("((1n << 300000000n) - 1n).toString(36)")]
    [InlineData("((1n << 1073741823n) - 1n) / ((1n << 536870912n) - 3n)")]
    [InlineData("((1n << 1073741823n) - 1n) % ((1n << 805306368n) - 3n)")]
    [InlineData("((1n << 1073741823n) - 1n) / ((1n << 1048576n) - 3n)")]
    public void ExecutionLimits_TimeoutStopsBigIntOperations(string code)
    {
        using (var engine = new JsEngine(new JsEngineOptions { Timeout = TimeSpan.FromMilliseconds(200) }))
        {
            var stopwatch = Stopwatch.StartNew();
            var exception = Assert.Throws<JsTerminationException>(() => engine.CreateRealm().Execute(code));
            Assert.Equal(JsTerminationReason.Timeout, exception.Reason);
            Assert.True(stopwatch.Elapsed < TimeSpan.FromMinutes(1), $"Elapsed: {stopwatch.Elapsed}");
        }

        using var cancellation = new CancellationTokenSource(TimeSpan.FromMilliseconds(200));
        using (var engine = new JsEngine(new JsEngineOptions { CancellationToken = cancellation.Token }))
        {
            var stopwatch = Stopwatch.StartNew();
            var exception = Assert.Throws<JsTerminationException>(() => engine.CreateRealm().Execute(code));
            Assert.Equal(JsTerminationReason.Canceled, exception.Reason);
            Assert.True(stopwatch.Elapsed < TimeSpan.FromMinutes(1), $"Elapsed: {stopwatch.Elapsed}");
        }
    }

    // BigInteger converts a number of this size to decimal in quadratic time before .NET 11 (about 25 seconds), and cannot be interrupted
    [Theory]
    [InlineData("((1n << 4000000n) - 1n).toLocaleString('fr')")]
    [InlineData("new Intl.NumberFormat('fr').format((1n << 4000000n) - 1n)")]
    public void ExecutionLimits_TimeoutStopsBigIntLocaleFormatting(string code)
    {
        using var engine = new JsEngine(new JsEngineOptions { Timeout = TimeSpan.FromMilliseconds(100) });
        var stopwatch = Stopwatch.StartNew();
        var exception = Assert.Throws<JsTerminationException>(() => engine.CreateRealm().Execute(code));
        Assert.Equal(JsTerminationReason.Timeout, exception.Reason);
        Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds(15), $"Elapsed: {stopwatch.Elapsed}");
    }

    // BigInteger formats a number of 2^20 bits at once when no limit applies. The timeout elapses during the formatting, and
    // the work counted before the script stops shows that the rest of the number was not formatted: it does not depend on
    // the speed of the machine.
    [Theory]
    [InlineData("x.toString()")]
    [InlineData("`${x}`")]
    [InlineData("x.toString(36)")]
    [InlineData("new Intl.NumberFormat('en', { useGrouping: false }).format(x)")]
    public void ExecutionLimits_TimeoutStopsBigIntFormattingBetweenItsParts(string code)
    {
        var script = JsPreparedScript.Parse(code);
        using var engine = new JsEngine(new JsEngineOptions { Timeout = TimeSpan.FromMinutes(5) });
        var realm = engine.CreateRealm();
        Assert.Equal(1 << 20, realm.Execute("var x = -(1n << 1048576n) + 1n; (-x).toString(2).length").AsNumber());

        var start = engine.WorkCounter;
        var text = realm.Execute(script).AsString();
        var work = engine.WorkCounter - start;
        if (!code.Contains("36", StringComparison.Ordinal))
        {
            Assert.Equal((-(BigInteger.One << (1 << 20)) + 1).ToString(CultureInfo.InvariantCulture), text);
        }

        engine.Options.Timeout = TimeSpan.FromMilliseconds(1);
        start = engine.WorkCounter;
        var exception = Assert.Throws<JsTerminationException>(() => realm.Execute(script));
        Assert.Equal(JsTerminationReason.Timeout, exception.Reason);
        var workBeforeStop = engine.WorkCounter - start;
        Assert.True(workBeforeStop < work, $"Work: {workBeforeStop} of {work}");
    }

    // The compiler converts a BigInt literal used as a property key to its decimal digits. As above, the work counted before
    // the script stops shows that the limits are checked during the conversion. The code is compiled while a script runs: by
    // eval, by the Function constructor, or by the first call of a function. The hexadecimal digits are parsed in linear time,
    // and the scripts do nothing else that counts work once the key is converted.
    [Theory]
    [InlineData("", "eval('var o = { ' + key + ': 1 }; 1')")]
    [InlineData("", "eval('var o = class { static ' + key + '() { } }; 1')")]
    [InlineData("", "eval('var { ' + key + ': o = null } = {}; 1')")]
    [InlineData("", "new Function('o = { ' + key + ': 1 }; return 1')()")]
    [InlineData("eval('function f() { o = { ' + key + ': 1 }; return 1; }')", "f()")]
    public void ExecutionLimits_TimeoutStopsBigIntPropertyKeysBetweenTheirParts(string setup, string code)
    {
        setup = "var o = null; var key = '0x' + 'f'.repeat(1 << 19) + 'n'; " + setup;

        long work;
        using (var engine = new JsEngine(new JsEngineOptions { Timeout = TimeSpan.FromMinutes(5) }))
        {
            var realm = engine.CreateRealm();
            realm.Execute(setup);
            var start = engine.WorkCounter;
            Assert.Equal(1, realm.Execute(code).AsNumber());
            work = engine.WorkCounter - start;
        }

        using (var engine = new JsEngine())
        {
            var realm = engine.CreateRealm();
            realm.Execute(setup);
            engine.Options.Timeout = TimeSpan.FromMilliseconds(1);
            var start = engine.WorkCounter;
            var exception = Assert.Throws<JsTerminationException>(() => realm.Execute(code));
            Assert.Equal(JsTerminationReason.Timeout, exception.Reason);
            var workBeforeStop = engine.WorkCounter - start;
            Assert.True(workBeforeStop < work, $"Work: {workBeforeStop} of {work}");

            // The code whose compilation was stopped can be compiled again
            engine.Options.Timeout = null;
            Assert.Equal(1, realm.Execute(code).AsNumber());
            Assert.True(realm.Execute("o === null || Object.getOwnPropertyNames(o).includes(BigInt(key.slice(0, -1)).toString())").AsBoolean());
        }
    }

    [Fact]
    public void ExecutionLimits_TimeoutStopsBuiltins()
    {
        using var engine = new JsEngine(new JsEngineOptions { Timeout = TimeSpan.FromMilliseconds(200) });
        var exception = Assert.Throws<JsTerminationException>(() => engine.CreateRealm().Execute("Array.prototype.indexOf.call(new Proxy({ length: 1e9 }, {}), 1)"));
        Assert.Equal(JsTerminationReason.Timeout, exception.Reason);
    }

    // The work is counted while the operation runs, and not only before or after: a list can have two billion keys, and a
    // string half a billion characters
    [Theory]
    [InlineData("value = new Uint8Array(1 << 20)", "Object.getOwnPropertySymbols(value)")]
    [InlineData("value = new String('a'.repeat(1 << 20))", "Object.getOwnPropertySymbols(value)")]
    [InlineData("value = '$$'.repeat(1 << 19)", "'x'.replace('x', value)")]
    [InlineData("value = '$x'.repeat(1 << 19)", "'x'.replace('x', value)")]
    [InlineData("value = '$9'.repeat(1 << 19)", "'x'.replace(/x/, value)")]
    [InlineData("value = '$<>'.repeat(1 << 19)", "'x'.replace(/(?<n>x)/, value)")]
    [InlineData("value = 'a%'.repeat(1 << 19)", "unescape(value)")]
    [InlineData("value = 'a%41'.repeat(1 << 19)", "decodeURIComponent(value)")]
    [InlineData("value = 'a '.repeat(1 << 19)", "encodeURIComponent(value)")]
    [InlineData("value = 'a '.repeat(1 << 19)", "escape(value)")]
    [InlineData("value = '0.' + '0'.repeat(1 << 21)", "Number(value)")]
    [InlineData("value = '1'.repeat(1 << 21)", "Number(value)")]
    [InlineData("value = '1'.repeat(1 << 21)", "JSON.parse(value)")]
    [InlineData("value = '1.' + '1'.repeat(1 << 21)", "parseFloat(value)")]
    [InlineData("value = 'z'.repeat(1 << 21)", "parseInt(value, 36)")]
    [InlineData("value = ' '.repeat(1 << 21)", "Number(value)")]
    [InlineData("value = (1n << 2097152n) - 1n", "value.toString(2)")]
    [InlineData("value = new Uint16Array(1 << 21)", "value.sort()")]
    [InlineData("value = new Float32Array(1 << 21)", "value.sort()")]
    [InlineData("value = '1'.repeat(1 << 21)", "eval(value)")]
    [InlineData("value = '0x' + '1'.repeat(1 << 21)", "eval(value)")]
    [InlineData("value = 'var ' + 'a'.repeat(1 << 21)", "eval(value)")]
    [InlineData("value = 'var ' + '\\u00E9'.repeat(1 << 21)", "eval(value)")]
    [InlineData("value = 'class A { #' + 'a'.repeat(1 << 21) + ' }'", "eval(value)")]
    [InlineData("value = '\\'' + 'a'.repeat(1 << 21) + '\\''", "eval(value)")]
    [InlineData("value = '\\'' + '\\\\a'.repeat(1 << 20) + '\\''", "eval(value)")]
    [InlineData("value = '`' + 'a'.repeat(1 << 21) + '`'", "eval(value)")]
    [InlineData("value = '/' + 'a'.repeat(1 << 21) + '/'", "eval(value)")]
    [InlineData("value = '\\n'.repeat(1 << 21)", "eval(value)")]
    [InlineData("value = 'a' + '\\u0301'.repeat(1 << 21)", "new Intl.Segmenter('en').segment(value).containing(0)")]
    [InlineData("value = 'a' + '\\u0301'.repeat(1 << 21)", "new Intl.Segmenter('en', { granularity: 'sentence' }).segment(value).containing(0)")]
    [InlineData("value = 'a' + '\\u0301'.repeat(1 << 21)", "new Intl.Segmenter('en', { granularity: 'word' }).segment(value).containing(0)")]
    [InlineData("value = '\\u0E01'.repeat(1 << 20)", "new Intl.Segmenter('th', { granularity: 'word' }).segment(value).containing(0)")]
    [InlineData("value = '\\u6F22'.repeat(1 << 20)", "new Intl.Segmenter('zh', { granularity: 'word' }).segment(value).containing(0)")]
    [InlineData("value = 'en-x' + '-a'.repeat(1 << 20)", "Intl.getCanonicalLocales(value)")]
    [InlineData("value = 'en' + '-abcde'.repeat(1 << 18)", "try { Intl.getCanonicalLocales(value) } catch { }")]
    [InlineData("value = 'abcde' + '-abcde'.repeat(1 << 18)", "try { new Intl.Locale('en', { variants: value }) } catch { }")]
    [InlineData("value = 'abcde' + '-abcde'.repeat(1 << 18)", "new Intl.Locale('en', { calendar: value })")]
    [InlineData("value = '2020-01-01' + '[a=b]'.repeat(1 << 19)", "Temporal.PlainDate.from(value)")]
    [InlineData("value = '2020-01-01[a=' + 'a'.repeat(1 << 21) + ']'", "Temporal.PlainDate.from(value)")]
    [InlineData("value = 'P' + '0'.repeat(1 << 21) + 'D'", "Temporal.Duration.from(value)")]
    [InlineData("value = (1n << 100000n) - 1n", "eval('value * value,'.repeat(200) + '1')")]
    [InlineData("value = (1n << 100000n) - 1n", "eval('value ** 2n,'.repeat(200) + '1')")]
    [InlineData("value = 3n", "eval('value ** 100000n,'.repeat(200) + '1')")]
    public void ExecutionLimits_LongOperationsCheckTheLimitsWhileTheyRun(string setup, string code)
    {
        var script = JsPreparedScript.Parse("expire(); " + code);
        using var cancellation = new CancellationTokenSource();
        using var engine = new JsEngine(new JsEngineOptions { CancellationToken = cancellation.Token });
        var realm = engine.CreateRealm();
        TimeSpan? timeout = null;
        using (engine.Enter())
        {
            realm.GlobalObject.SetProperty("expire", realm.CreateFunction("expire", 0, (_, _) =>
            {
                engine.Options.Timeout = timeout;
                return JsValue.Undefined;
            }));
        }

        realm.Execute("var " + setup);
        var start = engine.WorkCounter;
        realm.Execute(script);
        var work = engine.WorkCounter - start;
        Assert.True(work >= 1_000_000, $"Work: {work}");

        // A timeout set while the script runs starts at the next check, and no timer is armed before: only the counted work
        // makes the operation check the limits. The first check starts the timeout and the second one stops the operation,
        // whose remaining work is not done. An operation can count the work of a vectorized search at once, so the work done
        // before the second check has no fixed bound.
        timeout = TimeSpan.FromTicks(1);
        start = engine.WorkCounter;
        var exception = Assert.Throws<JsTerminationException>(() => realm.Execute(script));
        Assert.Equal(JsTerminationReason.Timeout, exception.Reason);
        Assert.InRange(engine.WorkCounter - start, 1, work - (1 << 18));
    }

    // The memory limit is checked before the large buffers of an operation are created, and not only once it returns
    [Theory]
    [InlineData("'2020-01-01' + '[a=b]'.repeat(1e6)", "Temporal.PlainDate.from(value)")]
    [InlineData("'P' + '9'.repeat(1e7) + 'D'", "try { Temporal.Duration.from(value) } catch { }")]
    [InlineData("'\\u0E01'.repeat(5e6)", "new Intl.Segmenter('th', { granularity: 'word' }).segment(value).containing(0)")]
    [InlineData("'\\u6F22'.repeat(5e6)", "new Intl.Segmenter('zh', { granularity: 'word' }).segment(value).containing(0)")]
    [InlineData("'\\u3300'.repeat(1e6)", "new Intl.Segmenter('ja', { granularity: 'word' }).segment(value).containing(0)")]
    [InlineData("'en-' + 'abcde-'.repeat(1e6) + 'abcde'", "try { Intl.getCanonicalLocales(value) } catch { }")]
    [InlineData("'en-u-' + 'abcde-'.repeat(1e6) + 'abcde'", "Intl.getCanonicalLocales(value)")]
    [InlineData("(1n << 120000000n)", "value + 1n")]
    [InlineData("(1n << 120000000n)", "~value")]
    [InlineData("(1n << 120000000n)", "value >> 1n")]
    [InlineData("(1n << 120000000n)", "1n << 100000000n")]
    [InlineData("(1n << 120000000n)", "BigInt.asIntN(100000000, value)")]
    [InlineData("(1n << 120000000n)", "BigInt.asUintN(100000000, -1n)")]
    [InlineData("'\\u0301'.repeat(2e6)", "value.normalize('NFD')")]
    [InlineData("'class A{' + Array.from({ length: 5e4 }, (_, i) => '#a' + i + ';').join('') + '}'", "eval(value)")]
    [InlineData("'[\\\\q{' + 'a'.repeat(5e5) + '|' + 'a'.repeat(5e5) + 'b}]'", "new RegExp(value, 'v')")]
    [InlineData("'a'.repeat(15e6)", "Iterator.from([value]).join('')")]
    [InlineData("'a'.repeat(15e6)", "new Intl.ListFormat('en').format([value, value])")]
    [InlineData("'a'.repeat(15e6)", "String.raw({ raw: [value] })")]
    [InlineData("'a'.repeat(15e6)", "[value].toLocaleString()")]
    [InlineData("'a'.repeat(15e6)", "value.replace('a', 'b')")]
    [InlineData("'a'.repeat(15e6)", "JSON.stringify([value])")]
    [InlineData("'\\'' + 'a'.repeat(5e6) + '\\''", "eval(value)")]
    [InlineData("'/*' + 'a'.repeat(1e7) + '*/'", "eval(value)")]
    [InlineData("(1n << 2999000n) - 1n", "new Intl.NumberFormat('en').formatToParts(value)")]
    [InlineData("(1n << 2999000n) - 1n", "new Intl.NumberFormat('en').formatRangeToParts(value, value + 1n)")]
    [InlineData("Array.prototype.fill.call({ length: 2 ** 31 }, 1, 1e7, 1e7 + 5e5)", "Array.prototype.fill.call(value, 1, 2e7, 2e7 + 1e5)")]
    [InlineData("new Set(Array.from({ length: 5e5 }, (_, i) => i))", "for (let i = 5e5; i < 6e5; i++) value.add(i)")]
    [InlineData("new Map(Array.from({ length: 5e5 }, (_, i) => [i, i]))", "for (let i = 5e5; i < 6e5; i++) value.set(i, i)")]
    public void ExecutionLimits_LongOperationsCheckTheMemoryLimitBeforeTheyAllocate(string setup, string code)
    {
        const long Limit = 16 * 1024 * 1024;
        using var engine = new JsEngine();
        var realm = engine.CreateRealm();
        realm.Execute("var value = " + setup + "; if (typeof value === 'string') value.indexOf('\\0');");
        var script = JsPreparedScript.Parse(code);

        engine.Options.MemoryLimit = Limit;
        var allocated = GC.GetAllocatedBytesForCurrentThread();
        try
        {
            realm.Execute(script);
        }
        catch (JsTerminationException ex)
        {
            Assert.Equal(JsTerminationReason.MemoryLimit, ex.Reason);
        }

        allocated = GC.GetAllocatedBytesForCurrentThread() - allocated;
        Assert.True(allocated < Limit * 3 / 2, $"Allocated: {allocated} bytes");
    }

    // The search of a literal prefix or of the first characters of a pattern has no backtracking step: it counts the
    // code units it scans, so a long search checks the limits too. The input comes from the host, so the search is the
    // first code that checks the limits.
    [Theory]
    [InlineData("/[ab]/.test(s)")]
    [InlineData("/[ab]/u.test(s)")]
    [InlineData("/\\d/.test(s)")]
    [InlineData("/ab/.test(s)")]
    [InlineData("/ab/i.test(s)")]
    [InlineData("/[^x]/.test(s)")]
    [InlineData("/\\s+$/.test(s)")]
    public void ExecutionLimits_RegExpSearchChecksTheLimits(string code)
    {
        var input = new string('x', 4_000_000);
        using (var engine = new JsEngine(new JsEngineOptions { RegExpTimeout = TimeSpan.FromTicks(1) }))
        {
            var realm = engine.CreateRealm();
            using (engine.Enter())
            {
                realm.GlobalObject.SetProperty("s", input);
            }

            var exception = Assert.Throws<JsTerminationException>(() => realm.Execute(code));
            Assert.Equal(JsTerminationReason.Timeout, exception.Reason);
        }

        using (var engine = new JsEngine(new JsEngineOptions { Timeout = TimeSpan.FromTicks(1) }))
        {
            var realm = engine.CreateRealm();
            using (engine.Enter())
            {
                realm.GlobalObject.SetProperty("s", input);
            }

            var exception = Assert.Throws<JsTerminationException>(() => realm.Execute(code));
            Assert.Equal(JsTerminationReason.Timeout, exception.Reason);
        }

        using var cancellation = new CancellationTokenSource();
        using (var engine = new JsEngine(new JsEngineOptions { CancellationToken = cancellation.Token }))
        {
            var realm = engine.CreateRealm();
            using (engine.Enter())
            {
                realm.GlobalObject.SetProperty("s", input);
                realm.GlobalObject.SetProperty("cancel", realm.CreateFunction("cancel", 0, (_, _) =>
                {
                    cancellation.Cancel();
                    return default;
                }));
            }

            var exception = Assert.Throws<JsTerminationException>(() => realm.Execute("cancel(); " + code));
            Assert.Equal(JsTerminationReason.Canceled, exception.Reason);
        }

        using (var engine = new JsEngine(new JsEngineOptions { RegExpTimeout = TimeSpan.FromSeconds(30), Timeout = TimeSpan.FromSeconds(30) }))
        {
            var realm = engine.CreateRealm();
            using var scope = engine.Enter();
            realm.GlobalObject.SetProperty("s", input);
            Assert.False(realm.Execute(code).AsBoolean());
            realm.GlobalObject.SetProperty("s", input + "ab1");
            Assert.True(realm.Execute(code.Replace("\\s+$", "\\d$", StringComparison.Ordinal)).AsBoolean());
        }
    }

    // The backtracking stack of the matcher checks the memory limit before it grows: without the check, the stack
    // doubles until the next periodic check, and allocates about twice the limit
    [Fact]
    public void ExecutionLimits_RegExpBacktrackingStackChecksTheMemoryLimit()
    {
        // The successive stacks take 8 MB in total, then 16 MB, minus the stack that the thread keeps from the previous tests:
        // a limit between the two does not depend on that stack, nor on the size of the exception
        const long MemoryLimit = 12 * 1024 * 1024;
        var input = new string('a', 1_000_000);
        using (var engine = new JsEngine(new JsEngineOptions { MemoryLimit = MemoryLimit }))
        {
            var realm = engine.CreateRealm();
            using (engine.Enter())
            {
                realm.GlobalObject.SetProperty("s", input);
            }

            var allocatedBefore = GC.GetAllocatedBytesForCurrentThread();
            var exception = Assert.Throws<JsTerminationException>(() => realm.Execute("/^(?:a|b)*c/.test(s)"));
            var allocated = GC.GetAllocatedBytesForCurrentThread() - allocatedBefore;
            Assert.Equal(JsTerminationReason.MemoryLimit, exception.Reason);
            Assert.True(allocated < MemoryLimit, "allocated: " + allocated.ToString(System.Globalization.CultureInfo.InvariantCulture));
        }

        // The runner of the thread is reused after the termination, and a deep backtracking within the limit succeeds
        using (var engine = new JsEngine(new JsEngineOptions { MemoryLimit = 256 * 1024 * 1024 }))
        {
            var realm = engine.CreateRealm();
            using (engine.Enter())
            {
                realm.GlobalObject.SetProperty("s", input);
            }

            Assert.False(realm.Execute("/^(?:a|b)*c/.test(s)").AsBoolean());
            Assert.True(realm.Execute("/^(?:a|b)*$/.test(s)").AsBoolean());
            Assert.Equal("b,b", realm.Execute("/(a)|(b)/.exec('xb').slice(0, 3).filter(Boolean).join()").ToString());
        }
    }

    // The limits apply to the built-ins called by the host as they do when a script calls them
    [Fact]
    public void ExecutionLimits_HostCallsOfBuiltins()
    {
        using (var engine = new JsEngine(new JsEngineOptions { MemoryLimit = 16 * 1024 * 1024 }))
        {
            var realm = engine.CreateRealm();
            var repeat = realm.Execute("String.prototype.repeat");
            var exception = Assert.Throws<JsTerminationException>(() => realm.Execute("'abcd'.repeat(1 << 26)"));
            Assert.Equal(JsTerminationReason.MemoryLimit, exception.Reason);
            exception = Assert.Throws<JsTerminationException>(() => engine.Call(repeat, "abcd", 1 << 26));
            Assert.Equal(JsTerminationReason.MemoryLimit, exception.Reason);
            exception = Assert.Throws<JsTerminationException>(() => engine.Construct(realm.Execute("ArrayBuffer"), [1e9]));
            Assert.Equal(JsTerminationReason.MemoryLimit, exception.Reason);
            Assert.Equal("abcdabcd", engine.Call(repeat, "abcd", 2).AsString());
        }

        using (var engine = new JsEngine(new JsEngineOptions { Timeout = TimeSpan.FromMilliseconds(100) }))
        {
            var realm = engine.CreateRealm();
            var indexOf = realm.Execute("Array.prototype.indexOf");
            var proxy = realm.Execute("new Proxy({ length: 1e9 }, {})");
            var exception = Assert.Throws<JsTerminationException>(() => engine.Call(indexOf, proxy, 1));
            Assert.Equal(JsTerminationReason.Timeout, exception.Reason);
        }
    }

    [Fact]
    public void Timeout_SetWhileTheScriptRuns_StartsAtTheNextCheckAndStopsTheScript()
    {
        using var engine = new JsEngine();
        var realm = engine.CreateRealm();
        using var engineScope = engine.Enter();
        var times = new List<TimeSpan?>();
        realm.GlobalObject.SetProperty("setTimeLimit", realm.CreateFunction("setTimeLimit", 0, (_, _) =>
        {
            times.Add(engine.GetRemainingTime());
            Thread.Sleep(20);

            // The entry started without a timeout: the time before the first check is not counted
            engine.Options.Timeout = TimeSpan.FromHours(1);
            times.Add(engine.GetRemainingTime());

            // The next changes keep the start
            Thread.Sleep(20);
            engine.Options.Timeout = TimeSpan.FromMilliseconds(10);
            times.Add(engine.GetRemainingTime());
            return JsValue.Undefined;
        }));

        var exception = Assert.Throws<JsTerminationException>(() => realm.Execute("setTimeLimit(); while (true) { }"));
        Assert.Equal(JsTerminationReason.Timeout, exception.Reason);
        Assert.Null(times[0]);
        Assert.Equal(TimeSpan.FromHours(1), times[1]);
        Assert.True(times[2] < TimeSpan.Zero);

        // The next entries have the timeout from their start
        exception = Assert.Throws<JsTerminationException>(() => realm.Execute("while (true) { }"));
        Assert.Equal(JsTerminationReason.Timeout, exception.Reason);

        engine.Options.Timeout = null;
        Assert.Equal(3, realm.Execute("1 + 2").AsNumber());
    }

    [Fact]
    public void Timeout_SetByADebuggerCallback_StopsTheScript()
    {
        using var engine = new JsEngine();
        engine.Options.Debugger = new DelegateDebugger(_ => engine.Options.Timeout = TimeSpan.FromMilliseconds(50));
        var realm = engine.CreateRealm();
        var exception = Assert.Throws<JsTerminationException>(() => realm.Execute("while (true) { }"));
        Assert.Equal(JsTerminationReason.Timeout, exception.Reason);
    }

    // The cancellation requests a check: the script stops at its next interrupt point, not 1,024 points later
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ExecutionLimits_CancellationStopsTheScriptAtTheNextInterruptPoint(bool useScope)
    {
        foreach (var enableCompilation in new[] { true, false })
        {
            using var cancellation = new CancellationTokenSource();
            using var engine = new JsEngine(new JsEngineOptions { EnableCompilation = enableCompilation, CompilationThreshold = 1, CancellationToken = useScope ? CancellationToken.None : cancellation.Token });
            var realm = engine.CreateRealm();
            using (engine.Enter())
            {
                realm.GlobalObject.SetProperty("cancel", realm.CreateFunction("cancel", 0, (_, _) =>
                {
                    var thread = new Thread(cancellation.Cancel);
                    thread.Start();
                    thread.Join();
                    return JsValue.Undefined;
                }));
            }

            realm.Execute("var count = 0; function run(max) { for (let i = 0; i < max; i++) { count++; if (count === 5000) cancel(); } }");
            realm.Execute("run(10); run(10); count = 0;");
            var exception = Assert.Throws<JsTerminationException>(() =>
            {
                using var scope = useScope ? engine.EnterExecutionScope(new JsExecutionLimits { CancellationToken = cancellation.Token }) : null;
                realm.Execute("run(1e9)");
            });
            Assert.Equal(JsTerminationReason.Canceled, exception.Reason);

            // The tokens can be replaced: a canceled scope does not stop the entries that follow it
            engine.Options.CancellationToken = CancellationToken.None;
            Assert.Equal(5000, realm.Execute("count").AsNumber());
            realm.Execute("count = 0; run(3000);");
            Assert.Equal(3000, realm.Execute("count").AsNumber());
        }
    }

    [Fact]
    public void ExecutionScope_CountsWhatItUses()
    {
        using var engine = new JsEngine();
        var realm = engine.CreateRealm();
        realm.Execute("function run(max) { for (let i = 0; i < max; i++) { } } run(10);");

        var scope = engine.EnterExecutionScope();
        Assert.Equal(0, scope.StatementCount);
        realm.Execute("run(100)");
        var first = scope.StatementCount;
        Assert.InRange(first, 100, 110);
        realm.Execute("run(100); var data = new Uint8Array(1000000);");
        Assert.InRange(scope.StatementCount, first + 100, first + 120);
        Assert.InRange(scope.AllocatedBytes, 1_000_000, 50_000_000);
        scope.Dispose();

        // The totals of a scope that ended do not change, and the next scope starts from zero
        var (statements, bytes) = (scope.StatementCount, scope.AllocatedBytes);
        realm.Execute("run(100); data = new Uint8Array(1000000);");
        Assert.Equal(statements, scope.StatementCount);
        Assert.Equal(bytes, scope.AllocatedBytes);
        using var next = engine.EnterExecutionScope();
        Assert.Equal(0, next.StatementCount);

        // The count is the one the limit applies to
        Assert.Throws<JsTerminationException>(() =>
        {
            using var limited = engine.EnterExecutionScope(new JsExecutionLimits { MaxStatements = first - 1 });
            realm.Execute("run(100)");
        });
    }

    // The timeout requests a check: a script whose operations are slow does not run 1,024 of them after the timeout. Each
    // script has fewer interrupt points than that and would complete in 10 seconds.
    [Fact]
    public void ExecutionLimits_TimeoutStopsAScriptWithFewInterruptPoints()
    {
        const string Code = "for (let i = 0; i < 500; i++) sleep();";
        using var engine = new JsEngine(new JsEngineOptions { Timeout = TimeSpan.FromMilliseconds(50) });
        var realm = engine.CreateRealm();
        using (engine.Enter())
        {
            realm.GlobalObject.SetProperty("sleep", realm.CreateFunction("sleep", 0, (_, _) =>
            {
                Thread.Sleep(20);
                return JsValue.Undefined;
            }));
        }

        // The timer is armed again for each entry that needs it
        for (var i = 0; i < 3; i++)
        {
            Assert.Equal(JsTerminationReason.Timeout, Assert.Throws<JsTerminationException>(() => realm.Execute(Code)).Reason);
            Thread.Sleep(i * 50);
        }

        // A shorter timeout replaces the timer of a longer one
        engine.Options.Timeout = TimeSpan.FromHours(1);
        Assert.Equal(2, realm.Execute("1 + 1").AsNumber());
        engine.Options.Timeout = TimeSpan.FromMilliseconds(50);
        Assert.Equal(JsTerminationReason.Timeout, Assert.Throws<JsTerminationException>(() => realm.Execute(Code)).Reason);

        engine.Options.Timeout = TimeSpan.MaxValue;
        var exception = Assert.Throws<JsTerminationException>(() =>
        {
            using var scope = engine.EnterExecutionScope(new JsExecutionLimits { Timeout = TimeSpan.FromMilliseconds(50) });
            realm.Execute(Code);
        });
        Assert.Equal(JsTerminationReason.Timeout, exception.Reason);

        // The script that runs when the engine is disposed goes on, with its limits
        using (engine.Enter())
        {
            realm.GlobalObject.SetProperty("dispose", realm.CreateFunction("dispose", 0, (_, _) =>
            {
                engine.Dispose();
                return JsValue.Undefined;
            }));
        }

        engine.Options.Timeout = TimeSpan.FromMilliseconds(50);
        Assert.Equal(JsTerminationReason.Timeout, Assert.Throws<JsTerminationException>(() => realm.Execute("dispose();" + Code)).Reason);
        Assert.Throws<ObjectDisposedException>(() => realm.Execute(Code));
    }

    // A timeout that already elapsed arms no timer: the script stops at its first interrupt point
    [Fact]
    public void ExecutionLimits_ElapsedTimeoutStopsTheScriptPromptly()
    {
        using var engine = new JsEngine();
        var realm = engine.CreateRealm();
        var callCount = 0;
        using (engine.Enter())
        {
            realm.GlobalObject.SetProperty("step", realm.CreateFunction("step", 0, (_, _) =>
            {
                callCount++;
                return JsValue.Undefined;
            }));
        }

        const string Code = "for (let i = 0; i < 1e5; i++) step();";
        var exception = Assert.Throws<JsTerminationException>(() =>
        {
            using var scope = engine.EnterExecutionScope(new JsExecutionLimits { Timeout = TimeSpan.Zero });
            realm.Execute(Code);
        });
        Assert.Equal(JsTerminationReason.Timeout, exception.Reason);
        Assert.InRange(callCount, 0, 1);

        callCount = 0;
        engine.Options.Timeout = TimeSpan.Zero;
        exception = Assert.Throws<JsTerminationException>(() => realm.Execute(Code));
        Assert.Equal(JsTerminationReason.Timeout, exception.Reason);
        Assert.InRange(callCount, 0, 1);

        engine.Options.Timeout = null;
        Assert.Equal(2, realm.Execute("1 + 1").AsNumber());
    }

    // A timer and a token that live longer than the engine do not keep it alive
    [Fact]
    public void ExecutionLimits_TimerAndTokenDoNotKeepTheEngineAlive()
    {
        using var cancellation = new CancellationTokenSource();
        var reference = CreateEngine(cancellation.Token);
        for (var i = 0; i < 50 && reference.IsAlive; i++)
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
        }

        Assert.False(reference.IsAlive);
        cancellation.Cancel();

        [MethodImpl(MethodImplOptions.NoInlining)]
        static WeakReference CreateEngine(CancellationToken cancellationToken)
        {
#pragma warning disable CA2000 // The engine is not disposed: its finalization releases the timer and the registration
            var engine = new JsEngine(new JsEngineOptions { Timeout = TimeSpan.FromHours(1), CancellationToken = cancellationToken });
#pragma warning restore CA2000
            Assert.Equal(2, engine.CreateRealm().Execute("1 + 1").AsNumber());
            return new WeakReference(engine);
        }
    }

    // A long built-in checks the limits while it runs: the timeout of the scope elapses during the operation (nothing
    // else runs in the scope), and the script stops before the operation completes
    [Theory]
    [InlineData("new Uint8Array(1 << 26).sort()")]
    [InlineData("new Float64Array(1 << 23).sort()")]
    [InlineData("new Int32Array(1 << 23).toSorted()")]
    [InlineData("new BigInt64Array(1 << 23).sort()")]
    [InlineData("text.normalize('NFD')")]
    [InlineData("text.normalize('NFKC')")]
    [InlineData("ascii.split('')")]
    [InlineData("ascii.split('a')")]
    public void ExecutionLimits_LongBuiltinsCheckTheTimeout(string code)
    {
        using var engine = new JsEngine();
        var realm = engine.CreateRealm();
        realm.Execute("var text = '\\u00E9'.repeat(1 << 23); var ascii = 'a'.repeat(1 << 22);");
        var exception = Assert.Throws<JsTerminationException>(() =>
        {
            using var scope = engine.EnterExecutionScope(new JsExecutionLimits { Timeout = TimeSpan.FromMilliseconds(1) });
            realm.Execute(code);
        });
        Assert.Equal(JsTerminationReason.Timeout, exception.Reason);
    }

    // cancel() cancels the token without checking it: the operation that follows notices the cancellation
    [Theory]
    [InlineData("new Uint8Array(1 << 24).sort()")]
    [InlineData("new Float64Array(1 << 22).sort()")]
    [InlineData("text.normalize('NFD')")]
    [InlineData("ascii.split('')")]
    [InlineData("numbers.indexOf(2)")]
    [InlineData("numbers.lastIndexOf(2)")]
    [InlineData("numbers.includes(NaN)")]
    [InlineData("letters.indexOf('b')")]
    [InlineData("letters.includes(undefined)")]
    [InlineData("mixed.lastIndexOf('b')")]
    [InlineData("mixed.includes('b')")]
    [InlineData("Math.max.apply(null, { length: 400000 })")]
    [InlineData("Reflect.apply(Math.max, null, new Array(400000))")]
    public void ExecutionLimits_LongBuiltinsCheckTheCancellation(string code)
    {
        using var engine = new JsEngine();
        var realm = engine.CreateRealm();
        realm.Execute("var text = '\u00E9'.repeat(1 << 20); var ascii = 'a'.repeat(1 << 20);");
        realm.Execute("var numbers = new Array(1 << 20).fill(1); var letters = ascii.split(''); var mixed = letters.slice(); mixed[0] = 1;");
        using var cancellation = new CancellationTokenSource();
        DefineCancel(realm, cancellation);
        var exception = Assert.Throws<JsTerminationException>(() =>
        {
            using var scope = engine.EnterExecutionScope(new JsExecutionLimits { CancellationToken = cancellation.Token });
            realm.Execute("cancel(); " + code);
        });
        Assert.Equal(JsTerminationReason.Canceled, exception.Reason);
    }

    // nest(names) runs code in 200 nested functions, each one created by an eval in the previous one: a lookup by name walks
    // their environments
    private const string StraightLine_Nest = "var zz = 1; var nest = code => { let f = eval('s => eval(s)'); for (let i = 0; i < 200; i++) f = f('s => eval(s)'); return f(code); };";
    private const string StraightLine_Members = "var members = (declaration, count) => Array.from({ length: count }, (_, i) => declaration.replaceAll('#', '#p' + i)).join('');";

    private const string StraightLine_Chain = "var chain = length => { let o = {}; for (let i = 0; i < length; i++) o = Object.create(o); return o; };";

    // The code that follows cancel() has no loop and no call: only its lookups and its private members check the limits
    [Theory]
    [InlineData("nest('cancel(), ' + 'isNaN, '.repeat(50) + '1')")]
    [InlineData("nest('cancel(), ' + 'typeof missing, '.repeat(50) + '1')")]
    [InlineData("nest('cancel(), ' + 'zz = 1, '.repeat(50) + '1')")]
    [InlineData("nest('cancel(), ' + 'zz += 1, '.repeat(50) + '1')")]
    [InlineData("nest('cancel(), ' + 'delete missing, '.repeat(50) + '1')")]
    [InlineData("new Function('o', 'cancel(), ' + 'o.missing, '.repeat(50) + '1')(chain(900))")]
    [InlineData("new Function('o', 'cancel(), ' + '\"missing\" in o, '.repeat(50) + '1')(chain(900))")]
    [InlineData("new Function('s', 'cancel(), ' + '+s, '.repeat(50) + '1')('1'.repeat(900))")]
    [InlineData("eval('(class { static x = cancel(); ' + members('static #;', 50) + ' })')")]
    [InlineData("var C = eval('(class { x = cancel(); ' + members('#;', 50) + ' })'); new C()")]
    public void ExecutionLimits_StraightLineCodeChecksTheCancellation(string code)
    {
        foreach (var enableCompilation in new[] { true, false })
        {
            using var cancellation = new CancellationTokenSource();
            using var engine = new JsEngine(new JsEngineOptions { EnableCompilation = enableCompilation, CompilationThreshold = 1, CancellationToken = cancellation.Token });
            var realm = engine.CreateRealm();
            DefineCancel(realm, cancellation);
            realm.Execute(StraightLine_Nest + StraightLine_Members + StraightLine_Chain);
            var exception = Assert.Throws<JsTerminationException>(() => realm.Execute(code));
            Assert.Equal(JsTerminationReason.Canceled, exception.Reason);
        }
    }

    // Each walk is short: the work is counted even when no walk takes much time alone
    [Theory]
    [InlineData("nest('isNaN, '.repeat(100) + '1')", 200 * 100)]
    [InlineData("nest('typeof missing, '.repeat(100) + '1')", 200 * 100)]
    [InlineData("nest('zz = 1, '.repeat(100) + '1')", 200 * 100)]
    [InlineData("nest('zz += 1, '.repeat(100) + '1')", 200 * 100)]
    [InlineData("nest('delete missing, '.repeat(100) + '1')", 200 * 100)]
    [InlineData("var o = chain(200); eval('o.missing, '.repeat(100) + '1')", 192 * 100)]
    [InlineData("var o = chain(200); eval('\"missing\" in o, '.repeat(100) + '1')", 192 * 100)]
    [InlineData("var o = chain(200); eval('o instanceof Array, '.repeat(100) + '1')", 192 * 100)]
    [InlineData("var o = chain(200); eval(Array.from({ length: 100 }, (_, i) => 'o.p' + i + ' = 1, ').join('') + '1')", 192 * 100)]
    [InlineData("eval('let v = 1; (() => v); ' + '{ let w = 1; (() => w); '.repeat(200) + 'v = 1; '.repeat(100) + '}'.repeat(200))", 200 * 100)]
    [InlineData("eval('(() => { ' + '{ let w = 1; (() => w); '.repeat(200) + 'eval(\"var ' + Array.from({ length: 100 }, (_, i) => 'v' + i).join() + '\");' + '}'.repeat(200) + ' })')()", 200 * 100)]
    public void ExecutionLimits_StraightLineCodeCountsItsWork(string code, int expectedWork)
    {
        foreach (var enableCompilation in new[] { true, false })
        {
            using var engine = new JsEngine(new JsEngineOptions { EnableCompilation = enableCompilation, CompilationThreshold = 1 });
            var realm = engine.CreateRealm();
            realm.Execute(StraightLine_Nest + StraightLine_Members + StraightLine_Chain);
            var work = engine.WorkCounter;
            realm.Execute(code);
            Assert.True(engine.WorkCounter - work >= expectedWork, $"Work: {engine.WorkCounter - work}");
        }
    }

    // The class has 1,000 private members: # is the name of the member. The first run compiles the code, which counts its own work
    [Theory]
    [InlineData("static #;", "() => 0", 1)]
    [InlineData("static #() { }", "() => 0", 1)]
    [InlineData("static get #() { } static set #(v) { }", "() => 0", 1)]
    [InlineData("#() { }", "() => 0", 1)]
    [InlineData("#;", "C => new C()", 1)]
    [InlineData("#() { }", "C => new C()", 2)]
    [InlineData("get #() { } set #(v) { }", "C => new C()", 2)]
    public void ExecutionLimits_PrivateMembersCountTheirWork(string declaration, string use, int expectedWorkPerMember)
    {
        const int Count = 1000;
        var members = string.Concat(Enumerable.Range(0, Count).Select(i => declaration.Replace("#", "#p" + i.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal)));
        foreach (var enableCompilation in new[] { true, false })
        {
            using var engine = new JsEngine(new JsEngineOptions { EnableCompilation = enableCompilation, CompilationThreshold = 1 });
            var realm = engine.CreateRealm();
            realm.Execute($"var use = {use}; function run() {{ use(class {{ {members} }}); }} run();");
            var run = JsPreparedScript.Parse("run()");
            realm.Execute(run);
            var work = engine.WorkCounter;
            realm.Execute(run);

            // The additions to a small table are not counted
            Assert.InRange(engine.WorkCounter - work, (Count - 16) * expectedWorkPerMember, (Count + 16) * expectedWorkPerMember);
        }
    }

    private static void DefineCancel(JsRealm realm, CancellationTokenSource cancellation)
    {
        using (realm.Engine.Enter())
        {
            realm.GlobalObject.SetProperty("cancel", realm.CreateFunction("cancel", 0, (_, _) =>
            {
                cancellation.Cancel();
                return JsValue.Undefined;
            }));
        }
    }

    private const string LongBuiltins_String = "var s = 'aB'.repeat(1 << 17), t = 'aB'.repeat(1 << 17);";
    private const string LongBuiltins_Digits = "var s = '1'.repeat(1 << 18);";
    private const string LongBuiltins_Spaces = "var s = ' '.repeat(1 << 18);";
    private const string LongBuiltins_Object = "var o = {}; for (let i = 0; i < 70000; i++) o['k' + i] = { value: i };";
    private const string LongBuiltins_Array = "var a = new Array(1 << 17).fill(1);";
    private const string LongBuiltins_Typed = "var a = new Uint8Array(1 << 21), f = new Float64Array(1 << 18), b = new BigInt64Array(1 << 18), c = new Uint16Array(1 << 18);";
    private const string LongBuiltins_Big = "var x = 1n << 10000000n, y = -x;";
    private const string LongBuiltins_Square = "const x = (1n << 1000000n) - 1n;";
    private const string LongBuiltins_Chain = "var p = {}; for (let i = 0; i < 70000; i++) p = Object.create(p);";

    // The operations whose cost is proportional to the size of a value count their work: they check the limits at least
    // once every 65,536 units, so a single operation, or a loop of a few of them, cannot run for long after a limit
    [Theory]
    [InlineData(LongBuiltins_String, "s.toLowerCase()")]
    [InlineData(LongBuiltins_String, "s.toUpperCase()")]
    [InlineData(LongBuiltins_String, "s.toLocaleUpperCase('tr')")]
    [InlineData(LongBuiltins_String, "s.toLocaleLowerCase('lt')")]
    [InlineData(LongBuiltins_String, "s === t")]
    [InlineData(LongBuiltins_String, "s < t")]
    [InlineData(LongBuiltins_String, "s == t")]
    [InlineData(LongBuiltins_String, "[s].includes(t)")]
    [InlineData(LongBuiltins_String, "({})[s]")]
    [InlineData(LongBuiltins_String, "s in {}")]
    [InlineData(LongBuiltins_String, "new Error(s).toString().at(-1)")]
    [InlineData(LongBuiltins_String, "s.startsWith(t)")]
    [InlineData(LongBuiltins_String, "s.endsWith(t)")]
    [InlineData(LongBuiltins_String, "s.isWellFormed()")]
    [InlineData(LongBuiltins_String, "(s + '\\uD800').toWellFormed()")]
    [InlineData(LongBuiltins_String, "'x'.padEnd(1 << 18, s)")]
    [InlineData(LongBuiltins_String, "s.anchor('x')")]
    [InlineData(LongBuiltins_String, "encodeURI(s)")]
    [InlineData(LongBuiltins_String, "decodeURI(s)")]
    [InlineData(LongBuiltins_String, "escape(s)")]
    [InlineData(LongBuiltins_String, "unescape(s)")]
    [InlineData(LongBuiltins_String, "Symbol.for(s)")]
    [InlineData(LongBuiltins_String, "s.localeCompare(t + 'x')")]
    [InlineData(LongBuiltins_String, "new Intl.Collator('fr').compare(s, t + 'x')")]
    [InlineData(LongBuiltins_String, "JSON.rawJSON('\"' + s + '\"')")]
    [InlineData(LongBuiltins_String, "Object.keys(s)")]
    [InlineData(LongBuiltins_String, "new Intl.Segmenter('fr').segment(s).containing(5)")]
    [InlineData(LongBuiltins_String, "try { Intl.getCanonicalLocales(s) } catch { }")]
    [InlineData(LongBuiltins_Digits, "+s")]
    [InlineData(LongBuiltins_Digits, "parseFloat(s)")]
    [InlineData(LongBuiltins_Digits, "Number(s)")]
    [InlineData(LongBuiltins_Digits, "isNaN(s)")]
    [InlineData(LongBuiltins_Digits, "s == 1")]
    [InlineData(LongBuiltins_Digits, "s < 1")]
    [InlineData(LongBuiltins_Digits, "BigInt(s)")]
    [InlineData(LongBuiltins_Digits, "new Date(s)")]
    [InlineData(LongBuiltins_Digits, "Date.parse(s)")]
    [InlineData(LongBuiltins_Digits, "Uint8Array.fromHex(s)")]
    [InlineData(LongBuiltins_Digits, "Uint8Array.fromBase64(s)")]
    [InlineData(LongBuiltins_Digits, "new Uint8Array(8).setFromBase64(' '.repeat(1 << 18))")]
    [InlineData(LongBuiltins_Digits, "new Intl.NumberFormat('fr').format('0.' + s)")]
    [InlineData(LongBuiltins_Digits, "try { Temporal.Instant.from(s) } catch { }")]
    [InlineData(LongBuiltins_Digits, "try { Temporal.Duration.from('PT' + s + 'S') } catch { }")]
    [InlineData(LongBuiltins_Spaces, "s.trim()")]
    [InlineData(LongBuiltins_Spaces, "s.trimStart()")]
    [InlineData(LongBuiltins_Spaces, "s.trimEnd()")]
    [InlineData(LongBuiltins_Spaces, "+s")]
    [InlineData(LongBuiltins_Spaces, "parseFloat(s)")]
    [InlineData(LongBuiltins_Spaces, "Date.parse(s)")]
    [InlineData(LongBuiltins_Object, "Object.getOwnPropertyDescriptors(o)")]
    [InlineData(LongBuiltins_Object, "Object.defineProperties({}, o)")]
    [InlineData(LongBuiltins_Object, "Object.create(null, o)")]
    [InlineData(LongBuiltins_Object, "for (const k in o) break;")]
    [InlineData(LongBuiltins_Object, "for (const k in Object.create(o)) break;")]
    [InlineData(LongBuiltins_Object, "Object.freeze({ ...o })")]
    [InlineData(LongBuiltins_Object, "Object.seal({ ...o })")]
    [InlineData(LongBuiltins_Object, "Object.freeze(o); Object.isFrozen(o)")]
    [InlineData(LongBuiltins_Object, "({ ...o })")]
    [InlineData(LongBuiltins_Object, "Object.assign({}, o)")]
    [InlineData(LongBuiltins_Object, "{ const { k1, ...rest } = o; }")]
    [InlineData(LongBuiltins_Object, "Object.keys(o)")]
    [InlineData(LongBuiltins_Object, "Object.values(o)")]
    [InlineData(LongBuiltins_Object, "Object.entries(o)")]
    [InlineData(LongBuiltins_Object, "Object.getOwnPropertyNames(o)")]
    [InlineData(LongBuiltins_Object, "Object.getOwnPropertySymbols(o)")]
    [InlineData(LongBuiltins_Object, "Reflect.ownKeys(o)")]
    [InlineData(LongBuiltins_Object, "JSON.stringify(o, null)")]
    [InlineData(LongBuiltins_Array, "Object.freeze(a)")]
    [InlineData(LongBuiltins_Array, "Object.keys(a)")]
    [InlineData(LongBuiltins_Array, "({ ...a })")]
    [InlineData(LongBuiltins_Array, "Object.getOwnPropertyDescriptors(a)")]
    [InlineData(LongBuiltins_Array, "new Uint8Array(a)")]
    [InlineData(LongBuiltins_Array, "Uint8Array.from({ length: 1 << 17 })")]
    [InlineData(LongBuiltins_Array, "new Uint8Array({ length: 1 << 17 })")]
    [InlineData(LongBuiltins_Array, "new Uint8Array(1 << 17).set(a)")]
    [InlineData(LongBuiltins_Typed, "a.indexOf(1)")]
    [InlineData(LongBuiltins_Typed, "a.lastIndexOf(1)")]
    [InlineData(LongBuiltins_Typed, "a.includes(1)")]
    [InlineData(LongBuiltins_Typed, "f.indexOf(1)")]
    [InlineData(LongBuiltins_Typed, "f.indexOf(0, 1 << 18) + f.includes(NaN)")]
    [InlineData(LongBuiltins_Typed, "f.lastIndexOf(1)")]
    [InlineData(LongBuiltins_Typed, "b.indexOf(1n)")]
    [InlineData(LongBuiltins_Typed, "b.includes(1n)")]
    [InlineData(LongBuiltins_Typed, "a.reverse()")]
    [InlineData(LongBuiltins_Typed, "f.reverse()")]
    [InlineData(LongBuiltins_Typed, "a.toReversed()")]
    [InlineData(LongBuiltins_Typed, "a.with(0, 1)")]
    [InlineData(LongBuiltins_Typed, "f.fill(1)")]
    [InlineData(LongBuiltins_Typed, "a.fill(1)")]
    [InlineData(LongBuiltins_Typed, "a.slice()")]
    [InlineData(LongBuiltins_Typed, "a.copyWithin(1, 0)")]
    [InlineData(LongBuiltins_Typed, "new Uint8Array(a)")]
    [InlineData(LongBuiltins_Typed, "new Uint8Array(1 << 21).set(a)")]
    [InlineData(LongBuiltins_Typed, "new Float32Array(f)")]
    [InlineData(LongBuiltins_Typed, "f.set(c)")]
    [InlineData(LongBuiltins_Typed, "a.toBase64()")]
    [InlineData(LongBuiltins_Typed, "a.toHex()")]
    [InlineData(LongBuiltins_Typed, "new Uint8Array(1 << 21)")]
    [InlineData(LongBuiltins_Typed, "new SharedArrayBuffer(1 << 21)")]
    [InlineData(LongBuiltins_Typed, "a.buffer.slice()")]
    [InlineData(LongBuiltins_Typed, "a.buffer.transfer(1 << 22)")]
    [InlineData(LongBuiltins_Typed, "new ArrayBuffer(1, { maxByteLength: 1 << 21 }).resize(1 << 21)")]
    [InlineData(LongBuiltins_Typed, "Reflect.ownKeys(a)")]
    [InlineData(LongBuiltins_Typed, "Object.keys(a)")]
    [InlineData(LongBuiltins_Typed, "for (const k in a) break;")]
    [InlineData(LongBuiltins_Typed, "c.sort((x, y) => 0)")]
    [InlineData(LongBuiltins_Typed, "c.sort(Math.max)")]
    [InlineData(LongBuiltins_Typed, "c.toSorted(Math.max)")]
    [InlineData(LongBuiltins_Big, "x & y")]
    [InlineData(LongBuiltins_Big, "x | y")]
    [InlineData(LongBuiltins_Big, "x ^ y")]
    [InlineData(LongBuiltins_Big, "~x")]
    [InlineData(LongBuiltins_Big, "-x")]
    [InlineData(LongBuiltins_Big, "x + y")]
    [InlineData(LongBuiltins_Big, "x - y")]
    [InlineData(LongBuiltins_Big, "x >> 1n")]
    [InlineData(LongBuiltins_Big, "x << 1n")]
    [InlineData(LongBuiltins_Big, "x / 3n")]
    [InlineData(LongBuiltins_Big, "x % 3n")]
    [InlineData(LongBuiltins_Big, "x == y - 1n")]
    [InlineData(LongBuiltins_Big, "x < -y")]
    [InlineData(LongBuiltins_Big, "BigInt.asIntN(5, x)")]
    [InlineData(LongBuiltins_Big, "BigInt.asUintN(5, x)")]
    [InlineData(LongBuiltins_Big, "BigInt.asUintN(5000000, y)")]
    [InlineData(LongBuiltins_Big, "Number(x)")]
    [InlineData(LongBuiltins_Big, "new BigInt64Array(1).fill(x)")]
    [InlineData(LongBuiltins_Big, "String(1n << 300000n)")]
    [InlineData(LongBuiltins_Big, "(1n << 1048575n).toString()")]
    [InlineData(LongBuiltins_Big, "new Intl.NumberFormat('fr').format(1n << 200000n)")]
    [InlineData(LongBuiltins_Chain, "p.missing")]
    [InlineData(LongBuiltins_Chain, "'missing' in p")]
    [InlineData(LongBuiltins_Chain, "p.missing = 1")]
    [InlineData(LongBuiltins_Chain, "p instanceof Array")]
    [InlineData(LongBuiltins_Chain, "Array.prototype.isPrototypeOf(p)")]
    [InlineData(LongBuiltins_Chain, "p.__lookupGetter__('missing')")]
    [InlineData(LongBuiltins_Chain, "for (const k in p);")]
    [InlineData(LongBuiltins_Chain, "Object.setPrototypeOf({}, p)")]
    [InlineData(LongBuiltins_Chain, "const key = ['m1', 'm2']; p[key[0]] || p[key[1]]")]
    [InlineData(LongBuiltins_Square, "x * x; x * x")]
    [InlineData(LongBuiltins_Square, "x ** 2n; x ** 2n")]
    [InlineData(LongBuiltins_Square, "3n ** 2000000n")]
    public void LongBuiltins_CountTheirWork(string setup, string code)
    {
        using var engine = new JsEngine();
        var realm = engine.CreateRealm();
        realm.Execute(setup);
        var script = JsPreparedScript.Parse(code);
        var work = engine.WorkCounter;
        realm.Execute(script);
        Assert.True(engine.WorkCounter - work >= 1 << 16, $"Work: {engine.WorkCounter - work}");
    }

    // The memory limit is checked before each large allocation, and when a native function returns: the size of the
    // allocations of a script is bounded
    [Theory]
    [InlineData("const a = new Uint8Array(2e6), r = []; for (let i = 0; i < 200; i++) r.push(a.toBase64())")]
    [InlineData("const a = new Uint8Array(2e6), r = []; for (let i = 0; i < 200; i++) r.push(a.toHex())")]
    [InlineData("const s = 'A'.repeat(2e6), r = []; for (let i = 0; i < 200; i++) r.push(s.toLowerCase())")]
    [InlineData("const s = 'i'.repeat(2e6), r = []; for (let i = 0; i < 200; i++) r.push(s.toLocaleUpperCase('tr'))")]
    [InlineData("const s = 'QUJD'.repeat(5e5), r = []; for (let i = 0; i < 200; i++) r.push(Uint8Array.fromBase64(s))")]
    [InlineData("Object.keys(new Uint8Array(1e7))")]
    [InlineData("Object.entries(new Uint8Array(1e7))")]
    [InlineData("Reflect.ownKeys(new Uint8Array(1e7))")]
    [InlineData("for (const k in new Uint8Array(1e7)) break;")]
    [InlineData("({ ...new Uint8Array(1e7) })")]
    [InlineData("new Uint8Array(1e7).sort((a, b) => 0)")]
    [InlineData("new Uint8Array(1e7).toSorted((a, b) => 0)")]
    [InlineData("new Uint8Array(new Array(1e6).fill(0)).sort((a, b) => 0); Object.keys('a'.repeat(1e7))")]
    [InlineData("Object.freeze(new Array(1 << 20).fill(1))")]
    [InlineData("const f = Math.max.bind(null, ...new Array(4e5).fill(1)); for (let i = 0; i < 200; i++) f()")]
    public void ExecutionLimits_MemoryLimitBoundsTheAllocationsOfBuiltins(string code)
    {
        const long Limit = 32 * 1024 * 1024;
        using var engine = new JsEngine(new JsEngineOptions { MemoryLimit = Limit });
        var realm = engine.CreateRealm();
        var script = JsPreparedScript.Parse(code);
        var start = GC.GetAllocatedBytesForCurrentThread();
        var exception = Assert.Throws<JsTerminationException>(() => realm.Execute(script));
        Assert.Equal(JsTerminationReason.MemoryLimit, exception.Reason);
        var allocated = GC.GetAllocatedBytesForCurrentThread() - start;
        Assert.True(allocated < 2 * Limit, $"Allocated: {allocated}");
    }

    // A long string is converted by chunks: the result is the one of a single conversion, whatever the characters around
    // the boundaries of the chunks
    [Fact]
    public void LongBuiltins_LocaleCaseConversionSameResults()
    {
        using var engine = new JsEngine();
        var realm = engine.CreateRealm();

        // The letters whose mapping depends on the characters around them, case-ignorable characters, combining marks...
        string[] pieces = ["i", "I", "\u0130", "\u0131", "\u0307", "\u0323", "\u0300", "\u03A3", "\u03C3", "a", "B", " ", "'", ".", "\u00AD", "\u0345", "J", "\u012E", "\u00CC", "\u00DF", "\uFB01", "\uD801\uDC00", "\uD801\uDC28", "\uD800", "\uDC00"];
        foreach (var hasSigma in new[] { true, false })
        {
            var builder = new StringBuilder();
            var seed = 42u;
            while (builder.Length < 200_000)
            {
                seed = (seed * 1103515245) + 12345;
                var piece = pieces[(seed >> 16) % pieces.Length];
                if (hasSigma || piece != "\u03A3")
                {
                    builder.Append(piece);
                }
            }

            var text = builder.ToString();
            using (engine.Enter())
            {
                realm.GlobalObject.SetProperty("text", text);
            }

            foreach (var language in new[] { "tr", "az", "lt" })
            {
                Assert.Equal(UnicodeCaseMapping.ToUpper(text, language), realm.Execute($"text.toLocaleUpperCase('{language}')").AsString());
                Assert.Equal(UnicodeCaseMapping.ToLower(text, language), realm.Execute($"text.toLocaleLowerCase('{language}')").AsString());
            }

            // Without change
            Assert.Equal(200_000, realm.Execute("' '.repeat(200000).toLocaleUpperCase('tr').length").AsNumber());
        }
    }

    // The indices of a String object, then the ones of its properties, then the other properties
    [Fact]
    public void LongBuiltins_StringObjectOwnKeys()
    {
        using var engine = new JsEngine();
        Assert.Equal("0,1,2,5,10,length,b,a", engine.CreateRealm().Execute("var s = new String('abc'); s.b = 1; s[10] = 1; s.a = 1; s[5] = 1; Reflect.ownKeys(s).join()").AsString());
    }

    // The sort of the large typed arrays works on runs that it merges: the results are the ones of a single sort
    [Fact]
    public void LongBuiltins_SortSameResults()
    {
        using var engine = new JsEngine();
        var realm = engine.CreateRealm();
        Assert.True(realm.Execute("""
            let seed = 1;
            const random = () => (seed = (seed * 1103515245 + 12345) % 2147483648) / 2147483648;
            const values = Array.from({ length: 100000 }, (_, i) => i % 1000 === 0 ? NaN : i % 777 === 0 ? -0 : Math.floor(random() * 2000) - 1000);
            const expected = values.slice().sort((a, b) => Number.isNaN(a) ? (Number.isNaN(b) ? 0 : 1) : Number.isNaN(b) ? -1 : a - b || (Object.is(a, -0) ? (Object.is(b, -0) ? 0 : -1) : Object.is(b, -0) ? 1 : 0));
            const same = (actual, expected) => actual.length === expected.length && actual.every((v, i) => Object.is(v, expected[i]));
            same(Array.from(new Float64Array(values).sort()), expected)
                && same(Array.from(new Int32Array(values).sort()), expected.map(v => v | 0).sort((a, b) => a - b))
                && same(Array.from(new Uint8Array(values).sort()), Array.from(new Uint8Array(values)).sort((a, b) => a - b))
                && same(Array.from(new BigInt64Array(values.map(v => BigInt(v | 0))).toSorted()), values.map(v => BigInt(v | 0)).sort((a, b) => a < b ? -1 : a > b ? 1 : 0))
            """).AsBoolean());
    }

    // A long string is normalized in chunks: the result is the one of a single normalization
    [Fact]
    public void LongBuiltins_NormalizeSameResults()
    {
        using var engine = new JsEngine();
        var realm = engine.CreateRealm();
        var text = CreateNormalizationText();
        using (engine.Enter())
        {
            realm.GlobalObject.SetProperty("text", text);
        }

        foreach (var form in new[] { NormalizationForm.FormC, NormalizationForm.FormD, NormalizationForm.FormKC, NormalizationForm.FormKD })
        {
            var name = form switch { NormalizationForm.FormC => "NFC", NormalizationForm.FormD => "NFD", NormalizationForm.FormKC => "NFKC", _ => "NFKD" };
            Assert.Equal(UnicodeNormalization.Normalize(text, form), realm.Execute("text.normalize('" + name + "')").AsString());
        }
    }

    private static string CreateNormalizationText()
    {
        // Starters, combining marks, Hangul jamos and syllables, characters whose decomposition starts with a mark...
        string[] pieces = ["a", "e", "é", "́", "̣", "ᄀ", "ᅡ", "ᆨ", "가", "각", "ཱི", "ﾞ", "େ", "ା", "ḋ", "ﬁ", "Å", "̈́", "𝐀", "゙", "か"];
        var builder = new StringBuilder();
        var seed = 42u;
        while (builder.Length < 300_000)
        {
            seed = (seed * 1103515245) + 12345;
            builder.Append(pieces[(seed >> 16) % pieces.Length]);
        }

        return builder.ToString();
    }

    // The parsing and the compilation of a source are part of the entry that runs it
    [Fact]
    public void ExecutionLimits_Compilation()
    {
        var code = string.Concat(Enumerable.Repeat("var a = 1 + 2 * 3;\n", 200_000));
        using (var engine = new JsEngine(new JsEngineOptions { MemoryLimit = 1024 * 1024 }))
        {
            var realm = engine.CreateRealm();
            var exception = Assert.Throws<JsTerminationException>(() => realm.Execute(code));
            Assert.Equal(JsTerminationReason.MemoryLimit, exception.Reason);
            exception = Assert.Throws<JsTerminationException>(() => realm.ParseModule(code));
            Assert.Equal(JsTerminationReason.MemoryLimit, exception.Reason);
            exception = Assert.Throws<JsTerminationException>(() => realm.Execute("eval(code)".Replace("code", "'" + code.Replace("\n", " ", StringComparison.Ordinal) + "'", StringComparison.Ordinal)));
            Assert.Equal(JsTerminationReason.MemoryLimit, exception.Reason);
        }

        // The cancellation is noticed while the code of eval is parsed
        using var cancellation = new CancellationTokenSource();
        using (var engine = new JsEngine(new JsEngineOptions { CancellationToken = cancellation.Token }))
        {
            var realm = engine.CreateRealm();
            DefineCancel(realm, cancellation);
            using (engine.Enter())
            {
                realm.GlobalObject.SetProperty("code", code);
            }

            var exception = Assert.Throws<JsTerminationException>(() => realm.Execute("cancel(); eval(code)"));
            Assert.Equal(JsTerminationReason.Canceled, exception.Reason);

            // A canceled entry does not start
            exception = Assert.Throws<JsTerminationException>(() => realm.Execute("1"));
            Assert.Equal(JsTerminationReason.Canceled, exception.Reason);
        }

        // A prepared script is parsed outside an entry, unless the host parses it in an execution scope
        using (var engine = new JsEngine())
        {
            var exception = Assert.Throws<JsTerminationException>(() =>
            {
                using var scope = engine.EnterExecutionScope(new JsExecutionLimits { MemoryLimit = 1024 * 1024 });
                JsPreparedScript.Parse(code);
            });
            Assert.Equal(JsTerminationReason.MemoryLimit, exception.Reason);
            Assert.NotNull(JsPreparedScript.Parse("var a = 1;"));
        }
    }

    [Fact]
    public void ExecutionLimits_AtomicsWait()
    {
        using (var engine = new JsEngine(new JsEngineOptions { Timeout = TimeSpan.FromMilliseconds(500) }))
        {
            var realm = engine.CreateRealm();
            realm.Execute("var i32 = new Int32Array(new SharedArrayBuffer(4));");

            // The timeout of the engine stops the wait, which leaves no waiter
            var stopwatch = Stopwatch.StartNew();
            var exception = Assert.Throws<JsTerminationException>(() => realm.Execute("Atomics.wait(i32, 0, 0)"));
            Assert.Equal(JsTerminationReason.Timeout, exception.Reason);
            Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds(30));
            Assert.Equal(0, realm.Execute("Atomics.notify(i32, 0)").AsNumber());
        }

        using (var engine = new JsEngine())
        {
            var realm = engine.CreateRealm();
            realm.Execute("var i32 = new Int32Array(new SharedArrayBuffer(4));");
            Assert.Equal("timed-out", realm.Execute("Atomics.wait(i32, 0, 0, 10)").AsString());
            using var cancellation = new CancellationTokenSource();
            DefineCancel(realm, cancellation);
            var exception = Assert.Throws<JsTerminationException>(() =>
            {
                using var scope = engine.EnterExecutionScope(new JsExecutionLimits { CancellationToken = cancellation.Token });
                realm.Execute("cancel(); Atomics.wait(i32, 0, 0)");
            });
            Assert.Equal(JsTerminationReason.Canceled, exception.Reason);
            Assert.Equal(0, realm.Execute("Atomics.notify(i32, 0)").AsNumber());
        }

        using var engineCancellation = new CancellationTokenSource();
        using (var engine = new JsEngine(new JsEngineOptions { CancellationToken = engineCancellation.Token }))
        {
            var realm = engine.CreateRealm();
            realm.Execute("var i32 = new Int32Array(new SharedArrayBuffer(4));");
            DefineCancel(realm, engineCancellation);
            var exception = Assert.Throws<JsTerminationException>(() => realm.Execute("cancel(); Atomics.wait(i32, 0, 0)"));
            Assert.Equal(JsTerminationReason.Canceled, exception.Reason);
        }

        using (var engine = new JsEngine(new JsEngineOptions { CanBlock = false }))
        {
            Assert.Equal("TypeError", engine.CreateRealm().Execute("try { Atomics.wait(new Int32Array(new SharedArrayBuffer(4)), 0, 0); } catch (e) { e.name }").AsString());
        }
    }

    // A host function that catches the termination of a nested call cannot let the script continue: the termination
    // stays until the outermost entry returns
    [Fact]
    public void ExecutionLimits_TerminationIsSticky()
    {
        using var engine = new JsEngine(new JsEngineOptions { MaxStatements = 1000 });
        var realm = engine.CreateRealm();
        var caught = 0;
        using (engine.Enter())
        {
            realm.GlobalObject.SetProperty("callAndSwallow", realm.CreateFunction("callAndSwallow", 1, (_, arguments) =>
            {
                try
                {
                    engine.Call(arguments[0], JsValue.Undefined);
                }
                catch (JsTerminationException)
                {
                    caught++;
                }

                return JsValue.Undefined;
            }));
        }

        var exception = Assert.Throws<JsTerminationException>(() => realm.Execute("callAndSwallow(() => { while (true) {} }); globalThis.after = 1;"));
        Assert.Equal(JsTerminationReason.StatementLimit, exception.Reason);
        Assert.Equal(1, caught);
        Assert.Equal("undefined", realm.Execute("typeof after").AsString());

        // The same from a nested host entry: the host catches the termination, and its next call is terminated too
        exception = Assert.Throws<JsTerminationException>(() => realm.Execute("callAndSwallow(() => { while (true) {} }); callAndSwallow(() => { globalThis.after = 1; });"));
        Assert.Equal(2, caught);
        Assert.Equal("undefined", realm.Execute("typeof after").AsString());

        // Once the outermost entry has returned, the next entry runs
        Assert.Equal(2, realm.Execute("1 + 1").AsNumber());
    }

    [Fact]
    public void ExecutionLimits_RunJobs()
    {
        // Each job is an entry: a self-replenishing queue keeps RunJobs running, unless it runs in an execution scope
        using (var engine = new JsEngine(new JsEngineOptions { MaxStatements = 1000 }))
        {
            var realm = engine.CreateRealm();
            realm.Execute("var count = 0; function f() { if (++count < 2000) Promise.resolve().then(f); } f()");
            engine.RunJobs();
            Assert.Equal(2000, realm.Execute("count").AsNumber());

            realm.Execute("function g() { Promise.resolve().then(g); } g()");
            var exception = Assert.Throws<JsTerminationException>(() =>
            {
                using var scope = engine.EnterExecutionScope();
                engine.RunJobs();
            });
            Assert.Equal(JsTerminationReason.StatementLimit, exception.Reason);
        }

        using (var engine = new JsEngine())
        {
            var realm = engine.CreateRealm();
            realm.Execute("async function g() { while (true) await null; } g()");
            var exception = Assert.Throws<JsTerminationException>(() =>
            {
                using var scope = engine.EnterExecutionScope(new JsExecutionLimits { Timeout = TimeSpan.FromMilliseconds(50) });
                engine.RunJobs();
            });
            Assert.Equal(JsTerminationReason.Timeout, exception.Reason);

        }

        using (var engine = new JsEngine())
        {
            var realm = engine.CreateRealm();
            using var cancellation = new CancellationTokenSource();
            DefineCancel(realm, cancellation);
            realm.Execute("var n = 0; function g() { if (++n === 100) cancel(); Promise.resolve().then(g); } g()");
            var exception = Assert.Throws<JsTerminationException>(() =>
            {
                using var scope = engine.EnterExecutionScope(new JsExecutionLimits { CancellationToken = cancellation.Token });
                engine.RunJobs();
            });
            Assert.Equal(JsTerminationReason.Canceled, exception.Reason);
            Assert.Equal(100, realm.Execute("n").AsNumber());
        }

        // Once the token of the engine is canceled, the jobs do not run and stay in the queue
        using var engineCancellation = new CancellationTokenSource();
        using (var engine = new JsEngine(new JsEngineOptions { CancellationToken = engineCancellation.Token }))
        {
            var realm = engine.CreateRealm();
            realm.Execute("var ran = false; Promise.resolve().then(() => { ran = true; });");
            engineCancellation.Cancel();
            var exception = Assert.Throws<JsTerminationException>(engine.RunJobs);
            Assert.Equal(JsTerminationReason.Canceled, exception.Reason);
            Assert.True(engine.HasPendingJobs);
        }
    }

    [Fact]
    public void ExecutionScope()
    {
        using var engine = new JsEngine(new JsEngineOptions { MaxStatements = 1500 });
        var realm = engine.CreateRealm();

        // The limits of the options apply to each entry...
        Assert.Equal(1000, realm.Execute("var i = 0; while (i < 1000) i++; i").AsNumber());
        Assert.Equal(1000, realm.Execute("var i = 0; while (i < 1000) i++; i").AsNumber());

        // ... and to a scope as a whole
        var exception = Assert.Throws<JsTerminationException>(() =>
        {
            using var scope = engine.EnterExecutionScope();
            realm.Execute("var i = 0; while (i < 1000) i++; i");
            realm.Execute("var i = 0; while (i < 1000) i++; i");
        });
        Assert.Equal(JsTerminationReason.StatementLimit, exception.Reason);

        // The limits of a scope add to the ones of the options
        exception = Assert.Throws<JsTerminationException>(() =>
        {
            using var scope = engine.EnterExecutionScope(new JsExecutionLimits { MaxStatements = 100 });
            realm.Execute("var i = 0; while (i < 1000) i++; i");
        });
        Assert.Equal(JsTerminationReason.StatementLimit, exception.Reason);

        // A canceled scope does not start
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        exception = Assert.Throws<JsTerminationException>(() => engine.EnterExecutionScope(new JsExecutionLimits { CancellationToken = cancellation.Token }));
        Assert.Equal(JsTerminationReason.Canceled, exception.Reason);

        // The token of a scope stops the JavaScript code and the host functions that check the interrupts
        using var cancellation2 = new CancellationTokenSource();
        using (engine.Enter())
        {
            realm.GlobalObject.SetProperty("cancel", realm.CreateFunction("cancel", 0, (_, _) =>
            {
                cancellation2.Cancel();
                engine.CheckInterrupt();
                return JsValue.Undefined;
            }));
        }

        exception = Assert.Throws<JsTerminationException>(() =>
        {
            using var scope = engine.EnterExecutionScope(new JsExecutionLimits { CancellationToken = cancellation2.Token });
            realm.Execute("cancel(); globalThis.after = 1;");
        });
        Assert.Equal(JsTerminationReason.Canceled, exception.Reason);
        Assert.Equal("undefined", realm.Execute("typeof after").AsString());

        // The scopes are exited in order
        var outer = engine.EnterExecutionScope();
        var inner = engine.EnterExecutionScope();
        Assert.Throws<InvalidOperationException>(outer.Dispose);
        inner.Dispose();
        outer.Dispose();
        Assert.Equal(3, realm.Execute("1 + 2").AsNumber());
    }

    // The Promise constructor rejects the promise after its catch block: a deep recursion through the executors throws a
    // RangeError instead of overflowing the stack of the thread (which would terminate the process)
    [Theory]
    [InlineData(10_000)]
    [InlineData(int.MaxValue)]
    public void DeepRecursionThroughPromiseExecutors(int recursionLimit)
    {
        Exception? error = null;
        string? result = null;
        var thread = new Thread(() =>
        {
            try
            {
                using var engine = new JsEngine(new JsEngineOptions { RecursionLimit = recursionLimit });
                var realm = engine.CreateRealm();
                result = realm.Execute("var depth = 0; function f() { depth++; new Promise(f); } f(); typeof depth").AsString();
                engine.RunJobs();
            }
            catch (Exception ex)
            {
                error = ex;
            }
        }, maxStackSize: 256 * 1024);
        thread.Start();
        thread.Join();
        Assert.Null(error);
        Assert.Equal("number", result);
    }

    [Fact]
    public void DeepRecursionThroughHostFunctionsThrowsARangeError()
    {
        // Without a recursion limit, the .NET stack is the limit: the recursion through host functions and conversions
        // throws a RangeError instead of overflowing the stack of the thread
        using var engine = new JsEngine(new JsEngineOptions { RecursionLimit = int.MaxValue });
        var realm = engine.CreateRealm();
        using var scope = engine.Enter();
        realm.GlobalObject.SetProperty("convert", realm.CreateFunction("convert", 1, (_, arguments) => engine.ToString(arguments[0])));
        Assert.Equal("RangeError", realm.Execute("""
            const value = { toString() { return convert(value); } };
            try { convert(value); } catch (e) { e.name }
            """).AsString());
    }

    // Each operation calls recurse() again (through the host function convert) from a place where the error leaves a
    // .NET catch block of the engine: the generators, the steps of the iterators and the closing of the iterators
    [Theory]
    [InlineData("function* g() { yield convert(step); } g().next();")]
    [InlineData("Array.from({ [Symbol.iterator]() { return { next() { return convert(step); } }; } });")]
    [InlineData("const a = [0]; Object.defineProperty(a, 0, { get() { return convert(step); } }); new Set(a);")]
    [InlineData("new Set(Array.prototype.values.call({ length: 1, get 0() { return convert(step); } }));")]
    [InlineData("Array.from({ [Symbol.iterator]() { return { next() { return { get done() { return convert(step); } }; } }; } });")]
    [InlineData("Array.from({ [Symbol.iterator]() { return { next() { return { done: false, get value() { return convert(step); } }; } }; } });")]
    [InlineData("Array.from([1], () => convert(step));")]
    [InlineData("new Map([{ get 0() { return convert(step); } }]);")]
    [InlineData("new WeakMap([{ get 0() { return convert(step); } }]);")]
    [InlineData("Map.groupBy([1], () => convert(step));")]
    [InlineData("class S extends Set { add() { return convert(step); } } new S([1]);")]
    [InlineData("Object.fromEntries([{ get 0() { return convert(step); } }]);")]
    [InlineData("Object.groupBy([1], () => convert(step));")]
    [InlineData("[1].values().take({ valueOf() { return convert(step); } });")]
    [InlineData("[1].values().forEach(() => convert(step));")]
    [InlineData("[1].values().join({ toString() { return convert(step); } });")]
    [InlineData("[{ toString() { return convert(step); } }].values().join();")]
    [InlineData("[1].values().map(() => convert(step)).next();")]
    [InlineData("[1].values().flatMap(() => ({ next() { return convert(step); } })).next();")]
    [InlineData("[1].values().flatMap(() => ({ get [Symbol.iterator]() { return convert(step); } })).next();")]
    [InlineData("const h = [1].values().flatMap(() => ({ next() { return { value: 1, done: false }; }, return() { return convert(step); } })); h.next(); h.return();")]
    [InlineData("Iterator.zip([{ next() { return convert(step); } }]).next();")]
    [InlineData("Iterator.zip([{ next() { return { done: true }; } }, { next() { return convert(step); } }], { mode: 'strict' }).next();")]
    [InlineData("Iterator.zip({ [Symbol.iterator]() { return { next() { return convert(step); } }; } });")]
    [InlineData("Iterator.zip([{ get [Symbol.iterator]() { return convert(step); } }]);")]
    [InlineData("Iterator.zip([], { mode: 'longest', padding: { get [Symbol.iterator]() { return convert(step); } } });")]
    [InlineData("Iterator.zip([[]], { mode: 'longest', padding: { [Symbol.iterator]() { return { next() { return convert(step); } }; } } });")]
    [InlineData("Iterator.zip([[]], { mode: 'longest', padding: { [Symbol.iterator]() { return { next() { return { value: 1, done: false }; }, return() { return convert(step); } }; } } });")]
    [InlineData("Iterator.zipKeyed({ get a() { return convert(step); } });")]
    [InlineData("Iterator.zipKeyed({ a: [] }, { mode: 'longest', padding: { get a() { return convert(step); } } });")]
    public void DeepRecursionThroughBuiltinsThrowsARangeError(string operation)
    {
        using var engine = new JsEngine(new JsEngineOptions { RecursionLimit = int.MaxValue });
        var realm = engine.CreateRealm();
        using var scope = engine.Enter();
        realm.GlobalObject.SetProperty("convert", realm.CreateFunction("convert", 1, (_, arguments) => engine.ToString(arguments[0])));
        Assert.Equal("RangeError", realm.Execute($$"""
            const step = { toString() { recurse(); return ''; } };
            function recurse() { {{operation}} }
            try { recurse(); } catch (e) { e.name }
            """).AsString());
    }

    // A termination or a .NET exception leaves nested calls of async functions and async generators, whose promises are
    // rejected, without a dispatch of the exception nested in each level, which overflows the stack
    [Theory]
    [InlineData("async function f(n) { if (n === 0) { stop(); } f(n - 1); } const start = n => f(n);")]
    [InlineData("async function* f(n) { if (n === 0) { stop(); } f(n - 1).next(); } const start = n => { f(n).next(); };")]
    [InlineData("async function f(n) { if (n === 0) { stop(); } await { get then() { f(n - 1); } }; } const start = n => f(n);")]
    public void DeepAsyncCalls_TerminationAndHostExceptionPropagate(string functions)
    {
        // The deepest calls that the stack accepts are measured first
        var code = "let depth = 0; let stop = () => { };" + functions + """
            for (let i = 1; ; i = Math.ceil(i * 1.1) + 1) {
              let reached = false;
              stop = () => { reached = true; };
              start(i);
              if (!reached) break;
              depth = Math.floor(i * 0.8);
            }
            """;
        RunOnThread(1024 * 1024, () =>
        {
            using var engine = new JsEngine(new JsEngineOptions { RecursionLimit = int.MaxValue, MaxStatements = 1_000_000 });
            var realm = engine.CreateRealm();
            using (engine.Enter())
            {
                realm.GlobalObject.SetProperty("boom", realm.CreateFunction("boom", 0, (_, _) => throw new IOException("Boom")));
            }

            realm.Execute(code);
            Assert.True(realm.Execute("depth").AsNumber() >= 8);
            Assert.Throws<IOException>(() => realm.Execute("stop = boom; start(depth);"));
            Assert.Throws<JsTerminationException>(() => realm.Execute("stop = () => { while (true); }; start(depth);"));
            Assert.Equal(3, realm.Execute("1 + 2").AsNumber());
        });
    }

    // The error that replaces an exception at the boundary of a ShadowRealm is not thrown from the catch block of the
    // exception: the errors through nested wrapped functions do not overflow the stack
    [Theory]
    [InlineData("const wrap = new ShadowRealm().evaluate('f => f'); function recurse() { count++; wrap(recurse)(); }")]
    [InlineData("function recurse() { count++; new ShadowRealm().evaluate('f => f()')(recurse); }")]
    [InlineData("const wrap = new ShadowRealm().evaluate('f => 1'); function recurse() { count++; wrap(Object.defineProperty(() => { }, 'length', { get: recurse })); }")]
    public void DeepRecursionThroughWrappedFunctionsThrowsATypeError(string functions)
    {
        RunOnThread(1024 * 1024, () =>
        {
            using var engine = new JsEngine(new JsEngineOptions { RecursionLimit = int.MaxValue });
            Assert.Equal("true,TypeError", engine.CreateRealm().Execute("let count = 0;" + functions + "try { recurse(); } catch (e) { [count > 10, e.name].join(); }").AsString());
        });
    }

    // The reject function of a capability can be a function of the script: it is not called from the catch block of the
    // exception. The error is a TypeError when the stack ends in the constructor of the capability
    [Theory]
    [InlineData("P.try(recurse);")]
    [InlineData("P.all({ get [Symbol.iterator]() { return recurse(); } });")]
    [InlineData("P.race({ [Symbol.iterator]() { return { next: recurse }; } });")]
    [InlineData("P.all({ [Symbol.iterator]() { return { next: recurse, return: recurse }; } });")]
    public void DeepRecursionThroughPromiseCapabilitiesThrowsAnError(string operation)
    {
        RunOnThread(1024 * 1024, () =>
        {
            using var engine = new JsEngine(new JsEngineOptions { RecursionLimit = int.MaxValue });
            var result = engine.CreateRealm().Execute($$"""
                class P extends Promise { constructor(executor) { super(resolve => executor(resolve, e => { throw e; })); } }
                let count = 0;
                function recurse() { if (count++ > 5000) throw new RangeError(); {{operation}} }
                try { recurse(); } catch (e) { [count > 10, e.name].join(); }
                """).AsString();
            Assert.True(result is "true,RangeError" or "true,TypeError", result);
        });
    }

    // The interpreter pushes the frames of these calls: the recursion does not use the .NET stack
    [Theory]
    [InlineData(true, "function f(n) { return n === 0 ? 0 : 1 + f.call(null, n - 1); }")]
    [InlineData(true, "function f(n) { return n === 0 ? 0 : 1 + f.apply(null, [n - 1]); }")]
    [InlineData(true, "function f(n) { return n === 0 ? 0 : 1 + f.apply(...[null, [n - 1]]); }")]
    [InlineData(true, "function f(n) { return n === 0 ? 0 : 1 + Reflect.apply(f, null, [n - 1]); }")]
    [InlineData(true, "const bound = f.bind(null); function f(n) { return n === 0 ? 0 : 1 + bound(n - 1); }")]
    [InlineData(true, "const Bound = F.bind(null); function F(n) { this.n = n === 0 ? 0 : 1 + new Bound(n - 1).n; } const f = n => new F(n).n;")]
    [InlineData(false, "class A { constructor(n) { this.n = n === 0 ? 0 : 1 + new B(n - 1).n; } } class B extends A { constructor(n) { super(n); } } const f = n => new B(n).n;")]
    [InlineData(false, "class A { constructor(n) { this.n = n === 0 ? 0 : 1 + new B(n - 1).n; } } class B extends A { } const f = n => new B(n).n;")]
    public void DeepRecursionThroughForwardedCallsDoesNotUseTheStack(bool compiled, string functions)
    {
        RunOnThread(1024 * 1024, () =>
        {
            foreach (var enableCompilation in (bool[])(compiled ? [false, true] : [false]))
            {
                using var engine = new JsEngine(new JsEngineOptions { EnableCompilation = enableCompilation, CompilationThreshold = 2 });
                Assert.Equal("4500,4500,RangeError", engine.CreateRealm().Execute(functions + "; let error; const results = [f(4500), f(4500)]; try { f(1e6); } catch (e) { error = e.name; } [...results, error].join();").AsString());
            }
        });
    }

    // The callbacks of the built-ins nest the interpreter: the frame of its unoptimized code limited the recursion to about
    // 200 levels. The optimized frames also vary with what the .NET JIT inlines from the profile of the other tests: from
    // about 380 to 590 levels for map on Windows x64. A debug build of the engine is never optimized.
    [Theory]
    [InlineData("function f() { count++; [1].map(f); }")]
    [InlineData("const o = { get p() { count++; return o.p; } }; function f() { o.p; }")]
    [InlineData("function f() { count++; for (const x of g()); } function* g() { f(); }")]
    public void DeepRecursionThroughBuiltins(string functions)
    {
        if (typeof(JsEngine).Assembly.GetCustomAttribute<DebuggableAttribute>() is { IsJITOptimizerDisabled: true })
        {
            global::Xunit.Assert.Skip("The engine is not optimized.");
        }

        RunOnThread(1536 * 1024, () =>
        {
            using var engine = new JsEngine(new JsEngineOptions { EnableCompilation = false });
            var count = engine.CreateRealm().Execute("let count = 0;" + functions + "try { f(); } catch (e) { e instanceof RangeError ? count : -1 }").AsNumber();
            Assert.True(count >= 300, $"{count} levels");
        });
    }

    // OrdinaryHasInstance and InstanceofOperator call each other for each bound function: a loop, as a script can create a
    // chain of any length
    [Theory]
    [InlineData("null")]
    [InlineData("Function.prototype")]
    public void InstanceOf_LongChainOfBoundFunctions(string prototype)
    {
        RunOnThread(256 * 1024, () =>
        {
            using var engine = new JsEngine();
            Assert.Equal("true,false,true,false", engine.CreateRealm().Execute($$"""
                const bind = Function.prototype.bind;
                const target = Object.setPrototypeOf(function () { }, {{prototype}});
                let f = target;
                for (let i = 0; i < 50_000; i++) f = bind.call(f);
                const hasInstance = Function.prototype[Symbol.hasInstance];
                [new target() instanceof f, {} instanceof f, hasInstance.call(f, new target()), hasInstance.call(f, {})].join();
                """).AsString());
        });
    }

    [Fact]
    public void InstanceOf_BoundFunction_UsesTheHasInstanceMethodOfEachTarget()
    {
        using var engine = new JsEngine();
        Assert.Equal("true,true,false,TypeError", engine.CreateRealm().Execute("""
            class Even { static [Symbol.hasInstance](n) { return n % 2 === 0; } }
            const bound = Even.bind().bind();
            const own = Object.defineProperty((function () { }).bind(), Symbol.hasInstance, { value: () => 1 });
            const results = [2 instanceof bound, 0 instanceof own.bind(), 3 instanceof bound];
            try { ({}) instanceof (() => { }).bind(); } catch (e) { results.push(e.name); }
            results.join();
            """).AsString());
    }

    // An await whose operand throws (the constructor getter of a promise) throws in the function, which resumes in a loop
    [Theory]
    [InlineData("(async () => { let n = 0; for (let i = 0; i < 20_000; i++) { try { await p; } catch (e) { n += e; } } result = n; })();")]
    [InlineData("(async function* () { let n = 0; for (let i = 0; i < 20_000; i++) { try { await p; } catch (e) { n += e; } } result = n; })().next();")]
    [InlineData("(async function* () { let n = 0; for (let i = 0; i < 20_000; i++) { try { yield p; } catch (e) { n += e; } } result = n; })().next();")]
    [InlineData("(async () => { let n = 0; for (let i = 0; i < 20_000; i++) { try { for await (const x of [p]); } catch (e) { n += e; } } result = n; })();")]
    [InlineData("const g = (async function* () { })(); g.next(); for (let i = 0; i < 20_000; i++) g.return(p).catch(e => { result += e; });")]
    [InlineData("const g = (async function* () { while (true) yield 1; })(); for (let i = 0; i < 20_000; i++) g.next().then(r => { result += r.value; });")]
    public void Await_ThrowingOperand_ResumesInALoop(string code)
    {
        RunOnThread(512 * 1024, () =>
        {
            using var engine = new JsEngine();
            var realm = engine.CreateRealm();
            realm.Execute("""
                globalThis.result = 0;
                const p = Promise.resolve(1);
                Object.defineProperty(p, 'constructor', { get() { throw 1; } });
                """ + code);
            engine.RunJobs();
            Assert.Equal(20_000, realm.Execute("result").AsNumber());
        });
    }

    [Fact]
    public void Await_OperandStoppedByATermination_RejectsTheAsyncFunction()
    {
        using var engine = new JsEngine(new JsEngineOptions { MaxStatements = 10_000 });
        var realm = engine.CreateRealm();
        realm.Execute("""
            globalThis.r = [];
            const p = Promise.resolve(1);
            Object.defineProperty(p, 'constructor', { get() { while (true); } });
            async function f() { await 0; try { await p; } finally { r.push('finally'); } }
            f().catch(e => r.push(e.message));
            """);
        Assert.Throws<JsTerminationException>(engine.RunJobs);
        engine.RunJobs();
        Assert.Equal("The execution was terminated: The script exceeded its statement limit", realm.Execute("r.join()").AsString());
    }

    private static void RunOnThread(int maxStackSize, Action action)
    {
        System.Runtime.ExceptionServices.ExceptionDispatchInfo? error = null;
        var thread = new Thread(() =>
        {
            try
            {
                action();
            }
            catch (Exception ex)
            {
                error = System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(ex);
            }
        }, maxStackSize);
        thread.Start();
        thread.Join();
        error?.Throw();
    }

    // [[Get]], [[Set]] and [[HasProperty]] walk a long chain of ordinary prototypes in a loop, without using the .NET stack
    [Theory]
    [InlineData("o[0] = 1; o[0] + ':' + Object.keys(o)", "1:0")]
    [InlineData("o.foo = 1; o.foo + ':' + Object.keys(o)", "1:foo")]
    [InlineData("const r = {}; Reflect.set(o, 'foo', 1, r) + ':' + r.foo + ':' + o.foo", "true:1:undefined")]
    [InlineData("Reflect.set(o, 0, 1, o) + ':' + o[0]", "true:1")]
    [InlineData("root.bar = 2; o.bar + ':' + ('bar' in o) + ':' + ('baz' in o) + ':' + (0 in o)", "2:true:false:false")]
    [InlineData("Object.defineProperty(root, 0, { set(v) { this.set = v; } }); o[0] = 3; o.set + ':' + Object.hasOwn(o, 0)", "3:false")]
    [InlineData("root.foo = 1; Object.freeze(root); o.foo = 2", "TypeError")]
    public void LongChainOfOrdinaryPrototypes(string operation, string expected)
    {
        string? result = null;
        Exception? error = null;
        var thread = new Thread(() =>
        {
            try
            {
                using var engine = new JsEngine(new JsEngineOptions { RecursionLimit = int.MaxValue });
                var realm = engine.CreateRealm();
                result = realm.Execute($$"""
                    'use strict';
                    const root = {};
                    let o = root;
                    for (let i = 0; i < 1e6; i++) o = Object.create(o);
                    try { {{operation}} } catch (e) { e.name }
                    """).ToString();
            }
            catch (Exception ex)
            {
                error = ex;
            }
        }, maxStackSize: 256 * 1024);
        thread.Start();
        thread.Join();
        Assert.Null(error);
        Assert.Equal(expected, result);
    }

    // The internal methods of an exotic prototype (an array) are a call: a long chain of arrays throws a RangeError instead
    // of overflowing the stack of the thread (which would terminate the process)
    [Theory]
    [InlineData("a.foo", 10_000)]
    [InlineData("a.foo", int.MaxValue)]
    [InlineData("a[1e6]", int.MaxValue)]
    [InlineData("'foo' in a", 10_000)]
    [InlineData("'foo' in a", int.MaxValue)]
    [InlineData("1e6 in a", int.MaxValue)]
    [InlineData("a.foo = 1", 10_000)]
    [InlineData("a.foo = 1", int.MaxValue)]
    [InlineData("Reflect.set(a, 'foo', 1, {})", int.MaxValue)]
    [InlineData("Reflect.set(Object.create(a), 'foo', 1)", int.MaxValue)]
    public void LongChainOfArrayPrototypesThrowsARangeError(string operation, int recursionLimit)
    {
        string? result = null;
        Exception? error = null;
        var thread = new Thread(() =>
        {
            try
            {
                using var engine = new JsEngine(new JsEngineOptions { RecursionLimit = recursionLimit });
                var realm = engine.CreateRealm();
                result = realm.Execute($$"""
                    let a = [];
                    function F() {}
                    for (let i = 0; i < 100_000; i++) { F.prototype = a; a = Reflect.construct(Array, [], F); }
                    try { {{operation}}; 'no error' } catch (e) { e.name }
                    """).AsString();
            }
            catch (Exception ex)
            {
                error = ex;
            }
        }, maxStackSize: 256 * 1024);
        thread.Start();
        thread.Join();
        Assert.Null(error);
        Assert.Equal("RangeError", result);
    }

    // The list of arguments of apply has at most 500,000 elements, the limit of SpiderMonkey (fuzz regression: 16,777,215
    // reads of a sparse object took seconds)
    [Fact]
    public void ApplyWithTooManyArgumentsThrowsARangeError()
    {
        using var engine = new JsEngine();
        var realm = engine.CreateRealm();
        Assert.Equal("NaN,5,RangeError,RangeError,RangeError,RangeError", realm.Execute("""
            const r = [Math.max.apply(null, { length: 500000, 0: 1 }), Reflect.apply(Math.max, null, Array(500000).fill(5))];
            const calls = [
              () => Math.max.apply(null, { length: 16777215, 0: 1 }),
              () => Math.max.apply(null, { length: 500001 }),
              () => Reflect.apply(Math.max, null, new Array(500001)),
              () => Reflect.construct(Array, { length: 500001 }),
            ];
            for (const call of calls) {
              try { call(); r.push('no error'); } catch (e) { r.push(e.name); }
            }
            r.join()
            """).AsString());
    }

    [Fact]
    public void ProxyOwnKeysAcceptsMoreKeysThanTheArgumentLimit()
    {
        using var engine = new JsEngine();
        var realm = engine.CreateRealm();
        Assert.Equal(600_000, realm.Execute("""
            const keys = Array.from({ length: 600000 }, (_, i) => 'k' + i);
            Reflect.ownKeys(new Proxy({}, { ownKeys: () => keys })).length
            """).AsNumber());
    }

    [Fact]
    public void SyntaxErrorsHaveTheirLocation()
    {
        using var engine = new JsEngine();
        var realm = engine.CreateRealm();
        var exception = Assert.Throws<JsException>(() => realm.Execute("var a = 1;\nvar = 2;", "script.js"));
        Assert.Equal("script.js", exception.Location?.Url);
        Assert.Equal(2, exception.Location?.Line);

        // The module of an inline script is located in its document
        exception = Assert.Throws<JsException>(() => realm.ParseModule("export const a = 1;\nexport const = 2;", "page.html", hostDefined: null, lineOffset: 10, columnOffset: 4));
        Assert.Equal(new JsSourceLocation("page.html", 12, 14), exception.Location);

        using var scope = engine.Enter();
        var error = realm.CreateError(JsErrorType.TypeError, "custom");
        exception = new JsException(error, new JsSourceLocation("other.js", 3, 4));
        Assert.Equal(new JsSourceLocation("other.js", 3, 4), exception.Location);
        Assert.Equal(error, exception.Value);
    }

    [Fact]
    public void ModuleEvaluationErrorHasItsLocation()
    {
        using var engine = new JsEngine();
        var realm = engine.CreateRealm();
        var module = realm.ParseModule("export const a = 1;\n  throw new Error('boom');", "module.js");
        module.LoadRequestedModules();
        module.Link();
        var promise = module.Evaluate().AsObject();
        Assert.True(promise.TryGetPromiseState(out var state, out _, out _));
        Assert.Equal(JsPromiseState.Rejected, state);
        Assert.True(module.HasEvaluationError);
        Assert.Equal(new JsSourceLocation("module.js", 2, 3), module.EvaluationErrorLocation);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RecursionLimit_ConstructorCalledByABuiltIn_CountsOneCall(bool enableCompilation)
    {
        // Each level is 3 calls: the getter, Reflect.construct and the constructor (the limit is reached before the end of the
        // stack of the threads of Windows)
        using var engine = new JsEngine(new JsEngineOptions { RecursionLimit = 150, EnableCompilation = enableCompilation, CompilationThreshold = 2 });
        var result = engine.CreateRealm().Execute("""
            class C { constructor(value) { this.value = value.p; } }
            let count = 0;
            const value = { get p() { count++; return Reflect.construct(C, [value]); } };
            const results = [];
            for (let i = 0; i < 5; i++) { count = 0; try { new C(value); } catch (e) { results.push(count + e.name); } }
            results.join();
            """);
        Assert.Equal("50RangeError,50RangeError,50RangeError,50RangeError,50RangeError", result.AsString());
    }

    [Theory]
    [InlineData("function f() { !f(); } f()")]
    [InlineData("function f() { return 1 + f(); } f()")]
    [InlineData("class C { constructor() { !new C(); } } new C()")]
    [InlineData("function leaf() { return 1; } function f(n) { return n === 0 ? 1 + leaf() : 1 + f(n - 1); } f(1); f(1); f(1); f(39)")]
    [InlineData("class Leaf { } function f(n) { return n === 0 ? !new Leaf() : 1 + f(n - 1); } f(1); f(1); f(1); f(39)")]
    public void RecursionLimit_LocationOfTheError_IsTheSameInTheCompiledCode(string code)
    {
        Assert.Equal(GetLocation(enableCompilation: false), GetLocation(enableCompilation: true));

        JsSourceLocation? GetLocation(bool enableCompilation)
        {
            // (the compiled functions call each other without the interpreter below 64 nested calls)
            using var engine = new JsEngine(new JsEngineOptions { RecursionLimit = 40, EnableCompilation = enableCompilation, CompilationThreshold = 1 });
            var exception = Assert.Throws<JsException>(() => engine.CreateRealm().Execute(code));
            Assert.Contains("Maximum call stack size exceeded", exception.Message);
            return exception.Location;
        }
    }

    [Fact]
    public void ReadmeExample_Execute()
    {
        #region JavaScriptEngine_Execute
        using var engine = new JsEngine(new JsEngineOptions
        {
            Timeout = TimeSpan.FromSeconds(5), // per entry into JavaScript
            RecursionLimit = 1_000,
        });

        var realm = engine.CreateRealm();

        // Expose a .NET function to the scripts. They can pass any value, and fewer arguments than expected: convert the
        // arguments explicitly (AsNumber throws when a value is not a number)
        using (engine.Enter())
        {
            realm.GlobalObject.SetProperty("add", realm.CreateFunction("add", 2, (thisValue, arguments) =>
            {
                var left = arguments.Length > 0 ? engine.ToNumber(arguments[0]) : double.NaN;
                var right = arguments.Length > 1 ? engine.ToNumber(arguments[1]) : double.NaN;
                return left + right;
            }));
        }

        var result = realm.Execute("const values = [1, 2, 3].map(x => add(x, 10)); values.join('-')");
        Assert.Equal("11-12-13", result.AsString());
        Assert.Equal("6,NaN", realm.Execute("[add('5', 1), add(1)].join()").AsString());

        // The promise jobs run when the host asks for them
        realm.Execute("globalThis.log = []; Promise.resolve().then(() => log.push('job')); log.push('script');");
        engine.RunJobs();
        Assert.Equal("script,job", realm.Execute("log.join()").AsString());

        // An uncaught JavaScript error is a JsException
        var exception = Assert.Throws<JsException>(() => realm.Execute("null.x"));
        Assert.StartsWith("TypeError", exception.Message, StringComparison.Ordinal);
        #endregion
    }

    [Fact]
    public void ReadmeExample_Modules()
    {
        #region JavaScriptEngine_Modules
        var files = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["main.js"] = "import { square } from './math.js'; globalThis.result = square(7);",
            ["math.js"] = "export function square(x) { return x * x; }",
        };

        using var engine = new JsEngine(new JsEngineOptions { ModuleLoader = new DictionaryModuleLoader(files) });
        var realm = engine.CreateRealm();
        var module = realm.ParseModule(files["main.js"], "main.js");
        module.LoadRequestedModules();
        engine.RunJobs();
        module.Link();
        module.Evaluate();
        engine.RunJobs();

        Assert.Equal(49, realm.Execute("result").AsNumber());
        #endregion
    }

    [Fact]
    public void Documentation_Debugger()
    {
        #region JavaScriptEngine_Debugger
        var pauses = new List<string>();
        var debugger = new JsBreakpointDebugger(pause =>
        {
            // The script waits here: inspect its state, then return how it resumes
            var local = pause.Event.GetScopes()[0];
            pauses.Add($"{pause.Reason} {pause.Event.FunctionName}@{pause.Location.Line}: {string.Join(", ", local.Variables)}");
            if (pause.Reason is JsPauseReason.Step)
            {
                // Evaluate code in the paused function: it reads and changes its variables
                Assert.Equal(20, pause.Event.Evaluate("amount").AsNumber());
                pause.Event.Evaluate("amount = 25");
                return JsStepAction.Continue;
            }

            return JsStepAction.StepOver;
        });

        // Pause at line 3 when quantity > 1
        debugger.AddBreakpoint("cart.js", line: 3, condition: "quantity > 1");

        using var engine = new JsEngine(new JsEngineOptions { Debugger = debugger });
        var realm = engine.CreateRealm();
        realm.Execute("""
            var total = 0;
            function add(price, quantity) {
              let amount = price * quantity;
              total += amount;
            }
            add(10, 2);
            add(3, 1);
            """, "cart.js");

        Assert.Equal(
            [
                "Breakpoint add@3: price = 10, quantity = 2, arguments = [object Arguments], amount (uninitialized)",
                "Step add@4: price = 10, quantity = 2, arguments = [object Arguments], amount = 20",
            ],
            pauses);
        Assert.Equal(28, realm.Execute("total").AsNumber());
        #endregion
    }

    [Fact]
    public void Documentation_CoverageDebugger()
    {
        #region JavaScriptEngine_CoverageDebuggerUsage
        var debugger = new CoverageDebugger();
        using (var engine = new JsEngine(new JsEngineOptions { Debugger = debugger }))
        {
            engine.CreateRealm().Execute("""
                function check(value) {
                  if (value < 0) {
                    return 'negative';
                  }
                  return 'positive';
                }
                check(1);
                """, "check.js");
        }

        // Line 3 did not run
        Assert.Contains(("check.js", 5), debugger.CoveredLines);
        Assert.DoesNotContain(("check.js", 3), debugger.CoveredLines);
        #endregion
    }

    [Fact]
    public void Debugger_Scopes()
    {
        var scopes = new List<string>();
        var debugger = new JsBreakpointDebugger(pause =>
        {
            foreach (var scope in pause.Event.GetScopes())
            {
                var variables = scope.Kind is JsDebugScopeKind.Global ? "global object" : scope.BindingObject is { } obj ? "object" : string.Join(", ", scope.Variables);
                scopes.Add($"{scope.Kind}: {variables}");
            }

            return JsStepAction.Continue;
        });

        using var engine = new JsEngine(new JsEngineOptions { Debugger = debugger });
        var realm = engine.CreateRealm();
        realm.Execute("""
            let counter = 1;
            var notLexical = 2;
            function outer(a) {
              'use strict';
              const captured = a * 2;
              return (b) => {
                for (let i = 0; i < 1; i++) {
                  try {
                    throw new Error('x');
                  } catch (error) {
                    debugger;
                    let later = 0;
                  }
                }
              };
            }
            outer(5)(7);
            """, "scopes.js");

        Assert.Equal(
            [
                "Block: later (uninitialized)",
                "Catch: error = [object Error]",
                "Block: i = 0",
                "Local: b = 7",
                "Closure: a = 5, arguments = [object Arguments], captured = 10",
                "Script: counter = 1",
                "Global: global object",
            ],
            scopes);

        // A with statement, sloppy eval vars and a module
        scopes.Clear();
        realm.Execute("""
            function f() {
              eval('var fromEval = 1');
              with ({ p: 1 }) {
                debugger;
              }
            }
            f();
            """, "with.js");
        Assert.Equal(["With: object", "Local: arguments = [object Arguments], fromEval = 1", "Script: counter = 1", "Global: global object"], scopes);
    }

    [Fact]
    public void Debugger_ScopesOfParametersWithExpressions()
    {
        var values = new List<string>();
        var debugger = new JsBreakpointDebugger(pause =>
        {
            // The body var x shadows the parameter x: the scope has the binding that the code sees
            var local = pause.Event.GetScopes()[0];
            Assert.True(local.TryGetVariable("x", out var x));
            values.Add($"{string.Join(", ", local.Variables)} | {x.Value} | {pause.Event.Evaluate("x")}");
            return JsStepAction.Continue;
        });

        using var engine = new JsEngine(new JsEngineOptions { Debugger = debugger });
        engine.CreateRealm().Execute("function f(x = 1, y = 3) { var x = 2; debugger; }\nf();");

        Assert.Equal(["y = 3, arguments = [object Arguments], x = 2 | 2 | 2"], values);
    }

    [Fact]
    public void Debugger_EvaluateSuperCallInDerivedConstructor()
    {
        var debugger = new JsBreakpointDebugger(pause =>
        {
            if (pause.Event.FunctionName is "Derived")
            {
                pause.Event.Evaluate("super(5)");
            }
            else
            {
                // super() is a syntax error outside a derived constructor
                var exception = Assert.Throws<JsException>(() => pause.Event.Evaluate("super()"));
                Assert.StartsWith("SyntaxError", exception.Message, StringComparison.Ordinal);
            }

            return JsStepAction.Continue;
        });

        using var engine = new JsEngine(new JsEngineOptions { Debugger = debugger });
        var result = engine.CreateRealm().Execute("""
            class Base { constructor(v) { this.v = v; debugger; } }
            class Derived extends Base { constructor() { debugger; } }
            new Derived().v;
            """);

        Assert.Equal(5, result.AsNumber());
    }

    [Fact]
    public void Debugger_ScopesOfModules()
    {
        var scopes = new List<string>();
        var debugger = new JsBreakpointDebugger(pause =>
        {
            scopes.AddRange(pause.Event.GetScopes().Where(scope => scope.Kind is JsDebugScopeKind.Module).Select(scope => string.Join(", ", scope.Variables)));
            return JsStepAction.Continue;
        });

        using var engine = new JsEngine(new JsEngineOptions
        {
            Debugger = debugger,
            ModuleLoader = new DictionaryModuleLoader(new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["lib.js"] = "export const value = 42;",
            }),
        });
        var realm = engine.CreateRealm();
        var module = realm.ParseModule("import { value } from './lib.js';\nconst local = value + 1;\ndebugger;", "main.js");
        module.LoadRequestedModules();
        engine.RunJobs();
        module.Link();
        module.Evaluate();
        engine.RunJobs();

        Assert.Equal(["value = 42, local = 43"], scopes);
    }

    [Fact]
    public void Debugger_EvaluateInFrames()
    {
        var results = new List<string>();
        var debugger = new JsBreakpointDebugger(pause =>
        {
            var stack = pause.Event.GetCallStack();
            results.Add(string.Join(" < ", stack.Select(frame => $"{frame.FunctionName ?? "(top)"}@{frame.Location.Line}:{frame.Location.Column}")));
            results.Add(pause.Event.Evaluate("[this.name, x, typeof arguments, new.target === undefined, super.greet(), this.#secret].join()").ToString());

            // The variables of the callers
            results.Add(stack[1].Evaluate("typeof x + ' ' + instance.name").ToString());
            results.Add(stack[2].Evaluate("outerValue").ToString());

            // A change made by the debugger is seen by the script
            pause.Event.Evaluate("x = 100");
            stack[2].Evaluate("outerValue = 'changed'");

            // Errors are JsException
            Assert.Throws<JsException>(() => pause.Event.Evaluate("notDefined"));
            Assert.Throws<JsException>(() => pause.Event.Evaluate("1 +"));
            return JsStepAction.Continue;
        });

        using var engine = new JsEngine(new JsEngineOptions { Debugger = debugger, AllowStringCompilation = false });
        var realm = engine.CreateRealm();
        var result = realm.Execute("""
            class Base { greet() { return 'hi'; } }
            class Derived extends Base {
              #secret = 's';
              constructor() { super(); this.name = 'derived'; }
              run(x) {
                debugger;
                return x;
              }
            }
            function call() {
              const instance = new Derived();
              return instance.run(1);
            }
            var outerValue = 'outer';
            call() + ' ' + outerValue;
            """, "eval.js");

        Assert.Equal(
            [
                "run@6:5 < call@12:19 < (top)@15:1",
                "derived,1,object,true,hi,s",
                "undefined derived",
                "outer",
            ],
            results);
        Assert.Equal("100 changed", result.ToString());
    }

    [Fact]
    public void Debugger_EventsCannotBeUsedAfterTheCallback()
    {
        JsDebugEvent? saved = null;
        IReadOnlyList<JsDebugFrame>? frames = null;
        var debugger = new JsBreakpointDebugger(pause =>
        {
            saved = pause.Event;
            frames = pause.Event.GetCallStack();
            return JsStepAction.Continue;
        });

        using var engine = new JsEngine(new JsEngineOptions { Debugger = debugger });
        engine.CreateRealm().Execute("debugger;");

        Assert.NotNull(saved);
        Assert.NotNull(frames);
        Assert.Throws<InvalidOperationException>(() => saved.Value.Evaluate("1"));
        Assert.Throws<InvalidOperationException>(() => saved.Value.GetScopes());
        Assert.Throws<InvalidOperationException>(() => frames[0].GetScopes());
        Assert.Throws<InvalidOperationException>(() => default(JsDebugEvent).GetCallStack());
    }

    [Fact]
    public void Debugger_Stepping()
    {
        const string Script = """
            function inner() {
              return 1;
            }
            function outer() {
              const a = inner();
              const b = inner();
              return a + b;
            }
            outer();
            outer();
            """;

        Assert.Equal(["9", "5", "2", "6", "2", "7", "10"], Run([JsStepAction.StepInto, JsStepAction.StepInto, JsStepAction.StepInto, JsStepAction.StepInto, JsStepAction.StepInto, JsStepAction.StepInto]));
        Assert.Equal(["9", "10"], Run([JsStepAction.StepOver, JsStepAction.StepOver]));
        Assert.Equal(["9", "5", "6", "7", "10"], Run([JsStepAction.StepInto, JsStepAction.StepOver, JsStepAction.StepOver, JsStepAction.StepOver]));
        Assert.Equal(["9", "5", "2", "6", "10"], Run([JsStepAction.StepInto, JsStepAction.StepInto, JsStepAction.StepOut, JsStepAction.StepOut]));

        List<string> Run(JsStepAction[] actions)
        {
            var lines = new List<string>();
            var index = 0;
            var debugger = new JsBreakpointDebugger(pause =>
            {
                lines.Add(pause.Location.Line.ToString(CultureInfo.InvariantCulture));
                return index < actions.Length ? actions[index++] : JsStepAction.Continue;
            });
            debugger.AddBreakpoint("step.js", 9);

            using var engine = new JsEngine(new JsEngineOptions { Debugger = debugger });
            engine.CreateRealm().Execute(Script, "step.js");
            return lines;
        }
    }

    [Fact]
    public void Debugger_Breakpoints()
    {
        var pauses = new List<string>();
        var debugger = new JsBreakpointDebugger(pause =>
        {
            pauses.Add($"{pause.Reason}@{pause.Location.Line}:{pause.Location.Column}");
            return JsStepAction.Continue;
        });

        var line = debugger.AddBreakpoint("bp.js", 2);
        var column = debugger.AddBreakpoint("bp.js", 3, column: 8);
        var condition = debugger.AddBreakpoint("bp.js", 4, condition: "i === 1");
        var throwing = debugger.AddBreakpoint("bp.js", 5, condition: "notDefined.x");
        var otherUrl = debugger.AddBreakpoint("other.js", 2);
        Assert.Equal([line, column, condition, throwing, otherUrl], debugger.Breakpoints);
        Assert.Throws<ArgumentOutOfRangeException>(() => debugger.AddBreakpoint("bp.js", 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => debugger.AddBreakpoint("bp.js", 1, column: 0));

        const string Script = """
            for (let i = 0; i < 2; i++) {
              let x = i; x++;
              x++; x++;
              x--;
              x--;
            }
            debugger;
            """;

        using var engine = new JsEngine(new JsEngineOptions { Debugger = debugger });
        var realm = engine.CreateRealm();
        realm.Execute(Script, "bp.js");
        Assert.Equal(["Breakpoint@2:3", "Breakpoint@2:14", "Breakpoint@3:8", "Breakpoint@2:3", "Breakpoint@2:14", "Breakpoint@3:8", "Breakpoint@4:3", "DebuggerStatement@7:1"], pauses);
        Assert.Equal(4, line.HitCount);
        Assert.Equal(2, column.HitCount);
        Assert.Equal(1, condition.HitCount);
        Assert.Equal(0, throwing.HitCount);

        // Disabled, removed breakpoints and debugger statements
        pauses.Clear();
        line.IsEnabled = false;
        Assert.True(debugger.RemoveBreakpoint(column));
        Assert.False(debugger.RemoveBreakpoint(column));
        debugger.PauseOnDebuggerStatements = false;

        // A breakpoint on a debugger statement pauses even when the debugger statements are ignored
        var onDebuggerStatement = debugger.AddBreakpoint("bp.js", 7);
        realm.Execute(Script, "bp.js");
        Assert.Equal(["Breakpoint@4:3", "Breakpoint@7:1"], pauses);
        Assert.Equal(1, onDebuggerStatement.HitCount);

        pauses.Clear();
        debugger.ClearBreakpoints();
        Assert.Empty(debugger.Breakpoints);
        debugger.RequestPause();
        realm.Execute(Script, "bp.js");
        Assert.Equal(["PauseRequested@1:1"], pauses);
    }

    [Fact]
    public void Debugger_DebugCompilationDoesNotChangeTheResults()
    {
        const string Script = """
            'use strict';
            function sum() { let s = 0; for (let i = 0; i < arguments.length; i++) s += arguments[i]; return s; }
            function sloppy(a) { return new Function('a', 'arguments[0] = 2; return a;')(1); }
            class A { #x = 1; get x() { return this.#x; } static create() { return new this(); } }
            const fns = [];
            for (let i = 0; i < 3; i++) fns.push(() => i);
            const gen = (function* () { const v = yield 1; yield v * 2; })();
            gen.next();
            [sum(1, 2, 3), sloppy(), A.create().x, fns.map(f => f()).join(), gen.next(21).value, typeof eval('var e = 1; e')].join('|');
            """;

        using var plain = new JsEngine();
        using var debugged = new JsEngine(new JsEngineOptions { Debugger = new JsBreakpointDebugger(_ => JsStepAction.StepInto) });
        var expected = plain.CreateRealm().Execute(Script).ToString();
        Assert.Equal("6|2|1|0,1,2|42|number", expected);
        Assert.Equal(expected, debugged.CreateRealm().Execute(Script).ToString());
    }

    [Fact]
    public void Debugger_StatementEvents()
    {
        var events = new List<string>();
        using var engine = new JsEngine(new JsEngineOptions { Debugger = new DelegateDebugger(e => events.Add($"{e.Location.Line}:{e.Location.Column}:{e.CallDepth}:{e.FunctionName}")) });
        var realm = engine.CreateRealm();
        realm.Execute("function f(x) {\n  const y = x + 1;\n  return y;\n}\nlabel: for (let i = 0; i < 2; i++) { f(i); }\n;", "a.js");

        Assert.Equal(["5:8:1:", "5:38:1:", "2:3:2:f", "3:3:2:f", "5:38:1:", "2:3:2:f", "3:3:2:f"], events);

        // eval, new Function and the prepared scripts raise events too
        events.Clear();
        realm.Execute(JsPreparedScript.Parse("eval('1;'); new Function('return 2;')();", "p.js"));
        Assert.Equal(["1:1:1:", "1:1:2:", "1:13:1:", "3:1:2:anonymous"], events);
    }

    [Fact]
    public void Debugger_NoEventsWithoutDebuggerOrInCallbacks()
    {
        using (var engine = new JsEngine())
        {
            Assert.Equal(3, engine.CreateRealm().Execute("debugger; 1 + 2").AsNumber());
        }

        // The code of the callbacks raises no event and does not count in the limits of the script (7 callbacks x 50 iterations)
        var count = 0;
        var debugger = new DelegateDebugger(e =>
        {
            count++;
            Assert.Equal(50, e.Realm.Execute("var n = 0; for (let i = 0; i < 50; i++) n++; n").AsNumber());
        });

        using (var engine = new JsEngine(new JsEngineOptions { MaxStatements = 100, Debugger = debugger }))
        {
            Assert.Equal(6, engine.CreateRealm().Execute("var s = 0; for (let i = 0; i < 4; i++) { s += i; } s").AsNumber());
            Assert.Equal(7, count);
        }
    }

    [Fact]
    public void Debugger_PausedTimeIsNotCountedAndTerminationStopsTheScript()
    {
        using (var engine = new JsEngine(new JsEngineOptions { Timeout = TimeSpan.FromMilliseconds(100), Debugger = new DelegateDebugger(_ => Thread.Sleep(250)) }))
        {
            Assert.Equal(2, engine.CreateRealm().Execute("var x = 1;\nx + 1;").AsNumber());
        }

        using (var engine = new JsEngine(new JsEngineOptions { Debugger = new DelegateDebugger(e => { if (e.Location.Line == 2) throw new JsTerminationException(JsTerminationReason.Canceled, "Stopped by the debugger"); }) }))
        {
            var realm = engine.CreateRealm();
            var exception = Assert.Throws<JsTerminationException>(() => realm.Execute("globalThis.x = 1;\ntry { x = 2; } finally { x = 3; }"));
            Assert.Equal("Stopped by the debugger", exception.Message);
            Assert.Equal(1, realm.Execute("x").AsNumber());
        }
    }

    // Each iteration of the loops raises an event: the events do not postpone the checks of the limits
    [Theory]
    [InlineData("{ let s = 0; while (true) { s++ } }")]
    [InlineData("function f() { let s = 0; s++; } while (true) { f(); }")]
    public void Debugger_DoesNotPreventTheLimitsFromStoppingTheScript(string code)
    {
        // The debugger bounds the test when a limit does not stop the script
        static JsDebugger CreateDebugger()
        {
            var stopwatch = Stopwatch.StartNew();
            return new DelegateDebugger(_ =>
            {
                if (stopwatch.Elapsed > TimeSpan.FromMinutes(1))
                    throw new InvalidOperationException("The limits did not stop the script");
            });
        }

        using (var engine = new JsEngine(new JsEngineOptions { Timeout = TimeSpan.FromMilliseconds(50), Debugger = CreateDebugger() }))
        {
            var exception = Assert.Throws<JsTerminationException>(() => engine.CreateRealm().Execute(code));
            Assert.Equal(JsTerminationReason.Timeout, exception.Reason);
        }

        using (var engine = new JsEngine(new JsEngineOptions { Debugger = CreateDebugger() }))
        {
            var realm = engine.CreateRealm();
            var exception = Assert.Throws<JsTerminationException>(() =>
            {
                using var scope = engine.EnterExecutionScope(new JsExecutionLimits { Timeout = TimeSpan.FromMilliseconds(50) });
                realm.Execute(code);
            });
            Assert.Equal(JsTerminationReason.Timeout, exception.Reason);

            exception = Assert.Throws<JsTerminationException>(() =>
            {
                using var cancellation = new CancellationTokenSource(TimeSpan.FromMilliseconds(50));
                using var scope = engine.EnterExecutionScope(new JsExecutionLimits { CancellationToken = cancellation.Token });
                realm.Execute(code);
            });
            Assert.Equal(JsTerminationReason.Canceled, exception.Reason);
        }
    }

    [Fact]
    public void Debugger_CancellationDuringACallbackKeepsTheDebugger()
    {
        var count = 0;
        using var cancellation = new CancellationTokenSource();
        using var engine = new JsEngine(new JsEngineOptions { CancellationToken = cancellation.Token, Debugger = new DelegateDebugger(_ => count++) });
        var realm = engine.CreateRealm();
        DefineCancel(realm, cancellation);
        var exception = Assert.Throws<JsTerminationException>(() => realm.Execute("1; cancel(); 2; 3;"));
        Assert.Equal(JsTerminationReason.Canceled, exception.Reason);
        Assert.Equal(2, count);

        // The debugger is still called once a new token replaces the canceled one
        engine.Options.CancellationToken = CancellationToken.None;
        Assert.Equal(5, realm.Execute("4; 5").AsNumber());
        Assert.Equal(4, count);
    }

    [Fact]
    public void Debugger_TerminationOfTheCodeOfACallback()
    {
        // The code run by the callback exceeds its limit, and the callback handles it: the script continues
        var reasons = new List<JsTerminationReason>();
        var debugger = new DelegateDebugger(e => reasons.Add(Assert.Throws<JsTerminationException>(() => e.Realm.Execute("while (true) { }")).Reason));
        using (var engine = new JsEngine(new JsEngineOptions { MaxStatements = 100, Debugger = debugger }))
        {
            Assert.Equal(10, engine.CreateRealm().Execute("let s = 0; for (let i = 0; i < 10; i++) s++; s").AsNumber());
            Assert.HasCount(13, reasons);
            Assert.True(reasons.TrueForAll(reason => reason == JsTerminationReason.StatementLimit));
        }

        // The debugger stops the script: a host function that catches the termination cannot let the script continue
        using (var engine = new JsEngine(new JsEngineOptions { Debugger = new DelegateDebugger(e => { if (e.Location.Line == 2) throw new JsTerminationException(JsTerminationReason.Canceled, "Stopped by the debugger"); }) }))
        {
            var realm = engine.CreateRealm();
            using (engine.Enter())
            {
                realm.GlobalObject.SetProperty("tryCall", realm.CreateFunction("tryCall", 1, (_, arguments) =>
                {
                    try
                    {
                        return engine.Call(arguments[0], JsValue.Undefined);
                    }
                    catch (JsTerminationException)
                    {
                        return JsValue.Undefined;
                    }
                }));
            }

            var exception = Assert.Throws<JsTerminationException>(() => realm.Execute("var x = 0; tryCall(() => {\n1;\n}); x = 1;"));
            Assert.Equal("Stopped by the debugger", exception.Message);
            Assert.Equal(0, realm.Execute("x").AsNumber());
        }
    }

    [Fact]
    public void Debugger_AsyncAndGeneratorStatementsRaiseEventsWhenTheyRun()
    {
        var events = new List<string>();
        using var engine = new JsEngine(new JsEngineOptions { Debugger = new DelegateDebugger(e => events.Add($"{e.Location.Line}:{e.CallDepth}")) });
        var realm = engine.CreateRealm();
        realm.Execute("async function f() {\n  await 0;\n  globalThis.done = true;\n}\nf();\nfunction* g() {\n  yield 1;\n  yield 2;\n}\nvar it = g(); it.next();", "async.js");
        Assert.Equal(["5:1", "2:2", "10:1", "10:1", "7:2"], events);

        events.Clear();
        engine.RunJobs();
        Assert.Equal(["3:1"], events);

        events.Clear();
        realm.Execute("it.next();", "next.js");
        Assert.Equal(["1:1", "8:2"], events);
    }

    [Fact]
    public void Documentation_SourceMaps()
    {
        #region JavaScriptEngine_SourceMaps
        // A bundle generated from src/check.ts and src/run.ts, and its source map
        var bundle = """
            function check(order) {
              if (!order.id) throw new RangeError('The order has no id');
            }
            function run() { check({}); }
            run();
            """;
        var sourceMap = JsSourceMap.Parse("""
            {
              "version": 3,
              "file": "bundle.js",
              "sourceRoot": "src",
              "sources": ["check.ts", "run.ts"],
              "mappings": "AAAA;AAGA,EAAE;AAEF;ACIA,iBACE;AAEF"
            }
            """, "dist/bundle.js.map");

        var mapper = new JsSourceMapper();
        mapper.Add("bundle.js", sourceMap);

        using var engine = new JsEngine();
        var realm = engine.CreateRealm();
        var exception = Assert.Throws<JsException>(() => realm.Execute(bundle, "bundle.js"));

        // The positions in the original sources
        Assert.Equal(new JsSourceLocation("bundle.js", 2, 18), exception.Location);
        Assert.Equal(new JsSourceLocation("dist/src/check.ts", 4, 3), mapper.MapLocation(exception.Location));
        using (engine.Enter())
        {
            var stack = exception.Value.AsObject().GetErrorStack();
            Assert.Equal("RangeError: The order has no id\n    at check (dist/src/check.ts:4:3)\n    at run (dist/src/run.ts:11:3)\n    at dist/src/run.ts:13:1", mapper.MapStackTrace(stack!));
        }
        #endregion
    }

    [Fact]
    public void SourceMaps_UnmappedPositionsAreNotChanged()
    {
        var calls = new List<string>();
        var mapper = new JsSourceMapper(url =>
        {
            calls.Add(url);
            return url == "bundle.js" ? JsSourceMap.Parse("""{"version":3,"sources":["a.js"],"mappings":"AAAA;;A;CAAC"}""") : null;
        });

        // No source map for the URL, no URL, a line without mapping, a segment without source, a line after the mappings
        Assert.Equal(new JsSourceLocation("other.js", 1, 1), mapper.MapLocation(new JsSourceLocation("other.js", 1, 1)));
        Assert.Equal(new JsSourceLocation(null, 1, 1), mapper.MapLocation(new JsSourceLocation(null, 1, 1)));
        Assert.Null(mapper.MapLocation(null));
        Assert.Equal(new JsSourceLocation("bundle.js", 2, 5), mapper.MapLocation(new JsSourceLocation("bundle.js", 2, 5)));
        Assert.Equal(new JsSourceLocation("bundle.js", 3, 5), mapper.MapLocation(new JsSourceLocation("bundle.js", 3, 5)));
        Assert.Equal(new JsSourceLocation("bundle.js", 9, 1), mapper.MapLocation(new JsSourceLocation("bundle.js", 9, 1)));

        // Before the first segment of a line, and after it
        Assert.Equal(new JsSourceLocation("bundle.js", 4, 1), mapper.MapLocation(new JsSourceLocation("bundle.js", 4, 1)));
        Assert.Equal(new JsSourceLocation("a.js", 1, 2), mapper.MapLocation(new JsSourceLocation("bundle.js", 4, 7)));
        Assert.Equal(new JsSourceLocation("a.js", 1, 1), mapper.MapLocation(new JsSourceLocation("bundle.js", 1, 40)));

        // The resolver is called once per URL; the other lines of a stack trace are kept
        Assert.Equal("Error: x\n    at f (a.js:1:1)\n    at other.js:3:4\n    at <anonymous>:1:1\nnot a frame", mapper.MapStackTrace("Error: x\n    at f (bundle.js:1:3)\n    at other.js:3:4\n    at <anonymous>:1:1\nnot a frame"));
        Assert.Equal(["other.js", "bundle.js", "<anonymous>"], calls);
    }

    [Fact]
    public void SourceMaps_TheUrlsOfTheScriptsAreNotKeptForever()
    {
        var calls = new List<string>();
        var mapper = new JsSourceMapper(url =>
        {
            calls.Add(url);
            return null;
        });
        mapper.Add("added.js", JsSourceMap.Parse("""{"version":3,"sources":["a.js"],"mappings":"AAAA"}"""));

        // A script chooses the URL of the code of eval: the resolver receives it as is
        using var engine = new JsEngine();
        var realm = engine.CreateRealm();
        var exception = Assert.Throws<JsException>(() => realm.Execute("eval('throw new Error(1)//# sourceURL=../../../etc/passwd')"));
        mapper.MapLocation(exception.Location);
        Assert.Equal(["../../../etc/passwd"], calls);

        // The results are kept for a bounded number of URLs: the first one is resolved again
        for (var i = 0; i < 10_000; i++)
        {
            mapper.MapLocation(new JsSourceLocation("script" + i.ToString(CultureInfo.InvariantCulture), 1, 1));
        }

        calls.Clear();
        mapper.MapLocation(new JsSourceLocation("script9999", 1, 1));
        Assert.Empty(calls);
        mapper.MapLocation(new JsSourceLocation("script0", 1, 1));
        Assert.Equal(["script0"], calls);

        // The result of a URL of an unreasonable length is not kept
        calls.Clear();
        var longUrl = new string('a', 100_000);
        mapper.MapLocation(new JsSourceLocation(longUrl, 1, 1));
        mapper.MapLocation(new JsSourceLocation(longUrl, 1, 1));
        Assert.Equal([longUrl, longUrl], calls);

        // The source maps given to Add are always kept
        Assert.Equal(new JsSourceLocation("a.js", 1, 1), mapper.MapLocation(new JsSourceLocation("added.js", 1, 1)));
    }

    [Fact]
    public void SourceMaps_SectionsAndSourceUrls()
    {
        var sourceMap = JsSourceMap.Parse("""
            {
              "version": 3,
              "sections": [
                { "offset": { "line": 0, "column": 0 }, "map": { "version": 3, "sources": ["../lib/a.js"], "mappings": "AAAA" } },
                { "offset": { "line": 1, "column": 10 }, "map": { "version": 3, "sourceRoot": "https://cdn.example.com/src/", "sources": ["b.js"], "mappings": "AACA" } }
              ]
            }
            """, "https://example.com/dist/app.js.map");

        Assert.Equal(["https://example.com/lib/a.js", "https://cdn.example.com/src/b.js"], sourceMap.Sources);
        Assert.True(sourceMap.TryGetOriginalLocation(1, 5, out var location));
        Assert.Equal(new JsSourceLocation("https://example.com/lib/a.js", 1, 1), location);
        Assert.False(sourceMap.TryGetOriginalLocation(2, 5, out _));
        Assert.True(sourceMap.TryGetOriginalLocation(2, 11, out location));
        Assert.Equal(new JsSourceLocation("https://cdn.example.com/src/b.js", 2, 1), location);
        Assert.False(sourceMap.TryGetOriginalLocation(3, 1, out _));
        Assert.Equal(["webpack:///src/c.ts"], JsSourceMap.Parse("""{"version":3,"sourceRoot":"ignored","sources":["webpack:///src/c.ts"],"mappings":""}""", "dist/c.js.map").Sources);
    }

    [Theory]
    [InlineData("""{"version":3,"sources":[null,"a.js"],"mappings":"AAAA,ICAA"}""", null, "a.js")]
    [InlineData("""{"version":3,"sources":[null,"a.js"],"mappings":"AAAA,ICAA"}""", "https://example.com/dist/app.js.map", "https://example.com/dist/a.js")]
    [InlineData("""{"version":3,"sourceRoot":"src","sources":[null,"a.js"],"mappings":"AAAA,ICAA"}""", null, "src/a.js")]
    [InlineData("""{"version":3,"sourceRoot":"src","sources":[null,"a.js"],"mappings":"AAAA,ICAA"}""", "dist/app.js.map", "dist/src/a.js")]
    [InlineData("""{"version":3,"sourceRoot":"src","sources":[1,"a.js"],"mappings":"AAAA,ICAA"}""", "dist/app.js.map", "dist/src/a.js")]
    [InlineData("""{"version":3,"sections":[{"offset":{"line":0,"column":0},"map":{"version":3,"sources":[null,"a.js"],"mappings":"AAAA,ICAA"}}]}""", "https://example.com/dist/app.js.map", "https://example.com/dist/a.js")]
    public void SourceMaps_NullSourceIsNotMapped(string json, string? url, string otherSource)
    {
        var sourceMap = JsSourceMap.Parse(json, url);

        // One entry per source: the null source is an empty string
        Assert.Equal(["", otherSource], sourceMap.Sources);
        Assert.False(sourceMap.TryGetOriginalLocation(1, 1, out var location));
        Assert.Equal(default, location);
        Assert.True(sourceMap.TryGetOriginalLocation(1, 5, out location));
        Assert.Equal(otherSource, location.Url);

        var mapper = new JsSourceMapper();
        mapper.Add("bundle.js", sourceMap);
        Assert.Equal("Error: x\n    at f (bundle.js:1:2)\n    at bundle.js:1:1", mapper.MapStackTrace("Error: x\n    at f (bundle.js:1:2)\n    at bundle.js:1:1"));
    }

    [Fact]
    public void SourceMaps_EmptySourceIsResolved()
    {
        var sourceMap = JsSourceMap.Parse("""{"version":3,"sources":[""],"mappings":"AAAA"}""", "https://example.com/dist/app.js.map");

        Assert.Equal(["https://example.com/dist/app.js.map"], sourceMap.Sources);
        Assert.True(sourceMap.TryGetOriginalLocation(1, 1, out var location));
        Assert.Equal(new JsSourceLocation("https://example.com/dist/app.js.map", 1, 1), location);
    }

    [Fact]
    public void SourceMaps_StackTraceWithCrLf()
    {
        var mapper = new JsSourceMapper();
        mapper.Add("bundle.js", JsSourceMap.Parse("""{"version":3,"sources":["src.js"],"mappings":"AAAA"}"""));

        // The line endings are kept: after a frame, after a line that is not a frame, after a frame that is not mapped, and at the end
        Assert.Equal(
            "Error\r\n    at check (src.js:1:1)\r\n    at src.js:1:1\r\n    at other.js:1:1\r\n    at run (src.js:1:1)\n    at src.js:1:1\r\n",
            mapper.MapStackTrace("Error\r\n    at check (bundle.js:1:1)\r\n    at bundle.js:1:1\r\n    at other.js:1:1\r\n    at run (bundle.js:1:1)\n    at bundle.js:1:1\r\n"));
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("[]")]
    [InlineData("""{"version":2,"sources":[],"mappings":""}""")]
    [InlineData("""{"version":3,"mappings":""}""")]
    [InlineData("""{"version":3,"sources":["a.js"],"mappings":"AA"}""")]
    [InlineData("""{"version":3,"sources":["a.js"],"mappings":"AA!A"}""")]
    [InlineData("""{"version":3,"sources":["a.js"],"mappings":"ACAA"}""")]
    [InlineData("""{"version":3,"sources":["a.js"],"mappings":"g"}""")]
    [InlineData("""{"version":3,"sources":["a.js"],"mappings":"AA+/////DA"}""")]
    [InlineData("""{"version":3,"sources":["a.js"],"mappings":"AAA+/////D"}""")]
    [InlineData("""{"version":3,"sections":[{"offset":{"line":1,"column":0},"map":{"version":3,"sources":[],"mappings":""}},{"offset":{"line":0,"column":0},"map":{"version":3,"sources":[],"mappings":""}}]}""")]
    public void SourceMaps_InvalidMaps(string json)
    {
        Assert.Throws<FormatException>(() => JsSourceMap.Parse(json));
        Assert.False(JsSourceMap.TryParse(json, url: null, out var sourceMap));
        Assert.Null(sourceMap);
    }

    [Theory]
    [InlineData(1024, false)]
    [InlineData(1023, true)]
    public void SourceMaps_TotalLengthOfTheSources(int rootLength, bool isValid)
    {
        // 16,384 sources, each one with its root and the separator: 16 Mi characters at most, in a map or in all its sections
        var root = new string('r', rootLength - 1);
        var map = $$"""{"version":3,"sourceRoot":"{{root}}","sources":[{{string.Join(',', Enumerable.Repeat("\"a\"", 8192))}}],"mappings":""}""";
        var json = $$"""{"version":3,"sections":[{"offset":{"line":0,"column":0},"map":{{map}}},{"offset":{"line":1,"column":0},"map":{{map}}}]}""";

        Assert.Equal(isValid, JsSourceMap.TryParse(json, url: null, out var sourceMap));
        if (isValid)
        {
            Assert.Equal([root + "/a"], sourceMap!.Sources);
        }
    }

    [Fact]
    public void SourceMaps_UnpairedSurrogateIsNotValid()
    {
        const string Json = "{\"version\":3,\"sources\":[\"\uD800\"],\"mappings\":\"\"}";

        Assert.Throws<FormatException>(() => JsSourceMap.Parse(Json));
        Assert.False(JsSourceMap.TryParse(Json, url: null, out _));
    }

    [Fact]
    public void SourceMaps_PositionsThatAreNotOneBasedAreNotMapped()
    {
        var sourceMap = JsSourceMap.Parse("""{"version":3,"sources":["a.js"],"mappings":"AAAA"}""");

        Assert.True(sourceMap.TryGetOriginalLocation(1, 1, out _));
        Assert.False(sourceMap.TryGetOriginalLocation(1, 0, out _));
        Assert.False(sourceMap.TryGetOriginalLocation(1, int.MinValue, out _));
        Assert.False(sourceMap.TryGetOriginalLocation(int.MinValue, 1, out _));
    }

    [Fact]
    public void SourceMaps_ResolverExceptionsPropagate()
    {
        var calls = 0;
        var mapper = new JsSourceMapper(_ =>
        {
            calls++;
            throw new IOException("Cannot read the source map");
        });

        Assert.Throws<IOException>(() => mapper.MapLocation(new JsSourceLocation("a.js", 1, 1)));
        Assert.Throws<IOException>(() => mapper.MapStackTrace("Error\n    at a.js:1:1"));
        Assert.Equal(2, calls);
    }

    [Theory]
    [InlineData(false, "TypeError: Cannot load the module './dep.js'")]
    [InlineData(true, "TypeError: Cannot load the module './dep.js': Could not find file 'dep.js'")]
    public void ModuleLoader_ExceptionFailsStaticImport(bool exposeExceptionDetails, string expected)
    {
        using var engine = new JsEngine(new JsEngineOptions
        {
            ModuleLoader = new DelegateModuleLoader(request => throw new FileNotFoundException("Could not find file 'dep.js'")),
            ExposeExceptionDetails = exposeExceptionDetails,
        });
        var realm = engine.CreateRealm();
        var module = realm.ParseModule("import './dep.js';", "main.js");

        var loading = module.LoadRequestedModules().AsObject();
        engine.RunJobs();

        Assert.True(loading.TryGetPromiseState(out var state, out var reason, out _));
        Assert.Equal(JsPromiseState.Rejected, state);
        Assert.Equal(expected, engine.ToString(reason));
        Assert.Equal(JsModuleStatus.New, module.Status);
    }

    [Fact]
    public void ModuleLoader_ExceptionRejectsDynamicImport()
    {
        var calls = 0;
        using var engine = new JsEngine(new JsEngineOptions
        {
            ModuleLoader = new DelegateModuleLoader(request =>
            {
                calls++;
                if (request.Specifier == "syntax.js")
                    throw new JsException(request.Realm.CreateError(JsErrorType.SyntaxError, "Unexpected token"));

                throw new IOException("Disk error");
            }),
            ExposeExceptionDetails = true,
        });
        var realm = engine.CreateRealm();

        realm.Execute("globalThis.r = []; for (const s of ['io.js', 'syntax.js', 'io.js']) import(s).then(() => r.push('loaded'), e => r.push(`${e}`));");
        engine.RunJobs();

        Assert.Equal(3, calls);
        Assert.Equal("TypeError: Cannot load the module 'io.js': Disk error|SyntaxError: Unexpected token|TypeError: Cannot load the module 'io.js': Disk error", realm.Execute("r.join('|')").AsString());
    }

    [Fact]
    public void ModuleLoader_TerminationAndExceptionsAfterCompletionPropagate()
    {
        using (var engine = new JsEngine(new JsEngineOptions { ModuleLoader = new DelegateModuleLoader(request => throw new JsTerminationException(JsTerminationReason.Canceled, "Canceled")) }))
        {
            var realm = engine.CreateRealm();
            Assert.Throws<JsTerminationException>(() => realm.ParseModule("import './dep.js';").LoadRequestedModules());
            Assert.Throws<JsTerminationException>(() => realm.Execute("import('./dep.js')"));
        }

        using (var engine = new JsEngine(new JsEngineOptions
        {
            ModuleLoader = new DelegateModuleLoader(request =>
            {
                request.Complete(request.Realm.ParseModule("export default 1;", request.Specifier));
                throw new InvalidOperationException("After completion");
            }),
        }))
        {
            var realm = engine.CreateRealm();
            var module = realm.ParseModule("import './dep.js';");
            Assert.Throws<InvalidOperationException>(() => module.LoadRequestedModules());
        }
    }

    [Fact]
    public async Task ModuleLoader_CompletionFromAnotherThreadRunsOnTheEngineThread()
    {
        var requests = new List<JsModuleLoadRequest>();
        using var engine = new JsEngine(new JsEngineOptions { ModuleLoader = new DelegateModuleLoader(requests.Add) });
        var realm = engine.CreateRealm();
        var a = realm.ParseModule("export default 'a';", "a.js");
        var b = realm.ParseModule("export default 'b';", "b.js");
        using (engine.Enter())
        {
            // The engine is busy (a script runs) while another thread completes the requests
            realm.GlobalObject.SetProperty("completeFromThreadPool", realm.CreateFunction("completeFromThreadPool", 0, (_, _) =>
            {
                Task.Run(() =>
                {
                    requests[1].Complete(b);
                    requests[0].Complete(a);
                    Assert.Throws<InvalidOperationException>(() => requests[0].Fail("Too late"));
                }).GetAwaiter().GetResult();
                return JsValue.Undefined;
            }));
        }

        realm.Execute("globalThis.r = []; import('a.js').then(ns => r.push(ns.default)); import('b.js').then(ns => r.push(ns.default)); completeFromThreadPool(); r.push('sync');");
        Assert.Equal("sync", realm.Execute("r.join()").AsString());

        // The completions are processed by RunJobs, in the order they were made
        engine.RunJobs();
        Assert.Equal("sync,b,a", realm.Execute("r.join()").AsString());

        // A request completed concurrently by several threads is completed once
        realm.Execute("import('c.js').then(ns => r.push(ns.default), e => r.push(e.message));");
        var c = realm.ParseModule("export default 'c';", "c.js");
        var request = requests[2];
        var successes = 0;
        await Task.WhenAll(Enumerable.Range(0, 8).Select(i => Task.Run(() =>
        {
            try
            {
                if (i % 2 == 0)
                {
                    request.Complete(c);
                }
                else
                {
                    request.Fail("Failed " + i.ToString(CultureInfo.InvariantCulture));
                }

                Interlocked.Increment(ref successes);
            }
            catch (InvalidOperationException)
            {
            }
        })));

        Assert.Equal(1, successes);
        engine.RunJobs();
        Assert.Equal(4, realm.Execute("r.length").AsNumber());
    }

    [Fact]
    public void Module_TerminationDuringEvaluationFailsTheModule()
    {
        using var engine = new JsEngine(new JsEngineOptions { MaxStatements = 10_000 });
        var realm = engine.CreateRealm();
        var module = realm.ParseModule("globalThis.started = true; while (true) {}", "loop.js");
        module.LoadRequestedModules();
        module.Link();

        Assert.Throws<JsTerminationException>(() => module.Evaluate());
        Assert.Equal(JsModuleStatus.Evaluated, module.Status);
        Assert.True(module.HasEvaluationError);
        Assert.Equal("Error: The execution was terminated: The script exceeded its statement limit", engine.ToString(module.EvaluationError));

        // The next evaluation does not run the module again: its promise is rejected
        var evaluation = module.Evaluate().AsObject();
        Assert.True(evaluation.TryGetPromiseState(out var state, out var reason, out _));
        Assert.Equal(JsPromiseState.Rejected, state);
        Assert.True(JsEngine.SameValue(module.EvaluationError, reason));
        Assert.True(realm.Execute("started").AsBoolean());
    }

    // The quadratic algorithms allocated hundreds of megabytes for these sources
    [Theory]
    [InlineData("jumps through finally")]
    [InlineData("jumps through using")]
    [InlineData("private names")]
    [InlineData("imports")]
    [InlineData("import and export")]
    public void Compilation_AllocatedMemoryIsLinear(string name)
    {
        static string Repeat(int count, Func<int, string> getText) => string.Concat(Enumerable.Range(0, count).Select(getText));
        var code = name switch
        {
            "jumps through finally" => "a: {" + Repeat(200, _ => "try {") + Repeat(10_000, _ => "break a;") + Repeat(200, _ => "} finally { }") + "}",
            "jumps through using" => "a: {" + Repeat(200, i => "{ using r" + i + " = null;") + Repeat(10_000, _ => "break a;") + Repeat(200, _ => "}") + "}",
            "private names" => "class A { #x; m() {" + Repeat(400, _ => "class A { m() {") + Repeat(50_000, _ => "this.#x;") + Repeat(400, _ => "} }") + "} }",
            "imports" => "import {" + Repeat(20_000, i => "a" + i + ",") + "} from 'lib';",
            "import and export" => "import {" + Repeat(20_000, i => "a" + i + ",") + "} from 'lib'; export {" + Repeat(20_000, i => "a" + i + ",") + "};",
            _ => throw new ArgumentOutOfRangeException(nameof(name)),
        };

        using var engine = new JsEngine();
        var realm = engine.CreateRealm();
        var allocatedBefore = GC.GetAllocatedBytesForCurrentThread();
        if (name.StartsWith("import", StringComparison.Ordinal))
        {
            _ = realm.ParseModule(code, "main");
        }
        else
        {
            realm.Execute(code);
        }

        var allocated = GC.GetAllocatedBytesForCurrentThread() - allocatedBefore;
        Assert.True(allocated < 100_000_000, "allocated: " + allocated.ToString(CultureInfo.InvariantCulture));
    }

    [Fact]
    public void Compilation_ManyParameters()
    {
        // A search of each parameter in the list of the parameters would take minutes
        using var engine = new JsEngine(new JsEngineOptions { Timeout = TimeSpan.FromMinutes(1) });
        var realm = engine.CreateRealm();
        var result = realm.Execute("Function(Array.from({ length: 400_000 }, (_, i) => 'a' + i).join(), 'return a399999 + arguments.length')()");
        Assert.True(double.IsNaN(result.AsNumber()));
    }

    [Fact]
    public void Compilation_ResolutionOfTheNamesChecksTheLimits()
    {
        // The source has fewer nodes than the period of the checks, but each name is searched in all the scopes
        var code = string.Concat(Enumerable.Range(0, 200).Select(i => "{ let a" + i + ";")) + string.Concat(Enumerable.Repeat("x;", 500)) + new string('}', 200);
        using var cancellation = new CancellationTokenSource();
        using var engine = new JsEngine(new JsEngineOptions { CancellationToken = cancellation.Token });
        var realm = engine.CreateRealm();
        var isCanceled = false;
        using (engine.Enter())
        {
            realm.GlobalObject.SetProperty("analyze", realm.CreateFunction("analyze", 0, (_, _) =>
            {
                var program = JsParser.ParseScript(new SourceText(code), ParserOptions.Script);
                cancellation.Cancel();
                try
                {
                    ScopeAnalyzer.Analyze(program, ProgramKind.Script, isStrict: false, isDebuggable: false);
                }
                catch (JsTerminationException)
                {
                    isCanceled = true;
                }

                return JsValue.Undefined;
            }));
        }

        Assert.Throws<JsTerminationException>(() => realm.Execute("analyze()"));
        Assert.True(isCanceled);
    }

    // Each module of the chain imports the next one: a recursive algorithm needs much more than the stack of the thread. The
    // process terminates when one of them overflows the stack
    [Theory]
    [InlineData("import 'm{0}'; globalThis.count++;", "globalThis.count++;", true, "10001")]
    [InlineData("import 'm{0}'; globalThis.count++;", "globalThis.count++;", false, "10001")]
    [InlineData("import 'm{0}'; globalThis.count++;", "import 'm0'; globalThis.count++;", false, "10001")]
    [InlineData("import 'm{0}'; globalThis.count++;", "await 0; globalThis.count++;", false, "10001")]
    [InlineData("import 'm{0}'; globalThis.count++;", "await 0; throw new Error('failed');", false, "Error: failed")]
    [InlineData("import 'm{0}'; globalThis.count++;", "throw new Error('failed');", false, "Error: failed")]
    [InlineData("export * from 'm{0}';", "export let x = 1; globalThis.count = 'x';", false, "x")]
    [InlineData("export {{ x }} from 'm{0}';", "export let x = 1; globalThis.count = 'x';", false, "x")]
    [InlineData("export {{ x }} from 'm{0}';", "export let y = 1;", false, "SyntaxError: The requested module 'm9999' does not provide an export named 'x'")]
    [InlineData("export defer {{ x }} from 'm{0}';", "export let x = 1; globalThis.count = 'x';", false, "x")]
    public void Module_LongChainDoesNotOverflowTheStack(string source, string lastSource, bool completesDuringCall, string expected)
    {
        const int Length = 10_000;
        var result = RunWithSmallStack(() =>
        {
            using var engine = new JsEngine(new JsEngineOptions
            {
                ModuleLoader = new GeneratedModuleLoader(name =>
                {
                    var index = int.Parse(name.AsSpan(1), CultureInfo.InvariantCulture);
                    return index < Length ? string.Format(CultureInfo.InvariantCulture, source, index + 1) : lastSource;
                }, completesDuringCall),
            });

            var realm = engine.CreateRealm();
            realm.Execute("""
                var count = 0;
                import('m0').then(ns => { if (Object.keys(ns).length > 0 && ns.x !== 1) count = 'ns.x is ' + ns.x; }, e => { count = String(e); });
                """);
            engine.RunJobs();
            return realm.Execute("String(count)").AsString();
        });

        Assert.Equal(expected, result);
    }

    [Theory]
    [InlineData("import 'm{0}';", true)]
    [InlineData("import 'm{0}';", false)]
    [InlineData("import defer * as ns from 'm{0}'; export {{ ns }};", false)]
    [InlineData("export * from 'm{0}';", false)]
    public void Module_DeferredLongChainDoesNotOverflowTheStack(string source, bool completesDuringCall)
    {
        const int Length = 10_000;
        var result = RunWithSmallStack(() =>
        {
            using var engine = new JsEngine(new JsEngineOptions
            {
                ModuleLoader = new GeneratedModuleLoader(name =>
                {
                    var index = int.Parse(name.AsSpan(1), CultureInfo.InvariantCulture);
                    return index < Length ? string.Format(CultureInfo.InvariantCulture, source, index + 1) + "globalThis.count++; export let own = " + name[1..] : "globalThis.count++;";
                }, completesDuringCall),
            });

            var realm = engine.CreateRealm();
            realm.Execute("var count = 0; var ns; import.defer('m0').then(value => { ns = value; }, e => { count = String(e); });");
            engine.RunJobs();
            return realm.Execute("count + ',' + ns.own + ',' + count").AsString();
        });

        Assert.Equal(source.Contains("defer", StringComparison.Ordinal) ? "0,0,1" : "0,0,10001", result);
    }

    [Fact]
    public void Module_NestedEvaluationOfDeferredModulesThrowsRangeError()
    {
        // The body of each module evaluates the next one: the evaluations nest, as function calls do
        var result = RunWithSmallStack(() =>
        {
            using var engine = new JsEngine(new JsEngineOptions
            {
                ModuleLoader = new GeneratedModuleLoader(name => "import defer * as ns from 'm" + (int.Parse(name.AsSpan(1), CultureInfo.InvariantCulture) + 1) + "'; globalThis.count++; export let x = ns.x;", completesDuringCall: false, maxCount: 5_000),
            });

            var realm = engine.CreateRealm();
            realm.Execute("var count = 0; var result; import('m0').then(value => { result = 'fulfilled'; }, e => { result = String(e); });");
            engine.RunJobs();
            Assert.InRange(realm.Execute("count").AsNumber(), 10, 4_999);

            // The engine can still run code, and the error of the module is kept
            realm.Execute("import('m0').catch(e => { result += ', ' + e.name; });");
            engine.RunJobs();
            return realm.Execute("result").AsString();
        });

        Assert.Equal("RangeError: Maximum call stack size exceeded, RangeError", result);
    }

    // The same access reads the namespaces: its inline cache must not give the value of another module, nor of a binding that
    // is not initialized
    [Theory]
    [InlineData("import * as ns from 'live'; for (let i = 0; i < 5; i++) { log(read(ns)); ns.increment(); }", "0,1,2,3,4")]
    [InlineData("import * as a from 'live'; import * as b from 'other'; for (let i = 0; i < 4; i++) { log(read(a), read(b)); a.increment(); }", "0,other,1,other,2,other,3,other")]
    [InlineData("import * as a from 'live'; import * as b from 'other'; import * as c from 'star'; import data, * as d from 'data'; for (let i = 0; i < 40; i++) { if (read(a) !== 0 || read(b) !== 'other' || read(c) !== 'other' || read(d) !== undefined || read({ x: i }) !== i || read(data) !== 1) throw i; } log('ok');", "ok")]
    [InlineData("import * as ns from 'cycle'; log(read(ns), ns.early);", "ReferenceError,ReferenceError,done,done,early")]
    [InlineData("import * as ns from 'nested'; for (let i = 0; i < 4; i++) { log(read(ns.inner), ns.inner === ns.inner); ns.inner.increment(); }", "0,true,1,true,2,true,3,true")]
    [InlineData("import * as ns from 'late'; for (let i = 0; i < 3; i++) { log(read(ns)); if (i === 0) ns.set(1); if (i === 1) ns.set(undefined); }", "undefined,1,undefined")]
    [InlineData("import defer * as ns from 'effect'; log('before'); for (let i = 0; i < 3; i++) log(read(ns));", "before,evaluated,1,1,1")]
    [InlineData("import defer * as ns from 'failure'; for (let i = 0; i < 3; i++) log(read(ns));", "evaluated,Error,Error,Error")]
    [InlineData("import * as ns from 'live'; ns.missing; for (let i = 0; i < 3; i++) log(ns.missing, ns.toString, Object.isFrozen(ns)); try { ns.x = 1; } catch (e) { log(e.name, read(ns)); }", "undefined,undefined,false,undefined,undefined,false,undefined,undefined,false,TypeError,0")]
    public void ModuleNamespace_ReadsAreLiveInTheCachedAccesses(string code, string expected)
    {
        var files = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["live"] = "export let x = 0; export function increment() { x++; }",
            ["other"] = "export let x = 'other';",
            ["star"] = "export * from 'other';",
            ["cycle"] = "import * as self from 'cycle'; import 'cycle2'; log(read(self)); export const x = 'done'; log(read(self)); export const early = 'early';",
            ["cycle2"] = "import * as ns from 'cycle'; log(read(ns));",
            ["nested"] = "export * as inner from 'live';",
            ["late"] = "export var x; export function set(value) { x = value; }",
            ["effect"] = "log('evaluated'); export let x = 1;",
            ["failure"] = "log('evaluated'); export let x = 1; throw new Error('failed');",
        };

        foreach (var options in (JsEngineOptions[])[new() { EnableCompilation = false }, new() { CompilationThreshold = 1 }])
        {
            var loader = new GeneratedModuleLoader(name => files[name], completesDuringCall: true);
            options.ModuleLoader = loader;
            using var engine = new JsEngine(options);
            var realm = engine.CreateRealm();
            realm.Execute("""
                var logs = [];
                function log(...values) { for (const value of values) logs.push(String(value)); }
                function read(ns) { try { return ns.x; } catch (e) { return e.name; } }
                """);
            loader.Modules.Add("data", realm.CreateJsonModule("{ \"x\": 1 }", "data"));
            var main = realm.ParseModule(code, "main");
            main.LoadRequestedModules();
            main.Link();
            main.Evaluate();
            engine.RunJobs();
            Assert.False(main.HasEvaluationError);
            Assert.Equal(expected, realm.Execute("logs.join()").AsString());
        }
    }

    [Theory]
    [InlineData(true, "main>a,a>a1,a1>shared,shared>main,a1>a2,a>a2,main>b,b>shared")]
    [InlineData(false, "main>a,main>b,a>a1,a>a2,b>shared,a1>shared,a1>a2,shared>main")]
    public void ModuleLoader_RequestsAreInTheOrderOfTheSpecification(bool completesDuringCall, string expected)
    {
        var files = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["main"] = "import 'a'; import 'b';",
            ["a"] = "import 'a1'; import 'a2';",
            ["a1"] = "import 'shared'; import 'a2';",
            ["a2"] = "",
            ["b"] = "import 'shared';",
            ["shared"] = "import 'main';",
        };

        var loader = new GeneratedModuleLoader(name => files[name], completesDuringCall);
        using var engine = new JsEngine(new JsEngineOptions { ModuleLoader = loader });
        var realm = engine.CreateRealm();
        var main = realm.ParseModule(files["main"], "main");
        loader.Modules.Add("main", main);
        main.LoadRequestedModules();
        engine.RunJobs();
        Assert.Equal(JsModuleStatus.Unlinked, main.Status);
        Assert.Equal(expected, string.Join(',', loader.Log));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Module_FailedLinkCanBeRetried(bool terminate)
    {
        // The initialization of an environment runs code (the function declarations): the limits can stop it
        var files = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["a"] = "import 'b'; export let x = 1;",
            ["b"] = "import 'main'; export * from 'lib'; export function f() { }",
            ["lib"] = string.Concat(Enumerable.Range(0, 200_000).Select(i => "export{y as y" + i + "};")) + "let y = 1;",
        };

        var loader = new GeneratedModuleLoader(name => files[name], completesDuringCall: false);
        using var engine = new JsEngine(new JsEngineOptions { ModuleLoader = loader });
        var realm = engine.CreateRealm();
        var main = realm.ParseModule("import { x } from 'a'; import * as ns from 'b';" + (terminate ? "" : "import { missing } from 'a';"), "main");
        loader.Modules.Add("main", main);
        main.LoadRequestedModules();
        engine.RunJobs();
        for (var i = 0; i < 2; i++)
        {
            if (terminate)
            {
                using (engine.EnterExecutionScope(new JsExecutionLimits { MemoryLimit = 1 }))
                {
                    Assert.Throws<JsTerminationException>(main.Link);
                }
            }
            else
            {
                Assert.StartsWith("SyntaxError", Assert.Throws<JsException>(main.Link).Message, StringComparison.Ordinal);
            }

            Assert.Equal(JsModuleStatus.Unlinked, main.Status);
        }

        if (terminate)
        {
            main.Link();
            Assert.Equal(JsModuleStatus.Linked, main.Status);
        }
    }

    [Fact]
    public void Module_TerminationDuringTopLevelAwaitFailsTheModuleAndItsImporters()
    {
        var files = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["main.js"] = "import './tla.js'; globalThis.mainRan = true;",
            ["tla.js"] = "await 0; while (true) {}",
        };

        using var engine = new JsEngine(new JsEngineOptions { MaxStatements = 10_000, ModuleLoader = new DictionaryModuleLoader(files) });
        var realm = engine.CreateRealm();
        var main = realm.ParseModule(files["main.js"], "main.js");
        main.LoadRequestedModules();
        engine.RunJobs();
        main.Link();
        var evaluation = main.Evaluate().AsObject();
        Assert.Equal(JsModuleStatus.EvaluatingAsync, main.Status);

        Assert.Throws<JsTerminationException>(engine.RunJobs);
        Assert.Equal(JsModuleStatus.Evaluated, main.Status);
        Assert.True(main.HasEvaluationError);
        Assert.True(evaluation.TryGetPromiseState(out var state, out var reason, out _));
        Assert.Equal(JsPromiseState.Rejected, state);
        Assert.Equal("Error: The execution was terminated: The script exceeded its statement limit", engine.ToString(reason));
        Assert.True(reason.AsObject().TryGetTerminationException(out var termination));
        Assert.Equal(JsTerminationReason.StatementLimit, termination.Reason);
        Assert.False(realm.Execute("new Error('The execution was terminated: The script exceeded its statement limit')").AsObject().TryGetTerminationException(out _));

        // A later import of the modules is rejected with the same error, and the engine can run code again
        realm.Execute("import('tla.js').catch(e => globalThis.importError = e.message);");
        engine.RunJobs();
        Assert.Equal("The execution was terminated: The script exceeded its statement limit", realm.Execute("importError").AsString());
        Assert.Equal("undefined", realm.Execute("typeof mainRan").AsString());
    }

    [Fact]
    public void Module_TopLevelAwaitInEndlessLoopIsBoundedByExecutionScope()
    {
        // Each iteration resumes the module in a new job, and each job is an entry with its own limits: only an execution
        // scope bounds the drain of the jobs (fuzz regression: the drain ran forever). The timeout is a safety net
        using var engine = new JsEngine(new JsEngineOptions { MaxStatements = 10_000 });
        var realm = engine.CreateRealm();
        var module = realm.ParseModule("[]\n0\ndo\n-await\n-`0`/`0`\n-[]\v\nwhile (1 )i\nn", "main.js");
        module.LoadRequestedModules();
        engine.RunJobs();
        module.Link();
        var evaluation = module.Evaluate().AsObject();
        Assert.Equal(JsModuleStatus.EvaluatingAsync, module.Status);

        var exception = Assert.Throws<JsTerminationException>(() =>
        {
            using var scope = engine.EnterExecutionScope(new JsExecutionLimits { Timeout = TimeSpan.FromSeconds(10) });
            engine.RunJobs();
        });
        Assert.Equal(JsTerminationReason.StatementLimit, exception.Reason);
        Assert.True(module.HasEvaluationError);
        Assert.True(evaluation.TryGetPromiseState(out var state, out _, out _));
        Assert.Equal(JsPromiseState.Rejected, state);
    }

    [Fact]
    public void HostException_ClosesTheGenerator()
    {
        using var engine = new JsEngine();
        var realm = engine.CreateRealm();
        using (engine.Enter())
        {
            realm.GlobalObject.SetProperty("boom", realm.CreateFunction("boom", 0, (_, _) => throw new InvalidOperationException("Boom")));
        }

        realm.Execute("function* g() { try { while (true) yield boom(); } finally { globalThis.cleaned = true; } } globalThis.it = g();");
        Assert.Throws<InvalidOperationException>(() => realm.Execute("it.next()"));

        // The generator is completed: it is not 'already running', and its finally block did not run
        Assert.Equal("true,undefined", realm.Execute("var result = it.next(); `${result.done},${result.value}`").AsString());
        Assert.Equal("undefined", realm.Execute("typeof cleaned").AsString());
        Assert.Equal("1,2", realm.Execute("function* h() { yield 1; yield 2; } [...h()].join()").AsString());
    }

    // The message of a .NET exception can contain a path or a secret: the scripts read it only when the host allows it
    [Theory]
    [InlineData(false, "The execution was stopped by a .NET exception")]
    [InlineData(true, "The execution was stopped by a .NET exception: System.InvalidOperationException: Boom")]
    public void HostException_RejectsTheAsyncFunctionAndTheAsyncGenerator(bool exposeExceptionDetails, string expected)
    {
        using var engine = new JsEngine(new JsEngineOptions { ExposeExceptionDetails = exposeExceptionDetails });
        var realm = engine.CreateRealm();
        using (engine.Enter())
        {
            realm.GlobalObject.SetProperty("boom", realm.CreateFunction("boom", 0, (_, _) => throw new InvalidOperationException("Boom")));
        }

        realm.Execute("""
            globalThis.r = [];
            async function f() { try { await 0; boom(); } finally { r.push('finally'); } }
            f().catch(e => r.push(e.message));
            """);

        // The exception of the continuation goes to the caller of RunJobs; the promise of the async function is rejected
        Assert.Equal("Boom", Assert.Throws<InvalidOperationException>(engine.RunJobs).Message);
        engine.RunJobs();
        Assert.Equal(expected, realm.Execute("r.join()").AsString());

        realm.Execute("""
            globalThis.r = [];
            async function* g() { yield 1; await 0; boom(); }
            globalThis.it = g();
            it.next().then(v => r.push(v.value));
            it.next().then(v => r.push('fulfilled'), e => r.push(e.message));
            it.next().then(v => r.push(v.done));
            """);
        Assert.Equal("Boom", Assert.Throws<InvalidOperationException>(engine.RunJobs).Message);
        engine.RunJobs();
        Assert.Equal("1," + expected + ",true", realm.Execute("r.join()").AsString());
    }

    [Theory]
    [InlineData(false, "Error: The execution was stopped by a .NET exception")]
    [InlineData(true, "Error: The execution was stopped by a .NET exception: System.InvalidOperationException: Boom")]
    public void HostException_EvaluationErrorOfTheModule(bool exposeExceptionDetails, string expected)
    {
        using var engine = new JsEngine(new JsEngineOptions { ExposeExceptionDetails = exposeExceptionDetails });
        var realm = engine.CreateRealm();
        using (engine.Enter())
        {
            realm.GlobalObject.SetProperty("boom", realm.CreateFunction("boom", 0, (_, _) => throw new InvalidOperationException("Boom")));
        }

        var module = realm.ParseModule("boom();", "main.js");
        module.LoadRequestedModules();
        module.Link();
        Assert.Equal("Boom", Assert.Throws<InvalidOperationException>(() => module.Evaluate()).Message);
        Assert.Equal(expected, engine.ToString(module.EvaluationError));
        Assert.Throws<InvalidOperationException>(() => engine.Options.ExposeExceptionDetails = true);
    }

    // The examples of the documentation site (docs/JavaScriptEngine)
    [Fact]
    public void Documentation_HelloWorld()
    {
        #region JavaScriptEngine_HelloWorld
        using var engine = new JsEngine();
        var realm = engine.CreateRealm();

        var result = realm.Execute("const name = 'world'; `Hello, ${name}!`");
        Assert.Equal("Hello, world!", result.AsString());
        #endregion
    }

    [Fact]
    public void Documentation_Realms()
    {
        #region JavaScriptEngine_Realms
        using var engine = new JsEngine();
        var first = engine.CreateRealm();
        var second = engine.CreateRealm();

        // Each realm has its own global object and its own built-ins
        first.Execute("globalThis.owner = 'first'; Array.prototype.last = function () { return this.at(-1); };");
        Assert.Equal("undefined", second.Execute("typeof owner").AsString());
        Assert.Equal("undefined", second.Execute("typeof [].last").AsString());

        // The objects of a realm can be given to the other realms of the same engine
        using (engine.Enter())
        {
            second.GlobalObject.SetProperty("firstGlobal", first.GlobalObject);
        }

        Assert.Equal("first", second.Execute("firstGlobal.owner").AsString());
        Assert.False(second.Execute("firstGlobal.Array === Array").AsBoolean());
        #endregion
    }

    [Fact]
    public void Documentation_EnterScope()
    {
        #region JavaScriptEngine_EnterScope
        using var engine = new JsEngine();
        var realm = engine.CreateRealm();

        // Execute, Call and Construct enter the engine themselves
        var point = realm.Execute("({ x: 1, y: 2 })").AsObject();

        // The members of the objects are used inside a scope of the engine
        using (engine.Enter())
        {
            point.SetProperty("z", 3);
            Assert.Equal(2, point.GetProperty("y").AsNumber());
            realm.GlobalObject.SetProperty("point", point);
        }

        Assert.Equal("1,2,3", realm.Execute("Object.values(point).join()").AsString());
        #endregion
    }

    [Fact]
    public void Documentation_CompletionValue()
    {
        #region JavaScriptEngine_CompletionValue
        using var engine = new JsEngine();
        var realm = engine.CreateRealm();

        // The result of a script is the value of its last statement
        var total = realm.Execute("let total = 0; for (const price of [10, 20, 12.5]) { total += price; } total", "prices.js");
        Assert.Equal(42.5, total.AsNumber());

        // The scripts of a realm share their global variables and functions
        realm.Execute("var counter = 1; function increment() { return ++counter; }");
        realm.Execute("increment();");
        Assert.Equal(2, realm.Execute("counter").AsNumber());
        #endregion
    }

    [Fact]
    public void Documentation_PreparedScript()
    {
        #region JavaScriptEngine_PreparedScript
        // Parse and compile once, run many times, in any engine and on any thread
        var script = JsPreparedScript.Parse("function fib(n) { return n < 2 ? n : fib(n - 1) + fib(n - 2); } fib(input)", "fib.js");

        var results = new double[4];
        Parallel.For(0, results.Length, i =>
        {
            // An engine runs on one thread at a time: each thread uses its own engine
            using var engine = new JsEngine();
            var realm = engine.CreateRealm();
            using (engine.Enter())
            {
                realm.GlobalObject.SetProperty("input", 10 + i);
            }

            results[i] = realm.Execute(script).AsNumber();
        });

        Assert.Equal([55, 89, 144, 233], results);
        #endregion
    }

    [Fact]
    public void Documentation_PreparedModule()
    {
        #region JavaScriptEngine_PreparedModule
        // Parse and compile a module once, create its module records in any realm of any engine, on any thread
        var prepared = JsPreparedModule.Parse("export const square = n => n * n; export default square(input);", "square.js");

        var results = new double[4];
        Parallel.For(0, results.Length, i =>
        {
            using var engine = new JsEngine();
            var realm = engine.CreateRealm();
            using (engine.Enter())
            {
                realm.GlobalObject.SetProperty("input", i + 1);
            }

            // Each module record is evaluated in its realm, with its own bindings
            var module = realm.CreateModule(prepared);
            module.LoadRequestedModules();
            module.Link();
            module.Evaluate();
            engine.RunJobs();
            using (engine.Enter())
            {
                results[i] = module.GetNamespace().AsObject().GetProperty("default").AsNumber();
            }
        });

        Assert.Equal([1, 4, 9, 16], results);
        #endregion
    }

    [Fact]
    public void Documentation_PreparedScriptRuns()
    {
        #region JavaScriptEngine_PreparedScriptRuns
        var counter = JsPreparedScript.Parse("var count = (count ?? 0) + 1; count", "counter.js");

        using var engine = new JsEngine();
        var first = engine.CreateRealm();
        var second = engine.CreateRealm();

        // Each run evaluates the script again, in the realm that runs it: its global declarations go to that realm
        Assert.Equal(1, first.Execute(counter).AsNumber());
        Assert.Equal(2, first.Execute(counter).AsNumber());
        Assert.Equal(1, second.Execute(counter).AsNumber());

        // A realm cannot declare the same let, const or class twice: run such a script once per realm
        var settings = JsPreparedScript.Parse("const limit = 10; limit", "settings.js");
        Assert.Equal(10, first.Execute(settings).AsNumber());
        var exception = Assert.Throws<JsException>(() => first.Execute(settings));
        Assert.StartsWith("SyntaxError", exception.Message, StringComparison.Ordinal);

        // The URL given to Parse is the location of the errors of every run
        var failing = JsPreparedScript.Parse("let total = 0;\nthrow new Error('Invalid total');", "https://example.com/total.js");
        exception = Assert.Throws<JsException>(() => second.Execute(failing));
        Assert.Equal(new JsSourceLocation("https://example.com/total.js", 2, 1), exception.Location);
        #endregion
    }

    [Fact]
    public void Documentation_ValidateScript()
    {
        #region JavaScriptEngine_ValidateScript
        // TryParse reports a syntax error without throwing
        if (JsPreparedScript.TryParse("let total = 1;\nlet = ;", "user.js", lineOffset: 0, columnOffset: 0, out var script, out var error))
        {
            Assert.Fail("The script is not valid: " + script.Url);
        }

        Assert.Equal("user.js", error.Url);
        Assert.Equal(2, error.Line);
        Assert.Equal(7, error.Column);
        #endregion
    }

    [Fact]
    public void Documentation_DisableCompilation()
    {
        #region JavaScriptEngine_DisableCompilation
        // The code of this engine is only interpreted: the hot functions are not compiled to .NET code
        using var engine = new JsEngine(new JsEngineOptions { EnableCompilation = false });
        var realm = engine.CreateRealm();
        var result = realm.Execute("let sum = 0; for (let i = 0; i < 100_000; i++) { sum += i; } sum");
        Assert.Equal(4_999_950_000, result.AsNumber());
        #endregion
    }

    [Fact]
    public void Documentation_CompilationThreshold()
    {
        #region JavaScriptEngine_CompilationThreshold
        // The functions of this engine are compiled after 100 calls or loop iterations, instead of 1000
        using var engine = new JsEngine(new JsEngineOptions { CompilationThreshold = 100 });
        var realm = engine.CreateRealm();
        var result = realm.Execute("function square(x) { return x * x; } let sum = 0; for (let i = 0; i < 1_000; i++) { sum += square(i); } sum");
        Assert.Equal(332_833_500, result.AsNumber());
        #endregion
    }

    [Fact]
    public void Documentation_Modules()
    {
        #region JavaScriptEngine_LoadModules
        var files = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["main.js"] = """
                import { log } from 'app:log';
                import { formatPrice } from './format.js';
                import config from './config.json' with { type: 'json' };

                log(`${import.meta.url}: ${formatPrice(config.price, config.currency)}`);
                export const ready = true;
                """,
            ["./format.js"] = "export function formatPrice(amount, currency) { return `${amount.toFixed(2)} ${currency}`; }",
            ["./config.json"] = """{ "price": 12.5, "currency": "EUR" }""",
        };

        var logs = new List<string>();
        using var engine = new JsEngine(new JsEngineOptions { ModuleLoader = new AppModuleLoader(files, logs) });
        var realm = engine.CreateRealm();

        // Load the module and its dependencies, link them, then evaluate them
        var module = realm.ParseModule(files["main.js"], "main.js");
        module.LoadRequestedModules();
        engine.RunJobs();
        module.Link();
        var evaluation = module.Evaluate().AsObject();
        engine.RunJobs();

        Assert.True(evaluation.TryGetPromiseState(out var state, out _, out _));
        Assert.Equal(JsPromiseState.Fulfilled, state);
        Assert.Equal(["main.js: 12.50 EUR"], logs);

        // The exports of the module
        using (engine.Enter())
        {
            var exports = module.GetNamespace().AsObject();
            Assert.True(exports.GetProperty("ready").AsBoolean());
        }
        #endregion
    }

    [Fact]
    public void Documentation_HostDefinedModules()
    {
        #region JavaScriptEngine_RunHostDefinedModule
        var files = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["main.js"] = """
                import { count, increment } from 'app:counter';
                const before = count;
                increment();
                increment();
                export const result = `${before} -> ${count}`;
                """,
            ["./config.js"] = "export const step = 5;",
        };

        using var engine = new JsEngine(new JsEngineOptions { ModuleLoader = new CounterModuleLoader(files) });
        var realm = engine.CreateRealm();
        var module = realm.ParseModule(files["main.js"], "main.js");
        module.LoadRequestedModules();
        engine.RunJobs();
        module.Link();
        module.Evaluate();
        engine.RunJobs();

        using (engine.Enter())
        {
            var exports = module.GetNamespace().AsObject();
            Assert.Equal("0 -> 10", exports.GetProperty("result").AsString());
        }
        #endregion

        using (engine.Enter())
        {
            Assert.Same(module, JsModule.FromNamespace(module.GetNamespace()));
            Assert.Null(JsModule.FromNamespace(realm.CreateObject()));
            Assert.Null(JsModule.FromNamespace(JsValue.Undefined));
        }
    }

    [Fact]
    public void Documentation_ModuleErrors()
    {
        #region JavaScriptEngine_ModuleErrors
        var files = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["main.js"] = "import { missing } from './missing.js';",
        };

        using var engine = new JsEngine(new JsEngineOptions { ModuleLoader = new AppModuleLoader(files, []) });
        var realm = engine.CreateRealm();
        var module = realm.ParseModule(files["main.js"], "main.js");

        // A module that cannot be loaded rejects the promise of LoadRequestedModules
        var loading = module.LoadRequestedModules().AsObject();
        engine.RunJobs();
        Assert.True(loading.TryGetPromiseState(out var state, out var reason, out _));
        Assert.Equal(JsPromiseState.Rejected, state);
        Assert.Equal("TypeError: Cannot find the module './missing.js'", engine.ToString(reason));
        #endregion
    }

    [Fact]
    public void Documentation_CommonJs()
    {
        #region JavaScriptEngine_CommonJs
        var files = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["/app/index.js"] = """
                const { greet } = require('./greeting');
                const config = require('../config.json');
                module.exports = greet(config.name);
                """,
            ["/app/greeting/index.js"] = """
                const a = require('./a');
                exports.greet = name => `${a.prefix} ${name} (${a.seenB})`;
                """,
            ["/app/greeting/a.js"] = """
                exports.prefix = 'Hello';
                // A circular require gets the exports defined so far
                exports.seenB = require('./b').seenPrefix;
                """,
            ["/app/greeting/b.js"] = "exports.seenPrefix = require('./a').prefix;",
            ["/config.json"] = """{ "name": "world" }""",
        };

        using var engine = new JsEngine();
        var realm = engine.CreateRealm();
        using (engine.Enter())
        {
            var loader = new CommonJsLoader(realm, files);
            Assert.Equal("Hello world (Hello)", loader.Require("/app/index.js").AsString());

            // A module runs once: the next require returns the same exports
            Assert.Same(loader.Require("/app/greeting/a.js").AsObject(), loader.Require("/app/greeting/a.js").AsObject());
        }
        #endregion
    }

    [Fact]
    public void Documentation_CommonJs_Errors()
    {
        var files = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["/index.js"] = "require('lodash');",
            ["/data.json"] = "42",
            ["/lib/escape.js"] = "module.exports = require('../../../data.json');",
            ["/fail.js"] = "globalThis.failures = (globalThis.failures ?? 0) + 1;\nthrow new Error('boom');",
        };

        using var engine = new JsEngine();
        var realm = engine.CreateRealm();
        using (engine.Enter())
        {
            var loader = new CommonJsLoader(realm, files);
            Assert.Equal("Error: Cannot find module 'lodash'", Assert.Throws<JsException>(() => loader.Require("/index.js")).Message);

            // ".." stops at the root of the files
            Assert.Equal(42, loader.Require("/lib/escape.js").AsNumber());

            // A module that throws is not cached, and its errors have the lines of the file
            var exception = Assert.Throws<JsException>(() => loader.Require("/fail.js"));
            Assert.Equal(new JsSourceLocation("/fail.js", 2, 1), exception.Location);
            Assert.Throws<JsException>(() => loader.Require("/fail.js"));
            Assert.Equal(2, realm.GlobalObject.GetProperty("failures").AsNumber());
        }
    }

    [Fact]
    public void Documentation_DynamicImport()
    {
        #region JavaScriptEngine_DynamicImport
        var files = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["./plugin.js"] = "export default function run(input) { return input.toUpperCase(); }",
        };

        using var engine = new JsEngine(new JsEngineOptions { ModuleLoader = new AppModuleLoader(files, []) });
        var realm = engine.CreateRealm();

        // A script can import a module with import(): the loading runs from the job queue
        realm.Execute("import('./plugin.js').then(plugin => { globalThis.result = plugin.default('done'); });", "app.js");
        engine.RunJobs();

        Assert.Equal("DONE", realm.Execute("result").AsString());
        #endregion
    }

    [Fact]
    public void Documentation_ExportDefer()
    {
        #region JavaScriptEngine_ExportDefer
        var files = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["main.js"] = "import { log } from 'app:log'; import { add } from './math.js'; log(`main.js: ${add(1, 2)}`);",

            // The entry point of a library: a deferred re-export is loaded only when one of its bindings is imported
            ["./math.js"] = """
                import { log } from 'app:log';
                export defer { add } from './add.js';
                export defer { subtract } from './subtract.js';
                log('math.js');
                """,
            ["./add.js"] = "import { log } from 'app:log'; log('add.js'); export function add(a, b) { return a + b; }",

            // './subtract.js' is not in the files: nothing imports subtract, so the loader is never asked for it
        };

        var logs = new List<string>();
        using var engine = new JsEngine(new JsEngineOptions { ModuleLoader = new AppModuleLoader(files, logs) });
        var realm = engine.CreateRealm();
        var module = realm.ParseModule(files["main.js"], "main.js");
        module.LoadRequestedModules();
        engine.RunJobs();
        module.Link();
        module.Evaluate();
        engine.RunJobs();

        // A deferred re-export runs after the module that re-exports it
        Assert.Equal(["math.js", "add.js", "main.js: 3"], logs);
        #endregion
    }

    [Fact]
    public void Documentation_CatchErrors()
    {
        #region JavaScriptEngine_CatchErrors
        using var engine = new JsEngine();
        var realm = engine.CreateRealm();

        var exception = Assert.Throws<JsException>(() => realm.Execute("function check(order) {\n  if (!order.id) throw new RangeError('The order has no id');\n}\ncheck({});", "orders.js"));

        // The thrown value, and where it was thrown
        Assert.Equal("RangeError: The order has no id", exception.Message);
        Assert.Equal(new JsSourceLocation("orders.js", 2, 18), exception.Location);
        using (engine.Enter())
        {
            var error = exception.Value.AsObject();
            Assert.Equal("RangeError", error.GetProperty("name").AsString());
            Assert.Equal("The order has no id", error.GetProperty("message").AsString());
            Assert.Equal("RangeError: The order has no id\n    at check (orders.js:2:28)\n    at orders.js:4:1", error.GetErrorStack());
        }

        // A script can throw any value
        exception = Assert.Throws<JsException>(() => realm.Execute("throw 42;"));
        Assert.Equal(42, exception.Value.AsNumber());
        #endregion
    }

    [Fact]
    public void Documentation_ThrowFromDotNet()
    {
        #region JavaScriptEngine_ThrowFromDotNet
        using var engine = new JsEngine();
        var realm = engine.CreateRealm();
        using (engine.Enter())
        {
            realm.GlobalObject.SetProperty("parseAge", realm.CreateFunction("parseAge", 1, (_, arguments) =>
            {
                var text = arguments.Length > 0 ? engine.ToString(arguments[0]) : "";
                if (!int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var age))
                {
                    // A JavaScript error, which the scripts can catch
                    throw realm.CreateException(JsErrorType.TypeError, "Invalid age: " + text);
                }

                return age;
            }));
        }

        Assert.Equal(42, realm.Execute("parseAge('42')").AsNumber());
        Assert.Equal("TypeError: Invalid age: abc", realm.Execute("try { parseAge('abc'); } catch (e) { `${e}` }").AsString());
        #endregion
    }

    [Fact]
    public void Documentation_DotNetExceptionsAreNotCatchable()
    {
        #region JavaScriptEngine_DotNetExceptions
        using var engine = new JsEngine();
        var realm = engine.CreateRealm();
        using (engine.Enter())
        {
            realm.GlobalObject.SetProperty("fail", realm.CreateFunction("fail", 0, (_, _) => throw new InvalidOperationException("Unexpected state")));
        }

        // A .NET exception is not a JavaScript error: the script cannot catch it, and it goes to the caller
        Assert.Throws<InvalidOperationException>(() => realm.Execute("try { fail(); } catch { }"));
        #endregion
    }

    [Fact]
    public void Documentation_Values()
    {
        #region JavaScriptEngine_Values
        using var engine = new JsEngine();
        var realm = engine.CreateRealm();

        static string Describe(JsValue value) => value.Kind switch
        {
            JsValueKind.Undefined => "undefined",
            JsValueKind.Null => "null",
            JsValueKind.Boolean => value.AsBoolean() ? "true" : "false",
            JsValueKind.Number => value.AsNumber().ToString(CultureInfo.InvariantCulture),
            JsValueKind.String => '"' + value.AsString() + '"',
            JsValueKind.BigInt => value.AsBigInt().ToString(CultureInfo.InvariantCulture) + "n",
            JsValueKind.Symbol => value.AsSymbol().ToString(),
            JsValueKind.Object when value.IsCallable => "function",
            JsValueKind.Object => "object",
            _ => throw new UnreachableException(),
        };

        var values = (JsArray)realm.Execute("[42, 'text', true, null, undefined, 2n ** 70n, Symbol('id'), {}, Math.max]").AsObject();
        using (engine.Enter())
        {
            var descriptions = new List<string>();
            for (var i = 0u; i < values.Length; i++)
            {
                descriptions.Add(Describe(values.GetProperty(i.ToString(CultureInfo.InvariantCulture))));
            }

            Assert.Equal(["42", "\"text\"", "true", "null", "undefined", "1180591620717411303424n", "Symbol(id)", "object", "function"], descriptions);
        }
        #endregion
    }

    [Fact]
    public void Documentation_CreateValues()
    {
        #region JavaScriptEngine_CreateValues
        using var engine = new JsEngine();
        var realm = engine.CreateRealm();
        using (engine.Enter())
        {
            // The numbers, the strings and the booleans convert implicitly to JsValue
            realm.GlobalObject.SetProperty("count", 3);
            realm.GlobalObject.SetProperty("ratio", 0.5);
            realm.GlobalObject.SetProperty("title", "Report");
            realm.GlobalObject.SetProperty("enabled", true);
            realm.GlobalObject.SetProperty("nothing", JsValue.Null);
            realm.GlobalObject.SetProperty("big", JsValue.FromBigInt(BigInteger.Pow(2, 70)));
        }

        Assert.Equal("number,number,string,boolean,object,bigint", realm.Execute("[count, ratio, title, enabled, nothing, big].map(x => typeof x).join()").AsString());
        #endregion
    }

    [Fact]
    public void Documentation_Conversions()
    {
        #region JavaScriptEngine_Conversions
        using var engine = new JsEngine();
        var realm = engine.CreateRealm();

        // AsNumber, AsString... read a value of their kind: check the kind first
        var length = realm.Execute("[1, 2, 3].length");
        Assert.True(length.IsNumber);
        Assert.Equal(3, length.AsNumber());

        // The conversions of JavaScript accept any value, and may run code of the script (valueOf, toString)
        var price = realm.Execute("({ amount: 5, valueOf() { return this.amount * 2; } })");
        Assert.Equal(10, engine.ToNumber(price));
        Assert.Equal("[object Object]", engine.ToString(price));
        Assert.True(JsEngine.ToBoolean(realm.Execute("'0'")));
        Assert.Equal(12, engine.ToNumber(realm.Execute("'12'")));
        #endregion
    }

    [Fact]
    public void Documentation_Dates()
    {
        #region JavaScriptEngine_Dates
        using var engine = new JsEngine();
        var realm = engine.CreateRealm();
        using (engine.Enter())
        {
            // A Date is a number of milliseconds since 1970-01-01T00:00:00Z
            var date = realm.CreateDate(new DateTimeOffset(2026, 10, 29, 12, 0, 0, TimeSpan.Zero).ToUnixTimeMilliseconds());
            realm.GlobalObject.SetProperty("date", date);
        }

        Assert.Equal("2026-10-29T12:00:00.000Z", realm.Execute("date.toISOString()").AsString());

        var returned = realm.Execute("new Date(Date.UTC(2000, 0, 1))").AsObject();
        Assert.True(returned.TryGetDateValue(out var timeValue));
        Assert.Equal(new DateTimeOffset(2000, 1, 1, 0, 0, 0, TimeSpan.Zero), DateTimeOffset.FromUnixTimeMilliseconds((long)timeValue));
        #endregion
    }

    [Fact]
    public void Documentation_Json()
    {
        #region JavaScriptEngine_Json
        using var engine = new JsEngine();
        var realm = engine.CreateRealm();
        realm.Execute("""
            function summarize(order) {
              return { id: order.id, count: order.items.length, total: order.items.reduce((sum, item) => sum + item.price, 0) };
            }
            """);

        using (engine.Enter())
        {
            var json = realm.GlobalObject.GetProperty("JSON").AsObject();
            var parse = json.GetProperty("parse");
            var stringify = json.GetProperty("stringify");

            // .NET to JavaScript: parse a JSON text, e.g. the output of System.Text.Json
            var order = engine.Call(parse, json, """{ "id": "A-12", "items": [{ "price": 5 }, { "price": 7.5 }] }""");

            var summary = engine.Call(realm.GlobalObject.GetProperty("summarize"), JsValue.Undefined, order);

            // JavaScript to .NET: a JSON text
            Assert.Equal("""{"id":"A-12","count":2,"total":12.5}""", engine.Call(stringify, json, summary).AsString());
        }
        #endregion
    }

    [Fact]
    public void Documentation_CreateObjects()
    {
        #region JavaScriptEngine_CreateObjects
        using var engine = new JsEngine();
        var realm = engine.CreateRealm();
        using (engine.Enter())
        {
            var settings = realm.CreateObject();
            settings.SetProperty("theme", "dark");
            settings.SetProperty("fontSize", 14);
            settings.SetProperty("languages", realm.CreateArray(["en", "fr"]));

            // A read-only property, which the scripts do not enumerate
            settings.DefineProperty("version", JsPropertyDescriptor.Data("1.0", writable: false, enumerable: false, configurable: false));

            realm.GlobalObject.SetProperty("settings", settings);
        }

        Assert.Equal("theme,fontSize,languages", realm.Execute("Object.keys(settings).join()").AsString());
        Assert.Equal("TypeError", realm.Execute("'use strict'; try { settings.version = '2.0'; } catch (e) { e.name }").AsString());
        Assert.Equal("1.0", realm.Execute("settings.version").AsString());
        #endregion
    }

    [Fact]
    public void Documentation_ReadObjects()
    {
        #region JavaScriptEngine_ReadObjects
        using var engine = new JsEngine();
        var realm = engine.CreateRealm();
        var user = realm.Execute("({ name: 'Ada', roles: ['admin', 'dev'], [Symbol.for('id')]: 1 })").AsObject();

        using (engine.Enter())
        {
            Assert.Equal("Ada", user.GetProperty("name").AsString());

            // An array is a JsArray: its elements are the properties "0", "1"...
            var roles = (JsArray)user.GetProperty("roles").AsObject();
            Assert.Equal(2u, roles.Length);
            Assert.Equal("dev", roles.GetProperty("1").AsString());

            // The keys are strings or symbols
            Assert.Equal(["name", "roles"], user.GetOwnPropertyKeys().Where(key => key.IsString).Select(key => key.AsString()));

            // A missing property is undefined
            Assert.True(user.GetProperty("email").IsUndefined);
            Assert.False(user.ContainsProperty("email"));
        }
        #endregion
    }

    [Fact]
    public void Documentation_LazyProperties()
    {
        #region JavaScriptEngine_LazyProperties
        using var engine = new JsEngine();
        var realm = engine.CreateRealm();
        var created = 0;
        using (engine.Enter())
        {
            // The value is created the first time a script reads the property
            realm.GlobalObject.DefineLazyDataProperty("catalog", () =>
            {
                created++;
                return realm.CreateArray(["apple", "pear"]);
            }, writable: false, enumerable: false, configurable: true);
        }

        realm.Execute("1 + 1");
        Assert.Equal(0, created);
        Assert.Equal("apple,pear", realm.Execute("catalog.join()").AsString());
        Assert.Equal(1, created);
        #endregion
    }

    [Fact]
    public void Documentation_Functions()
    {
        #region JavaScriptEngine_Functions
        using var engine = new JsEngine();
        var realm = engine.CreateRealm();
        using (engine.Enter())
        {
            // The name and the length are the name and length properties of the function
            realm.GlobalObject.SetProperty("formatPrice", realm.CreateFunction("formatPrice", 2, (thisValue, arguments) =>
            {
                // The arguments are the ones of the call: a script can pass fewer than the length of the function
                if (arguments.Length < 1 || !arguments[0].IsNumber)
                {
                    throw realm.CreateException(JsErrorType.TypeError, "The amount must be a number");
                }

                var currency = arguments.Length > 1 ? engine.ToString(arguments[1]) : "EUR";
                return arguments[0].AsNumber().ToString("F2", CultureInfo.InvariantCulture) + " " + currency;
            }));
        }

        Assert.Equal("12.50 EUR", realm.Execute("formatPrice(12.5)").AsString());
        Assert.Equal("3.00 USD", realm.Execute("formatPrice(3, 'USD')").AsString());
        Assert.Equal("formatPrice,2", realm.Execute("[formatPrice.name, formatPrice.length].join()").AsString());
        Assert.Equal("TypeError: The amount must be a number", realm.Execute("try { formatPrice('x'); } catch (e) { `${e}` }").AsString());
        #endregion
    }

    [Fact]
    public void Documentation_CallJavaScript()
    {
        #region JavaScriptEngine_CallJavaScript
        using var engine = new JsEngine();
        var realm = engine.CreateRealm();
        realm.Execute("""
            function applyDiscount(order, percent) {
              return { ...order, total: order.total * (1 - percent / 100) };
            }
            """);

        using (engine.Enter())
        {
            var order = realm.CreateObject();
            order.SetProperty("id", "A-12");
            order.SetProperty("total", 80);

            // Call(function, this, arguments...)
            var applyDiscount = realm.GlobalObject.GetProperty("applyDiscount");
            var discounted = engine.Call(applyDiscount, JsValue.Undefined, order, 25).AsObject();
            Assert.Equal("A-12", discounted.GetProperty("id").AsString());
            Assert.Equal(60, discounted.GetProperty("total").AsNumber());

            // Construct(constructor, arguments): new Map([["a", 1]])
            var map = engine.Construct(realm.GlobalObject.GetProperty("Map"), [realm.CreateArray([realm.CreateArray(["a", 1])])]).AsObject();
            Assert.Equal(1, map.GetProperty("size").AsNumber());
        }
        #endregion
    }

    [Fact]
    public void Documentation_FunctionSourceLocation()
    {
        #region JavaScriptEngine_FunctionSourceLocation
        using var engine = new JsEngine();
        var realm = engine.CreateRealm();
        realm.Execute("""
            // Handlers
            function onSave() {}
            globalThis.handler = onSave.bind(null);
            """, url: "https://example.com/app.js");

        using (engine.Enter())
        {
            // The target function of a bound function, its script, and the position of its source text
            var location = realm.GlobalObject.GetProperty("handler").AsObject().GetFunctionSourceLocation()!.Value;
            Assert.Equal("onSave", location.Name);
            Assert.Equal("https://example.com/app.js", location.Url);
            Assert.Equal(12, location.Position);
            Assert.Equal(2, location.Line);
            Assert.Equal(1, location.Column);

            // A built-in function has no source location
            Assert.Null(realm.GlobalObject.GetProperty("parseInt").AsObject().GetFunctionSourceLocation());
        }
        #endregion
    }

    [Fact]
    public void GetFunctionRealm_GoesThroughBoundFunctionsAndProxies()
    {
        using var engine = new JsEngine();
        var realm = engine.CreateRealm();
        var other = engine.CreateRealm();
        using (engine.Enter())
        {
            realm.GlobalObject.SetProperty("target", other.Execute("(function () {})"));
            var values = realm.Execute("""
                globalThis.traps = 0;
                const handler = { get() { traps++; }, getPrototypeOf() { traps++; return null; } };
                const revoked = Proxy.revocable(target, {});
                revoked.revoke();
                [target, target.bind(), new Proxy(target, handler), new Proxy(target.bind(), handler), Function.prototype.bind.call(new Proxy(target.bind(), {})), () => {}, {}, new Proxy({}, handler), revoked.proxy];
                """).AsObject();
            JsRealm?[] expected = [other, other, other, other, other, realm, null, null, null];
            for (var i = 0; i < expected.Length; i++)
            {
                Assert.Same(expected[i], values.GetProperty(i.ToString(CultureInfo.InvariantCulture)).AsObject().GetFunctionRealm());
            }

            Assert.Equal(0, realm.GlobalObject.GetProperty("traps").AsNumber());
        }
    }

    [Fact]
    public void Documentation_ExposeDotNetClass()
    {
        #region JavaScriptEngine_ExposeClass
        using var engine = new JsEngine();
        var realm = engine.CreateRealm();
        using (engine.Enter())
        {
            // The methods are defined once, on the prototype that the instances share
            var prototype = realm.CreateObject();
            prototype.SetProperty("append", realm.CreateFunction("append", 1, (thisValue, arguments) =>
            {
                GetBuilder(thisValue).Append(engine.ToString(arguments.Length > 0 ? arguments[0] : JsValue.Undefined));
                return thisValue;
            }));
            prototype.SetProperty("toString", realm.CreateFunction("toString", 0, (thisValue, _) => GetBuilder(thisValue).ToString()));

            var constructor = realm.CreateConstructor("TextBuilder", 0, (_, _, newTarget) =>
            {
                if (newTarget is null)
                {
                    throw realm.CreateException(JsErrorType.TypeError, "Constructor TextBuilder requires 'new'");
                }

                // The prototype of newTarget lets the scripts extend the class
                var instancePrototype = newTarget.GetProperty("prototype").TryGetObject() ?? prototype;
                return new JsHostObject(instancePrototype, new StringBuilder());
            });
            constructor.DefineProperty("prototype", JsPropertyDescriptor.Data(prototype, writable: false, enumerable: false, configurable: false));
            prototype.DefineProperty("constructor", JsPropertyDescriptor.Data(constructor, writable: true, enumerable: false, configurable: true));
            realm.GlobalObject.SetProperty("TextBuilder", constructor);

            // The .NET object of an instance is the target of its host object
            StringBuilder GetBuilder(JsValue thisValue) => thisValue.TryGetObject() is JsHostObject { Target: StringBuilder builder }
                ? builder
                : throw realm.CreateException(JsErrorType.TypeError, "Illegal invocation");
        }

        Assert.Equal("Hello, 42", realm.Execute("const builder = new TextBuilder(); builder.append('Hello').append(', ').append(42); `${builder}`").AsString());
        Assert.Equal("true,[x]", realm.Execute("class Brackets extends TextBuilder { wrap(text) { return this.append(`[${text}]`); } } const b = new Brackets(); [b instanceof TextBuilder, `${b.wrap('x')}`].join()").AsString());
        Assert.Equal("TypeError", realm.Execute("try { TextBuilder.prototype.append.call({}, 'x'); } catch (e) { e.name }").AsString());
        #endregion
    }

    [Fact]
    public void Documentation_HostObject()
    {
        #region JavaScriptEngine_HostObject
        using var engine = new JsEngine();
        var realm = engine.CreateRealm();
        var environment = new Dictionary<string, string>(StringComparer.Ordinal) { ["REGION"] = "eu-west", ["STAGE"] = "test" };
        using (engine.Enter())
        {
            realm.GlobalObject.SetProperty("env", new ReadOnlyDictionaryObject(realm, environment));
        }

        Assert.Equal("eu-west", realm.Execute("env.REGION").AsString());

        // The object reads the dictionary on each access
        environment["STAGE"] = "production";
        Assert.Equal("""{"REGION":"eu-west","STAGE":"production"}""", realm.Execute("JSON.stringify(env)").AsString());
        Assert.Equal("TypeError", realm.Execute("'use strict'; try { env.REGION = 'us'; } catch (e) { e.name }").AsString());
        #endregion
    }

    [Fact]
    public void Documentation_Buffers()
    {
        #region JavaScriptEngine_Buffers
        using var engine = new JsEngine();
        var realm = engine.CreateRealm();
        var pixels = new byte[] { 10, 20, 30, 40 };
        var detachKey = "pixels";
        JsObject buffer;
        using (engine.Enter())
        {
            // The ArrayBuffer uses the memory of the array: nothing is copied. With a detach key, the scripts cannot
            // transfer or detach it
            buffer = realm.CreateArrayBuffer(pixels.AsMemory(), detachKey);
            realm.GlobalObject.SetProperty("pixels", realm.CreateBufferView(JsBufferKind.Uint8Array, buffer, byteOffset: 0, length: pixels.Length));
        }

        realm.Execute("for (let i = 0; i < pixels.length; i++) pixels[i] = 255 - pixels[i];");
        Assert.Equal([245, 235, 225, 215], pixels);

        // Before the memory is reused, detach the buffer: the scripts then see an empty buffer
        JsBinaryData.DetachArrayBuffer(buffer, detachKey);
        Assert.Equal(0, realm.Execute("pixels.length").AsNumber());

        // Read the bytes of a buffer or a view created by a script
        var result = realm.Execute("Uint8Array.from([1, 2, 3])");
        Assert.True(JsBinaryData.TryGetBufferSource(result, out var kind, out var isShared, out var bytes));
        Assert.Equal(JsBufferKind.Uint8Array, kind);
        Assert.False(isShared);
        Assert.Equal([1, 2, 3], bytes.ToArray());
        #endregion
    }

    [Fact]
    public void Documentation_AsyncFunctions()
    {
        #region JavaScriptEngine_AsyncFunctions
        using var engine = new JsEngine();
        var realm = engine.CreateRealm();
        var promise = realm.Execute("""
            async function compute() {
              const values = await Promise.all([1, 2, 3].map(async x => x * 10));
              return values.reduce((a, b) => a + b);
            }
            compute()
            """).AsObject();

        // The script ran until its first await: the rest runs from the job queue
        Assert.True(promise.TryGetPromiseState(out var state, out _, out _));
        Assert.Equal(JsPromiseState.Pending, state);

        engine.RunJobs();
        Assert.True(promise.TryGetPromiseState(out state, out var result, out _));
        Assert.Equal(JsPromiseState.Fulfilled, state);
        Assert.Equal(60, result.AsNumber());
        #endregion
    }

    [Fact]
    public async Task Documentation_AwaitDotNetTasks()
    {
        #region JavaScriptEngine_AwaitDotNetTasks
        using var engine = new JsEngine();
        var realm = engine.CreateRealm();
        var pending = new Queue<(Task<string> Task, JsValue Resolve, JsValue Reject)>();
        using (engine.Enter())
        {
            var promiseConstructor = realm.GlobalObject.GetProperty("Promise");
            realm.GlobalObject.SetProperty("readText", realm.CreateFunction("readText", 1, (_, arguments) =>
            {
                var task = ReadTextAsync(arguments.Length > 0 ? engine.ToString(arguments[0]) : "");

                // new Promise((resolve, reject) => ...): keep the resolving functions until the task completes
                var executor = realm.CreateFunction("executor", 2, (_, resolvingFunctions) =>
                {
                    pending.Enqueue((task, resolvingFunctions[0], resolvingFunctions[1]));
                    return JsValue.Undefined;
                });
                return engine.Construct(promiseConstructor, [executor]);
            }));
        }

        var promise = realm.Execute("""
            (async () => {
              const text = await readText('a.txt');
              try {
                await readText('missing.txt');
              } catch (e) {
                return `${text} | ${e.message}`;
              }
            })()
            """).AsObject();

        // The event loop of the host: wait for the .NET work, settle its promise, then run the jobs it unblocks
        while (pending.TryDequeue(out var item))
        {
            try
            {
                var text = await item.Task;
                engine.Call(item.Resolve, JsValue.Undefined, text);
            }
            catch (FileNotFoundException exception)
            {
                using (engine.Enter())
                {
                    engine.Call(item.Reject, JsValue.Undefined, realm.CreateError(JsErrorType.Error, exception.Message));
                }
            }

            engine.RunJobs();
        }

        Assert.True(promise.TryGetPromiseState(out var state, out var result, out _));
        Assert.Equal(JsPromiseState.Fulfilled, state);
        Assert.Equal("content of a.txt | missing.txt not found", result.AsString());

        static async Task<string> ReadTextAsync(string name)
        {
            await Task.Yield();
            return name is "missing.txt" ? throw new FileNotFoundException(name + " not found") : "content of " + name;
        }
        #endregion
    }

    [Fact]
    public void Documentation_UnhandledRejections()
    {
        #region JavaScriptEngine_UnhandledRejections
        var host = new RejectionTrackingHost();
        using var engine = new JsEngine(new JsEngineOptions { Host = host });
        var realm = engine.CreateRealm();
        realm.Execute("""
            Promise.reject(new Error('handled')).catch(() => {});
            Promise.reject(new Error('forgotten'));
            """);
        engine.RunJobs();

        // Once the jobs have run, report the promises that are still rejected without a handler
        var promise = Assert.Single(host.UnhandledRejections);
        Assert.True(promise.TryGetPromiseState(out _, out var reason, out _));
        Assert.Equal("Error: forgotten", engine.ToString(reason));
        #endregion
    }

    [Fact]
    public void Documentation_HostConsole()
    {
        #region JavaScriptEngine_Console
        using var engine = new JsEngine();
        var realm = engine.CreateRealm();
        using var output = new StringWriter();
        using (engine.Enter())
        {
            HostConsole.Install(realm, output);
        }

        realm.Execute("console.log('total:', 42, [1, 2], { toString() { throw new Error('not called'); } }); console.error('failed');");
        Assert.Equal("[log] total: 42 [object Array] [object Object]\n[error] failed\n", output.ToString().ReplaceLineEndings("\n"));
        #endregion
    }

    [Fact]
    public async Task Documentation_HostEventLoop()
    {
        #region JavaScriptEngine_EventLoop
        using var engine = new JsEngine();
        var realm = engine.CreateRealm();
        var eventLoop = new HostEventLoop(engine, TimeProvider.System);
        using (engine.Enter())
        {
            eventLoop.Install(realm);
        }

        realm.Execute("""
            globalThis.log = [];
            setTimeout(() => {
              log.push('timer 0 ms');
              Promise.resolve().then(() => log.push('promise of the timer'));
            }, 0);
            setTimeout(name => log.push(name), 20, 'timer 20 ms');
            const canceled = setTimeout(() => log.push('canceled'), 10);
            queueMicrotask(() => log.push('microtask'));
            clearTimeout(canceled);
            log.push('script');
            """);

        // The jobs run after the script, and after each timer
        await eventLoop.RunAsync();
        Assert.Equal("script,microtask,timer 0 ms,promise of the timer,timer 20 ms", realm.Execute("log.join()").AsString());
        #endregion
    }

    [Fact]
    public void Documentation_DataVersionsAreUpToDate()
    {
        // docs/JavaScriptEngine/11-DataAndOutputDifferences.md lists the versions of the embedded data
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !Directory.Exists(Path.Combine(directory.FullName, "docs", "JavaScriptEngine")))
        {
            directory = directory.Parent;
        }

        Assert.NotNull(directory);
        var page = File.ReadAllText(Path.Combine(directory.FullName, "docs", "JavaScriptEngine", "11-DataAndOutputDifferences.md"));
        Assert.Contains("| Unicode | " + UnicodeProperties.UnicodeVersion.ToString(3) + " |", page, StringComparison.Ordinal);
        Assert.Contains("| CLDR | " + Meziantou.Framework.JavaScriptEngine.Intl.Data.CldrData.EmbeddedCldrJsonVersion + " |", page, StringComparison.Ordinal);
        Assert.Contains("| Unicode Collation Algorithm | " + Meziantou.Framework.JavaScriptEngine.Intl.Data.CldrData.EmbeddedUcaVersion + " |", page, StringComparison.Ordinal);
        Assert.Contains("| IANA time zone database | " + Meziantou.Framework.Globalization.Cldr.TimeZoneDatabase.EmbeddedTzdataVersion + " |", page, StringComparison.Ordinal);
    }

    [Fact]
    public void Documentation_Limits()
    {
        #region JavaScriptEngine_Limits
        using var engine = new JsEngine(new JsEngineOptions
        {
            Timeout = TimeSpan.FromSeconds(2),
            MaxStatements = 1_000_000,
            MemoryLimit = 64 * 1024 * 1024,
            RecursionLimit = 500,
            RegExpTimeout = TimeSpan.FromMilliseconds(100),
        });
        var realm = engine.CreateRealm();

        // A limit stops the script: the script cannot catch the termination, and its finally blocks do not run
        var exception = Assert.Throws<JsTerminationException>(() => realm.Execute("try { for (;;) {} } finally { globalThis.cleanedUp = true; }"));
        Assert.Equal(JsTerminationReason.StatementLimit, exception.Reason);
        Assert.Equal("undefined", realm.Execute("typeof cleanedUp").AsString());

        // Each entry into JavaScript gets the full limits again
        Assert.Equal(4, realm.Execute("2 + 2").AsNumber());

        // A too deep recursion is a RangeError, which the scripts can catch
        Assert.Equal("RangeError", realm.Execute("function f() { return 1 + f(); } try { f(); } catch (e) { e.name }").AsString());
        #endregion
    }

    [Fact]
    public void Documentation_Telemetry()
    {
        #region JavaScriptEngine_Telemetry
        // With OpenTelemetry: .AddSource(JsEngineTelemetry.ActivitySourceName) and .AddMeter(JsEngineTelemetry.MeterName)
        var spans = new ConcurrentQueue<Activity>();
        using var activityListener = new ActivityListener
        {
            ShouldListenTo = source => source.Name == JsEngineTelemetry.ActivitySourceName,
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
            ActivityStopped = spans.Enqueue,
        };
        ActivitySource.AddActivityListener(activityListener);

        var measurements = new ConcurrentQueue<(string Instrument, object? Kind)>();
        using var meterListener = new MeterListener
        {
            InstrumentPublished = (instrument, listener) =>
            {
                if (instrument.Meter.Name == JsEngineTelemetry.MeterName)
                {
                    listener.EnableMeasurementEvents(instrument);
                }
            },
        };
        meterListener.SetMeasurementEventCallback<double>((instrument, _, tags, _) =>
        {
            foreach (var tag in tags)
            {
                if (tag.Key == "js.code.kind")
                {
                    measurements.Enqueue((instrument.Name, tag.Value));
                }
            }
        });
        meterListener.Start();

        using var engine = new JsEngine();
        var realm = engine.CreateRealm();
        realm.Execute("function add(a, b) { return a + b; } add(1, 2);", "telemetry-sample.js");

        // A span for the script, with the parsing and the compilation as children
        var execute = Assert.Single(spans, span => span.OperationName == "js.script.execute" && (string?)span.GetTagItem("js.source.url") == "telemetry-sample.js");
        var children = spans.Where(span => span.ParentSpanId == execute.SpanId).Select(span => span.OperationName).Order(StringComparer.Ordinal);
        Assert.Equal(["js.compile", "js.parse"], children);

        // The metrics measure the parsing, the compilation and the execution, including the functions compiled on their first call
        Assert.Contains(("meziantou.framework.javascript_engine.parse.duration", "script"), measurements);
        Assert.Contains(("meziantou.framework.javascript_engine.compile.duration", "lazy_function"), measurements);
        Assert.Contains(("meziantou.framework.javascript_engine.execution.duration", "script"), measurements);
        #endregion
    }

    [Fact]
    public void Telemetry_Execute_TracesParseCompileAndExecution()
    {
        using var listener = CreateTelemetryListener();
        using var engine = new JsEngine();
        var realm = engine.CreateRealm();

        Assert.Equal(2, realm.Execute("1 + 1", "script.js").AsNumber());

        var execute = Assert.Single(listener.Activities, activity => activity.OperationName == JsEngineTelemetry.ScriptExecuteActivityName);
        Assert.Equal(ActivityKind.Internal, execute.Kind);
        Assert.Equal(ActivityStatusCode.Unset, execute.Status);
        Assert.Equal("script.js", execute.GetTagItem("js.source.url"));
        Assert.Equal(5, execute.GetTagItem("js.source.length"));
        Assert.Equal("script", execute.GetTagItem("js.code.kind"));

        var parse = Assert.Single(listener.Activities, activity => activity.OperationName == JsEngineTelemetry.ParseActivityName);
        var compile = Assert.Single(listener.Activities, activity => activity.OperationName == JsEngineTelemetry.CompileActivityName);
        Assert.Equal(execute.SpanId, parse.ParentSpanId);
        Assert.Equal(execute.SpanId, compile.ParentSpanId);
        Assert.Equal("script", parse.GetTagItem("js.code.kind"));
        Assert.Equal("script.js", compile.GetTagItem("js.source.url"));
        Assert.HasCount(3, listener.Activities);
    }

    [Fact]
    public void Telemetry_PreparedScript_TracesTheCompilationOnce()
    {
        using var listener = CreateTelemetryListener();
        using var engine = new JsEngine();
        var realm = engine.CreateRealm();

        var script = JsPreparedScript.Parse("40 + 2", "prepared.js");
        Assert.HasCount(2, listener.Activities);

        Assert.Equal(42, realm.Execute(script).AsNumber());
        Assert.Equal(42, realm.Execute(script).AsNumber());

        Assert.Single(listener.Activities, activity => activity.OperationName == JsEngineTelemetry.ParseActivityName);
        Assert.Single(listener.Activities, activity => activity.OperationName == JsEngineTelemetry.CompileActivityName);
        var executions = listener.Activities.Where(activity => activity.OperationName == JsEngineTelemetry.ScriptExecuteActivityName).ToArray();
        Assert.HasCount(2, executions);
        Assert.All(executions, execution => Assert.Equal("prepared.js", execution.GetTagItem("js.source.url")));
    }

    [Fact]
    public void Telemetry_SyntaxError_SetsTheErrorStatus()
    {
        using var listener = CreateTelemetryListener();
        using var engine = new JsEngine();
        var realm = engine.CreateRealm();

        Assert.Throws<JsException>(() => realm.Execute("let let = 1;", "invalid.js"));

        var parse = Assert.Single(listener.Activities, activity => activity.OperationName == JsEngineTelemetry.ParseActivityName);
        Assert.Equal(ActivityStatusCode.Error, parse.Status);
        Assert.Equal(typeof(JsSyntaxErrorException).FullName, parse.GetTagItem("error.type"));
        Assert.Contains(parse.Events, activityEvent => activityEvent.Name == "exception");

        var execute = Assert.Single(listener.Activities, activity => activity.OperationName == JsEngineTelemetry.ScriptExecuteActivityName);
        Assert.Equal(ActivityStatusCode.Error, execute.Status);
        Assert.Equal(typeof(JsException).FullName, execute.GetTagItem("error.type"));
        Assert.DoesNotContain(listener.Activities, activity => activity.OperationName == JsEngineTelemetry.CompileActivityName);
    }

    [Fact]
    public void Telemetry_Termination_SetsTheReason()
    {
        using var listener = CreateTelemetryListener();
        using var engine = new JsEngine(new JsEngineOptions { MaxStatements = 1000 });
        var realm = engine.CreateRealm();

        Assert.Throws<JsTerminationException>(() => realm.Execute("for (;;) {}"));

        var execute = Assert.Single(listener.Activities, activity => activity.OperationName == JsEngineTelemetry.ScriptExecuteActivityName);
        Assert.Equal(ActivityStatusCode.Error, execute.Status);
        Assert.Equal(typeof(JsTerminationException).FullName, execute.GetTagItem("error.type"));
        Assert.Equal("statement_limit", execute.GetTagItem("js.termination.reason"));
    }

    [Fact]
    public void Telemetry_Modules_TracesParseLinkAndEvaluate()
    {
        using var listener = CreateTelemetryListener();
        using var engine = new JsEngine();
        var realm = engine.CreateRealm();

        var module = realm.ParseModule("export const a = 1;", "module.js");
        module.LoadRequestedModules();
        engine.RunJobs();
        module.Link();
        module.Evaluate();
        engine.RunJobs();

        var parse = Assert.Single(listener.Activities, activity => activity.OperationName == JsEngineTelemetry.ParseActivityName);
        Assert.Equal("module", parse.GetTagItem("js.code.kind"));
        Assert.Equal("module.js", parse.GetTagItem("js.source.url"));
        Assert.Single(listener.Activities, activity => activity.OperationName == JsEngineTelemetry.CompileActivityName);
        var link = Assert.Single(listener.Activities, activity => activity.OperationName == JsEngineTelemetry.ModuleLinkActivityName);
        Assert.Equal("module.js", link.GetTagItem("js.source.url"));
        var evaluate = Assert.Single(listener.Activities, activity => activity.OperationName == JsEngineTelemetry.ModuleEvaluateActivityName);
        Assert.Equal("module.js", evaluate.GetTagItem("js.source.url"));
        Assert.Equal(ActivityStatusCode.Unset, evaluate.Status);
    }

    [Fact]
    public void Telemetry_ModuleEvaluationError_SetsTheErrorStatus()
    {
        using var listener = CreateTelemetryListener();
        using var engine = new JsEngine();
        var realm = engine.CreateRealm();

        var module = realm.ParseModule("throw new Error('boom');", "failing.js");
        module.LoadRequestedModules();
        engine.RunJobs();
        module.Link();
        module.Evaluate();
        engine.RunJobs();

        Assert.True(module.HasEvaluationError);
        var evaluate = Assert.Single(listener.Activities, activity => activity.OperationName == JsEngineTelemetry.ModuleEvaluateActivityName);
        Assert.Equal(ActivityStatusCode.Error, evaluate.Status);
        Assert.Equal("Error: boom", evaluate.StatusDescription);
        Assert.Equal(typeof(JsException).FullName, evaluate.GetTagItem("error.type"));
        var exceptionEvent = Assert.Single(evaluate.Events, activityEvent => activityEvent.Name == "exception");
        Assert.Contains(exceptionEvent.Tags, tag => tag.Key == "exception.message" && (string?)tag.Value == "Error: boom");
        Assert.Contains(exceptionEvent.Tags, tag => tag.Key == "exception.stacktrace" && tag.Value is string stack && stack.Contains("failing.js", StringComparison.Ordinal));
    }

    [Fact]
    public void Telemetry_EvalAndFunctions_AreNotTraced()
    {
        using var listener = CreateTelemetryListener();
        using var engine = new JsEngine();
        var realm = engine.CreateRealm();

        Assert.Equal(6, realm.Execute("function f() { return eval('1 + 2') + new Function('return 3')(); } f()").AsNumber());

        Assert.HasCount(3, listener.Activities);
    }

    [Fact]
    public void Telemetry_Metrics_MeasureEachKindOfCode()
    {
        // The measurements are recorded on the thread that runs the code: the other tests run on other threads
        var threadId = Environment.CurrentManagedThreadId;
        var durations = new ConcurrentQueue<(string Instrument, string? Kind)>();
        var terminations = new ConcurrentQueue<string?>();
        using var meterListener = new MeterListener
        {
            InstrumentPublished = (instrument, listener) =>
            {
                if (instrument.Meter.Name == JsEngineTelemetry.MeterName)
                {
                    listener.EnableMeasurementEvents(instrument);
                }
            },
        };
        meterListener.SetMeasurementEventCallback<double>((instrument, _, tags, _) =>
        {
            if (Environment.CurrentManagedThreadId == threadId)
            {
                durations.Enqueue((instrument.Name, GetTag(tags, "js.code.kind")));
            }
        });
        meterListener.SetMeasurementEventCallback<long>((_, _, tags, _) =>
        {
            if (Environment.CurrentManagedThreadId == threadId)
            {
                terminations.Enqueue(GetTag(tags, "js.termination.reason"));
            }
        });
        meterListener.Start();

        using (var engine = new JsEngine())
        {
            var realm = engine.CreateRealm();
            realm.Execute("function f() { return eval('1 + 2') + new Function('return 3')(); } f()");
            var module = realm.ParseModule("export const a = 1;");
            module.LoadRequestedModules();
            engine.RunJobs();
            module.Link();
            module.Evaluate();
            engine.RunJobs();
        }

        using (var engine = new JsEngine(new JsEngineOptions { MaxStatements = 1000 }))
        {
            Assert.Throws<JsTerminationException>(() => engine.CreateRealm().Execute("for (;;) {}"));
        }

        using (var engine = new JsEngine(new JsEngineOptions { RegExpTimeout = TimeSpan.FromTicks(1) }))
        {
            var exception = Assert.Throws<JsTerminationException>(() => engine.CreateRealm().Execute("/^(a+)+$/.test('a'.repeat(40) + 'b')"));
            Assert.Equal(JsTerminationReason.Timeout, exception.Reason);
        }

        using (var engine = new JsEngine(new JsEngineOptions { CompilationThreshold = 1 }))
        {
            Assert.Equal(10, engine.CreateRealm().Execute("function g(x) { return x + 1; } let sum = 0; for (let i = 0; i < 4; i++) sum += g(i); sum").AsNumber());
        }

        Assert.Contains((JsEngineTelemetry.CompileDurationName, "jit"), durations);

        foreach (var kind in new[] { "script", "module", "eval", "function", "lazy_function" })
        {
            Assert.Contains((JsEngineTelemetry.ParseDurationName, kind), durations);
            Assert.Contains((JsEngineTelemetry.CompileDurationName, kind), durations);
        }

        Assert.Contains((JsEngineTelemetry.ExecutionDurationName, "script"), durations);
        Assert.Contains((JsEngineTelemetry.ExecutionDurationName, "module"), durations);
        Assert.Contains("statement_limit", terminations);
        Assert.Contains("timeout", terminations);

        static string? GetTag(ReadOnlySpan<KeyValuePair<string, object?>> tags, string name)
        {
            foreach (var tag in tags)
            {
                if (tag.Key == name)
                    return tag.Value as string;
            }

            return null;
        }
    }

    private static Meziantou.Framework.Diagnostics.ScopedActivityListener CreateTelemetryListener()
        => new(new Meziantou.Framework.Diagnostics.ScopedActivityListenerOptions { SourceNames = [JsEngineTelemetry.ActivitySourceName] });

    [Fact]
    public void Documentation_Cancellation()
    {
        #region JavaScriptEngine_Cancellation
        using var cancellation = new CancellationTokenSource();
        using var engine = new JsEngine(new JsEngineOptions { CancellationToken = cancellation.Token });
        var realm = engine.CreateRealm();
        using (engine.Enter())
        {
            realm.GlobalObject.SetProperty("processItem", realm.CreateFunction("processItem", 1, (_, arguments) =>
            {
                if (engine.ToNumber(arguments[0]) >= 3)
                {
                    cancellation.Cancel(); // e.g. the user clicked Cancel, from another thread
                }

                // A .NET function that works for a long time checks the limits and the cancellation itself
                engine.CheckInterrupt();
                return JsValue.Undefined;
            }));
        }

        var exception = Assert.Throws<JsTerminationException>(() => realm.Execute("for (let i = 0; ; i++) processItem(i);"));
        Assert.Equal(JsTerminationReason.Canceled, exception.Reason);
        #endregion
    }

    [Fact]
    public void Documentation_ExecutionScope()
    {
        #region JavaScriptEngine_ExecutionScope
        // One engine serves several requests: its options apply to every entry
        using var engine = new JsEngine(new JsEngineOptions { MaxStatements = 1_000_000 });
        var realm = engine.CreateRealm();

        // A request gets its own token and budget, shared by the script and by the jobs it enqueues
        using var requestAborted = new CancellationTokenSource();
        var exception = Assert.Throws<JsTerminationException>(() =>
        {
            using var scope = engine.EnterExecutionScope(new JsExecutionLimits
            {
                CancellationToken = requestAborted.Token,
                Timeout = TimeSpan.FromSeconds(5),
                MaxStatements = 10_000,
            });

            realm.Execute("function tick() { Promise.resolve().then(tick); } tick();");
            engine.RunJobs(); // the jobs keep enqueuing jobs: the limits of the scope stop the drain
        });
        Assert.Equal(JsTerminationReason.StatementLimit, exception.Reason);

        // The next request starts with a new budget
        Assert.Equal(2, realm.Execute("1 + 1").AsNumber());
        #endregion
    }

    [Fact]
    public void Documentation_NoStringCompilation()
    {
        #region JavaScriptEngine_NoStringCompilation
        using var engine = new JsEngine(new JsEngineOptions { Host = new NoStringCompilationHost() });
        var realm = engine.CreateRealm();

        Assert.Equal("EvalError,EvalError", realm.Execute("""
            const errors = [];
            try { eval('1 + 1'); } catch (e) { errors.push(e.name); }
            try { new Function('return 1'); } catch (e) { errors.push(e.name); }
            errors.join()
            """).AsString());
        #endregion
    }

    [Fact]
    public void Documentation_Locale()
    {
        #region JavaScriptEngine_Locale
        using var engine = new JsEngine(new JsEngineOptions { DefaultLocale = "de-DE", TimeZone = "Europe/Berlin" });
        var realm = engine.CreateRealm();

        // The default locale and time zone of the scripts
        Assert.Equal("1.234,5", realm.Execute("(1234.5).toLocaleString()").AsString());
        Assert.Equal("29.10.2026, 13:00:00", realm.Execute("new Date(Date.UTC(2026, 9, 29, 12)).toLocaleString()").AsString());
        Assert.Equal("de-DE|Europe/Berlin", realm.Execute("const options = new Intl.DateTimeFormat().resolvedOptions(); `${options.locale}|${options.timeZone}`").AsString());

        // The scripts can ask for another locale or time zone
        Assert.Equal("1,234.5", realm.Execute("new Intl.NumberFormat('en-US').format(1234.5)").AsString());
        Assert.Equal("29 octobre 2026", realm.Execute("new Date(Date.UTC(2026, 9, 29, 12)).toLocaleDateString('fr-FR', { dateStyle: 'long', timeZone: 'UTC' })").AsString());
        #endregion
    }

    [Fact]
    public void Documentation_IntlWarmUp()
    {
        #region JavaScriptEngine_IntlWarmUp
        // At startup: load the data of the locales that the scripts will use, for every engine of the process
        using (var warmUp = new JsEngine())
        {
            warmUp.CreateRealm().Execute("""
                for (const locale of ['en', 'fr', 'zh']) {
                  new Intl.Collator(locale).compare('a', 'b');
                  new Intl.NumberFormat(locale).format(1);
                  new Intl.DateTimeFormat(locale).format(0);
                }
                """);
        }

        // Later: the engines of the requests reuse the data
        using var engine = new JsEngine();
        Assert.Equal("a,b,c", engine.CreateRealm().Execute("['c', 'a', 'b'].sort(new Intl.Collator('fr').compare).join()").AsString());
        #endregion
    }

    [Fact]
    public void Documentation_Clock()
    {
        #region JavaScriptEngine_Clock
        using var engine = new JsEngine(new JsEngineOptions
        {
            TimeProvider = new FixedTimeProvider(new DateTimeOffset(2026, 10, 29, 23, 30, 0, TimeSpan.Zero)),
            TimeZone = "Asia/Tokyo",
        });
        var realm = engine.CreateRealm();

        Assert.Equal("2026-10-29T23:30:00.000Z", realm.Execute("new Date().toISOString()").AsString());
        Assert.Equal("2026-10-30", realm.Execute("Temporal.Now.plainDateISO().toString()").AsString());
        Assert.Equal(8, realm.Execute("new Date().getHours()").AsNumber());
        #endregion
    }

    [Fact]
    public void Documentation_CustomTimeZone()
    {
        #region JavaScriptEngine_CustomTimeZone
        // A time zone that is not in the IANA database: +05:00, and +06:00 from the last Sunday of March to the last Sunday of October
        var rule = TimeZoneInfo.AdjustmentRule.CreateAdjustmentRule(
            DateTime.MinValue.Date,
            DateTime.MaxValue.Date,
            TimeSpan.FromHours(1),
            TimeZoneInfo.TransitionTime.CreateFloatingDateRule(new DateTime(1, 1, 1, 2, 0, 0), month: 3, week: 5, DayOfWeek.Sunday),
            TimeZoneInfo.TransitionTime.CreateFloatingDateRule(new DateTime(1, 1, 1, 3, 0, 0), month: 10, week: 5, DayOfWeek.Sunday));
        var timeZone = TimeZoneInfo.CreateCustomTimeZone("Test/Zone", TimeSpan.FromHours(5), "Test zone", "Test standard time", "Test daylight time", [rule]);

        using var engine = new JsEngine(new JsEngineOptions
        {
            TimeProvider = new FixedTimeProvider(new DateTimeOffset(2026, 7, 1, 12, 0, 0, TimeSpan.Zero), timeZone),
        });
        var realm = engine.CreateRealm();

        Assert.Equal(18, realm.Execute("new Date().getHours()").AsNumber());
        Assert.Equal(-300, realm.Execute("new Date(2026, 0, 1).getTimezoneOffset()").AsNumber());
        Assert.Equal("Test/Zone", realm.Execute("Temporal.Now.timeZoneId()").AsString());
        #endregion
    }

    /// <summary>Loads the modules from a dictionary: the specifiers are the keys (e.g. <c>./math.js</c> is <c>math.js</c>).</summary>
    private sealed class DictionaryModuleLoader(Dictionary<string, string> files) : JsModuleLoader
    {
        private readonly Dictionary<string, JsModule> _modules = new(StringComparer.Ordinal);

        protected internal override void LoadImportedModule(JsModuleLoadRequest request)
        {
            var name = request.Specifier.StartsWith("./", StringComparison.Ordinal) ? request.Specifier[2..] : request.Specifier;
            if (!files.TryGetValue(name, out var code))
            {
                request.Fail("Cannot find the module '" + request.Specifier + "'");
                return;
            }

            if (!_modules.TryGetValue(name, out var module))
            {
                module = request.Realm.ParseModule(code, name);
                _modules[name] = module;
            }

            request.Complete(module);
        }
    }

    private static T RunWithSmallStack<T>(Func<T> action)
    {
        T result = default!;
        Exception? exception = null;
        var thread = new Thread(() =>
        {
            try
            {
                result = action();
            }
            catch (Exception ex)
            {
                exception = ex;
            }
        }, maxStackSize: 512 * 1024);
        thread.Start();
        thread.Join();
        if (exception is not null)
            throw new InvalidOperationException("The action failed: " + exception, exception);

        return result;
    }

    /// <summary>Loads modules generated from their name, during the request or when the jobs run.</summary>
    private sealed class GeneratedModuleLoader(Func<string, string> getSource, bool completesDuringCall, int maxCount = int.MaxValue) : JsModuleLoader
    {
        private readonly Queue<JsModuleLoadRequest> _requests = [];

        public Dictionary<string, JsModule> Modules { get; } = new(StringComparer.Ordinal);

        public List<string> Log { get; } = [];

        protected internal override void LoadImportedModule(JsModuleLoadRequest request)
        {
            Log.Add(request.ReferrerUrl + ">" + request.Specifier);
            if (completesDuringCall)
            {
                Complete(request);
                return;
            }

            _requests.Enqueue(request);
            if (_requests.Count == 1)
            {
                request.Realm.Engine.EnqueueJob(CompleteRequests);
            }
        }

        private void CompleteRequests()
        {
            while (_requests.TryPeek(out var request))
            {
                Complete(request);
                _requests.Dequeue();
            }
        }

        private void Complete(JsModuleLoadRequest request)
        {
            if (!Modules.TryGetValue(request.Specifier, out var module))
            {
                module = request.Realm.ParseModule(Modules.Count < maxCount ? getSource(request.Specifier) : "export let x = 1;", request.Specifier);
                Modules.Add(request.Specifier, module);
            }

            request.Complete(module);
        }
    }

    private sealed class DelegateDebugger(Action<JsDebugEvent> onStatement) : JsDebugger
    {
        protected internal override void OnStatement(JsDebugEvent debugEvent) => onStatement(debugEvent);
    }

    private sealed class DelegateModuleLoader(Action<JsModuleLoadRequest> load) : JsModuleLoader
    {
        protected internal override void LoadImportedModule(JsModuleLoadRequest request) => load(request);
    }

    private sealed class UppercaseHostObject(JsObject prototype, object target) : JsHostObject(prototype, target)
    {
        protected override bool GetOwnPropertyCore(JsPropertyKey key, out JsPropertyDescriptor descriptor)
        {
            if (key.IsString && key.AsString() == "name")
            {
                descriptor = JsPropertyDescriptor.Data("NAME", writable: false, enumerable: false, configurable: true);
                return true;
            }

            return base.GetOwnPropertyCore(key, out descriptor);
        }
    }

    private sealed class IndexedListHostObject : JsHostObject
    {
        private readonly List<string> _items;

        public IndexedListHostObject(JsObject prototype, List<string> items)
            : base(prototype)
        {
            _items = items;
            HasOrdinaryNonIndexProperties = true;
        }

        public int NonIndexCalls { get; private set; }

        public bool ReadsIndexedValues { get; init; }

        public int IndexedValueReads { get; private set; }

        protected override bool TryGetIndexedValueCore(uint index, out JsValue value)
        {
            if (ReadsIndexedValues && index < _items.Count)
            {
                IndexedValueReads++;
                value = _items[(int)index];
                return true;
            }

            return base.TryGetIndexedValueCore(index, out value);
        }

        protected override bool GetOwnPropertyCore(JsPropertyKey key, out JsPropertyDescriptor descriptor)
        {
            if (!key.TryGetArrayIndex(out var index))
            {
                NonIndexCalls++;
                return base.GetOwnPropertyCore(key, out descriptor);
            }

            if (index < _items.Count)
            {
                descriptor = JsPropertyDescriptor.Data(_items[(int)index], writable: false, enumerable: true, configurable: true);
                return true;
            }

            descriptor = default;
            return false;
        }

        protected override bool DefineOwnPropertyCore(JsPropertyKey key, in JsPropertyDescriptor descriptor)
        {
            if (key.TryGetArrayIndex(out _))
                return false;

            NonIndexCalls++;
            return base.DefineOwnPropertyCore(key, descriptor);
        }

        protected override bool DeleteCore(JsPropertyKey key)
        {
            if (key.TryGetArrayIndex(out var index))
                return index >= _items.Count;

            NonIndexCalls++;
            return base.DeleteCore(key);
        }
    }

    private sealed class CallableHostObject(JsObject prototype) : JsHostObject(prototype)
    {
        protected override JsValue CallCore(JsValue thisValue, ReadOnlySpan<JsValue> arguments) => "called " + arguments.Length.ToString(System.Globalization.CultureInfo.InvariantCulture);
    }

    private sealed class TrustedCodeHost : JsHost
    {
        public override string? GetCodeForEval(JsEngine engine, JsValue argument)
        {
            if (argument.TryGetObject() is { } obj && obj.TryGetOwnProperty("trustedCode", out var descriptor))
                return descriptor.Value.AsString();

            return base.GetCodeForEval(engine, argument);
        }
    }

    private sealed class RecordingHost : JsHost
    {
        public List<JsPromiseRejectionOperation> Rejections { get; } = [];

        public List<JsRealm?> RejectionRealms { get; } = [];

        public List<string> Compilations { get; } = [];

        public int Callbacks { get; private set; }

        public override void PromiseRejectionTracker(JsEngine engine, JsObject promise, JsPromiseRejectionOperation operation)
        {
            Rejections.Add(operation);
            RejectionRealms.Add(engine.CurrentRealm);
        }

        public override void EnsureCanCompileStrings(JsEngine engine, JsRealm realm, IReadOnlyList<string> parameterStrings, string bodyString, string codeString, JsCompilationType compilationType, IReadOnlyList<JsValue> parameterArgs, JsValue bodyArg)
            => Compilations.Add(compilationType + "|" + bodyString);

        public override JsValue CallJobCallback(JsEngine engine, in JsJobCallback jobCallback, JsValue thisValue, ReadOnlySpan<JsValue> arguments)
        {
            Callbacks++;
            return base.CallJobCallback(engine, jobCallback, thisValue, arguments);
        }
    }
}
