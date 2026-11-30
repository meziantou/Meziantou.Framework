namespace Meziantou.Framework.JavaScriptEngine;

internal sealed partial class Intrinsics
{
    private JsObject? _math;

    /// <summary>%Math%, created on first use.</summary>
    public JsObject MathObject => _math ??= MathBuiltins.Initialize(this);
}
