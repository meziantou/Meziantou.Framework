using System.Collections.Concurrent;
using System.Diagnostics;
using System.Security.Cryptography;
using Meziantou.Framework.JavaScriptEngine;
using Meziantou.Framework.WebPlatform.Compression;
using Meziantou.Framework.WebPlatform.Cryptography;
using Meziantou.Framework.WebPlatform.Dom;
using Meziantou.Framework.WebPlatform.JavaScript;
using Meziantou.Framework.WebPlatform.Scripting;
using Meziantou.Framework.WebPlatform.Tests.Scripting;
using Microsoft.Extensions.Time.Testing;

namespace Meziantou.Framework.WebPlatform.Tests.JavaScript;

/// <summary>End-to-end tests of the script engine of Meziantou.Framework.JavaScriptEngine: the scripts of a document run and use the DOM.</summary>
public sealed class JavaScriptScriptEngineTests : IDisposable
{
    private readonly BrowsingContextScope _contexts = new();
    private readonly FakeTimeProvider _clock = new();
    private readonly List<ScriptError> _errors = [];
    private readonly JavaScriptScriptEngine _engine = new(TestScriptEngines.DefaultOptions);
    private readonly TaskCompletionSource<RSAParameters> _endlessRsaGeneration = new();

    public void Dispose()
    {
        _endlessRsaGeneration.TrySetCanceled();
        _contexts.Dispose();
        _engine.Dispose();
    }

    /// <param name="stopTimeoutOnError">Whether the engine has no timeout anymore after the first error: the timeout is wall-clock time, so the scripts that follow the one that a test stops could exceed it too on a busy machine.</param>
    private Document Load(string html, JavaScriptScriptEngine? engine = null, DocumentLoader? loader = null, XsltOptions? xslt = null, bool stopTimeoutOnError = false)
    {
        engine ??= _engine;
        var context = _contexts.Create(new BrowsingContextOptions
        {
            ScriptEngine = engine,
            DocumentLoader = loader,
            Xslt = xslt ?? XsltOptions.Default,
            TimeProvider = _clock,
            UnhandledScriptError = (_, error) =>
            {
                _errors.Add(error);
                if (stopTimeoutOnError)
                {
                    engine.Engine.Options.Timeout = null;
                }
            },
        });

        var document = context.Navigate("https://example.com/", _ => html);
        _contexts.EventLoop.RunUntilIdle();
        return document;
    }

    [Fact]
    public void Dispose_TheEventLoopRunsItsNextTasks()
    {
        using var engine = new JavaScriptScriptEngine(TestScriptEngines.DefaultOptions);
        var document = Load("<title>a</title>", engine);

        // The event loop performs a microtask checkpoint after the task that disposes the engine, and after the next ones
        var tasks = 0;
        _contexts.EventLoop.QueueTask(engine.Dispose);
        _contexts.EventLoop.QueueTask(() =>
        {
            engine.Engine.EnqueueJob(() => document.Title = "b");
            tasks++;
        });
        _contexts.EventLoop.QueueTask(() => tasks++);
        _contexts.EventLoop.RunUntilIdle();
        Assert.Equal(2, tasks);
        Assert.Equal("a", document.Title);
        Assert.Empty(_errors);
    }

    [Fact]
    public void Dispose_TheEventLoopRunsTheDotNetMicrotasks()
    {
        using var engine = new JavaScriptScriptEngine(TestScriptEngines.DefaultOptions);
        var document = Load("<title>a</title>", engine);
        var log = new List<string>();
        var observer = new MutationObserver((records, _) => log.Add("records: " + records.Count));
        observer.Observe(document.Body!, new MutationObserverInit { ChildList = true });

        // The microtasks queued before the engine is disposed run too, in their order, and those that they queue
        _contexts.EventLoop.QueueMicrotask(() =>
        {
            log.Add("1");
            _contexts.EventLoop.QueueMicrotask(() => log.Add("3"));
        });
        document.Body!.AppendChild(document.CreateElement("p"));
        engine.Dispose();
        _contexts.EventLoop.QueueMicrotask(() => log.Add("2"));
        _contexts.EventLoop.RunUntilIdle();
        Assert.Equal(["1", "records: 1", "2", "3"], log);

        // The .NET observers are still notified
        document.Body.AppendChild(document.CreateElement("p"));
        _contexts.EventLoop.RunUntilIdle();
        Assert.Equal(["1", "records: 1", "2", "3", "records: 1"], log);
        Assert.Equal("a", document.Title);
        Assert.Empty(_errors);
    }

    [Fact]
    public void Dispose_InAMicrotask_TheNextDotNetMicrotasksRun()
    {
        using var engine = new JavaScriptScriptEngine(TestScriptEngines.DefaultOptions);
        var document = Load("<title>a</title>", engine);
        var log = new List<string>();
        _contexts.EventLoop.QueueMicrotask(engine.Dispose);
        engine.Engine.EnqueueJob(() => document.Title = "b");
        _contexts.EventLoop.QueueMicrotask(() => log.Add("1"));

        // A microtask that runs a script is skipped
        _contexts.EventLoop.QueueMicrotask(() => engine.Evaluate(document.DefaultView!, "document.title = 'c'"));
        _contexts.EventLoop.QueueMicrotask(() => log.Add("2"));
        _contexts.EventLoop.RunUntilIdle();
        Assert.Equal(["1", "2"], log);
        Assert.Equal("a", document.Title);
        Assert.Empty(_errors);
    }

    [Fact]
    public void XsltProcessor_ParametersAndIncludes()
    {
        var loader = new RecordingLoader();
        loader.Resources["https://example.com/included.xsl"] = new DocumentResource("""<xsl:stylesheet version="1.0" xmlns:xsl="http://www.w3.org/1999/XSL/Transform"><xsl:template match="item"><li><xsl:value-of select="."/></li></xsl:template></xsl:stylesheet>""") { Headers = [new("Content-Type", "text/xsl")] };
        var document = Load("""
            <body><script>
              const parser = new DOMParser();
              const stylesheet = parser.parseFromString(`<xsl:stylesheet version="1.0" xmlns:xsl="http://www.w3.org/1999/XSL/Transform">
                <xsl:include href="included.xsl"/>
                <xsl:param name="n"/><xsl:param name="b"/><xsl:param name="nodes"/>
                <xsl:template match="/"><ul data-n="{$n + 1}" data-b="{$b}" data-count="{count($nodes)}"><xsl:apply-templates select="//item"/></ul></xsl:template>
              </xsl:stylesheet>`, 'application/xml');
              const source = parser.parseFromString('<list><item>a</item><item>b</item></list>', 'application/xml');
              const processor = new XSLTProcessor();
              processor.importStylesheet(stylesheet);
              processor.setParameter(null, 'n', 41);
              processor.setParameter('', 'b', false);
              processor.setParameter('', 'nodes', [...source.querySelectorAll('item')]);
              document.body.append(processor.transformToFragment(source, document));
              document.title = [processor.getParameter('', 'n'), typeof processor.getParameter('', 'b'), document.body.lastChild.outerHTML].join('|');
            </script>
            """, loader: loader);
        Assert.Empty(_errors);
        Assert.Equal("""41|boolean|<ul data-n="42" data-b="false" data-count="2"><li>a</li><li>b</li></ul>""", document.Title);
    }

    [Fact]
    public void XsltProcessor_LimitsAndScriptTimeout()
    {
        // Two recursive calls with a counter of 40: about 10^12 calls
        const string Script = """
            <script>
              const parser = new DOMParser();
              const stylesheet = parser.parseFromString(`<xsl:stylesheet version="1.0" xmlns:xsl="http://www.w3.org/1999/XSL/Transform">
                <xsl:template match="/"><xsl:call-template name="t"><xsl:with-param name="n" select="40"/></xsl:call-template></xsl:template>
                <xsl:template name="t"><xsl:param name="n"/><xsl:if test="$n &gt; 0">
                  <xsl:call-template name="t"><xsl:with-param name="n" select="$n - 1"/></xsl:call-template>
                  <xsl:call-template name="t"><xsl:with-param name="n" select="$n - 1"/></xsl:call-template>
                </xsl:if></xsl:template>
              </xsl:stylesheet>`, 'application/xml');
              const processor = new XSLTProcessor();
              processor.importStylesheet(stylesheet);
              try { processor.transformToFragment(parser.parseFromString('<root/>', 'application/xml'), document); document.title = 'done'; } catch (e) { document.title = e.name; }
            </script>
            <script>document.title += '|next'</script>
            """;

        // The limits of the browsing context: the error of the transformation
        var document = Load(Script, xslt: new XsltOptions { MaxSteps = 10_000 });
        Assert.Equal("OperationError|next", document.Title);
        Assert.Empty(_errors);

        // Without limits, the timeout of the script engine interrupts the transformation: the script is terminated
        using var engine = new JavaScriptScriptEngine(new JavaScriptScriptEngineOptions { Timeout = TimeSpan.FromSeconds(2) });
        document = Load(Script, engine, xslt: new XsltOptions { MaxSteps = long.MaxValue, MaxOutputNodes = long.MaxValue, Timeout = null }, stopTimeoutOnError: true);
        Assert.Equal("|next", document.Title);
        Assert.NotEmpty(_errors);
    }

    [Fact(DisableParallelization = true)]
    public void XPathEvaluate_ScriptTimeout()
    {
        // Nested predicates that depend on their context node (the ones that do not are evaluated once): about 10^10 moves
        var script = "<div>" + string.Concat(Enumerable.Repeat("<p></p>", 100)) + "</div>" + """
            <script>
              try { document.evaluate('count(//*[count(ancestor::*/descendant::*[count(ancestor::*/descendant::*[count(ancestor::*/descendant::*[count(ancestor::*/descendant::*) > 0]) > 0]) > 0]) > 0])', document, null, XPathResult.NUMBER_TYPE, null); document.title = 'done'; } catch (e) { document.title = e.name; }
            </script>
            <script>document.title += '|next'</script>
            """;

        using var engine = new JavaScriptScriptEngine(new JavaScriptScriptEngineOptions { Timeout = TimeSpan.FromMilliseconds(200) });
        var document = CpuTimeBudget.Run("Evaluating an XPath expression that exceeds the script timeout", TimeSpan.FromSeconds(10), () => Load(script, engine, stopTimeoutOnError: true));
        Assert.Equal("|next", document.Title);
        Assert.NotEmpty(_errors);
    }

    // The string functions check the limits of the script: a search whose time is the product of the lengths of its arguments,
    // and a string that is longer than the memory limit
    [Theory(DisableParallelization = true)]
    [InlineData("contains(\"' + 'a'.repeat(n) + '\",\"' + 'a'.repeat(n / 4) + 'b' + 'a'.repeat(n / 4) + '\")", JsTerminationReason.Timeout)]
    [InlineData("substring-after(\"' + 'a'.repeat(n) + '\",\"' + 'a'.repeat(n / 4) + 'b' + 'a'.repeat(n / 4) + '\")", JsTerminationReason.Timeout)]
    [InlineData("string-length(concat(' + new Array(1000).fill('/html/@a').join() + '))", JsTerminationReason.MemoryLimit)]
    public void XPathEvaluate_StringFunctions_StopAtTheLimitsOfTheScript(string expression, JsTerminationReason reason)
    {
        var script = $$"""
            <html><script>
              const n = 4000000;
              document.documentElement.setAttribute('a', 'a'.repeat(100000));
              try { document.evaluate('{{expression}}', document, null, XPathResult.ANY_TYPE, null); document.title = 'done'; } catch (e) { document.title = e.name; }
            </script>
            <script>document.title += '|next'</script>
            """;

        using var engine = new JavaScriptScriptEngine(new JavaScriptScriptEngineOptions { Timeout = reason is JsTerminationReason.Timeout ? TimeSpan.FromMilliseconds(500) : null, MemoryLimit = reason is JsTerminationReason.MemoryLimit ? 128 * 1024 * 1024 : null });
        var document = CpuTimeBudget.Run("Evaluating an XPath expression that exceeds the limits of the script", TimeSpan.FromSeconds(10), () => Load(script, engine, stopTimeoutOnError: true));
        Assert.Equal("|next", document.Title);
        Assert.Equal(reason, Assert.IsType<JsTerminationException>(Assert.Single(_errors).TerminationException).Reason);
    }

    [Fact(DisableParallelization = true)]
    public void DomParser_XmlDocument_ScriptTimeout()
    {
        const string Script = """
            <script>
              try { new DOMParser().parseFromString('<r>' + '<a b="c">d</a>'.repeat(2000000) + '</r>', 'text/xml'); document.title = 'done'; } catch (e) { document.title = e.name; }
            </script>
            <script>document.title += '|next'</script>
            """;

        using var engine = new JavaScriptScriptEngine(new JavaScriptScriptEngineOptions { Timeout = TimeSpan.FromMilliseconds(200), MemoryLimit = null });
        var document = Load(Script, engine, stopTimeoutOnError: true);
        Assert.Equal("|next", document.Title);
        Assert.Equal(JsTerminationReason.Timeout, Assert.IsType<JsTerminationException>(Assert.Single(_errors).TerminationException).Reason);
    }

    [Fact]
    public void Blob_LargeParts_StopAtTheMemoryLimit()
    {
        const string Script = """
            <script>
              const b = new Blob([new Uint8Array(10 * 1024 * 1024)]);
              document.title = new Blob(Array(10).fill(b)).size;
              try { new Blob(Array(300).fill(b)); } catch (e) { document.title += '|' + (e instanceof RangeError); }
              new Blob(Array(100).fill(b));
              document.title += '|not stopped';
            </script>
            """;
        var allocated = GC.GetAllocatedBytesForCurrentThread();
        using var engine = new JavaScriptScriptEngine();
        var document = Load(Script, engine);
        Assert.Equal("104857600|true", document.Title);
        Assert.Equal(JsTerminationReason.MemoryLimit, Assert.IsType<JsTerminationException>(Assert.Single(_errors).TerminationException).Reason);
        Assert.InRange(GC.GetAllocatedBytesForCurrentThread() - allocated, 0, 256 * 1024 * 1024);
    }

    // One operation lays out a text of any length: its memory counts toward the limit while the text is laid out
    [Theory(DisableParallelization = true)]
    [InlineData("document.body.innerHTML = '<p>' + 'ab cd ef '.repeat(1600000); document.body.offsetHeight")]
    [InlineData("document.body.innerHTML = '<table><td>' + 'ab cd ef '.repeat(1600000); document.body.offsetHeight")]
    [InlineData("document.body.innerHTML = '<p dir=auto>' + 'ab \u05D0\u05D1 '.repeat(1600000); document.body.offsetHeight")]
    [InlineData("document.body.innerHTML = '<p>ab cd'.repeat(300000); document.body.offsetHeight")]
    [InlineData("document.body.innerHTML = '<pre>' + 'a\\n'.repeat(1600000); document.body.offsetHeight")]
    [InlineData("document.body.innerHTML = '<div>'.repeat(300) + 'ab cd ef '.repeat(1600000); document.body.offsetHeight")]
    [InlineData("document.body.innerHTML = '<svg><text>' + 'ab '.repeat(2000000) + '</text></svg>'; document.querySelector('text').getComputedTextLength()")]
    public void TextLayout_LongTexts_StopAtTheMemoryLimit(string script)
    {
        const long MemoryLimit = 128 * 1024 * 1024;
        using var engine = new JavaScriptScriptEngine(new JavaScriptScriptEngineOptions { MemoryLimit = MemoryLimit, Timeout = null });
        var allocated = GC.GetTotalAllocatedBytes();
        var document = Load("<!DOCTYPE html><body><script>document.title = 'started';" + script + "; document.title = 'done'</script><script>document.title += '|next'</script>", engine);
        Assert.Equal("started|next", document.Title);
        Assert.Equal(JsTerminationReason.MemoryLimit, Assert.IsType<JsTerminationException>(Assert.Single(_errors).TerminationException).Reason);

        // (the allocations of the tests that run at the same time count too)
        Assert.InRange(GC.GetTotalAllocatedBytes() - allocated, 0, 3 * MemoryLimit);
    }

    [Theory]
    [InlineData("document.body.innerHTML = '<div>'.repeat(300) + 'ab cd ef '.repeat(20000); document.body.offsetHeight")]
    [InlineData("document.body.innerHTML = '<p>ab cd'.repeat(5000); document.body.offsetHeight")]
    public void TextLayout_TextsUnderTheMemoryLimit_AreLaidOut(string script)
    {
        using var engine = new JavaScriptScriptEngine(new JavaScriptScriptEngineOptions { MemoryLimit = 128 * 1024 * 1024, Timeout = null });
        var document = Load("<!DOCTYPE html><body><script>" + script + "; document.title = 'done'</script>", engine);
        Assert.Empty(_errors);
        Assert.Equal("done", document.Title);
    }

    [Fact]
    public void Documentation_Random()
    {
        #region WebPlatform_Random
        static string GetRandomValues(int seed)
        {
            using var engine = new JavaScriptScriptEngine();
            using var context = new BrowsingContext(new BrowsingContextOptions
            {
                ScriptEngine = engine,
                Random = new Random(seed), // CSS random(), Math.random()... but not the cryptography APIs
            });

            var document = context.Navigate("https://example.com/", _ => """
                <style>#box { width: random(10px, 100px) }</style>
                <div id=box></div>
                <script>document.title = Math.random();</script>
                """);
            context.EventLoop.RunUntilIdle();
            return document.Title + " " + context.Window.GetComputedStyle(document.GetElementById("box")!).Width;
        }

        // The same seed gives the same values on every run
        Assert.Equal(GetRandomValues(42), GetRandomValues(42));
        #endregion

        Assert.NotEqual(GetRandomValues(42), GetRandomValues(43));
    }

#pragma warning disable CA5394 // The generators are seeded to check the values, not used for security
    [Fact]
    public void Random_SynchronizedRandomUsesSequenceOfGenerator()
    {
        Assert.Same(Random.Shared, Infra.SynchronizedRandom.Get(null));
        Assert.Same(Random.Shared, Infra.SynchronizedRandom.Get(Random.Shared));

        var random = new Random(42);
        var synchronized = Infra.SynchronizedRandom.Get(random);
        Assert.Same(synchronized, Infra.SynchronizedRandom.Get(random));
        Assert.Same(synchronized, Infra.SynchronizedRandom.Get(synchronized));

        var expected = new Random(42);
        Assert.Equal(expected.NextDouble(), synchronized.NextDouble());
        Assert.Equal(expected.Next(), synchronized.Next());
        Assert.Equal(expected.Next(10), synchronized.Next(10));
        Assert.Equal(expected.Next(5, 50), synchronized.Next(5, 50));
        Assert.Equal(expected.NextInt64(), synchronized.NextInt64());
        Assert.Equal(expected.NextInt64(10), synchronized.NextInt64(10));
        Assert.Equal(expected.NextInt64(5, 50), synchronized.NextInt64(5, 50));
        Assert.Equal(expected.NextSingle(), synchronized.NextSingle());

        var expectedBytes = new byte[16];
        var bytes = new byte[16];
        expected.NextBytes(expectedBytes);
        synchronized.NextBytes(bytes);
        Assert.Equal(expectedBytes, bytes);
        expected.NextBytes(expectedBytes.AsSpan());
        synchronized.NextBytes(bytes.AsSpan());
        Assert.Equal(expectedBytes, bytes);
    }

    [Fact]
    public void Random_SynchronizedRandomIsThreadSafe()
    {
        const int ThreadCount = 8;
        const int ValuesPerThread = 10_000;
        var synchronized = Infra.SynchronizedRandom.Get(new Random(42));
        var values = new ConcurrentBag<double>();
        Parallel.For(0, ThreadCount, new ParallelOptions { MaxDegreeOfParallelism = ThreadCount }, _ =>
        {
            for (var i = 0; i < ValuesPerThread; i++)
            {
                values.Add(synchronized.NextDouble());
            }
        });

        // Without the lock, the state of System.Random gets corrupted and the values are no longer the ones of the sequence
        var expected = new Random(42);
        var sequence = Enumerable.Range(0, ThreadCount * ValuesPerThread).Select(_ => expected.NextDouble()).Order().ToArray();
        Assert.Equal(sequence, values.Order().ToArray());
    }
#pragma warning restore CA5394

    [Fact]
    public void Random_ShadowRealmUsesGeneratorOfBrowsingContext()
    {
        string GetValues(int seed)
        {
            var context = _contexts.Create(new BrowsingContextOptions { ScriptEngine = _engine, Random = new Random(seed) });
            var document = context.Navigate("https://example.com/", _ => "<script>document.title = new ShadowRealm().evaluate('Math.random()');</script>");
            _contexts.EventLoop.RunUntilIdle();
            Assert.StartsWith("0.", document.Title, StringComparison.Ordinal);
            return document.Title;
        }

        Assert.Equal(GetValues(42), GetValues(42));
        Assert.NotEqual(GetValues(42), GetValues(43));
    }

    [Fact]
    public async Task AtomicsWait_OnlyTheWorkersCanBlock()
    {
        // The windows only have shared memory when they are cross-origin isolated
        var context = _contexts.Create(new BrowsingContextOptions { ScriptEngine = _engine, UnhandledScriptError = (_, error) => _errors.Add(error) });
        var document = context.Navigate("https://example.com/", _ => new DocumentResource("""
            <script>
              const source = `
                let result;
                try { result = Atomics.wait(new Int32Array(new SharedArrayBuffer(4)), 0, 1); } catch (e) { result = e.name; }`;
              const run = new Function(source + '; return result;');
              const worker = new Worker(URL.createObjectURL(new Blob([source + '; postMessage(result);'], { type: 'text/javascript' })));
              worker.onmessage = e => document.title = run() + '|' + e.data;
            </script>
            """)
        {
            Headers = [new("Content-Type", "text/html"), new("Cross-Origin-Opener-Policy", "same-origin"), new("Cross-Origin-Embedder-Policy", "require-corp")],
        });
        var stopwatch = Stopwatch.StartNew();
        while (document.Title.Length == 0 && stopwatch.Elapsed < TimeSpan.FromSeconds(30))
        {
            await Task.Delay(1, TestContext.Current.CancellationToken);
            await _contexts.EventLoop.RunUntilIdleAsync(TestContext.Current.CancellationToken);
        }

        Assert.Empty(_errors);
        Assert.Equal("TypeError|not-equal", document.Title);
    }

    [Fact]
    public void FullscreenEventHandlerContentAttributes()
    {
        var document = Load("""
            <div id=target onfullscreenchange="log.push(event.type)" onfullscreenerror="log.push(event.type)"></div>
            <script>
              const log = [];
              target.dispatchEvent(new Event('fullscreenchange'));
              target.dispatchEvent(new Event('fullscreenerror'));
              document.title = log.join() + ' ' + typeof target.onfullscreenchange;
            </script>
            """);
        Assert.Empty(_errors);
        Assert.Equal("fullscreenchange,fullscreenerror function", document.Title);
    }

    [Fact]
    public async Task Random_WorkersUseGeneratorOfBrowsingContext()
    {
        async Task<string[]> RunAsync(int seed)
        {
            var context = _contexts.Create(new BrowsingContextOptions
            {
                ScriptEngine = _engine,
                Random = new Random(seed),
                UnhandledScriptError = (_, error) =>
                {
                    lock (_errors)
                    {
                        _errors.Add(error);
                    }
                },
            });

            // The window draws its value once the worker sent its own: the order of the values is deterministic
            var document = context.Navigate("https://example.com/", _ => """
                <script>
                  const source = 'postMessage([Math.random(), crypto.getRandomValues(new Uint32Array(4)).join(), crypto.randomUUID()])';
                  const worker = new Worker(URL.createObjectURL(new Blob([source], { type: 'text/javascript' })));
                  worker.onmessage = e => document.title = [Math.random(), ...e.data].join('|');
                </script>
                """);

            var stopwatch = Stopwatch.StartNew();
            await _contexts.EventLoop.RunUntilIdleAsync(TestContext.Current.CancellationToken);
            while (document.Title.Length == 0 && stopwatch.Elapsed < TimeSpan.FromSeconds(30))
            {
                await Task.Delay(1, TestContext.Current.CancellationToken);
                await _contexts.EventLoop.RunUntilIdleAsync(TestContext.Current.CancellationToken);
            }

            lock (_errors)
            {
                Assert.Empty(_errors);
            }

            return document.Title.Split('|');
        }

        var first = await RunAsync(42);
        var second = await RunAsync(42);
        Assert.Equal(4, first.Length);

        // Math.random() of the window and of the worker use the generator; the cryptography APIs do not
        Assert.Equal(first[0], second[0]);
        Assert.Equal(first[1], second[1]);
        Assert.NotEqual(first[2], second[2]);
        Assert.NotEqual(first[3], second[3]);
    }

    [Fact]
    public async Task ReadmeExample_ExecuteScripts()
    {
        #region WebPlatformJavaScript_ExecuteScripts
        using var engine = new JavaScriptScriptEngine(new JavaScriptScriptEngineOptions
        {
            Timeout = TimeSpan.FromSeconds(5), // per script or callback
        });

        using var context = new BrowsingContext(new BrowsingContextOptions
        {
            ScriptEngine = engine,
            DocumentLoader = DocumentLoader.Create(), // optional: external scripts, modules, fetch, XMLHttpRequest, WebSocket, EventSource...
            UnhandledScriptError = (_, error) => Console.Error.WriteLine(error),
            ConsoleMessage = (_, message) => Console.WriteLine(message.Text), // console.log(), console.count()...
        });

        var document = await context.NavigateAsync("https://example.com/", _ => """
            <title>Example</title>
            <ul id=list></ul>
            <script>
              setTimeout(() => document.getElementById('list').innerHTML = '<li>a<li>b', 100);
            </script>
            """);

        // Run the tasks and the timers until there is nothing left
        do { await context.EventLoop.RunUntilIdleAsync(); } while (await context.EventLoop.WaitForNextTimerAsync());

        Assert.Equal("<li>a</li><li>b</li>", document.GetElementById("list")!.InnerHtml);

        // Evaluate code in the realm of a window
        var title = engine.Evaluate(context.Window, "document.title");
        Assert.Equal("Example", title.AsString());
        #endregion
    }

    [Fact]
    public void RecursionLimit_Null_UnboundedRecursionThrowsARangeError()
    {
        // Without a time limit: on a loaded machine, the script can exceed the default one before the recursion limit
        using var engine = new JavaScriptScriptEngine(new JavaScriptScriptEngineOptions { RecursionLimit = null, MemoryLimit = null, Timeout = null });
        var document = Load("<script>try { (function f() { 1 + f(); })(); } catch (e) { document.title = e.constructor.name; }</script>", engine);
        Assert.Equal("RangeError", document.Title);
        Assert.Empty(_errors);
    }

    [Fact]
    public void Evaluate_RunsCodeInTheRealmOfAWindow()
    {
        var document = Load("<script>var x = 40;</script>");
        Assert.Equal(42, _engine.Evaluate(document.DefaultView!, "x + 2").AsNumber());
        Assert.Empty(_errors);
    }

    [Fact]
    public void Evaluate_PreparedScript_RunsInEachRealm()
    {
        var script = JsPreparedScript.Parse("typeof marker === 'undefined' ? (globalThis.marker = location.href) : 'again'");
        var first = Load("<p>a");
        var second = Load("<p>b");

        Assert.Equal("https://example.com/", _engine.Evaluate(first.DefaultView!, script).AsString());
        Assert.Equal("again", _engine.Evaluate(first.DefaultView!, script).AsString());
        Assert.Equal("https://example.com/", _engine.Evaluate(second.DefaultView!, script).AsString());
    }

    [Fact]
    public void Evaluate_IsNotRestrictedByTheContentSecurityPolicy()
    {
        var document = Load("<meta http-equiv=Content-Security-Policy content=\"script-src 'unsafe-inline'\"><script>try { eval('1'); document.title = 'allowed'; } catch (e) { document.title = e.name; }</script>");
        var function = _engine.Evaluate(document.DefaultView!, "(code) => eval(code)");

        Assert.Equal("EvalError", document.Title);
        Assert.Equal(3, _engine.Evaluate(document.DefaultView!, "eval('1 + 2')").AsNumber());
        Assert.Equal(4, _engine.Call(document.DefaultView!, function, JsValue.Undefined, "2 + 2").AsNumber());
        _errors.Clear();
    }

    [Fact]
    public void ToJsValueAndFromJsValue_ConvertThePlatformObjects()
    {
        var document = Load("<p id=a>text</p>");
        var window = document.DefaultView!;
        var paragraph = document.GetElementById("a")!;

        var wrapper = _engine.ToJsValue(window, paragraph);
        var function = _engine.Evaluate(window, "(e, s) => e.textContent + ':' + s + ':' + (e === document.getElementById('a'))");
        var result = _engine.Engine.Call(function, JsValue.Undefined, [wrapper, _engine.ToJsValue(window, "x")]);

        Assert.Equal("text:x:true", result.AsString());
        Assert.Same(paragraph, _engine.FromJsValue(window, _engine.Evaluate(window, "document.getElementById('a')")));
        Assert.Same(window, _engine.FromJsValue(window, _engine.Evaluate(window, "window")));
        Assert.Equal("s", _engine.FromJsValue(window, _engine.Evaluate(window, "'s'")));
        Assert.Null(_engine.FromJsValue(window, JsValue.Undefined));
        Assert.Null(_engine.FromJsValue(window, JsValue.Null));
    }

    [Fact]
    public void UserPromptHandler_ShowsTheSimpleDialogs()
    {
        var prompts = new List<string>();
        var context = _contexts.Create(new BrowsingContextOptions
        {
            ScriptEngine = _engine,
            UnhandledScriptError = (_, error) => _errors.Add(error),
            UserPromptHandler = (_, prompt) =>
            {
                prompts.Add($"{prompt.Type}:{prompt.Message}:{prompt.DefaultValue}");
                return prompt.Type switch
                {
                    UserPromptType.Confirm => UserPromptResult.Accept(),
                    UserPromptType.Prompt when prompt.Message == "name?" => UserPromptResult.Accept("Ada"),
                    UserPromptType.Prompt when prompt.Message == "default?" => UserPromptResult.Accept(),
                    _ => UserPromptResult.Dismiss,
                };
            },
        });

        var document = context.Navigate("https://example.com/", _ => """
            <script>
              alert('hello\r\nworld');
              document.title = [confirm('sure?'), prompt('name?', 'x'), prompt('default?', 'd'), prompt('cancel?')].join();
            </script>
            """);
        _contexts.EventLoop.RunUntilIdle();

        Assert.Equal("true,Ada,d,", document.Title);
        Assert.Equal(["Alert:hello\nworld:", "Confirm:sure?:", "Prompt:name?:x", "Prompt:default?:d", "Prompt:cancel?:"], prompts);
        Assert.Empty(_errors);
    }

    [Fact]
    public void Bindings_AnInternalErrorDoesNotTellItsDetailsToTheScript()
    {
        var context = _contexts.Create(new BrowsingContextOptions
        {
            ScriptEngine = _engine,
            UserPromptHandler = (_, _) => throw new InvalidOperationException("C:\\Users\\name\\secret.txt"),
            UnhandledScriptError = (_, error) => _errors.Add(error),
        });

        var document = context.Navigate("https://example.com/", _ => """
            <script>
              try {
                alert('a');
              } catch (e) {
                document.title = e.name + ': ' + e.message + ' ' + e.stack.includes('secret');
              }
            </script>
            """);
        _contexts.EventLoop.RunUntilIdle();

        Assert.Equal("Error: An internal error occurred false", document.Title);
    }

    [Fact]
    public void UserPromptHandler_WithoutHandler_ConfirmReturnsFalseAndPromptReturnsNull()
    {
        var document = Load("<script>alert('a'); document.title = [confirm('b'), prompt('c') === null].join();</script>");

        Assert.Equal("false,true", document.Title);
        Assert.Empty(_errors);
    }

    [Fact]
    public void UserPromptHandler_BeforeUnload_CancelsTheNavigationWhenDismissed()
    {
        const string Page = "<style>body { margin: 0 } button { width: 100px; height: 50px }</style><button>x</button><script>addEventListener('beforeunload', e => e.preventDefault());</script>";
        var prompts = new List<UserPromptType>();
        var accept = false;
        var loader = new RecordingLoader();
        loader.Resources["https://example.com/next"] = new DocumentResource("<p>next");
        var context = _contexts.Create(new BrowsingContextOptions
        {
            ScriptEngine = _engine,
            DocumentLoader = loader,
            TimeProvider = _clock,
            UnhandledScriptError = (_, error) => _errors.Add(error),
            UserPromptHandler = (_, prompt) =>
            {
                prompts.Add(prompt.Type);
                return accept ? UserPromptResult.Accept() : UserPromptResult.Dismiss;
            },
        });

        // Without sticky activation, the document cannot prevent the unloading
        context.Navigate("https://example.com/", _ => Page);
        _contexts.EventLoop.RunUntilIdle();
        _engine.Evaluate(context.Window, "location.href = 'next'");
        _contexts.EventLoop.RunUntilIdle();
        Assert.Empty(prompts);
        Assert.Equal("https://example.com/next", context.Document.Url);

        var document = context.Navigate("https://example.com/", _ => Page);
        _contexts.EventLoop.RunUntilIdle();
        context.Input.Mouse.Move(10, 10);
        context.Input.Mouse.Down();
        context.Input.Mouse.Up();

        _engine.Evaluate(context.Window, "location.href = 'next'");
        _contexts.EventLoop.RunUntilIdle();
        Assert.Equal([UserPromptType.BeforeUnload], prompts);
        Assert.Same(document, context.Document);

        accept = true;
        _engine.Evaluate(context.Window, "location.href = 'next'");
        _contexts.EventLoop.RunUntilIdle();
        Assert.Equal([UserPromptType.BeforeUnload, UserPromptType.BeforeUnload], prompts);
        Assert.Equal("https://example.com/next", context.Document.Url);
        Assert.Empty(_errors);
    }

    [Fact]
    public void Timeout_StopsTheScript()
    {
        using var engine = new JavaScriptScriptEngine(new JavaScriptScriptEngineOptions { Timeout = TimeSpan.FromMilliseconds(100) });
        var document = Load("<script>while (true) {}</script><script>document.title = 'next'</script>", engine, stopTimeoutOnError: true);
        Assert.Equal("next", document.Title);
        Assert.NotEmpty(_errors);
    }

    [Fact]
    public void Bindings_RecordsAreConvertedInLinearTime()
    {
        // The search of each key in the previous ones took more than 30 s for this record
        using var engine = new JavaScriptScriptEngine(new JavaScriptScriptEngineOptions { Timeout = null });
        var document = CpuTimeBudget.Run("Converting a record", TimeSpan.FromSeconds(15), () => Load("""
            <script>
              const init = {};
              for (let i = 0; i < 160000; i++) init['k' + i] = i;
              const params = new URLSearchParams(init);
              document.title = params.size + ':' + params.get('k159999');
            </script>
            """, engine));
        Assert.Empty(_errors);
        Assert.Equal("160000:159999", document.Title);
    }

    [Fact]
    public void Bindings_RecordsKeepTheLastValueOfADuplicateKeyAtItsFirstPosition()
    {
        // The two lone surrogates are the same USVString
        var document = Load(@"<script>document.title = [...new URLSearchParams({ a: 1, '\uD800': 2, b: 3, '\uDC00': 4, c: 5 })].join('|')</script>");
        Assert.Empty(_errors);
        Assert.Equal("a,1|\uFFFD,4|b,3|c,5", document.Title);
    }

    [Fact(DisableParallelization = true)]
    public void Bindings_PropertyIndexedKeyframesAreMergedInLinearTime()
    {
        // Each value has its own offset: a keyframe is created for each of them
        // The script has no time limit: it is wall-clock time, which a loaded CI runner exceeds. It has no memory limit either:
        // the keyframes take more than the default one
        using var engine = new JavaScriptScriptEngine(new JavaScriptScriptEngineOptions { Timeout = null, MemoryLimit = null });
        var document = CpuTimeBudget.Run("Merging property-indexed keyframes", TimeSpan.FromSeconds(15), () => Load("""
            <div id=target></div>
            <script>
              const values = Array.from({ length: 300000 }, (_, i) => i % 2 ? '0' : '1');
              const effect = new KeyframeEffect(document.getElementById('target'), { opacity: values, color: ['red', 'blue'] });
              document.title = 'done';
            </script>
            """, engine));
        Assert.Empty(_errors);
        Assert.Equal("done", document.Title);
    }

    [Fact]
    public void MaxStatements_StopsTheScript()
    {
        using var engine = new JavaScriptScriptEngine(new JavaScriptScriptEngineOptions { Timeout = TestScriptEngines.DefaultTimeout, MaxStatements = 1000 });
        var document = Load("<script>function f(n) { return n < 2 ? n : f(n - 1) + f(n - 2); } f(40);</script><script>document.title = 'next'</script>", engine);
        Assert.Equal("next", document.Title);
        Assert.NotEmpty(_errors);
    }

    [Fact]
    public void Errors_AreLocatedInTheDocument()
    {
        var document = Load("""
            <script>
              var a = 1;
              null.x;
            </script>
            <script>
              var = 1;
            </script>
            <div onclick="undefinedFunction()"></div>
            <script>document.querySelector('div').click();</script>
            """);
        Assert.Equal(3, _errors.Count);
        Assert.Equal(("TypeError", "https://example.com/", 3), (TestScriptEngines.GetErrorName(_errors[0]), _errors[0].Filename, _errors[0].LineNumber));
        Assert.Equal(("SyntaxError", "https://example.com/", 6), (TestScriptEngines.GetErrorName(_errors[1]), _errors[1].Filename, _errors[1].LineNumber));
        Assert.Equal(("ReferenceError", "https://example.com/"), (TestScriptEngines.GetErrorName(_errors[2]), _errors[2].Filename));
        Assert.NotNull(document.Body);
    }

    [Theory]
    [InlineData("}, z: document.title = 'outside', y: function() {")]
    [InlineData("} }.onclick, document.title = 'outside', { onclick: function onclick(event) {")]
    [InlineData("} }.onclick; }), document.title = 'outside', (function () { return { onclick: function onclick(event) {")]
    [InlineData("}.name, y: function() {")]
    [InlineData("}")]
    [InlineData("{")]
    public void EventHandlerAttribute_BodyThatClosesTheFunction_IsNull(string body)
    {
        var document = Load($$"""
            <title>initial</title>
            <button onclick="{{body}}"></button>
            <script>
              const button = document.querySelector('button');
              window.result = button.onclick === null && button.onclick === null;
              button.click();
            </script>
            """);
        Assert.Equal("initial", document.Title);
        Assert.True(_engine.Evaluate(document.DefaultView!, "result").AsBoolean());
        Assert.Equal("SyntaxError", TestScriptEngines.GetErrorName(Assert.Single(_errors)));
    }

    [Theory]
    [InlineData("document.title = 'done'; // comment")]
    [InlineData("--> comment\ndocument.title = 'done'")]
    [InlineData("document.title = 'done'; const f = function () { return '}' + `}` + /}/.source }; return { f }")]
    public void EventHandlerAttribute_BodyWithCommentsAndBraces(string body)
    {
        var document = Load($$"""
            <button onclick="{{body}}"></button>
            <script>document.querySelector('button').click();</script>
            """);
        Assert.Empty(_errors);
        Assert.Equal("done", document.Title);
    }

    [Fact]
    public void Callbacks_DoNotRunTheTrapsOfTheProxies()
    {
        using var engine = new JavaScriptScriptEngine(new JavaScriptScriptEngineOptions { Timeout = TestScriptEngines.DefaultTimeout });
        var document = Load("""
            <p id=target></p>
            <script>
              window.traps = 0;
              window.calls = [];
              const handler = { getPrototypeOf() { traps++; return endless; } };
              const endless = new Proxy(function () { calls.push('function'); }, handler);
              const target = document.querySelector('#target');
              // The chain of an ordinary object, and of an ordinary function, goes through the proxy too
              const listener = Object.create(endless, { handleEvent: { value() { calls.push('object'); } } });
              const inherited = Object.setPrototypeOf(function () { calls.push('inherited'); }, endless);
              setTimeout(endless, 0);
              target.addEventListener('test', endless);
              target.addEventListener('test', new Proxy({ handleEvent() { calls.push('proxy'); } }, handler));
              target.addEventListener('test', listener);
              target.addEventListener('test', inherited);
              target.onclick = endless;
              new MutationObserver(endless).observe(target, { attributes: true });
              target.setAttribute('a', 'b');
              target.dispatchEvent(new Event('test'));
              target.click();
              document.createTreeWalker(target, NodeFilter.SHOW_ALL, new Proxy({ acceptNode() { return 1; } }, handler)).nextNode();
              setTimeout(() => { document.title = traps + ':' + calls.join(); }, 1);
            </script>
            """, engine);
        _clock.Advance(TimeSpan.FromMilliseconds(10));
        _contexts.EventLoop.RunUntilIdle();
        Assert.Empty(_errors);
        Assert.Equal("0:function,proxy,object,inherited,function,function,function", document.Title);
    }

    [Fact]
    public void Callbacks_AssociatedRealmIsTheRealmThatCreatedTheObject()
    {
        // The error of a listener is reported to the global object of its associated realm
        var document = Load("""
            <iframe></iframe>
            <script>
              const frame = document.querySelector('iframe').contentWindow;
              const names = [];
              window.onerror = message => { names.push('top ' + message); return true; };
              frame.onerror = message => { names.push('frame ' + message); return true; };
              const target = new EventTarget();
              const listen = listener => target.addEventListener('test', listener);
              const fail = name => Object.setPrototypeOf(() => { throw name; }, null);
              const frameFail = name => frame.Object.setPrototypeOf(new frame.Function(`throw '${name}'`), null);
              listen(fail(1));
              listen(frameFail(2));
              listen(new Proxy(frameFail(3), {}));
              listen(new frame.Proxy(fail(4), {}));
              listen(Object.setPrototypeOf(fail(5), frame.Function.prototype));
              const revoked = frame.Proxy.revocable(() => {}, {});
              revoked.revoke();
              listen(revoked.proxy);
              target.dispatchEvent(new Event('test'));
              document.title = names.map(name => name.slice(0, 11)).join();
            </script>
            """);
        Assert.Empty(_errors);
        Assert.Equal("top 1,frame 2,top 3,frame 4,top 5,frame TypeE", document.Title);
    }

    [Fact]
    public void Constructors_PrototypeComesFromTheRealmOfTheTargetOfTheNewTarget()
    {
        // GetFunctionRealm goes through the bound functions and the proxies, in any order
        var document = Load("""
            <iframe></iframe>
            <script>
              const frame = document.querySelector('iframe').contentWindow;
              const newTarget = wrap => {
                const target = new frame.Function();
                target.prototype = null;
                return wrap(target);
              };
              const bind = f => Function.prototype.bind.call(f);
              const proxy = f => new Proxy(f, {});
              const results = [];
              for (const wrap of [f => f, bind, proxy, f => proxy(bind(f)), f => bind(proxy(f)), f => proxy(bind(proxy(bind(f)))), f => bind(Object.setPrototypeOf(f, null))]) {
                const event = Reflect.construct(Event, ['a'], newTarget(wrap));
                results.push(Object.getPrototypeOf(event) === frame.Event.prototype);
              }
              document.title = results.join();
            </script>
            """);
        Assert.Empty(_errors);
        Assert.Equal("true,true,true,true,true,true,true", document.Title);
    }

    [Fact]
    public void ScriptCache_ScriptsAreParsedOncePerProcess()
    {
        const string DocumentUrl = "https://script-cache.example/";
        const string Html = """
            <button onclick="document.title += ' click'"></button>
            <script>
              document.title = 'loaded';
              null.x;
            </script>
            <script>document.querySelector('button').click();</script>
            """;
        var cache = new JavaScriptScriptCache();
        var parsed = new ConcurrentQueue<string>();
        using var listener = new ActivityListener
        {
            ShouldListenTo = source => source.Name == JsEngineTelemetry.ActivitySourceName,
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
            ActivityStopped = activity =>
            {
                if (activity.OperationName == "js.parse" && Equals(activity.GetTagItem("js.source.url"), DocumentUrl))
                {
                    parsed.Enqueue(activity.OperationName);
                }
            },
        };
        ActivitySource.AddActivityListener(listener);

        for (var i = 0; i < 2; i++)
        {
            // Each document has its own engine, as in ScriptBenchmarks
            using var engine = new JavaScriptScriptEngine(new JavaScriptScriptEngineOptions { Timeout = TestScriptEngines.DefaultTimeout, ScriptCache = cache });
            var context = _contexts.Create(new BrowsingContextOptions { ScriptEngine = engine, UnhandledScriptError = (_, error) => _errors.Add(error) });
            var document = context.Navigate(DocumentUrl, _ => Html);
            context.EventLoop.RunUntilIdle();

            Assert.Equal("loaded click", document.Title);
        }

        // The two inline scripts and the event handler are parsed for the first document only
        Assert.Equal(3, parsed.Count);
        Assert.Equal(3, cache.Count);

        // The errors of the cached scripts are located in their document
        Assert.Equal(2, _errors.Count);
        Assert.All(_errors, error => Assert.Equal(("TypeError", DocumentUrl, 4), (TestScriptEngines.GetErrorName(error), error.Filename, error.LineNumber)));
    }

    [Fact]
    public void ScriptCache_SameScriptTwiceInARealm_TaggedTemplatesAreNewSites()
    {
        var document = Load("""
            <script>
              function tag(strings) { return strings; }
              var sites = [];
              for (let i = 0; i < 3; i++) {
                const script = document.createElement('script');
                script.textContent = 'sites.push(tag`x`)';
                document.documentElement.append(script);
              }

              document.title = String(sites.length) + ' ' + (sites[0] === sites[1]) + ' ' + (sites[1] === sites[2]);
            </script>
            """);
        Assert.Equal("3 false false", document.Title);
        Assert.Empty(_errors);
    }

    [Fact]
    public void ScriptCache_SharedByTheEngines()
    {
        #region WebPlatformJavaScript_ScriptCache
        // The engines that share a cache parse each script once: the default cache is JavaScriptScriptCache.Shared
        var cache = new JavaScriptScriptCache(capacity: 1_000_000); // characters of source text
        for (var i = 0; i < 3; i++)
        {
            using var engine = new JavaScriptScriptEngine(new JavaScriptScriptEngineOptions { ScriptCache = cache });
            using var context = new BrowsingContext(new BrowsingContextOptions { ScriptEngine = engine });
            var document = context.Navigate("https://example.com/", _ => "<script>document.title = 'loaded'</script>");
            context.EventLoop.RunUntilIdle();
            Assert.Equal("loaded", document.Title);
        }

        Assert.Equal(1, cache.Count);
        #endregion
    }

    [Fact]
    public void ScriptCache_SharesTheModulesOfTheEngines()
    {
        var cache = new JavaScriptScriptCache(capacity: 1_000_000);
        const string Code = "globalThis.runs = (globalThis.runs ?? 0) + 1; document.title = 'module ' + runs;";
        for (var i = 0; i < 3; i++)
        {
            using var engine = new JavaScriptScriptEngine(new JavaScriptScriptEngineOptions { Timeout = TestScriptEngines.DefaultTimeout, ScriptCache = cache });
            using var context = new BrowsingContext(new BrowsingContextOptions { ScriptEngine = engine });

            // Each module script is a new module record, evaluated in its document
            var document = context.Navigate("https://example.com/", _ => $"<script type=module>{Code}</script><script type=module>{Code}</script><script>{Code}</script>");
            context.EventLoop.RunUntilIdle();
            Assert.Equal("module 3", document.Title);
        }

        // The position of a script in its document is part of its key: the engines share 3 entries
        Assert.Equal(3, cache.Count);
    }

    [Fact]
    public void ScriptCache_Null_ScriptsRun()
    {
        using var engine = new JavaScriptScriptEngine(new JavaScriptScriptEngineOptions { Timeout = TestScriptEngines.DefaultTimeout, ScriptCache = null });
        var document = Load("<script>document.title = 'loaded'</script>", engine);
        Assert.Equal("loaded", document.Title);
        Assert.Empty(_errors);
    }

    [Fact]
    public void ScriptCache_Capacity_RemovesTheLeastRecentlyUsedScripts()
    {
        var cache = new JavaScriptScriptCache(capacity: 100);
        var a = new string('a', 40);
        var b = new string('b', 40);
        var c = new string('c', 40);
        cache.Add(a, url: null, 0, 0, -1, JsPreparedScript.Parse(a));
        cache.Add(b, url: null, 0, 0, -1, JsPreparedScript.Parse(b));
        Assert.True(cache.TryGet(a, url: null, 0, 0, -1, out _));
        cache.Add(c, url: null, 0, 0, -1, JsPreparedScript.Parse(c));

        Assert.Equal(2, cache.Count);
        Assert.Equal(80, cache.Size);
        Assert.True(cache.TryGet(a, url: null, 0, 0, -1, out _));
        Assert.False(cache.TryGet(b, url: null, 0, 0, -1, out _));
        Assert.True(cache.TryGet(c, url: null, 0, 0, -1, out _));

        // The position is part of the key, and a script larger than the capacity is not cached
        Assert.False(cache.TryGet(a, url: null, 1, 0, -1, out _));
        cache.Add(new string('d', 101), url: null, 0, 0, -1, JsPreparedScript.Parse("d"));
        Assert.Equal(2, cache.Count);

        cache.Clear();
        Assert.Equal(0, cache.Count);
        Assert.Equal(0, cache.Size);
    }

    [Fact]
    public void Microtasks_RunAfterTheScript()
    {
        var document = Load("""
            <script>
              const log = [];
              Promise.resolve().then(() => log.push('promise'));
              queueMicrotask(() => log.push('microtask'));
              log.push('script');
              setTimeout(() => document.title = log.join(), 0);
            </script>
            """);
        Assert.Equal("script,promise,microtask", document.Title);
        Assert.Empty(_errors);
    }

    [Fact]
    public void UnhandledRejections_AreReported()
    {
        var document = Load("""
            <script>
              window.onunhandledrejection = e => document.title = 'unhandled ' + e.reason.message;
              Promise.reject(new Error('boom'));
            </script>
            """);
        Assert.Equal("unhandled boom", document.Title);
    }

    [Fact]
    public void UnhandledRejections_OfAnAsyncFunctionAreReportedToItsGlobal()
    {
        // The async function of the frame awaits a promise that the main window rejects: its promise belongs to the frame
        var document = Load("""
            <iframe></iframe>
            <script>
              const frame = frames[0];
              let reject;
              const promise = new Promise((_, r) => reject = r);
              window.onunhandledrejection = () => document.title += 'window;';
              frame.onunhandledrejection = e => { document.title += 'frame ' + e.reason + ';'; e.preventDefault(); };
              frame.eval('(async p => { await p; })')(promise);
              setTimeout(() => reject('boom'), 0);
            </script>
            """);
        Assert.Equal("frame boom;", document.Title);
        Assert.Empty(_errors);
    }

    [Fact]
    public void EventHandlers_UseTheScopeOfTheElementTheFormAndTheDocument()
    {
        var document = Load("""
            <form name=f><input name=i value=v onclick="document.title = [value, f.name, typeof event, this === i].join()"></form>
            <script>document.forms[0].elements[0].click();</script>
            """);
        Assert.Equal("v,f,object,true", document.Title);
        Assert.Empty(_errors);
    }

    [Fact]
    public void EventHandlers_OfTheSvgElements_HaveAnEvtParameter()
    {
        var document = Load("""
            <svg><rect id=r onclick="document.title = [evt.type, event === evt, onclick.length].join()"/></svg>
            <script>document.getElementById('r').dispatchEvent(new MouseEvent('click'));</script>
            """);
        Assert.Equal("click,true,1", document.Title);
        Assert.Empty(_errors);
    }

    [Fact]
    public void OnRealmCreated_ExposesTheGlobalObject()
    {
        using var engine = new HostFunctionsScriptEngine();
        var document = Load("<script>document.title = hostAdd(40, 2);</script>", engine);
        Assert.Equal("42", document.Title);
        Assert.Empty(_errors);
    }

    [Fact]
    public void ContentSecurityPolicy_BlocksEval()
    {
        var document = Load("""
            <meta http-equiv="Content-Security-Policy" content="script-src 'unsafe-inline'">
            <script>
              const results = [];
              for (const code of [() => eval('1'), () => new Function('return 1'), () => (0, eval)('1')]) {
                try { code(); results.push('allowed'); } catch (e) { results.push(e.name); }
              }
              document.title = results.join();
            </script>
            """);
        Assert.Equal("EvalError,EvalError,EvalError", document.Title);
    }

    [Fact]
    public void PairIterators_SeeTheChangesMadeDuringTheIteration()
    {
        var document = Load("""
            <script>
              const params = new URLSearchParams('a=1&b=2&c=3');
              const seen = [];
              for (const [key] of params) {
                seen.push(key);
                if (key === 'a') params.delete('b');
              }
              const iterator = params.keys();
              const prototype = Object.getPrototypeOf(iterator);
              const esIteratorPrototype = Object.getPrototypeOf(Object.getPrototypeOf([][Symbol.iterator]()));
              let throws = false;
              try { prototype.next.call({}); } catch (e) { throws = e instanceof TypeError; }
              document.title = [seen.join(''), Object.prototype.toString.call(iterator), Object.getPrototypeOf(prototype) === esIteratorPrototype, throws].join();
            </script>
            """);
        Assert.Equal("ac,[object URLSearchParams Iterator],true,true", document.Title);
        Assert.Empty(_errors);
    }

    [Fact]
    public void Css_RegisterProperty()
    {
        var document = Load("""
            <div id=target style='font-size: 10px; --x: 2em'></div>
            <script>
              const results = [];
              CSS.registerProperty({ name: '--x', syntax: '<length>', initialValue: '0px', inherits: false });
              results.push(getComputedStyle(target).getPropertyValue('--x'));
              for (const definition of [{ name: '--x', syntax: '<length>', initialValue: '0px' }, { name: 'x' }, { name: '--y', syntax: '<length>' }]) {
                try { CSS.registerProperty(definition); } catch (e) { results.push(e.name); }
              }
              try { CSS.registerProperty({}); } catch (e) { results.push(e instanceof TypeError); }
              document.title = results.join();
            </script>
            """);
        Assert.Equal("20px,InvalidModificationError,SyntaxError,SyntaxError,true", document.Title);
        Assert.Empty(_errors);
    }

    [Fact]
    public void Bindings_ExtendedAttributes()
    {
        var document = Load("""
            <form><input name=method></form>
            <script>
              const results = [];

              // [PutForwards]: the assignment uses the (overridden) getter
              const element = document.createElement('div');
              element.classList = 'a b';
              results.push(element.className);

              // [Replaceable]: a data property is created on the object
              const descriptor = Object.getOwnPropertyDescriptor(window, 'self');
              descriptor.set.call(null, 'replaced');
              results.push(self);

              // NewTarget whose prototype is not an object: the prototype of the interface of its realm
              const newTarget = function () {};
              newTarget.prototype = 7;
              results.push(Object.getPrototypeOf(Reflect.construct(DOMParser, [], newTarget)) === DOMParser.prototype);

              // [LegacyFactoryFunction] subclass
              class CustomImage extends Image {}
              results.push(new CustomImage() instanceof CustomImage);

              // [LegacyOverrideBuiltIns]: a named property does not prevent the assignment of a built-in property
              const form = document.forms[0];
              form.method = 'post';
              const input = form.method;
              input.remove();
              results.push(input.localName, form.method);

              results.push(window.HTMLDocument === Document);
              document.title = results.join();
            </script>
            """);
        Assert.Equal("a b,replaced,true,true,input,post,true", document.Title);
        Assert.Empty(_errors);
    }

    [Fact]
    public void Bindings_FrozenArraysOfSharedValues_DoNotKeepTheEngineAlive()
    {
        var engine = LoadPageThatReadsSharedFrozenArrays();
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();

        Assert.False(engine.TryGetTarget(out _));
    }

    // The values of the arrays outlive the page: the brands of ClientHintsOptions.Default and a static attribute
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private static WeakReference<JavaScriptScriptEngine> LoadPageThatReadsSharedFrozenArrays()
    {
        using var contexts = new BrowsingContextScope();
        var engine = new JavaScriptScriptEngine(TestScriptEngines.DefaultOptions);
        var context = contexts.Create(new BrowsingContextOptions { ScriptEngine = engine });
        var document = context.Navigate("https://example.com/", _ => """
            <script>
              const brands = navigator.userAgentData.brands;
              const entryTypes = PerformanceObserver.supportedEntryTypes;
              document.title = [brands === navigator.userAgentData.brands, Object.isFrozen(brands), entryTypes === PerformanceObserver.supportedEntryTypes].join();
            </script>
            """);
        contexts.EventLoop.RunUntilIdle();
        Assert.Equal("true,true,true", document.Title);

        engine.Dispose();
        return new WeakReference<JavaScriptScriptEngine>(engine);
    }

    // The features of the scripts of the libraries (mermaid uses tagged templates, see
    // https://github.com/meziantou/Meziantou.Framework/issues/6566): a cache shared by the engines (the compiled scripts, the
    // shapes, the regular expressions...) must not keep a page alive
    [Theory]
    [InlineData("const tag = (strings, ...values) => strings.raw.join('|') + values.join(); for (let i = 0; i < 3; i++) tag`a${i}b`;")]
    [InlineData("class A { #x = 1; static #count = 0; get x() { A.#count++; return this.#x; } } new A().x;")]
    [InlineData("Promise.resolve().then(() => queueMicrotask(() => {})); setTimeout(() => {}, 0);")]
    [InlineData("addEventListener('load', () => {}); document.addEventListener('click', () => {}); new MutationObserver(() => {}).observe(document.body, { childList: true }); document.body.append(document.createElement('div'));")]
    [InlineData("const registry = new FinalizationRegistry(() => {}); registry.register({}, 1); new WeakRef(document.body); new WeakMap([[document, 1]]);")]
    [InlineData("async function* g() { yield 1; } (async () => { for await (const x of g()) {} })();")]
    [InlineData("/a(?<n>b)/u.exec('ab'); 'a-b'.replace(/-/g, '+'); new Intl.NumberFormat('en-US').format(1234.5);")]
    [InlineData("customElements.define('x-a', class extends HTMLElement { connectedCallback() { this.attachShadow({ mode: 'open' }).innerHTML = '<b>x</b>'; } }); document.body.append(document.createElement('x-a'));")]
    [InlineData("const p = new Proxy({}, { get: () => 1 }); JSON.parse(JSON.stringify({ a: p.a })); structuredClone({ a: [1, 2] }); new Function('return 1')(); eval('1 + 1');")]
    public void Pages_DoNotKeepTheEngineAndTheContextAlive(string script)
    {
        // (TryGetTarget is called after the collections only: the target it returns is in a local of the method, which keeps it
        // alive until the end of the method in a debug build)
        var (engine, context) = LoadPageAndDispose(script);
        for (var i = 0; i < 2; i++)
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
        }

        Assert.False(engine.TryGetTarget(out _), "The engine is alive after the page is disposed");
        Assert.False(context.TryGetTarget(out _), "The browsing context is alive after the page is disposed");
    }

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private static (WeakReference<JavaScriptScriptEngine> Engine, WeakReference<BrowsingContext> Context) LoadPageAndDispose(string script)
    {
        var errors = new List<string>();
        var engine = new JavaScriptScriptEngine(TestScriptEngines.DefaultOptions);
        BrowsingContext context;
        using (var contexts = new BrowsingContextScope())
        {
            context = contexts.Create(new BrowsingContextOptions { ScriptEngine = engine, UnhandledScriptError = (_, error) => errors.Add(error.ToString()) });
            var document = context.Navigate("https://example.com/", _ => "<body><script>" + script + "\ndocument.title = 'done';</script>");
            contexts.EventLoop.RunUntilIdle();
            Assert.Empty(errors);
            Assert.Equal("done", document.Title);
        }

        engine.Dispose();
        return (new WeakReference<JavaScriptScriptEngine>(engine), new WeakReference<BrowsingContext>(context));
    }

    [Fact]
    public void Bindings_FrozenArray_IsTheSameObjectAfterAGarbageCollectionWhileTheScriptHoldsIt()
    {
        var document = Load("<script>var brands = navigator.userAgentData.brands; var languages = navigator.languages;</script>");
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();

        Assert.True(_engine.Evaluate(document.DefaultView!, "brands === navigator.userAgentData.brands && languages === navigator.languages").AsBoolean());
        Assert.Empty(_errors);
    }

    [Fact]
    public void Document_NamedProperties()
    {
        var document = Load("""
            <form name=theform></form><img name=logo id=logoid><img name=body><img name=location><img name=two><embed name=two>
            <iframe name=frame></iframe>
            <script>
              const results = [];
              results.push(document.theform === document.forms[0], document.logo === document.images[0], document.logoid === document.logo);
              results.push('theform' in document, Object.hasOwn(document, 'logo'), 'missing' in document, document.missing);

              // [LegacyOverrideBuiltIns]: a named property hides a property of the prototype chain, but not an own property
              // ([LegacyUnforgeable] location)
              results.push(document.body.localName, document.location === location);
              results.push(Object.prototype.toString.call(document.two), document.two.length, document.two === document.two);
              results.push(document.frame === document.querySelector('iframe').contentWindow);

              // The named properties are enumerable, not writable and configurable; they cannot be redefined or deleted
              const descriptor = Object.getOwnPropertyDescriptor(document, 'theform');
              results.push(descriptor.enumerable, descriptor.writable, descriptor.configurable);
              document.theform = 1;
              results.push(document.theform === document.forms[0], delete document.theform, Reflect.defineProperty(document, 'theform', { value: 1 }));
              results.push(Object.getOwnPropertyNames(document).filter(name => name !== 'location').join(' '));

              // The names follow the mutations
              document.forms[0].name = 'renamed';
              results.push(document.theform, document.renamed === document.forms[0]);
              document.forms[0].remove();
              results.push(document.renamed);

              // A document whose named elements exist before its JavaScript object: the unforgeable members stay own properties
              const other = new DOMParser().parseFromString('<img name=location><img name=title>', 'text/html');
              results.push(other.location, other.title.localName);
              document.title = results.join();
            </script>
            """);
        Assert.Equal("true,true,true,true,true,false,,img,true,[object HTMLCollection],2,true,true,true,false,true,true,false,false,theform logoid logo body two frame,,true,,,img", document.Title);
        Assert.Empty(_errors);
    }

    [Fact]
    public void DocumentAll_IsAnHtmlDdaObject()
    {
        var document = Load("""
            <img id=logo><img name=two><img name=two>
            <script>
              const all = document.all;
              const results = [typeof all, Boolean(all), all == null, all == undefined, all === undefined, !all, all ? 'truthy' : 'falsy'];
              results.push(Object.getPrototypeOf(all) === HTMLAllCollection.prototype, Object.prototype.toString.call(all), all instanceof HTMLAllCollection);
              results.push(all.length === document.getElementsByTagName('*').length, all[0].localName, all.logo.localName, all.two.length);
              results.push(all('logo').localName, all(0).localName, all(), all('missing'), all.item('logo').localName, all.namedItem('two').length);
              results.push(Reflect.apply(all, null, ['logo']).id, Object.keys(all).includes('logo'), document.all === all);
              document.title = results.join();
            </script>
            """);
        Assert.Equal("undefined,false,true,true,false,true,falsy,true,[object HTMLAllCollection],true,true,html,img,2,img,html,,,img,2,logo,false,true", document.Title);
        Assert.Empty(_errors);
    }

    [Fact]
    public void InterfaceObjects_AreBuiltInFunctions()
    {
        var document = Load("""
            <script>
              const results = [String(Node), String(HTMLElement), String(Image), Function.prototype.toString.call(DOMException)];
              results.push(Node.name, Node.length, Event.length, Object.getPrototypeOf(Element) === Node, Element.prototype.constructor === Element);
              results.push(Object.getOwnPropertyDescriptor(Node, 'prototype').writable, Object.prototype.hasOwnProperty.call(Node, 'caller'));
              try { Event('x'); } catch (e) { results.push(e.constructor.name); }
              try { new Node(); } catch (e) { results.push(e.constructor.name); }
              class MyEvent extends Event { }
              const event = new MyEvent('x');
              results.push(event instanceof MyEvent, event.type);
              class MyImage extends Image { }
              const image = new MyImage(1, 2);
              results.push(image instanceof MyImage, image.width, new Image() instanceof HTMLImageElement, Image.prototype === HTMLImageElement.prototype);
              customElements.define('my-element', class extends HTMLElement { });
              results.push(document.createElement('my-element') instanceof HTMLElement);
              document.title = results.join();
            </script>
            """);
        Assert.Equal("function Node() { [native code] },function HTMLElement() { [native code] },function Image() { [native code] },function DOMException() { [native code] },Node,0,1,true,true,false,false,TypeError,TypeError,true,x,true,1,true,true,true", document.Title);
        Assert.Empty(_errors);
    }

    [Fact]
    public void DomException_HasErrorData()
    {
        var document = Load("""
            <script>
              const results = [];
              const e = new DOMException('bad', 'SyntaxError');
              results.push(Error.isError(e), Object.hasOwn(e, 'stack'), Object.hasOwn(DOMException.prototype, 'stack'), e.stack.split('\n')[0]);
              try { document.createElement(''); } catch (thrown) { results.push(Error.isError(thrown), thrown.stack.split('\n')[0]); }
              results.push(new DOMException().stack.split('\n')[0]);
              document.title = results.join();
            </script>
            """);
        Assert.Equal("true,false,false,SyntaxError: bad,true,InvalidCharacterError: '' is not a valid element name,Error", document.Title);
        Assert.Empty(_errors);
    }

    [Fact]
    public void BufferSources_RejectResizableBuffers()
    {
        var document = Load("""
            <script>
              const results = [];
              const encoder = new TextEncoder();
              const check = (view) => { try { encoder.encodeInto('a', view); results.push('ok'); } catch (e) { results.push(e.name); } };
              check(new Uint8Array(new ArrayBuffer(4)));
              check(new Uint8Array(new ArrayBuffer(4, { maxByteLength: 8 })));
              check(new Uint8Array(new ArrayBuffer(8, { maxByteLength: 16 }), 2, 4));
              document.title = results.join();
            </script>
            """);
        Assert.Equal("ok,TypeError,TypeError", document.Title);
        Assert.Empty(_errors);
    }

    [Fact]
    public void Window_External()
    {
        var document = Load("""
            <script>
              const results = [Object.hasOwn(window, 'external'), external === window.external, external instanceof External];
              results.push(external.AddSearchProvider(), external.IsSearchProviderInstalled());

              // [Replaceable]
              window.external = 1;
              results.push(external);
              document.title = results.join();
            </script>
            """);
        Assert.Equal("true,true,true,,,1", document.Title);
        Assert.Empty(_errors);
    }

    [Theory]
    [InlineData("<script>for(;;);</script>")]
    [InlineData("<script>setTimeout(() => { for(;;); })</script>")]
    [InlineData("<script>Promise.resolve().then(() => { for(;;); })</script>")]
    [InlineData("<script>(async () => { await 0; for(;;); })()</script>")]
    [InlineData("<script>queueMicrotask(() => { for(;;); })</script>")]
    [InlineData("<script type=module>await 0; for(;;);</script>")]
    [InlineData("<script>new ReadableStream({ async pull() { await 0; for(;;); } })</script>")]
    [InlineData("<script>Promise.resolve().then(() => { const list = []; for(;;) list.push(new Uint8Array(1e6)); })</script>", "The script exceeded its memory limit")]
    [InlineData("<script>throw Object.defineProperty(new Error, 'message', { get() { for(;;); } })</script>")]
    [InlineData("<script>throw { toString() { for(;;); } }</script>")]
    [InlineData("<script>setTimeout(() => { throw { toString() { for(;;); } } })</script>")]
    [InlineData("<script>queueMicrotask(() => { throw { toString() { for(;;); } } })</script>")]
    [InlineData("<script>Promise.reject(Object.defineProperty(new Error, 'message', { get() { for(;;); } }))</script>")]
    [InlineData("<script>Promise.reject({ toString() { for(;;); } })</script>")]
    [InlineData("<script>(async () => { await (async () => { await 0; for(;;); })(); })()</script>")]
    [InlineData("<script>(async () => { for(;;); })()</script>")]
    [InlineData("<p></p><script>new MutationObserver(() => { for(;;); }).observe(document.querySelector('p'), { childList: true }); document.querySelector('p').append('')</script>")]
    [InlineData("<script>addEventListener('x', () => { for(;;); }); setTimeout(() => dispatchEvent(new Event('x')))</script>")]
    public void Limits_AreReportedAndThePageGoesOn(string html, string expected = "The script exceeded its time limit")
    {
        // The timeout is wall-clock time, which the other scripts of the page can exceed too on a busy machine: it is only set
        // while the endless code runs. The code that exceeds the memory limit has no timeout, which it could reach first.
        using var engine = new JavaScriptScriptEngine(new JavaScriptScriptEngineOptions { Timeout = null, MemoryLimit = 64 * 1024 * 1024 });
        var context = _contexts.Create(new BrowsingContextOptions
        {
            ScriptEngine = engine,
            TimeProvider = _clock,
            ConsoleMessage = (_, _) => engine.Engine.Options.Timeout = TimeSpan.FromMilliseconds(300),
            UnhandledScriptError = (_, error) =>
            {
                engine.Engine.Options.Timeout = null;
                _errors.Add(error);
            },
        });
        html = html.Replace("for(;;);", "console.log('endless'); for(;;);", StringComparison.Ordinal);
        var document = context.Navigate("https://example.com/", _ => html + "<script>document.title = 'next'; Promise.resolve().then(() => document.title += ' microtask')</script>");
        _contexts.EventLoop.RunUntilIdle();
        _clock.Advance(TimeSpan.FromMilliseconds(10));
        _contexts.EventLoop.RunUntilIdle();

        Assert.Equal("next microtask", document.Title);
        var error = Assert.Single(_errors);
        Assert.Contains(expected, error.Message, StringComparison.Ordinal);
        var termination = Assert.IsType<JsTerminationException>(error.TerminationException);
        Assert.Equal(expected.Contains("memory", StringComparison.Ordinal) ? JsTerminationReason.MemoryLimit : JsTerminationReason.Timeout, termination.Reason);
    }

    [Fact]
    public void Limits_InAMicrotask_DoNotStopTheOtherMicrotasks()
    {
        // The limit is a number of statements: the other scripts of the page could exceed a timeout too on a busy machine
        using var engine = new JavaScriptScriptEngine(new JavaScriptScriptEngineOptions { Timeout = TestScriptEngines.DefaultTimeout, MaxStatements = 100_000 });
        var document = Load("""
            <p></p><iframe srcdoc="<script>top.errors = []; onerror = message => { top.errors.push('frame:' + message); }</script>"></iframe>
            <script>
              const log = [];
              const target = document.querySelector('p');
              const observe = callback => new MutationObserver(callback).observe(target, { childList: true });
              onerror = message => { log.push(message); };
              observe(() => { log.push('first'); });
              observe(() => { for (;;); });
              observe(() => { log.push('third'); });
              target.append('');
              Promise.resolve().then(() => { log.push('job'); });
              setTimeout(() => {
                // The error is reported to the window of the code that was stopped
                frames[0].eval('Promise.resolve().then(() => { for (;;); })');
                Promise.resolve().then(() => { log.push('last'); });
              }, 0);
              setTimeout(() => { document.title = log.concat(errors).join('|'); }, 5);
            </script>
            """, engine);
        _clock.Advance(TimeSpan.FromMilliseconds(10));
        _contexts.EventLoop.RunUntilIdle();
        Assert.Equal("first|Error: The script exceeded its statement limit|job|third|last|frame:Error: The script exceeded its statement limit", document.Title);
    }

    [Theory]
    [InlineData("brotli", JsTerminationReason.MemoryLimit)]
    [InlineData("deflate", JsTerminationReason.MemoryLimit)]
    [InlineData("deflate-raw", JsTerminationReason.MemoryLimit)]
    [InlineData("gzip", JsTerminationReason.MemoryLimit)]
    [InlineData("brotli", JsTerminationReason.Timeout)]
    [InlineData("gzip", JsTerminationReason.Timeout)]
    public void Limits_Decompression_IsStoppedWhileItProducesItsOutput(string format, JsTerminationReason reason)
    {
        const int MemoryLimit = 32 * 1024 * 1024;
        const long OutputSize = 512L * 1024 * 1024;
        var compressed = new List<byte>();
        using (var compressor = new Compressor(CompressionFormats.Parse(format)!.Value))
        {
            var zeros = new byte[1024 * 1024];
            for (var i = 0L; i < OutputSize; i += zeros.Length)
            {
                compressed.AddRange(compressor.Compress(zeros));
            }

            compressed.AddRange(compressor.Finish());
        }

        using var engine = new JavaScriptScriptEngine(new JavaScriptScriptEngineOptions
        {
            Timeout = null,
            MemoryLimit = reason is JsTerminationReason.MemoryLimit ? MemoryLimit : null,
        });
        var document = Load("<script>document.title = 'loaded'; addEventListener('x', () => { stream.readable.getReader().read(); stream.writable.getWriter().write(data); document.title = 'written'; dispatchEvent(new Event('written')); });</script>", engine, stopTimeoutOnError: true);

        // The first stream loads the scripts of the streams, which takes time: the limit must only stop the decompression
        TestScriptEngines.Evaluate(engine, document.DefaultView!, $"globalThis.stream = new DecompressionStream('{format}'); globalThis.data = Uint8Array.fromBase64('{Convert.ToBase64String([.. compressed])}')");
        if (reason is JsTerminationReason.Timeout)
        {
            // The decompression starts after the listener: on a busy machine, the timeout could stop the listener too
            document.DefaultView!.AddEventListener("written", _ => engine.Engine.Options.Timeout = TimeSpan.FromMilliseconds(200));
        }

        var allocated = GC.GetAllocatedBytesForCurrentThread();
        document.DefaultView!.DispatchEvent(new Event("x"));
        _contexts.EventLoop.RunUntilIdle();
        allocated = GC.GetAllocatedBytesForCurrentThread() - allocated;

        Assert.Equal("written", document.Title);
        Assert.Equal(reason, Assert.IsType<JsTerminationException>(Assert.Single(_errors).TerminationException).Reason);
        if (reason is JsTerminationReason.MemoryLimit)
        {
            Assert.InRange(allocated, 0, 2 * MemoryLimit);
        }
    }

    [Theory]
    [InlineData("PBKDF2", "deriveBits({ name: 'PBKDF2', hash: 'SHA-512', salt: new Uint8Array(1), iterations: 2147483647 }, key, 512)")]
    [InlineData("Argon2id", "deriveBits({ name: 'Argon2id', nonce: new Uint8Array(16), parallelism: 1, memory: 1024, passes: 2147483647 }, key, 256)")]
    [InlineData(null, "generateKey({ name: 'RSA-PSS', hash: 'SHA-256', modulusLength: 16384, publicExponent: new Uint8Array([3]) }, true, ['sign'])")]
    [InlineData(null, "generateKey({ name: 'RSA-PSS', hash: 'SHA-256', modulusLength: 8192, publicExponent: new Uint8Array([1, 0, 1]) }, true, ['sign'])")]
    public async Task Limits_WebCryptoOperation(string? keyAlgorithm, string operation)
    {
        const string ImportKey = "const importKey = name => crypto.subtle.importKey(name === 'PBKDF2' ? 'raw' : 'raw-secret', new Uint8Array(8), name, false, ['deriveBits']);";

        // The key is imported before the script tells that the operation starts: the import ends in another task, and the event
        // loop could stop before this task. The operation would then start in the next run, which nothing cancels.
        var awaitKey = keyAlgorithm is null ? "" : $"const key = await importKey('{keyAlgorithm}');";
        using var engine = new JavaScriptScriptEngine(new JavaScriptScriptEngineOptions { Timeout = null });
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        using var context = _contexts.Create(new BrowsingContextOptions
        {
            ScriptEngine = engine,
            TimeProvider = _clock,
            UnhandledScriptError = (_, error) =>
            {
                _errors.Add(error);
                if (error.TerminationException is not null)
                {
                    engine.Engine.Options.Timeout = null;
                }

                if (error.Message.Contains("operation started", StringComparison.Ordinal))
                {
                    cancellation.CancelAfter(TimeSpan.FromMilliseconds(500));
                }
            },
        });

        // The operating system can find the primes of a long key before the timeout, by chance: its generation only ends with the test
        context.EventLoop.RsaKeyGenerator.GenerateKey = _ => _endlessRsaGeneration.Task.GetAwaiter().GetResult();

        // The timeout stops the operation, and the page goes on. It is only set for the operation: the other
        // scripts of the page, and the first evaluation of the ones of the Web Crypto API, can be long on a busy machine.
        var document = await context.NavigateAsync("https://example.com/", _ => "<p></p>", TestContext.Current.CancellationToken);
        TestScriptEngines.Evaluate(engine, document.DefaultView!, $"{ImportKey} setTimeout(async () => {{ {awaitKey} setTimeout(() => {{ document.title += ' timer'; }}); document.title = 'started'; dispatchEvent(new Event('started')); await crypto.subtle.{operation}; document.title = 'ended'; }}, 100); importKey('PBKDF2').then(() => {{ document.title = 'loaded'; }})");
        await context.EventLoop.RunUntilIdleAsync(TestContext.Current.CancellationToken);
        Assert.Equal("loaded", document.Title);
        document.DefaultView!.AddEventListener("started", _ => engine.Engine.Options.Timeout = TimeSpan.FromSeconds(2));
        _clock.Advance(TimeSpan.FromMilliseconds(100));
        await context.EventLoop.RunUntilIdleAsync(TestContext.Current.CancellationToken);
        _clock.Advance(TimeSpan.FromMilliseconds(10));
        await context.EventLoop.RunUntilIdleAsync(TestContext.Current.CancellationToken);
        Assert.Equal("started timer", document.Title);
        Assert.Equal(JsTerminationReason.Timeout, Assert.IsType<JsTerminationException>(Assert.Single(_errors).TerminationException).Reason);

        // The token of the event loop stops it too: the operation fails
        document = await context.NavigateAsync("https://example.com/", _ => "<p></p>", TestContext.Current.CancellationToken);
        TestScriptEngines.Evaluate(engine, document.DefaultView!, $"{ImportKey} setTimeout(async () => {{ {awaitKey} const started = () => {{ reportError('operation started'); return crypto.subtle; }}; try {{ await started().{operation}; }} catch (e) {{ document.title = e.name; }} }})");
        _clock.Advance(TimeSpan.FromMilliseconds(10));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => context.EventLoop.RunUntilIdleAsync(cancellation.Token));
        await context.EventLoop.RunUntilIdleAsync(TestContext.Current.CancellationToken);
        Assert.Equal("OperationError", document.Title);
        Assert.Equal(2, _errors.Count);
    }

    [Fact]
    public void WebCrypto_ClonedPrivateKeys_AreUsable()
    {
        var document = Load("""
            <script>
              const equal = (a, b) => new Uint8Array(a).join() === new Uint8Array(b).join();
              (async () => {
                const results = [];
                for (const name of ['Ed25519', 'Ed448']) {
                  const { publicKey, privateKey } = await crypto.subtle.generateKey(name, false, ['sign', 'verify']);
                  const data = new Uint8Array([1, 2, 3]);
                  const signature = await crypto.subtle.sign(name, structuredClone(privateKey), data);
                  results.push(equal(signature, await crypto.subtle.sign(name, privateKey, data)), await crypto.subtle.verify(name, structuredClone(publicKey), signature, data));
                }

                for (const name of ['MLKEM768-P256', 'MLKEM768-X25519', 'MLKEM1024-P384']) {
                  const { publicKey, privateKey } = await crypto.subtle.generateKey(name, true, ['encapsulateBits', 'decapsulateBits']);
                  const { sharedKey, ciphertext } = await crypto.subtle.encapsulateBits(name, structuredClone(publicKey));
                  const imported = await crypto.subtle.importKey('raw-seed', await crypto.subtle.exportKey('raw-seed', privateKey), name, false, ['decapsulateBits']);
                  for (const key of [privateKey, structuredClone(privateKey), imported]) {
                    results.push(equal(sharedKey, await crypto.subtle.decapsulateBits(name, key, ciphertext)));
                  }
                }

                document.title = results.join();
              })().catch(e => { document.title = String(e); });
            </script>
            """);
        _contexts.EventLoop.RunUntilIdle();
        Assert.Equal(string.Join(',', Enumerable.Repeat("true", 13)), document.Title);
        Assert.Empty(_errors);
    }

    /// <summary>As in Chromium and Firefox, although the steps of the specification only refer to NIST SP 800-38D, whose IVs are not empty.</summary>
    [Fact]
    public void WebCrypto_AesGcm_RefusesAnEmptyIV()
    {
        var document = Load("""
            <script>
              (async () => {
                const results = [];
                const key = await crypto.subtle.generateKey({ name: 'AES-GCM', length: 128 }, true, ['encrypt', 'decrypt', 'wrapKey']);
                for (const length of [0, 1, 12, 16]) {
                  const algorithm = { name: 'AES-GCM', iv: new Uint8Array(length) };
                  const ciphertext = await crypto.subtle.encrypt(algorithm, key, new Uint8Array(3)).catch(e => { results.push(e.name); return new Uint8Array(19); });
                  results.push(await crypto.subtle.decrypt(algorithm, key, ciphertext).then(r => r.byteLength, e => e.name));
                }

                results.push(await crypto.subtle.wrapKey('raw', key, key, { name: 'AES-GCM', iv: new Uint8Array() }).catch(e => e.name));
                document.title = results.join();
              })().catch(e => { document.title = String(e); });
            </script>
            """);
        _contexts.EventLoop.RunUntilIdle();
        Assert.Equal("OperationError,OperationError,3,3,3,OperationError", document.Title);
        Assert.Empty(_errors);
    }

    [Fact]
    public async Task Limits_RsaKeyGeneration_TheAbandonedOnesOnlyDelayTheirPage()
    {
        const string Generate = "(console.log('generate'), crypto.subtle.generateKey({ name: 'RSA-PSS', hash: 'SHA-256', modulusLength: 1024, publicExponent: new Uint8Array([1, 0, 1]) }, true, ['sign']))";

        // Web Crypto is used once before the generation: its initialization does not count in the timeout of the generation
        const string WarmUp = "crypto.subtle.digest('SHA-256', new Uint8Array(1))";
        var loader = new RecordingLoader();
        loader.Resources["https://example.com/frame.html"] = new DocumentResource($"<script>onmessage = () => {Generate}; {WarmUp}.then(() => (opener ?? parent).ready())</script>") { Headers = [new("Content-Type", "text/html")] };
        loader.Resources["https://example.com/worker.js"] = new DocumentResource($$"""
            const start = port => { port.onmessage = () => {{Generate}}; {{WarmUp}}.then(() => port.postMessage('')); };
            if (self.SharedWorkerGlobalScope) onconnect = e => start(e.ports[0]);
            else if (self.DedicatedWorkerGlobalScope) start(self);
            else onmessage = e => e.data === 'generate' ? {{Generate}} : {{WarmUp}}.then(() => e.source.postMessage(''));
            """) { Headers = [new("Content-Type", "text/javascript")] };

        // The timeout is only set for the generations: on a busy machine, the scripts that load the page and its workers could exceed
        // it too. Each worker has its engine, whose options are changed on its thread.
        TimeSpan? generationTimeout = TimeSpan.FromSeconds(2);
        using var engine = new JavaScriptScriptEngine(new JavaScriptScriptEngineOptions { Timeout = null });
        var errorCount = 0;
        using var context = new BrowsingContext(new BrowsingContextOptions { ScriptEngine = engine, DocumentLoader = loader, ConsoleMessage = (_, _) => ((JavaScriptScriptEngine)ScriptEngine.RunningEngine!).Engine.Options.Timeout = generationTimeout, UnhandledScriptError = (_, _) => Interlocked.Increment(ref errorCount) });

        using var rsa = RSA.Create(1024);
        var parameters = rsa.ExportParameters(includePrivateParameters: true);
        using var generationsCanEnd = new ManualResetEventSlim();
        var startedGenerations = 0;
        context.EventLoop.RsaKeyGenerator.GenerateKey = _ =>
        {
            Interlocked.Increment(ref startedGenerations);
            generationsCanEnd.Wait();
            return parameters;
        };

        try
        {
            var document = context.Navigate("https://example.com/", _ => $$"""
                <script>
                  let count = 0;
                  function ready() { if (++count === 6) document.title = 'ready'; }
                  {{WarmUp}}.then(ready);
                  const popup = open('/frame.html', 'popup');
                  const dedicated = new Worker('/worker.js');
                  const shared = new SharedWorker('/worker.js').port;
                  dedicated.onmessage = shared.onmessage = navigator.serviceWorker.onmessage = ready;
                  let service;
                  navigator.serviceWorker.register('/worker.js');
                  navigator.serviceWorker.ready.then(registration => (service = registration.active).postMessage(''));
                </script>
                <iframe src="/frame.html"></iframe>
                """);
            await WaitUntilAsync(context, () => document.Title == "ready");

            // The generations go on after the scripts of the frame, the popup and the workers were stopped
            string[] targets = ["frames[0]", "popup", "dedicated", "shared", "service"];
            for (var i = 0; i < NativeRsaKeyGenerator.MaxConcurrentGenerations; i++)
            {
                TestScriptEngines.Evaluate(engine, document.DefaultView!, targets[i] + ".postMessage('generate')");
                await WaitUntilAsync(context, () => Volatile.Read(ref errorCount) == i + 1);
                engine.Engine.Options.Timeout = null;
                Assert.Equal(i + 1, Volatile.Read(ref startedGenerations));
            }

            // The page and its service worker wait until their timeout
            TestScriptEngines.Evaluate(engine, document.DefaultView!, "service.postMessage('generate')");
            await WaitUntilAsync(context, () => Volatile.Read(ref errorCount) == 5);
            TestScriptEngines.Evaluate(engine, document.DefaultView!, $"setTimeout(() => {Generate})");
            await WaitUntilAsync(context, () => Volatile.Read(ref errorCount) == 6);
            Assert.Equal(NativeRsaKeyGenerator.MaxConcurrentGenerations, Volatile.Read(ref startedGenerations));

            // Another page does not wait
            using var otherEngine = new JavaScriptScriptEngine(new JavaScriptScriptEngineOptions { Timeout = TestScriptEngines.DefaultTimeout });
            var otherDocument = Load($"<script>{Generate}.then(key => document.title = key.privateKey.algorithm.modulusLength)</script>", otherEngine);
            await _contexts.WaitUntilAsync(() => otherDocument.Title.Length > 0, () => string.Join(", ", _errors.Select(error => error.Message)));
            Assert.Equal("1024", otherDocument.Title);

            // The page generates a key again, without timeout: it must not be stopped on a busy machine
            engine.Engine.Options.Timeout = null;
            generationTimeout = null;
            generationsCanEnd.Set();
            TestScriptEngines.Evaluate(engine, document.DefaultView!, $"setTimeout(() => {Generate}.then(() => document.title = 'generated'))");
            await WaitUntilAsync(context, () => document.Title == "generated");
            Assert.Equal(6, Volatile.Read(ref errorCount));
        }
        finally
        {
            generationsCanEnd.Set();
        }

        static async Task WaitUntilAsync(BrowsingContext context, Func<bool> condition)
        {
            var stopwatch = Stopwatch.StartNew();
            while (!condition())
            {
                Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds(60), "Timeout");
                context.EventLoop.RunUntilIdle();
                await Task.Delay(5, TestContext.Current.CancellationToken);
            }
        }
    }

    [Fact]
    public void Limits_WebCryptoAllocations_AreOperationErrors()
    {
        const int MemoryLimit = 64 * 1024 * 1024;
        // The test is about the memory: the default timeout is wall-clock time, which a busy machine can exceed
        using var engine = new JavaScriptScriptEngine(new JavaScriptScriptEngineOptions { MemoryLimit = MemoryLimit, Timeout = TestScriptEngines.DefaultTimeout });
        var allocated = GC.GetAllocatedBytesForCurrentThread();
        var document = Load("""
            <script>
              const results = [];
              const run = async (name, action) => {
                try {
                  const result = await action();
                  results.push(name + ':' + (result.byteLength ?? result.algorithm.length));
                } catch (e) {
                  results.push(name + ':' + e.name);
                }
              };
              const key = name => crypto.subtle.importKey('raw-secret', new Uint8Array(8), name, false, ['deriveBits']);
              const argon2 = (memory, passes) => async () => crypto.subtle.deriveBits({ name: 'Argon2id', nonce: new Uint8Array(16), parallelism: 1, memory, passes }, await key('Argon2id'), 256);
              (async () => {
                await run('memory', argon2(1024 * 1024, 1));
                await run('max', argon2(0xFFFFFFFF, 0xFFFFFFFF));
                await run('accepted', argon2(16 * 1024, 2));
                await run('pbkdf2', async () => crypto.subtle.deriveBits({ name: 'PBKDF2', hash: 'SHA-256', salt: new Uint8Array(1), iterations: 1 }, await key('PBKDF2'), 0xFFFFFFF8));
                await run('cshake', () => crypto.subtle.digest({ name: 'cSHAKE128', outputLength: 0xFFFFFFF8 }, new Uint8Array(1)));
                for (const name of ['HMAC', 'KMAC128', 'KMAC256']) {
                  for (const length of [4294967288, 4294967289, 4294967295, 2147483648, 129]) {
                    await run(name, () => crypto.subtle.generateKey({ name, hash: 'SHA-256', length }, true, ['sign']));
                  }
                }

                document.title = results.join();
              })();
            </script>
            """, engine);
        _contexts.EventLoop.RunUntilIdle();
        var hmac = string.Join(',', new[] { "HMAC", "KMAC128", "KMAC256" }.Select(name => $"{name}:OperationError,{name}:OperationError,{name}:OperationError,{name}:OperationError,{name}:129"));
        Assert.Empty(_errors);
        Assert.Equal($"memory:OperationError,max:OperationError,accepted:32,pbkdf2:OperationError,cshake:OperationError,{hmac}", document.Title);
        Assert.InRange(GC.GetAllocatedBytesForCurrentThread() - allocated, 0, MemoryLimit);
    }

    [Fact]
    public void Limits_ErrorOfAPage_IsNotATermination()
    {
        Load("<script>throw new Error('The script exceeded its time limit')</script>");
        Assert.Null(Assert.Single(_errors).TerminationException);
    }

    [Theory]
    [InlineData("(function f() { queueMicrotask(f); })();")]
    [InlineData("(async () => { for (;;) await 0; })();")]
    [InlineData("const d = document.createElement('p'); new MutationObserver(() => d.append('')).observe(d, { childList: true }); d.append('');")]
    public async Task EndlessMicrotasks_AreStoppedByTheToken(string script)
    {
        // The delay starts with the script: when the token is canceled before the call, on a slow machine, NavigateAsync does not load the page
        using var navigation = new CancellationTokenSource();
        using var context = _contexts.Create(new BrowsingContextOptions
        {
            ScriptEngine = _engine,
            TimeProvider = _clock,
            UnhandledScriptError = (_, error) => _errors.Add(error),
            ConsoleMessage = (_, _) => navigation.CancelAfter(TimeSpan.FromMilliseconds(200)),
        });

        // During the navigation: the microtasks run after the script
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => context.NavigateAsync("https://example.com/", _ => "<script>console.log('start');" + script + "</script><script>window.next = true</script>", navigation.Token));

        // The microtasks stay in the queue
        using var run = new CancellationTokenSource(TimeSpan.FromMilliseconds(200));
        var exception = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => context.EventLoop.RunUntilIdleAsync(run.Token));
        Assert.Equal(run.Token, exception.CancellationToken);

        // In a task (with another engine: the microtasks of the first page are still in the queue of its engine)
        using var otherEngine = new JavaScriptScriptEngine(TestScriptEngines.DefaultOptions);
        using var other = _contexts.Create(new BrowsingContextOptions { ScriptEngine = otherEngine, TimeProvider = _clock });
        await other.NavigateAsync("https://example.com/", _ => "<script>setTimeout(() => {" + script + "}, 1)</script>");
        _clock.Advance(TimeSpan.FromMilliseconds(10));
        using var task = new CancellationTokenSource(TimeSpan.FromMilliseconds(200));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => other.EventLoop.RunUntilIdleAsync(task.Token));
        Assert.Empty(_errors);
    }

    [Fact]
    public async Task CanceledMicrotasks_RunWithTheNextCall()
    {
        using var source = new CancellationTokenSource();
        using var context = _contexts.Create(new BrowsingContextOptions { ScriptEngine = _engine, TimeProvider = _clock });
        var document = context.Navigate("https://example.com/", _ => "<title></title><script>window.run = () => { document.title = 'a'; queueMicrotask(() => { document.title += 'b'; cancel(); queueMicrotask(() => document.title += 'c'); }); }</script>");
        document.DefaultView!.AddEventListener("cancel", _ => source.Cancel());
        _engine.Evaluate(document.DefaultView, "window.cancel = () => dispatchEvent(new Event('cancel')); setTimeout(run)");
        _clock.Advance(TimeSpan.FromMilliseconds(10));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => context.EventLoop.RunUntilIdleAsync(source.Token));
        Assert.Equal("ab", document.Title);

        await context.EventLoop.RunUntilIdleAsync();
        Assert.Equal("abc", document.Title);
    }

    [Fact]
    public async Task NavigateAsync_CanceledToken_StopsBeforeTheNextScript()
    {
        using var source = new CancellationTokenSource();
        using var context = _contexts.Create(new BrowsingContextOptions
        {
            ScriptEngine = _engine,
            UnhandledScriptError = (_, _) => source.Cancel(),
        });
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => context.NavigateAsync("https://example.com/", _ => "<script>throw 1</script><p id=p></p><script>document.title = 'next'</script>", source.Token));
        Assert.Equal("", context.Window.Document.Title);
    }

    [Theory]
    [InlineData("text/html", "<body><script>throw 1</script><p id=p>a</p>")]
    [InlineData("application/xhtml+xml", "<html xmlns='http://www.w3.org/1999/xhtml'><body><script>throw 1</script><p id='p'>a</p></body></html>")]
    public async Task NavigateAsync_CanceledToken_StopsBetweenTwoTokens(string contentType, string markup)
    {
        using var source = new CancellationTokenSource();
        using var context = _contexts.Create(new BrowsingContextOptions
        {
            ScriptEngine = _engine,
            UnhandledScriptError = (_, _) => source.Cancel(),
        });
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => context.NavigateAsync("https://example.com/", _ => new DocumentResource(markup) { Headers = [new("Content-Type", contentType)] }, source.Token));
        var document = context.Window.Document;
        Assert.Equal("https://example.com/", document.Url);
        Assert.NotNull(document.Body);
        Assert.Null(document.GetElementById("p"));
        Assert.Equal(DocumentReadyState.Loading, document.ReadyState);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => context.EventLoop.RunUntilIdleAsync(source.Token));
        Assert.Null(document.GetElementById("p"));

        // The next call parses the rest of the document
        await context.EventLoop.RunUntilIdleAsync(TestContext.Current.CancellationToken);
        Assert.Same(document, context.Window.Document);
        Assert.Equal("a", document.GetElementById("p")!.TextContent);
        Assert.Equal(DocumentReadyState.Complete, document.ReadyState);

        // A canceled token does not navigate
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => context.NavigateAsync("https://example.com/next", string (_) => throw new InvalidOperationException("The document is loaded"), source.Token));
        Assert.Same(document, context.Window.Document);
    }

    [Theory]
    [InlineData("<script defer src=1.js></script><script defer src=2.js></script><script type=module src=3.js></script>")]
    [InlineData("<script src=1.js></script><script src=2.js></script><script src=3.js></script>")]
    public async Task CanceledParser_StopsBeforeTheNextExternalScript(string markup)
    {
        using var source = new CancellationTokenSource();
        var log = new List<string>();
        using var context = _contexts.Create(new BrowsingContextOptions
        {
            ScriptEngine = _engine,
            TimeProvider = _clock,
            DocumentLoader = new DelegateDocumentLoader((url, _) => ValueTask.FromResult<DocumentResource?>(new DocumentResource($"throw '{url[^4]}'") { Headers = [new("Content-Type", "text/javascript")] })),
            UnhandledScriptError = (_, error) =>
            {
                log.Add(error.Message);
                source.Cancel();
            },
        });
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => context.NavigateAsync("https://example.com/", _ => markup, source.Token));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => context.EventLoop.RunUntilIdleAsync(source.Token));
        Assert.Single(log);
        Assert.NotEqual(DocumentReadyState.Complete, context.Window.Document.ReadyState);

        await context.EventLoop.RunUntilIdleAsync(TestContext.Current.CancellationToken);
        Assert.Equal(["1", "2", "3"], log.Select(message => message[^1..]));
        Assert.Equal(DocumentReadyState.Complete, context.Window.Document.ReadyState);
    }

    [Theory]
    // The whole document, its first chunk, its last chunk, and a chunk that ends with the end tag of the script
    [InlineData("text/html", "<body><script>run(1)</script><script>run(2)</script><p>run('text')</p><script>run(3)</script>")]
    [InlineData("text/html", "<body><script>run(1)</script><script>run(2)</script><p>run('t|ext')</p><script>run(3)</script>")]
    [InlineData("text/html", "<body><script>run(1)</script><p>|<script>run(2)</script><p>run('text')</p><script>run(3)</script>")]
    [InlineData("text/html", "<body><script>run(1)</script><script>run(2)</script>|run('text')|<script>run(3)</script>")]
    [InlineData("text/html", "<body><script>run(1)</script><script>run(2)</script>|run('text')</script>|<p><script>run(3)</script>")]
    [InlineData("text/html", "<body>|<script>run(1)</script><script>run(2)</script>|run('text')</script>|<p><script>run(3)</script>")]
    [InlineData("text/html", "<body><svg><script>run(1)</script><script>run(2)</script><text>run('text')</text></svg><script>run(3)</script>")]
    [InlineData("text/html", "<body><script>run(1)</script><svg><script>run(2)</script>|run('text')|</svg><script>run(3)</script>")]
    [InlineData("text/html", "<body><script>run(1)</script><svg><script href=\"data:text/javascript,run(2)\" />|run('text')|</svg><script>run(3)</script>")]
    [InlineData("application/xhtml+xml", "<html xmlns='http://www.w3.org/1999/xhtml'><body><script>run(1)</script><script>run(2)</script>run('text')<p/><script>run(3)</script></body></html>")]
    [InlineData("application/xhtml+xml", "<html xmlns='http://www.w3.org/1999/xhtml'><body><script>run(1)</script><svg xmlns='http://www.w3.org/2000/svg'><script>run(2)</script>run('text')</svg><script>run(3)</script></body></html>")]
    public async Task CanceledParser_ResumesAtTheEndTagOfTheScript(string contentType, string markup)
    {
        static DocumentResource CreateResource(string contentType, string markup)
        {
            var chunks = markup.Split('|').Select(chunk => (ReadOnlyMemory<byte>)Encoding.UTF8.GetBytes(chunk)).ToArray();
            return new DocumentResource(chunks[0].ToArray())
            {
                Headers = [new("Content-Type", contentType + "; charset=utf-8")],
                RemainingContentBytes = chunks.Length > 1 ? chunks[1..].ToAsyncEnumerable() : null,
            };
        }

        async Task<string> Load(CancellationTokenSource? source)
        {
            var log = new List<string>();
            using var context = _contexts.Create(new BrowsingContextOptions
            {
                ScriptEngine = _engine,
                TimeProvider = _clock,
                UnhandledScriptError = (_, error) =>
                {
                    log.Add(error.Message);
                    source?.Cancel();
                },
            });
            var navigation = context.NavigateAsync("https://example.com/", _ => CreateResource(contentType, markup.Replace("run(", "throw String(", StringComparison.Ordinal)), source?.Token ?? CancellationToken.None);
            if (source is not null)
            {
                await Assert.ThrowsAnyAsync<OperationCanceledException>(() => navigation);
                Assert.Single(log);
                Assert.NotEqual(DocumentReadyState.Complete, context.Window.Document.ReadyState);

                // The parser stops at each script while the token is canceled
                await Assert.ThrowsAnyAsync<OperationCanceledException>(() => context.EventLoop.RunUntilIdleAsync(source.Token));
                Assert.Single(log);
            }

            await context.EventLoop.RunUntilIdleAsync(TestContext.Current.CancellationToken);
            var document = context.Window.Document;
            Assert.Equal(DocumentReadyState.Complete, document.ReadyState);
            Assert.Equal(3, log.Count);
            return string.Join('\n', log) + "\n" + document.DocumentElement!.OuterHtml;
        }

        using var source = new CancellationTokenSource();
        var canceled = await Load(source);
        Assert.Equal(await Load(source: null), canceled);
        Assert.DoesNotContain("<script>throw String(2)throw", canceled, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("<script>throw 1</script><script>throw 2</script>", "throw 'text'<p></p><script>throw 3</script>")]
    [InlineData("<svg><script>throw 1</script><script>throw 2</script>", "throw 'text'</svg><script>throw 3</script>")]
    public async Task CanceledParser_StreamedHtml_ResumesAtTheEndTagOfTheScript(string first, string second)
    {
        using var source = new CancellationTokenSource();
        var log = new List<string>();
        using var context = _contexts.Create(new BrowsingContextOptions
        {
            ScriptEngine = _engine,
            TimeProvider = _clock,
            UnhandledScriptError = (_, error) =>
            {
                log.Add(error.Message);
                source.Cancel();
            },
        });
        var document = context.Navigate("https://example.com/", _ => "<div></div>");
        var target = document.QuerySelector("div")!;
        HtmlStreamWriter? writer = null;
        context.EventLoop.QueueTask(() =>
        {
            writer = target.StreamAppendHtmlUnsafe(new SetHtmlUnsafeOptions { RunScripts = true });
            writer.Write(first);
            writer.Write(second);
            writer.Close();
        });
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => context.EventLoop.RunUntilIdleAsync(source.Token));
        Assert.Single(log);
        Assert.DoesNotContain("text", target.InnerHtml, StringComparison.Ordinal);

        await context.EventLoop.RunUntilIdleAsync(TestContext.Current.CancellationToken);
        Assert.Equal(3, log.Count);
        Assert.Equal(first + second, target.InnerHtml);
    }

    [Fact]
    public async Task CanceledParser_WrittenDocument_ResumesAtTheEndTagOfTheScript()
    {
        using var source = new CancellationTokenSource();
        var log = new List<string>();
        using var context = _contexts.Create(new BrowsingContextOptions
        {
            ScriptEngine = _engine,
            TimeProvider = _clock,
            UnhandledScriptError = (_, error) =>
            {
                log.Add(error.Message);
                source.Cancel();
            },
        });
        var document = context.Navigate("https://example.com/", _ => "");
        context.EventLoop.QueueTask(() =>
        {
            document.Open();
            document.Write("<body><script>throw 1</script><script>throw 2</script>");
            document.Write("throw 'text'<p></p><script>throw 3</script>");
            document.Close();
        });
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => context.EventLoop.RunUntilIdleAsync(source.Token));
        Assert.Single(log);

        await context.EventLoop.RunUntilIdleAsync(TestContext.Current.CancellationToken);
        Assert.Equal(3, log.Count);
        Assert.Equal("<script>throw 1</script><script>throw 2</script>throw 'text'<p></p><script>throw 3</script>", document.Body!.InnerHtml);
        Assert.Equal(DocumentReadyState.Complete, document.ReadyState);
    }

    [Fact]
    public async Task CanceledParser_ReplacedDocument_DoesNotResume()
    {
        using var source = new CancellationTokenSource();
        var log = new List<string>();
        using var context = _contexts.Create(new BrowsingContextOptions
        {
            ScriptEngine = _engine,
            TimeProvider = _clock,
            UnhandledScriptError = (_, error) =>
            {
                log.Add(error.Message);
                source.Cancel();
            },
        });
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => context.NavigateAsync("https://example.com/", _ => "<script>throw 1</script><script>throw 2</script><p>", source.Token));
        var canceled = context.Window.Document;

        var document = await context.NavigateAsync("https://example.com/next", _ => "<p id=next>", TestContext.Current.CancellationToken);
        await context.EventLoop.RunUntilIdleAsync(TestContext.Current.CancellationToken);
        Assert.NotNull(document.GetElementById("next"));
        Assert.Null(canceled.QuerySelector("p"));
        Assert.Single(log);
    }

    [Theory]
    // The errors and the regular expressions are found by their internal slots, not by a tag that the page defines
    [InlineData("class MyError extends Error { get [Symbol.toStringTag]() { return 'MyError'; } }; return new MyError('m')", "Error Error:m")]
    [InlineData("return Object.setPrototypeOf(new TypeError('m'), null)", "Error Error:m")]
    [InlineData("const e = new Error('m'); e.name = 'TypeError'; return e", "Error TypeError:m")]
    [InlineData("const e = new Error('m'); e.name = { toString() { return 'TypeError'; } }; return e", "Error Error:m")]
    [InlineData("return new AggregateError([1], 'm')", "Error Error:m")]
    [InlineData("return Object.defineProperty(new Error('m'), 'message', { get() { return 'x'; } })", "Error Error:")]
    [InlineData("return { [Symbol.toStringTag]: 'Error', a: 1 }", "Object {\"a\":1}")]
    [InlineData("return { [Symbol.toStringTag]: 'RegExp' }", "Object {}")]
    [InlineData("return Object.assign(/a/gi, { [Symbol.toStringTag]: 'Foo' })", "RegExp /a/gi")]
    [InlineData("return Object.setPrototypeOf(/a/gi, null)", "RegExp /a/gi")]
    [InlineData("return Object.defineProperties(/a/dgimsuy, { flags: { value: '' }, global: { value: false } })", "RegExp /a/dgimsuy")]
    [InlineData("return Error.prototype", "Object {}")]
    [InlineData("return RegExp.prototype", "Object {}")]
    [InlineData("return Object.prototype", "Object {}")]
    [InlineData("return Math", "Object {}")]
    [InlineData("return new (class A { #a = 1; b = 2; })", "Object {\"b\":2}")]
    [InlineData("return { __proto__: null, a: 1 }", "Object {\"a\":1}")]
    [InlineData("return new (class A extends Array {})(1, 2, 3)", "Array [1,2,3]")]
    [InlineData("return new (class A extends Map {})([[1, 2]])", "Map {}")]
    // The proxies and the objects with another internal slot
    [InlineData("return new Proxy({ a: 1 }, {})", "DataCloneError")]
    [InlineData("return new Proxy([1], {})", "DataCloneError")]
    [InlineData("return new Proxy(new Error('m'), {})", "DataCloneError")]
    [InlineData("return new Proxy(() => {}, {})", "DataCloneError")]
    [InlineData("const { proxy, revoke } = Proxy.revocable({}, {}); revoke(); return proxy", "DataCloneError")]
    [InlineData("return { a: [new Proxy({}, {})] }", "DataCloneError")]
    [InlineData("return Promise.resolve()", "DataCloneError")]
    [InlineData("return (function* () {})()", "DataCloneError")]
    [InlineData("return (async function* () {})()", "DataCloneError")]
    [InlineData("return new WeakRef({})", "DataCloneError")]
    [InlineData("return new WeakMap()", "DataCloneError")]
    [InlineData("return new WeakSet()", "DataCloneError")]
    [InlineData("return new FinalizationRegistry(() => {})", "DataCloneError")]
    [InlineData("return [].values()", "DataCloneError")]
    [InlineData("return [].values().map(x => x)", "DataCloneError")]
    [InlineData("return new Map().entries()", "DataCloneError")]
    [InlineData("return ''[Symbol.iterator]()", "DataCloneError")]
    [InlineData("return new Intl.NumberFormat('en')", "DataCloneError")]
    [InlineData("return arguments", "DataCloneError")]
    [InlineData("'use strict'; return arguments", "DataCloneError")]
    [InlineData("return (function (a) { return arguments; })(1)", "DataCloneError")]
    [InlineData("try { using a = { [Symbol.dispose]() { throw 1; } }; throw 2; } catch (e) { return e; }", "Error Error:")]
    [InlineData("return Object(Symbol())", "DataCloneError")]
    [InlineData("return Function.prototype", "DataCloneError")]
    [InlineData("return new Observable(() => {})", "DataCloneError")]
    [InlineData("return new Response()", "DataCloneError")]
    [InlineData("return window", "DataCloneError")]
    [InlineData("return document.createElement('p')", "DataCloneError")]
    [InlineData("return caches", "DataCloneError")]
    [InlineData("return new Headers().entries()", "DataCloneError")]
    [InlineData("return new URLSearchParams('a=1').keys()", "DataCloneError")]
    [InlineData("return new FormData().values()", "DataCloneError")]
    public void StructuredClone_KindIsTheOneOfTheInternalSlots(string body, string expected)
    {
        var document = Load("<script>const getValue = function () {" + body + """
            };
            let result;
            try {
              const clone = structuredClone(getValue(1));
              const name = Object.prototype.toString.call(clone).slice(8, -1);
              result = name + ' ' + (name === 'Error' ? clone.name + ':' + clone.message : name === 'RegExp' ? clone : JSON.stringify(clone));
            } catch (e) {
              result = e.name;
            }
            document.title = result;
            </script>
            """);
        Assert.Empty(_errors);
        Assert.Equal(expected, document.Title);
    }

    [Fact]
    public void StructuredClone_DoesNotUseTheSpeciesOfThePage()
    {
        var document = Load("""
            <script>
              let calls = 0;
              const species = { [Symbol.species]: function (length) { calls++; return new Uint8Array(length); } };
              const buffer = new Uint8Array([1, 2, 3]).buffer;
              buffer.constructor = species;
              Uint8Array.prototype.constructor = species;
              const resizable = new ArrayBuffer(4, { maxByteLength: 4 });
              const clone = structuredClone([buffer, new Uint8Array(resizable), new DataView(resizable), new DataView(resizable, 0, 2)]);
              clone[1].buffer.resize(3);
              document.title = [calls, clone[0].constructor === ArrayBuffer, new Uint8Array(clone[0]).join(), clone[1].length, clone[2].byteLength, clone[3].byteLength].join('|');
            </script>
            """);
        Assert.Empty(_errors);
        Assert.Equal("0|true|1,2,3|3|3|2", document.Title);
    }

    [Theory]
    [InlineData("[v]", "v[0]")]
    [InlineData("({ v })", "v.v")]
    [InlineData("new Map([[1, v]])", "v.get(1)")]
    [InlineData("new Map([[v, 1]])", "v.keys().next().value")]
    [InlineData("new Set([v])", "v.values().next().value")]
    [InlineData("new Error('', { cause: v })", "v.cause")]
    public void StructuredClone_ValueNestedDeeply(string wrap, string unwrap)
    {
        var document = Load($$"""
            <script>
              const wrap = v => {{wrap}};
              const unwrap = v => {{unwrap}};
              const depthOf = v => { let n = 0; for (; typeof v === 'object'; v = unwrap(v)) n++; return n + ':' + v; };
              let v = 'end';
              for (let i = 0; i < 5000; i++) v = wrap(v);
              const depths = [depthOf(structuredClone(v))];
              history.replaceState(v, '');
              depths.push(depthOf(history.state));
              onmessage = e => { depths.push(depthOf(e.data)); document.title = depths.join(); };
              postMessage(v, '*');
            </script>
            """);
        Assert.Empty(_errors);
        Assert.Equal("5000:end,5000:end,5000:end", document.Title);
    }

    // The values made of primitives, ordinary objects, arrays and dates are serialized without the script of the structured
    // clone, which serializes the same value when the root also contains a map
    private const string DescribeValueScript = """
        const describe = root => {
          const seen = new Map(), log = [];
          const visit = v => {
            if (typeof v !== 'object' || v === null) return typeof v + ':' + (Object.is(v, -0) ? '-0' : typeof v === 'string' ? JSON.stringify(v) : String(v));
            if (seen.has(v)) return '#' + seen.get(v);
            seen.set(v, seen.size);
            return '*' + (seen.size - 1);
          };
          log.push(visit(root));
          for (const [v] of seen) {
            const kind = v instanceof Date ? 'date' + v.getTime() : Array.isArray(v) ? 'array' + v.length : 'object';
            const prototype = [Date.prototype, Array.prototype, Object.prototype].indexOf(Object.getPrototypeOf(v));
            const properties = Object.entries(Object.getOwnPropertyDescriptors(v)).filter(([, d]) => d.enumerable);
            log.push(kind + prototype + properties.map(([k, d]) => JSON.stringify(k) + (d.writable && d.configurable ? '=' : '!') + visit(d.value)));
          }
          return log.join('\n');
        };
        """;

    [Fact]
    public void StructuredClone_CommonValues()
    {
        var document = Load($$"""
            <script>
              {{DescribeValueScript}}
              const fail = { set() { throw new Error('set'); }, get() { return 'inherited'; }, configurable: true };
              const names = ['a', 'length', 'value', '0', '2'];
              const clone = value => {
                for (const prototype of [Object.prototype, Array.prototype]) for (const name of names) if (!Object.hasOwn(prototype, name)) Object.defineProperty(prototype, name, { __proto__: null, ...fail });
                const result = structuredClone(value);
                for (const name of names) { delete Object.prototype[name]; if (name !== 'length') delete Array.prototype[name]; }
                return result;
              };
              const values = () => {
                const shared = { __proto__: null, x: 1 }, date = new Date(5), items = [shared, date];
                const cyclic = { items, date }, sparse = [1, , 3, , ,], named = ['a', 'b'];
                cyclic.self = cyclic; items.push(items, cyclic);
                Object.defineProperty(sparse, 1000, { value: shared, enumerable: true });
                named.extra = shared; named['01'] = 1; named[-1] = 2; named['4294967295'] = 3;
                const hidden = { a: 1, [Symbol()]: () => {} };
                Object.defineProperty(hidden, 'b', { value: () => {}, enumerable: false });
                Object.defineProperty(hidden, 'c', { get() { throw 1; }, enumerable: false });
                class C { #p = 1; field = 2; }
                const huge = []; huge.length = 4294967295; huge[4294967294] = 'last';
                const own = {}; Object.defineProperty(own, '__proto__', { value: { p: 1 }, enumerable: true });
                return [undefined, null, true, false, 0, -0, NaN, -Infinity, 1e300, 255, 256, 123n, -(2n ** 100n), '', 'text', '\uD800', 'é\0€',
                  {}, [], [[]], [undefined], [,], cyclic, items, sparse, named, hidden, new C(), huge, own, new Date(NaN), Object.freeze([1, { a: 2 }]), Object.freeze({ '': 1, b: 2, 1: 3 }),
                  (function () { return { arguments }; })().length, [1, 2, 3, [date, date]], new (class extends Array { })(3), { value: 1, writable: false, get: 2 }];
              };
              const count = values().length;
              const wrong = [];
              for (let i = 0; i < count; i++) {
                const expected = describe(clone([values()[i], new Map()])[0]);
                if (describe(clone(values()[i])) !== expected) wrong.push(i);
              }

              onmessage = e => {
                const described = describe(e.data);
                if (described !== describe(structuredClone([values(), new Map()])[0])) wrong.push('message');
                document.title = count + '|' + wrong + '|' + (described.includes('inherited'));
              };
              postMessage(values(), '*');
            </script>
            """);
        Assert.Empty(_errors);
        Assert.Equal("37||false", document.Title);
    }

    [Fact]
    public void StructuredClone_CommonValues_RandomValuesAreTheOnesOfTheScript()
    {
        var document = Load($$"""
            <script>
              {{DescribeValueScript}}
              let seed = 12345;
              const random = n => { seed = (seed * 1103515245 + 12345) % 2147483648; return Math.floor(seed / 65536) % n; };
              const create = () => {
                const objects = [];
                const value = depth => {
                  switch (random(depth > 4 ? 6 : 12)) {
                    case 0: return random(1000) - 500;
                    case 1: return 's' + random(5);
                    case 2: return [undefined, null, true, -0, NaN, 1n][random(6)];
                    case 3: return random(1000) / 7;
                    case 4: return objects.length > 0 ? objects[random(objects.length)] : null;
                    case 5: { const date = new Date(random(1000)); objects.push(date); return date; }
                    case 6: case 7: case 8: {
                      const array = []; objects.push(array);
                      for (let i = random(5); i > 0; i--) { if (random(6) === 0) array.length++; else array.push(value(depth + 1)); }
                      if (random(6) === 0) array['p' + random(3)] = value(depth + 1);
                      return array;
                    }
                    default: {
                      const object = {}; objects.push(object);
                      for (let i = random(5); i > 0; i--) object[random(3) === 0 ? random(20) : 'k' + random(9)] = value(depth + 1);
                      return object;
                    }
                  }
                };
                return value(0);
              };
              const values = Array.from({ length: 500 }, create);
              const wrong = values.filter(value => {
                const actual = describe(structuredClone(value));
                return actual !== describe(value) || actual !== describe(structuredClone([value, new Map()])[0]);
              });
              const request = indexedDB.open('db');
              request.onupgradeneeded = () => request.result.createObjectStore('store', { autoIncrement: true });
              request.onsuccess = () => {
                const store = request.result.transaction('store', 'readwrite').objectStore('store');
                for (const value of values) store.put(value);
                store.getAll().onsuccess = e => {
                  const stored = e.target.result.filter((value, i) => describe(value) === describe(values[i])).length;
                  document.title = [wrong.length, stored, values.filter(value => typeof value === 'object').length > 100];
                };
              };
            </script>
            """);
        Assert.Empty(_errors);
        Assert.Equal("0,500,true", document.Title);
    }

    [Fact]
    public void StructuredClone_AccessorsAndProxies_RunOnceInOrder()
    {
        var document = Load("""
            <script>
              const log = [];
              const value = {
                first: { a: 1 },
                get getter() { log.push('getter'); value.added = 1; delete value.deleted; value.last = 'changed'; return [1]; },
                deleted: 1,
                last: { get b() { log.push('b'); return 2; } },
              };
              const clone = structuredClone(value);
              const attempt = v => { try { structuredClone(v); log.push('cloned'); } catch (e) { log.push(e.name ?? e); } };
              attempt({ a: [1], get b() { log.push('throws'); throw 'thrown'; }, c() { } });
              attempt([{ get b() { log.push('before'); return 1; } }, () => { }, { get b() { log.push('after'); } }]);
              attempt({ a: { b: Symbol() } });
              attempt([new Proxy({}, { ownKeys() { log.push('trap'); return []; } })]);
              attempt([Object.setPrototypeOf(new ReadableStream(), Object.prototype)]);
              attempt([Object.setPrototypeOf(new Response(), null)]);
              attempt([Object.setPrototypeOf(new Observable(() => { }), Array.prototype)]);
              document.title = JSON.stringify(clone) + log;
            </script>
            """);
        Assert.Empty(_errors);
        Assert.Equal("""{"first":{"a":1},"getter":[1],"last":"changed"}getter,throws,thrown,before,DataCloneError,DataCloneError,DataCloneError,DataCloneError,DataCloneError,DataCloneError""", document.Title);
    }

    [Fact]
    public void StructuredClone_ManyRows_FitsInTheDefaultMemoryLimit()
    {
        var document = Load("""
            <script>
              const rows = Array.from({ length: 20000 }, (_, i) => ({ id: i, name: 'n' + i, tags: ['a', 'b'], p: { x: i, y: i } }));
              const clone = structuredClone(rows);
              document.title = clone.length + JSON.stringify(clone[19999]);
            </script>
            """);
        Assert.Empty(_errors);
        Assert.Equal("""20000{"id":19999,"name":"n19999","tags":["a","b"],"p":{"x":19999,"y":19999}}""", document.Title);
    }

    [Fact]
    public void StructuredClone_InADeepCallStack_IsCorrectOrThrows()
    {
        // The recursion limit is reached in each step of the serialization: the result is right, or an exception is thrown
        var document = Load("""
            <script>
              const tests = {
                map: [() => new Map([[1, 2]]), c => c instanceof Map && c.get(1) === 2],
                set: [() => new Set([1]), c => c instanceof Set && c.has(1)],
                buffer: [() => new ArrayBuffer(3), c => c instanceof ArrayBuffer && c.byteLength === 3],
                typedArray: [() => new Uint8Array([4, 5]), c => c instanceof Uint8Array && c[1] === 5],
                dataView: [() => new DataView(new ArrayBuffer(3), 1), c => c instanceof DataView && c.byteLength === 2],
                regexp: [() => /a/gi, c => c instanceof RegExp && String(c) === '/a/gi'],
                date: [() => new Date(5), c => c instanceof Date && c.getTime() === 5],
                boolean: [() => new Boolean(true), c => c instanceof Boolean && c.valueOf()],
                string: [() => new String('a'), c => c instanceof String && c.length === 1],
                error: [() => new TypeError('m', { cause: 1 }), c => c instanceof TypeError && c.message === 'm' && c.cause === 1],
                domException: [() => new DOMException('m', 'DataError'), c => c instanceof DOMException && c.name === 'DataError'],
                blob: [() => new Blob(['abc']), c => c instanceof Blob && c.size === 3],
                array: [() => [1, [2]], c => Array.isArray(c) && c[1][0] === 2],
                object: [() => ({ a: { b: 1 } }), c => c.a.b === 1],
              };
              const names = Object.keys(tests);
              const values = names.map(name => tests[name][0]());
              const clones = [], states = [], messages = [], errors = new Set();
              let messageCount = 0;
              // The number of updates of the history is limited: they are made close to the recursion limit
              let maxDepth = 0;
              const probe = (depth) => { maxDepth = depth; probe(depth + 1); };
              try { probe(0); } catch { }
              const attempt = (index, depth) => {
                try { clones.push([index, structuredClone(values[index])]); } catch (e) { errors.add(e.name); }
                try { if (depth > maxDepth - 7) { history.replaceState(values[index], ''); states.push([index, history.state]); } } catch (e) { errors.add(e.name); }
                try { postMessage([index, values[index]], '*'); messageCount++; } catch (e) { errors.add(e.name); }
              };
              const descend = (depth) => { for (let i = 0; i < names.length; i++) attempt(i, depth); descend(depth + 1); };
              onmessage = e => {
                messages.push(e.data);
                if (messages.length !== messageCount) return;
                // The state is null when its deserialization fails
                const wrong = list => list.filter(([index, clone]) => { try { return !tests[names[index]][1](clone); } catch { return true; } }).map(([index]) => names[index]);
                document.title = [wrong(clones), wrong(states.filter(([, state]) => state !== null)), wrong(messages)].join('|') + '|' + [...errors] + '|' + (clones.length > 400 * names.length);
              };
              try { descend(0); } catch (e) { errors.add(e.name); }
            </script>
            """);
        Assert.Empty(_errors);
        Assert.Equal("|||RangeError|true", document.Title);
    }

    [Fact]
    public void StructuredClone()
    {
        var document = Load("""
            <script>
              const value = { a: [1, 2], d: new Date(0), m: new Map([[1, 'x']]) };
              value.self = value;
              const error = new RangeError('message', { cause: 'cause' });
              const clone = structuredClone(value);
              const errorClone = structuredClone(error);
              const errors = [];
              const tryClone = (value, transfer) => { try { structuredClone(value, { transfer }); } catch (e) { errors.push(e.name); } };
              tryClone(() => {});
              tryClone(new Blob(), [new Blob()]);
              const duplicate = new ArrayBuffer(1);
              tryClone(duplicate, [duplicate, duplicate]);
              document.title = [clone !== value, clone.self === clone, clone.a.join(), clone.d.getTime(), clone.m.get(1), errorClone instanceof RangeError, errorClone.cause, structuredClone(undefined), errors.join('|')].join();
            </script>
            """);
        Assert.Equal("true,true,1,2,0,x,true,cause,,DataCloneError|DataCloneError|DataCloneError", document.Title);
        Assert.Empty(_errors);
    }

    [Fact]
    public void StructuredClone_TransfersArrayBuffers()
    {
        var document = Load("""
            <script>
              const buffer = new Uint8Array([1, 2, 3]).buffer;
              const view = new Uint8Array(buffer, 1);
              const clone = structuredClone({ buffer, view }, { transfer: [buffer] });
              let detachedError;
              try { structuredClone(buffer, { transfer: [buffer] }); } catch (e) { detachedError = e.name; }

              // A resizable buffer keeps its maximum length, and a length-tracking view still tracks the length of its buffer
              const resizable = new ArrayBuffer(4, { maxByteLength: 8 });
              const tracking = structuredClone(new Uint16Array(resizable), { transfer: [resizable] });
              tracking.buffer.resize(8);
              document.title = [
                buffer.byteLength, buffer.detached, clone.buffer.byteLength, clone.view.buffer === clone.buffer, clone.view.join(), detachedError,
                resizable.detached, tracking.buffer.maxByteLength, tracking.length,
              ].join();
            </script>
            """);
        Assert.Equal("0,true,3,true,2,3,DataCloneError,true,8,4", document.Title);
        Assert.Empty(_errors);
    }

    [Fact]
    public void ErrorEvent_HasTheLocationOfTheError()
    {
        var document = Load("""
            <script>
              window.onerror = (message, filename, lineno, colno) => { document.title = [filename, lineno, colno].join(); return true; };
            </script>
            <script>
            undefinedVariable;
            </script>
            """);

        // The line of an inline script of the parser is its line in the document
        Assert.Equal("https://example.com/,5,1", document.Title);
    }

    [Fact]
    public void Bindings_LegacyUnforgeable()
    {
        var document = Load("""
            <iframe name=initial></iframe>
            <script>
              const href = Object.getOwnPropertyDescriptor(location, 'href');
              const toString = Object.getOwnPropertyDescriptor(location, 'toString');
              const valueOf = Object.getOwnPropertyDescriptor(location, 'valueOf');
              const isTrusted = Object.getOwnPropertyDescriptor(new Event('x'), 'isTrusted');
              const sameGetter = Object.getOwnPropertyDescriptor(document, 'location').get === Object.getOwnPropertyDescriptor(new Document(), 'location').get;
              const iframe = document.querySelector('iframe');
              iframe.name = 'changed';
              document.title = [
                href.configurable, typeof href.get, 'href' in Location.prototype,
                toString.writable, toString.configurable, valueOf.value === Object.prototype.valueOf,
                isTrusted.configurable, sameGetter, iframe.contentWindow.name,
              ].join();
            </script>
            """);
        Assert.Equal("false,function,false,false,false,true,false,true,initial", document.Title);
        Assert.Empty(_errors);
    }

    [Fact]
    public void Bindings_LegacyPlatformObjects_IndexedAndNamedProperties()
    {
        var document = Load("""
            <span id=a></span><span id=b></span>
            <script>
              const list = document.querySelectorAll('span');
              const read = o => { let s = ''; for (let i = 0; i < o.length; i++) s += o[i].id; return s; };
              const results = [];
              for (let i = 0; i < 3; i++) results.push(read(list));
              const { indexOf, includes } = Array.prototype;
              results.push(indexOf.call(list, list[1]), indexOf.call(list, document), includes.call(list, list[0]));
              results.push(1 in list, 2 in list, list[2], Reflect.defineProperty(list, 0, { value: 1 }), Object.keys(list).join(' '));
              Object.setPrototypeOf(list, { get length() { return 0; } });
              results.push(read(list));
              Object.defineProperty(list, 'length', { get() { return 1; } });
              results.push(read(list));
              const collection = document.getElementsByTagName('span');
              results.push(collection.b.id, 'a' in collection, collection.length, read(collection));
              document.title = results.join();
            </script>
            """);
        Assert.Equal("ab,ab,ab,1,-1,true,true,false,,false,0 1,,a,b,true,2,ab", document.Title);
        Assert.Empty(_errors);
    }

    [Fact]
    public void Bindings_LegacyPlatformObjects_OwnPropertiesHideNamedProperties()
    {
        var document = Load("""
            <div id=target data-cp=1></div><span id=a></span>
            <script>
              const results = [];
              const collection = document.getElementsByTagName('span');
              results.push(Reflect.defineProperty(collection, 'b', { value: 'own', configurable: true }), Reflect.defineProperty(collection, 'a', { value: 'own' }));
              const span = document.createElement('span');
              span.id = 'b';
              document.body.appendChild(span);
              results.push(collection.b, collection.a.id, Object.getOwnPropertyDescriptor(collection, 'b').value, Object.getOwnPropertyDescriptor(collection, 'a').value.id);
              delete collection.b;
              results.push(collection.b.id);
              const dataset = document.getElementById('target').dataset;
              results.push(dataset.cp, Object.getOwnPropertyDescriptor(dataset, 'cp').value, dataset.length, 'cp' in dataset, 'xy' in dataset);
              dataset.xy = '2';
              results.push(dataset.xy, Object.keys(dataset).join(' '));
              document.title = results.join();
            </script>
            """);
        Assert.Equal("true,false,own,a,own,a,b,1,1,,true,false,2,cp xy", document.Title);
        Assert.Empty(_errors);
    }

    [Fact]
    public void Hyperlink_JavaScriptUrl_RunsTheScript()
    {
        var document = Load("""
            <a href="javascript:document.title = 'clicked'">x</a>
            <script>document.querySelector('a').click();</script>
            """);
        Assert.Equal("clicked", document.Title);
        Assert.Empty(_errors);
    }

    [Fact]
    public void Hyperlink_JavaScriptUrlThatNavigates_KeepsTheDocumentUntilTheNavigationCommits()
    {
        var loader = new RecordingLoader();
        loader.Resources["https://example.com/next.html"] = new DocumentResource("<title>next</title>") { Headers = [new("Content-Type", "text/html")] };
        var messages = new List<string>();
        var context = _contexts.Create(new BrowsingContextOptions
        {
            ScriptEngine = _engine,
            DocumentLoader = loader,
            TimeProvider = _clock,
            UnhandledScriptError = (_, error) => _errors.Add(error),
            ConsoleMessage = (_, message) => messages.Add(message.Text),
        });

        context.Navigate("https://example.com/", _ => """
            <a href="javascript:postMessage('m', '*'); location.href = 'next.html'; 'result'">x</a>
            <script>
              addEventListener('message', e => console.log('message ' + e.data));
              document.querySelector('a').click();
            </script>
            """);
        _contexts.EventLoop.RunUntilIdle();
        Assert.Equal(["message m"], messages);
        Assert.Equal("https://example.com/next.html", context.Document.Url);
        Assert.Equal("next", context.Document.Title);
        Assert.Empty(_errors);
    }

    [Fact]
    public void Scripts_ModifyTheDocument()
    {
        var document = Load("""
            <p id=p>a</p>
            <script>
              document.getElementById('p').textContent = 'b';
              document.body.appendChild(document.createElement('div')).id = 'created';
              document.title = typeof window + ' ' + (window === self) + ' ' + (document.defaultView === window);
            </script>
            """);
        Assert.Equal("b", document.GetElementById("p")!.TextContent);
        Assert.NotNull(document.GetElementById("created"));
        Assert.Equal("object true true", document.Title);
        Assert.Empty(_errors);
    }

    [Fact]
    public void EventHandlers_AndListeners()
    {
        var document = Load("""
            <a id=a onclick="document.title += 'handler;'; return false" href=#></a>
            <script>
              document.getElementById('a').addEventListener('click', e => document.title += 'listener:' + e.defaultPrevented + ';');
            </script>
            """);
        var anchor = document.GetElementById("a")!;
        var notCanceled = anchor.DispatchEvent(new Event("click", new EventInit { Cancelable = true }));
        Assert.False(notCanceled);
        Assert.Equal("handler;listener:true;", document.Title);
    }

    [Fact]
    public void EventHandlers_ParametersShadowTheElementProperties()
    {
        // HTMLScriptElement.event is the empty string: the event parameter of the handler shadows it
        var document = Load("""
            <script id=s onclick="document.title = event.type + ' ' + id + ' ' + typeof onclick"></script>
            """);
        document.GetElementById("s")!.DispatchEvent(new Event("click"));
        Assert.Equal("click s function", document.Title);
    }

    [Fact]
    public void EventHandlers_DoNotBindTheirName()
    {
        // The scope of a handler of the window is the global environment: onresize() calls the global function, not the handler
        // itself; the source text and the name of the function are the ones of the attribute (the title collapses the line breaks)
        var document = Load("""
            <body>
            <div id=d onclick="return 1"></div>
            <script>
              function onresize() { document.title += 'global;'; }
              document.body.setAttribute('onresize', 'onresize(); document.title += typeof event + ";";');
              window.dispatchEvent(new Event('resize'));
              var d = document.getElementById('d');
              document.title += d.onclick.name + ';' + d.onclick.toString();
            </script>
            """);
        Assert.Equal("global;object;onclick;function onclick(event) { return 1 }", document.Title);
        Assert.Empty(_errors);
    }

    [Fact]
    public void Errors_AreReported()
    {
        var document = Load("""
            <script>
              window.onerror = (message, source, line, column, error) => { document.title = message + '|' + (error instanceof TypeError); return true; };
            </script>
            <script>null.x</script>
            """);
        Assert.Contains("null", document.Title, StringComparison.Ordinal);
        Assert.EndsWith("|true", document.Title, StringComparison.Ordinal);
        Assert.Empty(_errors);
    }

    [Fact]
    public void UnhandledErrors_AreGivenToTheHost()
    {
        Load("<script>throw new Error('boom')</script><script>Promise.reject(new Error('rejected'))</script>");
        Assert.Equal(["Error: boom", "Error: rejected"], _errors.Select(e => e.Message));
    }

    [Fact]
    public void Timers_AndMicrotasks()
    {
        var document = Load("""
            <script>
              const log = [];
              setTimeout(() => { log.push('timeout'); document.title = log.join(','); }, 100);
              Promise.resolve().then(() => log.push('promise'));
              queueMicrotask(() => log.push('microtask'));
              requestAnimationFrame(t => log.push('frame ' + (t > 0)));
              log.push('script');
            </script>
            """);
        _clock.Advance(TimeSpan.FromMilliseconds(100));
        _contexts.EventLoop.RunUntilIdle();
        Assert.Equal("script,promise,microtask,frame true,timeout", document.Title);
    }

    [Fact]
    public void BuiltInScripts_DoNotRunThePendingMicrotasks()
    {
        // The first use of Response evaluates Fetch.js and Streams.js in the realm, while a promise reaction is pending
        var document = Load("""
            <script>
              const log = [];
              Promise.resolve().then(() => log.push('promise'));
              new Response('body');
              log.push('script');
              queueMicrotask(() => document.title = log.join(','));
            </script>
            """);
        _contexts.EventLoop.RunUntilIdle();
        Assert.Equal("script,promise", document.Title);
    }

    [Fact]
    public void BuiltInScripts_AreEvaluatedInEachRealm()
    {
        var document = Load("""
            <iframe></iframe>
            <script>
              const frame = frames[0];
              new Response('body');
              const response = new frame.Response('body');
              document.title = [Object.getPrototypeOf(response) === frame.Response.prototype, frame.Response !== Response, response instanceof frame.Response].join(',');
            </script>
            """);
        Assert.Equal("true,true,true", document.Title);
    }

    [Fact]
    public void ExternalScripts_AreLoadedByTheLoader()
    {
        var loader = new RecordingLoader();
        loader.Resources["https://example.com/a.js"] = new DocumentResource("document.title = 'external'") { Headers = [new("Content-Type", "text/javascript")] };
        var document = Load("<script src=a.js></script>", loader: loader);
        Assert.Equal("external", document.Title);
    }

    [Fact]
    public void ExternalScripts_CachedScriptIsParsedAgainWhenItsTextChanges()
    {
        // The cache of the prepared scripts is shared by the engines of the process: the URL is unique to the test
        var url = "https://example.com/cached-" + Guid.NewGuid().ToString("N") + ".js";
        using var engine = new CachingScriptEngine();
        var loader = new RecordingLoader();
        string Run(string script)
        {
            loader.Resources[url] = new DocumentResource(script) { Headers = [new("Content-Type", "text/javascript"), new("Cache-Control", "no-store")] };
            return Load($"<script src={url}></script>", engine, loader).Title;
        }

        Assert.Equal("first", Run("document.title = 'first'"));
        Assert.Equal("first", Run("document.title = 'first'"));
        Assert.Equal("second", Run("document.title = 'second'"));
        Assert.Equal("first", Run("document.title = 'first'"));
        Assert.Empty(_errors);
    }

    /// <summary>A script engine that caches the prepared external scripts for the process.</summary>
    private sealed class CachingScriptEngine : JavaScriptScriptEngine
    {
        internal override bool ShouldCacheScript(ClassicScript script) => true;
    }

    [Fact]
    public void RunningScript_IsNotReadFromOtherThreads()
    {
        // An algorithm that runs in parallel on another thread (e.g. the fetch of the script of a service worker, which may
        // report a violation of a content security policy) sees no running script, while the thread of the engine runs one
        using var engine = new ScriptLocationScriptEngine();
        var document = Load("<script>document.title = locations();</script>", engine);
        Assert.Empty(_errors);
        Assert.Equal("https://example.com/ https://example.com/ https://example.com/|null null null", document.Title);
    }

    /// <summary>A script engine whose windows have a <c>locations</c> function: the running script and the current global object, seen from the thread of the engine and from another thread.</summary>
    private sealed class ScriptLocationScriptEngine : JavaScriptScriptEngine
    {
        protected override void OnRealmCreated(GlobalScope global, JsObject globalObject)
        {
            var realm = Engine.CurrentRealm!;
            globalObject.SetProperty("locations", realm.CreateFunction("locations", 0, (_, _) =>
            {
                var current = Describe();
                var other = "";
                var thread = new Thread(() => other = Describe());
                thread.Start();
                thread.Join();
                return JsValue.FromString(current + "|" + other);
            }));
        }

        private string Describe() => (GetCurrentScriptLocation()?.Url ?? "null") + " " + ((GetCurrentGlobal() as Window)?.Document.Url ?? "null") + " " + (GetActiveScriptBaseUrl() ?? "null");
    }

    [Fact]
    public void CustomElements()
    {
        var document = Load("""
            <x-counter></x-counter>
            <script>
              customElements.define('x-counter', class extends HTMLElement {
                connectedCallback() { this.textContent = 'connected'; }
              });
            </script>
            """);
        Assert.Equal("connected", document.QuerySelector("x-counter")!.TextContent);
    }

    [Fact]
    public void CustomElements_AnchorsReflectTheNameAppendedByTheParserAfterTheConstructor()
    {
        // https://html.spec.whatwg.org/multipage/parsing.html#insert-an-element-at-the-adjusted-insertion-location: the parser
        // does not move an element inserted by its constructor
        var document = Load("""
            <div id="container"></div>
            <script>
              const log = [];
              customElements.define('named-anchor', class extends HTMLAnchorElement {
                static observedAttributes = ['name'];
                constructor() { super(); container.append(this); log.push(document.anchors.length); }
                attributeChangedCallback() { log.push(Array.from(document.anchors, a => a.name || '(empty)').join('+')); }
              }, { extends: 'a' });
            </script>
            <a is="named-anchor" name="first"></a><a is="named-anchor" name=""></a>
            <script>document.title = log.join();</script>
            """);
        Assert.Equal("0,first,1,first+(empty)", document.Title);
        Assert.Empty(_errors);
    }

    [Fact]
    public void CustomElements_ClonedIntoSelectedContent_AreUpgradedBeforeTheOldClonesAreDisconnected()
    {
        // https://html.spec.whatwg.org/multipage/form-elements.html#clone-an-option-into-a-selectedcontent: the upgrade reaction
        // of a clone is enqueued when it is cloned, before the reactions of the removal of the previous clone (the removal of
        // the selected option updates the selectedcontent in a microtask, whose reactions go to the backup element queue)
        var document = Load("""
            <body><script>
              const log = [];
              customElements.define('x-item', class extends HTMLElement {
                constructor() { super(); log.push('constructed ' + this.textContent); }
                connectedCallback() { log.push('connected ' + this.textContent + (this.closest('selectedcontent') ? ' clone' : '')); }
                disconnectedCallback() { log.push('disconnected ' + this.textContent + (this.inSelectedContent ? ' clone' : '')); }
              });
              const div = document.createElement('div');
              div.innerHTML = '<select><button><selectedcontent></selectedcontent></button><option><x-item>zero</x-item></option><option><x-item>one</x-item></option></select>';
              document.body.append(div);
              const select = div.querySelector('select');
              for (const item of select.querySelectorAll('selectedcontent x-item')) item.inSelectedContent = true;
              log.length = 0;
              select.options[0].remove();
              setTimeout(() => document.title = log.join(), 0);
            </script>
            """);
        Assert.Equal("disconnected zero,constructed one,connected one clone,disconnected zero clone", document.Title);
        Assert.Empty(_errors);
    }

    [Fact]
    public void CustomElements_InTheOmittedSubtreesOfAnOption_AreNotClonedIntoSelectedContent()
    {
        // https://html.spec.whatwg.org/multipage/form-elements.html#clone-an-option's-children: the object elements (and the other
        // elements excluded from a selectedcontent) are not cloned, so the custom elements they contain, in the shadow trees too,
        // are not created
        var document = Load("""
            <body><script>
              const log = [];
              customElements.define('x-item', class extends HTMLElement {
                constructor() { super(); log.push('constructed ' + this.id); }
              });
              const div = document.createElement('div');
              div.setHTMLUnsafe('<select><button><selectedcontent></selectedcontent></button><option>'
                + '<object><x-item id=a></x-item></object>'
                + '<span><template shadowrootmode=open shadowrootclonable><object><x-item id=b></x-item></object><b>shadow</b></template>text</span>'
                + '</option></select>');
              document.body.append(div);
              const selectedContent = div.querySelector('selectedcontent');
              setTimeout(() => document.title = log.join() + '|' + selectedContent.querySelector('object') + '|' + selectedContent.querySelector('span').shadowRoot.innerHTML, 0);
            </script>
            """);
        Assert.Equal("constructed a,constructed b|null|<b>shadow</b>", document.Title);
        Assert.Empty(_errors);
    }

    [Fact]
    public void NamedProperties_ManyNames()
    {
        // The names were looked up one by one in the elements of the document: this took several minutes
        var document = Load("""
            <!DOCTYPE html>
            <form></form>
            <script>
              const form = document.forms[0];
              form.innerHTML = Array.from({ length: 20000 }, (_, i) => `<input name=n${i}>`).join('');
              const p = document.createElement('p');
              for (let i = 0; i < 20000; i++) p.setAttribute('a' + i, '');
              let count = 0; // the named properties of a form are not enumerable
              for (const name in form) if (/^n[0-9]+$/.test(name)) count++;
              let lengths = 0;
              for (let i = 0; i < 20000; i++) lengths += p.attributes.length + form.elements.length;
              const named = object => Object.getOwnPropertyNames(object).filter(name => /^[an][0-9]+$/.test(name)).length;
              document.title = [count, named(form), named(document.all), named(p.attributes), lengths].join();
            </script>
            """);
        Assert.Equal("0,20000,20000,20000,800000000", document.Title);
        Assert.Empty(_errors);
    }

    [Fact]
    public void Observable_OperatorsTransformTheValues()
    {
        var document = Load("""
            <script>
              const source = new Observable(subscriber => {
                for (let i = 1; i <= 5; i++) subscriber.next(i);
                subscriber.complete();
              });
              const log = [];
              source.map((value, index) => value * 10 + index).filter(value => value > 20).take(2).subscribe({
                next: value => log.push(value),
                complete: () => log.push('complete'),
              });
              Promise.all([source.toArray(), source.reduce((a, b) => a + b), source.first(), source.last(), source.some(v => v > 4), source.every(v => v > 0)])
                .then(results => document.title = log.join() + '|' + results.join('|'));
            </script>
            """);
        Assert.Equal("21,32,complete|1,2,3,4,5|15|1|5|true|true", document.Title);
        Assert.Empty(_errors);
    }

    [Fact]
    public void Observable_From_ConvertsIterablesPromisesAndAsyncIterables()
    {
        var document = Load("""
            <script>
              async function* generate() { yield 'c'; yield 'd'; }
              Promise.all([
                Observable.from(['a', 'b']).toArray(),
                Observable.from(generate()).toArray(),
                Observable.from(Promise.resolve('e')).toArray(),
                Observable.from([1, 2]).flatMap(v => [v, v]).toArray(),
              ]).then(results => document.title = results.join('|') + '|' + Object.prototype.toString.call(Observable.from([])) + '|' + (() => { try { Observable.from(1); } catch (e) { return e.name; } })());
            </script>
            """);
        Assert.Equal("a,b|c,d|e|1,1,2,2|[object Observable]|TypeError", document.Title);
        Assert.Empty(_errors);
    }

    [Fact]
    public void Observable_From_AbortReportsTheErrorsOfTheReturnMethodOfTheIterator()
    {
        var document = Load("""
            <script>
              const log = [];
              window.onerror = message => { log.push(message); return true; };
              const controller = new AbortController();
              const iterable = { [Symbol.iterator]: () => ({ next: () => ({ value: 1, done: false }), return() { throw new Error('boom'); } }) };
              Observable.from(iterable).subscribe(() => controller.abort(), { signal: controller.signal });
              document.title = log.join() + '|' + controller.signal.aborted;
            </script>
            """);
        Assert.Equal("Error: boom|true", document.Title);
        Assert.Empty(_errors);
    }

    [Fact]
    public void Observable_UnsubscribingRunsTheTeardownsAndAbortsTheSignal()
    {
        var document = Load("""
            <script>
              const log = [];
              let subscriber;
              const controller = new AbortController();
              new Observable(s => {
                subscriber = s;
                s.addTeardown(() => log.push('teardown 1'));
                s.addTeardown(() => log.push('teardown 2'));
              }).subscribe(value => log.push(value), { signal: controller.signal });
              subscriber.next('a');
              controller.abort('stop');
              subscriber.next('b');
              document.title = log.join() + '|' + subscriber.active + '|' + subscriber.signal.reason;
            </script>
            """);
        Assert.Equal("a,teardown 2,teardown 1|false|stop", document.Title);
        Assert.Empty(_errors);
    }

    [Fact]
    public void Observable_FlatMap_StartsTheNextValueWhenTheInnerObservableIsComplete()
    {
        // The inner Observable of the first value is complete, but its subscribe callback still runs
        var document = Load("""
            <script>
              const log = [];
              const run = (count, late) => {
                let source;
                new Observable(s => { source = s; }).flatMap(value => new Observable(s => {
                  if (late === value) setLate = () => { s.next('late' + value); s.complete(); };
                  else { s.next(value); s.complete(); }
                  log.push('after ' + value);
                  if (value < count) source.next(value + 1);
                  if (value === count) source.complete();
                  if (value === 1 && late) setLate();
                  log.push('end ' + value);
                })).subscribe({ next: value => log.push('next ' + value), complete: () => log.push('complete') });
                source.next(1);
                log.push('|');
              };
              let setLate;
              run(3);
              run(3, 2);

              // The values that wait for the inner Observable
              let source;
              new Observable(s => { source = s; }).flatMap(value => new Observable(s => {
                if (value === 1) { source.next(2); source.next(3); source.complete(); }
                s.next(value);
                s.complete();
                log.push('end ' + value);
              })).subscribe({ next: value => log.push(value), complete: () => log.push('complete') });
              source.next(1);
              document.title = log.join();
            </script>
            """);
        Assert.Equal("next 1,after 1,next 2,after 2,next 3,after 3,complete,end 3,end 2,end 1,|,next 1,after 1,after 2,end 2,next late2,next 3,after 3,complete,end 3,end 1,|,1,2,3,complete,end 3,end 2,end 1", document.Title);
        Assert.Empty(_errors);
    }

    [Fact(DisableParallelization = true)]
    public void Observable_UnsubscribingManyObservers_IsNotSlow()
    {
        const int Count = 40_000;
        var document = Load($$"""
            <script>
              document.addEventListener('start', () => {
                const controller = new AbortController();
                const observable = new Observable(s => s.addTeardown(() => document.title = 'teardown'));
                for (let i = 0; i < {{Count}}; i++) observable.subscribe(() => {}, { signal: controller.signal });
                controller.abort();
              });
            </script>
            """);
        CpuTimeBudget.Run("unsubscribe", TimeSpan.FromSeconds(4), () =>
        {
            document.DispatchEvent(new Event("start"));
            return true;
        });
        Assert.Equal("teardown", document.Title);
        Assert.Empty(_errors);
    }

    [Fact]
    public void Observable_SignalReadAfterTheSubscriptionIsClosed_IsAborted()
    {
        var document = Load("""
            <script>
              const log = [];
              const subscribe = steps => {
                let subscriber;
                new Observable(s => { subscriber = s; steps(s); }).subscribe({ error: () => {} });
                const signal = subscriber.signal;
                log.push(signal === subscriber.signal, signal.aborted, signal.reason?.name ?? signal.reason);
              };
              subscribe(s => {});
              subscribe(s => s.complete());
              subscribe(s => s.error('failure'));
              subscribe(s => s.error(undefined));
              subscribe(s => { s.signal.onabort = () => log.push('abort ' + s.active); s.error('late'); });
              document.title = log.join();
            </script>
            """);
        Assert.Equal("true,false,,true,true,AbortError,true,true,failure,true,true,AbortError,abort false,true,true,late", document.Title);
        Assert.Empty(_errors);
    }

    [Fact]
    public void Observable_FlatMap_ManyQueuedValues()
    {
        // The inner observables of the queued values complete while they are subscribed to
        var document = Load("""
            <script>
              const values = Array.from({ length: 100000 }, (_, i) => i);
              let inOrder = true;
              Observable.from(values)
                .flatMap((x, index) => { inOrder &&= x === index; return x === 0 ? new Promise(r => setTimeout(() => r(0), 1)) : [x]; })
                .toArray()
                .then(a => { document.title = a.length + ' ' + inOrder + ' ' + a.every((x, i) => x === i); }, e => { document.title = 'failed ' + e; });
            </script>
            """);
        for (var i = 0; i < 1000 && document.Title.Length == 0; i++)
        {
            _clock.Advance(TimeSpan.FromMilliseconds(5));
            _contexts.EventLoop.RunUntilIdle();
        }

        Assert.Equal("100000 true true", document.Title);
        Assert.Empty(_errors);
    }

    [Fact]
    public void Observable_FlatMap_EndsDuringTheQueue()
    {
        var document = Load("""
            <script>
              const log = [];
              const run = (name, options, mapper) => {
                let release;
                const source = new Observable(s => { for (let i = 0; i < 5; i++) s.next(i); s.complete(); });
                source.flatMap(x => x === 0 ? new Observable(s => { release = () => s.complete(); }) : mapper(x))
                  .subscribe({ next: v => log.push(name + v), error: e => log.push(name + e), complete: () => log.push(name + 'complete') }, options);
                release();
              };
              run('a', {}, x => { if (x === 3) throw 'thrown'; return [x]; });
              run('b', {}, x => x === 3 ? new Observable(s => s.error('error')) : [x]);
              const controller = new AbortController();
              run('c', { signal: controller.signal }, x => { if (x === 3) controller.abort(); return [x]; });
              run('d', {}, x => [x, x]);
              run('e', {}, x => 0);
              document.title = log.join();
            </script>
            """);
        Assert.Equal("a1,a2,athrown,b1,b2,berror,c1,c2,d1,d1,d2,d2,d3,d3,d4,d4,dcomplete", string.Join(',', document.Title.Split(',').Where(item => item[0] != 'e')));
        Assert.Contains("eTypeError", document.Title, StringComparison.Ordinal);
        Assert.Empty(_errors);
    }

    [Fact]
    public void Observable_FlatMap_UnsubscribesFromTheCurrentInnerObservableOnly()
    {
        var document = Load("""
            <script>
              const log = [];
              const subscribers = [];
              const inner = name => new Observable(s => { subscribers.push(s); s.addTeardown(() => log.push(name + ' teardown ' + (s.signal.reason.name ?? s.signal.reason))); });
              const shared = inner('shared');
              const other = inner('other');
              const run = (inners, steps) => {
                subscribers.length = 0;
                const controller = new AbortController();
                Observable.from(inners).flatMap(x => x).subscribe({ next: v => log.push(v), error: e => log.push(e), complete: () => log.push('complete') }, { signal: controller.signal });
                steps(controller);
              };

              // The same observable twice, then another one: the abort only closes the last subscription
              run([shared, shared, other], controller => {
                subscribers[0].next('a');
                subscribers[0].complete();
                subscribers[0].next('ignored');
                subscribers[1].next('b');
                subscribers[1].complete();
                subscribers[2].next('c');
                controller.abort('stop');
                subscribers[2].next('ignored');
                log.push(subscribers.map(s => s.active).join(' '));
              });

              // The inner observable has another observer: it remains active when flatMap() is unsubscribed
              run([shared], controller => {
                shared.subscribe(v => log.push('observer ' + v));
                controller.abort('stop');
                subscribers[0].next('d');
                log.push(subscribers.length + ' ' + subscribers[0].active);
                subscribers[0].complete();
              });

              // An abort between two inner observables, and an abort once all is complete
              run([[1], shared], controller => { subscribers[0].complete(); controller.abort('stop'); });

              // The iterator of the current inner iterable is closed
              const iterable = { [Symbol.iterator]() { return { next() { return { value: 'i', done: false }; }, return() { log.push('return'); return {}; } }; } };
              Observable.from([[0], iterable]).flatMap(x => x).take(3).subscribe({ next: v => log.push(v), complete: () => log.push('complete') });
              document.title = log.join();
            </script>
            """);
        Assert.Equal("a,shared teardown AbortError,b,shared teardown AbortError,c,other teardown stop,false false false,observer d,1 true,shared teardown AbortError,1,shared teardown AbortError,complete,0,i,i,return,complete", document.Title);
        Assert.Empty(_errors);
    }

    [Fact]
    public void Observable_RejectedPromise_IsHandledByTheSubscription()
    {
        var document = Load("""
            <script>
              const log = [];
              addEventListener('unhandledrejection', e => { log.push('unhandled ' + e.reason); e.preventDefault(); });
              Observable.from(Promise.reject('a')).subscribe({ error: e => log.push('error ' + e) });
              Observable.from([1]).flatMap(() => Promise.reject('b')).toArray().catch(e => log.push('error ' + e));
              Observable.from(Promise.reject('c'));
              setTimeout(() => { document.title = log.join(); }, 1);
            </script>
            """);
        for (var i = 0; i < 1000 && document.Title.Length == 0; i++)
        {
            _clock.Advance(TimeSpan.FromMilliseconds(5));
            _contexts.EventLoop.RunUntilIdle();
        }

        Assert.Equal("error a,error b,unhandled c", document.Title);
        Assert.Empty(_errors);
    }

    [Theory]
    [InlineData("source => source.switchMap(() => inner())")]
    [InlineData("source => source.flatMap(() => inner())")]
    [InlineData("source => source.takeUntil(new Observable(() => {}))")]
    public void Observable_CompletedSubscription_IsNotKeptByTheSignal(string operation)
    {
        using var engine = new JavaScriptScriptEngine();
        var document = Load($$"""
            <script>
              const controller = new AbortController();
              const references = [];
              const inner = () => new Observable(s => { references.push(new WeakRef(s)); s.next(1); s.complete(); });
              const outer = ({{operation}})(new Observable(s => { references.push(new WeakRef(s)); window.next = () => s.next(0); window.complete = () => s.complete(); }));
              let count = 0;
              outer.subscribe({ next: () => count++ }, { signal: controller.signal });
              for (let i = 0; i < 50; i++) next();
              let completed = 0;
              for (let i = 0; i < 50; i++) inner().subscribe({ complete: () => completed++ }, { signal: controller.signal });
            </script>
            """, engine);
        Assert.Empty(_errors);
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        Assert.Equal("50 50 true", TestScriptEngines.Evaluate(engine, document.DefaultView!, "completed + ' ' + count + ' ' + (references.filter(r => r.deref() !== undefined).length <= 3)"));
    }

    [Fact]
    public void Observable_UnhandledErrorsAreReportedToTheGlobal()
    {
        var document = Load("""
            <script>
              window.onerror = (message, filename, lineno) => { document.title = message + '|' + filename + '|' + lineno; return true; };
            </script>
            <script>
              new Observable(subscriber => subscriber.error(new Error('boom'))).subscribe();
            </script>
            """);
        Assert.Equal("Error: boom|https://example.com/|5", document.Title);
        Assert.Empty(_errors);
    }

    [Fact]
    public void EventTarget_When_ObservesTheEventsUntilTheSubscriptionEnds()
    {
        var document = Load("""
            <button>Click</button>
            <script>
              const button = document.querySelector('button');
              const log = [];
              button.when('click').map(event => event.type).take(2).subscribe({ next: type => log.push(type), complete: () => log.push('complete') });
              for (let i = 0; i < 3; i++) button.click();
              document.title = log.join();
            </script>
            """);
        Assert.Equal("click,click,complete", document.Title);
        Assert.Empty(_errors);
    }

    [Fact]
    public void Observable_OfAnotherRealm_IsAnObservable()
    {
        var document = Load("""
            <iframe></iframe>
            <script>
              const observable = frames[0].eval('new Observable(subscriber => { subscriber.next(1); subscriber.complete(); })');
              Observable.prototype.map.call(observable, v => v + 1).toArray().then(values => document.title = (Observable.from(observable) === observable) + '|' + values);
            </script>
            """);
        Assert.Equal("true|2", document.Title);
        Assert.Empty(_errors);
    }

    [Fact]
    public void EventTarget_When_CreatesTheObservableInTheRelevantRealmOfThis()
    {
        // https://wicg.github.io/observable/#dom-eventtarget-when: the Observable is created in the relevant realm of this, and the
        // errors of the conversion of the arguments are thrown in the realm of the function
        var document = Load("""
            <iframe></iframe><iframe></iframe>
            <script>
              const when = frames[0].EventTarget.prototype.when;
              const observable = when.call(frames[1], 'click');
              let error;
              try { when.call(frames[1]); } catch (e) { error = e; }
              document.title = (Object.getPrototypeOf(observable) === frames[1].Observable.prototype) + '|' + (error instanceof frames[0].TypeError);
            </script>
            """);
        Assert.Equal("true|true", document.Title);
        Assert.Empty(_errors);
    }

    [Fact]
    public void Iframes_HaveTheirOwnRealm()
    {
        var document = Load("""
            <iframe></iframe>
            <script>
              const frame = frames[0];
              document.title = (frame.Array !== Array) + ' ' + (frame.parent === window) + ' ' + (window.length);
            </script>
            """);
        Assert.Equal("true true 1", document.Title);
    }

    [Fact]
    public void Iframes_TheEngineReleasesTheRealmOfARemovedIframe()
    {
        var document = Load("""
            <iframe></iframe>
            <script>
              const iframe = document.querySelector('iframe');
              const createElement = iframe.contentWindow.eval('() => document.createElement("p").localName');
              iframe.remove();
              document.title = createElement();
            </script>
            """);

        // The functions of the realm still run, but the engine keeps only the realm of the window
        Assert.Equal("p", document.Title);
        Assert.Empty(_errors);
        Assert.Single(_engine.Engine.Realms);
    }

    [Fact]
    public void BrowsingContext_TheEngineReleasesTheRealmOfADisposedBrowsingContext()
    {
        using var engine = new JavaScriptScriptEngine(TestScriptEngines.DefaultOptions);
        for (var i = 0; i < 3; i++)
        {
            using var context = new BrowsingContext(new BrowsingContextOptions { ScriptEngine = engine, TimeProvider = _clock });
            var document = context.Navigate("https://example.com/", _ => "<script>document.title = 'a'</script>");
            Assert.Equal("a", document.Title);
            Assert.Single(engine.Engine.Realms);
        }

        Assert.Empty(engine.Engine.Realms);
    }

    [Fact]
    public void CallbackInterface_TypeErrorIsCreatedAndReportedInTheRealmOfTheCallback()
    {
        // https://webidl.spec.whatwg.org/#call-a-user-objects-operation: the steps run in the associated realm of the
        // callback object (the realm that created a revoked proxy). The objects are created by the eval of the frame.
        var document = Load("""
            <iframe></iframe>
            <script>
              const frame = frames[0];
              const results = [];
              for (const resolver of [frame.eval('({})'), frame.eval('({ lookupNamespaceURI: {} })'), frame.eval('const { proxy, revoke } = Proxy.revocable({}, {}); revoke(); proxy')]) {
                let error;
                const onError = event => { error = event.error; event.preventDefault(); };
                frame.addEventListener('error', onError);
                let exception;
                try { document.evaluate('/foo:bar', document.documentElement, resolver); } catch (e) { exception = e; }
                frame.removeEventListener('error', onError);
                results.push(exception.name + ':' + (error.constructor === frame.TypeError));
              }

              document.title = results.join(' ');
            </script>
            """);
        Assert.Equal("NamespaceError:true NamespaceError:true NamespaceError:true", document.Title);
    }

    [Fact]
    public void ErrorPrototypeToString_UsesTheObjectAsTheReceiver()
    {
        var document = Load("""
            <script>
              let exception;
              try { document.createElement('1'); } catch (e) { exception = e; }
              document.title = (String(exception) === 'InvalidCharacterError: ' + exception.message) + ' | ' + String(new RangeError('r')) + ' | ' + Error.prototype.toString.call({ name: 'N' });
            </script>
            """);
        Assert.Equal("true | RangeError: r | N", document.Title);
    }

    [Fact]
    public void ObjectOwnPropertyKeys_OfAProxy_KeepOnlyTheKeysOfTheRequestedType()
    {
        var document = Load("""
            <script>
              const s = Symbol('s');
              const proxy = new Proxy({ a: 1, [s]: 2 }, { ownKeys(t) { return Reflect.ownKeys(t); } });
              document.title = [
                Object.getOwnPropertyNames(proxy).length,
                Object.getOwnPropertySymbols(proxy)[0] === s,
                Object.keys(proxy).join(),
                Object.values(proxy).join(),
                JSON.stringify(Object.entries(proxy)),
                Object.getOwnPropertyNames(proxy) instanceof Array,
                Object.keys({ b: 1, [s]: 2 }).join(),
                Object.getOwnPropertyNames.name,
              ].join(' | ');
            </script>
            """);
        Assert.Equal("1 | true | a | 1 | [[\"a\",1]] | true | b | getOwnPropertyNames", document.Title);
    }

    #region WebPlatformJavaScript_HostFunctions
    /// <summary>A script engine whose windows have a <c>hostAdd</c> function.</summary>
    private sealed class HostFunctionsScriptEngine : JavaScriptScriptEngine
    {
        protected override void OnRealmCreated(GlobalScope global, JsObject globalObject)
        {
            var realm = Engine.CurrentRealm!;
            globalObject.SetProperty("hostAdd", realm.CreateFunction("hostAdd", 2, (_, arguments) => arguments[0].AsNumber() + arguments[1].AsNumber()));
        }
    }
    #endregion

    [Fact]
    public async Task Documentation_ExchangeValues()
    {
        #region WebPlatformJavaScript_ExchangeValues
        using var engine = new JavaScriptScriptEngine();
        using var context = new BrowsingContext(new BrowsingContextOptions { ScriptEngine = engine });
        var document = await context.NavigateAsync("https://example.com/", _ => """
            <p id="price">12</p>
            <script>
              function addTax(amount, rate) { return amount * (1 + rate); }
            </script>
            """);

        // Evaluate an expression in the realm of the window
        var count = engine.Evaluate(context.Window, "document.querySelectorAll('p').length");
        Assert.Equal(1, count.AsNumber());

        // The nodes are the same objects in .NET and in JavaScript
        var price = engine.FromJsValue(context.Window, engine.Evaluate(context.Window, "document.getElementById('price')"));
        Assert.Same(document.GetElementById("price"), price);

        // Call a function of the page with .NET values
        var addTax = engine.Evaluate(context.Window, "addTax");
        var total = engine.Call(context.Window, addTax, JsValue.Undefined, engine.ToJsValue(context.Window, 100), engine.ToJsValue(context.Window, 0.2));
        Assert.Equal(120, total.AsNumber(), 6);
        #endregion
    }

    [Fact]
    public async Task Documentation_Limits()
    {
        #region WebPlatformJavaScript_Limits
        var errors = new List<ScriptError>();
        using var engine = new JavaScriptScriptEngine(new JavaScriptScriptEngineOptions
        {
            Timeout = TimeSpan.FromSeconds(2),   // per script, event listener or timer callback
            MaxStatements = 100_000,             // loop iterations and calls
            MemoryLimit = 64 * 1024 * 1024,      // bytes allocated
        });

        using var context = new BrowsingContext(new BrowsingContextOptions
        {
            ScriptEngine = engine,
            UnhandledScriptError = (_, error) => errors.Add(error),
        });

        var document = await context.NavigateAsync("https://example.com/", _ => """
            <script>while (true) { }</script>
            <p>The page goes on after the script is stopped</p>
            """);
        await context.EventLoop.RunUntilIdleAsync();

        Assert.Single(errors);
        Assert.NotNull(document.QuerySelector("p"));
        #endregion
    }

    [Fact]
    public void Form_SubmittedToAPopupWhoseInitialDocumentIsReplaced()
    {
        // WPT client-hints/critical-ch/unsafe-method.https.window.js: the navigation of the popup to its URL replaces its initial
        // document, which does not cancel the planned navigation of the form
        var loader = new RecordingLoader();
        loader.Resources["https://example.com/blank.html"] = new DocumentResource("<p>blank</p>") { Headers = [new("Content-Type", "text/html")] };
        loader.Resources["https://example.com/submit"] = new DocumentResource("<script>opener.document.title = 'submitted'</script>") { Headers = [new("Content-Type", "text/html")] };
        var document = Load("""
            <form method=post action=/submit target=popup></form>
            <script>
              window.open('/blank.html', 'popup');
              fetch('/missing').catch(() => {}).then(() => document.querySelector('form').submit());
            </script>
            """, loader: loader);

        Assert.Equal("submitted", document.Title);
        Assert.Equal("POST", loader.Requests.Single(request => request.Url == "https://example.com/submit").Method);
        Assert.Empty(_errors);
    }

    [Fact]
    public void StyleElement_FiresItsLoadEventWhenItsSheetIsReplacedDuringTheImport()
    {
        var loader = new RecordingLoader();
        loader.Resources["https://example.com/a.css"] = new DocumentResource("p { color: red }") { Headers = [new("Content-Type", "text/css")] };
        var document = Load("""
            <style id=s>@import "a.css";</style>
            <script>
              let count = 0;
              s.onload = () => document.title = ++count;
              s.textContent = 'p { color: green }';
            </script>
            """, loader: loader);

        Assert.Equal("2", document.Title);
        Assert.Empty(_errors);
    }
}
