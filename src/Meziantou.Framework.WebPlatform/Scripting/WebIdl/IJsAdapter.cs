using System.Diagnostics.CodeAnalysis;
using System.Numerics;

namespace Meziantou.Framework.WebPlatform.Scripting;

/// <summary>
/// The primitives of a JavaScript engine used by the WebIDL bindings (<see cref="WebIdlAgent{TAdapter, TValue}"/>). An engine
/// exposes the DOM by implementing this interface with a struct: the bindings are generic over the adapter
/// (<c>where TAdapter : struct, IJsAdapter&lt;TValue&gt;</c>), so the JIT specializes them for each engine (no boxing, no
/// interface dispatch).
/// </summary>
/// <typeparam name="TValue">The type of the JavaScript values of the engine (e.g. <c>object</c> for Meziantou.Framework.JavaScriptEngine).</typeparam>
/// <remarks>
/// <para>
/// The operations that can run JavaScript code (<see cref="ToNumber"/>, <see cref="Get"/>, <see cref="Call"/>...) throw the
/// exceptions of the engine; <see cref="TryGetThrownValue"/> converts them back to JavaScript values.
/// </para>
/// <para>
/// Realms are represented by opaque objects (<see cref="CurrentRealm"/>). The objects and functions created by the
/// adapter belong to the current realm: the bindings use <see cref="RunInRealm"/> to create them in the realm of a window.
/// </para>
/// <para>
/// Identity: the bindings compare the JavaScript objects by reference and cache data per object (the wrappers of the
/// callbacks, the custom element constructors...), so the adapter must return the same <typeparamref name="TValue"/>
/// instance for the same JavaScript object. <typeparamref name="TValue"/> may be <see cref="object"/> (e.g. when the
/// values of the engine are .NET strings and numbers).
/// </para>
/// <para>
/// Versioning: new primitives are added to this interface as default interface members implemented with the existing
/// primitives, so that the existing adapters keep compiling; an engine overrides them for performance.
/// </para>
/// </remarks>
public interface IJsAdapter<TValue>
    where TValue : class
{
    // ----------------------------------------------------------------------------------------------------------------
    // Values
    // ----------------------------------------------------------------------------------------------------------------

    /// <summary>Gets the <c>undefined</c> value.</summary>
    TValue Undefined { get; }

    /// <summary>Gets the <c>null</c> value.</summary>
    TValue Null { get; }

    /// <summary>Creates a boolean value.</summary>
    TValue FromBoolean(bool value);

    /// <summary>Creates a number value.</summary>
    TValue FromNumber(double value);

    /// <summary>Creates a string value.</summary>
    TValue FromString(string value);

    /// <summary>Creates a BigInt value.</summary>
    TValue FromBigInt(BigInteger value);

    /// <summary>Gets whether the value is <c>undefined</c>.</summary>
    bool IsUndefined(TValue value);

    /// <summary>Gets whether the value is <c>null</c>.</summary>
    bool IsNull(TValue value);

    /// <summary>Gets whether the value is a boolean.</summary>
    bool IsBoolean(TValue value);

    /// <summary>Gets whether the value is a number.</summary>
    bool IsNumber(TValue value);

    /// <summary>Gets whether the value is a BigInt.</summary>
    bool IsBigInt(TValue value);

    /// <summary>Gets whether the value is a string.</summary>
    bool IsString(TValue value);

    /// <summary>Gets whether the value is a symbol.</summary>
    bool IsSymbol(TValue value);

    /// <summary>Gets whether the value is an object (including functions).</summary>
    bool IsObject(TValue value);

    /// <summary>Gets whether the value is callable (https://tc39.es/ecma262/#sec-iscallable).</summary>
    bool IsCallable(TValue value);

    /// <summary>Gets whether the value is a constructor (https://tc39.es/ecma262/#sec-isconstructor).</summary>
    bool IsConstructor(TValue value);

    /// <summary>Gets whether the value is an Array exotic object (https://tc39.es/ecma262/#sec-array-exotic-objects), not a Proxy of an array.</summary>
    bool IsArray(TValue value);

    /// <summary>Gets whether the value is a Date object.</summary>
    bool IsDate(TValue value);

    /// <summary>
    /// Returns whether a .NET object is a value of the engine, and not another .NET object given to the bindings (e.g. a
    /// platform object or a list, which the bindings convert). The default implementation tests whether it is a
    /// <typeparamref name="TValue"/>: an adapter whose values have no specific type (e.g. <typeparamref name="TValue"/> is
    /// <see cref="object"/>) overrides it.
    /// </summary>
    bool IsValue(object value) => value is TValue;

    /// <summary>Returns the value of a boolean.</summary>
    bool AsBoolean(TValue value);

    /// <summary>Returns the value of a number.</summary>
    double AsNumber(TValue value);

    /// <summary>Returns the value of a string.</summary>
    string AsString(TValue value);

    /// <summary>Returns the time value of a Date object (milliseconds since the Unix epoch, or NaN).</summary>
    double AsDate(TValue value);

    /// <summary>Creates a Date object in the current realm.</summary>
    TValue CreateDate(double timeValue);

    // ----------------------------------------------------------------------------------------------------------------
    // Abstract operations (https://tc39.es/ecma262/#sec-type-conversion). They may run JavaScript code.
    // ----------------------------------------------------------------------------------------------------------------

    /// <summary>https://tc39.es/ecma262/#sec-tonumber</summary>
    double ToNumber(TValue value);

    /// <summary>https://tc39.es/ecma262/#sec-tostring (throws a TypeError for a symbol).</summary>
    string ToString(TValue value);

    /// <summary>https://tc39.es/ecma262/#sec-toboolean</summary>
    bool ToBoolean(TValue value);

    /// <summary>https://tc39.es/ecma262/#sec-tobigint</summary>
    BigInteger ToBigInt(TValue value);

    // ----------------------------------------------------------------------------------------------------------------
    // Objects
    // ----------------------------------------------------------------------------------------------------------------

    /// <summary>[[Get]] (https://tc39.es/ecma262/#sec-get-o-p). <paramref name="key"/> is a string or a symbol.</summary>
    TValue Get(TValue obj, TValue key);

    /// <summary>[[Set]] (https://tc39.es/ecma262/#sec-set-o-p-v-throw), throwing a TypeError on failure.</summary>
    void Set(TValue obj, TValue key, TValue value);

    /// <summary>[[DefineOwnProperty]] (https://tc39.es/ecma262/#sec-definepropertyorthrow). Returns false on failure.</summary>
    bool DefineOwnProperty(TValue obj, TValue key, in JsPropertyDescriptor<TValue> descriptor);

    /// <summary>[[GetOwnProperty]]. Returns false when the property does not exist.</summary>
    bool GetOwnProperty(TValue obj, TValue key, out JsPropertyDescriptor<TValue> descriptor);

    /// <summary>[[HasProperty]].</summary>
    bool HasProperty(TValue obj, TValue key);

    /// <summary>[[Delete]].</summary>
    bool Delete(TValue obj, TValue key);

    /// <summary>[[OwnPropertyKeys]]: the strings and symbols.</summary>
    IReadOnlyList<TValue> OwnKeys(TValue obj);

    /// <summary>[[GetPrototypeOf]].</summary>
    TValue GetPrototypeOf(TValue obj);

    /// <summary>
    /// Whether the value is a revoked proxy (its [[GetPrototypeOf]] throws). <paramref name="objectPrototype"/> is the
    /// <c>%Object.prototype%</c> of the realm in which the proxy was created, or <see langword="null"/> when the engine does not track it.
    /// </summary>
    bool IsRevokedProxy(TValue value, out TValue? objectPrototype)
    {
        objectPrototype = null;
        return false;
    }

    /// <summary>
    /// Returns the realm of the engine in which a function object or a proxy (revoked or not) was created, without running
    /// code of the page (e.g. a trap of the proxy), or null for another value, or when the engine does not track it: the
    /// associated realm of the object (https://webidl.spec.whatwg.org/#dfn-associated-realm) is then found from its prototype
    /// chain. The default implementation returns null.
    /// </summary>
    object? GetCreationRealm(TValue value) => null;

    /// <summary>
    /// Returns GetFunctionRealm(constructor) (https://tc39.es/ecma262/#sec-getfunctionrealm) of a function object, of a bound
    /// function (the realm of its target function) or of a proxy that is not revoked (the realm of its target), or null as
    /// <see cref="GetCreationRealm"/>. The default implementation returns <see cref="GetCreationRealm"/>.
    /// </summary>
    object? GetFunctionRealm(TValue value) => GetCreationRealm(value);

    /// <summary>[[SetPrototypeOf]].</summary>
    bool SetPrototypeOf(TValue obj, TValue prototype);

    /// <summary>Creates an ordinary object in the current realm, whose prototype is <paramref name="prototype"/> (an object or <c>null</c>).</summary>
    TValue CreateObject(TValue prototype);

    /// <summary>Creates an array in the current realm.</summary>
    TValue CreateArray(ReadOnlySpan<TValue> items);

    /// <summary>
    /// Creates a built-in function object in the current realm (https://tc39.es/ecma262/#sec-createbuiltinfunction): its
    /// <c>name</c> and <c>length</c> properties are set, it is not a constructor, and it has no <c>prototype</c> property.
    /// </summary>
    TValue CreateFunction(string name, int length, JsHostFunction<TValue> function);

    /// <summary>[[Call]] (https://tc39.es/ecma262/#sec-call).</summary>
    TValue Call(TValue function, TValue thisValue, ReadOnlySpan<TValue> arguments);

    /// <summary>[[Construct]] (https://tc39.es/ecma262/#sec-construct).</summary>
    TValue Construct(TValue constructor, ReadOnlySpan<TValue> arguments, TValue newTarget);

    // ----------------------------------------------------------------------------------------------------------------
    // Platform objects (https://webidl.spec.whatwg.org/#dfn-platform-object)
    // ----------------------------------------------------------------------------------------------------------------

    /// <summary>
    /// Creates the JavaScript object of a .NET platform object in the current realm. When <paramref name="handler"/> is not
    /// null, the object is a host exotic object whose internal methods call the handler first (the legacy platform objects).
    /// </summary>
    TValue CreatePlatformObject(TValue prototype, object target, IJsHostObjectHandler<TValue>? handler);

    /// <summary>Returns the .NET object of a JavaScript platform object created by <see cref="CreatePlatformObject"/>.</summary>
    bool TryGetPlatformObject(TValue value, [NotNullWhen(true)] out object? target);

    /// <summary>
    /// Performs an ordinary internal method of a host exotic object, bypassing its <see cref="IJsHostObjectHandler{TValue}"/>
    /// (e.g. OrdinaryGetOwnProperty, https://tc39.es/ecma262/#sec-ordinarygetownproperty).
    /// </summary>
    bool OrdinaryGetOwnProperty(TValue obj, TValue key, out JsPropertyDescriptor<TValue> descriptor);

    /// <summary>OrdinaryDefineOwnProperty (https://tc39.es/ecma262/#sec-ordinarydefineownproperty) of a host exotic object.</summary>
    bool OrdinaryDefineOwnProperty(TValue obj, TValue key, in JsPropertyDescriptor<TValue> descriptor);

    /// <summary>OrdinaryDelete (https://tc39.es/ecma262/#sec-ordinarydelete) of a host exotic object.</summary>
    bool OrdinaryDelete(TValue obj, TValue key);

    /// <summary>OrdinaryOwnPropertyKeys (https://tc39.es/ecma262/#sec-ordinaryownpropertykeys) of a host exotic object.</summary>
    IReadOnlyList<TValue> OrdinaryOwnKeys(TValue obj);

    /// <summary>
    /// Creates the JavaScript object of a cross-origin platform object (a <c>Location</c> object,
    /// https://html.spec.whatwg.org/multipage/nav-history-apis.html#the-location-interface) in the current realm: its
    /// prototype cannot be changed, it cannot be made non-extensible, and its internal methods are the cross-origin ones of
    /// <paramref name="handler"/> when the current realm is not same origin-domain with the object. Returns null when the
    /// engine does not support it (the object is then created by <see cref="CreatePlatformObject"/>, and only its members check
    /// the origin of their caller). The default implementation returns null.
    /// </summary>
    TValue? CreateCrossOriginPlatformObject(TValue prototype, object target, IJsCrossOriginObjectHandler<TValue> handler) => null;

    /// <summary>
    /// Creates a WindowProxy exotic object (https://html.spec.whatwg.org/multipage/nav-history-apis.html#the-windowproxy-exotic-object)
    /// whose internal methods are implemented with <paramref name="handler"/>. It belongs to no realm. Returns null when the
    /// engine does not support it: a window is then exposed by its global object. The default implementation returns null.
    /// </summary>
    TValue? CreateWindowProxy(IJsWindowProxyHandler<TValue> handler) => null;

    /// <summary>
    /// Sets the this value of the global code of a realm (its [[GlobalThisValue]], also the value of <c>globalThis</c>):
    /// the WindowProxy of a window. Returns false when the engine does not support it (the this value is then the global
    /// object). The default implementation returns false.
    /// </summary>
    bool TrySetGlobalThis(object realm, TValue thisValue) => false;

    // ----------------------------------------------------------------------------------------------------------------
    // Errors
    // ----------------------------------------------------------------------------------------------------------------

    /// <summary>Returns the .NET exception that throws <paramref name="value"/> in the engine.</summary>
    Exception CreateException(TValue value);

    /// <summary>Returns the JavaScript value thrown by an exception of the engine, or false for another exception.</summary>
    bool TryGetThrownValue(Exception exception, [NotNullWhen(true)] out TValue? value);

    /// <summary>
    /// Returns whether an exception aborts the running script (e.g. the termination of a worker): it is not a JavaScript
    /// exception, and is not converted by the DOM. The default implementation returns false.
    /// </summary>
    bool IsTerminationException(Exception exception) => false;

    /// <summary>Returns the information of an error value: its message, file name, line and column.</summary>
    JsErrorInformation GetErrorInformation(TValue error);

    // ----------------------------------------------------------------------------------------------------------------
    // Realms and symbols
    // ----------------------------------------------------------------------------------------------------------------

    /// <summary>Gets the realm of the running execution context.</summary>
    object CurrentRealm { get; }

    /// <summary>Gets the global object of a realm.</summary>
    TValue GetGlobalObject(object realm);

    /// <summary>Runs <paramref name="action"/> with <paramref name="realm"/> as the current realm.</summary>
    TResult RunInRealm<TResult>(object realm, Func<TResult> action);

    /// <summary>Returns whether <paramref name="realm"/> is the realm of the running execution context.</summary>
    bool IsCurrentRealm(object realm) => ReferenceEquals(CurrentRealm, realm);

    /// <summary>Evaluates code in a realm, as an indirect eval (https://tc39.es/ecma262/#sec-performeval). It does not run the jobs.</summary>
    TValue Evaluate(object realm, string code);

    /// <summary>
    /// Evaluates a script of the implementation (a constant source text, e.g. Fetch.js) in a realm, as <see cref="Evaluate"/>:
    /// the adapter may parse it once for all the realms. It does not run the jobs. The default implementation calls
    /// <see cref="Evaluate"/>.
    /// </summary>
    TValue EvaluateBuiltIn(object realm, string code) => Evaluate(realm, code);

    /// <summary>Returns a well-known symbol (https://tc39.es/ecma262/#sec-well-known-symbols).</summary>
    TValue GetWellKnownSymbol(JsWellKnownSymbol symbol);

    /// <summary>
    /// Returns a function of the current realm that adds reactions to a promise as <c>Promise.prototype.then</c> (the promise is
    /// its <c>this</c> value, and it returns a new promise of the realm), but that does not read the properties of the promise:
    /// PerformPromiseThen (https://tc39.es/ecma262/#sec-performpromisethen). Returns null when the engine has no such function
    /// (the default implementation): the scripts of the implementation then use <c>Promise.prototype.then</c>, and a page that
    /// replaces <c>Promise.prototype.constructor</c> can see their promises.
    /// </summary>
    TValue? GetPerformPromiseThen() => null;

    /// <summary>
    /// Returns whether a value is an object that has an internal slot, or null when the adapter cannot tell (the default
    /// implementation). The structured serialization needs it: the objects of an adapter that cannot tell are not serialized,
    /// except the ones that <see cref="IsOrdinaryObject"/> knows.
    /// </summary>
    bool? HasInternalSlot(TValue value, JsInternalSlot slot) => null;

    /// <summary>
    /// Returns whether a value is an ordinary object without internal slot of its own (e.g. an object literal, an instance of
    /// a class, but not a function, a promise or a proxy), or null when the adapter cannot tell (the default implementation).
    /// The structured serialization rejects the objects that are not ordinary and that it does not know.
    /// </summary>
    bool? IsOrdinaryObject(TValue value) => null;

    /// <summary>
    /// Returns whether a value is a typed array or a <c>DataView</c> that tracks the length of a resizable buffer (its
    /// [[ArrayLength]] or [[ByteLength]] is auto). The default implementation returns false: the clone of such a view has a
    /// fixed length.
    /// </summary>
    bool IsLengthTrackingView(TValue value) => false;

    /// <summary>
    /// Defines a data property whose value is created on first access (e.g. the interface objects of the global object,
    /// most of which are never used). The default implementation creates the value immediately.
    /// </summary>
    void DefineLazyDataProperty(TValue obj, TValue key, Func<TValue> factory, bool writable, bool enumerable, bool configurable)
    {
        ArgumentNullException.ThrowIfNull(factory);
        DefineOwnProperty(obj, key, JsPropertyDescriptor<TValue>.Data(factory(), writable, enumerable, configurable));
    }

    /// <summary>
    /// Defines an accessor property whose functions are created on first access (e.g. the attributes of the interfaces, most
    /// of which are never used). <paramref name="setterFactory"/> is null when the property has no setter. The default
    /// implementation creates the functions immediately.
    /// </summary>
    void DefineLazyAccessorProperty(TValue obj, TValue key, Func<TValue> getterFactory, Func<TValue>? setterFactory, bool enumerable, bool configurable)
    {
        ArgumentNullException.ThrowIfNull(getterFactory);
        DefineOwnProperty(obj, key, JsPropertyDescriptor<TValue>.Accessor(getterFactory(), setterFactory is null ? Undefined : setterFactory(), enumerable, configurable));
    }

    /// <summary>
    /// Defines a data property whose value is created on first access by <paramref name="factory"/> (one object per property
    /// instead of a closure: the interface objects of a realm are defined this way). The default implementation calls
    /// <see cref="DefineLazyDataProperty(TValue, TValue, Func{TValue}, bool, bool, bool)"/>.
    /// </summary>
    void DefineLazyDataProperty(TValue obj, TValue key, IJsLazyValue<TValue> factory, bool writable, bool enumerable, bool configurable)
    {
        ArgumentNullException.ThrowIfNull(factory);
        DefineLazyDataProperty(obj, key, factory.CreateValue, writable, enumerable, configurable);
    }

    /// <summary>
    /// Defines an accessor property whose functions are created on first access by <paramref name="factory"/> (one object per
    /// property instead of closures: the attributes of the interfaces are defined this way). The default implementation calls
    /// <see cref="DefineLazyAccessorProperty(TValue, TValue, Func{TValue}, Func{TValue}?, bool, bool)"/>.
    /// </summary>
    void DefineLazyAccessorProperty(TValue obj, TValue key, IJsLazyAccessor<TValue> factory, bool hasSetter, bool enumerable, bool configurable)
    {
        ArgumentNullException.ThrowIfNull(factory);
        DefineLazyAccessorProperty(obj, key, factory.CreateGetter, hasSetter ? factory.CreateSetter : null, enumerable, configurable);
    }

    /// <summary>
    /// Prepares an object for <paramref name="count"/> more properties (e.g. the interface objects of a global object), so
    /// that an engine can allocate their storage once. It does not change the behavior of the object. The default
    /// implementation does nothing.
    /// </summary>
    void ReserveProperties(TValue obj, int count)
    {
    }

    /// <summary>
    /// Gets the number of own properties of an object, without running code: the bindings remember the sizes of the objects
    /// they create, and call <see cref="ReserveProperties(TValue, int)"/> with them in the next realms. The default
    /// implementation returns 0 (unknown).
    /// </summary>
    int GetPropertyCount(TValue obj) => 0;

    /// <summary>
    /// Makes an object an immutable prototype exotic object (https://tc39.es/ecma262/#sec-immutable-prototype-exotic-objects),
    /// if the engine supports it: its [[SetPrototypeOf]] only accepts its current prototype. A proxy is left unchanged (its
    /// handler defines its [[SetPrototypeOf]]). Returns false when the engine does not support it: the bindings then replace
    /// the built-in functions that change prototypes (see <see cref="WebIdlRealm{TAdapter, TValue}"/>). The default
    /// implementation returns false.
    /// </summary>
    bool TryMakePrototypeImmutable(TValue obj) => false;

    /// <summary>
    /// Sets the [[Stack]] internal slot of an error (https://tc39.es/proposal-error-stack-accessor/), read by the
    /// <c>Error.prototype.stack</c> accessor: the stack of a deserialized error
    /// (https://html.spec.whatwg.org/multipage/structured-data.html#structureddeserialize). Returns false when the engine
    /// has no such slot (the stack is then an own data property of the error). The default implementation returns false.
    /// </summary>
    [Experimental(ExperimentalApis.ErrorStackAccessor, UrlFormat = ExperimentalApis.UrlFormat)]
    bool TrySetErrorStack(TValue error, string stack) => false;

    /// <summary>
    /// Gives a platform object created by <see cref="CreatePlatformObject"/> an [[ErrorData]] internal slot: a
    /// <c>DOMException</c> (https://webidl.spec.whatwg.org/#es-DOMException-specialness), for which <c>Error.isError</c>
    /// returns true. The engine also sets its stack trace to the one of the running code, whose first line is
    /// <paramref name="stackHeader"/>, read by the <c>Error.prototype.stack</c> accessor
    /// (https://tc39.es/proposal-error-stack-accessor/). Returns false when the engine does not support it: the object then
    /// gets an own <c>stack</c> data property. The default implementation returns false.
    /// </summary>
    bool TryInitializeErrorData(TValue obj, string stackHeader) => false;

    /// <summary>
    /// Returns %AbstractModuleSource% of the current realm (https://tc39.es/proposal-source-phase-imports/#sec-abstractmodulesource-objects),
    /// which the interface object of <c>WebAssembly.Module</c> extends
    /// (https://webassembly.github.io/esm-integration/js-api/index.html#webassembly-module-objects), or null when the engine does
    /// not implement the source phase imports: the interface then extends nothing. The default implementation returns null.
    /// </summary>
    [Experimental(ExperimentalApis.SourcePhaseImports, UrlFormat = ExperimentalApis.UrlFormat)]
    TValue? GetAbstractModuleSource() => null;

    /// <summary>
    /// Sets the [[ModuleSourceClassName]] internal slot of a platform object created by <see cref="CreatePlatformObject"/>
    /// (e.g. <c>WebAssembly.Module</c>), read by the <c>%AbstractModuleSource%.prototype[@@toStringTag]</c> getter. The
    /// default implementation does nothing.
    /// </summary>
    [Experimental(ExperimentalApis.SourcePhaseImports, UrlFormat = ExperimentalApis.UrlFormat)]
    void SetModuleSourceClassName(TValue obj, string className)
    {
    }

    /// <summary>
    /// Returns the module record of a module namespace object (its [[Module]] internal slot), or null when
    /// <paramref name="value"/> is not a module namespace object. <c>WebAssembly.namespaceInstance()</c> returns the instance
    /// of the WebAssembly module whose namespace object it gets
    /// (https://webassembly.github.io/esm-integration/js-api/index.html#dom-webassembly-namespaceinstance). The default
    /// implementation returns null.
    /// </summary>
    [Experimental(ExperimentalApis.SourcePhaseImports, UrlFormat = ExperimentalApis.UrlFormat)]
    object? GetModuleOfNamespace(TValue value) => null;

    // ----------------------------------------------------------------------------------------------------------------
    // Buffer sources (https://webidl.spec.whatwg.org/#idl-buffer-source-types)
    // ----------------------------------------------------------------------------------------------------------------

    /// <summary>
    /// Gets the kind and the bytes of an <c>ArrayBuffer</c>, a <c>SharedArrayBuffer</c>, a typed array or a <c>DataView</c>
    /// (the objects with an [[ArrayBufferData]], [[TypedArrayName]] or [[DataView]] internal slot), without running
    /// JavaScript code. <paramref name="bytes"/> is a view of the data block of the buffer, so that the writes are visible
    /// to JavaScript; it is empty when the buffer is detached. <paramref name="isShared"/> is true when the buffer (or the
    /// viewed buffer) is a <c>SharedArrayBuffer</c>. Returns false for other values. The default implementation returns
    /// false: the buffer source types cannot be converted.
    /// </summary>
    bool TryGetBufferSource(TValue value, out JsBufferKind kind, out bool isShared, out Memory<byte> bytes)
    {
        kind = default;
        isShared = false;
        bytes = default;
        return false;
    }

    /// <summary>
    /// Gets whether a buffer source is backed by a resizable <c>ArrayBuffer</c> or a growable <c>SharedArrayBuffer</c> (the
    /// buffer itself, or the buffer that a view views), which the buffer source types reject unless they have the
    /// [AllowResizable] extended attribute (https://webidl.spec.whatwg.org/#AllowResizable). The default implementation
    /// returns false: the resizable buffers are accepted.
    /// </summary>
    bool IsResizableBuffer(TValue value) => false;

    /// <summary>
    /// Returns the shared data block of a <c>SharedArrayBuffer</c> ([[ArrayBufferData]]), an opaque object that
    /// <see cref="SetSharedDataBlock"/> can give to another <c>SharedArrayBuffer</c> of any engine instance of the adapter
    /// (possibly on another thread), so that they share their memory (the structured serialization of the
    /// <c>SharedArrayBuffer</c> objects). Returns null for other values, or when the engine cannot share the memory of its
    /// buffers. The default implementation returns null.
    /// </summary>
    object? GetSharedDataBlock(TValue sharedArrayBuffer) => null;

    /// <summary>
    /// Replaces the data block of a new <c>SharedArrayBuffer</c> of the same byte length by a data block returned by
    /// <see cref="GetSharedDataBlock"/>. Returns false when it is not supported. The default implementation returns false.
    /// </summary>
    bool SetSharedDataBlock(TValue sharedArrayBuffer, object dataBlock) => false;

    /// <summary>
    /// Creates a <c>SharedArrayBuffer</c> in the current realm whose data block is a data block returned by
    /// <see cref="GetSharedDataBlock"/> (of any engine instance of the adapter), so that the buffers share their memory.
    /// Returns null when it is not supported (the bindings then use <see cref="SetSharedDataBlock"/>). The default
    /// implementation returns null.
    /// </summary>
    TValue? CreateSharedArrayBuffer(object dataBlock) => null;

    /// <summary>
    /// Creates an <c>ArrayBuffer</c> containing a copy of <paramref name="bytes"/> in the current realm. The default
    /// implementation constructs it with the intrinsic <c>ArrayBuffer</c> and <c>Uint8Array</c> constructors of the realm.
    /// </summary>
    TValue CreateArrayBuffer(ReadOnlySpan<byte> bytes)
    {
        var intrinsics = GetRealmIntrinsics();
        var arrayBufferConstructor = Get(intrinsics, FromString("ArrayBuffer_"));
        var buffer = Construct(arrayBufferConstructor, [FromNumber(bytes.Length)], arrayBufferConstructor);
        var uint8ArrayConstructor = Get(intrinsics, FromString("Uint8Array_"));
        var view = Construct(uint8ArrayConstructor, [buffer], uint8ArrayConstructor);
        for (var i = 0; i < bytes.Length; i++)
        {
            Set(view, FromString(i.ToString(System.Globalization.CultureInfo.InvariantCulture)), FromNumber(bytes[i]));
        }

        return buffer;
    }

    /// <summary>
    /// Creates an <c>ArrayBuffer</c> in the current realm whose data block is <paramref name="data"/> (the bytes are shared,
    /// not copied), and whose [[ArrayBufferDetachKey]] is <paramref name="detachKey"/>: it cannot be transferred or detached
    /// by scripts (e.g. the buffer of a <c>WebAssembly.Memory</c>). Returns null when the engine does not support it. The
    /// default implementation returns null.
    /// </summary>
    TValue? CreateArrayBufferWithData(byte[] data, string detachKey) => null;

    /// <summary>Detaches an <c>ArrayBuffer</c> created by <see cref="CreateArrayBufferWithData"/> (DetachArrayBuffer with its detach key).</summary>
    void DetachArrayBuffer(TValue arrayBuffer)
    {
    }

    /// <summary>
    /// Creates a resizable <c>ArrayBuffer</c> in the current realm whose data block is <paramref name="data"/> (as
    /// <see cref="CreateArrayBufferWithData"/>), whose maximum byte length is <paramref name="maxByteLength"/>, and whose
    /// <c>resize()</c> calls <paramref name="resize"/> with the buffer and the new byte length (HostResizeArrayBuffer,
    /// https://tc39.es/ecma262/#sec-hostresizearraybuffer): it resizes the buffer with <see cref="SetArrayBufferData"/>, or
    /// throws. Returns null when the engine does not support it. The default implementation returns null.
    /// </summary>
    TValue? CreateResizableArrayBufferWithData(byte[] data, int maxByteLength, string detachKey, Action<TValue, int> resize) => null;

    /// <summary>
    /// Replaces the data block of a buffer created by <see cref="CreateResizableArrayBufferWithData"/>: its byte length
    /// becomes the length of <paramref name="data"/>. The default implementation does nothing.
    /// </summary>
    void SetArrayBufferData(TValue arrayBuffer, byte[] data)
    {
    }

    /// <summary>
    /// Creates a fixed-length <c>SharedArrayBuffer</c> in the current realm whose data is the first
    /// <paramref name="byteLength"/> bytes of a data block returned by <see cref="GetSharedDataBlock"/>: it keeps its byte
    /// length when the block grows. Returns null when it is not supported. The default implementation returns null.
    /// </summary>
    TValue? CreateFixedLengthSharedArrayBuffer(object dataBlock, int byteLength) => null;

    /// <summary>
    /// Creates a growable <c>SharedArrayBuffer</c> in the current realm whose data is a growable data block returned by
    /// <see cref="GetSharedDataBlock"/>, and whose <c>grow()</c> calls <paramref name="grow"/> with the buffer and the new
    /// byte length (HostGrowSharedArrayBuffer, https://tc39.es/ecma262/#sec-hostgrowsharedarraybuffer): it grows the block
    /// with <see cref="GrowSharedDataBlock"/>, or throws. Returns null when it is not supported. The default implementation
    /// returns null.
    /// </summary>
    TValue? CreateGrowableSharedArrayBuffer(object dataBlock, Action<TValue, int> grow) => null;

    /// <summary>The byte length of a data block returned by <see cref="GetSharedDataBlock"/>. The default implementation returns 0.</summary>
    int GetSharedDataBlockByteLength(object dataBlock) => 0;

    /// <summary>
    /// Grows a growable data block returned by <see cref="GetSharedDataBlock"/> by <paramref name="deltaByteLength"/> bytes
    /// and returns its previous byte length in <paramref name="previousByteLength"/>, atomically: the agents that grow the
    /// block concurrently each add their delta. Returns false when the block cannot grow. The default implementation
    /// returns false.
    /// </summary>
    bool GrowSharedDataBlock(object dataBlock, int deltaByteLength, out int previousByteLength)
    {
        previousByteLength = 0;
        return false;
    }

    /// <summary>
    /// Grows a growable data block returned by <see cref="GetSharedDataBlock"/> to <paramref name="newByteLength"/> bytes,
    /// atomically (HostGrowSharedArrayBuffer, https://tc39.es/ecma262/#sec-hostgrowsharedarraybuffer): the agents that grow
    /// the block concurrently to the same length grow it once. Returns true when the block has grown or already has this
    /// length, and false when the new length is less than the byte length or greater than the maximum byte length of the
    /// block. The default implementation returns false.
    /// </summary>
    bool GrowSharedDataBlockTo(object dataBlock, int newByteLength) => false;

    /// <summary>
    /// Creates a growable shared data block of <paramref name="byteLength"/> zeroed bytes, which can grow to
    /// <paramref name="maxByteLength"/> bytes without moving (the bytes of a shared <c>WebAssembly.Memory</c>). Its
    /// <see cref="IGrowableSharedDataBlock.DataBlock"/> is the data block of <c>SharedArrayBuffer</c> objects (see
    /// <see cref="GetSharedDataBlock"/>). The block must not reference the engine instance that creates it: the agents of
    /// other engine instances use it, and it lives as long as the memory. Returns null when it is not supported or when the
    /// memory cannot be allocated. The default implementation returns null.
    /// </summary>
    IGrowableSharedDataBlock? CreateGrowableSharedDataBlock(int byteLength, int maxByteLength) => null;

    /// <summary>
    /// Creates a typed array or a <c>DataView</c> (<paramref name="kind"/>) of <paramref name="length"/> elements viewing
    /// <paramref name="buffer"/> from <paramref name="byteOffset"/>, in the current realm. The default implementation calls
    /// the constructor of the global object.
    /// </summary>
    TValue CreateArrayBufferView(JsBufferKind kind, TValue buffer, int byteOffset, int length)
    {
        var name = JsBufferSource.GetName(kind);
        var constructor = JsRealmIntrinsics.TryGet(CurrentRealm, out var intrinsics)
            ? Get(kind == JsBufferKind.DataView ? (TValue)intrinsics : Get((TValue)intrinsics, FromString("typedArrayConstructors")), FromString(kind == JsBufferKind.DataView ? "DataView_" : name))
            : Get(GetGlobalObject(CurrentRealm), FromString(name));
        return Construct(constructor, [buffer, FromNumber(byteOffset), FromNumber(length)], constructor);
    }

    /// <summary>
    /// Creates a built-in function object that is a constructor in the current realm (e.g. an interface object,
    /// https://webidl.spec.whatwg.org/#interface-object): its <c>name</c> and <c>length</c> properties are set, it has no
    /// <c>prototype</c> property, and <c>Function.prototype.toString</c> returns its NativeFunction representation
    /// (<c>function name() { [native code] }</c>). [[Call]] and [[Construct]] call <paramref name="constructor"/>; NewTarget
    /// is undefined for [[Call]]. The default implementation returns a Proxy of a script function.
    /// </summary>
    TValue CreateConstructor(string name, int length, JsHostConstructor<TValue> constructor)
    {
        ArgumentNullException.ThrowIfNull(constructor);
        var adapter = this;
        var construct = CreateFunction(name, 2, (_, arguments) =>
        {
            var array = arguments[1];
            var count = (int)adapter.ToNumber(adapter.Get(array, adapter.FromString("length")));
            var items = new TValue[count];
            for (var i = 0; i < count; i++)
            {
                items[i] = adapter.Get(array, adapter.FromString(i.ToString(System.Globalization.CultureInfo.InvariantCulture)));
            }

            return constructor(items, arguments[0]);
        });

        // A Proxy: the [[Construct]] of an ordinary function would get NewTarget.prototype before calling the constructor
        var create = EvaluateBuiltIn(CurrentRealm, """
            (function (intrinsics, name, length, construct) {
              'use strict';
              const { defineProperty, Proxy_ } = intrinsics;
              const f = function () {};
              defineProperty(f, 'length', { __proto__: null, value: length });
              defineProperty(f, 'name', { __proto__: null, value: name });
              return new Proxy_(f, {
                __proto__: null,
                apply: (target, thisArgument, args) => construct(undefined, args),
                construct: (target, args, newTarget) => construct(newTarget, args),
              });
            })
            """);
        return Call(create, Undefined, [GetRealmIntrinsics(), FromString(name), FromNumber(length), construct]);
    }

    /// <summary>
    /// Creates the JavaScript object of a .NET platform object in the current realm, as <see cref="CreatePlatformObject"/>
    /// with a handler, that also has a [[Call]] internal method (<paramref name="call"/>) and an [[IsHTMLDDA]] internal slot
    /// (https://tc39.es/ecma262/#sec-IsHTMLDDA-internal-slot): <c>document.all</c>, whose typeof is "undefined", that is
    /// falsy and loosely equal to null and undefined. The default implementation returns a Proxy of a function whose target
    /// is a platform object: it is not an [[IsHTMLDDA]] object, and <see cref="TryGetPlatformObject"/> does not return its
    /// .NET object.
    /// </summary>
    TValue CreateHtmlDdaPlatformObject(TValue prototype, object target, IJsHostObjectHandler<TValue> handler, JsHostFunction<TValue> call)
    {
        var platformObject = CreatePlatformObject(prototype, target, handler);
        var create = EvaluateBuiltIn(CurrentRealm, """
            (function (intrinsics, target, call) {
              const {
                apply, Proxy_, ReflectGet, ReflectSet, ReflectHas, ownKeys, ReflectGetOwnPropertyDescriptor, ReflectDefineProperty, ReflectDeleteProperty,
                ReflectGetPrototypeOf, ReflectSetPrototypeOf,
              } = intrinsics;
              return new Proxy_(() => {}, {
                __proto__: null,
                apply(t, thisArg, args) { return apply(call, undefined, args); },
                get(t, p, r) { return ReflectGet(target, p, target); },
                set(t, p, v, r) { return ReflectSet(target, p, v, target); },
                has(t, p) { return ReflectHas(target, p); },
                ownKeys(t) { return ownKeys(target); },
                getOwnPropertyDescriptor(t, p) { return ReflectGetOwnPropertyDescriptor(target, p); },
                defineProperty(t, p, d) { return ReflectDefineProperty(target, p, d); },
                deleteProperty(t, p) { return ReflectDeleteProperty(target, p); },
                getPrototypeOf(t) { return ReflectGetPrototypeOf(target); },
                setPrototypeOf(t, proto) { return ReflectSetPrototypeOf(target, proto); },
                preventExtensions(t) { return false; },
              });
            })
            """);
        return Call(create, Undefined, [GetRealmIntrinsics(), platformObject, CreateFunction("call", 0, call)]);
    }

    /// <summary>
    /// Returns the intrinsics of the current realm used by the default implementations: the object of Intrinsics.js for the
    /// realms of the platform, read when the realm was created (before the scripts of the page can replace the properties of
    /// the global object), else an object of the same shape with the current properties of the global object.
    /// </summary>
    private TValue GetRealmIntrinsics()
    {
        if (JsRealmIntrinsics.TryGet(CurrentRealm, out var intrinsics))
            return (TValue)intrinsics;

        return EvaluateBuiltIn(CurrentRealm, """
            ({
              __proto__: null, apply: Reflect.apply, defineProperty: Object.defineProperty, Proxy_: Proxy, ArrayBuffer_: ArrayBuffer, Uint8Array_: Uint8Array,
              ReflectGet: Reflect.get, ReflectSet: Reflect.set, ReflectHas: Reflect.has, ownKeys: Reflect.ownKeys,
              ReflectGetOwnPropertyDescriptor: Reflect.getOwnPropertyDescriptor, ReflectDefineProperty: Reflect.defineProperty,
              ReflectDeleteProperty: Reflect.deleteProperty, ReflectGetPrototypeOf: Reflect.getPrototypeOf, ReflectSetPrototypeOf: Reflect.setPrototypeOf,
            })
            """);
    }
}

/// <summary>
/// The intrinsics of the realms of the platform (the object of Intrinsics.js, see <see cref="WebIdlRealm{TAdapter, TValue}.GetIntrinsic"/>),
/// by engine realm: the default implementations of <see cref="IJsAdapter{TValue}"/> use them instead of the properties of
/// the global object, which the page can replace.
/// </summary>
internal static class JsRealmIntrinsics
{
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<object, object> Intrinsics = [];

    public static void Register(object realm, object intrinsics) => Intrinsics.AddOrUpdate(realm, intrinsics);

    public static bool TryGet(object realm, [NotNullWhen(true)] out object? intrinsics) => Intrinsics.TryGetValue(realm, out intrinsics);
}

/// <summary>A JavaScript function in a boxed union value (a member type that is a callback function).</summary>
internal sealed record JsFunctionValue<TValue>(TValue Function)
    where TValue : class;

/// <summary>A built-in function implemented in .NET: returns the result of a call with <paramref name="thisValue"/> and <paramref name="arguments"/>.</summary>
public delegate TValue JsHostFunction<TValue>(TValue thisValue, ReadOnlySpan<TValue> arguments);

/// <summary>A built-in constructor implemented in .NET (<see cref="IJsAdapter{TValue}.CreateConstructor"/>): <paramref name="newTarget"/> is undefined when it is called without <c>new</c>.</summary>
public delegate TValue JsHostConstructor<TValue>(ReadOnlySpan<TValue> arguments, TValue newTarget);

/// <summary>The internal slots of the built-in objects read by the bindings, such as the structured serialization (<see cref="IJsAdapter{TValue}.HasInternalSlot"/>).</summary>
public enum JsInternalSlot
{
    /// <summary>[[BooleanData]] (a Boolean object)</summary>
    BooleanData,

    /// <summary>[[NumberData]] (a Number object)</summary>
    NumberData,

    /// <summary>[[BigIntData]] (a BigInt object)</summary>
    BigIntData,

    /// <summary>[[StringData]] (a String object)</summary>
    StringData,

    /// <summary>[[SymbolData]] (a Symbol object)</summary>
    SymbolData,

    /// <summary>[[DateValue]] (a Date)</summary>
    DateValue,

    /// <summary>[[ArrayBufferData]] of an ArrayBuffer that is not shared</summary>
    ArrayBufferData,

    /// <summary>[[ArrayBufferData]] of a SharedArrayBuffer</summary>
    SharedArrayBufferData,

    /// <summary>[[DataView]] (a DataView)</summary>
    DataView,

    /// <summary>[[MapData]] (a Map)</summary>
    MapData,

    /// <summary>[[SetData]] (a Set)</summary>
    SetData,

    /// <summary>[[WeakMapData]] (a WeakMap)</summary>
    WeakMapData,

    /// <summary>[[WeakSetData]] (a WeakSet)</summary>
    WeakSetData,

    /// <summary>[[PromiseState]] (a Promise)</summary>
    PromiseState,

    /// <summary>[[ErrorData]] (an error)</summary>
    ErrorData,

    /// <summary>[[RegExpMatcher]] (a RegExp)</summary>
    RegExpMatcher,

    /// <summary>[[TypedArrayName]] (a typed array)</summary>
    TypedArrayName,
}

/// <summary>The well-known symbols used by the bindings.</summary>
public enum JsWellKnownSymbol
{
    /// <summary><c>Symbol.iterator</c></summary>
    Iterator,

    /// <summary><c>Symbol.asyncIterator</c></summary>
    AsyncIterator,

    /// <summary><c>Symbol.toStringTag</c></summary>
    ToStringTag,

    /// <summary><c>Symbol.unscopables</c></summary>
    Unscopables,
}

/// <summary>The information of an error value (https://html.spec.whatwg.org/multipage/webappapis.html#extract-error).</summary>
/// <param name="Message">The message.</param>
/// <param name="Filename">The URL of the script, or an empty string.</param>
/// <param name="LineNumber">The line (1-based), or 0.</param>
/// <param name="ColumnNumber">The column (1-based), or 0.</param>
public readonly record struct JsErrorInformation(string Message, string Filename, int LineNumber, int ColumnNumber);

/// <summary>A property descriptor (https://tc39.es/ecma262/#sec-property-descriptor-specification-type).</summary>
[System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1000:Do not declare static members on generic types", Justification = "Factory methods of the descriptor, as ImmutableArray<T>.Create")]
public readonly struct JsPropertyDescriptor<TValue>
    where TValue : class
{
    private readonly JsPropertyFlags _flags;

    private JsPropertyDescriptor(TValue? value, TValue? getter, TValue? setter, JsPropertyFlags flags)
    {
        Value = value;
        Getter = getter;
        Setter = setter;
        _flags = flags;
    }

    /// <summary>Creates a data property descriptor.</summary>
    public static JsPropertyDescriptor<TValue> Data(TValue value, bool writable, bool enumerable, bool configurable)
        => new(value, getter: null, setter: null, JsPropertyFlags.HasValue | JsPropertyFlags.HasWritable | JsPropertyFlags.HasEnumerable | JsPropertyFlags.HasConfigurable
            | (writable ? JsPropertyFlags.Writable : JsPropertyFlags.None) | (enumerable ? JsPropertyFlags.Enumerable : JsPropertyFlags.None) | (configurable ? JsPropertyFlags.Configurable : JsPropertyFlags.None));

    /// <summary>Creates an accessor property descriptor. <paramref name="getter"/> and <paramref name="setter"/> are functions or <c>undefined</c>.</summary>
    public static JsPropertyDescriptor<TValue> Accessor(TValue getter, TValue setter, bool enumerable, bool configurable)
        => new(value: null, getter, setter, JsPropertyFlags.HasGet | JsPropertyFlags.HasSet | JsPropertyFlags.HasEnumerable | JsPropertyFlags.HasConfigurable
            | (enumerable ? JsPropertyFlags.Enumerable : JsPropertyFlags.None) | (configurable ? JsPropertyFlags.Configurable : JsPropertyFlags.None));

    /// <summary>Creates a partial descriptor (e.g. the argument of <c>Object.defineProperty</c>).</summary>
    public static JsPropertyDescriptor<TValue> Create(TValue? value, TValue? getter, TValue? setter, JsPropertyFlags flags) => new(value, getter, setter, flags);

    /// <summary>Gets the [[Value]] field, or null when it is absent.</summary>
    public TValue? Value { get; }

    /// <summary>Gets the [[Get]] field, or null when it is absent.</summary>
    public TValue? Getter { get; }

    /// <summary>Gets the [[Set]] field, or null when it is absent.</summary>
    public TValue? Setter { get; }

    /// <summary>Gets the fields and the boolean attributes of the descriptor.</summary>
    public JsPropertyFlags Flags => _flags;

    /// <summary>Gets whether the descriptor is a data descriptor (https://tc39.es/ecma262/#sec-isdatadescriptor).</summary>
    public bool IsDataDescriptor => (_flags & (JsPropertyFlags.HasValue | JsPropertyFlags.HasWritable)) != JsPropertyFlags.None;

    /// <summary>Gets whether the descriptor is an accessor descriptor (https://tc39.es/ecma262/#sec-isaccessordescriptor).</summary>
    public bool IsAccessorDescriptor => (_flags & (JsPropertyFlags.HasGet | JsPropertyFlags.HasSet)) != JsPropertyFlags.None;

    /// <summary>Gets the [[Writable]] attribute.</summary>
    public bool Writable => (_flags & JsPropertyFlags.Writable) != JsPropertyFlags.None;

    /// <summary>Gets the [[Enumerable]] attribute.</summary>
    public bool Enumerable => (_flags & JsPropertyFlags.Enumerable) != JsPropertyFlags.None;

    /// <summary>Gets the [[Configurable]] attribute.</summary>
    public bool Configurable => (_flags & JsPropertyFlags.Configurable) != JsPropertyFlags.None;
}

/// <summary>The fields and attributes of a <see cref="JsPropertyDescriptor{TValue}"/>.</summary>
[Flags]
public enum JsPropertyFlags
{
    /// <summary>No field.</summary>
    None = 0,

    /// <summary>The [[Value]] field is present.</summary>
    HasValue = 1,

    /// <summary>The [[Get]] field is present.</summary>
    HasGet = 2,

    /// <summary>The [[Set]] field is present.</summary>
    HasSet = 4,

    /// <summary>The [[Writable]] field is present.</summary>
    HasWritable = 8,

    /// <summary>The [[Enumerable]] field is present.</summary>
    HasEnumerable = 16,

    /// <summary>The [[Configurable]] field is present.</summary>
    HasConfigurable = 32,

    /// <summary>[[Writable]] is true.</summary>
    Writable = 64,

    /// <summary>[[Enumerable]] is true.</summary>
    Enumerable = 128,

    /// <summary>[[Configurable]] is true.</summary>
    Configurable = 256,
}

/// <summary>
/// The internal methods of a host exotic object created by <see cref="IJsAdapter{TValue}.CreatePlatformObject"/> (the
/// legacy platform objects, https://webidl.spec.whatwg.org/#es-legacy-platform-objects). Each method returns true when it
/// handled the operation; otherwise the adapter performs the ordinary internal method.
/// </summary>
public interface IJsHostObjectHandler<TValue>
    where TValue : class
{
    /// <summary>
    /// Gets whether the internal methods are only exotic for the keys that are array indices (the object supports no named
    /// properties): the adapter may then perform the ordinary internal methods for the other keys without calling the handler.
    /// </summary>
    bool HasOrdinaryNonIndexProperties => false;

    /// <summary>[[GetOwnProperty]].</summary>
    bool TryGetOwnProperty(TValue obj, TValue key, out JsPropertyDescriptor<TValue> descriptor);

    /// <summary>
    /// [[GetOwnProperty]] of a key that is an array index, when the object has an indexed property at <paramref name="index"/>;
    /// otherwise false, and the adapter calls <see cref="TryGetOwnProperty"/> with the key (it avoids converting the index to a string).
    /// </summary>
    bool TryGetIndexedProperty(TValue obj, uint index, out JsPropertyDescriptor<TValue> descriptor)
    {
        descriptor = default;
        return false;
    }

    /// <summary>
    /// Whether the object has an indexed property at <paramref name="index"/> (without getting its value); false when it has
    /// not, and the adapter then calls <see cref="TryGetOwnProperty"/> with the key.
    /// </summary>
    bool HasIndexedProperty(TValue obj, uint index) => TryGetIndexedProperty(obj, index, out _);

    /// <summary>[[DefineOwnProperty]]. Sets <paramref name="result"/> to the result of the operation.</summary>
    bool TryDefineOwnProperty(TValue obj, TValue key, in JsPropertyDescriptor<TValue> descriptor, out bool result);

    /// <summary>[[Set]] when the receiver is the object. Sets <paramref name="result"/> to the result of the operation.</summary>
    bool TrySet(TValue obj, TValue key, TValue value, out bool result);

    /// <summary>
    /// [[Set]] when the receiver is another object (an object whose prototype chain contains the object). Sets
    /// <paramref name="result"/> to the result of the operation.
    /// </summary>
    bool TrySet(TValue obj, TValue key, TValue value, TValue receiver, out bool result);

    /// <summary>[[Delete]]. Sets <paramref name="result"/> to the result of the operation.</summary>
    bool TryDelete(TValue obj, TValue key, out bool result);

    /// <summary>[[OwnPropertyKeys]]: the keys that precede the ordinary keys, or null.</summary>
    IReadOnlyList<TValue>? GetOwnKeys(TValue obj);
}
