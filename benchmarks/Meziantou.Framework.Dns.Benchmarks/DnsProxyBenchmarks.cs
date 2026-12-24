using System.Globalization;
using System.Net;
using BenchmarkDotNet.Attributes;
using Meziantou.DnsProxy;
using Meziantou.DnsProxy.Filtering;
using Meziantou.DnsProxy.Forwarding;
using Meziantou.DnsProxy.History;
using Meziantou.DnsProxy.Proxy;
using Meziantou.Framework.DnsClient.Protocol;
using Meziantou.Framework.DnsClient.Query;
using Meziantou.Framework.DnsClient.Response;
using Meziantou.Framework.DnsServer.Handler;
using Meziantou.Framework.DnsServer.Protocol;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Meziantou.Framework.Dns.Benchmarks;

/// <summary>Handles a query whose response has 6 answers with the DNS proxy, without the network.</summary>
[MemoryDiagnoser]
#pragma warning disable CA1001 // BenchmarkDotNet calls Cleanup, which disposes the field
public class DnsProxyBenchmarks
#pragma warning restore CA1001
{
    private IOptions<DnsProxyOptions> _options = null!;
    private DnsRequestContext[] _distinctContexts = null!;
    private DnsProxyHandler _distinctHandler = null!;
    private int _index;
    private DnsRequestContext _context = null!;
    private ClientRateLimiter _rateLimiter = null!;
    private DnsProxyHandler _cacheHitHandler = null!;
    private DnsProxyHandler _forwardHandler = null!;

    /// <summary>The number of requests the history holds. The default value of the proxy is 10,000.</summary>
    [Params(1, 10_000)]
    public int HistoryCapacity { get; set; }

    [GlobalSetup]
    public async Task Setup()
    {
        _options = Options.Create(new DnsProxyOptions { MaxDnsQueriesPerClientPerMinute = 0, DiagnosticsHistoryCapacity = HistoryCapacity });
        _rateLimiter = new ClientRateLimiter(_options);
        _context = new DnsRequestContext(ServerBenchmarks.CreateQuery(), DnsServerProtocol.Udp, new IPEndPoint(IPAddress.Loopback, 12345));

        // The time does not change, so the response stored by the first query never expires
        _cacheHitHandler = CreateHandler(new SteppingTimeProvider(TimeSpan.Zero));
        _ = await _cacheHitHandler.HandleAsync(_context, CancellationToken.None).ConfigureAwait(false);

        // The responses expire after 1 minute, so the response stored by a query is expired when the next one is handled
        _forwardHandler = CreateHandler(new SteppingTimeProvider(TimeSpan.FromMinutes(2)));

        // Twice as many names as the cache can hold, so a response is evicted before its name is queried again
        _distinctHandler = CreateHandler(new SteppingTimeProvider(TimeSpan.FromTicks(1)));
        _distinctContexts = new DnsRequestContext[20_000];
        for (var i = 0; i < _distinctContexts.Length; i++)
        {
            var query = ServerBenchmarks.CreateQuery();
            query.Questions[0] = new DnsQuestion(string.Create(CultureInfo.InvariantCulture, $"www{i}.example.com"), DnsServer.Protocol.DnsQueryType.A);
            _distinctContexts[i] = new DnsRequestContext(query, DnsServerProtocol.Udp, new IPEndPoint(IPAddress.Loopback, 12345));
        }
    }

    [GlobalCleanup]
    public void Cleanup() => _rateLimiter.Dispose();

    [Benchmark]
    public ValueTask<DnsMessage> CacheHit() => _cacheHitHandler.HandleAsync(_context, CancellationToken.None);

    /// <summary>Includes the decoding of the response of the upstream server.</summary>
    [Benchmark]
    public ValueTask<DnsMessage> Forward() => _forwardHandler.HandleAsync(_context, CancellationToken.None);

    /// <summary>The cache is full, and the queries are for names it does not hold.</summary>
    [Benchmark]
    public ValueTask<DnsMessage> ForwardDistinctNames()
    {
        _index = (_index + 1) % _distinctContexts.Length;
        return _distinctHandler.HandleAsync(_distinctContexts[_index], CancellationToken.None);
    }

    private DnsProxyHandler CreateHandler(TimeProvider timeProvider)
    {
        return new DnsProxyHandler(
            new FilterEngineProvider(new UnusedHttpClientFactory(), _options, NullLogger<FilterEngineProvider>.Instance),
            new FilteringPauseState(timeProvider),
            new CustomDnsRecordProvider(_options, NullLogger<CustomDnsRecordProvider>.Instance),
            new InMemoryUpstream(),
            new DnsResponseCache(_options, timeProvider),
            _rateLimiter,
            new ClientAccessPolicy(_options, NullLogger<ClientAccessPolicy>.Instance),
            new RequestHistoryStore(_options),
            _options,
            timeProvider,
            NullLogger<DnsProxyHandler>.Instance);
    }

    private sealed class InMemoryUpstream : IUpstreamDnsClient, IUpstreamDnsClientProvider
    {
        private readonly byte[] _response = DnsServer.Protocol.Wire.DnsMessageEncoder.EncodeResponse(ServerBenchmarks.CreateResponse());
        private readonly IUpstreamDnsClient[] _upstreams;

        public InMemoryUpstream()
        {
            _upstreams = [this];
        }

        public string DisplayName => "In memory";

        public IReadOnlyList<IUpstreamDnsClient> GetUpstreams() => _upstreams;

        public Task<DnsResponseMessage> SendAsync(DnsQueryMessage query, CancellationToken cancellationToken) => Task.FromResult(DnsMessageEncoder.DecodeResponse(_response));
    }

    private sealed class SteppingTimeProvider(TimeSpan step) : TimeProvider
    {
        private DateTimeOffset _utcNow = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow()
        {
            _utcNow += step;
            return _utcNow;
        }
    }

    private sealed class UnusedHttpClientFactory : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => throw new NotSupportedException();
    }
}
