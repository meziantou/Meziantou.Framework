using System.Diagnostics.CodeAnalysis;
using Meziantou.Framework.DnsClient.Response;
using Meziantou.Framework.DnsClient.Response.Records;
using Meziantou.Framework.DnsServer.Protocol;
using Meziantou.Framework.DnsServer.Protocol.Records;

namespace Meziantou.DnsProxy.Proxy;

/// <summary>Converts the records of an upstream response (DnsClient) to the records the proxy answers with (DnsServer).</summary>
internal static class DnsRecordConverter
{
    /// <summary>Converts a record, and the domain names it holds, which are in presentation format (see <see cref="DnsNameConverter"/>).</summary>
    /// <returns><see langword="false"/> when one of the names has a label that DnsServer cannot represent.</returns>
    public static bool TryConvertToServerRecord(DnsRecord record, [NotNullWhen(true)] out DnsResourceRecord? result)
    {
        var isValid = true;
        var name = ConvertName(record.Name, ref isValid);
        var data = ConvertRecordData(record, ref isValid);
        if (!isValid)
        {
            result = null;
            return false;
        }

        result = new DnsResourceRecord
        {
            Name = name,
            Type = (DnsQueryType)record.RecordType,
            Class = (DnsQueryClass)record.RecordClass,
            TimeToLive = record.TimeToLive,
            Data = data,
        };
        return true;
    }

    private static string ConvertName(string name, ref bool isValid)
    {
        if (DnsNameConverter.TryConvertToServerName(name, out var result))
            return result;

        isValid = false;
        return name;
    }

    private static DnsResourceRecordData? ConvertRecordData(DnsRecord record, ref bool isValid)
    {
        return record switch
        {
            DnsARecord a => new DnsARecordData { Address = a.Address },
            DnsAaaaRecord aaaa => new DnsAaaaRecordData { Address = aaaa.Address },
            DnsCnameRecord cname => new DnsCnameRecordData { CanonicalName = ConvertName(cname.CanonicalName, ref isValid) },
            DnsMxRecord mx => new DnsMxRecordData { Preference = mx.Preference, Exchange = ConvertName(mx.Exchange, ref isValid) },
            DnsNsRecord ns => new DnsNsRecordData { NameServer = ConvertName(ns.NameServer, ref isValid) },
            DnsPtrRecord ptr => new DnsPtrRecordData { DomainName = ConvertName(ptr.DomainName, ref isValid) },
            DnsSoaRecord soa => new DnsSoaRecordData
            {
                PrimaryNameServer = ConvertName(soa.PrimaryNameServer, ref isValid),
                ResponsibleMailbox = ConvertName(soa.ResponsibleMailbox, ref isValid),
                Serial = soa.Serial,
                Refresh = soa.Refresh,
                Retry = soa.Retry,
                Expire = soa.Expire,
                Minimum = soa.Minimum,
            },
            DnsTxtRecord txt => new DnsTxtRecordData { TextBytes = txt.TextBytes },
            DnsSrvRecord srv => new DnsSrvRecordData { Priority = srv.Priority, Weight = srv.Weight, Port = srv.Port, Target = ConvertName(srv.Target, ref isValid) },
            DnsNaptrRecord naptr => new DnsNaptrRecordData
            {
                Order = naptr.Order,
                Preference = naptr.Preference,
                FlagsBytes = naptr.FlagsBytes,
                ServicesBytes = naptr.ServicesBytes,
                RegexpBytes = naptr.RegexpBytes,
                Replacement = ConvertName(naptr.Replacement, ref isValid),
            },
            DnsCaaRecord caa => new DnsCaaRecordData { Flags = caa.Flags, TagBytes = caa.TagBytes, ValueBytes = caa.ValueBytes },
            DnsDnskeyRecord dnskey => new DnsDnskeyRecordData { Flags = dnskey.Flags, Protocol = dnskey.Protocol, Algorithm = dnskey.Algorithm, PublicKey = dnskey.PublicKey },
            DnsDsRecord ds => new DnsDsRecordData { KeyTag = ds.KeyTag, Algorithm = ds.Algorithm, DigestType = ds.DigestType, Digest = ds.Digest },
            DnsRrsigRecord rrsig => new DnsRrsigRecordData
            {
                TypeCovered = (DnsQueryType)rrsig.TypeCovered,
                Algorithm = rrsig.Algorithm,
                Labels = rrsig.Labels,
                OriginalTtl = rrsig.OriginalTtl,
                SignatureExpiration = rrsig.SignatureExpiration,
                SignatureInception = rrsig.SignatureInception,
                KeyTag = rrsig.KeyTag,
                SignerName = ConvertName(rrsig.SignerName, ref isValid),
                Signature = rrsig.Signature,
            },
            DnsNsecRecord nsec => new DnsNsecRecordData { NextDomainName = ConvertName(nsec.NextDomainName, ref isValid), TypeBitMaps = nsec.TypeBitMaps.Select(t => (DnsQueryType)t).ToArray() },
            DnsNsec3Record nsec3 => new DnsNsec3RecordData
            {
                HashAlgorithm = nsec3.HashAlgorithm,
                Flags = nsec3.Flags,
                Iterations = nsec3.Iterations,
                Salt = nsec3.Salt,
                NextHashedOwnerName = nsec3.NextHashedOwnerName,
                TypeBitMaps = nsec3.TypeBitMaps.Select(t => (DnsQueryType)t).ToArray(),
            },
            DnsNsec3ParamRecord nsec3Param => new DnsNsec3ParamRecordData
            {
                HashAlgorithm = nsec3Param.HashAlgorithm,
                Flags = nsec3Param.Flags,
                Iterations = nsec3Param.Iterations,
                Salt = nsec3Param.Salt,
            },
            DnsTlsaRecord tlsa => new DnsTlsaRecordData
            {
                CertificateUsage = tlsa.CertificateUsage,
                Selector = tlsa.Selector,
                MatchingType = tlsa.MatchingType,
                CertificateAssociationData = tlsa.CertificateAssociationData,
            },
            DnsSshfpRecord sshfp => new DnsSshfpRecordData { Algorithm = sshfp.Algorithm, FingerprintType = sshfp.FingerprintType, Fingerprint = sshfp.Fingerprint },
            DnsSvcbRecord svcb => new DnsSvcbRecordData
            {
                Priority = svcb.Priority,
                TargetName = ConvertName(svcb.TargetName, ref isValid),
                Parameters = svcb.Parameters.Select(p => new Meziantou.Framework.DnsServer.Protocol.Records.DnsSvcParam { Key = p.Key, Value = p.Value }).ToArray(),
            },
            DnsLocRecord loc => new DnsLocRecordData
            {
                Version = loc.Version,
                Size = loc.Size,
                HorizontalPrecision = loc.HorizontalPrecision,
                VerticalPrecision = loc.VerticalPrecision,
                Latitude = loc.Latitude,
                Longitude = loc.Longitude,
                Altitude = loc.Altitude,
            },
            DnsHinfoRecord hinfo => new DnsHinfoRecordData { CpuBytes = hinfo.CpuBytes, OsBytes = hinfo.OsBytes },
            DnsRpRecord rp => new DnsRpRecordData { Mailbox = ConvertName(rp.Mailbox, ref isValid), TxtDomainName = ConvertName(rp.TxtDomainName, ref isValid) },
            DnsDnameRecord dname => new DnsDnameRecordData { Target = ConvertName(dname.Target, ref isValid) },
            DnsOptRecord opt => new DnsOptRecordData
            {
                Options = opt.Options.Select(o => new Meziantou.Framework.DnsServer.Protocol.Records.DnsEdnsOption { Code = o.Code, Data = o.Data }).ToArray(),
            },
            DnsUriRecord uri => new DnsUriRecordData { Priority = uri.Priority, Weight = uri.Weight, TargetBytes = uri.TargetBytes },
            DnsUnknownRecord unknown => new DnsUnknownRecordData { Data = unknown.Data },
            _ => null,
        };
    }
}
