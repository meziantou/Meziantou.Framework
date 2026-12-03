---
title: Peer connections
description: Connect the WebRTC peer connections of the pages to each other, exchange data channel messages and tracks, and negotiate the session descriptions.
---

The pages create WebRTC connections with `RTCPeerConnection` ([WebRTC](https://w3c.github.io/webrtc-pc/)). The library
implements the offer/answer negotiation of JSEP: `createOffer()`, `createAnswer()`, `setLocalDescription()` (with or
without a description), `setRemoteDescription()`, rollbacks, the signaling states, the transceivers and their
directions, the codecs and the header extensions of the media descriptions, `negotiationneeded`, `track` and the remote
streams. The session descriptions are SDP documents that the pages exchange, as in a browser.

The network is emulated in the process: there is no UDP socket, STUN or TURN server. Each connection gathers one host
candidate on the loopback address, and two connections of the process connect to each other when they have exchanged
their descriptions and at least one candidate (`icecandidate` events, `addIceCandidate()`, or the candidates of a
description created after the gathering). A connection whose `iceTransportPolicy` is `relay` gathers no candidate, as
there is no TURN server:

- The ICE, DTLS and SCTP transports go through their states (`checking`, `connecting`, `connected`), with their events.
  The DTLS handshake fails (`fingerprint-failure`) when the fingerprint of the remote description is not the one of the
  certificate of the remote connection.
- The data channels open, in-band or negotiated (`negotiated: true` with the same `id`), and their messages (text,
  `ArrayBuffer`, `Blob`) are delivered to the remote channel by tasks of the event loop. `close()` closes the remote
  channel too (`closing`, then `close`), as does closing the connection.
- The tracks are not encoded: the remote track plays the media of the sent track. It is muted until the remote peer
  sends it, as when the RTP packets arrive, and a media element that plays it has no frame until then. The layers of a
  simulcast sender all carry the full track.

The connections can be in different pages or browsing contexts of the process. A connection of a page cannot connect to
a peer outside of the process.

As in Chromium, a page with a connection that is not closed is not kept in the back/forward cache: the reason reported by
`notRestoredReasons` is `rtc`.

<!-- ref:../../../tests/Meziantou.Framework.WebPlatform.Tests/JavaScript/WebRtcTests.cs;region=WebPlatform_WebRtcDataChannel;format=md-fenced-code-block;dedent=true -->
```csharp
using var engine = new JavaScriptScriptEngine();
using var context = new BrowsingContext(new BrowsingContextOptions { ScriptEngine = engine });

// The two connections of the page connect to each other: the network is emulated in the process
await context.NavigateAsync("https://example.com/", _ => """
    <script>
      const pc1 = new RTCPeerConnection();
      const pc2 = new RTCPeerConnection();
      pc1.onicecandidate = e => pc2.addIceCandidate(e.candidate);
      pc2.onicecandidate = e => pc1.addIceCandidate(e.candidate);
      pc2.ondatachannel = e => e.channel.onmessage = m => e.channel.send(m.data.toUpperCase());

      const channel = pc1.createDataChannel('chat');
      channel.onopen = () => channel.send('hello');
      channel.onmessage = e => document.title = e.data + ' ' + pc1.connectionState;

      (async () => {
        await pc1.setLocalDescription();
        await pc2.setRemoteDescription(pc1.localDescription);
        await pc2.setLocalDescription();
        await pc1.setRemoteDescription(pc2.localDescription);
      })();
    </script>
    """);

await context.EventLoop.RunUntilIdleAsync();
Assert.Equal("HELLO connected", context.Document.Title);
```
<!-- endref -->

`RTCPeerConnection.generateCertificate()` creates the certificates of the connections (ECDSA P-256 and RSASSA-PKCS1-v1_5
with SHA-256). The ICE servers of the configuration are validated (the URLs of RFC 7064 and RFC 7065, the credentials of
the TURN servers), but they are not contacted.

The statistics (`getStats()`), DTMF, the encoded transforms, the transfer of the data channels to workers and the ICE
failures (consent freshness, unreachable candidates) are not implemented.
