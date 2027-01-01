using System.Collections;

namespace Meziantou.Framework.CodeDom;

/// <summary>Represents a collection of method arguments.</summary>
public class MethodArgumentCollection : CodeObject, IList<MethodArgumentDeclaration>, IReadOnlyList<MethodArgumentDeclaration>
{
    private readonly List<MethodArgumentDeclaration> _list = [];

    public MethodArgumentCollection()
    {
    }

    public MethodArgumentCollection(CodeObject parent)
    {
        ArgumentNullException.ThrowIfNull(parent);
        Parent = parent;
    }

    public IEnumerator<MethodArgumentDeclaration> GetEnumerator()
    {
        return _list.GetEnumerator();
    }

    IEnumerator IEnumerable.GetEnumerator()
    {
        return ((IEnumerable)_list).GetEnumerator();
    }

    public void AddRange(IEnumerable<MethodArgumentDeclaration> items)
    {
        foreach (var item in items)
        {
            Add(item);
        }
    }

    void ICollection<MethodArgumentDeclaration>.Add(MethodArgumentDeclaration item) => Add(item);

    public MethodArgumentDeclaration Add(MethodArgumentDeclaration item)
    {
        ArgumentNullException.ThrowIfNull(item);
        ThrowIfCannotContain(item);

        _list.Add(item);
        Attach(item);
        return item;
    }

    public MethodArgumentDeclaration Add(TypeReference type, string name)
    {
        return Add(new MethodArgumentDeclaration(type, name));
    }

    public MethodArgumentDeclaration Add(TypeReference type, string name, Direction direction)
    {
        return Add(new MethodArgumentDeclaration(type, name) { Direction = direction });
    }

    public void Clear()
    {
        foreach (var item in _list)
        {
            Detach(item);
        }

        _list.Clear();
    }

    public bool Contains(MethodArgumentDeclaration item)
    {
        return _list.Contains(item);
    }

    public void CopyTo(MethodArgumentDeclaration[] array, int arrayIndex)
    {
        _list.CopyTo(array, arrayIndex);
    }

    public bool Remove(MethodArgumentDeclaration item)
    {
        // The removed item can be another object that is equal to the argument
        var index = _list.IndexOf(item);
        if (index < 0)
            return false;

        RemoveAt(index);
        return true;
    }

    public int Count => _list.Count;

    public bool IsReadOnly => ((IList<MethodArgumentDeclaration>)_list).IsReadOnly;

    public int IndexOf(MethodArgumentDeclaration item)
    {
        return _list.IndexOf(item);
    }

    public void Insert(int index, MethodArgumentDeclaration item)
    {
        ArgumentNullException.ThrowIfNull(item);
        ThrowIfCannotContain(item);

        _list.Insert(index, item);
        Attach(item);
    }

    public void RemoveAt(int index)
    {
        var item = this[index];
        _list.RemoveAt(index);
        Detach(item);
    }

    public MethodArgumentDeclaration this[int index]
    {
        get => _list[index];
        set
        {
            ArgumentNullException.ThrowIfNull(value);

            var item = this[index];
            if (ReferenceEquals(item, value))
                return;

            ThrowIfCannotContain(value);
            _list[index] = value;
            Detach(item);
            Attach(value);
        }
    }

    public void Sort(IComparer<MethodArgumentDeclaration> comparer)
    {
        // List<T>.Sort is not stable
        var items = _list.OrderBy(item => item, comparer).ToArray();
        _list.Clear();
        _list.AddRange(items);
    }

    // The parent of the items is the parent of the collection, so it changes when the collection is attached or detached
    private protected override void OnParentChanged()
    {
        foreach (var item in _list)
        {
            item.Parent = Parent;
        }
    }

    private void Attach(MethodArgumentDeclaration item)
    {
        item.ContainingCollection = this;
        item.Parent = Parent;
    }

    private static void Detach(MethodArgumentDeclaration item)
    {
        item.ContainingCollection = null;
        item.Parent = null;
    }
}
