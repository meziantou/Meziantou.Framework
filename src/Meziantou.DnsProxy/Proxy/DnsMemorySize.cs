using Meziantou.Framework.DnsServer.Protocol;
using Meziantou.Framework.DnsServer.Protocol.Records;

namespace Meziantou.DnsProxy.Proxy;

/// <summary>Estimates the memory an answer takes, to bound the size of the cache.</summary>
internal static class DnsMemorySize
{
    private const long EntrySize = 512;

    /// <summary>The objects of a record: the record, its data, and the objects of a fixed size the data can hold.</summary>
    private const long RecordSize = 192;

    /// <summary>The header of an array or of a string, and the reference to it.</summary>
    private const long ObjectSize = 32;

    public static long Estimate(DnsMessage message, IReadOnlyList<string> historyAnswers)
    {
        var size = EntrySize + EstimateRecords(message.Answers) + EstimateRecords(message.Authorities) + EstimateRecords(message.AdditionalRecords);
        foreach (var answer in historyAnswers)
        {
            size += EstimateText(answer);
        }

        return size;
    }

    private static long EstimateRecords(IList<DnsResourceRecord> records)
    {
        var size = 0L;
        foreach (var record in records)
        {
            size += RecordSize + EstimateText(record.Name) + EstimateData(record.Data);
        }

        return size;
    }

    private static long EstimateData(DnsResourceRecordData? data)
    {
        return data switch
        {
            DnsCnameRecordData cname => EstimateText(cname.CanonicalName),
            DnsDnameRecordData dname => EstimateText(dname.Target),
            DnsNsRecordData ns => EstimateText(ns.NameServer),
            DnsPtrRecordData ptr => EstimateText(ptr.DomainName),
            DnsMxRecordData mx => EstimateText(mx.Exchange),
            DnsSrvRecordData srv => EstimateText(srv.Target),
            DnsSoaRecordData soa => EstimateText(soa.PrimaryNameServer) + EstimateText(soa.ResponsibleMailbox),
            DnsRpRecordData rp => EstimateText(rp.Mailbox) + EstimateText(rp.TxtDomainName),
            DnsTxtRecordData txt => txt.TextBytes.Sum(EstimateOctetText),
            DnsHinfoRecordData hinfo => EstimateOctetText(hinfo.CpuBytes) + EstimateOctetText(hinfo.OsBytes),
            DnsNaptrRecordData naptr => EstimateOctetText(naptr.FlagsBytes) + EstimateOctetText(naptr.ServicesBytes) + EstimateOctetText(naptr.RegexpBytes) + EstimateText(naptr.Replacement),
            DnsCaaRecordData caa => EstimateOctetText(caa.TagBytes) + EstimateOctetText(caa.ValueBytes),
            DnsUriRecordData uri => EstimateOctetText(uri.TargetBytes),
            DnsDnskeyRecordData dnskey => EstimateBytes(dnskey.PublicKey),
            DnsDsRecordData ds => EstimateBytes(ds.Digest),
            DnsRrsigRecordData rrsig => EstimateText(rrsig.SignerName) + EstimateBytes(rrsig.Signature),
            DnsNsecRecordData nsec => EstimateText(nsec.NextDomainName) + EstimateTypes(nsec.TypeBitMaps),
            DnsNsec3RecordData nsec3 => EstimateBytes(nsec3.Salt) + EstimateBytes(nsec3.NextHashedOwnerName) + EstimateTypes(nsec3.TypeBitMaps),
            DnsNsec3ParamRecordData nsec3Param => EstimateBytes(nsec3Param.Salt),
            DnsTlsaRecordData tlsa => EstimateBytes(tlsa.CertificateAssociationData),
            DnsSshfpRecordData sshfp => EstimateBytes(sshfp.Fingerprint),
            DnsSvcbRecordData svcb => EstimateText(svcb.TargetName) + svcb.Parameters.Sum(parameter => (2 * ObjectSize) + EstimateBytes(parameter.Value)),
            DnsOptRecordData opt => opt.Options.Sum(option => (2 * ObjectSize) + EstimateBytes(option.Data)),
            DnsUnknownRecordData unknown => EstimateBytes(unknown.Data),
            _ => 0,
        };
    }

    private static long EstimateText(string text) => ObjectSize + (2L * text.Length);

    /// <summary>The record keeps the octets of the text, and can keep the text itself once it is read.</summary>
    private static long EstimateOctetText(ReadOnlyMemory<byte> octets) => (2 * ObjectSize) + (3L * octets.Length);

    private static long EstimateBytes(ReadOnlyMemory<byte> bytes) => ObjectSize + bytes.Length;

    private static long EstimateTypes(IReadOnlyList<DnsQueryType> types) => ObjectSize + (sizeof(DnsQueryType) * (long)types.Count);
}
