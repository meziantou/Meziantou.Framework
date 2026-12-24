using System.Text.Json;
using System.Runtime.InteropServices;
using Microsoft.Data.Sqlite;

namespace Meziantou.Framework.Http.Caching.Sqlite;

/// <summary>
/// Stores HTTP cache entries in a SQLite database.
/// </summary>
public sealed class SqliteHttpCacheStore : IHttpCacheStore, IDisposable
{
    // The columns of an entry without its response. They are stored before SerializedResponse, so that SQLite does not read the
    // pages of the response to get them.
    private const string MetadataColumnsSql =
        "SecondaryKeyMatchNone, " +
        "SecondaryKeyHeadersJson, " +
        "NoVarySearch, " +
        "NormalizedQuery, " +
        "RequestTimeUtcTicks, " +
        "ResponseTimeUtcTicks, " +
        "ResponseDateUtcTicks, " +
        "AgeValueTicks, " +
        "MaxAgeTicks, " +
        "SharedMaxAgeTicks, " +
        "ExpiresUtcTicks, " +
        "MustRevalidate, " +
        "ProxyRevalidate, " +
        "ResponseNoCache, " +
        "Public, " +
        "Private, " +
        "NoTransform, " +
        "Immutable, " +
        "StaleIfErrorTicks, " +
        "ETag, " +
        "LastModifiedUtcTicks";

    private const string EntryColumnsSql = MetadataColumnsSql + ", SerializedResponse";

    // The access counter is the largest one of the table plus one, which the index on LastAccess answers directly. A
    // counter rather than a time keeps the order exact when several entries are written within the resolution of the clock.
    private const string NextLastAccessSql = "(SELECT COALESCE(MAX(LastAccess), 0) + 1 FROM HttpCacheRecency)";

    // The number of accesses kept in memory until the next write. Beyond, the oldest ones are forgotten.
    private const int MaximumPendingAccessCount = 4096;

    // The entries read since the last write of this instance, with a number that gives their order. A lookup must neither wait for
    // the write lock of the database nor fail because of it, so the recency of the entries is only written with the next entry,
    // which is when it is needed to choose the ones to evict.
    private readonly Dictionary<(string PrimaryKey, string SecondaryKey), long> _pendingAccesses = [];
    private readonly Lock _pendingAccessesLock = new();
    private long _accessCounter;

    private readonly Lock _initializationLock = new();
    private readonly string _connectionString;
    private readonly long? _maximumEntryCount;
    private readonly long? _maximumTotalSize;
    private Task? _initializationTask;
    private SqliteConnection? _anchorConnection;
    private volatile bool _initialized;
    private volatile bool _disposed;

    /// <summary>
    /// Initializes a new instance of the <see cref="SqliteHttpCacheStore"/> class with no limit.
    /// </summary>
    /// <param name="connectionString">The SQLite connection string.</param>
    public SqliteHttpCacheStore(string connectionString)
        : this(connectionString, limits: null)
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="SqliteHttpCacheStore"/> class that evicts the least recently used
    /// entries to stay within <paramref name="limits"/>.
    /// </summary>
    /// <param name="connectionString">The SQLite connection string.</param>
    /// <param name="limits">The bounds of the store, or <see langword="null"/> for no limit. The values are read once, by the constructor.</param>
    public SqliteHttpCacheStore(string connectionString, HttpCacheStoreLimits? limits)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);

        _connectionString = new SqliteConnectionStringBuilder(connectionString).ToString();
        _maximumEntryCount = limits?.MaximumEntryCount;
        _maximumTotalSize = limits?.MaximumTotalSize;
    }

    private bool IsBounded => _maximumEntryCount is not null || _maximumTotalSize is not null;

    /// <inheritdoc />
    public async ValueTask<IReadOnlyCollection<HttpCachePersistenceEntry>> GetEntriesAsync(string primaryKey, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(primaryKey);

        cancellationToken.ThrowIfCancellationRequested();

        await EnsureInitializedAsync(cancellationToken).ConfigureAwait(false);

        await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT SecondaryKey, " + EntryColumnsSql + " FROM HttpCacheEntries WHERE PrimaryKey = $primaryKey";
        command.Parameters.AddWithValue("$primaryKey", primaryKey);

        var entries = new List<HttpCachePersistenceEntry>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            if (TryReadEntry(reader, firstOrdinal: 1, hasResponse: true) is { } entry)
            {
                entries.Add(entry);
                RecordAccess(primaryKey, reader.GetString(0));
            }
        }

        return entries;
    }

    /// <inheritdoc />
    public async ValueTask<IReadOnlyList<IReadOnlyCollection<HttpCachePersistenceEntry>>?> GetEntriesMetadataAsync(IReadOnlyList<string> primaryKeys, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(primaryKeys);

        cancellationToken.ThrowIfCancellationRequested();

        await EnsureInitializedAsync(cancellationToken).ConfigureAwait(false);

        await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT " + MetadataColumnsSql + " FROM HttpCacheEntries WHERE PrimaryKey = $primaryKey";
        var primaryKeyParameter = command.Parameters.Add("$primaryKey", SqliteType.Text);

        var result = new IReadOnlyCollection<HttpCachePersistenceEntry>[primaryKeys.Count];
        for (var i = 0; i < result.Length; i++)
        {
            var entries = new List<HttpCachePersistenceEntry>();
            primaryKeyParameter.Value = primaryKeys[i];
            await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                if (TryReadEntry(reader, firstOrdinal: 0, hasResponse: false) is { } entry)
                {
                    entries.Add(entry);
                }
            }

            result[i] = entries;
        }

        return result;
    }

    /// <inheritdoc />
    public async ValueTask<HttpCachePersistenceEntry?> GetEntryAsync(string primaryKey, HttpCachePersistenceEntry metadata, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(primaryKey);
        ArgumentNullException.ThrowIfNull(metadata);

        cancellationToken.ThrowIfCancellationRequested();

        await EnsureInitializedAsync(cancellationToken).ConfigureAwait(false);

        var secondaryKey = metadata.ComputeSecondaryKeyHash();
        await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT " + EntryColumnsSql + " FROM HttpCacheEntries WHERE PrimaryKey = $primaryKey AND SecondaryKey = $secondaryKey";
        command.Parameters.AddWithValue("$primaryKey", primaryKey);
        command.Parameters.AddWithValue("$secondaryKey", secondaryKey);

        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false) || TryReadEntry(reader, firstOrdinal: 0, hasResponse: true) is not { } entry)
            return null;

        RecordAccess(primaryKey, secondaryKey);
        return entry;
    }

    // Only a bounded store needs the recency of the entries
    private void RecordAccess(string primaryKey, string secondaryKey)
    {
        if (!IsBounded)
            return;

        lock (_pendingAccessesLock)
        {
            _pendingAccesses[(primaryKey, secondaryKey)] = ++_accessCounter;
            if (_pendingAccesses.Count > MaximumPendingAccessCount)
            {
                foreach (var access in _pendingAccesses.OrderBy(static access => access.Value).Take(MaximumPendingAccessCount / 2).ToArray())
                {
                    _pendingAccesses.Remove(access.Key);
                }
            }
        }
    }

    /// <summary>Writes the accesses recorded in memory, the oldest first.</summary>
    private static async ValueTask WriteAccessesAsync(SqliteConnection connection, SqliteTransaction transaction, KeyValuePair<(string PrimaryKey, string SecondaryKey), long>[] accesses, CancellationToken cancellationToken)
    {
        if (accesses.Length is 0)
            return;

        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "UPDATE HttpCacheRecency SET LastAccess = " + NextLastAccessSql + " WHERE PrimaryKey = $primaryKey AND SecondaryKey = $secondaryKey";
        var primaryKeyParameter = command.Parameters.Add("$primaryKey", SqliteType.Text);
        var secondaryKeyParameter = command.Parameters.Add("$secondaryKey", SqliteType.Text);
        foreach (var ((primaryKey, secondaryKey), _) in accesses)
        {
            primaryKeyParameter.Value = primaryKey;
            secondaryKeyParameter.Value = secondaryKey;
            await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    private KeyValuePair<(string PrimaryKey, string SecondaryKey), long>[] GetPendingAccesses()
    {
        lock (_pendingAccessesLock)
        {
            return [.. _pendingAccesses.OrderBy(static access => access.Value)];
        }
    }

    private void ForgetPendingAccesses(KeyValuePair<(string PrimaryKey, string SecondaryKey), long>[] accesses)
    {
        lock (_pendingAccessesLock)
        {
            foreach (var (key, value) in accesses)
            {
                // The entry may have been read again since
                if (_pendingAccesses.TryGetValue(key, out var current) && current == value)
                {
                    _pendingAccesses.Remove(key);
                }
            }
        }
    }

    /// <inheritdoc />
    public async ValueTask SetEntryAsync(string primaryKey, HttpCachePersistenceEntry entry, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(primaryKey);
        ArgumentNullException.ThrowIfNull(entry);

        cancellationToken.ThrowIfCancellationRequested();

        await EnsureInitializedAsync(cancellationToken).ConfigureAwait(false);

        var secondaryKey = entry.ComputeSecondaryKeyHash();
        var secondaryKeyHeadersJson = SerializeSecondaryKeyHeaders(entry.SecondaryKeyHeaders);
        var staleAtUtcTicks = entry.GetStaleTime().UtcDateTime.Ticks;
        var deleteWhenExpired = entry.IsUnusableWhenStale ? 1 : 0;

        await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);

        // A bounded store writes the entry and evicts the others in one transaction, so that the limits hold for the
        // other connections too
        await using var transaction = IsBounded ? (SqliteTransaction)await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false) : null;
        var accesses = transaction is null ? [] : GetPendingAccesses();
        if (transaction is not null)
        {
            await WriteAccessesAsync(connection, transaction, accesses, cancellationToken).ConfigureAwait(false);
        }

        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText =
            "INSERT INTO HttpCacheEntries(" +
            "PrimaryKey, SecondaryKey, " +
            "SecondaryKeyMatchNone, SecondaryKeyHeadersJson, NoVarySearch, NormalizedQuery, " +
            "RequestTimeUtcTicks, ResponseTimeUtcTicks, ResponseDateUtcTicks, " +
            "AgeValueTicks, MaxAgeTicks, SharedMaxAgeTicks, ExpiresUtcTicks, " +
            "MustRevalidate, ProxyRevalidate, ResponseNoCache, Public, Private, NoTransform, Immutable, " +
            "StaleIfErrorTicks, ETag, LastModifiedUtcTicks, SerializedResponse, " +
            "StaleAtUtcTicks, DeleteWhenExpired) " +
            "VALUES (" +
            "$primaryKey, $secondaryKey, " +
            "$secondaryKeyMatchNone, $secondaryKeyHeadersJson, $noVarySearch, $normalizedQuery, " +
            "$requestTimeUtcTicks, $responseTimeUtcTicks, $responseDateUtcTicks, " +
            "$ageValueTicks, $maxAgeTicks, $sharedMaxAgeTicks, $expiresUtcTicks, " +
            "$mustRevalidate, $proxyRevalidate, $responseNoCache, $public, $private, $noTransform, $immutable, " +
            "$staleIfErrorTicks, $etag, $lastModifiedUtcTicks, $serializedResponse, " +
            "$staleAtUtcTicks, $deleteWhenExpired) " +
            "ON CONFLICT(PrimaryKey, SecondaryKey) DO UPDATE SET " +
            "SecondaryKeyMatchNone = excluded.SecondaryKeyMatchNone, " +
            "SecondaryKeyHeadersJson = excluded.SecondaryKeyHeadersJson, " +
            "NoVarySearch = excluded.NoVarySearch, " +
            "NormalizedQuery = excluded.NormalizedQuery, " +
            "RequestTimeUtcTicks = excluded.RequestTimeUtcTicks, " +
            "ResponseTimeUtcTicks = excluded.ResponseTimeUtcTicks, " +
            "ResponseDateUtcTicks = excluded.ResponseDateUtcTicks, " +
            "AgeValueTicks = excluded.AgeValueTicks, " +
            "MaxAgeTicks = excluded.MaxAgeTicks, " +
            "SharedMaxAgeTicks = excluded.SharedMaxAgeTicks, " +
            "ExpiresUtcTicks = excluded.ExpiresUtcTicks, " +
            "MustRevalidate = excluded.MustRevalidate, " +
            "ProxyRevalidate = excluded.ProxyRevalidate, " +
            "ResponseNoCache = excluded.ResponseNoCache, " +
            "Public = excluded.Public, " +
            "Private = excluded.Private, " +
            "NoTransform = excluded.NoTransform, " +
            "Immutable = excluded.Immutable, " +
            "StaleIfErrorTicks = excluded.StaleIfErrorTicks, " +
            "ETag = excluded.ETag, " +
            "LastModifiedUtcTicks = excluded.LastModifiedUtcTicks, " +
            "SerializedResponse = excluded.SerializedResponse, " +
            "StaleAtUtcTicks = excluded.StaleAtUtcTicks, " +
            "DeleteWhenExpired = excluded.DeleteWhenExpired";
        command.Parameters.AddWithValue("$primaryKey", primaryKey);
        command.Parameters.AddWithValue("$secondaryKey", secondaryKey);
        command.Parameters.AddWithValue("$secondaryKeyMatchNone", entry.SecondaryKeyMatchNone ? 1 : 0);
        command.Parameters.AddWithValue("$secondaryKeyHeadersJson", (object?)secondaryKeyHeadersJson ?? DBNull.Value);
        command.Parameters.AddWithValue("$noVarySearch", (object?)entry.NoVarySearch ?? DBNull.Value);
        command.Parameters.AddWithValue("$normalizedQuery", (object?)entry.NormalizedQuery ?? DBNull.Value);
        command.Parameters.AddWithValue("$requestTimeUtcTicks", entry.RequestTime.UtcDateTime.Ticks);
        command.Parameters.AddWithValue("$responseTimeUtcTicks", entry.ResponseTime.UtcDateTime.Ticks);
        command.Parameters.AddWithValue("$responseDateUtcTicks", entry.ResponseDate.UtcDateTime.Ticks);
        command.Parameters.AddWithValue("$ageValueTicks", entry.AgeValue.Ticks);
        command.Parameters.AddWithValue("$maxAgeTicks", entry.MaxAge?.Ticks ?? (object)DBNull.Value);
        command.Parameters.AddWithValue("$sharedMaxAgeTicks", entry.SharedMaxAge?.Ticks ?? (object)DBNull.Value);
        command.Parameters.AddWithValue("$expiresUtcTicks", entry.Expires?.UtcDateTime.Ticks ?? (object)DBNull.Value);
        command.Parameters.AddWithValue("$mustRevalidate", entry.MustRevalidate ? 1 : 0);
        command.Parameters.AddWithValue("$proxyRevalidate", entry.ProxyRevalidate ? 1 : 0);
        command.Parameters.AddWithValue("$responseNoCache", entry.ResponseNoCache ? 1 : 0);
        command.Parameters.AddWithValue("$public", entry.Public ? 1 : 0);
        command.Parameters.AddWithValue("$private", entry.Private ? 1 : 0);
        command.Parameters.AddWithValue("$noTransform", entry.NoTransform ? 1 : 0);
        command.Parameters.AddWithValue("$immutable", entry.Immutable ? 1 : 0);
        command.Parameters.AddWithValue("$staleIfErrorTicks", entry.StaleIfError?.Ticks ?? (object)DBNull.Value);
        command.Parameters.AddWithValue("$etag", (object?)entry.ETag ?? DBNull.Value);
        command.Parameters.AddWithValue("$lastModifiedUtcTicks", entry.LastModified?.UtcDateTime.Ticks ?? (object)DBNull.Value);
        command.Parameters.AddWithValue("$serializedResponse", GetArray(entry.SerializedResponse));
        command.Parameters.AddWithValue("$staleAtUtcTicks", staleAtUtcTicks);
        command.Parameters.AddWithValue("$deleteWhenExpired", deleteWhenExpired);
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);

        if (transaction is not null)
        {
            await EvictAsync(connection, transaction, cancellationToken).ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            ForgetPendingAccesses(accesses);
        }
    }

    private static byte[] GetArray(ReadOnlyMemory<byte> memory)
    {
        if (unsafe(MemoryMarshal.TryGetArray(memory, out var segment)) && segment.Array is { } array && segment.Offset is 0 && segment.Count == array.Length)
            return array;

        return memory.ToArray();
    }

    /// <summary>Removes the least recently used entries until the store is within its limits.</summary>
    private async ValueTask EvictAsync(SqliteConnection connection, SqliteTransaction transaction, CancellationToken cancellationToken)
    {
        long entryCount;
        long totalSize;
        await using (var statisticsCommand = connection.CreateCommand())
        {
            statisticsCommand.Transaction = transaction;
            statisticsCommand.CommandText = "SELECT EntryCount, TotalSize FROM HttpCacheStatistics WHERE Id = 0";
            await using var reader = await statisticsCommand.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                return;

            entryCount = reader.GetInt64(0);
            totalSize = reader.GetInt64(1);
        }

        var excessCount = _maximumEntryCount is { } maximumEntryCount ? entryCount - maximumEntryCount : 0;
        var excessSize = _maximumTotalSize is { } maximumTotalSize ? totalSize - maximumTotalSize : 0;
        if (excessCount <= 0 && excessSize <= 0)
            return;

        // The entry that was just written is the most recently used, so it is evicted last: only when it alone exceeds the limits.
        var rowsToDelete = new List<long>();
        await using (var selectCommand = connection.CreateCommand())
        {
            selectCommand.Transaction = transaction;
            selectCommand.CommandText =
                "SELECT entry.rowid, length(entry.SerializedResponse) " +
                "FROM HttpCacheRecency AS recency " +
                "CROSS JOIN HttpCacheEntries AS entry ON entry.PrimaryKey = recency.PrimaryKey AND entry.SecondaryKey = recency.SecondaryKey " +
                "ORDER BY recency.LastAccess";
            await using var reader = await selectCommand.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            while ((excessCount > 0 || excessSize > 0) && await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                rowsToDelete.Add(reader.GetInt64(0));
                excessCount--;
                excessSize -= reader.GetInt64(1);
            }
        }

        await using var deleteCommand = connection.CreateCommand();
        deleteCommand.Transaction = transaction;
        deleteCommand.CommandText = "DELETE FROM HttpCacheEntries WHERE rowid = $rowId";
        var rowIdParameter = deleteCommand.Parameters.Add("$rowId", SqliteType.Integer);
        foreach (var rowId in rowsToDelete)
        {
            rowIdParameter.Value = rowId;
            await deleteCommand.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    /// <inheritdoc />
    public async ValueTask RemoveEntriesAsync(string primaryKey, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(primaryKey);

        cancellationToken.ThrowIfCancellationRequested();

        await EnsureInitializedAsync(cancellationToken).ConfigureAwait(false);

        await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = "DELETE FROM HttpCacheEntries WHERE PrimaryKey = $primaryKey";
        command.Parameters.AddWithValue("$primaryKey", primaryKey);
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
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
        var nowUtcTicks = now.UtcDateTime.Ticks;

        await EnsureInitializedAsync(cancellationToken).ConfigureAwait(false);

        await using var connection = await OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText =
            "DELETE FROM HttpCacheEntries " +
            "WHERE DeleteWhenExpired = 1 " +
            "AND StaleAtUtcTicks <= $nowUtcTicks";
        command.Parameters.AddWithValue("$nowUtcTicks", nowUtcTicks);
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    private async ValueTask EnsureInitializedAsync(CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        if (_initialized)
            return;

        Task initializationTask;
        lock (_initializationLock)
        {
            if (_initialized)
                return;

            initializationTask = _initializationTask ??= EnsureInitializedCoreAsync();
        }

        try
        {
            await initializationTask.WaitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            if (!initializationTask.IsFaulted && !initializationTask.IsCanceled)
            {
                throw;
            }

            lock (_initializationLock)
            {
                if (!_initialized && ReferenceEquals(_initializationTask, initializationTask))
                {
                    _initializationTask = null;
                }
            }

            throw;
        }
    }

    private async Task EnsureInitializedCoreAsync()
    {
        if (_initialized)
            return;

        // One connection is kept open for the lifetime of the store. A SQLite in-memory database exists only
        // while a connection to it is open, so without this the caller has to hold one itself just to keep
        // the cache from vanishing between operations. It also gives Dispose something to release: the
        // per-operation connections below are returned to the pool as soon as they are used.
        var anchorConnection = await OpenConnectionAsync(CancellationToken.None).ConfigureAwait(false);
        try
        {
            _anchorConnection = anchorConnection;
        }
        catch
        {
            await anchorConnection.DisposeAsync().ConfigureAwait(false);
            throw;
        }

        await using var connection = await OpenConnectionAsync(CancellationToken.None).ConfigureAwait(false);

        // Creating the schema takes the write lock, even when there is nothing to create. An application that starts while another
        // process writes to the database can still read it.
        if (!await HasSchemaAsync(connection).ConfigureAwait(false))
        {
            await CreateSchemaAsync(connection).ConfigureAwait(false);
        }

        _initialized = true;
    }

    private static readonly string[] SchemaObjects =
    [
        "HttpCacheEntries",
        "IX_HttpCacheEntries_Cleanup",
        "HttpCacheStatistics",
        "TR_HttpCacheEntries_Insert",
        "TR_HttpCacheEntries_Delete",
        "TR_HttpCacheEntries_Update",
        "HttpCacheRecency",
        "IX_HttpCacheRecency_LastAccess",
        "TR_HttpCacheRecency_Insert",
        "TR_HttpCacheRecency_Update",
        "TR_HttpCacheRecency_Delete",
    ];

    /// <summary>Indicates whether the database has everything that <see cref="CreateSchemaAsync"/> creates. The objects are created in one transaction, after the columns.</summary>
    private static async ValueTask<bool> HasSchemaAsync(SqliteConnection connection)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT name FROM sqlite_master WHERE type IN ('table', 'index', 'trigger')";
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        await using var reader = await command.ExecuteReaderAsync(CancellationToken.None).ConfigureAwait(false);
        while (await reader.ReadAsync(CancellationToken.None).ConfigureAwait(false))
        {
            names.Add(reader.GetString(0));
        }

        return SchemaObjects.All(names.Contains);
    }

    private static async ValueTask CreateSchemaAsync(SqliteConnection connection)
    {
        // In one transaction, so that no row written by another connection in between is missed by the triggers
        await using var transaction = (SqliteTransaction)await connection.BeginTransactionAsync(CancellationToken.None).ConfigureAwait(false);
        await ExecuteAsync(
            "CREATE TABLE IF NOT EXISTS HttpCacheEntries (" +
            "PrimaryKey TEXT NOT NULL, " +
            "SecondaryKey TEXT NOT NULL, " +
            "SecondaryKeyMatchNone INTEGER NOT NULL, " +
            "SecondaryKeyHeadersJson TEXT NULL, " +
            "NoVarySearch TEXT NULL, " +
            "NormalizedQuery TEXT NULL, " +
            "RequestTimeUtcTicks INTEGER NOT NULL, " +
            "ResponseTimeUtcTicks INTEGER NOT NULL, " +
            "ResponseDateUtcTicks INTEGER NOT NULL, " +
            "AgeValueTicks INTEGER NOT NULL, " +
            "MaxAgeTicks INTEGER NULL, " +
            "SharedMaxAgeTicks INTEGER NULL, " +
            "ExpiresUtcTicks INTEGER NULL, " +
            "MustRevalidate INTEGER NOT NULL, " +
            "ProxyRevalidate INTEGER NOT NULL, " +
            "ResponseNoCache INTEGER NOT NULL, " +
            "Public INTEGER NOT NULL, " +
            "Private INTEGER NOT NULL, " +
            "NoTransform INTEGER NOT NULL, " +
            "Immutable INTEGER NOT NULL, " +
            "StaleIfErrorTicks INTEGER NULL, " +
            "ETag TEXT NULL, " +
            "LastModifiedUtcTicks INTEGER NULL, " +
            "StaleAtUtcTicks INTEGER NULL, " +
            "DeleteWhenExpired INTEGER NULL, " +
            "SerializedResponse BLOB NOT NULL, " +
            "PRIMARY KEY(PrimaryKey, SecondaryKey))").ConfigureAwait(false);

        // The columns that the table of an earlier version may not have
        var existingColumns = await GetColumnsAsync().ConfigureAwait(false);
        if (!existingColumns.Contains("NoVarySearch"))
        {
            await ExecuteAsync("ALTER TABLE HttpCacheEntries ADD COLUMN NoVarySearch TEXT NULL").ConfigureAwait(false);
        }

        if (!existingColumns.Contains("NormalizedQuery"))
        {
            await ExecuteAsync("ALTER TABLE HttpCacheEntries ADD COLUMN NormalizedQuery TEXT NULL").ConfigureAwait(false);
        }

        await ExecuteAsync(
            "CREATE INDEX IF NOT EXISTS IX_HttpCacheEntries_Cleanup " +
            "ON HttpCacheEntries(DeleteWhenExpired, StaleAtUtcTicks)").ConfigureAwait(false);

        // The number of entries and their total size, kept up to date by triggers so that a bounded store does not scan the
        // table on every write. The triggers are part of the database, so they also count the rows written by an unbounded
        // store or by a version of the store that does not know them.
        await ExecuteAsync(
            "CREATE TABLE IF NOT EXISTS HttpCacheStatistics (" +
            "Id INTEGER NOT NULL PRIMARY KEY CHECK (Id = 0), " +
            "EntryCount INTEGER NOT NULL, " +
            "TotalSize INTEGER NOT NULL); " +

            // The WHERE clause skips the scan of the table once the row exists
            "INSERT OR IGNORE INTO HttpCacheStatistics (Id, EntryCount, TotalSize) " +
            "SELECT 0, COUNT(*), COALESCE(SUM(length(SerializedResponse)), 0) FROM HttpCacheEntries " +
            "WHERE NOT EXISTS (SELECT 1 FROM HttpCacheStatistics); " +

            "CREATE TRIGGER IF NOT EXISTS TR_HttpCacheEntries_Insert AFTER INSERT ON HttpCacheEntries BEGIN " +
            "UPDATE HttpCacheStatistics SET EntryCount = EntryCount + 1, " +
            "TotalSize = TotalSize + length(NEW.SerializedResponse) WHERE Id = 0; END; " +

            "CREATE TRIGGER IF NOT EXISTS TR_HttpCacheEntries_Delete AFTER DELETE ON HttpCacheEntries BEGIN " +
            "UPDATE HttpCacheStatistics SET EntryCount = EntryCount - 1, " +
            "TotalSize = TotalSize - length(OLD.SerializedResponse) WHERE Id = 0; END; " +

            "CREATE TRIGGER IF NOT EXISTS TR_HttpCacheEntries_Update AFTER UPDATE OF SerializedResponse ON HttpCacheEntries BEGIN " +
            "UPDATE HttpCacheStatistics SET " +
            "TotalSize = TotalSize - length(OLD.SerializedResponse) + length(NEW.SerializedResponse) WHERE Id = 0; END").ConfigureAwait(false);

        // The recency of the entries is in its own table: SQLite writes a whole row when one of its columns changes, so updating
        // it would write the response again. Every write goes through the triggers, whether the store is bounded or not, so each
        // entry has a recency. An earlier version had it in the LastAccess column of the entries.
        // The triggers delete the row before they insert it: INSERT OR REPLACE would fail when the entry is written by an
        // INSERT ... ON CONFLICT DO UPDATE statement, whose conflict resolution applies to the statements of the triggers.
        var lastAccessSql = existingColumns.Contains("LastAccess") ? "COALESCE(LastAccess, 0)" : "0";
        await ExecuteAsync(
            "CREATE TABLE IF NOT EXISTS HttpCacheRecency (" +
            "PrimaryKey TEXT NOT NULL, " +
            "SecondaryKey TEXT NOT NULL, " +
            "LastAccess INTEGER NOT NULL, " +
            "PRIMARY KEY(PrimaryKey, SecondaryKey)) WITHOUT ROWID; " +

            "CREATE INDEX IF NOT EXISTS IX_HttpCacheRecency_LastAccess ON HttpCacheRecency(LastAccess); " +

            "INSERT OR IGNORE INTO HttpCacheRecency (PrimaryKey, SecondaryKey, LastAccess) " +
            "SELECT PrimaryKey, SecondaryKey, " + lastAccessSql + " FROM HttpCacheEntries; " +

            "CREATE TRIGGER IF NOT EXISTS TR_HttpCacheRecency_Insert AFTER INSERT ON HttpCacheEntries BEGIN " +
            "DELETE FROM HttpCacheRecency WHERE PrimaryKey = NEW.PrimaryKey AND SecondaryKey = NEW.SecondaryKey; " +
            "INSERT INTO HttpCacheRecency (PrimaryKey, SecondaryKey, LastAccess) " +
            "VALUES (NEW.PrimaryKey, NEW.SecondaryKey, " + NextLastAccessSql + "); END; " +

            "CREATE TRIGGER IF NOT EXISTS TR_HttpCacheRecency_Update AFTER UPDATE OF SerializedResponse ON HttpCacheEntries BEGIN " +
            "DELETE FROM HttpCacheRecency WHERE PrimaryKey = NEW.PrimaryKey AND SecondaryKey = NEW.SecondaryKey; " +
            "INSERT INTO HttpCacheRecency (PrimaryKey, SecondaryKey, LastAccess) " +
            "VALUES (NEW.PrimaryKey, NEW.SecondaryKey, " + NextLastAccessSql + "); END; " +

            "CREATE TRIGGER IF NOT EXISTS TR_HttpCacheRecency_Delete AFTER DELETE ON HttpCacheEntries BEGIN " +
            "DELETE FROM HttpCacheRecency WHERE PrimaryKey = OLD.PrimaryKey AND SecondaryKey = OLD.SecondaryKey; END").ConfigureAwait(false);

        await transaction.CommitAsync(CancellationToken.None).ConfigureAwait(false);

        [SuppressMessage("Security", "CA2100:Review SQL queries for security vulnerabilities", Justification = "The statements are made of constants")]
        async ValueTask ExecuteAsync(string commandText)
        {
            await using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = commandText;
            await command.ExecuteNonQueryAsync(CancellationToken.None).ConfigureAwait(false);
        }

        async ValueTask<HashSet<string>> GetColumnsAsync()
        {
            await using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = "PRAGMA table_info(HttpCacheEntries)";

            var columns = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            await using var reader = await command.ExecuteReaderAsync(CancellationToken.None).ConfigureAwait(false);
            while (await reader.ReadAsync(CancellationToken.None).ConfigureAwait(false))
            {
                columns.Add(reader.GetString(1));
            }

            return columns;
        }
    }

    private async ValueTask<SqliteConnection> OpenConnectionAsync(CancellationToken cancellationToken)
    {
        var connection = new SqliteConnection(_connectionString);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        return connection;
    }

    private static string? SerializeSecondaryKeyHeaders(Dictionary<string, string>? headers)
    {
        if (headers is null || headers.Count is 0)
            return null;

        return JsonSerializer.Serialize(headers, SqliteSerializationContext.Default.DictionaryStringString);
    }

    private static Dictionary<string, string>? DeserializeSecondaryKeyHeaders(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
            return null;

        var headers = JsonSerializer.Deserialize(json, SqliteSerializationContext.Default.DictionaryStringString);
        if (headers is null || headers.Count is 0)
            return null;

        return new Dictionary<string, string>(headers, StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>Reads the columns of <see cref="MetadataColumnsSql"/>, or of <see cref="EntryColumnsSql"/> when <paramref name="hasResponse"/> is set, from <paramref name="firstOrdinal"/>.</summary>
    private static HttpCachePersistenceEntry? TryReadEntry(SqliteDataReader reader, int firstOrdinal, bool hasResponse)
    {
        try
        {
            var ordinal = firstOrdinal;
            return new HttpCachePersistenceEntry
            {
                // In the order of the columns
                SecondaryKeyMatchNone = ReadBoolean(reader, ordinal++),
                SecondaryKeyHeaders = DeserializeSecondaryKeyHeaders(ReadNullableString(reader, ordinal++)),
                NoVarySearch = ReadNullableString(reader, ordinal++),
                NormalizedQuery = ReadNullableString(reader, ordinal++),
                RequestTime = FromUtcTicks(reader.GetInt64(ordinal++)),
                ResponseTime = FromUtcTicks(reader.GetInt64(ordinal++)),
                ResponseDate = FromUtcTicks(reader.GetInt64(ordinal++)),
                AgeValue = TimeSpan.FromTicks(reader.GetInt64(ordinal++)),
                MaxAge = ReadNullableTimeSpan(reader, ordinal++),
                SharedMaxAge = ReadNullableTimeSpan(reader, ordinal++),
                Expires = ReadNullableDateTimeOffset(reader, ordinal++),
                MustRevalidate = ReadBoolean(reader, ordinal++),
                ProxyRevalidate = ReadBoolean(reader, ordinal++),
                ResponseNoCache = ReadBoolean(reader, ordinal++),
                Public = ReadBoolean(reader, ordinal++),
                Private = ReadBoolean(reader, ordinal++),
                NoTransform = ReadBoolean(reader, ordinal++),
                Immutable = ReadBoolean(reader, ordinal++),
                StaleIfError = ReadNullableTimeSpan(reader, ordinal++),
                ETag = ReadNullableString(reader, ordinal++),
                LastModified = ReadNullableDateTimeOffset(reader, ordinal++),
                SerializedResponse = hasResponse ? reader.GetFieldValue<byte[]>(ordinal) : default(ReadOnlyMemory<byte>),
            };
        }
        catch (Exception ex) when (ex is InvalidOperationException or InvalidCastException or JsonException or ArgumentOutOfRangeException)
        {
            // The row is corrupted: it does not prevent the other ones from being used
            return null;
        }
    }

    private static string? ReadNullableString(SqliteDataReader reader, int ordinal)
    {
        if (reader.IsDBNull(ordinal))
            return null;

        return reader.GetString(ordinal);
    }

    private static bool ReadBoolean(SqliteDataReader reader, int ordinal)
    {
        return !reader.IsDBNull(ordinal) && reader.GetInt64(ordinal) is not 0;
    }

    private static TimeSpan? ReadNullableTimeSpan(SqliteDataReader reader, int ordinal)
    {
        if (reader.IsDBNull(ordinal))
            return null;

        return TimeSpan.FromTicks(reader.GetInt64(ordinal));
    }

    private static DateTimeOffset? ReadNullableDateTimeOffset(SqliteDataReader reader, int ordinal)
    {
        if (reader.IsDBNull(ordinal))
            return null;

        return FromUtcTicks(reader.GetInt64(ordinal));
    }

    private static DateTimeOffset FromUtcTicks(long ticks)
    {
        return new DateTimeOffset(ticks, TimeSpan.Zero);
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;

        SqliteConnection? anchorConnection;
        lock (_initializationLock)
        {
            anchorConnection = _anchorConnection;
            _anchorConnection = null;
        }

        anchorConnection?.Dispose();
    }
}
