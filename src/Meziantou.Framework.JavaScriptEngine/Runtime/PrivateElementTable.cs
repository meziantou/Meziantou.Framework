using System.Runtime.CompilerServices;

namespace Meziantou.Framework.JavaScriptEngine;

/// <summary>The [[PrivateElements]] of an object, or the [[PrivateMethods]] of a class (https://tc39.es/ecma262/#sec-privateelement-specification-type).</summary>
internal sealed class PrivateElementTable
{
    // The tables with few elements are searched linearly. The other ones are hash tables: the elements of a class are added
    // one by one, and each addition searches the element first.
    internal const int IndexThreshold = 16;

    // Each instance of a class with private elements has a table: the array is as small as its elements allow. Above
    // IndexThreshold, the length is a power of 2, and the array also holds the buckets of the hash table (as many as entries).
    private Entry[] _entries = [];
    private int _count;

    /// <summary>
    /// The entries of the weak collections whose key is the object (<see cref="WeakEntry"/>). They are not private elements:
    /// they are here because few objects have some, and the other objects would pay for one more field.
    /// </summary>
    public WeakEntry? WeakEntries;

    private struct Entry
    {
        public PrivateName Name;

        /// <summary>The value of a field, a method, or the getter of an accessor (undefined when it has none).</summary>
        public JsValue Value;

        /// <summary>The setter of an accessor: a function, or null (undefined) when it has none.</summary>
        public JsCell? Setter;

        /// <summary>
        /// The head of the bucket that has the index of this entry (it is not related to the element of the entry): the index
        /// of an entry + 1, or 0 when the bucket is empty. Not used up to <see cref="IndexThreshold"/> entries.
        /// </summary>
        public int Bucket;

        // The kind (2 bits) and the next entry of the same bucket: with Bucket, they fit in the bytes that the alignment
        // would leave unused after the kind alone, so the hash table takes no memory
        private int _kindAndNext;

        public readonly PrivateElementKind Kind => (PrivateElementKind)(_kindAndNext & 0b11);

        /// <summary>The next entry of the same bucket: its index + 1, or 0 for the last one.</summary>
        public int Next
        {
            readonly get => _kindAndNext >> 2;
            set => _kindAndNext = (value << 2) | (_kindAndNext & 0b11);
        }

        public void SetKindWithoutNext(PrivateElementKind kind) => _kindAndNext = (int)kind;
    }

    public int Count => _count;

    /// <summary>PrivateElementFind: the index of the element, or -1.</summary>
    public int Find(PrivateName name)
    {
        var entries = _entries;
        if (entries.Length > IndexThreshold)
            return FindInBuckets(entries, name);

        for (var i = 0; i < entries.Length; i++)
        {
            if (ReferenceEquals(entries[i].Name, name))
                return i;
        }

        return -1;
    }

    private static int FindInBuckets(Entry[] entries, PrivateName name)
    {
        for (var i = GetBucket(entries, name) - 1; i >= 0; i = entries[i].Next - 1)
        {
            if (ReferenceEquals(entries[i].Name, name))
                return i;
        }

        return -1;
    }

    private static ref int GetBucket(Entry[] entries, PrivateName name)
    {
        return ref entries[RuntimeHelpers.GetHashCode(name) & (entries.Length - 1)].Bucket;
    }

    /// <summary>Gets the value of a field or a method; false for the other elements (and when there is no element).</summary>
    public bool TryGetValue(PrivateName name, out JsValue value)
    {
        var entries = _entries;
        if (entries.Length > IndexThreshold)
        {
            var index = FindInBuckets(entries, name);
            if (index >= 0)
            {
                value = entries[index].Value;
                return entries[index].Kind != PrivateElementKind.Accessor;
            }
        }
        else
        {
            for (var i = 0; i < entries.Length; i++)
            {
                ref var entry = ref entries[i];
                if (ReferenceEquals(entry.Name, name))
                {
                    value = entry.Value;
                    return entry.Kind != PrivateElementKind.Accessor;
                }
            }
        }

        value = default;
        return false;
    }

    /// <summary>Sets the value of a field; false (without a change) for the other elements, and when there is no element.</summary>
    public bool TrySetField(PrivateName name, JsValue value)
    {
        var entries = _entries;
        if (entries.Length > IndexThreshold)
        {
            var index = FindInBuckets(entries, name);
            return index >= 0 && TrySetField(ref entries[index], value);
        }

        for (var i = 0; i < entries.Length; i++)
        {
            ref var entry = ref entries[i];
            if (ReferenceEquals(entry.Name, name))
                return TrySetField(ref entry, value);
        }

        return false;
    }

    private static bool TrySetField(ref Entry entry, JsValue value)
    {
        if (entry.Kind != PrivateElementKind.Field)
            return false;

        JsValue.Store(ref entry.Value, value);
        return true;
    }

    public bool Contains(PrivateName name) => Find(name) >= 0;

    public void AddField(PrivateName name, JsValue value) => Add(name, PrivateElementKind.Field, value, setter: null);

    public void AddMethod(PrivateName name, JsValue method) => Add(name, PrivateElementKind.Method, method, setter: null);

    public void AddAccessor(PrivateName name, JsValue getter, JsValue setter) => Add(name, PrivateElementKind.Accessor, getter, setter.Cell);

    /// <summary>Adds a copy of an element of another table.</summary>
    public void AddCopy(PrivateElementTable source, int index)
    {
        ref var entry = ref source._entries[index];
        Add(entry.Name, entry.Kind, entry.Value, entry.Setter);
    }

    private void Add(PrivateName name, PrivateElementKind kind, JsValue value, JsCell? setter)
    {
        if (_count == _entries.Length)
        {
            if (_count >= IndexThreshold)
            {
                GrowBuckets();
            }
            else
            {
                Array.Resize(ref _entries, _count switch
                {
                    0 => 1,
                    1 => 4,
                    _ => _count * 2,
                });
            }
        }

        var entries = _entries;
        ref var entry = ref entries[_count];
        entry.Name = name;
        entry.Value = value;
        entry.Setter = setter;
        entry.SetKindWithoutNext(kind);
        if (entries.Length > IndexThreshold)
        {
            // The code that initializes the elements of a class may have no interrupt point. The additions to the small tables
            // are not counted: the calls that instantiate their class are. A limit that stops the script here leaves the table
            // without the element: it is not in a bucket.
            JsEngine.CountCurrentWork(1);
            AddToBucket(entries, _count);
        }

        _count++;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private void GrowBuckets()
    {
        // The buckets depend on the length: they are created again
        var length = _count * 2;
        JsEngine.EnsureCurrentCanAllocate((long)length * Unsafe.SizeOf<Entry>());
        var entries = new Entry[length];
        Array.Copy(_entries, entries, _count);
        for (var i = 0; i < _count; i++)
        {
            entries[i].Bucket = 0;
        }

        for (var i = 0; i < _count; i++)
        {
            AddToBucket(entries, i);
        }

        _entries = entries;
    }

    private static void AddToBucket(Entry[] entries, int index)
    {
        ref var bucket = ref GetBucket(entries, entries[index].Name);
        entries[index].Next = bucket;
        bucket = index + 1;
    }

    public PrivateName GetName(int index) => _entries[index].Name;

    public PrivateElementKind GetKind(int index) => _entries[index].Kind;

    public JsValue GetValue(int index) => _entries[index].Value;

    public void SetValue(int index, JsValue value) => JsValue.Store(ref _entries[index].Value, value);

    /// <summary>Completes an accessor with a getter or a setter (a getter and a setter of the same name are one element).</summary>
    public void UpdateAccessor(int index, JsValue getter, JsValue setter)
    {
        ref var entry = ref _entries[index];
        if (!getter.IsUndefined)
        {
            entry.Value = getter;
        }

        if (!setter.IsUndefined)
        {
            entry.Setter = setter.Cell;
        }
    }

    public JsValue GetGetter(int index) => _entries[index].Value;

    public JsValue GetSetter(int index) => new(_entries[index].Setter);
}
