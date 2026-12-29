---
title: Protocols
description: Choose the transport, write the server address, share the connections, configure DNS over HTTPS, and handle truncated UDP answers.
---

The second argument of the constructor is the transport, and the first one the server, in the format of that transport. In this example, `dns.example.net` stands for the resolver you use:

<!-- ref:../../../samples/Meziantou.Framework.DnsClient.Samples/ReadmeExamples.cs;region=DnsClient_Protocols;format=md-fenced-code-block;dedent=true -->
```csharp
// UDP and TCP: an IP address or a host name, port 53 by default
using var udpClient = new DnsClient("192.0.2.53", DnsClientProtocol.Udp);
using var tcpClient = new DnsClient("192.0.2.53:5353", DnsClientProtocol.Tcp);

// DNS over TLS and DNS over QUIC: port 853 by default; the certificate must match the host name
using var tlsClient = new DnsClient("dns.example.net", DnsClientProtocol.Tls);
using var quicClient = new DnsClient("dns.example.net:853", DnsClientProtocol.Quic);

// DNS over HTTPS: the URL of the endpoint, https only
using var httpsClient = new DnsClient("https://dns.example.net/dns-query", DnsClientProtocol.Https);
```
<!-- endref -->

## Choose a transport

| Transport | Use it when |
| --- | --- |
| [Udp](cref:Meziantou.Framework.DnsClient.DnsClientProtocol.Udp) | The server is on a network you trust. It is the fastest: one datagram each way. |
| [Tcp](cref:Meziantou.Framework.DnsClient.DnsClientProtocol.Tcp) | Answers are large (zone data, many records), or UDP is blocked. |
| [Tls](cref:Meziantou.Framework.DnsClient.DnsClientProtocol.Tls) | The queries cross a network you do not trust, and port 853 is open. |
| [Https](cref:Meziantou.Framework.DnsClient.DnsClientProtocol.Https) | The queries cross a network you do not trust, and only HTTPS goes through. |
| [Quic](cref:Meziantou.Framework.DnsClient.DnsClientProtocol.Quic) | The server supports DNS over QUIC and the machine supports QUIC. |

[Udp](cref:Meziantou.Framework.DnsClient.DnsClientProtocol.Udp) and [Tcp](cref:Meziantou.Framework.DnsClient.DnsClientProtocol.Tcp) send the queries in clear text. [Tls](cref:Meziantou.Framework.DnsClient.DnsClientProtocol.Tls), [Https](cref:Meziantou.Framework.DnsClient.DnsClientProtocol.Https) and [Quic](cref:Meziantou.Framework.DnsClient.DnsClientProtocol.Quic) encrypt them and check the certificate of the server with the trust store of the machine.

## Server address

For [Udp](cref:Meziantou.Framework.DnsClient.DnsClientProtocol.Udp), [Tcp](cref:Meziantou.Framework.DnsClient.DnsClientProtocol.Tcp), [Tls](cref:Meziantou.Framework.DnsClient.DnsClientProtocol.Tls) and [Quic](cref:Meziantou.Framework.DnsClient.DnsClientProtocol.Quic), the server is an IP address or a host name, with an optional port:

| Address | Port |
| --- | --- |
| `192.0.2.53`, `2001:db8::53`, `dns.example.net` | The default port: 53 for UDP and TCP, 853 for TLS and QUIC |
| `192.0.2.53:5353`, `dns.example.net:5353` | 5353 |
| `[2001:db8::53]` | The default port: the brackets are optional without a port |
| `[2001:db8::53]:5353` | 5353: an IPv6 address with a port goes in brackets |

- A host name is resolved once, when the client is created, and the client keeps the first address. Create a new client to pick up a change of address.
- For [Tls](cref:Meziantou.Framework.DnsClient.DnsClientProtocol.Tls) and [Quic](cref:Meziantou.Framework.DnsClient.DnsClientProtocol.Quic), the host name is also the name checked against the certificate of the server. Pass the host name rather than its IP address unless the certificate contains the IP address.
- The constructor throws when the address is invalid (`ArgumentException`) and when the host name cannot be resolved.

By default the host name is resolved by the system resolver. To resolve it another way, for instance with a fixed address, set [ServerAddressResolver](cref:Meziantou.Framework.DnsClient.DnsClientOptions.ServerAddressResolver):

<!-- ref:../../../samples/Meziantou.Framework.DnsClient.Samples/ReadmeExamples.cs;region=DnsClient_ServerAddressResolver;format=md-fenced-code-block;dedent=true -->
```csharp
// Resolves the host name of the DNS server itself, instead of asking the system resolver
var client = new DnsClient("dns.example.net", DnsClientProtocol.Tls, new DnsClientOptions
{
    ServerAddressResolver = hostName => [IPAddress.Parse("192.0.2.53")],
});
```
<!-- endref -->

## Connections

Opening a connection costs one round trip for TCP, and more for TLS and QUIC. With [Tcp](cref:Meziantou.Framework.DnsClient.DnsClientProtocol.Tcp), [Tls](cref:Meziantou.Framework.DnsClient.DnsClientProtocol.Tls) and [Quic](cref:Meziantou.Framework.DnsClient.DnsClientProtocol.Quic), the queries of a client share a connection, so create one client and keep it, rather than one per query:

- The first query opens the connection. The queries that run at the same time are sent on it without waiting for each other, and the server can answer them in any order.
- A server limits the number of queries it handles at once for a connection, commonly to 16 or more. When 12 queries of a connection wait for their response, the next ones use another connection, so a few queries that take long to answer do not delay all the others. A client shares at most 8 connections; when all of them have 12 waiting queries, the next query goes to the one with the fewest. A client with fewer waiting queries keeps using one connection.
- The connection closes after [ConnectionIdleTimeout](cref:Meziantou.Framework.DnsClient.DnsClientOptions.ConnectionIdleTimeout) (10 seconds by default) without a query in progress, and when the client is disposed. `Timeout.InfiniteTimeSpan` keeps it until the server closes it.
- When the server closes the connection, the next query opens another one. A query in progress is sent again on a new connection, unless it is the only one the connection carried: it then fails.
- Canceling a query, or its timeout, does not affect the other queries of the connection. The server can still be handling it, so once 6 canceled TCP or TLS queries have no response, the next queries use another connection.
- A [zone transfer](06-ZoneTransfers.md) has its own connection.

Set [ReuseConnections](cref:Meziantou.Framework.DnsClient.DnsClientOptions.ReuseConnections) to `false` to open a connection for each query, for instance with a server that does not support several queries per connection. These options also apply to the queries that a [Udp](cref:Meziantou.Framework.DnsClient.DnsClientProtocol.Udp) client sends again over TCP. They do not apply to [Https](cref:Meziantou.Framework.DnsClient.DnsClientProtocol.Https), whose connections are managed by its HTTP handler.

With [Https](cref:Meziantou.Framework.DnsClient.DnsClientProtocol.Https), the default handler opens another HTTP/2 or HTTP/3 connection when the requests in progress reach the limit of the server, commonly 100 for each connection. At most 800 queries of a client are in progress at the same time, so about 8 connections, and the next queries wait. The time they wait is part of their [Timeout](cref:Meziantou.Framework.DnsClient.DnsClientOptions.Timeout).

## Padding

Encryption hides the content of a query, but not its size, which often is enough to guess the name. With [Tls](cref:Meziantou.Framework.DnsClient.DnsClientProtocol.Tls), [Https](cref:Meziantou.Framework.DnsClient.DnsClientProtocol.Https) and [Quic](cref:Meziantou.Framework.DnsClient.DnsClientProtocol.Quic), the client adds the EDNS padding option to the queries, so that their size is a multiple of 128 bytes, as RFC 8467 recommends. A server that supports padding then pads its responses too.

Set [EnablePadding](cref:Meziantou.Framework.DnsClient.DnsClientOptions.EnablePadding) to `false` to send the queries without padding. A query without EDNS ([EnableEdns](cref:Meziantou.Framework.DnsClient.DnsClientOptions.EnableEdns) set to `false`) has no padding.

## DNS over HTTPS

For [Https](cref:Meziantou.Framework.DnsClient.DnsClientProtocol.Https), the server is the URL of the endpoint, such as `https://dns.example.net/dns-query`. The scheme must be `https`: an `http://` URL throws `ArgumentException`, because it would send the queries in clear text.

The client sends the queries with `HttpClient`. The HTTP options apply to this transport only:

<!-- ref:../../../samples/Meziantou.Framework.DnsClient.Samples/ReadmeExamples.cs;region=DnsClient_HttpsOptions;format=md-fenced-code-block;dedent=true -->
```csharp
using var handler = new SocketsHttpHandler
{
    PooledConnectionLifetime = TimeSpan.FromMinutes(5),
};

using var client = new DnsClient("https://dns.example.net/dns-query", DnsClientProtocol.Https, new DnsClientOptions
{
    HttpHandler = handler,
    HttpVersion = HttpVersion.Version30,
    HttpVersionPolicy = HttpVersionPolicy.RequestVersionOrLower,
    Timeout = TimeSpan.FromSeconds(10),
});

var response = await client.QueryAsync("example.com", DnsQueryType.A);
```
<!-- endref -->

- [HttpHandler](cref:Meziantou.Framework.DnsClient.DnsClientOptions.HttpHandler): the handler of the `HttpClient`, for a proxy, client certificates or connection settings. The client does not dispose it. Without one, the client creates a `SocketsHttpHandler` that renews its connections every two minutes, ignores the cookies of the server, does not follow its redirects, and opens another HTTP/2 or HTTP/3 connection when the current ones have as many requests in progress as the server accepts. With your own `SocketsHttpHandler`, which the client uses as it is:
  - set `UseCookies` to `false`, unless the server needs them: they let it follow the client across its queries;
  - set `AllowAutoRedirect` to `false`: otherwise, the server can send the queries to another one. The client throws an `HttpRequestException` for a redirect that the handler does not follow;
  - set `EnableMultipleHttp2Connections` and `EnableMultipleHttp3Connections` to `true` when many queries run at the same time: a server often accepts 100 requests in progress for a connection, and the next ones wait.
- [HttpVersion](cref:Meziantou.Framework.DnsClient.DnsClientOptions.HttpVersion): HTTP/2 by default, which every DNS over HTTPS server supports. Requesting HTTP/3 costs a failed QUIC attempt per connection on machines or servers without it.
- [HttpVersionPolicy](cref:Meziantou.Framework.DnsClient.DnsClientOptions.HttpVersionPolicy): `RequestVersionOrLower` by default, so the client falls back to an older version.

## DNS over QUIC

DNS over QUIC needs QUIC support from the operating system. Where it is missing, the constructor throws `PlatformNotSupportedException`, before any query, so you can fall back to another transport:

<!-- ref:../../../samples/Meziantou.Framework.DnsClient.Samples/ReadmeExamples.cs;region=DnsClient_QuicFallback;format=md-fenced-code-block;dedent=true -->
```csharp
DnsClient client;
try
{
    client = new DnsClient("dns.example.net", DnsClientProtocol.Quic);
}
catch (PlatformNotSupportedException)
{
    // QUIC is not available on this machine
    client = new DnsClient("https://dns.example.net/dns-query", DnsClientProtocol.Https);
}
```
<!-- endref -->

`QuicConnection.IsSupported` tells the same thing without creating a client.

Over QUIC, each query has its own stream, which pairs it with its response, so the message ID is not used: RFC 9250 requires it to be 0. The client always sends 0, even when [Id](cref:Meziantou.Framework.DnsClient.Query.DnsQueryMessage.Id) is set, and the response must have the ID 0. A response with another ID throws [DnsProtocolException](cref:Meziantou.Framework.DnsClient.DnsProtocolException).

## Truncated responses

A UDP response is limited in size. When an answer does not fit, the server sets the truncation (TC) flag, and the client sends the query again over TCP, to the same server, as RFC 1035 requires. Set [RetryTruncatedOverTcp](cref:Meziantou.Framework.DnsClient.DnsClientOptions.RetryTruncatedOverTcp) to `false` to get the truncated response instead:

<!-- ref:../../../tests/Meziantou.Framework.DnsClient.Tests/DnsClientIntegrationTests.cs;region=DnsClient_Truncation;format=md-fenced-code-block;dedent=true -->
```csharp
using var client = new DnsClient(serverAddress, DnsClientProtocol.Udp);
var response = await client.QueryAsync("big.example.com", DnsQueryType.TXT);

// The answer does not fit in a UDP message: the client asked again over TCP
Assert.False(response.Header.IsTruncated);
Assert.HasCount(40, response.Answers);

using var udpOnlyClient = new DnsClient(serverAddress, DnsClientProtocol.Udp, new DnsClientOptions
{
    RetryTruncatedOverTcp = false,
});
var truncatedResponse = await udpOnlyClient.QueryAsync("big.example.com", DnsQueryType.TXT);
Assert.True(truncatedResponse.Header.IsTruncated);
```
<!-- endref -->

A server can cut a truncated response in the middle of a record. Without the retry, [Answers](cref:Meziantou.Framework.DnsClient.Response.DnsResponseMessage.Answers), [Authorities](cref:Meziantou.Framework.DnsClient.Response.DnsResponseMessage.Authorities) and [AdditionalRecords](cref:Meziantou.Framework.DnsClient.Response.DnsResponseMessage.AdditionalRecords) then contain the records before the cut, and the counts of the header can be greater.

The retry only applies to [Udp](cref:Meziantou.Framework.DnsClient.DnsClientProtocol.Udp). [EdnsUdpPayloadSize](cref:Meziantou.Framework.DnsClient.DnsClientOptions.EdnsUdpPayloadSize) (1232 bytes by default, as RFC 9715 recommends) is the size the client advertises to the server; a larger value lets more answers fit in UDP, but large datagrams are often dropped by the network.
