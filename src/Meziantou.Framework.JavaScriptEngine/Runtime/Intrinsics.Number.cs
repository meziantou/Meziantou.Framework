using Meziantou.Framework.JavaScriptEngine.Intl;

namespace Meziantou.Framework.JavaScriptEngine;

/// <summary>The Number built-ins are created on first use (the global property, or the prototype of the primitive values).</summary>
internal sealed partial class Intrinsics
{
    private JsFunction? _number;
    private JsObject? _numberPrototype;
    private JsFunction? _parseInt;
    private JsFunction? _parseFloat;

    /// <summary>%Number%</summary>
    public JsFunction Number => EnsureNumber()._number!;

    /// <summary>%Number.prototype%</summary>
    public JsObject NumberPrototype => _numberPrototype ?? EnsureNumber()._numberPrototype!;

    /// <summary>%parseInt%, also Number.parseInt (the same function object)</summary>
    public JsFunction ParseInt => _parseInt ??= GlobalFunctionsBuiltins.CreateParseInt(Realm);

    /// <summary>%parseFloat%, also Number.parseFloat (the same function object)</summary>
    public JsFunction ParseFloat => _parseFloat ??= GlobalFunctionsBuiltins.CreateParseFloat(Realm);

    /// <summary>Creates the Number built-ins, if they are not created yet.</summary>
    private Intrinsics EnsureNumber()
    {
        if (_numberPrototype is null)
        {
            _numberPrototype = new JsPrimitiveObject(ObjectPrototype, ObjectClass.Number, 0);
            _number = NumberBuiltins.Initialize(this);
            LocaleSensitiveBuiltins.InitializeNumber(this);
        }

        return this;
    }
}
