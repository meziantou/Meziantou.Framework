namespace Meziantou.Framework.WebPlatform.Dom;

/// <summary>
/// A <see cref="CacheStorageBackend"/> that keeps the caches in memory: the default backend of the browsing contexts (see
/// <see cref="BrowsingContextOptions.CacheStorage"/>). It is thread-safe, and can be shared by several browsing contexts.
/// The caches of an origin are limited by <see cref="Quota"/>.
/// </summary>
public sealed class InMemoryCacheStorageBackend : CacheStorageBackend
{
    // The fixed size counted for each cache
    private const int CacheOverhead = 128;

    private readonly Lock _lock = new();
    private readonly Dictionary<string, OrderedDictionary<string, List<CacheEntry>>> _origins = new(StringComparer.Ordinal);
    private readonly Dictionary<string, long> _usages = new(StringComparer.Ordinal);
    private long _nextId = 1;

    /// <summary>
    /// Gets the number of bytes that the caches of an origin can use (see <see cref="GetUsage"/>): a cache or a batch that
    /// would exceed it fails with a <c>QuotaExceededError</c>. The default is <see cref="StorageOptions.DefaultQuota"/>.
    /// </summary>
    public long Quota
    {
        get;
        init
        {
            ArgumentOutOfRangeException.ThrowIfNegative(value);
            field = value;
        }
    } = StorageOptions.DefaultQuota;

    /// <inheritdoc/>
    public override IReadOnlyList<string> GetCacheNames(string origin)
    {
        ArgumentNullException.ThrowIfNull(origin);
        lock (_lock)
        {
            return _origins.TryGetValue(origin, out var caches) ? [.. caches.Keys] : [];
        }
    }

    /// <inheritdoc/>
    public override bool CreateCache(string origin, string name)
    {
        ArgumentNullException.ThrowIfNull(origin);
        ArgumentNullException.ThrowIfNull(name);
        lock (_lock)
        {
            if (_origins.TryGetValue(origin, out var caches) && caches.ContainsKey(name))
                return false;

            var size = GetCacheSize(name);
            CheckQuota(origin, size);
            if (caches is null)
            {
                caches = new OrderedDictionary<string, List<CacheEntry>>(StringComparer.Ordinal);
                _origins.Add(origin, caches);
            }

            caches.Add(name, []);
            AddUsage(origin, size);
            return true;
        }
    }

    /// <inheritdoc/>
    public override bool DeleteCache(string origin, string name)
    {
        ArgumentNullException.ThrowIfNull(origin);
        ArgumentNullException.ThrowIfNull(name);
        lock (_lock)
        {
            if (!_origins.TryGetValue(origin, out var caches) || !caches.Remove(name, out var entries))
                return false;

            var size = GetCacheSize(name);
            foreach (var entry in entries)
            {
                size += GetEntrySize(entry);
            }

            AddUsage(origin, -size);
            return true;
        }
    }

    /// <inheritdoc/>
    public override IReadOnlyList<CacheEntry> GetEntries(string origin, string name, string? urlWithoutQuery)
    {
        ArgumentNullException.ThrowIfNull(origin);
        ArgumentNullException.ThrowIfNull(name);
        lock (_lock)
        {
            var entries = GetCache(origin, name);
            return urlWithoutQuery is null ? [.. entries] : [.. entries.Where(entry => entry.Request.UrlWithoutQuery == urlWithoutQuery)];
        }
    }

    /// <inheritdoc/>
    public override void ApplyBatch(string origin, string name, IReadOnlyList<long> removedEntryIds, IReadOnlyList<CacheEntry> addedEntries)
    {
        ArgumentNullException.ThrowIfNull(origin);
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(removedEntryIds);
        ArgumentNullException.ThrowIfNull(addedEntries);
        lock (_lock)
        {
            var entries = GetCache(origin, name);
            var removed = removedEntryIds.ToHashSet();
            long delta = 0;
            foreach (var entry in entries)
            {
                if (removed.Contains(entry.Id))
                {
                    delta -= GetEntrySize(entry);
                }
            }

            foreach (var entry in addedEntries)
            {
                delta += GetEntrySize(entry);
            }

            // The batch is atomic: it is rejected before any change
            CheckQuota(origin, delta);
            entries.RemoveAll(entry => removed.Contains(entry.Id));
            foreach (var entry in addedEntries)
            {
                entries.Add(new CacheEntry { Id = _nextId++, Request = entry.Request, Response = entry.Response });
            }

            AddUsage(origin, delta);
        }
    }

    /// <summary>
    /// Returns the number of bytes used by the caches of an origin: the bodies of the responses, the URLs and the headers,
    /// and a fixed size per cache.
    /// </summary>
    /// <param name="origin">The serialization of the origin.</param>
    public override long GetUsage(string origin)
    {
        ArgumentNullException.ThrowIfNull(origin);
        lock (_lock)
        {
            return _usages.GetValueOrDefault(origin);
        }
    }

    private void CheckQuota(string origin, long additionalBytes)
    {
        if (additionalBytes > 0 && _usages.GetValueOrDefault(origin) + additionalBytes > Quota)
            throw new QuotaExceededError("The quota of the caches is exceeded", quota: null, requested: null);
    }

    private void AddUsage(string origin, long delta)
    {
        var usage = _usages.GetValueOrDefault(origin) + delta;
        if (usage == 0)
        {
            _usages.Remove(origin);
        }
        else
        {
            _usages[origin] = usage;
        }
    }

    private static long GetCacheSize(string name) => CacheOverhead + (name.Length * sizeof(char));

    private static long GetEntrySize(CacheEntry entry)
        => entry.Request.Url.Length + GetSize(entry.Request.Headers) + GetSize(entry.Response.Headers) + (entry.Response.Body?.Length ?? 0);

    private static long GetSize(IReadOnlyList<KeyValuePair<string, string>> headers)
    {
        long size = 0;
        foreach (var (name, value) in headers)
        {
            size += name.Length + value.Length;
        }

        return size;
    }

    private List<CacheEntry> GetCache(string origin, string name)
        => _origins.TryGetValue(origin, out var caches) && caches.TryGetValue(name, out var entries) ? entries : throw new InvalidOperationException($"The cache '{name}' does not exist");
}
