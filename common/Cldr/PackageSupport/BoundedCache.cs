using System.Collections.Concurrent;

namespace Meziantou.Framework.Globalization.Cldr;

/// <summary>
/// A cache that keeps at most 2 × <paramref name="capacity"/> entries, whatever the keys: the keys of the packages contain the
/// locale and the time zone, which may come from the clients of an application. The entries are in two generations: when the
/// current one is full, it replaces the previous one, whose entries are dropped except the ones used since then. A hit in the
/// current generation takes no lock and allocates nothing. The members are thread-safe.
/// </summary>
/// <param name="capacity">The number of entries of a generation.</param>
internal sealed class BoundedCache<TKey, TValue>(int capacity)
    where TKey : notnull
    where TValue : class
{
    private readonly Lock _lock = new();
    private Generations _generations = new(new(), new());

    /// <summary>Gets the number of entries, at most 2 × the capacity.</summary>
    public int Count
    {
        get
        {
            var generations = Volatile.Read(ref _generations);
            return generations.Current.Count + generations.Previous.Count;
        }
    }

    public bool TryGetValue(TKey key, [NotNullWhen(true)] out TValue? value)
    {
        var generations = Volatile.Read(ref _generations);
        if (generations.Current.TryGetValue(key, out value))
            return true;

        if (!generations.Previous.TryGetValue(key, out value))
            return false;

        value = GetOrAdd(key, value);
        return true;
    }

    /// <summary>Gets the value of a key, or adds a value: when several threads add a value for the same key, they all get the first one.</summary>
    public TValue GetOrAdd(TKey key, TValue value)
    {
        lock (_lock)
        {
            var generations = _generations;
            if (generations.Current.TryGetValue(key, out var existing))
                return existing;

            // Remove the entry from the previous generation, so that it is counted once
            if (generations.Previous.TryRemove(key, out existing))
            {
                value = existing;
            }

            if (generations.Current.Count >= capacity)
            {
                generations = new Generations(new(), generations.Current);
                Volatile.Write(ref _generations, generations);
            }

            generations.Current.TryAdd(key, value);
            return value;
        }
    }

    private sealed record Generations(ConcurrentDictionary<TKey, TValue> Current, ConcurrentDictionary<TKey, TValue> Previous);
}
