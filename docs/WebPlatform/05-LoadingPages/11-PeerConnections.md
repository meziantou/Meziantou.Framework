---
title: Peer connections
description: Connect the WebRTC peer connections of the pages to each other, exchange data channel messages and tracks, and negotiate the session descriptions.
---

The pages create WebRTC connections with `RTCPeerConnection` ([WebRTC](https://w3c.github.io/webrtc-pc/)). The library implements the offer/answer negotiation of JSEP: `createOffer()`, `createAnswer()`, `setLocalDescription()` (with or without a description), `setRemoteDescription()`, rollbacks, the signaling states, the transceivers and their directions, the codecs and the header extensions of the media descriptions, `negotiationneeded`, `track` and the remote streams. The session descriptions are SDP documents that the pages exchange, as in a browser.

The network is emulated in the process: there is no UDP socket, STUN or TURN server. Each connection gathers one host candidate on the loopback address, and two connections of the process connect to each other when they have exchanged their descriptions and at least one candidate (`icecandidate` events, `addIceCandidate()`, or the candidates of a description created after the gathering). A connection whose `iceTransportPolicy` is `relay` gathers no candidate, as there is no TURN server:

- The ICE, DTLS and SCTP transports go through their states (`checking`, `connecting`, `connected`), with their events. The DTLS handshake fails (`fingerprint-failure`) when the fingerprint of the remote description is not the one of the certificate of the remote connection.
- The data channels open, in-band or negotiated (`negotiated: true` with the same `id`), and their messages (text, `ArrayBuffer`, `Blob`) are delivered to the remote channel by tasks of the event loop. `close()` closes the remote channel too (`closing`, then `close`), as does closing the connection.
- The tracks are not encoded, unless a script transforms their frames (see [Encoded transforms](#encoded-transforms)): the remote track plays the media of the sent track. It is muted until the remote peer sends it, as when the RTP packets arrive, and a media element that plays it has no frame until then. A track that is disabled, muted or ended is received as black frames and silence, so the content of a cross-origin media element or canvas is never sent. The layers of a simulcast sender all carry the full track, unless a script transforms the frames.

The connections can be in different pages or browsing contexts of the process, and the event loops of these browsing contexts can run on different threads: the connections, their messages and their media reach the other page through tasks of its event loop. Between two event loops, the frames and the audio samples of a track are copied, and the page that receives them gets them once its own event loop runs. A connection whose remote peer is not in the process connects only through a provider (see below); without one, it does not connect.

As in Chromium, a page with a connection that is not closed is not kept in the back/forward cache: the reason reported by `notRestoredReasons` is `rtc`. The connections of a page are closed when the page goes away: a navigation, the removal of its frame, or [BrowsingContext.Dispose()](cref:Meziantou.Framework.WebPlatform.Dom.BrowsingContext.Dispose). The other end sees it as a call of `close()`.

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

## Connect to a peer outside of the process

`BrowsingContextOptions.WebRtc` connects the pages to the peers of your application: a WebRTC stack, a media server, or a scripted peer in a test. The library still negotiates the descriptions: the page exchanges them with its own signaling, as in a browser, so your signaling server sees the offer of the page and returns the answer of your peer. When the remote description names a peer that is not in the process and the connection has a remote candidate, `RtcNetworkProvider.ConnectAsync` gets the descriptions, the ICE username fragments, the DTLS fingerprints and roles, and the remote candidates, and returns the `RtcRemotePeer` that plays the remote end:

- The connection is `checking` until the task completes. The token of [ConnectAsync](cref:Meziantou.Framework.WebPlatform.Dom.RtcNetworkProvider.ConnectAsync) is canceled when the connection is closed first; [OnClosed](cref:Meziantou.Framework.WebPlatform.Dom.RtcRemotePeer.OnClosed) is then called on the peer that your provider returns anyway, on the thread that completes the task. It is `connected` when the task returns a peer, and `failed` when it returns null or fails. The DTLS fingerprint is not checked: your provider authenticates the peer.
- The peer gets the data channels of the page ([OnDataChannelOpened](cref:Meziantou.Framework.WebPlatform.Dom.RtcRemotePeer.OnDataChannelOpened), negotiated channels included), their messages ([OnMessageReceived](cref:Meziantou.Framework.WebPlatform.Dom.RtcRemotePeer.OnMessageReceived)) and their closing ([OnDataChannelClosed](cref:Meziantou.Framework.WebPlatform.Dom.RtcRemotePeer.OnDataChannelClosed)), and the closing of the connection ([OnClosed](cref:Meziantou.Framework.WebPlatform.Dom.RtcRemotePeer.OnClosed)), by the page or because the page went away. These methods run on the thread of the event loop.
- The peer opens channels (`OpenDataChannel`: the page gets a `datachannel` event), sends text and binary messages (`RtcRemoteDataChannel.Send`), closes channels, and closes the connection (`Close`). These methods can be called from any thread: their effects are queued as tasks of the event loop.
- `SetMediaSource` sends media on a media description: the remote track of the page whose `mid` matches is unmuted, and its sinks (a `video` element, `ImageCapture`, `MediaRecorder`, Web Audio) pull the frames and samples of your `RtcRemoteMediaSource`.

The event loop does not wait for the task of the provider: if you run it until it is idle, run it again once the task completes. The media that the page sends is not given to the peer.

<!-- ref:../../../tests/Meziantou.Framework.WebPlatform.Tests/JavaScript/WebRtcTests.cs;region=WebPlatform_WebRtcRemotePeerTypes;format=md-fenced-code-block;dedent=true -->
```csharp
// The remote peer of the page: it answers the messages of the page, and opens a channel of its own
private sealed class EchoPeer : RtcRemotePeer
{
    protected override void OnDataChannelOpened(RtcRemoteDataChannel channel)
    {
        OpenDataChannel("from-remote")?.Send("welcome");
    }

    protected override void OnMessageReceived(RtcRemoteDataChannel channel, ReadOnlyMemory<byte> data, bool isText)
    {
        channel.Send("echo: " + System.Text.Encoding.UTF8.GetString(data.Span));
    }
}

// Connects the connections of the pages to the peers outside of the process
private sealed class EchoNetwork : RtcNetworkProvider
{
    public override Task<RtcRemotePeer?> ConnectAsync(RtcConnectionRequest request, CancellationToken cancellationToken)
    {
        // request.RemoteUsernameFragment identifies the peer of the answer, request.RemoteCandidates its addresses
        return Task.FromResult<RtcRemotePeer?>(new EchoPeer());
    }
}

// The signaling server of the page: GET /signal?offer=... returns the answer of the remote peer
private sealed class SignalingServer : DocumentLoader
{
    public override ValueTask<DocumentResource?> LoadAsync(DocumentRequest request, CancellationToken cancellationToken)
    {
        var query = new Uri(request.Url).Query;
        var offer = Uri.UnescapeDataString(query["?offer=".Length..]);
        return ValueTask.FromResult<DocumentResource?>(new DocumentResource(CreateAnswer(offer)));
    }

    // The answer of the remote peer: its ICE credentials, its DTLS role and its candidate
    private static string CreateAnswer(string offer)
    {
        var lines = offer.Split("\r\n", StringSplitOptions.RemoveEmptyEntries).Select(line => line switch
        {
            _ when line.StartsWith("a=ice-ufrag:", StringComparison.Ordinal) => "a=ice-ufrag:remote",
            _ when line.StartsWith("a=ice-pwd:", StringComparison.Ordinal) => "a=ice-pwd:remotepasswordremotepassword",
            "a=setup:actpass" => "a=setup:active",
            "a=recvonly" => "a=sendonly",
            _ => line,
        });
        return string.Join("\r\n", lines) + "\r\na=candidate:1 1 udp 2122260223 192.0.2.1 50000 typ host\r\n";
    }
}
```
<!-- endref -->

<!-- ref:../../../tests/Meziantou.Framework.WebPlatform.Tests/JavaScript/WebRtcTests.cs;region=WebPlatform_WebRtcRemotePeer;format=md-fenced-code-block;dedent=true -->
```csharp
using var engine = new JavaScriptScriptEngine();
using var context = new BrowsingContext(new BrowsingContextOptions
{
    ScriptEngine = engine,
    DocumentLoader = new SignalingServer(),
    WebRtc = new WebRtcOptions { Provider = new EchoNetwork() },
});

await context.NavigateAsync("https://example.com/", _ => """
    <script>
      const log = [];
      const show = text => { log.push(text); document.title = log.join(', ') + ' (' + pc.connectionState + ')'; };
      const pc = new RTCPeerConnection();
      pc.ondatachannel = e => e.channel.onmessage = m => show(e.channel.label + ': ' + m.data);

      const channel = pc.createDataChannel('chat');
      channel.onopen = () => channel.send('hello');
      channel.onmessage = e => show(e.data);

      (async () => {
        await pc.setLocalDescription();
        const answer = await fetch('/signal?offer=' + encodeURIComponent(pc.localDescription.sdp));
        await pc.setRemoteDescription({ type: 'answer', sdp: await answer.text() });
      })();
    </script>
    """);

await context.EventLoop.RunUntilIdleAsync();
Assert.Equal("from-remote: welcome, echo: hello (connected)", context.Document.Title);
```
<!-- endref -->

## Certificates and ICE servers

`RTCPeerConnection.generateCertificate()` creates the certificates of the connections (ECDSA P-256 and RSASSA-PKCS1-v1_5 with SHA-256). The ICE servers of the configuration are validated (the URLs of RFC 7064 and RFC 7065, the credentials of the TURN servers), but they are not contacted.

## Statistics and DTMF

`getStats()` of the connections, the senders and the receivers reports the statistics of the emulated network: the connection, the transport, the candidates and the certificates, the data channels (their messages and bytes), the codecs, the media sources and the RTP streams. No packet is lost or retransmitted, and the members that a browser computes from its codecs or from its audio device are missing.

`RTCRtpSender.dtmf` plays the tones of `insertDTMF()` with the clock of the event loop and fires the `tonechange` events. The tones are not sent to the peer.

## Transports and bundling

Before the negotiation, a connection has one transport for each media description with the `balanced` (the default) and `max-compat` bundle policies, and a single one with `max-bundle`. The media that the answer bundles then share the transport of the first one. The media of a description without BUNDLE keep their own transports.

## Encoded transforms

`RTCRtpScriptTransform` gives the encoded frames of a sender or a receiver to a worker, which can change them before they are sent or decoded. The frames are encoded and decoded by the codecs of [MediaCodecs](cref:Meziantou.Framework.WebPlatform.Dom.BrowsingContextOptions.MediaCodecs): the video in VP8 and the audio in Opus. Without a backend that supports these codecs, the transforms receive no frame. Each layer of a simulcast sender is encoded at its size (`scaleResolutionDownBy`). See [Audio and video codecs](10-AudioAndVideoCodecs.md).

## Not implemented

The SFrame transforms and the `createEncodedStreams()` method of Chromium, the ICE failures (consent freshness, unreachable candidates) and the media sent to an `RtcRemotePeer` are not implemented.
