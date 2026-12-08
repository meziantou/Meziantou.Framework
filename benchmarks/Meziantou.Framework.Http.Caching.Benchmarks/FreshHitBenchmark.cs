using System.Net;
using System.Net.Http.Headers;
using BenchmarkDotNet.Attributes;
using Meziantou.Framework.Http.Caching.InMemory;

namespace Meziantou.Framework.Http.Caching.Benchmarks;

// A request answered by a fresh entry of the in-memory store: the lookup, the validation of the stored payload, and
// the response built from it. The origin is only called once, to fill the cache.
[MemoryDiagnoser]
public class FreshHitBenchmark : IDisposable
{
    private static readonly Uri RequestUri = new("https://example.com/resource");

    private OriginHandler? _origin;
    private HttpCachingDelegateHandler? _handler;
    private HttpMessageInvoker? _invoker;

    [Params(1024, 64 * 1024, 1024 * 1024)]
    public int BodySize { get; set; }

    [GlobalSetup]
    public async Task Setup()
    {
        var body = new byte[BodySize];
        for (var i = 0; i < body.Length; i++)
        {
            body[i] = (byte)(i * 31);
        }

        _origin = new OriginHandler(body);
        _handler = new HttpCachingDelegateHandler(_origin, new InMemoryHttpCacheStore());
        _invoker = new HttpMessageInvoker(_handler, disposeHandler: false);

        // Fill the cache
        using (var response = await SendAsync(_invoker).ConfigureAwait(false))
        {
            if (response.Headers.Age is not null)
                throw new InvalidOperationException("The first response must come from the origin");
        }

        using (var response = await SendAsync(_invoker).ConfigureAwait(false))
        {
            if (response.Headers.Age is null)
                throw new InvalidOperationException("The second response must come from the cache");
        }

        static async Task<HttpResponseMessage> SendAsync(HttpMessageInvoker invoker)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, RequestUri);
            return await invoker.SendAsync(request, CancellationToken.None).ConfigureAwait(false);
        }
    }

    [GlobalCleanup]
    public void Dispose()
    {
        _invoker?.Dispose();
        _handler?.Dispose();
        _origin?.Dispose();
    }

    [Benchmark]
    public async Task<long> FreshHit()
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, RequestUri);
        using var response = await _invoker!.SendAsync(request, CancellationToken.None).ConfigureAwait(false);
        return response.Content.Headers.ContentLength.GetValueOrDefault();
    }

    private sealed class OriginHandler(byte[] body) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var response = new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(body),
                RequestMessage = request,
            };

            response.Headers.CacheControl = new CacheControlHeaderValue { Public = true, MaxAge = TimeSpan.FromHours(1) };
            response.Headers.ETag = new EntityTagHeaderValue("\"v1\"");
            response.Headers.Date = DateTimeOffset.UtcNow;
            response.Headers.TryAddWithoutValidation("Server", "benchmark");
            response.Content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
            response.Content.Headers.LastModified = DateTimeOffset.UtcNow.AddDays(-1);
            return Task.FromResult(response);
        }
    }
}
