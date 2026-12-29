---
title: Limits and hardening
description: Set the UDP response size, the timeouts and the concurrency limits, and know which malformed or hostile messages the server rejects.
---

## Options

All the limits are properties of [DnsServerOptions](cref:Meziantou.Framework.DnsServer.Hosting.DnsServerOptions):

<!-- ref:../../../samples/Meziantou.Framework.DnsServer.Samples/ReadmeExamples.cs;region=DnsServer_Limits;format=md-fenced-code-block;dedent=true -->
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

| Option | Default | Effect |
| --- | --- | --- |
| [MaxUdpResponseSize](cref:Meziantou.Framework.DnsServer.Hosting.DnsServerOptions.MaxUdpResponseSize) | 1232 bytes | The largest UDP response. Between 512 and 65535. |
| [MaxConcurrentUdpQueries](cref:Meziantou.Framework.DnsServer.Hosting.DnsServerOptions.MaxConcurrentUdpQueries) | 10,000 | How many UDP queries can be in progress at once, for all the UDP listeners. Further queries are dropped. |
| [TcpIdleTimeout](cref:Meziantou.Framework.DnsServer.Hosting.DnsServerOptions.TcpIdleTimeout) | 30 seconds | Closes a TCP or DNS over TLS connection that sends no complete query, or does not read its responses, for that long. `Timeout.InfiniteTimeSpan` disables it. |
| [QuicIdleTimeout](cref:Meziantou.Framework.DnsServer.Hosting.DnsServerOptions.QuicIdleTimeout) | 30 seconds | Closes an idle DNS over QUIC connection, and aborts a query that is not complete, or whose response is not read, after that long. `Timeout.InfiniteTimeSpan` disables it. |
| [MaxConcurrentQuicConnections](cref:Meziantou.Framework.DnsServer.Hosting.DnsServerOptions.MaxConcurrentQuicConnections) | 10,000 | How many DNS over QUIC connections can be open at once, for all the QUIC listeners. Further connections are closed. |
| [MaxPendingQuicConnections](cref:Meziantou.Framework.DnsServer.Hosting.DnsServerOptions.MaxPendingQuicConnections) | 10,000 | How many DNS over QUIC connections each QUIC listener can have in progress: the handshake is not complete, or the server did not accept the connection yet. Further connections are refused. |
| [MaxConcurrentQueriesPerConnection](cref:Meziantou.Framework.DnsServer.Hosting.DnsServerOptions.MaxConcurrentQueriesPerConnection) | 16 | How many queries a TCP, TLS or QUIC connection can have in progress at once. Further queries wait. |

The setters throw `ArgumentOutOfRangeException` when the value is not valid: a limit that is not positive, or a timeout that is zero or negative, other than `Timeout.InfiniteTimeSpan`.

To cap the number of TCP and DNS over TLS connections, set the limit of Kestrel, which also covers the HTTP endpoints of the application. It does not apply to DNS over QUIC connections, which Kestrel does not handle:

<!-- ref:../../../samples/Meziantou.Framework.DnsServer.Samples/ReadmeExamples.cs;region=DnsServer_KestrelLimits;format=md-fenced-code-block;dedent=true -->
```csharp
builder.WebHost.ConfigureKestrel(kestrel => kestrel.Limits.MaxConcurrentConnections = 1000);
```
<!-- endref -->

## UDP queries in progress

The server calls the handler for each UDP datagram as it arrives, and a datagram costs nothing to its sender, whose address can be forged. [MaxConcurrentUdpQueries](cref:Meziantou.Framework.DnsServer.Hosting.DnsServerOptions.MaxConcurrentUdpQueries) bounds the memory that the queries in progress use when the handler is slower than they arrive, for instance because it waits for an upstream server. Lower it when each query of your handler uses many resources, such as a connection to a database.

The queries above the limit are dropped, without an answer: the clients send them again. The server logs a warning with the number of dropped queries, at most every 10 seconds.

## Slow clients

The idle time of a TCP or DNS over TLS connection starts once all its queries are answered: a handler slower than [TcpIdleTimeout](cref:Meziantou.Framework.DnsServer.Hosting.DnsServerOptions.TcpIdleTimeout) does not close the connection. The bytes of an incomplete query do not restart it, so a client cannot keep a connection open by sending a query one byte at a time.

A client that sends queries without reading the responses is disconnected once the server has been waiting for [TcpIdleTimeout](cref:Meziantou.Framework.DnsServer.Hosting.DnsServerOptions.TcpIdleTimeout) to send 16 KB. A slow client that keeps reading gets its responses, however long they take. When the connection of a client is lost, the queries it sent that are not started yet are dropped. DNS over QUIC works in the same way with [QuicIdleTimeout](cref:Meziantou.Framework.DnsServer.Hosting.DnsServerOptions.QuicIdleTimeout), for each query: the packets that keep a QUIC connection alive do not give more time to an incomplete query.

A client that starts a QUIC handshake and stops answering counts toward [MaxPendingQuicConnections](cref:Meziantou.Framework.DnsServer.Hosting.DnsServerOptions.MaxPendingQuicConnections) until the handshake times out, after about 10 seconds. While the limit is reached, the listener refuses the connections of all the clients. Raise it when many clients connect at the same time, and lower it to use less memory.

A connection that the client resets, or that the server closes for one of these reasons, is logged at the `Debug` level.

## Response size

A UDP response is limited to the payload size the client advertises in its EDNS record, clamped between 512 bytes and [MaxUdpResponseSize](cref:Meziantou.Framework.DnsServer.Hosting.DnsServerOptions.MaxUdpResponseSize); without EDNS, 512 bytes. Keeping [MaxUdpResponseSize](cref:Meziantou.Framework.DnsServer.Hosting.DnsServerOptions.MaxUdpResponseSize) small also limits how much traffic a spoofed query can make the server send to its victim.

TCP, TLS, QUIC and HTTPS responses can be up to 65535 bytes, the limit of a DNS message.

When a response is too large, the server:

1. omits the records of the additional section that do not fit, starting from the last ones, without setting the TC flag: they are optional (RFC 2181), and the client does not ask again over TCP for them. The records of the same name and type are kept or omitted together. The TC flag is set when an omitted record is the address of a name server of a delegation, inside the delegated zone (RFC 9471);
2. when the answers and the authority records do not fit either, removes all the records and sets the TC flag, so the client asks again over TCP;
3. when the questions alone do not fit, removes them too.

The OPT record is always kept. Put the most useful records first in [AdditionalRecords](cref:Meziantou.Framework.DnsServer.Protocol.DnsMessage.AdditionalRecords).

## What the server rejects

Before the handler runs, the server:

- drops messages that have the QR flag set, which are responses rather than queries (RFC 5625), so two servers cannot be made to answer each other indefinitely;
- answers a message it cannot parse with [FormError](cref:Meziantou.Framework.DnsServer.Protocol.DnsResponseCode.FormError) (HTTP 400 for DNS over HTTPS), so the client does not wait for a timeout. A message with more than one OPT record is malformed (RFC 6891);
- answers a message with more than one question with [FormError](cref:Meziantou.Framework.DnsServer.Protocol.DnsResponseCode.FormError), without decoding the questions: a query has one question at most (RFC 9619);
- answers an EDNS version other than 0 with [BadVersion](cref:Meziantou.Framework.DnsServer.Protocol.DnsResponseCode.BadVersion) (RFC 6891);
- limits decompressed names to 255 bytes, requires compression pointers to point backwards and follows at most 127 pointers per name, so a crafted message cannot expand without limit or make decoding its names cost millions of pointer hops;
- limits the names of a query to 262,140 characters in total, four times the size of the largest message: with the compression, a few bytes give a long name, and a query could use much more memory than its size. A longer one is malformed. A usual query has one or two names;
- for DNS over HTTPS, rejects bodies larger than a DNS message before reading them.

The server does not limit the number of queries per client. A public server needs rate limiting: in the handler, by `context.RemoteEndPoint`, as `Meziantou.DnsProxy` does, or in front of the server.
