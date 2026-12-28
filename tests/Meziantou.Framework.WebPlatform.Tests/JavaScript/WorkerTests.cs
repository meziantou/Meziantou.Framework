extern alias MeziantouFramework;

using System.Diagnostics;
using MeziantouFramework::Meziantou.Framework.Diagnostics;
using Meziantou.Framework.WebPlatform.Dom;
using Meziantou.Framework.WebPlatform.Scripting;
using Meziantou.Framework.WebPlatform.Tests.Scripting;

namespace Meziantou.Framework.WebPlatform.Tests.JavaScript;

/// <summary>Dedicated and shared workers (https://html.spec.whatwg.org/multipage/workers.html).</summary>
public sealed class WorkerTests : IDisposable
{
    // Only a worker that hangs reaches it: the other tests of the assembly allocate a lot of memory, and their garbage collections
    // can pause a test that takes 2 seconds alone for more than 25 seconds
    private static readonly TimeSpan Timeout = TimeSpan.FromMinutes(2);

    private readonly BrowsingContextScope _contexts = new();
    private readonly List<ScriptError> _errors = [];
    private readonly RecordingLoader _loader = new();
    private readonly ScriptEngine _engine = TestScriptEngines.Create();

    public void Dispose()
    {
        _contexts.Dispose();
        TestScriptEngines.Dispose(_engine);
    }

    private Document Load(string html, int maxWorkers = BrowsingContextOptions.DefaultMaxWorkers, long? maxFontDataLength = null)
    {
        var context = _contexts.Create(new BrowsingContextOptions
        {
            ScriptEngine = _engine,
            DocumentLoader = _loader,
            MaxWorkers = maxWorkers,
            UnhandledScriptError = (_, error) =>
            {
                lock (_errors)
                {
                    _errors.Add(error);
                }
            },
        });

        if (maxFontDataLength is { } length)
        {
            context.WebFontFiles.MaxDecodedLength = length;
        }

        return context.Navigate("https://example.com/dir/page.html", _ => html);
    }

    private void AddScript(string url, string source, string contentType = "text/javascript")
        => _loader.Resources[url] = new DocumentResource(source) { Headers = [new("Content-Type", contentType)] };

    /// <summary>Runs the event loop until the title of the document is set (the workers run on their own threads).</summary>
    private async Task<string> WaitForTitleAsync(Document document)
    {
        var stopwatch = System.Diagnostics.Stopwatch.StartNew();
        while (document.Title.Length == 0)
        {
            if (stopwatch.Elapsed > Timeout)
            {
                lock (_errors)
                {
                    Assert.Fail("Timeout. Errors: " + string.Join(" | ", _errors.Select(e => e.Message + " " + e.Filename + ":" + e.LineNumber)));
                }
            }

            using var cancellation = new CancellationTokenSource(Timeout);
            await _contexts.EventLoop.RunUntilIdleAsync(cancellation.Token);
            if (document.Title.Length == 0)
            {
                await Task.Delay(1);
            }
        }

        return document.Title;
    }

    [Theory]
    [InlineData("w.js", "blocked NetworkError")]
    [InlineData("data:", "blocked NetworkError")]
    [InlineData("blob:", "blocked NetworkError")]
    [InlineData("other.js", "imported")]
    public async Task IntegrityPolicy_BlocksTheScriptsOfTheWorker(string url, string expected)
    {
        // The worker has the policy of its response, or the one of its creator when its URL is a local scheme
        const string Source = "try { importScripts('https://example.com/dir/lib.js'); postMessage('imported'); } catch (e) { postMessage('blocked ' + e.name); }";
        List<KeyValuePair<string, string>> headers = [new("Content-Type", "text/javascript"), new("Access-Control-Allow-Origin", "*")];
        _loader.Resources["https://example.com/dir/w.js"] = new DocumentResource(Source) { Headers = [.. headers, new("Integrity-Policy", "blocked-destinations=(script)")] };
        _loader.Resources["https://example.com/dir/other.js"] = new DocumentResource(Source) { Headers = headers };
        _loader.Resources["https://example.com/dir/lib.js"] = new DocumentResource("") { Headers = headers };
        _loader.Resources["https://example.com/dir/protected.html"] = new DocumentResource($$"""
            <script>
              const source = {{System.Text.Json.JsonSerializer.Serialize(Source)}};
              const url = '{{url}}';
              const worker = new Worker(url === 'data:' ? 'data:text/javascript,' + encodeURIComponent(source) : url === 'blob:' ? URL.createObjectURL(new Blob([source], { type: 'text/javascript' })) : url);
              worker.onmessage = e => parent.document.title = e.data;
            </script>
            """) { Headers = [new("Content-Type", "text/html"), new("Integrity-Policy", "blocked-destinations=(script)")] };
        var document = Load("<iframe src='protected.html'></iframe>");

        Assert.Equal(expected, await WaitForTitleAsync(document));
        lock (_loader.Requests)
        {
            Assert.Equal(expected == "imported" ? 1 : 0, _loader.Requests.Count(request => request.Url.EndsWith("/lib.js", StringComparison.Ordinal)));
        }
    }

    [Fact]
    public async Task IntegrityPolicyReportOnly_ReportsTheUrlOfTheWorker()
    {
        _loader.Resources["https://example.com/dir/lib.js"] = new DocumentResource("") { Headers = [new("Content-Type", "text/javascript")] };
        _loader.Resources["https://example.com/dir/w.js"] = new DocumentResource("""
            new ReportingObserver(reports => postMessage(reports.map(({ type, body }) => [type, body.documentURL, body.blockedURL, body.destination, body.reportOnly].join(' ')).join('|'))).observe();
            importScripts('lib.js');
            """)
        {
            Headers = [new("Content-Type", "text/javascript"), new("Integrity-Policy-Report-Only", "blocked-destinations=(script), endpoints=(integrity)"), new("Reporting-Endpoints", "integrity=\"/reports\"")],
        };
        var document = Load("<script>new Worker('w.js').onmessage = e => document.title = e.data;</script>");

        Assert.Equal("integrity-violation https://example.com/dir/w.js https://example.com/dir/lib.js script true", await WaitForTitleAsync(document));
    }

    [Fact]
    public async Task Telemetry_TracesTheStartOfTheWorkers()
    {
        using var listener = new ScopedActivityListener(new ScopedActivityListenerOptions
        {
            SourceNames = ["Meziantou.Framework.WebPlatform"],
            SamplingResult = ActivitySamplingResult.AllDataAndRecorded,
        });

        AddScript("https://example.com/dir/traced-worker.js", "postMessage('ready');");
        var document = Load("""
            <script>
              const worker = new Worker('traced-worker.js');
              worker.onmessage = e => document.title = e.data;
            </script>
            """);
        Assert.Equal("ready", await WaitForTitleAsync(document));

        // The start ends on the thread of the worker after its script ran: the message may arrive first
        using var cancellation = new CancellationTokenSource(Timeout);
        Activity? start = null;
        await foreach (var activity in listener.GetActivitiesAsync(cancellation.Token))
        {
            if (activity.OperationName == "webplatform.worker.start")
            {
                start = activity;
                break;
            }
        }

        Assert.NotNull(start);
        Assert.Equal("dedicated", start.GetTagItem("webplatform.worker.kind"));
        Assert.Equal("https://example.com/dir/traced-worker.js", start.GetTagItem("url.full"));
        Assert.Equal("started", start.GetTagItem("webplatform.worker.outcome"));

        // The fetch of the script of the worker and its first run are children of the start
        Assert.Contains(listener.Activities, activity => activity.OperationName == "webplatform.fetch" && activity.ParentSpanId == start.SpanId && Equals(activity.GetTagItem("url.full"), "https://example.com/dir/traced-worker.js"));
        Assert.Contains(listener.Activities, activity => activity.OperationName == "webplatform.script" && activity.ParentSpanId == start.SpanId && Equals(activity.GetTagItem("url.full"), "https://example.com/dir/traced-worker.js"));
    }

    [Fact]
    public async Task Workers_AreLimitedInABrowsingContextGroup()
    {
        AddScript("https://example.com/dir/worker.js", "postMessage('started');");
        var document = Load("""
            <script>
              const workers = [];
              function create(type) {
                return new Promise(resolve => {
                  const worker = type === 'shared' ? new SharedWorker('worker.js?' + workers.length) : new Worker('worker.js');
                  workers.push(worker);
                  worker.onmessage = () => resolve('started');
                  worker.onerror = () => resolve('error');
                });
              }

              (async () => {
                const log = [await create(), await create(), await create(), await create('shared')];

                // A worker that ends releases its thread
                workers[0].terminate();
                let result;
                for (let i = 0; i < 1000 && result !== 'started'; i++) {
                  await new Promise(resolve => setTimeout(resolve, 10));
                  result = await create();
                }

                log.push(result);
                document.title = log.join();
              })();
            </script>
            """, maxWorkers: 2);

        Assert.Equal("started,started,error,error,started", await WaitForTitleAsync(document));
    }

    [Fact]
    public async Task Worker_PostMessage_RoundTrip()
    {
        AddScript("https://example.com/dir/worker.js", """
            onmessage = e => postMessage({ echo: e.data, self: self === globalThis, type: String(self), location: location.href, name: self.name });
            """);
        var document = Load("""
            <script>
              const worker = new Worker('worker.js', { name: 'w1' });
              worker.onmessage = e => document.title = JSON.stringify(e.data);
              worker.postMessage([1, 'two', { three: 3 }]);
            </script>
            """);

        var title = await WaitForTitleAsync(document);
        Assert.Equal("""{"echo":[1,"two",{"three":3}],"self":true,"type":"[object DedicatedWorkerGlobalScope]","location":"https://example.com/dir/worker.js","name":"w1"}""", title);
        Assert.Empty(_errors);
    }

    // The usages and the key material of a received key come from the serialized key: the worker does not change them,
    // or read the records of the serialization, with the array iterator or the members of Object.prototype
    [Theory]
    [InlineData("const proto = Object.getPrototypeOf([][Symbol.iterator]()); const next = proto.next; let pending = false; proto.next = function () { const result = next.call(this); if (!result.done && result.value === 'verify') pending = true; else if (result.done && pending) { pending = false; return { value: 'sign', done: false }; } return result; }; restore = () => proto.next = next;")]
    [InlineData("for (const name of ['bytes', 'k', 'v', 'handle', 'usages']) Object.defineProperty(Object.prototype, name, { get() { captured.push(this); return undefined; }, set(value) { captured.push(value); }, configurable: true }); restore = () => { for (const name of ['bytes', 'k', 'v', 'handle', 'usages']) delete Object.prototype[name]; };")]
    public async Task Worker_ReceivesACryptoKeyWithItsUsages(string patch)
    {
        AddScript("https://example.com/dir/key-worker.js", $$"""
            const captured = [];
            let restore = () => {};
            {{patch}}
            onmessage = async e => {
              restore();
              const key = e.data;
              const signed = await crypto.subtle.sign('HMAC', key, new Uint8Array([1])).then(() => 'signed', error => error.name);
              postMessage(key.usages.join() + ';' + signed + ';' + captured.length);
            };
            """);
        var document = Load("""
            <script>
              const worker = new Worker('key-worker.js');
              worker.onmessage = e => document.title = e.data;
              crypto.subtle.importKey('raw', new Uint8Array([1, 2, 3, 4]), { name: 'HMAC', hash: 'SHA-256' }, false, ['verify'])
                .then(key => worker.postMessage(key), e => document.title = 'error:' + e);
            </script>
            """);

        Assert.Equal("verify;InvalidAccessError;0", await WaitForTitleAsync(document));
    }

    [Fact]
    public async Task Worker_ReceivesATransferredDataChannel()
    {
        AddScript("https://example.com/dir/worker.js", """
            onmessage = e => {
              const channel = e.data;
              const log = [channel.label + ' ' + channel.readyState];
              channel.onopen = () => log.push('open ' + channel.readyState);
              channel.onmessage = m => { log.push(m.data); channel.send('reply'); };
              channel.onclosing = () => log.push('closing');
              channel.onclose = () => { log.push('close ' + channel.readyState); postMessage(log.join()); };
            };
            """);
        var document = Load("""
            <script>
              const worker = new Worker('worker.js');
              const pc1 = new RTCPeerConnection();
              const pc2 = new RTCPeerConnection();
              pc1.onicecandidate = e => pc2.addIceCandidate(e.candidate);
              pc2.onicecandidate = e => pc1.addIceCandidate(e.candidate);

              const channel = pc1.createDataChannel('chat');
              worker.postMessage(channel, [channel]);
              const log = [channel.readyState];
              try { structuredClone(channel, { transfer: [channel] }); } catch (e) { log.push(e.name); }

              const late = pc1.createDataChannel('late');
              setTimeout(() => { try { worker.postMessage(late, [late]); } catch (e) { log.push(e.name); } });

              pc2.ondatachannel = e => {
                if (e.channel.label != 'chat') return;
                e.channel.onopen = () => e.channel.send('hello');
                e.channel.onmessage = m => { log.push(m.data); e.channel.close(); };
              };
              worker.onmessage = e => document.title = log.join() + ' | ' + e.data;

              (async () => {
                await pc1.setLocalDescription();
                await pc2.setRemoteDescription(pc1.localDescription);
                await pc2.setLocalDescription();
                await pc1.setRemoteDescription(pc2.localDescription);
              })();
            </script>
            """);

        var title = await WaitForTitleAsync(document);
        Assert.Equal("closed,DataCloneError,DataCloneError,reply | chat connecting,open open,hello,closing,close closed", title);
        Assert.Empty(_errors);
    }

    [Fact]
    public async Task Worker_ExposesOnlyTheWorkerInterfaces()
    {
        AddScript("https://example.com/dir/worker.js", """
            postMessage([typeof document, typeof window, typeof Node, typeof URL, typeof TextEncoder, typeof fetch, typeof ReadableStream, typeof WorkerGlobalScope, typeof DedicatedWorkerGlobalScope, typeof importScripts, typeof setTimeout, typeof console].join());
            """);
        var document = Load("<script>new Worker('worker.js').onmessage = e => document.title = e.data;</script>");

        var title = await WaitForTitleAsync(document);
        Assert.Equal("undefined,undefined,undefined,function,function,function,function,function,function,function,function,object", title);
    }

    [Fact]
    public async Task Worker_ConsoleMessages_HaveTheContextOfTheWorker()
    {
        var contexts = new List<CallbackContext>();
        AddScript("https://example.com/dir/worker.js", "console.log('from worker'); postMessage('done');");
        var context = _contexts.Create(new BrowsingContextOptions
        {
            ScriptEngine = _engine,
            DocumentLoader = _loader,
            ConsoleMessage = (callbackContext, _) =>
            {
                lock (contexts)
                {
                    contexts.Add(callbackContext);
                }
            },
        });
        var document = context.Navigate("https://example.com/dir/page.html", _ => "<script>new Worker('worker.js').onmessage = e => document.title = e.data;</script>");

        Assert.Equal("done", await WaitForTitleAsync(document));
        lock (contexts)
        {
            var callbackContext = Assert.Single(contexts);
            Assert.IsType<DedicatedWorkerGlobalScope>(callbackContext.Global);
            Assert.Null(callbackContext.BrowsingContext);
            Assert.Null(callbackContext.Window);
            Assert.Null(callbackContext.Document);
        }
    }

    [Fact]
    public async Task Worker_InterfaceObjectsAreBuiltInFunctions()
    {
        AddScript("https://example.com/dir/worker.js", """
            postMessage([String(WorkerLocation), String(DedicatedWorkerGlobalScope), location instanceof WorkerLocation].join());
            """);
        var document = Load("<script>new Worker('worker.js').onmessage = e => document.title = e.data;</script>");

        var title = await WaitForTitleAsync(document);
        Assert.Equal("function WorkerLocation() { [native code] },function DedicatedWorkerGlobalScope() { [native code] },true", title);
        Assert.Empty(_errors);
    }

    [Theory]
    [InlineData("camera", "error")] // The feature is disabled in the document of the owner
    [InlineData("geolocation", "message")]
    [InlineData("camera 'none'", "message")]
    [InlineData("", "message")]
    public async Task Worker_Allow_FailsWhenItDelegatesADisabledFeature(string allow, string expected)
    {
        AddScript("https://example.com/dir/worker.js", "postMessage('ok');");
        var page = new DocumentResource($$"""
            <script>
              const worker = new Worker('worker.js', { allow: "{{allow}}" });
              worker.onerror = e => { e.preventDefault(); document.title = 'error'; };
              worker.onmessage = () => document.title = 'message';
            </script>
            """)
        {
            Headers = [new("Content-Type", "text/html"), new("Permissions-Policy", "camera=()")],
        };
        var document = _contexts.Create(new BrowsingContextOptions { ScriptEngine = _engine, DocumentLoader = _loader }).Navigate("https://example.com/dir/policy.html", _ => page);
        Assert.Equal(expected, await WaitForTitleAsync(document));
    }

    [Fact]
    public async Task Worker_UnhandledError_IsFiredAtTheWorker()
    {
        AddScript("https://example.com/dir/worker.js", "throw new TypeError('boom');");
        var document = Load("""
            <script>
              new Worker('worker.js').onerror = e => { e.preventDefault(); document.title = e.message + ' ' + e.filename + ' ' + (e.error === null); };
            </script>
            """);

        var title = await WaitForTitleAsync(document);
        Assert.Equal("TypeError: boom https://example.com/dir/worker.js true", title);
        Assert.Empty(_errors);
    }

    [Fact]
    public async Task Worker_ScriptLoadFailure_FiresAnErrorEvent()
    {
        AddScript("https://example.com/dir/worker.txt", "postMessage(1);", contentType: "text/plain");
        var document = Load("""
            <script>
              const results = [];
              const done = () => { if (results.length === 2) document.title = results.sort().join(); };
              new Worker('missing.js').onerror = e => { results.push('missing ' + e.constructor.name); done(); };
              new Worker('worker.txt').onerror = e => { results.push('mime ' + e.constructor.name); done(); };
            </script>
            """);

        var title = await WaitForTitleAsync(document);
        Assert.Equal("mime Event,missing Event", title);
    }

    [Fact]
    public async Task Worker_ImportScripts_AndTimers()
    {
        AddScript("https://example.com/dir/lib.js", "self.value = (self.value || 0) + 40;");
        AddScript("https://example.com/dir/worker.js", """
            importScripts('lib.js', 'lib.js');
            setTimeout(() => postMessage(value + 2), 10);
            """);
        var document = Load("<script>new Worker('worker.js').onmessage = e => document.title = String(e.data);</script>");

        var title = await WaitForTitleAsync(document);
        Assert.Equal("82", title);
    }

    [Fact]
    public async Task Worker_Terminate_AbortsAnInfiniteLoop()
    {
        AddScript("https://example.com/dir/worker.js", "postMessage('started'); while (true) { }");
        var document = Load("""
            <script>
              const worker = new Worker('worker.js');
              worker.onmessage = () => { worker.terminate(); setTimeout(() => document.title = 'terminated', 0); };
            </script>
            """);

        var title = await WaitForTitleAsync(document);
        Assert.Equal("terminated", title);
    }

    [Fact]
    public async Task Worker_TransfersArrayBuffersAndMessagePorts()
    {
        AddScript("https://example.com/dir/worker.js", """
            onmessage = e => {
              const port = e.ports[0];
              port.postMessage(new Uint8Array(e.data.buffer).join('-'));
            };
            """);
        var document = Load("""
            <script>
              const worker = new Worker('worker.js');
              const channel = new MessageChannel();
              const buffer = new Uint8Array([1, 2, 3]).buffer;
              channel.port1.onmessage = e => document.title = e.data + ' ' + buffer.byteLength;
              worker.postMessage({ buffer }, [buffer, channel.port2]);
            </script>
            """);

        var title = await WaitForTitleAsync(document);
        Assert.Equal("1-2-3 0", title);
    }

    [Fact]
    public async Task ModuleWorker_ImportsModules()
    {
        AddScript("https://example.com/dir/lib.js", "export const value = 'module';");
        AddScript("https://example.com/dir/worker.js", "import { value } from './lib.js'; postMessage(value + ' ' + typeof importScripts);");
        var document = Load("<script>new Worker('worker.js', { type: 'module' }).onmessage = e => document.title = e.data;</script>");

        var title = await WaitForTitleAsync(document);
        Assert.Equal("module function", title);
    }

    [Fact]
    public async Task ModuleWorker_JsonImport_IsBlockedByTheConnectSrcOfItsCreator()
    {
        _loader.Resources["https://example.com/dir/data.json"] = new DocumentResource("{}") { Headers = [new("Content-Type", "application/json")] };
        AddScript("https://example.com/dir/worker.js", "import data from './data.json' with { type: 'json' }; postMessage('loaded');");
        var document = Load("""
            <meta http-equiv="Content-Security-Policy" content="connect-src 'none'">
            <script>
              const results = [];
              const done = result => { results.push(result); if (results.length === 2) document.title = results.sort().join('|'); };
              document.addEventListener('securitypolicyviolation', e => done(e.effectiveDirective + ' ' + e.blockedURI));
              const worker = new Worker('worker.js', { type: 'module' });
              worker.onmessage = e => done(e.data);
              worker.onerror = () => done('error');
            </script>
            """);

        var title = await WaitForTitleAsync(document);
        Assert.Equal("connect-src https://example.com/dir/data.json|error", title);
        lock (_loader.Requests)
        {
            Assert.DoesNotContain(_loader.Requests, request => request.Url == "https://example.com/dir/data.json");
        }
    }

    [Theory]
    [InlineData("Worker")]
    [InlineData("SharedWorker")]
    public async Task Worker_DocumentIsolationPolicyOfItsScript_DoesNotApply(string type)
    {
        _loader.Resources["https://other.example/data.txt"] = new DocumentResource("data") { Headers = [new("Content-Type", "text/plain")] };
        AddScript("https://example.com/dir/worker.js", """
            const run = port => fetch('https://other.example/data.txt', { mode: 'no-cors', credentials: 'include' }).then(() => port.postMessage('done'), e => port.postMessage('error ' + e));
            if (typeof onconnect === 'undefined') run(self); else onconnect = e => run(e.ports[0]);
            """, new KeyValuePair<string, string>("Document-Isolation-Policy", "isolate-and-credentialless"));
        var document = Load($$"""
            <script>
              const worker = new {{type}}('worker.js');
              (worker.port ?? worker).onmessage = e => document.title = e.data;
            </script>
            """);

        var title = await WaitForTitleAsync(document);
        Assert.Equal("done", title);
        lock (_loader.Requests)
        {
            var request = Assert.Single(_loader.Requests, request => request.Url == "https://other.example/data.txt");
            Assert.True(request.IncludeCredentials);
        }
    }

    [Fact]
    public async Task NestedWorker()
    {
        AddScript("https://example.com/dir/inner.js", "postMessage('inner ' + location.pathname);");
        AddScript("https://example.com/dir/outer.js", "new Worker('inner.js').onmessage = e => postMessage('outer/' + e.data);");
        var document = Load("<script>new Worker('outer.js').onmessage = e => document.title = e.data;</script>");

        var title = await WaitForTitleAsync(document);
        Assert.Equal("outer/inner /dir/inner.js", title);
    }

    [Fact]
    public async Task SharedWorker_ConnectsSeveralObjects()
    {
        AddScript("https://example.com/dir/shared.js", """
            let count = 0;
            onconnect = e => { count++; e.ports[0].postMessage(count + ' ' + (e.source === e.ports[0]) + ' ' + name); };
            """);
        var document = Load("""
            <script>
              const results = [];
              for (const i of [1, 2]) {
                const worker = new SharedWorker('shared.js', 'n');
                worker.port.onmessage = e => { results.push(e.data); if (results.length === 2) document.title = results.join('|'); };
              }
            </script>
            """);

        var title = await WaitForTitleAsync(document);
        Assert.Equal("1 true n|2 true n", title);
    }

    /// <summary>
    /// The workers of a worker that ends clean up on their own threads (e.g. they release their locks): a host that advances
    /// a fake clock waits for them.
    /// </summary>
    [Fact]
    public void HasRunningWorkers_NestedWorkerOfAnEndedWorker_IsTrueUntilItEnds()
    {
        var root = _contexts.Create(new BrowsingContextOptions()).EventLoop;
        var worker = new DomEventLoop(root, static () => { });
        worker.OnWorkerThreadStarted();
        DomEventLoop? child = null;
        DomEventLoop? grandchild = null;
        child = new DomEventLoop(worker, () => child!.OnWorkerEnding());
        child.OnWorkerThreadStarted();
        grandchild = new DomEventLoop(child, () => grandchild!.OnWorkerEnding());
        grandchild.OnWorkerThreadStarted();
        var notStarted = new DomEventLoop(worker, static () => { });
        Assert.False(root.HasRunningWorkers);

        worker.Dispose();
        Assert.True(root.HasRunningWorkers);

        child.Dispose();
        Assert.True(root.HasRunningWorkers);

        grandchild.Dispose();
        Assert.False(root.HasRunningWorkers);
        Assert.False(root.HasWorkers);
        notStarted.Dispose();
    }

    [Fact]
    public void HasRunningWorkers_NestedWorkerOfAWorkerEndedBeforeItsOwner_IsTrueUntilItEnds()
    {
        var root = _contexts.Create(new BrowsingContextOptions()).EventLoop;
        var worker = new DomEventLoop(root, static () => { });
        worker.OnWorkerThreadStarted();
        var child = new DomEventLoop(worker, static () => { });
        child.OnWorkerThreadStarted();
        DomEventLoop? grandchild = null;
        grandchild = new DomEventLoop(child, () => grandchild!.OnWorkerEnding());
        grandchild.OnWorkerThreadStarted();

        child.Dispose();
        worker.Dispose();
        Assert.True(root.HasRunningWorkers);

        grandchild.Dispose();
        Assert.False(root.HasRunningWorkers);
        Assert.False(root.HasWorkers);
    }

    [Fact]
    public async Task SharedWorker_BroadcastsMessagesOnceItsCreatorIsClosed()
    {
        AddScript("https://example.com/dir/shared.js", """
            const before = new BroadcastChannel('before');
            onconnect = e => {
              const port = e.ports[0];
              port.onmessage = () => {
                before.postMessage('before');
                new BroadcastChannel('after').postMessage('after');
              };
              port.postMessage('connected');
            };
            """);
        _loader.Resources["https://example.com/dir/popup.html"] = new DocumentResource("""
            <script>
              new SharedWorker('shared.js').port.onmessage = () => opener.connect();
            </script>
            """);
        var document = Load("""
            <script>
              const results = [];
              for (const name of ['before', 'after']) {
                new BroadcastChannel(name).onmessage = e => { results.push(e.data); if (results.length === 2) document.title = results.join(); };
              }

              const popup = window.open('popup.html');
              function connect() {
                const port = new SharedWorker('shared.js').port;
                port.onmessage = () => {
                  popup.close();
                  setTimeout(function wait() {
                    if (popup.closed) setTimeout(() => port.postMessage('broadcast'), 10);
                    else setTimeout(wait, 1);
                  }, 1);
                };
              }
            </script>
            """);

        Assert.Equal("before,after", await WaitForTitleAsync(document));
    }

    [Fact]
    public async Task SharedWorker_StartsWhenItsCreatorIsClosedBeforeItsScriptArrives()
    {
        // The script arrives once the popup that creates the worker is closed
        var isClosed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var context = _contexts.Create(new BrowsingContextOptions
        {
            ScriptEngine = _engine,
            DocumentLoader = new DelegateDocumentLoader(async (url, cancellationToken) =>
            {
                switch (url)
                {
                    case "https://example.com/dir/shared.js":
                        await isClosed.Task.WaitAsync(cancellationToken);
                        return new DocumentResource("onconnect = e => e.ports[0].postMessage('hello');") { Headers = [new("Content-Type", "text/javascript")] };

                    case "https://example.com/dir/popup.html":
                        return new DocumentResource("<script>new SharedWorker('shared.js'); opener.connect();</script>");

                    case "https://example.com/dir/closed":
                        isClosed.TrySetResult();
                        return new DocumentResource("");

                    default:
                        return new DocumentResource("");
                }
            }),
        });
        var document = context.Navigate("https://example.com/dir/page.html", _ => """
            <script>
              const popup = window.open('popup.html');
              async function connect() {
                const worker = new SharedWorker('shared.js');
                worker.onerror = () => document.title = 'error';
                worker.port.onmessage = e => document.title = e.data;
                popup.close();
                while (!popup.closed) await fetch('wait');
                await fetch('closed');
              }
            </script>
            """);

        Assert.Equal("hello", await WaitForTitleAsync(document));
    }

    [Fact]
    public async Task SharedWorker_DistinctOpaqueOriginsDoNotShareAWorker()
    {
        // The two sandboxed frames have distinct opaque origins, which both serialize to "null": each one gets its own worker,
        // while the two objects of one frame share theirs
        var frame = """
            <script>
              const script = 'data:text/javascript,' + encodeURIComponent('let count = 0; onconnect = e => e.ports[0].postMessage(++count);');
              const results = [];
              for (const i of [1, 2]) {
                new SharedWorker(script, 'n').port.onmessage = e => { results.push(e.data); if (results.length === 2) parent.postMessage(results.join(','), '*'); };
              }
            </script>
            """;
        var document = Load($$"""
            <iframe sandbox="allow-scripts" srcdoc="{{System.Net.WebUtility.HtmlEncode(frame)}}"></iframe>
            <iframe sandbox="allow-scripts" srcdoc="{{System.Net.WebUtility.HtmlEncode(frame)}}"></iframe>
            <script>
              const results = [];
              onmessage = e => { results.push(e.data); if (results.length === 2) document.title = results.sort().join('|'); };
            </script>
            """);

        var title = await WaitForTitleAsync(document);
        Assert.Equal("1,2|1,2", title);
    }

    [Fact]
    public async Task SharedWorker_CannotReceiveADataChannel()
    {
        AddScript("https://example.com/dir/shared.js", """
            onconnect = e => {
              const port = e.ports[0];
              port.onmessage = () => port.postMessage('message');
              port.onmessageerror = () => port.postMessage('messageerror');
            };
            """);
        var document = Load("""
            <script>
              const worker = new SharedWorker('shared.js');
              const channel = new RTCPeerConnection().createDataChannel('chat');
              worker.port.onmessage = e => document.title = e.data + ' ' + channel.readyState;
              worker.port.postMessage(channel, [channel]);
            </script>
            """);

        var title = await WaitForTitleAsync(document);
        Assert.Equal("messageerror closed", title);
    }

    [Theory]
    [InlineData("canvas")]
    [InlineData("'hello'")] // The canvas is only in the transfer list
    public async Task SharedWorker_CannotReceiveAnOffscreenCanvas(string message)
    {
        AddScript("https://example.com/dir/shared.js", """
            onconnect = e => {
              const port = e.ports[0];
              port.onmessage = () => port.postMessage('message');
              port.onmessageerror = () => port.postMessage('messageerror');
            };
            """);
        var document = Load($$"""
            <script>
              const worker = new SharedWorker('shared.js');
              const canvas = new OffscreenCanvas(4, 2);
              worker.port.onmessage = e => document.title = e.data + ' ' + canvas.width;
              worker.port.postMessage({{message}}, [canvas]);
            </script>
            """);

        var title = await WaitForTitleAsync(document);
        Assert.Equal("messageerror 0", title);
    }

    [Fact]
    public async Task Worker_DataUrl_HasAnOpaqueOrigin()
    {
        var document = Load("""
            <script>
              new Worker('data:text/javascript,postMessage(self.origin + " " + location.protocol)').onmessage = e => document.title = e.data;
            </script>
            """);

        var title = await WaitForTitleAsync(document);
        Assert.Equal("null data:", title);
    }

    [Theory]
    [InlineData("classic")]
    [InlineData("module")]
    public async Task Worker_DataUrl_ImportsAndFetchesCrossOriginResources(string type)
    {
        _loader.Resources["https://example.com/dir/data.txt"] = new DocumentResource("hello") { Headers = [new("Content-Type", "text/plain"), new("Access-Control-Allow-Origin", "*")] };
        _loader.Resources["https://example.com/dir/lib.js"] = new DocumentResource("self.lib = 1;") { Headers = [new("Content-Type", "text/javascript"), new("Access-Control-Allow-Origin", "*")] };
        var document = Load($$"""
            <script>
              new Worker('data:text/javascript,' + encodeURIComponent((('{{type}}' === 'classic') ? 'importScripts("https://example.com/dir/lib.js");' : 'import "https://example.com/dir/lib.js";') + 'fetch("https://example.com/dir/data.txt").then(r => r.text()).then(t => postMessage(t), e => postMessage("err " + e))'), { type: '{{type}}' }).onmessage = e => document.title = e.data;
            </script>
            """);

        var title = await WaitForTitleAsync(document);
        Assert.Equal("hello", title);
    }

    [Fact]
    public async Task Worker_FetchAndXmlHttpRequest()
    {
        AddScript("https://example.com/dir/data.txt", "hello", contentType: "text/plain");
        AddScript("https://example.com/dir/worker.js", """
            const xhr = new XMLHttpRequest();
            xhr.open('GET', 'data.txt', false);
            xhr.send();
            fetch('data.txt').then(r => r.text()).then(text => postMessage(xhr.status + ' ' + xhr.responseText + ' ' + text + ' ' + typeof xhr.responseXML));
            """);
        var document = Load("<script>new Worker('worker.js').onmessage = e => document.title = e.data;</script>");

        var title = await WaitForTitleAsync(document);
        Assert.Equal("200 hello hello undefined", title);
    }

    [Fact]
    public async Task Worker_BlobUrls_AreSharedWithTheWindow()
    {
        var document = Load("""
            <script>
              const url = URL.createObjectURL(new Blob(['onmessage = e => fetch(e.data).then(r => r.text()).then(t => postMessage(t + " " + URL.createObjectURL(new Blob(["x"])).startsWith("blob:https://example.com/")));'], { type: 'text/javascript' }));
              const worker = new Worker(url);
              worker.onmessage = e => document.title = e.data;
              worker.postMessage(URL.createObjectURL(new Blob(['from window'])));
            </script>
            """);

        var title = await WaitForTitleAsync(document);
        Assert.Equal("from window true", title);
    }

    [Fact]
    public async Task Worker_BlobUrls_AreRevokedWhenTheWorkerOfADestroyedDocumentEnds()
    {
        AddScript("https://example.com/dir/blob.js", "postMessage(URL.createObjectURL(new Blob(['hello'])));");
        var document = Load("""
            <iframe></iframe>
            <script>
              const worker = new frames[0].Worker('blob.js');
              worker.onmessage = e => document.title = e.data;
            </script>
            """);

        var url = Meziantou.Framework.WebPlatform.Urls.UrlParser.Parse(await WaitForTitleAsync(document), baseUrl: null)!;
        var store = Meziantou.Framework.WebPlatform.Dom.FileApi.BlobUrlStore.Get(document);
        Assert.NotNull(store.Resolve(url));

        // The document that created the worker is destroyed, which ends the worker: the URLs it created are revoked
        document.QuerySelector("iframe")!.Remove();
        var stopwatch = Stopwatch.StartNew();
        while (store.Resolve(url) is not null)
        {
            Assert.True(stopwatch.Elapsed < Timeout, "The blob URL of the worker is not revoked");
            await _contexts.EventLoop.RunUntilIdleAsync(TestContext.Current.CancellationToken);
            await Task.Delay(10, TestContext.Current.CancellationToken);
        }
    }

    [Fact]
    public async Task BroadcastChannel_BetweenAWindowAndAWorker()
    {
        AddScript("https://example.com/dir/worker.js", """
            const channel = new BroadcastChannel('c');
            channel.onmessage = e => channel.postMessage('worker got ' + e.data);
            postMessage('ready');
            """);
        var document = Load("""
            <script>
              const channel = new BroadcastChannel('c');
              channel.onmessage = e => document.title = e.data;
              new Worker('worker.js').onmessage = () => channel.postMessage('ping');
            </script>
            """);

        var title = await WaitForTitleAsync(document);
        Assert.Equal("worker got ping", title);
    }

    [Fact]
    public async Task Worker_TransfersBothPortsOfAChannel()
    {
        AddScript("https://example.com/dir/worker.js", """
            const channel = new MessageChannel();
            channel.port1.postMessage('queued before the transfer');
            postMessage(null, [channel.port1, channel.port2]);
            """);
        var document = Load("""
            <script>
              new Worker('worker.js').onmessage = e => {
                const [port1, port2] = e.ports;
                const received = [];
                port2.onmessage = m => { received.push(m.data); if (received.length === 2) document.title = received.join('|'); };
                port1.postMessage('after the transfer');
              };
            </script>
            """);

        var title = await WaitForTitleAsync(document);
        Assert.Equal("queued before the transfer|after the transfer", title);
    }

    [Fact]
    public async Task Worker_TransfersReadableAndWritableStreams()
    {
        AddScript("https://example.com/dir/worker.js", """
            onmessage = async e => {
              const chunks = [];
              for await (const chunk of e.data) chunks.push(chunk);
              const written = [];
              const writable = new WritableStream({
                write(chunk) { written.push(chunk); },
                close() { postMessage(chunks.join('') + '|' + written.join('')); },
              });
              postMessage(writable, [writable]);
            };
            """);
        var document = Load("""
            <script>
              const readable = new ReadableStream({
                start(controller) {
                  for (const chunk of ['a', 'b', 'c']) controller.enqueue(chunk);
                  controller.close();
                },
              });
              const worker = new Worker('worker.js');
              worker.onmessage = async e => {
                if (typeof e.data === 'string') { document.title = e.data + ' ' + lockedAfterTransfer + ' ' + e.ports.length; return; }
                const writer = e.data.getWriter();
                await writer.write('x');
                await writer.write('y');
                await writer.close();
              };
              worker.postMessage(readable, [readable]);
              const lockedAfterTransfer = readable.locked;
            </script>
            """);

        var title = await WaitForTitleAsync(document);
        Assert.Equal("abc|xy true 0", title);
    }

    [Fact]
    public async Task Worker_TransfersTransformStreamsAndPropagatesCancellation()
    {
        AddScript("https://example.com/dir/worker.js", """
            let reason;
            const source = new ReadableStream({ pull(controller) { controller.enqueue('chunk'); }, cancel(r) { reason = r; } });
            const transform = new TransformStream({ transform(chunk, controller) { controller.enqueue(chunk.toUpperCase()); } });
            onmessage = () => postMessage('canceled: ' + reason);
            postMessage({ source, transform }, [source, transform]);
            """);
        var document = Load("""
            <script>
              const worker = new Worker('worker.js');
              let result;
              worker.onmessage = async e => {
                if (typeof e.data === 'string') { document.title = result + ' ' + e.data; return; }
                const { source, transform } = e.data;
                const reader = source.getReader();
                await reader.read();
                await reader.cancel('done');
                const writer = transform.writable.getWriter();
                writer.write('abc');
                const { value } = await transform.readable.getReader().read();
                result = value;
                setTimeout(() => worker.postMessage('ping'), 10);
              };
            </script>
            """);

        var title = await WaitForTitleAsync(document);
        Assert.Equal("ABC canceled: done", title);
    }

    [Fact]
    public async Task StructuredClone_StreamsThatCannotBeTransferred_ThrowDataCloneError()
    {
        var document = Load("""
            <script>
              const results = [];
              const check = (name, fn) => { try { fn(); results.push(name + ':ok'); } catch (e) { results.push(name + ':' + e.name); } };
              const locked = new ReadableStream();
              locked.getReader();
              check('locked', () => structuredClone(locked, { transfer: [locked] }));
              check('not transferred', () => structuredClone(new WritableStream()));
              const transform = new TransformStream();
              transform.writable.getWriter();
              check('locked transform', () => structuredClone(transform, { transfer: [transform] }));
              const stream = new ReadableStream();
              const clone = structuredClone(stream, { transfer: [stream] });
              check('transferred', () => { if (!(clone instanceof ReadableStream) || !stream.locked) throw new Error(); });
              document.title = results.join(' ');
            </script>
            """);

        var title = await WaitForTitleAsync(document);
        Assert.Equal("locked:DataCloneError not transferred:DataCloneError locked transform:DataCloneError transferred:ok", title);
    }

    private void AddScript(string url, string source, params KeyValuePair<string, string>[] headers)
        => _loader.Resources[url] = new DocumentResource(source) { Headers = [new("Content-Type", "text/javascript"), .. headers] };

    [Fact]
    public async Task Worker_TrustedTypes_SinksOfTheWorker()
    {
        AddScript("https://example.com/dir/imported.js", "self.imported = (self.imported || 0) + 1;");
        AddScript("https://example.com/dir/worker.js", """
            const results = [];
            const check = (name, fn) => { try { fn(); results.push(name + ':ok'); } catch (e) { results.push(name + ':' + e.name); } };
            const policy = trustedTypes.createPolicy('p', { createScript: s => s, createScriptURL: s => s });
            check('importScripts(string)', () => importScripts('imported.js'));
            check('importScripts(trusted)', () => importScripts(policy.createScriptURL('imported.js')));
            check('setTimeout(string)', () => setTimeout('1'));
            check('setInterval(string)', () => setInterval('1'));
            check('setTimeout(trusted)', () => clearTimeout(setTimeout(policy.createScript('1'))));
            check('eval(string)', () => eval('1'));
            check('eval(trusted)', () => { if (eval(policy.createScript('1 + 1')) !== 2) throw new Error('value'); });
            check('Function(string)', () => new Function('return 1'));
            check('Worker(string)', () => new Worker('nested.js'));
            trustedTypes.createPolicy('default', { createScriptURL: (s, type, sink) => { results.push(type + '|' + sink); return s; } });
            check('importScripts(default)', () => importScripts('imported.js'));
            postMessage(results.join() + ' imported=' + self.imported);
            """, new KeyValuePair<string, string>("Content-Security-Policy", "require-trusted-types-for 'script'"));
        var document = Load("<script>new Worker('worker.js').onmessage = e => document.title = e.data;</script>");

        var title = await WaitForTitleAsync(document);
        Assert.Equal("importScripts(string):TypeError,importScripts(trusted):ok,setTimeout(string):TypeError,setInterval(string):TypeError,setTimeout(trusted):ok,eval(string):EvalError,eval(trusted):ok,Function(string):EvalError,Worker(string):TypeError,TrustedScriptURL|WorkerGlobalScope importScripts,importScripts(default):ok imported=2", title);
    }

    [Fact]
    public async Task Worker_TrustedTypes_PolicyNamesAndViolationEvents()
    {
        AddScript("https://example.com/dir/worker.js", """
            const results = [];
            self.addEventListener('securitypolicyviolation', e => {
              results.push(e.effectiveDirective + '|' + e.blockedURI + '|' + e.sample + '|' + e.disposition);
              if (results.length === 4) postMessage(results.join());
            });
            trustedTypes.createPolicy('one', {});
            try { trustedTypes.createPolicy('one', {}); } catch (e) { results.push('duplicate:' + e.name); }
            try { trustedTypes.createPolicy('two', {}); } catch (e) { results.push('name:' + e.name); }
            """, new KeyValuePair<string, string>("Content-Security-Policy", "trusted-types one"));
        var document = Load("<script>new Worker('worker.js').onmessage = e => document.title = e.data;</script>");

        var title = await WaitForTitleAsync(document);
        Assert.Equal("duplicate:TypeError,name:TypeError,trusted-types|trusted-types-policy|one|enforce,trusted-types|trusted-types-policy|two|enforce", title);
    }

    [Fact]
    public async Task Worker_TrustedTypes_ThePoliciesOfTheWindowDoNotApplyToAnHttpWorker()
    {
        AddScript("https://example.com/dir/worker.js", """
            let result = typeof trustedTypes.createPolicy + ',' + (trustedTypes.defaultPolicy === null);
            try { importScripts('data:text/javascript,self.imported = true'); result += ',imported=' + self.imported; } catch (e) { result += ',' + e.name; }
            postMessage(result);
            """);
        var document = Load("""
            <meta http-equiv="Content-Security-Policy" content="require-trusted-types-for 'script'">
            <script>
              const policy = trustedTypes.createPolicy('p', { createScriptURL: s => s });
              try { new Worker('worker.js'); } catch (e) { document.documentElement.dataset.error = e.name; }
              new Worker(policy.createScriptURL('worker.js')).onmessage = e => document.title = e.data;
            </script>
            """);

        var title = await WaitForTitleAsync(document);
        Assert.Equal("function,true,imported=true", title);
        Assert.Equal("TypeError", document.DocumentElement!.GetAttribute("data-error"));
    }

    [Fact]
    public async Task Worker_TrustedTypes_ABlobWorkerInheritsThePoliciesOfItsCreator()
    {
        var document = Load("""
            <meta http-equiv="Content-Security-Policy" content="require-trusted-types-for 'script'">
            <script>
              const policy = trustedTypes.createPolicy('p', { createScriptURL: s => s });
              const source = "let result; try { setTimeout('1'); result = 'ok'; } catch (e) { result = e.name; } postMessage(result + ',' + (trustedTypes.defaultPolicy === null));";
              const url = URL.createObjectURL(new Blob([source], { type: 'text/javascript' }));
              new Worker(policy.createScriptURL(url)).onmessage = e => document.title = e.data;
            </script>
            """);

        var title = await WaitForTitleAsync(document);
        Assert.Equal("TypeError,true", title);
    }

    [Fact]
    public async Task Worker_Fonts_LoadsAFontFace()
    {
        _loader.Resources["https://example.com/dir/font.ttf"] = new DocumentResource(TestFonts.Ahem) { Headers = [new("Content-Type", "font/ttf")] };
        AddScript("https://example.com/dir/worker.js", """
            (async () => {
              const results = [String(self.fonts), self.fonts.status, self.fonts.size];
              const events = [];
              self.fonts.onloading = () => events.push('loading');
              self.fonts.onloadingdone = e => events.push('loadingdone:' + e.fontfaces.length);

              const face = new FontFace('WorkerFont', 'url(font.ttf)');
              results.push(face.status, self.fonts.check('20px WorkerFont'));
              self.fonts.add(face);
              results.push(self.fonts.has(face), self.fonts.size, self.fonts.check('20px WorkerFont'));
              const loaded = face.load();
              results.push(face.status, self.fonts.status);
              results.push((await self.fonts.ready) === self.fonts, (await loaded) === face, face.status, self.fonts.status, self.fonts.check('20px WorkerFont'));
              results.push((await self.fonts.load('20px WorkerFont')).length);

              await new Promise(resolve => setTimeout(resolve, 0));
              results.push(events.join('+'));
              results.push(self.fonts.delete(face), self.fonts.size);
              postMessage(results.join());
            })().catch(e => postMessage('error: ' + e));
            """);
        var document = Load("<script>new Worker('worker.js').onmessage = e => document.title = e.data;</script>");

        var title = await WaitForTitleAsync(document);
        Assert.Equal("[object FontFaceSet],loaded,0,unloaded,true,true,1,false,loading,loading,true,true,loaded,loaded,true,1,loading+loadingdone:1,true,0", title);
        lock (_loader.Requests)
        {
            var request = Assert.Single(_loader.Requests, request => request.Url == "https://example.com/dir/font.ttf");
            Assert.Equal(RequestDestination.Font, request.Destination);
        }
    }

    [Fact]
    public async Task Worker_Fonts_BinaryDataAndErrors()
    {
        var data = Convert.ToBase64String(TestFonts.Ahem);
        AddScript("https://example.com/dir/worker.js", $$"""
            (async () => {
              const results = [];
              const bytes = Uint8Array.from(atob('{{data}}'), c => c.charCodeAt(0));
              const face = new FontFace('Binary', bytes.buffer);
              self.fonts.add(face);

              // The data is loaded by a task: the font face is "unloaded" until then, and the set is not loading yet
              results.push(face.status, self.fonts.status);
              await face.loaded;
              await self.fonts.ready;
              results.push(face.status, self.fonts.status);

              const missing = new FontFace('Missing', 'url(missing.ttf)');
              self.fonts.add(missing);
              const errors = new Promise(resolve => self.fonts.onloadingerror = e => resolve(e.fontfaces.length));
              try { await missing.load(); results.push('loaded'); } catch (e) { results.push(e.name); }
              results.push(missing.status, await errors, self.fonts.check('10px Missing'));

              const invalid = new FontFace('Invalid', 'url(font.ttf)', { weight: 'not a weight' });
              try { await invalid.loaded; results.push('loaded'); } catch (e) { results.push(e.name); }
              try { self.fonts.check('not a font'); } catch (e) { results.push(e.name); }
              postMessage(results.join());
            })().catch(e => postMessage('error: ' + e));
            """);
        var document = Load("<script>new Worker('worker.js').onmessage = e => document.title = e.data;</script>");

        var title = await WaitForTitleAsync(document);
        Assert.Equal("unloaded,loaded,loaded,loaded,NetworkError,error,1,false,SyntaxError,SyntaxError", title);
    }

    [Fact]
    public async Task Worker_Fonts_TheSizeOfTheDataIsLimitedWithTheFontsOfThePage()
    {
        // The first font is loaded by the page, and by the worker with the same data; the size of the other ones exceeds the limit
        var data = TestFonts.Ahem;
        AddScript("https://example.com/dir/worker.js", """
            onmessage = async e => {
              const results = [];
              for (const bytes of e.data) {
                const face = new FontFace('F', bytes);
                self.fonts.add(face);
                try { await face.loaded; } catch { }
                results.push(face.status);
              }

              postMessage(results.join());
            };
            """);
        var document = Load($$"""
            <script>
              (async () => {
                const data = Uint8Array.from(atob('{{Convert.ToBase64String(data)}}'), c => c.charCodeAt(0));
                const fonts = [0, 1, 2].map(i => { const bytes = new Uint8Array(data.length + 1); bytes.set(data); bytes[data.length] = i; return bytes; });
                const face = new FontFace('F', fonts[0]);
                document.fonts.add(face);
                await face.loaded;
                const worker = new Worker('worker.js');
                worker.onmessage = e => document.title = face.status + ':' + e.data;
                worker.postMessage(fonts);
              })();
            </script>
            """, maxFontDataLength: data.Length + 10);

        var title = await WaitForTitleAsync(document);
        Assert.Equal("loaded:loaded,error,error", title);
    }
}
