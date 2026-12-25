---
title: Configuration
description: Choose the allowed schemes, the blocked and allowed networks, the NAT64 prefixes, how mixed DNS answers are handled and which address is used.
---

[ServerSideRequestForgeryOptions](cref:Meziantou.Framework.Http.ServerSideRequestForgery.ServerSideRequestForgeryOptions) holds the policy. Its collections start with safe defaults, and the example below adds to them rather than replacing them:

<!-- ref:../../../tests/Meziantou.Framework.Http.ServerSideRequestForgery.Tests/ServerSideRequestForgeryOptionsTests.cs;region=ServerSideRequestForgery_Usage;format=md-fenced-code-block;dedent=true -->
```csharp
var options = new ServerSideRequestForgeryOptions
{
    ResolutionStrategy = IpAddressResolutionStrategy.PreferIpv4,
    DisallowMixedSafeAndUnsafeIpAddresses = true,
};

options.SafeSchemes.Add("https");
options.SafeSchemes.Add("wss");

// Public addresses of the application's own infrastructure
options.UnsafeIpNetworks.Add(IPNetwork.Parse("20.30.40.0/24"));

// An internal service that the requests can reach
options.SafeIpNetworks.Add(IPNetwork.Parse("10.20.30.40/32"));

var handler = new ServerSideRequestForgeryClientHandler(new SocketsHttpHandler { UseProxy = false }, options);

using var httpClient = new HttpClient(handler, disposeHandler: true);
```
<!-- endref -->

| Option | Default | Meaning |
| --- | --- | --- |
| [SafeSchemes](cref:Meziantou.Framework.Http.ServerSideRequestForgery.ServerSideRequestForgeryOptions.SafeSchemes) | `https`, `wss` | The schemes a request may use, compared case-insensitively. |
| [UnsafeIpNetworks](cref:Meziantou.Framework.Http.ServerSideRequestForgery.ServerSideRequestForgeryOptions.UnsafeIpNetworks) | See below | The networks a connection must not reach. |
| [SafeIpNetworks](cref:Meziantou.Framework.Http.ServerSideRequestForgery.ServerSideRequestForgeryOptions.SafeIpNetworks) | Empty | The networks a connection may reach even when [UnsafeIpNetworks](cref:Meziantou.Framework.Http.ServerSideRequestForgery.ServerSideRequestForgeryOptions.UnsafeIpNetworks) contains them. |
| [Nat64Networks](cref:Meziantou.Framework.Http.ServerSideRequestForgery.ServerSideRequestForgeryOptions.Nat64Networks) | `64:ff9b::/96` | The NAT64 prefixes of the network, whose addresses are checked as the IPv4 address they embed. See [IPv6-only networks](#ipv6-only-networks). |
| [DisallowMixedSafeAndUnsafeIpAddresses](cref:Meziantou.Framework.Http.ServerSideRequestForgery.ServerSideRequestForgeryOptions.DisallowMixedSafeAndUnsafeIpAddresses) | `true` | Reject a host name that resolves to both allowed and blocked addresses. |
| [ResolutionStrategy](cref:Meziantou.Framework.Http.ServerSideRequestForgery.ServerSideRequestForgeryOptions.ResolutionStrategy) | [PreferIpv4](cref:Meziantou.Framework.Http.ServerSideRequestForgery.IpAddressResolutionStrategy.PreferIpv4) | Which allowed address to connect to. |
| [Logger](cref:Meziantou.Framework.Http.ServerSideRequestForgery.ServerSideRequestForgeryOptions.Logger) | `NullLogger.Instance` | Where rejections are logged. See [Handling rejections](04-HandlingRejections.md). |

The options are read on every request and on every connection, after the handler is created.

## Allowed schemes

[SafeSchemes](cref:Meziantou.Framework.Http.ServerSideRequestForgery.ServerSideRequestForgeryOptions.SafeSchemes) contains `https` and `wss`. A request with another scheme, `http` included, is rejected, whether it opens a connection or reuses one. So is a redirect that opens a connection with another scheme. Call `Clear()` first to define the list from scratch:

<!-- ref:../../../tests/Meziantou.Framework.Http.ServerSideRequestForgery.Tests/ServerSideRequestForgeryOptionsTests.cs;region=ServerSideRequestForgery_ClearDefaults;format=md-fenced-code-block;dedent=true -->
```csharp
var options = new ServerSideRequestForgeryOptions();
options.SafeSchemes.Clear();
options.SafeSchemes.Add("https");
```
<!-- endref -->

`SocketsHttpHandler` follows the redirects itself, and uses the same connections for `http` and `ws`, and for `https` and `wss`. When only one scheme of a pair is allowed, a redirect to the other one is therefore followed without a check of its scheme if a connection to this host is already open. The address of this connection was validated when it was opened. Set `AllowAutoRedirect` to `false` on the `SocketsHttpHandler` to decide which redirects to follow.

## Blocked networks

[UnsafeIpNetworks](cref:Meziantou.Framework.Http.ServerSideRequestForgery.ServerSideRequestForgeryOptions.UnsafeIpNetworks) starts with the ranges that are not public destinations:

| Networks | What they are |
| --- | --- |
| `0.0.0.0/8`, `::/96` | Unspecified addresses, and the deprecated IPv4-compatible IPv6 range |
| `127.0.0.0/8`, `::1/128` | Loopback |
| `10.0.0.0/8`, `172.16.0.0/12`, `192.168.0.0/16` | Private IPv4 networks |
| `fc00::/7`, `fec0::/10` | Private IPv6 networks (unique local and site-local) |
| `169.254.0.0/16`, `fe80::/10` | Link-local, including the cloud metadata address `169.254.169.254` |
| `168.63.129.16/32` | The virtual address of the Azure platform, which serves the agent, the DNS and the DHCP of a virtual machine |
| `100.64.0.0/10` | Carrier-grade NAT |
| `224.0.0.0/4`, `ff00::/8` | Multicast |
| `192.0.2.0/24`, `198.51.100.0/24`, `203.0.113.0/24`, `2001:db8::/32`, `3fff::/20` | Documentation |
| `192.0.0.0/24`, `192.88.99.0/24`, `198.18.0.0/15`, `240.0.0.0/4`, `2001::/23` | Protocol assignments, and deprecated, benchmarking and experimental ranges |
| `::ffff:0:0:0/96`, `64:ff9b::/96`, `64:ff9b:1::/48`, `2001::/32`, `2002::/16` | IPv6 ranges that embed an IPv4 address (IPv4-translated, NAT64, Teredo, 6to4) |
| Every IPv6 range outside `2000::/3` | Not allocated to public addresses: the global unicast addresses are all in `2000::/3` |

An IPv4 address written as an IPv6 address (`::ffff:127.0.0.1`) is checked as the IPv4 address it maps, and a network written this way (`::ffff:10.0.0.0/104`) matches the IPv4 addresses. An address that is neither IPv4 nor IPv6 is always rejected.

Add the networks of your own infrastructure that are public but must not be reached, such as the public addresses of your internal services.

Several default networks overlap: `fd00::1` is in `fc00::/7`, and `::1` is in `::1/128`, `::/96` and `::/8`. Removing one of them is therefore not a reliable way to allow an address. Add the address to [SafeIpNetworks](cref:Meziantou.Framework.Http.ServerSideRequestForgery.ServerSideRequestForgeryOptions.SafeIpNetworks) instead.

## Allow an internal host

[SafeIpNetworks](cref:Meziantou.Framework.Http.ServerSideRequestForgery.ServerSideRequestForgeryOptions.SafeIpNetworks) takes precedence: an address it contains is allowed even when [UnsafeIpNetworks](cref:Meziantou.Framework.Http.ServerSideRequestForgery.ServerSideRequestForgeryOptions.UnsafeIpNetworks) contains it too. Use it to reach one internal service without opening the range around it:

<!-- ref:../../../tests/Meziantou.Framework.Http.ServerSideRequestForgery.Tests/ServerSideRequestForgeryClientHandlerTests.cs;region=ServerSideRequestForgery_AllowInternalHost;format=md-fenced-code-block;dedent=true -->
```csharp
var options = new ServerSideRequestForgeryOptions();

// Allow one internal service, reached over plain HTTP. The rest of 127.0.0.0/8 stays blocked.
options.SafeSchemes.Add("http");
options.SafeIpNetworks.Add(IPNetwork.Parse("127.0.0.1/32"));

var handler = new ServerSideRequestForgeryClientHandler(new SocketsHttpHandler { UseProxy = false }, options);
using var httpClient = new HttpClient(handler, disposeHandler: true);

var text = await httpClient.GetStringAsync(new Uri($"http://127.0.0.1:{port}/"));
Assert.Equal("ok", text);
```
<!-- endref -->

Keep the entries narrow: a broad network in [SafeIpNetworks](cref:Meziantou.Framework.Http.ServerSideRequestForgery.ServerSideRequestForgeryOptions.SafeIpNetworks) silently re-opens every blocked address it covers.

## IPv6-only networks

On an IPv6-only network, the DNS server (DNS64) answers with an IPv6 address for a host that only has an IPv4 one. The address starts with a NAT64 prefix and embeds the IPv4 address, and a gateway translates the connection. An address that starts with a prefix of [Nat64Networks](cref:Meziantou.Framework.Http.ServerSideRequestForgery.ServerSideRequestForgeryOptions.Nat64Networks) is checked as the IPv4 address it embeds: `64:ff9b::808:808` is allowed as `8.8.8.8` is, and `64:ff9b::a00:1` is rejected as `10.0.0.1` is.

The collection contains the well-known prefix, `64:ff9b::/96`. Add the prefix of your operator or of your cloud provider when the network uses another one:

<!-- ref:../../../tests/Meziantou.Framework.Http.ServerSideRequestForgery.Tests/ServerSideRequestForgeryOptionsTests.cs;region=ServerSideRequestForgery_Nat64Networks;format=md-fenced-code-block;dedent=true -->
```csharp
var options = new ServerSideRequestForgeryOptions();

// The NAT64 prefix of the operator. 64:ff9b::/96 is already in the collection.
options.Nat64Networks.Add(IPNetwork.Parse("2001:db8:64::/96"));
```
<!-- endref -->

- The network must be an IPv6 network of 32, 40, 48, 56, 64 or 96 bits, the lengths for which RFC 6052 defines the position of the IPv4 address. Any other one throws an `ArgumentException`.
- A network of [UnsafeIpNetworks](cref:Meziantou.Framework.Http.ServerSideRequestForgery.ServerSideRequestForgeryOptions.UnsafeIpNetworks) that contains the whole prefix, such as the default `64:ff9b::/96`, does not block its addresses. A network inside the prefix does.
- Do not add a NAT64 prefix to [SafeIpNetworks](cref:Meziantou.Framework.Http.ServerSideRequestForgery.ServerSideRequestForgeryOptions.SafeIpNetworks): every IPv4 address, private ones included, would be reachable through it.
- Remove `64:ff9b::/96` from the collection to block all its addresses.

## Host names with mixed addresses

A host name can resolve to several addresses, some allowed and some blocked. With [DisallowMixedSafeAndUnsafeIpAddresses](cref:Meziantou.Framework.Http.ServerSideRequestForgery.ServerSideRequestForgeryOptions.DisallowMixedSafeAndUnsafeIpAddresses) set to `true` (the default), such a host is rejected: a DNS answer that mixes a public and a private address can be an attempt to reach an internal host. Set it to `false` to drop the blocked addresses and connect to one of the others.

A host name whose addresses are all blocked is always rejected.

## Choose the address to connect to

[ResolutionStrategy](cref:Meziantou.Framework.Http.ServerSideRequestForgery.ServerSideRequestForgeryOptions.ResolutionStrategy) picks the address among the allowed ones:

| Strategy | Address |
| --- | --- |
| [IpAddressResolutionStrategy.PreferIpv4](cref:Meziantou.Framework.Http.ServerSideRequestForgery.IpAddressResolutionStrategy.PreferIpv4) (default) | The first IPv4 address, or the first address when there is none |
| [IpAddressResolutionStrategy.Ipv4Only](cref:Meziantou.Framework.Http.ServerSideRequestForgery.IpAddressResolutionStrategy.Ipv4Only) | The first IPv4 address; a host with none is rejected |
| [IpAddressResolutionStrategy.Ipv6Only](cref:Meziantou.Framework.Http.ServerSideRequestForgery.IpAddressResolutionStrategy.Ipv6Only) | The first IPv6 address; a host with none is rejected |
| [IpAddressResolutionStrategy.Random](cref:Meziantou.Framework.Http.ServerSideRequestForgery.IpAddressResolutionStrategy.Random) | A random address |
| [IpAddressResolutionStrategy.RoundRobin](cref:Meziantou.Framework.Http.ServerSideRequestForgery.IpAddressResolutionStrategy.RoundRobin) | Each address in turn, one connection after the other |

When the connection to the chosen address fails, the strategy is asked again among the addresses that remain, so its constraint holds: [Ipv4Only](cref:Meziantou.Framework.Http.ServerSideRequestForgery.IpAddressResolutionStrategy.Ipv4Only) never falls back to IPv6, and [PreferIpv4](cref:Meziantou.Framework.Http.ServerSideRequestForgery.IpAddressResolutionStrategy.PreferIpv4) tries IPv6 only once every IPv4 address failed.

To implement another rule, derive from [IpAddressResolutionStrategy](cref:Meziantou.Framework.Http.ServerSideRequestForgery.IpAddressResolutionStrategy) and override [ResolveAsync](cref:Meziantou.Framework.Http.ServerSideRequestForgery.IpAddressResolutionStrategy.ResolveAsync). It receives the allowed addresses and the options, and returns the address to connect to. Returning an address that is not in the list rejects the request, and so does throwing a [ServerSideRequestForgeryException](cref:Meziantou.Framework.Http.ServerSideRequestForgery.ServerSideRequestForgeryException).

## Name resolution

The host name of a request is resolved each time a connection is opened, and the results are not cached. A host name that resolves to a public address when it is checked and to a private one when it is used (DNS rebinding) is therefore validated against the address the connection actually uses. An IP address in the URL is used as is, without a DNS query.

Every connection is validated, including the ones `SocketsHttpHandler` opens to follow a redirect. A request that reuses a connection goes to the address that was validated when the connection was opened.
