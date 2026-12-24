---
title: Cache stores
description: Keep the cache entries in memory, in a JSON file, in SQLite or in Redis, bound their number and size, remove the obsolete ones, or write your own store.
---

[HttpCachingDelegateHandler](cref:Meziantou.Framework.Http.Caching.HttpCachingDelegateHandler) keeps its entries in the [IHttpCacheStore](cref:Meziantou.Framework.Http.Caching.IHttpCacheStore) you pass to its constructor. Choose the store from where the entries must live:

| Store | Package | Use it when |
| --- | --- | --- |
| [InMemoryHttpCacheStore](cref:Meziantou.Framework.Http.Caching.InMemory.InMemoryHttpCacheStore) | `Meziantou.Framework.Http.Caching.InMemory` | The cache lives as long as the process, optionally saved to a file between runs |
| [SqliteHttpCacheStore](cref:Meziantou.Framework.Http.Caching.Sqlite.SqliteHttpCacheStore) | `Meziantou.Framework.Http.Caching.Sqlite` | The cache must survive restarts without an explicit save |
| [RedisHttpCacheStore](cref:Meziantou.Framework.Http.Caching.Redis.RedisHttpCacheStore) | `Meziantou.Framework.Http.Caching.Redis` | The cache lives in a Redis server |
| Your own [IHttpCacheStore](cref:Meziantou.Framework.Http.Caching.IHttpCacheStore) | `Meziantou.Framework.Http.Caching` | The entries go elsewhere |

By default, a store has no size limit: an entry stays until a request replaces or invalidates it, or until you prune it. Give the store limits to evict the least recently used entries, see [Bounding the size of a store](#bounding-the-size-of-a-store), and remove the entries that can no longer be used, see [Removing obsolete entries](#removing-obsolete-entries).

## In memory

[InMemoryHttpCacheStore](cref:Meziantou.Framework.Http.Caching.InMemory.InMemoryHttpCacheStore) keeps the entries in memory. [SaveToFileAsync](cref:Meziantou.Framework.Http.Caching.InMemory.InMemoryHttpCacheStore.SaveToFileAsync) writes them to a JSON file, and [LoadFromFileAsync](cref:Meziantou.Framework.Http.Caching.InMemory.InMemoryHttpCacheStore.LoadFromFileAsync) replaces the entries of the store with the ones of a file, so the cache can survive a restart:

<!-- ref:../../../tests/Meziantou.Framework.Http.Caching.Tests/PersistenceProvidersTests.cs;region=HttpCaching_InMemorySaveAndLoad;format=md-fenced-code-block;dedent=true -->
```csharp
var cacheStore = new InMemoryHttpCacheStore();

// Restore the entries saved by a previous run. A missing file leaves the store empty.
await cacheStore.LoadFromFileAsync(cacheFilePath);

using var cachingHandler = new HttpCachingDelegateHandler(originHandler, cacheStore);
using var httpClient = new HttpClient(cachingHandler);
using var response = await httpClient.GetAsync("https://example.com/data");

// Drop the entries that can no longer be used, then save the others for the next run
await cacheStore.PruneObsoleteEntriesAsync();
await cacheStore.SaveToFileAsync(cacheFilePath);
```
<!-- endref -->

- [LoadFromFileAsync](cref:Meziantou.Framework.Http.Caching.InMemory.InMemoryHttpCacheStore.LoadFromFileAsync) empties the store when the file does not exist or is not a valid cache file.
- [SaveToFileAsync](cref:Meziantou.Framework.Http.Caching.InMemory.InMemoryHttpCacheStore.SaveToFileAsync) creates the directory if needed. It writes a temporary file next to the destination, then moves it into place, so an interrupted save does not destroy the previous file.
- Nothing is saved automatically: call [SaveToFileAsync](cref:Meziantou.Framework.Http.Caching.InMemory.InMemoryHttpCacheStore.SaveToFileAsync) when it suits your application, for instance when it stops.
- The entries returned by [GetEntriesAsync](cref:Meziantou.Framework.Http.Caching.InMemory.InMemoryHttpCacheStore.GetEntriesAsync) are copies, but their [SerializedResponse](cref:Meziantou.Framework.Http.Caching.HttpCachePersistenceEntry.SerializedResponse) shares the memory of the store. Do not modify the underlying buffer, for instance through `MemoryMarshal`.

## SQLite

[SqliteHttpCacheStore](cref:Meziantou.Framework.Http.Caching.Sqlite.SqliteHttpCacheStore) keeps the entries in a SQLite database. Install `Meziantou.Framework.Http.Caching.Sqlite`; the store is in the [Meziantou.Framework.Http.Caching.Sqlite](cref:Meziantou.Framework.Http.Caching.Sqlite) namespace and `SqliteConnectionStringBuilder` in `Microsoft.Data.Sqlite`:

<!-- ref:../../../tests/Meziantou.Framework.Http.Caching.Tests/PersistenceProvidersTests.cs;region=HttpCaching_SqliteStore;format=md-fenced-code-block;dedent=true -->
```csharp
var connectionString = new SqliteConnectionStringBuilder
{
    DataSource = databasePath,
    Mode = SqliteOpenMode.ReadWriteCreate,
    Pooling = false,
}.ToString();

using var cacheStore = new SqliteHttpCacheStore(connectionString);

// Remove the entries that can no longer be used, for instance when the application starts
await cacheStore.PruneObsoleteEntriesAsync();

using var cachingHandler = new HttpCachingDelegateHandler(originHandler, cacheStore);
using var httpClient = new HttpClient(cachingHandler);
using var response = await httpClient.GetAsync("https://example.com/data");
```
<!-- endref -->

- The constructor takes a SQLite connection string. The store creates its tables on first use, and every write goes to the database as it happens.
- A lookup only reads the database: it neither writes to it nor waits for the write lock, so the stored responses are served while another connection writes. It loads the response of the variant it selected, not the ones of the other variants of the URL.
- The store keeps one connection open for its lifetime, and [Dispose](cref:Meziantou.Framework.Http.Caching.Sqlite.SqliteHttpCacheStore.Dispose) closes it. With `Pooling = false`, the other connections are closed after each operation, so the database file is released when the store is disposed.
- A shared in-memory database (`Mode = SqliteOpenMode.Memory` and `Cache = SqliteCacheMode.Shared`) works too: the connection the store keeps open keeps the database alive until the store is disposed.

## Redis

[RedisHttpCacheStore](cref:Meziantou.Framework.Http.Caching.Redis.RedisHttpCacheStore) keeps the entries in Redis. Install `Meziantou.Framework.Http.Caching.Redis`; the store is in the [Meziantou.Framework.Http.Caching.Redis](cref:Meziantou.Framework.Http.Caching.Redis) namespace and takes an `IConnectionMultiplexer` from `StackExchange.Redis`:

<!-- ref:../../../samples/Meziantou.Framework.Http.Samples/HttpCachingExamples.cs;region=HttpCaching_RedisStore;format=md-fenced-code-block;dedent=true -->
```csharp
await using var connection = await ConnectionMultiplexer.ConnectAsync("localhost:6379");

// The key prefix isolates the entries of this cache from the other data of the Redis database
var cacheStore = new RedisHttpCacheStore(connection, keyPrefix: "MyApp:HttpCache");

using var cachingHandler = new HttpCachingDelegateHandler(new SocketsHttpHandler(), cacheStore);
using var httpClient = new HttpClient(cachingHandler);
using var response = await httpClient.GetAsync("https://example.com/data");

// Redis keeps the entries until they are removed: remove the obsolete ones from time to time
await cacheStore.PruneObsoleteEntriesAsync();
```
<!-- endref -->

- Every key the store writes starts with `keyPrefix`, `Meziantou:HttpCache` by default. Use a different prefix for each cache that shares a Redis database.
- The store updates its keys with Lua scripts, so an entry is written, replaced or removed as a whole. With Redis Cluster, the keys of the store must be in one slot: use a key prefix with a hash tag, such as `{MyApp}:HttpCache`.
- A lookup reads the metadata of the entries in one round trip, then the response of the variant it selected. A miss does not load any response.
- The entries written by the versions of the package that kept the response with the metadata are not used: they are misses until the server answers again, and [PruneObsoleteEntriesAsync](cref:Meziantou.Framework.Http.Caching.IHttpCacheStore.PruneObsoleteEntriesAsync) removes them.
- The store does not set an expiration on the keys it writes: Redis keeps the entries until a request replaces or invalidates them, or until [PruneObsoleteEntriesAsync](cref:Meziantou.Framework.Http.Caching.IHttpCacheStore.PruneObsoleteEntriesAsync) removes them.

## Bounding the size of a store

A cache that receives many distinct URLs keeps growing. Pass a [HttpCacheStoreLimits](cref:Meziantou.Framework.Http.Caching.HttpCacheStoreLimits) to the constructor of a store to bound it:

<!-- ref:../../../samples/Meziantou.Framework.Http.Samples/HttpCachingExamples.cs;region=HttpCaching_BoundedStore;format=md-fenced-code-block;dedent=true -->
```csharp
var cacheStore = new InMemoryHttpCacheStore(new HttpCacheStoreLimits
{
    // Keep at most 1,000 responses, and at most 50 MB of responses
    MaximumEntryCount = 1000,
    MaximumTotalSize = 50 * 1024 * 1024,
});

using var cachingHandler = new HttpCachingDelegateHandler(new SocketsHttpHandler(), cacheStore);
using var httpClient = new HttpClient(cachingHandler);
using var response = await httpClient.GetAsync("https://example.com/data");
```
<!-- endref -->

| Limit | What it bounds |
| --- | --- |
| [MaximumEntryCount](cref:Meziantou.Framework.Http.Caching.HttpCacheStoreLimits.MaximumEntryCount) | The number of entries. Each variant of a response (see [Vary and No-Vary-Search](05-VaryAndNoVarySearch.md)) is an entry |
| [MaximumTotalSize](cref:Meziantou.Framework.Http.Caching.HttpCacheStoreLimits.MaximumTotalSize) | The total size of the entries, in bytes |

Both are `null`, no limit, by default, and you can set one or both. When a write exceeds a limit, the store evicts the least recently used entries until it is within its limits again:

- Reading an entry and writing it make it the most recently used.
- The size of an entry is the length of its serialized response: the status, the headers and the body. The metadata of the entry, and what the store adds around it (indexes, keys), are not counted, so the store takes somewhat more space than the limit.
- An entry larger than [MaximumTotalSize](cref:Meziantou.Framework.Http.Caching.HttpCacheStoreLimits.MaximumTotalSize) is not kept. To skip reading such responses at all, set [MaximumResponseSize](cref:Meziantou.Framework.Http.Caching.HttpCachingOptions.MaximumResponseSize) in [the options](09-Options.md#limit-the-size-of-the-stored-responses) too.
- The limits are enforced when an entry is written, and by [LoadFromFileAsync](cref:Meziantou.Framework.Http.Caching.InMemory.InMemoryHttpCacheStore.LoadFromFileAsync) for the in-memory store. A database that already holds more entries, for instance one written with higher limits, is trimmed on the next write.

Each store keeps the recency of its entries where it keeps the entries:

- [InMemoryHttpCacheStore](cref:Meziantou.Framework.Http.Caching.InMemory.InMemoryHttpCacheStore) tracks them in memory. A bounded store takes a lock for each operation, where an unbounded one takes none. The JSON file does not record the recency: [LoadFromFileAsync](cref:Meziantou.Framework.Http.Caching.InMemory.InMemoryHttpCacheStore.LoadFromFileAsync) uses the entries in the order of the file.
- [SqliteHttpCacheStore](cref:Meziantou.Framework.Http.Caching.Sqlite.SqliteHttpCacheStore) keeps the recency in a `HttpCacheRecency` table, and the number of entries and their total size in a `HttpCacheStatistics` table, both maintained by triggers. A database created by an earlier version is upgraded on first use. A write and the evictions it causes are one transaction, so the limits hold for every process that uses the database.

  The order is close to the least recently used one, not exact. A read is recorded in memory, and saved with the next write of the same store, before it evicts entries. The reads that no write follows are lost when the store is disposed, another process does not see them until they are saved, and only the last few thousand entries read between two writes are remembered.
- [RedisHttpCacheStore](cref:Meziantou.Framework.Http.Caching.Redis.RedisHttpCacheStore) keeps the recency in a sorted set, `<keyPrefix>:recency`, and the sizes and the statistics in two hashes, `<keyPrefix>:sizes` and `<keyPrefix>:statistics`, which the scripts update with the entries. The entries written by an unbounded store are not counted.

Give the same limits to every store that shares a SQLite database or a Redis key prefix.

## Removing obsolete entries

A stale entry is still useful when the cache can revalidate it (it has an `ETag` or a `Last-Modified` date) or serve it on errors (`stale-if-error`, see [Serving stale responses on errors](07-StaleIfError.md)). An entry with none of them is obsolete once it is stale: the cache can never use it again.

The three stores have a [PruneObsoleteEntriesAsync](cref:Meziantou.Framework.Http.Caching.IHttpCacheStore.PruneObsoleteEntriesAsync) method that removes the obsolete entries, and keeps the fresh ones and the ones that can still be used. It compares the entries with the current time, `DateTimeOffset.UtcNow`; an overload takes the time to use instead, for instance the time of the [TimeProvider](cref:Meziantou.Framework.Http.Caching.HttpCachingOptions.TimeProvider) of [the options](09-Options.md#control-the-clock). Call it from time to time, or before saving an in-memory store.

The stores do not prune on their own. To prune periodically, call it from a background task, for instance a loop over a `PeriodicTimer`, or a `BackgroundService` in an ASP.NET Core application. Pruning reads every entry of a SQLite or Redis store that has no index for it, so run it every few minutes or hours rather than after each request.

## Write your own store

[IHttpCacheStore](cref:Meziantou.Framework.Http.Caching.IHttpCacheStore) has three methods to implement, and three optional ones:

| Method | What it does |
| --- | --- |
| `GetEntriesAsync(primaryKey, cancellationToken)` | Returns the entries stored under a key, or an empty collection |
| `SetEntryAsync(primaryKey, entry, cancellationToken)` | Adds an entry, or replaces the entry stored for the same variant |
| `RemoveEntriesAsync(primaryKey, cancellationToken)` | Removes every entry stored under a key |
| `PruneObsoleteEntriesAsync(cancellationToken)` | Removes the obsolete entries. Optional: the default implementation does nothing |
| `GetEntriesMetadataAsync(primaryKeys, cancellationToken)` | Returns the entries of several keys without their serialized responses. Optional: the default implementation returns `null`, and the cache calls `GetEntriesAsync` |
| `GetEntryAsync(primaryKey, metadata, cancellationToken)` | Returns one of these entries, with its serialized response. Optional, used with `GetEntriesMetadataAsync` |

A key identifies a request method and URL. Several entries can share a key: one per variant of the response, for instance one per `Accept-Language` when the response has `Vary: Accept-Language` (see [Vary and No-Vary-Search](05-VaryAndNoVarySearch.md)). This store keeps them in a dictionary:

<!-- ref:../../../tests/Meziantou.Framework.Http.Caching.Tests/PersistenceProvidersTests.cs;region=HttpCaching_CustomStore;format=md-fenced-code-block;dedent=true -->
```csharp
private sealed class DictionaryHttpCacheStore : IHttpCacheStore
{
    private readonly ConcurrentDictionary<string, ImmutableArray<HttpCachePersistenceEntry>> _entries = new(StringComparer.Ordinal);

    public ValueTask<IReadOnlyCollection<HttpCachePersistenceEntry>> GetEntriesAsync(string primaryKey, CancellationToken cancellationToken)
    {
        IReadOnlyCollection<HttpCachePersistenceEntry> entries = _entries.TryGetValue(primaryKey, out var value) ? value : [];
        return ValueTask.FromResult(entries);
    }

    public ValueTask SetEntryAsync(string primaryKey, HttpCachePersistenceEntry entry, CancellationToken cancellationToken)
    {
        // An entry replaces the one stored for the same variant of the response (same Vary headers and query)
        _entries.AddOrUpdate(
            primaryKey,
            _ => [entry],
            (_, existing) => [.. existing.Where(item => !HttpCachePersistenceEntry.HasSameSecondaryKey(item, entry)), entry]);
        return ValueTask.CompletedTask;
    }

    public ValueTask RemoveEntriesAsync(string primaryKey, CancellationToken cancellationToken)
    {
        _entries.TryRemove(primaryKey, out _);
        return ValueTask.CompletedTask;
    }
}
```
<!-- endref -->

[HttpCachePersistenceEntry](cref:Meziantou.Framework.Http.Caching.HttpCachePersistenceEntry) holds what the cache needs to use an entry without reading the response: the variant it answers, its dates, its directives and validators, and the serialized response. It also has helpers for a store:

- `HasSameSecondaryKey(left, right)` tells whether two entries are the same variant, so [SetEntryAsync](cref:Meziantou.Framework.Http.Caching.IHttpCacheStore.SetEntryAsync) knows which entry to replace. [ComputeSecondaryKeyHash()](cref:Meziantou.Framework.Http.Caching.HttpCachePersistenceEntry.ComputeSecondaryKeyHash) gives a stable hash of the variant, to use as a storage key.
- `IsObsolete(now)` tells whether the entry can be removed, and [GetStaleTime()](cref:Meziantou.Framework.Http.Caching.HttpCachePersistenceEntry.GetStaleTime) when it becomes stale, which a store can index to prune without reading every entry. [IsUnusableWhenStale](cref:Meziantou.Framework.Http.Caching.HttpCachePersistenceEntry.IsUnusableWhenStale) tells whether it can be removed as soon as it is stale.
- [Clone()](cref:Meziantou.Framework.Http.Caching.HttpCachePersistenceEntry.Clone) copies the entry, for a store that keeps the instances it receives and must not share them.

### Avoid loading every variant

A lookup only needs the response of one variant, and none on a miss. When reading a response is expensive, for instance over the network, implement [GetEntriesMetadataAsync](cref:Meziantou.Framework.Http.Caching.IHttpCacheStore.GetEntriesMetadataAsync) and [GetEntryAsync](cref:Meziantou.Framework.Http.Caching.IHttpCacheStore.GetEntryAsync):

- `GetEntriesMetadataAsync` receives the two keys of a request (the exact URL, and the one of the `No-Vary-Search` responses), and returns the entries of each key, in the same order, with an empty [SerializedResponse](cref:Meziantou.Framework.Http.Caching.HttpCachePersistenceEntry.SerializedResponse).
- `GetEntryAsync` receives the entry the cache selected, and returns the current entry for the same variant, or `null` when it was removed in the meantime. Its metadata and its response must come from the same write: do not combine the metadata read earlier with a response that may have been replaced since.

The cache does not copy the serialized response of an entry: the responses it serves read the memory the store returned. Do not change that memory afterwards, for instance by returning it to a pool.

### Store failures

A store can fail: the cache treats a failed lookup as a miss and skips a failed write, so the request still succeeds. See [Options](09-Options.md#observe-store-failures).
