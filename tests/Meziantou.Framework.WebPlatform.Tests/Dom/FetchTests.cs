extern alias MeziantouFramework;

using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;
using System.Threading.Channels;
using MeziantouFramework::Meziantou.Framework.Diagnostics;
using Meziantou.Framework.WebPlatform.Dom;
using Meziantou.Framework.WebPlatform.Scripting;
using Meziantou.Framework.WebPlatform.Tests.Scripting;

namespace Meziantou.Framework.WebPlatform.Tests.Dom;

/// <summary>The Fetch Standard (Headers, fetch(), Request, Response) and XMLHttpRequest, with a stub loader.</summary>
public sealed class FetchTests : IDisposable
{
    private readonly BrowsingContextScope _contexts = new();
    private readonly List<ScriptError> _errors = [];
    private readonly ScriptEngine _engine = TestScriptEngines.Create();
    private readonly StubLoader _loader = new();

    public void Dispose()
    {
        _contexts.Dispose();
        TestScriptEngines.Dispose(_engine);
    }

    private Document Load(string html, CookieJar? cookieJar = null, WebAssembly.WebAssemblyRuntime? webAssembly = null)
    {
        var context = _contexts.Create(new BrowsingContextOptions
        {
            DocumentLoader = _loader,
            CookieJar = cookieJar,
            ScriptEngine = _engine,
            WebAssemblyRuntime = webAssembly,
            UnhandledScriptError = (_, error) => _errors.Add(error),
        });

        var document = context.Navigate("https://example.com/", _ => html);
        _contexts.EventLoop.RunUntilIdle();
        Assert.Empty(_errors);
        return document;
    }

    /// <summary>Runs the tasks of the event loop until the condition is true (a body read as it arrives is not awaited by RunUntilIdle).</summary>
    private async Task WaitUntilAsync(Func<bool> condition, Func<string> describe)
    {
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(30);
        while (true)
        {
            _contexts.EventLoop.RunUntilIdle();
            if (condition())
                return;

            if (DateTime.UtcNow > deadline)
                throw new TimeoutException(describe());

            await Task.Delay(5, TestContext.Current.CancellationToken);
        }
    }

    private const string StreamLogScript = """
        const log = [];
        const show = () => document.title = log.join('|');
        const decoder = new TextDecoder();
        async function readAll(response) {
          const reader = response.body.getReader();
          try {
            while (true) {
              const { done, value } = await reader.read();
              if (done) { log.push('done'); break; }
              log.push(decoder.decode(value));
              show();
            }
          } catch (e) {
            log.push(e.name);
          }

          show();
        }
        """;

    [Fact]
    public void Headers_CombinesTheValuesAndSortsTheNames()
    {
        var headers = new Headers([new KeyValuePair<string, string>("X-B", "1"), new("Set-Cookie", "a"), new("x-b", " 2 "), new("Set-Cookie", "b"), new("A", "c")]);
        Assert.Equal("1, 2", headers.Get("X-B"));
        Assert.True(headers.Has("x-b"));
        Assert.Null(headers.Get("missing"));
        Assert.Equal(["a", "b"], headers.GetSetCookie());
        Assert.Equal(["a: c", "set-cookie: a", "set-cookie: b", "x-b: 1, 2"], headers.Select(header => header.Key + ": " + header.Value));

        headers.Set("X-B", "3");
        headers.Delete("Set-Cookie");
        Assert.Equal(["a: c", "x-b: 3"], headers.Select(header => header.Key + ": " + header.Value));
    }

    [Fact]
    public void Headers_IterationSortsTheHeadersOnce()
    {
        var headers = new Headers();
        for (var i = 0; i < 1000; i++)
        {
            headers.Append("X-" + i.ToString(CultureInfo.InvariantCulture), "value");
        }

        // The iterators of the bindings read one pair at each step
        var allocated = GC.GetAllocatedBytesForCurrentThread();
        var count = 0;
        while (PairIterable.TryGetPair(headers, count, out _))
        {
            count++;
        }

        allocated = GC.GetAllocatedBytesForCurrentThread() - allocated;
        Assert.Equal(1000, count);
        Assert.True(allocated < 2_000_000, $"{allocated} bytes");
    }

    [Fact]
    public void PairIterables_IterationReadsThePairsByIndex()
    {
        // Reading the pairs from the first one at each step takes minutes
        const int Count = 1_000_000;
        var searchParams = new UrlSearchParams();
        var formData = new FormData();
        for (var i = 0; i < Count; i++)
        {
            searchParams.Append("a", "b");
            formData.Append("a", "b");
        }

        for (var i = 0; i < Count; i++)
        {
            Assert.True(PairIterable.TryGetPair(searchParams, i, out _));
            Assert.True(PairIterable.TryGetPair(formData, i, out _));
        }

        Assert.False(PairIterable.TryGetPair(searchParams, Count, out _));
        Assert.False(PairIterable.TryGetPair(formData, Count, out _));
    }

    [Fact]
    public void PairIterables_IterationSeesTheChanges()
    {
        var document = Load("""
            <script>
              const results = [];
              function iterate(list, change) {
                const names = [];
                for (const [name, value] of list) {
                  names.push(name + value);
                  if (names.length === 2) change(list);
                }

                results.push(names.join());
              }

              for (const create of [() => new Headers([['a', '1'], ['b', '1'], ['d', '1']]), () => new URLSearchParams('a=1&b=1&d=1'), () => { const data = new FormData(); data.append('a', '1'); data.append('b', '1'); data.append('d', '1'); return data; }]) {
                iterate(create(), list => list.append('e', '1'));
                iterate(create(), list => list.append('c', '1'));
                iterate(create(), list => list.set('d', '2'));
                iterate(create(), list => list.delete('d'));
                iterate(create(), list => list.delete('a'));
              }

              document.title = results.join('|');
            </script>
            """);

        // The headers are sorted by name: the one added before the position of the iteration moves the others
        Assert.Equal("a1,b1,d1,e1|a1,b1,c1,d1|a1,b1,d2|a1,b1|a1,b1|a1,b1,d1,e1|a1,b1,d1,c1|a1,b1,d2|a1,b1|a1,b1|a1,b1,d1,e1|a1,b1,d1,c1|a1,b1,d2|a1,b1|a1,b1", document.Title);
    }

    [Fact]
    public void Headers_InvalidNameOrValue_ThrowsTypeError()
    {
        var headers = new Headers();
        Assert.Throws<TypeErrorException>(() => headers.Append("a b", "c"));
        Assert.Throws<TypeErrorException>(() => headers.Append("a", "b\nc"));
        Assert.Throws<TypeErrorException>(() => new Headers([(IReadOnlyList<string>)["a"]]));
    }

    [Fact]
    public void Fetch_ReadsTheResponse()
    {
        _loader.Responses["https://example.com/data.json"] = new DocumentResource("{\"a\": 1}") { Headers = [new("Content-Type", "application/json"), new("X-Test", "value")] };
        var document = Load("""
            <script>
              fetch('data.json').then(async response => {
                const json = await response.json();
                document.title = [response.status, response.statusText, response.ok, response.type, response.url, response.headers.get('x-test'), json.a, response.bodyUsed].join('|');
              });
            </script>
            """);
        Assert.Equal("200|OK|true|basic|https://example.com/data.json|value|1|true", document.Title);

        var request = Assert.Single(_loader.Requests, request => request.Url == "https://example.com/data.json");
        Assert.Equal(RequestDestination.Empty, request.Destination);
        Assert.False(request.FollowRedirects);
        Assert.Contains(new KeyValuePair<string, string>("Accept", "*/*"), request.Headers);
    }

    [Fact]
    public void Fetch_IsTraced()
    {
        using var listener = new ScopedActivityListener(new ScopedActivityListenerOptions
        {
            SourceNames = ["Meziantou.Framework.WebPlatform"],
            SamplingResult = ActivitySamplingResult.AllDataAndRecorded,
        });

        _loader.Responses["https://example.com/data.json"] = new DocumentResource("{}");
        var document = Load("""
            <script>
              Promise.all([fetch('data.json'), fetch('missing.json').catch(e => e)]).then(() => document.title = 'done');
            </script>
            """);
        Assert.Equal("done", document.Title);

        var fetches = listener.Activities.Where(activity => activity.OperationName == "webplatform.fetch").ToArray();
        var data = Assert.Single(fetches, activity => Equals(activity.GetTagItem("url.full"), "https://example.com/data.json"));
        Assert.Equal("GET", data.GetTagItem("http.request.method"));
        Assert.Equal("https", data.GetTagItem("url.scheme"));
        Assert.Equal("empty", data.GetTagItem("webplatform.fetch.destination"));
        Assert.Equal(200, data.GetTagItem("http.response.status_code"));
        Assert.Equal(ActivityStatusCode.Unset, data.Status);

        var missing = Assert.Single(fetches, activity => Equals(activity.GetTagItem("url.full"), "https://example.com/missing.json"));
        Assert.Equal(ActivityStatusCode.Error, missing.Status);
        Assert.Equal("network_error", missing.GetTagItem("error.type"));
    }

    [Fact]
    public void Fetch_SendsTheMethodTheHeadersAndTheBody()
    {
        _loader.Responses["https://example.com/post"] = new DocumentResource("ok");
        var document = Load("""
            <script>
              fetch('post', { method: 'POST', headers: { 'X-Custom': 'a' }, body: new URLSearchParams('a=b c') }).then(response => response.text()).then(text => { document.title = text; });
            </script>
            """);
        Assert.Equal("ok", document.Title);

        var request = Assert.Single(_loader.Requests, request => request.Url == "https://example.com/post");
        Assert.Equal("POST", request.Method);
        Assert.Equal("a=b+c", Encoding.UTF8.GetString(request.Body!.Value.Span));
        Assert.Contains(new KeyValuePair<string, string>("X-Custom", "a"), request.Headers);
        Assert.Contains(new KeyValuePair<string, string>("Content-Type", "application/x-www-form-urlencoded;charset=UTF-8"), request.Headers);
        Assert.Contains(new KeyValuePair<string, string>("Origin", "https://example.com"), request.Headers);
    }

    [Fact]
    public void Fetch_CrossOriginWithoutCors_IsANetworkError()
    {
        _loader.Responses["https://other.example/denied"] = new DocumentResource("secret");
        _loader.Responses["https://other.example/allowed"] = new DocumentResource("public") { Headers = [new("Access-Control-Allow-Origin", "*")] };
        var document = Load("""
            <script>
              Promise.all([
                fetch('https://other.example/denied').then(() => 'resolved', e => e.name),
                fetch('https://other.example/allowed').then(r => r.type + ':' + r.status),
                fetch('https://other.example/denied', { mode: 'no-cors' }).then(r => r.type + ':' + r.status),
              ]).then(results => { document.title = results.join('|'); });
            </script>
            """);
        Assert.Equal("TypeError|cors:200|opaque:0", document.Title);
    }

    [Fact]
    public void Fetch_FollowsTheRedirects()
    {
        _loader.Responses["https://example.com/redirect"] = new DocumentResource("") { StatusCode = 302, Headers = [new("Location", "/final")] };
        _loader.Responses["https://example.com/final"] = new DocumentResource("final");
        var document = Load("""
            <script>
              Promise.all([
                fetch('redirect').then(async r => [r.url, r.redirected, await r.text()].join()),
                fetch('redirect', { redirect: 'manual' }).then(r => r.type + ':' + r.status),
                fetch('redirect', { redirect: 'error' }).then(() => 'resolved', e => e.name),
              ]).then(results => { document.title = results.join('|'); });
            </script>
            """);
        Assert.Equal("https://example.com/final,true,final|opaqueredirect:0|TypeError", document.Title);
    }

    [Fact]
    public void Fetch_SubresourceWithUrlCredentials_AnswersTheChallengeAndRemembersThem()
    {
        _loader.Handler = request => !request.Url.EndsWith("/secured.js", StringComparison.Ordinal) ? null
            : HeaderList.Get(request.Headers, "Authorization") == "Basic dXNlcjpwYXNz"
                ? new DocumentResource("document.title += 'ok;'") { Headers = [new("Content-Type", "text/javascript")] }
                : new DocumentResource("") { StatusCode = 401, Headers = [new("WWW-Authenticate", "Basic")] };
        var document = Load("""
            <script src="https://user:pass@example.com/secured.js"></script>
            <script src="https://example.com/secured.js"></script>
            """);

        // The credentials of the URL answer the challenge, and the authentication entry is used by the URL without credentials
        Assert.Equal("ok;ok;", document.Title);
    }

    [Fact]
    public void Fetch_CrossOriginSubresourceWithUrlCredentials_DoesNotRememberThem()
    {
        _loader.Handler = request => !request.Url.EndsWith("/secured.js", StringComparison.Ordinal) ? null
            : HeaderList.Get(request.Headers, "Authorization") == "Basic dXNlcjpwYXNz"
                ? new DocumentResource("document.title += 'ok;'") { Headers = [new("Content-Type", "text/javascript")] }
                : new DocumentResource("") { StatusCode = 401, Headers = [new("WWW-Authenticate", "Basic")] };
        var document = Load("""
            <script src="https://user:pass@other.example/secured.js"></script>
            <script src="https://other.example/secured.js"></script>
            """);

        // A page cannot choose the credentials that the requests of the other pages send to another origin
        Assert.Equal("ok;", document.Title);
    }

    [Fact]
    public void Fetch_ClearSiteDataCookies_ClearsTheAuthenticationEntries()
    {
        _loader.Handler = request => request.Url.EndsWith("/logout.js", StringComparison.Ordinal)
            ? new DocumentResource("document.title += 'logout;'") { Headers = [new("Content-Type", "text/javascript"), new("Clear-Site-Data", "\"cookies\"")] }
            : !request.Url.EndsWith("/secured.js", StringComparison.Ordinal) ? null
            : HeaderList.Get(request.Headers, "Authorization") == "Basic dXNlcjpwYXNz"
                ? new DocumentResource("document.title += 'ok;'") { Headers = [new("Content-Type", "text/javascript")] }
                : new DocumentResource("") { StatusCode = 401, Headers = [new("WWW-Authenticate", "Basic")] };
        var document = Load("""
            <script src="https://user:pass@example.com/secured.js"></script>
            <script src="https://example.com/logout.js"></script>
            <script src="https://example.com/secured.js"></script>
            """);

        // The request after the logout has no credentials
        Assert.Equal("ok;logout;", document.Title);
    }

    [Fact]
    public void Fetch_DataAndBlobUrls()
    {
        var document = Load("""
            <script>
              Promise.all([
                fetch('data:text/plain,hello').then(r => r.text()),
                fetch(URL.createObjectURL(new Blob(['blob'], { type: 'text/plain' }))).then(async r => r.headers.get('content-type') + ':' + await r.text()),
              ]).then(results => { document.title = results.join('|'); });
            </script>
            """);
        Assert.Equal("hello|text/plain:blob", document.Title);
    }

    [Fact]
    public void Fetch_DanglingMarkup_ScriptApisAreAllowed()
    {
        _loader.Responses["https://example.com/data?%3C"] = new DocumentResource("brace");
        _loader.Responses["https://example.com/data"] = new DocumentResource("newline");
        _loader.Responses["https://example.com/data?%3Cx"] = new DocumentResource("tab");
        var document = Load("""
            <script>
              Promise.all([
                fetch('data?<').then(r => r.text()),
                fetch('da\nta').then(r => r.text()),
                fetch(' \n data \n ').then(r => r.text()),
                fetch('data?\n<').then(() => 'resolved', e => e.name),
                fetch('data?<\tx').then(() => 'resolved', e => e.name),
                fetch(new Request('data?\r<')).then(() => 'resolved', e => e.name),
              ]).then(results => { document.title = results.join('|'); });
            </script>
            """);
        Assert.Equal("brace|newline|newline|resolved|resolved|resolved", document.Title);
    }

    [Fact]
    public void Fetch_DanglingMarkup_ElementsDoNotRequestTheUrl()
    {
        _loader.Handler = request => request.Url.StartsWith("https://evil.example/", StringComparison.Ordinal) ? new DocumentResource("") { Headers = [new("Access-Control-Allow-Origin", "*")] } : null;

        // The URL of each element has a newline and a "<" (the markup that follows an attribute whose quote is not closed),
        // except the URLs of the "allowed" elements, which have a "<" only
        var document = Load("""
            <script src="https://evil.example/classic?x=
            <secret>"></script>
            <script src="https://evil.example/classic?allowed=<"></script>
            <script type="module" src="https://evil.example/module?x=
            <secret>"></script>
            <script type="module" src="https://evil.example/module?allowed=<"></script>
            <img src="https://evil.example/img?x=
            <secret>">
            <img src="https://evil.example/img?allowed=<">
            <link rel="stylesheet" href="https://evil.example/link?x=
            <secret>">
            <link rel="stylesheet" href="https://evil.example/link?allowed=<">
            <iframe src="https://evil.example/iframe?x=
            <secret>"></iframe>
            <iframe src="https://evil.example/iframe?allowed=<"></iframe>
            """);

        var requested = _loader.Requests.Select(request => request.Url).Where(url => url.StartsWith("https://evil.example/", StringComparison.Ordinal)).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal);
        Assert.Equal(
            [
                "https://evil.example/classic?allowed=%3C",
                "https://evil.example/iframe?allowed=%3C",
                "https://evil.example/img?allowed=%3C",
                "https://evil.example/link?allowed=%3C",
                "https://evil.example/module?allowed=%3C",
            ],
            requested);
    }

    [Fact]
    public void DanglingMarkup_NavigationsAndScriptRequestsAreAllowed()
    {
        _loader.Handler = request => request.Url.StartsWith("https://example.com/api", StringComparison.Ordinal) ? new DocumentResource("") : null;
        Load("""
            <iframe name="open"></iframe>
            <iframe name="replace"></iframe>
            <iframe name="navigate"></iframe>
            <script>
              const xhr = new XMLHttpRequest();
              xhr.open('GET', 'api-xhr?\n<');
              xhr.send();
              new EventSource('api-eventsource?\n<');
              navigator.sendBeacon('api-beacon?\n<');
              window.open('api-open?\n<', 'open');
              frames[1].location.replace(new String('api-replace?\n<'));
              frames[2].location.href = 'api-href?\n<';
            </script>
            <iframe src="api-iframe?
            <secret>"></iframe>
            <a href="api-link?
            <secret>">link</a>
            <script>document.querySelector('a').click();</script>
            """);

        var requested = _loader.Requests.Select(request => request.Url).Where(url => url.Contains("/api-", StringComparison.Ordinal)).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal);
        Assert.Equal(
            [
                "https://example.com/api-beacon?%3C",
                "https://example.com/api-eventsource?%3C",
                "https://example.com/api-href?%3C",
                "https://example.com/api-open?%3C",
                "https://example.com/api-replace?%3C",
                "https://example.com/api-xhr?%3C",
            ],
            requested);
    }

    [Fact]
    public void PlatformObjects_AreCreatedInTheRelevantRealm()
    {
        var document = Load("""
            <body><iframe srcdoc="<!DOCTYPE html><p class=x>text</p><form><input type=radio name=r><input type=radio name=r></form>"></iframe>
            <script>
              onload = () => {
                const w = frames[0], d = w.document, range = d.createRange();
                const getter = (type, name) => Object.getOwnPropertyDescriptor(type.prototype, name).get;
                const objects = {
                  querySelectorAll: Document.prototype.querySelectorAll.call(d, 'p'),
                  createEvent: Document.prototype.createEvent.call(d, 'Event'),
                  createRange: Document.prototype.createRange.call(d),
                  createNodeIterator: Document.prototype.createNodeIterator.call(d, d),
                  createTreeWalker: Document.prototype.createTreeWalker.call(d, d),
                  cloneRange: Range.prototype.cloneRange.call(range),
                  childNodes: getter(Node, 'childNodes').call(d.body),
                  classList: getter(Element, 'classList').call(d.querySelector('p')),
                  namedItem: HTMLFormControlsCollection.prototype.namedItem.call(d.forms[0].elements, 'r'),
                };
                const wrong = Object.keys(objects).filter(name => !(objects[name] instanceof w.Object) || objects[name] instanceof Object);
                const same = [['getElementsByTagName', 'p'], ['getElementsByTagNameNS', null, 'p'], ['getElementsByClassName', 'x']]
                  .every(([name, ...args]) => { const list = Document.prototype[name].call(d, ...args); return list === d[name](...args) && list instanceof w.HTMLCollection; });
                document.title = wrong.join() + '|' + same + '|' + (new w.Document().createRange() instanceof w.Range);
              };
            </script>
            """);
        Assert.Equal("|true|true", document.Title);
    }

    [Fact]
    public void UserAgentEvents_ExplicitRealmIsNotTheRealmOfTheirTarget()
    {
        var document = Load("""
            <body><iframe srcdoc="<!DOCTYPE html><p></p>"></iframe>
            <script>
              onload = () => {
                const p = document.body.appendChild(document.adoptNode(frames[0].document.querySelector("p")));
                p.addEventListener("animationend", event => { document.title = (p instanceof Node) + "|" + (event instanceof Event); });
              };
            </script>
            """);
        document.QuerySelector("p")!.DispatchEvent(new Meziantou.Framework.WebPlatform.Animations.AnimationEvent("animationend") { RealmWindow = document.DefaultView });
        Assert.Equal("false|true", document.Title);
    }

    [Fact]
    public void NestedPlatformObjects_AreCreatedInTheRelevantRealm()
    {
        var document = Load("""
            <body><iframe srcdoc="<!DOCTYPE html><p>text</p>"></iframe>
            <script>
              onload = () => {
                const w = frames[0], d = w.document, p = d.querySelector('p');
                const result = [];
                const check = (name, value) => { if (!(value instanceof w.Object) || value instanceof Object) result.push(name); };

                // A sequence: the array is created in the current realm, its items in the relevant realm
                const observer = new w.MutationObserver(() => {});
                observer.observe(p, { attributes: true });
                p.id = 'a';
                const records = MutationObserver.prototype.takeRecords.call(observer);
                if (!(records instanceof Array)) result.push('array');
                check('sequence', records[0]);

                // A union, a pair iterator and a sequence of unions
                const data = new w.FormData();
                data.append('a', new w.Blob(['1']));
                data.append('b', new w.Blob(['2']));
                data.append('c', new w.Blob(['3']));
                check('union', FormData.prototype.get.call(data, 'a'));
                check('iterator', [...FormData.prototype.entries.call(data)][1][1]);
                check('sequence of unions', FormData.prototype.getAll.call(data, 'c')[0]);

                // any
                const controller = new w.AbortController();
                AbortController.prototype.abort.call(controller);
                check('any', Object.getOwnPropertyDescriptor(AbortSignal.prototype, 'reason').get.call(controller.signal));

                // Promises. The code that runs when the promise is resolved is not affected by the realm of the value
                let range;
                Object.defineProperty(w.Object.prototype, 'then', { configurable: true, get() { range ??= document.createRange(); return undefined; } });
                const promise = Permissions.prototype.query.call(w.navigator.permissions, { name: 'geolocation' });
                promise.then(status => {
                  delete w.Object.prototype.then;
                  check('promise', status);
                  if (range !== undefined && !(range instanceof Range)) result.push('then');
                  document.title = 'done|' + result.join();
                }, e => { document.title = 'rejected ' + e; });
              };
            </script>
            """);
        Assert.Equal("done|", document.Title);
    }

    [Fact]
    public void UserAgentEvents_AreCreatedInTheRealmOfTheirTarget()
    {
        var document = Load("""
            <body><iframe srcdoc="<!DOCTYPE html><p></p>"></iframe>
            <script>
              onload = () => {
                const w = frames[0], p = w.document.querySelector('p');
                p.addEventListener('click', event => { document.title = (event instanceof w.Event) + '|' + (event instanceof Event); });
                p.click();
              };
            </script>
            """);
        Assert.Equal("true|false", document.Title);
    }

    [Fact]
    public void Fetch_DanglingMarkup_BaseUrlAndBodyBackground()
    {
        _loader.Handler = request => request.Url.StartsWith("https://evil.example/", StringComparison.Ordinal) ? new DocumentResource("") { Headers = [new("Access-Control-Allow-Origin", "*")] } : null;

        // The URLs that depend on the base URL, whose href had a newline and a "<", are not requested: an empty URL (the base URL
        // itself), "https:" (which copies its path and query), and the image of the background attribute, which a CSS value
        // would no longer flag. An absolute URL does not depend on it.
        var document = Load("""
            <base href="https://evil.example/base?x=
            <secret>">
            <body background="#bg">
            <script>
              Promise.all([fetch(''), fetch('https:')].map(p => p.then(() => 'resolved', e => e.name))).then(results => { document.title = results.join('|') + '|' + getComputedStyle(document.body).backgroundImage + '|' + fetch('https://evil.example/absolute').then(() => {}); });
            </script>
            """);

        Assert.Equal("TypeError|TypeError|none|[object Promise]", document.Title);
        Assert.Equal(["https://evil.example/absolute"], _loader.Requests.Select(request => request.Url).Where(url => url.StartsWith("https://evil.example/", StringComparison.Ordinal)).Distinct(StringComparer.Ordinal));
    }

    [Fact]
    public void Fetch_Abort_RejectsWithTheReason()
    {
        _loader.Responses["https://example.com/data"] = new DocumentResource("data");
        var document = Load("""
            <script>
              const controller = new AbortController();
              fetch('data', { signal: controller.signal }).then(() => { document.title = 'resolved'; }, e => { document.title = e.name; });
              controller.abort();
            </script>
            """);
        Assert.Equal("AbortError", document.Title);
    }

    [Fact]
    public void RequestAndResponse()
    {
        var document = Load("""
            <script>
              const request = new Request('a?b', { method: 'post', body: 'body', headers: [['X-A', '1']] });
              const clone = request.clone();
              const response = new Response(new Blob(['{"x":2}'], { type: 'application/json' }), { status: 201, headers: { 'X-B': '2' } });
              Promise.all([clone.text(), response.json()]).then(([text, json]) => {
                document.title = [request.method, request.url, request.headers.get('x-a'), request.headers.get('content-type'), text, request.bodyUsed, clone.bodyUsed,
                  response.status, response.headers.get('content-type'), json.x, Response.error().type, Response.redirect('/x', 301).headers.get('location')].join('|');
              });
            </script>
            """);
        Assert.Equal("POST|https://example.com/a?b|1|text/plain;charset=UTF-8|body|false|true|201|application/json|2|error|https://example.com/x", document.Title);
    }

    [Fact]
    public void Response_EmptyFormData_RoundTrips()
    {
        var document = Load("""
            <script>
              (async () => {
                const text = await new Response(new FormData()).text();
                const boundary = text.slice(2, -4);
                const formData = await new Response(text, { headers: [['Content-Type', 'multipart/form-data; boundary=' + boundary]] }).formData();
                const invalid = await new Response('--b--b--\r\n', { headers: [['Content-Type', 'multipart/form-data; boundary=b']] }).formData().then(() => 'resolved', e => e.name);
                document.title = [text === '--' + boundary + '--\r\n', [...formData].length, invalid].join('|');
              })();
            </script>
            """);
        Assert.Equal("true|0|TypeError", document.Title);
    }

    [Fact]
    public void Response_Blob_TypeIsTheSerializedMimeType()
    {
        var document = Load("""
            <script>
              (async () => {
                const types = [];
                for (const contentType of ['TEXT/HTML;CHARSET=GBK', 'text/html;test=ÿ;charset=gbk', 'text/html;x=(;charset=gbk', 'invalid', 'Multipart/Form-Data;  Boundary=ABC']) {
                  types.push((await new Response(null, { headers: [['Content-Type', contentType]] }).blob()).type);
                }
                document.title = types.join('|');
              })();
            </script>
            """);
        Assert.Equal("text/html;charset=GBK|text/html;test=\"ÿ\";charset=gbk|text/html;x=\"(\";charset=gbk||multipart/form-data;boundary=ABC", document.Title);
    }

    [Fact]
    public void XmlHttpRequest_Asynchronous()
    {
        _loader.Responses["https://example.com/text"] = new DocumentResource("hello") { Headers = [new("Content-Type", "text/plain"), new("X-Test", "1")] };
        var document = Load("""
            <script>
              const xhr = new XMLHttpRequest();
              const events = [];
              xhr.onreadystatechange = () => events.push('rs' + xhr.readyState);
              for (const type of ['loadstart', 'progress', 'load', 'loadend']) xhr.addEventListener(type, () => events.push(type));
              xhr.onloadend = () => { document.title = [events.join(' '), xhr.status, xhr.statusText, xhr.responseText, xhr.responseURL, xhr.getResponseHeader('x-test'), xhr.getAllResponseHeaders().replaceAll('\r\n', ';')].join('|'); };
              xhr.open('GET', 'text');
              xhr.send();
            </script>
            """);
        Assert.Equal("rs1 loadstart rs2 rs3 progress rs4 load loadend|200|OK|hello|https://example.com/text|1|content-type: text/plain;x-test: 1;", document.Title);
    }

    [Fact]
    public void XmlHttpRequest_Synchronous()
    {
        _loader.Responses["https://example.com/echo"] = new DocumentResource("<root><a/></root>") { Headers = [new("Content-Type", "application/xml")] };
        var document = Load("""
            <script>
              const xhr = new XMLHttpRequest();
              xhr.open('POST', 'echo', false);
              xhr.setRequestHeader('X-Custom', 'value');
              xhr.send('body');
              document.title = [xhr.readyState, xhr.responseXML.documentElement.localName, xhr.responseXML.contentType].join('|');
            </script>
            """);
        Assert.Equal("4|root|application/xml", document.Title);

        var request = Assert.Single(_loader.Requests, request => request.Url == "https://example.com/echo");
        Assert.True(request.IsSynchronous);
        Assert.Equal("body", Encoding.UTF8.GetString(request.Body!.Value.Span));
        Assert.Contains(new KeyValuePair<string, string>("X-Custom", "value"), request.Headers);
        Assert.Contains(new KeyValuePair<string, string>("Content-Type", "text/plain;charset=UTF-8"), request.Headers);
    }

    [Fact]
    public void XmlHttpRequest_ResponseTypes()
    {
        _loader.Responses["https://example.com/json"] = new DocumentResource("{\"a\":[1,2]}") { Headers = [new("Content-Type", "application/json")] };
        _loader.Responses["https://example.com/html"] = new DocumentResource("<title>t</title>") { Headers = [new("Content-Type", "text/html")] };
        var document = Load("""
            <script>
              function load(url, type) {
                return new Promise(resolve => {
                  const xhr = new XMLHttpRequest();
                  xhr.open('GET', url);
                  xhr.responseType = type;
                  xhr.responseType = 'invalid';
                  xhr.onload = () => resolve(xhr.response);
                  xhr.send();
                });
              }

              Promise.all([load('json', 'json'), load('html', 'document'), load('json', 'arraybuffer'), load('json', 'blob')]).then(([json, doc, buffer, blob]) => {
                document.title = [json.a.join(), doc.title, buffer.byteLength, blob.type, blob.size].join('|');
              });
            </script>
            """);
        Assert.Equal("1,2|t|11|application/json|11", document.Title);
    }

    [Fact]
    public void XmlHttpRequest_DocumentResponse_TheEncodingIsNotDetected()
    {
        // Japanese text in Shift_JIS: the encoding of a document response is the charset of the response, else the one the
        // prescan finds, else UTF-8 (https://xhr.spec.whatwg.org/#document-response)
        byte[] body = [.. "<p>"u8, 0x82, 0xB1, 0x82, 0xEA, 0x82, 0xCD, 0x95, 0xB6, 0x8E, 0x9A, 0x8E, 0xC0, 0x8C, 0xB1, 0x82, 0xC5, 0x82, 0xB7, 0x81, 0x42];
        _loader.Responses["https://example.com/html"] = new DocumentResource(body) { Headers = [new("Content-Type", "text/html")] };
        var document = Load("""
            <script>
              const xhr = new XMLHttpRequest();
              xhr.open('GET', 'html');
              xhr.responseType = 'document';
              xhr.onload = () => { document.title = xhr.response.characterSet; };
              xhr.send();
            </script>
            """);
        Assert.Equal("UTF-8", document.Title);
    }

    [Fact]
    public void XmlHttpRequest_NetworkError()
    {
        var document = Load("""
            <script>
              const xhr = new XMLHttpRequest();
              const events = [];
              for (const type of ['load', 'error', 'loadend']) xhr.addEventListener(type, () => events.push(type));
              xhr.onloadend = () => { document.title = events.join(' ') + '|' + xhr.status; };
              xhr.open('GET', 'https://other.example/missing');
              xhr.send();
            </script>
            """);
        Assert.Equal("error loadend|0", document.Title);
    }

    [Fact]
    public void XmlHttpRequest_UploadListenersOnlyPreflightAsynchronousRequestsWithABody()
    {
        _loader.Responses["https://other.example/data"] = new DocumentResource("ok")
        {
            Headers = [new("Access-Control-Allow-Origin", "https://example.com"), new("Access-Control-Allow-Methods", "POST")],
        };
        var document = Load("""
            <script>
              function send(method, body, async) {
                return new Promise(resolve => {
                  const xhr = new XMLHttpRequest();
                  xhr.open(method, 'https://other.example/data', async);
                  xhr.upload.addEventListener('progress', () => {});
                  xhr.onloadend = () => resolve(xhr.status);
                  xhr.send(body);
                  if (!async) resolve(xhr.status);
                });
              }

              (async () => {
                const statuses = [];
                statuses.push(await send('GET', null, true));
                statuses.push(await send('POST', null, true));
                statuses.push(await send('POST', 'body', false));
                statuses.push(await send('POST', 'body', true));
                document.title = statuses.join();
              })();
            </script>
            """);
        Assert.Equal("200,200,200,200", document.Title);
        Assert.Equal(["GET", "POST", "POST", "OPTIONS", "POST"], _loader.Requests.Where(request => request.Url == "https://other.example/data").Select(request => request.Method));
    }

    [Theory]
    [InlineData(null, "200")]
    [InlineData("", "0")]
    [InlineData(" , ", "0")]
    public void XmlHttpRequest_UploadListenersPreflight_AnEmptyAllowMethodsHeaderAllowsNoMethod(string? allowMethods, string expectedStatus)
    {
        // Only a missing Access-Control-Allow-Methods header allows the method of a request that has upload listeners
        _loader.Responses["https://other.example/data"] = new DocumentResource("ok")
        {
            Headers = allowMethods is null ? [new("Access-Control-Allow-Origin", "https://example.com")] : [new("Access-Control-Allow-Origin", "https://example.com"), new("Access-Control-Allow-Methods", allowMethods)],
        };
        var document = Load("""
            <script>
              const xhr = new XMLHttpRequest();
              xhr.open('PUT', 'https://other.example/data');
              xhr.upload.addEventListener('progress', () => {});
              xhr.onloadend = () => document.title = xhr.status;
              xhr.send('body');
            </script>
            """);
        Assert.Equal(expectedStatus, document.Title);
    }

    [Fact]
    public async Task Fetch_StreamsTheResponseBody()
    {
        var chunks = Channel.CreateUnbounded<ReadOnlyMemory<byte>>();
        _loader.Responses["https://example.com/stream"] = new DocumentResource("a"u8.ToArray()) { Headers = [new("Content-Type", "text/plain")], RemainingContentBytes = chunks.Reader.ReadAllAsync() };
        var document = Load($$"""
            <script>
              {{StreamLogScript}}
              fetch('stream').then(response => { log.push('response:' + response.status); show(); return readAll(response); });
            </script>
            """);

        // fetch() resolves once the headers are received, and the chunks are read as they arrive
        await WaitUntilAsync(() => document.Title == "response:200|a", () => document.Title);
        Assert.True(Assert.Single(_loader.Requests, request => request.Url == "https://example.com/stream").StreamsResponseBody);

        chunks.Writer.TryWrite("b"u8.ToArray());
        await WaitUntilAsync(() => document.Title == "response:200|a|b", () => document.Title);

        chunks.Writer.TryWrite(ReadOnlyMemory<byte>.Empty);
        chunks.Writer.TryWrite("c"u8.ToArray());
        chunks.Writer.TryComplete();
        await WaitUntilAsync(() => document.Title.EndsWith("|done", StringComparison.Ordinal), () => document.Title);
        Assert.Equal("response:200|a|b|c|done", document.Title);
    }

    [Fact]
    public async Task Fetch_BodyFailingAfterTheResponse_ErrorsTheStream()
    {
        var chunks = Channel.CreateUnbounded<ReadOnlyMemory<byte>>();
        _loader.Responses["https://example.com/stream"] = new DocumentResource("a"u8.ToArray()) { RemainingContentBytes = chunks.Reader.ReadAllAsync() };
        var document = Load($$"""
            <script>
              {{StreamLogScript}}
              fetch('stream').then(response => readAll(response), e => { log.push('rejected:' + e.name); show(); });
            </script>
            """);

        await WaitUntilAsync(() => document.Title == "a", () => document.Title);
        chunks.Writer.TryComplete(new IOException("The chunked encoding is invalid"));
        await WaitUntilAsync(() => document.Title != "a", () => document.Title);
        Assert.Equal("a|TypeError", document.Title);
    }

    [Fact]
    public async Task Fetch_AbortAfterTheResponse_StopsReadingTheBody()
    {
        var body = new TrackedBody();
        _loader.Responses["https://example.com/stream"] = new DocumentResource("a"u8.ToArray()) { RemainingContentBytes = body };
        var document = Load($$"""
            <script>
              {{StreamLogScript}}
              const controller = new AbortController();
              fetch('stream', { signal: controller.signal }).then(response => {
                readAll(response);
                window.abortFetch = () => controller.abort();
              });
            </script>
            """);

        await WaitUntilAsync(() => document.Title == "a" && body.IsReading, () => document.Title);
        TestScriptEngines.Evaluate(_engine, document.DefaultView!, "abortFetch()");
        await WaitUntilAsync(() => document.Title == "a|AbortError" && body.IsDisposed, () => document.Title + ":" + body.IsDisposed);
        Assert.True(body.WasCanceled);
    }

    [Theory]
    [InlineData("const reader = response.clone(); response.body.cancel()")]
    [InlineData("const reader = response; response.clone().body.cancel()")]
    [InlineData("const other = response.clone(); const reader = response.clone(); response.body.cancel(); other.body.cancel()")]
    public async Task Fetch_AbortAfterABodyOfACloneIsCanceled_StopsReadingTheOtherOne(string script)
    {
        var body = new TrackedBody();
        _loader.Responses["https://example.com/stream"] = new DocumentResource("a"u8.ToArray()) { RemainingContentBytes = body };
        var document = Load($$"""
            <script>
              {{StreamLogScript}}
              const controller = new AbortController();
              fetch('stream', { signal: controller.signal }).then(response => {
                {{script}};
                readAll(reader);
                window.abortFetch = () => controller.abort();
              });
            </script>
            """);

        await WaitUntilAsync(() => document.Title == "a" && body.IsReading, () => document.Title);
        Assert.False(body.WasCanceled);
        TestScriptEngines.Evaluate(_engine, document.DefaultView!, "abortFetch()");
        await WaitUntilAsync(() => document.Title == "a|AbortError" && body.IsDisposed, () => document.Title + ":" + body.IsDisposed);
        Assert.True(body.WasCanceled);
    }

    [Fact]
    public async Task Fetch_CompletedFetches_AreNotKeptByTheSignal()
    {
        _loader.Responses["https://example.com/data"] = new DocumentResource("abc"u8.ToArray());
        var document = Load("""
            <script>
              const controller = new AbortController();
              const references = [];
              (async () => {
                for (let i = 0; i < 30; i++) {
                  const response = await fetch('data', { signal: controller.signal });
                  references.push(new WeakRef(response));
                  if (await response.text() !== 'abc') throw new Error('body');
                }
                document.title = 'done';
              })();
            </script>
            """);

        await WaitUntilAsync(() => document.Title == "done", () => document.Title);
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        TestScriptEngines.Evaluate(_engine, document.DefaultView!, "document.title = references.filter(r => r.deref() !== undefined).length <= 3; controller.abort()");
        Assert.Equal("true", document.Title);
    }

    [Fact]
    public async Task Fetch_AbortOfAnOpaqueResponse_StopsReadingTheBodyOfTheInternalResponse()
    {
        var body = new TrackedBody();
        _loader.Responses["https://other.example/stream"] = new DocumentResource("a"u8.ToArray()) { RemainingContentBytes = body };
        var document = Load("""
            <script>
              const controller = new AbortController();
              fetch('https://other.example/stream', { mode: 'no-cors', signal: controller.signal }).then(response => {
                document.title = response.type + ':' + response.body;
                window.abortFetch = () => controller.abort();
              });
            </script>
            """);

        // The body of the internal response is read in the background, and the abort stops reading it
        await WaitUntilAsync(() => document.Title.Length > 0 && body.IsReading, () => document.Title);
        Assert.Equal("opaque:null", document.Title);
        TestScriptEngines.Evaluate(_engine, document.DefaultView!, "abortFetch()");
        await WaitUntilAsync(() => body.IsDisposed, () => "The body is still read");
        Assert.True(body.WasCanceled);
    }

    // RunUntilIdleAsync has no deadline: a read that never completes fails the test instead of hanging the run. The timeout
    // only catches a hang (like the HangTimeout of CpuTimeBudget): it runs while the test waits for a thread of the test
    // scheduler, after each of its awaits, so a shorter one fails the test on a busy runner
    [Fact(Timeout = 300_000)]
    public async Task Fetch_OpaqueResponse_TheBodyOfTheInternalResponseIsReadWhenNeeded()
    {
        // 32 MiB in chunks of 64 KiB: without a consumer, the reading pauses after 16 MiB; cache.put() reads the rest
        var body = new CountedBody(chunkCount: 512, chunkLength: 64 * 1024);
        _loader.Responses["https://other.example/large"] = new DocumentResource("a"u8.ToArray()) { RemainingContentBytes = body };
        var document = Load("""
            <script>
              fetch('https://other.example/large', { mode: 'no-cors' }).then(response => {
                document.title = response.type;
                window.store = () => caches.open('c').then(cache => cache.put('https://other.example/large', response)).then(() => document.title = 'stored', e => document.title = 'error ' + e.name);
              });
            </script>
            """);

        // Each chunk is given to Fetch.js from a task, and the read of a chunk is an operation of the event loop: the event
        // loop is idle once the reading pauses (polling the event loop would wait for a timer tick at each chunk)
        await _contexts.EventLoop.RunUntilIdleAsync(TestContext.Current.CancellationToken);
        Assert.Equal("opaque", document.Title);
        Assert.InRange(body.ChunksRead, 256, 257);

        TestScriptEngines.Evaluate(_engine, document.DefaultView!, "store()");
        await _contexts.EventLoop.RunUntilIdleAsync(TestContext.Current.CancellationToken);
        await WaitUntilAsync(() => document.Title != "opaque", () => document.Title + ":" + body.ChunksRead);
        Assert.Equal("stored", document.Title);
        Assert.Equal(512, body.ChunksRead);
    }

    /// <summary>
    /// A cross-origin resource that is only returned with the cookie of its site (a credentialed request). Its body arrives
    /// over time, as the body of a response of the network.
    /// </summary>
    private Func<string> LoadWithCredentialedSecret(string html)
    {
        static async IAsyncEnumerable<ReadOnlyMemory<byte>> Rest(string text)
        {
            await Task.Yield();
            yield return Encoding.UTF8.GetBytes(text);
        }

        _loader.Handler = request => request.Url == "https://api.example.com/secret"
            ? request.GetCookieHeader() is { } cookie && cookie.Contains("session=1", StringComparison.Ordinal)
                ? new DocumentResource("sec"u8.ToArray()) { RemainingContentBytes = Rest("ret") }
                : new DocumentResource("anonymous")
            : null;
        var cookieJar = new CookieJar();
        Assert.True(cookieJar.SetCookie("https://api.example.com/", "session=1; Secure; SameSite=None"));
        var document = Load(html, cookieJar);
        return () => document.Title;
    }

    [Fact]
    public async Task Fetch_OpaqueResponse_TheBodyIsNotExposedToTheArraySettersOfThePage()
    {
        var title = LoadWithCredentialedSecret("""
            <script>
              let leak = '';
              Object.defineProperty(Array.prototype, '0', { configurable: true, set(value) { try { leak += new TextDecoder().decode(value); } catch { } } });
              Object.defineProperty(Array.prototype, '1', { configurable: true, set(value) { try { leak += new TextDecoder().decode(value); } catch { } } });
              fetch('https://api.example.com/secret', { mode: 'no-cors', credentials: 'include' }).then(response => {
                window.check = () => document.title = response.type + ':' + (leak === '' ? 'hidden' : leak);
                setTimeout(() => setTimeout(() => window.check(), 0), 0);
              });
            </script>
            """);

        await WaitUntilAsync(() => title().Length > 0, title);
        Assert.Equal("opaque:hidden", title());
        Assert.Contains(_loader.Requests, request => request.Url == "https://api.example.com/secret" && request.GetCookieHeader() is not null);
    }

    [Theory]
    [InlineData("cancel")]
    [InlineData("complete")]
    [InlineData("fail")]
    public async Task FetchBodyChannel_EndsOnce(string end)
    {
        var (canceled, resumed, ended) = (0, 0, 0);
        var channel = new FetchBodyChannel(() => canceled++, () => resumed++, () => ended++);
        Assert.True(channel.Write(new byte[1]));
        Assert.Equal(0, ended);
        switch (end)
        {
            case "cancel":
                channel.Cancel();
                break;
            case "complete":
                channel.Complete();
                break;
            case "fail":
                channel.Fail(new IOException("failed"));
                break;
        }

        Assert.Equal(1, ended);
        Assert.False(channel.Write(new byte[FetchBodyChannel.MaxQueuedBytes]));
        channel.Fail(new IOException("too late"));
        channel.Complete();

        var received = 0;
        var error = "";
        try
        {
            await foreach (var chunk in channel)
            {
                received += chunk.Length;
            }
        }
        catch (IOException ex)
        {
            error = ex.Message;
        }

        channel.Cancel();
        Assert.Equal((1, end == "fail" ? "failed" : ""), (received, error));
        Assert.Equal((1, 0, 1), (canceled, resumed, ended));
    }

    [Fact]
    public async Task SharedResponseBody_GivesAllTheChunksToEachBranch()
    {
        var disposed = 0;
        var body = new SharedResponseBody(ReadChunks());
        var branches = new[] { body.CreateBranch(), body.CreateBranch(), body.CreateBranch() };
        body.Close();
        Assert.Throws<InvalidOperationException>(body.CreateBranch);

        // The first branch does not wait for the others, and a branch can be discarded while it is read, or before
        branches[0].Discard();
        Assert.Equal("abc", await ReadAsync(branches[1]));
        Assert.Equal(1, disposed);
        Assert.Equal("abc", await ReadAsync(branches[2]));
        await Assert.ThrowsAsync<InvalidOperationException>(() => ReadAsync(branches[1]));

        async IAsyncEnumerable<ReadOnlyMemory<byte>> ReadChunks()
        {
            // The memory of a chunk is reused for the next one
            var buffer = new byte[1];
            try
            {
                foreach (var b in "abc"u8.ToArray())
                {
                    await Task.Yield();
                    buffer[0] = b;
                    yield return buffer;
                }
            }
            finally
            {
                disposed++;
            }
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SharedResponseBody_IsDiscardedWithItsLastBranch(bool isRead)
    {
        var source = new PendingBody();
        var body = new SharedResponseBody(source);
        var (branch1, branch2) = (body.CreateBranch(), body.CreateBranch());
        var read = isRead ? ReadAsync(branch1) : null;
        branch1.Discard();
        branch2.Discard();
        branch2.Discard();
        Assert.False(source.IsReleased);
        body.Close();
        body.Close();
        await WaitForAsync(() => source.IsReleased || isRead, "The body is not released");
        if (read is not null)
        {
            await Assert.ThrowsAsync<TaskCanceledException>(() => read);
        }
    }

    private static async Task<string> ReadAsync(IAsyncEnumerable<ReadOnlyMemory<byte>> body)
    {
        var result = new StringBuilder();
        await foreach (var chunk in body)
        {
            result.Append(Encoding.UTF8.GetString(chunk.Span));
        }

        return result.ToString();
    }

    [Fact]
    public async Task FetchBodyChannel_EmptyChunksPauseTheWriter()
    {
        var resumed = 0;
        var channel = new FetchBodyChannel(() => { }, () => resumed++);
        var count = 1;
        while (channel.Write(ReadOnlyMemory<byte>.Empty))
        {
            count++;
            Assert.True(count <= FetchBodyChannel.MaxQueuedBytes);
        }

        await using var enumerator = channel.GetAsyncEnumerator();
        Assert.True(await enumerator.MoveNextAsync());
        Assert.Equal(1, resumed);
    }

    [Fact]
    public async Task Fetch_ReplacedIntrinsics_DoNotExposeTheRecordsOfTheRequests()
    {
        var title = LoadWithCredentialedSecret("""
            <script>
              const originalApply = Reflect.apply;
              const records = [];
              Reflect.apply = function (target, thisArgument, args) {
                if (args && typeof args === 'object') {
                  for (let i = 0; i < args.length; i++) {
                    if (args[i] && typeof args[i] === 'object' && args[i].kind === 'Request') records.push(args[i]);
                  }
                }

                return originalApply(target, thisArgument, args);
              };
              const request = new Request('https://api.example.com/secret', { credentials: 'include' });
              Reflect.apply = originalApply;
              const results = [];
              const record = records[0];
              if (record === undefined) {
                results.push('no-record');
              } else {
                record.request.mode = 'navigate';
                results.push('hooks:' + (record.realm !== undefined && record.realm.hooks !== undefined));
              }

              fetch(request).then(r => r.text()).then(text => results.push(text), e => results.push(e.name)).then(() => document.title = results.join('|'));
            </script>
            """);

        await WaitUntilAsync(() => title().Length > 0, title);
        Assert.Equal("no-record|TypeError", title());
    }

    [Fact]
    public async Task Fetch_CancelingTheBody_StopsReadingTheBody()
    {
        var body = new TrackedBody();
        _loader.Responses["https://example.com/stream"] = new DocumentResource("a"u8.ToArray()) { RemainingContentBytes = body };
        var document = Load("""
            <script>
              fetch('stream').then(async response => {
                const reader = response.body.getReader();
                const { value } = await reader.read();
                await reader.cancel();
                document.title = new TextDecoder().decode(value) + ':canceled';
              });
            </script>
            """);

        await WaitUntilAsync(() => document.Title == "a:canceled" && body.IsDisposed, () => document.Title + ":" + body.IsDisposed);
    }

    [Theory]
    [InlineData("fetch('https://example.com/body', { redirect: 'error' }).catch(() => {})", 302, "Location: /other")]
    [InlineData("fetch('https://example.com/body').catch(() => {})", 302, "Location: http://[")]
    [InlineData("document.head.append(Object.assign(document.createElement('script'), { src: 'https://other.example/body', crossOrigin: 'anonymous' }))", 200, "Content-Type: text/javascript")]
    [InlineData("document.body.append(Object.assign(document.createElement('iframe'), { src: 'https://example.com/body' }))", 204, "")]
    [InlineData("fetch('https://other.example/body').catch(() => {})", 200, "")]
    [InlineData("fetch('https://other.example/body', { mode: 'no-cors' }).catch(() => {})", 200, "Cross-Origin-Resource-Policy: same-origin")]
    [InlineData("const xhr = new XMLHttpRequest(); xhr.open('GET', 'https://other.example/body'); xhr.send()", 200, "")]
    [InlineData("new EventSource('https://other.example/body')", 200, "Content-Type: text/event-stream")]
    [InlineData("fetch('https://other.example/body', { method: 'PUT' }).catch(() => {})", 200, "Content-Type: text/event-stream")]
    [InlineData("fetch('https://other.example/body', { method: 'PUT' }).catch(() => {})", 200, "")]
    [InlineData("new EventSource('https://example.com/body')", 200, "Content-Type: text/plain")]
    [InlineData("new EventSource('https://example.com/body')", 500, "Content-Type: text/event-stream")]
    [InlineData("document.body.append(Object.assign(document.createElement('iframe'), { src: 'https://example.com/body' }))", 200, "X-Frame-Options: DENY")]
    public async Task ResponseThatIsNotUsed_ReleasesItsBody(string script, int status, string header)
    {
        var body = new PendingBody();
        List<KeyValuePair<string, string>> headers = header.Split(": ", 2) is [var name, var value] ? [new(name, value)] : [];
        _loader.Handler = request => request.Url.EndsWith("/body", StringComparison.Ordinal)
            ? new DocumentResource(ReadOnlyMemory<byte>.Empty) { StatusCode = status, Headers = headers, RemainingContentBytes = body }
            : null;
        var document = Load("<body><script>" + script + "</script>");
        await WaitUntilAsync(() => body.IsReleased || _loader.IsCanceled("/body"), () => "The body is not released");
        Assert.True(document.IsFullyActive);
    }

    [Fact]
    public void CorsPreflightCache_KeepsTheMostRecentNames()
    {
        var cache = new CorsPreflightCache();
        var now = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
        var expires = now.AddHours(1);
        for (var i = 0; i < 20_000; i++)
        {
            cache.Add(CreateRequest(i), ["PUT"], ["x-a"], expires);
        }

        Assert.Equal(CorsPreflightCache.MaxNames, cache.NameCount);
        Assert.False(cache.HasMethod(CreateRequest(0), "PUT", now));
        Assert.True(cache.HasMethod(CreateRequest(19_999), "PUT", now));
        Assert.True(cache.HasHeaderNames(CreateRequest(19_999), ["X-A"], now));

        // The next names of a URL are not cached
        cache.Add(CreateRequest(0), [], [.. Enumerable.Range(0, 5_000).Select(i => "x-" + i.ToString(CultureInfo.InvariantCulture))], expires);
        Assert.InRange(cache.NameCount, 0, CorsPreflightCache.MaxNames);
        Assert.True(cache.HasHeaderNames(CreateRequest(0), ["x-0", "x-" + (CorsPreflightCache.MaxNamesPerUrl - 1).ToString(CultureInfo.InvariantCulture)], now));
        Assert.False(cache.HasHeaderNames(CreateRequest(0), ["x-0", "x-" + CorsPreflightCache.MaxNamesPerUrl.ToString(CultureInfo.InvariantCulture)], now));

        for (var i = 0; i < 20_000; i++)
        {
            cache.Clear(CreateRequest(i));
        }

        Assert.Equal(0, cache.NameCount);
    }

    [Fact]
    public void CorsPreflightCache_MatchesTheRequest()
    {
        var cache = new CorsPreflightCache();
        var now = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
        cache.Add(CreateRequest(0), ["PUT", "*"], ["x-a", "*"], now.AddMinutes(1));
        cache.Add(CreateRequest(0, FetchCredentialsMode.Include), ["*"], ["*"], now.AddMinutes(1));

        Assert.True(cache.HasMethod(CreateRequest(0), "DELETE", now));
        Assert.True(cache.HasHeaderNames(CreateRequest(0), ["x-b"], now));
        Assert.False(cache.HasHeaderNames(CreateRequest(0), ["authorization"], now));
        Assert.False(cache.HasMethod(CreateRequest(0, FetchCredentialsMode.Include), "DELETE", now));
        Assert.False(cache.HasHeaderNames(CreateRequest(0, FetchCredentialsMode.Include), ["x-b"], now));
        Assert.False(cache.HasMethod(CreateRequest(1), "PUT", now));
        Assert.False(cache.HasMethod(CreateRequest(0), "PUT", now.AddMinutes(1)));

        // The entry is renewed, and removed for the two credentials modes
        cache.Add(CreateRequest(0), ["PUT"], [], now.AddMinutes(5));
        Assert.True(cache.HasMethod(CreateRequest(0), "PUT", now.AddMinutes(2)));
        Assert.False(cache.HasMethod(CreateRequest(0), "DELETE", now.AddMinutes(2)));
        cache.Clear(CreateRequest(0));
        Assert.False(cache.HasMethod(CreateRequest(0), "PUT", now));
        Assert.Equal(0, cache.NameCount);
    }

    private static FetchRequest CreateRequest(int index, FetchCredentialsMode credentialsMode = FetchCredentialsMode.SameOrigin)
        => new(WebPlatform.Urls.UrlParser.Parse("https://other.example/" + index.ToString(CultureInfo.InvariantCulture), baseUrl: null)!) { Origin = "https://example.com", CredentialsMode = credentialsMode };

    [Fact]
    public async Task CorsPreflight_DoesNotWaitForItsBody()
    {
        var body = new PendingBody();
        _loader.Handler = request => (request.Url, request.Method) switch
        {
            ("https://other.example/body", "OPTIONS") => new DocumentResource("a"u8.ToArray()) { Headers = [new("Content-Type", "text/event-stream"), new("Access-Control-Allow-Origin", "*"), new("Access-Control-Allow-Methods", "PUT")], RemainingContentBytes = body },
            ("https://other.example/body", "PUT") => new DocumentResource("done") { Headers = [new("Access-Control-Allow-Origin", "*")] },
            _ => null,
        };
        var document = Load("<script>fetch('https://other.example/body', { method: 'PUT' }).then(response => response.text()).then(text => document.title = text, e => document.title = e.name)</script>");
        await WaitUntilAsync(() => document.Title.Length > 0 && (body.IsReleased || _loader.IsCanceled("/body")), () => document.Title);
        Assert.Equal("done", document.Title);
    }

    [Fact]
    public async Task Revalidation_BlockedByTheCorsCheck_ReleasesItsBody()
    {
        var body = new PendingBody();
        var count = 0;
        _loader.Handler = request => request.Url != "https://other.example/body" ? null
            : ++count == 1 ? new DocumentResource("stored") { Headers = [new("Access-Control-Allow-Origin", "*"), new("Cache-Control", "max-age=0, stale-while-revalidate=60")] }
            : new DocumentResource("a"u8.ToArray()) { RemainingContentBytes = body };
        var document = Load("""
            <script>
              const get = () => fetch('https://other.example/body').then(response => response.text());
              get().then(first => get().then(second => document.title = first + ',' + second), e => document.title = e.name);
            </script>
            """);
        await WaitUntilAsync(() => document.Title.Length > 0 && body.IsReleased, () => document.Title + " " + count);
        Assert.Equal("stored,stored", document.Title);
        Assert.Equal(2, count);
    }

    [Fact]
    public async Task StreamedResponse_ThatCanBeUsed_KeepsItsBody()
    {
        // The body of a redirect without location is the one of the response
        static async IAsyncEnumerable<ReadOnlyMemory<byte>> GetChunks()
        {
            await Task.Yield();
            yield return "b"u8.ToArray();
        }

        _loader.Handler = request => request.Url switch
        {
            "https://example.com/redirect" => new DocumentResource("a"u8.ToArray()) { StatusCode = 302, RemainingContentBytes = GetChunks() },
            "https://other.example/script.js" => new DocumentResource("window."u8.ToArray()) { Headers = [new("Content-Type", "text/javascript"), new("Cache-Control", "max-age=600"), new("Access-Control-Allow-Origin", " https://example.com ")], RemainingContentBytes = GetScript() },
            "https://other.example/blocked.js" => new DocumentResource("window."u8.ToArray()) { Headers = [new("Content-Type", "text/javascript"), new("Cache-Control", "max-age=600")], RemainingContentBytes = GetScript() },
            _ => null,
        };
        static async IAsyncEnumerable<ReadOnlyMemory<byte>> GetScript()
        {
            await Task.Yield();
            yield return "count = (window.count ?? 0) + 1;"u8.ToArray();
        }

        var document = Load("""
            <body><script>
              const load = (src, crossOrigin) => new Promise(resolve => document.body.append(Object.assign(document.createElement('script'), { src, crossOrigin, onload() { resolve('load ' + window.count); }, onerror() { resolve('error ' + window.count); } })));
              (async () => {
                const response = await fetch('redirect');
                const results = [response.status, await response.text()];
                results.push(await load('https://other.example/script.js', 'anonymous'));
                results.push(await load('https://other.example/blocked.js', 'anonymous'));
                results.push(await load('https://other.example/blocked.js', null));
                document.title = results.join();
              })();
            </script>
            """);
        await WaitUntilAsync(() => document.Title.Length > 0, () => "Not loaded");

        Assert.Equal("302,ab,load 1,error 1,load 2", document.Title);
    }

    [Fact]
    public async Task Fetch_ResponseReplacedByARetry_ReleasesItsBody()
    {
        var bodies = new List<PendingBody>();
        _loader.Handler = request =>
        {
            if (request.Url != "https://example.com/body")
                return null;

            if (bodies.Count == 1)
                return new DocumentResource("retried");

            bodies.Add(new PendingBody());
            return new DocumentResource(ReadOnlyMemory<byte>.Empty) { StatusCode = 421, RemainingContentBytes = bodies[0] };
        };
        var document = Load("<script>fetch('body').then(response => response.text()).then(text => document.title = text)</script>");
        await WaitUntilAsync(() => document.Title == "retried" && (bodies[0].IsReleased || _loader.IsCanceled("/body")), () => document.Title);
    }

    [Theory]
    [InlineData("fetch('body')")]
    [InlineData("fetch('body').then(response => response.text())")]
    [InlineData("fetch('body').then(response => response.body.getReader().read())")]
    [InlineData("fetch('https://other.example/body', { mode: 'no-cors' })")]
    [InlineData("const xhr = new XMLHttpRequest(); xhr.open('GET', 'body'); xhr.send()")]
    [InlineData("new EventSource('body')")]
    [InlineData("new Image().src = 'body'")]
    [InlineData("document.head.append(Object.assign(document.createElement('script'), { src: 'body' }))")]
    [InlineData("document.head.append(Object.assign(document.createElement('link'), { rel: 'stylesheet', href: 'body' }))")]
    [InlineData("document.head.append(Object.assign(document.createElement('link'), { rel: 'prefetch', href: 'body' }))")]
    [InlineData("document.body.append(Object.assign(document.createElement('iframe'), { src: 'body' }))")]
    [InlineData("new Worker('body')")]
    public async Task Dispose_ReleasesTheBodiesOfTheRequests(string script)
    {
        var body = new PendingBody();
        List<KeyValuePair<string, string>> headers = script.Contains("EventSource", StringComparison.Ordinal) ? [new("Content-Type", "text/event-stream")] : [];
        _loader.Handler = request => request.Url.EndsWith("/body", StringComparison.Ordinal) ? new DocumentResource("a"u8.ToArray()) { Headers = headers, RemainingContentBytes = body } : null;
        var document = Load("<body><script>" + script + "</script>");
        var context = document.BrowsingContext!;
        await WaitUntilAsync(() => _loader.Requests.Exists(request => request.Url.EndsWith("/body", StringComparison.Ordinal)), () => "The request is not sent");

        // The rest of the body never arrives
        for (var i = 0; i < 5; i++)
        {
            await Task.Delay(1, TestContext.Current.CancellationToken);
            _contexts.EventLoop.RunUntilIdle();
        }

        Assert.False(body.IsReleased);
        context.Dispose();
        await WaitForAsync(() => body.IsReleased || _loader.IsCanceled("/body"), "The body is not released");
    }

    [Theory]
    [InlineData("fetch('https://other.example/body', { method: 'POST', keepalive: true, headers: { 'Content-Type': 'application/json' }, body: '{}' })", 2)]
    [InlineData("navigator.serviceWorker.register('/body')", 1)]
    [InlineData("fetch('https://other.example/body', { method: 'POST', headers: { 'Content-Type': 'application/json' }, body: '{}' })", -1)]
    public async Task Close_DoesNotCancelTheRequestsThatOutliveThePage(string script, int expectedRequests)
    {
        // The response arrives once the page is closed: the CORS-preflight request of a keepalive request, or the script of a service worker
        var response = new TaskCompletionSource<DocumentResource?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var tokens = new ConcurrentQueue<CancellationToken>();
        var loader = new TokenRecordingLoader((url, cancellationToken) =>
        {
            if (url == "https://example.com/popup.html")
                return ValueTask.FromResult<DocumentResource?>(new DocumentResource("<script>" + script + "</script>"));

            tokens.Enqueue(cancellationToken);
            return new ValueTask<DocumentResource?>(response.Task);
        });
        var context = _contexts.Create(new BrowsingContextOptions { DocumentLoader = loader, ScriptEngine = _engine });
        var document = context.Navigate("https://example.com/", _ => """
            <script>
              const popup = open('popup.html');
              function closePopup() {
                popup.close();
                setInterval(() => { if (popup.closed) document.title = 'closed'; }, 1);
              }
            </script>
            """);
        await WaitUntilAsync(() => !tokens.IsEmpty, () => "The request is not sent");
        TestScriptEngines.Evaluate(_engine, document.DefaultView!, "closePopup()");
        await WaitUntilAsync(() => document.Title == "closed", () => "The page is not closed");
        Assert.True(tokens.TryPeek(out var token));
        Assert.Equal(expectedRequests < 0, token.IsCancellationRequested);
        if (expectedRequests < 0)
            return;

        response.SetResult(new DocumentResource("")
        {
            Headers = [new("Access-Control-Allow-Origin", "*"), new("Access-Control-Allow-Headers", "content-type"), new("Access-Control-Allow-Methods", "POST"), new("Content-Type", "text/javascript")],
        });
        await WaitUntilAsync(() => tokens.Count >= expectedRequests, () => "The request is not sent after its preflight");
    }

    private sealed class TokenRecordingLoader(Func<string, CancellationToken, ValueTask<DocumentResource?>> load) : DocumentLoader
    {
        public override ValueTask<DocumentResource?> LoadAsync(DocumentRequest request, CancellationToken cancellationToken) => load(request.Url, cancellationToken);
    }

    [Fact]
    public async Task Dispose_DoesNotReleaseTheBodyOfADownload()
    {
        var body = new PendingBody();
        _loader.Handler = _ => new DocumentResource("a"u8.ToArray()) { Headers = [new("Content-Disposition", "attachment")], RemainingContentBytes = body };
        Download? download = null;
        var context = _contexts.Create(new BrowsingContextOptions { DocumentLoader = _loader, DownloadStarted = (_, value) => download = value });
        var document = context.Navigate("https://example.com/", _ => "<a href='file'>x</a>");
        ((HtmlElement)document.QuerySelector("a")!).Click();
        await WaitUntilAsync(() => download is not null, () => "The download does not start");

        // The application still receives the file, and can cancel it
        using var cancellation = new CancellationTokenSource();
        var enumerator = download!.Resource.RemainingContentBytes!.GetAsyncEnumerator(cancellation.Token);
        var read = enumerator.MoveNextAsync().AsTask();
        context.Dispose();
        Assert.False(body.IsReleased);
        Assert.False(_loader.IsCanceled("/file"));
        Assert.False(read.IsCompleted);

        await cancellation.CancelAsync();
        await Assert.ThrowsAsync<TaskCanceledException>(() => read);
        await enumerator.DisposeAsync();
        Assert.True(body.IsReleased);
    }

    private static async Task WaitForAsync(Func<bool> condition, string description)
    {
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(30);
        while (!condition())
        {
            if (DateTime.UtcNow > deadline)
                throw new TimeoutException(description);

            await Task.Delay(5, TestContext.Current.CancellationToken);
        }
    }

    [Theory]
    [InlineData("const reader = response.body.getReader();")]
    [InlineData("response.body; const reader = response.body.getReader();")]
    [InlineData("await response.clone().text(); const reader = response.body.getReader();")]
    [InlineData("const reader = response.clone().body.getReader();")]
    public async Task EmptyBody_IsNotErroredByTheAbortOfItsFetch(string script)
    {
        _loader.Responses["https://example.com/empty"] = new DocumentResource("");
        var document = Load($$"""
            <script>
              (async () => {
                const controller = new AbortController();
                const response = await fetch('empty', { signal: controller.signal });
                {{script}}
                controller.abort();
                const { done, value } = await reader.read();
                await reader.closed;
                return [done, value].join();
              })().then(result => document.title = result, error => document.title = error.name);
            </script>
            """);
        await WaitUntilAsync(() => document.Title.Length > 0, () => "The body is not read");
        Assert.Equal("true,", document.Title);
    }

    [Fact]
    public void Body_IsReadWithoutItsStream()
    {
        var document = Load("""
            <script>
              (async () => {
                const results = [];
                const attempt = async name => { try { results.push(name + ':' + await actions[name]()); } catch (e) { results.push(name + ':' + e.name); } };
                const read = async response => new TextDecoder().decode((await response.body.getReader().read()).value);
                const actions = {
                  // The stream of a body that is read is disturbed and locked
                  async used() {
                    const response = new Response('a');
                    const states = [response.bodyUsed];
                    const promise = response.text();
                    states.push(response.bodyUsed, response.body.locked, response.body === response.body);
                    states.push(await promise, response.bodyUsed, response.body.locked);
                    return states.join();
                  },
                  async readTwice() { const response = new Response('a'); await response.text(); return response.text(); },
                  async readerAfterRead() { const response = new Response('a'); await response.text(); return response.body.getReader(); },
                  async cloneAfterRead() { const response = new Response('a'); await response.text(); return response.clone(); },
                  async cancelAfterRead() { const response = new Response('a'); await response.text(); return response.body.cancel(); },
                  async readLocked() { const response = new Response('a'); response.body.getReader(); return response.text(); },
                  async streamThenText() { const response = new Response('a'); response.body; return response.text(); },
                  async stream() { return read(new Response('a')); },
                  // The clones are independent, whatever is read first
                  async clones() {
                    const response = new Response('a');
                    const clones = [response.clone(), response.clone()];
                    const first = await clones[0].text();
                    const buffer = await response.arrayBuffer();
                    new Uint8Array(buffer)[0] = 66;
                    return first + new TextDecoder().decode(buffer) + await read(clones[1]) + response.bodyUsed;
                  },
                  async cloneOfAnExposedStream() { const response = new Response('a'); const body = response.body; const clone = response.clone(); return [body !== response.body, body.locked, await response.text(), await clone.text()].join(); },
                  async bytesAreCopied() {
                    const source = new Uint8Array([1, 2]);
                    const response = new Response(source);
                    source[0] = 9;
                    const clone = response.clone();
                    const bytes = await response.bytes();
                    bytes[1] = 9;
                    return bytes.join() + ';' + (await clone.bytes()).join();
                  },
                  async request() { const request = new Request('/', { method: 'POST', body: 'a' }); const copy = new Request(request); return [request.bodyUsed, copy.bodyUsed, await copy.text()].join(); },
                  async textStream() { const response = new Response('a'); if (!response.textStream) return 'a'; return (await response.textStream().getReader().read()).value; },
                  async empty() { return (await new Response('').arrayBuffer()).byteLength + ',' + (await new Response().text()).length; },
                  async invalidJson() { return new Response('{').json(); },
                };
                for (const name of Object.keys(actions)) await attempt(name);
                document.title = results.join('|');
              })();
            </script>
            """);

        Assert.Equal("used:false,true,true,true,a,true,true|readTwice:TypeError|readerAfterRead:TypeError|cloneAfterRead:TypeError|cancelAfterRead:TypeError|readLocked:TypeError|streamThenText:a|stream:a|clones:aBatrue|cloneOfAnExposedStream:true,true,a,a|bytesAreCopied:1,9;1,2|request:true,false,a|textStream:a|empty:0,0|invalidJson:SyntaxError", document.Title);
    }

    [Fact]
    public void Fetch_AbortOfACompleteBody_RejectsItsReading()
    {
        _loader.Responses["https://example.com/data"] = new DocumentResource("data"u8.ToArray());
        var document = Load("""
            <script>
              (async () => {
                const results = [];
                const get = async () => { const controller = new AbortController(); return [controller, await fetch('data', { signal: controller.signal })]; };
                const text = async promise => { try { return await promise; } catch (e) { return e.name; } };

                // Before the body is read, while it is read, and once it is read
                let [controller, response] = await get();
                controller.abort();
                results.push(await text(response.text()));
                [controller, response] = await get();
                let promise = response.text();
                controller.abort();
                results.push(await text(promise));
                [controller, response] = await get();
                results.push(await text(response.text()));
                controller.abort();
                results.push(await text(response.text()));
                document.title = results.join('|');
              })();
            </script>
            """);

        Assert.Equal("AbortError|AbortError|data|TypeError", document.Title);
    }

    [Theory]
    [InlineData("undefined")]
    [InlineData("'bytes'")]
    public void Body_ManyQueuedChunks_AreRead(string type)
    {
        var document = Load($$"""
            <script>
              (async () => {
                const count = 20000;
                const create = () => new Response(new ReadableStream({ type: {{type}}, start(c) { for (let i = 0; i < count; i++) c.enqueue(new Uint8Array([49])); c.close(); } }));
                const results = [];
                results.push((await create().bytes()).length, (await create().text()).length, await create().json() === Infinity, (await create().arrayBuffer()).byteLength, (await create().blob()).size);
                const response = create();
                const clone = response.clone();
                results.push(...(await Promise.all([response.text(), clone.text()])).map(text => text.length));

                // A pull algorithm that enqueues synchronously, and a chunk that is not a Uint8Array after many chunks
                let pulls = 0;
                results.push((await new Response(new ReadableStream({ type: {{type}}, pull(c) { c.enqueue(new Uint8Array([49])); if (++pulls === 2000) c.close(); } })).text()).length);
                let reason;
                const invalid = new ReadableStream({ start(c) { for (let i = 0; i < count; i++) c.enqueue(new Uint8Array([49])); c.enqueue('a'); }, cancel(r) { reason = r; } });
                results.push(await new Response(invalid).text().catch(e => e.name + (e === reason)));
                document.title = results.join();
              })().catch(e => document.title = e);
            </script>
            """);

        Assert.Equal("20000,20000,true,20000,20000,20000,20000,2000,TypeErrortrue", document.Title);
    }

    [Theory]
    [InlineData("undefined")]
    [InlineData("'bytes'")]
    public void Body_ChunksOfAnySize_AreJoined(string type)
    {
        var document = Load($$"""
            <script>
              (async () => {
                const results = [];
                for (const sizes of [[], [0], [1], [4096], [4097], [0, 1, 0, 5000, 3, 4096, 4097, 0], [100000, 1, 65536], Array.from({ length: 500 }, (_, i) => i * 131 % 6000)]) {
                  const expected = [];
                  const stream = new ReadableStream({
                    type: {{type}},
                    start(c) {
                      for (const size of sizes) {
                        // An empty chunk is a TypeError for a byte stream
                        if (size === 0 && {{type}} !== undefined) continue;
                        const chunk = new Uint8Array(size + 3).subarray(2, 2 + size);
                        for (let i = 0; i < size; i++) {
                          chunk[i] = expected.length * 7;
                          expected.push(chunk[i]);
                        }
                        c.enqueue(chunk);
                      }
                      c.close();
                    },
                  });
                  const bytes = await new Response(stream).bytes();
                  results.push(bytes.length === expected.length && bytes.buffer.byteLength === expected.length && bytes.every((value, i) => value === expected[i]));
                }

                document.title = results.join();
              })().catch(e => document.title = e);
            </script>
            """);
        Assert.Equal("true,true,true,true,true,true,true,true", document.Title);
    }

    [Fact]
    public void Body_ChunksOfSharedMemory_AreCopied()
    {
        using var webAssembly = new Wasm.WasmWebAssemblyRuntime();
        // https://streams.spec.whatwg.org/#readablestream-read-all-bytes only rejects the chunks that are not Uint8Array objects
        var document = Load("""
            <script>
              (async () => {
                const { buffer } = new WebAssembly.Memory({ initial: 1, maximum: 1, shared: true });
                const results = [];
                for (const size of [3, 5000]) {
                  const chunk = new Uint8Array(buffer, 8, size).fill(7);
                  const bytes = await new Response(new ReadableStream({ start(c) { c.enqueue(chunk); c.close(); } })).bytes();
                  chunk.fill(8);
                  results.push(bytes.length, bytes.buffer instanceof ArrayBuffer, bytes.every(value => value === 7));
                }

                document.title = results.join();
              })().catch(e => document.title = e);
            </script>
            """, webAssembly: webAssembly);
        Assert.Equal("3,true,true,5000,true,true", document.Title);
    }

    [Fact]
    public void Body_LargeString_IsEncodedInNativeCode()
    {
        var document = CpuTimeBudget.Run("Creating bodies of 20 MB of text", TimeSpan.FromSeconds(5), () =>
        {
            return Load("""
                <script>
                  (async () => {
                    const text = 'a\u00E9'.repeat(5000000);
                    const lengths = [(await new Response(text).arrayBuffer()).byteLength, (await new Request('/', { method: 'POST', body: text }).arrayBuffer()).byteLength];
                    document.title = lengths.join();
                  })().catch(e => document.title = e);
                </script>
                """);
        });
        Assert.Equal("15000000,15000000", document.Title);
    }

    [Fact]
    public void LoneSurrogates_AreReplaced()
    {
        var document = Load("""
            <script>
              (async () => {
                const text = 'a\uD83D\uDE00\uDE00b\uD83D';
                const bytes = async body => Array.from(new Uint8Array(await body.arrayBuffer()), b => b.toString(16)).join(' ');
                document.title = [
                  await bytes(new Response(text)),
                  await bytes(new Response({ toString: () => text })),
                  await bytes(new Request('/', { method: 'POST', body: text })) === await bytes(new Response(text)),
                  new Request('/?\uD83D').url,
                  Response.redirect('/?\uDE00').headers.get('location'),
                ].join('|');
              })().catch(e => document.title = e);
            </script>
            """);

        Assert.Equal("61 f0 9f 98 80 ef bf bd 62 ef bf bd|61 f0 9f 98 80 ef bf bd 62 ef bf bd|true|https://example.com/?%EF%BF%BD|https://example.com/?%EF%BF%BD", document.Title);
    }

    [Fact]
    public void Body_ReadingASmallBody_DoesNotCreateItsStream()
    {
        var document = Load("""
            <script>
              document.addEventListener('create', () => { for (let i = 0; i < 1000; i++) new Response('{}'); });
              document.addEventListener('read', async () => { for (let i = 0; i < 1000; i++) await new Response('{}').json(); document.title += 'x'; });
            </script>
            """);
        long Measure(string type)
        {
            document.DispatchEvent(new Event(type));
            _contexts.EventLoop.RunUntilIdle();
            var allocated = GC.GetAllocatedBytesForCurrentThread();
            document.DispatchEvent(new Event(type));
            _contexts.EventLoop.RunUntilIdle();
            return GC.GetAllocatedBytesForCurrentThread() - allocated;
        }

        var created = Measure("create");
        var read = Measure("read");
        Assert.Equal("xx", document.Title);
        // The promises, the microtask and the task of the reading, and the parsed value take about 2.6 KB. The stream of the
        // body, which is not created, would take about 16 KB
        Assert.True(read - created < 1000 * 4000, $"{created / 1000} bytes to create a response, {read / 1000} bytes to create it and to read it");
    }

    [Fact]
    public void SmallResponse_AllocatesFewBytes()
    {
        _loader.Responses["https://example.com/small"] = new(Encoding.UTF8.GetBytes("{\"a\":1}")) { Headers = [new("Content-Type", "application/json"), new("Cache-Control", "no-store")] };
        var document = Load("""
            <script>
              document.addEventListener('read', async () => { for (let i = 0; i < 1000; i++) await (await fetch('small')).json(); document.title += 'x'; });
            </script>
            """);
        document.DispatchEvent(new Event("read"));
        _contexts.EventLoop.RunUntilIdle();
        var allocated = GC.GetAllocatedBytesForCurrentThread();
        document.DispatchEvent(new Event("read"));
        _contexts.EventLoop.RunUntilIdle();
        allocated = (GC.GetAllocatedBytesForCurrentThread() - allocated) / 1000;
        Assert.Equal("xx", document.Title);
        Assert.True(allocated < 30_000, $"{allocated} bytes per request");
    }

    [Theory]
    [InlineData("fetch('large').then(response => response.arrayBuffer()).then(buffer => document.title = buffer.byteLength)", true, 2.5)]
    [InlineData("fetch('large').then(response => response.bytes()).then(bytes => document.title = bytes.length)", false, 2.5)]
    [InlineData("fetch('large').then(response => response.text()).then(text => document.title = text.length)", true, 3.5)]
    [InlineData("const xhr = new XMLHttpRequest(); xhr.responseType = 'arraybuffer'; xhr.onload = () => document.title = xhr.response.byteLength; xhr.open('GET', 'large'); xhr.send()", true, 2.5)]
    [InlineData("const xhr = new XMLHttpRequest(); xhr.responseType = 'arraybuffer'; xhr.onload = () => document.title = xhr.response.byteLength; xhr.open('GET', 'large'); xhr.send()", false, 4)]
    public void LargeBody_AllocatesAFewTimesItsSize(string script, bool hasContentLength, double maximumRatio)
    {
        // The chunks are available synchronously and are given in one buffer: the allocations of the loader are not counted
        const int Length = 16 * 1024 * 1024;
        static async IAsyncEnumerable<ReadOnlyMemory<byte>> ReadChunks(int length)
        {
            await Task.CompletedTask;
            var chunk = new byte[64 * 1024];
            for (var i = 0; i < length / chunk.Length; i++)
            {
                yield return chunk;
            }
        }

        DocumentResource CreateResponse(int length) => new(ReadOnlyMemory<byte>.Empty)
        {
            Headers = hasContentLength ? [new("Content-Length", length.ToString(CultureInfo.InvariantCulture)), new("Cache-Control", "no-store")] : [new("Cache-Control", "no-store")],
            RemainingContentBytes = ReadChunks(length),
        };

        // The first request also initializes the scripts of the library
        _loader.Responses["https://example.com/large"] = CreateResponse(64 * 1024);
        var document = Load($"<script>document.addEventListener('start', () => {{ {script} }})</script>");
        document.DispatchEvent(new Event("start"));
        _contexts.EventLoop.RunUntilIdle();
        Assert.Equal("65536", document.Title);

        _loader.Responses["https://example.com/large"] = CreateResponse(Length);
        var allocated = GC.GetAllocatedBytesForCurrentThread();
        document.DispatchEvent(new Event("start"));
        _contexts.EventLoop.RunUntilIdle();
        allocated = GC.GetAllocatedBytesForCurrentThread() - allocated;
        Assert.Equal(Length.ToString(CultureInfo.InvariantCulture), document.Title);
        Assert.True(allocated < Length * maximumRatio, $"{allocated / (double)Length} times the size of the body");
    }

    [Fact]
    public async Task LargeBody_WhoseLengthExceedsTheLimitOfTheCache_IsNotKeptForTheCache()
    {
        const int ChunkLength = 64 * 1024;
        static async IAsyncEnumerable<ReadOnlyMemory<byte>> ReadChunks()
        {
            await Task.CompletedTask;
            var chunk = new byte[ChunkLength];
            for (var i = 0; i < HttpCache.MaxBodyLength / ChunkLength; i++)
            {
                yield return chunk;
            }
        }

        var isStored = false;
        var body = new HttpCacheBody(ReadOnlyMemory<byte>.Empty, ReadChunks(), HttpCache.MaxBodyLength + 1L, _ => isStored = true);
        var allocated = GC.GetAllocatedBytesForCurrentThread();
        await foreach (var chunk in body)
        {
            Assert.Equal(ChunkLength, chunk.Length);
        }

        allocated = GC.GetAllocatedBytesForCurrentThread() - allocated;
        Assert.False(isStored);
        Assert.True(allocated < 1024 * 1024, $"{allocated} bytes");
    }

    [Theory]
    [InlineData("fetch(url).then(response => response.arrayBuffer()).then(check, fail)")]
    [InlineData("fetch(url).then(response => { const clone = response.clone(); return response.arrayBuffer().then(() => clone.arrayBuffer()); }).then(check, fail)")]
    [InlineData("fetch(url).then(response => response.text()).then(text => check(Uint8Array.from(text, c => c.charCodeAt(0))), fail)")]
    [InlineData("fetch(url).then(async response => { const chunks = []; for await (const chunk of response.body) chunks.push(chunk); return new Blob(chunks).arrayBuffer(); }).then(check, fail)")]
    [InlineData("const xhr = new XMLHttpRequest(); xhr.responseType = 'arraybuffer'; xhr.onload = () => check(xhr.response); xhr.onerror = fail; xhr.open('GET', url); xhr.send()")]
    public async Task LargeBody_OfTheHttpLoader_HasItsBytes(string script)
    {
        // The loader reuses the memory of its chunks. The period of the content (127) does not divide their length
        const int Length = 1_000_000;
        byte[] content = [.. Enumerable.Range(0, Length).Select(i => (byte)(i % 127))];
        using var handler = new ContentHandler(content);
        using var client = new HttpClient(handler);
        var context = _contexts.Create(new BrowsingContextOptions
        {
            DocumentLoader = DocumentLoader.Create(client),
            ScriptEngine = _engine,
            UnhandledScriptError = (_, error) => _errors.Add(error),
        });
        var document = context.Navigate("https://example.com/", _ => $$"""
            <script>
              const url = 'large';
              const fail = error => document.title = 'failed ' + error;
              const check = buffer => {
                const bytes = new Uint8Array(buffer);
                document.title = bytes.length + ' ' + bytes.findIndex((value, index) => value !== index % 127);
              };
              {{script}};
            </script>
            """);
        await WaitUntilAsync(() => document.Title is not "", () => "The body is not received");
        Assert.Empty(_errors);
        Assert.Equal($"{Length} -1", document.Title);
    }

    private sealed class ContentHandler(byte[] content) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK) { Content = new ByteArrayContent(content), RequestMessage = request });
    }

    [Theory]
    [InlineData(0)]
    [InlineData(5)]
    [InlineData(100_000)]
    [InlineData(200_000)]
    public void ReceivedBytes_AreTheOnesWritten(int expectedLength)
    {
        // The announced length can be missing, too small, exact or too large
        byte[] content = [.. Enumerable.Range(0, 100_000).Select(i => (byte)(i * 31 / 7))];
        var buffer = new ReceivedBytesBuffer(expectedLength);
        Assert.Empty(buffer.GetBytes());
        for (var i = 0; i < content.Length; i += 1000)
        {
            buffer.Write(content.AsSpan(i, 1000));
            if (i % 7000 == 0)
            {
                Assert.Equal(content[..(i + 1000)], buffer.GetBytes());
                Assert.Same(buffer.GetBytes(), buffer.GetBytes());
            }
        }

        Assert.Equal(content, buffer.GetBytes());
        Assert.Equal(content.Length, buffer.Length);
    }

    [Fact]
    public void Text_BodyInChunks_DecodesTheSequencesCutByTheChunks()
    {
        // A byte order mark, sequences of 2, 3 and 4 bytes, and invalid ones
        byte[] content = [0xEF, 0xBB, 0xBF, .. "aé€😀z"u8, 0xF0, 0x9F, 0x98, (byte)'b', 0x80, 0x80, 0x80, 0x80, 0xC3, 0xEF, 0xBB, 0xBF, 0xE2, 0x82];
        var expected = Encoding.UTF8.GetString(content.AsSpan(3));
        for (var first = 0; first <= content.Length; first++)
        {
            for (var second = first; second <= content.Length; second++)
            {
                Assert.Equal(expected, FetchBodyParsing.DecodeUtf8Parts([content.AsMemory(0, first), content.AsMemory(first, second - first), content.AsMemory(second)]));
            }
        }

        Assert.Equal(expected, FetchBodyParsing.DecodeUtf8Parts([.. content.Select((_, index) => new ReadOnlyMemory<byte>(content, index, 1))]));
        Assert.Equal("", FetchBodyParsing.DecodeUtf8Parts([]));
    }

    [Theory]
    [InlineData("text")]
    [InlineData("json")]
    public void Body_TextInLargeChunks_IsDecoded(string method)
    {
        // The chunks of more than 4 KB are not joined, and cut the characters
        var text = string.Concat(Enumerable.Repeat("é€😀", 10_000));
        var bytes = Encoding.UTF8.GetBytes('"' + text + '"');
        async IAsyncEnumerable<ReadOnlyMemory<byte>> ReadChunks()
        {
            await Task.CompletedTask;
            foreach (var chunk in bytes.Chunk(5003))
            {
                yield return chunk;
            }
        }

        _loader.Responses["https://example.com/text"] = new(ReadOnlyMemory<byte>.Empty) { RemainingContentBytes = ReadChunks() };
        var document = Load($"<script>fetch('text').then(response => response.{method}()).then(text => document.title = [text.length, text.replaceAll('\"', '') === 'é€😀'.repeat(10000)].join())</script>");
        Assert.Equal($"{(method == "text" ? text.Length + 2 : text.Length)},true", document.Title);
    }

    // https://github.com/annevk/orb
    [Theory]
    [InlineData("text/html", "", "<!DOCTYPE html><p>", true)]
    [InlineData("text/html", "", "window.executed = true", false)]
    [InlineData("text/html", "", "<!--/*--><html><body><script><!--//*/\nwindow.executed = true", false)]
    [InlineData("text/html", "", "<!-- comment -->\n<html><body>", true)]
    [InlineData("text/xml", "", "<?xml version='1.0'?><a/>", true)]
    [InlineData("application/json", "", "[1, 2]", true)]
    [InlineData("application/json", "", "", true)]
    [InlineData("application/json", "", "'use strict'; window.executed = true", false)]
    [InlineData("text/plain", "", "{ \"a\": 1 }", true)]
    [InlineData("text/plain", "", "{}", false)]
    [InlineData("text/plain", "nosniff", "window.executed = true", true)]
    [InlineData("application/pdf", "", "window.executed = true", true)]
    [InlineData("text/javascript", "", ")]}'\n{}", true)]
    [InlineData("text/javascript", "nosniff", "window.executed = true", false)]
    [InlineData("", "", "window.executed = true", false)]
    public void OpaqueResponseBlocking_Script(string contentType, string contentTypeOptions, string content, bool blocked)
    {
        List<KeyValuePair<string, string>> headers = [new("X-Content-Type-Options", contentTypeOptions)];
        if (contentType.Length > 0)
        {
            headers.Add(new("Content-Type", contentType));
        }

        _loader.Responses["https://other.example/resource"] = new DocumentResource(content) { Headers = headers };
        var document = Load("""
            <script>
              const script = document.createElement('script');
              script.onload = () => document.title = 'load';
              script.onerror = () => document.title = 'error';
              script.src = 'https://other.example/resource';
              document.head.append(script);
            </script>
            """);

        Assert.Equal(blocked ? "error" : "load", document.Title);
    }

    [Fact]
    public void OpaqueResponseBlocking_DoesNotBlockTheFetchMethodNorTheSameOriginResponses()
    {
        foreach (var url in new[] { "https://other.example/data", "https://example.com/data" })
        {
            _loader.Responses[url] = new DocumentResource("{}") { Headers = [new("Content-Type", "application/json")] };
        }

        var document = Load("""
            <script>
              (async () => {
                const response = await fetch('https://other.example/data', { mode: 'no-cors' });
                const script = document.createElement('script');
                script.onload = () => document.title = response.type + '|load';
                script.onerror = () => document.title = response.type + '|error';
                script.src = 'data';
                document.head.append(script);
              })();
            </script>
            """);

        Assert.Equal("opaque|load", document.Title);
    }

    [Fact]
    public void HttpCache_ReusesAFreshResponse()
    {
        _loader.Responses["https://example.com/fresh"] = new DocumentResource("cached") { Headers = [new("Cache-Control", "max-age=3600")] };
        var document = Load("""
            <script>
              (async () => {
                const first = await (await fetch('fresh')).text();
                const second = await (await fetch('fresh')).text();
                document.title = first + '|' + second;
              })();
            </script>
            """);

        Assert.Equal("cached|cached", document.Title);
        Assert.Single(_loader.Requests, request => request.Url == "https://example.com/fresh");
    }

    private const string FetchPrivateScript = "<!DOCTYPE html><script>fetch('private').then(r => r.text()).then(text => document.title = text)</script>";

    [Fact]
    public void HttpCache_IsNotSharedByDifferentCookieJars()
    {
        var alice = new CookieJar();
        var bob = new CookieJar();
        alice.SetCookie("https://example.com/", "user=alice; Secure; SameSite=None");
        bob.SetCookie("https://example.com/", "user=bob; Secure; SameSite=None");
        _loader.Handler = request => request.Url == "https://example.com/private" ? new DocumentResource(request.GetCookieHeader() ?? "none") { Headers = [new("Cache-Control", "private, max-age=3600")] } : null;

        Assert.Equal("user=alice", Load(FetchPrivateScript, alice).Title);
        Assert.Equal("user=bob", Load(FetchPrivateScript, bob).Title);
        Assert.Equal("none", Load(FetchPrivateScript).Title);
        Assert.Equal(3, _loader.Requests.Count(request => request.Url == "https://example.com/private"));

        // The contexts that have the same cookie jar share the stored responses
        Assert.Equal("user=alice", Load(FetchPrivateScript, alice).Title);
        Assert.Equal("user=bob", Load(FetchPrivateScript, bob).Title);
        Assert.Equal("none", Load(FetchPrivateScript).Title);
        Assert.Equal(3, _loader.Requests.Count(request => request.Url == "https://example.com/private"));
    }

    [Fact]
    public void HttpCache_WithoutCookieJar_IsNotSharedByDifferentAuthorizations()
    {
        _loader.Handler = request => request.Url == "https://example.com/private" ? new DocumentResource(request.Headers.FirstOrDefault(header => header.Key.Equals("Authorization", StringComparison.OrdinalIgnoreCase)).Value) { Headers = [new("Cache-Control", "max-age=3600")] } : null;
        foreach (var user in (string[])["alice", "bob", "alice"])
        {
            var document = Load("<!DOCTYPE html><script>fetch('private', { headers: { Authorization: '" + user + "' } }).then(r => r.text()).then(text => document.title = text)</script>");
            Assert.Equal(user, document.Title);
        }

        Assert.Equal(2, _loader.Requests.Count(request => request.Url == "https://example.com/private"));
    }

    [Fact]
    public void UserAgentStores_AreNotSharedByDifferentCookieJars()
    {
        var alice = new CookieJar();
        var bob = new CookieJar();
        Assert.Same(HttpCache.Get(_loader, alice), HttpCache.Get(_loader, alice));
        Assert.NotSame(HttpCache.Get(_loader, alice), HttpCache.Get(_loader, bob));
        Assert.NotSame(HttpCache.Get(_loader, alice), HttpCache.Get(_loader, cookieJar: null));
        Assert.NotSame(HttpCache.Get(_loader, alice), HttpCache.Get(new StubLoader(), alice));
        Assert.Same(CompressionDictionaries.Get(_loader, alice), CompressionDictionaries.Get(_loader, alice));
        Assert.NotSame(CompressionDictionaries.Get(_loader, alice), CompressionDictionaries.Get(_loader, bob));

        // The cache of the loader does not keep the cookie jar
        var reference = UseTemporaryCookieJar(_loader);
        for (var i = 0; i < 10 && reference.IsAlive; i++)
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
        }

        Assert.False(reference.IsAlive);

        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        static WeakReference UseTemporaryCookieJar(DocumentLoader loader)
        {
            var cookieJar = new CookieJar();
            _ = HttpCache.Get(loader, cookieJar);
            _ = CompressionDictionaries.Get(loader, cookieJar);
            return new WeakReference(cookieJar);
        }
    }

    [Fact]
    public void HttpCache_EvictsTheLeastRecentlyUsedResponses()
    {
        // Each response counts its body, its URL and a fixed size: the cache holds three responses of 1,000 bytes
        var now = DateTimeOffset.UtcNow;
        var keys = Enumerable.Range(0, 4).Select(i => HttpCache.GetKey("https://example.com", crossSite: false, WebPlatform.Urls.UrlParser.Parse("https://example.com/" + i, baseUrl: null)!)!).ToArray();
        var entrySize = GetHttpCacheSize(keys[0], new HttpCacheEntry(false, [], 200, "OK", [], new byte[1000], now, now));
        Assert.True(entrySize > 1000 + (keys[0].Length * sizeof(char)));
        var cache = new HttpCache { MaxSize = 3 * entrySize };
        for (var i = 0; i < 3; i++)
        {
            cache.Store(keys[i], new HttpCacheEntry(false, [], 200, "OK", [], new byte[1000], now, now));
        }

        Assert.Equal(3 * entrySize, cache.Size);
        Assert.NotNull(cache.Select(keys[0], includeCredentials: false, []));

        // The response of the URL that was not used for the longest time is evicted
        cache.Store(keys[3], new HttpCacheEntry(false, [], 200, "OK", [], new byte[1000], now, now));
        Assert.Equal(3 * entrySize, cache.Size);
        Assert.Null(cache.Select(keys[1], includeCredentials: false, []));
        Assert.All([keys[0], keys[2], keys[3]], key => Assert.NotNull(cache.Select(key, includeCredentials: false, [])));

        // A response that replaces another one counts the difference of their sizes
        cache.Store(keys[3], new HttpCacheEntry(false, [], 200, "OK", [], new byte[10], now, now));
        Assert.Equal((3 * entrySize) - 990, cache.Size);
        cache.Invalidate(keys[0]);
        Assert.Equal((2 * entrySize) - 990, cache.Size);
        cache.Invalidate(keys[2]);
        cache.Invalidate(keys[3]);
        Assert.Equal(0, cache.Size);
    }

    [Fact]
    public void HttpCache_EvictsTheOldestVariantsOfAUrl()
    {
        // The responses of one URL that vary on a request header are limited too
        var now = DateTimeOffset.UtcNow;
        var key = HttpCache.GetKey("https://example.com", crossSite: false, WebPlatform.Urls.UrlParser.Parse("https://example.com/vary", baseUrl: null)!)!;
        HttpCacheEntry CreateVariant(int i) => new(false, [new("X-Variant", i.ToString(CultureInfo.InvariantCulture))], 200, "OK", [new("Vary", "X-Variant")], new byte[1000], now, now);
        var entrySize = GetHttpCacheSize(key, CreateVariant(0));
        var cache = new HttpCache { MaxSize = 3 * entrySize };
        for (var i = 0; i < 5; i++)
        {
            cache.Store(key, CreateVariant(i));
            Assert.True(cache.Size <= 3 * entrySize);
        }

        Assert.Equal(3 * entrySize, cache.Size);
        Assert.Null(cache.Select(key, includeCredentials: false, [new("X-Variant", "1")]));
        Assert.All(["2", "3", "4"], variant => Assert.NotNull(cache.Select(key, includeCredentials: false, [new("X-Variant", variant)])));
    }

    [Fact]
    public void HttpCache_CountsTheHeadersAndTheUrls()
    {
        var now = DateTimeOffset.UtcNow;
        var cache = new HttpCache { MaxSize = 1024 * 1024 };
        var keys = new List<string>();
        string AddKey(string path)
        {
            var key = HttpCache.GetKey("https://example.com", crossSite: false, WebPlatform.Urls.UrlParser.Parse("https://example.com/" + path, baseUrl: null)!)!;
            keys.Add(key);
            return key;
        }

        // Large response headers, request headers and URLs, with an empty body
        var largeValue = new string('a', 50_000);
        for (var i = 0; i < 40; i++)
        {
            var id = i.ToString(CultureInfo.InvariantCulture);
            cache.Store(AddKey("response" + id), new HttpCacheEntry(false, [], 200, "OK", [new("X-Large", largeValue)], Array.Empty<byte>(), now, now));
            cache.Store(AddKey("request" + id), new HttpCacheEntry(false, [new("X-Large", largeValue)], 200, "OK", [], Array.Empty<byte>(), now, now));
            cache.Store(AddKey(id + "?" + largeValue), new HttpCacheEntry(false, [], 200, "OK", [], Array.Empty<byte>(), now, now));
            Assert.True(cache.Size <= cache.MaxSize);
        }

        // A character is two bytes: ten responses fit
        Assert.Equal(10, keys.Count(key => cache.Select(key, includeCredentials: false, []) is not null));

        // The headers of a 304 response are counted when they replace the ones of the stored response
        var entry = cache.Select(keys[^1], includeCredentials: false, [])!;
        var size = cache.Size;
        entry = cache.Freshen(keys[^1], entry, [new("X-Version", "12")], now, now);
        Assert.True(cache.Size > size + 20);
        cache.Freshen(keys[^1], entry, [new("X-Large", new string('a', 400_000))], now, now);
        Assert.True(cache.Size <= cache.MaxSize);

        foreach (var key in keys)
        {
            cache.Invalidate(key);
        }

        Assert.Equal(0, cache.Size);
    }

    /// <summary>The size that the HTTP cache counts for a stored response.</summary>
    private static long GetHttpCacheSize(string key, HttpCacheEntry entry)
    {
        var cache = new HttpCache();
        cache.Store(key, entry);
        return cache.Size;
    }

    [Fact]
    public void HttpCache_RevalidatesAStaleResponseWithItsValidator()
    {
        _loader.Handler = request => HeaderList.Get(request.Headers, "If-None-Match") == "\"v1\""
            ? new DocumentResource("") { StatusCode = 304, Headers = [new("ETag", "\"v1\""), new("X-Version", "2")] }
            : new DocumentResource("body") { Headers = [new("ETag", "\"v1\""), new("X-Version", "1"), new("Cache-Control", "no-cache")] };
        var document = Load("""
            <script>
              (async () => {
                const first = await fetch('stale');
                const second = await fetch('stale');
                document.title = [first.headers.get('x-version'), await first.text(), second.status, second.headers.get('x-version'), await second.text()].join('|');
              })();
            </script>
            """);

        Assert.Equal("1|body|200|2|body", document.Title);
        var requests = _loader.Requests.FindAll(request => request.Url == "https://example.com/stale");
        Assert.Equal(2, requests.Count);
        Assert.Null(HeaderList.Get(requests[0].Headers, "If-None-Match"));
        Assert.Equal("\"v1\"", HeaderList.Get(requests[1].Headers, "If-None-Match"));
    }

    // https://httpwg.org/http-extensions/draft-ietf-httpbis-no-vary-search.html
    [Theory]
    [InlineData("params=(\"utm\")", "a=1&utm=2", true)]
    [InlineData("params=(\"utm\")", "a=1", true)]
    [InlineData("params=(\"utm\")", "a=2&utm=1", false)]
    [InlineData("params, except=(\"a\")", "x=1&a=1", true)]
    [InlineData("key-order", "utm=1&a=1", true)]
    [InlineData("key-order=?0", "utm=1&a=1", false)]
    [InlineData("except=(\"a\")", "a=1&utm=2", false)]
    public void HttpCache_NoVarySearch(string noVarySearch, string query, bool cached)
    {
        _loader.Handler = request => request.Url.StartsWith("https://example.com/search?", StringComparison.Ordinal)
            ? new DocumentResource(request.Url["https://example.com/search?".Length..]) { Headers = [new("Cache-Control", "max-age=3600"), new("No-Vary-Search", noVarySearch)] }
            : null;
        var document = Load($$"""
            <script>
              (async () => {
                await (await fetch('search?a=1&utm=1')).text();
                const response = await fetch('search?{{query}}');
                document.title = new URL(response.url).search + '|' + await response.text();
              })();
            </script>
            """);

        Assert.Equal($"?{query}|{(cached ? "a=1&utm=1" : query)}", document.Title);
    }

    [Fact]
    public void HttpCache_NoVarySearch_FreshensTheEntryOfTheEquivalentUrl()
    {
        var count = 0;
        _loader.Handler = request =>
        {
            if (!request.Url.StartsWith("https://example.com/search?", StringComparison.Ordinal))
                return null;

            count++;
            return HeaderList.Get(request.Headers, "If-None-Match") is null
                ? new DocumentResource("body") { Headers = [new("Cache-Control", "max-age=0"), new("ETag", "\"v1\""), new("No-Vary-Search", "params")] }
                : new DocumentResource("") { StatusCode = 304, Headers = [new("Cache-Control", "max-age=3600")] };
        };
        var document = Load("""
            <script>
              (async () => {
                const results = [];
                for (const query of ['a', 'b', 'a', 'c']) {
                  results.push(await (await fetch('search?' + query)).text());
                }

                document.title = results.join('|');
              })();
            </script>
            """);

        Assert.Equal("body|body|body|body", document.Title);
        Assert.Equal(2, count);
    }

    [Fact]
    public async Task HttpCache_StaleWhileRevalidate_UsesTheStaleResponseAndRevalidatesItInTheBackground()
    {
        var count = 0;
        _loader.Handler = request => request.Url == "https://example.com/swr"
            ? new DocumentResource(Interlocked.Increment(ref count).ToString(System.Globalization.CultureInfo.InvariantCulture)) { Headers = [new("Cache-Control", "max-age=0, stale-while-revalidate=60")] }
            : null;
        var document = Load("""
            <script>
              (async () => {
                const results = [];
                for (let i = 0; i < 2; i++) {
                  results.push(await (await fetch('swr')).text());
                }

                document.title = results.join('|');
              })();
            </script>
            """);

        // The second fetch gets the stale response, and the response is revalidated in the background
        await WaitUntilAsync(() => document.Title.Length > 0 && Volatile.Read(ref count) == 2, () => document.Title + " " + count);
        Assert.Equal("1|1", document.Title);

        // The revalidated response is used by the next fetch, and a request that sets a maximum age waits for the validation
        TestScriptEngines.Evaluate(_engine, document.DefaultView!, "(async () => { document.title = await (await fetch('swr')).text() + '|' + await (await fetch('swr', { cache: 'no-cache' })).text(); })()");
        await WaitUntilAsync(() => document.Title.Split('|').Length == 2 && Volatile.Read(ref count) >= 4, () => document.Title + " " + count);
        Assert.Equal("2|4", document.Title);
    }

    [Fact]
    public async Task HttpCache_StaleWhileRevalidate_ProcessesTheClearSiteDataHeaderOfTheBackgroundRevalidation()
    {
        var count = 0;
        _loader.Handler = request =>
        {
            if (request.Url != "https://example.com/swr")
                return null;

            var value = Interlocked.Increment(ref count);
            List<KeyValuePair<string, string>> headers = [new("Cache-Control", "max-age=0, stale-while-revalidate=60")];
            if (value > 1)
            {
                headers.Add(new("Clear-Site-Data", "\"cookies\", \"cache\""));
            }

            return new DocumentResource(value.ToString(System.Globalization.CultureInfo.InvariantCulture)) { Headers = headers };
        };
        var document = Load("""
            <script>
              document.cookie = 'a=1';
              (async () => {
                const results = [document.cookie];
                for (let i = 0; i < 2; i++) {
                  results.push(await (await fetch('swr')).text());
                }

                document.title = results.join('|') + '|' + document.cookie;
              })();
            </script>
            """, new CookieJar());

        // The response of the background revalidation clears the cookies, and the HTTP cache: it is not stored either
        await WaitUntilAsync(() => document.Title.Length > 0 && Volatile.Read(ref count) == 2, () => document.Title + " " + count);
        Assert.Equal("a=1|1|1|", document.Title);
        TestScriptEngines.Evaluate(_engine, document.DefaultView!, "(async () => { document.title = await (await fetch('swr')).text(); })()");
        await WaitUntilAsync(() => document.Title == "3", () => document.Title + " " + count);
    }

    [Fact]
    public void HttpCache_CacheModes()
    {
        var count = 0;
        _loader.Handler = request => request.Url == "https://example.com/modes" ? new DocumentResource((++count).ToString(System.Globalization.CultureInfo.InvariantCulture)) { Headers = [new("Cache-Control", "max-age=3600")] } : null;
        var document = Load("""
            <script>
              (async () => {
                const results = [];
                for (const cache of ['default', 'default', 'no-store', 'force-cache', 'reload', 'default', 'no-cache', 'only-if-cached']) {
                  const response = await fetch('modes', { cache, mode: cache === 'only-if-cached' ? 'same-origin' : 'cors' });
                  results.push(cache + ':' + await response.text());
                }

                results.push(await fetch('missing', { cache: 'only-if-cached', mode: 'same-origin' }).then(() => 'resolved', e => e.name));
                document.title = results.join('|');
              })();
            </script>
            """);

        // no-store bypasses the cache; reload and no-cache update it
        Assert.Equal("default:1|default:1|no-store:2|force-cache:1|reload:3|default:3|no-cache:4|only-if-cached:4|TypeError", document.Title);
    }

    [Fact]
    public void HttpCache_OnlyIfCachedDirective_GetsAGatewayTimeoutWithoutAFreshResponse()
    {
        _loader.Handler = request => new DocumentResource("body") { Headers = [new("Cache-Control", "max-age=0"), new("ETag", "\"v1\"")] };
        var document = Load("""
            <script>
              (async () => {
                const results = [];
                for (const url of ['missing', 'stale', 'stale']) {
                  const response = await fetch(url, { headers: url === 'missing' || results.length === 2 ? { 'Cache-Control': 'only-if-cached' } : {} });
                  results.push(response.status);
                }

                document.title = results.join('|');
              })();
            </script>
            """);

        // The stale response is not validated: the request gets a 504 response
        Assert.Equal("504|200|504", document.Title);
        Assert.Single(_loader.Requests, request => request.Url == "https://example.com/stale");
        Assert.DoesNotContain(_loader.Requests, request => request.Url == "https://example.com/missing");
    }

    [Fact]
    public void HttpCache_StoresPartialResponses_ServesRangesAndCompletesThem()
    {
        _loader.Handler = request => (request.Url, HeaderList.Get(request.Headers, "Range")) switch
        {
            ("https://example.com/partial", "bytes=0-4") => new DocumentResource("01234") { StatusCode = 206, Headers = [new("Cache-Control", "max-age=3600"), new("Content-Range", "bytes 0-4/10"), new("ETag", "\"v1\"")] },
            ("https://example.com/partial", "bytes=5-") => new DocumentResource("56789") { StatusCode = 206, Headers = [new("Cache-Control", "max-age=3600"), new("Content-Range", "bytes 5-9/10"), new("ETag", "\"v1\"")] },
            _ => null,
        };
        var document = Load("""
            <script>
              (async () => {
                const results = [];
                for (const range of ['bytes=0-4', 'bytes=1-3', null, 'bytes=6-7', 'bytes=-2']) {
                  const response = await fetch('partial', { headers: range === null ? {} : { Range: range } });
                  results.push(response.status + ':' + (response.headers.get('Content-Range') ?? '') + ':' + await response.text());
                }

                document.title = results.join('|');
              })();
            </script>
            """);

        Assert.Equal("206:bytes 0-4/10:01234|206:bytes 1-3/10:123|200::0123456789|206:bytes 6-7/10:67|206:bytes 8-9/10:89", document.Title);
        var requests = _loader.Requests.FindAll(request => request.Url == "https://example.com/partial");
        Assert.Equal(["bytes=0-4", "bytes=5-"], requests.Select(request => HeaderList.Get(request.Headers, "Range")));
    }

    [Fact]
    public void HttpCache_PartialResponsesWithoutStrongValidator_AreNotCombined()
    {
        _loader.Handler = request => (request.Url, HeaderList.Get(request.Headers, "Range")) switch
        {
            ("https://example.com/changing", "bytes=0-4") => new DocumentResource("01234") { StatusCode = 206, Headers = [new("Cache-Control", "max-age=3600"), new("Content-Range", "bytes 0-4/10")] },
            ("https://example.com/changing", "bytes=5-") => new DocumentResource("fghij") { StatusCode = 206, Headers = [new("Cache-Control", "max-age=3600"), new("Content-Range", "bytes 5-9/10")] },
            ("https://example.com/changing", null) => new DocumentResource("abcdefghij") { Headers = [new("Cache-Control", "no-store")] },
            _ => null,
        };
        var document = Load("""
            <script>
              (async () => {
                await (await fetch('changing', { headers: { Range: 'bytes=0-4' } })).text();
                const response = await fetch('changing');
                document.title = response.status + ':' + await response.text();
              })();
            </script>
            """);

        // Without a strong validator, the stored bytes may come from another version: the complete representation is requested
        Assert.Equal("200:abcdefghij", document.Title);
        var requests = _loader.Requests.FindAll(request => request.Url == "https://example.com/changing");
        Assert.Equal(["bytes=0-4", "bytes=5-", null], requests.Select(request => HeaderList.Get(request.Headers, "Range")));
    }

    [Fact]
    public void HttpCache_PartialResponse_IsNotUsedForARangeItDoesNotContain()
    {
        var count = 0;
        _loader.Handler = request => request.Url == "https://example.com/range"
            ? new DocumentResource((++count).ToString(System.Globalization.CultureInfo.InvariantCulture) + "bc") { StatusCode = 206, Headers = [new("Cache-Control", "max-age=3600"), new("Content-Range", "bytes 0-2/10")] }
            : null;
        var document = Load("""
            <script>
              (async () => {
                const first = await (await fetch('range', { headers: { Range: 'bytes=0-2' } })).text();
                const second = await (await fetch('range', { headers: { Range: 'bytes=2-5' } })).text();
                document.title = first + '|' + second;
              })();
            </script>
            """);

        Assert.Equal("1bc|2bc", document.Title);
        Assert.Equal(2, count);
    }

    [Fact]
    public void Fetch_A421Response_IsRetriedOnceUnlessTheBodyIsAStream()
    {
        _loader.Handler = request => request.Url == "https://example.com/misdirected" ? new DocumentResource("misdirected") { StatusCode = 421 } : null;
        var document = Load("""
            <script>
              (async () => {
                const text = await fetch('misdirected', { method: 'POST', body: 'text' });
                const stream = await fetch('misdirected', { method: 'POST', duplex: 'half', body: new ReadableStream({ start(c) { c.enqueue(new Uint8Array([65])); c.close(); } }) });
                document.title = text.status + '|' + stream.status;
              })();
            </script>
            """);

        Assert.Equal("421|421", document.Title);
        Assert.Equal(3, _loader.Requests.Count(request => request.Url == "https://example.com/misdirected"));
    }

    // The value that errors the stream cannot always be converted to a string: the promise is still settled
    [Theory]
    [InlineData("Symbol('error')")]
    [InlineData("{ toString() { throw 1; } }")]
    [InlineData("new Error('error')")]
    public async Task Fetch_StreamedRequestBodyThatErrors_RejectsWithATypeError(string error)
    {
        var document = Load($$"""
            <script>
              fetch('body', { method: 'POST', duplex: 'half', body: new ReadableStream({ pull(c) { c.error({{error}}); } }) })
                .then(() => document.title = 'resolved', e => document.title = e.name);
            </script>
            """);

        await WaitUntilAsync(() => document.Title.Length > 0, () => document.Title);
        Assert.Equal("TypeError", document.Title);
    }

    [Fact]
    public void Fetch_StreamBody_IsNotReadByTheFetchOfADataUrl()
    {
        var document = Load("""
            <script>
              fetch('data:text/plain,test', { method: 'POST', duplex: 'half', body: new ReadableStream() })
                .then(response => response.text())
                .then(text => document.title = text);
            </script>
            """);

        Assert.Equal("test", document.Title);
    }

    [Fact]
    public void HttpCache_VaryAndInvalidation()
    {
        var count = 0;
        _loader.Handler = request => request.Url == "https://example.com/vary"
            ? new DocumentResource(request.Method + (++count).ToString(System.Globalization.CultureInfo.InvariantCulture)) { Headers = [new("Cache-Control", "max-age=3600"), new("Vary", "X-Test")] }
            : null;
        var document = Load("""
            <script>
              (async () => {
                const get = async (value, method = 'GET') => (await fetch('vary', { method, headers: { 'X-Test': value } })).text();
                document.title = [await get('a'), await get('a'), await get('b'), await get('a', 'POST'), await get('a')].join('|');
              })();
            </script>
            """);

        // The values nominated by Vary select the stored response, and a successful POST invalidates the stored responses
        Assert.Equal("GET1|GET1|GET2|POST3|GET4", document.Title);
    }

    /// <summary>A handler that answers the requests with the <c>Cookie</c> header that the loader sends, and records them.</summary>
    private Func<DocumentRequest, DocumentResource?> EchoCookies(List<string> requests, params KeyValuePair<string, string>[] headers) => request =>
    {
        if (request.Url.EndsWith("/", StringComparison.Ordinal) || request.Url.Contains("favicon", StringComparison.Ordinal))
            return null;

        var cookies = request.GetCookieHeader() ?? "none";
        var isConditional = HeaderList.Get(request.Headers, "If-None-Match") is not null;
        requests.Add(cookies + (isConditional ? " (conditional)" : ""));
        return isConditional
            ? new DocumentResource("") { StatusCode = 304, Headers = headers }
            : new DocumentResource(request.Destination == RequestDestination.Script ? "results.push('" + cookies + "')" : cookies) { Headers = [.. headers, new("Content-Type", request.Destination == RequestDestination.Script ? "text/javascript" : "text/html")] };
    };

    [Theory]
    [InlineData("Cookie")]
    [InlineData("Accept-Encoding, cookie")]
    public void HttpCache_VaryCookie_ReusesTheResponsesOfTheSameCookies(string vary)
    {
        var requests = new List<string>();
        _loader.Handler = EchoCookies(requests, new("Cache-Control", "private, max-age=600"), new("Vary", vary));
        var document = Load("""
            <script>
              (async () => {
                const get = async init => (await fetch('me.txt', init)).text();
                const results = [];
                document.cookie = 'user=alice';
                results.push(await get(), await get());
                document.cookie = 'user=bob';
                results.push(await get());
                results.push(await get({ credentials: 'omit' }));
                document.cookie = 'user=; max-age=0';
                results.push(await get(), await get());
                document.cookie = 'user=alice';
                results.push(await get());
                document.title = results.join('|');
              })();
            </script>
            """, new CookieJar());

        Assert.Equal("user=alice|user=alice|user=bob|none|none|none|user=alice", document.Title);
        Assert.Equal(["user=alice", "user=bob", "none", "none"], requests);
    }

    [Fact]
    public void HttpCache_WithoutVaryCookie_ReusesTheResponseWhenTheCookiesChange()
    {
        var requests = new List<string>();
        _loader.Handler = EchoCookies(requests, new("Cache-Control", "private, max-age=600"), new("Vary", "Accept-Encoding"));
        var document = Load("""
            <script>
              (async () => {
                const get = async () => (await fetch('me.txt')).text();
                document.cookie = 'user=alice';
                const first = await get();
                document.cookie = 'user=bob';
                document.title = first + '|' + await get();
              })();
            </script>
            """, new CookieJar());

        Assert.Equal("user=alice|user=alice", document.Title);
        Assert.Equal(["user=alice"], requests);
    }

    [Fact]
    public void HttpCache_VaryCookie_AppliesToTheSubresourcesAndTheNavigations()
    {
        var requests = new List<string>();
        _loader.Handler = EchoCookies(requests, new("Cache-Control", "private, max-age=600"), new("Vary", "Cookie"));
        var document = Load("""
            <body>
            <script>
              window.results = [];
              const load = (name, url) => new Promise(resolve => {
                const element = document.createElement(name);
                element.src = url;
                element.onload = () => { if (name === 'iframe') results.push(element.contentDocument.body.textContent); resolve(); };
                document.body.append(element);
              });
              (async () => {
                for (const user of ['alice', 'alice', 'bob']) {
                  document.cookie = 'user=' + user;
                  await load('script', 'me.js');
                  await load('iframe', 'me.html');
                }

                document.title = results.join('|');
              })();
            </script>
            """, new CookieJar());

        Assert.Equal("user=alice|user=alice|user=alice|user=alice|user=bob|user=bob", document.Title);
        Assert.Equal(["user=alice", "user=alice", "user=bob", "user=bob"], requests);
    }

    [Fact]
    public void HttpCache_VaryCookie_RevalidatesOnlyTheResponseOfTheSameCookies()
    {
        var requests = new List<string>();
        _loader.Handler = EchoCookies(requests, new("Cache-Control", "no-cache"), new("Vary", "Cookie"), new("ETag", "\"v1\""));
        var document = Load("""
            <script>
              (async () => {
                const get = async () => (await fetch('me.txt')).text();
                document.cookie = 'user=alice';
                const results = [await get(), await get(), await get()];
                document.cookie = 'user=bob';
                results.push(await get());
                document.title = results.join('|');
              })();
            </script>
            """, new CookieJar());

        Assert.Equal("user=alice|user=alice|user=alice|user=bob", document.Title);
        Assert.Equal(["user=alice", "user=alice (conditional)", "user=alice (conditional)", "user=bob"], requests);
    }

    [Fact]
    public async Task HttpCache_VaryCookie_StaleWhileRevalidate_DoesNotUseTheResponseOfOtherCookies()
    {
        var requests = new List<string>();
        _loader.Handler = EchoCookies(requests, new("Cache-Control", "max-age=0, stale-while-revalidate=60"), new("Vary", "Cookie"));
        var document = Load("""
            <script>
              (async () => {
                const get = async () => (await fetch('me.txt')).text();
                document.cookie = 'user=alice';
                const results = [await get()];
                document.cookie = 'user=bob';
                results.push(await get());
                document.title = results.join('|');
              })();
            </script>
            """, new CookieJar());

        await WaitUntilAsync(() => document.Title.Length > 0, () => document.Title);
        Assert.Equal("user=alice|user=bob", document.Title);
        Assert.Equal(["user=alice", "user=bob"], requests);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void HttpCache_VaryCookie_StoresTheCookiesOfTheRequest(bool sendsACopyOfTheRequest)
    {
        // The response sets a cookie: the next request does not have the cookies of the first one
        var count = 0;
        _loader.Handler = request =>
        {
            if (request.Url != "https://example.com/login")
                return null;

            // A loader that forwards the requests to another one may give it another object
            if (sendsACopyOfTheRequest)
            {
                request = new DocumentRequest(request.Url) { CookieJar = request.CookieJar, SiteForCookies = request.SiteForCookies, TopLevelOrigin = request.TopLevelOrigin, IncludeCredentials = request.IncludeCredentials };
            }

            count++;
            var cookies = request.GetCookieHeader() ?? "none";
            request.StoreCookies(["session=1"]);
            return new DocumentResource(cookies) { Headers = [new("Cache-Control", "max-age=600"), new("Vary", "Cookie")] };
        };
        var document = Load("""
            <script>
              (async () => {
                const get = async () => (await fetch('login')).text();
                document.title = [await get(), await get(), await get()].join('|');
              })();
            </script>
            """, new CookieJar());

        Assert.Equal("none|session=1|session=1", document.Title);
        Assert.Equal(2, count);
    }

    [Fact]
    public async Task HttpCache_StoresAStreamedBodyOnceItIsRead()
    {
        var chunks = Channel.CreateUnbounded<ReadOnlyMemory<byte>>();
        _loader.Responses["https://example.com/stream"] = new DocumentResource("a"u8.ToArray()) { Headers = [new("Cache-Control", "max-age=3600")], RemainingContentBytes = chunks.Reader.ReadAllAsync() };
        chunks.Writer.TryWrite("b"u8.ToArray());
        chunks.Writer.TryComplete();
        var document = Load("""
            <script>
              (async () => {
                const first = await (await fetch('stream')).text();
                const second = await (await fetch('stream')).text();
                document.title = first + '|' + second;
              })();
            </script>
            """);

        await WaitUntilAsync(() => document.Title.Length > 0, () => document.Title);
        Assert.Equal("ab|ab", document.Title);
        Assert.Single(_loader.Requests, request => request.Url == "https://example.com/stream");
    }

    [Theory]
    [InlineData("controller.abort()")]
    [InlineData("reader.cancel()")]
    public async Task HttpCache_DoesNotStoreTheStartOfACanceledBody(string cancel)
    {
        // The sequence of the loader ends without exception when the request is canceled
        var count = 0;
        var ended = false;
        async IAsyncEnumerable<ReadOnlyMemory<byte>> ReadChunks([EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            yield return "partial"u8.ToArray();
            while (!cancellationToken.IsCancellationRequested)
            {
                await Task.Delay(1, CancellationToken.None);
            }

            Volatile.Write(ref ended, true);
        }

        _loader.Handler = request => request.Url switch
        {
            "https://example.com/stream" when ++count == 1 => new DocumentResource(ReadOnlyMemory<byte>.Empty) { Headers = [new("Cache-Control", "max-age=3600")], RemainingContentBytes = ReadChunks() },
            "https://example.com/stream" => new DocumentResource("complete") { Headers = [new("Cache-Control", "max-age=3600")] },
            "https://example.com/ended" => new DocumentResource(Volatile.Read(ref ended) ? "true" : "false"),
            _ => null,
        };
        var document = Load($$"""
            <script>
              (async () => {
                const controller = new AbortController();
                const reader = (await fetch('stream', { signal: controller.signal })).body.getReader();
                const first = await reader.read();
                const second = reader.read().then(result => result.done ? 'done' : 'chunk', e => e.name);
                {{cancel}};
                const results = [new TextDecoder().decode(first.value), await second];
                for (let i = 0; i < 5; await new Promise(resolve => setTimeout(resolve, 1))) if (await (await fetch('ended', { cache: 'no-store' })).text() === 'true') i++;
                results.push(await (await fetch('stream')).text());
                document.title = results.join('|');
              })().catch(e => document.title = 'error: ' + e);
            </script>
            """);

        await WaitUntilAsync(() => document.Title.Length > 0, () => document.Title);
        Assert.Equal(cancel.StartsWith("reader", StringComparison.Ordinal) ? "partial|done|complete" : "partial|AbortError|complete", document.Title);
        Assert.Equal(2, count);
    }

    [Fact]
    public async Task HttpCache_StoresAStreamedBodyWhoseChunkBufferIsReused()
    {
        // The loader reads the body into one buffer, which it fills again once a chunk is read: the stored body is a copy
        static async IAsyncEnumerable<ReadOnlyMemory<byte>> ReadChunks()
        {
            var buffer = new byte[2];
            foreach (var chunk in (string[])["bc", "de"])
            {
                await Task.Yield();
                System.Text.Encoding.ASCII.GetBytes(chunk, buffer);
                yield return buffer;
            }

            buffer.AsSpan().Fill((byte)'x');
        }

        _loader.Responses["https://example.com/stream"] = new DocumentResource("a"u8.ToArray()) { Headers = [new("Cache-Control", "max-age=3600")], RemainingContentBytes = ReadChunks() };
        var document = Load("""
            <script>
              (async () => {
                const first = await (await fetch('stream')).text();
                const second = await (await fetch('stream')).text();
                document.title = first + '|' + second;
              })();
            </script>
            """);

        await WaitUntilAsync(() => document.Title.Length > 0, () => document.Title);
        Assert.Equal("abcde|abcde", document.Title);
        Assert.Single(_loader.Requests, request => request.Url == "https://example.com/stream");
    }

    [Fact]
    public void HttpCache_StoresTheBytesAndTheTextOfTheLoader()
    {
        // A part of an array, and a text that is not ASCII: the stored responses are the same bytes as the responses of the loader
        var buffer = "[ÿ\u0001body\u0000]"u8.ToArray();
        _loader.Responses["https://example.com/bytes"] = new DocumentResource(buffer.AsMemory(1, buffer.Length - 2)) { Headers = [new("Cache-Control", "max-age=3600")] };
        _loader.Responses["https://example.com/text"] = new DocumentResource("héllo € 😀") { Headers = [new("Cache-Control", "max-age=3600"), new("Content-Type", "text/plain; charset=windows-1252")] };
        var document = Load("""
            <script>
              (async () => {
                const read = async url => new Uint8Array(await (await fetch(url)).arrayBuffer()).join(',');
                document.title = [await read('bytes'), await read('bytes'), await read('text'), await read('text')].join('|');
              })();
            </script>
            """);

        var bytes = string.Join(',', buffer[1..^1]);
        var text = string.Join(',', System.Text.Encoding.UTF8.GetBytes("héllo € 😀"));
        Assert.Equal(string.Join('|', bytes, bytes, text, text), document.Title);
        Assert.Single(_loader.Requests, request => request.Url == "https://example.com/bytes");
        Assert.Single(_loader.Requests, request => request.Url == "https://example.com/text");
    }

    [Fact]
    public void HttpCache_KeepsTheBodyOfTheLoaderWithoutCopy()
    {
        // The array of the loader is the stored body
        var bytes = "body"u8.ToArray();
        Assert.Same(bytes, HttpCacheEntryBody.FromBytes(bytes).GetArray());

        // A part of an array is copied once, when the stored response is used
        var buffer = "--body--"u8.ToArray();
        var part = HttpCacheEntryBody.FromBytes(buffer.AsMemory(2, 4));
        Assert.Equal(4, part.Length);
        Assert.Equal(bytes, part.GetArray());
        Assert.Same(part.GetArray(), part.GetArray());

        // The text is encoded as UTF-8 once, when the stored response is used, and its size is the length of its UTF-8 bytes
        var text = HttpCacheEntryBody.FromText("héllo €");
        Assert.Equal(10, text.Length);
        Assert.Equal(System.Text.Encoding.UTF8.GetBytes("héllo €"), text.GetArray());
        Assert.Same(text.GetArray(), text.GetArray());

        var cache = new HttpCache();
        var now = DateTimeOffset.UtcNow;
        var key = HttpCache.GetKey("https://example.com", crossSite: false, WebPlatform.Urls.UrlParser.Parse("https://example.com/text", baseUrl: null)!)!;
        cache.Store(key, new HttpCacheEntry(false, [], 200, "OK", [], text, now, now));
        Assert.Equal(GetHttpCacheSize(key, new HttpCacheEntry(false, [], 200, "OK", [], Array.Empty<byte>(), now, now)) + 10, cache.Size);

        // Once its array is created, the body no longer keeps the array of the loader that holds the part
        var (slice, loaderBuffer) = CreateSliceBody();
        Assert.Equal(4, slice.GetArray().Length);
        GC.Collect();
        GC.WaitForPendingFinalizers();
        Assert.False(loaderBuffer.IsAlive);
        Assert.Equal("body"u8, slice.Span);

        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        static (HttpCacheEntryBody Body, WeakReference Buffer) CreateSliceBody()
        {
            var buffer = new byte[64 * 1024];
            "body"u8.CopyTo(buffer.AsSpan(1));
            return (HttpCacheEntryBody.FromBytes(buffer.AsMemory(1, 4)), new WeakReference(buffer));
        }
    }

    [Fact]
    public async Task XmlHttpRequest_StreamsTheResponseBody()
    {
        var chunks = Channel.CreateUnbounded<ReadOnlyMemory<byte>>();
        _loader.Responses["https://example.com/stream"] = new DocumentResource("a"u8.ToArray()) { Headers = [new("Content-Type", "text/plain")], RemainingContentBytes = chunks.Reader.ReadAllAsync() };
        var document = Load("""
            <script>
              const xhr = new XMLHttpRequest();
              const log = [];
              xhr.onreadystatechange = () => { log.push(xhr.readyState + ':' + xhr.responseText); document.title = log.join('|'); };
              xhr.onprogress = e => { log.push('progress:' + e.loaded); document.title = log.join('|'); };
              xhr.open('GET', 'stream');
              xhr.send();
            </script>
            """);

        // The events of each chunk are fired as it arrives (at most every 50 ms)
        await WaitUntilAsync(() => document.Title.EndsWith("progress:1", StringComparison.Ordinal), () => document.Title);
        Assert.True(Assert.Single(_loader.Requests, request => request.Url == "https://example.com/stream").StreamsResponseBody);
        await Task.Delay(100, TestContext.Current.CancellationToken);
        chunks.Writer.TryWrite("b"u8.ToArray());
        await WaitUntilAsync(() => document.Title.EndsWith("progress:2", StringComparison.Ordinal), () => document.Title);
        chunks.Writer.TryComplete();
        await WaitUntilAsync(() => document.Title.Contains("4:ab", StringComparison.Ordinal), () => document.Title);
        Assert.Equal("1:|2:|3:a|progress:1|3:ab|progress:2|4:ab", document.Title);
    }

    [Fact]
    public async Task XmlHttpRequest_ResponseTextHasTheChunksWhoseEventsAreNotFired()
    {
        var chunks = Channel.CreateUnbounded<ReadOnlyMemory<byte>>();
        _loader.Responses["https://example.com/stream"] = new DocumentResource("a"u8.ToArray()) { Headers = [new("Content-Type", "text/plain")], RemainingContentBytes = chunks.Reader.ReadAllAsync() };

        // The clock does not advance: the events of the chunks that follow the first one are not fired (they would be fired
        // less than 50 ms after the events of the previous chunk)
        var context = _contexts.Create(new BrowsingContextOptions
        {
            DocumentLoader = _loader,
            ScriptEngine = _engine,
            TimeProvider = new Microsoft.Extensions.Time.Testing.FakeTimeProvider(),
            UnhandledScriptError = (_, error) => _errors.Add(error),
        });
        var document = context.Navigate("https://example.com/", _ => """
            <script>
              const xhr = new XMLHttpRequest();
              let progress = 0;
              xhr.onprogress = () => progress++;
              document.addEventListener('read', () => { document.title = progress + ':' + xhr.responseText; });
              xhr.open('GET', 'stream');
              xhr.send();
            </script>
            """);

        string Read()
        {
            document.DispatchEvent(new Event("read"));
            return document.Title;
        }

        await WaitUntilAsync(() => Read() == "1:a", () => document.Title);
        chunks.Writer.TryWrite("b"u8.ToArray());
        await WaitUntilAsync(() => Read() == "1:ab", () => document.Title);
        chunks.Writer.TryComplete();
        Assert.Empty(_errors);
    }

    [Fact]
    public async Task XmlHttpRequest_BodyFailingAfterTheResponse_IsANetworkError()
    {
        var chunks = Channel.CreateUnbounded<ReadOnlyMemory<byte>>();
        _loader.Responses["https://example.com/stream"] = new DocumentResource("a"u8.ToArray()) { RemainingContentBytes = chunks.Reader.ReadAllAsync() };
        var document = Load("""
            <script>
              const xhr = new XMLHttpRequest();
              const log = [];
              for (const type of ['progress', 'load', 'error']) xhr.addEventListener(type, () => { log.push(type); document.title = log.join('|'); });
              xhr.open('GET', 'stream');
              xhr.send();
            </script>
            """);

        await WaitUntilAsync(() => document.Title == "progress", () => document.Title);
        chunks.Writer.TryComplete(new IOException("The connection was closed"));
        await WaitUntilAsync(() => document.Title != "progress", () => document.Title);
        Assert.Equal("progress|error", document.Title);
    }

    [Fact]
    public void Fetch_InterimResponses_AreTheFirstInterimResponseStart()
    {
        _loader.Handler = request =>
        {
            if (request.Url != "https://example.com/interim")
                return null;

            request.ReportInterimResponse(100, []);
            request.ReportInterimResponse(103, [new("Link", "</style.css>; rel=preload; as=style")]);
            return new DocumentResource("body"u8.ToArray());
        };
        var document = Load("""
            <script>
              fetch('interim').then(response => response.text()).then(() => {
                const [entry] = performance.getEntriesByName('https://example.com/interim');
                document.title = (entry.firstInterimResponseStart > 0) + '|' + (entry.firstInterimResponseStart <= entry.finalResponseHeadersStart) + '|' + (entry.responseStart === entry.firstInterimResponseStart);
              });
            </script>
            """);
        Assert.Equal("true|true|true", document.Title);

        // The early hints of a subresource are not processed
        Assert.DoesNotContain(_loader.Requests, request => request.Url == "https://example.com/style.css");
    }

    [Theory]
    [InlineData(100)]
    [InlineData(103)]
    [InlineData(199)]
    public void Fetch_FinalResponseWithAnInterimStatus_IsANetworkError(int status)
    {
        _loader.Responses["https://example.com/interim"] = new DocumentResource("body"u8.ToArray()) { StatusCode = status };
        var document = Load("""
            <script>
              fetch('interim').then(response => { document.title = response.status; }, e => { document.title = e.name; });
            </script>
            """);
        Assert.Equal("TypeError", document.Title);
    }

    [Fact]
    public void Fetch_InterimResponseWithAnInvalidHeader_IsANetworkError()
    {
        _loader.Handler = request =>
        {
            request.ReportInterimResponse(103, [new("X-Test", "a\0b")]);
            return new DocumentResource("body"u8.ToArray());
        };
        var document = Load("""
            <script>
              fetch('interim').then(response => { document.title = response.status; }, e => { document.title = e.name; });
            </script>
            """);
        Assert.Equal("TypeError", document.Title);
    }

    [Fact]
    public void DocumentRequest_ReportInterimResponse_RejectsTheFinalStatuses()
    {
        var request = new DocumentRequest("https://example.com/");
        Assert.Throws<ArgumentOutOfRangeException>("statusCode", () => request.ReportInterimResponse(101, []));
        Assert.Throws<ArgumentOutOfRangeException>("statusCode", () => request.ReportInterimResponse(200, []));

        var forwarded = new List<int>();
        var copy = new DocumentRequest("https://example.com/") { InterimResponseHandler = (status, _) => forwarded.Add(status) };
        copy.ReportInterimResponse(103, []);
        Assert.Equal([103], forwarded);
    }

    [Fact]
    public void EarlyHints_PreloadTheResourcesOfTheNavigation()
    {
        var loader = new StubLoader();
        loader.Responses["https://example.com/script.js"] = new DocumentResource("document.title += '|script';"u8.ToArray()) { Headers = [new("Content-Type", "text/javascript")] };
        loader.Responses["https://other.example/blocked.js"] = new DocumentResource(""u8.ToArray()) { Headers = [new("Content-Type", "text/javascript")] };
        loader.Handler = request =>
        {
            if (request.Url != "https://example.com/page")
                return null;

            // Only the first 103 response is processed, with its content security policy
            request.ReportInterimResponse(103, [new("Link", "</script.js>; rel=preload; as=script, <https://other.example/blocked.js>; rel=preload; as=script"), new("Content-Security-Policy", "script-src 'self'")]);
            request.ReportInterimResponse(103, [new("Link", "</other.js>; rel=preload; as=script")]);
            return new DocumentResource("""
                <script>document.title = 'page';</script>
                <script src="script.js"></script>
                <script>document.title += '|' + performance.getEntriesByName('https://example.com/script.js').map(entry => entry.initiatorType).join(',');</script>
                """u8.ToArray()) { Headers = [new("Content-Type", "text/html")] };
        };
        var context = _contexts.Create(new BrowsingContextOptions { DocumentLoader = loader, ScriptEngine = _engine, UnhandledScriptError = (_, error) => _errors.Add(error) });

        context.Navigate("https://example.com/page");
        _contexts.EventLoop.RunUntilIdle();

        Assert.Empty(_errors);
        Assert.Equal("page|script|early-hints", context.Document.Title);
        Assert.Single(loader.Requests, request => request.Url == "https://example.com/script.js");
        Assert.DoesNotContain(loader.Requests, request => request.Url is "https://other.example/blocked.js" or "https://example.com/other.js");
    }

    [Fact]
    public void EarlyHints_ConnectionAllowlistOfTheEarlyHintsResponse()
    {
        var loader = new StubLoader();
        loader.Responses["https://cdn.example/allowed.js"] = new DocumentResource(""u8.ToArray()) { Headers = [new("Content-Type", "text/javascript")] };
        loader.Responses["https://other.example/blocked.js"] = new DocumentResource(""u8.ToArray()) { Headers = [new("Content-Type", "text/javascript")] };
        loader.Handler = request =>
        {
            if (request.Url != "https://example.com/page")
                return null;

            // The allowlist of the 103 response applies to its preloads, the final response has none
            request.ReportInterimResponse(103, [new("Link", "<https://cdn.example/allowed.js>; rel=preload; as=script, <https://other.example/blocked.js>; rel=preload; as=script"), new("Connection-Allowlist", "(response-origin \"https://cdn.example/*\")")]);
            return new DocumentResource("<p>page</p>"u8.ToArray()) { Headers = [new("Content-Type", "text/html")] };
        };
        var context = _contexts.Create(new BrowsingContextOptions { DocumentLoader = loader, ScriptEngine = _engine });

        context.Navigate("https://example.com/page");
        _contexts.EventLoop.RunUntilIdle();

        Assert.Single(loader.Requests, request => request.Url == "https://cdn.example/allowed.js");
        Assert.DoesNotContain(loader.Requests, request => request.Url == "https://other.example/blocked.js");
    }

    [Fact]
    public async Task HttpDocumentLoader_StreamsTheBodyOfFetch()
    {
        using var handler = new StubHandler(_ => new System.Net.Http.HttpResponseMessage(System.Net.HttpStatusCode.OK) { Content = new System.Net.Http.StringContent("body") });
        using var client = new System.Net.Http.HttpClient(handler);
        var resource = await DocumentLoader.Create(client).LoadAsync(new DocumentRequest("https://example.com/stream")
        {
            Destination = RequestDestination.Empty,
            FollowRedirects = false,
            StreamsResponseBody = true,
        }, TestContext.Current.CancellationToken);

        Assert.NotNull(resource);
        Assert.NotNull(resource.RemainingContentBytes);
        var body = new List<byte>();
        await foreach (var chunk in resource.RemainingContentBytes.WithCancellation(TestContext.Current.CancellationToken))
        {
            body.AddRange(chunk.ToArray());
        }

        Assert.Equal("body", Encoding.UTF8.GetString([.. body]));
    }

    [Fact]
    public async Task HttpDocumentLoader_DoesNotFollowTheRedirectsOfFetch()
    {
        var requests = new List<string>();
        using var handler = new StubHandler(request =>
        {
            requests.Add(request.Method + " " + string.Join(";", request.Headers.Select(header => header.Key + "=" + string.Join(",", header.Value))));
            var response = new System.Net.Http.HttpResponseMessage(System.Net.HttpStatusCode.Found);
            response.Headers.Location = new Uri("/final", UriKind.Relative);
            return response;
        });

        using var client = new System.Net.Http.HttpClient(handler);
        var resource = await DocumentLoader.Create(client).LoadAsync(new DocumentRequest("https://example.com/start")
        {
            Method = "PUT",
            Destination = RequestDestination.Empty,
            Headers = [new("X-Test", "1"), new("Accept", "*/*")],
            FollowRedirects = false,
        }, TestContext.Current.CancellationToken);

        Assert.NotNull(resource);
        Assert.Equal(302, resource.StatusCode);
        Assert.Equal("Found", resource.StatusText);
        Assert.Equal(["PUT X-Test=1;Accept=*/*"], requests);
    }

    [Theory]
    [InlineData("match=\"/app/*\"", true)]
    [InlineData("match=\"/app/*\", id=\"v1\", match-dest=(\"script\" \"\"), type=raw, unknown=?1", true)]
    [InlineData("match=\"/app/*\", type=other", false)]
    [InlineData("match=\"https://other.example/app/*\"", false)]
    [InlineData("match=\"/app/(\\\\d+)\"", false)]
    [InlineData("match=\"{\"", false)]
    [InlineData("id=\"v1\"", false)]
    [InlineData("?0", false)]
    [InlineData("match=\"/app/*\", match-dest=\"script\"", false)]
    public void CompressionDictionary_ParseUseAsDictionary(string value, bool valid)
    {
        var url = global::Meziantou.Framework.WebPlatform.Urls.UrlParser.Parse("https://example.com/app/dictionary.txt", baseUrl: null)!;
        Assert.Equal(valid, CompressionDictionaries.ParseUseAsDictionary(value, url) is not null);
    }

    [Fact]
    public void CompressionDictionary_ParseUseAsDictionary_ProtocolWithAdjacentWildcards()
    {
        // Found by fuzzing: matching the protocol against the special schemes backtracked through every way to split them
        // between the wildcards
        var url = global::Meziantou.Framework.WebPlatform.Urls.UrlParser.Parse("https://example.com/app/dictionary.txt", baseUrl: null)!;
        Assert.Null(CompressionDictionaries.ParseUseAsDictionary("match=\":tt" + new string('*', 70) + "wpp" + new string('*', 9) + "ps://[e//*\"", url));
        Assert.Null(CompressionDictionaries.ParseUseAsDictionary("match=\"" + string.Concat(Enumerable.Range(0, 1000).Select(i => ":a" + i + "*")) + "x://example.com/*\"", url));
        Assert.NotNull(CompressionDictionaries.ParseUseAsDictionary("match=\"https://example.com/app/" + new string('*', 100) + "\"", url));
    }

    [Fact]
    public void CompressionDictionary_BestMatch()
    {
        var url = global::Meziantou.Framework.WebPlatform.Urls.UrlParser.Parse("https://example.com/app/dictionary.txt", baseUrl: null)!;
        var dictionaries = new CompressionDictionaries();
        var now = DateTimeOffset.UnixEpoch;
        KeyValuePair<string, string>[] headers = [new("Cache-Control", "max-age=60")];
        dictionaries.Register("partition", url, CompressionDictionaries.ParseUseAsDictionary("match=\"/app/*\", id=\"general\"", url)!, [1], 200, headers, now, now);
        dictionaries.Register("partition", url, CompressionDictionaries.ParseUseAsDictionary("match=\"/app/scripts/*\", id=\"specific\"", url)!, [2], 200, headers, now, now);
        dictionaries.Register("partition", url, CompressionDictionaries.ParseUseAsDictionary("match=\"/app/*\", match-dest=(\"style\"), id=\"style\"", url)!, [3], 200, headers, now, now);

        Assert.Equal("specific", dictionaries.FindBestMatch("partition", global::Meziantou.Framework.WebPlatform.Urls.UrlParser.Parse("https://example.com/app/scripts/a.js", baseUrl: null)!, "script", now)?.Options.Id);
        Assert.Equal("style", dictionaries.FindBestMatch("partition", global::Meziantou.Framework.WebPlatform.Urls.UrlParser.Parse("https://example.com/app/scripts/a.css", baseUrl: null)!, "style", now)?.Options.Id);
        Assert.Equal("general", dictionaries.FindBestMatch("partition", global::Meziantou.Framework.WebPlatform.Urls.UrlParser.Parse("https://example.com/app/a.js", baseUrl: null)!, "", now)?.Options.Id);
        Assert.Null(dictionaries.FindBestMatch("other", global::Meziantou.Framework.WebPlatform.Urls.UrlParser.Parse("https://example.com/app/a.js", baseUrl: null)!, "", now));
        Assert.Equal(":" + Convert.ToBase64String(System.Security.Cryptography.SHA256.HashData([1])) + ":", CompressionDictionaries.GetAvailableDictionaryValue(dictionaries.FindBestMatch("partition", global::Meziantou.Framework.WebPlatform.Urls.UrlParser.Parse("https://example.com/app/a.js", baseUrl: null)!, "", now)!));
        Assert.Equal("\"a\\\"b\\\\c\"", CompressionDictionaries.GetDictionaryIdValue("a\"b\\c"));
        Assert.Null(dictionaries.FindBestMatch("partition", global::Meziantou.Framework.WebPlatform.Urls.UrlParser.Parse("https://example.com/app/a.js", baseUrl: null)!, "", now.AddMinutes(2)));
    }

    [Fact]
    public void CompressionDictionary_StoreIsBounded()
    {
        var dictionaries = new CompressionDictionaries();
        var now = DateTimeOffset.UnixEpoch;
        KeyValuePair<string, string>[] headers = [new("Cache-Control", "max-age=60")];
        global::Meziantou.Framework.WebPlatform.Urls.UrlRecord Url(string path) => global::Meziantou.Framework.WebPlatform.Urls.UrlParser.Parse("https://example.com" + path, baseUrl: null)!;
        void Register(string path, byte[] content) => dictionaries.Register("partition", Url(path), CompressionDictionaries.ParseUseAsDictionary("match=\"" + path + "*\"", Url(path))!, content, 200, headers, now, now);

        // A body longer than the HTTP cache stores is not registered
        Register("/too-long/", new byte[HttpCache.MaxBodyLength + 1]);
        Assert.Null(dictionaries.FindBestMatch("partition", Url("/too-long/a.js"), "", now));

        // The dictionaries registered the longest ago are removed when the others take too many bytes (the same array is
        // registered for each one: the store counts the bytes of each dictionary)
        var content = new byte[HttpCache.MaxBodyLength];
        var count = (int)(CompressionDictionaries.MaxTotalLength / content.Length);
        for (var i = 0; i <= count; i++)
        {
            Register("/d" + i.ToString(CultureInfo.InvariantCulture) + "/", content);
        }

        Assert.Null(dictionaries.FindBestMatch("partition", Url("/d0/a.js"), "", now));
        for (var i = 1; i <= count; i++)
        {
            Assert.NotNull(dictionaries.FindBestMatch("partition", Url("/d" + i.ToString(CultureInfo.InvariantCulture) + "/a.js"), "", now));
        }
    }

    // The test key of RFC 9421 (https://www.rfc-editor.org/rfc/rfc9421.html#name-example-ed25519-test-key)
    private static readonly byte[] SignatureTestPrivateKey = Convert.FromBase64String("n4Ni+HpISpVObnQMW0wOhCKROaIKqKtW/2ZYb2p9KcU=");
    private static readonly byte[] SignatureTestPublicKey = global::Meziantou.Framework.WebPlatform.Cryptography.Ed25519.GetPublicKey(SignatureTestPrivateKey);

    [Theory]
    [InlineData("tag=\"ed25519-integrity\"", false, true)]
    [InlineData("tag=\"other\"", false, false)]
    [InlineData("tag=\"ed25519-integrity\";alg=\"ed25519\"", false, false)]
    [InlineData("tag=\"ed25519-integrity\"", true, false)]
    public void IntegritySignatures_Verify(string extraParameters, bool tamper, bool valid)
    {
        var publicKey = global::Meziantou.Framework.WebPlatform.Cryptography.Ed25519.GetPublicKey(SignatureTestPrivateKey);
        var keyId = Convert.ToBase64String(publicKey);
        var url = global::Meziantou.Framework.WebPlatform.Urls.UrlParser.Parse("https://example.com/script.js?x=1", baseUrl: null)!;
        var digest = "sha-256=:" + Convert.ToBase64String(System.Security.Cryptography.SHA256.HashData("body"u8)) + ":";
        var input = "(\"unencoded-digest\";sf \"@path\";req \"@status\");keyid=\"" + keyId + "\";" + extraParameters;
        var signatureBase = "\"unencoded-digest\";sf: " + digest + "\n\"@path\";req: /script.js\n\"@status\": 200\n\"@signature-params\": " + input;
        var signature = global::Meziantou.Framework.WebPlatform.Cryptography.Ed25519.Sign(SignatureTestPrivateKey, SignatureTestPublicKey, Encoding.UTF8.GetBytes(signatureBase));
        if (tamper)
        {
            signature[0] ^= 1;
        }

        KeyValuePair<string, string>[] headers = [new("Unencoded-Digest", digest), new("Signature-Input", "sig=" + input), new("Signature", "sig=:" + Convert.ToBase64String(signature) + ":")];
        var result = IntegritySignatures.Verify(new IntegritySignatureContext(url, "GET", [], 200, headers), DateTimeOffset.UnixEpoch);
        var isOfProfile = !extraParameters.Contains("other", StringComparison.Ordinal) && !extraParameters.Contains("alg", StringComparison.Ordinal);
        Assert.Equal(isOfProfile && !valid, result.Failed);
        Assert.Equal(valid, SubresourceIntegrity.Matches("body"u8, opaque: false, "ed25519-" + keyId, result));
        Assert.Equal("sig0=(\"unencoded-digest\";sf);keyid=\"" + keyId + "\";tag=\"ed25519-integrity\"", IntegritySignatures.GetAcceptSignature("ed25519-" + keyId + " sha256-abc"));
    }

    [Fact]
    public void Integrity_ManyPublicKeys_AreReadInLinearTime()
    {
        const int Count = 200_000;
        static byte[] CreateKey(int index)
        {
            var key = new byte[32];
            BitConverter.TryWriteBytes(key, index);
            return key;
        }

        var metadata = string.Join(' ', Enumerable.Range(0, Count).Select(i => "ed25519-" + Convert.ToBase64String(CreateKey(i))));
        var keys = CpuTimeBudget.Run("200,000 public keys", TimeSpan.FromSeconds(20), () => SubresourceIntegrity.ParsePublicKeys(metadata + " " + metadata));
        Assert.Equal(Count, keys.Count);
        Assert.Equal(Convert.ToBase64String(CreateKey(1)), keys[1]);

        Assert.True(SubresourceIntegrity.Matches([], opaque: false, metadata, new IntegritySignatureResult(Failed: false, [CreateKey(-1), CreateKey(Count - 1)])));
        Assert.False(SubresourceIntegrity.Matches([], opaque: false, metadata, new IntegritySignatureResult(Failed: false, [CreateKey(-1)])));
        Assert.False(SubresourceIntegrity.Matches([], opaque: false, metadata));
    }

    [Fact]
    public void IntegritySignatures_RequestComponentsAreTheHeadersThatWereSent()
    {
        // The server signs the Accept-Signature header it received, which the fetch adds to its copy of the request
        var keyId = Convert.ToBase64String(global::Meziantou.Framework.WebPlatform.Cryptography.Ed25519.GetPublicKey(SignatureTestPrivateKey));
        string? received = null;
        _loader.Handler = request =>
        {
            if (request.Url != "https://example.com/signed.js")
                return null;

            received = HeaderList.Get(request.Headers, "Accept-Signature");
            var body = "document.title = 'ran';";
            var digest = "sha-256=:" + Convert.ToBase64String(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(body))) + ":";
            var input = "(\"unencoded-digest\";sf \"accept-signature\";req);keyid=\"" + keyId + "\";tag=\"ed25519-integrity\"";
            var signatureBase = "\"unencoded-digest\";sf: " + digest + "\n\"accept-signature\";req: " + received + "\n\"@signature-params\": " + input;
            var signature = global::Meziantou.Framework.WebPlatform.Cryptography.Ed25519.Sign(SignatureTestPrivateKey, SignatureTestPublicKey, Encoding.UTF8.GetBytes(signatureBase));
            return new DocumentResource(body)
            {
                Headers = [new("Content-Type", "text/javascript"), new("Unencoded-Digest", digest), new("Signature-Input", "sig=" + input), new("Signature", "sig=:" + Convert.ToBase64String(signature) + ":")],
            };
        };

        var document = Load("<script src='signed.js' integrity='ed25519-" + keyId + "'></script>");

        Assert.Equal(IntegritySignatures.GetAcceptSignature("ed25519-" + keyId), received);
        Assert.Equal("ran", document.Title);
    }

    private sealed class StubLoader : DocumentLoader
    {
        public Dictionary<string, DocumentResource> Responses { get; } = new(StringComparer.Ordinal);

        public List<DocumentRequest> Requests { get; } = [];

        private readonly List<CancellationToken> _cancellationTokens = [];

        /// <summary>The response of a request whose URL has no response in <see cref="Responses"/>, or null.</summary>
        public Func<DocumentRequest, DocumentResource?>? Handler { get; set; }

        public override ValueTask<DocumentResource?> LoadAsync(DocumentRequest request, CancellationToken cancellationToken)
        {
            Requests.Add(request);
            _cancellationTokens.Add(cancellationToken);
            return ValueTask.FromResult(Responses.GetValueOrDefault(request.Url) ?? Handler?.Invoke(request));
        }

        /// <summary>Whether the first request whose URL ends with <paramref name="path"/> was canceled.</summary>
        public bool IsCanceled(string path) => _cancellationTokens[Requests.FindIndex(request => request.Url.EndsWith(path, StringComparison.Ordinal))].IsCancellationRequested;
    }

    /// <summary>A body whose next chunk never arrives, which records whether an enumerator was disposed, even when it was never moved.</summary>
    private sealed class PendingBody : IAsyncEnumerable<ReadOnlyMemory<byte>>
    {
        private volatile bool _isReleased;

        public bool IsReleased => _isReleased;

        public IAsyncEnumerator<ReadOnlyMemory<byte>> GetAsyncEnumerator(CancellationToken cancellationToken = default) => new Enumerator(this, cancellationToken);

        private sealed class Enumerator(PendingBody body, CancellationToken cancellationToken) : IAsyncEnumerator<ReadOnlyMemory<byte>>
        {
            public ReadOnlyMemory<byte> Current => default;

            public async ValueTask<bool> MoveNextAsync()
            {
                await Task.Delay(Timeout.Infinite, cancellationToken);
                return false;
            }

            public ValueTask DisposeAsync()
            {
                body._isReleased = true;
                return ValueTask.CompletedTask;
            }
        }
    }

    /// <summary>A body whose next chunk never arrives: records whether it is being read, canceled and disposed.</summary>
    private sealed class TrackedBody : IAsyncEnumerable<ReadOnlyMemory<byte>>
    {
        private volatile bool _isReading;
        private volatile bool _wasCanceled;
        private volatile bool _isDisposed;

        public bool IsReading => _isReading;

        public bool WasCanceled => _wasCanceled;

        public bool IsDisposed => _isDisposed;

        public async IAsyncEnumerator<ReadOnlyMemory<byte>> GetAsyncEnumerator(CancellationToken cancellationToken = default)
        {
            try
            {
                _isReading = true;
                await Task.Delay(Timeout.Infinite, cancellationToken);
                yield break;
            }
            finally
            {
                _wasCanceled = cancellationToken.IsCancellationRequested;
                _isDisposed = true;
            }
        }
    }

    private sealed class CountedBody(int chunkCount, int chunkLength) : IAsyncEnumerable<ReadOnlyMemory<byte>>
    {
        private int _chunksRead;

        public int ChunksRead => Volatile.Read(ref _chunksRead);

        public async IAsyncEnumerator<ReadOnlyMemory<byte>> GetAsyncEnumerator(CancellationToken cancellationToken = default)
        {
            var chunk = new byte[chunkLength];
            for (var i = 0; i < chunkCount; i++)
            {
                await Task.Yield();
                Interlocked.Increment(ref _chunksRead);
                yield return chunk;
            }
        }
    }

    private sealed class StubHandler(Func<System.Net.Http.HttpRequestMessage, System.Net.Http.HttpResponseMessage> respond) : System.Net.Http.HttpMessageHandler
    {
        protected override Task<System.Net.Http.HttpResponseMessage> SendAsync(System.Net.Http.HttpRequestMessage request, CancellationToken cancellationToken) => Task.FromResult(respond(request));
    }
}
