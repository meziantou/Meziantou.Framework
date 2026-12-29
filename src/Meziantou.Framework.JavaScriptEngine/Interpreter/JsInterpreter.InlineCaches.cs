using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using Meziantou.Framework.JavaScriptEngine.Modules;

namespace Meziantou.Framework.JavaScriptEngine.Interpreter;

/// <summary>The property accesses with an inline cache (<see cref="PropertyCacheEntry"/>): the fast path, then the lookup that fills the cache.</summary>
internal static partial class JsInterpreter
{
    // A site that missed this many times because of a new kind of receiver becomes megamorphic: each miss allocated an entry
    private const int MaxCacheMisses = 16;

    // A site whose entries were invalidated this many times (a prototype keeps changing) is suspended: it is not filled
    // again until the epoch of the engine is the same for a number of accesses
    private const int MaxCacheRefills = 16;
    private const byte StableAccessesToResume = 16;

    /// <summary>
    /// Stores the entry of a cache after a miss: it is the first entry of the chain of the site, followed by the previous
    /// entries (the site becomes megamorphic when it sees too many receivers, or misses too often).
    /// </summary>
    private static void StoreCacheEntry(Frame frame, int cache, PropertyCacheEntry entry, in PropertyKey key)
    {
        if (!TryCountCacheMiss(frame, cache, entry, key))
            return;

        var caches = frame.Caches;
        var previous = caches[cache];
        if (!AppendPreviousEntries(entry, previous, frame.Realm.Engine.InlineCacheEpoch))
        {
            caches[cache] = PropertyCacheEntry.CreateMegamorphic(key);
            return;
        }

        caches[cache] = entry;
    }

    /// <summary>
    /// Counts a miss of a site in its new entry. A new entry for a receiver that the site already knows, whose previous entry
    /// was invalidated (e.g. a script adds methods to a prototype while the site runs), is not a miss: the site still
    /// sees the same objects. Returns false when the site misses too often: it is now megamorphic, or suspended.
    /// </summary>
    private static bool TryCountCacheMiss(Frame frame, int cache, PropertyCacheEntry entry, in PropertyKey key)
    {
        var caches = frame.Caches;
        if (caches[cache] is not { } previous)
            return true;

        var isRefill = false;
        var epoch = frame.Realm.Engine.InlineCacheEpoch;
        for (var current = previous; current is not null && !isRefill; current = current.Next)
        {
            isRefill = current.IsStale(epoch) && current.IsReplacedBy(entry);
        }

        entry.Misses = (byte)(isRefill ? previous.Misses : previous.Misses + 1);
        entry.Refills = (byte)(isRefill ? previous.Refills + 1 : previous.Refills);
        if (entry.Misses > MaxCacheMisses)
        {
            caches[cache] = PropertyCacheEntry.CreateMegamorphic(key);
            return false;
        }

        if (entry.Refills > MaxCacheRefills)
        {
            caches[cache] = PropertyCacheEntry.CreateSuspended(key, epoch);
            return false;
        }

        return true;
    }

    /// <summary>
    /// Appends the entries of the previous chain of a site to its new entry: the valid ones, then the invalidated ones while
    /// there is room (the site knows their receivers, see <see cref="TryCountCacheMiss"/>). Returns false when there are too
    /// many valid entries: the last ones are not in the chain.
    /// </summary>
    private static bool AppendPreviousEntries(PropertyCacheEntry entry, PropertyCacheEntry? previous, int epoch)
    {
        // The stored entries are immutable: the entries kept from the previous chain are copied
        var count = 1;
        var last = entry;
        for (var pass = 0; pass < 2; pass++)
        {
            var isStale = pass == 1;
            for (var current = previous; current is not null; current = current.Next)
            {
                if (current.IsStale(epoch) != isStale || current.IsReplacedBy(entry))
                    continue;

                if (++count > InlineCache.MaxPolymorphicEntries)
                    return isStale;

                var copy = current.CloneWithoutNext();
                last.Next = copy;
                last = copy;
            }
        }

        return true;
    }

    /// <summary>
    /// Gets whether a site does not use its own entries, given its first one: it is megamorphic, or suspended. A suspended
    /// site is resumed (its cache is empty again) once the epoch of the engine is stable.
    /// </summary>
    private static bool IsMegamorphic(Frame frame, int cache, [NotNullWhen(true)] ref PropertyCacheEntry? head)
    {
        if (head is not { Kind: PropertyCacheKind.Megamorphic })
            return false;

        if (!head.IsSuspended || !head.CountStableAccess(frame.Realm.Engine.InlineCacheEpoch, StableAccessesToResume))
            return true;

        head = null;
        frame.Caches[cache] = null;
        return false;
    }

    // ------------------------------------------------------------------------------------------------------------------
    // Get
    // ------------------------------------------------------------------------------------------------------------------

    internal static JsValue GetProperty(Frame frame, int name, int cache, JsValue target)
    {
        if (target.Cell is JsObject obj)
        {
            var entry = frame.Caches[cache];
            if (entry is not null)
            {
                if (ReferenceEquals(obj.Map, entry.Map))
                {
                    if (entry.Kind == PropertyCacheKind.OwnSlot)
                        return obj.Slots![entry.Position];

                    if (entry.Epoch == frame.Realm.Engine.InlineCacheEpoch)
                    {
                        switch (entry.Kind)
                        {
                            case PropertyCacheKind.OwnTable:
                                return obj.GetValueForCache(entry.Position, inTable: true);
                            case PropertyCacheKind.Prototype when ReferenceEquals(obj.PrototypeSlot, entry.Prototype):
                                return entry.Holder!.GetValueForCache(entry.Position, entry.InTable);
                            case PropertyCacheKind.Absent when ReferenceEquals(obj.PrototypeSlot, entry.Prototype):
                                return JsValue.Undefined;
                            case PropertyCacheKind.Accessor when entry.Prototype is null || ReferenceEquals(obj.PrototypeSlot, entry.Prototype):
                                return CallGetter((entry.Holder ?? obj).GetValueForCache(entry.Position, entry.InTable), target);
                            case PropertyCacheKind.ModuleExport when ReferenceEquals(obj, entry.Holder):
                                return entry.ModuleSlots![entry.Position];
                        }
                    }
                }
                else if (entry.Kind == PropertyCacheKind.ArrayLength && obj is JsArray array)
                {
                    return array.Length;
                }
            }

            return GetPropertyMiss(frame, name, cache, obj, target);
        }

        // A primitive value: the length of a string, or a property of the prototype of the primitive (a method)
        if (frame.Caches[cache] is { } primitiveEntry && TryGetPrimitiveFromCache(frame.Realm, primitiveEntry, target, out var primitiveValue))
            return primitiveValue;

        return GetPrimitivePropertyMiss(frame, name, cache, target);
    }

    /// <summary>Reads a property of an object with an entry of a cache: false when the entry does not apply to the object.</summary>
    private static bool TryGetFromCache(PropertyCacheEntry entry, JsObject obj, JsValue target, int epoch, out JsValue value)
    {
        if (ReferenceEquals(obj.Map, entry.Map))
        {
            switch (entry.Kind)
            {
                case PropertyCacheKind.OwnSlot:
                    value = obj.Slots![entry.Position];
                    return true;
                case PropertyCacheKind.OwnTable when entry.Epoch == epoch:
                    value = obj.GetValueForCache(entry.Position, inTable: true);
                    return true;
                case PropertyCacheKind.Prototype when entry.Epoch == epoch && ReferenceEquals(obj.PrototypeSlot, entry.Prototype):
                    value = entry.Holder!.GetValueForCache(entry.Position, entry.InTable);
                    return true;
                case PropertyCacheKind.Absent when entry.Epoch == epoch && ReferenceEquals(obj.PrototypeSlot, entry.Prototype):
                    value = JsValue.Undefined;
                    return true;
                case PropertyCacheKind.Accessor when entry.Epoch == epoch && (entry.Prototype is null || ReferenceEquals(obj.PrototypeSlot, entry.Prototype)):
                    value = CallGetter((entry.Holder ?? obj).GetValueForCache(entry.Position, entry.InTable), target);
                    return true;
                case PropertyCacheKind.ModuleExport when entry.Epoch == epoch && ReferenceEquals(obj, entry.Holder):
                    value = entry.ModuleSlots![entry.Position];
                    return true;
            }
        }
        else if (entry.Kind == PropertyCacheKind.ArrayLength && obj is JsArray array)
        {
            value = array.Length;
            return true;
        }

        value = default;
        return false;
    }

    /// <summary>Reads a property of a primitive value with an entry of a cache: false when the entry does not apply to the value.</summary>
    private static bool TryGetPrimitiveFromCache(JsRealm realm, PropertyCacheEntry entry, JsValue target, out JsValue value)
    {
        if (entry.Kind == PropertyCacheKind.StringLength)
        {
            if (target.Cell is JsString str)
            {
                value = str.Length;
                return true;
            }
        }
        else if (entry.Kind == PropertyCacheKind.PrimitivePrototype && entry.Epoch == realm.Engine.InlineCacheEpoch
            && ReferenceEquals(GetPrimitivePrototypeOrNull(realm, target), entry.Prototype))
        {
            value = entry.Holder!.GetValueForCache(entry.Position, entry.InTable);
            return true;
        }

        value = default;
        return false;
    }

    /// <summary>Gets the prototype of a primitive value (the object of its wrapper), or null for undefined and null.</summary>
    private static JsObject? GetPrimitivePrototypeOrNull(JsRealm realm, JsValue value)
    {
        return value.Cell switch
        {
            JsString => realm.Intrinsics.StringPrototype,
            NumberCell => realm.Intrinsics.NumberPrototype,
            BooleanCell => realm.Intrinsics.BooleanPrototype,
            JsSymbol => realm.Intrinsics.SymbolPrototype,
            JsBigInt => realm.Intrinsics.BigIntPrototype,
            _ => null,
        };
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static JsValue GetPrimitivePropertyMiss(Frame frame, int name, int cache, JsValue target)
    {
        ref readonly var key = ref frame.Code.Keys[name];
        var head = frame.Caches[cache];
        if (IsMegamorphic(frame, cache, ref head))
        {
            // Not cached
        }
        else
        {
            // The other entries of a polymorphic site (the first one was checked)
            for (var entry = head?.Next; entry is not null; entry = entry.Next)
            {
                if (TryGetPrimitiveFromCache(frame.Realm, entry, target, out var value))
                    return value;
            }

            if (target.Cell is JsString && key.Equals(LengthKey))
            {
                StoreCacheEntry(frame, cache, new PropertyCacheEntry { Kind = PropertyCacheKind.StringLength }, key);
            }
            else if (GetPrimitivePrototypeOrNull(frame.Realm, target) is { } prototype && !key.IsArrayIndex)
            {
                // A data property of the prototype chain of the primitive (an accessor needs the primitive as this: not cached)
                var steps = 0;
                for (var holder = prototype; holder is not null; holder = holder.PrototypeSlot)
                {
                    JsEngine.CountCurrentStep(ref steps);
                    if (holder.GetMapForCache(key) is not { } holderMap)
                        break;

                    if (holder.TryFindOwnForCache(key, out var position, out var flags))
                    {
                        if ((flags & PropertyFlags.Accessor) == 0)
                        {
                            for (var dependency = prototype; dependency is not null; dependency = dependency.PrototypeSlot)
                            {
                                dependency.MarkInlineCachePrototype();
                                if (ReferenceEquals(dependency, holder))
                                    break;
                            }

                            StoreCacheEntry(frame, cache, new PropertyCacheEntry
                            {
                                Kind = PropertyCacheKind.PrimitivePrototype,
                                Prototype = prototype,
                                Holder = holder,
                                Position = position,
                                InTable = holderMap is PropertyTable,
                                Epoch = frame.Realm.Engine.InlineCacheEpoch,
                            }, key);
                        }

                        break;
                    }
                }
            }
        }

        return GetPropertyOfPrimitive(frame.Realm, target, key);
    }

    private static JsValue CallGetter(JsValue accessor, JsValue receiver)
    {
        var getter = ((AccessorPair)accessor.Cell!).Getter;

        // The length of a typed array is read at each iteration of the loops: the getter is not called, it has no side effect
        if (receiver.Cell is JsTypedArray typedArray && getter.Cell is JsBuiltinFunction function && function.HasCallback(TypedArrayBuiltins.LengthGetter))
            return typedArray.GetLengthOrZero();

        return getter.IsUndefined ? JsValue.Undefined : getter.AsObject().Call(receiver, []);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static JsValue GetPropertyMiss(Frame frame, int name, int cache, JsObject obj, JsValue target)
    {
        ref readonly var key = ref frame.Code.Keys[name];
        var head = frame.Caches[cache];

        // The first read of the prototype of a function changes its shape: the site may know the new one
        if (obj.EvaluateLazySlotForCache(key) && head is not null && TryGetFromCache(head, obj, target, frame.Realm.Engine.InlineCacheEpoch, out var lazyValue))
            return lazyValue;

        if (IsMegamorphic(frame, cache, ref head))
            return GetPropertyMegamorphic(frame.Realm.Engine, head, obj, key, target);

        // The other entries of a polymorphic site (the first one was checked)
        for (var current = head?.Next; current is not null; current = current.Next)
        {
            if (TryGetFromCache(current, obj, target, frame.Realm.Engine.InlineCacheEpoch, out var value))
                return value;
        }

        // The value of an export is read first: it evaluates a deferred module, and throws when the binding is not
        // initialized (a cached binding is initialized)
        if (obj is ModuleNamespaceObject ns)
        {
            var exportValue = ns.Get(key, target);
            if (ns.CreateGetEntry(key, frame.Realm.Engine.InlineCacheEpoch) is { } exportEntry)
            {
                StoreCacheEntry(frame, cache, exportEntry, key);
            }

            return exportValue;
        }

        if (CreateGetEntry(obj, key, frame.Realm.Engine.InlineCacheEpoch) is { } entry)
        {
            StoreCacheEntry(frame, cache, entry, key);
        }

        return obj.Get(key, target);
    }

    /// <summary>
    /// GetValue of an element access (<c>obj[key]</c>) with an inline cache for the string and symbol keys: the entries of the
    /// site are found by the instance of the key and the map of the receiver (no conversion to a property key, nor
    /// comparison of strings).
    /// </summary>
    private static JsValue GetElement(Frame frame, int cache, JsValue target, JsValue keyValue)
    {
        if (keyValue.IsNumber)
            return GetIndexedElement(frame, target, keyValue);

        if (keyValue.Cell is JsString or JsSymbol && target.Cell is JsObject obj)
        {
            var keyCell = keyValue.Cell;
            var entry = frame.Caches[cache];
            if (entry is not null && ReferenceEquals(entry.ElementKey, keyCell) && TryGetFromCache(entry, obj, target, frame.Realm.Engine.InlineCacheEpoch, out var value))
                return value;

            return GetElementMiss(frame, cache, obj, target, keyCell);
        }

        return GetElement(frame.Realm, target, keyValue);
    }

    /// <summary>GetElement with a number key: the array indices of JsArray.Get and JsTypedArray.Get, without the property key and the virtual call.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static JsValue GetIndexedElement(Frame frame, JsValue target, JsValue keyValue)
    {
        var number = keyValue.NumberValue;
        var index = (uint)number;
        if (index == number)
        {
            if (target.Cell is JsArray array)
            {
                if (array.TryGetDenseElement(index, out var element))
                    return element;
            }
            else if (target.Cell is JsTypedArray typedArray)
            {
                return typedArray.GetElementOrUndefined(index);
            }
        }

        return GetElement(frame.Realm, target, keyValue);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static JsValue GetElementMiss(Frame frame, int cache, JsObject obj, JsValue target, JsCell keyCell)
    {
        var key = JsOperations.ToPropertyKey(new JsValue(keyCell));
        var head = frame.Caches[cache];
        if (key.IsArrayIndex || IsMegamorphic(frame, cache, ref head))
            return obj.Get(key, target);

        // The other entries of a polymorphic site (the first one was checked)
        var epoch = frame.Realm.Engine.InlineCacheEpoch;
        for (var current = head?.Next; current is not null; current = current.Next)
        {
            if (ReferenceEquals(current.ElementKey, keyCell) && TryGetFromCache(current, obj, target, epoch, out var value))
                return value;
        }

        if (CreateGetEntry(obj, key, epoch) is { } entry)
        {
            entry.ElementKey = keyCell;
            StoreElementCacheEntry(frame, cache, entry, key);
        }

        return obj.Get(key, target);
    }

    /// <summary>
    /// Stores the entry of an element access after a miss, before the previous entries that are still valid (an entry
    /// applies to a key and a map: a site that reads several keys of the same objects has an entry per key). The site is
    /// not cached anymore when it misses too often (e.g. the keys are new strings).
    /// </summary>
    private static void StoreElementCacheEntry(Frame frame, int cache, PropertyCacheEntry entry, in PropertyKey key)
    {
        if (!TryCountCacheMiss(frame, cache, entry, key))
            return;

        // The last entries are dropped when there are too many of them
        AppendPreviousEntries(entry, frame.Caches[cache], frame.Realm.Engine.InlineCacheEpoch);
        frame.Caches[cache] = entry;
    }

    /// <summary>A Get of a megamorphic site: the entries are in the cache of the engine.</summary>
    private static JsValue GetPropertyMegamorphic(JsEngine engine, PropertyCacheEntry site, JsObject obj, in PropertyKey key, JsValue target)
    {
        var megamorphicCache = engine.MegamorphicCache;
        if (obj.Map is { } map && megamorphicCache.FindGet(map, obj.PrototypeSlot, key, site.KeyHash) is { } cached && TryGetFromCache(cached, obj, target, engine.InlineCacheEpoch, out var value))
            return value;

        if (obj is JsArray array && key.Equals(LengthKey))
            return array.Length;

        // The entry is valid for the object: it gives the value without a second lookup
        if (CreateGetEntry(obj, key, engine.InlineCacheEpoch) is { Map: not null } entry)
        {
            megamorphicCache.StoreGet(entry, obj.PrototypeSlot, key, site.KeyHash);
            if (TryGetFromCache(entry, obj, target, engine.InlineCacheEpoch, out value))
                return value;
        }

        return obj.Get(key, target);
    }

    /// <summary>Finds a property for a Get with an inline cache; null when the access cannot be cached.</summary>
    private static PropertyCacheEntry? CreateGetEntry(JsObject obj, in PropertyKey key, int epoch)
    {
        if (obj is JsArray && key.Equals(LengthKey))
            return new PropertyCacheEntry { Kind = PropertyCacheKind.ArrayLength };

        var map = obj.GetMapForCache(key);
        if (map is null)
            return null;

        int position;
        PropertyFlags flags;
        if (obj.TryFindOwnForCache(key, out position, out flags))
        {
            var ownInTable = map is PropertyTable;
            if (ownInTable)
            {
                obj.MarkInlineCacheHolder();
            }

            if ((flags & PropertyFlags.Accessor) != 0)
                return new PropertyCacheEntry { Map = map, Kind = PropertyCacheKind.Accessor, Position = position, InTable = ownInTable, Epoch = epoch };

            if (!ownInTable)
                return new PropertyCacheEntry { Map = map, Kind = PropertyCacheKind.OwnSlot, Position = position };

            return new PropertyCacheEntry { Map = map, Kind = PropertyCacheKind.OwnTable, Position = position, Epoch = epoch };
        }

        var steps = 0;
        var prototype = obj.PrototypeSlot;
        for (var holder = prototype; holder is not null; holder = holder.PrototypeSlot)
        {
            JsEngine.CountCurrentStep(ref steps);
            var holderMap = holder.GetMapForCache(key);
            if (holderMap is null)
                return null;

            if (holder.TryFindOwnForCache(key, out position, out flags))
            {
                MarkPrototypes(obj, map, holder);
                return new PropertyCacheEntry
                {
                    Map = map,
                    Kind = (flags & PropertyFlags.Accessor) != 0 ? PropertyCacheKind.Accessor : PropertyCacheKind.Prototype,
                    Prototype = prototype,
                    Holder = holder,
                    Position = position,
                    InTable = holderMap is PropertyTable,
                    Epoch = epoch,
                };
            }
        }

        // The property is not in the receiver nor in its prototypes (e.g. an optional member of an options object)
        MarkPrototypes(obj, map, last: null);
        return new PropertyCacheEntry { Map = map, Kind = PropertyCacheKind.Absent, Prototype = prototype, Epoch = epoch };
    }

    /// <summary>Marks the objects an entry depends on: the prototypes of the receiver up to the holder (included), and the receiver when it is in dictionary mode.</summary>
    private static void MarkPrototypes(JsObject receiver, PropertyMap receiverMap, JsObject? last)
    {
        if (receiverMap is PropertyTable)
        {
            receiver.MarkInlineCachePrototype();
        }

        for (var prototype = receiver.PrototypeSlot; prototype is not null; prototype = prototype.PrototypeSlot)
        {
            prototype.MarkInlineCachePrototype();
            if (ReferenceEquals(prototype, last))
                break;
        }
    }

    // ------------------------------------------------------------------------------------------------------------------
    // Set
    // ------------------------------------------------------------------------------------------------------------------

    internal static void SetProperty(Frame frame, int name, int cache, JsValue target, JsValue value)
    {
        if (target.Cell is JsObject obj && frame.Caches[cache] is { } entry && ReferenceEquals(obj.Map, entry.Map))
        {
            switch (entry.Kind)
            {
                case PropertyCacheKind.OwnSlot:
                    JsValue.Store(ref obj.Slots![entry.Position], value);
                    return;
                case PropertyCacheKind.Add when ReferenceEquals(obj.PrototypeSlot, entry.Prototype) && entry.Epoch == frame.Realm.Engine.InlineCacheEpoch && obj.IsExtensibleSlot && ReferenceEquals(entry.Engine, frame.Realm.Engine):
                    obj.AddPropertyForCache(entry.NextShape!, value);
                    return;
                case PropertyCacheKind.OwnTable when entry.Epoch == frame.Realm.Engine.InlineCacheEpoch:
                    obj.SetValueForCache(entry.Position, inTable: true, value);
                    return;
                case PropertyCacheKind.Accessor when entry.Epoch == frame.Realm.Engine.InlineCacheEpoch && (entry.Prototype is null || ReferenceEquals(obj.PrototypeSlot, entry.Prototype)):
                    if (TryCallSetter((entry.Holder ?? obj).GetValueForCache(entry.Position, entry.InTable), target, value))
                        return;

                    break;
            }
        }

        SetPropertyMiss(frame, name, cache, target, value);
    }

    /// <summary>Writes a property of an object with an entry of a cache: false when the entry does not apply to the object.</summary>
    private static bool TrySetFromCache(PropertyCacheEntry entry, JsObject obj, JsValue target, JsValue value, JsEngine engine)
    {
        if (!ReferenceEquals(obj.Map, entry.Map))
            return false;

        switch (entry.Kind)
        {
            case PropertyCacheKind.OwnSlot:
                JsValue.Store(ref obj.Slots![entry.Position], value);
                return true;
            case PropertyCacheKind.Add when ReferenceEquals(obj.PrototypeSlot, entry.Prototype) && entry.Epoch == engine.InlineCacheEpoch && obj.IsExtensibleSlot && ReferenceEquals(entry.Engine, engine):
                obj.AddPropertyForCache(entry.NextShape!, value);
                return true;
            case PropertyCacheKind.OwnTable when entry.Epoch == engine.InlineCacheEpoch:
                obj.SetValueForCache(entry.Position, inTable: true, value);
                return true;
            case PropertyCacheKind.Accessor when entry.Epoch == engine.InlineCacheEpoch && (entry.Prototype is null || ReferenceEquals(obj.PrototypeSlot, entry.Prototype)):
                return TryCallSetter((entry.Holder ?? obj).GetValueForCache(entry.Position, entry.InTable), target, value);
        }

        return false;
    }

    /// <summary>
    /// Calls the setter of an accessor property with the receiver of the Set (OrdinarySetWithOwnDescriptor): false when the
    /// accessor has no setter (the Set fails: the slow path throws the TypeError of strict mode code).
    /// </summary>
    private static bool TryCallSetter(JsValue accessor, JsValue receiver, JsValue value)
    {
        var setter = ((AccessorPair)accessor.Cell!).Setter;
        if (setter.IsUndefined)
            return false;

        setter.AsObject().Call(receiver, [value]);
        return true;
    }

    /// <summary>Gets whether the accessor property at a position of an object has a setter.</summary>
    private static bool HasSetter(JsObject holder, int position, bool inTable) => !((AccessorPair)holder.GetValueForCache(position, inTable).Cell!).Setter.IsUndefined;

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void SetPropertyMiss(Frame frame, int name, int cache, JsValue target, JsValue value)
    {
        ref readonly var key = ref frame.Code.Keys[name];
        if (target.Cell is JsObject obj)
        {
            var engine = frame.Realm.Engine;
            var head = frame.Caches[cache];

            // The prototype of a function is replaced before it was created (F.prototype = ...): the site may know the new shape
            if (obj.SkipLazySlotForSet(key) && head is not null && TrySetFromCache(head, obj, target, value, engine))
                return;

            if (IsMegamorphic(frame, cache, ref head))
            {
                var megamorphicCache = engine.MegamorphicCache;
                if (obj.Map is { } map && megamorphicCache.FindSet(map, obj.PrototypeSlot, key, head.KeyHash) is { } cached && TrySetFromCache(cached, obj, target, value, engine))
                    return;

                if (CreateSetEntry(obj, key, engine) is { Map: not null } megamorphicEntry)
                {
                    megamorphicCache.StoreSet(megamorphicEntry, obj.PrototypeSlot, key, head.KeyHash);
                }
            }
            else
            {
                // The other entries of a polymorphic site (the first one was checked)
                for (var current = head?.Next; current is not null; current = current.Next)
                {
                    if (TrySetFromCache(current, obj, target, value, engine))
                        return;
                }

                if (CreateSetEntry(obj, key, engine) is { } entry)
                {
                    StoreCacheEntry(frame, cache, entry, key);
                }
            }
        }

        SetPropertyOfValue(target, key, value, frame.IsStrict);
    }

    /// <summary>Finds where a Set stores a property, for an inline cache (before the Set); null when the access cannot be cached.</summary>
    /// <remarks>
    /// An accessor property, of the receiver or of a prototype, is cached as for a Get (<see cref="CreateGetEntry"/>): its
    /// setter is called with the receiver. An accessor without setter is not cached (the Set fails).
    /// </remarks>
    private static PropertyCacheEntry? CreateSetEntry(JsObject obj, in PropertyKey key, JsEngine engine)
    {
        var map = obj.GetMapForCache(key);
        if (map is null)
            return null;

        if (obj.TryFindOwnForCache(key, out var position, out var flags))
        {
            var ownInTable = map is PropertyTable;
            if ((flags & PropertyFlags.Accessor) != 0)
            {
                if (!HasSetter(obj, position, ownInTable))
                    return null;

                if (ownInTable)
                {
                    obj.MarkInlineCacheHolder();
                }

                return new PropertyCacheEntry { Map = map, Kind = PropertyCacheKind.Accessor, Position = position, InTable = ownInTable, Epoch = engine.InlineCacheEpoch };
            }

            if ((flags & PropertyFlags.Writable) == 0)
                return null;

            if (!ownInTable)
                return new PropertyCacheEntry { Map = map, Kind = PropertyCacheKind.OwnSlot, Position = position };

            obj.MarkInlineCacheHolder();
            return new PropertyCacheEntry { Map = map, Kind = PropertyCacheKind.OwnTable, Position = position, Epoch = engine.InlineCacheEpoch };
        }

        // The first prototype that has the property decides: its setter is called, a read-only property fails, and a
        // writable data property (or no property) adds the property to the receiver
        var prototype = obj.PrototypeSlot;
        JsObject? last = null;
        var steps = 0;
        for (var holder = prototype; holder is not null; holder = holder.PrototypeSlot)
        {
            JsEngine.CountCurrentStep(ref steps);
            var holderMap = holder.GetMapForCache(key);
            if (holderMap is null)
                return null;

            last = holder;
            if (holder.TryFindOwnForCache(key, out position, out flags))
            {
                if ((flags & PropertyFlags.Accessor) != 0)
                {
                    var inTable = holderMap is PropertyTable;
                    if (!HasSetter(holder, position, inTable))
                        return null;

                    MarkPrototypes(obj, map, holder);
                    return new PropertyCacheEntry
                    {
                        Map = map,
                        Kind = PropertyCacheKind.Accessor,
                        Prototype = prototype,
                        Holder = holder,
                        Position = position,
                        InTable = inTable,
                        Epoch = engine.InlineCacheEpoch,
                    };
                }

                if ((flags & PropertyFlags.Writable) == 0)
                    return null;

                break;
            }
        }

        // A new property: a transition of the shape
        if (map is not Shape shape || !obj.IsExtensibleSlot || shape.AddProperty(key, PropertyFlags.Default) is not { } next)
            return null;

        MarkPrototypes(obj, map, last);
        return new PropertyCacheEntry { Map = map, Kind = PropertyCacheKind.Add, Prototype = obj.PrototypeSlot, NextShape = next, Epoch = engine.InlineCacheEpoch, Engine = engine };
    }

    // ------------------------------------------------------------------------------------------------------------------
    // Object literals
    // ------------------------------------------------------------------------------------------------------------------

    /// <summary>CreateDataPropertyOrThrow of a property of an object literal.</summary>
    private static void DefineField(Frame frame, int name, int cache, JsValue target, JsValue value)
    {
        var obj = (JsObject)target.Cell!;
        if (frame.Caches[cache] is { } entry && ReferenceEquals(obj.Map, entry.Map) && obj.IsOrdinaryExtensible && ReferenceEquals(entry.Engine, frame.Realm.Engine))
        {
            obj.AddPropertyForCache(entry.NextShape!, value);
            return;
        }

        DefineFieldMiss(frame, name, cache, obj, value);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void DefineFieldMiss(Frame frame, int name, int cache, JsObject obj, JsValue value)
    {
        ref readonly var key = ref frame.Code.Keys[name];
        var head = frame.Caches[cache];
        if (!obj.IsExotic && head is not { Kind: PropertyCacheKind.Megamorphic })
        {
            // The other entries of a polymorphic site (the first one was checked)
            var engine = frame.Realm.Engine;
            for (var current = head?.Next; current is not null; current = current.Next)
            {
                if (ReferenceEquals(obj.Map, current.Map) && obj.IsExtensibleSlot && ReferenceEquals(current.Engine, engine))
                {
                    obj.AddPropertyForCache(current.NextShape!, value);
                    return;
                }
            }

            if (obj.GetMapForCache(key) is Shape shape && shape.Find(key) < 0 && shape.AddProperty(key, PropertyFlags.Default) is { } next)
            {
                // CreateDataProperty does not look at the prototypes: the shape is enough
                StoreCacheEntry(frame, cache, new PropertyCacheEntry { Map = shape, Kind = PropertyCacheKind.Define, NextShape = next, Engine = engine }, key);
            }
        }

        obj.CreateDataPropertyOrThrow(key, value);
    }

    // ------------------------------------------------------------------------------------------------------------------
    // Globals
    // ------------------------------------------------------------------------------------------------------------------

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static JsValue LoadGlobal(Frame frame, int name, int cache)
    {
        var entry = frame.Caches[cache];
        if (entry is not null && ReferenceEquals(entry.Realm, frame.Realm))
        {
            if (entry.Kind == PropertyCacheKind.GlobalLexical)
            {
                var value = entry.Binding!.Value;
                if (!value.IsHole)
                    return value;
            }
            else if (entry.Epoch == frame.Realm.Engine.InlineCacheEpoch && entry.LexicalVersion == frame.Realm.GlobalEnvironment.LexicalVersion)
            {
                var global = entry.Holder!;
                if (ReferenceEquals(global.Map, entry.Map))
                    return global.GetValueForCache(entry.Position, entry.InTable);
            }
        }

        return LoadGlobalMiss(frame, name, cache, throwIfMissing: true);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static JsValue LoadGlobalMiss(Frame frame, int name, int cache, bool throwIfMissing)
    {
        ref readonly var key = ref frame.Code.Keys[name];
        CacheGlobalBinding(frame, key, cache);
        return LoadGlobal(frame.Realm, key, throwIfMissing);
    }

    /// <summary>
    /// ResolveBinding of an identifier that is not declared in the code, in strict code: the global environment when it has
    /// the binding, undefined when the reference is unresolvable. The cache of the instruction remembers a global binding that
    /// exists (as for <see cref="LoadGlobal(Frame, int, int)"/>): an unresolvable reference is the slow path.
    /// </summary>
    private static JsValue ResolveGlobal(Frame frame, int name, int cache)
    {
        var realm = frame.Realm;
        var entry = frame.Caches[cache];
        if (entry is not null && ReferenceEquals(entry.Realm, realm))
        {
            // A global lexical binding is never removed (it exists even before its initialization)
            if (entry.Kind == PropertyCacheKind.GlobalLexical)
                return new JsValue(realm.GlobalEnvironment);

            if (entry.Epoch == realm.Engine.InlineCacheEpoch && entry.LexicalVersion == realm.GlobalEnvironment.LexicalVersion && ReferenceEquals(entry.Holder!.Map, entry.Map))
                return new JsValue(realm.GlobalEnvironment);
        }

        return ResolveGlobalMiss(frame, name, cache);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static JsValue ResolveGlobalMiss(Frame frame, int name, int cache)
    {
        ref readonly var key = ref frame.Code.Keys[name];
        CacheGlobalBinding(frame, key, cache);
        return ResolveGlobalBinding(frame.Realm, key);
    }

    /// <summary>PutValue of a global reference (a name that is not declared in the code, or a global declaration).</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void StoreGlobal(Frame frame, int name, int cache, JsValue value, bool strict)
    {
        var entry = frame.Caches[cache];
        var realm = frame.Realm;
        if (entry is not null && ReferenceEquals(entry.Realm, realm))
        {
            if (entry.Kind == PropertyCacheKind.GlobalLexical)
            {
                // An initialized mutable binding (the miss throws for the TDZ and the constants)
                var binding = entry.Binding!;
                if (!binding.IsConstant && !binding.Value.IsHole)
                {
                    JsValue.Store(ref binding.Value, value);
                    return;
                }
            }
            else if (entry.Epoch == realm.Engine.InlineCacheEpoch && entry.LexicalVersion == realm.GlobalEnvironment.LexicalVersion)
            {
                // A writable data property of the global object
                var global = entry.Holder!;
                if (ReferenceEquals(global.Map, entry.Map))
                {
                    global.SetValueForCache(entry.Position, entry.InTable, value);
                    return;
                }
            }
        }

        StoreGlobalMiss(frame, name, cache, value, strict);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void StoreGlobalMiss(Frame frame, int name, int cache, JsValue value, bool strict)
    {
        ref readonly var key = ref frame.Code.Keys[name];
        CacheGlobalBinding(frame, key, cache, forStore: true);
        StoreGlobal(frame.Realm, key, value, strict);
    }

    /// <summary>Remembers the global binding of a name in the cache of an instruction (a global lexical binding, or a data property of the global object).</summary>
    /// <remarks>The cache of a store only remembers a writable data property of the global object.</remarks>
    private static void CacheGlobalBinding(Frame frame, in PropertyKey key, int cache, bool forStore = false)
    {
        var realm = frame.Realm;
        if (key.IsString && realm.GlobalEnvironment.LexicalBindings.TryGetValue(key.AsString(), out var binding))
        {
            // The bindings of the global lexical declarations are never removed
            frame.Caches[cache] = new PropertyCacheEntry { Kind = PropertyCacheKind.GlobalLexical, Binding = binding, Realm = realm };
        }
        else
        {
            // A data property of the global object (valid until a script declares global lexical bindings in the realm: they shadow the global object)
            var global = realm.GlobalObject;
            if (global.GetMapForCache(key) is { } map && global.TryFindOwnForCache(key, out var position, out var flags) && (flags & PropertyFlags.Accessor) == 0
                && (!forStore || (flags & PropertyFlags.Writable) != 0))
            {
                global.MarkInlineCacheHolder();
                frame.Caches[cache] = new PropertyCacheEntry
                {
                    Kind = PropertyCacheKind.OwnTable,
                    Map = map,
                    Holder = global,
                    Position = position,
                    InTable = map is PropertyTable,
                    Epoch = realm.Engine.InlineCacheEpoch,
                    LexicalVersion = realm.GlobalEnvironment.LexicalVersion,
                    Realm = realm,
                };
            }
        }
    }
}
