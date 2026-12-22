using System.Collections.ObjectModel;

namespace Meziantou.Framework.Email.Internals;

/// <summary>A list that tells when it changes, so that the results computed from its items can be cached.</summary>
internal sealed class TrackedList<T> : Collection<T>
{
    private ChangeTracker? _tracker;

    /// <summary>Gets the number of changes other than the items added at the end.</summary>
    public int Version { get; private set; }

    public bool TryAttach(ChangeTracker tracker) => tracker.TryAttach(ref _tracker);

    protected override void InsertItem(int index, T item)
    {
        if (index != Count)
        {
            Version++;
        }

        base.InsertItem(index, item);
        _tracker?.Invalidate();
    }

    protected override void SetItem(int index, T item)
    {
        base.SetItem(index, item);
        Version++;
        _tracker?.Invalidate();
    }

    protected override void RemoveItem(int index)
    {
        base.RemoveItem(index);
        Version++;
        _tracker?.Invalidate();
    }

    protected override void ClearItems()
    {
        base.ClearItems();
        Version++;
        _tracker?.Invalidate();
    }
}
