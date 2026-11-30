namespace Meziantou.Framework.JavaScriptEngine;

/// <summary>The Error built-ins are created on first use (a global property, or an error thrown by a built-in or by the host).</summary>
internal sealed partial class Intrinsics
{
    private JsObject[]? _errorPrototypes;
    private JsObject[]? _errorConstructors;

    public JsObject GetErrorPrototype(ErrorType type) => EnsureErrors()._errorPrototypes![(int)type];

    public JsObject GetErrorConstructor(ErrorType type) => EnsureErrors()._errorConstructors![(int)type];

    /// <summary>Creates the Error built-ins, if they are not created yet.</summary>
    private Intrinsics EnsureErrors()
    {
        if (_errorPrototypes is null)
        {
            var prototypes = new JsObject[ErrorBuiltins.Types.Length];
            var constructors = new JsObject[ErrorBuiltins.Types.Length];
            var errorPrototype = new JsObject(ObjectPrototype);
            foreach (var type in ErrorBuiltins.Types)
            {
                prototypes[(int)type] = type == ErrorType.Error ? errorPrototype : new JsObject(errorPrototype);
            }

            _errorPrototypes = prototypes;
            _errorConstructors = constructors;
            ErrorBuiltins.Initialize(this, prototypes, constructors);
            var error = constructors[(int)ErrorType.Error];
            if (Realm.Engine.Options.EnableV8StackTraceApi)
            {
                ErrorStackTraceApi.Initialize(Realm, error);
            }

            Es2026Builtins.InitializeError(Realm, error);
        }

        return this;
    }
}
