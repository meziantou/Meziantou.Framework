using System.Runtime.CompilerServices;

namespace Meziantou.Framework.JavaScriptEngine.Tests.Builtins;

public sealed class KeyedCollectionTests
{
    private static JsValue Invoke(JsValue target, string name, params JsValue[] arguments) => CollectionsTestEngine.Invoke(target, name, arguments);

    private static List<string> Keys(JsValue collection) => CollectionsTestEngine.Iterate(Invoke(collection, "keys")).ConvertAll(v => v.ToString());

    private static JsValue Next(JsValue iterator) => Invoke(iterator, "next");

    private static string NextValue(JsValue iterator)
    {
        var result = Next(iterator);
        return CollectionsTestEngine.Get(result, "done").AsBoolean() ? "<done>" : CollectionsTestEngine.Get(result, "value").ToString();
    }

    private static JsValue NewMap(CollectionsTestEngine test, params JsValue[] keys)
    {
        var map = test.New("Map");
        foreach (var key in keys)
        {
            Invoke(map, "set", key, key.IsNumber ? key.AsNumber() * 10 : key);
        }

        return map;
    }

    private static JsValue NewSet(CollectionsTestEngine test, params JsValue[] values) => test.New("Set", test.Iterable(values));

    /// <summary>An object with size, has and keys, whose has and keys calls are logged.</summary>
    private static JsObject SetLike(CollectionsTestEngine test, double size, params JsValue[] values)
    {
        return test.Object(
            ("size", size),
            ("has", test.Function((_, arguments) =>
            {
                test.Log.Add("has:" + arguments[0]);
                return values.Any(v => JsOperations.SameValueZero(v, arguments[0]));
            })),
            ("keys", test.Function((_, _) =>
            {
                test.Log.Add("keys");
                return IteratorOperations.GetIterator(test.Iterable(values)).Iterator;
            })));
    }

    [Fact]
    public void Map_Properties()
    {
        using var test = new CollectionsTestEngine();
        var map = test.Global("Map");
        var prototype = test.Realm.Intrinsics.MapPrototype;
        Assert.Equal(0, CollectionsTestEngine.Get(map, "length").AsNumber());
        Assert.Same(CollectionsTestEngine.Get(prototype, "entries").AsObject(), CollectionsTestEngine.Get(prototype, WellKnownSymbols.Iterator).AsObject());
        Assert.Equal("Map", CollectionsTestEngine.Get(prototype, WellKnownSymbols.ToStringTag).AsString());
        Assert.True(prototype.GetOwnProperty(new PropertyKey("size"), out var size));
        Assert.Equal("get size", CollectionsTestEngine.Get(size.Get, "name").AsString());
        Assert.True(size.Set.IsUndefined);
        Assert.Equal(2, CollectionsTestEngine.Get(CollectionsTestEngine.Get(prototype, "getOrInsertComputed"), "length").AsNumber());
        Assert.Same(test.Realm.Intrinsics.IteratorPrototype, test.Realm.Intrinsics.MapIteratorPrototype.PrototypeSlot);
        Assert.Equal("Map Iterator", CollectionsTestEngine.Get(test.Realm.Intrinsics.MapIteratorPrototype, WellKnownSymbols.ToStringTag).AsString());
        test.AssertThrows(ErrorType.TypeError, () => map.Call(JsValue.Undefined, []));
    }

    [Fact]
    public void Map_SameValueZeroKeys()
    {
        using var test = new CollectionsTestEngine();
        var map = test.New("Map");
        Invoke(map, "set", -0d, "zero");
        Invoke(map, "set", double.NaN, "nan");
        Invoke(map, "set", "a" + new string('b', 100), "long string");
        Invoke(map, "set", JsValue.FromJsString(JsString.Concat(JsString.Create("a"), JsString.Create(new string('b', 100)))), "rope");
        Invoke(map, "set", JsValue.Undefined, "undefined");
        Invoke(map, "set", JsValue.Null, "null");
        Invoke(map, "set", "1", "string 1");
        Invoke(map, "set", 1, "number 1");

        Assert.Equal(7, CollectionsTestEngine.Get(map, "size").AsNumber());
        Assert.Equal("zero", Invoke(map, "get", 0).AsString());
        Assert.Equal("nan", Invoke(map, "get", double.NaN).AsString());
        Assert.Equal("rope", Invoke(map, "get", "a" + new string('b', 100)).AsString());
        Assert.Equal("undefined", Invoke(map, "get").AsString());
        Assert.Equal("string 1", Invoke(map, "get", "1").AsString());
        Assert.Equal("number 1", Invoke(map, "get", 1).AsString());
        Assert.True(Invoke(map, "has", JsValue.Null).AsBoolean());

        // -0 is stored as +0
        var firstKey = CollectionsTestEngine.Iterate(Invoke(map, "keys"))[0];
        Assert.False(double.IsNegative(firstKey.AsNumber()));
    }

    [Fact]
    public void Map_NumberKeys_SameValueZeroAndInsertionOrder()
    {
        using var test = new CollectionsTestEngine();
        var map = test.New("Map");
        var set = test.New("Set");
        var expected = new List<double>();
        for (var i = 0; i < 2000; i++)
        {
            // Small and large integers, fractions and negative numbers, in an order that is not sorted
            var key = (i % 4) switch
            {
                0 => i,
                1 => 1e12 + (i * 7919d),
                2 => i / 8d,
                _ => -i,
            };
            Invoke(map, "set", key, i);
            Invoke(set, "add", key);
            expected.Add(key);
        }

        // -0 and +0 are the same key, stored as +0; all the NaN values are the same key
        Invoke(map, "set", -0d, "zero");
        Invoke(set, "add", -0d);
        Assert.False(double.IsNegative(CollectionsTestEngine.Iterate(Invoke(map, "keys"))[0].AsNumber()));
        Invoke(map, "set", BitConverter.Int64BitsToDouble(unchecked((long)0xFFF8000000000001)), "nan");
        Invoke(set, "add", double.NaN);
        Invoke(set, "add", BitConverter.Int64BitsToDouble(0x7FF0000000000001));
        expected.Add(double.NaN);
        Assert.Equal(2001, CollectionsTestEngine.Get(map, "size").AsNumber());
        Assert.Equal(2001, CollectionsTestEngine.Get(set, "size").AsNumber());
        Assert.Equal("zero", Invoke(map, "get", -0d).AsString());
        Assert.Equal("zero", Invoke(map, "get", 0).AsString());
        Assert.Equal("nan", Invoke(map, "get", double.NaN).AsString());
        Assert.Equal("nan", Invoke(map, "get", BitConverter.Int64BitsToDouble(0x7FF0000000000001)).AsString());
        Assert.True(Invoke(set, "has", -0d).AsBoolean());
        Assert.True(Invoke(set, "has", BitConverter.Int64BitsToDouble(unchecked((long)0xFFF8000000000001))).AsBoolean());
        Assert.False(Invoke(set, "has", 2000).AsBoolean());
        Assert.False(Invoke(set, "has", 1 / 16d).AsBoolean());

        // Keep one key in five: the table of 2048 slots compacts when fewer than 512 entries remain, and the other keys keep
        // their order, also for an iterator that started before
        var iterator = Invoke(map, "keys");
        Assert.Equal("0", NextValue(iterator));
        for (var i = 0; i < expected.Count; i++)
        {
            if (i % 5 != 1)
            {
                Assert.True(Invoke(map, "delete", expected[i]).AsBoolean());
                Assert.True(Invoke(set, "delete", expected[i]).AsBoolean());
            }
        }

        expected = expected.Where((_, i) => i % 5 == 1).ToList();
        Assert.Equal(400, CollectionsTestEngine.Get(map, "size").AsNumber());

        // The keys appended after the compaction follow the others
        foreach (var key in new[] { 5000d, -0.5, double.NaN })
        {
            Invoke(map, "set", key, "new");
            Invoke(set, "add", key);
            expected.Add(key);
        }

        var mapKeys = CollectionsTestEngine.Iterate(Invoke(map, "keys")).ConvertAll(v => v.AsNumber());
        var setKeys = CollectionsTestEngine.Iterate(Invoke(set, "keys")).ConvertAll(v => v.AsNumber());
        Assert.Equal(expected, mapKeys);
        Assert.Equal(expected, setKeys);
        Assert.Equal(expected, CollectionsTestEngine.Iterate(iterator).ConvertAll(v => v.AsNumber()));
        foreach (var key in expected)
        {
            Assert.True(Invoke(map, "has", key).AsBoolean());
        }
    }

    [Fact]
    public void Map_SetGetDeleteClear()
    {
        using var test = new CollectionsTestEngine();
        var map = test.New("Map");
        var key = test.Object();
        Assert.Same(map.AsObject(), Invoke(map, "set", key, 1).AsObject());
        Invoke(map, "set", key, 2);
        Assert.Equal(2, Invoke(map, "get", key).AsNumber());
        Assert.True(Invoke(map, "get", test.Object()).IsUndefined);
        Assert.True(Invoke(map, "delete", key).AsBoolean());
        Assert.False(Invoke(map, "delete", key).AsBoolean());
        Assert.Equal(0, CollectionsTestEngine.Get(map, "size").AsNumber());

        for (var i = 0; i < 100; i++)
        {
            Invoke(map, "set", i, i);
        }

        Assert.Equal(100, CollectionsTestEngine.Get(map, "size").AsNumber());
        Assert.True(Invoke(map, "clear").IsUndefined);
        Assert.Equal(0, CollectionsTestEngine.Get(map, "size").AsNumber());
        Assert.False(Invoke(map, "has", 5).AsBoolean());
    }

    [Fact]
    public void Map_IncompatibleReceiver_Throws()
    {
        using var test = new CollectionsTestEngine();
        var get = CollectionsTestEngine.Get(test.Realm.Intrinsics.MapPrototype, "get").AsObject();
        test.AssertThrows(ErrorType.TypeError, () => get.Call(test.New("Set"), [1]));
        test.AssertThrows(ErrorType.TypeError, () => get.Call(test.New("WeakMap"), [1]));
        test.AssertThrows(ErrorType.TypeError, () => get.Call(test.Realm.Intrinsics.MapPrototype, [1]));
        test.AssertThrows(ErrorType.TypeError, () => CollectionsTestEngine.Get(test.Realm.Intrinsics.MapPrototype, "size"));
    }

    [Fact]
    public void Map_ConstructorFromIterable()
    {
        using var test = new CollectionsTestEngine();
        var map = test.New("Map", test.Iterable(test.Array(1, "a"), test.Array(2, "b"), test.Array(1, "c")));
        Assert.Equal(["1", "2"], Keys(map));
        Assert.Equal("c", Invoke(map, "get", 1).AsString());
        Assert.Empty(test.Log);
    }

    [Fact]
    public void Map_ConstructorNonObjectEntry_ClosesIterator()
    {
        using var test = new CollectionsTestEngine();
        test.AssertThrows(ErrorType.TypeError, () => test.New("Map", test.Iterable(test.Array(1, 2), 3)));
        Assert.Equal(["return"], test.Log);
    }

    [Fact]
    public void Map_ConstructorUsesSetMethod()
    {
        using var test = new CollectionsTestEngine();
        var prototype = test.Realm.Intrinsics.MapPrototype;
        var originalSet = CollectionsTestEngine.Get(prototype, "set");
        prototype.Set(new PropertyKey("set"), test.Function((thisValue, arguments) =>
        {
            test.Log.Add("set:" + arguments[0] + "=" + arguments[1]);
            return originalSet.AsObject().Call(thisValue, arguments);
        }), throwOnFailure: true);

        var map = test.New("Map", test.Iterable(test.Array(1, 2)));
        Assert.Equal(["set:1=2"], test.Log);
        Assert.Equal(2, Invoke(map, "get", 1).AsNumber());

        prototype.Set(new PropertyKey("set"), 1, throwOnFailure: true);
        test.AssertThrows(ErrorType.TypeError, () => test.New("Map", test.Iterable()));
        Assert.Equal(0, CollectionsTestEngine.Get(test.New("Map"), "size").AsNumber());
    }

    [Fact]
    public void Map_IteratorFollowsMutations()
    {
        using var test = new CollectionsTestEngine();
        var map = NewMap(test, 1, 2, 3, 4);
        var iterator = Invoke(map, "keys");
        Assert.Equal("1", NextValue(iterator));

        Invoke(map, "delete", 2);
        Invoke(map, "set", 5, 0);
        Assert.Equal("3", NextValue(iterator));

        // Deleted then re-added: visited again at the end
        Invoke(map, "delete", 1);
        Invoke(map, "set", 1, 0);
        Assert.Equal("4", NextValue(iterator));
        Assert.Equal("5", NextValue(iterator));
        Assert.Equal("1", NextValue(iterator));
        Assert.Equal("<done>", NextValue(iterator));

        // A completed iterator stays completed
        Invoke(map, "set", 6, 0);
        Assert.Equal("<done>", NextValue(iterator));
    }

    [Fact]
    public void Map_IteratorAfterClear()
    {
        using var test = new CollectionsTestEngine();
        var map = NewMap(test, 1, 2, 3);
        var iterator = Invoke(map, "values");
        Assert.Equal("10", NextValue(iterator));
        Invoke(map, "clear");
        Invoke(map, "set", 4, 40);
        Assert.Equal("40", NextValue(iterator));
        Assert.Equal("<done>", NextValue(iterator));
    }

    [Fact]
    public void Map_IteratorSurvivesCompaction()
    {
        using var test = new CollectionsTestEngine();
        var map = test.New("Map");
        for (var i = 0; i < 100; i++)
        {
            Invoke(map, "set", i, i);
        }

        var iterator = Invoke(map, "keys");
        var iterator2 = Invoke(map, "keys");
        for (var i = 0; i < 10; i++)
        {
            Assert.Equal(i.ToString(System.Globalization.CultureInfo.InvariantCulture), NextValue(iterator));
        }

        // Delete most entries (the table shrinks), then append new ones (the table compacts or grows)
        for (var i = 5; i < 95; i++)
        {
            Invoke(map, "delete", i);
        }

        for (var i = 100; i < 200; i++)
        {
            Invoke(map, "set", i, i);
        }

        for (var i = 100; i < 190; i++)
        {
            Invoke(map, "delete", i);
        }

        var remaining = new List<string>();
        string value;
        while ((value = NextValue(iterator)) != "<done>")
        {
            remaining.Add(value);
        }

        Assert.Equal(["95", "96", "97", "98", "99", "190", "191", "192", "193", "194", "195", "196", "197", "198", "199"], remaining);
        Assert.Equal(["0", "1", "2", "3", "4", "95", "96", "97", "98", "99", "190", "191", "192", "193", "194", "195", "196", "197", "198", "199"], CollectionsTestEngine.Iterate(iterator2).ConvertAll(v => v.ToString()));
    }

    [Fact]
    public void Map_IteratorsFollowCompactionsAndClears()
    {
        // The iterators start at different positions and move at different times: each one crosses several compactions at
        // once, with gaps before, at and after its position, and a clear
        using var test = new CollectionsTestEngine();
        var map = test.New("Map");
        for (var i = 0; i < 40; i++)
        {
            Invoke(map, "set", i, i);
        }

        var atStart = Invoke(map, "keys");
        var inMiddle = Invoke(map, "keys");
        for (var i = 0; i < 20; i++)
        {
            NextValue(inMiddle);
        }

        var atEnd = Invoke(map, "keys");
        for (var i = 0; i < 40; i++)
        {
            NextValue(atEnd);
        }

        // Keep 3, 20 and 37; the shrinks remove the last slots too
        for (var i = 39; i >= 0; i--)
        {
            if (i is not (3 or 20 or 37))
            {
                Invoke(map, "delete", i);
            }
        }

        for (var i = 100; i < 160; i++)
        {
            Invoke(map, "set", i, i);
            if (i != 130)
            {
                Invoke(map, "delete", i);
            }
        }

        var afterCompactions = Invoke(map, "keys");
        Assert.Equal("3", NextValue(afterCompactions));
        Assert.Equal("3", NextValue(atStart));
        Assert.Equal("20", NextValue(inMiddle));
        Assert.Equal("130", NextValue(atEnd));
        Assert.Equal(["20", "37", "130"], CollectionsTestEngine.Iterate(atStart).ConvertAll(v => v.ToString()));
        Invoke(map, "clear");
        Invoke(map, "set", 3, 3);
        Assert.Equal("3", NextValue(inMiddle));
        Assert.Equal("<done>", NextValue(inMiddle));
        Assert.Equal("3", NextValue(atEnd));
        Assert.Equal("3", NextValue(afterCompactions));
    }

    [Fact]
    public void Map_LiveIteratorDoesNotKeepTheCompactedStorages()
    {
        var table = new OrderedHashTable(hasValues: true);
        table.Set(0, 0);
        var cursor = table.GetCursor();
        Assert.True(cursor.MoveNext(out _, out _));
        var storages = ReplaceStorages(table);
        GC.Collect();

        // The cursor keeps the storage it was created on, and the table the current one
        Assert.HasCountGreaterThan(100, storages);
        Assert.True(CountAlive(storages) <= 2, $"{CountAlive(storages)} of {storages.Count} storages are alive");
        table.Set(-1, 1);
        Assert.True(cursor.MoveNext(out var key, out _));
        Assert.Equal(-1, key.AsNumber());
        Assert.False(cursor.MoveNext(out _, out _));

        [MethodImpl(MethodImplOptions.NoInlining)]
        static List<WeakReference> ReplaceStorages(OrderedHashTable table)
        {
            var result = new List<WeakReference>();
            for (var i = 1; i < 2000; i++)
            {
                table.Set(i, i);
                table.Remove(i);
                if (result.Count == 0 || !ReferenceEquals(result[^1].Target, table.CurrentStorage))
                {
                    result.Add(new WeakReference(table.CurrentStorage));
                }
            }

            return result;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        static int CountAlive(List<WeakReference> storages) => storages.Count(storage => storage.IsAlive);
    }

    [Theory]
    [InlineData("while (m.size > 1) m.delete(m.keys().next().value);")] // A queue
    [InlineData("while (m.size > 1) { const it = m.keys(); it.next(); m.delete(it.next().value); }")] // The first entry stays
    [InlineData("for (let i = 0; i < n; i++) { m.delete(0); m.set(0, i); } while (m.size > 1) m.delete(0) || m.clear() || m.set(0, 0);")] // The same key again and again
    public void Map_RemovedEntriesAreNotVisitedAgain(string code)
    {
        // Quadratic, it takes minutes: the removed entries were visited by each new iterator, or by each lookup of their key
        using var engine = new JsEngine(new JsEngineOptions { Timeout = TimeSpan.FromMinutes(1) });
        var realm = engine.CreateRealm();
        Assert.Equal(1, realm.Execute($"const n = 1_000_000, m = new Map(); for (let i = 0; i < n; i++) m.set(i, i); {code} m.size").AsNumber());
    }

    /// <summary>The keys go to different buckets with any secrets, including the keys chosen to go to the same bucket of the hash functions without secret.</summary>
    [Fact]
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    public void KeyHash_DistributesTheKeys()
    {
        const int Count = 4096;
        var patterns = new (string Name, Func<int, ulong> GetKey)[]
        {
            ("integers", i => BitConverter.DoubleToUInt64Bits(i)),
            ("negative integers", i => BitConverter.DoubleToUInt64Bits(-i - 1)),
            ("large integers", i => BitConverter.DoubleToUInt64Bits(1e12 + (i * 7919d))),
            ("fractions", i => BitConverter.DoubleToUInt64Bits(i / 8d)),
            ("decimals", i => BitConverter.DoubleToUInt64Bits(i / 100d)),
            ("large multiples", i => BitConverter.DoubleToUInt64Bits(i * 65536d)),
            ("same double.GetHashCode", i => ((ulong)(0x40000000u + (uint)i) << 32) | (0x40000000u + (uint)i)),
            ("high bits of the mantissa", i => 0x4000000000000000 + ((ulong)i << 40)),
            ("indices", i => (ulong)i),
            ("distant indices", i => (ulong)i * 1000),
            ("high bits of the indices", i => (ulong)i << 20),
        };

        var random = new Random(42);
        foreach (var (name, getKey) in patterns)
        {
            for (var i = 0; i < 50; i++)
            {
                var buckets = new int[Count * 2];
                var seed = (ulong)random.NextInt64(long.MinValue, long.MaxValue);
                var multiplier = (ulong)random.NextInt64(long.MinValue, long.MaxValue) | 1;
                for (var key = 0; key < Count; key++)
                {
                    buckets[KeyHash.Mix(getKey(key), seed, multiplier) & (buckets.Length - 1)]++;
                }

                // The entries that the lookup of a key visits, on average: 1.25 with a random function
                var visited = buckets.Sum(count => count * (count + 1L) / 2) / (double)Count;
                Assert.True(visited < 4, $"{name}: a lookup visits {visited} entries (seed {seed}, multiplier {multiplier})");
            }
        }
    }

    [Fact]
    public void KeyHash_KeysThatCollideWithoutASeed()
    {
        // The keys of the same bucket of each hash table when its hash function has no secret. Quadratic, a case takes minutes
        using var engine = new JsEngine(new JsEngineOptions { Timeout = TimeSpan.FromMinutes(1) });
        var realm = engine.CreateRealm();
        var numbers = realm.Execute("""
            const n = 400_000;
            const float = new Float64Array(1), words = new Uint32Array(float.buffer);
            const numbers = Array.from({ length: n }, (_, i) => { words[0] = words[1] = 0x40000000 + i; return float[0]; });
            const map = new Map(numbers.map(x => [x, x]));
            const set = new Set(numbers);
            map.size + set.size + Map.groupBy(numbers, x => x).size;
            """);
        Assert.Equal(3 * 400_000, numbers.AsNumber());

        var bigInts = realm.Execute("""
            const bigInts = new Set();
            for (let i = 0; i < 32768; i++) bigInts.add(BigInt(i << 16 ^ i));
            bigInts.size;
            """);
        Assert.Equal(32768, bigInts.AsNumber());

        var indices = realm.Execute("""
            // The inverse of the function that spread the indices in the table of the properties
            const multiplier = 0x45D9F3B;
            let inverse = 1;
            for (let i = 0; i < 6; i++) inverse = Math.imul(inverse, 2 - Math.imul(multiplier, inverse));
            const sparse = {};
            for (let i = 1; i < 65536; i++) { const hash = Math.imul(i << 16, inverse); sparse[(hash ^ hash >>> 16) >>> 0] = i; }
            Object.keys(sparse).length;
            """);
        Assert.Equal(65535, indices.AsNumber());

        var constants = realm.Execute("numbers.length = 100_000; const f = (0, eval)('() => [' + numbers.join() + ']'); f().every((x, i) => x === numbers[i]);");
        Assert.True(constants.AsBoolean());
    }

    [Fact]
    public void Map_IteratorEntries()
    {
        using var test = new CollectionsTestEngine();
        var map = NewMap(test, 1);
        var entry = CollectionsTestEngine.Get(Next(Invoke(map, "entries")), "value");
        Assert.Equal([1d, 10d], CollectionsTestEngine.ToList(entry).Select(v => v.AsNumber()));

        var next = CollectionsTestEngine.Get(test.Realm.Intrinsics.MapIteratorPrototype, "next").AsObject();
        test.AssertThrows(ErrorType.TypeError, () => next.Call(Invoke(NewSet(test), "values"), []));
        test.AssertThrows(ErrorType.TypeError, () => next.Call(test.Object(), []));
    }

    [Fact]
    public void Map_ForEachFollowsMutations()
    {
        using var test = new CollectionsTestEngine();
        var map = NewMap(test, 1, 2, 3);
        var visited = new List<string>();
        JsValue thisArg = test.Object();
        Invoke(map, "forEach", test.Function((thisValue, arguments) =>
        {
            Assert.Same(thisArg.AsObject(), thisValue.AsObject());
            Assert.Same(map.AsObject(), arguments[2].AsObject());
            visited.Add(arguments[1] + "=" + arguments[0]);
            if (arguments[1].AsNumber() == 1)
            {
                Invoke(map, "delete", 2);
                Invoke(map, "set", 4, 40);
            }

            return default;
        }), thisArg);

        Assert.Equal(["1=10", "3=30", "4=40"], visited);
        test.AssertThrows(ErrorType.TypeError, () => Invoke(map, "forEach", 1));
    }

    [Fact]
    public void Map_GroupBy()
    {
        using var test = new CollectionsTestEngine();
        var map = Invoke(test.Global("Map"), "groupBy", test.Iterable(1, 2, 3, 4, 5, -0d), test.Function((_, arguments) =>
        {
            test.Log.Add("index:" + arguments[1]);
            var value = arguments[0].AsNumber();
            return value == 0 ? -0d : value % 2;
        }));

        Assert.Same(test.Realm.Intrinsics.MapPrototype, map.AsObject().PrototypeSlot);
        Assert.Equal(["1", "0"], Keys(map));
        Assert.Equal([1d, 3d, 5d], CollectionsTestEngine.ToList(Invoke(map, "get", 1)).Select(v => v.AsNumber()));
        Assert.Equal([2d, 4d, 0d], CollectionsTestEngine.ToList(Invoke(map, "get", 0)).Select(v => v.AsNumber()));
        Assert.Equal(["index:0", "index:1", "index:2", "index:3", "index:4", "index:5"], test.Log);

        test.AssertThrows(ErrorType.TypeError, () => Invoke(test.Global("Map"), "groupBy", JsValue.Null, test.Function((_, _) => default)));
        test.AssertThrows(ErrorType.TypeError, () => Invoke(test.Global("Map"), "groupBy", test.Iterable(), 1));
    }

    [Fact]
    public void Map_GroupBy_CallbackThrows_ClosesIterator()
    {
        using var test = new CollectionsTestEngine();
        Assert.Throws<JsException>(() => Invoke(test.Global("Map"), "groupBy", test.Iterable(1, 2), test.Function((_, _) => throw new JsException(new JsValue(1)))));
        Assert.Equal(["return"], test.Log);
    }

    [Fact]
    public void Map_GetOrInsert()
    {
        using var test = new CollectionsTestEngine();
        var map = test.New("Map");
        Assert.Equal(1, Invoke(map, "getOrInsert", -0d, 1).AsNumber());
        Assert.Equal(1, Invoke(map, "getOrInsert", 0, 2).AsNumber());
        Assert.Equal(1, Invoke(map, "get", 0).AsNumber());
        Assert.False(double.IsNegative(CollectionsTestEngine.Iterate(Invoke(map, "keys"))[0].AsNumber()));
    }

    [Fact]
    public void Map_GetOrInsertComputed()
    {
        using var test = new CollectionsTestEngine();
        var map = test.New("Map");
        JsValue receivedKey = default;
        Assert.Equal(5, Invoke(map, "getOrInsertComputed", -0d, test.Function((_, arguments) =>
        {
            receivedKey = arguments[0];
            return 5;
        })).AsNumber());
        Assert.False(double.IsNegative(receivedKey.AsNumber()));

        // Not called when the key is present
        Assert.Equal(5, Invoke(map, "getOrInsertComputed", 0, test.Function((_, _) => throw new InvalidOperationException())).AsNumber());

        // The value overwrites what the callback stored
        Assert.Equal(2, Invoke(map, "getOrInsertComputed", "k", test.Function((_, _) =>
        {
            Invoke(map, "set", "k", 1);
            Invoke(map, "set", "other", 1);
            return 2;
        })).AsNumber());
        Assert.Equal(2, Invoke(map, "get", "k").AsNumber());
        Assert.Equal(["0", "k", "other"], Keys(map));

        // The callback is checked before the key is looked up
        test.AssertThrows(ErrorType.TypeError, () => Invoke(map, "getOrInsertComputed", 0, 1));
    }

    [Fact]
    public void Set_Properties()
    {
        using var test = new CollectionsTestEngine();
        var prototype = test.Realm.Intrinsics.SetPrototype;
        var values = CollectionsTestEngine.Get(prototype, "values").AsObject();
        Assert.Same(values, CollectionsTestEngine.Get(prototype, "keys").AsObject());
        Assert.Same(values, CollectionsTestEngine.Get(prototype, WellKnownSymbols.Iterator).AsObject());
        Assert.Equal("values", CollectionsTestEngine.Get(values, "name").AsString());
        Assert.Equal("Set Iterator", CollectionsTestEngine.Get(test.Realm.Intrinsics.SetIteratorPrototype, WellKnownSymbols.ToStringTag).AsString());
        foreach (var name in new[] { "union", "intersection", "difference", "symmetricDifference", "isSubsetOf", "isSupersetOf", "isDisjointFrom" })
        {
            Assert.Equal(1, CollectionsTestEngine.Get(CollectionsTestEngine.Get(prototype, name), "length").AsNumber());
        }
    }

    [Fact]
    public void Set_AddHasDelete()
    {
        using var test = new CollectionsTestEngine();
        var set = NewSet(test, 1, 2, 2, -0d, double.NaN, double.NaN);
        Assert.Equal(4, CollectionsTestEngine.Get(set, "size").AsNumber());
        Assert.True(Invoke(set, "has", 0).AsBoolean());
        Assert.True(Invoke(set, "has", double.NaN).AsBoolean());
        Assert.Same(set.AsObject(), Invoke(set, "add", 3).AsObject());
        Assert.True(Invoke(set, "delete", 1).AsBoolean());
        Assert.Equal(["2", "0", "NaN", "3"], Keys(set));

        var entry = CollectionsTestEngine.Get(Next(Invoke(set, "entries")), "value");
        Assert.Equal([2d, 2d], CollectionsTestEngine.ToList(entry).Select(v => v.AsNumber()));
    }

    [Fact]
    public void Set_ForEachVisitsAddedValues()
    {
        using var test = new CollectionsTestEngine();
        var set = NewSet(test, 1, 2);
        var visited = new List<string>();
        Invoke(set, "forEach", test.Function((_, arguments) =>
        {
            visited.Add(arguments[0] + "," + arguments[1]);
            if (arguments[0].AsNumber() < 3)
            {
                Invoke(set, "add", arguments[0].AsNumber() + 2);
            }

            return default;
        }));

        Assert.Equal(["1,1", "2,2", "3,3", "4,4"], visited);
    }

    [Fact]
    public void Set_Union()
    {
        using var test = new CollectionsTestEngine();
        var set = NewSet(test, 1, 2);
        var result = Invoke(set, "union", SetLike(test, 2, 2, -0d, 3));
        Assert.Equal(["1", "2", "0", "3"], Keys(result));
        Assert.False(double.IsNegative(CollectionsTestEngine.Iterate(Invoke(result, "values"))[2].AsNumber()));
        Assert.Equal(["keys"], test.Log);
        Assert.Same(test.Realm.Intrinsics.SetPrototype, result.AsObject().PrototypeSlot);
        Assert.Equal(["1", "2"], Keys(set));
    }

    [Fact]
    public void Set_Intersection_UsesHasWhenThisIsSmaller()
    {
        using var test = new CollectionsTestEngine();
        var set = NewSet(test, 1, 2, 3);
        Assert.Equal(["1", "3"], Keys(Invoke(set, "intersection", SetLike(test, 5, 3, 1))));
        Assert.Equal(["has:1", "has:2", "has:3"], test.Log);

        test.Log.Clear();
        Assert.Equal(["3", "1"], Keys(Invoke(set, "intersection", SetLike(test, 2, 3, 1))));
        Assert.Equal(["keys"], test.Log);
    }

    [Fact]
    public void Set_Intersection_VisitsElementsAddedByHas()
    {
        using var test = new CollectionsTestEngine();
        var set = NewSet(test, 1);
        var other = test.Object(
            ("size", 10),
            ("has", test.Function((_, arguments) =>
            {
                if (arguments[0].AsNumber() < 3)
                {
                    Invoke(set, "add", arguments[0].AsNumber() + 1);
                }

                return true;
            })),
            ("keys", test.Function((_, _) => throw new InvalidOperationException())));
        Assert.Equal(["1", "2", "3"], Keys(Invoke(set, "intersection", other)));
    }

    [Fact]
    public void Set_Difference()
    {
        using var test = new CollectionsTestEngine();
        var set = NewSet(test, 1, 2, 3);
        Assert.Equal(["1", "3"], Keys(Invoke(set, "difference", SetLike(test, 10, 2, 4))));
        Assert.Equal(["has:1", "has:2", "has:3"], test.Log);

        test.Log.Clear();
        Assert.Equal(["1", "3"], Keys(Invoke(set, "difference", SetLike(test, 1, 2))));
        Assert.Equal(["keys"], test.Log);
    }

    [Fact]
    public void Set_SymmetricDifference()
    {
        using var test = new CollectionsTestEngine();
        var set = NewSet(test, 1, 2, 3);
        Assert.Equal(["1", "3", "4"], Keys(Invoke(set, "symmetricDifference", SetLike(test, 3, 2, 4, 4, 2))));
    }

    [Fact]
    public void Set_IsSubsetOf()
    {
        using var test = new CollectionsTestEngine();
        var set = NewSet(test, 1, 2);
        Assert.True(Invoke(set, "isSubsetOf", SetLike(test, 3, 1, 2, 3)).AsBoolean());
        Assert.False(Invoke(set, "isSubsetOf", SetLike(test, 3, 1, 3, 4)).AsBoolean());

        // Larger than the other: false without calling has
        test.Log.Clear();
        Assert.False(Invoke(set, "isSubsetOf", SetLike(test, 1, 1, 2)).AsBoolean());
        Assert.Empty(test.Log);
    }

    [Fact]
    public void Set_IsSupersetOf_ClosesIteratorOnEarlyExit()
    {
        using var test = new CollectionsTestEngine();
        var set = NewSet(test, 1, 2, 3);
        Assert.True(Invoke(set, "isSupersetOf", SetLike(test, 2, 1, 3)).AsBoolean());
        Assert.Equal(["keys"], test.Log);

        test.Log.Clear();
        Assert.False(Invoke(set, "isSupersetOf", SetLike(test, 2, 4, 1)).AsBoolean());
        Assert.Equal(["keys", "return"], test.Log);
    }

    [Fact]
    public void Set_IsDisjointFrom()
    {
        using var test = new CollectionsTestEngine();
        var set = NewSet(test, 1, 2);
        Assert.True(Invoke(set, "isDisjointFrom", SetLike(test, 5, 3, 4)).AsBoolean());
        Assert.Equal(["has:1", "has:2"], test.Log);

        test.Log.Clear();
        Assert.False(Invoke(set, "isDisjointFrom", SetLike(test, 1, 2)).AsBoolean());
        Assert.Equal(["keys", "return"], test.Log);
    }

    [Fact]
    public void Set_GetSetRecord_Validation()
    {
        using var test = new CollectionsTestEngine();
        var set = NewSet(test, 1);
        var has = test.Function((_, _) => true);
        var keys = test.Function((_, _) => default);
        test.AssertThrows(ErrorType.TypeError, () => Invoke(set, "union", 1));
        test.AssertThrows(ErrorType.TypeError, () => Invoke(set, "union", test.Object(("has", has), ("keys", keys))));
        test.AssertThrows(ErrorType.RangeError, () => Invoke(set, "union", test.Object(("size", -1), ("has", has), ("keys", keys))));
        test.AssertThrows(ErrorType.TypeError, () => Invoke(set, "union", test.Object(("size", 1), ("has", 1), ("keys", keys))));
        test.AssertThrows(ErrorType.TypeError, () => Invoke(set, "union", test.Object(("size", 1), ("has", has), ("keys", 1))));

        // keys() must return an object
        test.AssertThrows(ErrorType.TypeError, () => Invoke(set, "union", test.Object(("size", 1), ("has", has), ("keys", keys))));

        // An infinite size is valid
        Assert.True(Invoke(set, "isSubsetOf", test.Object(("size", double.PositiveInfinity), ("has", has), ("keys", keys))).AsBoolean());

        // A Set is a valid set-like object
        Assert.True(Invoke(set, "isSubsetOf", NewSet(test, 1, 2)).AsBoolean());
    }

    // Hashing a long string for each lookup made these scripts take minutes, and they could not be stopped (#7087)
    [Theory]
    [InlineData("var map = new Map([[s, 1]]), sum = 0; for (var i = 0; i < 100000; i++) sum += map.get(s); sum", 100_000)]
    [InlineData("new Set(new Array(200000).fill(s)).size", 1)]
    [InlineData("var set = new Set([s]), count = 0; for (var i = 0; i < 100000; i++) if (set.has(s)) count++; count", 100_000)]
    public void LongString_IsHashedOnce(string code, double expected)
    {
        using var engine = new JsEngine();
        var realm = engine.CreateRealm();
        realm.Execute("var s = 'abcde'.repeat(1000000)");
        var start = engine.WorkCounter;
        Assert.Equal(expected, realm.Execute(code).AsNumber());
        var work = engine.WorkCounter - start;
        Assert.True(work is >= 5_000_000 and < 10_000_000, $"Work: {work}");
    }

    [Fact]
    public void LongStrings_ComparisonsCountWork()
    {
        using var engine = new JsEngine();
        var realm = engine.CreateRealm();
        realm.Execute("var strings = Array.from({ length: 4 }, () => 'abcde'.repeat(100000)), other = 'x' + 'abcde'.repeat(99999) + 'abcd'");
        var start = engine.WorkCounter;
        Assert.Equal(1, realm.Execute("new Set(strings).size").AsNumber());

        // 4 hashes and 3 comparisons
        var work = engine.WorkCounter - start;
        Assert.True(work >= 7 * 500_000, $"Work: {work}");
        Assert.True(realm.Execute("strings[0] === strings[1] && strings[0] !== other && new Set([...strings, other]).size === 2 && strings[0] !== other").AsBoolean());
    }
}
