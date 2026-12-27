using System.Collections;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;

namespace Meziantou.Framework.Pdf.Objects;

/// <summary>An array: an ordered sequence of objects (ISO 32000-2, 7.3.6). It is mutable and not thread-safe.</summary>
public sealed class PdfArray : PdfObject, IList<PdfObject>, IReadOnlyList<PdfObject>
{
    private readonly List<PdfObject> _items;
    private bool _isTracked;
    private byte _changeScope;

    /// <summary>Initializes a new instance of the <see cref="PdfArray"/> class.</summary>
    public PdfArray()
    {
        _items = [];
    }

    /// <summary>Initializes a new instance of the <see cref="PdfArray"/> class with items.</summary>
    /// <param name="items">The items.</param>
    public PdfArray(params IEnumerable<PdfObject> items)
    {
        ArgumentNullException.ThrowIfNull(items);
        _items = [.. items];
        foreach (var item in _items)
        {
            ArgumentNullException.ThrowIfNull(item, nameof(items));
        }
    }

    private PdfArray(List<PdfObject> items, bool wrap)
    {
        Debug.Assert(wrap);
        _items = items;
    }

    /// <inheritdoc/>
    public override PdfObjectKind Kind => PdfObjectKind.Array;

    /// <summary>Gets a value indicating whether the items changed after the array was parsed: an incremental save writes the object that contains it.</summary>
    internal bool IsModified { get; private set; }

    /// <inheritdoc cref="ICollection{T}.Count"/>
    public int Count => _items.Count;

    bool ICollection<PdfObject>.IsReadOnly => false;

    /// <summary>Gets a number that changes when the items change, so that the caches of the library can tell they are stale.</summary>
    internal int Version { get; private set; }

    /// <summary>Reports the next changes of the array to <see cref="PdfObjectChangeTracker"/>: a cache of a document depends on it.</summary>
    /// <param name="scope">The scope of the document (<see cref="PdfIndirectObjectCollection.ChangeScope"/>).</param>
    internal void Track(byte scope)
    {
        _changeScope = PdfObjectChangeTracker.Combine(scope, _isTracked ? _changeScope : null);
        _isTracked = true;
    }

    /// <summary>Reports that another object replaces the array, or a change of its items.</summary>
    internal void ReportChange()
    {
        if (_isTracked)
        {
            PdfObjectChangeTracker.ReportChange(_changeScope);
        }
    }

    /// <summary>Gets or sets the item at an index. The item is not resolved: it may be a <see cref="PdfReference"/>.</summary>
    /// <param name="index">The index.</param>
    /// <returns>The item.</returns>
    public PdfObject this[int index]
    {
        get => _items[index];
        set
        {
            ArgumentNullException.ThrowIfNull(value);
            if (!ReferenceEquals(_items[index], value))
            {
                OnChanged();
                _items[index] = value;
                IsModified = true;
            }
        }
    }

    /// <summary>Creates an array of numbers.</summary>
    /// <param name="values">The numbers.</param>
    /// <returns>The array: integers for the values that are whole numbers, real numbers for the others.</returns>
    public static PdfArray FromNumbers(params ReadOnlySpan<double> values)
    {
        var items = new List<PdfObject>(values.Length);
        foreach (var value in values)
        {
            items.Add(PdfObjectFactory.Number(value));
        }

        return new PdfArray(items, wrap: true);
    }

    /// <summary>Creates an array that uses a list as its storage, without copying it.</summary>
    internal static PdfArray Wrap(List<PdfObject> items) => new(items, wrap: true);

    /// <summary>Gets the item at an index, resolving it when it is a reference.</summary>
    /// <param name="index">The index.</param>
    /// <returns>The item, or <see cref="PdfNull.Instance"/> for a reference to an object that does not exist.</returns>
    public PdfObject GetResolved(int index) => PdfReference.ResolveIfReference(_items[index]);

    /// <summary>Gets the item at an index, resolved, when it has a type.</summary>
    /// <typeparam name="T">The type of the item.</typeparam>
    /// <param name="index">The index.</param>
    /// <param name="value">The item.</param>
    /// <returns><see langword="true"/> when the index is in the array and the resolved item has the type.</returns>
    public bool TryGetResolved<T>(int index, [NotNullWhen(true)] out T? value)
        where T : PdfObject
    {
        if ((uint)index < (uint)_items.Count && GetResolved(index) is T typed)
        {
            value = typed;
            return true;
        }

        value = null;
        return false;
    }

    /// <summary>Gets the item at an index as a number.</summary>
    /// <param name="index">The index.</param>
    /// <param name="defaultValue">The value when the item is not a number or the index is out of the array.</param>
    /// <returns>The number.</returns>
    public double GetNumber(int index, double defaultValue = 0) => TryGetResolved<PdfNumber>(index, out var number) ? number.DoubleValue : defaultValue;

    /// <summary>Adds an item.</summary>
    /// <param name="item">The item.</param>
    public void Add(PdfObject item)
    {
        ArgumentNullException.ThrowIfNull(item);
        OnChanged();
        _items.Add(item);
        IsModified = true;
    }

    /// <summary>Inserts an item.</summary>
    /// <param name="index">The index of the item.</param>
    /// <param name="item">The item.</param>
    public void Insert(int index, PdfObject item)
    {
        ArgumentNullException.ThrowIfNull(item);
        OnChanged();
        _items.Insert(index, item);
        IsModified = true;
    }

    /// <inheritdoc/>
    public void Clear()
    {
        OnChanged();
        IsModified |= _items.Count > 0;
        _items.Clear();
    }

    /// <inheritdoc/>
    public bool Contains(PdfObject item) => _items.Contains(item);

    /// <inheritdoc/>
    public void CopyTo(PdfObject[] array, int arrayIndex) => _items.CopyTo(array, arrayIndex);

    /// <inheritdoc/>
    public int IndexOf(PdfObject item) => _items.IndexOf(item);

    /// <inheritdoc/>
    public bool Remove(PdfObject item)
    {
        OnChanged();
        var removed = _items.Remove(item);
        IsModified |= removed;
        return removed;
    }

    /// <inheritdoc/>
    public void RemoveAt(int index)
    {
        OnChanged();
        _items.RemoveAt(index);
        IsModified = true;
    }

    /// <summary>Returns an enumerator over the items, which are not resolved.</summary>
    /// <returns>The enumerator.</returns>
    public List<PdfObject>.Enumerator GetEnumerator() => _items.GetEnumerator();

    IEnumerator<PdfObject> IEnumerable<PdfObject>.GetEnumerator() => _items.GetEnumerator();

    IEnumerator IEnumerable.GetEnumerator() => _items.GetEnumerator();

    /// <summary>Replaces an item while the object is loaded (the decryption): the array is not modified.</summary>
    internal void SetParsed(int index, PdfObject value) => _items[index] = value;

    private void OnChanged()
    {
        Version++;
        ReportChange();
    }
}
