using System.Numerics;
using System.Runtime.CompilerServices;

namespace Meziantou.Framework.JavaScriptEngine.Tests.Builtins;

public sealed class BinaryDataTests
{
    private static JsObject New(FundamentalsTestContext context, string constructor, params JsValue[] arguments) => JsOperations.Construct(context.Global(constructor), arguments).AsObject();

    private static JsValue Call(JsValue obj, string method, params JsValue[] arguments) => FundamentalsTestContext.Invoke(obj, method, arguments);

    private static JsValue Get(JsValue obj, string name) => FundamentalsTestContext.Get(obj, name);

    private static JsValue Get(JsValue obj, JsSymbol symbol) => FundamentalsTestContext.Get(obj, new PropertyKey(symbol));

    private static JsValue[] Elements(JsObject typedArray)
    {
        var length = (int)Get(typedArray, "length").AsNumber();
        var result = new JsValue[length];
        for (var i = 0; i < length; i++)
        {
            result[i] = typedArray.Get(new PropertyKey((uint)i));
        }

        return result;
    }

    private static double[] Numbers(JsObject typedArray) => Elements(typedArray).Select(v => v.AsNumber()).ToArray();

    private static JsObject Options(FundamentalsTestContext context, string name, JsValue value)
    {
        var options = context.NewObject();
        options.CreateDataPropertyOrThrow(name, value);
        return options;
    }

    // indexOf, includes, lastIndexOf, reverse, toReversed, fill and with work on the bytes of the elements: the results are
    // the ones of the algorithms of the specification, written with the elements
    [Theory]
    [InlineData("Int8Array", "[0, 1, -1, 127, -128, 5]", "[-0, 128, 255, 1.5, NaN, Infinity, -Infinity, 2 ** 32, undefined, '1', null, 1n, true]")]
    [InlineData("Uint8Array", "[0, 1, 255, 128, 5]", "[-0, -1, 256, 1.5, NaN, Infinity, 2 ** 32, undefined, '1', 1n]")]
    [InlineData("Uint8ClampedArray", "[0, 1, 255, 128, 5]", "[-0, -1, 256, 300, 1.5, NaN, Infinity, undefined]")]
    [InlineData("Int16Array", "[0, 1, -1, 32767, -32768]", "[-0, 32768, 65535, 0.5, NaN, undefined]")]
    [InlineData("Uint16Array", "[0, 1, 65535, 256]", "[-0, -1, 65536, 0.5, NaN]")]
    [InlineData("Int32Array", "[0, 1, -1, 2147483647, -2147483648]", "[-0, 2147483648, 4294967295, 0.5, NaN]")]
    [InlineData("Uint32Array", "[0, 1, 4294967295, 65536]", "[-0, -1, 4294967296, 0.5, NaN]")]
    [InlineData("Float16Array", "[0, -0, 1, -1, 1.5, NaN, Infinity, -Infinity, 65504, 2 ** -24]", "[0.1, 65505, 1e-9, undefined, 1n]")]
    [InlineData("Float32Array", "[0, -0, 1, -1, 1.5, NaN, Infinity, -Infinity, 2 ** -149, 16777216]", "[0.1, 16777217, 1e-50, 1e300, undefined, 1n]")]
    [InlineData("Float64Array", "[0, -0, 1, -1, 0.1, NaN, Infinity, -Infinity, 5e-324, 1e300]", "[0.2, undefined, 1n]")]
    [InlineData("BigInt64Array", "[0n, 1n, -1n, 2n ** 63n - 1n, -(2n ** 63n)]", "[2n ** 63n, 2n ** 64n, 2n ** 64n - 1n, 0, 1, undefined, NaN]")]
    [InlineData("BigUint64Array", "[0n, 1n, 2n ** 64n - 1n, 2n ** 63n]", "[-1n, 2n ** 64n, 0, 1, undefined, NaN]")]
    public void TypedArray_SearchAndReverseMatchTheElements(string type, string values, string absentValues)
    {
        using var engine = new JsEngine();
        var result = engine.CreateRealm().Execute($$"""
            const same = (a, b) => a.length === b.length && a.every((v, i) => Object.is(v, b[i]));
            const values = {{values}}, absentValues = {{absentValues}}, errors = [];
            const zero = values[0];

            // The lengths around the ones of the vectors; the views that do not start at the beginning of the buffer
            for (const length of [0, 1, 2, 3, 7, 8, 9, 15, 16, 17, 31, 33, 63, 64, 65, 200]) {
                for (const offset of [0, 1, 3]) {
                    const buffer = new ArrayBuffer((length + offset + 2) * {{type}}.BYTES_PER_ELEMENT);
                    const a = new {{type}}(buffer, offset * {{type}}.BYTES_PER_ELEMENT, length);
                    const around = new {{type}}(buffer);
                    for (const filler of values.slice(1, 3)) {
                        for (const value of [...values, ...absentValues]) {
                            for (const position of [0, 1, length >> 1, length - 2, length - 1]) {
                                // The elements around the view must not be found
                                around.fill(typeof value === typeof zero ? value : zero);
                                a.fill(filler);
                                if (position >= 0 && position < length && typeof value === typeof zero) a[position] = value;
                                const elements = [...a];
                                for (const from of [undefined, 0, 1, position, position + 1, -1, -position, 1e9, -1e9]) {
                                    const start = from === undefined ? [] : [from];
                                    if (a.indexOf(value, ...start) !== elements.indexOf(value, ...start)) errors.push(['indexOf', length, offset, String(value), from]);
                                    if (a.includes(value, ...start) !== elements.includes(value, ...start)) errors.push(['includes', length, offset, String(value), from]);
                                    if (a.lastIndexOf(value, ...start) !== elements.lastIndexOf(value, ...start)) errors.push(['lastIndexOf', length, offset, String(value), from]);
                                }
                            }
                        }
                    }

                    for (let i = 0; i < length; i++) a[i] = values[(i * 7 + 3) % values.length];
                    const elements = [...a];
                    const [before, after] = [around.slice(0, offset), around.slice(offset + length)];
                    if (!same([...a.toReversed()], elements.toReversed()) || !same([...a], elements)) errors.push(['toReversed', length, offset]);
                    if (length > 0 && !same([...a.with(length >> 1, values[1])], elements.with(length >> 1, values[1]))) errors.push(['with', length, offset]);
                    if (a.reverse() !== a || !same([...a], elements.reverse())) errors.push(['reverse', length, offset]);
                    a.fill(values.at(-1), 1, -1);
                    if (!same([...a], elements.fill(values.at(-1), 1, -1))) errors.push(['fill', length, offset]);
                    if (!same(before, around.slice(0, offset)) || !same(after, around.slice(offset + length))) errors.push(['bounds', length, offset]);
                }
            }

            errors.slice(0, 10).join('; ');
            """);
        Assert.Equal("", result.AsString());
    }

    // The conversions of the arguments shrink the buffer of a length-tracking array, or a growable shared buffer grows
    [Theory]
    [InlineData("a.indexOf(0, { valueOf() { b.resize(4); return 5; } })", "-1")]
    [InlineData("a.indexOf(0, { valueOf() { b.resize(4); return 3; } })", "3")]
    [InlineData("a.lastIndexOf(0, { valueOf() { b.resize(4); return 7; } })", "3")]
    [InlineData("a.includes(undefined, { valueOf() { b.resize(4); return 7; } })", "true")]
    [InlineData("a.includes(undefined, { valueOf() { b.resize(4); return 8; } })", "false")]
    [InlineData("a.includes(undefined, { valueOf() { b.resize(16); return 0; } })", "false")]
    [InlineData("a.indexOf(0, { valueOf() { b.resize(16); return 8; } })", "-1")]
    [InlineData("a.includes(0, { valueOf() { b.transfer(); return 0; } })", "false")]
    [InlineData("a.includes(undefined, { valueOf() { b.transfer(); return 0; } })", "true")]
    [InlineData("a.with(1, { valueOf() { b.resize(4); return 9; } }).join()", "0,9,0,0,0,0,0,0")]
    [InlineData("try { a.with(5, { valueOf() { b.resize(4); return 9; } }) } catch (e) { e.name }", "RangeError")]
    [InlineData("new Float32Array(b).with(0, { valueOf() { b.resize(4); return 9; } }).join()", "9,NaN")]
    [InlineData("try { new BigInt64Array(b).with(0, { valueOf() { b.resize(4); return 9n; } }) } catch (e) { e.name }", "RangeError")]
    [InlineData("try { b.resize(16); new BigInt64Array(b).with(0, { valueOf() { b.resize(8); return 9n; } }) } catch (e) { e.name }", "TypeError")]
    [InlineData("var s = new SharedArrayBuffer(4, { maxByteLength: 8 }), t = new Uint8Array(s); [t.indexOf(0, { valueOf() { s.grow(8); return 4; } }), t.indexOf(0, 4), t.includes(1), t.reverse().length].join()", "-1,4,false,8")]
    [InlineData("var r = a.with(10, { valueOf() { b.resize(12); return 9; } }); [r.length, r.join(''), a.length].join()", "8,00000000,12")]
    [InlineData("b.resize(0); [a.with(0, { valueOf() { b.resize(8); return 9; } }).length, a.length].join()", "0,8")]
    [InlineData("a.with(7, { valueOf() { b.resize(12); return 9; } }).join('')", "00000009")]
    public void TypedArray_ResizedWhileTheArgumentsAreConverted(string code, string expected)
    {
        using var engine = new JsEngine();
        var realm = engine.CreateRealm();
        realm.Execute("var b = new ArrayBuffer(8, { maxByteLength: 16 }), a = new Uint8Array(b);");
        Assert.Equal(expected, realm.Execute($"String(eval({System.Text.Json.JsonSerializer.Serialize(code)}))").AsString());
    }

    // The binary data built-ins are created when they are first needed: by a global, or by another built-in
    [Theory]
    [InlineData("var d = Object.getOwnPropertyDescriptor(globalThis, 'Uint8Array'); [typeof d.value, d.writable, d.enumerable, d.configurable, d.value.name].join()", "function,true,false,true,Uint8Array")]
    [InlineData("var names = Object.getOwnPropertyNames(globalThis); [names.indexOf('ArrayBuffer') < names.indexOf('SharedArrayBuffer'), names.indexOf('DataView') < names.indexOf('Int8Array'), names.indexOf('Float64Array') < names.indexOf('Atomics'), names.indexOf('Atomics') > 0].join()", "true,true,true,true")]
    [InlineData("delete globalThis.ArrayBuffer; new Uint8Array(2).buffer.constructor.name", "ArrayBuffer")]
    [InlineData("Object.getPrototypeOf(Float64Array) === Object.getPrototypeOf(Int8Array) && Object.getPrototypeOf(Int8Array.prototype) === Object.getPrototypeOf(Float64Array.prototype)", "true")]
    [InlineData("typeof Atomics.add + '|' + new DataView(new ArrayBuffer(4)).byteLength", "function|4")]
    public void LazyBinaryData(string code, string expected)
    {
        using var engine = new JsEngine();
        var realm = engine.CreateRealm();
        var result = realm.Execute(code);
        using var scope = engine.Enter();
        Assert.Equal(expected, JsOperations.ToString(result));
    }

    // RevalidateAtomicAccess: the conversion of the arguments shrinks the buffer, and the element is not completely in it
    // anymore (the length of the buffer is not a multiple of the element size)
    [Theory]
    [InlineData("Atomics.add(ta, 1, shrink)")]
    [InlineData("Atomics.and(ta, 1, shrink)")]
    [InlineData("Atomics.exchange(ta, 1, shrink)")]
    [InlineData("Atomics.or(ta, 1, shrink)")]
    [InlineData("Atomics.sub(ta, 1, shrink)")]
    [InlineData("Atomics.xor(ta, 1, shrink)")]
    [InlineData("Atomics.store(ta, 1, shrink)")]
    [InlineData("Atomics.compareExchange(ta, 1, shrink, 0)")]
    [InlineData("Atomics.compareExchange(ta, 1, 0, shrink)")]
    [InlineData("Atomics.load(ta, shrink)")]
    public void Atomics_BufferShrunkByTheConversionOfTheArguments(string code)
    {
        using var engine = new JsEngine();
        var result = engine.CreateRealm().Execute($$"""
            const run = (type, elementSize, value) => (...sizes) => sizes.map(size => {
              const buffer = new ArrayBuffer(elementSize * 2, { maxByteLength: elementSize * 2 });
              const ta = new type(buffer);
              const shrink = { valueOf() { buffer.resize(size); return value; } };
              try { {{code}}; return 'no error'; } catch (e) { return e.name; }
            }).join();
            [run(Int32Array, 4, 1)(8, 7, 6, 5, 4, 0), run(Int16Array, 2, 1)(4, 3, 2)].join(' ')
            """);
        Assert.Equal("no error,RangeError,RangeError,RangeError,RangeError,RangeError no error,RangeError,RangeError", result.AsString());
    }

    // ------------------------------------------------------------------------------------------------------------------
    // ArrayBuffer
    // ------------------------------------------------------------------------------------------------------------------

    // The interpreter reads the length without calling the getter: only when it is the getter of %TypedArray%.prototype
    [Theory]
    [InlineData("const a = new Int8Array(3); return [run(a), run(a)]", "3,3")]
    [InlineData("const a = new Int8Array(3); const r = [run(a)]; a.buffer.transfer(); r.push(run(a)); return r", "3,0")]
    [InlineData("const b = new ArrayBuffer(4, { maxByteLength: 8 }), a = new Int16Array(b); const r = [run(a)]; b.resize(7); r.push(run(a)); b.resize(8); r.push(run(a)); return r", "2,3,4")]
    [InlineData("const b = new ArrayBuffer(8, { maxByteLength: 8 }), a = new Int8Array(b, 4, 4); const r = [run(a)]; b.resize(6); r.push(run(a)); b.resize(8); r.push(run(a)); return r", "4,0,4")]
    [InlineData("class A extends Uint8Array { get length() { return 'own ' + super.length; } } return [run(new A(2)), run(new A(2)), run(new Uint8Array(5))]", "own 2,own 2,5")]
    [InlineData("const a = new Int8Array(3); Object.defineProperty(a, 'length', { value: 9 }); return [run(new Int8Array(3)), run(a)]", "3,9")]
    [InlineData("const p = Object.getPrototypeOf(Int8Array.prototype), a = new Int8Array(3); const r = [run(a)]; Object.defineProperty(p, 'length', { get() { return 'new'; } }); r.push(run(a)); return r", "3,new")]
    [InlineData("const o = Object.create(new Int8Array(3)); return [run(new Int8Array(1)), run(o)]", "TypeError")]
    [InlineData("return [run(new Int8Array(1)), run(Int8Array.prototype)]", "TypeError")]
    public void TypedArrayLength(string code, string expected)
    {
        using var engine = new JsEngine();
        var realm = engine.CreateRealm();
        Assert.Equal(expected, realm.Execute("function run(a) { let r; for (let i = 0; i < 5; i++) r = a.length; return r; } (() => { try { return (() => { " + code + " })().join(); } catch (e) { return e.name; } })()").AsString());
    }

    [Fact]
    public void ArrayBuffer_Constructor()
    {
        using var context = new FundamentalsTestContext();
        var constructor = context.Global("ArrayBuffer");
        Assert.Equal(1, Get(constructor, "length").AsNumber());
        context.AssertThrows(ErrorType.TypeError, () => constructor.Call(JsValue.Undefined, [8]));
        context.AssertThrows(ErrorType.RangeError, () => New(context, "ArrayBuffer", -1));

        // Allocation failures are RangeErrors
        context.AssertThrows(ErrorType.RangeError, () => New(context, "ArrayBuffer", 9007199254740991));
        context.AssertThrows(ErrorType.RangeError, () => New(context, "ArrayBuffer", 9007199254740992));
        context.AssertThrows(ErrorType.RangeError, () => New(context, "ArrayBuffer", 0, Options(context, "maxByteLength", 9007199254740992)));
        context.AssertThrows(ErrorType.RangeError, () => New(context, "ArrayBuffer", 10, Options(context, "maxByteLength", 5)));

        var buffer = New(context, "ArrayBuffer", 8);
        Assert.Equal(8, Get(buffer, "byteLength").AsNumber());
        Assert.Equal(8, Get(buffer, "maxByteLength").AsNumber());
        Assert.False(Get(buffer, "resizable").AsBoolean());
        Assert.False(Get(buffer, "detached").AsBoolean());
        Assert.Equal("[object ArrayBuffer]", context.CallPrototypeMethod("Object", "toString", buffer).AsString());
        Assert.True(Call(constructor, "isView", New(context, "Uint8Array", 1)).AsBoolean());
        Assert.False(Call(constructor, "isView", buffer).AsBoolean());
        Assert.Same(constructor, Get(constructor, WellKnownSymbols.Species).AsObject());

        // Byte length getters reject a SharedArrayBuffer
        var shared = New(context, "SharedArrayBuffer", 8);
        var byteLengthGetter = context.Intrinsics.ArrayBufferPrototype.GetOwnProperty("byteLength", out var descriptor) ? descriptor.Get : default;
        Assert.Equal("get byteLength", Get(byteLengthGetter, "name").AsString());
        context.AssertThrows(ErrorType.TypeError, () => JsOperations.Call(byteLengthGetter, shared, []));
    }

    [Fact]
    public void ArrayBuffer_Resize()
    {
        using var context = new FundamentalsTestContext();
        var buffer = New(context, "ArrayBuffer", 4, Options(context, "maxByteLength", 16));
        Assert.True(Get(buffer, "resizable").AsBoolean());
        Assert.Equal(16, Get(buffer, "maxByteLength").AsNumber());

        var view = New(context, "Uint8Array", buffer);
        Assert.True(JsBinaryData.IsResizable(buffer));
        Assert.True(JsBinaryData.IsResizable(view));
        Assert.False(JsBinaryData.IsResizable(New(context, "ArrayBuffer", 4)));
        Call(view, "fill", 7);
        Call(buffer, "resize", 2);
        Assert.Equal(2, Get(view, "length").AsNumber());
        Call(buffer, "resize", 12);
        Assert.Equal([7, 7, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0], Numbers(view));
        context.AssertThrows(ErrorType.RangeError, () => Call(buffer, "resize", 17));
        context.AssertThrows(ErrorType.TypeError, () => Call(New(context, "ArrayBuffer", 4), "resize", 2));
    }

    [Fact]
    public void ArrayBuffer_Slice()
    {
        using var context = new FundamentalsTestContext();
        var buffer = New(context, "ArrayBuffer", 8);
        var bytes = New(context, "Uint8Array", buffer);
        for (var i = 0; i < 8; i++)
        {
            bytes.Set(new PropertyKey((uint)i), i, throwOnFailure: true);
        }

        var slice = Call(buffer, "slice", 2, -2).AsObject();
        Assert.Equal(4, Get(slice, "byteLength").AsNumber());
        Assert.Equal([2, 3, 4, 5], Numbers(New(context, "Uint8Array", slice)));

        // The species constructor must return a new, large enough ArrayBuffer
        var constructor = context.NewObject();
        var species = context.Function((_, _) => buffer, isConstructor: true);
        constructor.CreateDataPropertyOrThrow(WellKnownSymbols.Species, species);
        buffer.CreateDataPropertyOrThrow("constructor", constructor);
        context.AssertThrows(ErrorType.TypeError, () => Call(buffer, "slice", 0));
    }

    [Fact]
    public void ArrayBuffer_TransferAndDetach()
    {
        using var context = new FundamentalsTestContext();
        var buffer = New(context, "ArrayBuffer", 4, Options(context, "maxByteLength", 8));
        var view = New(context, "Uint8Array", buffer);
        Call(view, "fill", 1);

        var transferred = Call(buffer, "transfer", 6).AsObject();
        Assert.True(Get(buffer, "detached").AsBoolean());
        Assert.Equal(0, Get(buffer, "byteLength").AsNumber());
        Assert.Equal(0, Get(view, "length").AsNumber());
        Assert.True(Get(transferred, "resizable").AsBoolean());
        Assert.Equal([1, 1, 1, 1, 0, 0], Numbers(New(context, "Uint8Array", transferred)));
        context.AssertThrows(ErrorType.TypeError, () => Call(buffer, "transfer"));
        context.AssertThrows(ErrorType.TypeError, () => Call(buffer, "slice"));

        var fixedLength = Call(transferred, "transferToFixedLength", 2).AsObject();
        Assert.False(Get(fixedLength, "resizable").AsBoolean());
        Assert.Equal([1, 1], Numbers(New(context, "Uint8Array", fixedLength)));

        // transfer preserves the resizability: a length above the maximum is a RangeError, before detaching
        var resizable = New(context, "ArrayBuffer", 4, Options(context, "maxByteLength", 8));
        context.AssertThrows(ErrorType.RangeError, () => Call(resizable, "transfer", 9));
        Assert.False(Get(resizable, "detached").AsBoolean());

        // DetachArrayBuffer with a key
        var arrayBuffer = (JsArrayBuffer)New(context, "ArrayBuffer", 4);
        var key = context.NewObject();
        arrayBuffer.DetachKey = key;
        context.AssertThrows(ErrorType.TypeError, () => arrayBuffer.Detach());
        context.AssertThrows(ErrorType.TypeError, () => Call(arrayBuffer, "transfer"));
        arrayBuffer.Detach(key);
        Assert.True(arrayBuffer.IsDetached);
    }

    [Fact]
    public void ArrayBuffer_Immutable()
    {
        using var context = new FundamentalsTestContext();
        var buffer = New(context, "ArrayBuffer", 4, Options(context, "maxByteLength", 8));
        Call(New(context, "Uint8Array", buffer), "set", context.NewArray(1, 2, 3, 4));
        Assert.False(Get(buffer, "immutable").AsBoolean());

        var immutable = (JsArrayBuffer)Call(buffer, "transferToImmutable").AsObject();
        Assert.True(Get(buffer, "detached").AsBoolean());
        Assert.True(Get(immutable, "immutable").AsBoolean());
        Assert.False(Get(immutable, "resizable").AsBoolean());
        Assert.Equal(4, Get(immutable, "byteLength").AsNumber());

        // The elements are neither writable nor configurable: the assignments fail, and the methods that write throw
        var view = New(context, "Uint8Array", immutable);
        Assert.True(view.GetOwnProperty(new PropertyKey(0u), out var descriptor));
        Assert.False(descriptor.Writable);
        Assert.False(descriptor.Configurable);
        Assert.False(view.Set(new PropertyKey(0u), 9, view));
        context.AssertThrows(ErrorType.TypeError, () => view.Set(new PropertyKey(0u), 9, throwOnFailure: true));
        context.AssertThrows(ErrorType.TypeError, () => Call(view, "fill", 0));
        context.AssertThrows(ErrorType.TypeError, () => Call(view, "set", context.NewArray(0)));
        context.AssertThrows(ErrorType.TypeError, () => Call(New(context, "DataView", immutable), "setUint8", 0, 0));
        context.AssertThrows(ErrorType.TypeError, () => Call(context.Global("Atomics"), "store", view, 0, 0));
        context.AssertThrows(ErrorType.TypeError, () => Call(immutable, "transfer"));
        context.AssertThrows(ErrorType.TypeError, () => Call(immutable, "resize", 2));
        context.AssertThrows(ErrorType.TypeError, () => immutable.Detach());
        Assert.Equal([1, 2, 3, 4], Numbers(view));

        // A frozen view of an immutable buffer
        Call(context.Global("Object"), "freeze", view);
        Assert.True(Call(context.Global("Object"), "isFrozen", view).AsBoolean());

        // sliceToImmutable copies a range to a new immutable buffer; slice copies to a mutable one
        var slice = Call(immutable, "sliceToImmutable", 1, 3).AsObject();
        Assert.True(Get(slice, "immutable").AsBoolean());
        Assert.Equal([2, 3], Numbers(New(context, "Uint8Array", slice)));
        var mutable = Call(immutable, "slice", 1).AsObject();
        Assert.False(Get(mutable, "immutable").AsBoolean());
        Assert.Equal([2, 3, 4], Numbers(New(context, "Uint8Array", mutable)));
    }

    [Fact]
    public void ArrayBuffer_ExternalMemory()
    {
        using var context = new FundamentalsTestContext();
        var memory = new byte[] { 1, 2, 3, 4 };
        var key = context.NewObject();
        var buffer = JsArrayBuffer.CreateExternal(context.Realm, memory, key);
        var view = New(context, "Uint8Array", buffer);
        Assert.Equal([1, 2, 3, 4], Numbers(view));
        view.Set(new PropertyKey(0u), 42, throwOnFailure: true);
        Assert.Equal(42, memory[0]);
        Assert.HasCount(4, buffer.GetSpan().ToArray());
        Assert.True(BinaryDataOperations.TryGetBufferSourceSpan(New(context, "DataView", buffer, 1, 2), out var bytes));
        Assert.Equal([2, 3], bytes.ToArray());
        Assert.True(BinaryDataOperations.TryGetBufferSourceSpan(Call(view, "subarray", 3), out bytes));
        Assert.Equal([4], bytes.ToArray());
        Assert.False(BinaryDataOperations.TryGetBufferSourceSpan(context.NewObject(), out _));
        context.AssertThrows(ErrorType.TypeError, () => Call(buffer, "transfer"));
        buffer.Detach(key);
        Assert.Equal(0, Get(view, "length").AsNumber());
    }

    // ------------------------------------------------------------------------------------------------------------------
    // SharedArrayBuffer
    // ------------------------------------------------------------------------------------------------------------------

    [Fact]
    public void SharedArrayBuffer_Grow()
    {
        using var context = new FundamentalsTestContext();
        var buffer = New(context, "SharedArrayBuffer", 4, Options(context, "maxByteLength", 16));
        Assert.True(Get(buffer, "growable").AsBoolean());
        Assert.Equal(16, Get(buffer, "maxByteLength").AsNumber());
        Assert.Equal("[object SharedArrayBuffer]", context.CallPrototypeMethod("Object", "toString", buffer).AsString());

        var view = New(context, "Int32Array", buffer);
        Assert.True(JsBinaryData.IsResizable(view));
        Assert.True(JsBinaryData.IsResizable(New(context, "DataView", buffer)));
        Assert.False(JsBinaryData.IsResizable(New(context, "SharedArrayBuffer", 4)));
        Assert.Equal(1, Get(view, "length").AsNumber());
        Call(buffer, "grow", 12);
        Assert.Equal(12, Get(buffer, "byteLength").AsNumber());
        Assert.Equal(3, Get(view, "length").AsNumber());
        Call(buffer, "grow", 12);
        context.AssertThrows(ErrorType.RangeError, () => Call(buffer, "grow", 8));
        context.AssertThrows(ErrorType.RangeError, () => Call(buffer, "grow", 17));
        context.AssertThrows(ErrorType.TypeError, () => Call(New(context, "SharedArrayBuffer", 4), "grow", 8));

        var slice = Call(buffer, "slice", 4).AsObject();
        Assert.Equal(8, Get(slice, "byteLength").AsNumber());
        Assert.False(Get(slice, "growable").AsBoolean());

        context.AssertThrows(ErrorType.TypeError, () => ((JsArrayBuffer)buffer).Detach());
    }

    [Fact]
    public void SharedArrayBuffer_SharedBetweenEngines()
    {
        using var context = new FundamentalsTestContext();
        var buffer = (JsArrayBuffer)New(context, "SharedArrayBuffer", 16);
        var block = buffer.SharedBlock!;
        var view = New(context, "Int32Array", buffer);

        var thread = new Thread(() =>
        {
            using var other = new FundamentalsTestContext();
            var otherBuffer = JsArrayBuffer.CreateShared(other.Realm, block);
            var otherView = New(other, "Int32Array", otherBuffer);
            for (var i = 0; i < 1000; i++)
            {
                other.CallStatic("Atomics", "add", otherView, 0, 1);
            }
        });
        thread.Start();
        for (var i = 0; i < 1000; i++)
        {
            context.CallStatic("Atomics", "add", view, 0, 1);
        }

        thread.Join();
        Assert.Equal(2000, context.CallStatic("Atomics", "load", view, 0).AsNumber());
    }

    [Fact]
    public void SharedDataBlock_WaitersOfAnotherRuntime()
    {
        #region JsSharedDataBlock_Waiters
        // Atomics.wait, Atomics.waitAsync and Atomics.notify use the waiters of the runtime that shares the memory
        var block = JsSharedDataBlock.TryCreate(16, maxByteLength: 32)!;
        var waiters = new RecordingWaiters();
        block.Waiters = waiters;

        using var engine = new JsEngine();
        var realm = engine.CreateRealm();
        using (engine.Enter())
        {
            realm.GlobalObject.SetProperty("sab", realm.CreateSharedArrayBuffer(block));
        }

        realm.Execute("""
            const i32 = new Int32Array(sab);
            i32[1] = 5;
            var results = [Atomics.notify(i32, 1), Atomics.notify(i32, 2, 3), Atomics.wait(i32, 1, 5, 20), Atomics.wait(i32, 1, 6), Atomics.wait(i32, 1, 5, 0), Atomics.wait(new BigInt64Array(sab), 1, 0n)];
            const { async, value } = Atomics.waitAsync(i32, 3, 0, 100);
            value.then(result => results.push(async, result));
            """);
        engine.RunJobs();

        Assert.Equal("2,2,ok,not-equal,timed-out,ok,true,ok", realm.Evaluate("results.join()").ToString());
        Assert.Equal(["notify 4 2147483647", "notify 8 3", "wait 4 5 4 20", "wait 8 0 8 -", "waitAsync 12 0 4 100"], waiters.Calls);
        #endregion

        waiters.RefuseAsyncWaits = true;
        Assert.Equal("RangeError", realm.Evaluate("try { Atomics.waitAsync(i32, 3, 0); 'no error' } catch (e) { e.name }").ToString());
        Assert.False(waiters.LastAsyncWaitToken.IsCancellationRequested);
        engine.Dispose();
        Assert.True(waiters.LastAsyncWaitToken.IsCancellationRequested);
    }

    // A maximum byte length large enough for TryCreateReserved to reserve virtual memory (it allocates a smaller block as TryCreate does)
    private const int ReservedMaxByteLength = 4 * 1024 * 1024;

    private static JsSharedDataBlock CreateBlock(bool reserved, int byteLength, int maxByteLength) => (reserved ? JsSharedDataBlock.TryCreateReserved(byteLength, maxByteLength) : JsSharedDataBlock.TryCreate(byteLength, maxByteLength))!;

    [Theory]
    [InlineData(false, 32)]
    [InlineData(true, ReservedMaxByteLength)]
    public void SharedDataBlock_GetReferenceChecksTheWholeRange(bool reserved, int maxByteLength)
    {
        var block = CreateBlock(reserved, 16, maxByteLength);
        block.GetReference(8, 8) = 1;
        Assert.Equal(1, block.GetSpan()[8]);
        Assert.Equal(1, ++block.GetReference(15));

        Assert.Throws<ArgumentOutOfRangeException>("byteIndex", () => block.GetReference(9, 8));
        Assert.Throws<ArgumentOutOfRangeException>("byteIndex", () => block.GetReference(16, 1));
        Assert.Throws<ArgumentOutOfRangeException>("byteIndex", () => block.GetReference(-1, 1));
        Assert.Throws<ArgumentOutOfRangeException>("byteCount", () => block.GetReference(0, 0));

        Assert.True(block.TryGrow(24));
        block.GetReference(16, 8) = 3;
        Assert.Equal(3, block.GetSpan()[16]);

        Assert.True(block.TryGrow(maxByteLength));
        block.GetReference(maxByteLength - 8, 8) = 4;
        Assert.Equal(4, block.GetSpan()[^8]);
        Assert.Throws<ArgumentOutOfRangeException>("byteIndex", () => block.GetReference(maxByteLength - 7, 8));
    }

    [Theory]
    [InlineData(false, 32)]
    [InlineData(true, ReservedMaxByteLength)]
    public void SharedDataBlock_TryGrowByReturnsThePreviousLength(bool reserved, int maxByteLength)
    {
        var block = CreateBlock(reserved, 8, maxByteLength);
        block.GetSpan().Fill(0xFF);

        Assert.True(block.TryGrowBy(8, out var previous));
        Assert.Equal(8, previous);
        Assert.Equal(16, block.ByteLength);
        Assert.Equal(0, block.GetSpan()[8]);

        Assert.True(block.TryGrowBy(0, out previous));
        Assert.Equal(16, previous);
        Assert.False(block.TryGrowBy(maxByteLength - 15, out previous));
        Assert.Equal(16, previous);
        Assert.False(block.TryGrowBy(-1, out _));
        Assert.Equal(16, block.ByteLength);
        Assert.False(block.TryGrow(15));
        Assert.False(block.TryGrow(maxByteLength + 1));
        Assert.True(block.TryGrow(16));
        Assert.Equal(16, block.ByteLength);

        var fixedLength = JsSharedDataBlock.TryCreate(8, maxByteLength: null)!;
        Assert.False(fixedLength.TryGrowBy(1, out previous));
        Assert.Equal(8, previous);
        Assert.True(fixedLength.TryGrowBy(0, out _));
        Assert.False(fixedLength.TryGrow(9));
    }

    [Theory]
    [InlineData(false, 1)]
    [InlineData(true, 4093)] // Not a multiple of the page size: the grows of the threads share pages
    public void SharedDataBlock_ConcurrentTryGrowByAddsEveryDelta(bool reserved, int delta)
    {
        const int ThreadCount = 8;
        const int GrowsPerThread = 64;
        var block = CreateBlock(reserved, 0, ThreadCount * GrowsPerThread * delta);
        var previousLengths = new int[ThreadCount * GrowsPerThread];
        var nonZeroGrows = 0;
        using var start = new Barrier(ThreadCount);
        var threads = new Thread[ThreadCount];
        for (var t = 0; t < ThreadCount; t++)
        {
            var threadIndex = t;
            threads[t] = new Thread(() =>
            {
                start.SignalAndWait();
                for (var i = 0; i < GrowsPerThread; i++)
                {
                    if (block.TryGrowBy(delta, out var previous))
                    {
                        previousLengths[(threadIndex * GrowsPerThread) + i] = previous;

                        // The new bytes are zeroed and usable as soon as the block grew, and the later grows do not clear them (an
                        // assertion that fails on the thread would stop the test process: the result is checked after the threads)
                        if (block.GetSpan().Slice(previous, delta).IndexOfAnyExcept((byte)0) >= 0)
                        {
                            Interlocked.Increment(ref nonZeroGrows);
                        }

                        block.GetSpan().Slice(previous, delta).Fill((byte)(threadIndex + 1));
                    }
                    else
                    {
                        previousLengths[(threadIndex * GrowsPerThread) + i] = -1;
                    }
                }
            });
            threads[t].Start();
        }

        foreach (var thread in threads)
        {
            thread.Join();
        }

        // Each call grows the block by its own delta: no growth is lost, and each call returns a distinct previous length
        Assert.Equal(0, nonZeroGrows);
        Assert.Equal(ThreadCount * GrowsPerThread * delta, block.ByteLength);
        Assert.Equal(Enumerable.Range(0, ThreadCount * GrowsPerThread).Select(i => i * delta).ToArray(), previousLengths.Order().ToArray());
        Assert.False(block.TryGrowBy(1, out _));
        for (var i = 0; i < previousLengths.Length; i++)
        {
            Assert.Equal(-1, block.GetSpan().Slice(previousLengths[i], delta).IndexOfAnyExcept((byte)((i / GrowsPerThread) + 1)));
        }
    }

    [Fact]
    public void SharedDataBlock_ReservedBlockCommitsItsMemoryAsItGrows()
    {
        var block = JsSharedDataBlock.TryCreateReserved(10, ReservedMaxByteLength)!;
        var address = block.Address;
        Assert.Equal(0, address % 16);
        Assert.Equal(ReservedMaxByteLength, block.MaxByteLength);
        Assert.True(block.IsGrowable);
        Assert.Equal(-1, block.GetSpan().IndexOfAnyExcept((byte)0));
        block.GetSpan().Fill(0xA5);

        // The grows end inside a page, on a page boundary, and across several pages
        foreach (var newByteLength in new[] { 11, 4095, 4096, 4097, 3 * 65536 + 5, 1024 * 1024 + 3, ReservedMaxByteLength })
        {
            var previous = block.ByteLength;
            Assert.True(block.TryGrow(newByteLength));
            Assert.Equal(address, block.Address);
            var span = block.GetSpan();
            Assert.Equal(newByteLength, block.ByteLength);
            Assert.Equal(-1, span[..previous].IndexOfAnyExcept((byte)0xA5));
            Assert.Equal(-1, span[previous..].IndexOfAnyExcept((byte)0));
            span.Fill(0xA5);
        }

        Assert.False(block.TryGrow(ReservedMaxByteLength + 1));
        Assert.False(block.TryGrowBy(1, out var previousByteLength));
        Assert.Equal(ReservedMaxByteLength, previousByteLength);
    }

    [Fact]
    public void SharedDataBlock_ReservedBlockValidatesItsLengths()
    {
        Assert.Null(JsSharedDataBlock.TryCreateReserved(-1, ReservedMaxByteLength));
        Assert.Null(JsSharedDataBlock.TryCreateReserved(ReservedMaxByteLength + 1, ReservedMaxByteLength));
        Assert.Null(JsSharedDataBlock.TryCreateReserved(0, -1));
        Assert.Null(JsSharedDataBlock.TryCreateReserved(0, int.MaxValue));

        // A small maximum is allocated as TryCreate does
        var small = JsSharedDataBlock.TryCreateReserved(4, 8)!;
        Assert.Equal(0, small.Address % 16);
        Assert.True(small.TryGrow(8));
        Assert.Equal(new byte[8], small.GetSpan().ToArray());

        // The maximum byte length of a SharedArrayBuffer is reserved, not allocated
        var large = JsSharedDataBlock.TryCreateReserved(1, 1024 * 1024 * 1024)!;
        Assert.True(large.TryGrowBy(65536, out _));
        large.GetSpan().Fill(1);
        Assert.Equal(65537, large.GetMemory().Length);
    }

    [Fact]
    public void SharedDataBlock_ReservedMemoryKeepsTheBlockAlive()
    {
        var memory = CreateReservedBlockMemory(out var blockReference);
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        Assert.True(blockReference.TryGetTarget(out var block));

        // A memory created before the block grew keeps its length, and reads the bytes of the block
        Assert.True(block.TryGrow(2 * 65536));
        Assert.Equal(65536, memory.Length);
        Assert.Equal(-1, memory.Span.IndexOfAnyExcept((byte)7));
        Assert.Equal(2 * 65536, block.GetMemory().Length);
        Assert.Equal(-1, block.GetMemory().Span[65536..].IndexOfAnyExcept((byte)0));
        using (memory[16..].Pin())
        {
            Assert.Equal(7, block.GetSpan()[16]);
        }

        GC.KeepAlive(block);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static Memory<byte> CreateReservedBlockMemory(out WeakReference<JsSharedDataBlock> blockReference)
    {
        var block = JsSharedDataBlock.TryCreateReserved(65536, ReservedMaxByteLength)!;
        block.GetSpan().Fill(7);
        blockReference = new WeakReference<JsSharedDataBlock>(block);
        return block.GetMemory();
    }

    [Fact]
    public void SharedDataBlock_ReservedBlockIsSharedBetweenEngines()
    {
        var block = JsSharedDataBlock.TryCreateReserved(16, ReservedMaxByteLength)!;
        using var context = new FundamentalsTestContext();
        var buffer = JsArrayBuffer.CreateShared(context.Realm, block);
        Assert.True(block.TryGrow(65536 + 16));

        // The engines add to an element of each page of the block, and wait for each other with Atomics.wait and Atomics.notify
        // The engines add to an element of each page of the block, and wait for each other with Atomics.wait and Atomics.notify.
        // The thread records its results: an assertion that fails on the thread would stop the test process.
        string? otherWaitResult = null;
        var thread = new Thread(() =>
        {
            using var other = new FundamentalsTestContext();
            var otherView = New(other, "Int32Array", JsArrayBuffer.CreateShared(other.Realm, block));
            for (var i = 0; i < 1000; i++)
            {
                other.CallStatic("Atomics", "add", otherView, 0, 1);
                other.CallStatic("Atomics", "add", otherView, 65536 / 4, 1);
            }

            other.CallStatic("Atomics", "store", otherView, 2, 1);
            other.CallStatic("Atomics", "notify", otherView, 2);

            // "not-equal" when the other engine stored the value before this one waits
            otherWaitResult = other.CallStatic("Atomics", "wait", otherView, 3, 0, 10_000).ToString();
        });
        thread.Start();
        var view = New(context, "Int32Array", buffer);
        for (var i = 0; i < 1000; i++)
        {
            context.CallStatic("Atomics", "add", view, 0, 1);
            context.CallStatic("Atomics", "add", view, 65536 / 4, 1);
        }

        Assert.NotEqual("timed-out", context.CallStatic("Atomics", "wait", view, 2, 0, 10_000).ToString());
        Assert.Equal(1, context.CallStatic("Atomics", "load", view, 2).AsNumber());
        context.CallStatic("Atomics", "store", view, 3, 1);
        while (thread.IsAlive)
        {
            context.CallStatic("Atomics", "notify", view, 3);
            Thread.Sleep(1);
        }

        thread.Join();
        Assert.Contains(otherWaitResult, ["ok", "not-equal"]);
        Assert.Equal(2000, context.CallStatic("Atomics", "load", view, 0).AsNumber());
        Assert.Equal(2000, context.CallStatic("Atomics", "load", view, 65536 / 4).AsNumber());
        Assert.Equal(2000, BitConverter.ToInt32(block.GetSpan()[65536..]));
        GC.KeepAlive(block);
    }

    [Fact]
    public void SharedDataBlock_ReservedBlockCannotBeDetachedNorTransferred()
    {
        var block = JsSharedDataBlock.TryCreateReserved(8, ReservedMaxByteLength)!;
        using var engine = new JsEngine();
        var realm = engine.CreateRealm();
        using var scope = engine.Enter();
        var sab = realm.CreateSharedArrayBuffer(block);
        realm.GlobalObject.SetProperty("sab", sab);
        realm.GlobalObject.SetProperty("fixed", realm.CreateSharedArrayBuffer(block, 8));
        realm.GlobalObject.SetProperty("growable", realm.CreateGrowableSharedArrayBuffer(block, (_, newByteLength) =>
        {
            if (!block.TryGrow(newByteLength))
                ThrowHelper.ThrowRangeError("The block cannot grow");
        }));

        Assert.Equal("TypeError,TypeError,TypeError,false", realm.Execute("""
            [() => ArrayBuffer.prototype.transfer.call(sab), () => ArrayBuffer.prototype.transferToFixedLength.call(growable), () => ArrayBuffer.prototype.resize.call(growable, 16)]
                .map(f => { try { f(); return 'no error'; } catch (e) { return e.name; } })
                .concat(sab.slice(0, 4) instanceof SharedArrayBuffer && sab.slice(0, 4).growable).join()
            """).ToString());
        Assert.Equal("16,8,16,4194304,RangeError,RangeError", realm.Execute("""
            growable.grow(16);
            [growable.byteLength, fixed.byteLength, sab.byteLength, sab.maxByteLength].concat([4, 4194305].map(n => { try { growable.grow(n); return 'no error'; } catch (e) { return e.name; } })).join()
            """).ToString());
        var exception = Assert.Throws<JsException>(() => ((JsArrayBuffer)sab).Detach());
        Assert.Same(realm.Intrinsics.GetErrorPrototype(ErrorType.TypeError), exception.Value.AsObject().PrototypeSlot);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SharedDataBlock_CountsInTheMemoryLimit(bool reserved)
    {
        const int MemoryLimit = 48 * 1024 * 1024;
        using var engine = new JsEngine(new JsEngineOptions { MemoryLimit = MemoryLimit });
        var realm = engine.CreateRealm();
        JsSharedDataBlock? block = null;
        using (engine.Enter())
        {
            realm.GlobalObject.SetProperty("createBlock", realm.CreateFunction("createBlock", 1, (_, arguments) =>
            {
                block = CreateBlock(reserved, 0, (int)arguments[0].AsNumber());
                return realm.CreateSharedArrayBuffer(block);
            }));
        }

        // A block larger than the limit is not created
        var exception = Assert.Throws<JsTerminationException>(() => realm.Execute("createBlock(64 * 1024 * 1024)"));
        Assert.Equal(JsTerminationReason.MemoryLimit, exception.Reason);
        Assert.Null(block);

        // The maximum byte length of a block counts in the limit of the execution that created it, even when it is reserved
        exception = Assert.Throws<JsTerminationException>(() => realm.Execute("const sab = createBlock(32 * 1024 * 1024); new ArrayBuffer(20 * 1024 * 1024)"));
        Assert.Equal(JsTerminationReason.MemoryLimit, exception.Reason);
        Assert.NotNull(block);
        Assert.Equal(16 * 1024 * 1024, realm.Execute("new ArrayBuffer(16 * 1024 * 1024).byteLength").AsNumber());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SharedDataBlock_CountsInTheMemoryLimitOfTheEnginesOfTheThread(bool reserved)
    {
        // A host function of the outer engine runs another engine, which creates the block: the allocations of the thread
        // count in the limit of the outer engine
        using var inner = new JsEngine();
        var innerRealm = inner.CreateRealm();
        JsSharedDataBlock? block = null;
        using (inner.Enter())
        {
            innerRealm.GlobalObject.SetProperty("createBlock", innerRealm.CreateFunction("createBlock", 1, (_, arguments) =>
            {
                block = CreateBlock(reserved, 0, (int)arguments[0].AsNumber());
                return innerRealm.CreateSharedArrayBuffer(block);
            }));
        }

        using var outer = new JsEngine(new JsEngineOptions { MemoryLimit = 48 * 1024 * 1024 });
        var outerRealm = outer.CreateRealm();
        using (outer.Enter())
        {
            outerRealm.GlobalObject.SetProperty("runInner", outerRealm.CreateFunction("runInner", 0, (_, _) =>
                JsValue.FromNumber(innerRealm.Execute("createBlock(32 * 1024 * 1024).byteLength").AsNumber())));
        }

        var exception = Assert.Throws<JsTerminationException>(() => outerRealm.Execute("runInner(); new ArrayBuffer(20 * 1024 * 1024)"));
        Assert.Equal(JsTerminationReason.MemoryLimit, exception.Reason);
        Assert.NotNull(block);
        Assert.Equal(16 * 1024 * 1024, outerRealm.Execute("new ArrayBuffer(16 * 1024 * 1024).byteLength").AsNumber());
    }

    [Fact]
    public void SharedArrayBuffer_SpanKeepsTheBlockMemoryAlive()
    {
        var span = CreateSharedArrayBufferSpan(1024, out var bufferReference);
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        Assert.False(bufferReference.TryGetTarget(out _));

        // Reuse the memory of any block freed by the collection
        var others = new List<JsSharedDataBlock>();
        for (var i = 0; i < 64; i++)
        {
            var other = JsSharedDataBlock.TryCreate(1024, maxByteLength: null)!;
            other.GetSpan().Fill(0xFF);
            others.Add(other);
        }

        Assert.Equal(Enumerable.Range(0, 1024).Select(i => (byte)i).ToArray(), span.ToArray());

        span.Fill(1);
        foreach (var other in others)
        {
            Assert.Equal(-1, other.GetSpan().IndexOfAnyExcept((byte)0xFF));
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static Span<byte> CreateSharedArrayBufferSpan(int length, out WeakReference<JsObject> bufferReference)
    {
        using var context = new FundamentalsTestContext();
        var buffer = New(context, "SharedArrayBuffer", length);
        var view = New(context, "Uint8Array", buffer);
        for (var i = 0; i < length; i++)
        {
            view.Set(new PropertyKey((uint)i), i, throwOnFailure: true);
        }

        bufferReference = new WeakReference<JsObject>(buffer);
        return JsBinaryData.GetSharedDataBlock(buffer)!.GetSpan();
    }

    // ------------------------------------------------------------------------------------------------------------------
    // DataView
    // ------------------------------------------------------------------------------------------------------------------

    [Fact]
    public void DataView_GetAndSet()
    {
        using var context = new FundamentalsTestContext();
        var buffer = New(context, "ArrayBuffer", 16);
        var view = New(context, "DataView", buffer, 2);
        Assert.Equal(14, Get(view, "byteLength").AsNumber());
        Assert.Equal(2, Get(view, "byteOffset").AsNumber());

        Call(view, "setUint16", 0, 0x1234);
        Assert.Equal(0x1234, Call(view, "getUint16", 0).AsNumber());
        Assert.Equal(0x3412, Call(view, "getUint16", 0, true).AsNumber());
        Assert.Equal(0x12, Call(view, "getUint8", 0).AsNumber());

        Call(view, "setInt32", 4, -2, true);
        Assert.Equal(-2, Call(view, "getInt32", 4, true).AsNumber());
        Assert.Equal(4294967294, Call(view, "getUint32", 4, true).AsNumber());

        Call(view, "setFloat64", 0, Math.PI);
        Assert.Equal(Math.PI, Call(view, "getFloat64", 0).AsNumber());

        Call(view, "setBigInt64", 0, JsValue.FromBigInt(-1));
        Assert.Equal(new BigInteger(ulong.MaxValue), Call(view, "getBigUint64", 0).AsBigInt());
        context.AssertThrows(ErrorType.TypeError, () => Call(view, "setBigInt64", 0, 1));

        Call(view, "setFloat16", 0, 1.5);
        Assert.Equal(1.5, Call(view, "getFloat16", 0).AsNumber());

        context.AssertThrows(ErrorType.RangeError, () => Call(view, "getInt32", 11));
        context.AssertThrows(ErrorType.RangeError, () => Call(view, "getInt8", -1));
        context.AssertThrows(ErrorType.RangeError, () => New(context, "DataView", buffer, 17));
        context.AssertThrows(ErrorType.RangeError, () => New(context, "DataView", buffer, 8, 9));
        context.AssertThrows(ErrorType.TypeError, () => New(context, "DataView", context.NewObject()));

        ((JsArrayBuffer)buffer).Detach();
        context.AssertThrows(ErrorType.TypeError, () => Get(view, "byteLength"));
        context.AssertThrows(ErrorType.TypeError, () => Call(view, "getInt8", 0));
    }

    [Fact]
    public void DataView_LengthTracking()
    {
        using var context = new FundamentalsTestContext();
        var buffer = New(context, "ArrayBuffer", 8, Options(context, "maxByteLength", 16));
        var tracking = New(context, "DataView", buffer, 4);
        var fixedView = New(context, "DataView", buffer, 2, 4);
        Assert.Equal(4, Get(tracking, "byteLength").AsNumber());
        Call(buffer, "resize", 12);
        Assert.Equal(8, Get(tracking, "byteLength").AsNumber());
        Call(buffer, "resize", 5);
        Assert.Equal(1, Get(tracking, "byteLength").AsNumber());
        context.AssertThrows(ErrorType.TypeError, () => Get(fixedView, "byteLength"));
        context.AssertThrows(ErrorType.TypeError, () => Get(fixedView, "byteOffset"));
        Call(buffer, "resize", 3);
        context.AssertThrows(ErrorType.TypeError, () => Get(tracking, "byteLength"));
    }

    // ------------------------------------------------------------------------------------------------------------------
    // Conversions
    // ------------------------------------------------------------------------------------------------------------------

    [Fact]
    public void Conversions()
    {
        using var context = new FundamentalsTestContext();
        Assert.Equal([44, -1, 0, 0, -128], Numbers(New(context, "Int8Array", context.NewArray(300, 255, double.NaN, double.PositiveInfinity, 128))));
        Assert.Equal([2, 4, 0, 255, 0, 1], Numbers(New(context, "Uint8ClampedArray", context.NewArray(2.5, 3.5, -1, 300, double.NaN, 0.5000001))));
        Assert.Equal([4294967295, 0], Numbers(New(context, "Uint32Array", context.NewArray(-1, 4294967296))));
        Assert.Equal([65504, double.PositiveInfinity, 0], Numbers(New(context, "Float16Array", context.NewArray(65504, 65520, 1e-8))));

        // The conversion to binary16 rounds once, from the double (not through a float)
        var value = 1 + Math.Pow(2, -11) + Math.Pow(2, -40);
        Assert.Equal(1.0009765625, Numbers(New(context, "Float16Array", context.NewArray(value)))[0]);
        Assert.Equal(1, Numbers(New(context, "Float16Array", context.NewArray(1 + Math.Pow(2, -11))))[0]);

        var bigints = New(context, "BigInt64Array", context.NewArray(JsValue.FromBigInt(BigInteger.Pow(2, 63)), JsValue.FromBigInt(-1)));
        Assert.Equal(BigInteger.MinusOne * BigInteger.Pow(2, 63), bigints.Get(new PropertyKey(0u)).AsBigInt());
        var unsigned = New(context, "BigUint64Array", bigints);
        Assert.Equal(BigInteger.Pow(2, 63), unsigned.Get(new PropertyKey(0u)).AsBigInt());
        Assert.Equal(new BigInteger(ulong.MaxValue), unsigned.Get(new PropertyKey(1u)).AsBigInt());
        context.AssertThrows(ErrorType.TypeError, () => New(context, "BigInt64Array", context.NewArray(1)));
        context.AssertThrows(ErrorType.SyntaxError, () => New(context, "BigInt64Array", context.NewArray("1.5")));
        context.AssertThrows(ErrorType.TypeError, () => New(context, "Int8Array", bigints));
        Assert.Equal(BigInteger.One, New(context, "BigInt64Array", context.NewArray(true)).Get(new PropertyKey(0u)).AsBigInt());
    }

    // ------------------------------------------------------------------------------------------------------------------
    // TypedArray exotic object
    // ------------------------------------------------------------------------------------------------------------------

    [Fact]
    public void TypedArray_IntegerIndexedExoticObject()
    {
        using var context = new FundamentalsTestContext();
        var array = New(context, "Int16Array", 2);
        Assert.True(array.Set(new PropertyKey(1u), 5, array));
        Assert.Equal(5, array.Get(new PropertyKey(1u)).AsNumber());

        // The canonical numeric strings are not ordinary properties
        foreach (var key in new[] { "-0", "1.5", "Infinity", "-Infinity", "NaN", "-1", "2", "4294967295", "1e+21" })
        {
            Assert.True(array.Set(key, 1, array));
            Assert.True(array.Get(key).IsUndefined, key);
            Assert.False(array.HasProperty(key), key);
            Assert.False(array.DefineOwnProperty(key, PropertyDescriptor.Data(1)), key);
            Assert.True(array.Delete(key), key);
        }

        // The other strings are ordinary properties
        Assert.True(array.Set("1.50", 1, array));
        Assert.Equal(1, array.Get("1.50").AsNumber());
        Assert.True(array.Set("+1", 1, array));
        Assert.Equal(["0", "1", "1.50", "+1"], array.OwnPropertyKeys().Select(k => k.ToString()).ToArray());

        Assert.False(array.Delete(new PropertyKey(0u)));
        Assert.True(array.GetOwnProperty(new PropertyKey(1u), out var descriptor));
        Assert.Equal(PropertyFlags.Default, descriptor.Flags);
        Assert.False(array.DefineOwnProperty(new PropertyKey(0u), PropertyDescriptor.Data(1, PropertyFlags.Writable | PropertyFlags.Enumerable)));
        Assert.True(array.DefineOwnProperty(new PropertyKey(0u), PropertyDescriptor.ValueOnly(9)));
        Assert.Equal(9, array.Get(new PropertyKey(0u)).AsNumber());

        // A set with another receiver on an invalid index succeeds without creating a property
        var receiver = context.NewObject();
        Assert.True(array.Set(new PropertyKey(5u), 1, receiver));
        Assert.False(receiver.HasOwnProperty(new PropertyKey(5u)));
        Assert.True(array.Set(new PropertyKey(0u), 1, receiver));
        Assert.Equal(1, receiver.Get(new PropertyKey(0u)).AsNumber());
        Assert.Equal(9, array.Get(new PropertyKey(0u)).AsNumber());
    }

    [Fact]
    public void TypedArray_Constructors()
    {
        using var context = new FundamentalsTestContext();
        var typedArray = context.Intrinsics.TypedArray;
        Assert.Same(typedArray, context.Global("Int8Array").GetPrototypeOf());
        Assert.Equal(3, Get(context.Global("Float64Array"), "length").AsNumber());
        Assert.Equal(8, Get(context.Global("Float64Array"), "BYTES_PER_ELEMENT").AsNumber());
        Assert.Equal(2, Get(Get(context.Global("Float16Array"), "prototype"), "BYTES_PER_ELEMENT").AsNumber());
        context.AssertThrows(ErrorType.TypeError, () => JsOperations.Construct(typedArray, []));
        context.AssertThrows(ErrorType.TypeError, () => context.Global("Int8Array").Call(JsValue.Undefined, []));
        context.AssertThrows(ErrorType.RangeError, () => New(context, "Int8Array", -1));
        context.AssertThrows(ErrorType.RangeError, () => New(context, "Float64Array", 9007199254740991));

        var buffer = New(context, "ArrayBuffer", 8);
        context.AssertThrows(ErrorType.RangeError, () => New(context, "Int32Array", buffer, 1));
        context.AssertThrows(ErrorType.RangeError, () => New(context, "Int32Array", buffer, 4, 2));
        context.AssertThrows(ErrorType.RangeError, () => New(context, "Int32Array", New(context, "ArrayBuffer", 7)));
        var view = New(context, "Int32Array", buffer, 4);
        Assert.Equal(1, Get(view, "length").AsNumber());
        Assert.Equal(4, Get(view, "byteOffset").AsNumber());
        Assert.Same(buffer, Get(view, "buffer").AsObject());

        var iterable = context.NewIterable(1, 2, 3);
        Assert.Equal([1, 2, 3], Numbers(New(context, "Uint8Array", iterable)));

        var arrayLike = context.NewObject();
        arrayLike.CreateDataPropertyOrThrow("length", 2);
        arrayLike.CreateDataPropertyOrThrow("1", 7);
        Assert.Equal([double.NaN, 7], Numbers(New(context, "Float32Array", arrayLike)));

        var copy = New(context, "Float64Array", New(context, "Int8Array", context.NewArray(-1, 2)));
        Assert.Equal([-1, 2], Numbers(copy));
        Assert.Equal("Float64Array", Get(copy, WellKnownSymbols.ToStringTag).AsString());

        // The prototype comes from newTarget
        var prototype = context.NewObject();
        var newTarget = context.Function((_, _) => JsValue.Undefined, isConstructor: true);
        newTarget.DefineBuiltIn("prototype", prototype);
        Assert.Same(prototype, JsOperations.Construct(context.Global("Int8Array"), [1], newTarget).AsObject().GetPrototypeOf());
    }

    [Fact]
    public void TypedArray_LengthTracking()
    {
        using var context = new FundamentalsTestContext();
        var buffer = New(context, "ArrayBuffer", 8, Options(context, "maxByteLength", 16));
        var tracking = New(context, "Uint16Array", buffer, 2);
        var fixedLength = New(context, "Uint16Array", buffer, 2, 2);
        Assert.Equal(3, Get(tracking, "length").AsNumber());
        Call(buffer, "resize", 11);
        Assert.Equal(4, Get(tracking, "length").AsNumber());
        Assert.Equal(8, Get(tracking, "byteLength").AsNumber());
        Assert.Equal(["0", "1", "2", "3"], tracking.OwnPropertyKeys().Select(k => k.ToString()).ToArray());

        Call(buffer, "resize", 5);
        Assert.Equal(1, Get(tracking, "length").AsNumber());
        Assert.Equal(0, Get(fixedLength, "length").AsNumber());
        Assert.Equal(0, Get(fixedLength, "byteOffset").AsNumber());
        Assert.True(fixedLength.Get(new PropertyKey(0u)).IsUndefined);
        context.AssertThrows(ErrorType.TypeError, () => Call(fixedLength, "fill", 0));

        Call(buffer, "resize", 1);
        Assert.Equal(0, Get(tracking, "length").AsNumber());
        context.AssertThrows(ErrorType.TypeError, () => Call(tracking, "join"));

        // subarray of a length-tracking typed array without end is length-tracking
        Call(buffer, "resize", 8);
        var sub = Call(tracking, "subarray", 1).AsObject();
        Assert.Equal(2, Get(sub, "length").AsNumber());
        Call(buffer, "resize", 12);
        Assert.Equal(4, Get(sub, "length").AsNumber());
    }

    // ------------------------------------------------------------------------------------------------------------------
    // %TypedArray% and %TypedArray%.prototype
    // ------------------------------------------------------------------------------------------------------------------

    [Fact]
    public void TypedArray_FromAndOf()
    {
        using var context = new FundamentalsTestContext();
        var int8 = context.Global("Int8Array");
        var result = Call(int8, "from", context.NewIterable(1, 2), context.Function((thisValue, args) => args[0].AsNumber() * 10)).AsObject();
        Assert.Equal([10, 20], Numbers(result));
        Assert.Equal([1, 2, 3], Numbers(Call(int8, "of", 1, 2, 3).AsObject()));
        context.AssertThrows(ErrorType.TypeError, () => Call(int8, "from", JsValue.Undefined));
        context.AssertThrows(ErrorType.TypeError, () => JsOperations.Call(Get(int8, "of"), context.NewObject(), []));

        // The constructor must create a large enough typed array
        var small = context.Function((_, _) => New(context, "Int8Array", 1), isConstructor: true);
        context.AssertThrows(ErrorType.TypeError, () => JsOperations.Call(Get(int8, "of"), small, [1, 2]));
    }

    [Fact]
    public void TypedArray_Methods()
    {
        using var context = new FundamentalsTestContext();
        var array = New(context, "Int32Array", context.NewArray(1, 2, 3, 4, 5));
        Assert.Equal(5, Call(array, "at", -1).AsNumber());
        Assert.True(Call(array, "at", 5).IsUndefined);
        Assert.Equal("1,2,3,4,5", Call(array, "join").AsString());
        Assert.Equal("1-2-3-4-5", Call(array, "join", "-").AsString());
        Assert.Equal("1,2,3,4,5", Call(array, "toString").AsString());
        Assert.Equal(2, Call(array, "indexOf", 3).AsNumber());
        Assert.Equal(-1, Call(array, "indexOf", 3, 3).AsNumber());
        Assert.Equal(2, Call(array, "lastIndexOf", 3).AsNumber());
        Assert.Equal(-1, Call(array, "lastIndexOf", 3, -4).AsNumber());
        Assert.True(Call(array, "includes", 5).AsBoolean());
        Assert.False(Call(array, "includes", 1, 1).AsBoolean());

        var isEven = context.Function((_, args) => args[0].AsNumber() % 2 == 0);
        Assert.Equal([2, 4], Numbers(Call(array, "filter", isEven).AsObject()));
        Assert.Equal(2, Call(array, "find", isEven).AsNumber());
        Assert.Equal(1, Call(array, "findIndex", isEven).AsNumber());
        Assert.Equal(4, Call(array, "findLast", isEven).AsNumber());
        Assert.Equal(3, Call(array, "findLastIndex", isEven).AsNumber());
        Assert.False(Call(array, "every", isEven).AsBoolean());
        Assert.True(Call(array, "some", isEven).AsBoolean());
        Assert.Equal([2, 4, 6, 8, 10], Numbers(Call(array, "map", context.Function((_, args) => args[0].AsNumber() * 2)).AsObject()));
        Assert.Equal(15, Call(array, "reduce", context.Function((_, args) => args[0].AsNumber() + args[1].AsNumber())).AsNumber());
        Assert.Equal("54321", Call(array, "reduceRight", context.Function((_, args) => JsOperations.ToString(args[0]) + JsOperations.ToString(args[1])), "").AsString());
        context.AssertThrows(ErrorType.TypeError, () => Call(New(context, "Int8Array", 0), "reduce", isEven));

        Assert.Equal([5, 4, 3, 2, 1], Numbers(Call(array, "toReversed").AsObject()));
        Assert.Equal([1, 2, 9, 4, 5], Numbers(Call(array, "with", -3, 9).AsObject()));
        context.AssertThrows(ErrorType.RangeError, () => Call(array, "with", 5, 9));
        Assert.Equal([2, 3], Numbers(Call(array, "slice", 1, 3).AsObject()));
        Assert.Equal([4, 5], Numbers(Call(array, "subarray", -2).AsObject()));

        Call(array, "reverse");
        Assert.Equal([5, 4, 3, 2, 1], Numbers(array));
        Call(array, "fill", 0, 1, -1);
        Assert.Equal([5, 0, 0, 0, 1], Numbers(array));

        var bigints = New(context, "BigInt64Array", 2);
        Call(bigints, "fill", JsValue.FromBigInt(3));
        Assert.Equal(new BigInteger(3), bigints.Get(new PropertyKey(1u)).AsBigInt());
        context.AssertThrows(ErrorType.TypeError, () => Call(bigints, "fill", 3));
    }

    [Fact]
    public void TypedArray_CopyWithin()
    {
        using var context = new FundamentalsTestContext();
        var array = New(context, "Int16Array", context.NewArray(1, 2, 3, 4, 5));
        Call(array, "copyWithin", 1, 0, 3);
        Assert.Equal([1, 1, 2, 3, 5], Numbers(array));
        Call(array, "copyWithin", 0, 2);
        Assert.Equal([2, 3, 5, 3, 5], Numbers(array));
        Call(array, "copyWithin", -1, 0);
        Assert.Equal([2, 3, 5, 3, 2], Numbers(array));
    }

    [Fact]
    public void TypedArray_Set()
    {
        using var context = new FundamentalsTestContext();
        var buffer = New(context, "ArrayBuffer", 8);
        var bytes = New(context, "Uint8Array", buffer);
        Call(bytes, "set", context.NewArray(1, 2, 3, 4, 5, 6, 7, 8));

        // Overlapping source and target of the same type
        Call(bytes, "set", Call(bytes, "subarray", 0, 4), 2);
        Assert.Equal([1, 2, 1, 2, 3, 4, 7, 8], Numbers(bytes));

        // Overlapping source and target of different types
        var shorts = New(context, "Uint16Array", buffer, 0, 2);
        Call(bytes, "set", shorts, 4);
        Assert.Equal([1, 2, 1, 2, 1, 1, 7, 8], Numbers(bytes));

        context.AssertThrows(ErrorType.RangeError, () => Call(bytes, "set", context.NewArray(1), 8));
        context.AssertThrows(ErrorType.RangeError, () => Call(bytes, "set", context.NewArray(), -1));
        context.AssertThrows(ErrorType.RangeError, () => Call(bytes, "set", context.NewArray(), double.PositiveInfinity));
        context.AssertThrows(ErrorType.TypeError, () => Call(bytes, "set", New(context, "BigInt64Array", 1)));
        Call(bytes, "set", context.NewArray(), 8);
    }

    [Fact]
    public void TypedArray_Sort()
    {
        using var context = new FundamentalsTestContext();
        var floats = New(context, "Float64Array", context.NewArray(3, double.NaN, -0.0, 0, -1, double.NegativeInfinity, 0, -0.0));
        Call(floats, "sort");
        var sorted = Numbers(floats);
        Assert.Equal([double.NegativeInfinity, -1, 0, 0, 0, 0, 3, double.NaN], sorted);
        Assert.True(double.IsNegative(sorted[2]) && double.IsNegative(sorted[3]));
        Assert.False(double.IsNegative(sorted[4]) || double.IsNegative(sorted[5]));

        var unsigned = New(context, "BigUint64Array", context.NewArray(JsValue.FromBigInt(ulong.MaxValue), JsValue.FromBigInt(1)));
        Call(unsigned, "sort");
        Assert.Equal(BigInteger.One, unsigned.Get(new PropertyKey(0u)).AsBigInt());

        var ints = New(context, "Int8Array", context.NewArray(5, -3, 1));
        Assert.Equal([-3, 1, 5], Numbers(Call(ints, "toSorted").AsObject()));
        Assert.Equal([5, -3, 1], Numbers(ints));

        // A comparator: the sort is stable
        var descending = context.Function((_, args) => (int)args[1].AsNumber() / 10 - ((int)args[0].AsNumber() / 10));
        var values = New(context, "Int32Array", context.NewArray(11, 21, 12, 22, 13));
        Call(values, "sort", descending);
        Assert.Equal([21, 22, 11, 12, 13], Numbers(values));
        context.AssertThrows(ErrorType.TypeError, () => Call(values, "sort", 1));
    }

    [Fact]
    public void TypedArray_SpeciesCreate()
    {
        using var context = new FundamentalsTestContext();
        var array = New(context, "Int8Array", context.NewArray(1, 2, 3));
        var constructor = context.NewObject();
        constructor.CreateDataPropertyOrThrow(WellKnownSymbols.Species, context.Function((_, args) => New(context, "Float32Array", args), isConstructor: true));
        array.CreateDataPropertyOrThrow("constructor", constructor);
        var mapped = Call(array, "map", context.Function((_, args) => args[0].AsNumber() + 0.5)).AsObject();
        Assert.Equal("Float32Array", Get(mapped, WellKnownSymbols.ToStringTag).AsString());
        Assert.Equal([1.5, 2.5, 3.5], Numbers(mapped));
        Assert.Equal([2, 3], Numbers(Call(array, "slice", 1).AsObject()));

        // The content type must match
        constructor.CreateDataPropertyOrThrow(WellKnownSymbols.Species, context.Function((_, args) => New(context, "BigInt64Array", args), isConstructor: true));
        context.AssertThrows(ErrorType.TypeError, () => Call(array, "slice"));
    }

    [Fact]
    public void TypedArray_ShrinkDuringCoercion()
    {
        using var context = new FundamentalsTestContext();
        var buffer = New(context, "ArrayBuffer", 4, Options(context, "maxByteLength", 8));
        var array = New(context, "Uint8Array", buffer);
        var shrink = context.NewObject();
        shrink.CreateDataPropertyOrThrow("valueOf", context.Function((_, _) =>
        {
            Call(buffer, "resize", 1);
            return 0;
        }));

        // includes compares the elements beyond the new length to undefined
        Assert.True(Call(array, "includes", JsValue.Undefined, shrink).AsBoolean());
        Call(buffer, "resize", 4);
        Assert.Equal(-1, Call(array, "indexOf", JsValue.Undefined, shrink).AsNumber());
    }

    [Fact]
    public void TypedArray_Iterators()
    {
        using var context = new FundamentalsTestContext();
        var array = New(context, "Int8Array", context.NewArray(4, 5));
        var values = context.Intrinsics.TypedArrayPrototype.Get("values");
        Assert.Same(values.AsObject(), context.Intrinsics.TypedArrayPrototype.Get(WellKnownSymbols.Iterator).AsObject());

        var iterator = Call(array, "entries");
        var first = Call(iterator, "next");
        Assert.False(Get(first, "done").AsBoolean());
        Assert.Equal(4, Get(Get(first, "value"), "1").AsNumber());
        Call(iterator, "next");
        Assert.True(Get(Call(iterator, "next"), "done").AsBoolean());

        var keys = Call(array, "keys");
        Assert.Equal(0, Get(Call(keys, "next"), "value").AsNumber());
        ((JsArrayBuffer)Get(array, "buffer").AsObject()).Detach();
        context.AssertThrows(ErrorType.TypeError, () => Call(keys, "next"));
    }

    // ------------------------------------------------------------------------------------------------------------------
    // Atomics
    // ------------------------------------------------------------------------------------------------------------------

    [Fact]
    public void Atomics_Operations()
    {
        using var context = new FundamentalsTestContext();
        foreach (var shared in new[] { true, false })
        {
            var buffer = New(context, shared ? "SharedArrayBuffer" : "ArrayBuffer", 16);
            var int8 = New(context, "Int8Array", buffer);
            Assert.Equal(0, context.CallStatic("Atomics", "add", int8, 1, 130).AsNumber());
            Assert.Equal(-126, context.CallStatic("Atomics", "load", int8, 1).AsNumber());
            Assert.Equal(-126, context.CallStatic("Atomics", "sub", int8, 1, 2).AsNumber());
            Assert.Equal(-128, context.CallStatic("Atomics", "exchange", int8, 1, 1).AsNumber());

            var uint16 = New(context, "Uint16Array", buffer);
            Assert.Equal(0, context.CallStatic("Atomics", "or", uint16, 2, 0xF0F0).AsNumber());
            Assert.Equal(0xF0F0, context.CallStatic("Atomics", "and", uint16, 2, 0xFF00).AsNumber());
            Assert.Equal(0xF000, context.CallStatic("Atomics", "xor", uint16, 2, 0xFFFF).AsNumber());
            Assert.Equal(0x0FFF, context.CallStatic("Atomics", "load", uint16, 2).AsNumber());

            var int32 = New(context, "Int32Array", buffer);
            Assert.Equal(0, context.CallStatic("Atomics", "compareExchange", int32, 3, 1, 2).AsNumber());
            Assert.Equal(0, context.CallStatic("Atomics", "compareExchange", int32, 3, 0, -5).AsNumber());
            Assert.Equal(-5, context.CallStatic("Atomics", "sub", int32, 3, int.MinValue).AsNumber());
            Assert.Equal(int.MaxValue - 4, context.CallStatic("Atomics", "load", int32, 3).AsNumber());
            Assert.Equal(7, context.CallStatic("Atomics", "store", int32, 0, 7.9).AsNumber());

            var big = New(context, "BigUint64Array", New(context, shared ? "SharedArrayBuffer" : "ArrayBuffer", 16));
            Assert.Equal(BigInteger.Zero, context.CallStatic("Atomics", "sub", big, 1, JsValue.FromBigInt(1)).AsBigInt());
            Assert.Equal(new BigInteger(ulong.MaxValue), context.CallStatic("Atomics", "load", big, 1).AsBigInt());
            Assert.Equal(new BigInteger(ulong.MaxValue), context.CallStatic("Atomics", "compareExchange", big, 1, JsValue.FromBigInt(-1), JsValue.FromBigInt(5)).AsBigInt());
            Assert.Equal(new BigInteger(5), context.CallStatic("Atomics", "load", big, 1).AsBigInt());

            context.AssertThrows(ErrorType.RangeError, () => context.CallStatic("Atomics", "load", int32, 4));
            context.AssertThrows(ErrorType.TypeError, () => context.CallStatic("Atomics", "load", New(context, "Float64Array", buffer), 0));
            context.AssertThrows(ErrorType.TypeError, () => context.CallStatic("Atomics", "load", New(context, "Uint8ClampedArray", buffer), 0));
            context.AssertThrows(ErrorType.TypeError, () => context.CallStatic("Atomics", "add", big, 0, 1));
        }

        Assert.True(context.CallStatic("Atomics", "isLockFree", 4).AsBoolean());
        Assert.False(context.CallStatic("Atomics", "isLockFree", 3).AsBoolean());
        context.AssertThrows(ErrorType.TypeError, () => context.CallStatic("Atomics", "pause", 1.5));
        context.AssertThrows(ErrorType.TypeError, () => context.CallStatic("Atomics", "pause", "1"));
        Assert.True(context.CallStatic("Atomics", "pause", -0.0).IsUndefined);
    }

    [Fact]
    public void Atomics_RevalidatesAfterCoercion()
    {
        using var context = new FundamentalsTestContext();
        var buffer = New(context, "ArrayBuffer", 8);
        var array = New(context, "Int32Array", buffer);
        var detach = context.NewObject();
        detach.CreateDataPropertyOrThrow("valueOf", context.Function((_, _) =>
        {
            ((JsArrayBuffer)buffer).Detach();
            return 1;
        }));

        context.AssertThrows(ErrorType.TypeError, () => context.CallStatic("Atomics", "store", array, 0, detach));
    }

    [Fact]
    public void Atomics_Wait()
    {
        using var context = new FundamentalsTestContext();
        var shared = New(context, "Int32Array", New(context, "SharedArrayBuffer", 8));
        Assert.Equal("not-equal", context.CallStatic("Atomics", "wait", shared, 0, 1).AsString());
        Assert.Equal("timed-out", context.CallStatic("Atomics", "wait", shared, 0, 0, 10).AsString());
        Assert.Equal(0, context.CallStatic("Atomics", "notify", shared, 0).AsNumber());
        context.AssertThrows(ErrorType.TypeError, () => context.CallStatic("Atomics", "wait", New(context, "Int32Array", 2), 0, 0, 0));
        context.AssertThrows(ErrorType.TypeError, () => context.CallStatic("Atomics", "wait", New(context, "Int16Array", New(context, "SharedArrayBuffer", 8)), 0, 0, 0));
        Assert.Equal(0, context.CallStatic("Atomics", "notify", New(context, "Int32Array", 2), 0).AsNumber());

        var result = context.CallStatic("Atomics", "waitAsync", shared, 0, 1);
        Assert.False(Get(result, "async").AsBoolean());
        Assert.Equal("not-equal", Get(result, "value").AsString());
        result = context.CallStatic("Atomics", "waitAsync", shared, 0, 0, 0);
        Assert.Equal("timed-out", Get(result, "value").AsString());

        context.Engine.CanBlock = false;
        context.AssertThrows(ErrorType.TypeError, () => context.CallStatic("Atomics", "wait", shared, 0, 0, 0));
    }

    [Fact]
    public void Atomics_WaitAndNotifyAcrossThreads()
    {
        using var context = new FundamentalsTestContext();
        var buffer = (JsArrayBuffer)New(context, "SharedArrayBuffer", 8);
        var block = buffer.SharedBlock!;
        var view = New(context, "Int32Array", buffer);
        string? result = null;
        using var started = new ManualResetEventSlim();
        var thread = new Thread(() =>
        {
            using var other = new FundamentalsTestContext();
            var otherView = New(other, "Int32Array", JsArrayBuffer.CreateShared(other.Realm, block));
            started.Set();
            result = other.CallStatic("Atomics", "wait", otherView, 1, 0).AsString();
        });
        thread.Start();
        started.Wait();

        // Notify until the waiter is woken (it may not be waiting yet)
        var woken = 0.0;
        while (woken == 0)
        {
            woken = context.CallStatic("Atomics", "notify", view, 1, 1).AsNumber();
            Thread.Yield();
        }

        thread.Join();
        Assert.Equal(1, woken);
        Assert.Equal("ok", result);
    }

    [Fact]
    public void Atomics_WaitAsync()
    {
        using var context = new FundamentalsTestContext();
        var shared = New(context, "Int32Array", New(context, "SharedArrayBuffer", 8));
        var result = context.CallStatic("Atomics", "waitAsync", shared, 0, 0);
        Assert.True(Get(result, "async").AsBoolean());
        var promise = (JsPromise)Get(result, "value").AsObject();
        Assert.Equal(1, context.Engine.PendingAtomicsWaitAsyncCount);
        Assert.Equal(1, context.CallStatic("Atomics", "notify", shared, 0).AsNumber());
        context.Engine.RunJobsAndWaitForAtomicsWaiters();
        Assert.Equal(PromiseState.Fulfilled, promise.State);
        Assert.Equal("ok", promise.Result.AsString());

        result = context.CallStatic("Atomics", "waitAsync", shared, 1, 0, 1);
        promise = (JsPromise)Get(result, "value").AsObject();
        context.Engine.RunJobsAndWaitForAtomicsWaiters();
        Assert.Equal("timed-out", promise.Result.AsString());
        Assert.Equal(0, context.Engine.PendingAtomicsWaitAsyncCount);
        Assert.Equal(0, context.CallStatic("Atomics", "notify", shared, 1).AsNumber());

        // A notification from another thread
        result = context.CallStatic("Atomics", "waitAsync", shared, 1, 0);
        promise = (JsPromise)Get(result, "value").AsObject();
        var block = ((JsTypedArray)shared).ViewedArrayBuffer.SharedBlock!;
        var thread = new Thread(() =>
        {
            using var other = new FundamentalsTestContext();
            var otherView = New(other, "Int32Array", JsArrayBuffer.CreateShared(other.Realm, block));
            other.CallStatic("Atomics", "notify", otherView, 1);
        });
        thread.Start();
        context.Engine.RunJobsAndWaitForAtomicsWaiters();
        thread.Join();
        Assert.Equal("ok", promise.Result.AsString());
    }

    [Fact]
    public void Atomics_WaitAsync_DisposedEngineLeavesTheWaiterLists()
    {
        using var context = new FundamentalsTestContext();
        var shared = New(context, "Int32Array", New(context, "SharedArrayBuffer", 8));
        var block = ((JsTypedArray)shared).ViewedArrayBuffer.SharedBlock!;
        var realm = WaitInDisposedEngine(block);

        // Another engine still waits at the same location, and is the only one to be notified
        var promise = (JsPromise)Get(context.CallStatic("Atomics", "waitAsync", shared, 0, 0), "value").AsObject();
        for (var i = 0; i < 20 && IsAlive(realm); i++)
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
        }

        Assert.False(IsAlive(realm));
        Assert.Equal(1, context.CallStatic("Atomics", "notify", shared, 0).AsNumber());
        context.Engine.RunJobsAndWaitForAtomicsWaiters();
        Assert.Equal("ok", promise.Result.AsString());

        [MethodImpl(MethodImplOptions.NoInlining)]
        static WeakReference<JsRealm> WaitInDisposedEngine(JsSharedDataBlock block)
        {
            using var other = new FundamentalsTestContext();
            var view = New(other, "Int32Array", JsArrayBuffer.CreateShared(other.Realm, block));
            other.CallStatic("Atomics", "waitAsync", view, 0, 0);
            other.CallStatic("Atomics", "waitAsync", view, 0, 0);
            other.CallStatic("Atomics", "waitAsync", view, 1, 0);
            Assert.Equal(3, other.Engine.PendingAtomicsWaitAsyncCount);
            other.Engine.Dispose();
            Assert.Equal(0, other.Engine.PendingAtomicsWaitAsyncCount);

            // A disposed engine does not wait anymore
            other.CallStatic("Atomics", "waitAsync", view, 0, 0);
            Assert.Equal(0, other.Engine.PendingAtomicsWaitAsyncCount);
            return new WeakReference<JsRealm>(other.Realm);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        static bool IsAlive(WeakReference<JsRealm> realm) => realm.TryGetTarget(out _);
    }

    // ------------------------------------------------------------------------------------------------------------------
    // Uint8Array base64 and hex
    // ------------------------------------------------------------------------------------------------------------------

    [Fact]
    public void Uint8Array_Base64()
    {
        using var context = new FundamentalsTestContext();
        var uint8 = context.Global("Uint8Array");
        Assert.Equal([102, 111, 111, 98, 97, 114], Numbers(Call(uint8, "fromBase64", "Zm9v YmFy").AsObject()));
        Assert.Equal([199, 239, 242], Numbers(Call(uint8, "fromBase64", "x-_y", Options(context, "alphabet", "base64url")).AsObject()));
        Assert.Equal([102], Numbers(Call(uint8, "fromBase64", "Zg").AsObject()));
        context.AssertThrows(ErrorType.SyntaxError, () => Call(uint8, "fromBase64", "Zg", Options(context, "lastChunkHandling", "strict")));
        context.AssertThrows(ErrorType.SyntaxError, () => Call(uint8, "fromBase64", "Zh==", Options(context, "lastChunkHandling", "strict")));
        Assert.Equal([102], Numbers(Call(uint8, "fromBase64", "Zh==").AsObject()));
        Assert.Equal([], Numbers(Call(uint8, "fromBase64", "Zg", Options(context, "lastChunkHandling", "stop-before-partial")).AsObject()));
        context.AssertThrows(ErrorType.SyntaxError, () => Call(uint8, "fromBase64", "Z"));
        context.AssertThrows(ErrorType.SyntaxError, () => Call(uint8, "fromBase64", "Zg==="));
        context.AssertThrows(ErrorType.SyntaxError, () => Call(uint8, "fromBase64", "x-_y"));
        context.AssertThrows(ErrorType.TypeError, () => Call(uint8, "fromBase64", 1));
        context.AssertThrows(ErrorType.TypeError, () => Call(uint8, "fromBase64", "", Options(context, "alphabet", "other")));

        var bytes = Call(uint8, "fromBase64", "+/8=").AsObject();
        Assert.Equal("+/8=", Call(bytes, "toBase64").AsString());
        Assert.Equal("-_8=", Call(bytes, "toBase64", Options(context, "alphabet", "base64url")).AsString());
        Assert.Equal("+/8", Call(bytes, "toBase64", Options(context, "omitPadding", true)).AsString());
        for (var length = 0; length < 100; length++)
        {
            var data = Enumerable.Range(0, length).Select(i => (byte)((i * 37) + 248)).ToArray();
            var array = New(context, "Uint8Array", length);
            for (var i = 0; i < length; i++)
            {
                array.Set(new PropertyKey((uint)i), data[i], throwOnFailure: true);
            }

            var base64 = Convert.ToBase64String(data);
            var base64Url = base64.Replace('+', '-').Replace('/', '_');
            var options = Options(context, "alphabet", "base64url");
            Assert.Equal(base64, Call(array, "toBase64").AsString());
            Assert.Equal(base64Url, Call(array, "toBase64", options).AsString());
            Assert.Equal(base64.TrimEnd('='), Call(array, "toBase64", Options(context, "omitPadding", true)).AsString());
            options.CreateDataPropertyOrThrow("omitPadding", true);
            Assert.Equal(base64Url.TrimEnd('='), Call(array, "toBase64", options).AsString());
        }

        context.AssertThrows(ErrorType.TypeError, () => JsOperations.Call(Get(bytes, "toBase64"), New(context, "Int8Array", 1), []));

        // setFromBase64 writes up to the error, or up to the length of the target
        var target = New(context, "Uint8Array", context.NewArray(255, 255, 255, 255, 255));
        context.AssertThrows(ErrorType.SyntaxError, () => Call(target, "setFromBase64", "MjYyZm.9v"));
        Assert.Equal([50, 54, 50, 255, 255], Numbers(target));
        var result = Call(target, "setFromBase64", "Zm9vYmFy");
        Assert.Equal(4, Get(result, "read").AsNumber());
        Assert.Equal(3, Get(result, "written").AsNumber());
        result = Call(target, "setFromBase64", "Zm9vYmE");
        Assert.Equal(7, Get(result, "read").AsNumber());
        Assert.Equal(5, Get(result, "written").AsNumber());
        Assert.Equal([102, 111, 111, 98, 97], Numbers(target));
    }

    [Fact]
    public void Uint8Array_Hex()
    {
        using var context = new FundamentalsTestContext();
        var uint8 = context.Global("Uint8Array");
        var bytes = Call(uint8, "fromHex", "00fFa0").AsObject();
        Assert.Equal([0, 255, 160], Numbers(bytes));
        Assert.Equal("00ffa0", Call(bytes, "toHex").AsString());
        context.AssertThrows(ErrorType.SyntaxError, () => Call(uint8, "fromHex", "abc"));
        context.AssertThrows(ErrorType.SyntaxError, () => Call(uint8, "fromHex", "0g"));

        var target = New(context, "Uint8Array", 2);
        var result = Call(target, "setFromHex", "010203");
        Assert.Equal(4, Get(result, "read").AsNumber());
        Assert.Equal(2, Get(result, "written").AsNumber());
        Assert.Equal([1, 2], Numbers(target));
        context.AssertThrows(ErrorType.SyntaxError, () => Call(New(context, "Uint8Array", 4), "setFromHex", "01zz"));
    }
}

#region JsSharedDataBlock_WaitersClass
// The waiters of another runtime that shares the memory of a block: here, they record the calls and notify every waiter at once
internal sealed class RecordingWaiters : JsSharedDataBlockWaiters
{
    public List<string> Calls { get; } = [];

    public override int Notify(int byteIndex, int count)
    {
        Calls.Add($"notify {byteIndex} {count}");
        return Math.Min(count, 2);
    }

    public override bool Wait(int byteIndex, long expectedValue, int size, TimeSpan? timeout, CancellationToken cancellationToken)
    {
        Calls.Add($"wait {byteIndex} {expectedValue} {size} {(timeout is { } duration ? duration.TotalMilliseconds.ToString(System.Globalization.CultureInfo.InvariantCulture) : "-")}");
        return true;
    }

    public override bool WaitAsync(int byteIndex, long expectedValue, int size, TimeSpan? timeout, Action<bool> completed, CancellationToken cancellationToken)
    {
        Calls.Add($"waitAsync {byteIndex} {expectedValue} {size} {timeout?.TotalMilliseconds.ToString(System.Globalization.CultureInfo.InvariantCulture)}");
        if (RefuseAsyncWaits)
            return false; // Atomics.waitAsync throws a RangeError

        // The token is canceled when the engine is disposed
        LastAsyncWaitToken = cancellationToken;
        completed(true);
        return true;
    }

    public bool RefuseAsyncWaits { get; set; }

    public CancellationToken LastAsyncWaitToken { get; private set; }
}
#endregion
