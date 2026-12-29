using System.Diagnostics;
using System.Runtime.CompilerServices;

namespace Meziantou.Framework.JavaScriptEngine;

/// <summary>
/// A JavaScript object. The internal methods (https://tc39.es/ecma262/#sec-object-internal-methods-and-internal-slots)
/// implement the ordinary object behavior; the exotic objects (arrays, proxies, arguments, typed arrays...) override them.
/// </summary>
public partial class JsObject : JsCell
{
    // The named properties (and the array indices that are not in the elements): a shape shared with other objects and the
    // values in its slots, or a property table of the object (dictionary mode, _slots is null). Null: an exotic object
    // without properties yet (its named properties may not be ordinary).
    private PropertyMap? _map;
    private JsValue[]? _slots;
    private ObjectFlags _flags;
    private JsObject? _prototype;

    internal JsObject(JsObject? prototype, ObjectClass objectClass = ObjectClass.Object)
        : base(JsValueKind.Object)
    {
        _prototype = prototype;
        Class = objectClass;
        _flags = ObjectFlags.Extensible;
        _map = Shape.EmptyOrdinary;
    }

    internal ObjectFlags Flags
    {
        get => _flags;
        set
        {
            _flags = value;

            // An exotic object does not share the shapes of the ordinary objects: the inline caches would skip its internal methods
            if ((value & ObjectFlags.Exotic) != 0 && ReferenceEquals(_map, Shape.EmptyOrdinary))
            {
                _map = GetEmptyShape();
            }
        }
    }

    internal ObjectClass Class { get; set; }

    /// <summary>The private elements of the object (fields, methods and accessors whose name is a private name).</summary>
    internal PrivateElementTable? PrivateElements { get; set; }

    /// <summary>Gets the prototype without running code ([[Prototype]], not [[GetPrototypeOf]]).</summary>
    internal JsObject? PrototypeSlot => _prototype;

    internal bool IsExtensibleSlot => (Flags & ObjectFlags.Extensible) != 0;

    internal bool IsExotic => (Flags & ObjectFlags.Exotic) != 0;

    /// <summary>Gets whether the object is extensible and is not exotic.</summary>
    internal bool IsOrdinaryExtensible => (Flags & (ObjectFlags.Extensible | ObjectFlags.Exotic)) == ObjectFlags.Extensible;

    /// <summary>Gets whether the internal methods of the object are exotic for a key (<see cref="ObjectFlags.OrdinaryNonIndexProperties"/>).</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal bool IsExoticFor(in PropertyKey key) => (Flags & (ObjectFlags.Exotic | ObjectFlags.OrdinaryNonIndexProperties)) switch
    {
        ObjectFlags.None => false,
        ObjectFlags.Exotic => true,
        _ => key.IsArrayIndex,
    };

    /// <summary>Gets whether the object has a [[Call]] internal method.</summary>
    public bool IsCallable => (Flags & ObjectFlags.Callable) != 0;

    /// <summary>Gets whether the object has a [[Construct]] internal method.</summary>
    public bool IsConstructor => (Flags & ObjectFlags.Constructor) != 0;

    internal bool IsHtmlDda => (Flags & ObjectFlags.IsHtmlDda) != 0;

    /// <summary>Gets a name of the kind of object, for debugging.</summary>
    internal virtual string ClassName => Class.ToString();

    // ------------------------------------------------------------------------------------------------------------------
    // Internal methods
    // ------------------------------------------------------------------------------------------------------------------

    /// <summary>[[GetPrototypeOf]]</summary>
    internal virtual JsObject? GetPrototypeOf() => _prototype;

    /// <summary>[[SetPrototypeOf]]</summary>
    internal virtual bool SetPrototypeOf(JsObject? prototype) => OrdinarySetPrototypeOf(prototype);

    /// <summary>[[IsExtensible]]</summary>
    internal virtual bool IsExtensible() => IsExtensibleSlot;

    /// <summary>[[PreventExtensions]]</summary>
    internal virtual bool PreventExtensions()
    {
        Flags &= ~ObjectFlags.Extensible;
        return true;
    }

    /// <summary>[[GetOwnProperty]]</summary>
    internal virtual bool GetOwnProperty(in PropertyKey key, out PropertyDescriptor descriptor) => OrdinaryGetOwnProperty(key, out descriptor);

    /// <summary>[[DefineOwnProperty]]</summary>
    internal virtual bool DefineOwnProperty(in PropertyKey key, in PropertyDescriptor descriptor) => OrdinaryDefineOwnProperty(key, descriptor);

    /// <summary>[[HasProperty]]</summary>
    internal virtual bool HasProperty(in PropertyKey key) => OrdinaryHasProperty(key);

    /// <summary>[[Get]]</summary>
    internal virtual JsValue Get(in PropertyKey key, JsValue receiver) => OrdinaryGet(key, receiver);

    /// <summary>[[Set]]</summary>
    internal virtual bool Set(in PropertyKey key, JsValue value, JsValue receiver) => OrdinarySet(key, value, receiver);

    /// <summary>[[Delete]]</summary>
    internal virtual bool Delete(in PropertyKey key) => OrdinaryDelete(key);

    /// <summary>[[OwnPropertyKeys]]</summary>
    internal virtual List<PropertyKey> OwnPropertyKeys() => OrdinaryOwnPropertyKeys();

    /// <summary>[[Call]]</summary>
    internal virtual JsValue Call(JsValue thisValue, ReadOnlySpan<JsValue> arguments)
    {
        ThrowHelper.ThrowTypeError("object is not a function");
        return default;
    }

    /// <summary>
    /// [[Call]] for a caller that handles the error a built-in function returns: the result can be a <see
    /// cref="ThrowCompletion"/>. The other errors are thrown, as by <see cref="Call"/>.
    /// </summary>
    internal virtual JsValue CallCompletion(JsValue thisValue, ReadOnlySpan<JsValue> arguments) => Call(thisValue, arguments);

    /// <summary>[[Construct]], as <see cref="CallCompletion"/>.</summary>
    internal virtual JsValue ConstructCompletion(ReadOnlySpan<JsValue> arguments, JsObject newTarget) => Construct(arguments, newTarget);

    /// <summary>[[Construct]]</summary>
    internal virtual JsValue Construct(ReadOnlySpan<JsValue> arguments, JsObject newTarget)
    {
        ThrowHelper.ThrowTypeError("object is not a constructor");
        return default;
    }

    // ------------------------------------------------------------------------------------------------------------------
    // Ordinary internal methods (https://tc39.es/ecma262/#sec-ordinary-object-internal-methods-and-internal-slots)
    // ------------------------------------------------------------------------------------------------------------------

    internal bool OrdinarySetPrototypeOf(JsObject? prototype)
    {
        if (ReferenceEquals(prototype, _prototype))
            return true;

        if ((Flags & ObjectFlags.ImmutablePrototype) != 0)
            return false;

        if (!IsExtensibleSlot)
            return false;

        // Prevent cycles; stop at an object whose [[GetPrototypeOf]] is not the ordinary one (a proxy)
        var steps = 0;
        for (var p = prototype; p is not null; p = p._prototype)
        {
            JsEngine.CountCurrentStep(ref steps);
            if (ReferenceEquals(p, this))
                return false;

            if (p.Class == ObjectClass.Proxy)
                break;
        }

        _prototype = prototype;
        OnPrototypeChanged();
        return true;
    }

    /// <summary>Sets the prototype without any check (for the objects being created).</summary>
    internal void SetPrototypeDirect(JsObject? prototype)
    {
        _prototype = prototype;
        OnPrototypeChanged();
    }

    internal bool OrdinaryGetOwnProperty(in PropertyKey key, out PropertyDescriptor descriptor)
    {
        if (key.IsArrayIndex && TryGetDenseElement(key.ArrayIndex, out var element))
        {
            descriptor = PropertyDescriptor.Data(element);
            return true;
        }

        if (_map is Shape shape)
        {
            var slot = shape.Find(key);
            if (slot >= 0)
            {
                var flags = shape.GetFlags(slot);
                if ((flags & PropertyFlags.Lazy) != 0)
                {
                    EvaluateLazySlot(shape);
                    flags &= ~PropertyFlags.Lazy;
                }

                var value = _slots![slot];
                if ((flags & PropertyFlags.Accessor) != 0)
                {
                    var pair = (AccessorPair)value.Cell!;
                    descriptor = PropertyDescriptor.Accessor(pair.Getter, pair.Setter, flags);
                }
                else
                {
                    descriptor = PropertyDescriptor.Data(value, flags);
                }

                return true;
            }
        }
        else if (_map is PropertyTable properties && (!key.IsArrayIndex || (Flags & ObjectFlags.IndexedProperties) != 0))
        {
            var position = properties.Find(key);
            if (position >= 0)
            {
                descriptor = GetDescriptor(properties, position);
                return true;
            }
        }

        descriptor = default;
        return false;
    }

    private PropertyDescriptor GetDescriptor(PropertyTable properties, int position)
    {
        var flags = properties.GetFlags(position);
        ref var value = ref properties.GetValue(position);
        if ((flags & PropertyFlags.Accessor) != 0)
        {
            var pair = (AccessorPair)value.Cell!;
            return PropertyDescriptor.Accessor(pair.Getter, pair.Setter, flags);
        }

        if ((flags & PropertyFlags.Lazy) != 0)
            return EvaluateLazyProperty(properties, position, flags);

        return PropertyDescriptor.Data(value, flags);
    }

    private static PropertyDescriptor EvaluateLazyProperty(PropertyTable properties, int position, PropertyFlags flags)
    {
        var slot = properties.GetValue(position);
        var lazy = (LazyCell)slot.Cell!;
        var index = (int)slot.NumberValue;
        var key = properties.GetKey(position);
        var value = lazy.Evaluate(index);
        flags &= ~PropertyFlags.Lazy;

        // The evaluation can change the object (e.g. add properties, which can move the entries): the property is found
        // again. The inline caches are not invalidated: they never remember a lazy property (they evaluate it first), and its
        // attributes do not change (the built-in methods are evaluated on first access, while the caches are warm).
        position = properties.Find(key);
        if (position >= 0 && ReferenceEquals(properties.GetValue(position).Cell, lazy) && properties.GetValue(position).NumberValue == index)
        {
            properties.GetValue(position) = value;
            properties.GetFlags(position) = flags;
        }

        return PropertyDescriptor.Data(value, flags);
    }

    /// <summary>
    /// Creates the value of the lazy property of <paramref name="shape"/>, the shape of the object, and moves the object to
    /// the shape without lazy property. The properties keep their slots, so the inline caches that remember a position in
    /// the object are still valid.
    /// </summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private void EvaluateLazySlot(Shape shape)
    {
        Debug.Assert(ReferenceEquals(_map, shape) && shape.LazySlot >= 0, "The object has no lazy property");
        _slots![shape.LazySlot] = CreateLazySlotValue();
        _map = shape.Resolved;
    }

    /// <summary>Creates the value of the lazy property of the shape of the object (<see cref="Shape.LazySlot"/>). It does not run any script.</summary>
    private protected virtual JsValue CreateLazySlotValue() => throw new InvalidOperationException("The object has no lazy property");

    /// <summary>Finds an own data or accessor property without running code: the fast path of [[Get]] for the ordinary objects.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private bool TryGetOwnSlot(in PropertyKey key, out JsValue value, out PropertyFlags flags)
    {
        if (key.IsArrayIndex && TryGetDenseElement(key.ArrayIndex, out value))
        {
            flags = PropertyFlags.Default;
            return true;
        }

        var map = _map;
        if (map is Shape shape)
        {
            var slot = shape.Find(key);
            if (slot >= 0)
            {
                flags = shape.GetFlags(slot);
                if ((flags & PropertyFlags.Lazy) != 0)
                {
                    EvaluateLazySlot(shape);
                    flags &= ~PropertyFlags.Lazy;
                }

                value = _slots![slot];
                return true;
            }
        }
        else if (map is PropertyTable properties && (!key.IsArrayIndex || (Flags & ObjectFlags.IndexedProperties) != 0))
        {
            var position = properties.Find(key);
            if (position >= 0)
            {
                flags = properties.GetFlags(position);
                if ((flags & PropertyFlags.Lazy) != 0)
                {
                    GetDescriptor(properties, position);
                    flags = properties.GetFlags(position);
                }

                value = properties.GetValue(position);
                return true;
            }
        }

        value = default;
        flags = default;
        return false;
    }

    /// <summary>Finds the flags of an own named property without evaluating it: a lazy property keeps <see cref="PropertyFlags.Lazy"/>.</summary>
    private bool TryGetOwnSlotFlags(in PropertyKey key, out PropertyFlags flags)
    {
        Debug.Assert(!key.IsArrayIndex);
        switch (_map)
        {
            case Shape shape when shape.Find(key) is var slot and >= 0:
                flags = shape.GetFlags(slot);
                return true;

            case PropertyTable properties when properties.Find(key) is var position and >= 0:
                flags = properties.GetFlags(position);
                return true;

            default:
                flags = default;
                return false;
        }
    }

    internal bool OrdinaryDefineOwnProperty(in PropertyKey key, in PropertyDescriptor descriptor)
    {
        var exists = GetOwnProperty(key, out var current);
        return ValidateAndApplyPropertyDescriptor(this, key, IsExtensible(), descriptor, exists, current);
    }

    /// <summary>ValidateAndApplyPropertyDescriptor (https://tc39.es/ecma262/#sec-validateandapplypropertydescriptor).</summary>
    internal static bool ValidateAndApplyPropertyDescriptor(JsObject? obj, in PropertyKey key, bool extensible, in PropertyDescriptor desc, bool hasCurrent, in PropertyDescriptor current)
    {
        if (!hasCurrent)
        {
            if (!extensible)
                return false;

            if (obj is null)
                return true;

            if (desc.IsAccessorDescriptor)
            {
                var flags = PropertyFlags.Accessor;
                if (desc.Enumerable)
                {
                    flags |= PropertyFlags.Enumerable;
                }

                if (desc.Configurable)
                {
                    flags |= PropertyFlags.Configurable;
                }

                obj.SetOwnSlot(key, new JsValue(new AccessorPair(desc.Get, desc.Set)), flags);
            }
            else
            {
                obj.SetOwnSlot(key, desc.Value, desc.Flags & PropertyFlags.Default);
            }

            return true;
        }

        if (desc.Fields == DescriptorFields.None)
            return true;

        if (!current.Configurable)
        {
            if (desc.HasConfigurable && desc.Configurable)
                return false;

            if (desc.HasEnumerable && desc.Enumerable != current.Enumerable)
                return false;

            if (!desc.IsGenericDescriptor && desc.IsAccessorDescriptor != current.IsAccessorDescriptor)
                return false;

            if (current.IsAccessorDescriptor)
            {
                if (desc.HasGet && !JsOperations.SameValue(desc.Get, current.Get))
                    return false;

                if (desc.HasSet && !JsOperations.SameValue(desc.Set, current.Set))
                    return false;
            }
            else if (!current.Writable)
            {
                if (desc.HasWritable && desc.Writable)
                    return false;

                if (desc.HasValue && !JsOperations.SameValue(desc.Value, current.Value))
                    return false;
            }
        }

        if (obj is null)
            return true;

        // Apply the changes
        var enumerable = desc.HasEnumerable ? desc.Enumerable : current.Enumerable;
        var configurable = desc.HasConfigurable ? desc.Configurable : current.Configurable;
        var newFlags = (enumerable ? PropertyFlags.Enumerable : 0) | (configurable ? PropertyFlags.Configurable : 0);
        if (current.IsDataDescriptor && desc.IsAccessorDescriptor)
        {
            obj.SetOwnSlot(key, new JsValue(new AccessorPair(desc.HasGet ? desc.Get : default, desc.HasSet ? desc.Set : default)), newFlags | PropertyFlags.Accessor);
        }
        else if (current.IsAccessorDescriptor && desc.IsDataDescriptor)
        {
            if (desc.HasWritable && desc.Writable)
            {
                newFlags |= PropertyFlags.Writable;
            }

            obj.SetOwnSlot(key, desc.HasValue ? desc.Value : default, newFlags);
        }
        else if (current.IsAccessorDescriptor)
        {
            var getter = desc.HasGet ? desc.Get : current.Get;
            var setter = desc.HasSet ? desc.Set : current.Set;
            obj.SetOwnSlot(key, new JsValue(new AccessorPair(getter, setter)), newFlags | PropertyFlags.Accessor);
        }
        else
        {
            var writable = desc.HasWritable ? desc.Writable : current.Writable;
            if (writable)
            {
                newFlags |= PropertyFlags.Writable;
            }

            obj.SetOwnSlot(key, desc.HasValue ? desc.Value : current.Value, newFlags);
        }

        return true;
    }

    /// <summary>Creates or replaces an own property (no check, no exotic behavior).</summary>
    internal void SetOwnSlot(in PropertyKey key, JsValue value, PropertyFlags flags)
    {
        if (key.IsArrayIndex)
        {
            var index = key.ArrayIndex;
            if (flags == PropertyFlags.Default && (Flags & ObjectFlags.IndexedProperties) == 0)
            {
                if (TrySetElement(index, value))
                    return;
            }
            else if (HasDenseElement(index))
            {
                // The property moves from the dense elements to the property table
                RemoveDenseElement((int)index);
            }

            // The array indices that are not in the elements are in a property table
            var indexTable = GetPropertyTable();
            if ((Flags & ObjectFlags.IndexedProperties) != 0)
            {
                var existing = indexTable.Find(key);
                if (existing >= 0)
                {
                    SetTableEntry(indexTable, existing, value, flags);
                    return;
                }
            }

            Flags |= ObjectFlags.IndexedProperties;
            var indexCompactions = indexTable.Compactions;
            indexTable.Add(key, value, flags);
            OnPropertyAdded(indexTable.Compactions != indexCompactions);
            return;
        }

        if (_map is PropertyTable properties)
        {
            var position = properties.Find(key);
            if (position >= 0)
            {
                SetTableEntry(properties, position, value, flags);
            }
            else
            {
                var compactions = properties.Compactions;
                properties.Add(key, value, flags);
                OnPropertyAdded(properties.Compactions != compactions);
            }

            return;
        }

        var shape = (Shape?)_map;
        var slot = shape is null ? -1 : shape.Find(key);
        if (slot >= 0 && slot == shape!.LazySlot)
        {
            // The value is replaced before it was created
            _map = shape = shape.Resolved;
        }

        if (slot < 0)
        {
            AddProperty(key, value, flags);
        }
        else if (shape!.GetFlags(slot) == flags)
        {
            _slots![slot] = value;
        }
        else
        {
            // A reconfigured property: the object leaves the shared shapes
            var table = GetPropertyTable();
            SetTableEntry(table, table.Find(key), value, flags);
        }
    }

    private void SetTableEntry(PropertyTable table, int position, JsValue value, PropertyFlags flags)
    {
        table.GetValue(position) = value;
        ref var currentFlags = ref table.GetFlags(position);
        if (currentFlags != flags)
        {
            currentFlags = flags;
            OnStructureChanged();
        }
    }

    /// <summary>Adds a named property that does not exist: in the next shape, or in the property table.</summary>
    private void AddProperty(in PropertyKey key, JsValue value, PropertyFlags flags)
    {
        if (_map is not PropertyTable && (flags & PropertyFlags.Lazy) == 0)
        {
            var shape = (Shape?)_map ?? GetEmptyShape();
            if (shape?.AddProperty(key, flags) is { } next)
            {
                var slot = shape.Count;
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
                return;
            }
        }

        var table = GetPropertyTable();
        var tableCompactions = table.Compactions;
        table.Add(key, value, flags);
        OnPropertyAdded(table.Compactions != tableCompactions);
    }

    /// <summary>Gets the empty shape of the kind of the object, or null when its named properties are exotic (it uses a property table).</summary>
    private Shape? GetEmptyShape()
    {
        if (!IsExotic)
            return Shape.EmptyOrdinary;

        return this switch
        {
            JsArray => Shape.EmptyArray,
            JsStringObject or Interpreter.JsArgumentsObject or JsTypedArray => Shape.EmptyIndexedExotic,
            _ when (Flags & ObjectFlags.OrdinaryNonIndexProperties) != 0 => Shape.EmptyIndexedExotic,
            _ => null,
        };
    }

    /// <summary>Gets the property table of the object: the properties of its shape move to a table of its own (dictionary mode).</summary>
    private PropertyTable GetPropertyTable(int capacity = 0)
    {
        if (_map is PropertyTable existing)
            return existing;

        if (_map is Shape { LazySlot: >= 0 } lazyShape)
        {
            EvaluateLazySlot(lazyShape);
        }

        // The object usually gets more properties (a table replaces the shapes of an object that has many properties)
        var shape = (Shape?)_map;
        var count = shape?.Count ?? 0;
        var table = new PropertyTable(Math.Max(Math.Max(4, count * 2), capacity), shape?.Owner ?? JsEngine.Current);
        for (var i = 0; i < count; i++)
        {
            table.Add(shape!.GetKey(i), _slots![i], shape.GetFlags(i));
        }

        _map = table;
        _slots = null;
        OnStructureChanged();
        return table;
    }

    /// <summary>Invalidates the inline caches that depend on the object: a property was removed or reconfigured, or the properties moved.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void OnStructureChanged()
    {
        if ((Flags & (ObjectFlags.InlineCacheHolder | ObjectFlags.InlineCachePrototype)) != 0)
        {
            InlineCache.Invalidate();
        }
    }

    /// <summary>
    /// Invalidates the inline caches that depend on the absence of a property in the object (a prototype): a property was
    /// added. The caches that only remember the positions of its properties are still valid (unless they moved).
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void OnPropertyAdded(bool positionsChanged)
    {
        var flags = Flags;
        if ((flags & ObjectFlags.InlineCachePrototype) != 0 || (positionsChanged && (flags & ObjectFlags.InlineCacheHolder) != 0))
        {
            InlineCache.Invalidate();
        }
    }

    /// <summary>Invalidates the inline caches whose lookups go through the object (a prototype).</summary>
    private void OnPrototypeChanged()
    {
        if ((Flags & ObjectFlags.InlineCachePrototype) != 0)
        {
            InlineCache.Invalidate();
        }
    }

    /// <summary>Removes an own property (no check).</summary>
    internal void RemoveOwnSlot(in PropertyKey key)
    {
        if (key.IsArrayIndex && HasDenseElement(key.ArrayIndex))
        {
            RemoveDenseElement((int)key.ArrayIndex);
            return;
        }

        if (_map is Shape shape)
        {
            var slot = shape.Find(key);
            if (slot < 0)
                return;

            if (slot == shape.Count - 1 && shape.Parent is { } parent)
            {
                // The last property: back to the parent shape
                _slots![slot] = default;
                _map = parent;
                OnStructureChanged();
                return;
            }
        }

        if (_map is not null)
        {
            var properties = GetPropertyTable();
            var position = properties.Find(key);
            if (position >= 0)
            {
                properties.Remove(position);
                OnStructureChanged();
            }
        }
    }

    internal bool OrdinaryHasProperty(in PropertyKey key)
    {
        var steps = 0;
        var obj = this;
        while (true)
        {
            if (obj.IsExoticFor(key))
                return obj.HasPropertyExoticStep(key);

            if (obj.TryGetOwnSlot(key, out _, out _))
                return true;

            var parent = obj.GetPrototypeOf();
            if (parent is null)
                return false;

            if (parent.IsExoticFor(key))
                return HasPropertyOnExoticPrototype(parent, key);

            JsEngine.CountCurrentStep(ref steps);
            obj = parent;
        }
    }

    private bool HasPropertyExoticStep(in PropertyKey key)
    {
        if (GetOwnProperty(key, out _))
            return true;

        var parent = GetPrototypeOf();
        return parent is not null && HasPropertyOnExoticPrototype(parent, key);
    }

    internal JsValue OrdinaryGet(in PropertyKey key, JsValue receiver)
    {
        var steps = 0;
        var obj = this;
        while (true)
        {
            JsValue value;
            PropertyFlags flags;
            bool found;
            if (obj.IsExoticFor(key))
            {
                if (!ReferenceEquals(obj, this))
                    return GetOnExoticPrototype(obj, key, receiver);

                found = obj.GetOwnProperty(key, out var descriptor);
                if (found)
                {
                    if (descriptor.IsAccessorDescriptor)
                        return descriptor.Get.IsUndefined ? JsValue.Undefined : descriptor.Get.AsObject().Call(receiver, []);

                    return descriptor.Value;
                }
            }
            else
            {
                found = obj.TryGetOwnSlot(key, out value, out flags);
                if (found)
                {
                    if ((flags & PropertyFlags.Accessor) != 0)
                    {
                        var getter = ((AccessorPair)value.Cell!).Getter;
                        return getter.IsUndefined ? JsValue.Undefined : getter.AsObject().Call(receiver, []);
                    }

                    return value;
                }
            }

            // Only the exotic objects (proxies, module namespaces, host objects) override [[GetPrototypeOf]]
            var parent = obj.IsExotic ? obj.GetPrototypeOf() : obj.PrototypeSlot;
            if (parent is null)
                return JsValue.Undefined;

            JsEngine.CountCurrentStep(ref steps);
            obj = parent;
        }
    }

    internal bool OrdinarySet(in PropertyKey key, JsValue value, JsValue receiver)
    {
        if (!IsExoticFor(key) && receiver.Cell == this)
        {
            // Fast path: an own writable data property of an ordinary receiver
            if (TryGetOwnSlot(key, out _, out var ownFlags))
            {
                if ((ownFlags & (PropertyFlags.Accessor | PropertyFlags.Writable)) == PropertyFlags.Writable)
                {
                    SetOwnSlot(key, value, ownFlags);
                    return true;
                }
            }
            else if (!key.IsArrayIndex && TryAddPropertyForSet(key, value, out var added))
            {
                return added;
            }
        }

        // The prototypes that are ordinary for the key are walked in a loop (their [[Set]] is OrdinarySet), so a long
        // prototype chain does not use the .NET stack; an exotic prototype runs its own [[Set]]
        var steps = 0;
        var obj = this;
        PropertyDescriptor ownDesc;
        while (!obj.GetOwnProperty(key, out ownDesc))
        {
            var parent = obj.GetPrototypeOf();
            if (parent is null)
            {
                ownDesc = PropertyDescriptor.Data(JsValue.Undefined);
                break;
            }

            if (parent.IsExoticFor(key))
                return SetOnExoticPrototype(parent, key, value, receiver);

            JsEngine.CountCurrentStep(ref steps);
            obj = parent;
        }

        return OrdinarySetWithOwnDescriptor(key, value, receiver, ownDesc);
    }

    // The internal methods of an exotic prototype can walk the rest of the chain through the ordinary internal methods,
    // which can reach another exotic prototype: each hop counts as a call, so a long chain of exotic objects (e.g. arrays)
    // throws a RangeError instead of overflowing the .NET stack
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static bool HasPropertyOnExoticPrototype(JsObject prototype, in PropertyKey key)
    {
        var engine = EnterPrototypeRecursion();
        try
        {
            return prototype.HasProperty(key);
        }
        finally
        {
            engine?.ExitRecursion();
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static JsValue GetOnExoticPrototype(JsObject prototype, in PropertyKey key, JsValue receiver)
    {
        var engine = EnterPrototypeRecursion();
        try
        {
            return prototype.Get(key, receiver);
        }
        finally
        {
            engine?.ExitRecursion();
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static bool SetOnExoticPrototype(JsObject prototype, in PropertyKey key, JsValue value, JsValue receiver)
    {
        var engine = EnterPrototypeRecursion();
        try
        {
            return prototype.Set(key, value, receiver);
        }
        finally
        {
            engine?.ExitRecursion();
        }
    }

    private static JsEngine? EnterPrototypeRecursion()
    {
        var engine = JsEngine.Current;
        if (engine is null)
        {
            RuntimeHelpers.EnsureSufficientExecutionStack();
        }
        else
        {
            engine.EnterRecursion();
        }

        return engine;
    }

    /// <summary>
    /// The fast path of [[Set]] of a property that the ordinary receiver (this) does not have: when the objects of its
    /// prototype chain are ordinary for the key, and none has the property or the first one that has it has a writable data
    /// property, the property is added to the receiver as OrdinarySetWithOwnDescriptor would (CreateDataProperty), without
    /// looking up the key again at each step. Returns false when the slow path must run (nothing observable was done).
    /// </summary>
    private bool TryAddPropertyForSet(in PropertyKey key, JsValue value, out bool result)
    {
        var steps = 0;
        for (var obj = GetPrototypeOf(); obj is not null; obj = obj.GetPrototypeOf())
        {
            JsEngine.CountCurrentStep(ref steps);
            if (obj.IsExoticFor(key))
            {
                result = false;
                return false;
            }

            if (obj.TryGetOwnSlotFlags(key, out var flags))
            {
                // A setter, a read-only property, or a lazy property whose factory (host code) could change the receiver:
                // the slow path, which looks up the receiver again after the factory ran
                if ((flags & (PropertyFlags.Accessor | PropertyFlags.Writable | PropertyFlags.Lazy)) != PropertyFlags.Writable)
                {
                    result = false;
                    return false;
                }

                break;
            }
        }

        result = IsExtensible();
        if (result)
        {
            AddProperty(key, value, PropertyFlags.Default);
        }

        return true;
    }

    /// <summary>OrdinarySetWithOwnDescriptor (https://tc39.es/ecma262/#sec-ordinarysetwithowndescriptor).</summary>
    internal static bool OrdinarySetWithOwnDescriptor(in PropertyKey key, JsValue value, JsValue receiver, in PropertyDescriptor ownDesc)
    {
        if (ownDesc.IsDataDescriptor)
        {
            if (!ownDesc.Writable)
                return false;

            if (receiver.Cell is not JsObject receiverObject)
                return false;

            if (receiverObject.GetOwnProperty(key, out var existing))
            {
                if (existing.IsAccessorDescriptor)
                    return false;

                if (!existing.Writable)
                    return false;

                return receiverObject.DefineOwnProperty(key, PropertyDescriptor.ValueOnly(value));
            }

            return receiverObject.DefineOwnProperty(key, PropertyDescriptor.Data(value));
        }

        var setter = ownDesc.Set;
        if (setter.IsUndefined)
            return false;

        setter.AsObject().Call(receiver, [value]);
        return true;
    }

    internal bool OrdinaryDelete(in PropertyKey key)
    {
        if (!GetOwnProperty(key, out var descriptor))
            return true;

        if (descriptor.Configurable)
        {
            RemoveOwnSlot(key);
            return true;
        }

        return false;
    }

    internal List<PropertyKey> OrdinaryOwnPropertyKeys() => OrdinaryOwnPropertyKeys(extraCapacity: 0);

    /// <summary>Checks the limits before creating a list of property keys.</summary>
    private protected static void CountOwnPropertyKeys(long count)
    {
        EnsureCanAllocatePropertyKeys(count);
        JsEngine.CountCurrentLongWork(count);
    }

    private protected static void EnsureCanAllocatePropertyKeys(long count) => JsEngine.EnsureCurrentCanAllocate(count * Unsafe.SizeOf<PropertyKey>());

    /// <summary>Adds the array indices lower than <paramref name="count"/> to a list of property keys, and checks the limits while the list is filled.</summary>
    private protected static void AddIndexKeys(List<PropertyKey> keys, int count)
    {
        // The unit of the checks: about 100 microseconds
        const int BlockLength = 1 << 16;
        for (var i = 0; i < count;)
        {
            var end = (int)Math.Min((long)i + BlockLength, count);
            JsEngine.CountCurrentLongWork(end - i);
            for (; i < end; i++)
            {
                keys.Add(new PropertyKey((uint)i));
            }
        }
    }

    /// <summary>OrdinaryOwnPropertyKeys, in a list that has room for <paramref name="extraCapacity"/> more keys.</summary>
    internal List<PropertyKey> OrdinaryOwnPropertyKeys(int extraCapacity)
    {
        var capacity = _denseCount + GetOwnPropertyCount() + extraCapacity;
        CountOwnPropertyKeys(capacity);
        var keys = new List<PropertyKey>(capacity);
        for (var i = NextDenseElement(0, int.MaxValue); i >= 0; i = NextDenseElement(i + 1, int.MaxValue))
        {
            keys.Add(new PropertyKey((uint)i));
        }

        if (_map is Shape shape)
        {
            // No array index in a shape: the strings, then the symbols, in insertion order
            var hasSymbols = false;
            for (var i = 0; i < shape.Count; i++)
            {
                var key = shape.GetKey(i);
                if (key.IsSymbol)
                {
                    hasSymbols = true;
                }
                else
                {
                    keys.Add(key);
                }
            }

            if (hasSymbols)
            {
                for (var i = 0; i < shape.Count; i++)
                {
                    var key = shape.GetKey(i);
                    if (key.IsSymbol)
                    {
                        keys.Add(key);
                    }
                }
            }
        }
        else if (_map is PropertyTable properties)
        {
            if ((Flags & ObjectFlags.IndexedProperties) != 0)
            {
                var indices = properties.GetSortedIndices();
                if (keys.Count == 0)
                {
                    foreach (var index in indices)
                    {
                        keys.Add(new PropertyKey(index));
                    }
                }
                else
                {
                    // The dense elements and the indices of the table are merged
                    var denseKeys = keys.ToArray();
                    keys.Clear();
                    var d = 0;
                    foreach (var index in indices)
                    {
                        while (d < denseKeys.Length && denseKeys[d].ArrayIndex < index)
                        {
                            keys.Add(denseKeys[d++]);
                        }

                        keys.Add(new PropertyKey(index));
                    }

                    for (; d < denseKeys.Length; d++)
                    {
                        keys.Add(denseKeys[d]);
                    }
                }
            }

            for (var i = 0; i < properties.Capacity; i++)
            {
                if (!properties.IsDeleted(i))
                {
                    var key = properties.GetKey(i);
                    if (!key.IsArrayIndex && key.IsString)
                    {
                        keys.Add(key);
                    }
                }
            }

            for (var i = 0; i < properties.Capacity; i++)
            {
                if (!properties.IsDeleted(i) && properties.GetKey(i).IsSymbol)
                {
                    keys.Add(properties.GetKey(i));
                }
            }
        }

        return keys;
    }

    // ------------------------------------------------------------------------------------------------------------------
    // Helpers (https://tc39.es/ecma262/#sec-operations-on-objects)
    // ------------------------------------------------------------------------------------------------------------------

    /// <summary>Get(O, P)</summary>
    internal JsValue Get(in PropertyKey key) => Get(key, new JsValue(this));

    /// <summary>Set(O, P, V, Throw)</summary>
    internal void Set(in PropertyKey key, JsValue value, bool throwOnFailure)
    {
        if (!Set(key, value, new JsValue(this)) && throwOnFailure)
        {
            ThrowHelper.ThrowTypeError($"Cannot assign to read only property '{key}' of object");
        }
    }

    /// <summary>CreateDataProperty(O, P, V)</summary>
    internal bool CreateDataProperty(in PropertyKey key, JsValue value)
    {
        // Fast path: a new or configurable data property of an ordinary extensible object (e.g. an object literal)
        if (!IsExotic && !key.IsArrayIndex && IsExtensibleSlot)
        {
            if (_map is PropertyTable properties)
            {
                var position = properties.Find(key);
                if (position < 0)
                {
                    var compactions = properties.Compactions;
                    properties.Add(key, value, PropertyFlags.Default);
                    OnPropertyAdded(properties.Compactions != compactions);
                    return true;
                }

                if ((properties.GetFlags(position) & PropertyFlags.Configurable) != 0)
                {
                    SetTableEntry(properties, position, value, PropertyFlags.Default);
                    return true;
                }
            }
            else
            {
                var shape = (Shape?)_map;
                var slot = shape is null ? -1 : shape.Find(key);
                if (slot < 0)
                {
                    AddProperty(key, value, PropertyFlags.Default);
                    return true;
                }

                if ((shape!.GetFlags(slot) & PropertyFlags.Configurable) != 0)
                {
                    SetOwnSlot(key, value, PropertyFlags.Default);
                    return true;
                }
            }
        }

        return DefineOwnProperty(key, PropertyDescriptor.Data(value));
    }

    /// <summary>CreateDataPropertyOrThrow(O, P, V)</summary>
    internal void CreateDataPropertyOrThrow(in PropertyKey key, JsValue value)
    {
        if (!CreateDataProperty(key, value))
        {
            ThrowHelper.ThrowTypeError($"Cannot define property '{key}'");
        }
    }

    /// <summary>DefinePropertyOrThrow(O, P, desc)</summary>
    internal void DefinePropertyOrThrow(in PropertyKey key, in PropertyDescriptor descriptor)
    {
        if (!DefineOwnProperty(key, descriptor))
        {
            ThrowHelper.ThrowTypeError(GetCannotRedefineMessage(key));
        }
    }

    /// <summary>The message of the TypeError of DefinePropertyOrThrow.</summary>
    internal static string GetCannotRedefineMessage(in PropertyKey key) => $"Cannot redefine property: {key}";

    /// <summary>DeletePropertyOrThrow(O, P)</summary>
    internal void DeletePropertyOrThrow(in PropertyKey key)
    {
        if (!Delete(key))
        {
            ThrowHelper.ThrowTypeError($"Cannot delete property '{key}'");
        }
    }

    /// <summary>HasOwnProperty(O, P)</summary>
    internal bool HasOwnProperty(in PropertyKey key) => GetOwnProperty(key, out _);

    /// <summary>Defines a built-in data property (writable, configurable, not enumerable by default) without any check.</summary>
    internal void DefineBuiltIn(in PropertyKey key, JsValue value, PropertyFlags flags = PropertyFlags.BuiltIn) => SetOwnSlot(key, value, flags);

    /// <summary>Defines a built-in accessor property without any check.</summary>
    internal void DefineBuiltInAccessor(in PropertyKey key, JsObject? getter, JsObject? setter, PropertyFlags flags = PropertyFlags.Configurable)
    {
        DefineBuiltInAccessor(key, new AccessorPair(getter is null ? default : new JsValue(getter), setter is null ? default : new JsValue(setter)), flags);
    }

    /// <summary>Defines a built-in accessor property (e.g. a lazy accessor) without any check.</summary>
    internal void DefineBuiltInAccessor(in PropertyKey key, AccessorPair accessor, PropertyFlags flags = PropertyFlags.Configurable)
    {
        SetOwnSlot(key, new JsValue(accessor), (flags & (PropertyFlags.Enumerable | PropertyFlags.Configurable)) | PropertyFlags.Accessor);
    }

    /// <summary>Defines a data property whose value is computed the first time it is read.</summary>
    internal void DefineLazy(in PropertyKey key, Func<JsValue> factory, PropertyFlags flags = PropertyFlags.BuiltIn) => DefineLazy(key, new LazyValue(factory), flags);

    internal void DefineLazy(in PropertyKey key, Func<object?, JsValue> factory, object? state, PropertyFlags flags) => DefineLazy(key, new LazyValue(factory, state), flags);

    internal void DefineLazy(in PropertyKey key, LazyCell value, PropertyFlags flags) => DefineLazy(key, value, index: 0, flags);

    /// <summary>Defines a data property whose value is computed by <paramref name="value"/> (with the index) the first time it is read.</summary>
    internal void DefineLazy(in PropertyKey key, LazyCell value, int index, PropertyFlags flags)
    {
        SetOwnSlot(key, new JsValue(value, index), (flags & PropertyFlags.Default) | PropertyFlags.Lazy);
    }

    /// <summary>
    /// Defines the methods of a table (<see cref="DefineLazy(in PropertyKey, LazyCell, int, PropertyFlags)"/>): the object
    /// uses a property table (<see cref="ReservePropertiesForBuiltIns"/>), and the names are not array indices.
    /// </summary>
    internal void DefineLazyMethods(BuiltinMethod[] methods, LazyCell value)
    {
        var properties = (PropertyTable)_map!;
        for (var i = 0; i < methods.Length; i++)
        {
            ref readonly var method = ref methods[i];
            var flags = (method.Flags & PropertyFlags.Default) | PropertyFlags.Lazy;
            var position = properties.Find(method.Name, method.NameHash);
            if (position >= 0)
            {
                SetTableEntry(properties, position, new JsValue(value, i), flags);
                continue;
            }

            var compactions = properties.Compactions;
            properties.Add(method.Name, new JsValue(value, i), flags, method.NameHash);
            OnPropertyAdded(properties.Compactions != compactions);
        }
    }

    /// <summary>Gets the number of named own properties (the elements excluded).</summary>
    internal int GetOwnPropertyCount()
    {
        return _map switch
        {
            Shape shape => shape.Count,
            PropertyTable table => table.Count,
            _ => 0,
        };
    }

    /// <summary>
    /// Moves the object to a property table that has room for the methods of the table and for the properties that the
    /// objects that got them had in the previous realms (the table learns the count of the properties of the object).
    /// </summary>
    internal void ReservePropertiesForBuiltIns(BuiltinMethodTable methods)
    {
        var count = (_map as Shape)?.Count ?? 0;
        var capacity = Math.Max(methods.PropertyCount, count + methods.Methods.Length);
        var table = GetPropertyTable(capacity);
        table.EnsureCapacity(Math.Max(capacity, table.Count + methods.Methods.Length));
        table.CapacityHint ??= methods;
    }

    /// <summary>Gets whether the array indices of the object are all in the dense elements.</summary>
    internal bool HasOnlyDenseElements => (Flags & ObjectFlags.IndexedProperties) == 0;

    /// <summary>Gets the first array index of the property table that is greater than or equal to <paramref name="index"/> (an array index), or -1.</summary>
    internal long NextTableIndex(long index) => !HasOnlyDenseElements && _map is PropertyTable properties ? properties.GetNextIndex((uint)index) : -1;

    /// <summary>Gets the last array index of the property table that is less than or equal to <paramref name="index"/> (an array index), or -1.</summary>
    internal long PreviousTableIndex(long index) => !HasOnlyDenseElements && _map is PropertyTable properties ? properties.GetPreviousIndex((uint)index) : -1;
}
