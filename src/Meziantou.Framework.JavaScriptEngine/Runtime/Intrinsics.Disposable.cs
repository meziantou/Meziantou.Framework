namespace Meziantou.Framework.JavaScriptEngine;

internal sealed partial class Intrinsics
{
    private JsFunction? _disposableStack;
    private JsObject? _disposableStackPrototype;
    private JsFunction? _asyncDisposableStack;
    private JsObject? _asyncDisposableStackPrototype;
    private JsFunction? _suppressedError;
    private JsObject? _suppressedErrorPrototype;
    private bool _isDisposableStacksInitializing;

    /// <summary>%SuppressedError%</summary>
    public JsFunction SuppressedError => EnsureSuppressedError()._suppressedError!;

    /// <summary>%SuppressedError.prototype%</summary>
    public JsObject SuppressedErrorPrototype => EnsureSuppressedError()._suppressedErrorPrototype!;

    /// <summary>%DisposableStack%</summary>
    public JsFunction DisposableStack => EnsureDisposableStacks()._disposableStack!;

    /// <summary>%DisposableStack.prototype%</summary>
    public JsObject DisposableStackPrototype => EnsureDisposableStacks()._disposableStackPrototype!;

    /// <summary>%AsyncDisposableStack%</summary>
    public JsFunction AsyncDisposableStack => EnsureDisposableStacks()._asyncDisposableStack!;

    /// <summary>%AsyncDisposableStack.prototype%</summary>
    public JsObject AsyncDisposableStackPrototype => EnsureDisposableStacks()._asyncDisposableStackPrototype!;

    /// <summary>Creates the SuppressedError built-ins, if they are not created yet.</summary>
    private Intrinsics EnsureSuppressedError()
    {
        if (_suppressedErrorPrototype is null)
        {
            _suppressedErrorPrototype = new JsObject(GetErrorPrototype(ErrorType.Error));
            _suppressedError = SuppressedErrorBuiltins.Initialize(this, _suppressedErrorPrototype);
        }

        return this;
    }

    /// <summary>Creates the DisposableStack and AsyncDisposableStack built-ins, if they are not created yet.</summary>
    private Intrinsics EnsureDisposableStacks()
    {
        if (_disposableStack is null && !_isDisposableStacksInitializing)
        {
            _isDisposableStacksInitializing = true;
            _disposableStackPrototype = new JsObject(ObjectPrototype);
            _disposableStack = DisposableStackBuiltins.Initialize(this, _disposableStackPrototype);
            _asyncDisposableStackPrototype = new JsObject(ObjectPrototype);
            _asyncDisposableStack = AsyncDisposableStackBuiltins.Initialize(this, _asyncDisposableStackPrototype);
        }

        return this;
    }
}
