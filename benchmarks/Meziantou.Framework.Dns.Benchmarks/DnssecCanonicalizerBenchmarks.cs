using System.Net;
using BenchmarkDotNet.Attributes;
using Meziantou.Framework.DnsClient.Internal;
using Meziantou.Framework.DnsClient.Query;
using Meziantou.Framework.DnsClient.Response;
using Meziantou.Framework.DnsClient.Response.Records;

namespace Meziantou.Framework.Dns.Benchmarks;

/// <summary>Builds the data a DNSSEC signature covers, and the digest of a key that a DS record holds.</summary>
[MemoryDiagnoser]
public class DnssecCanonicalizerBenchmarks
{
    private DnsRecord[] _rrset = null!;
    private DnsRrsigRecord _signature = null!;
    private DnsDnskeyRecord _key = null!;

    [GlobalSetup]
    public void Setup()
    {
        // Not in canonical order, so that the records are sorted
        _rrset = [CreateARecord(3), CreateARecord(1), CreateARecord(4), CreateARecord(2)];
        _signature = new DnsRrsigRecord
        {
            Name = "www.example.com",
            RecordType = DnsQueryType.RRSIG,
            RecordClass = DnsQueryClass.IN,
            TypeCovered = DnsQueryType.A,
            Algorithm = 13,
            Labels = 3,
            OriginalTtl = 300,
            SignatureExpiration = 1_800_000_000,
            SignatureInception = 1_790_000_000,
            KeyTag = 12345,
            SignerName = "example.com",
            Signature = new byte[64],
        };

        // The size of a 2048-bit RSA key, with the RDATA as received
        var publicKey = new byte[260];
        for (var i = 0; i < publicKey.Length; i++)
        {
            publicKey[i] = (byte)(i * 31);
        }

        _key = new DnsDnskeyRecord
        {
            Name = "example.com",
            RecordType = DnsQueryType.DNSKEY,
            RecordClass = DnsQueryClass.IN,
            Flags = 257,
            Protocol = 3,
            Algorithm = 8,
            PublicKey = publicKey,
            RawData = [1, 1, 3, 8, .. publicKey],
        };
    }

    [Benchmark]
    public byte[] GetSignedData() => DnssecCanonicalizer.GetSignedData(_rrset, _signature);

    [Benchmark]
    public byte[] ComputeDigest() => DnssecCanonicalizer.ComputeDigest("example.com", _key, digestType: 2);

    private static DnsARecord CreateARecord(byte lastByte)
    {
        return new DnsARecord
        {
            Name = "www.example.com",
            RecordType = DnsQueryType.A,
            RecordClass = DnsQueryClass.IN,
            TimeToLive = 300,
            DataLength = 4,
            RawData = [192, 0, 2, lastByte],
            Address = new IPAddress([192, 0, 2, lastByte]),
        };
    }
}
