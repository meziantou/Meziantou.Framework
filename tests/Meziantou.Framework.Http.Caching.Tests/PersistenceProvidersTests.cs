using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Net;
using System.Reflection;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Data.Sqlite;
using Meziantou.Framework.Http.Caching.InMemory;
using Meziantou.Framework.Http.Caching.Redis;
using Meziantou.Framework.Http.Caching.Sqlite;
using StackExchange.Redis;
using Meziantou.Framework.TemporaryContainers;
using Meziantou.Extensions.Logging.Xunit.v3;
using Meziantou.Xunit;

namespace Meziantou.Framework.Http.Caching.Tests;

public class PersistenceProvidersTests
{
    [Fact]
    public async Task ReadmeExample_DependencyInjection()
    {
        var services = new ServiceCollection();

        #region HttpCachingDelegateHandler_DependencyInjection
        services.AddSingleton<IHttpCacheStore, InMemoryHttpCacheStore>();
        services.AddTransient<HttpCachingDelegateHandler>();

        services.AddHttpClient("MyApi")
            .AddHttpMessageHandler<HttpCachingDelegateHandler>();
        #endregion

        await using var serviceProvider = services.BuildServiceProvider();
        using var httpClient = serviceProvider.GetRequiredService<IHttpClientFactory>().CreateClient("MyApi");
        Assert.NotNull(httpClient);
    }

    [Fact]
    public async Task Documentation_GettingStarted()
    {
        var originRequestCount = 0;
        using var originHandler = new MockResponseHandler(_ =>
        {
            originRequestCount++;
            return CreateCacheableResponse("Hello");
        });

        #region HttpCaching_GettingStarted
        // originHandler sends the requests to the server, for instance a SocketsHttpHandler.
        // The server answers with Cache-Control: max-age=600
        var cacheStore = new InMemoryHttpCacheStore();
        using var cachingHandler = new HttpCachingDelegateHandler(originHandler, cacheStore);
        using var httpClient = new HttpClient(cachingHandler);

        using var response1 = await httpClient.GetAsync("https://example.com/data");
        using var response2 = await httpClient.GetAsync("https://example.com/data");

        Assert.Equal("Hello", await response2.Content.ReadAsStringAsync());
        Assert.Null(response1.Headers.Age);    // Sent by the server
        Assert.NotNull(response2.Headers.Age); // Served from the cache
        #endregion

        Assert.Equal(1, originRequestCount);
    }

    [Fact]
    public async Task Documentation_InMemorySaveAndLoad()
    {
        var tempDirectory = Path.Combine(Path.GetTempPath(), "meziantou-http-cache", Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture));
        var cacheFilePath = Path.Combine(tempDirectory, "http-cache.json");
        try
        {
            using (var originHandler = new MockResponseHandler(_ => CreateCacheableResponse("Hello")))
            {
                #region HttpCaching_InMemorySaveAndLoad
                var cacheStore = new InMemoryHttpCacheStore();

                // Restore the entries saved by a previous run. A missing file leaves the store empty.
                await cacheStore.LoadFromFileAsync(cacheFilePath);

                using var cachingHandler = new HttpCachingDelegateHandler(originHandler, cacheStore);
                using var httpClient = new HttpClient(cachingHandler);
                using var response = await httpClient.GetAsync("https://example.com/data");

                // Drop the entries that can no longer be used, then save the others for the next run
                await cacheStore.PruneObsoleteEntriesAsync();
                await cacheStore.SaveToFileAsync(cacheFilePath);
                #endregion
            }

            var nextRunStore = new InMemoryHttpCacheStore();
            await nextRunStore.LoadFromFileAsync(cacheFilePath, CancellationToken.None);
            using var failingOriginHandler = new MockResponseHandler(_ => new HttpResponseMessage(HttpStatusCode.InternalServerError));
            using var nextRunCachingHandler = new HttpCachingDelegateHandler(failingOriginHandler, nextRunStore);
            using var nextRunClient = new HttpClient(nextRunCachingHandler);
            using var nextRunResponse = await nextRunClient.GetAsync("https://example.com/data", CancellationToken.None);
            Assert.Equal("Hello", await nextRunResponse.Content.ReadAsStringAsync(CancellationToken.None));
            Assert.NotNull(nextRunResponse.Headers.Age);
        }
        finally
        {
            if (Directory.Exists(tempDirectory))
            {
                Directory.Delete(tempDirectory, recursive: true);
            }
        }
    }

    [Fact]
    public async Task Documentation_SqliteStore()
    {
        var tempDirectory = Path.Combine(Path.GetTempPath(), "meziantou-http-cache", Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture));
        Directory.CreateDirectory(tempDirectory);
        var databasePath = Path.Combine(tempDirectory, "http-cache.db");
        try
        {
            var originRequestCount = 0;
            using var originHandler = new MockResponseHandler(_ =>
            {
                originRequestCount++;
                return CreateCacheableResponse("Hello");
            });

            #region HttpCaching_SqliteStore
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
            #endregion

            using var secondResponse = await httpClient.GetAsync("https://example.com/data", CancellationToken.None);
            Assert.NotNull(secondResponse.Headers.Age);
            Assert.Equal(1, originRequestCount);
        }
        finally
        {
            if (Directory.Exists(tempDirectory))
            {
                Directory.Delete(tempDirectory, recursive: true);
            }
        }
    }

    [Fact]
    public async Task Documentation_CustomStore()
    {
        var originRequestCount = 0;
        using var originHandler = new MockResponseHandler(_ =>
        {
            originRequestCount++;
            return CreateCacheableResponse("Hello");
        });

        var cacheStore = new DictionaryHttpCacheStore();
        using var cachingHandler = new HttpCachingDelegateHandler(originHandler, cacheStore);
        using var httpClient = new HttpClient(cachingHandler);

        using var response1 = await httpClient.GetAsync("https://example.com/data", CancellationToken.None);
        using var response2 = await httpClient.GetAsync("https://example.com/data", CancellationToken.None);
        Assert.NotNull(response2.Headers.Age);
        Assert.Equal(1, originRequestCount);

        using var postResponse = await httpClient.PostAsync("https://example.com/data", content: null, CancellationToken.None);
        using var response3 = await httpClient.GetAsync("https://example.com/data", CancellationToken.None);
        Assert.Null(response3.Headers.Age);
        Assert.Equal(3, originRequestCount);
    }

    [Fact]
    public async Task CustomPersistenceProviderCanBeConfiguredUsingCachingOptions()
    {
        var provider = new SpyPersistenceProvider();
        using var handler = new MockResponseHandler(_ =>
        {
            var response = new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("response-content"),
            };

            response.Headers.TryAddWithoutValidation("Cache-Control", "max-age=600");
            return response;
        });

        using var cache = new HttpCachingDelegateHandler(handler, provider);
        using var httpClient = new HttpClient(cache);

        using var response1 = await httpClient.GetAsync("http://example.com/test", CancellationToken.None);
        using var response2 = await httpClient.GetAsync("http://example.com/test", CancellationToken.None);

        Assert.Equal(HttpStatusCode.OK, response1.StatusCode);
        Assert.Equal(HttpStatusCode.OK, response2.StatusCode);
        Assert.True(provider.GetEntriesCallCount >= 2);
        Assert.True(provider.SetEntryCallCount >= 1);
    }

    [Fact]
    public async Task InMemoryProviderCanSaveAndLoadEntriesBetweenHandlerInstances()
    {
        var tempDirectory = Path.Combine(Path.GetTempPath(), "meziantou-http-cache", Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture));
        var filePath = Path.Combine(tempDirectory, "http-cache.json");

        try
        {
            var firstProvider = new InMemoryHttpCacheStore();
            var firstRequestCount = 0;
            using (var firstOriginHandler = new MockResponseHandler(_ =>
            {
                Interlocked.Increment(ref firstRequestCount);
                var response = new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("persisted-content"),
                };

                response.Headers.TryAddWithoutValidation("Cache-Control", "max-age=600");
                return response;
            }))
            {
                using var firstCachingHandler = new HttpCachingDelegateHandler(firstOriginHandler, firstProvider);
                using var firstClient = new HttpClient(firstCachingHandler);

                using var firstResponse = await firstClient.GetAsync("http://example.com/persist", CancellationToken.None);
                Assert.Equal(HttpStatusCode.OK, firstResponse.StatusCode);
                Assert.Equal("persisted-content", await firstResponse.Content.ReadAsStringAsync(CancellationToken.None));
            }

            await firstProvider.SaveToFileAsync(filePath, CancellationToken.None);

            var secondProvider = new InMemoryHttpCacheStore();
            await secondProvider.LoadFromFileAsync(filePath, CancellationToken.None);

            var secondRequestCount = 0;
            using var secondOriginHandler = new MockResponseHandler(_ =>
            {
                Interlocked.Increment(ref secondRequestCount);
                return new HttpResponseMessage(HttpStatusCode.InternalServerError);
            });

            using var secondCachingHandler = new HttpCachingDelegateHandler(secondOriginHandler, secondProvider);
            using var secondClient = new HttpClient(secondCachingHandler);

            using var secondResponse = await secondClient.GetAsync("http://example.com/persist", CancellationToken.None);
            Assert.Equal(HttpStatusCode.OK, secondResponse.StatusCode);
            Assert.Equal("persisted-content", await secondResponse.Content.ReadAsStringAsync(CancellationToken.None));
            Assert.Equal(1, firstRequestCount);
            Assert.Equal(0, secondRequestCount);
        }
        finally
        {
            if (Directory.Exists(tempDirectory))
            {
                Directory.Delete(tempDirectory, recursive: true);
            }
        }
    }

    [Fact]
    public async Task SqliteProviderPersistsEntriesBetweenHandlerInstances()
    {
        var tempDirectory = Path.Combine(Path.GetTempPath(), "meziantou-http-cache", Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture));
        var databasePath = Path.Combine(tempDirectory, "http-cache.db");
        var connectionString = CreateSqliteConnectionString(databasePath);

        try
        {
            Directory.CreateDirectory(tempDirectory);

            var firstRequestCount = 0;
            using (var firstOriginHandler = new MockResponseHandler(_ =>
            {
                Interlocked.Increment(ref firstRequestCount);
                var response = new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("sqlite-persisted-content"),
                };

                response.Headers.TryAddWithoutValidation("Cache-Control", "max-age=600");
                return response;
            }))
            {
                using var firstProvider = new SqliteHttpCacheStore(connectionString);
                using var firstCachingHandler = new HttpCachingDelegateHandler(firstOriginHandler, firstProvider);
                using var firstClient = new HttpClient(firstCachingHandler);

                using var firstResponse = await firstClient.GetAsync("http://example.com/sqlite-persist", CancellationToken.None);
                Assert.Equal(HttpStatusCode.OK, firstResponse.StatusCode);
                Assert.Equal("sqlite-persisted-content", await firstResponse.Content.ReadAsStringAsync(CancellationToken.None));
            }

            var secondRequestCount = 0;
            using var secondOriginHandler = new MockResponseHandler(_ =>
            {
                Interlocked.Increment(ref secondRequestCount);
                return new HttpResponseMessage(HttpStatusCode.InternalServerError);
            });

            using var secondProvider = new SqliteHttpCacheStore(connectionString);
            using var secondCachingHandler = new HttpCachingDelegateHandler(secondOriginHandler, secondProvider);
            using var secondClient = new HttpClient(secondCachingHandler);

            using var secondResponse = await secondClient.GetAsync("http://example.com/sqlite-persist", CancellationToken.None);
            Assert.Equal(HttpStatusCode.OK, secondResponse.StatusCode);
            Assert.Equal("sqlite-persisted-content", await secondResponse.Content.ReadAsStringAsync(CancellationToken.None));
            Assert.Equal(1, firstRequestCount);
            Assert.Equal(0, secondRequestCount);
        }
        finally
        {
            if (Directory.Exists(tempDirectory))
            {
                Directory.Delete(tempDirectory, recursive: true);
            }
        }
    }

    [Fact]
    public async Task SqliteProviderSupportsInMemoryConnectionString()
    {
        var connectionString = CreateInMemorySqliteConnectionString();
        using var keepAliveConnection = CreateSqliteAnchorConnection(connectionString);
        using var provider = new SqliteHttpCacheStore(connectionString);

        var primaryKey = "http://example.com/in-memory";
        var now = new DateTimeOffset(2026, 03, 12, 12, 00, 00, TimeSpan.Zero);
        await provider.SetEntryAsync(primaryKey, CreatePersistenceEntry(now, maxAge: TimeSpan.FromMinutes(5), mustRevalidate: false), CancellationToken.None);

        var entries = await provider.GetEntriesAsync(primaryKey, CancellationToken.None);

        Assert.Single(entries);
    }

    [Fact]
    public async Task SqliteProviderInMemoryConnectionStringCanBeUsedByHttpCache()
    {
        var connectionString = CreateInMemorySqliteConnectionString();
        using var keepAliveConnection = CreateSqliteAnchorConnection(connectionString);
        var requestCount = 0;
        using var originHandler = new MockResponseHandler(_ =>
        {
            Interlocked.Increment(ref requestCount);

            var response = new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("sqlite-in-memory-content"),
            };

            response.Headers.TryAddWithoutValidation("Cache-Control", "max-age=600");
            return response;
        });

        using var provider = new SqliteHttpCacheStore(connectionString);
        using var cachingHandler = new HttpCachingDelegateHandler(originHandler, provider);
        using var client = new HttpClient(cachingHandler);

        using var response1 = await client.GetAsync("http://example.com/in-memory-http-cache", CancellationToken.None);
        using var response2 = await client.GetAsync("http://example.com/in-memory-http-cache", CancellationToken.None);

        Assert.Equal(HttpStatusCode.OK, response1.StatusCode);
        Assert.Equal(HttpStatusCode.OK, response2.StatusCode);
        Assert.Equal("sqlite-in-memory-content", await response2.Content.ReadAsStringAsync(CancellationToken.None));
        Assert.Equal(1, requestCount);
    }

    [Fact]
    public async Task SqliteProviderPersistsNoVarySearchSecondaryKey()
    {
        var connectionString = CreateInMemorySqliteConnectionString();
        using var keepAliveConnection = CreateSqliteAnchorConnection(connectionString);
        using var provider = new SqliteHttpCacheStore(connectionString);

        var primaryKey = "GET http://example.com/users no-vary-search";
        var now = new DateTimeOffset(2026, 03, 12, 12, 00, 00, TimeSpan.Zero);

        var first = CreatePersistenceEntry(now, maxAge: TimeSpan.FromMinutes(5), mustRevalidate: false);
        first.NoVarySearch = "params=(\"utm_source\")";
        first.NormalizedQuery = "id=1";
        await provider.SetEntryAsync(primaryKey, first, CancellationToken.None);

        var second = CreatePersistenceEntry(now, maxAge: TimeSpan.FromMinutes(5), mustRevalidate: false);
        second.NoVarySearch = "params=(\"utm_source\")";
        second.NormalizedQuery = "id=2";
        await provider.SetEntryAsync(primaryKey, second, CancellationToken.None);

        var entries = await provider.GetEntriesAsync(primaryKey, CancellationToken.None);

        // The queries take part in the secondary key, so both entries are kept
        Assert.Equal(2, entries.Count);
        Assert.All(entries, entry => Assert.Equal("params=(\"utm_source\")", entry.NoVarySearch));
        Assert.Equal(["id=1", "id=2"], entries.Select(entry => entry.NormalizedQuery).Order(StringComparer.Ordinal));

        // Storing an entry with the same secondary key replaces it
        var replacement = CreatePersistenceEntry(now, maxAge: TimeSpan.FromMinutes(5), mustRevalidate: false);
        replacement.NoVarySearch = "params=(\"utm_source\")";
        replacement.NormalizedQuery = "id=1";
        await provider.SetEntryAsync(primaryKey, replacement, CancellationToken.None);

        entries = await provider.GetEntriesAsync(primaryKey, CancellationToken.None);
        Assert.Equal(2, entries.Count);
    }

    [Fact]
    public async Task SqliteProviderSupportsConcurrentOperations()
    {
        var connectionString = CreateInMemorySqliteConnectionString();
        using var keepAliveConnection = CreateSqliteAnchorConnection(connectionString);
        using var provider = new SqliteHttpCacheStore(connectionString);
        var now = new DateTimeOffset(2026, 03, 12, 12, 00, 00, TimeSpan.Zero);

        const int EntryCount = 32;
        var writeTasks = new Task[EntryCount];
        for (var i = 0; i < EntryCount; i++)
        {
            var primaryKey = "http://example.com/concurrent/" + i.ToString(CultureInfo.InvariantCulture);
            var entry = CreatePersistenceEntry(now.AddSeconds(i), maxAge: TimeSpan.FromMinutes(5), mustRevalidate: false);
            writeTasks[i] = provider.SetEntryAsync(primaryKey, entry, CancellationToken.None).AsTask();
        }

        await Task.WhenAll(writeTasks);

        var readTasks = new Task[EntryCount];
        for (var i = 0; i < EntryCount; i++)
        {
            var primaryKey = "http://example.com/concurrent/" + i.ToString(CultureInfo.InvariantCulture);
            readTasks[i] = AssertSingleEntryAsync(primaryKey);
        }

        await Task.WhenAll(readTasks);

        async Task AssertSingleEntryAsync(string primaryKey)
        {
            var entries = await provider.GetEntriesAsync(primaryKey, CancellationToken.None);
            Assert.Single(entries);
        }
    }

    [Fact, RunIf(TestOperatingSystems.Linux)]
    public async Task RedisProviderPersistsEntriesBetweenHandlerInstances()
    {
        await using var redisContainer = await StartRedisContainerAsync();

        var redisConnectionString = redisContainer.GetConnectionString();
        var keyPrefix = "meziantou-http-cache-tests:" + Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture);

        var firstRequestCount = 0;
        using (var firstOriginHandler = new MockResponseHandler(_ =>
        {
            Interlocked.Increment(ref firstRequestCount);
            var response = new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("redis-persisted-content"),
            };

            response.Headers.TryAddWithoutValidation("Cache-Control", "max-age=600");
            return response;
        }))
        {
            using var firstConnection = await ConnectionMultiplexer.ConnectAsync(redisConnectionString);
            var firstProvider = new RedisHttpCacheStore(firstConnection, keyPrefix: keyPrefix);
            using var firstCachingHandler = new HttpCachingDelegateHandler(firstOriginHandler, firstProvider);
            using var firstClient = new HttpClient(firstCachingHandler);

            using var firstResponse = await firstClient.GetAsync("http://example.com/redis-persist", CancellationToken.None);
            Assert.Equal(HttpStatusCode.OK, firstResponse.StatusCode);
            Assert.Equal("redis-persisted-content", await firstResponse.Content.ReadAsStringAsync(CancellationToken.None));
        }

        var secondRequestCount = 0;
        using var secondOriginHandler = new MockResponseHandler(_ =>
        {
            Interlocked.Increment(ref secondRequestCount);
            return new HttpResponseMessage(HttpStatusCode.InternalServerError);
        });

        using var secondConnection = await ConnectionMultiplexer.ConnectAsync(redisConnectionString);
        var secondProvider = new RedisHttpCacheStore(secondConnection, keyPrefix: keyPrefix);
        using var secondCachingHandler = new HttpCachingDelegateHandler(secondOriginHandler, secondProvider);
        using var secondClient = new HttpClient(secondCachingHandler);

        using var secondResponse = await secondClient.GetAsync("http://example.com/redis-persist", CancellationToken.None);
        Assert.Equal(HttpStatusCode.OK, secondResponse.StatusCode);
        Assert.Equal("redis-persisted-content", await secondResponse.Content.ReadAsStringAsync(CancellationToken.None));
        Assert.Equal(1, firstRequestCount);
        Assert.Equal(0, secondRequestCount);
    }

    [Fact, RunIf(TestOperatingSystems.Linux)]
    public async Task RedisProviderPruneRemovesExpiredUnusableEntries()
    {
        await using var redisContainer = await StartRedisContainerAsync();

        using var connection = await ConnectionMultiplexer.ConnectAsync(redisContainer.GetConnectionString());
        var provider = new RedisHttpCacheStore(connection, keyPrefix: "meziantou-http-cache-tests:" + Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture));
        var primaryKey = "http://example.com/cleanup";
        var now = new DateTimeOffset(2026, 03, 12, 12, 00, 00, TimeSpan.Zero);

        await provider.SetEntryAsync(primaryKey, CreatePersistenceEntry(now, maxAge: TimeSpan.FromMinutes(1), mustRevalidate: true), CancellationToken.None);

        await provider.PruneObsoleteEntriesAsync(now, CancellationToken.None);
        var remainingEntries = await provider.GetEntriesAsync(primaryKey, CancellationToken.None);

        Assert.Empty(remainingEntries);
    }

    [Fact, RunIf(TestOperatingSystems.Linux)]
    public async Task RedisProviderPruneKeepsExpiredEntriesThatCanBeRevalidated()
    {
        await using var redisContainer = await StartRedisContainerAsync();

        using var connection = await ConnectionMultiplexer.ConnectAsync(redisContainer.GetConnectionString());
        var provider = new RedisHttpCacheStore(connection, keyPrefix: "meziantou-http-cache-tests:" + Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture));
        var primaryKey = "http://example.com/cleanup";
        var now = new DateTimeOffset(2026, 03, 12, 12, 00, 00, TimeSpan.Zero);

        await provider.SetEntryAsync(primaryKey, CreatePersistenceEntry(now, maxAge: TimeSpan.FromMinutes(1), mustRevalidate: true, eTag: "\"etag\""), CancellationToken.None);

        await provider.PruneObsoleteEntriesAsync(now, CancellationToken.None);
        var remainingEntries = await provider.GetEntriesAsync(primaryKey, CancellationToken.None);

        Assert.Single(remainingEntries);
    }

    [Fact]
    public async Task InMemoryProviderReturnsEveryPropertyOfTheEntry()
    {
        const string PrimaryKey = "http://example.com/resource";

        // Every settable property gets a value that is not its default, so that a property added to the entry and
        // forgotten by the store is reported.
        var properties = typeof(HttpCachePersistenceEntry).GetProperties().Where(property => property.CanWrite).ToArray();
        var entry = new HttpCachePersistenceEntry();
        for (var i = 0; i < properties.Length; i++)
        {
            properties[i].SetValue(entry, CreateValue(properties[i].PropertyType, i + 1));
        }

        var provider = new InMemoryHttpCacheStore();
        await provider.SetEntryAsync(PrimaryKey, entry, CancellationToken.None);
        var storedEntry = Assert.Single(await provider.GetEntriesAsync(PrimaryKey, CancellationToken.None));
        var clone = entry.Clone();

        foreach (var property in properties)
        {
            var expected = GetComparableValue(property.GetValue(entry));
            Assert.Equal(expected, GetComparableValue(property.GetValue(clone)));
            Assert.Equal(expected, GetComparableValue(property.GetValue(storedEntry)));
        }

        Assert.Same(entry.SecondaryKeyHeaders!.Comparer, storedEntry.SecondaryKeyHeaders!.Comparer);

        static object CreateValue(Type type, int seed)
        {
            type = Nullable.GetUnderlyingType(type) ?? type;
            if (type == typeof(bool))
                return true;

            if (type == typeof(string))
                return "value" + seed.ToString(CultureInfo.InvariantCulture);

            if (type == typeof(TimeSpan))
                return TimeSpan.FromSeconds(seed);

            if (type == typeof(DateTimeOffset))
                return new DateTimeOffset(2026, 03, 12, 12, 00, 00, TimeSpan.Zero).AddSeconds(seed);

            if (type == typeof(Dictionary<string, string>))
                return new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["Accept-Language"] = "en" };

            if (type == typeof(ReadOnlyMemory<byte>))
                return new ReadOnlyMemory<byte>([1, 2, 3]);

            throw new NotSupportedException($"Add a value for the type {type} to the test");
        }

        static object? GetComparableValue(object? value) => value is ReadOnlyMemory<byte> memory ? memory.ToArray() : value;
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task InMemoryProviderIsNotAffectedByChangesToTheEntries(bool bounded)
    {
        const string PrimaryKey = "http://example.com/resource";
        var now = new DateTimeOffset(2026, 03, 12, 12, 00, 00, TimeSpan.Zero);
        var provider = new InMemoryHttpCacheStore(bounded ? new HttpCacheStoreLimits { MaximumEntryCount = 10 } : null);

        // The store copies the payload it is given, so the caller can reuse its buffer
        var payload = new byte[] { 1, 2, 3 };
        var entry = CreatePersistenceEntry(now, maxAge: TimeSpan.FromMinutes(5), mustRevalidate: false, eTag: "\"etag\"", languageVariant: "en");
        entry.SerializedResponse = payload;
        await provider.SetEntryAsync(PrimaryKey, entry, CancellationToken.None);
        payload.AsSpan().Clear();

        var first = Assert.Single(await provider.GetEntriesAsync(PrimaryKey, CancellationToken.None));
        first.ETag = "\"changed\"";
        first.MaxAge = null;
        first.SecondaryKeyHeaders!["Accept-Language"] = "fr";
        first.SecondaryKeyHeaders["Accept"] = "text/html";
        first.SerializedResponse = new byte[] { 4 };

        var second = Assert.Single(await provider.GetEntriesAsync(PrimaryKey, CancellationToken.None));
        Assert.NotSame(first, second);
        Assert.NotSame(first.SecondaryKeyHeaders, second.SecondaryKeyHeaders);
        Assert.Equal("\"etag\"", second.ETag);
        Assert.Equal(TimeSpan.FromMinutes(5), second.MaxAge);
        var header = Assert.Single(second.SecondaryKeyHeaders!);
        Assert.Equal("Accept-Language", header.Key);
        Assert.Equal("en", header.Value);
        Assert.Equal(new byte[] { 1, 2, 3 }, second.SerializedResponse.ToArray());

        // The payload is read-only, so the lookups share it instead of copying it
        var third = Assert.Single(await provider.GetEntriesAsync(PrimaryKey, CancellationToken.None));
        Assert.NotSame(second, third);
        var isPayloadShared = second.SerializedResponse.Equals(third.SerializedResponse); // Compares the memory location, not the content
        Assert.True(isPayloadShared);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task InMemoryProvider_LookupDoesNotCopyTheEntriesOfTheKey(bool isBounded)
    {
        const string PrimaryKey = "GET http://example.com/a";
        const int EntryCount = 2000;
        var store = new InMemoryHttpCacheStore(isBounded ? new HttpCacheStoreLimits { MaximumEntryCount = EntryCount } : null);
        using var originHandler = new CallbackHandler((_, _) =>
        {
            var response = CreateCacheableResponse("content");
            response.Headers.TryAddWithoutValidation("Vary", "Accept-Language");
            return response;
        });
        using var handler = new HttpCachingDelegateHandler(originHandler, store);
        using var httpClient = new HttpClient(handler);

        await SendAsync("0");
        var entry = Assert.Single(await store.GetEntriesAsync(PrimaryKey, CancellationToken.None));
        for (var i = 1; i < EntryCount; i++)
        {
            entry.SecondaryKeyHeaders!["Accept-Language"] = i.ToString(CultureInfo.InvariantCulture);
            await store.SetEntryAsync(PrimaryKey, entry, CancellationToken.None);
        }

        await SendAsync("10");
        var allocatedBytes = GC.GetAllocatedBytesForCurrentThread();
        var lookup = SendAsync("1000");
        allocatedBytes = GC.GetAllocatedBytesForCurrentThread() - allocatedBytes;

        // Nothing is asynchronous: the whole lookup runs on this thread. A copy of the entries takes 500 bytes for each of them.
        Assert.True(lookup.IsCompletedSuccessfully);
        Assert.Equal(1, originHandler.RequestCount);
        Assert.True(allocatedBytes < EntryCount * 200, $"Allocated {allocatedBytes} bytes");

        async Task SendAsync(string language)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, "http://example.com/a");
            request.Headers.TryAddWithoutValidation("Accept-Language", language);
            using var response = await httpClient.SendAsync(request, CancellationToken.None).ConfigureAwait(false);
        }
    }

    [Fact]
    public async Task InMemoryProviderPruneRemovesExpiredUnusableEntries()
    {
        var provider = new InMemoryHttpCacheStore();
        var primaryKey = "http://example.com/cleanup";
        var now = new DateTimeOffset(2026, 03, 12, 12, 00, 00, TimeSpan.Zero);

        await provider.SetEntryAsync(primaryKey, CreatePersistenceEntry(now, maxAge: TimeSpan.FromMinutes(1), mustRevalidate: true), CancellationToken.None);

        await provider.PruneObsoleteEntriesAsync(now, CancellationToken.None);
        var remainingEntries = await provider.GetEntriesAsync(primaryKey, CancellationToken.None);

        Assert.Empty(remainingEntries);
    }

    [Fact]
    public async Task InMemoryProviderPruneKeepsExpiredEntriesThatCanBeRevalidated()
    {
        var provider = new InMemoryHttpCacheStore();
        var primaryKey = "http://example.com/cleanup";
        var now = new DateTimeOffset(2026, 03, 12, 12, 00, 00, TimeSpan.Zero);

        await provider.SetEntryAsync(primaryKey, CreatePersistenceEntry(now, maxAge: TimeSpan.FromMinutes(1), mustRevalidate: true, eTag: "\"etag\""), CancellationToken.None);

        await provider.PruneObsoleteEntriesAsync(now, CancellationToken.None);
        var remainingEntries = await provider.GetEntriesAsync(primaryKey, CancellationToken.None);

        Assert.Single(remainingEntries);
    }

    [Fact]
    public async Task InMemoryProviderPruneRemovesExpiredEntriesWithoutAnyRevalidateDirective()
    {
        var provider = new InMemoryHttpCacheStore();
        var primaryKey = "http://example.com/cleanup";
        var now = new DateTimeOffset(2026, 03, 12, 12, 00, 00, TimeSpan.Zero);

        // A plain max-age entry with no validator can only be discarded once it is stale, so a store must be
        // able to reclaim it even though it carries no must-revalidate directive.
        await provider.SetEntryAsync(primaryKey, CreatePersistenceEntry(now, maxAge: TimeSpan.FromMinutes(1), mustRevalidate: false), CancellationToken.None);

        await provider.PruneObsoleteEntriesAsync(now, CancellationToken.None);

        Assert.Empty(await provider.GetEntriesAsync(primaryKey, CancellationToken.None));
    }

    [Fact]
    public async Task InMemoryProviderPruneKeepsExpiredEntriesWithinTheirStaleIfErrorWindow()
    {
        var provider = new InMemoryHttpCacheStore();
        var primaryKey = "http://example.com/cleanup";
        var now = new DateTimeOffset(2026, 03, 12, 12, 00, 00, TimeSpan.Zero);

        // RFC 5861: the entry can still be served while the origin is failing, so it must be kept.
        await provider.SetEntryAsync(primaryKey, CreatePersistenceEntry(now, maxAge: TimeSpan.FromMinutes(1), mustRevalidate: false, staleIfError: TimeSpan.FromHours(1)), CancellationToken.None);

        await provider.PruneObsoleteEntriesAsync(now, CancellationToken.None);

        Assert.Single(await provider.GetEntriesAsync(primaryKey, CancellationToken.None));
    }

    [Fact]
    public async Task InMemoryProviderPruneKeepsExpiredEntriesWithALastModifiedValidator()
    {
        var provider = new InMemoryHttpCacheStore();
        var primaryKey = "http://example.com/cleanup";
        var now = new DateTimeOffset(2026, 03, 12, 12, 00, 00, TimeSpan.Zero);

        var entry = CreatePersistenceEntry(now, maxAge: TimeSpan.FromMinutes(1), mustRevalidate: false);
        entry.LastModified = now - TimeSpan.FromDays(1);
        await provider.SetEntryAsync(primaryKey, entry, CancellationToken.None);

        await provider.PruneObsoleteEntriesAsync(now, CancellationToken.None);

        Assert.Single(await provider.GetEntriesAsync(primaryKey, CancellationToken.None));
    }

    [Fact]
    public async Task InMemoryProviderPruneKeepsFreshEntries()
    {
        var provider = new InMemoryHttpCacheStore();
        var primaryKey = "http://example.com/cleanup";
        var now = new DateTimeOffset(2026, 03, 12, 12, 00, 00, TimeSpan.Zero);

        await provider.SetEntryAsync(primaryKey, CreatePersistenceEntry(now, maxAge: TimeSpan.FromHours(1), mustRevalidate: false), CancellationToken.None);

        await provider.PruneObsoleteEntriesAsync(now, CancellationToken.None);

        Assert.Single(await provider.GetEntriesAsync(primaryKey, CancellationToken.None));
    }

    [Fact]
    public void PersistenceEntryWithAnExtremeAgeSaturatesInsteadOfOverflowing()
    {
        var now = new DateTimeOffset(2026, 03, 12, 12, 00, 00, TimeSpan.Zero);
        var entry = CreatePersistenceEntry(now, maxAge: TimeSpan.FromHours(1), mustRevalidate: false);
        entry.AgeValue = TimeSpan.MaxValue;

        Assert.Equal(TimeSpan.MaxValue, entry.GetCurrentAge(now));
        Assert.True(entry.IsObsolete(now));
        Assert.Equal(DateTimeOffset.MinValue, entry.GetStaleTime());
    }

    [Fact]
    public void PersistenceEntryStaleTimeIsExactWhenTheFreshnessLifetimeAloneWouldOverflow()
    {
        var responseTime = DateTimeOffset.MaxValue - TimeSpan.FromDays(1);
        var entry = new HttpCachePersistenceEntry
        {
            RequestTime = responseTime,
            ResponseTime = responseTime,
            ResponseDate = responseTime,
            AgeValue = TimeSpan.MaxValue - TimeSpan.FromHours(12),
            MaxAge = TimeSpan.MaxValue,
        };

        Assert.Equal(responseTime + TimeSpan.FromHours(12), entry.GetStaleTime());
    }

    [Fact]
    public void PersistenceEntryWithAResponseTimeInTheFutureHasNoNegativeAge()
    {
        // A store shared with a machine whose clock is ahead
        var now = new DateTimeOffset(2026, 03, 12, 12, 00, 00, TimeSpan.Zero);
        var entry = CreatePersistenceEntry(now + TimeSpan.FromHours(1), maxAge: TimeSpan.FromHours(1), mustRevalidate: false);

        Assert.Equal(TimeSpan.Zero, entry.GetCurrentAge(now));
    }

    [Fact]
    public void PersistenceEntryWithANegativeMaxAgeHasNoFreshness()
    {
        var now = new DateTimeOffset(2026, 03, 12, 12, 00, 00, TimeSpan.Zero);
        var entry = CreatePersistenceEntry(now, maxAge: TimeSpan.FromSeconds(-1), mustRevalidate: false);

        Assert.Equal(TimeSpan.Zero, entry.GetFreshnessLifetime());
        Assert.True(entry.IsObsolete(now));
    }

    [Fact]
    public void PersistenceEntryCloneKeepsHeaderNamesThatOnlyDifferByCase()
    {
        // The dictionary of an entry deserialized by a store is case-sensitive
        var now = new DateTimeOffset(2026, 03, 12, 12, 00, 00, TimeSpan.Zero);
        var entry = CreatePersistenceEntry(now, maxAge: TimeSpan.FromHours(1), mustRevalidate: false);
        entry.SecondaryKeyHeaders = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["Accept-Language"] = "en",
            ["accept-language"] = "fr",
        };

        var clone = entry.Clone();

        Assert.HasCount(2, clone.SecondaryKeyHeaders!);
        Assert.True(HttpCachePersistenceEntry.HasSameSecondaryKey(entry, clone));
        Assert.Equal(entry.ComputeSecondaryKeyHash(), clone.ComputeSecondaryKeyHash());
    }

    [Fact]
    public void PersistenceEntrySecondaryKeyIgnoresTheCaseOfHeaderNames()
    {
        var now = new DateTimeOffset(2026, 03, 12, 12, 00, 00, TimeSpan.Zero);
        var stored = CreatePersistenceEntry(now, maxAge: TimeSpan.FromHours(1), mustRevalidate: false);
        stored.SecondaryKeyHeaders = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["Accept-Language"] = "en" };
        var deserialized = CreatePersistenceEntry(now, maxAge: TimeSpan.FromHours(1), mustRevalidate: false);
        deserialized.SecondaryKeyHeaders = new Dictionary<string, string>(StringComparer.Ordinal) { ["accept-language"] = "en" };

        Assert.True(HttpCachePersistenceEntry.HasSameSecondaryKey(stored, deserialized));
        Assert.True(HttpCachePersistenceEntry.HasSameSecondaryKey(deserialized, stored));
        Assert.Equal(stored.ComputeSecondaryKeyHash(), deserialized.ComputeSecondaryKeyHash());
    }

    [Fact]
    public async Task SqliteProviderPruneRemovesExpiredUnusableEntries()
    {
        var tempDirectory = Path.Combine(Path.GetTempPath(), "meziantou-http-cache", Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture));
        var databasePath = Path.Combine(tempDirectory, "http-cache.db");
        var connectionString = CreateSqliteConnectionString(databasePath);
        var primaryKey = "http://example.com/cleanup";
        var now = new DateTimeOffset(2026, 03, 12, 12, 00, 00, TimeSpan.Zero);

        try
        {
            Directory.CreateDirectory(tempDirectory);

            using var provider = new SqliteHttpCacheStore(connectionString);

            await provider.SetEntryAsync(primaryKey, CreatePersistenceEntry(now, maxAge: TimeSpan.FromMinutes(1), mustRevalidate: true), CancellationToken.None);

            await provider.PruneObsoleteEntriesAsync(now, CancellationToken.None);
            var remainingEntries = await provider.GetEntriesAsync(primaryKey, CancellationToken.None);

            Assert.Empty(remainingEntries);
        }
        finally
        {
            if (Directory.Exists(tempDirectory))
            {
                Directory.Delete(tempDirectory, recursive: true);
            }
        }
    }

    [Fact]
    public async Task SqliteProviderPruneRemovesExpiredEntriesWithoutAnyRevalidateDirective()
    {
        var connectionString = CreateInMemorySqliteConnectionString();
        using var keepAliveConnection = CreateSqliteAnchorConnection(connectionString);
        using var provider = new SqliteHttpCacheStore(connectionString);
        var primaryKey = "http://example.com/cleanup";
        var now = new DateTimeOffset(2026, 03, 12, 12, 00, 00, TimeSpan.Zero);

        // The store persists IsUnusableWhenStale as DeleteWhenExpired and reclaims the row through the
        // indexed fast path, so the new rule has to reach that column too.
        await provider.SetEntryAsync(primaryKey, CreatePersistenceEntry(now, maxAge: TimeSpan.FromMinutes(1), mustRevalidate: false), CancellationToken.None);

        await provider.PruneObsoleteEntriesAsync(now, CancellationToken.None);

        Assert.Empty(await provider.GetEntriesAsync(primaryKey, CancellationToken.None));
    }

    [Fact]
    public async Task SqliteProviderPruneKeepsExpiredEntriesThatCanBeRevalidated()
    {
        var tempDirectory = Path.Combine(Path.GetTempPath(), "meziantou-http-cache", Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture));
        var databasePath = Path.Combine(tempDirectory, "http-cache.db");
        var connectionString = CreateSqliteConnectionString(databasePath);
        var primaryKey = "http://example.com/cleanup";
        var now = new DateTimeOffset(2026, 03, 12, 12, 00, 00, TimeSpan.Zero);

        try
        {
            Directory.CreateDirectory(tempDirectory);

            using var provider = new SqliteHttpCacheStore(connectionString);

            await provider.SetEntryAsync(primaryKey, CreatePersistenceEntry(now, maxAge: TimeSpan.FromMinutes(1), mustRevalidate: true, eTag: "\"etag\""), CancellationToken.None);

            await provider.PruneObsoleteEntriesAsync(now, CancellationToken.None);
            var remainingEntries = await provider.GetEntriesAsync(primaryKey, CancellationToken.None);

            Assert.Single(remainingEntries);
        }
        finally
        {
            if (Directory.Exists(tempDirectory))
            {
                Directory.Delete(tempDirectory, recursive: true);
            }
        }
    }

    [Fact]
    public async Task InMemoryProviderConcurrentWritesToTheSameKeyKeepOneEntryPerSecondaryKey()
    {
        var provider = new InMemoryHttpCacheStore();
        var primaryKey = "http://example.com/concurrent";
        var now = new DateTimeOffset(2026, 03, 12, 12, 00, 00, TimeSpan.Zero);

        // Every write replaces the stored array, so the read-modify-write has to survive contention.
        var writes = Enumerable.Range(0, 64).Select(i => Task.Run(async () =>
        {
            var entry = CreatePersistenceEntry(now, maxAge: TimeSpan.FromHours(1), mustRevalidate: false);
            entry.SecondaryKeyHeaders = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["Accept-Language"] = "lang-" + (i % 4).ToString(CultureInfo.InvariantCulture),
            };

            await provider.SetEntryAsync(primaryKey, entry, CancellationToken.None);
        }));

        await Task.WhenAll(writes);

        var entries = await provider.GetEntriesAsync(primaryKey, CancellationToken.None);
        Assert.HasCount(4, entries);
    }

    [Fact]
    public async Task SqliteProviderKeepsAnInMemoryDatabaseAliveWithoutAnExternalConnection()
    {
        var connectionString = CreateInMemorySqliteConnectionString();
        var now = new DateTimeOffset(2026, 03, 12, 12, 00, 00, TimeSpan.Zero);

        // No anchor connection held by the caller: the store keeps the in-memory database alive itself.
        using var provider = new SqliteHttpCacheStore(connectionString);
        await provider.SetEntryAsync("http://example.com/a", CreatePersistenceEntry(now, maxAge: TimeSpan.FromHours(1), mustRevalidate: false), CancellationToken.None);

        Assert.Single(await provider.GetEntriesAsync("http://example.com/a", CancellationToken.None));
    }

    [Fact]
    public async Task SqliteProviderThrowsAfterDispose()
    {
        var connectionString = CreateInMemorySqliteConnectionString();
        var now = new DateTimeOffset(2026, 03, 12, 12, 00, 00, TimeSpan.Zero);

        var provider = new SqliteHttpCacheStore(connectionString);
        await provider.SetEntryAsync("http://example.com/a", CreatePersistenceEntry(now, maxAge: TimeSpan.FromHours(1), mustRevalidate: false), CancellationToken.None);
        provider.Dispose();

        await Assert.ThrowsAsync<ObjectDisposedException>(async () => await provider.GetEntriesAsync("http://example.com/a", CancellationToken.None));
    }

    [Fact]
    public void SqliteProviderDisposeIsIdempotent()
    {
        var provider = new SqliteHttpCacheStore(CreateInMemorySqliteConnectionString());
        provider.Dispose();
        provider.Dispose();
    }

    [Fact]
    public async Task InMemoryProviderConcurrentSavesToTheSamePathAllSucceed()
    {
        var tempDirectory = Path.Combine(Path.GetTempPath(), "meziantou-http-cache", Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture));
        var filePath = Path.Combine(tempDirectory, "http-cache.json");
        var now = new DateTimeOffset(2026, 03, 12, 12, 00, 00, TimeSpan.Zero);

        try
        {
            Directory.CreateDirectory(tempDirectory);

            var provider = new InMemoryHttpCacheStore();
            await provider.SetEntryAsync("http://example.com/a", CreatePersistenceEntry(now, maxAge: TimeSpan.FromHours(1), mustRevalidate: false), CancellationToken.None);

            // A fixed ".tmp" name made two concurrent saves collide on FileShare.None.
            var saves = Enumerable.Range(0, 8).Select(_ => provider.SaveToFileAsync(filePath, CancellationToken.None).AsTask());
            await Task.WhenAll(saves);

            var reloaded = new InMemoryHttpCacheStore();
            await reloaded.LoadFromFileAsync(filePath, CancellationToken.None);
            Assert.Single(await reloaded.GetEntriesAsync("http://example.com/a", CancellationToken.None));
        }
        finally
        {
            if (Directory.Exists(tempDirectory))
            {
                Directory.Delete(tempDirectory, recursive: true);
            }
        }
    }

    [Fact]
    public async Task InMemoryProviderSaveLeavesNoTemporaryFileBehind()
    {
        var tempDirectory = Path.Combine(Path.GetTempPath(), "meziantou-http-cache", Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture));
        var filePath = Path.Combine(tempDirectory, "http-cache.json");
        var now = new DateTimeOffset(2026, 03, 12, 12, 00, 00, TimeSpan.Zero);

        try
        {
            Directory.CreateDirectory(tempDirectory);

            var provider = new InMemoryHttpCacheStore();
            await provider.SetEntryAsync("http://example.com/a", CreatePersistenceEntry(now, maxAge: TimeSpan.FromHours(1), mustRevalidate: false), CancellationToken.None);
            await provider.SaveToFileAsync(filePath, CancellationToken.None);

            Assert.Equal([filePath], Directory.GetFiles(tempDirectory));
        }
        finally
        {
            if (Directory.Exists(tempDirectory))
            {
                Directory.Delete(tempDirectory, recursive: true);
            }
        }
    }

    [Fact]
    public async Task WhenStoreIsBoundedThenLeastRecentlyUsedResponseIsEvicted()
    {
        var originRequestCount = 0;
        using var originHandler = new MockResponseHandler(request =>
        {
            originRequestCount++;
            return CreateCacheableResponse(request.RequestUri!.AbsolutePath);
        });

        var cacheStore = new InMemoryHttpCacheStore(new HttpCacheStoreLimits
        {
            // Keep at most 1,000 responses, and at most 50 MB of responses
            MaximumEntryCount = 1000,
            MaximumTotalSize = 50 * 1024 * 1024,
        });

        using var cachingHandler = new HttpCachingDelegateHandler(originHandler, cacheStore);
        using var httpClient = new HttpClient(cachingHandler);

        for (var i = 0; i < 1001; i++)
        {
            using var response = await httpClient.GetAsync("https://example.com/" + i.ToString(CultureInfo.InvariantCulture), CancellationToken.None);
        }

        // The first response is the least recently used one, so it was evicted to store the last one
        using var lastResponse = await httpClient.GetAsync("https://example.com/1000", CancellationToken.None);
        Assert.NotNull(lastResponse.Headers.Age);
        using var firstResponse = await httpClient.GetAsync("https://example.com/0", CancellationToken.None);
        Assert.Null(firstResponse.Headers.Age);
        Assert.Equal(1002, originRequestCount);
    }

    [Theory]
    [InlineData(0L)]
    [InlineData(-1L)]
    public void HttpCacheStoreLimitsRejectsNonPositiveValues(long limit)
    {
        var limits = new HttpCacheStoreLimits();

        Assert.Throws<ArgumentOutOfRangeException>("value", () => limits.MaximumEntryCount = limit);
        Assert.Throws<ArgumentOutOfRangeException>("value", () => limits.MaximumTotalSize = limit);
        Assert.Null(limits.MaximumEntryCount);
        Assert.Null(limits.MaximumTotalSize);
    }

    public static TheoryData<string> BoundedStoreKinds => ["InMemory", "Sqlite"];

    [Theory]
    [MemberData(nameof(BoundedStoreKinds))]
    public async Task BoundedProviderEvictsTheLeastRecentlyUsedEntryWhenTheEntryCountIsExceeded(string storeKind)
    {
        await using var store = CreateBoundedStore(storeKind, new HttpCacheStoreLimits { MaximumEntryCount = 2 });
        var provider = store.Store;
        var now = new DateTimeOffset(2026, 03, 12, 12, 00, 00, TimeSpan.Zero);

        await provider.SetEntryAsync("a", CreatePersistenceEntry(now, maxAge: TimeSpan.FromHours(1), mustRevalidate: false), CancellationToken.None);
        await provider.SetEntryAsync("b", CreatePersistenceEntry(now, maxAge: TimeSpan.FromHours(1), mustRevalidate: false), CancellationToken.None);

        // Reading "a" makes "b" the least recently used entry
        Assert.Single(await provider.GetEntriesAsync("a", CancellationToken.None));
        await provider.SetEntryAsync("c", CreatePersistenceEntry(now, maxAge: TimeSpan.FromHours(1), mustRevalidate: false), CancellationToken.None);

        Assert.Single(await provider.GetEntriesAsync("a", CancellationToken.None));
        Assert.Empty(await provider.GetEntriesAsync("b", CancellationToken.None));
        Assert.Single(await provider.GetEntriesAsync("c", CancellationToken.None));
    }

    [Theory]
    [MemberData(nameof(BoundedStoreKinds))]
    public async Task BoundedProviderEvictsEntriesWhenTheTotalSizeIsExceeded(string storeKind)
    {
        await using var store = CreateBoundedStore(storeKind, new HttpCacheStoreLimits { MaximumTotalSize = 10 });
        var provider = store.Store;
        var now = new DateTimeOffset(2026, 03, 12, 12, 00, 00, TimeSpan.Zero);

        await provider.SetEntryAsync("a", CreatePersistenceEntry(now, maxAge: TimeSpan.FromHours(1), mustRevalidate: false, size: 4), CancellationToken.None);
        await provider.SetEntryAsync("b", CreatePersistenceEntry(now, maxAge: TimeSpan.FromHours(1), mustRevalidate: false, size: 4), CancellationToken.None);
        await provider.SetEntryAsync("c", CreatePersistenceEntry(now, maxAge: TimeSpan.FromHours(1), mustRevalidate: false, size: 4), CancellationToken.None);

        Assert.Empty(await provider.GetEntriesAsync("a", CancellationToken.None));
        Assert.Single(await provider.GetEntriesAsync("b", CancellationToken.None));
        Assert.Single(await provider.GetEntriesAsync("c", CancellationToken.None));

        // An entry larger than the limit is not kept, and evicts every other entry
        await provider.SetEntryAsync("d", CreatePersistenceEntry(now, maxAge: TimeSpan.FromHours(1), mustRevalidate: false, size: 11), CancellationToken.None);

        Assert.Empty(await provider.GetEntriesAsync("b", CancellationToken.None));
        Assert.Empty(await provider.GetEntriesAsync("c", CancellationToken.None));
        Assert.Empty(await provider.GetEntriesAsync("d", CancellationToken.None));
    }

    [Theory]
    [MemberData(nameof(BoundedStoreKinds))]
    public async Task BoundedProviderCountsEachVariantAndReplacementsOnce(string storeKind)
    {
        await using var store = CreateBoundedStore(storeKind, new HttpCacheStoreLimits { MaximumEntryCount = 3, MaximumTotalSize = 9 });
        var provider = store.Store;
        var now = new DateTimeOffset(2026, 03, 12, 12, 00, 00, TimeSpan.Zero);

        // Replacing an entry releases the size of the previous one
        await provider.SetEntryAsync("a", CreatePersistenceEntry(now, maxAge: TimeSpan.FromHours(1), mustRevalidate: false, size: 3), CancellationToken.None);
        await provider.SetEntryAsync("a", CreatePersistenceEntry(now, maxAge: TimeSpan.FromHours(1), mustRevalidate: false, size: 3), CancellationToken.None);
        await provider.SetEntryAsync("a", CreatePersistenceEntry(now, maxAge: TimeSpan.FromHours(1), mustRevalidate: false, size: 3), CancellationToken.None);
        await provider.SetEntryAsync("a", CreatePersistenceEntry(now, maxAge: TimeSpan.FromHours(1), mustRevalidate: false, languageVariant: "fr", size: 3), CancellationToken.None);
        await provider.SetEntryAsync("b", CreatePersistenceEntry(now, maxAge: TimeSpan.FromHours(1), mustRevalidate: false, size: 3), CancellationToken.None);

        Assert.HasCount(2, await provider.GetEntriesAsync("a", CancellationToken.None));
        Assert.Single(await provider.GetEntriesAsync("b", CancellationToken.None));

        // Each variant is an entry: storing a fourth one evicts the least recently used variant
        await provider.SetEntryAsync("b", CreatePersistenceEntry(now, maxAge: TimeSpan.FromHours(1), mustRevalidate: false, languageVariant: "fr", size: 3), CancellationToken.None);

        var remainingEntries = await provider.GetEntriesAsync("a", CancellationToken.None);
        Assert.Single(remainingEntries);
        Assert.HasCount(2, await provider.GetEntriesAsync("b", CancellationToken.None));
    }

    [Theory]
    [MemberData(nameof(BoundedStoreKinds))]
    public async Task BoundedProviderRemoveAndPruneReleaseTheirEntries(string storeKind)
    {
        await using var store = CreateBoundedStore(storeKind, new HttpCacheStoreLimits { MaximumEntryCount = 2 });
        var provider = store.Store;
        var now = new DateTimeOffset(2026, 03, 12, 12, 00, 00, TimeSpan.Zero);

        await provider.SetEntryAsync("removed", CreatePersistenceEntry(now, maxAge: TimeSpan.FromHours(1), mustRevalidate: false), CancellationToken.None);
        await provider.SetEntryAsync("obsolete", CreatePersistenceEntry(now, maxAge: TimeSpan.FromMinutes(1), mustRevalidate: false), CancellationToken.None);
        await provider.RemoveEntriesAsync("removed", CancellationToken.None);
        await provider.PruneObsoleteEntriesAsync(CancellationToken.None);

        // Nothing is left to evict, so both new entries are kept
        await provider.SetEntryAsync("a", CreatePersistenceEntry(now, maxAge: TimeSpan.FromHours(1), mustRevalidate: false), CancellationToken.None);
        await provider.SetEntryAsync("b", CreatePersistenceEntry(now, maxAge: TimeSpan.FromHours(1), mustRevalidate: false), CancellationToken.None);

        Assert.Single(await provider.GetEntriesAsync("a", CancellationToken.None));
        Assert.Single(await provider.GetEntriesAsync("b", CancellationToken.None));
        Assert.Empty(await provider.GetEntriesAsync("removed", CancellationToken.None));
        Assert.Empty(await provider.GetEntriesAsync("obsolete", CancellationToken.None));
    }

    [Theory]
    [MemberData(nameof(BoundedStoreKinds))]
    public async Task BoundedProviderStaysWithinItsLimitsUnderConcurrentWrites(string storeKind)
    {
        await using var store = CreateBoundedStore(storeKind, new HttpCacheStoreLimits { MaximumEntryCount = 8 });
        var provider = store.Store;
        var now = new DateTimeOffset(2026, 03, 12, 12, 00, 00, TimeSpan.Zero);

        var writes = Enumerable.Range(0, 64).Select(i => Task.Run(async () =>
        {
            var primaryKey = "http://example.com/" + i.ToString(CultureInfo.InvariantCulture);
            await provider.SetEntryAsync(primaryKey, CreatePersistenceEntry(now, maxAge: TimeSpan.FromHours(1), mustRevalidate: false), CancellationToken.None);
            await provider.GetEntriesAsync(primaryKey, CancellationToken.None);
        }));
        await Task.WhenAll(writes);

        var remainingEntryCount = 0;
        for (var i = 0; i < 64; i++)
        {
            remainingEntryCount += (await provider.GetEntriesAsync("http://example.com/" + i.ToString(CultureInfo.InvariantCulture), CancellationToken.None)).Count;
        }

        Assert.Equal(8, remainingEntryCount);
    }

    [Fact]
    public async Task InMemoryProviderLoadingAFileEnforcesTheLimits()
    {
        var tempDirectory = Path.Combine(Path.GetTempPath(), "meziantou-http-cache", Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture));
        var filePath = Path.Combine(tempDirectory, "http-cache.json");
        var now = new DateTimeOffset(2026, 03, 12, 12, 00, 00, TimeSpan.Zero);

        try
        {
            var unboundedProvider = new InMemoryHttpCacheStore();
            for (var i = 0; i < 5; i++)
            {
                await unboundedProvider.SetEntryAsync("http://example.com/" + i.ToString(CultureInfo.InvariantCulture), CreatePersistenceEntry(now, maxAge: TimeSpan.FromHours(1), mustRevalidate: false), CancellationToken.None);
            }

            await unboundedProvider.SaveToFileAsync(filePath, CancellationToken.None);

            var boundedProvider = new InMemoryHttpCacheStore(new HttpCacheStoreLimits { MaximumEntryCount = 2 });
            await boundedProvider.LoadFromFileAsync(filePath, CancellationToken.None);

            var remainingEntryCount = 0;
            for (var i = 0; i < 5; i++)
            {
                remainingEntryCount += (await boundedProvider.GetEntriesAsync("http://example.com/" + i.ToString(CultureInfo.InvariantCulture), CancellationToken.None)).Count;
            }

            Assert.Equal(2, remainingEntryCount);
        }
        finally
        {
            if (Directory.Exists(tempDirectory))
            {
                Directory.Delete(tempDirectory, recursive: true);
            }
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SqliteProviderBoundsCountTheRowsOfAnUnboundedStoreAndOfAnEarlierVersion(bool hasLastAccess)
    {
        await using var directory = TemporaryDirectory.Create();
        var connectionString = CreateSqliteConnectionString(directory / "http-cache.db");
        var now = new DateTimeOffset(2026, 03, 12, 12, 00, 00, TimeSpan.Zero);

        // A database written by a version that had neither the statistics nor No-Vary-Search. A later one had the recency in the table.
        using (var connection = new SqliteConnection(connectionString))
        {
            await connection.OpenAsync(CancellationToken.None);
            using var command = connection.CreateCommand();
            command.CommandText = """
                CREATE TABLE HttpCacheEntries (
                PrimaryKey TEXT NOT NULL, SecondaryKey TEXT NOT NULL, SecondaryKeyMatchNone INTEGER NOT NULL, SecondaryKeyHeadersJson TEXT NULL,
                RequestTimeUtcTicks INTEGER NOT NULL, ResponseTimeUtcTicks INTEGER NOT NULL, ResponseDateUtcTicks INTEGER NOT NULL, AgeValueTicks INTEGER NOT NULL,
                MaxAgeTicks INTEGER NULL, SharedMaxAgeTicks INTEGER NULL, ExpiresUtcTicks INTEGER NULL,
                MustRevalidate INTEGER NOT NULL, ProxyRevalidate INTEGER NOT NULL, ResponseNoCache INTEGER NOT NULL, Public INTEGER NOT NULL, Private INTEGER NOT NULL,
                NoTransform INTEGER NOT NULL, Immutable INTEGER NOT NULL, StaleIfErrorTicks INTEGER NULL, ETag TEXT NULL, LastModifiedUtcTicks INTEGER NULL,
                SerializedResponse BLOB NOT NULL, StaleAtUtcTicks INTEGER NULL, DeleteWhenExpired INTEGER NULL, Payload BLOB NULL,
                PRIMARY KEY(PrimaryKey, SecondaryKey));
                """;
            await command.ExecuteNonQueryAsync(CancellationToken.None);
            if (hasLastAccess)
            {
                command.CommandText = "ALTER TABLE HttpCacheEntries ADD COLUMN LastAccess INTEGER NULL";
                await command.ExecuteNonQueryAsync(CancellationToken.None);
            }

            // The first row is the most recently used one
            foreach (var (primaryKey, lastAccess) in new[] { ("legacy1", 2), ("legacy2", 1) })
            {
                command.CommandText =
                    "INSERT INTO HttpCacheEntries (PrimaryKey, SecondaryKey, SecondaryKeyMatchNone, RequestTimeUtcTicks, ResponseTimeUtcTicks, ResponseDateUtcTicks, AgeValueTicks, MaxAgeTicks, " +
                    "MustRevalidate, ProxyRevalidate, ResponseNoCache, Public, Private, NoTransform, Immutable, SerializedResponse, StaleAtUtcTicks, DeleteWhenExpired) " +
                    "VALUES ($primaryKey, $secondaryKey, 0, $now, $now, $now, 0, 36000000000, 0, 0, 0, 0, 0, 0, 0, X'010203', $now + 36000000000, 1)";
                command.Parameters.Clear();
                command.Parameters.AddWithValue("$primaryKey", primaryKey);
                command.Parameters.AddWithValue("$secondaryKey", new HttpCachePersistenceEntry().ComputeSecondaryKeyHash());
                command.Parameters.AddWithValue("$now", now.UtcTicks);
                await command.ExecuteNonQueryAsync(CancellationToken.None);
                if (hasLastAccess)
                {
                    command.CommandText = "UPDATE HttpCacheEntries SET LastAccess = $lastAccess WHERE PrimaryKey = $primaryKey";
                    command.Parameters.AddWithValue("$lastAccess", lastAccess);
                    await command.ExecuteNonQueryAsync(CancellationToken.None);
                }
            }
        }

        using (var unboundedProvider = new SqliteHttpCacheStore(connectionString))
        {
            var legacyEntry = Assert.Single(await unboundedProvider.GetEntriesAsync("legacy1", CancellationToken.None));
            Assert.Equal(TimeSpan.FromHours(1), legacyEntry.MaxAge);
            Assert.Equal<byte>([1, 2, 3], legacyEntry.SerializedResponse.ToArray());
            await unboundedProvider.SetEntryAsync("a", CreatePersistenceEntry(now, maxAge: TimeSpan.FromHours(1), mustRevalidate: false), CancellationToken.None);
            await unboundedProvider.SetEntryAsync("b", CreatePersistenceEntry(now, maxAge: TimeSpan.FromHours(1), mustRevalidate: false), CancellationToken.None);
        }

        if (hasLastAccess)
        {
            using var provider = new SqliteHttpCacheStore(connectionString, new HttpCacheStoreLimits { MaximumEntryCount = 4 });
            await provider.SetEntryAsync("c", CreatePersistenceEntry(now, maxAge: TimeSpan.FromHours(1), mustRevalidate: false), CancellationToken.None);
            Assert.Empty(await provider.GetEntriesAsync("legacy2", CancellationToken.None));
            await provider.RemoveEntriesAsync("c", CancellationToken.None);
        }

        // The rows of the earlier version go first, then the least recently used one
        using var boundedProvider = new SqliteHttpCacheStore(connectionString, new HttpCacheStoreLimits { MaximumEntryCount = 2 });
        await boundedProvider.SetEntryAsync("c", CreatePersistenceEntry(now, maxAge: TimeSpan.FromHours(1), mustRevalidate: false), CancellationToken.None);
        Assert.Empty(await boundedProvider.GetEntriesAsync("legacy1", CancellationToken.None));
        Assert.Empty(await boundedProvider.GetEntriesAsync("legacy2", CancellationToken.None));
        Assert.Empty(await boundedProvider.GetEntriesAsync("a", CancellationToken.None));
        Assert.Single(await boundedProvider.GetEntriesAsync("b", CancellationToken.None));
        Assert.Single(await boundedProvider.GetEntriesAsync("c", CancellationToken.None));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SqliteProviderCanBeReadWhileAnotherConnectionHoldsTheWriteLock(bool bounded)
    {
        await using var directory = TemporaryDirectory.Create();
        var connectionString = new SqliteConnectionStringBuilder { DataSource = directory / "http-cache.db", Pooling = false, DefaultTimeout = 1 }.ToString();
        var limits = bounded ? new HttpCacheStoreLimits { MaximumEntryCount = 10 } : null;
        var errors = new List<Exception>();
        using var originHandler = new CallbackHandler((_, _) => CreateCacheableResponse("Hello"));
        using var store = new SqliteHttpCacheStore(connectionString, limits);
        using var handler = new HttpCachingDelegateHandler(originHandler, store, new HttpCachingOptions { OnStoreError = errors.Add });
        using var client = new HttpClient(handler);
        Assert.Equal("Hello", await client.GetStringAsync("https://example.com/data", CancellationToken.None));

        using var writer = new SqliteConnection(connectionString);
        await writer.OpenAsync(CancellationToken.None);
        await using var transaction = await writer.BeginTransactionAsync(CancellationToken.None);
        using (var command = writer.CreateCommand())
        {
            command.Transaction = (SqliteTransaction)transaction;
            command.CommandText = "UPDATE HttpCacheEntries SET ETag = 'locked'";
            await command.ExecuteNonQueryAsync(CancellationToken.None);
        }

        Assert.Equal("Hello", await client.GetStringAsync("https://example.com/data", CancellationToken.None));

        // An application that starts in the meantime reads the database too
        using var secondStore = new SqliteHttpCacheStore(connectionString, limits);
        using var secondHandler = new HttpCachingDelegateHandler(originHandler, secondStore, new HttpCachingOptions { OnStoreError = errors.Add });
        using var secondClient = new HttpClient(secondHandler);
        Assert.Equal("Hello", await secondClient.GetStringAsync("https://example.com/data", CancellationToken.None));

        Assert.Equal(1, originHandler.RequestCount);
        Assert.Empty(errors);
    }

    [Fact]
    public async Task SqliteProviderReadsDoNotWriteTheResponses()
    {
        await using var directory = TemporaryDirectory.Create();
        var databasePath = directory / "http-cache.db";
        using var provider = new SqliteHttpCacheStore(new SqliteConnectionStringBuilder { DataSource = databasePath, Pooling = false }.ToString(), new HttpCacheStoreLimits { MaximumEntryCount = 10 });
        var now = new DateTimeOffset(2026, 03, 12, 12, 00, 00, TimeSpan.Zero);
        await provider.SetEntryAsync("a", CreatePersistenceEntry(now, maxAge: TimeSpan.FromHours(1), mustRevalidate: false), CancellationToken.None);

        var content = await ReadDatabaseAsync();
        Assert.Single(await provider.GetEntriesAsync("a", CancellationToken.None));
        Assert.Equal(content, await ReadDatabaseAsync());

        // The next write records the read
        await provider.SetEntryAsync("b", CreatePersistenceEntry(now, maxAge: TimeSpan.FromHours(1), mustRevalidate: false), CancellationToken.None);
        Assert.NotEqual(content, await ReadDatabaseAsync());

        async Task<byte[]> ReadDatabaseAsync()
        {
            // The store has the file open
            await using var stream = new FileStream(databasePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var result = new MemoryStream();
            await stream.CopyToAsync(result, CancellationToken.None);
            return result.ToArray();
        }
    }

    [Fact]
    public async Task SqliteProviderKeepsTheRecencyOfManyReads()
    {
        using var provider = new SqliteHttpCacheStore(CreateInMemorySqliteConnectionString(), new HttpCacheStoreLimits { MaximumEntryCount = 5000 });
        var now = new DateTimeOffset(2026, 03, 12, 12, 00, 00, TimeSpan.Zero);
        for (var i = 0; i < 5000; i++)
        {
            await provider.SetEntryAsync(i.ToString(CultureInfo.InvariantCulture), CreatePersistenceEntry(now, maxAge: TimeSpan.FromHours(1), mustRevalidate: false), CancellationToken.None);
        }

        // More reads than what the store remembers between two writes: the last ones count
        for (var i = 0; i < 4500; i++)
        {
            Assert.Single(await provider.GetEntriesAsync(i.ToString(CultureInfo.InvariantCulture), CancellationToken.None));
        }

        await provider.SetEntryAsync("new", CreatePersistenceEntry(now, maxAge: TimeSpan.FromHours(1), mustRevalidate: false), CancellationToken.None);
        Assert.Empty(await provider.GetEntriesAsync("0", CancellationToken.None));
        Assert.Single(await provider.GetEntriesAsync("4499", CancellationToken.None));
    }

    [Fact]
    public async Task SqliteProviderReturnsTheMetadataWithoutTheResponses()
    {
        using var provider = new SqliteHttpCacheStore(CreateInMemorySqliteConnectionString());
        await AssertMetadataAsync(provider);
    }

    [Theory, RunIf(TestOperatingSystems.Linux)]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RedisProviderReturnsTheMetadataWithoutTheResponses(bool bounded)
    {
        await using var redisContainer = await StartRedisContainerAsync();
        using var connection = await ConnectionMultiplexer.ConnectAsync(redisContainer.GetConnectionString());
        await AssertMetadataAsync(new RedisHttpCacheStore(connection, "test", bounded ? new HttpCacheStoreLimits { MaximumEntryCount = 10 } : null));

        // The entries, and what goes with them, are removed together
        var database = connection.GetDatabase();
        Assert.Equal(0L, await database.SetLengthAsync("test:primary-keys"));
        Assert.Equal(bounded ? 1L : 0L, (long)await database.ExecuteAsync("DBSIZE"));
    }

    private static async Task AssertMetadataAsync(IHttpCacheStore provider)
    {
        var now = new DateTimeOffset(2026, 03, 12, 12, 00, 00, TimeSpan.Zero);
        await provider.SetEntryAsync("a", CreatePersistenceEntry(now, maxAge: TimeSpan.FromHours(1), mustRevalidate: false, languageVariant: "fr", size: 3), CancellationToken.None);
        await provider.SetEntryAsync("a", CreatePersistenceEntry(now, maxAge: TimeSpan.FromHours(2), mustRevalidate: true, languageVariant: "en", eTag: "\"v1\"", size: 5), CancellationToken.None);
        await provider.SetEntryAsync("b", CreatePersistenceEntry(now, maxAge: TimeSpan.FromHours(3), mustRevalidate: false, size: 4), CancellationToken.None);

        var metadata = await provider.GetEntriesMetadataAsync(["b", "missing", "a"], CancellationToken.None);
        Assert.NotNull(metadata);
        Assert.Equal([1, 0, 2], metadata.Select(static entries => entries.Count));
        Assert.All(metadata.SelectMany(static entries => entries), static entry => Assert.Equal(0, entry.SerializedResponse.Length));

        var selected = metadata[2].Single(static entry => entry.SecondaryKeyHeaders!["Accept-Language"] is "en");
        Assert.Equal(TimeSpan.FromHours(2), selected.MaxAge);
        Assert.Equal("\"v1\"", selected.ETag);
        Assert.True(selected.MustRevalidate);

        var entry = await provider.GetEntryAsync("a", selected, CancellationToken.None);
        Assert.NotNull(entry);
        Assert.Equal(TimeSpan.FromHours(2), entry.MaxAge);
        Assert.Equal<byte>([1, 2, 3, 4, 5], entry.SerializedResponse.ToArray());

        // The entry was removed since its metadata was read
        await provider.RemoveEntriesAsync("a", CancellationToken.None);
        Assert.Null(await provider.GetEntryAsync("a", selected, CancellationToken.None));
        Assert.Single(await provider.GetEntriesAsync("b", CancellationToken.None));
        await provider.RemoveEntriesAsync("b", CancellationToken.None);
    }

    [Fact]
    public async Task WhenTheStoreReturnsTheMetadataThenOnlyTheSelectedResponseIsLoaded()
    {
        var store = new MetadataStore();
        using var originHandler = new CallbackHandler((request, _) =>
        {
            var response = CreateCacheableResponse("Hello " + request.Headers.AcceptLanguage);
            response.Headers.TryAddWithoutValidation("Vary", "Accept-Language");
            return response;
        });
        using var handler = new HttpCachingDelegateHandler(originHandler, store);
        using var client = new HttpClient(handler);
        for (var i = 0; i < 2; i++)
        {
            foreach (var language in new[] { "en", "fr", "de" })
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, "https://example.com/data");
                request.Headers.AcceptLanguage.ParseAdd(language);
                using var response = await client.SendAsync(request, CancellationToken.None);
                Assert.Equal("Hello " + language, await response.Content.ReadAsStringAsync(CancellationToken.None));
            }
        }

        Assert.Equal(3, originHandler.RequestCount);
        Assert.Equal(6, store.MetadataLookupCount);
        Assert.Equal(3, store.EntryLookupCount);
    }

    private sealed class MetadataStore : IHttpCacheStore
    {
        private readonly InMemoryHttpCacheStore _inner = new();

        public int MetadataLookupCount { get; private set; }
        public int EntryLookupCount { get; private set; }

        public ValueTask<IReadOnlyCollection<HttpCachePersistenceEntry>> GetEntriesAsync(string primaryKey, CancellationToken cancellationToken) => throw new InvalidOperationException("The responses must not be loaded");

        public async ValueTask<IReadOnlyList<IReadOnlyCollection<HttpCachePersistenceEntry>>?> GetEntriesMetadataAsync(IReadOnlyList<string> primaryKeys, CancellationToken cancellationToken)
        {
            MetadataLookupCount++;
            var result = new List<IReadOnlyCollection<HttpCachePersistenceEntry>>();
            foreach (var primaryKey in primaryKeys)
            {
                var entries = (await _inner.GetEntriesAsync(primaryKey, cancellationToken)).Select(static entry => entry.Clone()).ToList();
                entries.ForEach(static entry => entry.SerializedResponse = default);
                result.Add(entries);
            }

            return result;
        }

        public async ValueTask<HttpCachePersistenceEntry?> GetEntryAsync(string primaryKey, HttpCachePersistenceEntry metadata, CancellationToken cancellationToken)
        {
            EntryLookupCount++;
            return (await _inner.GetEntriesAsync(primaryKey, cancellationToken)).FirstOrDefault(entry => HttpCachePersistenceEntry.HasSameSecondaryKey(entry, metadata));
        }

        public ValueTask SetEntryAsync(string primaryKey, HttpCachePersistenceEntry entry, CancellationToken cancellationToken) => _inner.SetEntryAsync(primaryKey, entry, cancellationToken);
        public ValueTask RemoveEntriesAsync(string primaryKey, CancellationToken cancellationToken) => _inner.RemoveEntriesAsync(primaryKey, cancellationToken);
    }

    [Theory]
    [MemberData(nameof(BoundedStoreKinds))]
    public async Task WhenTheResponseWasStoredByAnEarlierVersionThenItIsServed(string storeKind)
    {
        await using var store = CreateBoundedStore(storeKind, new HttpCacheStoreLimits { MaximumEntryCount = 10 });
        var now = DateTimeOffset.UtcNow;
        await store.Store.SetEntryAsync(
            "GET https://example.com/data",
            new HttpCachePersistenceEntry
            {
                RequestTime = now,
                ResponseTime = now,
                ResponseDate = now,
                MaxAge = TimeSpan.FromHours(1),
                SerializedResponse = """{"HttpStatusCode":200,"ReasonPhrase":"OK","Headers":[{"Key":"Cache-Control","Value":["max-age=3600"]}],"ContentHeaders":[{"Key":"Content-Type","Value":["text/plain"]}],"TrailingHeaders":[],"Content":"SGVsbG8="}"""u8.ToArray(),
            },
            CancellationToken.None);

        using var originHandler = new CallbackHandler((_, _) => throw new InvalidOperationException("The response is stored"));
        using var handler = new HttpCachingDelegateHandler(originHandler, store.Store);
        using var client = new HttpClient(handler);
        using var response = await client.GetAsync("https://example.com/data", CancellationToken.None);
        Assert.Equal("Hello", await response.Content.ReadAsStringAsync(CancellationToken.None));
        Assert.Equal("text/plain", response.Content.Headers.ContentType?.MediaType);
    }

    [Theory]
    [InlineData("""{"Entries":{"a":null}}""", false, 0)]
    [InlineData("""{"Entries":{"a":null}}""", true, 0)]
    [InlineData("""{"Entries":{"a":[null]}}""", false, 0)]
    [InlineData("""{"Entries":{"a":[null]}}""", true, 0)]
    [InlineData("""{"Entries":{"b":null,"a":[null,{"MaxAge":"01:00:00","SerializedResponse":"AAAA"}]}}""", false, 1)]
    [InlineData("""{"Entries":{"b":null,"a":[null,{"MaxAge":"01:00:00","SerializedResponse":"AAAA"}]}}""", true, 1)]
    [InlineData("""{"Entries":null}""", false, 0)]
    [InlineData("null", true, 0)]
    public async Task InMemoryProviderIgnoresTheNullsOfAFile(string json, bool bounded, int expectedCount)
    {
        await using var directory = TemporaryDirectory.Create();
        var filePath = directory / "http-cache.json";
        await File.WriteAllTextAsync(filePath, json, CancellationToken.None);
        var provider = bounded ? new InMemoryHttpCacheStore(new HttpCacheStoreLimits { MaximumEntryCount = 10 }) : new InMemoryHttpCacheStore();
        await provider.LoadFromFileAsync(filePath, CancellationToken.None);

        Assert.HasCount(expectedCount, await provider.GetEntriesAsync("a", CancellationToken.None));
        Assert.Empty(await provider.GetEntriesAsync("b", CancellationToken.None));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RedisProviderStopsWaitingWhenTheCallerCancels(bool bounded)
    {
        // The server never answers
        using var connection = DispatchProxy.Create<IConnectionMultiplexer, RedisProxy>();
        var provider = new RedisHttpCacheStore(connection, "test", bounded ? new HttpCacheStoreLimits { MaximumEntryCount = 10 } : null);
        var entry = CreatePersistenceEntry(DateTimeOffset.UtcNow, maxAge: TimeSpan.FromHours(1), mustRevalidate: false);

        await AssertCanceledAsync(async cancellationToken => await provider.GetEntriesAsync("a", cancellationToken));
        await AssertCanceledAsync(async cancellationToken => await provider.GetEntriesMetadataAsync(["a"], cancellationToken));
        await AssertCanceledAsync(async cancellationToken => await provider.GetEntryAsync("a", entry, cancellationToken));
        await AssertCanceledAsync(async cancellationToken => await provider.SetEntryAsync("a", entry, cancellationToken));
        await AssertCanceledAsync(async cancellationToken => await provider.RemoveEntriesAsync("a", cancellationToken));
        await AssertCanceledAsync(async cancellationToken => await provider.PruneObsoleteEntriesAsync(cancellationToken));

        static async Task AssertCanceledAsync(Func<CancellationToken, Task> action)
        {
            using var cancellationTokenSource = new CancellationTokenSource();
            var task = action(cancellationTokenSource.Token);
            Assert.False(task.IsCompleted);
            await cancellationTokenSource.CancelAsync();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => task.WaitAsync(TimeSpan.FromSeconds(30), CancellationToken.None));
        }
    }

    [Fact]
    public async Task RedisProviderSendsTheCommandsOfALookupTogether()
    {
        using var connection = DispatchProxy.Create<IConnectionMultiplexer, RedisProxy>();
        var proxy = (RedisProxy)connection;
        var provider = new RedisHttpCacheStore(connection, "test");
        using var cancellationTokenSource = new CancellationTokenSource();

        // The server has not answered the first command when the second one is sent
        var lookup = provider.GetEntriesMetadataAsync(["a", "b"], cancellationTokenSource.Token).AsTask();
        Assert.Equal([nameof(IDatabase.HashValuesAsync), nameof(IDatabase.HashValuesAsync)], proxy.Database.Commands);
        await cancellationTokenSource.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => lookup);
    }

    [Fact]
    public async Task RedisProviderPruneRemovesTheEntriesOfTheVersionsWithoutPayloads()
    {
        using var connection = DispatchProxy.Create<IConnectionMultiplexer, RedisProxy>();
        var proxy = (RedisProxy)connection;
        var provider = new RedisHttpCacheStore(connection, "test");
        var now = new DateTimeOffset(2026, 03, 12, 12, 00, 00, TimeSpan.Zero);

        // Both entries have a validator, so they can be used when they are stale. The earlier versions wrote the whole entry in one hash.
        var entry = CreatePersistenceEntry(now, maxAge: TimeSpan.FromMinutes(1), mustRevalidate: false);
        entry.ETag = "\"v1\"";
        RedisValue metadata = JsonSerializer.Serialize(entry);
        proxy.Database.Results[nameof(IDatabase.SetMembersAsync)] = new RedisValue[] { "test:entries:key" };
        proxy.Database.Results[nameof(IDatabase.HashGetAllAsync)] = new HashEntry[] { new("legacy", metadata), new("current", metadata) };
        proxy.Database.Results[nameof(IDatabase.HashKeysAsync)] = new RedisValue[] { "current" };
        proxy.Database.Results[nameof(IDatabase.ScriptEvaluateAsync)] = RedisResult.Create((RedisValue)0);

        await provider.PruneObsoleteEntriesAsync(now, CancellationToken.None);
        Assert.Equal(new RedisValue[] { "unchanged", "legacy", metadata }, proxy.Database.ScriptArguments);
    }

    /// <summary>A connection to a server that never answers, except the commands that have a result. It implements the connection and the database.</summary>
    public class RedisProxy : DispatchProxy
    {
        private IDatabase? _database;

        private readonly List<string> _commands = [];

        public IReadOnlyList<string> Commands => _commands;

        /// <summary>Gets the results of the commands, by name.</summary>
        public Dictionary<string, object> Results { get; } = new(StringComparer.Ordinal);

        /// <summary>Gets the arguments of the last script.</summary>
        public IReadOnlyList<RedisValue>? ScriptArguments { get; private set; }

        public RedisProxy Database => (RedisProxy)(object)(_database ??= DispatchProxy.Create<IDatabase, RedisProxy>());

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            ArgumentNullException.ThrowIfNull(targetMethod);
            if (targetMethod.Name is nameof(IConnectionMultiplexer.GetDatabase))
                return Database;

            if (targetMethod.ReturnType == typeof(void))
                return null;

            _commands.Add(targetMethod.Name);
            if (targetMethod.Name is nameof(IDatabase.ScriptEvaluateAsync))
            {
                ScriptArguments = args?.OfType<RedisValue[]>().SingleOrDefault();
            }

            // Without a result, the task never completes
            var resultType = targetMethod.ReturnType.GetGenericArguments().Single();
            var completionSource = Activator.CreateInstance(typeof(TaskCompletionSource<>).MakeGenericType(resultType))!;
            if (Results.TryGetValue(targetMethod.Name, out var result))
            {
                completionSource.GetType().GetMethod(nameof(TaskCompletionSource<>.SetResult))!.Invoke(completionSource, [result]);
            }

            return completionSource.GetType().GetProperty(nameof(TaskCompletionSource<>.Task))!.GetValue(completionSource);
        }
    }

    [Fact, RunIf(TestOperatingSystems.Linux)]
    public async Task RedisProviderPruneRemovesEverythingAboutTheEntries()
    {
        await using var redisContainer = await StartRedisContainerAsync();
        using var connection = await ConnectionMultiplexer.ConnectAsync(redisContainer.GetConnectionString());
        var database = connection.GetDatabase();
        var provider = new RedisHttpCacheStore(connection, "test");
        var now = new DateTimeOffset(2026, 03, 12, 12, 00, 00, TimeSpan.Zero);

        await provider.SetEntryAsync("obsolete", CreatePersistenceEntry(now, maxAge: TimeSpan.FromMinutes(1), mustRevalidate: false), CancellationToken.None);
        await provider.SetEntryAsync("mixed", CreatePersistenceEntry(now, maxAge: TimeSpan.FromMinutes(1), mustRevalidate: false, languageVariant: "en"), CancellationToken.None);
        await provider.SetEntryAsync("mixed", CreatePersistenceEntry(now, maxAge: TimeSpan.FromHours(1), mustRevalidate: false, languageVariant: "fr"), CancellationToken.None);

        // A key whose hash expired or was removed by another tool, and an entry that cannot be read
        await database.SetAddAsync("test:primary-keys", "test:entries:missing");
        await database.SetAddAsync("test:primary-keys", "test:entries:corrupted");
        await database.HashSetAsync("test:entries:corrupted", "field", "not json");

        // An entry of a version that kept the response with the metadata: it has a validator, but no payload
        var legacyEntry = CreatePersistenceEntry(now, maxAge: TimeSpan.FromHours(1), mustRevalidate: false);
        legacyEntry.ETag = "\"v1\"";
        await database.SetAddAsync("test:primary-keys", "test:entries:legacy");
        await database.HashSetAsync("test:entries:legacy", "field", JsonSerializer.Serialize(legacyEntry));

        await provider.PruneObsoleteEntriesAsync(now, CancellationToken.None);
        Assert.Empty(await provider.GetEntriesAsync("obsolete", CancellationToken.None));
        var entry = Assert.Single(await provider.GetEntriesAsync("mixed", CancellationToken.None));
        Assert.Equal("fr", entry.SecondaryKeyHeaders!["Accept-Language"]);
        Assert.Equal(1L, await database.SetLengthAsync("test:primary-keys"));

        // The index, the metadata and the payloads of the remaining key
        Assert.Equal(3L, (long)await database.ExecuteAsync("DBSIZE"));
    }

    [Fact, RunIf(TestOperatingSystems.Linux)]
    public async Task RedisProviderEvictsTheLeastRecentlyUsedEntries()
    {
        await using var redisContainer = await StartRedisContainerAsync();

        using var connection = await ConnectionMultiplexer.ConnectAsync(redisContainer.GetConnectionString());
        var keyPrefix = "meziantou-http-cache-tests:" + Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture);
        var provider = new RedisHttpCacheStore(connection, keyPrefix, new HttpCacheStoreLimits { MaximumEntryCount = 2, MaximumTotalSize = 10 });
        var now = new DateTimeOffset(2026, 03, 12, 12, 00, 00, TimeSpan.Zero);

        await provider.SetEntryAsync("a", CreatePersistenceEntry(now, maxAge: TimeSpan.FromHours(1), mustRevalidate: false), CancellationToken.None);
        await provider.SetEntryAsync("b", CreatePersistenceEntry(now, maxAge: TimeSpan.FromHours(1), mustRevalidate: false), CancellationToken.None);
        Assert.Single(await provider.GetEntriesAsync("a", CancellationToken.None));
        await provider.SetEntryAsync("c", CreatePersistenceEntry(now, maxAge: TimeSpan.FromHours(1), mustRevalidate: false), CancellationToken.None);

        Assert.Single(await provider.GetEntriesAsync("a", CancellationToken.None));
        Assert.Empty(await provider.GetEntriesAsync("b", CancellationToken.None));
        Assert.Single(await provider.GetEntriesAsync("c", CancellationToken.None));

        // 8 bytes exceed the size limit with any other entry
        await provider.SetEntryAsync("d", CreatePersistenceEntry(now, maxAge: TimeSpan.FromHours(1), mustRevalidate: false, size: 8), CancellationToken.None);
        Assert.Empty(await provider.GetEntriesAsync("a", CancellationToken.None));
        Assert.Empty(await provider.GetEntriesAsync("c", CancellationToken.None));
        Assert.Single(await provider.GetEntriesAsync("d", CancellationToken.None));

        // Removing and pruning release their entries
        await provider.RemoveEntriesAsync("d", CancellationToken.None);
        await provider.SetEntryAsync("obsolete", CreatePersistenceEntry(now, maxAge: TimeSpan.FromMinutes(1), mustRevalidate: false), CancellationToken.None);
        await provider.PruneObsoleteEntriesAsync(CancellationToken.None);
        await provider.SetEntryAsync("e", CreatePersistenceEntry(now, maxAge: TimeSpan.FromHours(1), mustRevalidate: false), CancellationToken.None);
        await provider.SetEntryAsync("f", CreatePersistenceEntry(now, maxAge: TimeSpan.FromHours(1), mustRevalidate: false), CancellationToken.None);
        Assert.Single(await provider.GetEntriesAsync("e", CancellationToken.None));
        Assert.Single(await provider.GetEntriesAsync("f", CancellationToken.None));

        var database = connection.GetDatabase();
        Assert.Equal(2L, (long)await database.HashGetAsync(keyPrefix + ":statistics", "count"));
        Assert.Equal(6L, (long)await database.HashGetAsync(keyPrefix + ":statistics", "size"));
        Assert.Equal(2L, await database.SetLengthAsync(keyPrefix + ":primary-keys"));
    }

    [SuppressMessage("Reliability", "CA2000:Dispose objects before losing scope", Justification = "Ownership is transferred to the caller")]
    private static BoundedStore CreateBoundedStore(string storeKind, HttpCacheStoreLimits limits)
    {
        return storeKind switch
        {
            "InMemory" => new BoundedStore(new InMemoryHttpCacheStore(limits)),
            "Sqlite" => new BoundedStore(new SqliteHttpCacheStore(CreateInMemorySqliteConnectionString(), limits)),
            _ => throw new ArgumentOutOfRangeException(nameof(storeKind), storeKind, message: null),
        };
    }

    private sealed record BoundedStore(IHttpCacheStore Store) : IAsyncDisposable
    {
        public ValueTask DisposeAsync()
        {
            (Store as IDisposable)?.Dispose();
            return ValueTask.CompletedTask;
        }
    }

    private static HttpCachePersistenceEntry CreatePersistenceEntry(
        DateTimeOffset now,
        TimeSpan maxAge,
        bool mustRevalidate,
        string? eTag = null,
        TimeSpan? staleIfError = null,
        string? languageVariant = null,
        int size = 3)
    {
        var requestTime = now - TimeSpan.FromMinutes(3);
        var responseTime = now - TimeSpan.FromMinutes(2);

        return new HttpCachePersistenceEntry
        {
            RequestTime = requestTime,
            ResponseTime = responseTime,
            ResponseDate = responseTime,
            AgeValue = TimeSpan.Zero,
            MaxAge = maxAge,
            MustRevalidate = mustRevalidate,
            ETag = eTag,
            StaleIfError = staleIfError,
            SecondaryKeyHeaders = languageVariant is null ? null : new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["Accept-Language"] = languageVariant },
            SerializedResponse = Enumerable.Range(1, size).Select(i => (byte)i).ToArray(),
        };
    }

    private static string CreateSqliteConnectionString(string databasePath)
    {
        var builder = new SqliteConnectionStringBuilder
        {
            DataSource = databasePath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Cache = SqliteCacheMode.Shared,
            Pooling = false,
        };

        return builder.ToString();
    }

    private static string CreateInMemorySqliteConnectionString()
    {
        var builder = new SqliteConnectionStringBuilder
        {
            DataSource = "MeziantouHttpCacheTests_" + Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture),
            Mode = SqliteOpenMode.Memory,
            Cache = SqliteCacheMode.Shared,
            Pooling = false,
        };

        return builder.ToString();
    }

    private static SqliteConnection CreateSqliteAnchorConnection(string connectionString)
    {
        var connection = new SqliteConnection(connectionString);
        connection.Open();
        return connection;
    }

    private static async Task<RedisContainer> StartRedisContainerAsync()
    {
        const int MaxRetries = 3;
        for (var i = 0; ; i++)
        {
            var definition = ContainerDefinition.CreateRedis();
            definition.Logging.Logger = XUnitLogger.CreateLogger();
            var redisContainer = definition.CreateContainer();
            try
            {
                await redisContainer.StartAsync();
                return redisContainer;
            }
            catch when (i < MaxRetries)
            {
                await redisContainer.DisposeAsync();
                await Task.Delay(1000);
            }
        }
    }

    private static HttpResponseMessage CreateCacheableResponse(string content)
    {
        var response = new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(content),
        };

        response.Headers.TryAddWithoutValidation("Cache-Control", "max-age=600");
        return response;
    }

    #region HttpCaching_CustomStore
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
    #endregion

    private sealed class MockResponseHandler(Func<HttpRequestMessage, HttpResponseMessage> responseFunc) : DelegatingHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            return Task.FromResult(responseFunc(request));
        }
    }

    private sealed class SpyPersistenceProvider : IHttpCacheStore
    {
        private readonly InMemoryHttpCacheStore _innerProvider = new();

        public int GetEntriesCallCount => _getEntriesCallCount;
        public int SetEntryCallCount => _setEntryCallCount;

        private int _getEntriesCallCount;
        private int _setEntryCallCount;

        public async ValueTask<IReadOnlyCollection<HttpCachePersistenceEntry>> GetEntriesAsync(string primaryKey, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _getEntriesCallCount);
            return await _innerProvider.GetEntriesAsync(primaryKey, cancellationToken).ConfigureAwait(false);
        }

        public ValueTask RemoveEntriesAsync(string primaryKey, CancellationToken cancellationToken)
        {
            return _innerProvider.RemoveEntriesAsync(primaryKey, cancellationToken);
        }

        public ValueTask SetEntryAsync(string primaryKey, HttpCachePersistenceEntry entry, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _setEntryCallCount);
            return _innerProvider.SetEntryAsync(primaryKey, entry, cancellationToken);
        }
    }
}
