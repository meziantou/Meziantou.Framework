using System.Runtime.CompilerServices;
using System.Text;
using Meziantou.Framework.WasmEngine.Components;

namespace Meziantou.Framework.WasmEngine.Tests;

public sealed class WasmComponentTests
{
    [Fact]
    public void GettingStarted()
    {
        #region Component_GettingStarted
        using var runtime = new WasmRuntime();

        // A component that exports greet(name: string) -> string: the canonical ABI copies the strings between the
        // memory of the component and .NET, the component allocates its memory with its realloc function
        var component = runtime.CompileComponent(WasmRuntime.WatToWasm("""
            (component
              (core module $M
                (memory (export "memory") 1)
                (global $heap (mut i32) (i32.const 1024))
                (func $realloc (export "realloc") (param i32 i32 i32 i32) (result i32)
                  (local $pointer i32)
                  (local.set $pointer (global.get $heap))
                  (global.set $heap (i32.add (global.get $heap) (local.get 3)))
                  (local.get $pointer))
                (data (i32.const 16) "Hello, ")
                (func (export "greet") (param $name i32) (param $length i32) (result i32)
                  (local $result i32)
                  (local.set $result (call $realloc (i32.const 0) (i32.const 0) (i32.const 1) (i32.add (local.get $length) (i32.const 7))))
                  (memory.copy (local.get $result) (i32.const 16) (i32.const 7))
                  (memory.copy (i32.add (local.get $result) (i32.const 7)) (local.get $name) (local.get $length))
                  ;; The result is the address and the length of the string, at the address 0
                  (i32.store (i32.const 0) (local.get $result))
                  (i32.store (i32.const 4) (i32.add (local.get $length) (i32.const 7)))
                  (i32.const 0)))
              (core instance $m (instantiate $M))
              (func (export "greet") (param "name" string) (result string)
                (canon lift (core func $m "greet") (memory (core memory $m "memory")) (realloc (core func $m "realloc")))))
            """));

        using var store = runtime.CreateStore();
        var instance = store.InstantiateComponent(component);
        var greet = instance.GetFunction("greet")!;
        var result = greet.Call(ComponentValue.FromString("World"));

        Assert.Equal("Hello, World", result?.AsString());
        #endregion
    }

    [Fact]
    public void RepeatedCalls_SpilledValues_ReturnTheSameResults()
    {
        using var runtime = new WasmRuntime();

        // The results are in the memory, and so are the 17 parameters of sum (more than 16 core values)
        var parameters = string.Join(' ', Enumerable.Range(0, 17).Select(i => $"(param \"p{i}\" u32)"));
        var component = runtime.CompileComponent(WasmRuntime.WatToWasm($$"""
            (component
              (core module $M
                (memory (export "memory") 1)
                (global $heap (mut i32) (i32.const 1024))
                (func (export "realloc") (param i32 i32 i32 i32) (result i32)
                  (local $pointer i32)
                  (local.set $pointer (i32.and (i32.add (global.get $heap) (i32.sub (local.get 2) (i32.const 1))) (i32.sub (i32.const 0) (local.get 2))))
                  (global.set $heap (i32.add (local.get $pointer) (local.get 3)))
                  (memory.copy (local.get $pointer) (local.get 0) (local.get 1))
                  (local.get $pointer))
                (func (export "echo") (param i32 i32) (result i32)
                  (i32.store (i32.const 0) (local.get 0))
                  (i32.store (i32.const 4) (local.get 1))
                  (i32.const 0))
                (func (export "sum") (param $pointer i32) (result i32)
                  (local $i i32)
                  (local $sum i32)
                  (loop $next
                    (local.set $sum (i32.add (local.get $sum) (i32.load (i32.add (local.get $pointer) (i32.shl (local.get $i) (i32.const 2))))))
                    (br_if $next (i32.lt_u (local.tee $i (i32.add (local.get $i) (i32.const 1))) (i32.const 17))))
                  (local.get $sum)))
              (core instance $m (instantiate $M))
              (func (export "echo-string") (param "value" string) (result string)
                (canon lift (core func $m "echo") (memory (core memory $m "memory")) (realloc (core func $m "realloc"))))
              (func (export "echo-list") (param "value" (list u16)) (result (list u16))
                (canon lift (core func $m "echo") (memory (core memory $m "memory")) (realloc (core func $m "realloc"))))
              (func (export "sum") {{parameters}} (result u32)
                (canon lift (core func $m "sum") (memory (core memory $m "memory")) (realloc (core func $m "realloc")))))
            """));

        using var store = runtime.CreateStore();
        var instance = store.InstantiateComponent(component);
        var echoString = instance.GetFunction("echo-string")!;
        var echoList = instance.GetFunction("echo-list")!;
        var sum = instance.GetFunction("sum")!;
        for (var i = 0; i < 5; i++)
        {
            var text = new string('a', i) + "é";
            Assert.Equal(text, echoString.Call(ComponentValue.FromString(text))?.AsString());

            var list = echoList.Call(ComponentValue.FromList(Enumerable.Range(0, i).Select(value => ComponentValue.FromU16((ushort)value))));
            Assert.Equal(Enumerable.Range(0, i).Select(value => (ushort)value), list!.Value.AsList().Select(value => value.AsU16()));

            var arguments = Enumerable.Range(i, 17).Select(value => ComponentValue.FromU32((uint)value)).ToArray();
            Assert.Equal((uint)((17 * i) + 136), sum.Call(arguments)?.AsU32());
            Assert.Throws<ArgumentException>(() => sum.Call(arguments[..16]));
        }

        // The message is the same when the types are cached. An error locks the store
        var invalid = Enumerable.Range(0, 17).Select(value => value == 3 ? ComponentValue.FromString("3") : ComponentValue.FromU32(0)).ToArray();
        var message = Assert.Throws<WasmTypeMismatchException>(() => sum.Call(invalid)).Message;
        using var otherStore = runtime.CreateStore();
        var otherSum = otherStore.InstantiateComponent(component).GetFunction("sum")!;
        Assert.Equal(message, Assert.Throws<WasmTypeMismatchException>(() => otherSum.Call(invalid)).Message);
    }

    [Fact]
    public void HostFunctions()
    {
        #region Component_HostFunctions
        using var runtime = new WasmRuntime();

        // A component that imports add(a: u32, b: u32) -> u32 and calls it from its export run
        var component = runtime.CompileComponent(WasmRuntime.WatToWasm("""
            (component
              (import "add" (func $add (param "a" u32) (param "b" u32) (result u32)))
              (core func $add-core (canon lower (func $add)))
              (core module $M
                (import "host" "add" (func $add (param i32 i32) (result i32)))
                (func (export "run") (result i32)
                  (call $add (i32.const 40) (i32.const 2))))
              (core instance $m (instantiate $M (with "host" (instance (export "add" (func $add-core))))))
              (func (export "run") (result u32) (canon lift (core func $m "run"))))
            """));

        // The functions of the host take the values of the parameters, and return the value of the result (or null)
        var imports = new ComponentImports()
            .Define("add", ComponentFunction.FromCallback((context, arguments) => ComponentValue.FromU32(arguments[0].AsU32() + arguments[1].AsU32())));

        using var store = runtime.CreateStore();
        var instance = store.InstantiateComponent(component, imports);
        var result = instance.GetFunction("run")!.Call();

        Assert.Equal(42u, result?.AsU32());
        #endregion
    }

    [Fact]
    public void Resources()
    {
        #region Component_Resources
        using var runtime = new WasmRuntime();

        // A component that creates a counter of the host, increments it twice, and drops it
        var component = runtime.CompileComponent(WasmRuntime.WatToWasm("""
            (component
              (import "counter" (type $counter (sub resource)))
              (import "[constructor]counter" (func $new (result (own $counter))))
              (import "[method]counter.increment" (func $increment (param "self" (borrow $counter)) (result u32)))
              (core func $new-core (canon lower (func $new)))
              (core func $increment-core (canon lower (func $increment)))
              (core func $drop (canon resource.drop $counter))
              (core module $M
                (import "host" "new" (func $new (result i32)))
                (import "host" "increment" (func $increment (param i32) (result i32)))
                (import "host" "drop" (func $drop (param i32)))
                (func (export "run") (result i32)
                  (local $counter i32)
                  (local $value i32)
                  (local.set $counter (call $new))
                  (drop (call $increment (local.get $counter)))
                  (local.set $value (call $increment (local.get $counter)))
                  (call $drop (local.get $counter))
                  (local.get $value)))
              (core instance $m (instantiate $M (with "host" (instance
                (export "new" (func $new-core))
                (export "increment" (func $increment-core))
                (export "drop" (func $drop))))))
              (func (export "run") (result u32) (canon lift (core func $m "run"))))
            """));

        // A resource of the host is a .NET object (its representation): the destructor runs when the component drops it
        var dropped = 0;
        var counterType = new ComponentResourceType("counter", resource => dropped++);
        var imports = new ComponentImports()
            .Define("counter", counterType)
            .Define("[constructor]counter", ComponentFunction.FromCallback((context, arguments) => ComponentValue.FromResource(new ComponentResource(counterType, new StrongBox<uint>()))))
            .Define("[method]counter.increment", ComponentFunction.FromCallback((context, arguments) =>
            {
                var counter = (StrongBox<uint>)arguments[0].AsResource().Representation!;
                counter.Value++;
                return ComponentValue.FromU32(counter.Value);
            }));

        using var store = runtime.CreateStore();
        var instance = store.InstantiateComponent(component, imports);
        var result = instance.GetFunction("run")!.Call();

        Assert.Equal(2u, result?.AsU32());
        Assert.Equal(1, dropped);
        #endregion
    }

    [Fact]
    public void AsyncHostFunctions()
    {
        #region Component_AsyncHostFunctions
        using var runtime = new WasmRuntime();

        // A component that calls the asynchronous function double of the host: the call blocks the asynchronous task of
        // the component until the function completes, while the store runs the other tasks and the continuations of the host
        var component = runtime.CompileComponent(WasmRuntime.WatToWasm("""
            (component
              (import "double" (func $double async (param "value" u32) (result u32)))
              (core func $double-core (canon lower (func $double)))
              (core module $M
                (import "host" "double" (func $double (param i32) (result i32)))
                (func (export "run") (result i32)
                  (call $double (i32.const 21))))
              (core instance $m (instantiate $M (with "host" (instance (export "double" (func $double-core))))))
              (func (export "run") async (result u32) (canon lift (core func $m "run"))))
            """));

        var imports = new ComponentImports()
            .Define("double", ComponentFunction.FromAsyncCallback(async (context, arguments) =>
            {
                await Task.Delay(TimeSpan.FromMilliseconds(10), context.CancellationToken);
                return ComponentValue.FromU32(arguments[0].AsU32() * 2);
            }));

        using var store = runtime.CreateStore();
        var instance = store.InstantiateComponent(component, imports);
        var result = instance.GetFunction("run")!.Call();

        Assert.Equal(42u, result?.AsU32());
        #endregion
    }

    [Fact]
    public void StoreDisposedToken_IsCancelledWhenTheStoreIsDisposed()
    {
        using var runtime = new WasmRuntime();
        var component = runtime.CompileComponent(WasmRuntime.WatToWasm("""
            (component
              (import "start" (func $start))
              (core func $start-core (canon lower (func $start)))
              (core module $M
                (import "host" "start" (func $start))
                (func (export "run") (call $start)))
              (core instance $m (instantiate $M (with "host" (instance (export "start" (func $start-core))))))
              (func (export "run") (canon lift (core func $m "run"))))
            """));

        // The function of the host keeps a resource after the call, and releases it when the store is disposed
        var storeDisposed = CancellationToken.None;
        var released = false;
        var imports = new ComponentImports().Define("start", ComponentFunction.FromCallback((context, arguments) =>
        {
            storeDisposed = context.StoreDisposedToken;
            _ = storeDisposed.Register(() => released = true);
            return null;
        }));

        var store = runtime.CreateStore();
        var instance = store.InstantiateComponent(component, imports);
        instance.GetFunction("run")!.Call();
        Assert.True(storeDisposed.CanBeCanceled);
        Assert.False(storeDisposed.IsCancellationRequested);
        Assert.False(released);

        store.Dispose();
        Assert.True(storeDisposed.IsCancellationRequested);
        Assert.True(released);

        // A registration after the disposal runs at once
        var late = false;
        _ = storeDisposed.Register(() => late = true);
        Assert.True(late);
    }

    /// <summary>
    /// A component whose export echo calls the import echo of the host with its arguments: the values go from .NET to the
    /// memory of the component (lift), back to .NET (lower), and back to the component and to .NET with the result.
    /// </summary>
    private static ComponentValue? Echo(string type, string coreParameters, ComponentValue value, string definitions = "")
    {
        using var runtime = new WasmRuntime();
        var component = runtime.CompileComponent(WasmRuntime.WatToWasm($$"""
            (component
              (core module $Memory
                (memory (export "memory") 1)
                (global $heap (mut i32) (i32.const 1024))
                (func (export "realloc") (param i32 i32 i32 i32) (result i32)
                  (local $pointer i32)
                  ;; Aligned on 8 bytes, the content of the previous allocation copied
                  (local.set $pointer (i32.and (i32.add (global.get $heap) (i32.const 7)) (i32.const -8)))
                  (global.set $heap (i32.add (local.get $pointer) (local.get 3)))
                  (memory.copy (local.get $pointer) (local.get 0) (select (local.get 1) (local.get 3) (i32.lt_u (local.get 1) (local.get 3))))
                  (local.get $pointer)))
              (core instance $memory (instantiate $Memory))
              {{definitions}}
              (type $t-definition {{type}})
              (import "t" (type $t (eq $t-definition)))
              (import "echo" (func $echo (param "value" $t) (result $t)))
              (core func $echo-core (canon lower (func $echo) (memory (core memory $memory "memory")) (realloc (core func $memory "realloc"))))
              (core module $M
                (import "host" "echo" (func $echo (param {{coreParameters}} i32)))
                (func (export "echo") (param {{coreParameters}}) (result i32)
                  {{string.Join(' ', Enumerable.Range(0, coreParameters.Split(' ').Length).Select(i => "(local.get " + i + ")"))}}
                  (call $echo (i32.const 8))
                  (i32.const 8)))
              (core instance $m (instantiate $M (with "host" (instance (export "echo" (func $echo-core))))))
              (func (export "echo") (param "value" $t) (result $t)
                (canon lift (core func $m "echo") (memory (core memory $memory "memory")) (realloc (core func $memory "realloc")))))
            """));

        var received = new List<ComponentValue>();
        var imports = new ComponentImports().Define("echo", ComponentFunction.FromCallback((context, arguments) =>
        {
            received.Add(arguments[0]);
            return arguments[0];
        }));

        using var store = runtime.CreateStore();
        var instance = store.InstantiateComponent(component, imports);
        var result = instance.GetFunction("echo")!.Call(value);
        Assert.Equal(value, Assert.Single(received));
        return result;
    }

    [Fact]
    public void Values_Record()
    {
        var value = ComponentValue.FromRecord(ComponentValue.FromU32(42), ComponentValue.FromString("héllo ☃"), ComponentValue.FromBytes([1, 2, 3]));
        Assert.Equal(value, Echo("""(record (field "a" u32) (field "b" string) (field "c" (list u8)))""", "i32 i32 i32 i32 i32", value));
    }

    [Fact]
    public void Values_VariantsAndOptions()
    {
        const string Type = "(result (option f64) (error string))";
        const string CoreParameters = "i32 i32 i64";
        foreach (var value in new[]
        {
            ComponentValue.Ok(ComponentValue.Some(ComponentValue.FromF64(1.5))),
            ComponentValue.Ok(ComponentValue.NoneValue),
            ComponentValue.Error(ComponentValue.FromString("failure")),
        })
        {
            Assert.Equal(value, Echo(Type, CoreParameters, value));
        }
    }

    [Fact]
    public void Values_Tuple()
    {
        var value = ComponentValue.FromTuple(
            ComponentValue.FromChar(new Rune('☃')),
            ComponentValue.FromFlags(["a", "c"]),
            ComponentValue.FromEnum("green"),
            ComponentValue.FromList([ComponentValue.FromString("x"), ComponentValue.FromString("yz")]),
            ComponentValue.FromS64(-5),
            ComponentValue.FromBool(true));
        Assert.Equal(value, Echo("(tuple char $flags $color (list string) s64 bool)", "i32 i32 i32 i32 i32 i64 i32", value, definitions: """
            (type $flags-definition (flags "a" "b" "c"))
            (import "flags" (type $flags (eq $flags-definition)))
            (type $color-definition (enum "red" "green"))
            (import "color" (type $color (eq $color-definition)))
            """));
    }

    [Theory]
    [InlineData("utf8")]
    [InlineData("utf16")]
    [InlineData("latin1+utf16")]
    public void Values_StringEncodings(string encoding)
    {
        using var runtime = new WasmRuntime();
        var component = runtime.CompileComponent(WasmRuntime.WatToWasm($$"""
            (component
              (core module $M
                (memory (export "memory") 4)
                (global $heap (mut i32) (i32.const 1024))
                (func (export "realloc") (param i32 i32 i32 i32) (result i32)
                  (local $pointer i32)
                  ;; Aligned on 8 bytes, the content of the previous allocation copied
                  (local.set $pointer (i32.and (i32.add (global.get $heap) (i32.const 7)) (i32.const -8)))
                  (global.set $heap (i32.add (local.get $pointer) (local.get 3)))
                  (memory.copy (local.get $pointer) (local.get 0) (select (local.get 1) (local.get 3) (i32.lt_u (local.get 1) (local.get 3))))
                  (local.get $pointer))
                (func (export "echo") (param i32 i32) (result i32)
                  (i32.store (i32.const 0) (local.get 0))
                  (i32.store (i32.const 4) (local.get 1))
                  (i32.const 0))
                (func (export "length") (param i32 i32) (result i32)
                  (local.get 1)))
              (core instance $m (instantiate $M))
              (func (export "echo") (param "value" string) (result string)
                (canon lift (core func $m "echo") (memory (core memory $m "memory")) (realloc (core func $m "realloc")) string-encoding={{encoding}}))
              (func (export "length") (param "value" string) (result u32)
                (canon lift (core func $m "length") (memory (core memory $m "memory")) (realloc (core func $m "realloc")) string-encoding={{encoding}})))
            """));

        using var store = runtime.CreateStore();
        var instance = store.InstantiateComponent(component);
        var echo = instance.GetFunction("echo")!;
        var length = instance.GetFunction("length")!;
        var longAscii = new string('a', 100);
        foreach (var value in new[] { "", "hello", longAscii, "héllo", longAscii + "é", "héllo ☃", longAscii + "é" + longAscii + "☃" + longAscii, "😀", longAscii + "😀", "é😀" })
        {
            // The guest receives the number of code units of the encoding (for latin1+utf16, tagged when the string is UTF-16)
            var expectedLength = encoding switch
            {
                "utf8" => (uint)Encoding.UTF8.GetByteCount(value),
                "utf16" => (uint)value.Length,
                _ => value.AsSpan().ContainsAnyExceptInRange('\0', 'ÿ') ? (uint)value.Length | 0x8000_0000 : (uint)value.Length,
            };

            Assert.Equal(value, echo.Call(ComponentValue.FromString(value))?.AsString());
            Assert.Equal(expectedLength, length.Call(ComponentValue.FromString(value))?.AsU32());
        }
    }

    [Fact]
    public void Values_HostValueOfTheWrongType()
    {
        Assert.Throws<WasmTypeMismatchException>(() => Echo("(list u8)", "i32 i32", ComponentValue.FromString("not a list")));
    }

    [Fact]
    public void Trap_LocksDownTheStore()
    {
        using var runtime = new WasmRuntime();
        var component = runtime.CompileComponent(WasmRuntime.WatToWasm("""
            (component
              (core module $M
                (func (export "fail") unreachable)
                (func (export "ok")))
              (core instance $m (instantiate $M))
              (func (export "fail") (canon lift (core func $m "fail")))
              (func (export "ok") (canon lift (core func $m "ok"))))
            """));

        using var store = runtime.CreateStore();
        var instance = store.InstantiateComponent(component);
        instance.GetFunction("ok")!.Call();
        Assert.Throws<WasmTrapException>(() => instance.GetFunction("fail")!.Call());
        Assert.Throws<WasmTrapException>(() => instance.GetFunction("ok")!.Call());
    }

    [Fact]
    public void MissingImport()
    {
        using var runtime = new WasmRuntime();
        var component = runtime.CompileComponent(WasmRuntime.WatToWasm("""
            (component
              (import "f" (func)))
            """));

        Assert.Equal([new WasmComponentImport("f", ComponentExternKind.Function)], component.Imports);
        using var store = runtime.CreateStore();
        Assert.Throws<WasmLinkException>(() => store.InstantiateComponent(component));
    }

    [Fact]
    public void ImportOfTheWrongType()
    {
        using var runtime = new WasmRuntime();
        var component = runtime.CompileComponent(WasmRuntime.WatToWasm("""
            (component
              (import "f" (func (param "x" u32))))
            """));

        var imports = new ComponentImports().Define("f", ComponentFunction.FromCallback((context, arguments) => null, new ComponentFunctionType([], result: null, isAsync: false)));
        using var store = runtime.CreateStore();
        Assert.Throws<WasmLinkException>(() => store.InstantiateComponent(component, imports));
    }

    [Fact]
    public void IsComponent()
    {
        Assert.True(WasmRuntime.IsComponent(WasmRuntime.WatToWasm("(component)")));
        Assert.False(WasmRuntime.IsComponent(WasmRuntime.WatToWasm("(module)")));
        Assert.False(WasmRuntime.IsComponent([]));
    }

    [Fact]
    public void InvalidComponent()
    {
        using var runtime = new WasmRuntime();
        Assert.Throws<WasmCompileException>(() => runtime.CompileComponent([0x00, 0x61, 0x73, 0x6D, 0x0D, 0x00, 0x01, 0x00, 0xFF]));
    }

    [Fact]
    public void InvalidComponent_SectionSizeLargerThanInt32()
    {
        using var runtime = new WasmRuntime();
        Assert.Throws<WasmCompileException>(() => runtime.CompileComponent([0x00, 0x61, 0x73, 0x6D, 0x0D, 0x00, 0x01, 0x00, 0x01, 0xFF, 0xFF, 0xFF, 0xFF, 0x09, 0x00]));
    }

    [Fact]
    public void Validation()
    {
        #region Component_Validation
        using var runtime = new WasmRuntime();

        // The exported function returns a record type that the component does not export: its users cannot name it
        var invalid = WasmRuntime.WatToWasm("""
            (component
              (core module $M (func (export "f") (result i32) (i32.const 0)))
              (core instance $m (instantiate $M))
              (type $point (record (field "x" u32)))
              (func $f (result $point) (canon lift (core func $m "f")))
              (export "f" (func $f)))
            """);

        var exception = Assert.Throws<WasmCompileException>(() => runtime.CompileComponent(invalid));
        Assert.Equal("func not valid to be used as export: `f`", exception.Message);

        // Exporting the type gives it a name: the function uses the exported type
        var valid = WasmRuntime.WatToWasm("""
            (component
              (core module $M (func (export "f") (result i32) (i32.const 0)))
              (core instance $m (instantiate $M))
              (type $point (record (field "x" u32)))
              (export $point-export "point" (type $point))
              (func $f (result $point-export) (canon lift (core func $m "f")))
              (export "f" (func $f)))
            """);

        var component = runtime.CompileComponent(valid);
        Assert.Equal(["point", "f"], component.Exports.Select(export => export.Name));
        #endregion
    }

    [Theory]
    [InlineData("""(component (import "Foo" (func)))""", "is not in kebab case")]
    [InlineData("""(component (import "foo-bar" (func)) (import "FOOBAR" (func)))""", "conflicts with previous name")]
    [InlineData("""(component (import "a:b/c@1" (instance)))""", "is not valid")]
    [InlineData("""(component (import "a:b/c@1.2.3" (version-suffix "+sha") (instance)))""", "is not the canonical version")]
    [InlineData("""(component (import "r" (type $r (sub resource))) (import "[constructor]r" (func (result u32))))""", "should return `(own $T)`")]
    [InlineData("""(component (import "r" (type $r (sub resource))) (import "[method]r.f" (func (param "x" u32))))""", "should have a first argument called `self`")]
    [InlineData("""(component (import "r" (type $r (sub resource))) (core func (canon resource.new $r)))""", "is not a local resource")]
    [InlineData("""(component (type $r (resource (rep i32))) (type (func (result (borrow $r)))))""", "function result cannot contain a `borrow` type")]
    [InlineData("""(component (type (map f32 u8)))""", "invalid map key type")]
    [InlineData("""(component (type (list u8 268435456)))""", "exceeds maximum byte size")]
    [InlineData("""(component (component $c (import "f" (func))) (instance (instantiate $c)))""", "missing import named `f`")]
    [InlineData("""
        (component
          (import "t1" (type $t1 (sub resource)))
          (import "t2" (type $t2 (sub resource)))
          (component $c (import "a" (type $a (sub resource))) (import "b" (type (eq $a))))
          (instance (instantiate $c (with "a" (type $t1)) (with "b" (type $t2)))))
        """, "resource types are not the same")]
    [InlineData("""
        (component
          (import "f" (func $f (param "x" u32)))
          (component $c (import "f" (func (param "x" s32))))
          (instance (instantiate $c (with "f" (func $f)))))
        """, "type mismatch in function parameter `x`")]
    [InlineData("""(component (import "f" (func $f (param "s" string))) (core func (canon lower (func $f))))""", "canonical option `memory` is required")]
    [InlineData("""
        (component
          (core module $M (func (export "f") (result i32) (i32.const 0)))
          (core instance $m (instantiate $M))
          (func (canon lift (core func $m "f"))))
        """, "do not match result types")]
    [InlineData("""
        (component
          (core module $M (func (export "f")))
          (core instance $m (instantiate $M))
          (func (canon lift (core func $m "f") async)))
        """, "the `async` canonical option requires an async function type")]
    [InlineData("""(component (core module $M (import "" "g" (global i32))) (core instance (instantiate $M)))""", "missing module instantiation argument")]
    [InlineData("""(component (type $t (record (field "x" u32))) (component (alias outer 1 0 (type $u))) (type $r (resource (rep i32))) (component (alias outer 1 1 (type $s))))""", "transitively refers to resources")]
    public void Validation_InvalidComponent(string text, string message)
    {
        using var runtime = new WasmRuntime();
        var bytes = WasmRuntime.WatToWasm(text);

        var exception = Assert.Throws<WasmCompileException>(() => runtime.CompileComponent(bytes));
        Assert.Contains(message, exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Validation_ValidNames()
    {
        // Methods of different resources may have the same name, and an interface may be imported at several versions
        using var runtime = new WasmRuntime();
        var component = runtime.CompileComponent(WasmRuntime.WatToWasm("""
            (component
              (import "wasi:io/streams@0.2.0" (instance
                (export "input-stream" (type $input (sub resource)))
                (export "output-stream" (type $output (sub resource)))
                (export "[method]input-stream.subscribe" (func (param "self" (borrow $input))))
                (export "[method]output-stream.subscribe" (func (param "self" (borrow $output))))
                (export "[static]output-stream.create" (func (result (own $output))))))
              (import "wasi:io/streams@0.3.0" (instance))
              (import "a:b/c@1" (version-suffix ".2.3") (instance))
              (import "my-store" (implements "wasi:keyvalue/store@0.2.0") (external-id "id") (instance)))
            """));

        Assert.Equal(4, component.Imports.Count);
    }

    [Fact]
    public void InterfaceExports()
    {
        using var runtime = new WasmRuntime();
        var component = runtime.CompileComponent(WasmRuntime.WatToWasm("""
            (component
              (core module $M (func (export "f") (result i32) (i32.const 7)))
              (core instance $m (instantiate $M))
              (func $f (result u32) (canon lift (core func $m "f")))
              (instance $i (export "f" (func $f)))
              (export "test:demo/api@1.0.0" (instance $i)))
            """));

        using var store = runtime.CreateStore();
        var instance = store.InstantiateComponent(component);
        Assert.Equal(7u, instance.GetFunction("test:demo/api@1.0.0#f")?.Call()?.AsU32());
        Assert.Equal(7u, instance.GetInstance("test:demo/api@1.0.0")?.GetFunction("f")?.Call()?.AsU32());
    }

    [Theory]
    [InlineData("u8")]
    [InlineData("s8")]
    [InlineData("u16")]
    [InlineData("s16")]
    [InlineData("u32")]
    [InlineData("s32")]
    [InlineData("u64")]
    [InlineData("s64")]
    [InlineData("f32")]
    [InlineData("f64")]
    public void ListOfNumbers_RoundTrip(string type)
    {
        using var runtime = new WasmRuntime();
        using var store = runtime.CreateStore();
        var echo = CreateListEcho(runtime, store, type).GetFunction("echo")!;

        var (values, expected, _) = GetNumbers(type);
        foreach (var length in new[] { 0, 1, values.Length, 100 })
        {
            var arguments = Enumerable.Range(0, length).Select(index => values[index % values.Length]);
            var result = echo.Call(ComponentValue.FromList(arguments));

            // The equality of the values compares their bits: the NaN are canonical, and -0 is not 0
            Assert.Equal(Enumerable.Range(0, length).Select(index => expected[index % expected.Length]), result!.Value.AsList());
        }
    }

    [Theory]
    [InlineData("u8")]
    [InlineData("s8")]
    [InlineData("u16")]
    [InlineData("s16")]
    [InlineData("u32")]
    [InlineData("s32")]
    [InlineData("u64")]
    [InlineData("s64")]
    [InlineData("f32")]
    [InlineData("f64")]
    public void ListOfNumbers_Memory(string type)
    {
        using var runtime = new WasmRuntime();
        using var store = runtime.CreateStore();
        var instance = CreateListEcho(runtime, store, type);
        var (values, _, bytes) = GetNumbers(type);

        instance.GetFunction("echo")!.Call(ComponentValue.FromList(values));

        // The component reads its memory byte by byte: the bytes are the little-endian encoding of the values
        Assert.Equal(bytes, ReadMemory(instance.GetFunction("read")!, bytes.Length));
    }

    [Theory]
    [InlineData("u8")]
    [InlineData("s8")]
    [InlineData("u16")]
    [InlineData("s16")]
    [InlineData("u32")]
    [InlineData("s32")]
    [InlineData("u64")]
    [InlineData("s64")]
    [InlineData("f32")]
    [InlineData("f64")]
    public void ListOfNumbers_ElementOfAnotherKind(string type)
    {
        using var runtime = new WasmRuntime();
        var (values, _, _) = GetNumbers(type);
        Assert.Equal("The value true is not a " + type, GetMismatchMessage(ComponentValue.FromList([values[0], ComponentValue.FromBool(true), values[1]])));
        if (type != "u8")
        {
            Assert.Equal("The value 7 is not a " + type, GetMismatchMessage(ComponentValue.FromBytes([7])));
        }

        string GetMismatchMessage(ComponentValue list)
        {
            // The exception locks the store: each call has its own store
            using var store = runtime.CreateStore();
            var echo = CreateListEcho(runtime, store, type).GetFunction("echo")!;
            return Assert.Throws<WasmTypeMismatchException>(() => echo.Call(list)).Message;
        }
    }

    private static byte[] ReadMemory(ComponentFunction read, int length) => [.. Enumerable.Range(0, length).Select(index => read.Call(ComponentValue.FromU32((uint)(1024 + index)))!.Value.AsU8())];

    private static WasmComponentInstance CreateListEcho(WasmRuntime runtime, WasmStore store, string elementType)
    {
        // The realloc of the component always returns the address 1024
        var component = runtime.CompileComponent(WasmRuntime.WatToWasm($$"""
            (component
              (core module $M
                (memory (export "memory") 1)
                (func (export "realloc") (param i32 i32 i32 i32) (result i32)
                  (i32.const 1024))
                (func (export "echo") (param $pointer i32) (param $length i32) (result i32)
                  (i32.store (i32.const 0) (local.get $pointer))
                  (i32.store (i32.const 4) (local.get $length))
                  (i32.const 0))
                (func (export "read") (param $address i32) (result i32)
                  (i32.load8_u (local.get $address))))
              (core instance $m (instantiate $M))
              (func (export "echo") (param "value" (list {{elementType}})) (result (list {{elementType}}))
                (canon lift (core func $m "echo") (memory (core memory $m "memory")) (realloc (core func $m "realloc"))))
              (func (export "read") (param "address" u32) (result u8)
                (canon lift (core func $m "read"))))
            """));
        return store.InstantiateComponent(component);
    }

    /// <summary>Returns numbers (the extremes, and the NaN and zeros of the floats), the values a component returns for them, and their bytes in the memory.</summary>
    private static (ComponentValue[] Values, ComponentValue[] Expected, byte[] Bytes) GetNumbers(string type)
    {
        return type switch
        {
            "u8" => Integers<byte>([0, 1, 0x12, byte.MaxValue], ComponentValue.FromU8, value => [value]),
            "s8" => Integers<sbyte>([0, -1, 0x12, sbyte.MinValue, sbyte.MaxValue], ComponentValue.FromS8, value => [(byte)value]),
            "u16" => Integers<ushort>([0, 1, 0x1234, ushort.MaxValue], ComponentValue.FromU16, BitConverter.GetBytes),
            "s16" => Integers<short>([0, -1, 0x1234, short.MinValue, short.MaxValue], ComponentValue.FromS16, BitConverter.GetBytes),
            "u32" => Integers<uint>([0, 1, 0x12345678, uint.MaxValue], ComponentValue.FromU32, BitConverter.GetBytes),
            "s32" => Integers<int>([0, -1, 0x12345678, int.MinValue, int.MaxValue], ComponentValue.FromS32, BitConverter.GetBytes),
            "u64" => Integers<ulong>([0, 1, 0x123456789ABCDEF0, ulong.MaxValue], ComponentValue.FromU64, BitConverter.GetBytes),
            "s64" => Integers<long>([0, -1, 0x123456789ABCDEF0, long.MinValue, long.MaxValue], ComponentValue.FromS64, BitConverter.GetBytes),
            "f32" => Floats<uint>(
                [0x7FC00000, 0x7FA00001, 0xFFC12345, 0x80000000, 0, 0xFF800000, 0x7F800000, 0x7F7FFFFF, 1],
                [0x7FC00000, 0x7FC00000, 0x7FC00000, 0x80000000, 0, 0xFF800000, 0x7F800000, 0x7F7FFFFF, 1],
                bits => ComponentValue.FromF32(BitConverter.UInt32BitsToSingle(bits)), BitConverter.GetBytes),
            "f64" => Floats<ulong>(
                [0x7FF8000000000000, 0x7FF4000000000001, 0xFFF8000000012345, 0x8000000000000000, 0, 0xFFF0000000000000, 0x7FF0000000000000, 0x7FEFFFFFFFFFFFFF, 1],
                [0x7FF8000000000000, 0x7FF8000000000000, 0x7FF8000000000000, 0x8000000000000000, 0, 0xFFF0000000000000, 0x7FF0000000000000, 0x7FEFFFFFFFFFFFFF, 1],
                bits => ComponentValue.FromF64(BitConverter.UInt64BitsToDouble(bits)), BitConverter.GetBytes),
            _ => throw new ArgumentOutOfRangeException(nameof(type), type, "Unexpected type"),
        };

        static (ComponentValue[], ComponentValue[], byte[]) Integers<T>(T[] values, Func<T, ComponentValue> create, Func<T, byte[]> getBytes) => Floats(values, values, create, getBytes);

        static (ComponentValue[], ComponentValue[], byte[]) Floats<T>(T[] values, T[] expected, Func<T, ComponentValue> create, Func<T, byte[]> getBytes)
            => ([.. values.Select(create)], [.. expected.Select(create)], [.. expected.SelectMany(getBytes)]);
    }

    [Theory]
    [InlineData("(list (list u32))", 4)]
    [InlineData("(list (list u8))", 1)]
    [InlineData("(list string)", 1)]
    [InlineData("(list (list (option u32)))", 8)]
    public void LiftedValues_OverlappingRanges_AreLimited(string type, int elementSize)
    {
        // The elements of the outer list have the same pointer and length: a few KB of memory describe GBs of values
        using var runtime = new WasmRuntime();
        var component = runtime.CompileComponent(WasmRuntime.WatToWasm($$"""
            (component
              (core module $M
                (memory (export "memory") 2)
                (func (export "values") (param $count i32) (param $length i32) (result i32)
                  (local $i i32)
                  (block $end
                    (loop $loop
                      (br_if $end (i32.ge_u (local.get $i) (local.get $count)))
                      (i32.store (i32.add (i32.const 65536) (i32.mul (local.get $i) (i32.const 8))) (i32.const 0))
                      (i32.store (i32.add (i32.const 65540) (i32.mul (local.get $i) (i32.const 8))) (local.get $length))
                      (local.set $i (i32.add (local.get $i) (i32.const 1)))
                      (br $loop)))
                  (i32.store (i32.const 65528) (i32.const 65536))
                  (i32.store (i32.const 65532) (local.get $count))
                  (i32.const 65528)))
              (core instance $m (instantiate $M))
              (type $values {{type}})
              (export $exported "values-type" (type $values))
              (func (export "values") (param "count" u32) (param "length" u32) (result $exported)
                (canon lift (core func $m "values") (memory (core memory $m "memory")))))
            """));
        var length = (uint)(65520 / elementSize);

        using (var store = runtime.CreateStore())
        {
            var values = store.InstantiateComponent(component).GetFunction("values")!.Call(ComponentValue.FromU32(20), ComponentValue.FromU32(length));
            Assert.Equal(20, values!.Value.AsList().Count);
        }

        using (var store = runtime.CreateStore())
        {
            var function = store.InstantiateComponent(component).GetFunction("values")!;
            var exception = Assert.Throws<WasmTrapException>(() => function.Call(ComponentValue.FromU32(8192), ComponentValue.FromU32(length)));
            Assert.Contains("lifted values are too large", exception.Message);
        }
    }

    [Theory]
    [InlineData(1120, false)] // 72 bytes for the tuple of the results, 48 bytes for the list, and 1 byte for each element
    [InlineData(1119, true)]
    [InlineData(0, true)]
    [InlineData(long.MaxValue, false)]
    public void LiftedValues_MaxComponentValuesSize(long maxSize, bool traps)
    {
        using var runtime = new WasmRuntime();
        var component = runtime.CompileComponent(WasmRuntime.WatToWasm("""
            (component
              (core module $M
                (memory (export "memory") 1)
                (func (export "values") (result i32)
                  (i32.store (i32.const 0) (i32.const 1024))
                  (i32.store (i32.const 4) (i32.const 1000))
                  (i32.const 0)))
              (core instance $m (instantiate $M))
              (func (export "values") (result (list u8))
                (canon lift (core func $m "values") (memory (core memory $m "memory")))))
            """));
        using var store = runtime.CreateStore(new WasmStoreOptions { MaxComponentValuesSize = maxSize });
        var function = store.InstantiateComponent(component).GetFunction("values")!;
        if (traps)
        {
            Assert.Contains("lifted values are too large", Assert.Throws<WasmTrapException>(() => function.Call()).Message);
            return;
        }

        // The limit applies to each call
        for (var i = 0; i < 3; i++)
        {
            Assert.Equal(1000, function.Call()!.Value.AsList().Count);
        }
    }

    [Theory]
    [InlineData("(stream)", 24_048)]
    [InlineData("(stream u8)", 25_096)]
    [InlineData("(stream u32)", 24_048)]
    public void LiftedValues_Streams_AreLimited(string type, int size)
    {
        // The component reads the values that it writes: the copy creates an array of 1000 values
        using var runtime = new WasmRuntime();
        var component = runtime.CompileComponent(WasmRuntime.WatToWasm($$"""
            (component
              (type $s {{type}})
              (core module $Memory (memory (export "memory") 1))
              (core instance $memory (instantiate $Memory))
              (core func $new (canon stream.new $s))
              (core func $write (canon stream.write $s async (memory (core memory $memory "memory"))))
              (core func $read (canon stream.read $s async (memory (core memory $memory "memory"))))
              (core module $M
                (import "host" "new" (func $new (result i64)))
                (import "host" "write" (func $write (param i32 i32 i32) (result i32)))
                (import "host" "read" (func $read (param i32 i32 i32) (result i32)))
                (func (export "copy") (result i32)
                  (local $ends i64)
                  (local.set $ends (call $new))
                  (drop (call $write (i32.wrap_i64 (i64.shr_u (local.get $ends) (i64.const 32))) (i32.const 0) (i32.const 1000)))
                  (i32.shr_u (call $read (i32.wrap_i64 (local.get $ends)) (i32.const 8192) (i32.const 1000)) (i32.const 4))))
              (core instance $m (instantiate $M (with "host" (instance (export "new" (func $new)) (export "write" (func $write)) (export "read" (func $read))))))
              (func (export "copy") (result u32) (canon lift (core func $m "copy"))))
            """));

        using (var store = runtime.CreateStore(new WasmStoreOptions { MaxComponentValuesSize = size }))
        {
            Assert.Equal(1000u, store.InstantiateComponent(component).GetFunction("copy")!.Call()!.Value.AsU32());
        }

        using (var store = runtime.CreateStore(new WasmStoreOptions { MaxComponentValuesSize = size - 1 }))
        {
            var function = store.InstantiateComponent(component).GetFunction("copy")!;
            Assert.Contains("lifted values are too large", Assert.Throws<WasmTrapException>(() => function.Call()).Message);
        }
    }
}
