---
title: Limitations
description: What the DNS packages do not do, so you can plan around it.
---

## DnsClient

- **One server per client.** The client does not read the DNS settings of the machine, does not try several servers, and does not resolve names recursively from the root: it asks the server you name.
- **No cache of the answers.** Every call sends a query: cache the answers yourself, for their TTL. Only the local DNSSEC validation keeps the keys and the delegations it validated.
- **No retry after a timeout.** A query is sent again only when its UDP answer is truncated or lacks the cookie of the server, over TCP, and when the server closes a connection that several queries share. See [Errors and timeouts](03-DnsClient/05-ErrorsAndTimeouts.md).
- **No dynamic updates.** The [Update](cref:Meziantou.Framework.DnsClient.Query.DnsOpCode.Update) opcode can be sent with [SendAsync](cref:Meziantou.Framework.DnsClient.DnsClient.SendAsync), but a [DnsQueryMessage](cref:Meziantou.Framework.DnsClient.Query.DnsQueryMessage) has no prerequisite or update section.
- **Zone transfers need TCP or TLS.** [TransferZoneAsync](cref:Meziantou.Framework.DnsClient.DnsClient.TransferZoneAsync) does not support DNS over HTTPS and DNS over QUIC. See [Zone transfers](03-DnsClient/06-ZoneTransfers.md).
- **No SIG(0), TKEY or GSS-TSIG.** TSIG uses a shared key with HMAC-SHA256, SHA-384, SHA-512, SHA-1 or MD5, and truncated MACs are rejected. See [TSIG and cookies](03-DnsClient/07-TsigAndCookies.md).
- **DNSSEC validation** supports the algorithms 8, 10, 13, 14, 15 and 16 only. See [DNSSEC](03-DnsClient/04-Dnssec.md).
- **No custom certificate validation** for DNS over TLS and DNS over QUIC: the certificate must be trusted by the machine. For DNS over HTTPS, set [HttpHandler](cref:Meziantou.Framework.DnsClient.DnsClientOptions.HttpHandler).

## DnsServer

- **No zone files, cache, recursion or DNSSEC signing.** The handler builds every answer.
- **ASP.NET Core only.** The server needs a `WebApplication` to map its handler, and TCP and DNS over TLS listeners are Kestrel endpoints. The package depends on the ASP.NET Core shared framework and is not marked as compatible with trimming.
- **No zone transfers or dynamic updates**: the handler gets the message, but the server sends one response message.
- **No rate limiting.** See [Limits and hardening](04-DnsServer/05-LimitsAndHardening.md).
- **One handler** for every query and every transport.

## DnsFilter

- **DNS rules only.** The web modifiers of ad blocker lists (`$third-party`, `$script`, ...) and cosmetic rules (`example.com##.banner`) do not apply to DNS: these rules are skipped and reported.
- **Hosts files block.** The IP address of a hosts entry is ignored. See [Formats](05-DnsFilter/02-FilterLists.md#formats).
- **No list download.** The library parses text you provide: download and refresh the lists yourself, or use `Meziantou.DnsProxy`.

## DnsProxy

- **Configuration is read at startup**; filter lists are refreshed on their interval.
- **Client names and tags are not known**, so `$client` rules with a name and `$ctag` rules never match. See [Filter lists](06-DnsProxy/03-Configuration.md#filter-lists).
- **Rewrites answer the type of the rewrite only**, and blocked names get NXDOMAIN.
- **Local DNSSEC validation does not filter answers.** See [DNSSEC](06-DnsProxy/03-Configuration.md#dnssec).
- **The DNS over HTTPS listener and the diagnostics page are bound to the loopback address.**
- **No persistence**: the query history and the cache are in memory.
- **The certificate is a PFX file**, read at startup: restart the proxy after renewing it. On Windows, the intermediate certificates are only sent when the proxy runs as an administrator, or when they are in the certificate store of the machine. See [Serving the network](06-DnsProxy/04-ServingTheNetwork.md#enable-dns-over-tls-https-and-quic).
- **Names with a dot or a non-ASCII byte inside a label cannot be forwarded**: DnsServer cannot represent them, so an upstream answer that has one, such as a DNS-SD instance named `Printer v2.1`, gets `ServerFailure`. See [Upstreams](06-DnsProxy/03-Configuration.md#upstreams).
