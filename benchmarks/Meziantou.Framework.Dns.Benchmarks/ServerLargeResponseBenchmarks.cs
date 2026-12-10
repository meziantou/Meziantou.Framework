using System.Net;
using BenchmarkDotNet.Attributes;
using Meziantou.Framework.DnsServer.Protocol;
using Meziantou.Framework.DnsServer.Protocol.Records;
using Meziantou.Framework.DnsServer.Protocol.Wire;

namespace Meziantou.Framework.Dns.Benchmarks;

/// <summary>Encodes a large response, with many distinct names sharing a few suffixes, as in a zone listing.</summary>
[MemoryDiagnoser]
public class ServerLargeResponseBenchmarks
{
    private DnsMessage _message = null!;

    [Params(32, 256)]
    public int RecordCount { get; set; }

    [GlobalSetup]
    public void Setup() => _message = CreateResponse(RecordCount);

    [Benchmark]
    public byte[] EncodeResponse() => DnsMessageEncoder.EncodeResponse(_message);

    /// <summary>
    /// A response with A records for hosts spread over 8 subdomains, CNAME records pointing to the next host, and NS
    /// and MX records in the authority section.
    /// </summary>
    internal static DnsMessage CreateResponse(int recordCount)
    {
        var message = new DnsMessage
        {
            Id = 0x1234,
            IsResponse = true,
            IsAuthoritative = true,
            EdnsOptions = new DnsEdnsOptions { UdpPayloadSize = 1232 },
        };
        message.Questions.Add(new DnsQuestion("example.com", DnsQueryType.ANY));
        for (var i = 0; i < recordCount; i++)
        {
            var name = $"host{i}.dept{i % 8}.example.com";
            if (i % 4 is 3)
            {
                message.Answers.Add(new DnsResourceRecord { Name = name, Type = DnsQueryType.CNAME, TimeToLive = 300, Data = new DnsCnameRecordData { CanonicalName = $"host{i + 1}.dept{(i + 1) % 8}.example.com" } });
            }
            else
            {
                message.Answers.Add(new DnsResourceRecord { Name = name, Type = DnsQueryType.A, TimeToLive = 300, Data = new DnsARecordData { Address = new IPAddress([192, 0, 2, (byte)i]) } });
            }
        }

        message.Authorities.Add(new DnsResourceRecord { Name = "example.com", Type = DnsQueryType.NS, TimeToLive = 3600, Data = new DnsNsRecordData { NameServer = "ns1.example.com" } });
        message.Authorities.Add(new DnsResourceRecord { Name = "example.com", Type = DnsQueryType.NS, TimeToLive = 3600, Data = new DnsNsRecordData { NameServer = "ns2.example.net" } });
        message.Authorities.Add(new DnsResourceRecord { Name = "example.com", Type = DnsQueryType.MX, TimeToLive = 3600, Data = new DnsMxRecordData { Preference = 10, Exchange = "mail.example.com" } });
        return message;
    }
}
