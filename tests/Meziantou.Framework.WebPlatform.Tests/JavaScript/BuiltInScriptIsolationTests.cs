using System.Text.RegularExpressions;
using Meziantou.Framework.WebPlatform.Dom;
using Meziantou.Framework.WebPlatform.Scripting;
using Meziantou.Framework.WebPlatform.Tests.Scripting;

namespace Meziantou.Framework.WebPlatform.Tests.JavaScript;

/// <summary>
/// The scripts of the implementation (Fetch.js, Streams.js, CacheStorage.js, WebCrypto.js, Observable.js) run in the realm of
/// the page, after the scripts of the page: they must not run the code of a page that changed the built-in objects, nor give
/// their internal objects to it. The page of these tests replaces the built-in objects with functions and accessors that
/// record their calls, then uses the interfaces that the scripts implement: nothing must be recorded.
/// </summary>
public sealed partial class BuiltInScriptIsolationTests : IDisposable
{
    private readonly BrowsingContextScope _contexts = new();
    private readonly List<ScriptError> _errors = [];
    private readonly ScriptEngine _engine = TestScriptEngines.Create();

    public void Dispose()
    {
        _contexts.Dispose();
        TestScriptEngines.Dispose(_engine);
    }

    // Runs the generator `scenario`, which waits for the promises that it yields. The script records nothing while the page
    // itself uses the built-in objects.
    private const string Harness = """
        const hits = { __proto__: null };
        const { indexOf, slice } = String.prototype;
        let recording = false;
        const defineProperty = Object.defineProperty;
        const setPrototypeOf = Object.setPrototypeOf;
        const getOwnPropertyDescriptor = Object.getOwnPropertyDescriptor;
        const construct = Reflect.construct;
        const ErrorConstructor = Error;
        const stackGetter = Object.getOwnPropertyDescriptor(Error.prototype, 'stack')?.get;
        const apply = Reflect.apply;
        const thenFunction = Promise.prototype.then;
        const report = (name) => {
          if (!recording) return;
          recording = false;
          const error = new ErrorConstructor();
          const stack = stackGetter === undefined ? error.stack : apply(stackGetter, error, []);
          recording = true;

          // The frames after the one of this function: the replaced member, then its caller. The calls of the page itself are
          // not recorded.
          const member = apply(indexOf, stack, ['\n', apply(indexOf, stack, ['at report '])]);
          const caller = apply(indexOf, stack, ['\n', member + 1]);
          const end = apply(indexOf, stack, ['\n', caller + 1]);
          if (caller >= 0 && apply(indexOf, apply(slice, stack, end >= 0 ? [caller, end] : [caller]), ['https://example.com/']) >= 0) return;
          hits[name] = stack;
        };
        const iteratorSymbol = Symbol.iterator;
        const createPromise = Promise.withResolvers.bind(Promise);
        // A sequence argument that has its own iterator
        const list = (...items) => {
          setPrototypeOf(items, null);
          items[iteratorSymbol] = () => { let index = 0; return { __proto__: null, next: () => ({ __proto__: null, done: index >= items.length, value: items[index++] }) }; };
          return items;
        };
        const assertEqual = (actual, expected) => { if (actual !== expected) throw 'expected: ' + expected + ', actual: ' + actual; };
        const utf8 = new TextEncoder();
        const bytesOf = utf8.encode.bind(utf8);
        const latin1 = (bytes) => { let result = ''; for (let i = 0; i < 1000 && bytes[i] !== undefined; i++) result += fromCharCode(bytes[i]); return result; };
        const fromCharCode = String.fromCharCode;
        const viewOf = (buffer) => new OriginalUint8Array(buffer);
        const OriginalUint8Array = Uint8Array;
        const OriginalEvent = Event;
        // Reads a stream of strings or of bytes to its end
        const readAll = function* (stream, convert = (chunk) => chunk) {
          const reader = stream.getReader();
          let result = '';
          for (;;) {
            const step = yield reader.read();
            if (step.done) return result;
            result += convert(step.value);
          }
        };
        const replaced = new Set();
        const names = (object) => Reflect.ownKeys(object);
        const replaceMembers = (object, label) => {
          if (object === undefined || object === null || replaced.has(object)) return;
          replaced.add(object);
          for (const key of names(object)) {
            if (key === 'prototype' || key === 'caller' || key === 'arguments' || (key === 'constructor' && object === Object.prototype)) continue;
            const descriptor = setPrototypeOf(getOwnPropertyDescriptor(object, key), null);
            if (!descriptor.configurable) continue;
            const name = label + '.' + String(key);
            if (typeof descriptor.value === 'function' && key !== 'constructor') {
              const original = descriptor.value;
              defineProperty(object, key, { __proto__: null, value: function () { report(name); return new.target === undefined ? apply(original, this, arguments) : new original(...arguments); }, writable: true, enumerable: descriptor.enumerable, configurable: true });
            } else if ('value' in descriptor) {
              if (typeof object === 'function' && (key === 'length' || key === 'name')) continue;
              let value = descriptor.value;
              defineProperty(object, key, { __proto__: null, get() { report('get ' + name); return value; }, set(v) { report('set ' + name); defineProperty(this, key, { __proto__: null, value: v, writable: true, enumerable: true, configurable: true }); }, enumerable: descriptor.enumerable, configurable: true });
            } else {
              const { get, set } = descriptor;
              defineProperty(object, key, { __proto__: null, get: get && function () { report('get ' + name); return apply(get, this, []); }, set: set && function (v) { report('set ' + name); return apply(set, this, [v]); }, enumerable: descriptor.enumerable, configurable: true });
            }
          }
        };
        // The members that a missing property of an ordinary object, or a new element of an array, would find
        const trap = (object, label, key) => {
          if (key in object) return;
          defineProperty(object, key, {
            __proto__: null,
            get() { report('get ' + label + '.' + String(key)); return undefined; },
            set(value) { report('set ' + label + '.' + String(key)); defineProperty(this, key, { __proto__: null, value, writable: true, enumerable: true, configurable: true }); },
            configurable: true,
          });
        };
        const collect = () => {
          recording = false;
          let result = '';
          for (const name in hits) result += name + ' ' + hits[name] + '\n';
          return result;
        };
        const start = (memberNames, scenario) => {
          const iterator = scenario();
          const next = iterator.next, fail = iterator.throw;
          const generatorPrototype = Object.getPrototypeOf(Object.getPrototypeOf(iterator));
          const globals = names(globalThis).filter(name => typeof name === 'string' && /^[A-Z]/.test(name) && name !== 'Infinity' && name !== 'NaN');
          const arrayIterator = Object.getPrototypeOf([][Symbol.iterator]()), typedArray = Object.getPrototypeOf(Uint8Array);
          const mapIterator = Object.getPrototypeOf(new Map().entries()), setIterator = Object.getPrototypeOf(new Set().values()), stringIterator = Object.getPrototypeOf(''[Symbol.iterator]());
          const builtIns = ['Array', 'ArrayBuffer', 'BigInt', 'Boolean', 'DataView', 'Date', 'Error', 'Function', 'JSON', 'Map', 'Math', 'Number', 'Object', 'Promise', 'Reflect', 'RegExp', 'Set', 'SharedArrayBuffer', 'String', 'Symbol', 'TypeError', 'RangeError', 'Uint8Array', 'WeakMap', 'WeakRef', 'WeakSet',
            'AbortController', 'AbortSignal', 'Blob', 'Headers', 'TextDecoder', 'TextEncoder', 'URL', 'URLSearchParams', 'EventTarget', 'Event', 'DOMException'];
          const targets = [];
          for (const name of builtIns) {
            const value = globalThis[name];
            if (value === undefined) continue;
            targets.push([value, name]);
            if (value.prototype) targets.push([value.prototype, name + '.prototype']);
          }
          targets.push([arrayIterator, 'ArrayIterator'], [typedArray, 'TypedArray'], [typedArray.prototype, 'TypedArray.prototype'], [mapIterator, 'MapIterator'], [setIterator, 'SetIterator'], [stringIterator, 'StringIterator'], [Object.getPrototypeOf(arrayIterator), 'Iterator.prototype']);
          const keep = globalThis.scenarioObjects?.() ?? {};
          for (const name of memberNames) if (name !== 'then') trap(Object.prototype, 'Object.prototype', name);
          for (const name of ['get', 'set', 'value', 'writable', 'enumerable', 'configurable', 'next', 'done', 'cause']) trap(Object.prototype, 'Object.prototype', name);
          for (let i = 0; i < 32; i++) trap(Array.prototype, 'Array.prototype', i);
          const constructors = [];
          for (const name of builtIns) if (typeof globalThis[name] === 'function' && name !== 'Function' && name !== 'Object') constructors.push([name, globalThis[name]]);
          for (const [object, label] of targets) replaceMembers(object, label);
          for (const [name, original] of constructors) {
            defineProperty(globalThis, name, { __proto__: null, value: new Proxy(original, { __proto__: null, construct(t, args, newTarget) { report('new ' + name); return construct(t, args, newTarget); }, apply(t, thisArgument, args) { report(name + '()'); return apply(t, thisArgument, args); } }), writable: true, enumerable: false, configurable: true });
          }
          const thisArguments = [undefined], thenArguments = [undefined, undefined];
          const step = (method, value) => {
            let result;
            try {
              const args = [value];
              recording = true;
              result = apply(method, iterator, args);
              recording = false;
            } catch (e) {
              const text = 'error: ' + e + ' ' + e.stack;
              document.title = text + '\n' + collect();
              return;
            }
            if (result.done) { document.title = 'done\n' + collect(); return; }
            // The reactions of the page are not recorded: they read the constructor property of the promise
            apply(thenFunction, result.value, [(v) => { recording = false; step(next, v); }, (e) => { recording = false; step(fail, e); }]);
            recording = true;
          };
          step(next, undefined);
        };
        """;

    // The names of the members that the scripts read and write
    private static readonly string s_memberNames = GetMemberNames();

    [GeneratedRegex(@"(?:\.|\b)(?<name>[A-Za-z_][A-Za-z0-9_]*)\b", RegexOptions.ExplicitCapture, matchTimeoutMilliseconds: 60_000)]
    private static partial Regex NameRegex();

    private static string GetMemberNames()
    {
        var names = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var script in new[] { "Fetch", "Streams", "CacheStorage", "WebCrypto", "Observable" })
        {
            using var stream = typeof(ScriptEngine).Assembly.GetManifestResourceStream($"Meziantou.Framework.WebPlatform.Scripting.WebIdl.{script}.js")!;
            using var reader = new StreamReader(stream);
            foreach (Match match in NameRegex().Matches(reader.ReadToEnd()))
            {
                names.Add(match.Groups["name"].Value);
            }
        }

        return System.Text.Json.JsonSerializer.Serialize(names);
    }

    private string Run(string scenario)
    {
        var loader = new RecordingLoader();
        loader.Resources["https://example.com/data"] = new DocumentResource("same-origin") { Headers = [new("Content-Type", "text/plain"), new("X-Custom", "1")] };
        loader.Resources["https://example.com/json"] = new DocumentResource("""{ "a": 1 }""") { Headers = [new("Content-Type", "application/json")] };
        loader.Resources["https://other.example/secret"] = new DocumentResource("top-secret") { Headers = [new("Content-Type", "text/plain")] };
        var context = _contexts.Create(new BrowsingContextOptions
        {
            ScriptEngine = _engine,
            DocumentLoader = loader,
            UnhandledScriptError = (_, error) => _errors.Add(error),
        });

        var document = context.Navigate("https://example.com/", _ => new DocumentResource("<script>" + Harness + "</script><script>start(" + s_memberNames + ", function* () {" + scenario + "});</script>"));
        for (var i = 0; i < 1000 && document.Title.Length == 0; i++)
        {
            _contexts.EventLoop.RunUntilIdle();
            Thread.Sleep(5);
        }

        Assert.Empty(_errors);
        return document.Title;
    }

    [Theory]
    [InlineData("""const r = yield fetch('/data'); assertEqual(yield r.text(), 'same-origin'); assertEqual(r.headers.get('X-Custom'), '1');""")]
    [InlineData("""const r = yield fetch('/json'); assertEqual((yield r.json()).a, 1);""")]
    [InlineData("""const r = yield fetch('/data'); const c = r.clone(); assertEqual(latin1(yield r.bytes()), 'same-origin'); assertEqual(latin1(viewOf(yield c.arrayBuffer())), 'same-origin');""")]
    [InlineData("""const r = yield fetch('/data'); const b = yield r.blob(); assertEqual(b.size, 11); assertEqual(yield b.text(), 'same-origin');""")]
    [InlineData("""const r = yield fetch('/data'); assertEqual(yield* readAll(r.body, latin1), 'same-origin');""")]
    [InlineData("""const r = yield fetch('https://other.example/secret', { __proto__: null, mode: 'no-cors' }); assertEqual(r.type, 'opaque'); assertEqual(r.body, null); assertEqual(yield r.text(), ''); assertEqual((yield r.clone().arrayBuffer()).byteLength, 0);""")]
    [InlineData("""const controller = new AbortController(); const p = fetch('/data', { __proto__: null, signal: controller.signal }); controller.abort('reason'); let error; try { yield p; } catch (e) { error = e; } assertEqual(error, 'reason');""")]
    [InlineData("""const q = new Request('/data', { __proto__: null, method: 'POST', body: 'text', headers: { __proto__: null, 'X-A': '1' }, credentials: 'include', cache: 'no-store', redirect: 'follow', referrer: '', integrity: '', keepalive: false }); const c = q.clone(); assertEqual(yield q.text(), 'text'); assertEqual(yield new Request(c).text(), 'text'); assertEqual(c.headers.get('X-A'), '1');""")]
    [InlineData("""const r = new Response('text', { __proto__: null, status: 201, statusText: 'Created', headers: list(list('X-A', '1'), list('X-B', '2')) }); assertEqual(r.status, 201); assertEqual(r.headers.get('X-B'), '2'); assertEqual(yield r.text(), 'text');""")]
    [InlineData("""assertEqual((yield Response.json(1).json()), 1); assertEqual(Response.redirect('/a#b', 301).status, 301); assertEqual(Response.error().type, 'error');""")]
    [InlineData("""const f = new FormData(); f.append('a', 'b'); f.append('file', new Blob(list('content')), 'name.txt'); const g = yield new Response(f).formData(); assertEqual(g.get('a'), 'b'); assertEqual(yield g.get('file').text(), 'content');""")]
    [InlineData("""const g = yield new Response(new URLSearchParams('a=1&b=2')).formData(); assertEqual(g.get('b'), '2');""")]
    [InlineData("""assertEqual(yield new Response(new Blob(list('content'))).text(), 'content'); assertEqual(yield new Response(bytesOf('bytes')).text(), 'bytes'); assertEqual(yield new Response(bytesOf('bytes').buffer).text(), 'bytes');""")]
    [InlineData("""const s = new ReadableStream({ __proto__: null, start(c) { c.enqueue(bytesOf('a')); c.enqueue(bytesOf('b')); c.close(); } }); assertEqual(yield new Response(s).text(), 'ab');""")]
    [InlineData("""const r = new Response(new ReadableStream({ __proto__: null, start(c) { c.enqueue(bytesOf('a')); c.enqueue(bytesOf('b')); c.close(); } })); const c = r.clone(); assertEqual(yield r.text(), 'ab'); assertEqual(yield c.text(), 'ab');""")]
    [InlineData("""const r = new Response('text'); const reader = r.body.getReader(); let error; try { yield r.text(); } catch (e) { error = e; } assertEqual(error.name, 'TypeError'); reader.releaseLock(); assertEqual(r.bodyUsed, false);""")]
    [InlineData("""const s = new ReadableStream({ __proto__: null, start(c) { c.enqueue('a'); c.enqueue('b'); }, pull(c) { c.close(); } }, { __proto__: null, highWaterMark: 2, size() { return 1; } }); assertEqual(yield* readAll(s), 'ab');""")]
    [InlineData("""const s = new ReadableStream({ __proto__: null, start(c) { c.enqueue('a'); c.enqueue('b'); c.close(); } }); const t = s.tee(); const a = t[0], b = t[1]; assertEqual(yield* readAll(a), 'ab'); assertEqual(yield* readAll(b), 'ab');""")]
    [InlineData("""const s = new ReadableStream({ __proto__: null, start(c) { c.error('e'); } }); const reader = s.getReader(); let error; try { yield reader.read(); } catch (e) { error = e; } assertEqual(error, 'e'); try { yield reader.closed; } catch (e) { error = 1; } assertEqual(error, 1);""")]
    [InlineData("""let canceled; const s = new ReadableStream({ __proto__: null, cancel(reason) { canceled = reason; } }); const reader = s.getReader(); const read = reader.read(); yield reader.cancel('x'); assertEqual(canceled, 'x'); assertEqual((yield read).done, true);""")]
    [InlineData("""let n = 0; const s = new ReadableStream({ __proto__: null, type: 'bytes', autoAllocateChunkSize: 8, pull(c) { if (n++ === 2) { c.close(); c.byobRequest?.respond(0); return; } c.byobRequest.view[0] = 0x61; c.byobRequest.respond(1); } }); assertEqual(yield* readAll(s, latin1), 'aa');""")]
    [InlineData("""let n = 0; const s = new ReadableStream({ __proto__: null, type: 'bytes', pull(c) { if (n++ === 2) { c.close(); c.byobRequest.respond(0); return; } c.enqueue(bytesOf('abc')); } }); const reader = s.getReader({ __proto__: null, mode: 'byob' }); let step = yield reader.read(new OriginalUint8Array(4), { __proto__: null, min: 4 }); assertEqual(latin1(step.value), 'abca'); step = yield reader.read(new OriginalUint8Array(4)); assertEqual(latin1(step.value), 'bc'); step = yield reader.read(new OriginalUint8Array(4)); assertEqual(step.done, true);""")]
    [InlineData("""const s = new ReadableStream({ __proto__: null, type: 'bytes', start(c) { c.enqueue(bytesOf('ab')); c.enqueue(bytesOf('cd')); c.close(); } }); const t = s.tee(); const a = t[0], b = t[1]; const reader = a.getReader({ __proto__: null, mode: 'byob' }); assertEqual(latin1((yield reader.read(new OriginalUint8Array(2))).value), 'ab'); assertEqual(yield* readAll(b, latin1), 'abcd');""")]
    [InlineData("""const s = new ReadableStream({ __proto__: null, start(c) { c.enqueue('a'); c.enqueue('b'); c.close(); } }); const iterator = s.values({ __proto__: null, preventCancel: true }); assertEqual((yield iterator.next()).value, 'a'); assertEqual((yield iterator.next()).value, 'b'); assertEqual((yield iterator.next()).done, true); assertEqual((yield iterator.return('r')).value, 'r');""")]
    [InlineData("""const s = ReadableStream.from(list('a', 'b')); assertEqual(yield* readAll(s), 'ab');""")]
    [InlineData("""let written = ''; const w = new WritableStream({ __proto__: null, write(chunk) { written += chunk; }, close() { written += '!'; } }); const s = new ReadableStream({ __proto__: null, start(c) { c.enqueue('a'); c.enqueue('b'); c.close(); } }); yield s.pipeTo(w); assertEqual(written, 'ab!');""")]
    [InlineData("""const controller = new AbortController(); let aborted; const w = new WritableStream({ __proto__: null, abort(reason) { aborted = reason; } }); const p = new ReadableStream().pipeTo(w, { __proto__: null, signal: controller.signal }); controller.abort('stop'); let error; try { yield p; } catch (e) { error = e; } assertEqual(error, 'stop'); assertEqual(aborted, 'stop');""")]
    [InlineData("""const w = new WritableStream({ __proto__: null, write() { throw 'bad'; } }); const writer = w.getWriter(); yield writer.ready; let error; try { yield writer.write('a'); } catch (e) { error = e; } assertEqual(error, 'bad'); error = undefined; try { yield writer.closed; } catch (e) { error = e; } assertEqual(error, 'bad');""")]
    [InlineData("""const t = new TransformStream({ __proto__: null, transform(chunk, c) { c.enqueue(chunk + chunk); }, flush(c) { c.enqueue('.'); } }); const s = new ReadableStream({ __proto__: null, start(c) { c.enqueue('a'); c.enqueue('b'); c.close(); } }); assertEqual(yield* readAll(s.pipeThrough(t)), 'aabb.');""")]
    [InlineData("""const t = new TransformStream(); const writer = t.writable.getWriter(); const p = writer.write('a'); const reader = t.readable.getReader(); assertEqual((yield reader.read()).value, 'a'); yield p; yield reader.cancel('x');""")]
    [InlineData("""const s = new ReadableStream({ __proto__: null, start(c) { c.enqueue('a\uD83D'); c.enqueue('\uDE00b\uD83D'); c.close(); } }); assertEqual(yield* readAll(s.pipeThrough(new TextEncoderStream()).pipeThrough(new TextDecoderStream('utf-8', { __proto__: null, fatal: false, ignoreBOM: false }))), 'a\uD83D\uDE00b\uFFFD');""")]
    [InlineData("""assertEqual(yield* readAll(new Blob(list('hello hello hello')).stream().pipeThrough(new CompressionStream('gzip')).pipeThrough(new DecompressionStream('gzip')), latin1), 'hello hello hello');""")]
    [InlineData("""assertEqual(yield* readAll(new Blob(list('content')).textStream()), 'content');""")]
    [InlineData("""const s = new ReadableStream({ __proto__: null, start(c) { c.enqueue('a'); c.close(); } }); const copy = structuredClone(s, { __proto__: null, transfer: list(s) }); assertEqual(yield* readAll(copy), 'a');""")]
    [InlineData("""let written = ''; const done = createPromise(); const w = new WritableStream({ __proto__: null, write(chunk) { written += chunk; }, close() { done.resolve(); } }); const copy = structuredClone(w, { __proto__: null, transfer: list(w) }); const writer = copy.getWriter(); yield writer.write('a'); yield writer.close(); yield done.promise; assertEqual(written, 'a');""")]
    [InlineData("""const t = new TransformStream(); const copy = structuredClone(t, { __proto__: null, transfer: list(t) }); const writer = copy.writable.getWriter(); writer.write('a'); assertEqual((yield copy.readable.getReader().read()).value, 'a');""")]
    [InlineData("""const cache = yield caches.open('v1'); yield cache.put('/a', new Response('content', { __proto__: null, headers: list(list('Vary', 'Accept, X-A')) })); assertEqual(yield (yield cache.match('/a')).text(), 'content'); assertEqual(yield (yield caches.match('/a', { __proto__: null, ignoreVary: true })).text(), 'content'); assertEqual((yield cache.keys()).length, 1); assertEqual((yield cache.matchAll('/a')).length, 1); assertEqual((yield caches.keys())[0], 'v1'); assertEqual(yield cache.delete('/a'), true); assertEqual(yield caches.has('v1'), true); assertEqual(yield caches.delete('v1'), true);""")]
    [InlineData("""const cache = yield caches.open('v1'); yield cache.add('/data'); yield cache.addAll(list('/json', new Request('/data'))); assertEqual((yield cache.keys()).length, 2); let error; try { yield cache.addAll(list('/data', '/missing')); } catch (e) { error = e; } assertEqual(error.name, 'TypeError');""")]
    [InlineData("""const cache = yield caches.open('v1'); yield cache.put('https://other.example/secret', yield fetch('https://other.example/secret', { __proto__: null, mode: 'no-cors' })); const r = yield cache.match('https://other.example/secret'); assertEqual(r.type, 'opaque'); assertEqual(yield r.text(), '');""")]
    [InlineData("""const digest = yield crypto.subtle.digest('SHA-256', bytesOf('abc')); assertEqual(viewOf(digest)[0], 0xBA); assertEqual((yield crypto.subtle.digest({ __proto__: null, name: 'sha-1' }, bytesOf('abc'))).byteLength, 20);""")]
    [InlineData("""const key = yield crypto.subtle.generateKey({ __proto__: null, name: 'HMAC', hash: 'SHA-256' }, true, list('sign', 'verify')); const s = yield crypto.subtle.sign('HMAC', key, bytesOf('abc')); assertEqual(yield crypto.subtle.verify('HMAC', key, s, bytesOf('abc')), true); const jwk = yield crypto.subtle.exportKey('jwk', key); assertEqual(jwk.kty, 'oct'); assertEqual(key.usages.length, 2); assertEqual(key.algorithm.hash.name, 'SHA-256');""")]
    [InlineData("""const jwk = { __proto__: null, kty: 'oct', k: 'AAECAwQFBgcICQoLDA0ODw', alg: 'A128GCM', ext: true, key_ops: list('encrypt', 'decrypt') }; const key = yield crypto.subtle.importKey('jwk', jwk, 'AES-GCM', true, list('encrypt', 'decrypt')); const a = { __proto__: null, name: 'AES-GCM', iv: new OriginalUint8Array(12) }; const data = yield crypto.subtle.encrypt(a, key, bytesOf('abc')); assertEqual(latin1(viewOf(yield crypto.subtle.decrypt(a, key, data))), 'abc');""")]
    [InlineData("""const wrapping = yield crypto.subtle.importKey('raw', new OriginalUint8Array(16), 'AES-GCM', false, list('wrapKey', 'unwrapKey')); const a = { __proto__: null, name: 'AES-GCM', iv: new OriginalUint8Array(12) }; const key = yield crypto.subtle.generateKey({ __proto__: null, name: 'AES-CBC', length: 128 }, true, list('encrypt')); const wrapped = yield crypto.subtle.wrapKey('jwk', key, wrapping, a); const copy = yield crypto.subtle.unwrapKey('jwk', wrapped, wrapping, a, 'AES-CBC', true, list('encrypt')); assertEqual(copy.algorithm.length, 128); assertEqual(viewOf(yield crypto.subtle.exportKey('raw', copy))[3], viewOf(yield crypto.subtle.exportKey('raw', key))[3]);""")]
    [InlineData("""const pair = yield crypto.subtle.generateKey({ __proto__: null, name: 'ECDH', namedCurve: 'P-256' }, true, list('deriveBits', 'deriveKey')); const bits = yield crypto.subtle.deriveBits({ __proto__: null, name: 'ECDH', public: pair.publicKey }, pair.privateKey, 256); assertEqual(bits.byteLength, 32); const key = yield crypto.subtle.deriveKey({ __proto__: null, name: 'ECDH', public: pair.publicKey }, pair.privateKey, { __proto__: null, name: 'AES-GCM', length: 256 }, true, list('encrypt')); assertEqual(key.type, 'secret'); assertEqual((yield crypto.subtle.exportKey('jwk', pair.privateKey)).crv, 'P-256');""")]
    [InlineData("""const pair = yield crypto.subtle.generateKey({ __proto__: null, name: 'RSA-PSS', modulusLength: 1024, publicExponent: new OriginalUint8Array(list(1, 0, 1)), hash: 'SHA-256' }, true, list('sign', 'verify')); const a = { __proto__: null, name: 'RSA-PSS', saltLength: 32 }; const s = yield crypto.subtle.sign(a, pair.privateKey, bytesOf('abc')); assertEqual(yield crypto.subtle.verify(a, pair.publicKey, s, bytesOf('abc')), true); const jwk = yield crypto.subtle.exportKey('jwk', pair.publicKey); assertEqual(jwk.alg, 'PS256');""")]
    [InlineData("""const base = yield crypto.subtle.importKey('raw', bytesOf('password'), 'PBKDF2', false, list('deriveBits')); assertEqual((yield crypto.subtle.deriveBits({ __proto__: null, name: 'PBKDF2', salt: bytesOf('salt'), iterations: 1, hash: 'SHA-256' }, base, 128)).byteLength, 16);""")]
    [InlineData("""assertEqual(crypto.randomUUID()[14], '4'); assertEqual(crypto.getRandomValues(new OriginalUint8Array(4)).byteLength, 4); assertEqual(SubtleCrypto.supports('digest', 'SHA-256'), true); assertEqual(SubtleCrypto.supports('digest', 'toString'), false);""")]
    [InlineData("""const key = yield crypto.subtle.generateKey('Ed25519', false, list('sign')); const copy = structuredClone(key.publicKey); assertEqual(copy.type, 'public'); assertEqual(copy.algorithm.name, 'Ed25519');""")]
    [InlineData("""let values = ''; const o = new Observable((subscriber) => { subscriber.addTeardown(() => { values += '!'; }); subscriber.next(1); subscriber.next(2); subscriber.complete(); }); o.subscribe((v) => { values += v; }); assertEqual(values, '12!'); assertEqual((yield o.map((v) => v * 2).filter((v) => v > 2).toArray())[0], 4); assertEqual(yield o.first(), 1); assertEqual(yield o.last(), 2); assertEqual(yield o.reduce((a, b) => a + b, 0), 3); assertEqual(yield o.every((v) => v > 0), true); assertEqual(yield o.find((v) => v === 2), 2);""")]
    [InlineData("""let values = ''; const o = Observable.from(list(1, 2, 3)); o.subscribe({ __proto__: null, next(v) { values += v; } }); o.take(2).drop(1).inspect({ __proto__: null, next(v) { values += v; } }).finally(() => { values += '.'; }).subscribe(); assertEqual(values, '1232.'); assertEqual((yield o.flatMap((v) => list(v, v)).toArray()).length, 6); assertEqual((yield o.switchMap((v) => list(v)).toArray()).length, 3);""")]
    [InlineData("""let count = 0; const o = document.when('test', { __proto__: null, passive: true }); const controller = new AbortController(); o.subscribe(() => { count++; }, { __proto__: null, signal: controller.signal }); o.subscribe(() => { count++; }); document.dispatchEvent(new OriginalEvent('test')); controller.abort(); document.dispatchEvent(new OriginalEvent('test')); assertEqual(count, 3);""")]
    [InlineData("""const f = new FontFace('a', 'url(a.woff)'); document.fonts.add(f); let count = 0; document.fonts.forEach(() => { count++; }); assertEqual(count, 1); assertEqual(document.fonts.size, 1); assertEqual(document.fonts.has(f), true); assertEqual(document.fonts.values().next().value, f); document.fonts.clear();""")]
    [InlineData("""const h = new Highlight(); CSS.highlights.set('a', h); assertEqual(CSS.highlights.size, 1); assertEqual(CSS.highlights.get('a'), h); let count = 0; CSS.highlights.forEach(() => { count++; }); assertEqual(count, 1); assertEqual(CSS.highlights.delete('a'), true);""")]
    public void HostileBuiltIns_AreNotUsed(string scenario)
    {
        Assert.Equal("done", Run(scenario));
    }

    // The objects that the scripts receive from the library, and the ones that they give to the library, have no prototype
    [Theory]
    [InlineData("interfaces", "fetch;")]
    [InlineData("interfaces", "ReadableStream;")]
    [InlineData("interfaces", "caches;")]
    [InlineData("interfaces", "crypto;")]
    [InlineData("interfaces", "Observable;")]
    [InlineData("size", "document.fonts.size;")]
    [InlineData("size", "CSS.highlights.size;")]
    [InlineData("state", "new ReadableStream().getReader().read();")]
    [InlineData("promise", "new WritableStream().getWriter().ready;")]
    [InlineData("record", "new Response('text').text();")]
    [InlineData("internals", "structuredClone(new ReadableStream(), { transfer: [] });")]
    public void ObjectPrototypeSetter_DoesNotReceiveInternalObjects(string member, string script)
    {
        var context = _contexts.Create(new BrowsingContextOptions { ScriptEngine = _engine, UnhandledScriptError = (_, _) => { } });
        var document = context.Navigate("https://example.com/", _ => new DocumentResource($$"""
            <script>
              const received = [];
              Object.defineProperty(Object.prototype, '{{member}}', {
                configurable: true,
                get() { return undefined; },
                set(value) {
                  received.push(this);
                  Object.defineProperty(this, '{{member}}', { value, writable: true, enumerable: true, configurable: true });
                },
              });
              try { {{script}} } catch { }
              setTimeout(() => document.title = 'received:' + received.length, 0);
            </script>
            """));
        for (var i = 0; i < 1000 && document.Title.Length == 0; i++)
        {
            _contexts.EventLoop.RunUntilIdle();
            Thread.Sleep(5);
        }

        Assert.Equal("received:0", document.Title);
    }

    // The objects of the scripts have no prototype, but the ones that a page receives are ordinary objects
    [Theory]
    [InlineData("(await new ReadableStream({ start(c) { c.close(); } }).getReader().read())")]
    [InlineData("(await new ReadableStream({ start(c) { c.close(); } }).values().next())")]
    [InlineData("(await crypto.subtle.exportKey('jwk', await crypto.subtle.generateKey({ name: 'HMAC', hash: 'SHA-256' }, true, ['sign'])))")]
    [InlineData("(await crypto.subtle.generateKey('Ed25519', true, ['sign']))")]
    [InlineData("(await crypto.subtle.generateKey({ name: 'HMAC', hash: 'SHA-256' }, true, ['sign'])).algorithm")]
    [InlineData("(await crypto.subtle.generateKey({ name: 'HMAC', hash: 'SHA-256' }, true, ['sign'])).algorithm.hash")]
    [InlineData("(await new Response('{}').json())")]
    [InlineData("Object.getOwnPropertyDescriptor(Response.prototype, 'text')")]
    public async Task ObjectsGivenToThePage_InheritFromObjectPrototype(string expression)
    {
        Assert.Equal("true", await EvaluateAsync($"Object.getPrototypeOf({expression}) === Object.prototype"));
    }

    [Theory]
    [InlineData("new ReadableStream().tee()")]
    [InlineData("(await crypto.subtle.generateKey({ name: 'HMAC', hash: 'SHA-256' }, true, ['sign'])).usages")]
    [InlineData("(await crypto.subtle.exportKey('jwk', await crypto.subtle.generateKey({ name: 'HMAC', hash: 'SHA-256' }, true, ['sign']))).key_ops")]
    [InlineData("(await (await caches.open('v1')).keys())")]
    [InlineData("(await (await caches.open('v1')).matchAll())")]
    [InlineData("(await caches.keys())")]
    [InlineData("(await Observable.from([1]).toArray())")]
    [InlineData("(await new Response('[]').json())")]
    public async Task ArraysGivenToThePage_InheritFromArrayPrototype(string expression)
    {
        Assert.Equal("true", await EvaluateAsync($"Array.isArray({expression}) && Object.getPrototypeOf({expression}) === Array.prototype"));
    }

    private async Task<string> EvaluateAsync(string expression)
    {
        var context = _contexts.Create(new BrowsingContextOptions { ScriptEngine = _engine, UnhandledScriptError = (_, error) => _errors.Add(error) });
        var document = context.Navigate("https://example.com/", _ => new DocumentResource($$"""
            <script>
              (async () => String({{expression}}))().then(value => document.title = value, error => document.title = 'error: ' + error);
            </script>
            """));
        for (var i = 0; i < 1000 && document.Title.Length == 0; i++)
        {
            _contexts.EventLoop.RunUntilIdle();
            await Task.Delay(5);
        }

        Assert.Empty(_errors);
        return document.Title;
    }
}
