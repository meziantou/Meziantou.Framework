using Meziantou.Framework.JavaScriptEngine.Intl;

namespace Meziantou.Framework.JavaScriptEngine;

/// <summary>The String built-ins are created on first use (the global property, or the prototype of the primitive values).</summary>
internal sealed partial class Intrinsics
{
    private JsFunction? _string;
    private JsObject? _stringPrototype;
    private JsObject? _stringIteratorPrototype;

    /// <summary>%String%</summary>
    public JsFunction StringConstructor => EnsureString()._string!;

    /// <summary>%String.prototype%</summary>
    public JsObject StringPrototype => _stringPrototype ?? EnsureString()._stringPrototype!;

    /// <summary>%StringIteratorPrototype%</summary>
    public JsObject StringIteratorPrototype => EnsureString()._stringIteratorPrototype!;

    /// <summary>Creates the String built-ins, if they are not created yet.</summary>
    private Intrinsics EnsureString()
    {
        if (_stringPrototype is null)
        {
            _stringPrototype = new JsStringObject(ObjectPrototype, JsString.Empty);
            _stringIteratorPrototype = new JsObject(IteratorPrototype);
            _string = StringBuiltins.Initialize(this);
            StringRegExpBuiltins.Initialize(this);
            CollatorBuiltins.InitializeLocaleCompare(this);
            LocaleSensitiveBuiltins.InitializeString(this);
        }

        return this;
    }
}
