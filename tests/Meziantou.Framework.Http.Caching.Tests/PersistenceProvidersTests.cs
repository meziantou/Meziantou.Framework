using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Net;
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
    public async Task SqliteProviderPruneHandlesLegacyRowsWithoutCleanupMetadata()
    {
        var tempDirectory = Path.Combine(Path.GetTempPath(), "meziantou-http-cache", Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture));
        var databasePath = Path.Combine(tempDirectory, "http-cache.db");
        var connectionString = CreateSqliteConnectionString(databasePath);
        var primaryKey = "http://example.com/cleanup";
        var now = new DateTimeOffset(2026, 03, 12, 12, 00, 00, TimeSpan.Zero);

        try
        {
            Directory.CreateDirectory(tempDirectory);

            var entry = CreatePersistenceEntry(now, maxAge: TimeSpan.FromMinutes(1), mustRevalidate: true);
            var payload = JsonSerializer.SerializeToUtf8Bytes(entry);

            var connectionStringBuilder = new SqliteConnectionStringBuilder
            {
                DataSource = databasePath,
                Mode = SqliteOpenMode.ReadWriteCreate,
                Cache = SqliteCacheMode.Shared,
                Pooling = false,
            };

            using (var connection = new SqliteConnection(connectionStringBuilder.ToString()))
            {
                await connection.OpenAsync(CancellationToken.None);

                using (var createCommand = connection.CreateCommand())
                {
                    createCommand.CommandText =
                        "CREATE TABLE HttpCacheEntries (" +
                        "PrimaryKey TEXT NOT NULL, " +
                        "SecondaryKey TEXT NOT NULL, " +
                        "Payload BLOB NOT NULL, " +
                        "PRIMARY KEY(PrimaryKey, SecondaryKey))";
                    await createCommand.ExecuteNonQueryAsync(CancellationToken.None);
                }

                using (var insertCommand = connection.CreateCommand())
                {
                    insertCommand.CommandText =
                        "INSERT INTO HttpCacheEntries (PrimaryKey, SecondaryKey, Payload) " +
                        "VALUES ($primaryKey, $secondaryKey, $payload)";
                    insertCommand.Parameters.AddWithValue("$primaryKey", primaryKey);
                    insertCommand.Parameters.AddWithValue("$secondaryKey", "legacy-row");
                    insertCommand.Parameters.AddWithValue("$payload", payload);
                    await insertCommand.ExecuteNonQueryAsync(CancellationToken.None);
                }
            }

            using var provider = new SqliteHttpCacheStore(connectionString);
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

    [Fact]
    public async Task SqliteProviderBoundsCountTheRowsOfAnUnboundedStoreAndOfAnEarlierVersion()
    {
        var tempDirectory = Path.Combine(Path.GetTempPath(), "meziantou-http-cache", Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture));
        var databasePath = Path.Combine(tempDirectory, "http-cache.db");
        var connectionString = CreateSqliteConnectionString(databasePath);
        var now = new DateTimeOffset(2026, 03, 12, 12, 00, 00, TimeSpan.Zero);

        try
        {
            Directory.CreateDirectory(tempDirectory);

            // A database written by a version that had neither LastAccess nor the statistics
            using (var connection = new SqliteConnection(connectionString))
            {
                await connection.OpenAsync(CancellationToken.None);
                using var createCommand = connection.CreateCommand();
                createCommand.CommandText =
                    "CREATE TABLE HttpCacheEntries (" +
                    "PrimaryKey TEXT NOT NULL, " +
                    "SecondaryKey TEXT NOT NULL, " +
                    "Payload BLOB NULL, " +
                    "PRIMARY KEY(PrimaryKey, SecondaryKey))";
                await createCommand.ExecuteNonQueryAsync(CancellationToken.None);

                using var insertCommand = connection.CreateCommand();
                insertCommand.CommandText = "INSERT INTO HttpCacheEntries (PrimaryKey, SecondaryKey, Payload) VALUES ('legacy', 'legacy-row', $payload)";
                insertCommand.Parameters.AddWithValue("$payload", JsonSerializer.SerializeToUtf8Bytes(CreatePersistenceEntry(now, maxAge: TimeSpan.FromHours(1), mustRevalidate: false)));
                await insertCommand.ExecuteNonQueryAsync(CancellationToken.None);
            }

            using (var unboundedProvider = new SqliteHttpCacheStore(connectionString))
            {
                await unboundedProvider.SetEntryAsync("a", CreatePersistenceEntry(now, maxAge: TimeSpan.FromHours(1), mustRevalidate: false), CancellationToken.None);
                await unboundedProvider.SetEntryAsync("b", CreatePersistenceEntry(now, maxAge: TimeSpan.FromHours(1), mustRevalidate: false), CancellationToken.None);
            }

            using var boundedProvider = new SqliteHttpCacheStore(connectionString, new HttpCacheStoreLimits { MaximumEntryCount = 2 });
            await boundedProvider.SetEntryAsync("c", CreatePersistenceEntry(now, maxAge: TimeSpan.FromHours(1), mustRevalidate: false), CancellationToken.None);

            // The row without a recency goes first, then the least recently used one
            Assert.Empty(await boundedProvider.GetEntriesAsync("legacy", CancellationToken.None));
            Assert.Empty(await boundedProvider.GetEntriesAsync("a", CancellationToken.None));
            Assert.Single(await boundedProvider.GetEntriesAsync("b", CancellationToken.None));
            Assert.Single(await boundedProvider.GetEntriesAsync("c", CancellationToken.None));
        }
        finally
        {
            if (Directory.Exists(tempDirectory))
            {
                Directory.Delete(tempDirectory, recursive: true);
            }
        }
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

    [SuppressMessage("Reliability", "CA2000:Dispose objects before losing scope", Justification = "Ownership is transferred to the caller")]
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
