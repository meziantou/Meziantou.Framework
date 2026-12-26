using System.Collections.Concurrent;
using Meziantou.Framework.WebPlatform.Dom;
using Meziantou.Framework.WebPlatform.JavaScript;
using Meziantou.Framework.WebPlatform.Media;
using Meziantou.Framework.WebPlatform.Scripting;
using Meziantou.Framework.WebPlatform.Tests.Scripting;
using Microsoft.Extensions.Time.Testing;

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
    /// <param name="script">The script to run.</param>
    /// <param name="timeProvider">The clock of the page, or null for the system clock.</param>
    /// <param name="step">The time by which the clock advances between two runs of the event loop, for one second (100 ms by default).</param>
    private string Run(string script, FakeTimeProvider? timeProvider = null, TimeSpan? step = null)
    {
        var period = step ?? TimeSpan.FromMilliseconds(100);
        var context = _contexts.Create(new BrowsingContextOptions
        {
            ScriptEngine = _engine,
            UnhandledScriptError = (_, error) => _errors.Add(error),
            TimeProvider = timeProvider ?? TimeProvider.System,
        });

        var document = context.Navigate("https://example.com/", _ => "<script>" + script + "</script>");
        _contexts.EventLoop.RunUntilIdle();
        for (var elapsed = TimeSpan.Zero; timeProvider is not null && elapsed < TimeSpan.FromSeconds(1); elapsed += period)
        {
            timeProvider.Advance(period);
            _contexts.EventLoop.RunUntilIdle();
        }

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

    [Fact]
    public void Sdp_RepeatedFormats_AreDescribedOnce()
    {
        var formats = string.Join(' ', Enumerable.Repeat("96 97", 20_000));
        var lines = string.Concat(Enumerable.Range(0, 20_000).Select(i => $"a=rtcp-fb:{98 + (i % 30)} nack\na=fmtp:{98 + (i % 30)} x={i}\n"));
        var description = SdpDescription.Parse($"v=0\no=- 0 3 IN IP4 127.0.0.1\ns=-\nt=0 0\nm=video 9 UDP/TLS/RTP/SAVPF {formats}\n{lines}a=rtpmap:96 VP8/90000\na=rtcp-fb:96 nack\na=rtcp-fb:96 nack pli\na=fmtp:96 a=1\na=fmtp:96 a=2\na=rtpmap:97 rtx/90000\na=fmtp:97 apt=96\n", out _);

        Assert.NotNull(description);
        var codecs = RtcPeerConnection.ParseCodecs(Assert.Single(description.Media));
        Assert.Equal(["96 video/VP8 a=1 nack,nack pli", "97 video/rtx apt=96 "], codecs.Select(codec => $"{codec.PayloadType} {codec.MimeType} {codec.Fmtp} {string.Join(',', codec.Feedback)}"));
    }

    [Fact]
    public void Sdp_IgnoresTheFormatsWithALeadingZero()
    {
        var description = SdpDescription.Parse("v=0\no=- 0 3 IN IP4 127.0.0.1\ns=-\nt=0 0\nm=audio 9 UDP/TLS/RTP/SAVPF 00 8\n", out _);

        Assert.NotNull(description);
        var media = Assert.Single(description.Media);
        Assert.Equal(["00", "8"], media.Formats);
        var codec = Assert.Single(RtcPeerConnection.ParseCodecs(media));
        Assert.Equal((8, "audio/PCMA"), ((int)codec.PayloadType, codec.MimeType));
    }

    [Fact]
    public void Sdp_IgnoresTheNumbersWithTrailingNulCharacters()
    {
        var description = SdpDescription.Parse("v=0\no=- 0 3 IN IP4 127.0.0.1\ns=-\nt=0 0\nm=audio 9 UDP/TLS/RTP/SAVPF 9\0\0 8 96\na=rtpmap:96 opus/48000\0\na=extmap:1\0 urn:ietf:params:rtp-hdrext:sdes:mid\n", out _);

        Assert.NotNull(description);
        var media = Assert.Single(description.Media);
        Assert.Equal(["9\0\0", "8", "96"], media.Formats);
        var codec = Assert.Single(RtcPeerConnection.ParseCodecs(media));
        Assert.Equal((8, "audio/PCMA"), ((int)codec.PayloadType, codec.MimeType));
        Assert.Empty(RtcPeerConnection.ParseHeaderExtensions(media));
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
    [InlineData("stun:[fe80::1%25eth0]")]
    [InlineData("stun:[::%20#/@]")]
    public void IceServerUrl_Invalid(string url)
    {
        var exception = Assert.Throws<DomException>(() => RtcPeerConnection.ParseIceServerUrl(url));
        Assert.Equal("SyntaxError", exception.Name);
    }

    [Fact]
    public async Task PeerConnection_RemoteOfferWithTheIndexOfAMediaDescriptionAsMid()
    {
        using var engine = new JavaScriptScriptEngine(TestScriptEngines.DefaultOptions);
        using var context = new BrowsingContext(new BrowsingContextOptions { ScriptEngine = engine });

        // The data channel has no a=mid: its index, 0, is the mid of the rejected audio media description
        await context.NavigateAsync("https://example.com/", _ => """
            <script>
              const sdp = 'v=0\r\no=- 2 2 IN IP4 127.0.0.1\r\ns=-\r\nt=0 0\r\na=ice-ufrag:abcd\r\na=ice-pwd:abcdefghijklmnopqrstuvwx\r\n' +
                'a=fingerprint:sha-256 0F:74:31:25:CB:A2:13:EC:28:6F:6D:2C:61:FF:5D:C2:BC:B9:DB:3D:98:14:8D:1A:BB:EA:33:0C:A4:60:A8:8E\r\na=setup:actpass\r\n' +
                'm=application 9 UDP/DTLS/SCTP webrtc-datachannel\r\nc=IN IP4 0.0.0.0\r\na=sctp-port:5000\r\n' +
                'm=audio 0 UDP/TLS/RTP/SAVPF 0\r\nc=IN IP4 0.0.0.0\r\na=mid:0\r\n';
              const pc = new RTCPeerConnection();
              pc.setRemoteDescription({ type: 'offer', sdp }).then(() => document.title = 'applied', e => document.title = e.name + ' ' + pc.signalingState);
            </script>
            """);

        await context.EventLoop.RunUntilIdleAsync();
        Assert.Equal("OperationError stable", context.Document.Title);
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

    #region WebPlatform_WebRtcRemotePeerTypes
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
    #endregion

    [Fact]
    public async Task PeerConnection_ConnectsToARemotePeer()
    {
        #region WebPlatform_WebRtcRemotePeer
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
        #endregion
    }

    [Fact]
    public async Task PeerConnection_RemotePeerReceivesTheChannelsAndTheClose()
    {
        var network = new RecordingNetwork();
        var title = await RunWithRemotePeer(network, """
            const log = [];
            const pc = new RTCPeerConnection();
            const channel = pc.createDataChannel('chat', { protocol: 'json' });
            const negotiated = pc.createDataChannel('side', { negotiated: true, id: 42 });
            pc.ondatachannel = e => {
              const remote = e.channel;
              log.push('datachannel ' + remote.label + ' ' + remote.id + ' ' + remote.readyState);
              remote.onclose = () => {
                log.push('remote closed ' + remote.readyState);
                channel.send('text');
                channel.send(new Uint8Array([1, 2, 3]).buffer);
                negotiated.send('side message');
                channel.close();
              };
            };
            channel.onclose = () => { log.push('closed'); document.title = log.join(', '); };
            """);

        Assert.Equal("datachannel host 0 open, remote closed closed, closed", title);
        var peer = Assert.Single(network.Peers);
        Assert.Equal("remote", peer.Request.RemoteUsernameFragment);
        Assert.Equal("candidate:1 1 udp 2122260223 192.0.2.1 50000 typ host", Assert.Single(peer.Request.RemoteCandidates));
        Assert.False(peer.Request.IsDtlsClient);
        Assert.Contains("a=ice-ufrag:remote", peer.Request.RemoteDescription, StringComparison.Ordinal);
        Assert.Equal(["open chat json 1 False", "open side  42 True", "text: text", "binary: 1,2,3", "text: side message", "closed chat"], peer.Log);
    }

    [Fact]
    public async Task PeerConnection_RemotePeerClosesTheConnection()
    {
        var network = new RecordingNetwork { CloseOnOpen = true };
        var title = await RunWithRemotePeer(network, """
            const log = [];
            const pc = new RTCPeerConnection();
            const channel = pc.createDataChannel('chat');
            channel.onopen = () => log.push('open');
            channel.onclosing = () => log.push('closing');
            channel.onclose = () => { log.push('close ' + pc.sctp.state + ' ' + pc.sctp.transport.state); document.title = log.join(', '); };
            """);

        Assert.Equal("open, closing, close closed closed", title);
        Assert.True(Assert.Single(network.Peers).IsClosed);
    }

    [Fact]
    public async Task PeerConnection_PageClosesTheRemoteConnection()
    {
        var network = new RecordingNetwork();
        var title = await RunWithRemotePeer(network, """
            const pc = new RTCPeerConnection();
            const channel = pc.createDataChannel('chat');
            channel.onopen = () => { pc.close(); document.title = pc.connectionState; };
            """);

        Assert.Equal("closed", title);
        var peer = Assert.Single(network.Peers);
        Assert.True(peer.IsClosed);
        Assert.Equal(["open chat  1 False", "closed chat", "connection closed"], peer.Log);
    }

    [Theory]
    [InlineData("navigation")]
    [InlineData("frame")]
    [InlineData("dispose")]
    public async Task PeerConnection_TheEndOfTheDocumentClosesTheRemoteConnection(string end)
    {
        // The second connection waits for its peer
        var pending = new TaskCompletionSource<RtcRemotePeer?>();
        var pendingToken = CancellationToken.None;
        RecordingPeer? pendingPeer = null;
        RecordingPeer? connectedPeer = null;
        var network = new DelegateNetwork((request, cancellationToken) =>
        {
            var peer = new RecordingPeer(request, closeOnOpen: false);
            if (connectedPeer is null)
            {
                connectedPeer = peer;
                return Task.FromResult<RtcRemotePeer?>(peer);
            }

            pendingPeer = peer;
            pendingToken = cancellationToken;
            return pending.Task;
        });
        var context = _contexts.Create(new BrowsingContextOptions
        {
            ScriptEngine = _engine,
            UnhandledScriptError = (_, error) => _errors.Add(error),
            DocumentLoader = new SignalingServer(),
            WebRtc = new WebRtcOptions { Provider = network },
        });
        await context.NavigateAsync("https://example.com/", _ => """
            <iframe></iframe>
            <script>
            const target = frames[0];
            async function connect() {
              const pc = new target.RTCPeerConnection();
              pc.createDataChannel('chat');
              await pc.setLocalDescription();
              const answer = await fetch('/signal?offer=' + encodeURIComponent(pc.localDescription.sdp));
              await pc.setRemoteDescription({ type: 'answer', sdp: await answer.text() });
              return pc;
            }
            connect().then(pc => pc.onconnectionstatechange = () => { if (pc.connectionState === 'connected') connect(); });
            </script>
            """);
        await _contexts.EventLoop.RunUntilIdleAsync();
        Assert.Empty(_errors.Select(error => error.Message));
        Assert.NotNull(connectedPeer);
        Assert.NotNull(pendingPeer);
        Assert.Equal(["open chat  1 False"], connectedPeer.Log);
        Assert.False(pendingToken.IsCancellationRequested);

        switch (end)
        {
            case "navigation":
                await context.NavigateAsync("https://example.com/other", _ => "");
                break;

            case "frame":
                context.Document.QuerySelector("iframe")!.Remove();
                break;

            default:
                context.Dispose();
                break;
        }

        Assert.Equal(["open chat  1 False", "closed chat", "connection closed"], connectedPeer.Log);
        Assert.True(pendingToken.IsCancellationRequested);
        Assert.Empty(pendingPeer.Log);

        // The peer that the provider returns anyway is told that the connection is closed
        pending.SetResult(pendingPeer);
        Assert.Equal(["connection closed"], pendingPeer.Log);
        Assert.True(pendingPeer.IsClosed);
    }

    private sealed class DelegateNetwork(Func<RtcConnectionRequest, CancellationToken, Task<RtcRemotePeer?>> connect) : RtcNetworkProvider
    {
        public override Task<RtcRemotePeer?> ConnectAsync(RtcConnectionRequest request, CancellationToken cancellationToken) => connect(request, cancellationToken);
    }

    [Theory]
    [InlineData("pc1.close()")]
    [InlineData("pc2.sctp.transport.iceTransport.onstatechange = () => { if (pc2.sctp.transport.iceTransport.state === 'checking') pc1.close(); }")]
    [InlineData("pc2.sctp.transport.onstatechange = () => { if (pc2.sctp.transport.state === 'connecting') pc1.close(); }")]
    [InlineData("pc1.oniceconnectionstatechange = () => { if (pc1.iceConnectionState === 'checking') pc1.close(); }")]
    public void PeerConnection_ClosedWhileTheOtherOneConnects_ClosesTheOtherOne(string close)
    {
        // The checks and the handshake of the second connection are in progress when the first one closes
        var result = Run(ConnectScript + $$"""
            const log = [];
            const pc1 = new RTCPeerConnection();
            const pc2 = new RTCPeerConnection();
            pc1.createDataChannel('');
            connect(pc1, pc2).then(async () => {
              const transport = pc2.sctp.transport;
              transport.addEventListener('statechange', () => log.push(transport.state));
              {{close}};
              await new Promise(resolve => setTimeout(resolve, 500));
              document.title = [log.at(-1), log.filter(state => state === 'closed').length, log.includes('connected'), transport.state].join();
              if (pc2.iceConnectionState === 'checking' || pc2.connectionState === 'connecting') document.title += ',' + pc2.iceConnectionState + ',' + pc2.connectionState;
            });

            // The candidates of a closed connection are refused
            pc1.onicecandidate = e => pc2.addIceCandidate(e.candidate).catch(() => {});
            pc2.onicecandidate = e => pc1.addIceCandidate(e.candidate).catch(() => {});
            """, new FakeTimeProvider());

        Assert.Equal("closed,1,false,closed", result);
    }

    [Fact]
    public void PeerConnection_TheEndOfTheDocumentClosesTheOtherConnection()
    {
        var context = _contexts.Create(new BrowsingContextOptions
        {
            ScriptEngine = _engine,
            UnhandledScriptError = (_, error) => _errors.Add(error),
        });
        var document = context.Navigate("https://example.com/", _ => "<iframe></iframe><script>" + ConnectScript + """
            const log = [];
            const pc1 = new frames[0].RTCPeerConnection();
            const pc2 = new RTCPeerConnection();
            pc1.createDataChannel('');
            pc2.ondatachannel = e => {
              e.channel.onclose = () => { log.push('channel closed ' + pc2.sctp.transport.state); document.title = log.join(); };
              log.push(pc2.connectionState);
              document.querySelector('iframe').remove();
              log.push(pc1.connectionState);
            };
            connect(pc1, pc2).catch(() => {});
            </script>
            """);
        _contexts.EventLoop.RunUntilIdle();

        Assert.Empty(_errors.Select(error => error.Message));
        Assert.Equal("connected,closed,channel closed closed", document.Title);
    }

    [Fact]
    public void PeerConnection_AnOpenConnectionDoesNotKeepItsPage()
    {
        const int Count = 10;
        var references = new List<WeakReference>();
        for (var i = 0; i < Count; i++)
        {
            references.Add(CreatePage());
        }

        for (var i = 0; i < 5; i++)
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
        }

        // The last page can still be referenced by the stack or by a static field
        Assert.True(references.Count(reference => reference.IsAlive) <= 1);

        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        static WeakReference CreatePage()
        {
            using var context = new BrowsingContext(new BrowsingContextOptions());
            var document = context.Navigate("https://example.com/", _ => "");
            var connection = CreateConnection(document);
            connection.CreateDataChannel("");
            var operation = connection.SetLocalDescription();
            context.EventLoop.RunUntilIdle();
            Assert.Equal(TaskStatus.RanToCompletion, operation.Status);
            Assert.Equal(RtcIceGatheringState.Complete, connection.IceGatheringState);
            return new WeakReference(document);
        }
    }

    [Fact]
    public async Task PeerConnection_RemotePeerFailsToConnect()
    {
        var network = new RecordingNetwork { Fail = true };
        var title = await RunWithRemotePeer(network, """
            const log = [];
            const pc = new RTCPeerConnection();
            pc.createDataChannel('chat');
            pc.oniceconnectionstatechange = () => log.push(pc.iceConnectionState);
            pc.onconnectionstatechange = () => { log.push(pc.connectionState); if (pc.connectionState === 'failed') document.title = log.join(', '); };
            """);

        Assert.Equal("checking, connecting, failed, failed", title);
    }

    [Fact]
    public async Task PeerConnection_RemotePeerSendsMedia()
    {
        var network = new RecordingNetwork();
        var title = await RunWithRemotePeer(network, """
            const log = [];
            const pc = new RTCPeerConnection();
            pc.addTransceiver('video', { direction: 'recvonly' });
            pc.createDataChannel('chat');
            pc.ontrack = e => {
              const track = e.track;
              log.push('track ' + track.kind + ' ' + track.muted);
              track.onunmute = async () => {
                const bitmap = await new ImageCapture(track).grabFrame();
                log.push('unmute ' + bitmap.width + 'x' + bitmap.height);
                document.title = log.join(', ');
              };
            };
            """, peer => peer.SetMediaSource("0", new SolidColorVideo()));

        Assert.Equal("track video true, unmute 4x2", title);
    }

    [Fact]
    public void RequestVideoFrameCallback_HasTheTimesOfTheReceivedFrames()
    {
        var clock = new FakeTimeProvider();
        var context = _contexts.Create(new BrowsingContextOptions
        {
            ScriptEngine = _engine,
            MediaBackend = new HostDeviceApisTests.NoMediaBackend(),
            TimeProvider = clock,
            UnhandledScriptError = (_, error) => _errors.Add(error),
        });
        var document = context.Navigate("https://example.com/", _ => """
            <script>
            (async () => {
              const play = (track, callback) => {
                const video = document.createElement('video');
                video.srcObject = new MediaStream([track]);
                video.requestVideoFrameCallback((now, metadata) => callback(now, metadata, video));
                video.play();
              };

              const generator = new VideoTrackGenerator();
              const pc1 = new RTCPeerConnection();
              const pc2 = new RTCPeerConnection();
              pc1.onicecandidate = e => e.candidate && pc2.addIceCandidate(e.candidate);
              pc2.onicecandidate = e => e.candidate && pc1.addIceCandidate(e.candidate);
              pc1.addTrack(generator.track);
              pc2.ontrack = e => play(e.track, (now, received, video) => {
                const source = e.receiver.getSynchronizationSources()[0];
                const first = received.rtpTimestamp;
                const results = [received.receiveTime === now, 'captureTime' in received, first <= source.rtpTimestamp];
                video.requestVideoFrameCallback((later, next) => {
                  results.push(Math.abs((next.rtpTimestamp - first) - (later - now) * 90) <= 1);
                  play(generator.track, (now, local) => {
                    document.title = [...results, 'receiveTime' in local, 'rtpTimestamp' in local].join();
                    generator.track.stop();
                  });
                });
              });
              await pc1.setLocalDescription();
              await pc2.setRemoteDescription(pc1.localDescription);
              await pc2.setLocalDescription();
              await pc1.setRemoteDescription(pc2.localDescription);
              generator.writable.getWriter().write(new VideoFrame(new OffscreenCanvas(8, 6), { timestamp: 0 }));
            })();
            </script>
            """);

        for (var i = 0; i < 100 && document.Title.Length == 0; i++)
        {
            clock.Advance(TimeSpan.FromMilliseconds(10));
            _contexts.EventLoop.RunUntilIdle();
        }

        Assert.Empty(_errors.Select(error => error.Message));
        Assert.Equal("true,false,true,true,false,false", document.Title);
    }

    [Fact]
    public async Task PeerConnection_RemotePeerWithoutProviderStaysChecking()
    {
        var title = await RunWithRemotePeer(network: null, """
            const pc = new RTCPeerConnection();
            pc.createDataChannel('chat');
            pc.onsignalingstatechange = () => pc.signalingState === 'stable' && setTimeout(() => document.title = pc.iceConnectionState + ' ' + pc.connectionState);
            """);

        Assert.Equal("new new", title);
    }

    /// <summary>
    /// Runs a script that creates a connection named <c>pc</c>, then negotiates it with a peer outside of the process (the
    /// answer of <see cref="SignalingServer"/>), and returns the title of the document.
    /// </summary>
    private async Task<string> RunWithRemotePeer(RecordingNetwork? network, string script, Action<RecordingPeer>? onConnected = null)
    {
        if (network is not null)
        {
            network.OnConnected = onConnected;
        }

        var context = _contexts.Create(new BrowsingContextOptions
        {
            ScriptEngine = _engine,
            UnhandledScriptError = (_, error) => _errors.Add(error),
            DocumentLoader = new SignalingServer(),
            WebRtc = network is null ? null : new WebRtcOptions { Provider = network },
        });

        await context.NavigateAsync("https://example.com/", _ => "<script>" + script + """

            (async () => {
              await pc.setLocalDescription();
              const answer = await fetch('/signal?offer=' + encodeURIComponent(pc.localDescription.sdp));
              await pc.setRemoteDescription({ type: 'answer', sdp: await answer.text() });
            })();
            </script>
            """);
        await _contexts.EventLoop.RunUntilIdleAsync();
        Assert.Empty(_errors.Select(error => error.Message));
        return context.Document.Title;
    }

    private sealed class RecordingNetwork : RtcNetworkProvider
    {
        public List<RecordingPeer> Peers { get; } = [];

        public bool CloseOnOpen { get; init; }

        public bool Fail { get; init; }

        public Action<RecordingPeer>? OnConnected { get; set; }

        public override Task<RtcRemotePeer?> ConnectAsync(RtcConnectionRequest request, CancellationToken cancellationToken)
        {
            if (Fail)
                return Task.FromResult<RtcRemotePeer?>(null);

            var peer = new RecordingPeer(request, CloseOnOpen);
            Peers.Add(peer);
            OnConnected?.Invoke(peer);
            return Task.FromResult<RtcRemotePeer?>(peer);
        }
    }

    private sealed class RecordingPeer(RtcConnectionRequest request, bool closeOnOpen) : RtcRemotePeer
    {
        public RtcConnectionRequest Request { get; } = request;

        public List<string> Log { get; } = [];

        protected override void OnDataChannelOpened(RtcRemoteDataChannel channel)
        {
            Log.Add($"open {channel.Label} {channel.Protocol} {channel.Id} {channel.Negotiated}");
            if (closeOnOpen)
            {
                Close();
            }
            else if (channel.Label == "chat" && channel.Protocol == "json")
            {
                OpenDataChannel("host")?.Close();
            }
        }

        protected override void OnMessageReceived(RtcRemoteDataChannel channel, ReadOnlyMemory<byte> data, bool isText)
        {
            Log.Add(isText ? "text: " + System.Text.Encoding.UTF8.GetString(data.Span) : "binary: " + string.Join(',', data.ToArray()));
        }

        protected override void OnDataChannelClosed(RtcRemoteDataChannel channel) => Log.Add("closed " + channel.Label);

        protected override void OnClosed() => Log.Add("connection closed");
    }

    private sealed class SolidColorVideo : RtcRemoteMediaSource
    {
        public override MediaVideoFrame? GetVideoFrame(TimeSpan timestamp)
        {
            var pixels = new byte[4 * 2 * 4];
            for (var i = 0; i < pixels.Length; i += 4)
            {
                pixels[i] = 255;
                pixels[i + 3] = 255;
            }

            return new MediaVideoFrame(4, 2, pixels);
        }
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

        Assert.Equal("negotiationneeded, audio offered, pc1 have-local-offer, mid 0, track audio 1 0, recvonly, pc1 stable, current sendonly, InvalidStateError, OperationError sdp-syntax-error 1, pc1 have-local-offer, pc1 stable, transceivers 0 0", result);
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

    private const string ConnectScript = """
        async function connect(pc1, pc2) {
          pc1.onicecandidate = e => pc2.addIceCandidate(e.candidate);
          pc2.onicecandidate = e => pc1.addIceCandidate(e.candidate);
          await pc1.setLocalDescription();
          await pc2.setRemoteDescription(pc1.localDescription);
          await pc2.setLocalDescription();
          await pc1.setRemoteDescription(pc2.localDescription);
        }
        """;

    /// <summary>Reads what a track gives to its consumers: the peak of its audio (<c>peak</c>) and the first pixel of its video (<c>pixel</c>).</summary>
    private const string ReadTrackScript = """
        const audioContext = new AudioContext();
        async function peak(track) {
          const analyser = audioContext.createAnalyser();
          audioContext.createMediaStreamSource(new MediaStream([track])).connect(analyser);
          analyser.connect(audioContext.destination);
          await new Promise(resolve => setTimeout(resolve, 100));
          const samples = new Float32Array(analyser.fftSize);
          analyser.getFloatTimeDomainData(samples);
          return Math.max(...samples);
        }
        async function pixel(track) {
          const reader = new MediaStreamTrackProcessor({ track }).readable.getReader();
          const { value } = await reader.read();
          const data = new Uint8Array(value.allocationSize({ format: 'RGBA' }));
          await value.copyTo(data, { format: 'RGBA' });
          const result = [value.displayWidth, value.displayHeight, ...data.subarray(0, 4)].join(' ');
          value.close();
          reader.cancel();
          return result;
        }
        """;

    [Fact]
    public void PeerConnection_TheRemoteTracksFollowTheStateOfTheSentTracks()
    {
        var result = Run(ConnectScript + ReadTrackScript + """
            (async () => {
              const generator = new VideoTrackGenerator();
              const video = generator.track;
              const pixels = new Uint8Array(4 * 2 * 4);
              for (let i = 0; i < pixels.length; i++) pixels[i] = i % 4 === 0 || i % 4 === 3 ? 255 : 0;
              await generator.writable.getWriter().write(new VideoFrame(pixels, { format: 'RGBA', codedWidth: 4, codedHeight: 2, timestamp: 0 }));
              const destination = audioContext.createMediaStreamDestination();
              const source = new ConstantSourceNode(audioContext, { offset: 0.5 });
              source.connect(destination);
              source.start();
              const audio = destination.stream.getAudioTracks()[0];

              const pc1 = new RTCPeerConnection();
              const pc2 = new RTCPeerConnection();
              pc1.addTrack(video);
              pc1.addTrack(audio);
              await connect(pc1, pc2);
              const [remoteVideo, remoteAudio] = pc2.getReceivers().map(receiver => receiver.track);
              await new Promise(resolve => setTimeout(resolve, 0));
              await new Promise(resolve => remoteVideo.muted ? remoteVideo.onunmute = resolve : resolve());
              const log = [];
              const read = async () => log.push(await peak(remoteAudio) + ' ' + await pixel(remoteVideo));
              await read();
              video.enabled = audio.enabled = false;
              await read();
              video.enabled = audio.enabled = true;
              await read();
              document.title = log.join(', ');
            })().catch(e => document.title = e.stack);
            """, new FakeTimeProvider(), step: TimeSpan.FromMilliseconds(20));

        Assert.Equal("0.5 4 2 255 0 0 255, 0 4 2 0 0 0 255, 0.5 4 2 255 0 0 255", result);
    }

    /// <summary>Two pages in two browsing contexts, each one with its script engine and its event loop. They exchange the messages of <c>send()</c> through the host.</summary>
    private sealed class PagePair : IDisposable
    {
        private const string SignalingScript = """
            const send = message => console.log(JSON.stringify(message));
            const receive = handler => addEventListener('signal', e => handler(JSON.parse(e.detail)));
            function signal(pc, round) {
              pc.onicecandidate = e => send({ round, candidate: e.candidate });
              return async message => {
                if (message.round !== round) return;
                if (message.description) {
                  await pc.setRemoteDescription(message.description);
                  if (message.description.type !== 'offer') return;
                  await pc.setLocalDescription();
                  send({ round, description: pc.localDescription });
                } else if (message.candidate !== undefined) {
                  await pc.addIceCandidate(message.candidate);
                }
              };
            }
            async function call(pc, round) {
              await pc.setLocalDescription();
              send({ round, description: pc.localDescription });
            }
            const reportErrors = promise => promise.catch(e => document.title = 'error: ' + e.stack);
            """;

        private readonly ScriptEngine[] _engines = [TestScriptEngines.Create(), TestScriptEngines.Create()];
        private readonly BrowsingContext[] _contexts = new BrowsingContext[2];
        private readonly ConcurrentQueue<string> _errors = new();

        public PagePair(TimeProvider timeProvider, string callerScript, string calleeScript)
        {
            for (var i = 0; i < 2; i++)
            {
                var other = 1 - i;
                _contexts[i] = new BrowsingContext(new BrowsingContextOptions
                {
                    ScriptEngine = _engines[i],
                    TimeProvider = timeProvider,
                    MediaCodecs = new TestMediaCodecBackend(),
                    UnhandledScriptError = (_, error) => _errors.Enqueue(error.Message),
                    ConsoleMessage = (_, message) => _contexts[other].EventLoop.QueueTask(() => _contexts[other].Document!.DefaultView!.DispatchEvent(new CustomEvent("signal", new CustomEventInit { Detail = message.Text }))),
                });
            }

            Callee = _contexts[1].Navigate("https://callee.test/", _ => "<script>" + SignalingScript + calleeScript + "</script>");
            Caller = _contexts[0].Navigate("https://caller.test/", _ => "<script>" + SignalingScript + callerScript + "</script>");
        }

        public Document Caller { get; }

        public Document Callee { get; }

        public IEnumerable<string> Errors => _errors;

        /// <summary>Gives a message to the script of a page, on the current thread.</summary>
        public static void Signal(Document page, string message) => page.DefaultView!.DispatchEvent(new CustomEvent("signal", new CustomEventInit { Detail = message }));

        /// <summary>Runs the event loop of a page, on the current thread, without running the one of the other page.</summary>
        public void Run(Document page) => _contexts[page == Caller ? 0 : 1].EventLoop.RunUntilIdle();

        /// <summary>Runs the two event loops in turn, on the current thread, until the caller sets its title.</summary>
        /// <param name="clock">The clock of the pages.</param>
        /// <param name="useWorkers">Whether the pages wait for workers, which have their own threads.</param>
        public void RunInTurn(FakeTimeProvider clock, bool useWorkers)
        {
            var stopwatch = System.Diagnostics.Stopwatch.StartNew();
            for (var i = 0; (useWorkers ? stopwatch.Elapsed < TimeSpan.FromSeconds(60) : i < 200) && Caller.Title.Length == 0; i++)
            {
                if (useWorkers)
                {
                    Thread.Sleep(1);
                }

                for (var j = 0; j < 5; j++)
                {
                    _contexts[0].EventLoop.RunUntilIdle();
                    _contexts[1].EventLoop.RunUntilIdle();
                }

                clock.Advance(TimeSpan.FromMilliseconds(20));
            }
        }

        /// <summary>Runs each event loop on its own thread until the caller sets its title.</summary>
        public void RunOnTwoThreads(TimeSpan timeout)
        {
            using var stop = new CancellationTokenSource(timeout);
            var threads = Array.ConvertAll(_contexts, context => new Thread(() =>
            {
                try
                {
                    using var work = new SemaphoreSlim(0);
                    context.EventLoop.WorkSignal = () => work.Release();
                    while (!stop.IsCancellationRequested)
                    {
                        context.EventLoop.RunUntilIdle();
                        if (context == _contexts[0] && Caller.Title.Length > 0)
                        {
                            stop.Cancel();
                        }

                        work.Wait(TimeSpan.FromMilliseconds(20));
                    }

                    context.EventLoop.WorkSignal = null;
                }
                catch (Exception ex)
                {
                    _errors.Enqueue(ex.ToString());
                    stop.Cancel();
                }
            }, maxStackSize: 16 * 1024 * 1024));

            foreach (var thread in threads)
            {
                thread.Start();
            }

            foreach (var thread in threads)
            {
                thread.Join();
            }
        }

        public void Dispose()
        {
            for (var i = 0; i < 2; i++)
            {
                _contexts[i].Dispose();
                TestScriptEngines.Dispose(_engines[i]);
            }
        }
    }

    private const string CreateVideoTrackScript = """
        async function createVideoTrack() {
          const generator = new VideoTrackGenerator();
          const pixels = new Uint8Array(4 * 2 * 4);
          for (let i = 0; i < pixels.length; i++) pixels[i] = i % 4 === 0 || i % 4 === 3 ? 255 : 0;
          const writer = generator.writable.getWriter();
          const writeFrame = timestamp => writer.write(new VideoFrame(pixels, { format: 'RGBA', codedWidth: 4, codedHeight: 2, timestamp }));
          await writeFrame(0);
          return { track: generator.track, writeFrame };
        }
        """;

    [Fact]
    public void PeerConnection_TwoContextsOnTwoThreads()
    {
        const int Rounds = 200;
        using var pages = new PagePair(TimeProvider.System, CreateVideoTrackScript + $$"""
            let handler;
            receive(message => reportErrors(handler(message)));
            async function run() {
              const tracks = [];
              for (let i = 0; i < 8; i++) tracks.push((await createVideoTrack()).track);
              for (let round = 1; round <= {{Rounds}}; round++) {
                window.round = round;
                const pc = new RTCPeerConnection();
                handler = signal(pc, round);
                for (const track of tracks) pc.addTrack(track);
                const channel = pc.createDataChannel('');
                const done = new Promise(resolve => {
                  const answers = [];
                  channel.onmessage = e => {
                    answers.push(e.data);
                    if (answers.length === 21) resolve(answers.join());
                  };
                });
                channel.onopen = () => { for (let i = 0; i < 20; i++) channel.send(i); };
                await call(pc, round);
                const answers = await done;
                const expected = [...Array(20).keys()].map(String);
                if (answers.replace(/,?video,?/, m => m === ',video,' ? ',' : '') !== expected.join()) throw new Error('round ' + round + ': ' + answers);
                pc.close();
              }
              document.title = 'done';
            }
            setTimeout(() => reportErrors(run()), 0);
            """, """
            let pc, handler;
            receive(message => {
              if (message.description?.type === 'offer') {
                pc?.close();
                const connection = pc = new RTCPeerConnection();
                handler = signal(pc, message.round);
                const channel = new Promise(resolve => pc.ondatachannel = e => {
                  e.channel.onmessage = m => e.channel.send(m.data);
                  resolve(e.channel);
                });
                const unmuted = new Promise(resolve => {
                  let count = 0;
                  pc.ontrack = e => e.track.onunmute = () => { if (++count === 8) resolve(); };
                });
                Promise.all([channel, unmuted]).then(([channel]) => { if (connection === pc) channel.send('video'); });
              }
              reportErrors(handler(message));
            });
            """);
        pages.RunOnTwoThreads(TimeSpan.FromMinutes(2));

        Assert.Empty(pages.Errors);
        Assert.Equal("", pages.Callee.Title);
        Assert.Equal("done", pages.Caller.Title);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public void PeerConnection_SendsTheMediaToAContextWithAnotherEventLoop(bool senderTransform, bool receiverTransform)
    {
        const string TransformScript = """
            const transform = () => new RTCRtpScriptTransform(new Worker(URL.createObjectURL(new Blob(['onrtctransform = e => e.transformer.readable.pipeTo(e.transformer.writable)']))));
            """;
        var isEncoded = senderTransform || receiverTransform;
        var clock = new FakeTimeProvider();
        using var pages = new PagePair(clock, CreateVideoTrackScript + TransformScript + $$"""
            async function run() {
              const audioContext = new AudioContext();
              const destination = audioContext.createMediaStreamDestination();
              const source = new ConstantSourceNode(audioContext, { offset: 0.5 });
              source.connect(destination);
              source.start();
              const { track: video, writeFrame } = await createVideoTrack();
              const audio = destination.stream.getAudioTracks()[0];
              const pc = new RTCPeerConnection();
              const handler = signal(pc, 1);
              const videoSender = pc.addTrack(video);
              if (!{{(isEncoded ? "true" : "false")}}) pc.addTrack(audio);
              if ({{(senderTransform ? "true" : "false")}}) videoSender.transform = transform();

              // The encoders only get the next frames
              if ({{(isEncoded ? "true" : "false")}}) setInterval(() => writeFrame(performance.now() * 1000), 100);
              const log = [];
              receive(message => {
                if (!message.read) return reportErrors(handler(message));
                log.push(message.read);
                if (log.length === 3) return document.title = log.join(', ');
                video.enabled = audio.enabled = log.length === 2;
                send({ read: true });
              });
              await call(pc, 1);
            }
            setTimeout(() => reportErrors(run()), 0);
            """, ReadTrackScript + TransformScript + $$"""
            const pc = new RTCPeerConnection();
            const handler = signal(pc, 1);
            const isEncoded = {{(isEncoded ? "true" : "false")}};
            if ({{(receiverTransform ? "true" : "false")}}) pc.ontrack = e => e.receiver.transform = transform();
            const delay = () => new Promise(resolve => setTimeout(resolve, 100));
            async function read() {
              await delay();
              const [video, audio] = pc.getReceivers().map(receiver => receiver.track);
              if (video.muted) await new Promise(resolve => video.onunmute = resolve);
              if (isEncoded) return send({ read: String(await pixel(video)).split(' ').slice(0, 2).join(' ') });
              const source = pc.getReceivers()[1].getSynchronizationSources().length;
              const inbound = [...(await pc.getStats()).values()].filter(stats => stats.type === 'inbound-rtp').length;
              send({ read: [await peak(audio), await pixel(video), source, inbound].join(' ') });
            }
            let started = false;
            receive(message => {
              if (message.read) return reportErrors(read());
              reportErrors(handler(message).then(() => {
                if (message.description && !started) { started = true; return read(); }
              }));
            });
            """);
        pages.RunInTurn(clock, useWorkers: isEncoded);

        Assert.Empty(pages.Errors);
        Assert.Equal("", pages.Callee.Title);
        Assert.Equal(isEncoded ? "4 2, 4 2, 4 2" : "0.5 4 2 255 0 0 255 1 2, 0 4 2 0 0 0 255 1 2, 0.5 4 2 255 0 0 255 1 2", pages.Caller.Title);
    }

    [Fact]
    public void PeerConnection_AnotherEventLoop_StartsAgainTheTrackReplacedBeforeItsFeedStarted()
    {
        var clock = new FakeTimeProvider();
        using var pages = new PagePair(clock, CreateVideoTrackScript + """
            async function run() {
              const tracks = [(await createVideoTrack()).track, (await createVideoTrack()).track];
              const pc = new RTCPeerConnection();
              const handler = signal(pc, 1);
              const sender = pc.addTrack(tracks[1]);
              receive(message => reportErrors(message.track !== undefined ? sender.replaceTrack(tracks[message.track]) : handler(message)));
              await call(pc, 1);
              document.title = 'called';
            }
            setTimeout(() => reportErrors(run()), 0);
            """, ReadTrackScript + """
            const pc = new RTCPeerConnection();
            const handler = signal(pc, 1);
            receive(message => {
              if (message.read) return reportErrors(pixel(pc.getReceivers()[0].track).then(value => document.title = value));
              reportErrors(handler(message));
            });
            """);
        pages.RunInTurn(clock, useWorkers: false);
        for (var i = 0; i < 20; i++)
        {
            pages.Run(pages.Caller);
            pages.Run(pages.Callee);
            clock.Advance(TimeSpan.FromMilliseconds(20));
        }

        Assert.Equal("called", pages.Caller.Title);

        // The callee creates the feed of the first track while the caller already replaces it
        PagePair.Signal(pages.Caller, """{ "track": 0 }""");
        pages.Run(pages.Caller);
        PagePair.Signal(pages.Caller, """{ "track": 1 }""");
        pages.Run(pages.Callee);
        pages.Run(pages.Caller);

        // The caller sends the first track again before the callee knows that it was replaced
        PagePair.Signal(pages.Caller, """{ "track": 0 }""");
        pages.Run(pages.Caller);
        PagePair.Signal(pages.Callee, """{ "read": true }""");
        for (var i = 0; i < 50 && pages.Callee.Title.Length == 0; i++)
        {
            pages.Run(pages.Callee);
            pages.Run(pages.Caller);
            clock.Advance(TimeSpan.FromMilliseconds(20));
        }

        Assert.Empty(pages.Errors);
        Assert.Equal("4 2 255 0 0 255", pages.Callee.Title);
    }

    [Theory]
    [InlineData(false, "true 0 0 0")]
    [InlineData(true, "false 0.5 0.5 0.5")]
    public void PeerConnection_DoesNotSendTheAudioOfACrossOriginMediaElement(bool cors, string expected)
    {
        var clock = new FakeTimeProvider();
        var context = _contexts.Create(new BrowsingContextOptions
        {
            ScriptEngine = _engine,
            UnhandledScriptError = (_, error) => _errors.Add(error),
            TimeProvider = clock,
            MediaBackend = new ConstantAudioBackend(),
            DocumentLoader = new CrossOriginAudioLoader(cors),
        });
        var document = context.Navigate("https://example.com/", _ => "<audio " + (cors ? "crossorigin" : "") + "></audio><script>" + ConnectScript + ReadTrackScript + """
            (async () => {
              const element = document.querySelector('audio');
              const stream = element.captureStream();
              element.src = 'https://other-origin.test/secret';
              await new Promise(resolve => element.oncanplaythrough = resolve);
              await element.play();
              const track = stream.getAudioTracks()[0];
              const pc1 = new RTCPeerConnection();
              const pc2 = new RTCPeerConnection();
              pc1.addTrack(track);
              await connect(pc1, pc2);
              const remote = pc2.getReceivers()[0].track;
              await new Promise(resolve => remote.muted ? remote.onunmute = resolve : resolve());
              document.title = [track.muted, await peak(track), await peak(remote), await peak(track.clone())].join(' ');
            })().catch(e => document.title = e.stack);
            </script>
            """);
        for (var i = 0; i < 100 && document.Title.Length == 0; i++)
        {
            _contexts.EventLoop.RunUntilIdle();
            clock.Advance(TimeSpan.FromMilliseconds(20));
        }

        Assert.Empty(_errors.Select(error => error.Message));
        Assert.Equal(expected, document.Title);

        // The source of the captured track has no sample either
        var element = (HtmlMediaElement)document.QuerySelector("audio")!;
        var samples = new float[8];
        var source = new MediaElementCaptureTrackSource(element, MediaTrackKinds.Audio, muted: false);
        source.ReadAudio(source.AudioPosition - samples.Length, samples);
        Assert.Equal(cors ? 0.5f : 0f, samples.Max());
    }

    /// <summary>A backend that plays 100 seconds of a constant sound for any resource.</summary>
    private sealed class ConstantAudioBackend : MediaBackend
    {
        public override MediaTypeSupport CanPlayType(string mimeType, IReadOnlyList<string> codecs) => MediaTypeSupport.Probably;

        public override MediaResourceMatch Match(MediaResource resource) => MediaResourceMatch.Supported;

        public override MediaPlayer CreatePlayer(MediaResource resource) => new Player(resource.TimeProvider);

        private sealed class Player(TimeProvider timeProvider) : MediaPlayer(timeProvider)
        {
            public override double Duration => 100;

            public override IReadOnlyList<MediaTrackInfo> AudioTracks { get; } = [new MediaTrackInfo("1")];

            public override int AudioChannelCount => 1;

            public override int AudioSampleRate => 48000;

            public override void ReadAudio(long position, Span<float> destination) => destination.Fill(0.5f);
        }
    }

    private sealed class CrossOriginAudioLoader(bool cors) : DocumentLoader
    {
        public override ValueTask<DocumentResource?> LoadAsync(DocumentRequest request, CancellationToken cancellationToken)
            => ValueTask.FromResult<DocumentResource?>(new DocumentResource(new byte[] { 1, 2, 3 })
            {
                Headers = [new("Content-Type", "audio/x-constant"), .. cors ? [new KeyValuePair<string, string>("Access-Control-Allow-Origin", "*")] : Array.Empty<KeyValuePair<string, string>>()],
            });
    }

    /// <summary>Creates a connection of the window of a document, as a script of the document does.</summary>
    private static RtcPeerConnection CreateConnection(Document document)
    {
        var previous = Document.CurrentGlobalDocumentOrNull;
        Document.CurrentGlobalDocumentOrNull = document;
        try
        {
            return new RtcPeerConnection();
        }
        finally
        {
            Document.CurrentGlobalDocumentOrNull = previous;
        }
    }

    [Fact]
    public void PeerConnection_ManyQueuedOperationsRunOnTheEventLoop()
    {
        var thread = Environment.CurrentManagedThreadId;
        var otherThreads = 0;
        var context = _contexts.Create(new BrowsingContextOptions { ScriptEngine = _engine, UnhandledScriptError = (_, error) => _errors.Add(error) });
        var document = context.Navigate("https://example.com/", _ => "");
        var connection = CreateConnection(document);
        connection.CreateDataChannel("");
        var tasks = new List<Task> { connection.CreateOffer() };
        for (var i = 0; i < 100_000; i++)
        {
            tasks.Add(connection.AddIceCandidate(new RtcIceCandidateInit { Candidate = "candidate:1 1 udp 1 10.0.0.1 5000 typ host", SdpMid = "0" }));
            _ = tasks[^1].ContinueWith(_ =>
            {
                if (Environment.CurrentManagedThreadId != thread)
                {
                    Interlocked.Increment(ref otherThreads);
                }
            }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        }

        _contexts.EventLoop.RunUntilIdle();
        Assert.Equal(TaskStatus.RanToCompletion, tasks[0].Status);
        Assert.Equal(100_000, tasks.Count(task => task.Exception?.InnerException is DomException { Name: "InvalidStateError" }));
        Assert.Equal(0, otherThreads);
    }

    [Fact]
    public void PeerConnection_ManyQueuedOperationsOfAScriptSettle()
    {
        var result = Run("""
            const pc = new RTCPeerConnection();
            pc.createDataChannel('');
            const promises = [pc.createOffer().then(() => 'offer')];
            for (let i = 0; i < 20000; i++) promises.push(pc.addIceCandidate({ candidate: 'candidate:1 1 udp 1 10.0.0.1 5000 typ host', sdpMid: '0' }).catch(e => e.name));
            promises.push(pc.setLocalDescription().then(() => pc.signalingState));
            Promise.all(promises).then(results => document.title = results.length + ' ' + [...new Set(results)].join());
            """);

        Assert.Equal("20002 offer,InvalidStateError,have-local-offer", result);
    }

    [Fact]
    public void PeerConnection_ManyDataChannelsAndCandidates()
    {
        const int Count = 30_000;
        var context = _contexts.Create();
        var document = context.Navigate("https://example.com/", _ => "");
        var pc1 = CreateConnection(document);
        var pc2 = CreateConnection(document);
        var channels = Enumerable.Range(0, Count).Select(_ => pc1.CreateDataChannel("")).ToList();
        Complete(pc1.SetLocalDescription());
        Complete(pc2.SetRemoteDescription(new RtcSessionDescriptionInit { Type = RtcSdpType.Offer, Sdp = pc1.LocalDescription!.Sdp }));

        var allocated = GC.GetAllocatedBytesForCurrentThread();
        var candidates = Enumerable.Range(0, Count).Select(i => pc2.AddIceCandidate(new RtcIceCandidateInit { Candidate = $"candidate:{i + 10} 1 udp 1 10.0.0.1 5000 typ host", SdpMid = "0" })).ToList();
        Complete(candidates[^1]);
        Assert.True(candidates.TrueForAll(task => task.IsCompletedSuccessfully));
        Assert.InRange(GC.GetAllocatedBytesForCurrentThread() - allocated, 0, 10_000L * Count);
        Assert.Equal(Count, pc2.RemoteDescription!.Sdp.Split("\r\n").Count(line => line.StartsWith("a=candidate:", StringComparison.Ordinal) && line.Contains("10.0.0.1", StringComparison.Ordinal)));

        // The ids of the channels are the ones of the DTLS role: the answerer is the client
        Complete(pc2.SetLocalDescription());
        Complete(pc1.SetRemoteDescription(new RtcSessionDescriptionInit { Type = RtcSdpType.Answer, Sdp = pc2.LocalDescription!.Sdp }));
        Assert.Equal(Enumerable.Range(0, Count).Select(i => (ushort?)((2 * i) + 1)), channels.Select(channel => channel.Id));
        _contexts.EventLoop.RunUntilIdle();
        Assert.True(channels.TrueForAll(channel => channel.ReadyState == RtcDataChannelState.Open));
        Assert.Equal(Count, pc2.DataChannels.Count);

        // The first free id is used again
        foreach (var channel in channels.Take(Count - 1))
        {
            channel.Close();
        }

        _contexts.EventLoop.RunUntilIdle();
        Assert.Equal((ushort?)((2 * Count) - 1), Assert.Single(pc2.DataChannels).Id);
        Assert.Equal((ushort?)1, pc1.CreateDataChannel("").Id);
        Assert.Equal((ushort?)3, pc1.CreateDataChannel("").Id);
        Assert.Equal((ushort?)0, pc2.CreateDataChannel("").Id);

        void Complete(Task task)
        {
            _contexts.EventLoop.RunUntilIdle();
            Assert.Null(task.Exception);
            Assert.True(task.IsCompleted);
        }
    }

    [Fact]
    public void GetStats_ReportsTheConnectionAndTheDataChannels()
    {
        var result = Run(ConnectScript + """
            (async () => {
              const pc1 = new RTCPeerConnection();
              const pc2 = new RTCPeerConnection();
              const channel = pc1.createDataChannel('name', { priority: 'high' });
              const remote = new Promise(resolve => pc2.ondatachannel = e => resolve(e.channel));
              const opened = new Promise(resolve => channel.onopen = resolve);
              await connect(pc1, pc2);
              await opened;
              const other = await remote;
              const received = new Promise(resolve => other.onmessage = resolve);
              channel.send('hello');
              await received;
              const stats = [...(await pc1.getStats()).values()];
              const stat = stats.find(s => s.type === 'data-channel');
              document.title = [channel.priority, other.priority, stat.label, stat.state, stat.messagesSent, stat.bytesSent, stats.some(s => s.type === 'transport'), stats.filter(s => s.type === 'peer-connection').length].join();
            })().catch(e => document.title = e.stack);
            """);

        Assert.Equal("high,high,name,open,1,5,true,1", result);
    }

    [Fact]
    public void Dtmf_SendsTheTones()
    {
        var result = Run(ConnectScript + """
            (async () => {
              const log = [];
              const pc1 = new RTCPeerConnection();
              const pc2 = new RTCPeerConnection();
              const { sender } = pc1.addTransceiver(new AudioContext().createMediaStreamDestination().stream.getAudioTracks()[0]);
              log.push(sender.dtmf.canInsertDTMF);
              try { sender.dtmf.insertDTMF('1'); } catch (e) { log.push(e.name); }
              const connected = new Promise(resolve => pc1.onconnectionstatechange = () => pc1.connectionState === 'connected' && resolve());
              await connect(pc1, pc2);
              await connected;
              try { sender.dtmf.insertDTMF('x'); } catch (e) { log.push(e.name); }
              const done = new Promise(resolve => sender.dtmf.ontonechange = e => { log.push(e.tone + ':' + sender.dtmf.toneBuffer); if (e.tone === '') resolve(); });
              sender.dtmf.insertDTMF('1a', 40, 30);
              await done;
              document.title = log.join();
            })().catch(e => document.title = e.stack);
            """, new FakeTimeProvider());

        Assert.Equal("false,InvalidStateError,InvalidCharacterError,1:A,A:,:", result);
    }

    [Fact]
    public void SenderParameters_ContainThePriorities()
    {
        var result = Run("""
            const { sender } = new RTCPeerConnection().addTransceiver('video', { sendEncodings: [{ networkPriority: 'medium' }] });
            const [encoding] = sender.getParameters().encodings;
            document.title = encoding.priority + ',' + encoding.networkPriority;
            """);

        Assert.Equal("low,medium", result);
    }

    [Fact]
    public async Task ScriptTransform_TransformsTheEncodedFrames()
    {
        var codecs = new TestMediaCodecBackend();
        var context = _contexts.Create(new BrowsingContextOptions
        {
            ScriptEngine = _engine,
            UnhandledScriptError = (_, error) => _errors.Add(error),
            MediaCodecs = codecs,
        });
        var document = context.Navigate("https://example.com/", _ => "<canvas width=4 height=2></canvas><script>" + ConnectScript + """
            (async () => {
              const source = `onrtctransform = async e => {
                const { transformer } = e;
                const reader = transformer.readable.getReader();
                const writer = transformer.writable.getWriter();
                for (;;) {
                  const { value, done } = await reader.read();
                  if (done) return;
                  const metadata = value.getMetadata();
                  postMessage([transformer.options.name, value.constructor.name, value.type, value.data.byteLength > 0, metadata.width, metadata.height, metadata.mimeType].join());
                  writer.write(value);
                }
              };`;
              const worker = new Worker(URL.createObjectURL(new Blob([source], { type: 'text/javascript' })));
              const pc1 = new RTCPeerConnection();
              const pc2 = new RTCPeerConnection();
              const canvas = document.querySelector('canvas');
              const stream = canvas.captureStream();
              const sender = pc1.addTrack(stream.getVideoTracks()[0], stream);
              sender.transform = new RTCRtpScriptTransform(worker, { name: 'sender' });
              pc2.ontrack = e => e.receiver.transform = new RTCRtpScriptTransform(worker, { name: 'receiver' });

              // A transform is used once
              let reuse;
              try { pc1.addTransceiver('video').sender.transform = sender.transform; } catch (e) { reuse = e.name; }

              // The first frame of each transform
              const frames = {};
              worker.onmessage = e => {
                frames[e.data.split(',')[0]] ??= e.data;
                if (frames.sender && frames.receiver) document.title = [reuse, frames.sender, frames.receiver].join('|');
              };
              await connect(pc1, pc2);
              stream.getVideoTracks()[0].requestFrame();
            })().catch(e => document.title = e.stack);
            </script>
            """);

        var stopwatch = System.Diagnostics.Stopwatch.StartNew();
        while (document.Title.Length == 0 && stopwatch.Elapsed < TimeSpan.FromSeconds(30))
        {
            _contexts.EventLoop.RunUntilIdle();
            await Task.Delay(1);
        }

        Assert.Empty(_errors.Select(error => error.Message));
        Assert.Equal("InvalidStateError|sender,RTCEncodedVideoFrame,key,true,4,2,video/VP8|receiver,RTCEncodedVideoFrame,key,true,4,2,video/VP8", document.Title);

        // The worker posts its message before it writes the frame: the page creates the decoder when it receives the written frame
        await _contexts.WaitUntilAsync(() => codecs.CreatedCodecs >= 2, () => "The codecs are not created: " + codecs.CreatedCodecs);

        // The codecs are released with the page
        Assert.Equal((2, 0), (codecs.CreatedCodecs, codecs.DisposedCodecs));
        context.Dispose();
        Assert.Equal(codecs.CreatedCodecs, codecs.DisposedCodecs);
    }

    [Fact]
    public async Task ScriptTransform_TheSimulcastLayersAreEncodedAtTheirSize()
    {
        var context = _contexts.Create(new BrowsingContextOptions
        {
            ScriptEngine = _engine,
            UnhandledScriptError = (_, error) => _errors.Add(error),
            MediaCodecs = new TestMediaCodecBackend(),
        });

        // Each layer is a media description of the receiver, whose mid is the rid of the layer
        var document = context.Navigate("https://example.com/", _ => "<canvas width=16 height=8></canvas><script>" + """
            (async () => {
              const source = `onrtctransform = async e => {
                const reader = e.transformer.readable.getReader();
                for (;;) {
                  const { value, done } = await reader.read();
                  if (done) return;
                  const { width, height } = value.getMetadata();
                  postMessage(width + 'x' + height);
                }
              };`;
              const worker = new Worker(URL.createObjectURL(new Blob([source], { type: 'text/javascript' })));
              const sizes = new Set();
              worker.onmessage = e => { if (sizes.add(e.data).size === 3) document.title = [...sizes].sort().join(); };

              const pc1 = new RTCPeerConnection();
              const pc2 = new RTCPeerConnection();
              pc1.onicecandidate = e => pc2.addIceCandidate(e.candidate);
              pc2.onicecandidate = e => pc1.addIceCandidate(e.candidate);
              const [track] = document.querySelector('canvas').captureStream().getVideoTracks();
              const rids = ['0', '1', '2'];
              const { sender } = pc1.addTransceiver(track, { sendEncodings: rids.map(rid => ({ rid })) });
              sender.transform = new RTCRtpScriptTransform(worker);

              const split = sdp => { const index = sdp.indexOf('m=video'); return [sdp.slice(0, index), sdp.slice(index)]; };
              const removeLayers = section => section.split('\r\n').filter(line => line && !/^a=(mid|rid|simulcast|msid|extmap)/.test(line)).join('\r\n') + '\r\n';
              await pc1.setLocalDescription();
              const [offerSession, offerSection] = split(pc1.localDescription.sdp);
              const layers = rids.map(rid => removeLayers(offerSection) + `a=mid:${rid}\r\na=msid:${rid} ${rid}\r\n`);
              await pc2.setRemoteDescription({ type: 'offer', sdp: offerSession.replace(/BUNDLE .*/, 'BUNDLE 0 1 2') + layers.join('') });
              await pc2.setLocalDescription();
              const [answerSession, answerSections] = split(pc2.localDescription.sdp);
              const answerSection = removeLayers('m=video' + answerSections.split('m=video')[1]);
              await pc1.setRemoteDescription({ type: 'answer', sdp: answerSession.replace(/BUNDLE .*/, 'BUNDLE 0') + answerSection + 'a=mid:0\r\na=rid:0 recv\r\na=rid:1 recv\r\na=rid:2 recv\r\na=simulcast:recv 0;1;2\r\n' });
              track.requestFrame();
            })().catch(e => document.title = e.stack);
            </script>
            """);

        // The worker has its own thread
        var stopwatch = System.Diagnostics.Stopwatch.StartNew();
        while (document.Title.Length == 0 && stopwatch.Elapsed < TimeSpan.FromSeconds(30))
        {
            _contexts.EventLoop.RunUntilIdle();
            await Task.Delay(1);
        }

        Assert.Empty(_errors.Select(error => error.Message));
        Assert.Equal("16x8,4x2,8x4", document.Title);
    }

    [Theory]
    [InlineData("max-bundle", "1 true true")]
    [InlineData("balanced", "3 true true")]
    [InlineData("max-compat", "3 true true")]
    public void BundlePolicy_GathersTheTransports(string policy, string expected)
    {
        var result = Run(ConnectScript + $$"""
            (async () => {
              const pc1 = new RTCPeerConnection({ bundlePolicy: '{{policy}}' });
              const pc2 = new RTCPeerConnection();
              pc1.addTransceiver('audio');
              pc1.addTransceiver('audio');
              pc1.addTransceiver('video');
              await pc1.setLocalDescription();
              const transports = new Set(pc1.getSenders().map(s => s.transport)).size;
              const connected = new Promise(resolve => pc1.onconnectionstatechange = () => pc1.connectionState === 'connected' && resolve());
              await connect(pc1, pc2);
              await connected;

              // Once negotiated, the media are bundled on one transport
              const senders = pc1.getSenders();
              document.title = [transports, senders.every(s => s.transport === senders[0].transport), senders[0].transport.state === 'connected'].join(' ');
            })().catch(e => document.title = e.stack);
            """);

        Assert.Equal(expected, result);
    }
}
