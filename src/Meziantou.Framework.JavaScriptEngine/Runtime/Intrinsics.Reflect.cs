namespace Meziantou.Framework.JavaScriptEngine;

internal sealed partial class Intrinsics
{
    private JsObject? _reflect;

    /// <summary>%Reflect%, created on first use.</summary>
    public JsObject Reflect => _reflect ??= ReflectBuiltins.Initialize(this);
}
