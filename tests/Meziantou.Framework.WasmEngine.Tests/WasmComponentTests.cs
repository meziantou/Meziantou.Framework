using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;
using Meziantou.Framework.WasmEngine.Components;
using Meziantou.Framework.WasmEngine.Components.Binary;
using Meziantou.Framework.WasmEngine.Components.Runtime;
using Meziantou.Framework.WasmEngine.Components.Validation;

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
    public void Resources_Dispose_ReleasesTheRemainingResources()
    {
        #region Component_ResourcesReleasedByDispose
        using var runtime = new WasmRuntime();

        // A component that opens three files of the host, and closes the second one only
        var component = runtime.CompileComponent(WasmRuntime.WatToWasm("""
            (component
              (import "file" (type $file (sub resource)))
              (import "open" (func $open (param "id" u32) (result (own $file))))
              (core func $open-core (canon lower (func $open)))
              (core func $close (canon resource.drop $file))
              (core module $M
                (import "host" "open" (func $open (param i32) (result i32)))
                (import "host" "close" (func $close (param i32)))
                (func (export "run")
                  (drop (call $open (i32.const 1)))
                  (call $close (call $open (i32.const 2)))
                  (drop (call $open (i32.const 3)))))
              (core instance $m (instantiate $M (with "host" (instance
                (export "open" (func $open-core))
                (export "close" (func $close))))))
              (func (export "run") (canon lift (core func $m "run"))))
            """));

        var closed = new List<string>();
        var fileType = new ComponentResourceType("file", resource => closed.Add((string)resource.Representation!));
        var imports = new ComponentImports()
            .Define("file", fileType)
            .Define("open", ComponentFunction.FromCallback((context, arguments) => ComponentValue.FromResource(new ComponentResource(fileType, $"file{arguments[0].AsU32()}"))));

        var store = runtime.CreateStore();
        store.InstantiateComponent(component, imports).GetFunction("run")!.Call();
        Assert.Equal(["file2"], closed);

        // The component still owns two files: Dispose closes them, the last one first
        store.Dispose();
        Assert.Equal(["file2", "file3", "file1"], closed);
        #endregion

        store.Dispose();
        Assert.Equal(["file2", "file3", "file1"], closed);
    }

    private const string ResourceOwner = """
        (component
          (import "r" (type $r (sub resource)))
          (import "new" (func $new (param "id" u32) (result (own $r))))
          (core func $new-core (canon lower (func $new)))
          (core func $drop (canon resource.drop $r))
          (core module $M
            (import "" "new" (func $new (param i32) (result i32)))
            (import "" "drop" (func $drop (param i32)))
            (func (export "create") (param i32) (result i32) (call $new (local.get 0)))
            (func (export "give") (param i32) (result i32) (local.get 0))
            (func (export "drop") (param i32) (call $drop (local.get 0))))
          (core instance $m (instantiate $M (with "" (instance (export "new" (func $new-core)) (export "drop" (func $drop))))))
          (func (export "create") (param "id" u32) (result u32) (canon lift (core func $m "create")))
          (func (export "give") (param "index" u32) (result (own $r)) (canon lift (core func $m "give")))
          (func (export "drop") (param "index" u32) (canon lift (core func $m "drop"))))
        """;

    private static (WasmStore Store, WasmComponentInstance Instance) CreateResourceOwner(WasmRuntime runtime, Action<uint> destructor)
    {
        var type = new ComponentResourceType("r", resource => destructor((uint)resource.Representation!));
        var store = runtime.CreateStore();
        var instance = store.InstantiateComponent(runtime.CompileComponent(WasmRuntime.WatToWasm(ResourceOwner)), new ComponentImports()
            .Define("r", type)
            .Define("new", ComponentFunction.FromCallback((context, arguments) => ComponentValue.FromResource(new ComponentResource(type, (object)arguments[0].AsU32())))));
        return (store, instance);
    }

    [Fact]
    public void Resources_Dispose_ResourceGivenToTheHost_IsNotReleased()
    {
        using var runtime = new WasmRuntime();
        var destroyed = new List<uint>();
        var (store, instance) = CreateResourceOwner(runtime, destroyed.Add);
        var first = instance.GetFunction("create")!.Call(ComponentValue.FromU32(1))!.Value;
        instance.GetFunction("create")!.Call(ComponentValue.FromU32(2));

        Assert.Equal(1u, instance.GetFunction("give")!.Call(first)!.Value.AsResource().Representation);
        store.Dispose();
        Assert.Equal([2u], destroyed);
    }

    [Fact]
    public void Resources_Dispose_ExceptionsOfTheDestructors()
    {
        using var runtime = new WasmRuntime();
        var destroyed = new List<uint>();
        var (store, instance) = CreateResourceOwner(runtime, id =>
        {
            destroyed.Add(id);
            if (id != 2)
                throw new InvalidOperationException("destructor " + id);
        });

        for (var i = 1u; i <= 3; i++)
        {
            instance.GetFunction("create")!.Call(ComponentValue.FromU32(i));
        }

        var exception = Assert.Throws<AggregateException>(store.Dispose);
        Assert.Equal(["destructor 3", "destructor 1"], exception.InnerExceptions.Select(ex => ex.Message));
        Assert.Equal([3u, 2u, 1u], destroyed);
        store.Dispose();

        (store, instance) = CreateResourceOwner(runtime, id => throw new InvalidOperationException("destructor " + id));
        instance.GetFunction("create")!.Call(ComponentValue.FromU32(1));
        Assert.Equal("destructor 1", Assert.Throws<InvalidOperationException>(store.Dispose).Message);
    }

    [Fact]
    public void Resources_Dispose_DestructorThatUsesTheStore()
    {
        using var runtime = new WasmRuntime();
        WasmStore? store = null;
        WasmComponentInstance? instance = null;
        var destroyed = new List<uint>();
        var emptyComponent = runtime.CompileComponent(WasmRuntime.WatToWasm("(component)"));
        (store, instance) = CreateResourceOwner(runtime, id =>
        {
            destroyed.Add(id);
            store!.Dispose();
            Assert.Throws<ObjectDisposedException>(() => store.InstantiateComponent(emptyComponent));
            Assert.Throws<ObjectDisposedException>(() => instance!.Run(() => Task.FromResult(0)));
            instance!.GetFunction("create")!.Call(ComponentValue.FromU32(3));
        });

        instance.GetFunction("create")!.Call(ComponentValue.FromU32(1));
        instance.GetFunction("create")!.Call(ComponentValue.FromU32(2));
        var exception = Assert.Throws<AggregateException>(store.Dispose);
        Assert.HasCount(2, exception.InnerExceptions);
        Assert.All(exception.InnerExceptions, ex => Assert.IsType<ObjectDisposedException>(ex));
        Assert.Equal([2u, 1u], destroyed);
    }

    [Fact]
    public void Resources_Dispose_InAFunctionOfTheHost_RunsTheDestructorsOnce()
    {
        using var runtime = new WasmRuntime();
        var component = runtime.CompileComponent(WasmRuntime.WatToWasm("""
            (component
              (import "r" (type $r (sub resource)))
              (import "new" (func $new (result (own $r))))
              (import "dispose" (func $dispose))
              (core func $new-core (canon lower (func $new)))
              (core func $dispose-core (canon lower (func $dispose)))
              (core func $drop (canon resource.drop $r))
              (core module $M
                (import "" "new" (func $new (result i32)))
                (import "" "dispose" (func $dispose))
                (import "" "drop" (func $drop (param i32)))
                (func (export "run") (local i32)
                  (local.set 0 (call $new))
                  (call $dispose)
                  (call $drop (local.get 0))))
              (core instance $m (instantiate $M (with "" (instance (export "new" (func $new-core)) (export "dispose" (func $dispose-core)) (export "drop" (func $drop))))))
              (func (export "run") (canon lift (core func $m "run"))))
            """));

        var destroyed = 0;
        var type = new ComponentResourceType("r", resource => destroyed++);
        var store = runtime.CreateStore();
        var run = store.InstantiateComponent(component, new ComponentImports()
            .Define("r", type)
            .Define("new", ComponentFunction.FromCallback((context, arguments) => ComponentValue.FromResource(new ComponentResource(type, null))))
            .Define("dispose", ComponentFunction.FromCallback((context, arguments) =>
            {
                store.Dispose();
                return null;
            }))).GetFunction("run")!;
        run.Call();
        Assert.Equal(1, destroyed);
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

    /// <summary>The values are read and written in the memory of the instance, whatever its size.</summary>
    [Fact]
    public void Values_LargeMemory_IsNotCopiedToAnArray()
    {
        using var runtime = new WasmRuntime();
        var component = runtime.CompileComponent(WasmRuntime.WatToWasm("""
            (component
              (core module $M
                (memory (export "memory") 1000)
                (func (export "realloc") (param i32 i32 i32 i32) (result i32) (i32.const 1024))
                (func (export "echo") (param i32 i32) (result i32)
                  (i32.store (i32.const 8) (local.get 0))
                  (i32.store (i32.const 12) (local.get 1))
                  (i32.const 8)))
              (core instance $m (instantiate $M))
              (func (export "echo") (param "value" string) (result string)
                (canon lift (core func $m "echo") (memory (core memory $m "memory")) (realloc (core func $m "realloc")))))
            """));
        using var store = runtime.CreateStore();
        var echo = store.InstantiateComponent(component, new ComponentImports()).GetFunction("echo")!;
        var allocated = GC.GetAllocatedBytesForCurrentThread();
        Assert.Equal(ComponentValue.FromString("héllo"), echo.Call(ComponentValue.FromString("héllo")));
        Assert.True(GC.GetAllocatedBytesForCurrentThread() - allocated < 16 * 1024 * 1024);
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

    /// <summary>
    /// A component whose functions fail in different ways: <c>background</c> returns, then its task waits and fails when the store
    /// runs it; <c>fail</c> fails at once. <c>ok</c> returns the number of failures that started.
    /// </summary>
    private const string FailingComponent = """
        (component
          (import "host" (func $host))
          (core func $host-core (canon lower (func $host)))
          (core func $return (canon task.return))
          (core module $M
            (import "" "host" (func $host))
            (import "" "return" (func $return))
            (global $count (mut i32) (i32.const 0))
            (func $fail (param $kind i32)
              (global.set $count (i32.add (global.get $count) (i32.const 1)))
              (if (i32.eq (local.get $kind) (i32.const 0)) (then (unreachable)))
              (if (i32.eq (local.get $kind) (i32.const 1)) (then (call $host)))
              (loop $l (br $l)))
            (global $kind (mut i32) (i32.const 0))
            (func (export "background") (param i32) (result i32)
              (global.set $kind (local.get 0))
              (call $return)
              (i32.const 1))
            (func (export "callback") (param i32 i32 i32) (result i32) (call $fail (global.get $kind)) (i32.const 0))
            (func (export "fail") (param i32) (call $fail (local.get 0)))
            (func (export "ok") (result i32) (global.get $count)))
          (core instance $m (instantiate $M (with "" (instance (export "host" (func $host-core)) (export "return" (func $return))))))
          (func (export "background") async (param "kind" u32) (canon lift (core func $m "background") async (callback (core func $m "callback"))))
          (func (export "fail") (param "kind" u32) (canon lift (core func $m "fail")))
          (func (export "ok") (result u32) (canon lift (core func $m "ok"))))
        """;

    [Theory]
    [InlineData("call", 0, -1)]
    [InlineData("call", 0, 0)]
    [InlineData("call", 1, -1)]
    [InlineData("call", 1, 0)]
    [InlineData("call", 2, -1)]
    [InlineData("call", 2, 0)]
    [InlineData("run", 0, -1)]
    [InlineData("run", 0, 0)]
    [InlineData("run", 1, -1)]
    [InlineData("run", 1, 0)]
    [InlineData("run", 2, -1)]
    [InlineData("run", 2, 0)]
    [InlineData("instantiate", 0, -1)]
    [InlineData("instantiate", 0, 0)]
    [InlineData("instantiate", 1, -1)]
    [InlineData("instantiate", 1, 0)]
    [InlineData("instantiate", 2, -1)]
    [InlineData("instantiate", 2, 0)]
    public void Failure_LocksDownTheStore(string entryPoint, int kind, int compilationThreshold)
    {
        // The kinds: a trap, an exception of a function of the host, an interruption
        using var runtime = new WasmRuntime(new WasmRuntimeOptions { CompilationThreshold = compilationThreshold, InterruptionCheckInterval = TimeSpan.FromMilliseconds(1) });
        var interrupt = false;
        using var store = runtime.CreateStore(new WasmStoreOptions
        {
            CheckInterrupt = () =>
            {
                if (interrupt)
                    throw new TimeoutException();
            },
        });
        var instance = store.InstantiateComponent(runtime.CompileComponent(WasmRuntime.WatToWasm(FailingComponent)), new ComponentImports()
            .Define("host", ComponentFunction.FromCallback((context, arguments) => throw new WasmLinkException("of the host"))));
        Assert.Equal(0u, instance.GetFunction("ok")!.Call()!.Value.AsU32());

        interrupt = kind == 2;
        var argument = ComponentValue.FromU32((uint)kind);
        var exception = Assert.ThrowsAny<Exception>(() =>
        {
            switch (entryPoint)
            {
                case "call":
                    instance.GetFunction("fail")!.Call(argument);
                    break;

                case "run":
                    instance.Run(async () =>
                    {
                        instance.GetFunction("background")!.Call(argument);
                        await new TaskCompletionSource().Task;
                        return 0;
                    });
                    break;

                default:
                    var starter = runtime.CompileComponent(WasmRuntime.WatToWasm($"""
                        (component
                          (import "fail" (func $fail (param "kind" u32)))
                          (core func $fail-core (canon lower (func $fail)))
                          (core module $M
                            (import "" "fail" (func $fail (param i32)))
                            (func $start (call $fail (i32.const {kind})))
                            (start $start))
                          (core instance (instantiate $M (with "" (instance (export "fail" (func $fail-core)))))))
                        """));
                    store.InstantiateComponent(starter, new ComponentImports().DefineAll(instance));
                    break;
            }
        });

        Assert.Equal(kind switch { 0 => typeof(WasmTrapException), 1 => typeof(WasmLinkException), _ => typeof(TimeoutException) }, exception.GetType());
        interrupt = false;
        Assert.Contains("locked down", Assert.Throws<WasmTrapException>(() => instance.GetFunction("ok")!.Call()).Message);
        Assert.Contains("locked down", Assert.Throws<WasmTrapException>(() => instance.Run(() => Task.FromResult(0))).Message);
        Assert.Contains("locked down", Assert.Throws<WasmTrapException>(() => store.InstantiateComponent(runtime.CompileComponent(WasmRuntime.WatToWasm("(component)")))).Message);
    }

    [Fact]
    public void FailureOfTheHost_DoesNotLockTheStore()
    {
        using var runtime = new WasmRuntime();
        using var store = runtime.CreateStore();
        var instance = store.InstantiateComponent(runtime.CompileComponent(WasmRuntime.WatToWasm(FailingComponent)), new ComponentImports()
            .Define("host", ComponentFunction.FromCallback((context, arguments) => null)));

        // No code of a component is aborted: the operation of the host fails by itself, and the import is missing
        Assert.Throws<InvalidOperationException>(() => instance.Run<int>(() => throw new InvalidOperationException()));
        Assert.Throws<InvalidOperationException>(() => instance.Run<int>(async () =>
        {
            await Task.Yield();
            throw new InvalidOperationException();
        }));
        Assert.Throws<WasmLinkException>(() => store.InstantiateComponent(runtime.CompileComponent(WasmRuntime.WatToWasm("(component (import \"f\" (func)))"))));
        Assert.Throws<ArgumentException>(() => instance.GetFunction("ok")!.Call(ComponentValue.FromU32(0)));
        Assert.Equal(0u, instance.GetFunction("ok")!.Call()!.Value.AsU32());
    }

    [Theory]
    [InlineData("realloc", -1)]
    [InlineData("realloc", 0)]
    [InlineData("function", -1)]
    [InlineData("function", 0)]
    [InlineData("post-return", -1)]
    [InlineData("post-return", 0)]
    [InlineData("destructor", -1)]
    [InlineData("destructor", 0)]
    [InlineData("callback", -1)]
    [InlineData("callback", 0)]
    [InlineData("host", -1)]
    [InlineData("host", 0)]
    [InlineData("host-async", -1)]
    [InlineData("host-async", 0)]
    [InlineData("host-destructor", -1)]
    [InlineData("host-destructor", 0)]
    public void WebAssemblyException_DoesNotCrossTheBoundaryOfAComponent(string source, int compilationThreshold)
    {
        // A component calls another one, or the host, and catches all the exceptions
        using var runtime = new WasmRuntime(new WasmRuntimeOptions { CompilationThreshold = compilationThreshold });
        var component = runtime.CompileComponent(WasmRuntime.WatToWasm("""
            (component
              (import "host" (func $host))
              (import "host-async" (func $host-async))
              (import "host-resource" (type $host-resource (sub resource)))
              (import "host-new" (func $host-new (result (own $host-resource))))
              (component $C
                (core module $D
                  (tag $e)
                  (func (export "destroy") (param i32) (throw $e)))
                (core instance $d (instantiate $D))
                (type $r (resource (rep i32) (dtor (core func $d "destroy"))))
                (core func $new (canon resource.new $r))
                (core module $M
                  (import "" "new" (func $new (param i32) (result i32)))
                  (tag $e)
                  (memory (export "memory") 1)
                  (func (export "realloc") (param i32 i32 i32 i32) (result i32) (throw $e))
                  (func (export "text") (param i32 i32))
                  (func (export "function") (throw $e))
                  (func (export "nop"))
                  (func (export "throw") (throw $e))
                  (func (export "create") (result i32) (call $new (i32.const 1)))
                  (func (export "yield") (result i32) (i32.const 1))
                  (func (export "callback") (param i32 i32 i32) (result i32) (throw $e)))
                (core instance $m (instantiate $M (with "" (instance (export "new" (func $new))))))
                (export $r-export "r" (type $r))
                (func (export "realloc") (param "text" string) (canon lift (core func $m "text") (memory (core memory $m "memory")) (realloc (core func $m "realloc"))))
                (func (export "function") (canon lift (core func $m "function")))
                (func (export "post-return") (canon lift (core func $m "nop") (post-return (core func $m "throw"))))
                (func (export "create") (result (own $r-export)) (canon lift (core func $m "create")))
                (func (export "callback") async (canon lift (core func $m "yield") async (callback (core func $m "callback")))))
              (instance $c (instantiate $C))
              (alias export $c "r" (type $r))
              (core module $Memory (memory (export "memory") 1))
              (core instance $memory (instantiate $Memory))
              (core func $realloc (canon lower (func $c "realloc") (memory (core memory $memory "memory"))))
              (core func $function (canon lower (func $c "function")))
              (core func $post-return (canon lower (func $c "post-return")))
              (core func $create (canon lower (func $c "create")))
              (core func $callback (canon lower (func $c "callback")))
              (core func $drop (canon resource.drop $r))
              (core func $host-core (canon lower (func $host)))
              (core func $host-async-core (canon lower (func $host-async)))
              (core func $host-new-core (canon lower (func $host-new)))
              (core func $host-drop (canon resource.drop $host-resource))
              (core module $M
                (import "" "realloc" (func $realloc (param i32 i32)))
                (import "" "function" (func $function))
                (import "" "post-return" (func $post-return))
                (import "" "create" (func $create (result i32)))
                (import "" "callback" (func $callback))
                (import "" "drop" (func $drop (param i32)))
                (import "" "host" (func $host))
                (import "" "host-async" (func $host-async))
                (import "" "host-new" (func $host-new (result i32)))
                (import "" "host-drop" (func $host-drop (param i32)))
                (func (export "realloc") (result i32) (block $h (try_table (catch_all $h) (call $realloc (i32.const 0) (i32.const 8))) (return (i32.const 0))) (i32.const 1))
                (func (export "function") (result i32) (block $h (try_table (catch_all $h) (call $function)) (return (i32.const 0))) (i32.const 1))
                (func (export "post-return") (result i32) (block $h (try_table (catch_all $h) (call $post-return)) (return (i32.const 0))) (i32.const 1))
                (func (export "destructor") (result i32) (block $h (try_table (catch_all $h) (call $drop (call $create))) (return (i32.const 0))) (i32.const 1))
                (func (export "callback") (result i32) (block $h (try_table (catch_all $h) (call $callback)) (return (i32.const 0))) (i32.const 1))
                (func (export "host") (result i32) (block $h (try_table (catch_all $h) (call $host)) (return (i32.const 0))) (i32.const 1))
                (func (export "host-async") (result i32) (block $h (try_table (catch_all $h) (call $host-async)) (return (i32.const 0))) (i32.const 1))
                (func (export "host-destructor") (result i32) (block $h (try_table (catch_all $h) (call $host-drop (call $host-new))) (return (i32.const 0))) (i32.const 1)))
              (core instance $m (instantiate $M (with "" (instance
                (export "realloc" (func $realloc))
                (export "function" (func $function))
                (export "post-return" (func $post-return))
                (export "create" (func $create))
                (export "callback" (func $callback))
                (export "drop" (func $drop))
                (export "host" (func $host-core))
                (export "host-async" (func $host-async-core))
                (export "host-new" (func $host-new-core))
                (export "host-drop" (func $host-drop))))))
              (func (export "realloc") (result u32) (canon lift (core func $m "realloc")))
              (func (export "function") (result u32) (canon lift (core func $m "function")))
              (func (export "post-return") (result u32) (canon lift (core func $m "post-return")))
              (func (export "destructor") (result u32) (canon lift (core func $m "destructor")))
              (func (export "callback") async (result u32) (canon lift (core func $m "callback")))
              (func (export "host") (result u32) (canon lift (core func $m "host")))
              (func (export "host-async") (result u32) (canon lift (core func $m "host-async")))
              (func (export "host-destructor") (result u32) (canon lift (core func $m "host-destructor"))))
            """));

        using var store = runtime.CreateStore();
        var exception = new WasmThrowException(store.CreateException(store.CreateTag(new WasmTagType([])), []));
        var type = new ComponentResourceType("r", resource => throw exception);
        var instance = store.InstantiateComponent(component, new ComponentImports()
            .Define("host", ComponentFunction.FromCallback((context, arguments) => throw exception))
            .Define("host-async", ComponentFunction.FromAsyncCallback(async (context, arguments) =>
            {
                await Task.Yield();
                throw exception;
            }))
            .Define("host-resource", type)
            .Define("host-new", ComponentFunction.FromCallback((context, arguments) => ComponentValue.FromResource(new ComponentResource(type, null)))));

        Assert.Contains("an exception escaped a component function", Assert.Throws<WasmTrapException>(() => instance.GetFunction(source)!.Call()).Message);
        Assert.Contains("locked down", Assert.Throws<WasmTrapException>(() => instance.GetFunction(source)!.Call()).Message);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(0)]
    public void WebAssemblyException_OfAStartFunction_IsATrap(int compilationThreshold)
    {
        using var runtime = new WasmRuntime(new WasmRuntimeOptions { CompilationThreshold = compilationThreshold });
        var component = runtime.CompileComponent(WasmRuntime.WatToWasm("""
            (component
              (core module $M (tag $e) (func $start (throw $e)) (start $start))
              (core instance (instantiate $M)))
            """));
        using var store = runtime.CreateStore();
        Assert.Throws<WasmTrapException>(() => store.InstantiateComponent(component));
        Assert.Contains("locked down", Assert.Throws<WasmTrapException>(() => store.InstantiateComponent(component)).Message);
    }

    /// <summary>A component of <paramref name="levels"/> components: each one instantiates the previous one <paramref name="count"/> times.</summary>
    private static string GetNestedInstances(int levels, int count)
    {
        var text = new StringBuilder("(component (component $c0)");
        for (var i = 1; i < levels; i++)
        {
            // The alias of the previous component is an outer alias: its definition is in the scope of the first component
            text.Append(CultureInfo.InvariantCulture, $"(component $c{i} (alias outer 1 {i - 1} (component $previous))").Insert(text.Length, "(instance (instantiate $previous))", count).Append(')');
        }

        return text.Append(CultureInfo.InvariantCulture, $"(instance (instantiate $c{levels - 1})))").ToString();
    }

    [Theory]
    [InlineData(100, false)]
    [InlineData(10_000, true)]
    public void Instantiate_DepthOfTheInstances_IsLimited(int levels, bool traps)
    {
        using var runtime = new WasmRuntime();
        var component = runtime.CompileComponent(WasmRuntime.WatToWasm(GetNestedInstances(levels, count: 1)));
        foreach (var stackSize in new[] { 0, 256 * 1024 })
        {
            Exception? exception = null;
            var thread = new Thread(() =>
            {
                using var store = runtime.CreateStore();
                exception = Record.Exception(() => store.InstantiateComponent(component));
            }, stackSize);
            thread.Start();
            thread.Join();
            if (traps)
            {
                Assert.IsType<WasmTrapException>(exception);
            }
            else if (stackSize == 0)
            {
                Assert.Null(exception);
            }
        }
    }

    [Fact]
    public void Instantiate_NumberOfInstances_IsLimited()
    {
        using var runtime = new WasmRuntime();

        // 1 + (1 + 2 + 4 + 8) instances
        var component = runtime.CompileComponent(WasmRuntime.WatToWasm(GetNestedInstances(4, count: 2)));
        using (var store = runtime.CreateStore(new WasmStoreOptions { MaxComponentInstances = 16 }))
        {
            // The limit applies to each instantiation
            store.InstantiateComponent(component);
            store.InstantiateComponent(component);
        }

        using (var store = runtime.CreateStore(new WasmStoreOptions { MaxComponentInstances = 15 }))
        {
            Assert.Contains("too many instances", Assert.Throws<WasmTrapException>(() => store.InstantiateComponent(component)).Message);
        }

        // 2^40 instances
        component = runtime.CompileComponent(WasmRuntime.WatToWasm(GetNestedInstances(40, count: 2)));
        using (var store = runtime.CreateStore())
        {
            Assert.Contains("too many instances", Assert.Throws<WasmTrapException>(() => store.InstantiateComponent(component)).Message);
        }
    }

    [Fact]
    public void Instantiate_IsInterruptible()
    {
        using var runtime = new WasmRuntime(new WasmRuntimeOptions { InterruptionCheckInterval = TimeSpan.FromMilliseconds(1) });
        var component = runtime.CompileComponent(WasmRuntime.WatToWasm(GetNestedInstances(40, count: 2)));
        using var store = runtime.CreateStore(new WasmStoreOptions { MaxComponentInstances = int.MaxValue, CheckInterrupt = () => throw new TimeoutException() });
        Assert.Throws<TimeoutException>(() => store.InstantiateComponent(component));
    }

    [Theory]
    [InlineData("yields", -1)]
    [InlineData("yields", 0)]
    [InlineData("yields", 100)]
    [InlineData("waits", -1)]
    [InlineData("waits", 0)]
    [InlineData("waits", 100)]
    public void CallbackThatAlwaysYields_IsInterruptible(string name, int compilationThreshold)
    {
        // The code of the component is too short to check the interruption. The call waits for the function that always yields,
        // or it is a synchronous function that waits, on its own stack, while the task of another call always yields
        using var runtime = new WasmRuntime(new WasmRuntimeOptions { CompilationThreshold = compilationThreshold, InterruptionCheckInterval = TimeSpan.FromMilliseconds(1) });
        var component = runtime.CompileComponent(WasmRuntime.WatToWasm("""
            (component
              (core module $Memory (memory (export "memory") 1))
              (core instance $memory (instantiate $Memory))
              (core func $return (canon task.return))
              (core func $set (canon waitable-set.new))
              (core func $wait (canon waitable-set.wait (memory (core memory $memory "memory"))))
              (core module $M
                (import "" "return" (func $return))
                (import "" "set" (func $set (result i32)))
                (import "" "wait" (func $wait (param i32 i32) (result i32)))
                (func (export "background") (result i32) (call $return) (i32.const 1))
                (func (export "yields") (result i32) (i32.const 1))
                (func (export "waits") (drop (call $wait (call $set) (i32.const 0))))
                (func (export "callback") (param i32 i32 i32) (result i32) (i32.const 1)))
              (core instance $m (instantiate $M (with "" (instance (export "return" (func $return)) (export "set" (func $set)) (export "wait" (func $wait))))))
              (func (export "background") async (canon lift (core func $m "background") async (callback (core func $m "callback"))))
              (func (export "yields") async (canon lift (core func $m "yields") async (callback (core func $m "callback"))))
              (func (export "waits") (canon lift (core func $m "waits"))))
            """));
        var interrupt = false;
        using var store = runtime.CreateStore(new WasmStoreOptions
        {
            CheckInterrupt = () =>
            {
                if (Volatile.Read(ref interrupt))
                    throw new TimeoutException();
            },
        });
        var instance = store.InstantiateComponent(component);
        instance.GetFunction("background")!.Call();
        Volatile.Write(ref interrupt, value: true);
        Assert.Throws<TimeoutException>(() => instance.GetFunction(name)!.Call());
        Assert.Contains("locked down", Assert.Throws<WasmTrapException>(() => instance.GetFunction(name)!.Call()).Message);
    }

    [Theory]
    [InlineData("waitable-set.new", "(result i32)", "(drop (call $f))")]
    [InlineData("stream.new $s", "(result i64)", "(drop (call $f))")]
    [InlineData("resource.new $r", "(param i32) (result i32)", "(drop (call $f (i32.const 0)))")]
    [InlineData("error-context.new (memory (core memory $memory \"memory\"))", "(param i32 i32) (result i32)", "(drop (call $f (i32.const 0) (i32.const 0)))")]
    [InlineData("thread.new-indirect $start (core table $table \"table\")", "(param i32 i32) (result i32)", "(drop (call $f (i32.const 0) (i32.const 0)))")]
    public void Handles_AreLimited(string definition, string type, string call)
    {
        using var runtime = new WasmRuntime();
        var component = runtime.CompileComponent(WasmRuntime.WatToWasm($$"""
            (component
              (core module $Memory (memory (export "memory") 1))
              (core instance $memory (instantiate $Memory))
              (core module $Table
                (table (export "table") 1 funcref)
                (func $start (param i32))
                (elem (table 0) (offset (i32.const 0)) func $start))
              (core instance $table (instantiate $Table))
              (core type $start (func (param i32)))
              (type $s (stream u8))
              (type $r (resource (rep i32)))
              (core func $f (canon {{definition}}))
              (core module $M
                (import "" "f" (func $f {{type}}))
                (func (export "f") (param $count i32)
                  (loop $l
                    {{call}}
                    (br_if $l (local.tee $count (i32.sub (local.get $count) (i32.const 1)))))))
              (core instance $m (instantiate $M (with "" (instance (export "f" (func $f))))))
              (func (export "f") (param "count" u32) (canon lift (core func $m "f"))))
            """));

        // The handles of all the instances of the store are counted, and the running call has one (its thread)
        using var store = runtime.CreateStore(new WasmStoreOptions { MaxComponentHandles = 1001 });
        var count = definition.StartsWith("stream", StringComparison.Ordinal) ? 250u : 500u;
        store.InstantiateComponent(component).GetFunction("f")!.Call(ComponentValue.FromU32(count));
        var function = store.InstantiateComponent(component).GetFunction("f")!;
        function.Call(ComponentValue.FromU32(count));
        Assert.Contains("too many handles", Assert.Throws<WasmTrapException>(() => function.Call(ComponentValue.FromU32(1))).Message);
    }

    [Fact]
    public void Handles_DroppedAndCollected_AreNotCounted()
    {
        using var runtime = new WasmRuntime();
        var component = runtime.CompileComponent(WasmRuntime.WatToWasm("""
            (component
              (core func $new (canon waitable-set.new))
              (core func $drop (canon waitable-set.drop))
              (core module $M
                (import "" "new" (func $new (result i32)))
                (import "" "drop" (func $drop (param i32)))
                (func (export "leak") (result i32) (call $new))
                (func (export "drop") (call $drop (call $new))))
              (core instance $m (instantiate $M (with "" (instance (export "new" (func $new)) (export "drop" (func $drop))))))
              (func (export "leak") (result u32) (canon lift (core func $m "leak")))
              (func (export "drop") (canon lift (core func $m "drop"))))
            """));
        using var store = runtime.CreateStore(new WasmStoreOptions { MaxComponentHandles = 10 });
        var drop = store.InstantiateComponent(component).GetFunction("drop")!;
        for (var i = 0; i < 100; i++)
        {
            drop.Call();
        }

        // Each instance keeps a handle, and is collected
        for (var i = 0; i < 100; i++)
        {
            CreateInstance();
            GC.Collect();
            GC.WaitForPendingFinalizers();
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        void CreateInstance() => store.InstantiateComponent(component).GetFunction("leak")!.Call();
    }

    /// <summary>A finalizer of the instance would keep its handles, and the memories they use, for one more collection.</summary>
    [Fact]
    public void Instance_Unused_IsFreedByTheFirstCollection()
    {
        using var runtime = new WasmRuntime();
        using var store = runtime.CreateStore();
        var instance = CreateUnusedInstance();
        GC.Collect();
        Assert.False(instance.IsAlive);

        [MethodImpl(MethodImplOptions.NoInlining)]
        WeakReference CreateUnusedInstance()
        {
            var result = new ComponentInstanceState(((ManagedStore)store).Components);
            result.AddErrorContext(new ComponentErrorContext("message"));
            return new WeakReference(result, trackResurrection: true);
        }
    }

    [Fact]
    public void ErrorContexts_SizeOfTheMessages_IsLimited()
    {
        using var runtime = new WasmRuntime();
        var component = runtime.CompileComponent(WasmRuntime.WatToWasm("""
            (component
              (core module $Memory (memory (export "memory") 1))
              (core instance $memory (instantiate $Memory))
              (core func $new (canon error-context.new (memory (core memory $memory "memory"))))
              (core func $drop (canon error-context.drop))
              (core module $M
                (import "" "new" (func $new (param i32 i32) (result i32)))
                (import "" "drop" (func $drop (param i32)))
                (func (export "new") (result i32) (call $new (i32.const 0) (i32.const 50000)))
                (func (export "give") (param i32) (result i32) (local.get 0))
                (func (export "drop") (param i32) (call $drop (local.get 0))))
              (core instance $m (instantiate $M (with "" (instance (export "new" (func $new)) (export "drop" (func $drop))))))
              (func (export "new") (result error-context) (canon lift (core func $m "new")))
              (func (export "receive") (param "e" error-context) (result u32) (canon lift (core func $m "give")))
              (func (export "drop") (param "index" u32) (canon lift (core func $m "drop"))))
            """));

        // A message has 100,000 bytes
        using var store = runtime.CreateStore(new WasmStoreOptions { MaxComponentErrorContextsSize = 1_050_000 });
        var instance = store.InstantiateComponent(component);
        var errorContext = instance.GetFunction("new")!.Call()!.Value;
        Assert.HasCount(50_000, errorContext.AsErrorContext().DebugMessage);
        for (var i = 0; i < 9; i++)
        {
            instance.GetFunction("new")!.Call();
        }

        instance.GetFunction("drop")!.Call(ComponentValue.FromU32(1));
        Assert.Equal(1u, instance.GetFunction("receive")!.Call(errorContext)!.Value.AsU32());
        Assert.Contains("error contexts of the store are too large", Assert.Throws<WasmTrapException>(() => instance.GetFunction("receive")!.Call(errorContext)).Message);
    }

    /// <summary>
    /// A component that creates threads. <c>create</c> creates suspended threads, which start when they are resumed: <c>resume</c>
    /// starts each one, and they suspend themselves.
    /// </summary>
    private const string ThreadsComponent = """
        (component
          (core module $Table (table (export "table") 1 funcref))
          (core instance $table (instantiate $Table))
          (core type $start (func (param i32)))
          (core func $new (canon thread.new-indirect $start (core table $table "table")))
          (core func $suspend (canon thread.suspend))
          (core func $yield (canon thread.yield))
          (core func $resume-later (canon thread.resume-later))
          (core module $M
            (import "" "table" (table 1 funcref))
            (import "" "new" (func $new (param i32 i32) (result i32)))
            (import "" "suspend" (func $suspend (result i32)))
            (import "" "yield" (func $yield (result i32)))
            (import "" "resume-later" (func $resume-later (param i32)))
            (global $started (mut i32) (i32.const 0))
            (func $start (param i32)
              (global.set $started (i32.add (global.get $started) (i32.const 1)))
              (drop (call $suspend)))
            (elem (table 0) (offset (i32.const 0)) func $start)
            (func (export "create") (param $count i32)
              (loop $l
                (drop (call $new (i32.const 0) (i32.const 0)))
                (br_if $l (local.tee $count (i32.sub (local.get $count) (i32.const 1))))))
            (func (export "resume") (param $count i32) (result i32)
              (loop $l
                (call $resume-later (call $new (i32.const 0) (i32.const 0)))
                (drop (call $yield))
                (br_if $l (local.tee $count (i32.sub (local.get $count) (i32.const 1)))))
              (global.get $started)))
          (core instance $m (instantiate $M (with "" (instance
            (export "table" (table $table "table"))
            (export "new" (func $new))
            (export "suspend" (func $suspend))
            (export "yield" (func $yield))
            (export "resume-later" (func $resume-later))))))
          (func (export "create") (param "count" u32) (canon lift (core func $m "create")))
          (func (export "resume") (param "count" u32) (result u32) (canon lift (core func $m "resume"))))
        """;

    [Theory]
    [InlineData(-1)]
    [InlineData(0)]
    public void Threads_AreLimited(int compilationThreshold)
    {
        using var runtime = new WasmRuntime(new WasmRuntimeOptions { CompilationThreshold = compilationThreshold });
        using var store = runtime.CreateStore(new WasmStoreOptions { MaxComponentThreads = 3 });
        var instance = store.InstantiateComponent(runtime.CompileComponent(WasmRuntime.WatToWasm(ThreadsComponent)));
        var state = ((ManagedStore)store).Components;

        // The threads that are never resumed do not use a thread of the system
        instance.GetFunction("create")!.Call(ComponentValue.FromU32(10_000));
        Assert.Equal(0, state.UsedWorkers);

        Assert.Equal(3u, instance.GetFunction("resume")!.Call(ComponentValue.FromU32(3))!.Value.AsU32());
        Assert.Equal(3, state.UsedWorkers);
        Assert.Contains("too many threads", Assert.Throws<WasmTrapException>(() => instance.GetFunction("resume")!.Call(ComponentValue.FromU32(1))).Message);
    }

    [Fact]
    public void Dispose_EndsTheThreads()
    {
        using var runtime = new WasmRuntime();
        var store = runtime.CreateStore();
        var instance = store.InstantiateComponent(runtime.CompileComponent(WasmRuntime.WatToWasm(ThreadsComponent)));
        var state = ((ManagedStore)store).Components;
        instance.GetFunction("create")!.Call(ComponentValue.FromU32(10));
        instance.GetFunction("resume")!.Call(ComponentValue.FromU32(5));
        Assert.Equal(5, state.UsedWorkers);

        store.Dispose();
        Assert.True(SpinWait.SpinUntil(() => state.UsedWorkers == 0, TimeSpan.FromMinutes(1)));
        Assert.Throws<ObjectDisposedException>(() => instance.GetFunction("create")!.Call(ComponentValue.FromU32(1)));
    }

    [Theory]
    [InlineData("(func (export \"f\") (result i32) (call $return) (i32.or (i32.const 2) (i32.shl (call $set) (i32.const 4))))", "(callback (core func $m \"callback\"))")]
    [InlineData("(func (export \"f\") (drop (call $yield)) (call $return))", "")]
    public void StoreThatIsNotDisposed_IsCollected(string function, string options)
    {
        // A task that waits with its callback does not have a stack, and the thread of the blocked function that ended is idle
        using var runtime = new WasmRuntime();
        var component = runtime.CompileComponent(WasmRuntime.WatToWasm($"""
            (component
              (core func $return (canon task.return))
              (core func $set (canon waitable-set.new))
              (core func $yield (canon thread.yield))
              (core module $M
                (import "" "return" (func $return))
                (import "" "set" (func $set (result i32)))
                (import "" "yield" (func $yield (result i32)))
                {function}
                (func (export "callback") (param i32 i32 i32) (result i32) (i32.const 0)))
              (core instance $m (instantiate $M (with "" (instance (export "return" (func $return)) (export "set" (func $set)) (export "yield" (func $yield))))))
              (func (export "f") async (canon lift (core func $m "f") async {options})))
            """));
        var store = CreateStore();
        for (var i = 0; i < 100 && store.IsAlive; i++)
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
            Thread.Sleep(10);
        }

        Assert.False(store.IsAlive);

        [MethodImpl(MethodImplOptions.NoInlining)]
        WeakReference CreateStore()
        {
            var result = runtime.CreateStore();
            result.InstantiateComponent(component).GetFunction("f")!.Call();
            return new WeakReference(result);
        }
    }

    [Fact]
    public void Threads_Suspensions_DoNotKeepMemory()
    {
        using var runtime = new WasmRuntime();
        var component = runtime.CompileComponent(WasmRuntime.WatToWasm("""
            (component
              (import "measure" (func $measure))
              (core func $measure-core (canon lower (func $measure)))
              (core func $yield (canon thread.yield))
              (core func $return (canon task.return))
              (core module $M
                (import "" "measure" (func $measure))
                (import "" "yield" (func $yield (result i32)))
                (import "" "return" (func $return))
                (func $yields (param $count i32)
                  (loop $l
                    (drop (call $yield))
                    (br_if $l (local.tee $count (i32.sub (local.get $count) (i32.const 1))))))
                (func (export "f")
                  (local $i i32)
                  (call $yields (i32.const 1000))
                  (call $measure)
                  (call $yields (i32.const 400000))
                  (loop $l
                    (call $measure)
                    (call $yields (i32.const 1000))
                    (br_if $l (i32.lt_u (local.tee $i (i32.add (local.get $i) (i32.const 1))) (i32.const 10))))
                  (call $return)))
              (core instance $m (instantiate $M (with "" (instance (export "measure" (func $measure-core)) (export "yield" (func $yield)) (export "return" (func $return))))))
              (func (export "f") async (canon lift (core func $m "f") async)))
            """));
        // The tests that run at the same time allocate too: a leak is in all the attempts. An object of 100 bytes per
        // suspension is 40 MB
        var growths = new List<long>();
        do
        {
            var sizes = new List<long>();
            using var store = runtime.CreateStore();
            store.InstantiateComponent(component, new ComponentImports().Define("measure", ComponentFunction.FromCallback((context, arguments) =>
            {
                sizes.Add(GC.GetTotalMemory(forceFullCollection: true));
                return null;
            }))).GetFunction("f")!.Call();
            growths.Add(sizes.Skip(1).Min() - sizes[0]);
        }
        while (growths[^1] >= 30_000_000 && growths.Count < 10);

        Assert.True(growths[^1] < 30_000_000, string.Join(' ', growths));
    }

    [Theory]
    [InlineData("", false)]
    [InlineData("(core func (canon waitable-set.poll (memory (core memory $memory \"memory\"))))", false)]
    [InlineData("(core func (canon waitable-set.wait (memory (core memory $memory \"memory\"))))", true)]
    [InlineData("(core func (canon subtask.cancel async))", false)]
    [InlineData("(core func (canon subtask.cancel))", true)]
    [InlineData("(core func (canon stream.read $s async (memory (core memory $memory \"memory\"))))", false)]
    [InlineData("(core func (canon stream.read $s (memory (core memory $memory \"memory\"))))", true)]
    [InlineData("(core func (canon stream.cancel-write $s async))", false)]
    [InlineData("(core func (canon stream.cancel-write $s))", true)]
    [InlineData("(core func (canon thread.yield))", true)]
    [InlineData("(core func (canon thread.suspend))", true)]
    [InlineData("(core func (canon thread.suspend-then-resume))", true)]
    [InlineData("(core func (canon lower (func $async) async))", false)]
    [InlineData("(core func (canon lower (func $async)))", true)]
    [InlineData("(core func (canon lower (func $sync)))", false)]
    [InlineData("(core func (canon lower (func $waits \"f\")))", false)]
    [InlineData("(core func (canon lower (func $switches \"f\")))", true)]
    [InlineData("(core func (canon lower (func $calls-switches \"f\")))", true)]
    public void InstanceThatCanBlock(string definition, bool canBlock)
    {
        using var runtime = new WasmRuntime();
        var component = runtime.CompileComponent(WasmRuntime.WatToWasm($"""
            (component
              (import "async" (func $async async))
              (import "sync" (func $sync))
              (core module $Memory (memory (export "memory") 1) (func (export "f")))
              (component $Waits
                (alias outer 1 0 (core module $Memory))
                (core instance $m (instantiate $Memory))
                (core func (canon waitable-set.wait (memory (core memory $m "memory"))))
                (func (export "f") (canon lift (core func $m "f"))))
              (component $Switches
                (alias outer 1 0 (core module $Memory))
                (core instance $m (instantiate $Memory))
                (core func (canon thread.yield-then-resume))
                (func (export "f") (canon lift (core func $m "f"))))
              (component $CallsSwitches
                (import "f" (func $f))
                (alias outer 1 0 (core module $Memory))
                (core instance $m (instantiate $Memory))
                (core func (canon lower (func $f)))
                (func (export "f") (canon lift (core func $m "f"))))
              (instance $waits (instantiate $Waits))
              (instance $switches (instantiate $Switches))
              (instance $calls-switches (instantiate $CallsSwitches (with "f" (func $switches "f"))))
              (core instance $memory (instantiate $Memory))
              (type $s (stream u8))
              {definition})
            """));
        using var store = runtime.CreateStore();
        var instance = store.InstantiateComponent(component, new ComponentImports()
            .Define("async", ComponentFunction.FromAsyncCallback((context, arguments) => default))
            .Define("sync", ComponentFunction.FromCallback((context, arguments) => null)));
        Assert.Equal(canBlock, instance.Value.State!.CanBlock());
        Assert.Equal(canBlock, instance.Value.State!.CanBlock());
    }

    [Theory]
    [InlineData("", -1)]
    [InlineData("", 0)]
    [InlineData("(core func (canon waitable-set.wait (memory (core memory $memory \"memory\"))))", -1)]
    [InlineData("(core func (canon waitable-set.wait (memory (core memory $memory \"memory\"))))", 0)]
    public void CallbackFunctions_WaitWithoutAThread(string definition, int compilationThreshold)
    {
        // Each call waits for a future that the host writes later. The definition says whether the code can block: the calls use
        // the thread of the caller, or a worker until their callback returns
        using var runtime = new WasmRuntime(new WasmRuntimeOptions { CompilationThreshold = compilationThreshold });
        var component = runtime.CompileComponent(WasmRuntime.WatToWasm($"""
            (component
              (type $future (future u32))
              (import "thread" (func $thread))
              (import "done" (func $done (param "value" u32)))
              (core module $Memory (memory (export "memory") 1))
              (core instance $memory (instantiate $Memory))
              (core func $thread-core (canon lower (func $thread)))
              (core func $done-core (canon lower (func $done)))
              (core func $return (canon task.return))
              (core func $set (canon waitable-set.new))
              (core func $join (canon waitable.join))
              (core func $read (canon future.read $future async (memory (core memory $memory "memory"))))
              {definition}
              (core module $M
                (import "" "memory" (memory 1))
                (import "" "thread" (func $thread))
                (import "" "done" (func $done (param i32)))
                (import "" "return" (func $return))
                (import "" "set" (func $set (result i32)))
                (import "" "join" (func $join (param i32 i32)))
                (import "" "read" (func $read (param i32 i32) (result i32)))
                (func (export "f") (param $future i32) (result i32) (local $set i32)
                  (call $thread)
                  (call $return)
                  (drop (call $read (local.get $future) (i32.mul (local.get $future) (i32.const 4))))
                  (local.set $set (call $set))
                  (call $join (local.get $future) (local.get $set))
                  (i32.or (i32.const 2) (i32.shl (local.get $set) (i32.const 4))))
                (func (export "callback") (param $event i32) (param $index i32) (param $payload i32) (result i32)
                  (call $thread)
                  (call $done (i32.load (i32.mul (local.get $index) (i32.const 4))))
                  (i32.const 0)))
              (core instance $m (instantiate $M (with "" (instance
                (export "memory" (memory $memory "memory"))
                (export "thread" (func $thread-core))
                (export "done" (func $done-core))
                (export "return" (func $return))
                (export "set" (func $set))
                (export "join" (func $join))
                (export "read" (func $read))))))
              (func (export "f") async (param "future" $future) (canon lift (core func $m "f") async (callback (core func $m "callback")))))
            """));
        var threads = new HashSet<int>();
        var done = new List<uint>();
        using var store = runtime.CreateStore(new WasmStoreOptions { MaxComponentThreads = 1 });
        var instance = store.InstantiateComponent(component, new ComponentImports()
            .Define("thread", ComponentFunction.FromCallback((context, arguments) =>
            {
                threads.Add(Environment.CurrentManagedThreadId);
                return null;
            }))
            .Define("done", ComponentFunction.FromCallback((context, arguments) =>
            {
                done.Add(arguments[0].AsU32());
                return null;
            })));

        var state = ((ManagedStore)store).Components;
        var writers = new List<ComponentFutureWriter>();
        for (var i = 0; i < 1000; i++)
        {
            writers.Add(ComponentFutureWriter.Create(ComponentValueType.U32, out var readable));
            instance.GetFunction("f")!.Call(readable);
            Assert.Equal(0, state.UsedWorkers);
        }

        Assert.Empty(done);
        instance.Run(async () =>
        {
            for (var i = writers.Count - 1; i >= 0; i--)
            {
                writers[i].Write(ComponentValue.FromU32((uint)i));
            }

            while (done.Count < writers.Count)
            {
                await Task.Yield();
            }

            return 0;
        });

        Assert.Equal(Enumerable.Range(0, writers.Count).Select(i => (uint)i), done.Order());
        Assert.Equal(definition is "", threads.Contains(Environment.CurrentManagedThreadId));
        Assert.Single(threads);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(0)]
    public void HostOperationThatAlwaysYields_DoesNotBlockTheComponents(int compilationThreshold)
    {
        // Each continuation of the operation posts the next one: the threads of the components run between them, and the calls return
        using var runtime = new WasmRuntime(new WasmRuntimeOptions { CompilationThreshold = compilationThreshold });
        var component = runtime.CompileComponent(WasmRuntime.WatToWasm("""
            (component
              (import "start" (func $start))
              (core func $start-core (canon lower (func $start)))
              (core func $return (canon task.return))
              (core func $yield (canon thread.yield))
              (core module $M
                (import "" "start" (func $start))
                (import "" "return" (func $return))
                (import "" "yield" (func $yield (result i32)))
                (func (export "blocks") (call $start) (drop (call $yield)) (drop (call $yield)) (call $return))
                (func (export "waits") (result i32) (call $start) (i32.const 1))
                (func (export "callback") (param i32 i32 i32) (result i32) (call $return) (i32.const 0)))
              (core instance $m (instantiate $M (with "" (instance (export "start" (func $start-core)) (export "return" (func $return)) (export "yield" (func $yield))))))
              (func (export "blocks") async (canon lift (core func $m "blocks") async))
              (func (export "waits") async (canon lift (core func $m "waits") async (callback (core func $m "callback")))))
            """));
        using var store = runtime.CreateStore();
        var count = 0;
        var instance = store.InstantiateComponent(component, new ComponentImports().Define("start", ComponentFunction.FromCallback((context, arguments) =>
        {
            context.RunInBackground(async () =>
            {
                while (!context.StoreDisposedToken.IsCancellationRequested)
                {
                    count++;
                    await Task.Yield();
                }
            });
            return null;
        })));
        instance.GetFunction("blocks")!.Call();
        instance.GetFunction("waits")!.Call();
        Assert.True(count > 2);
    }

    [Fact]
    public void RunInBackground_Exception_EndsTheCall()
    {
        using var runtime = new WasmRuntime();
        var component = runtime.CompileComponent(WasmRuntime.WatToWasm("""
            (component
              (type $future (future))
              (import "start" (func $start (result $future)))
              (core func $start-core (canon lower (func $start)))
              (core func $read (canon future.read $future))
              (core module $M
                (import "" "start" (func $start (result i32)))
                (import "" "read" (func $read (param i32 i32) (result i32)))
                (func (export "f") (drop (call $read (call $start) (i32.const 0)))))
              (core instance $m (instantiate $M (with "" (instance (export "start" (func $start-core)) (export "read" (func $read))))))
              (func (export "f") async (canon lift (core func $m "f"))))
            """));

        // The operation fails, is cancelled, or writes the future
        foreach (var exception in new[] { new InvalidOperationException("background"), new OperationCanceledException(), (Exception?)null })
        {
            using var store = runtime.CreateStore();
            var function = store.InstantiateComponent(component, new ComponentImports().Define("start", ComponentFunction.FromCallback((context, arguments) =>
            {
                var writer = ComponentFutureWriter.Create(elementType: null, out var readable);
                context.RunInBackground(async () =>
                {
                    await Task.Yield();
                    if (exception is not null)
                        throw exception;

                    writer.Write(null);
                });
                return readable;
            }))).GetFunction("f")!;
            switch (exception)
            {
                case InvalidOperationException:
                    Assert.Same(exception, Assert.Throws<InvalidOperationException>(() => function.Call()));
                    Assert.Contains("locked down", Assert.Throws<WasmTrapException>(() => function.Call()).Message);
                    break;
                case OperationCanceledException:
                    Assert.Contains("deadlock", Assert.Throws<WasmTrapException>(() => function.Call()).Message);
                    break;
                default:
                    function.Call();
                    break;
            }
        }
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
    [InlineData("""(component (type $r (resource (rep i32))) (type (stream (borrow $r))))""", "`stream` element type cannot contain a `borrow` type")]
    [InlineData("""(component (type $r (resource (rep i32))) (type (future (borrow $r))))""", "`future` element type cannot contain a `borrow` type")]
    [InlineData("""(component (type $r (resource (rep i32))) (type $t (option (borrow $r))) (type (future (list $t))))""", "`future` element type cannot contain a `borrow` type")]
    [InlineData("""(component (type $s (stream u32)) (core func (canon stream.write $s async)))""", "canonical option `memory` is required")]
    [InlineData("""(component (type $s (stream u32)) (core func (canon stream.read $s async)))""", "canonical option `memory` is required")]
    [InlineData("""(component (type $f (future u32)) (core func (canon future.write $f async)))""", "canonical option `memory` is required")]
    [InlineData("""(component (type $f (future u32)) (core func (canon future.read $f async)))""", "canonical option `memory` is required")]
    [InlineData("""
        (component
          (core module $M (memory (export "memory") 1))
          (core instance $m (instantiate $M))
          (type $s (stream string))
          (core func (canon stream.read $s async (memory (core memory $m "memory")))))
        """, "canonical option `realloc` is required")]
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
    public void Validation_StreamsWithoutElements_DoNotNeedAMemory()
    {
        using var runtime = new WasmRuntime();
        var component = runtime.CompileComponent(WasmRuntime.WatToWasm("""
            (component
              (type $s (stream))
              (type $f (future))
              (core func (canon stream.read $s async))
              (core func (canon stream.write $s async))
              (core func (canon future.read $f async))
              (core func (canon future.write $f async)))
            """));

        Assert.Empty(component.Exports);
    }

    [Theory]
    [InlineData(8, new byte[] { 0x01, 0x0A, 0x7F, 0x80, 0x80, 0x80, 0x80, 0x08 })] // canon context.get i32 0x80000000
    [InlineData(8, new byte[] { 0x01, 0x0B, 0x7F, 0xFF, 0xFF, 0xFF, 0xFF, 0x0F })] // canon context.set i32 0xFFFFFFFF
    [InlineData(6, new byte[] { 0x01, 0x03, 0x02, 0x80, 0x80, 0x80, 0x80, 0x08, 0x00 })] // alias outer 0x80000000 0 (type)
    [InlineData(6, new byte[] { 0x01, 0x03, 0x02, 0x00, 0x80, 0x80, 0x80, 0x80, 0x08 })] // alias outer 0 0x80000000 (type)
    [InlineData(10, new byte[] { 0x01, 0x00, 0x01, 0x61, 0x03, 0x00, 0xFF, 0xFF, 0xFF, 0xFF, 0x0F })] // import "a" (type (eq 0xFFFFFFFF))
    public void Validation_IndexLargerThanInt32(byte section, byte[] content)
    {
        // The type section defines the type 0
        byte[] bytes = [0x00, 0x61, 0x73, 0x6D, 0x0D, 0x00, 0x01, 0x00, 0x07, 0x02, 0x01, 0x7D, section, (byte)content.Length, .. content];
        using var runtime = new WasmRuntime();

        var exception = Assert.Throws<WasmCompileException>(() => runtime.CompileComponent(bytes));
        Assert.Contains("out of bounds", exception.Message);
    }

    [Theory]
    [InlineData("(tuple $t{0})")]
    [InlineData("(option $t{0})")]
    [InlineData("(result (error $t{0}))")]
    [InlineData("(list $t{0})")]
    [InlineData("(list $t{0} 1)")]
    [InlineData("(future $t{0})")]
    [InlineData("(map u8 $t{0})", "u8")]
    [InlineData("(record (field \"f\" $t{0}))")]
    [InlineData("(variant (case \"c\" $t{0}))")]
    [InlineData("(instance (alias outer 1 $t{0} (type $u)) (export \"i\" (instance (type $u))))", "(instance)")]
    [InlineData("(component (alias outer 1 $t{0} (type $u)) (export \"i\" (component (type $u))))", "(component)")]
    public void Validation_NestingOfTheTypes(string type, string first = "u8")
    {
        using var runtime = new WasmRuntime();
        _ = runtime.CompileComponent(Create(100));

        // A recursive validation of these types would overflow the stack
        Assert.Throws<WasmCompileException>(() => runtime.CompileComponent(Create(101)));
        Assert.Throws<WasmCompileException>(() => runtime.CompileComponent(Create(20_000)));

        byte[] Create(int depth)
        {
            var text = new StringBuilder("(component (type $t1 " + first + ")");
            for (var i = 1; i < depth; i++)
            {
                text.Append("(type $t").Append(i + 1).Append(' ').AppendFormat(System.Globalization.CultureInfo.InvariantCulture, type, i).Append(')');
            }

            return WasmRuntime.WatToWasm(text.Append(')').ToString());
        }
    }

    [Theory]
    [InlineData("(type $t0 u8)", "(type $t{1} (result $t{0} (error $t{0})))")]
    [InlineData("(type $t0 u8)", "(type $t{1} (tuple $t{0} $t{0}))")]
    [InlineData("(type $t0 (instance))", "(type $t{1} (instance (alias outer 1 $t{0} (type $u)) (export \"a\" (instance (type $u))) (export \"b\" (instance (type $u)))))")]
    [InlineData("(component $c0 (type $r (resource (rep i32))) (export \"r\" (type $r)))", "(component $c{1} (alias outer 1 $c{0} (component $p)) (instance (instantiate $p)) (instance (instantiate $p)))")]
    [InlineData("(component $c0 (type $r (resource (rep i32))) (export \"r\" (type $r)))", "(component $c{1} (alias outer 1 $c{0} (component $p)) (instance $a (instantiate $p)) (instance $b (instantiate $p)) (export \"a\" (instance $a)) (export \"b\" (instance $b)))")]
    public void Validation_TypesThatDoubleAtEachLevel(string first, string next)
    {
        using var runtime = new WasmRuntime();
        _ = runtime.CompileComponent(Create(8));
        Assert.Throws<WasmCompileException>(() => runtime.CompileComponent(Create(60)));

        byte[] Create(int levels)
        {
            var text = new StringBuilder("(component " + first);
            for (var i = 0; i < levels; i++)
            {
                text.AppendFormat(System.Globalization.CultureInfo.InvariantCulture, next, i, i + 1);
            }

            return WasmRuntime.WatToWasm(text.Append(')').ToString());
        }
    }

    [Fact]
    public void Validation_LargeTypes_AreCompared()
    {
        // The types of the argument and of the import are equal, but they are not the same objects
        var types = new StringBuilder("(type $t0 u8)");
        for (var i = 0; i < 16; i++)
        {
            types.Append(System.Globalization.CultureInfo.InvariantCulture, $"(type $t{i + 1} (result $t{i} (error $t{i})))");
        }

        using var runtime = new WasmRuntime();
        var component = runtime.CompileComponent(WasmRuntime.WatToWasm($$"""
            (component
              {{types}}
              (import "f" (func $f (param "x" $t16)))
              (component $c {{types}} (import "f" (func (param "x" $t16))))
              (instance (instantiate $c (with "f" (func $f)))))
            """));

        Assert.Equal(1, component.Imports.Count);
    }

    [Fact]
    public void HostTypes_AreLimited()
    {
        ComponentValueType nested = ComponentValueType.U8;
        for (var i = 1; i < 100; i++)
        {
            nested = new ComponentTupleType([nested]);
        }

        Assert.Throws<ArgumentException>(() => new ComponentTupleType([nested]));
        Assert.Throws<ArgumentException>(() => new ComponentRecordType([new("a", nested)]));
        Assert.Throws<ArgumentException>(() => new ComponentVariantType([new("a", nested)]));
        Assert.Throws<ArgumentException>(() => new ComponentListType(nested));
        Assert.Throws<ArgumentException>(() => new ComponentOptionType(nested));
        Assert.Throws<ArgumentException>(() => new ComponentResultType(nested, null));
        Assert.Throws<ArgumentException>(() => new ComponentResultType(null, nested));
        Assert.Throws<ArgumentException>(() => new ComponentStreamType(nested));
        Assert.Throws<ArgumentException>(() => new ComponentFutureType(nested));
        Assert.Throws<ArgumentException>(() => new ComponentMapType(ComponentValueType.U8, nested));

        ComponentValueType left = ComponentValueType.U8;
        ComponentValueType right = ComponentValueType.U8;
        for (var i = 0; i < 18; i++)
        {
            left = new ComponentResultType(left, left);
            right = new ComponentResultType(right, right);
        }

        Assert.Equal(left, right);
        Assert.Equal(left.GetHashCode(), right.GetHashCode());
        Assert.NotEqual(left, new ComponentResultType(left, null));

        // The text of a large type is truncated
        Assert.Contains("...", left.ToString());
        Assert.HasCountLessThan(100_000, left.ToString());
        Assert.Throws<ArgumentException>(() => new ComponentTupleType(Enumerable.Repeat(left, 10)));
    }

    [Fact]
    public void Validation_InstancesOfAModule_ShareItsExports()
    {
        var exports = string.Concat(Enumerable.Range(0, 10_000).Select(i => $"(export \"e{i}\" (func $f))"));
        var instances = string.Concat(Enumerable.Repeat("(core instance (instantiate $M))", 4_000));
        var bytes = WasmRuntime.WatToWasm($"(component (core module $M (func $f) {exports}) {instances})");
        using var runtime = new WasmRuntime();

        var allocated = GC.GetAllocatedBytesForCurrentThread();
        _ = runtime.CompileComponent(bytes);
        Assert.True(GC.GetAllocatedBytesForCurrentThread() - allocated < 100_000_000);
    }

    [Fact]
    public void Validation_ManyNamedTypes()
    {
        var types = string.Concat(Enumerable.Range(0, 5_000).Select(i => $"(import \"t{i}\" (type (sub resource)))"));
        var instances = string.Concat(Enumerable.Range(0, 5_000).Select(i => $"(import \"i{i}\" (instance (type $i)))"));
        var bytes = WasmRuntime.WatToWasm($"(component {types} (type $i (instance (export \"r\" (type (sub resource))))) {instances})");
        using var runtime = new WasmRuntime();

        // A copy of the set of the named types for each instance would allocate gigabytes
        var allocated = GC.GetAllocatedBytesForCurrentThread();
        _ = runtime.CompileComponent(bytes);
        Assert.True(GC.GetAllocatedBytesForCurrentThread() - allocated < 200_000_000);
    }

    [Theory]
    [InlineData(0x41)]
    [InlineData(0x42)]
    public void Validation_NestedDeclarations_AreAllocatedAsTheyAreRead(byte kind)
    {
        // Each type declares as many types as the bytes that follow, and the first one is nested
        const int Length = 1_000_000;
        const int Levels = 100;
        var content = new List<byte> { 0x01 };
        for (var i = 0; i < Levels; i++)
        {
            content.AddRange([kind, .. Leb128(Length - (Levels * 5)), 0x01]);
        }

        content.AddRange(Enumerable.Repeat((byte)0xFF, Length - content.Count));
        byte[] bytes = [0x00, 0x61, 0x73, 0x6D, 0x0D, 0x00, 0x01, 0x00, 0x07, .. Leb128(content.Count), .. content];
        using var runtime = new WasmRuntime();

        var allocated = GC.GetAllocatedBytesForCurrentThread();
        Assert.Throws<WasmCompileException>(() => runtime.CompileComponent(bytes));
        Assert.True(GC.GetAllocatedBytesForCurrentThread() - allocated < 50_000_000);

        static byte[] Leb128(int value) => [(byte)(value | 0x80), (byte)((value >> 7) | 0x80), (byte)(value >> 14)];
    }

    [Fact]
    public void Compilation_IsCancelled()
    {
        using var runtime = new WasmRuntime();
        using var source = new CancellationTokenSource();
        var bytes = WasmRuntime.WatToWasm("""(component (type $t (tuple u8 u32)) (import "f" (func (param "x" $t))))""");
        Assert.Equal(1, runtime.CompileComponent(bytes, source.Token).Imports.Count);

        source.Cancel();
        Assert.Throws<OperationCanceledException>(() => runtime.CompileComponent(bytes, source.Token));

        // Each step checks the token
        var context = new CompilationContext(runtime.Options, source.Token);
        Assert.Throws<OperationCanceledException>(() => ComponentDecoder.Decode(bytes, context));
        var ast = ComponentDecoder.Decode(bytes, new CompilationContext(runtime.Options, CancellationToken.None));
        Assert.Throws<OperationCanceledException>(() => ComponentValidator.Validate(ast, new Dictionary<CoreModuleDefinition, WasmModule>(), context));

        // The work of a single definition is not bounded by its size
        var budget = new ComponentValidationBudget(context);
        budget.CountWork(1);
        Assert.Throws<OperationCanceledException>(() => budget.CountWork(10_000));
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

            // The equality of the values is the one of the numbers: 0 equals -0, and the NaN are equal. ListOfNumbers_Memory checks their bits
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
    public static TheoryData<ComponentValue, ComponentValue> EqualFloats => new()
    {
        { ComponentValue.FromF32(0f), ComponentValue.FromF32(-0f) },
        { ComponentValue.FromF64(0d), ComponentValue.FromF64(-0d) },
        { ComponentValue.FromF32(float.NaN), ComponentValue.FromF32(BitConverter.UInt32BitsToSingle(0x7FC00001)) },
        { ComponentValue.FromF32(BitConverter.UInt32BitsToSingle(0x7FC00000)), ComponentValue.FromF32(BitConverter.UInt32BitsToSingle(0xFFC12345)) },
        { ComponentValue.FromF64(double.NaN), ComponentValue.FromF64(BitConverter.UInt64BitsToDouble(0x7FF8000000000001)) },
        { ComponentValue.FromF64(BitConverter.UInt64BitsToDouble(0x7FF8000000000000)), ComponentValue.FromF64(BitConverter.UInt64BitsToDouble(0xFFF8000000012345)) },
    };

    [Theory]
    [MemberData(nameof(EqualFloats))]
    public void Value_EqualFloatsHaveTheSameHashCode(ComponentValue left, ComponentValue right)
    {
        Check(left, right);
        Check(ComponentValue.FromCase("some", left), ComponentValue.FromCase("some", right));
        Check(ComponentValue.FromList([left, right]), ComponentValue.FromList([right, left]));
        Check(ComponentValue.FromRecord(left, ComponentValue.FromU8(1)), ComponentValue.FromRecord(right, ComponentValue.FromU8(1)));

        static void Check(ComponentValue left, ComponentValue right)
        {
            Assert.True(left == right);
            Assert.Equal(left.GetHashCode(), right.GetHashCode());
            Assert.True(new HashSet<ComponentValue> { left }.TryGetValue(right, out _));
            Assert.True(new HashSet<ComponentValue> { right }.TryGetValue(left, out _));
        }
    }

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
    [InlineData("u8", 1, 1, "I32")]
    [InlineData("(tuple u8 u64 u16)", 8, 24, "I32 I64 I32")]
    [InlineData("(option u32)", 4, 8, "I32 I32")]
    [InlineData("(result f32 (error u64))", 8, 16, "I32 I64")]
    [InlineData("(result f32 (error u32))", 4, 8, "I32 I32")]
    [InlineData("(variant (case \"a\" f32) (case \"b\") (case \"c\" (tuple f32 f64)))", 8, 24, "I32 F32 F64")]
    [InlineData("(enum \"a\" \"b\")", 1, 1, "I32")]
    [InlineData("(flags \"a\" \"b\" \"c\" \"d\" \"e\" \"f\" \"g\" \"h\" \"i\")", 2, 2, "I32")]
    [InlineData("(list u16)", 4, 8, "I32 I32")]
    [InlineData("(list u16 3)", 2, 6, "I32 I32 I32")]
    [InlineData("(list u8 16)", 1, 16, "I32 I32 I32 I32 I32 I32 I32 I32 I32 I32 I32 I32 I32 I32 I32 I32")]
    [InlineData("(list u8 17)", 1, 17, "")]
    [InlineData("(list u8 260000000)", 1, 260_000_000, "")]
    [InlineData("(map string u64)", 4, 8, "I32 I32")]
    public void TypeLayout(string type, int alignment, int size, string flatTypes)
    {
        using var runtime = new WasmRuntime();
        var component = runtime.CompileComponent(WasmRuntime.WatToWasm($"(component (type $t {type}) (export \"t\" (type $t)))"));
        using var store = runtime.CreateStore();
        var layout = ((ComponentValueType)store.InstantiateComponent(component).GetType("t")!).GetLayout(is64: false);

        Assert.Equal((ulong)alignment, layout.Alignment);
        Assert.Equal((ulong)size, layout.Size);
        Assert.Equal(flatTypes, string.Join(' ', layout.FlatTypes));
        Assert.Equal(flatTypes.Length == 0 ? 17 : layout.FlatTypes.Length, layout.FlatCount);
    }

    [Fact]
    public void TypeLayout_HugeType_IsSaturated()
    {
        ComponentValueType type = ComponentValueType.U64;
        for (var i = 0; i < 10; i++)
        {
            type = new ComponentTupleType([new ComponentListType(type, int.MaxValue), ComponentValueType.U8]);
        }

        Assert.True(type.GetLayout(is64: false).Size >= 1UL << 32);
        Assert.Equal(17, type.GetLayout(is64: true).FlatCount);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(0)]
    public void Values_NestedTypes(int compilationThreshold)
    {
        // The value is nested as deeply as the types can be, in the flat values and in the memory
        const int Depth = 99;
        var types = new StringBuilder("(type $t1 (tuple u32))");
        for (var i = 1; i < Depth - 1; i++)
        {
            types.Append(System.Globalization.CultureInfo.InvariantCulture, $"(type $t{i + 1} (tuple $t{i}))");
        }

        using var runtime = new WasmRuntime(new WasmRuntimeOptions { CompilationThreshold = compilationThreshold });
        var component = runtime.CompileComponent(WasmRuntime.WatToWasm($$"""
            (component
              (core module $M
                (memory (export "memory") 1)
                (func (export "realloc") (param i32 i32 i32 i32) (result i32) (i32.const 1024))
                (func (export "flat") (param i32) (result i32) (local.get 0))
                (func (export "list") (param i32 i32) (result i32)
                  (i32.store (i32.const 0) (local.get 0))
                  (i32.store (i32.const 4) (local.get 1))
                  (i32.const 0)))
              (core instance $m (instantiate $M))
              {{types}}
              (type $list (list $t{{Depth - 1}}))
              (func (export "flat") (param "x" $t{{Depth - 1}}) (result $t{{Depth - 1}}) (canon lift (core func $m "flat")))
              (func (export "list") (param "x" $list) (result $list) (canon lift (core func $m "list") (memory (core memory $m "memory")) (realloc (core func $m "realloc")))))
            """));

        var value = ComponentValue.FromU32(42);
        for (var i = 1; i < Depth; i++)
        {
            value = ComponentValue.FromRecord(value);
        }

        using var store = runtime.CreateStore();
        var instance = store.InstantiateComponent(component);
        Assert.Equal(value.ToString(), instance.GetFunction("flat")!.Call(value).ToString());
        Assert.Equal(value.ToString(), instance.GetFunction("list")!.Call(ComponentValue.FromList([value, value]))!.Value.AsList()[1].ToString());
    }

    [Theory]
    [InlineData("(list u8 260000000)")]
    [InlineData("(tuple u8 (list u8 100000000))")]
    [InlineData("(record (field \"f\" (list u8 100000000)))")]
    [InlineData("(option (list u8 100000000))")]
    public void FixedLengthList_InAFunctionType_IsNotExpanded(string type)
    {
        using var runtime = new WasmRuntime();
        var component = runtime.CompileComponent(WasmRuntime.WatToWasm($$"""
            (component
              (core module $M
                (memory (export "memory") 1)
                (func (export "realloc") (param i32 i32 i32 i32) (result i32) (i32.const 0))
                (func (export "f") (param i32)))
              (core instance $m (instantiate $M))
              (type $t {{type}})
              (export $u "t" (type $t))
              (func (export "f") (param "x" $u)
                (canon lift (core func $m "f") (memory (core memory $m "memory")) (realloc (core func $m "realloc")))))
            """));
        using var store = runtime.CreateStore();

        var allocated = GC.GetAllocatedBytesForCurrentThread();
        Assert.NotNull(store.InstantiateComponent(component).GetFunction("f"));
        Assert.True(GC.GetAllocatedBytesForCurrentThread() - allocated < 10_000_000);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(0)]
    public void LargeEnum_ListIsInterruptible(int compilationThreshold)
    {
        // When each element costs the number of cases, a call takes minutes
        const int Count = 1_200_000;
        var labels = string.Join(' ', Enumerable.Range(0, 60_000).Select(i => $"\"c{i}\""));

        // The functions of the component do not run long enough to be interrupted: only the conversion of the values is
        using var runtime = new WasmRuntime(new WasmRuntimeOptions { CompilationThreshold = compilationThreshold, InterruptionCheckInterval = TimeSpan.FromHours(1) });
        var component = runtime.CompileComponent(WasmRuntime.WatToWasm($$"""
            (component
              (core module $M
                (memory (export "memory") 64)
                (func (export "realloc") (param i32 i32 i32 i32) (result i32) (i32.const 1024))
                (func (export "get") (result i32)
                  (memory.fill (i32.const 1024) (i32.const 0xE9) (i32.const {{Count * 2}}))
                  (i32.store (i32.const 0) (i32.const 1024))
                  (i32.store (i32.const 4) (i32.const {{Count}}))
                  (i32.const 0))
                (func (export "set") (param i32 i32)))
              (core instance $m (instantiate $M))
              (type $enum (enum {{labels}}))
              (export $e "e" (type $enum))
              (func (export "get") (result (list $e)) (canon lift (core func $m "get") (memory (core memory $m "memory"))))
              (func (export "set") (param "x" (list $e)) (canon lift (core func $m "set") (memory (core memory $m "memory")) (realloc (core func $m "realloc")))))
            """));

        var checks = 0;
        var interrupt = false;
        using var store = runtime.CreateStore(new WasmStoreOptions
        {
            CheckInterrupt = () =>
            {
                checks++;
                if (interrupt)
                    throw new TimeoutException();
            },
        });
        var instance = store.InstantiateComponent(component);
        checks = 0;
        var values = instance.GetFunction("get")!.Call()!.Value;
        Assert.Equal(Count, values.AsList().Count);
        Assert.Equal("c59881", values.AsList()[^1].CaseName);
        Assert.True(checks > 10);

        checks = 0;
        instance.GetFunction("set")!.Call(values);
        Assert.True(checks > 10);

        interrupt = true;
        checks = 0;
        Assert.Throws<TimeoutException>(() => instance.GetFunction("set")!.Call(values));
        Assert.Equal(1, checks);
    }

    [Theory]
    [InlineData("utf16", "0x8000000000000003", true)]
    [InlineData("utf16", "0x8000000000000000", true)]
    [InlineData("utf16", "0x3", false)]
    [InlineData("latin1+utf16", "0x8000000000000003", false)] // The tag of a UTF-16 string
    [InlineData("latin1+utf16", "0xC000000000000003", true)]
    [InlineData("latin1+utf16", "0x4000000000000003", true)]
    [InlineData("utf8", "0x8000000000000003", true)]
    public void Memory64_StringLength(string encoding, string length, bool traps)
    {
        using var runtime = new WasmRuntime();
        var component = runtime.CompileComponent(WasmRuntime.WatToWasm($$"""
            (component
              (core module $M
                (memory (export "memory") i64 1)
                (data (i64.const 1024) "a\00b\00c\00")
                (func (export "get") (result i64)
                  (i64.store (i64.const 0) (i64.const 1024))
                  (i64.store (i64.const 8) (i64.const {{length}}))
                  (i64.const 0)))
              (core instance $m (instantiate $M))
              (func (export "get") (result string)
                (canon lift (core func $m "get") (memory (core memory $m "memory")) string-encoding={{encoding}})))
            """));
        using var store = runtime.CreateStore();
        var get = store.InstantiateComponent(component).GetFunction("get")!;
        if (traps)
        {
            Assert.Contains("string content out-of-bounds", Assert.Throws<WasmTrapException>(() => get.Call()).Message);
        }
        else
        {
            Assert.Equal("abc", get.Call()!.Value.AsString());
        }
    }

    [Theory]
    [InlineData("wait", -1)]
    [InlineData("wait", 0)]
    [InlineData("poll", -1)]
    [InlineData("poll", 0)]
    public void Memory64_WaitableSet_AddressIsNotTruncated(string operation, int compilationThreshold)
    {
        using var runtime = new WasmRuntime(new WasmRuntimeOptions { CompilationThreshold = compilationThreshold });
        var component = runtime.CompileComponent(WasmRuntime.WatToWasm($$"""
            (component
              (core module $Memory (memory (export "memory") i64 1))
              (core instance $memory (instantiate $Memory))
              (type $future (future))
              (core func $new (canon future.new $future))
              (core func $read (canon future.read $future async))
              (core func $drop (canon future.drop-writable $future))
              (core func $write (canon future.write $future async))
              (core func $set-new (canon waitable-set.new))
              (core func $join (canon waitable.join))
              (core func $wait (canon waitable-set.{{operation}} (memory (core memory $memory "memory"))))
              (core module $M
                (import "" "new" (func $new (result i64)))
                (import "" "read" (func $read (param i32 i32) (result i32)))
                (import "" "write" (func $write (param i32 i32) (result i32)))
                (import "" "set-new" (func $set-new (result i32)))
                (import "" "join" (func $join (param i32 i32)))
                (import "" "wait" (func $wait (param i32 i64) (result i32)))
                (func (export "f") (param $address i64) (result i32)
                  (local $ends i64) (local $reader i32) (local $writer i32) (local $set i32)
                  (local.set $ends (call $new))
                  (local.set $reader (i32.wrap_i64 (local.get $ends)))
                  (local.set $writer (i32.wrap_i64 (i64.shr_u (local.get $ends) (i64.const 32))))
                  (local.set $set (call $set-new))
                  (drop (call $read (local.get $reader) (i32.const 0)))
                  (call $join (local.get $reader) (local.get $set))
                  (drop (call $write (local.get $writer) (i32.const 0)))
                  (call $wait (local.get $set) (local.get $address))))
              (core instance $m (instantiate $M (with "" (instance
                (export "new" (func $new)) (export "read" (func $read)) (export "write" (func $write))
                (export "set-new" (func $set-new)) (export "join" (func $join)) (export "wait" (func $wait))))))
              (func (export "f") async (param "address" u64) (result u32) (canon lift (core func $m "f"))))
            """));

        using (var store = runtime.CreateStore())
        {
            // The event FUTURE_READ
            Assert.Equal(4u, store.InstantiateComponent(component).GetFunction("f")!.Call(ComponentValue.FromU64(8))!.Value.AsU32());
        }

        foreach (var address in new[] { 1UL << 32, (1UL << 32) + 8, ulong.MaxValue - 7 })
        {
            using var store = runtime.CreateStore();
            var function = store.InstantiateComponent(component).GetFunction("f")!;
            Assert.Contains("pointer out of bounds of memory", Assert.Throws<WasmTrapException>(() => function.Call(ComponentValue.FromU64(address))).Message);
        }
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(0)]
    public void Table64_NewThread_IndexIsNotTruncated(int compilationThreshold)
    {
        using var runtime = new WasmRuntime(new WasmRuntimeOptions { CompilationThreshold = compilationThreshold });
        var component = runtime.CompileComponent(WasmRuntime.WatToWasm("""
            (component
              (core module $Table
                (table (export "table") i64 1 funcref)
                (func $start (param i32))
                (elem (table 0) (offset (i64.const 0)) func $start))
              (core instance $table (instantiate $Table))
              (core type $start (func (param i32)))
              (core func $new (canon thread.new-indirect $start (core table $table "table")))
              (core module $M
                (import "" "new" (func $new (param i64 i32) (result i32)))
                (func (export "f") (param $index i64)
                  (drop (call $new (local.get $index) (i32.const 0)))))
              (core instance $m (instantiate $M (with "" (instance (export "new" (func $new))))))
              (func (export "f") (param "index" u64) (canon lift (core func $m "f"))))
            """));

        foreach (var index in new[] { 1UL, 1UL << 32, ulong.MaxValue })
        {
            using var store = runtime.CreateStore();
            var function = store.InstantiateComponent(component).GetFunction("f")!;
            Assert.Contains("undefined element", Assert.Throws<WasmTrapException>(() => function.Call(ComponentValue.FromU64(index))).Message);
        }

        using var validStore = runtime.CreateStore();
        _ = validStore.InstantiateComponent(component).GetFunction("f")!.Call(ComponentValue.FromU64(0));
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(0)]
    public void Resources_ResourceDroppedByTheComponent_CannotBeUsedByTheHost(int compilationThreshold)
    {
        using var runtime = new WasmRuntime(new WasmRuntimeOptions { CompilationThreshold = compilationThreshold });
        var component = runtime.CompileComponent(WasmRuntime.WatToWasm("""
            (component
              (type $r (resource (rep i32)))
              (core func $new (canon resource.new $r))
              (core func $drop (canon resource.drop $r))
              (core module $M
                (import "" "new" (func $new (param i32) (result i32)))
                (import "" "drop" (func $drop (param i32)))
                (func (export "create") (result i32) (call $new (i32.const 42)))
                (func (export "drop") (param i32) (call $drop (local.get 0)))
                (func (export "get") (param i32) (result i32) (local.get 0)))
              (core instance $m (instantiate $M (with "" (instance (export "new" (func $new)) (export "drop" (func $drop))))))
              (export $r-export "r" (type $r))
              (func (export "create") (result (own $r-export)) (canon lift (core func $m "create")))
              (func (export "drop") (param "r" (own $r-export)) (canon lift (core func $m "drop")))
              (func (export "get") (param "r" (borrow $r-export)) (result u32) (canon lift (core func $m "get"))))
            """));

        foreach (var function in new[] { "get", "drop" })
        {
            using var store = runtime.CreateStore();
            var instance = store.InstantiateComponent(component);
            var resource = instance.GetFunction("create")!.Call()!.Value;
            Assert.Equal(42u, instance.GetFunction("get")!.Call(resource)!.Value.AsU32());
            instance.GetFunction("drop")!.Call(resource);
            Assert.Contains("the resource is dropped", Assert.Throws<WasmTrapException>(() => instance.GetFunction(function)!.Call(resource)).Message);
        }
    }

    [Fact]
    public void Resources_WideRepresentation_IsStoredInTheMemory()
    {
        // The component receives the representation of its own resource, an i64, as the first of 17 parameters: they are in the memory
        var parameters = string.Join(' ', Enumerable.Range(0, 16).Select(i => $"(param \"p{i}\" u32)"));
        using var runtime = new WasmRuntime();
        var component = runtime.CompileComponent(WasmRuntime.WatToWasm($$"""
            (component
              (type $r (resource (rep i64)))
              (core func $new (canon resource.new $r))
              (core module $M
                (import "" "new" (func $new (param i64) (result i32)))
                (memory (export "memory") 1)
                (func (export "realloc") (param i32 i32 i32 i32) (result i32) (i32.const 1024))
                (func (export "create") (result i32) (call $new (i64.const 0x100000002)))
                (func (export "get") (param i32) (result i64) (i64.add (i64.load (local.get 0)) (i64.load32_u offset=8 (local.get 0))))
                (func (export "option") (param i32 i64) (result i64) (local.get 1)))
              (core instance $m (instantiate $M (with "" (instance (export "new" (func $new))))))
              (export $r-export "r" (type $r))
              (func (export "create") (result (own $r-export)) (canon lift (core func $m "create")))
              (func (export "get") (param "r" (borrow $r-export)) {{parameters}} (result u64)
                (canon lift (core func $m "get") (memory (core memory $m "memory")) (realloc (core func $m "realloc"))))
              (func (export "option") (param "r" (option (borrow $r-export))) (result u64) (canon lift (core func $m "option"))))
            """));
        using var store = runtime.CreateStore();
        var instance = store.InstantiateComponent(component);
        var resource = instance.GetFunction("create")!.Call()!.Value;

        Assert.Equal(0x100000009UL, instance.GetFunction("get")!.Call([resource, .. Enumerable.Repeat(ComponentValue.FromU32(7), 16)])!.Value.AsU64());
        Assert.Equal(0x100000002UL, instance.GetFunction("option")!.Call(ComponentValue.Some(resource))!.Value.AsU64());
        Assert.Equal(0UL, instance.GetFunction("option")!.Call(ComponentValue.NoneValue)!.Value.AsU64());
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

    private const string StreamsComponent = """
        (component
          (type $s (stream u8))
          (core module $Memory
            (memory (export "memory") 1)
            (data (i32.const 0) "0123456789abcdefghijklmnopqrstuvwxyz"))
          (core instance $memory (instantiate $Memory))
          (core func $new (canon stream.new $s))
          (core func $write (canon stream.write $s (memory (core memory $memory "memory"))))
          (core func $read (canon stream.read $s (memory (core memory $memory "memory"))))
          (core func $drop-readable (canon stream.drop-readable $s))
          (core func $drop-writable (canon stream.drop-writable $s))
          (core func $return (canon task.return (result $s)))
          (core func $return-count (canon task.return (result u32)))
          (core module $M
            (import "" "memory" (memory 1))
            (import "" "new" (func $new (result i64)))
            (import "" "write" (func $write (param i32 i32 i32) (result i32)))
            (import "" "read" (func $read (param i32 i32 i32) (result i32)))
            (import "" "drop-readable" (func $drop-readable (param i32)))
            (import "" "drop-writable" (func $drop-writable (param i32)))
            (import "" "return" (func $return (param i32)))
            (import "" "return-count" (func $return-count (param i32)))
            (func (export "produce")
              (local $ends i64) (local $writer i32) (local $count i32) (local $result i32)
              (local.set $ends (call $new))
              (local.set $writer (i32.wrap_i64 (i64.shr_u (local.get $ends) (i64.const 32))))
              (call $return (i32.wrap_i64 (local.get $ends)))
              (loop $l
                (local.set $result (call $write (local.get $writer) (local.get $count) (i32.sub (i32.const 36) (local.get $count))))
                (local.set $count (i32.add (local.get $count) (i32.shr_u (local.get $result) (i32.const 4))))
                (br_if $l (i32.and (i32.eqz (i32.and (local.get $result) (i32.const 15))) (i32.lt_u (local.get $count) (i32.const 36)))))
              (call $drop-writable (local.get $writer)))
            (func (export "consume") (param $reader i32)
              (local $count i32) (local $result i32)
              (loop $l
                (local.set $result (call $read (local.get $reader) (i32.add (i32.const 1024) (local.get $count)) (i32.const 7)))
                (local.set $count (i32.add (local.get $count) (i32.shr_u (local.get $result) (i32.const 4))))
                (br_if $l (i32.eqz (i32.and (local.get $result) (i32.const 15)))))
              (call $drop-readable (local.get $reader))
              (call $return-count (local.get $count)))
            (func (export "get") (param i32) (result i32) (i32.load8_u (local.get 0))))
          (core instance $m (instantiate $M (with "" (instance
            (export "memory" (memory $memory "memory"))
            (export "new" (func $new))
            (export "write" (func $write))
            (export "read" (func $read))
            (export "drop-readable" (func $drop-readable))
            (export "drop-writable" (func $drop-writable))
            (export "return" (func $return))
            (export "return-count" (func $return-count))))))
          (func (export "produce") async (result $s) (canon lift (core func $m "produce") async))
          (func (export "consume") async (param "s" $s) (result u32) (canon lift (core func $m "consume") async))
          (func (export "get") (param "address" u32) (result u8) (canon lift (core func $m "get"))))
        """;

    [Theory]
    [InlineData(5, -1)]
    [InlineData(5, 0)]
    [InlineData(100, -1)]
    [InlineData(100, 0)]
    public void Streams_BytesFromAComponentToTheHost(int bufferSize, int compilationThreshold)
    {
        // The bytes do not become values: a limit of 0 byte for the values does not stop the copy
        using var runtime = new WasmRuntime(new WasmRuntimeOptions { CompilationThreshold = compilationThreshold });
        using var store = runtime.CreateStore(new WasmStoreOptions { MaxComponentValuesSize = 0 });
        var instance = store.InstantiateComponent(runtime.CompileComponent(WasmRuntime.WatToWasm(StreamsComponent)));
        var (text, last) = instance.Run(async () =>
        {
            using var reader = instance.GetFunction("produce")!.Call()!.Value.AsStreamReader();
            var buffer = new byte[bufferSize];
            var result = new StringBuilder();
            int read;
            while ((read = await reader.ReadAsync(buffer)) > 0)
            {
                result.Append(Encoding.ASCII.GetString(buffer, 0, read));
            }

            Assert.True(reader.IsCompleted);
            return (result.ToString(), await reader.ReadAsync(buffer));
        });
        Assert.Equal("0123456789abcdefghijklmnopqrstuvwxyz", text);
        Assert.Equal(0, last);
    }

    [Fact]
    public void Streams_ValuesFromAComponentToTheHost()
    {
        using var runtime = new WasmRuntime();
        using var store = runtime.CreateStore();
        var instance = store.InstantiateComponent(runtime.CompileComponent(WasmRuntime.WatToWasm(StreamsComponent)));
        var bytes = instance.Run(async () =>
        {
            // The two kinds of reads can be mixed
            using var reader = instance.GetFunction("produce")!.Call()!.Value.AsStreamReader();
            var first = await reader.ReadAsync(3);
            var buffer = new byte[4];
            Assert.Equal(4, await reader.ReadAsync(buffer));
            var second = await reader.ReadAsync(2);
            return (byte[])[.. first.Select(value => value.AsU8()), .. buffer, .. second.Select(value => value.AsU8())];
        });
        Assert.Equal("012345678", Encoding.ASCII.GetString(bytes));
    }

    [Theory]
    [InlineData(true, -1)]
    [InlineData(true, 0)]
    [InlineData(false, -1)]
    [InlineData(false, 0)]
    public void Streams_BytesFromTheHostToAComponent(bool values, int compilationThreshold)
    {
        using var runtime = new WasmRuntime(new WasmRuntimeOptions { CompilationThreshold = compilationThreshold });
        using var store = runtime.CreateStore(new WasmStoreOptions { MaxComponentValuesSize = 0 });
        var instance = store.InstantiateComponent(runtime.CompileComponent(WasmRuntime.WatToWasm(StreamsComponent)));
        var bytes = Encoding.ASCII.GetBytes("the bytes of the host");
        var count = instance.Run(async () =>
        {
            var writer = ComponentStreamWriter.Create(ComponentValueType.U8, out var readable);
            var write = WriteAsync();
            var result = instance.GetFunction("consume")!.Call(readable)!.Value.AsU32();
            Assert.Equal(bytes.Length, await write);
            return result;

            async Task<int> WriteAsync()
            {
                var written = values ? await writer.WriteAsync(bytes.Select(ComponentValue.FromU8).ToArray()) : await writer.WriteAsync(bytes);
                writer.Dispose();
                return written;
            }
        });

        Assert.Equal((uint)bytes.Length, count);
        Assert.Equal(bytes, Enumerable.Range(0, bytes.Length).Select(i => instance.GetFunction("get")!.Call(ComponentValue.FromU32((uint)(1024 + i)))!.Value.AsU8()));
    }

    [Fact]
    public void Streams_BytesBetweenTwoEndsOfTheHost()
    {
        using var runtime = new WasmRuntime();
        using var store = runtime.CreateStore();
        var instance = store.InstantiateComponent(runtime.CompileComponent(WasmRuntime.WatToWasm("(component)")));
        instance.Run(async () =>
        {
            foreach (var values in new[] { true, false })
            {
                using var writer = ComponentStreamWriter.Create(ComponentValueType.U8, out var readable);
                using var reader = readable.AsStreamReader();
                byte[] bytes = [1, 2, 3, 4, 5];
                var write = values ? writer.WriteAsync(bytes.Select(ComponentValue.FromU8).ToArray()) : writer.WriteAsync(bytes);
                var buffer = new byte[3];
                Assert.Equal(3, await reader.ReadAsync(buffer));
                Assert.Equal([1, 2, 3], buffer);
                Assert.Equal([4, 5], (await reader.ReadAsync(10)).Select(value => value.AsU8()));
                Assert.Equal(5, await write);
            }

            return 0;
        });
    }

    [Fact]
    public void Streams_OverlappingOperationsOfTheHost_AreRefused()
    {
        using var runtime = new WasmRuntime();
        using var store = runtime.CreateStore();
        var instance = store.InstantiateComponent(runtime.CompileComponent(WasmRuntime.WatToWasm("(component)")));
        instance.Run(async () =>
        {
            using var writer = ComponentStreamWriter.Create(ComponentValueType.U8, out var readable);
            using var reader = readable.AsStreamReader();
            var write = writer.WriteAsync(new byte[] { 1, 2, 3 }).AsTask();
            await Assert.ThrowsAsync<InvalidOperationException>(() => writer.WriteAsync(new byte[] { 4 }).AsTask());
            await Assert.ThrowsAsync<InvalidOperationException>(() => writer.WriteAsync([ComponentValue.FromU8(4)]).AsTask());
            Assert.False(write.IsCompleted);

            // The refused operations do not change the stream
            Assert.Equal([1, 2], (await reader.ReadAsync(2)).Select(value => value.AsU8()));
            Assert.Equal([3], (await reader.ReadAsync(2)).Select(value => value.AsU8()));
            Assert.Equal(3, await write);

            var read = reader.ReadAsync(2).AsTask();
            await Assert.ThrowsAsync<InvalidOperationException>(() => reader.ReadAsync(2).AsTask());
            await Assert.ThrowsAsync<InvalidOperationException>(() => reader.ReadAsync(new byte[2]).AsTask());
            Assert.Equal(2, await writer.WriteAsync(new byte[] { 5, 6 }));
            Assert.Equal([5, 6], (await read).Select(value => value.AsU8()));

            var futureWriter = ComponentFutureWriter.Create(ComponentValueType.U8, out var future);
            using var futureReader = future.AsFutureReader();
            var futureRead = futureReader.ReadAsync().AsTask();
            await Assert.ThrowsAsync<InvalidOperationException>(() => futureReader.ReadAsync().AsTask());
            futureWriter.Write(ComponentValue.FromU8(7));
            Assert.Equal(7, (await futureRead)!.Value.AsU8());
            return 0;
        });
    }

    [Fact]
    public void Streams_CancellationOnAnotherThread_RunsOnTheThreadOfTheStore()
    {
        using var runtime = new WasmRuntime();
        using var store = runtime.CreateStore();
        var instance = store.InstantiateComponent(runtime.CompileComponent(WasmRuntime.WatToWasm("(component)")));
        instance.Run(async () =>
        {
            using var writer = ComponentStreamWriter.Create(ComponentValueType.U8, out var readable);
            using var reader = readable.AsStreamReader();
            using var cancellation = new CancellationTokenSource();
            var write = writer.WriteAsync(new byte[] { 1, 2, 3 }, cancellation.Token);
            var end = ((StreamOrFutureEnd)readable.Object!).Other!;
            Assert.Equal(StreamOrFutureEnd.EndState.Copying, end.State);

            // The thread of the store is busy: the state of the stream does not change under it
            var thread = new Thread(cancellation.Cancel);
            thread.Start();
            thread.Join();
            Assert.Equal(StreamOrFutureEnd.EndState.Copying, end.State);
            Assert.False(end.HasPendingEvent());

            Assert.Equal(0, await write);
            Assert.Equal(StreamOrFutureEnd.EndState.Idle, end.State);

            // A cancellation that comes after the end of a copy does not cancel the next one
            using var lateCancellation = new CancellationTokenSource();
            var first = writer.WriteAsync(new byte[] { 4 }, lateCancellation.Token);
            var buffer = new byte[1];
            var read = reader.ReadAsync(buffer);
            await lateCancellation.CancelAsync();
            await first;
            Assert.Equal(1, await read);
            var second = writer.WriteAsync(new byte[] { 5 });
            await Task.Yield();
            Assert.Equal(1, await reader.ReadAsync(buffer));
            Assert.Equal(1, await second);
            Assert.Equal(5, buffer[0]);
            return 0;
        });
    }

    [Fact]
    public void Streams_WaitForReader()
    {
        #region Component_StreamWaitForReader
        using var runtime = new WasmRuntime();

        // A component that receives a stream, and reads 4 bytes when the host calls the function read
        var component = runtime.CompileComponent(WasmRuntime.WatToWasm("""
            (component
              (type $bytes (stream u8))
              (core module $Memory (memory (export "memory") 1))
              (core instance $memory (instantiate $Memory))
              (core func $read (canon stream.read $bytes (memory (core memory $memory "memory"))))
              (core module $M
                (import "" "memory" (memory 1))
                (import "" "read" (func $read (param i32 i32 i32) (result i32)))
                (global $stream (mut i32) (i32.const 0))
                (func (export "open") (param i32) (global.set $stream (local.get 0)))
                (func (export "read") (result i32)
                  (drop (call $read (global.get $stream) (i32.const 0) (i32.const 4)))
                  (i32.load (i32.const 0))))
              (core instance $m (instantiate $M (with "" (instance
                (export "memory" (memory $memory "memory"))
                (export "read" (func $read))))))
              (func (export "open") (param "bytes" $bytes) (canon lift (core func $m "open")))
              (func (export "read") async (result u32) (canon lift (core func $m "read"))))
            """));

        using var store = runtime.CreateStore();
        var instance = store.InstantiateComponent(component);
        using var file = new MemoryStream([1, 0, 0, 0, 2, 0, 0, 0]);
        var result = instance.Run(async () =>
        {
            using var writer = ComponentStreamWriter.Create(ComponentValueType.U8, out var readable);
            instance.GetFunction("open")!.Call(readable);

            // The file is read when the component reads the stream, not before
            var copy = CopyAsync(writer);
            Assert.Equal(0, file.Position);

            var value = instance.GetFunction("read")!.Call()!.Value.AsU32();
            Assert.Equal(4, file.Position);
            writer.Dispose();
            await copy;
            return value;
        });

        async Task CopyAsync(ComponentStreamWriter writer)
        {
            var buffer = new byte[4];
            while (await writer.WaitForReaderAsync())
            {
                var count = await file.ReadAsync(buffer);
                if (count == 0)
                    break;

                await writer.WriteAsync(buffer.AsMemory(0, count));
            }
        }

        Assert.Equal(1u, result);
        #endregion
    }

    /// <summary>A component that gives its built-in functions on a stream, which it receives, to the host.</summary>
    private const string StreamReadsComponent = """
        (component
          (type $s (stream u8))
          (core module $Memory (memory (export "memory") 1))
          (core instance $memory (instantiate $Memory))
          (core func $read (canon stream.read $s async (memory (core memory $memory "memory"))))
          (core func $cancel (canon stream.cancel-read $s async))
          (core func $drop (canon stream.drop-readable $s))
          (core func $set-new (canon waitable-set.new))
          (core func $join (canon waitable.join))
          (core func $poll (canon waitable-set.poll (memory (core memory $memory "memory"))))
          (core module $M
            (import "" "memory" (memory 1))
            (import "" "read" (func $read (param i32 i32 i32) (result i32)))
            (import "" "cancel" (func $cancel (param i32) (result i32)))
            (import "" "drop" (func $drop (param i32)))
            (import "" "set-new" (func $set-new (result i32)))
            (import "" "join" (func $join (param i32 i32)))
            (import "" "poll" (func $poll (param i32 i32) (result i32)))
            (global $s (mut i32) (i32.const 0))
            (global $set (mut i32) (i32.const 0))
            (func (export "open") (param i32)
              (global.set $s (local.get 0))
              (global.set $set (call $set-new))
              (call $join (global.get $s) (global.get $set)))
            (func (export "read") (param i32) (result i32) (call $read (global.get $s) (i32.const 0) (local.get 0)))
            (func (export "cancel") (result i32) (call $cancel (global.get $s)))
            (func (export "drop") (call $drop (global.get $s)))
            (func (export "poll") (result i32)
              (if (result i32) (i32.eqz (call $poll (global.get $set) (i32.const 1024)))
                (then (i32.const -1))
                (else (i32.load (i32.const 1028)))))
            (func (export "get") (param i32) (result i32) (i32.load8_u (local.get 0))))
          (core instance $m (instantiate $M (with "" (instance
            (export "memory" (memory $memory "memory"))
            (export "read" (func $read))
            (export "cancel" (func $cancel))
            (export "drop" (func $drop))
            (export "set-new" (func $set-new))
            (export "join" (func $join))
            (export "poll" (func $poll))))))
          (func (export "open") (param "s" $s) (canon lift (core func $m "open")))
          (func (export "read") (param "length" u32) (result u32) (canon lift (core func $m "read")))
          (func (export "cancel") (result u32) (canon lift (core func $m "cancel")))
          (func (export "drop") (canon lift (core func $m "drop")))
          (func (export "poll") (result u32) (canon lift (core func $m "poll")))
          (func (export "get") (param "address" u32) (result u8) (canon lift (core func $m "get"))))
        """;

    [Theory]
    [InlineData(-1)]
    [InlineData(0)]
    public void Streams_WaitForReader_ReadsOfAComponent(int compilationThreshold)
    {
        const uint Blocked = uint.MaxValue;
        const uint Cancelled = 2;
        using var runtime = new WasmRuntime(new WasmRuntimeOptions { CompilationThreshold = compilationThreshold });
        using var store = runtime.CreateStore();
        var instance = store.InstantiateComponent(runtime.CompileComponent(WasmRuntime.WatToWasm(StreamReadsComponent)));
        uint Call(string name, params uint[] arguments) => instance.GetFunction(name)!.Call(arguments.Select(ComponentValue.FromU32).ToArray())?.AsU32() ?? 0;
        instance.Run(async () =>
        {
            using var writer = ComponentStreamWriter.Create(ComponentValueType.U8, out var readable);
            instance.GetFunction("open")!.Call(readable);

            // The continuation of a wait that ends during a call runs before the call returns, on the thread of the store
            var wait = WaitAsync();
            Assert.False(wait.IsCompleted);
            Assert.Equal(Blocked, Call("read", 4));
            Assert.True(wait.IsCompleted);
            Assert.Equal((true, Environment.CurrentManagedThreadId), await wait);

            // The read still waits, and nothing is changed by another wait
            Assert.Equal(Blocked, Call("poll"));
            Assert.True(await writer.WaitForReaderAsync());
            Assert.Equal(Blocked, Call("poll"));

            // The read received two bytes: it does not ask for the other ones, even if it has room for them
            Assert.Equal(2, await writer.WriteAsync(new byte[] { 1, 2 }));
            var next = writer.WaitForReaderAsync().AsTask();
            Assert.False(next.IsCompleted);
            Assert.Equal(2u << 4, Call("poll"));
            Assert.False(next.IsCompleted);

            // A read that is cancelled before the continuation runs is not a request
            using (var cancellation = new CancellationTokenSource())
            {
                Assert.Equal(Blocked, Call("read", 4));
                Assert.True(await next);
                Assert.Equal(Cancelled, Call("cancel"));
                next = writer.WaitForReaderAsync(cancellation.Token).AsTask();
                Assert.False(next.IsCompleted);

                // The token is cancelled on another thread: the wait ends on the thread of the store
                var thread = new Thread(cancellation.Cancel);
                thread.Start();
                thread.Join();
                Assert.False(next.IsCompleted);
                Assert.False(await next);
                Assert.False(writer.IsReaderDropped);
                Assert.False(await writer.WaitForReaderAsync(cancellation.Token));
            }

            // A read of zero byte asks whether the stream is ready: the write completes it, then waits for the read of the bytes
            next = writer.WaitForReaderAsync().AsTask();
            Assert.Equal(Blocked, Call("read", 0));
            Assert.True(await next);
            Assert.Equal(Blocked, Call("poll"));
            var write = writer.WriteAsync(new byte[] { 7, 8, 9 }).AsTask();
            Assert.False(write.IsCompleted);
            Assert.Equal(0u, Call("poll"));
            Assert.Equal(3u << 4, Call("read", 100));
            Assert.Equal(3, await write);
            Assert.Equal([7u, 8u, 9u], Enumerable.Range(0, 3).Select(i => (uint)instance.GetFunction("get")!.Call(ComponentValue.FromU32((uint)i))!.Value.AsU8()));

            // Several waits
            var first = writer.WaitForReaderAsync().AsTask();
            var second = writer.WaitForReaderAsync().AsTask();
            Call("drop");
            Assert.False(await first);
            Assert.False(await second);
            Assert.True(writer.IsReaderDropped);
            Assert.False(await writer.WaitForReaderAsync());
            return 0;

            async Task<(bool Result, int ThreadId)> WaitAsync()
            {
                var result = await writer.WaitForReaderAsync();
                return (result, Environment.CurrentManagedThreadId);
            }
        });
    }

    [Fact]
    public void Streams_WaitForReader_ReadCancelledBeforeTheContinuation()
    {
        using var runtime = new WasmRuntime();
        using var store = runtime.CreateStore();
        var instance = store.InstantiateComponent(runtime.CompileComponent(WasmRuntime.WatToWasm("(component)")));
        instance.Run(async () =>
        {
            using var writer = ComponentStreamWriter.Create(ComponentValueType.U8, out var readable);
            var wait = writer.WaitForReaderAsync().AsTask();
            var end = (ReadableStreamEnd)readable.Object!;
            end.Copy(new HostWritableByteBuffer(ComponentValueType.U8, new byte[4]));
            end.Cancel();
            _ = end.GetPendingEvent();
            await Task.Yield();
            await Task.Yield();
            Assert.False(wait.IsCompleted);

            // The writer can be disposed while it waits
            writer.Dispose();
            Assert.False(await wait);
            await Assert.ThrowsAsync<ObjectDisposedException>(async () => await writer.WaitForReaderAsync());
            return 0;
        });
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Streams_WaitForReader_ForwardedStream(bool waitsBeforeTheForward)
    {
        // The component forwards the stream of the host to another one, whose reader already waits
        using var runtime = new WasmRuntime();
        using var store = runtime.CreateStore();
        var instance = store.InstantiateComponent(runtime.CompileComponent(WasmRuntime.WatToWasm("(component)")));
        instance.Run(async () =>
        {
            using var writer = ComponentStreamWriter.Create(ComponentValueType.U8, out var source);
            var (destination, destinationWriter) = ComponentStreams.NewStream(ComponentValueType.U8, owner: null);
            using var reader = new ComponentStreamReader(destination);
            var buffer = new byte[4];
            var read = reader.ReadAsync(buffer).AsTask();
            var wait = waitsBeforeTheForward ? writer.WaitForReaderAsync().AsTask() : null;
            StreamOrFutureEnd.Forward((ReadableStreamEnd)source.Object!, destinationWriter);
            Assert.True(await (wait ?? writer.WaitForReaderAsync().AsTask()));
            Assert.False(read.IsCompleted);
            Assert.Equal(1, await writer.WriteAsync(new byte[] { 5 }));
            Assert.Equal(1, await read);
            Assert.Equal(5, buffer[0]);
            return 0;
        });
    }

    [Theory]
    [InlineData("(stream)", 0)]
    [InlineData("(stream u8)", 1)]
    [InlineData("(stream s8)", 1)]
    [InlineData("(stream u16)", 2)]
    [InlineData("(stream s32)", 4)]
    [InlineData("(stream u64)", 8)]
    public void Streams_IntegersBetweenComponents_AreNotConverted(string type, int elementSize)
    {
        // The component reads what it writes, in two parts, to a range of its memory that overlaps the source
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
                (import "" "memory" (memory 1))
                (import "" "new" (func $new (result i64)))
                (import "" "write" (func $write (param i32 i32 i32) (result i32)))
                (import "" "read" (func $read (param i32 i32 i32) (result i32)))
                (func (export "copy") (result i32)
                  (local $ends i64) (local $i i32)
                  (loop $l
                    (i32.store8 (local.get $i) (i32.mul (local.get $i) (i32.const 7)))
                    (br_if $l (i32.lt_u (local.tee $i (i32.add (local.get $i) (i32.const 1))) (i32.const 8000))))
                  (local.set $ends (call $new))
                  (drop (call $write (i32.wrap_i64 (i64.shr_u (local.get $ends) (i64.const 32))) (i32.const 0) (i32.const 1000)))
                  (i32.add
                    (i32.shr_u (call $read (i32.wrap_i64 (local.get $ends)) (i32.const 8192) (i32.const 990)) (i32.const 4))
                    (i32.shr_u (call $read (i32.wrap_i64 (local.get $ends)) (i32.const {{992 * elementSize}}) (i32.const 990)) (i32.const 4))))
                (func (export "get") (param i32) (result i32) (i32.load8_u (local.get 0))))
              (core instance $m (instantiate $M (with "" (instance (export "memory" (memory $memory "memory")) (export "new" (func $new)) (export "write" (func $write)) (export "read" (func $read))))))
              (func (export "copy") (result u32) (canon lift (core func $m "copy")))
              (func (export "get") (param "address" u32) (result u8) (canon lift (core func $m "get"))))
            """));
        using var store = runtime.CreateStore(new WasmStoreOptions { MaxComponentValuesSize = 0 });
        var instance = store.InstantiateComponent(component);
        Assert.Equal(1000u, instance.GetFunction("copy")!.Call()!.Value.AsU32());
        byte Get(int address) => instance.GetFunction("get")!.Call(ComponentValue.FromU32((uint)address))!.Value.AsU8();
        for (var i = 0; i < 990 * elementSize; i += 13)
        {
            Assert.Equal((byte)(i * 7), Get(8192 + i));
        }

        for (var i = 0; i < 10 * elementSize; i++)
        {
            Assert.Equal((byte)((990 * elementSize + i) * 7), Get((992 * elementSize) + i));
        }

        Assert.Equal(0, Get(8192 + (990 * elementSize)));
    }

    [Theory]
    [InlineData("(stream f32)", 24_048)]
    [InlineData("(stream f64)", 24_048)]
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
