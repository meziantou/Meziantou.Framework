using System.Numerics;

namespace Meziantou.Framework.JavaScriptEngine.Intl;

/// <summary>An Intl.DurationFormat instance: an ordinary object with the [[InitializedDurationFormat]] internal slot.</summary>
internal sealed class JsDurationFormatObject(JsObject prototype) : JsObject(prototype, ObjectClass.Intl)
{
    /// <summary>Gets the slots that the formatting reads (shared with Meziantou.Framework.Globalization.Units).</summary>
    public DurationSlots Record { get; } = new();

    public string Locale { get => Record.Locale; set => Record.Locale = value; }

    public string NumberingSystem { get => Record.NumberingSystem; set => Record.NumberingSystem = value; }

    public string Style { get => Record.Style; set => Record.Style = value; }

    public DurationUnitOptions[] UnitOptions => Record.UnitOptions;

    public string HourMinuteSeparator { get => Record.HourMinuteSeparator; set => Record.HourMinuteSeparator = value; }

    public string MinuteSecondSeparator { get => Record.MinuteSecondSeparator; set => Record.MinuteSecondSeparator = value; }

    public int? FractionalDigits { get => Record.FractionalDigits; set => Record.FractionalDigits = value; }

    /// <summary>
    /// The slots of the object. The NumberFormat objects that the abstract operations create have options objects with a
    /// null prototype, so creating them is not observable and they can be cached.
    /// </summary>
    internal sealed class DurationSlots : DurationFormatRecord
    {
        protected override NumberFormatRecord CreateNumberFormat(DurationNumberFormatOptions options)
        {
            var nfOptions = new JsObject(prototype: null);
            if (options.Unit is null)
            {
                nfOptions.CreateDataPropertyOrThrow("numberingSystem", NumberingSystem);
                if (options.TwoDigits)
                {
                    nfOptions.CreateDataPropertyOrThrow("minimumIntegerDigits", 2);
                }

                if (options.HideSign)
                {
                    nfOptions.CreateDataPropertyOrThrow("signDisplay", "never");
                }

                nfOptions.CreateDataPropertyOrThrow("useGrouping", JsValue.False);
                if (options.Fractional)
                {
                    AddFractionDigitsOptions(nfOptions);
                }
            }
            else
            {
                if (options.Fractional)
                {
                    AddFractionDigitsOptions(nfOptions);
                }

                nfOptions.CreateDataPropertyOrThrow("numberingSystem", NumberingSystem);
                if (options.HideSign)
                {
                    nfOptions.CreateDataPropertyOrThrow("signDisplay", "never");
                }

                nfOptions.CreateDataPropertyOrThrow("style", "unit");
                nfOptions.CreateDataPropertyOrThrow("unit", options.Unit);
                nfOptions.CreateDataPropertyOrThrow("unitDisplay", options.UnitDisplay);
            }

            var numberFormat = new JsNumberFormatObject(JsEngine.Current!.CurrentRealm!.Intrinsics.IntlNumberFormatPrototype);
            NumberFormatBuiltins.Initialize(numberFormat, Locale, nfOptions);
            return numberFormat.Record;
        }

        protected override ListPatterns CreateListPatterns(string style)
        {
            var r = IntlOperations.ResolveLocale([Locale], [], static _ => null, static (_, _) => []);
            return new ListPatterns(IntlOperations.Data.FindLocale(r.DataLocale), "unit", style);
        }

        private void AddFractionDigitsOptions(JsObject nfOptions)
        {
            if (FractionalDigits is { } fractionDigits)
            {
                nfOptions.CreateDataPropertyOrThrow("maximumFractionDigits", fractionDigits);
                nfOptions.CreateDataPropertyOrThrow("minimumFractionDigits", fractionDigits);
            }
            else
            {
                nfOptions.CreateDataPropertyOrThrow("maximumFractionDigits", 9);
                nfOptions.CreateDataPropertyOrThrow("minimumFractionDigits", 0);
            }

            nfOptions.CreateDataPropertyOrThrow("roundingMode", "trunc");
        }
    }
}

/// <summary>Intl.DurationFormat (https://tc39.es/ecma402/#durationformat-objects).</summary>
internal static class DurationFormatBuiltins
{
    private const int Hours = DurationFormatting.Hours;
    private const int Milliseconds = DurationFormatting.Milliseconds;

    private static readonly string[] RelevantExtensionKeys = ["nu"];

    /// <summary>The Unit column of the table of the units.</summary>
    internal static string[] Units => DurationFormatting.Units;

    private static readonly string[] DateStyles = ["long", "short", "narrow"];
    private static readonly string[] TimeStyles = ["long", "short", "narrow", "numeric", "2-digit"];
    private static readonly string[] SubsecondStyles = ["long", "short", "narrow", "numeric"];

    private static readonly BuiltinMethodTable PrototypeMethods =
    [
        new("resolvedOptions", 0, ResolvedOptions),
        new("format", 1, Format),
        new("formatToParts", 1, FormatToParts),
    ];

    public static JsFunction Initialize(Intrinsics intrinsics, JsObject intl, JsObject prototype)
    {
        var realm = intrinsics.Realm;
        var constructor = realm.CreateBuiltinFunction("DurationFormat", 0, Construct, isConstructor: true);
        constructor.DefineBuiltIn("prototype", prototype, PropertyFlags.None);
        realm.DefineMethod(constructor, "supportedLocalesOf", 1, SupportedLocalesOf);
        prototype.DefineBuiltIn("constructor", constructor);
        prototype.DefineBuiltIn(WellKnownSymbols.ToStringTag, "Intl.DurationFormat", PropertyFlags.Configurable);
        realm.DefineMethods(prototype, PrototypeMethods);
        intl.DefineBuiltIn("DurationFormat", constructor);
        return constructor;
    }

    private static JsValue SupportedLocalesOf(JsBuiltinFunction function, JsValue thisValue, ReadOnlySpan<JsValue> arguments, JsObject? newTarget)
    {
        var requestedLocales = IntlOperations.CanonicalizeLocaleList(arguments.Length > 0 ? arguments[0] : default);
        return IntlOperations.SupportedLocales(function.Realm, requestedLocales, arguments.Length > 1 ? arguments[1] : default);
    }

    /// <summary>Intl.DurationFormat([locales [, options]])</summary>
    private static JsValue Construct(JsBuiltinFunction function, JsValue thisValue, ReadOnlySpan<JsValue> arguments, JsObject? newTarget)
    {
        if (newTarget is null)
            return ThrowHelper.ThrowTypeError<JsValue>("Constructor Intl.DurationFormat requires 'new'");

        var prototype = ObjectOperations.GetPrototypeForConstruct(function, newTarget, static i => i.IntlDurationFormatPrototype);
        var durationFormat = new JsDurationFormatObject(prototype);

        // ResolveOptions
        var requestedLocales = IntlOperations.CanonicalizeLocaleList(arguments.Length > 0 ? arguments[0] : default);
        var options = IntlOperations.GetOptionsObject(arguments.Length > 1 ? arguments[1] : default);
        _ = IntlOperations.GetStringOption(options, "localeMatcher", ["lookup", "best fit"], "best fit");
        var numberingSystem = IntlOperations.GetStringOption(options, "numberingSystem", [], fallback: null);
        if (numberingSystem is not null && !LanguageTag.IsUnicodeType(numberingSystem))
            ThrowHelper.ThrowRangeError("Invalid numberingSystem : " + numberingSystem);

        var r = IntlOperations.ResolveLocale(requestedLocales, RelevantExtensionKeys, _ => numberingSystem, static (locale, _) => NumberFormatBuiltins.GetNumberingSystemLocaleData(locale));
        durationFormat.Locale = r.Locale;
        durationFormat.NumberingSystem = r.Get("nu") ?? "latn";

        // [[DigitalFormat]]: the time separator of the numbering system; the hours are not padded (as ICU)
        var dataLocale = IntlOperations.Data.FindLocale(r.DataLocale);
        var timeSeparator = dataLocale.GetNumberSymbols(durationFormat.NumberingSystem).TimeSeparator;
        if (timeSeparator.Length == 0)
        {
            timeSeparator = ":";
        }

        durationFormat.HourMinuteSeparator = timeSeparator;
        durationFormat.MinuteSecondSeparator = timeSeparator;
        const bool TwoDigitHours = false;

        var style = IntlOperations.GetStringOption(options, "style", ["long", "short", "narrow", "digital"], "short")!;
        durationFormat.Style = style;
        var prevStyle = "";
        for (var i = 0; i < Units.Length; i++)
        {
            var styles = i switch
            {
                < Hours => DateStyles,
                < Milliseconds => TimeStyles,
                _ => SubsecondStyles,
            };

            var digitalBase = i < Hours ? "short" : "numeric";
            var unitOptions = GetDurationUnitOptions(Units[i], options, style, styles, digitalBase, prevStyle, TwoDigitHours);
            durationFormat.UnitOptions[i] = unitOptions;
            if (i is >= Hours and <= 8)
            {
                prevStyle = unitOptions.Style;
            }
        }

        durationFormat.FractionalDigits = IntlOperations.GetNumberOption(options, "fractionalDigits", 0, 9, fallback: null);
        return durationFormat;
    }

    /// <summary>GetDurationUnitOptions(unit, options, baseStyle, stylesList, digitalBase, prevStyle, twoDigitHours)</summary>
    private static DurationUnitOptions GetDurationUnitOptions(string unit, JsObject options, string baseStyle, string[] stylesList, string digitalBase, string prevStyle, bool twoDigitHours)
    {
        var style = IntlOperations.GetStringOption(options, unit, stylesList, fallback: null);
        var displayDefault = "always";
        if (style is null)
        {
            if (baseStyle is "digital")
            {
                style = digitalBase;
                if (unit is not ("hours" or "minutes" or "seconds"))
                {
                    displayDefault = "auto";
                }
            }
            else if (prevStyle is "fractional" or "numeric" or "2-digit")
            {
                style = "numeric";
                if (unit is not ("minutes" or "seconds"))
                {
                    displayDefault = "auto";
                }
            }
            else
            {
                style = baseStyle;
                displayDefault = "auto";
            }
        }

        if (style is "numeric" && IsFractionalSecondUnitName(unit))
        {
            style = "fractional";
            displayDefault = "auto";
        }

        var display = IntlOperations.GetStringOption(options, unit + "Display", ["auto", "always"], displayDefault)!;

        // ValidateDurationUnitStyle
        if (display is "always" && style is "fractional")
            ThrowHelper.ThrowRangeError($"The {unit}Display option cannot be \"always\" when {unit} is fractional");

        if (prevStyle is "fractional" && style is not "fractional")
            ThrowHelper.ThrowRangeError($"The style of {unit} must be fractional when the previous unit is fractional");

        if (prevStyle is "numeric" or "2-digit" && style is not ("fractional" or "numeric" or "2-digit"))
            ThrowHelper.ThrowRangeError($"The style of {unit} must be numeric when the previous unit is numeric");

        if (unit is "hours" && twoDigitHours)
        {
            style = "2-digit";
        }

        if (unit is "minutes" or "seconds" && prevStyle is "numeric" or "2-digit")
        {
            style = "2-digit";
        }

        return new DurationUnitOptions(style, display);
    }

    private static bool IsFractionalSecondUnitName(string unit) => unit is "milliseconds" or "microseconds" or "nanoseconds";

    private static JsDurationFormatObject ThisDurationFormat(JsValue thisValue, string method)
    {
        if (thisValue.Cell is JsDurationFormatObject durationFormat)
            return durationFormat;

        return ThrowHelper.ThrowTypeError<JsDurationFormatObject>($"Intl.DurationFormat.prototype.{method} called on an incompatible receiver");
    }

    /// <summary>Intl.DurationFormat.prototype.resolvedOptions()</summary>
    private static JsValue ResolvedOptions(JsBuiltinFunction function, JsValue thisValue, ReadOnlySpan<JsValue> arguments, JsObject? newTarget)
    {
        var durationFormat = ThisDurationFormat(thisValue, "resolvedOptions");
        var options = new JsObject(function.Realm.Intrinsics.ObjectPrototype);
        options.CreateDataPropertyOrThrow("locale", durationFormat.Locale);
        options.CreateDataPropertyOrThrow("numberingSystem", durationFormat.NumberingSystem);
        options.CreateDataPropertyOrThrow("style", durationFormat.Style);
        for (var i = 0; i < Units.Length; i++)
        {
            var unitOptions = durationFormat.UnitOptions[i];
            options.CreateDataPropertyOrThrow(Units[i], unitOptions.Style is "fractional" ? "numeric" : unitOptions.Style);
            options.CreateDataPropertyOrThrow(Units[i] + "Display", unitOptions.Display);
        }

        if (durationFormat.FractionalDigits is { } fractionalDigits)
        {
            options.CreateDataPropertyOrThrow("fractionalDigits", fractionalDigits);
        }

        return options;
    }

    /// <summary>Formats a duration with a DurationFormat (Intl.DurationFormat.prototype.format without the property lookup).</summary>
    internal static JsValue FormatDuration(JsValue durationFormat, JsValue duration) => Format(function: null!, durationFormat, [duration], newTarget: null);

    /// <summary>Intl.DurationFormat.prototype.format(duration)</summary>
    private static JsValue Format(JsBuiltinFunction function, JsValue thisValue, ReadOnlySpan<JsValue> arguments, JsObject? newTarget)
    {
        var durationFormat = ThisDurationFormat(thisValue, "format");
        var record = ToDurationRecord(arguments.Length > 0 ? arguments[0] : default);
        var parts = DurationFormatting.PartitionDurationFormatPattern(durationFormat.Record, record);
        var builder = new StringBuilder();
        foreach (var part in parts)
        {
            builder.Append(part.Value);
        }

        return builder.ToString();
    }

    /// <summary>Intl.DurationFormat.prototype.formatToParts(duration)</summary>
    private static JsValue FormatToParts(JsBuiltinFunction function, JsValue thisValue, ReadOnlySpan<JsValue> arguments, JsObject? newTarget)
    {
        var durationFormat = ThisDurationFormat(thisValue, "formatToParts");
        var record = ToDurationRecord(arguments.Length > 0 ? arguments[0] : default);
        var parts = DurationFormatting.PartitionDurationFormatPattern(durationFormat.Record, record);
        var realm = function.Realm;
        var items = new JsValue[parts.Count];
        for (var i = 0; i < parts.Count; i++)
        {
            var o = new JsObject(realm.Intrinsics.ObjectPrototype);
            o.CreateDataPropertyOrThrow("type", parts[i].Type);
            o.CreateDataPropertyOrThrow("value", parts[i].Value);
            if (parts[i].Unit is { } unit)
            {
                o.CreateDataPropertyOrThrow("unit", unit);
            }

            items[i] = o;
        }

        return JsArray.Create(realm, items);
    }

    /// <summary>ToDurationRecord(input): the fields of a Temporal.Duration, of a duration string, or of a duration-like object.</summary>
    internal static double[] ToDurationRecord(JsValue input)
    {
        if (!input.IsObject)
        {
            if (input.Cell is JsString)
            {
                var parsed = TemporalOperations.ToTemporalDuration(input);
                return GetFields(parsed);
            }

            return ThrowHelper.ThrowTypeError<double[]>("The duration must be an object");
        }

        if (input.Cell is JsDuration duration)
            return GetFields(duration);

        var obj = input.TryGetObject()!;
        var result = new double[10];
        var found = false;
        Read("days", 3);
        Read("hours", 4);
        Read("microseconds", 8);
        Read("milliseconds", 7);
        Read("minutes", 5);
        Read("months", 1);
        Read("nanoseconds", 9);
        Read("seconds", 6);
        Read("weeks", 2);
        Read("years", 0);
        if (!found)
            ThrowHelper.ThrowTypeError("The duration must have at least one of the properties years, months, weeks, days, hours, minutes, seconds, milliseconds, microseconds or nanoseconds");

        if (!IsValidDuration(result))
            ThrowHelper.ThrowRangeError("The duration is not valid");

        return result;

        void Read(string name, int index)
        {
            var value = obj.Get(name);
            if (value.IsUndefined)
                return;

            found = true;
            var number = JsOperations.ToNumber(value);
            if (!double.IsFinite(number) || Math.Truncate(number) != number)
                ThrowHelper.ThrowRangeError($"The {name} of the duration must be an integer");

            result[index] = number + 0.0;
        }

        static double[] GetFields(JsDuration duration) =>
        [
            duration.Years, duration.Months, duration.Weeks, duration.Days, duration.Hours, duration.Minutes,
            duration.Seconds, duration.Milliseconds, duration.Microseconds, duration.Nanoseconds,
        ];
    }

    /// <summary>IsValidDuration(years, months, weeks, days, hours, minutes, seconds, milliseconds, microseconds, nanoseconds)</summary>
    private static bool IsValidDuration(double[] fields)
    {
        var sign = 0;
        foreach (var v in fields)
        {
            if (!double.IsFinite(v))
                return false;

            if (v < 0)
            {
                if (sign > 0)
                    return false;

                sign = -1;
            }
            else if (v > 0)
            {
                if (sign < 0)
                    return false;

                sign = 1;
            }
        }

        const double TwoToThe32 = 4294967296;
        if (Math.Abs(fields[0]) >= TwoToThe32 || Math.Abs(fields[1]) >= TwoToThe32 || Math.Abs(fields[2]) >= TwoToThe32)
            return false;

        // The normalized seconds, exactly, in nanoseconds
        var nanoseconds = (new BigInteger(fields[3]) * 86_400 + new BigInteger(fields[4]) * 3600 + new BigInteger(fields[5]) * 60 + new BigInteger(fields[6])) * 1_000_000_000
            + new BigInteger(fields[7]) * 1_000_000 + new BigInteger(fields[8]) * 1_000 + new BigInteger(fields[9]);
        var limit = BigInteger.Pow(2, 53) * 1_000_000_000;
        return BigInteger.Abs(nanoseconds) < limit;
    }
}
