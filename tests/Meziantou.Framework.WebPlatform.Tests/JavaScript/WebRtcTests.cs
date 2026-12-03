using Meziantou.Framework.WebPlatform.Dom;
using Meziantou.Framework.WebPlatform.JavaScript;
using Meziantou.Framework.WebPlatform.Scripting;
using Meziantou.Framework.WebPlatform.Tests.Scripting;

namespace Meziantou.Framework.WebPlatform.Tests.JavaScript;

/// <summary>WebRTC (https://w3c.github.io/webrtc-pc/): the session descriptions, the candidates, and two connections of a page.</summary>
public sealed class WebRtcTests : IDisposable
{
    private readonly BrowsingContextScope _contexts = new();
    private readonly List<ScriptError> _errors = [];
    private readonly ScriptEngine _engine = TestScriptEngines.Create();

    public void Dispose()
    {
        _contexts.Dispose();
        TestScriptEngines.Dispose(_engine);
    }

    /// <summary>Runs a script and returns the value it assigns to <c>document.title</c> (after the event loop is idle).</summary>
    private string Run(string script)
    {
        var context = _contexts.Create(new BrowsingContextOptions
        {
            ScriptEngine = _engine,
            UnhandledScriptError = (_, error) => _errors.Add(error),
        });

        var document = context.Navigate("https://example.com/", _ => "<script>" + script + "</script>");
        _contexts.EventLoop.RunUntilIdle();
        Assert.Empty(_errors.Select(error => error.Message));
        return document.Title;
    }

    [Fact]
    public void Sdp_ParsesAndSerializes()
    {
        var description = SdpDescription.Parse("v=0\no=- 1 2 IN IP4 127.0.0.1\ns=-\nt=0 0\na=group:BUNDLE 0\nm=audio 9 UDP/TLS/RTP/SAVPF 111 0\nc=IN IP4 0.0.0.0\na=mid:0\na=sendonly\na=rtpmap:111 opus/48000/2\n", out _);

        Assert.NotNull(description);
        Assert.Equal("BUNDLE 0", description.GetSessionAttribute("group"));
        var media = Assert.Single(description.Media);
        Assert.Equal(("audio", 9, "UDP/TLS/RTP/SAVPF"), (media.Media, media.Port, media.Protocol));
        Assert.Equal(["111", "0"], media.Formats);
        Assert.Equal("0", RtcPeerConnection.GetMid(media));
        Assert.Equal(RtcRtpTransceiverDirection.SendOnly, RtcPeerConnection.GetDirection(media));
        Assert.Equal("v=0\r\no=- 1 2 IN IP4 127.0.0.1\r\ns=-\r\nt=0 0\r\na=group:BUNDLE 0\r\nm=audio 9 UDP/TLS/RTP/SAVPF 111 0\r\nc=IN IP4 0.0.0.0\r\na=mid:0\r\na=sendonly\r\na=rtpmap:111 opus/48000/2\r\n", description.ToString());

        var codecs = RtcPeerConnection.ParseCodecs(media);
        Assert.Equal([("audio/opus", 48000u, (ushort?)2), ("audio/PCMU", 8000u, (ushort?)1)], codecs.Select(codec => (codec.MimeType, codec.ClockRate, codec.Channels)));
    }

    [Theory]
    [InlineData("", 1)]
    [InlineData("Invalid SDP", 1)]
    [InlineData("v=0\r\nm=audio 9 RTP/AVP 0\r\n", 0)]
    [InlineData("v=0\r\no=- 1 2 IN IP4 127.0.0.1\r\nm=audio 70000 RTP/AVP 0\r\n", 3)]
    [InlineData("v=0\r\no=- 1 2 IN IP4 127.0.0.1\r\na=\r\n", 3)]
    [InlineData("v=1\r\n", 1)]
    public void Sdp_ReportsTheInvalidLine(string text, int expectedLine)
    {
        Assert.Null(SdpDescription.Parse(text, out var line));
        Assert.Equal(expectedLine, line);
    }

    [Fact]
    public void IceCandidate_ParsesTheAttribute()
    {
        var candidate = new RtcIceCandidate(new RtcLocalIceCandidateInit
        {
            Candidate = "candidate:3 1 udp 1686052607 203.0.113.1 50001 typ srflx raddr 192.168.0.1 rport 50000 tcptype passive",
            SdpMid = "0",
        });

        Assert.Equal(("3", RtcIceComponent.Rtp, RtcIceProtocol.Udp, 1686052607u), (candidate.Foundation, candidate.Component, candidate.Protocol, candidate.Priority));
        Assert.Equal(("203.0.113.1", (ushort?)50001, RtcIceCandidateType.Srflx), (candidate.Address, candidate.Port, candidate.Type));
        Assert.Equal(("192.168.0.1", (ushort?)50000), (candidate.RelatedAddress, candidate.RelatedPort));
        Assert.Null(IceCandidateAttribute.Parse("candidate:1 1 udp 1 1.2.3.4 1 typ srflx"));
        Assert.Null(IceCandidateAttribute.Parse("candidate:1 1 udp 1 1.2.3.4 65536 typ host"));
        Assert.Throws<TypeErrorException>(() => new RtcIceCandidate(new RtcLocalIceCandidateInit { Candidate = "" }));
    }

    [Theory]
    [InlineData("stun:stun.example.org", "stun")]
    [InlineData("stuns:stun.example.org:5349", "stuns")]
    [InlineData("turn:turn.example.org?transport=tcp", "turn")]
    [InlineData("turns:[2001:db8::1]:5349", "turns")]
    public void IceServerUrl_Valid(string url, string scheme)
    {
        Assert.Equal(scheme, RtcPeerConnection.ParseIceServerUrl(url));
    }

    [Theory]
    [InlineData("")]
    [InlineData("http://example.com")]
    [InlineData("stun:")]
    [InlineData("stun:example.org:131071")]
    [InlineData("stun:2001:db8::1")]
    [InlineData("stun:example.org?transport=udp")]
    [InlineData("turn:example.org?transport=datachannel")]
    [InlineData("stun:user@example.org")]
    [InlineData("stun:example.org/path")]
    public void IceServerUrl_Invalid(string url)
    {
        var exception = Assert.Throws<DomException>(() => RtcPeerConnection.ParseIceServerUrl(url));
        Assert.Equal("SyntaxError", exception.Name);
    }

    [Fact]
    public async Task PeerConnection_ExchangeMessagesBetweenTwoConnections()
    {
        #region WebPlatform_WebRtcDataChannel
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
        #endregion
    }

    [Fact]
    public void PeerConnection_NegotiatesTheTransceivers()
    {
        var result = Run("""
            (async () => {
              const log = [];
              const pc1 = new RTCPeerConnection();
              const pc2 = new RTCPeerConnection();
              pc1.onnegotiationneeded = () => log.push('negotiationneeded');
              pc1.onsignalingstatechange = () => log.push('pc1 ' + pc1.signalingState);
              pc2.ontrack = e => log.push('track ' + e.track.kind + ' ' + e.streams.length + ' ' + e.transceiver.mid);
              const transceiver = pc1.addTransceiver('audio', { direction: 'sendrecv', streams: [new MediaStream()] });
              await new Promise(resolve => setTimeout(resolve, 0));
              const offer = await pc1.createOffer();
              log.push(offer.sdp.includes('m=audio 9 UDP/TLS/RTP/SAVPF 111') ? 'audio offered' : offer.sdp);
              await pc1.setLocalDescription(offer);
              log.push('mid ' + transceiver.mid);
              await pc2.setRemoteDescription(offer);
              const answer = await pc2.createAnswer();
              log.push(answer.sdp.includes('a=recvonly') ? 'recvonly' : answer.sdp);
              await pc2.setLocalDescription(answer);
              await pc1.setRemoteDescription(answer);
              log.push('current ' + transceiver.currentDirection);
              try { await pc1.setLocalDescription({ type: 'answer', sdp: answer.sdp }); } catch (e) { log.push(e.name); }
              try { await pc1.setRemoteDescription({ type: 'offer', sdp: 'Invalid SDP' }); } catch (e) { log.push(e.name + ' ' + e.errorDetail + ' ' + e.sdpLineNumber); }
              transceiver.stop();
              await pc1.setLocalDescription();
              await pc2.setRemoteDescription(pc1.localDescription);
              await pc2.setLocalDescription();
              await pc1.setRemoteDescription(pc2.localDescription);
              log.push('transceivers ' + pc1.getTransceivers().length + ' ' + pc2.getTransceivers().length);
              document.title = log.join(', ');
            })();
            """);

        Assert.Equal("negotiationneeded, audio offered, pc1 have-local-offer, mid 0, track audio 1 0, recvonly, pc1 stable, current sendonly, InvalidModificationError, OperationError sdp-syntax-error 1, pc1 have-local-offer, pc1 stable, transceivers 0 0", result);
    }

    [Fact]
    public void PeerConnection_RollsBackALocalOffer()
    {
        var result = Run("""
            (async () => {
              const pc = new RTCPeerConnection();
              const transceiver = pc.addTransceiver('video');
              await pc.setLocalDescription();
              const before = [pc.signalingState, transceiver.mid, pc.pendingLocalDescription === pc.localDescription].join(' ');
              await pc.setLocalDescription({ type: 'rollback' });
              let error = '';
              try { await pc.setLocalDescription({ type: 'rollback' }); } catch (e) { error = e.name; }
              document.title = [before, pc.signalingState, String(transceiver.mid), String(pc.localDescription), error].join(' ');
            })();
            """);

        Assert.Equal("have-local-offer 0 true stable null null InvalidStateError", result);
    }
}
