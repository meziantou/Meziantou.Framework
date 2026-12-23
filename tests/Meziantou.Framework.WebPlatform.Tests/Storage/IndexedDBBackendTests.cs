using Meziantou.Framework.WebPlatform.Dom;

namespace Meziantou.Framework.WebPlatform.Tests.Storage;

/// <summary>The contract of <see cref="IndexedDBBackend"/>, checked for each implementation.</summary>
public abstract class IndexedDBBackendTests : IDisposable
{
    private const string Origin = "https://example.com";

    private IndexedDBBackend? _backend;

    protected IndexedDBBackend Backend => _backend ??= CreateBackend();

    /// <summary>Creates a backend on the storage of the test.</summary>
    protected abstract IndexedDBBackend CreateBackend();

    /// <summary>Releases the backend (e.g. closes its files).</summary>
    protected virtual void DisposeBackend(IndexedDBBackend backend)
    {
    }

    /// <summary>Returns a backend that reads the storage of <see cref="Backend"/> (a new instance for a persistent storage).</summary>
    protected virtual IndexedDBBackend Reopen()
    {
        DisposeBackend(Backend);
        _backend = CreateBackend();
        return _backend;
    }

    public void Dispose()
    {
        if (_backend is not null)
        {
            DisposeBackend(_backend);
        }

        Dispose(disposing: true);
        GC.SuppressFinalize(this);
    }

    protected virtual void Dispose(bool disposing)
    {
    }

    private static byte[] Key(object value) => (value switch
    {
        double number => IdbKey.FromNumber(number),
        int number => IdbKey.FromNumber(number),
        string text => IdbKey.FromString(text),
        DateTimeOffset date => IdbKey.FromDate(date.ToUnixTimeMilliseconds()),
        byte[] bytes => IdbKey.FromBinary(bytes),
        object[] items => IdbKey.FromArray([.. items.Select(item => IdbKey.Decode(Key(item)))]),
        _ => throw new ArgumentException("Unsupported key", nameof(value)),
    }).Encode();

    private static string Show(byte[] key) => IdbKey.Decode(key).ToString();

    private IndexedDBBackendTransaction CreateDatabase(string name = "db")
    {
        var transaction = Backend.BeginTransaction(Origin, name, IdbTransactionMode.VersionChange, []);
        transaction.SetVersion(1);
        transaction.CreateObjectStore(new IndexedDBObjectStoreSchema { Id = 1, Name = "store", KeyPath = IndexedDBKeyPath.FromString("id"), AutoIncrement = true });
        transaction.CreateIndex(1, new IndexedDBIndexSchema { Id = 2, Name = "index", KeyPath = IndexedDBKeyPath.FromList(["a", "b"]), Unique = false });
        return transaction;
    }

    [Fact]
    public void Records_AreOrderedAsTheKeys()
    {
        using (var transaction = CreateDatabase())
        {
            object[] keys = [new object[] { 1 }, "b", -1.5, new byte[] { 0, 1 }, double.NegativeInfinity, "a\0b", "a", new DateTimeOffset(2020, 1, 1, 0, 0, 0, TimeSpan.Zero), new byte[] { 0 }, 3, "", new object[] { "x", 1 }, new object[] { 1, 2 }];
            foreach (var key in keys)
            {
                transaction.PutRecord(1, Key(key), [1], []);
            }

            transaction.Commit();
        }

        using var read = Backend.BeginTransaction(Origin, "db", IdbTransactionMode.ReadOnly, [1]);
        var records = read.GetRecords(1, IndexedDBKeyRange.All, reverse: false, int.MaxValue);
        Assert.Equal(
            ["-Infinity", "-1.5", "3", "Date(1577836800000)", "\"\"", "\"a\"", "\"a\0b\"", "\"b\"", "Binary(00)", "Binary(0001)", "[1]", "[1, 2]", "[\"x\", 1]"],
            records.Select(record => Show(record.Key)));
        Assert.Equal(13, read.CountRecords(1, IndexedDBKeyRange.All));
        read.Commit();
    }

    [Fact]
    public void GetRecords_RangeReverseAndLimit()
    {
        using (var transaction = CreateDatabase())
        {
            for (var i = 1; i <= 10; i++)
            {
                transaction.PutRecord(1, Key(i), [(byte)i], []);
            }

            transaction.Commit();
        }

        using var read = Backend.BeginTransaction(Origin, "db", IdbTransactionMode.ReadOnly, [1]);
        var range = new IndexedDBKeyRange(Key(3), Key(8), LowerOpen: true, UpperOpen: false);
        Assert.Equal(["4", "5", "6", "7", "8"], read.GetRecords(1, range, reverse: false, int.MaxValue).Select(record => Show(record.Key)));
        Assert.Equal(["8", "7"], read.GetRecords(1, range, reverse: true, limit: 2).Select(record => Show(record.Key)));
        Assert.Equal(5, read.CountRecords(1, range));
        Assert.Equal([5], read.GetRecords(1, IndexedDBKeyRange.Only(Key(5)), reverse: false, limit: 1)[0].Value);
        read.Commit();
    }

    [Fact]
    public void IndexRecords_AreOrderedByKeyThenPrimaryKey()
    {
        using (var transaction = CreateDatabase())
        {
            transaction.PutRecord(1, Key(3), [3], [new IndexedDBIndexKey(2, Key("b"))]);
            transaction.PutRecord(1, Key(1), [1], [new IndexedDBIndexKey(2, Key("b"))]);
            transaction.PutRecord(1, Key(2), [2], [new IndexedDBIndexKey(2, Key("a"))]);
            transaction.PutRecord(1, Key(4), [4], [new IndexedDBIndexKey(2, Key("c"))]);
            transaction.Commit();
        }

        using var read = Backend.BeginTransaction(Origin, "db", IdbTransactionMode.ReadOnly, [1]);
        string Records(IReadOnlyList<IndexedDBIndexRecord> records) => string.Join(" ", records.Select(record => Show(record.Key) + ":" + Show(record.PrimaryKey)));
        Assert.Equal("\"a\":2 \"b\":1 \"b\":3 \"c\":4", Records(read.GetIndexRecords(2, IndexedDBKeyRange.All, reverse: false, start: null, int.MaxValue)));
        Assert.Equal("\"c\":4 \"b\":3 \"b\":1 \"a\":2", Records(read.GetIndexRecords(2, IndexedDBKeyRange.All, reverse: true, start: null, int.MaxValue)));
        Assert.Equal("\"b\":3 \"c\":4", Records(read.GetIndexRecords(2, IndexedDBKeyRange.All, reverse: false, new IndexedDBIndexPosition(Key("b"), Key(1), Inclusive: false), int.MaxValue)));
        Assert.Equal("\"b\":1 \"b\":3", Records(read.GetIndexRecords(2, new IndexedDBKeyRange(null, Key("b")), reverse: false, new IndexedDBIndexPosition(Key("b"), Key(1), Inclusive: true), int.MaxValue)));
        Assert.Equal("\"b\":1 \"a\":2", Records(read.GetIndexRecords(2, IndexedDBKeyRange.All, reverse: true, new IndexedDBIndexPosition(Key("b"), Key(3), Inclusive: false), int.MaxValue)));
        Assert.Equal(2, read.CountIndexRecords(2, IndexedDBKeyRange.Only(Key("b"))));
        read.Commit();
    }

    [Fact]
    public void PutAndDelete_ReplaceAndRemoveTheIndexRecords()
    {
        using var transaction = CreateDatabase();
        transaction.PutRecord(1, Key(1), [1], [new IndexedDBIndexKey(2, Key("a"))]);
        transaction.PutRecord(1, Key(1), [2], [new IndexedDBIndexKey(2, Key("b"))]);
        transaction.PutRecord(1, Key(2), [3], [new IndexedDBIndexKey(2, Key("c"))]);
        Assert.Equal(["\"b\"", "\"c\""], transaction.GetIndexRecords(2, IndexedDBKeyRange.All, reverse: false, start: null, int.MaxValue).Select(record => Show(record.Key)));

        transaction.DeleteRecords(1, IndexedDBKeyRange.Only(Key(1)));
        Assert.Equal(["\"c\""], transaction.GetIndexRecords(2, IndexedDBKeyRange.All, reverse: false, start: null, int.MaxValue).Select(record => Show(record.Key)));
        Assert.Equal(["2"], transaction.GetRecords(1, IndexedDBKeyRange.All, reverse: false, int.MaxValue).Select(record => Show(record.Key)));

        transaction.ClearObjectStore(1);
        Assert.Equal(0, transaction.CountRecords(1, IndexedDBKeyRange.All));
        Assert.Equal(0, transaction.CountIndexRecords(2, IndexedDBKeyRange.All));
        transaction.Commit();
    }

    [Fact]
    public void Abort_RevertsTheChanges()
    {
        using (var transaction = CreateDatabase())
        {
            transaction.PutRecord(1, Key(1), [1], [new IndexedDBIndexKey(2, Key("a"))]);
            transaction.SetKeyGeneratorCurrentNumber(1, 2);
            transaction.Commit();
        }

        using (var transaction = Backend.BeginTransaction(Origin, "db", IdbTransactionMode.VersionChange, [1]))
        {
            transaction.SetVersion(2);
            transaction.RenameObjectStore(1, "renamed");
            transaction.CreateObjectStore(new IndexedDBObjectStoreSchema { Id = 3, Name = "other" });
            transaction.DeleteIndex(2);
            transaction.PutRecord(1, Key(2), [2], []);
            transaction.DeleteRecords(1, IndexedDBKeyRange.Only(Key(1)));
            transaction.SetKeyGeneratorCurrentNumber(1, 10);
            transaction.Abort();
        }

        var schema = Backend.GetDatabase(Origin, "db")!;
        Assert.Equal(1, schema.Version);
        var store = Assert.Single(schema.ObjectStores);
        Assert.Equal("store", store.Name);
        Assert.Equal(IndexedDBKeyPath.FromString("id"), store.KeyPath);
        Assert.True(store.AutoIncrement);
        var index = Assert.Single(store.Indexes);
        Assert.Equal(IndexedDBKeyPath.FromList(["a", "b"]), index.KeyPath);

        using var read = Backend.BeginTransaction(Origin, "db", IdbTransactionMode.ReadOnly, [1]);
        Assert.Equal(["1"], read.GetRecords(1, IndexedDBKeyRange.All, reverse: false, int.MaxValue).Select(record => Show(record.Key)));
        Assert.Equal(1, read.CountIndexRecords(2, IndexedDBKeyRange.All));
        Assert.Equal(2, read.GetKeyGeneratorCurrentNumber(1));
        read.Commit();
    }

    // The ranges of any size, the replacements and the aborts give the content of a simple model
    [Fact]
    public void DeleteRecords_RandomRangesAndAborts()
    {
#pragma warning disable CA5394 // The inputs are reproducible (seeded), not secret
        using (var transaction = CreateDatabase())
        {
            transaction.Commit();
        }

        var random = new Random(42);
        var committed = new SortedDictionary<int, int[]>();
        for (var i = 0; i < 60; i++)
        {
            using var transaction = Backend.BeginTransaction(Origin, "db", IdbTransactionMode.ReadWrite, [1]);
            var usage = Backend.GetUsage(Origin);
            var model = new SortedDictionary<int, int[]>(committed);
            for (var operation = random.Next(1, 8); operation > 0; operation--)
            {
                switch (random.Next(4))
                {
                    case 0:
                        transaction.ClearObjectStore(1);
                        model.Clear();
                        break;

                    case 1:
                        var (lower, upper, lowerOpen, upperOpen) = (random.Next(-5, 100), random.Next(-5, 100), random.Next(2) == 0, random.Next(2) == 0);
                        if (lower > upper)
                        {
                            (lower, upper) = (upper, lower);
                        }

                        var range = new IndexedDBKeyRange(random.Next(5) == 0 ? null : Key(lower), random.Next(5) == 0 ? null : Key(upper), lowerOpen, upperOpen);
                        int[] deleted = [.. model.Keys.Where(key => range.Contains(Key(key)))];
                        Assert.Equal(deleted.Length, transaction.CountRecords(1, range));
                        Assert.Equal(model.Values.Sum(indexKeys => indexKeys.Count(key => range.Contains(Key(key)))), transaction.CountIndexRecords(2, range));
                        transaction.DeleteRecords(1, range);
                        foreach (var key in deleted)
                        {
                            model.Remove(key);
                        }

                        break;

                    default:
                        for (var count = random.Next(1, 60); count > 0; count--)
                        {
                            var key = random.Next(100);
                            int[] indexKeys = [.. Enumerable.Range(0, random.Next(4)).Select(_ => random.Next(100)).Distinct()];
                            transaction.PutRecord(1, Key(key), [(byte)key], [.. indexKeys.Select(indexKey => new IndexedDBIndexKey(2, Key(indexKey)))]);
                            model[key] = indexKeys;
                        }

                        break;
                }

                AssertContent(transaction, model);
            }

            if (random.Next(2) == 0)
            {
                transaction.Commit();
                committed = model;
            }
            else
            {
                transaction.Abort();
                Assert.Equal(usage, Backend.GetUsage(Origin));
            }

            using var read = Backend.BeginTransaction(Origin, "db", IdbTransactionMode.ReadOnly, [1]);
            AssertContent(read, committed);
            read.Commit();
        }

        static void AssertContent(IndexedDBBackendTransaction transaction, SortedDictionary<int, int[]> expected)
        {
            Assert.Equal(expected.Keys.Select(key => Show(Key(key))), transaction.GetRecords(1, IndexedDBKeyRange.All, reverse: false, int.MaxValue).Select(record => Show(record.Key)));
            Assert.Equal(
                expected.SelectMany(record => record.Value.Select(indexKey => (IndexKey: indexKey, record.Key))).Order().Select(record => Show(Key(record.IndexKey)) + ":" + Show(Key(record.Key))),
                transaction.GetIndexRecords(2, IndexedDBKeyRange.All, reverse: false, start: null, int.MaxValue).Select(record => Show(record.Key) + ":" + Show(record.PrimaryKey)));
        }
#pragma warning restore CA5394
    }

    [Fact]
    public void Abort_OfTheTransactionThatCreatedTheDatabase_DeletesIt()
    {
        using (var transaction = CreateDatabase("new"))
        {
            Assert.NotNull(Backend.GetDatabase(Origin, "new"));
            transaction.Abort();
        }

        Assert.Null(Backend.GetDatabase(Origin, "new"));
        Assert.Empty(Backend.GetDatabases(Origin));
    }

    [Fact]
    public void Databases_AreListedByOriginAndDeleted()
    {
        using (var transaction = CreateDatabase("a\uD800"))
        {
            transaction.Commit();
        }

        using (var transaction = Backend.BeginTransaction("https://other.example", "b", IdbTransactionMode.VersionChange, []))
        {
            transaction.SetVersion(5);
            transaction.Commit();
        }

        Assert.Equal([new IndexedDBDatabaseInfo("a\uD800", 1)], Backend.GetDatabases(Origin));
        Assert.Equal([new IndexedDBDatabaseInfo("b", 5)], Backend.GetDatabases("https://other.example"));
        Backend.DeleteDatabase(Origin, "a\uD800");
        Assert.Empty(Backend.GetDatabases(Origin));
        Assert.Null(Backend.GetDatabase(Origin, "a\uD800"));
    }

    [Fact]
    public void CommittedData_IsKeptByTheStorage()
    {
        using (var transaction = CreateDatabase())
        {
            transaction.PutRecord(1, Key("key"), [42], [new IndexedDBIndexKey(2, Key(new object[] { 1, 2 }))]);
            transaction.SetKeyGeneratorCurrentNumber(1, 7);
            transaction.Commit();
        }

        var backend = Reopen();
        var schema = backend.GetDatabase(Origin, "db")!;
        Assert.Equal("index", Assert.Single(Assert.Single(schema.ObjectStores).Indexes).Name);
        using var read = backend.BeginTransaction(Origin, "db", IdbTransactionMode.ReadOnly, [1]);
        Assert.Equal([42], Assert.Single(read.GetRecords(1, IndexedDBKeyRange.All, reverse: false, int.MaxValue)).Value);
        Assert.Equal("[1, 2]", Show(Assert.Single(read.GetIndexRecords(2, IndexedDBKeyRange.All, reverse: false, start: null, int.MaxValue)).Key));
        Assert.Equal(7, read.GetKeyGeneratorCurrentNumber(1));
        read.Commit();
    }
}

public sealed class InMemoryIndexedDBBackendTests : IndexedDBBackendTests
{
    private readonly InMemoryIndexedDBBackend _backend = new();

    protected override IndexedDBBackend CreateBackend() => _backend;

    // The databases are kept by the instance
    protected override IndexedDBBackend Reopen() => Backend;

    // A removal that moves the next records takes a quadratic time: minutes for this number of records
    [Theory(DisableParallelization = true)]
    [InlineData(0)]
    [InlineData(1)]
    public void DeleteRecords_ManyRecords_InLinearTime(int firstKey)
    {
        const string Origin = "https://example.com";
        const int Count = 400_000;
        using (var transaction = _backend.BeginTransaction(Origin, "db", IdbTransactionMode.VersionChange, []))
        {
            transaction.CreateObjectStore(new IndexedDBObjectStoreSchema { Id = 1, Name = "store" });
            transaction.CreateIndex(1, new IndexedDBIndexSchema { Id = 2, Name = "index", KeyPath = IndexedDBKeyPath.FromString("a"), Unique = false });
            for (var i = 0; i < Count; i++)
            {
                var key = IdbKey.FromNumber(i).Encode();
                transaction.PutRecord(1, key, [], [new IndexedDBIndexKey(2, key)]);
            }

            transaction.Commit();
        }

        var usage = _backend.GetUsage(Origin);
        CpuTimeBudget.Run("Deleting many records and aborting", TimeSpan.FromSeconds(15), () =>
        {
            using var transaction = _backend.BeginTransaction(Origin, "db", IdbTransactionMode.ReadWrite, [1]);
            transaction.DeleteRecords(1, new IndexedDBKeyRange(IdbKey.FromNumber(firstKey).Encode(), Upper: null, LowerOpen: false, UpperOpen: false));
            Assert.Equal(firstKey, transaction.CountRecords(1, IndexedDBKeyRange.All));
            Assert.Equal(firstKey, transaction.CountIndexRecords(2, IndexedDBKeyRange.All));
            transaction.Abort();
            return true;
        });

        Assert.Equal(usage, _backend.GetUsage(Origin));
        using var read = _backend.BeginTransaction(Origin, "db", IdbTransactionMode.ReadOnly, [1]);
        Assert.Equal(Count, read.CountRecords(1, IndexedDBKeyRange.All));
        Assert.Equal(Count, read.CountIndexRecords(2, IndexedDBKeyRange.All));
        read.Commit();
    }

    [Fact(DisableParallelization = true)]
    public void DeletedRecords_AreNotKeptInMemory()
    {
        const string Origin = "https://example.com";
        using (var transaction = _backend.BeginTransaction(Origin, "db", IdbTransactionMode.VersionChange, []))
        {
            transaction.CreateObjectStore(new IndexedDBObjectStoreSchema { Id = 1, Name = "store" });
            transaction.CreateIndex(1, new IndexedDBIndexSchema { Id = 2, Name = "index", KeyPath = IndexedDBKeyPath.FromString("a"), Unique = false });
            transaction.Commit();
        }

        AddAndDelete(0, 1_000);
        var usage = _backend.GetUsage(Origin);
        var memory = GC.GetTotalMemory(forceFullCollection: true);
        AddAndDelete(1_000, 200_000);
        Assert.Equal(usage, _backend.GetUsage(Origin));
        Assert.InRange(GC.GetTotalMemory(forceFullCollection: true) - memory, long.MinValue, 10_000_000);

        void AddAndDelete(int start, int count)
        {
            for (var i = start; i < start + count; i++)
            {
                var key = IdbKey.FromNumber(i).Encode();
                using var transaction = _backend.BeginTransaction(Origin, "db", IdbTransactionMode.ReadWrite, [1]);
                transaction.PutRecord(1, key, [], [new IndexedDBIndexKey(2, key)]);
                transaction.DeleteRecords(1, IndexedDBKeyRange.Only(key));
                transaction.Commit();
            }
        }
    }
}

public sealed class SqliteIndexedDBBackendTests : IndexedDBBackendTests
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "idb-" + Guid.NewGuid().ToString("N"));

    protected override IndexedDBBackend CreateBackend() => new SqliteIndexedDBBackend(_directory);

    protected override void DisposeBackend(IndexedDBBackend backend) => ((SqliteIndexedDBBackend)backend).Dispose();

    protected override void Dispose(bool disposing)
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        if (Directory.Exists(_directory))
        {
            Directory.Delete(_directory, recursive: true);
        }

        base.Dispose(disposing);
    }
}
