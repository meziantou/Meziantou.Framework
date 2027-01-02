namespace Meziantou.Framework.WebPlatform.Css.Om;

/// <summary>
/// The entries of a <c>setlike</c> or <c>maplike</c> collection, in insertion order. As for a JavaScript Set or Map, an enumeration
/// sees the changes made while it is in progress: the entries added are enumerated, and the ones deleted before they are reached
/// are not.
/// </summary>
/// <remarks>
/// The entries are linked, and a deleted entry keeps a link to the entry that was before it, so that an enumeration stopped on the
/// deleted entry continues from there: no entry remained between the two, and the new ones are added at the end.
/// </remarks>
internal sealed class OrderedLiveList<T>
{
    // The entry before the first one: it is never deleted
    private readonly Entry _head = new(default!, previous: null);
    private Entry _last;

    public OrderedLiveList()
    {
        _last = _head;
    }

    public Entry Add(T value)
    {
        var entry = new Entry(value, _last);
        _last.Next = entry;
        _last = entry;
        return entry;
    }

    /// <summary>Deletes an entry of the list, which was not deleted yet.</summary>
    public void Delete(Entry entry)
    {
        var previous = entry.Previous!;
        previous.Next = entry.Next;
        if (entry.Next is { } next)
        {
            next.Previous = previous;
        }
        else
        {
            _last = previous;
        }

        entry.MarkAsDeleted(previous);
    }

    public void Clear()
    {
        var entry = _head.Next;
        while (entry is not null)
        {
            var next = entry.Next;
            entry.MarkAsDeleted(_head);
            entry = next;
        }

        _head.Next = null;
        _last = _head;
    }

    /// <summary>Enumerates the values, including the ones added during the enumeration.</summary>
    public IEnumerator<T> GetEnumerator()
    {
        var entry = _head;
        while (true)
        {
            while (entry.IsDeleted)
            {
                entry = entry.Previous!;
            }

            if (entry.Next is not { } next)
                yield break;

            entry = next;
            yield return entry.Value;
        }
    }

    internal sealed class Entry(T value, Entry? previous)
    {
        public T Value { get; set; } = value;

        /// <summary>The entry before this one (when this one was deleted, if it is).</summary>
        public Entry? Previous { get; set; } = previous;

        public Entry? Next { get; set; }

        public bool IsDeleted { get; private set; }

        public void MarkAsDeleted(Entry previous)
        {
            // An enumeration can keep the deleted entry: release what it references
            Value = default!;
            Previous = previous;
            Next = null;
            IsDeleted = true;
        }
    }
}
