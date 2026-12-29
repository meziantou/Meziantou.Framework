using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using Meziantou.Framework.MsQuic;
using Meziantou.Framework.WebTransport.Http3;
using TestUtilities;

namespace Meziantou.Framework.WebTransport.Tests;

public sealed class WebTransportSessionTests
{
    [Fact]
    public async Task Example_ClientAndServer()
    {
        QuicTestHelpers.SkipIfServerTriggersFirewallPrompt();
        global::Xunit.Assert.SkipUnless(MsQuicLibrary.IsSupported, "MsQuic is not available: " + MsQuicLibrary.NotSupportedReason);

        #region WebTransport_ClientAndServer
        // The certificate of the server: ECDSA P-256 and valid at most 14 days, so a client can trust it by its hash
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var request = new CertificateRequest("CN=localhost", key, HashAlgorithmName.SHA256);
        using var ephemeralCertificate = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-5), DateTimeOffset.UtcNow.AddDays(10));
        using var certificate = X509CertificateLoader.LoadPkcs12(ephemeralCertificate.Export(X509ContentType.Pkcs12), password: null, X509KeyStorageFlags.Exportable);

        await using var listener = await WebTransportListener.ListenAsync(new WebTransportListenerOptions
        {
            ListenEndPoint = new IPEndPoint(IPAddress.Loopback, 0),
            ServerCertificate = certificate,
        });

        // The server accepts the session and echoes the first bidirectional stream
        var serverTask = Task.Run(async () =>
        {
            var sessionRequest = await listener.AcceptAsync();
            await using var serverSession = await sessionRequest.AcceptAsync(protocol: sessionRequest.Protocols.Count > 0 ? sessionRequest.Protocols[0] : null);
            await using var serverStream = await serverSession.AcceptStreamAsync();
            await serverStream.CopyToAsync(serverStream);
            serverStream.CompleteWrites();
            await serverSession.Closed;
        });

        var options = new WebTransportClientOptions();
        options.ServerCertificateHashes.Add(SHA256.HashData(certificate.RawData));
        options.Protocols.Add("echo-v1");
        await using var session = await WebTransportSession.ConnectAsync(new Uri($"https://localhost:{listener.LocalEndPoint.Port}/echo"), options);
        Assert.Equal("echo-v1", session.Protocol);

        await using var stream = await session.OpenBidirectionalStreamAsync();
        await stream.WriteAsync("hello"u8.ToArray(), completeWrites: true);
        using var reader = new StreamReader(stream);
        Assert.Equal("hello", await reader.ReadToEndAsync());

        await session.CloseAsync(errorCode: 0, reason: "done");
        await serverTask;
        #endregion
    }

    [Fact]
    public async Task Connect_RequestAndResponseHeaders()
    {
        await using var server = await LoopbackWebTransport.StartAsync();
        var options = server.CreateClientOptions();
        options.Headers.Add(KeyValuePair.Create("origin", "https://example.com"));
        options.Headers.Add(KeyValuePair.Create("X-Custom", "value"));
        options.Protocols.Add("a");
        options.Protocols.Add("b");

        var connectTask = WebTransportSession.ConnectAsync(server.GetUri("/path?query=1"), options).AsTask();
        var request = await server.Listener.AcceptAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal("/path?query=1", request.Path);
        Assert.Equal($"localhost:{server.Listener.LocalEndPoint.Port}", request.Authority);
        Assert.Equal("https://example.com", request.Origin);
        Assert.Equal("value", request.Headers.Single(header => header.Key == "x-custom").Value);
        Assert.Equal(["a", "b"], request.Protocols);

        await using var serverSession = await request.AcceptAsync("b", [KeyValuePair.Create("x-response", "1")]);
        await using var session = await connectTask;
        Assert.Equal("b", session.Protocol);
        Assert.Equal("1", session.ResponseHeaders.Single(header => header.Key == "x-response").Value);
        Assert.Equal(serverSession.SessionId, session.SessionId);
    }

    [Fact]
    public async Task Connect_Rejected()
    {
        await using var server = await LoopbackWebTransport.StartAsync();
        var connectTask = WebTransportSession.ConnectAsync(server.GetUri("/missing"), server.CreateClientOptions()).AsTask();
        var request = await server.Listener.AcceptAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(10));
        await request.RejectAsync(404);

        var exception = await Assert.ThrowsAsync<WebTransportException>(() => connectTask);
        Assert.Equal(WebTransportError.SessionRejected, exception.Error);
        Assert.Equal(404, exception.StatusCode);
    }

    [Fact]
    public async Task Accept_InvalidProtocolCanStillBeRejected()
    {
        await using var server = await LoopbackWebTransport.StartAsync();
        var connectTask = WebTransportSession.ConnectAsync(server.GetUri("/"), server.CreateClientOptions()).AsTask();
        var request = await server.Listener.AcceptAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(10));

        // A protocol must be printable ASCII: the request is not answered by the failed AcceptAsync
        await Assert.ThrowsAsync<ArgumentException>(async () => await request.AcceptAsync("écho"));
        await request.RejectAsync(400);

        var exception = await Assert.ThrowsAsync<WebTransportException>(() => connectTask);
        Assert.Equal(400, exception.StatusCode);
    }

    [Theory]
    [InlineData("x custom", "value")]
    [InlineData(":path", "/other")]
    [InlineData("", "value")]
    [InlineData("x-custom", "a\r\nx-injected: 1")]
    [InlineData("x-custom", "a\0b")]
    [InlineData("x-custom", "value ")]
    [InlineData("connection", "close")]
    public async Task Connect_InvalidHeader(string name, string value)
    {
        // The headers are checked before connecting: no server is needed
        var options = new WebTransportClientOptions();
        options.Headers.Add(KeyValuePair.Create(name, value));

        await Assert.ThrowsAsync<ArgumentException>(async () => await WebTransportSession.ConnectAsync(new Uri("https://localhost:1/"), options));
    }

    [Fact]
    public async Task Accept_InvalidHeaderCanStillBeRejected()
    {
        await using var server = await LoopbackWebTransport.StartAsync();
        var connectTask = WebTransportSession.ConnectAsync(server.GetUri("/"), server.CreateClientOptions()).AsTask();
        var request = await server.Listener.AcceptAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(10));

        await Assert.ThrowsAsync<ArgumentException>(async () => await request.AcceptAsync(headers: [KeyValuePair.Create("x-custom", "a\r\nb")]));
        await Assert.ThrowsAsync<ArgumentException>(async () => await request.AcceptAsync(headers: [KeyValuePair.Create(":status", "500")]));
        await Assert.ThrowsAsync<ArgumentException>(async () => await request.RejectAsync(403, [KeyValuePair.Create("x custom", "value")]));
        await request.RejectAsync(403, [KeyValuePair.Create("X-Reason", "denied")]);

        var exception = await Assert.ThrowsAsync<WebTransportException>(() => connectTask);
        Assert.Equal(403, exception.StatusCode);
    }

    [Theory]
    [InlineData("x custom", "value")]
    [InlineData("X-Custom", "value")]
    [InlineData("x-custom", "a\r\nx-injected: 1")]
    [InlineData("x-custom", "a\0b")]
    [InlineData("upgrade", "websocket")]
    public async Task Listener_RejectsMalformedRequest(string name, string value)
    {
        await using var server = await LoopbackWebTransport.StartAsync();
        await using var quic = await server.ConnectQuicAsync();
        await using var stream = await quic.OpenOutboundStreamAsync(MsQuicStreamType.Bidirectional);

        var fields = QPackEncoder.Encode([new(":method", "CONNECT"), new(":protocol", "webtransport"), new(":scheme", "https"), new(":authority", "localhost"), new(":path", "/")]);
        var malformedField = Http3ProtocolTests.EncodeRawField(name, value).AsSpan(2); // without the prefix of the field section
        await stream.WriteAsync(Http3FrameReader.EncodeFrame(Http3FrameType.Headers, [.. fields, .. malformedField]));

        var exception = await Assert.ThrowsAsync<MsQuicException>(async () => await stream.ReadAsync(new byte[10]).AsTask().WaitAsync(TimeSpan.FromSeconds(10)));
        Assert.Equal(MsQuicError.StreamAborted, exception.Error);
        Assert.Equal(Http3ErrorCode.MessageError, exception.ApplicationErrorCode);
    }

    [Fact]
    public async Task Listener_RequestHeadersTimeout()
    {
        await using var server = await LoopbackWebTransport.StartAsync(options => options.RequestHeadersTimeout = TimeSpan.FromMilliseconds(200));
        await using var quic = await server.ConnectQuicAsync();
        await using var stream = await quic.OpenOutboundStreamAsync(MsQuicStreamType.Bidirectional);

        // The type of the HEADERS frame, and nothing else
        await stream.WriteAsync(new byte[] { (byte)Http3FrameType.Headers });

        var exception = await Assert.ThrowsAsync<MsQuicException>(async () => await stream.ReadAsync(new byte[10]).AsTask().WaitAsync(TimeSpan.FromSeconds(10)));
        Assert.Equal(MsQuicError.StreamAborted, exception.Error);
        Assert.Equal(Http3ErrorCode.RequestRejected, exception.ApplicationErrorCode);
    }

    [Fact]
    public async Task Listener_TooManyUnknownFramesBeforeHeaders()
    {
        await using var server = await LoopbackWebTransport.StartAsync();
        await using var quic = await server.ConnectQuicAsync();
        await using var stream = await quic.OpenOutboundStreamAsync(MsQuicStreamType.Bidirectional);

        // A frame of a reserved type (0x1f * N + 0x21), larger than what the listener skips before the HEADERS frame
        await stream.WriteAsync(Http3FrameReader.EncodeFrame(0x21, new byte[100_000]));

        var exception = await Assert.ThrowsAsync<MsQuicException>(async () => await stream.ReadAsync(new byte[10]).AsTask().WaitAsync(TimeSpan.FromSeconds(10)));
        Assert.Equal(MsQuicError.StreamAborted, exception.Error);
        Assert.Equal(Http3ErrorCode.ExcessiveLoad, exception.ApplicationErrorCode);
    }

    [Fact]
    public async Task Listener_PendingRequestQueueFull()
    {
        await using var server = await LoopbackWebTransport.StartAsync(options => options.MaxPendingSessionRequests = 1);
        Task<WebTransportSession>[] connectTasks =
        [
            WebTransportSession.ConnectAsync(server.GetUri("/first"), server.CreateClientOptions()).AsTask(),
            WebTransportSession.ConnectAsync(server.GetUri("/second"), server.CreateClientOptions()).AsTask(),
        ];

        // The request that arrives first waits in the queue until the application accepts it: the other one does not fit
        var rejectedTask = await Task.WhenAny(connectTasks).WaitAsync(TimeSpan.FromSeconds(10));
        var exception = await Assert.ThrowsAsync<WebTransportException>(() => rejectedTask);
        Assert.Equal(WebTransportError.SessionRejected, exception.Error);
        Assert.Equal(503, exception.StatusCode);

        var queuedTask = connectTasks.Single(task => task != rejectedTask);
        var request = await server.Listener.AcceptAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(queuedTask == connectTasks[0] ? "/first" : "/second", request.Path);
        await using var serverSession = await request.AcceptAsync();
        await using var session = await queuedTask.WaitAsync(TimeSpan.FromSeconds(10));
    }

    [Fact]
    public async Task Listener_MaxConnections()
    {
        await using var server = await LoopbackWebTransport.StartAsync(options => options.MaxConnections = 1);
        var (client, serverSession) = await server.ConnectAsync();
        await using var clientSession = client;
        await using var acceptedSession = serverSession;

        var exception = await Assert.ThrowsAsync<WebTransportException>(async () => await WebTransportSession.ConnectAsync(server.GetUri("/"), server.CreateClientOptions()).AsTask().WaitAsync(TimeSpan.FromSeconds(10)));
        Assert.Equal(WebTransportError.ConnectionFailed, exception.Error);
    }

    [Fact]
    public async Task Listener_InvalidOptions()
    {
        // The options are checked before listening: MsQuic is not needed
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var certificate = new CertificateRequest("CN=localhost", key, HashAlgorithmName.SHA256).CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-5), DateTimeOffset.UtcNow.AddDays(10));

        await Assert.ThrowsAsync<ArgumentException>(async () => await WebTransportListener.ListenAsync(new WebTransportListenerOptions { ServerCertificate = certificate, MaxPendingSessionRequests = 0 }));
        await Assert.ThrowsAsync<ArgumentException>(async () => await WebTransportListener.ListenAsync(new WebTransportListenerOptions { ServerCertificate = certificate, MaxConnections = 0 }));
        await Assert.ThrowsAsync<ArgumentException>(async () => await WebTransportListener.ListenAsync(new WebTransportListenerOptions { ServerCertificate = certificate, RequestHeadersTimeout = TimeSpan.Zero }));
        await Assert.ThrowsAsync<ArgumentException>(async () => await WebTransportListener.ListenAsync(new WebTransportListenerOptions { ServerCertificate = certificate, RequestHeadersTimeout = TimeSpan.MaxValue }));
        await Assert.ThrowsAsync<ArgumentException>(async () => await WebTransportListener.ListenAsync(new WebTransportListenerOptions { ServerCertificate = certificate, RequestHeadersTimeout = TimeSpan.FromMilliseconds(uint.MaxValue) }));
        await Assert.ThrowsAsync<ArgumentException>(async () => await WebTransportListener.ListenAsync(new WebTransportListenerOptions { ServerCertificate = certificate, UnusedConnectionTimeout = TimeSpan.Zero }));
        await Assert.ThrowsAsync<ArgumentException>(async () => await WebTransportListener.ListenAsync(new WebTransportListenerOptions { ServerCertificate = certificate, UnusedConnectionTimeout = TimeSpan.FromMilliseconds(uint.MaxValue) }));

        foreach (var maxIncomingStreams in new[] { -1, 65536 })
        {
            var exception = await Assert.ThrowsAsync<ArgumentException>(async () => await WebTransportListener.ListenAsync(new WebTransportListenerOptions { ServerCertificate = certificate, MaxIncomingStreams = maxIncomingStreams }));
            Assert.Contains(nameof(WebTransportListenerOptions.MaxIncomingStreams), exception.Message);
        }

        var bufferSizeException = await Assert.ThrowsAsync<ArgumentException>(async () => await WebTransportListener.ListenAsync(new WebTransportListenerOptions { ServerCertificate = certificate, MaxStreamReceiveBufferSize = 4095 }));
        Assert.Contains(nameof(WebTransportListenerOptions.MaxStreamReceiveBufferSize), bufferSizeException.Message);

        var connectionBufferSizeException = await Assert.ThrowsAsync<ArgumentException>(async () => await WebTransportListener.ListenAsync(new WebTransportListenerOptions { ServerCertificate = certificate, MaxConnectionReceiveBufferSize = 4095 }));
        Assert.Contains(nameof(WebTransportListenerOptions.MaxConnectionReceiveBufferSize), connectionBufferSizeException.Message);

        var idleTimeoutException = await Assert.ThrowsAsync<ArgumentException>(async () => await WebTransportListener.ListenAsync(new WebTransportListenerOptions { ServerCertificate = certificate, IdleTimeout = Timeout.InfiniteTimeSpan }));
        Assert.Contains(nameof(WebTransportListenerOptions.IdleTimeout), idleTimeoutException.Message);
    }

    [Fact]
    public async Task Connect_InvalidOptions()
    {
        // The options are checked before connecting: no server is needed
        var uri = new Uri("https://localhost:1/");
        (WebTransportClientOptions Options, string Name)[] cases =
        [
            (new() { MaxIncomingStreams = -1 }, nameof(WebTransportClientOptions.MaxIncomingStreams)),
            (new() { MaxIncomingStreams = 65536 }, nameof(WebTransportClientOptions.MaxIncomingStreams)),
            (new() { MaxStreamReceiveBufferSize = 4095 }, nameof(WebTransportClientOptions.MaxStreamReceiveBufferSize)),
            (new() { MaxConnectionReceiveBufferSize = 4095 }, nameof(WebTransportClientOptions.MaxConnectionReceiveBufferSize)),
            (new() { IdleTimeout = Timeout.InfiniteTimeSpan }, nameof(WebTransportClientOptions.IdleTimeout)),
            (new() { ConnectTimeout = TimeSpan.Zero }, nameof(WebTransportClientOptions.ConnectTimeout)),
            (new() { ConnectTimeout = TimeSpan.FromMilliseconds(uint.MaxValue) }, nameof(WebTransportClientOptions.ConnectTimeout)),
        ];
        foreach (var (options, name) in cases)
        {
            var exception = await Assert.ThrowsAsync<ArgumentException>(async () => await WebTransportSession.ConnectAsync(uri, options));
            Assert.Contains(name, exception.Message);
        }
    }

    [Fact]
    public void Listener_ConnectionOptions()
    {
        var options = WebTransportListener.CreateConnectionOptions(new WebTransportListenerOptions { MaxIncomingStreams = 10, MaxStreamReceiveBufferSize = 5000, MaxConnectionReceiveBufferSize = 9000 });

        Assert.Equal(10, options.MaxInboundBidirectionalStreams);
        Assert.Equal(13, options.MaxInboundUnidirectionalStreams); // The control stream and the QPACK streams
        Assert.Equal(5000, options.MaxStreamReceiveBufferSize);
        Assert.Equal(9000, options.MaxConnectionReceiveBufferSize);
        Assert.Equal(new WebTransportListenerOptions().MaxConnectionReceiveBufferSize, new MsQuicServerConnectionOptions().MaxConnectionReceiveBufferSize);
        Assert.Equal(new WebTransportClientOptions().MaxConnectionReceiveBufferSize, new MsQuicClientConnectionOptions().MaxConnectionReceiveBufferSize);
        Assert.Equal(new WebTransportListenerOptions().MaxStreamReceiveBufferSize, new MsQuicServerConnectionOptions().MaxStreamReceiveBufferSize);
        Assert.Equal(new WebTransportClientOptions().MaxStreamReceiveBufferSize, new MsQuicClientConnectionOptions().MaxStreamReceiveBufferSize);
    }

    [Theory]
    [InlineData("ECDSA", 10, true)]
    [InlineData("ECDSA", 15, false)]
    [InlineData("RSA", 10, false)]
    public void CertificateHash_KeyTypeAndValidityPeriod(string keyType, int days, bool expected)
    {
        using var ecdsa = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var rsa = RSA.Create(2048);
        var request = keyType is "RSA"
            ? new CertificateRequest("CN=localhost", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1)
            : new CertificateRequest("CN=localhost", ecdsa, HashAlgorithmName.SHA256);
        using var certificate = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-5), DateTimeOffset.UtcNow.AddDays(days));

        Assert.Equal(expected, WebTransportSession.IsCertificateHashAllowed(certificate, [SHA256.HashData(certificate.RawData)]));
        Assert.False(WebTransportSession.IsCertificateHashAllowed(certificate, [new byte[32]]));
    }

    [Fact]
    public async Task Connect_CertificateHashMismatch()
    {
        await using var server = await LoopbackWebTransport.StartAsync();
        var options = new WebTransportClientOptions();
        options.ServerCertificateHashes.Add(new byte[32]);

        var exception = await Assert.ThrowsAsync<WebTransportException>(async () => await WebTransportSession.ConnectAsync(server.GetUri("/"), options));
        Assert.Equal(WebTransportError.ConnectionFailed, exception.Error);
    }

    [Fact]
    public async Task Connect_HostNameNotResolved()
    {
        global::Xunit.Assert.SkipUnless(MsQuicLibrary.IsSupported, "MsQuic is not available: " + MsQuicLibrary.NotSupportedReason);

        // .invalid never resolves (RFC 6761): the DNS failure is a connection failure, not a SocketException
        var exception = await Assert.ThrowsAsync<WebTransportException>(async () => await WebTransportSession.ConnectAsync(new Uri("https://does-not-exist.invalid/")));
        Assert.Equal(WebTransportError.ConnectionFailed, exception.Error);
        var quicException = Assert.IsType<MsQuicException>(exception.InnerException);
        Assert.Equal(MsQuicError.HostUnreachable, quicException.Error);
    }

    [Fact]
    public async Task Streams_InBothDirections()
    {
        await using var server = await LoopbackWebTransport.StartAsync();
        var (session, serverSession) = await server.ConnectAsync();
        await using var clientSession = session;
        await using var acceptedSession = serverSession;

        // Client to server, unidirectional
        await using (var uni = await session.OpenUnidirectionalStreamAsync())
        {
            await uni.WriteAsync("uni from client"u8.ToArray(), completeWrites: true);
            await using var received = await serverSession.AcceptStreamAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(10));
            Assert.Equal(MsQuicStreamType.Unidirectional, received.Type);
            Assert.False(received.IsOutbound);
            Assert.Equal("uni from client", await ReadToEndAsync(received));
            Assert.Equal(15, received.BytesRead);
        }

        // Server to client, bidirectional
        await using var serverStream = await serverSession.OpenBidirectionalStreamAsync();
        await serverStream.WriteAsync("ping"u8.ToArray(), completeWrites: true);
        await using var clientStream = await session.AcceptStreamAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(MsQuicStreamType.Bidirectional, clientStream.Type);
        Assert.Equal("ping", await ReadToEndAsync(clientStream));
        await clientStream.WriteAsync("pong"u8.ToArray(), completeWrites: true);
        Assert.Equal("pong", await ReadToEndAsync(serverStream));
        Assert.Equal(4, serverStream.BytesWritten);
    }

    [Fact]
    public async Task Stream_AbortedWithAnApplicationErrorCode()
    {
        await using var server = await LoopbackWebTransport.StartAsync();
        var (session, serverSession) = await server.ConnectAsync();
        await using var clientSession = session;
        await using var acceptedSession = serverSession;

        await using var stream = await session.OpenBidirectionalStreamAsync();
        await stream.WriteAsync("x"u8.ToArray());
        await using var serverStream = await serverSession.AcceptStreamAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(10));
        serverStream.Abort(MsQuicAbortDirection.Write, 123456);

        var exception = await Assert.ThrowsAsync<WebTransportException>(async () => await stream.ReadAsync(new byte[10]));
        Assert.Equal(WebTransportError.StreamAborted, exception.Error);
        Assert.Equal(123456u, exception.StreamErrorCode);
    }

    [Fact]
    public async Task Datagrams()
    {
        await using var server = await LoopbackWebTransport.StartAsync();
        var (session, serverSession) = await server.ConnectAsync();
        await using var clientSession = session;
        await using var acceptedSession = serverSession;

        await WaitUntilAsync(() => session.MaxDatagramSize > 0);
        await session.SendDatagramAsync("datagram"u8.ToArray());
        var received = await serverSession.ReceiveDatagramAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal("datagram", Encoding.UTF8.GetString(received.Span));

        await serverSession.SendDatagramAsync(received);
        var echo = await session.ReceiveDatagramAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal("datagram", Encoding.UTF8.GetString(echo.Span));

        var exception = await Assert.ThrowsAsync<WebTransportException>(() => session.SendDatagramAsync(new byte[session.MaxDatagramSize + 1]));
        Assert.Equal(WebTransportError.DatagramNotSent, exception.Error);
    }

    [Fact]
    public async Task Close_ThePeerReceivesTheCodeAndTheReason()
    {
        await using var server = await LoopbackWebTransport.StartAsync();
        var (session, serverSession) = await server.ConnectAsync();
        await using var clientSession = session;
        await using var acceptedSession = serverSession;

        await using var stream = await session.OpenBidirectionalStreamAsync();
        await stream.WriteAsync("x"u8.ToArray());
        await using var serverStream = await serverSession.AcceptStreamAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(10));

        await session.CloseAsync(7, "bye");
        Assert.Equal(new WebTransportCloseInfo(7, "bye"), await session.Closed);
        Assert.Equal(new WebTransportCloseInfo(7, "bye"), await serverSession.Closed.WaitAsync(TimeSpan.FromSeconds(10)));

        // The streams of a closed session are aborted
        var exception = await Assert.ThrowsAsync<WebTransportException>(async () => await serverStream.ReadAsync(new byte[10]).AsTask().WaitAsync(TimeSpan.FromSeconds(10)));
        Assert.Equal(WebTransportError.SessionClosed, exception.Error);
        await Assert.ThrowsAsync<WebTransportException>(async () => await session.OpenBidirectionalStreamAsync());
    }

    [Fact]
    public async Task Drain()
    {
        await using var server = await LoopbackWebTransport.StartAsync();
        var (session, serverSession) = await server.ConnectAsync();
        await using var clientSession = session;
        await using var acceptedSession = serverSession;

        Assert.False(session.Draining.IsCompleted);
        await serverSession.DrainAsync();
        await session.Draining.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.False(session.Closed.IsCompleted);
    }

    [Fact]
    public async Task Close_ServerDisposesTheSession()
    {
        await using var server = await LoopbackWebTransport.StartAsync();
        var (session, serverSession) = await server.ConnectAsync();
        await using var clientSession = session;

        await serverSession.DisposeAsync();
        Assert.Equal(new WebTransportCloseInfo(0, ""), await session.Closed.WaitAsync(TimeSpan.FromSeconds(10)));
    }

    [Fact]
    public async Task Reject_DoesNotWaitForTheClient()
    {
        await using var server = await LoopbackWebTransport.StartAsync();
        await using var relay = new UdpRelay(server.Listener.LocalEndPoint);
        await using var quic = await server.ConnectQuicAsync(options => options.RemoteEndPoint = relay.EndPoint);
        for (var i = 0; i < 4; i++)
        {
            await LoopbackWebTransport.SendSessionRequestAsync(quic, "/" + i);
        }

        var requests = new List<WebTransportSessionRequest>();
        for (var i = 0; i < 4; i++)
        {
            requests.Add(await server.Listener.AcceptAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(10)));
        }

        // The client does not acknowledge the responses
        relay.Stop();
        foreach (var request in requests)
        {
            await request.RejectAsync(404).AsTask().WaitAsync(TimeSpan.FromSeconds(3));
        }

        // The other clients are served
        var (client, session) = await server.ConnectAsync();
        await client.DisposeAsync();
        await session.DisposeAsync();
    }

    [Fact]
    public async Task Reject_ResponseIsSentBeforeTheListenerCloses()
    {
        var server = await LoopbackWebTransport.StartAsync();
        var connectTask = WebTransportSession.ConnectAsync(server.GetUri("/"), server.CreateClientOptions()).AsTask();
        var request = await server.Listener.AcceptAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(10));
        await request.RejectAsync(403);
        await server.DisposeAsync();

        var exception = await Assert.ThrowsAsync<WebTransportException>(() => connectTask.WaitAsync(TimeSpan.FromSeconds(10)));
        Assert.Equal(403, exception.StatusCode);
    }

    [Fact]
    public async Task Session_WaitsForTheClientAreBounded()
    {
        await using var server = await LoopbackWebTransport.StartAsync();
        await using var relay = new UdpRelay(server.Listener.LocalEndPoint);
        await using var quic = await server.ConnectQuicAsync(options => options.RemoteEndPoint = relay.EndPoint);
        var requests = new Dictionary<string, WebTransportSessionRequest>(StringComparer.Ordinal);
        foreach (var path in new[] { "/data", "/accept", "/reject", "/close" })
        {
            await LoopbackWebTransport.SendSessionRequestAsync(quic, path);
            requests.Add(path, await server.Listener.AcceptAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(10)));
        }

        var dataSession = await requests["/data"].AcceptAsync();
        var closeSession = await requests["/close"].AcceptAsync();

        // The client does not acknowledge anything anymore: the data fills the send buffer of the connection, so the next
        // writes do not complete
        await using var stream = await dataSession.OpenUnidirectionalStreamAsync();
        relay.Stop();
        await stream.WriteAsync(new byte[4 * 1024 * 1024]).AsTask().WaitAsync(TimeSpan.FromSeconds(10));

        await requests["/accept"].AcceptAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(3));
        await requests["/reject"].RejectAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(3));

        // The time to close the session includes the time to wait for the previous write, of DrainAsync. It is 5 seconds, less
        // than the time after which MsQuic drops the connection (16 seconds).
        var drainTask = dataSession.DrainAsync().AsTask();
        var drainBeforeCloseTask = closeSession.DrainAsync().AsTask();
        var closeTask = closeSession.CloseAsync().AsTask();
        await Assert.ThrowsAsync<WebTransportException>(() => drainBeforeCloseTask.WaitAsync(TimeSpan.FromSeconds(3)));
        await closeTask.WaitAsync(TimeSpan.FromSeconds(10));

        var exception = await Assert.ThrowsAsync<WebTransportException>(() => drainTask.WaitAsync(TimeSpan.FromSeconds(10)));
        Assert.Equal(WebTransportError.OperationAborted, exception.Error);
        Assert.False(dataSession.Closed.IsCompleted);
    }

    [Fact]
    public async Task Close_CanceledWaitStillClosesTheSession()
    {
        await using var server = await LoopbackWebTransport.StartAsync();
        await using var relay = new UdpRelay(server.Listener.LocalEndPoint);
        var uri = new UriBuilder(server.GetUri("/")) { Port = relay.EndPoint.Port }.Uri;
        var connectTask = WebTransportSession.ConnectAsync(uri, server.CreateClientOptions()).AsTask();
        var request = await server.Listener.AcceptAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(10));
        await using var serverSession = await request.AcceptAsync();
        await using var session = await connectTask.WaitAsync(TimeSpan.FromSeconds(10));

        // The client cannot receive the capsule before the wait is canceled
        relay.Stop();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await serverSession.CloseAsync(7, "bye", new CancellationToken(canceled: true)));
        relay.Resume();
        Assert.Equal(new WebTransportCloseInfo(7, "bye"), await session.Closed.WaitAsync(TimeSpan.FromSeconds(10)));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Answer_CanceledReleasesTheRequest(bool accept)
    {
        await using var server = await LoopbackWebTransport.StartAsync(options => options.UnusedConnectionTimeout = TimeSpan.FromMilliseconds(200));
        await using var quic = await server.ConnectQuicAsync();
        await LoopbackWebTransport.SendSessionRequestAsync(quic, "/");
        var request = await server.Listener.AcceptAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(10));

        var canceled = new CancellationToken(canceled: true);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
        {
            if (accept)
            {
                await request.AcceptAsync(cancellationToken: canceled);
            }
            else
            {
                await request.RejectAsync(cancellationToken: canceled);
            }
        });

        // The connection has no session anymore
        await quic.Closed.WaitAsync(TimeSpan.FromSeconds(10));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task OpenStream_WaitEndsWithTheSession(bool closedByClient)
    {
        await using var server = await LoopbackWebTransport.StartAsync();
        await using var quic = await server.ConnectQuicAsync(options => options.MaxInboundBidirectionalStreams = 0);
        await using var connectStream = await LoopbackWebTransport.SendSessionRequestAsync(quic, "/");
        var request = await server.Listener.AcceptAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(10));
        await using var session = await request.AcceptAsync();

        var openTasks = Enumerable.Range(0, 10).Select(_ => session.OpenBidirectionalStreamAsync().AsTask()).ToArray();
        await Task.Delay(100);
        Assert.All(openTasks, task => Assert.False(task.IsCompleted));

        if (closedByClient)
        {
            connectStream.CompleteWrites();
        }
        else
        {
            await session.CloseAsync();
        }

        foreach (var openTask in openTasks)
        {
            var exception = await Assert.ThrowsAsync<WebTransportException>(() => openTask.WaitAsync(TimeSpan.FromSeconds(5)));
            Assert.Equal(WebTransportError.SessionClosed, exception.Error);
        }
    }

    [Fact]
    public async Task OpenStream_CanceledWaitDoesNotUseTheCreditOfThePeer()
    {
        await using var server = await LoopbackWebTransport.StartAsync();
        await using var quic = await server.ConnectQuicAsync(options => options.MaxInboundBidirectionalStreams = 1);
        await using var connectStream = await LoopbackWebTransport.SendSessionRequestAsync(quic, "/");
        var request = await server.Listener.AcceptAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(10));
        await using var session = await request.AcceptAsync();

        var stream = await session.OpenBidirectionalStreamAsync();
        for (var i = 0; i < 5; i++)
        {
            using var cancellation = new CancellationTokenSource(TimeSpan.FromMilliseconds(20));
            await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await session.OpenBidirectionalStreamAsync(cancellationToken: cancellation.Token).AsTask().WaitAsync(TimeSpan.FromSeconds(3), CancellationToken.None));
        }

        var exception = await Assert.ThrowsAsync<WebTransportException>(async () => await session.OpenBidirectionalStreamAsync(waitUntilAvailable: false));
        Assert.Equal(WebTransportError.OperationAborted, exception.Error);

        // The client accepts one more stream once the first one is closed: the next one the server opens gets it
        await using (var received = await AcceptBidirectionalStreamAsync(quic))
        {
            stream.CompleteWrites();
            received.CompleteWrites();
            Assert.Equal(0, await stream.ReadAsync(new byte[1]).AsTask().WaitAsync(TimeSpan.FromSeconds(10)));
            await received.CopyToAsync(Stream.Null).WaitAsync(TimeSpan.FromSeconds(10));
            await stream.DisposeAsync();
        }

        await using var nextStream = await session.OpenBidirectionalStreamAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(10));
        await nextStream.WriteAsync("x"u8.ToArray());
        await using var nextReceived = await AcceptBidirectionalStreamAsync(quic);
        Assert.Equal(nextStream.Id, nextReceived.Id);
        Assert.Equal(stream.Id + 4, nextReceived.Id);
    }

    [Theory]
    [InlineData(100)]
    [InlineData(0)]
    public async Task Listener_ClosesUnusedConnection(int maxUnidirectionalStreams)
    {
        await using var server = await LoopbackWebTransport.StartAsync(options =>
        {
            options.MaxConnections = 1;
            options.UnusedConnectionTimeout = TimeSpan.FromMilliseconds(500);
        });

        // Without credit for a unidirectional stream, the listener cannot open its control stream
        await using var quic = await server.ConnectQuicAsync(options =>
        {
            options.MaxInboundUnidirectionalStreams = maxUnidirectionalStreams;
            options.KeepAliveInterval = TimeSpan.FromMilliseconds(100);
        });
        var closeReason = await quic.Closed.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(Http3ErrorCode.NoError, closeReason.ApplicationErrorCode);

        // The connection does not count anymore
        await ConnectWithRetryAsync(server, "/");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Listener_ClosesConnectionWithoutSessionAnymore(bool accept)
    {
        await using var server = await LoopbackWebTransport.StartAsync(options => options.UnusedConnectionTimeout = TimeSpan.FromMilliseconds(500));
        await using var quic = await server.ConnectQuicAsync();
        await using var connectStream = await LoopbackWebTransport.SendSessionRequestAsync(quic, "/");
        var request = await server.Listener.AcceptAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(10));

        // A request that waits for the application keeps the connection open
        await Task.Delay(1000);
        Assert.False(quic.Closed.IsCompleted);
        if (accept)
        {
            // So does a session
            await using var session = await request.AcceptAsync();
            await Task.Delay(1000);
            Assert.False(quic.Closed.IsCompleted);
            connectStream.CompleteWrites();
            await session.Closed.WaitAsync(TimeSpan.FromSeconds(10));
        }
        else
        {
            await request.RejectAsync();
        }

        var closeReason = await quic.Closed.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(Http3ErrorCode.NoError, closeReason.ApplicationErrorCode);
    }

    [Theory]
    [InlineData("reset")]
    [InlineData("stop")]
    [InlineData("complete")]
    [InlineData("complete after data")]
    [InlineData("close")]
    public async Task Listener_AbandonedRequestLeavesTheQueue(string action)
    {
        await using var server = await LoopbackWebTransport.StartAsync(options => options.MaxPendingSessionRequests = 1);
        await using var quic = await server.ConnectQuicAsync();
        await using var firstStream = await LoopbackWebTransport.SendSessionRequestAsync(quic, "/first");
        await using var secondStream = await LoopbackWebTransport.SendSessionRequestAsync(quic, "/second");

        // The streams are independent, so any of the requests can enter the queue. It is there once the other one is rejected.
        var firstResponse = ReadStatusAsync(firstStream);
        var secondResponse = ReadStatusAsync(secondStream);
        var rejectedResponse = await Task.WhenAny(firstResponse, secondResponse).WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal("503", await rejectedResponse);
        var (connectStream, rejectedStream) = rejectedResponse == firstResponse ? (secondStream, firstStream) : (firstStream, secondStream);
        await rejectedStream.DisposeAsync();

        switch (action)
        {
            case "reset":
                connectStream.Abort(MsQuicAbortDirection.Both, Http3ErrorCode.RequestCancelled);
                break;
            case "stop":
                connectStream.Abort(MsQuicAbortDirection.Read, Http3ErrorCode.RequestCancelled);
                break;
            case "complete":
                connectStream.CompleteWrites();
                break;
            case "complete after data":
                await connectStream.WriteAsync(Http3FrameReader.EncodeFrame(Http3FrameType.Data, new byte[100]), completeWrites: true);
                break;
            case "close":
                await quic.CloseAsync(Http3ErrorCode.NoError);
                break;
        }

        // The application did not accept any request yet
        var path = await ConnectWithRetryAsync(server, "/live");
        Assert.Equal("/live", path);

        static async Task<string> ReadStatusAsync(MsQuicStream stream)
        {
            var response = await Http3Connection.ReadHeadersAsync(new Http3FrameReader(stream), firstFrameType: null, firstFrameTypeLength: 0, CancellationToken.None);
            return response.Single(field => field.Name == ":status").Value;
        }
    }

    [Fact]
    public async Task Accept_DataSentBeforeTheAnswer()
    {
        await using var server = await LoopbackWebTransport.StartAsync();
        await using var quic = await server.ConnectQuicAsync();
        await using var connectStream = await LoopbackWebTransport.SendSessionRequestAsync(quic, "/");
        var request = await server.Listener.AcceptAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(10));
        var frame = Http3FrameReader.EncodeFrame(Http3FrameType.Data, Capsule.Encode(Capsule.Datagram, "early"u8));
        await connectStream.WriteAsync(frame);
        await Task.Delay(100);

        await using var session = await request.AcceptAsync();
        var datagram = await session.ReceiveDatagramAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal("early", Encoding.UTF8.GetString(datagram.Span));
        await connectStream.WriteAsync(frame);
        await session.ReceiveDatagramAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(10));
    }

    [Theory]
    [InlineData(1024, 1200, 3000, 1024)]
    [InlineData(1024, 0, 3000, 1024)]
    [InlineData(1024, 65535, 3000, 23)]
    [InlineData(10, 1500, 100, 10)]
    [InlineData(10, 1501, 100, 9)]
    [InlineData(1, 65535, 100, 1)]
    [InlineData(0, 65535, 100, 1)]
    public async Task DatagramQueue_BoundsTheNumberAndTheSizeOfTheDatagrams(int capacity, int size, int count, int expectedCount)
    {
        var queue = new DatagramQueue(capacity);
        var datagrams = Enumerable.Range(0, count).Select(_ => new byte[size]).ToArray();
        foreach (var datagram in datagrams)
        {
            queue.Add(datagram);
            Assert.True(queue.Size <= Math.Max(size, (long)capacity * DatagramQueue.PacketSize));
        }

        Assert.Equal(expectedCount, queue.Count);
        queue.Complete();
        queue.Add(new byte[size]);
        foreach (var datagram in datagrams[^expectedCount..])
        {
            var received = await queue.ReadAsync(CancellationToken.None);
            Assert.True(received.Span == datagram.AsSpan());
        }

        Assert.Equal(0, queue.Size);
        await Assert.ThrowsAsync<System.Threading.Channels.ChannelClosedException>(async () => await queue.ReadAsync(CancellationToken.None));
    }

    [Fact]
    public async Task Datagrams_LargeCapsulesThatAreNotRead()
    {
        await using var server = await LoopbackWebTransport.StartAsync();
        await using var quic = await server.ConnectQuicAsync();
        await using var connectStream = await LoopbackWebTransport.SendSessionRequestAsync(quic, "/");
        var request = await server.Listener.AcceptAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(10));
        await using var session = await request.AcceptAsync();

        const int Count = 100;
        const int Size = 60_000;
        for (var i = 0; i < Count; i++)
        {
            var payload = new byte[Size];
            payload[0] = (byte)i;
            await connectStream.WriteAsync(Http3FrameReader.EncodeFrame(Http3FrameType.Data, Capsule.Encode(Capsule.Datagram, payload)));
        }

        // The capsules are received in order, and the session ends after them
        await connectStream.WriteAsync(Http3FrameReader.EncodeFrame(Http3FrameType.Data, Capsule.EncodeClose(0, "")), completeWrites: true);
        await session.Closed.WaitAsync(TimeSpan.FromSeconds(30));

        var received = new List<int>();
        while (received.Count < Count)
        {
            try
            {
                received.Add((await session.ReceiveDatagramAsync()).Span[0]);
            }
            catch (WebTransportException)
            {
                break;
            }
        }

        const int ExpectedCount = 1024 * 1500 / Size;
        Assert.Equal(Enumerable.Range(Count - ExpectedCount, ExpectedCount), received);
    }

    [Fact]
    public async Task Accept_AbandonedRequest()
    {
        await using var server = await LoopbackWebTransport.StartAsync();
        await using var quic = await server.ConnectQuicAsync();
        var requests = new List<WebTransportSessionRequest>();
        for (var i = 0; i < 2; i++)
        {
            await using var connectStream = await LoopbackWebTransport.SendSessionRequestAsync(quic, "/");
            requests.Add(await server.Listener.AcceptAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(10)));

            // The listener resets its side once it knows that the client abandoned the request
            connectStream.Abort(MsQuicAbortDirection.Write, Http3ErrorCode.RequestCancelled);
            await Assert.ThrowsAsync<MsQuicException>(async () => await connectStream.ReadAsync(new byte[1]).AsTask().WaitAsync(TimeSpan.FromSeconds(10)));
        }

        var exception = await Assert.ThrowsAsync<WebTransportException>(async () => await requests[0].AcceptAsync());
        Assert.Equal(WebTransportError.SessionReset, exception.Error);
        await requests[1].RejectAsync();
    }

    [Fact]
    public async Task Drain_ThePeerStoppedReading()
    {
        await using var server = await LoopbackWebTransport.StartAsync();
        await using var quic = await server.ConnectQuicAsync();
        await using var connectStream = await LoopbackWebTransport.SendSessionRequestAsync(quic, "/");
        var request = await server.Listener.AcceptAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(10));
        await using var session = await request.AcceptAsync();
        await connectStream.ReadExactlyAsync(new byte[1]);
        connectStream.Abort(MsQuicAbortDirection.Read, Http3ErrorCode.RequestCancelled);

        // The first calls can precede the STOP_SENDING frame
        Exception? exception = null;
        await WaitUntilAsync(async () =>
        {
            exception = await Record.ExceptionAsync(async () => await session.DrainAsync());
            return exception is not null;
        });
        Assert.Equal(WebTransportError.StreamAborted, Assert.IsType<WebTransportException>(exception).Error);

        exception = await Record.ExceptionAsync(async () => await session.DrainAsync());
        Assert.Equal(WebTransportError.StreamAborted, Assert.IsType<WebTransportException>(exception).Error);
        Assert.False(session.Closed.IsCompleted);
    }

    // Skips the control stream of the listener
    private static async Task<MsQuicStream> AcceptBidirectionalStreamAsync(MsQuicConnection connection)
    {
        while (true)
        {
            var stream = await connection.AcceptInboundStreamAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(10));
            if (stream.Type is MsQuicStreamType.Bidirectional)
                return stream;
        }
    }

    // The listener refuses the client until it processes the end of a previous connection or request. Returns the path of the
    // first request the listener accepts, once the request of this client is in the queue.
    private static async Task<string> ConnectWithRetryAsync(LoopbackWebTransport server, string path)
    {
        using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        while (true)
        {
            var connectTask = WebTransportSession.ConnectAsync(server.GetUri(path), server.CreateClientOptions(), cancellation.Token).AsTask();
            if (await Task.WhenAny(connectTask, Task.Delay(500, CancellationToken.None)) != connectTask)
            {
                var request = await server.Listener.AcceptAsync(cancellation.Token);
                await using var session = await request.AcceptAsync();
                await using var client = await connectTask;
                return request.Path;
            }

            await Assert.ThrowsAsync<WebTransportException>(() => connectTask);
            await Task.Delay(20, cancellation.Token);
        }
    }

    private static async Task<string> ReadToEndAsync(Stream stream)
    {
        using var reader = new StreamReader(stream, Encoding.UTF8, leaveOpen: true);
        return await reader.ReadToEndAsync().WaitAsync(TimeSpan.FromSeconds(10));
    }

    private static Task WaitUntilAsync(Func<bool> condition) => WaitUntilAsync(() => Task.FromResult(condition()));

    private static async Task WaitUntilAsync(Func<Task<bool>> condition)
    {
        var timeout = DateTime.UtcNow.AddSeconds(10);
        while (!await condition())
        {
            if (DateTime.UtcNow > timeout)
                throw new TimeoutException();

            await Task.Delay(10);
        }
    }
}
