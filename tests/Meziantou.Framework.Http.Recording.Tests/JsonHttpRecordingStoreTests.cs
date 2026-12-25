namespace Meziantou.Framework.Http.Recording.Tests;

public sealed class JsonHttpRecordingStoreTests : IDisposable
{
    private readonly string _tempDir;

    public JsonHttpRecordingStoreTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "HttpRecordingTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }

    [Fact]
    public async Task LoadAsync_FileDoesNotExist_ReturnsEmpty()
    {
        var store = new JsonHttpRecordingStore(Path.Combine(_tempDir, "nonexistent.json"));
        var entries = await store.LoadAsync(CancellationToken.None);
        Assert.Empty(entries);
    }

    [Fact]
    public async Task RoundTrip_SaveAndLoad()
    {
        var filePath = Path.Combine(_tempDir, "test.json");
        var store = new JsonHttpRecordingStore(filePath);

        var entries = new List<HttpRecordingEntry>
        {
            new()
            {
                Method = "GET",
                RequestUri = "https://example.com/api/test",
                StatusCode = 200,
                RequestHeaders = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase)
                {
                    ["Accept"] = ["application/json"],
                },
                ResponseBody = "hello"u8.ToArray(),
                ResponseHeaders = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase)
                {
                    ["Content-Type"] = ["text/plain"],
                },
                RecordedAt = new DateTimeOffset(2025, 1, 1, 0, 0, 0, TimeSpan.Zero),
            },
            new()
            {
                Method = "POST",
                RequestUri = "https://example.com/api/items",
                StatusCode = 201,
                RequestBody = "{\"name\":\"test\"}"u8.ToArray(),
                RecordedAt = new DateTimeOffset(2025, 1, 1, 0, 0, 1, TimeSpan.Zero),
            },
        };

        await store.SaveAsync(entries, CancellationToken.None);

        Assert.True(File.Exists(filePath));

        var loaded = await store.LoadAsync(CancellationToken.None);
        Assert.Equal(2, loaded.Count);

        Assert.Equal("GET", loaded[0].Method);
        Assert.Equal("https://example.com/api/test", loaded[0].RequestUri);
        Assert.Equal(200, loaded[0].StatusCode);
        Assert.NotNull(loaded[0].ResponseBody);
        Assert.Equal("hello", System.Text.Encoding.UTF8.GetString(loaded[0].ResponseBody!));

        Assert.Equal("POST", loaded[1].Method);
        Assert.Equal(201, loaded[1].StatusCode);
        Assert.NotNull(loaded[1].RequestBody);
    }

    [Fact]
    public async Task SaveAsync_CreatesDirectoryIfNeeded()
    {
        var filePath = Path.Combine(_tempDir, "subdir", "deep", "test.json");
        var store = new JsonHttpRecordingStore(filePath);

        var entries = new List<HttpRecordingEntry>
        {
            new() { Method = "GET", RequestUri = "https://example.com/", StatusCode = 200 },
        };

        await store.SaveAsync(entries, CancellationToken.None);
        Assert.True(File.Exists(filePath));
    }

    [Fact]
    public async Task SaveAsync_OverwritesPreviousFile()
    {
        var filePath = Path.Combine(_tempDir, "overwrite.json");
        var store = new JsonHttpRecordingStore(filePath);

        await store.SaveAsync(
            [new() { Method = "GET", RequestUri = "https://example.com/old", StatusCode = 200 }],
            CancellationToken.None);

        await store.SaveAsync(
            [new() { Method = "POST", RequestUri = "https://example.com/new", StatusCode = 201 }],
            CancellationToken.None);

        var loaded = await store.LoadAsync(CancellationToken.None);
        Assert.Single(loaded);
        Assert.Equal("POST", loaded[0].Method);
    }

    [Fact]
    public async Task SaveAsync_Canceled_DoesNotDestroyTheExistingFile()
    {
        var filePath = Path.Combine(_tempDir, "recordings.json");
        var store = new JsonHttpRecordingStore(filePath);
        var entries = new List<HttpRecordingEntry>
        {
            new() { Method = "GET", RequestUri = "https://example.com/api", StatusCode = 200, ResponseBody = "hi"u8.ToArray() },
        };
        await store.SaveAsync(entries, CancellationToken.None);
        var original = await File.ReadAllTextAsync(filePath);

        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await store.SaveAsync(entries, cts.Token));

        Assert.Equal(original, await File.ReadAllTextAsync(filePath));
        Assert.Single(await store.LoadAsync(CancellationToken.None));
    }

    [Fact]
    public async Task SaveAsync_LeavesNoTemporaryFileBehind()
    {
        var filePath = Path.Combine(_tempDir, "recordings.json");
        var store = new JsonHttpRecordingStore(filePath);
        await store.SaveAsync([new() { Method = "GET", RequestUri = "https://example.com/api", StatusCode = 200 }], CancellationToken.None);

        Assert.Single(Directory.GetFiles(_tempDir));
    }

    [Fact]
    public async Task LoadAsync_MalformedJson_ThrowsNamingTheFile()
    {
        var filePath = Path.Combine(_tempDir, "broken.json");
        await File.WriteAllTextAsync(filePath, "[{\"method\": \"GET\"");
        var store = new JsonHttpRecordingStore(filePath);

        var exception = await Assert.ThrowsAsync<InvalidDataException>(async () => await store.LoadAsync(CancellationToken.None));
        Assert.Contains("broken.json", exception.Message);
    }

    [Fact]
    public async Task LoadAsync_NullDocument_ThrowsInsteadOfReportingNoRecordings()
    {
        var filePath = Path.Combine(_tempDir, "null.json");
        await File.WriteAllTextAsync(filePath, "null");
        var store = new JsonHttpRecordingStore(filePath);

        await Assert.ThrowsAsync<InvalidDataException>(async () => await store.LoadAsync(CancellationToken.None));
    }

    [Fact]
    public async Task LoadAsync_EntryWithoutMethod_ThrowsNamingTheIndex()
    {
        var filePath = Path.Combine(_tempDir, "bad-entry.json");
        await File.WriteAllTextAsync(filePath, "[{\"method\": null, \"requestUri\": \"https://example.com/api\", \"statusCode\": 200}]");
        var store = new JsonHttpRecordingStore(filePath);

        var exception = await Assert.ThrowsAsync<InvalidDataException>(async () => await store.LoadAsync(CancellationToken.None));
        Assert.Contains("index 0", exception.Message);
    }

    [Fact]
    public async Task LoadAsync_EntryWithNullRequestUri_HasAFingerprint()
    {
        var filePath = Path.Combine(_tempDir, "null-uri.json");
        await File.WriteAllTextAsync(filePath, "[{\"method\": \"get\", \"requestUri\": null, \"statusCode\": 200}]");
        var store = new JsonHttpRecordingStore(filePath);

        var entry = Assert.Single(await store.LoadAsync(CancellationToken.None));
        Assert.Equal("GET ", DefaultHttpRequestMatcher.Instance.ComputeFingerprint(entry));
    }

    [Fact]
    public async Task RoundTrip_PreservesReasonPhraseAndHttpVersion()
    {
        var filePath = Path.Combine(_tempDir, "recordings.json");
        var store = new JsonHttpRecordingStore(filePath);
        var entries = new List<HttpRecordingEntry>
        {
            new()
            {
                Method = "GET",
                RequestUri = "https://example.com/api",
                StatusCode = 599,
                ReasonPhrase = "Vendor Failure",
                HttpVersion = "2.0",
            },
        };

        await store.SaveAsync(entries, CancellationToken.None);
        var loaded = Assert.Single(await store.LoadAsync(CancellationToken.None));

        Assert.Equal("Vendor Failure", loaded.ReasonPhrase);
        Assert.Equal("2.0", loaded.HttpVersion);
    }

    [Fact]
    public async Task RoundTrip_NullRequestUri()
    {
        using var temporaryFile = TemporaryFile.Create("null-uri.json");
        var filePath = (string)temporaryFile;
        await File.WriteAllTextAsync(filePath, """[{"method":"GET","requestUri":null,"statusCode":200}]""");

        var store = new JsonHttpRecordingStore(filePath);
        await store.SaveAsync(await store.LoadAsync(CancellationToken.None), CancellationToken.None);

        var entry = Assert.Single(await store.LoadAsync(CancellationToken.None));
        Assert.Null(entry.RequestUri);
    }
}
