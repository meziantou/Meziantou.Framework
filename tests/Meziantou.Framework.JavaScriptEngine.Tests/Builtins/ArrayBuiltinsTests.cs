namespace Meziantou.Framework.JavaScriptEngine.Tests.Builtins;

public sealed class ArrayBuiltinsTests
{
    private static JsValue CallArray(BuiltinsTestContext context, string method, JsValue thisValue, params JsValue[] arguments) => context.CallPrototype("Array", method, thisValue, arguments);

    /// <summary>An array with holes: the null values of the list are holes.</summary>
    private static JsArray SparseArray(BuiltinsTestContext context, params JsValue?[] values)
    {
        var array = context.Array();
        for (var i = 0; i < values.Length; i++)
        {
            if (values[i] is { } value)
            {
                array.CreateDataPropertyOrThrow(new PropertyKey((uint)i), value);
            }
        }

        array.Set(new PropertyKey("length"), values.Length, throwOnFailure: true);
        return array;
    }

    /// <summary>An ordinary object with a length and the elements: the generic paths.</summary>
    private static JsObject ArrayLike(BuiltinsTestContext context, params JsValue[] values)
    {
        var obj = context.Object();
        for (var i = 0; i < values.Length; i++)
        {
            obj.CreateDataPropertyOrThrow(new PropertyKey((uint)i), values[i]);
        }

        obj.CreateDataPropertyOrThrow("length", values.Length);
        return obj;
    }

    [Fact]
    public void Constructor()
    {
        using var context = new BuiltinsTestContext();
        var array = context.Global("Array");
        Assert.Equal(5u, ((JsArray)array.Call(JsValue.Undefined, [5]).AsObject()).Length);
        Assert.Equal("a", BuiltinsTestContext.Format(array.Call(JsValue.Undefined, ["a"])));
        Assert.Equal("1,2", BuiltinsTestContext.Format(JsOperations.Construct(array, [1, 2])));
        context.AssertThrows("RangeError", () => array.Call(JsValue.Undefined, [-1]));
        context.AssertThrows("RangeError", () => array.Call(JsValue.Undefined, [1.5]));
        context.AssertThrows("RangeError", () => array.Call(JsValue.Undefined, [4294967296]));
        Assert.Equal(4294967295u, ((JsArray)array.Call(JsValue.Undefined, [4294967295]).AsObject()).Length);
    }

    [Fact]
    public void FromAndOf()
    {
        using var context = new BuiltinsTestContext();
        Assert.Equal("a,b", BuiltinsTestContext.Format(context.CallStatic("Array", "from", "ab")));
        Assert.Equal("x,undefined", BuiltinsTestContext.Format(context.CallStatic("Array", "from", ArrayLike(context, "x", JsValue.Undefined))));
        var mapped = context.CallStatic("Array", "from", context.Array(1, 2), context.Function((_, a) => a[0].AsNumber() * 10 + a[1].AsNumber()));
        Assert.Equal("10,21", BuiltinsTestContext.Format(mapped));
        context.AssertThrows("TypeError", () => context.CallStatic("Array", "from", context.Array(), 1));

        Assert.Equal("1,2,3", BuiltinsTestContext.Format(context.CallStatic("Array", "of", 1, 2, 3)));

        // A non-constructor this value creates an array
        var from = context.Global("Array").Get(new PropertyKey("from")).AsObject();
        Assert.IsType<JsArray>(from.Call(context.Object(), [context.Array(1)]).AsObject());
        Assert.True(context.CallStatic("Array", "isArray", context.Array()).AsBoolean());
        Assert.False(context.CallStatic("Array", "isArray", ArrayLike(context)).AsBoolean());
    }

    [Fact]
    public void Sort_IsStable()
    {
        using var context = new BuiltinsTestContext();
        var values = new JsValue[100];
        for (var i = 0; i < values.Length; i++)
        {
            var item = context.Object();
            item.CreateDataPropertyOrThrow("key", i % 3);
            item.CreateDataPropertyOrThrow("index", i);
            values[i] = item;
        }

        var array = context.Array(values);
        CallArray(context, "sort", array, context.Function((_, a) => BuiltinsTestContext.Get(a[0], "key").AsNumber() - BuiltinsTestContext.Get(a[1], "key").AsNumber()));
        var sorted = BuiltinsTestContext.ToArray(array);
        for (var i = 1; i < sorted.Length; i++)
        {
            var previousKey = BuiltinsTestContext.Get(sorted[i - 1], "key").AsNumber();
            var key = BuiltinsTestContext.Get(sorted[i], "key").AsNumber();
            Assert.True(previousKey <= key);
            if (previousKey == key)
            {
                Assert.True(BuiltinsTestContext.Get(sorted[i - 1], "index").AsNumber() < BuiltinsTestContext.Get(sorted[i], "index").AsNumber());
            }
        }
    }

    [Fact]
    public void Sort_DefaultComparisonUndefinedAndHoles()
    {
        using var context = new BuiltinsTestContext();
        var array = SparseArray(context, 10, null, JsValue.Undefined, 9, 1, null, "b", "a", 100);
        CallArray(context, "sort", array);
        Assert.Equal("1,10,100,9,a,b,undefined,<hole>,<hole>", BuiltinsTestContext.Format(array));
        Assert.Equal(9u, array.Length);

        // The code units are compared, not the code points
        var units = context.Array("\uFF61", "\U0001F600");
        CallArray(context, "sort", units);
        Assert.Equal("\U0001F600", units.Get(new PropertyKey(0)).AsString());
    }

    [Fact]
    public void Sort_Comparator()
    {
        using var context = new BuiltinsTestContext();
        var array = context.Array(3, 1, JsValue.Undefined, 2);
        var calls = 0;
        CallArray(context, "sort", array, context.Function((_, a) =>
        {
            calls++;
            Assert.False(a[0].IsUndefined);
            Assert.False(a[1].IsUndefined);
            return a[1].AsNumber() - a[0].AsNumber();
        }));
        Assert.Equal("3,2,1,undefined", BuiltinsTestContext.Format(array));
        Assert.True(calls > 0);

        // NaN is +0: the order is kept
        var nan = context.Array(3, 1, 2);
        CallArray(context, "sort", nan, context.Function((_, _) => double.NaN));
        Assert.Equal("3,1,2", BuiltinsTestContext.Format(nan));

        context.AssertThrows("TypeError", () => CallArray(context, "sort", context.Array(), 1));

        // An exception stops the sort and leaves the array unchanged
        var unchanged = context.Array(3, 1, 2);
        context.AssertThrows("SyntaxError", () => CallArray(context, "sort", unchanged, context.Function((_, _) => throw ThrowHelper.CreateException(ErrorType.SyntaxError, "boom"))));
        Assert.Equal("3,1,2", BuiltinsTestContext.Format(unchanged));
    }

    [Fact]
    public void ToSorted_ReadsThroughHoles()
    {
        using var context = new BuiltinsTestContext();
        var array = SparseArray(context, 3, null, 1);
        var sorted = CallArray(context, "toSorted", array);
        Assert.Equal("1,3,undefined", BuiltinsTestContext.Format(sorted));
        Assert.Equal("3,<hole>,1", BuiltinsTestContext.Format(array));
    }

    [Theory]
    [InlineData(new double[] { 1, 2 }, "1,a,b,4,5", "2,3")]
    [InlineData(new double[] { 1, 0 }, "1,a,b,2,3,4,5", "")]
    [InlineData(new double[] { -2, 1 }, "1,2,3,a,b,5", "4")]
    [InlineData(new double[] { 1, 10 }, "1,a,b", "2,3,4,5")]
    [InlineData(new double[] { 10, 1 }, "1,2,3,4,5,a,b", "")]
    [InlineData(new double[] { double.NegativeInfinity, double.PositiveInfinity }, "a,b", "1,2,3,4,5")]
    public void Splice(double[] arguments, string expected, string expectedDeleted)
    {
        using var context = new BuiltinsTestContext();
        JsValue[] args = [.. arguments.Select(a => (JsValue)a), "a", "b"];

        var array = context.Array(1, 2, 3, 4, 5);
        var deleted = CallArray(context, "splice", array, args);
        Assert.Equal(expected, BuiltinsTestContext.Format(array));
        Assert.Equal(expectedDeleted, BuiltinsTestContext.Format(deleted));

        // The generic path gives the same result
        var arrayLike = ArrayLike(context, 1, 2, 3, 4, 5);
        var deletedGeneric = CallArray(context, "splice", arrayLike, args);
        Assert.Equal(expected, BuiltinsTestContext.Format(arrayLike));
        Assert.Equal(expectedDeleted, BuiltinsTestContext.Format(deletedGeneric));

        var toSpliced = CallArray(context, "toSpliced", context.Array(1, 2, 3, 4, 5), args);
        Assert.Equal(expected, BuiltinsTestContext.Format(toSpliced));
    }

    [Fact]
    public void Splice_ArgumentCounts()
    {
        using var context = new BuiltinsTestContext();
        var array = context.Array(1, 2, 3);
        Assert.Equal("", BuiltinsTestContext.Format(CallArray(context, "splice", array)));
        Assert.Equal("1,2,3", BuiltinsTestContext.Format(array));
        Assert.Equal("2,3", BuiltinsTestContext.Format(CallArray(context, "splice", array, 1)));
        Assert.Equal("1", BuiltinsTestContext.Format(array));

        var sparse = SparseArray(context, 1, null, 3, null);
        CallArray(context, "splice", sparse, 0, 1);
        Assert.Equal("<hole>,3,<hole>", BuiltinsTestContext.Format(sparse));
    }

    [Theory]
    [InlineData(0, 3, null, "4,5,3,4,5")]
    [InlineData(1, 3, null, "1,4,5,4,5")]
    [InlineData(1, 2, null, "1,3,4,5,5")]
    [InlineData(2, 0, null, "1,2,1,2,3")]
    [InlineData(0, -2, null, "4,5,3,4,5")]
    [InlineData(-2, -3, -1.0, "1,2,3,3,4")]
    [InlineData(0, 1, 1.0, "1,2,3,4,5")]
    public void CopyWithin(double target, double start, double? end, string expected)
    {
        using var context = new BuiltinsTestContext();
        JsValue[] args = end is null ? [target, start] : [target, start, end.Value];
        Assert.Equal(expected, BuiltinsTestContext.Format(CallArray(context, "copyWithin", context.Array(1, 2, 3, 4, 5), args)));
        Assert.Equal(expected, BuiltinsTestContext.Format(CallArray(context, "copyWithin", ArrayLike(context, 1, 2, 3, 4, 5), args)));
    }

    [Fact]
    public void CopyWithin_Holes()
    {
        using var context = new BuiltinsTestContext();
        var array = SparseArray(context, 1, null, 3);
        CallArray(context, "copyWithin", array, 0, 1);
        Assert.Equal("<hole>,3,3", BuiltinsTestContext.Format(array));
    }

    [Fact]
    public void PushPopShiftUnshift()
    {
        using var context = new BuiltinsTestContext();
        foreach (JsObject target in (JsObject[])[context.Array(1, 2), ArrayLike(context, 1, 2)])
        {
            Assert.Equal(4, CallArray(context, "push", target, 3, 4).AsNumber());
            Assert.Equal(4, CallArray(context, "pop", target).AsNumber());
            Assert.Equal(1, CallArray(context, "shift", target).AsNumber());
            Assert.Equal(4, CallArray(context, "unshift", target, "a", "b").AsNumber());
            Assert.Equal("a,b,2,3", BuiltinsTestContext.Format(target));
            Assert.Equal(4, JsOperations.LengthOfArrayLike(target));
        }

        var empty = ArrayLike(context);
        Assert.True(CallArray(context, "pop", empty).IsUndefined);
        Assert.True(CallArray(context, "shift", empty).IsUndefined);

        var sparse = SparseArray(context, null, 2, null);
        Assert.True(CallArray(context, "shift", sparse).IsUndefined);
        Assert.Equal("2,<hole>", BuiltinsTestContext.Format(sparse));
        CallArray(context, "unshift", sparse, 1);
        Assert.Equal("1,2,<hole>", BuiltinsTestContext.Format(sparse));

        // Many elements: the dense paths
        var big = context.Array();
        for (var i = 0; i < 1000; i++)
        {
            CallArray(context, "push", big, i);
        }

        Assert.Equal(0, CallArray(context, "shift", big).AsNumber());
        Assert.Equal(999u, big.Length);
        Assert.Equal(999, CallArray(context, "pop", big).AsNumber());
        Assert.Equal(998u, big.Length);
        Assert.Equal(1, big.Get(new PropertyKey(0)).AsNumber());
    }

    [Fact]
    public void Push_NonWritableLength()
    {
        using var context = new BuiltinsTestContext();
        var array = context.Array(1);
        array.DefinePropertyOrThrow("length", new PropertyDescriptor { Flags = PropertyFlags.None, Fields = DescriptorFields.Writable });
        context.AssertThrows("TypeError", () => CallArray(context, "push", array, 2));
        Assert.Equal(1u, array.Length);
        context.AssertThrows("TypeError", () => CallArray(context, "shift", array));
    }

    [Fact]
    public void Push_GenericLengthLimit()
    {
        using var context = new BuiltinsTestContext();
        var obj = context.Object();
        obj.CreateDataPropertyOrThrow("length", 9007199254740991);
        context.AssertThrows("TypeError", () => CallArray(context, "push", obj, 1));
        Assert.Equal(9007199254740991, CallArray(context, "push", obj).AsNumber());
    }

    [Fact]
    public void ConcatAndSpreadable()
    {
        using var context = new BuiltinsTestContext();
        var spreadable = ArrayLike(context, "x", "y");
        spreadable.CreateDataPropertyOrThrow(WellKnownSymbols.IsConcatSpreadable, true);
        var notSpread = context.Array(5);
        notSpread.CreateDataPropertyOrThrow(WellKnownSymbols.IsConcatSpreadable, false);
        var result = CallArray(context, "concat", SparseArray(context, 1, null), 2, spreadable, notSpread);
        var values = BuiltinsTestContext.ToArray(result);
        Assert.HasCount(6, values);
        Assert.Equal("1,<hole>,2,x,y,[object Array]", BuiltinsTestContext.Format(result));
    }

    [Fact]
    public void Species()
    {
        using var context = new BuiltinsTestContext();
        var array = context.Array(1, 2, 3);
        var created = new List<double>();
        var species = context.Realm.CreateBuiltinFunction("Species", 1, (_, _, arguments, newTarget) =>
        {
            Assert.NotNull(newTarget);
            created.Add(arguments[0].AsNumber());
            return context.Object();
        }, isConstructor: true);
        var constructor = context.Object();
        constructor.CreateDataPropertyOrThrow(WellKnownSymbols.Species, species);
        array.CreateDataPropertyOrThrow("constructor", constructor);

        var mapped = CallArray(context, "map", array, context.Function((_, a) => a[0]));
        Assert.IsNotType<JsArray>(mapped.AsObject());
        Assert.Equal("1,2,3", string.Join(',', new[] { 0u, 1u, 2u }.Select(i => mapped.AsObject().Get(new PropertyKey(i)).ToString())));
        CallArray(context, "slice", array, 1);
        CallArray(context, "filter", array, context.Function((_, _) => true));
        Assert.Equal([3.0, 2.0, 0.0], created.ToArray());

        // A non-array uses ArrayCreate; a null species too
        Assert.IsType<JsArray>(CallArray(context, "map", ArrayLike(context, 1), context.Function((_, a) => a[0])).AsObject());
        constructor.CreateDataPropertyOrThrow(WellKnownSymbols.Species, JsValue.Null);
        Assert.IsType<JsArray>(CallArray(context, "slice", array).AsObject());
        constructor.CreateDataPropertyOrThrow(WellKnownSymbols.Species, 1);
        context.AssertThrows("TypeError", () => CallArray(context, "slice", array));
        array.CreateDataPropertyOrThrow("constructor", 1);
        context.AssertThrows("TypeError", () => CallArray(context, "slice", array));
    }

    [Fact]
    public void Species_ChangesAfterUseAreObserved()
    {
        // The species of the arrays is cached while Array.prototype.constructor and Array[Symbol.species] do not change
        using var engine = new JsEngine();
        var result = engine.CreateRealm().Execute("""
            const log = [];
            const array = [1, 2, 3];
            const run = () => [array.slice(1).constructor.name, array.map(x => x).constructor.name, array.filter(() => true).constructor.name, array.concat([4]).constructor.name, array.splice(0, 0).constructor.name].join();
            log.push(run());
            class Other { static get [Symbol.species]() { return Other; } constructor(length) { this.length = length; } }
            const originalSpecies = Object.getOwnPropertyDescriptor(Array, Symbol.species);
            Object.defineProperty(Array, Symbol.species, { get() { return Other; }, configurable: true });
            log.push(run());
            Object.defineProperty(Array, Symbol.species, originalSpecies);
            log.push(run());
            Array.prototype.constructor = Other;
            log.push(run());
            Array.prototype.constructor = Array;
            log.push(run());
            array.constructor = { [Symbol.species]: Other };
            log.push(run());
            delete array.constructor;
            log.push(run());
            class MyArray extends Array {}
            const mine = MyArray.from([1, 2]);
            log.push([mine.slice(0).constructor.name, mine.concat([]).constructor.name, mine.map(x => x).constructor.name].join());
            log.join(';')
            """);
        Assert.Equal(
            "Array,Array,Array,Array,Array;Other,Other,Other,Other,Other;Array,Array,Array,Array,Array;Other,Other,Other,Other,Other;Array,Array,Array,Array,Array;Other,Other,Other,Other,Other;Array,Array,Array,Array,Array;MyArray,MyArray,MyArray",
            engine.ToString(result));
    }

    [Fact]
    public void Copies_KeepTheSemanticsOfTheElements()
    {
        // slice, concat, spread and Array.from copy the arrays without hole at once: the other arrays use the general algorithm
        using var engine = new JsEngine();
        var result = engine.CreateRealm().Execute("""
            const show = a => a.length + ':' + Array.from({ length: a.length }, (_, i) => i in a ? String(a[i]) : '<hole>').join(',');
            const log = [];
            const numbers = [1, 2, 3, 4, 5];
            const mixed = [1, 'a', null, undefined, { x: 1 }];
            const holes = [1, , 3];
            log.push(show(numbers.slice(1, 4)), show(numbers.slice(-2)), show(numbers.slice(3, 1)), show(mixed.slice(1)), show(holes.slice(0)));
            log.push(show(numbers.concat(mixed, 6, holes)), show(holes.concat(numbers)), show([].concat([], [])));
            log.push(show([...numbers, ...mixed]), show([0, ...numbers]), show([...holes]), show(Array.from(holes)), show(Array.from(mixed)));

            // The copy is a new array: changing it does not change the source
            const copy = numbers.slice();
            copy[0] = 10;
            copy.push(6);
            const spread = [...numbers];
            spread[1] = 20;
            log.push(show(numbers), show(copy), show(spread));

            // A getter of the prototype is read for a hole only
            Object.defineProperty(Array.prototype, 1, { get() { return 'proto'; }, configurable: true });
            log.push(show(holes.slice(0)), show([...holes]), show(numbers.slice(0, 3)));
            delete Array.prototype[1];

            // An argument that shrinks the array while it is converted
            const shrinking = [1, 2, 3, 4];
            log.push(show(shrinking.slice({ valueOf() { shrinking.length = 2; return 0; } }, 4)));

            // The iteration of an array can be observed
            const iterated = [1, 2];
            iterated[Symbol.iterator] = function* () { yield 'own'; };
            log.push(show([...iterated]), show(Array.from(iterated)));
            const values = Array.prototype[Symbol.iterator];
            Array.prototype[Symbol.iterator] = function* () { yield 'proto'; };
            log.push(show([...numbers]), show(Array.from(numbers)));
            Array.prototype[Symbol.iterator] = values;
            log.push(show([...numbers]));

            // Symbol.isConcatSpreadable, a subclass, and a mapper
            const notSpread = [7, 8];
            notSpread[Symbol.isConcatSpreadable] = false;
            log.push(numbers.concat(notSpread).length);
            class MyArray extends Array {}
            log.push(MyArray.from(numbers) instanceof MyArray, show(Array.from(numbers, x => x * 2)));
            log.join(';')
            """);
        Assert.Equal(
            "3:2,3,4;2:4,5;0:;4:a,null,undefined,[object Object];3:1,<hole>,3;" +
            "14:1,2,3,4,5,1,a,null,undefined,[object Object],6,1,<hole>,3;8:1,<hole>,3,1,2,3,4,5;0:;" +
            "10:1,2,3,4,5,1,a,null,undefined,[object Object];6:0,1,2,3,4,5;3:1,undefined,3;3:1,undefined,3;5:1,a,null,undefined,[object Object];" +
            "5:1,2,3,4,5;6:10,2,3,4,5,6;5:1,20,3,4,5;" +
            "3:1,proto,3;3:1,proto,3;3:1,2,3;" +
            "4:1,2,<hole>,<hole>;" +
            "1:own;1:own;1:proto;1:proto;5:1,2,3,4,5;" +
            "6;true;5:2,4,6,8,10",
            engine.ToString(result));
    }

    [Fact]
    public void Species_CrossRealmArrayConstructorIsIgnored()
    {
        using var context = new BuiltinsTestContext();
        var otherRealm = context.Realm.Engine.CreateRealm();
        var otherArray = otherRealm.GlobalObject.Get(new PropertyKey("Array")).AsObject();
        var array = (JsArray)JsOperations.Construct(otherArray, [1, 2]).AsObject();
        var sliced = CallArray(context, "slice", array).AsObject();
        Assert.Same(context.Realm.Intrinsics.ArrayPrototype, sliced.GetPrototypeOf());
    }

    [Fact]
    public void SearchMethods()
    {
        using var context = new BuiltinsTestContext();
        var array = SparseArray(context, 1, null, double.NaN, 1, JsValue.Undefined);
        Assert.Equal(3, CallArray(context, "indexOf", array, 1, 1).AsNumber());
        Assert.Equal(0, CallArray(context, "lastIndexOf", array, 1, -3).AsNumber());
        Assert.Equal(-1, CallArray(context, "lastIndexOf", array, 1, double.NegativeInfinity).AsNumber());
        Assert.Equal(3, CallArray(context, "lastIndexOf", array, 1).AsNumber());
        Assert.Equal(-1, CallArray(context, "indexOf", array, double.NaN).AsNumber());
        Assert.True(CallArray(context, "includes", array, double.NaN).AsBoolean());
        Assert.Equal(4, CallArray(context, "indexOf", array, JsValue.Undefined).AsNumber());

        var holes = SparseArray(context, 1, null);
        Assert.True(CallArray(context, "includes", holes, JsValue.Undefined).AsBoolean());
        Assert.Equal(-1, CallArray(context, "indexOf", holes, JsValue.Undefined).AsNumber());

        var withPrototypeElement = SparseArray(context, 1, null, 3);
        var prototype = context.Array();
        prototype.CreateDataPropertyOrThrow(new PropertyKey(1), "inherited");
        withPrototypeElement.SetPrototypeOf(prototype);
        Assert.Equal(1, CallArray(context, "indexOf", withPrototypeElement, "inherited").AsNumber());
        Assert.False(CallArray(context, "includes", withPrototypeElement, JsValue.Undefined).AsBoolean());

        var found = CallArray(context, "findLast", context.Array(1, 2, 3, 4), context.Function((_, a) => a[0].AsNumber() % 2 == 1));
        Assert.Equal(3, found.AsNumber());
        Assert.Equal(-1, CallArray(context, "findIndex", context.Array(1), context.Function((_, _) => false)).AsNumber());
        Assert.Equal("c", CallArray(context, "at", context.Array("a", "b", "c"), -1).AsString());
    }

    [Fact]
    public void SearchMethods_MatchTheGenericAlgorithm()
    {
        // indexOf, lastIndexOf and includes search the dense storage (numbers, references, mixed values) directly: the
        // results are the ones of the algorithms of the specification, written in JavaScript (in, [[Get]], ===, SameValueZero)
        using var engine = new JsEngine();
        var result = engine.CreateRealm().Execute("""
            const toInteger = v => Math.trunc(Number(v)) || 0;
            const sameValueZero = (a, b) => a === b || (a !== a && b !== b);
            function expectedIndexOf(o, x, from) {
              const length = o.length; if (length === 0) return -1;
              const n = toInteger(from); if (n === Infinity) return -1;
              for (let k = n >= 0 ? n : Math.max(length + n, 0); k < length; k++) if (k in o && o[k] === x) return k;
              return -1;
            }
            function expectedLastIndexOf(o, x, ...rest) {
              const length = o.length; if (length === 0) return -1;
              const n = rest.length ? toInteger(rest[0]) : length - 1; if (n === -Infinity) return -1;
              for (let k = n >= 0 ? Math.min(n, length - 1) : length + n; k >= 0; k--) if (k in o && o[k] === x) return k;
              return -1;
            }
            function expectedIncludes(o, x, from) {
              const length = o.length; if (length === 0) return false;
              const n = toInteger(from); if (n === Infinity) return false;
              for (let k = n >= 0 ? n : Math.max(length + n, 0); k < length; k++) if (sameValueZero(o[k], x)) return true;
              return false;
            }

            const obj = {};
            const sym = Symbol('s');
            const holes = (a, ...indices) => { for (const i of indices) delete a[i]; return a; };
            const hiddenHole = new Float64Array(new BigUint64Array([0x7FF8DEADBEEF0001n]).buffer)[0];
            const getter = { get() { return 'g'; }, configurable: true };
            const arrays = {
              numbers: holes([1, -0, 0, NaN, 2.5, 1, 7, 1e300, -Infinity, 1, 0], 6),
              numberHoles: [, 1, , NaN, , -0],
              holeBitsNaN: (() => { const a = [1, 2, 3]; a[1] = hiddenHole; return a; })(),
              references: holes(['a', 'b', null, undefined, true, false, obj, sym, 10n, 'a', 'x' + 'y', obj, 'gone'], 12),
              mixed: holes([1, 'a', undefined, NaN, -0, null, obj, 2n, 'a', 1, 0, 'gone'], 11),
              lengthAfterStorage: (() => { const a = [1, 'a']; a.length = 6; return a; })(),
              noStorage: new Array(5),
              emptyArray: [],
              shifted: (() => { const a = Array.from({ length: 10000 }, (_, i) => i * 0.5); a.shift(); a.shift(); return a; })(),
              bigNumbers: holes(Array.from({ length: 10000 }, (_, i) => i * 0.5), 4095, 4096, 9000),
              bigStrings: holes(Array.from({ length: 9000 }, (_, i) => 's' + i), 4096, 8191),
              bigMixed: holes(Array.from({ length: 9000 }, (_, i) => i % 3 ? i : 's' + i), 4095, 8192),
              arrayLike: { 0: 1, 1: 'a', 3: NaN, 4: undefined, 5: -0, length: 7 },
              ownGetter: Object.defineProperty([1, 2, 3], 1, getter),
              prototypeGetter: Object.setPrototypeOf(holes([1, 2, 3], 1), Object.defineProperty([], 1, getter)),
              prototypeElement: Object.setPrototypeOf(holes([1, 2, 3], 1), Object.setPrototypeOf({ 1: 'p' }, Array.prototype)),
              frozen: Object.freeze([1, 'a', NaN, , 0]),
              proxy: new Proxy([1, 'a', NaN, , 0], {}),
              string: Object('a1a'),
              typedArray: new Float64Array([1, NaN, -0, 2]),
            };

            const extras = [undefined, null, NaN, 0, -0, 1, '1', 'a', 'xy', 'p', 'g', 10n, true, obj, sym, {}, 1e300, 's5', 3];
            const fromIndices = [undefined, 0, 1, 2, -1, -3, 3.7, -0.5, NaN, '2', 100, -100, Infinity, -Infinity, 2 ** 40, -(2 ** 40)];
            const bigFromIndices = [undefined, 0, 4095, 4097, -1, -5000, Infinity];
            const errors = [];
            const check = (name, call, actual, expected) => { if (!Object.is(actual, expected)) errors.push(name + '.' + call + ': ' + String(actual) + ' instead of ' + String(expected)); };
            const describe = v => typeof v === 'symbol' ? 'symbol' : typeof v === 'bigint' ? v + 'n' : Object.is(v, -0) ? '-0' : typeof v === 'object' && v !== null ? 'object' : JSON.stringify(v) ?? String(v);
            for (const [name, a] of Object.entries(arrays)) {
              const big = a.length > 1000;
              const values = big ? [a[0], a[1], a[4094], a[4095], a[4097], a[8191], a[a.length - 1], undefined, NaN, -0, 's5', 'missing'] : [...Array.from(a), ...extras];
              for (const x of values) {
                check(name, 'indexOf(' + describe(x) + ')', Array.prototype.indexOf.call(a, x), expectedIndexOf(a, x));
                check(name, 'lastIndexOf(' + describe(x) + ')', Array.prototype.lastIndexOf.call(a, x), expectedLastIndexOf(a, x));
                check(name, 'includes(' + describe(x) + ')', Array.prototype.includes.call(a, x), expectedIncludes(a, x));
                for (const from of big ? bigFromIndices : fromIndices) {
                  const call = '(' + describe(x) + ', ' + describe(from) + ')';
                  check(name, 'indexOf' + call, Array.prototype.indexOf.call(a, x, from), expectedIndexOf(a, x, from));
                  check(name, 'lastIndexOf' + call, Array.prototype.lastIndexOf.call(a, x, from), expectedLastIndexOf(a, x, from));
                  check(name, 'includes' + call, Array.prototype.includes.call(a, x, from), expectedIncludes(a, x, from));
                }
              }

              check(name, 'indexOf()', Array.prototype.indexOf.call(a), expectedIndexOf(a, undefined));
              check(name, 'includes()', Array.prototype.includes.call(a), expectedIncludes(a, undefined));
            }

            errors.slice(0, 20).join('\n')
            """);
        Assert.Equal("", engine.ToString(result));
    }

    [Fact]
    public void SearchMethods_FromIndexChangesTheArray()
    {
        // The length is read before fromIndex is converted: its valueOf can remove elements, add some to the prototypes or
        // change the elements, and the search reads the elements as they are after the conversion
        using var engine = new JsEngine();
        var result = engine.CreateRealm().Execute("""
            const truncated = [1, 2, 3, 4];
            const truncatedIncludes = [1, 2, 3];
            const inherited = [1, , 3];
            const pushed = [1, 2];
            const replaced = [1, 2, 3];
            const results = [
              truncated.indexOf(4, { valueOf() { truncated.length = 2; return 0; } }),
              truncatedIncludes.includes(undefined, { valueOf() { truncatedIncludes.length = 1; return 0; } }),
              inherited.indexOf('p', { valueOf() { Array.prototype[1] = 'p'; return 0; } }),
              inherited.includes('p'),
              inherited.lastIndexOf('p'),
              pushed.lastIndexOf(9, { valueOf() { pushed.push(9); return 5; } }),
              replaced.includes(3, { valueOf() { replaced[2] = 'x'; return 0; } }),
              replaced.indexOf('x', { valueOf() { replaced[1] = 'x'; return 0; } }),
            ];
            delete Array.prototype[1];
            results.push(inherited.indexOf('p'), inherited.includes(undefined));
            results.join()
            """);
        Assert.Equal("-1,true,1,true,1,-1,false,1,-1,true", engine.ToString(result));
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("[]")]
    public void Sparse_PowersOfTwo_StaySparse(string initializer)
    {
        // The reverse mappings of a flags enum compiled by TypeScript: each write is at the end of the storage
        using var engine = new JsEngine();
        var result = engine.CreateRealm().Execute("var E = " + initializer + "; for (var i = 0; i < 30; i++) E[E['F' + i] = 2 ** i] = 'F' + i; E");
        using (engine.Enter())
        {
            var obj = result.AsObject();
            Assert.True(obj.DenseCapacity <= 4096, $"DenseCapacity: {obj.DenseCapacity}");
            Assert.Equal("F29", obj.Get(new PropertyKey(1u << 29)).AsString());
            Assert.Equal("F0", obj.Get(new PropertyKey(1)).AsString());
        }
    }

    [Fact]
    public void Dense_SequentialWritesWithGaps_StayDense()
    {
        using var engine = new JsEngine();
        var result = engine.CreateRealm().Execute("var a = []; for (var i = 0; i < 100000; i += 4) a[i] = i; a");
        using (engine.Enter())
        {
            var array = result.AsObject();
            Assert.True(array.DenseCapacity >= 99997, $"DenseCapacity: {array.DenseCapacity}");
            Assert.Equal(99996, array.Get(new PropertyKey(99996)).AsNumber());
        }
    }

    [Theory]
    [InlineData(5311)]
    [InlineData(5312)]
    [InlineData(8192)]
    [InlineData(8193)]
    [InlineData(10621)]
    [InlineData(10622)]
    [InlineData(16384)]
    [InlineData(20000)]
    public void Dense_LargeArraysCreatedAtTheirLength_Grow(int length)
    {
        // JSON.parse and slice create the storage of the elements at once (numbers, references and mixed values), then
        // the arrays grow beyond its capacity
        using var engine = new JsEngine();
        var result = engine.CreateRealm().Execute($$"""
            const n = {{length}};
            const numbers = JSON.parse(JSON.stringify(Array.from({ length: n }, (_, i) => i)));
            const objects = JSON.parse(JSON.stringify(Array.from({ length: n }, (_, i) => ({ i }))));
            const mixed = JSON.parse(JSON.stringify(Array.from({ length: n }, (_, i) => i % 2 ? i : 'v' + i)));
            const copies = [numbers.slice(1), objects.slice(1), mixed.slice(1)];
            const parts = [];
            for (const a of [numbers, objects, mixed, ...copies]) {
              const initialLength = a.length;
              for (let i = 0; i < 20000; i++) a.push(-i);
              parts.push([initialLength, a.length, JSON.stringify(a[0]), JSON.stringify(a[initialLength - 1]), a[initialLength], a[a.length - 1], a.indexOf(-1), (a.length) in a].join());
            }
            parts.join(' / ')
            """);
        Assert.Equal(
            string.Join(" / ", [
                Format(length, "0", Last(length - 1, isObject: false, isMixed: false)),
                Format(length, """{"i":0}""", Last(length - 1, isObject: true, isMixed: false)),
                Format(length, "\"v0\"", Last(length - 1, isObject: false, isMixed: true)),
                Format(length - 1, "1", Last(length - 1, isObject: false, isMixed: false)),
                Format(length - 1, """{"i":1}""", Last(length - 1, isObject: true, isMixed: false)),
                Format(length - 1, "1", Last(length - 1, isObject: false, isMixed: true)),
            ]),
            result.AsString());

        static string Last(int i, bool isObject, bool isMixed) => isObject ? $$"""{"i":{{i}}}""" : isMixed && i % 2 == 0 ? $"\"v{i}\"" : i.ToString(System.Globalization.CultureInfo.InvariantCulture);

        static string Format(int initialLength, string first, string last) => FormattableString.Invariant($"{initialLength},{initialLength + 20000},{first},{last},0,-19999,{initialLength + 1},false");
    }

    [Fact]
    public void Dense_JsonParseOfAnArrayOfObjects_DoesNotRoundTheStorageToTheLargeObjectHeap()
    {
        using var engine = new JsEngine();
        var result = engine.CreateRealm().Execute("JSON.parse(JSON.stringify(Array.from({ length: 10000 }, (_, i) => ({ i }))))");
        using (engine.Enter())
        {
            // 10,000 references fit in the small object heap: a storage of 16,384 would not
            var capacity = result.AsObject().DenseCapacity;
            Assert.InRange(capacity, 10000, 10621);
        }
    }

    [Fact]
    public void Sparse_Iteration_ScalesLinearly()
    {
        // Each step used to scan all the indices of the property table
        var result = BuiltinsTestContext.ExecuteWithinBudget("""
            const a = [];
            for (let i = 0; i < 50000; i++) a[i * 100] = 1;
            let count = 0;
            a.forEach(() => count++);
            const sum = a.reduce((s, v) => s + v, 0);
            const right = a.reduceRight((s, v) => s + v, 0);
            const mapped = a.map(v => v * 2);
            [count, sum, right, mapped[4999900], a.indexOf(2), a.lastIndexOf(1), Object.keys(a).length].join()
            """);
        Assert.Equal("50000,50000,50000,2,-1,4999900,50000", result);
    }

    [Fact]
    public void Sparse_Iteration_SeesTheMutationsOfTheCallback()
    {
        using var engine = new JsEngine();
        var result = engine.CreateRealm().Execute("""
            const a = [];
            for (let i = 0; i < 10; i++) a[i * 1000] = i;
            const visited = [];
            a.forEach((v, i) => {
              visited.push(i);
              if (i === 2000) { delete a[3000]; a[2500] = 'added'; a[100000] = 'after'; }
              if (i === 5000) a[4000] = 'behind';
            });
            const backward = [];
            a.reduceRight((acc, v, i) => { backward.push(i); if (i === 8000) delete a[7000]; if (i === 6000) a[6500] = 'x'; return acc; }, 0);
            visited.join() + ' / ' + backward.join()
            """);
        Assert.Equal(
            "0,1000,2000,2500,4000,5000,6000,7000,8000,9000 / 100000,9000,8000,6000,5000,4000,2500,2000,1000,0",
            engine.ToString(result));
    }

    [Fact]
    public void Sparse_HugeLength_ReverseAndJoin()
    {
        // The pairs whose elements are both holes are skipped (the length is 2^32 - 1)
        var result = BuiltinsTestContext.ExecuteWithinBudget("""
            const a = [];
            a[4294967294] = 'last';
            a[3] = 'three';
            const joined = a.join('');
            a.reverse();
            const b = [];
            b[4294967294] = 1;
            Object.defineProperty(b, 5, { get() { b[10] = 'added'; return 'getter'; }, configurable: true });
            b.reverse();
            [joined, a[0], a[4294967291], 3 in a, 4294967294 in a, Object.keys(a).length, b[4294967289], b[4294967284], b[0], Object.keys(b).length].join()
            """);
        Assert.Equal("threelast,last,three,false,false,2,getter,added,1,3", result);
    }

    [Theory]
    [InlineData("")]
    [InlineData("Object.defineProperty(a, 4, { get() { return 'g'; }, set() { }, configurable: true });")]
    public void Holes_MovingMethods_ScaleLinearly(string setup)
    {
        // The upper half of the array and one element out of two of its lower half are holes: the search of the next
        // element used to read the holes of the upper half again for each element of the lower half
        var result = BuiltinsTestContext.ExecuteWithinBudget($$"""
            const n = 400000;
            const create = () => {
              const a = Array(n).fill(1);
              for (let i = 0; i < n; i++) if (i >= n / 2 || i % 2 === 0) delete a[i];
              {{setup}}
              return a;
            };
            const count = a => { let c = 0; for (const key in a) c++; return c; };
            const reversed = create().reverse();
            const spliced = reversed.slice();
            const deleted = spliced.splice(1, n / 2);
            const inserted = create();
            inserted.splice(1, 0, 'x', 'y');
            const copied = create();
            copied.copyWithin(n / 2, 0);
            [reversed.length, count(reversed) >= n / 4, n - 2 in reversed, 0 in reversed, spliced.length, count(deleted) + count(spliced) === count(reversed),
             inserted.length, inserted[1], inserted[2], 3 in inserted, count(copied) >= n / 2, n - 1 in copied].join()
            """);
        Assert.Equal("400000,true,true,false,200000,true,400002,x,y,true,true,true", result);
    }

    [Fact]
    public void Holes_SkippedSlotsAreCountedOnceAsWork()
    {
        using var engine = new JsEngine();
        var realm = engine.CreateRealm();
        realm.Execute("""
            const n = 200000;
            const holes = Array(n).fill(1);
            for (let i = 0; i < n; i++) if (i >= n / 2 || i % 2 === 0) delete holes[i];
            const arrayLike = { length: n };
            for (const i in holes) arrayLike[i] = 1;

            // Elements in the property table (they are not enumerable) before a hole at each index of the dense storage
            const mixed = Array(n).fill(1);
            for (let i = 0; i < n - 1; i++) delete mixed[i];
            for (let i = 0; i < n - 1; i += 4) Object.defineProperty(mixed, i, { value: 2, configurable: true });
            """);
        foreach (var code in (string[])[
            "Array.prototype.reverse.call(arrayLike)",
            "Array.prototype.splice.call(arrayLike, 0, 1000)",
            "Array.prototype.copyWithin.call(arrayLike, 0, n / 2)",
            "mixed.indexOf(-1)",
            "mixed.forEach(() => { })",
            "holes.forEach(() => { })",
            "holes.reverse()"])
        {
            var start = engine.WorkCounter;
            realm.Execute(code);
            Assert.InRange(engine.WorkCounter - start, 50_000, 2_000_000);
        }
    }

    [Fact]
    public void Sparse_MovingMethods_ScaleLinearly()
    {
        // The indices of the property table are added and removed in the middle of the sorted ones
        var result = BuiltinsTestContext.ExecuteWithinBudget("""
            const n = 400000;
            const a = [];
            for (let i = 0; i < n; i++) a[1e6 + i * 1000] = i;
            a.reverse();
            const first = a[0];
            a.splice(0, 1, 'x', 'y', 'z');
            let sorted = true, previous = -1, count = 0;
            for (const key in a) { sorted &&= previous < +key; previous = +key; count++; }
            [first, a[0], a[1], a[2], a[1002], a.length, sorted, count, a.at(-1), a.lastIndexOf(0)].join()
            """);
        Assert.Equal("399999,x,y,z,399998,400999003,true,400002,,399999002", result);
    }

    [Fact]
    public void MovingMethods_MatchTheGeneralAlgorithm()
    {
        // The same operations on an array (dense elements, holes, sparse elements, accessors that change the array) and on
        // a proxy of another array, which uses the general algorithm (the fuzz target javascript-array-algorithms has more operations)
        using var engine = new JsEngine();
        var result = engine.CreateRealm().Execute("""
            let seed = 1;
            const random = n => ((seed = (seed * 1103515245 + 12345) % 2147483648) >>> 8) % n;
            const describe = a => a.length + ':' + Reflect.ownKeys(a).map(k => { const d = Object.getOwnPropertyDescriptor(a, k); return k + '=' + (d.get ? 'get' : typeof d.value + d.value) + d.configurable; }).join();
            const methods = ['reverse', 'splice', 'shift', 'unshift', 'copyWithin', 'push', 'pop', 'fill', 'indexOf', 'lastIndexOf'];
            const run = () => {
              const arrays = [[], []];
              const targets = [arrays[0], new Proxy(arrays[1], {})];
              const logs = [[], []];
              for (let step = 0; step < 40; step++) {
                const kind = random(8), x = random(10) < 8 ? random(40) : random(1500), y = random(40), value = random(2) ? step : 's' + step;
                const method = methods[random(methods.length)];
                const args = method === 'splice' ? [x, y, ...Array(random(4)).fill(value)] : method === 'copyWithin' ? [x, y, y + random(100)] : method === 'fill' ? [value, y, x] : [value, x].slice(0, random(3));
                const results = targets.map((t, i) => {
                  try {
                    if (kind < 3) for (let k = x; k < x + y; k++) t[k] = value;
                    else if (kind < 5) for (let k = 0; k < x + y; k++) if (k % (2 + (y % 3))) delete t[k];
                    if (kind === 6) Object.defineProperty(t, x, { get() { logs[i].push('get' + x); if (y % 3 === 0) t[y] = 'added'; if (y % 3 === 1) delete t[y]; return value; }, set(v) { logs[i].push('set' + x + v); }, configurable: y % 10 !== 0, enumerable: true });
                    if (kind === 7 && y === 0) Object.freeze(t);
                    const r = Array.prototype[method].apply(t, args);
                    return Array.isArray(r) ? describe(r) : typeof r + r;
                  } catch (e) { return e.name; }
                });
                const expected = [results[1], describe(arrays[1]), logs[1].join()].join(' ');
                const actual = [results[0], describe(arrays[0]), logs[0].join()].join(' ');
                if (actual !== expected) return step + ' ' + method + '(' + args.join() + '): ' + actual + ' / ' + expected;
              }
            };
            const errors = [];
            for (let i = 0; i < 40 && errors.length < 3; i++) { const error = run(); if (error) errors.push(error); }
            errors.join('\n')
            """);
        Assert.Equal("", engine.ToString(result));
    }

    [Fact]
    public void Length_DecreaseVisitsOnlyTheDeletedElements()
    {
        using var engine = new JsEngine();
        var realm = engine.CreateRealm();
        realm.Execute("""
            const accessor = Array(100000).fill(1);
            Object.defineProperty(accessor, 5, { get() { return 1; }, configurable: true });
            const sparse = [];
            for (let i = 0; i < 100000; i++) sparse[1e6 + i * 1000] = i;
            sparse.pop();
            """);
        var allocatedBefore = GC.GetAllocatedBytesForCurrentThread();
        realm.Execute("for (let i = 0; i < 5000; i++) { accessor.pop(); sparse.pop(); sparse.length -= 999; }");
        var allocated = GC.GetAllocatedBytesForCurrentThread() - allocatedBefore;

        // Listing the keys allocated 1.6 MB for each call
        Assert.InRange(allocated, 0, 50_000_000);
        Assert.Equal("95000,95999000,94998", realm.Execute("[accessor.length, sparse.length, sparse.at(-1000)].join()").AsString());
    }

    [Theory]
    [InlineData("a.length = 0")]
    [InlineData("Object.defineProperty(a, 'length', { value: 3, writable: false })")]
    [InlineData("while (true) a.pop()")]
    public void Length_StopsAtANonConfigurableElement(string code)
    {
        using var engine = new JsEngine();
        var result = engine.CreateRealm().Execute($$"""
            'use strict';
            const results = [];
            for (const index of [10, 5000]) {
              const a = Array.from({ length: 20 }, (_, i) => i);
              Object.defineProperty(a, 4, { value: 'low', configurable: false });
              Object.defineProperty(a, index, { get() { return 'high'; }, configurable: false });
              Object.defineProperty(a, index + 2, { get() { return 'deleted'; }, configurable: true });
              a[8000] = 'sparse';
              let error;
              try { {{code}}; } catch (e) { error = e.name; }
              results.push([error, a.length, a[index], a[4], a[9], index + 1 in a, index + 2 in a, Object.getOwnPropertyDescriptor(a, 'length').writable].join());
            }
            results.join(' / ')
            """);
        var writable = code.Contains("writable: false", StringComparison.Ordinal) ? "false" : "true";
        Assert.Equal($"TypeError,11,high,low,9,false,false,{writable} / TypeError,5001,high,low,9,false,false,{writable}", result.AsString());
    }

    [Fact]
    public void PopAndLength_MatchNodeJs()
    {
        const string Code = """
            const T = f => { try { return String(f()); } catch (e) { return e.name; } };
            const show = a => a.length + ':' + Object.keys(a).join('') + ':' + [...a].map(String).join('');
            const r = [];
            const make = [() => [1, 2, 3], () => [1.5, 'b', {}.x], () => ['a', 'b', 'c'], () => [1, , 3], () => [1, 2, ,], () => Object.freeze([1, 2]), () => Object.seal([1, 2]), () => Object.preventExtensions([1, 2]),
              () => Object.defineProperty([1, 2], 'length', { writable: false }), () => Object.defineProperty([1, 2], 1, { get() { return 'g'; }, configurable: true }), () => Object.defineProperty([1, 2, 3], 1, { value: 'n', configurable: false }), () => [], () => new (class extends Array {})(4, 5)];
            Array.prototype[2] = 'proto';
            for (const m of make) { const a = m(); r.push([T(() => a.pop()), show(a), T(() => a.pop()), show(a), T(() => a.push(7)), show(a), T(() => a.pop())].join('|')); }
            delete Array.prototype[2];
            for (const v of [1, 0, -0, 5, 2 ** 32 - 1, 2 ** 32, -1, 1.5, NaN, '1', true, { valueOf() { return 1; } }]) { const a = [1, 2, 3]; r.push(T(() => { 'use strict'; a.length = v; return a.length; }) + '|' + Object.keys(a)); }
            const f = Object.freeze([1, 2]); r.push(T(() => { 'use strict'; f.length = 0; }), T(() => { 'use strict'; f.length = 2; }), T(() => { f.length = 0; return f.length; }));
            const c = Object.create([1, 2]); c.length = 1; r.push(c.length + '|' + Object.getPrototypeOf(c).length, Reflect.set([1, 2, 3], 'length', 1, c), c.length);
            r.join(' ')
            """;
        const string Expected = "3|2:01:12|2|1:0:1|2|2:01:17|7 undefined|2:01:1.5b|b|1:0:1.5|2|2:01:1.57|7 c|2:01:ab|b|1:0:a|2|2:01:a7|7 3|2:0:1undefined|undefined|1:0:1|2|2:01:17|7 proto|2:01:12|2|1:0:1|2|2:01:17|7 TypeError|2:01:12|TypeError|2:01:12|TypeError|2:01:12|TypeError TypeError|2:01:12|TypeError|2:01:12|TypeError|2:01:12|TypeError 2|1:0:1|1|0::|TypeError|0::|undefined TypeError|2:0:1undefined|TypeError|2:0:1undefined|TypeError|2:0:1undefined|TypeError g|1:0:1|1|0::|1|1:0:7|7 3|2:01:1n|TypeError|2:01:1n|3|3:012:1n7|7 undefined|0::|undefined|0::|1|1:0:7|7 5|1:0:4|4|0::|1|1:0:7|7 1|0 0| 0| 5|0,1,2 4294967295|0,1,2 RangeError|0,1,2 RangeError|0,1,2 RangeError|0,1,2 RangeError|0,1,2 1|0 1|0 1|0 TypeError TypeError 2 1|2 true 1";
        using var engine = new JsEngine();
        Assert.Equal(Expected, engine.CreateRealm().Execute(Code).AsString());
    }

    [Fact]
    public void Length_ElementsAreDenseAgainOnceTheSparseOnesAreDeleted()
    {
        using var engine = new JsEngine();
        var result = engine.CreateRealm().Execute("""
            const a = [];
            a.name = 'kept';
            a[1e6] = 1;
            Object.defineProperty(a, 2, { get() { return 'g'; }, configurable: true });
            a.length = 0;
            for (let i = 0; i < 100; i++) a.push(i);
            a
            """);
        using (engine.Enter())
        {
            var array = (JsArray)result.AsObject();
            Assert.True(array.HasOnlyDenseElements);
            Assert.InRange(array.DenseCapacity, 100, 1000);
            Assert.Equal(99, array.Get(new PropertyKey(99)).AsNumber());
            Assert.Equal("kept", array.Get(new PropertyKey("name")).AsString());
        }
    }

    [Theory]
    [InlineData("i")]
    [InlineData("'s' + i")]
    [InlineData("i % 2 ? i : 's'")]
    public void Length_DecreaseReleasesALargeStorage(string value)
    {
        using var engine = new JsEngine();
        var realm = engine.CreateRealm();
        using var scope = engine.Enter();
        var array = (JsArray)realm.Execute($"var a = []; for (let i = 0; i < 200000; i++) a.push({value}); delete a[50]; a").AsObject();
        Assert.True(array.DenseCapacity >= 200000, $"DenseCapacity: {array.DenseCapacity}");

        // The storage keeps room for a growth
        realm.Execute("a.length = 100");
        Assert.InRange(array.DenseCapacity, 100, 1000);
        Assert.Equal("true", realm.Execute($"String(a.length === 100 && !(50 in a) && Object.keys(a).length === 99 && a.every((v, i) => v === ({value})))").AsString());

        // The storage takes the kind of the next elements
        realm.Execute($"for (let i = 100; i < 200000; i++) a.push({value}); a.length = 0;");
        Assert.Equal(0, array.DenseCapacity);
        Assert.Equal("true,1,x,1.5", realm.Execute("a[0] = 'x'; a[2] = 1.5; [!(1 in a), a.indexOf(undefined) + 2, a[0], a[2]].join()").AsString());

        // The elements removed at the front, by splice or by shift
        realm.Execute($"a = []; for (let i = 0; i < 200000; i++) a.push({value}); a.splice(5, 199980);");
        Assert.InRange(((JsArray)realm.Execute("a").AsObject()).DenseCapacity, 15, 1000);
        Assert.Equal("true", realm.Execute($"String(a.length === 20 && a.every((v, k) => {{ const i = k < 5 ? k : k + 199980; return v === ({value}); }}))").AsString());
        realm.Execute($"for (let i = 20; i < 100000; i++) a.push({value}); while (a.length > 10) a.shift();");
        Assert.InRange(((JsArray)realm.Execute("a").AsObject()).DenseCapacity, 10, 70_000);
    }

    [Fact]
    public void Length_ChangesAroundABoundaryDoNotReallocateTheStorage()
    {
        using var engine = new JsEngine();
        var realm = engine.CreateRealm();
        realm.Execute("var a = Array(400000).fill(1); a.length = 100001;");
        var allocatedBefore = GC.GetAllocatedBytesForCurrentThread();

        // 100,000 is a quarter of the storage
        realm.Execute("for (let i = 0; i < 2000; i++) { a.length = 99999; a.push(1, 2, 3); a.pop(); a.shift(); a.unshift(1); }");
        var allocated = GC.GetAllocatedBytesForCurrentThread() - allocatedBefore;
        Assert.InRange(allocated, 0, 20_000_000);
    }

    [Fact]
    public void Packed_ShiftUnshiftSplice_ScaleLinearly()
    {
        // Each operation used to check every element and move all of them
        var result = BuiltinsTestContext.ExecuteWithinBudget("""
            const queue = [];
            for (let i = 0; i < 100000; i++) queue.push(i);
            let sum = 0;
            while (queue.length) sum += queue.shift();
            const front = [];
            for (let i = 0; i < 50000; i++) front.unshift(i);
            const spliced = [];
            for (let i = 0; i < 50000; i++) spliced.push(i);
            for (let i = 0; i < 25000; i++) spliced.splice(0, 1);
            for (let i = 0; i < 25000; i++) spliced.splice(1, 0, -i);
            [sum, front.length, front[0], front[49999], spliced.length, spliced[0], spliced[1], spliced[25000], spliced[49999]].join()
            """);
        Assert.Equal("4999950000,50000,49999,0,50000,25000,-24999,0,49999", result);
    }

    [Fact]
    public void Packed_SpliceMatchesTheGenericAlgorithm()
    {
        // The same operations on a packed array (the fast path moves the elements before or after the deleted ones) and
        // on an array-like object (the generic algorithm)
        using var engine = new JsEngine();
        var result = engine.CreateRealm().Execute("""
            let seed = 1;
            const random = n => (seed = (seed * 1103515245 + 12345) % 2147483648) % n;
            const array = [];
            const arrayLike = { length: 0 };
            const errors = [];
            for (let step = 0; step < 5000; step++) {
              const length = array.length;
              const operation = random(6);
              let args;
              if (operation === 0) args = ['push', random(1000)];
              else if (operation === 1) args = ['pop'];
              else if (operation === 2) args = ['shift'];
              else if (operation === 3) args = ['unshift', random(1000), 'u'];
              else args = ['splice', random(length + 1), random(4), ...Array.from({ length: random(4) }, (_, i) => i % 2 ? 's' : { o: i })];
              const r1 = Array.prototype[args[0]].apply(array, args.slice(1));
              const r2 = Array.prototype[args[0]].apply(arrayLike, args.slice(1));
              const s1 = JSON.stringify([r1, array]);
              const s2 = JSON.stringify([r2, Array.from(arrayLike)]);
              if (s1 !== s2) { errors.push(step + ': ' + args.join() + ' ' + s1 + ' ' + s2); break; }
            }
            errors.join(' / ')
            """);
        Assert.Equal("", engine.ToString(result));
    }

    [Fact]
    public void Sparse_HugeIndices()
    {
        using var context = new BuiltinsTestContext();
        var array = context.Array();
        array.CreateDataPropertyOrThrow(new PropertyKey(4294967294), "last");
        array.CreateDataPropertyOrThrow(new PropertyKey(5), "five");
        Assert.Equal(4294967294, CallArray(context, "indexOf", array, "last").AsNumber());
        Assert.Equal(5, CallArray(context, "lastIndexOf", array, "five").AsNumber());
        Assert.True(CallArray(context, "includes", array, JsValue.Undefined).AsBoolean());

        var visited = new List<double>();
        CallArray(context, "forEach", array, context.Function((_, a) =>
        {
            visited.Add(a[1].AsNumber());
            return JsValue.Undefined;
        }));
        Assert.Equal([5.0, 4294967294.0], visited.ToArray());
        Assert.Equal("five", CallArray(context, "reduceRight", array, context.Function((_, a) => a[1])).AsString());
        CallArray(context, "sort", array);
        Assert.Equal("five", array.Get(new PropertyKey(0)).AsString());
        Assert.Equal("last", array.Get(new PropertyKey(1)).AsString());
        Assert.False(array.HasProperty(new PropertyKey(4294967294)));

        var spliced = context.Array();
        spliced.CreateDataPropertyOrThrow(new PropertyKey(4294967294), "last");
        spliced.CreateDataPropertyOrThrow(new PropertyKey(7), "seven");
        var deleted = CallArray(context, "splice", spliced, 1).AsObject();
        Assert.Equal(1u, spliced.Length);
        Assert.Equal(4294967294u, ((JsArray)deleted).Length);
        Assert.Equal("seven", deleted.Get(new PropertyKey(6)).AsString());
        Assert.Equal("last", deleted.Get(new PropertyKey(4294967293)).AsString());

        var shifted = context.Array();
        shifted.CreateDataPropertyOrThrow(new PropertyKey(5), "five");
        shifted.CreateDataPropertyOrThrow(new PropertyKey(4294967294), "last");
        Assert.True(CallArray(context, "shift", shifted).IsUndefined);
        Assert.Equal(4294967294u, shifted.Length);
        Assert.Equal("five", shifted.Get(new PropertyKey(4)).AsString());
        Assert.Equal("last", shifted.Get(new PropertyKey(4294967293)).AsString());
        Assert.False(shifted.HasProperty(new PropertyKey(5)));

        CallArray(context, "splice", shifted, 1, 1);
        Assert.Equal(4294967293u, shifted.Length);
        Assert.Equal("five", shifted.Get(new PropertyKey(3)).AsString());
        Assert.Equal("last", shifted.Get(new PropertyKey(4294967292)).AsString());

        CallArray(context, "unshift", shifted, "first");
        Assert.Equal(4294967294u, shifted.Length);
        Assert.Equal("first", shifted.Get(new PropertyKey(0)).AsString());
        Assert.Equal("five", shifted.Get(new PropertyKey(4)).AsString());
        Assert.Equal("last", shifted.Get(new PropertyKey(4294967293)).AsString());
        Assert.False(shifted.HasProperty(new PropertyKey(3)));

        var arrayLike = context.Object();
        arrayLike.CreateDataPropertyOrThrow("length", 9007199254740991);
        arrayLike.CreateDataPropertyOrThrow("9007199254740990", "x");
        Assert.Equal(9007199254740990, CallArray(context, "lastIndexOf", arrayLike, "x").AsNumber());
    }

    [Fact]
    public void JoinAndToString()
    {
        using var context = new BuiltinsTestContext();
        var array = SparseArray(context, null, 1, JsValue.Null, null, JsValue.Undefined, "a", null);
        Assert.Equal(",1,,,,a,", CallArray(context, "join", array).AsString());
        Assert.Equal("-1----a-", CallArray(context, "join", array, "-").AsString());
        Assert.Equal("1a", CallArray(context, "join", array, "").AsString());
        Assert.Equal(",1,,,,a,", CallArray(context, "toString", array).AsString());
        Assert.Equal("", CallArray(context, "join", context.Array()).AsString());
        Assert.Equal(",,", CallArray(context, "join", context.Global("Array").Call(JsValue.Undefined, [3])).AsString());
        context.AssertThrows("RangeError", () => CallArray(context, "join", context.Global("Array").Call(JsValue.Undefined, [4294967295])));

        var obj = context.Object();
        obj.CreateDataPropertyOrThrow(WellKnownSymbols.ToStringTag, "Custom");
        Assert.Equal("[object Custom]", CallArray(context, "toString", obj).AsString());
        var localized = context.Object();
        localized.CreateDataPropertyOrThrow("toLocaleString", context.Function((_, _) => "L"));
        Assert.Equal("L,,L", CallArray(context, "toLocaleString", context.Array(localized, JsValue.Null, localized)).AsString());
    }

    [Fact]
    public void Join_Recursion()
    {
        // An array that contains itself recurses until the call stack is exhausted: ECMA-262 has no cycle detection
        using var context = new BuiltinsTestContext();
        var array = context.Array(1);
        array.CreateDataPropertyOrThrow(new PropertyKey(1), array);
        context.AssertThrows("RangeError", () => CallArray(context, "join", array));
        context.AssertThrows("RangeError", () => CallArray(context, "toString", array));
    }

    [Fact]
    public void Flat()
    {
        using var context = new BuiltinsTestContext();
        var nested = context.Array(1, context.Array(2, context.Array(3, context.Array(4))), SparseArray(context, null, 5));
        Assert.Equal("1,2,[object Array],5", BuiltinsTestContext.Format(CallArray(context, "flat", nested)));
        Assert.Equal("1,2,3,4,5", BuiltinsTestContext.Format(CallArray(context, "flat", nested, double.PositiveInfinity)));
        Assert.Equal("1,[object Array],[object Array]", BuiltinsTestContext.Format(CallArray(context, "flat", nested, -1)));

        var flatMapped = CallArray(context, "flatMap", context.Array(1, 2), context.Function((_, a) => context.Array(a[0], context.Array(a[0]))));
        Assert.Equal("1,[object Array],2,[object Array]", BuiltinsTestContext.Format(flatMapped));

        var deep = context.Array();
        var current = deep;
        for (var i = 0; i < 100000; i++)
        {
            var next = context.Array();
            current.Push(next);
            current = next;
        }

        context.AssertThrows("RangeError", () => CallArray(context, "flat", deep, double.PositiveInfinity));
    }

    [Fact]
    public void CallbackMethods()
    {
        using var context = new BuiltinsTestContext();
        var array = SparseArray(context, 1, null, 3);
        Assert.Equal("2,<hole>,6", BuiltinsTestContext.Format(CallArray(context, "map", array, context.Function((_, a) => a[0].AsNumber() * 2))));
        Assert.Equal("3", BuiltinsTestContext.Format(CallArray(context, "filter", array, context.Function((_, a) => a[0].AsNumber() > 1))));
        Assert.True(CallArray(context, "every", array, context.Function((_, a) => !a[0].IsUndefined)).AsBoolean());
        Assert.False(CallArray(context, "some", array, context.Function((_, a) => a[0].IsUndefined)).AsBoolean());
        Assert.Equal(4, CallArray(context, "reduce", array, context.Function((_, a) => a[0].AsNumber() + a[1].AsNumber())).AsNumber());
        Assert.Equal("31", CallArray(context, "reduceRight", array, context.Function((_, a) => JsOperations.ToString(a[0]) + JsOperations.ToString(a[1])), "").AsString());
        context.AssertThrows("TypeError", () => CallArray(context, "reduce", SparseArray(context, null, null), context.Function((_, _) => 0)));
        context.AssertThrows("TypeError", () => CallArray(context, "forEach", array));

        // Elements added during the iteration are not visited; deleted elements are skipped
        var mutated = context.Array(1, 2, 3);
        var seen = new List<double>();
        CallArray(context, "forEach", mutated, context.Function((_, a) =>
        {
            seen.Add(a[0].AsNumber());
            if (seen.Count == 1)
            {
                mutated.Push(4);
                mutated.Delete(new PropertyKey(1));
            }

            return JsValue.Undefined;
        }));
        Assert.Equal([1.0, 3.0], seen.ToArray());
    }

    [Fact]
    public void CopyMethods()
    {
        using var context = new BuiltinsTestContext();
        var array = SparseArray(context, 1, null, 3);
        Assert.Equal("3,undefined,1", BuiltinsTestContext.Format(CallArray(context, "toReversed", array)));
        Assert.Equal("1,x,3", BuiltinsTestContext.Format(CallArray(context, "with", array, -2, "x")));
        context.AssertThrows("RangeError", () => CallArray(context, "with", array, 3, "x"));
        context.AssertThrows("RangeError", () => CallArray(context, "with", array, -4, "x"));

        var reversed = SparseArray(context, 1, null, 3, 4);
        CallArray(context, "reverse", reversed);
        Assert.Equal("4,3,<hole>,1", BuiltinsTestContext.Format(reversed));
        Assert.Equal("c,b,a", BuiltinsTestContext.Format(CallArray(context, "reverse", context.Array("a", "b", "c"))));
        Assert.Equal("1,0,0,4", BuiltinsTestContext.Format(CallArray(context, "fill", context.Array(1, 2, 3, 4), 0, 1, -1)));
        Assert.Equal("2,3", BuiltinsTestContext.Format(CallArray(context, "slice", context.Array(1, 2, 3, 4), 1, -1)));

        var large = context.Object();
        large.CreateDataPropertyOrThrow("length", 4294967296);
        context.AssertThrows("RangeError", () => CallArray(context, "toReversed", large));
    }

    [Fact]
    public void CreatedArrayCountsItsElements()
    {
        using var context = new BuiltinsTestContext();
        JsArray[] arrays = [context.Array(1, 2, 3), context.Array("a", "b", "c"), context.Array(1, "b", context.Object())];
        foreach (var array in arrays)
        {
            Assert.Equal(["0", "1", "2", "length"], array.OwnPropertyKeys().Select(k => k.ToString()).ToArray());
            Assert.True(array.Delete(new PropertyKey(1)));
            Assert.Equal(["0", "2", "length"], array.OwnPropertyKeys().Select(k => k.ToString()).ToArray());
            Assert.Equal(2, CallArray(context, "filter", array, context.Function((_, _) => true)).AsObject().Get(new PropertyKey("length")).AsNumber());
        }
    }

    [Fact]
    public void Unscopables()
    {
        using var context = new BuiltinsTestContext();
        var unscopables = context.Realm.Intrinsics.ArrayPrototype.Get(new PropertyKey(WellKnownSymbols.Unscopables)).AsObject();
        Assert.Null(unscopables.GetPrototypeOf());
        var keys = unscopables.OwnPropertyKeys().Select(k => k.ToString()).ToArray();
        Assert.Equal(["at", "copyWithin", "entries", "fill", "find", "findIndex", "findLast", "findLastIndex", "flat", "flatMap", "includes", "keys", "toReversed", "toSorted", "toSpliced", "values"], keys);
    }

    [Fact]
    public void Iterators()
    {
        using var context = new BuiltinsTestContext();
        var array = context.Array("a", "b");
        Assert.Equal([0.0, 1.0], BuiltinsTestContext.Iterate(CallArray(context, "keys", array)).Select(v => v.AsNumber()).ToArray());
        Assert.Equal(["a", "b"], BuiltinsTestContext.Iterate(CallArray(context, "values", array)).Select(v => v.AsString()).ToArray());
        Assert.Equal(["0,a", "1,b"], BuiltinsTestContext.Iterate(CallArray(context, "entries", array)).Select(BuiltinsTestContext.Format).ToArray());

        var prototype = context.Realm.Intrinsics.ArrayPrototype;
        Assert.Same(prototype.Get(new PropertyKey("values")).AsObject(), prototype.Get(new PropertyKey(WellKnownSymbols.Iterator)).AsObject());
        Assert.Same(context.Realm.Intrinsics.ArrayPrototypeValues, prototype.Get(new PropertyKey("values")).AsObject());

        // The length is read at each step; the iterator is done for ever once it reaches the end
        var growing = context.Array(1);
        var iterator = CallArray(context, "values", growing);
        BuiltinsTestContext.Invoke(iterator, "next");
        growing.Push(2);
        Assert.Equal(2, BuiltinsTestContext.Get(BuiltinsTestContext.Invoke(iterator, "next"), "value").AsNumber());
        Assert.True(BuiltinsTestContext.Get(BuiltinsTestContext.Invoke(iterator, "next"), "done").AsBoolean());
        growing.Push(3);
        Assert.True(BuiltinsTestContext.Get(BuiltinsTestContext.Invoke(iterator, "next"), "done").AsBoolean());

        var stringIterator = CallArray(context, "values", "ab");
        Assert.Equal(["a", "b"], BuiltinsTestContext.Iterate(stringIterator).Select(v => v.AsString()).ToArray());
        context.AssertThrows("TypeError", () => CallArray(context, "values", JsValue.Undefined));
        context.AssertThrows("TypeError", () => context.Realm.Intrinsics.ArrayIteratorPrototype.Get(new PropertyKey("next")).AsObject().Call(context.Object(), []));
    }

    // The strings are compared many times, and share a long prefix: the length compared is work, checked by the limits (#7050)
    [Theory]
    [InlineData("items.slice().sort()")]
    [InlineData("items.toSorted()")]
    [InlineData("items.map(s => ({ toString: () => s })).sort().map(String)")]
    public void Sort_CountsTheLengthOfTheComparisons(string code)
    {
        using var engine = new JsEngine();
        var realm = engine.CreateRealm();
        realm.Execute("var prefix = 'a'.repeat(100000), strings = ['3', '1', '', '2', '1x'].map(s => prefix + s), items = Array.from({ length: 100 }, (_, i) => strings[i % 5])");
        var start = engine.WorkCounter;
        Assert.Equal(Repeat("", 20) + Repeat("1", 20) + Repeat("1x", 20) + Repeat("2", 20) + Repeat("3", 20), realm.Execute(code + ".map(s => s.slice(100000) + ',').join('')").AsString());
        Assert.True(engine.WorkCounter - start > 100 * 90_000, $"Work: {engine.WorkCounter - start}");

        // Comparing a string to itself costs nothing
        start = engine.WorkCounter;
        realm.Execute("Array.from({ length: 100 }, () => strings[0]).sort()");
        Assert.True(engine.WorkCounter - start < 90_000, $"Work: {engine.WorkCounter - start}");

        static string Repeat(string value, int count) => string.Concat(Enumerable.Repeat(value + ",", count));
    }

    [Fact]
    public void Sort_WithABuiltinComparer_CountsTheComparisons()
    {
        using var engine = new JsEngine();
        var realm = engine.CreateRealm();
        realm.Execute("var items = Array.from({ length: 1000 }, (_, i) => i * 7919 % 1000)");
        var start = engine.WorkCounter;
        realm.Execute("items.sort(Math.max)");

        // Reading and writing the elements counts 2,000
        Assert.True(engine.WorkCounter - start >= 5000, $"Work: {engine.WorkCounter - start}");
    }

    [Theory]
    [InlineData("[1.5, -0, 1e21, 1e-7, NaN, 1023, 1024].join()", "1.5,0,1e+21,1e-7,NaN,1023,1024")]
    [InlineData("[1, , null, undefined, 'a', true, 5n].join('--')", "1--------a--true--5")]
    [InlineData("[-1.7976931348623157e308, -2.2250738585072014e-308].join('')", "-1.7976931348623157e+308-2.2250738585072014e-308")]
    [InlineData("[[1, [2, 3]], [], [4]].join(';')", "1,2,3;;4")]
    [InlineData("[new Array(4).join('ab'), [].join('a'), [7.25].join('a')].join('|')", "ababab||7.25")]
    [InlineData("var b = [1.5, { toString() { b.length = 2; return [8.5, 9.5].join('/'); } }, 3.5]; b.join()", "1.5,8.5/9.5,")]
    [InlineData("var t = ''; for (let i = 0; i < 300; i++) t += (i === 0 ? '' : ',') + (i + 0.123456789); Array.from({ length: 300 }, (_, i) => i + 0.123456789).join() === t", "true")]
    [InlineData("new Float64Array([1.5, -0, 1e21, NaN]).join(' ')", "1.5 0 1e+21 NaN")]
    public void Join_MixedElements(string code, string expected)
    {
        using var engine = new JsEngine();
        Assert.Equal(expected, JsOperations.ToString(engine.CreateRealm().Execute(code)));
    }
}
