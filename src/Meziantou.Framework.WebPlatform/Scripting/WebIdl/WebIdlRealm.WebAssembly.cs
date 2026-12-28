using System.Numerics;
using Meziantou.Framework.WebPlatform.Dom;
using Meziantou.Framework.WebPlatform.WebAssembly;

namespace Meziantou.Framework.WebPlatform.Scripting;

// The WebAssembly JavaScript interface (https://webassembly.github.io/spec/js-api/) and its Web API
// (https://webassembly.github.io/spec/web-api/), on the runtime of BrowsingContextOptions.WebAssemblyRuntime. The
// interfaces of the namespace are in WebAssemblyBindings.
public sealed partial class WebIdlRealm<TAdapter, TValue>
{
    private const uint AllBufferSourceKinds = uint.MaxValue;

    /// <summary>The detach key of the buffers of the memories (https://webassembly.github.io/spec/js-api/#create-a-fixed-length-memory-buffer).</summary>
    private const string MemoryDetachKey = "WebAssembly.Memory";

    private TValue? _webAssemblyNamespace;
    private TValue? _wasmCompileError;
    private TValue? _wasmLinkError;
    private TValue? _wasmRuntimeError;
    private TValue? _wasmObjectFreeze;
    private TValue? _wasmCreateGcObject;
    private TValue? _wasmIterableToList;
    private TValue? _wasmStreaming;

    internal WebAssemblyRuntime? WebAssemblyRuntime => GlobalScope.Options.WebAssemblyRuntime;

    /// <summary>Compiles a module for the realm.</summary>
    /// <exception cref="WasmCompileException">The module is not valid.</exception>
    internal WasmModule CompileWasmBytes(byte[] bytes) => WebAssemblyRuntime!.Compile(bytes, StorageKey.GetSitePartition(GlobalScope.EnvironmentDocument));

    /// <summary>The WebAssembly state of the agent: its store and its object caches.</summary>
    internal WebAssemblyAgentState<TValue> WebAssemblyState => Agent.WebAssemblyState ??= new(WebAssemblyRuntime!.CreateStore(new WebAssemblyHost(Agent.Host, GlobalScope.ScriptEngine, CreateWasmSharedMemoryBytes)));

    /// <summary>Defines the WebAssembly namespace in the global object ([Exposed=*]).</summary>
    private void DefineWebAssemblyGlobal()
    {
        if (WebAssemblyRuntime is null || !Features.WebAssemblyEnabled)
            return;

        // An engine that has its own implementation (e.g. V8) keeps it
        if (Adapter.HasProperty(Global, Key("WebAssembly")))
            return;

        Adapter.DefineLazyDataProperty(Global, Key("WebAssembly"), GetWebAssemblyNamespace, writable: true, enumerable: false, configurable: true);
    }

    /// <summary>Returns the namespace object of the WebAssembly namespace in this realm (https://webidl.spec.whatwg.org/#namespace-object).</summary>
    internal TValue GetWebAssemblyNamespace()
    {
        if (_webAssemblyNamespace is { } existing)
            return existing;

        return Adapter.RunInRealm(EngineRealm, () =>
        {
            if (_webAssemblyNamespace is { } created)
                return created;

            var namespaceObject = Adapter.CreateObject(ObjectPrototype);
            Adapter.DefineOwnProperty(namespaceObject, Adapter.GetWellKnownSymbol(JsWellKnownSymbol.ToStringTag), JsPropertyDescriptor<TValue>.Data(Key("WebAssembly"), writable: false, enumerable: false, configurable: true));
            _webAssemblyNamespace = namespaceObject;

            DefineOperation(namespaceObject, "validate", 1, static (r, _, a) => r.WasmValidate(a));
            DefineOperation(namespaceObject, "compile", 1, static (r, _, a) => r.WasmCompile(a), returnsPromise: true);
            DefineOperation(namespaceObject, "instantiate", 1, static (r, _, a) => r.WasmInstantiate(a), returnsPromise: true);
            DefineOperation(namespaceObject, "compileStreaming", 1, static (r, _, a) => r.WasmStreaming(a, instantiate: false), returnsPromise: true);
            DefineOperation(namespaceObject, "instantiateStreaming", 1, static (r, _, a) => r.WasmStreaming(a, instantiate: true), returnsPromise: true);
            DefineOperation(namespaceObject, "namespaceInstance", 1, static (r, _, a) => r.WasmNamespaceInstance(a));
            DefineAttribute(namespaceObject, "JSTag", static (r, _) => r.GetWasmTagObject(r.WebAssemblyState.Store.JavaScriptExceptionTag), setter: null);

            // [LegacyNamespace=WebAssembly]: the interface objects are properties of the namespace object
            foreach (var binding in WebAssemblyBindings<TAdapter, TValue>.Interfaces)
            {
                Adapter.DefineOwnProperty(namespaceObject, Key(binding.Name), JsPropertyDescriptor<TValue>.Data(EnsureInterfaceObject(binding).InterfaceObject, writable: true, enumerable: false, configurable: true));
            }

            // https://webassembly.github.io/spec/js-api/#error-objects: NativeError constructors
            // The prototype of an error created with a NewTarget whose prototype is not an object is the prototype of the
            // constructor of the same name in the realm of the NewTarget (GetFunctionRealm)
            var realmPrototype = Adapter.CreateFunction("realmPrototype", 2, (_, arguments) =>
            {
                var realm = Agent.GetFunctionRealm(arguments[0]) ?? this;
                var namespaceObject = realm.GetWebAssemblyNamespace();
                return Adapter.Get(Adapter.Get(namespaceObject, arguments[1]), Key("prototype"));
            });
            var createErrors = Adapter.Call(EvaluateBuiltIn("""
                (function (intrinsics, realmPrototype) {
                  'use strict';
                  // The intrinsics of the realm (Intrinsics.js): the namespace is created on first use, after the page may have
                  // replaced the properties of the global object (e.g. Error)
                  const { ReflectConstruct: construct, defineProperty, ReflectSetPrototypeOf: setPrototypeOf, ObjectCreate, Error_: Error, ErrorPrototype } = intrinsics;
                  const create = (name) => {
                    const constructor = { [name]: function (message, options) {
                      // OrdinaryCreateFromConstructor(newTarget, "%NativeError.prototype%"): the prototype is read before the message is converted
                      const newTarget = new.target === undefined ? constructor : new.target;
                      let prototype = newTarget.prototype;
                      if ((typeof prototype !== 'object' && typeof prototype !== 'function') || prototype === null) prototype = realmPrototype(newTarget, name);
                      const error = construct(Error, arguments.length === 0 ? [] : arguments.length === 1 ? [message] : [message, options], constructor);
                      setPrototypeOf(error, prototype);
                      return error;
                    } }[name];
                    defineProperty(constructor, 'length', { __proto__: null, value: 1, writable: false, enumerable: false, configurable: true });
                    const prototype = ObjectCreate(ErrorPrototype);
                    defineProperty(prototype, 'constructor', { __proto__: null, value: constructor, writable: true, enumerable: false, configurable: true });
                    defineProperty(prototype, 'message', { __proto__: null, value: '', writable: true, enumerable: false, configurable: true });
                    defineProperty(prototype, 'name', { __proto__: null, value: name, writable: true, enumerable: false, configurable: true });
                    defineProperty(constructor, 'prototype', { __proto__: null, value: prototype, writable: false, enumerable: false, configurable: false });
                    setPrototypeOf(constructor, Error);
                    return constructor;
                  };
                  return [create('CompileError'), create('LinkError'), create('RuntimeError')];
                })
                """), Adapter.Undefined, [BuiltInIntrinsics, realmPrototype]);
            _wasmCompileError = Adapter.Get(createErrors, Key("0"));
            _wasmLinkError = Adapter.Get(createErrors, Key("1"));
            _wasmRuntimeError = Adapter.Get(createErrors, Key("2"));
            foreach (var (name, constructor) in (ReadOnlySpan<(string, TValue)>)[("CompileError", _wasmCompileError), ("LinkError", _wasmLinkError), ("RuntimeError", _wasmRuntimeError)])
            {
                Adapter.DefineOwnProperty(namespaceObject, Key(name), JsPropertyDescriptor<TValue>.Data(constructor, writable: true, enumerable: false, configurable: true));
            }

            return namespaceObject;
        });
    }

    // ----------------------------------------------------------------------------------------------------------------
    // Errors
    // ----------------------------------------------------------------------------------------------------------------

    /// <summary>The message of the CompileError thrown when a content security policy blocks the compilation of a module.</summary>
    internal const string WasmCompilationBlockedMessage = "The compilation of WebAssembly is blocked by the 'script-src' directive of the Content Security Policy ('wasm-unsafe-eval' is not allowed)";

    /// <summary>Returns the exception that throws a CompileError, a LinkError or a RuntimeError of this realm.</summary>
    internal Exception CreateWasmError(string name, string message)
    {
        GetWebAssemblyNamespace();
        var constructor = name switch
        {
            "CompileError" => _wasmCompileError!,
            "LinkError" => _wasmLinkError!,
            _ => _wasmRuntimeError!,
        };

        return Adapter.CreateException(Adapter.RunInRealm(EngineRealm, () => Adapter.Construct(constructor, [Key(message)], constructor)));
    }

    /// <summary>Converts the exceptions of the runtime to the JavaScript exceptions (https://webassembly.github.io/spec/js-api/#error-condition-mappings-to-javascript).</summary>
    private Exception ToWasmJsException(Exception exception) => exception switch
    {
        WasmCompileException => CreateWasmError("CompileError", exception.Message),
        WasmLinkException => CreateWasmError("LinkError", exception.Message),

        // A stack overflow throws the exception of a stack overflow of JavaScript
        WasmTrapException { TrapKind: WasmTrapKind.StackOverflow } => CreateRangeError(exception.Message),
        WasmTrapException => CreateWasmError("RuntimeError", exception.Message),
        WasmThrowException thrown => Adapter.CreateException(ToJsThrownValue(thrown.Exception)),
        WasmTypeMismatchException => CreateTypeError(exception.Message),
        WasmAllocationException => CreateRangeError(exception.Message),
        _ => exception,
    };

    /// <summary>Runs an operation of the runtime: its exceptions are converted to JavaScript exceptions.</summary>
    internal T WasmCall<T>(Func<T> action)
    {
        try
        {
            return action();
        }
        catch (Exception ex) when (ex is WasmCompileException or WasmLinkException or WasmTrapException or WasmThrowException or WasmTypeMismatchException or WasmAllocationException)
        {
            throw ToWasmJsException(ex);
        }
    }

    /// <summary>
    /// The value thrown in JavaScript for an exception thrown by WebAssembly (https://webassembly.github.io/spec/js-api/#call-an-exported-function):
    /// the JavaScript value of an exception of the JavaScript exception tag, else an Exception object.
    /// </summary>
    private TValue ToJsThrownValue(WasmExceptionReference exception)
    {
        if (ReferenceEquals(exception.Tag, WebAssemblyState.Store.JavaScriptExceptionTag))
            return ToJsValue(exception.GetArgument(0));

        return GetWrapper(GetWasmExceptionObject(exception));
    }

    // ----------------------------------------------------------------------------------------------------------------
    // Namespace operations
    // ----------------------------------------------------------------------------------------------------------------

    /// <summary>Converts an <c>[AllowResizable] AllowSharedBufferSource</c> and returns a copy of its bytes (stableBytes).</summary>
    internal byte[] ToWasmBytes(TValue value) => ToBufferSource(value, AllBufferSourceKinds, allowShared: true, "AllowSharedBufferSource", allowResizable: true).ToArray();

    /// <summary>https://webassembly.github.io/spec/js-api/#dictdef-webassemblycompileoptions</summary>
    internal (string[] BuiltinSets, string? ImportedStringModule) ToWasmCompileOptions(ReadOnlySpan<TValue> arguments, int index)
    {
        var options = IsMissing(arguments, index) ? Adapter.Undefined : arguments[index];
        CheckDictionary(options, "WebAssemblyCompileOptions");
        var builtins = GetDictionaryMember(options, "builtins");
        var builtinSets = Adapter.IsUndefined(builtins) ? [] : ToSequence(builtins, static (r, v) => r.ToUsvString(v)).ToArray();
        var importedStringConstants = GetDictionaryMember(options, "importedStringConstants");
        var importedStringModule = IsNullOrUndefined(importedStringConstants) ? null : ToUsvString(importedStringConstants);
        return (builtinSets, importedStringModule);
    }

    /// <summary>https://webassembly.github.io/spec/js-api/#dom-webassembly-validate</summary>
    private TValue WasmValidate(ReadOnlySpan<TValue> arguments)
    {
        if (arguments.Length < 1)
            throw NotEnoughArguments("validate", 1, arguments.Length);

        var bytes = ToWasmBytes(arguments[0]);
        var (builtinSets, importedStringModule) = ToWasmCompileOptions(arguments, 1);
        if (!WebAssemblyRuntime!.Validate(bytes))
            return Adapter.FromBoolean(false);

        // The imports of the module are validated against the builtin sets and the imported string constants
        if (builtinSets.Length == 0 && importedStringModule is null)
            return Adapter.FromBoolean(true);

        WasmModule module;
        try
        {
            module = CompileWasmBytes(bytes);
        }
        catch (WasmCompileException)
        {
            return Adapter.FromBoolean(false);
        }

        return Adapter.FromBoolean(ValidateWasmBuiltinsAndImportedStrings(module, builtinSets, importedStringModule));
    }

    /// <summary>https://webassembly.github.io/spec/js-api/#dom-webassembly-compile</summary>
    private TValue WasmCompile(ReadOnlySpan<TValue> arguments)
    {
        if (arguments.Length < 1)
            throw NotEnoughArguments("compile", 1, arguments.Length);

        var bytes = ToWasmBytes(arguments[0]);
        var options = ToWasmCompileOptions(arguments, 1);
        var (promise, resolve, reject) = CreateWasmPromise();
        CompileWasmModuleAsync(bytes, options, module => Adapter.Call(resolve, Adapter.Undefined, [GetWrapper(module)]), error => Adapter.Call(reject, Adapter.Undefined, [error]));
        return promise;
    }

    /// <summary>
    /// https://webassembly.github.io/spec/js-api/#asynchronously-compile-a-webassembly-module: the module is compiled on the
    /// thread of the agent (the compilation is not observable by the scripts, and does not depend on the clock of the event
    /// loop), then a task of the event loop runs the steps.
    /// </summary>
    private void CompileWasmModuleAsync(byte[] bytes, (string[] BuiltinSets, string? ImportedStringModule) options, Action<WebAssemblyModuleObject> onSuccess, Action<TValue> onError)
    {
        WasmModule? module = null;
        Exception? exception = null;

        // HostEnsureCanCompileWasmBytes (https://webassembly.github.io/content-security-policy/js-api/#host-ensure-can-compile-wasm-bytes):
        // the promise is rejected with a CompileError
        if (ContentSecurityPolicyEval.IsWasmByteCompilationBlocked(GlobalScope))
        {
            exception = new WasmCompileException(WasmCompilationBlockedMessage);
        }
        else
        {
            try
            {
                module = CompileWasmBytes(bytes);
            }
            catch (WasmCompileException ex)
            {
                exception = ex;
            }
        }

        GlobalScope.QueueGlobalTask(() =>
        {
            if (exception is not null)
            {
                onError(ToJsError(CreateWasmError("CompileError", exception.Message)));
            }
            else if (!ValidateWasmBuiltinsAndImportedStrings(module!, options.BuiltinSets, options.ImportedStringModule))
            {
                onError(ToJsError(CreateWasmError("CompileError", "The builtins or the imported string constants of the module are not valid")));
            }
            else
            {
                onSuccess(new WebAssemblyModuleObject(module!, options.BuiltinSets, options.ImportedStringModule));
            }
        });
    }

    /// <summary>https://webassembly.github.io/spec/js-api/#dom-webassembly-instantiate (both overloads)</summary>
    private TValue WasmInstantiate(ReadOnlySpan<TValue> arguments)
    {
        if (arguments.Length < 1)
            throw NotEnoughArguments("instantiate", 1, arguments.Length);

        var importObject = ToWasmImportObject(arguments, 1);
        var (promise, resolve, reject) = CreateWasmPromise();
        var incumbent = GetWasmIncumbentGlobal();

        // instantiate(Module moduleObject, optional object importObject)
        if (Unwrap(arguments[0]) is WebAssemblyModuleObject moduleObject)
        {
            InstantiateWasmModuleAsync(moduleObject, importObject, incumbent, instance => Adapter.Call(resolve, Adapter.Undefined, [instance]), error => Adapter.Call(reject, Adapter.Undefined, [error]));
            return promise;
        }

        // instantiate(bytes, optional object importObject, optional WebAssemblyCompileOptions options)
        var bytes = ToWasmBytes(arguments[0]);
        var options = ToWasmCompileOptions(arguments, 2);
        CompileWasmModuleAsync(bytes, options, module =>
        {
            InstantiateWasmModuleAsync(module, importObject, incumbent, instance =>
            {
                // WebAssemblyInstantiatedSource
                var result = CreateObject();
                SetMember(result, "module", GetWrapper(module));
                SetMember(result, "instance", instance);
                Adapter.Call(resolve, Adapter.Undefined, [result]);
            }, error => Adapter.Call(reject, Adapter.Undefined, [error]));
        }, error => Adapter.Call(reject, Adapter.Undefined, [error]));
        return promise;
    }

    /// <summary>Converts the <c>optional object importObject</c> argument (null when it is missing).</summary>
    internal TValue? ToWasmImportObject(ReadOnlySpan<TValue> arguments, int index)
    {
        if (IsMissing(arguments, index) || Adapter.IsUndefined(arguments[index]))
            return null;

        if (!Adapter.IsObject(arguments[index]))
            throw CreateTypeError("The import object is not an object");

        return arguments[index];
    }

    /// <summary>https://webassembly.github.io/spec/js-api/#asynchronously-instantiate-a-webassembly-module</summary>
    private void InstantiateWasmModuleAsync(WebAssemblyModuleObject moduleObject, TValue? importObject, GlobalScope? incumbent, Action<TValue> onSuccess, Action<TValue> onError)
    {
        IReadOnlyList<WasmExtern> imports;
        try
        {
            imports = ReadWasmImports(moduleObject, importObject, incumbent);
        }
        catch (Exception ex)
        {
            onError(ToJsError(ex));
            return;
        }

        GlobalScope.QueueGlobalTask(() =>
        {
            TValue? instance = null;
            Exception? error = null;
            try
            {
                // No script is running: the call of a function starts an entry into JavaScript, whose limits (the timeout, the
                // memory) apply to the start function and to the memories of the module
                Run(() => Adapter.Call(Adapter.CreateFunction("", 0, (_, _) =>
                {
                    try
                    {
                        instance = GetWrapper(InstantiateWasmModule(moduleObject, imports));
                    }
                    catch (Exception ex) when (Adapter.TryGetThrownValue(ex, out TValue? _) || ex is WasmCompileException or WasmLinkException or WasmTrapException or WasmThrowException or WasmTypeMismatchException or WasmAllocationException)
                    {
                        error = ex;
                    }

                    return Adapter.Undefined;
                }), Adapter.Undefined, []));
            }
            catch (Exception ex) when (Adapter.IsTerminationException(ex))
            {
                // The promise is not settled: the page does not continue the script that exceeded its limits
                Agent.Host.ReportException(GlobalScope, ex);
                return;
            }

            if (error is not null)
            {
                onError(ToJsError(ToWasmJsException(error)));
                return;
            }

            onSuccess(instance!);
        });
    }

    /// <summary>Creates a promise of this realm, and its resolving functions.</summary>
    private (TValue Promise, TValue Resolve, TValue Reject) CreateWasmPromise()
    {
        _createPromiseCapability ??= GetIntrinsic("createPromiseCapability");
        var capability = Adapter.Call(_createPromiseCapability, Adapter.Undefined, []);
        return (Adapter.Get(capability, Key("0")), Adapter.Get(capability, Key("1")), Adapter.Get(capability, Key("2")));
    }

    // ----------------------------------------------------------------------------------------------------------------
    // Instantiation
    // ----------------------------------------------------------------------------------------------------------------

    /// <summary>
    /// https://webassembly.github.io/spec/js-api/#read-the-imports: <paramref name="incumbent"/> is the incumbent global object
    /// of the call that instantiates the module, stored by the host functions it creates.
    /// </summary>
    internal IReadOnlyList<WasmExtern> ReadWasmImports(WebAssemblyModuleObject moduleObject, TValue? importObject, GlobalScope? incumbent)
    {
        var moduleImports = moduleObject.Module.Imports;
        if (moduleImports.Count > 0 && importObject is null)
            throw CreateTypeError("The module has imports, but no import object was given");

        var imports = new List<WasmExtern>(moduleImports.Count);
        var functionIndex = 0;
        foreach (var import in moduleImports)
        {
            // The builtins and the imported string constants are provided by the host. An import of the module of a builtin
            // set that is not a builtin of the set is read from the import object (e.g. a polyfill of a newer builtin)
            if (IsReflectedAsWasmBuiltinOrStringImport(import, moduleObject.BuiltinSets, moduleObject.ImportedStringModule))
            {
                imports.Add(ReadWasmBuiltinOrStringImport(moduleObject, import));
                if (import.Type is WasmFunctionType)
                {
                    functionIndex++;
                }

                continue;
            }

            var o = Adapter.Get(importObject!, Key(import.Module));
            if (!Adapter.IsObject(o))
                throw CreateTypeError($"The import object has no object for the module '{import.Module}'");

            var v = Adapter.Get(o, Key(import.Name));
            imports.Add(ReadWasmImportValue(import, v, incumbent, functionIndex));
            if (import.Type is WasmFunctionType)
            {
                functionIndex++;
            }
        }

        return imports;
    }

    /// <summary>
    /// https://webassembly.github.io/spec/js-api/#read-an-import-value: the extern of the value <paramref name="v"/> of an
    /// import. <paramref name="functionIndex"/> is the index of the imported function, which names its host function.
    /// </summary>
    internal WasmExtern ReadWasmImportValue(WasmImport import, TValue v, GlobalScope? incumbent, int functionIndex)
    {
        var state = WebAssemblyState;
        switch (import.Type)
        {
            case WasmFunctionType functionType:
                if (!Adapter.IsCallable(v))
                    throw CreateWasmError("LinkError", $"The import '{import.Module}.{import.Name}' is not a function");

                if (!state.FunctionAddresses.TryGetValue(v, out var function))
                {
                    function = CreateWasmHostFunction(v, functionType, incumbent);
                    state.FunctionNames.AddOrUpdate(function, functionIndex.ToString(System.Globalization.CultureInfo.InvariantCulture));
                }

                return function;

            case WasmGlobalType globalType:
                if (Unwrap(v) is WebAssemblyGlobalObject globalObject)
                    return globalObject.Global;

                var valueType = globalType.ValueType;
                if ((valueType.Kind == WasmValueKind.I64 && !Adapter.IsBigInt(v)) ||
                    (valueType.Kind is WasmValueKind.I32 or WasmValueKind.F32 or WasmValueKind.F64 && !Adapter.IsNumber(v)) ||
                    valueType.Kind == WasmValueKind.V128)
                {
                    throw CreateWasmError("LinkError", $"The import '{import.Module}.{import.Name}' is not a valid global value");
                }

                WasmValue value;
                try
                {
                    value = ToWasmValue(v, valueType);
                }
                catch (Exception ex) when (Adapter.TryGetThrownValue(ex, out var thrown) && IsTypeError(thrown))
                {
                    throw CreateWasmError("LinkError", $"The import '{import.Module}.{import.Name}' is not a valid global value");
                }

                return WasmCall(() => state.Store.CreateGlobal(new WasmGlobalType(valueType, mutable: false) { Native = globalType.Mutable ? null : globalType.Native }, value));

            case WasmMemoryType:
                if (Unwrap(v) is not WebAssemblyMemoryObject { Memory: { } memory })
                    throw CreateWasmError("LinkError", $"The import '{import.Module}.{import.Name}' is not a WebAssembly.Memory");

                return memory;

            case WasmTableType:
                if (Unwrap(v) is not WebAssemblyTableObject tableObject)
                    throw CreateWasmError("LinkError", $"The import '{import.Module}.{import.Name}' is not a WebAssembly.Table");

                return tableObject.Table;

            default:
                if (Unwrap(v) is not WebAssemblyTagObject tagObject)
                    throw CreateWasmError("LinkError", $"The import '{import.Module}.{import.Name}' is not a WebAssembly.Tag");

                return tagObject.Tag;
        }
    }

    private bool IsTypeError(TValue value)
    {
        var typeError = GetIntrinsic("TypeError_");
        return Adapter.IsObject(value) && Adapter.IsObject(typeError) && Adapter.ToBoolean(Adapter.Call(GetIntrinsic("functionHasInstance"), typeError, [value]));
    }

    /// <summary>https://webassembly.github.io/spec/js-api/#instantiate-the-core-of-a-webassembly-module and https://webassembly.github.io/spec/js-api/#initialize-an-instance-object</summary>
    internal WebAssemblyInstanceObject InstantiateWasmModule(WebAssemblyModuleObject moduleObject, IReadOnlyList<WasmExtern> imports)
    {
        var instance = WasmCall(() => WebAssemblyState.Store.Instantiate(moduleObject.Module, imports));
        return new WebAssemblyInstanceObject(instance, CreateWasmExportsObject(moduleObject.Module, instance));
    }

    /// <summary>https://webassembly.github.io/spec/js-api/#create-an-exports-object</summary>
    private TValue CreateWasmExportsObject(WasmModule module, WasmInstance instance)
    {
        var state = WebAssemblyState;
        var exportsObject = Adapter.RunInRealm(EngineRealm, () => Adapter.CreateObject(Adapter.Null));
        foreach (var (name, value) in instance.Exports)
        {
            TValue exportValue;
            switch (value)
            {
                case WasmFunction function:
                    if (module.Sections.GetExportedFunctionIndex(name) is { } index)
                    {
                        state.FunctionNames.TryAdd(function, index.ToString(System.Globalization.CultureInfo.InvariantCulture));
                    }

                    exportValue = GetWasmExportedFunction(function);
                    break;

                default:
                    exportValue = GetWasmExternObject(value);
                    break;
            }

            Adapter.DefineOwnProperty(exportsObject, Key(name), JsPropertyDescriptor<TValue>.Data(exportValue, writable: true, enumerable: true, configurable: true));
        }

        _wasmObjectFreeze ??= GetIntrinsic("ObjectFreeze");
        Adapter.Call(_wasmObjectFreeze, Adapter.Undefined, [exportsObject]);
        return exportsObject;
    }

    /// <summary>Returns the JavaScript object of a memory, a table, a global or a tag (the object caches).</summary>
    internal TValue GetWasmExternObject(WasmExtern value)
    {
        var state = WebAssemblyState;
        var target = state.ExternObjects.GetValue(value, static item => item switch
        {
            WasmMemory memory => new WebAssemblyMemoryObject(memory),
            WasmTable table => new WebAssemblyTableObject(table),
            WasmGlobal global => new WebAssemblyGlobalObject(global),
            WasmTag tag => new WebAssemblyTagObject(tag),
            _ => throw new InvalidOperationException("A function is not an extern object"),
        });

        if (target is WebAssemblyMemoryObject memoryObject)
        {
            InitializeWasmMemoryObject(memoryObject);
        }

        return GetWrapper(target);
    }

    /// <summary>Returns the Tag object of a tag.</summary>
    internal TValue GetWasmTagObject(WasmTag tag) => GetWasmExternObject(tag);

    /// <summary>Returns the platform object of an exception (https://webassembly.github.io/spec/js-api/#create-an-exception-object).</summary>
    internal WebAssemblyExceptionObject GetWasmExceptionObject(WasmExceptionReference exception) => WebAssemblyState.ExceptionObjects.GetValue(exception, static e => new WebAssemblyExceptionObject(e));

    /// <summary>Registers the platform object of a memory, a table, a global, a tag or an exception created by its constructor (the object caches).</summary>
    internal void RegisterWasmObject(object platformObject)
    {
        var state = WebAssemblyState;
        switch (platformObject)
        {
            case WebAssemblyMemoryObject { Memory: { } memory } memoryObject:
                state.ExternObjects.AddOrUpdate(memory, memoryObject);
                InitializeWasmMemoryObject(memoryObject);
                break;
            case WebAssemblyTableObject tableObject:
                state.ExternObjects.AddOrUpdate(tableObject.Table, tableObject);
                break;
            case WebAssemblyGlobalObject globalObject:
                state.ExternObjects.AddOrUpdate(globalObject.Global, globalObject);
                break;
            case WebAssemblyTagObject tagObject:
                state.ExternObjects.AddOrUpdate(tagObject.Tag, tagObject);
                break;
            case WebAssemblyExceptionObject exceptionObject:
                state.ExceptionObjects.AddOrUpdate(exceptionObject.Exception, exceptionObject);
                break;
        }
    }

    // ----------------------------------------------------------------------------------------------------------------
    // Memories
    // ----------------------------------------------------------------------------------------------------------------

    /// <summary>
    /// https://webassembly.github.io/spec/js-api/#initialize-a-memory-object: the buffer of the memory, refreshed when the
    /// memory grows. The data block of a shared memory gets the waiters of the memory, before the scripts get a buffer of it.
    /// </summary>
    internal void InitializeWasmMemoryObject(WebAssemblyMemoryObject memoryObject)
    {
        if (memoryObject.BufferObject is not null)
            return;

        var memory = memoryObject.Memory;
        memoryObject.Realm = this;
        if (memory.SharedBytes is { } sharedBytes)
        {
            if (sharedBytes.TryBeginInstallWaiters())
            {
                sharedBytes.Block.SetWaiters(new WasmSharedMemoryWaiters(memory));
            }

            memoryObject.BufferObject = CreateWasmSharedMemoryBuffer(memoryObject, resizable: false);
            return;
        }

        memoryObject.BufferObject = CreateWasmMemoryBuffer(memory.Data);
        memory.DataChanged = _ => RefreshWasmMemoryBuffer(memoryObject);
    }

    /// <summary>
    /// The bytes of a shared memory (<see cref="IWasmHost.CreateSharedMemoryBytes"/>): a growable shared data block of the
    /// script engine, reserved for the capacity of the memory, which the <c>SharedArrayBuffer</c> objects of the memory share.
    /// </summary>
    private WasmSharedMemoryBytes CreateWasmSharedMemoryBytes(ulong byteLength, ulong capacity)
    {
        // The bytes do not reference the adapter: the native memory keeps them alive, and its store is the store of the agent
        if (capacity > int.MaxValue || byteLength > capacity || Adapter.CreateGrowableSharedDataBlock((int)byteLength, (int)capacity) is not { } block)
            throw new WasmAllocationException("The shared memory cannot be allocated");

        if (block.Address == 0)
            throw new WasmAllocationException("The script engine cannot share the bytes of a shared memory");

        return new WasmSharedMemoryBytes(block, capacity);
    }

    /// <summary>https://webassembly.github.io/spec/js-api/#create-a-fixed-length-memory-buffer</summary>
    private TValue CreateWasmMemoryBuffer(byte[] data)
    {
        return Adapter.RunInRealm(EngineRealm, () => Adapter.CreateArrayBufferWithData(data, MemoryDetachKey))
            ?? throw new NotSupportedException("The script engine cannot create an ArrayBuffer of the bytes of a memory");
    }

    /// <summary>
    /// https://webassembly.github.io/spec/js-api/#create-a-resizable-memory-buffer: its maximum byte length is the maximum
    /// size of the memory, and its <c>resize()</c> grows the memory (HostResizeArrayBuffer).
    /// </summary>
    private TValue CreateWasmResizableMemoryBuffer(WebAssemblyMemoryObject memoryObject)
    {
        var memory = memoryObject.Memory;
        var maxByteLength = GetWasmMemoryMaxByteLength(memoryObject);
        return Adapter.RunInRealm(EngineRealm, () => Adapter.CreateResizableArrayBufferWithData(memory.Data, maxByteLength, MemoryDetachKey, (_, newByteLength) => ResizeWasmMemoryBuffer(memoryObject, newByteLength)))
            ?? throw CreateTypeError("The script engine cannot create a resizable ArrayBuffer of the bytes of a memory");
    }

    /// <summary>
    /// The buffer of a shared memory (https://webassembly.github.io/spec/js-api/#create-a-fixed-length-memory-buffer and
    /// https://webassembly.github.io/spec/js-api/#create-a-resizable-memory-buffer): a frozen <c>SharedArrayBuffer</c> of the
    /// data block of the memory, fixed-length (of the current size of the memory) or growable (its <c>grow()</c> grows the
    /// memory, HostGrowSharedArrayBuffer).
    /// </summary>
    internal TValue CreateWasmSharedMemoryBuffer(WebAssemblyMemoryObject memoryObject, bool resizable)
    {
        var dataBlock = memoryObject.SharedDataBlock!;
        var byteLength = Adapter.GetSharedDataBlockByteLength(dataBlock);
        var buffer = Adapter.RunInRealm(EngineRealm, () => resizable
            ? Adapter.CreateGrowableSharedArrayBuffer(dataBlock, (_, newByteLength) => ResizeWasmMemoryBuffer(memoryObject, newByteLength))
            : Adapter.CreateFixedLengthSharedArrayBuffer(dataBlock, byteLength))
            ?? throw CreateTypeError("The script engine cannot create a SharedArrayBuffer of the bytes of a memory");
        _wasmObjectFreeze ??= GetIntrinsic("ObjectFreeze");
        Adapter.Call(_wasmObjectFreeze, Adapter.Undefined, [buffer]);
        if (!resizable)
        {
            memoryObject.SharedBufferByteLength = byteLength;
        }

        return buffer;
    }

    /// <summary>
    /// https://webassembly.github.io/threads/js-api/#dom-memory-buffer: the buffer of a shared memory reflects the current
    /// size of its data block, which another <c>WebAssembly.Memory</c> object of the block (e.g. a structured clone, possibly
    /// in another agent) may have grown: the fixed-length buffer is refreshed when the block has grown since it was created.
    /// </summary>
    internal TValue GetWasmMemoryBuffer(WebAssemblyMemoryObject memoryObject)
    {
        if (memoryObject is { SharedDataBlock: { } dataBlock, IsBufferResizable: false } && Adapter.GetSharedDataBlockByteLength(dataBlock) != memoryObject.SharedBufferByteLength)
        {
            RefreshWasmMemoryBuffer(memoryObject);
        }

        return (TValue)memoryObject.BufferObject!;
    }

    /// <summary>The maximum byte length of the resizable buffer of a memory: the maximum size of the memory.</summary>
    private int GetWasmMemoryMaxByteLength(WebAssemblyMemoryObject memoryObject)
    {
        if (memoryObject.Maximum is not { } maximum)
            throw CreateTypeError("The memory has no maximum");

        if (maximum > (ulong)Array.MaxLength / WasmPageSize)
            throw CreateRangeError("The maximum size of the memory is too large for a resizable buffer");

        return (int)(maximum * WasmPageSize);
    }

    private const ulong WasmPageSize = 65536;

    /// <summary>
    /// https://webassembly.github.io/spec/js-api/#refresh-the-memory-buffer: a fixed-length buffer is replaced (the
    /// <c>ArrayBuffer</c> is detached), a resizable one gets the new bytes of the memory.
    /// </summary>
    internal void RefreshWasmMemoryBuffer(WebAssemblyMemoryObject memoryObject)
    {
        if (memoryObject.IsShared)
        {
            // The growable SharedArrayBuffer tracks the size of the data block
            if (!memoryObject.IsBufferResizable)
            {
                memoryObject.BufferObject = CreateWasmSharedMemoryBuffer(memoryObject, resizable: false);
            }

            return;
        }

        if (memoryObject.IsBufferResizable && memoryObject.BufferObject is TValue resizableBuffer)
        {
            Adapter.SetArrayBufferData(resizableBuffer, memoryObject.Memory.Data);
            return;
        }

        if (memoryObject.BufferObject is TValue buffer)
        {
            Adapter.DetachArrayBuffer(buffer);
        }

        memoryObject.BufferObject = CreateWasmMemoryBuffer(memoryObject.Memory.Data);
    }

    /// <summary>https://webassembly.github.io/spec/js-api/#dom-memory-grow: grows the memory and returns its previous size in pages.</summary>
    /// <remarks>
    /// The agents that share a memory can grow it concurrently: mem_grow on a shared memory grows it by the delta and returns
    /// its previous size atomically, so that no requested page is lost.
    /// </remarks>
    internal ulong GrowWasmMemory(WebAssemblyMemoryObject memoryObject, ulong delta)
    {
        var memory = memoryObject.Memory;
        var previousBuffer = memoryObject.BufferObject;
        var previousSize = WasmCall(() => memory.Grow(delta));

        // https://webassembly.github.io/spec/js-api/#grow-the-memory-buffer: the buffer is refreshed, even when the memory did not move
        if (ReferenceEquals(previousBuffer, memoryObject.BufferObject))
        {
            RefreshWasmMemoryBuffer(memoryObject);
        }

        return previousSize;
    }

    /// <summary>
    /// HostResizeArrayBuffer and HostGrowSharedArrayBuffer for the resizable buffer of a memory
    /// (https://webassembly.github.io/spec/js-api/#sec-hostresizearraybuffer): the memory grows by whole pages, and never shrinks.
    /// </summary>
    private void ResizeWasmMemoryBuffer(WebAssemblyMemoryObject memoryObject, int newByteLength)
    {
        if ((ulong)newByteLength % WasmPageSize != 0)
            throw CreateRangeError("The buffer of a memory can only grow by a multiple of the page size");

        if (memoryObject.Memory.SharedBytes is not null)
        {
            // https://webassembly.github.io/threads/js-api/#sec-hostgrowsharedarraybuffer: the agents that share the memory can
            // grow it concurrently (Memory.grow, memory.grow), so the memory grows to the new length (a delta computed from a
            // length read before would grow it twice). As for SharedArrayBuffer.prototype.grow, a racing grow to the same
            // length succeeds, and a grow to a smaller length throws (https://tc39.es/ecma262/#sec-hostgrowsharedarraybuffer).
            ulong previousSize;
            try
            {
                previousSize = memoryObject.Memory.GrowTo((ulong)newByteLength / WasmPageSize);
            }
            catch (WasmAllocationException)
            {
                throw CreateRangeError("The memory cannot grow");
            }

            if (previousSize * WasmPageSize > (ulong)newByteLength)
                throw CreateRangeError("The memory cannot grow");

            RefreshWasmMemoryBuffer(memoryObject);
            return;
        }

        var byteLength = (ulong)memoryObject.Memory.Data.Length;
        if ((ulong)newByteLength < byteLength)
            throw CreateRangeError("The buffer of a memory can only grow by a multiple of the page size");

        try
        {
            GrowWasmMemory(memoryObject, ((ulong)newByteLength - byteLength) / WasmPageSize);
        }
        catch (Exception ex) when (ex is WasmAllocationException)
        {
            throw CreateRangeError("The memory cannot grow");
        }
    }

    /// <summary>https://webassembly.github.io/spec/js-api/#dom-memory-tofixedlengthbuffer</summary>
    internal TValue ToWasmFixedLengthMemoryBuffer(WebAssemblyMemoryObject memoryObject)
    {
        if (!memoryObject.IsBufferResizable)
            return GetWasmMemoryBuffer(memoryObject);

        if (memoryObject.IsShared)
        {
            memoryObject.BufferObject = CreateWasmSharedMemoryBuffer(memoryObject, resizable: false);
        }
        else
        {
            Adapter.DetachArrayBuffer((TValue)memoryObject.BufferObject!);
            memoryObject.BufferObject = CreateWasmMemoryBuffer(memoryObject.Memory.Data);
        }

        memoryObject.IsBufferResizable = false;
        return (TValue)memoryObject.BufferObject;
    }

    /// <summary>https://webassembly.github.io/spec/js-api/#dom-memory-toresizablebuffer: the memory must have a maximum.</summary>
    internal TValue ToWasmResizableMemoryBuffer(WebAssemblyMemoryObject memoryObject)
    {
        if (memoryObject.IsBufferResizable)
            return (TValue)memoryObject.BufferObject!;

        if (memoryObject.IsShared)
        {
            GetWasmMemoryMaxByteLength(memoryObject);
            memoryObject.BufferObject = CreateWasmSharedMemoryBuffer(memoryObject, resizable: true);
        }
        else
        {
            var buffer = CreateWasmResizableMemoryBuffer(memoryObject);
            Adapter.DetachArrayBuffer((TValue)memoryObject.BufferObject!);
            memoryObject.BufferObject = buffer;
        }

        memoryObject.IsBufferResizable = true;
        return (TValue)memoryObject.BufferObject;
    }


    // ----------------------------------------------------------------------------------------------------------------
    // Exported Functions and host functions
    // ----------------------------------------------------------------------------------------------------------------

    /// <summary>https://webassembly.github.io/spec/js-api/#a-new-exported-function</summary>
    internal TValue GetWasmExportedFunction(WasmFunction function)
    {
        var state = WebAssemblyState;
        if (state.ExportedFunctions.TryGetValue(function, out var existing))
            return (TValue)existing;

        var name = state.FunctionNames.TryGetValue(function, out var index) ? index : "0";
        var exportedFunction = Adapter.RunInRealm(EngineRealm, () => Adapter.CreateFunction(name, function.Type.Parameters.Length, (_, arguments) => CallWasmExportedFunction(function, arguments)));

        // The type reflection (https://webassembly.github.io/js-types/js-api/#exported-functions): the Exported Functions are WebAssembly.Function objects
        Adapter.SetPrototypeOf(exportedFunction, GetWasmFunctionPrototype());
        state.ExportedFunctions.AddOrUpdate(function, exportedFunction);
        state.FunctionAddresses.AddOrUpdate(exportedFunction, function);
        return exportedFunction;
    }

    /// <summary>https://webassembly.github.io/spec/js-api/#call-an-exported-function</summary>
    private TValue CallWasmExportedFunction(WasmFunction function, ReadOnlySpan<TValue> arguments)
    {
        var type = function.Type;
        if (type.HasV128OrExnRef)
            throw CreateTypeError("The function has a parameter or a result of type v128 or exnref");

        var parameters = type.Parameters;
        var wasmArguments = new WasmValue[parameters.Length];
        for (var i = 0; i < parameters.Length; i++)
        {
            wasmArguments[i] = ToWasmValue(i < arguments.Length ? arguments[i] : Adapter.Undefined, parameters[i]);
        }

        var results = new WasmValue[type.Results.Length];
        WasmCall(() =>
        {
            function.Invoke(wasmArguments, results);
            return 0;
        });

        return results.Length switch
        {
            0 => Adapter.Undefined,
            1 => ToJsValue(results[0]),
            _ => CreateArray([.. results.Select(ToJsValue)]),
        };
    }

    /// <summary>
    /// https://webassembly.github.io/spec/js-api/#create-a-host-function: the function stores the incumbent settings object
    /// (<paramref name="incumbent"/>), with which the callback runs.
    /// </summary>
    private WasmFunction CreateWasmHostFunction(TValue function, WasmFunctionType type, GlobalScope? incumbent = null)
    {
        var store = WebAssemblyState.Store;
        return WasmCall(() => store.CreateHostFunction(type, function, (arguments, results) => RunWasmHostFunction(function, type, incumbent, arguments, results)));
    }

    /// <summary>The incumbent global object (https://html.spec.whatwg.org/multipage/webappapis.html#incumbent), or null when the host does not track it.</summary>
    internal GlobalScope? GetWasmIncumbentGlobal() => Agent.Host is IWebIdlIncumbentHost host ? host.GetIncumbentGlobal() : null;

    /// <summary>
    /// https://webassembly.github.io/spec/js-api/#run-a-host-function: an exception thrown by the function is thrown in
    /// WebAssembly, as an exception of the JavaScript exception tag (or as the exception of an Exception object).
    /// </summary>
    private void RunWasmHostFunction(TValue function, WasmFunctionType type, GlobalScope? incumbent, ReadOnlySpan<WasmValue> arguments, Span<WasmValue> results)
    {
        var callbackRealm = Agent.GetAssociatedRealm(function) ?? this;
        TValue value;
        try
        {
            if (type.HasV128OrExnRef)
                throw CreateTypeError("The function has a parameter or a result of type v128 or exnref");

            var jsArguments = new TValue[arguments.Length];
            for (var i = 0; i < arguments.Length; i++)
            {
                jsArguments[i] = ToJsValue(arguments[i]);
            }

            var ret = InvokeWasmHostFunction(callbackRealm, function, incumbent, jsArguments);
            var resultTypes = type.Results;
            if (resultTypes.Length == 1)
            {
                results[0] = ToWasmValue(ret, resultTypes[0]);
            }
            else if (resultTypes.Length > 1)
            {
                // The iterable of the results
                var method = Adapter.IsObject(ret) ? Adapter.Get(ret, Adapter.GetWellKnownSymbol(JsWellKnownSymbol.Iterator)) : Adapter.Undefined;
                if (!Adapter.IsCallable(method))
                    throw CreateTypeError("The results of the function are not iterable");

                _wasmIterableToList ??= GetIntrinsic("iterableToList");
                var list = Adapter.Call(_wasmIterableToList, Adapter.Undefined, [ret, method]);
                var length = (int)Adapter.ToNumber(Adapter.Get(list, Key("length")));
                if (length != resultTypes.Length)
                    throw CreateTypeError($"The function returned {length} values instead of {resultTypes.Length}");

                for (var i = 0; i < resultTypes.Length; i++)
                {
                    results[i] = ToWasmValue(Adapter.Get(list, Key(i.ToString(System.Globalization.CultureInfo.InvariantCulture))), resultTypes[i]);
                }
            }

            return;
        }
        catch (Exception ex) when (Adapter.TryGetThrownValue(ex, out var thrown))
        {
            value = thrown;
        }

        // The exception is thrown in WebAssembly
        var store = WebAssemblyState.Store;
        var exception = Unwrap(value) is WebAssemblyExceptionObject exceptionObject
            ? exceptionObject.Exception
            : store.CreateException(store.JavaScriptExceptionTag, [WasmValue.FromReference(GetWasmHostReference(value))]);
        throw new WasmThrowException(exception);
    }

    /// <summary>Calls the JavaScript function of a host function (prepare to run script and to run a callback).</summary>
    private TValue InvokeWasmHostFunction(WebIdlRealm<TAdapter, TValue> callbackRealm, TValue function, GlobalScope? incumbent, TValue[] arguments)
    {
        if (Agent.Host.IsScriptRunning)
            return Adapter.Call(function, Adapter.Undefined, arguments);

        // A start function called by an instantiation of a task (WebAssembly.instantiate): no script is on the stack, the
        // incumbent is the one stored by the function ("prepare to run a callback with stored settings")
        using var incumbentScope = incumbent is not null && Agent.Host is IWebIdlIncumbentHost host ? host.EnterBackupIncumbent(incumbent) : null;
        return callbackRealm.Run(() => InvokeCallback(function, Adapter.Undefined, arguments, CallbackBehavior.RunWhenInactive));
    }

    // ----------------------------------------------------------------------------------------------------------------
    // Values
    // ----------------------------------------------------------------------------------------------------------------

    /// <summary>The host reference of a JavaScript value: the same reference for the same object (the host value cache).</summary>
    private WasmHostReference GetWasmHostReference(TValue value)
    {
        if (!Adapter.IsObject(value))
            return new WasmHostReference(value);

        return WebAssemblyState.HostReferences.GetValue(value, static v => new WasmHostReference(v));
    }

    /// <summary>https://webassembly.github.io/spec/js-api/#tojsvalue</summary>
    internal TValue ToJsValue(WasmValue value)
    {
        switch (value.Kind)
        {
            case WasmValueKind.I32:
                return Adapter.FromNumber(value.I32);
            case WasmValueKind.I64:
                return Adapter.FromBigInt(value.I64);
            case WasmValueKind.F32:
                return Adapter.FromNumber(value.F32);
            case WasmValueKind.F64:
                return Adapter.FromNumber(value.F64);
            case WasmValueKind.V128:
                throw CreateTypeError("A v128 value cannot be converted to a JavaScript value");
        }

        return value.Reference switch
        {
            null => Adapter.Null,
            WasmI31Reference i31 => Adapter.FromNumber(i31.Value),
            WasmFunction function => GetWasmExportedFunction(function),
            WasmHostReference host => (TValue)host.Value,
            WasmGcObject gcObject => GetWasmExportedGcObject(gcObject),
            _ => throw CreateTypeError("An exnref value cannot be converted to a JavaScript value"),
        };
    }

    /// <summary>https://webassembly.github.io/spec/js-api/#towebassemblyvalue</summary>
    internal WasmValue ToWasmValue(TValue value, WasmValueType type)
    {
        switch (type.Kind)
        {
            case WasmValueKind.I64:
                // ToBigInt64
                var bigint = Adapter.ToBigInt(value) & ulong.MaxValue;
                return WasmValue.FromI64(unchecked((long)(ulong)bigint));
            case WasmValueKind.I32:
                return WasmValue.FromI32(ToLong(value));
            case WasmValueKind.F32:
                return WasmValue.FromF32((float)Adapter.ToNumber(value));
            case WasmValueKind.F64:
                return WasmValue.FromF64(Adapter.ToNumber(value));
            case WasmValueKind.V128:
                throw CreateTypeError("A JavaScript value cannot be converted to a v128 value");
        }

        if (type.IsV128OrExnRef)
            throw CreateTypeError("A JavaScript value cannot be converted to an exnref value");

        object? reference;
        if (Adapter.IsNull(value))
        {
            if (!type.Nullable)
                throw CreateTypeError("The value cannot be null");

            return WasmValue.Null;
        }

        var state = WebAssemblyState;
        if (type.IsExternReference)
        {
            // ref.extern of the conversion to (ref any)
            if (type.Heap == WasmHeapKind.NoExtern)
                throw CreateTypeError("The value is not of type (ref noextern)");

            return WasmValue.FromReference(ToWasmAnyReference(value));
        }

        if (state.FunctionAddresses.TryGetValue(value, out var function) && type.IsFunctionReference)
        {
            reference = function;
        }
        else
        {
            reference = ToWasmAnyReference(value);
        }

        // match_valtype(actualtype, type): the concrete types are checked by the runtime
        var matches = reference switch
        {
            WasmFunction => type.Heap is WasmHeapKind.Func or WasmHeapKind.ConcreteFunc,
            WasmI31Reference => type.Heap is WasmHeapKind.Any or WasmHeapKind.Eq or WasmHeapKind.I31,
            WasmGcObject gcObject => type.Heap is WasmHeapKind.Any or WasmHeapKind.Eq || (gcObject.IsArray ? type.Heap is WasmHeapKind.Array or WasmHeapKind.ConcreteArray : type.Heap is WasmHeapKind.Struct or WasmHeapKind.ConcreteStruct),
            _ => type.Heap == WasmHeapKind.Any,
        };

        if (!matches)
            throw CreateTypeError($"The value is not of type {type}");

        return WasmValue.FromReference(reference);
    }

    /// <summary>The conversion of a JavaScript value (not null) to a reference of type <c>(ref any)</c>: an i31 reference, a struct or an array, or a host value.</summary>
    private object ToWasmAnyReference(TValue value)
    {
        if (Adapter.IsNumber(value))
        {
            var number = Adapter.AsNumber(value);
            if (number == Math.Truncate(number) && number >= -(1 << 30) && number < (1 << 30))
                return new WasmI31Reference((int)number);
        }

        if (WebAssemblyState.GcObjectAddresses.TryGetValue(value, out var gcObject))
            return gcObject;

        return GetWasmHostReference(value);
    }

    /// <summary>https://webassembly.github.io/spec/js-api/#create-a-new-exported-gc-object: an exotic object without properties.</summary>
    private TValue GetWasmExportedGcObject(WasmGcObject gcObject)
    {
        var state = WebAssemblyState;
        if (state.GcObjects.TryGetValue(gcObject, out var existing))
            return (TValue)existing;

        _wasmCreateGcObject ??= Adapter.Call(EvaluateBuiltIn("""
            (function (intrinsics) {
              'use strict';
              const { Proxy_, ObjectPreventExtensions, ObjectCreate } = intrinsics;

              // The internal methods are the ordinary ones of a non-extensible object without prototype nor properties
              const handler = { __proto__: null };
              return function () { return new Proxy_(ObjectPreventExtensions(ObjectCreate(null)), handler); };
            })
            """), Adapter.Undefined, [BuiltInIntrinsics]);
        var result = Adapter.RunInRealm(EngineRealm, () => Adapter.Call(_wasmCreateGcObject, Adapter.Undefined, []));
        state.GcObjects.AddOrUpdate(gcObject, result);
        state.GcObjectAddresses.AddOrUpdate(result, gcObject);
        return result;
    }

    /// <summary>
    /// https://webassembly.github.io/spec/js-api/#addressvaluetou64: [EnforceRange] unsigned long for i32, a BigInt in the
    /// range of u64 for i64.
    /// </summary>
    internal ulong ToWasmAddress(TValue value, bool is64)
    {
        if (!is64)
            return ToUnsignedLong(value, IntegerConversion.EnforceRange);

        var bigint = Adapter.ToBigInt(value);
        if (bigint < 0 || bigint > ulong.MaxValue)
            throw CreateTypeError("The value is outside the range of an i64 address");

        return (ulong)bigint;
    }

    /// <summary>https://webassembly.github.io/spec/js-api/#u64toaddressvalue</summary>
    internal TValue FromWasmAddress(ulong value, bool is64) => is64 ? Adapter.FromBigInt(new BigInteger(value)) : Adapter.FromNumber(value);

    /// <summary>https://webassembly.github.io/spec/js-api/#towebassemblyvaluetype (the ValueType enumeration)</summary>
    internal WasmValueType ToWasmValueType(TValue value)
    {
        var name = ToEnumerationValue(value, "ValueType", ["i32", "i64", "f32", "f64", "v128", "externref", "funcref", "anyfunc"]);
        return name switch
        {
            "i32" => WasmValueType.I32,
            "i64" => WasmValueType.I64,
            "f32" => WasmValueType.F32,
            "f64" => WasmValueType.F64,
            "v128" => WasmValueType.V128,
            "externref" => WasmValueType.ExternRef,
            _ => WasmValueType.FuncRef,
        };
    }

    // ----------------------------------------------------------------------------------------------------------------
    // Web API (https://webassembly.github.io/spec/web-api/)
    // ----------------------------------------------------------------------------------------------------------------

    /// <summary>
    /// compileStreaming() and instantiateStreaming(): https://webassembly.github.io/spec/web-api/#compile-a-potential-webassembly-response.
    /// The steps that read the Response object run in JavaScript (Fetch.js).
    /// </summary>
    private TValue WasmStreaming(ReadOnlySpan<TValue> arguments, bool instantiate)
    {
        var operationName = instantiate ? "instantiateStreaming" : "compileStreaming";
        if (arguments.Length < 1)
            throw NotEnoughArguments(operationName, 1, arguments.Length);

        var importObject = instantiate ? ToWasmImportObject(arguments, 1) : null;
        var options = ToWasmCompileOptions(arguments, instantiate ? 2 : 1);
        var (promise, resolve, reject) = CreateWasmPromise();

        if (_wasmStreaming is null)
        {
            var fetch = Features.FetchEnabled ? GetFetch() : Adapter.Undefined;
            var create = EvaluateBuiltIn("""
                (function (intrinsics, internals, arrayBuffer, headersGet) {
                  'use strict';
                  // The intrinsics of the realm (Intrinsics.js): WebAssembly.compileStreaming() can be called after the page
                  // patched the global object (e.g. WeakMap.prototype.get, which would receive the map of the internal slots
                  // of the Request and Response objects)
                  const { apply, weakMapGet, promiseThen: then, resolvePromise: resolve, TypeError_, stringCharCodeAt, stringSlice } = intrinsics;
                  const isSpaceOrTab = (mimeType, index) => { const c = apply(stringCharCodeAt, mimeType, [index]); return c === 0x09 || c === 0x20; };
                  // The essence of the MIME type, in ASCII lowercase (https://mimesniff.spec.whatwg.org/#mime-type-essence)
                  const isWasmMimeType = (mimeType) => {
                    let start = 0;
                    let end = mimeType.length;
                    while (start < end && isSpaceOrTab(mimeType, start)) start++;
                    while (end > start && isSpaceOrTab(mimeType, end - 1)) end--;
                    const expected = 'application/wasm';
                    if (end - start !== expected.length) return false;
                    for (let i = 0; i < expected.length; i++) {
                      const c = apply(stringCharCodeAt, mimeType, [start + i]);
                      if ((c >= 0x41 && c <= 0x5A ? c + 0x20 : c) !== apply(stringCharCodeAt, expected, [i])) return false;
                    }

                    return true;
                  };
                  // https://webassembly.github.io/spec/web-api/#compile-a-potential-webassembly-response: the bytes of the response
                  return function (source, onBytes, onError) {
                    apply(then, resolve(source), [(unwrappedSource) => {
                      const record = internals !== null && ((typeof unwrappedSource === 'object' && unwrappedSource !== null) || typeof unwrappedSource === 'function') ? apply(weakMapGet, internals, [unwrappedSource]) : undefined;
                      if (record === undefined || record.kind !== 'Response') return onError(new TypeError_('The argument is not a Response'));
                      const mimeType = apply(headersGet, record.headers, ['Content-Type']);
                      if (mimeType === null) return onError(new TypeError_("The response has no 'Content-Type' header"));
                      if (!isWasmMimeType(mimeType)) return onError(new TypeError_("The 'Content-Type' of the response is not 'application/wasm'"));
                      const response = record.response;
                      if (response.type !== 'basic' && response.type !== 'cors' && response.type !== 'default') return onError(new TypeError_('The response is not CORS-same-origin'));
                      if (response.status < 200 || response.status > 299) return onError(new TypeError_('The status of the response is not an ok status'));
                      let bodyPromise;
                      try {
                        bodyPromise = apply(arrayBuffer, unwrappedSource, []);
                      } catch (e) {
                        return onError(e);
                      }
                      apply(then, bodyPromise, [onBytes, onError]);
                    }, onError]);
                  };
                })
                """);
            _wasmStreaming = Adapter.Call(create, Adapter.Undefined,
            [
                BuiltInIntrinsics,
                Agent.FetchInternals ?? Adapter.Null,
                Features.FetchEnabled ? Adapter.Get(Adapter.Get(fetch, Key("cacheSupport")), Key("responseArrayBuffer")) : Adapter.Undefined,
                GetBuiltInScriptMember("Headers.get"),
            ]);
        }

        var incumbent = GetWasmIncumbentGlobal();
        var onBytes = Adapter.CreateFunction("", 1, (_, args) =>
        {
            byte[] bytes;
            try
            {
                bytes = ToWasmBytes(args[0]);
            }
            catch (Exception ex) when (Adapter.TryGetThrownValue(ex, out var thrown))
            {
                Adapter.Call(reject, Adapter.Undefined, [thrown]);
                return Adapter.Undefined;
            }

            CompileWasmModuleAsync(bytes, options, module =>
            {
                if (!instantiate)
                {
                    Adapter.Call(resolve, Adapter.Undefined, [GetWrapper(module)]);
                    return;
                }

                InstantiateWasmModuleAsync(module, importObject, incumbent, instance =>
                {
                    var result = CreateObject();
                    SetMember(result, "module", GetWrapper(module));
                    SetMember(result, "instance", instance);
                    Adapter.Call(resolve, Adapter.Undefined, [result]);
                }, error => Adapter.Call(reject, Adapter.Undefined, [error]));
            }, error => Adapter.Call(reject, Adapter.Undefined, [error]));
            return Adapter.Undefined;
        });
        Adapter.Call(_wasmStreaming, Adapter.Undefined, [arguments[0], onBytes, reject]);
        return promise;
    }
}
