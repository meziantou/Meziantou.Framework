using System.Collections.Concurrent;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Numerics;
using System.Text.Json.Nodes;

namespace Meziantou.Framework.JavaScriptEngine.Tests;

// The contract of the embedding API: values, scopes, threads, ownership and options.
public sealed class JsEngineEmbeddingTests
{
    [Fact]
    public void JsException_MessageConstructorsThrowAnError()
    {
        using var engine = new JsEngine();
        var realm = engine.CreateRealm();
        using (engine.Enter())
        {
            realm.GlobalObject.SetProperty("withMessage", realm.CreateFunction("withMessage", 0, (_, _) => throw new JsException("bad")));
            realm.GlobalObject.SetProperty("withInner", realm.CreateFunction("withInner", 0, (_, _) => throw new JsException("inner", new InvalidOperationException("cause"))));
            realm.GlobalObject.SetProperty("withoutMessage", realm.CreateFunction("withoutMessage", 0, (_, _) => throw new JsException()));
        }

        Assert.Equal("Error|bad|true", realm.Execute("try { withMessage(); } catch (e) { [e.name, e.message, e instanceof Error].join('|') }").AsString());
        Assert.Equal("Error|inner", realm.Execute("try { withInner(); } catch (e) { [e.name, e.message].join('|') }").AsString());
        Assert.Equal("Error|", realm.Execute("try { withoutMessage(); } catch (e) { [e.name, e.message].join('|') }").AsString());

        // Not caught by the script: the exception keeps its message, and its value is the error
        var exception = Assert.Throws<JsException>(() => realm.Execute("withMessage()"));
        Assert.Equal("bad", exception.Message);
        using (engine.Enter())
        {
            Assert.Equal("bad", exception.Value.AsObject().GetProperty("message").AsString());
        }
    }

    [Fact]
    public void JsException_ValueIsUndefinedWithoutEngine()
    {
        var exception = new JsException("bad");
        Assert.True(exception.Value.IsUndefined);
    }

    [Fact]
    public void JsValue_AccessorsCheckTheKind()
    {
        var text = JsValue.FromString("5");
        var exception = Assert.Throws<InvalidOperationException>(() => text.AsNumber());
        Assert.Equal("The value is not a number: it is a string", exception.Message);
        Assert.Throws<InvalidOperationException>(() => JsValue.Undefined.AsObject());
        Assert.Throws<InvalidOperationException>(() => JsValue.Null.AsString());
        Assert.Throws<InvalidOperationException>(() => new JsValue(1).AsBoolean());
        Assert.Throws<InvalidOperationException>(() => JsValue.True.AsBigInt());
        Assert.Throws<InvalidOperationException>(() => JsValue.True.AsSymbol());

        Assert.False(text.TryGetNumber(out _));
        Assert.True(new JsValue(2.5).TryGetNumber(out var number));
        Assert.Equal(2.5, number);
        Assert.True(text.TryGetString(out var str));
        Assert.Equal("5", str);
        Assert.False(JsValue.Null.TryGetString(out _));
        Assert.True(JsValue.False.TryGetBoolean(out var boolean));
        Assert.False(boolean);
        Assert.False(JsValue.Undefined.TryGetBoolean(out _));
    }

    [Fact]
    public void ObjectMembers_RequireAnEngineScope()
    {
        using var engine = new JsEngine();
        var realm = engine.CreateRealm();
        var obj = realm.Execute("({ data: 1, get x() { return [1, 2].map(a => a).join(); }, set y(v) { this.data = [v].map(a => a * 2)[0]; } })").AsObject();
        var proxy = realm.Execute("new Proxy({}, { get: () => [3].map(a => a).join() })").AsObject();

        foreach (var action in new Action[]
        {
            () => obj.GetProperty("data"),
            () => obj.GetProperty("x"),
            () => obj.SetProperty("y", 2),
            () => obj.ContainsProperty("x"),
            () => obj.DeleteProperty("data"),
            () => obj.GetOwnPropertyKeys(),
            () => obj.GetPrototype(),
            () => obj.TryGetOwnProperty("x", out _),
            () => proxy.GetProperty("a"),
        })
        {
            var exception = Assert.Throws<InvalidOperationException>(action);
            Assert.StartsWith("No engine is entered on the current thread", exception.Message);
        }

        using (engine.Enter())
        {
            Assert.Equal("1,2", obj.GetProperty("x").AsString());
            Assert.True(obj.SetProperty("y", 2));
            Assert.Equal(4, obj.GetProperty("data").AsNumber());
            Assert.Equal("3", proxy.GetProperty("a").AsString());
        }
    }

    [Fact]
    public void Engines_RejectTheObjectsOfAnotherEngine()
    {
        using var engine1 = new JsEngine();
        using var engine2 = new JsEngine();
        var realm1 = engine1.CreateRealm();
        var realm2 = engine2.CreateRealm();
        var function2 = realm2.Execute("(function () { return 2; })");
        var object2 = realm2.Execute("({ a: 1 })");
        var constructor2 = realm2.Execute("(class A {})");

        Assert.Throws<InvalidOperationException>(() => engine1.Call(function2, JsValue.Undefined));
        Assert.Throws<InvalidOperationException>(() => engine1.Call(realm1.Execute("(function (x) { return x; })"), JsValue.Undefined, object2));
        Assert.Throws<InvalidOperationException>(() => engine1.Construct(constructor2, []));
        Assert.Throws<InvalidOperationException>(() => engine1.RunInRealm(realm2, () => 1));
        using (engine1.Enter())
        {
            Assert.Throws<InvalidOperationException>(() => realm1.GlobalObject.SetProperty("f", function2));
            Assert.Throws<InvalidOperationException>(() => realm1.GlobalObject.SetProperty("o", object2));
            Assert.Throws<InvalidOperationException>(() => object2.AsObject().GetProperty("a"));
            Assert.Throws<InvalidOperationException>(() => realm1.GlobalObject.DefineProperty("g", JsPropertyDescriptor.Accessor(function2, JsValue.Undefined)));

            // The primitive values can be shared
            Assert.True(realm1.GlobalObject.SetProperty("s", realm2.Execute("'text'")));
        }

        // The realms of the same engine share their objects
        var realm1b = engine1.CreateRealm();
        using (engine1.Enter())
        {
            Assert.True(realm1b.GlobalObject.SetProperty("f", realm1.Execute("(function () { return 'first'; })")));
        }

        Assert.Equal("first", realm1b.Execute("f()").AsString());
        Assert.Equal(2, engine2.Call(function2, JsValue.Undefined).AsNumber());
    }

    [Fact]
    public async Task Engine_RejectsConcurrentAccess()
    {
        using var engine = new JsEngine();
        var realm = engine.CreateRealm();
        using var entered = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        using (engine.Enter())
        {
            realm.GlobalObject.SetProperty("block", realm.CreateFunction("block", 0, (_, _) =>
            {
                entered.Set();
                release.Wait(TimeSpan.FromSeconds(30));
                return JsValue.Undefined;
            }));
        }

        var running = Task.Run(() => realm.Execute("block(); 1"));
        Assert.True(entered.Wait(TimeSpan.FromSeconds(30)));
        try
        {
            var exception = await Task.Run(() => Assert.Throws<InvalidOperationException>(() => realm.Execute("2")));
            Assert.StartsWith("The engine is used by another thread", exception.Message);
            await Task.Run(() => Assert.Throws<InvalidOperationException>(() => engine.Enter()));
            await Task.Run(() => Assert.Throws<InvalidOperationException>(() => engine.EnterExecutionScope()));
        }
        finally
        {
            release.Set();
        }

        Assert.Equal(1, (await running).AsNumber());

        // Once the first thread has left the engine, another thread can use it
        Assert.Equal(3, (await Task.Run(() => realm.Execute("3"))).AsNumber());
    }

    /// <summary>Runs actions on a thread of their own, one after the other: the tests control which thread uses the engine.</summary>
    private sealed class WorkerThread : IDisposable
    {
        private readonly BlockingCollection<Action> _actions = [];
        private readonly Thread _thread;

        public WorkerThread()
        {
            _thread = new Thread(() =>
            {
                foreach (var action in _actions.GetConsumingEnumerable())
                {
                    action();
                }
            })
            { IsBackground = true };
            _thread.Start();
        }

        public Task<T> RunAsync<T>(Func<T> function)
        {
            var completion = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
            _actions.Add(() =>
            {
                try
                {
                    completion.SetResult(function());
                }
                catch (Exception ex)
                {
                    completion.SetException(ex);
                }
            });
            return completion.Task.WaitAsync(TimeSpan.FromMinutes(1));
        }

        public Task<bool> RunAsync(Action action) => RunAsync(() =>
        {
            action();
            return true;
        });

        public void Dispose()
        {
            _actions.CompleteAdding();
            _thread.Join();
            _actions.Dispose();
        }
    }

    [Fact]
    public async Task Enter_ScopeDisposedOnAnotherThread()
    {
        using var engine = new JsEngine();
        var realm = engine.CreateRealm();
        var obj = realm.Execute("({ a: 1 })").AsObject();
        using var first = new WorkerThread();
        using var second = new WorkerThread();

        // using (engine.Enter()) { await ...; }: the thread that disposes the scope is not the one that entered it
        var scope = await first.RunAsync(engine.Enter);
        Assert.Equal(1, await first.RunAsync(() => obj.GetProperty("a").AsNumber()));
        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() => second.RunAsync(scope.Dispose));
        Assert.StartsWith("The scope of the engine is disposed on another thread than the one that entered it", exception.Message);

        // The first thread no longer uses the engine
        exception = await Assert.ThrowsAsync<InvalidOperationException>(() => first.RunAsync(() => obj.GetProperty("a")));
        Assert.StartsWith("No engine is entered on the current thread", exception.Message);
        await Assert.ThrowsAsync<InvalidOperationException>(() => first.RunAsync(() => realm.FromDotNet(new[] { 1 })));

        // One thread at a time can enter the engine, the first thread as the others
        var otherScope = await second.RunAsync(engine.Enter);
        exception = await Assert.ThrowsAsync<InvalidOperationException>(() => first.RunAsync(() => realm.Execute("1")));
        Assert.StartsWith("The engine is used by another thread", exception.Message);
        await Assert.ThrowsAsync<InvalidOperationException>(() => first.RunAsync(engine.Enter));
        await second.RunAsync(otherScope.Dispose);

        // The scopes of the first thread do not restore the engine it did not leave
        Assert.Equal(1, await first.RunAsync(() => realm.Execute("1").AsNumber()));
        exception = await Assert.ThrowsAsync<InvalidOperationException>(() => first.RunAsync(() => obj.GetProperty("a")));
        Assert.StartsWith("No engine is entered on the current thread", exception.Message);
        Assert.Equal(1, await second.RunAsync(() => realm.Execute("1").AsNumber()));

        // A scope can be moved to other threads when the one that entered it disposes it
        scope = await first.RunAsync(engine.Enter);
        await Task.Yield();
        await first.RunAsync(scope.Dispose);
        Assert.Equal(1, await second.RunAsync(() => realm.Execute("1").AsNumber()));

        // The default value is not a scope of an engine
        default(JsEngineScope).Dispose();
    }

    [Fact]
    public async Task Enter_InnerScopeDisposedOnAnotherThread()
    {
        using var engine = new JsEngine();
        var realm = engine.CreateRealm();
        using var first = new WorkerThread();
        using var second = new WorkerThread();

        // The outer scope, still open, keeps the engine: the other thread does not get it
        var outer = await first.RunAsync(engine.Enter);
        var inner = await first.RunAsync(engine.Enter);
        await Assert.ThrowsAsync<InvalidOperationException>(() => second.RunAsync(inner.Dispose));
        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() => second.RunAsync(() => realm.Execute("1")));
        Assert.StartsWith("The engine is used by another thread", exception.Message);
        Assert.Equal(1, await first.RunAsync(() => realm.Execute("1").AsNumber()));
        await first.RunAsync(outer.Dispose);
        Assert.Equal(1, await second.RunAsync(() => realm.Execute("1").AsNumber()));
    }

    [Fact]
    public async Task Enter_ScopeDisposedOnAnotherThreadWhileTheEngineRuns()
    {
        using var engine = new JsEngine();
        var realm = engine.CreateRealm();
        using var first = new WorkerThread();
        using var second = new WorkerThread();
        using var started = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        var scope = await first.RunAsync(engine.Enter);
        var running = first.RunAsync(() =>
        {
            realm.GlobalObject.SetProperty("block", realm.CreateFunction("block", 0, (_, _) =>
            {
                started.Set();
                release.Wait(TimeSpan.FromMinutes(1));
                return JsValue.Undefined;
            }));
            return realm.Execute("block(); 1").AsNumber();
        });
        Assert.True(started.Wait(TimeSpan.FromMinutes(1)));

        // The engine cannot be given to another thread: it is never used by two threads
        await Assert.ThrowsAsync<InvalidOperationException>(() => second.RunAsync(scope.Dispose));
        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() => second.RunAsync(() => realm.Execute("2")));
        Assert.StartsWith("The engine cannot be used anymore", exception.Message);
        release.Set();
        Assert.Equal(1, await running);
        foreach (var thread in new[] { first, second })
        {
            exception = await Assert.ThrowsAsync<InvalidOperationException>(() => thread.RunAsync(() => realm.Execute("2")));
            Assert.StartsWith("The engine cannot be used anymore", exception.Message);
        }
    }

    [Fact]
    public async Task EnterExecutionScope_DisposedOnAnotherThread()
    {
        using var engine = new JsEngine();
        var realm = engine.CreateRealm();
        using var first = new WorkerThread();
        using var second = new WorkerThread();
        var scope = await first.RunAsync(() => engine.EnterExecutionScope(new JsExecutionLimits { MaxStatements = 10 }));
        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() => second.RunAsync(scope.Dispose));
        Assert.StartsWith("The scope of the engine is disposed on another thread than the one that entered it", exception.Message);

        // The scope is over: its limits no longer apply, and the engine is free
        foreach (var thread in new[] { second, first })
        {
            Assert.Equal(100, await thread.RunAsync(() => realm.Execute("let n = 0; for (let i = 0; i < 100; i++) n++; n").AsNumber()));
            await thread.RunAsync(() => realm.Execute("globalThis.x = 1"));
            realm = engine.CreateRealm();
        }

        // An inner scope: the engine does not know when its entry ends
        var outer = await first.RunAsync(engine.Enter);
        scope = await first.RunAsync(() => engine.EnterExecutionScope());
        await Assert.ThrowsAsync<InvalidOperationException>(() => second.RunAsync(scope.Dispose));
        await first.RunAsync(outer.Dispose);
        exception = await Assert.ThrowsAsync<InvalidOperationException>(() => first.RunAsync(() => realm.Execute("1")));
        Assert.StartsWith("The engine cannot be used anymore", exception.Message);
    }

    [Fact]
    public async Task Engine_NeverRunsOnTwoThreadsAfterAnAwaitInAScope()
    {
        using var engine = new JsEngine();
        var realm = engine.CreateRealm();
        using var first = new WorkerThread();
        using var second = new WorkerThread();
        var scope = await first.RunAsync(engine.Enter);
        await Assert.ThrowsAsync<InvalidOperationException>(() => second.RunAsync(scope.Dispose));

        // Both threads use the engine as fast as they can: an execution is refused, or it is the only one
        var running = 0;
        var overlaps = 0;
        using (engine.Enter())
        {
            realm.GlobalObject.SetProperty("enter", realm.CreateFunction("enter", 0, (_, _) =>
            {
                if (Interlocked.Increment(ref running) != 1)
                {
                    Interlocked.Increment(ref overlaps);
                }

                Thread.SpinWait(50);
                Interlocked.Decrement(ref running);
                return JsValue.Undefined;
            }));
        }

        var script = JsPreparedScript.Parse("enter()");
        void Loop()
        {
            for (var i = 0; i < 5_000; i++)
            {
                try
                {
                    realm.Execute(script);
                }
                catch (InvalidOperationException)
                {
                }
            }
        }

        await Task.WhenAll(first.RunAsync(Loop), second.RunAsync(Loop));
        Assert.Equal(0, overlaps);
    }

    [Fact]
    public void Engine_AllowsReentryOnTheOwningThread()
    {
        using var engine1 = new JsEngine();
        using var engine2 = new JsEngine();
        var realm1 = engine1.CreateRealm();
        var realm2 = engine2.CreateRealm();
        using (engine1.Enter())
        {
            // A callback of engine 1 uses engine 2, which calls back into engine 1
            realm1.GlobalObject.SetProperty("viaEngine2", realm1.CreateFunction("viaEngine2", 0, (_, _) =>
            {
                using (engine1.Enter())
                {
                    _ = realm1.Execute("1");
                }

                return realm2.Execute("realm1Again()").AsNumber() + 1;
            }));
        }

        using (engine2.Enter())
        {
            realm2.GlobalObject.SetProperty("realm1Again", realm2.CreateFunction("realm1Again", 0, (_, _) => realm1.Execute("40")));
        }

        Assert.Equal(41, realm1.Execute("viaEngine2()").AsNumber());
    }

    [Fact]
    public async Task Engines_RunConcurrentlyOnTheirOwnThreads()
    {
        var results = await Task.WhenAll(Enumerable.Range(0, 4).Select(i => Task.Run(() =>
        {
            using var engine = new JsEngine();
            var realm = engine.CreateRealm();
            double sum = 0;
            for (var j = 0; j < 50; j++)
            {
                sum += realm.Execute($"let s{j} = 0; for (let k = 0; k < 1000; k++) s{j} += {i}; s{j}").AsNumber();
            }

            return sum;
        })));

        Assert.Equal([0d, 50_000d, 100_000d, 150_000d], results);
    }

    [Fact]
    public void Options_AreCopiedByTheEngine()
    {
        var options = new JsEngineOptions { MaxStatements = 1_000 };
        using var engine1 = new JsEngine(options);
        options.MaxStatements = null;
        using var engine2 = new JsEngine(options);

        // Changing the options after the creation of an engine does not change it
        Assert.NotSame(options, engine1.Options);
        Assert.Equal(1_000, engine1.Options.MaxStatements);
        var realm1 = engine1.CreateRealm();
        Assert.Throws<JsTerminationException>(() => realm1.Execute("for (let i = 0; i < 10_000; i++) {}"));
        Assert.Equal(10_000, engine2.CreateRealm().Execute("let i = 0; for (; i < 10_000; i++) {} i").AsNumber());

        // The limits of an engine can be changed through its options
        engine1.Options.MaxStatements = null;
        Assert.Equal(10_000, realm1.Execute("let i = 0; for (; i < 10_000; i++) {} i").AsNumber());
    }

    [Fact]
    public void Options_ConfigurationCannotChangeAfterCreation()
    {
        var host = new JsHost();
        var options = new JsEngineOptions { Host = host, TimeZone = "Europe/Paris", DefaultLocale = "fr-FR" };
        using var engine = new JsEngine(options);
        var realm = engine.CreateRealm();
        Assert.Same(host, engine.Options.Host);
        Assert.Equal("Europe/Paris", engine.Options.TimeZone);

        Assert.Throws<InvalidOperationException>(() => engine.Options.Host = null);
        Assert.Throws<InvalidOperationException>(() => engine.Options.TimeZone = "UTC");
        Assert.Throws<InvalidOperationException>(() => engine.Options.DefaultLocale = "en-US");
        Assert.Throws<InvalidOperationException>(() => engine.Options.ModuleLoader = null);
        Assert.Throws<InvalidOperationException>(() => engine.Options.TimeProvider = TimeProvider.System);

        // The time zone of the options given to the constructor can still change: it does not change the engine
        options.TimeZone = "UTC";
        Assert.Equal("Europe/Paris", realm.Execute("Intl.DateTimeFormat().resolvedOptions().timeZone").AsString());
    }

    [Fact]
    public void Options_CopyHasAllTheProperties()
    {
        // A new option must be copied by CreateEngineCopy
        var options = new JsEngineOptions
        {
            RecursionLimit = 12,
            Timeout = TimeSpan.FromSeconds(3),
            MemoryLimit = 4,
            MaxStatements = 5,
            RegExpTimeout = TimeSpan.FromSeconds(6),
            MaxBigIntBitLength = 1 << 20,
            CanBlock = false,
            CancellationToken = new CancellationToken(canceled: true),
            TimeProvider = new FixedTimeProvider(),
            Random = new Random(8),
            TimeZone = "Europe/Paris",
            DefaultLocale = "fr-FR",
            ModuleLoader = new NoModuleLoader(),
            Host = new JsHost(),
            EnableV8StackTraceApi = true,
            ExposeExceptionDetails = true,
            AllowStringCompilation = false,
            EnableCompilation = false,
            CompilationThreshold = 7,
            Debugger = new NoDebugger(),
        };

        using var engine = new JsEngine(options);
        var defaults = new JsEngineOptions();
        foreach (var property in typeof(JsEngineOptions).GetProperties())
        {
            Assert.NotEqual(property.GetValue(defaults), property.GetValue(options));
            Assert.Equal(property.GetValue(options), property.GetValue(engine.Options));
        }
    }

    [Fact]
    public void JsArray_IndexedAccess()
    {
        #region JavaScriptEngine_ArrayIndexer
        using var engine = new JsEngine();
        var realm = engine.CreateRealm();
        var array = (JsArray)realm.Execute("const a = [10, , 30]; Object.defineProperty(a, 3, { get() { return this[0] * 4; }, enumerable: true }); a").AsObject();

        using (engine.Enter())
        {
            // The indexer reads and writes the elements as array[index] does: a hole reads the prototype chain, a getter runs
            Assert.Equal(10, array[0].AsNumber());
            Assert.True(array[1].IsUndefined);
            Assert.Equal(40, array[3].AsNumber());

            // Writing past the end extends the array
            array[5] = "six";
            Assert.Equal(6u, array.Length);

            // ToArray copies the elements: the holes are undefined
            var elements = array.ToArray();
            Assert.Equal("10,undefined,30,40,undefined,six", string.Join(',', elements.Select(element => element.ToString())));
        }
        #endregion

        using (engine.Enter())
        {
            realm.Execute("Array.prototype[1] = 'inherited'");
            Assert.Equal("inherited", array[1].AsString());
            Assert.Equal("inherited", array.ToArray()[1].AsString());

            // The largest array index
            array[4_294_967_294] = 1;
            Assert.Equal(4_294_967_295u, array.Length);
            Assert.Throws<ArgumentOutOfRangeException>(() => array[uint.MaxValue]);
            Assert.Throws<InvalidOperationException>(() => array.ToArray());

            var frozen = (JsArray)realm.Execute("Object.freeze([1])").AsObject();
            var exception = Assert.Throws<JsException>(() => frozen[0] = 2);
            Assert.StartsWith("TypeError", exception.Message);

            // A getter that changes the array during the copy: the length was read before
            var growing = (JsArray)realm.Execute("const g = [1, 2]; Object.defineProperty(g, 0, { get() { g.push(3); g[1] = 20; return 1; } }); g").AsObject();
            Assert.Equal("1,20", string.Join(',', growing.ToArray().Select(element => element.ToString())));
        }

        Assert.Throws<InvalidOperationException>(() => array[0]);
    }

    [Fact]
    public void Symbols_CreateAndRegistry()
    {
        #region JavaScriptEngine_Symbols
        using var engine = new JsEngine();
        var realm = engine.CreateRealm();

        // A new symbol is a unique property key
        var secret = JsSymbol.Create("secret");
        using (engine.Enter())
        {
            realm.GlobalObject.SetProperty(secret, 42);
            realm.GlobalObject.SetProperty("secretKey", secret);
        }

        Assert.Equal(42, realm.Execute("globalThis[secretKey]").AsNumber());
        Assert.Equal("undefined", realm.Execute("typeof globalThis[Symbol('secret')]").AsString());

        // The symbols of the registry are the ones of Symbol.for, in all the realms of the engine
        var shared = engine.GetRegisteredSymbol("app.id");
        Assert.True(shared.IsRegistered);
        Assert.Same(shared, realm.Execute("Symbol.for('app.id')").AsSymbol());
        Assert.Same(shared, engine.CreateRealm().Execute("Symbol.for('app.id')").AsSymbol());
        #endregion

        Assert.False(secret.IsRegistered);
        Assert.NotSame(JsSymbol.Create("secret"), secret);
        Assert.Null(JsSymbol.Create().Description);
        Assert.Equal("app.id", realm.Execute("Symbol.keyFor(Symbol.for('app.id'))").AsString());

        // Another engine has its own registry
        using var otherEngine = new JsEngine();
        Assert.NotSame(shared, otherEngine.GetRegisteredSymbol("app.id"));

        // The well-known symbols
        Assert.Same(JsSymbol.Species, realm.Execute("Symbol.species").AsSymbol());
        Assert.Same(JsSymbol.IsConcatSpreadable, realm.Execute("Symbol.isConcatSpreadable").AsSymbol());
        Assert.Same(JsSymbol.Match, realm.Execute("Symbol.match").AsSymbol());
        Assert.Same(JsSymbol.MatchAll, realm.Execute("Symbol.matchAll").AsSymbol());
        Assert.Same(JsSymbol.Replace, realm.Execute("Symbol.replace").AsSymbol());
        Assert.Same(JsSymbol.Search, realm.Execute("Symbol.search").AsSymbol());
        Assert.Same(JsSymbol.Split, realm.Execute("Symbol.split").AsSymbol());
        Assert.Same(JsSymbol.Dispose, realm.Execute("Symbol.dispose").AsSymbol());
        Assert.Same(JsSymbol.AsyncDispose, realm.Execute("Symbol.asyncDispose").AsSymbol());
        Assert.Same(JsSymbol.Metadata, realm.Execute("Symbol.metadata").AsSymbol());

        // A symbol works as a key in any engine (the objects do not)
        var otherRealm = otherEngine.CreateRealm();
        using (otherEngine.Enter())
        {
            otherRealm.GlobalObject.SetProperty(secret, "other");
        }

        Assert.Equal("other", otherEngine.Call(otherRealm.Execute("(o, k) => o[k]"), JsValue.Undefined, otherRealm.GlobalThis, secret).AsString());
    }

    [Fact]
    public void JsException_JavaScriptStackTrace()
    {
        #region JavaScriptEngine_ExceptionStackTrace
        using var engine = new JsEngine();
        var realm = engine.CreateRealm();
        var exception = Assert.Throws<JsException>(() => realm.Execute("""
            function parse(text) {
              throw new SyntaxError('Unexpected ' + text);
            }
            function load() {
              return parse('}');
            }
            load();
            """, "loader.js"));

        // The JavaScript frames, the innermost first: the first one is where the error was created
        Assert.Equal("""
                at parse (loader.js:2:13)
                at load (loader.js:5:10)
                at loader.js:7:1
            """, exception.JavaScriptStackTrace);
        #endregion

        // ToString includes the JavaScript frames
        Assert.Contains("JavaScript stack trace:", exception.ToString());

        // A thrown primitive has no stack trace
        exception = Assert.Throws<JsException>(() => realm.Execute("function f() { throw 42; } f()"));
        Assert.Null(exception.JavaScriptStackTrace);
        Assert.DoesNotContain("JavaScript stack trace:", exception.ToString());

        // An error created by the host when no script runs has no frames
        using (engine.Enter())
        {
            Assert.Equal("", realm.CreateException(JsErrorType.TypeError, "x").JavaScriptStackTrace);
        }

        // The stack trace is the one captured when the error was created, even when the script replaced its stack property
        exception = Assert.Throws<JsException>(() => realm.Execute("const e = new Error('x'); e.stack = 'custom'; throw e;"));
        Assert.Equal("    at <anonymous>:1:15", exception.JavaScriptStackTrace);
    }

    [Fact]
    public void V8StackTraceApi_IsDisabledByDefault()
    {
        using var engine = new JsEngine();
        Assert.Equal("undefined,undefined", engine.CreateRealm().Execute("[typeof Error.captureStackTrace, typeof Error.stackTraceLimit].join()").AsString());
    }

    [Fact]
    public void V8StackTraceApi_CaptureStackTrace()
    {
        #region JavaScriptEngine_CaptureStackTrace
        using var engine = new JsEngine(new JsEngineOptions { EnableV8StackTraceApi = true });
        var realm = engine.CreateRealm();
        var stack = realm.Execute("""
            class HttpError {
              constructor(status) {
                this.name = 'HttpError';
                this.message = 'Status ' + status;
                // Omit the frames of the constructor
                Error.captureStackTrace(this, HttpError);
              }
            }
            function request() { return new HttpError(404); }
            request().stack
            """, "http.js").AsString();

        Assert.Equal("HttpError: Status 404\n    at request (http.js:9:33)\n    at http.js:10:1", stack);
        #endregion

        Assert.Equal("true,false,true,string", realm.Execute("""
            const target = {};
            Error.captureStackTrace(target);
            const d = Object.getOwnPropertyDescriptor(target, 'stack');
            [d.writable, d.enumerable, d.configurable, typeof d.value].join()
            """).AsString());
        Assert.Equal("10,true,true", realm.Execute("const l = Object.getOwnPropertyDescriptor(Error, 'stackTraceLimit'); [l.value, l.writable, l.enumerable].join()").AsString());
        Assert.Equal("TypeError", realm.Execute("try { Error.captureStackTrace(1); } catch (e) { e.name }").AsString());

        // The limit applies to the errors and to captureStackTrace; a constructor that is not on the stack gives no frame
        Assert.Equal(2, realm.Execute("""
            Error.stackTraceLimit = 1;
            function a() { return new Error('x').stack; }
            function b() { return a(); }
            b().split('\n').length
            """).AsNumber());
        Assert.Equal(1, realm.Execute("Error.stackTraceLimit = 0; (function f() { return new Error('x').stack; })().split('\\n').length").AsNumber());
        Assert.Equal(1, realm.Execute("Error.stackTraceLimit = 'x'; (function f() { return new Error('x').stack; })().split('\\n').length").AsNumber());
        Assert.Equal(1, realm.Execute("Error.stackTraceLimit = 10; const o = {}; (function f() { Error.captureStackTrace(o, function notOnStack() {}); })(); o.stack.split('\\n').length").AsNumber());

        // An error object gets the stack in its internal slot too, and another realm can capture the stack of an object
        Assert.Equal("Error: y\n    at g (<anonymous>:1:48)\n    at <anonymous>:1:72", realm.Execute("const e = new Error('y'); function g() { Error.captureStackTrace(e); } g(); e.stack").AsString());
        var otherRealm = engine.CreateRealm();
        using (engine.Enter())
        {
            otherRealm.GlobalObject.SetProperty("target", realm.CreateObject());
        }

        Assert.Equal("Error\n    at <anonymous>:1:7", otherRealm.Execute("Error.captureStackTrace(target); target.stack").AsString());
        Assert.Equal("Custom: text", realm.Execute("const c = { name: 'Custom', message: 'text' }; Error.stackTraceLimit = 0; Error.captureStackTrace(c); c.stack").AsString());
    }

    [Fact]
    public void AllowStringCompilation_False()
    {
        using var engine = new JsEngine(new JsEngineOptions { AllowStringCompilation = false });
        var realm = engine.CreateRealm();
        Assert.Equal("EvalError,EvalError,EvalError,EvalError,3", realm.Execute("""
            const errors = [];
            try { eval('1'); } catch (e) { errors.push(e.name); }
            try { (0, eval)('1'); } catch (e) { errors.push(e.name); }
            try { new Function('return 1'); } catch (e) { errors.push(e.name); }
            try { new ShadowRealm().evaluate('1'); } catch (e) { errors.push(e.constructor.name); }
            // Code that is not given as a string runs
            errors.push([1, 2].map(x => x + 1).at(-1));
            errors.join()
            """).AsString());
    }

    [Fact]
    public void Engines_RejectTheObjectsWithoutNamedPropertiesOfAnotherEngine()
    {
        using var engine1 = new JsEngine();
        using var engine2 = new JsEngine();
        var realm1 = engine1.CreateRealm();
        var realm2 = engine2.CreateRealm();
        realm1.Execute("globalThis.take = () => {}");
        foreach (var code in new[]
        {
            "[{ a: 1 }]",
            "[]",
            "({})",
            "({ 0: 1 })",
            "new Proxy({}, {})",
            "new Proxy(Object.create(null), {})",
            "Object.create([])",
            "(function () { return arguments; })()",
            "new Uint8Array(2)",
            "new Map()",
            "new Error()",
            "Promise.resolve()",
            "Object.create(null, { a: { value: 1 } })",
            "const big = Object.create(null); for (let i = 0; i < 100; i++) big['p' + i] = i; big",
            "Object.prototype",
            "globalThis",
        })
        {
            var value = realm2.Execute(code);
            using (engine1.Enter())
            {
                Assert.Throws<InvalidOperationException>(() => realm1.GlobalObject.SetProperty("o", value));
                Assert.Throws<InvalidOperationException>(() => realm1.CreateArray([value]));
                Assert.Throws<InvalidOperationException>(() => realm1.CreateObject(value.AsObject()));
            }

            Assert.Throws<InvalidOperationException>(() => engine1.Call(realm1.Execute("take"), JsValue.Undefined, value));
        }

        // The search of the owner ends when a proxy makes a cycle in the prototype chain
        var cyclic = realm1.Execute("const cyclic = Object.create(null); Object.setPrototypeOf(cyclic, new Proxy(cyclic, {})); cyclic");
        using (engine1.Enter())
        {
            Assert.True(realm1.GlobalObject.SetProperty("o", cyclic));
        }
    }

    [Fact]
    public void Engines_AnErrorOfAnotherEngineBecomesALocalError()
    {
        #region JavaScriptEngine_TwoEngines
        using var engine = new JsEngine();
        using var otherEngine = new JsEngine();
        var realm = engine.CreateRealm();
        var otherRealm = otherEngine.CreateRealm();
        using (engine.Enter())
        {
            realm.GlobalObject.SetProperty("runInOther", realm.CreateFunction("runInOther", (string code) => { otherRealm.Execute(code); }));
        }

        // The script gets an error of its own realm, with the name and the message of the error of the other engine
        Assert.Equal("TypeError: Not a user|true", realm.Execute("""
            try { runInOther('throw new TypeError("Not a user")'); } catch (e) { `${e}|${e instanceof TypeError}` }
            """).AsString());
        #endregion

        // The global object of the other engine cannot be reached
        realm.Execute("try { runInOther('null.x'); } catch (e) { e.constructor.constructor('return globalThis')().secret = 1; }");
        Assert.Equal("undefined", otherRealm.Execute("typeof secret").AsString());
        Assert.Equal(1, realm.Execute("secret").AsNumber());

        Assert.Equal("Custom: m|true|true", realm.Execute("""
            try { runInOther('class Custom extends Error { }; Custom.prototype.name = "Custom"; throw new Custom("m")'); } catch (e) { `${e}|${e instanceof Error}|${e.constructor === Error}` }
            """).AsString());
        Assert.Equal("AggregateError: m|true", realm.Execute("try { runInOther('throw new AggregateError([{}], \"m\")'); } catch (e) { `${e}|${e.constructor === Error}` }").AsString());
        Assert.Equal("true|false", realm.Execute("try { runInOther('throw { code: 1 }'); } catch (e) { `${e instanceof Error}|${'code' in e}` }").AsString());
        Assert.Equal("true", realm.Execute("try { runInOther('throw [() => 1]'); } catch (e) { `${e instanceof Error}` }").AsString());

        // The primitive values are not changed
        Assert.Equal("text", realm.Execute("try { runInOther('throw \"text\"'); } catch (e) { e }").AsString());

        // The host gets the error of the other engine as the inner exception
        var exception = Assert.Throws<JsException>(() => realm.Execute("runInOther('null.x')"));
        Assert.StartsWith("TypeError", exception.Message);
        var innerException = Assert.IsType<JsException>(exception.InnerException);
        Assert.Equal(innerException.Message, exception.Message);
        using (otherEngine.Enter())
        {
            Assert.Equal("TypeError", innerException.Value.AsObject().GetProperty("name").AsString());
        }

        // An error of another realm of the same engine is not changed
        var secondRealm = engine.CreateRealm();
        using (engine.Enter())
        {
            realm.GlobalObject.SetProperty("runInSecond", realm.CreateFunction("runInSecond", (string code) => { secondRealm.Execute(code); }));
            realm.GlobalObject.SetProperty("second", secondRealm.GlobalObject);
        }

        Assert.True(realm.Execute("try { runInSecond('null.x'); } catch (e) { e instanceof second.TypeError }").AsBoolean());
    }

    [Fact]
    public async Task Engines_TheValuesOfTheHostCallbacksAreChecked()
    {
        using var engine = new JsEngine();
        using var otherEngine = new JsEngine();
        var realm = engine.CreateRealm();
        var otherRealm = otherEngine.CreateRealm();
        var start = new TaskCompletionSource();
        using (engine.Enter())
        {
            realm.GlobalObject.SetProperty("getOther", realm.CreateFunction("getOther", (string code) => otherRealm.Execute(code)));
            realm.GlobalObject.SetProperty("Other", realm.CreateConstructor("Other", 1, (_, arguments, _) => otherRealm.Execute(arguments[0].AsString())));
            realm.GlobalObject.SetProperty("host", new ThrowingHostObject(realm.ObjectPrototype, () => otherRealm.Execute("null.x")));
            realm.GlobalObject.SetProperty("getOtherLater", realm.CreateFunction("getOtherLater", 1, (_, arguments) =>
            {
                // The task completes after the script: the error of a completed task comes out of CreatePromise
                var code = arguments[0].AsString();
                start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                return realm.CreatePromise(ExecuteLater(start.Task, code));
            }));
            realm.GlobalObject.SetProperty("getOtherCompleted", realm.CreateFunction("getOtherCompleted", 1, (_, arguments) => realm.CreatePromise(Task.FromResult(otherRealm.Execute(arguments[0].AsString())))));
        }

        // Returning an object of another engine is an error of the host, as giving it to SetProperty
        Assert.Throws<InvalidOperationException>(() => realm.Execute("try { getOther('({ a: 1 })'); } catch { }"));
        Assert.Throws<InvalidOperationException>(() => realm.Execute("getOther('[{}]')"));
        Assert.Throws<InvalidOperationException>(() => realm.Execute("new Other('[{}]')"));
        Assert.Equal(1, realm.Execute("getOther('1')").AsNumber());

        // The errors of the other callbacks of the host
        Assert.Equal("TypeError|true|true", realm.Execute("try { host.property; } catch (e) { `${e.name}|${e instanceof TypeError}|${e.constructor === TypeError}` }").AsString());
        Assert.Equal("TypeError|true", realm.Execute("try { new Other('null.x'); } catch (e) { `${e.name}|${e instanceof TypeError}` }").AsString());

        // The promise of a task
        var promise = realm.Execute("getOtherLater('null.x').catch(e => `${e.name}|${e instanceof TypeError}`)");
        start.SetResult();
        Assert.Equal("TypeError|true", (await engine.RunUntilSettledAsync(promise)).AsString());
        promise = realm.Execute("getOtherLater('({ a: 1 })')");
        start.SetResult();
        await Assert.ThrowsAsync<InvalidOperationException>(() => engine.RunUntilSettledAsync(promise));
        Assert.Throws<InvalidOperationException>(() => realm.Execute("getOtherCompleted('({ a: 1 })')"));

        async Task<JsValue> ExecuteLater(Task start, string code)
        {
            await start;
            return otherRealm.Execute(code);
        }
    }

    private sealed class ThrowingHostObject(JsObject prototype, Action action) : JsHostObject(prototype)
    {
        protected override JsValue GetCore(JsPropertyKey key, JsValue receiver)
        {
            action();
            return JsValue.Undefined;
        }
    }

    [Fact]
    public void Marshalling_FromDotNet()
    {
        #region JavaScriptEngine_FromDotNet
        using var engine = new JsEngine();
        var realm = engine.CreateRealm();
        using (engine.Enter())
        {
            var order = new Dictionary<string, object?>
            {
                ["id"] = "A-12",
                ["date"] = new DateTimeOffset(2024, 5, 1, 0, 0, 0, TimeSpan.Zero),
                ["lines"] = new[]
                {
                    new Dictionary<string, object?> { ["sku"] = "pen", ["quantity"] = 2, ["price"] = 1.5m },
                    new Dictionary<string, object?> { ["sku"] = "ink", ["quantity"] = 1, ["price"] = 4m },
                },
                ["notes"] = null,
            };

            realm.GlobalObject.SetProperty("order", realm.FromDotNet(order));
        }

        Assert.Equal("A-12,2024,7,true", realm.Execute("""
            [order.id, order.date.getUTCFullYear(), order.lines.reduce((sum, line) => sum + line.quantity * line.price, 0), order.notes === null].join()
            """).AsString());
        #endregion

        using (engine.Enter())
        {
            Assert.True(realm.FromDotNet(null).IsNull);
            Assert.Equal(42, realm.FromDotNet(42L).AsNumber());
            Assert.Equal("x", realm.FromDotNet('x').AsString());
            Assert.Equal(new System.Numerics.BigInteger(5), realm.FromDotNet(new System.Numerics.BigInteger(5)).AsBigInt());
            Assert.Equal(0.5, realm.FromDotNet((Half)0.5).AsNumber());
#if NET11_0_OR_GREATER
            Assert.Equal(0.5, realm.FromDotNet((System.Numerics.BFloat16)0.5f).AsNumber());
            Assert.Equal(0.1, realm.FromDotNet(System.Numerics.Decimal32.Parse("0.1", CultureInfo.InvariantCulture)).AsNumber());
            Assert.Equal(-2.5, realm.FromDotNet(System.Numerics.Decimal64.Parse("-2.5", CultureInfo.InvariantCulture)).AsNumber());
            Assert.Equal(0.1, realm.FromDotNet(System.Numerics.Decimal128.Parse("0.1000000000000000000000000000000001", CultureInfo.InvariantCulture)).AsNumber());
            Assert.True(double.IsNaN(realm.FromDotNet(System.Numerics.Decimal128.NaN).AsNumber()));
            Assert.Equal(double.PositiveInfinity, realm.FromDotNet(System.Numerics.Decimal128.Parse("1E+400", CultureInfo.InvariantCulture)).AsNumber());
#endif
            Assert.True(realm.FromDotNet<bool>(true).AsBoolean());
            Assert.Equal(1.5, realm.FromDotNet<double>(1.5).AsNumber());

            var json = System.Text.Json.JsonDocument.Parse("""{ "a": [1, "two", true, null, { "b": 2.5 }] }""").RootElement;
            realm.GlobalObject.SetProperty("fromElement", realm.FromDotNet(json));
            realm.GlobalObject.SetProperty("fromNode", realm.FromDotNet(JsonNode.Parse("""{ "a": [1, "two", true, null, { "b": 2.5 }] }""")));

            var cyclic = new List<object?>();
            cyclic.Add(cyclic);
            Assert.Throws<InvalidOperationException>(() => realm.FromDotNet(cyclic));
            Assert.Throws<NotSupportedException>(() => realm.FromDotNet(new object()));
            Assert.Throws<NotSupportedException>(() => realm.FromDotNet(new Func<int>(() => 1)));
            Assert.Throws<NotSupportedException>(() => realm.FromDotNet(new Dictionary<int, int> { [1] = 1 }));

            // The same value can appear twice: only cycles are rejected
            var shared = new[] { 1 };
            Assert.Equal(2u, ((JsArray)realm.FromDotNet(new[] { shared, shared }).AsObject()).Length);
        }

        Assert.Equal("""{"a":[1,"two",true,null,{"b":2.5}]}|{"a":[1,"two",true,null,{"b":2.5}]}""", realm.Execute("JSON.stringify(fromElement) + '|' + JSON.stringify(fromNode)").AsString());
        Assert.Throws<InvalidOperationException>(() => realm.FromDotNet(1));
    }

    [Fact]
    public void Marshalling_ToDotNet()
    {
        #region JavaScriptEngine_ToDotNet
        using var engine = new JsEngine();
        var realm = engine.CreateRealm();
        var value = realm.Execute("({ name: 'pen', tags: ['blue', 'cheap'], price: 1.5, stock: null, created: new Date(0) })");

        // Objects are dictionaries, arrays are lists, numbers are doubles, dates are DateTimeOffset
        var product = (Dictionary<string, object?>)engine.ToDotNet(value)!;
        Assert.Equal("pen", product["name"]);
        Assert.Equal(["blue", "cheap"], (List<object?>)product["tags"]!);
        Assert.Equal(1.5, product["price"]);
        Assert.Null(product["stock"]);
        Assert.Equal(DateTimeOffset.UnixEpoch, product["created"]);

        // A typed conversion follows the rules of JavaScript, and checks the range of the integers
        Assert.Equal(12, engine.ToDotNet<int>(realm.Execute("'12'")));
        Assert.Equal("12", engine.ToDotNet<string>(realm.Execute("12")));
        Assert.Null(engine.ToDotNet<int?>(JsValue.Undefined));
        #endregion

        Assert.Throws<JsException>(() => engine.ToDotNet<int>(realm.Execute("1.5")));
        Assert.Throws<JsException>(() => engine.ToDotNet<byte>(realm.Execute("256")));
        Assert.Throws<JsException>(() => engine.ToDotNet<int>(JsValue.Undefined));
        Assert.Throws<JsException>(() => engine.ToDotNet<DateTime>(realm.Execute("new Date(NaN)")));
        Assert.Throws<JsException>(() => engine.ToDotNet<JsObject>(realm.Execute("1")));
        Assert.Throws<NotSupportedException>(() => engine.ToDotNet<Uri>("a"));
        Assert.False(engine.ToDotNet<bool>(JsValue.Undefined));
        Assert.Equal(3_000_000_000L, engine.ToDotNet<long>(realm.Execute("3e9")));
        Assert.Equal(1.25m, engine.ToDotNet<decimal>(realm.Execute("1.25")));
        Assert.Equal((Half)1.25, engine.ToDotNet<Half>(realm.Execute("1.25")));
        Assert.True(Half.IsNaN(engine.ToDotNet<Half>(realm.Execute("'x'"))));
        Assert.Null(engine.ToDotNet<Half?>(JsValue.Null));
#if NET11_0_OR_GREATER
        Assert.Equal((System.Numerics.BFloat16)1.25f, engine.ToDotNet<System.Numerics.BFloat16>(realm.Execute("1.25")));
        Assert.Equal(System.Numerics.Decimal32.Parse("1.25", CultureInfo.InvariantCulture), engine.ToDotNet<System.Numerics.Decimal32>(realm.Execute("1.25")));
        Assert.Equal(System.Numerics.Decimal64.Parse("0.1", CultureInfo.InvariantCulture), engine.ToDotNet<System.Numerics.Decimal64>(realm.Execute("0.1")));
        Assert.Equal(System.Numerics.Decimal128.NegativeInfinity, engine.ToDotNet<System.Numerics.Decimal128>(realm.Execute("-Infinity")));
        Assert.Equal(System.Numerics.Decimal64.Parse("3", CultureInfo.InvariantCulture), engine.ToDotNet<System.Numerics.Decimal64?>(realm.Execute("'3'")));
#endif
        Assert.Equal(new System.Numerics.BigInteger(10), engine.ToDotNet<System.Numerics.BigInteger>(realm.Execute("10n")));
        Assert.Equal(DateTime.UnixEpoch, engine.ToDotNet<DateTime>(realm.Execute("new Date(0)")));
        Assert.Throws<NotSupportedException>(() => engine.ToDotNet(realm.Execute("[Symbol()]")));
        Assert.Throws<NotSupportedException>(() => engine.ToDotNet(realm.Execute("({ f() {} })")));
        Assert.Throws<InvalidOperationException>(() => engine.ToDotNet(realm.Execute("const c = {}; c.self = c; c")));

        // The getters run, the symbol keys and the non-enumerable properties are skipped
        var result = (Dictionary<string, object?>)engine.ToDotNet(realm.Execute("const r = { get a() { return 1; }, [Symbol()]: 2 }; Object.defineProperty(r, 'hidden', { value: 3 }); r"))!;
        Assert.Equal(["a"], result.Keys.ToArray());
    }

    [Fact]
    public void Marshalling_ToDotNet_NestedTooDeeplyIsARangeError()
    {
        using var engine = new JsEngine();
        var realm = engine.CreateRealm();
        using (engine.Enter())
        {
            realm.GlobalObject.SetProperty("log", realm.CreateFunction("log", (object? value) => { }));
        }

        Assert.Equal("RangeError|RangeError|RangeError", realm.Execute("""
            let array = []; for (let i = 0; i < 1000000; i++) array = [array];
            let object = {}; for (let i = 0; i < 1000000; i++) object = { a: object };
            let proxy = []; for (let i = 0; i < 1000000; i++) proxy = new Proxy([proxy], {});
            [array, object, proxy].map(value => { try { log(value); } catch (e) { return e.name; } }).join('|')
            """).AsString());

        var array = realm.Execute("array");
        var exception = Assert.Throws<JsException>(() => engine.ToDotNet(array));
        Assert.StartsWith("RangeError", exception.Message);

        // A value that is not nested as deeply is converted
        var depth = 0;
        for (var list = (List<object?>)engine.ToDotNet(realm.Execute("let nested = []; for (let i = 0; i < 500; i++) nested = [nested]; nested"))!; list.Count > 0; list = (List<object?>)list[0]!)
        {
            depth++;
        }

        Assert.Equal(500, depth);
    }

    [Fact]
    public void Marshalling_FromDotNet_NestedTooDeeplyIsARangeError()
    {
        using var engine = new JsEngine();
        var realm = engine.CreateRealm();
        var list = new List<object?>();
        var dictionary = new Dictionary<string, object?>();
        for (var i = 0; i < 1_000_000; i++)
        {
            list = [list];
            dictionary = new() { ["a"] = dictionary };
        }

        using (engine.Enter())
        {
            Assert.StartsWith("RangeError", Assert.Throws<JsException>(() => realm.FromDotNet(list)).Message);
            Assert.StartsWith("RangeError", Assert.Throws<JsException>(() => realm.FromDotNet(dictionary)).Message);
            realm.GlobalObject.SetProperty("getList", realm.CreateFunction("getList", () => (object)list));
        }

        // Parsing a deep document takes a time quadratic in its depth: a small stack makes 20,000 levels too deep
        Exception? jsonException = null;
        var thread = new Thread(() =>
        {
            try
            {
                using var scope = engine.Enter();
                var json = new string('[', 20_000) + new string(']', 20_000);
                var options = new System.Text.Json.JsonDocumentOptions { MaxDepth = 20_000 };
                using var document = System.Text.Json.JsonDocument.Parse(json, options);
                Assert.StartsWith("RangeError", Assert.Throws<JsException>(() => realm.FromDotNet(document.RootElement)).Message);
                Assert.StartsWith("RangeError", Assert.Throws<JsException>(() => realm.FromDotNet(JsonNode.Parse(json, documentOptions: options))).Message);
            }
            catch (Exception ex)
            {
                jsonException = ex;
            }
        }, maxStackSize: 1024 * 1024);
        thread.Start();
        thread.Join();
        Assert.Null(jsonException);

        Assert.Equal("RangeError", realm.Execute("try { getList(); } catch (e) { e.name }").AsString());
    }

    [Fact]
    public void EnsureCanAllocate_StopsTheScriptBeforeTheAllocation()
    {
        using var engine = new JsEngine(new JsEngineOptions { MemoryLimit = 32 * 1024 * 1024 });
        var realm = engine.CreateRealm();
        var allocations = 0;
        using (engine.Enter())
        {
            realm.GlobalObject.SetProperty("allocate", realm.CreateFunction("allocate", 1, (_, arguments) =>
            {
                engine.EnsureCanAllocate((long)engine.ToNumber(arguments[0]));
                allocations++;
                return JsValue.Undefined;
            }));
        }

        realm.Execute("allocate(1024)");
        Assert.Equal(JsTerminationReason.MemoryLimit, Assert.Throws<JsTerminationException>(() => realm.Execute("try { allocate(2 ** 40); } catch { }")).Reason);
        Assert.Equal(1, allocations);

        // The limits apply to the scripts only
        engine.EnsureCanAllocate(1L << 40);
        Assert.Throws<ArgumentOutOfRangeException>(() => engine.EnsureCanAllocate(-1));
    }

    [Fact]
    public void CanAllocate_DoesNotStopTheScript()
    {
        const long MemoryLimit = 32 * 1024 * 1024;
        using var engine = new JsEngine(new JsEngineOptions { MemoryLimit = MemoryLimit });
        var realm = engine.CreateRealm();
        using (engine.Enter())
        {
            realm.GlobalObject.SetProperty("canAllocate", realm.CreateFunction("canAllocate", 1, (_, arguments) => engine.CanAllocate((long)engine.ToNumber(arguments[0]))));
        }

        Assert.Equal("true,false,false,true", realm.Execute("[canAllocate(1024), canAllocate(2 ** 40), canAllocate(32 * 2 ** 20), canAllocate(16 * 2 ** 20)].join()").AsString());

        // The bytes already allocated count
        Assert.Equal("false,true", realm.Execute("globalThis.buffer = new Uint8Array(20 * 2 ** 20); [canAllocate(16 * 2 ** 20), canAllocate(1024)].join()").AsString());

        // The limit of a scope
        using (engine.EnterExecutionScope(new JsExecutionLimits { MemoryLimit = 1024 * 1024 }))
        {
            Assert.Equal("true,false", realm.Execute("[canAllocate(1024), canAllocate(2 ** 20)].join()").AsString());
        }

        // The limits apply to the scripts only
        Assert.True(engine.CanAllocate(1L << 40));
        Assert.Throws<ArgumentOutOfRangeException>(() => engine.CanAllocate(-1));
    }

    [Fact]
    public void Marshalling_ToDotNet_ConvertsASharedReferenceOnce()
    {
        using var engine = new JsEngine(new JsEngineOptions { MemoryLimit = 64 * 1024 * 1024 });
        var realm = engine.CreateRealm();

        // Without sharing, the result would have 2^200 lists
        var result = (List<object?>)engine.ToDotNet(realm.Execute("let a = [1]; for (let i = 0; i < 100; i++) a = [a, a]; for (let i = 0; i < 100; i++) a = { x: a, y: a }; [a]"))!;
        var dictionary = (Dictionary<string, object?>)result[0]!;
        Assert.Same(dictionary["x"], dictionary["y"]);

        // The getters of a shared object run once
        result = (List<object?>)engine.ToDotNet(realm.Execute("let count = 0; const shared = { get value() { return ++count; } }; [shared, shared, [], []]"))!;
        Assert.Same(result[0], result[1]);
        Assert.Equal(1d, realm.Execute("count").AsNumber());

        // Two empty arrays are two lists
        Assert.NotSame(result[2], result[3]);
    }

    [Fact]
    public void Marshalling_ToDotNet_ChecksTheLimits()
    {
        using var engine = new JsEngine(new JsEngineOptions { MemoryLimit = 8 * 1024 * 1024 });
        var realm = engine.CreateRealm();
        using (engine.Enter())
        {
            realm.GlobalObject.SetProperty("log", realm.CreateFunction("log", (object? value) => { }));
        }

        // 3,000 lists of 1,000 elements would use 24 MB: the holes of the arrays use no memory in the engine
        const string Values = "Array.from({ length: 3000 }, () => new Array(1000))";
        Assert.Equal(JsTerminationReason.MemoryLimit, Assert.Throws<JsTerminationException>(() => realm.Execute($"try {{ log({Values}); }} catch {{ }}")).Reason);
        var values = realm.Execute(Values);
        Assert.Equal(JsTerminationReason.MemoryLimit, Assert.Throws<JsTerminationException>(() => engine.ToDotNet(values)).Reason);
        Assert.Equal(JsTerminationReason.MemoryLimit, Assert.Throws<JsTerminationException>(() => engine.ToDotNet<object>(values)).Reason);

        // The host can hold a scope of the engine
        using (engine.Enter())
        {
            Assert.Equal(JsTerminationReason.MemoryLimit, Assert.Throws<JsTerminationException>(() => engine.ToDotNet(values)).Reason);
            Assert.Equal([1d], (List<object?>)engine.ToDotNet(realm.Execute("[1]"))!);
        }

        // A length that no .NET list can have is rejected at once, and the memory of a long list is checked before it is allocated
        Assert.Equal("RangeError", realm.Execute("try { log(new Array(2 ** 32 - 1)); } catch (e) { e.name }").AsString());
        Assert.Equal(JsTerminationReason.MemoryLimit, Assert.Throws<JsTerminationException>(() => engine.ToDotNet(realm.Execute("new Array(2 ** 30)"))).Reason);

        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        engine.Options.CancellationToken = cancellation.Token;
        Assert.Equal(JsTerminationReason.Canceled, Assert.Throws<JsTerminationException>(() => engine.ToDotNet(values)).Reason);
    }

    [Fact]
    public void Marshalling_FromDotNet_ChecksTheLimitsOfTheScript()
    {
        using var engine = new JsEngine(new JsEngineOptions { MemoryLimit = 32 * 1024 * 1024 });
        var realm = engine.CreateRealm();
        using (engine.Enter())
        {
            realm.GlobalObject.SetProperty("endless", realm.CreateFunction("endless", () => (object)Endless()));
        }

        Assert.Equal(JsTerminationReason.MemoryLimit, Assert.Throws<JsTerminationException>(() => realm.Execute("endless()")).Reason);

        static IEnumerable<int> Endless()
        {
            while (true)
            {
                yield return 1;
            }
        }
    }

    [Fact]
    public void Marshalling_TypedFunctions_AnArgumentThatCannotBeConvertedIsATypeError()
    {
        using var engine = new JsEngine();
        var realm = engine.CreateRealm();
        using (engine.Enter())
        {
            realm.GlobalObject.SetProperty("f", realm.CreateFunction("f", (object? value) => { }));
            realm.GlobalObject.SetProperty("g", realm.CreateFunction("g", (int first, object? value) => first));
            realm.GlobalObject.SetProperty("fail", realm.CreateFunction("fail", (Func<object?>)(() => throw new InvalidOperationException("host"))));
        }

        Assert.Equal("TypeError|TypeError|TypeError|TypeError", realm.Execute("""
            const cycle = {};
            cycle.self = cycle;
            [Symbol(), () => 1, cycle, [[Symbol()]]].map(value => { try { f(value); } catch (e) { return e.name; } }).join('|')
            """).AsString());
        Assert.Equal("TypeError: A function cannot be converted to a .NET value", realm.Execute("try { g(1, g); } catch (e) { `${e}` }").AsString());

        // The host gets the .NET exception
        Assert.IsType<NotSupportedException>(Assert.Throws<JsException>(() => realm.Execute("f(Symbol())")).InnerException);
        Assert.IsType<InvalidOperationException>(Assert.Throws<JsException>(() => realm.Execute("f(cycle)")).InnerException);

        // The .NET exception of a getter implemented by the host is not an error of the conversion
        Assert.Equal("host", Assert.Throws<InvalidOperationException>(() => realm.Execute("try { f({ get a() { return fail(); } }); } catch { }")).Message);
    }

    [Theory]
    [InlineData("0.1", "0.1")]
    [InlineData("19.99", "19.99")]
    [InlineData("-19.99", "-19.99")]
    [InlineData("0.1 + 0.2", "0.30000000000000004")]
    [InlineData("1 / 3", "0.3333333333333333")]
    [InlineData("1.2345678901234567", "1.2345678901234567")]
    [InlineData("1e-7", "0.0000001")]
    [InlineData("2 ** -25", "0.000000029802322387695312")]
    [InlineData("1e-28", "0.0000000000000000000000000001")]
    [InlineData("1e-30", "0")]
    [InlineData("5e-324", "0")]
    [InlineData("-0", "0")]
    [InlineData("2 ** 53", "9007199254740992")]
    [InlineData("1e21", "1000000000000000000000")]
    [InlineData("123456789012345.67", "123456789012345.67")]
    [InlineData("2 ** 96 - 2 ** 43", "79228162514264330000000000000")]
    [InlineData("'12.50'", "12.5")]
    public void Marshalling_ToDotNet_Decimal(string code, string expected)
    {
        using var engine = new JsEngine();
        var realm = engine.CreateRealm();
        Assert.Equal(decimal.Parse(expected, CultureInfo.InvariantCulture), engine.ToDotNet<decimal>(realm.Execute(code)));
        Assert.Equal(decimal.Parse(expected, CultureInfo.InvariantCulture), engine.ToDotNet<decimal?>(realm.Execute(code)));
    }

    [Fact]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Generating test inputs, and the fixed seed keeps the cases reproducible.")]
    public void Marshalling_Numbers_RoundTrip()
    {
        using var engine = new JsEngine();
        var realm = engine.CreateRealm();
        foreach (var code in new[] { "2 ** 96", "-(2 ** 96)", "1e400", "NaN", "1e29" })
        {
            Assert.StartsWith("RangeError", Assert.Throws<JsException>(() => engine.ToDotNet<decimal>(realm.Execute(code))).Message);
        }

        var random = new Random(42);
        for (var i = 0; i < 1000; i++)
        {
            // A decimal of at most 15 digits does not lose its digits in a number
            var value = new decimal(random.NextInt64(-999_999_999_999_999, 1_000_000_000_000_000)) / (decimal)Math.Pow(10, random.Next(0, 16));
            var single = random.NextSingle() * (float)Math.Pow(10, random.Next(-20, 20));
            var half = (Half)random.NextSingle();

            // The number is the nearest one, whatever the number of digits
            var precise = new decimal(random.Next(), random.Next(), random.Next(), isNegative: false, (byte)random.Next(0, 29));
            using (engine.Enter())
            {
                Assert.Equal(value, engine.ToDotNet<decimal>(realm.FromDotNet(value)));
                Assert.Equal(single, engine.ToDotNet<float>(realm.FromDotNet(single)));
                Assert.Equal(half, engine.ToDotNet<Half>(realm.FromDotNet(half)));
                Assert.Equal(double.Parse(precise.ToString(CultureInfo.InvariantCulture), CultureInfo.InvariantCulture), realm.FromDotNet(precise).AsNumber());
            }
        }

#if NET11_0_OR_GREATER
        Assert.Equal(System.Numerics.Decimal128.Parse("0.1", CultureInfo.InvariantCulture), engine.ToDotNet<System.Numerics.Decimal128>(0.1));
        Assert.Equal(System.Numerics.Decimal64.Parse("19.99", CultureInfo.InvariantCulture), engine.ToDotNet<System.Numerics.Decimal64>(19.99));
        Assert.Equal(System.Numerics.Decimal32.Parse("0.3333333", CultureInfo.InvariantCulture), engine.ToDotNet<System.Numerics.Decimal32>(1.0 / 3));
        Assert.True(System.Numerics.Decimal128.IsNaN(engine.ToDotNet<System.Numerics.Decimal128>(double.NaN)));
        Assert.Equal(System.Numerics.Decimal128.PositiveInfinity, engine.ToDotNet<System.Numerics.Decimal128>(double.PositiveInfinity));
#endif
    }

    [Fact]
    public void Marshalling_FromDotNet_JsonNodeCreatedByCode()
    {
        using var engine = new JsEngine();
        var realm = engine.CreateRealm();
        var node = new JsonObject
        {
            ["int"] = 1,
            ["long"] = 1L << 53,
            ["double"] = 1.5,
            ["float"] = 0.1f,
            ["decimal"] = 19.99m,
            ["byte"] = (byte)255,
            ["string"] = "a\"\u00e9<",
            ["char"] = 'c',
            ["true"] = true,
            ["null"] = null,
            ["guid"] = new Guid("8c1a8b0e-3c50-4f0e-8a53-7e7c0b0d4a11"),
            ["date"] = new DateTimeOffset(2025, 1, 2, 3, 4, 5, TimeSpan.Zero),
            ["array"] = new JsonArray(1, "b", null, new JsonObject { ["c"] = false }),
            ["custom"] = JsonValue.Create(new Dictionary<string, int[]> { ["x"] = [1, 2] }),
            ["parsed"] = JsonNode.Parse("""[1, { "a": "b" }]"""),
        };

        using (engine.Enter())
        {
            realm.GlobalObject.SetProperty("node", realm.FromDotNet(node));
            realm.GlobalObject.SetProperty("scalar", realm.FromDotNet(JsonValue.Create(42)));
            Assert.Equal(Math.ScaleB(1, -25), realm.FromDotNet(JsonValue.Create(Math.ScaleB(1, -25))).AsNumber());
            realm.GlobalObject.SetProperty("text", node.ToJsonString());
        }

        Assert.Equal("42", realm.Execute("JSON.stringify(scalar)").AsString());
        Assert.Equal(realm.Execute("JSON.stringify(JSON.parse(text))").AsString(), realm.Execute("JSON.stringify(node)").AsString());
        Assert.Equal("number,number,number,number,number,number,string,string,boolean,object,string,string,object,object,object", realm.Execute("Object.values(node).map(value => typeof value).join()").AsString());
        Assert.Equal(19.99, realm.Execute("node.decimal").AsNumber());
        Assert.Equal(0.1, realm.Execute("node.float").AsNumber());
        Assert.Equal(2d, realm.Execute("node.custom.x[1]").AsNumber());
    }

    [Fact]
    public void Marshalling_FromDotNet_DoesNotAllocateForTheScalars()
    {
        using var engine = new JsEngine();
        var realm = engine.CreateRealm();
        using var scope = engine.Enter();
        var square = new ExportedSquare(2);

        AssertDoesNotAllocate(square);
        AssertDoesNotAllocate<IJsExportable>(square);
        AssertDoesNotAllocate<object>(square);
        AssertDoesNotAllocate<ExportedSquare?>(null);
        AssertDoesNotAllocate<object?>(null);
        AssertDoesNotAllocate<JsObject?>(null);
        AssertDoesNotAllocate<JsObject?>(realm.GlobalObject);
        AssertDoesNotAllocate<string?>("a");
        AssertDoesNotAllocate(true);
        AssertDoesNotAllocate<bool?>(true);
        AssertNumberDoesNotAllocate<double>(1.5, 1.5);
        AssertNumberDoesNotAllocate<float>(1.5f, 1.5);
        AssertNumberDoesNotAllocate<decimal>(1.5m, 1.5);
        AssertNumberDoesNotAllocate<Half>((Half)1.5, 1.5);
        AssertNumberDoesNotAllocate<int>(-3, -3);
        AssertNumberDoesNotAllocate<uint>(3, 3);
        AssertNumberDoesNotAllocate<long>(-3, -3);
        AssertNumberDoesNotAllocate<ulong>(3, 3);
        AssertNumberDoesNotAllocate<short>(-3, -3);
        AssertNumberDoesNotAllocate<ushort>(3, 3);
        AssertNumberDoesNotAllocate<sbyte>(-3, -3);
        AssertNumberDoesNotAllocate<byte>(3, 3);
#if NET11_0_OR_GREATER
        AssertNumberDoesNotAllocate<BFloat16>((BFloat16)1.5f, 1.5);
        AssertNumberDoesNotAllocate<Decimal32>((Decimal32)1.5, 1.5);
        AssertNumberDoesNotAllocate<Decimal64>((Decimal64)1.5, 1.5);
        AssertNumberDoesNotAllocate<Decimal128>((Decimal128)1.5, 1.5);
#endif

        // The set that detects the cycles is created by the collections
        var cycle = new List<object?>();
        cycle.Add(new Dictionary<string, object?> { ["a"] = cycle });
        Assert.Throws<InvalidOperationException>(() => realm.FromDotNet(cycle));
        Assert.Throws<InvalidOperationException>(() => realm.FromDotNet<object>(cycle));

        void AssertNumberDoesNotAllocate<T>(T value, double expected)
            where T : struct
        {
            Assert.Equal(expected, realm.FromDotNet(value).AsNumber());
            Assert.Equal(expected, realm.FromDotNet<T?>(value).AsNumber());
            Assert.True(realm.FromDotNet<T?>(null).IsNull);
            AssertDoesNotAllocate(value);
            AssertDoesNotAllocate<T?>(value);
            AssertDoesNotAllocate<T?>(null);
        }

        void AssertDoesNotAllocate<T>(T value)
        {
            _ = realm.FromDotNet(value);
            var allocatedBefore = GC.GetAllocatedBytesForCurrentThread();
            for (var i = 0; i < 100; i++)
            {
                _ = realm.FromDotNet(value);
            }

            Assert.Equal(0, GC.GetAllocatedBytesForCurrentThread() - allocatedBefore);
        }
    }

    [Fact]
    public void Dispose_StopsTheEngine()
    {
        using var engine = new JsEngine();
        var realm = engine.CreateRealm();
        var function = realm.Execute("globalThis.log = []; Promise.resolve().then(() => log.push('job')); (function () { return 1; })");
        var prepared = JsPreparedScript.Parse("1");
        var obj = realm.Execute("({ a: 1 })");
        engine.Dispose();
        engine.Dispose();

        Assert.Throws<ObjectDisposedException>(() => realm.Execute("1"));
        Assert.Throws<ObjectDisposedException>(() => realm.Execute(prepared));
        Assert.Throws<ObjectDisposedException>(() => engine.Call(function, JsValue.Undefined));
        Assert.Throws<ObjectDisposedException>(() => engine.ToDotNet(obj));
        Assert.Throws<ObjectDisposedException>(() => engine.EnterExecutionScope());
        Assert.Throws<ObjectDisposedException>(engine.RunJobs);

        // The host can still read the results
        using (engine.Enter())
        {
            Assert.Equal(1, obj.AsObject().GetProperty("a").AsNumber());
            Assert.Equal(0, realm.GlobalObject.GetProperty("log").AsObject().GetProperty("length").AsNumber());
        }
    }

    [Fact]
    public void Dispose_FromAScript_TheScriptGoesOn()
    {
        using var engine = new JsEngine();
        var realm = engine.CreateRealm();
        using (engine.Enter())
        {
            realm.GlobalObject.SetProperty("dispose", realm.CreateFunction("dispose", engine.Dispose));
        }

        // The running script goes on
        Assert.Equal(3, realm.Execute("dispose(); [1, 2].reduce((a, b) => a + b)").AsNumber());
    }

    [Fact]
    public void Dispose_FromAJob_TheNextJobsDoNotRun()
    {
        using var engine = new JsEngine();
        var jobs = new List<int>();
        engine.Post(() => jobs.Add(1));
        engine.Post(() =>
        {
            engine.Dispose();
            jobs.Add(2);
        });
        engine.Post(() => jobs.Add(3));
        engine.RunJobs();
        Assert.Equal([1, 2], jobs);
        Assert.Throws<ObjectDisposedException>(engine.RunJobs);
    }

    [Fact]
    public void Marshalling_EnumsAndGuids()
    {
        using var engine = new JsEngine();
        var realm = engine.CreateRealm();
        var id = new Guid("8c1a8b0e-3c50-4f0e-8a53-7e7c0b0d4a11");
        using (engine.Enter())
        {
            Assert.Equal(1d, realm.FromDotNet(DayOfWeek.Monday).AsNumber());
            Assert.Equal(1d, realm.FromDotNet((object)DayOfWeek.Monday).AsNumber());
            Assert.Equal(-5d, realm.FromDotNet((ConversionSignedEnum)(-5)).AsNumber());
            Assert.Equal(1d, realm.FromDotNet<DayOfWeek?>(DayOfWeek.Monday).AsNumber());
            Assert.True(realm.FromDotNet<DayOfWeek?>(null).IsNull);
            Assert.Equal("8c1a8b0e-3c50-4f0e-8a53-7e7c0b0d4a11", realm.FromDotNet(id).AsString());
            realm.GlobalObject.SetProperty("list", realm.FromDotNet(new object[] { DayOfWeek.Friday, id }));
            realm.GlobalObject.SetProperty("next", realm.CreateFunction("next", (DayOfWeek day) => (DayOfWeek)(((int)day + 1) % 7)));
        }

        Assert.Equal("""[5,"8c1a8b0e-3c50-4f0e-8a53-7e7c0b0d4a11"]""", realm.Execute("JSON.stringify(list)").AsString());
        Assert.Equal("2|3|0", realm.Execute("[next(1), next('tuesday'), next('Saturday')].join('|')").AsString());
        Assert.Equal("TypeError|TypeError|TypeError|TypeError|RangeError", realm.Execute("['Someday', '', undefined, 1.5, 2 ** 40].map(day => { try { return next(day); } catch (e) { return e.name; } }).join('|')").AsString());

        // The number of no member, and the combinations of flags
        Assert.Equal((DayOfWeek)42, engine.ToDotNet<DayOfWeek>(42));
        Assert.Equal(FileAccess.ReadWrite, engine.ToDotNet<FileAccess>(3));
        Assert.Equal(FileAccess.ReadWrite, engine.ToDotNet<FileAccess>("Read, Write"));
        Assert.Null(engine.ToDotNet<DayOfWeek?>(JsValue.Undefined));
        Assert.Equal(DayOfWeek.Monday, engine.ToDotNet<DayOfWeek?>("monday"));
        Assert.Equal((ConversionSignedEnum)(-5), engine.ToDotNet<ConversionSignedEnum>(-5));
        Assert.StartsWith("RangeError", Assert.Throws<JsException>(() => engine.ToDotNet<ConversionSignedEnum>(200)).Message);
        Assert.Equal(ConversionUnsignedEnum.Max, engine.ToDotNet<ConversionUnsignedEnum>(realm.Execute("2n ** 64n - 1n")));

        Assert.Equal(id, engine.ToDotNet<Guid>("8C1A8B0E-3C50-4F0E-8A53-7E7C0B0D4A11"));
        Assert.Null(engine.ToDotNet<Guid?>(JsValue.Null));
        Assert.StartsWith("TypeError", Assert.Throws<JsException>(() => engine.ToDotNet<Guid>("abc")).Message);
        Assert.StartsWith("TypeError", Assert.Throws<JsException>(() => engine.ToDotNet<Guid>(1)).Message);
        Assert.StartsWith("TypeError", Assert.Throws<JsException>(() => engine.ToDotNet<Guid>(JsValue.Undefined)).Message);
    }

    private enum ConversionSignedEnum : sbyte
    {
        None,
    }

    private enum ConversionUnsignedEnum : ulong
    {
        None,
        Max = ulong.MaxValue,
    }

    [Fact]
    public void Marshalling_64BitIntegers()
    {
        #region JavaScriptEngine_64BitIntegers
        using var engine = new JsEngine();
        var realm = engine.CreateRealm();
        using (engine.Enter())
        {
            // A number would lose the last digits: give a BigInteger, which is a BigInt in the scripts
            realm.GlobalObject.SetProperty("getId", realm.CreateFunction("getId", () => new BigInteger(1234567890123456789L)));
            realm.GlobalObject.SetProperty("getName", realm.CreateFunction("getName", (long id) => $"User {id}"));
        }

        Assert.Equal("User 1234567890123456789", realm.Execute("getName(getId())").AsString());
        #endregion

        Assert.Equal(long.MinValue, engine.ToDotNet<long>(realm.Execute("-(2n ** 63n)")));
        Assert.Equal(long.MaxValue, engine.ToDotNet<long?>(realm.Execute("2n ** 63n - 1n")));
        Assert.Equal(ulong.MaxValue, engine.ToDotNet<ulong>(realm.Execute("2n ** 64n - 1n")));
        foreach (var (code, type) in new[] { ("2n ** 63n", "long"), ("-(2n ** 63n) - 1n", "long"), ("2n ** 64n", "ulong"), ("-1n", "ulong"), ("2 ** 53", "long"), ("2 ** 53", "ulong") })
        {
            var value = realm.Execute(code);
            Assert.StartsWith("RangeError", Assert.Throws<JsException>(() => type is "long" ? (object)engine.ToDotNet<long>(value) : engine.ToDotNet<ulong>(value)).Message);
        }

        // The other integers are numbers, in both directions
        Assert.StartsWith("TypeError", Assert.Throws<JsException>(() => engine.ToDotNet<int>(realm.Execute("1n"))).Message);
        using (engine.Enter())
        {
            Assert.Equal(1d, realm.FromDotNet(1L).AsNumber());
        }
    }

    [Fact]
    public void Marshalling_ToDotNet_Collections()
    {
        using var engine = new JsEngine();
        var realm = engine.CreateRealm();
        Assert.Equal([1, 2], engine.ToDotNet<List<int>>(realm.Execute("[1, '2']")));
        Assert.Equal([1, 2], engine.ToDotNet<int[]>(realm.Execute("new Uint8Array([1, 2])")));
        Assert.Equal(["a", null, "1"], engine.ToDotNet<string?[]>(realm.Execute("['a', , 1]")));
        Assert.Equal([1, null], engine.ToDotNet<int?[]>(realm.Execute("[1, null]")));
        Assert.Equal([DayOfWeek.Monday, DayOfWeek.Friday], engine.ToDotNet<DayOfWeek[]>(realm.Execute("[1, 'friday']")));
        Assert.Equal([DayOfWeek.Monday], engine.ToDotNet<List<DayOfWeek>>(realm.Execute("new Proxy([1], {})")));
        Assert.Equal([1d, "a"], engine.ToDotNet<List<object?>>(realm.Execute("[1, 'a']")));
        Assert.Equal([], engine.ToDotNet<Guid[]>(realm.Execute("[]")));
        Assert.Null(engine.ToDotNet<List<int>?>(JsValue.Undefined));
        Assert.Null(engine.ToDotNet<int[]?>(JsValue.Null));

        var dictionary = engine.ToDotNet<Dictionary<string, int>>(realm.Execute("({ a: 1, [Symbol()]: 2, get b() { return 3; } })"));
        Assert.Equal(["a=1", "b=3"], dictionary.Select(entry => $"{entry.Key}={entry.Value}"));

        foreach (var code in new[] { "1", "'abc'", "({ length: 1 })", "new Set([1])", "[1.5]", "[undefined]" })
        {
            Assert.StartsWith("TypeError", Assert.Throws<JsException>(() => engine.ToDotNet<List<int>>(realm.Execute(code))).Message);
            Assert.StartsWith("TypeError", Assert.Throws<JsException>(() => engine.ToDotNet<int[]>(realm.Execute(code))).Message);
        }

        Assert.StartsWith("TypeError", Assert.Throws<JsException>(() => engine.ToDotNet<Dictionary<string, int>>(1)).Message);
        Assert.StartsWith("RangeError", Assert.Throws<JsException>(() => engine.ToDotNet<int[]>(realm.Execute("new Array(2 ** 32 - 1)"))).Message);
        Assert.Throws<NotSupportedException>(() => engine.ToDotNet<List<Uri>>(realm.Execute("[]")));
        Assert.Throws<NotSupportedException>(() => engine.ToDotNet<int[,]>(realm.Execute("[]")));
    }

    [Fact]
    public void Marshalling_FromDotNet_GenericDictionaries()
    {
        using var engine = new JsEngine();
        var realm = engine.CreateRealm();
        using (engine.Enter())
        {
            realm.GlobalObject.SetProperty("values", realm.FromDotNet(new object[]
            {
                new ReadOnlyDictionaryOnly<int>(new() { ["a"] = 1 }),
                new ReadOnlyDictionaryOnly<TimeOnly?>(new() { ["b"] = null }),
                new ReadOnlyDictionaryOnly<int[]>(new() { ["c"] = [1, 2] }),
                new ReadOnlyDictionaryOnly<object?>(new() { ["d"] = "e" }),
                new HashSet<int> { 1 },
                Enumerable.Range(0, 2),
            }));

            var cycle = new Dictionary<string, List<object>> { ["a"] = [] };
            cycle["a"].Add(new ReadOnlyDictionaryOnly<List<object>>(cycle));
            Assert.Throws<InvalidOperationException>(() => realm.FromDotNet(new ReadOnlyDictionaryOnly<List<object>>(cycle)));
        }

        Assert.Equal("""[{"a":1},{"b":null},{"c":[1,2]},{"d":"e"},[1],[0,1]]""", realm.Execute("JSON.stringify(values)").AsString());
    }

    private sealed class ReadOnlyDictionaryOnly<T>(Dictionary<string, T> values) : IReadOnlyDictionary<string, T>
    {
        public T this[string key] => values[key];

        public IEnumerable<string> Keys => values.Keys;

        public IEnumerable<T> Values => values.Values;

        public int Count => values.Count;

        public bool ContainsKey(string key) => values.ContainsKey(key);

        public bool TryGetValue(string key, [MaybeNullWhen(false)] out T value) => values.TryGetValue(key, out value);

        public IEnumerator<KeyValuePair<string, T>> GetEnumerator() => values.GetEnumerator();

        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    }

    [Fact]
    public async Task Marshalling_TypedFunctions_Tasks()
    {
        #region JavaScriptEngine_TypedAsyncFunctions
        using var engine = new JsEngine();
        var realm = engine.CreateRealm();
        using (engine.Enter())
        {
            // The function returns a promise of the result of the task
            realm.GlobalObject.SetProperty("getPrice", realm.CreateFunction("getPrice", async (string product, int quantity) =>
            {
                await Task.Delay(1);
                if (product is not "pen")
                    throw new JsException("Unknown product: " + product);

                return 1.5m * quantity;
            }));
        }

        var promise = realm.Execute("""
            (async () => {
              const price = await getPrice('pen', 2);
              try { await getPrice('sword', 1); } catch (e) { return `${price}, ${e.message}`; }
            })()
            """);
        Assert.Equal("3, Unknown product: sword", (await engine.RunUntilSettledAsync(promise)).AsString());
        #endregion

        using (engine.Enter())
        {
            realm.GlobalObject.SetProperty("t0", realm.CreateFunction("t0", async () => await Task.Yield()));
            realm.GlobalObject.SetProperty("t1", realm.CreateFunction("t1", (int a) => Task.FromResult(new List<int> { a })));
            realm.GlobalObject.SetProperty("t2", realm.CreateFunction("t2", (int a, int b) => Task.CompletedTask));
            realm.GlobalObject.SetProperty("t3", realm.CreateFunction("t3", (int a, int b, int c) => Task.FromResult(a + b + c)));
            realm.GlobalObject.SetProperty("t4", realm.CreateFunction("t4", (int a, int b, int c, int d) => Task.FromResult(a + b + c + d)));
            realm.GlobalObject.SetProperty("fail", realm.CreateFunction("fail", async Task () =>
            {
                await Task.Yield();
                throw new InvalidOperationException("message");
            }));
        }

        promise = realm.Execute("""
            Promise.all([t0(), t1(1), t2(1, 2), t3(1, 2, 3), t4(1, 2, 3, 4), fail().catch(e => `${e}`), t0 instanceof Function, t4.length]).then(values => JSON.stringify(values))
            """);
        Assert.Equal("""[null,[1],null,6,10,"Error: message",true,4]""", (await engine.RunUntilSettledAsync(promise)).AsString());

        // The arguments are converted before the call: the script gets the error, not a promise
        Assert.Equal("TypeError", realm.Execute("try { t1({}); } catch (e) { e.name }").AsString());
    }

    [Fact]
    public void Marshalling_TypedFunctions_FourParametersAndCollections()
    {
        using var engine = new JsEngine();
        var realm = engine.CreateRealm();
        var log = "";
        using (engine.Enter())
        {
            realm.GlobalObject.SetProperty("concat", realm.CreateFunction("concat", (string a, int b, bool c, DayOfWeek d) => $"{a}{b}{c}{d}"));
            realm.GlobalObject.SetProperty("log3", realm.CreateFunction("log3", (string a, int b, bool c) => { log += $"{a}{b}{c}"; }));
            realm.GlobalObject.SetProperty("log4", realm.CreateFunction("log4", (string a, int b, bool c, DayOfWeek d) => { log += $"{a}{b}{c}{d}"; }));
            realm.GlobalObject.SetProperty("reverse", realm.CreateFunction("reverse", (List<int> values) => values.AsEnumerable().Reverse()));
            realm.GlobalObject.SetProperty("node", realm.CreateFunction("node", () => new JsonObject { ["a"] = 1 }));
        }

        Assert.Equal("a1TrueMonday,4", realm.Execute("[concat('a', 1, true, 'monday'), concat.length].join()").AsString());
        realm.Execute("log3('a', 1, true); log4('b', 2, false, 0);");
        Assert.Equal("a1Trueb2FalseSunday", log);
        Assert.Equal("""[3,2,1]{"a":1}""", realm.Execute("JSON.stringify(reverse([1, 2, 3])) + JSON.stringify(node())").AsString());
    }

    [Fact]
    public void Marshalling_TypedFunctions()
    {
        #region JavaScriptEngine_TypedFunctions
        using var engine = new JsEngine();
        var realm = engine.CreateRealm();
        var log = new List<string>();
        using (engine.Enter())
        {
            // The arguments are converted to the types of the delegate, and the result to a JavaScript value
            realm.GlobalObject.SetProperty("add", realm.CreateFunction("add", (int a, int b) => a + b));
            realm.GlobalObject.SetProperty("repeat", realm.CreateFunction("repeat", (string text, int? count) => string.Concat(Enumerable.Repeat(text, count ?? 2))));
            realm.GlobalObject.SetProperty("log", realm.CreateFunction("log", (string message) => log.Add(message)));
        }

        Assert.Equal(7, realm.Execute("add(3, '4')").AsNumber());
        Assert.Equal("abab", realm.Execute("repeat('ab')").AsString());
        realm.Execute("log('hello')");
        Assert.Equal(["hello"], log);

        // An argument that cannot be converted is a TypeError (or a RangeError) of the script
        Assert.Equal("TypeError: 1.5 is not an integer", realm.Execute("try { add(1.5, 1); } catch (e) { `${e}` }").AsString());
        #endregion

        Assert.Equal("RangeError", realm.Execute("try { add(2 ** 40, 1); } catch (e) { e.name }").AsString());
        Assert.Equal("TypeError", realm.Execute("try { add(1); } catch (e) { e.name }").AsString());
        Assert.Equal("add,2", realm.Execute("[add.name, add.length].join()").AsString());
        using (engine.Enter())
        {
            Assert.Throws<NotSupportedException>(() => realm.CreateFunction("f", (Uri uri) => uri));
            Assert.Throws<NotSupportedException>(() => realm.CreateFunction("f", (List<Uri> uris) => uris.Count));
            Assert.Throws<NotSupportedException>(() => realm.CreateFunction("f", (List<List<int>> lists) => lists.Count));
            Assert.Throws<NotSupportedException>(() => realm.CreateFunction("f", (Dictionary<int, int> values) => values.Count));
            Assert.Throws<NotSupportedException>(() => realm.CreateFunction("f", () => new Version(1, 0)));
            Assert.Throws<NotSupportedException>(() => realm.CreateFunction("f", () => ValueTask.FromResult(1)));
            realm.GlobalObject.SetProperty("now", realm.CreateFunction("now", () => new DateTimeOffset(2000, 1, 1, 0, 0, 0, TimeSpan.Zero)));
            realm.GlobalObject.SetProperty("keys", realm.CreateFunction("keys", (object? value) => value is Dictionary<string, object?> dictionary ? string.Join(',', dictionary.Keys) : "?"));
            realm.GlobalObject.SetProperty("noop", realm.CreateFunction("noop", () => { }));
            realm.GlobalObject.SetProperty("sum3", realm.CreateFunction("sum3", (double a, double b, double c) => a + b + c));
            realm.GlobalObject.SetProperty("pair", realm.CreateFunction("pair", (string a, JsValue b) => log.Add(a + b.Kind)));
        }

        Assert.Equal(2000, realm.Execute("now().getUTCFullYear()").AsNumber());
        Assert.Equal("a,b", realm.Execute("keys({ a: 1, b: 2 })").AsString());
        Assert.True(realm.Execute("noop()").IsUndefined);
        Assert.Equal(6, realm.Execute("sum3(1, 2, 3)").AsNumber());
        realm.Execute("pair('x', 1)");
        Assert.Equal("xNumber", log[^1]);

        // A .NET exception of the delegate is not a JavaScript error
        using (engine.Enter())
        {
            realm.GlobalObject.SetProperty("fail", realm.CreateFunction("fail", () => throw new InvalidOperationException("boom")));
        }

        Assert.Throws<InvalidOperationException>(() => realm.Execute("try { fail(); } catch { }"));
    }

    [Fact]
    public async Task Post_RunsTheWorkOnTheEngineThread()
    {
        using var engine = new JsEngine();
        var realm = engine.CreateRealm();
        realm.Execute("globalThis.log = []");
        var log = realm.Execute("log");

        // Work posted from other threads while the engine runs and while it is idle
        using var started = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        using (engine.Enter())
        {
            realm.GlobalObject.SetProperty("block", realm.CreateFunction("block", 0, (_, _) =>
            {
                started.Set();
                release.Wait(TimeSpan.FromSeconds(30));
                return JsValue.Undefined;
            }));
        }

        var running = Task.Run(() => realm.Execute("block(); log.push('script'); Promise.resolve().then(() => log.push('microtask'));"));
        Assert.True(started.Wait(TimeSpan.FromSeconds(30)));
        await Task.WhenAll(Enumerable.Range(0, 3).Select(i => Task.Run(() => Assert.True(engine.Post(() => engine.Call(realm.Execute("v => log.push(v)"), JsValue.Undefined, "posted" + i.ToString(CultureInfo.InvariantCulture)), realm)))));
        release.Set();
        await running;

        // The posted work runs from RunJobs, after the promise jobs already queued, in the order it was posted
        Assert.True(engine.Post(() => realm.Execute("log.push('idle'); Promise.resolve().then(() => log.push('after idle'))")));
        engine.RunJobs();
        Assert.Equal("script,microtask", engine.ToString(engine.Call(realm.Execute("() => log.slice(0, 2)"), JsValue.Undefined)));
        Assert.Equal("idle,after idle", engine.ToString(engine.Call(realm.Execute("() => log.slice(-2)"), JsValue.Undefined)));
        Assert.Equal(7, engine.Call(realm.Execute("() => log.length"), JsValue.Undefined).AsNumber());
        GC.KeepAlive(log);

        // A JsException goes to the host (rethrown by default), another exception comes out of RunJobs
        Assert.True(engine.Post(() => throw new JsException("job failed")));
        Assert.Equal("job failed", Assert.Throws<JsException>(engine.RunJobs).Message);
        Assert.True(engine.Post(() => throw new InvalidOperationException("bug")));
        Assert.Throws<InvalidOperationException>(engine.RunJobs);

        // Once the engine is disposed, the work is not accepted
        engine.Dispose();
        Assert.False(engine.Post(() => throw new UnreachableException()));
    }

    [Fact]
    public async Task WaitForJobsAsync_CompletesWhenWorkIsPosted()
    {
        using var engine = new JsEngine();
        engine.CreateRealm();

        // Nothing is queued: the wait completes when work is posted
        var wait = engine.WaitForJobsAsync();
        Assert.False(wait.IsCompleted);
        var ran = false;
        _ = Task.Run(() => engine.Post(() => ran = true));
        await wait.WaitAsync(TimeSpan.FromSeconds(30));
        engine.RunJobs();
        Assert.True(ran);

        // Cancellation, and disposal
        using var cancellation = new CancellationTokenSource();
        wait = engine.WaitForJobsAsync(cancellation.Token);
        await cancellation.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => wait);

        wait = engine.WaitForJobsAsync();
        engine.Dispose();
        await Assert.ThrowsAsync<ObjectDisposedException>(() => wait.WaitAsync(TimeSpan.FromSeconds(30)));
    }

    [Fact]
    public void RunJobsUntil_KeepsTheNextJobsInTheQueue()
    {
        using var engine = new JsEngine();
        var realm = engine.CreateRealm();
        var rejections = 0;
        engine.UnhandledRejection += (_, _) => rejections++;
        realm.Execute("var count = 0; (async () => { for (;;) { await 0; count++; } })(); Promise.reject(1);");
        var calls = 0;
        Assert.False(engine.RunJobsUntil(() => ++calls > 5));
        Assert.Equal(6, calls);
        Assert.Equal(5, realm.Execute("count").AsNumber());
        Assert.Equal(0, rejections);

        // The function is not called when the queue is empty
        using var other = new JsEngine();
        Assert.True(other.RunJobsUntil(() => throw new InvalidOperationException()));
    }

    [Fact]
    public async Task WaitForJobsAsync_CompletesWhenAPromiseJobIsQueued()
    {
        using var engine = new JsEngine();
        var realm = engine.CreateRealm();
        realm.Execute("globalThis.ran = 0; const pending = new Promise(r => globalThis.res = r); pending.then(() => ran++);");
        engine.RunJobs();

        // The job is ready when the script that queued it is over, not before: the waiter can run it
        var wait = engine.WaitForJobsAsync();
        var isCompletedInScript = true;
        using (engine.Enter())
        {
            realm.GlobalObject.SetProperty("check", realm.CreateFunction("check", 0, (_, _) =>
            {
                isCompletedInScript = wait.IsCompleted;
                return JsValue.Undefined;
            }));
        }

        Assert.False(wait.IsCompleted);
        realm.Execute("res(42); check();");
        Assert.False(isCompletedInScript);
        await wait.WaitAsync(TimeSpan.FromMinutes(1));
        engine.RunJobs();
        Assert.Equal(1, realm.Execute("ran").AsNumber());

        // EnqueueJob, and the jobs queued in a scope
        wait = engine.WaitForJobsAsync();
        engine.EnqueueJob(() => { });
        await wait.WaitAsync(TimeSpan.FromMinutes(1));
        engine.RunJobs();
        wait = engine.WaitForJobsAsync();
        using (engine.Enter())
        {
            realm.CreatePromise(Task.CompletedTask);
            realm.Execute("Promise.resolve().then(() => {})");
        }

        await wait.WaitAsync(TimeSpan.FromMinutes(1));
        engine.RunJobs();
        Assert.False(engine.WaitForJobsAsync().IsCompleted);
    }

    [Fact]
    public async Task RunUntilSettledAsync_PromiseSettledByTheHostDuringTheWait()
    {
        using var engine = new JsEngine();
        var realm = engine.CreateRealm();

        // The host resolves the promise: the operation runs the jobs
        var promise = realm.Execute("new Promise(r => globalThis.res = r)");
        var task = engine.RunUntilSettledAsync(promise);
        Assert.False(task.IsCompleted);
        realm.Execute("res(42)");
        Assert.Equal(42, (await task.WaitAsync(TimeSpan.FromMinutes(1))).AsNumber());

        // The host also runs the jobs: no job is left when it leaves the engine
        promise = realm.Execute("new Promise(r => globalThis.res = r)");
        task = engine.RunUntilSettledAsync(promise);
        using (engine.Enter())
        {
            realm.Execute("res(43)");
            engine.RunJobs();
        }

        Assert.Equal(43, (await task.WaitAsync(TimeSpan.FromMinutes(1))).AsNumber());
    }

    [Fact]
    public async Task RunUntilSettledAsync_WaitsForTheHostToLeaveTheEngine()
    {
        using var engine = new JsEngine();
        var realm = engine.CreateRealm();
        var promise = realm.Execute("new Promise(r => globalThis.res = r)");
        using var host = new WorkerThread();
        var task = engine.RunUntilSettledAsync(promise);

        // The posted work wakes the operation while another thread uses the engine
        var scope = await host.RunAsync(engine.Enter);
        Assert.True(engine.Post(() => realm.Execute("res(1)")));
        await Task.Delay(100);
        Assert.False(task.IsCompleted);
        await host.RunAsync(scope.Dispose);
        Assert.Equal(1, (await task.WaitAsync(TimeSpan.FromMinutes(1))).AsNumber());

        // A caller that keeps the engine during the wait would never leave it: it is an error, not a deadlock
        scope = engine.Enter();
        task = engine.RunUntilSettledAsync(realm.Execute("new Promise(() => {})"));
        engine.Post(() => { });
        var exception = Assert.Throws<InvalidOperationException>(() => task.WaitAsync(TimeSpan.FromMinutes(1)).GetAwaiter().GetResult());
        Assert.StartsWith("The engine is used by another thread", exception.Message);
        scope.Dispose();
    }

    [Fact]
    public async Task RunUntilSettledAsync_NoLostWakeUp()
    {
        // The operation goes to sleep while another thread queues the job that settles the promise
        using var engine = new JsEngine();
        var realm = engine.CreateRealm();
        var script = JsPreparedScript.Parse("res(1)");
        var create = JsPreparedScript.Parse("new Promise(r => globalThis.res = r)");
        for (var i = 0; i < 2_000; i++)
        {
            var promise = realm.Execute(create);
            var task = engine.RunUntilSettledAsync(promise);
            realm.Execute(script);
            Assert.Equal(1, (await task.WaitAsync(TimeSpan.FromMinutes(1))).AsNumber());
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RunUntilSettledAsync_CancellationStopsTheJobs(bool longJob)
    {
        using var engine = new JsEngine();
        var realm = engine.CreateRealm();
        using var cancellation = new CancellationTokenSource();
        using (engine.Enter())
        {
            realm.GlobalObject.SetProperty("cancel", realm.CreateFunction("cancel", 0, (_, _) =>
            {
                cancellation.Cancel();
                return JsValue.Undefined;
            }));
        }

        // One job that never ends, or short jobs that queue jobs
        realm.Execute(longJob
            ? "globalThis.isStopped = true; Promise.resolve().then(() => { cancel(); for (;;) { } }).finally(() => { isStopped = false; }); Promise.resolve().then(() => { globalThis.next = true; });"
            : "globalThis.count = 0; (function spin() { if (++count === 1000) cancel(); Promise.resolve().then(spin); })()");
        var pending = realm.Execute("new Promise(() => {})");
        var exception = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => engine.RunUntilSettledAsync(pending, cancellation.Token));
        Assert.Equal(cancellation.Token, exception.CancellationToken);
        Assert.Equal(JsTerminationReason.Canceled, Assert.IsType<JsTerminationException>(exception.InnerException).Reason);

        // The engine can be used again: the other jobs are still in the queue
        if (longJob)
        {
            Assert.Equal("undefined", realm.Execute("typeof next").AsString());
            engine.RunJobs();
            Assert.Equal("true,true", realm.Execute("[isStopped, next].join()").AsString());
        }
        else
        {
            Assert.Equal(1000, realm.Execute("count").AsNumber());
        }

        // A token that is already canceled
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => engine.RunUntilSettledAsync(5, cancellation.Token));
    }

    [Fact]
    public async Task RunUntilSettledAsync_CancellationStopsTheWait()
    {
        using var engineCancellation = new CancellationTokenSource();
        using var engine = new JsEngine(new JsEngineOptions { CancellationToken = engineCancellation.Token });
        var realm = engine.CreateRealm();
        var pending = realm.Execute("new Promise(() => {})");

        using var cancellation = new CancellationTokenSource();
        var task = engine.RunUntilSettledAsync(pending, cancellation.Token);
        await cancellation.CancelAsync();
        var canceled = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => task.WaitAsync(TimeSpan.FromMinutes(1)));
        Assert.Equal(cancellation.Token, canceled.CancellationToken);

        using var limitsCancellation = new CancellationTokenSource();
        task = engine.RunUntilSettledAsync(pending, new JsExecutionLimits { CancellationToken = limitsCancellation.Token });
        await limitsCancellation.CancelAsync();
        var exception = await Assert.ThrowsAsync<JsTerminationException>(() => task.WaitAsync(TimeSpan.FromMinutes(1)));
        Assert.Equal(JsTerminationReason.Canceled, exception.Reason);

        // The token of the options
        task = engine.RunUntilSettledAsync(pending);
        await engineCancellation.CancelAsync();
        exception = await Assert.ThrowsAsync<JsTerminationException>(() => task.WaitAsync(TimeSpan.FromMinutes(1)));
        Assert.Equal(JsTerminationReason.Canceled, exception.Reason);
    }

    /// <summary>The jobs stop at their next interrupt point, not at the next periodic check of the limits.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RunUntilSettledAsync_LimitsStopTheRunningJobPromptly(bool useTokenOfTheLimits)
    {
        using var engine = new JsEngine();
        var realm = engine.CreateRealm();
        using var cancellation = new CancellationTokenSource();
        var callCount = 0;
        using (engine.Enter())
        {
            realm.GlobalObject.SetProperty("step", realm.CreateFunction("step", 0, (_, _) =>
            {
                if (++callCount == 3)
                {
                    cancellation.Cancel();
                }

                return default;
            }));
        }

        var promise = realm.Execute("(async () => { await undefined; for (let i = 0; i < 1e5; i++) step(); })()");
        if (useTokenOfTheLimits)
        {
            var limits = new JsExecutionLimits { CancellationToken = cancellation.Token };
            var canceled = await Assert.ThrowsAsync<JsTerminationException>(() => engine.RunUntilSettledAsync(promise, limits));
            Assert.Equal(JsTerminationReason.Canceled, canceled.Reason);
        }
        else
        {
            await Assert.ThrowsAsync<OperationCanceledException>(() => engine.RunUntilSettledAsync(promise, cancellation.Token));
        }

        Assert.Equal(3, callCount);

        // The results of the built-ins are checked against the memory limit of the operation when they return
        const long Limit = 32 * 1024 * 1024;
        promise = realm.Execute("(async () => { const bytes = new Uint8Array(1e6); await undefined; for (let i = 0; i < 1000; i++) bytes.toBase64(); })()");

        // The jobs are ready: they run before the method returns
        var allocated = GC.GetAllocatedBytesForCurrentThread();
        var task = engine.RunUntilSettledAsync(promise, new JsExecutionLimits { MemoryLimit = Limit });
        allocated = GC.GetAllocatedBytesForCurrentThread() - allocated;
        var exception = await Assert.ThrowsAsync<JsTerminationException>(() => task);
        Assert.Equal(JsTerminationReason.MemoryLimit, exception.Reason);
        Assert.True(allocated < 2 * Limit, $"Allocated: {allocated}");
    }

    /// <summary>The memory used before the operation resumes on another thread, which allocated less than that, is counted.</summary>
    [Fact]
    public async Task RunUntilSettledAsync_MemoryLimitIsCheckedAfterEachNativeCallOnAnotherThread()
    {
        using var engine = new JsEngine();
        var realm = engine.CreateRealm();
        var resume = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var callCount = 0;
        using (engine.Enter())
        {
            realm.GlobalObject.SetProperty("resumed", realm.CreatePromise(resume.Task));
            realm.GlobalObject.SetProperty("allocate", realm.CreateFunction("allocate", 0, (_, _) =>
            {
                callCount++;
                GC.KeepAlive(new byte[50_000]);
                return default;
            }));
        }

        // 30 MB before the wait, then the 2 MB left (40 calls)
        var promise = realm.Execute("""
            (async () => {
              await undefined;
              for (let i = 0; i < 600; i++) allocate();
              await resumed;
              for (;;) allocate();
            })()
            """);
        var task = engine.RunUntilSettledAsync(promise, new JsExecutionLimits { MemoryLimit = 32_000_000 });
        Assert.Equal(600, callCount);
        resume.SetResult();
        var exception = await Assert.ThrowsAsync<JsTerminationException>(() => task);
        Assert.Equal(JsTerminationReason.MemoryLimit, exception.Reason);
        Assert.InRange(callCount, 601, 645);
    }

    /// <summary>The interrupt requested by the token of the operation is not lost when an entry starts.</summary>
    [Fact]
    public async Task RunUntilSettledAsync_CancellationBeforeAnEntryStopsItPromptly()
    {
        using var engine = new JsEngine();
        var realm = engine.CreateRealm();
        using var cancellation = new CancellationTokenSource();
        var callCount = 0;
        using (engine.Enter())
        {
            realm.GlobalObject.SetProperty("step", realm.CreateFunction("step", 0, (_, _) =>
            {
                callCount++;
                return default;
            }));
        }

        engine.UnhandledRejection += (_, _) =>
        {
            cancellation.Cancel();
            realm.Execute("for (let i = 0; i < 1e5; i++) step();");
        };

        var promise = realm.Execute("Promise.reject(1); new Promise(() => {})");
        var limits = new JsExecutionLimits { CancellationToken = cancellation.Token };
        var exception = await Assert.ThrowsAsync<JsTerminationException>(() => engine.RunUntilSettledAsync(promise, limits));
        Assert.Equal(JsTerminationReason.Canceled, exception.Reason);
        Assert.InRange(callCount, 0, 1);
    }

    [Fact]
    public async Task RunUntilSettledAsync_Limits()
    {
        #region JavaScriptEngine_AsyncLimits
        using var engine = new JsEngine();
        var realm = engine.CreateRealm();
        using (engine.Enter())
        {
            realm.GlobalObject.SetProperty("delay", realm.CreateFunction("delay", 1, (_, arguments) =>
                realm.CreatePromise(Task.Delay(TimeSpan.FromMilliseconds(engine.ToNumber(arguments[0]))))));
        }

        // The jobs keep enqueuing jobs, each one after a .NET task: the limits apply to all of them, on any thread
        var promise = realm.Execute("(async () => { for (;;) await delay(1); })()");
        var limits = new JsExecutionLimits { MaxStatements = 20, Timeout = TimeSpan.FromMinutes(1) };
        var exception = await Assert.ThrowsAsync<JsTerminationException>(() => engine.RunUntilSettledAsync(promise, limits));
        Assert.Equal(JsTerminationReason.StatementLimit, exception.Reason);

        // The timeout includes the waits
        promise = realm.Execute("new Promise(() => {})");
        limits = new JsExecutionLimits { Timeout = TimeSpan.FromMilliseconds(50) };
        exception = await Assert.ThrowsAsync<JsTerminationException>(() => engine.RunUntilSettledAsync(promise, limits));
        Assert.Equal(JsTerminationReason.Timeout, exception.Reason);
        #endregion

        // The memory of all the jobs; the engine and its limits are as before afterwards
        realm.Execute("(function spin() { new Array(1000).fill(1); Promise.resolve().then(spin); })()");
        exception = await Assert.ThrowsAsync<JsTerminationException>(() => engine.RunUntilSettledAsync(promise, new JsExecutionLimits { MemoryLimit = 16 * 1024 * 1024 }));
        Assert.Equal(JsTerminationReason.MemoryLimit, exception.Reason);
        Assert.Equal(100_000, realm.Execute("let n = 0; for (let i = 0; i < 100_000; i++) n++; n").AsNumber());

        // The code that reads the promise is bounded too
        var thenable = realm.Execute("({ get then() { for (;;) { } } })");
        exception = await Assert.ThrowsAsync<JsTerminationException>(() => engine.RunUntilSettledAsync(thenable, new JsExecutionLimits { MaxStatements = 1000 }));
        Assert.Equal(JsTerminationReason.StatementLimit, exception.Reason);
        Assert.Throws<ArgumentNullException>(() => { _ = engine.RunUntilSettledAsync(promise, limits: null!); });
    }

    [Fact]
    public async Task RunUntilSettledAsync_OptionsLimitsApplyToEachJob()
    {
        using var engine = new JsEngine(new JsEngineOptions { MaxStatements = 100 });
        var realm = engine.CreateRealm();
        var promise = realm.Execute("(async () => { let n = 0; for (let j = 0; j < 50; j++) { await null; for (let i = 0; i < 50; i++) n++; } return n; })()");
        using var cancellation = new CancellationTokenSource();
        Assert.Equal(2500, (await engine.RunUntilSettledAsync(promise, cancellation.Token)).AsNumber());
    }

    [Fact]
    public void Limits_ApplyToEvaluateAndCreateJsonModule()
    {
        // The parsing of the source
        using var engine = new JsEngine(new JsEngineOptions { MemoryLimit = 4 * 1024 * 1024 });
        var realm = engine.CreateRealm();
        var source = string.Concat(Enumerable.Repeat("x = [1, 2, 3];\n", 100_000));
        var exception = Assert.Throws<JsTerminationException>(() => realm.Evaluate(source));
        Assert.Equal(JsTerminationReason.MemoryLimit, exception.Reason);
        Assert.Equal(2, realm.Evaluate("1 + 1").AsNumber());

        var json = "[" + string.Join(',', Enumerable.Repeat("1", 1_000_000)) + "]";
        exception = Assert.Throws<JsTerminationException>(() => realm.CreateJsonModule(json));
        Assert.Equal(JsTerminationReason.MemoryLimit, exception.Reason);
        realm.CreateJsonModule("[1]");

        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        engine.Options.CancellationToken = cancellation.Token;
        Assert.Equal(JsTerminationReason.Canceled, Assert.Throws<JsTerminationException>(() => realm.CreateJsonModule("[1]")).Reason);
        Assert.Equal(JsTerminationReason.Canceled, Assert.Throws<JsTerminationException>(() => realm.Evaluate("1")).Reason);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CreatePromise_FailureOfTheConversionRejectsThePromise(bool exposeExceptionDetails)
    {
        using var engine = new JsEngine(new JsEngineOptions { ExposeExceptionDetails = exposeExceptionDetails });
        var realm = engine.CreateRealm();
        using var cancellation = new CancellationTokenSource();
        foreach (var (getResult, details) in new (Func<JsValue> GetResult, string Details)[]
        {
            (() => throw new NotSupportedException("no converter"), ": System.NotSupportedException: no converter"),
            (() => realm.FromDotNet(new Action(() => { })), ": System.NotSupportedException: "),
            // The conversion succeeds, but the promise cannot be resolved with the object
            (() => realm.Execute("({ get then() { fail(); } })"), ": System.NotSupportedException: from getter"),
        })
        {
            var completion = new TaskCompletionSource<int>();
            using (engine.Enter())
            {
                realm.GlobalObject.SetProperty("fail", realm.CreateFunction("fail", 0, (_, _) => throw new NotSupportedException("from getter")));
                realm.GlobalObject.SetProperty("promise", realm.CreatePromise(completion.Task, _ => getResult()));
            }

            var handled = realm.Execute("promise.then(() => 'fulfilled', e => String(e))");
            completion.SetResult(1);

            // The failure is an error of the host: it comes out of RunJobs, and the promise is rejected
            await engine.WaitForJobsAsync().WaitAsync(TimeSpan.FromMinutes(1));
            Assert.Throws<NotSupportedException>(engine.RunJobs);
            var message = (await engine.RunUntilSettledAsync(handled).WaitAsync(TimeSpan.FromMinutes(1))).AsString();
            if (exposeExceptionDetails)
            {
                Assert.StartsWith("Error: The execution was stopped by a .NET exception" + details, message);
            }
            else
            {
                Assert.Equal("Error: The execution was stopped by a .NET exception", message);
            }
        }

        // A completed task: the exception goes to the caller, and no promise is rejected
        var unhandled = 0;
        engine.UnhandledRejection += (_, _) => unhandled++;
        using (engine.Enter())
        {
            Assert.Throws<NotSupportedException>(() => realm.CreatePromise(Task.FromResult(1), _ => throw new NotSupportedException()));
        }

        engine.RunJobs();
        Assert.Equal(0, unhandled);
    }

    [Fact]
    public async Task Tasks_AsyncHostFunction()
    {
        #region JavaScriptEngine_TaskPromises
        using var engine = new JsEngine();
        var realm = engine.CreateRealm();
        using (engine.Enter())
        {
            // A .NET function returns a promise of a task: the engine settles it on its own thread when the task completes
            realm.GlobalObject.SetProperty("readText", realm.CreateFunction("readText", 1, (_, arguments) =>
            {
                var name = engine.ToDotNet<string>(arguments.Length > 0 ? arguments[0] : JsValue.Undefined);
                return realm.CreatePromise(ReadTextAsync(name), text => text);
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
            """);

        // Run the jobs and wait for the tasks until the promise settles
        var result = await engine.RunUntilSettledAsync(promise);
        Assert.Equal("content of a.txt | missing.txt not found", result.AsString());

        static async Task<string> ReadTextAsync(string name)
        {
            await Task.Delay(10);
            return name is "missing.txt" ? throw new FileNotFoundException(name + " not found") : "content of " + name;
        }
        #endregion
    }

    [Fact]
    public async Task Tasks_PromiseSettlement()
    {
        using var engine = new JsEngine();
        var realm = engine.CreateRealm();

        // Completed tasks settle the promise at once
        using (engine.Enter())
        {
            Assert.True(realm.CreatePromise(Task.CompletedTask).TryGetPromiseState(out var state, out var value, out _));
            Assert.Equal(JsPromiseState.Fulfilled, state);
            Assert.True(value.IsUndefined);

            Assert.True(realm.CreatePromise(Task.FromResult(new JsValue(3))).TryGetPromiseState(out state, out value, out _));
            Assert.Equal(3, value.AsNumber());

            Assert.True(realm.CreatePromise(Task.FromException<JsValue>(new JsException(new JsValue(7)))).TryGetPromiseState(out state, out value, out _));
            Assert.Equal(JsPromiseState.Rejected, state);
            Assert.Equal(7, value.AsNumber());

            Assert.True(realm.CreatePromise(Task.FromCanceled(new CancellationToken(canceled: true))).TryGetPromiseState(out state, out value, out _));
            Assert.Equal(JsPromiseState.Rejected, state);
            Assert.Equal("Error: A task was canceled.", engine.ToString(value));

            Assert.True(realm.CreatePromise(Task.FromResult(1), _ => throw new JsException("bad result")).TryGetPromiseState(out state, out value, out _));
            Assert.Equal(JsPromiseState.Rejected, state);
            Assert.Equal("Error: bad result", engine.ToString(value));
        }

        // A task that completes after the entry that created the promise returned
        var completion = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        JsValue promise;
        using (engine.Enter())
        {
            promise = realm.CreatePromise(completion.Task, value => value * 2);
        }

        _ = Task.Run(() => completion.SetResult(21));
        Assert.Equal(42, (await engine.RunUntilSettledAsync(promise).WaitAsync(TimeSpan.FromSeconds(30))).AsNumber());

        // A rejected JavaScript promise faults the task with a JsException
        var exception = await Assert.ThrowsAsync<JsException>(() => engine.RunUntilSettledAsync(realm.Execute("Promise.reject(new RangeError('no'))")));
        Assert.Equal("RangeError: no", exception.Message);

        // ToTask of a value that is not a promise
        var task = engine.ToTask(5);
        engine.RunJobs();
        Assert.Equal(5, (await task).AsNumber());

        // The pending tasks are canceled when the engine is disposed
        task = engine.ToTask(realm.Execute("new Promise(() => {})"));
        engine.Dispose();
        await Assert.ThrowsAsync<TaskCanceledException>(() => task);
        await Assert.ThrowsAsync<ObjectDisposedException>(() => engine.RunUntilSettledAsync(5));
    }

    [Fact]
    public async Task Tasks_TimeoutJobsWakeTheEventLoop()
    {
        // Atomics.waitAsync uses a timeout job: RunUntilSettledAsync waits for its delay
        using var engine = new JsEngine();
        var realm = engine.CreateRealm();
        var promise = realm.Execute("Atomics.waitAsync(new Int32Array(new SharedArrayBuffer(4)), 0, 0, 20).value");
        Assert.Equal("timed-out", (await engine.RunUntilSettledAsync(promise).WaitAsync(TimeSpan.FromSeconds(30))).AsString());
    }

    [Fact]
    public void UnhandledRejections_AreReportedAfterTheJobs()
    {
        #region JavaScriptEngine_UnhandledRejectionEvent
        using var engine = new JsEngine();
        var realm = engine.CreateRealm();
        var unhandled = new List<string>();
        var handledLater = new List<string>();
        engine.UnhandledRejection += (_, e) => unhandled.Add(engine.ToString(e.Reason));
        engine.RejectionHandled += (_, e) => handledLater.Add(engine.ToString(e.Reason));

        realm.Execute("""
            Promise.reject(new Error('caught')).catch(() => {});
            Promise.resolve().then(() => { globalThis.forgotten = Promise.reject(new Error('forgotten')); });
            """);

        // The rejections are reported once the jobs have run: a handler attached by a job in the meantime prevents it
        engine.RunJobs();
        Assert.Equal(["Error: forgotten"], unhandled);

        // A handler attached later is reported too
        realm.Execute("forgotten.catch(() => {})");
        engine.RunJobs();
        Assert.Equal(["Error: forgotten"], handledLater);
        #endregion

        // A rejection handled by a job of the same checkpoint is not reported
        realm.Execute("const p = Promise.reject(1); Promise.resolve().then(() => p.catch(() => {}));");
        engine.RunJobs();
        Assert.Single(unhandled);
    }

    [Fact]
    public void UnhandledRejections_KeepTheOrderOfTheRejections()
    {
        using var engine = new JsEngine();
        var realm = engine.CreateRealm();
        var unhandled = new List<double>();
        var handledLater = new List<double>();
        engine.UnhandledRejection += (_, e) => unhandled.Add(e.Reason.AsNumber());
        engine.RejectionHandled += (_, e) => handledLater.Add(e.Reason.AsNumber());
        foreach (var order in new[] { "a => a", "a => a.reverse()", "a => a.sort((x, y) => (x * 7 % 20) - (y * 7 % 20))" })
        {
            unhandled.Clear();
            handledLater.Clear();
            realm.Execute("globalThis.promises = Array.from({ length: 20 }, (_, i) => Promise.reject(i));");
            realm.Execute("for (const i of (" + order + ")(Array.from({ length: 20 }, (_, i) => i).filter(i => i % 5 !== 2))) promises[i].catch(() => {}); promises.push(Promise.reject(20));");
            engine.RunJobs();
            Assert.Equal([2, 7, 12, 17, 20], unhandled);
            Assert.Empty(handledLater);

            // A promise is reported as handled once, when it was reported as unhandled
            realm.Execute("for (const p of promises) p.catch(() => {});");
            engine.RunJobs();
            Assert.Equal([2, 7, 12, 17, 20], handledLater);
            Assert.HasCount(5, unhandled);
        }
    }

    [Fact]
    public void UnhandledRejections_HandledInReverseOrder()
    {
        // A search of each promise in the pending rejections would take minutes
        using var engine = new JsEngine();
        var realm = engine.CreateRealm();
        var unhandled = 0;
        engine.UnhandledRejection += (_, _) => unhandled++;
        realm.Execute("""
            const promises = [];
            for (let i = 0; i < 500_000; i++) promises.push(Promise.reject(i));
            for (let i = promises.length - 1; i > 0; i--) promises[i].catch(() => {});
            """);
        engine.RunJobs();
        Assert.Equal(1, unhandled);
    }

    [Fact]
    public void UntrustedCodeConfiguration()
    {
        #region JavaScriptEngine_UntrustedCode
        // The limits of the options apply to each entry (a script, a call, a job): the token stops the whole work
        using var cancellation = new CancellationTokenSource();
        using var engine = new JsEngine(new JsEngineOptions
        {
            Timeout = TimeSpan.FromSeconds(5),
            MaxStatements = 10_000_000,
            MemoryLimit = 64 * 1024 * 1024,
            RegExpTimeout = TimeSpan.FromMilliseconds(100),
            RecursionLimit = 1_000,
            MaxBigIntBitLength = 1 << 20,
            CancellationToken = cancellation.Token,
            AllowStringCompilation = false,
            CanBlock = false,
        });
        var realm = engine.CreateRealm();

        // A catastrophic regular expression is stopped by RegExpTimeout
        var exception = Assert.Throws<JsTerminationException>(() => realm.Execute("/^(a+)+$/.test('a'.repeat(40) + '!')"));
        Assert.Equal(JsTerminationReason.Timeout, exception.Reason);

        // Each job is short, but the chain of jobs never ends: only the budget of the whole work (the script and its jobs)
        // stops it. The budget starts with the work, so the creation of the engine does not count.
        cancellation.CancelAfter(TimeSpan.FromSeconds(1));
        exception = Assert.Throws<JsTerminationException>(() =>
        {
            realm.Execute("(function spin() { Promise.resolve().then(spin); })()");
            engine.RunJobs();
        });
        Assert.Equal(JsTerminationReason.Canceled, exception.Reason);
        #endregion
    }

    [Fact]
    public void Export_TheCollectionsAreCopied()
    {
        #region JavaScriptEngine_ExportCollections
        using var engine = new JsEngine();
        var realm = engine.CreateRealm();
        var article = new Article();
        using (engine.Enter())
        {
            realm.GlobalObject.SetProperty("article", realm.FromDotNet(article));
        }

        // The script changes a copy: the .NET list does not change
        Assert.Equal("new", realm.Execute("article.tags.push('lost'); article.tags.join()").AsString());

        // A method changes the .NET list
        Assert.Equal("new,draft", realm.Execute("article.addTag('draft'); article.tags.join()").AsString());

        // A script changes its copy, then assigns it
        realm.Execute("const authors = article.authors; authors.push('Bob'); article.authors = authors;");
        Assert.Equal(["Alice", "Bob"], (List<object?>)article.Authors!);

        // Read the property once before a loop: each read converts the whole list
        Assert.Equal("NEW,DRAFT", realm.Execute("const tags = article.tags; let text = []; for (let i = 0; i < tags.length; i++) text.push(tags[i].toUpperCase()); text.join()").AsString());
        #endregion

        Assert.Equal("false,true", realm.Execute("[article.tags === article.tags, Array.isArray(article.tags)].join()").AsString());
    }

    [Fact]
    public void Export_Class()
    {
        #region JavaScriptEngine_ExportClass
        using var engine = new JsEngine();
        var realm = engine.CreateRealm();
        using (engine.Enter())
        {
            // The constructor of the JavaScript class of Counter, created once per realm
            realm.GlobalObject.SetProperty("Counter", realm.GetClass(Counter.JsClass));
        }

        Assert.Equal(3, realm.Execute("const counter = new Counter(1); counter.increment(); counter.increment(); counter.value").AsNumber());
        Assert.Equal("Counter(13)", realm.Execute("counter.value += 10; `${counter}`").AsString());
        Assert.Equal(5, realm.Execute("Counter.parse('5').value").AsNumber());
        Assert.True(realm.Execute("counter.reset === undefined").AsBoolean());

        // The scripts can extend the class
        Assert.Equal(15, realm.Execute("class Double extends Counter { increment() { return super.increment(2); } } new Double(13).increment()").AsNumber());

        // An argument that cannot be converted is a TypeError of the script
        Assert.Equal("TypeError: 1.5 is not an integer", realm.Execute("try { counter.increment(1.5); } catch (e) { `${e}` }").AsString());

        // The .NET object of a JavaScript object, and the JavaScript object of a .NET object
        var counter = engine.ToDotNet<Counter>(realm.Execute("counter"));
        Assert.Equal(13, counter.Value);
        using (engine.Enter())
        {
            realm.GlobalObject.SetProperty("sameCounter", realm.FromDotNet(counter));
        }

        Assert.True(realm.Execute("sameCounter === counter").AsBoolean());
        #endregion

        Assert.True(realm.Execute("counter.clone() !== counter && counter.clone() instanceof Counter && counter.clone().value === 13").AsBoolean());
        Assert.Equal("function|Counter|0", realm.Execute("[typeof Counter, Counter.name, Counter.length].join('|')").AsString());
        Assert.Equal("increment|0|get value|set value", realm.Execute("""
            const descriptor = Object.getOwnPropertyDescriptor(Counter.prototype, 'value');
            [Counter.prototype.increment.name, Counter.prototype.increment.length, descriptor.get.name, descriptor.set.name].join('|')
            """).AsString());
        Assert.Equal("clone,constructor,increment,incrementLaterAsync,toString,value", realm.Execute("Object.getOwnPropertyNames(Counter.prototype).sort().join()").AsString());
        Assert.Equal("length,name,parse,prototype", realm.Execute("Object.getOwnPropertyNames(Counter).sort().join()").AsString());
        Assert.Equal("false|true|true|false|0", realm.Execute("""
            const method = Object.getOwnPropertyDescriptor(Counter.prototype, 'increment');
            const prototype = Object.getOwnPropertyDescriptor(Counter, 'prototype');
            [method.enumerable, method.writable, method.configurable, prototype.writable, Object.keys(counter).length].join('|')
            """).AsString());
        Assert.True(realm.Execute("Counter.prototype.constructor === Counter && Object.getPrototypeOf(counter) === Counter.prototype").AsBoolean());
        Assert.Equal("TypeError: Class constructor Counter cannot be invoked without 'new'", realm.Execute("try { Counter(); } catch (e) { `${e}` }").AsString());
        Assert.Equal("TypeError: Illegal invocation", realm.Execute("try { Counter.prototype.increment.call({}); } catch (e) { `${e}` }").AsString());
        Assert.Equal("TypeError", realm.Execute("try { Object.getOwnPropertyDescriptor(Counter.prototype, 'value').get.call(1); } catch (e) { e.name }").AsString());
        Assert.Equal(9, realm.Execute("const fromDefault = new Counter(); fromDefault.increment(); fromDefault.increment(undefined) + fromDefault.increment(5)").AsNumber());

        // The class is created once per realm
        using (engine.Enter())
        {
            Assert.Same(realm.GetClass(Counter.JsClass), realm.GetClass(Counter.JsClass));
            Assert.NotSame(realm.GetClass(Counter.JsClass), engine.CreateRealm().GetClass(Counter.JsClass));
            Assert.Equal("Counter", Counter.JsClass.Name);
            Assert.Equal(typeof(Counter), Counter.JsClass.Type);
            Assert.False(Counter.JsClass.IsStatic);
            Assert.Null(Counter.JsClass.BaseClass);
        }
    }

    [Fact]
    public void Export_StaticClass()
    {
        #region JavaScriptEngine_ExportStaticClass
        using var engine = new JsEngine();
        var realm = engine.CreateRealm();
        using (engine.Enter())
        {
            // The object of a static class
            realm.GlobalObject.SetProperty("app", realm.GetClass(AppApi.JsClass));
        }

        Assert.Equal("Hello, Ada!", realm.Execute("app.greet('Ada')").AsString());
        Assert.Equal("Hi, Ada!", realm.Execute("app.greet('Ada', 'Hi')").AsString());
        Assert.Equal("1.0", realm.Execute("app.version").AsString());
        Assert.Equal(5, realm.Execute("const point = app.createPoint(3, 4); Math.hypot(point.x, point.y)").AsNumber());

        // A parameter whose type is a non-nullable reference type requires a value
        Assert.Equal("TypeError: A value is required: undefined cannot be converted", realm.Execute("try { app.greet(); } catch (e) { `${e}` }").AsString());
        #endregion

        Assert.Equal("object|[object App]|2|1", realm.Execute("[typeof app, Object.prototype.toString.call(app), app.createPoint.length, app.greet.length].join('|')").AsString());
        Assert.Equal("TypeError", realm.Execute("try { app.greet(null); } catch (e) { e.name }").AsString());
        Assert.True(AppApi.JsClass.IsStatic);
    }

    [Fact]
    public void Export_Inheritance()
    {
        using var engine = new JsEngine();
        var realm = engine.CreateRealm();
        using (engine.Enter())
        {
            realm.GlobalObject.SetProperty("ExportedSquare", realm.GetClass(ExportedSquare.JsClass));
            Assert.Same(realm.GetClass(ExportedShape.JsClass), realm.GetClass(ExportedSquare.JsClass).GetPrototype());
            Assert.Same(ExportedShape.JsClass, ExportedSquare.JsClass.BaseClass);
        }

        // The methods of the base class call the overrides of the .NET class
        Assert.Equal("9|square 9|square|3", realm.Execute("const square = new ExportedSquare(3); [square.area(), square.describe(), square.baseName(), square.side].join('|')").AsString());
        Assert.Equal(16, realm.Execute("square.side = 4; square.area()").AsNumber());
        Assert.True(realm.Execute("""
            const Shape = Object.getPrototypeOf(ExportedSquare);
            Shape.name === 'ExportedShape' && square instanceof Shape && square instanceof ExportedSquare
              && Object.hasOwn(Shape.prototype, 'area') && !Object.hasOwn(ExportedSquare.prototype, 'area')
              && Object.hasOwn(ExportedSquare.prototype, 'side') && typeof ExportedSquare.count === 'number'
            """).AsBoolean());
        Assert.Equal("base static", realm.Execute("ExportedSquare.baseStatic()").AsString());

        // An abstract class cannot be created by the scripts
        Assert.Equal("TypeError: Illegal constructor", realm.Execute("try { new Shape(); } catch (e) { `${e}` }").AsString());

        // A .NET object is an object of the class of its runtime type
        using (engine.Enter())
        {
            ExportedShape shape = new ExportedSquare(2);
            realm.GlobalObject.SetProperty("shape", realm.FromDotNet(shape));
        }

        Assert.True(realm.Execute("shape instanceof ExportedSquare && shape.area() === 4").AsBoolean());

        // A member of a base class is called through the base class: an ignored or non-public member of the derived
        // class with the same name hides it from the scripts, or is not called instead of it
        using (engine.Enter())
        {
            realm.GlobalObject.SetProperty("ExportedHiding", realm.GetClass(ExportedHiding.JsClass));
            realm.GlobalObject.SetProperty("ExportedSelfPublishing", realm.GetClass(ExportedSelfPublishing.JsClass));
        }

        Assert.Equal("undefined|base", realm.Execute("const hiding = new ExportedHiding(); [typeof hiding.hidden, hiding.shadowed()].join('|')").AsString());

        // An override with [JsName] names the member of a base class that is not exported, not its overloads
        using (engine.Enter())
        {
            realm.GlobalObject.SetProperty("ExportedRenaming", realm.GetClass(ExportedRenaming.JsClass));
        }

        Assert.Equal("undefined|derived|x:derived", realm.Execute("const renaming = new ExportedRenaming(); [typeof renaming.describe, renaming.renamed(), renaming.describeWith('x')].join('|')").AsString());

        // A renamed property keeps the accessor that its override inherits
        Assert.Equal("undefined|3|4", realm.Execute("renaming.renamedValue = 3; renaming.renamedStored = 2; [typeof renaming.value, renaming.renamedValue, renaming.renamedStored].join('|')").AsString());

        // new returns the object that the .NET constructor created for itself, with the prototype of new.target
        Assert.Equal("true,true,true,true", realm.Execute("""
            const published = new ExportedSelfPublishing();
            const first = published === during && published.mark === 1;
            class SubPublishing extends ExportedSelfPublishing { }
            const sub = new SubPublishing();
            [first, sub === during, Object.getPrototypeOf(sub) === SubPublishing.prototype, sub instanceof ExportedSelfPublishing].join()
            """).AsString());
    }

    [Fact]
    public void Export_Conversions()
    {
        using var engine = new JsEngine();
        var realm = engine.CreateRealm();
        using (engine.Enter())
        {
            realm.GlobalObject.SetProperty("Conversions", realm.GetClass(ExportedConversions.JsClass));
            realm.GlobalObject.SetProperty("Counter", realm.GetClass(Counter.JsClass));
        }

        realm.Execute("const c = new Conversions('ignored')");
        Assert.True(realm.Execute("c.name === null && Conversions.length === 0").AsBoolean());
        Assert.Equal("Number|null|String", realm.Execute("c.describe(1, null, 'x')").AsString());
        Assert.Equal("Undefined|object|null", realm.Execute("c.describe(undefined, {}, undefined)").AsString());
        Assert.Equal("1,null,2,NaN,1.5,10,1.25,-2,True,null,5", realm.Execute("c.numbers(1, undefined, 2)").AsString());
        Assert.Equal("9007199254740991,1.5,255,1,2,3,4,5,False,j,7", realm.Execute("c.numbers(2 ** 53 - 1, 1.5, 255, 1, 2, 3, 4, 5, false, 'j', 7)").AsString());
        Assert.Equal("RangeError", realm.Execute("try { c.numbers(1, 2, 256); } catch (e) { e.name }").AsString());
        Assert.Equal("RangeError|RangeError", realm.Execute("[2 ** 96, -(2 ** 96)].map(value => { try { c.numbers(1, value, 1); } catch (e) { return e.name; } }).join('|')").AsString());
        Assert.StartsWith("792281625142643", realm.Execute("c.numbers(1, 2 ** 96 - 2 ** 43, 1).split(',')[1]").AsString(), StringComparison.Ordinal);
        Assert.Equal("0|null", realm.Execute("c.dates(new Date(0))").AsString());
        Assert.Equal("0|2001", realm.Execute("c.dates(new Date(0), new Date(Date.UTC(2001, 0, 1)))").AsString());

        // A Date outside the range of DateTimeOffset, and a value that cannot be converted to object, are errors of the script
        Assert.Equal("RangeError|RangeError|TypeError", realm.Execute("""
            [new Date(8.64e15), new Date(-8.64e15), 'not a date'].map(date => { try { c.dates(date); } catch (e) { return e.name; } }).join('|')
            """).AsString());
        Assert.Equal("TypeError|TypeError|TypeError", realm.Execute("""
            const cycle = {};
            cycle.self = cycle;
            [() => 1, cycle, Symbol()].map(value => { try { c.describe(1, null, value); } catch (e) { return e.name; } }).join('|')
            """).AsString());
        Assert.Equal("bigint|9", realm.Execute("const big = c.square(3n); `${typeof big}|${big}`").AsString());
        Assert.Equal("a2", realm.Execute("c.required('a', new Counter(2))").AsString());
        Assert.Equal("TypeError", realm.Execute("try { c.required('a', {}); } catch (e) { e.name }").AsString());
        Assert.Equal("TypeError", realm.Execute("try { c.required(undefined, new Counter()); } catch (e) { e.name }").AsString());
        Assert.True(realm.Execute("const k = new Counter(); c.optionalCounter(null) === null && c.optionalCounter(k) === k").AsBoolean());

        // A non-nullable parameter with a default value gets it for a missing or undefined argument, and rejects null
        Assert.Equal("x|x|y|TypeError", realm.Execute("[c.withDefault(), c.withDefault(undefined), c.withDefault('y'), (() => { try { c.withDefault(null); } catch (e) { return e.name; } })()].join('|')").AsString());
        Assert.Equal("true|1,2,3|a,b|1|x", realm.Execute("[Array.isArray(c.array()), c.array().join(), c.list().join(), c.dictionary().a, c.char()].join('|')").AsString());
        Assert.Equal("v|TypeError", realm.Execute("""
            c.set('v');
            const value = c.lastValue;
            c.lastValue = 'ignored';
            [value, (() => { 'use strict'; try { c.lastValue = 'w'; } catch (e) { return e.name; } })()].join('|')
            """).AsString());
        Assert.True(realm.Execute("c.name = 'n'; const named = c.name === 'n'; c.name = null; named && c.name === null").AsBoolean());
        Assert.Equal("TypeError", realm.Execute("try { c.requiredName = null; } catch (e) { e.name }").AsString());
        Assert.Equal("5|42|7|3|class", realm.Execute("c.field = 5; [c.field, c.readOnlyField, Conversions.constant, c.initOnly, c.class()].join('|')").AsString());

        // A .NET exception of a member is not a JavaScript error
        Assert.Throws<InvalidOperationException>(() => realm.Execute("try { c.throw(); } catch { }"));

        var conversions = engine.ToDotNet<ExportedConversions>(realm.Execute("c"));
        Assert.Equal(5, conversions.Field);
    }

    [Fact]
    public async Task Export_Tasks()
    {
        using var engine = new JsEngine();
        var realm = engine.CreateRealm();
        using (engine.Enter())
        {
            realm.GlobalObject.SetProperty("Conversions", realm.GetClass(ExportedConversions.JsClass));
            realm.GlobalObject.SetProperty("Counter", realm.GetClass(Counter.JsClass));
        }

        var promise = realm.Execute("""
            const c = new Conversions();
            Promise.all([new Counter(1).incrementLaterAsync(), c.valueAsync(), c.completeAsync()]).then(values => values.join())
            """);
        var result = await engine.RunUntilSettledAsync(promise);
        Assert.Equal("2,value,", result.AsString());
    }

    [Fact]
    public void Export_Marshalling()
    {
        using var engine = new JsEngine();
        var realm = engine.CreateRealm();
        var counter = new Counter(4);
        JsValue first;
        using (engine.Enter())
        {
            // FromDotNet creates the class of an exported .NET object, and always returns the same JavaScript object for it
            first = realm.FromDotNet(counter);
            Assert.True(JsEngine.SameValue(first, realm.FromDotNet(counter)));
            Assert.True(JsEngine.SameValue(first, realm.FromDotNet(new object[] { counter }).AsObject().GetProperty("0")));
            Assert.False(JsEngine.SameValue(first, engine.CreateRealm().FromDotNet(counter)));

            // The typed functions accept and return the exported classes
            realm.GlobalObject.SetProperty("counter", first);
            realm.GlobalObject.SetProperty("twice", realm.CreateFunction("twice", (Counter value) => value.Increment(value.Value)));
            realm.GlobalObject.SetProperty("make", realm.CreateFunction("make", (int value) => new Counter(value)));
            realm.GlobalObject.SetProperty("NotConstructible", realm.GetClass(ExportedNotConstructible.JsClass));
            realm.GlobalObject.SetProperty("Nested", realm.GetClass(ExportedContainer.Nested.JsClass));
        }

        Assert.Equal(8, realm.Execute("twice(counter)").AsNumber());
        Assert.Equal(8, counter.Value);
        Assert.Equal("Counter(2)", realm.Execute("String(make(2))").AsString());
        Assert.Same(counter, engine.ToDotNet(realm.Execute("counter")));
        Assert.Same(counter, engine.ToDotNet<Counter>(first));
        Assert.Null(engine.ToDotNet<Counter>(JsValue.Null));
        Assert.Throws<JsException>(() => engine.ToDotNet<Counter>(realm.Execute("({})")));
        Assert.Throws<JsException>(() => engine.ToDotNet(realm.Execute("new Date(-8.64e15)")));
        Assert.Throws<JsException>(() => engine.ToDotNet<DateTimeOffset>(realm.Execute("new Date(8.64e15)")));
        Assert.Equal("TypeError", realm.Execute("try { twice({}); } catch (e) { e.name }").AsString());

        // A class without public constructor cannot be created by the scripts
        Assert.Equal("TypeError: Illegal constructor", realm.Execute("try { new NotConstructible(); } catch (e) { `${e}` }").AsString());
        Assert.Equal("hello|Nested|nested", realm.Execute("[NotConstructible.create().hello(), Nested.name, new Nested().hello()].join('|')").AsString());
    }

    private sealed class FixedTimeProvider : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(2000, 1, 1, 0, 0, 0, TimeSpan.Zero);
    }

    private sealed class NoDebugger : JsDebugger
    {
    }

    private sealed class NoModuleLoader : JsModuleLoader
    {
        protected internal override void LoadImportedModule(JsModuleLoadRequest request) => throw new NotSupportedException();
    }
}

#region JavaScriptEngine_ExportClassDeclaration
// The source generator creates the JavaScript class: the class must be partial
[JsExport]
public sealed partial class Counter
{
    // The constructor of the JavaScript class: "new Counter()" or "new Counter(5)"
    public Counter(int start = 0) => Value = start;

    // An accessor of the prototype, named in camelCase: "counter.value"
    public int Value { get; set; }

    // A method of the prototype: "counter.increment(2)"
    public int Increment(int step = 1) => Value += step;

    // An instance of an exported class is converted to its JavaScript object
    public Counter Clone() => new(Value);

    [JsName("toString")]
    public override string ToString() => "Counter(" + Value.ToString(CultureInfo.InvariantCulture) + ")";

    [JsIgnore]
    public void Reset() => Value = 0;

    // A static member is a property of the constructor: "Counter.parse('5')"
    public static Counter Parse(string text) => new(int.Parse(text, CultureInfo.InvariantCulture));

    // A task is a promise
    public async Task<int> IncrementLaterAsync()
    {
        await Task.Yield();
        return Increment();
    }
}
#endregion

#region JavaScriptEngine_ExportCollectionsDeclaration
[JsExport]
public sealed partial class Article
{
    private readonly List<string> _tags = ["new"];

    // Each read creates a JavaScript array: a copy of the list
    public IReadOnlyList<string> Tags => _tags;

    public void AddTag(string tag) => _tags.Add(tag);

    // The setter receives a List<object?>: a new list with the values of the JavaScript array
    public object? Authors { get; set; } = new List<object?> { "Alice" };
}
#endregion

#region JavaScriptEngine_ExportStaticClassDeclaration
// A static class is a plain object, as Math
[JsExport(Name = "App")]
public static partial class AppApi
{
    public const string Version = "1.0";

    public static string Greet(string name, string greeting = "Hello") => greeting + ", " + name + "!";

    // A JsRealm parameter receives the realm of the function: it is not an argument of the script
    public static JsObject CreatePoint(JsRealm realm, double x, double y)
    {
        var point = realm.CreateObject();
        point.SetProperty("x", x);
        point.SetProperty("y", y);
        return point;
    }
}
#endregion

[JsExport]
public abstract partial class ExportedShape
{
    public abstract double Area();

    public virtual string Describe() => GetType().Name + " " + Area().ToString(CultureInfo.InvariantCulture);

    public static int Count { get; set; }
}

public abstract class ExportedSquareBase : ExportedShape
{
    public double Side { get; set; }

    public string BaseName() => "square base";

    public static string BaseStatic() => "base static";
}

[JsExport]
public sealed partial class ExportedSquare : ExportedSquareBase
{
    public ExportedSquare(double side) => Side = side;

    public override double Area() => Side * Side;

    public override string Describe() => "square " + Area().ToString(CultureInfo.InvariantCulture);

    public new string BaseName() => "square";
}

[JsExport]
internal sealed partial class ExportedConversions
{
    [JsConstructor]
    public ExportedConversions()
    {
    }

    public ExportedConversions(string name) => Name = name;

    public string? Name { get; set; }

    public string RequiredName { get; set; } = "";

    public string? LastValue { get; private set; }

    public int Field;

    public readonly int ReadOnlyField = 42;

    public const int Constant = 7;

    public int InitOnly { get; init; } = 3;

    public string Describe(JsValue value, JsObject? obj, object? any) => value.Kind + "|" + (obj is null ? "null" : "object") + "|" + (any?.GetType().Name ?? "null");

    public string Numbers(long a, decimal? b, byte c, double d = double.NaN, float e = 1.5f, ulong f = 10, decimal g = 1.25m, short h = -2, bool i = true, string? j = null, int? k = 5)
        => string.Join(',', a, b?.ToString(CultureInfo.InvariantCulture) ?? "null", c, d.ToString(CultureInfo.InvariantCulture), e.ToString(CultureInfo.InvariantCulture), f, g.ToString(CultureInfo.InvariantCulture), h, i, j ?? "null", k);

    public string Dates(DateTimeOffset date, DateTime? other) => date.ToUnixTimeMilliseconds().ToString(CultureInfo.InvariantCulture) + "|" + (other?.Year.ToString(CultureInfo.InvariantCulture) ?? "null");

    public BigInteger Square(BigInteger value) => value * value;

    public string Required(string text, Counter counter) => text + counter.Value.ToString(CultureInfo.InvariantCulture);

    public Counter? OptionalCounter(Counter? counter) => counter;

    public int[] Array() => [1, 2, 3];

    public List<string> List() => ["a", "b"];

    public Dictionary<string, int> Dictionary() => new(StringComparer.Ordinal) { ["a"] = 1 };

    public char Char() => 'x';

    public void Set(string value) => LastValue = value;

    public string WithDefault(string text = "x") => text + Name;

    public Task CompleteAsync() => Task.CompletedTask;

    public ValueTask<string> ValueAsync() => ValueTask.FromResult("value");

    public void Throw() => throw new InvalidOperationException("boom");

    [JsName("class")]
    public string @Class() => "class";
}

public class ExportedHidingBase
{
    public string Hidden() => "base";

    public string Shadowed() => "base";
}

[JsExport]
public sealed partial class ExportedHiding : ExportedHidingBase
{
    [JsIgnore]
    public new string Hidden() => "derived";

    internal new string Shadowed() => "derived";
}

public class ExportedRenamingBase
{
    public virtual string Describe() => "base";

    [JsName("describeWith")]
    public string Describe(string prefix) => prefix + ":" + Describe();

    public virtual int Value { get; set; }

    public virtual int Stored { get; set; }
}

[JsExport]
public sealed partial class ExportedRenaming : ExportedRenamingBase
{
    [JsName("renamed")]
    public override string Describe() => "derived";

    [JsName("renamedValue")]
    public override int Value => base.Value;

    [JsName("renamedStored")]
    public override int Stored { set => base.Stored = value * 2; }
}

[JsExport]
public partial class ExportedSelfPublishing
{
    public ExportedSelfPublishing(JsRealm realm)
    {
        var obj = realm.FromDotNet(this).AsObject();
        obj.SetProperty("mark", 1);
        realm.GlobalObject.SetProperty("during", obj);
    }
}

[JsExport]
public sealed partial class ExportedNotConstructible
{
    private ExportedNotConstructible()
    {
    }

    public static ExportedNotConstructible Create() => new();

    public string Hello() => "hello";
}

public static partial class ExportedContainer
{
    [JsExport]
    internal sealed partial class Nested
    {
        public string Hello() => "nested";
    }
}
