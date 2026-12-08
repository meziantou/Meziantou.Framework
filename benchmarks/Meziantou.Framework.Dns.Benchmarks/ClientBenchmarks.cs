using BenchmarkDotNet.Attributes;
using Meziantou.Framework.DnsClient;
using Meziantou.Framework.DnsClient.Protocol;
using Meziantou.Framework.DnsClient.Query;
using Meziantou.Framework.DnsClient.Response;

namespace Meziantou.Framework.Dns.Benchmarks;

/// <summary>Encodes queries and decodes responses with the wire format of the DNS client.</summary>
[MemoryDiagnoser]
public class ClientBenchmarks
{
    private DnsQueryMessage _query = null!;
    private byte[] _response = null!;

    [GlobalSetup]
    public void Setup()
    {
        _query = new DnsQueryMessage { Id = 0x1234 };
        _query.Questions.Add(new DnsQuestion("www.example.com", DnsQueryType.A));

        // The server encoder compresses the names, as real servers do
        _response = DnsServer.Protocol.Wire.DnsMessageEncoder.EncodeResponse(ServerBenchmarks.CreateResponse());
    }

    [Benchmark]
    public byte[] EncodeQuery() => DnsMessageEncoder.EncodeQuery(_query, out _);

    [Benchmark]
    public DnsResponseMessage DecodeResponse() => DnsMessageEncoder.DecodeResponse(_response);
}
