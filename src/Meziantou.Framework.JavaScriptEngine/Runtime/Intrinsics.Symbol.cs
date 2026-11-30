namespace Meziantou.Framework.JavaScriptEngine;

/// <summary>The Symbol built-ins are created on first use (the global property, or the prototype of the primitive values).</summary>
internal sealed partial class Intrinsics
{
    private JsFunction? _symbol;
    private JsObject? _symbolPrototype;

    /// <summary>%Symbol%</summary>
    public JsFunction Symbol => EnsureSymbol()._symbol!;

    /// <summary>%Symbol.prototype%</summary>
    public JsObject SymbolPrototype => _symbolPrototype ?? EnsureSymbol()._symbolPrototype!;

    /// <summary>Creates the Symbol built-ins, if they are not created yet.</summary>
    private Intrinsics EnsureSymbol()
    {
        if (_symbolPrototype is null)
        {
            _symbolPrototype = new JsObject(ObjectPrototype);
            _symbol = SymbolBuiltins.Initialize(this);
        }

        return this;
    }
}
