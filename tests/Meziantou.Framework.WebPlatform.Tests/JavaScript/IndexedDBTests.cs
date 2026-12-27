using System.Globalization;
using Meziantou.Framework.WebPlatform.Dom;
using Meziantou.Framework.WebPlatform.Scripting;
using Meziantou.Framework.WebPlatform.Tests.Scripting;
using Meziantou.Framework.WebPlatform.Tests.Storage;

namespace Meziantou.Framework.WebPlatform.Tests.JavaScript;

/// <summary>IndexedDB (https://w3c.github.io/IndexedDB/).</summary>
public sealed class IndexedDBTests : IDisposable
{
    private const string WriteDraftScript = """
        <script>
          (async () => {
            const drafts = await navigator.storageBuckets.open('drafts');
            const db = await new Promise(resolve => {
              const request = drafts.indexedDB.open('db');
              request.onupgradeneeded = () => request.result.createObjectStore('store');
              request.onsuccess = () => resolve(request.result);
            });
            const transaction = db.transaction('store', 'readwrite');
            transaction.objectStore('store').put('saved', 'key');
            transaction.oncomplete = () => { db.close(); document.title = 'written'; };
          })();
        </script>
        """;

    private const string ReadDraftScript = """
        <script>
          async function readDraft(bucket) {
            if ((await bucket.indexedDB.databases()).length === 0)
              return 'empty';

            return await new Promise(resolve => {
              const request = bucket.indexedDB.open('db');
              request.onsuccess = () => {
                const db = request.result;
                db.transaction('store').objectStore('store').get('key').onsuccess = e => { db.close(); resolve(e.target.result); };
              };
            });
          }
        </script>
        """;

    private readonly BrowsingContextScope _contexts = new();
    private readonly List<ScriptError> _errors = [];
    private readonly RecordingLoader _loader = new();
    private readonly ScriptEngine _engine = TestScriptEngines.Create();

    public void Dispose()
    {
        _contexts.Dispose();
        TestScriptEngines.Dispose(_engine);
    }

    private Document Load(string html, IndexedDBBackend? backend = null, string url = "https://example.com/", WebPlatformFeatures? features = null, CacheStorageBackend? cacheStorage = null)
    {
        var context = _contexts.Create(new BrowsingContextOptions
        {
            ScriptEngine = _engine,
            DocumentLoader = _loader,
            IndexedDB = backend,
            CacheStorage = cacheStorage,
            Features = features,
            UnhandledScriptError = (_, error) => _errors.Add(error),
        });

        var document = context.Navigate(url, _ => html);
        _contexts.EventLoop.RunUntilIdle();
        return document;
    }

    [Fact]
    public void OpenUpgradePutGet()
    {
        var document = Load("""
            <script>
              const log = [];
              const request = indexedDB.open('db', 2);
              request.onupgradeneeded = e => {
                log.push('upgrade:' + e.oldVersion + '->' + e.newVersion);
                const db = request.result;
                const store = db.createObjectStore('store', { keyPath: 'id' });
                store.createIndex('by_name', 'name', { unique: true });
                store.put({ id: 1, name: 'a' });
                store.put({ id: 2, name: 'b' });
              };
              request.onsuccess = () => {
                const db = request.result;
                log.push('success:' + db.version + ':' + [...db.objectStoreNames].join('|'));
                const tx = db.transaction('store');
                const store = tx.objectStore('store');
                store.get(2).onsuccess = e => log.push('get:' + e.target.result.name);
                store.index('by_name').getKey('a').onsuccess = e => log.push('index:' + e.target.result);
                store.count().onsuccess = e => log.push('count:' + e.target.result);
                tx.oncomplete = () => { log.push('complete'); document.title = log.join(','); };
              };
              request.onerror = () => { document.title = 'error:' + request.error.name; };
            </script>
            """);

        Assert.Empty(_errors);
        Assert.Equal("upgrade:0->2,success:2:store,get:b,index:1,count:2,complete", document.Title);
    }

    // The transactions start in the order given by the definition: each one waits for the previous ones that it conflicts with
    [Fact]
    public void TransactionScheduler_StartsTheTransactionsOfTheSpecification()
    {
#pragma warning disable CA5394 // The inputs are reproducible (seeded), not secret
        ObjectStoreInfo[] stores = [.. Enumerable.Range(0, 4).Select(id => new ObjectStoreInfo(id, "store" + id, keyPath: null, autoIncrement: false))];
        for (var seed = 0; seed < 200; seed++)
        {
            var random = new Random(seed);
            var scheduler = new IndexedDBTransactionScheduler();
            var live = new List<IdbTransaction>();
            var started = new HashSet<IdbTransaction>();
            for (var step = 0; step < 100; step++)
            {
                IReadOnlyList<IdbTransaction> actual;
                if (live.Count == 0 || random.Next(5) < 3)
                {
                    List<ObjectStoreInfo> scope = [.. stores.Where(_ => random.Next(3) == 0)];
                    var transaction = new IdbTransaction(connection: null!, random.Next(3) == 0 ? IdbTransactionMode.ReadWrite : IdbTransactionMode.ReadOnly, IdbTransactionDurability.Default, scope, upgradeRequest: null);
                    live.Add(transaction);
                    actual = scheduler.Add(transaction) ? [transaction] : [];
                }
                else
                {
                    // A transaction that is not started can finish too: it is aborted
                    var transaction = live[random.Next(random.Next(2) == 0 ? live.Count : 1)];
                    live.Remove(transaction);
                    actual = scheduler.Remove(transaction);
                }

                List<IdbTransaction> expected = [.. live.Where((transaction, index) => !started.Contains(transaction) && live.Take(index).All(previous => !IsBlockedBy(transaction, previous)))];
                Assert.Equal(expected, actual);
                Assert.All(actual, transaction => Assert.True(transaction.IsStarted));
                started.UnionWith(expected);
                Assert.Equal(live.Count, scheduler.Count);
            }
        }

        static bool IsBlockedBy(IdbTransaction transaction, IdbTransaction previous)
        {
            var overlaps = transaction.Scope.Exists(previous.Scope.Contains);
            return transaction.Mode == IdbTransactionMode.ReadOnly
                ? previous.Mode == IdbTransactionMode.ReadWrite && overlaps
                : previous.Mode == IdbTransactionMode.ReadWrite || overlaps;
        }
#pragma warning restore CA5394
    }

    [Fact(DisableParallelization = true)]
    public void TransactionScheduler_ManyTransactions_InLinearTime()
    {
        const int Count = 50_000;
        List<ObjectStoreInfo> scope = [new ObjectStoreInfo(1, "store", keyPath: null, autoIncrement: false)];
        var startCount = CpuTimeBudget.Run("Scheduling many transactions", TimeSpan.FromSeconds(10), () =>
        {
            var scheduler = new IndexedDBTransactionScheduler();
            var running = new Queue<IdbTransaction>();
            for (var i = 0; i < 2 * Count; i++)
            {
                var transaction = new IdbTransaction(connection: null!, i == Count ? IdbTransactionMode.ReadWrite : IdbTransactionMode.ReadOnly, IdbTransactionDurability.Default, scope, upgradeRequest: null);
                if (scheduler.Add(transaction))
                {
                    running.Enqueue(transaction);
                }
            }

            var count = 0;
            while (running.TryDequeue(out var transaction))
            {
                count++;
                foreach (var next in scheduler.Remove(transaction))
                {
                    running.Enqueue(next);
                }
            }

            return count;
        });
        Assert.Equal(2 * Count, startCount);
    }

    // The missing items of a sparse array are not read, and the duplicates are found in a constant time
    [Fact(DisableParallelization = true)]
    public void MultiEntryIndex_SparseArrayAndManyKeys()
    {
        var document = CpuTimeBudget.Run("Indexing the items of large arrays", TimeSpan.FromSeconds(30), () => Load("""
            <script>
              const request = indexedDB.open('db', 1);
              request.onupgradeneeded = () => {
                const store = request.result.createObjectStore('store');
                store.createIndex('index', 'tags', { multiEntry: true });
                const tags = ['a', , 'b', 'a', {}, null, 3, [1, 2], [1, , 2], 3, [1, 2], undefined];
                tags['01'] = 'c';
                tags[4294967295] = 'd';
                tags.name = 'e';
                store.put({ tags }, 'small');
                const sparse = ['x'];
                sparse[4000000000] = 'y';
                sparse.length = 4294967295;
                store.put({ tags: sparse }, 'sparse');
                store.put({ tags: Array.from({ length: 60000 }, (_, i) => 'k' + i % 50000) }, 'large');
              };
              request.onsuccess = () => {
                const log = [];
                const transaction = request.result.transaction('store');
                transaction.oncomplete = () => { document.title = log.join(); };
                const index = transaction.objectStore('store').index('index');
                index.openCursor(IDBKeyRange.upperBound('k')).onsuccess = e => {
                  if (e.target.result) { log.push(JSON.stringify(e.target.result.key)); e.target.result.continue(); }
                };
                index.getAllKeys(IDBKeyRange.bound('x', 'z')).onsuccess = e => { log.push(e.target.result.join('+')); };
                index.count(IDBKeyRange.bound('k', 'l')).onsuccess = e => { log.push(e.target.result); };
                index.count(IDBKeyRange.lowerBound([])).onsuccess = e => { log.push(e.target.result); };
              };
              request.onerror = () => { document.title = request.error; };
            </script>
            """));
        Assert.Empty(_errors);
        Assert.Equal("""
            3,sparse+sparse,50000,1,"a","b"
            """, document.Title);
    }

    [Fact]
    public void Put_ManyRecordsInATransaction_FitsInTheDefaultMemoryLimit()
    {
        var document = Load("""
            <script>
              const request = indexedDB.open('db', 1);
              request.onupgradeneeded = () => { request.result.createObjectStore('store'); };
              request.onsuccess = () => {
                const transaction = request.result.transaction('store', 'readwrite');
                const store = transaction.objectStore('store');
                for (let i = 0; i < 50000; i++) store.put({ id: i, name: 'user1', age: 3, address: { city: 'x', zip: 12 } }, i);
                store.count().onsuccess = e => { document.title = e.target.result; };
              };
            </script>
            """);
        Assert.Empty(_errors);
        Assert.Equal("50000", document.Title);
    }

    [Fact]
    public void Put_CloneIsTheValueAtTheCall()
    {
        // The keys are injected in the stored value, and an index created after the call reads the value of the call
        var document = Load("""
            <script>
              const request = indexedDB.open('db', 1);
              request.onupgradeneeded = () => {
                const generated = request.result.createObjectStore('generated', { autoIncrement: true, keyPath: 'key.id' });
                const value = { name: 'a', nested: { n: 1 } };
                generated.put(value);
                value.nested.n = 2;
                generated.put(value);
                generated.createIndex('n', 'nested.n');
                value.nested.n = 3;
                const inline = request.result.createObjectStore('inline', { keyPath: 'nested.n' });
                inline.put(value);
                value.nested.n = 4;
              };
              request.onsuccess = () => {
                const log = [];
                const transaction = request.result.transaction(['generated', 'inline']);
                transaction.objectStore('generated').index('n').getAll().onsuccess = e => log.push(JSON.stringify(e.target.result));
                transaction.objectStore('inline').get(3).onsuccess = e => log.push(JSON.stringify(e.target.result));
                transaction.oncomplete = () => { document.title = log.join('|'); };
              };
            </script>
            """);
        Assert.Empty(_errors);
        Assert.Equal("""[{"name":"a","nested":{"n":1},"key":{"id":1}},{"name":"a","nested":{"n":2},"key":{"id":2}}]|{"name":"a","nested":{"n":3}}""", document.Title);
    }

    [Fact]
    public void Get_ValueStoredByAPreviousVersion()
    {
        const string OpenScript = "const request = indexedDB.open('db'); request.onupgradeneeded = () => request.result.createObjectStore('store', { autoIncrement: true });";
        var backend = new InMemoryIndexedDBBackend();
        _ = Load($"<script>{OpenScript}</script>", backend);

        // { a: [1, { b: 'x' }] } in the version 1 of the encoding: each value is a record of the structured clone helper
        var primitive = Field("t", Text("primitive"));
        var inner = Record(Field("t", Text("Object")), Field("p", Items(Items(Text("b"), Record(primitive, Field("v", Text("x")))))));
        var array = Record(
            Field("t", Text("Array")),
            Field("length", Number(2)),
            Field("p", Items(Items(Text("0"), Record(primitive, Field("v", Number(1)))), Items(Text("1"), inner))));
        byte[] value = [1, .. Record(Field("t", Text("Object")), Field("p", Items(Items(Text("a"), array))))];
        var store = Assert.Single(backend.GetDatabase("https://example.com", "db")!.ObjectStores);
        using (var transaction = backend.BeginTransaction("https://example.com", "db", IdbTransactionMode.ReadWrite, [store.Id]))
        {
            transaction.PutRecord(store.Id, IdbKey.FromNumber(1).Encode(), value, []);
            transaction.PutRecord(store.Id, IdbKey.FromNumber(2).Encode(), [1, .. Record(primitive, Field("v", Number(5)))], []);
            transaction.Commit();
        }

        var document = Load($$"""
            <script>
              {{OpenScript}}
              request.onsuccess = () => {
                request.result.transaction('store').objectStore('store').getAll().onsuccess = e => { document.title = JSON.stringify(e.target.result); };
              };
            </script>
            """, backend);
        Assert.Empty(_errors);
        Assert.Equal("""[{"a":[1,{"b":"x"}]},5]""", document.Title);

        static byte[] Chars(string value) => [(byte)(value.Length * 2), .. System.Text.Encoding.Unicode.GetBytes(value)];
        static byte[] Text(string value) => [5, .. Chars(value)];
        static byte[] Number(double value) => [4, .. BitConverter.GetBytes(value)];
        static byte[] Field(string name, byte[] value) => [.. Chars(name), .. value];
        static byte[] Items(params byte[][] items) => [8, (byte)items.Length, .. items.SelectMany(item => item)];
        static byte[] Record(params byte[][] fields) => [9, (byte)fields.Length, .. fields.SelectMany(field => field)];
    }

    [Fact]
    public void Put_InADeepCallStackOrNestedDeeply_IsCorrectOrThrows()
    {
        var document = Load("""
            <script>
              const request = indexedDB.open('db', 1);
              const errors = new Set();
              request.onupgradeneeded = () => { request.result.createObjectStore('store', { autoIncrement: true }); };
              request.onsuccess = () => {
                const tx = request.result.transaction('store', 'readwrite');
                const store = tx.objectStore('store');
                const values = [new Map([[1, 2]]), new Set([1]), new ArrayBuffer(3), /a/g];
                let count = 0;
                const descend = () => {
                  for (const value of values) {
                    try { store.put(value); count++; } catch (e) { errors.add(e.name); }
                  }
                  descend();
                };
                try { descend(); } catch (e) { errors.add(e.name); }
                let nested = 'end';
                for (let i = 0; i < 5000; i++) nested = [nested];
                store.put(nested);
                store.getAll().onsuccess = e => {
                  const isValid = v => (v instanceof Map && v.get(1) === 2) || (v instanceof Set && v.has(1)) || (v instanceof ArrayBuffer && v.byteLength === 3) || (v instanceof RegExp && v.global);
                  let last = e.target.result.pop();
                  let depth = 0;
                  for (; Array.isArray(last); last = last[0]) depth++;
                  document.title = [e.target.result.length === count, count > 1000, e.target.result.every(isValid), [...errors], depth, last].join();
                };
              };
            </script>
            """);
        Assert.Empty(_errors);
        Assert.Equal("true,true,true,RangeError,5000,end", document.Title);
    }

    [Fact]
    public void Get_HybridKeyStoredWithoutItsExpandedKey_Decapsulates()
    {
        // The storages can contain keys that only have their seed: the expanded key is removed from the stored value
        const string OpenScript = """
            const open = () => new Promise(resolve => {
              const request = indexedDB.open('db');
              request.onupgradeneeded = () => request.result.createObjectStore('store');
              request.onsuccess = () => resolve(request.result);
            });
            """;
        var backend = new InMemoryIndexedDBBackend();
        var document = Load($$"""
            <script>
              {{OpenScript}}
              (async () => {
                const { publicKey, privateKey } = await crypto.subtle.generateKey('MLKEM768-P256', false, ['encapsulateBits', 'decapsulateBits']);
                const { sharedKey, ciphertext } = await crypto.subtle.encapsulateBits('MLKEM768-P256', publicKey);
                const db = await open();
                const transaction = db.transaction('store', 'readwrite');
                transaction.objectStore('store').put({ privateKey, sharedKey, ciphertext }, 'key');
                transaction.oncomplete = () => { db.close(); document.title = 'written'; };
              })().catch(e => { document.title = String(e); });
            </script>
            """, backend);
        Assert.Equal("written", document.Title);

        var origin = "https://example.com";
        var store = Assert.Single(backend.GetDatabase(origin, "db")!.ObjectStores);
        using (var transaction = backend.BeginTransaction(origin, "db", IdbTransactionMode.ReadWrite, [store.Id]))
        {
            var record = Assert.Single(transaction.GetRecords(store.Id, IndexedDBKeyRange.All, reverse: false, limit: 1));
            var value = StructuredValueEncoding.Decode(record.Value);
            Assert.Equal(1, RemoveExpandedKeys(value.Root));
            transaction.PutRecord(store.Id, record.Key, StructuredValueEncoding.Encode(value), []);
            transaction.Commit();
        }

        document = Load($$"""
            <script>
              {{OpenScript}}
              (async () => {
                const db = await open();
                db.transaction('store').objectStore('store').get('key').onsuccess = async e => {
                  const { privateKey, sharedKey, ciphertext } = e.target.result;
                  const result = await crypto.subtle.decapsulateBits('MLKEM768-P256', privateKey, ciphertext);
                  document.title = new Uint8Array(result).join() === new Uint8Array(sharedKey).join();
                };
              })();
            </script>
            """, backend);
        Assert.Empty(_errors);
        Assert.Equal("true", document.Title);

        static int RemoveExpandedKeys(object? value) => value switch
        {
            object?[] items => items.Sum(RemoveExpandedKeys),
            ExportedRecord record => record.Fields.RemoveAll(field => field.Key == "expanded") + record.Fields.Sum(field => RemoveExpandedKeys(field.Value)),
            _ => 0,
        };
    }

    [Fact]
    public void Backend_ErrorsDoNotTellTheirMessageToTheScript()
    {
        var document = Load("""
            <script>
              const request = indexedDB.open('db');
              request.onsuccess = () => document.title = 'success';
              request.onerror = () => document.title = request.error.name + ': ' + request.error.message;
            </script>
            """, new FailingBackend());

        Assert.Empty(_errors);
        Assert.Equal("UnknownError: The database could not be opened", document.Title);
    }

    [Fact]
    public void Quota_LimitsTheDatabasesOfAnOrigin()
    {
        var document = Load("""
            <script>
              const log = [];
              const request = indexedDB.open('db');
              request.onupgradeneeded = () => request.result.createObjectStore('store');
              request.onsuccess = () => {
                const db = request.result;
                const put = value => new Promise(resolve => {
                  const transaction = db.transaction('store', 'readwrite');
                  const store = transaction.objectStore('store');
                  store.put(value, 'key').onerror = e => log.push(e.target.error.name);
                  transaction.oncomplete = () => resolve('complete');
                  transaction.onabort = () => resolve('abort ' + transaction.error.name);
                });
                (async () => {
                  log.push(await put('small'));
                  log.push(await put('x'.repeat(10000)));
                  document.title = log.join();
                })();
              };
            </script>
            """, new InMemoryIndexedDBBackend { Quota = 4096 });

        Assert.Empty(_errors);
        Assert.Equal("complete,QuotaExceededError,abort QuotaExceededError", document.Title);
    }

    [Fact]
    public void Quota_ChargesOnlyTheGrowthOfAReplacedRecord()
    {
        // The quota is the usage of the database with one record: replacing it with the same or a smaller value does not grow it
        var probe = new InMemoryIndexedDBBackend();
        CreateObjectStore(probe, "db");
        PutRecord(probe, "db", [1], new byte[100]);
        var backend = new InMemoryIndexedDBBackend { Quota = probe.GetUsage("https://example.com") };
        CreateObjectStore(backend, "db");
        PutRecord(backend, "db", [1], new byte[100]);

        PutRecord(backend, "db", [1], new byte[100]);
        PutRecord(backend, "db", [1], new byte[50]);
        PutRecord(backend, "db", [1], new byte[100]);
        Assert.Throws<QuotaExceededError>(() => PutRecord(backend, "db", [1], new byte[101]));
        Assert.Equal(backend.Quota, backend.GetUsage("https://example.com"));
    }

    [Fact]
    public void Quota_ChargesTheRecordsOfACreatedIndex()
    {
        const string WriteRecordScript = """
            <script>
              const request = indexedDB.open('db', 1);
              request.onupgradeneeded = () => request.result.createObjectStore('store');
              request.onsuccess = () => {
                const db = request.result;
                const transaction = db.transaction('store', 'readwrite');
                transaction.objectStore('store').put({ name: 'x'.repeat(1000) }, 'key');
                transaction.oncomplete = () => { db.close(); document.title = 'written'; };
              };
            </script>
            """;
        const string CreateIndexScript = """
            <script>
              let transactionError;
              const request = indexedDB.open('db', 2);
              request.onupgradeneeded = () => {
                request.transaction.onabort = () => transactionError = request.transaction.error.name;
                request.transaction.objectStore('store').createIndex('name', 'name');
              };
              request.onsuccess = () => document.title = 'success';
              request.onerror = () => document.title = transactionError + ',' + request.error.name;
            </script>
            """;

        // The quota allows the record, but not the records of the index
        var probe = new InMemoryIndexedDBBackend();
        Assert.Equal("written", Load(WriteRecordScript, probe).Title);
        var usageWithoutIndex = probe.GetUsage("https://example.com");
        Assert.Equal("success", Load(CreateIndexScript, probe).Title);
        var usageWithIndex = probe.GetUsage("https://example.com");
        var backend = new InMemoryIndexedDBBackend { Quota = usageWithIndex - 100 };
        Assert.True(backend.Quota > usageWithoutIndex + 128 + 100);

        Assert.Equal("written", Load(WriteRecordScript, backend).Title);
        Assert.Equal("QuotaExceededError,AbortError", Load(CreateIndexScript, backend).Title);
        Assert.Empty(_errors);
        Assert.Equal(usageWithoutIndex, backend.GetUsage("https://example.com"));
        Assert.Equal(1, backend.GetDatabase("https://example.com", "db")!.Version);
    }

    [Fact]
    public void Quota_IsSharedByTheDatabasesWrittenInParallel()
    {
        for (var attempt = 0; attempt < 20; attempt++)
        {
            var backend = new InMemoryIndexedDBBackend { Quota = 100_000 };
            var databases = Enumerable.Range(0, Math.Max(4, Environment.ProcessorCount)).Select(i => "db" + i.ToString(CultureInfo.InvariantCulture)).ToArray();
            foreach (var database in databases)
            {
                CreateObjectStore(backend, database);
            }

            using var barrier = new Barrier(databases.Length);
            Parallel.ForEach(databases, new ParallelOptions { MaxDegreeOfParallelism = databases.Length }, database =>
            {
                barrier.SignalAndWait();
                for (var i = 0; ; i++)
                {
                    try
                    {
                        PutRecord(backend, database, BitConverter.GetBytes(i), new byte[100]);
                    }
                    catch (QuotaExceededError)
                    {
                        return;
                    }
                }
            });

            Assert.InRange(backend.GetUsage("https://example.com"), backend.Quota - 200, backend.Quota);
        }
    }

    private static void CreateObjectStore(InMemoryIndexedDBBackend backend, string database)
    {
        using var transaction = backend.BeginTransaction("https://example.com", database, IdbTransactionMode.VersionChange, []);
        transaction.SetVersion(1);
        transaction.CreateObjectStore(new IndexedDBObjectStoreSchema { Id = 1, Name = "store" });
        transaction.Commit();
    }

    private static void PutRecord(InMemoryIndexedDBBackend backend, string database, byte[] key, byte[] value)
    {
        using var transaction = backend.BeginTransaction("https://example.com", database, IdbTransactionMode.ReadWrite, [1]);
        try
        {
            transaction.PutRecord(1, key, value, []);
        }
        catch (QuotaExceededError)
        {
            transaction.Abort();
            throw;
        }

        transaction.Commit();
    }

    [Fact]
    public void Coordinator_ForgetsTheDatabasesWithoutConnection()
    {
        var backend = new InMemoryIndexedDBBackend();
        var document = Load("""
            <script>
              const done = request => new Promise(resolve => { request.onsuccess = () => resolve(request.result); request.onerror = () => resolve(); });
              (async () => {
                for (let i = 0; i < 100; i++)
                  await done(indexedDB.deleteDatabase('missing-' + i));
                const closed = await done(indexedDB.open('closed'));
                closed.close();
                window.kept = await done(indexedDB.open('kept'));
                document.title = 'done';
              })();
            </script>
            """, backend);

        Assert.Equal("done", document.Title);

        // Only the state of the database that has a connection is kept
        Assert.Equal(1, backend.Coordinator.DatabaseCount);
    }

    private sealed class FailingBackend : IndexedDBBackend
    {
        public override IReadOnlyList<IndexedDBDatabaseInfo> GetDatabases(string origin) => throw new IOException("C:\\Users\\name\\db is locked");

        public override IndexedDBDatabaseSchema? GetDatabase(string origin, string name) => throw new IOException("C:\\Users\\name\\db is locked");

        public override void DeleteDatabase(string origin, string name) => throw new IOException("C:\\Users\\name\\db is locked");

        public override IndexedDBBackendTransaction BeginTransaction(string origin, string name, IdbTransactionMode mode, IReadOnlyList<long> objectStoreIds) => throw new IOException("C:\\Users\\name\\db is locked");
    }

    [Fact]
    public void StorageBuckets_DeletingABucketOfACredentiallessIframeKeepsTheBucketOfThePage()
    {
        var document = Load("""
            <script>
              (async () => {
                const root = await (await navigator.storageBuckets.open('drafts')).getDirectory();
                await root.getFileHandle('top.txt', { create: true });
                window.onFrameDone = async frameResult => {
                  const kept = await root.getFileHandle('top.txt').then(() => 'kept', e => e.name);
                  document.title = kept + ',' + frameResult;
                };
                const iframe = document.createElement('iframe');
                iframe.setAttribute('credentialless', '');
                iframe.srcdoc = `<script>(async () => {
                  const root = await (await navigator.storageBuckets.open('drafts')).getDirectory();
                  await root.getFileHandle('frame.txt', { create: true });
                  await navigator.storageBuckets.delete('drafts');
                  const again = await (await navigator.storageBuckets.open('drafts')).getDirectory();
                  parent.onFrameDone(await again.getFileHandle('frame.txt').then(() => 'leftover', () => 'empty'));
                })();<\/script>`;
                document.body.appendChild(iframe);
              })();
            </script>
            """);

        Assert.Empty(_errors);
        Assert.Equal("kept,empty", document.Title);
    }

    [Fact]
    public void ClearSiteData_OfACredentiallessIframeKeepsTheDatabasesOfThePage()
    {
        _loader.Resources["https://example.com/clear"] = new DocumentResource("") { Headers = [new("Content-Type", "text/plain"), new("Clear-Site-Data", "\"storage\"")] };
        var document = Load("""
            <script>
              (async () => {
                await new Promise(resolve => { const request = indexedDB.open('page'); request.onsuccess = () => { request.result.close(); resolve(); }; });
                window.onFrameDone = async () => {
                  document.title = (await indexedDB.databases()).map(database => database.name).join() || 'none';
                };
                const iframe = document.createElement('iframe');
                iframe.setAttribute('credentialless', '');
                iframe.srcdoc = `<script>fetch('/clear').then(() => parent.onFrameDone());<\/script>`;
                document.body.appendChild(iframe);
              })();
            </script>
            """);

        Assert.Empty(_errors);
        Assert.Equal("page", document.Title);
    }

    [Fact]
    public void StorageBuckets_ARecreatedBucketDoesNotSeeTheDatabasesOfTheDeletedOne()
    {
        var document = Load("""
            <script>
              (async () => {
                const first = await navigator.storageBuckets.open('inbox');
                await new Promise(resolve => {
                  const request = first.indexedDB.open('db');
                  request.onupgradeneeded = () => request.result.createObjectStore('store');
                  request.onsuccess = () => resolve(request.result);
                });
                await navigator.storageBuckets.delete('inbox');
                const second = await navigator.storageBuckets.open('inbox');
                document.title = (await second.indexedDB.databases()).map(database => database.name).join() || 'empty';
              })();
            </script>
            """);

        Assert.Empty(_errors);
        Assert.Equal("empty", document.Title);
    }

    [Fact]
    public void StorageBuckets_BrowsingContextGroupsThatShareABackendSeeTheSameBucket()
    {
        var backend = new InMemoryIndexedDBBackend();
        var writer = Load(WriteDraftScript, backend);
        var reader = Load("""
            <script>
              (async () => {
                await navigator.storageBuckets.open('inbox');
                const drafts = await navigator.storageBuckets.open('drafts');
                document.title = await readDraft(drafts);
              })();
            </script>
            """ + ReadDraftScript, backend);

        Assert.Empty(_errors);
        Assert.Equal("written", writer.Title);
        Assert.Equal("saved", reader.Title);
    }

    [Fact]
    public void StorageBuckets_APersistentBackendKeepsTheBucketsWhenItIsOpenedAgain()
    {
        var directory = Path.Combine(Path.GetTempPath(), "idb-" + Guid.NewGuid().ToString("N"));
        try
        {
            using (var backend = new SqliteIndexedDBBackend(directory))
            {
                Assert.Equal("written", Load(WriteDraftScript, backend).Title);
            }

            using (var backend = new SqliteIndexedDBBackend(directory))
            {
                var reader = Load("""
                    <script>
                      (async () => {
                        const names = await navigator.storageBuckets.keys();
                        const drafts = await navigator.storageBuckets.open('drafts');
                        document.title = names.join() + ',' + await readDraft(drafts);
                      })();
                    </script>
                    """ + ReadDraftScript, backend);

                Assert.Equal("drafts,saved", reader.Title);
            }

            using (var backend = new SqliteIndexedDBBackend(directory))
            {
                var deleter = Load("""
                    <script>
                      (async () => {
                        await navigator.storageBuckets.delete('drafts');
                        const names = await navigator.storageBuckets.keys();
                        const drafts = await navigator.storageBuckets.open('drafts');
                        document.title = (names.join() || 'none') + ',' + await readDraft(drafts);
                      })();
                    </script>
                    """ + ReadDraftScript, backend);

                Assert.Equal("none,empty", deleter.Title);
            }

            Assert.Empty(_errors);
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
    }

    [Fact]
    public void StorageBuckets_AStaleIdentityInABackendDoesNotEraseTheStorageOfTheRecreatedBucket()
    {
        // The browsing context groups share the caches; the second one has its own IndexedDB backend
        var caches = new InMemoryCacheStorageBackend();
        var indexedDB = new InMemoryIndexedDBBackend();
        var opener = Load("<script>navigator.storageBuckets.open('drafts').then(() => document.title = 'opened');</script>", indexedDB, cacheStorage: caches);
        var writer = Load("""
            <script>
              (async () => {
                await navigator.storageBuckets.open('drafts');
                await navigator.storageBuckets.delete('drafts');
                const drafts = await navigator.storageBuckets.open('drafts');
                await (await drafts.caches.open('cache')).put('https://example.com/draft', new Response('saved'));
                document.title = 'written';
              })();
            </script>
            """, cacheStorage: caches);
        var reader = Load("""
            <script>
              (async () => {
                const drafts = await navigator.storageBuckets.open('drafts');
                const response = await (await drafts.caches.open('cache')).match('https://example.com/draft');
                document.title = response ? await response.text() : 'empty';
              })();
            </script>
            """, indexedDB, cacheStorage: caches);

        Assert.Empty(_errors);
        Assert.Equal("opened", opener.Title);
        Assert.Equal("written", writer.Title);
        Assert.Equal("saved", reader.Title);
    }

    [Fact]
    public void StorageBuckets_ABucketDeletedThroughASharedBackendStaysDeleted()
    {
        // The browsing context groups share the caches; the first and the last ones share an IndexedDB backend
        var caches = new InMemoryCacheStorageBackend();
        var indexedDB = new InMemoryIndexedDBBackend();
        var writer = Load(WriteDraftScript, indexedDB, cacheStorage: caches);
        var deleter = Load("<script>navigator.storageBuckets.delete('drafts').then(() => document.title = 'deleted');</script>", cacheStorage: caches);
        var reader = Load("""
            <script>
              (async () => {
                const names = await navigator.storageBuckets.keys();
                const drafts = await navigator.storageBuckets.open('drafts');
                document.title = (names.join() || 'none') + ',' + await readDraft(drafts);
              })();
            </script>
            """ + ReadDraftScript, indexedDB, cacheStorage: caches);

        Assert.Empty(_errors);
        Assert.Equal("written", writer.Title);
        Assert.Equal("deleted", deleter.Title);
        Assert.Equal("none,empty", reader.Title);
    }

    [Fact]
    public async Task StorageBuckets_BrowsingContextGroupsThatOpenABucketAtTheSameTimeGetTheSameIdentity()
    {
        var caches = new InMemoryCacheStorageBackend();
        var first = _contexts.Create(new BrowsingContextOptions { ScriptEngine = _engine, DocumentLoader = _loader, CacheStorage = caches });
        var second = _contexts.Create(new BrowsingContextOptions { ScriptEngine = _engine, DocumentLoader = _loader, CacheStorage = caches });
        var storageKey = new StorageKey("https://example.com", PartitionNonce: null);
        var name = "race-" + Guid.NewGuid().ToString("N");
        using var lookedUp = new ManualResetEventSlim();
        using var resume = new ManualResetEventSlim();
        using var secondCompleted = new ManualResetEventSlim();
        var paused = 0;
        StorageBucketBackends.LookedUp = bucket =>
        {
            if (bucket == name && Interlocked.Exchange(ref paused, 1) == 0)
            {
                lookedUp.Set();
                resume.Wait(TimeSpan.FromSeconds(30));
            }
        };

        try
        {
            // The first group looked the bucket up (it does not exist), and pauses before it stores the new identity. It holds
            // the lock of the buckets of the process meanwhile: the other tests that use buckets wait for it on the threads of
            // the pool. So nothing here waits for a thread of the pool until the first group resumes.
            var firstOpen = Task.Factory.StartNew(() => new StorageBucketBackends(first, storageKey).Open(name, expired: null, []), CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
            Assert.True(lookedUp.Wait(TimeSpan.FromSeconds(30)));
            var secondOpen = Task.Factory.StartNew(() =>
            {
                var identity = new StorageBucketBackends(second, storageKey).Open(name, expired: null, []);
                secondCompleted.Set();
                return identity;
            }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
            var secondCompletedFirst = secondCompleted.Wait(TimeSpan.FromMilliseconds(500));
            resume.Set();
            await Task.WhenAll(firstOpen, secondOpen);

            Assert.False(secondCompletedFirst);
            Assert.Equal(await firstOpen, await secondOpen);
        }
        finally
        {
            StorageBucketBackends.LookedUp = null;
        }
    }

    [Fact]
    public void StorageBuckets_TheIdentitiesOfABackendAreReadOncePerOperation()
    {
        var caches = new CountingCacheStorageBackend();
        var context = _contexts.Create(new BrowsingContextOptions { ScriptEngine = _engine, DocumentLoader = _loader, CacheStorage = caches });
        context.Navigate("https://example.com/", _ => "");
        _contexts.EventLoop.RunUntilIdle();
        var window = context.Window;
        var storageKey = new StorageKey("https://example.com", PartitionNonce: null);
        var registry = context.StorageBuckets;
        static string Name(int index) => "bucket-" + index.ToString("D3", CultureInfo.InvariantCulture);

        // 200 buckets: 20 expired, 80 deleted (their tombstones stay in the backends) and 100 that exist
        for (var i = 0; i < 200; i++)
        {
            registry.Open(window, context, storageKey, Name(i), new StorageBucketOptions { Expires = i < 20 ? 1 : null });
        }

        for (var i = 20; i < 100; i++)
        {
            registry.Delete(context, storageKey, Name(i));
        }

        caches.MarkerReads = 0;
        var names = registry.Keys(window, context, storageKey);
        Assert.Equal(100, names.Count);
        Assert.Equal(1, caches.MarkerReads);

        caches.MarkerReads = 0;
        registry.Open(window, context, storageKey, Name(150), new StorageBucketOptions());
        Assert.Equal(1, caches.MarkerReads);

        caches.MarkerReads = 0;
        registry.Delete(context, storageKey, Name(150));
        Assert.Equal(1, caches.MarkerReads);

        caches.MarkerReads = 0;
        registry.DeleteAll(context, storageKey);
        Assert.Equal(1, caches.MarkerReads);
        Assert.Empty(registry.Keys(window, context, storageKey));
    }

    [Fact]
    public void StorageEstimate_FailingBackend_DoesNotExposeTheMessageOfTheException()
    {
        var context = _contexts.Create(new BrowsingContextOptions { ScriptEngine = _engine, DocumentLoader = _loader, CacheStorage = new FailingUsageCacheStorageBackend() });
        context.Navigate("https://example.com/", _ => "<script>navigator.storage.estimate().catch(e => document.title = e.name + '|' + e.message)</script>");
        _contexts.EventLoop.RunUntilIdle();

        Assert.Equal("TypeError|The usage of the storage could not be estimated", context.Document.Title);
    }

    private sealed class FailingUsageCacheStorageBackend : CacheStorageBackend
    {
        private readonly InMemoryCacheStorageBackend _storage = new();

        public override long GetUsage(string origin) => throw new InvalidOperationException(@"C:\host\caches.db is locked");

        public override IReadOnlyList<string> GetCacheNames(string origin) => _storage.GetCacheNames(origin);

        public override bool CreateCache(string origin, string name) => _storage.CreateCache(origin, name);

        public override bool DeleteCache(string origin, string name) => _storage.DeleteCache(origin, name);

        public override IReadOnlyList<CacheEntry> GetEntries(string origin, string name, string? urlWithoutQuery) => _storage.GetEntries(origin, name, urlWithoutQuery);

        public override void ApplyBatch(string origin, string name, IReadOnlyList<long> removedEntryIds, IReadOnlyList<CacheEntry> addedEntries) => _storage.ApplyBatch(origin, name, removedEntryIds, addedEntries);
    }

    [Fact]
    public void StorageBuckets_TheBlockedRequestOfARemovedIframeIsCanceled()
    {
        var document = Load("""
            <script>
              (async () => {
                const bucket = await navigator.storageBuckets.open('b');
                const db = await new Promise(resolve => { const request = bucket.indexedDB.open('db', 1); request.onsuccess = () => resolve(request.result); });
                const iframe = document.createElement('iframe');
                window.onBlocked = () => setTimeout(() => {
                  iframe.remove();
                  db.close();
                  const request = bucket.indexedDB.deleteDatabase('db');
                  request.onsuccess = () => document.title = 'deleted';
                  request.onerror = () => document.title = 'error';
                }, 0);
                iframe.srcdoc = `<script>(async () => {
                  const request = (await navigator.storageBuckets.open('b')).indexedDB.open('db', 2);
                  request.onblocked = () => parent.onBlocked();
                })();<\/script>`;
                document.body.appendChild(iframe);
              })();
            </script>
            """);

        Assert.Empty(_errors);
        Assert.Equal("deleted", document.Title);
    }

    [Fact]
    public void Key_AProxyOfAnArrayIsNotAValidKey()
    {
        var document = Load("""
            <script>
              document.title = [indexedDB.cmp([1], [1]), (() => { try { indexedDB.cmp(new Proxy([1], {}), [1]); return 'valid'; } catch (e) { return e.name; } })()].join();
            </script>
            """);

        Assert.Equal("0,DataError", document.Title);
    }

    [Fact]
    public void Key_ArraysNestedTooDeeplyAreNotValidKeys()
    {
        var document = Load("""
            <script>
              function nest(depth) {
                let key = 1;
                for (let i = 0; i < depth; i++)
                  key = ['a', key];
                return key;
              }

              function cmp(a, b) {
                try { return String(indexedDB.cmp(a, b)); } catch (e) { return e.name; }
              }

              let depth = 0;
              for (let key = IDBKeyRange.only(nest(2000)).lower; Array.isArray(key); key = key[1])
                depth++;

              document.title = [cmp(nest(2000), nest(2000)), cmp(nest(1999), nest(2000)), cmp(nest(2001), 1), cmp(nest(100000), 1), depth].join();
            </script>
            """);

        Assert.Equal("0,-1,DataError,DataError,2000", document.Title);
    }

    [Fact]
    public void Key_TheEntriesOfTheArraysAreReadInOrder()
    {
        var document = Load("""
            <script>
              const log = [];
              function entry(name, value) {
                const array = [];
                Object.defineProperty(array, 0, { get() { log.push(name); return value; }, enumerable: true, configurable: true });
                return array;
              }

              const key = [entry('a', 1), entry('b', entry('c', 2)), entry('d', 3)];
              const thrower = [1, entry('e', entry('f', undefined)), entry('g', 4)];
              const result = [indexedDB.cmp(key, [[1], [[2]], [3]])];
              try { indexedDB.cmp(thrower, 1); } catch (e) { result.push(e.name); }
              document.title = result.concat(log).join();
            </script>
            """);

        Assert.Equal("0,DataError,a,b,c,d,e,f", document.Title);
    }

    [Fact]
    public void CreateIndex_IndexesTheExistingRecords()
    {
        var document = Load("""
            <script>
              const log = [];
              const request = indexedDB.open('db2', 1);
              request.onupgradeneeded = e => {
                const db = request.result;
                db.onerror = e => log.push('db.error:' + e.target.error.name + ':' + e.target.error.message);
                const store = db.createObjectStore('store');
                for (let i = 0; i < 5; i++) store.add('object_' + i, i);
                store.createIndex('index', '');
                store.index('index').get('object_4').onsuccess = e => log.push('get:' + e.target.result);
              };
              request.onsuccess = () => { document.title = log.join(','); };
              request.onerror = () => { document.title = log.join(',') + ' error:' + request.error.name; };
            </script>
            """);

        Assert.Equal("get:object_4", document.Title);
    }

    private const string WriteScript = """
        <script>
          const request = indexedDB.open('db', 1);
          request.onupgradeneeded = () => {
            const store = request.result.createObjectStore('store', { autoIncrement: true });
            store.createIndex('by_tag', 'tags', { multiEntry: true });
          };
          request.onsuccess = () => {
            const tx = request.result.transaction('store', 'readwrite');
            tx.objectStore('store').put({ name: 'a', tags: ['x', 'y'], date: new Date(0), bytes: new Uint8Array([1, 2]), blob: new Blob(['hi']) });
            tx.objectStore('store').put({ name: 'b', tags: ['y'] });
            tx.oncomplete = () => { request.result.close(); document.title = 'written'; };
          };
        </script>
        """;

    private const string ReadScript = """
        <script>
          const request = indexedDB.open('db');
          request.onsuccess = async () => {
            const db = request.result;
            const tx = db.transaction('store');
            const index = tx.objectStore('store').index('by_tag');
            const keys = await new Promise(resolve => index.getAllKeys('y').onsuccess = e => resolve(e.target.result));
            const value = await new Promise(resolve => tx.objectStore('store').get(1).onsuccess = e => resolve(e.target.result));
            const text = await value.blob.text();
            document.title = [db.version, keys.join('|'), value.name, value.date.getTime(), value.bytes.join('|'), text, (await indexedDB.databases()).map(d => d.name + ':' + d.version).join()].join(',');
          };
        </script>
        """;

    [Fact]
    public void Backend_IsSharedByTheBrowsingContexts()
    {
        var backend = new InMemoryIndexedDBBackend();
        Assert.Equal("written", Load(WriteScript, backend).Title);
        var document = Load(ReadScript, backend);

        Assert.Empty(_errors);
        Assert.Equal("1,1|2,a,0,1|2,hi,db:1", document.Title);
        Assert.Equal([new IndexedDBDatabaseInfo("db", 1)], backend.GetDatabases("https://example.com"));
        Assert.Empty(backend.GetDatabases("https://other.example"));
    }

    [Fact]
    public void Backend_Sqlite_PersistsTheDatabases()
    {
        var directory = Path.Combine(Path.GetTempPath(), "idb-" + Guid.NewGuid().ToString("N"));
        try
        {
            using (var backend = new Storage.SqliteIndexedDBBackend(directory))
            {
                Assert.Equal("written", Load(WriteScript, backend).Title);
            }

            using (var backend = new Storage.SqliteIndexedDBBackend(directory))
            {
                var document = Load(ReadScript, backend);
                Assert.Equal("1,1|2,a,0,1|2,hi,db:1", document.Title);
            }

            Assert.Empty(_errors);
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void Transaction_Abort_RevertsTheChanges()
    {
        var document = Load("""
            <script>
              const request = indexedDB.open('db', 1);
              request.onupgradeneeded = () => request.result.createObjectStore('store');
              request.onsuccess = () => {
                const db = request.result;
                const tx = db.transaction('store', 'readwrite');
                tx.objectStore('store').put('value', 'key');
                tx.objectStore('store').put('other', 'key2').onsuccess = () => tx.abort();
                tx.onabort = () => {
                  db.transaction('store').objectStore('store').count().onsuccess = e => document.title = tx.error + ',' + e.target.result;
                };
              };
            </script>
            """);

        Assert.Empty(_errors);
        Assert.Equal("null,0", document.Title);
    }

    [Fact]
    public void Cursor_IteratesTheIndexRecords()
    {
        var document = Load("""
            <script>
              const request = indexedDB.open('db', 1);
              request.onupgradeneeded = () => {
                const store = request.result.createObjectStore('store', { keyPath: 'id' });
                store.createIndex('by_group', 'group');
                for (const [id, group] of [[1, 'b'], [2, 'a'], [3, 'b'], [4, 'c'], [5, 'a']]) store.put({ id, group });
              };
              request.onsuccess = () => {
                const log = [];
                const index = request.result.transaction('store').objectStore('store').index('by_group');
                index.openCursor(null, 'prevunique').onsuccess = e => {
                  const cursor = e.target.result;
                  if (cursor) { log.push(cursor.key + cursor.primaryKey); cursor.continue(); }
                  else document.title = log.join(',');
                };
              };
            </script>
            """);

        Assert.Empty(_errors);
        Assert.Equal("c4,b1,a2", document.Title);
    }

    [Fact]
    public void Feature_Disabled_HidesIndexedDB()
    {
        var document = Load("<script>document.title = typeof indexedDB + ',' + typeof IDBFactory + ',' + typeof IDBKeyRange;</script>", features: WebPlatformFeatures.Default with { IndexedDBEnabled = false });

        Assert.Equal("undefined,undefined,undefined", document.Title);
    }

    [Fact]
    public void OpaqueOrigin_ThrowsSecurityError()
    {
        var document = Load("<script>try { indexedDB.open('db'); } catch (e) { document.title = e.name; }</script>", url: "data:text/html,");

        Assert.Equal("SecurityError", document.Title);
    }

    /// <summary>A cache storage backend that counts the reads of the identities of the storage buckets.</summary>
    private sealed class CountingCacheStorageBackend : CacheStorageBackend
    {
        private readonly InMemoryCacheStorageBackend _storage = new();

        public int MarkerReads { get; set; }

        public override IReadOnlyList<string> GetCacheNames(string origin)
        {
            if (origin.StartsWith("storage-buckets ", StringComparison.Ordinal))
            {
                MarkerReads++;
            }

            return _storage.GetCacheNames(origin);
        }

        public override bool CreateCache(string origin, string name) => _storage.CreateCache(origin, name);

        public override bool DeleteCache(string origin, string name) => _storage.DeleteCache(origin, name);

        public override IReadOnlyList<CacheEntry> GetEntries(string origin, string name, string? urlWithoutQuery) => _storage.GetEntries(origin, name, urlWithoutQuery);

        public override void ApplyBatch(string origin, string name, IReadOnlyList<long> removedEntryIds, IReadOnlyList<CacheEntry> addedEntries) => _storage.ApplyBatch(origin, name, removedEntryIds, addedEntries);
    }
}
