using Meziantou.Framework.JavaScriptEngine.Intl;

namespace Meziantou.Framework.JavaScriptEngine;

/// <summary>The BigInt built-ins are created on first use (the global property, or the prototype of the primitive values).</summary>
internal sealed partial class Intrinsics
{
    private JsFunction? _bigInt;
    private JsObject? _bigIntPrototype;

    /// <summary>%BigInt%</summary>
    public JsFunction BigInt => EnsureBigInt()._bigInt!;

    /// <summary>%BigInt.prototype%</summary>
    public JsObject BigIntPrototype => _bigIntPrototype ?? EnsureBigInt()._bigIntPrototype!;

    /// <summary>Creates the BigInt built-ins, if they are not created yet.</summary>
    private Intrinsics EnsureBigInt()
    {
        if (_bigIntPrototype is null)
        {
            _bigIntPrototype = new JsObject(ObjectPrototype);
            _bigInt = BigIntBuiltins.Initialize(this);
            LocaleSensitiveBuiltins.InitializeBigInt(this);
        }

        return this;
    }
}
