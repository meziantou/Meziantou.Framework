using System.Text;
using Meziantou.Framework.WebPlatform.Dom;
using Meziantou.Framework.WebPlatform.Scripting;
using Meziantou.Framework.WebPlatform.Tests.Scripting;

namespace Meziantou.Framework.WebPlatform.Tests.JavaScript;

/// <summary>The Storage Standard (https://storage.spec.whatwg.org/) and the File System Standard (https://fs.spec.whatwg.org/).</summary>
public sealed class FileSystemTests : IDisposable
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30);

    private readonly BrowsingContextScope _contexts = new();
    private readonly List<ScriptError> _errors = [];
    private readonly RecordingLoader _loader = new();
    private readonly ScriptEngine _engine = TestScriptEngines.Create();

    public void Dispose()
    {
        _contexts.Dispose();
        TestScriptEngines.Dispose(_engine);
    }

    // The asynchronous iterators of a directory keep their states with the intrinsics of the realm, not with the functions of
    // the global object that the page patched before the interface was created
    [Fact]
    public async Task DirectoryIterator_PatchedWeakMap_DoesNotExposeTheStateOfTheIterators()
    {
        var document = Load("""
            <script>
            (async () => {
              const states = [];
              const set = WeakMap.prototype.set;
              WeakMap.prototype.set = function (key, value) { states.push(value); return set.call(this, key, value); };
              const root = await navigator.storage.getDirectory();
              await root.getFileHandle('file.txt', { create: true });
              const names = [];
              for await (const name of root.keys()) names.push(name);
              WeakMap.prototype.set = set;
              document.title = names.join() + ' | ' + states.filter(state => state !== null && typeof state === 'object' && 'target' in state).length;
            })().catch(e => { document.title = 'error: ' + e; });
            </script>
            """);

        Assert.Equal("file.txt | 0", await WaitForTitleAsync(document));
    }

    // The files returned by getFile() share the content of the file until it is written
    [Fact]
    public async Task GetFile_ManyCalls_ShareTheContent()
    {
        const int Size = 50 * 1024 * 1024;
        var backend = new InMemoryFileSystemBackend();
        backend.CreateEntry("https://example.com", ["a"], FileSystemHandleKind.File, modificationTime: 1);
        backend.SetFileSize("https://example.com", ["a"], Size, modificationTime: 2);
        var document = Load("""
            <script>
            (async () => {
              const handle = await (await navigator.storage.getDirectory()).getFileHandle('a');
              const files = [];
              for (let i = 0; i < 100; i++) files.push(await handle.getFile());
              const stream = await handle.createWritable();
              await stream.write('abc');
              await stream.close();
              const file = await handle.getFile();
              document.title = files.reduce((size, file) => size + file.size, 0) + ' ' + await files[99].slice(0, 2).text() + ' ' + await file.text();
            })().catch(e => { document.title = 'error: ' + e; });
            </script>
            """, fileSystem: backend);
        Assert.Equal((100L * Size) + " \0\0 abc", await WaitForTitleAsync(document));
        Assert.Empty(_errors);
    }

    // The access handles write the file in place: the files returned before keep the old content
    [Fact]
    public async Task GetFile_KeepsTheContentWhenTheFileIsWritten()
    {
        const string Origin = "https://example.com";
        var backend = new InMemoryFileSystemBackend();
        string[] path = ["a"];
        backend.CreateEntry(Origin, path, FileSystemHandleKind.File, modificationTime: 1);
        backend.WriteFile(Origin, path, 0, "abcdef"u8, modificationTime: 2);
        var document = Load("", scripting: false, fileSystem: backend);
        var root = await Wait(document.DefaultView!.Navigator.Storage.GetDirectory());
        var handle = await Wait(root.GetFileHandle("a"));

        await CheckAsync(() => backend.WriteFile(Origin, path, 1, "X"u8, modificationTime: 3), "aXcdef");
        await CheckAsync(() => backend.WriteFile(Origin, path, 5, "YZ"u8, modificationTime: 3), "aXcdeYZ");
        await CheckAsync(() => backend.SetFileSize(Origin, path, 3, modificationTime: 3), "aXc");
        await CheckAsync(() => backend.SetFileSize(Origin, path, 5, modificationTime: 3), "aXc\0\0");
        await CheckAsync(() => backend.SetFileSize(Origin, path, 100, modificationTime: 3), "aXc" + new string('\0', 97));
        await CheckAsync(() => backend.ReplaceFileContent(Origin, path, "new"u8.ToArray(), modificationTime: 3), "new");
        await CheckAsync(() => backend.RemoveEntry(Origin, path), expected: null);

        async Task CheckAsync(Action write, string? expected)
        {
            var before = await Wait(handle.GetFile());
            var content = await before.Text();
            write();
            Assert.Equal(content, await before.Text());
            if (expected is not null)
            {
                Assert.Equal(expected, await (await Wait(handle.GetFile())).Text());
                Assert.Equal(content, await before.Text());
            }
        }

        Task<T> Wait<T>(Task<T> task)
        {
            _contexts.EventLoop.RunUntilIdle();
            return task;
        }
    }

    // A backend can list an entry that it cannot open, such as a link whose target does not exist
    [Fact]
    public async Task GetEntries_EntryThatDoesNotExist_IsSkipped()
    {
        var backend = new GhostEntryBackend();
        backend.Inner.CreateEntry("https://example.com", ["a"], FileSystemHandleKind.File, modificationTime: 1);
        backend.Inner.CreateEntry("https://example.com", ["b"], FileSystemHandleKind.Directory, modificationTime: 1);
        var document = Load("""
            <script>
            (async () => {
              const names = [];
              for await (const name of (await navigator.storage.getDirectory()).keys()) names.push(name);
              document.title = names.sort().join();
            })().catch(e => { document.title = 'error: ' + e; });
            </script>
            """, fileSystem: backend);
        Assert.Equal("a,b", await WaitForTitleAsync(document));
    }

    private sealed class GhostEntryBackend : FileSystemBackend
    {
        private int _readCount;

        public InMemoryFileSystemBackend Inner { get; } = new();

        public override IReadOnlyList<FileSystemEntry>? GetEntries(string origin, IReadOnlyList<string> path)
        {
            // An iteration that never ends reads the directory again and again
            if (++_readCount > 100)
                throw new InvalidOperationException("The directory is read too many times");

            return Inner.GetEntries(origin, path) is { } entries ? [new FileSystemEntry("ghost", FileSystemHandleKind.File), .. entries] : null;
        }

        public override FileSystemHandleKind? GetEntryKind(string origin, IReadOnlyList<string> path) => Inner.GetEntryKind(origin, path);

        public override bool CreateEntry(string origin, IReadOnlyList<string> path, FileSystemHandleKind kind, long modificationTime) => Inner.CreateEntry(origin, path, kind, modificationTime);

        public override bool RemoveEntry(string origin, IReadOnlyList<string> path) => Inner.RemoveEntry(origin, path);

        public override bool MoveFile(string origin, IReadOnlyList<string> path, IReadOnlyList<string> newPath) => Inner.MoveFile(origin, path, newPath);

        public override FileSystemFileInfo? GetFileInfo(string origin, IReadOnlyList<string> path) => Inner.GetFileInfo(origin, path);

        public override int ReadFile(string origin, IReadOnlyList<string> path, long position, Span<byte> buffer) => Inner.ReadFile(origin, path, position, buffer);

        public override void WriteFile(string origin, IReadOnlyList<string> path, long position, ReadOnlySpan<byte> data, long modificationTime) => Inner.WriteFile(origin, path, position, data, modificationTime);

        public override void SetFileSize(string origin, IReadOnlyList<string> path, long size, long modificationTime) => Inner.SetFileSize(origin, path, size, modificationTime);

        public override bool ReplaceFileContent(string origin, IReadOnlyList<string> path, ReadOnlyMemory<byte> content, long modificationTime) => Inner.ReplaceFileContent(origin, path, content, modificationTime);
    }

    private Document Load(string html, string url = "https://example.com/dir/page.html", bool scripting = true, FileSystemBackend? fileSystem = null, StorageOptions? storage = null, WebPlatformFeatures? features = null)
    {
        var context = _contexts.Create(new BrowsingContextOptions
        {
            ScriptEngine = scripting ? _engine : null,
            DocumentLoader = _loader,
            FileSystem = fileSystem,
            Storage = storage,
            Features = features,
            UnhandledScriptError = (_, error) =>
            {
                lock (_errors)
                {
                    _errors.Add(error);
                }
            },
        });

        var document = context.Navigate(url, _ => html);
        _contexts.EventLoop.RunUntilIdle();
        return document;
    }

    private void AddResource(string url, string source, string contentType = "text/javascript")
        => _loader.Resources[url] = new DocumentResource(source) { Headers = [new("Content-Type", contentType)] };

    /// <summary>Runs the event loop until the title of the document is set (the workers run on their own threads).</summary>
    private async Task<string> WaitForTitleAsync(Document document)
    {
        var stopwatch = System.Diagnostics.Stopwatch.StartNew();
        while (document.Title.Length == 0)
        {
            if (stopwatch.Elapsed > Timeout)
            {
                lock (_errors)
                {
                    Assert.Fail("Timeout. Errors: " + string.Join(" | ", _errors.Select(e => e.Message + " " + e.Filename + ":" + e.LineNumber)));
                }
            }

            using var cancellation = new CancellationTokenSource(Timeout);
            await _contexts.EventLoop.RunUntilIdleAsync(cancellation.Token);
            if (document.Title.Length == 0)
            {
                await Task.Delay(1);
            }
        }

        return document.Title;
    }

    /// <summary>The promises of the file system are settled by tasks of the event loop.</summary>
    private async Task<T> Run<T>(Task<T> task)
    {
        await _contexts.EventLoop.RunUntilIdleAsync(TestContext.Current.CancellationToken);
        return await task;
    }

    private async Task Run(Task task)
    {
        await _contexts.EventLoop.RunUntilIdleAsync(TestContext.Current.CancellationToken);
        await task;
    }

    private static StorageManager Storage(Document document) => document.DefaultView!.Navigator.Storage;

    [Fact]
    public async Task DotNetApi_CreatesWritesAndReadsFiles()
    {
        var backend = new InMemoryFileSystemBackend();
        var document = Load("", scripting: false, fileSystem: backend);
        var root = await Run(Storage(document).GetDirectory());
        Assert.Equal("", root.Name);
        Assert.Equal(FileSystemHandleKind.Directory, root.Kind);

        var directory = await Run(root.GetDirectoryHandle("data", new FileSystemGetDirectoryOptions { Create = true }));
        var file = await Run(directory.GetFileHandle("file.txt", new FileSystemGetFileOptions { Create = true }));
        Assert.Equal(["data", "file.txt"], await Run(root.Resolve(file)));

        // The writes go to a buffer, which replaces the content of the file when the stream is closed
        var stream = await Run(file.CreateWritable());
        stream.Write("Hello world"u8);
        stream.Write("W"u8, position: 6);
        stream.Truncate(13);
        Assert.Equal(0ul, (await Run(file.GetFile())).Size);
        stream.Close();
        Assert.True(stream.IsClosed);
        var content = await Run(file.GetFile());
        Assert.Equal("Hello World\0\0", Encoding.UTF8.GetString(content.Data.Span));
        Assert.Equal("file.txt", content.Name);

        // The backend stores the entries of the origin
        Assert.Equal(FileSystemHandleKind.File, backend.GetEntryKind("https://example.com", ["data", "file.txt"]));
        Assert.Equal(13, backend.GetFileInfo("https://example.com", ["data", "file.txt"])!.Value.Size);
        Assert.True(backend.GetUsage("https://example.com") >= 13);

        var entries = new List<string>();
        await foreach (var (name, handle) in EnumerateAsync(directory))
        {
            entries.Add(name + ":" + handle.Kind);
        }

        Assert.Equal(["file.txt:File"], entries);

        var exception = await Assert.ThrowsAsync<DomException>(() => Run(root.RemoveEntry("data")));
        Assert.Equal("InvalidModificationError", exception.Name);
        await Run(root.RemoveEntry("data", new FileSystemRemoveOptions { Recursive = true }));
        Assert.Null(backend.GetEntryKind("https://example.com", ["data"]));
        exception = await Assert.ThrowsAsync<DomException>(() => Run(file.GetFile()));
        Assert.Equal("NotFoundError", exception.Name);
    }

    // The iteration settles its promises from tasks: the event loop runs between the entries
    private async IAsyncEnumerable<KeyValuePair<string, FileSystemHandle>> EnumerateAsync(FileSystemDirectoryHandle directory)
    {
        var enumerator = directory.GetEntriesAsync().GetAsyncEnumerator(TestContext.Current.CancellationToken);
        while (true)
        {
            var next = enumerator.MoveNextAsync().AsTask();
            await _contexts.EventLoop.RunUntilIdleAsync(TestContext.Current.CancellationToken);
            if (!await next)
                break;

            yield return enumerator.Current;
        }
    }

    [Fact]
    public async Task Iteration_ReadsTheDirectoryOnce_AndReturnsTheEntriesAddedMeanwhile()
    {
        var document = Load("", scripting: false);
        var root = await Run(Storage(document).GetDirectory());
        for (var i = 0; i < 20; i++)
        {
            await Run(root.GetFileHandle("f" + i.ToString("00", System.Globalization.CultureInfo.InvariantCulture), new FileSystemGetFileOptions { Create = true }));
        }

        var names = new List<string>();
        await foreach (var (name, _) in EnumerateAsync(root))
        {
            names.Add(name);
            if (names.Count == 5)
            {
                // An entry that sorts before the current one is returned too; the removed entry is not
                await Run(root.GetDirectoryHandle("a", new FileSystemGetDirectoryOptions { Create = true }));
                await Run(root.RemoveEntry("f10"));
            }
        }

        Assert.Equal(20, names.Count);
        Assert.Equal(20, names.Distinct(StringComparer.Ordinal).Count());
        Assert.Contains("a", names);
        Assert.DoesNotContain("f10", names);
    }

    [Fact]
    public async Task DotNetApi_ValidatesTheNamesAndTheKinds()
    {
        var document = Load("", scripting: false);
        var root = await Run(Storage(document).GetDirectory());
        foreach (var name in (string[])["", ".", "..", "a/b", "a\\b"])
        {
            await Assert.ThrowsAsync<TypeErrorException>(() => Run(root.GetFileHandle(name, new FileSystemGetFileOptions { Create = true })));
            await Assert.ThrowsAsync<TypeErrorException>(() => Run(root.RemoveEntry(name)));
        }

        await Run(root.GetFileHandle("entry", new FileSystemGetFileOptions { Create = true }));
        Assert.Equal("TypeMismatchError", (await Assert.ThrowsAsync<DomException>(() => Run(root.GetDirectoryHandle("entry")))).Name);
        Assert.Equal("NotFoundError", (await Assert.ThrowsAsync<DomException>(() => Run(root.GetFileHandle("missing")))).Name);
        Assert.Equal("NotFoundError", (await Assert.ThrowsAsync<DomException>(() => Run(root.RemoveEntry("missing")))).Name);
    }

    [Fact]
    public async Task Locks_AWritableStreamAndAnAccessHandleExcludeEachOther()
    {
        var document = Load("", scripting: false);
        var root = await Run(Storage(document).GetDirectory());
        var file = await Run(root.GetFileHandle("file", new FileSystemGetFileOptions { Create = true }));

        // The writable streams share the lock of the file; an access handle needs it exclusively
        var first = await Run(file.CreateWritable());
        var second = await Run(file.CreateWritable());
        Assert.Equal("NoModificationAllowedError", (await Assert.ThrowsAsync<DomException>(() => Run(file.CreateSyncAccessHandle()))).Name);
        Assert.Equal("NoModificationAllowedError", (await Assert.ThrowsAsync<DomException>(() => Run(root.RemoveEntry("file")))).Name);
        first.Close();
        Assert.Equal("NoModificationAllowedError", (await Assert.ThrowsAsync<DomException>(() => Run(file.CreateSyncAccessHandle()))).Name);
        second.Abort();

        var accessHandle = await Run(file.CreateSyncAccessHandle());
        Assert.Equal("NoModificationAllowedError", (await Assert.ThrowsAsync<DomException>(() => Run(file.CreateWritable()))).Name);
        Assert.Equal("NoModificationAllowedError", (await Assert.ThrowsAsync<DomException>(() => Run(file.CreateSyncAccessHandle()))).Name);

        // The access handle reads and writes the file in place
        Assert.Equal(5, accessHandle.Write("12345"u8));
        Assert.Equal(2, accessHandle.Write("ab"u8, new FileSystemReadWriteOptions { At = 1 }));
        Assert.Equal(5ul, accessHandle.GetSize());
        var buffer = new byte[10];
        Assert.Equal(5, accessHandle.Read(buffer, new FileSystemReadWriteOptions { At = 0 }));
        Assert.Equal("1ab45", Encoding.UTF8.GetString(buffer, 0, 5));
        accessHandle.Truncate(2);
        accessHandle.Flush();
        accessHandle.Close();
        Assert.Equal("InvalidStateError", Assert.Throws<DomException>(() => accessHandle.GetSize()).Name);

        Assert.Equal("1a", Encoding.UTF8.GetString((await Run(file.GetFile())).Data.Span));
        await Run(root.RemoveEntry("file"));
    }

    [Fact]
    public async Task Locks_AreReleasedWhenTheDocumentIsUnloaded()
    {
        var backend = new InMemoryFileSystemBackend();
        var document = Load("", scripting: false, fileSystem: backend);
        var root = await Run(Storage(document).GetDirectory());
        var file = await Run(root.GetFileHandle("file", new FileSystemGetFileOptions { Create = true }));
        var accessHandle = await Run(file.CreateSyncAccessHandle());
        accessHandle.Write("data"u8);

        // Another browsing context that shares the backend cannot lock the file while the access handle is open
        var other = Load("", url: "https://example.com/other.html", scripting: false, fileSystem: backend);
        var otherRoot = await Run(Storage(other).GetDirectory());
        var otherFile = await Run(otherRoot.GetFileHandle("file"));
        Assert.Equal("NoModificationAllowedError", (await Assert.ThrowsAsync<DomException>(() => Run(otherFile.CreateWritable()))).Name);

        document.BrowsingContext!.Navigate("https://example.com/next.html", _ => "");
        await _contexts.EventLoop.RunUntilIdleAsync(TestContext.Current.CancellationToken);
        var stream = await Run(otherFile.CreateWritable(new FileSystemCreateWritableOptions { KeepExistingData = true }));
        stream.Write("D"u8);
        stream.Close();
        Assert.Equal("Data", Encoding.UTF8.GetString((await Run(otherFile.GetFile())).Data.Span));
    }

    [Fact]
    public async Task Quota_IsEnforcedByTheFileSystem()
    {
        var document = Load("", scripting: false, storage: new StorageOptions { Quota = 1000 });
        var root = await Run(Storage(document).GetDirectory());
        var file = await Run(root.GetFileHandle("file", new FileSystemGetFileOptions { Create = true }));
        var stream = await Run(file.CreateWritable());
        stream.Write(new byte[500]);
        Assert.Throws<QuotaExceededError>(() => stream.Write(new byte[1000]));
        Assert.Throws<QuotaExceededError>(() => stream.Truncate(2000));
        stream.Close();

        var estimate = await Run(Storage(document).Estimate());
        Assert.Equal(1000ul, estimate.Quota);
        Assert.True(estimate.Usage >= 500);
    }

    [Fact]
    public async Task Quota_CountsTheBuffersOfTheOpenWritableStreams()
    {
        var document = Load("", scripting: false, storage: new StorageOptions { Quota = 2000 });
        var root = await Run(Storage(document).GetDirectory());
        var file1 = await Run(root.GetFileHandle("file1", new FileSystemGetFileOptions { Create = true }));
        var file2 = await Run(root.GetFileHandle("file2", new FileSystemGetFileOptions { Create = true }));
        var stream1 = await Run(file1.CreateWritable());
        var stream2 = await Run(file2.CreateWritable());
        stream1.Write(new byte[1200]);
        Assert.Throws<QuotaExceededError>(() => stream2.Write(new byte[1200]));
        stream2.Write(new byte[600]);

        // The buffer of an aborted stream is not reserved anymore
        stream1.Abort();
        stream2.Write(new byte[900]);
        stream2.Close();
        Assert.Equal(1500ul, (await Run(file2.GetFile())).Size);
    }

    [Fact]
    public async Task Quota_OfABucketCountsTheBuffersOfItsOpenWritableStreams()
    {
        var document = Load("", scripting: false, storage: new StorageOptions { Quota = 10_000 });
        var bucket = await Run(document.DefaultView!.Navigator.StorageBuckets.Open("small", new StorageBucketOptions { Quota = 1000 }));
        var root = await Run(bucket.GetDirectory());
        var file1 = await Run(root.GetFileHandle("file1", new FileSystemGetFileOptions { Create = true }));
        var file2 = await Run(root.GetFileHandle("file2", new FileSystemGetFileOptions { Create = true }));

        // The buffer of the stream is not written yet, but it counts in the quota of the bucket
        var stream1 = await Run(file1.CreateWritable());
        stream1.Write(new byte[600]);
        Assert.Throws<QuotaExceededError>(() => stream1.Write(new byte[600]));

        var stream2 = await Run(file2.CreateWritable());
        Assert.Throws<QuotaExceededError>(() => stream2.Write(new byte[600]));
        stream2.Write(new byte[200]);
        stream2.Close();
        stream1.Close();
        Assert.Equal(600ul, (await Run(file1.GetFile())).Size);
    }

    [Fact]
    public async Task Quota_CountsTheNamesOfTheEntries()
    {
        var document = Load("", scripting: false, storage: new StorageOptions { Quota = 10_000 });
        var root = await Run(Storage(document).GetDirectory());
        var create = new FileSystemGetFileOptions { Create = true };
        var file = await Run(root.GetFileHandle(new string('a', 3000), create));
        Assert.InRange((await Run(Storage(document).Estimate())).Usage!.Value, 6000ul, 7000ul);

        // The entries that would exceed the quota are not created
        await Assert.ThrowsAsync<QuotaExceededError>(() => Run(root.GetFileHandle(new string('b', 3000), create)));
        await Assert.ThrowsAsync<QuotaExceededError>(() => Run(root.GetDirectoryHandle(new string('b', 3000), new FileSystemGetDirectoryOptions { Create = true })));
        await Assert.ThrowsAsync<DomException>(() => Run(root.GetFileHandle(new string('b', 3000))));

        // A longer name counts too, a shorter one frees the difference
        await Assert.ThrowsAsync<QuotaExceededError>(() => Run(file.Move(new string('c', 6000))));
        Assert.Equal(new string('a', 3000), file.Name);
        await Run(file.Move("short"));
        Assert.InRange((await Run(Storage(document).Estimate())).Usage!.Value, 1ul, 1000ul);
        var directory = await Run(root.GetDirectoryHandle("directory", new FileSystemGetDirectoryOptions { Create = true }));
        await Assert.ThrowsAsync<QuotaExceededError>(() => Run(directory.Move(new string('d', 6000))));
        await Run(directory.Move(new string('d', 3000)));
        await Run(root.RemoveEntry(new string('d', 3000)));

        // The name of a replaced file is counted once
        await Run(root.GetFileHandle(new string('e', 4500), create));
        await Run(file.Move(new string('e', 4500)));
        Assert.InRange((await Run(Storage(document).Estimate())).Usage!.Value, 9000ul, 10_000ul);
        await Run(root.RemoveEntry(new string('e', 4500)));
        Assert.Equal(0ul, (await Run(Storage(document).Estimate())).Usage);
    }

    [Fact]
    public void Backend_RemovesDeeplyNestedDirectories()
    {
        const string Origin = "https://example.com";
        const int Depth = 100_000;
        var backend = new InMemoryFileSystemBackend();
        Assert.True(backend.CreateEntry(Origin, ["keep"], FileSystemHandleKind.File, modificationTime: 0));
        Assert.True(backend.CreateEntry(Origin, ["chain"], FileSystemHandleKind.Directory, modificationTime: 0));
        Assert.True(backend.CreateEntry(Origin, ["chain", "file"], FileSystemHandleKind.File, modificationTime: 0));
        backend.WriteFile(Origin, ["chain", "file"], 0, "data"u8, modificationTime: 0);

        // Moving the chain into a new directory adds a level without walking the chain
        for (var i = 1; i < Depth; i++)
        {
            Assert.True(backend.CreateEntry(Origin, ["parent"], FileSystemHandleKind.Directory, modificationTime: 0));
            Assert.True(backend.MoveDirectory(Origin, ["chain"], ["parent", "chain"]));
            Assert.True(backend.MoveDirectory(Origin, ["parent"], ["chain"]));
        }

        // "keep", "file" and the directories of the chain: "chain" at each level
        const int NameSize = (4 + 4 + (5 * Depth)) * sizeof(char);
        Assert.Equal((64 * (Depth + 2)) + NameSize + 4, backend.GetUsage(Origin));

        var removed = false;
        var thread = new Thread(() => removed = backend.RemoveEntry(Origin, ["chain"]), 256 * 1024);
        thread.Start();
        thread.Join();
        Assert.True(removed);
        Assert.Equal(64 + (4 * sizeof(char)), backend.GetUsage(Origin));
    }

    [Fact]
    public async Task Quota_IsSharedByTheFileSystemsOfTheStorageBuckets()
    {
        var document = Load("", scripting: false, storage: new StorageOptions { Quota = 10_000 });
        var buckets = document.DefaultView!.Navigator.StorageBuckets;

        // The quota of a bucket does not extend the quota of the origin
        var large = await Run(buckets.Open("large", new StorageBucketOptions { Quota = (1UL << 53) - 1 }));
        Assert.Equal(10_000ul, (await Run(large.Estimate())).Quota);
        var largeFile = await Run((await Run(large.GetDirectory())).GetFileHandle("file", new FileSystemGetFileOptions { Create = true }));
        var largeStream = await Run(largeFile.CreateWritable());
        Assert.Throws<QuotaExceededError>(() => largeStream.Write(new byte[20_000]));
        largeStream.Write(new byte[4000]);
        largeStream.Close();

        // The file systems of the buckets and of the origin share the quota of the origin
        var other = await Run(buckets.Open("other"));
        var otherFile = await Run((await Run(other.GetDirectory())).GetFileHandle("file", new FileSystemGetFileOptions { Create = true }));
        var otherStream = await Run(otherFile.CreateWritable());
        otherStream.Write(new byte[4000]);
        Assert.Throws<QuotaExceededError>(() => otherStream.Write(new byte[2000]));
        otherStream.Close();

        var originRoot = await Run(Storage(document).GetDirectory());
        var originFile = await Run(originRoot.GetFileHandle("file", new FileSystemGetFileOptions { Create = true }));
        var originStream = await Run(originFile.CreateWritable());
        Assert.Throws<QuotaExceededError>(() => originStream.Write(new byte[2000]));
        originStream.Write(new byte[1000]);
        originStream.Close();

        // The storage of a deleted bucket is freed
        await Run(buckets.Delete("large"));
        var newFile = await Run(originRoot.GetFileHandle("new", new FileSystemGetFileOptions { Create = true }));
        var newStream = await Run(newFile.CreateWritable());
        newStream.Write(new byte[4000]);
        newStream.Close();
    }

    [Fact]
    public async Task StorageBuckets_KeepTheirFilesApartAndAreDeleted()
    {
        var document = Load("", scripting: false);
        var buckets = document.DefaultView!.Navigator.StorageBuckets;

        #region WebPlatform_StorageBuckets
        // A bucket has its own databases, caches and file system, apart from the ones of the origin
        var drafts = await Run(buckets.Open("drafts", new StorageBucketOptions { Quota = 1_000_000 }));
        var root = await Run(drafts.GetDirectory());
        await Run(root.GetFileHandle("draft.txt", new FileSystemGetFileOptions { Create = true }));
        var originRoot = await Run(document.DefaultView!.Navigator.Storage.GetDirectory());
        await Assert.ThrowsAsync<DomException>(() => Run(originRoot.GetFileHandle("draft.txt")));

        Assert.Equal(1_000_000ul, (await Run(drafts.Estimate())).Quota);
        Assert.Equal(["drafts"], await Run(buckets.Keys()));

        // Deleting the bucket deletes its storage: its objects then fail with an UnknownError
        await Run(buckets.Delete("drafts"));
        Assert.Empty(await Run(buckets.Keys()));
        Assert.Equal("UnknownError", (await Assert.ThrowsAsync<DomException>(() => Run(drafts.Persisted()))).Name);
        #endregion

        // The names are validated
        await Assert.ThrowsAsync<TypeErrorException>(() => Run(buckets.Open("Drafts")));
        await Assert.ThrowsAsync<TypeErrorException>(() => Run(buckets.Open("drafts", new StorageBucketOptions { Quota = 0 })));
        var recreated = await Run(buckets.Open("drafts"));
        var recreatedRoot = await Run(recreated.GetDirectory());
        await Assert.ThrowsAsync<DomException>(() => Run(recreatedRoot.GetFileHandle("draft.txt")));
    }

    [Fact]
    public async Task StorageManager_PersistAsksTheHost()
    {
        var requests = new List<string>();
        var grant = false;
        var document = Load("", scripting: false, storage: new StorageOptions
        {
            RequestPersistentStorage = origin =>
            {
                requests.Add(origin);
                return grant;
            },
        });

        var storage = Storage(document);
        Assert.False(await Run(storage.Persisted()));
        Assert.False(await Run(storage.Persist()));
        grant = true;
        Assert.True(await Run(storage.Persist()));
        Assert.True(await Run(storage.Persisted()));

        // The host is not asked again once the storage is persistent
        Assert.True(await Run(storage.Persist()));
        Assert.Equal(["https://example.com", "https://example.com"], requests);
    }

    [Fact]
    public async Task Script_WritableStreamIsAWritableStream()
    {
        var document = Load("""
            <script>
            (async () => {
              const root = await navigator.storage.getDirectory();
              const handle = await root.getFileHandle('file.txt', { create: true });
              const stream = await handle.createWritable();
              const log = [stream instanceof WritableStream, stream instanceof FileSystemWritableFileStream, stream.locked];
              await stream.write('abc');
              await stream.write({ type: 'write', position: 5, data: new Uint8Array([100, 101]) });
              await stream.seek(1);
              await stream.write(new Blob(['XY']));
              const writer = stream.getWriter();
              await writer.write({ type: 'truncate', size: 6 });
              await writer.close();
              log.push(JSON.stringify(await (await handle.getFile()).text()));

              // The stream of a piped response
              const piped = await handle.createWritable({ keepExistingData: true });
              await new Blob(['pp']).stream().pipeTo(piped);
              log.push(JSON.stringify(await (await handle.getFile()).text()));

              const names = [];
              for await (const [name, entry] of root) names.push(name + ':' + entry.kind + ':' + (entry instanceof FileSystemFileHandle));
              log.push(names.join());
              log.push(Object.prototype.toString.call(root.keys()));
              try { await handle.createWritable().then(s => s.write({ type: 'seek' })); } catch (e) { log.push(e.name); }
              document.title = log.join(' ');
            })().catch(e => { document.title = 'error: ' + e; });
            </script>
            """);

        Assert.Equal("true true false \"aXY\\u0000\\u0000d\" \"ppY\\u0000\\u0000d\" file.txt:file:true [object FileSystemDirectoryHandle AsyncIterator] SyntaxError", await WaitForTitleAsync(document));
        Assert.Empty(_errors);
    }

    [Fact]
    public async Task Script_HandlesAreSerializable()
    {
        var document = Load("""
            <script>
            (async () => {
              const root = await navigator.storage.getDirectory();
              const handle = await root.getFileHandle('file.txt', { create: true });
              const clone = structuredClone({ handle, root });
              const log = [clone.handle !== handle, clone.handle instanceof FileSystemFileHandle, await clone.handle.isSameEntry(handle), await clone.root.isSameEntry(root)];

              // The handle stored in IndexedDB locates the same entry
              const db = await new Promise((resolve, reject) => {
                const request = indexedDB.open('handles');
                request.onupgradeneeded = () => request.result.createObjectStore('store');
                request.onsuccess = () => resolve(request.result);
                request.onerror = () => reject(request.error);
              });
              const transaction = db.transaction('store', 'readwrite');
              transaction.objectStore('store').put(handle, 'key');
              const stored = await new Promise((resolve, reject) => {
                const request = transaction.objectStore('store').get('key');
                request.onsuccess = () => resolve(request.result);
                request.onerror = () => reject(request.error);
              });
              log.push(stored.name, await stored.isSameEntry(handle));
              document.title = log.join(' ');
            })().catch(e => { document.title = 'error: ' + e; });
            </script>
            """);

        Assert.Equal("true true true true file.txt true", await WaitForTitleAsync(document));
        Assert.Empty(_errors);
    }

    [Fact]
    public async Task Script_AccessHandleInADedicatedWorker()
    {
        AddResource("https://example.com/dir/worker.js", """
            onmessage = async e => {
              try {
                const handle = e.data;
                const accessHandle = await handle.createSyncAccessHandle();
                const written = accessHandle.write(new TextEncoder().encode('worker data'), { at: 0 });
                const buffer = new Uint8Array(6);
                const read = accessHandle.read(buffer, { at: 0 });
                const size = accessHandle.getSize();
                accessHandle.flush();
                accessHandle.close();
                postMessage([written, read, new TextDecoder().decode(buffer), size, typeof navigator.storage.persist].join(' '));
              } catch (error) {
                postMessage('error: ' + error);
              }
            };
            """);
        var document = Load("""
            <script>
            (async () => {
              const root = await navigator.storage.getDirectory();
              const handle = await root.getFileHandle('file.txt', { create: true });
              const log = [typeof handle.createSyncAccessHandle];
              const worker = new Worker('worker.js');
              const result = await new Promise(resolve => { worker.onmessage = e => resolve(e.data); worker.postMessage(handle); });
              log.push(result, await (await handle.getFile()).text());
              document.title = log.join(' | ');
            })().catch(e => { document.title = 'error: ' + e; });
            </script>
            """);

        // createSyncAccessHandle() is exposed in the dedicated workers only, and persist() in the windows only
        Assert.Equal("undefined | 11 6 worker 11 undefined | worker data", await WaitForTitleAsync(document));
        Assert.Empty(_errors);
    }

    [Fact]
    public async Task Script_OpaqueOriginsHaveNoStorage()
    {
        var document = Load("""
            <iframe sandbox="allow-scripts" srcdoc="<script>
              (async () => {
                const log = [];
                for (const name of ['getDirectory', 'estimate', 'persisted', 'persist']) {
                  try { await navigator.storage[name](); log.push('ok'); } catch (e) { log.push(e.name); }
                }
                parent.postMessage(log.join(' '), '*');
              })();
            </script>"></iframe>
            <script>onmessage = e => { document.title = e.data; };</script>
            """);

        Assert.Equal("SecurityError TypeError TypeError TypeError", await WaitForTitleAsync(document));
    }

    [Fact]
    public async Task Directory_Move()
    {
        var document = Load("<body></body>");
        var root = await Run(Storage(document).GetDirectory());
        var directory = await Run(root.GetDirectoryHandle("source", new FileSystemGetDirectoryOptions { Create = true }));
        await Run(directory.GetFileHandle("file.txt", new FileSystemGetFileOptions { Create = true }));
        var target = await Run(root.GetDirectoryHandle("target", new FileSystemGetDirectoryOptions { Create = true }));

        await Run(directory.Move("renamed"));
        Assert.Equal("renamed", directory.Name);
        Assert.Equal(["renamed"], await Run(root.Resolve(directory)));

        await Run(directory.Move(target, "moved"));
        Assert.Equal(["target", "moved"], await Run(root.Resolve(directory)));
        await Run(directory.GetFileHandle("file.txt"));
        Assert.Equal("NotFoundError", (await Assert.ThrowsAsync<DomException>(() => Run(root.GetDirectoryHandle("renamed")))).Name);

        // A directory cannot be moved into itself
        await Assert.ThrowsAsync<DomException>(() => Run(target.Move(directory, "inside")));
        Assert.Equal(["target"], await Run(root.Resolve(target)));
        await Assert.ThrowsAnyAsync<Exception>(() => Run(directory.Move("a/b")));
    }
}
