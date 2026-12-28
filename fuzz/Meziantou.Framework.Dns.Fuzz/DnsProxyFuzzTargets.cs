using System.Net;
using Meziantou.DnsProxy;
using Meziantou.DnsProxy.Filtering;
using Meziantou.DnsProxy.Forwarding;
using Meziantou.DnsProxy.History;
using Meziantou.DnsProxy.Proxy;
using Meziantou.Framework.DnsServer.Handler;
using Meziantou.Framework.Fuzzing;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using ClientQuery = Meziantou.Framework.DnsClient.Query;
using ClientProtocol = Meziantou.Framework.DnsClient.Protocol;
using ClientRecords = Meziantou.Framework.DnsClient.Response.Records;
using ClientResponse = Meziantou.Framework.DnsClient.Response;
using ServerProtocol = Meziantou.Framework.DnsServer.Protocol;
using ServerRecords = Meziantou.Framework.DnsServer.Protocol.Records;
using ServerWire = Meziantou.Framework.DnsServer.Protocol.Wire;

namespace Meziantou.Framework.DnsFuzz;

/// <summary>
/// Targets of Meziantou.DnsProxy, which reads the answers of the upstream servers with Meziantou.Framework.DnsClient, whose
/// names are in presentation format, and answers its clients with Meziantou.Framework.DnsServer, whose names are the labels
/// joined with dots.
/// </summary>
public static class DnsProxyFuzzTargets
{
    /// <summary>
    /// The input is the answer of an upstream server. The proxy converts each record but the OPT record: the conversion fails
    /// only when a name has a label that holds a dot or a byte above 0x7F, which the server cannot represent. Otherwise, the
    /// server writes each name of the converted record with the bytes of the upstream name, and the conversion the proxy
    /// applies to the names of the questions gives the upstream name back. The other fields have the same value, octets of the
    /// text included. The request history lists
    /// the converted records up to its limits, and counts the others.
    /// </summary>
    [FuzzTarget("dns-proxy-records")]
    [FuzzSeedSource(nameof(DnsSeeds.GetProxySeeds), MemberType = typeof(DnsSeeds))]
    [FuzzDictionary(nameof(DnsSeeds.ProxyTokens), MemberType = typeof(DnsSeeds))]
    public static void Records(ReadOnlySpan<byte> data)
    {
        ClientResponse.DnsResponseMessage response;
        try
        {
            response = ClientProtocol.DnsMessageEncoder.DecodeResponse(data);
        }
        catch (DnsClient.DnsProtocolException)
        {
            return;
        }

        var serverRecords = new List<DnsServer.Protocol.DnsResourceRecord>();
        foreach (var record in response.Answers.Concat(response.Authorities).Concat(response.AdditionalRecords))
        {
            // The proxy does not forward them
            if (record is ClientRecords.DnsOptRecord or ClientRecords.DnsTsigRecord)
                continue;

            var clientNames = GetNames(record.Name, record);
            var isRepresentable = clientNames.TrueForAll(IsRepresentable);
            var isConverted = DnsRecordConverter.TryConvertToServerRecord(record, out var serverRecord);
            FuzzAssert.Equal(isRepresentable, isConverted, "The conversion must fail only for the names the server cannot represent");
            if (serverRecord is null)
                continue;

            serverRecords.Add(serverRecord);
            var serverNames = GetNames(serverRecord.Name, serverRecord.Data);
            FuzzAssert.Equal(string.Join('\n', clientNames.Select(FuzzText.Escape)), string.Join('\n', serverNames.Select(name => FuzzText.Escape(DnsNameConverter.ConvertToClientName(name)))), "The names of the converted record must convert back to the names of the upstream record");
            FuzzAssert.Equal(DnsRecordFormatter.Format(record, name => name, sortTypeBitMaps: false), DnsRecordFormatter.Format(serverRecord.Data, DnsNameConverter.ConvertToClientName, sortTypeBitMaps: false), "The converted record must have the data of the upstream record");
            for (var i = 0; i < clientNames.Count; i++)
            {
                FuzzAssert.Equal(Convert.ToHexString(WriteClientName(clientNames[i])), Convert.ToHexString(WriteServerName(serverNames[i])), "The server must write the bytes of the upstream name");
            }
        }

        var historyAnswers = RequestHistoryEntryBuilder.FormatAnswers(serverRecords);
        var listedCount = historyAnswers.Count;
        if (historyAnswers.Count > 0 && historyAnswers[^1].StartsWith("... (", StringComparison.Ordinal))
        {
            listedCount--;
            FuzzAssert.Equal(string.Create(CultureInfo.InvariantCulture, $"... ({serverRecords.Count - listedCount} more)"), historyAnswers[^1], "The history must count the answers it does not list");
        }
        else
        {
            FuzzAssert.Equal(serverRecords.Count, listedCount, "The history must list the answers of the response");
        }

        FuzzAssert.True(listedCount <= RequestHistoryEntryBuilder.MaxAnswerCount, "The history must limit the number of answers");
        FuzzAssert.True(historyAnswers.Sum(answer => answer.Length) <= RequestHistoryEntryBuilder.MaxAnswersLength + 32, "The history must limit the size of the answers");
        for (var i = 0; i < listedCount; i++)
        {
            var expected = $"{serverRecords[i].Name} {serverRecords[i].Type}";
            var answer = historyAnswers[i];

            // The answer that reaches the limit is cut, and is the last one
            var isExpected = answer.StartsWith(expected, StringComparison.Ordinal)
                || (i == listedCount - 1 && answer.EndsWith("...", StringComparison.Ordinal) && expected.StartsWith(answer[..^3], StringComparison.Ordinal));
            FuzzAssert.True(isExpected, "The history must list the name and the type of the record");
        }
    }

    /// <summary>
    /// The first byte is the length of the query, and the bytes after the query are the answer of the upstream server. The
    /// handler never throws, its response can be encoded, and it has the ID, the question and the RD and CD flags of the query.
    /// No name of the blocked domain is sent to the upstream, nor returned as an alias. The same query, answered from the cache,
    /// has the same records, whose TTL is not greater.
    /// </summary>
    [FuzzTarget("dns-proxy-handler")]
    [FuzzSeedSource(nameof(DnsSeeds.GetProxyHandlerSeeds), MemberType = typeof(DnsSeeds))]
    [FuzzDictionary(nameof(DnsSeeds.ProxyHandlerTokens), MemberType = typeof(DnsSeeds))]
    public static void Handler(byte queryLength, ReadOnlySpan<byte> data)
    {
        ServerProtocol.DnsMessage query;
        try
        {
            query = ServerWire.DnsMessageEncoder.DecodeQuery(data[..Math.Min(queryLength, data.Length)]);
        }
        catch (ServerProtocol.DnsProtocolException)
        {
            return;
        }

        var proxy = new InMemoryProxy(data[Math.Min(queryLength, data.Length)..].ToArray());
        var response = proxy.Handle(query);
        var responseRecords = FormatRecords(response);
        var isSentToUpstream = proxy.QueryCount > 0;

        FuzzAssert.Equal(query.Id, response.Id, "The response must have the ID of the query");
        FuzzAssert.Equal(query.RecursionDesired, response.RecursionDesired, "The response must have the RD flag of the query");
        FuzzAssert.Equal(query.CheckingDisabled, response.CheckingDisabled, "The response must have the CD flag of the query");
        FuzzAssert.True(query.Questions.SequenceEqual(response.Questions), "The response must have the questions of the query");
        AssertCanEncode(response);

        if (query.Questions.Any(question => IsBlocked(question.Name)))
        {
            FuzzAssert.False(isSentToUpstream, "A blocked name must not be sent to the upstream");
        }

        var aliases = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var record in response.Answers)
        {
            var alias = record.Data switch
            {
                ServerRecords.DnsCnameRecordData cname => cname.CanonicalName,
                ServerRecords.DnsSvcbRecordData svcb => svcb.TargetName,
                _ => "",
            };
            FuzzAssert.False(IsBlocked(alias), "The answer must not have an alias of a blocked name");
            if (alias is not ("" or "."))
            {
                aliases.Add(alias);
            }
        }

        FuzzAssert.True(aliases.Count <= DnsProxyHandler.MaxAliasCount, "The number of aliases of an answer must be limited");

        proxy.AdvanceTime();
        var timesToLive = GetRecords(response).Select(record => record.TimeToLive).ToArray();
        var secondResponse = proxy.Handle(query);
        AssertCanEncode(secondResponse);
        FuzzAssert.Equal(response.ResponseCode, secondResponse.ResponseCode, "The same query must have the same response code");
        FuzzAssert.Equal(responseRecords, FormatRecords(secondResponse), "The same query must have the same records");
        if (isSentToUpstream && proxy.QueryCount is 1)
        {
            foreach (var (first, second) in timesToLive.Zip(GetRecords(secondResponse).Select(record => record.TimeToLive)))
            {
                FuzzAssert.True(second <= first, "The TTL of a cached record must not be greater than the one of the upstream");
            }
        }
    }

    private static void AssertCanEncode(ServerProtocol.DnsMessage response)
    {
        try
        {
            _ = ServerWire.DnsMessageEncoder.EncodeResponse(response, ServerWire.DnsMessageEncoder.MaxMessageSize);
        }
        catch (ServerProtocol.DnsProtocolException ex)
        {
            throw new FuzzAssertionException("The server must encode the response of the handler", ex);
        }
    }

    private static bool IsBlocked(string name)
    {
        name = name.TrimEnd('.');
        return name.Equals(InMemoryProxy.BlockedDomain, StringComparison.OrdinalIgnoreCase) || name.EndsWith("." + InMemoryProxy.BlockedDomain, StringComparison.OrdinalIgnoreCase);
    }

    private static IEnumerable<ServerProtocol.DnsResourceRecord> GetRecords(ServerProtocol.DnsMessage message) => message.Answers.Concat(message.Authorities).Concat(message.AdditionalRecords);

    private static string FormatRecords(ServerProtocol.DnsMessage message)
    {
        return string.Join('\n', GetRecords(message).Select(record => $"{FuzzText.Escape(record.Name)} {record.Type} {record.Class} {DnsRecordFormatter.Format(record.Data, name => FuzzText.Escape(name), sortTypeBitMaps: false)}"));
    }

    /// <summary>Returns the owner name and the names held by the data of a record, in the order the record formatter lists them.</summary>
    private static List<string> GetNames(string ownerName, object? data)
    {
        var names = new List<string> { ownerName };
        _ = DnsRecordFormatter.Format(data, name =>
        {
            names.Add(name);
            return name;
        }, sortTypeBitMaps: false);
        return names;
    }

    private static bool IsRepresentable(string name)
    {
        Span<byte> label = stackalloc byte[ClientProtocol.DnsName.MaxLabelLength];
        foreach (var text in ClientProtocol.DnsName.EnumerateLabels(name))
        {
            var length = ClientProtocol.DnsName.DecodeLabel(text, label);
            if (label[..length].Contains((byte)'.') || !Ascii.IsValid(label[..length]))
                return false;
        }

        return true;
    }

    private static byte[] WriteClientName(string name)
    {
        using var writer = new ClientProtocol.DnsWireWriter();
        writer.WriteDomainName(name);
        return writer.ToArray();
    }

    private static byte[] WriteServerName(string name)
    {
        var writer = new ServerWire.DnsWireWriter();
        try
        {
            writer.WriteDomainName(name);
            return writer.ToArray();
        }
        catch (DnsServer.Protocol.DnsProtocolException ex)
        {
            throw new FuzzAssertionException("The server must write the converted names", ex);
        }
        finally
        {
            writer.Dispose();
        }
    }

    /// <summary>The handler of the proxy, with an upstream and a clock in memory, that answers every query with the same message.</summary>
    private sealed class InMemoryProxy : TimeProvider, IUpstreamDnsClient, IUpstreamDnsClientProvider
    {
        public const string BlockedDomain = "blocked.example";

        private static readonly IOptions<DnsProxyOptions> Options = Microsoft.Extensions.Options.Options.Create(new DnsProxyOptions
        {
            MaxDnsQueriesPerClientPerMinute = 0,
            DiagnosticsHistoryCapacity = 1,
            BlockListCacheFolderPath = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName()),
            Filters = [new FilterListOption { Url = "https://filters.example/list.txt", Format = "AdBlock" }],
            CustomRecords =
            [
                new CustomDnsRecordOption { Domain = "custom.example", Type = "A", Value = "192.0.2.1" },
                new CustomDnsRecordOption { Domain = "custom.example", Type = "TXT", Value = "text" },
            ],
        });

        private static readonly FilterEngineProvider FilterEngineProvider = CreateFilterEngineProvider();
        private static readonly CustomDnsRecordProvider CustomRecords = new(Options, NullLogger<CustomDnsRecordProvider>.Instance);
        private static readonly ClientRateLimiter RateLimiter = new(Options);
        private static readonly ClientAccessPolicy AccessPolicy = new(Options);
        private static readonly IPEndPoint Client = new(IPAddress.Loopback, 12345);

        private readonly byte[] _answer;
        private readonly DnsProxyHandler _handler;
        private DateTimeOffset _utcNow = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

        public InMemoryProxy(byte[] answer)
        {
            _answer = answer;
            _handler = new DnsProxyHandler(
                FilterEngineProvider,
                new FilteringPauseState(this),
                CustomRecords,
                this,
                new DnsResponseCache(Options, this),
                RateLimiter,
                AccessPolicy,
                new RequestHistoryStore(Options),
                Options,
                this,
                NullLogger<DnsProxyHandler>.Instance);
        }

        public string DisplayName => "In memory";

        public int QueryCount { get; private set; }

        public override DateTimeOffset GetUtcNow() => _utcNow;

        public void AdvanceTime() => _utcNow += TimeSpan.FromSeconds(1);

        public ServerProtocol.DnsMessage Handle(ServerProtocol.DnsMessage query)
            => _handler.HandleAsync(new DnsRequestContext(query, DnsServerProtocol.Tcp, Client), CancellationToken.None).AsTask().GetAwaiter().GetResult();

        public IReadOnlyList<IUpstreamDnsClient> GetUpstreams() => [this];

        public Task<ClientResponse.DnsResponseMessage> SendAsync(ClientQuery.DnsQueryMessage query, CancellationToken cancellationToken)
        {
            QueryCount++;
            return Task.FromResult(ClientProtocol.DnsMessageEncoder.DecodeResponse(_answer));
        }

        private static FilterEngineProvider CreateFilterEngineProvider()
        {
            using var httpClientFactory = new FilterListHttpClientFactory();
            var provider = new FilterEngineProvider(httpClientFactory, Options, NullLogger<FilterEngineProvider>.Instance);
            provider.RefreshAsync(CancellationToken.None).GetAwaiter().GetResult();
            Directory.Delete(Options.Value.BlockListCacheFolderPath, recursive: true);
            return provider;
        }

        private sealed class FilterListHttpClientFactory : HttpMessageHandler, IHttpClientFactory
        {
            public HttpClient CreateClient(string name) => new(this, disposeHandler: false);

            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
                => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent($"||{BlockedDomain}^") });
        }
    }
}
