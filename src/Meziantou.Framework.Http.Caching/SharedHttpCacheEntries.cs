using System.Collections;

namespace Meziantou.Framework.Http.Caching;

/// <summary>
/// The entries of a key given by a store, which copies them when they are read. A key can have many entries, and a lookup of the
/// cache only uses one of them: the cache reads the entries of the store (<see cref="Shared"/>) without copying them.
/// </summary>
/// <param name="shared">The entries of the store, which never change.</param>
/// <param name="clone">Copies an entry.</param>
internal sealed class SharedHttpCacheEntries(IReadOnlyCollection<HttpCachePersistenceEntry> shared, Func<HttpCachePersistenceEntry, HttpCachePersistenceEntry> clone) : IReadOnlyCollection<HttpCachePersistenceEntry>
{
    private HttpCachePersistenceEntry[]? _copies;

    /// <summary>Gets the entries of the store. The caller must not change them.</summary>
    public IReadOnlyCollection<HttpCachePersistenceEntry> Shared => shared;

    public int Count => shared.Count;

    public IEnumerator<HttpCachePersistenceEntry> GetEnumerator()
    {
        var copies = LazyInitializer.EnsureInitialized(ref _copies, () => [.. shared.Select(clone)]);
        return ((IEnumerable<HttpCachePersistenceEntry>)copies).GetEnumerator();
    }

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}
