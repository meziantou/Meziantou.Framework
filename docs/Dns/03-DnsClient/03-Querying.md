---
title: Querying
description: Query a record type, read typed records, handle NXDOMAIN, look up an IP address, and send custom query messages.
---

The examples query a server that holds a small `example.com` zone. `client` is a [DnsClient](cref:Meziantou.Framework.DnsClient.DnsClient); see [Protocols](02-Protocols.md) to create one.

## Read typed records

[QueryAsync](cref:Meziantou.Framework.DnsClient.DnsClient.QueryAsync) takes a name and a [DnsQueryType](cref:Meziantou.Framework.DnsClient.Query.DnsQueryType), and returns a [DnsResponseMessage](cref:Meziantou.Framework.DnsClient.Response.DnsResponseMessage). Each record of [Answers](cref:Meziantou.Framework.DnsClient.Response.DnsResponseMessage.Answers) has the type of its data: filter with `OfType`:

<!-- ref:../../../tests/Meziantou.Framework.DnsClient.Tests/DnsClientIntegrationTests.cs;region=DnsClient_ReadRecords;format=md-fenced-code-block;dedent=true -->
```csharp
var mxResponse = await client.QueryAsync("example.com", DnsQueryType.MX);
var mailServer = Assert.Single(mxResponse.Answers.OfType<DnsMxRecord>());
Assert.Equal((ushort)10, mailServer.Preference);
Assert.Equal("mail.example.com", mailServer.Exchange);
Assert.Equal(300u, mailServer.TimeToLive);

var txtResponse = await client.QueryAsync("example.com", DnsQueryType.TXT);
var txt = Assert.Single(txtResponse.Answers.OfType<DnsTxtRecord>());
Assert.Equal(["v=spf1 -all"], txt.Text);
```
<!-- endref -->

Every record has a [Name](cref:Meziantou.Framework.DnsClient.Response.DnsRecord.Name), a [RecordType](cref:Meziantou.Framework.DnsClient.Response.DnsRecord.RecordType), a [RecordClass](cref:Meziantou.Framework.DnsClient.Response.DnsRecord.RecordClass), a [TimeToLive](cref:Meziantou.Framework.DnsClient.Response.DnsRecord.TimeToLive) (in seconds) and a [DataLength](cref:Meziantou.Framework.DnsClient.Response.DnsRecord.DataLength). A [QueryAsync](cref:Meziantou.Framework.DnsClient.DnsClient.QueryAsync) overload takes a [DnsQueryClass](cref:Meziantou.Framework.DnsClient.Query.DnsQueryClass) for the classes other than [IN](cref:Meziantou.Framework.DnsClient.Query.DnsQueryClass.IN).

### Typed record classes

The records are in the [Meziantou.Framework.DnsClient.Response.Records](cref:Meziantou.Framework.DnsClient.Response.Records) namespace:

| Record types | Class |
| --- | --- |
| A, AAAA | [DnsARecord](cref:Meziantou.Framework.DnsClient.Response.Records.DnsARecord), [DnsAaaaRecord](cref:Meziantou.Framework.DnsClient.Response.Records.DnsAaaaRecord) (`Address`) |
| CNAME, DNAME, NS, PTR | [DnsCnameRecord](cref:Meziantou.Framework.DnsClient.Response.Records.DnsCnameRecord), [DnsDnameRecord](cref:Meziantou.Framework.DnsClient.Response.Records.DnsDnameRecord), [DnsNsRecord](cref:Meziantou.Framework.DnsClient.Response.Records.DnsNsRecord), [DnsPtrRecord](cref:Meziantou.Framework.DnsClient.Response.Records.DnsPtrRecord) |
| MX, SRV, URI | [DnsMxRecord](cref:Meziantou.Framework.DnsClient.Response.Records.DnsMxRecord), [DnsSrvRecord](cref:Meziantou.Framework.DnsClient.Response.Records.DnsSrvRecord), [DnsUriRecord](cref:Meziantou.Framework.DnsClient.Response.Records.DnsUriRecord) |
| TXT | [DnsTxtRecord](cref:Meziantou.Framework.DnsClient.Response.Records.DnsTxtRecord) (`Text`: the character strings of the record) |
| SOA | [DnsSoaRecord](cref:Meziantou.Framework.DnsClient.Response.Records.DnsSoaRecord) |
| CAA, TLSA, SSHFP | [DnsCaaRecord](cref:Meziantou.Framework.DnsClient.Response.Records.DnsCaaRecord), [DnsTlsaRecord](cref:Meziantou.Framework.DnsClient.Response.Records.DnsTlsaRecord), [DnsSshfpRecord](cref:Meziantou.Framework.DnsClient.Response.Records.DnsSshfpRecord) |
| SVCB, HTTPS | [DnsSvcbRecord](cref:Meziantou.Framework.DnsClient.Response.Records.DnsSvcbRecord) ([Priority](cref:Meziantou.Framework.DnsClient.Response.Records.DnsSvcbRecord.Priority), [TargetName](cref:Meziantou.Framework.DnsClient.Response.Records.DnsSvcbRecord.TargetName), [Parameters](cref:Meziantou.Framework.DnsClient.Response.Records.DnsSvcbRecord.Parameters)) |
| NAPTR, LOC, HINFO, RP | [DnsNaptrRecord](cref:Meziantou.Framework.DnsClient.Response.Records.DnsNaptrRecord), [DnsLocRecord](cref:Meziantou.Framework.DnsClient.Response.Records.DnsLocRecord), [DnsHinfoRecord](cref:Meziantou.Framework.DnsClient.Response.Records.DnsHinfoRecord), [DnsRpRecord](cref:Meziantou.Framework.DnsClient.Response.Records.DnsRpRecord) |
| DNSKEY, DS, RRSIG, NSEC, NSEC3, NSEC3PARAM | [DnsDnskeyRecord](cref:Meziantou.Framework.DnsClient.Response.Records.DnsDnskeyRecord), [DnsDsRecord](cref:Meziantou.Framework.DnsClient.Response.Records.DnsDsRecord), [DnsRrsigRecord](cref:Meziantou.Framework.DnsClient.Response.Records.DnsRrsigRecord), [DnsNsecRecord](cref:Meziantou.Framework.DnsClient.Response.Records.DnsNsecRecord), [DnsNsec3Record](cref:Meziantou.Framework.DnsClient.Response.Records.DnsNsec3Record), [DnsNsec3ParamRecord](cref:Meziantou.Framework.DnsClient.Response.Records.DnsNsec3ParamRecord) |
| OPT (in [AdditionalRecords](cref:Meziantou.Framework.DnsClient.Response.DnsResponseMessage.AdditionalRecords)) | [DnsOptRecord](cref:Meziantou.Framework.DnsClient.Response.Records.DnsOptRecord) |
| Any other type | [DnsUnknownRecord](cref:Meziantou.Framework.DnsClient.Response.Records.DnsUnknownRecord) ([Data](cref:Meziantou.Framework.DnsClient.Response.Records.DnsUnknownRecord.Data): the raw RDATA) |

The character strings of a record are octets, usually text. The `string` properties decode them as UTF-8, and replace the sequences that are not valid. To get the octets the server sent, for instance when a TXT record contains binary data, use the properties with the `Bytes` suffix:

| Record type | Octets |
| --- | --- |
| TXT | [TextBytes](cref:Meziantou.Framework.DnsClient.Response.Records.DnsTxtRecord.TextBytes) |
| CAA | [TagBytes](cref:Meziantou.Framework.DnsClient.Response.Records.DnsCaaRecord.TagBytes), [ValueBytes](cref:Meziantou.Framework.DnsClient.Response.Records.DnsCaaRecord.ValueBytes) |
| HINFO | [CpuBytes](cref:Meziantou.Framework.DnsClient.Response.Records.DnsHinfoRecord.CpuBytes), [OsBytes](cref:Meziantou.Framework.DnsClient.Response.Records.DnsHinfoRecord.OsBytes) |
| NAPTR | [FlagsBytes](cref:Meziantou.Framework.DnsClient.Response.Records.DnsNaptrRecord.FlagsBytes), [ServicesBytes](cref:Meziantou.Framework.DnsClient.Response.Records.DnsNaptrRecord.ServicesBytes), [RegexpBytes](cref:Meziantou.Framework.DnsClient.Response.Records.DnsNaptrRecord.RegexpBytes) |
| URI | [TargetBytes](cref:Meziantou.Framework.DnsClient.Response.Records.DnsUriRecord.TargetBytes) |

A `switch` on the record handles several types at once:

<!-- ref:../../../tests/Meziantou.Framework.DnsClient.Tests/DnsClientIntegrationTests.cs;region=DnsClient_SwitchOnRecords;format=md-fenced-code-block;dedent=true -->
```csharp
var response = await client.QueryAsync("example.com", DnsQueryType.ANY);

var lines = new List<string>();
foreach (var record in response.Answers)
{
    lines.Add(record switch
    {
        DnsARecord a => $"A {a.Address}",
        DnsMxRecord mx => $"MX {mx.Preference} {mx.Exchange}",
        DnsTxtRecord txt => $"TXT {string.Join(" ", txt.Text)}",
        DnsUnknownRecord unknown => $"{unknown.RecordType} ({unknown.Data.Length} bytes)",
        _ => record.RecordType.ToString(),
    });
}

Assert.Equal(["A 192.0.2.1", "MX 10 mail.example.com", "TXT v=spf1 -all"], lines);
```
<!-- endref -->

## Get the IP addresses of a name

A and AAAA are separate queries. [GetIPAddresses](cref:Meziantou.Framework.DnsClient.Response.DnsRecordExtensions.GetIPAddresses) (and [GetIPv4Addresses](cref:Meziantou.Framework.DnsClient.Response.DnsRecordExtensions.GetIPv4Addresses), [GetIPv6Addresses](cref:Meziantou.Framework.DnsClient.Response.DnsRecordExtensions.GetIPv6Addresses)) collects the addresses of a list of records, in order:

<!-- ref:../../../tests/Meziantou.Framework.DnsClient.Tests/DnsClientIntegrationTests.cs;region=DnsClient_GetIPAddresses;format=md-fenced-code-block;dedent=true -->
```csharp
var ipv4 = await client.QueryAsync("www.example.com", DnsQueryType.A);
var ipv6 = await client.QueryAsync("www.example.com", DnsQueryType.AAAA);

var addresses = ipv4.Answers.Concat(ipv6.Answers).GetIPAddresses().ToList();
Assert.Equal([IPAddress.Parse("192.0.2.10"), IPAddress.Parse("2001:db8::10")], addresses);
```
<!-- endref -->

The methods only read A and AAAA records: they do not follow a CNAME. When the server returns a CNAME chain, the addresses are the A or AAAA records of the chain that are in the response.

## Response codes

A response that says "no such name" or "server failure" is a normal response, not an exception. Check `Header.ResponseCode`:

<!-- ref:../../../tests/Meziantou.Framework.DnsClient.Tests/DnsClientIntegrationTests.cs;region=DnsClient_NameError;format=md-fenced-code-block;dedent=true -->
```csharp
var response = await client.QueryAsync("missing.example.com", DnsQueryType.A);

// NXDOMAIN is an answer, not an exception
Assert.Equal(DnsResponseCode.NameError, response.Header.ResponseCode);
Assert.Empty(response.Answers);

// The SOA record of the zone says how long the absence may be cached
var soa = Assert.Single(response.Authorities.OfType<DnsSoaRecord>());
Assert.Equal(60u, soa.Minimum);
```
<!-- endref -->

| [DnsResponseCode](cref:Meziantou.Framework.DnsClient.Response.DnsResponseCode) | Meaning |
| --- | --- |
| [NoError](cref:Meziantou.Framework.DnsClient.Response.DnsResponseCode.NoError) | The query succeeded. With no answers, the name exists but has no record of that type (NODATA). |
| [NameError](cref:Meziantou.Framework.DnsClient.Response.DnsResponseCode.NameError) | NXDOMAIN: the name does not exist. |
| [ServerFailure](cref:Meziantou.Framework.DnsClient.Response.DnsResponseCode.ServerFailure) | The server could not answer, for instance because an upstream server failed. |
| [Refused](cref:Meziantou.Framework.DnsClient.Response.DnsResponseCode.Refused) | The server does not answer this query, for instance because it does not serve this zone or this client. |
| [FormError](cref:Meziantou.Framework.DnsClient.Response.DnsResponseCode.FormError), [NotImplemented](cref:Meziantou.Framework.DnsClient.Response.DnsResponseCode.NotImplemented) | The server did not understand the query. |
| [BadVersion](cref:Meziantou.Framework.DnsClient.Response.DnsResponseCode.BadVersion) and the other values above 15 | Extended codes, carried in the OPT record (EDNS). |

The [Header](cref:Meziantou.Framework.DnsClient.Response.DnsResponseMessage.Header) also holds the flags of the response: [IsAuthoritative](cref:Meziantou.Framework.DnsClient.Response.DnsResponseHeader.IsAuthoritative) (the answer comes from the zone itself), [IsTruncated](cref:Meziantou.Framework.DnsClient.Response.DnsResponseHeader.IsTruncated), [RecursionAvailable](cref:Meziantou.Framework.DnsClient.Response.DnsResponseHeader.RecursionAvailable), [AuthenticatedData](cref:Meziantou.Framework.DnsClient.Response.DnsResponseHeader.AuthenticatedData) (see [DNSSEC](04-Dnssec.md)), and the record counts. [Authorities](cref:Meziantou.Framework.DnsClient.Response.DnsResponseMessage.Authorities) and [AdditionalRecords](cref:Meziantou.Framework.DnsClient.Response.DnsResponseMessage.AdditionalRecords) hold the other sections of the response.

## Look up the name of an IP address

[ReverseLookupAsync](cref:Meziantou.Framework.DnsClient.DnsClient.ReverseLookupAsync) queries the PTR record of an IPv4 or IPv6 address, under `in-addr.arpa` or `ip6.arpa`:

<!-- ref:../../../tests/Meziantou.Framework.DnsClient.Tests/DnsClientIntegrationTests.cs;region=DnsClient_LocalReverseLookup;format=md-fenced-code-block;dedent=true -->
```csharp
// Queries the PTR record of 10.2.0.192.in-addr.arpa
var response = await client.ReverseLookupAsync(IPAddress.Parse("192.0.2.10"));

var ptr = Assert.Single(response.Answers.OfType<DnsPtrRecord>());
Assert.Equal("www.example.com", ptr.DomainName);
```
<!-- endref -->

## Internationalized domain names

Names with non-ASCII characters are converted to their punycode form (IDNA) before they are sent, so you can pass them as they are written. The records of the response carry the punycode form:

<!-- ref:../../../tests/Meziantou.Framework.DnsClient.Tests/DnsClientIntegrationTests.cs;region=DnsClient_LocalIdn;format=md-fenced-code-block;dedent=true -->
```csharp
// Sent as xn--bcher-kva.example.com
var response = await client.QueryAsync("bücher.example.com", DnsQueryType.A);

var record = Assert.Single(response.Answers.OfType<DnsARecord>());
Assert.Equal("xn--bcher-kva.example.com", record.Name);
```
<!-- endref -->

## Names with special characters

Names are in the presentation format of RFC 1035, in the records of the response and in the queries: a dot or a backslash inside a label is preceded by a backslash (`a\.b` is one label, `a\\b` holds a backslash), and a byte outside the printable ASCII range is a backslash followed by its three-digit decimal value. The DNS-SD instance `My Printer` of the `_ipp._tcp.local` service is the name `My\032Printer._ipp._tcp.local`.

## Send a custom query message

[SendAsync](cref:Meziantou.Framework.DnsClient.DnsClient.SendAsync) sends a [DnsQueryMessage](cref:Meziantou.Framework.DnsClient.Query.DnsQueryMessage) you build, to set the flags yourself:

<!-- ref:../../../tests/Meziantou.Framework.DnsClient.Tests/DnsClientIntegrationTests.cs;region=DnsClient_SendAsync;format=md-fenced-code-block;dedent=true -->
```csharp
var query = new DnsQueryMessage
{
    RecursionDesired = false,
    EdnsOptions = new DnsEdnsOptions { UdpPayloadSize = 1400 },
};
query.Questions.Add(new DnsQuestion("www.example.com", DnsQueryType.AAAA));

var response = await client.SendAsync(query);

var record = Assert.Single(response.Answers.OfType<DnsAaaaRecord>());
Assert.Equal(IPAddress.Parse("2001:db8::10"), record.Address);
Assert.False(response.Header.RecursionDesired);
```
<!-- endref -->

- [RecursionDesired](cref:Meziantou.Framework.DnsClient.Query.DnsQueryMessage.RecursionDesired) is `true` by default; set it to `false` to query an authoritative server without recursion.
- [CheckingDisabled](cref:Meziantou.Framework.DnsClient.Query.DnsQueryMessage.CheckingDisabled) sets the CD flag, which asks a validating resolver to return the answer even when DNSSEC validation fails.
- [EdnsOptions](cref:Meziantou.Framework.DnsClient.Query.DnsQueryMessage.EdnsOptions) sets the OPT record. When it is `null`, the client adds one with its options, unless [EnableEdns](cref:Meziantou.Framework.DnsClient.DnsClientOptions.EnableEdns) is `false`.
- [Id](cref:Meziantou.Framework.DnsClient.Query.DnsQueryMessage.Id) is the transaction ID. When it is `null`, the client picks a random one. A [Quic](cref:Meziantou.Framework.DnsClient.DnsClientProtocol.Quic) client ignores it and sends 0, as RFC 9250 requires ([DNS over QUIC](02-Protocols.md#dns-over-quic)).
- The client does not modify the message: it applies its options to a copy, so you can send the same message several times or with several clients.
