using System.Collections;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Meziantou.Framework.JavaScriptEngine;

// The conversions between the .NET values and the JavaScript values. They test the types of the values: no reflection,
// so they work with trimming and Native AOT. They run on the thread of the engine, in a scope of the engine.
public sealed partial class JsRealm
{
    /// <summary>
    /// Converts a .NET value to a JavaScript value, creating the objects in this realm:
    /// <list type="bullet">
    /// <item><description>null is <c>null</c>; a <see cref="JsValue"/> and a <see cref="JsObject"/> are not converted;</description></item>
    /// <item><description>a boolean, a string and a char are a boolean and a string; the numeric types are a number (a <see cref="long"/>, a <see cref="decimal"/> or a decimal floating-point number such as <c>Decimal128</c> may lose precision), a <see cref="BigInteger"/> is a BigInt;</description></item>
    /// <item><description>an enum is the number of its value, and a <see cref="Guid"/> is a string;</description></item>
    /// <item><description>a <see cref="DateTimeOffset"/> and a <see cref="DateTime"/> are a Date (a <see cref="DateTime"/> whose kind is unspecified is a UTC date);</description></item>
    /// <item><description>a <see cref="JsonElement"/> and a <see cref="JsonNode"/>, parsed or created by .NET code, are the value that <c>JSON.parse</c> would create from their JSON text;</description></item>
    /// <item><description>an instance of a class marked with <see cref="JsExportAttribute"/> is an object of its JavaScript class (always the same object for the same instance, see <see cref="GetClass(JsClass)"/>);</description></item>
    /// <item><description>a dictionary whose keys are strings (<see cref="IDictionary{TKey, TValue}"/>, <see cref="IReadOnlyDictionary{TKey, TValue}"/> or <see cref="IDictionary"/>) is an ordinary object;</description></item>
    /// <item><description>any other <see cref="IEnumerable"/> is an array.</description></item>
    /// </list>
    /// The values of the collections are converted recursively.
    /// </summary>
    /// <exception cref="NotSupportedException">The value, or a value of a collection, has a type that cannot be converted (e.g. a delegate or a class: use <see cref="JsHostObject"/> or <see cref="CreateFunction(string, int, JsNativeFunction)"/>).</exception>
    /// <exception cref="InvalidOperationException">The value contains a cycle or an object of another engine, or the engine of the realm is not entered on the thread.</exception>
    /// <exception cref="JsException">The value is nested too deeply (a RangeError).</exception>
    public JsValue FromDotNet(object? value)
    {
        CheckIsCurrentEngine();
        return new DotNetToJsConverter(this).Convert(value);
    }

    /// <summary>Converts a .NET value of type <typeparamref name="T"/> to a JavaScript value, as <see cref="FromDotNet(object?)"/> does (without boxing the primitive types).</summary>
    /// <exception cref="NotSupportedException">The value has a type that cannot be converted.</exception>
    /// <exception cref="InvalidOperationException">The value contains a cycle or an object of another engine, or the engine of the realm is not entered on the thread.</exception>
    /// <exception cref="JsException">The value is nested too deeply (a RangeError).</exception>
    public JsValue FromDotNet<T>(T value)
    {
        CheckIsCurrentEngine();
        if (typeof(T) == typeof(JsValue))
        {
            var result = (JsValue)(object)value!;
            JsObject.CheckValueOwner(Engine, result);
            return result;
        }

        if (typeof(T) == typeof(string))
            return value is null ? JsValue.Null : JsValue.FromString((string)(object)value);

        if (typeof(T).IsValueType)
        {
            if (typeof(T) == typeof(bool))
                return JsValue.FromBoolean(unsafe(Unsafe.As<T, bool>(ref value)));
            if (TryGetNumber(value, out var number))
                return new JsValue(number);

            // A nullable value: the value is not boxed either
            if (typeof(T) == typeof(int?))
                return FromNullable(unsafe(Unsafe.As<T, int?>(ref value)));
            if (typeof(T) == typeof(bool?))
                return FromNullable(unsafe(Unsafe.As<T, bool?>(ref value)));
            if (typeof(T) == typeof(double?))
                return FromNullable(unsafe(Unsafe.As<T, double?>(ref value)));
            if (typeof(T) == typeof(long?))
                return FromNullable(unsafe(Unsafe.As<T, long?>(ref value)));
            if (typeof(T) == typeof(float?))
                return FromNullable(unsafe(Unsafe.As<T, float?>(ref value)));
            if (typeof(T) == typeof(decimal?))
                return FromNullable(unsafe(Unsafe.As<T, decimal?>(ref value)));
            if (typeof(T) == typeof(uint?))
                return FromNullable(unsafe(Unsafe.As<T, uint?>(ref value)));
            if (typeof(T) == typeof(short?))
                return FromNullable(unsafe(Unsafe.As<T, short?>(ref value)));
            if (typeof(T) == typeof(ushort?))
                return FromNullable(unsafe(Unsafe.As<T, ushort?>(ref value)));
            if (typeof(T) == typeof(byte?))
                return FromNullable(unsafe(Unsafe.As<T, byte?>(ref value)));
            if (typeof(T) == typeof(sbyte?))
                return FromNullable(unsafe(Unsafe.As<T, sbyte?>(ref value)));
            if (typeof(T) == typeof(ulong?))
                return FromNullable(unsafe(Unsafe.As<T, ulong?>(ref value)));
            if (typeof(T) == typeof(Half?))
                return FromNullable(unsafe(Unsafe.As<T, Half?>(ref value)));
#if NET11_0_OR_GREATER
            if (typeof(T) == typeof(BFloat16?))
                return FromNullable(unsafe(Unsafe.As<T, BFloat16?>(ref value)));
            if (typeof(T) == typeof(Decimal32?))
                return FromNullable(unsafe(Unsafe.As<T, Decimal32?>(ref value)));
            if (typeof(T) == typeof(Decimal64?))
                return FromNullable(unsafe(Unsafe.As<T, Decimal64?>(ref value)));
            if (typeof(T) == typeof(Decimal128?))
                return FromNullable(unsafe(Unsafe.As<T, Decimal128?>(ref value)));
#endif
        }

        return new DotNetToJsConverter(this).Convert(value);
    }

    private JsValue FromNullable<T>(T? value)
        where T : struct
    {
        return value is { } item ? FromDotNet(item) : JsValue.Null;
    }

    /// <summary>
    /// Gets the number of a value of a numeric type, without boxing it. The JIT keeps the branch of the type, and
    /// <see cref="Unsafe.As{TFrom, TTo}(ref TFrom)"/> does not allocate in the code that is not optimized either.
    /// </summary>
    private static bool TryGetNumber<T>(T value, out double number)
    {
        if (typeof(T) == typeof(int))
        {
            number = unsafe(Unsafe.As<T, int>(ref value));
            return true;
        }

        if (typeof(T) == typeof(double))
        {
            number = unsafe(Unsafe.As<T, double>(ref value));
            return true;
        }

        if (typeof(T) == typeof(long))
        {
            number = unsafe(Unsafe.As<T, long>(ref value));
            return true;
        }

        if (typeof(T) == typeof(float))
        {
            number = unsafe(Unsafe.As<T, float>(ref value));
            return true;
        }

        if (typeof(T) == typeof(decimal))
        {
            number = DotNetConversions.ToDouble(unsafe(Unsafe.As<T, decimal>(ref value)));
            return true;
        }

        if (typeof(T) == typeof(uint))
        {
            number = unsafe(Unsafe.As<T, uint>(ref value));
            return true;
        }

        if (typeof(T) == typeof(short))
        {
            number = unsafe(Unsafe.As<T, short>(ref value));
            return true;
        }

        if (typeof(T) == typeof(ushort))
        {
            number = unsafe(Unsafe.As<T, ushort>(ref value));
            return true;
        }

        if (typeof(T) == typeof(byte))
        {
            number = unsafe(Unsafe.As<T, byte>(ref value));
            return true;
        }

        if (typeof(T) == typeof(sbyte))
        {
            number = unsafe(Unsafe.As<T, sbyte>(ref value));
            return true;
        }

        if (typeof(T) == typeof(ulong))
        {
            number = unsafe(Unsafe.As<T, ulong>(ref value));
            return true;
        }

        if (typeof(T) == typeof(Half))
        {
            number = (double)unsafe(Unsafe.As<T, Half>(ref value));
            return true;
        }

#if NET11_0_OR_GREATER
        if (typeof(T) == typeof(BFloat16))
        {
            number = (double)unsafe(Unsafe.As<T, BFloat16>(ref value));
            return true;
        }

        if (typeof(T) == typeof(Decimal32))
        {
            number = (double)unsafe(Unsafe.As<T, Decimal32>(ref value));
            return true;
        }

        if (typeof(T) == typeof(Decimal64))
        {
            number = (double)unsafe(Unsafe.As<T, Decimal64>(ref value));
            return true;
        }

        if (typeof(T) == typeof(Decimal128))
        {
            number = (double)unsafe(Unsafe.As<T, Decimal128>(ref value));
            return true;
        }
#endif

        number = 0;
        return false;
    }

    // The objects are created with the shapes of the engine of the thread
    private void CheckIsCurrentEngine()
    {
        if (JsEngine.CurrentEntered is not { } engine)
        {
            JsObject.ThrowNoEngine();
        }
        else if (!ReferenceEquals(engine, Engine))
        {
            JsObject.ThrowForeignObject();
        }
    }

    private struct DotNetToJsConverter(JsRealm realm)
    {
        // The collections whose conversion is in progress, to detect the cycles. Most values are not collections
        private HashSet<object>? _visiting;

        public JsValue Convert(object? value)
        {
            switch (value)
            {
                case null:
                    return JsValue.Null;
                case JsValue jsValue:
                    JsObject.CheckValueOwner(realm.Engine, jsValue);
                    return jsValue;
                case JsObject obj:
                    JsObject.CheckValueOwner(realm.Engine, obj);
                    return obj;
                case string str:
                    return JsValue.FromString(str);
                case bool boolean:
                    return JsValue.FromBoolean(boolean);
                case char c:
                    return JsValue.FromString(c.ToString());
                case double number:
                    return number;
                case float number:
                    return number;
                case int number:
                    return number;
                case long number:
                    return number;
                case short number:
                    return number;
                case byte number:
                    return number;
                case sbyte number:
                    return number;
                case ushort number:
                    return number;
                case uint number:
                    return number;
                case ulong number:
                    return number;
                case decimal number:
                    return DotNetConversions.ToDouble(number);
                case Half number:
                    return (double)number;
#if NET11_0_OR_GREATER
                case BFloat16 number:
                    return (double)number;
                case Decimal32 number:
                    return (double)number;
                case Decimal64 number:
                    return (double)number;
                case Decimal128 number:
                    return (double)number;
#endif
                case BigInteger bigInteger:
                    return JsValue.FromBigInt(bigInteger);
                case Guid guid:
                    return JsValue.FromString(guid.ToString());
                case Enum enumValue:
                    return ((IConvertible)enumValue).ToDouble(CultureInfo.InvariantCulture);
                case DateTimeOffset date:
                    return realm.CreateDate(date.ToUnixTimeMilliseconds());
                case DateTime date:
                    return realm.CreateDate(new DateTimeOffset(date.Kind is DateTimeKind.Unspecified ? DateTime.SpecifyKind(date, DateTimeKind.Utc) : date).ToUnixTimeMilliseconds());
                case JsonElement element:
                    return ConvertJson(element);
                case JsonNode node:
                    return ConvertJson(node);
                case IJsExportable exportable:
                    return realm.GetExportedObject(exportable);
                case Delegate:
                    throw new NotSupportedException("A delegate cannot be converted to a JavaScript value: use JsRealm.CreateFunction");
            }

            EnsureSufficientStack();
            _visiting ??= new HashSet<object>(ReferenceEqualityComparer.Instance);
            if (!_visiting.Add(value))
                throw new InvalidOperationException("The value contains a cycle: it cannot be converted to a JavaScript value");

            try
            {
                switch (value)
                {
                    case IDictionary<string, object?> dictionary:
                        return ConvertDictionary(dictionary);
                    case IReadOnlyDictionary<string, object?> dictionary:
                        return ConvertDictionary(dictionary);
                    case IDictionary dictionary:
                        var obj = realm.CreateObject();
                        foreach (DictionaryEntry entry in dictionary)
                        {
                            if (entry.Key is not string key)
                                throw new NotSupportedException("The keys of a dictionary converted to a JavaScript object must be strings");

                            JsEngine.CountCurrentWork(1);
                            obj.CreateDataPropertyOrThrow(new PropertyKey(key), Convert(entry.Value));
                        }

                        return obj;
                    case IEnumerable enumerable:
                        // The collections of .NET that are not dictionaries implement ICollection, except a few ones
                        if (enumerable is not ICollection && DictionaryReader.Get(enumerable.GetType()) is { } reader)
                            return ConvertDictionary(reader.Read(enumerable));

                        var array = JsArray.Create(realm, []);
                        foreach (var item in enumerable)
                        {
                            JsEngine.CountCurrentWork(1);
                            array.Push(Convert(item));
                        }

                        return array;
                }
            }
            finally
            {
                _visiting.Remove(value);
            }

            throw new NotSupportedException($"A value of type '{value.GetType().FullName}' cannot be converted to a JavaScript value");
        }

        // The maximum depth that Utf8JsonWriter writes by default
        private const int MaxJsonValueDepth = 1000;

        /// <summary>Throws a RangeError, which the scripts can catch, instead of overflowing the stack of the thread.</summary>
        private readonly void EnsureSufficientStack()
        {
            if (!RuntimeHelpers.TryEnsureSufficientExecutionStack())
                throw realm.CreateException(JsErrorType.RangeError, "The value is nested too deeply to be converted to a JavaScript value");
        }

        private JsObject ConvertDictionary(IEnumerable<KeyValuePair<string, object?>> dictionary)
        {
            var obj = realm.CreateObject();
            foreach (var (key, item) in dictionary)
            {
                JsEngine.CountCurrentWork(1);
                obj.CreateDataPropertyOrThrow(new PropertyKey(key), Convert(item));
            }

            return obj;
        }

        private readonly JsValue ConvertJson(JsonElement element)
        {
            EnsureSufficientStack();
            JsEngine.CountCurrentWork(1);
            switch (element.ValueKind)
            {
                case JsonValueKind.Object:
                    var obj = realm.CreateObject();
                    foreach (var property in element.EnumerateObject())
                    {
                        obj.CreateDataPropertyOrThrow(new PropertyKey(property.Name), ConvertJson(property.Value));
                    }

                    return obj;
                case JsonValueKind.Array:
                    var array = JsArray.Create(realm, []);
                    foreach (var item in element.EnumerateArray())
                    {
                        array.Push(ConvertJson(item));
                    }

                    return array;
                case JsonValueKind.String:
                    return JsValue.FromString(element.GetString()!);
                case JsonValueKind.Number:
                    return double.Parse(element.GetRawText(), NumberStyles.Float, CultureInfo.InvariantCulture);
                case JsonValueKind.True:
                    return JsValue.True;
                case JsonValueKind.False:
                    return JsValue.False;
                default:
                    return JsValue.Null;
            }
        }

        private readonly JsValue ConvertJson(JsonNode node)
        {
            EnsureSufficientStack();
            JsEngine.CountCurrentWork(1);
            switch (node)
            {
                case JsonObject jsonObject:
                    var obj = realm.CreateObject();
                    foreach (var (key, item) in jsonObject)
                    {
                        obj.CreateDataPropertyOrThrow(new PropertyKey(key), item is null ? JsValue.Null : ConvertJson(item));
                    }

                    return obj;
                case JsonArray jsonArray:
                    var array = JsArray.Create(realm, []);
                    foreach (var item in jsonArray)
                    {
                        array.Push(item is null ? JsValue.Null : ConvertJson(item));
                    }

                    return array;
                default:
                    return ConvertJson(node.AsValue());
            }
        }

        private readonly JsValue ConvertJson(JsonValue value)
        {
            // A parsed value contains an element, and a value created by .NET code contains the .NET value
            if (value.TryGetValue<JsonElement>(out var element))
                return ConvertJson(element);

            if (value.TryGetValue<string>(out var text))
                return JsValue.FromString(text);

            if (value.TryGetValue<bool>(out var boolean))
                return boolean;

            if (value.TryGetValue<int>(out var integer))
                return integer;

            // The JSON text that .NET 10 writes does not always give the same number (2^-25)
            if (value.TryGetValue<double>(out var number))
                return number;

            // The other types, which can be the objects of the application, have the value of their JSON text
            using var stream = new MemoryStream();
            using (var writer = new Utf8JsonWriter(stream))
            {
                value.WriteTo(writer);
            }

            var reader = new Utf8JsonReader(stream.GetBuffer().AsSpan(0, (int)stream.Length), new JsonReaderOptions { MaxDepth = MaxJsonValueDepth });
            return ConvertJson(JsonElement.ParseValue(ref reader));
        }
    }
}

public sealed partial class JsEngine
{
    /// <summary>
    /// Converts a JavaScript value to a .NET value: undefined and null are null; a boolean, a number, a string and a BigInt
    /// are a <see cref="bool"/>, a <see cref="double"/>, a <see cref="string"/> and a <see cref="BigInteger"/>; a Date is a
    /// <see cref="DateTimeOffset"/> (null for an invalid date); an object of a class marked with <see cref="JsExportAttribute"/>
    /// is its .NET object; an array is a <see cref="List{T}"/> of the converted elements; another object is a <see cref="Dictionary{TKey, TValue}"/> of its own enumerable properties whose key is a
    /// string (read with [[Get]], so the getters run).
    /// </summary>
    /// <remarks>
    /// An array or an object that appears several times in the value is converted once: the result references the same list or
    /// the same dictionary several times. The conversion is an entry into JavaScript: the limits of <see cref="Options"/> apply.
    /// </remarks>
    /// <exception cref="NotSupportedException">The value is, or contains, a symbol or a function.</exception>
    /// <exception cref="InvalidOperationException">The value contains a cycle.</exception>
    /// <exception cref="JsException">The value is nested too deeply or contains a Date outside the range of <see cref="DateTimeOffset"/> (a RangeError), or a getter threw an exception.</exception>
    /// <exception cref="JsTerminationException">The conversion exceeded a limit, or the execution is canceled.</exception>
    public object? ToDotNet(JsValue value)
    {
        using var entry = EnterHostEntry();
        return new JsToDotNetConverter(this, isArgument: false).Convert(value);
    }

    /// <summary>
    /// Converts a JavaScript value to a .NET value of type <typeparamref name="T"/>:
    /// <list type="bullet">
    /// <item><description><see cref="JsValue"/>: the value; <see cref="JsObject"/>: the object, or null for undefined and null;</description></item>
    /// <item><description><see cref="string"/>: ToString (null for undefined and null); <see cref="bool"/>: ToBoolean; <see cref="BigInteger"/>: ToBigInt;</description></item>
    /// <item><description><see cref="double"/> and <see cref="float"/>: ToNumber; the integer types: ToNumber, which must be an integer in the range of the type; <see cref="decimal"/>: ToNumber, whose shortest text is parsed (0.1 is 0.1m), in the range of the type;</description></item>
    /// <item><description><see cref="long"/> and <see cref="ulong"/>: also a BigInt in the range of the type; a number must be a safe integer (at most 2^53 - 1);</description></item>
    /// <item><description>an enum: the name of a member (whatever its case), or an integer in the range of the underlying type, which can be the value of no member; <see cref="Guid"/>: a string;</description></item>
    /// <item><description><see cref="DateTimeOffset"/> and <see cref="DateTime"/> (UTC): a valid Date in the range of <see cref="DateTimeOffset"/>;</description></item>
    /// <item><description><see cref="object"/>: <see cref="ToDotNet(JsValue)"/>;</description></item>
    /// <item><description>a class marked with <see cref="JsExportAttribute"/>: the .NET object of an object of its JavaScript class (or of a derived class), null for undefined and null;</description></item>
    /// <item><description>an array and a <see cref="List{T}"/> of one of the types of this list that are not collections: an array or a typed array, null for undefined and null;</description></item>
    /// <item><description>a <see cref="Dictionary{TKey, TValue}"/> whose keys are strings and whose values have one of the types of this list that are not collections: the own enumerable properties of an object whose key is a string, null for undefined and null;</description></item>
    /// <item><description>a nullable value type: null for undefined and null, the conversion of the underlying type otherwise.</description></item>
    /// </list>
    /// undefined and null cannot be converted to a value type that is not nullable, except <see cref="bool"/>.
    /// </summary>
    /// <exception cref="JsException">The value cannot be converted (a TypeError or a RangeError), or a conversion of JavaScript threw an exception.</exception>
    /// <exception cref="NotSupportedException"><typeparamref name="T"/> is not one of the supported types, or it is <see cref="object"/> and the value cannot be converted (see <see cref="ToDotNet(JsValue)"/>).</exception>
    /// <exception cref="JsTerminationException">The conversion exceeded a limit, or the execution is canceled.</exception>
    public T ToDotNet<T>(JsValue value)
    {
        using var entry = EnterHostEntry();
        var converter = new JsToDotNetConverter(this, isArgument: false);
        return DotNetConversions.Convert<T>(ref converter, value);
    }

    /// <summary>
    /// Converts an argument of a function called by a script: a value that cannot be converted throws an error that the script
    /// can catch, whose exception has the exception of <see cref="ToDotNet(JsValue)"/> as its inner exception.
    /// </summary>
    internal T ConvertArgument<T>(ReadOnlySpan<JsValue> arguments, int index)
    {
        var converter = new JsToDotNetConverter(this, isArgument: true);
        return DotNetConversions.Convert<T>(ref converter, index < arguments.Length ? arguments[index] : JsValue.Undefined);
    }
}

/// <summary>Converts a JavaScript value, and the values it contains, to the closest .NET types (<see cref="JsEngine.ToDotNet(JsValue)"/>).</summary>
/// <param name="engine">The engine of the value.</param>
/// <param name="isArgument">Whether the value is an argument of a function called by a script, which gets the errors.</param>
internal struct JsToDotNetConverter(JsEngine engine, bool isArgument)
{
    private const int MaxInitialCapacity = 1024;

    // The value of the objects whose conversion is in progress: finding one again is a cycle
    private static readonly object InProgress = new();

    // The converted objects: an object that appears several times is converted once. Without it, the size of the result, and
    // the time to create it, could double with each level of the value
    private Dictionary<JsObject, object>? _converted;

    public object? Convert(JsValue value)
    {
        switch (value.Kind)
        {
            case JsValueKind.Undefined:
            case JsValueKind.Null:
                return null;
            case JsValueKind.Boolean:
                return value.AsBoolean();
            case JsValueKind.Number:
                return value.NumberValue;
            case JsValueKind.String:
                return value.AsString();
            case JsValueKind.BigInt:
                return value.AsBigInt();
            case JsValueKind.Symbol:
                throw CreateException(new NotSupportedException("A symbol cannot be converted to a .NET value"));
        }

        var obj = value.AsObject();
        if (obj.IsCallable)
            throw CreateException(new NotSupportedException("A function cannot be converted to a .NET value"));

        if (obj is JsDateObject date)
            return double.IsNaN(date.DateValue) ? null : DotNetConversions.ToDateTimeOffset(date.DateValue);

        if (obj is JsHostObject { Target: IJsExportable exportable })
            return exportable;

        // The conversion is recursive: a RangeError, which the scripts can catch, instead of an overflow of the stack
        if (!RuntimeHelpers.TryEnsureSufficientExecutionStack())
            ThrowHelper.ThrowRangeError("The value is nested too deeply to be converted to a .NET value");

        _converted ??= new Dictionary<JsObject, object>(ReferenceEqualityComparer.Instance);
        ref var converted = ref CollectionsMarshal.GetValueRefOrAddDefault(_converted, obj, out var exists);
        if (exists)
        {
            if (ReferenceEquals(converted, InProgress))
                throw CreateException(new InvalidOperationException("The value contains a cycle: it cannot be converted to a .NET value"));

            return converted;
        }

        converted = InProgress;
        object result = JsOperations.IsArray(value) ? ConvertArray(obj) : ConvertObject(obj);
        _converted[obj] = result;
        return result;
    }

    /// <summary>Converts the elements of an array.</summary>
    /// <param name="obj">The array.</param>
    /// <param name="elementType">The type of the elements, or null for the closest type of each element.</param>
    public List<object?> ConvertArray(JsObject obj, Type? elementType = null)
    {
        var length = GetArrayLength(obj);
        var list = new List<object?>(Math.Min(length, MaxInitialCapacity));
        for (var i = 0; i < length; i++)
        {
            engine.CountWork(1);
            var item = obj.Get(PropertyKey.FromInteger(i));
            list.Add(elementType is null ? Convert(item) : DotNetConversions.ConvertScalar(ref this, elementType, item));
        }

        return list;
    }

    private Dictionary<string, object?> ConvertObject(JsObject obj)
    {
        var dictionary = new Dictionary<string, object?>(StringComparer.Ordinal);
        AddProperties(obj, dictionary, valueType: null);
        return dictionary;
    }

    /// <summary>Adds the own enumerable properties of an object whose key is a string to a dictionary.</summary>
    /// <param name="obj">The object.</param>
    /// <param name="dictionary">The dictionary.</param>
    /// <param name="valueType">The type of the values, or null for the closest type of each value.</param>
    public void AddProperties(JsObject obj, IDictionary dictionary, Type? valueType)
    {
        foreach (var key in obj.OwnPropertyKeys())
        {
            engine.CountWork(1);
            if (key.IsSymbol || !obj.GetOwnProperty(key, out var descriptor) || !descriptor.Enumerable)
                continue;

            var value = obj.Get(key);
            dictionary[key.AsString()] = valueType is null ? Convert(value) : DotNetConversions.ConvertScalar(ref this, valueType, value);
        }
    }

    /// <summary>Gets the length of an array (or of a proxy of an array), once the limits allow the .NET collection of this length.</summary>
    private static int GetArrayLength(JsObject obj)
    {
        var length = JsOperations.LengthOfArrayLike(obj);
        if (length > Array.MaxLength)
            ThrowHelper.ThrowRangeError("The array is too long to be converted to a .NET value");

        JsEngine.EnsureCurrentCanAllocate(length * IntPtr.Size);
        return (int)length;
    }

    /// <summary>Gets the exception of a value that has no .NET value: the .NET exception, or a TypeError for the script that gave the value as an argument.</summary>
    private readonly Exception CreateException(Exception exception)
    {
        if (!isArgument || engine.CurrentRealm is not { } realm)
            return exception;

        return new JsException(realm.CreateError(ErrorType.TypeError, exception.Message), engine.GetCurrentLocation(), exception);
    }
}

/// <summary>The conversions of the JavaScript values to the .NET types of the typed functions.</summary>
internal static class DotNetConversions
{
    /// <summary>Checks that <see cref="Convert{T}"/> supports a type.</summary>
    public static void EnsureSupported<T>()
    {
        if (!IsScalar(typeof(T)) && !(TryGetCollectionElementType(typeof(T), out var elementType) && IsScalar(elementType)))
            throw new NotSupportedException($"The type '{typeof(T).FullName}' is not supported by the conversions of the JavaScript values");
    }

    /// <summary>Checks that <see cref="JsRealm.FromDotNet{T}(T)"/> can support the values of a type: the values of the collections are checked when they are converted.</summary>
    public static void EnsureResultSupported<T>()
    {
        var type = typeof(T);
        if (!IsScalar(type) && type != typeof(char) && type != typeof(char?) && type != typeof(JsonElement) && type != typeof(JsonElement?)
            && !typeof(JsObject).IsAssignableFrom(type) && !typeof(IEnumerable).IsAssignableFrom(type) && !typeof(JsonNode).IsAssignableFrom(type))
        {
            throw new NotSupportedException($"The type '{type.FullName}' cannot be converted to a JavaScript value");
        }
    }

    // The types that are not collections
    private static bool IsScalar(Type type)
    {
        if (Nullable.GetUnderlyingType(type) is { } underlyingType)
            type = underlyingType;

        return type == typeof(JsValue) || type == typeof(JsObject) || type == typeof(object) || type == typeof(string) || type == typeof(bool)
            || type == typeof(double) || type == typeof(float) || type == typeof(int) || type == typeof(long) || type == typeof(short) || type == typeof(byte)
            || type == typeof(sbyte) || type == typeof(ushort) || type == typeof(uint) || type == typeof(ulong) || type == typeof(decimal)
            || type == typeof(Half)
#if NET11_0_OR_GREATER
            || type == typeof(BFloat16) || type == typeof(Decimal32) || type == typeof(Decimal64) || type == typeof(Decimal128)
#endif
            || type == typeof(BigInteger) || type == typeof(DateTimeOffset) || type == typeof(DateTime) || type == typeof(Guid)
            || type.IsEnum || typeof(IJsExportable).IsAssignableFrom(type);
    }

    /// <summary>Gets the type of the elements of a T[], a List&lt;T&gt; or a Dictionary&lt;string, T&gt;.</summary>
    private static bool TryGetCollectionElementType(Type type, [NotNullWhen(true)] out Type? elementType)
    {
        elementType = null;
        if (type.IsSZArray)
        {
            elementType = type.GetElementType();
        }
        else if (type.IsGenericType)
        {
            var definition = type.GetGenericTypeDefinition();
            if (definition == typeof(List<>))
            {
                elementType = type.GenericTypeArguments[0];
            }
            else if (definition == typeof(Dictionary<,>) && type.GenericTypeArguments[0] == typeof(string))
            {
                elementType = type.GenericTypeArguments[1];
            }
        }

        return elementType is not null;
    }

    public static T Convert<T>(ref JsToDotNetConverter converter, JsValue value)
    {
        if (typeof(T) == typeof(JsValue))
            return (T)(object)value;
        if (typeof(T) == typeof(bool))
            return (T)(object)JsOperations.ToBoolean(value);
        if (typeof(T) == typeof(double))
            return (T)(object)ToNumber(value);
        if (typeof(T) == typeof(int))
            return (T)(object)(int)ToInteger(value, int.MinValue, int.MaxValue);

        if (typeof(T) == typeof(string))
            return value.IsNullOrUndefined ? default! : (T)(object)JsOperations.ToString(value);

        if (!typeof(T).IsValueType && TryGetCollectionElementType(typeof(T), out var elementType) && IsScalar(elementType))
            return ConvertCollection<T>(ref converter, elementType, value);

        return (T)ConvertScalar(ref converter, typeof(T), value)!;
    }

    /// <summary>Converts a value to a T[], a List&lt;T&gt; or a Dictionary&lt;string, T&gt;.</summary>
    private static T ConvertCollection<T>(ref JsToDotNetConverter converter, Type elementType, JsValue value)
    {
        if (value.IsNullOrUndefined)
            return default!;

        if (typeof(IDictionary).IsAssignableFrom(typeof(T)))
        {
            if (value.Cell is not JsObject obj)
                return ThrowHelper.ThrowTypeError<T>(JsOperations.DescribeForError(value) + " is not an object");

            var dictionary = CreateCollection<T>();
            converter.AddProperties(obj, (IDictionary)dictionary!, elementType);
            return dictionary;
        }

        if (!JsOperations.IsArray(value) && value.Cell is not JsTypedArray)
            return ThrowHelper.ThrowTypeError<T>(JsOperations.DescribeForError(value) + " is not an array");

        // The elements are converted before the array is created: a sparse array can have a huge length
        var items = converter.ConvertArray(value.AsObject(), elementType);
        IList list;
        if (typeof(T).IsSZArray)
        {
            list = Array.CreateInstanceFromArrayType(typeof(T), items.Count);
            for (var i = 0; i < items.Count; i++)
            {
                list[i] = items[i];
            }
        }
        else
        {
            list = (IList)CreateCollection<T>()!;
            foreach (var item in items)
            {
                list.Add(item);
            }
        }

        return (T)list;
    }

    [UnconditionalSuppressMessage("Trimming", "IL2091", Justification = "T is a List<T> or a Dictionary<string, T>: this class uses both constructors, so they are not trimmed")]
    private static T CreateCollection<T>() => Activator.CreateInstance<T>();

    /// <summary>Converts a value to a type that is not a collection.</summary>
    public static object? ConvertScalar(ref JsToDotNetConverter converter, Type type, JsValue value)
    {
        if (type == typeof(JsValue))
            return value;
        if (type == typeof(object))
            return converter.Convert(value);
        if (type == typeof(bool))
            return JsOperations.ToBoolean(value);

        // The reference types and the nullable value types: null for undefined and null
        if (type.IsValueType)
        {
            if (Nullable.GetUnderlyingType(type) is { } underlyingType)
            {
                if (value.IsNullOrUndefined)
                    return null;

                type = underlyingType;
            }

            return ConvertValueType(type, value);
        }

        if (value.IsNullOrUndefined)
            return null;
        if (type == typeof(string))
            return JsOperations.ToString(value);
        if (type == typeof(JsObject))
            return value.Cell as JsObject ?? ThrowHelper.ThrowTypeError<object>(JsOperations.DescribeForError(value) + " is not an object");
        if (typeof(IJsExportable).IsAssignableFrom(type))
            return value.Cell is JsHostObject { Target: { } target } && type.IsInstanceOfType(target) ? target : ThrowHelper.ThrowTypeError<object>(JsOperations.DescribeForError(value) + " is not a " + type.Name);

        throw new NotSupportedException($"The type '{type.FullName}' is not supported by the conversions of the JavaScript values");
    }

    private static object ConvertValueType(Type type, JsValue value)
    {
        if (type == typeof(bool))
            return JsOperations.ToBoolean(value);
        if (type == typeof(double))
            return ToNumber(value);
        if (type == typeof(float))
            return (float)ToNumber(value);
        if (type == typeof(int))
            return (int)ToInteger(value, int.MinValue, int.MaxValue);
        if (type == typeof(long))
            return value.Kind is JsValueKind.BigInt ? (long)ToInteger(value.AsBigInt(), long.MinValue, long.MaxValue) : (long)ToInteger(value, -MaxSafeInteger, MaxSafeInteger);
        if (type == typeof(short))
            return (short)ToInteger(value, short.MinValue, short.MaxValue);
        if (type == typeof(byte))
            return (byte)ToInteger(value, byte.MinValue, byte.MaxValue);
        if (type == typeof(sbyte))
            return (sbyte)ToInteger(value, sbyte.MinValue, sbyte.MaxValue);
        if (type == typeof(ushort))
            return (ushort)ToInteger(value, ushort.MinValue, ushort.MaxValue);
        if (type == typeof(uint))
            return (uint)ToInteger(value, uint.MinValue, uint.MaxValue);
        if (type == typeof(ulong))
            return value.Kind is JsValueKind.BigInt ? (ulong)ToInteger(value.AsBigInt(), ulong.MinValue, ulong.MaxValue) : (ulong)ToInteger(value, 0, MaxSafeInteger);
        if (type == typeof(decimal))
            return ToDecimal(ToNumber(value));

        // Like float, the floating-point types keep NaN and the infinities, and round the number to their precision
        if (type == typeof(Half))
            return (Half)ToNumber(value);
#if NET11_0_OR_GREATER
        if (type == typeof(BFloat16))
            return (BFloat16)ToNumber(value);
        if (type == typeof(Decimal32))
            return ParseShortestText<Decimal32>(ToNumber(value));
        if (type == typeof(Decimal64))
            return ParseShortestText<Decimal64>(ToNumber(value));
        if (type == typeof(Decimal128))
            return ParseShortestText<Decimal128>(ToNumber(value));
#endif

        if (type == typeof(BigInteger))
            return RequireValue(value) ? BigIntOperations.ToBigInt(value) : default;
        if (type == typeof(DateTimeOffset))
            return ToDate(value);
        if (type == typeof(DateTime))
            return ToDate(value).UtcDateTime;
        if (type == typeof(Guid))
            return value.Kind is JsValueKind.String && Guid.TryParse(value.AsString(), out var guid) ? guid : ThrowHelper.ThrowTypeError<object>(JsOperations.DescribeForError(value) + " is not a GUID");
        if (type.IsEnum)
            return ConvertEnum(type, value);

        throw new NotSupportedException($"The type '{type.FullName}' is not supported by the conversions of the JavaScript values");
    }

    // The name of a member, or its number: a number that is not the value of a member is accepted, as the casts of C# do (the
    // combinations of flags are such numbers)
    private static object ConvertEnum(Type type, JsValue value)
    {
        if (value.Kind is not JsValueKind.String)
            return Enum.ToObject(type, ConvertValueType(Enum.GetUnderlyingType(type), value));

        return Enum.TryParse(type, value.AsString(), ignoreCase: true, out var result)
            ? result
            : ThrowHelper.ThrowTypeError<object>(JsOperations.DescribeForError(value) + " is not a value of " + type.Name);
    }

    private static bool RequireValue(JsValue value)
    {
        if (value.IsNullOrUndefined)
            ThrowHelper.ThrowTypeError("A value is required: " + JsOperations.DescribeForError(value) + " cannot be converted");

        return true;
    }

    private static double ToNumber(JsValue value)
    {
        RequireValue(value);
        return JsOperations.ToNumber(value);
    }

    /// <summary>
    /// Converts a number to the decimal that has the digits that JavaScript shows (0.1 is 0.1m): the exact value of the
    /// number has up to 767 digits (0.1000000000000000055511151231...), and the cast of .NET keeps them, or rounds the number
    /// to 15 digits before .NET 11.
    /// </summary>
    private static decimal ToDecimal(double number)
    {
        if (Math.Truncate(number) == number && Math.Abs(number) <= MaxSafeInteger)
            return (long)number;

        // (double)decimal.MaxValue rounds up to 2^96, which is out of range
        if (double.IsFinite(number) && Math.Abs(number) < (double)decimal.MaxValue)
            return ParseShortestText<decimal>(number);

        return ThrowHelper.ThrowRangeError<decimal>("The number cannot be converted to a decimal");
    }

    /// <summary>Converts a number to a decimal type by its shortest text that gives the same number, without its insignificant digits.</summary>
    private static T ParseShortestText<T>(double number)
        where T : INumberBase<T>
    {
        // The shortest text of .NET 10 does not always give the same number (2^-25)
        var format = NumberFormatting.GetShortestRoundTripFormat(number);
        Span<char> buffer = stackalloc char[32];
        return number.TryFormat(buffer, out var length, format, CultureInfo.InvariantCulture)
            ? T.Parse(buffer[..length], NumberStyles.Float, CultureInfo.InvariantCulture)
            : T.Parse(number.ToString(format, CultureInfo.InvariantCulture), NumberStyles.Float, CultureInfo.InvariantCulture);
    }

    /// <summary>Converts a decimal to the nearest number.</summary>
    internal static double ToDouble(decimal value)
    {
#if NET11_0_OR_GREATER
        return (double)value;
#else
        // The cast does not always give the nearest number for a decimal of more than 15 digits
        Span<char> buffer = stackalloc char[32];
        return value.TryFormat(buffer, out var length, format: default, CultureInfo.InvariantCulture)
            ? double.Parse(buffer[..length], NumberStyles.Float, CultureInfo.InvariantCulture)
            : (double)value;
#endif
    }

    private const double MaxSafeInteger = 9007199254740991;

    private static double ToInteger(JsValue value, double min, double max)
    {
        var number = ToNumber(value);
        if (double.IsNaN(number) || Math.Truncate(number) != number)
            return ThrowHelper.ThrowTypeError<double>(NumberFormatting.ToString(number) + " is not an integer");

        if (number < min || number > max)
            return ThrowHelper.ThrowRangeError<double>(NumberFormatting.ToString(number) + " is out of range");

        return number;
    }

    private static BigInteger ToInteger(BigInteger value, BigInteger min, BigInteger max)
    {
        // The text of a huge BigInt is long to create
        if (value < min || value > max)
            return ThrowHelper.ThrowRangeError<BigInteger>("The BigInt is out of range");

        return value;
    }

    // A Date spans the years -271821 to 275760, a DateTimeOffset the years 1 to 9999
    internal static DateTimeOffset ToDateTimeOffset(double timeValue)
    {
        if (timeValue < MinDateTimeOffsetMilliseconds || timeValue > MaxDateTimeOffsetMilliseconds)
            return ThrowHelper.ThrowRangeError<DateTimeOffset>("The date is outside the range of DateTimeOffset");

        return DateTimeOffset.FromUnixTimeMilliseconds((long)timeValue);
    }

    private const double MinDateTimeOffsetMilliseconds = -62135596800000; // DateTimeOffset.MinValue
    private const double MaxDateTimeOffsetMilliseconds = 253402300799999; // DateTimeOffset.MaxValue

    private static DateTimeOffset ToDate(JsValue value)
    {
        if (value.Cell is JsDateObject date && !double.IsNaN(date.DateValue))
            return ToDateTimeOffset(date.DateValue);

        return ThrowHelper.ThrowTypeError<DateTimeOffset>(JsOperations.DescribeForError(value) + " is not a valid Date");
    }
}

/// <summary>
/// Reads the dictionaries that only implement the generic interfaces, whose values have a type that is not known: the other
/// ones implement <see cref="IDictionary"/>.
/// </summary>
internal abstract class DictionaryReader
{
    private static readonly ConditionalWeakTable<Type, StrongBox<DictionaryReader?>> Readers = [];

    /// <summary>Gets the reader of a type that implements <see cref="IReadOnlyDictionary{TKey, TValue}"/> or <see cref="IDictionary{TKey, TValue}"/> with string keys, or null for another type.</summary>
    public static DictionaryReader? Get(Type type) => Readers.GetValue(type, static type => new StrongBox<DictionaryReader?>(Create(type))).Value;

    /// <summary>Gets the entries of a dictionary.</summary>
    public abstract IEnumerable<KeyValuePair<string, object?>> Read(IEnumerable dictionary);

    [UnconditionalSuppressMessage("Trimming", "IL2070", Justification = "The interfaces of an object that the application uses as a dictionary are kept: the linker only removes the interfaces that nothing uses")]
    private static DictionaryReader? Create(Type type)
    {
        foreach (var interfaceType in type.GetInterfaces())
        {
            if (!interfaceType.IsGenericType)
                continue;

            var definition = interfaceType.GetGenericTypeDefinition();
            if ((definition == typeof(IReadOnlyDictionary<,>) || definition == typeof(IDictionary<,>)) && interfaceType.GenericTypeArguments is [var keyType, var valueType] && keyType == typeof(string))
                return CreateReader(valueType);
        }

        return null;
    }

    private static DictionaryReader CreateReader(Type valueType)
    {
        // Native AOT cannot create the reader of any type: the common ones are compiled
        if (valueType == typeof(string))
            return new Reader<string>();
        if (valueType == typeof(int))
            return new Reader<int>();
        if (valueType == typeof(long))
            return new Reader<long>();
        if (valueType == typeof(double))
            return new Reader<double>();
        if (valueType == typeof(decimal))
            return new Reader<decimal>();
        if (valueType == typeof(bool))
            return new Reader<bool>();
        if (valueType == typeof(DateTime))
            return new Reader<DateTime>();
        if (valueType == typeof(DateTimeOffset))
            return new Reader<DateTimeOffset>();
        if (valueType == typeof(Guid))
            return new Reader<Guid>();
        if (valueType == typeof(JsValue))
            return new Reader<JsValue>();
        if (RuntimeFeature.IsDynamicCodeSupported)
            return (DictionaryReader)Activator.CreateInstance(typeof(Reader<>).MakeGenericType(valueType))!;

        throw new NotSupportedException($"A dictionary of values of type '{valueType.FullName}' cannot be converted to a JavaScript value with Native AOT: convert it to a Dictionary<string, object?>");
    }

    private sealed class Reader<T> : DictionaryReader
    {
        public override IEnumerable<KeyValuePair<string, object?>> Read(IEnumerable dictionary)
        {
            foreach (var (key, value) in (IEnumerable<KeyValuePair<string, T>>)dictionary)
            {
                yield return new KeyValuePair<string, object?>(key, value);
            }
        }
    }
}
