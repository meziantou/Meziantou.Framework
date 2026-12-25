---
title: Resources
description: Give .NET objects to the components as resources, and release them when the components drop them.
---

A resource is an object that a component holds through handles: `own<T>` owns it, `borrow<T>` lends it for the time of a call. A resource of the host is a .NET object, its representation. Create its type with [ComponentResourceType](cref:Meziantou.Framework.WasmEngine.Components.ComponentResourceType), give the type to the import of the resource type, and wrap the objects in a [ComponentResource](cref:Meziantou.Framework.WasmEngine.Components.ComponentResource):

<!-- ref:../../../tests/Meziantou.Framework.WasmEngine.Tests/WasmComponentTests.cs;region=Component_Resources;format=md-fenced-code-block;dedent=true -->
```csharp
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
```
<!-- endref -->

- The functions of a resource are the imports named `[constructor]T`, `[method]T.name` and `[static]T.name`. The first parameter of a method is the `borrow<T>` of the resource.
- [AsResource](cref:Meziantou.Framework.WasmEngine.Components.ComponentValue.AsResource) returns the resource of a handle, and [Representation](cref:Meziantou.Framework.WasmEngine.Components.ComponentResource.Representation) its object.
- The destructor of the type runs when the component drops the last owning handle of a resource: release its objects there, such as files or connections.

The resources that a component defines (`(resource (rep i32))`) are given to the host as their handles: the host gives them back to the functions of the component, which can drop them. A call that gives a dropped resource to the component traps (`the resource is dropped`).

## Dispose the store

The components can still own resources of the host when the store is no longer used. Dispose the store to run their destructors:

<!-- ref:../../../tests/Meziantou.Framework.WasmEngine.Tests/WasmComponentTests.cs;region=Component_ResourcesReleasedByDispose;format=md-fenced-code-block;dedent=true -->
```csharp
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
```
<!-- endref -->

- `Dispose` ends the suspended calls, cancels [StoreDisposedToken](cref:Meziantou.Framework.WasmEngine.Components.ComponentCallContext.StoreDisposedToken), then runs the destructors. The last resource given to the components is released first.
- All the destructors run, even when one throws an exception. `Dispose` then throws the exception, or an `AggregateException` when there are several.
- A destructor that runs in `Dispose` cannot use the components: the functions of the store throw an `ObjectDisposedException`. It can call `Dispose`, which does nothing.
- The resources that a component gave back to the host belong to the host: `Dispose` does not run their destructors.
- The destructors that the components define for their own resources do not run: the memory of the components is released with the store.

The destructors do not run when the store is collected without being disposed.
