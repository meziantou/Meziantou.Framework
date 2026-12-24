using Meziantou.Framework.WebPlatform.Dom;

namespace Meziantou.Framework.WebPlatform.Scripting;

// The Observable API (https://wicg.github.io/observable/), implemented in JavaScript (Observable.js): its algorithms are
// made of callbacks, promises, iterators and abort signals. The script is evaluated in a realm when Observable, Subscriber
// or EventTarget.prototype.when() is first used.
public sealed partial class WebIdlRealm<TAdapter, TValue>
{
    /// <summary>The interfaces defined by Observable.js, exposed on the global object ([Exposed=*]).</summary>
    internal static readonly string[] ObservableInterfaceNames = ["Observable", "Subscriber"];

    private static string? s_observableScript;
    private TValue? _observables;

    private void DefineObservableGlobals()
    {
        foreach (var name in ObservableInterfaceNames)
        {
            if (!IsInterfaceEnabled(name))
                continue;

            Adapter.DefineLazyDataProperty(Global, Key(name), () => Adapter.Get(GetObservables(), Key(name)), writable: true, enumerable: false, configurable: true);
        }
    }

    /// <summary>Defines EventTarget.prototype.when() (https://wicg.github.io/observable/#dom-eventtarget-when).</summary>
    private void DefineEventTargetObservableMembers(TValue prototype)
    {
        // The operation is defined after the members of EventTarget, where DefineOperation does not check the features
        if (!IsMemberEnabled("EventTarget", "when"))
            return;

        DefineOperation(prototype, "when", 1, static (realm, thisValue, arguments) =>
        {
            var target = realm.This<EventTarget>(thisValue, Generated.Binding_EventTarget<TAdapter, TValue>.Binding);

            // The Observable is created in the relevant realm of this, determined before the arguments are converted: their
            // conversion may navigate the window, whose WindowProxy then refers to another Window. The conversion errors are
            // thrown in the current realm.
            var relevantRealm = realm.GetOwnerRealm(target, thisValue);
            var adapter = realm.Adapter;
            var convert = adapter.Get(realm.GetObservables(), realm.Key("whenArguments"));
            var converted = adapter.Call(convert, adapter.Undefined, [realm.CreateArray(arguments.ToArray())]);
            var create = adapter.Get(relevantRealm.GetObservables(), relevantRealm.Key("createWhenObservable"));
            return adapter.Call(create, adapter.Undefined, [relevantRealm.Wrap(target), converted]);
        });
    }

    /// <summary>Returns the object returned by Observable.js in this realm: the interface objects and the steps of when() (the conversion of its arguments and the creation of its Observable).</summary>
    private TValue GetObservables()
    {
        if (_observables is { } observables)
            return observables;

        return Adapter.RunInRealm(EngineRealm, () =>
        {
            if (_observables is { } existing)
                return existing;

            var script = s_observableScript ??= LoadEmbeddedScript("Meziantou.Framework.WebPlatform.Scripting.WebIdl.Observable.js");
            var adapter = Adapter;
            var interfaces = CreateInternalObject();
            foreach (var name in (ReadOnlySpan<string>)["AbortController", "EventTarget"])
            {
                SetMember(interfaces, name, GetInterfaceObject(name));
            }

            var hooks = CreateInternalObject();
            SetMember(hooks, "interfaces", interfaces);
            SetMember(hooks, "intrinsics", BuiltInIntrinsics);
            SetMember(hooks, "internals", Agent.ObservableInternals ??= CreateInternalSlotMap());
            SetMember(hooks, "members", GetBuiltInScriptMembers("AbortController.signal", "AbortController.abort", "AbortSignal.aborted", "AbortSignal.reason", "EventTarget.addEventListener"));

            SetMember(hooks, "createDependentSignal", adapter.CreateFunction("createDependentSignal", 1, (_, args) => CreateDependentSignal(args)));

            // https://dom.spec.whatwg.org/#abortsignal-add: returns a function that removes the algorithm
            // (https://dom.spec.whatwg.org/#abortsignal-remove). The exceptions of the algorithm are reported.
            // (as in Chromium, the algorithm runs with the incumbent settings object of the code that added it, e.g. the
            // subscribe() call whose abort closes the iterator of Observable.from(), which the Observable specification does
            // not define; the scripts of the implementation are not script-having)
            SetMember(hooks, "addAbortAlgorithm", adapter.CreateFunction("addAbortAlgorithm", 2, (_, args) =>
            {
                var signal = (AbortSignal)Unwrap(args[0])!;
                var callback = args[1];
                var callbackContext = GetIncumbentGlobal();
                void Algorithm()
                {
                    // The algorithm can run script (e.g. the return() method of an iterator): a microtask checkpoint is performed
                    // after it when no other script is running (https://html.spec.whatwg.org/multipage/webappapis.html#clean-up-after-running-script)
                    Agent.Host.OnCallbackInvoking();
                    try
                    {
                        using var scope = PrepareToRunCallback(callbackContext);
                        adapter.Call(callback, adapter.Undefined, []);
                    }
                    catch (Exception ex) when (adapter.TryGetThrownValue(ex, out TValue? _))
                    {
                        // The algorithm has no caller to propagate the exception to
                        Agent.ReportCallbackException(callback, this, ex);
                    }
                    finally
                    {
                        Agent.Host.OnCallbackInvoked(GlobalScope);
                    }
                }

                var algorithm = signal.AddAbortAlgorithm(Algorithm);
                return adapter.CreateFunction("removeAbortAlgorithm", 0, (_, _) =>
                {
                    algorithm?.Remove();
                    return adapter.Undefined;
                });
            }));

            // https://html.spec.whatwg.org/multipage/webappapis.html#report-an-exception, with the global object of this realm:
            // an error object that was not thrown is located where it was created (as reportError() does), and another value
            // at the location given by Observable.js (the innermost frame of a script, e.g. the call of subscriber.error())
            SetMember(hooks, "reportException", adapter.CreateFunction("reportException", 2, (_, args) =>
            {
                var value = args.Length > 0 ? args[0] : adapter.Undefined;
                EventDispatcher.ReportedExceptionCount++;
                if (GlobalScope is WorkerGlobalScope { Agent.IsTerminated: true })
                    return adapter.Undefined;

                var reportedValue = adapter.IsUndefined(value) ? value : ToAny(value);
                var engine = GlobalScope.ScriptEngine;
                var error = engine?.ExtractErrorInformation(reportedValue) ?? new ScriptError(reportedValue?.ToString() ?? "undefined", reportedValue);
                if (error is { Filename.Length: 0, Error: not null } && args.Length > 1 && Adapter.IsObject(args[1]))
                {
                    var location = args[1];
                    error = new ScriptError(error.Message, error.Error)
                    {
                        Filename = adapter.ToString(adapter.Get(location, Key("0"))),
                        LineNumber = (int)adapter.ToNumber(adapter.Get(location, Key("1"))),
                        ColumnNumber = (int)adapter.ToNumber(adapter.Get(location, Key("2"))),
                    };
                }

                GlobalScope.ReportException(error);
                return adapter.Undefined;
            }));

            // The steps of the specification do nothing when the global object of the realm is a window whose document is
            // not fully active
            // https://tc39.es/ecma262/#sec-ispromise; null when the adapter cannot tell whether a value has an internal slot
            SetMember(hooks, "isPromise", Adapter.HasInternalSlot(Adapter.Undefined, JsInternalSlot.PromiseState) is null
                ? Adapter.Null
                : adapter.CreateFunction("isPromise", 1, (_, args) => adapter.FromBoolean(adapter.HasInternalSlot(args[0], JsInternalSlot.PromiseState) == true)));

            SetMember(hooks, "isFullyActive", adapter.CreateFunction("isFullyActive", 0, (_, _) => adapter.FromBoolean(Window is not { } window || window.Document.IsFullyActive)));

            var result = Adapter.Call(EvaluateBuiltIn(script), Adapter.Undefined, [hooks]);
            _observables = result;
            return result;
        });
    }
}
