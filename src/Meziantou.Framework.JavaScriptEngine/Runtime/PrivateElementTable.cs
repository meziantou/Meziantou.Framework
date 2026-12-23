namespace Meziantou.Framework.JavaScriptEngine;

/// <summary>The [[PrivateElements]] of an object (https://tc39.es/ecma262/#sec-privateelement-specification-type).</summary>
internal sealed class PrivateElementTable
{
    // Each instance of a class with private elements has a table: the array is as small as its elements allow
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

        public PrivateElementKind Kind;
    }

    /// <summary>PrivateElementFind: the index of the element, or -1.</summary>
    public int Find(PrivateName name)
    {
        var entries = _entries.AsSpan(0, _count);
        for (var i = 0; i < entries.Length; i++)
        {
            if (ReferenceEquals(entries[i].Name, name))
                return i;
        }

        return -1;
    }

    /// <summary>Gets the value of a field or a method; false for the other elements (and when there is no element).</summary>
    public bool TryGetValue(PrivateName name, out JsValue value)
    {
        var entries = _entries;
        for (var i = 0; i < entries.Length; i++)
        {
            ref var entry = ref entries[i];
            if (ReferenceEquals(entry.Name, name))
            {
                value = entry.Value;
                return entry.Kind != PrivateElementKind.Accessor;
            }
        }

        value = default;
        return false;
    }

    /// <summary>Sets the value of a field; false (without a change) for the other elements, and when there is no element.</summary>
    public bool TrySetField(PrivateName name, JsValue value)
    {
        var entries = _entries;
        for (var i = 0; i < entries.Length; i++)
        {
            ref var entry = ref entries[i];
            if (ReferenceEquals(entry.Name, name))
            {
                if (entry.Kind != PrivateElementKind.Field)
                    return false;

                JsValue.Store(ref entry.Value, value);
                return true;
            }
        }

        return false;
    }

    public bool Contains(PrivateName name) => Find(name) >= 0;

    public void AddField(PrivateName name, JsValue value) => Add(name, PrivateElementKind.Field, value, setter: null);

    public void AddMethod(PrivateName name, JsValue method) => Add(name, PrivateElementKind.Method, method, setter: null);

    public void AddAccessor(PrivateName name, JsValue getter, JsValue setter) => Add(name, PrivateElementKind.Accessor, getter, setter.Cell);

    private void Add(PrivateName name, PrivateElementKind kind, JsValue value, JsCell? setter)
    {
        if (_count == _entries.Length)
        {
            Array.Resize(ref _entries, _count switch
            {
                0 => 1,
                1 => 4,
                _ => _count * 2,
            });
        }

        ref var entry = ref _entries[_count++];
        entry.Name = name;
        entry.Value = value;
        entry.Setter = setter;
        entry.Kind = kind;
    }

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
