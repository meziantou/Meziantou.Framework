namespace Meziantou.Framework.JavaScriptEngine;

internal sealed partial class Intrinsics
{
    private JsObject? _json;

    /// <summary>%JSON%, created on first use.</summary>
    public JsObject Json => _json ??= JsonBuiltins.Initialize(this);
}
