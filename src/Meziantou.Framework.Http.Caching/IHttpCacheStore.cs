namespace Meziantou.Framework.Http.Caching;

/// <summary>Provides persistent storage for HTTP cache entries.</summary>
public interface IHttpCacheStore
{
    /// <summary>Gets all entries associated with a primary cache key.</summary>
    /// <param name="primaryKey">The primary cache key.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <remarks>
    /// The responses served from the cache read <see cref="HttpCachePersistenceEntry.SerializedResponse"/> without copying it, so
    /// the store must not change this memory after it returns it, for instance by returning a buffer to a pool.
    /// </remarks>
    ValueTask<IReadOnlyCollection<HttpCachePersistenceEntry>> GetEntriesAsync(string primaryKey, CancellationToken cancellationToken);

    /// <summary>
    /// Gets the entries associated with several primary cache keys without their <see cref="HttpCachePersistenceEntry.SerializedResponse"/>,
    /// or returns <see langword="null"/> when the store does not support it.
    /// </summary>
    /// <param name="primaryKeys">The primary cache keys.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The entries of each key, in the order of <paramref name="primaryKeys"/>.</returns>
    /// <remarks>
    /// Many entries can have the same primary key (one per variant of the response), and a lookup only needs the response of one
    /// of them. A store whose reads are expensive can implement this method and <see cref="GetEntryAsync"/> to avoid loading the
    /// other ones. The default implementation returns <see langword="null"/>: the cache then calls <see cref="GetEntriesAsync"/>.
    /// </remarks>
    ValueTask<IReadOnlyList<IReadOnlyCollection<HttpCachePersistenceEntry>>?> GetEntriesMetadataAsync(IReadOnlyList<string> primaryKeys, CancellationToken cancellationToken)
    {
        return ValueTask.FromResult<IReadOnlyList<IReadOnlyCollection<HttpCachePersistenceEntry>>?>(null);
    }

    /// <summary>
    /// Gets the current entry with the same secondary key as <paramref name="metadata"/>, with its
    /// <see cref="HttpCachePersistenceEntry.SerializedResponse"/>, or <see langword="null"/> when there is none any more.
    /// </summary>
    /// <param name="primaryKey">The primary cache key.</param>
    /// <param name="metadata">An entry returned by <see cref="GetEntriesMetadataAsync"/>.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <remarks>
    /// The entry may have been replaced since its metadata was read. All the properties of the returned entry must come from the
    /// same write: the metadata of an entry does not describe the response of another one. The default implementation uses
    /// <see cref="GetEntriesAsync"/>.
    /// </remarks>
    async ValueTask<HttpCachePersistenceEntry?> GetEntryAsync(string primaryKey, HttpCachePersistenceEntry metadata, CancellationToken cancellationToken)
    {
        foreach (var entry in await GetEntriesAsync(primaryKey, cancellationToken).ConfigureAwait(false))
        {
            if (HttpCachePersistenceEntry.HasSameSecondaryKey(entry, metadata))
                return entry;
        }

        return null;
    }

    /// <summary>Adds or replaces a cache entry for a primary key.</summary>
    /// <param name="primaryKey">The primary cache key.</param>
    /// <param name="entry">The entry to store.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    ValueTask SetEntryAsync(string primaryKey, HttpCachePersistenceEntry entry, CancellationToken cancellationToken);

    /// <summary>Removes all entries associated with a primary cache key.</summary>
    /// <param name="primaryKey">The primary cache key.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    ValueTask RemoveEntriesAsync(string primaryKey, CancellationToken cancellationToken);

    /// <summary>Removes obsolete entries that are expired and cannot be reused when stale.</summary>
    /// <param name="cancellationToken">The cancellation token.</param>
    ValueTask PruneObsoleteEntriesAsync(CancellationToken cancellationToken = default)
    {
        return ValueTask.CompletedTask;
    }
}
