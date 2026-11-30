namespace Meziantou.Framework.JavaScriptEngine;

/// <summary>
/// The intrinsic objects of a realm (https://tc39.es/ecma262/#sec-well-known-intrinsic-objects). They are
/// created on first use: each built-in (Builtins/*.cs) creates its prototype first, so that the built-ins can reference
/// each other, then its properties. The global bindings are in Intrinsics.Globals.cs. The creation of an intrinsic is not
/// observable: it does not run code, and it does not read the properties that a script can change.
/// </summary>
internal sealed partial class Intrinsics
{
    private Interpreter.LegacyFunctionProperty? _functionCallerProperty;
    private Interpreter.LegacyFunctionProperty? _functionArgumentsProperty;

    public Intrinsics(JsRealm realm)
    {
        Realm = realm;

        // %Object.prototype% is an immutable prototype exotic object
        ObjectPrototype = new JsObject(prototype: null);
        ObjectPrototype.Flags |= ObjectFlags.ImmutablePrototype;

        // %Function.prototype% is a built-in function that returns undefined
        FunctionPrototype = new JsBuiltinFunction(realm, static (_, _, _, _) => JsValue.Undefined, isConstructor: false, ObjectPrototype);

        ArrayPrototype = new JsArray(ObjectPrototype);

        // The other intrinsics are created on first use. These three are created with the realm, as the objects, the
        // functions and the arrays need them, but their properties are created when they are first read.
        ObjectPrototype.UseLazyProperties(this);
        FunctionPrototype.UseLazyProperties(this);
        ArrayPrototype.UseLazyProperties(this);
    }

    public JsRealm Realm { get; }

    public JsObject ObjectPrototype { get; }

    public JsFunction FunctionPrototype { get; }

    public JsArray ArrayPrototype { get; }

    /// <summary>The value of the caller own property of the sloppy functions.</summary>
    public Interpreter.LegacyFunctionProperty FunctionCallerProperty => _functionCallerProperty ??= new(Realm, isCaller: true);

    /// <summary>The value of the arguments own property of the sloppy functions.</summary>
    public Interpreter.LegacyFunctionProperty FunctionArgumentsProperty => _functionArgumentsProperty ??= new(Realm, isCaller: false);

    /// <summary>Creates the properties of %Object.prototype%, %Function.prototype% or %Array.prototype%, whose table is read for the first time.</summary>
    public void CreateLazyProperties(PropertyTable table)
    {
        if (ReferenceEquals(table, ObjectPrototype.Map))
        {
            EnsureObject();
        }
        else if (ReferenceEquals(table, FunctionPrototype.Map))
        {
            EnsureFunction();
        }
        else
        {
            EnsureArray();
        }
    }

    /// <summary>Creates the wrapper object of a primitive value (ToObject).</summary>
    public JsObject CreatePrimitiveWrapper(JsValue value)
    {
        return value.Kind switch
        {
            JsValueKind.Boolean => new JsPrimitiveObject(BooleanPrototype, ObjectClass.Boolean, value),
            JsValueKind.Number => new JsPrimitiveObject(NumberPrototype, ObjectClass.Number, value),
            JsValueKind.String => new JsStringObject(StringPrototype, value.AsJsString()),
            JsValueKind.Symbol => new JsPrimitiveObject(SymbolPrototype, ObjectClass.Symbol, value),
            JsValueKind.BigInt => new JsPrimitiveObject(BigIntPrototype, ObjectClass.BigInt, value),
            _ => throw new ArgumentOutOfRangeException(nameof(value), value.Kind, "Not a primitive value"),
        };
    }

    /// <summary>%ThrowTypeError% (https://tc39.es/ecma262/#sec-%throwtypeerror%): non-extensible, length and name not configurable.</summary>
    private JsBuiltinFunction CreateThrowTypeError()
    {
        var function = new JsBuiltinFunction(Realm, static (_, _, _, _) => ThrowHelper.ThrowTypeError<JsValue>("'caller', 'callee', and 'arguments' properties may not be accessed on strict mode functions or the arguments objects for calls to them"), isConstructor: false, FunctionPrototype);
        function.DefineBuiltIn("length", 0, PropertyFlags.None);
        function.DefineBuiltIn("name", "", PropertyFlags.None);
        function.PreventExtensions();
        return function;
    }
}
