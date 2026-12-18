using System.Net;
using System.Security.Cryptography;
using Meziantou.Framework.DnsClient.Internal;
using Meziantou.Framework.DnsClient.Query;
using Meziantou.Framework.DnsClient.Response;
using Meziantou.Framework.DnsClient.Response.Records;
using DnsResponseCode = Meziantou.Framework.DnsClient.Response.DnsResponseCode;

namespace Meziantou.Framework.DnsClient.Protocol;

internal static class DnsMessageEncoder
{
    public static byte[] EncodeQuery(DnsQueryMessage query, out ushort id)
    {
        return EncodeQuery(query, out id, cookie: default, incrementalTransferSerial: null);
    }

    /// <param name="query">The query.</param>
    /// <param name="id">The identifier of the encoded message.</param>
    /// <param name="cookie">The COOKIE option to add to the OPT record (RFC 7873), or empty.</param>
    /// <param name="incrementalTransferSerial">
    /// For an IXFR query, the serial of the version of the zone the client has: RFC 1995 section 3 sends it as an SOA
    /// record in the authority section.
    /// </param>
    public static byte[] EncodeQuery(DnsQueryMessage query, out ushort id, ReadOnlySpan<byte> cookie, uint? incrementalTransferSerial)
    {
        using var writer = new DnsWireWriter(512);

        // The query ID is the only thing an off-path attacker has to guess, so it must come from a CSPRNG rather
        // than from a predictable PRNG such as Random.Shared.
        id = query.Id ?? (ushort)RandomNumberGenerator.GetInt32(0, ushort.MaxValue + 1);

        // Header
        writer.WriteUInt16(id);

        ushort flags = 0;
        // QR = 0 (query)
        flags |= (ushort)(((byte)query.OpCode & 0x0F) << 11);
        if (query.RecursionDesired)
            flags |= 1 << 8;
        if (query.CheckingDisabled)
            flags |= 1 << 4;

        writer.WriteUInt16(flags);
        writer.WriteUInt16((ushort)query.Questions.Count); // QDCOUNT
        writer.WriteUInt16(0); // ANCOUNT
        writer.WriteUInt16(incrementalTransferSerial is null ? (ushort)0 : (ushort)1); // NSCOUNT

        var hasEdns = query.EdnsOptions is not null;
        writer.WriteUInt16(hasEdns ? (ushort)1 : (ushort)0); // ARCOUNT

        // Questions
        foreach (var question in query.Questions)
        {
            writer.WriteDomainName(question.Name);
            writer.WriteUInt16((ushort)question.Type);
            writer.WriteUInt16((ushort)question.QueryClass);
        }

        if (incrementalTransferSerial is { } serial)
        {
            if (query.Questions.Count is 0)
                throw new ArgumentException("An IXFR query needs a question.", nameof(query));

            // Only the serial matters: the names and timers of the SOA record are not used
            writer.WriteDomainName(query.Questions[0].Name);
            writer.WriteUInt16((ushort)DnsQueryType.SOA);
            writer.WriteUInt16((ushort)query.Questions[0].QueryClass);
            writer.WriteUInt32(0); // TTL
            writer.WriteUInt16(22); // RDLENGTH
            writer.WriteByte(0); // MNAME: root
            writer.WriteByte(0); // RNAME: root
            writer.WriteUInt32(serial);
            writer.WriteUInt32(0); // REFRESH
            writer.WriteUInt32(0); // RETRY
            writer.WriteUInt32(0); // EXPIRE
            writer.WriteUInt32(0); // MINIMUM
        }

        // EDNS(0) OPT record in Additional section
        if (query.EdnsOptions is { } edns)
        {
            writer.WriteByte(0); // NAME: root domain
            writer.WriteUInt16((ushort)DnsQueryType.OPT); // TYPE: OPT (41)
            writer.WriteUInt16(edns.UdpPayloadSize); // CLASS: UDP payload size
            writer.WriteByte(edns.ExtendedRCode); // Extended RCODE
            writer.WriteByte(edns.Version); // EDNS version
            ushort ednsFlags = 0;
            if (edns.DnssecOk)
                ednsFlags |= 0x8000; // DO flag
            writer.WriteUInt16(ednsFlags); // EDNS flags
            if (cookie.IsEmpty)
            {
                writer.WriteUInt16(0); // RDLENGTH: no options data
            }
            else
            {
                writer.WriteUInt16((ushort)(cookie.Length + 4)); // RDLENGTH
                writer.WriteUInt16(DnsCookies.OptionCode);
                writer.WriteUInt16((ushort)cookie.Length);
                writer.WriteBytes(cookie);
            }
        }

        return writer.ToArray();
    }

    /// <param name="ageInSeconds">
    /// How long the message has already been cached before reaching us. Record TTLs are reduced by this amount so a
    /// response replayed from an HTTP cache does not look freshly resolved.
    /// </param>
    public static DnsResponseMessage DecodeResponse(ReadOnlySpan<byte> data, bool preserveRawRecordData = false, uint ageInSeconds = 0)
    {
        if (data.Length < 12)
            throw new DnsProtocolException("DNS message is too short (minimum 12 bytes for header).");

        var nameCache = default(DnsNameCache);
        return DecodeResponse(new DnsWireReader(data, ref nameCache), preserveRawRecordData, ageInSeconds);
    }

    /// <summary>Decodes the response <paramref name="reader"/> is at the start of.</summary>
    internal static DnsResponseMessage DecodeResponse(DnsWireReader reader, bool preserveRawRecordData, uint ageInSeconds)
    {
        // Header
        var header = new DnsResponseHeader
        {
            Id = reader.ReadUInt16(),
        };

        var flags = reader.ReadUInt16();
        header.IsResponse = (flags & 0x8000) != 0;
        header.OpCode = (DnsOpCode)((flags >> 11) & 0x0F);
        header.IsAuthoritative = (flags & 0x0400) != 0;
        header.IsTruncated = (flags & 0x0200) != 0;
        header.RecursionDesired = (flags & 0x0100) != 0;
        header.RecursionAvailable = (flags & 0x0080) != 0;
        header.AuthenticatedData = (flags & 0x0020) != 0;
        header.CheckingDisabled = (flags & 0x0010) != 0;
        header.ResponseCode = (DnsResponseCode)(flags & 0x000F);

        header.QuestionCount = reader.ReadUInt16();
        header.AnswerCount = reader.ReadUInt16();
        header.AuthorityCount = reader.ReadUInt16();
        header.AdditionalCount = reader.ReadUInt16();

        var response = new DnsResponseMessage(header);

        // Questions
        var questions = new List<DnsQuestion>(header.QuestionCount);
        for (var i = 0; i < header.QuestionCount; i++)
        {
            var name = reader.ReadDomainName();
            var type = (DnsQueryType)reader.ReadUInt16();
            var queryClass = (DnsQueryClass)reader.ReadUInt16();
            questions.Add(new DnsQuestion(name, type, queryClass));
        }

        response.Questions = questions;

        // Answer, Authority, Additional sections
        response.Answers = ReadRecords(ref reader, header.AnswerCount, preserveRawRecordData, ageInSeconds);
        response.Authorities = ReadRecords(ref reader, header.AuthorityCount, preserveRawRecordData, ageInSeconds);
        var additionalRecords = ReadRecords(ref reader, header.AdditionalCount, preserveRawRecordData, ageInSeconds);
        response.AdditionalRecords = additionalRecords;

        // RFC 6891 6.1.3: the full RCODE is the OPT record's extended bits followed by the header's four bits.
        // Without this, BADVERS (16) and every other extended code decodes as the header's low nibble - BADVERS
        // would look like NoError.
        foreach (var record in additionalRecords)
        {
            if (record is DnsOptRecord opt)
            {
                if (opt.ExtendedRCode is not 0)
                {
                    header.ResponseCode = (DnsResponseCode)((opt.ExtendedRCode << 4) | (flags & 0x000F));
                }

                break;
            }
        }

        return response;
    }

    private static List<DnsRecord> ReadRecords(ref DnsWireReader reader, ushort count, bool preserveRawRecordData, uint ageInSeconds)
    {
        var records = new List<DnsRecord>(count);
        for (var i = 0; i < count; i++)
        {
            var recordStart = reader.Position;
            var name = reader.ReadDomainName();
            var type = (DnsQueryType)reader.ReadUInt16();
            var recordClass = (DnsQueryClass)reader.ReadUInt16();
            var ttl = reader.ReadUInt32();
            var rdLength = reader.ReadUInt16();

            var rdataStart = reader.Position;

            // Parse RDATA through a reader bounded to exactly rdLength bytes, so a length field inside the record
            // cannot reach into the following record and silently desynchronize the rest of the message.
            var rdataReader = reader.ReadWindow(rdLength);
            var record = ParseRecord(ref rdataReader, type, rdLength);

            record.Name = name;
            record.RecordType = type;
            record.RecordClass = recordClass;
            // RFC 6891 6.1.3: an OPT record's TTL field is not a lifetime but the extended RCODE, the EDNS version and
            // the EDNS flags, so it must be kept exactly as it came off the wire.
            record.TimeToLive = type is DnsQueryType.OPT ? ttl : ttl - Math.Min(ttl, ageInSeconds);
            record.DataLength = rdLength;
            if (preserveRawRecordData)
            {
                record.RawData = reader.GetBytes(rdataStart, rdLength).ToArray();
            }

            if (record is DnsOptRecord optRecord)
            {
                optRecord.UdpPayloadSize = (ushort)recordClass;
                optRecord.ExtendedRCode = (byte)(ttl >> 24);
                optRecord.EdnsVersion = (byte)(ttl >> 16);
                optRecord.DnssecOk = ((ushort)ttl & 0x8000) != 0;
            }
            else if (record is DnsTsigRecord tsigRecord)
            {
                tsigRecord.MessageOffset = recordStart;
            }

            records.Add(record);
        }

        return records;
    }

    private static DnsRecord ParseRecord(ref DnsWireReader reader, DnsQueryType type, ushort rdLength)
    {
        return type switch
        {
            DnsQueryType.A => ParseARecord(ref reader),
            DnsQueryType.AAAA => ParseAaaaRecord(ref reader),
            DnsQueryType.CNAME => ParseCnameRecord(ref reader),
            DnsQueryType.MX => ParseMxRecord(ref reader),
            DnsQueryType.NS => ParseNsRecord(ref reader),
            DnsQueryType.PTR => ParsePtrRecord(ref reader),
            DnsQueryType.SOA => ParseSoaRecord(ref reader),
            DnsQueryType.SRV => ParseSrvRecord(ref reader),
            DnsQueryType.TXT => ParseTxtRecord(ref reader, rdLength),
            DnsQueryType.CAA => ParseCaaRecord(ref reader, rdLength),
            DnsQueryType.NAPTR => ParseNaptrRecord(ref reader),
            // CDNSKEY and CDS are wire-identical to DNSKEY and DS (RFC 7344).
            DnsQueryType.DNSKEY or DnsQueryType.CDNSKEY => ParseDnskeyRecord(ref reader, rdLength),
            DnsQueryType.DS or DnsQueryType.CDS => ParseDsRecord(ref reader, rdLength),
            DnsQueryType.RRSIG => ParseRrsigRecord(ref reader, rdLength),
            DnsQueryType.NSEC => ParseNsecRecord(ref reader, rdLength),
            DnsQueryType.NSEC3 => ParseNsec3Record(ref reader, rdLength),
            DnsQueryType.NSEC3PARAM => ParseNsec3ParamRecord(ref reader),
            DnsQueryType.TLSA => ParseTlsaRecord(ref reader, rdLength),
            DnsQueryType.SSHFP => ParseSshfpRecord(ref reader, rdLength),
            DnsQueryType.SVCB or DnsQueryType.HTTPS => ParseSvcbRecord(ref reader, rdLength),
            DnsQueryType.LOC => ParseLocRecord(ref reader),
            DnsQueryType.HINFO => ParseHinfoRecord(ref reader),
            DnsQueryType.RP => ParseRpRecord(ref reader),
            DnsQueryType.DNAME => ParseDnameRecord(ref reader),
            DnsQueryType.OPT => ParseOptRecord(ref reader, rdLength),
            DnsQueryType.URI => ParseUriRecord(ref reader, rdLength),
            DnsQueryType.TSIG => ParseTsigRecord(ref reader),
            _ => ParseUnknownRecord(ref reader, rdLength),
        };
    }

    private static DnsARecord ParseARecord(ref DnsWireReader reader)
    {
        var bytes = reader.ReadBytes(4);
        return new DnsARecord { Address = new IPAddress(bytes) };
    }

    private static DnsAaaaRecord ParseAaaaRecord(ref DnsWireReader reader)
    {
        var bytes = reader.ReadBytes(16);
        return new DnsAaaaRecord { Address = new IPAddress(bytes) };
    }

    private static DnsCnameRecord ParseCnameRecord(ref DnsWireReader reader)
    {
        return new DnsCnameRecord { CanonicalName = reader.ReadDomainName() };
    }

    private static DnsMxRecord ParseMxRecord(ref DnsWireReader reader)
    {
        return new DnsMxRecord
        {
            Preference = reader.ReadUInt16(),
            Exchange = reader.ReadDomainName(),
        };
    }

    private static DnsNsRecord ParseNsRecord(ref DnsWireReader reader)
    {
        return new DnsNsRecord { NameServer = reader.ReadDomainName() };
    }

    private static DnsPtrRecord ParsePtrRecord(ref DnsWireReader reader)
    {
        return new DnsPtrRecord { DomainName = reader.ReadDomainName() };
    }

    private static DnsSoaRecord ParseSoaRecord(ref DnsWireReader reader)
    {
        return new DnsSoaRecord
        {
            PrimaryNameServer = reader.ReadDomainName(),
            ResponsibleMailbox = reader.ReadDomainName(),
            Serial = reader.ReadUInt32(),
            Refresh = reader.ReadInt32(),
            Retry = reader.ReadInt32(),
            Expire = reader.ReadInt32(),
            Minimum = reader.ReadUInt32(),
        };
    }

    private static DnsSrvRecord ParseSrvRecord(ref DnsWireReader reader)
    {
        return new DnsSrvRecord
        {
            Priority = reader.ReadUInt16(),
            Weight = reader.ReadUInt16(),
            Port = reader.ReadUInt16(),
            Target = reader.ReadDomainName(),
        };
    }

    private static DnsTxtRecord ParseTxtRecord(ref DnsWireReader reader, ushort rdLength)
    {
        var texts = new List<string>();
        var endPosition = reader.Position + rdLength;
        while (reader.Position < endPosition)
        {
            var length = reader.ReadByte();
            var text = Encoding.UTF8.GetString(reader.ReadBytes(length));
            texts.Add(text);
        }

        return new DnsTxtRecord { Text = texts };
    }

    private static DnsCaaRecord ParseCaaRecord(ref DnsWireReader reader, ushort rdLength)
    {
        var flags = reader.ReadByte();
        var tagLength = reader.ReadByte();
        var tag = Encoding.ASCII.GetString(reader.ReadBytes(tagLength));
        var valueLength = rdLength - 2 - tagLength;
        var value = Encoding.ASCII.GetString(reader.ReadBytes(valueLength));

        return new DnsCaaRecord { Flags = flags, Tag = tag, Value = value };
    }

    private static DnsNaptrRecord ParseNaptrRecord(ref DnsWireReader reader)
    {
        var order = reader.ReadUInt16();
        var preference = reader.ReadUInt16();
        var flagsLength = reader.ReadByte();
        var flags = Encoding.ASCII.GetString(reader.ReadBytes(flagsLength));
        var servicesLength = reader.ReadByte();
        var services = Encoding.ASCII.GetString(reader.ReadBytes(servicesLength));
        var regexpLength = reader.ReadByte();
        var regexp = Encoding.UTF8.GetString(reader.ReadBytes(regexpLength));
        var replacement = reader.ReadDomainName();

        return new DnsNaptrRecord
        {
            Order = order,
            Preference = preference,
            Flags = flags,
            Services = services,
            Regexp = regexp,
            Replacement = replacement,
        };
    }

    private static DnsDnskeyRecord ParseDnskeyRecord(ref DnsWireReader reader, ushort rdLength)
    {
        var flags = reader.ReadUInt16();
        var protocol = reader.ReadByte();
        var algorithm = reader.ReadByte();
        var publicKey = reader.ReadBytes(rdLength - 4).ToArray();

        return new DnsDnskeyRecord
        {
            Flags = flags,
            Protocol = protocol,
            Algorithm = algorithm,
            PublicKey = publicKey,
        };
    }

    private static DnsDsRecord ParseDsRecord(ref DnsWireReader reader, ushort rdLength)
    {
        var keyTag = reader.ReadUInt16();
        var algorithm = reader.ReadByte();
        var digestType = reader.ReadByte();
        var digest = reader.ReadBytes(rdLength - 4).ToArray();

        return new DnsDsRecord
        {
            KeyTag = keyTag,
            Algorithm = algorithm,
            DigestType = digestType,
            Digest = digest,
        };
    }

    private static DnsRrsigRecord ParseRrsigRecord(ref DnsWireReader reader, ushort rdLength)
    {
        var startPosition = reader.Position;
        var typeCovered = (DnsQueryType)reader.ReadUInt16();
        var algorithm = reader.ReadByte();
        var labels = reader.ReadByte();
        var originalTtl = reader.ReadUInt32();
        var expiration = reader.ReadUInt32();
        var inception = reader.ReadUInt32();
        var keyTag = reader.ReadUInt16();
        var signerName = reader.ReadDomainName();
        var signatureLength = rdLength - (reader.Position - startPosition);
        var signature = reader.ReadBytes(signatureLength).ToArray();

        return new DnsRrsigRecord
        {
            TypeCovered = typeCovered,
            Algorithm = algorithm,
            Labels = labels,
            OriginalTtl = originalTtl,
            SignatureExpiration = expiration,
            SignatureInception = inception,
            KeyTag = keyTag,
            SignerName = signerName,
            Signature = signature,
        };
    }

    private static DnsNsecRecord ParseNsecRecord(ref DnsWireReader reader, ushort rdLength)
    {
        var startPosition = reader.Position;
        var nextDomainName = reader.ReadDomainName();
        var remaining = rdLength - (reader.Position - startPosition);
        var typeBitMaps = ParseTypeBitMaps(ref reader, remaining);

        return new DnsNsecRecord
        {
            NextDomainName = nextDomainName,
            TypeBitMaps = typeBitMaps,
        };
    }

    private static DnsNsec3Record ParseNsec3Record(ref DnsWireReader reader, ushort rdLength)
    {
        var startPosition = reader.Position;
        var hashAlgorithm = reader.ReadByte();
        var flags = reader.ReadByte();
        var iterations = reader.ReadUInt16();
        var saltLength = reader.ReadByte();
        var salt = reader.ReadBytes(saltLength).ToArray();
        var hashLength = reader.ReadByte();
        var nextHashedOwnerName = reader.ReadBytes(hashLength).ToArray();
        var remaining = rdLength - (reader.Position - startPosition);
        var typeBitMaps = ParseTypeBitMaps(ref reader, remaining);

        return new DnsNsec3Record
        {
            HashAlgorithm = hashAlgorithm,
            Flags = flags,
            Iterations = iterations,
            Salt = salt,
            NextHashedOwnerName = nextHashedOwnerName,
            TypeBitMaps = typeBitMaps,
        };
    }

    private static DnsNsec3ParamRecord ParseNsec3ParamRecord(ref DnsWireReader reader)
    {
        var hashAlgorithm = reader.ReadByte();
        var flags = reader.ReadByte();
        var iterations = reader.ReadUInt16();
        var saltLength = reader.ReadByte();
        var salt = reader.ReadBytes(saltLength).ToArray();

        return new DnsNsec3ParamRecord
        {
            HashAlgorithm = hashAlgorithm,
            Flags = flags,
            Iterations = iterations,
            Salt = salt,
        };
    }

    private static DnsTlsaRecord ParseTlsaRecord(ref DnsWireReader reader, ushort rdLength)
    {
        return new DnsTlsaRecord
        {
            CertificateUsage = reader.ReadByte(),
            Selector = reader.ReadByte(),
            MatchingType = reader.ReadByte(),
            CertificateAssociationData = reader.ReadBytes(rdLength - 3).ToArray(),
        };
    }

    private static DnsSshfpRecord ParseSshfpRecord(ref DnsWireReader reader, ushort rdLength)
    {
        return new DnsSshfpRecord
        {
            Algorithm = reader.ReadByte(),
            FingerprintType = reader.ReadByte(),
            Fingerprint = reader.ReadBytes(rdLength - 2).ToArray(),
        };
    }

    private static DnsSvcbRecord ParseSvcbRecord(ref DnsWireReader reader, ushort rdLength)
    {
        var startPosition = reader.Position;
        var priority = reader.ReadUInt16();
        var targetName = reader.ReadDomainName();

        var parameters = new List<DnsSvcParam>();
        var remaining = rdLength - (reader.Position - startPosition);
        while (remaining > 0)
        {
            var key = reader.ReadUInt16();
            var valueLength = reader.ReadUInt16();
            var value = reader.ReadBytes(valueLength).ToArray();
            parameters.Add(new DnsSvcParam { Key = key, Value = value });
            remaining -= 4 + valueLength;
        }

        return new DnsSvcbRecord
        {
            Priority = priority,
            TargetName = targetName,
            Parameters = parameters,
        };
    }

    private static DnsLocRecord ParseLocRecord(ref DnsWireReader reader)
    {
        return new DnsLocRecord
        {
            Version = reader.ReadByte(),
            Size = reader.ReadByte(),
            HorizontalPrecision = reader.ReadByte(),
            VerticalPrecision = reader.ReadByte(),
            Latitude = reader.ReadUInt32(),
            Longitude = reader.ReadUInt32(),
            Altitude = reader.ReadUInt32(),
        };
    }

    private static DnsHinfoRecord ParseHinfoRecord(ref DnsWireReader reader)
    {
        var cpuLength = reader.ReadByte();
        var cpu = Encoding.ASCII.GetString(reader.ReadBytes(cpuLength));
        var osLength = reader.ReadByte();
        var os = Encoding.ASCII.GetString(reader.ReadBytes(osLength));

        return new DnsHinfoRecord { Cpu = cpu, Os = os };
    }

    private static DnsRpRecord ParseRpRecord(ref DnsWireReader reader)
    {
        return new DnsRpRecord
        {
            Mailbox = reader.ReadDomainName(),
            TxtDomainName = reader.ReadDomainName(),
        };
    }

    private static DnsDnameRecord ParseDnameRecord(ref DnsWireReader reader)
    {
        return new DnsDnameRecord { Target = reader.ReadDomainName() };
    }

    private static DnsOptRecord ParseOptRecord(ref DnsWireReader reader, ushort rdLength)
    {
        var options = new List<DnsEdnsOption>();
        var endPosition = reader.Position + rdLength;
        while (reader.Position < endPosition)
        {
            var code = reader.ReadUInt16();
            var length = reader.ReadUInt16();
            var data = reader.ReadBytes(length).ToArray();
            options.Add(new DnsEdnsOption { Code = code, Data = data });
        }

        return new DnsOptRecord { Options = options };
    }

    private static DnsUriRecord ParseUriRecord(ref DnsWireReader reader, ushort rdLength)
    {
        var priority = reader.ReadUInt16();
        var weight = reader.ReadUInt16();
        var target = Encoding.UTF8.GetString(reader.ReadBytes(rdLength - 4));

        return new DnsUriRecord { Priority = priority, Weight = weight, Target = target };
    }

    private static DnsTsigRecord ParseTsigRecord(ref DnsWireReader reader)
    {
        // RFC 8945 section 4.2: the algorithm name must not be compressed
        var algorithm = reader.ReadUncompressedDomainName();
        var timeSigned = ((ulong)reader.ReadUInt16() << 32) | reader.ReadUInt32();
        var fudge = reader.ReadUInt16();
        var macLength = reader.ReadUInt16();
        var mac = reader.ReadBytes(macLength).ToArray();
        var originalId = reader.ReadUInt16();
        var error = (DnsResponseCode)reader.ReadUInt16();
        var otherLength = reader.ReadUInt16();
        var otherData = reader.ReadBytes(otherLength).ToArray();

        return new DnsTsigRecord
        {
            Algorithm = algorithm,
            TimeSigned = timeSigned,
            Fudge = fudge,
            Mac = mac,
            OriginalId = originalId,
            Error = error,
            OtherData = otherData,
        };
    }

    private static DnsUnknownRecord ParseUnknownRecord(ref DnsWireReader reader, ushort rdLength)
    {
        return new DnsUnknownRecord { Data = reader.ReadBytes(rdLength).ToArray() };
    }

    private static List<DnsQueryType> ParseTypeBitMaps(ref DnsWireReader reader, int length)
    {
        var types = new List<DnsQueryType>();
        var endPosition = reader.Position + length;

        while (reader.Position < endPosition)
        {
            var windowBlock = reader.ReadByte();
            var bitmapLength = reader.ReadByte();
            if (bitmapLength is 0 or > 32)
                throw new DnsProtocolException($"Invalid NSEC type bitmap window length: {bitmapLength}. It must be between 1 and 32 (RFC 4034 4.1.2).");

            var bitmap = reader.ReadBytes(bitmapLength);

            for (var i = 0; i < bitmapLength; i++)
            {
                for (var bit = 0; bit < 8; bit++)
                {
                    if ((bitmap[i] & (1 << (7 - bit))) != 0)
                    {
                        var typeValue = (windowBlock * 256) + (i * 8) + bit;
                        types.Add((DnsQueryType)typeValue);
                    }
                }
            }
        }

        return types;
    }
}
