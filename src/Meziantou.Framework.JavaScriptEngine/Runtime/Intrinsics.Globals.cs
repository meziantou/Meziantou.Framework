namespace Meziantou.Framework.JavaScriptEngine;

/// <summary>
/// The properties of the global object (SetDefaultGlobalBindings). They are the same in each realm, and nearly all of them
/// are lazy: the table of the global object of a realm is a copy of a template created once per process, so that a realm
/// does not hash the names and does not build the index again.
/// </summary>
internal sealed partial class Intrinsics
{
    private static readonly GlobalDefinition[] GlobalDefinitions = CreateGlobalDefinitions();
    private static readonly PropertyTable GlobalTemplate = CreateGlobalTemplate();

    /// <summary>Defines the properties of the global object of the realm.</summary>
    public void InitializeGlobals(JsObject globalObject) => globalObject.UsePropertyTableTemplate(GlobalTemplate, new LazyGlobals(this), Realm.Engine);

    private static PropertyTable CreateGlobalTemplate()
    {
        var table = new PropertyTable(GlobalDefinitions.Length);
        table.EnsureCapacity(GlobalDefinitions.Length);
        foreach (var definition in GlobalDefinitions)
        {
            table.Add(definition.Name, definition.Value, definition.Factory is null ? definition.Flags : definition.Flags | PropertyFlags.Lazy);
        }

        return table;
    }

    /// <summary>The global properties created on first use: the index of a property is its position in the template.</summary>
    private sealed class LazyGlobals(Intrinsics intrinsics) : LazyCell
    {
        public override JsValue Evaluate(int index) => GlobalDefinitions[index].Factory!(intrinsics);
    }

    private readonly struct GlobalDefinition
    {
        public GlobalDefinition(PropertyKey name, Func<Intrinsics, JsValue> factory)
        {
            Name = name;
            Factory = factory;
            Flags = PropertyFlags.BuiltIn;
        }

        /// <summary>A value property (it is the same in each realm, not writable and not configurable).</summary>
        public GlobalDefinition(PropertyKey name, JsValue value)
        {
            Name = name;
            Value = value;
            Flags = PropertyFlags.None;
        }

        public PropertyKey Name { get; }

        public Func<Intrinsics, JsValue>? Factory { get; }

        public JsValue Value { get; }

        public PropertyFlags Flags { get; }
    }

    // The order of the properties is observable (Object.getOwnPropertyNames)
    private static GlobalDefinition[] CreateGlobalDefinitions()
    {
        var definitions = new List<GlobalDefinition>();
        foreach (var type in ErrorBuiltins.Types)
        {
            definitions.Add(new(type.ToString(), intrinsics => intrinsics.GetErrorConstructor(type)));
        }

        definitions.AddRange(
        [
            new("Object", static intrinsics => intrinsics.Object),
            new("Function", static intrinsics => intrinsics.Function),
            new("Boolean", static intrinsics => intrinsics.Boolean),
            new("Symbol", static intrinsics => intrinsics.Symbol),
            new("Number", static intrinsics => intrinsics.Number),
            new("BigInt", static intrinsics => intrinsics.BigInt),
            new("Math", static intrinsics => intrinsics.MathObject),
            new("globalThis", static intrinsics => intrinsics.Realm.GlobalThis),
            new("Infinity", (JsValue)double.PositiveInfinity),
            new("NaN", (JsValue)double.NaN),
            new("undefined", JsValue.Undefined),
            new("isFinite", static intrinsics => GlobalFunctionsBuiltins.CreateIsFinite(intrinsics.Realm)),
            new("isNaN", static intrinsics => GlobalFunctionsBuiltins.CreateIsNaN(intrinsics.Realm)),
            new("parseFloat", static intrinsics => intrinsics.ParseFloat),
            new("parseInt", static intrinsics => intrinsics.ParseInt),
            new("decodeURI", static intrinsics => GlobalFunctionsBuiltins.CreateDecodeUri(intrinsics.Realm)),
            new("decodeURIComponent", static intrinsics => GlobalFunctionsBuiltins.CreateDecodeUriComponent(intrinsics.Realm)),
            new("encodeURI", static intrinsics => GlobalFunctionsBuiltins.CreateEncodeUri(intrinsics.Realm)),
            new("encodeURIComponent", static intrinsics => GlobalFunctionsBuiltins.CreateEncodeUriComponent(intrinsics.Realm)),
            new("escape", static intrinsics => GlobalFunctionsBuiltins.CreateEscape(intrinsics.Realm)),
            new("unescape", static intrinsics => GlobalFunctionsBuiltins.CreateUnescape(intrinsics.Realm)),
            new("String", static intrinsics => intrinsics.StringConstructor),
            new("Iterator", static intrinsics => intrinsics.IteratorConstructor),
            new("Array", static intrinsics => intrinsics.ArrayConstructor),
            new("JSON", static intrinsics => intrinsics.Json),
            new("Reflect", static intrinsics => intrinsics.Reflect),
            new("Proxy", static intrinsics => intrinsics.Proxy),
            new("Map", static intrinsics => intrinsics.Map),
            new("Set", static intrinsics => intrinsics.Set),
            new("WeakMap", static intrinsics => intrinsics.WeakMap),
            new("WeakSet", static intrinsics => intrinsics.WeakSet),
            new("WeakRef", static intrinsics => intrinsics.WeakRef),
            new("FinalizationRegistry", static intrinsics => intrinsics.FinalizationRegistry),
            new("ShadowRealm", static intrinsics => intrinsics.ShadowRealm),
            new("Promise", static intrinsics => intrinsics.Promise),
            new("eval", static intrinsics => intrinsics.Eval),
            new("RegExp", static intrinsics => intrinsics.RegExp),
            new("ArrayBuffer", static intrinsics => intrinsics.ArrayBuffer),
            new("SharedArrayBuffer", static intrinsics => intrinsics.SharedArrayBuffer),
            new("DataView", static intrinsics => intrinsics.DataView),
        ]);

        foreach (var type in Enum.GetValues<TypedArrayElementType>())
        {
            definitions.Add(new(BinaryDataOperations.GetTypedArrayName(type), intrinsics => intrinsics.GetTypedArrayConstructor(type)));
        }

        definitions.AddRange(
        [
            new("Atomics", static intrinsics => intrinsics.Atomics),
            new("Date", static intrinsics => intrinsics.Date),
            new("SuppressedError", static intrinsics => intrinsics.SuppressedError),
            new("DisposableStack", static intrinsics => intrinsics.DisposableStack),
            new("AsyncDisposableStack", static intrinsics => intrinsics.AsyncDisposableStack),
            new("Temporal", static intrinsics => intrinsics.Temporal),
            new("Intl", static intrinsics => intrinsics.Intl),
        ]);

        return [.. definitions];
    }
}
