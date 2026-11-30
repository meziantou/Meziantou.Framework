namespace Meziantou.Framework.JavaScriptEngine;

/// <summary>The Boolean built-ins are created on first use (the global property, or the prototype of the primitive values).</summary>
internal sealed partial class Intrinsics
{
    private JsFunction? _boolean;
    private JsObject? _booleanPrototype;

    /// <summary>%Boolean%</summary>
    public JsFunction Boolean => EnsureBoolean()._boolean!;

    /// <summary>%Boolean.prototype%</summary>
    public JsObject BooleanPrototype => _booleanPrototype ?? EnsureBoolean()._booleanPrototype!;

    /// <summary>Creates the Boolean built-ins, if they are not created yet.</summary>
    private Intrinsics EnsureBoolean()
    {
        if (_booleanPrototype is null)
        {
            _booleanPrototype = new JsPrimitiveObject(ObjectPrototype, ObjectClass.Boolean, JsValue.False);
            _boolean = BooleanBuiltins.Initialize(this);
        }

        return this;
    }
}
