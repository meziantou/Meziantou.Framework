using System.Net;
using Meziantou.Framework.DnsClient.Internal;
using Meziantou.Framework.DnsClient.Protocol;
using Meziantou.Framework.DnsClient.Query;
using Meziantou.Framework.DnsClient.Response;
using Meziantou.Framework.DnsClient.Response.Records;

using DnsResponseCode = Meziantou.Framework.DnsClient.Response.DnsResponseCode;

namespace Meziantou.Framework.DnsClient.Tests;

public sealed class DnsWireFormatTests
{
    [Fact]
    public void WriteDomainName_SimpleLabel()
    {
        using var writer = new DnsWireWriter();
        writer.WriteDomainName("example.com");
        var bytes = writer.ToArray();

        // \x07example\x03com\x00
        Assert.HasCount(13, bytes);
        Assert.Equal(7, bytes[0]);
        Assert.Equal((byte)'e', bytes[1]);
        Assert.Equal(3, bytes[8]);
        Assert.Equal((byte)'c', bytes[9]);
        Assert.Equal(0, bytes[12]);
    }

    [Fact]
    public void WriteDomainName_RootDomain()
    {
        using var writer = new DnsWireWriter();
        writer.WriteDomainName(".");
        var bytes = writer.ToArray();

        Assert.Single(bytes);
        Assert.Equal(0, bytes[0]);
    }

    [Fact]
    public void WriteDomainName_TrailingDot()
    {
        using var writer = new DnsWireWriter();
        writer.WriteDomainName("example.com.");
        var bytes = writer.ToArray();

        // Should be same as without trailing dot
        Assert.HasCount(13, bytes);
        Assert.Equal(0, bytes[12]);
    }

    [Fact]
    public void DnsWireWriter_GrowsItsBufferAndKeepsTheWrittenBytes()
    {
        var expected = new byte[10_000];
        for (var i = 0; i < expected.Length; i++)
        {
            expected[i] = (byte)(i * 7);
        }

        using var writer = new DnsWireWriter(16);
        for (var i = 0; i < expected.Length; i += 100)
        {
            writer.WriteBytes(expected.AsSpan(i, 100));
        }

        Assert.Equal(expected.Length, writer.Position);
        Assert.Equal(expected, writer.ToArray());
        Assert.Equal(expected, writer.WrittenSpan.ToArray());
    }

    [Fact]
    public void ReadDomainName_SimpleLabel()
    {
        byte[] data = [7, (byte)'e', (byte)'x', (byte)'a', (byte)'m', (byte)'p', (byte)'l', (byte)'e', 3, (byte)'c', (byte)'o', (byte)'m', 0];
        var reader = new DnsWireReader(data);
        var name = reader.ReadDomainName();

        Assert.Equal("example.com", name);
    }

    [Fact]
    public void ReadDomainName_WithCompressionPointer()
    {
        // Build a message where the domain name uses a compression pointer
        // First: \x07example\x03com\x00 at offset 0 (13 bytes)
        // Then: \x03www followed by pointer to offset 0 (0xC0 0x00)
        byte[] data = [7, (byte)'e', (byte)'x', (byte)'a', (byte)'m', (byte)'p', (byte)'l', (byte)'e', 3, (byte)'c', (byte)'o', (byte)'m', 0, 3, (byte)'w', (byte)'w', (byte)'w', 0xC0, 0x00];

        var reader = new DnsWireReader(data);
        reader.Skip(13); // Skip past the first name
        var name = reader.ReadDomainName();

        Assert.Equal("www.example.com", name);
    }

    [Fact]
    public void ReadDomainName_RootDomain()
    {
        byte[] data = [0];
        var reader = new DnsWireReader(data);
        var name = reader.ReadDomainName();

        Assert.Equal("", name);
    }

    [Fact]
    public void EncodeQuery_BasicQuery()
    {
        var query = new DnsQueryMessage
        {
            Id = 0x1234,
            RecursionDesired = true,
        };
        query.Questions.Add(new DnsQuestion("example.com", DnsQueryType.A, DnsQueryClass.IN));

        var bytes = DnsMessageEncoder.EncodeQuery(query, out _);

        Assert.HasCountGreaterThanOrEqual(12, bytes); // At least header

        // Check header ID
        Assert.Equal(0x12, bytes[0]);
        Assert.Equal(0x34, bytes[1]);

        // Check flags: RD bit set (bit 8 of flags = 0x01 in second byte)
        Assert.Equal(0x01, bytes[2]);
        Assert.Equal(0x00, bytes[3]);

        // QDCOUNT = 1
        Assert.Equal(0x00, bytes[4]);
        Assert.Equal(0x01, bytes[5]);
    }

    [Fact]
    public void EncodeQuery_WithEdns()
    {
        var query = new DnsQueryMessage
        {
            Id = 0x0001,
            RecursionDesired = true,
        };
        query.Questions.Add(new DnsQuestion("test.com", DnsQueryType.AAAA));
        query.EdnsOptions = new DnsEdnsOptions
        {
            UdpPayloadSize = 4096,
            DnssecOk = true,
        };

        var bytes = DnsMessageEncoder.EncodeQuery(query, out _);

        // ARCOUNT should be 1 (for OPT record)
        Assert.Equal(0x00, bytes[10]);
        Assert.Equal(0x01, bytes[11]);
    }

    [Fact]
    public void DecodeResponse_OptRecord_PopulatesEdnsMetadata()
    {
        using var writer = new DnsWireWriter(512);

        writer.WriteUInt16(0x1234);
        writer.WriteUInt16(0x8180);
        writer.WriteUInt16(0);
        writer.WriteUInt16(0);
        writer.WriteUInt16(0);
        writer.WriteUInt16(1);

        writer.WriteByte(0);
        writer.WriteUInt16((ushort)DnsQueryType.OPT);
        writer.WriteUInt16(1232);
        writer.WriteByte(1);
        writer.WriteByte(0);
        writer.WriteUInt16(0x8000);
        writer.WriteUInt16(0);

        var response = DnsMessageEncoder.DecodeResponse(writer.ToArray());
        var opt = Assert.IsType<Response.Records.DnsOptRecord>(Assert.Single(response.AdditionalRecords));

        Assert.Equal(1232, opt.UdpPayloadSize);
        Assert.Equal(1, opt.ExtendedRCode);
        Assert.Equal(0, opt.EdnsVersion);
        Assert.True(opt.DnssecOk);
    }

    [Fact]
    public void DecodeResponse_WithAnAge_SubtractsItFromEveryRecordTimeToLive()
    {
        var message = CreateResponseWithTimeToLives(answerTimeToLive: 600, authorityTimeToLive: 900);

        var response = DnsMessageEncoder.DecodeResponse(message, ageInSeconds: 250);

        Assert.Equal(350u, Assert.Single(response.Answers).TimeToLive);
        Assert.Equal(650u, Assert.Single(response.Authorities).TimeToLive);
    }

    [Fact]
    public void DecodeResponse_WithAnAgeLongerThanTheTimeToLive_ClampsToZero()
    {
        var message = CreateResponseWithTimeToLives(answerTimeToLive: 600, authorityTimeToLive: 900);

        var response = DnsMessageEncoder.DecodeResponse(message, ageInSeconds: 5000);

        Assert.Equal(0u, Assert.Single(response.Answers).TimeToLive);
        Assert.Equal(0u, Assert.Single(response.Authorities).TimeToLive);
    }

    [Fact]
    public void DecodeResponse_WithAnAge_LeavesTheOptRecordMetadataIntact()
    {
        // The OPT record's TTL field holds the extended RCODE, the EDNS version and the DO flag, not a lifetime.
        var message = CreateResponseWithTimeToLives(answerTimeToLive: 600, authorityTimeToLive: 900, optTimeToLive: 0x01008000);

        var response = DnsMessageEncoder.DecodeResponse(message, ageInSeconds: 250);
        var opt = Assert.IsType<Response.Records.DnsOptRecord>(Assert.Single(response.AdditionalRecords));

        Assert.Equal(0x01008000u, opt.TimeToLive);
        Assert.Equal(1, opt.ExtendedRCode);
        Assert.Equal(0, opt.EdnsVersion);
        Assert.True(opt.DnssecOk);
    }

    [Fact]
    public void DecodeResponse_WithoutAnAge_KeepsTheTimeToLivesFromTheWire()
    {
        var message = CreateResponseWithTimeToLives(answerTimeToLive: 600, authorityTimeToLive: 900);

        var response = DnsMessageEncoder.DecodeResponse(message);

        Assert.Equal(600u, Assert.Single(response.Answers).TimeToLive);
        Assert.Equal(900u, Assert.Single(response.Authorities).TimeToLive);
    }

    private static byte[] CreateResponseWithTimeToLives(uint answerTimeToLive, uint authorityTimeToLive, uint optTimeToLive = 0)
    {
        var message = new DnsQueryMessage();
        message.Questions.Add(new DnsQuestion("example.com", DnsQueryType.A, DnsQueryClass.IN));

        var query = DnsMessageEncoder.EncodeQuery(message, out _);
        return DnsTestMessages.CreateResponseWithTimeToLives(query, answerTimeToLive, authorityTimeToLive, optTimeToLive);
    }

    [Fact]
    public void DecodeResponse_Default_DoesNotPreserveRawRecordData()
    {
        var response = DnsMessageEncoder.DecodeResponse(CreateResponseWithARecord());
        var record = Assert.Single(response.Answers);

        Assert.Empty(record.RawData);
    }

    [Fact]
    public void DecodeResponse_WhenRequested_PreservesRawRecordData()
    {
        var response = DnsMessageEncoder.DecodeResponse(CreateResponseWithARecord(), preserveRawRecordData: true);
        var record = Assert.Single(response.Answers);

        Assert.Equal([1, 2, 3, 4], record.RawData);
    }

    [Fact]
    public void DecodeResponse_BasicResponse()
    {
        // Craft a minimal DNS response with 1 A record answer
        using var writer = new DnsWireWriter(512);

        // Header
        writer.WriteUInt16(0x1234); // ID
        writer.WriteUInt16(0x8180); // QR=1, RD=1, RA=1
        writer.WriteUInt16(1);      // QDCOUNT
        writer.WriteUInt16(1);      // ANCOUNT
        writer.WriteUInt16(0);      // NSCOUNT
        writer.WriteUInt16(0);      // ARCOUNT

        // Question
        writer.WriteDomainName("example.com");
        writer.WriteUInt16(1);  // QTYPE = A
        writer.WriteUInt16(1);  // QCLASS = IN

        // Answer: example.com A 1.2.3.4
        writer.WriteDomainName("example.com");
        writer.WriteUInt16(1);  // TYPE = A
        writer.WriteUInt16(1);  // CLASS = IN
        writer.WriteUInt32(300); // TTL
        writer.WriteUInt16(4);  // RDLENGTH
        writer.WriteBytes([1, 2, 3, 4]); // RDATA

        var response = DnsMessageEncoder.DecodeResponse(writer.ToArray());

        Assert.Equal(0x1234, response.Header.Id);
        Assert.True(response.Header.IsResponse);
        Assert.True(response.Header.RecursionDesired);
        Assert.True(response.Header.RecursionAvailable);
        Assert.Equal(DnsResponseCode.NoError, response.Header.ResponseCode);
        Assert.Single(response.Questions);
        Assert.Equal("example.com", response.Questions[0].Name);
        Assert.Single(response.Answers);

        var aRecord = Assert.IsType<Response.Records.DnsARecord>(response.Answers[0]);
        Assert.Equal(System.Net.IPAddress.Parse("1.2.3.4"), aRecord.Address);
        Assert.Equal("example.com", aRecord.Name);
        Assert.Equal((uint)300, aRecord.TimeToLive);
    }

    private static byte[] CreateResponseWithARecord()
    {
        using var writer = new DnsWireWriter(512);

        writer.WriteUInt16(0x1234);
        writer.WriteUInt16(0x8180);
        writer.WriteUInt16(1);
        writer.WriteUInt16(1);
        writer.WriteUInt16(0);
        writer.WriteUInt16(0);

        writer.WriteDomainName("example.com");
        writer.WriteUInt16(1);
        writer.WriteUInt16(1);

        writer.WriteDomainName("example.com");
        writer.WriteUInt16(1);
        writer.WriteUInt16(1);
        writer.WriteUInt32(300);
        writer.WriteUInt16(4);
        writer.WriteBytes([1, 2, 3, 4]);

        return writer.ToArray();
    }

    [Fact]
    public void DecodeResponse_MxRecord()
    {
        using var writer = new DnsWireWriter(512);

        // Header
        writer.WriteUInt16(0x0001);
        writer.WriteUInt16(0x8180); // QR=1, RD=1, RA=1
        writer.WriteUInt16(1);
        writer.WriteUInt16(1);
        writer.WriteUInt16(0);
        writer.WriteUInt16(0);

        // Question
        writer.WriteDomainName("example.com");
        writer.WriteUInt16(15); // MX
        writer.WriteUInt16(1);

        // Answer: MX record
        writer.WriteDomainName("example.com");
        writer.WriteUInt16(15); // MX
        writer.WriteUInt16(1);  // IN
        writer.WriteUInt32(3600);

        // MX RDATA: preference (2 bytes) + exchange domain name
        var rdataStart = writer.Position;
        writer.WriteUInt16(0); // placeholder for RDLENGTH
        var rdataContentStart = writer.Position;
        writer.WriteUInt16(10); // preference
        writer.WriteDomainName("mail.example.com");
        var rdLength = writer.Position - rdataContentStart;
        writer.WriteUInt16At((ushort)rdLength, rdataStart);

        var response = DnsMessageEncoder.DecodeResponse(writer.ToArray());

        Assert.Single(response.Answers);
        var mxRecord = Assert.IsType<Response.Records.DnsMxRecord>(response.Answers[0]);
        Assert.Equal(10, mxRecord.Preference);
        Assert.Equal("mail.example.com", mxRecord.Exchange);
    }

    [Fact]
    public void DecodeResponse_TxtRecord()
    {
        using var writer = new DnsWireWriter(512);

        // Header
        writer.WriteUInt16(0x0001);
        writer.WriteUInt16(0x8180);
        writer.WriteUInt16(1);
        writer.WriteUInt16(1);
        writer.WriteUInt16(0);
        writer.WriteUInt16(0);

        // Question
        writer.WriteDomainName("example.com");
        writer.WriteUInt16(16); // TXT
        writer.WriteUInt16(1);

        // Answer: TXT record with "hello world"
        writer.WriteDomainName("example.com");
        writer.WriteUInt16(16); // TXT
        writer.WriteUInt16(1);  // IN
        writer.WriteUInt32(3600);
        var text = "hello world"u8;
        writer.WriteUInt16((ushort)(1 + text.Length)); // RDLENGTH
        writer.WriteByte((byte)text.Length);
        writer.WriteBytes(text);

        var response = DnsMessageEncoder.DecodeResponse(writer.ToArray());

        Assert.Single(response.Answers);
        var txtRecord = Assert.IsType<Response.Records.DnsTxtRecord>(response.Answers[0]);
        Assert.Single(txtRecord.Text);
        Assert.Equal("hello world", txtRecord.Text[0]);
    }

    [Fact]
    public void DecodeResponse_SoaRecord()
    {
        using var writer = new DnsWireWriter(512);

        // Header
        writer.WriteUInt16(0x0001);
        writer.WriteUInt16(0x8180);
        writer.WriteUInt16(1);
        writer.WriteUInt16(1);
        writer.WriteUInt16(0);
        writer.WriteUInt16(0);

        // Question
        writer.WriteDomainName("example.com");
        writer.WriteUInt16(6); // SOA
        writer.WriteUInt16(1);

        // Answer: SOA record
        writer.WriteDomainName("example.com");
        writer.WriteUInt16(6); // SOA
        writer.WriteUInt16(1); // IN
        writer.WriteUInt32(3600);

        var rdataStart = writer.Position;
        writer.WriteUInt16(0); // placeholder RDLENGTH
        var rdataContentStart = writer.Position;
        writer.WriteDomainName("ns1.example.com");
        writer.WriteDomainName("admin.example.com");
        writer.WriteUInt32(2024010100); // serial
        writer.WriteUInt32(3600);       // refresh
        writer.WriteUInt32(900);        // retry
        writer.WriteUInt32(604800);     // expire
        writer.WriteUInt32(86400);      // minimum
        var rdLength = writer.Position - rdataContentStart;
        writer.WriteUInt16At((ushort)rdLength, rdataStart);

        var response = DnsMessageEncoder.DecodeResponse(writer.ToArray());

        Assert.Single(response.Answers);
        var soaRecord = Assert.IsType<Response.Records.DnsSoaRecord>(response.Answers[0]);
        Assert.Equal("ns1.example.com", soaRecord.PrimaryNameServer);
        Assert.Equal("admin.example.com", soaRecord.ResponsibleMailbox);
        Assert.Equal(2024010100u, soaRecord.Serial);
        Assert.Equal(3600, soaRecord.Refresh);
        Assert.Equal(900, soaRecord.Retry);
        Assert.Equal(604800, soaRecord.Expire);
        Assert.Equal(86400u, soaRecord.Minimum);
    }

    [Theory]
    [InlineData(DnsQueryType.DNSKEY, 2, "DNSKEY shorter than its 4-byte fixed fields")]
    [InlineData(DnsQueryType.DS, 1, "DS shorter than its 4-byte fixed fields")]
    [InlineData(DnsQueryType.TLSA, 0, "TLSA shorter than its 3-byte fixed fields")]
    [InlineData(DnsQueryType.SSHFP, 1, "SSHFP shorter than its 2-byte fixed fields")]
    [InlineData(DnsQueryType.URI, 2, "URI shorter than its 4-byte fixed fields")]
    public void DecodeResponse_RecordShorterThanItsFixedFields_ThrowsDnsProtocolException(DnsQueryType type, ushort rdLength, string scenario)
    {
        var message = BuildSingleAnswerMessage(type, rdLength, rdata: [0, 0], trailing: [1, 2, 3, 4, 5, 6, 7, 8]);

        // A negative computed length must surface as DnsProtocolException, never as ArgumentOutOfRangeException.
        var exception = Record.Exception(() => DnsMessageEncoder.DecodeResponse(message));
        Assert.IsType<DnsProtocolException>(exception);
        Assert.NotNull(scenario);
    }

    [Theory]
    [InlineData(DnsQueryType.CNAME, new byte[] { })]
    [InlineData(DnsQueryType.CNAME, new byte[] { 3, (byte)'f', (byte)'o', (byte)'o' })]
    [InlineData(DnsQueryType.NS, new byte[] { 3, (byte)'f', (byte)'o', (byte)'o' })]
    [InlineData(DnsQueryType.PTR, new byte[] { })]
    [InlineData(DnsQueryType.DNAME, new byte[] { })]
    [InlineData(DnsQueryType.MX, new byte[] { 0, 10 })]
    [InlineData(DnsQueryType.SRV, new byte[] { 0, 1, 0, 2, 0, 53 })]
    [InlineData(DnsQueryType.RP, new byte[] { 0 })]
    [InlineData(DnsQueryType.SVCB, new byte[] { 0, 1 })]
    [InlineData(DnsQueryType.NSEC, new byte[] { 1, (byte)'a' })]
    public void DecodeResponse_NameWithoutItsRootLabel_ThrowsDnsProtocolException(DnsQueryType type, byte[] rdata)
    {
        // The bytes after the record data would complete the name
        var message = BuildSingleAnswerMessage(type, (ushort)rdata.Length, rdata, trailing: [0, 0, 0, 0]);
        var exception = Assert.Throws<DnsProtocolException>(() => DnsMessageEncoder.DecodeResponse(message));
        Assert.Contains("root label is missing", exception.Message, StringComparison.Ordinal);

        // With the root label, it is a valid record
        var response = DnsMessageEncoder.DecodeResponse(BuildSingleAnswerMessage(type, (ushort)(rdata.Length + 1), [.. rdata, 0], trailing: []));
        Assert.Equal(type, Assert.Single(response.Answers).RecordType);
    }

    [Theory]
    [InlineData(DnsQueryType.A, new byte[] { 192, 0, 2, 1 })]
    [InlineData(DnsQueryType.CNAME, new byte[] { 3, (byte)'f', (byte)'o', (byte)'o', 0 })]
    [InlineData(DnsQueryType.MX, new byte[] { 0, 10, 0 })]
    [InlineData(DnsQueryType.HINFO, new byte[] { 1, (byte)'a', 1, (byte)'b' })]
    [InlineData(DnsQueryType.NSEC3PARAM, new byte[] { 1, 0, 0, 0, 0 })]
    public void DecodeResponse_RecordDataLongerThanItsFields_ThrowsDnsProtocolException(DnsQueryType type, byte[] rdata)
    {
        var response = DnsMessageEncoder.DecodeResponse(BuildSingleAnswerMessage(type, (ushort)rdata.Length, rdata, trailing: []));
        Assert.Equal(type, Assert.Single(response.Answers).RecordType);

        var message = BuildSingleAnswerMessage(type, (ushort)(rdata.Length + 1), [.. rdata, 0], trailing: []);
        var exception = Assert.Throws<DnsProtocolException>(() => DnsMessageEncoder.DecodeResponse(message));
        Assert.Contains("after its last field", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void DecodeResponse_CaaTagLengthBeyondRdata_ThrowsDnsProtocolException()
    {
        var message = BuildSingleAnswerMessage(DnsQueryType.CAA, rdLength: 3, rdata: [0, 40, (byte)'x'], trailing: [1, 2, 3, 4, 5, 6, 7, 8, 9, 10]);

        Assert.Throws<DnsProtocolException>(() => DnsMessageEncoder.DecodeResponse(message));
    }

    [Fact]
    public void DecodeResponse_RecordReadingPastItsRdLength_DoesNotDesynchronizeFollowingRecords()
    {
        // A TXT record declaring RDLENGTH=1 but a character-string length byte of 8 must not consume the next record.
        var message = new List<byte>
        {
            0x12, 0x34, 0x81, 0x80,
            0x00, 0x00, // QDCOUNT
            0x00, 0x02, // ANCOUNT
            0x00, 0x00,
            0x00, 0x00,
        };

        message.AddRange([0x00, 0x00, 0x10, 0x00, 0x01, 0x00, 0x00, 0x00, 0x3C, 0x00, 0x01, 0x08]); // TXT, RDLENGTH=1
        message.AddRange([0x00, 0x00, 0x01, 0x00, 0x01, 0x00, 0x00, 0x00, 0x3C, 0x00, 0x04, 192, 0, 2, 1]); // A 192.0.2.1

        var exception = Record.Exception(() => DnsMessageEncoder.DecodeResponse([.. message]));
        if (exception is not null)
        {
            Assert.IsType<DnsProtocolException>(exception);
            return;
        }

        // If it parses, the second record must still be the A record it actually is.
        var response = DnsMessageEncoder.DecodeResponse([.. message]);
        Assert.Equal(DnsQueryType.A, response.Answers[1].RecordType);
        Assert.Equal(IPAddress.Parse("192.0.2.1"), Assert.IsType<DnsARecord>(response.Answers[1]).Address);
    }

    [Fact]
    public void ReadDomainName_ForwardPointer_ThrowsDnsProtocolException()
    {
        // A pointer must refer to an earlier position; a forward pointer is how compression loops are built.
        byte[] data = [0xC0, 0x04, 0x00, 0x00, 1, (byte)'a', 0];
        Assert.Throws<DnsProtocolException>(() =>
        {
            var reader = new DnsWireReader(data);
            return reader.ReadDomainName();
        });
    }

    [Fact]
    public void ReadDomainName_SelfReferentialPointer_ThrowsDnsProtocolException()
    {
        byte[] data = [1, (byte)'a', 0xC0, 0x02];
        Assert.Throws<DnsProtocolException>(() =>
        {
            var reader = new DnsWireReader(data);
            return reader.ReadDomainName();
        });
    }

    [Fact]
    public void ReadDomainName_PointerBeyondMessage_ThrowsDnsProtocolException()
    {
        // Must not silently truncate the name to whatever was read before the bad pointer.
        byte[] data = [1, (byte)'a', 0xC0, 0xFF, 0, 0, 0, 0];
        Assert.Throws<DnsProtocolException>(() =>
        {
            var reader = new DnsWireReader(data);
            return reader.ReadDomainName();
        });
    }

    [Fact]
    public void ReadDomainName_PointerToACachedName_ReusesTheString()
    {
        // "www.a\.b" at offset 0, "x." followed by a pointer to "a\.b" at offset 9, then pointers to these names
        byte[] data = [3, (byte)'w', (byte)'w', (byte)'w', 3, (byte)'a', (byte)'.', (byte)'b', 0, 1, (byte)'x', 0xC0, 0x04, 0xC0, 0x00, 0xC0, 0x09, 0xC0, 0x04, 0xC0, 0x04, 0xAB, 0xCD];
        var cache = default(DnsNameCache);
        var reader = new DnsWireReader(data, ref cache);

        var first = reader.ReadDomainName();
        var second = reader.ReadDomainName();
        Assert.Equal(@"www.a\.b", first);
        Assert.Equal(@"x.a\.b", second);
        Assert.Same(first, reader.ReadDomainName());
        Assert.Same(second, reader.ReadWindow(2).ReadDomainName());

        // A name first reached through a pointer is cached too
        var third = reader.ReadDomainName();
        Assert.Equal(@"a\.b", third);
        Assert.Same(third, reader.ReadDomainName());
        Assert.Equal(21, reader.Position);
        Assert.Equal(0xABCD, reader.ReadUInt16());
    }

    [Fact]
    public void ReadDomainName_MoreNamesThanTheCacheHolds_AreDecoded()
    {
        var data = new List<byte>();
        for (var i = 0; i < 20; i++)
        {
            data.AddRange([1, (byte)('a' + i), 0]);
        }

        for (var i = 0; i < 20; i++)
        {
            data.AddRange([0xC0, (byte)(i * 3)]);
        }

        var cache = default(DnsNameCache);
        var reader = new DnsWireReader([.. data], ref cache);
        for (var i = 0; i < 40; i++)
        {
            Assert.Equal(((char)('a' + (i % 20))).ToString(), reader.ReadDomainName());
        }

        Assert.Equal(data.Count, reader.Position);
    }

    [Fact]
    public void ReadDomainName_CachedNameLongerThanTheWindow_ThrowsDnsProtocolException()
    {
        // The label at offset 0 contains a pointer to itself, and ends after the window that contains the pointer
        byte[] data = [4, (byte)'a', 0xC0, 0x00, (byte)'b', 0];
        Assert.Throws<DnsProtocolException>(() =>
        {
            var cache = default(DnsNameCache);
            Assert.Equal(@"a\192\000b", new DnsWireReader(data, ref cache).ReadDomainName());

            var reader = new DnsWireReader(data, ref cache);
            reader.Skip(2);
            return reader.ReadWindow(2).ReadDomainName();
        });
    }

    [Fact]
    public void ReadDomainName_NameCutByTheWindow_IsNotReused()
    {
        // The name at offset 0 has no end in a window of 2 bytes, but it is "a.b" in the whole message
        byte[] data = [1, (byte)'a', 1, (byte)'b', 0, 0xC0, 0x00];
        Assert.Throws<DnsProtocolException>(() => new DnsWireReader(data).ReadWindow(2).ReadDomainName());

        var cache = default(DnsNameCache);
        var reader = new DnsWireReader(data, ref cache);
        try
        {
            _ = reader.ReadWindow(2).ReadDomainName();
        }
        catch (DnsProtocolException)
        {
        }

        reader.Skip(3);
        Assert.Equal("a.b", reader.ReadDomainName());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ReadDomainName_PointerToANameWithTheMaximumNumberOfPointers_ThrowsDnsProtocolException(bool useCache)
    {
        // "a", a chain of pointers to it, then "b." followed by a pointer to the end of the chain, and a pointer to "b.a"
        static byte[] CreateMessage(int chainLength)
        {
            var data = new List<byte> { 1, (byte)'a', 0 };
            var target = 0;
            for (var i = 0; i < chainLength; i++)
            {
                var offset = data.Count;
                data.AddRange([(byte)(0xC0 | (target >> 8)), (byte)target]);
                target = offset;
            }

            var nameOffset = data.Count;
            data.AddRange([1, (byte)'b', (byte)(0xC0 | (target >> 8)), (byte)target]);
            data.AddRange([(byte)(0xC0 | (nameOffset >> 8)), (byte)nameOffset]);
            return [.. data];
        }

        static string ReadLastName(int chainLength, bool useCache)
        {
            var cache = default(DnsNameCache);
            var data = CreateMessage(chainLength);
            var reader = useCache ? new DnsWireReader(data, ref cache) : new DnsWireReader(data);
            for (var i = 0; i < chainLength + 1; i++)
            {
                Assert.Equal("a", reader.ReadDomainName());
            }

            Assert.Equal("b.a", reader.ReadDomainName());
            return reader.ReadDomainName();
        }

        // Besides the chain, the last name has two pointers
        Assert.Equal("b.a", ReadLastName(DnsName.MaxLabels - 2, useCache));
        Assert.Throws<DnsProtocolException>(() => ReadLastName(DnsName.MaxLabels - 1, useCache));
    }

    [Fact]
    public void DecodeResponse_RepeatedOwnerNames_AreEqual()
    {
        using var writer = new DnsWireWriter(512);
        writer.WriteBytes([0x12, 0x34, 0x81, 0x80, 0, 1, 0, 3, 0, 0, 0, 0]);
        writer.WriteDomainName("www.example.com");
        writer.WriteUInt16((ushort)DnsQueryType.A);
        writer.WriteUInt16((ushort)DnsQueryClass.IN);
        for (byte i = 1; i <= 3; i++)
        {
            writer.WriteUInt16(0xC00C); // The name of the question
            writer.WriteUInt16((ushort)DnsQueryType.A);
            writer.WriteUInt16((ushort)DnsQueryClass.IN);
            writer.WriteUInt32(60);
            writer.WriteUInt16(4);
            writer.WriteBytes([192, 0, 2, i]);
        }

        var response = DnsMessageEncoder.DecodeResponse(writer.ToArray());
        Assert.Equal("www.example.com", response.Questions[0].Name);
        Assert.HasCount(3, response.Answers);
        for (var i = 0; i < 3; i++)
        {
            Assert.Equal("www.example.com", response.Answers[i].Name);
            Assert.Equal(IPAddress.Parse($"192.0.2.{i + 1}"), ((DnsARecord)response.Answers[i]).Address);
        }
    }

    [Fact]
    public void ReadDomainName_ExceedingMaximumLength_ThrowsDnsProtocolException()
    {
        var data = new List<byte>();
        for (var i = 0; i < 10; i++)
        {
            data.Add(63);
            data.AddRange(Enumerable.Repeat((byte)'a', 63));
        }

        data.Add(0);

        // 10 x 64 bytes is well past the RFC 1035 255-byte limit.
        Assert.Throws<DnsProtocolException>(() =>
        {
            var reader = new DnsWireReader([.. data]);
            return reader.ReadDomainName();
        });
    }

    [Fact]
    public void ReadDomainName_EscapesDotsAndNonPrintableOctetsSoDistinctNamesStayDistinct()
    {
        // One label containing a dot must not be confused with two labels.
        byte[] oneLabel = [8, (byte)'e', (byte)'v', (byte)'i', (byte)'l', (byte)'.', (byte)'c', (byte)'o', (byte)'m', 0];
        var reader = new DnsWireReader(oneLabel);
        Assert.Equal(@"evil\.com", reader.ReadDomainName());

        byte[] twoLabels = [4, (byte)'e', (byte)'v', (byte)'i', (byte)'l', 3, (byte)'c', (byte)'o', (byte)'m', 0];
        var otherReader = new DnsWireReader(twoLabels);
        Assert.Equal("evil.com", otherReader.ReadDomainName());

        byte[] binary = [3, (byte)'a', 0xFF, (byte)'b', 0];
        var binaryReader = new DnsWireReader(binary);
        Assert.Equal(@"a\255b", binaryReader.ReadDomainName());
    }

    [Fact]
    public void ReadDomainName_LongestNameWithEveryOctetEscaped_IsDecoded()
    {
        // 3 labels of 63 bytes, 1 label of 61 bytes and the root label: 255 bytes, and 4 characters per octet once escaped.
        // A compression pointer to the name follows it, then a UInt16, to check the position after each read.
        var data = new List<byte>();
        foreach (var length in new[] { 63, 63, 63, 61 })
        {
            data.Add((byte)length);
            data.AddRange(Enumerable.Repeat((byte)0x00, length));
        }

        data.Add(0);
        data.AddRange([0xC0, 0x00, 0xAB, 0xCD]);

        var expected = string.Join('.', new[] { 63, 63, 63, 61 }.Select(length => string.Concat(Enumerable.Repeat(@"\000", length))));
        var reader = new DnsWireReader([.. data]);
        Assert.Equal(expected, reader.ReadDomainName());
        Assert.Equal(255, reader.Position);
        Assert.Equal(expected, reader.ReadDomainName());
        Assert.Equal(257, reader.Position);
        Assert.Equal(0xABCD, reader.ReadUInt16());
    }

    [Fact]
    public void ReadDomainName_LongEscapedNameFollowedByAnInvalidLabel_ThrowsDnsProtocolException()
    {
        // The escaped labels do not fit in the stack buffer, so the name is read a second time before the error is found
        var data = new List<byte>();
        for (var i = 0; i < 3; i++)
        {
            data.Add(63);
            data.AddRange(Enumerable.Repeat((byte)0xFF, 63));
        }

        data.Add(0x80);

        var exception = Assert.Throws<DnsProtocolException>(() =>
        {
            var reader = new DnsWireReader([.. data]);
            return reader.ReadDomainName();
        });
        Assert.Equal("Invalid label type: 0x80.", exception.Message);
    }

    [Fact]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Generating test inputs, and the fixed seed keeps the cases reproducible.")]
    public void ReadDomainName_MatchesTheReferenceEscaping()
    {
        // Labels of every kind of octet, for names whose presentation crosses the size of the stack buffer
        var random = new Random(Seed: 42);
        for (var iteration = 0; iteration < 2000; iteration++)
        {
            var data = new List<byte>();
            var expected = new StringBuilder();
            var encodedLength = 1;
            while (true)
            {
                var length = random.Next(1, 64);
                if (encodedLength + length + 1 > 255)
                    break;

                var label = new byte[length];
                var kind = random.Next(4);
                for (var i = 0; i < label.Length; i++)
                {
                    label[i] = kind switch
                    {
                        0 => (byte)random.Next(0x61, 0x7B),
                        1 => (byte)random.Next(0, 256),
                        2 => (byte)"\\.a"[random.Next(3)],
                        _ => (byte)random.Next(0x80, 0x100),
                    };
                }

                data.Add((byte)length);
                data.AddRange(label);
                encodedLength += length + 1;

                if (expected.Length > 0)
                {
                    expected.Append('.');
                }

                AppendEscapedLabel(expected, label);
                if (random.Next(4) is 0)
                    break;
            }

            data.Add(0);
            data.AddRange([0x12, 0x34]);

            var reader = new DnsWireReader([.. data]);
            Assert.Equal(expected.ToString(), reader.ReadDomainName());
            Assert.Equal(0x1234, reader.ReadUInt16());
        }

        static void AppendEscapedLabel(StringBuilder builder, byte[] label)
        {
            foreach (var b in label)
            {
                if (b is (byte)'.' or (byte)'\\')
                {
                    builder.Append('\\').Append((char)b);
                }
                else if (b is >= 0x21 and <= 0x7E)
                {
                    builder.Append((char)b);
                }
                else
                {
                    builder.Append('\\').Append(b.ToString("D3", CultureInfo.InvariantCulture));
                }
            }
        }
    }

    [Fact]
    public void WriteDomainName_RoundTripsEscapedLabels()
    {
        using var writer = new DnsWireWriter();
        writer.WriteDomainName(@"evil\.com");
        var bytes = writer.ToArray();

        Assert.Equal(8, bytes[0]);
        var reader = new DnsWireReader(bytes);
        Assert.Equal(@"evil\.com", reader.ReadDomainName());
    }

    [Fact]
    public void WriteDomainName_NameLongerThanTheMaximum_ThrowsDnsProtocolException()
    {
        var name = string.Join('.', Enumerable.Repeat(new string('a', 63), 10));

        Assert.Throws<DnsProtocolException>(() =>
        {
            using var writer = new DnsWireWriter();
            writer.WriteDomainName(name);
        });
    }

    [Fact]
    public void WriteDomainName_NonAsciiName_ThrowsDnsProtocolException()
    {
        // Silently substituting '?' would query a different name than the caller asked for.
        Assert.Throws<DnsProtocolException>(() =>
        {
            using var writer = new DnsWireWriter();
            writer.WriteDomainName("münchen.de");
        });
    }

    [Fact]
    public void DecodeResponse_TruncatedAtEveryOffset_ThrowsDnsProtocolExceptionOrSucceeds()
    {
        var full = BuildSingleAnswerMessage(DnsQueryType.A, rdLength: 4, rdata: [192, 0, 2, 1], trailing: []);

        for (var length = 0; length < full.Length; length++)
        {
            var truncated = full.AsSpan(0, length).ToArray();
            var exception = Record.Exception(() => DnsMessageEncoder.DecodeResponse(truncated));

            // Whatever happens, it must be the documented exception type - never an ArgumentException or a hang.
            if (exception is not null)
            {
                Assert.IsType<DnsProtocolException>(exception);
            }
        }
    }

    [Fact]
    public void DecodeResponse_AnswerCountLargerThanTheMessage_ThrowsDnsProtocolException()
    {
        byte[] message = [0x12, 0x34, 0x81, 0x80, 0x00, 0x00, 0xFF, 0xFF, 0x00, 0x00, 0x00, 0x00];

        Assert.Throws<DnsProtocolException>(() => DnsMessageEncoder.DecodeResponse(message));
    }

    [Fact]
    public void DecodeResponse_NsecBitmapWindowLongerThanAllowed_ThrowsDnsProtocolException()
    {
        // RFC 4034 4.1.2 caps a bitmap window at 32 bytes; a larger one produces type codes above 65535.
        var rdata = new List<byte> { 0x00 }; // NEXT = root
        rdata.AddRange([0x00, 0xFF]); // window 0, bitmap length 255
        rdata.AddRange(Enumerable.Repeat((byte)0xFF, 255));

        var message = BuildSingleAnswerMessage(DnsQueryType.NSEC, (ushort)rdata.Count, [.. rdata], trailing: []);

        Assert.Throws<DnsProtocolException>(() => DnsMessageEncoder.DecodeResponse(message));
    }

    private static byte[] BuildSingleAnswerMessage(DnsQueryType type, ushort rdLength, byte[] rdata, byte[] trailing)
    {
        var bytes = new List<byte>
        {
            0x12, 0x34,
            0x81, 0x80,
            0x00, 0x00, // QDCOUNT
            0x00, 0x01, // ANCOUNT
            0x00, 0x00,
            0x00, 0x00,
            0x00, // NAME = root
        };

        bytes.AddRange([(byte)((ushort)type >> 8), (byte)(ushort)type]);
        bytes.AddRange([0x00, 0x01]); // CLASS IN
        bytes.AddRange([0x00, 0x00, 0x00, 0x3C]); // TTL
        bytes.AddRange([(byte)(rdLength >> 8), (byte)rdLength]);
        bytes.AddRange(rdata);
        bytes.AddRange(trailing);
        return [.. bytes];
    }

    [Fact]
    public void ParseSrvRecord_ReadsFieldsInOrder()
    {
        var record = ParseSingleAnswer<DnsSrvRecord>(DnsQueryType.SRV, [
            0x00, 0x0A, // priority 10
            0x00, 0x14, // weight 20
            0x1F, 0x90, // port 8080
            4, (byte)'h', (byte)'o', (byte)'s', (byte)'t', 0,
        ]);

        Assert.Equal(10, record.Priority);
        Assert.Equal(20, record.Weight);
        Assert.Equal(8080, record.Port);
        Assert.Equal("host", record.Target);
    }

    [Fact]
    public void ParseNaptrRecord_ReadsFieldsInOrder()
    {
        var record = ParseSingleAnswer<DnsNaptrRecord>(DnsQueryType.NAPTR, [
            0x00, 0x64, // order 100
            0x00, 0x0A, // preference 10
            1, (byte)'u',
            7, (byte)'E', (byte)'2', (byte)'U', (byte)'+', (byte)'s', (byte)'i', (byte)'p',
            3, (byte)'!', (byte)'^', (byte)'!',
            4, (byte)'h', (byte)'o', (byte)'s', (byte)'t', 0,
        ]);

        Assert.Equal(100, record.Order);
        Assert.Equal(10, record.Preference);
        Assert.Equal("u", record.Flags);
        Assert.Equal("E2U+sip", record.Services);
        Assert.Equal("!^!", record.Regexp);
        Assert.Equal("host", record.Replacement);
    }

    [Fact]
    public void ParseTlsaRecord_ReadsFieldsInOrder()
    {
        var record = ParseSingleAnswer<DnsTlsaRecord>(DnsQueryType.TLSA, [3, 1, 1, 0xAA, 0xBB]);

        Assert.Equal(3, record.CertificateUsage);
        Assert.Equal(1, record.Selector);
        Assert.Equal(1, record.MatchingType);
        Assert.Equal<byte>([0xAA, 0xBB], record.CertificateAssociationData);
    }

    [Fact]
    public void ParseSshfpRecord_ReadsFieldsInOrder()
    {
        var record = ParseSingleAnswer<DnsSshfpRecord>(DnsQueryType.SSHFP, [4, 2, 0x01, 0x02, 0x03]);

        Assert.Equal(4, record.Algorithm);
        Assert.Equal(2, record.FingerprintType);
        Assert.Equal<byte>([0x01, 0x02, 0x03], record.Fingerprint);
    }

    [Fact]
    public void ParseUriRecord_ReadsFieldsInOrder()
    {
        var record = ParseSingleAnswer<DnsUriRecord>(DnsQueryType.URI, [
            0x00, 0x0A, 0x00, 0x01,
            (byte)'h', (byte)'t', (byte)'t', (byte)'p', (byte)'s', (byte)':', (byte)'/', (byte)'/', (byte)'a',
        ]);

        Assert.Equal(10, record.Priority);
        Assert.Equal(1, record.Weight);
        Assert.Equal("https://a", record.Target);
    }

    [Fact]
    public void ParseHinfoRecord_ReadsFieldsInOrder()
    {
        var record = ParseSingleAnswer<DnsHinfoRecord>(DnsQueryType.HINFO, [
            3, (byte)'a', (byte)'r', (byte)'m',
            5, (byte)'l', (byte)'i', (byte)'n', (byte)'u', (byte)'x',
        ]);

        Assert.Equal("arm", record.Cpu);
        Assert.Equal("linux", record.Os);
    }

    [Fact]
    public void ParseRpRecord_ReadsFieldsInOrder()
    {
        var record = ParseSingleAnswer<DnsRpRecord>(DnsQueryType.RP, [
            2, (byte)'m', (byte)'e', 0,
            3, (byte)'t', (byte)'x', (byte)'t', 0,
        ]);

        Assert.Equal("me", record.Mailbox);
        Assert.Equal("txt", record.TxtDomainName);
    }

    [Fact]
    public void ParseDnameRecord_ReadsTarget()
    {
        var record = ParseSingleAnswer<DnsDnameRecord>(DnsQueryType.DNAME, [6, (byte)'t', (byte)'a', (byte)'r', (byte)'g', (byte)'e', (byte)'t', 0]);

        Assert.Equal("target", record.Target);
    }

    [Fact]
    public void ParseNsec3ParamRecord_ReadsFieldsInOrder()
    {
        var record = ParseSingleAnswer<DnsNsec3ParamRecord>(DnsQueryType.NSEC3PARAM, [1, 0, 0x00, 0x0A, 2, 0xAB, 0xCD]);

        Assert.Equal(1, record.HashAlgorithm);
        Assert.Equal(0, record.Flags);
        Assert.Equal(10, record.Iterations);
        Assert.Equal<byte>([0xAB, 0xCD], record.Salt);
    }

    [Fact]
    public void ParseNsecRecord_ReadsTypeBitmapWindows()
    {
        // Window 0, one bitmap byte with bits for A (1) and NS (2); then window 1 with bit for type 256+1.
        var record = ParseSingleAnswer<DnsNsecRecord>(DnsQueryType.NSEC, [
            4, (byte)'n', (byte)'e', (byte)'x', (byte)'t', 0,
            0x00, 0x01, 0b0110_0000,
            0x01, 0x01, 0b0100_0000,
        ]);

        Assert.Equal("next", record.NextDomainName);
        Assert.Contains(DnsQueryType.A, record.TypeBitMaps);
        Assert.Contains(DnsQueryType.NS, record.TypeBitMaps);
        Assert.Contains((DnsQueryType)257, record.TypeBitMaps);
    }

    [Fact]
    public void ParseLocRecord_ReadsFieldsInOrder()
    {
        var record = ParseSingleAnswer<DnsLocRecord>(DnsQueryType.LOC, [
            0, 0x12, 0x16, 0x13,
            0x80, 0x00, 0x00, 0x01,
            0x80, 0x00, 0x00, 0x02,
            0x00, 0x98, 0x96, 0x80,
        ]);

        Assert.Equal(0, record.Version);
        Assert.Equal(0x12, record.Size);
        Assert.Equal(0x16, record.HorizontalPrecision);
        Assert.Equal(0x13, record.VerticalPrecision);
        Assert.Equal(0x80000001u, record.Latitude);
        Assert.Equal(0x80000002u, record.Longitude);
        Assert.Equal(10000000u, record.Altitude);
    }

    [Fact]
    public void ParseSvcbRecord_ReadsPriorityTargetAndParameters()
    {
        var record = ParseSingleAnswer<DnsSvcbRecord>(DnsQueryType.HTTPS, [
            0x00, 0x01,
            0x00, // target = root
            0x00, 0x01, 0x00, 0x03, (byte)'h', (byte)'2', (byte)'!',
        ]);

        Assert.Equal(1, record.Priority);
        Assert.Empty(record.TargetName);
        var parameter = Assert.Single(record.Parameters);
        Assert.Equal(1, parameter.Key);
        Assert.Equal<byte>([(byte)'h', (byte)'2', (byte)'!'], parameter.Value);
    }

    [Fact]
    public void ParseUnknownRecordType_KeepsRawData()
    {
        var record = ParseSingleAnswer<DnsUnknownRecord>((DnsQueryType)64999, [0xDE, 0xAD, 0xBE, 0xEF]);

        Assert.Equal<byte>([0xDE, 0xAD, 0xBE, 0xEF], record.Data);
    }

    [Fact]
    public void ParseAaaaRecord_ReadsAddress()
    {
        var address = IPAddress.Parse("2001:db8::1");
        var record = ParseSingleAnswer<DnsAaaaRecord>(DnsQueryType.AAAA, address.GetAddressBytes());

        Assert.Equal(address, record.Address);
    }

    [Fact]
    public void ParseCaaRecord_ReadsFieldsInOrder()
    {
        var record = ParseSingleAnswer<DnsCaaRecord>(DnsQueryType.CAA, [
            0,
            5, (byte)'i', (byte)'s', (byte)'s', (byte)'u', (byte)'e',
            (byte)'c', (byte)'a', (byte)'.', (byte)'x',
        ]);

        Assert.Equal(0, record.Flags);
        Assert.Equal("issue", record.Tag);
        Assert.Equal("ca.x", record.Value);
    }

    [Fact]
    public void ParseTextRecords_OctetsThatAreNotText_AreKept()
    {
        var txt = ParseSingleAnswer<DnsTxtRecord>(DnsQueryType.TXT, [4, 0xFF, 0xFE, 0x80, 0x41, 0, 2, 0xC3, 0xA9]);
        Assert.Equal(["FFFE8041", "", "C3A9"], txt.TextBytes.Select(bytes => Convert.ToHexString(bytes.Span)));
        Assert.Equal(["\uFFFD\uFFFD\uFFFDA", "", "é"], txt.Text);

        var caa = ParseSingleAnswer<DnsCaaRecord>(DnsQueryType.CAA, [0, 1, 0x80, 0xE9, 0xFF]);
        Assert.Equal([0x80], caa.TagBytes.ToArray());
        Assert.Equal([0xE9, 0xFF], caa.ValueBytes.ToArray());
        Assert.Equal("\uFFFD\uFFFD", caa.Value);

        var hinfo = ParseSingleAnswer<DnsHinfoRecord>(DnsQueryType.HINFO, [1, 0xFE, 2, 0xC3, 0xA9]);
        Assert.Equal([0xFE], hinfo.CpuBytes.ToArray());
        Assert.Equal([0xC3, 0xA9], hinfo.OsBytes.ToArray());
        Assert.Equal("é", hinfo.Os);

        var naptr = ParseSingleAnswer<DnsNaptrRecord>(DnsQueryType.NAPTR, [0, 1, 0, 2, 1, 0xFD, 1, 0xFC, 2, 0x41, 0xFB, 0]);
        Assert.Equal([0xFD], naptr.FlagsBytes.ToArray());
        Assert.Equal([0xFC], naptr.ServicesBytes.ToArray());
        Assert.Equal([0x41, 0xFB], naptr.RegexpBytes.ToArray());
        Assert.Equal("A\uFFFD", naptr.Regexp);

        var uri = ParseSingleAnswer<DnsUriRecord>(DnsQueryType.URI, [0, 1, 0, 2, 0x41, 0xFF]);
        Assert.Equal([0x41, 0xFF], uri.TargetBytes.ToArray());
        Assert.Equal("A\uFFFD", uri.Target);
    }

    [Theory]
    [InlineData(4)]
    [InlineData(6)]
    [InlineData(8)]
    [InlineData(10)]
    public void DecodeResponse_CountLargerThanTheMessage_DoesNotAllocateForTheAnnouncedItems(int countOffset)
    {
        var message = new byte[12];
        message[countOffset] = 0xFF;
        message[countOffset + 1] = 0xFF;
        Assert.Throws<DnsProtocolException>(() => DnsMessageEncoder.DecodeResponse(message));

        var allocatedBytes = GC.GetAllocatedBytesForCurrentThread();
        Assert.Throws<DnsProtocolException>(() => DnsMessageEncoder.DecodeResponse(message));
        allocatedBytes = GC.GetAllocatedBytesForCurrentThread() - allocatedBytes;

        Assert.True(allocatedBytes < 100_000, $"{allocatedBytes} bytes were allocated");
    }

    [Fact]
    public void DecodeResponse_AllowIncompleteRecords_OnlyAppliesToTruncatedMessages()
    {
        var message = BuildSingleAnswerMessage(DnsQueryType.A, rdLength: 4, [1, 2, 3, 4], trailing: []);
        message[7] = 2; // ANCOUNT: the second record is missing

        Assert.Throws<DnsProtocolException>(() => DnsMessageEncoder.DecodeResponse(message, allowIncompleteRecords: true));

        message[2] |= 0x02; // TC
        Assert.Throws<DnsProtocolException>(() => DnsMessageEncoder.DecodeResponse(message));
        var response = DnsMessageEncoder.DecodeResponse(message, allowIncompleteRecords: true);
        Assert.IsType<DnsARecord>(Assert.Single(response.Answers));
        Assert.Equal((ushort)2, response.Header.AnswerCount);
    }

    private static T ParseSingleAnswer<T>(DnsQueryType type, byte[] rdata)
        where T : DnsRecord
    {
        var message = BuildSingleAnswerMessage(type, (ushort)rdata.Length, rdata, trailing: []);
        var response = DnsMessageEncoder.DecodeResponse(message);
        return Assert.IsType<T>(Assert.Single(response.Answers));
    }

    // The expected messages were signed by dnspython 2.7 with the key "tsig-key." and the secret 00 01 02 ... 1F, at
    // 1700000000 (2023-11-14T22:13:20Z), with a fudge of 300 seconds
    private const ulong TsigVectorTime = 1700000000;

    private static readonly byte[] TsigVectorSecret = [.. Enumerable.Range(0, 32).Select(value => (byte)value)];

    [Theory]
    [InlineData(DnsTsigAlgorithm.HmacSha256, "123401000001000000000001076578616d706c6503636f6d000006000108747369672d6b65790000fa00ff00000000003d0b686d61632d7368613235360000006553f100012c002062cab8e08ed635a70ac5a279afce9b8c3dc3564b427e4ff78e4611f54e99f402123400000000")]
    [InlineData(DnsTsigAlgorithm.HmacMd5, "123401000001000000000001076578616d706c6503636f6d000006000108747369672d6b65790000fa00ff00000000003a08686d61632d6d6435077369672d616c670372656703696e740000006553f100012c001058c0f976332de75a3547503ab82e38de123400000000")]
    [InlineData(DnsTsigAlgorithm.HmacSha1, "123401000001000000000001076578616d706c6503636f6d000006000108747369672d6b65790000fa00ff00000000002f09686d61632d736861310000006553f100012c00146d1620e29f503e6c73f4fae73563be41ffe40abd123400000000")]
    [InlineData(DnsTsigAlgorithm.HmacSha384, "123401000001000000000001076578616d706c6503636f6d000006000108747369672d6b65790000fa00ff00000000004d0b686d61632d7368613338340000006553f100012c003061f3257764371dba2e51ae107d7e86f2f6895c59e2f46aaf2abb3006969df28b3b49c9c106356246ca9ae34b47c314b9123400000000")]
    [InlineData(DnsTsigAlgorithm.HmacSha512, "123401000001000000000001076578616d706c6503636f6d000006000108747369672d6b65790000fa00ff00000000005d0b686d61632d7368613531320000006553f100012c0040ecfe5188561d21b67762e1adee4f5459bd0d024ae97a990a7c7164006dbe5900a8e5742684ac07e1917edc354be3278ac0cd44ca05b4d125b3761f6f3c6bb70e123400000000")]
    public void TsigSign_Query_MatchesDnspython(DnsTsigAlgorithm algorithm, string expectedHex)
    {
        var query = new DnsQueryMessage { Id = 0x1234, RecursionDesired = true };
        query.Questions.Add(new DnsQuestion("example.com", DnsQueryType.SOA));
        var key = new DnsTsigKey("tsig-key", algorithm, TsigVectorSecret);

        var message = DnsMessageEncoder.EncodeQuery(query, out _);
        var signed = DnsTsig.Sign(message, key, TsigVectorTime, priorMac: [], unsignedMessages: [], timersOnly: false, DnsResponseCode.NoError, out var mac);

        Assert.Equal(expectedHex, Convert.ToHexStringLower(signed));
        var tsig = Assert.IsType<DnsTsigRecord>(DnsMessageEncoder.DecodeResponse(signed).AdditionalRecords[^1]);
        Assert.Equal(mac, tsig.Mac);
    }

    [Fact]
    public void DecodeResponse_TsigWithCompressedAlgorithmName_Throws()
    {
        // The question name is "hmac-sha256", and the algorithm name of the TSIG record is a pointer to it (0xC00C). RFC 8945
        // forbids compressing this name: a server that does not know the TSIG type copies the pointer as is, so it would
        // refer to another name once the server writes the message again.
        var message = Convert.FromHexString(
            "123401000001000000000001" +
            "0b686d61632d736861323536" + "00" + "0001" + "0001" +
            "00" + "00fa" + "00ff" + "00000000" + "0012" +
            "c00c" + "00006553f100" + "012c" + "0000" + "1234" + "0000" + "0000");

        var exception = Assert.Throws<DnsProtocolException>(() => DnsMessageEncoder.DecodeResponse(message));
        Assert.Equal("Invalid compression pointer: this domain name must not be compressed.", exception.Message);
    }

    [Fact]
    public void TsigVerifier_ZoneTransferSignedByDnspython_IsValid()
    {
        var query = Convert.FromHexString("432100000001000000000001076578616d706c6503636f6d0000fc000108747369672d6b65790000fa00ff00000000003d0b686d61632d7368613235360000006553f100012c00208f837fd4140c88ea5deb125df454c369d4d26fb8661763740ca4c1857a4c99fb432100000000");
        string[] responses =
        [
            "432184000001000200000001076578616d706c6503636f6d0000fc0001c00c0006000100000e100026026e73c00c0a686f73746d6173746572c00c0000000700000e1000000258000151800000003cc00c0002000100000e100002c02908747369672d6b65790000fa00ff00000000003d0b686d61632d7368613235360000006553f100012c0020d247f4658e06146bff77a37806e896bfa053b137daf05c1ecb285000caf8e141432100000000",
            "43218400000000010000000103777777076578616d706c6503636f6d000001000100000e100004c000020108747369672d6b65790000fa00ff00000000003d0b686d61632d7368613235360000006553f100012c00207f6da90bf09e390c438b1a6021f68d4e911de1dd29277451cb06ee925db92bbe432100000000",
            "432184000000000200000001046d61696c076578616d706c6503636f6d000001000100000e100004c0000202c0110006000100000e100026026e73c0110a686f73746d6173746572c0110000000700000e1000000258000151800000003c08747369672d6b65790000fa00ff00000000003d0b686d61632d7368613235360000006553f100012c00200f3e1a8f4b118e59f16ccfa202b77db88cfc1d82349a3265835933bc9abd8a19432100000000",
        ];

        var key = new DnsTsigKey("tsig-key", DnsTsigAlgorithm.HmacSha256, TsigVectorSecret);
        var requestMac = Assert.IsType<DnsTsigRecord>(DnsMessageEncoder.DecodeResponse(query).AdditionalRecords[^1]).Mac;
        using var verifier = new DnsTsigVerifier(key, requestMac, new FixedTimeProvider(DateTimeOffset.FromUnixTimeSeconds((long)TsigVectorTime)));
        var state = new DnsZoneTransferState(clientSerial: null);
        foreach (var hex in responses)
        {
            var data = Convert.FromHexString(hex);
            var response = DnsMessageEncoder.DecodeResponse(data);
            verifier.Verify(data, response);
            Assert.True(verifier.IsLastMessageSigned);
            state.Process(response.Answers);
        }

        Assert.True(state.IsComplete);

        // The MAC of each message covers the previous one: the messages cannot be verified out of order
        using var outOfOrder = new DnsTsigVerifier(key, requestMac, new FixedTimeProvider(DateTimeOffset.FromUnixTimeSeconds((long)TsigVectorTime)));
        var first = Convert.FromHexString(responses[0]);
        outOfOrder.Verify(first, DnsMessageEncoder.DecodeResponse(first));
        var third = Convert.FromHexString(responses[2]);
        Assert.Throws<DnsProtocolException>(() => outOfOrder.Verify(third, DnsMessageEncoder.DecodeResponse(third)));
    }

    [Fact]
    public void TsigVerifier_ResponseSignedOutsideTheFudge_IsRejected()
    {
        var query = Convert.FromHexString("432100000001000000000001076578616d706c6503636f6d0000fc000108747369672d6b65790000fa00ff00000000003d0b686d61632d7368613235360000006553f100012c00208f837fd4140c88ea5deb125df454c369d4d26fb8661763740ca4c1857a4c99fb432100000000");
        var response = Convert.FromHexString("432184000001000200000001076578616d706c6503636f6d0000fc0001c00c0006000100000e100026026e73c00c0a686f73746d6173746572c00c0000000700000e1000000258000151800000003cc00c0002000100000e100002c02908747369672d6b65790000fa00ff00000000003d0b686d61632d7368613235360000006553f100012c0020d247f4658e06146bff77a37806e896bfa053b137daf05c1ecb285000caf8e141432100000000");
        var key = new DnsTsigKey("tsig-key", DnsTsigAlgorithm.HmacSha256, TsigVectorSecret);
        var requestMac = Assert.IsType<DnsTsigRecord>(DnsMessageEncoder.DecodeResponse(query).AdditionalRecords[^1]).Mac;

        using var verifier = new DnsTsigVerifier(key, requestMac, new FixedTimeProvider(DateTimeOffset.FromUnixTimeSeconds((long)TsigVectorTime + 301)));
        var exception = Assert.Throws<DnsProtocolException>(() => verifier.Verify(response, DnsMessageEncoder.DecodeResponse(response)));
        Assert.Contains("301 seconds", exception.Message);
    }

    [Fact]
    public void TsigVerifier_TsigRecordOutsideTheAdditionalSection_IsRejected()
    {
        var signed = Convert.FromHexString("123401000001000000000001076578616d706c6503636f6d000006000108747369672d6b65790000fa00ff00000000003d0b686d61632d7368613235360000006553f100012c002062cab8e08ed635a70ac5a279afce9b8c3dc3564b427e4ff78e4611f54e99f402123400000000");

        // The same record in the answer section: ANCOUNT 1, ARCOUNT 0
        signed[7] = 1;
        signed[11] = 0;
        var key = new DnsTsigKey("tsig-key", DnsTsigAlgorithm.HmacSha256, TsigVectorSecret);
        using var verifier = new DnsTsigVerifier(key, [], new FixedTimeProvider(DateTimeOffset.FromUnixTimeSeconds((long)TsigVectorTime)));

        Assert.Throws<DnsProtocolException>(() => verifier.Verify(signed, DnsMessageEncoder.DecodeResponse(signed)));
    }

    [Fact]
    public void DecodeResponse_TsigRecord_ReadsEveryField()
    {
        var data = Convert.FromHexString("123401000001000000000001076578616d706c6503636f6d000006000108747369672d6b65790000fa00ff00000000003d0b686d61632d7368613235360000006553f100012c002062cab8e08ed635a70ac5a279afce9b8c3dc3564b427e4ff78e4611f54e99f402123400000000");

        var tsig = Assert.IsType<DnsTsigRecord>(Assert.Single(DnsMessageEncoder.DecodeResponse(data).AdditionalRecords));

        Assert.Equal("tsig-key", tsig.Name);
        Assert.Equal(DnsQueryType.TSIG, tsig.RecordType);
        Assert.Equal(DnsQueryClass.ANY, tsig.RecordClass);
        Assert.Equal("hmac-sha256", tsig.Algorithm);
        Assert.Equal(TsigVectorTime, tsig.TimeSigned);
        Assert.Equal((ushort)300, tsig.Fudge);
        Assert.HasCount(32, tsig.Mac);
        Assert.Equal((ushort)0x1234, tsig.OriginalId);
        Assert.Equal(DnsResponseCode.NoError, tsig.Error);
        Assert.Empty(tsig.OtherData);
        Assert.Equal(29, tsig.MessageOffset);
    }

    [Fact]
    public void EncodeQuery_IncrementalTransfer_SendsTheSerialInTheAuthoritySection()
    {
        var query = new DnsQueryMessage { Id = 1, RecursionDesired = false };
        query.Questions.Add(new DnsQuestion("example.com", DnsQueryType.IXFR));

        var message = DnsMessageEncoder.EncodeQuery(query, out _, cookie: default, incrementalTransferSerial: 41);
        var decoded = DnsMessageEncoder.DecodeResponse(message);

        var soa = Assert.IsType<DnsSoaRecord>(Assert.Single(decoded.Authorities));
        Assert.Equal("example.com", soa.Name);
        Assert.Equal(41u, soa.Serial);
        Assert.Equal("", soa.PrimaryNameServer);
    }

    [Fact]
    public void EncodeQuery_WithACookie_AddsTheCookieOptionToTheOptRecord()
    {
        var query = new DnsQueryMessage { Id = 1, EdnsOptions = new DnsEdnsOptions() };
        query.Questions.Add(new DnsQuestion("example.com", DnsQueryType.A));
        byte[] cookie = [1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15, 16];

        var message = DnsMessageEncoder.EncodeQuery(query, out _, cookie, incrementalTransferSerial: null);
        var opt = Assert.IsType<DnsOptRecord>(Assert.Single(DnsMessageEncoder.DecodeResponse(message).AdditionalRecords));

        var option = Assert.Single(opt.Options);
        Assert.Equal((ushort)10, option.Code);
        Assert.Equal(cookie, option.Data);
    }

    [Fact]
    public void EncodeQuery_Padding_BringsTheMessageToAMultipleOf128Bytes()
    {
        for (var labelLength = 1; labelLength <= 63; labelLength++)
        {
            foreach (var suffixLength in new[] { 0, 1, 90, 300 })
            {
                var query = new DnsQueryMessage { Id = 1, EdnsOptions = new DnsEdnsOptions() };
                query.Questions.Add(new DnsQuestion(new string('a', labelLength) + "." + new string('b', labelLength), DnsQueryType.A));

                var message = DnsMessageEncoder.EncodeQuery(query, out _, cookie: [1, 2, 3, 4, 5, 6, 7, 8], incrementalTransferSerial: null, suffixLength);

                Assert.Equal(0, (message.Length + suffixLength) % 128);
                var opt = Assert.IsType<DnsOptRecord>(Assert.Single(DnsMessageEncoder.DecodeResponse(message).AdditionalRecords));
                Assert.Equal([10, 12], opt.Options.Select(option => (int)option.Code));
                Assert.HasCountLessThan(128, opt.Options[1].Data);
                Assert.All(opt.Options[1].Data, value => Assert.Equal((byte)0, value));
            }
        }
    }

    private sealed class FixedTimeProvider(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}
