namespace Meziantou.Framework.JavaScriptEngine.Benchmarks;

/// <summary>The scripts of the benchmarks: each defines a function <c>run()</c> called by the benchmark.</summary>
internal static class Workloads
{
    public static IReadOnlyDictionary<string, string> All { get; } = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["Loop"] = "function run() { let s = 0; for (let i = 0; i < 100000; i++) { s += i % 7; } return s; }",
        ["Bitwise"] = "function run() { let h = 0; for (let i = 0; i < 100000; i++) { h = (h * 31 + i) | 0; h ^= h >>> 7; h = (h << 3) & 0x7fffffff; } return h; }",
        ["Calls"] = "function fib(n) { return n < 2 ? n : fib(n - 1) + fib(n - 2); } function run() { return fib(20); }",
        ["Properties"] = """
            function run() {
              const o = { a: 1, b: 2, c: 3, d: 4 };
              let s = 0;
              for (let i = 0; i < 20000; i++) { o.a = o.b + o.c; o.d = o.a - 1; s += o.d; }
              return s;
            }
            """,
        ["Allocation"] = "function run() { const items = []; for (let i = 0; i < 10000; i++) { items.push({ x: i, y: i * 2, name: 'p' + i }); } return items.length; }",
        ["ArrayMethods"] = """
            const data = Array.from({ length: 5000 }, (_, i) => i);
            function run() { return data.map(x => x * 2).filter(x => x % 3 === 0).reduce((a, b) => a + b, 0); }
            """,
        ["Strings"] = """
            function run() {
              let s = '';
              for (let i = 0; i < 5000; i++) { s += String.fromCharCode(97 + (i % 26)); }
              const parts = [];
              for (let i = 0; i < 2000; i++) { parts.push(s.slice(i, i + 5).toUpperCase()); }
              return parts.join(',').length + s.indexOf('xyz') + s.split('a').length;
            }
            """,
        ["Classes"] = """
            class Vector { constructor(x, y) { this.x = x; this.y = y; } add(o) { return new Vector(this.x + o.x, this.y + o.y); } get length() { return Math.sqrt(this.x * this.x + this.y * this.y); } }
            function run() { let v = new Vector(0, 0); const d = new Vector(1, 2); for (let i = 0; i < 10000; i++) { v = v.add(d); } return v.length; }
            """,
        ["OptionalChaining"] = """
            const objects = [{ a: { b: { c: 1 } } }, { a: null }, { a: { b: { c: 2 } } }, { a: { b: undefined } }];
            function run() {
              let s = 0;
              for (let i = 0; i < 20000; i++) {
                const o = objects[i & 3];
                s += o?.a?.b?.c ?? 0;
                s += o.x ?? 1;
              }
              return s;
            }
            """,
        ["PrivateFields"] = """
            class Counter {
              #count = 0;
              #step = 1;
              run(n) { for (let i = 0; i < n; i++) { this.#count = this.#count + this.#step; } return this.#count; }
            }
            const counter = new Counter();
            function run() { return counter.run(20000); }
            """,
        ["InstanceOf"] = """
            class Shape {} class Circle extends Shape {} class Square extends Shape {}
            const shapes = [new Circle(), new Square(), {}, new Shape()];
            function run() { let n = 0; for (let i = 0; i < 20000; i++) { const s = shapes[i & 3]; if (s instanceof Shape) n++; if (s instanceof Circle) n += 2; } return n; }
            """,
        ["Json"] = """
            const text = JSON.stringify(Array.from({ length: 500 }, (_, i) => ({ id: i, name: 'item ' + i, tags: ['a', 'b'], nested: { value: i / 3 } })));
            function run() { return JSON.stringify(JSON.parse(text)).length; }
            """,
        ["JsonParse"] = """
            const text = JSON.stringify(Array.from({ length: 10000 }, (_, i) => ({ a: i, b: 'x' + i, c: [1.5, true, null] })));
            function run() { return JSON.parse(text).length; }
            """,
        ["JsonStringify"] = """
            const data = Array.from({ length: 10000 }, (_, i) => ({ a: i, b: 'x' + i, c: [1.5, true, null] }));
            function run() { return JSON.stringify(data).length; }
            """,
        ["RegExp"] = """
            const lines = Array.from({ length: 1000 }, (_, i) => i % 3 === 0 ? 'user' + i + '@example.com' : 'not an email ' + i);
            function run() { let n = 0; const re = /^[\w.+-]+@[\w-]+\.[\w.]+$/; for (const line of lines) { if (re.test(line)) n++; } return n + 'a-b_c d'.replace(/[-_ ]/g, '').length; }
            """,
        ["ReplaceAllHtml"] = """
            const texts = Array.from({ length: 2000 }, (_, i) => `<p class="item">Item ${i} & "more" <b>text</b> of the line</p>`);
            function escape(text) { return text.replaceAll('&', '&amp;').replaceAll('<', '&lt;').replaceAll('>', '&gt;').replaceAll('"', '&quot;'); }
            function run() { let n = 0; for (const text of texts) { n += escape(text).length + text.replaceAll(' ', '_').length + text.replaceAll('\t', ' ').length; } return n; }
            """,
        ["RegExpTrailingAnchor"] = """
            const spaces = ' '.repeat(20000) + 'x';
            const words = 'word '.repeat(4000) + '!';
            function run() { return [/\s+$/.test(spaces), /[a-z]+\d$/.test(words), /\s*;$/m.test(spaces)].join(); }
            """,
        ["RegExpSearch"] = """
            const text = 'lorem ipsum dolor sit amet '.repeat(40000) + 'Needle 42';
            function run() { return [/[#@]/.test(text), /needle/i.test(text), /Needle \d+/.test(text), /NEEDLE/iu.test(text)].join(); }
            """,
        ["RegExpThroughput"] = """
            const text = 'lorem ipsum dolor sit amet, consectetur 12345 adipiscing; "quoted text" elit. '.repeat(2000);
            const re = /[0-9]{3}-[0-9]{4}/;
            const samples = ['call 555-1234 now', 'no number here at all', 'x'];
            function run() {
              let n = 0;
              for (let i = 0; i < 3000; i++) if (re.test(samples[i % 3])) n++;
              n += text.match(/\w+/g).length + text.match(/"[^"]*"/g).length;
              n += text.replace(/\s+/g, ' ').length + text.split(/[,;]\s*/).length;
              for (const m of text.matchAll(/([a-z]+) ([a-z]+)/g)) n += m[1].length;
              return n;
            }
            """,
        ["Closures"] = """
            function counter() { let c = 0; return { inc: () => ++c, get: () => c }; }
            function run() { const counters = []; for (let i = 0; i < 1000; i++) counters.push(counter()); let s = 0; for (const c of counters) { c.inc(); c.inc(); s += c.get(); } return s; }
            """,
        ["MapSet"] = """
            function run() { const m = new Map(); const s = new Set(); for (let i = 0; i < 5000; i++) { m.set('k' + i, i); s.add(i % 100); } let t = 0; for (const [k, v] of m) t += v; return t + s.size; }
            """,
        // Map.set, Map.get and Set.has with small-integer keys (the hash of a double is the same in its low bits), and
        // with large-integer and string keys for comparison. The keys are used in insertion order, or shuffled (then the
        // order of the buckets does not follow the order of the entries)
        ["MapIntKeys300"] = KeyedCollectionScript("i", 300, 80, shuffle: false),
        ["MapIntKeys1000"] = KeyedCollectionScript("i", 1000, 24, shuffle: false),
        ["MapIntKeys8000"] = KeyedCollectionScript("i", 8000, 3, shuffle: false),
        ["MapIntKeys8000Shuffled"] = KeyedCollectionScript("i", 8000, 3, shuffle: true),
        ["MapIntKeysLarge"] = KeyedCollectionScript("1e12 + i * 7919", 1000, 24, shuffle: false),
        ["MapIntKeysString"] = KeyedCollectionScript("'k' + i", 1000, 24, shuffle: false),
        ["Polymorphic"] = """
            class Shape { area() { return this.w * this.h; } }
            class Rect extends Shape { constructor(i) { super(); this.w = i; this.h = 2; } }
            class Square extends Shape { constructor(i) { super(); this.kind = 1; this.w = i; this.h = i; } }
            const items = Array.from({ length: 900 }, (_, i) => i % 3 === 0 ? new Rect(i) : i % 3 === 1 ? new Square(i) : { tag: 'p', w: i, h: 3, area() { return this.w + this.h; } });
            function run() { let s = 0; for (let j = 0; j < 20; j++) { for (const o of items) { s += o.w + o.area(); o.h = o.h; } } return s; }
            """,
        ["Setters"] = """
            class Point { constructor() { this._x = 0; } get x() { return this._x; } set x(value) { this._x = value; } }
            const p = new Point();
            function run() { for (let i = 0; i < 100000; i++) { p.x = i; } return p._x; }
            """,
        ["SettersPrototype"] = """
            const proto = { set x(value) { this._x = value; } };
            const o = Object.create(proto); o._x = 0;
            function run() { for (let i = 0; i < 100000; i++) { o.x = i; } return o._x; }
            """,
        ["SettersPolymorphic"] = """
            class A { constructor() { this._x = 0; } set x(value) { this._x = value; } }
            class B extends A { constructor() { super(); this.b = 1; } }
            class C { constructor() { this._x = 0; } set x(value) { this._x = value + 1; } }
            const own = { _x: 0 }; Object.defineProperty(own, 'x', { set(value) { this._x = value; } });
            const items = [new A(), new B(), new C(), own];
            function run() { let s = 0; for (let i = 0; i < 25000; i++) { for (const o of items) { o.x = i; } } for (const o of items) { s += o._x; } return s; }
            """,
        ["Megamorphic"] = """
            const items = Array.from({ length: 1200 }, (_, i) => { const o = {}; o['p' + (i % 24)] = i; o.value = i; o.next = null; return o; });
            function run() { let s = 0; for (let j = 0; j < 20; j++) { for (const o of items) { s += o.value; o.next = o; } } return s; }
            """,
        ["LargeArrays"] = """
            function run() {
              const numbers = []; for (let i = 0; i < 200000; i++) numbers.push(i);
              const objects = []; for (let i = 0; i < 50000; i++) objects.push({ i });
              return numbers.length + objects.length + numbers.map(x => x + 1).length;
            }
            """,
        ["NumberToString"] = """
            function run() {
              let s = 0;
              for (let i = 0; i < 20000; i++) { s += String(i * 1.5).length + ('a' + i * 0.1).length + `${i * 1e-9}`.length + String(i % 1000).length; }
              return s;
            }
            """,
        ["BigIntConversions"] = """
            const big = (1n << 200000n) - 12345n;
            const hex = big.toString(16);
            const decimal = big.toString();
            function run() {
              return big.toString(16).length + big.toString(10).length + big.toString(7).length
                + Number(BigInt('0x' + hex) % 1000n) + Number(BigInt(decimal) % 1000n);
            }
            """,
        ["SparseArrayWrites"] = """
            function run() {
              const items = [];
              items[200000] = 0;
              let s = 0;
              for (let i = 0; i < 20000; i++) { items[(i * 7919) % 200000] = i; }
              for (let i = 0; i < 200000; i += 97) { s += items[i] ?? 1; }
              return s + Object.keys(items).length;
            }
            """,
        // A reverse index built in a sparse array (consecutive runs of keys), read for the keys of a range, most of them
        // missing (the encoders of the encoding tests of web-platform-tests)
        ["SparseArrayLookups"] = """
            const reverse = [];
            for (let i = 0; i < 11000; i++) { reverse[0xAC00 + i] = i; }
            for (let i = 0; i < 6000; i++) { reverse[0x4E00 + i * 3] = 11000 + i; }
            function run() {
              let s = 0;
              for (let cp = 0x3000; cp < 0xD800; cp++) { s += reverse[cp] ?? 1; }
              return s;
            }
            """,
        ["DictionarySlidingWindow"] = """
            function run() {
              const cache = {};
              let s = 0;
              for (let i = 0; i < 20000; i++) {
                cache['k' + i] = i;
                if (i >= 64) { delete cache['k' + (i - 64)]; }
                s += cache['k' + (i >> 1)] ?? 0;
              }
              return s + Object.keys(cache).length;
            }
            """,
        ["SpreadRest"] = """
            const values = Array.from({ length: 64 }, (_, i) => i);
            function sum(...items) { let s = 0; for (const v of items) s += v; return s; }
            function run() { let s = 0; for (let i = 0; i < 2000; i++) { s += Math.max(...values) + sum(...values, i); } return s; }
            """,
        ["ObjectAssign"] = """
            const defaults = { host: 'localhost', port: 80, secure: false, timeout: 1000, retries: 3, verbose: false, [Symbol.for('id')]: 1 };
            function run() {
              let s = 0;
              for (let i = 0; i < 5000; i++) {
                const options = Object.assign({}, defaults, { port: i, timeout: i * 2 });
                s += options.port + options.retries + options.timeout;
              }
              return s;
            }
            """,
        ["ObjectSpread"] = """
            function reducer(state, action) {
              switch (action.type) {
                case 'increment': return { ...state, count: state.count + action.by };
                case 'rename': return { ...state, name: action.name };
                default: return state;
              }
            }
            const actions = [{ type: 'increment', by: 2 }, { type: 'rename', name: 'n' }, { type: 'noop' }];
            function run() {
              let state = { count: 0, name: '', items: null, enabled: true, mode: 'a', version: 1 };
              let s = 0;
              for (let i = 0; i < 5000; i++) {
                state = reducer(state, actions[i % 3]);
                const { count, ...rest } = state;
                s += count + rest.version;
              }
              return s;
            }
            """,
        ["ArgumentsApply"] = """
            function total() { let s = 0; for (let i = 0; i < arguments.length; i++) s += arguments[i]; return s; }
            function forward() { return total.apply(null, arguments); }
            function run() { let s = 0; for (let i = 0; i < 20000; i++) { s += forward(i, 1, 2, 3); } return s; }
            """,
        ["ErrorsWithMessages"] = """
            function parse(value) { if (value % 3 === 0) throw new TypeError('Invalid value ' + value); return value; }
            function run() { let s = 0; for (let i = 0; i < 5000; i++) { try { s += parse(i); } catch (e) { s += e.message.length; } } return s; }
            """,
        ["StringAppendIndex"] = """
            function run() {
              let text = '';
              for (let i = 0; i < 20000; i++) { text += String.fromCharCode(97 + (i % 26)); }
              let s = 0;
              for (let i = 0; i < text.length; i++) { s += text.charCodeAt(i) + (text[i] === 'z' ? 1 : 0); }
              return s;
            }
            """,
        ["RegExpExec"] = """
            const text = Array.from({ length: 2000 }, (_, i) => `line ${i}: status=${i % 5 === 0 ? 'error' : 'ok'} id=${i * 31}`).join('\n');
            function run() {
              let s = 0;
              const re = /status=error id=(\d+)/g;
              let match;
              while ((match = re.exec(text)) !== null) { s += match[1].length; }
              return s + text.search(/id=6199\b/) + text.replace(/ok/g, 'OK').length;
            }
            """,
        ["RegExpExecResult"] = """
            const source = 'let total = (price * 1.2) + tax; if (total > 100) { total = total - 10; }\n'.repeat(200);
            function run() {
              const re = /\s+|([A-Za-z_]\w*)|(\d+(?:\.\d+)?)|([{}()=;*+<>-])/y;
              let n = 0;
              let match;
              re.lastIndex = 0;
              while (re.lastIndex < source.length && (match = re.exec(source)) !== null) { if (match[1] !== undefined) n += match.index; }
              return n;
            }
            """,
        ["RegExpNamedGroups"] = """
            const dates = Array.from({ length: 2000 }, (_, i) => `${2000 + (i % 30)}-${1 + (i % 12)}-${1 + (i % 28)}`);
            function run() {
              const re = /(?<year>\d+)-(?<month>\d+)-(?<day>\d+)/;
              let n = 0;
              for (const date of dates) { const { year, month, day } = re.exec(date).groups; n += year.length + month.length + day.length; }
              return n;
            }
            """,
        ["LegacyDecoder"] = """
            const streams = Array.from({ length: 200 }, (_, i) => (0x81 + (i % 100)).toString(16).toUpperCase() + ' ' + (0x41 + (i % 150)).toString(16).toUpperCase());
            function decode(stream) {
              stream = stream.replace(/%/g, ' ');
              stream = stream.replace(/[\s]+/g, ' ').trim();
              const bytes = stream.split(' ');
              for (let i = 0; i < bytes.length; i++) bytes[i] = parseInt(bytes[i], 16);
              let out = '';
              while (bytes.length) out += String.fromCharCode(bytes.shift());
              return out;
            }
            function run() { let n = 0; for (const s of streams) n += decode(s).length; return n; }
            """,
        ["RegExpLiteral"] = """
            function run() { let n = 0; for (let i = 0; i < 20000; i++) { n += /[\s]+/g.lastIndex + /^[\w.+-]+@[\w-]+\.[\w.]+$/i.lastIndex + 1; } return n; }
            """,
        ["LoopCapture"] = """
            function run() { let sum = 0; for (let i = 0; i < 100000; i++) { if (i < 0) { let f = () => i; sum += f(); } else { sum += i; } } return sum; }
            """,
        ["ClosureCreate"] = """
            function run() {
              let s = 0;
              for (let i = 0; i < 30000; i++) {
                const f = function () { return 1; };
                const a = () => 2;
                const c = () => i;
                s += f() + a() + c();
              }
              return s;
            }
            """,
        ["Arguments"] = """
            function sum() { let s = 0; for (let i = 0; i < arguments.length; i++) s += arguments[i]; return s; }
            function run() { let s = 0; for (let i = 0; i < 50000; i++) s += sum(i, 1, 2); return s; }
            """,
        ["SpreadCall"] = """
            function add(a, b, c) { return a + b + c; }
            function run() { const values = [1, 2, 3]; let s = 0; for (let i = 0; i < 50000; i++) s += add(...values); return s; }
            """,
        ["GlobalStore"] = """
            var total = 0;
            var counter = 0;
            let lexical = 0;
            function run() { total = 0; lexical = 0; for (counter = 0; counter < 100000; counter++) { total += counter; lexical += 1; } return total + lexical; }
            """,
        ["Generators"] = """
            function* range(n) { for (let i = 0; i < n; i++) yield i; }
            function run() { let s = 0; for (const v of range(20000)) s += v; const it = range(20000); for (let r = it.next(); !r.done; r = it.next()) s += r.value; return s; }
            """,
        ["AsyncFunctions"] = """
            async function next(i) { return i + 1; }
            async function sum() { let n = 0; for (let i = 0; i < 1000; i++) { n += await next(i); n += await i; } return n; }
            function run() { sum(); return 1; }
            """,
        ["LeafFunctions"] = """
            const points = Array.from({ length: 1000 }, (_, i) => ({ x: i, y: (i * 7919) % 1009, get size() { return this.x * this.x + this.y * this.y; } }));
            function clamp(v, a, b) { if (v < a) return a; if (v > b) return b; return v; }
            const lerp = (a, b, t) => { const d = b - a; const s = d * t; return a + s; };
            function run() {
              let n = 0;
              for (let i = 0; i < 1000; i++) { const p = points[i]; n += p.size + clamp(p.x, 10, 500) + lerp(p.x, p.y, 0.5); }
              return n + points.findIndex(p => p.x === 900) + points.filter(p => (p.y & 1) === 0).length + points.slice().sort((a, b) => a.y - b.y)[0].x;
            }
            """,
        ["ClassFields"] = """
            class A { x = 1; y = 2; #z = 3; get z() { return this.#z; } }
            function run() { let n = 0; for (let i = 0; i < 10000; i++) n += new A().z; return n; }
            """,
        ["ArrayFill"] = "function run() { let n = 0; for (let i = 0; i < 1000; i++) n += new Array(100).fill(0).length; return n; }",
        ["Errors"] = """
            function run() { let n = 0; for (let i = 0; i < 2000; i++) { try { null.x; } catch { n++; } try { undefined(); } catch { n++; } } return n; }
            """,
        ["SparseArrays"] = """
            function run() {
              const a = []; for (let i = 0; i < 10000; i++) a[i * 100] = 1;
              const huge = []; huge[4294967294] = 1;
              huge.reverse();
              return a.reduce((s, v) => s + v, 0) + a.indexOf(2) + a.lastIndexOf(1) + huge.join('').length;
            }
            """,
        ["ArrayIndexOf"] = """
            const numbers = Array.from({ length: 10000 }, (_, i) => i * 1.5);
            const strings = Array.from({ length: 10000 }, (_, i) => 'k' + i);
            const objects = Array.from({ length: 10000 }, (_, i) => ({ i }));
            const mixed = Array.from({ length: 10000 }, (_, i) => i % 2 ? i : 'k' + i);
            function run() {
              let n = 0;
              for (let i = 0; i < 10; i++) {
                n += numbers.indexOf(14998.5) + numbers.lastIndexOf(0) + numbers.indexOf(-1) + (numbers.includes(NaN) ? 1 : 0);
                n += strings.indexOf('k9999') + (strings.includes(undefined) ? 1 : 0);
                n += objects.lastIndexOf(objects[0]) + mixed.indexOf(9999);
              }
              return n;
            }
            """,
        ["ArrayQueue"] = """
            function run() {
              const queue = []; for (let i = 0; i < 20000; i++) queue.push(i);
              let s = 0; while (queue.length) s += queue.shift();
              const front = []; for (let i = 0; i < 10000; i++) front.unshift(i);
              for (let i = 0; i < 5000; i++) front.splice(0, 1);
              return s + front.length;
            }
            """,
        ["DictionaryAddDelete"] = """
            const o = {}; for (let i = 0; i < 100; i++) o['p' + i] = i;
            function run() { for (let i = 0; i < 20000; i++) { o.tmp = i; delete o.tmp; } return Object.keys(o).length; }
            """,
        ["RopeIndex"] = """
            function run() { let s = ''; let c = 0; for (let i = 0; i < 20000; i++) { s += 'a'; c += s.charCodeAt(i >> 1); } return c; }
            """,
        ["Bind"] = """
            function run() { let f = function () {}; for (let i = 0; i < 5000; i++) f = f.bind(null); return f.name.length; }
            """,
        ["NumberFormat"] = """
            const nf = new Intl.NumberFormat('en-US', { maximumFractionDigits: 2 });
            const currency = new Intl.NumberFormat('de-DE', { style: 'currency', currency: 'EUR' });
            function run() { let n = 0; for (let i = 0; i < 5000; i++) { n += nf.format(i * 1.37).length + currency.format(i * 1000.5).length; } return n; }
            """,
        ["DateTimeFormat"] = """
            const df = new Intl.DateTimeFormat('en-US', { dateStyle: 'medium', timeStyle: 'short', timeZone: 'Europe/Paris' });
            const parts = new Intl.DateTimeFormat('fr-FR', { year: 'numeric', month: 'long', day: 'numeric', hour: '2-digit', minute: '2-digit' });
            function run() { let n = 0; for (let i = 0; i < 5000; i++) { const t = 1704067200000 + i * 3600000; n += df.format(t).length + parts.format(t).length; } return n; }
            """,
        ["LocaleCompare"] = """
            const words = Array.from({ length: 5000 }, (_, i) => 'item' + ((i * 7919) % 5000) + (i % 2 ? 'é' : 'e'));
            function run() { return words.slice().sort((a, b) => a.localeCompare(b)).length + words.slice().sort((a, b) => a.localeCompare(b, 'fr')).length; }
            """,
        ["LocalDate"] = """
            function run() {
              let s = 0;
              for (let i = 0; i < 10000; i++) { const d = new Date(2024, i % 12, 1 + (i % 28), i % 24); s += d.getHours() + d.getDate() + d.getTimezoneOffset(); }
              return s;
            }
            """,
        ["TemplateLiterals"] = """
            const classes = ['card', 'card card-primary', 'card card-secondary is-active', 'card is-hidden'];
            const titles = ['Lorem ipsum dolor sit amet', 'Consectetur adipiscing', 'Sed do eiusmod tempor', 'Ut labore et dolore'];
            const notes = ['magna aliqua', 'Ut enim ad minim veniam', 'quis nostrud', 'exercitation ullamco laboris'];
            function run() {
              const n = 10000;
              let length = 0;
              for (let i = 0; i < n; i++) {
                const a = classes[i & 3], b = titles[i & 3], c = notes[i & 3];
                length += `item ${i} of ${n} (${i*2})`.length + `<div class="${a}">${b}</div><span>${c}</span>`.length;
              }
              return length;
            }
            """,
    };

    /// <summary>The scripts of the cold start measurements (the cold command): the first use of the Intl data.</summary>
    public static IReadOnlyDictionary<string, string> ColdStart { get; } = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["CollatorZh"] = "new Intl.Collator('zh').compare('\u4E2D', '\u6587')",
        ["CollatorDe"] = "new Intl.Collator('de').compare('a', '\u00E4')",
        ["NumberFormat"] = "new Intl.NumberFormat('fr-FR', { style: 'currency', currency: 'EUR' }).format(1234.5)",
        ["DateTimeFormat"] = "new Intl.DateTimeFormat('ja-JP', { dateStyle: 'full', timeStyle: 'long', timeZone: 'Asia/Tokyo' }).format(0)",
        ["ManyLocales"] = """
            for (const locale of Intl.DateTimeFormat.supportedLocalesOf(['af', 'am', 'ar', 'az', 'be', 'bg', 'bn', 'bs', 'ca', 'cs', 'cy', 'da', 'de', 'el', 'en', 'en-GB', 'es', 'es-MX', 'et', 'eu', 'fa', 'fi', 'fil', 'fr', 'fr-CA', 'ga', 'gl', 'gu', 'he', 'hi', 'hr', 'hu', 'hy', 'id', 'is', 'it', 'ja', 'ka', 'kk', 'km', 'kn', 'ko', 'ky', 'lo', 'lt', 'lv', 'mk', 'ml', 'mn', 'mr', 'ms', 'my', 'nb', 'ne', 'nl', 'or', 'pa', 'pl', 'ps', 'pt', 'pt-PT', 'ro', 'ru', 'si', 'sk', 'sl', 'sq', 'sr', 'sv', 'sw', 'ta', 'te', 'th', 'tr', 'uk', 'ur', 'uz', 'vi', 'zh', 'zh-TW', 'zu'])) {
              new Intl.NumberFormat(locale, { style: 'currency', currency: 'EUR' }).format(1234.5);
              new Intl.DateTimeFormat(locale, { dateStyle: 'long', timeStyle: 'short' }).format(0);
              new Intl.PluralRules(locale).select(1);
              new Intl.RelativeTimeFormat(locale).format(-1, 'day');
              new Intl.ListFormat(locale).format(['a', 'b', 'c']);
              new Intl.DisplayNames(locale, { type: 'language' }).of('en');
              ['b', 'a', 'c'].sort(new Intl.Collator(locale).compare);
            }
            """,
    };

    /// <summary>A test file of the web-platform-tests style, run after testharness.js (the harness command).</summary>
    public static string HarnessTests { get; } = """
        setup({ explicit_done: true });
        add_completion_callback(tests => { globalThis.passed = tests.filter(t => t.status === 0).length; });
        for (let i = 0; i < 20; i++) {
          test(() => {
            const items = Array.from({ length: 20 }, (_, j) => ({ id: j, name: 'item ' + j }));
            assert_equals(items.length, 20, 'length');
            assert_array_equals(items.map(x => x.id).slice(0, 3), [0, 1, 2]);
            assert_true(items.every(x => typeof x.name === 'string'), 'names');
            assert_throws_js(TypeError, () => { null.foo; });
            assert_object_equals({ a: i, b: [1, 2] }, { a: i, b: [1, 2] });
          }, 'test ' + i);
          promise_test(async () => {
            const value = await Promise.resolve(i);
            assert_equals(value, i);
          }, 'promise test ' + i);
        }
        done();
        """;

    /// <summary>A script of about 100 KB to measure the parser and the compiler.</summary>
    public static string LargeScript { get; } = string.Concat(Enumerable.Range(0, 400).Select(i => $$"""
        function f{{i}}(a, b, ...rest) {
          const obj = { a, b, [`k${a}`]: rest.length, method() { return this.a + {{i}}; } };
          for (let i = 0; i < rest.length; i++) { if (rest[i] > a) { b += rest[i]; } else { b -= i; } }
          class C{{i}} extends Object { #x = {{i}}; get x() { return this.#x; } static create() { return new C{{i}}(); } }
          return [obj.method(), C{{i}}.create().x, `${a}-${b}`, typeof rest, /a+b/g.test('aab')];
        }

        """));

    /// <summary>
    /// A script that fills a Map (runSet), reads it (runGet) and looks up a Set (runHas, half of the keys are missing), with
    /// <paramref name="count"/> keys computed by <paramref name="keyExpression"/> from <c>i</c>, in this order or shuffled;
    /// run() calls the three.
    /// </summary>
    private static string KeyedCollectionScript(string keyExpression, int count, int rounds, bool shuffle) => $$"""
        const order = (a) => { if ({{(shuffle ? "true" : "false")}}) { let x = 12345; for (let i = a.length - 1; i > 0; i--) { x = (x * 1103515245 + 12345) % 2147483648; const j = x % (i + 1); const t = a[i]; a[i] = a[j]; a[j] = t; } } return a; };
        const keys = order(Array.from({ length: {{count}} }, (_, i) => {{keyExpression}}));
        const lookups = order(Array.from({ length: {{count * 2}} }, (_, i) => {{keyExpression}}));
        const map = new Map(keys.map(k => [k, 1]));
        const set = new Set(keys);
        function runSet() { let s = 0; for (let r = 0; r < {{rounds}}; r++) { const m = new Map(); for (let i = 0; i < keys.length; i++) { m.set(keys[i], i); } s += m.size; } return s; }
        function runGet() { let s = 0; for (let r = 0; r < {{rounds}}; r++) { for (let i = 0; i < keys.length; i++) { s += map.get(keys[i]); } } return s; }
        function runHas() { let s = 0; for (let r = 0; r < {{rounds}}; r++) { for (let i = 0; i < lookups.length; i++) { if (set.has(lookups[i])) s++; } } return s; }
        function run() { return runSet() + runGet() + runHas(); }
        """;
}
