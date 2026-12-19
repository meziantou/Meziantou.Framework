using System.Globalization;
using BenchmarkDotNet.Attributes;
using Meziantou.Framework.WebPlatform.Dom;
using Meziantou.Framework.WebPlatform.JavaScript;

namespace Meziantou.Framework.WebPlatform.Benchmarks;

/// <summary>
/// A script fetches cacheable responses of an in-memory loader, which completes synchronously: <see cref="Store"/> stores
/// them in the HTTP cache (the cache of a new loader is empty), and <see cref="Hit"/> reads them back from the cache of a
/// loader that already stored them. The responses are bytes, or text that the cache stores as UTF-8.
/// </summary>
[MemoryDiagnoser]
public class HttpCacheBenchmarks
{
    private const string Origin = "https://example.com/";
    private const int ResourceCount = 100;

    private JavaScriptScriptEngine _engine = null!;
    private DocumentResource[] _resources = [];
    private InMemoryLoader _warmLoader = null!;
    private string _page = "";

    [Params(BodyKind.Bytes, BodyKind.Text)]
    public BodyKind Kind { get; set; }

    [Params(1024, 65536)]
    public int BodySize { get; set; }

    [GlobalSetup]
    public void Setup()
    {
        _engine = new JavaScriptScriptEngine();
        var text = new string('a', BodySize);
        var bytes = System.Text.Encoding.UTF8.GetBytes(text);
        _resources = new DocumentResource[ResourceCount];
        for (var i = 0; i < ResourceCount; i++)
        {
            _resources[i] = Kind is BodyKind.Bytes
                ? new DocumentResource(bytes) { Headers = [new("Cache-Control", "max-age=3600"), new("Content-Type", "application/octet-stream")] }
                : new DocumentResource(text) { Headers = [new("Cache-Control", "max-age=3600"), new("Content-Type", "text/plain")] };
        }

        // The responses are fetched without reading their body: the cost is the fetch and the HTTP cache
        _page = string.Create(CultureInfo.InvariantCulture, $"<!DOCTYPE html><script>for (let i = 0; i < {ResourceCount}; i++) fetch('r' + i);</script>");

        _warmLoader = new InMemoryLoader(_resources);
        Load(_warmLoader);
        Load(_warmLoader);
        if (_warmLoader.RequestCount != ResourceCount)
            throw new InvalidOperationException($"The loader received {_warmLoader.RequestCount} requests instead of {ResourceCount}: the responses are not fetched once and then read from the HTTP cache");
    }

    [GlobalCleanup]
    public void Cleanup() => _engine.Dispose();

    [Benchmark]
    public int Store()
    {
        var loader = new InMemoryLoader(_resources);
        Load(loader);
        return loader.RequestCount;
    }

    [Benchmark]
    public int Hit()
    {
        Load(_warmLoader);
        return _warmLoader.RequestCount;
    }

    private void Load(DocumentLoader loader)
    {
        using var context = new BrowsingContext(new BrowsingContextOptions { DocumentLoader = loader, ScriptEngine = _engine });
        context.Navigate(Origin, _ => _page);
        context.EventLoop.RunUntilIdle();
    }

    public enum BodyKind
    {
        Bytes,
        Text,
    }

    /// <summary>A loader that returns the resource <c>r{i}</c> for the URL <c>https://example.com/r{i}</c>.</summary>
    private sealed class InMemoryLoader(DocumentResource[] resources) : DocumentLoader
    {
        public int RequestCount { get; private set; }

        public override ValueTask<DocumentResource?> LoadAsync(DocumentRequest request, CancellationToken cancellationToken)
        {
            RequestCount++;
            var path = request.Url.AsSpan(Origin.Length);
            if (path is ['r', .. var index] && int.TryParse(index, NumberStyles.None, CultureInfo.InvariantCulture, out var i) && i < resources.Length)
                return ValueTask.FromResult<DocumentResource?>(resources[i]);

            return ValueTask.FromResult<DocumentResource?>(null);
        }
    }
}
