namespace Meziantou.Framework.JavaScriptEngine;

/// <summary>The kind of the result of EnumerableOwnProperties.</summary>
internal enum EnumerableOwnPropertiesKind
{
    Key,
    Value,
    KeyValue,
}

/// <summary>The integrity levels of SetIntegrityLevel and TestIntegrityLevel.</summary>
internal enum IntegrityLevel
{
    Sealed,
    Frozen,
}

/// <summary>
/// The abstract operations on property descriptors and on the properties of objects shared by the built-ins and the
/// compiler: FromPropertyDescriptor, ToPropertyDescriptor, CompletePropertyDescriptor, SetIntegrityLevel,
/// TestIntegrityLevel, EnumerableOwnProperties, CreateListFromArrayLike, CopyDataProperties...
/// </summary>
internal static class PropertyOperations
{
    /// <summary>
    /// The maximum number of elements of a list created by CreateListFromArrayLike (the arguments of a call): the limit of
    /// SpiderMonkey (ARGS_LENGTH_MAX), the largest of the browsers. V8 and JavaScriptCore throw a RangeError for fewer.
    /// </summary>
    public const int MaxArgumentListLength = 500_000;

    /// <summary>
    /// The maximum number of elements of a list of property keys created by CreateListFromArrayLike (the result of the
    /// ownKeys trap of a proxy): the browsers have no such limit for the keys, so it only bounds the size of the list.
    /// </summary>
    public const int MaxPropertyKeyListLength = 1 << 24;

    private static readonly PropertyKey ValueKey = new("value");
    private static readonly PropertyKey WritableKey = new("writable");
    private static readonly PropertyKey GetKey = new("get");
    private static readonly PropertyKey SetKey = new("set");
    private static readonly PropertyKey EnumerableKey = new("enumerable");
    private static readonly PropertyKey ConfigurableKey = new("configurable");

    /// <summary>FromPropertyDescriptor(Desc): an ordinary object of the realm with the fields of the descriptor.</summary>
    public static JsObject FromPropertyDescriptor(JsRealm realm, in PropertyDescriptor descriptor)
    {
        var obj = new JsObject(realm.Intrinsics.ObjectPrototype);
        if (descriptor.HasValue)
        {
            obj.SetOwnSlot(ValueKey, descriptor.Value, PropertyFlags.Default);
        }

        if (descriptor.HasWritable)
        {
            obj.SetOwnSlot(WritableKey, descriptor.Writable, PropertyFlags.Default);
        }

        if (descriptor.HasGet)
        {
            obj.SetOwnSlot(GetKey, descriptor.Get, PropertyFlags.Default);
        }

        if (descriptor.HasSet)
        {
            obj.SetOwnSlot(SetKey, descriptor.Set, PropertyFlags.Default);
        }

        if (descriptor.HasEnumerable)
        {
            obj.SetOwnSlot(EnumerableKey, descriptor.Enumerable, PropertyFlags.Default);
        }

        if (descriptor.HasConfigurable)
        {
            obj.SetOwnSlot(ConfigurableKey, descriptor.Configurable, PropertyFlags.Default);
        }

        return obj;
    }

    /// <summary>FromPropertyDescriptor(Desc) of an optional descriptor: undefined when there is no descriptor.</summary>
    public static JsValue FromPropertyDescriptor(JsRealm realm, bool hasDescriptor, in PropertyDescriptor descriptor)
    {
        if (!hasDescriptor)
            return JsValue.Undefined;

        return FromPropertyDescriptor(realm, descriptor);
    }

    /// <summary>ToPropertyDescriptor(Obj)</summary>
    public static PropertyDescriptor ToPropertyDescriptor(JsValue value)
    {
        if (value.Cell is not JsObject obj)
            return ThrowHelper.ThrowTypeError<PropertyDescriptor>($"Property description must be an object: {JsOperations.DescribeForError(value)}");

        var descriptor = default(PropertyDescriptor);
        if (obj.HasProperty(EnumerableKey))
        {
            descriptor.Fields |= DescriptorFields.Enumerable;
            if (JsOperations.ToBoolean(obj.Get(EnumerableKey)))
            {
                descriptor.Flags |= PropertyFlags.Enumerable;
            }
        }

        if (obj.HasProperty(ConfigurableKey))
        {
            descriptor.Fields |= DescriptorFields.Configurable;
            if (JsOperations.ToBoolean(obj.Get(ConfigurableKey)))
            {
                descriptor.Flags |= PropertyFlags.Configurable;
            }
        }

        if (obj.HasProperty(ValueKey))
        {
            descriptor.Fields |= DescriptorFields.Value;
            descriptor.Value = obj.Get(ValueKey);
        }

        if (obj.HasProperty(WritableKey))
        {
            descriptor.Fields |= DescriptorFields.Writable;
            if (JsOperations.ToBoolean(obj.Get(WritableKey)))
            {
                descriptor.Flags |= PropertyFlags.Writable;
            }
        }

        if (obj.HasProperty(GetKey))
        {
            var getter = obj.Get(GetKey);
            if (!getter.IsUndefined && !getter.IsCallable)
                return ThrowHelper.ThrowTypeError<PropertyDescriptor>($"Getter must be a function: {JsOperations.DescribeForError(getter)}");

            descriptor.Fields |= DescriptorFields.Get;
            descriptor.Get = getter;
        }

        if (obj.HasProperty(SetKey))
        {
            var setter = obj.Get(SetKey);
            if (!setter.IsUndefined && !setter.IsCallable)
                return ThrowHelper.ThrowTypeError<PropertyDescriptor>($"Setter must be a function: {JsOperations.DescribeForError(setter)}");

            descriptor.Fields |= DescriptorFields.Set;
            descriptor.Set = setter;
        }

        if (descriptor.IsAccessorDescriptor && descriptor.IsDataDescriptor)
            return ThrowHelper.ThrowTypeError<PropertyDescriptor>("Invalid property descriptor. Cannot both specify accessors and a value or writable attribute");

        return descriptor;
    }

    /// <summary>CompletePropertyDescriptor(Desc): adds the default values of the absent fields.</summary>
    public static void CompletePropertyDescriptor(ref PropertyDescriptor descriptor)
    {
        if (descriptor.IsGenericDescriptor || descriptor.IsDataDescriptor)
        {
            if (!descriptor.HasValue)
            {
                descriptor.Value = JsValue.Undefined;
            }

            if (!descriptor.HasWritable)
            {
                descriptor.Flags &= ~PropertyFlags.Writable;
            }

            descriptor.Fields |= DescriptorFields.Data;
        }
        else
        {
            if (!descriptor.HasGet)
            {
                descriptor.Get = JsValue.Undefined;
            }

            if (!descriptor.HasSet)
            {
                descriptor.Set = JsValue.Undefined;
            }

            descriptor.Fields |= DescriptorFields.Accessor;
        }

        if (!descriptor.HasEnumerable)
        {
            descriptor.Flags &= ~PropertyFlags.Enumerable;
        }

        if (!descriptor.HasConfigurable)
        {
            descriptor.Flags &= ~PropertyFlags.Configurable;
        }

        descriptor.Fields |= DescriptorFields.Enumerable | DescriptorFields.Configurable;
    }

    /// <summary>IsCompatiblePropertyDescriptor(Extensible, Desc, Current)</summary>
    public static bool IsCompatiblePropertyDescriptor(bool extensible, in PropertyDescriptor descriptor, bool hasCurrent, in PropertyDescriptor current)
    {
        return JsObject.ValidateAndApplyPropertyDescriptor(obj: null, default, extensible, descriptor, hasCurrent, current);
    }

    /// <summary>SetIntegrityLevel(O, level)</summary>
    public static bool SetIntegrityLevel(JsObject obj, IntegrityLevel level)
    {
        if (!obj.PreventExtensions())
            return false;

        if (obj.TrySetShapeIntegrityLevel(level == IntegrityLevel.Frozen))
            return true;

        var keys = obj.OwnPropertyKeys();
        if (level == IntegrityLevel.Sealed)
        {
            var descriptor = new PropertyDescriptor { Fields = DescriptorFields.Configurable };
            foreach (var key in keys)
            {
                JsEngine.CountCurrentWork(1);
                obj.DefinePropertyOrThrow(key, descriptor);
            }
        }
        else
        {
            var accessorDescriptor = new PropertyDescriptor { Fields = DescriptorFields.Configurable };
            var dataDescriptor = new PropertyDescriptor { Fields = DescriptorFields.Configurable | DescriptorFields.Writable };
            foreach (var key in keys)
            {
                JsEngine.CountCurrentWork(1);
                if (obj.GetOwnProperty(key, out var current))
                {
                    obj.DefinePropertyOrThrow(key, current.IsAccessorDescriptor ? accessorDescriptor : dataDescriptor);
                }
            }
        }

        return true;
    }

    /// <summary>TestIntegrityLevel(O, level)</summary>
    public static bool TestIntegrityLevel(JsObject obj, IntegrityLevel level)
    {
        if (obj.IsExtensible())
            return false;

        // The accessors do not have the Writable attribute
        if (obj.GetOrdinaryShapeForEnumeration() is { } shape)
            return shape.HasNoFlag(level == IntegrityLevel.Frozen ? PropertyFlags.Configurable | PropertyFlags.Writable : PropertyFlags.Configurable);

        foreach (var key in obj.OwnPropertyKeys())
        {
            JsEngine.CountCurrentWork(1);
            if (obj.GetOwnProperty(key, out var current))
            {
                if (current.Configurable)
                    return false;

                if (level == IntegrityLevel.Frozen && current.IsDataDescriptor && current.Writable)
                    return false;
            }
        }

        return true;
    }

    /// <summary>
    /// EnumerableOwnProperties(O, kind) in a new array, when no code can run: an ordinary object whose own properties are
    /// all in its shape (<see cref="JsObject.GetOrdinaryShapeForEnumeration"/>) and, for the values, are all data
    /// properties. The keys are the strings cached by the shape. Null when the general algorithm must be used.
    /// </summary>
    public static JsArray? TryCreateEnumerableOwnPropertiesArray(JsRealm realm, JsObject obj, EnumerableOwnPropertiesKind kind)
    {
        if (obj.GetOrdinaryShapeForEnumeration() is not { } shape || shape.Count > Shape.MaxPropertyCount)
            return null;

        var count = shape.Count;
        if (kind != EnumerableOwnPropertiesKind.Key)
        {
            for (var i = 0; i < count; i++)
            {
                if ((shape.GetFlags(i) & (PropertyFlags.Accessor | PropertyFlags.Lazy)) != 0)
                    return null;
            }
        }

        JsEngine.CountCurrentWork(count);

        // Most objects have a few properties: a large buffer takes longer to clear than the rest of the work
        return count <= SmallShapePropertyCount
            ? CreateEnumerableOwnPropertiesArrayOfSmallShape(realm, obj, shape, kind)
            : CreateEnumerableOwnPropertiesArrayOfLargeShape(realm, obj, shape, kind);
    }

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private static JsArray CreateEnumerableOwnPropertiesArrayOfSmallShape(JsRealm realm, JsObject obj, Shape shape, EnumerableOwnPropertiesKind kind)
    {
        var buffer = new SmallShapePropertyValues();
        return CreateEnumerableOwnPropertiesArray(realm, obj, shape, kind, buffer);
    }

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private static JsArray CreateEnumerableOwnPropertiesArrayOfLargeShape(JsRealm realm, JsObject obj, Shape shape, EnumerableOwnPropertiesKind kind)
    {
        var buffer = new ShapePropertyValues();
        return CreateEnumerableOwnPropertiesArray(realm, obj, shape, kind, buffer);
    }

    private static JsArray CreateEnumerableOwnPropertiesArray(JsRealm realm, JsObject obj, Shape shape, EnumerableOwnPropertiesKind kind, Span<JsValue> values)
    {
        var count = shape.Count;
        var length = 0;
        for (var i = 0; i < count; i++)
        {
            if (shape.GetKey(i).IsSymbol || (shape.GetFlags(i) & PropertyFlags.Enumerable) == 0)
                continue;

            values[length++] = kind switch
            {
                EnumerableOwnPropertiesKind.Key => new JsValue(shape.GetKeyString(i)),
                EnumerableOwnPropertiesKind.Value => obj.GetValueForCache(i, inTable: false),
                _ => JsArray.Create(JsEngine.Current!.CurrentRealm!, [new JsValue(shape.GetKeyString(i)), obj.GetValueForCache(i, inTable: false)]),
            };
        }

        return JsArray.Create(realm, values[..length]);
    }

    private const int SmallShapePropertyCount = 8;

    /// <summary>A buffer of the values of the properties of a shape that has a few of them.</summary>
    [System.Runtime.CompilerServices.InlineArray(SmallShapePropertyCount)]
    private struct SmallShapePropertyValues
    {
        private JsValue _value;
    }

    /// <summary>A buffer of the values of the properties of a shape (at most <see cref="Shape.MaxPropertyCount"/>).</summary>
    [System.Runtime.CompilerServices.InlineArray(Shape.MaxPropertyCount)]
    private struct ShapePropertyValues
    {
        private JsValue _value;
    }

    /// <summary>EnumerableOwnProperties(O, kind): the keys, values or [key, value] entries of the enumerable own string-keyed properties.</summary>
    public static List<JsValue> EnumerableOwnProperties(JsObject obj, EnumerableOwnPropertiesKind kind)
    {
        var ownKeys = obj.OwnPropertyKeys();
        JsEngine.EnsureCurrentCanAllocate((long)ownKeys.Count * System.Runtime.CompilerServices.Unsafe.SizeOf<JsValue>());
        var properties = new List<JsValue>(ownKeys.Count);
        foreach (var key in ownKeys)
        {
            JsEngine.CountCurrentWork(1);
            if (key.IsSymbol)
                continue;

            if (!obj.GetOwnProperty(key, out var descriptor) || !descriptor.Enumerable)
                continue;

            if (kind == EnumerableOwnPropertiesKind.Key)
            {
                properties.Add(key.ToJsValue());
                continue;
            }

            var value = obj.Get(key);
            if (kind == EnumerableOwnPropertiesKind.Value)
            {
                properties.Add(value);
            }
            else
            {
                var realm = JsEngine.Current!.CurrentRealm!;
                properties.Add(JsArray.Create(realm, [key.ToJsValue(), value]));
            }
        }

        return properties;
    }

    /// <summary>CreateListFromArrayLike(obj): the elements of an array-like object.</summary>
    public static JsValue[] CreateListFromArrayLike(JsValue value)
    {
        if (value.Cell is not JsObject obj)
            return ThrowHelper.ThrowTypeError<JsValue[]>("CreateListFromArrayLike called on non-object");

        var length = GetListLength(obj, MaxArgumentListLength, "Too many arguments in function call");
        if (length == 0)
            return [];

        var list = new JsValue[length];
        ReadListElements(obj, list);
        return list;
    }

    /// <summary>
    /// CreateListFromArrayLike(obj), in <paramref name="buffer"/> when it is large enough, else in a new array: for the
    /// arguments of a call, which cannot outlive the buffer.
    /// </summary>
    public static ReadOnlySpan<JsValue> CreateListFromArrayLike(JsValue value, Span<JsValue> buffer)
    {
        if (value.Cell is not JsObject obj)
            return ThrowHelper.ThrowTypeError<JsValue[]>("CreateListFromArrayLike called on non-object");

        var length = GetListLength(obj, MaxArgumentListLength, "Too many arguments in function call");
        var list = length <= buffer.Length ? buffer[..length] : new JsValue[length];
        ReadListElements(obj, list);
        return list;
    }

    private static void ReadListElements(JsObject obj, Span<JsValue> list)
    {
        // An own dense element is the result of [[Get]] (no code runs): an array, an arguments object of a strict function...
        // The reads count as work: the limits of the script can stop a long list of the properties of a sparse object
        for (var i = 0; i < list.Length; i++)
        {
            list[i] = ArrayOperations.GetElement(obj, i);
        }
    }

    /// <summary>CreateListFromArrayLike(obj, property-key): the elements of an array-like object, which must be strings or symbols.</summary>
    public static List<PropertyKey> CreateListOfPropertyKeysFromArrayLike(JsValue value)
    {
        if (value.Cell is not JsObject obj)
            return ThrowHelper.ThrowTypeError<List<PropertyKey>>("CreateListFromArrayLike called on non-object");

        var length = GetListLength(obj, MaxPropertyKeyListLength, "Too many property keys");
        var list = new List<PropertyKey>(length);
        for (var i = 0; i < length; i++)
        {
            var element = ArrayOperations.GetElement(obj, i);
            switch (element.Cell)
            {
                case JsString str:
                    list.Add(new PropertyKey(str.ToString()));
                    break;
                case JsSymbol symbol:
                    list.Add(new PropertyKey(symbol));
                    break;
                default:
                    return ThrowHelper.ThrowTypeError<List<PropertyKey>>($"{JsOperations.DescribeForError(element)} is not a valid property name");
            }
        }

        return list;
    }

    private static int GetListLength(JsObject obj, int maxLength, string message)
    {
        var length = JsOperations.LengthOfArrayLike(obj);
        if (length > maxLength)
        {
            ThrowHelper.ThrowRangeError(message);
        }

        return (int)length;
    }

    /// <summary>CopyDataProperties(target, source, excludedItems): copies the enumerable own properties (object spread and rest).</summary>
    public static void CopyDataProperties(JsObject target, JsValue source, ReadOnlySpan<PropertyKey> excludedKeys = default)
    {
        if (source.IsNullOrUndefined)
            return;

        CopyEnumerableOwnProperties(target, JsOperations.ToObject(source), excludedKeys, useSet: false);
    }

    /// <summary>
    /// Copies the enumerable own properties of <paramref name="from"/>, in the order of its [[OwnPropertyKeys]], except
    /// <paramref name="excludedKeys"/>: with [[Set]] (Object.assign, <paramref name="useSet"/>) or CreateDataPropertyOrThrow
    /// (CopyDataProperties).
    /// </summary>
    /// <remarks>
    /// The keys of an ordinary object whose own properties are all in its shape are the keys of the shape (the strings,
    /// then the symbols): no list is built. While the object still has this shape when a key is visited, the value of a
    /// data property is the value of its slot ([[GetOwnProperty]] and [[Get]] run no code). A setter of the target or a
    /// getter of the source may change the source: the shape is checked again for each key, and from the key where it
    /// changed, as for an accessor or a lazy property, [[GetOwnProperty]] and [[Get]] are used.
    /// </remarks>
    public static void CopyEnumerableOwnProperties(JsObject target, JsObject from, ReadOnlySpan<PropertyKey> excludedKeys, bool useSet)
    {
        if (from.GetOrdinaryShapeForEnumeration() is { } shape)
        {
            var count = shape.Count;
            JsEngine.CountCurrentLongWork(count);
            var hasSymbols = false;
            for (var i = 0; i < count; i++)
            {
                if (shape.GetKey(i).IsSymbol)
                {
                    hasSymbols = true;
                }
                else
                {
                    CopyShapeProperty(target, from, shape, i, excludedKeys, useSet);
                }
            }

            if (hasSymbols)
            {
                for (var i = 0; i < count; i++)
                {
                    if (shape.GetKey(i).IsSymbol)
                    {
                        CopyShapeProperty(target, from, shape, i, excludedKeys, useSet);
                    }
                }
            }

            return;
        }

        foreach (var key in from.OwnPropertyKeys())
        {
            JsEngine.CountCurrentWork(1 + (excludedKeys.Length / 16));
            if (excludedKeys.Contains(key))
                continue;

            if (from.GetOwnProperty(key, out var descriptor) && descriptor.Enumerable)
            {
                CopyProperty(target, key, from.Get(key), useSet);
            }
        }
    }

    private static void CopyShapeProperty(JsObject target, JsObject from, Shape shape, int slot, ReadOnlySpan<PropertyKey> excludedKeys, bool useSet)
    {
        var key = shape.GetKey(slot);
        if (excludedKeys.Contains(key))
            return;

        JsValue value;
        var flags = shape.GetFlags(slot);
        var hasShape = ReferenceEquals(from.Map, shape);
        if (hasShape && (flags & PropertyFlags.Enumerable) == 0)
            return;

        if (hasShape && (flags & (PropertyFlags.Accessor | PropertyFlags.Lazy)) == 0)
        {
            value = from.GetValueForCache(slot, inTable: false);
        }
        else
        {
            if (!from.GetOwnProperty(key, out var descriptor) || !descriptor.Enumerable)
                return;

            value = from.Get(key);
        }

        CopyProperty(target, key, value, useSet);
    }

    private static void CopyProperty(JsObject target, in PropertyKey key, JsValue value, bool useSet)
    {
        if (useSet)
        {
            target.Set(key, value, throwOnFailure: true);
        }
        else
        {
            target.CreateDataPropertyOrThrow(key, value);
        }
    }

    /// <summary>
    /// AddEntriesFromIterable(target, iterable, adder): calls the adder with the key (element 0) and the value (element 1)
    /// of each entry of the iterable, and closes the iterator when an operation throws.
    /// </summary>
    public static void AddEntriesFromIterable(JsValue iterable, Action<JsValue, JsValue> adder)
    {
        var iteratorRecord = IteratorOperations.GetIterator(iterable);
        while (IteratorOperations.IteratorStepValue(iteratorRecord, out var next))
        {
            JsException? exception = null;
            try
            {
                if (next.Cell is not JsObject entry)
                {
                    ThrowHelper.ThrowTypeError($"Iterator value {JsOperations.DescribeForError(next)} is not an entry object");
                    return;
                }

                var key = entry.Get(new PropertyKey(0u));
                var value = entry.Get(new PropertyKey(1u));
                adder(key, value);
            }
            catch (JsException ex)
            {
                exception = ex;
            }

            if (exception is not null)
            {
                IteratorOperations.IteratorCloseAndRethrow(iteratorRecord, exception);
            }
        }
    }

    /// <summary>
    /// GroupBy(items, callback, keyCoercion): groups the values of an iterable by the result of the callback. With
    /// <paramref name="propertyKeys"/>, the keys are converted with ToPropertyKey (Object.groupBy); otherwise -0 is
    /// normalized to +0 (Map.groupBy). The groups are in the order of their first element.
    /// </summary>
    public static List<KeyValuePair<JsValue, List<JsValue>>> GroupBy(JsValue items, JsValue callback, bool propertyKeys)
    {
        JsOperations.RequireObjectCoercible(items);
        if (!callback.IsCallable)
            return ThrowHelper.ThrowTypeError<List<KeyValuePair<JsValue, List<JsValue>>>>($"{JsOperations.DescribeForError(callback)} is not a function");

        var callbackFunction = callback.AsObject();
        var groups = new List<KeyValuePair<JsValue, List<JsValue>>>();
        var propertyKeyIndices = propertyKeys ? new Dictionary<PropertyKey, int>() : null;
        var valueIndices = propertyKeys ? null : new Dictionary<JsValue, int>();
        var iteratorRecord = IteratorOperations.GetIterator(items);
        long k = 0;
        while (true)
        {
            if (k >= 9007199254740991)
            {
                var error = ThrowHelper.CreateException(ErrorType.TypeError, "Too many elements");
                IteratorOperations.IteratorCloseOnThrow(iteratorRecord);
                throw error;
            }

            if (!IteratorOperations.IteratorStepValue(iteratorRecord, out var value))
                return groups;

            var index = 0;
            JsException? exception = null;
            try
            {
                var key = callbackFunction.Call(JsValue.Undefined, [value, k]);
                if (propertyKeyIndices is not null)
                {
                    var propertyKey = JsOperations.ToPropertyKey(key);
                    if (!propertyKeyIndices.TryGetValue(propertyKey, out index))
                    {
                        index = groups.Count;
                        propertyKeyIndices.Add(propertyKey, index);
                        groups.Add(new(propertyKey.ToJsValue(), []));
                    }
                }
                else
                {
                    if (key.IsNumber && key.NumberValue == 0)
                    {
                        key = 0;
                    }

                    if (!valueIndices!.TryGetValue(key, out index))
                    {
                        index = groups.Count;
                        valueIndices.Add(key, index);
                        groups.Add(new(key, []));
                    }
                }
            }
            catch (JsException ex)
            {
                exception = ex;
            }

            if (exception is not null)
            {
                IteratorOperations.IteratorCloseAndRethrow(iteratorRecord, exception);
            }

            groups[index].Value.Add(value);
            k++;
        }
    }
}
