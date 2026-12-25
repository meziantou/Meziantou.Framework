using System.Runtime.CompilerServices;

namespace Meziantou.Framework.JavaScriptEngine.Tests.Builtins;

// The tests force hundreds of full garbage collections. Each one stops all the threads, for a time that depends on the memory of
// the whole process: next to the tests that use gigabytes, the collections would follow each other for a minute, and the other
// tests would exceed their time limits
[TestClass(DisableParallelization = true)]
public sealed class WeakCollectionTests
{
    private static JsValue Invoke(JsValue target, string name, params JsValue[] arguments) => CollectionsTestEngine.Invoke(target, name, arguments);

    private static void CollectGarbage()
    {
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
    }

    // In a separate method: in Debug builds, the local of the out argument would keep the target alive until the end of the test
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static bool IsAlive(WeakReference<JsObject> reference) => reference.TryGetTarget(out _);

    [Fact]
    public void WeakMap_SetGetHasDelete()
    {
        using var test = new CollectionsTestEngine();
        var map = test.New("WeakMap");
        var key = test.Object();
        var symbol = new JsSymbol("local");
        Assert.Same(map.AsObject(), Invoke(map, "set", key, 1).AsObject());
        Invoke(map, "set", key, 2);
        Invoke(map, "set", symbol, 3);
        Invoke(map, "set", WellKnownSymbols.Iterator, 4);
        Assert.Equal(2, Invoke(map, "get", key).AsNumber());
        Assert.Equal(3, Invoke(map, "get", symbol).AsNumber());
        Assert.Equal(4, Invoke(map, "get", WellKnownSymbols.Iterator).AsNumber());
        Assert.True(Invoke(map, "has", key).AsBoolean());
        Assert.True(Invoke(map, "delete", key).AsBoolean());
        Assert.False(Invoke(map, "delete", key).AsBoolean());
        Assert.False(Invoke(map, "has", key).AsBoolean());

        // Values that cannot be held weakly
        var registered = new JsSymbol("registered", isRegistered: true);
        Assert.True(Invoke(map, "get", 1).IsUndefined);
        Assert.False(Invoke(map, "has", registered).AsBoolean());
        Assert.False(Invoke(map, "delete", "a").AsBoolean());
        test.AssertThrows(ErrorType.TypeError, () => Invoke(map, "set", 1, 1));
        test.AssertThrows(ErrorType.TypeError, () => Invoke(map, "set", registered, 1));
        test.AssertThrows(ErrorType.TypeError, () => CollectionsTestEngine.Get(test.Realm.Intrinsics.WeakMapPrototype, "get").AsObject().Call(test.New("Map"), [key]));
    }

    [Fact]
    public void WeakMap_ConstructorFromIterable()
    {
        using var test = new CollectionsTestEngine();
        var key = test.Object();
        var map = test.New("WeakMap", test.Iterable(test.Array(key, 1)));
        Assert.Equal(1, Invoke(map, "get", key).AsNumber());

        test.AssertThrows(ErrorType.TypeError, () => test.New("WeakMap", test.Iterable(test.Array(1, 1))));
        Assert.Equal(["return"], test.Log);
    }

    [Fact]
    public void WeakMap_GetOrInsert()
    {
        using var test = new CollectionsTestEngine();
        var map = test.New("WeakMap");
        var key = test.Object();
        Assert.Equal(1, Invoke(map, "getOrInsert", key, 1).AsNumber());
        Assert.Equal(1, Invoke(map, "getOrInsert", key, 2).AsNumber());
        test.AssertThrows(ErrorType.TypeError, () => Invoke(map, "getOrInsert", 1, 2));

        var other = test.Object();
        Assert.Equal(3, Invoke(map, "getOrInsertComputed", other, test.Function((_, arguments) =>
        {
            Assert.Same(other, arguments[0].AsObject());
            Invoke(map, "set", other, 2);
            return 3;
        })).AsNumber());
        Assert.Equal(3, Invoke(map, "get", other).AsNumber());
        Assert.Equal(3, Invoke(map, "getOrInsertComputed", other, test.Function((_, _) => throw new InvalidOperationException())).AsNumber());

        // The callback is validated before the key
        test.AssertThrows(ErrorType.TypeError, () => Invoke(map, "getOrInsertComputed", 1, test.Function((_, _) => throw new InvalidOperationException())));
        test.AssertThrows(ErrorType.TypeError, () => Invoke(map, "getOrInsertComputed", key, 1));
    }

    [Fact]
    public void WeakSet_AddHasDelete()
    {
        using var test = new CollectionsTestEngine();
        var value = test.Object();
        var set = test.New("WeakSet", test.Iterable(value));
        Assert.True(Invoke(set, "has", value).AsBoolean());
        Assert.Same(set.AsObject(), Invoke(set, "add", value).AsObject());
        Assert.True(Invoke(set, "delete", value).AsBoolean());
        Assert.False(Invoke(set, "has", value).AsBoolean());
        Assert.False(Invoke(set, "delete", 1).AsBoolean());
        test.AssertThrows(ErrorType.TypeError, () => Invoke(set, "add", 1));
        test.AssertThrows(ErrorType.TypeError, () => test.New("WeakSet", test.Iterable(1)));
        Assert.Equal(["return"], test.Log);
        Assert.Equal("WeakSet", CollectionsTestEngine.Get(set, WellKnownSymbols.ToStringTag).AsString());
    }

    [Fact]
    public void WeakMap_DoesNotKeepKeysAlive()
    {
        using var test = new CollectionsTestEngine();
        var map = test.New("WeakMap");
        var key = AddObjectKey(test, map);
        CollectGarbage();
        Assert.False(IsAlive(key));
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference<JsObject> AddObjectKey(CollectionsTestEngine test, JsValue map)
    {
        var key = test.Object();
        Invoke(map, "set", key, test.Object(("self", key)));
        return new WeakReference<JsObject>(key);
    }

    /// <summary>A chain of entries, where each value has the next key: the garbage collector must not scan it in quadratic time (no limit of the engine can stop a collection).</summary>
    [Theory]
    [InlineData("const map = new WeakMap(); add = (key, value) => map.set(key, value); create = () => ({});")]
    [InlineData("const map = new WeakMap(); add = (key, value) => map.set(key, value); create = () => Symbol();")]
    [InlineData("let registry = new FinalizationRegistry(() => {}); add = (key, value) => registry.register(key, value); create = () => ({}); done = () => registry = null;")]
    [InlineData("let registry = new FinalizationRegistry(() => {}); add = (key, value) => registry.register({}, value, key); create = () => ({}); done = () => registry = null;")]
    public void ChainOfEntries_IsCollectedInLinearTime(string code)
    {
        using var engine = new JsEngine();
        var realm = engine.CreateRealm();
        realm.Execute($$"""
            var add, create, done;
            {{code}}
            const first = create();
            for (let i = 0, key = first; i < 20_000; i++) { const next = create(); add(key, next); key = next; }
            done?.();
            """);

        // About one minute when it is quadratic, a few milliseconds otherwise
        var start = System.Diagnostics.Stopwatch.GetTimestamp();
        GC.Collect();
        Assert.True(System.Diagnostics.Stopwatch.GetElapsedTime(start) < TimeSpan.FromSeconds(15));
        GC.KeepAlive(realm);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void DeadCollection_ReleasesItsValuesWhileTheKeysLive(bool isSymbol)
    {
        using var test = new CollectionsTestEngine();
        JsValue key = isSymbol ? new JsSymbol("key") : test.Object();
        var values = AddToDeadCollections(test, key);
        for (var i = 0; i < 20 && values.Exists(IsAlive); i++)
        {
            CollectGarbage();
        }

        Assert.DoesNotContain(values, IsAlive);
        GC.KeepAlive(key);

        [MethodImpl(MethodImplOptions.NoInlining)]
        static List<WeakReference<JsObject>> AddToDeadCollections(CollectionsTestEngine test, JsValue key)
        {
            var mapValue = test.Object();
            Invoke(test.New("WeakMap"), "set", key, mapValue);
            var heldValue = test.Object();
            Invoke(test.New("FinalizationRegistry", test.Function((_, _) => default)), "register", key, heldValue);
            var tokenHeldValue = test.Object();
            Invoke(test.New("FinalizationRegistry", test.Function((_, _) => default)), "register", test.Object(), tokenHeldValue, key);
            return [new(mapValue), new(heldValue), new(tokenHeldValue)];
        }
    }

    [Fact]
    public void WeakMap_WellKnownSymbolKey_DoesNotKeepTheRealmAlive()
    {
        // The value references the map through its realm, and the key is never collected
        var realm = CreateRealmReference();
        for (var i = 0; i < 20 && IsRealmAlive(realm); i++)
        {
            CollectGarbage();
        }

        Assert.False(IsRealmAlive(realm));

        [MethodImpl(MethodImplOptions.NoInlining)]
        static WeakReference<JsRealm> CreateRealmReference()
        {
            using var engine = new JsEngine();
            var realm = engine.CreateRealm();
            Assert.Equal("object undefined true false", realm.Execute("""
                var map = new WeakMap([[Symbol.iterator, {}], [Symbol.match, 1]]), set = new WeakSet([Symbol.iterator]);
                [typeof map.get(Symbol.iterator), typeof map.get(Symbol.species), map.delete(Symbol.match), map.delete(Symbol.match)].join(' ');
                """).AsString());
            return new WeakReference<JsRealm>(realm);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        static bool IsRealmAlive(WeakReference<JsRealm> realm) => realm.TryGetTarget(out _);
    }

    [Fact]
    public void WeakMap_KeyInManyMaps()
    {
        using var test = new CollectionsTestEngine();
        foreach (var key in new JsValue[] { test.Object(), new JsSymbol("key") })
        {
            var maps = Enumerable.Range(0, 200).Select(_ => test.New("WeakMap")).ToArray();
            for (var i = 0; i < maps.Length; i++)
            {
                Invoke(maps[i], "set", key, i);
                Assert.Equal(0, Invoke(maps[0], "get", key).AsNumber());
            }

            for (var i = 0; i < maps.Length; i += 3)
            {
                Assert.True(Invoke(maps[i], "delete", key).AsBoolean());
                Assert.False(Invoke(maps[i], "delete", key).AsBoolean());
            }

            for (var i = 0; i < maps.Length; i++)
            {
                Assert.Equal(i % 3 != 0, Invoke(maps[i], "has", key).AsBoolean());
                Assert.Equal(i % 3 == 0 ? JsValue.Undefined : i, Invoke(maps[i], "get", key));
                Invoke(maps[i], "set", key, -i);
                Assert.Equal(-i, Invoke(maps[i], "get", key).AsNumber());
            }
        }
    }

    [Fact]
    public void WeakMap_KeyDropsTheEntriesOfTheDeadMaps()
    {
        using var test = new CollectionsTestEngine();
        var key = test.Object();
        for (var i = 0; i < 50; i++)
        {
            for (var j = 0; j < 100; j++)
            {
                Invoke(test.New("WeakMap"), "set", key, j);
            }

            CollectGarbage();
            CollectGarbage();
        }

        // 5000 maps were created, and at most the ones of the last rounds are alive
        var count = key.PrivateElements!.WeakEntries is WeakEntryIndex index ? index.Entries.Count : 0;
        Assert.True(count < 1000, $"The key has {count} entries");
    }

    [Fact]
    public void WeakEntries_ReusesTheHandlesOfTheRemovedEntries()
    {
        using var test = new CollectionsTestEngine();
        var entries = new WeakEntries();
        var keys = Enumerable.Range(0, 100).Select(_ => test.Object()).ToArray();
        for (var i = 0; i < 10_000; i++)
        {
            var key = keys[i % keys.Length];
            var entry = new TestWeakEntry();
            entries.Add(key, entry);
            Assert.Same(entry, entries.Find(key));
            if (i % keys.Length != 0 || i > keys.Length)
            {
                Assert.Same(entry, entries.Remove(key));
                Assert.Null(entries.Find(key));
            }
            else
            {
                keys[0] = test.Object();
            }
        }

        // The handles of the removed entries are used again before the garbage collector runs
        Assert.True(entries.HandleCount <= 16, $"{entries.HandleCount} handles");
    }

    private sealed class TestWeakEntry : WeakEntry
    {
        public override void Clear()
        {
        }
    }

    [Fact]
    public void WeakMap_SymbolKeyUsedByConcurrentEngines()
    {
        // Unlike the objects, the symbols can be used by several engines at the same time
        var symbols = Enumerable.Range(0, 4).Select(i => JsSymbol.Create("shared" + i.ToString(System.Globalization.CultureInfo.InvariantCulture))).ToArray();
        Parallel.For(0, 8, _ =>
        {
            using var engine = new JsEngine();
            var realm = engine.CreateRealm();
            using var scope = engine.Enter();
            for (var i = 0; i < symbols.Length; i++)
            {
                realm.GlobalObject.SetProperty("symbol" + i.ToString(System.Globalization.CultureInfo.InvariantCulture), symbols[i]);
            }

            Assert.True(realm.Execute("""
                (() => {
                  const symbols = [symbol0, symbol1, symbol2, symbol3];
                  for (let i = 0; i < 500; i++) {
                    const maps = Array.from({ length: 10 }, () => new WeakMap());
                    maps.forEach((map, j) => symbols.forEach((symbol, k) => map.set(symbol, i + j + k)));
                    if (!maps.every((map, j) => symbols.every((symbol, k) => map.get(symbol) === i + j + k && map.delete(symbol)))) return false;
                    if (maps.some(map => symbols.some(symbol => map.has(symbol)))) return false;
                    symbols.forEach(symbol => maps[0].set(symbol, 1));
                  }
                  return true;
                })()
                """).AsBoolean());
        });
    }

    [Fact]
    public void WeakRef_Deref()
    {
        using var test = new CollectionsTestEngine();
        var target = test.Object();
        var weakRef = test.New("WeakRef", target);
        Assert.Same(target, Invoke(weakRef, "deref").AsObject());
        Assert.Equal("WeakRef", CollectionsTestEngine.Get(weakRef, WellKnownSymbols.ToStringTag).AsString());
        test.AssertThrows(ErrorType.TypeError, () => test.New("WeakRef", 1));
        test.AssertThrows(ErrorType.TypeError, () => test.New("WeakRef", new JsSymbol("registered", isRegistered: true)));
        test.AssertThrows(ErrorType.TypeError, () => test.Global("WeakRef").Call(JsValue.Undefined, [target]));
        test.AssertThrows(ErrorType.TypeError, () => CollectionsTestEngine.Get(test.Realm.Intrinsics.WeakRefPrototype, "deref").AsObject().Call(target, []));
    }

    [Fact]
    public void WeakRef_TargetIsKeptUntilClearKeptObjects()
    {
        using var test = new CollectionsTestEngine();
        var weakRef = CreateWeakRef(test, out var target);

        // The constructor added the target to the kept objects
        CollectGarbage();
        Assert.True(IsAlive(target));
        Assert.False(IsDerefUndefined(weakRef));

        // deref() kept it again; the end of a job clears the list
        test.Engine.EnqueuePromiseJob(static (_, _) => { }, null, default, test.Realm);
        test.Engine.RunJobs();
        CollectGarbage();
        Assert.False(IsAlive(target));
        Assert.True(IsDerefUndefined(weakRef));
    }

    /// <summary>An application that never calls RunJobs does not keep the targets.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void WeakRef_TargetIsReleasedAtTheEndOfTheScript(bool useScope)
    {
        using var engine = new JsEngine();
        var realm = engine.CreateRealm();
        if (useScope)
        {
            // An execution scope is one entry: its kept objects are released when it ends, or when it runs the jobs
            using var scope = engine.EnterExecutionScope();
            realm.Execute("var ref = new WeakRef({}); ref.deref(); ref.deref(); 0");
            CollectGarbage();
            Assert.True(realm.Execute("ref.deref() !== undefined").AsBoolean());
            engine.RunJobs();
            CollectGarbage();
            Assert.True(realm.Execute("ref.deref() === undefined").AsBoolean());
            realm.Execute("ref = new WeakRef({}); 0");
        }
        else
        {
            realm.Execute("var ref = new WeakRef({}); ref.deref(); ref.deref(); 0");
        }

        CollectGarbage();
        Assert.True(realm.Execute("ref.deref() === undefined").AsBoolean());
    }

    /// <summary>The limits of an operation are not an entry: the running job is still a synchronous sequence.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task WeakRef_TargetIsKeptWhileAJobRunsTheJobs(bool useLimits)
    {
        using var engine = new JsEngine();
        var realm = engine.CreateRealm();
        var isKept = false;
        var promise = realm.Execute("var resolve; new Promise(r => resolve = r)");
        engine.EnqueueJob(() =>
        {
            realm.Execute("var ref = new WeakRef({}); 0");
            engine.RunJobs();
            CollectGarbage();
            isKept = realm.Execute("ref.deref() !== undefined").AsBoolean();
            realm.Execute("resolve(); 0");
        });

        await (useLimits
            ? engine.RunUntilSettledAsync(promise, new JsExecutionLimits { Timeout = TimeSpan.FromMinutes(5) })
            : engine.RunUntilSettledAsync(promise));
        Assert.True(isKept);
    }

    /// <summary>The promise jobs that follow a script are in the same synchronous sequence, as in the browsers.</summary>
    [Fact]
    public void WeakRef_TargetIsKeptUntilTheEndOfThePromiseJobs()
    {
        using var engine = new JsEngine();
        var realm = engine.CreateRealm();
        using (engine.Enter())
        {
            realm.GlobalObject.SetProperty("gc", realm.CreateFunction("gc", 0, (_, _) =>
            {
                CollectGarbage();
                return default;
            }));
        }

        realm.Execute("""
            var log = [];
            var ref = new WeakRef({});
            (async () => {
              for (let i = 0; i < 3; i++) { await undefined; gc(); log.push(ref.deref() !== undefined); }
              await undefined;
              gc();
              log.push(ref.deref() !== undefined);
            })();
            """);
        CollectGarbage();
        engine.RunJobs();
        Assert.Equal("true,true,true,true", realm.Execute("log.join()").AsString());
        CollectGarbage();
        Assert.True(realm.Execute("ref.deref() === undefined").AsBoolean());
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static JsValue CreateWeakRef(CollectionsTestEngine test, out WeakReference<JsObject> target)
    {
        var obj = test.Object();
        target = new WeakReference<JsObject>(obj);
        return test.New("WeakRef", obj);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static bool IsDerefUndefined(JsValue weakRef) => Invoke(weakRef, "deref").IsUndefined;

    [Fact]
    public void FinalizationRegistry_Validation()
    {
        using var test = new CollectionsTestEngine();
        test.AssertThrows(ErrorType.TypeError, () => test.New("FinalizationRegistry", 1));
        test.AssertThrows(ErrorType.TypeError, () => test.Global("FinalizationRegistry").Call(JsValue.Undefined, [test.Function((_, _) => default)]));

        var registry = test.New("FinalizationRegistry", test.Function((_, _) => default));
        var target = test.Object();
        Assert.True(Invoke(registry, "register", target, 1).IsUndefined);
        test.AssertThrows(ErrorType.TypeError, () => Invoke(registry, "register", 1, 1));
        test.AssertThrows(ErrorType.TypeError, () => Invoke(registry, "register", target, target));
        test.AssertThrows(ErrorType.TypeError, () => Invoke(registry, "register", target, 1, 1));
        test.AssertThrows(ErrorType.TypeError, () => Invoke(registry, "unregister", 1));
        Assert.False(Invoke(registry, "unregister", test.Object()).AsBoolean());

        var token = test.Object();
        Invoke(registry, "register", target, 1, token);
        Invoke(registry, "register", test.Object(), 2, token);
        Assert.True(Invoke(registry, "unregister", token).AsBoolean());
        Assert.False(Invoke(registry, "unregister", token).AsBoolean());
        Assert.Equal(1, ((JsFinalizationRegistry)registry.AsObject()).CellCount);
        Assert.Equal("FinalizationRegistry", CollectionsTestEngine.Get(registry, WellKnownSymbols.ToStringTag).AsString());
    }

    [Fact]
    public void FinalizationRegistry_CallsCleanupInAJob()
    {
        using var test = new CollectionsTestEngine();
        var heldValues = new List<string>();
        var registry = test.New("FinalizationRegistry", test.Function((thisValue, arguments) =>
        {
            Assert.True(thisValue.IsUndefined);
            heldValues.Add(arguments[0].ToString());
            return default;
        }));
        var token = test.Object();
        RegisterTargets(test, registry, token);

        // The finalizers enqueue a job; the callbacks run on this thread, from RunJobs
        for (var i = 0; i < 20 && heldValues.Count < 2; i++)
        {
            CollectGarbage();
            test.Engine.RunJobs();
        }

        heldValues.Sort(StringComparer.Ordinal);
        Assert.Equal(["first", "second"], heldValues);
        Assert.Equal(0, ((JsFinalizationRegistry)registry.AsObject()).CellCount);
        GC.KeepAlive(token);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void RegisterTargets(CollectionsTestEngine test, JsValue registry, JsObject token)
    {
        Invoke(registry, "register", test.Object(), "first");
        Invoke(registry, "register", test.Object(), "second", test.Object());
        Invoke(registry, "register", test.Object(), "unregistered", token);
        Invoke(registry, "unregister", token);
    }

    [Fact]
    public void FinalizationRegistry_ReleasesTheUnregisteredCells()
    {
        using var test = new CollectionsTestEngine();
        var registry = test.New("FinalizationRegistry", test.Function((_, _) => default));
        var target = test.Object();
        var token = test.Object();
        var otherToken = test.Object();
        var heldValues = Register();
        CollectGarbage();
        Assert.DoesNotContain(heldValues, IsAlive);
        Assert.Equal(1, ((JsFinalizationRegistry)registry.AsObject()).CellCount);

        // The cell of the other token is still registered
        Assert.True(Invoke(registry, "unregister", otherToken).AsBoolean());
        Assert.False(Invoke(registry, "unregister", token).AsBoolean());
        GC.KeepAlive(target);

        [MethodImpl(MethodImplOptions.NoInlining)]
        List<WeakReference<JsObject>> Register()
        {
            var result = new List<WeakReference<JsObject>>();
            Invoke(registry, "register", target, 0, otherToken);
            for (var i = 0; i < 100; i++)
            {
                var heldValue = test.Object();
                result.Add(new(heldValue));
                Invoke(registry, "register", target, heldValue, token);
                Invoke(registry, "register", target, heldValue, token);
                Assert.True(Invoke(registry, "unregister", token).AsBoolean());
            }

            return result;
        }
    }

    [Fact]
    public void FinalizationRegistry_ReleasesTheCleanedCellsOfALiveToken()
    {
        using var test = new CollectionsTestEngine();
        var count = 0;
        var registry = test.New("FinalizationRegistry", test.Function((_, _) =>
        {
            count++;
            return default;
        }));
        var token = test.Object();
        var target = test.Object();
        var heldValues = Register();
        for (var i = 0; i < 20 && count < 100; i++)
        {
            CollectGarbage();
            test.Engine.RunJobs();
        }

        Assert.Equal(100, count);
        CollectGarbage();
        Assert.DoesNotContain(heldValues, IsAlive);
        Assert.Equal(1, ((JsFinalizationRegistry)registry.AsObject()).CellCount);
        Assert.True(Invoke(registry, "unregister", token).AsBoolean());
        GC.KeepAlive(target);

        [MethodImpl(MethodImplOptions.NoInlining)]
        List<WeakReference<JsObject>> Register()
        {
            var result = new List<WeakReference<JsObject>>();
            Invoke(registry, "register", target, 0, token);
            for (var i = 0; i < 100; i++)
            {
                var heldValue = test.Object();
                result.Add(new(heldValue));
                Invoke(registry, "register", test.Object(), heldValue, token);
            }

            return result;
        }
    }

    /// <summary>The callbacks that did not run when one of them throws, or is stopped by a limit, run in another job.</summary>
    [Theory]
    [InlineData("throw new Error('cleanup')", typeof(JsException))]
    [InlineData("while (true) {}", typeof(JsTerminationException))]
    [InlineData("hostError()", typeof(InvalidOperationException))]
    public void FinalizationRegistry_CleansUpTheOtherCellsAfterAnError(string code, Type exceptionType)
    {
        using var engine = new JsEngine(new JsEngineOptions { MaxStatements = 100_000 });
        var realm = engine.CreateRealm();
        using var scope = engine.Enter();
        realm.GlobalObject.SetProperty("hostError", realm.CreateFunction("hostError", 0, (_, _) => throw new InvalidOperationException()));
        realm.Execute($$"""
            var count = 0, target = {};
            var registry = new FinalizationRegistry(value => { count++; if (count === 1) { {{code}} } });
            registry.register(target, 1);
            registry.register(target, 2);
            registry.register(target, 3);
            target = null;
            for (let i = 0; i < 5; i++) registry.register({}, i);
            """);

        // Runs once the targets are collected: the cleanup is not scheduled again by another collection
        var registry = (JsFinalizationRegistry)realm.Execute("registry").AsObject();
        for (var i = 0; i < 20 && registry.CollectedTargetCount < 6; i++)
        {
            CollectGarbage();
        }

        Assert.Equal(6, registry.CollectedTargetCount);
        var exception = Assert.ThrowsAny<Exception>(engine.RunJobs);
        Assert.IsType(exceptionType, exception);
        Assert.Equal(1, realm.Execute("count").AsNumber());
        engine.RunJobs();
        Assert.Equal(8, realm.Execute("count").AsNumber());
        Assert.Equal(0, registry.CellCount);
    }
}
