using System.Diagnostics;
using System.Runtime.CompilerServices;

namespace Meziantou.Framework.JavaScriptEngine;

// The access to the storage of the named properties for the inline caches of the interpreter.
public partial class JsObject
{
    /// <summary>Gets the storage of the named properties: a shape, a property table, or null (no property yet).</summary>
    internal PropertyMap? Map
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get => _map;
    }

    /// <summary>Gets the values of the properties of the shape.</summary>
    internal JsValue[]? Slots
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get => _slots;
    }

    /// <summary>
    /// Gets the storage of the object for an inline cache whose key is <paramref name="key"/>: its shape (the static empty
    /// shape when it has no properties yet), or its property table; null when the property is exotic for the object. The
    /// value of a lazy property of a shape is created first: the shape is the one in which the property can be cached.
    /// </summary>
    internal PropertyMap? GetMapForCache(in PropertyKey key)
    {
        if (key.IsArrayIndex)
            return null;

        if (IsExotic)
        {
            // Only the arrays (except length), the String objects, the arguments objects, the typed arrays (except the canonical
            // numeric strings) and the host objects that are only exotic for the indices have ordinary named properties
            var ordinary = this switch
            {
                JsArray => !key.Equals(LengthKeyForCache),
                JsStringObject or Interpreter.JsArgumentsObject => true,
                JsTypedArray => !JsTypedArray.TryGetNumericIndex(key, out _),
                _ => (Flags & ObjectFlags.OrdinaryNonIndexProperties) != 0,
            };

            if (!ordinary)
                return null;
        }

        if (_map is null)
        {
            _map = GetEmptyShape();
        }

        EvaluateLazySlotForCache(key);
        return _map;
    }

    /// <summary>Creates the value of the lazy property of the shape when its key is <paramref name="key"/> (the object gets another shape). Returns false when there is nothing to create.</summary>
    internal bool EvaluateLazySlotForCache(in PropertyKey key)
    {
        if (_map is not Shape { LazySlot: >= 0 } shape || !shape.GetKey(shape.LazySlot).Equals(key))
            return false;

        EvaluateLazySlot(shape);
        return true;
    }

    /// <summary>
    /// Moves the object to the shape without lazy property when the key of the lazy property is <paramref name="key"/>,
    /// without creating its value: the caller sets the property (it is writable) before any other code runs.
    /// </summary>
    internal bool SkipLazySlotForSet(in PropertyKey key)
    {
        if (_map is not Shape { LazySlot: >= 0 } shape || !shape.GetKey(shape.LazySlot).Equals(key))
            return false;

        Debug.Assert((shape.GetFlags(shape.LazySlot) & PropertyFlags.Writable) != 0, "The lazy property is read-only");
        _map = shape.Resolved;
        return true;
    }

    private static readonly PropertyKey LengthKeyForCache = new("length");

    /// <summary>Finds an own named property for an inline cache: its position in the slots or in the table, and its attributes (a lazy value is evaluated).</summary>
    internal bool TryFindOwnForCache(in PropertyKey key, out int position, out PropertyFlags flags)
    {
        if (_map is Shape shape)
        {
            if (shape.LazySlot >= 0 && EvaluateLazySlotForCache(key))
            {
                shape = (Shape)_map;
            }

            position = shape.Find(key);
            flags = position >= 0 ? shape.GetFlags(position) : default;
            return position >= 0;
        }

        if (_map is PropertyTable table)
        {
            position = table.Find(key);
            if (position >= 0)
            {
                if ((table.GetFlags(position) & PropertyFlags.Lazy) != 0)
                {
                    GetDescriptor(table, position);
                }

                flags = table.GetFlags(position);
                return true;
            }
        }

        position = -1;
        flags = default;
        return false;
    }

    /// <summary>
    /// Gets the shape of an ordinary object whose own properties are all in its shape (no element), or null: the keys of
    /// the shape are then the own property keys of the object, in order.
    /// </summary>
    internal Shape? GetOrdinaryShapeForEnumeration()
    {
        if (IsExotic || _map is not Shape shape)
            return null;

        if (HasAnyDenseElement())
            return null;

        return shape;
    }

    /// <summary>
    /// Makes the own properties of an object that is not extensible non-configurable, and its data properties read-only when
    /// it is frozen: the object moves to another shape. False when its properties are not all in a shape (nothing changed).
    /// </summary>
    internal bool TrySetShapeIntegrityLevel(bool frozen)
    {
        if (GetOrdinaryShapeForEnumeration() is not { LazySlot: < 0 } shape)
            return false;

        var result = frozen ? shape.Frozen : shape.GetSealed();
        if (!ReferenceEquals(result, shape))
        {
            _map = result;
            OnStructureChanged();
        }

        return true;
    }

    /// <summary>Gets whether an ordinary object may have an enumerable own property whose key is a string (no list is built).</summary>
    internal bool MayHaveEnumerableStringKeys()
    {
        if (HasAnyDenseElement())
            return true;

        if (_map is Shape shape)
        {
            for (var i = 0; i < shape.Count; i++)
            {
                if ((shape.GetFlags(i) & PropertyFlags.Enumerable) != 0 && shape.GetKey(i).IsString)
                    return true;
            }
        }
        else if (_map is PropertyTable table)
        {
            for (var i = 0; i < table.Capacity; i++)
            {
                if (!table.IsDeleted(i) && (table.GetFlags(i) & PropertyFlags.Enumerable) != 0 && table.GetKey(i).IsString)
                    return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Moves an object that gets many built-in methods (a prototype, a constructor, a namespace) to a property table of its
    /// own: building a chain of shapes for each realm of each engine would cost more than it saves (the inline caches
    /// use the positions in the table).
    /// </summary>
    internal void UsePropertyTableForBuiltIns()
    {
        if (_map is Shape { Count: >= 4 })
        {
            GetPropertyTable();
        }
    }

    /// <summary>
    /// Moves the object to a property table that has room for <paramref name="capacity"/> properties (e.g. a global object
    /// or a prototype that gets many properties from the host): no shape is created for its properties.
    /// </summary>
    internal void UsePropertyTable(int capacity)
    {
        GetPropertyTable(capacity).EnsureCapacity(capacity);
    }

    /// <summary>Gives a property table to an object without properties, whose properties are created when the table is first read.</summary>
    internal void UseLazyProperties(Intrinsics intrinsics)
    {
        Debug.Assert(_slots is null && _map is null or Shape { Count: 0 }, "The object has properties");
        _map = new PropertyTable(intrinsics);
    }

    /// <summary>Starts the creation of the properties of an object that has lazy properties (<see cref="UseLazyProperties"/>): returns false when they were already created (or when their creation is in progress).</summary>
    internal bool BeginLazyProperties() => ((PropertyTable)_map!).BeginLazyProperties();

    /// <summary>Gives a copy of a table to an object without properties. The lazy properties get <paramref name="lazyCell"/>, with their position as the index.</summary>
    internal void UsePropertyTableTemplate(PropertyTable template, LazyCell lazyCell, JsEngine owner)
    {
        Debug.Assert(_slots is null && _map is null or Shape { Count: 0 }, "The object has properties");
        _map = new PropertyTable(template, lazyCell, owner);
    }

    /// <summary>Gives the properties of <paramref name="shape"/> to an object that has no property yet: <paramref name="slots"/> has their values, in order.</summary>
    internal void InitializeProperties(Shape shape, JsValue[] slots)
    {
        Debug.Assert(_slots is null && _map is null or Shape { Count: 0 }, "The object has properties");
        Debug.Assert(slots.Length >= shape.Count, "The slots are too short");
        _map = shape;
        _slots = slots;
    }

    /// <summary>Allocates the slots of an object that has no property yet and will get <paramref name="count"/> properties (e.g. the length and the name of a built-in function).</summary>
    internal void ReserveSlots(int count)
    {
        if (_slots is null && _map is Shape { Count: 0 })
        {
            _slots = new JsValue[count];
        }
    }

    /// <summary>Marks the object as the holder of a property whose position an inline cache remembers.</summary>
    internal void MarkInlineCacheHolder()
    {
        if ((Flags & ObjectFlags.InlineCacheHolder) == 0)
        {
            Flags |= ObjectFlags.InlineCacheHolder;
        }
    }

    /// <summary>Marks the object as a prototype that an inline cache depends on (the absence of a property, its prototype).</summary>
    internal void MarkInlineCachePrototype()
    {
        if ((Flags & ObjectFlags.InlineCachePrototype) == 0)
        {
            Flags |= ObjectFlags.InlineCachePrototype;
        }
    }

    /// <summary>Gets the value at a position found by <see cref="TryFindOwnForCache"/>.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal JsValue GetValueForCache(int position, bool inTable) => inTable ? ((PropertyTable)_map!).GetValue(position) : _slots![position];

    /// <summary>Sets the value at a position found by <see cref="TryFindOwnForCache"/>.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal void SetValueForCache(int position, bool inTable, JsValue value)
    {
        if (inTable)
        {
            JsValue.Store(ref ((PropertyTable)_map!).GetValue(position), value);
        }
        else
        {
            JsValue.Store(ref _slots![position], value);
        }
    }

    /// <summary>Adds a property with the transition remembered by an inline cache: the current shape is the parent of <paramref name="next"/>.</summary>
    internal void AddPropertyForCache(Shape next, JsValue value)
    {
        var slot = next.Count - 1;
        var slots = _slots;
        if (slots is null)
        {
            _slots = slots = new JsValue[next.GetSlotsLength(0)];
        }
        else if (slot >= slots.Length)
        {
            Array.Resize(ref _slots, next.GetSlotsLength(slots.Length));
            slots = _slots;
        }

        slots[slot] = value;
        _map = next;
        OnPropertyAdded(positionsChanged: false);
    }
}
