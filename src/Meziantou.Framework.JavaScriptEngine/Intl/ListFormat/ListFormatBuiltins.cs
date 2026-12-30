namespace Meziantou.Framework.JavaScriptEngine.Intl;

/// <summary>An Intl.ListFormat instance: an ordinary object with the [[InitializedListFormat]] internal slot.</summary>
internal sealed class JsListFormatObject(JsObject prototype) : JsObject(prototype, ObjectClass.Intl)
{
    public string Locale { get; set; } = "";

    /// <summary>[[Type]]: "conjunction", "disjunction" or "unit".</summary>
    public string Type { get; set; } = "conjunction";

    /// <summary>[[Style]]: "long", "short" or "narrow".</summary>
    public string Style { get; set; } = "long";

    /// <summary>[[Templates]]</summary>
    public ListPatterns Templates { get; set; } = null!;
}

/// <summary>Intl.ListFormat (https://tc39.es/ecma402/#listformat-objects).</summary>
internal static class ListFormatBuiltins
{
    // The least memory allocated for an element of a list (its part and the one of its separator, in a list that grows, and the
    // text of the separator), and for the object of a part
    private const int PartBytesPerElement = 96;
    internal const int PartObjectBytes = 64;

    // The units of work of the creation of the object of a part
    internal const int PartObjectWork = 8;

    private static readonly BuiltinMethodTable PrototypeMethods =
    [
        new("format", 1, Format),
        new("formatToParts", 1, FormatToParts),
        new("resolvedOptions", 0, ResolvedOptions),
    ];

    public static JsFunction Initialize(Intrinsics intrinsics, JsObject intl, JsObject prototype)
    {
        var realm = intrinsics.Realm;
        var constructor = realm.CreateBuiltinFunction("ListFormat", 0, Construct, isConstructor: true);
        constructor.DefineBuiltIn("prototype", prototype, PropertyFlags.None);
        realm.DefineMethod(constructor, "supportedLocalesOf", 1, SupportedLocalesOf);
        prototype.DefineBuiltIn("constructor", constructor);
        prototype.DefineBuiltIn(WellKnownSymbols.ToStringTag, "Intl.ListFormat", PropertyFlags.Configurable);
        realm.DefineMethods(prototype, PrototypeMethods);
        intl.DefineBuiltIn("ListFormat", constructor);
        return constructor;
    }

    private static JsValue SupportedLocalesOf(JsBuiltinFunction function, JsValue thisValue, ReadOnlySpan<JsValue> arguments, JsObject? newTarget)
    {
        var requestedLocales = IntlOperations.CanonicalizeLocaleList(arguments.Length > 0 ? arguments[0] : default);
        return IntlOperations.SupportedLocales(function.Realm, requestedLocales, arguments.Length > 1 ? arguments[1] : default);
    }

    /// <summary>Intl.ListFormat([locales [, options]])</summary>
    private static JsValue Construct(JsBuiltinFunction function, JsValue thisValue, ReadOnlySpan<JsValue> arguments, JsObject? newTarget)
    {
        if (newTarget is null)
            return ThrowHelper.ThrowTypeError<JsValue>("Constructor Intl.ListFormat requires 'new'");

        var prototype = ObjectOperations.GetPrototypeForConstruct(function, newTarget, static i => i.IntlListFormatPrototype);
        var listFormat = new JsListFormatObject(prototype);
        var requestedLocales = IntlOperations.CanonicalizeLocaleList(arguments.Length > 0 ? arguments[0] : default);
        var options = IntlOperations.GetOptionsObject(arguments.Length > 1 ? arguments[1] : default);
        _ = IntlOperations.GetStringOption(options, "localeMatcher", ["lookup", "best fit"], "best fit");
        var r = IntlOperations.ResolveLocale(requestedLocales, [], static _ => null, static (_, _) => []);
        listFormat.Locale = r.Locale;
        listFormat.Type = IntlOperations.GetStringOption(options, "type", ["conjunction", "disjunction", "unit"], "conjunction")!;
        listFormat.Style = IntlOperations.GetStringOption(options, "style", ["long", "short", "narrow"], "long")!;
        listFormat.Templates = new ListPatterns(IntlOperations.Data.FindLocale(r.DataLocale), listFormat.Type, listFormat.Style);
        return listFormat;
    }

    private static JsListFormatObject ThisListFormat(JsValue thisValue, string method)
    {
        if (thisValue.Cell is JsListFormatObject listFormat)
            return listFormat;

        return ThrowHelper.ThrowTypeError<JsListFormatObject>($"Intl.ListFormat.prototype.{method} called on an incompatible receiver");
    }

    /// <summary>Intl.ListFormat.prototype.format(list)</summary>
    private static JsValue Format(JsBuiltinFunction function, JsValue thisValue, ReadOnlySpan<JsValue> arguments, JsObject? newTarget)
    {
        var listFormat = ThisListFormat(thisValue, "format");
        var list = StringListFromIterable(arguments.Length > 0 ? arguments[0] : default);
        var builder = new StringBuilder();
        foreach (var part in CreateParts(listFormat, list))
        {
            StringOperations.Append(builder, part.Value);
        }

        return StringOperations.ToString(builder);
    }

    /// <summary>Intl.ListFormat.prototype.formatToParts(list)</summary>
    private static JsValue FormatToParts(JsBuiltinFunction function, JsValue thisValue, ReadOnlySpan<JsValue> arguments, JsObject? newTarget)
    {
        var listFormat = ThisListFormat(thisValue, "formatToParts");
        var list = StringListFromIterable(arguments.Length > 0 ? arguments[0] : default);
        var parts = CreateParts(listFormat, list);
        var realm = function.Realm;
        JsEngine.EnsureCurrentCanAllocate(parts.Count * (long)PartObjectBytes);
        var items = new JsValue[parts.Count];
        for (var i = 0; i < parts.Count; i++)
        {
            JsEngine.CountCurrentWork(PartObjectWork);
            var o = new JsObject(realm.Intrinsics.ObjectPrototype);
            o.CreateDataPropertyOrThrow("type", parts[i].Type);
            o.CreateDataPropertyOrThrow("value", parts[i].Value);
            items[i] = o;
        }

        return JsArray.Create(realm, items);
    }

    /// <summary>CreatePartsFromList(listFormat, list): the parts are created at once, so their work and their memory are counted before.</summary>
    private static List<CldrListPart> CreateParts(JsListFormatObject listFormat, List<string> list)
    {
        JsEngine.EnsureCurrentCanAllocate(list.Count * (long)PartBytesPerElement);
        JsEngine.CountCurrentWork(list.Count * 2L);
        return ListFormatting.CreatePartsFromList(listFormat.Templates, list);
    }

    /// <summary>Intl.ListFormat.prototype.resolvedOptions()</summary>
    private static JsValue ResolvedOptions(JsBuiltinFunction function, JsValue thisValue, ReadOnlySpan<JsValue> arguments, JsObject? newTarget)
    {
        var listFormat = ThisListFormat(thisValue, "resolvedOptions");
        var options = new JsObject(function.Realm.Intrinsics.ObjectPrototype);
        options.CreateDataPropertyOrThrow("locale", listFormat.Locale);
        options.CreateDataPropertyOrThrow("type", listFormat.Type);
        options.CreateDataPropertyOrThrow("style", listFormat.Style);
        return options;
    }

    /// <summary>StringListFromIterable(iterable)</summary>
    private static List<string> StringListFromIterable(JsValue iterable)
    {
        var list = new List<string>();
        if (iterable.IsUndefined)
            return list;

        var iteratorRecord = IteratorOperations.GetIterator(iterable);
        while (IteratorOperations.IteratorStepValue(iteratorRecord, out var next))
        {
            if (!next.IsString)
            {
                IteratorOperations.IteratorCloseOnThrow(iteratorRecord);
                ThrowHelper.ThrowTypeError("Iterable yielded " + JsOperations.TypeOf(next) + " which is not a string");
            }

            list.Add(next.AsString());
        }

        return list;
    }
}
