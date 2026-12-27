# Meziantou.Framework.DnsServer

A DNS server library supporting multiple transport protocols with ASP.NET Core hosting integration.

## Features

- **Multiple protocols**: UDP, TCP, DNS over TLS (DoT), DNS over HTTPS (DoH), DNS over QUIC (DoQ)
- **All DNS record types**: A, AAAA, MX, TXT, CNAME, NS, SOA, SRV, PTR, CAA, NAPTR, SVCB, HTTPS, and more
- **DNSSEC record support**: DNSKEY, DS, RRSIG, NSEC, NSEC3 records
- **EDNS(0)**: Configurable UDP payload size, DNSSEC OK flag, extended RCODE
- **ASP.NET Core integration**: Works with WebApplicationBuilder, Kestrel, and endpoint routing
- **Delegate-based handler**: Minimal API-style request handling

## Usage

The examples import the `Meziantou.Framework.DnsServer.Hosting`, `Meziantou.Framework.DnsServer.Protocol` and
`Meziantou.Framework.DnsServer.Protocol.Records` namespaces. The handler returns a `ValueTask<DnsMessage>`.

<!-- ref:../../samples/Meziantou.Framework.DnsServer.Samples/ReadmeExamples.cs;region=DnsServer_Usage;format=md-fenced-code-block;dedent=true -->
```csharp
var builder = WebApplication.CreateBuilder(args);
builder.AddDnsServer(options =>
{
    options.AddUdpListener(port: 5053);
    options.AddTcpListener(port: 5053);
});

var app = builder.Build();
app.MapDnsHandler((context, cancellationToken) =>
{
    var response = context.CreateResponse();
    response.ResponseCode = DnsResponseCode.NoError;

    foreach (var question in context.Query.Questions)
    {
        if (question.Type == DnsQueryType.A)
        {
            response.Answers.Add(new DnsResourceRecord
            {
                Name = question.Name,
                Type = DnsQueryType.A,
                Class = DnsQueryClass.IN,
                TimeToLive = 300,
                Data = new DnsARecordData { Address = System.Net.IPAddress.Parse("127.0.0.1") },
            });
        }
    }

    return ValueTask.FromResult(response);
});

app.Run();
```
<!-- endref -->

### DNS over HTTPS

<!-- ref:../../samples/Meziantou.Framework.DnsServer.Samples/ReadmeExamples.cs;region=DnsServer_DnsOverHttps;format=md-fenced-code-block;dedent=true -->
```csharp
builder.AddDnsServer(options =>
{
    options.AddTcpListener(port: 5053);
});

var app = builder.Build();
app.MapDnsHandler((context, ct) => ValueTask.FromResult(context.CreateResponse()));
app.MapDnsOverHttps("/dns-query");

app.Run();
```
<!-- endref -->

### DNS over TLS

<!-- ref:../../samples/Meziantou.Framework.DnsServer.Samples/ReadmeExamples.cs;region=DnsServer_DnsOverTls;format=md-fenced-code-block;dedent=true -->
```csharp
var certificate = X509Certificate2.CreateFromPemFile("cert.pem", "key.pem");
builder.AddDnsServer(options =>
{
    options.AddTlsListener(port: 8853, certificate);
});
```
<!-- endref -->

To send the intermediate certificates of the chain too, pass them to `AddTlsListener` or `AddQuicListener`:

<!-- ref:../../samples/Meziantou.Framework.DnsServer.Samples/ReadmeExamples.cs;region=DnsServer_CertificateChain;format=md-fenced-code-block;dedent=true -->
```csharp
var certificate = X509Certificate2.CreateFromPemFile("cert.pem", "key.pem");
var chain = new X509Certificate2Collection();
chain.ImportFromPemFile("fullchain.pem");

builder.AddDnsServer(options =>
{
    options.AddTlsListener(port: 8853, certificate, chain);
    options.AddQuicListener(port: 8853, certificate, chain);
});
```
<!-- endref -->

### DNS over QUIC

<!-- ref:../../samples/Meziantou.Framework.DnsServer.Samples/ReadmeExamples.cs;region=DnsServer_DnsOverQuic;format=md-fenced-code-block;dedent=true -->
```csharp
var certificate = X509Certificate2.CreateFromPemFile("cert.pem", "key.pem");
builder.AddDnsServer(options =>
{
    options.AddQuicListener(port: 8853, certificate);
});
```
<!-- endref -->

## Limits and hardening

The server enforces the following limits. All of them are set on `DnsServerOptions`.

<!-- ref:../../samples/Meziantou.Framework.DnsServer.Samples/ReadmeExamples.cs;region=DnsServer_Limits;format=md-fenced-code-block;dedent=true -->
```csharp
builder.AddDnsServer(options =>
{
    options.AddUdpListener(port: 5053);

    // Largest UDP response, in bytes. A client's advertised EDNS payload size is clamped to this
    // value and larger answers are truncated so the client retries over TCP. The 1232-byte default
    // comes from DNS Flag Day 2020 and also bounds how much a spoofed query can amplify.
    options.MaxUdpResponseSize = 1232;

    // How many UDP queries may be in progress at once. The queries above this limit are dropped.
    options.MaxConcurrentUdpQueries = 10_000;

    // Closes TCP and DNS over TLS connections that go this long without a complete query
    // (RFC 7766 6.2.3), or whose client does not read its responses. Use Timeout.InfiniteTimeSpan
    // to disable.
    options.TcpIdleTimeout = TimeSpan.FromSeconds(30);

    // The same for DNS over QUIC connections, and for each of their queries.
    options.QuicIdleTimeout = TimeSpan.FromSeconds(30);

    // How many DNS over QUIC connections may be open at once.
    options.MaxConcurrentQuicConnections = 10_000;

    // How many DNS over QUIC connections each listener may have in progress, such as unfinished handshakes.
    options.MaxPendingQuicConnections = 10_000;

    // How many queries one connection may have in flight at once.
    options.MaxConcurrentQueriesPerConnection = 16;
});
```
<!-- endref -->

To cap the number of simultaneous connections, set Kestrel's own limit, which also covers any HTTP
endpoints the application exposes, but not the DNS over QUIC connections (`MaxConcurrentQuicConnections`):

<!-- ref:../../samples/Meziantou.Framework.DnsServer.Samples/ReadmeExamples.cs;region=DnsServer_KestrelLimits;format=md-fenced-code-block;dedent=true -->
```csharp
builder.WebHost.ConfigureKestrel(kestrel => kestrel.Limits.MaxConcurrentConnections = 1000);
```
<!-- endref -->

Beyond those settings the server:

- rejects messages that arrive with the QR bit set, which RFC 5625 requires so that two servers
  cannot be made to answer each other indefinitely;
- answers a message it cannot parse with `FORMERR` over UDP, TCP, DoT and DoQ, and with HTTP 400
  over DoH, instead of leaving the client to time out. A message with more than one OPT record is malformed
  (RFC 6891 6.1.1);
- answers an EDNS version it does not support with `BADVERS` (RFC 6891 6.1.3);
- bounds domain name decompression to the 255-byte limit of RFC 1035 and requires compression
  pointers to point backwards, so a crafted message cannot expand without limit.

## Notes on writing a handler

- **Response codes.** Set `DnsMessage.ResponseCode` and nothing else, including for the extended
  codes above 15 such as `BadVersion` and `BadCookie`. The encoder splits the value across the
  header and the OPT record, adding an OPT record if the response has none.
- **Domain names.** A name is its labels joined with dots, without the escape sequences of the RFC 1035
  presentation format that `Meziantou.Framework.DnsClient` uses: a backslash is a backslash, `My Printer` is a
  label, and a label cannot hold a dot. Names are ASCII on the wire. Convert internationalized names to punycode before
  putting them in a response; a name with non-ASCII characters throws `DnsProtocolException` rather
  than being silently corrupted.
- **Transport.** `context.Protocol` reports `Tls` for DNS over TLS and `Tcp` for plaintext TCP, so a
  handler can require an encrypted transport for particular queries.
- **Truncation.** A handler does not need to measure its responses. The additional records that do not fit
  in the transport are omitted, and a response whose answers or authority records do not fit is truncated
  with the TC bit set. The server does not modify the message of the handler.
- **Text.** The text of TXT, CAA, HINFO, NAPTR and URI records is encoded as UTF-8. Use the members whose name
  ends with `Bytes`, such as `DnsTxtRecordData.TextBytes`, for the octets of a text that is not valid UTF-8.
- **DNS over TLS** listeners advertise the `dot` ALPN protocol (RFC 7858 3.1).
