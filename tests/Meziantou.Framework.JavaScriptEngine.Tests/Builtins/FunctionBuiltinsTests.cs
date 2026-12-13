namespace Meziantou.Framework.JavaScriptEngine.Tests.Builtins;

public sealed class FunctionBuiltinsTests
{
    [Fact]
    public void FunctionPrototype()
    {
        using var context = new FundamentalsTestContext();
        var prototype = context.Intrinsics.FunctionPrototype;
        Assert.Same(context.Intrinsics.Function, context.Global("Function"));
        Assert.Same(context.Intrinsics.Function, prototype.Get("constructor").AsObject());
        Assert.Equal(0, prototype.Get("length").AsNumber());
        Assert.Equal("", prototype.Get("name").AsString());
        Assert.True(prototype.Call(JsValue.Undefined, [1]).IsUndefined);

        Assert.True(prototype.GetOwnProperty(WellKnownSymbols.HasInstance, out var hasInstance));
        Assert.Equal(PropertyFlags.None, hasInstance.Flags);
        Assert.Equal("[Symbol.hasInstance]", FundamentalsTestContext.Get(hasInstance.Value, "name").AsString());

        // caller and arguments are %ThrowTypeError% accessors
        Assert.True(prototype.GetOwnProperty("caller", out var caller));
        Assert.True(caller.Configurable);
        Assert.False(caller.Enumerable);
        Assert.Same(context.Intrinsics.ThrowTypeError, caller.Get.AsObject());
        Assert.Same(context.Intrinsics.ThrowTypeError, caller.Set.AsObject());
        context.AssertThrows(ErrorType.TypeError, () => prototype.Get("arguments"));
    }

    [Fact]
    public void Constructor()
    {
        using var context = new FundamentalsTestContext();
        var source = DynamicFunctions.GetSource(context.Engine, DynamicFunctionKind.Normal, ["a", "b", "return a + b"]);
        Assert.Equal("a,b", source.Parameters);
        Assert.Equal("return a + b", source.Body);
        Assert.Equal("function anonymous(a,b\n) {\nreturn a + b\n}", source.SourceText);
        Assert.Equal("async function* anonymous(\n) {\n\n}", DynamicFunctions.GetSource(context.Engine, DynamicFunctionKind.AsyncGenerator, []).SourceText);

        var add = context.Global("Function").Call(JsValue.Undefined, ["a", "b", "return a + b"]).AsObject();
        Assert.Equal(3, add.Call(JsValue.Undefined, [1, 2]).AsNumber());
        Assert.Equal(source.SourceText, context.CallPrototypeMethod("Function", "toString", add).AsString());
        context.AssertThrows(ErrorType.SyntaxError, () => context.Global("Function").Call(JsValue.Undefined, ["}"]));
    }

    [Fact]
    public void CallAndApply()
    {
        using var context = new FundamentalsTestContext();
        var function = context.Function((thisValue, args) => context.NewArray([thisValue, .. args]));
        var thisArg = context.NewObject();

        var result = (JsArray)FundamentalsTestContext.Invoke(function, "call", thisArg, 1, 2).AsObject();
        Assert.Equal(3u, result.Length);
        Assert.Same(thisArg, result.Get(new PropertyKey(0u)).AsObject());

        result = (JsArray)FundamentalsTestContext.Invoke(function, "apply", thisArg, context.NewArray(1, 2, 3)).AsObject();
        Assert.Equal(4u, result.Length);

        result = (JsArray)FundamentalsTestContext.Invoke(function, "apply", thisArg, JsValue.Null).AsObject();
        Assert.Equal(1u, result.Length);

        // An array-like object
        var arrayLike = context.NewObject();
        arrayLike.CreateDataPropertyOrThrow("length", 2);
        arrayLike.CreateDataPropertyOrThrow(new PropertyKey(1u), "b");
        result = (JsArray)FundamentalsTestContext.Invoke(function, "apply", thisArg, arrayLike).AsObject();
        Assert.Equal(3u, result.Length);
        Assert.True(result.Get(new PropertyKey(1u)).IsUndefined);
        Assert.Equal("b", result.Get(new PropertyKey(2u)).AsString());

        context.AssertThrows(ErrorType.TypeError, () => FundamentalsTestContext.Invoke(function, "apply", thisArg, 1));
        context.AssertThrows(ErrorType.TypeError, () => context.CallPrototypeMethod("Function", "call", context.NewObject()));
    }

    [Fact]
    public void Bind()
    {
        using var context = new FundamentalsTestContext();
        var target = context.Function((thisValue, args) => context.NewArray([thisValue, .. args]), name: "target", length: 3);
        var thisArg = context.NewObject();
        var bound = FundamentalsTestContext.Invoke(target, "bind", thisArg, 1).AsObject();

        Assert.True(bound.IsCallable);
        Assert.False(bound.IsConstructor);
        Assert.Equal("bound target", bound.Get("name").AsString());
        Assert.Equal(2, bound.Get("length").AsNumber());
        Assert.True(bound.GetOwnProperty("length", out var length));
        Assert.Equal(PropertyFlags.Configurable, length.Flags);
        Assert.Same(context.Intrinsics.FunctionPrototype, bound.GetPrototypeOf());
        Assert.Same(target, ((IBoundFunction)bound).BoundTargetFunction);

        var result = (JsArray)bound.Call(JsValue.Undefined, [2]).AsObject();
        Assert.Equal(3u, result.Length);
        Assert.Same(thisArg, result.Get(new PropertyKey(0u)).AsObject());
        Assert.Equal(1, result.Get(new PropertyKey(1u)).AsNumber());
        Assert.Equal(2, result.Get(new PropertyKey(2u)).AsNumber());

        // Bound function of a bound function
        var bound2 = FundamentalsTestContext.Invoke(bound, "bind", JsValue.Null, 5, 6, 7).AsObject();
        Assert.Equal("bound bound target", bound2.Get("name").AsString());
        Assert.Equal(0, bound2.Get("length").AsNumber());
        Assert.Same(context.Realm, ObjectOperations.GetFunctionRealm(bound2));

        context.AssertThrows(ErrorType.TypeError, () => context.CallPrototypeMethod("Function", "bind", context.NewObject()));
    }

    [Fact]
    public void Bind_LengthAndName()
    {
        using var context = new FundamentalsTestContext();
        var target = context.Function((_, _) => JsValue.Undefined);

        void SetLength(JsValue value) => target.DefineBuiltIn("length", value, PropertyFlags.Configurable);
        double BoundLength() => FundamentalsTestContext.Invoke(target, "bind", JsValue.Undefined, 1).AsObject().Get("length").AsNumber();

        SetLength(double.PositiveInfinity);
        Assert.Equal(double.PositiveInfinity, BoundLength());
        SetLength(double.NegativeInfinity);
        Assert.Equal(0, BoundLength());
        SetLength(-5);
        Assert.Equal(0, BoundLength());
        SetLength(3.7);
        Assert.Equal(2, BoundLength());
        SetLength("3");
        Assert.Equal(0, BoundLength());
        target.Delete("length");
        Assert.Equal(0, BoundLength());

        target.DefineBuiltIn("name", 1, PropertyFlags.Configurable);
        Assert.Equal("bound ", FundamentalsTestContext.Invoke(target, "bind", JsValue.Undefined).AsObject().Get("name").AsString());
    }

    [Fact]
    public void Bind_Construct()
    {
        using var context = new FundamentalsTestContext();
        JsObject? receivedNewTarget = null;
        var target = context.Function(
            (_, args, newTarget) =>
            {
                receivedNewTarget = newTarget;
                return context.NewArray(args);
            },
            isConstructor: true);
        var bound = FundamentalsTestContext.Invoke(target, "bind", JsValue.Undefined, 1).AsObject();
        Assert.True(bound.IsConstructor);

        var result = (JsArray)JsOperations.Construct(bound, [2]).AsObject();
        Assert.Equal(2u, result.Length);
        Assert.Same(target, receivedNewTarget);

        var otherNewTarget = context.Function((_, _) => JsValue.Undefined, isConstructor: true);
        JsOperations.Construct(bound, [], otherNewTarget);
        Assert.Same(otherNewTarget, receivedNewTarget);

        // instanceof uses the target
        var instance = new JsObject(context.NewObject());
        target.DefineBuiltIn("prototype", instance.GetPrototypeOf());
        Assert.True(ObjectOperations.InstanceOf(instance, bound));
    }

    [Fact]
    public void Bind_Rebinding_ScalesLinearly()
    {
        // Each name used to be a copy of the previous name with the prefix
        var result = BuiltinsTestContext.ExecuteWithinBudget("""
            let f = function target() {};
            for (let i = 0; i < 200000; i++) f = f.bind(null);
            const name = f.name;
            const descriptor = Object.getOwnPropertyDescriptor(f, 'name');
            [name.length, name.startsWith('bound bound '), name.endsWith(' target'), name.lastIndexOf('bound '), descriptor.writable, descriptor.enumerable, descriptor.configurable].join()
            """);
        Assert.Equal("1200006,true,true,1199994,false,false,true", result);
    }

    [Fact]
    public void Bind_DeepChainThrowsRangeError()
    {
        using var context = new FundamentalsTestContext();
        JsObject function = context.Function((_, _) => 1);
        for (var i = 0; i < 100_000; i++)
        {
            function = JsBoundFunction.Create(context.Engine, function, JsValue.Undefined, []);
        }

        context.AssertThrows(ErrorType.RangeError, () => function.Call(JsValue.Undefined, []));
    }

    [Fact]
    public void ToString_NativeFunction()
    {
        using var context = new FundamentalsTestContext();
        string Source(JsValue value) => context.CallPrototypeMethod("Function", "toString", value).AsString();

        Assert.Equal("function Object() { [native code] }", Source(context.Global("Object")));
        Assert.Equal("function () { [native code] }", Source(context.Intrinsics.FunctionPrototype));
        Assert.Equal("function [Symbol.hasInstance]() { [native code] }", Source(context.Intrinsics.FunctionPrototype.Get(WellKnownSymbols.HasInstance)));

        context.Intrinsics.ObjectPrototype.GetOwnProperty("__proto__", out var proto);
        Assert.Equal("function get __proto__() { [native code] }", Source(proto.Get));

        // The name property may change: toString uses the initial name
        var function = context.Function((_, _) => 1, name: "initial");
        function.DefineBuiltIn("name", "changed", PropertyFlags.Configurable);
        Assert.Equal("function initial() { [native code] }", Source(function));

        Assert.Equal("function () { [native code] }", Source(FundamentalsTestContext.Invoke(function, "bind", JsValue.Undefined)));
        Assert.Equal("function () { [native code] }", Source(context.NewProxy(function)));
        Assert.Equal("function () { [native code] }", Source(context.Function((_, _) => 1, name: "not valid")));
        context.AssertThrows(ErrorType.TypeError, () => Source(context.NewObject()));
        context.AssertThrows(ErrorType.TypeError, () => Source(context.NewProxy(context.NewObject())));
    }

    [Fact]
    public void HasInstance()
    {
        using var context = new FundamentalsTestContext();
        var constructor = context.Function((_, _) => JsValue.Undefined, isConstructor: true);
        var prototype = context.NewObject();
        constructor.DefineBuiltIn("prototype", prototype);
        var hasInstance = context.Intrinsics.FunctionPrototype.Get(WellKnownSymbols.HasInstance);
        Assert.True(JsOperations.Call(hasInstance, constructor, [new JsObject(prototype)]).AsBoolean());
        Assert.False(JsOperations.Call(hasInstance, constructor, [context.NewObject()]).AsBoolean());
        Assert.False(JsOperations.Call(hasInstance, context.NewObject(), [new JsObject(prototype)]).AsBoolean());
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(8)]
    [InlineData(9)]
    [InlineData(300)]
    public void Apply_ArgumentListOfEveryLength(int length)
    {
        using var engine = new JsEngine();
        var result = engine.CreateRealm().Execute($$"""
            const n = {{length}};
            const list = Array.from({ length: n }, (_, i) => i);
            const applies = [(f, a) => f.apply(null, a), (f, a) => Reflect.apply(f, null, a)];
            const callees = {
              sloppy: function () { return arguments; },
              strict: function () { 'use strict'; return arguments; },
              mapped: function (a, b) { return arguments; },
              rest: (...args) => args,
              generator: function* () { yield* arguments; },
              builtin: Array.of,
              bound: Array.of.bind(null),
              proxy: new Proxy(Array.of, { apply(target, thisArg, args) { if (!Array.isArray(args)) throw new Error('not an array'); return args; } }),
              closure: function () { const read = () => arguments; return read(); },
            };
            const errors = [];
            for (const apply of applies) {
              for (const name in callees) {
                // The callee keeps its arguments while it is called again with other ones
                const first = apply(callees[name], list);
                const second = apply(callees[name], list.map(x => -x));
                if ([...first].join() !== list.join()) errors.push(name + ': first call');
                if ([...second].join() !== list.map(x => -x).join()) errors.push(name + ': second call');
              }

              // An array-like object with getters: they run in the order of the indexes, and can call apply
              const log = [];
              const arrayLike = { get length() { log.push('length'); return n; } };
              for (const i of list) Object.defineProperty(arrayLike, i, { get() { log.push(i); return apply(Math.max, [i, -1]); } });
              if (apply(callees.rest, arrayLike).join() !== list.join()) errors.push('getters: values');
              if (log.join() !== ['length', ...list].join()) errors.push('getters: order ' + log.join());

              if (apply(callees.rest, { length: n }).some(x => x !== undefined)) errors.push('holes');
              if (apply(Math.max, new Float64Array(list)) !== Math.max(...list)) errors.push('typed array');
            }

            errors.join('; ')
            """);
        Assert.Equal("", result.AsString());
    }

    [Theory]
    [InlineData("(function () {}).apply(null, 1)")]
    [InlineData("Reflect.apply(function () {}, null)")]
    [InlineData("Reflect.apply(function () {}, null, 'abc')")]
    public void Apply_ArgumentListMustBeAnObject(string code)
    {
        using var engine = new JsEngine();
        Assert.Equal("TypeError: CreateListFromArrayLike called on non-object", engine.ToString(engine.CreateRealm().Execute($"try {{ {code}; }} catch (e) {{ String(e) }}")));
    }

    [Fact]
    public void InstanceOf_ErrorIsCreatedInTheRealmOfHasInstance()
    {
        using var engine = new JsEngine();
        var realm1 = engine.CreateRealm();
        var realm2 = engine.CreateRealm();
        using (engine.Enter())
        {
            realm2.GlobalObject.SetProperty("other", new JsValue(realm1.GlobalObject));
        }

        realm1.Execute("class A {} class B extends A {} var a = A, b = new B(); function invalid() {} invalid.prototype = 1;");
        var result = realm2.Execute("""
            const errorRealm = target => { try { ({}) instanceof target; return 'no error'; } catch (e) { return (e.constructor === TypeError ? 'current' : e.constructor === other.TypeError ? 'other' : '?') + ': ' + e.message; } };
            function local() {}
            local.prototype = 1;
            const results = [other.b instanceof other.a, {} instanceof other.a, errorRealm(other.invalid), errorRealm(local)];

            // The functions inherit the handler of the prototype of the other realm
            Object.setPrototypeOf(other.invalid, Function.prototype);
            Object.setPrototypeOf(local, other.Function.prototype);
            results.push(errorRealm(other.invalid), errorRealm(local));
            results.join('\n')
            """).AsString();
        const string Message = ": Function has non-object prototype in instanceof check";
        Assert.Equal(string.Join('\n', "true", "false", "other" + Message, "current" + Message, "current" + Message, "other" + Message), result);
    }

    [Fact]
    public void InstanceOf_CallsTheOverridesOfHasInstance()
    {
        using var engine = new JsEngine();
        var result = engine.CreateRealm().Execute("""
            class A {}
            class B extends A {}
            const results = [new B() instanceof A, {} instanceof A];
            Object.defineProperty(A, Symbol.hasInstance, { value: v => v === 1, configurable: true });
            results.push(1 instanceof A, 1 instanceof B, new B() instanceof A);
            delete A[Symbol.hasInstance];
            results.push(new B() instanceof A);

            // The property of Function.prototype is read-only and not configurable: it is shadowed on the way to it
            const prototype = Object.create(Function.prototype);
            Object.defineProperty(prototype, Symbol.hasInstance, { value() { return this === A; } });
            Object.setPrototypeOf(A, prototype);
            results.push({} instanceof A, {} instanceof B);
            results.join()
            """);
        Assert.Equal("true,false,true,true,false,true,true,false", result.AsString());
    }
}
