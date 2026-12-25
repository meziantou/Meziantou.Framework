using System.Buffers.Binary;
using System.Buffers.Text;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using StackExchange.Redis;

namespace Meziantou.Framework.Http.Caching.Redis;

/// <summary>
/// Stores HTTP cache entries in Redis.
/// </summary>
public sealed class RedisHttpCacheStore : IHttpCacheStore
{
    // The entries of a primary key are in two hashes, whose fields are the secondary keys: the entries hash has the metadata of the
    // entries, which is what a lookup needs to select one, and the payloads hash has the whole entries (see SerializePayload).
    // The keys of a store are always modified together, by a script, so that no reader and no failure of the connection can see or
    // leave an entry without its payload or missing from the set of the primary keys.
    // The members of the sorted set (recency) and of the hash of sizes of a bounded store are "<secondary key> <entries key>": the
    // secondary key is hexadecimal, so the first space separates them.
    private const string PayloadsKeySuffix = ":payloads";

    // KEYS: entries, payloads, primary keys. ARGV: secondary key, metadata, payload.
    private const string SetUnboundedEntryScript = """
        redis.call('HSET', KEYS[1], ARGV[1], ARGV[2])
        redis.call('HSET', KEYS[2], ARGV[1], ARGV[3])
        redis.call('SADD', KEYS[3], KEYS[1])
        return 0
        """;

    // KEYS: entries, payloads, primary keys, recency, sizes, statistics.
    // ARGV: secondary key, metadata, payload, size, maximum count, maximum size (-1 for none), suffix of the payloads keys.
    private const string SetBoundedEntryScript = """
        local member = ARGV[1] .. ' ' .. KEYS[1]
        redis.call('HSET', KEYS[1], ARGV[1], ARGV[2])
        redis.call('HSET', KEYS[2], ARGV[1], ARGV[3])
        redis.call('SADD', KEYS[3], KEYS[1])
        local size = tonumber(ARGV[4])
        local previousSize = redis.call('HGET', KEYS[5], member)
        if previousSize then
          redis.call('HINCRBY', KEYS[6], 'size', size - tonumber(previousSize))
        else
          redis.call('HINCRBY', KEYS[6], 'count', 1)
          redis.call('HINCRBY', KEYS[6], 'size', size)
        end
        redis.call('HSET', KEYS[5], member, size)
        redis.call('ZADD', KEYS[4], redis.call('HINCRBY', KEYS[6], 'clock', 1), member)
        local maxCount = tonumber(ARGV[5])
        local maxSize = tonumber(ARGV[6])
        while true do
          local count = tonumber(redis.call('HGET', KEYS[6], 'count') or 0)
          local total = tonumber(redis.call('HGET', KEYS[6], 'size') or 0)
          if (maxCount < 0 or count <= maxCount) and (maxSize < 0 or total <= maxSize) then
            break
          end
          local oldest = redis.call('ZRANGE', KEYS[4], 0, 0)
          if #oldest == 0 then
            break
          end
          local victim = oldest[1]
          local separator = string.find(victim, ' ', 1, true)
          local victimField = string.sub(victim, 1, separator - 1)
          local victimKey = string.sub(victim, separator + 1)
          redis.call('HDEL', victimKey, victimField)
          redis.call('HDEL', victimKey .. ARGV[7], victimField)
          if redis.call('HLEN', victimKey) == 0 then
            redis.call('SREM', KEYS[3], victimKey)
          end
          redis.call('HINCRBY', KEYS[6], 'count', -1)
          redis.call('HINCRBY', KEYS[6], 'size', -tonumber(redis.call('HGET', KEYS[5], victim) or 0))
          redis.call('HDEL', KEYS[5], victim)
          redis.call('ZREM', KEYS[4], victim)
        end
        return 0
        """;

    // KEYS: entries, payloads, recency, statistics. ARGV: secondary key. Returns the payload.
    private const string GetEntryScript = """
        local payload = redis.call('HGET', KEYS[2], ARGV[1])
        if payload then
          redis.call('ZADD', KEYS[3], 'XX', redis.call('HINCRBY', KEYS[4], 'clock', 1), ARGV[1] .. ' ' .. KEYS[1])
        end
        return payload
        """;

    // KEYS: entries, payloads, recency, statistics. Returns the payloads.
    private const string GetEntriesScript = """
        local values = redis.call('HGETALL', KEYS[2])
        local payloads = {}
        if #values > 0 then
          local clock = redis.call('HINCRBY', KEYS[4], 'clock', 1)
          for i = 1, #values, 2 do
            redis.call('ZADD', KEYS[3], 'XX', clock, values[i] .. ' ' .. KEYS[1])
            payloads[#payloads + 1] = values[i + 1]
          end
        end
        return payloads
        """;

    // KEYS: entries, payloads, primary keys, recency, sizes, statistics.
    // ARGV: 'all' to remove all the entries, or 'unchanged' followed by the secondary key and the metadata of each entry to remove:
    // an entry that was replaced since its metadata was read is kept.
    // An unbounded store has no size, but it may use the keys of a store that was bounded.
    private const string RemoveEntriesScript = """
        local fields = {}
        if ARGV[1] == 'all' then
          fields = redis.call('HKEYS', KEYS[1])
        else
          for i = 2, #ARGV, 2 do
            if redis.call('HGET', KEYS[1], ARGV[i]) == ARGV[i + 1] then
              fields[#fields + 1] = ARGV[i]
            end
          end
        end
        for _, field in ipairs(fields) do
          local member = field .. ' ' .. KEYS[1]
          redis.call('HDEL', KEYS[1], field)
          redis.call('HDEL', KEYS[2], field)
          local size = redis.call('HGET', KEYS[5], member)
          if size then
            redis.call('HINCRBY', KEYS[6], 'count', -1)
            redis.call('HINCRBY', KEYS[6], 'size', -tonumber(size))
            redis.call('HDEL', KEYS[5], member)
            redis.call('ZREM', KEYS[4], member)
          end
        end
        if redis.call('HLEN', KEYS[1]) == 0 then
          redis.call('DEL', KEYS[2])
          redis.call('SREM', KEYS[3], KEYS[1])
        end
        return 0
        """;

    private static readonly JsonTypeInfo<HttpCachePersistenceEntry> MetadataTypeInfo = CreateMetadataTypeInfo();

    private readonly IDatabase _database;
    private readonly RedisKey _primaryKeysSetKey;
    private readonly RedisKey _recencyKey;
    private readonly RedisKey _sizesKey;
    private readonly RedisKey _statisticsKey;
    private readonly string _keyPrefix;
    private readonly long? _maximumEntryCount;
    private readonly long? _maximumTotalSize;

    /// <summary>
    /// Initializes a new instance of the <see cref="RedisHttpCacheStore"/> class with no limit.
    /// </summary>
    /// <param name="connectionMultiplexer">The Redis connection multiplexer.</param>
    /// <param name="keyPrefix">The key prefix used to isolate cache entries in Redis.</param>
    /// <remarks>
    /// The store updates its keys with Lua scripts. With Redis Cluster, the keys of the store must be in the same slot: use a
    /// key prefix with a hash tag, such as <c>{MyApp}:HttpCache</c>.
    /// </remarks>
    public RedisHttpCacheStore(IConnectionMultiplexer connectionMultiplexer, string keyPrefix = "Meziantou:HttpCache")
        : this(connectionMultiplexer, keyPrefix, limits: null)
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="RedisHttpCacheStore"/> class that evicts the least recently used
    /// entries to stay within <paramref name="limits"/>.
    /// </summary>
    /// <param name="connectionMultiplexer">The Redis connection multiplexer.</param>
    /// <param name="keyPrefix">The key prefix used to isolate cache entries in Redis.</param>
    /// <param name="limits">The bounds of the store, or <see langword="null"/> for no limit. The values are read once, by the constructor.</param>
    /// <remarks>
    /// The store updates its keys with Lua scripts. With Redis Cluster, the keys of the store must be in the same slot: use a
    /// key prefix with a hash tag, such as <c>{MyApp}:HttpCache</c>.
    /// </remarks>
    public RedisHttpCacheStore(IConnectionMultiplexer connectionMultiplexer, string keyPrefix, HttpCacheStoreLimits? limits)
    {
        ArgumentNullException.ThrowIfNull(connectionMultiplexer);
        ArgumentException.ThrowIfNullOrWhiteSpace(keyPrefix);

        _database = connectionMultiplexer.GetDatabase();
        _keyPrefix = keyPrefix.TrimEnd(':');
        _primaryKeysSetKey = _keyPrefix + ":primary-keys";
        _recencyKey = _keyPrefix + ":recency";
        _sizesKey = _keyPrefix + ":sizes";
        _statisticsKey = _keyPrefix + ":statistics";
        _maximumEntryCount = limits?.MaximumEntryCount;
        _maximumTotalSize = limits?.MaximumTotalSize;
    }

    private bool IsBounded => _maximumEntryCount is not null || _maximumTotalSize is not null;

    /// <inheritdoc />
    public async ValueTask<IReadOnlyCollection<HttpCachePersistenceEntry>> GetEntriesAsync(string primaryKey, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(primaryKey);

        cancellationToken.ThrowIfCancellationRequested();

        var storageKey = GetPrimaryStorageKey(primaryKey);
        RedisValue[] values;
        if (IsBounded)
        {
            var result = await _database.ScriptEvaluateAsync(GetEntriesScript, [storageKey, GetPayloadsStorageKey(storageKey), _recencyKey, _statisticsKey]).WaitAsync(cancellationToken).ConfigureAwait(false);
            values = (RedisValue[]?)result ?? [];
        }
        else
        {
            values = await _database.HashValuesAsync(GetPayloadsStorageKey(storageKey)).WaitAsync(cancellationToken).ConfigureAwait(false);
        }

        return DeserializeEntries(values, TryDeserializePayload);
    }

    /// <inheritdoc />
    public async ValueTask<IReadOnlyList<IReadOnlyCollection<HttpCachePersistenceEntry>>?> GetEntriesMetadataAsync(IReadOnlyList<string> primaryKeys, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(primaryKeys);

        cancellationToken.ThrowIfCancellationRequested();

        // The commands are sent together, so a lookup waits for the server once
        var tasks = new Task<RedisValue[]>[primaryKeys.Count];
        for (var i = 0; i < tasks.Length; i++)
        {
            tasks[i] = _database.HashValuesAsync(GetPrimaryStorageKey(primaryKeys[i]));
        }

        var values = await Task.WhenAll(tasks).WaitAsync(cancellationToken).ConfigureAwait(false);
        return Array.ConvertAll(values, static values => DeserializeEntries(values, TryDeserializeMetadata));
    }

    /// <inheritdoc />
    public async ValueTask<HttpCachePersistenceEntry?> GetEntryAsync(string primaryKey, HttpCachePersistenceEntry metadata, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(primaryKey);
        ArgumentNullException.ThrowIfNull(metadata);

        cancellationToken.ThrowIfCancellationRequested();

        var storageKey = GetPrimaryStorageKey(primaryKey);
        RedisValue secondaryKey = metadata.ComputeSecondaryKeyHash();
        RedisValue value;
        if (IsBounded)
        {
            var result = await _database.ScriptEvaluateAsync(GetEntryScript, [storageKey, GetPayloadsStorageKey(storageKey), _recencyKey, _statisticsKey], [secondaryKey]).WaitAsync(cancellationToken).ConfigureAwait(false);
            value = (RedisValue)result;
        }
        else
        {
            value = await _database.HashGetAsync(GetPayloadsStorageKey(storageKey), secondaryKey).WaitAsync(cancellationToken).ConfigureAwait(false);
        }

        return TryDeserializePayload(value);
    }

    /// <inheritdoc />
    public async ValueTask SetEntryAsync(string primaryKey, HttpCachePersistenceEntry entry, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(primaryKey);
        ArgumentNullException.ThrowIfNull(entry);

        cancellationToken.ThrowIfCancellationRequested();

        var storageKey = GetPrimaryStorageKey(primaryKey);
        var payloadsKey = GetPayloadsStorageKey(storageKey);
        var secondaryKey = entry.ComputeSecondaryKeyHash();
        var metadata = JsonSerializer.SerializeToUtf8Bytes(entry, MetadataTypeInfo);
        var payload = SerializePayload(metadata, entry.SerializedResponse.Span);
        var task = IsBounded
            ? _database.ScriptEvaluateAsync(
                SetBoundedEntryScript,
                [storageKey, payloadsKey, _primaryKeysSetKey, _recencyKey, _sizesKey, _statisticsKey],
                [secondaryKey, metadata, payload, entry.SerializedResponse.Length, _maximumEntryCount ?? -1, _maximumTotalSize ?? -1, PayloadsKeySuffix])
            : _database.ScriptEvaluateAsync(
                SetUnboundedEntryScript,
                [storageKey, payloadsKey, _primaryKeysSetKey],
                [secondaryKey, metadata, payload]);
        await task.WaitAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async ValueTask RemoveEntriesAsync(string primaryKey, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(primaryKey);

        cancellationToken.ThrowIfCancellationRequested();

        await RemoveEntriesAsync(GetPrimaryStorageKey(primaryKey), ["all"], cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Removes expired entries that cannot be reused when stale.
    /// </summary>
    /// <param name="cancellationToken">The cancellation token.</param>
    public ValueTask PruneObsoleteEntriesAsync(CancellationToken cancellationToken = default)
    {
        return PruneObsoleteEntriesAsync(DateTimeOffset.UtcNow, cancellationToken);
    }

    /// <summary>
    /// Removes expired entries that cannot be reused when stale.
    /// </summary>
    /// <param name="now">The current time used to evaluate expiration.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    public async ValueTask PruneObsoleteEntriesAsync(DateTimeOffset now, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var storageKeys = await _database.SetMembersAsync(_primaryKeysSetKey).WaitAsync(cancellationToken).ConfigureAwait(false);
        foreach (var storageKeyValue in storageKeys)
        {
            if (storageKeyValue.IsNullOrEmpty)
                continue;

            var storageKey = (RedisKey)storageKeyValue.ToString();
            var hashEntries = await _database.HashGetAllAsync(storageKey).WaitAsync(cancellationToken).ConfigureAwait(false);

            // The versions of the store that kept the response with the metadata did not write a payload: no lookup can use their entries.
            // An entry that is written or removed between the two reads is not the one that the script compares, so it is left alone.
            RedisValue[] fieldsWithPayload = hashEntries.Length is 0 ? [] : await _database.HashKeysAsync(GetPayloadsStorageKey(storageKey)).WaitAsync(cancellationToken).ConfigureAwait(false);
            var usableFields = fieldsWithPayload.ToHashSet();

            List<RedisValue> arguments = ["unchanged"];
            foreach (var hashEntry in hashEntries)
            {
                var entry = TryDeserializeMetadata(hashEntry.Value);
                if (entry is null || entry.IsObsolete(now) || !usableFields.Contains(hashEntry.Name))
                {
                    arguments.Add(hashEntry.Name);
                    arguments.Add(hashEntry.Value);
                }
            }

            // Without any entry, the script removes the key from the set of the primary keys, unless an entry was added since
            if (arguments.Count > 1 || hashEntries.Length is 0)
            {
                await RemoveEntriesAsync(storageKey, [.. arguments], cancellationToken).ConfigureAwait(false);
            }
        }
    }

    private Task<RedisResult> RemoveEntriesAsync(RedisKey storageKey, RedisValue[] arguments, CancellationToken cancellationToken)
    {
        return _database.ScriptEvaluateAsync(
            RemoveEntriesScript,
            [storageKey, GetPayloadsStorageKey(storageKey), _primaryKeysSetKey, _recencyKey, _sizesKey, _statisticsKey],
            arguments).WaitAsync(cancellationToken);
    }

    private static RedisKey GetPayloadsStorageKey(RedisKey storageKey) => storageKey.Append(PayloadsKeySuffix);

    private RedisKey GetPrimaryStorageKey(string primaryKey)
    {
        var encodedPrimaryKey = EncodePrimaryKey(primaryKey);
        return _keyPrefix + ":entries:" + encodedPrimaryKey;
    }

    private static JsonTypeInfo<HttpCachePersistenceEntry> CreateMetadataTypeInfo()
    {
        var options = new JsonSerializerOptions(RedisSerializationContext.Default.Options)
        {
            TypeInfoResolver = RedisSerializationContext.Default.WithAddedModifier(static typeInfo =>
            {
                for (var i = typeInfo.Properties.Count - 1; i >= 0; i--)
                {
                    if (typeInfo.Properties[i].Name is nameof(HttpCachePersistenceEntry.SerializedResponse))
                    {
                        typeInfo.Properties.RemoveAt(i);
                    }
                }
            }),
        };

        return (JsonTypeInfo<HttpCachePersistenceEntry>)options.GetTypeInfo(typeof(HttpCachePersistenceEntry));
    }

    /// <summary>
    /// Creates the value that holds a whole entry: the length of the metadata (a little-endian 32-bit integer), the metadata and
    /// the response. A single read gives metadata and a response that come from the same write.
    /// </summary>
    internal static byte[] SerializePayload(ReadOnlySpan<byte> metadata, ReadOnlySpan<byte> serializedResponse)
    {
        var result = new byte[sizeof(int) + metadata.Length + serializedResponse.Length];
        BinaryPrimitives.WriteInt32LittleEndian(result, metadata.Length);
        metadata.CopyTo(result.AsSpan(sizeof(int)));
        serializedResponse.CopyTo(result.AsSpan(sizeof(int) + metadata.Length));
        return result;
    }

    internal static HttpCachePersistenceEntry? TryDeserializePayload(RedisValue value)
    {
        var payload = (byte[]?)value;
        if (payload is null || payload.Length < sizeof(int))
            return null;

        var metadataLength = BinaryPrimitives.ReadInt32LittleEndian(payload);
        if (metadataLength < 0 || metadataLength > payload.Length - sizeof(int))
            return null;

        var entry = TryDeserializeMetadata(payload.AsSpan(sizeof(int), metadataLength));
        if (entry is not null)
        {
            entry.SerializedResponse = payload.AsMemory(sizeof(int) + metadataLength);
        }

        return entry;
    }

    private static HttpCachePersistenceEntry? TryDeserializeMetadata(RedisValue value) => TryDeserializeMetadata((byte[]?)value);

    private static HttpCachePersistenceEntry? TryDeserializeMetadata(ReadOnlySpan<byte> metadata)
    {
        try
        {
            return JsonSerializer.Deserialize(metadata, MetadataTypeInfo);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static List<HttpCachePersistenceEntry> DeserializeEntries(RedisValue[] values, Func<RedisValue, HttpCachePersistenceEntry?> deserialize)
    {
        var entries = new List<HttpCachePersistenceEntry>(values.Length);
        foreach (var value in values)
        {
            if (deserialize(value) is { } entry)
            {
                entries.Add(entry);
            }
        }

        return entries;
    }

    private static string EncodePrimaryKey(string primaryKey)
    {
        var bytes = Encoding.UTF8.GetBytes(primaryKey);
        return Base64Url.EncodeToString(bytes);
    }
}
