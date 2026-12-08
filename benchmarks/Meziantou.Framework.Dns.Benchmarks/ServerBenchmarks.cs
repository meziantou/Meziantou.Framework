using System.Net;
using BenchmarkDotNet.Attributes;
using Meziantou.Framework.DnsServer.Protocol;
using Meziantou.Framework.DnsServer.Protocol.Records;
using Meziantou.Framework.DnsServer.Protocol.Wire;

namespace Meziantou.Framework.Dns.Benchmarks;

/// <summary>Decodes queries and encodes responses with the wire format of the DNS server.</summary>
[MemoryDiagnoser]
public class ServerBenchmarks
{
    private byte[] _query = null!;
    private byte[] _response = null!;
    private DnsMessage _responseMessage = null!;

    [GlobalSetup]
    public void Setup()
    {
        _query = DnsMessageEncoder.EncodeResponse(CreateQuery());
        _responseMessage = CreateResponse();
        _response = DnsMessageEncoder.EncodeResponse(_responseMessage);
    }

    [Benchmark]
    public DnsMessage DecodeQuery() => DnsMessageEncoder.DecodeQuery(_query);

    [Benchmark]
    public DnsMessage DecodeResponse() => DnsMessageEncoder.DecodeQuery(_response);

    [Benchmark]
    public byte[] EncodeResponse() => DnsMessageEncoder.EncodeResponse(_responseMessage);

    internal static DnsMessage CreateQuery()
    {
        var message = new DnsMessage
        {
            Id = 0x1234,
            RecursionDesired = true,
            EdnsOptions = new DnsEdnsOptions { UdpPayloadSize = 1232 },
        };
        message.Questions.Add(new DnsQuestion("www.example.com", DnsQueryType.A));
        return message;
    }

    /// <summary>A response with a CNAME chain, A and AAAA records, and an MX record.</summary>
    internal static DnsMessage CreateResponse()
    {
        var message = new DnsMessage
        {
            Id = 0x1234,
            IsResponse = true,
            RecursionDesired = true,
            RecursionAvailable = true,
            EdnsOptions = new DnsEdnsOptions { UdpPayloadSize = 1232 },
        };
        message.Questions.Add(new DnsQuestion("www.example.com", DnsQueryType.A));
        message.Answers.Add(new DnsResourceRecord { Name = "www.example.com", Type = DnsQueryType.CNAME, TimeToLive = 300, Data = new DnsCnameRecordData { CanonicalName = "web.example.com" } });
        message.Answers.Add(new DnsResourceRecord { Name = "web.example.com", Type = DnsQueryType.CNAME, TimeToLive = 300, Data = new DnsCnameRecordData { CanonicalName = "edge.cdn.example.net" } });
        message.Answers.Add(new DnsResourceRecord { Name = "edge.cdn.example.net", Type = DnsQueryType.A, TimeToLive = 60, Data = new DnsARecordData { Address = IPAddress.Parse("192.0.2.1") } });
        message.Answers.Add(new DnsResourceRecord { Name = "edge.cdn.example.net", Type = DnsQueryType.A, TimeToLive = 60, Data = new DnsARecordData { Address = IPAddress.Parse("192.0.2.2") } });
        message.Answers.Add(new DnsResourceRecord { Name = "edge.cdn.example.net", Type = DnsQueryType.AAAA, TimeToLive = 60, Data = new DnsAaaaRecordData { Address = IPAddress.Parse("2001:db8::1") } });
        message.Answers.Add(new DnsResourceRecord { Name = "edge.cdn.example.net", Type = DnsQueryType.AAAA, TimeToLive = 60, Data = new DnsAaaaRecordData { Address = IPAddress.Parse("2001:db8::2") } });
        message.Authorities.Add(new DnsResourceRecord { Name = "example.com", Type = DnsQueryType.MX, TimeToLive = 3600, Data = new DnsMxRecordData { Preference = 10, Exchange = "mail.example.com" } });
        message.Authorities.Add(new DnsResourceRecord { Name = "example.com", Type = DnsQueryType.MX, TimeToLive = 3600, Data = new DnsMxRecordData { Preference = 20, Exchange = "backup-mail.example.org" } });
        return message;
    }
}
