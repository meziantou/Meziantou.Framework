---
title: Response validation
description: Which NTP replies the client accepts, Kiss-o'-Death refusals, and why the result must not drive a security decision.
---

## What the client checks

The socket of the client is connected to the server, so the operating system drops datagrams from any other address. With [ValidateResponse](cref:Meziantou.Framework.Ntp.NtpClientOptions.ValidateResponse) set to `true`, the default, the client also requires that a reply:

- echoes the transmit timestamp of the request in its originate timestamp, byte for byte (RFC 5905 TEST2), which ties the reply to this request. The client sends a random value instead of the time, so the reply cannot be guessed and the request does not disclose the clock of the machine;
- has version 3 or 4, and the server mode;
- has a stratum from 1 to 15: 0 is a [Kiss-o'-Death packet](#kiss-o-death-replies), 16 is a server that is not synchronized, and the values above are reserved (RFC 5905 section 7.3);
- does not report an alarm condition (`LeapIndicator.AlarmCondition`), which means the clock of the server is not synchronized.

With [AuthenticationKey](cref:Meziantou.Framework.Ntp.NtpClientOptions.AuthenticationKey) set, it also requires a valid MAC, whatever [ValidateResponse](cref:Meziantou.Framework.Ntp.NtpClientOptions.ValidateResponse) is. See [Authentication](06-Authentication.md).

A reply that fails is ignored, and the client keeps waiting for a valid one until [Timeout](cref:Meziantou.Framework.Ntp.NtpClientOptions.Timeout): a single stray or forged datagram cannot make the query fail. Even with [ValidateResponse](cref:Meziantou.Framework.Ntp.NtpClientOptions.ValidateResponse) set to `false`, the client ignores packets that are too short, replies without an originate timestamp, and replies without receive and transmit timestamps that are not Kiss-o'-Death packets.

## Kiss-o'-Death replies

A server that refuses to answer sends a Kiss-o'-Death packet: stratum 0, and a four-letter code in the reference identifier. With validation on, the query ends with [NtpKissOfDeathException](cref:Meziantou.Framework.Ntp.NtpKissOfDeathException) as soon as the client receives a packet that answers its request, with one of these codes:

| [KissCode](cref:Meziantou.Framework.Ntp.NtpKissOfDeathException.KissCode) | Meaning | What to do |
| --- | --- | --- |
| `RATE` | The client queries too often. | Query the server less often. |
| `DENY`, `RSTR` | The client is not allowed to query the server. | Do not query the server again. |

<!-- ref:../../tests/Meziantou.Framework.NtpClient.Tests/NtpClientTests.cs;region=NtpClient_KissOfDeath;format=md-fenced-code-block;dedent=true -->
```csharp
var client = new NtpClient("127.0.0.1", new NtpClientOptions { Port = port });

var exception = await Assert.ThrowsAsync<NtpKissOfDeathException>(() => client.QueryAsync());

// RATE: query the server less often. DENY, RSTR: do not query it again.
Assert.Equal("RATE", exception.KissCode);
```
<!-- endref -->

The client does not retry the query, whatever [RetryCount](cref:Meziantou.Framework.Ntp.NtpClientOptions.RetryCount) is. When the host name has several addresses, it queries the next one; [MeasureAsync](cref:Meziantou.Framework.Ntp.NtpClient.MeasureAsync) does not query the addresses that refused again. The client keeps no memory of the refusals between two calls: it is up to the caller to stop, or to wait before the next one.

The other codes, such as `INIT` (the server is not synchronized yet), require nothing from the client (RFC 5905 section 7.4): it ignores the packet, as any invalid reply. With [AuthenticationKey](cref:Meziantou.Framework.Ntp.NtpClientOptions.AuthenticationKey) set, it also ignores a refusal without a valid MAC, such as the `RATE` reply of [NtpServer](cref:Meziantou.Framework.Ntp.NtpServer), since anyone could forge it.

To get the packet instead of an exception, set [ValidateResponse](cref:Meziantou.Framework.Ntp.NtpClientOptions.ValidateResponse) to `false`, then check [IsKissOfDeath](cref:Meziantou.Framework.Ntp.NtpResponse.IsKissOfDeath) and [KissCode](cref:Meziantou.Framework.Ntp.NtpResponse.KissCode) on the response. The receive and transmit timestamps of such a reply carry no time, and can be the default value: its offset and its delay are zero, do not use them.

## What the checks do not protect against

The checks tie a reply to the request; they do not authenticate the server. An attacker who can read and inject packets on the path to the server can still choose the time the client reports, unless the client and the server share a key: see [Authentication](06-Authentication.md). The library does not implement NTS (RFC 8915).

Do not use an unauthenticated result alone for a security decision, such as the validity period of a certificate or a token. To limit the risk, query several servers and let the majority outvote a wrong one (see [Several servers](04-MeasuringAccurately.md#several-servers)), and check [RootDispersion](cref:Meziantou.Framework.Ntp.NtpResponse.RootDispersion) and [Stratum](cref:Meziantou.Framework.Ntp.NtpResponse.Stratum).
