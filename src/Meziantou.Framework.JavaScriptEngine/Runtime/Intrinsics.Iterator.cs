namespace Meziantou.Framework.JavaScriptEngine;

/// <summary>%Iterator% and %Iterator.prototype% are created on first use; so are the prototypes of the iterator helpers.</summary>
internal sealed partial class Intrinsics
{
    private JsFunction? _iteratorConstructor;
    private JsObject? _iteratorPrototype;
    private JsObject? _iteratorHelperPrototype;
    private JsObject? _wrapForValidIteratorPrototype;

    /// <summary>%Iterator%</summary>
    public JsFunction IteratorConstructor => EnsureIterator()._iteratorConstructor!;

    /// <summary>%Iterator.prototype%</summary>
    public JsObject IteratorPrototype => EnsureIterator()._iteratorPrototype!;

    /// <summary>%IteratorHelperPrototype%</summary>
    public JsObject IteratorHelperPrototype => EnsureIteratorHelpers()._iteratorHelperPrototype!;

    /// <summary>%WrapForValidIteratorPrototype%</summary>
    public JsObject WrapForValidIteratorPrototype => EnsureIteratorHelpers()._wrapForValidIteratorPrototype!;

    /// <summary>Creates %Iterator% and %Iterator.prototype%, if they are not created yet.</summary>
    private Intrinsics EnsureIterator()
    {
        if (_iteratorPrototype is null)
        {
            _iteratorPrototype = new JsObject(ObjectPrototype);
            _iteratorConstructor = IteratorBuiltins.Initialize(this);
        }

        return this;
    }

    /// <summary>Creates %IteratorHelperPrototype% and %WrapForValidIteratorPrototype%, if they are not created yet.</summary>
    private Intrinsics EnsureIteratorHelpers()
    {
        if (_iteratorHelperPrototype is null)
        {
            _iteratorHelperPrototype = new JsObject(IteratorPrototype);
            _wrapForValidIteratorPrototype = new JsObject(IteratorPrototype);
            IteratorBuiltins.InitializeHelpers(Realm, _iteratorHelperPrototype, _wrapForValidIteratorPrototype);
        }

        return this;
    }
}
