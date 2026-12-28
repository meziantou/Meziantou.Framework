using System.Buffers.Binary;
using System.Net;
using Meziantou.Framework.DnsServer.Protocol;
using Meziantou.Framework.DnsServer.Protocol.Records;
using Meziantou.Framework.DnsServer.Protocol.Wire;
using DnsResponseCode = Meziantou.Framework.DnsServer.Protocol.DnsResponseCode;

namespace Meziantou.Framework.DnsServer.Tests;

public sealed class DnsMessageEncoderTests
{
    [Fact]
    public void RoundTrip_SimpleQuery()
    {
        var query = CreateSimpleQuery("example.com", DnsQueryType.A);
        var bytes = DnsMessageEncoder.EncodeResponse(query);
        var decoded = DnsMessageEncoder.DecodeQuery(bytes);

        Assert.Equal(query.Id, decoded.Id);
        Assert.Single(decoded.Questions);
        Assert.Equal("example.com", decoded.Questions[0].Name);
        Assert.Equal(DnsQueryType.A, decoded.Questions[0].Type);
        Assert.Equal(DnsQueryClass.IN, decoded.Questions[0].QueryClass);
    }

    [Fact]
    public void RoundTrip_HeaderFlags()
    {
        var message = new DnsMessage
        {
            Id = 0x1234,
            IsResponse = true,
            OpCode = DnsOpCode.Query,
            IsAuthoritative = true,
            IsTruncated = false,
            RecursionDesired = true,
            RecursionAvailable = true,
            AuthenticatedData = true,
            CheckingDisabled = false,
            ResponseCode = DnsResponseCode.NoError,
        };
        message.Questions.Add(new DnsQuestion("test.example.com", DnsQueryType.A));

        var bytes = DnsMessageEncoder.EncodeResponse(message);
        var decoded = DnsMessageEncoder.DecodeQuery(bytes);

        Assert.Equal(0x1234, decoded.Id);
        Assert.True(decoded.IsResponse);
        Assert.Equal(DnsOpCode.Query, decoded.OpCode);
        Assert.True(decoded.IsAuthoritative);
        Assert.False(decoded.IsTruncated);
        Assert.True(decoded.RecursionDesired);
        Assert.True(decoded.RecursionAvailable);
        Assert.True(decoded.AuthenticatedData);
        Assert.False(decoded.CheckingDisabled);
        Assert.Equal(DnsResponseCode.NoError, decoded.ResponseCode);
    }

    [Fact]
    public void RoundTrip_ARecord()
    {
        var response = CreateResponseWithAnswer(
            "example.com",
            DnsQueryType.A,
            new DnsARecordData { Address = IPAddress.Parse("192.168.1.1") });

        var bytes = DnsMessageEncoder.EncodeResponse(response);
        var decoded = DnsMessageEncoder.DecodeQuery(bytes);

        Assert.Single(decoded.Answers);
        var record = decoded.Answers[0];
        Assert.Equal("example.com", record.Name);
        Assert.Equal(DnsQueryType.A, record.Type);
        Assert.Equal(DnsQueryClass.IN, record.Class);
        Assert.Equal(300u, record.TimeToLive);

        var data = Assert.IsType<DnsARecordData>(record.Data);
        Assert.Equal(IPAddress.Parse("192.168.1.1"), data.Address);
    }

    [Fact]
    public void RoundTrip_AaaaRecord()
    {
        var response = CreateResponseWithAnswer(
            "example.com",
            DnsQueryType.AAAA,
            new DnsAaaaRecordData { Address = IPAddress.Parse("2001:db8::1") });

        var bytes = DnsMessageEncoder.EncodeResponse(response);
        var decoded = DnsMessageEncoder.DecodeQuery(bytes);

        var data = Assert.IsType<DnsAaaaRecordData>(Assert.Single(decoded.Answers).Data);
        Assert.Equal(IPAddress.Parse("2001:db8::1"), data.Address);
    }

    [Fact]
    public void RoundTrip_CnameRecord()
    {
        var response = CreateResponseWithAnswer(
            "www.example.com",
            DnsQueryType.CNAME,
            new DnsCnameRecordData { CanonicalName = "example.com" });

        var bytes = DnsMessageEncoder.EncodeResponse(response);
        var decoded = DnsMessageEncoder.DecodeQuery(bytes);

        var data = Assert.IsType<DnsCnameRecordData>(Assert.Single(decoded.Answers).Data);
        Assert.Equal("example.com", data.CanonicalName);
    }

    [Fact]
    public void RoundTrip_MxRecord()
    {
        var response = CreateResponseWithAnswer(
            "example.com",
            DnsQueryType.MX,
            new DnsMxRecordData { Preference = 10, Exchange = "mail.example.com" });

        var bytes = DnsMessageEncoder.EncodeResponse(response);
        var decoded = DnsMessageEncoder.DecodeQuery(bytes);

        var data = Assert.IsType<DnsMxRecordData>(Assert.Single(decoded.Answers).Data);
        Assert.Equal(10, data.Preference);
        Assert.Equal("mail.example.com", data.Exchange);
    }

    [Fact]
    public void RoundTrip_NsRecord()
    {
        var response = CreateResponseWithAnswer(
            "example.com",
            DnsQueryType.NS,
            new DnsNsRecordData { NameServer = "ns1.example.com" });

        var bytes = DnsMessageEncoder.EncodeResponse(response);
        var decoded = DnsMessageEncoder.DecodeQuery(bytes);

        var data = Assert.IsType<DnsNsRecordData>(Assert.Single(decoded.Answers).Data);
        Assert.Equal("ns1.example.com", data.NameServer);
    }

    [Fact]
    public void RoundTrip_PtrRecord()
    {
        var response = CreateResponseWithAnswer(
            "1.1.168.192.in-addr.arpa",
            DnsQueryType.PTR,
            new DnsPtrRecordData { DomainName = "host.example.com" });

        var bytes = DnsMessageEncoder.EncodeResponse(response);
        var decoded = DnsMessageEncoder.DecodeQuery(bytes);

        var data = Assert.IsType<DnsPtrRecordData>(Assert.Single(decoded.Answers).Data);
        Assert.Equal("host.example.com", data.DomainName);
    }

    [Fact]
    public void RoundTrip_SoaRecord()
    {
        var response = CreateResponseWithAnswer(
            "example.com",
            DnsQueryType.SOA,
            new DnsSoaRecordData
            {
                PrimaryNameServer = "ns1.example.com",
                ResponsibleMailbox = "admin.example.com",
                Serial = 2024010101,
                Refresh = 3600,
                Retry = 900,
                Expire = 604800,
                Minimum = 300,
            });

        var bytes = DnsMessageEncoder.EncodeResponse(response);
        var decoded = DnsMessageEncoder.DecodeQuery(bytes);

        var data = Assert.IsType<DnsSoaRecordData>(Assert.Single(decoded.Answers).Data);
        Assert.Equal("ns1.example.com", data.PrimaryNameServer);
        Assert.Equal("admin.example.com", data.ResponsibleMailbox);
        Assert.Equal(2024010101u, data.Serial);
        Assert.Equal(3600, data.Refresh);
        Assert.Equal(900, data.Retry);
        Assert.Equal(604800, data.Expire);
        Assert.Equal(300u, data.Minimum);
    }

    [Fact]
    public void RoundTrip_TxtRecord()
    {
        var response = CreateResponseWithAnswer(
            "example.com",
            DnsQueryType.TXT,
            new DnsTxtRecordData { Text = ["v=spf1 include:_spf.google.com ~all", "hello world"] });

        var bytes = DnsMessageEncoder.EncodeResponse(response);
        var decoded = DnsMessageEncoder.DecodeQuery(bytes);

        var data = Assert.IsType<DnsTxtRecordData>(Assert.Single(decoded.Answers).Data);
        Assert.HasCount(2, data.Text);
        Assert.Equal("v=spf1 include:_spf.google.com ~all", data.Text[0]);
        Assert.Equal("hello world", data.Text[1]);
    }

    [Fact]
    public void RoundTrip_CharacterStrings_KeepTheOctets()
    {
        // None of these is valid UTF-8
        byte[] bytes1 = [0xFF, 0xFE, 0x80, 0x41];
        byte[] bytes2 = [0xE9, 0xFF];
        byte[] bytes3 = [0x00, 0xC3];
        var message = new DnsMessage { Id = 1, IsResponse = true };
        AddRecord(DnsQueryType.TXT, new DnsTxtRecordData { TextBytes = [bytes1, ReadOnlyMemory<byte>.Empty, bytes2] });
        AddRecord(DnsQueryType.CAA, new DnsCaaRecordData { TagBytes = bytes1, ValueBytes = bytes2 });
        AddRecord(DnsQueryType.HINFO, new DnsHinfoRecordData { CpuBytes = bytes1, OsBytes = bytes2 });
        AddRecord(DnsQueryType.NAPTR, new DnsNaptrRecordData { FlagsBytes = bytes1, ServicesBytes = bytes2, RegexpBytes = bytes3 });
        AddRecord(DnsQueryType.URI, new DnsUriRecordData { TargetBytes = bytes1 });

        var encoded = DnsMessageEncoder.EncodeResponse(message);
        var decoded = DnsMessageEncoder.DecodeQuery(encoded);

        var txt = Assert.IsType<DnsTxtRecordData>(decoded.Answers[0].Data);
        Assert.Equal(["FFFE8041", "", "E9FF"], txt.TextBytes.Select(ToHex));
        Assert.Equal(["\uFFFD\uFFFD\uFFFDA", "", "\uFFFD\uFFFD"], txt.Text);
        var caa = Assert.IsType<DnsCaaRecordData>(decoded.Answers[1].Data);
        Assert.Equal(["FFFE8041", "E9FF"], [ToHex(caa.TagBytes), ToHex(caa.ValueBytes)]);
        var hinfo = Assert.IsType<DnsHinfoRecordData>(decoded.Answers[2].Data);
        Assert.Equal(["FFFE8041", "E9FF"], [ToHex(hinfo.CpuBytes), ToHex(hinfo.OsBytes)]);
        var naptr = Assert.IsType<DnsNaptrRecordData>(decoded.Answers[3].Data);
        Assert.Equal(["FFFE8041", "E9FF", "00C3"], [ToHex(naptr.FlagsBytes), ToHex(naptr.ServicesBytes), ToHex(naptr.RegexpBytes)]);
        var uri = Assert.IsType<DnsUriRecordData>(decoded.Answers[4].Data);
        Assert.Equal("FFFE8041", ToHex(uri.TargetBytes));
        Assert.Equal(encoded, DnsMessageEncoder.EncodeResponse(decoded));

        void AddRecord(DnsQueryType type, DnsResourceRecordData data) => message.Answers.Add(new DnsResourceRecord { Name = "example.com", Type = type, Data = data });

        static string ToHex(ReadOnlyMemory<byte> bytes) => Convert.ToHexString(bytes.Span);
    }

    [Fact]
    public void TextRecords_TheTextAndTheOctetsAreTwoViewsOfTheSameValue()
    {
        var caa = new DnsCaaRecordData { Tag = "issue", Value = "\u00E9" };
        Assert.Equal("issue"u8, caa.TagBytes.Span);
        Assert.Equal([0xC3, 0xA9], caa.ValueBytes.ToArray());
        caa.ValueBytes = "ca.example"u8.ToArray();
        Assert.Equal("ca.example", caa.Value);
        caa.Value = "other.example";
        Assert.Equal("other.example"u8, caa.ValueBytes.Span);

        var texts = new List<string> { "a" };
        var txt = new DnsTxtRecordData { Text = texts };
        var textBytes = txt.TextBytes;
        texts.Add("\u00E9");
        Assert.Equal(["61", "C3A9"], textBytes.Select(bytes => Convert.ToHexString(bytes.Span)));
        txt.TextBytes = ["b"u8.ToArray()];
        Assert.Equal(["b"], txt.Text);
        txt.Text = ["c"];
        Assert.Equal("c"u8, Assert.Single(txt.TextBytes).Span);
    }

    [Fact]
    public void Encode_CharacterStringLongerThan255Bytes_Throws()
    {
        DnsResourceRecordData[] data =
        [
            new DnsTxtRecordData { Text = [new string('\u00E9', 128)] },
            new DnsTxtRecordData { TextBytes = [new byte[256]] },
            new DnsCaaRecordData { TagBytes = new byte[256] },
            new DnsHinfoRecordData { Os = new string('a', 256) },
            new DnsNaptrRecordData { ServicesBytes = new byte[256] },
        ];
        foreach (var item in data)
        {
            var exception = Assert.Throws<DnsProtocolException>(() => DnsMessageEncoder.EncodeResponse(CreateResponseWithAnswer("example.com", DnsQueryType.TXT, item)));
            Assert.Equal("Character string too long: 256 bytes. Maximum is 255.", exception.Message);
        }
    }

    [Fact]
    public void Encode_ARecordWithAnIPv4MappedAddress_WritesTheIPv4Address()
    {
        var response = CreateResponseWithAnswer("example.com", DnsQueryType.A, new DnsARecordData { Address = IPAddress.Parse("::ffff:192.0.2.1") });

        var decoded = DnsMessageEncoder.DecodeQuery(DnsMessageEncoder.EncodeResponse(response));

        Assert.Equal(IPAddress.Parse("192.0.2.1"), Assert.IsType<DnsARecordData>(Assert.Single(decoded.Answers).Data).Address);
    }

    [Fact]
    public void Encode_AddressOfAnotherFamily_Throws()
    {
        var ipv6InARecord = CreateResponseWithAnswer("example.com", DnsQueryType.A, new DnsARecordData { Address = IPAddress.IPv6Loopback });
        var ipv4InAaaaRecord = CreateResponseWithAnswer("example.com", DnsQueryType.AAAA, new DnsAaaaRecordData { Address = IPAddress.Loopback });

        Assert.Throws<DnsProtocolException>(() => DnsMessageEncoder.EncodeResponse(ipv6InARecord));
        Assert.Throws<DnsProtocolException>(() => DnsMessageEncoder.EncodeResponse(ipv4InAaaaRecord));
    }

    [Fact]
    public void RoundTrip_SrvRecord()
    {
        var response = CreateResponseWithAnswer(
            "_sip._tcp.example.com",
            DnsQueryType.SRV,
            new DnsSrvRecordData
            {
                Priority = 10,
                Weight = 60,
                Port = 5060,
                Target = "sip.example.com",
            });

        var bytes = DnsMessageEncoder.EncodeResponse(response);
        var decoded = DnsMessageEncoder.DecodeQuery(bytes);

        var data = Assert.IsType<DnsSrvRecordData>(Assert.Single(decoded.Answers).Data);
        Assert.Equal(10, data.Priority);
        Assert.Equal(60, data.Weight);
        Assert.Equal(5060, data.Port);
        Assert.Equal("sip.example.com", data.Target);
    }

    [Fact]
    public void RoundTrip_CaaRecord()
    {
        var response = CreateResponseWithAnswer(
            "example.com",
            DnsQueryType.CAA,
            new DnsCaaRecordData
            {
                Flags = 0,
                Tag = "issue",
                Value = "letsencrypt.org",
            });

        var bytes = DnsMessageEncoder.EncodeResponse(response);
        var decoded = DnsMessageEncoder.DecodeQuery(bytes);

        var data = Assert.IsType<DnsCaaRecordData>(Assert.Single(decoded.Answers).Data);
        Assert.Equal(0, data.Flags);
        Assert.Equal("issue", data.Tag);
        Assert.Equal("letsencrypt.org", data.Value);
    }

    [Fact]
    public void RoundTrip_NaptrRecord()
    {
        var response = CreateResponseWithAnswer(
            "example.com",
            DnsQueryType.NAPTR,
            new DnsNaptrRecordData
            {
                Order = 100,
                Preference = 10,
                Flags = "S",
                Services = "SIP+D2T",
                Regexp = "",
                Replacement = "_sip._tcp.example.com",
            });

        var bytes = DnsMessageEncoder.EncodeResponse(response);
        var decoded = DnsMessageEncoder.DecodeQuery(bytes);

        var data = Assert.IsType<DnsNaptrRecordData>(Assert.Single(decoded.Answers).Data);
        Assert.Equal(100, data.Order);
        Assert.Equal(10, data.Preference);
        Assert.Equal("S", data.Flags);
        Assert.Equal("SIP+D2T", data.Services);
        Assert.Equal("", data.Regexp);
        Assert.Equal("_sip._tcp.example.com", data.Replacement);
    }

    [Fact]
    public void RoundTrip_HinfoRecord()
    {
        var response = CreateResponseWithAnswer(
            "example.com",
            DnsQueryType.HINFO,
            new DnsHinfoRecordData { Cpu = "Intel", Os = "Linux" });

        var bytes = DnsMessageEncoder.EncodeResponse(response);
        var decoded = DnsMessageEncoder.DecodeQuery(bytes);

        var data = Assert.IsType<DnsHinfoRecordData>(Assert.Single(decoded.Answers).Data);
        Assert.Equal("Intel", data.Cpu);
        Assert.Equal("Linux", data.Os);
    }

    [Fact]
    public void RoundTrip_RpRecord()
    {
        var response = CreateResponseWithAnswer(
            "example.com",
            DnsQueryType.RP,
            new DnsRpRecordData { Mailbox = "admin.example.com", TxtDomainName = "info.example.com" });

        var bytes = DnsMessageEncoder.EncodeResponse(response);
        var decoded = DnsMessageEncoder.DecodeQuery(bytes);

        var data = Assert.IsType<DnsRpRecordData>(Assert.Single(decoded.Answers).Data);
        Assert.Equal("admin.example.com", data.Mailbox);
        Assert.Equal("info.example.com", data.TxtDomainName);
    }

    [Fact]
    public void RoundTrip_DnameRecord()
    {
        var response = CreateResponseWithAnswer(
            "example.com",
            DnsQueryType.DNAME,
            new DnsDnameRecordData { Target = "other.example.com" });

        var bytes = DnsMessageEncoder.EncodeResponse(response);
        var decoded = DnsMessageEncoder.DecodeQuery(bytes);

        var data = Assert.IsType<DnsDnameRecordData>(Assert.Single(decoded.Answers).Data);
        Assert.Equal("other.example.com", data.Target);
    }

    [Fact]
    public void RoundTrip_LocRecord()
    {
        var response = CreateResponseWithAnswer(
            "example.com",
            DnsQueryType.LOC,
            new DnsLocRecordData
            {
                Version = 0,
                Size = 0x12,
                HorizontalPrecision = 0x16,
                VerticalPrecision = 0x13,
                Latitude = 2_147_483_648 + 5_100_000,
                Longitude = 2_147_483_648 - 700_000,
                Altitude = 10_000_000 + 50_000,
            });

        var bytes = DnsMessageEncoder.EncodeResponse(response);
        var decoded = DnsMessageEncoder.DecodeQuery(bytes);

        var data = Assert.IsType<DnsLocRecordData>(Assert.Single(decoded.Answers).Data);
        Assert.Equal(0, data.Version);
        Assert.Equal(0x12, data.Size);
        Assert.Equal(0x16, data.HorizontalPrecision);
        Assert.Equal(0x13, data.VerticalPrecision);
    }

    [Fact]
    public void RoundTrip_UriRecord()
    {
        var response = CreateResponseWithAnswer(
            "_http._tcp.example.com",
            DnsQueryType.URI,
            new DnsUriRecordData
            {
                Priority = 10,
                Weight = 1,
                Target = "https://example.com/path",
            });

        var bytes = DnsMessageEncoder.EncodeResponse(response);
        var decoded = DnsMessageEncoder.DecodeQuery(bytes);

        var data = Assert.IsType<DnsUriRecordData>(Assert.Single(decoded.Answers).Data);
        Assert.Equal(10, data.Priority);
        Assert.Equal(1, data.Weight);
        Assert.Equal("https://example.com/path", data.Target);
    }

    [Fact]
    public void RoundTrip_DnskeyRecord()
    {
        byte[] publicKey = [0x01, 0x02, 0x03, 0x04, 0x05];
        var response = CreateResponseWithAnswer(
            "example.com",
            DnsQueryType.DNSKEY,
            new DnsDnskeyRecordData
            {
                Flags = 257,
                Protocol = 3,
                Algorithm = 13,
                PublicKey = publicKey,
            });

        var bytes = DnsMessageEncoder.EncodeResponse(response);
        var decoded = DnsMessageEncoder.DecodeQuery(bytes);

        var data = Assert.IsType<DnsDnskeyRecordData>(Assert.Single(decoded.Answers).Data);
        Assert.Equal(257, data.Flags);
        Assert.Equal(3, data.Protocol);
        Assert.Equal(13, data.Algorithm);
        Assert.Equal(publicKey, data.PublicKey);
    }

    [Fact]
    public void RoundTrip_DsRecord()
    {
        byte[] digest = [0xAB, 0xCD, 0xEF, 0x01, 0x23];
        var response = CreateResponseWithAnswer(
            "example.com",
            DnsQueryType.DS,
            new DnsDsRecordData
            {
                KeyTag = 12345,
                Algorithm = 13,
                DigestType = 2,
                Digest = digest,
            });

        var bytes = DnsMessageEncoder.EncodeResponse(response);
        var decoded = DnsMessageEncoder.DecodeQuery(bytes);

        var data = Assert.IsType<DnsDsRecordData>(Assert.Single(decoded.Answers).Data);
        Assert.Equal(12345, data.KeyTag);
        Assert.Equal(13, data.Algorithm);
        Assert.Equal(2, data.DigestType);
        Assert.Equal(digest, data.Digest);
    }

    [Fact]
    public void RoundTrip_TlsaRecord()
    {
        byte[] certData = [0x01, 0x02, 0x03, 0x04];
        var response = CreateResponseWithAnswer(
            "_443._tcp.example.com",
            DnsQueryType.TLSA,
            new DnsTlsaRecordData
            {
                CertificateUsage = 3,
                Selector = 1,
                MatchingType = 1,
                CertificateAssociationData = certData,
            });

        var bytes = DnsMessageEncoder.EncodeResponse(response);
        var decoded = DnsMessageEncoder.DecodeQuery(bytes);

        var data = Assert.IsType<DnsTlsaRecordData>(Assert.Single(decoded.Answers).Data);
        Assert.Equal(3, data.CertificateUsage);
        Assert.Equal(1, data.Selector);
        Assert.Equal(1, data.MatchingType);
        Assert.Equal(certData, data.CertificateAssociationData);
    }

    [Fact]
    public void RoundTrip_SshfpRecord()
    {
        byte[] fingerprint = [0xDE, 0xAD, 0xBE, 0xEF, 0x01, 0x02, 0x03, 0x04];
        var response = CreateResponseWithAnswer(
            "host.example.com",
            DnsQueryType.SSHFP,
            new DnsSshfpRecordData
            {
                Algorithm = 1,
                FingerprintType = 2,
                Fingerprint = fingerprint,
            });

        var bytes = DnsMessageEncoder.EncodeResponse(response);
        var decoded = DnsMessageEncoder.DecodeQuery(bytes);

        var data = Assert.IsType<DnsSshfpRecordData>(Assert.Single(decoded.Answers).Data);
        Assert.Equal(1, data.Algorithm);
        Assert.Equal(2, data.FingerprintType);
        Assert.Equal(fingerprint, data.Fingerprint);
    }

    [Fact]
    public void RoundTrip_SvcbRecord()
    {
        byte[] paramValue = [0x01, 0x02];
        var response = CreateResponseWithAnswer(
            "example.com",
            DnsQueryType.SVCB,
            new DnsSvcbRecordData
            {
                Priority = 1,
                TargetName = "svc.example.com",
                Parameters = [new DnsSvcParam { Key = 1, Value = paramValue }],
            });

        var bytes = DnsMessageEncoder.EncodeResponse(response);
        var decoded = DnsMessageEncoder.DecodeQuery(bytes);

        var data = Assert.IsType<DnsSvcbRecordData>(Assert.Single(decoded.Answers).Data);
        Assert.Equal(1, data.Priority);
        Assert.Equal("svc.example.com", data.TargetName);
        Assert.Single(data.Parameters);
        Assert.Equal(1, data.Parameters[0].Key);
        Assert.Equal(paramValue, data.Parameters[0].Value);
    }

    [Fact]
    public void RoundTrip_Nsec3ParamRecord()
    {
        byte[] salt = [0x01, 0x02, 0x03];
        var response = CreateResponseWithAnswer(
            "example.com",
            DnsQueryType.NSEC3PARAM,
            new DnsNsec3ParamRecordData
            {
                HashAlgorithm = 1,
                Flags = 0,
                Iterations = 10,
                Salt = salt,
            });

        var bytes = DnsMessageEncoder.EncodeResponse(response);
        var decoded = DnsMessageEncoder.DecodeQuery(bytes);

        var data = Assert.IsType<DnsNsec3ParamRecordData>(Assert.Single(decoded.Answers).Data);
        Assert.Equal(1, data.HashAlgorithm);
        Assert.Equal(0, data.Flags);
        Assert.Equal(10, data.Iterations);
        Assert.Equal(salt, data.Salt);
    }

    [Fact]
    public void RoundTrip_NsecRecord()
    {
        var response = CreateResponseWithAnswer(
            "example.com",
            DnsQueryType.NSEC,
            new DnsNsecRecordData
            {
                NextDomainName = "next.example.com",
                TypeBitMaps = [DnsQueryType.A, DnsQueryType.AAAA, DnsQueryType.MX],
            });

        var bytes = DnsMessageEncoder.EncodeResponse(response);
        var decoded = DnsMessageEncoder.DecodeQuery(bytes);

        var data = Assert.IsType<DnsNsecRecordData>(Assert.Single(decoded.Answers).Data);
        Assert.Equal("next.example.com", data.NextDomainName);
        Assert.Contains(DnsQueryType.A, data.TypeBitMaps);
        Assert.Contains(DnsQueryType.AAAA, data.TypeBitMaps);
        Assert.Contains(DnsQueryType.MX, data.TypeBitMaps);
        Assert.HasCount(3, data.TypeBitMaps);
    }

    [Fact]
    public void RoundTrip_Nsec3Record()
    {
        byte[] salt = [0xAA, 0xBB];
        byte[] nextHash = [0x01, 0x02, 0x03, 0x04, 0x05];
        var response = CreateResponseWithAnswer(
            "example.com",
            DnsQueryType.NSEC3,
            new DnsNsec3RecordData
            {
                HashAlgorithm = 1,
                Flags = 1,
                Iterations = 12,
                Salt = salt,
                NextHashedOwnerName = nextHash,
                TypeBitMaps = [DnsQueryType.A, DnsQueryType.NS],
            });

        var bytes = DnsMessageEncoder.EncodeResponse(response);
        var decoded = DnsMessageEncoder.DecodeQuery(bytes);

        var data = Assert.IsType<DnsNsec3RecordData>(Assert.Single(decoded.Answers).Data);
        Assert.Equal(1, data.HashAlgorithm);
        Assert.Equal(1, data.Flags);
        Assert.Equal(12, data.Iterations);
        Assert.Equal(salt, data.Salt);
        Assert.Equal(nextHash, data.NextHashedOwnerName);
        Assert.Contains(DnsQueryType.A, data.TypeBitMaps);
        Assert.Contains(DnsQueryType.NS, data.TypeBitMaps);
    }

    [Fact]
    public void RoundTrip_RrsigRecord()
    {
        byte[] signature = [0x01, 0x02, 0x03, 0x04, 0x05, 0x06];
        var response = CreateResponseWithAnswer(
            "example.com",
            DnsQueryType.RRSIG,
            new DnsRrsigRecordData
            {
                TypeCovered = DnsQueryType.A,
                Algorithm = 13,
                Labels = 2,
                OriginalTtl = 3600,
                SignatureExpiration = 1700000000,
                SignatureInception = 1690000000,
                KeyTag = 12345,
                SignerName = "example.com",
                Signature = signature,
            });

        var bytes = DnsMessageEncoder.EncodeResponse(response);
        var decoded = DnsMessageEncoder.DecodeQuery(bytes);

        var data = Assert.IsType<DnsRrsigRecordData>(Assert.Single(decoded.Answers).Data);
        Assert.Equal(DnsQueryType.A, data.TypeCovered);
        Assert.Equal(13, data.Algorithm);
        Assert.Equal(2, data.Labels);
        Assert.Equal(3600u, data.OriginalTtl);
        Assert.Equal(1700000000u, data.SignatureExpiration);
        Assert.Equal(1690000000u, data.SignatureInception);
        Assert.Equal(12345, data.KeyTag);
        Assert.Equal("example.com", data.SignerName);
        Assert.Equal(signature, data.Signature);
    }

    [Fact]
    public void RoundTrip_EdnsOptions()
    {
        var message = new DnsMessage
        {
            Id = 1,
            IsResponse = true,
            ResponseCode = DnsResponseCode.NoError,
            EdnsOptions = new DnsEdnsOptions
            {
                UdpPayloadSize = 4096,
                Version = 0,
                DnssecOk = true,
            },
        };
        message.Questions.Add(new DnsQuestion("example.com", DnsQueryType.A));

        var bytes = DnsMessageEncoder.EncodeResponse(message);
        var decoded = DnsMessageEncoder.DecodeQuery(bytes);

        Assert.NotNull(decoded.EdnsOptions);
        Assert.Equal(4096, decoded.EdnsOptions.UdpPayloadSize);
        Assert.Equal(0, decoded.EdnsOptions.Version);
        Assert.True(decoded.EdnsOptions.DnssecOk);
    }

    [Fact]
    public void Decode_WithoutOptRecord_HasNoEdnsOptions()
    {
        var decoded = DnsMessageEncoder.DecodeQuery(CreateMessageWithAdditionalRecords(responseCode: 3, CreateARecord(1), CreateARecord(2)));

        Assert.Null(decoded.EdnsOptions);
        Assert.Equal(DnsResponseCode.NameError, decoded.ResponseCode);
        Assert.Equal(["A 192.0.2.1", "A 192.0.2.2"], decoded.AdditionalRecords.Select(FormatRecord));
    }

    [Theory]
    [InlineData("O1", "")]
    [InlineData("O1 A1 A2", "A1 A2")]
    [InlineData("A1 O1 A2", "A1 A2")]
    [InlineData("A1 A2 O1", "A1 A2")]
    public void Decode_OptRecord_IsExtracted(string records, string expectedRecords)
    {
        var decoded = DnsMessageEncoder.DecodeQuery(CreateMessageWithOptRecords(records));

        Assert.NotNull(decoded.EdnsOptions);
        Assert.Equal(1001, decoded.EdnsOptions.UdpPayloadSize);
        Assert.Equal(1, decoded.EdnsOptions.ExtendedRCode);
        Assert.Equal((DnsResponseCode)0x15, decoded.ResponseCode);

        var expected = expectedRecords.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(record => $"A 192.0.2.{record[1]}");
        Assert.Equal(expected, decoded.AdditionalRecords.Select(FormatRecord));
    }

    [Theory]
    [InlineData("O1 O2")]
    [InlineData("O1 O2 O3")]
    [InlineData("O1 A1 O2 A2")]
    [InlineData("A1 O1 A2 A3 O2 A4")]
    public void Decode_SeveralOptRecords_Throws(string records)
    {
        var exception = Assert.Throws<DnsProtocolException>(() => DnsMessageEncoder.DecodeQuery(CreateMessageWithOptRecords(records)));
        Assert.Equal("The DNS message has more than one OPT record.", exception.Message);
    }

    private static byte[] CreateMessageWithOptRecords(string records)
    {
        return CreateMessageWithAdditionalRecords(responseCode: 5, [.. records.Split(' ').Select(CreateRecord)]);

        static byte[] CreateRecord(string record)
        {
            var id = (byte)(record[1] - '0');
            return record[0] is 'A' ? CreateARecord(id) : CreateOptRecord((ushort)(1000 + id), (uint)id << 24, [0, 10, 0, 2, id, 0xFF, 0, id, 0, 0]);
        }
    }

    [Fact]
    public void Decode_OptRecord_ReadsTheFieldsOfTheTimeToLive()
    {
        var decoded = DnsMessageEncoder.DecodeQuery(CreateMessageWithAdditionalRecords(responseCode: 7, CreateOptRecord(1232, 0xAB_02_80_00, [])));

        Assert.NotNull(decoded.EdnsOptions);
        Assert.Equal(1232, decoded.EdnsOptions.UdpPayloadSize);
        Assert.Equal(0xAB, decoded.EdnsOptions.ExtendedRCode);
        Assert.Equal(2, decoded.EdnsOptions.Version);
        Assert.True(decoded.EdnsOptions.DnssecOk);
        Assert.Equal((DnsResponseCode)0xAB7, decoded.ResponseCode);
        Assert.Empty(decoded.AdditionalRecords);
    }

    [Fact]
    public void Decode_OptRecordInOtherSections_IsNotExtracted()
    {
        var bytes = CreateMessageWithAdditionalRecords(responseCode: 5, CreateOptRecord(1001, 1u << 24, []), CreateOptRecord(1002, 2u << 24, []));
        bytes[7] = 1; // ANCOUNT
        bytes[9] = 1; // NSCOUNT
        bytes[11] = 0; // ARCOUNT

        var decoded = DnsMessageEncoder.DecodeQuery(bytes);

        Assert.Null(decoded.EdnsOptions);
        Assert.Equal((DnsResponseCode)5, decoded.ResponseCode);
        Assert.Equal(["OPT 1001 16777216 "], decoded.Answers.Select(FormatRecord));
        Assert.Equal(["OPT 1002 33554432 "], decoded.Authorities.Select(FormatRecord));
        Assert.Empty(decoded.AdditionalRecords);
    }

    [Theory]
    [InlineData("00", "Unexpected end of DNS message while reading UInt16.")]
    [InlineData("000A", "Unexpected end of DNS message while reading UInt16.")]
    [InlineData("000A00", "Unexpected end of DNS message while reading UInt16.")]
    [InlineData("000A000401", "Unexpected end of DNS message while reading 4 bytes.")]
    [InlineData("000A000101000B0002FF", "Unexpected end of DNS message while reading 2 bytes.")]
    public void Decode_OptRecordWithTruncatedOption_Throws(string optionData, string expectedMessage)
    {
        var opt = CreateOptRecord(1232, 0, Convert.FromHexString(optionData));

        // The record that follows must not be read as the end of the option
        byte[][] messages =
        [
            CreateMessageWithAdditionalRecords(responseCode: 0, opt),
            CreateMessageWithAdditionalRecords(responseCode: 0, opt, CreateARecord(1)),
            CreateMessageWithAdditionalRecords(responseCode: 0, CreateARecord(1), opt),
        ];
        foreach (var message in messages)
        {
            var exception = Assert.Throws<DnsProtocolException>(() => DnsMessageEncoder.DecodeQuery(message));
            Assert.Equal(expectedMessage, exception.Message);
        }
    }

    [Fact]
    public void Decode_OptRecordLongerThanTheMessage_Throws()
    {
        var bytes = CreateMessageWithAdditionalRecords(responseCode: 0, CreateOptRecord(1232, 0, [0, 10, 0, 0]));

        var exception = Assert.Throws<DnsProtocolException>(() => DnsMessageEncoder.DecodeQuery(bytes.AsSpan(..^1)));
        Assert.Equal("Record data length of 4 bytes extends beyond the DNS message boundary.", exception.Message);
    }

    [Fact]
    public void RoundTrip_MultipleRecords()
    {
        var response = CreateSimpleQuery("example.com", DnsQueryType.A);
        response.IsResponse = true;
        response.Answers.Add(new DnsResourceRecord
        {
            Name = "example.com",
            Type = DnsQueryType.A,
            Class = DnsQueryClass.IN,
            TimeToLive = 300,
            Data = new DnsARecordData { Address = IPAddress.Parse("192.168.1.1") },
        });
        response.Answers.Add(new DnsResourceRecord
        {
            Name = "example.com",
            Type = DnsQueryType.A,
            Class = DnsQueryClass.IN,
            TimeToLive = 300,
            Data = new DnsARecordData { Address = IPAddress.Parse("192.168.1.2") },
        });
        response.Authorities.Add(new DnsResourceRecord
        {
            Name = "example.com",
            Type = DnsQueryType.NS,
            Class = DnsQueryClass.IN,
            TimeToLive = 3600,
            Data = new DnsNsRecordData { NameServer = "ns1.example.com" },
        });

        var bytes = DnsMessageEncoder.EncodeResponse(response);
        var decoded = DnsMessageEncoder.DecodeQuery(bytes);

        Assert.HasCount(2, decoded.Answers);
        Assert.Single(decoded.Authorities);
        Assert.Equal(IPAddress.Parse("192.168.1.1"), ((DnsARecordData)decoded.Answers[0].Data!).Address);
        Assert.Equal(IPAddress.Parse("192.168.1.2"), ((DnsARecordData)decoded.Answers[1].Data!).Address);
        Assert.Equal("ns1.example.com", ((DnsNsRecordData)decoded.Authorities[0].Data!).NameServer);
    }

    [Fact]
    public void RoundTrip_ResponseCodes()
    {
        foreach (var rcode in new[] { DnsResponseCode.NoError, DnsResponseCode.FormError, DnsResponseCode.ServerFailure, DnsResponseCode.NameError, DnsResponseCode.NotImplemented, DnsResponseCode.Refused })
        {
            var message = new DnsMessage
            {
                Id = 1,
                IsResponse = true,
                ResponseCode = rcode,
            };
            message.Questions.Add(new DnsQuestion("example.com", DnsQueryType.A));

            var bytes = DnsMessageEncoder.EncodeResponse(message);
            var decoded = DnsMessageEncoder.DecodeQuery(bytes);

            Assert.Equal(rcode, decoded.ResponseCode);
        }
    }

    [Fact]
    public void RoundTrip_UnknownRecordType()
    {
        byte[] rawData = [0x01, 0x02, 0x03, 0x04, 0x05];
        var response = CreateResponseWithAnswer(
            "example.com",
            (DnsQueryType)65000,
            new DnsUnknownRecordData { Data = rawData });

        var bytes = DnsMessageEncoder.EncodeResponse(response);
        var decoded = DnsMessageEncoder.DecodeQuery(bytes);

        var data = Assert.IsType<DnsUnknownRecordData>(Assert.Single(decoded.Answers).Data);
        Assert.Equal(rawData, data.Data);
    }

    [Fact]
    public void RoundTrip_DomainNameWithTrailingDot()
    {
        var response = CreateResponseWithAnswer(
            "example.com.",
            DnsQueryType.A,
            new DnsARecordData { Address = IPAddress.Parse("10.0.0.1") });

        var bytes = DnsMessageEncoder.EncodeResponse(response);
        var decoded = DnsMessageEncoder.DecodeQuery(bytes);

        // Domain names are stored without trailing dot in the decoded form
        Assert.Equal("example.com", decoded.Answers[0].Name);
    }

    [Fact]
    public void RoundTrip_RootDomain()
    {
        var response = CreateResponseWithAnswer(
            ".",
            DnsQueryType.NS,
            new DnsNsRecordData { NameServer = "a.root-servers.net" });

        var bytes = DnsMessageEncoder.EncodeResponse(response);
        var decoded = DnsMessageEncoder.DecodeQuery(bytes);

        Assert.Equal("", decoded.Answers[0].Name);
    }

    [Fact]
    public void DecodeQuery_TooShort_Throws()
    {
        var bytes = new byte[11]; // Less than 12-byte header
        Assert.Throws<DnsProtocolException>(() => DnsMessageEncoder.DecodeQuery(bytes));
    }

    [Fact]
    public void RoundTrip_QueryClassCH()
    {
        var query = new DnsMessage { Id = 42 };
        query.Questions.Add(new DnsQuestion("version.bind", DnsQueryType.TXT, DnsQueryClass.CH));

        var bytes = DnsMessageEncoder.EncodeResponse(query);
        var decoded = DnsMessageEncoder.DecodeQuery(bytes);

        Assert.Equal(DnsQueryClass.CH, decoded.Questions[0].QueryClass);
    }

    [Fact]
    public void RoundTrip_MultipleQuestions()
    {
        var query = new DnsMessage { Id = 100 };
        query.Questions.Add(new DnsQuestion("example.com", DnsQueryType.A));
        query.Questions.Add(new DnsQuestion("example.com", DnsQueryType.AAAA));

        var bytes = DnsMessageEncoder.EncodeResponse(query);
        var decoded = DnsMessageEncoder.DecodeQuery(bytes);

        Assert.HasCount(2, decoded.Questions);
        Assert.Equal(DnsQueryType.A, decoded.Questions[0].Type);
        Assert.Equal(DnsQueryType.AAAA, decoded.Questions[1].Type);
    }

    [Fact]
    public void Decode_CompressionLoop_IsRejectedWithoutUnboundedWork()
    {
        // A long run of labels ending in a pointer back to the start of the name. Before the total
        // length was bounded this expanded by ~570x before it was rejected.
        var buffer = new byte[512];
        BinaryPrimitives.WriteUInt16BigEndian(buffer.AsSpan(4), 1); // qdcount

        var position = 12;
        for (var i = 0; i < 6; i++)
        {
            buffer[position++] = 63;
            for (var j = 0; j < 63; j++)
            {
                buffer[position++] = (byte)'a';
            }
        }

        buffer[position++] = 0xC0;
        buffer[position] = 0x0C;

        // Per-thread, not process-wide: decoding is synchronous, and the tests around it run in
        // parallel, so GC.GetTotalAllocatedBytes would measure their allocations too.
        var allocatedBefore = GC.GetAllocatedBytesForCurrentThread();
        Assert.Throws<DnsProtocolException>(() => DnsMessageEncoder.DecodeQuery(buffer));
        var allocated = GC.GetAllocatedBytesForCurrentThread() - allocatedBefore;

        Assert.True(allocated < 64 * 1024, $"Rejecting the message allocated {allocated} bytes.");
    }

    [Fact]
    public void Decode_LongCompressionPointerChain_IsRejected()
    {
        // Every pointer goes backwards and adds no label, so only a bound on the number of hops keeps a
        // message whose names all point at the end of a long chain from costing millions of hops.
        var message = CreateMessageWithPointerChain(pointerCount: 200);

        Assert.Throws<DnsProtocolException>(() => DnsMessageEncoder.DecodeQuery(message));
    }

    [Fact]
    public void Decode_ShortCompressionPointerChain_IsDecoded()
    {
        var message = CreateMessageWithPointerChain(pointerCount: 3);

        var decoded = DnsMessageEncoder.DecodeQuery(message);
        Assert.HasCount(2, decoded.AdditionalRecords);
        Assert.Equal("example", decoded.AdditionalRecords[1].Name);
    }

    [Theory]
    [InlineData(12)]  // points at itself
    [InlineData(20)]  // points forward
    public void Decode_NonBackwardsCompressionPointer_IsRejected(int target)
    {
        var buffer = new byte[64];
        BinaryPrimitives.WriteUInt16BigEndian(buffer.AsSpan(4), 1);
        buffer[12] = 0xC0;
        buffer[13] = (byte)target;

        Assert.Throws<DnsProtocolException>(() => DnsMessageEncoder.DecodeQuery(buffer));
    }

    [Theory]
    [InlineData(new byte[] { 8, (byte)'e', (byte)'v', (byte)'i', (byte)'l', (byte)'.', (byte)'c', (byte)'o', (byte)'m', 0 })] // one label "evil.com"
    [InlineData(new byte[] { 2, (byte)'.', (byte)'a', 0 })] // an empty label once split on the dot
    [InlineData(new byte[] { 3, (byte)'a', 0xFF, (byte)'b', 0 })] // a non-ASCII byte
    public void Decode_LabelThatCannotBeRepresented_IsRejected(byte[] name)
    {
        // The name is the labels joined with dots, so these labels would come back as other labels, or as "a?b"
        byte[] message = [0x12, 0x34, 0x01, 0x00, 0x00, 0x01, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, .. name, 0x00, 0x01, 0x00, 0x01];

        Assert.Throws<DnsProtocolException>(() => DnsMessageEncoder.DecodeQuery(message));
    }

    [Fact]
    public void Decode_LabelWithPrintableAsciiAndControlBytes_RoundTrips()
    {
        byte[] message = [0x12, 0x34, 0x01, 0x00, 0x00, 0x01, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 4, (byte)'a', (byte)'\\', 0x01, (byte)'_', 3, (byte)'c', (byte)'o', (byte)'m', 0, 0x00, 0x01, 0x00, 0x01];

        var decoded = DnsMessageEncoder.DecodeQuery(message);
        Assert.Equal("a\\\u0001_.com", decoded.Questions[0].Name);
        Assert.Equal(message, DnsMessageEncoder.EncodeResponse(decoded));
    }

    [Fact]
    public void Decode_DomainNameLongerThan255Bytes_IsRejected()
    {
        var buffer = new byte[600];
        BinaryPrimitives.WriteUInt16BigEndian(buffer.AsSpan(4), 1);

        var position = 12;
        for (var i = 0; i < 8; i++) // 8 * 64 = 512 bytes of name
        {
            buffer[position++] = 63;
            for (var j = 0; j < 63; j++)
            {
                buffer[position++] = (byte)'a';
            }
        }

        var exception = Assert.Throws<DnsProtocolException>(() => DnsMessageEncoder.DecodeQuery(buffer));
        Assert.Contains("255", exception.Message);
    }

    [Fact]
    public void Decode_CaaTagLongerThanRecordData_ThrowsDnsProtocolException()
    {
        // RDLENGTH is 4 but the tag claims 64 bytes: the old code computed a negative value length.
        var message = new List<byte>([0x12, 0x34, 0x00, 0x00, 0x00, 0x00, 0x00, 0x01, 0x00, 0x00, 0x00, 0x00]);
        message.Add(0x00);                              // root owner name
        message.AddRange([0x01, 0x01]);                 // CAA
        message.AddRange([0x00, 0x01]);                 // IN
        message.AddRange([0x00, 0x00, 0x00, 0x00]);     // TTL
        message.AddRange([0x00, 0x04]);                 // RDLENGTH
        message.Add(0x00);                              // flags
        message.Add(0x40);                              // tag length
        message.AddRange(Enumerable.Repeat((byte)0x41, 64));

        Assert.Throws<DnsProtocolException>(() => DnsMessageEncoder.DecodeQuery(message.ToArray()));
    }

    [Theory]
    [InlineData(new byte[] { })]
    [InlineData(new byte[] { 3, (byte)'f', (byte)'o', (byte)'o' })]
    public void Decode_NameWithoutItsRootLabel_ThrowsDnsProtocolException(byte[] recordData)
    {
        byte[] message = [0x12, 0x34, 0x00, 0x00, 0x00, 0x00, 0x00, 0x01, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x05, 0x00, 0x01, 0x00, 0x00, 0x00, 0x00, 0x00, (byte)recordData.Length, .. recordData, 0x00];

        // The byte after the record data would complete the name
        var exception = Assert.Throws<DnsProtocolException>(() => DnsMessageEncoder.DecodeQuery(message));
        Assert.Contains("while reading a domain name", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Decode_TxtStringLongerThanRecordData_ThrowsDnsProtocolException()
    {
        // RDLENGTH is 2 but the character-string claims 32 bytes, which used to read into the next record.
        var message = new List<byte>([0x12, 0x34, 0x00, 0x00, 0x00, 0x00, 0x00, 0x01, 0x00, 0x00, 0x00, 0x00]);
        message.Add(0x00);
        message.AddRange([0x00, 0x10]);                 // TXT
        message.AddRange([0x00, 0x01]);
        message.AddRange([0x00, 0x00, 0x00, 0x00]);
        message.AddRange([0x00, 0x02]);                 // RDLENGTH
        message.Add(0x20);                              // character-string length
        message.AddRange(Enumerable.Repeat((byte)0x42, 40));

        Assert.Throws<DnsProtocolException>(() => DnsMessageEncoder.DecodeQuery(message.ToArray()));
    }

    [Fact]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "A fixed seed keeps the fuzzing reproducible")]
    public void Decode_MalformedMessages_OnlyThrowDnsProtocolException()
    {
        // Every decode failure has to be a DnsProtocolException: the transports and the DoH endpoint
        // rely on that to answer FORMERR / 400 instead of failing the request.
        var random = new Random(Seed: 20260903);
        var seed = CreateSimpleQuery("example.com", DnsQueryType.A);
        seed.Answers.Add(new DnsResourceRecord
        {
            Name = "example.com",
            Type = DnsQueryType.TXT,
            Class = DnsQueryClass.IN,
            TimeToLive = 60,
            Data = new DnsTxtRecordData { Text = ["hello"] },
        });

        var template = DnsMessageEncoder.EncodeResponse(seed);

        for (var iteration = 0; iteration < 5000; iteration++)
        {
            var candidate = template.ToArray();
            var mutations = random.Next(1, 6);
            for (var i = 0; i < mutations; i++)
            {
                candidate[random.Next(candidate.Length)] = (byte)random.Next(256);
            }

            try
            {
                DnsMessageEncoder.DecodeQuery(candidate);
            }
            catch (DnsProtocolException)
            {
                // The only failure the callers are prepared for.
            }
            catch (Exception exception)
            {
                Assert.Fail($"Decoding {Convert.ToHexString(candidate)} threw {exception.GetType().FullName}: {exception.Message}");
            }
        }
    }

    [Fact]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "A fixed seed keeps the fuzzing reproducible")]
    public void Decode_RandomBytes_OnlyThrowDnsProtocolException()
    {
        var random = new Random(Seed: 5309);
        for (var iteration = 0; iteration < 5000; iteration++)
        {
            var candidate = new byte[random.Next(12, 600)];
            random.NextBytes(candidate);

            try
            {
                DnsMessageEncoder.DecodeQuery(candidate);
            }
            catch (DnsProtocolException)
            {
            }
            catch (Exception exception)
            {
                Assert.Fail($"Decoding {Convert.ToHexString(candidate)} threw {exception.GetType().FullName}: {exception.Message}");
            }
        }
    }

    [Theory]
    [InlineData(DnsResponseCode.BadVersion)]
    [InlineData(DnsResponseCode.BadCookie)]
    [InlineData(DnsResponseCode.BadKey)]
    [InlineData(DnsResponseCode.Refused)]
    [InlineData(DnsResponseCode.NoError)]
    public void RoundTrip_ExtendedResponseCode(DnsResponseCode responseCode)
    {
        var message = new DnsMessage
        {
            Id = 42,
            IsResponse = true,
            ResponseCode = responseCode,
            EdnsOptions = new DnsEdnsOptions(),
        };

        var decoded = DnsMessageEncoder.DecodeQuery(DnsMessageEncoder.EncodeResponse(message));

        Assert.Equal(responseCode, decoded.ResponseCode);
    }

    [Fact]
    public void Encode_ExtendedResponseCode_AddsAnOptRecordWhenEdnsIsAbsent()
    {
        var message = new DnsMessage
        {
            Id = 42,
            IsResponse = true,
            ResponseCode = DnsResponseCode.BadVersion,
        };

        var decoded = DnsMessageEncoder.DecodeQuery(DnsMessageEncoder.EncodeResponse(message));

        Assert.Equal(DnsResponseCode.BadVersion, decoded.ResponseCode);
        Assert.NotNull(decoded.EdnsOptions);
    }

    [Fact]
    public void Encode_ResponseLargerThanTheTransportLimit_IsTruncated()
    {
        var message = new DnsMessage { Id = 1, IsResponse = true };
        message.Questions.Add(new DnsQuestion("example.com", DnsQueryType.A));
        for (var i = 0; i < 5000; i++)
        {
            message.Answers.Add(new DnsResourceRecord
            {
                Name = $"host{i}.example.com",
                Type = DnsQueryType.A,
                Class = DnsQueryClass.IN,
                TimeToLive = 300,
                Data = new DnsARecordData { Address = IPAddress.Loopback },
            });
        }

        Assert.HasCountGreaterThan(ushort.MaxValue, DnsMessageEncoder.EncodeResponse(message));

        var bytes = DnsMessageEncoder.EncodeResponse(message, ushort.MaxValue);

        Assert.HasCountLessThanOrEqual(ushort.MaxValue, bytes);
        var decoded = DnsMessageEncoder.DecodeQuery(bytes);
        Assert.True(decoded.IsTruncated);
        Assert.Empty(decoded.Answers);
    }

    [Fact]
    public void Encode_AdditionalRecordsThatDoNotFit_AreOmittedWithoutTheTruncatedFlag()
    {
        var message = CreateResponseWithAnswer("example.com", DnsQueryType.A, new DnsARecordData { Address = IPAddress.Parse("192.0.2.1") });
        message.EdnsOptions = new DnsEdnsOptions();
        for (var i = 0; i < 40; i++)
        {
            // Two addresses for each name
            message.AdditionalRecords.Add(CreateRecord($"host{i / 2}.example.com", DnsQueryType.A, new DnsARecordData { Address = IPAddress.Loopback }));
        }

        var decoded = DnsMessageEncoder.DecodeQuery(DnsMessageEncoder.EncodeResponse(message, 512));

        Assert.False(decoded.IsTruncated);
        Assert.Single(decoded.Answers);
        Assert.NotNull(decoded.EdnsOptions);
        Assert.InRange(decoded.AdditionalRecords.Count, 10, 39);
        Assert.Equal(0, decoded.AdditionalRecords.Count % 2);
        Assert.Equal(message.AdditionalRecords.Take(decoded.AdditionalRecords.Count).Select(record => record.Name), decoded.AdditionalRecords.Select(record => record.Name));
    }

    [Fact]
    public void Encode_AdditionalRrsetLargerThanTheLimit_IsOmittedEntirely()
    {
        var message = CreateResponseWithAnswer("example.com", DnsQueryType.A, new DnsARecordData { Address = IPAddress.Parse("192.0.2.1") });
        for (var i = 0; i < 40; i++)
        {
            message.AdditionalRecords.Add(CreateRecord(i % 2 is 0 ? "ns.example.com" : "NS.example.com", DnsQueryType.A, new DnsARecordData { Address = IPAddress.Loopback }));
        }

        var decoded = DnsMessageEncoder.DecodeQuery(DnsMessageEncoder.EncodeResponse(message, 512));

        Assert.False(decoded.IsTruncated);
        Assert.Single(decoded.Answers);
        Assert.Empty(decoded.AdditionalRecords);
    }

    [Fact]
    public void Encode_EverySizeLimit_KeepsTheAnswersOrSetsTheTruncatedFlag()
    {
        var message = CreateResponseWithAnswer("example.com", DnsQueryType.A, new DnsARecordData { Address = IPAddress.Parse("192.0.2.1") });
        message.EdnsOptions = new DnsEdnsOptions();
        message.Authorities.Add(CreateRecord("example.com", DnsQueryType.NS, new DnsNsRecordData { NameServer = "ns.example.net" }));
        message.AdditionalRecords.Add(CreateRecord("ns.example.net", DnsQueryType.A, new DnsARecordData { Address = IPAddress.Loopback }));
        var fullSize = DnsMessageEncoder.EncodeResponse(message).Length;

        for (var maxSize = 12 + 17 + 11; maxSize <= fullSize; maxSize++)
        {
            var bytes = DnsMessageEncoder.EncodeResponse(message, maxSize);
            Assert.HasCountLessThanOrEqual(maxSize, bytes);

            var decoded = DnsMessageEncoder.DecodeQuery(bytes);
            Assert.NotNull(decoded.EdnsOptions);
            Assert.Equal(maxSize < fullSize - 16, decoded.IsTruncated);
            Assert.HasCount(decoded.IsTruncated ? 0 : 1, decoded.Answers);
            Assert.HasCount(decoded.IsTruncated ? 0 : 1, decoded.Authorities);
            Assert.HasCount(maxSize == fullSize ? 1 : 0, decoded.AdditionalRecords);
        }
    }

    [Theory]
    [InlineData("child.example.com", "ns.child.example.com", true)]
    [InlineData("child.example.com.", "NS.Child.example.com", true)]
    [InlineData("child.example.com", "child.example.com", true)]
    [InlineData("child.example.com", "ns.otherchild.example.com", false)]
    [InlineData("child.example.com", "ns.example.com", false)]
    public void Encode_MissingGlueOfAReferral_SetsTheTruncatedFlag(string zone, string nameServer, bool expectedTruncated)
    {
        // RFC 9471: the client cannot find the address of a name server of the delegated zone elsewhere
        var message = new DnsMessage { Id = 1, IsResponse = true };
        message.Questions.Add(new DnsQuestion("www.child.example.com", DnsQueryType.A));
        message.Authorities.Add(CreateRecord(zone, DnsQueryType.NS, new DnsNsRecordData { NameServer = nameServer }));
        for (var i = 0; i < 40; i++)
        {
            message.AdditionalRecords.Add(CreateRecord(nameServer, DnsQueryType.A, new DnsARecordData { Address = IPAddress.Loopback }));
        }

        var decoded = DnsMessageEncoder.DecodeQuery(DnsMessageEncoder.EncodeResponse(message, 512));

        Assert.Equal(expectedTruncated, decoded.IsTruncated);
        Assert.Single(decoded.Authorities);
        Assert.Empty(decoded.AdditionalRecords);
    }

    [Fact]
    public void Encode_TruncatedResponse_DoesNotModifyTheMessage()
    {
        var message = CreateResponseWithAnswer("example.com", DnsQueryType.A, new DnsARecordData { Address = IPAddress.Loopback });
        for (var i = 0; i < 100; i++)
        {
            message.Answers.Add(CreateRecord("example.com", DnsQueryType.A, new DnsARecordData { Address = IPAddress.Loopback }));
            message.Authorities.Add(CreateRecord("example.com", DnsQueryType.NS, new DnsNsRecordData { NameServer = "ns.example.com" }));
            message.AdditionalRecords.Add(CreateRecord("ns.example.com", DnsQueryType.A, new DnsARecordData { Address = IPAddress.Loopback }));
        }

        var expected = DnsMessageEncoder.EncodeResponse(message);

        // A handler can return the same message for several queries, over several transports at once
        Parallel.For(0, 100, i =>
        {
            var isUdp = i % 2 is 0;
            var bytes = DnsMessageEncoder.EncodeResponse(message, isUdp ? 512 : DnsMessageEncoder.MaxMessageSize);
            if (isUdp)
            {
                Assert.True(DnsMessageEncoder.DecodeQuery(bytes).IsTruncated);
            }
            else
            {
                Assert.Equal(expected, bytes);
            }
        });

        Assert.False(message.IsTruncated);
        Assert.HasCount(1, message.Questions);
        Assert.Equal(expected, DnsMessageEncoder.EncodeResponse(message));
    }

    [Fact]
    public void Encode_ResponseWithAnOverLongQuestion_DropsTheQuestionToFit()
    {
        var message = new DnsMessage { Id = 1, IsResponse = true };
        for (var i = 0; i < 20; i++)
        {
            message.Questions.Add(new DnsQuestion($"{new string('a', 60)}{i}.example.com", DnsQueryType.A));
        }

        var bytes = DnsMessageEncoder.EncodeResponse(message, 512);

        Assert.HasCountLessThanOrEqual(512, bytes);
        Assert.True(DnsMessageEncoder.DecodeQuery(bytes).IsTruncated);
    }

    [Fact]
    public void Encode_NonAsciiDomainName_ThrowsInsteadOfCorruptingIt()
    {
        var message = new DnsMessage { Id = 1 };
        message.Questions.Add(new DnsQuestion("café.example.com", DnsQueryType.A));

        var exception = Assert.Throws<DnsProtocolException>(() => DnsMessageEncoder.EncodeResponse(message));
        Assert.Contains("punycode", exception.Message);
    }

    [Fact]
    public void Encode_NameWithSpaceAndBackslash_WritesTheCharactersAsTheyAre()
    {
        // A name is its labels joined with dots, without the escape sequences of the presentation format (RFC 1035 5.1):
        // a backslash is a backslash, so "a\.b" is the label "a\" followed by the label "b"
        var message = new DnsMessage { Id = 1, IsResponse = true };
        message.Answers.Add(new DnsResourceRecord
        {
            Name = "My Printer._ipp._tcp.local",
            Type = DnsQueryType.PTR,
            Class = DnsQueryClass.IN,
            TimeToLive = 300,
            Data = new DnsPtrRecordData { DomainName = @"a\.b\032c" },
        });

        var bytes = DnsMessageEncoder.EncodeResponse(message);

        byte[] expected =
        [
            0x00, 0x01, 0x80, 0x00, 0x00, 0x00, 0x00, 0x01, 0x00, 0x00, 0x00, 0x00,
            10, .. "My Printer"u8, 4, .. "_ipp"u8, 4, .. "_tcp"u8, 5, .. "local"u8, 0,
            0x00, 0x0C, 0x00, 0x01, 0x00, 0x00, 0x01, 0x2C, 0x00, 11,
            2, .. @"a\"u8, 6, .. @"b\032c"u8, 0,
        ];
        Assert.Equal(expected, bytes);

        var decoded = DnsMessageEncoder.DecodeQuery(bytes);
        Assert.Equal("My Printer._ipp._tcp.local", decoded.Answers[0].Name);
        Assert.Equal(@"a\.b\032c", Assert.IsType<DnsPtrRecordData>(decoded.Answers[0].Data).DomainName);
    }

    [Fact]
    public void Encode_DomainNameLongerThan255Bytes_Throws()
    {
        var message = new DnsMessage { Id = 1 };
        message.Questions.Add(new DnsQuestion(string.Join('.', Enumerable.Repeat(new string('a', 63), 8)), DnsQueryType.A));

        Assert.Throws<DnsProtocolException>(() => DnsMessageEncoder.EncodeResponse(message));
    }

    [Fact]
    public void Encode_RepeatedNames_AreCompressed()
    {
        const string Name = "a-fairly-long-label.another-long-label.example.com";

        var message = new DnsMessage { Id = 1, IsResponse = true };
        message.Questions.Add(new DnsQuestion(Name, DnsQueryType.A));
        for (var i = 0; i < 10; i++)
        {
            message.Answers.Add(new DnsResourceRecord
            {
                Name = Name,
                Type = DnsQueryType.A,
                Class = DnsQueryClass.IN,
                TimeToLive = 300,
                Data = new DnsARecordData { Address = IPAddress.Loopback },
            });
        }

        var bytes = DnsMessageEncoder.EncodeResponse(message);

        // Without compression the name alone would take 11 * 51 bytes.
        Assert.HasCountLessThan(250, bytes, "the names were not compressed");

        var decoded = DnsMessageEncoder.DecodeQuery(bytes);
        Assert.Equal(Name, decoded.Questions[0].Name);
        Assert.HasCount(10, decoded.Answers);
        Assert.All(decoded.Answers, record => Assert.Equal(Name, record.Name));
    }

    [Fact]
    public void Encode_CompressedNamesInsideRecordData_RoundTrip()
    {
        var message = new DnsMessage { Id = 1, IsResponse = true };
        message.Questions.Add(new DnsQuestion("example.com", DnsQueryType.MX));
        message.Answers.Add(new DnsResourceRecord
        {
            Name = "example.com",
            Type = DnsQueryType.MX,
            Class = DnsQueryClass.IN,
            TimeToLive = 300,
            Data = new DnsMxRecordData { Preference = 10, Exchange = "mail.example.com" },
        });
        message.Answers.Add(new DnsResourceRecord
        {
            Name = "example.com",
            Type = DnsQueryType.NS,
            Class = DnsQueryClass.IN,
            TimeToLive = 300,
            Data = new DnsNsRecordData { NameServer = "ns1.example.com" },
        });

        var decoded = DnsMessageEncoder.DecodeQuery(DnsMessageEncoder.EncodeResponse(message));

        Assert.Equal("mail.example.com", Assert.IsType<DnsMxRecordData>(decoded.Answers[0].Data).Exchange);
        Assert.Equal("ns1.example.com", Assert.IsType<DnsNsRecordData>(decoded.Answers[1].Data).NameServer);
    }

    [Fact]
    public void Encode_TypicalResponse_ProducesTheExpectedBytes()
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
        message.Answers.Add(new DnsResourceRecord { Name = "www.example.com", Type = DnsQueryType.CNAME, TimeToLive = 300, Data = new DnsCnameRecordData { CanonicalName = "web.EXAMPLE.com" } });
        message.Answers.Add(new DnsResourceRecord { Name = "web.example.com", Type = DnsQueryType.CNAME, TimeToLive = 300, Data = new DnsCnameRecordData { CanonicalName = "edge.cdn.example.net." } });
        message.Answers.Add(new DnsResourceRecord { Name = "edge.cdn.example.net", Type = DnsQueryType.A, TimeToLive = 60, Data = new DnsARecordData { Address = IPAddress.Parse("192.0.2.1") } });
        message.Answers.Add(new DnsResourceRecord { Name = "edge.cdn.example.net", Type = DnsQueryType.AAAA, TimeToLive = 60, Data = new DnsAaaaRecordData { Address = IPAddress.Parse("2001:db8::1") } });
        message.Authorities.Add(new DnsResourceRecord { Name = "example.com", Type = DnsQueryType.MX, TimeToLive = 3600, Data = new DnsMxRecordData { Preference = 10, Exchange = "mail.example.com" } });
        message.Authorities.Add(new DnsResourceRecord { Name = "example.com", Type = DnsQueryType.MX, TimeToLive = 3600, Data = new DnsMxRecordData { Preference = 20, Exchange = "backup-mail.example.org" } });

        var bytes = DnsMessageEncoder.EncodeResponse(message);

        Assert.Equal("12348180000100040002000103777777076578616D706C6503636F6D0000010001C00C000500010000012C000603776562C010C02D000500010000012C001604656467650363646E076578616D706C65036E657400C03F000100010000003C0004C0000201C03F001C00010000003C001020010DB8000000000000000000000001C010000F000100000E100009000A046D61696CC010C010000F000100000E10001B00140B6261636B75702D6D61696C076578616D706C65036F72670000002904D0000000000000", Convert.ToHexString(bytes));

        var decoded = DnsMessageEncoder.DecodeQuery(bytes);
        Assert.Equal("www.example.com", decoded.Questions[0].Name);
        Assert.Equal("web.example.com", Assert.IsType<DnsCnameRecordData>(decoded.Answers[0].Data).CanonicalName);
        Assert.Equal("edge.cdn.example.net", Assert.IsType<DnsCnameRecordData>(decoded.Answers[1].Data).CanonicalName);
        Assert.Equal(IPAddress.Parse("192.0.2.1"), Assert.IsType<DnsARecordData>(decoded.Answers[2].Data).Address);
        Assert.Equal(IPAddress.Parse("2001:db8::1"), Assert.IsType<DnsAaaaRecordData>(decoded.Answers[3].Data).Address);
        Assert.Equal("example.com", decoded.Authorities[0].Name);
        Assert.Equal("mail.example.com", Assert.IsType<DnsMxRecordData>(decoded.Authorities[0].Data).Exchange);
        Assert.Equal("backup-mail.example.org", Assert.IsType<DnsMxRecordData>(decoded.Authorities[1].Data).Exchange);
    }

    [Fact]
    public void WriteCompressibleDomainName_SameNameWithAnotherCase_IsCompressed()
    {
        var bytes = WriteCompressibleNames("www.example.com", "WWW.Example.COM");

        Assert.Equal("03777777076578616D706C6503636F6D00C000", Convert.ToHexString(bytes));
    }

    [Fact]
    public void WriteCompressibleDomainName_SuffixBehindPointers_IsCompressed()
    {
        // "www.example.com" ends with a pointer to "example.com", and "mail.www.example.com" with a pointer to "www.example.com":
        // the last names point to names that end with a chain of pointers
        var bytes = WriteCompressibleNames("example.com", "www.example.com", "mail.www.example.com", "a.MAIL.www.Example.com", "WWW.example.com", "b.mail.WWW.example.COM");

        Assert.Equal("076578616D706C6503636F6D00" + "03777777C000" + "046D61696CC00D" + "0161C013" + "C00D" + "0162C013", Convert.ToHexString(bytes));
    }

    [Fact]
    public void WriteCompressibleDomainName_NameAfterMaxPointerOffset_IsNotAPointerTarget()
    {
        var writer = new DnsWireWriter();
        try
        {
            writer.WriteCompressibleDomainName("example.com");
            writer.WriteBytes(new byte[0x4000 - writer.Position]);
            writer.WriteCompressibleDomainName("www.example.com");
            writer.WriteCompressibleDomainName("www.example.com");
            writer.WriteCompressibleDomainName("EXAMPLE.com");

            Assert.Equal("076578616D706C6503636F6D00", Convert.ToHexString(writer.ToArray().AsSpan(0, 13)));
            Assert.Equal("03777777C000" + "03777777C000" + "C000", Convert.ToHexString(writer.ToArray().AsSpan(0x4000)));
        }
        finally
        {
            writer.Dispose();
        }
    }

    [Fact]
    public void WriteCompressibleDomainName_ManyDistinctSuffixes_AreAllCompressed()
    {
        var writer = new DnsWireWriter();
        try
        {
            var offsets = new int[100];
            for (var i = 0; i < offsets.Length; i++)
            {
                offsets[i] = writer.Position;
                writer.WriteCompressibleDomainName($"name{i}.sub{i % 7}.example.com");
            }

            for (var i = offsets.Length - 1; i >= 0; i--)
            {
                var position = writer.Position;
                writer.WriteCompressibleDomainName($"NAME{i}.Sub{i % 7}.example.com");
                Assert.Equal(position + 2, writer.Position);
                Assert.Equal((ushort)(0xC000 | offsets[i]), BinaryPrimitives.ReadUInt16BigEndian(writer.ToArray().AsSpan(position)));
            }
        }
        finally
        {
            writer.Dispose();
        }
    }

    [Theory]
    [InlineData("example.com", "example.co", "076578616D706C6503636F6D00" + "076578616D706C6502636F00")]
    [InlineData("example.co", "example.com", "076578616D706C6502636F00" + "076578616D706C6503636F6D00")]
    [InlineData("example.com", "example.comm", "076578616D706C6503636F6D00" + "076578616D706C6504636F6D6D00")]
    [InlineData("a.b.c", "a.b", "01610162016300" + "0161016200")]
    [InlineData("a.b", "a.b.c", "0161016200" + "01610162016300")]
    [InlineData("a.b.c", "b.c", "01610162016300" + "C002")]
    [InlineData("a.b.c", "x.a.b", "01610162016300" + "01780161016200")]
    public void WriteCompressibleDomainName_NearMatch_IsNotCompressed(string first, string second, string expected)
    {
        Assert.Equal(expected, Convert.ToHexString(WriteCompressibleNames(first, second)));
    }

    [Fact]
    public void WriteCompressibleDomainName_SuffixWithTrailingDot_OnlyMatchesSuffixWithTrailingDot()
    {
        // A name ending with two dots keeps one once the trailing dot is removed: its suffixes end with a dot, and only
        // match the suffixes of names that end with two dots, although both are written with the same labels.
        var bytes = WriteCompressibleNames("a.b..", "x.b..", "y.b", "a.b", "a.B..");

        Assert.Equal("0161016200" + "0178C002" + "0179016200" + "0161C00B" + "C000", Convert.ToHexString(bytes));
    }

    [Theory]
    [InlineData("s.example.com", "ſ.example.com")]
    [InlineData("k.example.com", "K.example.com")]
    [InlineData("i.example.com", "ı.example.com")]
    [InlineData("I.example.com", "İ.example.com")]
    public void WriteCompressibleDomainName_NonAsciiLookalike_IsNotCompressed(string first, string second)
    {
        Assert.Throws<DnsProtocolException>(() => WriteCompressibleNames(first, second));
    }

    [Fact]
    public void Decode_DomainNameOf255Bytes_IsDecoded()
    {
        // 3 labels of 63 bytes, 1 label of 61 bytes and the root label: 255 bytes, the longest name allowed
        var expectedName = string.Join('.', new string('a', 63), new string('b', 63), new string('c', 63), new string('d', 61));
        var name = new List<byte>();
        foreach (var label in expectedName.Split('.'))
        {
            name.Add((byte)label.Length);
            name.AddRange(Encoding.ASCII.GetBytes(label));
        }

        name.Add(0);
        Assert.HasCount(255, name);

        byte[] message = [0x12, 0x34, 0x01, 0x00, 0x00, 0x01, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, .. name, 0x00, 0x01, 0x00, 0x01];

        var decoded = DnsMessageEncoder.DecodeQuery(message);
        Assert.Equal(expectedName, decoded.Questions[0].Name);
        Assert.Equal(DnsQueryType.A, decoded.Questions[0].Type);
        Assert.Equal(message, DnsMessageEncoder.EncodeResponse(decoded));
    }

    private static byte[] CreateMessageWithPointerChain(int pointerCount)
    {
        // A root question, a record of an unknown type whose data holds the name "example" followed by a chain of
        // pointers each pointing at the previous one, and a record whose name points at the end of the chain.
        var message = new List<byte> { 0x12, 0x34, 0x01, 0x00, 0x00, 0x01, 0x00, 0x00, 0x00, 0x00, 0x00, 0x02, 0x00, 0x00, 0x01, 0x00, 0x01 };
        message.AddRange([0x00, 0xFF, 0x00, 0x00, 0x01, 0x00, 0x00, 0x00, 0x00]);
        var rdataLengthPosition = message.Count;
        message.AddRange([0x00, 0x00]);
        var rdataStart = message.Count;
        var previous = message.Count;
        message.Add(7);
        message.AddRange("example"u8.ToArray());
        message.Add(0);
        for (var i = 0; i < pointerCount; i++)
        {
            var current = message.Count;
            message.Add((byte)(0xC0 | (previous >> 8)));
            message.Add((byte)previous);
            previous = current;
        }

        var rdataLength = message.Count - rdataStart;
        message[rdataLengthPosition] = (byte)(rdataLength >> 8);
        message[rdataLengthPosition + 1] = (byte)rdataLength;

        message.Add((byte)(0xC0 | (previous >> 8)));
        message.Add((byte)previous);
        message.AddRange([0xFF, 0x00, 0x00, 0x01, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00]);
        return [.. message];
    }

    private static byte[] WriteCompressibleNames(params string[] names)
    {
        var writer = new DnsWireWriter();
        try
        {
            foreach (var name in names)
            {
                writer.WriteCompressibleDomainName(name);
            }

            return writer.ToArray();
        }
        finally
        {
            writer.Dispose();
        }
    }

    private static byte[] CreateMessageWithAdditionalRecords(byte responseCode, params byte[][] records)
    {
        return [0x12, 0x34, 0x80, responseCode, 0, 0, 0, 0, 0, 0, 0, (byte)records.Length, .. records.SelectMany(record => record)];
    }

    private static byte[] CreateARecord(byte lastAddressByte) => [0, 0, 1, 0, 1, 0, 0, 0, 60, 0, 4, 192, 0, 2, lastAddressByte];

    private static byte[] CreateOptRecord(ushort recordClass, uint timeToLive, byte[] data)
    {
        var record = new byte[11 + data.Length];
        BinaryPrimitives.WriteUInt16BigEndian(record.AsSpan(1), (ushort)DnsQueryType.OPT);
        BinaryPrimitives.WriteUInt16BigEndian(record.AsSpan(3), recordClass);
        BinaryPrimitives.WriteUInt32BigEndian(record.AsSpan(5), timeToLive);
        BinaryPrimitives.WriteUInt16BigEndian(record.AsSpan(9), (ushort)data.Length);
        data.CopyTo(record, 11);
        return record;
    }

    private static string FormatRecord(DnsResourceRecord record) => record.Data switch
    {
        DnsARecordData a => $"{record.Type} {a.Address}",
        DnsOptRecordData opt => $"{record.Type} {(ushort)record.Class} {record.TimeToLive} {string.Join(',', opt.Options.Select(option => $"{option.Code}:{Convert.ToHexString(option.Data)}"))}",
        _ => throw new InvalidOperationException($"Unexpected record type {record.Type}"),
    };

    private static DnsResourceRecord CreateRecord(string name, DnsQueryType type, DnsResourceRecordData data)
    {
        return new DnsResourceRecord { Name = name, Type = type, TimeToLive = 300, Data = data };
    }

    private static DnsMessage CreateSimpleQuery(string name, DnsQueryType type)
    {
        var message = new DnsMessage { Id = 1 };
        message.Questions.Add(new DnsQuestion(name, type));

        return message;
    }

    private static DnsMessage CreateResponseWithAnswer(string name, DnsQueryType type, DnsResourceRecordData data)
    {
        var message = new DnsMessage
        {
            Id = 1,
            IsResponse = true,
            ResponseCode = DnsResponseCode.NoError,
        };
        message.Questions.Add(new DnsQuestion(name, type));
        message.Answers.Add(new DnsResourceRecord
        {
            Name = name,
            Type = type,
            Class = DnsQueryClass.IN,
            TimeToLive = 300,
            Data = data,
        });

        return message;
    }
}
