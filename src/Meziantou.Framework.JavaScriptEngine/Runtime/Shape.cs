using System.Runtime.CompilerServices;

namespace Meziantou.Framework.JavaScriptEngine;

/// <summary>
/// The layout of the named properties of an object (a hidden class): the keys and the attributes, in insertion order. The
/// values are in the slots of the object, at the position of their key. The objects that get the same properties in the
/// same order share their shape, so the inline caches of the interpreter can remember where a property is by remembering
/// the shape (<see cref="InlineCache"/>).
/// </summary>
/// <remarks>
/// <para>
/// A shape is immutable: adding a property moves the object to a child shape (a transition, cached in the parent). The
/// objects whose properties are deleted or reconfigured, or that have many properties, use a <see cref="PropertyTable"/>
/// of their own instead (the dictionary mode).
/// </para>
/// <para>
/// The empty shapes (<see cref="EmptyOrdinary"/>...) are static: they have no transitions. The shapes with properties are
/// created per engine (<see cref="ShapeRoots"/>), so the transition trees are not shared between threads and are freed
/// with their engine.
/// </para>
/// <para>
/// A shape references its parent, and most of its children weakly (<see cref="TransitionTable"/>): the shapes of the
/// property names a script creates (identifiers used as keys) are collected with their objects, while the objects, the
/// inline caches and the caches of the engine keep the shapes in use.
/// </para>
/// </remarks>
internal sealed class Shape : PropertyMap
{
    /// <summary>The number of properties above which an object uses a property table (the shapes of objects used as maps would never be shared).</summary>
    public const int MaxPropertyCount = 64;

    // The keys are compared linearly up to this count, then with the index of the table
    private const int LinearSearchMaxCount = 8;

    // The largest number of slots allocated at once for the first properties of an object (ExpectedSlotCount): the objects
    // of a constructor or of an object literal (e.g. an options object) get their slots at once, without growing them
    private const int MaxExpectedSlotCount = 8;

    /// <summary>The shape of the ordinary objects without named properties.</summary>
    public static readonly Shape EmptyOrdinary = new(ShapeKind.Ordinary);

    /// <summary>The shape of the arrays without named properties (other than length).</summary>
    public static readonly Shape EmptyArray = new(ShapeKind.Array);

    /// <summary>The shape of the objects whose array indices are exotic (String objects, arguments objects, typed arrays, the host objects of <see cref="JsHostObject.HasOrdinaryNonIndexProperties"/>) without named properties.</summary>
    public static readonly Shape EmptyIndexedExotic = new(ShapeKind.IndexedExotic);

    // The keys and attributes of the properties in insertion order. A child shape shares the table of its parent when it is
    // the first to extend it (the table then has more entries than this shape: only the first Count entries belong to it).
    private readonly ShapeTable? _table;

    // The transitions: the first one inline (most shapes have one child), the others in a dictionary. The first one is not
    // weak: a shape keeps at most one chain of MaxPropertyCount shapes alive
    private Shape? _transition;
    private TransitionTable? _transitions;

    private Shape(ShapeKind kind, JsEngine? owner = null)
        : base(owner)
    {
        Kind = kind;
    }

    private Shape(Shape parent, ShapeTable table)
        : base(parent.Owner)
    {
        Kind = parent.Kind;
        Parent = parent;
        _table = table;
        Count = parent.Count + 1;
        LazySlot = (table.Flags[parent.Count] & PropertyFlags.Lazy) != 0 ? parent.Count : parent.LazySlot;
    }

    /// <summary>Gets the kind of the objects that use the shape (the root of the tree).</summary>
    public ShapeKind Kind { get; }

    /// <summary>Gets the shape without the last property, if any.</summary>
    public Shape? Parent { get; }

    /// <summary>Gets the number of properties (and the number of slots used by the objects).</summary>
    public int Count { get; }

    /// <summary>
    /// Gets the slot of the property whose value is not created yet (<see cref="PropertyFlags.Lazy"/>: the prototype
    /// property of a function), or -1. At most one property of a shape is lazy.
    /// </summary>
    public int LazySlot { get; } = -1;

    /// <summary>
    /// Gets the shape an object moves to when the value of its lazy property is created: the same keys in the same slots,
    /// without <see cref="PropertyFlags.Lazy"/>. It is the shape itself when it has no lazy property.
    /// </summary>
    /// <remarks>
    /// The two states have different shapes, so the inline caches tell them apart without another check: a cache never
    /// remembers the slot of a lazy property.
    /// </remarks>
    public Shape Resolved
    {
        get
        {
            if (LazySlot < 0)
                return this;

            if (field is null)
            {
                // The other shape has as many properties, so it exists too (MaxPropertyCount)
                var last = Count - 1;
                field = Parent!.Resolved.AddProperty(GetKey(last), GetFlags(last) & ~PropertyFlags.Lazy)
                    ?? throw new InvalidOperationException("The shape cannot be created");
            }

            return field;
        }
    }

    /// <summary>
    /// Gets the shape an object without a lazy property moves to when it is frozen: the same keys in the same slots, whose
    /// properties are not configurable, and not writable for the data properties.
    /// </summary>
    public Shape Frozen => field ??= WithoutFlags(PropertyFlags.Configurable | PropertyFlags.Writable);

    /// <summary>Gets the shape an object without a lazy property moves to when it is sealed: the same keys in the same slots, whose properties are not configurable.</summary>
    public Shape GetSealed() => WithoutFlags(PropertyFlags.Configurable);

    private Shape WithoutFlags(PropertyFlags removed)
    {
        // From the root, and not from the same shape of the parent: the shapes in between are found by their transitions
        var shape = this;
        while (shape.Parent is { } parent)
        {
            shape = parent;
        }

        for (var i = 0; i < Count; i++)
        {
            // The other shape has as many properties, so it exists too (MaxPropertyCount)
            shape = shape.AddProperty(GetKey(i), GetFlags(i) & ~removed) ?? throw new InvalidOperationException("The shape cannot be created");
        }

        return shape;
    }

    /// <summary>Gets whether no property has one of the attributes.</summary>
    public bool HasNoFlag(PropertyFlags flags)
    {
        if (_table is null)
            return true;

        foreach (var value in _table.Flags.AsSpan(0, Count))
        {
            if ((value & flags) != 0)
                return false;
        }

        return true;
    }

    /// <summary>Gets whether the shape is one of the static empty shapes (it has no transitions).</summary>
    public bool IsStaticRoot => ReferenceEquals(this, GetStaticRoot(Kind));

    /// <summary>Gets the key of a property.</summary>
    public PropertyKey GetKey(int slot) => _table!.Keys[slot];

    /// <summary>Gets the attributes of a property.</summary>
    public PropertyFlags GetFlags(int slot) => _table!.Flags[slot];

    /// <summary>Gets the key of a property whose key is a string, as a string value (cached: a for-in loop returns the same values each time).</summary>
    public JsString GetKeyString(int slot)
    {
        var table = _table!;
        var strings = table.KeyStrings;
        if (strings is null || strings.Length <= slot)
        {
            var resized = new JsString?[table.Keys.Length];
            strings?.CopyTo(resized, 0);
            table.KeyStrings = strings = resized;
        }

        return strings[slot] ??= JsString.Create(table.Keys[slot].AsString());
    }

    /// <summary>Gets the slot of a property, or -1.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public int Find(in PropertyKey key)
    {
        var table = _table;
        if (table is null)
            return -1;

        if (table.Index is { } index)
            return index.TryGetValue(key, out var slot) && slot < Count ? slot : -1;

        var keys = table.Keys;
        var count = Count;
        for (var i = 0; i < count; i++)
        {
            if (keys[i].Equals(key))
                return i;
        }

        return -1;
    }

    /// <summary>Gets the shape with one more property (the key must not be in the shape), or null when the object must use a property table.</summary>
    public Shape? AddProperty(in PropertyKey key, PropertyFlags flags)
    {
        if (Count >= MaxPropertyCount)
            return null;

        if (IsStaticRoot)
        {
            // The static empty shapes have no transitions: the shapes with properties belong to the engine
            var roots = JsEngine.Current?.ShapeRoots;
            if (roots is null)
                return null;

            return roots.GetRoot(Kind).AddProperty(key, flags);
        }

        if (_transition is { } transition && transition.Count == Count + 1 && transition.GetFlags(Count) == flags && transition.GetKey(Count).Equals(key))
            return transition;

        var transitionKey = new TransitionKey(key, flags);
        if (_transitions?.Find(transitionKey) is { } existing)
            return existing;

        var child = new Shape(this, ShapeTable.Append(_table, Count, key, flags));
        if (_transition is null)
        {
            _transition = child;
        }
        else
        {
            (_transitions ??= new()).Add(transitionKey, child, isWeak: !Owner!.ShapeRoots.TryUseStrongTransition());
        }

        // The objects that reach a shape usually get as many properties as the objects that reached it before. Only the
        // first counts matter (GetSlotsLength allocates at most MaxExpectedSlotCount slots at once): the walk stops early,
        // it would be quadratic in the number of properties of an object.
        var expected = Math.Min(child.Count, MaxExpectedSlotCount);
        for (var shape = this; shape is not null && shape.ExpectedSlotCount < expected; shape = shape.Parent)
        {
            shape.ExpectedSlotCount = expected;
        }

        return child;
    }

    /// <summary>
    /// Gets the number of slots to allocate for an object that reaches the shape: the largest number of properties of the
    /// shapes that descend from it, at most 8 (the objects of a constructor or of an object literal get their slots at once).
    /// </summary>
    public int ExpectedSlotCount { get; private set; }

    /// <summary>
    /// Gets the length of the slots of an object that gets this shape and has <paramref name="currentLength"/> slots: the
    /// expected count for the first slots (at most 8: some objects that reach the shape may get many more properties),
    /// then twice the length.
    /// </summary>
    public int GetSlotsLength(int currentLength)
    {
        if (currentLength == 0)
            return Math.Max(Count, Math.Clamp(ExpectedSlotCount, 1, MaxExpectedSlotCount));

        return Math.Max(Count, currentLength * 2);
    }

    /// <summary>Creates the empty shape of an engine for a kind of objects (the parent of its shapes with properties).</summary>
    internal static Shape CreateRoot(ShapeKind kind, JsEngine owner) => new(kind, owner);

    private static Shape GetStaticRoot(ShapeKind kind)
    {
        return kind switch
        {
            ShapeKind.Array => EmptyArray,
            ShapeKind.IndexedExotic => EmptyIndexedExotic,
            _ => EmptyOrdinary,
        };
    }

    private readonly record struct TransitionKey(PropertyKey Key, PropertyFlags Flags);

    /// <summary>The transitions of a shape, except the first one.</summary>
    private sealed class TransitionTable
    {
        // The children: a Shape, or a WeakReference<Shape>
        private readonly Dictionary<TransitionKey, object> _shapes = [];

        // The number of transitions from which the ones to collected shapes are removed
        private int _cleanupCount = 32;

        public Shape? Find(in TransitionKey key)
        {
            if (!_shapes.TryGetValue(key, out var value))
                return null;

            if (value is Shape shape)
                return shape;

            return ((WeakReference<Shape>)value).TryGetTarget(out var target) ? target : null;
        }

        /// <summary>Adds the transition to a new shape. The key can be in the table, when its shape was collected.</summary>
        public void Add(in TransitionKey key, Shape shape, bool isWeak)
        {
            if (!isWeak)
            {
                _shapes[key] = shape;
                return;
            }

            if (_shapes.TryGetValue(key, out var value) && value is WeakReference<Shape> reference)
            {
                reference.SetTarget(shape);
                return;
            }

            if (_shapes.Count >= _cleanupCount)
            {
                foreach (var (existingKey, existing) in _shapes)
                {
                    if (existing is WeakReference<Shape> existingReference && !existingReference.TryGetTarget(out _))
                    {
                        _shapes.Remove(existingKey);
                    }
                }

                _cleanupCount = Math.Max(32, _shapes.Count * 2);
            }

            _shapes.Add(key, new WeakReference<Shape>(shape));
        }
    }

    /// <summary>The keys and attributes of a branch of shapes (shared by a shape and its first descendants).</summary>
    private sealed class ShapeTable
    {
        public PropertyKey[] Keys = [];
        public PropertyFlags[] Flags = [];
        public int Count;
        public Dictionary<PropertyKey, int>? Index;

        // The string values of the keys (for-in), created when they are requested
        public JsString?[]? KeyStrings;

        /// <summary>Adds a property to the table of a shape whose count is <paramref name="count"/>: in place when the shape is the last owner of the table, in a copy otherwise.</summary>
        public static ShapeTable Append(ShapeTable? table, int count, in PropertyKey key, PropertyFlags flags)
        {
            if (table is null || table.Count != count)
            {
                // A new branch: copy the entries of the shape
                var copy = new ShapeTable
                {
                    Keys = new PropertyKey[Math.Max(4, count * 2)],
                    Flags = new PropertyFlags[Math.Max(4, count * 2)],
                };

                if (table is not null)
                {
                    Array.Copy(table.Keys, copy.Keys, count);
                    Array.Copy(table.Flags, copy.Flags, count);
                }

                copy.Count = count;
                if (count > LinearSearchMaxCount)
                {
                    copy.Index = new Dictionary<PropertyKey, int>(count * 2);
                    for (var i = 0; i < count; i++)
                    {
                        copy.Index[copy.Keys[i]] = i;
                    }
                }

                table = copy;
            }

            if (table.Count == table.Keys.Length)
            {
                Array.Resize(ref table.Keys, table.Count * 2);
                Array.Resize(ref table.Flags, table.Count * 2);
            }

            table.Keys[table.Count] = key;
            table.Flags[table.Count] = flags;
            table.Count++;
            if (table.Index is not null)
            {
                table.Index[key] = table.Count - 1;
            }
            else if (table.Count > LinearSearchMaxCount)
            {
                table.Index = new Dictionary<PropertyKey, int>(table.Count * 2);
                for (var i = 0; i < table.Count; i++)
                {
                    table.Index[table.Keys[i]] = i;
                }
            }

            return table;
        }
    }
}

/// <summary>The kinds of objects that can share shapes: the objects whose named properties are all ordinary.</summary>
internal enum ShapeKind : byte
{
    /// <summary>The ordinary objects (and the exotic objects whose named properties are ordinary, e.g. functions).</summary>
    Ordinary,

    /// <summary>The arrays: length is exotic.</summary>
    Array,

    /// <summary>The String objects and the arguments objects: the array indices are exotic.</summary>
    IndexedExotic,
}

/// <summary>The empty shapes of an engine: the roots of its transition trees.</summary>
internal sealed class ShapeRoots(JsEngine owner)
{
    // The first transitions of the engine are not weak: most scripts create few shapes, and a weak reference is an object to
    // finalize
    private const int MaxStrongTransitionCount = 256;
    private int _strongTransitionCount;

    private readonly Shape _ordinary = Shape.CreateRoot(ShapeKind.Ordinary, owner);
    private readonly Shape _array = Shape.CreateRoot(ShapeKind.Array, owner);
    private readonly Shape _indexedExotic = Shape.CreateRoot(ShapeKind.IndexedExotic, owner);

    /// <summary>Gets whether a new transition can keep its shape alive.</summary>
    public bool TryUseStrongTransition()
    {
        if (_strongTransitionCount >= MaxStrongTransitionCount)
            return false;

        _strongTransitionCount++;
        return true;
    }

    public Shape GetRoot(ShapeKind kind)
    {
        return kind switch
        {
            ShapeKind.Array => _array,
            ShapeKind.IndexedExotic => _indexedExotic,
            _ => _ordinary,
        };
    }
}

/// <summary>The storage of the named properties of an object: a shared <see cref="Shape"/>, or a <see cref="PropertyTable"/> of its own (dictionary mode).</summary>
internal abstract class PropertyMap(JsEngine? owner)
{
    private int _cacheHash;

    /// <summary>Gets the engine of the objects that use the map, or null when it is not known (the static empty shapes, a table created without an engine).</summary>
    public JsEngine? Owner { get; } = owner;

    /// <summary>Gets a hash of the identity of the map for the megamorphic inline caches (<see cref="MegamorphicCache"/>); never 0.</summary>
    public int CacheHash
    {
        get
        {
            var hash = _cacheHash;
            if (hash == 0)
            {
                _cacheHash = hash = RuntimeHelpers.GetHashCode(this) | 1;
            }

            return hash;
        }
    }
}
