namespace Meziantou.Framework.JavaScriptEngine;

internal sealed partial class Intrinsics
{
    private JsFunction? _object;

    /// <summary>%Object%</summary>
    public JsFunction Object => EnsureObject()._object!;

    /// <summary>Creates %Object% and the properties of %Object.prototype%, if they are not created yet.</summary>
    private Intrinsics EnsureObject()
    {
        if (ObjectPrototype.BeginLazyProperties())
        {
            _object = ObjectBuiltins.Initialize(this);
        }

        return this;
    }
}
