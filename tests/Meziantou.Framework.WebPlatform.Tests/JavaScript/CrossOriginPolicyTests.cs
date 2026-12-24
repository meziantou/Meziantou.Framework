using System.Net;
using Meziantou.Framework.WebPlatform.Dom;
using Meziantou.Framework.WebPlatform.Scripting;
using Meziantou.Framework.WebPlatform.Tests.Scripting;
using Meziantou.Framework.WebPlatform.Urls;

namespace Meziantou.Framework.WebPlatform.Tests.JavaScript;

/// <summary>The cross-origin opener and embedder policies, the cookies of the documents and the navigator object.</summary>
public sealed class CrossOriginPolicyTests : IDisposable
{
    private readonly BrowsingContextScope _contexts = new();
    private readonly List<ScriptError> _errors = [];
    private readonly RecordingLoader _loader = new();
    private readonly ScriptEngine _engine = TestScriptEngines.Create();
    private readonly CookieJar _cookies = new();

    public void Dispose()
    {
        _contexts.Dispose();
        TestScriptEngines.Dispose(_engine);
    }

    private Document Load(string html, params KeyValuePair<string, string>[] headers)
    {
        var context = _contexts.Create(new BrowsingContextOptions
        {
            ScriptEngine = _engine,
            DocumentLoader = _loader,
            CookieJar = _cookies,
            UnhandledScriptError = (_, error) => _errors.Add(error),
        });

        var document = context.Navigate("https://example.com/", _ => new DocumentResource(html) { Headers = headers });
        for (var i = 0; i < 5; i++)
        {
            _contexts.EventLoop.RunUntilIdle();
            Thread.Sleep(10);
        }

        Assert.Empty(_errors);
        return document;
    }

    [Fact]
    public void PopupWithAnotherOpenerPolicy_SwitchesBrowsingContextGroup()
    {
        _loader.Resources["https://example.com/popup.html"] = new DocumentResource("<script>window.result = String(window.opener) + ',' + window.name;</script>")
        {
            Headers = [new("Cross-Origin-Opener-Policy", "same-origin")],
        };
        var document = Load("""
            <script>
              const popup = window.open('popup.html', 'name');
              window.onload = () => setTimeout(() => document.title = popup.closed, 0);
            </script>
            """);

        Assert.Equal("true", document.Title);
        var popup = Assert.Single(document.BrowsingContext!.GetGroupTopLevelBrowsingContexts(), context => context.IsAuxiliary);
        Assert.Null(popup.Opener);
        Assert.Equal("", popup.Name);
        Assert.Equal("https://example.com/popup.html", popup.Document.Url);
    }

    [Fact]
    public void PopupWithSameOpenerPolicy_KeepsItsOpener()
    {
        KeyValuePair<string, string>[] coop = [new("Cross-Origin-Opener-Policy", "same-origin")];
        _loader.Resources["https://example.com/popup.html"] = new DocumentResource("") { Headers = coop };
        var document = Load("""
            <script>
              const popup = window.open('popup.html');
              window.onload = () => setTimeout(() => document.title = popup.closed + ',' + (popup.opener === window), 0);
            </script>
            """, coop);

        Assert.Equal("false,true", document.Title);
    }

    [Fact]
    public void OpenerPolicySwitch_IsReportedToTheEndpointOfTheOpener()
    {
        _loader.Resources["https://example.com/popup.html"] = new DocumentResource("");
        _loader.Resources["https://example.com/report"] = new DocumentResource("");
        Load(
            "<script>window.open('popup.html');</script>",
            new("Cross-Origin-Opener-Policy", "same-origin; report-to=\"coop\""),
            new("Reporting-Endpoints", "coop=\"https://example.com/report\""));

        // The report is delivered by a task of the event loop, through the loader
        DocumentRequest[] reports = [];
        for (var i = 0; i < 500 && reports.Length == 0; i++)
        {
            _contexts.EventLoop.RunUntilIdle();
            lock (_loader.Requests)
            {
                reports = [.. _loader.Requests.Where(request => request.Url == "https://example.com/report")];
            }

            Thread.Sleep(10);
        }

        var report = Assert.Single(reports);

        Assert.Equal("POST", report.Method);
        var body = System.Text.Encoding.UTF8.GetString(report.Body!.Value.Span);
        Assert.Contains("\"type\":\"coop\"", body, StringComparison.Ordinal);
        Assert.Contains("\"type\":\"navigation-from-response\"", body, StringComparison.Ordinal);
        Assert.Contains("\"effectivePolicy\":\"same-origin\"", body, StringComparison.Ordinal);
        Assert.Contains("\"nextResponseURL\":\"https://example.com/popup.html\"", body, StringComparison.Ordinal);
    }

    [Fact]
    public void ReportOnlyOpenerPolicy_ReportsTheAccessesToThePopup()
    {
        _loader.Resources["https://example.com/popup.html"] = new DocumentResource("");
        var document = Load(
            """
            <script>
              const popup = window.open('popup.html');
              window.onload = () => setTimeout(() => {
                const observer = new ReportingObserver(() => {});
                observer.observe();
                popup.blur();
                const reports = observer.takeRecords();
                document.title = reports.map(report => report.type + ',' + report.body.type + ',' + report.body.property + ',' + report.body.effectivePolicy).join(';');
              }, 0);
            </script>
            """,
            new KeyValuePair<string, string>("Cross-Origin-Opener-Policy-Report-Only", "same-origin; report-to=\"coop\""));

        Assert.Equal("coop-access-violation,access-from-coop-page-to-openee,blur,same-origin", document.Title);
    }

    [Fact]
    public void OpenerPolicyAndEmbedderPolicy_CrossOriginIsolated()
    {
        var document = Load(
            "<script>document.title = crossOriginIsolated;</script>",
            new("Cross-Origin-Opener-Policy", "same-origin"),
            new("Cross-Origin-Embedder-Policy", "require-corp"));

        Assert.Equal("true", document.Title);
    }

    [Fact]
    public void CrossOriginIsolatedMembers_AreOnlyExposedInCrossOriginIsolatedWindows()
    {
        const string Script = "<script>document.title = typeof performance.measureUserAgentSpecificMemory + ',' + ('measureUserAgentSpecificMemory' in Performance.prototype);</script>";
        var isolated = Load(Script, new("Cross-Origin-Opener-Policy", "same-origin"), new("Cross-Origin-Embedder-Policy", "require-corp"));
        var notIsolated = Load(Script);

        Assert.Equal("function,true", isolated.Title);
        Assert.Equal("undefined,false", notIsolated.Title);
    }

    [Fact]
    public void EmbedderPolicy_BlocksCrossOriginNoCorsResponseWithoutResourcePolicy()
    {
        _loader.Resources["https://other.example/data"] = new DocumentResource("");
        _loader.Resources["https://other.example/corp"] = new DocumentResource("") { Headers = [new("Cross-Origin-Resource-Policy", "cross-origin")] };
        var document = Load("""
            <script>
              Promise.all([
                fetch('https://other.example/data', { mode: 'no-cors' }).then(() => 'loaded', () => 'blocked'),
                fetch('https://other.example/corp', { mode: 'no-cors' }).then(() => 'loaded', () => 'blocked'),
              ]).then(results => document.title = results.join());
            </script>
            """, new KeyValuePair<string, string>("Cross-Origin-Embedder-Policy", "require-corp"));

        Assert.Equal("blocked,loaded", document.Title);
    }

    // https://fetch.spec.whatwg.org/#cross-origin-resource-policy-internal-check: a response delivered over https: does not
    // match a same-site origin that is not https:
    [Theory]
    [InlineData("https://example.com", "https://www.example.com/data", false)]
    [InlineData("http://example.com", "http://www.example.com/data", false)]
    [InlineData("https://example.com", "http://www.example.com/data", false)]
    [InlineData("http://example.com", "https://www.example.com/data", true)]
    [InlineData("https://example.com", "https://other.example/data", true)]
    public void ResourcePolicy_SameSite(string origin, string responseUrl, bool blocked)
    {
        var originRecord = OriginRecord.FromUrl(UrlParser.Parse(origin, baseUrl: null)!);
        var url = UrlParser.Parse(responseUrl, baseUrl: null)!;

        Assert.Equal(blocked, CrossOriginResourcePolicy.IsBlocked(originRecord, EmbedderPolicyValue.UnsafeNone, url, [new("Cross-Origin-Resource-Policy", "same-site")], forNavigation: false, requestIncludesCredentials: true));
    }

    [Fact]
    public void DocumentCookie_UsesTheCookieJar()
    {
        _cookies.SetCookie("https://example.com/", "server=1; Path=/");
        _cookies.SetCookie("https://example.com/", "secret=2; Path=/; HttpOnly");
        var document = Load("""
            <script>
              document.cookie = 'script=3';
              document.cookie = 'ignored=4; HttpOnly';
              document.title = document.cookie;
            </script>
            """);

        Assert.Equal("server=1; script=3", document.Title);
        Assert.Equal("3", _cookies.GetCookies("https://example.com/").Single(cookie => cookie.Name == "script").Value);
    }

    // The internal slots of the Request and Response objects of Fetch.js (the unfiltered response of an opaque response) are
    // stored with the intrinsics of the realm, not with the functions of the global object that a page can patch
    [Theory]
    [InlineData("const set = WeakMap.prototype.set; WeakMap.prototype.set = function (key, value) { leaked.push(value); return set.call(this, key, value); };")]
    [InlineData("const Original = WeakMap; window.WeakMap = class extends Original { set(key, value) { leaked.push(value); return super.set(key, value); } };")]
    [InlineData("const apply = Reflect.apply; Reflect.apply = function (target, thisArgument, args) { leaked.push(...args); return apply(target, thisArgument, args); };")]
    public void PatchedIntrinsics_DoNotExposeTheRecordsOfFetch(string patch)
    {
        AddCrossOriginSecret();
        var document = LoadAndWaitForTitle($$"""
            <script>
              const leaked = [];
              {{patch}}
              fetch('https://other.example/secret', { mode: 'no-cors' })
                .then(response => new Promise(resolve => setTimeout(() => resolve(response), 50)))
                .then(response => {
                  const records = leaked.filter(value => value !== null && typeof value === 'object' && 'kind' in value);
                  const internals = records.filter(record => record.response && record.response.internal).map(record => record.response.internal);
                  document.title = response.type + ',' + records.length + ',' + internals.map(internal => internal.status + ':' + (internal.body && new TextDecoder().decode(internal.body))).join();
                }, e => document.title = 'error:' + e);
            </script>
            """);

        Assert.Equal("opaque,0,", document.Title);
    }

    [Theory]
    [InlineData("origin", "'https://other.example'")]
    [InlineData("mode", "'navigate'")]
    public void ForgedRequestRecord_DoesNotReadCrossOriginResponse(string member, string value)
    {
        AddCrossOriginSecret();
        _cookies.SetCookie("https://other.example/", "session=1; Path=/; SameSite=None; Secure");
        var document = LoadAndWaitForTitle($$"""
            <script>
              const leaked = [];
              const set = WeakMap.prototype.set;
              WeakMap.prototype.set = function (key, value) { leaked.push(value); return set.call(this, key, value); };
              const request = new Request('https://other.example/secret');
              const record = leaked.find(value => value !== null && typeof value === 'object' && value.kind === 'Request');
              if (record) record.request.{{member}} = {{value}};
              fetch(request).then(response => response.text()).then(text => document.title = 'read:' + text, () => document.title = 'blocked');
            </script>
            """);

        Assert.Equal("blocked", document.Title);
        lock (_loader.Requests)
        {
            Assert.All(_loader.Requests.Where(request => request.Url == "https://other.example/secret"), request => Assert.Null(request.GetCookieHeader()));
        }
    }

    // The chunks of the body of an opaque response read in the background are not stored with a [[Set]] that runs the
    // setters of Array.prototype
    [Fact]
    public void ArrayPrototypeSetter_DoesNotReadTheBodyOfAnOpaqueResponse()
    {
        AddCrossOriginSecret(streamed: true);
        var document = LoadAndWaitForTitle("""
            <script>
              let leaked = '';
              fetch('data:,x').then(() => {
                Object.defineProperty(Array.prototype, '0', {
                  set(value) {
                    if (value instanceof Uint8Array) leaked += new TextDecoder().decode(value);
                    Object.defineProperty(this, '0', { value, writable: true, enumerable: true, configurable: true });
                  },
                  configurable: true,
                });
                return fetch('https://other.example/secret', { mode: 'no-cors' });
              })
                .then(() => new Promise(resolve => setTimeout(resolve, 50)))
                .then(() => {
                  delete Array.prototype[0];
                  document.title = 'leaked:' + leaked;
                }, e => document.title = 'error:' + e);
            </script>
            """);

        Assert.Equal("leaked:", document.Title);
    }

    // The body methods of Fetch.js do not give the record of the response, which holds the response behind the opaque one, to
    // the setters of Object.prototype
    [Theory]
    [InlineData("record")]
    [InlineData("state")]
    [InlineData("promise")]
    [InlineData("response")]
    [InlineData("internal")]
    [InlineData("body")]
    [InlineData("stream")]
    public void ObjectPrototypeAccessor_DoesNotReadTheBodyOfAnOpaqueResponse(string member)
    {
        AddCrossOriginSecret();
        var document = LoadAndWaitForTitle($$"""
            <script>
              const received = [];
              Object.defineProperty(Object.prototype, '{{member}}', {
                get() { received.push(this); return undefined; },
                set(value) {
                  received.push(this, value);
                  Object.defineProperty(this, '{{member}}', { value, writable: true, enumerable: true, configurable: true });
                },
                configurable: true,
              });
              const visited = new Set();
              const isSecret = (value) => {
                if (typeof value === 'string') return value.includes('top-secret');
                if (value === null || (typeof value !== 'object' && typeof value !== 'function') || visited.has(value) || visited.size > 50000) return false;
                visited.add(value);
                if (value instanceof Uint8Array) return new TextDecoder().decode(value).includes('top-secret');
                return Reflect.ownKeys(value).some(key => {
                  const descriptor = Reflect.getOwnPropertyDescriptor(value, key);
                  return Object.hasOwn(descriptor, 'value') && isSecret(descriptor.value);
                });
              };
              fetch('https://other.example/secret', { mode: 'no-cors', credentials: 'include' })
                .then(async response => {
                  const text = await response.text() + await response.clone().text();
                  await new Promise(resolve => setTimeout(resolve, 20));
                  const objects = received.splice(0);
                  delete Object.prototype.{{member}};
                  document.title = response.type + ',' + text + ',' + objects.filter(value => value !== globalThis).some(isSecret);
                }, e => document.title = 'error:' + e);
            </script>
            """);

        Assert.Equal("opaque,,false", document.Title);
    }

    // A read-only member of Object.prototype does not prevent the body methods from storing their state
    [Theory]
    [InlineData("record")]
    [InlineData("state")]
    [InlineData("chunks")]
    public void ReadOnlyMemberOfObjectPrototype_DoesNotBreakTheBodyMethods(string member)
    {
        var document = LoadAndWaitForTitle($$"""
            <script>
              Object.defineProperty(Object.prototype, '{{member}}', { value: 1, writable: false, configurable: true });
              new Response('text').text().then(text => document.title = text, e => document.title = 'error:' + e);
            </script>
            """);

        Assert.Equal("text", document.Title);
    }

    // The structured clone algorithm reads the internal slots of the objects of Fetch.js with the intrinsics of the realm
    [Fact]
    public void PatchedIntrinsics_DoNotExposeTheRecordsOfFetchToStructuredClone()
    {
        AddCrossOriginSecret();
        var document = LoadAndWaitForTitle("""
            <script>
              const maps = [];
              const get = WeakMap.prototype.get;
              fetch('https://other.example/secret', { mode: 'no-cors' })
                .then(response => new Promise(resolve => setTimeout(() => resolve(response), 50)))
                .then(response => {
                  WeakMap.prototype.get = function (key) { maps.push(this); return get.call(this, key); };
                  let error = '';
                  try { structuredClone(response); } catch (e) { error = e.name; }
                  WeakMap.prototype.get = get;
                  const records = maps.map(map => get.call(map, response)).filter(record => record !== undefined);
                  document.title = response.type + ',' + error + ',' + records.length;
                }, e => document.title = 'error:' + e);
            </script>
            """);

        Assert.Equal("opaque,DataCloneError,0", document.Title);
    }

    // The records of the structured clone algorithm (e.g. the key material of a non-extractable CryptoKey) are not given to
    // the functions of the global object that a page can patch
    [Theory]
    [InlineData("WeakMap.prototype.get = function (key) { captured.push(this); return originalGet.call(this, key); }; restore = () => WeakMap.prototype.get = originalGet;")]
    [InlineData("const set = Map.prototype.set; Map.prototype.set = function (key, value) { captured.push(key, value); return set.call(this, key, value); }; restore = () => Map.prototype.set = set;")]
    [InlineData("const proto = Object.getPrototypeOf([][Symbol.iterator]()); const next = proto.next; proto.next = function () { const result = next.call(this); captured.push(result.value); return result; }; restore = () => proto.next = next;")]
    [InlineData("Object.defineProperty(Object.prototype, 'get', { get() { captured.push(this.value); return undefined; }, configurable: true }); restore = () => delete Object.prototype.get;")]
    public void PatchedIntrinsics_DoNotExposeTheRecordsOfStructuredClone(string patch)
    {
        var document = LoadAndWaitForTitle($$"""
            <script>
              const captured = [];
              const originalGet = WeakMap.prototype.get;
              let restore = () => {};
              const leaks = (value, key) => {
                if (value === null || typeof value !== 'object') return false;
                if (value instanceof WeakMap) return originalGet.call(value, key) !== undefined;
                if (Array.isArray(value)) return value.some(item => leaks(item, key));
                return value.t === 'CryptoKey';
              };
              crypto.subtle.importKey('raw', new Uint8Array([1, 2, 3, 4]), { name: 'HMAC', hash: 'SHA-256' }, false, ['sign']).then(key => {
                let clone = null;
                {{patch}}
                try { clone = structuredClone({ a: key, b: new Map([[1, key]]) }); } catch { }
                restore();
                document.title = 'leaked:' + captured.filter(value => leaks(value, key)).length + ',' + (clone !== null && clone.a instanceof CryptoKey && clone.b.get(1) instanceof CryptoKey);
              }, e => document.title = 'error:' + e);
            </script>
            """);

        Assert.Equal("leaked:0,true", document.Title);
    }

    // https://wicg.github.io/webcrypto-modern-algos/#kmac: the output length is a multiple of 8 bits, and 0 is one
    [Fact]
    public void Kmac_OutputLengthOfZero_IsAnEmptySignature()
    {
        var document = LoadAndWaitForTitle("""
            <script>
              (async () => {
                const data = new Uint8Array([1, 2, 3, 4]);
                const key = await crypto.subtle.importKey('raw-secret', new Uint8Array(32), 'KMAC128', false, ['sign', 'verify']);
                const sign = outputLength => crypto.subtle.sign({ name: 'KMAC128', outputLength }, key, data).then(value => value.byteLength, e => e.name);
                document.title = await sign(0) + ';' + await sign(256) + ';' + await sign(7);
              })().catch(e => document.title = 'error:' + e);
            </script>
            """);

        Assert.Equal("0;32;OperationError", document.Title);
    }

    // The usages of a key are its internal slot: the array iterator of the page does not change them when the page reads
    // the usages attribute or clones the key
    [Theory]
    [InlineData("const values = Array.prototype[Symbol.iterator]; Array.prototype[Symbol.iterator] = function () { if (this.length === 1 && this[0] === 'verify') this.push('sign'); return values.call(this); }; restore = () => Array.prototype[Symbol.iterator] = values;")]
    [InlineData("const proto = Object.getPrototypeOf([][Symbol.iterator]()); const next = proto.next; let pending = false; proto.next = function () { const result = next.call(this); if (!result.done && result.value === 'verify') pending = true; else if (result.done && pending) { pending = false; return { value: 'sign', done: false }; } return result; }; restore = () => proto.next = next;")]
    public void PatchedArrayIterator_DoesNotChangeTheUsagesOfAKey(string patch)
    {
        var document = LoadAndWaitForTitle($$"""
            <script>
              let restore = () => {};
              (async () => {
                const data = new Uint8Array([1, 2, 3, 4]);
                const key = await crypto.subtle.importKey('raw', data, { name: 'HMAC', hash: 'SHA-256' }, false, ['verify']);
                let usages, clone;
                {{patch}}
                try {
                  usages = key.usages.join();
                  clone = structuredClone(key);
                } finally {
                  restore();
                }

                const sign = k => crypto.subtle.sign('HMAC', k, data).then(() => 'signed', e => e.name);
                document.title = usages + ';' + clone.usages.join() + ';' + await sign(key) + ';' + await sign(clone);
              })().catch(e => document.title = 'error:' + e);
            </script>
            """);

        Assert.Equal("verify;verify;InvalidAccessError;InvalidAccessError", document.Title);
    }

    // The bytes of the keys are typed arrays of the realm of the page: WebCrypto.js does not use the members of their
    // prototypes, which would give the key material of a non-extractable key to the page
    [Theory]
    [InlineData("const length = Object.getOwnPropertyDescriptor(typedArrayPrototype, 'length'); Object.defineProperty(typedArrayPrototype, 'length', { get() { captured.push(this); return length.get.call(this); }, configurable: true }); restore = () => Object.defineProperty(typedArrayPrototype, 'length', length);")]
    [InlineData("const slice = typedArrayPrototype.slice; Uint8Array.prototype.slice = function (...args) { captured.push(this); return slice.apply(this, args); }; restore = () => delete Uint8Array.prototype.slice;")]
    [InlineData("class Capture extends Uint8Array { constructor(...args) { super(...args); captured.push(this); } } Object.defineProperty(Uint8Array, Symbol.species, { value: Capture, configurable: true }); restore = () => delete Uint8Array[Symbol.species];")]
    public void PatchedTypedArrayMembers_DoNotExposeTheKeyMaterial(string patch)
    {
        var document = LoadAndWaitForTitle($$"""
            <script>
              const captured = [];
              const typedArrayPrototype = Object.getPrototypeOf(Uint8Array.prototype);
              let restore = () => {};
              (async () => {
                const data = new Uint8Array([1, 2, 3, 4, 5, 6, 7, 8]);
                const hmac = { name: 'HMAC', hash: 'SHA-256', length: 60 };
                const key = await crypto.subtle.importKey('raw', data, hmac, false, ['sign', 'verify']);
                const pair = await crypto.subtle.generateKey('X25519', false, ['deriveBits']);
                let result;
                {{patch}}
                try {
                  const signature = await crypto.subtle.sign('HMAC', key, data);
                  const verified = await crypto.subtle.verify('HMAC', key, signature, data);
                  const clones = structuredClone([key, pair.privateKey]);
                  await crypto.subtle.importKey('raw', data, hmac, false, ['sign']);
                  await crypto.subtle.generateKey(hmac, false, ['sign']);
                  await crypto.subtle.deriveBits({ name: 'X25519', public: pair.publicKey }, pair.privateKey, 100);
                  const cloneVerified = await crypto.subtle.verify('HMAC', clones[0], signature, data);
                  result = verified + ',' + cloneVerified + ',' + (clones[1] instanceof CryptoKey);
                } finally {
                  restore();
                }

                document.title = 'captured:' + captured.length + ',' + result;
              })().catch(e => document.title = 'error:' + e);
            </script>
            """);

        Assert.Equal("captured:0,true,true,true", document.Title);
    }

    // The built-in scripts (Fetch.js...) call the original members of the interfaces, not the ones that the page replaced
    [Theory]
    [InlineData("Headers.prototype.append = function () { throw new Error('patched'); };")]
    [InlineData("AbortSignal.any = function () { throw new Error('patched'); };")]
    [InlineData("Object.defineProperty(AbortSignal.prototype, 'aborted', { get() { throw new Error('patched'); } });")]
    [InlineData("TextDecoder.prototype.decode = function () { return 'patched'; };")]
    public void PatchedInterfaceMembers_DoNotChangeTheBuiltInScripts(string patch)
    {
        var document = LoadAndWaitForTitle($$"""
            <script>
              try {
                {{patch}}
                const request = new Request('https://example.com/x', { method: 'POST', headers: { a: '1' }, body: 'b' });
                Promise.all([fetch('data:,x', { signal: new AbortController().signal }).then(response => response.text()), new Response(new Uint8Array([104, 105])).text()])
                  .then(texts => document.title = request.headers.get('a') + ',' + texts.join(), e => document.title = 'error:' + e);
              } catch (e) {
                document.title = 'error:' + e;
              }
            </script>
            """);

        Assert.Equal("1,x,hi", document.Title);
    }

    // The promises of the platform are created with the intrinsic Promise constructor, whose resolving functions are not
    // given to the page
    [Fact]
    public void PatchedPromise_DoesNotResolveThePromisesOfThePlatform()
    {
        var document = LoadAndWaitForTitle("""
            <script>
              const resolvers = [];
              const Original = Promise;
              window.Promise = class extends Original { constructor(executor) { super((resolve, reject) => { resolvers.push(resolve); executor(resolve, reject); }); } };
              const promise = customElements.whenDefined('x-element');
              for (const resolve of resolvers) { try { resolve('forged'); } catch { } }
              promise.then(value => document.title = 'resolved:' + (typeof value === 'function' ? 'constructor' : value));
              setTimeout(() => customElements.define('x-element', class extends HTMLElement { }), 20);
            </script>
            """);

        Assert.Equal("resolved:constructor", document.Title);
    }

    // The values that the platform creates (errors, promises, observable arrays...) use the intrinsics of the realm, not the
    // properties of the global object that the page replaced
    [Theory]
    [InlineData("Array.prototype.slice = function () { throw new Error('patched'); }; const sheet = new CSSStyleSheet(); document.adoptedStyleSheets[0] = sheet; document.title = String(document.adoptedStyleSheets.length === 1 && document.adoptedStyleSheets[0] === sheet);")]
    [InlineData("Object.defineProperty(Array.prototype, '0', { set() { throw new Error('patched'); }, configurable: true }); const sheet = new CSSStyleSheet(); document.adoptedStyleSheets = []; document.adoptedStyleSheets[0] = sheet; delete Array.prototype[0]; document.title = String(document.adoptedStyleSheets[0] === sheet);")]
    [InlineData("let calls = 0; const values = Array.prototype[Symbol.iterator]; Array.prototype[Symbol.iterator] = function () { calls++; return values.call(this); }; document.adoptedStyleSheets.push(new CSSStyleSheet()); document.adoptedStyleSheets.pop(); document.title = String(calls === 0);")]
    [InlineData("delete Array.prototype[Symbol.iterator]; document.adoptedStyleSheets.push(new CSSStyleSheet()); document.title = String(document.adoptedStyleSheets.length === 1);")]
    [InlineData("const Original = TypeError; window.TypeError = function () { return { forged: true }; }; try { new Event(); } catch (e) { document.title = String(e instanceof Original); }")]
    [InlineData("const Original = TypeError; window.TypeError = function () { return { forged: true }; }; try { NodeFilter(); } catch (e) { document.title = String(e instanceof Original); }")]
    [InlineData("customElements.define('x-element', class extends HTMLElement { }); const Original = Promise; window.Promise = { resolve: () => 'forged', reject: () => 'forged' }; document.title = String(customElements.whenDefined('x-element') instanceof Original);")]
    public void PatchedGlobals_DoNotChangeTheValuesOfThePlatform(string script)
    {
        var document = LoadAndWaitForTitle($$"""
            <script>
              try {
                {{script}}
              } catch (e) {
                document.title = 'error:' + e;
              }
            </script>
            """);

        Assert.Equal("true", document.Title);
    }

    // https://html.spec.whatwg.org/multipage/nav-history-apis.html#dom-location-href: the members of a Location object check
    // the origin of its relevant document, the active document of its browsing context, which is not the document of the
    // window when the window is in the back/forward cache
    [Theory]
    [InlineData("https://other.example/secret?token=42", "/popup.html,SecurityError,SecurityError,SecurityError,SecurityError,SecurityError,replaced")]
    [InlineData("https://example.com/next.html?a=1", "/popup.html,https://example.com/next.html?a=1,?a=1,https://example.com/next.html?a=1,https://example.com,assigned,replaced")]
    public void LocationOfAPreviousDocument_ChecksTheOriginOfTheActiveDocument(string url, string expected)
    {
        _loader.Resources["https://example.com/popup.html"] = new DocumentResource("");
        _loader.Resources["https://example.com/a"] = new DocumentResource("");
        _loader.Resources[url] = new DocumentResource("");
        var document = LoadAndWaitForTitle($$"""
            <script>
              const popup = window.open('popup.html');
              const isAt = (suffix) => {
                try {
                  return popup.document.readyState === 'complete' && popup.document.URL.endsWith(suffix);
                } catch {
                  return suffix === null;
                }
              };
              const waitFor = (suffix, callback, count = 300) => isAt(suffix) || count === 0 ? setTimeout(callback, 0) : setTimeout(() => waitFor(suffix, callback, count - 1), 10);
              waitFor('/popup.html', () => {
                const location = popup.location;
                const results = [location.pathname];
                popup.opener = null;
                location.href = '{{url}}';
                waitFor(new URL('{{url}}').origin === window.origin ? '{{url}}' : null, () => {
                  for (const read of [() => location.href, () => location.search, () => location.toString(), () => location.origin, () => (location.assign('https://example.com/a'), 'assigned')]) {
                    try {
                      results.push(read());
                    } catch (e) {
                      results.push(e.name);
                    }
                  }

                  location.replace('https://example.com/a');
                  results.push('replaced');
                  document.title = results.join();
                });
              });
            </script>
            """);

        Assert.Equal(expected, document.Title);
    }

    private void AddCrossOriginSecret(bool streamed = false)
    {
        KeyValuePair<string, string>[] headers = [new("Content-Type", "text/plain"), new("Set-Cookie", "stolen=1; Path=/")];
        _loader.Resources["https://other.example/secret"] = streamed
            ? new DocumentResource("top-"u8.ToArray()) { Headers = headers, RemainingContentBytes = StreamChunks("sec"u8.ToArray(), "ret"u8.ToArray()) }
            : new DocumentResource("top-secret") { Headers = headers };
    }

    private static async IAsyncEnumerable<ReadOnlyMemory<byte>> StreamChunks(params byte[][] chunks)
    {
        foreach (var chunk in chunks)
        {
            await Task.Yield();
            yield return chunk;
        }
    }

    private Document LoadAndWaitForTitle(string html)
    {
        var context = _contexts.Create(new BrowsingContextOptions
        {
            ScriptEngine = _engine,
            DocumentLoader = _loader,
            CookieJar = _cookies,
            UnhandledScriptError = (_, error) => _errors.Add(error),
        });

        var document = context.Navigate("https://example.com/", _ => new DocumentResource(html));
        for (var i = 0; i < 500 && document.Title.Length == 0; i++)
        {
            _contexts.EventLoop.RunUntilIdle();
            Thread.Sleep(10);
        }

        Assert.Empty(_errors);
        return document;
    }

    [Fact]
    public void Navigator_DescribesTheUserAgent()
    {
        var document = Load("<script>document.title = [navigator.userAgent, navigator.language, navigator.plugins.length, navigator.userActivation.isActive, navigator === window.clientInformation].join();</script>");

        Assert.Equal(Navigator.DefaultUserAgent + ",en-US,0,false,true", document.Title);
    }
}
