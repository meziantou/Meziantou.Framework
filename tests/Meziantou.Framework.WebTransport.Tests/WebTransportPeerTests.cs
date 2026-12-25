using System.Diagnostics;
using System.Net.NetworkInformation;
using Meziantou.Framework.MsQuic;
using Meziantou.Framework.WebTransport.Http3;
using TestUtilities;

namespace Meziantou.Framework.WebTransport.Tests;

// The behavior with peers that violate HTTP/3, do not answer or leave, and the resources released then
public sealed class WebTransportPeerTests
{
    [Theory]
    [InlineData("no SETTINGS")]
    [InlineData("no response")]
    [InlineData("interim responses")]
    public async Task Connect_Timeout(string serverBehavior)
    {
        await using var server = await RawHttp3Server.StartAsync();
        var connectTask = server.ConnectAsync(options => options.ConnectTimeout = TimeSpan.FromSeconds(1));
        await using var connection = await server.AcceptConnectionAsync();
        var serverTask = Task.Run(async () =>
        {
            if (serverBehavior is "no SETTINGS")
                return;

            await RawHttp3Server.SendSettingsAsync(connection);
            var request = await RawHttp3Server.AcceptRequestAsync(connection);
            while (serverBehavior is "interim responses")
            {
                await RawHttp3Server.SendStatusAsync(request, "103");
                await Task.Delay(50);
            }
        });

        var exception = await Assert.ThrowsAsync<WebTransportException>(() => connectTask.WaitAsync(TimeSpan.FromSeconds(10)));
        Assert.Equal(WebTransportError.ConnectionFailed, exception.Error);
        Assert.IsAssignableTo<OperationCanceledException>(exception.InnerException);
        await connection.Closed.WaitAsync(TimeSpan.FromSeconds(10));
        await Record.ExceptionAsync(() => serverTask.WaitAsync(TimeSpan.FromSeconds(10)));
    }

    [Fact]
    public async Task Connect_CanceledByTheCaller()
    {
        await using var server = await RawHttp3Server.StartAsync();
        using var cancellation = new CancellationTokenSource();
        var connectTask = server.ConnectAsync(cancellationToken: cancellation.Token);
        await using var connection = await server.AcceptConnectionAsync();
        await cancellation.CancelAsync();

        var exception = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => connectTask.WaitAsync(TimeSpan.FromSeconds(10), CancellationToken.None));
        Assert.Equal(cancellation.Token, exception.CancellationToken);
        await connection.Closed.WaitAsync(TimeSpan.FromSeconds(10), CancellationToken.None);
    }

    [Theory]
    [InlineData(Http3StreamType.Control, false)]
    [InlineData(Http3StreamType.Control, true)]
    [InlineData(Http3StreamType.QPackEncoder, false)]
    [InlineData(Http3StreamType.QPackEncoder, true)]
    [InlineData(Http3StreamType.QPackDecoder, false)]
    [InlineData(Http3StreamType.QPackDecoder, true)]
    public async Task Client_CriticalStreamClosed(long streamType, bool reset)
    {
        await using var server = await RawHttp3Server.StartAsync();
        var connectTask = server.ConnectAsync();
        await using var connection = await server.AcceptConnectionAsync();
        await OpenAndCloseStreamAsync(connection, streamType, reset);

        // The server did not send its SETTINGS
        var exception = await Assert.ThrowsAsync<WebTransportException>(() => connectTask.WaitAsync(TimeSpan.FromSeconds(10)));
        Assert.Equal(WebTransportError.ProtocolError, exception.Error);
        var reason = await connection.Closed.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(Http3ErrorCode.ClosedCriticalStream, reason.ApplicationErrorCode);
    }

    [Theory]
    [InlineData(Http3StreamType.Control, false)]
    [InlineData(Http3StreamType.Control, true)]
    [InlineData(Http3StreamType.QPackEncoder, false)]
    [InlineData(Http3StreamType.QPackEncoder, true)]
    [InlineData(Http3StreamType.QPackDecoder, false)]
    [InlineData(Http3StreamType.QPackDecoder, true)]
    public async Task Listener_CriticalStreamClosed(long streamType, bool reset)
    {
        await using var server = await LoopbackWebTransport.StartAsync();
        await using var connection = await server.ConnectQuicAsync();
        await OpenAndCloseStreamAsync(connection, streamType, reset);

        var reason = await connection.Closed.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(Http3ErrorCode.ClosedCriticalStream, reason.ApplicationErrorCode);
    }

    private static async Task OpenAndCloseStreamAsync(MsQuicConnection connection, long streamType, bool reset)
    {
        var stream = await connection.OpenOutboundStreamAsync(MsQuicStreamType.Unidirectional);
        await stream.WriteAsync(new byte[] { (byte)streamType });
        if (reset)
        {
            // A reset can discard the data that the peer did not read yet: the peer would not know the type of the stream
            await Task.Delay(300);
            stream.Abort(MsQuicAbortDirection.Write, Http3ErrorCode.InternalError);
        }
        else
        {
            stream.CompleteWrites();
        }
    }

    [Fact]
    public async Task GoAway_BeforeTheRequest()
    {
        await using var server = await RawHttp3Server.StartAsync();
        var connectTask = server.ConnectAsync();
        await using var connection = await server.AcceptConnectionAsync();

        // The client can read the SETTINGS and send its request before it reads the GOAWAY: the result is the same
        await RawHttp3Server.SendSettingsAsync(connection, EncodeGoAway(firstRejectedId: 0));

        var exception = await Assert.ThrowsAsync<WebTransportException>(() => connectTask.WaitAsync(TimeSpan.FromSeconds(10)));
        Assert.Equal(WebTransportError.ConnectionFailed, exception.Error);
        Assert.Contains("GOAWAY", exception.Message);
        await connection.Closed.WaitAsync(TimeSpan.FromSeconds(10));
    }

    [Fact]
    public async Task GoAway_RejectsTheRequestThatWaitsForItsResponse()
    {
        await using var server = await RawHttp3Server.StartAsync();
        var connectTask = server.ConnectAsync();
        await using var connection = await server.AcceptConnectionAsync();
        var controlStream = await RawHttp3Server.SendSettingsAsync(connection);
        await RawHttp3Server.AcceptRequestAsync(connection);
        await controlStream.WriteAsync(EncodeGoAway(firstRejectedId: 0));

        var exception = await Assert.ThrowsAsync<WebTransportException>(() => connectTask.WaitAsync(TimeSpan.FromSeconds(10)));
        Assert.Equal(WebTransportError.ConnectionFailed, exception.Error);
        Assert.Contains("GOAWAY", exception.Message);
        await connection.Closed.WaitAsync(TimeSpan.FromSeconds(10));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task GoAway_AfterTheRequest(bool beforeResponse)
    {
        await using var server = await RawHttp3Server.StartAsync();
        var connectTask = server.ConnectAsync();
        await using var connection = await server.AcceptConnectionAsync();
        var controlStream = await RawHttp3Server.SendSettingsAsync(connection);
        var request = await RawHttp3Server.AcceptRequestAsync(connection);
        if (beforeResponse)
        {
            await controlStream.WriteAsync(EncodeGoAway());
            await Task.Delay(100);
        }

        await RawHttp3Server.SendStatusAsync(request, "200");
        await using var session = await connectTask.WaitAsync(TimeSpan.FromSeconds(10));
        if (!beforeResponse)
        {
            Assert.False(session.Draining.IsCompleted);
            await controlStream.WriteAsync(EncodeGoAway());
        }

        await session.Draining.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.False(session.Closed.IsCompleted);
    }

    // The request of the session is the stream 0: with 4, the server still processes it
    private static byte[] EncodeGoAway(byte firstRejectedId = 4) => Http3FrameReader.EncodeFrame(Http3FrameType.GoAway, [firstRejectedId]);

    [Theory]
    [InlineData("duplicated setting")]
    [InlineData("missing SETTINGS")]
    [InlineData("second SETTINGS")]
    public async Task Connect_ProtocolErrorOnTheControlStream(string violation)
    {
        await using var server = await RawHttp3Server.StartAsync();
        var connectTask = server.ConnectAsync();
        await using var connection = await server.AcceptConnectionAsync();
        var emptySettings = Http3FrameReader.EncodeFrame(Http3FrameType.Settings, []);
        byte[] frames = violation switch
        {
            "duplicated setting" => Http3FrameReader.EncodeFrame(Http3FrameType.Settings, [0x06, 0x01, 0x06, 0x02]),
            "missing SETTINGS" => EncodeGoAway(),
            _ => [.. emptySettings, .. emptySettings],
        };

        // The second SETTINGS frame follows a frame that does not enable WebTransport: the session waits for neither
        if (violation is "second SETTINGS")
        {
            await RawHttp3Server.SendSettingsAsync(connection, emptySettings);
        }
        else
        {
            var stream = await connection.OpenOutboundStreamAsync(MsQuicStreamType.Unidirectional);
            await stream.WriteAsync((byte[])[(byte)Http3StreamType.Control, .. frames]);
        }

        var exception = await Assert.ThrowsAsync<WebTransportException>(() => connectTask.WaitAsync(TimeSpan.FromSeconds(10)));
        Assert.Equal(WebTransportError.ProtocolError, exception.Error);
        Assert.IsType<Http3ProtocolException>(exception.InnerException);
        Assert.Equal(exception.InnerException!.Message, exception.Message);
    }

    [Fact]
    public async Task Session_ProtocolErrorOnTheControlStream()
    {
        await using var server = await RawHttp3Server.StartAsync();
        var connectTask = server.ConnectAsync();
        await using var connection = await server.AcceptConnectionAsync();
        var controlStream = await RawHttp3Server.SendSettingsAsync(connection);
        await RawHttp3Server.SendStatusAsync(await RawHttp3Server.AcceptRequestAsync(connection), "200");
        await using var session = await connectTask.WaitAsync(TimeSpan.FromSeconds(10));

        await controlStream.WriteAsync(Http3FrameReader.EncodeFrame(Http3FrameType.Settings, []));
        var exception = await Assert.ThrowsAsync<WebTransportException>(() => session.Closed.WaitAsync(TimeSpan.FromSeconds(10)));
        Assert.Equal(WebTransportError.ProtocolError, exception.Error);
        Assert.Contains("on the control stream", exception.Message);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Close_CapsuleWithoutTheEndOfTheStream(bool moreData)
    {
        await using var server = await LoopbackWebTransport.StartAsync();
        await using var connection = await server.ConnectQuicAsync();
        await using var connectStream = await LoopbackWebTransport.SendSessionRequestAsync(connection, "/");
        var request = await server.Listener.AcceptAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(10));
        await using var session = await request.AcceptAsync();

        var frame = Http3FrameReader.EncodeFrame(Http3FrameType.Data, Capsule.EncodeClose(7, "bye"));
        await connectStream.WriteAsync(moreData ? [.. frame, .. Http3FrameReader.EncodeFrame(Http3FrameType.Data, "x"u8)] : frame);
        Assert.Equal(new WebTransportCloseInfo(7, "bye"), await session.Closed.WaitAsync(TimeSpan.FromSeconds(3)));

        if (moreData)
        {
            var exception = await Assert.ThrowsAsync<MsQuicException>(() => connectStream.CopyToAsync(Stream.Null).WaitAsync(TimeSpan.FromSeconds(3)));
            Assert.Equal(Http3ErrorCode.MessageError, exception.ApplicationErrorCode);
        }
        else
        {
            connectStream.CompleteWrites();
            await connectStream.CopyToAsync(Stream.Null).WaitAsync(TimeSpan.FromSeconds(3));
        }
    }

    [Fact]
    public async Task Close_TruncatedCapsule()
    {
        await using var server = await LoopbackWebTransport.StartAsync();
        await using var connection = await server.ConnectQuicAsync();
        await using var connectStream = await LoopbackWebTransport.SendSessionRequestAsync(connection, "/");
        var request = await server.Listener.AcceptAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(10));
        await using var session = await request.AcceptAsync();

        await connectStream.WriteAsync(Http3FrameReader.EncodeFrame(Http3FrameType.Data, Capsule.EncodeClose(7, "bye").AsSpan(0, 6)), completeWrites: true);
        var exception = await Assert.ThrowsAsync<WebTransportException>(() => session.Closed.WaitAsync(TimeSpan.FromSeconds(10)));
        Assert.Equal(WebTransportError.ProtocolError, exception.Error);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Listener_ReleasesTheStreamsOfARequestThatEndsBeforeItsHeaders(bool reset)
    {
        await using var server = await LoopbackWebTransport.StartAsync();
        await using var connection = await server.ConnectQuicAsync();
        await using var endedRequest = await connection.OpenOutboundStreamAsync(MsQuicStreamType.Bidirectional);

        // As many streams as the listener buffers
        var streams = new List<MsQuicStream>();
        for (var i = 0; i < 32; i++)
        {
            streams.Add(await OpenSessionStreamAsync(connection, endedRequest.Id));
        }

        if (reset)
        {
            await endedRequest.WriteAsync(new byte[] { (byte)Http3FrameType.Headers });
            await Task.Delay(300);
            endedRequest.Abort(MsQuicAbortDirection.Write, Http3ErrorCode.RequestCancelled);
        }
        else
        {
            endedRequest.CompleteWrites();
        }

        foreach (var stream in streams)
        {
            var exception = await Assert.ThrowsAsync<MsQuicException>(() => stream.WritesClosed.WaitAsync(TimeSpan.FromSeconds(10)));
            Assert.Equal(Http3ErrorCode.WebTransportSessionGone, exception.ApplicationErrorCode);
            await stream.DisposeAsync();
        }

        // A stream that arrives before the request of its session is still buffered
        await using var nextRequest = await connection.OpenOutboundStreamAsync(MsQuicStreamType.Bidirectional);
        await using var earlyStream = await OpenSessionStreamAsync(connection, nextRequest.Id);
        await Task.Delay(100);
        await Http3Connection.WriteHeadersAsync(nextRequest, [new(":method", "CONNECT"), new(":protocol", "webtransport"), new(":scheme", "https"), new(":authority", "localhost"), new(":path", "/")], completeWrites: false, CancellationToken.None);
        var request = await server.Listener.AcceptAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(10));
        await using var session = await request.AcceptAsync();
        await using var received = await session.AcceptStreamAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(earlyStream.Id, received.Id);
    }

    // Opens a unidirectional stream of a WebTransport session
    private static async Task<MsQuicStream> OpenSessionStreamAsync(MsQuicConnection connection, long sessionId, MsQuicStreamType type = MsQuicStreamType.Unidirectional)
    {
        var stream = await connection.OpenOutboundStreamAsync(type).AsTask().WaitAsync(TimeSpan.FromSeconds(10));
        var signal = type is MsQuicStreamType.Bidirectional ? Http3FrameType.WebTransportStream : Http3StreamType.WebTransport;
        var header = new byte[VariableLengthInteger.GetEncodedLength(signal) + VariableLengthInteger.GetEncodedLength(sessionId)];
        VariableLengthInteger.Write(header.AsSpan(VariableLengthInteger.Write(header, signal)), sessionId);
        await stream.WriteAsync(header);
        return stream;
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Listener_StreamsThatAreNotAcceptedReturnTheirSlots(bool accept)
    {
        await using var server = await LoopbackWebTransport.StartAsync(options => options.MaxIncomingStreams = 4);
        await using var connection = await server.ConnectQuicAsync();
        var connectStream = await LoopbackWebTransport.SendSessionRequestAsync(connection, "/");
        var request = await server.Listener.AcceptAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(10));
        var streams = new List<MsQuicStream>();
        for (var i = 0; i < 3; i++)
        {
            streams.Add(await OpenSessionStreamAsync(connection, connectStream.Id, MsQuicStreamType.Bidirectional));
        }

        await Task.Delay(100);
        if (accept)
        {
            await using var session = await request.AcceptAsync();
        }
        else
        {
            await request.RejectAsync();
        }

        await Task.WhenAll(streams.Append(connectStream).Select(stream => stream.DisposeAsync().AsTask())).WaitAsync(TimeSpan.FromSeconds(10));

        // The next session can use all the streams
        for (var i = 0; i < 4; i++)
        {
            await connection.OpenOutboundStreamAsync(MsQuicStreamType.Bidirectional).AsTask().WaitAsync(TimeSpan.FromSeconds(5));
        }
    }

    [Fact]
    public async Task AcceptStream_ClosedSession()
    {
        await using var server = await LoopbackWebTransport.StartAsync();
        var (session, serverSession) = await server.ConnectAsync();
        await using var clientSession = session;
        await using var acceptedSession = serverSession;
        for (var i = 0; i < 3; i++)
        {
            var stream = await session.OpenUnidirectionalStreamAsync();
            await stream.WriteAsync("x"u8.ToArray());
        }

        await Task.Delay(100);
        await session.CloseAsync();
        await serverSession.Closed.WaitAsync(TimeSpan.FromSeconds(10));
        var exception = await Assert.ThrowsAsync<WebTransportException>(async () => await serverSession.AcceptStreamAsync());
        Assert.Equal(WebTransportError.SessionClosed, exception.Error);
    }

    [Theory]
    [InlineData("dispose")]
    [InlineData("cancel a read")]
    [InlineData("cancel a write")]
    [InlineData("cancel an open")]
    public async Task Stream_AbandonedStreamDoesNotEndTheSession(string action)
    {
        await using var server = await LoopbackWebTransport.StartAsync();
        var (session, serverSession) = await server.ConnectAsync();
        await using var clientSession = session;
        await using var acceptedSession = serverSession;
        var stream = await serverSession.OpenBidirectionalStreamAsync();
        await stream.WriteAsync("x"u8.ToArray());
        await using var received = await session.AcceptStreamAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(10));
        await received.ReadExactlyAsync(new byte[1]).AsTask().WaitAsync(TimeSpan.FromSeconds(10));

        Task closedTask;
        switch (action)
        {
            case "dispose":
                closedTask = received.WritesClosed;
                _ = stream.DisposeAsync().AsTask();
                break;
            case "cancel a read":
                closedTask = received.WritesClosed;
                using (var cancellation = new CancellationTokenSource(TimeSpan.FromMilliseconds(20)))
                {
                    await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await stream.ReadAsync(new byte[1], cancellation.Token));
                }

                break;
            default:
                closedTask = received.ReadsClosed;
                await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await stream.WriteAsync(new byte[1], new CancellationToken(canceled: true)));
                break;
        }

        var exception = await Assert.ThrowsAsync<WebTransportException>(() => closedTask.WaitAsync(TimeSpan.FromSeconds(10)));
        Assert.Equal(WebTransportError.StreamAborted, exception.Error);
        Assert.Equal(0u, exception.StreamErrorCode);

        // The session is still usable
        Assert.False(session.Closed.IsCompleted);
        await using var nextStream = await session.OpenUnidirectionalStreamAsync(cancellationToken: CancellationToken.None);
        await nextStream.WriteAsync("x"u8.ToArray());
        await using var nextReceived = await serverSession.AcceptStreamAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(10));
    }

    [Fact]
    public async Task Drain_CanceledWaitDoesNotEndTheSession()
    {
        await using var server = await LoopbackWebTransport.StartAsync();
        var (session, serverSession) = await server.ConnectAsync();
        await using var clientSession = session;
        await using var acceptedSession = serverSession;
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await session.DrainAsync(new CancellationToken(canceled: true)));

        await session.DrainAsync();
        await serverSession.Draining.WaitAsync(TimeSpan.FromSeconds(10));
        await serverSession.DrainAsync();
        await session.Draining.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.False(session.Closed.IsCompleted);
        Assert.False(serverSession.Closed.IsCompleted);
    }

    [Fact]
    public async Task Close_CanceledWaitOfTheClientClosesTheConnection()
    {
        await using var server = await LoopbackWebTransport.StartAsync();
        var (session, serverSession) = await server.ConnectAsync();
        await using var clientSession = session;
        await using var acceptedSession = serverSession;

        // The session can close before the wait starts: the call then completes
        var exception = await Record.ExceptionAsync(async () => await session.CloseAsync(7, "bye", new CancellationToken(canceled: true)));
        Assert.True(exception is null or OperationCanceledException, "Unexpected exception: " + exception);

        Assert.Equal(new WebTransportCloseInfo(7, "bye"), await serverSession.Closed.WaitAsync(TimeSpan.FromSeconds(10)));
        await session.Connection.Quic.Closed.WaitAsync(TimeSpan.FromSeconds(10));
    }

    // The loop on the datagrams disposes the session as soon as CloseAsync ends it
    [Fact]
    public async Task Close_DisposedAtTheSameTime()
    {
        await using var server = await LoopbackWebTransport.StartAsync();
        for (var i = 0; i < 50; i++)
        {
            var (session, serverSession) = await server.ConnectAsync();
            await using var acceptedSession = serverSession;
            var receiveTask = Task.Run(async () =>
            {
                await using (session)
                {
                    await Assert.ThrowsAsync<WebTransportException>(async () => await session.ReceiveDatagramAsync());
                }
            });

            await session.CloseAsync(7, "bye").AsTask().WaitAsync(TimeSpan.FromSeconds(10));
            await receiveTask.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.Equal(new WebTransportCloseInfo(7, "bye"), await serverSession.Closed.WaitAsync(TimeSpan.FromSeconds(10)));
        }
    }

    // The socket of a client closes with its native connection, once all the streams are disposed
    [Theory]
    [InlineData("disposed")]
    [InlineData("rejected")]
    [InlineData("canceled")]
    public async Task Client_ReleasesItsSocket(string end)
    {
        await using var server = await LoopbackWebTransport.StartAsync();
        var ports = new List<int>();
        for (var i = 0; i < 5; i++)
        {
            using var cancellation = new CancellationTokenSource();
            var connectTask = WebTransportSession.ConnectAsync(server.GetUri("/"), server.CreateClientOptions(), cancellation.Token).AsTask();
            var request = await server.Listener.AcceptAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(10), CancellationToken.None);
            ports.Add(request.RemoteEndPoint!.Port);
            switch (end)
            {
                case "disposed":
                    await using (var serverSession = await request.AcceptAsync(cancellationToken: CancellationToken.None))
                    {
                        await (await connectTask).DisposeAsync();
                    }

                    break;
                case "rejected":
                    await request.RejectAsync(cancellationToken: CancellationToken.None);
                    await Assert.ThrowsAsync<WebTransportException>(() => connectTask);
                    break;
                default:
                    await cancellation.CancelAsync();
                    await Assert.ThrowsAnyAsync<OperationCanceledException>(() => connectTask);
                    break;
            }
        }

        await WaitUntilPortsAreClosedAsync(ports);
    }

    [Fact]
    public async Task Listener_DisposedWhileClientsConnect()
    {
        var ports = new List<int>();
        for (var i = 0; i < 10; i++)
        {
            var server = await LoopbackWebTransport.StartAsync();
            ports.Add(server.Listener.LocalEndPoint.Port);
            var clients = Enumerable.Range(0, 10).Select(_ => Task.Run(async () =>
            {
                await using var connection = await server.ConnectQuicAsync();
                await connection.Closed;
            })).ToArray();
            await Task.WhenAny(clients.Append(Task.Delay(i * 3)));
            await server.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(10));
            await Record.ExceptionAsync(() => Task.WhenAll(clients).WaitAsync(TimeSpan.FromSeconds(20)));
        }

        await WaitUntilPortsAreClosedAsync(ports);
    }

    [Fact]
    public async Task Listener_DisposeClosesTheConnectionsAtTheSameTime()
    {
        const int Count = 20;
        var server = await LoopbackWebTransport.StartAsync();
        var relays = Enumerable.Range(0, Count).Select(_ => new UdpRelay(server.Listener.LocalEndPoint)).ToArray();
        var silentConnections = await Task.WhenAll(relays.Select(relay => server.ConnectQuicAsync(options => options.RemoteEndPoint = relay.EndPoint)));
        var sessions = new List<WebTransportSession>();
        var requests = new List<WebTransportSessionRequest>();
        foreach (var connection in silentConnections)
        {
            await LoopbackWebTransport.SendSessionRequestAsync(connection, "/");
            sessions.Add(await (await server.Listener.AcceptAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(10))).AcceptAsync());
            await LoopbackWebTransport.SendSessionRequestAsync(connection, "/rejected");
            requests.Add(await server.Listener.AcceptAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(10)));
        }

        // The listener closes the connections in the order it accepted them: this one is the last
        var lastConnection = await server.ConnectQuicAsync();

        // The clients do not answer anymore, so the listener waits 1 second for each of them to receive its response
        foreach (var relay in relays)
        {
            relay.Stop();
        }

        foreach (var request in requests)
        {
            await request.RejectAsync();
        }

        var disposeTask = server.DisposeAsync().AsTask();
        foreach (var session in sessions)
        {
            var exception = await Assert.ThrowsAsync<WebTransportException>(() => session.Closed.WaitAsync(TimeSpan.FromSeconds(10)));
            Assert.Equal(WebTransportError.SessionReset, exception.Error);
        }

        // One after the other, the silent connections delay the end of the last one by more than 20 seconds. The duration of the
        // disposal is not checked: MsQuic waits for a silent client in proportion to the round-trip time it measured, which can
        // be seconds on a busy machine.
        await lastConnection.Closed.WaitAsync(TimeSpan.FromSeconds(10));
        await disposeTask.WaitAsync(TimeSpan.FromSeconds(30));

        foreach (var relay in relays)
        {
            relay.Resume();
        }

        await Task.WhenAll(silentConnections.Append(lastConnection).Select(connection => connection.DisposeAsync().AsTask()));
        foreach (var relay in relays)
        {
            await relay.DisposeAsync();
        }
    }

    [Fact]
    public async Task Closed_NotAwaitedDoesNotRaiseUnobservedTaskException()
    {
        var exceptions = new List<Exception>();
        EventHandler<UnobservedTaskExceptionEventArgs> handler = (_, e) =>
        {
            // The other tests run at the same time
            var exception = e.Exception.Flatten().InnerExceptions.FirstOrDefault(exception => exception is WebTransportException && exception.Message is "The session could not be established." or "The session was rejected." or "The session ended abruptly.");
            if (exception is not null)
            {
                lock (exceptions)
                {
                    exceptions.Add(exception);
                }
            }
        };

        TaskScheduler.UnobservedTaskException += handler;
        try
        {
            await using var server = await LoopbackWebTransport.StartAsync();
            await RunSessionsAsync(server);
            for (var i = 0; i < 5; i++)
            {
                GC.Collect();
                GC.WaitForPendingFinalizers();
                await Task.Delay(20);
            }
        }
        finally
        {
            TaskScheduler.UnobservedTaskException -= handler;
        }

        lock (exceptions)
        {
            Assert.Empty(exceptions);
        }

        static async Task RunSessionsAsync(LoopbackWebTransport server)
        {
            for (var i = 0; i < 5; i++)
            {
                var connectTask = WebTransportSession.ConnectAsync(server.GetUri("/"), server.CreateClientOptions()).AsTask();
                await (await server.Listener.AcceptAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(10))).RejectAsync();
                await Assert.ThrowsAsync<WebTransportException>(() => connectTask);

                // The client leaves without closing its session
                await using var connection = await server.ConnectQuicAsync();
                await LoopbackWebTransport.SendSessionRequestAsync(connection, "/");
                await using var session = await (await server.Listener.AcceptAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(10))).AcceptAsync();
                await connection.CloseAsync(Http3ErrorCode.NoError);
                await Assert.ThrowsAsync<WebTransportException>(async () => await session.AcceptStreamAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(10)));
            }
        }
    }

    // A garbage collection also releases the connections: list the ports rarely, as it allocates enough to start one
    private static async Task WaitUntilPortsAreClosedAsync(List<int> ports)
    {
        var stopwatch = Stopwatch.StartNew();
        while (true)
        {
            var openPorts = IPGlobalProperties.GetIPGlobalProperties().GetActiveUdpListeners().Select(endPoint => endPoint.Port).Intersect(ports).ToArray();
            if (openPorts.Length == 0)
                return;

            Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds(5), "The UDP ports are still open: " + string.Join(", ", openPorts));
            await Task.Delay(500);
        }
    }
}
