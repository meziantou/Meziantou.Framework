---
title: Configuration
description: Configure the upstream resolvers, the filter lists, your own records, the cache, the rate limit and DNSSEC.
---

Every setting is in the `DnsProxy` section of the configuration. See [Change the settings](02-RunningTheProxy.md#change-the-settings) for the ways to set them; the examples use command-line arguments.

## Upstreams

`Upstreams` lists the resolvers the proxy forwards to. Each entry has a `Url`, a `Name` (shown on the diagnostics page) and a `Priority`:

```bash
Meziantou.DnsProxy --DnsProxy:Upstreams:0:Name=Primary --DnsProxy:Upstreams:0:Url=https://dns.example.net/dns-query --DnsProxy:Upstreams:1:Name=Fallback --DnsProxy:Upstreams:1:Url=tls://dns.example.org --DnsProxy:Upstreams:1:Priority=1
```

The scheme of the URL selects the transport:

| URL | Transport |
| --- | --- |
| `https://host/path` | DNS over HTTPS, to that URL, with HTTP/2 or HTTP/1.1 |
| `h3://host/path` | DNS over HTTPS, to `https://host/path`, with HTTP/3, or HTTP/2 when HTTP/3 does not work |
| `quic://host`, `quic://host:port` | DNS over QUIC, port 853 by default |
| `tls://host`, `tls://host:port` | DNS over TLS, port 853 by default |
| `tcp://host`, `udp://host` | Plain TCP or UDP, port 53 by default |

- The host is a name or an IP address. Put an IPv6 address in brackets, with or without a port: `tls://[2001:db8::1]`, `udp://[2001:db8::1]:5353`.
- The proxy tries the upstreams in `Priority` order, lowest first, for every query. A transport failure, a timeout (5 seconds), `ServerFailure`, `Refused` or an answer that is still truncated over TCP moves on to the next one. `NoError` and `NameError` are answers: they are returned at once. When every upstream fails, the client gets the last `ServerFailure` or `Refused`, or `ServerFailure`. These failures are not cached.
- The names of the answer are forwarded with the same bytes, spaces and backslashes included. A name with a label that holds a dot or a byte above 0x7F cannot be forwarded: the client gets `ServerFailure`, which is not cached, and the log has a warning.
- The queries share the connections to an upstream. The proxy opens another connection when the current one has many queries without an answer, so the slow answers of a few names do not delay the other queries. See [Connections](../03-DnsClient/02-Protocols.md#connections).
- The redirects of a DNS over HTTPS upstream are not followed: the query fails, and the next upstream is tried. Use the URL that answers the queries.
- There is no health tracking: an upstream that is down is tried again for each query, before the next one.
- Where QUIC is not supported, a `quic://host` upstream is replaced by DNS over HTTPS to `https://host/dns-query`, with a warning in the log. An `h3://` upstream then uses HTTP/2, with a warning too.
- When an `h3://` upstream does not answer over HTTP/3 within 2 seconds, for instance because the network blocks UDP, the proxy sends the query to the same server over HTTP/2. If the server answers, the proxy logs a warning and uses HTTP/2 for the next 5 minutes, then one query tries HTTP/3 again.
- A `quic://` upstream has no such fallback: on a network that blocks UDP, each query waits for its timeout. Remove these upstreams there, or give them a higher `Priority` value than the `https://` ones.
- A URL with another scheme, or without a scheme, stops the proxy at startup.

By default, the proxy uses six public resolvers, over DNS over HTTPS and DNS over QUIC. The `appsettings.json` of the project lists them, in `Upstreams`:

<!-- ref:../../../src/Meziantou.DnsProxy/appsettings.json;format=md-fenced-code-block;language=json -->
```json
{
  "Logging": {
    "LogLevel": {
      "Default": "Information",
      "Microsoft.AspNetCore": "Warning"
    }
  },
  "AllowedHosts": "localhost",
  "DnsProxy": {
    "DnsPort": 5053,
    "HttpPort": 5080,
    "BindAddresses": [],
    "AllowedClientNetworks": [],
    "DnsOverHttpsPort": 0,
    "DnsOverHttpsPath": "/dns-query",
    "DnsOverTlsPort": 0,
    "DnsOverQuicPort": 0,
    "CertificatePath": "",
    "CertificatePassword": "",
    "DiagnosticsHistoryCapacity": 10000,
    "FilterRefreshInterval": "00:30:00",
    "FilterDownloadTimeout": "00:02:00",
    "MaxFilterListSizeInBytes": 67108864,
    "BlockListCacheFolderPath": "",
    "PositiveCacheDuration": "00:05:00",
    "NegativeCacheDuration": "00:05:00",
    "MaximumCacheDuration": "01:00:00",
    "MaxCacheEntries": 10000,
    "MaxCacheSizeInBytes": 33554432,
    "MaxDnsQueriesPerClientPerMinute": 600,
    "MaxConcurrentUpstreamQueriesPerClient": 32,
    "RateLimitIPv6PrefixLength": 64,
    "MaxConcurrentUdpQueries": 4096,
    "FilterAliases": true,
    "DnssecValidationMode": "None",
    "BootstrapDnsServers": [
      "9.9.9.9",
      "149.112.112.112",
      "1.1.1.1",
      "1.0.0.1",
      "2620:fe::fe",
      "2620:fe::9",
      "2606:4700:4700::1111",
      "2606:4700:4700::1001"
    ],
    "Upstreams": [
      {
        "Name": "Cloudflare H3",
        "Url": "h3://cloudflare-dns.com/dns-query",
        "Priority": 0
      },
      {
        "Name": "NextDNS DoQ",
        "Url": "quic://dns.nextdns.io",
        "Priority": 1
      },
      {
        "Name": "Quad9 DoQ",
        "Url": "quic://dns.quad9.net",
        "Priority": 2
      },
      {
        "Name": "Cloudflare DoH",
        "Url": "https://cloudflare-dns.com/dns-query",
        "Priority": 3
      },
      {
        "Name": "NextDNS DoH",
        "Url": "https://dns.nextdns.io",
        "Priority": 4
      },
      {
        "Name": "Quad9 DoH",
        "Url": "https://dns.quad9.net/dns-query",
        "Priority": 5
      }
    ],
    "Filters": [
      {
        "Url": "https://adguardteam.github.io/HostlistsRegistry/assets/filter_1.txt",
        "Format": "AdBlock"
      },
      {
        "Url": "https://raw.githubusercontent.com/StevenBlack/hosts/master/hosts",
        "Format": "Hosts"
      }
    ],
    "CustomRecords": [
      {
        "Domain": "localhost",
        "Type": "A",
        "Value": "127.0.0.1"
      },
      {
        "Domain": "localhost",
        "Type": "AAAA",
        "Value": "::1"
      }
    ]
  }
}
```
<!-- endref -->

### Bootstrap servers

An upstream URL has a host name, which must be resolved without the proxy itself. `BootstrapDnsServers` lists the IP addresses of the DNS servers that resolve it, over UDP:

- For DNS over HTTPS upstreams, the host name is resolved for each new connection, and the result is cached for five minutes.
- For TLS, QUIC, TCP and UDP upstreams, the host name is resolved once, at startup; the proxy does not start when it cannot be resolved.
- The servers are tried in order. A server that fails, or does not answer within two seconds, is skipped, and the resolution gives up after five seconds. The IPv4 addresses are used when only the AAAA query fails.
- Entries that are not IP addresses are ignored. Without any valid entry, the system resolver is used.

## Filter lists

`Filters` lists the block lists. Each entry has a `Url` and a `Format` ([AutoDetect](cref:Meziantou.Framework.DnsFilter.DnsFilterListFormat.AutoDetect), [Hosts](cref:Meziantou.Framework.DnsFilter.DnsFilterListFormat.Hosts), [DomainsOnly](cref:Meziantou.Framework.DnsFilter.DnsFilterListFormat.DomainsOnly) or [AdBlock](cref:Meziantou.Framework.DnsFilter.DnsFilterListFormat.AdBlock); see [Formats](../05-DnsFilter/02-FilterLists.md#formats)):

```bash
Meziantou.DnsProxy --DnsProxy:Filters:0:Url=https://lists.example.net/ads.txt --DnsProxy:Filters:0:Format=AdBlock
```

| Setting | Default | Use |
| --- | --- | --- |
| `FilterRefreshInterval` | 30 minutes | How often the lists are downloaded again. |
| `FilterDownloadTimeout` | 2 minutes | The longest download of one list. |
| `MaxFilterListSizeInBytes` | 64 MB | The largest list. A larger one is rejected. |
| `BlockListCacheFolderPath` | `meziantou/dnsproxy/block-lists` in the local application data folder | Where the downloaded lists are kept. |

- At startup, the proxy loads the lists from the cache folder, so filtering works at once, then downloads them.
- A refresh sends the `ETag` and `Last-Modified` values of the last download (`If-None-Match` and `If-Modified-Since`), so a server that supports them does not send a list that did not change. The rules are only loaded again when the text of a list changed.
- When a download fails (error, timeout, size limit), the proxy keeps the last good version of that list and logs a warning. A list that has never been downloaded has no rules until a download succeeds.
- A download that is not a list is rejected in the same way, for instance the page of a captive portal or of an expired domain. The proxy rejects a web page, a text without any valid rule, an empty text when the list had rules, and a text with less than one valid rule in ten lines when the previous version had more. The warning gives the reason.
- The lines that are not valid rules are skipped, and their number is logged with a few examples. See [See the lines that were skipped](../05-DnsFilter/02-FilterLists.md#see-the-lines-that-were-skipped).
- The URL must be `http` or `https`: local files are not supported.
- A blocked query gets NXDOMAIN. An exception rule (`@@`) lets the query go to the cache and the upstreams.
- The rules also apply to the targets of the `CNAME`, `HTTPS` and `SVCB` records of an answer. With `||tracker.example.net^`, a query for `metrics.example.com` gets NXDOMAIN when this name is an alias of `tracker.example.net`. An exception for the name of the query, or for the target, allows the answer. A `$dnsrewrite` rule does not apply to the targets. An answer with more than 32 different targets gets `ServerFailure`, unless an exception allows the name of the query. Set `FilterAliases` to `false` to only check the name of the query.
- `$client` rules match by client address only: the proxy does not know the names of the clients, nor any tags, so `$client` rules with a name and `$ctag` rules never match. See [Client rules](../05-DnsFilter/04-ClientRules.md).
- A `$dnsrewrite` rule is answered with a TTL of 60 seconds, for the types A, AAAA, CNAME, PTR, NS, TXT, MX, SRV and CAA. The proxy only answers queries of the type of the rewrite: a CNAME rewrite answers CNAME queries, and an A query for the same name gets an empty `NoError` answer. A rewrite of a type outside this list, such as SVCB, is answered as a block.

By default, the proxy uses two public block lists, one in Adblock format and one hosts file.

## Custom records

`CustomRecords` defines your own records, for the names of your local network. Each entry has a `Domain`, a `Type` (`A` by default) and a `Value`, or several `Values`:

```bash
Meziantou.DnsProxy --DnsProxy:CustomRecords:0:Domain=nas.home.arpa --DnsProxy:CustomRecords:0:Value=192.168.1.11 --DnsProxy:CustomRecords:1:Domain=nas.home.arpa --DnsProxy:CustomRecords:1:Type=AAAA --DnsProxy:CustomRecords:1:Value=fd00::11
```

| `Type` | `Value` |
| --- | --- |
| `A` | An IPv4 address: `192.168.1.11` |
| `AAAA` | An IPv6 address: `fd00::11` |
| `CNAME`, `PTR`, `NS` | A domain name |
| `TXT` | The text |
| `MX` | The preference and the host: `10 mail.home.arpa` |
| `SRV` | The priority, the weight, the port and the target: `10 5 443 service.home.arpa` |
| `CAA` | The flags, the tag and the value: `0 issue ca.example.net` |

- Custom records are answered first, before the filter lists, the cache and the upstreams, with a TTL of 60 seconds. Block lists and the pause of the filtering do not affect them.
- The name must match exactly, without case: there are no wildcards, and subdomains are not included.
- A query for a type the name has no custom record of goes on to the filter lists and the upstreams. A CNAME custom record therefore does not answer A queries.
- The internationalized names are converted to punycode, in `Domain` and in `Value`: a record for `пример.example` answers the queries for `xn--e1afmkfd.example`.
- A `TXT` value longer than 255 bytes, such as a DKIM key, is split into several strings of the same record.
- An entry with an unknown type, an invalid name or an invalid value is skipped with a warning at startup. The queries for it are then handled as if it did not exist.

## Cache

| Setting | Default | Use |
| --- | --- | --- |
| `PositiveCacheDuration` | 5 minutes | The longest time an answer is cached. |
| `NegativeCacheDuration` | 5 minutes | The longest time an NXDOMAIN or empty answer is cached. |
| `MaximumCacheDuration` | 1 hour | The longest time any answer is cached. |
| `MaxCacheEntries` | 10000 | The number of cached answers. 0 disables the cache. |
| `MaxCacheSizeInBytes` | 32 MB | The memory the cached answers can use, estimated from their records. 0 disables the cache. |

- An answer is cached for the lowest TTL of its records, capped by these durations. This also applies to a negative answer, whose records are the SOA record and the DNSSEC proof. A negative answer without records is cached for `NegativeCacheDuration`.
- `ServerFailure`, `Refused` and the other error codes are not cached, nor are blocked, rewritten and custom answers.
- A cached answer is served with its remaining lifetime as the TTL of its records.
- When the cache is full, the expired answers are removed first, then the oldest ones. An answer larger than a tenth of `MaxCacheSizeInBytes` is not cached.
- The answers obtained with and without the DNSSEC OK and CD flags are cached separately.

## Rate limit

`MaxDnsQueriesPerClientPerMinute` (600 by default) limits the queries of each client, in fixed one-minute windows. The queries over the limit get `Refused`. 0 disables the limit.

- An IPv4 client is identified by its address, whether it reaches a listener on `0.0.0.0` or on `::`.
- An IPv6 client is identified by the first 64 bits of its address, because a host can use any address of its network. All the machines of a /64 network then share the limit: when the clients of your own network use IPv6, raise the limit, or set `RateLimitIPv6PrefixLength` to 128 to count each address. The link-local addresses (`fe80::/10`) are always counted one by one.

`MaxConcurrentUpstreamQueriesPerClient` (32 by default) limits the queries of each client that wait for the upstreams at the same time, so that a client whose queries get no answer does not use all the connections to the upstreams, which would delay the other clients. The clients are identified as above. The next queries of the client wait for the ones in progress. They get `Refused` after 5 seconds, or when 256 queries of the client already wait. The cached, blocked and custom answers do not count, nor do the queries that wait for the same question of another query. Raise the limit when a client forwards the queries of many machines, such as a router. 0 disables the limit.

`MaxConcurrentUdpQueries` (4096 by default) limits the UDP queries handled at the same time, for all the clients, since the source address of a UDP query can be forged. The queries over the limit are dropped, and the clients send them again.

## DNSSEC

The proxy forwards the DNSSEC OK flag of the client to the upstream, and returns the DNSSEC records (`RRSIG`, `NSEC`, `NSEC3`, `DS`, `DNSKEY`) to the client, so a validating client can check the answers itself. The CD flag (checking disabled) of the client is forwarded too, and copied to the answer: a validating upstream then returns the records it finds invalid instead of `ServerFailure`. The proxy never sets the AD flag, since it does not tell the client that it validated an answer.

[DnssecValidationMode](cref:Meziantou.Framework.DnsClient.DnssecValidationMode) ([None](cref:Meziantou.Framework.DnsClient.DnssecValidationMode.None) by default) is passed to the upstream clients. With [Local](cref:Meziantou.Framework.DnsClient.DnssecValidationMode.Local), they validate each answer locally, but the proxy does not use the result: a [Bogus](cref:Meziantou.Framework.DnsClient.Response.DnssecValidationStatus.Bogus) answer is still returned to the client. [Local](cref:Meziantou.Framework.DnsClient.DnssecValidationMode.Local) also sets the CD flag on the upstream queries, which asks the upstream resolvers not to validate. Keep the default [None](cref:Meziantou.Framework.DnsClient.DnssecValidationMode.None) unless you need the validation work for another reason.
