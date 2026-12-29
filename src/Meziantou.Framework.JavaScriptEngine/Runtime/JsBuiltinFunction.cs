namespace Meziantou.Framework.JavaScriptEngine;

/// <summary>A built-in function object (https://tc39.es/ecma262/#sec-built-in-function-objects) implemented in .NET.</summary>
internal sealed class JsBuiltinFunction : JsFunction
{
    private readonly BuiltinFunctionCallback _callback;

    public JsBuiltinFunction(JsRealm realm, BuiltinFunctionCallback callback, bool isConstructor, JsObject? prototype)
        : base(realm, prototype)
    {
        _callback = callback;
        if (isConstructor)
        {
            Flags |= ObjectFlags.Constructor;
        }
    }

    /// <summary>Gets the .NET implementation of the function.</summary>
    internal BuiltinFunctionCallback Callback => _callback;

    /// <summary>Gets or initializes whether the function only calls a function it receives.</summary>
    internal CallForwarding Forwarding
    {
        get;
        init
        {
            field = value;
            if (value is not CallForwarding.None)
            {
                Flags |= ObjectFlags.ForwardsCalls;
            }
        }
    }

    /// <summary>Gets or sets a value associated with the function (e.g. the [[Promise]] of a resolving function).</summary>
    public object? State { get; set; }

    /// <summary>Gets or sets a second value associated with the function.</summary>
    public object? State2 { get; set; }

    /// <summary>Gets or sets the step of the function when it is the next method of a built-in iterator (no result object).</summary>
    public NativeIteratorStep? IteratorStep { get; set; }

    /// <summary>Calls <see cref="IteratorStep"/> as a call of the function (in its realm).</summary>
    internal bool CallIteratorStep(JsValue thisValue, out JsValue value)
    {
        var engine = Realm.Engine;
        var previousRealm = engine.EnterNativeCall(Realm);
        try
        {
            var hasValue = IteratorStep!(this, thisValue, out value);
            engine.CheckNativeCallAllocations();
            return hasValue;
        }
        finally
        {
            engine.ExitNativeCall(previousRealm);
        }
    }

    /// <summary>Gets or sets whether the current realm while the function runs is the realm of its caller (see <see cref="JsRealm.CreateFunction(string, int, JsNativeFunction, bool)"/>).</summary>
    public bool RunsInCallerRealm { get; set; }

    /// <summary>Gets whether the function runs this callback (the same instance).</summary>
    internal bool HasCallback(BuiltinFunctionCallback callback) => ReferenceEquals(_callback, callback);

    internal override JsValue Call(JsValue thisValue, ReadOnlySpan<JsValue> arguments)
    {
        var result = Invoke(thisValue, arguments, newTarget: null);
        ThrowCompletion.ThrowIfError(result);
        return result;
    }

    internal override JsValue Construct(ReadOnlySpan<JsValue> arguments, JsObject newTarget)
    {
        var result = Invoke(JsValue.Undefined, arguments, newTarget);
        ThrowCompletion.ThrowIfError(result);
        return result;
    }

    internal override JsValue CallCompletion(JsValue thisValue, ReadOnlySpan<JsValue> arguments) => Invoke(thisValue, arguments, newTarget: null);

    internal override JsValue ConstructCompletion(ReadOnlySpan<JsValue> arguments, JsObject newTarget) => Invoke(JsValue.Undefined, arguments, newTarget);

    private JsValue Invoke(JsValue thisValue, ReadOnlySpan<JsValue> arguments, JsObject? newTarget)
    {
        var engine = Realm.Engine;
        var previousRealm = engine.EnterNativeCall(Realm);
        if (RunsInCallerRealm && previousRealm is not null)
        {
            engine.CurrentRealm = previousRealm;
        }

        try
        {
            var result = _callback(this, thisValue, arguments, newTarget);
            engine.CheckNativeCallAllocations();
            return result;
        }
        finally
        {
            engine.ExitNativeCall(previousRealm);
        }
    }
}
