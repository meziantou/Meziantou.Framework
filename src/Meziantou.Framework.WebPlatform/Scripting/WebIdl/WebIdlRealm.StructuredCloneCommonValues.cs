using System.Globalization;
using Meziantou.Framework.WebPlatform.Dom;

namespace Meziantou.Framework.WebPlatform.Scripting;

// The structured serialization of the common values (primitives, ordinary objects, arrays and dates) without the script of
// WebIdlRealm.StructuredClone.cs, which creates several objects per property
public sealed partial class WebIdlRealm<TAdapter, TValue>
{
    /// <summary>The number of properties between two checks of the limits of the running script.</summary>
    private const int CommonValueInterruptInterval = 256;

    /// <summary>The capacity above which the collections of a serialization are not kept for the next one.</summary>
    private const int MaxRetainedCommonObjects = 1024;

    // The collections of TrySerializeCommonValue, which does not run code of the page: it is not reentrant
    private Dictionary<TValue, SerializedCommonObject>? _commonObjects;
    private Stack<(TValue Source, SerializedProperties Node)>? _pendingCommonObjects;
    private TValue? _weakMapHas;

    /// <summary>
    /// Serializes a value made of common values only. Returns false for another value: an object of another kind (e.g. a map or a
    /// proxy), a value that cannot be cloned, or an object with an accessor property. No code of the page runs, so the script can
    /// then serialize the value from the start: the getters, the traps and the exceptions are the ones of the script.
    /// </summary>
    private bool TrySerializeCommonValue(TValue value, out object? result)
    {
        if (!Adapter.IsObject(value))
            return TryConvertPrimitive(value, out result);

        var objects = _commonObjects ??= new(ReferenceEqualityComparer.Instance);
        var pending = _pendingCommonObjects ??= new();
        try
        {
            if (!TryCreateCommonObject(value, out result))
                return false;

            var remaining = CommonValueInterruptInterval;
            while (pending.TryPop(out var item))
            {
                if (!TrySerializeProperties(item.Source, item.Node, ref remaining))
                    return false;
            }

            return true;
        }
        finally
        {
            if (objects.Capacity > MaxRetainedCommonObjects || pending.Capacity > MaxRetainedCommonObjects)
            {
                _commonObjects = null;
                _pendingCommonObjects = null;
            }
            else
            {
                objects.Clear();
                pending.Clear();
            }
        }
    }

    /// <summary>Serializes the own enumerable properties whose key is a string (https://tc39.es/ecma262/#sec-enumerableownproperties).</summary>
    private bool TrySerializeProperties(TValue source, SerializedProperties node, ref int remaining)
    {
        var adapter = Adapter;
        var keys = adapter.OwnKeys(source);
        if (keys.Count == 0)
        {
            node.Names = [];
            return true;
        }

        var names = new string[keys.Count];
        var values = new object?[keys.Count];
        var count = 0;
        for (var i = 0; i < keys.Count; i++)
        {
            if (--remaining == 0)
            {
                remaining = CommonValueInterruptInterval;
                RunningScript.InterruptCheck?.Invoke();
            }

            var key = keys[i];
            if (!adapter.IsString(key) || !adapter.GetOwnProperty(source, key, out var descriptor) || !descriptor.Enumerable)
                continue;

            if (descriptor.Value is not { } propertyValue)
                return false;

            if (adapter.IsObject(propertyValue) ? !TryCreateCommonObject(propertyValue, out var value) : !TryConvertPrimitive(propertyValue, out value))
                return false;

            names[count] = adapter.AsString(key);
            values[count] = value;
            count++;
        }

        if (count != keys.Count)
        {
            Array.Resize(ref values, count);
        }

        node.Values = values;
        if (node.IsArray)
        {
            node.Length = (uint)adapter.ToNumber(adapter.Get(source, Key("length")));

            // The indexes come first, in ascending order: when the last of the "length" properties is the last index, the
            // properties are all the elements
            if (count == node.Length && (count == 0 || string.Equals(names[count - 1], (count - 1).ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal)))
                return true;
        }

        if (count != keys.Count)
        {
            Array.Resize(ref names, count);
        }

        node.Names = names;
        return true;
    }

    /// <summary>Creates the node of an object, or returns the one of an object already met. The properties are serialized later.</summary>
    private bool TryCreateCommonObject(TValue value, out object? result)
    {
        var objects = _commonObjects!;
        if (objects.TryGetValue(value, out var node))
        {
            node.IsShared = true;
            result = node;
            return true;
        }

        result = null;
        if (Unwrap(value) is not null)
            return false;

        if (Adapter.IsArray(value) || (Adapter.IsOrdinaryObject(value) is true && !IsScriptPlatformObject(value)))
        {
            var properties = new SerializedProperties(Adapter.IsArray(value));
            _pendingCommonObjects!.Push((value, properties));
            node = properties;
        }
        else if (Adapter.IsDate(value))
        {
            node = new SerializedDate(Adapter.AsDate(value));
        }
        else
        {
            return false;
        }

        objects.Add(value, node);
        result = node;
        return true;
    }

    /// <summary>Whether an ordinary object is a platform object implemented in JavaScript (e.g. a stream, a request or a CryptoKey).</summary>
    private bool IsScriptPlatformObject(TValue value)
    {
        // The maps are created with their first objects, or by the script of the structured clone
        return IsIn(Agent.StreamInternals) || IsIn(Agent.FetchInternals) || IsIn(Agent.ObservableInternals) || IsIn(Agent.CryptoInternals);

        bool IsIn(TValue? map) => map is not null && Adapter.ToBoolean(Adapter.Call(_weakMapHas ??= GetIntrinsic("weakMapHas"), map, [value]));
    }

    private bool TryConvertPrimitive(TValue value, out object? result)
    {
        // The values of an adapter can be the .NET values: they are not boxed again
        if (Adapter.IsString(value))
        {
            result = Adapter.AsString(value);
        }
        else if (Adapter.IsNumber(value))
        {
            result = (object)value is double ? value : Adapter.AsNumber(value);
        }
        else if (Adapter.IsUndefined(value))
        {
            result = UndefinedValue.Instance;
        }
        else if (Adapter.IsNull(value))
        {
            result = null;
        }
        else if (Adapter.IsBoolean(value))
        {
            result = (object)value is bool ? value : Adapter.AsBoolean(value);
        }
        else if (Adapter.IsBigInt(value))
        {
            result = Adapter.ToBigInt(value);
        }
        else
        {
            result = null;
            return false;
        }

        return true;
    }

    /// <summary>
    /// Deserializes a common value in this realm. No code of the page runs: the properties are defined, not set. The objects are
    /// created empty, then filled in any order, so a value nested deeply does not need a deep call stack.
    /// </summary>
    private TValue DeserializeCommonValue(object? root)
    {
        if (SerializedCommonObject.IsPrimitive(root))
            return ConvertCommonPrimitive(root);

        if (Adapter.IsCurrentRealm(EngineRealm))
            return DeserializeCommonObject(root);

        return Adapter.RunInRealm(EngineRealm, () => DeserializeCommonObject(root));
    }

    private TValue DeserializeCommonObject(object root)
    {
        var adapter = Adapter;
        Dictionary<object, TValue>? sharedObjects = null;
        var pending = new Stack<(SerializedProperties Node, TValue Object)>();
        var remaining = CommonValueInterruptInterval;
        var result = Create(root);
        while (pending.TryPop(out var item))
        {
            var (node, obj) = item;
            for (var i = 0; i < node.Values.Length; i++)
            {
                var value = node.Values[i];
                TValue key;
                if (node.Names is { } names)
                {
                    key = adapter.FromString(names[i]);
                }
                else if (value is SerializedCommonObject)
                {
                    key = adapter.FromNumber(i);
                }
                else
                {
                    // The primitives of the elements are in the array since its creation
                    continue;
                }

                CheckLimits();
                adapter.DefineOwnProperty(obj, key, JsPropertyDescriptor<TValue>.Data(Create(value), writable: true, enumerable: true, configurable: true));
            }
        }

        return result;

        TValue Create(object? value)
        {
            if (SerializedCommonObject.IsPrimitive(value))
                return ConvertCommonPrimitive(value);

            if (value is not SerializedCommonObject node)
                throw new DomException("The value could not be deserialized", "DataCloneError");

            if (node.IsShared && sharedObjects is not null && sharedObjects.TryGetValue(node, out var existing))
                return existing;

            TValue created;
            switch (node)
            {
                case SerializedDate date:
                    created = adapter.CreateDate(date.TimeValue);
                    break;
                case SerializedProperties { IsArray: false } properties:
                    created = adapter.CreateObject(ObjectPrototype);
                    pending.Push((properties, created));
                    break;
                case SerializedProperties { Names: null } elements:
                    created = CreateElements(elements);
                    break;
                default:
                    var array = (SerializedProperties)node;
                    created = adapter.CreateArray([]);
                    adapter.DefineOwnProperty(created, Key("length"), JsPropertyDescriptor<TValue>.Create(adapter.FromNumber(array.Length), getter: null, setter: null, JsPropertyFlags.HasValue));
                    pending.Push((array, created));
                    break;
            }

            if (node.IsShared)
            {
                sharedObjects ??= new(ReferenceEqualityComparer.Instance);
                sharedObjects.Add(node, created);
            }

            return created;
        }

        // The elements that are objects are undefined until the array is filled
        TValue CreateElements(SerializedProperties node)
        {
            var hasObjects = false;
            var items = node.Values.Length == 0 ? [] : new TValue[node.Values.Length];
            for (var i = 0; i < items.Length; i++)
            {
                CheckLimits();
                if (SerializedCommonObject.IsPrimitive(node.Values[i]))
                {
                    items[i] = ConvertCommonPrimitive(node.Values[i]);
                }
                else
                {
                    items[i] = adapter.Undefined;
                    hasObjects = true;
                }
            }

            var array = adapter.CreateArray(items);
            if (hasObjects)
            {
                pending.Push((node, array));
            }

            return array;
        }

        void CheckLimits()
        {
            if (--remaining == 0)
            {
                remaining = CommonValueInterruptInterval;
                RunningScript.InterruptCheck?.Invoke();
            }
        }
    }

    private TValue ConvertCommonPrimitive(object? value) => value switch
    {
        null => Adapter.Null,
        UndefinedValue => Adapter.Undefined,
        string text => Adapter.FromString(text),
        double number => value is TValue sameNumber && Adapter.IsNumber(sameNumber) ? sameNumber : Adapter.FromNumber(number),
        bool boolean => value is TValue sameBoolean && Adapter.IsBoolean(sameBoolean) ? sameBoolean : Adapter.FromBoolean(boolean),
        _ => Adapter.FromBigInt((System.Numerics.BigInteger)value),
    };
}
