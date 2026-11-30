namespace Meziantou.Framework.JavaScriptEngine;

internal sealed partial class Intrinsics
{
    private JsFunction? _function;
    private JsFunction? _throwTypeError;

    /// <summary>%Function%</summary>
    public JsFunction Function => EnsureFunction()._function!;

    /// <summary>%ThrowTypeError%</summary>
    public JsFunction ThrowTypeError => _throwTypeError ??= CreateThrowTypeError();

    /// <summary>Creates %Function% and the properties of %Function.prototype%, if they are not created yet.</summary>
    private Intrinsics EnsureFunction()
    {
        if (FunctionPrototype.BeginLazyProperties())
        {
            _function = FunctionBuiltins.Initialize(this);
        }

        return this;
    }
}
