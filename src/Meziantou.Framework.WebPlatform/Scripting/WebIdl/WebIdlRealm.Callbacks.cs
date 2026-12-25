using Meziantou.Framework.WebPlatform.Dom;

namespace Meziantou.Framework.WebPlatform.Scripting;

/// <summary>How a callback function is invoked (https://webidl.spec.whatwg.org/#invoke-a-callback-function).</summary>
[Flags]
internal enum CallbackBehavior
{
    None = 0,

    /// <summary>The exceptions are reported to the global object of the callback ("report" exception behavior), and the callback returns undefined.</summary>
    ReportExceptions = 1,

    /// <summary>A callback whose realm is not fully active is not invoked and returns undefined (the event listeners); otherwise it throws.</summary>
    IgnoreInactive = 2,

    /// <summary>The callback is invoked even when its realm is not fully active (e.g. the custom element reactions).</summary>
    RunWhenInactive = 4,

    /// <summary>A callback whose realm is not fully active is not invoked and throws an AbortError (the update callbacks of the view transitions, as in Blink).</summary>
    AbortWhenInactive = 8,
}

// The callback functions and the callback interfaces (https://webidl.spec.whatwg.org/#es-callback-function)
public sealed partial class WebIdlRealm<TAdapter, TValue>
{
    /// <summary>Returns the .NET delegate of a JavaScript function (the same delegate for the same function and delegate type).</summary>
    internal TDelegate GetDelegate<TDelegate>(TValue function, Func<WebIdlRealm<TAdapter, TValue>, TValue, TDelegate> factory)
        where TDelegate : Delegate
    {
        var cache = Agent.Delegates.GetValue(function, _ => []);
        if (cache.TryGetValue(typeof(TDelegate), out var existing))
            return (TDelegate)existing;

        var result = factory(this, function);
        cache[typeof(TDelegate)] = result;
        Agent.DelegateFunctions.AddOrUpdate(result, function);
        return result;
    }

    /// <summary>Returns the JavaScript function of a delegate created by <see cref="GetDelegate"/>, or null.</summary>
    internal TValue GetDelegateFunction(Delegate? @delegate) => @delegate is not null && Agent.DelegateFunctions.TryGetValue(@delegate, out var function) ? function : Adapter.Null;

    /// <summary>
    /// Invokes a JavaScript function passed as an IDL callback function (https://webidl.spec.whatwg.org/#invoke-a-callback-function).
    /// Returns undefined when the function is not callable ([LegacyTreatNonObjectAsNull]). <paramref name="callbackName"/> is the
    /// identifier of the IDL callback function (e.g. <c>FrameRequestCallback</c>), the invoker of the script in the long
    /// animation frames, or null when the invocation is not reported.
    /// </summary>
    internal TValue InvokeCallback(TValue function, TValue thisValue, ReadOnlySpan<TValue> arguments, CallbackBehavior behavior, string? callbackName = null, GlobalScope? callbackContext = null)
    {
        if (!Adapter.IsCallable(function))
            return Adapter.Undefined;

        // The callbacks whose global object is a window of a document that is not fully active are not invoked
        if ((behavior & CallbackBehavior.RunWhenInactive) == CallbackBehavior.None && Agent.IsCallbackRealmInactive(function))
        {
            if ((behavior & CallbackBehavior.IgnoreInactive) != CallbackBehavior.None)
                return Adapter.Undefined;

            // The host disabled the scripts of the page: the timers, the animation frames, the observers... do not run their callback
            if ((behavior & CallbackBehavior.ReportExceptions) != CallbackBehavior.None && Agent.GetAssociatedRealm(function) is { GlobalScope.AreCallbacksDisabled: true })
                return Adapter.Undefined;

            if ((behavior & CallbackBehavior.AbortWhenInactive) != CallbackBehavior.None)
                throw ToJsException(new DomException("The document of the callback is not fully active", "AbortError"));

            throw ToJsException(new DomException("The document of the callback is not fully active", "InvalidStateError"));
        }

        var callbackRealm = Agent.GetAssociatedRealm(function) ?? this;

        using var authorCode = Html.AuthorCodeScope.Enter();
        var callbackEventLoop = callbackRealm.GlobalScope.EventLoop;
        callbackEventLoop.RecordScriptEvaluation(callbackRealm.GlobalScope);

        // https://w3c.github.io/long-animation-frames/#record-timing-info-for-user-callback
        if (callbackName is not null && !callbackEventLoop.HasPendingScriptEntryPoint)
        {
            callbackEventLoop.RecordUserCallbackScript(callbackRealm.GlobalScope, callbackName, function);
        }

        Agent.Host.OnCallbackInvoking();

        // https://webidl.spec.whatwg.org/#prepare-to-run-a-callback: the realm of the callback is the entry realm, and the
        // callback context is the incumbent settings object
        var previousEntryDocument = Document.EntryGlobalDocument;
        Document.EntryGlobalDocument = callbackRealm.GlobalScope.EnvironmentDocument;
        using var incumbentScope = PrepareToRunCallback(callbackContext);
        try
        {
            return Adapter.Call(function, thisValue, arguments);
        }
        catch (Exception ex) when ((behavior & CallbackBehavior.ReportExceptions) != CallbackBehavior.None && Adapter.TryGetThrownValue(ex, out TValue? _))
        {
            // The exceptions of the callbacks are reported to the global of the callback
            Agent.ReportCallbackException(function, this, ex);
            return Adapter.Undefined;
        }
        finally
        {
            Document.EntryGlobalDocument = previousEntryDocument;
            Agent.Host.OnCallbackInvoked(callbackRealm.GlobalScope);
        }
    }

    /// <summary>
    /// The incumbent global object (https://html.spec.whatwg.org/multipage/webappapis.html#incumbent): the callback context
    /// of the callbacks converted now (https://webidl.spec.whatwg.org/#dfn-callback-context), or null when the host does not
    /// track it or no script is running.
    /// </summary>
    internal GlobalScope? GetIncumbentGlobal() => Agent.Host is IWebIdlIncumbentHost host ? host.GetIncumbentGlobal() : null;

    /// <summary>
    /// https://html.spec.whatwg.org/multipage/webappapis.html#prepare-to-run-a-callback: pushes the callback context onto the
    /// backup incumbent settings object stack, until the result is disposed (clean up after running a callback).
    /// </summary>
    private IDisposable? PrepareToRunCallback(GlobalScope? callbackContext) => callbackContext is not null && Agent.Host is IWebIdlIncumbentHost host ? host.EnterBackupIncumbent(callbackContext) : null;

    /// <summary>https://webidl.spec.whatwg.org/#call-a-user-objects-operation</summary>
    internal TValue CallUserObjectOperation(TValue obj, string operationName, ReadOnlySpan<TValue> arguments, TValue thisValue, GlobalScope? callbackContext = null)
    {
        // https://webidl.spec.whatwg.org/#call-a-user-objects-operation: the steps run in the associated realm of the callback
        // object ("prepare to run script"), which is the entry realm: the TypeErrors are created in this realm
        var callbackRealm = Agent.GetAssociatedRealm(obj) ?? this;
        var function = obj;
        callbackRealm.GlobalScope.EventLoop.RecordScriptEvaluation(callbackRealm.GlobalScope);
        Agent.Host.OnCallbackInvoking();
        var previousEntryDocument = Document.EntryGlobalDocument;
        Document.EntryGlobalDocument = callbackRealm.GlobalScope.EnvironmentDocument;
        using var incumbentScope = PrepareToRunCallback(callbackContext);
        try
        {
            // Fast path: a function (e.g. an event listener) called from its realm
            if (Adapter.IsCallable(obj) && Adapter.IsCurrentRealm(callbackRealm.EngineRealm))
                return Adapter.Call(obj, thisValue, arguments);

            var argumentArray = arguments.ToArray();
            return Adapter.RunInRealm(callbackRealm.EngineRealm, () =>
            {
                if (!Adapter.IsCallable(obj))
                {
                    function = Adapter.Get(obj, Key(operationName));
                    if (!Adapter.IsCallable(function))
                        throw callbackRealm.CreateTypeError($"'{operationName}' is not a function");

                    thisValue = obj;
                }

                return Adapter.Call(function, thisValue, argumentArray);
            });
        }
        finally
        {
            Document.EntryGlobalDocument = previousEntryDocument;
            Agent.Host.OnCallbackInvoked((ReferenceEquals(function, obj) || !Adapter.IsCallable(function) ? callbackRealm : Agent.GetAssociatedRealm(function) ?? this).GlobalScope);
        }
    }

    // ----------------------------------------------------------------------------------------------------------------
    // Event handlers (https://html.spec.whatwg.org/multipage/webappapis.html#event-handler-idl-attributes)
    // ----------------------------------------------------------------------------------------------------------------

    /// <summary>The getter of an event handler IDL attribute.</summary>
    internal TValue GetEventHandler(EventTarget target, string type) => target.GetEventHandlerCallback(type) switch
    {
        JsEventHandlerCallback<TAdapter, TValue> callback => callback.Function,
        null => Adapter.Null,
        var callback => ToJs(EventHandlerCallback.ToDelegate(callback)),
    };

    /// <summary>The setter of an event handler IDL attribute ([LegacyTreatNonObjectAsNull]).</summary>
    internal void SetEventHandler(EventTarget target, string type, TValue value, bool isOnBeforeUnloadEventHandler)
    {
        var callback = Adapter.IsObject(value) ? new JsEventHandlerCallback<TAdapter, TValue>(this, value, isOnBeforeUnloadEventHandler, GetIncumbentGlobal()) : null;
        target.SetEventHandlerCallback(type, callback);
    }

    /// <summary>Creates the value of an event handler whose function is <paramref name="function"/> (e.g. a compiled event handler content attribute).</summary>
    public EventHandlerCallback CreateEventHandlerCallback(TValue function, bool isOnBeforeUnloadEventHandler)
    {
        ArgumentNullException.ThrowIfNull(function);
        return new JsEventHandlerCallback<TAdapter, TValue>(this, function, isOnBeforeUnloadEventHandler);
    }

    // ----------------------------------------------------------------------------------------------------------------
    // Observable arrays (https://webidl.spec.whatwg.org/#es-observable-array)
    // ----------------------------------------------------------------------------------------------------------------

    /// <summary>
    /// Returns the observable array exotic object of an attribute: a proxy of an array whose modifications replace the
    /// items of the .NET list (which validates them).
    /// </summary>
    internal TValue GetObservableArray(object target, string attributeName, Func<WebIdlRealm<TAdapter, TValue>, TValue> getItems, Action<WebIdlRealm<TAdapter, TValue>, TValue> setItems)
    {
        var arrays = Agent.ObservableArrays.GetOrCreateValue(target);
        if (arrays.TryGetValue(attributeName, out var existing))
            return existing;

        var getItemsFunction = Adapter.CreateFunction("getItems", 0, (_, _) =>
        {
            using var scope = InRelevantRealm(target, GetWrapper(target));
            return getItems(this);
        });
        var setItemsFunction = Adapter.CreateFunction("setItems", 1, (_, arguments) =>
        {
            try
            {
                setItems(this, arguments[0]);
            }
            catch (Exception ex) when (!Adapter.TryGetThrownValue(ex, out TValue? _))
            {
                throw ToJsException(ex);
            }

            return Adapter.Undefined;
        });

        var create = EvaluateBuiltIn("""
            (function (intrinsics, getItems, setItems) {
              // The intrinsics of the realm (Intrinsics.js): the array is created on first access, after the page may have
              // patched the global object (e.g. Array.prototype.slice or a setter of Array.prototype for an index). The items
              // are defined as data properties, without the iterators.
              const {
                defineProperty, String_, Number_, RangeError_, Proxy_, ReflectGet, ReflectSet, ReflectHas, ownKeys, ReflectGetOwnPropertyDescriptor,
                ReflectDefineProperty, ReflectDeleteProperty, apply, hasOwn, SymbolIterator,
              } = intrinsics;
              const setIndex = (array, index, value) => defineProperty(array, index, { __proto__: null, value, writable: true, enumerable: true, configurable: true });
              const copyOf = (array, length) => { const copy = []; for (let i = 0; i < length; i++) setIndex(copy, i, array[i]); return copy; };
              const iterableOf = (array) => ({
                __proto__: null,
                [SymbolIterator]() {
                  let i = 0;
                  return { __proto__: null, next: () => i < array.length ? { __proto__: null, done: false, value: array[i++] } : { __proto__: null, done: true, value: undefined } };
                },
              });
              const backing = [];
              const refresh = () => { const items = getItems(); backing.length = 0; for (let i = 0; i < items.length; i++) setIndex(backing, i, items[i]); };
              const isIndex = p => typeof p === 'string' && String_(p >>> 0) === p && (p >>> 0) !== 4294967295;
              refresh();
              // The handler has no prototype: the traps that are not defined must not be looked up in Object.prototype
              return new Proxy_(backing, {
                __proto__: null,
                get(t, p, r) { refresh(); return ReflectGet(t, p, r); },
                has(t, p) { refresh(); return ReflectHas(t, p); },
                ownKeys(t) { refresh(); return ownKeys(t); },
                getOwnPropertyDescriptor(t, p) { refresh(); return ReflectGetOwnPropertyDescriptor(t, p); },
                defineProperty(t, p, d) {
                  if (p !== 'length' && !isIndex(p)) return ReflectDefineProperty(t, p, d);
                  // The value is not read from the prototype of the descriptor, which is an ordinary object
                  if (!apply(hasOwn, d, ['value'])) return !apply(hasOwn, d, ['get']) && !apply(hasOwn, d, ['set']);
                  refresh();
                  const copy = copyOf(t, t.length);
                  if (p === 'length') copy.length = d.value; else { if ((p >>> 0) > copy.length) return false; setIndex(copy, p >>> 0, d.value); }
                  setItems(iterableOf(copy));
                  refresh();
                  return true;
                },
                set(t, p, v, r) {
                  if (p !== 'length' && !isIndex(p)) return ReflectSet(t, p, v, r);
                  refresh();
                  const copy = copyOf(t, t.length);
                  if (p === 'length') {
                    const length = Number_(v);
                    if (length !== (length >>> 0)) throw new RangeError_('Invalid array length');
                    if (length > copy.length) return false;
                    copy.length = length;
                  } else {
                    if ((p >>> 0) > copy.length) return false;
                    setIndex(copy, p >>> 0, v);
                  }
                  setItems(iterableOf(copy));
                  refresh();
                  return true;
                },
                deleteProperty(t, p) {
                  if (!isIndex(p)) return ReflectDeleteProperty(t, p);
                  refresh();
                  if ((p >>> 0) !== t.length - 1) return false;
                  const copy = copyOf(t, t.length - 1);
                  setItems(iterableOf(copy));
                  refresh();
                  return true;
                },
              });
            })
            """);
        var proxy = Adapter.Call(create, Adapter.Undefined, [BuiltInIntrinsics, getItemsFunction, setItemsFunction]);
        arrays[attributeName] = proxy;
        return proxy;
    }
}

/// <summary>
/// A JavaScript object passed where the IDL expects a callback interface (EventListener, NodeFilter, XPathNSResolver), and
/// its callback context (https://webidl.spec.whatwg.org/#dfn-callback-context): the incumbent global object when the value
/// was converted, which is the incumbent when the callback is called. Two values are equal when their objects are the same
/// (e.g. <c>removeEventListener()</c> removes the listener added with the same object).
/// </summary>
internal sealed class JsCallbackInterface<TAdapter, TValue>(WebIdlRealm<TAdapter, TValue> realm, TValue obj, GlobalScope? callbackContext) : IEventListener, INodeFilter, IXPathNSResolver, IScriptCallback
    where TAdapter : struct, IJsAdapter<TValue>
    where TValue : class
{
    public TValue Object { get; } = obj;

    public override bool Equals([System.Diagnostics.CodeAnalysis.NotNullWhen(true)] object? obj) => obj is JsCallbackInterface<TAdapter, TValue> other && ReferenceEquals(Object, other.Object);

    public override int GetHashCode() => System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(Object);

    public GlobalScope CallbackGlobal => (realm.Agent.GetAssociatedRealm(Object) ?? realm).GlobalScope;

    public void HandleEvent(Event @event)
    {
        // The listeners whose callback's global object is a window of a document that is not fully active are not invoked
        if (realm.Agent.IsCallbackRealmInactive(Object))
            return;

        // https://dom.spec.whatwg.org/#concept-event-listener-inner-invoke: the exception is reported to the listener's global
        using var authorCode = Html.AuthorCodeScope.Enter();
        try
        {
            realm.CallUserObjectOperation(Object, "handleEvent", [realm.ToJs(@event)], thisValue: realm.ToJs(@event.CurrentTarget), callbackContext);
        }
        catch (Exception ex) when (realm.Adapter.TryGetThrownValue(ex, out TValue? _))
        {
            realm.Agent.ReportCallbackException(Object, realm, ex);
        }
    }

    public string? LookupNamespaceUri(string? prefix)
    {
        ThrowIfInactive();
        using var authorCode = Html.AuthorCodeScope.Enter();
        TValue result;
        try
        {
            result = realm.CallUserObjectOperation(Object, "lookupNamespaceURI", [prefix is null ? realm.Adapter.Null : realm.Adapter.FromString(prefix)], thisValue: realm.Adapter.Undefined, callbackContext);
        }
        catch (Exception ex) when (realm.Adapter.TryGetThrownValue(ex, out TValue? _))
        {
            // The exception is reported to the global of the resolver, and the prefix is not resolved
            realm.Agent.ReportCallbackException(Object, realm, ex);
            return null;
        }

        return realm.IsNullOrUndefined(result) ? null : realm.ToDomString(result);
    }

    public ushort AcceptNode(Node node)
    {
        ThrowIfInactive();
        using var authorCode = Html.AuthorCodeScope.Enter();
        var result = realm.CallUserObjectOperation(Object, "acceptNode", [realm.ToJs(node)], thisValue: realm.Adapter.Undefined, callbackContext);
        return realm.ToUnsignedShort(result);
    }

    /// <summary>A callback whose global object is a window of a document that is not fully active cannot run.</summary>
    private void ThrowIfInactive()
    {
        if (realm.Agent.IsCallbackRealmInactive(Object))
            throw realm.ToJsException(new DomException("The document of the callback is not fully active", "InvalidStateError"));
    }
}

/// <summary>
/// An event handler whose value is a JavaScript function (https://html.spec.whatwg.org/multipage/webappapis.html#event-handlers),
/// and its callback context (the incumbent global object when the event handler IDL attribute was set, null for the
/// functions compiled from the event handler content attributes, whose code is the active script).
/// </summary>
internal sealed class JsEventHandlerCallback<TAdapter, TValue>(WebIdlRealm<TAdapter, TValue> realm, TValue function, bool isOnBeforeUnloadEventHandler, GlobalScope? callbackContext = null) : EventHandlerCallback, IScriptCallback
    where TAdapter : struct, IJsAdapter<TValue>
    where TValue : class
{
    public TValue Function { get; } = function;

    public GlobalScope CallbackGlobal => (realm.Agent.GetAssociatedRealm(Function) ?? realm).GlobalScope;

    protected internal override object? Invoke(EventTarget thisValue, object?[] arguments)
    {
        var adapter = realm.Adapter;

        // [LegacyTreatNonObjectAsNull]: a non-callable object is ignored
        if (!adapter.IsCallable(Function))
            return null;

        // The event handlers whose callback's global object is a window of a document that is not fully active are not invoked
        if (realm.Agent.IsCallbackRealmInactive(Function))
            return null;

        var jsArguments = new TValue[arguments.Length];
        for (var i = 0; i < arguments.Length; i++)
        {
            jsArguments[i] = realm.ToJs(arguments[i]);
        }

        var result = realm.InvokeCallback(Function, realm.ToJs(thisValue), jsArguments, CallbackBehavior.ReportExceptions, callbackContext: callbackContext);
        if (realm.IsNullOrUndefined(result))
            return null;

        if (isOnBeforeUnloadEventHandler)
            return realm.ToDomString(result);

        if (adapter.IsBoolean(result))
            return adapter.AsBoolean(result);

        return result;
    }
}
