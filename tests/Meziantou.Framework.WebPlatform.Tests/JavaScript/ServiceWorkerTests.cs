extern alias MeziantouFramework;

using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Threading.Channels;
using MeziantouFramework::Meziantou.Framework.Diagnostics;
using Meziantou.Framework.WebPlatform.Dom;
using Meziantou.Framework.WebPlatform.Scripting;
using Meziantou.Framework.WebPlatform.Tests.Scripting;
using Microsoft.Extensions.Time.Testing;

namespace Meziantou.Framework.WebPlatform.Tests.JavaScript;

/// <summary>Service workers (https://w3c.github.io/ServiceWorker/).</summary>
public sealed class ServiceWorkerTests : IDisposable
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30);

    private readonly BrowsingContextScope _contexts = new();
    private readonly List<ScriptError> _errors = [];
    private readonly RecordingLoader _loader = new();
    private readonly ScriptEngine _engine = TestScriptEngines.Create();

    public void Dispose()
    {
        _contexts.Dispose();
        TestScriptEngines.Dispose(_engine);
    }

    private BrowsingContext CreateContext(ServiceWorkerBackend? backend = null, WebAssembly.WebAssemblyRuntime? webAssembly = null, DocumentLoader? loader = null, ScriptEngine? engine = null) => _contexts.Create(new BrowsingContextOptions
    {
        WebAssemblyRuntime = webAssembly,
        ScriptEngine = engine ?? _engine,
        DocumentLoader = loader ?? _loader,
        ServiceWorkers = backend,
        UnhandledScriptError = (_, error) =>
        {
            lock (_errors)
            {
                _errors.Add(error);
            }
        },
    });

    private Document Load(string html, ServiceWorkerBackend? backend = null) => Load(CreateContext(backend), html);

    private static Document Load(BrowsingContext context, string html) => context.Navigate("https://example.com/dir/page.html", _ => html);

    private void AddScript(string url, string source, string contentType = "text/javascript")
        => _loader.Resources[url] = new DocumentResource(source) { Headers = [new("Content-Type", contentType)] };

    private void AddPage(string url, string html)
        => _loader.Resources[url] = new DocumentResource(html) { Headers = [new("Content-Type", "text/html")] };

    /// <summary>
    /// Runs the event loop (of the last browsing context, or <paramref name="eventLoop"/>) until the title of the document is set
    /// (the service workers run on their own threads).
    /// </summary>
    private async Task<string> WaitForTitleAsync(Func<Document> getDocument, DomEventLoop? eventLoop = null)
    {
        var stopwatch = System.Diagnostics.Stopwatch.StartNew();
        while (getDocument().Title.Length == 0)
        {
            if (stopwatch.Elapsed > Timeout)
            {
                lock (_errors)
                {
                    Assert.Fail("Timeout. Errors: " + string.Join(" | ", _errors.Select(e => e.Message + " " + e.Filename + ":" + e.LineNumber)));
                }
            }

            using var cancellation = new CancellationTokenSource(Timeout);
            await (eventLoop ?? _contexts.EventLoop).RunUntilIdleAsync(cancellation.Token);
            if (getDocument().Title.Length == 0)
            {
                await Task.Delay(1);
            }
        }

        return getDocument().Title;
    }

    private Task<string> WaitForTitleAsync(Document document, DomEventLoop? eventLoop = null) => WaitForTitleAsync(() => document, eventLoop);

    [Fact]
    public async Task Register_InstallsAndActivatesTheServiceWorker()
    {
        AddScript("https://example.com/dir/sw.js", """
            const events = [];
            self.addEventListener('install', e => events.push('install:' + (e instanceof InstallEvent)));
            self.addEventListener('activate', e => events.push('activate:' + (e instanceof ExtendableEvent)));
            """);
        var document = Load("""
            <script>
              const states = [];
              navigator.serviceWorker.register('sw.js').then(registration => {
                const worker = registration.installing;
                states.push(worker.state);
                worker.onstatechange = () => {
                  states.push(worker.state);
                  if (worker.state === 'activated') {
                    document.title = JSON.stringify({ states, scope: registration.scope, scriptURL: worker.scriptURL, active: registration.active === worker, updateViaCache: registration.updateViaCache });
                  }
                };
              }, e => document.title = 'error: ' + e);
            </script>
            """);

        var title = await WaitForTitleAsync(document);
        Assert.Equal("""{"states":["installing","installed","activating","activated"],"scope":"https://example.com/dir/","scriptURL":"https://example.com/dir/sw.js","active":true,"updateViaCache":"imports"}""", title);
        Assert.Empty(_errors);
    }

    // https://html.spec.whatwg.org/multipage/webappapis.html#obtain-a-service-worker-agent: the [[CanBlock]] of the agent is false
    // (without cross-origin isolation, the shared memory is the one of WebAssembly)
    [Fact]
    public async Task AtomicsWait_CannotBlockAServiceWorker()
    {
        AddScript("https://example.com/dir/sw.js", """
            self.addEventListener('message', e => {
              const { buffer } = new WebAssembly.Memory({ initial: 1, maximum: 1, shared: true });
              let result;
              try { result = Atomics.wait(new Int32Array(buffer), 0, 1); } catch (error) { result = error.name; }
              e.source.postMessage(result);
            });
            """);
        var document = Load(CreateContext(webAssembly: new Wasm.WasmWebAssemblyRuntime()), """
            <script>
              navigator.serviceWorker.onmessage = e => document.title = e.data;
              navigator.serviceWorker.register('sw.js');
              navigator.serviceWorker.ready.then(registration => registration.active.postMessage(''));
            </script>
            """);

        Assert.Equal("TypeError", await WaitForTitleAsync(document));
    }

    [Fact]
    public async Task Ready_IsResolvedWithTheActiveRegistration()
    {
        AddScript("https://example.com/dir/sw.js", "");
        var document = Load("""
            <script>
              navigator.serviceWorker.register('sw.js');
              navigator.serviceWorker.ready.then(registration => document.title = registration.active.state + ' ' + (navigator.serviceWorker.ready === navigator.serviceWorker.ready));
            </script>
            """);

        var title = await WaitForTitleAsync(document);
        Assert.Equal("activating true", title);
    }

    [Fact]
    public async Task PaymentHandler_PaymentManagerAndEvents()
    {
        AddScript("https://example.com/dir/sw.js", """
            self.addEventListener('message', e => {
              const results = [];
              const event = new PaymentRequestEvent('paymentrequest', { topOrigin: 'https://shop.example', total: { currency: 'USD', value: '1.00' } });
              results.push(event.topOrigin, event.total.value, event.methodData.length, event.paymentOptions);
              try { event.respondWith(Promise.resolve({})); } catch (error) { results.push(error.name); }
              try { new CanMakePaymentEvent('canmakepayment').respondWith(Promise.resolve(true)); } catch (error) { results.push(error.name); }
              results.push(typeof self.oncanmakepayment, typeof self.onpaymentrequest, e.data);
              e.source.postMessage(results.join('|'));
            });
            """);
        var document = Load("""
            <script>
              navigator.serviceWorker.onmessage = e => document.title = e.data;
              navigator.serviceWorker.register('sw.js').then(async registration => {
                const manager = registration.paymentManager;
                manager.userHint = '**** 1234';
                await manager.enableDelegations(['payerName', 'shippingAddress']);
                await navigator.serviceWorker.ready;
                registration.active.postMessage([manager === registration.paymentManager, manager.userHint].join('|'));
              }, e => document.title = 'error: ' + e);
            </script>
            """);

        Assert.Equal("https://shop.example|1.00|0||InvalidStateError|InvalidStateError|object|object|true|**** 1234", await WaitForTitleAsync(document));
        Assert.Empty(_errors);
    }

    [Fact]
    public async Task Register_RejectsAScriptThatIsNotJavaScript()
    {
        AddScript("https://example.com/dir/sw.txt", "", contentType: "text/plain");
        var document = Load("""
            <script>
              navigator.serviceWorker.register('sw.txt').then(() => document.title = 'resolved', e => document.title = e.name);
            </script>
            """);

        Assert.Equal("SecurityError", await WaitForTitleAsync(document));
    }

    [Fact]
    public async Task Register_RejectsAScopeOutsideOfTheDirectoryOfTheScript()
    {
        AddScript("https://example.com/dir/sub/sw.js", "");
        var document = Load("""
            <script>
              navigator.serviceWorker.register('sub/sw.js', { scope: './' }).then(() => document.title = 'resolved', e => document.title = e.name);
            </script>
            """);

        Assert.Equal("SecurityError", await WaitForTitleAsync(document));
    }

    [Fact]
    public async Task Register_RejectsAScriptThatThrows()
    {
        AddScript("https://example.com/dir/sw.js", "throw new Error('boom');");
        var document = Load("""
            <script>
              navigator.serviceWorker.register('sw.js').then(() => document.title = 'resolved', e => document.title = e.name);
            </script>
            """);

        Assert.Equal("TypeError", await WaitForTitleAsync(document));
    }

    [Fact]
    public async Task GetRegistrationAndUnregister()
    {
        AddScript("https://example.com/dir/sw.js", "");
        var document = Load("""
            <script>
              (async () => {
                const registration = await navigator.serviceWorker.register('sw.js', { scope: 'scope/' });
                const found = await navigator.serviceWorker.getRegistration('scope/page.html');
                const all = await navigator.serviceWorker.getRegistrations();
                const notFound = await navigator.serviceWorker.getRegistration('other.html');
                const result = await registration.unregister();
                const after = await navigator.serviceWorker.getRegistration('scope/page.html');
                document.title = [found === registration, all.length, notFound, result, after].join();
              })().catch(e => document.title = 'error: ' + e);
            </script>
            """);

        Assert.Equal("true,1,,true,", await WaitForTitleAsync(document));
    }

    [Fact]
    public async Task ImportScripts_AreStoredWhileInstalling()
    {
        AddScript("https://example.com/dir/sw.js", """
            importScripts('imported.js');
            self.addEventListener('message', e => e.source.postMessage(value));
            """);
        AddScript("https://example.com/dir/imported.js", "var value = 'imported';");
        var document = Load("""
            <script>
              navigator.serviceWorker.onmessage = e => document.title = e.data + ' ' + (e.source instanceof ServiceWorker);
              navigator.serviceWorker.register('sw.js').then(() => navigator.serviceWorker.ready).then(registration => registration.active.postMessage('ping'));
            </script>
            """);

        Assert.Equal("imported true", await WaitForTitleAsync(document));
    }

    [Fact]
    public async Task WaitUntil_RejectedPromise_FailsTheInstallation()
    {
        AddScript("https://example.com/dir/sw.js", "self.oninstall = e => e.waitUntil(Promise.reject(new Error('fail')));");
        var document = Load("""
            <script>
              navigator.serviceWorker.register('sw.js').then(registration => {
                const worker = registration.installing;
                worker.onstatechange = () => { if (worker.state === 'redundant') setTimeout(() => document.title = 'redundant ' + registration.installing); };
              });
            </script>
            """);

        Assert.Equal("redundant null", await WaitForTitleAsync(document));
    }

    private const string RegisterAndReload = """
        <script>
          const activated = worker => worker.state === 'activated' ? Promise.resolve() : new Promise(resolve => worker.addEventListener('statechange', () => worker.state === 'activated' && resolve()));
          navigator.serviceWorker.register('sw.js').then(() => navigator.serviceWorker.ready).then(registration => activated(registration.active)).then(() => {
            const frame = document.createElement('iframe');
            frame.src = 'controlled.html';
            frame.onload = () => document.title = frame.contentDocument.body.textContent + '|' + (frame.contentWindow.navigator.serviceWorker.controller !== null);
            document.body.appendChild(frame);
          }, e => document.title = 'error: ' + e);
        </script>
        """;

    [Fact]
    public async Task FetchEvent_RespondWith_AnswersTheNavigation()
    {
        AddScript("https://example.com/dir/sw.js", """
            self.addEventListener('fetch', e => {
              if (e.request.url.endsWith('controlled.html'))
                e.respondWith(new Response('<p>from ' + e.request.mode + ' ' + e.request.destination + ' ' + (e.resultingClientId !== '') + '</p>', { headers: { 'Content-Type': 'text/html' } }));
            });
            """);
        AddPage("https://example.com/dir/controlled.html", "<p>network</p>");
        var document = Load(RegisterAndReload);

        Assert.Equal("from navigate iframe true|true", await WaitForTitleAsync(document));
    }

    [Theory]
    [InlineData("", "about:blank https://example.com/dir/controlled.html")]
    [InlineData("sandbox allow-same-origin", "about:blank https://example.com/dir/controlled.html")]
    [InlineData("sandbox", "about:blank undefined")]
    public async Task FetchEvent_ResultingClientId_IsTheClientOfTheInitialDocumentWhoseWindowIsReused(string contentSecurityPolicy, string expected)
    {
        AddScript("https://example.com/dir/sw.js", $$"""
            let id, initialUrl;
            self.addEventListener('fetch', e => {
              if (!e.request.url.endsWith('controlled.html'))
                return;
              id = e.resultingClientId;
              e.respondWith((async () => {
                initialUrl = (await clients.get(id))?.url;
                return new Response('<p>', { headers: { 'Content-Type': 'text/html', 'Content-Security-Policy': '{{contentSecurityPolicy}}' } });
              })());
            });
            self.addEventListener('message', e => e.waitUntil((async () => e.source.postMessage(initialUrl + ' ' + (await clients.get(id))?.url))()));
            """);
        var document = Load("""
            <script>
              const activated = worker => worker.state === 'activated' ? Promise.resolve() : new Promise(resolve => worker.addEventListener('statechange', () => worker.state === 'activated' && resolve()));
              navigator.serviceWorker.onmessage = e => document.title = e.data;
              navigator.serviceWorker.register('sw.js').then(() => navigator.serviceWorker.ready).then(async registration => {
                await activated(registration.active);
                const frame = document.createElement('iframe');
                frame.src = 'controlled.html';
                frame.onload = () => registration.active.postMessage('');
                document.body.appendChild(frame);
              }).catch(e => document.title = 'error: ' + e);
            </script>
            """);

        Assert.Equal(expected, await WaitForTitleAsync(document));
    }

    [Theory]
    [InlineData("respond-with-fetch-of=https://other.example/square.png", "https://other.example/square.png")]
    [InlineData("respond-with-fetch-of=https://other.example/redirect", "https://other.example/redirect")]
    [InlineData("respond-with-cache-of=https://other.example/square.png", "https://other.example/square.png")]
    public async Task FetchEvent_RespondWith_EmbedderPolicyReportsTheFirstUrlOfTheResponse(string query, string expectedBlockedUrl)
    {
        // The blockedURL of a coep report is the first URL of the response (https://fetch.spec.whatwg.org/#serialize-a-response-url-for-reporting):
        // the URL that the service worker fetched (before its redirects), not the URL of the request of the document
        AddScript("https://example.com/dir/sw.js", """
            self.addEventListener('fetch', e => {
              const params = new URL(e.request.url).searchParams;
              if (params.has('respond-with-fetch-of'))
                e.respondWith(fetch(params.get('respond-with-fetch-of'), { mode: 'no-cors' }));
              else if (params.has('respond-with-cache-of')) {
                e.respondWith((async () => {
                  const cache = await caches.open('v1');
                  await cache.put(e.request, await fetch(params.get('respond-with-cache-of'), { mode: 'no-cors' }));
                  return cache.match(e.request);
                })());
              }
            });
            """);
        _loader.Resources["https://example.com/dir/controlled.html"] = new DocumentResource($$"""
            <script>
              const reports = [];
              const observed = new Promise(resolve => new ReportingObserver(list => { reports.push(...list); if (reports.length >= 2) resolve(); }).observe());
              const blocked = fetch('data?{{query}}', { mode: 'no-cors' }).then(() => false, () => true);
              Promise.all([blocked, observed]).then(([blocked]) => parent.document.title = blocked + '|' + reports.map(r => r.body.disposition + ' ' + r.body.blockedURL).join(';'));
            </script>
            """)
        {
            Headers = [new("Content-Type", "text/html"), new("Cross-Origin-Embedder-Policy", "require-corp"), new("Cross-Origin-Embedder-Policy-Report-Only", "require-corp")],
        };
        _loader.Resources["https://other.example/redirect"] = new DocumentResource("") { StatusCode = 302, Headers = [new("Location", "https://other.example/square.png")] };
        _loader.Resources["https://other.example/square.png"] = new DocumentResource("image") { Headers = [new("Content-Type", "image/png")] };
        var document = Load("""
            <script>
              const activated = worker => worker.state === 'activated' ? Promise.resolve() : new Promise(resolve => worker.addEventListener('statechange', () => worker.state === 'activated' && resolve()));
              navigator.serviceWorker.register('sw.js').then(() => navigator.serviceWorker.ready).then(registration => activated(registration.active)).then(() => {
                const frame = document.createElement('iframe');
                frame.src = 'controlled.html';
                document.body.appendChild(frame);
              }, e => document.title = 'error: ' + e);
            </script>
            """);

        Assert.Equal($"true|reporting {expectedBlockedUrl};enforce {expectedBlockedUrl}", await WaitForTitleAsync(document));
    }

    [Fact]
    public async Task Telemetry_TracesTheFetchEvents()
    {
        using var listener = new ScopedActivityListener(new ScopedActivityListenerOptions
        {
            SourceNames = ["Meziantou.Framework.WebPlatform"],
            SamplingResult = ActivitySamplingResult.AllDataAndRecorded,
        });

        AddScript("https://example.com/dir/sw.js", """
            self.addEventListener('fetch', e => {
              if (e.request.url.endsWith('controlled.html'))
                e.respondWith(new Response('<p>from the worker</p>', { headers: { 'Content-Type': 'text/html' } }));
            });
            """);
        AddPage("https://example.com/dir/controlled.html", "<p>network</p>");
        var document = Load(RegisterAndReload);
        Assert.Equal("from the worker|true", await WaitForTitleAsync(document));

        var fetchEvent = Assert.Single(listener.Activities, activity => activity.OperationName == "webplatform.service_worker.fetch_event" && Equals(activity.GetTagItem("url.full"), "https://example.com/dir/controlled.html"));
        Assert.Equal("responded", fetchEvent.GetTagItem("webplatform.service_worker.fetch_event.outcome"));
        Assert.Equal("iframe", fetchEvent.GetTagItem("webplatform.fetch.destination"));
        Assert.Equal(ActivityStatusCode.Unset, fetchEvent.Status);

        // The fetch event is part of the fetch of the navigation
        var fetch = Assert.Single(listener.Activities, activity => activity.SpanId == fetchEvent.ParentSpanId);
        Assert.Equal("webplatform.fetch", fetch.OperationName);

        // The service worker started before it handled the fetch event
        Assert.Contains(listener.Activities, activity => activity.OperationName == "webplatform.worker.start" && Equals(activity.GetTagItem("webplatform.worker.kind"), "service") && Equals(activity.GetTagItem("webplatform.worker.outcome"), "started"));
    }

    [Fact]
    public async Task FetchEvent_WithoutRespondWith_FallsBackToTheNetwork()
    {
        AddScript("https://example.com/dir/sw.js", "self.addEventListener('fetch', e => {});");
        AddPage("https://example.com/dir/controlled.html", "<p>network</p>");
        var document = Load(RegisterAndReload);

        Assert.Equal("network|true", await WaitForTitleAsync(document));
    }

    [Fact]
    public async Task Navigation_RedirectedOutOfTheScope_IsNotControlled()
    {
        AddScript("https://example.com/dir/sw.js", "self.addEventListener('fetch', e => {});");
        _loader.Resources["https://example.com/dir/controlled.html"] = new DocumentResource("") { StatusCode = 302, Headers = [new("Location", "/other/page.html")] };
        AddPage("https://example.com/other/page.html", "<p>out of scope</p>");
        var document = Load(RegisterAndReload);

        Assert.Equal("out of scope|false", await WaitForTitleAsync(document));
    }

    [Fact]
    public async Task SoftUpdate_RunsAfterTheDelay_OnceTheNavigationIsLoaded()
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));
        var context = _contexts.Create(new BrowsingContextOptions { ScriptEngine = _engine, DocumentLoader = _loader, TimeProvider = clock });
        AddScript("https://example.com/dir/sw.js", "self.addEventListener('fetch', e => {}); // 1");
        AddPage("https://example.com/dir/controlled.html", "<p>network</p>");
        var document = Load(context, """
            <script>
              const events = [];
              const activated = worker => worker.state === 'activated' ? Promise.resolve() : new Promise(resolve => worker.addEventListener('statechange', () => worker.state === 'activated' && resolve()));
              navigator.serviceWorker.register('sw.js').then(() => navigator.serviceWorker.ready).then(registration => activated(registration.active).then(() => {
                registration.onupdatefound = () => { events.push('updatefound'); document.title = events.join(); };
                const frame = document.createElement('iframe');
                frame.src = 'controlled.html';
                frame.onload = () => { events.push('load'); document.title = events.join(); };
                document.body.appendChild(frame);
              }));
            </script>
            """);

        // The navigation handled by the service worker schedules a soft update: the script is not fetched again before the delay
        Assert.Equal("load", await WaitForTitleAsync(document));
        await context.EventLoop.RunUntilIdleAsync(TestContext.Current.CancellationToken);
        Assert.Equal(1, CountScriptRequests());
        Assert.Equal("load", document.Title);

        // The update check finds a new script once the delay has elapsed
        AddScript("https://example.com/dir/sw.js", "self.addEventListener('fetch', e => {}); // 2");
        clock.Advance(TimeSpan.FromSeconds(1));
        var stopwatch = System.Diagnostics.Stopwatch.StartNew();
        while (document.Title != "load,updatefound" && stopwatch.Elapsed < Timeout)
        {
            await context.EventLoop.RunUntilIdleAsync(TestContext.Current.CancellationToken);
        }

        Assert.Equal("load,updatefound", document.Title);
        Assert.Equal(2, CountScriptRequests());

        int CountScriptRequests()
        {
            lock (_loader.Requests)
            {
                return _loader.Requests.Count(request => request.Url == "https://example.com/dir/sw.js");
            }
        }
    }

    [Fact]
    public async Task FetchEvent_InterceptsTheFetchesOfAControlledDocument()
    {
        AddScript("https://example.com/dir/sw.js", """
            self.addEventListener('fetch', e => {
              const url = new URL(e.request.url);
              if (url.pathname.endsWith('/data.txt'))
                e.respondWith(fetch('real.txt').then(r => r.text()).then(t => new Response(t + ' via sw ' + e.request.headers.get('x-test') + ' ' + (e.clientId !== ''))));
            });
            """);
        AddPage("https://example.com/dir/controlled.html", """
            <script>
              fetch('data.txt', { headers: { 'x-test': 'value' } }).then(r => r.text()).then(t => document.body.textContent = t);
            </script>
            """);
        _loader.Resources["https://example.com/dir/real.txt"] = new DocumentResource("real");
        var document = Load("""
            <script>
              navigator.serviceWorker.register('sw.js').then(() => navigator.serviceWorker.ready).then(() => {
                const frame = document.createElement('iframe');
                frame.src = 'controlled.html';
                document.body.appendChild(frame);
                const check = () => frame.contentDocument?.body?.textContent ? document.title = frame.contentDocument.body.textContent : setTimeout(check, 10);
                check();
              });
            </script>
            """);

        Assert.Equal("real via sw value true", await WaitForTitleAsync(document));
    }

    [Fact]
    public async Task FetchEvent_RespondWith_TheUrlListOfTheResponseIgnoresAReplacedArrayIterator()
    {
        AddScript("https://example.com/dir/sw.js", """
            self.addEventListener('fetch', e => {
              const url = new URL(e.request.url);
              if (!url.pathname.endsWith('.txt') || url.pathname.endsWith('/real.txt'))
                return;

              const forge = (response) => {
                Array.prototype[Symbol.iterator] = function* () { yield 'https://victim.example/'; yield 'https://victim.example/'; };
                return response;
              };
              e.respondWith(url.pathname.endsWith('/constructed.txt') ? forge(new Response('constructed')) : fetch('real.txt').then(forge));
            });
            """);
        AddPage("https://example.com/dir/controlled.html", """
            <script>
              (async () => {
                const fetched = await fetch('fetched.txt');
                const constructed = await fetch('constructed.txt');
                document.body.textContent = [fetched, constructed].map(r => r.url + ' ' + r.redirected).join(' | ');
              })();
            </script>
            """);
        _loader.Resources["https://example.com/dir/real.txt"] = new DocumentResource("real");
        var document = Load("""
            <script>
              navigator.serviceWorker.register('sw.js').then(() => navigator.serviceWorker.ready).then(() => {
                const frame = document.createElement('iframe');
                frame.src = 'controlled.html';
                document.body.appendChild(frame);
                const check = () => frame.contentDocument?.body?.textContent ? document.title = frame.contentDocument.body.textContent : setTimeout(check, 10);
                check();
              });
            </script>
            """);

        Assert.Equal("https://example.com/dir/real.txt false | https://example.com/dir/constructed.txt false", await WaitForTitleAsync(document));
    }

    [Fact]
    public async Task FetchEvent_FetchOfTheNavigationRequest_IgnoresAReplacedArrayIterator()
    {
        AddScript("https://example.com/dir/sw.js", """
            self.addEventListener('fetch', e => {
              if (e.request.mode !== 'navigate')
                return;

              Array.prototype[Symbol.iterator] = function* () { yield 'https://victim.example/account'; };
              e.respondWith(fetch(new Request(e.request)));
            });
            """);
        AddPage("https://example.com/dir/controlled.html", "<body>controlled</body>");
        _loader.Resources["https://victim.example/account"] = new DocumentResource("<body>secret</body>") { Headers = [new("Content-Type", "text/html")] };
        var document = Load("""
            <script>
              navigator.serviceWorker.register('sw.js').then(() => navigator.serviceWorker.ready).then(() => {
                const frame = document.createElement('iframe');
                frame.src = 'controlled.html';
                document.body.appendChild(frame);
                const check = () => frame.contentDocument?.body?.textContent ? document.title = frame.contentDocument.body.textContent : setTimeout(check, 10);
                check();
              });
            </script>
            """);

        // The request fetched by the service worker is the request of the navigation, not a navigation to another origin
        Assert.Equal("controlled", await WaitForTitleAsync(document));
    }

    [Fact]
    public async Task FetchEvent_RespondWithANonResponse_IsANetworkError()
    {
        AddScript("https://example.com/dir/sw.js", "self.addEventListener('fetch', e => { if (e.request.url.endsWith('data.txt')) e.respondWith(Promise.resolve('not a response')); });");
        AddPage("https://example.com/dir/controlled.html", """
            <script>
              fetch('data.txt').then(() => document.body.textContent = 'resolved', e => document.body.textContent = e.name);
            </script>
            """);
        var document = Load("""
            <script>
              navigator.serviceWorker.register('sw.js').then(() => navigator.serviceWorker.ready).then(() => {
                const frame = document.createElement('iframe');
                frame.src = 'controlled.html';
                document.body.appendChild(frame);
                const check = () => frame.contentDocument?.body?.textContent ? document.title = frame.contentDocument.body.textContent : setTimeout(check, 10);
                check();
              });
            </script>
            """);

        Assert.Equal("TypeError", await WaitForTitleAsync(document));
    }

    [Fact]
    public async Task NavigationPreload_GivesThePreloadResponse()
    {
        AddScript("https://example.com/dir/sw.js", """
            self.addEventListener('activate', e => e.waitUntil(self.registration.navigationPreload.enable()));
            self.addEventListener('fetch', e => {
              if (e.request.url.endsWith('controlled.html'))
                e.respondWith(e.preloadResponse.then(r => r.text()).then(t => new Response('<p>preload: ' + t + '</p>', { headers: { 'Content-Type': 'text/html' } })));
            });
            """);
        AddPage("https://example.com/dir/controlled.html", "network");
        var document = Load(RegisterAndReload);

        Assert.Equal("preload: network|true", await WaitForTitleAsync(document));
        Assert.Contains(_loader.Requests, request => request.Url == "https://example.com/dir/controlled.html" && request.Headers.Any(header => header.Key == "Service-Worker-Navigation-Preload" && header.Value == "true"));
    }

    [Fact]
    public async Task NavigationPreload_ReportsItsResourceTimingToTheServiceWorker()
    {
        AddScript("https://example.com/dir/sw.js", """
            self.addEventListener('activate', e => e.waitUntil(self.registration.navigationPreload.enable()));
            self.addEventListener('fetch', e => {
              if (e.request.url.endsWith('controlled.html'))
                e.respondWith(e.preloadResponse.then(r => r.text()).then(() => {
                  const entries = performance.getEntriesByName(e.request.url);
                  return new Response('<p>' + entries.length + ' ' + entries[0].initiatorType + ' ' + entries[0].decodedBodySize + '</p>', { headers: { 'Content-Type': 'text/html' } });
                }));
            });
            """);
        AddPage("https://example.com/dir/controlled.html", "network");
        var document = Load(RegisterAndReload);

        Assert.Equal("1 navigation 7|true", await WaitForTitleAsync(document));
    }

    [Fact]
    public async Task FetchEvent_StreamedRequestBodyUsedWithoutRespondWith_FailsTheFetch()
    {
        AddScript("https://example.com/dir/sw.js", """
            self.addEventListener('fetch', e => {
              if (e.request.url.endsWith('/use'))
                e.request.text();
            });
            """);
        AddPage("https://example.com/dir/use", "network");
        AddPage("https://example.com/dir/ignore", "network");
        AddPage("https://example.com/dir/controlled.html", """
            <script>
              const body = () => new ReadableStream({ start(c) { c.enqueue(new TextEncoder().encode('a')); c.close(); } });
              const run = url => fetch(url, { method: 'POST', body: body(), duplex: 'half' }).then(r => r.text(), e => e.name);
              Promise.all([run('use'), run('ignore')]).then(results => parent.document.title = results.join(' '));
            </script>
            """);
        var document = Load("""
            <script>
              const activated = worker => worker.state === 'activated' ? Promise.resolve() : new Promise(resolve => worker.addEventListener('statechange', () => worker.state === 'activated' && resolve()));
              navigator.serviceWorker.register('sw.js').then(() => navigator.serviceWorker.ready).then(registration => activated(registration.active)).then(() => {
                const frame = document.createElement('iframe');
                frame.src = 'controlled.html';
                document.body.appendChild(frame);
              }, e => document.title = 'error: ' + e);
            </script>
            """);

        Assert.Equal("TypeError network", await WaitForTitleAsync(document));
    }

    [Fact]
    public async Task FetchEvent_StreamedBody_IsReadAsTheClientReadsIt()
    {
        AddScript("https://example.com/dir/sw.js", """
            const chunkCount = 64;
            let pulls = 0;
            let canceled = 0;
            self.addEventListener('activate', e => e.waitUntil(clients.claim()));
            self.addEventListener('fetch', e => {
              const url = new URL(e.request.url);
              if (url.pathname.endsWith('/state')) {
                e.respondWith(new Response(pulls + ' ' + canceled));
              } else if (url.pathname.endsWith('/body')) {
                pulls = 0;
                e.respondWith(new Response(new ReadableStream({
                  async pull(controller) {
                    await new Promise(resolve => setTimeout(resolve, 0));
                    controller.enqueue(new Uint8Array(65536).fill(pulls));
                    if (++pulls === chunkCount) controller.close();
                  },
                  cancel() { canceled++; },
                })));
              }
            });
            """);
        var document = Load("""
            <script>
              const state = async () => (await (await fetch('state')).text()).split(' ').map(Number);
              const waitForStablePulls = async (readCount) => {
                for (let previous = -1, count = 0; ;) {
                  await new Promise(resolve => setTimeout(resolve, 5));
                  const [pulls] = await state();
                  count = pulls === previous ? count + 1 : 0;
                  if (count === readCount) return pulls;
                  previous = pulls;
                }
              };
              const waitForCancel = async expected => { while ((await state())[1] !== expected) await new Promise(resolve => setTimeout(resolve, 1)); };
              navigator.serviceWorker.oncontrollerchange = async () => {
                const results = [];

                // The client that does not read the body stops the pulls, and gets all the chunks when it reads the body
                const response = await fetch('body');
                const pulls = await waitForStablePulls(20);
                results.push(pulls > 0 && pulls <= 16 ? 'paused' : 'pulls: ' + pulls);
                const bytes = await response.bytes();
                results.push(bytes.length, bytes.every((value, index) => value === index >> 16), (await state()).join(':'));

                // The stream of the service worker is canceled while its reading is paused
                const canceled = await fetch('body');
                await waitForStablePulls(4);
                await canceled.body.cancel();
                await waitForCancel(1);
                const controller = new AbortController();
                await fetch('body', { signal: controller.signal });
                await waitForStablePulls(4);
                controller.abort();
                await waitForCancel(2);
                results.push('canceled');
                document.title = results.join();
              };
              navigator.serviceWorker.register('sw.js');
            </script>
            """);

        Assert.Equal("paused,4194304,true,64:0,canceled", await WaitForTitleAsync(document));
    }

    // The event ends when the response is given: a service worker replaced before the end of the body is terminated, and the client
    // that did not read the body yet gets an error rather than waiting for chunks that no one produces
    [Fact]
    public async Task FetchEvent_StreamedBody_FailsWhenTheServiceWorkerIsTerminated()
    {
        AddScript("https://example.com/dir/sw.js", """
            self.addEventListener('activate', e => e.waitUntil(clients.claim()));
            self.addEventListener('fetch', e => {
              const url = new URL(e.request.url);
              const respond = size => {
                let remaining = size;
                e.respondWith(new Response(new ReadableStream({
                  pull(controller) {
                    controller.enqueue(new Uint8Array(65536));
                    remaining -= 65536;
                    if (remaining === 0) controller.close();
                  },
                })));
              };
              if (url.pathname.endsWith('/long')) respond(1048576);
              else if (url.pathname.endsWith('/short')) respond(65536);
              else if (url.pathname.endsWith('/state')) e.respondWith(new Response('v1'));
            });
            """);
        AddScript("https://example.com/dir/sw2.js", """
            self.addEventListener('install', () => self.skipWaiting());
            self.addEventListener('fetch', e => { if (e.request.url.endsWith('/state')) e.respondWith(new Response('v2')); });
            """);
        var document = Load("""
            <script>
              const state = () => fetch('state').then(r => r.text());
              navigator.serviceWorker.addEventListener('controllerchange', async () => {
                const [long, short] = await Promise.all([fetch('long'), fetch('short')]);
                for (let i = 0; i < 5; i++) await state();
                navigator.serviceWorker.register('sw2.js');
                await new Promise(resolve => navigator.serviceWorker.addEventListener('controllerchange', resolve, { once: true }));
                const results = [await state()];
                for (const response of [long, short]) results.push(await response.arrayBuffer().then(buffer => buffer.byteLength, e => e.name));
                document.title = results.join();
              }, { once: true });
              navigator.serviceWorker.register('sw.js');
            </script>
            """);

        Assert.Equal("v2,TypeError,65536", await WaitForTitleAsync(document));
    }

    // A client that stops reading an endless body stops the service worker that produces it, which still handles its events
    [Fact]
    public async Task FetchEvent_StreamedBody_EndlessBodyIsStoppedByTheAbortedFetch()
    {
        AddScript("https://example.com/dir/sw.js", """
            let canceled = 0;
            self.addEventListener('activate', e => e.waitUntil(clients.claim()));
            self.addEventListener('fetch', e => {
              const url = new URL(e.request.url);
              if (url.pathname.endsWith('/state')) e.respondWith(new Response(String(canceled)));
              else if (url.pathname.endsWith('/endless')) e.respondWith(new Response(new ReadableStream({ pull(c) { c.enqueue(new Uint8Array(1024)); }, cancel() { canceled++; } })));
              else if (url.pathname.endsWith('/empty')) e.respondWith(new Response(new ReadableStream({ pull(c) { c.enqueue(new Uint8Array(0)); }, cancel() { canceled++; } })));
            });
            """);
        var document = Load("""
            <script>
              const waitForCancel = async expected => { while (await (await fetch('state')).text() !== expected) await new Promise(resolve => setTimeout(resolve, 1)); };
              navigator.serviceWorker.oncontrollerchange = async () => {
                const controller = new AbortController();
                const response = await fetch('endless', { signal: controller.signal });
                const { value } = await response.body.getReader().read();
                controller.abort();
                await waitForCancel('1');

                // The empty chunks are not given to the client: they still pause the service worker
                const empty = await fetch('empty');
                await empty.body.cancel();
                await waitForCancel('2');
                document.title = 'read ' + value.length;
              };
              navigator.serviceWorker.register('sw.js');
            </script>
            """);

        Assert.Equal("read 1024", await WaitForTitleAsync(document));
    }

    // The body of a response is canceled even when the client stops before it reads anything: the service worker waits for the
    // client to read the first chunks, so nothing else stops its stream
    [Theory]
    [InlineData("const x = new XMLHttpRequest(); x.open('GET', 'body'); x.onreadystatechange = () => { if (x.readyState === 2) x.abort(); }; x.send();")]
    [InlineData("const x = new XMLHttpRequest(); x.open('GET', 'late'); x.send(); await state(); x.abort(); await state('release');")]
    [InlineData("const x = new XMLHttpRequest(); x.open('HEAD', 'body'); x.send();")]
    [InlineData("await fetch('body', { method: 'HEAD' });")]
    [InlineData("const c = new AbortController(); fetch('late', { signal: c.signal }).catch(() => { }); await state(); c.abort(); await state('release');")]
    [InlineData("const s = new EventSource('events'); s.onopen = () => s.close();")]
    [InlineData("new EventSource('body');")]
    [InlineData("frame.contentWindow.fetch('/dir/late').catch(() => { }); await state(); frame.remove(); await state('release');")]
    [InlineData("frame.contentWindow.fetch('/dir/late', { keepalive: true }); await state(); frame.remove(); await state('release');")]
    [InlineData("await frame.contentWindow.fetch('/dir/body', { keepalive: true }); frame.remove();")]
    [InlineData("const w = createWorker(`onmessage = async () => { globalThis.response = await fetch('https://example.com/dir/body'); postMessage(''); }`); await message(w); w.terminate();")]
    [InlineData("const w = createWorker(`onmessage = async () => { globalThis.response = await fetch('https://example.com/dir/body'); postMessage(''); close(); }`); await message(w);")]
    public async Task FetchEvent_StreamedBody_IsCanceledWhenTheClientStopsBeforeItsFirstRead(string script)
    {
        AddScript("https://example.com/dir/sw.js", """
            let canceled = 0;
            let release;
            const released = new Promise(resolve => release = resolve);
            self.addEventListener('activate', e => e.waitUntil(clients.claim()));
            self.addEventListener('fetch', e => {
              const name = new URL(e.request.url).pathname.split('/').pop();
              const respond = type => new Response(new ReadableStream({ pull(c) { c.enqueue(new Uint8Array(65536).fill(10)); }, cancel() { canceled++; } }), { headers: { 'Content-Type': type } });
              if (name === 'state') e.respondWith(new Response(String(canceled)));
              else if (name === 'release') { release(); e.respondWith(new Response(String(canceled))); }
              else if (name === 'body') e.respondWith(respond('text/plain'));
              else if (name === 'events') e.respondWith(respond('text/event-stream'));
              else if (name === 'late') e.respondWith(released.then(() => respond('text/plain')));
            });
            """);
        var document = Load($$"""
            <script>
              const state = async (name = 'state') => await (await fetch(name)).text();
              const createWorker = source => new Worker(URL.createObjectURL(new Blob([source], { type: 'text/javascript' })));
              const message = worker => new Promise(resolve => { worker.onmessage = resolve; worker.postMessage(''); });
              navigator.serviceWorker.oncontrollerchange = async () => {
                // The initial document of a frame is controlled by the service worker of its parent
                const frame = document.body.appendChild(document.createElement('iframe'));
                await (async () => { {{script}} })();
                while (await state() !== '1') await new Promise(resolve => setTimeout(resolve, 1));
                document.title = 'canceled';
              };
              navigator.serviceWorker.register('sw.js');
            </script>
            """);

        Assert.Equal("canceled", await WaitForTitleAsync(document));
    }

    // A pull algorithm stopped by a limit of the engine in a microtask never settles its promise: the client gets an error
    [Fact]
    public async Task FetchEvent_StreamedBody_FailsWhenThePullAlgorithmExceedsALimit()
    {
        using var engine = TestScriptEngines.CreateDisposable(new() { MaxStatements = 100_000 });
        AddScript("https://example.com/dir/sw.js", """
            self.addEventListener('activate', e => e.waitUntil(clients.claim()));
            self.addEventListener('fetch', e => {
              const loops = e.request.url.endsWith('/loop');
              if (!loops && !e.request.url.endsWith('/valid')) return;
              let count = 0;
              e.respondWith(new Response(new ReadableStream({
                pull(c) {
                  if (++count === 2 && loops) while (true) { }
                  if (count === 3) c.close(); else c.enqueue(new Uint8Array(1));
                },
              }, { highWaterMark: 0 })));
            });
            """);
        var document = Load(CreateContext(engine: engine), """
            <script>
              navigator.serviceWorker.oncontrollerchange = async () => {
                const results = [];
                for (const url of ['loop', 'valid']) results.push(await fetch(url).then(r => r.text()).then(text => text.length, e => e.name));
                document.title = results.join();
              };
              navigator.serviceWorker.register('sw.js');
            </script>
            """);

        Assert.Equal("TypeError,2", await WaitForTitleAsync(document));
    }

    // A script stopped elsewhere in the worker does not fail the bodies that are still produced. The body fails at once when the
    // script is stopped in the task of the pull algorithm, also when the service worker always has a timer
    [Fact]
    public async Task FetchEvent_StreamedBody_FailsOnlyWhenItsOwnScriptIsStopped()
    {
        using var engine = TestScriptEngines.CreateDisposable(new() { MaxStatements = 100_000 });
        AddStreamedBodiesScript();
        var document = Load(CreateContext(engine: engine), """
            <script>
              navigator.serviceWorker.oncontrollerchange = async () => {
                const read = url => fetch(url).then(r => r.text()).then(text => text.length, e => e.name);
                const results = await Promise.all([read('slow'), read('unrelated')]);

                // The page gives the chunks of the stream: nothing runs in the service worker between its messages
                const worker = navigator.serviceWorker.controller;
                for (const url of ['fed', 'fedafterstop']) {
                  const reader = (await fetch(url)).body.getReader();
                  worker.postMessage(3);
                  let length = (await reader.read()).value.length;
                  await read('unrelated');
                  for (let i = 0; i < 5; i++) await read('unrelated-' + i);
                  worker.postMessage(4);
                  length += (await reader.read()).value.length;
                  worker.postMessage(0);
                  results.push(length, (await reader.read()).done);
                }

                // The pull algorithm waits for a message of the page while another script is stopped
                const answered = read('answered');
                await read('unrelated');
                worker.postMessage('answer');
                results.push(await answered, await read('stoppedafterchunk'), await read('microtask'));
                document.title = results.join();
              };
              navigator.serviceWorker.register('sw.js');
            </script>
            """);

        Assert.Equal("5,1,7,true,7,true,2,2,TypeError", await WaitForTitleAsync(document));
    }

    // The script that produces the next chunk can be stopped in another task: the body fails when no chunk follows it for 30 seconds,
    // also when the service worker always has a timer
    [Theory]
    [InlineData("timer")]
    [InlineData("message")]
    [InlineData("start")]
    [InlineData("startchunk")]
    public async Task FetchEvent_StreamedBody_FailsWhenNoChunkFollowsAStoppedScript(string name)
    {
        using var engine = TestScriptEngines.CreateDisposable(new() { MaxStatements = 100_000 });
        AddStreamedBodiesScript();
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));
        var context = _contexts.Create(new BrowsingContextOptions { ScriptEngine = engine, DocumentLoader = _loader, TimeProvider = clock });
        var document = Load(context, $$"""
            <script>
              navigator.serviceWorker.oncontrollerchange = async () => {
                await fetch('interval').then(r => r.text());
                document.title = await fetch('{{name}}').then(r => r.text()).then(text => text.length, e => e.name);
              };
              navigator.serviceWorker.register('sw.js');
            </script>
            """);

        // (the event loop waits for the timers of the service worker)
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var advanceTask = Task.Run(async () =>
        {
            while (!cancellation.IsCancellationRequested)
            {
                clock.Advance(TimeSpan.FromMilliseconds(500));
                await Task.Delay(1);
            }
        });

        var title = await WaitForTitleAsync(document, context.EventLoop);
        await cancellation.CancelAsync();
        await advanceTask;
        Assert.Equal("TypeError", title);
    }

    private void AddStreamedBodiesScript()
    {
        AddScript("https://example.com/dir/sw.js", """
            self.addEventListener('activate', e => e.waitUntil(clients.claim()));
            self.addEventListener('fetch', e => {
              const name = new URL(e.request.url).pathname.split('/').pop();
              const loop = () => { while (true) { } };
              let count = 0;
              const respond = pull => e.respondWith(new Response(new ReadableStream({
                pull(c) {
                  if (++count === 1) c.enqueue(new Uint8Array(1)); else return pull(c);
                },
              }, { highWaterMark: 0 })));
              if (name === 'timer') respond(() => new Promise(() => setTimeout(loop, 0)));
              if (name === 'message') respond(() => new Promise(() => {
                const channel = new MessageChannel();
                channel.port1.onmessage = loop;
                channel.port2.postMessage(0);
              }));
              if (name === 'slow') respond(async c => {
                await new Promise(resolve => setTimeout(resolve, 20));
                if (count === 6) c.close(); else c.enqueue(new Uint8Array(1));
              });
              if (name === 'answered') respond(c => {
                if (count === 3) { c.close(); return; }
                return new Promise(resolve => { self.answer = () => { c.enqueue(new Uint8Array(1)); resolve(); }; });
              });
              if (name === 'stoppedafterchunk') respond(async c => {
                await new Promise(resolve => setTimeout(resolve, 5));
                if (count === 3) { c.close(); return; }
                c.enqueue(new Uint8Array(1));
                Promise.resolve().then(loop);
              });
              if (name === 'interval') {
                setInterval(() => { }, 1000);
                e.respondWith(new Response('x'));
              }
              if (name === 'unrelated') {
                Promise.resolve().then(loop);
                e.respondWith(new Response('x'));
              }
              if (name === 'start') e.respondWith(new Response(new ReadableStream({ start() { Promise.resolve().then(loop); } })));
              if (name === 'startchunk') e.respondWith(new Response(new ReadableStream({ start(c) { c.enqueue(new Uint8Array(1)); setTimeout(() => { loop(); c.close(); }, 20); } })));
              if (name === 'fedafterstop') Promise.resolve().then(loop);
              if (name.startsWith('fed')) e.respondWith(new Response(new ReadableStream({ start(c) { self.feed = c; } })));
              if (name === 'microtask') {
                setInterval(() => { }, 50);
                respond(() => Promise.resolve().then(loop));
              }
            });
            self.onmessage = e => {
              if (e.data === 'answer') answer();
              else if (e.data) feed.enqueue(new Uint8Array(e.data));
              else feed.close();
            };
            """);
    }

    [Fact]
    public async Task FetchEvent_StreamedBody_ManyQueuedChunksAndErrors()
    {
        AddScript("https://example.com/dir/sw.js", """
            self.addEventListener('activate', e => e.waitUntil(clients.claim()));
            self.addEventListener('fetch', e => {
              const url = new URL(e.request.url);
              if (url.pathname.endsWith('/chunks')) {
                e.respondWith(new Response(new ReadableStream({ start(c) { for (let i = 0; i < 2000; i++) c.enqueue(new Uint8Array([49])); c.close(); } })));
              } else if (url.pathname.endsWith('/error')) {
                e.respondWith(new Response(new ReadableStream({ start(c) { for (let i = 0; i < 2000; i++) c.enqueue(new Uint8Array([49])); }, pull() { throw new Error('pull'); } })));
              } else if (url.pathname.endsWith('/invalid')) {
                e.respondWith(new Response(new ReadableStream({ start(c) { c.enqueue('a'); } })));
              }
            });
            """);
        var document = Load("""
            <script>
              navigator.serviceWorker.oncontrollerchange = async () => {
                const results = [];
                for (const url of ['chunks', 'error', 'invalid']) results.push(await fetch(url).then(r => r.text()).then(text => text.length, e => e.name));
                document.title = results.join();
              };
              navigator.serviceWorker.register('sw.js');
            </script>
            """);

        Assert.Equal("2000,TypeError,TypeError", await WaitForTitleAsync(document));
    }

    [Fact]
    public async Task Claim_ControlsTheExistingClients()
    {
        AddScript("https://example.com/dir/sw.js", "self.addEventListener('activate', e => e.waitUntil(clients.claim()));");
        var document = Load("""
            <script>
              navigator.serviceWorker.oncontrollerchange = () => document.title = 'controlled by ' + navigator.serviceWorker.controller.scriptURL;
              navigator.serviceWorker.register('sw.js');
            </script>
            """);

        Assert.Equal("controlled by https://example.com/dir/sw.js", await WaitForTitleAsync(document));
    }

    [Fact]
    public async Task Claim_TheControllerIsExposedAfterTheActiveWorkerOfTheRegistration()
    {
        // The scripts run while the worker claims the page from its own thread: they must not get the controller before the
        // tasks that set registration.active and fire controllerchange
        AddScript("https://example.com/dir/sw.js", """
            self.addEventListener('install', () => self.skipWaiting());
            self.addEventListener('activate', e => e.waitUntil(clients.claim()));
            """);
        var document = Load("""
            <script>
              let changed = false;
              navigator.serviceWorker.oncontrollerchange = () => { changed = true; };
              navigator.serviceWorker.register('sw.js').then(registration => {
                const poll = () => {
                  const end = performance.now() + 100;
                  while (navigator.serviceWorker.controller === null && performance.now() < end) { }
                  if (navigator.serviceWorker.controller === null) setTimeout(poll);
                  else document.title = changed + ' ' + (registration.active === navigator.serviceWorker.controller);
                };
                poll();
              });
            </script>
            """);

        Assert.Equal("true true", await WaitForTitleAsync(document));
    }

    [Fact]
    public async Task ClientsMatchAll_AndPostMessage()
    {
        AddScript("https://example.com/dir/sw.js", """
            self.addEventListener('message', async e => {
              const all = await clients.matchAll({ includeUncontrolled: true });
              for (const client of all) client.postMessage(all.length + ' ' + client.type + ' ' + client.frameType + ' ' + client.url + ' ' + (e.source.id === client.id));
            });
            """);
        var document = Load("""
            <script>
              navigator.serviceWorker.onmessage = e => document.title = e.data;
              navigator.serviceWorker.register('sw.js').then(() => navigator.serviceWorker.ready).then(r => r.active.postMessage('hello'));
            </script>
            """);

        Assert.Equal("1 window top-level https://example.com/dir/page.html true", await WaitForTitleAsync(document));
    }

    [Fact]
    public async Task OpenWindow_LocalFile_IsRejected()
    {
        AddScript("https://example.com/dir/sw.js", """
            self.addEventListener('message', e => {
              const open = url => clients.openWindow(url).then(client => 'opened ' + client?.url, error => error.name);
              e.waitUntil((async () => e.source.postMessage([await open('file:///secret.html'), await open('FILE:///C:/secret.html'), await open('opened.html')].join()))());
            });
            """);
        _loader.Resources["file:///secret.html"] = _loader.Resources["file:///C:/secret.html"] = new DocumentResource("<title>secret</title>") { Headers = [new("Content-Type", "text/html")] };
        AddPage("https://example.com/dir/opened.html", "");
        var context = CreateContext();
        var document = Load(context, """
            <button>Open</button>
            <script>
              navigator.serviceWorker.onmessage = e => document.title = e.data;
              navigator.serviceWorker.register('sw.js');
              navigator.serviceWorker.ready.then(registration => {
                document.querySelector('button').onclick = () => registration.active.postMessage('');
                document.title = 'ready';
              });
            </script>
            """);
        Assert.Equal("ready", await WaitForTitleAsync(document));

        // The windows are opened with the activation of the click of the user
        document.Title = "";
        Window.NotifyActivation(document);
        ((HtmlElement)document.QuerySelector("button")!).Click();
        Assert.Equal("TypeError,TypeError,opened https://example.com/dir/opened.html", await WaitForTitleAsync(document));
        lock (_loader.Requests)
        {
            Assert.DoesNotContain(_loader.Requests, request => request.Url.StartsWith("file:", StringComparison.OrdinalIgnoreCase));
        }

        // The application can navigate to a local file
        context.Navigate("file:///secret.html");
        await _contexts.WaitUntilAsync(() => context.Document.Title == "secret", () => context.Document.Url);
    }

    [Fact]
    public async Task PersistentNotification_ActionFiresTheNotificationClickEvent()
    {
        AddScript("https://example.com/dir/sw.js", """
            self.addEventListener('notificationclick', async e => {
              const all = await clients.matchAll({ includeUncontrolled: true });
              for (const client of all) client.postMessage([e.type, e.action, e.notification.title, e.notification.actions.map(a => a.action).join('+')].join());
            });
            """);

        #region WebPlatform_PersistentNotifications
        var permissions = new PermissionStore();
        permissions.SetState("notifications", PermissionState.Granted);
        var shown = new List<Notification>();
        var options = new BrowsingContextOptions
        {
            Permissions = permissions,

            // A persistent notification (registration.showNotification()) has actions: clicking the notification or one
            // of its actions fires the notificationclick event in the service worker, dismissing it the notificationclose event
            ShowNotification = (callbackContext, notification) =>
            {
                lock (shown)
                {
                    shown.Add(notification);
                }
            },
        };
        #endregion

        var context = _contexts.Create(new BrowsingContextOptions
        {
            ScriptEngine = _engine,
            DocumentLoader = _loader,
            Permissions = options.Permissions,
            ShowNotification = options.ShowNotification,
        });
        var document = Load(context, """
            <script>
              navigator.serviceWorker.onmessage = e => document.title = e.data;
              navigator.serviceWorker.register('sw.js')
                .then(() => navigator.serviceWorker.ready)
                .then(r => r.showNotification('title', { tag: 't', actions: [{ action: 'a', title: 'A' }, { action: 'b', title: 'B' }, { action: 'c', title: 'C' }] }).then(() => r.getNotifications({ tag: 't' })))
                .then(n => document.title = n.length + ' ' + n[0].actions.length + ' ' + Notification.maxActions, e => document.title = e.name);
            </script>
            """);

        Assert.Equal("1 2 2", await WaitForTitleAsync(document));
        var notification = Assert.Single(shown);
        Assert.True(notification.IsPersistent);
        Assert.True(notification.IsShown);
        Assert.Equal(["a", "b"], notification.Actions.Select(action => action.Action));

        document.Title = "";
        notification.Click("b");
        Assert.Equal("notificationclick,b,title,a+b", await WaitForTitleAsync(document));
        Assert.Throws<ArgumentException>("action", () => notification.Click("c"));
    }

    [Fact]
    public async Task PersistentNotification_IsClosedWhenTheRegistrationIsUnregistered()
    {
        AddScript("https://example.com/dir/sw.js", "");
        var permissions = new PermissionStore();
        permissions.SetState("notifications", PermissionState.Granted);
        var closed = 0;
        var context = _contexts.Create(new BrowsingContextOptions
        {
            ScriptEngine = _engine,
            DocumentLoader = _loader,
            Permissions = permissions,
            CloseNotification = (_, _) => Interlocked.Increment(ref closed),
        });
        var document = Load(context, """
            <script>
              navigator.serviceWorker.register('sw.js')
                .then(() => navigator.serviceWorker.ready)
                .then(async r => {
                  await r.showNotification('first');
                  await r.showNotification('second');
                  const before = (await r.getNotifications()).length;
                  await r.unregister();
                  document.title = before + ' ' + (await r.getNotifications()).length;
                }, e => document.title = e.name);
            </script>
            """);

        Assert.Equal("2 0", await WaitForTitleAsync(document));
        Assert.Equal(2, Volatile.Read(ref closed));
    }

    [Fact]
    public async Task CookieChangeSubscriptions_FireTheCookieChangeEvent()
    {
        AddScript("https://example.com/dir/sw.js", """
            self.addEventListener('cookiechange', async e => {
              const all = await clients.matchAll({ includeUncontrolled: true });
              const cookies = await cookieStore.getAll();
              for (const client of all) client.postMessage(JSON.stringify({ changed: e.changed.map(c => c.name + '=' + c.value), deleted: e.deleted.map(c => c.name), all: cookies.map(c => c.name) }));
            });
            """);
        var context = _contexts.Create(new BrowsingContextOptions
        {
            ScriptEngine = _engine,
            DocumentLoader = _loader,
            CookieJar = new CookieJar(),
        });
        var document = Load(context, """
            <script>
              navigator.serviceWorker.onmessage = e => document.title = e.data;
              navigator.serviceWorker.register('sw.js')
                .then(() => navigator.serviceWorker.ready)
                .then(async r => {
                  await r.cookies.subscribe([{ name: 'a' }, { name: 'a' }, { url: 'https://example.com/dir/sub/' }]);
                  const subscriptions = await r.cookies.getSubscriptions();
                  if (subscriptions.length !== 2 || subscriptions[0].url !== 'https://example.com/dir/' || 'name' in subscriptions[1]) throw new Error('unexpected subscriptions');
                  await r.cookies.unsubscribe([{ url: 'https://example.com/dir/sub/' }]);
                  await r.cookies.subscribe([{ url: '/outside/' }]).catch(e => window.error = e.name);
                  await cookieStore.set('b', '1');
                  await cookieStore.set('a', '2');
                }, e => document.title = e.name);
            </script>
            """);

        Assert.Equal("""{"changed":["a=2"],"deleted":[],"all":["b","a"]}""", await WaitForTitleAsync(document));
        Assert.Equal("TypeError", TestScriptEngines.Evaluate(_engine, document.DefaultView!, "window.error"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void CookieChangeSubscriptions_OfAThirdPartyRegistrationDoNotObserveBlockedCookies(bool blockThirdPartyCookies)
    {
        var cookieJar = new CookieJar { BlockThirdPartyCookies = blockThirdPartyCookies };
        var recorder = new CookieChangeRecorder();
        cookieJar.AddListener(recorder);
        Assert.True(cookieJar.SetCookie("https://example.com/dir/page.html", "a=1; SameSite=None; Secure; Path=/dir"));
        var change = Assert.Single(recorder.Changes);
        var subscription = new CookieChangeSubscription(Name: null, "https://example.com/dir/");

        // A registration of example.com in a page of example.com, then in a frame of example.com in a page of top.example
        var firstParty = new StorageKey("https://example.com", PartitionNonce: null);
        var thirdParty = new StorageKey("https://example.com", PartitionNonce: null, TopLevelSite: "https://top.example");
        Assert.True(ServiceWorkerCookieChangeListener.IsObserved(cookieJar, firstParty, change.Cookie, subscription));
        Assert.Equal(!blockThirdPartyCookies, ServiceWorkerCookieChangeListener.IsObserved(cookieJar, thirdParty, change.Cookie, subscription));
    }

    private sealed class CookieChangeRecorder : ICookieChangeListener
    {
        public List<CookieChange> Changes { get; } = [];

        public void OnCookiesChanged(CookieJar cookieJar, IReadOnlyList<CookieChange> changes) => Changes.AddRange(changes);
    }

    [Fact]
    public async Task Registrations_ArePersistedInTheBackend()
    {
        AddScript("https://example.com/dir/sw.js", """
            self.addEventListener('fetch', e => {
              if (e.request.url.endsWith('controlled.html'))
                e.respondWith(new Response('<p>from sw</p>', { headers: { 'Content-Type': 'text/html' } }));
            });
            """);
        AddPage("https://example.com/dir/controlled.html", "<p>network</p>");
        var path = Path.Combine(Path.GetTempPath(), "service-workers-" + Guid.NewGuid().ToString("N") + ".db");
        try
        {
            using (var backend = new Storage.SqliteServiceWorkerBackend(path))
            {
                var document = Load("<script>navigator.serviceWorker.register('sw.js').then(() => navigator.serviceWorker.ready).then(() => document.title = 'ready');</script>", backend);
                Assert.Equal("ready", await WaitForTitleAsync(document));
            }

            // A new browsing context (e.g. a new process) reads the registration and runs the stored script
            _loader.Resources.Remove("https://example.com/dir/sw.js");
            using (var backend = new Storage.SqliteServiceWorkerBackend(path))
            {
                var context = CreateContext(backend);
                var document = context.Navigate("https://example.com/dir/page2.html", _ => "<iframe src='controlled.html' onload='document.title = frames[0].document.body.textContent'></iframe>");
                Assert.Equal("from sw", await WaitForTitleAsync(document));
            }
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            File.Delete(path);
        }
    }

    [Fact]
    public async Task AddRoutes_RulesArePersistedInTheBackend()
    {
        AddScript("https://example.com/dir/sw.js", """
            self.addEventListener('install', e => e.addRoutes([
              { condition: { urlPattern: new URLPattern({ pathname: '/**/DIRECT.TXT' }, { ignoreCase: true }) }, source: 'network' },
              { condition: { or: [{ urlPattern: '/**/*.css' }, { urlPattern: { pathname: '/**', search: 'net' } }] }, source: 'network' },
              { condition: { requestMethod: 'post', not: undefined }, source: { cacheName: 'missing' } },
              { condition: { not: { urlPattern: '/**/*.txt' } }, source: 'network' },
            ]));
            self.addEventListener('fetch', e => e.respondWith(new Response('sw')));
            """);
        AddPage("https://example.com/dir/controlled.html", """
            <script>
              const text = (url, init) => fetch(url, init).then(r => r.text());
              Promise.all([text('direct.txt'), text('style.css'), text('other.txt?net'), text('other.txt', { method: 'POST' }), text('other.txt')]).then(texts => {
                const entry = performance.getEntriesByName(new URL('direct.txt', location).href)[0];
                parent.document.title = texts.join(',') + '|' + entry.workerMatchedRouterSource;
              });
            </script>
            """);
        _loader.Resources["https://example.com/dir/direct.txt"] = new DocumentResource("direct");
        _loader.Resources["https://example.com/dir/style.css"] = new DocumentResource("style");
        _loader.Resources["https://example.com/dir/other.txt?net"] = new DocumentResource("net");
        _loader.Resources["https://example.com/dir/other.txt"] = new DocumentResource("other");
        const string Expected = "direct,style,net,other,sw|network";
        var path = Path.Combine(Path.GetTempPath(), "service-workers-" + Guid.NewGuid().ToString("N") + ".db");
        try
        {
            using (var backend = new Storage.SqliteServiceWorkerBackend(path))
            {
                Assert.Equal(Expected, await WaitForTitleAsync(Load(RegisterAndOpenControlledFrame, backend)));
            }

            // A new browsing context reads the registration: the install event is not dispatched again, the rules come from the backend
            using (var backend = new Storage.SqliteServiceWorkerBackend(path))
            {
                var context = CreateContext(backend);
                var document = context.Navigate("https://example.com/dir/page2.html", _ => "<iframe src='controlled.html'></iframe>");
                Assert.Equal(Expected, await WaitForTitleAsync(document));
            }
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            File.Delete(path);
        }
    }

    [Fact]
    public async Task Registrations_AreSavedInTheOrderOfTheirChanges()
    {
        // The install event ends while its job saves the installed worker: the activation that runs in parallel saves the
        // registration too, and the backend must keep the last state (the activated worker)
        AddScript("https://example.com/dir/sw.js", """
            self.addEventListener('install', e => e.addRoutes({ condition: { not: { urlPattern: '/**/*.txt' } }, source: 'network' }));
            self.addEventListener('fetch', e => e.respondWith(new Response('sw')));
            """);
        AddPage("https://example.com/dir/controlled.html", """
            <script>
              fetch('other.txt').then(r => r.text()).then(text => parent.document.title = text + ' ' + (navigator.serviceWorker.controller !== null));
            </script>
            """);
        _loader.Resources["https://example.com/dir/other.txt"] = new DocumentResource("other");
        using var backend = new ConcurrentSavesBackend();
        Assert.Equal("sw true", await WaitForTitleAsync(Load(RegisterAndOpenControlledFrame, backend)));

        var stored = Assert.Single(backend.GetRegistrations("https://example.com"));
        Assert.Null(stored.Waiting);
        Assert.Equal("activated", stored.Active?.State);

        // A new browsing context group reads the registration from the backend
        var document = CreateContext(backend).Navigate("https://example.com/dir/page2.html", _ => "<iframe src='controlled.html'></iframe>");
        Assert.Equal("sw true", await WaitForTitleAsync(document));
    }

    /// <summary>
    /// A backend whose first save of a registration without an active worker waits until the activated worker is saved (or
    /// 1 second when the saves are ordered): without ordering, the first save is the last one stored.
    /// </summary>
    private sealed class ConcurrentSavesBackend : ServiceWorkerBackend, IDisposable
    {
        private readonly InMemoryServiceWorkerBackend _inner = new();
        private readonly ManualResetEventSlim _activatedSaved = new();
        private int _heldSaves;

        public void Dispose() => _activatedSaved.Dispose();

        public override IReadOnlyList<StoredServiceWorkerRegistration> GetRegistrations(string origin) => _inner.GetRegistrations(origin);

        public override void SaveRegistration(string origin, StoredServiceWorkerRegistration registration)
        {
            if (registration.Active is null && Interlocked.Increment(ref _heldSaves) == 1)
            {
                _activatedSaved.Wait(TimeSpan.FromSeconds(1));
            }

            _inner.SaveRegistration(origin, registration);
            if (registration.Active?.State == "activated")
            {
                _activatedSaved.Set();
            }
        }

        public override bool DeleteRegistration(string origin, string scopeUrl) => _inner.DeleteRegistration(origin, scopeUrl);
    }

    [Fact]
    public async Task UnregisterThenRegister_HasAnInstallingWorker()
    {
        AddScript("https://example.com/dir/resources/worker.js", "self.onfetch = e => {};");
        var document = Load("""
            <script>
              const scope = './resources/iframe.html';
              navigator.serviceWorker.getRegistration(scope)
                .then(r => r ? r.unregister() : undefined)
                .then(() => navigator.serviceWorker.register('./resources/worker.js', { scope }))
                .then(r => document.title = String(r.installing) + ' ' + (r.installing && r.installing.state), e => document.title = 'error ' + e);
            </script>
            """);

        Assert.Equal("[object ServiceWorker] installing", await WaitForTitleAsync(document));
    }

    private const string WaitForState = "const state = (worker, value) => worker.state === value ? Promise.resolve() : new Promise(resolve => worker.addEventListener('statechange', () => worker.state === value && resolve()));";

    [Fact]
    public async Task DynamicImport_IsRejectedInAServiceWorker()
    {
        AddScript("https://example.com/dir/module.js", "export default 1;");
        AddScript("https://example.com/dir/sw.js", "self.addEventListener('message', e => import('./module.js').then(() => e.source.postMessage('imported'), error => e.source.postMessage(error.name)));");
        var document = Load("""
            <script>
              navigator.serviceWorker.onmessage = e => document.title = e.data;
              navigator.serviceWorker.register('sw.js').then(() => navigator.serviceWorker.ready).then(registration => registration.active.postMessage('ping'));
            </script>
            """);

        Assert.Equal("TypeError", await WaitForTitleAsync(document));
    }

    [Fact]
    public async Task ModuleServiceWorker_StaticImportsAreStoredAndFetchedWithoutCredentials()
    {
        AddScript("https://example.com/dir/sw.js", """
            import { value } from './dependency.js';
            self.addEventListener('message', e => e.source.postMessage(value));
            """);
        AddScript("https://example.com/dir/dependency.js", "export const value = 'dependency';");
        var document = Load("""
            <script>
              navigator.serviceWorker.onmessage = e => document.title = e.data;
              navigator.serviceWorker.register('sw.js', { type: 'module' }).then(() => navigator.serviceWorker.ready).then(registration => registration.active.postMessage('ping'));
            </script>
            """);

        Assert.Equal("dependency", await WaitForTitleAsync(document));
        DocumentRequest[] requests;
        lock (_loader.Requests)
        {
            requests = [.. _loader.Requests.Where(request => request.Url.EndsWith(".js", StringComparison.Ordinal))];
        }

        // The module graph is fetched with the credentials mode "omit"; the import is a CORS request whose destination is the worker
        var main = Assert.Single(requests, request => request.Url == "https://example.com/dir/sw.js");
        var import = Assert.Single(requests, request => request.Url == "https://example.com/dir/dependency.js");
        Assert.False(main.IncludeCredentials);
        Assert.False(import.IncludeCredentials);
        Assert.Equal(RequestDestination.ServiceWorker, import.Destination);
        Assert.Equal(RequestMode.Cors, import.Mode);
    }

    [Fact]
    public async Task ModuleServiceWorker_UpdateChecksTheStaticImports()
    {
        AddScript("https://example.com/dir/sw.js", "import './dependency.js';");
        AddScript("https://example.com/dir/dependency.js", "// 1");
        var document = Load("""
            <script>
              navigator.serviceWorker.register('sw.js', { type: 'module' }).then(() => navigator.serviceWorker.ready).then(registration => {
                registration.addEventListener('updatefound', () => document.title = 'updatefound ' + registration.installing.scriptURL);
                document.title = 'ready';
                document.onclick = () => registration.update().then(() => { if (registration.installing === null && document.title === '') document.title = 'no update'; });
              });
            </script>
            """);

        Assert.Equal("ready", await WaitForTitleAsync(document));

        // The scripts did not change
        document.Title = "";
        document.DispatchEvent(new MouseEvent("click"));
        Assert.Equal("no update", await WaitForTitleAsync(document));

        AddScript("https://example.com/dir/dependency.js", "// 2");
        document.Title = "";
        document.DispatchEvent(new MouseEvent("click"));
        Assert.Equal("updatefound https://example.com/dir/sw.js", await WaitForTitleAsync(document));
    }

    [Fact]
    public async Task ModuleServiceWorker_EvaluationErrorsRejectTheRegistration()
    {
        AddScript("https://example.com/dir/throw.js", "throw new Error('boom');");
        AddScript("https://example.com/dir/await.js", "await Promise.resolve(1);");
        AddScript("https://example.com/dir/exported.js", "export const value = 1;");
        AddScript("https://example.com/dir/link.js", "import missing from './exported.js';");
        AddScript("https://example.com/dir/valid.js", "try { throw new Error('caught'); } catch { }");
        var document = Load("""
            <script>
              Promise.allSettled(['throw.js', 'await.js', 'link.js', 'valid.js'].map(script => navigator.serviceWorker.register(script, { type: 'module', scope: script + '-scope' })))
                .then(results => document.title = results.map(result => result.status === 'fulfilled' ? 'registered' : result.reason.name).join());
            </script>
            """);

        Assert.Equal("TypeError,TypeError,TypeError,registered", await WaitForTitleAsync(document));
    }

    [Fact]
    public async Task Register_RejectsARedirectedScript()
    {
        AddScript("https://example.com/dir/sw.js", "");
        _loader.Resources["https://example.com/dir/redirect.js"] = new DocumentResource("") { StatusCode = 302, Headers = [new("Location", "https://example.com/dir/sw.js")] };
        var document = Load("""
            <script>
              navigator.serviceWorker.register('redirect.js').then(() => document.title = 'resolved', e => document.title = e.name);
            </script>
            """);

        Assert.Equal("SecurityError", await WaitForTitleAsync(document));
    }

    [Fact]
    public async Task Register_RejectsAScriptBlockedByTheContentSecurityPolicy()
    {
        AddScript("https://example.com/dir/sw.js", "");
        var document = Load("""
            <meta http-equiv="Content-Security-Policy" content="worker-src 'none'">
            <script>
              navigator.serviceWorker.register('sw.js').then(() => document.title = 'resolved', e => document.title = e.name);
            </script>
            """);

        Assert.Equal("SecurityError", await WaitForTitleAsync(document));
    }

    [Fact]
    public async Task SkipWaiting_PromiseIsResolvedAfterTheActivateEventAndBeforeTheActivatedState()
    {
        AddScript("https://example.com/dir/sw1.js", "");
        AddScript("https://example.com/dir/sw2.js", """
            let sawActivate = false;
            self.addEventListener('activate', () => sawActivate = true);
            self.addEventListener('message', e => e.waitUntil(self.skipWaiting().then(() => e.source.postMessage(sawActivate + ' ' + self.registration.active.state))));
            """);
        AddPage("https://example.com/dir/scope/controlled.html", "<p>network</p>");
        var document = Load($$"""
            <script>
              {{WaitForState}}
              (async () => {
                const first = await navigator.serviceWorker.register('sw1.js', { scope: 'scope/' });
                await state(first.installing, 'activated');
                const frame = document.createElement('iframe');
                frame.src = 'scope/controlled.html';
                await new Promise(resolve => { frame.onload = resolve; document.body.appendChild(frame); });
                const controller = [];
                frame.contentWindow.navigator.serviceWorker.oncontrollerchange = e => controller.push(e.target.controller.state);
                const second = await navigator.serviceWorker.register('sw2.js', { scope: 'scope/' });
                const worker = second.installing;
                await state(worker, 'installed');
                navigator.serviceWorker.onmessage = e => document.title = e.data + ' ' + controller;
                worker.postMessage('skip');
              })().catch(e => document.title = 'error: ' + e);
            </script>
            """);

        // The new controller is still activating when the controllerchange event is fired
        Assert.Equal("true activating activating", await WaitForTitleAsync(document));
    }

    [Fact]
    public async Task Unregister_ClearsTheRegistrationOnceTheWorkerHasNoPendingEvents()
    {
        AddScript("https://example.com/dir/sw.js", """
            let resolve;
            const pending = new Promise(r => resolve = r);
            self.onmessage = e => {
              if (e.data === 'wait')
                e.waitUntil(pending);
              else
                resolve();
            };
            """);
        var document = Load($$"""
            <script>
              {{WaitForState}}
              (async () => {
                const registration = await navigator.serviceWorker.register('sw.js', { scope: 'scope/' });
                const worker = registration.installing;
                await state(worker, 'activated');
                worker.postMessage('wait');
                await registration.unregister();
                const states = [worker.state, registration.active === worker];
                worker.onstatechange = () => document.title = [...states, worker.state, registration.installing, registration.waiting, registration.active].join();
                worker.postMessage('go');
              })().catch(e => document.title = 'error: ' + e);
            </script>
            """);

        // The registration is cleared when the pending event ends: its workers are removed before the statechange event
        Assert.Equal("activated,true,redundant,,,", await WaitForTitleAsync(document));
    }

    [Fact]
    public async Task ClearSiteData_ClearsTheRegistrationsAtOnce()
    {
        AddScript("https://example.com/dir/sw.js", "self.onactivate = e => {};");
        AddPage("https://example.com/dir/scope/page.html", "<p>controlled");
        _loader.Resources["https://example.com/dir/clear"] = new DocumentResource("") { Headers = [new("Clear-Site-Data", "\"storage\"")] };
        var document = Load($$"""
            <script>
              {{WaitForState}}
              (async () => {
                const registration = await navigator.serviceWorker.register('sw.js', { scope: 'scope/' });
                const worker = registration.installing;
                await state(worker, 'activated');
                const frame = document.createElement('iframe');
                frame.src = 'scope/page.html';
                document.body.append(frame);
                await new Promise(resolve => frame.onload = resolve);
                const container = frame.contentWindow.navigator.serviceWorker;
                const controlled = container.controller !== null;
                await registration.unregister();
                const changed = new Promise(resolve => container.oncontrollerchange = resolve);
                await fetch('clear');
                await changed;
                await state(worker, 'redundant');
                const registrations = await navigator.serviceWorker.getRegistrations();
                document.title = [controlled, container.controller, worker.state, registrations.length].join();
              })().catch(e => document.title = 'error: ' + e);
            </script>
            """);

        // The registration that unregister() kept for its controlled frame is cleared too: the frame loses its controller
        Assert.Equal("true,,redundant,0", await WaitForTitleAsync(document));
    }

    private const string RespondToControlledPage = """
        self.addEventListener('fetch', e => {
          if (e.request.url.endsWith('controlled.html'))
            e.respondWith(new Response('<title>from sw</title>', { headers: { 'Content-Type': 'text/html' } }));
        });
        """;

    /// <summary>Appends an iframe to a document of a browsing context, and returns the title of its document once it is loaded.</summary>
    private async Task<string> LoadFrameAsync(BrowsingContext context, string url)
    {
        var document = context.Document;
        var frame = (HtmlIFrameElement)document.CreateElement("iframe");
        frame.SetAttribute("src", url);
        document.Body!.AppendChild(frame);
        return await WaitForTitleAsync(() => frame.ContentDocument!, context.EventLoop);
    }

    [Fact]
    public async Task Unregister_RemovesTheRegistrationFromTheGroupsThatShareTheBackend()
    {
        AddScript("https://example.com/dir/sw.js", RespondToControlledPage);
        AddPage("https://example.com/dir/controlled.html", "<title>network</title>");
        var backend = new InMemoryServiceWorkerBackend();
        Assert.Equal("ready", await WaitForTitleAsync(Load("<script>navigator.serviceWorker.register('sw.js').then(() => navigator.serviceWorker.ready).then(() => document.title = 'ready');</script>", backend)));

        // Another browsing context group that shares the backend loads the registration
        var other = CreateContext(backend);
        other.Navigate("https://example.com/dir/page2.html", _ => "<title>page2</title>");
        Assert.Equal("page2", await WaitForTitleAsync(other.Document));
        Assert.Equal("from sw", await LoadFrameAsync(other, "controlled.html"));

        var document = CreateContext(backend).Navigate("https://example.com/dir/page3.html", _ => "<script>navigator.serviceWorker.getRegistration().then(r => r.unregister()).then(result => document.title = String(result));</script>");
        Assert.Equal("true", await WaitForTitleAsync(document));

        // The registration map is shared by the groups: the other group does not use the registration anymore, and does not
        // save it again
        Assert.Equal("network", await LoadFrameAsync(other, "controlled.html"));
        Assert.Empty(backend.GetRegistrations("https://example.com"));
    }

    [Fact]
    public async Task Register_FailedFirstRegistration_KeepsTheRegistrationOfAnotherGroup()
    {
        AddScript("https://example.com/dir/sw.js", RespondToControlledPage);
        AddScript("https://example.com/dir/broken.js", "throw new Error('boom');");
        AddPage("https://example.com/dir/controlled.html", "<title>network</title>");
        var backend = new InMemoryServiceWorkerBackend();

        // This group loads the registrations of the origin before the other group registers the scope (its pages are outside of
        // the scope, so that they are not controlled)
        var context = CreateContext(backend);
        context.Navigate("https://example.com/page1.html", _ => "<script>navigator.serviceWorker.getRegistrations().then(r => document.title = String(r.length));</script>");
        Assert.Equal("0", await WaitForTitleAsync(context.Document));

        var other = CreateContext(backend);
        Assert.Equal("ready", await WaitForTitleAsync(Load(other, "<script>navigator.serviceWorker.register('sw.js').then(() => navigator.serviceWorker.ready).then(() => document.title = 'ready');</script>")));

        // The first registration of the scope in this group fails (its script throws): it is removed from this group only
        var document = context.Navigate("https://example.com/page2.html", _ => "<script>navigator.serviceWorker.register('dir/broken.js').then(() => document.title = 'registered', e => document.title = e.name);</script>");
        Assert.Equal("TypeError", await WaitForTitleAsync(document, context.EventLoop));

        Assert.Equal("from sw", await LoadFrameAsync(other, "controlled.html"));
        Assert.Single(backend.GetRegistrations("https://example.com"));
    }

    [Fact]
    public async Task ClearSiteData_ClearsTheRegistrationsOfTheGroupsThatShareTheBackend()
    {
        AddScript("https://example.com/dir/sw.js", RespondToControlledPage);
        AddPage("https://example.com/dir/controlled.html", "<title>network</title>");
        _loader.Resources["https://example.com/dir/clear"] = new DocumentResource("") { Headers = [new("Clear-Site-Data", "\"storage\"")] };
        var backend = new InMemoryServiceWorkerBackend();
        Assert.Equal("ready", await WaitForTitleAsync(Load("<script>navigator.serviceWorker.register('sw.js').then(() => navigator.serviceWorker.ready).then(() => document.title = 'ready');</script>", backend)));

        // Another browsing context group that shares the backend is controlled by the registration, and registers a scope that
        // the first group does not know
        var other = CreateContext(backend);
        var otherDocument = other.Navigate("https://example.com/dir/page2.html", _ => $$"""
            <script>
              {{WaitForState}}
              navigator.serviceWorker.register('sw.js', { scope: 'other/' })
                .then(registration => state(registration.installing, 'activated'))
                .then(() => {
                  const frame = Object.assign(document.createElement('iframe'), { src: 'controlled.html' });
                  frame.onload = () => {
                    const container = frame.contentWindow.navigator.serviceWorker;
                    container.oncontrollerchange = () => document.title = 'controllerchange ' + container.controller;
                    document.title = frame.contentDocument.title + ' ' + (container.controller !== null);
                  };
                  document.body.append(frame);
                });
            </script>
            """);
        Assert.Equal("from sw true", await WaitForTitleAsync(otherDocument));
        Assert.Equal(2, backend.GetRegistrations("https://example.com").Count);
        otherDocument.Title = "";

        var document = CreateContext(backend).Navigate("https://example.com/dir/page3.html", _ => "<script>fetch('clear').then(() => document.title = 'cleared');</script>");
        Assert.Equal("cleared", await WaitForTitleAsync(document));

        // The controlled frame of the other group loses its controller at once, and the other group has no registration
        Assert.Equal("controllerchange null", await WaitForTitleAsync(otherDocument, other.EventLoop));
        Assert.Equal("network", await LoadFrameAsync(other, "controlled.html"));
        Assert.Empty(backend.GetRegistrations("https://example.com"));
    }

    [Fact]
    public async Task FetchEvent_RequestOfARedirectedNavigationHasTheCurrentUrl()
    {
        AddScript("https://example.com/dir/sw.js", """
            self.addEventListener('fetch', e => e.respondWith(new Response('<p>' + [e.request.url, e.request.mode].join(' ') + '</p>', { headers: { 'Content-Type': 'text/html' } })));
            """);
        _loader.Resources["https://example.com/dir/redirect"] = new DocumentResource("") { StatusCode = 302, Headers = [new("Location", "https://example.com/dir/scope/target.html")] };
        var document = Load($$"""
            <script>
              {{WaitForState}}
              (async () => {
                const registration = await navigator.serviceWorker.register('sw.js', { scope: 'scope/' });
                await state(registration.installing, 'activated');
                const frame = document.createElement('iframe');
                frame.src = 'redirect';
                frame.onload = () => document.title = frame.contentDocument.body.textContent + ' ' + frame.contentWindow.location.href;
                document.body.appendChild(frame);
              })().catch(e => document.title = 'error: ' + e);
            </script>
            """);

        Assert.Equal("https://example.com/dir/scope/target.html navigate https://example.com/dir/scope/target.html", await WaitForTitleAsync(document));
    }

    [Fact]
    public async Task GlobalObject_FetchIsInheritedAndThePrototypesAreImmutable()
    {
        AddScript("https://example.com/dir/sw.js", """
            self.addEventListener('message', e => {
              const prototype = Object.getPrototypeOf(self);
              const workerGlobalScopePrototype = Object.getPrototypeOf(prototype);
              let thrown = false;
              try { Object.setPrototypeOf(self, {}); } catch (error) { thrown = error instanceof TypeError; }
              e.source.postMessage([
                self.hasOwnProperty('fetch'),
                workerGlobalScopePrototype === WorkerGlobalScope.prototype && workerGlobalScopePrototype.hasOwnProperty('fetch'),
                thrown,
                Reflect.setPrototypeOf(prototype, {}),
                Reflect.setPrototypeOf(self, prototype),
                Object.getPrototypeOf(self) === ServiceWorkerGlobalScope.prototype,
                Reflect.setPrototypeOf({}, null),
              ].join());
            });
            """);
        var document = Load("""
            <script>
              navigator.serviceWorker.onmessage = e => document.title = e.data;
              navigator.serviceWorker.register('sw.js').then(() => navigator.serviceWorker.ready).then(registration => registration.active.postMessage('ping'));
            </script>
            """);

        Assert.Equal("false,true,true,false,true,true,true", await WaitForTitleAsync(document));
    }

    [Fact]
    public async Task PostMessage_ThrowsForTheServiceWorkerObjectOfARemovedIframe()
    {
        AddScript("https://example.com/dir/sw.js", "");
        AddPage("https://example.com/dir/scope/controlled.html", "<p>network</p>");
        var document = Load($$"""
            <script>
              {{WaitForState}}
              (async () => {
                const registration = await navigator.serviceWorker.register('sw.js', { scope: 'scope/' });
                await state(registration.installing, 'activated');
                const frame = document.createElement('iframe');
                frame.src = 'scope/controlled.html';
                await new Promise(resolve => { frame.onload = resolve; document.body.appendChild(frame); });
                const worker = frame.contentWindow.navigator.serviceWorker.controller;
                frame.remove();
                try {
                  worker.postMessage('');
                  document.title = 'posted';
                } catch (e) {
                  document.title = e.name + ' ' + worker.state;
                }
              })().catch(e => document.title = 'error: ' + e);
            </script>
            """);

        Assert.Equal("InvalidStateError activated", await WaitForTitleAsync(document));
    }

    [Fact]
    public async Task InitialAboutBlankIframe_IsControlledByTheServiceWorkerOfItsParent()
    {
        AddScript("https://example.com/dir/sw.js", "");
        AddPage("https://example.com/dir/scope/controlled.html", "<iframe id=nested></iframe><script>onload = () => parent.postMessage(String(document.getElementById('nested').contentWindow.navigator.serviceWorker.controller && navigator.serviceWorker.controller.scriptURL), '*');</script>");
        var document = Load($$"""
            <script>
              {{WaitForState}}
              onmessage = e => document.title = e.data;
              (async () => {
                const registration = await navigator.serviceWorker.register('sw.js', { scope: 'scope/' });
                await state(registration.installing, 'activated');
                const frame = document.createElement('iframe');
                frame.src = 'scope/controlled.html';
                document.body.appendChild(frame);
              })().catch(e => document.title = 'error: ' + e);
            </script>
            """);

        Assert.Equal("https://example.com/dir/sw.js", await WaitForTitleAsync(document));
    }

    /// <summary>Registers sw.js, waits for its activation, then opens controlled.html in an iframe (whose script sets the title of this document).</summary>
    private const string RegisterAndOpenControlledFrame = """
        <script>
          const activated = worker => worker.state === 'activated' ? Promise.resolve() : new Promise(resolve => worker.addEventListener('statechange', () => worker.state === 'activated' && resolve()));
          navigator.serviceWorker.register('sw.js').then(() => navigator.serviceWorker.ready).then(registration => activated(registration.active)).then(() => {
            const frame = document.createElement('iframe');
            frame.src = 'controlled.html';
            document.body.appendChild(frame);
          }, e => document.title = 'error: ' + e);
        </script>
        """;

    [Fact]
    public async Task AddRoutes_RoutesTheMatchingRequestsToTheNetwork()
    {
        AddScript("https://example.com/dir/sw.js", """
            self.addEventListener('install', e => e.addRoutes([
              { condition: { or: [{ urlPattern: '/**/direct.txt' }, { urlPattern: new URLPattern({ pathname: '/**/DIRECT2.TXT' }, { ignoreCase: true }) }] }, source: 'network' },
              { condition: { requestMethod: 'post', requestMode: 'cors' }, source: 'network' },
              { condition: { not: { urlPattern: { pathname: '/**/*.txt' } } }, source: 'network' },
            ]));
            self.addEventListener('fetch', e => e.respondWith(new Response('sw')));
            """);
        AddPage("https://example.com/dir/controlled.html", """
            <script>
              const text = (url, init) => fetch(url, init).then(r => r.text());
              Promise.all([text('direct.txt'), text('direct2.txt'), text('other.txt'), text('other.txt', { method: 'POST' })]).then(texts => {
                const timing = name => {
                  const entry = performance.getEntriesByName(new URL(name, location).href)[0];
                  return entry.workerMatchedSourceType + ' ' + entry.workerFinalSourceType + ' ' + (entry.workerRouterEvaluationStart >= entry.startTime && entry.workerRouterEvaluationStart <= entry.responseEnd);
                };
                parent.document.title = texts.join(',') + '|' + (navigator.serviceWorker.controller !== null) + '|' + timing('direct.txt') + '|' + timing('controlled.html');
              });
            </script>
            """);
        _loader.Resources["https://example.com/dir/direct.txt"] = new DocumentResource("direct");
        _loader.Resources["https://example.com/dir/direct2.txt"] = new DocumentResource("direct2");
        _loader.Resources["https://example.com/dir/other.txt"] = new DocumentResource("other");
        var document = Load(RegisterAndOpenControlledFrame);

        Assert.Equal("direct,direct2,sw,other|true|network network true|network network true", await WaitForTitleAsync(document));
    }

    [Fact]
    public async Task AddRoutes_CacheSource_UsesTheCachedResponseOrTheNetwork()
    {
        AddScript("https://example.com/dir/sw.js", """
            self.addEventListener('install', e => {
              e.waitUntil(caches.open('v1').then(cache => cache.put('cached.txt', new Response('from cache'))));
              e.addRoutes({ condition: { urlPattern: '/**/*.txt' }, source: { cacheName: 'v1' } });
            });
            self.addEventListener('fetch', e => {
              if (e.request.url.endsWith('page.html'))
                e.respondWith(new Response('sw'));
            });
            """);
        AddPage("https://example.com/dir/controlled.html", """
            <script>
              const text = url => fetch(url).then(r => r.text());
              Promise.all([text('cached.txt'), text('missing.txt'), text('page.html')]).then(texts => {
                const timing = name => {
                  const entry = performance.getEntriesByName(new URL(name, location).href)[0];
                  return entry.workerMatchedRouterSource + ' ' + entry.workerFinalRouterSource + ' ' + (entry.workerCacheLookupStart >= entry.workerRouterEvaluationStart && entry.workerRouterEvaluationStart > 0);
                };
                parent.document.title = texts.join(',') + '|' + timing('cached.txt') + '|' + timing('missing.txt');
              });
            </script>
            """);
        _loader.Resources["https://example.com/dir/missing.txt"] = new DocumentResource("network");
        var document = Load(RegisterAndOpenControlledFrame);

        Assert.Equal("from cache,network,sw|cache cache true|cache network true", await WaitForTitleAsync(document));
    }

    [Fact]
    public async Task AddRoutes_RejectsTheInvalidRules()
    {
        AddScript("https://example.com/dir/sw.js", """
            const results = [];
            let installEvent;
            self.addEventListener('install', e => {
              installEvent = e;
              const attempt = (name, rules) => e.addRoutes(rules).then(() => name + ':ok', error => name + ':' + error.name);
              let deep = { urlPattern: '/x' };
              for (let i = 0; i < 11; i++) deep = { not: deep };
              e.waitUntil(Promise.all([
                attempt('regexp', { condition: { urlPattern: '/:id(\\d+)' }, source: 'network' }),
                attempt('forbidden', { condition: { requestMethod: 'CONNECT' }, source: 'network' }),
                attempt('mixed', { condition: { urlPattern: '/a', or: [{ requestMode: 'cors' }] }, source: 'network' }),
                attempt('empty', { condition: {}, source: 'network' }),
                attempt('nosource', { condition: { requestMode: 'cors' } }),
                attempt('mode', { condition: { requestMode: 'invalid' }, source: 'network' }),
                attempt('depth', { condition: deep, source: 'network' }),
                attempt('valid', [{ condition: { requestMode: 'cors' }, source: 'fetch-event' }]),
              ]).then(r => results.push(...r)));
            });
            self.addEventListener('activate', e => {
              e.waitUntil(installEvent.addRoutes({ condition: { requestMode: 'cors' }, source: 'network' }).then(() => results.push('late:ok'), error => results.push('late:' + error.name)));
            });
            self.addEventListener('fetch', e => {
              if (e.request.url.endsWith('results.txt'))
                e.respondWith(new Response(results.join(' ')));
            });
            """);
        AddPage("https://example.com/dir/controlled.html", "<script>fetch('results.txt').then(r => r.text()).then(t => parent.document.title = t);</script>");
        var document = Load(RegisterAndOpenControlledFrame);

        Assert.Equal("regexp:TypeError forbidden:TypeError mixed:TypeError empty:TypeError nosource:TypeError mode:TypeError depth:TypeError valid:ok late:InvalidStateError", await WaitForTitleAsync(document));
    }

    [Fact]
    public async Task AddRoutes_RejectsTheDeeplyNestedOrCyclicConditions()
    {
        AddScript("https://example.com/dir/sw.js", """
            const results = [];
            self.addEventListener('install', e => {
              const attempt = (name, rules) => e.addRoutes(rules).then(() => name + ':ok', error => name + ':' + error.name);
              const nest = (count, wrap) => {
                let condition = { requestMode: 'cors' };
                for (let i = 1; i < count; i++) condition = wrap(condition);
                return condition;
              };
              const cyclic = { or: [] };
              cyclic.or.push(cyclic);
              const cyclicNot = {};
              cyclicNot.not = cyclicNot;
              e.waitUntil(Promise.all([
                attempt('not10', { condition: nest(10, c => ({ not: c })), source: 'fetch-event' }),
                attempt('or10', { condition: nest(10, c => ({ or: [c] })), source: 'fetch-event' }),
                attempt('not11', { condition: nest(11, c => ({ not: c })), source: 'fetch-event' }),
                attempt('not1000', { condition: nest(1000, c => ({ not: c })), source: 'fetch-event' }),
                attempt('or1000', { condition: nest(1000, c => ({ or: [c] })), source: 'fetch-event' }),
                attempt('cyclicOr', { condition: cyclic, source: 'fetch-event' }),
                attempt('cyclicNot', { condition: cyclicNot, source: 'fetch-event' }),
              ]).then(r => results.push(...r)));
            });
            self.addEventListener('fetch', e => {
              if (e.request.url.endsWith('results.txt'))
                e.respondWith(new Response(results.join(' ')));
            });
            """);
        AddPage("https://example.com/dir/controlled.html", "<script>fetch('results.txt').then(r => r.text()).then(t => parent.document.title = t);</script>");
        var document = Load(RegisterAndOpenControlledFrame);

        Assert.Equal("not10:ok or10:ok not11:TypeError not1000:TypeError or1000:TypeError cyclicOr:TypeError cyclicNot:TypeError", await WaitForTitleAsync(document));
    }

    [Fact]
    public async Task AddRoutes_RaceNetworkAndFetchHandler_UsesTheNetworkWhenTheFetchEventDoesNotRespond()
    {
        AddScript("https://example.com/dir/sw.js", """
            let fetchEvents = 0;
            self.addEventListener('install', e => e.addRoutes({ condition: { urlPattern: '/**/race.txt' }, source: 'race-network-and-fetch-handler' }));
            self.addEventListener('fetch', e => {
              if (e.request.url.endsWith('race.txt'))
                fetchEvents++;
              else if (e.request.url.endsWith('count.txt'))
                e.respondWith(new Response(String(fetchEvents)));
            });
            """);
        AddPage("https://example.com/dir/controlled.html", """
            <script>
              fetch('race.txt').then(r => r.text()).then(async t => {
                const entry = performance.getEntriesByName(new URL('race.txt', location).href)[0];
                const count = await fetch('count.txt').then(r => r.text());
                parent.document.title = t + '|' + entry.workerMatchedRouterSource + ' ' + entry.workerFinalRouterSource + '|' + count;
              });
            </script>
            """);
        _loader.Resources["https://example.com/dir/race.txt"] = new DocumentResource("network");
        var document = Load(RegisterAndOpenControlledFrame);

        Assert.Equal("network|race-network-and-fetch-handler network|1", await WaitForTitleAsync(document));
        lock (_loader.Requests)
        {
            Assert.Single(_loader.Requests, request => request.Url == "https://example.com/dir/race.txt");
        }
    }

    // The page and the requests of the service worker read the same response of the network: each one gets the whole body, whatever
    // the others do with it
    [Theory]
    [InlineData(200, "e.respondWith(fetch(e.request));", "network body||network")]
    [InlineData(200, "e.waitUntil(fetch(e.request).then(r => { kept = r; }));", "network body||network")]
    [InlineData(200, "e.waitUntil(fetch(e.request).then(r => r.body.cancel()));", "network body||network")]
    [InlineData(200, "e.waitUntil(fetch(e.request).then(r => r.text()).then(t => { seen = t; }));", "network body|network body|network")]
    [InlineData(200, "e.waitUntil(Promise.all([fetch(e.request), fetch(e.request)]).then(all => Promise.all(all.map(r => r.text()))).then(t => { seen = t.join(); }));", "network body|network body,network body|network")]
    [InlineData(404, "e.respondWith(fetch(e.request));", "network body||fetch-event")]
    [InlineData(404, "e.respondWith(fetch(e.request).then(async r => new Response((await r.text()) + '!')));", "network body!||fetch-event")]
    public async Task AddRoutes_RaceNetworkAndFetchHandler_EachReaderGetsTheWholeStreamedBody(int status, string handler, string expected)
    {
        AddScript("https://example.com/dir/sw.js", $$"""
            let seen = '', kept;
            self.addEventListener('install', e => e.addRoutes({ condition: { urlPattern: '/**/race.txt' }, source: 'race-network-and-fetch-handler' }));
            self.addEventListener('fetch', e => {
              if (e.request.url.endsWith('race.txt')) { {{handler}} }
              else if (e.request.url.endsWith('seen.txt')) e.respondWith(new Response(seen));
            });
            """);
        AddPage("https://example.com/dir/controlled.html", $$"""
            <script>
              const seen = async () => (await fetch('seen.txt')).text();
              const read = fetch('race.txt').then(r => r.text());
              (async () => {
                // The fetch event ends before the rest of the body arrives
                for (let i = 0; i < 20; i++) await seen();
                await (await fetch('/release')).text();
                const text = await read;
                while ({{(expected.Contains("||", StringComparison.Ordinal) ? "false" : "true")}} && await seen() === '');
                return text + '|' + await seen() + '|' + performance.getEntriesByName(new URL('race.txt', location).href)[0].workerFinalRouterSource;
              })().then(t => parent.document.title = t, e => parent.document.title = 'error: ' + e);
            </script>
            """);

        // As the ones of a connection, each chunk arrives once, and the body fails when the request is canceled
        var chunks = Channel.CreateUnbounded<ReadOnlyMemory<byte>>();
        chunks.Writer.TryWrite("work"u8.ToArray());
        _loader.Resources["https://example.com/dir/race.txt"] = new DocumentResource("net"u8.ToArray()) { StatusCode = status, Headers = [new("Content-Type", "text/plain")], RemainingContentBytes = chunks.Reader.ReadAllAsync() };
        _loader.Resources["https://example.com/release"] = new DocumentResource("a"u8.ToArray()) { Headers = [new("Content-Type", "text/plain")], RemainingContentBytes = Release() };
        var context = CreateContext(loader: new CancellationRecordingLoader(_loader, "https://example.com/dir/race.txt", () => chunks.Writer.TryComplete(new IOException("The connection is closed"))));
        var document = Load(context, RegisterAndOpenControlledFrame);

        Assert.Equal(expected, await WaitForTitleAsync(document));
        lock (_loader.Requests)
        {
            Assert.Single(_loader.Requests, request => request.Url == "https://example.com/dir/race.txt");
        }

        async IAsyncEnumerable<ReadOnlyMemory<byte>> Release()
        {
            await Task.Yield();
            chunks.Writer.TryWrite(" bod"u8.ToArray());
            chunks.Writer.TryWrite("y"u8.ToArray());
            chunks.Writer.TryComplete();
            yield return "b"u8.ToArray();
        }
    }

    // The connection of the network request is closed once neither the page nor the service worker reads its response
    [Theory]
    [InlineData("e.respondWith(new Response('worker'));")]
    [InlineData("e.respondWith(fetch(e.request).then(r => { r.body.cancel(); return new Response('worker'); }));")]
    [InlineData("e.respondWith(fetch(e.request).then(r => { setTimeout(() => r.body.cancel(), 20); return new Response('worker'); }));")]
    public async Task AddRoutes_RaceNetworkAndFetchHandler_ClosesTheUnusedNetworkResponse(string handler)
    {
        AddScript("https://example.com/dir/sw.js", $$"""
            self.addEventListener('install', e => e.addRoutes({ condition: { urlPattern: '/**/race.txt' }, source: 'race-network-and-fetch-handler' }));
            self.addEventListener('fetch', e => { if (e.request.url.endsWith('race.txt')) { {{handler}} } });
            """);
        AddPage("https://example.com/dir/controlled.html", "<script>fetch('race.txt').then(r => r.text()).then(t => parent.document.title = t);</script>");
        _loader.Resources["https://example.com/dir/race.txt"] = new DocumentResource("net"u8.ToArray()) { StatusCode = 404, Headers = [new("Content-Type", "text/plain")], RemainingContentBytes = WaitForever() };
        var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var context = CreateContext(loader: new CancellationRecordingLoader(_loader, "https://example.com/dir/race.txt", () => closed.TrySetResult()));
        var document = Load(context, RegisterAndOpenControlledFrame);

        Assert.Equal("worker", await WaitForTitleAsync(document));
        await closed.Task.WaitAsync(Timeout);

        static async IAsyncEnumerable<ReadOnlyMemory<byte>> WaitForever([EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            await Task.Delay(System.Threading.Timeout.Infinite, cancellationToken);
            yield break;
        }
    }

    private sealed class CancellationRecordingLoader(DocumentLoader loader, string url, Action onCanceled) : DocumentLoader
    {
        public override ValueTask<DocumentResource?> LoadAsync(DocumentRequest request, CancellationToken cancellationToken)
        {
            if (request.Url == url)
            {
                cancellationToken.Register(onCanceled);
            }

            return loader.LoadAsync(request, cancellationToken);
        }
    }

    /// <summary>Creates a valid application server key: an uncompressed point of the P-256 curve, as a base64url string.</summary>
    private static string CreateApplicationServerKey()
    {
        using var key = System.Security.Cryptography.ECDsa.Create(System.Security.Cryptography.ECCurve.NamedCurves.nistP256);
        var point = key.ExportParameters(includePrivateParameters: false).Q;
        return System.Buffers.Text.Base64Url.EncodeToString([0x04, .. point.X!, .. point.Y!]);
    }

    [Fact]
    public async Task Push_SubscribesAndReceivesTheMessages()
    {
        AddScript("https://example.com/dir/sw.js", """
            self.onpush = e => e.waitUntil(clients.matchAll({ includeUncontrolled: true }).then(all => {
              for (const client of all) client.postMessage([e instanceof PushEvent, e.data ? e.data.json().text + ' ' + e.data.text().length + ' ' + e.data.bytes().length : e.data].join());
            }));
            """);

        #region WebPlatform_Push
        var permissions = new PermissionStore();
        permissions.SetState("notifications", PermissionState.Granted);
        var subscriptions = new List<PushSubscriptionRequest>();
        var options = new BrowsingContextOptions
        {
            Permissions = permissions,
            Push = new PushOptions
            {
                // registration.pushManager.subscribe(): returns the URL where the application server sends the messages
                Subscribe = (callbackContext, subscription) =>
                {
                    lock (subscriptions)
                    {
                        subscriptions.Add(subscription);
                        return Task.FromResult("https://push.example.com/" + subscriptions.Count);
                    }
                },

                // subscription.unsubscribe(), or the service worker registration is unregistered
                Unsubscribe = subscription =>
                {
                    lock (subscriptions)
                    {
                        subscriptions.Remove(subscription);
                    }
                },
            },
        };

        // Fires a push event in the service worker
        void SendPushMessage(string json)
        {
            lock (subscriptions)
            {
                foreach (var subscription in subscriptions)
                {
                    subscription.Deliver(System.Text.Encoding.UTF8.GetBytes(json));
                }
            }
        }
        #endregion

        var context = _contexts.Create(new BrowsingContextOptions
        {
            ScriptEngine = _engine,
            DocumentLoader = _loader,
            Permissions = options.Permissions,
            Push = options.Push,
        });
        var key = CreateApplicationServerKey();
        var document = Load(context, $$"""
            <script>
              const key = '{{key}}';
              navigator.serviceWorker.onmessage = e => document.title = e.data;
              navigator.serviceWorker.register('sw.js')
                .then(() => navigator.serviceWorker.ready)
                .then(async r => {
                  window.registration = r;
                  const log = [await r.pushManager.getSubscription(), await r.pushManager.permissionState({ userVisibleOnly: true })];
                  const s = window.subscription = await r.pushManager.subscribe({ userVisibleOnly: true, applicationServerKey: key });
                  const json = s.toJSON();
                  log.push(s.endpoint, s.expirationTime, s.options.userVisibleOnly, s.options.applicationServerKey.byteLength, s.options.applicationServerKey === s.options.applicationServerKey);
                  log.push(s.getKey('p256dh').byteLength, s.getKey('auth').byteLength, Object.keys(json).join('+'), json.keys.p256dh.length, json.keys.auth.length);
                  log.push((await r.pushManager.getSubscription()).endpoint, (await r.pushManager.subscribe({ userVisibleOnly: true, applicationServerKey: key })).endpoint);
                  log.push(await r.pushManager.subscribe({ userVisibleOnly: false }).catch(e => e.name));
                  document.title = log.join();
                }).catch(e => document.title = e.stack);
            </script>
            """);

        Assert.Equal(",granted,https://push.example.com/1,,true,65,true,65,16,endpoint+expirationTime+keys,87,22,https://push.example.com/1,https://push.example.com/1,InvalidStateError", await WaitForTitleAsync(document));
        var request = Assert.Single(subscriptions);
        Assert.Equal(("https://example.com/dir/", true, true), (request.Scope, request.UserVisibleOnly, request.IsActive));
        Assert.Equal(key, System.Buffers.Text.Base64Url.EncodeToString(request.ApplicationServerKey!.Value.Span));

        document.Title = "";
        SendPushMessage("""{"text":"héllo"}""");
        Assert.Equal("true,h\u00e9llo 16 17", await WaitForTitleAsync(document));

        document.Title = "";
        Assert.True(request.Deliver(data: null));
        Assert.Equal("true,", await WaitForTitleAsync(document));

        document.Title = "";
        TestScriptEngines.Evaluate(_engine, document.DefaultView!, "subscription.unsubscribe().then(async first => document.title = [first, await subscription.unsubscribe(), await registration.pushManager.getSubscription()].join())");
        Assert.Equal("true,false,", await WaitForTitleAsync(document));
        Assert.Empty(subscriptions);
        Assert.False(request.IsActive);
        Assert.False(request.Deliver(data: null));
    }

    [Theory]
    [InlineData("'a=b'", "InvalidCharacterError")]
    [InlineData("'_gA%'", "InvalidCharacterError")]
    [InlineData("'\u00e9'", "InvalidCharacterError")]
    [InlineData("''", "InvalidAccessError")]
    [InlineData("'BAAA'", "InvalidAccessError")]
    [InlineData("new ArrayBuffer(0)", "InvalidAccessError")]
    [InlineData("new Uint8Array(65).fill(4)", "InvalidAccessError")]
    [InlineData("'VALID'", "AbortError")]
    [InlineData("null", "AbortError")]
    public async Task Push_InvalidApplicationServerKey(string key, string expected)
    {
        AddScript("https://example.com/dir/sw.js", "");
        var permissions = new PermissionStore();
        permissions.SetState("notifications", PermissionState.Granted);
        var context = _contexts.Create(new BrowsingContextOptions { ScriptEngine = _engine, DocumentLoader = _loader, Permissions = permissions });
        var document = Load(context, $$"""
            <script>
              navigator.serviceWorker.register('sw.js')
                .then(() => navigator.serviceWorker.ready)
                .then(r => r.pushManager.subscribe({ userVisibleOnly: true, applicationServerKey: {{key.Replace("VALID", CreateApplicationServerKey(), StringComparison.Ordinal)}} }))
                .then(() => document.title = 'subscribed', e => document.title = e.name);
            </script>
            """);

        // Without push service, the subscription with a valid key is aborted
        Assert.Equal(expected, await WaitForTitleAsync(document));
    }

    [Fact]
    public async Task Push_OverlappingSubscriptions_ReleaseTheUnusedOnes()
    {
        AddScript("https://example.com/dir/sw.js", "");
        var permissions = new PermissionStore();
        permissions.SetState("notifications", PermissionState.Granted);
        var requests = new List<PushSubscriptionRequest>();
        var released = new List<PushSubscriptionRequest>();
        var context = _contexts.Create(new BrowsingContextOptions
        {
            ScriptEngine = _engine,
            DocumentLoader = _loader,
            Permissions = permissions,
            Push = new PushOptions
            {
                Subscribe = (_, subscription) =>
                {
                    lock (requests)
                    {
                        requests.Add(subscription);
                        return Task.FromResult("https://push.example.com/" + requests.Count);
                    }
                },
                Unsubscribe = subscription =>
                {
                    lock (released)
                    {
                        released.Add(subscription);
                    }
                },
            },
        });

        // The three calls reach the push service before any of them is saved: the first one wins, the second one gets its
        // subscription, and the third one, with other options, is rejected
        var document = Load(context, """
            <script>
              navigator.serviceWorker.register('sw.js')
                .then(() => navigator.serviceWorker.ready)
                .then(r => Promise.allSettled([r.pushManager.subscribe(), r.pushManager.subscribe(), r.pushManager.subscribe({ userVisibleOnly: true })]))
                .then(results => document.title = results.map(r => r.status === 'fulfilled' ? r.value.endpoint : r.reason.name).join());
            </script>
            """);
        Assert.Equal("https://push.example.com/1,https://push.example.com/1,InvalidStateError", await WaitForTitleAsync(document));
        Assert.Equal(3, requests.Count);
        Assert.Equal([requests[1], requests[2]], released);
        Assert.True(requests[0].IsActive);
        Assert.False(requests[1].IsActive);
    }

    [Fact]
    public async Task Push_DeniedPermission_AndUnregistration()
    {
        AddScript("https://example.com/dir/sw.js", "");
        var permissions = new PermissionStore();
        permissions.SetState("notifications", PermissionState.Denied);
        PushSubscriptionRequest? request = null;
        var context = _contexts.Create(new BrowsingContextOptions
        {
            ScriptEngine = _engine,
            DocumentLoader = _loader,
            Permissions = permissions,
            Push = new PushOptions
            {
                Subscribe = (_, subscription) =>
                {
                    if (Interlocked.CompareExchange(ref request, subscription, comparand: null) is null)
                        return Task.FromException<string>(new InvalidOperationException("The service is unavailable"));

                    request = subscription;
                    return Task.FromResult("https://push.example.com/");
                },
            },
        });
        var document = Load(context, """
            <script>
              navigator.serviceWorker.register('sw.js')
                .then(() => navigator.serviceWorker.ready)
                .then(r => { window.registration = r; return r.pushManager.subscribe(); })
                .then(() => document.title = 'subscribed', e => document.title = e.name);
            </script>
            """);
        Assert.Equal("NotAllowedError", await WaitForTitleAsync(document));
        Assert.Null(request);

        permissions.SetState("notifications", PermissionState.Granted);
        document.Title = "";
        TestScriptEngines.Evaluate(_engine, document.DefaultView!, "registration.pushManager.subscribe().catch(e => e.name).then(async name => document.title = name + ',' + (await registration.pushManager.subscribe()).endpoint)");
        Assert.Equal("AbortError,https://push.example.com/", await WaitForTitleAsync(document));
        Assert.True(request!.IsActive);

        document.Title = "";
        TestScriptEngines.Evaluate(_engine, document.DefaultView!, "registration.unregister().then(result => document.title = result)");
        Assert.Equal("true", await WaitForTitleAsync(document));
        Assert.False(request.IsActive);
    }
}
