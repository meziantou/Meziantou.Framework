namespace Meziantou.Framework.JavaScriptEngine;

internal sealed partial class Intrinsics
{
    private JsFunction? _proxy;

    /// <summary>%Proxy%, created on first use.</summary>
    public JsFunction Proxy => _proxy ??= ProxyBuiltins.Initialize(this);
}
